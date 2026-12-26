# Fixtures in `mpeg-audio/mp3hd`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

MPEG audio.

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `import_mp3hd_encodes.py`.

- Fixtures: 34.
- With a manifest: 34, of which without a description: 0.
- Without a manifest: 0.

Parent folder: [`mpeg-audio`](../README.md).

Back to the [index of the folders](../../README.md).

## Hand-built (11)

- [`built-mp3hd-block-types-st48.mp3`](built-mp3hd-block-types-st48.mp3): MPEG audio; hand-built.
  - Crafted: all 25 pairs of block types, intensity positions 0 to 7 and lossless stereo modes 0 to 3. Written by the project's own script, not by an encoder, and checked by the black-box comparison with Fraunhofer's mp3HD decoder 1.5.0, whose samples the manifest names.
  - Alongside: [manifest](built-mp3hd-block-types-st48.expected.json), [report](built-mp3hd-block-types-st48.report.json), [decode golden](built-mp3hd-block-types-st48.decode.json).
- [`built-mp3hd-joint-mixed-limit-st48.mp3`](built-mp3hd-joint-mixed-limit-st48.mp3): MPEG audio; hand-built.
  - Crafted: intensity stereo with short blocks in the left channel and mixed blocks of 31 to 36 lines in the right. Written by the project's own script, not by an encoder, and checked by the black-box comparison with Fraunhofer's mp3HD decoder 1.5.0, whose samples the manifest names.
  - Alongside: [manifest](built-mp3hd-joint-mixed-limit-st48.expected.json), [report](built-mp3hd-joint-mixed-limit-st48.report.json), [decode golden](built-mp3hd-joint-mixed-limit-st48.decode.json).
- [`built-mp3hd-joint-mixed-positions-st44.mp3`](built-mp3hd-joint-mixed-positions-st44.mp3): MPEG audio; hand-built.
  - Crafted: intensity stereo with short blocks in the left channel and mixed blocks in the right, which puts short bands 0 to 2 at position 0. Written by the project's own script, not by an encoder, and checked by the black-box comparison with Fraunhofer's mp3HD decoder 1.5.0, whose samples the manifest names.
  - Alongside: [manifest](built-mp3hd-joint-mixed-positions-st44.expected.json), [report](built-mp3hd-joint-mixed-positions-st44.report.json), [decode golden](built-mp3hd-joint-mixed-positions-st44.decode.json).
- [`built-mp3hd-mixed-blocks-st44.mp3`](built-mp3hd-mixed-blocks-st44.mp3): MPEG audio; hand-built.
  - Crafted: mixed blocks and a 1-bit stereo mode field. MP3 frames of an encode of the project's own with changed fields and new lossless data, made by the project's script, and checked by the black-box comparison with Fraunhofer's mp3HD decoder 1.5.0, whose samples the manifest names.
  - Alongside: [manifest](built-mp3hd-mixed-blocks-st44.expected.json), [report](built-mp3hd-mixed-blocks-st44.report.json), [decode golden](built-mp3hd-mixed-blocks-st44.decode.json).
- [`built-mp3hd-no-mode-field-st32.mp3`](built-mp3hd-no-mode-field-st32.mp3): MPEG audio; hand-built.
  - Crafted: no stereo mode field, at 32 kHz. MP3 frames of an encode of the project's own with changed fields and new lossless data, made by the project's script, and checked by the black-box comparison with Fraunhofer's mp3HD decoder 1.5.0, whose samples the manifest names.
  - Alongside: [manifest](built-mp3hd-no-mode-field-st32.expected.json), [report](built-mp3hd-no-mode-field-st32.report.json), [decode golden](built-mp3hd-no-mode-field-st32.decode.json).
- [`built-mp3hd-no-stuffing-mo32.mp3`](built-mp3hd-no-stuffing-mo32.mp3): MPEG audio; hand-built.
  - Crafted: mono without bit stuffing. MP3 frames of an encode of the project's own with changed fields and new lossless data, made by the project's script, and checked by the black-box comparison with Fraunhofer's mp3HD decoder 1.5.0, whose samples the manifest names.
  - Alongside: [manifest](built-mp3hd-no-stuffing-mo32.expected.json), [report](built-mp3hd-no-stuffing-mo32.report.json), [decode golden](built-mp3hd-no-stuffing-mo32.decode.json).
- [`built-mp3hd-no-stuffing-st48.mp3`](built-mp3hd-no-stuffing-st48.mp3): MPEG audio; hand-built.
  - Crafted: stereo without bit stuffing, at 48 kHz. MP3 frames of an encode of the project's own with changed fields and new lossless data, made by the project's script, and checked by the black-box comparison with Fraunhofer's mp3HD decoder 1.5.0, whose samples the manifest names.
  - Alongside: [manifest](built-mp3hd-no-stuffing-st48.expected.json), [report](built-mp3hd-no-stuffing-st48.report.json), [decode golden](built-mp3hd-no-stuffing-st48.decode.json).
