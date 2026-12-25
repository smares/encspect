# Fixtures in `mpeg-audio/mp3-combinations`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

A topic folder of `mpeg-audio`; its scripts are those of that format.

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `make_mp3_combination_fixtures.py`.

- Fixtures: 8.
- With a manifest: 8, of which without a description: 0.
- Without a manifest: 0.

Parent folder: [`mpeg-audio`](../README.md).

Back to the [index of the folders](../../README.md).

## Derived from other files (8)

- [`mp3pro-100-then-mp3v.mp3`](mp3pro-100-then-mp3v.mp3): MPEG audio; derived by `make_mp3_combination_fixtures.py`.
  - 100 mp3PRO frames, then 30 MP3+V frames: the join is at the last frame the MP3+V scan reads before it knows the stream.
  - Alongside: [manifest](mp3pro-100-then-mp3v.expected.json), [report](mp3pro-100-then-mp3v.report.json), [decode golden](mp3pro-100-then-mp3v.decode.json).
- [`mp3pro-short-then-mp3v.mp3`](mp3pro-short-then-mp3v.mp3): MPEG audio; derived by `make_mp3_combination_fixtures.py`.
  - 20 mp3PRO frames, then 40 MP3+V frames: the stream is named MP3+V, which has more readable frames, and the mp3PRO frames are counted.
  - Alongside: [manifest](mp3pro-short-then-mp3v.expected.json), [report](mp3pro-short-then-mp3v.report.json), [decode golden](mp3pro-short-then-mp3v.decode.json).
- [`mp3pro-then-mp3v.mp3`](mp3pro-then-mp3v.mp3): MPEG audio; derived by `make_mp3_combination_fixtures.py`.
  - 110 mp3PRO frames, then 40 MP3+V frames: the stream is named mp3PRO and the MP3+V frames are counted.
  - Alongside: [manifest](mp3pro-then-mp3v.expected.json), [report](mp3pro-then-mp3v.report.json), [decode golden](mp3pro-then-mp3v.decode.json).
- [`mp3v-in-mpeg25.mp3`](mp3v-in-mpeg25.mp3): MPEG audio; derived from `hand-built` by `make_mp3_combination_fixtures.py`.
  - 40 silent MPEG-2.5 Layer III frames with MP3+V blocks.
  - Alongside: [manifest](mp3v-in-mpeg25.expected.json), [report](mp3v-in-mpeg25.report.json), [decode golden](mp3v-in-mpeg25.decode.json).
- [`mp3v-mono-core-then-mp3pro.mp3`](mp3v-mono-core-then-mp3pro.mp3): MPEG audio; derived by `make_mp3_combination_fixtures.py`.
  - 60 MP3+V frames whose blocks declare two channels over a mono core, then 30 mp3PRO frames: the stream is named MP3+V, decoded as the core alone.
  - Alongside: [manifest](mp3v-mono-core-then-mp3pro.expected.json), [report](mp3v-mono-core-then-mp3pro.report.json), [decode golden](mp3v-mono-core-then-mp3pro.decode.json).
- [`mp3v-then-mp3pro.mp3`](mp3v-then-mp3pro.mp3): MPEG audio; derived by `make_mp3_combination_fixtures.py`.
  - 40 MP3+V frames, then 110 mp3PRO frames: the stream is named mp3PRO, which has more readable frames.
  - Alongside: [manifest](mp3v-then-mp3pro.expected.json), [report](mp3v-then-mp3pro.report.json), [decode golden](mp3v-then-mp3pro.decode.json).
- [`surround-in-mpeg2.mp3`](surround-in-mpeg2.mp3): MPEG audio; derived from `hand-built` by `make_mp3_combination_fixtures.py`.
  - 20 silent MPEG-2 Layer III frames, each with an MP3 Surround element.
  - Alongside: [manifest](surround-in-mpeg2.expected.json), [report](surround-in-mpeg2.report.json), [decode golden](surround-in-mpeg2.decode.json).
- [`surround-then-mp3v.mp3`](surround-then-mp3v.mp3): MPEG audio; derived by `make_mp3_combination_fixtures.py`.
  - 20 MP3 Surround frames, then 30 full-rate MP3+V frames: the elements' CRC-12 names the stream and the MP3+V frames are counted.
  - Alongside: [manifest](surround-then-mp3v.expected.json), [report](surround-then-mp3v.report.json), [decode golden](surround-then-mp3v.decode.json).
