# Fixtures in `ogg/hydrogenaudio`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

Files of the Hydrogenaudio decoder test packs (MIT, spoon; copyright HydrogenAudio) whose cases no other fixture covers.

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `import_hydrogenaudio_fixtures.py`.

- Fixtures: 7.
- With a manifest: 7, of which without a description: 0.
- Without a manifest: 0.

Parent folder: [`ogg`](../README.md).

Back to the [index of the folders](../../README.md).

## Taken from a test pack (7)

- [`03_channels-3_0_l_c_r.ogg`](03_channels-3_0_l_c_r.ogg): Ogg; taken from the Hydrogenaudio test pack; encoder: libvorbis 1.3.7.
  - Vorbis with three channels (left, center, right).
  - Alongside: [manifest](03_channels-3_0_l_c_r.expected.json), [report](03_channels-3_0_l_c_r.report.json), [decode golden](03_channels-3_0_l_c_r.decode.json), [provenance](03_channels-3_0_l_c_r.provenance.json).
- [`03_channels-6_1.ogg`](03_channels-6_1.ogg): Ogg; taken from the Hydrogenaudio test pack; encoder: libvorbis 1.3.7.
  - Vorbis with seven channels, the 6.1 order of the Vorbis I specification.
  - Alongside: [manifest](03_channels-6_1.expected.json), [report](03_channels-6_1.report.json), [decode golden](03_channels-6_1.decode.json), [provenance](03_channels-6_1.provenance.json).
- [`03_channels-7_1.ogg`](03_channels-7_1.ogg): Ogg; taken from the Hydrogenaudio test pack; encoder: libvorbis 1.3.7.
  - Vorbis with eight channels, the 7.1 order of the Vorbis I specification.
  - Alongside: [manifest](03_channels-7_1.expected.json), [report](03_channels-7_1.report.json), [decode golden](03_channels-7_1.decode.json), [provenance](03_channels-7_1.provenance.json).
- [`07_channels-4_0_quad.opus`](07_channels-4_0_quad.opus): Ogg Opus; taken from the Hydrogenaudio test pack; encoder: libopus 1.6.1.
  - Opus with four channels in channel mapping family 1 (quadraphonic).
  - Alongside: [manifest](07_channels-4_0_quad.expected.json), [report](07_channels-4_0_quad.report.json), [decode golden](07_channels-4_0_quad.decode.json), [provenance](07_channels-4_0_quad.provenance.json).
- [`07_channels-7_1.opus`](07_channels-7_1.opus): Ogg Opus; taken from the Hydrogenaudio test pack; encoder: libopus 1.6.1.
  - Opus with eight channels in channel mapping family 1 (7.1).
  - Alongside: [manifest](07_channels-7_1.expected.json), [report](07_channels-7_1.report.json), [decode golden](07_channels-7_1.decode.json), [provenance](07_channels-7_1.provenance.json).
- [`07_invalid-identification_header_only.ogg`](07_invalid-identification_header_only.ogg): Ogg; taken from the Hydrogenaudio test pack; encoder: not stated.
  - A Vorbis stream that ends after its identification header.
  - Alongside: [manifest](07_invalid-identification_header_only.expected.json), [report](07_invalid-identification_header_only.report.json), [decode golden](07_invalid-identification_header_only.decode.json), [provenance](07_invalid-identification_header_only.provenance.json).
- [`11_invalid-opushead_only.opus`](11_invalid-opushead_only.opus): Ogg Opus; taken from the Hydrogenaudio test pack; encoder: not stated.
  - An Opus stream that ends after its identification header.
  - Alongside: [manifest](11_invalid-opushead_only.expected.json), [report](11_invalid-opushead_only.report.json), [decode golden](11_invalid-opushead_only.decode.json), [provenance](11_invalid-opushead_only.provenance.json).
