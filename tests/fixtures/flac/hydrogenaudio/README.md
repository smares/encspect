# Fixtures in `flac/hydrogenaudio`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

Files of the Hydrogenaudio decoder test packs (MIT, spoon; copyright HydrogenAudio) whose cases no other fixture covers.

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `import_hydrogenaudio_fixtures.py`.

- Fixtures: 3.
- With a manifest: 3, of which without a description: 0.
- Without a manifest: 0.

Parent folder: [`flac`](../README.md).

Back to the [index of the folders](../../README.md).

## Taken from a test pack (3)

- [`01_bitdepth-17bit.flac`](01_bitdepth-17bit.flac): FLAC; taken from the Hydrogenaudio test pack; encoder: src.hydrogenaudio.org test writer.
  - 17 bits per sample, a depth between those of the other FLAC fixtures; the frame headers cannot code it, so it is STREAMINFO's.
  - Alongside: [manifest](01_bitdepth-17bit.expected.json), [report](01_bitdepth-17bit.report.json), [decode golden](01_bitdepth-17bit.decode.json), [provenance](01_bitdepth-17bit.provenance.json).
- [`03_channels-7ch.flac`](03_channels-7ch.flac): FLAC; taken from the Hydrogenaudio test pack; encoder: src.hydrogenaudio.org test writer.
  - Seven channels (the 6.1 assignment of RFC 9639), a channel count the other FLAC fixtures lack.
  - Alongside: [manifest](03_channels-7ch.expected.json), [report](03_channels-7ch.report.json), [decode golden](03_channels-7ch.decode.json), [provenance](03_channels-7ch.provenance.json).
- [`09_invalid-partition_equal_to_order.flac`](09_invalid-partition_equal_to_order.flac): FLAC; taken from the Hydrogenaudio test pack; encoder: src.hydrogenaudio.org test writer.
  - Residuals whose partition order makes the first partition no larger than the predictor order, leaving it empty: decoded as flac and FFmpeg do, with flac.partition-order-too-high.
  - Alongside: [manifest](09_invalid-partition_equal_to_order.expected.json), [report](09_invalid-partition_equal_to_order.report.json), [decode golden](09_invalid-partition_equal_to_order.decode.json), [provenance](09_invalid-partition_equal_to_order.provenance.json).
