# Fixtures in `mpeg-audio/layer3`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

MPEG audio.

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `make_layer3_derived_fixtures.py`, `make_layer3_fixtures.py`.

- Fixtures: 50.
- With a manifest: 50, of which without a description: 0.
- Without a manifest: 0.

Parent folder: [`mpeg-audio`](../README.md).

Back to the [index of the folders](../../README.md).

## Derived from other files (3)

- [`derived-lame370-cbr-copyright.mp3`](derived-lame370-cbr-copyright.mp3): MPEG audio; derived from `external-lame370w-cbr.mp3`. Not an encoder's output: the source file with header flag bits changed.
  - LAME 3.70 (no tag) at 128 kbit/s CBR with the copyright bit set in every frame, as `lame -c` writes it: the stream must not be named Helix, whose encodes without a tag set both flag bits and use scfsi and scalefactor scaling too.
  - Alongside: [manifest](derived-lame370-cbr-copyright.expected.json), [report](derived-lame370-cbr-copyright.report.json), [decode golden](derived-lame370-cbr-copyright.decode.json).
- [`derived-nero-rom-mp3pro-cbr64-count1-signs-past-part2-3-length.mp3`](derived-nero-rom-mp3pro-cbr64-count1-signs-past-part2-3-length.mp3): MPEG audio; derived from `sample-kit/external-nero-rom-mp3pro-cbr64.mp3`. Not an encoder's output: the source file with one field of its side information changed.
  - Nero's mp3PRO 64 kbps file (MPEG-2 Layer III, 22,050 Hz, joint stereo) with the part2_3_length of the second channel of frame 300 raised by 96 bits: its ancillary data become count1 quadruples, and the last one that fits has its code word inside part2_3_length and 2 of its 3 sign bits beyond it.
  - Alongside: [manifest](derived-nero-rom-mp3pro-cbr64-count1-signs-past-part2-3-length.expected.json), [report](derived-nero-rom-mp3pro-cbr64-count1-signs-past-part2-3-length.report.json), [decode golden](derived-nero-rom-mp3pro-cbr64-count1-signs-past-part2-3-length.decode.json).
- [`derived-xing-stereo-original-cleared.mp3`](derived-xing-stereo-original-cleared.mp3): MPEG audio; derived from `external-xing-stereo.mp3`. Not an encoder's output: the source file with header flag bits changed.
  - Xing's tompg 3.0 at 112 kbit/s, 48,000 Hz stereo, with the original bit cleared in every frame: the analyzer names it Xing from its coding (no short blocks or scfsi, scalefactor scaling, the bit reservoir), not from the flag.
  - Alongside: [manifest](derived-xing-stereo-original-cleared.expected.json), [report](derived-xing-stereo-original-cleared.report.json), [decode golden](derived-xing-stereo-original-cleared.decode.json).

## Origin not recorded (47)

- [`ancillary-streams-apart.mp3`](ancillary-streams-apart.mp3): MPEG audio; origin not recorded.
  - Five MPEG-2 Layer III frames at 22050 Hz and then five MPEG-1 frames at 44100 Hz, every ancillary segment starting 0xFF 0xFF. Each stream has fewer than the eight segments that detection needs, so neither is mp3PRO, though together they have ten.
  - Alongside: [manifest](ancillary-streams-apart.expected.json), [report](ancillary-streams-apart.report.json), [decode golden](ancillary-streams-apart.decode.json).
- [`bladeenc-habits-full-reservoir.mp3`](bladeenc-habits-full-reservoir.mp3): MPEG audio; origin not recorded.
  - The same forty mono frames as bladeenc-habits-small-reservoir, but with main_data_begin rising by 40 bytes a frame to 400 and staying there, as the mono encodes of Fastencc 1.02 fill the bit reservoir: not named BladeEnc.
  - Alongside: [manifest](bladeenc-habits-full-reservoir.expected.json), [report](bladeenc-habits-full-reservoir.report.json), [decode golden](bladeenc-habits-full-reservoir.decode.json).
