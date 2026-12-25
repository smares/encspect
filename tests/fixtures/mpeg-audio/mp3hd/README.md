# Fixtures in `mpeg-audio/mp3hd`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

MPEG audio.

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `import_mp3hd_encodes.py`.

- Fixtures: 19.
- With a manifest: 19, of which without a description: 0.
- Without a manifest: 0.

Parent folder: [`mpeg-audio`](../README.md).

Back to the [index of the folders](../../README.md).

## Written by an encoder (19)

- [`external-mp3hd-chord-mo32-cbr64.mp3`](external-mp3hd-chord-mo32-cbr64.mp3): MPEG audio; encoder: `mp3hdEncoder -br 64000`.
  - mp3hdEncoder 1.5.0 -br 64000 on 0.25 s of a mono chord and noise at 32000 Hz. The ID3v2.4 tag holds the lossless data in an XHD3 frame before the MP3 stream.
  - Alongside: [manifest](external-mp3hd-chord-mo32-cbr64.expected.json), [report](external-mp3hd-chord-mo32-cbr64.report.json), [decode golden](external-mp3hd-chord-mo32-cbr64.decode.json), [provenance](external-mp3hd-chord-mo32-cbr64.provenance.json).
- [`external-mp3hd-chord-st48-vbr2.mp3`](external-mp3hd-chord-st48-vbr2.mp3): MPEG audio; encoder: `mp3hdEncoder -mode 2`.
  - mp3hdEncoder 1.5.0 -mode 2 on 0.25 s of a stereo chord and noise at 48000 Hz. The ID3v2.4 tag holds the lossless data in an XHD3 frame before the MP3 stream.
  - Alongside: [manifest](external-mp3hd-chord-st48-vbr2.expected.json), [report](external-mp3hd-chord-st48-vbr2.report.json), [decode golden](external-mp3hd-chord-st48-vbr2.decode.json), [provenance](external-mp3hd-chord-st48-vbr2.provenance.json).
- [`external-mp3hd-clicks-st44-cbr128.mp3`](external-mp3hd-clicks-st44-cbr128.mp3): MPEG audio; encoder: `mp3hdEncoder -br 128000`.
  - mp3hdEncoder 1.5.0 -br 128000 on 0.25 s of decaying noise clicks in both channels at 44100 Hz. The ID3v2.4 tag holds the lossless data in an XHD3 frame before the MP3 stream.
  - Alongside: [manifest](external-mp3hd-clicks-st44-cbr128.expected.json), [report](external-mp3hd-clicks-st44-cbr128.report.json), [decode golden](external-mp3hd-clicks-st44-cbr128.decode.json), [provenance](external-mp3hd-clicks-st44-cbr128.provenance.json).
- [`external-mp3hd-clicks-st44-cbr320.mp3`](external-mp3hd-clicks-st44-cbr320.mp3): MPEG audio; encoder: `mp3hdEncoder -br 320000`.
  - mp3hdEncoder 1.5.0 -br 320000 on 0.25 s of decaying noise clicks in both channels at 44100 Hz. The ID3v2.4 tag holds the lossless data in an XHD3 frame before the MP3 stream.
  - Alongside: [manifest](external-mp3hd-clicks-st44-cbr320.expected.json), [report](external-mp3hd-clicks-st44-cbr320.report.json), [decode golden](external-mp3hd-clicks-st44-cbr320.decode.json), [provenance](external-mp3hd-clicks-st44-cbr320.provenance.json).
- [`external-mp3hd-comment-mo44-cbr64.mp3`](external-mp3hd-comment-mo44-cbr64.mp3): MPEG audio; encoder: `mp3hdEncoder -br 64000 -com A comment of the encoder`.
  - mp3hdEncoder 1.5.0 -br 64000 -com A comment of the encoder on 0.15 s of a mono chord and noise at 44100 Hz. The ID3v2.4 tag holds the lossless data in an XHD3 frame before the MP3 stream.
  - Alongside: [manifest](external-mp3hd-comment-mo44-cbr64.expected.json), [report](external-mp3hd-comment-mo44-cbr64.report.json), [decode golden](external-mp3hd-comment-mo44-cbr64.decode.json), [provenance](external-mp3hd-comment-mo44-cbr64.provenance.json).
- [`external-mp3hd-high-st32-cbr80.mp3`](external-mp3hd-high-st32-cbr80.mp3): MPEG audio; encoder: `mp3hdEncoder -br 80000`.
  - mp3hdEncoder 1.5.0 -br 80000 on 0.25 s of high tones and noise, different in the two channels at 32000 Hz. The ID3v2.4 tag holds the lossless data in an XHD3 frame before the MP3 stream.
  - Alongside: [manifest](external-mp3hd-high-st32-cbr80.expected.json), [report](external-mp3hd-high-st32-cbr80.report.json), [decode golden](external-mp3hd-high-st32-cbr80.decode.json), [provenance](external-mp3hd-high-st32-cbr80.provenance.json).
