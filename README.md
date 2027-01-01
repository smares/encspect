# Encspect

[![main](https://img.shields.io/github/actions/workflow/status/smares/encspect/ci.yml?branch=main&event=push&label=main)](https://github.com/smares/encspect/actions/workflows/ci.yml?query=branch%3Amain+event%3Apush)
[![nightly](https://img.shields.io/github/actions/workflow/status/smares/encspect/ci.yml?branch=main&event=schedule&label=nightly)](https://github.com/smares/encspect/actions/workflows/ci.yml?query=branch%3Amain+event%3Aschedule)

A cross-platform GUI and CLI tool that reports everything technically knowable about an audio file's structure: encoder and writer detection, bitrate behavior, bit reservoir usage, VBR headers, tags, and more. Every reported value points back to the bytes it came from.

Think EncSpot, but modern and with many more formats.

Website: [encspect.org](https://encspect.org), with the [samples wanted](https://encspect.org/samples.html) to improve encoder detection.

## Screenshots

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/readme-main-dark.png">
  <img src="docs/images/readme-main-light.png" alt="Encspect's main window with a folder tree and a list of sixteen audio files with format, codec, bitrate, encoder and findings columns" width="800">
</picture>

The main window: folders, a list of analyzed files and their summary columns.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/readme-detail-dark.png">
  <img src="docs/images/readme-detail-light.png" alt="Encspect's detail window with three findings of an MP3 file, the structure tree and the hex view of the selected frame" width="800">
</picture>

The detail window: a file's findings, each pointing to the bytes it was read from in the structure tree and the hex view.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/readme-frame-map-dark.png">
  <img src="docs/images/readme-frame-map-light.png" alt="The Frame Map of a 6:41 MP3 file with one square per frame colored by its bitrate" width="800">
</picture>

The Frame Map: one square per frame, here the bitrate of every frame of a joint stereo recording of almost seven minutes.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/readme-spectrogram-dark.png">
  <img src="docs/images/readme-spectrogram-light.png" alt="The spectrogram of a decoded MP3 file with a dashed line at its spectral cutoff of 16,078 Hz" width="800">
</picture>

The Audio panels: the spectrogram of a decoded file with its spectral cutoff marked at 16,078 Hz.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/readme-waveform-dark.png">
  <img src="docs/images/readme-waveform-light.png" alt="The waveform of a decoded stereo MP3 file with a lane for the front left and the front right channel" width="800">
</picture>

The waveform of the same file, one lane per channel.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/readme-coding-summary-dark.png">
  <img src="docs/images/readme-coding-summary-light.png" alt="The Coding Summary of an MP3 file with bars for channel modes, joint stereo modes, stereo coding, block sizes and block usage" width="800">
</picture>

The Coding Summary: the count and share of channel modes, joint stereo modes, stereo coding, block sizes and block usage.

## Status

Encspect is a pre-release in development. This README describes the main branch, which can be ahead of the last release, 0.6.0; what that release contains is in [its own README](https://github.com/smares/encspect/blob/v0.6.0/README.md). Download builds for Windows, macOS and Linux from the [releases page](https://github.com/smares/encspect/releases); they are not signed (see the release notes).

**Formats** ([all formats and how deeply each is read](docs/formats/README.md)). Their audio is decoded for `--measure` unless a line says otherwise; what a decoder leaves out is on the format's page. Where a format stores a checksum over its audio, decoding a file compares it ([`--verify`](docs/cli.md#--verify)).

- **Audio formats:**
  - [MP1, MP2 and MP3](docs/formats/mpeg-audio.md), with mp3PRO, MP3 Surround, mp3HD and MP3+V
  - [DCC-Studio](docs/formats/dcc-studio.md) (`.mpp`)
  - [AAC](docs/formats/aac.md), including HE-AAC and Extended HE-AAC
  - [AC-3 and E-AC-3](docs/formats/ac3.md)
  - [DTS and DTS-HD](docs/formats/dts.md) (the core is decoded; DTS-HD Master Audio too, losslessly, including 6.1 with XCh; not over a core with XXCH, XBR or X96, where the core alone is), also in [`.dtshd` files](docs/formats/dtshd.md)
  - [Vorbis](docs/formats/vorbis.md), [Opus](docs/formats/opus.md) and [Speex](docs/formats/speex.md)
  - [Musepack](docs/formats/musepack.md)
  - [Windows Media Audio](docs/formats/asf-wma.md): Standard, Professional, Lossless and Voice
  - [WavPack](docs/formats/wavpack.md)
  - [FLAC](docs/formats/flac.md)
  - [Monkey's Audio](docs/formats/monkeys-audio.md)
  - [TTA](docs/formats/tta.md)
  - [TAK](docs/formats/tak.md)
  - [OptimFROG](docs/formats/optimfrog.md) (headers and block checksums only, not decoded)
  - [Apple Lossless (ALAC)](docs/formats/alac.md)
  - [Dolby TrueHD and MLP](docs/formats/truehd.md)
- **Containers and PCM:**
  - [MP4, M4A, 3GP and QuickTime](docs/formats/mp4.md)
  - [Matroska and WebM](docs/formats/matroska.md)
  - [Ogg](docs/formats/ogg.md)
  - [ASF](docs/formats/asf-wma.md)
  - [WAV, RF64, BW64 and Wave64](docs/formats/wav.md)
  - [AIFF and AIFF-C](docs/formats/aiff.md)

**Tags** ([details](docs/tags/README.md)):

- [ID3v1 and ID3v2](docs/tags/id3.md)
- [APEv1 and APEv2](docs/tags/ape.md)
- [Lyrics3 v1 and v2](docs/tags/lyrics3.md)
- [Vorbis comments](docs/tags/vorbis-comments.md)
- [The containers' own metadata](docs/tags/README.md#containers-own-metadata)

**Also reported:**

- Spectrum, spectral cutoff, levels, loudness and true peak of the decoded audio, with [`--measure`](docs/cli.md) or the GUI's [Decode Audio](docs/gui.md)
- The [gain and loudness a file states](docs/cli.md#stated-gain-and-loudness), apart from what is measured
- Encryption and DRM that a container states, without decrypting

Next is 0.7, the gaps in the formats already read ([plan](docs/plan.md#milestones)). The decoders exist for analysis only: Encspect does not play or convert audio, and users are responsible for the laws where they live ([details](docs/cli.md#what-the-decoders-are-for)).

## Documentation

- [Website](https://encspect.org): an overview, the download and [Samples Wanted](https://encspect.org/samples.html)
- [Command line](docs/cli.md)
- [GUI](docs/gui.md)
- [Formats](docs/formats/README.md) and [tags](docs/tags/README.md)
- [Architecture](docs/architecture.md): the parts, the result model, routes and format detection
- [Development](docs/development.md): building, tests, fixtures and cross-checks
- [Using Encspect from other programs](docs/library.md): the JSON output today, NuGet packages and a native library later
- [Plan](docs/plan.md): goals, decisions, the milestones and what is not planned
- [History](docs/history.md): the phases and gates passed, and what each built
- [Release notes](docs/releases/0.6.0.md)

## Quick start

```sh
dotnet build -c Release
dotnet run -c Release --project src/Encspect.Cli -- song.mp3
dotnet run -c Release --project src/Encspect.Cli -- --as aac damaged.bin   # skip format detection
dotnet run -c Release --project src/Encspect.Gui
```

C# on .NET, with Avalonia UI for the GUI.

## System requirements

- **Windows:** Windows 11 (x64 or ARM64), or Windows 10 22H2 (x64).
- **macOS:** 15 or later, on Apple silicon or Intel.
- **Linux:** glibc 2.27 or later, on x64 or ARM64; the GUI also needs libfontconfig and X11 (also under XWayland; native Wayland is experimental and opt-in).
- **Processor on x64:** SSE4.2 and POPCNT (Intel since 2008, AMD since 2011; [details](docs/development.md)).

Older versions of Windows and macOS are not supported or tested.

## License

[MIT](LICENSE)
