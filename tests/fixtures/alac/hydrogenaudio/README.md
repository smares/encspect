# Fixtures in `alac/hydrogenaudio`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

Files of the Hydrogenaudio decoder test packs (MIT, spoon; copyright HydrogenAudio) whose cases no other fixture covers.

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `import_hydrogenaudio_fixtures.py`.

- Fixtures: 2.
- With a manifest: 2, of which without a description: 0.
- Without a manifest: 0.

Parent folder: [`alac`](../README.md).

Back to the [index of the folders](../../README.md).

## Taken from a test pack (2)

- [`03_channels-5ch.m4a`](03_channels-5ch.m4a): MP4; taken from the Hydrogenaudio test pack; encoder: not stated.
  - Five channels in the ALAC 5.0 layout, in a channel layout box after the cookie.
  - Alongside: [manifest](03_channels-5ch.expected.json), [report](03_channels-5ch.report.json), [decode golden](03_channels-5ch.decode.json), [measurements](03_channels-5ch.measure.json), [provenance](03_channels-5ch.provenance.json).
- [`03_channels-7ch.m4a`](03_channels-7ch.m4a): MP4; taken from the Hydrogenaudio test pack; encoder: not stated.
  - Seven channels in the ALAC 6.1 layout, in a channel layout box after the cookie.
  - Alongside: [manifest](03_channels-7ch.expected.json), [report](03_channels-7ch.report.json), [decode golden](03_channels-7ch.decode.json), [measurements](03_channels-7ch.measure.json), [provenance](03_channels-7ch.provenance.json).