- [`built-mp3hd-right-mixed-bands-st44.mp3`](built-mp3hd-right-mixed-bands-st44.mp3): MPEG audio; hand-built.
  - Crafted: mixed blocks of 31 to 36 lines in the right channel beside short blocks that end below line 25 in the left, so that the band count of the mixed block decides. Written by the project's own script, not by an encoder, and checked by the black-box comparison with Fraunhofer's mp3HD decoder 1.5.0, whose samples the manifest names.
  - Alongside: [manifest](built-mp3hd-right-mixed-bands-st44.expected.json), [report](built-mp3hd-right-mixed-bands-st44.report.json), [decode golden](built-mp3hd-right-mixed-bands-st44.decode.json).
- [`built-mp3hd-shift-flag-st44.mp3`](built-mp3hd-shift-flag-st44.mp3): MPEG audio; hand-built.
  - Crafted: all block types and stereo modes, the transform's block scale at -6 with the noise flag off and on. Written by the project's own script, not by an encoder, and checked by the black-box comparison with Fraunhofer's mp3HD decoder 1.5.0, whose samples the manifest names.
  - Alongside: [manifest](built-mp3hd-shift-flag-st44.expected.json), [report](built-mp3hd-shift-flag-st44.report.json), [decode golden](built-mp3hd-shift-flag-st44.decode.json).
- [`built-mp3hd-shift-quiet-mo44.mp3`](built-mp3hd-shift-quiet-mo44.mp3): MPEG audio; hand-built.
  - Crafted: residuals so small over silent MP3 lines that the transform's block scale is -6. Written by the project's own script, not by an encoder, and checked by the black-box comparison with Fraunhofer's mp3HD decoder 1.5.0, whose samples the manifest names.
  - Alongside: [manifest](built-mp3hd-shift-quiet-mo44.expected.json), [report](built-mp3hd-shift-quiet-mo44.report.json), [decode golden](built-mp3hd-shift-quiet-mo44.decode.json).
- [`built-mp3hd-short-lengths-mo44.mp3`](built-mp3hd-short-lengths-mo44.mp3): MPEG audio; hand-built.
  - Crafted: short blocks, pure and mixed, with at most 8 lines, which end the mapping's collections at 9 or 10 lines. Written by the project's own script, not by an encoder, and checked by the black-box comparison with Fraunhofer's mp3HD decoder 1.5.0, whose samples the manifest names.
  - Alongside: [manifest](built-mp3hd-short-lengths-mo44.expected.json), [report](built-mp3hd-short-lengths-mo44.report.json), [decode golden](built-mp3hd-short-lengths-mo44.decode.json).

## Written by an encoder (23)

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
- [`external-mp3hd-noise-st32-cbr320.mp3`](external-mp3hd-noise-st32-cbr320.mp3): MPEG audio; encoder: `mp3hdEncoder -br 320000`.
  - mp3hdEncoder 1.5.0 -br 320000 on 0.2 s of loud noise (peaks of 22,000), whose MP3 lines reach the top of the band at 32000 Hz. The ID3v2.4 tag holds the lossless data in an XHD3 frame before the MP3 stream.
  - Alongside: [manifest](external-mp3hd-noise-st32-cbr320.expected.json), [report](external-mp3hd-noise-st32-cbr320.report.json), [decode golden](external-mp3hd-noise-st32-cbr320.decode.json), [provenance](external-mp3hd-noise-st32-cbr320.provenance.json).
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
- [`external-mp3hd-short-clicks-st44-cbr128.mp3`](external-mp3hd-short-clicks-st44-cbr128.mp3): MPEG audio; encoder: `mp3hdEncoder -br 128000`.
  - mp3hdEncoder 1.5.0 -br 128000 on 0.2 s of short quiet clicks in silence at 44100 Hz. The ID3v2.4 tag holds the lossless data in an XHD3 frame before the MP3 stream.
  - Alongside: [manifest](external-mp3hd-short-clicks-st44-cbr128.expected.json), [report](external-mp3hd-short-clicks-st44-cbr128.report.json), [decode golden](external-mp3hd-short-clicks-st44-cbr128.decode.json), [provenance](external-mp3hd-short-clicks-st44-cbr128.provenance.json).
- [`external-mp3hd-silence-st44.mp3`](external-mp3hd-silence-st44.mp3): MPEG audio; encoder: `mp3hdEncoder -br 128000`.
  - mp3hdEncoder 1.5.0 -br 128000 on 0.2 s of silence at 44100 Hz. The ID3v2.4 tag holds the lossless data in an XHD3 frame before the MP3 stream.
  - Alongside: [manifest](external-mp3hd-silence-st44.expected.json), [report](external-mp3hd-silence-st44.report.json), [decode golden](external-mp3hd-silence-st44.decode.json), [provenance](external-mp3hd-silence-st44.provenance.json).
