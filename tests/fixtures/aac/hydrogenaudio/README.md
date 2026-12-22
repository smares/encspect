# Fixtures in `aac/hydrogenaudio`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

Files of the Hydrogenaudio decoder test packs (MIT, spoon; copyright HydrogenAudio) whose cases no other fixture covers.

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `import_hydrogenaudio_fixtures.py`.

- Fixtures: 4.
- With a manifest: 4, of which without a description: 0.
- Without a manifest: 0.

Parent folder: [`aac`](../README.md).

Back to the [index of the folders](../../README.md).

## Written by an encoder (4)

- [`01_lc-rate_escape_37800.m4a`](01_lc-rate_escape_37800.m4a): MP4; encoder: scripts/fixtures/import_hydrogenaudio_fixtures.py.
  - A sampling rate of 37,800 Hz, which no sampling frequency index stands for: the AudioSpecificConfig states it by the escape value.
  - Alongside: [manifest](01_lc-rate_escape_37800.expected.json), [report](01_lc-rate_escape_37800.report.json), [provenance](01_lc-rate_escape_37800.provenance.json).
- [`09_channels-4_0.m4a`](09_channels-4_0.m4a): MP4; encoder: scripts/fixtures/import_hydrogenaudio_fixtures.py.
  - AAC with channel configuration 4 (center, left and right front, back center).
  - Alongside: [manifest](09_channels-4_0.expected.json), [report](09_channels-4_0.report.json), [provenance](09_channels-4_0.provenance.json).
- [`09_channels-7_1_front_wide.m4a`](09_channels-7_1_front_wide.m4a): MP4; encoder: scripts/fixtures/import_hydrogenaudio_fixtures.py.
  - AAC with channel configuration 7, whose two front pairs are front left and right of center and front left and right.
  - Alongside: [manifest](09_channels-7_1_front_wide.expected.json), [report](09_channels-7_1_front_wide.report.json), [provenance](09_channels-7_1_front_wide.provenance.json).
- [`15_invalid-reserved_object_type.m4a`](15_invalid-reserved_object_type.m4a): MP4; encoder: scripts/fixtures/import_hydrogenaudio_fixtures.py.
  - An AudioSpecificConfig with a reserved audio object type (82): no unit is analyzed.
  - Alongside: [manifest](15_invalid-reserved_object_type.expected.json), [report](15_invalid-reserved_object_type.report.json), [provenance](15_invalid-reserved_object_type.provenance.json).