- [`bladeenc-habits-no-flags.mp3`](bladeenc-habits-no-flags.mp3): MPEG audio; origin not recorded.
  - The same forty mono frames as bladeenc-habits-small-reservoir with neither the copyright nor the original bit in any frame, as BladeEnc 0.94.2 writes them with `-copy` alone: still named, since the flag bits are not part of the rule.
  - Alongside: [manifest](bladeenc-habits-no-flags.expected.json), [report](bladeenc-habits-no-flags.report.json), [decode golden](bladeenc-habits-no-flags.decode.json).
- [`bladeenc-habits-small-reservoir.mp3`](bladeenc-habits-small-reservoir.mp3): MPEG audio; origin not recorded.
  - Forty MPEG-1 Layer III mono frames at 80 kbit/s and 44100 Hz with the original bit in every frame, short blocks, no scalefactor scaling and ancillary data only in the last frame, whose main_data_begin stays under 16 bytes: the traits the analyzer names BladeEnc and 8hz-MP3 from.
  - Alongside: [manifest](bladeenc-habits-small-reservoir.expected.json), [report](bladeenc-habits-small-reservoir.report.json), [decode golden](bladeenc-habits-small-reservoir.decode.json).
- [`free-format-no-main-data.mp3`](free-format-no-main-data.mp3): MPEG audio; origin not recorded.
  - Free-format MPEG-1 Layer III stereo frames of 36 bytes, the header and side information and nothing else, with 37-byte frames in between: the frames without data hold no bytes of the bit reservoir, which still runs through the others. libmad rejects frames this short ("bad frame length"), so only minimp3 and mpg123 read them.
  - Alongside: [manifest](free-format-no-main-data.expected.json), [report](free-format-no-main-data.report.json), [decode golden](free-format-no-main-data.decode.json).
- [`intensity-mixed-windows.mp3`](intensity-mixed-windows.mp3): MPEG audio; origin not recorded.
  - MPEG-1 Layer III joint stereo at 44100 Hz with intensity stereo and mixed blocks in both channels: the right channel's nonzero lines end in a different short band in each of the three windows, so each window has its own intensity stereo bound (ISO/IEC 13818-3 2.4.3.2, 11172-3 2.4.3.4.9.3).
  - Alongside: [manifest](intensity-mixed-windows.expected.json), [report](intensity-mixed-windows.report.json), [decode golden](intensity-mixed-windows.decode.json).
- [`intensity-mixed-windows-mpeg2.mp3`](intensity-mixed-windows-mpeg2.mp3): MPEG audio; origin not recorded.
  - MPEG-2 Layer III joint stereo at 22050 Hz with intensity stereo and mixed blocks in both channels: the right channel's nonzero lines end in a different short band in each of the three windows, so each window has its own intensity stereo bound (ISO/IEC 13818-3 2.4.3.2).
  - Alongside: [manifest](intensity-mixed-windows-mpeg2.expected.json), [report](intensity-mixed-windows-mpeg2.report.json), [decode golden](intensity-mixed-windows-mpeg2.decode.json).
- [`intensity-mpeg2-largest-position.mp3`](intensity-mpeg2-largest-position.mp3): MPEG audio; origin not recorded.
  - MPEG-2 Layer III joint stereo at 22050 Hz with mid/side and intensity stereo whose right channel is all zero, so every band is intensity coded: the intensity positions are the largest value their scalefactor length codes (1 of 1 bit, 3 of 2 bits, 7 of 3 bits), in some granules alone and in others among smaller values.
  - Alongside: [manifest](intensity-mpeg2-largest-position.expected.json), [report](intensity-mpeg2-largest-position.report.json), [decode golden](intensity-mpeg2-largest-position.decode.json).
- [`lone-frame-invalid-side-info.mp3`](lone-frame-invalid-side-info.mp3): MPEG audio; origin not recorded.
  - Junk, then a single MPEG-1 Layer III frame that ends exactly at the end of the file and whose side information gives 300 big_values pairs, more than 288. Without a chain to follow, a frame only counts where its side information is valid, so no MPEG audio is recognized.
  - Alongside: [manifest](lone-frame-invalid-side-info.expected.json), [report](lone-frame-invalid-side-info.report.json).
- [`main-data-overflow.mp3`](main-data-overflow.mp3): MPEG audio; origin not recorded.
  - MPEG-1 Layer III stereo where the third frame declares more main data (part2_3_length) than the reservoir and its own data hold.
  - Alongside: [manifest](main-data-overflow.expected.json), [report](main-data-overflow.report.json), [decode golden](main-data-overflow.decode.json).
