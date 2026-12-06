using System.Runtime.CompilerServices;

namespace Tralys.Audio;

internal struct Mp3Granule
{
    public int SfbOffset;
    public int Part23Length;
    public int BigValues;
    public int ScalefacCompress;
    public int GlobalGain;
    public int BlockType;
    public int MixedBlockFlag;
    public int LongSfbCount;
    public int ShortSfbCount;
    public Mp3Triple TableSelect;
    public Mp3Triple RegionCount;
    public Mp3Triple SubblockGain;
    public int Preflag;
    public int ScalefacScale;
    public int Count1Table;
    public int Scfsi;
}

[InlineArray(3)]
internal struct Mp3Triple
{
    private int _element;
}
