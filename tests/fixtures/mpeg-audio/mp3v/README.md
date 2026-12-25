# Fixtures in `mpeg-audio/mp3v`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

MPEG audio.

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `make_plusv_fixtures.py`, `plusv_tool.py`.

- Fixtures: 26.
- With a manifest: 26, of which without a description: 0.
- Without a manifest: 0.

Parent folder: [`mpeg-audio`](../README.md).

Back to the [index of the folders](../../README.md).

## Hand-built (17)

- [`handbuilt-plusv-broken-blocks.mp3`](handbuilt-plusv-broken-blocks.mp3): MPEG audio; hand-built (scripts/fixtures/make_plusv_fixtures.py).
  - Frames that each break one rule of the format, each after a good mixed frame: version 1, step 3, private bit 1, counter 3, a wrong counter, lengths 0 and 2, a block past the frame's bytes, a length too short for its fields, padding that is not zero and a fat block in second place; at the end a block too few before a lean frame.
  - Alongside: [manifest](handbuilt-plusv-broken-blocks.expected.json), [report](handbuilt-plusv-broken-blocks.report.json), [decode golden](handbuilt-plusv-broken-blocks.decode.json).
- [`handbuilt-plusv-code-words.mp3`](handbuilt-plusv-code-words.mp3): MPEG audio; hand-built (scripts/fixtures/make_plusv_fixtures.py).
  - Every code word of the three tables of the PlusV Specification 4.3, in lean blocks: level differences with the table of each step, frequency differences with table 3.
  - Alongside: [manifest](handbuilt-plusv-code-words.expected.json), [report](handbuilt-plusv-code-words.report.json), [decode golden](handbuilt-plusv-code-words.decode.json).
- [`handbuilt-plusv-crc-failed.mp3`](handbuilt-plusv-crc-failed.mp3): MPEG audio; hand-built (scripts/fixtures/make_plusv_fixtures.py).
  - Protected frames, the third with a CRC that does not match.
  - Alongside: [manifest](handbuilt-plusv-crc-failed.expected.json), [report](handbuilt-plusv-crc-failed.report.json), [decode golden](handbuilt-plusv-crc-failed.decode.json).
- [`handbuilt-plusv-cut-end.mp3`](handbuilt-plusv-cut-end.mp3): MPEG audio; hand-built (scripts/fixtures/make_plusv_fixtures.py).
  - A stream cut in its last frame.
  - Alongside: [manifest](handbuilt-plusv-cut-end.expected.json), [report](handbuilt-plusv-cut-end.report.json), [decode golden](handbuilt-plusv-cut-end.decode.json).
- [`handbuilt-plusv-cut-frame-384.mp3`](handbuilt-plusv-cut-frame-384.mp3): MPEG audio; hand-built (scripts/fixtures/make_plusv_fixtures.py).
  - The bytes from the middle of frame 3 to the start of frame 5 removed from a stream of 384-sample blocks: a whole frame is lost and another cut, and the block counter does not show it.
  - Alongside: [manifest](handbuilt-plusv-cut-frame-384.expected.json), [report](handbuilt-plusv-cut-frame-384.report.json), [decode golden](handbuilt-plusv-cut-frame-384.decode.json).
- [`handbuilt-plusv-fat-block-late.mp3`](handbuilt-plusv-fat-block-late.mp3): MPEG audio; hand-built (scripts/fixtures/make_plusv_fixtures.py).
  - A fat block that comes 72 blocks after the one before, past the 66 the specification allows.
  - Alongside: [manifest](handbuilt-plusv-fat-block-late.expected.json), [report](handbuilt-plusv-fat-block-late.report.json), [decode golden](handbuilt-plusv-fat-block-late.decode.json).
- [`handbuilt-plusv-frame-without-data.mp3`](handbuilt-plusv-frame-without-data.mp3): MPEG audio; hand-built (scripts/fixtures/make_plusv_fixtures.py).
  - One frame without PlusV data between frames with it: the lean frames after it wait for the next fat block.
  - Alongside: [manifest](handbuilt-plusv-frame-without-data.expected.json), [report](handbuilt-plusv-frame-without-data.report.json), [decode golden](handbuilt-plusv-frame-without-data.decode.json).
