# Fixtures in `mpeg-audio/layer1`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

MPEG audio.

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `make_extension_fixtures.py`, `make_mpeg_fixtures.py`, `make_layer2_fixtures.py`, `make_layer3_fixtures.py`, `make_layer3_derived_fixtures.py`, `make_mp3pro_fixtures.py`, `mp3pro_elements.py`, `import_mp3pro_encodes.py`, `make_mp3_surround_fixtures.py`, `import_mp3hd_encodes.py`, `make_plusv_fixtures.py`, `plusv_blocks.py`, `make_vbr_fixtures.py`, `make_stats_fixtures.py`, `make_emphasis_fixtures.py`, `make_external_mpeg_fixtures.py`, `make_dcc_studio_fixtures.py`.

- Fixtures: 18.
- With a manifest: 18, of which without a description: 0.
- Without a manifest: 0.

Parent folder: [`mpeg-audio`](../README.md).

Back to the [index of the folders](../../README.md).

## Written by an encoder (8)

- [`external-cro2-dual.mp1`](external-cro2-dual.mp1): MPEG audio Layer I; encoder: `cro2 -m d`.
  - cro2 -m d on 0.5 s of a 440/660 Hz tone, 48000 Hz, 2 channels.
  - Alongside: [manifest](external-cro2-dual.expected.json), [report](external-cro2-dual.report.json), [decode golden](external-cro2-dual.decode.json).
- [`external-cro2-joint.mp1`](external-cro2-joint.mp1): MPEG audio Layer I; encoder: `cro2 -m j`.
  - cro2 -m j on 1 s of tones with noise bursts (wma_signals.py), 44100 Hz, 2 channels.
  - Alongside: [manifest](external-cro2-joint.expected.json), [report](external-cro2-joint.report.json), [decode golden](external-cro2-joint.decode.json).
- [`external-cro2-mixed.mp1`](external-cro2-mixed.mp1): MPEG audio Layer I; encoder: `cro2 -m x`.
  - cro2 -m x on 1 s of tones with noise bursts (wma_signals.py), 44100 Hz, 2 channels.
  - Alongside: [manifest](external-cro2-mixed.expected.json), [report](external-cro2-mixed.report.json), [decode golden](external-cro2-mixed.decode.json).
- [`external-cro2-mono.mp1`](external-cro2-mono.mp1): MPEG audio Layer I; encoder: `cro2 -m m -b 192`.
  - cro2 -m m -b 192 on 0.5 s of a 440/660 Hz tone, 32000 Hz, 1 channels.
  - Alongside: [manifest](external-cro2-mono.expected.json), [report](external-cro2-mono.report.json), [decode golden](external-cro2-mono.decode.json).
- [`external-cro2-stereo.mp1`](external-cro2-stereo.mp1): MPEG audio Layer I; encoder: `cro2 -m s`.
  - cro2 -m s on 1 s of tones with noise bursts (wma_signals.py), 44100 Hz, 2 channels.
  - Alongside: [manifest](external-cro2-stereo.expected.json), [report](external-cro2-stereo.report.json), [decode golden](external-cro2-stereo.decode.json).
- [`external-uzura1-layer1-crc.mp1`](external-uzura1-layer1-crc.mp1): MPEG audio Layer I; encoder: `uzura1 -b 14 -crc -c -o`.
  - uzura1 -b 14 -crc -c -o on 0.5 s of a quiet 440/660 Hz tone with a click every 50 ms, 44100 Hz, 2 channels.
  - Alongside: [manifest](external-uzura1-layer1-crc.expected.json), [report](external-uzura1-layer1-crc.report.json), [decode golden](external-uzura1-layer1-crc.decode.json).
- [`external-uzura1-layer1-stereo.mp1`](external-uzura1-layer1-stereo.mp1): MPEG audio Layer I; encoder: `uzura1 -b 8`.
  - uzura1 -b 8 on 1 s of tones and noise with clicks, 44100 Hz, 2 channels.
  - Alongside: [manifest](external-uzura1-layer1-stereo.expected.json), [report](external-uzura1-layer1-stereo.report.json), [decode golden](external-uzura1-layer1-stereo.decode.json).
- [`external-xing-layer1.mp1`](external-xing-layer1.mp1): MPEG audio Layer I; encoder: `tompg -L1 -B192 -M0`.
  - tompg -L1 -B192 -M0 on 2 s of tones, noise with clicks and a chord, 44100 Hz, 2 channels.
  - Alongside: [manifest](external-xing-layer1.expected.json), [report](external-xing-layer1.report.json), [decode golden](external-xing-layer1.decode.json).

## Origin not recorded (10)

- [`mpeg1-layer1-allocation-overflow.mp1`](mpeg1-layer1-allocation-overflow.mp1): MPEG audio Layer I; origin not recorded.
  - MPEG-1 Layer I stereo at 48000 Hz and 32 kbps: 32-byte frames that cannot even hold the 256-bit bit allocation after the header, a combination that cannot be a valid frame. mpg123 and libmad reject every frame; the analyzer keeps them as frames and reports the overflow.
  - Alongside: [manifest](mpeg1-layer1-allocation-overflow.expected.json), [report](mpeg1-layer1-allocation-overflow.report.json), [decode golden](mpeg1-layer1-allocation-overflow.decode.json).