- [`mixed-block-transitions.mp3`](mixed-block-transitions.mp3): MPEG audio; origin not recorded.
  - MPEG-1 Layer III mono at 44100 Hz: start, mixed, short and stop blocks in a row, with and without the mixed block flag on the start and stop blocks. The two lowest subbands of a mixed block use the long window, so the overlap a start block leaves there, the overlap a mixed block leaves for a stop block and the overlap a mixed block or a start block with the flag leaves for a short block without it are windowed by the window of the block they come from (ISO/IEC 11172-3 2.4.3.4.10).
  - Alongside: [manifest](mixed-block-transitions.expected.json), [report](mixed-block-transitions.report.json), [decode golden](mixed-block-transitions.decode.json).
- [`mixed-region-boundary-mpeg2.mp3`](mixed-region-boundary-mpeg2.mp3): MPEG audio; origin not recorded.
  - MPEG-2 Layer III mono at 22050 Hz, mixed blocks of 100 pairs of 0 and 1 with Huffman table 1 below line 48 and table 2 above it: a decoder reads them as written only if its region 1 starts at line 48 (the start is in neither ISO/IEC 13818-3 nor the bitstream; minimp3 and libmad use 48, FFmpeg and mpg123 36).
  - Alongside: [manifest](mixed-region-boundary-mpeg2.expected.json), [report](mixed-region-boundary-mpeg2.report.json), [decode golden](mixed-region-boundary-mpeg2.decode.json).
- [`mixed-region-boundary-mpeg25.mp3`](mixed-region-boundary-mpeg25.mp3): MPEG audio; origin not recorded.
  - MPEG-2.5 Layer III mono at 8000 Hz, mixed blocks of 100 pairs of 0 and 1 with Huffman table 1 below line 96 and table 2 above it: a decoder reads them as written only if its region 1 starts at line 96 (the start is in neither ISO/IEC 13818-3 nor the bitstream; FFmpeg uses 72, minimp3 and libmad 64, mpg123 108).
  - Alongside: [manifest](mixed-region-boundary-mpeg25.expected.json), [report](mixed-region-boundary-mpeg25.report.json), [decode golden](mixed-region-boundary-mpeg25.decode.json).
- [`mp3-surround-elements.mp3`](mp3-surround-elements.mp3): MPEG audio; origin not recorded.
  - Twelve MPEG-1 Layer III frames at 44100 Hz whose ancillary data starts with an MP3 Surround element with a right CRC-12.
  - Alongside: [manifest](mp3-surround-elements.expected.json), [report](mp3-surround-elements.report.json), [decode golden](mp3-surround-elements.decode.json).
- [`mp3-surround-signature.mp3`](mp3-surround-signature.mp3): MPEG audio; origin not recorded.
  - Twelve MPEG-1 Layer III frames at 44100 Hz whose ancillary data keeps the bits of MP3 Surround's signature (0xCF in every first byte, 0x30 in every second), which mp3guessenc takes for it, but holds no element with a right CRC-12: not MP3 Surround.
  - Alongside: [manifest](mp3-surround-signature.expected.json), [report](mp3-surround-signature.report.json), [decode golden](mp3-surround-signature.decode.json).
- [`mp3-surround-signature-32khz.mp3`](mp3-surround-signature-32khz.mp3): MPEG audio; origin not recorded.
  - The MP3 Surround signature at 32000 Hz, a sample rate MP3 Surround does not use: not MP3 Surround.
  - Alongside: [manifest](mp3-surround-signature-32khz.expected.json), [report](mp3-surround-signature-32khz.report.json), [decode golden](mp3-surround-signature-32khz.decode.json).
- [`mp3pro-frame-without-ancillary.mp3`](mp3pro-frame-without-ancillary.mp3): MPEG audio; origin not recorded.
  - The mp3PRO signature, except that the sixth frame has no ancillary data at all, as an mp3PRO encoder never writes: not mp3PRO. Its ancillary data hold no mp3PRO elements (docs/formats/mpeg-audio.md, "mp3PRO elements"), so the stream does not pass the analyzer's test for band replication, and its sample rate stays the core's.
  - Alongside: [manifest](mp3pro-frame-without-ancillary.expected.json), [report](mp3pro-frame-without-ancillary.report.json), [decode golden](mp3pro-frame-without-ancillary.decode.json).