- [`external-mp3hd-left-clicks-st44-cbr128.mp3`](external-mp3hd-left-clicks-st44-cbr128.mp3): MPEG audio; encoder: `mp3hdEncoder -br 128000`.
  - mp3hdEncoder 1.5.0 -br 128000 on 0.25 s of noise clicks in the left channel beside a tone at 44100 Hz. The ID3v2.4 tag holds the lossless data in an XHD3 frame before the MP3 stream.
  - Alongside: [manifest](external-mp3hd-left-clicks-st44-cbr128.expected.json), [report](external-mp3hd-left-clicks-st44-cbr128.report.json), [decode golden](external-mp3hd-left-clicks-st44-cbr128.decode.json), [provenance](external-mp3hd-left-clicks-st44-cbr128.provenance.json).
- [`external-mp3hd-mo48-cbr64.mp3`](external-mp3hd-mo48-cbr64.mp3): MPEG audio; encoder: `mp3hdEncoder -br 64000`.
  - mp3hdEncoder 1.5.0 -br 64000 on 1 s of a mono chord and noise at 48000 Hz. The ID3v2.4 tag holds the lossless data in an XHD3 frame before the MP3 stream.
  - Alongside: [manifest](external-mp3hd-mo48-cbr64.expected.json), [report](external-mp3hd-mo48-cbr64.report.json), [decode golden](external-mp3hd-mo48-cbr64.decode.json), [provenance](external-mp3hd-mo48-cbr64.provenance.json).
- [`external-mp3hd-noise-st44-cbr128.mp3`](external-mp3hd-noise-st44-cbr128.mp3): MPEG audio; encoder: `mp3hdEncoder -br 128000`.
  - mp3hdEncoder 1.5.0 -br 128000 on 0.2 s of loud noise (peaks of 22,000) at 44100 Hz. The ID3v2.4 tag holds the lossless data in an XHD3 frame before the MP3 stream.
  - Alongside: [manifest](external-mp3hd-noise-st44-cbr128.expected.json), [report](external-mp3hd-noise-st44-cbr128.report.json), [decode golden](external-mp3hd-noise-st44-cbr128.decode.json), [provenance](external-mp3hd-noise-st44-cbr128.provenance.json).
- [`external-mp3hd-one-sample-st44.mp3`](external-mp3hd-one-sample-st44.mp3): MPEG audio; encoder: `mp3hdEncoder -br 128000`.
  - mp3hdEncoder 1.5.0 -br 128000 on one sample at 44100 Hz. The ID3v2.4 tag holds the lossless data in an XHD3 frame before the MP3 stream.
  - Alongside: [manifest](external-mp3hd-one-sample-st44.expected.json), [report](external-mp3hd-one-sample-st44.report.json), [decode golden](external-mp3hd-one-sample-st44.decode.json), [provenance](external-mp3hd-one-sample-st44.provenance.json).
- [`external-mp3hd-one-silent-st44.mp3`](external-mp3hd-one-silent-st44.mp3): MPEG audio; encoder: `mp3hdEncoder -br 128000`.
  - mp3hdEncoder 1.5.0 -br 128000 on 0.2 s of a chord in the left channel and silence in the right at 44100 Hz. The ID3v2.4 tag holds the lossless data in an XHD3 frame before the MP3 stream.
  - Alongside: [manifest](external-mp3hd-one-silent-st44.expected.json), [report](external-mp3hd-one-silent-st44.report.json), [decode golden](external-mp3hd-one-silent-st44.decode.json), [provenance](external-mp3hd-one-silent-st44.provenance.json).
- [`external-mp3hd-opposite-st44.mp3`](external-mp3hd-opposite-st44.mp3): MPEG audio; encoder: `mp3hdEncoder -br 128000`.
  - mp3hdEncoder 1.5.0 -br 128000 on 0.2 s of two tones, the right channel the left inverted at 44100 Hz. The ID3v2.4 tag holds the lossless data in an XHD3 frame before the MP3 stream.
  - Alongside: [manifest](external-mp3hd-opposite-st44.expected.json), [report](external-mp3hd-opposite-st44.report.json), [decode golden](external-mp3hd-opposite-st44.decode.json), [provenance](external-mp3hd-opposite-st44.provenance.json).
