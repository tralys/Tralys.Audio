namespace Tralys.Audio;

internal ref struct Mp3BitReader(ReadOnlySpan<byte> data, int bytes)
{
    public readonly ReadOnlySpan<byte> Data = data;
    public readonly int Limit = bytes * 8;
    public int Position;

    public uint GetBits(int n)
    {
        var s = Position & 7;
        var shl = n + s;
        var p = Position >> 3;
        if ((Position += n) > Limit)
            return 0;

        uint cache = 0;
        var next = (uint)(Data[p++] & (255 >> s));
        while ((shl -= 8) > 0)
        {
            cache |= next << shl;
            next = Data[p++];
        }

        return cache | (next >> -shl);
    }
}