- [`handbuilt-plusv-lookalike-one-mixed-frame.mp3`](handbuilt-plusv-lookalike-one-mixed-frame.mp3): MPEG audio; hand-built (scripts/fixtures/make_plusv_fixtures.py).
  - One mixed frame followed by plain filler: plain MP3.
  - Alongside: [manifest](handbuilt-plusv-lookalike-one-mixed-frame.expected.json), [report](handbuilt-plusv-lookalike-one-mixed-frame.report.json), [decode golden](handbuilt-plusv-lookalike-one-mixed-frame.decode.json).
- [`handbuilt-plusv-lookalike-sync-alone.mp3`](handbuilt-plusv-lookalike-sync-alone.mp3): MPEG audio; hand-built (scripts/fixtures/make_plusv_fixtures.py).
  - The sync word of a fat block and nothing that reads as one: plain MP3.
  - Alongside: [manifest](handbuilt-plusv-lookalike-sync-alone.expected.json), [report](handbuilt-plusv-lookalike-sync-alone.report.json), [decode golden](handbuilt-plusv-lookalike-sync-alone.decode.json).
- [`handbuilt-plusv-lost-frame-384.mp3`](handbuilt-plusv-lost-frame-384.mp3): MPEG audio; hand-built (scripts/fixtures/make_plusv_fixtures.py).
  - An MP3 frame lost in a stream of 384-sample blocks, where the block counter does not show it.
  - Alongside: [manifest](handbuilt-plusv-lost-frame-384.expected.json), [report](handbuilt-plusv-lost-frame-384.report.json), [decode golden](handbuilt-plusv-lost-frame-384.decode.json).
- [`handbuilt-plusv-lost-frame-576.mp3`](handbuilt-plusv-lost-frame-576.mp3): MPEG audio; hand-built (scripts/fixtures/make_plusv_fixtures.py).
  - An MP3 frame lost (its header zeroed) in a stream of 576-sample blocks: the lean frames after it wait for a fat block.
  - Alongside: [manifest](handbuilt-plusv-lost-frame-576.expected.json), [report](handbuilt-plusv-lost-frame-576.report.json), [decode golden](handbuilt-plusv-lost-frame-576.decode.json).
- [`handbuilt-plusv-mixed-channels.mp3`](handbuilt-plusv-mixed-channels.mp3): MPEG audio; hand-built (scripts/fixtures/make_plusv_fixtures.py).
  - Half-rate MP3+V that changes between stereo and mono: the core frames of two of the program's files with blocks of this script, each stretch starting with a fat block; protected frames.
  - Alongside: [manifest](handbuilt-plusv-mixed-channels.expected.json), [report](handbuilt-plusv-mixed-channels.report.json), [decode golden](handbuilt-plusv-mixed-channels.decode.json).
- [`handbuilt-plusv-mono-to-stereo.mp3`](handbuilt-plusv-mono-to-stereo.mp3): MPEG audio; hand-built (scripts/fixtures/make_plusv_fixtures.py).
  - Half-rate MP3+V that turns from mono to stereo over silent frames, with a sine and a noise band in the right channel alone.
  - Alongside: [manifest](handbuilt-plusv-mono-to-stereo.expected.json), [report](handbuilt-plusv-mono-to-stereo.report.json), [decode golden](handbuilt-plusv-mono-to-stereo.decode.json).
- [`handbuilt-plusv-ramps.mp3`](handbuilt-plusv-ramps.mp3): MPEG audio; hand-built (scripts/fixtures/make_plusv_fixtures.py).
  - What the ramps of a decoder depend on: each transition quarter, a frequency that wraps from 127 to 2, a sine at a quarter of the output rate, a sine switched off and on again and a fat block after loud lean blocks.
  - Alongside: [manifest](handbuilt-plusv-ramps.expected.json), [report](handbuilt-plusv-ramps.report.json), [decode golden](handbuilt-plusv-ramps.decode.json).
