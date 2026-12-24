# Test fixtures

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. Every folder below that holds fixtures has a README.md that lists its files, the format of each, where it comes from and what its manifest's `description` says it tests.

- A new fixture carries a `description` in its manifest (`x.expected.json`); `--check` fails on one without.
- The fixtures that had none on 2026-12-01 are in `scripts/fixtures/fixtures_without_description.json`, which only shrinks.
- Files with no manifest (the fuzzer's finds, files a script changed) are listed by name.
- How the folders are made: "Fixtures and cross-checks" in [docs/development.md](../../docs/development.md).

## Folders

- [`asf`](asf/README.md): 263 fixtures. ASF and WMA.
- [`asf/sample-kit`](asf/sample-kit/README.md): 12 fixtures. A selection of the files of a private sample kit, imported without running an encoder.
- [`dts`](dts/README.md): 239 fixtures. DTS and DTS-HD files.
- [`matroska`](matroska/README.md): 271 fixtures. Matroska and WebM.
- [`matroska/damaged-units`](matroska/damaged-units/README.md): 8 fixtures. Files whose stored checksum of one unit was changed, so that unit fails its check while its data stays intact (docs/design/damaged-units.md).
- [`mp4`](mp4/README.md): 356 fixtures. MP4 and AAC.
- [`mp4/hydrogenaudio`](mp4/hydrogenaudio/README.md): 4 fixtures. Files of the Hydrogenaudio decoder test packs (MIT; copyright HydrogenAudio) whose cases no other fixture covers.
- [`mpeg-audio`](mpeg-audio/README.md): 259 fixtures. MPEG audio.
- [`mpeg-audio/damaged-units`](mpeg-audio/damaged-units/README.md): 3 fixtures. Files whose stored checksum of one unit was changed, so that unit fails its check while its data stays intact (docs/design/damaged-units.md).
- [`mpeg-audio/emphasis`](mpeg-audio/emphasis/README.md): 19 fixtures. MPEG audio.
- [`mpeg-audio/layer2`](mpeg-audio/layer2/README.md): 74 fixtures. MPEG audio.
- [`mpeg-audio/layer3`](mpeg-audio/layer3/README.md): 49 fixtures. MPEG audio.
- [`mpeg-audio/mp3pro`](mpeg-audio/mp3pro/README.md): 58 fixtures. MPEG audio.
- [`mpeg-audio/mp3v`](mpeg-audio/mp3v/README.md): 24 fixtures. MPEG audio.
- [`mpeg-audio/music`](mpeg-audio/music/README.md): 1 fixture. MPEG audio.
- [`mpeg-audio/sample-kit`](mpeg-audio/sample-kit/README.md): 15 fixtures. A selection of the files of a private sample kit, imported without running an encoder.
- [`mpeg-audio/stats`](mpeg-audio/stats/README.md): 9 fixtures. MPEG audio.
- [`mpeg-audio/vbr`](mpeg-audio/vbr/README.md): 73 fixtures. MPEG audio.
- [`wav`](wav/README.md): 304 fixtures, 253 without a description. WAV, Wave64 and AIFF.
- [`wav/hydrogenaudio`](wav/hydrogenaudio/README.md): 2 fixtures. Files of the Hydrogenaudio decoder test packs (MIT; copyright HydrogenAudio) whose cases no other fixture covers.
