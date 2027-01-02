# Test fixtures

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. Every folder below that holds fixtures has a README.md that lists its files, the format of each, where it comes from and what its manifest's `description` says it tests.

- A new fixture carries a `description` in its manifest (`x.expected.json`); `--check` fails on one without.
- The fixtures that had none on 2026-12-01 are in `scripts/fixtures/fixtures_without_description.json`, which only shrinks.
- Files with no manifest (the fuzzer's finds, files a script changed) are listed by name.
- How the folders are made: "Fixtures and cross-checks" in [docs/development.md](../../docs/development.md).

## Folders

- [`aac`](aac/README.md): 165 fixtures. MP4 and AAC.
- [`aac/adts`](aac/adts/README.md): 136 fixtures. MP4 and AAC.
- [`aac/apple`](aac/apple/README.md): 31 fixtures. Files written by Apple's AAC encoder (`afconvert`) on macOS runners, with their `.provenance.json` records.
- [`aac/hydrogenaudio`](aac/hydrogenaudio/README.md): 3 fixtures. Files of the HydrogenAudio decoder test packs (MIT; copyright HydrogenAudio) whose cases no other fixture covers.
- [`aac/latm`](aac/latm/README.md): 14 fixtures. MP4 and AAC.
- [`aac/sample-kit`](aac/sample-kit/README.md): 45 fixtures. A selection of the files of a private sample kit, imported without running an encoder.
- [`ac3`](ac3/README.md): 140 fixtures. AC-3 and E-AC-3.
- [`ac3/damaged-units`](ac3/damaged-units/README.md): 2 fixtures. Files whose stored checksum of one unit was changed, so that unit fails its check while its data stays intact (docs/design/damaged-units.md).
- [`ac3/sample-kit`](ac3/sample-kit/README.md): 3 fixtures. A selection of the files of a private sample kit, imported without running an encoder.
- [`alac`](alac/README.md): 110 fixtures, 35 without a description. ALAC.
- [`alac/hydrogenaudio`](alac/hydrogenaudio/README.md): 2 fixtures. Files of the HydrogenAudio decoder test packs (MIT; copyright HydrogenAudio) whose cases no other fixture covers.
- [`alac/sample-kit`](alac/sample-kit/README.md): 1 fixture. A selection of the files of a private sample kit, imported without running an encoder.
- [`asf`](asf/README.md): 272 fixtures. ASF and WMA.
- [`asf/sample-kit`](asf/sample-kit/README.md): 12 fixtures. A selection of the files of a private sample kit, imported without running an encoder.
- [`dcc-studio`](dcc-studio/README.md): 20 fixtures. MPEG audio.
- [`dts`](dts/README.md): 279 fixtures. DTS and DTS-HD files.
- [`dts/xll-coded`](dts/xll-coded/README.md): 87 fixtures. A topic folder of `dts`; its scripts are those of that format.
- [`fuzz`](fuzz/README.md): 107 fixtures. Inputs the fuzzer (`tests/Encspect.Fuzz`) once failed on, kept as regression inputs of `FuzzRegressionTests`; the name starts with the format. Covers several formats and has no manifests.
- [`matroska`](matroska/README.md): 275 fixtures. Matroska and WebM.
- [`matroska/damaged-units`](matroska/damaged-units/README.md): 8 fixtures. Files whose stored checksum of one unit was changed, so that unit fails its check while its data stays intact (docs/design/damaged-units.md).
- [`measurement`](measurement/README.md): 215 fixtures. Signals, encoder-written lossy files decoded and stored as FLAC, and resampled files, each with the figures the measurements must give (`.measure.json`). Covers several formats.
- [`mp4`](mp4/README.md): 443 fixtures. MP4 and AAC.
- [`mp4/hydrogenaudio`](mp4/hydrogenaudio/README.md): 4 fixtures. Files of the HydrogenAudio decoder test packs (MIT; copyright HydrogenAudio) whose cases no other fixture covers.
- [`mpeg-audio`](mpeg-audio/README.md): 12 fixtures. MPEG audio.
- [`mpeg-audio/damaged-units`](mpeg-audio/damaged-units/README.md): 3 fixtures. Files whose stored checksum of one unit was changed, so that unit fails its check while its data stays intact (docs/design/damaged-units.md).
- [`mpeg-audio/emphasis`](mpeg-audio/emphasis/README.md): 19 fixtures. MPEG audio.
- [`mpeg-audio/extension`](mpeg-audio/extension/README.md): 20 fixtures. MPEG audio.
- [`mpeg-audio/layer1`](mpeg-audio/layer1/README.md): 18 fixtures. MPEG audio.
- [`mpeg-audio/layer2`](mpeg-audio/layer2/README.md): 97 fixtures. MPEG audio.
- [`mpeg-audio/layer3`](mpeg-audio/layer3/README.md): 278 fixtures. MPEG audio.
- [`mpeg-audio/mp3-combinations`](mpeg-audio/mp3-combinations/README.md): 8 fixtures. A topic folder of `mpeg-audio`; its scripts are those of that format.
- [`mpeg-audio/mp3-surround`](mpeg-audio/mp3-surround/README.md): 20 fixtures. MPEG audio.
- [`mpeg-audio/mp3hd`](mpeg-audio/mp3hd/README.md): 34 fixtures. MPEG audio.
- [`mpeg-audio/mp3pro`](mpeg-audio/mp3pro/README.md): 66 fixtures. MPEG audio.
- [`mpeg-audio/mp3v`](mpeg-audio/mp3v/README.md): 26 fixtures. MPEG audio.
- [`mpeg-audio/music`](mpeg-audio/music/README.md): 1 fixture. MPEG audio.
- [`mpeg-audio/sample-kit`](mpeg-audio/sample-kit/README.md): 15 fixtures. A selection of the files of a private sample kit, imported without running an encoder.
- [`mpeg-audio/stats`](mpeg-audio/stats/README.md): 9 fixtures. MPEG audio.
- [`mpeg-audio/vbr`](mpeg-audio/vbr/README.md): 73 fixtures. MPEG audio.
- [`musepack`](musepack/README.md): 103 fixtures, 100 without a description. Musepack.
- [`ogg`](ogg/README.md): 201 fixtures, 151 without a description. Ogg, Speex, Vorbis, Opus.
- [`ogg/damaged-units`](ogg/damaged-units/README.md): 3 fixtures. Files whose stored checksum of one unit was changed, so that unit fails its check while its data stays intact (docs/design/damaged-units.md).
- [`ogg/fuzz`](ogg/fuzz/README.md): 3 fixtures. Inputs the fuzzer once failed on in Ogg streams, kept as regression inputs. No manifests.
- [`ogg/hydrogenaudio`](ogg/hydrogenaudio/README.md): 7 fixtures. Files of the HydrogenAudio decoder test packs (MIT; copyright HydrogenAudio) whose cases no other fixture covers.
- [`ogg/sample-kit`](ogg/sample-kit/README.md): 2 fixtures. A selection of the files of a private sample kit, imported without running an encoder.
- [`tags`](tags/README.md): 164 fixtures. Tags.
- [`tak`](tak/README.md): 58 fixtures, 55 without a description. TAK.
- [`tta`](tta/README.md): 75 fixtures, 28 without a description. TTA.
- [`wav`](wav/README.md): 308 fixtures, 253 without a description. WAV, Wave64 and AIFF.
- [`wav/hydrogenaudio`](wav/hydrogenaudio/README.md): 2 fixtures. Files of the HydrogenAudio decoder test packs (MIT; copyright HydrogenAudio) whose cases no other fixture covers.
