# Changelog

All notable changes to this project are documented here.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project
adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [0.1.0] - 2026-12-09

### Added

- `Mixer`: voices of clips and tracks mixed to interleaved stereo float, with linear resampling, click-free volume
  ramps, fades, looping, an audible-voice cap and oldest-voice stealing; `PlayBackground` plays a voice unpanned;
  `Advance` moves voices on without a device, skipping MP3 frames rather than decoding them. Once constructed it
  allocates nothing: a track's voice streams through one of the decoders it makes up front, and a play past a
  capacity stops the oldest voice only once the new one has started.
- `AudioClip`, decoded 16-bit PCM, with `AudioClip.Decode` telling WAV from MP3 by content, and `AudioTrack`, an
  MP3 decoded as it plays.
- WAV decoding of 8-bit and 16-bit PCM and 32-bit float WAVE files, through `AudioClip.Decode`.
- `Mp3Decoder`, a managed port of minimp3's Layer III decoder, whole or streamed. It is gapless as minimp3_ex is:
  a Xing or Info frame never plays, and the LAME tag's encoder delay and padding are trimmed.
