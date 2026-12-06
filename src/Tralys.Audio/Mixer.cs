using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace Tralys.Audio;

/// <summary>Mixes voices of clips and tracks to interleaved stereo float at one sample rate. Control calls come from
/// one thread and <see cref="Mix"/> or <see cref="Advance"/> from one other: a lock keeps them apart. Once constructed
/// it allocates nothing: a track's voice streams through one of the decoders it makes up front. A voice whose track
/// throws while decoding is stopped, and the call still moves every other voice before it throws that exception, or
/// an <see cref="AggregateException"/> when several voices threw.</summary>
public sealed class Mixer
{
    private const int BlockFrames = 256;
    private const int StreamBufferFrames = 1152;
    private const ulong One = 1UL << 32;
    private const float FractionScale = 1f / One;
    private const float SampleScale = 1f / 32768f;

    // SoLoud's centre-pan gain and post-clip scale: changing either moves every level.
    private const float CenterPan = 0.70710677f;
    private const float PostClipScale = 0.95f;

    private struct Voice
    {
        public bool Live;
        public bool Audible;
        public uint Generation;
        public long PlayIndex;
        public short[] Samples;
        public int Channels;
        public int Frames;
        public int Cursor;
        public Mp3Decoder? Decoder;
        public int Stream;
        public bool Loop;
        public bool Ending;
        public bool Ended;
        public float PrevL;
        public float PrevR;
        public float NextL;
        public float NextR;
        public ulong Position;
        public ulong Step;
        public float Volume;
        public float PanGain;
        public float Gain;
        public bool Fading;
        public float FadeFrom;
        public float FadeTo;
        public long FadeFrames;
        public long FadeElapsed;
    }

    private struct TrackStream
    {
        public Mp3Decoder Decoder;
        public short[] Buffer;
        public bool Leased;
    }

    private readonly Lock _lock = new();
    private readonly Voice[] _voices;
    private readonly TrackStream[] _streams;
    private readonly int[] _order;
    private readonly float[] _loudness;
    private readonly int _voiceCapacity;
    private readonly int _streamCapacity;
    private readonly int _maxAudible;
    private int _live;
    private int _streaming;
    private long _plays;

    /// <summary>Throws <see cref="ArgumentOutOfRangeException"/> unless the rate and capacity are positive and
    /// <paramref name="maxAudible"/> and <paramref name="streamCapacity"/> are each between 1 and
    /// <paramref name="voiceCapacity"/>.</summary>
    /// <param name="sampleRate">Output frames per second.</param>
    /// <param name="voiceCapacity">Voices alive at once; a play past it stops the oldest once the new voice has
    /// started, so a play that fails stops nothing.</param>
    /// <param name="maxAudible">Voices heard at once: only the loudest are mixed, and the rest play on
    /// unheard.</param>
    /// <param name="streamCapacity">Voices of MP3 tracks alive at once, each with a decoder made here; a track play
    /// past it stops the oldest of them once the new voice has started.</param>
    public Mixer(int sampleRate, int voiceCapacity, int maxAudible, int streamCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(voiceCapacity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxAudible);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxAudible, voiceCapacity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(streamCapacity);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(streamCapacity, voiceCapacity);

        SampleRate = sampleRate;
        _voiceCapacity = voiceCapacity;
        _streamCapacity = streamCapacity;
        _voices = new Voice[voiceCapacity + 1];
        _order = new int[voiceCapacity + 1];
        _loudness = new float[voiceCapacity + 1];
        _maxAudible = maxAudible;
        _streams = new TrackStream[streamCapacity + 1];
        foreach (ref var stream in _streams.AsSpan())
        {
            stream.Decoder = new Mp3Decoder();
            stream.Buffer = new short[StreamBufferFrames * 2];
        }
    }

    /// <summary>Output frames per second.</summary>
    public int SampleRate { get; }

    /// <summary>Voices alive, heard or not.</summary>
    public int VoiceCount
    {
        get
        {
            lock (_lock)
                return _live;
        }
    }

