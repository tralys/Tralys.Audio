using TUnit.Assertions.Enums;

namespace Tralys.Audio.Tests;

public sealed class WavDecoderTests
{
    [Test]
    public async Task A_chunk_between_fmt_and_data_is_skipped()
    {
        short[] samples = [100, -200, 300, -400];
        var wav = TestData.Wav(
            ("fmt ", TestData.Format(channels: 2, sampleRate: 8000, bits: 16)),
            ("LIST", [1, 2, 3, 4, 5]),
            ("data", TestData.Pcm16(samples))
        );

        var clip = WavDecoder.Decode(wav);

        await Assert.That(clip.Channels).IsEqualTo(2);
        await Assert.That(clip.SampleRate).IsEqualTo(8000);
        await Assert
            .That(clip.Samples.ToArray())
            .IsEquivalentTo(samples, CollectionOrdering.Matching);
    }
}
