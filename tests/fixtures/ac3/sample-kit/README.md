# Fixtures in `ac3/sample-kit`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

A selection of the files of a private sample kit, imported without running an encoder.

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `import_sample_kit_fixtures.py`.

- Fixtures: 1.
- With a manifest: 1, of which without a description: 0.
- Without a manifest: 0.

Parent folder: [`ac3`](../README.md).

Back to the [index of the folders](../../README.md).

## Written by an encoder (1)

- [`external-ms-ac3-44k-mono-64k.ac3`](external-ms-ac3-44k-mono-64k.ac3): AC-3; encoder: Microsoft Dolby Digital Encoder MFT (Media Foundation).
  - What ffprobe reads of the file (crosscheck_sample_kit_fixtures.py recomputes it and adds MediaInfo's reading).
  - Alongside: [manifest](external-ms-ac3-44k-mono-64k.expected.json), [report](external-ms-ac3-44k-mono-64k.report.json), [decode golden](external-ms-ac3-44k-mono-64k.decode.json), [provenance](external-ms-ac3-44k-mono-64k.provenance.json).
