# Fixtures in `mpeg-audio/extension`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

MPEG audio.

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `make_extension_fixtures.py`.

- Fixtures: 20.
- With a manifest: 20, of which without a description: 0.
- Without a manifest: 0.

Parent folder: [`mpeg-audio`](../README.md).

Back to the [index of the folders](../../README.md).

## Hand-built (7)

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
- [`built-multilingual.mp2`](built-multilingual.mp2): MPEG audio Layer II; hand-built.
  - MPEG-1 Layer II at 48000 Hz and 384 kbps, 3/2 with two multilingual channels in the base frames: the third frame has a scalefactor index of 63 and the multilingual data of the fifth run past the frame.
  - Alongside: [manifest](built-multilingual.expected.json), [report](built-multilingual.report.json), [decode golden](built-multilingual.decode.json).
- [`built-multilingual-layer3.mp2`](built-multilingual-layer3.mp2): MPEG audio Layer II; hand-built.
  - MPEG-1 Layer II at 48000 Hz and 384 kbps, 3/2, whose header states two multilingual channels in Layer III, which are not read.
  - Alongside: [manifest](built-multilingual-layer3.expected.json), [report](built-multilingual-layer3.report.json), [decode golden](built-multilingual-layer3.decode.json).
- [`built-tagged-ext.ext`](built-tagged-ext.ext): EXT; hand-built.
  - built-frame-sizes-ext.ext with an ID3v1 tag at its end, alone.
  - Alongside: [manifest](built-tagged-ext.expected.json), [report](built-tagged-ext.report.json).

## Written by an encoder (13)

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
- [`philips-ml-1.mp2`](philips-ml-1.mp2): MPEG audio Layer II; encoder: philips_mc_tool.py.
  - MPEG-1 Layer II, 2/0 with one multilingual channel, all in the base frames, encoded by Philips' multichannel encoder 2.5 (pub_enc -C 200 -b 384 -B 384 -g) from sines with noise.
  - Alongside: [manifest](philips-ml-1.expected.json), [report](philips-ml-1.report.json), [decode golden](philips-ml-1.decode.json).
- [`philips-ml-2-16.mp2`](philips-ml-2-16.mp2): MPEG audio Layer II; encoder: philips_mc_tool.py.
  - MPEG-1 Layer II, 2/0 at 32000 Hz with two multilingual channels at 16000 Hz, encoded by Philips' multichannel encoder 2.5 (pub_enc -C 200 -b 320 -B 320 -g) from sines with noise.
  - Alongside: [manifest](philips-ml-2-16.expected.json), [report](philips-ml-2-16.report.json), [decode golden](philips-ml-2-16.decode.json).
- [`philips-ml-2-441.mp2`](philips-ml-2-441.mp2): MPEG audio Layer II; encoder: philips_mc_tool.py.
  - MPEG-1 Layer II, 2/0 with two multilingual channels at 44100 Hz, encoded by Philips' multichannel encoder 2.5 (pub_enc -C 200 -b 384 -B 384 -g) from sines with noise.
  - Alongside: [manifest](philips-ml-2-441.expected.json), [report](philips-ml-2-441.report.json), [decode golden](philips-ml-2-441.decode.json).
- [`philips-ml-2-half.mp2`](philips-ml-2-half.mp2): MPEG audio Layer II; encoder: philips_mc_tool.py.
  - MPEG-1 Layer II, 3/2 with LFE and two multilingual channels at half the sample rate, with an extension bitstream, encoded by Philips' multichannel encoder 2.5 (pub_enc -C 320 -L -b 448 -B 384 -g) from sines with noise.
  - Alongside: [manifest](philips-ml-2-half.expected.json), [report](philips-ml-2-half.report.json), [decode golden](philips-ml-2-half.decode.json).
- [`philips-ml-2-half-ext.ext`](philips-ml-2-half-ext.ext): EXT; encoder: philips_mc_tool.py.
  - The extension bitstream of philips-ml-2-half.mp2, as Philips' multichannel encoder 2.5 wrote it.
  - Alongside: [manifest](philips-ml-2-half-ext.expected.json).
- [`philips-ml-7.mp2`](philips-ml-7.mp2): MPEG audio Layer II; encoder: philips_mc_tool.py.
  - MPEG-1 Layer II, 3/2 with LFE and seven multilingual channels, which continue in the extension bitstream, encoded by Philips' multichannel encoder 2.5 (pub_enc -C 320 -L -b 640 -B 384 -g) from sines with noise.
  - Alongside: [manifest](philips-ml-7.expected.json), [report](philips-ml-7.report.json), [decode golden](philips-ml-7.decode.json).
- [`philips-ml-7-ext.ext`](philips-ml-7-ext.ext): EXT; encoder: philips_mc_tool.py.
  - The extension bitstream of philips-ml-7.mp2, as Philips' multichannel encoder 2.5 wrote it.
  - Alongside: [manifest](philips-ml-7-ext.expected.json), [report](philips-ml-7-ext.report.json).
