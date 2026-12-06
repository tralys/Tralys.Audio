namespace Tralys.Audio;

internal static class Mp3Synthesis
{
    public const int StateLength = 15 * 64;

    public static void SynthGranule(
        Span<float> qmfState,
        Span<float> grbuf,
        int nbands,
        int nch,
        Span<short> pcm,
        Span<float> lins
    )
    {
        for (var i = 0; i < nch; i++)
            DctII(grbuf[(Mp3Layer3.GranuleSamples * i)..], nbands);

        qmfState[..StateLength].CopyTo(lins);
        lins.Slice(StateLength, 64 * nbands).Clear();

        for (var i = 0; i < nbands; i += 2)
            Synth(grbuf, i, pcm, 32 * nch * i, nch, lins, i * 64);

        if (nch == 1)
        {
            for (var i = 0; i < StateLength; i += 2)
                qmfState[i] = lins[(nbands * 64) + i];
        }
        else
        {
            lins.Slice(nbands * 64, StateLength).CopyTo(qmfState);
        }
    }

    private static void DctII(Span<float> grbuf, int n)
    {
        ReadOnlySpan<float> sec = Mp3Tables.DctSecants;
        Span<float> t = stackalloc float[32];

        for (var k = 0; k < n; k++)
        {
            var y = grbuf[k..];
            for (var i = 0; i < 8; i++)
            {
                var x0 = y[i * 18];
                var x1 = y[(15 - i) * 18];
                var x2 = y[(16 + i) * 18];
                var x3 = y[(31 - i) * 18];
                var t0 = x0 + x3;
                var t1 = x1 + x2;
                var t2 = (x1 - x2) * sec[3 * i];
                var t3 = (x0 - x3) * sec[(3 * i) + 1];
                t[i] = t0 + t1;
                t[8 + i] = (t0 - t1) * sec[(3 * i) + 2];
                t[16 + i] = t3 + t2;
                t[24 + i] = (t3 - t2) * sec[(3 * i) + 2];
            }

            for (var i = 0; i < 4; i++)
                Dct8(t.Slice(i * 8, 8));

            var at = 0;
            for (var i = 0; i < 7; i++, at += 4 * 18)
            {
                y[at] = t[i];
                y[at + 18] = t[16 + i] + t[24 + i] + t[24 + i + 1];
                y[at + 36] = t[8 + i] + t[8 + i + 1];
                y[at + 54] = t[16 + i + 1] + t[24 + i] + t[24 + i + 1];
            }

            y[at] = t[7];
            y[at + 18] = t[16 + 7] + t[24 + 7];
            y[at + 36] = t[8 + 7];
            y[at + 54] = t[24 + 7];
        }
    }

    private static void Dct8(Span<float> x)
    {
        var x0 = x[0];
        var x1 = x[1];
        var x2 = x[2];
        var x3 = x[3];
        var x4 = x[4];
        var x5 = x[5];
        var x6 = x[6];
        var x7 = x[7];
        var xt = x0 - x7;
        x0 += x7;
        x7 = x1 - x6;
        x1 += x6;
        x6 = x2 - x5;
        x2 += x5;
        x5 = x3 - x4;
        x3 += x4;
        x4 = x0 - x3;
        x0 += x3;
        x3 = x1 - x2;
        x1 += x2;
        x[0] = x0 + x1;
        x[4] = (x0 - x1) * 0.70710677f;
        x5 += x6;
        x6 = (x6 + x7) * 0.70710677f;
        x7 += xt;
        x3 = (x3 + x4) * 0.70710677f;
        x5 -= x7 * 0.198912367f;
        x7 += x5 * 0.382683432f;
        x5 -= x7 * 0.198912367f;
        x0 = xt - x6;
        xt += x6;
        x[1] = (xt + x7) * 0.50979561f;
        x[2] = (x4 + x3) * 0.54119611f;
        x[3] = (x0 - x5) * 0.60134488f;
        x[5] = (x0 + x5) * 0.89997619f;
        x[6] = (x4 - x3) * 1.30656302f;
        x[7] = (xt - x7) * 2.56291556f;
    }

    private static short ScalePcm(float sample)
    {
        if (sample >= 32766.5f)
            return 32767;
        if (sample <= -32767.5f)
            return -32768;

        var s = (short)(sample + 0.5f);
        return s < 0 ? (short)(s - 1) : s;
    }

