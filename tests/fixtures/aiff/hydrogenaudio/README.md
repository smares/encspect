# Fixtures in `aiff/hydrogenaudio`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

Files of the Hydrogenaudio decoder test packs (MIT, spoon; copyright HydrogenAudio) whose cases no other fixture covers.

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `import_hydrogenaudio_fixtures.py`.

- Fixtures: 3.
- With a manifest: 3, of which without a description: 0.
- Without a manifest: 0.

Parent folder: [`aiff`](../README.md).

Back to the [index of the folders](../../README.md).

## Taken from a test pack (3)

- [`01_valid-pcm01_1ch_odd_bits.aif`](01_valid-pcm01_1ch_odd_bits.aif): AIF; taken from the Hydrogenaudio test pack; encoder: not stated.
  - A sample size of 1 bit, the smallest AIFF allows.
  - Alongside: [manifest](01_valid-pcm01_1ch_odd_bits.expected.json), [report](01_valid-pcm01_1ch_odd_bits.report.json), [decode golden](01_valid-pcm01_1ch_odd_bits.decode.json), [provenance](01_valid-pcm01_1ch_odd_bits.provenance.json).
- [`04_layout-comm_after_ssnd.aif`](04_layout-comm_after_ssnd.aif): AIF; taken from the Hydrogenaudio test pack; encoder: not stated.
  - The Common Chunk after the Sound Data Chunk in a plain AIFF file.
  - Alongside: [manifest](04_layout-comm_after_ssnd.expected.json), [report](04_layout-comm_after_ssnd.report.json), [decode golden](04_layout-comm_after_ssnd.decode.json), [provenance](04_layout-comm_after_ssnd.provenance.json).
- [`05_damaged-aiff_with_aifc_style_comm.aif`](05_damaged-aiff_with_aifc_style_comm.aif): AIF; taken from the Hydrogenaudio test pack; encoder: not stated.
  - An AIFF file (not AIFF-C) whose Common Chunk goes on with a compression type and name, as AIFF-C's does.
  - Alongside: [manifest](05_damaged-aiff_with_aifc_style_comm.expected.json), [report](05_damaged-aiff_with_aifc_style_comm.report.json), [decode golden](05_damaged-aiff_with_aifc_style_comm.decode.json), [provenance](05_damaged-aiff_with_aifc_style_comm.provenance.json).
