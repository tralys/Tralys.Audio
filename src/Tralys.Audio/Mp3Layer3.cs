namespace Tralys.Audio;

internal static class Mp3Layer3
{
    public const int GranuleSamples = 576;
    public const int ShortBlockType = 2;
    public const int StopBlockType = 3;

    private const int ShortSfbOffset = 184;
    private const int MixedSfbOffset = 504;
    private const int BitsDequantizerOut = -1;
    private const int MaxScf = 255 + (BitsDequantizerOut * 4) - 210;
    private const int MaxScfi = (MaxScf + 3) & ~3;

    public static int ReadSideInfo(
        ref Mp3BitReader bs,
        Span<Mp3Granule> granules,
        ReadOnlySpan<byte> header
    )
    {
        uint tables;
        uint scfsi = 0;
        int mainDataBegin;
        var part23Sum = 0;
        var mpeg1 = Mp3Header.IsMpeg1(header);
        var mono = Mp3Header.IsMono(header);
        var grCount = mono ? 1 : 2;
        var srIndex = Mp3Header.MySampleRateIndex(header);
        srIndex -= srIndex != 0 ? 1 : 0;

        if (mpeg1)
        {
            grCount *= 2;
            mainDataBegin = (int)bs.GetBits(9);
            scfsi = bs.GetBits(7 + grCount);
        }
        else
        {
            mainDataBegin = (int)(bs.GetBits(8 + grCount) >> grCount);
        }

        var g = 0;
        do
        {
            ref var gr = ref granules[g++];
            if (mono)
                scfsi <<= 4;

            gr.Part23Length = (int)bs.GetBits(12);
            part23Sum += gr.Part23Length;
            gr.BigValues = (int)bs.GetBits(9);
            if (gr.BigValues > 288)
                return -1;

            gr.GlobalGain = (int)bs.GetBits(8);
            gr.ScalefacCompress = (int)bs.GetBits(mpeg1 ? 4 : 9);
            gr.SfbOffset = srIndex * 23;
            gr.LongSfbCount = 22;
            gr.ShortSfbCount = 0;
            if (bs.GetBits(1) != 0)
            {
                gr.BlockType = (int)bs.GetBits(2);
                if (gr.BlockType == 0)
                    return -1;

                gr.MixedBlockFlag = (int)bs.GetBits(1);
                gr.RegionCount[0] = 7;
                gr.RegionCount[1] = 255;
                if (gr.BlockType == ShortBlockType)
                {
                    scfsi &= 0x0F0F;
                    if (gr.MixedBlockFlag == 0)
                    {
                        gr.RegionCount[0] = 8;
                        gr.SfbOffset = ShortSfbOffset + (srIndex * 40);
                        gr.LongSfbCount = 0;
                        gr.ShortSfbCount = 39;
                    }
                    else
                    {
                        gr.SfbOffset = MixedSfbOffset + (srIndex * 40);
                        gr.LongSfbCount = mpeg1 ? 8 : 6;
                        gr.ShortSfbCount = 30;
                    }
                }

                tables = bs.GetBits(10) << 5;
                gr.SubblockGain[0] = (int)bs.GetBits(3);
                gr.SubblockGain[1] = (int)bs.GetBits(3);
                gr.SubblockGain[2] = (int)bs.GetBits(3);
            }
            else
            {
                gr.BlockType = 0;
                gr.MixedBlockFlag = 0;
                tables = bs.GetBits(15);
                gr.RegionCount[0] = (int)bs.GetBits(4);
                gr.RegionCount[1] = (int)bs.GetBits(3);
                gr.RegionCount[2] = 255;
            }

            gr.TableSelect[0] = (int)(tables >> 10);
            gr.TableSelect[1] = (int)((tables >> 5) & 31);
            gr.TableSelect[2] = (int)(tables & 31);
            gr.Preflag = mpeg1 ? (int)bs.GetBits(1) : (gr.ScalefacCompress >= 500 ? 1 : 0);
            gr.ScalefacScale = (int)bs.GetBits(1);
            gr.Count1Table = (int)bs.GetBits(1);
            gr.Scfsi = (int)((scfsi >> 12) & 15);
            scfsi <<= 4;
        } while (--grCount != 0);

        if (part23Sum + bs.Position > bs.Limit + (mainDataBegin * 8))
            return -1;

        return mainDataBegin;
    }

