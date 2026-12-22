# Fixtures in `wavpack/hydrogenaudio`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

Files of the Hydrogenaudio decoder test packs (MIT, spoon; copyright HydrogenAudio) whose cases no other fixture covers.

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `import_hydrogenaudio_fixtures.py`.

- Fixtures: 2.
- With a manifest: 2, of which without a description: 0.
- Without a manifest: 0.

Parent folder: [`wavpack`](../README.md).

Back to the [index of the folders](../../README.md).

## Taken from a test pack (2)

- [`02_bitdepth-12bit.wv`](02_bitdepth-12bit.wv): WavPack; taken from the Hydrogenaudio test pack; encoder: not stated.
  - 12 bits per sample.
  - Alongside: [manifest](02_bitdepth-12bit.expected.json), [report](02_bitdepth-12bit.report.json), [decode golden](02_bitdepth-12bit.decode.json), [provenance](02_bitdepth-12bit.provenance.json).
- [`04_channels-12ch_no_mask.wv`](04_channels-12ch_no_mask.wv): WavPack; taken from the Hydrogenaudio test pack; encoder: not stated.
  - Twelve channels without a channel mask.
  - Alongside: [manifest](04_channels-12ch_no_mask.expected.json), [report](04_channels-12ch_no_mask.report.json), [decode golden](04_channels-12ch_no_mask.decode.json), [provenance](04_channels-12ch_no_mask.provenance.json).
