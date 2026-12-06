namespace Tralys.Audio;

internal sealed class Mp3FrameDecoder
{
    public const int MaxSamplesPerFrame = 1152 * 2;

    private const int MaxFreeFormatFrameSize = 2304;
    private const int MaxFrameSyncMatches = 10;
    private const int MaxBitReservoirBytes = 511;
    private const int MaxLayer3FramePayloadBytes = MaxFreeFormatFrameSize;
    private const int OverlapLength = 9 * 32;
    private const int IstPosLength = 39;

    private readonly float[] _mdctOverlap = new float[2 * OverlapLength];
    private readonly float[] _qmfState = new float[Mp3Synthesis.StateLength];
    private readonly byte[] _header = new byte[Mp3Header.Size];
    private readonly byte[] _reservoir = new byte[MaxBitReservoirBytes];
    private int _reservoirBytes;
    private int _freeFormatBytes;
    private bool _synthesisCleared;

    private readonly byte[] _mainData = new byte[MaxBitReservoirBytes + MaxLayer3FramePayloadBytes];
    private readonly Mp3Granule[] _granules = new Mp3Granule[4];
    private readonly float[] _grbuf = new float[2 * Mp3Layer3.GranuleSamples];
    private readonly float[] _scf = new float[40];
    private readonly float[] _syn = new float[(18 + 15) * 2 * 32];
    private readonly byte[] _istPos = new byte[2 * IstPosLength];

    public readonly record struct FrameInfo(int FrameBytes, int Channels);

    public void Reset() => _header[0] = 0;

    public int DecodeNext(
        ReadOnlySpan<byte> data,
        ref int offset,
        Span<short> pcm,
        out FrameInfo info
    ) => Next(data, ref offset, pcm, decode: true, out info);

    public int SkipNext(ReadOnlySpan<byte> data, ref int offset, out FrameInfo info) =>
        Next(data, ref offset, [], decode: false, out info);

    private int Next(
        ReadOnlySpan<byte> data,
        ref int offset,
        Span<short> pcm,
        bool decode,
        out FrameInfo info
    )
    {
        while (offset < data.Length)
        {
            var samples = Frame(data[offset..], pcm, decode, out info);
            if (samples == 0 && info.FrameBytes == 0)
                break;

            offset += info.FrameBytes;
            if (samples != 0)
                return samples;
        }

        offset = data.Length;
        info = default;
        return 0;
    }

    private int Frame(ReadOnlySpan<byte> mp3, Span<short> pcm, bool decode, out FrameInfo info)
    {
        _istPos.AsSpan().Clear();

        var i = Locate(mp3, out var frameSize);
        if (frameSize == 0 || i + frameSize > mp3.Length)
        {
            info = new FrameInfo(i, 0);
            return 0;
        }

        var header = mp3.Slice(i, Mp3Header.Size);
        header.CopyTo(_header);
        var channels = Mp3Header.IsMono(header) ? 1 : 2;
        info = new FrameInfo(i + frameSize, channels);

        var frame = new Mp3BitReader(mp3.Slice(i + Mp3Header.Size), frameSize - Mp3Header.Size);
        if (Mp3Header.IsCrc(header))
            frame.GetBits(16);

        if (Mp3Header.Layer(header) != 1)
            return 0;

        var mainDataBegin = Mp3Layer3.ReadSideInfo(ref frame, _granules, header);
        if (mainDataBegin < 0 || frame.Position > frame.Limit)
        {
            Reset();
            return 0;
        }

        var mainData = RestoreReservoir(ref frame, mainDataBegin, out var success);
        var granules = Mp3Header.IsMpeg1(header) ? 2 : 1;
        if (success && decode)
        {
            for (var igr = 0; igr < granules; igr++)
            {
                _grbuf.AsSpan().Clear();
                DecodeGranule(ref mainData, igr * channels, channels);
                Mp3Synthesis.SynthGranule(
                    _qmfState,
                    _grbuf,
                    18,
                    channels,
                    pcm[(igr * Mp3Layer3.GranuleSamples * channels)..],
                    _syn
                );
            }

            _synthesisCleared = false;
        }
        else if (success)
        {
            foreach (ref readonly var granule in _granules.AsSpan(0, granules * channels))
                mainData.Position += granule.Part23Length;

            if (!_synthesisCleared)
            {
                _mdctOverlap.AsSpan().Clear();
                _qmfState.AsSpan().Clear();
                _synthesisCleared = true;
            }
        }

        SaveReservoir(in mainData);
        return success ? Mp3Header.FrameSamples(_header) : 0;
    }