    public static void DecodeScaleFactors(
        ReadOnlySpan<byte> header,
        Span<byte> istPos,
        ref Mp3BitReader bs,
        in Mp3Granule gr,
        Span<float> scf,
        int ch
    )
    {
        var row = (gr.ShortSfbCount != 0 ? 1 : 0) + (gr.LongSfbCount == 0 ? 1 : 0);
        var partition = Mp3Tables.ScfPartitions.Slice(row * 28, 28);
        Span<byte> scfSize = stackalloc byte[4];
        Span<byte> iscf = stackalloc byte[40];
        var scfShift = gr.ScalefacScale + 1;
        var scfsi = gr.Scfsi;

        if (Mp3Header.IsMpeg1(header))
        {
            int part = Mp3Tables.ScfcDecode[gr.ScalefacCompress];
            scfSize[1] = scfSize[0] = (byte)(part >> 2);
            scfSize[3] = scfSize[2] = (byte)(part & 3);
        }
        else
        {
            var ist = Mp3Header.HasIntensityStereo(header) && ch != 0 ? 1 : 0;
            var sfc = gr.ScalefacCompress >> ist;
            int k;
            for (k = ist * 3 * 4; sfc >= 0; k += 4)
            {
                var modprod = 1;
                for (var i = 3; i >= 0; i--)
                {
                    scfSize[i] = (byte)(sfc / modprod % Mp3Tables.ScfModulus[k + i]);
                    modprod *= Mp3Tables.ScfModulus[k + i];
                }

                sfc -= modprod;
            }

            partition = partition[k..];
            scfsi = -16;
        }

        ReadScaleFactors(iscf, istPos, scfSize, partition, ref bs, scfsi);

        if (gr.ShortSfbCount != 0)
        {
            var sh = 3 - scfShift;
            for (var i = 0; i < gr.ShortSfbCount; i += 3)
            {
                iscf[gr.LongSfbCount + i + 0] += (byte)(gr.SubblockGain[0] << sh);
                iscf[gr.LongSfbCount + i + 1] += (byte)(gr.SubblockGain[1] << sh);
                iscf[gr.LongSfbCount + i + 2] += (byte)(gr.SubblockGain[2] << sh);
            }
        }
        else if (gr.Preflag != 0)
        {
            for (var i = 0; i < 10; i++)
                iscf[11 + i] += Mp3Tables.Preamp[i];
        }

        var gainExp =
            gr.GlobalGain + (BitsDequantizerOut * 4) - 210 - (Mp3Header.IsMsStereo(header) ? 2 : 0);
        var gain = LdexpQ2(1 << (MaxScfi / 4), MaxScfi - gainExp);
        for (var i = 0; i < gr.LongSfbCount + gr.ShortSfbCount; i++)
            scf[i] = LdexpQ2(gain, iscf[i] << scfShift);
    }

    private static void ReadScaleFactors(
        scoped Span<byte> scf,
        Span<byte> istPos,
        scoped ReadOnlySpan<byte> scfSize,
        ReadOnlySpan<byte> scfCount,
        ref Mp3BitReader bs,
        int scfsi
    )
    {
        var at = 0;
        for (var i = 0; i < 4 && scfCount[i] != 0; i++, scfsi *= 2)
        {
            int count = scfCount[i];
            if ((scfsi & 8) != 0)
            {
                istPos.Slice(at, count).CopyTo(scf[at..]);
            }
            else
            {
                int bits = scfSize[i];
                if (bits == 0)
                {
                    scf.Slice(at, count).Clear();
                    istPos.Slice(at, count).Clear();
                }
                else
                {
                    var maxScf = scfsi < 0 ? (1 << bits) - 1 : -1;
                    for (var k = 0; k < count; k++)
                    {
                        var s = (int)bs.GetBits(bits);
                        istPos[at + k] = (byte)(s == maxScf ? -1 : s);
                        scf[at + k] = (byte)s;
                    }
                }
            }

            at += count;
        }

        scf[at] = scf[at + 1] = scf[at + 2] = 0;
    }