    private static void SynthPair(Span<short> pcm, int at, int nch, ReadOnlySpan<float> lins, int z)
    {
        float a;
        a = (lins[z + (14 * 64)] - lins[z]) * 29;
        a += (lins[z + (1 * 64)] + lins[z + (13 * 64)]) * 213;
        a += (lins[z + (12 * 64)] - lins[z + (2 * 64)]) * 459;
        a += (lins[z + (3 * 64)] + lins[z + (11 * 64)]) * 2037;
        a += (lins[z + (10 * 64)] - lins[z + (4 * 64)]) * 5153;
        a += (lins[z + (5 * 64)] + lins[z + (9 * 64)]) * 6574;
        a += (lins[z + (8 * 64)] - lins[z + (6 * 64)]) * 37489;
        a += lins[z + (7 * 64)] * 75038;
        pcm[at] = ScalePcm(a);

        z += 2;
        a = lins[z + (14 * 64)] * 104;
        a += lins[z + (12 * 64)] * 1567;
        a += lins[z + (10 * 64)] * 9727;
        a += lins[z + (8 * 64)] * 64019;
        a += lins[z + (6 * 64)] * -9975;
        a += lins[z + (4 * 64)] * -45;
        a += lins[z + (2 * 64)] * 146;
        a += lins[z] * -5;
        pcm[at + (16 * nch)] = ScalePcm(a);
    }

    private static void Synth(
        ReadOnlySpan<float> grbuf,
        int xl,
        Span<short> pcm,
        int dstl,
        int nch,
        Span<float> lins,
        int at
    )
    {
        ReadOnlySpan<float> win = Mp3Tables.SynthWindow;
        var xr = xl + (Mp3Layer3.GranuleSamples * (nch - 1));
        var dstr = dstl + (nch - 1);
        var zlin = at + StateLength;
        var w = 0;
        Span<float> a = stackalloc float[4];
        Span<float> b = stackalloc float[4];

        lins[zlin + (4 * 15)] = grbuf[xl + (18 * 16)];
        lins[zlin + (4 * 15) + 1] = grbuf[xr + (18 * 16)];
        lins[zlin + (4 * 15) + 2] = grbuf[xl];
        lins[zlin + (4 * 15) + 3] = grbuf[xr];

        lins[zlin + (4 * 31)] = grbuf[xl + 1 + (18 * 16)];
        lins[zlin + (4 * 31) + 1] = grbuf[xr + 1 + (18 * 16)];
        lins[zlin + (4 * 31) + 2] = grbuf[xl + 1];
        lins[zlin + (4 * 31) + 3] = grbuf[xr + 1];

        SynthPair(pcm, dstr, nch, lins, at + (4 * 15) + 1);
        SynthPair(pcm, dstr + (32 * nch), nch, lins, at + (4 * 15) + 64 + 1);
        SynthPair(pcm, dstl, nch, lins, at + (4 * 15));
        SynthPair(pcm, dstl + (32 * nch), nch, lins, at + (4 * 15) + 64);

        for (var i = 14; i >= 0; i--)
        {
            lins[zlin + (4 * i)] = grbuf[xl + (18 * (31 - i))];
            lins[zlin + (4 * i) + 1] = grbuf[xr + (18 * (31 - i))];
            lins[zlin + (4 * i) + 2] = grbuf[xl + 1 + (18 * (31 - i))];
            lins[zlin + (4 * i) + 3] = grbuf[xr + 1 + (18 * (31 - i))];
            lins[zlin + (4 * (i + 16))] = grbuf[xl + 1 + (18 * (1 + i))];
            lins[zlin + (4 * (i + 16)) + 1] = grbuf[xr + 1 + (18 * (1 + i))];
            lins[zlin + (4 * (i - 16)) + 2] = grbuf[xl + (18 * (1 + i))];
            lins[zlin + (4 * (i - 16)) + 3] = grbuf[xr + (18 * (1 + i))];

            for (var k = 0; k < 8; k++)
            {
                var w0 = win[w++];
                var w1 = win[w++];
                var vz = zlin + (4 * i) - (k * 64);
                var vy = zlin + (4 * i) - ((15 - k) * 64);
                for (var j = 0; j < 4; j++)
                {
                    var z = lins[vz + j];
                    var y = lins[vy + j];
                    if (k == 0)
                    {
                        b[j] = (z * w1) + (y * w0);
                        a[j] = (z * w0) - (y * w1);
                    }
                    else if ((k & 1) != 0)
                    {
                        b[j] += (z * w1) + (y * w0);
                        a[j] += (y * w1) - (z * w0);
                    }
                    else
                    {
                        b[j] += (z * w1) + (y * w0);
                        a[j] += (z * w0) - (y * w1);
                    }
                }
            }

            pcm[dstr + ((15 - i) * nch)] = ScalePcm(a[1]);
            pcm[dstr + ((17 + i) * nch)] = ScalePcm(b[1]);
            pcm[dstl + ((15 - i) * nch)] = ScalePcm(a[0]);
            pcm[dstl + ((17 + i) * nch)] = ScalePcm(b[0]);
            pcm[dstr + ((47 - i) * nch)] = ScalePcm(a[3]);
            pcm[dstr + ((49 + i) * nch)] = ScalePcm(b[3]);
            pcm[dstl + ((47 - i) * nch)] = ScalePcm(a[2]);
            pcm[dstl + ((49 + i) * nch)] = ScalePcm(b[2]);
        }
    }
}