- [`mpeg1-layer1-audio-data.mp1`](mpeg1-layer1-audio-data.mp1): MPEG audio Layer I; origin not recorded.
  - MPEG-1 Layer I joint stereo at 48000 Hz and 256 kbps (bound 8) with CRC, allocations below and above the bound, scalefactors, zero-coded samples and ancillary text; the third frame uses scalefactor index 63, which Table B.1 does not define.
  - Alongside: [manifest](mpeg1-layer1-audio-data.expected.json), [report](mpeg1-layer1-audio-data.report.json), [decode golden](mpeg1-layer1-audio-data.decode.json).
- [`mpeg1-layer1-crc.mp1`](mpeg1-layer1-crc.mp1): MPEG audio Layer I; origin not recorded.
  - MPEG-1 Layer I joint stereo frames (bound 8) with CRC over the header and the bit allocation.
  - Alongside: [manifest](mpeg1-layer1-crc.expected.json), [report](mpeg1-layer1-crc.report.json), [decode golden](mpeg1-layer1-crc.decode.json).
- [`mpeg1-layer1-forbidden-allocation.mp1`](mpeg1-layer1-forbidden-allocation.mp1): MPEG audio Layer I; origin not recorded.
  - MPEG-1 Layer I mono at 44100 Hz and 128 kbps with CRC whose subband 0 has the forbidden bit allocation 15 in every frame. libmad rejects these frames; mpg123 reads 16-bit samples, as the analyzer does.
  - Alongside: [manifest](mpeg1-layer1-forbidden-allocation.expected.json), [report](mpeg1-layer1-forbidden-allocation.report.json), [decode golden](mpeg1-layer1-forbidden-allocation.decode.json).
- [`mpeg1-layer1-free-format.mp1`](mpeg1-layer1-free-format.mp1): MPEG audio Layer I; origin not recorded.
  - Free-format MPEG-1 Layer I stereo at 48000 Hz with 1000-byte frames and CRC: a Layer I chain of free-format frames identifies the file only when a frame holds the CRC its header and bit allocation give.
  - Alongside: [manifest](mpeg1-layer1-free-format.expected.json), [report](mpeg1-layer1-free-format.report.json), [decode golden](mpeg1-layer1-free-format.decode.json).
- [`mpeg1-layer1-free-format-padded.mp1`](mpeg1-layer1-free-format-padded.mp1): MPEG audio Layer I; origin not recorded.
  - Free-format MPEG-1 Layer I at 44100 Hz with 1000-byte frames and CRC, some with the padding slot of 4 bytes (1004 bytes).
  - Alongside: [manifest](mpeg1-layer1-free-format-padded.expected.json), [report](mpeg1-layer1-free-format-padded.report.json), [decode golden](mpeg1-layer1-free-format-padded.decode.json).
- [`mpeg1-layer1-mode-extensions.mp1`](mpeg1-layer1-mode-extensions.mp1): MPEG audio Layer I; origin not recorded.
  - Layer I joint stereo frames with each intensity stereo bound (bands 4, 8, 12 and 16 to 31).
  - Alongside: [manifest](mpeg1-layer1-mode-extensions.expected.json), [report](mpeg1-layer1-mode-extensions.report.json), [decode golden](mpeg1-layer1-mode-extensions.decode.json).
- [`mpeg1-layer1-overflow.mp1`](mpeg1-layer1-overflow.mp1): MPEG audio Layer I; origin not recorded.
  - MPEG-1 Layer I mono at 44100 Hz and 128 kbps whose allocations need far more bits than the 136-byte frames hold.
  - Alongside: [manifest](mpeg1-layer1-overflow.expected.json), [report](mpeg1-layer1-overflow.report.json), [decode golden](mpeg1-layer1-overflow.decode.json).
- [`mpeg1-layer1-stereo.mp1`](mpeg1-layer1-stereo.mp1): MPEG audio Layer I; origin not recorded.
  - Ten frames: MPEG-1 Layer I, 384 kbps, 44100 Hz, Stereo.
  - Alongside: [manifest](mpeg1-layer1-stereo.expected.json), [report](mpeg1-layer1-stereo.report.json), [decode golden](mpeg1-layer1-stereo.decode.json).
- [`mpeg2-layer1-stereo.mp1`](mpeg2-layer1-stereo.mp1): MPEG audio Layer I; origin not recorded.
  - Ten frames: MPEG-2 Layer I, 128 kbps, 16000 Hz, Stereo.
  - Alongside: [manifest](mpeg2-layer1-stereo.expected.json), [report](mpeg2-layer1-stereo.report.json), [decode golden](mpeg2-layer1-stereo.decode.json).