    private static float LdexpQ2(float y, int expQ2)
    {
        int e;
        do
        {
            e = Math.Min(30 * 4, expQ2);
            y *= Mp3Tables.ExpFrac[e & 3] * (1 << 30 >> (e >> 2));
        } while ((expQ2 -= e) > 0);

        return y;
    }

    private static float Pow43(int x)
    {
        if (x < 129)
            return Mp3Tables.Pow43[16 + x];

        var mult = 256;
        if (x < 1024)
        {
            mult = 16;
            x <<= 3;
        }

        var sign = (2 * x) & 64;
        var frac = (float)((x & 63) - sign) / ((x & ~63) + sign);
        return Mp3Tables.Pow43[16 + ((x + sign) >> 6)]
            * (1f + (frac * ((4f / 3) + (frac * (2f / 9)))))
            * mult;
    }

    public static void Huffman(
        Span<float> dst,
        ref Mp3BitReader bs,
        in Mp3Granule gr,
        ReadOnlySpan<float> scf,
        int layer3GrLimit
    )
    {
        ReadOnlySpan<short> tabs = Mp3Tables.HuffmanTables;
        var sfb = Mp3Tables.ScaleFactorBands[gr.SfbOffset..];
        var bits = new HuffmanBits(bs.Data, bs.Position);
        var one = 0f;
        var ireg = 0;
        var bigValCnt = gr.BigValues;
        var band = 0;
        var factor = 0;
        var d = 0;
        int np;

        while (bigValCnt > 0)
        {
            var tabNum = gr.TableSelect[ireg];
            var sfbCnt = gr.RegionCount[ireg++];
            int codebook = Mp3Tables.HuffmanTableIndex[tabNum];
            int linbits = Mp3Tables.LinBits[tabNum];
            do
            {
                np = sfb[band++] / 2;
                var pairs = Math.Min(bigValCnt, np);
                one = scf[factor++];
                do
                {
                    var w = 5;
                    int leaf = tabs[codebook + (int)bits.Peek(w)];
                    while (leaf < 0)
                    {
                        bits.Flush(w);
                        w = leaf & 7;
                        leaf = tabs[codebook + (int)bits.Peek(w) - (leaf >> 3)];
                    }

                    bits.Flush(leaf >> 8);

                    for (var j = 0; j < 2; j++, d++, leaf >>= 4)
                    {
                        var lsb = leaf & 0x0F;
                        if (lsb == 15 && linbits != 0)
                        {
                            lsb += (int)bits.Peek(linbits);
                            bits.Flush(linbits);
                            bits.Refill();
                            dst[d] = one * Pow43(lsb) * (bits.Peek(1) != 0 ? -1 : 1);
                        }
                        else
                        {
                            dst[d] = Mp3Tables.Pow43[16 + lsb - (16 * (int)bits.Peek(1))] * one;
                        }

                        bits.Flush(lsb != 0 ? 1 : 0);
                    }

                    bits.Refill();
                } while (--pairs != 0);
            } while ((bigValCnt -= np) > 0 && --sfbCnt >= 0);
        }

        var count1 = gr.Count1Table != 0 ? Mp3Tables.Count1B : Mp3Tables.Count1A;
        for (np = 1 - bigValCnt; ; d += 4)
        {
            int leaf = count1[(int)bits.Peek(4)];
            if ((leaf & 8) == 0)
                leaf = count1[(leaf >> 3) + (int)((bits.Cache << 4) >> (32 - (leaf & 3)))];

            bits.Flush(leaf & 7);
            if (bits.Position > layer3GrLimit)
                break;

            if (--np == 0)
            {
                np = sfb[band++] / 2;
                if (np == 0)
                    break;

                one = scf[factor++];
            }

            if ((leaf & 128) != 0)
                dst[d] = bits.TakeSign(one);
            if ((leaf & 64) != 0)
                dst[d + 1] = bits.TakeSign(one);

            if (--np == 0)
            {
                np = sfb[band++] / 2;
                if (np == 0)
                    break;

                one = scf[factor++];
            }

            if ((leaf & 32) != 0)
                dst[d + 2] = bits.TakeSign(one);
            if ((leaf & 16) != 0)
                dst[d + 3] = bits.TakeSign(one);

            bits.Refill();
        }

        bs.Position = layer3GrLimit;
    }

