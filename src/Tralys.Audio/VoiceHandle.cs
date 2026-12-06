namespace Tralys.Audio;

/// <summary>One play of a clip or track. Stale once the voice ends or is stopped, so a later voice in its slot is
/// never touched through it; the default handle names no voice.</summary>
public readonly record struct VoiceHandle
{
    internal VoiceHandle(int slot, uint generation)
    {
        Slot = slot;
        Generation = generation;
    }

    internal int Slot { get; }

    internal uint Generation { get; }
}
