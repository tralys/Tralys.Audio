namespace Tralys.Audio;

internal static class Mp3Header
{
    public const int Size = 4;

    public static bool IsMono(ReadOnlySpan<byte> h) => (h[3] & 0xC0) == 0xC0;

    public static bool IsMsStereo(ReadOnlySpan<byte> h) => (h[3] & 0xE0) == 0x60;

    public static bool IsFreeFormat(ReadOnlySpan<byte> h) => (h[2] & 0xF0) == 0;

    public static bool IsCrc(ReadOnlySpan<byte> h) => (h[1] & 1) == 0;

    public static bool HasPadding(ReadOnlySpan<byte> h) => (h[2] & 0x2) != 0;

    public static bool IsMpeg1(ReadOnlySpan<byte> h) => (h[1] & 0x8) != 0;

    public static bool IsNotMpeg25(ReadOnlySpan<byte> h) => (h[1] & 0x10) != 0;

    public static bool HasIntensityStereo(ReadOnlySpan<byte> h) => (h[3] & 0x10) != 0;

    public static bool HasMsStereo(ReadOnlySpan<byte> h) => (h[3] & 0x20) != 0;

    public static int Layer(ReadOnlySpan<byte> h) => (h[1] >> 1) & 3;

    public static int BitrateIndex(ReadOnlySpan<byte> h) => h[2] >> 4;

    public static int SampleRateIndex(ReadOnlySpan<byte> h) => (h[2] >> 2) & 3;

    public static int MySampleRateIndex(ReadOnlySpan<byte> h) =>
        SampleRateIndex(h) + ((((h[1] >> 3) & 1) + ((h[1] >> 4) & 1)) * 3);

    public static bool IsFrame576(ReadOnlySpan<byte> h) => (h[1] & 14) == 2;

    public static bool IsLayer1(ReadOnlySpan<byte> h) => (h[1] & 6) == 6;

    public static bool IsValid(ReadOnlySpan<byte> h) =>
        h[0] == 0xFF
        && ((h[1] & 0xF0) == 0xF0 || (h[1] & 0xFE) == 0xE2)
        && Layer(h) != 0
        && BitrateIndex(h) != 15
        && SampleRateIndex(h) != 3;

    public static bool Matches(ReadOnlySpan<byte> h1, ReadOnlySpan<byte> h2) =>
        IsValid(h2)
        && ((h1[1] ^ h2[1]) & 0xFE) == 0
        && ((h1[2] ^ h2[2]) & 0x0C) == 0
        && IsFreeFormat(h1) == IsFreeFormat(h2);

    public static int BitrateKbps(ReadOnlySpan<byte> h) =>
        2
        * Mp3Tables.HalfRate[((IsMpeg1(h) ? 1 : 0) * 45) + ((Layer(h) - 1) * 15) + BitrateIndex(h)];

    public static int SampleRateHz(ReadOnlySpan<byte> h) =>
        Mp3Tables.SampleRates[SampleRateIndex(h)]
        >> (IsMpeg1(h) ? 0 : 1)
        >> (IsNotMpeg25(h) ? 0 : 1);

    public static int FrameSamples(ReadOnlySpan<byte> h) =>
        IsLayer1(h) ? 384 : 1152 >> (IsFrame576(h) ? 1 : 0);

    public static int FrameBytes(ReadOnlySpan<byte> h, int freeFormatSize)
    {
        var frameBytes = FrameSamples(h) * BitrateKbps(h) * 125 / SampleRateHz(h);
        if (IsLayer1(h))
            frameBytes &= ~3;

        return frameBytes != 0 ? frameBytes : freeFormatSize;
    }

    public static int Padding(ReadOnlySpan<byte> h) => HasPadding(h) ? (IsLayer1(h) ? 4 : 1) : 0;
}
