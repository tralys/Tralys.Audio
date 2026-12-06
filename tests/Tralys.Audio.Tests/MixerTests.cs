using TUnit.Assertions.Enums;

namespace Tralys.Audio.Tests;

public sealed class MixerTests
{
    private static AudioClip Constant(int frames, int sampleRate, short value = 16384) =>
        new(Enumerable.Repeat(value, frames).ToArray(), 1, sampleRate);

    private static AudioTrack Track(string name) => new(TestData.Vector(name));

    [Test]
    public async Task A_one_shot_ends_after_its_frames_resampled_to_the_output_rate()
    {
        var mixer = new Mixer(44100, 4, 4, 1);
        var voice = mixer.Play(Constant(1000, 11025));

        mixer.Advance(3999);
        var aliveBeforeTheEnd = mixer.IsAlive(voice);
        mixer.Advance(1);

        await Assert.That(aliveBeforeTheEnd).IsTrue();
        await Assert.That(mixer.IsAlive(voice)).IsFalse();
    }

    [Test]
    public async Task A_looping_voice_wraps_to_its_first_frame()
    {
        var samples = Enumerable.Range(1, 100).Select(i => (short)(i * 100)).ToArray();
        var mixer = new Mixer(1000, 4, 4, 1);
        var voice = mixer.Play(new AudioClip(samples, 1, 1000), loop: true);
        var output = new float[300 * 2];

        mixer.Mix(output);

        await Assert.That(mixer.IsAlive(voice)).IsTrue();
        await Assert
            .That(output[200..400])
            .IsEquivalentTo(output[..200], CollectionOrdering.Matching);
        await Assert
            .That(output[400..600])
            .IsEquivalentTo(output[..200], CollectionOrdering.Matching);
    }

    [Test]
    public async Task A_fade_lands_on_its_target_once_its_time_has_played()
    {
        var mixer = new Mixer(1000, 4, 4, 1);
        var voice = mixer.Play(Constant(5000, 1000));

        mixer.FadeVolume(voice, 0.25f, 0.1);
        mixer.Advance(100);

        await Assert.That(mixer.GetVolume(voice)).IsEqualTo(0.25f);
    }

    [Test]
    public async Task Only_the_loudest_voices_up_to_the_cap_are_heard()
    {
        var clip = Constant(1000, 48000);
        var capped = new Mixer(48000, 4, 2, 1);
        capped.Play(clip, 0.5f);
        capped.Play(clip, 0.1f);
        capped.Play(clip, 0.3f);
        var uncapped = new Mixer(48000, 4, 4, 1);
        uncapped.Play(clip, 0.5f);
        uncapped.Play(clip, 0.3f);
        var heard = new float[64 * 2];
        var expected = new float[64 * 2];

        capped.Mix(heard);
        uncapped.Mix(expected);

        await Assert.That(heard).IsEquivalentTo(expected, CollectionOrdering.Matching);
    }

    [Test]
    public async Task Advancing_ends_a_voice_on_the_frame_mixing_would()
    {
        var clip = Constant(777, 22050);
        var mixing = new Mixer(48000, 4, 4, 1);
        var advancing = new Mixer(48000, 4, 4, 1);
        var mixed = mixing.Play(clip);
        var advanced = advancing.Play(clip);
        var frame = new float[2];

        var mixedFrames = 0;
        for (; mixing.IsAlive(mixed); mixedFrames++)
            mixing.Mix(frame);

        var advancedFrames = 0;
        for (; advancing.IsAlive(advanced); advancedFrames++)
            advancing.Advance(1);

        await Assert.That(advancedFrames).IsEqualTo(mixedFrames);
    }

    [Test]
    public async Task One_advance_lands_a_looping_clip_where_mixing_would()
    {
        var samples = Enumerable.Range(0, 100 * 2).Select(i => (short)(i * 150 - 15000)).ToArray();
        var clip = new AudioClip(samples, 2, 22050);
        var mixing = new Mixer(48000, 4, 4, 1);
        var advancing = new Mixer(48000, 4, 4, 1);
        mixing.Play(clip, loop: true);
        advancing.Play(clip, loop: true);
        var mixed = new float[64 * 2];
        var advanced = new float[64 * 2];

        mixing.Mix(new float[12345 * 2]);
        advancing.Advance(12345);
        mixing.Mix(mixed);
        advancing.Mix(advanced);

        await Assert.That(advanced).IsEquivalentTo(mixed, CollectionOrdering.Matching);
    }

