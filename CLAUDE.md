# Tralys.Audio

What the package does: `README.md`. It is also the nuget.org page, so it stays consumer-facing, and relative links
break there. This file covers working in the repo.

## Build and test

- `dotnet build Tralys.Audio.slnx`. Warnings are errors.
- `dotnet run --project tests/Tralys.Audio.Tests`, never `dotnet test`. Narrow with
  `-- --treenode-filter '/*/*/<Class>/<Test>'`.
- `dotnet publish tests/Tralys.Audio.Aot.Smoke -c Release`, then run the published binary.
- The full check is the steps in `.github/workflows/ci.yml`.

## Release

Give `CHANGELOG.md` a `## [version]` section, move every `PublicAPI.Unshipped.txt` entry into
`PublicAPI.Shipped.txt`, then push `v<version>` from `master` and move `VersionPrefix` in `Directory.Build.props` on
to the next version. `release.yml` runs CI with that version, publishes to nuget.org and cuts the GitHub Release from
the section; a `-` in the tag makes a prerelease.

## Rules

- **Public API listing.** A public change fails the build (RS0016/RS0017) until `PublicAPI.Unshipped.txt` is updated:
  `dotnet format analyzers src/Tralys.Audio/Tralys.Audio.csproj --diagnostics RS0016 --severity warn`, then delete
  stale lines by hand.
- **Doc contracts.** Every public member needs a `///` summary (CS1591 is an error in `src`).
- **Levels match SoLoud.** The centre-pan gain, the unpanned `PlayBackground` (SoLoud's `playBackground`), the
  roundoff clipper and its 0.95 post-scale, and the linear resampler are SoLoud's, so a host moving off SoLoud hears
  no change. Changing one moves every level.
- **`Mix` and `Advance` end and fade a voice on the same frame.** Otherwise a headless run drifts from what a device
  would have played. `Advance` jumps a clip's cursor in one step rather than stepping it frame by frame, so a long
  gap costs no more than a short one. A track's skip reads the side info of every frame it passes and carries the bit
  reservoir as decoding would, so it drops exactly the frames decoding drops and the track keeps its length; a looping
  track wraps by its measured length, so however long the gap, the skip reads under three passes of it.
- **Nothing allocates once the mixer exists.** A track's voice leases one of the decoders the constructor makes and
  hands it back when the voice ends, so every call, tracks included, stays at 0 B;
  `Nothing_allocates_once_the_mixer_exists` holds it there.
- **The MP3 decoder is a scalar port of minimp3's Layer III path, gapless as minimp3_ex is.** `Mp3DecoderTests`
  holds it within 1 LSB of minimp3's own C output (`tests/Tralys.Audio.Tests/Vectors/`); regenerate the references
  from minimp3 itself, with `mp3dec_load_buf` built with `MINIMP3_NO_SIMD`, never from this decoder. Check MPEG-2 intensity stereo against libmad, not mpg123 or ffmpeg: those two each take
  their own illegal intensity position rather than the standard's 2^slen − 1, and differ from minimp3 by 3 dB there.
