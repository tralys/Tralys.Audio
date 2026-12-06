# Tralys.Audio

A managed audio mixer for .NET with its own WAV and MP3 decoders. It mixes voices to interleaved stereo float for
whatever output device the host opens, so it carries no native code and runs anywhere .NET does. It is trim- and
NativeAOT-compatible, and once the mixer exists nothing allocates.

Targets `net11.0`.

## Allocation profile

| Scope | Allocation |
|---|---|
| Per mixer | Its voices, and an MP3 decoder with a stream buffer for each of `streamCapacity` tracks plus a spare |
| Per asset | An `AudioClip`'s PCM, or an `AudioTrack`'s reference to its encoded bytes |
| Per call | 0 B: playing, mixing, advancing, fading and stopping, tracks included |

## Install

```sh
dotnet add package Tralys.Audio
```

## Decode

```csharp
AudioClip hit = AudioClip.Decode(File.ReadAllBytes("hit.wav"));
AudioClip jingle = AudioClip.Decode(File.ReadAllBytes("jingle.mp3"));
AudioTrack theme = new(File.ReadAllBytes("theme.mp3"));
```

- `AudioClip` is decoded 16-bit PCM, mono or stereo. Short sounds belong here.
- `AudioTrack` keeps an MP3 encoded and streams it through one of the mixer's decoders as it plays, so a long track
  costs its file size, not its PCM. Its format is the first Layer III frame's.
- `AudioClip.Decode` and `AudioTrack` tell WAV from MP3 by the content, never the file name.
- WAV decoding reads 8-bit and 16-bit PCM and 32-bit float. `Mp3Decoder` reads MPEG-1, 2 and 2.5 Layer III and
  skips an ID3v2 tag; it also streams with `ReadFrames` and `Rewind`.
- An MP3 is gapless: a leading Xing or Info frame never plays, and the encoder delay and padding its LAME tag
  records are trimmed, so a looping clip or track has no gap at the seam and a one-shot starts on its first sample.

## Mix

```csharp
var mixer = new Mixer(sampleRate: 48000, voiceCapacity: 256, maxAudible: 64, streamCapacity: 2);

VoiceHandle music = mixer.PlayBackground(theme, volume: 0.6f, loop: true);
mixer.Play(hit);
mixer.FadeVolume(music, 0f, seconds: 2);

// On the device's thread:
mixer.Mix(buffer); // interleaved stereo float, left first
```

- A voice resamples linearly to the mixer's rate.
- `Play` pans a voice to the centre, each channel at cos(π/4); `PlayBackground` leaves it unpanned, each channel at
  full gain, as music wants.
- A volume change ramps over the next mixed block, so it never clicks.
- Only the `maxAudible` loudest voices are mixed. The rest keep playing unheard and are heard again once they are
  among the loudest.
- A play past `voiceCapacity` stops the oldest voice, and a track play past `streamCapacity` stops the oldest
  track's voice, once the new voice has started: a play that fails stops nothing.
- A `VoiceHandle` goes stale when its voice ends; every call on a stale handle does nothing.
- Without a device, `Advance(frames)` moves every voice on exactly as `Mix` would, so voices end on time in a
  headless run. It moves a clip in one step however far it goes, and skips a track's MP3 frames rather than
  decoding them; a looping track's skip reads under three passes of it however long the gap. An advance past the
  PCM a track has decoded lands in a skipped frame, so a mix right after it plays the rest of that frame silent.
- A voice whose track throws while decoding is stopped before the exception leaves the call, so the other voices
  play on.

Control calls come from one thread and `Mix` or `Advance` from one other. A lock keeps them apart.