    /// <summary>Starts a voice panned to the centre, at once. An empty clip returns a handle to no voice.</summary>
    public VoiceHandle Play(AudioClip clip, float volume = 1f, bool loop = false) =>
        Play(clip, volume, loop, CenterPan);

    /// <summary>Starts a voice panned to the centre, streaming the track's bytes through one of the mixer's decoders;
    /// past the stream capacity, the oldest voice of a track stops once this one has started.</summary>
    public VoiceHandle Play(AudioTrack track, float volume = 1f, bool loop = false) =>
        Play(track, volume, loop, CenterPan);

    /// <summary>Starts an unpanned voice: each channel at full gain rather than the centre pan's, as background
    /// music plays. An empty clip returns a handle to no voice.</summary>
    public VoiceHandle PlayBackground(AudioClip clip, float volume = 1f, bool loop = false) =>
        Play(clip, volume, loop, 1f);

    /// <summary>Starts an unpanned voice, as <see cref="PlayBackground(AudioClip, float, bool)"/>, streaming the
    /// track's bytes as <see cref="Play(AudioTrack, float, bool)"/> does.</summary>
    public VoiceHandle PlayBackground(AudioTrack track, float volume = 1f, bool loop = false) =>
        Play(track, volume, loop, 1f);

    private VoiceHandle Play(AudioClip clip, float volume, bool loop, float panGain)
    {
        ArgumentNullException.ThrowIfNull(clip);

        lock (_lock)
        {
            ref var voice = ref Claim(out var handle);
            voice.Samples = clip.Data;
            voice.Channels = clip.Channels;
            voice.Frames = clip.FrameCount;
            voice.Decoder = null;
            return Start(ref voice, handle, clip.SampleRate, volume, loop, panGain);
        }
    }

    private VoiceHandle Play(AudioTrack track, float volume, bool loop, float panGain)
    {
        ArgumentNullException.ThrowIfNull(track);

        if (track.Clip is { } clip)
            return Play(clip, volume, loop, panGain);

        lock (_lock)
        {
            var stream = LeaseStream();
            ref var voice = ref Claim(out var handle);
            var decoder = _streams[stream].Decoder;
            decoder.Bind(track.Mp3, track.Info);
            voice.Samples = _streams[stream].Buffer;
            voice.Channels = track.Channels;
            voice.Frames = 0;
            voice.Decoder = decoder;
            voice.Stream = stream;
            return Start(ref voice, handle, track.SampleRate, volume, loop, panGain);
        }
    }

    private int LeaseStream()
    {
        var stream = 0;
        while (_streams[stream].Leased)
            stream++;

        _streams[stream].Leased = true;
        _streaming++;
        return stream;
    }

    /// <summary>Takes effect over the next mixed block, so a change never clicks; cancels a fade. Does nothing to a
    /// stale handle.</summary>
    public void SetVolume(VoiceHandle handle, float volume)
    {
        lock (_lock)
        {
            ref var voice = ref Find(handle);
            if (Unsafe.IsNullRef(ref voice))
                return;

            voice.Volume = volume;
            voice.Fading = false;
        }
    }

    /// <summary>The volume last set, or where a fade has reached; 0 for a stale handle.</summary>
    public float GetVolume(VoiceHandle handle)
    {
        lock (_lock)
        {
            ref var voice = ref Find(handle);
            return Unsafe.IsNullRef(ref voice) ? 0f : voice.Volume;
        }
    }

    /// <summary>Moves the volume linearly to <paramref name="target"/> over <paramref name="seconds"/> of mixed or
    /// advanced audio; a zero or negative time sets it at once. Does nothing to a stale handle.</summary>
    public void FadeVolume(VoiceHandle handle, float target, double seconds)
    {
        lock (_lock)
        {
            ref var voice = ref Find(handle);
            if (Unsafe.IsNullRef(ref voice))
                return;

            if (seconds <= 0)
            {
                voice.Volume = target;
                voice.Fading = false;
                return;
            }

            voice.Fading = true;
            voice.FadeFrom = voice.Volume;
            voice.FadeTo = target;
            voice.FadeFrames = Math.Max(1L, (long)Math.Round(seconds * SampleRate));
            voice.FadeElapsed = 0;
        }
    }

