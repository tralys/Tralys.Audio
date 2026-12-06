using System.Buffers.Binary;
using TUnit.Assertions.Enums;

namespace Tralys.Audio.Tests;

public sealed class Mp3DecoderTests
{
    [Test]
    [Arguments("mono-22050", 1, 22050)]
    [Arguments("stereo-44100-id3", 2, 44100)]
    public async Task Decoding_stays_within_one_lsb_of_minimp3(
        string vector,
        int channels,
        int sampleRate
    )
    {
        var clip = Mp3Decoder.DecodeAll(TestData.Vector(vector + ".mp3"));
        var reference = ReadPcm(vector + ".pcm");

        await Assert
            .That((clip.Channels, clip.SampleRate, clip.Samples.Length))
            .IsEqualTo((channels, sampleRate, reference.Length));
        await Assert.That(MaxDifference(clip, reference)).IsLessThanOrEqualTo(1);
    }

    [Test]
    public async Task Streaming_in_odd_chunks_and_after_rewinds_matches_the_whole_decode()
    {
        var mp3 = TestData.Vector("stereo-44100-id3.mp3");
        var whole = Mp3Decoder.DecodeAll(mp3).Samples.ToArray();
        var decoder = new Mp3Decoder(mp3);

        var streamed = ReadToEnd(decoder);
        decoder.Rewind();
        decoder.ReadFrames(new short[whole.Length / 2]);
        decoder.Rewind();
        var rewound = ReadToEnd(decoder);

        await Assert.That(streamed).IsEquivalentTo(whole, CollectionOrdering.Matching);
        await Assert.That(rewound).IsEquivalentTo(whole, CollectionOrdering.Matching);
    }

    private static short[] ReadPcm(string name)
    {
        var bytes = TestData.Vector(name);
        var samples = new short[bytes.Length / 2];
        for (var i = 0; i < samples.Length; i++)
            samples[i] = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(i * 2));
        return samples;
    }

    private static int MaxDifference(AudioClip clip, short[] reference)
    {
        var max = 0;
        var samples = clip.Samples;
        for (var i = 0; i < samples.Length; i++)
            max = Math.Max(max, Math.Abs(samples[i] - reference[i]));
        return max;
    }

    private static short[] ReadToEnd(Mp3Decoder decoder)
    {
        var chunk = new short[97 * decoder.Channels];
        var samples = new List<short>();
        int frames;
        while ((frames = decoder.ReadFrames(chunk)) != 0)
            samples.AddRange(chunk.AsSpan(0, frames * decoder.Channels));
        return [.. samples];
    }
}
