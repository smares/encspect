# Test fixtures

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. Every folder below that holds fixtures has a README.md that lists its files, the format of each, where it comes from and what its manifest's `description` says it tests.

- A new fixture carries a `description` in its manifest (`x.expected.json`); `--check` fails on one without.
- The fixtures that had none on 2026-12-01 are in `scripts/fixtures/fixtures_without_description.json`, which only shrinks.
- Files with no manifest (the fuzzer's finds, files a script changed) are listed by name.
- How the folders are made: "Fixtures and cross-checks" in [docs/development.md](../../docs/development.md).

## Folders

- [`aac`](aac/README.md): 114 fixtures. MP4 and AAC.
- [`aac/adts`](aac/adts/README.md): 131 fixtures. MP4 and AAC.
- [`aac/apple`](aac/apple/README.md): 31 fixtures. Files written by Apple's AAC encoder (`afconvert`) on macOS runners, with their `.provenance.json` records.
- [`aac/sample-kit`](aac/sample-kit/README.md): 45 fixtures. A selection of the files of a private sample kit, imported without running an encoder.
- [`mp4`](mp4/README.md): 356 fixtures. MP4 and AAC.
