# Test fixtures

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. Every folder below that holds fixtures has a README.md that lists its files, the format of each, where it comes from and what its manifest's `description` says it tests.

- A new fixture carries a `description` in its manifest (`x.expected.json`); `--check` fails on one without.
- The fixtures that had none on 2026-12-01 are in `scripts/fixtures/fixtures_without_description.json`, which only shrinks.
- Files with no manifest (the fuzzer's finds, files a script changed) are listed by name.
- How the folders are made: "Fixtures and cross-checks" in [docs/development.md](../../docs/development.md).

## Folders

- [`fuzz`](fuzz/README.md): 103 fixtures. Inputs the fuzzer (`tests/Encspect.Fuzz`) once failed on, kept as regression inputs of `FuzzRegressionTests`; the name starts with the format. Covers several formats and has no manifests.
- [`matroska`](matroska/README.md): 274 fixtures. Matroska and WebM.
- [`matroska/damaged-units`](matroska/damaged-units/README.md): 8 fixtures. Files whose stored checksum of one unit was changed, so that unit fails its check while its data stays intact (docs/design/damaged-units.md).
- [`measurement`](measurement/README.md): 215 fixtures. Signals, encoder-written lossy files decoded and stored as FLAC, and resampled files, each with the figures the measurements must give (`.measure.json`). Covers several formats.
- [`mp4`](mp4/README.md): 360 fixtures. MP4 and AAC.
- [`mp4/hydrogenaudio`](mp4/hydrogenaudio/README.md): 4 fixtures. Files of the HydrogenAudio decoder test packs (MIT; copyright HydrogenAudio) whose cases no other fixture covers.
- [`ogg`](ogg/README.md): 196 fixtures, 151 without a description. Ogg, Speex, Vorbis, Opus.
- [`ogg/damaged-units`](ogg/damaged-units/README.md): 3 fixtures. Files whose stored checksum of one unit was changed, so that unit fails its check while its data stays intact (docs/design/damaged-units.md).
- [`ogg/fuzz`](ogg/fuzz/README.md): 3 fixtures. Inputs the fuzzer once failed on in Ogg streams, kept as regression inputs. No manifests.
- [`ogg/hydrogenaudio`](ogg/hydrogenaudio/README.md): 7 fixtures. Files of the HydrogenAudio decoder test packs (MIT; copyright HydrogenAudio) whose cases no other fixture covers.
- [`ogg/sample-kit`](ogg/sample-kit/README.md): 2 fixtures. A selection of the files of a private sample kit, imported without running an encoder.
