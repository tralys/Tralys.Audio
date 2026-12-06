using System.Buffers.Binary;

namespace Tralys.Audio;

/// <summary>Streams MPEG-1, 2 and 2.5 Layer III to interleaved 16-bit PCM, skipping an ID3v2 tag. A leading Xing or
/// Info frame is never played, and the encoder delay and padding its LAME tag records are trimmed, so a track loops
/// without a gap. Reading allocates nothing.</summary>
public sealed class Mp3Decoder
{
    private const int DecoderDelay = 528 + 1;

    private readonly Mp3FrameDecoder _decoder = new();
    private readonly short[] _pcm = new short[Mp3FrameDecoder.MaxSamplesPerFrame];
    private ReadOnlyMemory<byte> _data;
    private Mp3Info _info;
    private int _offset;
    private int _frameChannels;
    private int _frameLength;
    private int _framePosition;
    private int _toSkip;
    private long _remaining;

    /// <summary>Takes the format from the first Layer III frame. Throws <see cref="InvalidDataException"/> when the
    /// data holds none.</summary>
    public Mp3Decoder(ReadOnlyMemory<byte> data)
    {
        if (!Probe(data.Span, out var info))
            throw new InvalidDataException("No MPEG Layer III frame.");

        Bind(data, info);
    }

    internal Mp3Decoder() { }

    /// <summary>1 or 2, fixed by the first frame: a later frame with the other count is mixed down or
    /// duplicated.</summary>
    public int Channels => _info.Channels;

    /// <summary>Frames per second, fixed by the first frame.</summary>
    public int SampleRate => _info.SampleRate;

    internal static bool Probe(ReadOnlySpan<byte> data, out Mp3Info info)
    {
        ReadGapless(data, out var start, out var delay, out var length);
        Span<Mp3Granule> granules = stackalloc Mp3Granule[4];
        var offset = start;
        while (offset < data.Length)
        {
            var mp3 = data[offset..];
            var freeFormatBytes = 0;
            var at = Mp3FrameDecoder.FindFrame(mp3, ref freeFormatBytes, out var frameBytes);
            if (frameBytes == 0 || at + frameBytes > mp3.Length)
                break;

            var frame = mp3.Slice(at, frameBytes);
            if (
                Mp3Header.Layer(frame) == 1
                && ReadSideInfo(frame, granules, out var bits)
                && bits.Position <= bits.Limit
            )
            {
                info = new Mp3Info(
                    Mp3Header.IsMono(frame) ? 1 : 2,
                    Mp3Header.SampleRateHz(frame),
                    start,
                    delay,
                    length
                );
                return true;
            }

            offset += at + frameBytes;
        }

        info = default;
        return false;
    }

    private static bool ReadSideInfo(
        ReadOnlySpan<byte> frame,
        Span<Mp3Granule> granules,
        out Mp3BitReader bits
    )
    {
        bits = new Mp3BitReader(frame[Mp3Header.Size..], frame.Length - Mp3Header.Size);
        if (Mp3Header.IsCrc(frame))
            bits.GetBits(16);

        return Mp3Layer3.ReadSideInfo(ref bits, granules, frame) >= 0;
    }

    // As minimp3_ex: only the first frame may be a tag, and its length is trusted over the data's.
    private static void ReadGapless(
        ReadOnlySpan<byte> data,
        out int start,
        out int delay,
        out long length
    )
    {
        start = Id3v2Size(data);
        delay = 0;
        length = long.MaxValue;

        var freeFormatBytes = 0;
        var at = Mp3FrameDecoder.FindFrame(data[start..], ref freeFormatBytes, out var frameBytes);
        if (frameBytes == 0)
            return;

        var frame = data.Slice(start + at, frameBytes);
        if (Mp3Header.Layer(frame) != 1)
            return;

        var tag = ReadVbrTag(frame, out var frames, out var tagDelay, out var padding);
        if (tag == 0)
            return;

        start += at + frameBytes;
        if (tag < 0)
            return;

        delay = tagDelay;
        length = (long)Mp3Header.FrameSamples(frame) * frames;
        if (length >= delay)
            length -= delay;
        if (padding > 0 && length >= padding)
            length -= padding;
    }

    private static int ReadVbrTag(
        ReadOnlySpan<byte> frame,
        out uint frames,
        out int delay,
        out int padding
    )
    {
        frames = 0;
        delay = 0;
        padding = 0;
        if (frame.Length < Mp3Header.Size + 8)
            return 0;

        Span<Mp3Granule> granules = stackalloc Mp3Granule[4];
        if (!ReadSideInfo(frame, granules, out var bits))
            return 0;

        var start = Mp3Header.Size + (bits.Position / 8);
        if (start > frame.Length || frame.Length - start < 8)
            return 0;

        var tag = frame[start..];
        if (!tag.StartsWith("Xing"u8) && !tag.StartsWith("Info"u8))
            return 0;

        var flags = tag[7];
        if ((flags & 1) == 0)
            return -1;

        var at = 8;
        if (tag.Length - at < 4)
            return 0;

        frames = BinaryPrimitives.ReadUInt32BigEndian(tag[at..]);
        at += 4;
        foreach (var (flag, bytes) in (ReadOnlySpan<(int, int)>)[(2, 4), (4, 100), (8, 4)])
        {
            if ((flags & flag) == 0)
                continue;
            if (tag.Length - at < bytes)
                return 0;

            at += bytes;
        }

        if (tag.Length - at < 1)
            return 0;

        if (tag[at] != 0)
        {
            if (tag.Length - at <= 35)
                return 0;

            at += 21;
            delay = ((tag[at] << 4) | (tag[at + 1] >> 4)) + DecoderDelay;
            padding = (((tag[at + 1] & 0xF) << 8) | tag[at + 2]) - DecoderDelay;
        }

        return 1;
    }