- [`mp3pro-ofl.mp3`](mp3pro-ofl.mp3): MPEG audio; origin not recorded.
  - mp3PRO with an Original File Length block in the first frame's ancillary data: a delay of 1500 and 12000 samples at 44100 Hz, twice the 22050 Hz core, as Thomson's mp3PRO encoder counts them. The twelve frames hold 13824 samples at that rate, so the block fits, though it would not at the core's rate. Its ancillary data hold no mp3PRO elements (docs/formats/mpeg-audio.md, "mp3PRO elements"), so the stream does not pass the analyzer's test for band replication, and its sample rate stays the core's.
  - Alongside: [manifest](mp3pro-ofl.expected.json), [report](mp3pro-ofl.report.json), [decode golden](mp3pro-ofl.decode.json).
- [`mp3pro-ofl-exceeds-stream.mp3`](mp3pro-ofl-exceeds-stream.mp3): MPEG audio; origin not recorded.
  - mp3PRO with an Original File Length block that claims 13000 samples after a delay of 1500, more than the 13824 samples at twice the core rate that the twelve frames hold. Its ancillary data hold no mp3PRO elements (docs/formats/mpeg-audio.md, "mp3PRO elements"), so the stream does not pass the analyzer's test for band replication, and its sample rate stays the core's.
  - Alongside: [manifest](mp3pro-ofl-exceeds-stream.expected.json), [report](mp3pro-ofl-exceeds-stream.report.json), [decode golden](mp3pro-ofl-exceeds-stream.decode.json).
- [`mp3pro-short-stream.mp3`](mp3pro-short-stream.mp3): MPEG audio; origin not recorded.
  - Six frames with the mp3PRO signature. mp3guessenc takes them as mp3PRO; the analyzer needs at least eight, so that the signature's three bits do not match by chance (1 in 8 per frame). Its ancillary data hold no mp3PRO elements (docs/formats/mpeg-audio.md, "mp3PRO elements"), so the stream does not pass the analyzer's test for band replication, and its sample rate stays the core's.
  - Alongside: [manifest](mp3pro-short-stream.expected.json), [report](mp3pro-short-stream.report.json), [decode golden](mp3pro-short-stream.decode.json).
- [`mp3pro-signature.mp3`](mp3pro-signature.mp3): MPEG audio; origin not recorded.
  - Twelve MPEG-2 Layer III frames at 22050 Hz whose ancillary data starts with the mp3PRO signature: every first byte keeps the bits 0xC0, every second byte the bit 0x08. Its ancillary data hold no mp3PRO elements (docs/formats/mpeg-audio.md, "mp3PRO elements"), so the stream does not pass the analyzer's test for band replication, and its sample rate stays the core's.
  - Alongside: [manifest](mp3pro-signature.expected.json), [report](mp3pro-signature.report.json), [decode golden](mp3pro-signature.decode.json).
- [`mp3pro-signature-broken.mp3`](mp3pro-signature-broken.mp3): MPEG audio; origin not recorded.
  - The mp3PRO signature with the bit 0x08 missing from the second byte of the seventh frame's ancillary data: not mp3PRO. Its ancillary data hold no mp3PRO elements (docs/formats/mpeg-audio.md, "mp3PRO elements"), so the stream does not pass the analyzer's test for band replication, and its sample rate stays the core's.
  - Alongside: [manifest](mp3pro-signature-broken.expected.json), [report](mp3pro-signature-broken.report.json), [decode golden](mp3pro-signature-broken.decode.json).
- [`mp3pro-signature-mpeg1.mp3`](mp3pro-signature-mpeg1.mp3): MPEG audio; origin not recorded.
  - The mp3PRO signature in MPEG-1 frames at 44100 Hz. mp3PRO only exists for MPEG-2 and 2.5, so it is not mp3PRO.
  - Alongside: [manifest](mp3pro-signature-mpeg1.expected.json), [report](mp3pro-signature-mpeg1.report.json), [decode golden](mp3pro-signature-mpeg1.decode.json).
