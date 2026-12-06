using System.Buffers.Binary;

namespace Tralys.Audio;

/// <summary>Decodes a RIFF WAVE file of 8-bit, 16-bit or 32-bit float PCM, mono or stereo.</summary>
internal static class WavDecoder
{
    private const ushort FormatPcm = 1;
    private const ushort FormatFloat = 3;
    private const ushort FormatExtensible = 0xFFFE;

    /// <summary>Walks the chunks for <c>fmt </c> and <c>data</c>, skipping any others. Throws
    /// <see cref="InvalidDataException"/> for anything but a WAVE file in a supported format.</summary>
    public static AudioClip Decode(ReadOnlySpan<byte> data)
    {
        if (!IsWav(data))
            throw new InvalidDataException("Not a RIFF WAVE file.");

        var format = default(WavFormat);
        var hasFormat = false;
        var offset = 12;
        while (offset + 8 <= data.Length)
        {
            var id = data.Slice(offset, 4);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(data[(offset + 4)..]);
            var body = data[(offset + 8)..];
            if (size < (uint)body.Length)
                body = body[..(int)size];

            if (id.SequenceEqual("fmt "u8))
            {
                format = ReadFormat(body);
                hasFormat = true;
            }
            else if (id.SequenceEqual("data"u8))
            {
                if (!hasFormat)
                    throw new InvalidDataException("The data chunk comes before the fmt chunk.");

                return Convert(body, format);
            }

            offset += 8 + (int)Math.Min(size + (size & 1), (uint)(data.Length - offset - 8));
        }

        throw new InvalidDataException("No data chunk.");
    }

    internal static bool IsWav(ReadOnlySpan<byte> data) =>
        data.Length >= 12
        && data[..4].SequenceEqual("RIFF"u8)
        && data[8..12].SequenceEqual("WAVE"u8);

    private readonly record struct WavFormat(
        ushort Encoding,
        int Channels,
        int SampleRate,
        int Bits
    );

    private static WavFormat ReadFormat(ReadOnlySpan<byte> chunk)
    {
        if (chunk.Length < 16)
            throw new InvalidDataException("The fmt chunk is truncated.");

        var encoding = BinaryPrimitives.ReadUInt16LittleEndian(chunk);
        if (encoding == FormatExtensible)
        {
            if (chunk.Length < 26)
                throw new InvalidDataException("The extensible fmt chunk is truncated.");

            encoding = BinaryPrimitives.ReadUInt16LittleEndian(chunk[24..]);
        }

        var format = new WavFormat(
            encoding,
            BinaryPrimitives.ReadUInt16LittleEndian(chunk[2..]),
            BinaryPrimitives.ReadInt32LittleEndian(chunk[4..]),
            BinaryPrimitives.ReadUInt16LittleEndian(chunk[14..])
        );

        var supported = format switch
        {
            { Encoding: FormatPcm, Bits: 8 or 16 } => true,
            { Encoding: FormatFloat, Bits: 32 } => true,
            _ => false,
        };
        if (!supported)
            throw new InvalidDataException(
                $"Unsupported WAVE encoding {format.Encoding} at {format.Bits} bits."
            );
        if (format.Channels is not (1 or 2))
            throw new InvalidDataException($"Unsupported channel count {format.Channels}.");
        if (format.SampleRate <= 0)
            throw new InvalidDataException($"Invalid sample rate {format.SampleRate}.");

        return format;
    }

    private static AudioClip Convert(ReadOnlySpan<byte> body, WavFormat format)
    {
        var bytesPerSample = format.Bits / 8;
        var frames = body.Length / (bytesPerSample * format.Channels);
        var samples = new short[frames * format.Channels];

        switch (format.Bits)
        {
            case 8:
                for (var i = 0; i < samples.Length; i++)
                    samples[i] = (short)((body[i] - 128) << 8);
                break;
            case 16:
                for (var i = 0; i < samples.Length; i++)
                    samples[i] = BinaryPrimitives.ReadInt16LittleEndian(body[(i * 2)..]);
                break;
            default:
                for (var i = 0; i < samples.Length; i++)
                {
                    var value = BinaryPrimitives.ReadSingleLittleEndian(body[(i * 4)..]);
                    samples[i] = (short)
                        Math.Clamp(MathF.Round(value * 32768f), short.MinValue, short.MaxValue);
                }
                break;
        }

        return new AudioClip(samples, format.Channels, format.SampleRate);
    }
}
