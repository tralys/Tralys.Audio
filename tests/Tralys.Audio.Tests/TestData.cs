using System.Buffers.Binary;
using System.Text;

namespace Tralys.Audio.Tests;

internal static class TestData
{
    internal static byte[] Vector(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Vectors", name));

    internal static byte[] Wav(params ReadOnlySpan<(string Id, byte[] Body)> chunks)
    {
        var wav = new List<byte>();
        wav.AddRange("RIFF"u8);
        wav.AddRange(new byte[4]);
        wav.AddRange("WAVE"u8);
        foreach (var (id, body) in chunks)
        {
            wav.AddRange(Encoding.ASCII.GetBytes(id));
            wav.AddRange(LittleEndian(body.Length));
            wav.AddRange(body);
            if ((body.Length & 1) != 0)
                wav.Add(0);
        }

        var bytes = wav.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), bytes.Length - 8);
        return bytes;
    }

    internal static byte[] Format(int channels, int sampleRate, int bits)
    {
        var body = new byte[16];
        BinaryPrimitives.WriteUInt16LittleEndian(body, 1);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2), (ushort)channels);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(4), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(8), sampleRate * channels * bits / 8);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(12), (ushort)(channels * bits / 8));
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(14), (ushort)bits);
        return body;
    }

    internal static byte[] Pcm16(short[] samples)
    {
        var body = new byte[samples.Length * 2];
        for (var i = 0; i < samples.Length; i++)
            BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(i * 2), samples[i]);
        return body;
    }

    private static byte[] LittleEndian(int value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        return bytes;
    }
}
