namespace Tralys.Audio;

/// <summary>Decoded interleaved 16-bit PCM of one or two channels. Immutable, so any number of voices play one clip
/// at once.</summary>
public sealed class AudioClip
{
    private readonly short[] _samples;

    /// <summary>Copies <paramref name="samples"/>. Throws <see cref="ArgumentOutOfRangeException"/> unless there are
    /// 1 or 2 channels and a positive rate, and <see cref="ArgumentException"/> unless the samples hold whole
    /// frames.</summary>
    public AudioClip(ReadOnlySpan<short> samples, int channels, int sampleRate)
        : this(samples.ToArray(), channels, sampleRate) { }

    internal AudioClip(short[] samples, int channels, int sampleRate)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(channels, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(channels, 2);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        if (samples.Length % channels != 0)
            throw new ArgumentException("The samples do not hold whole frames.", nameof(samples));

        _samples = samples;
        Channels = channels;
        SampleRate = sampleRate;
    }

    /// <summary>Decodes a WAV or MP3 by its content. Throws <see cref="InvalidDataException"/> when it is
    /// neither.</summary>
    public static AudioClip Decode(ReadOnlySpan<byte> encoded) =>
        WavDecoder.IsWav(encoded) ? WavDecoder.Decode(encoded) : Mp3Decoder.DecodeAll(encoded);

    /// <summary>1 for mono, 2 for stereo.</summary>
    public int Channels { get; }

    /// <summary>Frames per second.</summary>
    public int SampleRate { get; }

    /// <summary>Samples per channel.</summary>
    public int FrameCount => _samples.Length / Channels;

    /// <summary>The interleaved samples, left first.</summary>
    public ReadOnlySpan<short> Samples => _samples;

    internal short[] Data => _samples;
}
