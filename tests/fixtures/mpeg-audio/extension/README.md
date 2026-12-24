# Fixtures in `mpeg-audio/extension`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

MPEG audio.

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `make_extension_fixtures.py`.

- Fixtures: 6.
- With a manifest: 6, of which without a description: 0.
- Without a manifest: 0.

Parent folder: [`mpeg-audio`](../README.md).

Back to the [index of the folders](../../README.md).

## Origin not recorded (6)

- [`crafted-frame-sizes.mp2`](crafted-frame-sizes.mp2): MPEG audio Layer II; origin not recorded.
  - MPEG-1 Layer II at 48000 Hz and 384 kbps, 3/2, whose frames announce an extension bitstream and 12 bytes of MPEG-1 ancillary data; its multichannel data fit the base frames. Beside crafted-frame-sizes-ext.ext.
  - Alongside: [manifest](crafted-frame-sizes.expected.json), [report](crafted-frame-sizes.report.json), [decode golden](crafted-frame-sizes.decode.json).
- [`crafted-frame-sizes-ext.ext`](crafted-frame-sizes-ext.ext): EXT; origin not recorded.
  - An extension bitstream of six frames of 5, 12, 19, 5, 64 and 5 bytes: headers alone, frames whose data end before the 128 bits the CRC covers, and one with the reserved ID bit set.
  - Alongside: [manifest](crafted-frame-sizes-ext.expected.json), [report](crafted-frame-sizes-ext.report.json).
- [`philips-384-192.mp2`](philips-384-192.mp2): MPEG audio Layer II; origin not recorded.
  - MPEG-1 Layer II, 3/2 with LFE, 384 kbps over 192, encoded by Philips' multichannel encoder 2.5 (pub_enc -C 320 -L -b 384 -B 192) from six sines with noise: the multichannel side information of every frame continues in the extension bitstream philips-384-192-ext.ext.
  - Alongside: [manifest](philips-384-192.expected.json), [report](philips-384-192.report.json), [decode golden](philips-384-192.decode.json).
- [`philips-384-192-ext.ext`](philips-384-192-ext.ext): EXT; origin not recorded.
  - The extension bitstream of philips-384-192.mp2, as Philips' multichannel encoder 2.5 wrote it.
  - Alongside: [manifest](philips-384-192-ext.expected.json).
- [`philips-448-384.mp2`](philips-448-384.mp2): MPEG audio Layer II; origin not recorded.
  - MPEG-1 Layer II, 3/2 with LFE, 448 kbps over 384, encoded by Philips' multichannel encoder 2.5 (pub_enc -C 320 -L -b 448 -B 384) from six sines with noise: part of the multichannel data of each frame continues in the extension bitstream philips-448-384-ext.ext.
  - Alongside: [manifest](philips-448-384.expected.json), [report](philips-448-384.report.json), [decode golden](philips-448-384.decode.json).
- [`philips-448-384-ext.ext`](philips-448-384-ext.ext): EXT; origin not recorded.
  - The extension bitstream of philips-448-384.mp2, as Philips' multichannel encoder 2.5 wrote it.
  - Alongside: [manifest](philips-448-384-ext.expected.json).
