# Fixtures in `mpeg-audio/mp3hd`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

MPEG audio.

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `import_mp3hd_encodes.py`.

- Fixtures: 3.
- With a manifest: 3, of which without a description: 0.
- Without a manifest: 0.

Parent folder: [`mpeg-audio`](../README.md).

Back to the [index of the folders](../../README.md).

## Written by an encoder (3)

- [`external-mp3hd-mo48-cbr64.mp3`](external-mp3hd-mo48-cbr64.mp3): MPEG audio; encoder: `mp3hdEncoder -br 64000`.
  - mp3hdEncoder 1.5.0 -br 64000 on 1 s of a mono chord and noise at 48000 Hz. The ID3v2.4 tag holds the lossless data in an XHD3 frame before the MP3 stream.
  - Alongside: [manifest](external-mp3hd-mo48-cbr64.expected.json), [report](external-mp3hd-mo48-cbr64.report.json), [decode golden](external-mp3hd-mo48-cbr64.decode.json), [provenance](external-mp3hd-mo48-cbr64.provenance.json).
- [`external-mp3hd-st44-cbr128.mp3`](external-mp3hd-st44-cbr128.mp3): MPEG audio; encoder: `mp3hdEncoder -br 128000`.
  - mp3hdEncoder 1.5.0 -br 128000 on 1 s of a stereo chord and noise at 44100 Hz. The ID3v2.4 tag holds the lossless data in an XHD3 frame before the MP3 stream.
  - Alongside: [manifest](external-mp3hd-st44-cbr128.expected.json), [report](external-mp3hd-st44-cbr128.report.json), [decode golden](external-mp3hd-st44-cbr128.decode.json), [provenance](external-mp3hd-st44-cbr128.provenance.json).
- [`external-mp3hd-st44-title.mp3`](external-mp3hd-st44-title.mp3): MPEG audio; encoder: `mp3hdEncoder -br 128000 -Title Signal -Artist Encspect`.
  - mp3hdEncoder 1.5.0 -br 128000 -Title Signal -Artist Encspect on the same signal as external-mp3hd-st44-cbr128, with a title and an artist. The ID3v2.4 tag holds the lossless data in an XHD3 frame before the MP3 stream.
  - Alongside: [manifest](external-mp3hd-st44-title.expected.json), [report](external-mp3hd-st44-title.report.json), [decode golden](external-mp3hd-st44-title.decode.json), [provenance](external-mp3hd-st44-title.provenance.json).
