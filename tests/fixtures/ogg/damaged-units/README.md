# Fixtures in `ogg/damaged-units`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

Files whose stored checksum of one unit was changed, so that unit fails its check while its data stays intact (docs/design/damaged-units.md).

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `make_ogg_matroska_damaged_units_fixtures.py`.

- Fixtures: 3.
- With a manifest: 0, of which without a description: 0.
- Without a manifest: 3.

Parent folder: [`ogg`](../README.md).

Back to the [index of the folders](../../README.md).

## Files without a manifest (3)

- [`external-libopus-stereo-hybrid-20ms-repaged-page-crc-changed.opus`](external-libopus-stereo-hybrid-20ms-repaged-page-crc-changed.opus): Ogg Opus; no manifest.
  - Alongside: [decode golden](external-libopus-stereo-hybrid-20ms-repaged-page-crc-changed.decode.json), [measurements](external-libopus-stereo-hybrid-20ms-repaged-page-crc-changed.measure.json).
- [`external-oggenc-q10-page-crc-changed.ogg`](external-oggenc-q10-page-crc-changed.ogg): Ogg; no manifest.
  - Alongside: [decode golden](external-oggenc-q10-page-crc-changed.decode.json), [measurements](external-oggenc-q10-page-crc-changed.measure.json).
- [`external-speexenc-wb-repaged-page-crc-changed.spx`](external-speexenc-wb-repaged-page-crc-changed.spx): Ogg Speex; no manifest.
  - Alongside: [decode golden](external-speexenc-wb-repaged-page-crc-changed.decode.json), [measurements](external-speexenc-wb-repaged-page-crc-changed.measure.json).