    [Test]
    public async Task A_looping_clip_survives_the_longest_advance()
    {
        var mixer = new Mixer(44100, 4, 4, 1);
        var voice = mixer.Play(Constant(100, 48000), loop: true);

        mixer.Advance(long.MaxValue);
        mixer.Mix(new float[64 * 2]);

        await Assert.That(mixer.IsAlive(voice)).IsTrue();
    }

    [Test]
    public async Task One_advance_lands_a_looping_track_where_mixing_would()
    {
        var track = Track("stereo-44100-id3.mp3");
        var mixing = new Mixer(48000, 4, 4, 1);
        var advancing = new Mixer(48000, 4, 4, 1);
        mixing.Play(track, loop: true);
        advancing.Play(track, loop: true);
        const int frames = 48000 * 7 + 4321;
        var mixed = new float[8192 * 2];
        var advanced = new float[8192 * 2];

        mixing.Mix(new float[frames * 2]);
        advancing.Advance(frames);
        mixing.Mix(mixed);
        advancing.Mix(advanced);

        // A skip leaves the landing MP3 frame silent and the next one without its synthesis history.
        await Assert
            .That(advanced[(4096 * 2)..])
            .IsEquivalentTo(mixed[(4096 * 2)..], CollectionOrdering.Matching);
    }

    [Test]
    public async Task Advancing_ends_a_track_on_the_frame_mixing_would()
    {
        var track = Track("mono-22050.mp3");
        var mixing = new Mixer(48000, 4, 4, 1);
        var mixed = mixing.Play(track);
        var frame = new float[2];
        var mixedFrames = 0L;
        for (; mixing.IsAlive(mixed); mixedFrames++)
            mixing.Mix(frame);

        var advancing = new Mixer(48000, 4, 4, 1);
        var advanced = advancing.Play(track);
        advancing.Advance(mixedFrames - 1);
        var aliveBeforeTheEnd = advancing.IsAlive(advanced);
        advancing.Advance(1);

        await Assert.That(aliveBeforeTheEnd).IsTrue();
        await Assert.That(advancing.IsAlive(advanced)).IsFalse();
    }

    [Test]
    public async Task A_background_voice_plays_each_channel_at_full_gain_rather_than_the_centre_pan()
    {
        var clip = Constant(1000, 48000);
        var background = new Mixer(48000, 4, 4, 1);
        var centred = new Mixer(48000, 4, 4, 1);
        background.PlayBackground(clip, 0.5f);
        centred.Play(clip, 0.5f * MathF.Sqrt(2f));
        var heard = new float[64 * 2];
        var expected = new float[64 * 2];

        background.Mix(heard);
        centred.Mix(expected);

        await Assert.That(heard[^2]).IsEqualTo(expected[^2]).Within(1e-6f);
        await Assert.That(heard[^1]).IsEqualTo(expected[^1]).Within(1e-6f);
    }

    [Test]
    public async Task A_volume_change_starts_from_the_old_gain_rather_than_stepping()
    {
        var mixer = new Mixer(48000, 4, 4, 1);
        var voice = mixer.Play(Constant(48000, 48000));
        var before = new float[64 * 2];
        var after = new float[64 * 2];

        mixer.Mix(before);
        mixer.SetVolume(voice, 0f);
        mixer.Mix(after);

        await Assert.That(before[^1]).IsGreaterThan(0f);
        await Assert.That(after[0]).IsEqualTo(before[^1]);
        await Assert.That(after[^1]).IsLessThan(after[0]);
    }

