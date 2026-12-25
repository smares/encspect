# Test fixtures

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. Every folder below that holds fixtures has a README.md that lists its files, the format of each, where it comes from and what its manifest's `description` says it tests.

- A new fixture carries a `description` in its manifest (`x.expected.json`); `--check` fails on one without.
- The fixtures that had none on 2026-12-01 are in `scripts/fixtures/fixtures_without_description.json`, which only shrinks.
- Files with no manifest (the fuzzer's finds, files a script changed) are listed by name.
- How the folders are made: "Fixtures and cross-checks" in [docs/development.md](../../docs/development.md).

## Folders

- [`asf`](asf/README.md): 272 fixtures. ASF and WMA.
- [`asf/sample-kit`](asf/sample-kit/README.md): 12 fixtures. A selection of the files of a private sample kit, imported without running an encoder.
- [`mpeg-audio`](mpeg-audio/README.md): 259 fixtures. MPEG audio.
- [`mpeg-audio/damaged-units`](mpeg-audio/damaged-units/README.md): 3 fixtures. Files whose stored checksum of one unit was changed, so that unit fails its check while its data stays intact (docs/design/damaged-units.md).
- [`mpeg-audio/emphasis`](mpeg-audio/emphasis/README.md): 19 fixtures. MPEG audio.
- [`mpeg-audio/layer2`](mpeg-audio/layer2/README.md): 74 fixtures. MPEG audio.
- [`mpeg-audio/layer3`](mpeg-audio/layer3/README.md): 50 fixtures. MPEG audio.
- [`mpeg-audio/mp3-combinations`](mpeg-audio/mp3-combinations/README.md): 5 fixtures. A topic folder of `mpeg-audio`; its scripts are those of that format.
- [`mpeg-audio/mp3-surround`](mpeg-audio/mp3-surround/README.md): 4 fixtures. MPEG audio.
- [`mpeg-audio/mp3hd`](mpeg-audio/mp3hd/README.md): 3 fixtures. MPEG audio.
- [`mpeg-audio/mp3pro`](mpeg-audio/mp3pro/README.md): 58 fixtures. MPEG audio.
- [`mpeg-audio/mp3v`](mpeg-audio/mp3v/README.md): 26 fixtures. MPEG audio.
- [`mpeg-audio/music`](mpeg-audio/music/README.md): 1 fixture. MPEG audio.
- [`mpeg-audio/sample-kit`](mpeg-audio/sample-kit/README.md): 15 fixtures. A selection of the files of a private sample kit, imported without running an encoder.
- [`mpeg-audio/stats`](mpeg-audio/stats/README.md): 9 fixtures. MPEG audio.
- [`mpeg-audio/vbr`](mpeg-audio/vbr/README.md): 73 fixtures. MPEG audio.
- [`tags`](tags/README.md): 164 fixtures. Tags.
- [`wav`](wav/README.md): 304 fixtures, 253 without a description. WAV, Wave64 and AIFF.
- [`wav/hydrogenaudio`](wav/hydrogenaudio/README.md): 2 fixtures. Files of the Hydrogenaudio decoder test packs (MIT; copyright HydrogenAudio) whose cases no other fixture covers.