- [`mp3pro-then-mpeg1.mp3`](mp3pro-then-mpeg1.mp3): MPEG audio; origin not recorded.
  - Twelve MPEG-2 frames at 22050 Hz with the mp3PRO signature, then six MPEG-1 frames at 44100 Hz whose ancillary segments start 0x00 0x00. The signature is kept for each stream, so the first stream is still mp3PRO. Its ancillary data hold no mp3PRO elements (docs/formats/mpeg-audio.md, "mp3PRO elements"), so the stream does not pass the analyzer's test for band replication, and its sample rate stays the core's.
  - Alongside: [manifest](mp3pro-then-mpeg1.expected.json), [report](mp3pro-then-mpeg1.report.json), [decode golden](mp3pro-then-mpeg1.decode.json).
- [`mpeg2-scalefactor-scaling.mp3`](mpeg2-scalefactor-scaling.mp3): MPEG audio; origin not recorded.
  - Twenty-four MPEG-2 frames that use scalefactor scaling and fill their data. MPEG-2 has no scfsi, so its absence points to no encoder, and scaling rules out Shine.
  - Alongside: [manifest](mpeg2-scalefactor-scaling.expected.json), [report](mpeg2-scalefactor-scaling.report.json), [decode golden](mpeg2-scalefactor-scaling.decode.json).
- [`ofl-exceeds-stream.mp3`](ofl-exceeds-stream.mp3): MPEG audio; origin not recorded.
  - An Original File Length block that claims 20000 samples after a delay of 1201, more than the 13824 samples of the twelve frames, as when a file is cut after encoding.
  - Alongside: [manifest](ofl-exceeds-stream.expected.json), [report](ofl-exceeds-stream.report.json), [decode golden](ofl-exceeds-stream.decode.json).
- [`ofl-in-each-stream.mp3`](ofl-in-each-stream.mp3): MPEG audio; origin not recorded.
  - Eight MPEG-2 frames at 22050 Hz with an mp3PRO Original File Length block in the first frame's ancillary data, then six MPEG-1 frames at 44100 Hz with a plain Original File Length block in their first frame's: each stream's first frame carries its own block.
  - Alongside: [manifest](ofl-in-each-stream.expected.json), [report](ofl-in-each-stream.report.json), [decode golden](ofl-in-each-stream.decode.json).
- [`ofl-plain.mp3`](ofl-plain.mp3): MPEG audio; origin not recorded.
  - An Original File Length block at the start of the first frame's ancillary data, as Fraunhofer's encoders write it for plain MP3: a delay of 1201 samples and 12000 samples of original audio, which the 13824 samples of the twelve frames hold.
  - Alongside: [manifest](ofl-plain.expected.json), [report](ofl-plain.report.json), [decode golden](ofl-plain.decode.json).
- [`ofl-surround.mp3`](ofl-surround.mp3): MPEG audio; origin not recorded.
  - MP3 Surround with an Original File Length block: the first frame's ancillary data starts with the block (delay 2176, 11000 samples), and its first MP3 Surround element follows at byte 10. mp3guessenc adds 576 samples to the delay.
  - Alongside: [manifest](ofl-surround.expected.json), [report](ofl-surround.report.json), [decode golden](ofl-surround.decode.json).
- [`reservoir-across-gap.mp3`](reservoir-across-gap.mp3): MPEG audio; origin not recorded.
  - The reservoir chain with 40 bytes of junk between frames 3 and 4: frame 4's main data lies in frame 3, across the junk. ffmpeg keeps the reservoir across the gap; libmad skips the two frames that reach back, and minimp3, which does not decode the four frames before the junk, starts after it with an empty reservoir. Four frames come first, because two frames before junk are not a chain.
  - Alongside: [manifest](reservoir-across-gap.expected.json), [report](reservoir-across-gap.report.json), [decode golden](reservoir-across-gap.decode.json).
- [`reservoir-before-stream-later.mp3`](reservoir-before-stream-later.mp3): MPEG audio; origin not recorded.
  - MPEG-1 Layer III stereo whose first frame starts its own main data at main_data_begin 0, and whose second frame's main_data_begin of 500 reaches back past the start of the stream, so its main data lies entirely before the file: it begins before the stream, as for a first frame, and overlaps nothing.
  - Alongside: [manifest](reservoir-before-stream-later.expected.json), [report](reservoir-before-stream-later.report.json), [decode golden](reservoir-before-stream-later.decode.json).