    /// <summary>Ends the voice at once. Does nothing to a stale handle.</summary>
    public void Stop(VoiceHandle handle)
    {
        lock (_lock)
        {
            ref var voice = ref Find(handle);
            if (!Unsafe.IsNullRef(ref voice))
                Free(ref voice);
        }
    }

    /// <summary>Ends every voice at once.</summary>
    public void StopAll()
    {
        lock (_lock)
        {
            for (var i = 0; i < _voices.Length; i++)
            {
                if (_voices[i].Live)
                    Free(ref _voices[i]);
            }
        }
    }

    /// <summary>False once the voice has ended, been stopped or been displaced.</summary>
    public bool IsAlive(VoiceHandle handle)
    {
        lock (_lock)
            return !Unsafe.IsNullRef(ref Find(handle));
    }

    /// <summary>Overwrites <paramref name="destination"/> with the next frames, left then right, clipped to ±1.
    /// Throws <see cref="ArgumentException"/> for an odd length.</summary>
    public void Mix(Span<float> destination)
    {
        if ((destination.Length & 1) != 0)
            throw new ArgumentException("Stereo output needs an even length.", nameof(destination));

        destination.Clear();
        var frames = destination.Length / 2;

        List<Exception>? faults = null;
        lock (_lock)
        {
            for (var start = 0; start < frames; start += BlockFrames)
            {
                var count = Math.Min(BlockFrames, frames - start);
                SelectAudible();
                MoveVoices(destination.Slice(start * 2, count * 2), count, ref faults);
            }
        }

        Clip(destination);
        Rethrow(faults);
    }

    /// <summary>Moves every voice on by <paramref name="frames"/> exactly as <see cref="Mix"/> would, ending and
    /// fading them on the same frames, without producing a sample. A clip's voice moves in one step however far it
    /// goes. A track skips its MP3 frames without decoding them, reading each one's side info to carry the bit
    /// reservoir as decoding would, and never more than three passes of a looping one. An advance that goes past the
    /// PCM a track's voice has decoded, however short, lands in a skipped MP3 frame: a mix after it plays the rest of
    /// that frame as silence and the next frame without its synthesis history.</summary>
    public void Advance(long frames)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(frames);

        List<Exception>? faults = null;
        lock (_lock)
            MoveVoices([], frames, ref faults);