- [`external-mp3hd-sparse-250-mo32-cbr64.mp3`](external-mp3hd-sparse-250-mo32-cbr64.mp3): MPEG audio; encoder: `mp3hdEncoder -br 64000`.
  - mp3hdEncoder 1.5.0 -br 64000 on 0.25 s of silence with a few samples of -1 (about one in 250) at 32000 Hz. The ID3v2.4 tag holds the lossless data in an XHD3 frame before the MP3 stream.
  - Alongside: [manifest](external-mp3hd-sparse-250-mo32-cbr64.expected.json), [report](external-mp3hd-sparse-250-mo32-cbr64.report.json), [decode golden](external-mp3hd-sparse-250-mo32-cbr64.decode.json), [provenance](external-mp3hd-sparse-250-mo32-cbr64.provenance.json).
- [`external-mp3hd-sparse-5s-st44.mp3`](external-mp3hd-sparse-5s-st44.mp3): MPEG audio; encoder: `mp3hdEncoder -br 128000`.
  - mp3hdEncoder 1.5.0 -br 128000 on 5.5 s, silent but for 30 ms of a chord each second at 44100 Hz. The ID3v2.4 tag holds the lossless data in an XHD3 frame before the MP3 stream.
  - Alongside: [manifest](external-mp3hd-sparse-5s-st44.expected.json), [report](external-mp3hd-sparse-5s-st44.report.json), [decode golden](external-mp3hd-sparse-5s-st44.decode.json), [provenance](external-mp3hd-sparse-5s-st44.provenance.json).
- [`external-mp3hd-sparse-60-mo32-cbr64.mp3`](external-mp3hd-sparse-60-mo32-cbr64.mp3): MPEG audio; encoder: `mp3hdEncoder -br 64000`.
  - mp3hdEncoder 1.5.0 -br 64000 on 0.25 s of silence with a few samples of -1 (about one in 60) at 32000 Hz. The ID3v2.4 tag holds the lossless data in an XHD3 frame before the MP3 stream.
  - Alongside: [manifest](external-mp3hd-sparse-60-mo32-cbr64.expected.json), [report](external-mp3hd-sparse-60-mo32-cbr64.report.json), [decode golden](external-mp3hd-sparse-60-mo32-cbr64.decode.json), [provenance](external-mp3hd-sparse-60-mo32-cbr64.provenance.json).
- [`external-mp3hd-st44-cbr128.mp3`](external-mp3hd-st44-cbr128.mp3): MPEG audio; encoder: `mp3hdEncoder -br 128000`.
  - mp3hdEncoder 1.5.0 -br 128000 on 1 s of a stereo chord and noise at 44100 Hz. The ID3v2.4 tag holds the lossless data in an XHD3 frame before the MP3 stream.
  - Alongside: [manifest](external-mp3hd-st44-cbr128.expected.json), [report](external-mp3hd-st44-cbr128.report.json), [decode golden](external-mp3hd-st44-cbr128.decode.json), [provenance](external-mp3hd-st44-cbr128.provenance.json).
- [`external-mp3hd-st44-title.mp3`](external-mp3hd-st44-title.mp3): MPEG audio; encoder: `mp3hdEncoder -br 128000 -Title Signal -Artist Encspect`.
  - mp3hdEncoder 1.5.0 -br 128000 -Title Signal -Artist Encspect on the same signal as external-mp3hd-st44-cbr128, with a title and an artist at 44100 Hz. The ID3v2.4 tag holds the lossless data in an XHD3 frame before the MP3 stream.
  - Alongside: [manifest](external-mp3hd-st44-title.expected.json), [report](external-mp3hd-st44-title.report.json), [decode golden](external-mp3hd-st44-title.decode.json), [provenance](external-mp3hd-st44-title.provenance.json).
- [`external-mp3hd-tone-st44-cbr320.mp3`](external-mp3hd-tone-st44-cbr320.mp3): MPEG audio; encoder: `mp3hdEncoder -br 320000`.
  - mp3hdEncoder 1.5.0 -br 320000 on 0.25 s of loud low tones at 44100 Hz. The ID3v2.4 tag holds the lossless data in an XHD3 frame before the MP3 stream.
  - Alongside: [manifest](external-mp3hd-tone-st44-cbr320.expected.json), [report](external-mp3hd-tone-st44-cbr320.report.json), [decode golden](external-mp3hd-tone-st44-cbr320.decode.json), [provenance](external-mp3hd-tone-st44-cbr320.provenance.json).
