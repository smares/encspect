# Fixtures in `monkeys-audio/hydrogenaudio`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

Files of the Hydrogenaudio decoder test packs (MIT, spoon; copyright HydrogenAudio) whose cases no other fixture covers.

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `import_hydrogenaudio_fixtures.py`.

- Fixtures: 2.
- With a manifest: 2, of which without a description: 0.
- Without a manifest: 0.

Parent folder: [`monkeys-audio`](../README.md).

Back to the [index of the folders](../../README.md).

## Taken from a test pack (2)

- [`02_bitdepth-20bit_c2000.ape`](02_bitdepth-20bit_c2000.ape): Monkey's Audio; taken from the Hydrogenaudio test pack; encoder: Monkey's Audio 13.72.
  - 20-bit audio in 24-bit samples, stated by the valid bits of a WAVEFORMATEXTENSIBLE header that the file stores; the analyzer reports 24 bits.
  - Alongside: [manifest](02_bitdepth-20bit_c2000.expected.json), [report](02_bitdepth-20bit_c2000.report.json), [decode golden](02_bitdepth-20bit_c2000.decode.json), [provenance](02_bitdepth-20bit_c2000.provenance.json).
- [`04_channels-32ch.ape`](04_channels-32ch.ape): Monkey's Audio; taken from the Hydrogenaudio test pack; encoder: Monkey's Audio 13.72.
  - 32 channels, the most the format allows.
  - Alongside: [manifest](04_channels-32ch.expected.json), [report](04_channels-32ch.report.json), [decode golden](04_channels-32ch.decode.json), [provenance](04_channels-32ch.provenance.json).
