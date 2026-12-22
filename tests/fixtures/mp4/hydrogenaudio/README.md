# Fixtures in `mp4/hydrogenaudio`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

Files of the Hydrogenaudio decoder test packs (MIT, spoon; copyright HydrogenAudio) whose cases no other fixture covers.

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `import_hydrogenaudio_fixtures.py`.

- Fixtures: 4.
- With a manifest: 4, of which without a description: 0.
- Without a manifest: 0.

Parent folder: [`mp4`](../README.md).

Back to the [index of the folders](../../README.md).

## Taken from a test pack (4)

- [`11_container-chapter_text_track.m4a`](11_container-chapter_text_track.m4a): MP4; taken from the Hydrogenaudio test pack; encoder: not stated.
  - A chpl box whose four chapter starts are all 0, beside a QuickTime text track that holds the real times (0 to 0.75 s in steps of 0.25 s), which Encspect does not read.
  - Alongside: [manifest](11_container-chapter_text_track.expected.json), [report](11_container-chapter_text_track.report.json), [decode golden](11_container-chapter_text_track.decode.json), [provenance](11_container-chapter_text_track.provenance.json).
- [`11_container-mp4a_rate_field_0_at_96000.m4a`](11_container-mp4a_rate_field_0_at_96000.m4a): MP4; taken from the Hydrogenaudio test pack; encoder: not stated.
  - 96,000 Hz, which the 16.16 rate field of the mp4a sample entry cannot hold: the field is 0.
  - Alongside: [manifest](11_container-mp4a_rate_field_0_at_96000.expected.json), [report](11_container-mp4a_rate_field_0_at_96000.report.json), [decode golden](11_container-mp4a_rate_field_0_at_96000.decode.json), [provenance](11_container-mp4a_rate_field_0_at_96000.provenance.json).
- [`11_container-no_ftyp.m4a`](11_container-no_ftyp.m4a): MP4; taken from the Hydrogenaudio test pack; encoder: not stated.
  - An MP4 file without a file type box.
  - Alongside: [manifest](11_container-no_ftyp.expected.json), [report](11_container-no_ftyp.report.json), [decode golden](11_container-no_ftyp.decode.json), [provenance](11_container-no_ftyp.provenance.json).
- [`14_damaged-zero_size_frames.m4a`](14_damaged-zero_size_frames.m4a): MP4; taken from the Hydrogenaudio test pack; encoder: not stated.
  - Two samples of the sample table have a size of 0 bytes.
  - Alongside: [manifest](14_damaged-zero_size_frames.expected.json), [report](14_damaged-zero_size_frames.report.json), [decode golden](14_damaged-zero_size_frames.decode.json), [provenance](14_damaged-zero_size_frames.provenance.json).