        Rethrow(faults);
    }

    private ref Voice Claim(out VoiceHandle handle)
    {
        var slot = 0;
        while (_voices[slot].Live)
            slot++;

        ref var voice = ref _voices[slot];
        voice.Live = true;
        voice.Generation = voice.Generation == uint.MaxValue ? 1 : voice.Generation + 1;
        voice.PlayIndex = ++_plays;
        _live++;
        handle = new VoiceHandle(slot, voice.Generation);
        return ref voice;
    }

    private VoiceHandle Start(
        ref Voice voice,
        VoiceHandle handle,
        int sourceRate,
        float volume,
        bool loop,
        float panGain
    )
    {
        voice.Loop = loop;
        voice.Cursor = 0;
        voice.Position = 0;
        voice.Step = ((ulong)sourceRate << 32) / (ulong)SampleRate;
        voice.Ending = false;
        voice.Ended = false;
        voice.NextL = 0f;
        voice.NextR = 0f;
        voice.Volume = volume;
        voice.PanGain = panGain;
        voice.Gain = volume * panGain;
        voice.Fading = false;

        try
        {
            Shift(ref voice);
            Shift(ref voice);
        }
        catch
        {
            Free(ref voice);
            throw;
        }

        if (voice.Ended)
        {
            Free(ref voice);
            return default;
        }

        if (_streaming > _streamCapacity)
            Free(ref _voices[Oldest(trackOnly: true)]);

        if (_live > _voiceCapacity)
            Free(ref _voices[Oldest(trackOnly: false)]);

        return handle;
    }

    private int Oldest(bool trackOnly)
    {
        var oldest = -1;
        for (var i = 0; i < _voices.Length; i++)
        {
            ref var voice = ref _voices[i];
            if (
                voice.Live
                && (!trackOnly || voice.Decoder is not null)
                && (oldest < 0 || voice.PlayIndex < _voices[oldest].PlayIndex)
            )
                oldest = i;
        }

        return oldest;
    }

    private ref Voice Find(VoiceHandle handle)
    {
        if ((uint)handle.Slot >= (uint)_voices.Length)
            return ref Unsafe.NullRef<Voice>();

        ref var voice = ref _voices[handle.Slot];
        if (!voice.Live || voice.Generation != handle.Generation)
            return ref Unsafe.NullRef<Voice>();

        return ref voice;
    }

    private void Free(ref Voice voice)
    {
        voice.Live = false;
        voice.Samples = [];
        if (voice.Decoder is { } decoder)
        {
            decoder.Unbind();
            _streams[voice.Stream].Leased = false;
            _streaming--;
            voice.Decoder = null;
        }

        _live--;
    }

    // An empty output advances the voices without rendering, and ignores which are audible.
    private void MoveVoices(Span<float> output, long frames, ref List<Exception>? faults)
    {
        for (var i = 0; i < _voices.Length; i++)
        {
            ref var voice = ref _voices[i];
            if (!voice.Live)
                continue;

            if (voice.Fading)
                AdvanceFade(ref voice, frames);

            try
            {
                if (output.IsEmpty)
                {
                    Jump(ref voice, frames);
                    voice.Gain = voice.Volume * voice.PanGain;
                }
                else if (voice.Audible)
                {
                    Render(ref voice, output, (int)frames, voice.Volume * voice.PanGain);
                }
                else
                {
                    for (var f = 0; f < frames && !voice.Ended; f++)
                        Step(ref voice);
                    voice.Gain = 0f;
                }
            }
            catch (Exception e)
            {
                (faults ??= []).Add(e);
                Free(ref voice);
                continue;
            }

            if (voice.Ended)
                Free(ref voice);
        }
    }

    private void SelectAudible()
    {
        if (_live <= _maxAudible)
        {
            for (var i = 0; i < _voices.Length; i++)
                _voices[i].Audible = true;
            return;
        }

        var count = 0;
        for (var i = 0; i < _voices.Length; i++)
        {
            _voices[i].Audible = false;
            if (!_voices[i].Live)
                continue;

            _order[count] = i;
            _loudness[count] = -_voices[i].Volume;
            count++;
        }

        _loudness.AsSpan(0, count).Sort(_order.AsSpan(0, count));
        for (var i = 0; i < _maxAudible; i++)
            _voices[_order[i]].Audible = true;
    }

    private static void AdvanceFade(ref Voice voice, long frames)
    {
        if (frames >= voice.FadeFrames - voice.FadeElapsed)
        {
            voice.Volume = voice.FadeTo;
            voice.Fading = false;
            return;
        }

        voice.FadeElapsed += frames;
        var t = (float)voice.FadeElapsed / voice.FadeFrames;
        voice.Volume = voice.FadeFrom + (voice.FadeTo - voice.FadeFrom) * t;
    }

    private static void Render(ref Voice voice, Span<float> output, int frames, float target)
    {
        var gain = voice.Gain;
        var ramp = (target - gain) / frames;
        for (var f = 0; f < frames && !voice.Ended; f++)
        {
            var t = (uint)voice.Position * FractionScale;
            output[f * 2] += (voice.PrevL + (voice.NextL - voice.PrevL) * t) * gain;
            output[f * 2 + 1] += (voice.PrevR + (voice.NextR - voice.PrevR) * t) * gain;
            gain += ramp;
            Step(ref voice);
        }

        voice.Gain = target;
    }

    private static void Step(ref Voice voice)
    {
        voice.Position += voice.Step;
        while (voice.Position >= One && !voice.Ended)
        {
            voice.Position -= One;
            Shift(ref voice);
        }
    }

    private static void Jump(ref Voice voice, long frames)
    {
        var position = voice.Position + (UInt128)voice.Step * (ulong)frames;
        voice.Position = (ulong)position & (One - 1);
        var shifts = (long)UInt128.Min(position >> 32, long.MaxValue);

        var seeked = Seek(ref voice, shifts);
        if (seeked > 0)
            Land(ref voice, seeked);

        for (shifts -= seeked; shifts > 0 && !voice.Ended; shifts--)
            Shift(ref voice);
    }

    private static long Seek(ref Voice voice, long shifts)
    {
        if (voice.Ending || shifts == 0)
            return 0;

        var buffered = voice.Frames - voice.Cursor;
        if (shifts <= buffered)
        {
            voice.Cursor += (int)shifts;
            return shifts;
        }

        if (voice.Decoder is { } decoder)
        {
            voice.Frames = 0;
            voice.Cursor = 0;
            return buffered + SkipTrack(decoder, shifts - buffered, voice.Loop);
        }

        if (!voice.Loop)
        {
            voice.Cursor = voice.Frames;
            return buffered;
        }

        voice.Cursor = (int)((voice.Cursor - 1 + shifts % voice.Frames) % voice.Frames) + 1;
        return shifts;
    }

    private static long SkipTrack(Mp3Decoder decoder, long frames, bool loop)
    {
        var skipped = decoder.SkipFrames(frames);
        if (skipped == frames || !loop)
            return skipped;

        decoder.Rewind();
        var pass = decoder.SkipFrames(frames - skipped);
        skipped += pass;
        if (skipped == frames || pass == 0)
            return skipped;

        decoder.Rewind();
        decoder.SkipFrames((frames - skipped) % pass);
        return frames;
    }

    private static void Land(ref Voice voice, long shifts)
    {
        if (shifts == 1)
        {
            voice.PrevL = voice.NextL;
            voice.PrevR = voice.NextR;
        }
        else
        {
            (voice.PrevL, voice.PrevR) = FrameAt(in voice, voice.Cursor - 2);
        }

        (voice.NextL, voice.NextR) = FrameAt(in voice, voice.Cursor - 1);
    }

    private static (float L, float R) FrameAt(in Voice voice, int index)
    {
        if (index < 0)
            index += voice.Frames;

        return (uint)index < (uint)voice.Frames ? ReadFrame(in voice, index) : (0f, 0f);
    }

    private static (float L, float R) ReadFrame(in Voice voice, int index)
    {
        var at = index * voice.Channels;
        var left = voice.Samples[at] * SampleScale;
        return (left, voice.Channels == 2 ? voice.Samples[at + 1] * SampleScale : left);
    }

    private static void Shift(ref Voice voice)
    {
        voice.PrevL = voice.NextL;
        voice.PrevR = voice.NextR;
        if (voice.Ending)
        {
            voice.Ended = true;
            return;
        }

        if (voice.Cursor >= voice.Frames && !Refill(ref voice))
        {
            voice.NextL = 0f;
            voice.NextR = 0f;
            voice.Ending = true;
            return;
        }

        (voice.NextL, voice.NextR) = ReadFrame(in voice, voice.Cursor);
        voice.Cursor++;
    }

    private static bool Refill(ref Voice voice)
    {
        if (voice.Decoder is not { } decoder)
        {
            if (!voice.Loop || voice.Frames == 0)
                return false;

            voice.Cursor = 0;
            return true;
        }

        var buffer = voice.Samples.AsSpan(0, StreamBufferFrames * voice.Channels);
        var frames = decoder.ReadFrames(buffer);
        if (frames == 0 && voice.Loop)
        {
            decoder.Rewind();
            frames = decoder.ReadFrames(buffer);
        }

        voice.Frames = frames;
        voice.Cursor = 0;
        return frames > 0;
    }

    private static void Rethrow(List<Exception>? faults)
    {
        if (faults is [var only])
            ExceptionDispatchInfo.Throw(only);

        if (faults is not null)
            throw new AggregateException(faults);
    }

    private static void Clip(Span<float> samples)
    {
        foreach (ref var sample in samples)
        {
            var f = sample;
            f =
                f <= -1.65f ? -0.9862875f
                : f >= 1.65f ? 0.9862875f
                : 0.87f * f - 0.1f * f * f * f;
            sample = f * PostClipScale;
        }
    }
}
