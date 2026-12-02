# Fixtures in `mpeg-audio/damaged-units`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

Files whose stored checksum of one unit was changed, so that unit fails its check while its data stays intact (docs/design/damaged-units.md).

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `make_mpeg_ac3_damaged_units_fixtures.py`.

- Fixtures: 3.
- With a manifest: 0, of which without a description: 0.
- Without a manifest: 3.

Parent folder: [`mpeg-audio`](../README.md).

Back to the [index of the folders](../../README.md).

## Files without a manifest (3)

- [`external-lame-crc-crc-changed.mp3`](external-lame-crc-crc-changed.mp3): MPEG audio; no manifest.
  - Alongside: [decode golden](external-lame-crc-crc-changed.decode.json), [measurements](external-lame-crc-crc-changed.measure.json).
- [`external-twolame-crc-stereo-crc-changed.mp2`](external-twolame-crc-stereo-crc-changed.mp2): MPEG audio Layer II; no manifest.
  - Alongside: [decode golden](external-twolame-crc-stereo-crc-changed.decode.json), [measurements](external-twolame-crc-stereo-crc-changed.measure.json).
- [`layer1-crc-changed.mp1`](layer1-crc-changed.mp1): MPEG audio Layer I; no manifest.
  - Alongside: [decode golden](layer1-crc-changed.decode.json), [measurements](layer1-crc-changed.measure.json).