    private int Locate(ReadOnlySpan<byte> mp3, out int frameSize)
    {
        frameSize = 0;
        if (mp3.Length > Mp3Header.Size && _header[0] == 0xFF && Mp3Header.Matches(_header, mp3))
        {
            frameSize = Mp3Header.FrameBytes(mp3, _freeFormatBytes) + Mp3Header.Padding(mp3);
            if (
                frameSize != mp3.Length
                && (
                    frameSize + Mp3Header.Size > mp3.Length
                    || !Mp3Header.Matches(mp3, mp3[frameSize..])
                )
            )
                frameSize = 0;
        }

        if (frameSize != 0)
            return 0;

        Clear();
        return FindFrame(mp3, ref _freeFormatBytes, out frameSize);
    }

    private void Clear()
    {
        _mdctOverlap.AsSpan().Clear();
        _qmfState.AsSpan().Clear();
        _header.AsSpan().Clear();
        _reservoir.AsSpan().Clear();
        _reservoirBytes = 0;
        _freeFormatBytes = 0;
        // Scratch too: a corrupt frame reads past the main data and must not see bytes from before a rewind.
        _mainData.AsSpan().Clear();
        _granules.AsSpan().Clear();
    }

    private void DecodeGranule(ref Mp3BitReader bs, int first, int nch)
    {
        ReadOnlySpan<byte> header = _header;
        var granules = _granules.AsSpan(first);

        for (var ch = 0; ch < nch; ch++)
        {
            var layer3GrLimit = bs.Position + granules[ch].Part23Length;
            Mp3Layer3.DecodeScaleFactors(header, IstPos(ch), ref bs, in granules[ch], _scf, ch);
            Mp3Layer3.Huffman(Channel(ch), ref bs, in granules[ch], _scf, layer3GrLimit);
        }

        if (Mp3Header.HasIntensityStereo(header))
            Mp3Layer3.IntensityStereo(_grbuf, IstPos(1), granules, header);
        else if (Mp3Header.IsMsStereo(header))
            Mp3Layer3.MidSideStereo(_grbuf, 0, Mp3Layer3.GranuleSamples);

        for (var ch = 0; ch < nch; ch++)
        {
            ref readonly var gr = ref granules[ch];
            var aaBands = 31;
            var nLongBands =
                (gr.MixedBlockFlag != 0 ? 2 : 0)
                << (Mp3Header.MySampleRateIndex(header) == 2 ? 1 : 0);

            if (gr.ShortSfbCount != 0)
            {
                aaBands = nLongBands - 1;
                Mp3Layer3.Reorder(
                    Channel(ch)[(nLongBands * 18)..],
                    _syn,
                    Mp3Tables.ScaleFactorBands[(gr.SfbOffset + gr.LongSfbCount)..]
                );
            }

            Mp3Layer3.Antialias(Channel(ch), aaBands);
            Mp3Layer3.ImdctGranule(
                Channel(ch),
                _mdctOverlap.AsSpan(ch * OverlapLength, OverlapLength),
                gr.BlockType,
                nLongBands
            );
            Mp3Layer3.ChangeSign(Channel(ch));
        }
    }

    private Span<float> Channel(int ch) =>
        _grbuf.AsSpan(ch * Mp3Layer3.GranuleSamples, Mp3Layer3.GranuleSamples);

