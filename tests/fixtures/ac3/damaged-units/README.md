# Fixtures in `ac3/damaged-units`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

Files whose stored checksum of one unit was changed, so that unit fails its check while its data stays intact (docs/design/damaged-units.md).

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `make_mpeg_ac3_damaged_units_fixtures.py`.

- Fixtures: 2.
- With a manifest: 0, of which without a description: 0.
- Without a manifest: 2.

Parent folder: [`ac3`](../README.md).

Back to the [index of the folders](../../README.md).

## Files without a manifest (2)

- [`external-ffmpeg-eac3-stereo-96k-crc-changed.eac3`](external-ffmpeg-eac3-stereo-96k-crc-changed.eac3): E-AC-3; no manifest.
  - Alongside: [decode golden](external-ffmpeg-eac3-stereo-96k-crc-changed.decode.json), [measurements](external-ffmpeg-eac3-stereo-96k-crc-changed.measure.json).
- [`external-ffmpeg-stereo-192k-crc1-crc2-changed.ac3`](external-ffmpeg-stereo-192k-crc1-crc2-changed.ac3): AC-3; no manifest.
  - Alongside: [decode golden](external-ffmpeg-stereo-192k-crc1-crc2-changed.decode.json), [measurements](external-ffmpeg-stereo-192k-crc1-crc2-changed.measure.json).
