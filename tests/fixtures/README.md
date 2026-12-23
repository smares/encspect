# Test fixtures

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. Every folder below that holds fixtures has a README.md that lists its files, the format of each, where it comes from and what its manifest's `description` says it tests.

- A new fixture carries a `description` in its manifest (`x.expected.json`); `--check` fails on one without.
- The fixtures that had none on 2026-12-01 are in `scripts/fixtures/fixtures_without_description.json`, which only shrinks.
- Files with no manifest (the fuzzer's finds, files a script changed) are listed by name.
- How the folders are made: "Fixtures and cross-checks" in [docs/development.md](../../docs/development.md).

## Folders

- [`aac`](aac/README.md): 120 fixtures. MP4 and AAC.
- [`aac/adts`](aac/adts/README.md): 131 fixtures. MP4 and AAC.
- [`aac/apple`](aac/apple/README.md): 31 fixtures. Files written by Apple's AAC encoder (`afconvert`) on macOS runners, with their `.provenance.json` records.
- [`aac/sample-kit`](aac/sample-kit/README.md): 45 fixtures. A selection of the files of a private sample kit, imported without running an encoder.
- [`alac`](alac/README.md): 110 fixtures, 35 without a description. ALAC.
- [`alac/sample-kit`](alac/sample-kit/README.md): 1 fixture. A selection of the files of a private sample kit, imported without running an encoder.
- [`fuzz`](fuzz/README.md): 100 fixtures. Inputs the fuzzer (`tests/Encspect.Fuzz`) once failed on, kept as regression inputs of `FuzzRegressionTests`; the name starts with the format. Covers several formats and has no manifests.
- [`matroska`](matroska/README.md): 271 fixtures. Matroska and WebM.
- [`matroska/damaged-units`](matroska/damaged-units/README.md): 8 fixtures. Files whose stored checksum of one unit was changed, so that unit fails its check while its data stays intact (docs/design/damaged-units.md).
- [`measurement`](measurement/README.md): 215 fixtures. Signals, encoder-written lossy files decoded and stored as FLAC, and resampled files, each with the figures the measurements must give (`.measure.json`). Covers several formats.
- [`mp4`](mp4/README.md): 356 fixtures. MP4 and AAC.
- [`tags`](tags/README.md): 152 fixtures. Tags.
