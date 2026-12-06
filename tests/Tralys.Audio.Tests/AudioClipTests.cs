using TUnit.Assertions.Enums;

namespace Tralys.Audio.Tests;

public sealed class AudioClipTests
{
    [Test]
    public async Task Decode_tells_a_wav_from_an_mp3_by_content()
    {
        short[] samples = [100, -200, 300, -400];
        var wav = TestData.Wav(
            ("fmt ", TestData.Format(channels: 1, sampleRate: 8000, bits: 16)),
            ("data", TestData.Pcm16(samples))
        );
        var mp3 = TestData.Vector("mono-22050.mp3");

        var fromWav = AudioClip.Decode(wav);
        var fromMp3 = AudioClip.Decode(mp3);

        await Assert
            .That(fromWav.Samples.ToArray())
            .IsEquivalentTo(samples, CollectionOrdering.Matching);
        await Assert.That((fromMp3.Channels, fromMp3.SampleRate)).IsEqualTo((1, 22050));
    }
}