- [`external-mp3hd-samples-1151-st44.mp3`](external-mp3hd-samples-1151-st44.mp3): MPEG audio; encoder: `mp3hdEncoder -br 128000`.
  - mp3hdEncoder 1.5.0 -br 128000 on 1151 samples of loud noise (peaks of 22,000) at 44100 Hz. The ID3v2.4 tag holds the lossless data in an XHD3 frame before the MP3 stream.
  - Alongside: [manifest](external-mp3hd-samples-1151-st44.expected.json), [report](external-mp3hd-samples-1151-st44.report.json), [decode golden](external-mp3hd-samples-1151-st44.decode.json), [provenance](external-mp3hd-samples-1151-st44.provenance.json).
- [`external-mp3hd-samples-1344-st44.mp3`](external-mp3hd-samples-1344-st44.mp3): MPEG audio; encoder: `mp3hdEncoder -br 128000`.
  - mp3hdEncoder 1.5.0 -br 128000 on 1344 samples of a chord and noise at 44100 Hz. The ID3v2.4 tag holds the lossless data in an XHD3 frame before the MP3 stream.
  - Alongside: [manifest](external-mp3hd-samples-1344-st44.expected.json), [report](external-mp3hd-samples-1344-st44.report.json), [decode golden](external-mp3hd-samples-1344-st44.decode.json), [provenance](external-mp3hd-samples-1344-st44.provenance.json).
- [`external-mp3hd-silence-st44.mp3`](external-mp3hd-silence-st44.mp3): MPEG audio; encoder: `mp3hdEncoder -br 128000`.
  - mp3hdEncoder 1.5.0 -br 128000 on 0.2 s of silence at 44100 Hz. The ID3v2.4 tag holds the lossless data in an XHD3 frame before the MP3 stream.
  - Alongside: [manifest](external-mp3hd-silence-st44.expected.json), [report](external-mp3hd-silence-st44.report.json), [decode golden](external-mp3hd-silence-st44.decode.json), [provenance](external-mp3hd-silence-st44.provenance.json).
- [`external-mp3hd-sparse-5s-st44.mp3`](external-mp3hd-sparse-5s-st44.mp3): MPEG audio; encoder: `mp3hdEncoder -br 128000`.
  - mp3hdEncoder 1.5.0 -br 128000 on 5.5 s, silent but for 30 ms of a chord each second at 44100 Hz. The ID3v2.4 tag holds the lossless data in an XHD3 frame before the MP3 stream.
  - Alongside: [manifest](external-mp3hd-sparse-5s-st44.expected.json), [report](external-mp3hd-sparse-5s-st44.report.json), [decode golden](external-mp3hd-sparse-5s-st44.decode.json), [provenance](external-mp3hd-sparse-5s-st44.provenance.json).
- [`external-mp3hd-st44-cbr128.mp3`](external-mp3hd-st44-cbr128.mp3): MPEG audio; encoder: `mp3hdEncoder -br 128000`.
  - mp3hdEncoder 1.5.0 -br 128000 on 1 s of a stereo chord and noise at 44100 Hz. The ID3v2.4 tag holds the lossless data in an XHD3 frame before the MP3 stream.
  - Alongside: [manifest](external-mp3hd-st44-cbr128.expected.json), [report](external-mp3hd-st44-cbr128.report.json), [decode golden](external-mp3hd-st44-cbr128.decode.json), [provenance](external-mp3hd-st44-cbr128.provenance.json).
- [`external-mp3hd-st44-title.mp3`](external-mp3hd-st44-title.mp3): MPEG audio; encoder: `mp3hdEncoder -br 128000 -Title Signal -Artist Encspect`.
  - mp3hdEncoder 1.5.0 -br 128000 -Title Signal -Artist Encspect on the same signal as external-mp3hd-st44-cbr128, with a title and an artist at 44100 Hz. The ID3v2.4 tag holds the lossless data in an XHD3 frame before the MP3 stream.
  - Alongside: [manifest](external-mp3hd-st44-title.expected.json), [report](external-mp3hd-st44-title.report.json), [decode golden](external-mp3hd-st44-title.decode.json), [provenance](external-mp3hd-st44-title.provenance.json).
- [`external-mp3hd-tone-st44-cbr320.mp3`](external-mp3hd-tone-st44-cbr320.mp3): MPEG audio; encoder: `mp3hdEncoder -br 320000`.
  - mp3hdEncoder 1.5.0 -br 320000 on 0.25 s of loud low tones at 44100 Hz. The ID3v2.4 tag holds the lossless data in an XHD3 frame before the MP3 stream.
  - Alongside: [manifest](external-mp3hd-tone-st44-cbr320.expected.json), [report](external-mp3hd-tone-st44-cbr320.report.json), [decode golden](external-mp3hd-tone-st44-cbr320.decode.json), [provenance](external-mp3hd-tone-st44-cbr320.provenance.json).
