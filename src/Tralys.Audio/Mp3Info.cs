namespace Tralys.Audio;

internal readonly record struct Mp3Info(
    int Channels,
    int SampleRate,
    int Start,
    int Delay,
    long Length
);