    private Span<byte> IstPos(int ch) => _istPos.AsSpan(ch * IstPosLength, IstPosLength);

    private Mp3BitReader RestoreReservoir(
        ref Mp3BitReader frame,
        int mainDataBegin,
        out bool success
    )
    {
        var frameBytes = (frame.Limit - frame.Position) / 8;
        var bytesHave = Math.Min(_reservoirBytes, mainDataBegin);
        _reservoir
            .AsSpan(Math.Max(0, _reservoirBytes - mainDataBegin), bytesHave)
            .CopyTo(_mainData);
        frame.Data.Slice(frame.Position / 8, frameBytes).CopyTo(_mainData.AsSpan(bytesHave));
        success = _reservoirBytes >= mainDataBegin;
        return new Mp3BitReader(_mainData, bytesHave + frameBytes);
    }

    private void SaveReservoir(in Mp3BitReader mainData)
    {
        var pos = (mainData.Position + 7) / 8;
        var remains = (mainData.Limit / 8) - pos;
        if (remains > MaxBitReservoirBytes)
        {
            pos += remains - MaxBitReservoirBytes;
            remains = MaxBitReservoirBytes;
        }

        if (remains > 0)
            _mainData.AsSpan(pos, remains).CopyTo(_reservoir);

        _reservoirBytes = remains;
    }

    private static bool IsNullOrTag(ReadOnlySpan<byte> h, int bytesLeft) =>
        (h[0] == 0 && h[1] == 0 && h[2] == 0 && h[3] == 0)
        || (bytesLeft == 128 && h.StartsWith("TAG"u8));

    private static bool MatchFrame(ReadOnlySpan<byte> hdr, int frameBytes)
    {
        var i = 0;
        for (var nmatch = 0; nmatch < MaxFrameSyncMatches; nmatch++)
        {
            i += Mp3Header.FrameBytes(hdr[i..], frameBytes) + Mp3Header.Padding(hdr[i..]);
            if (i + Mp3Header.Size > hdr.Length)
                return nmatch > 0;
            if (IsNullOrTag(hdr[i..], hdr.Length - i))
                return nmatch > 0;
            if (!Mp3Header.Matches(hdr, hdr[i..]))
                return false;
        }

        return true;
    }

    internal static int FindFrame(
        ReadOnlySpan<byte> mp3,
        ref int freeFormatBytes,
        out int frameBytesOut
    )
    {
        for (var i = 0; i < mp3.Length - Mp3Header.Size; i++)
        {
            var h = mp3[i..];
            if (!Mp3Header.IsValid(h))
                continue;

            var frameBytes = Mp3Header.FrameBytes(h, freeFormatBytes);
            var frameAndPadding = frameBytes + Mp3Header.Padding(h);

            for (
                var k = Mp3Header.Size;
                frameBytes == 0
                    && k < MaxFreeFormatFrameSize
                    && i + (2 * k) < mp3.Length - Mp3Header.Size;
                k++
            )
            {
                if (Mp3Header.Matches(h, h[k..]))
                {
                    var fb = k - Mp3Header.Padding(h);
                    var nextfb = fb + Mp3Header.Padding(h[k..]);
                    if (
                        i + k + nextfb + Mp3Header.Size > mp3.Length
                        || !Mp3Header.Matches(h, h[(k + nextfb)..])
                    )
                        continue;

                    frameAndPadding = k;
                    frameBytes = fb;
                    freeFormatBytes = fb;
                }
            }

            if (
                (frameBytes != 0 && i + frameAndPadding <= mp3.Length && MatchFrame(h, frameBytes))
                || (i == 0 && frameAndPadding == mp3.Length)
            )
            {
                frameBytesOut = frameAndPadding;
                return i;
            }

            freeFormatBytes = 0;
        }

        frameBytesOut = 0;
        return mp3.Length;
    }
}
