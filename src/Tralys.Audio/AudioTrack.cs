namespace Tralys.Audio;

/// <summary>Audio kept encoded and decoded as it plays: each voice of an MP3 track streams the shared bytes through
/// one of the mixer's decoders, so a minutes-long track costs its file size rather than its PCM. A WAV is PCM already
/// and is held decoded.</summary>
public sealed class AudioTrack
{
    /// <summary>Probes a WAV or MP3 by its content. Throws <see cref="InvalidDataException"/> when it is
    /// neither.</summary>
    public AudioTrack(ReadOnlyMemory<byte> encoded)
    {
        if (WavDecoder.IsWav(encoded.Span))
        {
            Clip = WavDecoder.Decode(encoded.Span);
            Channels = Clip.Channels;
            SampleRate = Clip.SampleRate;
            return;
        }

        if (!Mp3Decoder.Probe(encoded.Span, out var info))
            throw new InvalidDataException("No MPEG Layer III frame.");

        Mp3 = encoded;
        Info = info;
        Channels = info.Channels;
        SampleRate = info.SampleRate;
    }

    /// <summary>1 for mono, 2 for stereo.</summary>
    public int Channels { get; }

    /// <summary>Frames per second.</summary>
    public int SampleRate { get; }

    internal AudioClip? Clip { get; }

    internal ReadOnlyMemory<byte> Mp3 { get; }

    internal Mp3Info Info { get; }
}