    public static void MidSideStereo(Span<float> buf, int at, int n)
    {
        for (var i = at; i < at + n; i++)
        {
            var a = buf[i];
            var b = buf[i + GranuleSamples];
            buf[i] = a + b;
            buf[i + GranuleSamples] = a - b;
        }
    }

    private static void IntensityStereoBand(Span<float> buf, int at, int n, float kl, float kr)
    {
        for (var i = at; i < at + n; i++)
        {
            buf[i + GranuleSamples] = buf[i] * kr;
            buf[i] = buf[i] * kl;
        }
    }

    private static void StereoTopBand(
        ReadOnlySpan<float> right,
        ReadOnlySpan<byte> sfb,
        int nbands,
        Span<int> maxBand
    )
    {
        maxBand[0] = maxBand[1] = maxBand[2] = -1;

        var at = 0;
        for (var i = 0; i < nbands; i++)
        {
            for (var k = 0; k < sfb[i]; k += 2)
            {
                if (right[at + k] != 0 || right[at + k + 1] != 0)
                {
                    maxBand[i % 3] = i;
                    break;
                }
            }

            at += sfb[i];
        }
    }

    private static void StereoProcess(
        Span<float> buf,
        ReadOnlySpan<byte> istPos,
        ReadOnlySpan<byte> sfb,
        ReadOnlySpan<byte> header,
        ReadOnlySpan<int> maxBand,
        int mpeg2Sh
    )
    {
        var mpeg1 = Mp3Header.IsMpeg1(header);
        var msStereo = Mp3Header.HasMsStereo(header);
        var maxPos = mpeg1 ? 7u : 64u;

        var at = 0;
        for (var i = 0; sfb[i] != 0; i++)
        {
            uint ipos = istPos[i];
            if (i > maxBand[i % 3] && ipos < maxPos)
            {
                var s = msStereo ? 1.41421356f : 1f;
                float kl;
                float kr;
                if (mpeg1)
                {
                    kl = Mp3Tables.Pan[(int)(2 * ipos)];
                    kr = Mp3Tables.Pan[(int)((2 * ipos) + 1)];
                }
                else
                {
                    kl = 1;
                    kr = LdexpQ2(1, (int)((ipos + 1) >> 1 << mpeg2Sh));
                    if ((ipos & 1) != 0)
                    {
                        kl = kr;
                        kr = 1;
                    }
                }

                IntensityStereoBand(buf, at, sfb[i], kl * s, kr * s);
            }
            else if (msStereo)
            {
                MidSideStereo(buf, at, sfb[i]);
            }

            at += sfb[i];
        }
    }

    public static void IntensityStereo(
        Span<float> buf,
        Span<byte> istPos,
        ReadOnlySpan<Mp3Granule> gr,
        ReadOnlySpan<byte> header
    )
    {
        Span<int> maxBand = stackalloc int[3];
        var sfb = Mp3Tables.ScaleFactorBands[gr[0].SfbOffset..];
        var nSfb = gr[0].LongSfbCount + gr[0].ShortSfbCount;
        var maxBlocks = gr[0].ShortSfbCount != 0 ? 3 : 1;

        StereoTopBand(buf[GranuleSamples..], sfb, nSfb, maxBand);
        if (gr[0].LongSfbCount != 0)
            maxBand[0] =
                maxBand[1] =
                maxBand[2] =
                    Math.Max(Math.Max(maxBand[0], maxBand[1]), maxBand[2]);

        for (var i = 0; i < maxBlocks; i++)
        {
            var defaultPos = Mp3Header.IsMpeg1(header) ? 3 : 0;
            var itop = nSfb - maxBlocks + i;
            var prev = itop - maxBlocks;
            istPos[itop] = (byte)(maxBand[i] >= prev ? defaultPos : istPos[prev]);
        }

        StereoProcess(buf, istPos, sfb, header, maxBand, gr[1].ScalefacCompress & 1);
    }