- [`reservoir-chain.mp3`](reservoir-chain.mp3): MPEG audio; origin not recorded.
  - MPEG-1 Layer III frames whose main data runs through the bit reservoir: main data split across frames, frames whose main data lies entirely in an earlier frame, two frames' main data inside one frame, the largest main_data_begin (511), a frame with no main data, and text as ancillary data.
  - Alongside: [manifest](reservoir-chain.expected.json), [report](reservoir-chain.report.json), [decode golden](reservoir-chain.decode.json).
- [`reservoir-cut-start.mp3`](reservoir-cut-start.mp3): MPEG audio; origin not recorded.
  - The reservoir chain without its first two frames, as when a file is cut: the first frame's main data begins before the stream, so decoders lose it, and the frames after it are fine.
  - Alongside: [manifest](reservoir-cut-start.expected.json), [report](reservoir-cut-start.report.json), [decode golden](reservoir-cut-start.decode.json).
- [`reservoir-free-to-fixed.mp3`](reservoir-free-to-fixed.mp3): MPEG audio; origin not recorded.
  - Five free-format MPEG-1 Layer III frames of 400 bytes at 44100 Hz, then 128 kbps frames at the same version and rate whose first main_data_begin is 100. Leaving free format is a stream change, so the reservoir starts empty and that main data begins before the stream.
  - Alongside: [manifest](reservoir-free-to-fixed.expected.json), [report](reservoir-free-to-fixed.report.json), [decode golden](reservoir-free-to-fixed.decode.json).
- [`reservoir-iso-buffer.mp3`](reservoir-iso-buffer.mp3): MPEG audio; origin not recorded.
  - MPEG-1 Layer III stereo at 48000 Hz, where a frame at 320 kbps, the highest bitrate, is 960 bytes long: the decoder buffer ISO/IEC 11172-3 sets. Frames at 256 kbps (768 bytes) may reach back 192 bytes; the second frame does, the third reaches back 250, and a 320 kbps frame reaches back 10 where ISO allows none. Encspect's LAME test files show such frames, in CBR streams too, in releases from 3.20 to 4.0, and decoders accept them.
  - Alongside: [manifest](reservoir-iso-buffer.expected.json), [report](reservoir-iso-buffer.report.json), [decode golden](reservoir-iso-buffer.decode.json).
- [`reservoir-iso-buffer-mpeg2.mp3`](reservoir-iso-buffer-mpeg2.mp3): MPEG audio; origin not recorded.
  - MPEG-2 Layer III joint stereo at 22050 Hz and 128 kbps whose third frame reaches back 200 bytes, more than LAME's --strictly-enforce-ISO allows (a 160 kbps frame, 522 bytes). ISO/IEC 11172-3's buffer rule is only checked for MPEG-1, since its reading for ISO/IEC 13818-3 could not be confirmed, so there is no finding.
  - Alongside: [manifest](reservoir-iso-buffer-mpeg2.expected.json), [report](reservoir-iso-buffer-mpeg2.report.json), [decode golden](reservoir-iso-buffer-mpeg2.decode.json).
- [`reservoir-mpeg2-max.mp3`](reservoir-mpeg2-max.mp3): MPEG audio; origin not recorded.
  - MPEG-2 Layer III mono at 22050 Hz: frames without main data whose main_data_begin points back keep their data in the reservoir, then main_data_begin reaches its MPEG-2 maximum of 255.
  - Alongside: [manifest](reservoir-mpeg2-max.expected.json), [report](reservoir-mpeg2-max.report.json), [decode golden](reservoir-mpeg2-max.decode.json).
- [`reservoir-splice.mp3`](reservoir-splice.mp3): MPEG audio; origin not recorded.
  - The reservoir chain with frames 4 and 5 cut out: frame 6 points back 511 bytes, past the 332 free bytes after frame 3, into the main data of frames 2 and 3. Frames are missing, which nothing but the reservoir shows.
  - Alongside: [manifest](reservoir-splice.expected.json), [report](reservoir-splice.report.json), [decode golden](reservoir-splice.decode.json).