    [Test]
    public async Task A_track_play_past_the_stream_capacity_stops_the_oldest_track()
    {
        var track = Track("stereo-44100-id3.mp3");
        var mixer = new Mixer(48000, 8, 8, 2);
        var clip = mixer.Play(Constant(48000, 48000), loop: true);
        var oldest = mixer.Play(track, loop: true);
        var older = mixer.Play(track, loop: true);
        var newest = mixer.Play(track, loop: true);

        await Assert.That(mixer.IsAlive(clip)).IsTrue();
        await Assert.That(mixer.IsAlive(oldest)).IsFalse();
        await Assert.That(mixer.IsAlive(older)).IsTrue();
        await Assert.That(mixer.IsAlive(newest)).IsTrue();
    }

    [Test]
    public async Task A_play_that_fails_to_start_stops_nothing()
    {
        var mp3 = TestData.Vector("stereo-44100-id3.mp3");
        var tracks = new Mixer(48000, 2, 2, 1);
        var music = tracks.Play(new AudioTrack(mp3), loop: true);
        var clips = new Mixer(48000, 1, 1, 1);
        var sound = clips.Play(Constant(480, 48000), loop: true);

        tracks.Play(new AudioTrack(FrameNeedingTheReservoir(mp3)));
        clips.Play(new AudioClip([], 1, 48000));

        await Assert.That(tracks.IsAlive(music)).IsTrue();
        await Assert.That(clips.IsAlive(sound)).IsTrue();
    }

    private static byte[] FrameNeedingTheReservoir(byte[] mp3)
    {
        var offset = 0;
        while (true)
        {
            var freeFormatBytes = 0;
            var at = Mp3FrameDecoder.FindFrame(
                mp3.AsSpan(offset),
                ref freeFormatBytes,
                out var size
            );
            var start = offset + at;
            var side = start + Mp3Header.Size + (Mp3Header.IsCrc(mp3.AsSpan(start)) ? 2 : 0);
            if (((mp3[side] << 1) | (mp3[side + 1] >> 7)) > 0)
                return mp3[start..(start + size)];

            offset = start + size;
        }
    }

    [Test]
    [Arguments("stereo-44100-id3.mp3", "mono-22050.mp3")]
    [Arguments("stereo-44100-id3.mp3", "stereo-44100-id3.mp3")]
    public async Task A_reused_decoder_plays_a_track_as_a_fresh_one_does(string first, string next)
    {
        var track = Track(next);
        var reused = new Mixer(48000, 4, 4, 1);
        reused.Play(Track(first), loop: true);
        reused.Mix(new float[12345 * 2]);
        reused.Play(track);
        var fresh = new Mixer(48000, 4, 4, 1);
        fresh.Play(track);
        var heard = new float[8192 * 2];
        var expected = new float[8192 * 2];

        reused.Mix(heard);
        fresh.Mix(expected);

        await Assert.That(heard).IsEquivalentTo(expected, CollectionOrdering.Matching);
    }

    [Test]
    public async Task Nothing_allocates_once_the_mixer_exists()
    {
        var mixer = new Mixer(48000, 8, 2, 2);
        var stereo = Track("stereo-44100-id3.mp3");
        var mono = Track("mono-22050.mp3");
        var clip = Constant(48000, 22050);
        var output = new float[512 * 2];
        PlayEveryWay(mixer, stereo, mono, clip, output);

        var before = GC.GetAllocatedBytesForCurrentThread();
        PlayEveryWay(mixer, stereo, mono, clip, output);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        await Assert.That(allocated).IsEqualTo(0L);

        static void PlayEveryWay(
            Mixer mixer,
            AudioTrack stereo,
            AudioTrack mono,
            AudioClip clip,
            float[] output
        )
        {
            mixer.Play(clip, 0.5f, loop: true);
            var music = mixer.PlayBackground(stereo, 0.8f, loop: true);
            mixer.FadeVolume(music, 0.2f, 0.5);
            mixer.Play(mono);
            mixer.Play(stereo);
            for (var i = 0; i < 200; i++)
                mixer.Mix(output);

            var looping = mixer.Play(mono, loop: true);
            mixer.Play(stereo);
            mixer.Advance(48000 * 5);
            mixer.Stop(looping);
            mixer.StopAll();
        }
    }
}