    internal void Bind(ReadOnlyMemory<byte> data, in Mp3Info info)
    {
        _data = data;
        _info = info;
        Rewind();
    }

    internal void Unbind() => _data = default;

    /// <summary>Fills <paramref name="destination"/> with whole frames and returns how many; 0 only at the end of the
    /// audio, or when <paramref name="destination"/> is shorter than one frame.</summary>
    public int ReadFrames(Span<short> destination) => Read(_data.Span, destination);

    private int Read(ReadOnlySpan<byte> data, Span<short> destination)
    {
        var capacity = (int)Math.Min(destination.Length / Channels, _remaining);
        var written = 0;
        while (
            written < capacity && (_framePosition < _frameLength || NextFrame(data, decode: true))
        )
        {
            var count = Math.Min(capacity - written, _frameLength - _framePosition);
            CopyFrames(
                _pcm.AsSpan(_framePosition * _frameChannels, count * _frameChannels),
                _frameChannels,
                destination.Slice(written * Channels, count * Channels),
                Channels
            );
            _framePosition += count;
            written += count;
        }

        _remaining -= written;
        return written;
    }

    internal long SkipFrames(long frames)
    {
        frames = Math.Min(frames, _remaining);
        var skipped = 0L;
        var skippedFrame = false;
        while (skipped < frames)
        {
            if (_framePosition == _frameLength)
            {
                if (!NextFrame(_data.Span, decode: false))
                    break;

                skippedFrame = true;
            }

            var count = (int)Math.Min(frames - skipped, _frameLength - _framePosition);
            _framePosition += count;
            skipped += count;
        }

        if (skippedFrame)
            _pcm.AsSpan().Clear();

        _remaining -= skipped;
        return skipped;
    }

    /// <summary>Starts again from the first frame.</summary>
    public void Rewind()
    {
        _decoder.Reset();
        _offset = _info.Start;
        _frameLength = 0;
        _framePosition = 0;
        _toSkip = _info.Delay;
        _remaining = _info.Length;
    }

    internal static AudioClip DecodeAll(ReadOnlySpan<byte> data)
    {
        if (!Probe(data, out var info))
            throw new InvalidDataException("No MPEG Layer III frame.");

        var decoder = new Mp3Decoder();
        decoder.Bind(default, info);
        var samples = new short[Mp3FrameDecoder.MaxSamplesPerFrame];
        var length = 0;
        int frames;
        while ((frames = decoder.Read(data, samples.AsSpan(length))) != 0)
        {
            length += frames * info.Channels;
            if (length == samples.Length)
                Array.Resize(ref samples, samples.Length * 2);
        }

        Array.Resize(ref samples, length);
        return new AudioClip(samples, info.Channels, info.SampleRate);
    }

    private bool NextFrame(ReadOnlySpan<byte> data, bool decode)
    {
        do
        {
            Mp3FrameDecoder.FrameInfo info;
            _frameLength = decode
                ? _decoder.DecodeNext(data, ref _offset, _pcm, out info)
                : _decoder.SkipNext(data, ref _offset, out info);
            _frameChannels = info.Channels;
            _framePosition = Math.Min(_toSkip, _frameLength);
            _toSkip -= _framePosition;
        } while (_frameLength != 0 && _framePosition == _frameLength);

        return _frameLength != 0;
    }

    private static void CopyFrames(
        ReadOnlySpan<short> source,
        int sourceChannels,
        Span<short> destination,
        int channels
    )
    {
        if (sourceChannels == channels)
        {
            source.CopyTo(destination);
        }
        else if (channels == 1)
        {
            for (var i = 0; i < destination.Length; i++)
                destination[i] = (short)((source[2 * i] + source[(2 * i) + 1]) >> 1);
        }
        else
        {
            for (var i = 0; i < source.Length; i++)
                destination[2 * i] = destination[(2 * i) + 1] = source[i];
        }
    }

    private static int Id3v2Size(ReadOnlySpan<byte> data)
    {
        if (
            data.Length < 10
            || !data.StartsWith("ID3"u8)
            || (data[5] & 15) != 0
            || ((data[6] | data[7] | data[8] | data[9]) & 0x80) != 0
        )
            return 0;

        var size =
            (
                ((data[6] & 0x7F) << 21)
                | ((data[7] & 0x7F) << 14)
                | ((data[8] & 0x7F) << 7)
                | (data[9] & 0x7F)
            ) + 10;
        if ((data[5] & 16) != 0)
            size += 10;

        return Math.Min(size, data.Length);
    }
}
