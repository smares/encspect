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

Encspect is a pre-release in development. This README describes the main branch, which can be ahead of the last release, 0.5.5; what that release contains is in [its own README](https://github.com/smares/encspect/blob/v0.5.5/README.md). Download builds for Windows, macOS and Linux from the [releases page](https://github.com/smares/encspect/releases); they are not signed (see the release notes). The plan is in [docs/plan.md](docs/plan.md).

Formats read so far ([details](docs/formats/README.md)):

- DCC-Studio (`.mpp`), the MPEG-1 Layer I files of the Digital Compact Cassette's PC program, read and decoded as MPEG audio.
- MPEG audio: MP1, MP2 and MP3, with VBR headers, mp3PRO, MP3+V, MP3 Surround (its spatial data read and CRC-checked, and applied to decode 5.1, without the coherence values), mp3HD (decoded to the original audio; its checks cover the coded data only) and MPEG-2 multichannel, also in MP4, Matroska, ASF and WAV; decoded for `--measure` (Layers I to III, the MPEG-2 multichannel extension where it rides in the base frames, mp3PRO's band replication at twice the core's rate and MP3+V's sines and noise bands)
- MP4, M4A, M4B, 3GP and QuickTime files
- AAC in MP4, ADTS and ADIF, including HE-AAC, HE-AAC v2 and xHE-AAC; AAC LC, HE-AAC and HE-AAC v2, AAC Main and LTP, and ER AAC LC, LTP, LD and ELD are decoded for `--measure`, and so is xHE-AAC (USAC) but for its time-warped MDCT, a frame of PVC mode 3 and MPEG Surround 2-1-2 of a configuration without SBR, with more than 28 bands that carry residual or phase data, or with stereoConfigIndex 3 over harmonic SBR, and the DFT-based harmonic transposer (what is not decoded is in [aac.md](docs/formats/aac.md))
- Ogg, with Speex, Vorbis and Opus (Opus also in MP4 and Matroska); Speex, Vorbis and Opus are decoded for `--measure`
- Musepack SV4 to SV8, decoded for `--measure` (SV4 to SV6 as libmpcdec 1.2.6 decodes them)
- AC-3 and E-AC-3, raw and in MP4, with the object audio (JOC) that Dolby Atmos adds; both are decoded for `--measure`
- DTS (core, XCh, X96, XXCH and the DTS-HD extension substreams with the lossless extension's channel sets and the DTS:X signal), raw and in MP4; the core's subframes are read for "Coded Bandwidth" and block switching, and the core is decoded for `--measure`
- DTS-HD files (`.dtshd`)
- WavPack (lossless, hybrid and DSD), `.wv` and `.wvc`, a `.wv` read and decoded with its `.wvc` beside it, with an optional decode that verifies the CRCs and the MD5 of the audio; the files of WavPack 1 to 3 are read at header level and decoded, with the CRC of version 3 compared
- FLAC (`.flac`, and in Ogg, MP4 and Matroska), with an optional decode that verifies the MD5 of the audio
- Monkey's Audio (`.ape`), with an optional decode of files of versions 3.80 to 3.99 and 4.11 that verifies the CRC or checksum of every frame
- TTA (`.tta`), verified by the CRC-32s of its header, seek table and frames, and decoded for `--measure` (audio format 1)
- OptimFROG (`.ofr`, `.ofs`, `.ofc`) at header level, an `.ofs` read with its `.ofc` beside it: its blocks, stored WAV header and encoder settings, verified by the CRC-32 of every data block
- TAK (`.tak`): its metadata objects with their CRC-24s, stream info, encoder preset and stored WAV header, and its frames with their header and data CRC-24s, decoded (codecs 2 and 4; 8, 16 and 24 bits) to compare the MD5 where the stream stores one and for `--measure`
- Apple Lossless (ALAC) frame by frame in MP4 and M4A and in Matroska, with its elements, filters and residual codes walked, and decoded for `--measure` (ALAC stores no checksum to verify)
- Dolby TrueHD and MLP (`.thd`, `.mlp`, and in MP4 and Matroska), with an optional decode that verifies the lossless checks of the audio
- ASF (`.wma`, `.wmv`, `.asf`) with Windows Media Audio (versions 1 and 2, Professional, Lossless and Voice frame by frame, each decoded for `--measure`), and MPEG audio, AC-3, PCM, A-law and mu-law read by their parsers
- WAV (`.wav`; RIFF, RIFX, RF64 and BW64), Wave64 (`.w64`) and AIFF (`.aif`, `.aiff`, `.aifc`) with all their chunks; PCM, floating-point and compressed formats at header level (PCM, floating-point, A-law and mu-law samples and Microsoft ADPCM, IMA ADPCM and GSM 6.10 are decoded for `--measure`), and MPEG audio, AC-3, E-AC-3 and DTS in WAV read by their parsers, and AC-3, E-AC-3, DTS, AAC and MPEG audio also as IEC 61937 bursts in the samples
- Matroska and WebM (`.mka`, `.mkv`, `.webm`) with MPEG audio, AAC, AC-3, E-AC-3, DTS, Vorbis, Opus, FLAC, WavPack, Dolby TrueHD, MLP, Apple Lossless, TTA and PCM audio read by their parsers, and the codings that `A_MS/ACM` carries (Windows Media Audio, PCM, A-law, mu-law, MPEG audio, AC-3, E-AC-3 and DTS)

Tags ([details](docs/tags/README.md)): ID3v1, ID3v2, APEv1, APEv2, Lyrics3 v1, Lyrics3 v2 and Vorbis comments, and the containers' own metadata: ASF and WMA, MP4 (iTunes, QuickTime and Nero), Matroska, WAV and AIFF.

Protection: streams that a container encrypts or locks are reported with their scheme and DRM systems, without decrypting: Common Encryption in MP4, iTunes protection and Audible entries, Windows Media DRM in ASF, and ContentEncryption in Matroska.

Measurements: with `--measure`, the formats that have a decoder (FLAC, WavPack, Monkey's Audio, ALAC, TTA, TAK, Dolby TrueHD and MLP, MPEG audio Layers I to III, Vorbis, Opus, Musepack, Speex, AC-3, E-AC-3, the DTS core, AAC (LC, HE-AAC, HE-AAC v2, Main, LTP and ER AAC) and xHE-AAC (USAC), Windows Media Audio (versions 1 and 2, Professional, Lossless and Voice), WavPack's DSD converted to PCM, and the samples of WAV, Wave64 and AIFF, with Microsoft ADPCM, IMA ADPCM and GSM 6.10) get the average spectrum, the spectral cutoff and its companions (spectral bandwidth, spectral slope, partial cutoff, mid and side spectra, the inter-channel coherence, the replicated bands, spectral holes, the Nyquist edge and the ultrasonic band power, for streams whose spectrum reaches 40 kHz) of their decoded audio, the spectrogram and waveform behind them, the levels (sample peak, RMS level, DC offset, clipping runs, digital silence and bit-depth usage), the loudness (integrated, range, maxima; ITU-R BS.1770-5 and EBU R 128) and the true peak ([details](docs/cli.md)). The GUI's detail window decodes and measures a file with Decode Audio and draws the waveform, the spectrogram, the spectrum and the loudness under the heading Audio of its Graphs tab ([details](docs/gui.md)).

Version 0.5 adds the AAC decoders (AAC LC, HE-AAC and HE-AAC v2, Main, LTP, ER AAC and xHE-AAC), the Windows Media Audio decoders (versions 1 and 2, Professional, Lossless and Voice) and the Microsoft ADPCM, IMA ADPCM and GSM 6.10 decoders, routes PCM, A-law, mu-law and MPEG Layer I and II in ASF, and converts WavPack's DSD to PCM for the measurements. Version 0.5.5 is the GUI's release: Avalonia 12.2.1 with the Fluent 2 theme, a new file list, and a NativeAOT program that starts faster, with its native libraries beside it in the archive; the analysis and the reports are those of 0.5.0, apart from the work allowance of the Windows Media Audio Voice decoder. Next: 0.6, what files state about their gain and loudness, and the MP3 extensions ([plan](docs/plan.md#milestones); what each format reads by depth is in [formats](docs/formats/README.md#depth-by-format)).

The decoders exist for analysis only: Encspect does not play or convert audio, and users are responsible for the laws where they live ([details](docs/cli.md#what-the-decoders-are-for)).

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
- [Release notes](docs/releases/0.5.5.md)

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
