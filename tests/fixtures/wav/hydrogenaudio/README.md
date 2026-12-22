# Fixtures in `wav/hydrogenaudio`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

Files of the Hydrogenaudio decoder test packs (MIT, spoon; copyright HydrogenAudio) whose cases no other fixture covers.

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `import_hydrogenaudio_fixtures.py`.

- Fixtures: 2.
- With a manifest: 2, of which without a description: 0.
- Without a manifest: 0.

Parent folder: [`wav`](../README.md).

Back to the [index of the folders](../../README.md).

## Taken from a test pack (2)

- [`02_extensible-alaw_subformat.wav`](02_extensible-alaw_subformat.wav): WAV; taken from the Hydrogenaudio test pack; encoder: not stated.
  - A-law named by the sub-format of an extensible format chunk.
  - Alongside: [manifest](02_extensible-alaw_subformat.expected.json), [report](02_extensible-alaw_subformat.report.json), [decode golden](02_extensible-alaw_subformat.decode.json), [provenance](02_extensible-alaw_subformat.provenance.json).
- [`02_extensible-pcm16_18ch_mask_3ffff.wav`](02_extensible-pcm16_18ch_mask_3ffff.wav): WAV; taken from the Hydrogenaudio test pack; encoder: not stated.
  - 18 channels with a channel mask that sets all 18 defined speaker positions.
  - Alongside: [manifest](02_extensible-pcm16_18ch_mask_3ffff.expected.json), [report](02_extensible-pcm16_18ch_mask_3ffff.report.json), [decode golden](02_extensible-pcm16_18ch_mask_3ffff.decode.json), [provenance](02_extensible-pcm16_18ch_mask_3ffff.provenance.json).
