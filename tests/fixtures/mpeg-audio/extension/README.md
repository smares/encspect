# Fixtures in `mpeg-audio/extension`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

MPEG audio.

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `make_extension_fixtures.py`.

- Fixtures: 11.
- With a manifest: 11, of which without a description: 0.
- Without a manifest: 0.

Parent folder: [`mpeg-audio`](../README.md).

Back to the [index of the folders](../../README.md).

## Hand-built (5)

- [`built-frame-sizes.mp2`](built-frame-sizes.mp2): MPEG audio Layer II; hand-built.
  - MPEG-1 Layer II at 48000 Hz and 384 kbps, 3/2, whose frames announce an extension bitstream and 12 bytes of MPEG-1 ancillary data; its multichannel data fit the base frames. Beside built-frame-sizes-ext.ext.
  - Alongside: [manifest](built-frame-sizes.expected.json), [report](built-frame-sizes.report.json), [decode golden](built-frame-sizes.decode.json).
- [`built-frame-sizes-ext.ext`](built-frame-sizes-ext.ext): EXT; hand-built.
  - An extension bitstream of six frames of 5, 12, 19, 5, 64 and 5 bytes: headers alone, frames that end before the 128 bits the CRC covers, and one with the reserved ID bit set.
  - Alongside: [manifest](built-frame-sizes-ext.expected.json), [report](built-frame-sizes-ext.report.json).
- [`built-front-cut.mp2`](built-front-cut.mp2): MPEG audio Layer II; hand-built.
  - built-frame-sizes.mp2 without the first 576 bytes: what is left of its first frame is no frame, so how many frames were lost before the first one is not known, and the extension bitstream built-front-cut-ext.ext is not used.
  - Alongside: [manifest](built-front-cut.expected.json), [report](built-front-cut.report.json), [decode golden](built-front-cut.decode.json).
- [`built-front-cut-ext.ext`](built-front-cut-ext.ext): EXT; hand-built.
  - The extension bitstream of built-front-cut.mp2: that of built-frame-sizes.mp2 whole.
  - Alongside: [manifest](built-front-cut-ext.expected.json).
- [`built-tagged-ext.ext`](built-tagged-ext.ext): EXT; hand-built.
  - built-frame-sizes-ext.ext with an ID3v1 tag at its end, alone.
  - Alongside: [manifest](built-tagged-ext.expected.json), [report](built-tagged-ext.report.json).

## Written by an encoder (6)

- [`philips-384-192.mp2`](philips-384-192.mp2): MPEG audio Layer II; encoder: philips_mc_tool.py.
  - MPEG-1 Layer II, 3/2 with LFE, 384 kbps over 192, encoded by Philips' multichannel encoder 2.5 (pub_enc -C 320 -L -b 384 -B 192) from six sines with noise: the multichannel side information of every frame continues in the extension bitstream philips-384-192-ext.ext.
  - Alongside: [manifest](philips-384-192.expected.json), [report](philips-384-192.report.json), [decode golden](philips-384-192.decode.json).
- [`philips-384-192-ext.ext`](philips-384-192-ext.ext): EXT; encoder: philips_mc_tool.py.
  - The extension bitstream of philips-384-192.mp2, as Philips' multichannel encoder 2.5 wrote it.
  - Alongside: [manifest](philips-384-192-ext.expected.json), [report](philips-384-192-ext.report.json).
- [`philips-392-384.mp2`](philips-392-384.mp2): MPEG audio Layer II; encoder: philips_mc_tool.py.
  - MPEG-1 Layer II, 3/2 with LFE, 392 kbps over 384, encoded by Philips' multichannel encoder 2.5 (pub_enc -C 320 -L -b 392 -B 384) from six sines with noise: the few multichannel bytes of each frame that do not fit continue in the extension bitstream philips-392-384-ext.ext.
  - Alongside: [manifest](philips-392-384.expected.json), [report](philips-392-384.report.json), [decode golden](philips-392-384.decode.json).
- [`philips-392-384-ext.ext`](philips-392-384-ext.ext): EXT; encoder: philips_mc_tool.py.
  - The extension bitstream of philips-392-384.mp2, as Philips' multichannel encoder 2.5 wrote it.
  - Alongside: [manifest](philips-392-384-ext.expected.json), [report](philips-392-384-ext.report.json).
- [`philips-448-384.mp2`](philips-448-384.mp2): MPEG audio Layer II; encoder: philips_mc_tool.py.
  - MPEG-1 Layer II, 3/2 with LFE, 448 kbps over 384, encoded by Philips' multichannel encoder 2.5 (pub_enc -C 320 -L -b 448 -B 384) from six sines with noise: part of the multichannel data of each frame continues in the extension bitstream philips-448-384-ext.ext.
  - Alongside: [manifest](philips-448-384.expected.json), [report](philips-448-384.report.json), [decode golden](philips-448-384.decode.json).
- [`philips-448-384-ext.ext`](philips-448-384-ext.ext): EXT; encoder: philips_mc_tool.py.
  - The extension bitstream of philips-448-384.mp2, as Philips' multichannel encoder 2.5 wrote it.
  - Alongside: [manifest](philips-448-384-ext.expected.json), [report](philips-448-384-ext.report.json).