- [`handbuilt-plusv-sines-alone.mp3`](handbuilt-plusv-sines-alone.mp3): MPEG audio; hand-built (scripts/fixtures/make_plusv_fixtures.py).
  - Half-rate MP3+V with four sines and every noise level 0, over silent frames.
  - Alongside: [manifest](handbuilt-plusv-sines-alone.expected.json), [report](handbuilt-plusv-sines-alone.report.json), [decode golden](handbuilt-plusv-sines-alone.decode.json).
- [`handbuilt-plusv-starts-with-lean-frames.mp3`](handbuilt-plusv-starts-with-lean-frames.mp3): MPEG audio; hand-built (scripts/fixtures/make_plusv_fixtures.py).
  - A stream cut from a longer one: two frames of lean blocks before the first fat block.
  - Alongside: [manifest](handbuilt-plusv-starts-with-lean-frames.expected.json), [report](handbuilt-plusv-starts-with-lean-frames.report.json), [decode golden](handbuilt-plusv-starts-with-lean-frames.decode.json).
- [`handbuilt-plusv-steps.mp3`](handbuilt-plusv-steps.mp3): MPEG audio; hand-built (scripts/fixtures/make_plusv_fixtures.py).
  - Level steps of 2 and 1 dB, levels above 188, seven and four and two noise bands and 384-sample blocks, each changed at a fat block, and a fat block with five zero bytes of padding.
  - Alongside: [manifest](handbuilt-plusv-steps.expected.json), [report](handbuilt-plusv-steps.report.json), [decode golden](handbuilt-plusv-steps.decode.json).

## Written by an encoder (9)

- [`external-plusv-32k-stereo-cbr56.mp3`](external-plusv-32k-stereo-cbr56.mp3): MPEG audio; encoder: VLSI Solution's lamepv.exe 1.0 with plusv.exe 1.10.
  - lamepv.exe -b 56 (lamepv.exe 1.0 with plusv.exe 1.10 and LAME 3.90) on the same signal at 32 kHz, 32000 Hz, 2 channels. Covers 384-sample blocks, three per frame, seven noise bands.
  - Alongside: [manifest](external-plusv-32k-stereo-cbr56.expected.json), [report](external-plusv-32k-stereo-cbr56.report.json), [decode golden](external-plusv-32k-stereo-cbr56.decode.json).
- [`external-plusv-44k-bursts-cbr64.mp3`](external-plusv-44k-bursts-cbr64.mp3): MPEG audio; encoder: VLSI Solution's lamepv.exe 1.0 with plusv.exe 1.10.
  - lamepv.exe -b 64 (lamepv.exe 1.0 with plusv.exe 1.10 and LAME 3.90) on short noise bursts, 44100 Hz, 2 channels. Covers transition blocks.
  - Alongside: [manifest](external-plusv-44k-bursts-cbr64.expected.json), [report](external-plusv-44k-bursts-cbr64.report.json), [decode golden](external-plusv-44k-bursts-cbr64.decode.json).
- [`external-plusv-44k-full-rate.mp3`](external-plusv-44k-full-rate.mp3): MPEG audio; encoder: VLSI Solution's plusv.exe 1.10 and LAME 3.90, muxed by scripts/fixtures/plusv_tool.py.
  - Full-rate MP3+V: the blocks of plusv.exe -b 3 after the main data of each frame of a LAME 3.90 encode (-b 128 --nores -t) of a chord with noise and clicks, 44100 Hz, stereo, in frames of 192 kbit/s; plusv_tool.py builds it, since the package writes no full-rate MP3.
  - Alongside: [manifest](external-plusv-44k-full-rate.expected.json), [report](external-plusv-44k-full-rate.report.json), [decode golden](external-plusv-44k-full-rate.decode.json).
