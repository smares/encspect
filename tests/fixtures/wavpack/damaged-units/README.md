# Fixtures in `wavpack/damaged-units`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

Files whose stored checksum of one unit was changed, so that unit fails its check while its data stays intact (docs/design/damaged-units.md).

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `make_wavpack_damaged_units_fixtures.py`.

- Fixtures: 2.
- With a manifest: 0, of which without a description: 0.
- Without a manifest: 2.

Parent folder: [`wavpack`](../README.md).

Back to the [index of the folders](../../README.md).

## Files without a manifest (2)

- [`dsd-modulator-block-crc-changed.wv`](dsd-modulator-block-crc-changed.wv): WavPack; no manifest.
  - Alongside: [measurements](dsd-modulator-block-crc-changed.measure.json).
- [`set-block-checksum-changed.wv`](set-block-checksum-changed.wv): WavPack; no manifest.
  - Alongside: [measurements](set-block-checksum-changed.measure.json).