    public static void Reorder(Span<float> grbuf, Span<float> scratch, ReadOnlySpan<byte> sfb)
    {
        var src = 0;
        var dst = 0;
        for (int len; (len = sfb[0]) != 0; sfb = sfb[3..], src += 2 * len)
        {
            for (var i = 0; i < len; i++, src++)
            {
                scratch[dst++] = grbuf[src];
                scratch[dst++] = grbuf[src + len];
                scratch[dst++] = grbuf[src + (2 * len)];
            }
        }

        scratch[..dst].CopyTo(grbuf);
    }

    public static void Antialias(Span<float> grbuf, int nbands)
    {
        ReadOnlySpan<float> aa = Mp3Tables.Antialias;
        for (var at = 0; nbands > 0; nbands--, at += 18)
        {
            for (var i = 0; i < 8; i++)
            {
                var u = grbuf[at + 18 + i];
                var d = grbuf[at + 17 - i];
                grbuf[at + 18 + i] = (u * aa[i]) - (d * aa[8 + i]);
                grbuf[at + 17 - i] = (u * aa[8 + i]) + (d * aa[i]);
            }
        }
    }

    private static void Dct3x9(Span<float> y)
    {
        var s0 = y[0];
        var s2 = y[2];
        var s4 = y[4];
        var s6 = y[6];
        var s8 = y[8];
        var t0 = s0 + (s6 * 0.5f);
        s0 -= s6;
        var t4 = (s4 + s2) * 0.93969262f;
        var t2 = (s8 + s2) * 0.76604444f;
        s6 = (s4 - s8) * 0.17364818f;
        s4 += s8 - s2;

        s2 = s0 - (s4 * 0.5f);
        y[4] = s4 + s0;
        s8 = t0 - t2 + s6;
        s0 = t0 - t4 + t2;
        s4 = t0 + t4 - s6;

        var s1 = y[1];
        var s3 = y[3];
        var s5 = y[5];
        var s7 = y[7];

        s3 *= 0.86602540f;
        t0 = (s5 + s1) * 0.98480775f;
        t4 = (s5 - s7) * 0.34202014f;
        t2 = (s1 + s7) * 0.64278761f;
        s1 = (s1 - s5 - s7) * 0.86602540f;

        s5 = t0 - s3 - t2;
        s7 = t4 - s3 - t0;
        s3 = t4 + s3 - t2;

        y[0] = s4 - s7;
        y[1] = s2 + s1;
        y[2] = s0 - s3;
        y[3] = s8 + s5;
        y[5] = s8 - s5;
        y[6] = s0 + s3;
        y[7] = s2 - s1;
        y[8] = s4 + s7;
    }

    private static void Imdct36(
        Span<float> grbuf,
        Span<float> overlap,
        ReadOnlySpan<float> window,
        int nbands
    )
    {
        ReadOnlySpan<float> twid9 = Mp3Tables.Twiddle9;
        Span<float> co = stackalloc float[9];
        Span<float> si = stackalloc float[9];

        for (var j = 0; j < nbands; j++)
        {
            var g = grbuf.Slice(j * 18, 18);
            var ov = overlap.Slice(j * 9, 9);
            co[0] = -g[0];
            si[0] = g[17];
            for (var i = 0; i < 4; i++)
            {
                si[8 - (2 * i)] = g[(4 * i) + 1] - g[(4 * i) + 2];
                co[1 + (2 * i)] = g[(4 * i) + 1] + g[(4 * i) + 2];
                si[7 - (2 * i)] = g[(4 * i) + 4] - g[(4 * i) + 3];
                co[2 + (2 * i)] = -(g[(4 * i) + 3] + g[(4 * i) + 4]);
            }

            Dct3x9(co);
            Dct3x9(si);

            si[1] = -si[1];
            si[3] = -si[3];
            si[5] = -si[5];
            si[7] = -si[7];

            for (var i = 0; i < 9; i++)
            {
                var ovl = ov[i];
                var sum = (co[i] * twid9[9 + i]) + (si[i] * twid9[i]);
                ov[i] = (co[i] * twid9[i]) - (si[i] * twid9[9 + i]);
                g[i] = (ovl * window[i]) - (sum * window[9 + i]);
                g[17 - i] = (ovl * window[9 + i]) + (sum * window[i]);
            }
        }
    }

