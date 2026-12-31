# Fixtures in `mpeg-audio`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

MPEG audio.

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `make_extension_fixtures.py`, `make_mpeg_fixtures.py`, `make_layer2_fixtures.py`, `make_layer3_fixtures.py`, `make_layer3_derived_fixtures.py`, `make_mp3pro_fixtures.py`, `mp3pro_elements.py`, `import_mp3pro_encodes.py`, `make_mp3_surround_fixtures.py`, `import_mp3hd_encodes.py`, `make_plusv_fixtures.py`, `plusv_blocks.py`, `make_vbr_fixtures.py`, `make_stats_fixtures.py`, `make_emphasis_fixtures.py`, `make_external_mpeg_fixtures.py`, `make_dcc_studio_fixtures.py`.

- Fixtures: 12.
- With a manifest: 12, of which without a description: 0.
- Without a manifest: 0.

Subfolders: [`damaged-units`](damaged-units/README.md), [`emphasis`](emphasis/README.md), [`extension`](extension/README.md), [`layer1`](layer1/README.md), [`layer2`](layer2/README.md), [`layer3`](layer3/README.md), [`mp3-combinations`](mp3-combinations/README.md), [`mp3-surround`](mp3-surround/README.md), [`mp3hd`](mp3hd/README.md), [`mp3pro`](mp3pro/README.md), [`mp3v`](mp3v/README.md), [`music`](music/README.md), [`sample-kit`](sample-kit/README.md), [`stats`](stats/README.md), [`vbr`](vbr/README.md).

Back to the [index of the folders](../README.md).

## Origin not recorded (12)

- [`free-format-period-4.mp3`](free-format-period-4.mp3): MPEG audio; origin not recorded.
  - The free-format header FF FB 00 00 repeated 1000 times. The next header is 4 bytes on, too close for a frame's header and side information, so there is no frame, as mpg123, libmad and ffmpeg find.
  - Alongside: [manifest](free-format-period-4.expected.json), [report](free-format-period-4.report.json).
- [`free-format-weak-chain.mp3`](free-format-weak-chain.mp3): MPEG audio; origin not recorded.
  - 4,000 bytes of pseudo-random data without 0xFF, then six times the free-format MPEG-1 Layer I header FF FF 00 00 at 1,000 bytes' distance, as an installer's binary data can make: the frames hold what random data holds, so the chain is not credible and does not identify the file; the finding names it.
  - Alongside: [manifest](free-format-weak-chain.expected.json), [report](free-format-weak-chain.report.json).
- [`free-format-weak-chain-layer2.mp3`](free-format-weak-chain-layer2.mp3): MPEG audio; origin not recorded.
  - 4,000 bytes of pseudo-random data without 0xFF, then six times the free-format MPEG-1 Layer II header FF FD 04 00 (48000 Hz, stereo, no CRC) at 2,000 bytes' distance: the frames hold what random data holds (grouped sample codewords no combination of samples gives), so the chain is not credible and does not identify the file; the finding names it.
  - Alongside: [manifest](free-format-weak-chain-layer2.expected.json), [report](free-format-weak-chain-layer2.report.json).
- [`layer-change.mp3`](layer-change.mp3): MPEG audio; origin not recorded.
  - Five MPEG-1 Layer III frames directly followed by five Layer II frames.
  - Alongside: [manifest](layer-change.expected.json), [report](layer-change.report.json), [decode golden](layer-change.decode.json).
- [`lone-frame-overflow.mp1`](lone-frame-overflow.mp1): MPEG audio Layer I; origin not recorded.
  - Junk, then a single 32-byte MPEG-1 Layer I stereo frame at 32 kbps and 48000 Hz that ends exactly at the end of the file. Its bit allocation does not fit the frame, so it is no frame and no MPEG audio is recognized.
  - Alongside: [manifest](lone-frame-overflow.expected.json), [report](lone-frame-overflow.report.json).
- [`lone-frames-forbidden-allocation.mp1`](lone-frames-forbidden-allocation.mp1): MPEG audio Layer I; origin not recorded.
  - Junk, then two MPEG-1 Layer I mono frames at 128 kbps and 44100 Hz that end exactly at the end of the file; the second uses the forbidden bit allocation 15. A chain that short only counts where every frame holds what its header promises, so no MPEG audio is recognized.
  - Alongside: [manifest](lone-frames-forbidden-allocation.expected.json), [report](lone-frames-forbidden-allocation.report.json).
- [`no-frames.mp3`](no-frames.mp3): MPEG audio; origin not recorded.
  - Junk with three lone valid headers and no chain: no MPEG audio is recognized.
  - Alongside: [manifest](no-frames.expected.json), [report](no-frames.report.json).
- [`protected-weak-chain.mp3`](protected-weak-chain.mp3): MPEG audio; origin not recorded.
  - 300 bytes of pseudo-random data without 0xFF, then six MPEG-1 Layer III frames with CRC none of which holds its CRC: a protected chain further in than the start of the data with no checksum that holds does not identify the file; the finding names it.
  - Alongside: [manifest](protected-weak-chain.expected.json), [report](protected-weak-chain.report.json).
- [`stream-change-after-gap.mp3`](stream-change-after-gap.mp3): MPEG audio; origin not recorded.
  - Five MPEG-1 Layer III frames at 44100 Hz, 37 bytes of junk, then five MPEG-2 Layer II mono frames at 24000 Hz: sync is lost, and the stream found again is a different one.
  - Alongside: [manifest](stream-change-after-gap.expected.json), [report](stream-change-after-gap.report.json), [decode golden](stream-change-after-gap.decode.json).
- [`unprotected-weak-chain-layer1.mp1`](unprotected-weak-chain-layer1.mp1): MPEG audio Layer I; origin not recorded.
  - 300 bytes of pseudo-random data without 0xFF, then six times the MPEG-1 Layer I header FF FF 90 02 (288 kbps at 44100 Hz, no CRC, reserved emphasis) over bytes 0xFF, as the tables of program files can hold: the frames have the forbidden bit allocation 15 and more samples than fit, so the chain further in than the start of the data is not credible and does not identify the file; the finding names it.
  - Alongside: [manifest](unprotected-weak-chain-layer1.expected.json), [report](unprotected-weak-chain-layer1.report.json).
- [`unprotected-weak-chain-layer2.mp2`](unprotected-weak-chain-layer2.mp2): MPEG audio Layer II; origin not recorded.
  - 300 bytes of pseudo-random data without 0xFF, then six times the MPEG-1 Layer II header FF FD 90 00 (160 kbps at 44100 Hz, no CRC) over pseudo-random data: the frames hold no audio data an encoder writes, so the chain further in than the start of the data is not credible and does not identify the file; the finding names it.
  - Alongside: [manifest](unprotected-weak-chain-layer2.expected.json), [report](unprotected-weak-chain-layer2.report.json).
- [`unprotected-weak-chain-layer3.mp3`](unprotected-weak-chain-layer3.mp3): MPEG audio; origin not recorded.
  - 300 bytes of pseudo-random data without 0xFF, then six times the MPEG-1 Layer III header FF FB 90 00 (128 kbps at 44100 Hz, no CRC) over pseudo-random data: the frames' side information is not consistent, so the chain further in than the start of the data is not credible and does not identify the file; the finding names it.
  - Alongside: [manifest](unprotected-weak-chain-layer3.expected.json), [report](unprotected-weak-chain-layer3.report.json).

## Other files

JSON files that belong to no fixture of this folder:

- [`golden-changes.json`](golden-changes.json)