- [`reservoir-stream-change.mp3`](reservoir-stream-change.mp3): MPEG audio; origin not recorded.
  - Four frames at 44100 Hz, then frames at 48000 Hz whose first main_data_begin is 120: a new stream starts with an empty reservoir, so that main data begins before the stream.
  - Alongside: [manifest](reservoir-stream-change.expected.json), [report](reservoir-stream-change.report.json), [decode golden](reservoir-stream-change.decode.json).
- [`shine-traits.mp3`](shine-traits.mp3): MPEG audio; origin not recorded.
  - Twenty MPEG-1 frames whose main data fills each frame without the bit reservoir, short blocks, scalefactor scaling or ancillary data: Shine's traits in the fewest frames the analyzer guesses from.
  - Alongside: [manifest](shine-traits.expected.json), [report](shine-traits.report.json), [decode golden](shine-traits.decode.json).
- [`shine-traits-short.mp3`](shine-traits-short.mp3): MPEG audio; origin not recorded.
  - Nineteen frames with Shine's traits: too few to guess an encoder from.
  - Alongside: [manifest](shine-traits-short.expected.json), [report](shine-traits-short.report.json), [decode golden](shine-traits-short.decode.json).
- [`side-info-block-types.mp3`](side-info-block-types.mp3): MPEG audio; origin not recorded.
  - MPEG-1 Layer III joint stereo with CRC: start, short, mixed and stop blocks next to normal ones, subblock gains, and scfsi only on channels without short blocks. Frames with mid/side stereo give both channels the same block type; the others mix block types (libmad rejects both otherwise). The CRC covers the side information.
  - Alongside: [manifest](side-info-block-types.expected.json), [report](side-info-block-types.report.json), [decode golden](side-info-block-types.decode.json).
- [`side-info-invalid.mp3`](side-info-invalid.mp3): MPEG audio; origin not recorded.
  - MPEG-1 Layer III joint stereo with six broken frames between valid ones: big_values 300 (above 288), window switching with the reserved block type 0, the Huffman tables 4 and 14 that do not exist, scalefactors longer than part2_3_length, and two that libmad rejects: scfsi on a channel with short blocks, and mid/side stereo with different block types in the two channels. Frames stay frames; each problem is reported once.
  - Alongside: [manifest](side-info-invalid.expected.json), [report](side-info-invalid.report.json), [decode golden](side-info-invalid.decode.json).
- [`side-info-long-blocks.mp3`](side-info-long-blocks.mp3): MPEG audio; origin not recorded.
  - MPEG-1 Layer III stereo, long blocks only: every side-information field with values away from zero, scfsi in both channels, private bits, and no bit reservoir (main_data_begin 0).
  - Alongside: [manifest](side-info-long-blocks.expected.json), [report](side-info-long-blocks.report.json), [decode golden](side-info-long-blocks.decode.json).
- [`side-info-mono.mp3`](side-info-mono.mp3): MPEG audio; origin not recorded.
  - MPEG-1 Layer III mono at 48000 Hz: 17 bytes of side information, five private bits, one channel per granule.
  - Alongside: [manifest](side-info-mono.expected.json), [report](side-info-mono.report.json), [decode golden](side-info-mono.decode.json).
- [`side-info-mpeg2-intensity.mp3`](side-info-mpeg2-intensity.mp3): MPEG audio; origin not recorded.
  - MPEG-2 Layer III joint stereo at 22050 Hz with mid/side and intensity stereo: 9-bit scalefac_compress values from each scalefactor partition table, including the intensity stereo right channel, one granule per frame, and two private bits.
  - Alongside: [manifest](side-info-mpeg2-intensity.expected.json), [report](side-info-mpeg2-intensity.report.json), [decode golden](side-info-mpeg2-intensity.decode.json).
- [`side-info-mpeg25-mono.mp3`](side-info-mpeg25-mono.mp3): MPEG audio; origin not recorded.
  - MPEG-2.5 Layer III mono at 8000 Hz: 9 bytes of side information, one private bit, short and mixed blocks.
  - Alongside: [manifest](side-info-mpeg25-mono.expected.json), [report](side-info-mpeg25-mono.report.json), [decode golden](side-info-mpeg25-mono.decode.json).