    private static (float, float, float) Idct3(float x0, float x1, float x2)
    {
        var m1 = x1 * 0.86602540f;
        var a1 = x0 - (x2 * 0.5f);
        return (a1 + m1, x0 + x2, a1 - m1);
    }

    private static void Imdct12(ReadOnlySpan<float> x, Span<float> dst, Span<float> overlap)
    {
        ReadOnlySpan<float> twid3 = Mp3Tables.Twiddle3;
        var (co0, co1, co2) = Idct3(-x[0], x[6] + x[3], x[12] + x[9]);
        var (si0, si1, si2) = Idct3(x[15], x[12] - x[9], x[6] - x[3]);
        ReadOnlySpan<float> co = [co0, co1, co2];
        ReadOnlySpan<float> si = [si0, -si1, si2];

        for (var i = 0; i < 3; i++)
        {
            var ovl = overlap[i];
            var sum = (co[i] * twid3[3 + i]) + (si[i] * twid3[i]);
            overlap[i] = (co[i] * twid3[i]) - (si[i] * twid3[3 + i]);
            dst[i] = (ovl * twid3[2 - i]) - (sum * twid3[5 - i]);
            dst[5 - i] = (ovl * twid3[5 - i]) + (sum * twid3[2 - i]);
        }
    }

    private static void ImdctShort(Span<float> grbuf, Span<float> overlap, int nbands)
    {
        Span<float> tmp = stackalloc float[18];
        for (var b = 0; b < nbands; b++)
        {
            var g = grbuf.Slice(b * 18, 18);
            var ov = overlap.Slice(b * 9, 9);
            g.CopyTo(tmp);
            ov[..6].CopyTo(g);
            Imdct12(tmp, g[6..], ov[6..]);
            Imdct12(tmp[1..], g[12..], ov[6..]);
            Imdct12(tmp[2..], ov, ov[6..]);
        }
    }

    public static void ChangeSign(Span<float> grbuf)
    {
        for (int b = 0, at = 18; b < 32; b += 2, at += 36)
        {
            for (var i = 1; i < 18; i += 2)
                grbuf[at + i] = -grbuf[at + i];
        }
    }

    public static void ImdctGranule(
        Span<float> grbuf,
        Span<float> overlap,
        int blockType,
        int nLongBands
    )
    {
        ReadOnlySpan<float> window = Mp3Tables.MdctWindow;
        if (nLongBands != 0)
        {
            Imdct36(grbuf, overlap, window[..18], nLongBands);
            grbuf = grbuf[(18 * nLongBands)..];
            overlap = overlap[(9 * nLongBands)..];
        }

        if (blockType == ShortBlockType)
            ImdctShort(grbuf, overlap, 32 - nLongBands);
        else
            Imdct36(
                grbuf,
                overlap,
                window.Slice(blockType == StopBlockType ? 18 : 0, 18),
                32 - nLongBands
            );
    }

    private ref struct HuffmanBits
    {
        private readonly ReadOnlySpan<byte> _data;
        private uint _cache;
        private int _next;
        private int _shift;

        public HuffmanBits(ReadOnlySpan<byte> data, int position)
        {
            _data = data;
            _next = position / 8;
            _cache =
                (
                    (
                        (
                            (((ByteAt(data, _next) * 256u) + ByteAt(data, _next + 1)) * 256u)
                            + ByteAt(data, _next + 2)
                        ) * 256u
                    ) + ByteAt(data, _next + 3)
                ) << (position & 7);
            _shift = (position & 7) - 8;
            _next += 4;
        }

        public readonly uint Cache => _cache;

        public readonly int Position => (_next * 8) - 24 + _shift;

        public readonly uint Peek(int n) => _cache >> (32 - n);

        public void Flush(int n)
        {
            _cache <<= n;
            _shift += n;
        }

        public void Refill()
        {
            while (_shift >= 0)
            {
                _cache |= ByteAt(_data, _next++) << _shift;
                _shift -= 8;
            }
        }

        public float TakeSign(float one)
        {
            var value = (int)_cache < 0 ? -one : one;
            Flush(1);
            return value;
        }

        // The 32-bit lookahead runs past the end of the main data.
        private static uint ByteAt(ReadOnlySpan<byte> data, int index) =>
            (uint)index < (uint)data.Length ? data[index] : 0u;
    }
}
