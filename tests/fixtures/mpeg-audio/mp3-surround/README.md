# Fixtures in `mpeg-audio/mp3-surround`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

MPEG audio.

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `make_mp3_surround_fixtures.py`.

- Fixtures: 4.
- With a manifest: 4, of which without a description: 0.
- Without a manifest: 0.

Parent folder: [`mpeg-audio`](../README.md).

Back to the [index of the folders](../../README.md).

## Derived from other files (4)

- [`element-crc-changed.mp3`](element-crc-changed.mp3): MPEG audio; derived from `mpeg-audio/external-fhg-surround-cbr.mp3` by `make_mp3_surround_fixtures.py`.
  - One byte of the fifth MP3 Surround element's data changed, so its CRC-12 fails; the stereo downmix is intact.
  - Alongside: [manifest](element-crc-changed.expected.json), [report](element-crc-changed.report.json), [decode golden](element-crc-changed.decode.json).
- [`element-cut.mp3`](element-cut.mp3): MPEG audio; derived from `mpeg-audio/external-fhg-surround-cbr.mp3` by `make_mp3_surround_fixtures.py`.
  - The file cut ten bytes into its last MP3 Surround element, which cuts the last frame.
  - Alongside: [manifest](element-cut.expected.json), [report](element-cut.report.json), [decode golden](element-cut.decode.json).
- [`element-length-past-frame.mp3`](element-length-past-frame.mp3): MPEG audio; derived from `mpeg-audio/external-fhg-surround-cbr.mp3` by `make_mp3_surround_fixtures.py`.
  - The fifth MP3 Surround element's length set to 255 bytes, more than the frame's ancillary data holds.
  - Alongside: [manifest](element-length-past-frame.expected.json), [report](element-length-past-frame.report.json), [decode golden](element-length-past-frame.decode.json).
- [`element-sync-changed.mp3`](element-sync-changed.mp3): MPEG audio; derived from `mpeg-audio/external-fhg-surround-cbr.mp3` by `make_mp3_surround_fixtures.py`.
  - The fifth MP3 Surround element's sync pattern changed, so the segment has no element: an ancillary segment like any other.
  - Alongside: [manifest](element-sync-changed.expected.json), [report](element-sync-changed.report.json), [decode golden](element-sync-changed.decode.json).