- [`external-plusv-44k-mono-cbr48.mp3`](external-plusv-44k-mono-cbr48.mp3): MPEG audio; encoder: VLSI Solution's lamepv.exe 1.0 with plusv.exe 1.10.
  - lamepv.exe -b 48 (lamepv.exe 1.0 with plusv.exe 1.10 and LAME 3.90) on the same signal in one channel, 44100 Hz, 1 channels. Covers one channel.
  - Alongside: [manifest](external-plusv-44k-mono-cbr48.expected.json), [report](external-plusv-44k-mono-cbr48.report.json), [decode golden](external-plusv-44k-mono-cbr48.decode.json).
- [`external-plusv-44k-sines-cbr64.mp3`](external-plusv-44k-sines-cbr64.mp3): MPEG audio; encoder: VLSI Solution's lamepv.exe 1.0 with plusv.exe 1.10.
  - lamepv.exe -b 64 (lamepv.exe 1.0 with plusv.exe 1.10 and LAME 3.90) on sines at 12, 14, 16 and 18 kHz, 44100 Hz, 2 channels. Covers four active sines.
  - Alongside: [manifest](external-plusv-44k-sines-cbr64.expected.json), [report](external-plusv-44k-sines-cbr64.report.json), [decode golden](external-plusv-44k-sines-cbr64.decode.json).
- [`external-plusv-44k-stereo-cbr128.mp3`](external-plusv-44k-stereo-cbr128.mp3): MPEG audio; encoder: VLSI Solution's lamepv.exe 1.0 with plusv.exe 1.10.
  - lamepv.exe -b 128 (lamepv.exe 1.0 with plusv.exe 1.10 and LAME 3.90) on bursts over a loud chord and noise, 44100 Hz, 2 channels. Covers frames without PlusV data, which the core's full frames leave.
  - Alongside: [manifest](external-plusv-44k-stereo-cbr128.expected.json), [report](external-plusv-44k-stereo-cbr128.report.json), [decode golden](external-plusv-44k-stereo-cbr128.decode.json).
- [`external-plusv-44k-stereo-cbr64.mp3`](external-plusv-44k-stereo-cbr64.mp3): MPEG audio; encoder: VLSI Solution's lamepv.exe 1.0 with plusv.exe 1.10.
  - lamepv.exe -b 64 (lamepv.exe 1.0 with plusv.exe 1.10 and LAME 3.90) on a chord with decaying notes, noise and clicks, 44100 Hz, 2 channels. Covers the usual case: fat and lean blocks, six noise bands.
  - Alongside: [manifest](external-plusv-44k-stereo-cbr64.expected.json), [report](external-plusv-44k-stereo-cbr64.report.json), [decode golden](external-plusv-44k-stereo-cbr64.decode.json).
- [`external-plusv-44k-stereo-input-mono-core.mp3`](external-plusv-44k-stereo-input-mono-core.mp3): MPEG audio; encoder: VLSI Solution's lamepv.exe 1.0 with plusv.exe 1.10.
  - lamepv.exe -m m -b 48 (lamepv.exe 1.0 with plusv.exe 1.10 and LAME 3.90) on a stereo signal, 44100 Hz, 2 channels. Covers a mono core with PlusV data of two channels, which the specification forbids.
  - Alongside: [manifest](external-plusv-44k-stereo-input-mono-core.expected.json), [report](external-plusv-44k-stereo-input-mono-core.report.json), [decode golden](external-plusv-44k-stereo-input-mono-core.decode.json).
- [`external-plusv-48k-stereo-cbr64.mp3`](external-plusv-48k-stereo-cbr64.mp3): MPEG audio; encoder: VLSI Solution's lamepv.exe 1.0 with plusv.exe 1.10.
  - lamepv.exe -b 64 (lamepv.exe 1.0 with plusv.exe 1.10 and LAME 3.90) on the same signal at 48 kHz, 48000 Hz, 2 channels. Covers five noise bands.
  - Alongside: [manifest](external-plusv-48k-stereo-cbr64.expected.json), [report](external-plusv-48k-stereo-cbr64.report.json), [decode golden](external-plusv-48k-stereo-cbr64.decode.json).
