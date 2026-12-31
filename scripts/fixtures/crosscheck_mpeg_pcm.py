#!/usr/bin/env python3
"""Compares the PCM that Encspect's MPEG audio decoder delivers with minimp3's and FFmpeg's, by position
(docs/formats/mpeg-audio.md, "Decoding"; docs/design/lossy-decoders.md, "The PCM cross-checks"; docs/development.md, "MPEG audio decoding").

    crosscheck_mpeg_pcm.py [--pcmdump CMD] [--ffmpeg PATH] [--keep DIR] [FILE ...]

CMD runs a built tests/Encspect.PcmDump, for example "dotnet tests/Encspect.PcmDump/bin/Release/net11.0/Encspect.PcmDump.dll" (the default is that path
relative to the repository). With no FILE the script takes every MPEG audio fixture of tests/fixtures/mpeg-audio that its reference can decode as a whole (see EXPLAINED).

For each file:

- PcmDump writes the samples of the decoded stream (floats at full scale 1.0, interleaved) with the runs of positions they cover. Positions are untrimmed
  and count from the first audio frame: a Xing, Info or VBRI header frame holds no audio and is not a position.
- minimp3 (CC0, third_party/minimp3, built by minimp3_tool.py with -ffp-contract=off) decodes the file to floats with the same full scale. Its first frame is dropped
  where it is a VBR header frame, which minimp3 decodes as a frame of silence. A frame it skips (no main data, or damage) is zeros in the reference and its positions
  are left out of the comparison and listed.
- FFmpeg decodes the file to 32-bit floats as a second reference, with `-flags2 +skip_manual` so that it applies none of the encoder delay a LAME tag states.
  Its demuxer reads the VBR header frame itself, so the positions agree. A file FFmpeg decodes with another frame count than minimp3's is listed.
- compare_pcm.py compares by position within the bounds of the design (per channel the RMS of the difference at most 2^-15 / sqrt(12) of full scale, its
  largest magnitude at most 2^-14): the floats are compared as floats, nothing is rounded to 16 bits.
- Positions only one side has are listed: those the analyzer withheld after a gap or for missing main data, and those a reference conceals. A file whose
  reference differs for a reason listed in EXPLAINED is compared with that reference's frames left out; a file outside the bound for any other reason fails the run.

Exit status 0 where every bound holds, 1 where one fails, 2 for a usage error.
"""

import argparse
import hashlib
import json
import pathlib
import shlex
import subprocess
import sys
import tempfile

HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import mctoolamed_tool  # noqa: E402
import make_dcc_studio_fixtures  # noqa: E402
import minimp3_tool  # noqa: E402
import mpeg_audio_layers  # noqa: E402
import work_folder  # noqa: E402

ROOT = HERE.parents[1]
FIXTURES = ROOT / "tests" / "fixtures"
DEFAULT_PCMDUMP = "dotnet " + str(ROOT / "tests" / "Encspect.PcmDump" / "bin" / "Release" / "net11.0" / "Encspect.PcmDump.dll")

# Fixtures a reference decodes differently, by reference ("minimp3" or "ffmpeg"), with what is known. An entry is a pending item for the lead, not an explanation: the
# bound is not widened for it (docs/design/lossy-decoders.md, "The PCM cross-checks").
R1 = (
    "FFmpeg 6.1.1 alone differs, in a few granules of channel 0 (long blocks of plain stereo; up to 0.026 of full scale at its largest, on external-plugger-pro-cbr, granule 92: no big values and a part2_3_length of 2 bits in channel 0) and the tails into the next ones: the analyzer matches mpg123 1.32.5 (largest difference 8e-7), madplay 0.15.2b (1.4e-6) and minimp3 (3e-7), the ranges are FFMPEG_RANGES; the cause in FFmpeg is not known (black box)")
R2 = (
    "FFmpeg 6.1.1 and mpg123 1.32.5 agree with each other and differ from the analyzer by up to 0.0095 (madplay 0.15.2b 1.1e-6 and minimp3 3e-7 agree with the analyzer), in two ways. "
    "(1) In a frame of intensity stereo (MPEG-2 LSF) with mid/side stereo they take the largest value a position's slen can code as an ordinary intensity position (on intensity-mpeg2-largest-position.mp3 FFmpeg 6.1.1 does so for all three lengths, mpg123 1.32.5 for position 1 of slen 1 and 3 of slen 2 but not 7 of slen 3), where ISO/IEC 13818-3 "
    "2.4.3.2 (bullet 2) makes it the illegal position, whose band is decoded with the mid/side equations (left/right without mid/side stereo), as the analyzer does; the first differing granule "
    "of external-fhg-acm34-mpeg2 holds positions 15 and 1 (slen 4 and 1) in bands 11 to 16, above the intensity bound. "
    "(2) For the top band, which has no transmitted position (long band 21, short band 12 per window; Table B.2 says its scalefactor is not transmitted), they copy band 20's (11's) position, "
    "where the analyzer, as minimp3, uses the center position when band 20 (11) lies below the bound and band 20's otherwise; neither standard defines a position there. "
    "A scratch build of minimp3 with both changes (no illegal MPEG-2 position, the top band always copying) matches FFmpeg to 4.6e-5 and mpg123 to 2.7e-4 (FFmpeg's last two granules excluded), "
    "with either change alone it does not (acm34 against mpg123: 0.0049 with (1) alone, 0.0095 with (2) alone). The analyzer follows the standard where it speaks (1) and minimp3's choice where it does not (2)")

R3 = (
    "in the intensity stereo frames of a tone in the left channel the right channel codes no lines (scalefac_compress 90: slen 1, 1 and 3 over 7, 7 and 7 bands) and its positions are "
    "the largest value of their fields (1 in bands 0 to 13, 7 in band 14: the encoder's way to say that a band is not intensity coded; bands 15 to 19 hold the legal 3-bit position 6 and band 20 a position of 0 to 2, so only those six bands are intensity coded, with the right channel at 0.59 of the left in the bands of position 6), which ISO/IEC 13818-3 2.4.3.2 (bullet 2) makes the illegal "
    "position, a band decoded as left/right without mid/side stereo (the right channel stays silent) or with the mid/side equations. FFmpeg 6.1.1 and 8.0.1 and mpg123 1.32.5 take the "
    "largest value as an ordinary position and put the tone into the right channel (RMS 0.21 to 0.25 of full scale, the analyzer's 0.003 or less); madplay 0.15.2b (`madplay -S -d`) "
    "decodes the right channel as silent, as minimp3 and the analyzer do (within 0.52 of a 16-bit step outside the granules of the next entry), and the right channel "
    "of the kit's source music-44k-stereo.wav has an RMS of 0 from 8.6 to 9.2 s. Scratch builds of minimp3 that take the largest value as legal (FFmpeg) or as legal except in a 3-bit field "
    "(mpg123) match those decoders to 2^-14 of full scale outside the granules of the next entry")

R8 = (
    "minimp3 differs from the analyzer (and from FFmpeg 6.1.1 and mpg123 1.32.5, which agree with the analyzer to 3.4e-6) in every granule: the file is oxideav-mp3 0.1.4's mixed blocks at 8 kHz (MPEG-2.5), which it codes "
    "with six long bands (72 lines) and then the short bands from the fourth, and a window switch after the first two subbands (36 lines). minimp3's row for mixed blocks at 8 kHz covers 498 of the 576 lines "
    "(its long bands end at 48 lines, then short bands that start at 12 lines of each window), so it reorders and requantizes the lines past the first 72 differently. The analyzer's row was minimp3's until 0.5, "
    "when it was changed to the one above (docs/formats/mpeg-audio.md, \"Mixed blocks at 8 kHz\"); the encoder's input, reconstructed from the three decodes that agree, is the evidence (relative error 0.03 to 0.07, as for its long-only and short-only files); every granule of the two files differs, so the entries cover the whole file")

R4 = (
    "FFmpeg 6.1.1 differs from the analyzer (largest 0.09 of full scale, mostly in the right channel) in the granules of the ranges (FFMPEG_RANGES) of these joint stereo (intensity and mid/side stereo, MPEG-2) mp3PRO encodes of "
    "MusicMatch Jukebox 10's plug-in and Adobe Audition 3.0, the same split as R2: mpg123 equals FFmpeg's output (`-e f32`; 1.7e-5 with 1.32.5 on external-musicmatch10-mp3pro-44k-cbr64.mp3, 7.7e-6 with 1.33.3 on external-audition3-mp3pro-44k-cbr64.mp3), "
    "and madplay 0.15.2b (1.1e-4 and 1.6e-5 in 16 bits on those two files) and minimp3 (1.1e-6 on the Audition file) agree with the analyzer. Whether R2's two causes (the largest position of a field, the top band's position) are the ones in these frames was not traced, "
    "so the entry does not say that they are; the core stage is the analyzer's MPEG decoder, whose output the two references that agree with it confirm"
)
R5 = (
    "FFmpeg 6.1.1 differs from the analyzer (largest 0.125 of full scale) in the granules of the ranges (FFMPEG_RANGES) of a stream whose channel mode changes (mpeg-audio.channel-mode-changed); the cause in FFmpeg's handling was not traced")
R14 = (
    "FFmpeg differs from the analyzer (largest 0.28 of full scale) in the granules at the join of two encodes' frames (FFMPEG_RANGES), where a short block follows a long one with no start block between. The error is "
    "FFmpeg's at such a join: the decode of the joined file must be that of the first part followed by silence plus that of silence followed by the second part, which mpg123 1.33.3 and the analyzer hold and FFmpeg does not; "
    "mpg123 1.33.3 matches the analyzer to 1.1e-6 (ISO/IEC 11172-3 2.4.3.4.10 windows each block by its own type)")
R15 = (
    "minimp3 takes the long block's overlap for a short block's saved half where a short block follows a long one with no start block between, as at this join of two encodes' frames, "
    "where ISO/IEC 11172-3 2.4.3.4.10 windows it by the long block's own type, as the analyzer and mpg123 1.33.3 do (mpg123 matches the analyzer to 1.1e-6)")
R9 = (
    "the analyzer applies the de-emphasis the header's emphasis field names (docs/formats/mpeg-audio.md, \"Decoding\"), which {reference} does not: in Encspect's test files FFmpeg 8.0.1, mpg123 1.33.3, madplay and minimp3 "
    "each decode the none, 50/15 µs, CCITT J.17 and reserved streams of every set of emphasis/layer1-steps-* to bit-identical samples (a black-box observation), so the difference is the filter's response, "
    "up to the 10.5 dB of 50/15 µs and the 18.75 dB of CCITT J.17 at high frequencies; every frame that names a curve differs, so the entry covers the whole file; "
    "MpegDeEmphasisTests holds the analyzer's output to the filter applied to the output of the same stream's none version")


R10 = (
    "the analyzer applies the 50/15 µs de-emphasis the header of every frame names (docs/formats/mpeg-audio.md, \"Decoding\"), to each output channel, the LFE included; mctoolamed (a black box derived from the ISO reference software) applies none: "
    "it decodes the file to the same samples with the emphasis field of every frame's header cleared (the CRC-16 of each frame computed again), in every channel. Every frame differs, so the entry covers the whole file")


def emphasis_entry():
    return {"minimp3": R9.format(reference="minimp3"), "ffmpeg": R9.format(reference="FFmpeg")}


R11 = (
    "the analyzer decodes all 48 frames of the stream and withholds the first 480 samples after the 300 bytes of junk after the 21st frame (its synthesis state is reset there, docs/design/damaged-units.md); "
    "{reference} resynchronizes by dropping one frame next to the junk ({dropped}), and the script lays the frames it lists end to end, so its output from there sits one frame (384 samples) early against the analyzer's "
    "positions: shifted back by 384 samples, it equals its own decode of layer1-steps-44k-none{exact}. The entry covers the whole file")

R12 = (
    "the stream is stereo with 12 mono frames in the middle. The analyzer gives the mono frames at the level the frame's own samples give, in both channels (decision 13 of the design). "
    "FFmpeg 8.0.1's output is stereo, and its command-line conversion of the mono frames to two channels gives each 0.7071 of the mono signal (observed: -ac 2 on the mono layer1-steps-44k-none.mp1 gives exactly 0.7071 in each "
    "channel; the mono frames of this file equal the analyzer's times 0.7071). The right channel also differs by up to 0.065 of full scale in the first stereo frame after the mono ones, 3e-4 in the next and 1e-7 after: "
    "the analyzer keeps the synthesis of the right channel going from the mono signal it put out, and FFmpeg's right channel there is consistent with the history of the last stereo frame before the mono ones "
    "(an inference from its output, not from its source). The two agree to 1e-5 in the stereo frames before the mono ones; the entry covers the whole file")

R13 = (
    "FFmpeg differs from the analyzer in a stream whose channel mode changes every few frames (mpeg-audio.channel-mode-changed), the core of MP3+V here; observed only, and the cause was not traced. "
    "minimp3 gives no comparison, since its output changes its channel count; the entry covers the whole file")

R16 = (
    "the file's frames with the forbidden bit allocation 15 are read with no samples for it, as Xing's encoder writes them (docs/formats/mpeg-audio.md, Layer I audio data), and "
    "{reference} reads 16-bit samples, which leaves the rest of the frame's samples out of place. The fixture's source signal decides for the analyzer's reading; the entry covers "
    "the whole file")

EXPLAINED = {
    "external-xing-layer1.mp1": {"ffmpeg": R16.format(reference="FFmpeg"), "minimp3": R16.format(reference="minimp3")},
    "handbuilt-plusv-mixed-channels.mp3": {"ffmpeg": R13},
    "layer1-steps-32k-switch-none.mp1": {"ffmpeg": R12},
    "layer1-steps-32k-switch-j17.mp1": {"ffmpeg": R12 + "; " + R9.format(reference="FFmpeg")},
    "layer1-steps-44k-gap-none.mp1": {
        "minimp3": R11.format(reference="minimp3", dropped="it drops the last frame before the junk, so its output differs from the analyzer's from position 7680 on", exact=", from 512 samples after the shift on (its synthesis history fills first)"),
        "ffmpeg": R11.format(reference="FFmpeg", dropped="it drops the first frame after the junk (\"Header missing\")", exact=" exactly")},
    "external-lame-flags.mp3": emphasis_entry(),
    "external-philips-5-1-flags.mp2": {"mctoolamed": R10},
    "external-mctoolame-5-1-flags.mp2": {"mctoolamed": R10},
    **{name: emphasis_entry() for name in (
        "layer1-steps-44k-5015.mp1", "layer1-steps-44k-j17.mp1", "layer1-steps-44k-changes.mp1", "layer1-steps-16k-5015.mp1", "layer1-steps-16k-j17.mp1",
        "layer1-steps-32k-stereo-5015.mp1", "layer1-steps-44k-gap-j17.mp1", "layer1-steps-44k-crc-j17.mp1", "derived-lame-cbr128-no-info-5015.mp3", "derived-lame-mpeg25-mono-j17.mp3", "derived-twolame-192-stereo-5015.mp2")},
    "mc-3-1-crosstalk-decided.mp2": {"mctoolamed": "dyn_cross_mode 5 to 7, which 13818-3 2.5.2.15 forbids in 3/1, are in the fixture and read differently by the two decoders; the allowed modes of 3/1, 3/2, 3/0, 2/1 and the second stereo program agree within 1 LSB (see development.md, \"Multichannel extension\")"},
    "mc-3-1-crosstalk-side.mp2": {"mctoolamed": "forbidden dyn_cross_mode values (5 to 7) and the copy sources the text and the reference software read differently (13818-3 2.5.2.15, the base channel of a copy)"},
    "mc-3-1-crosstalk-flag.mp2": {"mctoolamed": "forbidden dyn_cross_mode values (5 to 7)"},
    "mc-3-1-crosstalk-flag-right.mp2": {"mctoolamed": "forbidden dyn_cross_mode values (5 to 7)"},
    "mc-2-2-crosstalk-side.mp2": {"mctoolamed": "2/2 with dynamic crosstalk written for the text's reading, which mctoolamed reads differently, and the forbidden dyn_cross_mode values 5 to 7"},
    "mc-2-2-crosstalk-flag.mp2": {"mctoolamed": "the forbidden dyn_cross_mode values 5 to 7 of 2/2"},
    "mc-forbidden-values.mp2": {"mctoolamed": "dyn_cross_mode 15 of 3/2 and a nonzero tc_allocation with dematrix_procedure 3, which 13818-3 2.5.2.15 forbids, are in the fixture and read differently by the two decoders (each alone, in every frame of a variant, differs; the valid lfe_allocation 15 and a scalefactor index of 63 agree)"},
    "mc-second-stereo-crosstalk.mp2": {"mctoolamed": "tc_allocation 3, which 13818-3 2.5.2.15 leaves unassigned in 3/0 + 2/0, is in the fixture"},
    "mc-center-reserved-second-stereo.mp2": {"mctoolamed": "the reserved center value 2 (13818-3 2.5.2.13: not defined), which the analyzer reads as no center"},
    "intensity-mpeg2-largest-position.mp3": {
        "ffmpeg": "FFmpeg 6.1.1 differs from the analyzer by 0.0196 of full scale (minimp3 and the analyzer agree): "
                  "it decodes the largest value a position's slen can code (1 of slen 1, 3 of slen 2, 7 of slen 3, in this MPEG-2 fixture) as an ordinary intensity position, where ISO/IEC 13818-3 2.4.3.2 (bullet 2) makes it "
                  "the illegal position, whose band is decoded with the mid/side equations; the right channel of the fixture is all zero, so every band is intensity coded. mpg123 1.32.5 (not a reference of this script) "
                  "does the same for slen 1 and 2 and follows the analyzer for slen 3. The analyzer and minimp3 follow the standard; every granule of the file differs, so the entry covers the whole file",
    },
    "mixed-block-transitions.mp3": {
        "minimp3": "minimp3 windows the overlap of the previous block with the window of the new block, where ISO/IEC 11172-3 2.4.3.4.10 windows it with the previous block's own. The two differ in the two lowest subbands where a mixed block (or a start or stop block with the mixed block flag) meets a block of another kind: a mixed block after a start block without the flag, a stop block after a mixed block, and a short block without the flag after a mixed block or after a start block with the flag. Every granule from the first transition on differs, so the entry covers the whole file",
        "ffmpeg": "FFmpeg 8.0.1 matches the analyzer to 4e-7 of full scale except in granules 26, 27, 31 and 32 (positions 14,976 to 16,127 and 17,856 to 19,007; largest difference 0.027), which hold a short block without the mixed block flag after a mixed block (granule 26) and after a start block with the flag (granule 31), and the granule after each. There the analyzer windows the previous block's long-window overlap with the long window (ISO/IEC 11172-3 2.4.3.4.10), and mpg123 1.33.3 (3.3e-7 of full scale over the whole file) and madplay 0.15.2b (within the quantization of its 16-bit output) agree with it, so FFmpeg is the one that differs (by 1 to 5 percent of the signal, 93 to 99.8 percent of it below 1,378 Hz); the comparison with FFmpeg leaves out those granules (FFMPEG_RANGES)",
    },
    # The mixed variants (mixed_variant) make granules of the source mixed blocks, so their data are read in other regions than they were coded for; they follow the block types of the source, so start and stop blocks
    # meet the mixed blocks. FFmpeg is their reference (it matches the analyzer to 1.2e-5 of full scale); minimp3 differs by the window of the overlap at those transitions (the entry of mixed-block-transitions.mp3) and,
    # where a count1 quadruple's sign bits cross part2_3_length, reads them from beyond it where the analyzer drops the quadruple (see derived-nero-rom-mp3pro-cbr64-count1-signs-past-part2-3-length.mp3).
    "mixed-external-helix-r11-mono.mp3": {
        "minimp3": "minimp3 windows the overlap of the previous block with the window of the new block, where ISO/IEC 11172-3 2.4.3.4.10 windows it with the previous block's own. The two differ in the two lowest subbands where a mixed block (or a start or stop block with the mixed block flag) meets a block of another kind: a mixed block after a start block without the flag, a stop block after a mixed block, and a short block without the flag after a mixed block or after a start block with the flag. It also differs in the granules of a count1 quadruple that crosses part2_3_length; the whole file is covered",
        "ffmpeg": "FFmpeg differs from the analyzer by 0.25 of full scale in granules 4 and 5 (positions 2,304 to 3,455), 99.9 percent of it at 2.5 to 3.5 kHz, and by at most 1.2e-5 elsewhere. The variant makes the granule at the frame at 0xD8 (granule 3) a mixed block whose data were coded for a plain short block, so its Huffman values run past part2_3_length (the analyzer reports mpeg-audio.huffman-overrun at 0xD8) and decoders read what lies past it differently (minimp3 differs from both there too); granule 5 holds the synthesis tail of granule 4; the comparison with FFmpeg leaves out these positions (FFMPEG_RANGES)",
    },
    "mixed-external-blade-stereo.mp3": {"minimp3": "minimp3 windows the overlap of the previous block with the window of the new block, where ISO/IEC 11172-3 2.4.3.4.10 windows it with the previous block's own. The two differ in the two lowest subbands where a mixed block (or a start or stop block with the mixed block flag) meets a block of another kind: a mixed block after a start block without the flag, a stop block after a mixed block, and a short block without the flag after a mixed block or after a start block with the flag. FFmpeg matches the analyzer to 2.9e-6"},
    "mixed-external-fhg-music-cbr.mp3": {"minimp3": "minimp3 windows the overlap of the previous block with the window of the new block, where ISO/IEC 11172-3 2.4.3.4.10 windows it with the previous block's own. The two differ in the two lowest subbands where a mixed block (or a start or stop block with the mixed block flag) meets a block of another kind: a mixed block after a start block without the flag, a stop block after a mixed block, and a short block without the flag after a mixed block or after a start block with the flag. It also differs in the granules of a count1 quadruple that crosses part2_3_length; the whole file is covered. FFmpeg matches the analyzer to 1.2e-5"},
    "mixed-external-fhg-mono-cbr.mp3": {"minimp3": "minimp3 windows the overlap of the previous block with the window of the new block, where ISO/IEC 11172-3 2.4.3.4.10 windows it with the previous block's own. The two differ in the two lowest subbands where a mixed block (or a start or stop block with the mixed block flag) meets a block of another kind: a mixed block after a start block without the flag, a stop block after a mixed block, and a short block without the flag after a mixed block or after a start block with the flag. FFmpeg matches the analyzer to 2.5e-6"},
    "intensity-mixed-windows.mp3": {
        "minimp3": "minimp3 (as of commit ea99364f) takes one intensity stereo bound for the three windows of a mixed block, where ISO/IEC 13818-3 2.4.3.2 (bullet 3) finds each window's bound individually; "
                   "its output differs from the analyzer's by 0.031 of full scale, and FFmpeg 6.1.1 (8.9e-8), mpg123 1.32.5 (3.7e-8) and madplay 0.15.2b (4.1e-7) match the analyzer; "
                   "a scratch build of minimp3 that takes the bound of each window (the long bands the highest of the three) is bit-identical to the analyzer's output; every granule of the file's two frames differs, so the entry covers the whole file"
    },
    "intensity-mixed-windows-mpeg2.mp3": {
        "minimp3": "the same cause in an MPEG-2 frame (0.058 of full scale): FFmpeg 6.1.1 (2.2e-7) and madplay 0.15.2b (4.4e-7) match the analyzer; mpg123 1.32.5 differs (0.023) for another reason, listed in docs/formats/mpeg-audio.md (it applies position 0 to short band 11 of windows 1 and 2 of an MPEG-2 mixed block); every granule of the file's four frames differs, so the entry covers the whole file",
    },
    "external-oxideav-mixed-8k.mp3": {"minimp3": R8},
    "external-oxideav-mixed-8k-clicks.mp3": {"minimp3": R8},
    "mixed-region-boundary-mpeg2.mp3": {"ffmpeg": "the file's region 1 starts at line 48 (Huffman table 1 below it, table 2 above); FFmpeg 6.1.1 starts it at line 36 (as mpg123 1.32.5 does), so it reads the pairs between the two lines with the wrong table and loses its place (largest difference 0.0127 of full scale); minimp3 and the analyzer start it at 48 (docs/formats/mpeg-audio.md, \"Mixed blocks and region 1\"); every granule of the file differs, so the entry covers the whole file"},
    "mixed-region-boundary-mpeg25.mp3": {"minimp3": "the file's region 1 starts at line 96 (Huffman table 1 below it, table 2 above); minimp3 starts it at line 64 (as libmad does), so it reads the pairs between the two lines with the wrong table and loses its place; the analyzer's start is 96, which follows its band row (docs/formats/mpeg-audio.md, \"Mixed blocks and region 1\"), not a start that any decoder probed uses",
                                         "ffmpeg": "FFmpeg 6.1.1 starts region 1 at line 72 and so differs from the analyzer (largest 0.0151 of full scale); mpg123 starts it at line 108; every granule of the file differs from both references, so the entries cover the whole file"},
    "derived-musicmatch10-mp3pro-44k-cbr64-border-mismatches.mp3": {"ffmpeg": R4},
    "derived-musicmatch10-mp3pro-44k-cbr64-crossover-above-band-32.mp3": {"ffmpeg": R4},
    "derived-musicmatch10-mp3pro-44k-cbr64-continuity-clear-then-no-element.mp3": {"ffmpeg": R4},
    "derived-musicmatch10-mp3pro-44k-cbr64-two-border-mismatches.mp3": {"ffmpeg": R4},
    "external-musicmatch10-mp3pro-44k-cbr40.mp3": {"ffmpeg": R4},
    "external-audition3-mp3pro-44k-cbr64.mp3": {"ffmpeg": R4},
    "external-audition3-mp3pro-44k-cbr64-legacy.mp3": {"ffmpeg": R4},
    "external-musicmatch10-mp3pro-44k-cbr64.mp3": {"ffmpeg": R4},
    "external-musicmatch10-mp3pro-44k-cbr96.mp3": {"ffmpeg": R4},
    "external-musicmatch10-mp3pro-44k-vbr-q25.mp3": {"ffmpeg": R4},
    "external-musicmatch10-mp3pro-48k-cbr64.mp3": {"ffmpeg": R4},
    "external-musicmatch10-mp3pro-48k-vbr-q50.mp3": {"ffmpeg": R4},
    "derived-nero-rom-mp3pro-cbr64-stereo-after-mono.mp3": {
        "ffmpeg": "the stream turns from mono to stereo at frame 24 and the analyzer keeps its one channel, averaging the two (docs/design/lossy-decoders.md, decision 13); FFmpeg 6.1.1 outputs one channel as well and, "
                  "in the granules of the ranges (FFMPEG_RANGES: frames 24 and 25 and from frame 45 on, the frames between hold silence), adds the two channels with 1/sqrt(2) each instead: from frame 25 on its output "
                  "is the square root of 2 times the analyzer's to a largest difference of 5e-7 (in frame 103, the loudest), and frame 24, whose output also holds the overlap of the last mono block, differs by 0.004"
    },
    "derived-nero-rom-mp3pro-cbr64-element-type-changed.mp3": {"ffmpeg": R5},
    "derived-nero-rom-mp3pro-cbr64-channels-changed.mp3": {"ffmpeg": R5},
    "mp3pro-then-mp3v.mp3": {"ffmpeg": R14, "minimp3": R15},
    "surround-then-mp3v.mp3": {"ffmpeg": R14, "minimp3": R15},
    "mp3pro-100-then-mp3v.mp3": {"ffmpeg": R14, "minimp3": R15},
    "mp3pro-short-then-mp3v.mp3": {"ffmpeg": R14, "minimp3": R15},
    "mp3v-mono-core-then-mp3pro.mp3": {"ffmpeg": "the stream turns from mono to stereo at frame 60 and the analyzer keeps its one channel, averaging the two (docs/design/lossy-decoders.md, decision 13); FFmpeg outputs one channel as well and, "
                                                 "from there on (FFMPEG_RANGES), adds the two channels with 1/sqrt(2) each instead: its output is the square root of 2 times the analyzer's to a difference below 1e-6"},
    "external-plugger-pro-cbr.mp3": {"ffmpeg": R1},
    "external-plugger-cbr.mp3": {"ffmpeg": R1},
    "external-plugger-original.mp3": {"ffmpeg": R1},
    "external-plugger-48k.mp3": {"ffmpeg": R1},
    "external-8hz-flags.mp3": {"ffmpeg": R1},
    "external-fhg-acm19-mpeg2.mp3": {"ffmpeg": R2},
    "external-fhg-acm34-mpeg2.mp3": {"ffmpeg": R2},
    "external-nero-rom-mp3pro-cbr64.mp3": {
        "ffmpeg": "in the granules 327 to 354 (positions 188,352 to 204,479) " + R3 + ". The comparison with FFmpeg leaves those positions out (FFMPEG_RANGES)"
    },
    "derived-nero-rom-mp3pro-cbr64-count1-signs-past-part2-3-length.mp3": {
        "ffmpeg": "the granules 327 to 354 of the Nero file it is derived from, as listed for external-nero-rom-mp3pro-cbr64.mp3: " + R3 + ". The comparison with FFmpeg leaves those positions out "
                  "(FFMPEG_RANGES) and agrees in granules 300 to 302, where the quadruple is",
        "minimp3": "in the granules 300 to 302 (positions 172,800 to 174,528; MINIMP3_RANGES) minimp3 differs from the analyzer by 0.034 of full scale (channel 1; FFmpeg 6.1.1 and libmad (madplay "
                   "0.15.2b, within 0.52 of a 16-bit step) agree with the analyzer): the last count1 quadruple of the second channel of frame 300 has its code word inside part2_3_length and "
                   "2 of its 3 sign bits beyond it; ISO/IEC 11172-3 2.4.2.7 ends the granule's Huffman data at part2_3_length and 2.4.3.4.6 (count1 region) says nothing of a quadruple that crosses "
                   "it. minimp3 checks the end of the code word only and reads the sign bits from beyond the granule; the analyzer drops the quadruple, and so do the outputs of FFmpeg 6.1.1 and "
                   "libmad on this file (a scratch build of minimp3 that drops it is bit-identical to FFmpeg's output there). The output of mpg123 1.32.5 (not a reference of this script) "
                   "matches a scratch build of minimp3 that keeps the values whose sign bit lies inside",
    },
    "external-nero-rom-mp3pro-vbr-low.mp3": {
        "ffmpeg": "the same difference in the granules 327 to 355 (positions 188,352 to 205,055), where the right channel again has scalefac_compress 90 and the largest values of its fields as positions (see "
                  "external-nero-rom-mp3pro-cbr64.mp3), and in the granules 233 and "
                  "234 (positions 134,208 to 135,360; intensity stereo, MPEG-2) a largest difference of 1.2e-4 of full scale in 18 and 24 samples above the bound. The comparison "
                  "with FFmpeg leaves those positions out (FFMPEG_RANGES); observed with the same file, madplay 0.15.2b decodes the first as the analyzer does"
    },
    "external-xing-mpeg2.mp3": {
        "ffmpeg": "the references disagree: in the granules of frames 61 to 64 of this tompg file (MPEG-2 joint stereo, intensity and mid/side stereo, a transient after near silence) the largest "
                  "differences are 0.0236 of full scale between minimp3 and FFmpeg 6.1.1 (mp3float and mp3 agree to 3e-5), 0.0221 between minimp3 and mpg123 1.32.5 and 0.0174 between FFmpeg and "
                  "mpg123; the analyzer keeps minimp3, the reference it follows operation by operation; the comparison with FFmpeg leaves out positions 35,136 to 37,439 (FFMPEG_RANGES)"
    },
    "external-lame357w-vbr.mp3": {
        "minimp3": "in one granule (frame 42, granule 0, side channel: big_values 1, a count1 region of 144 quadruples) the last quadruple starts at line 574 and does not fit in the 576 lines; "
                   "minimp3 decodes its first two values (lines 574 and 575, both nonzero here), and the analyzer, libmad, mpg123 and FFmpeg do not: 0.0084 of full scale near 22 kHz. A minimp3 "
                   "changed to stop before a quadruple that does not fit equals the analyzer's output (docs/development.md, MPEG audio decoding); the comparison leaves out positions 48,384 to 50,111 (MINIMP3_RANGES: the granule and the two after it that its overlap and reservoir reach)"
    },
    "side-info-mono.mp3": {
        "minimp3": "the private bits of this hand-built mono stream are set, and minimp3 reads them as scfsi bits that its decoder uses; the analyzer reads the side info as the specification lays it out; the comparison leaves out positions 0 to 1,727 (MINIMP3_RANGES)"
    },
    "side-info-long-blocks.mp3": {
        "minimp3": "the private bits of this hand-built stereo stream are 111, which minimp3 reads as scfsi bits of the first granule (as in side-info-mono.mp3): it takes the scalefactors of "
                   "the second channel's first granule from the previous values and reads 6 bits of them instead of 41, so its Huffman data start 35 bits earlier than the specification places them; the comparison leaves out the last granule (positions 4,032 to 4,607, MINIMP3_RANGES)"
    },
    "derived-nero-rom-mp3pro-cbr64-frame-dropped.mp3": {
        "minimp3": "in the last 336 samples before the dropped frame (positions 23,280 to 23,615; MINIMP3_RANGES) minimp3 differs from the analyzer by 0.000201 of full scale at most (RMS 6.9e-6): frame 40 decodes bits that are not its own "
                   "(count1 table A, about 600 bits of count1 data), and a count1 quadruple whose sign bits cross part2_3_length is read by minimp3 and dropped by the analyzer, as for "
                   "derived-nero-rom-mp3pro-cbr64-count1-signs-past-part2-3-length.mp3 (a scratch build of minimp3 that stops the loop before such a quadruple equals the analyzer to 1e-8 there and before it); frame 40 is lost in the band replication "
                   "decode anyway, so nothing of it is measured. Frame 41's main data are not available (its pointer reaches back past the reservoir): minimp3 skips it too, and the analyzer withholds positions 23,616 to 25,247 "
                   "(ONLY_IN_MINIMP3; the script fills the 576 positions of the skipped frame with zeros); the comparison leaves out positions 23,040 to 23,615",
    },
    "reservoir-across-gap.mp3": {
        "ffmpeg": "after the 40 bytes of junk (less than a frame) the analyzer withholds 1,056 samples and decodes the frames whose main data reach back across the junk from the bytes before it; "
                  "minimp3 lists no frame before the junk (its first sync search does not take the four frames before it) and starts after it with an empty reservoir, outputting nothing for the two frames that reach back, and libmad (madplay 0.15.2b: \"lost synchronization\") skips those two frames too, so both agree with the analyzer exactly from the next one on; "
                  "FFmpeg keeps the reservoir and outputs those frames, and differs from the analyzer in positions that both output (largest 11.4 of full scale, positions 5,824 to 7,356); the cause is not established; the comparison with FFmpeg leaves out positions 5,760 to 7,487 (FFMPEG_RANGES)"
    },
}

MAGICS = (b"Xing", b"Info", b"VBRI")


# Fixtures that make mixed blocks, which no encoder writes: the short granules of these files with mixed_block_flag set (ISO/IEC 11172-3 2.4.2.7), one for each MPEG-1
# sample rate row of the band tables, written next to the dumps. minimp3 and the analyzer must agree on them.
MIXED_SOURCES = ["external-helix-r11-mono.mp3", "external-blade-stereo.mp3", "external-fhg-music-cbr.mp3", "external-fhg-mono-cbr.mp3"]


def mixed_variant(source, directory, binary):
    """Writes the source with mixed_block_flag set on every short granule of an MPEG-1 Layer III file; returns the path, or None where the file has none."""
    data = bytearray(source.read_bytes())
    frames = minimp3_tool.decode_pcm(binary, source, directory / "mixed-probe.f32")
    changed = 0
    for frame in frames:
        base = frame["offset"]
        header = data[base:base + 4]
        if frame["layer"] != 3 or (header[1] >> 3) & 3 != 3:
            continue
        channels = 1 if (header[3] >> 6) == 3 else 2
        start = (4 + (0 if header[1] & 1 else 2)) * 8 + 9 + (5 if channels == 1 else 3) + 4 * channels
        for index in range(2 * channels):
            at = start + index * 59 + 33
            bit = lambda n: (data[base + (at + n) // 8] >> (7 - (at + n) % 8)) & 1
            if bit(0) and (bit(1) << 1 | bit(2)) == 2:
                data[base + (at + 3) // 8] |= 0x80 >> ((at + 3) % 8)
                changed += 1
    if not changed:
        return None
    target = directory / ("mixed-" + source.name)
    target.write_bytes(data)
    return target


# The files of several decoded streams (a change of stream in the file): the comparison takes the positions of one stream, so they are not compared. A file that has several streams
# and is not listed, or a listed one that has one, fails the run.
MULTIPLE_STREAMS = (
    "cut-frame-stream-change.mp3", "free-format-to-fixed.mp3", "layer-change.mp3", "ancillary-streams-apart.mp3", "mp3pro-then-mpeg1.mp3", "ofl-in-each-stream.mp3", "reservoir-free-to-fixed.mp3",
    "reservoir-stream-change.mp3", "sample-rate-change.mp3", "sample-rate-change-statistics.mp3", "zero-bytes-before-stream-change.mp3", "stream-change-after-gap.mp3", "streams-limited.mp3", "lame-after-joined-frames.mp3",
    "lame-before-joined-frames.mp3",
)

# The files that decode no stream (no chain of frames, so nothing is decoded and there is nothing to compare). A listed file that decodes one, and an unlisted file that decodes none, fails the run.
NO_STREAM = (
    "no-frames.mp3", "free-format-period-4.mp3", "free-format-weak-chain.mp3", "free-format-weak-chain-layer2.mp3", "protected-weak-chain.mp3", "unprotected-weak-chain-layer1.mp1", "unprotected-weak-chain-layer2.mp2",
    "unprotected-weak-chain-layer3.mp3", "lone-frame-overflow.mp1", "lone-frames-forbidden-allocation.mp1",
    "lone-frame-invalid-side-info.mp3", "scalefactor-overflow.mp2", "mpeg1-layer1-allocation-overflow.mp1", "mpeg1-layer1-overflow.mp1",
)

# The files minimp3 gives no comparable output for (it lists no decoded frame or changes its channel count), each with the reason. A listed file that minimp3 decodes, and an unlisted
# file it does not, fails the run.
MINIMP3_NOTHING = {
    "handbuilt-plusv-mixed-channels.mp3": "the stream changes between stereo and mono, and minimp3's output changes its channel count",
    "handbuilt-plusv-mono-to-stereo.mp3": "the stream changes from mono to stereo, and minimp3's output changes its channel count",
    "mp3v-mono-core-then-mp3pro.mp3": "the stream changes from mono to stereo, and minimp3's output changes its channel count",
    "elements-missing.mp3": "one mono frame stands among the stereo ones, and minimp3's output changes its channel count",
    "layer1-steps-32k-switch-none.mp1": "observed (minimp3 as pinned): its decode of this stereo stream with mono frames in the middle does not keep the analyzer's two channels (the script reads no single channel count from it)",
    "layer1-steps-32k-switch-j17.mp1": "observed (minimp3 as pinned): its decode of this stereo stream with mono frames in the middle does not keep the analyzer's two channels (the script reads no single channel count from it)",
    "zero-bytes-after-every-frame.mp3": "observed (minimp3 as pinned): it lists no decoded frame of frames with a zero byte after each",
    "zero-bytes-between-frames.mp3": "observed (minimp3 as pinned): it lists no decoded frame of frames with zero bytes between them",
    "free-format-48000.mp2": "observed (minimp3 as pinned): it lists no decoded frame of this free-format Layer II stream",
    "free-format-undefined-scalefactor.mp2": "observed (minimp3 as pinned): it lists no decoded frame of this free-format Layer II stream",
    "free-format-zero-bytes.mp2": "observed (minimp3 as pinned): it lists no decoded frame of this free-format Layer II stream",
    "free-format-mode-switching.mp2": "observed (minimp3 as pinned): it lists no decoded frame of this free-format Layer II stream",
    "channel-mode-change.mp3": "the stream changes from stereo to mono, and minimp3's output changes its channel count",
    "concatenated-files.mp3": "observed (minimp3 as pinned): it lists one skipped region as long as the file and no decoded frame; the tags between the two streams are away from the frames",
    "lone-frame-after-junk.mp3": "observed: minimp3 lists no frame of a single frame without a chain after junk",
    "tagged-stream.mp3": "observed: minimp3 lists one skipped region as long as the file and no decoded frame, with an ID3v2 tag, an APEv2 tag and an ID3v1 tag around the frames",
    "trailing-garbage.mp3": "observed: minimp3 lists one skipped region as long as the file and no decoded frame, with 50 bytes that are neither a frame nor a tag after the frames",
    "derived-nero-rom-mp3pro-cbr64-stereo-after-mono.mp3": "the stream changes between stereo and mono, and minimp3's output changes its channel count",
    "derived-nero-rom-mp3pro-cbr64-element-type-changed.mp3": "the stream changes between stereo and mono, and minimp3's output changes its channel count",
    "derived-nero-rom-mp3pro-cbr64-channels-changed.mp3": "the stream changes between stereo and mono, and minimp3's output changes its channel count",
    "mpeg25-layer2-mono.mp2": "MPEG 2.5 is defined for Layer III only, and minimp3 takes no Layer II frame of it",
}

# The files FFmpeg decodes nothing of (it exits with an error or writes no sample), each with the reason. A listed file it decodes, and an unlisted file it does not, fails the run.
FFMPEG_NOTHING = {
    **{name: "FFmpeg does not read free format (docs/development.md, the mpg123 frame counts of free-format streams)" for name in (
        "external-lame-free-format-640.mp3", "external-lame-free-format-tag.mp3", "external-twolame-free-format-32k.mp2", "external-twolame-free-format-32k-crc.mp2", "external-twolame-free-format-44k.mp2", "external-twolame-free-format-44k-crc.mp2", "external-twolame-free-format-48k.mp2", "external-twolame-free-format-48k-crc.mp2",
        "external-lame-free-format.mp3", "free-format-length-change.mp3", "free-format-no-main-data.mp3",
        "mpeg1-layer3-free-format.mp3", "mpeg2-layer3-free-format.mp3", "mpeg25-layer3-free-format.mp3", "free-format-statistics.mp3", "free-format-44100-crc-mismatch.mp2",
        "free-format-44100.mp2", "free-format-48000.mp2", "free-format-mode-switching.mp2", "free-format-zero-bytes.mp2", "free-format-undefined-scalefactor.mp2", "mpeg1-layer1-free-format-padded.mp1", "mpeg1-layer1-free-format.mp1")},
    "lone-frame-after-junk.mp3": "FFmpeg takes no frame of a single frame without a chain after junk",
    "zero-bytes-after-every-frame.mp3": "ffprobe 8.0.1 lists no stream of it",
}

# The fixtures the default run leaves out, each with the reason; a name that is no fixture, or a fixture that is left out unlisted, fails the run.
NOT_COMPARED = {
    "ape-encoder-lavc.mp3": "a tag fixture of eight frames, written for the encoder claims of the tag parsers: its audio is no decoder test",
    "id3v22-tss-names-encoder.mp3": "a tag fixture of eight frames, written for the encoder claims of the tag parsers: its audio is no decoder test",
    "id3v24-tsse-ffmpeg.mp3": "a tag fixture of eight frames, written for the encoder claims of the tag parsers: its audio is no decoder test",
}


def default_files():
    every = sorted(FIXTURES.glob("mpeg-audio/**/*.mp3")) + sorted(FIXTURES.glob("mpeg-audio/**/*.mp2")) + sorted(FIXTURES.glob("mpeg-audio/**/*.mp1")) + sorted(FIXTURES.glob("dcc-studio/external-*.mpp"))
    unknown = sorted(set(NOT_COMPARED) - {p.name for p in every})
    if unknown:
        raise SystemExit(f"NOT_COMPARED names no fixture: {', '.join(unknown)}")
    return [p for p in every if p.name not in NOT_COMPARED]


def unpacked(path, work):
    """A DCC-Studio .mpp as the Layer I stream its frames make (the rate field and the records' filling left out), for the references, which read no .mpp; written into work."""
    data = path.read_bytes()
    out = work / (path.stem + ".mp1")
    out.write_bytes(b"".join(data[offset : offset + length] for offset, length in make_dcc_studio_fixtures.frames(data)))
    return out


def mpg123_reference(path):
    """mpg123's floats of a stream without a VBR header frame, which it decodes from the first frame on."""
    return subprocess.run(["mpg123", "-q", "--no-gapless", "-e", "f32", "-s", str(path)], capture_output=True, check=True).stdout


def is_header_frame(data, offset, length):
    frame = data[offset:offset + min(length, 200)]
    return any(magic in frame for magic in MAGICS)


def is_generated_mixed(path):
    """The script's own mixed variants (mixed_variant), written to a temporary folder named mixed-*; the committed fixtures of mixed blocks (layer3/mixed-region-boundary-*) are not them."""
    return path.name.startswith("mixed-") and path.parent.name.startswith("mixed-")


def minimp3_reference(binary, path, work, frame_offsets=None):
    """(raw bytes of the floats at the analyzer's positions, channels, skipped position ranges), or None where minimp3 decodes nothing.

    frame_offsets are the byte offsets of the analyzer's frames (the PcmDump manifest's frameOffsets): a frame of minimp3's takes the position of the analyzer's frame at the same
    offset (the rank among its audio frames times the frame's samples), so where minimp3 skips frames before the analyzer's first, the outputs stay aligned; the frames after it
    follow one another as minimp3 lists them. A frame minimp3 lists that the analyzer has no frame at is left out, and the positions before the first frame placed are zeros and
    skipped. Without frame_offsets the frames are counted from the first listed one."""
    target = work / "minimp3.f32"
    frames = minimp3_tool.decode_pcm(binary, path, target)
    decoded = [f for f in frames if f["samples"]]
    if not decoded:
        return None
    data = path.read_bytes()
    raw = target.read_bytes()
    channels = decoded[0]["channels"]
    out = bytearray()
    skipped = []
    position = 0
    cursor = 0
    ranks = None
    if frame_offsets:
        audio = frame_offsets[1:] if frame_offsets and is_header_frame(data, frame_offsets[0], 200) else frame_offsets
        ranks = {offset: rank for rank, offset in enumerate(audio)}
    for number, frame in enumerate(frames):
        count = frame["samples"] * frame["channels"] * 4
        if ranks is not None and not out and not (number == 0 and frame["samples"] and is_header_frame(data, frame["offset"], frame["bytes"])):
            nominal = 384 if frame["layer"] == 1 else 576 if frame["layer"] == 3 and frame["hz"] < 32000 else 1152
            rank = ranks.get(frame["offset"])
            if rank is None:
                cursor += count
                continue
            if rank * nominal > position:
                out += bytes((rank * nominal - position) * channels * 4)
                skipped.append((position, rank * nominal))
                position = rank * nominal
        if number == 0 and frame["samples"] and is_header_frame(data, frame["offset"], frame["bytes"]):
            cursor += count
            continue
        if frame["samples"] and frame["channels"] != channels:
            return None
        if frame["samples"] == 0:
            # A frame minimp3 skips is zeros here, and its positions are left out of the comparison.
            nominal = 384 if frame["layer"] == 1 else 576 if frame["layer"] == 3 and frame["hz"] < 32000 else 1152
            if frame["channels"] == 0:
                continue
            out += bytes(nominal * channels * 4)
            skipped.append((position, position + nominal))
            position += nominal
            continue
        out += raw[cursor:cursor + count]
        cursor += count
        position += frame["samples"]
    if ranks is not None and not any(f["offset"] in ranks for f in decoded):
        return minimp3_reference(binary, path, work)  # none of minimp3's frames is one of the stream's (a file of several streams): counted from its first frame
    return bytes(out), channels, skipped, decoded[0]["layer"], decoded[0]["hz"]


# The positions of a file that the comparison with FFmpeg leaves out because FFmpeg differs there for a reason listed in EXPLAINED: [first, end), end exclusive. A difference
# outside them fails, so a change elsewhere in these files is not hidden by the listing, and a range that is not needed fails as stale.
FFMPEG_RANGES = {
    "mp3pro-then-mp3v.mp3": [[63360, 64512]],
    "surround-then-mp3v.mp3": [[23040, 24192]],
    "mp3pro-100-then-mp3v.mp3": [[57600, 58752]],
    "mp3pro-short-then-mp3v.mp3": [[11520, 12672]],
    "mp3v-mono-core-then-mp3pro.mp3": [[34560, 51840]],
    "mixed-block-transitions.mp3": [[14976, 16128], [17856, 19008]],
    "mixed-external-helix-r11-mono.mp3": [[2304, 3456]],
    "external-nero-rom-mp3pro-cbr64.mp3": [[188352, 204480]],
    "derived-nero-rom-mp3pro-cbr64-count1-signs-past-part2-3-length.mp3": [[188352, 204480]],
    "external-nero-rom-mp3pro-vbr-low.mp3": [[134208, 135360], [188352, 205056]],
    # Plugger+ 0.4 and 8hz-MP3 0.2b (old Wine encoders; Fraunhofer's l3codecp 3.4 file listed below is MPEG-2). Only FFmpeg differs from the analyzer on the MPEG-1 files, in 3 to 5 granules of channel 0 with tails into
    # the next ones (up to 0.026 of full scale): mpg123 1.32.5 (`mpg123 -e f32 --no-gapless`), madplay 0.15.2b and minimp3 all match the analyzer (largest difference 8e-7, 1.4e-6 and 3e-7),
    # FFmpeg 6.1.1 differs from all four. The first granules are the ones listed in the ranges; the granules where it begins hold long blocks of plain stereo (no intensity or
    # mid/side stereo, no mixed blocks), e.g. external-plugger-pro-cbr granule 92: channel 0 has no big values and a part2_3_length of 2 bits (count1 region only), channel 1 288 big values.
    # The two MPEG-2 files (l3codeca 1.9 and l3codecp 3.4, joint stereo with mid/side and intensity stereo together) differ for the two causes in R2; their ranges are the granules where they show.
    "derived-musicmatch10-mp3pro-44k-cbr64-border-mismatches.mp3": [[90432, 93888], [95040, 96768]],
    "derived-musicmatch10-mp3pro-44k-cbr64-crossover-above-band-32.mp3": [[90432, 93888], [95040, 96768]],
    "derived-musicmatch10-mp3pro-44k-cbr64-continuity-clear-then-no-element.mp3": [[90432, 93888], [95040, 96768]],
    "derived-musicmatch10-mp3pro-44k-cbr64-two-border-mismatches.mp3": [[90432, 93888], [95040, 96768]],
    "external-musicmatch10-mp3pro-44k-cbr40.mp3": [[1728, 3456], [89856, 93888], [95616, 99648], [101376, 104832], [105984, 110592], [111744, 112320]],
    "external-audition3-mp3pro-44k-cbr64.mp3": [[90432, 93888], [95040, 99648], [101376, 104832], [105984, 110592]],
    "external-audition3-mp3pro-44k-cbr64-legacy.mp3": [[90432, 93888], [95040, 99648], [101376, 104832], [105984, 110592]],
    "external-musicmatch10-mp3pro-44k-cbr64.mp3": [[90432, 93888], [95040, 99648], [101376, 104832], [105984, 110592], [111744, 112320]],
    "external-musicmatch10-mp3pro-44k-cbr96.mp3": [[90432, 93888], [95040, 99648], [101376, 104832], [105984, 110592], [111744, 112320]],
    "external-musicmatch10-mp3pro-44k-vbr-q25.mp3": [[90432, 93888], [95040, 99648], [101376, 104832], [105984, 110592], [111744, 112320]],
    "external-musicmatch10-mp3pro-48k-cbr64.mp3": [[98496, 101952], [103104, 108288], [110592, 114048], [115200, 120384], [121536, 122112]],
    "external-musicmatch10-mp3pro-48k-vbr-q50.mp3": [[98496, 101952], [103104, 108288], [110592, 114048], [115200, 120384]],
    "derived-nero-rom-mp3pro-cbr64-stereo-after-mono.mp3": [[13824, 14976], [25920, 59904]],
    "derived-nero-rom-mp3pro-cbr64-element-type-changed.mp3": [[46080, 48960], [52416, 54144]],
    "derived-nero-rom-mp3pro-cbr64-channels-changed.mp3": [[46080, 47232], [58176, 59904]],
    "external-plugger-pro-cbr.mp3": [[52992, 54720]],
    "external-plugger-cbr.mp3": [[43776, 45504], [70848, 71424]],
    "external-plugger-original.mp3": [[43776, 45504], [70848, 71424]],
    "external-plugger-48k.mp3": [[65664, 67392]],
    "external-8hz-flags.mp3": [[52992, 54720]],
    "external-fhg-acm19-mpeg2.mp3": [[1152, 1728], [36288, 37440]],
    "external-xing-mpeg2.mp3": [[35136, 37440]],
    "reservoir-across-gap.mp3": [[5760, 7488]],
    "external-fhg-acm34-mpeg2.mp3": [[0, 1728], [5760, 10944], [17856, 20736], [22464, 24192], [26496, 29376], [31680, 33408], [35712, 36864], [44928, 46080]],
}

# The positions of a file that the comparison with minimp3 leaves out because minimp3 differs there for a reason listed in EXPLAINED, as FFMPEG_RANGES does for FFmpeg.
MINIMP3_RANGES = {
    "external-lame357w-vbr.mp3": [[48384, 50112]],
    "side-info-long-blocks.mp3": [[4032, 4608]],
    "side-info-mono.mp3": [[0, 1728]],
    "derived-nero-rom-mp3pro-cbr64-count1-signs-past-part2-3-length.mp3": [[172800, 174528]],
    "derived-nero-rom-mp3pro-cbr64-frame-dropped.mp3": [[23040, 23616]],
}


# The positions only minimp3 outputs, which the analyzer does not, in the fixtures that have them: the frames it does not decode (a truncated or cut frame, a VBR header
# frame) and the output it withholds after a gap or an unavailable frame. Pinned, so that a change in what is withheld fails here, B2's return (nothing withheld after an
# unavailable frame) included; each span is also held to the rules: whole frames, then at most the withheld span (1,056 samples in Layer III, 480 in Layers I and II).
ONLY_IN_MINIMP3 = {
    # With the frames placed by byte offset (the plan's item 17), the frames minimp3 decodes where the analyzer withholds the output after a gap show: the one frame after the junk
    # (1,056 samples withheld) in each chain.
    # A stream behind bytes that are no frame's (junk, more than two zero bytes, junk between a VBR header frame and the audio): the analyzer withholds its first 1,056 samples,
    # since those bytes can be damaged first frames (docs/design/measured-bound.md).
    "false-chain-of-two.mp3": [[0, 1056]],
    "leading-junk.mp3": [[0, 1056]],
    "leading-zeros.mp3": [[0, 1056]],
    "info-junk-after.mp3": [[0, 1056]],
    "vbri-junk-after.mp3": [[0, 1056]],
    "xing-after-junk.mp3": [[0, 1056]],
    "xing-implausible-junk.mp3": [[0, 1056]],
    "xing-junk-after.mp3": [[0, 1056]],
    "xing-junk-starts-with-header.mp3": [[0, 1056]],
    "xing-other-stream-after.mp3": [[0, 1056]],
    "layer1-steps-44k-gap-none.mp1": [[8064, 8544]],
    "layer1-steps-44k-gap-j17.mp1": [[8064, 8544]],
    "sync-lost.mp3": [[5760, 6816]],
    "lame-after-gap.mp3": [[5760, 6816], [11520, 12672]],
    "lame-mid-stream-junk-after.mp3": [[5760, 6816], [11520, 12672]],
    "zero-bytes-between-chains.mp3": [[4608, 5664], [9216, 10272]],
    "damaged-bitrate.mp3": [[3456, 5664]],
    "external-nero-rom-mp3pro-vbr-low.mp3": [[221184, 222336]],
    "derived-nero-rom-mp3pro-cbr64-cut-mid-stream.mp3": [[0, 2208]],
    "derived-nero-rom-mp3pro-cbr64-frame-dropped.mp3": [[23616, 25248]],
    # The last frame (79, 576 samples) is cut after 100 of its 209 bytes: the analyzer does not decode a cut frame, minimp3 does.
    "derived-nero-rom-mp3pro-cbr64-damaged-frame-signature.mp3": [[45504, 46080]],
    "external-musicmatch10-mp3pro-48k-vbr-q50.mp3": [[120960, 122112]],
    "external-blade080-stereo.mp3": [[69120, 73632], [87552, 88704]],
    "external-blade082-stereo.mp3": [[87552, 88704]],
    "external-shine-joint.mp3": [[87552, 88704]],
    "external-shine-music.mp3": [[87552, 88704]],
    "main-data-overflow.mp3": [[2304, 4512]],
    "reservoir-across-gap.mp3": [[4608, 5664]],
    "reservoir-before-stream-later.mp3": [[1152, 3360]],
    "reservoir-cut-start.mp3": [[0, 2208]],
    "reservoir-splice.mp3": [[4608, 6816]],
    "side-info-invalid.mp3": [[1152, 3360], [3456, 5664]],
    "sync-inside-header.mp3": [[5760, 7968]],
    "truncated-last-frame.mp3": [[5760, 6912]],
    # external-fhg-surround-cbr.mp3 cut inside its last frame: the analyzer decodes whole frames only, as in truncated-last-frame.mp3.
    "element-cut.mp3": [[24192, 25344]],
    "lame-joined-other-version.mp3": [[11520, 12672]],
    "lame-mid-stream.mp3": [[11520, 12672]],
    "lame-truncated-last-frame.mp3": [[8064, 9216]],
    # Fraunhofer's MP3 SX converter puts an element into the header frame, and the next frames' main data begin behind it (mpeg-audio.main-data-in-vbr-header-frame),
    # as in main-data-in-header-frame.mp3.
    "external-mp3sx-fhg-vbr-vbri.mp3": [[0, 2208]],
    "external-mp3sx-lame-cbr192-info-gaps.mp3": [[0, 2208]],
    "external-mp3sx-lame-cbr128-levels.mp3": [[0, 2208]],
    "external-mp3sx-lame-v2-xing.mp3": [[0, 2208]],
    "main-data-before-header-frame.mp3": [[0, 2208]],
    "main-data-in-header-frame.mp3": [[0, 2208]],
    # The same with 100 bytes of junk between the header frame and the audio: the first frames' main data begins in the header frame's unused bytes, which are not audio main
    # data (the bit reservoir holds the frames' main data only; the header frame has none), so the analyzer withholds the frames that need them (as it does without the junk),
    # and minimp3 decodes them from the header frame's bytes, skipping the junk, as it does in main-data-in-header-frame.mp3.
    "main-data-in-header-frame-after-junk.mp3": [[0, 2208]],
    # LAME 3.20 to 3.70 (Rarewares' Windows builds) end every stream with a frame cut short (the finding mpeg-audio.frame-truncated, which each of these manifests lists):
    # the analyzer decodes whole frames only, as in truncated-last-frame.mp3, and minimp3 outputs the last frame's 1,152 samples.
    "external-lame320w-cbr.mp3": [[88704, 89856]],
    "external-lame320w-vbr.mp3": [[88704, 89856]],
    "external-lame334w-cbr.mp3": [[88704, 89856]],
    "external-lame357w-cbr.mp3": [[87552, 88704]],
    "external-lame357w-vbr.mp3": [[87552, 88704]],
    "external-lame370w-cbr.mp3": [[88704, 89856]],
    "external-lame370w-vbr.mp3": [[88704, 89856]],
    # derived from external-lame370w-cbr.mp3 with the copyright bit set in every frame, its frame cut short kept
    "derived-lame370-cbr-copyright.mp3": [[88704, 89856]],
    # Plugger+, 8hz-MP3, M3E and Fraunhofer's l3codeca 1.9 (through acmenc) end every one of their test files with a frame cut short (l3codecp 3.3 and 3.4's files end whole) (mpeg-audio.frame-truncated, which each manifest lists):
    # the analyzer decodes whole frames only, as ISO/IEC 11172-3 and 13818-3 define a frame by its length, and so do mpg123 and libmad (checked on external-plugger-cbr and
    # external-fhg-acm19-mono-16k with mpg123 1.32 and madplay 0.15.2b: 76 and 52 frames, the analyzer's samples); only minimp3 outputs the last frame's samples.
    "external-8hz-48k.mp3": [[95616, 96768]],
    "external-8hz-cbr.mp3": [[87552, 88704]],
    "external-8hz-flags.mp3": [[87552, 88704]],
    "external-8hz-mono.mp3": [[87552, 88704]],
    "external-fhg-acm19-mono-16k.mp3": [[29952, 30528]],
    "external-fhg-acm19-mpeg2.mp3": [[42624, 43200]],
    "external-m3e-48k.mp3": [[97920, 99072]],
    "external-m3e-cbr.mp3": [[24192, 25344]],
    "external-m3e-mono.mp3": [[91008, 92160]],
    "external-m3e-vbr.mp3": [[88704, 89856]],
    "external-m3e-vbr4.mp3": [[88704, 89856]],
    "external-plugger-48k.mp3": [[95616, 96768]],
    "external-plugger-cbr.mp3": [[87552, 88704]],
    "external-plugger-flags.mp3": [[21888, 23040]],
    "external-plugger-mono.mp3": [[87552, 88704]],
    "external-plugger-original.mp3": [[87552, 88704]],
    "external-plugger-pro-cbr.mp3": [[87552, 88704]],
    # MP3+V: the frames the analyzer withholds after a lost frame (1,056 samples), a frame cut by the end of the file (576), and, in lamepv.exe's 128 kbit/s file, the
    # frame whose main data overflow (mpeg-audio.main-data-overflow) with the gap after it (1,632).
    "handbuilt-plusv-lost-frame-576.mp3": [[2304, 3360]],
    "handbuilt-plusv-lost-frame-384.mp3": [[2304, 3360]],
    "handbuilt-plusv-cut-end.mp3": [[1728, 2304]],
    # The frame cut short in the middle of the stream, which minimp3 decodes, and the 1,056 samples the analyzer withholds after it.
    "handbuilt-plusv-cut-frame-384.mp3": [[1728, 3360]],
    "external-plusv-44k-stereo-cbr128.mp3": [[33984, 35616]],
}


def frame_samples(layer, hz):
    """Samples of a frame: 384 in Layer I, 1,152 in Layer II, and in Layer III 1,152 (MPEG-1) or 576 (MPEG-2 and 2.5, whose rates are below 32 kHz)."""
    return 384 if layer == 1 else 576 if layer == 3 and hz < 32000 else 1152


def position_problems(path, outcome, layer, hz):
    if is_generated_mixed(path):
        return []
    frame = frame_samples(layer, hz)
    withheld = 480 if layer in (1, 2) else 1056
    problems = []
    spans = outcome["notComparedOnlyInReference"]
    for first, end in spans:
        length = end - first
        if length % frame not in (0, withheld % frame) or length < min(frame, withheld):
            problems.append(f"minimp3 decodes {length} samples at {first} that the analyzer does not output: not whole frames of {frame} with or without {withheld} withheld")
    if spans != ONLY_IN_MINIMP3.get(path.name, []):
        problems.append(f"minimp3 decodes the positions {spans} that the analyzer does not output, expected {ONLY_IN_MINIMP3.get(path.name, [])}")
    return problems


def ffmpeg_reference(ffmpeg, path, layer):
    # The float decoder of the layer: FFmpeg's default decoders of Layers I and II are fixed-point and round to 16 bits.
    decoder = {1: "mp1float", 2: "mp2float", 3: "mp3float"}.get(layer)
    result = subprocess.run([ffmpeg, "-v", "error", "-nostdin", "-flags2", "+skip_manual", *(["-c:a", decoder] if decoder else []), "-i", str(path),
                             "-f", "f32le", "-acodec", "pcm_f32le", "-"], capture_output=True)
    if result.returncode != 0 or not result.stdout:
        return None
    return result.stdout


def note_emphasis_decode(decodes, reference, path, raw):
    "Records the decode of a stream of an emphasis set, keyed by the reference and the set's name without the field's label."
    stem, _, label = path.stem.rpartition("-")
    if path.parent.name == "emphasis" and stem.startswith("layer1-steps-") and label in ("none", "5015", "j17", "reserved"):
        decodes.setdefault((reference, stem), {})[path.name] = hashlib.sha256(raw).hexdigest()


def doubled(raw):
    "Mono float32 samples as two identical channels, interleaved."
    out = bytearray(2 * len(raw))
    for i in range(0, len(raw), 4):
        out[2 * i:2 * i + 4] = raw[i:i + 4]
        out[2 * i + 4:2 * i + 8] = raw[i:i + 4]
    return bytes(out)


def compare(manifest, reference, channels, label, extra=()):
    raw = manifest.parent / f"{label}.f32"
    raw.write_bytes(reference)
    output = subprocess.run([sys.executable, str(HERE / "compare_pcm.py"), str(manifest), "--reference", str(raw), "--reference-format", "float32",
                             "--reference-channels", str(channels), "--json", *extra], capture_output=True, text=True)
    if output.returncode == 2:
        return None, [f"{label}: {output.stderr.strip()}"]
    result = json.loads(output.stdout)
    problems = []
    if output.returncode != 0:
        worst = max(result["channels"], key=lambda c: c["max"])
        problems.append(f"{label}: outside the bound (largest {worst['max']:.3g}, RMS {worst['rms']:.3g})")
    return result, problems


def extension_of(path):
    """The extension bitstream a fixture's expected.json names as the stream's second file, or None."""
    expected = path.with_suffix(".expected.json")
    name = json.loads(expected.read_text()).get("companion") if expected.is_file() else None
    return path.parent / name if name and name.endswith(".ext") else None


def mctoolamed_reference(decoder, path, stream, extension=None):
    """The multichannel decoder's output (a black box derived from the ISO reference software) as one raw file of interleaved little-endian 16-bit samples in the analyzer's channel
    order, or None: the full-bandwidth channels in the order of its channel files, which the layout follows, then the LFE, which the analyzer holds for 96 samples (the decoder
    writes twelve a frame)."""
    channels, lfe = mctoolamed_tool.decode_pcm(decoder, path, extension)
    layout = stream["channelLayout"]
    wide = [c for speaker, c in zip((x for x in layout if x != "LFE"), channels)]
    if len(wide) != sum(1 for x in layout if x != "LFE") or ("LFE" in layout) != (lfe is not None):
        return None
    samples = stream["samples"]
    planes = [c[:2 * samples] for c in wide]
    if lfe is not None:
        planes.append(b"".join(lfe[i:i + 2] * 96 for i in range(0, len(lfe), 2))[:2 * samples])
    if any(len(p) != 2 * samples for p in planes):
        return None
    out = bytearray(2 * samples * len(planes))
    for c, plane in enumerate(planes):
        out[2 * c::2 * len(planes)] = plane[0::2]
        out[2 * c + 1::2 * len(planes)] = plane[1::2]
    return bytes(out)


# The positions of a multichannel file that the comparison with mctoolamed leaves out because it differs there for the reason in EXPLAINED: [first, end), end exclusive. A difference
# outside them fails, and a range that is not needed fails as stale. The other eight multichannel EXPLAINED files differ in every one of the six frames they hold (hand-built
# streams that are all forbidden or unassigned values), so their entries cover the whole file.
RANGE_UNIT = 576  # a granule of Layer III (the ranges of FFMPEG_RANGES and MINIMP3_RANGES start and end on one)
RANGE_UNIT_MC = 1152  # a frame of Layer II


def shrunk_ranges(spans, number, unit=RANGE_UNIT):
    """The range lists with the range `number` of `spans` shrunk by one unit at its start and at its end (the other ranges as they are), with the end they test. A range that is not tight
    fails the run: with it shrunk by a unit the comparison must still fail the bound, or the range is wider than the difference (a comparison with no position in both counts as within
    the bound)."""
    first, end = spans[number]
    others = [r for k, r in enumerate(spans) if k != number]
    return [([*others, [first + unit, end]] if first + unit < end else others, "first"), ([*others, [first, end - unit]] if first < end - unit else others, "last")]


MCTOOLAMED_RANGES = {
    "mc-forbidden-values.mp2": [[1152, 3456]],
}


# Streams that announce an extension bitstream, decoded in full since every frame's multichannel data fits its base frame, and for which mctoolamed writes other channels, so nothing
# compares their additional channels. An entry whose comparison mctoolamed can run fails as stale.
MCTOOLAMED_NOTHING = {
    "mc-in-extension.mp2": "two frames continue their side information in an extension bitstream that is not there; mctoolamed writes other channels",
    "mc-ancillary-overflow.mp2": "one frame's data cannot be placed without the extension bitstream; mctoolamed writes other channels",
    "built-multilingual.mp2": "mctoolamed writes four of the six frames' channels, stopping at the crafted multilingual data",
    "built-multilingual-layer3.mp2": "mctoolamed writes no channel file for a stream whose header states multilingual channels in Layer III",
    "built-front-cut.mp2": "the extension bitstream cannot be paired after the cut front, and mctoolamed pairs it from the first frame",
    "mc-extension-header.mp2": "no extension file",
}


def compare_multichannel(manifest, stream, reference, ranges=()):
    raw = manifest.parent / "mctoolamed.s16"
    raw.write_bytes(reference)
    output = subprocess.run([sys.executable, str(HERE / "compare_pcm.py"), str(manifest), "--reference", str(raw), "--reference-format", "int16",
                             "--reference-channels", str(stream["channels"]), "--json", *[a for first, end in ranges for a in ("--exclude", f"{first}:{end}")]], capture_output=True, text=True)
    if output.returncode == 2:
        return [f"mctoolamed: {output.stderr.strip()}"]
    result = json.loads(output.stdout)
    if output.returncode != 0:
        worst = max(result["channels"], key=lambda c: c["max"])
        return [f"mctoolamed: outside the bound (largest {worst['max']:.3g} {result['unit']}, RMS {worst['rms']:.3g} {result['unit']})"]
    return []


def compare_multilingual(manifest, index, stream, reference):
    """The multilingual channels, a stream of their own, against the file mctoolamed writes them to."""
    raw = manifest.parent / "multilingual.s16"
    raw.write_bytes(reference[:2 * stream["channels"] * stream["samples"]])
    output = subprocess.run([sys.executable, str(HERE / "compare_pcm.py"), str(manifest), "--stream", str(index), "--reference", str(raw), "--reference-format", "int16",
                             "--reference-channels", str(stream["channels"]), "--json"], capture_output=True, text=True)
    if output.returncode == 2:
        return [f"mctoolamed multilingual: {output.stderr.strip()}"]
    result = json.loads(output.stdout)
    worst = max(result["channels"], key=lambda c: c["max"])
    if output.returncode != 0:
        return [f"mctoolamed multilingual: outside the bound (largest {worst['max']:.3g} {result['unit']}, RMS {worst['rms']:.3g} {result['unit']})"]
    return []


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("files", nargs="*", type=pathlib.Path)
    parser.add_argument("--pcmdump", default=DEFAULT_PCMDUMP)
    parser.add_argument("--ffmpeg", default="ffmpeg")
    parser.add_argument("--keep", type=pathlib.Path, help="keep the dumps and the references in this folder")
    args = parser.parse_args(argv)
    files = args.files or default_files()
    if not files:
        print("no MPEG audio file")
        return 2
    binary = minimp3_tool.build_pcm()
    failed = compared = multichannel = uncompared = 0
    seen_multiple = set()
    seen_none = set()
    seen_minimp3 = set()
    seen_ffmpeg = set()
    # The raw decodes of the streams of an emphasis set (layer1-steps-<rate>-<none|5015|j17|reserved>): a reference that applies no de-emphasis decodes them identically.
    emphasis_decodes = {}
    decoder = None
    mixed_directory = work_folder.temporary("mixed-")
    if not args.files:
        variants = [(name, mixed_variant(mpeg_audio_layers.find(name), mixed_directory, binary)) for name in MIXED_SOURCES]
        for name in [n for n, m in variants if m is None]:
            print(f"FAIL {name}: no mixed-block variant can be built (the source has no short granule of an MPEG-1 Layer III frame)")
            failed += 1
        files = files + [m for _, m in variants if m]
    with tempfile.TemporaryDirectory() as temporary:
        base = args.keep or pathlib.Path(temporary)
        base.mkdir(parents=True, exist_ok=True)
        for number, path in enumerate(files):
            dump = base / f"dump{number}"
            extension = extension_of(path)
            dumped = path
            if extension is not None:
                # The analyzer looks for the stream's name with the extension .ext.
                pair = base / f"pair{number}"
                pair.mkdir(exist_ok=True)
                dumped = pair / path.name
                dumped.write_bytes(path.read_bytes())
                dumped.with_suffix(".ext").write_bytes(extension.read_bytes())
            result = subprocess.run(shlex.split(args.pcmdump) + ["--core", str(dump), str(dumped)], capture_output=True)
            if result.returncode != 0:
                print(f"FAIL {path.name}: PcmDump exits {result.returncode}: {result.stderr.decode('utf-8', 'replace')[-300:]}")
                failed += 1
                continue
            manifest = dump / f"0000-{path.name}.pcm.json"
            streams = json.loads(manifest.read_text())["streams"] if manifest.exists() else []
            multilingual = [s for s in streams if s["codec"] == "mpeg-multilingual"]
            streams = [s for s in streams if s["codec"] != "mpeg-multilingual"]
            if len(streams) != 1:
                table, seen = (NO_STREAM, seen_none) if not streams else (MULTIPLE_STREAMS, seen_multiple)
                seen.add(path.name)
                if path.name in table:
                    print(f"skip {path.name}: {len(streams)} decoded streams (one is compared)")
                else:
                    print(f"FAIL {path.name}: {len(streams)} decoded streams, and the file is not in {'NO_STREAM' if not streams else 'MULTIPLE_STREAMS'}")
                    failed += 1
                continue
            # The multilingual channels: minimp3 and FFmpeg do not decode them, so mctoolamed is the reference.
            for stream in multilingual:
                decoder = decoder or mctoolamed_tool.build()
                found = compare_multilingual(manifest, stream["index"], stream, mctoolamed_tool.decode_multilingual(decoder, path, extension))
                listed = EXPLAINED.get(path.name, {}).get("mctoolamed multilingual")
                if listed and not found:
                    found = [f"mctoolamed agrees with the analyzer on the multilingual channels, so its EXPLAINED entry for {path.name} is not needed: remove it"]
                elif listed and all(p.startswith("mctoolamed multilingual:") for p in found):
                    print(f"ok   {path.name} ({stream['channels']} multilingual channels; listed: {listed})")
                    continue
                failed += 1 if found else 0
                print(f"FAIL {path.name}: " + "; ".join(found) if found else f"ok   {path.name} (mctoolamed, {stream['channels']} multilingual channels)")
            if streams[0].get("codec") == "mp3hd":
                # The PCM is that of mp3HD's lossless decoder, which these decoders do not have: Mp3HdDecodingTests compares it with the encodes' source samples.
                print(f"skip {path.name}: decoded as mp3HD (compared with the source samples by Mp3HdDecodingTests)")
                continue
            work = base / f"work{number}"
            work.mkdir(exist_ok=True)
            problems = []
            notes = []
            agreeing = set()
            if streams[0]["channels"] > 2 or multilingual:
                # The multichannel extension: minimp3 and FFmpeg decode the base stereo only (without the denormalization of the extension, so a 2/0 stream with
                # multilingual channels differs from them by it), so mctoolamed is the reference.
                decoder = decoder or mctoolamed_tool.build()
                reference = mctoolamed_reference(decoder, path, streams[0], extension)
                spans = MCTOOLAMED_RANGES.get(path.name, [])
                if reference is None:
                    problems = [] if path.name in MCTOOLAMED_NOTHING else [f"mctoolamed writes other channels than the analyzer's {streams[0]['channels']}"]
                elif path.name in MCTOOLAMED_NOTHING:
                    problems = ["mctoolamed writes the analyzer's channels, so its MCTOOLAMED_NOTHING entry is not needed: remove it"]
                else:
                    problems = compare_multichannel(manifest, streams[0], reference, spans)
                    if spans:
                        for number_, span in enumerate(spans):
                            if not compare_multichannel(manifest, streams[0], reference, [r for k, r in enumerate(spans) if k != number_]):
                                problems.append(f"the comparison with mctoolamed is within the bound without the range {span} of MCTOOLAMED_RANGES: remove it")
                            for smaller, end in shrunk_ranges(spans, number_, RANGE_UNIT_MC):
                                if not any("outside the bound" in p for p in compare_multichannel(manifest, streams[0], reference, smaller)):
                                    problems.append(f"the range {span} of MCTOOLAMED_RANGES is too wide: without its {end} frame of {RANGE_UNIT_MC} samples it is still within the bound")
                        # Listed (and so removed below) only if the bound holds outside the ranges; the message of a failure there has no "mctoolamed:" prefix to be listed by.
                        problems = [f"mctoolamed is outside the bound beyond the positions of MCTOOLAMED_RANGES ({p})" for p in problems if p.startswith("mctoolamed:")] + \
                                   [p for p in problems if not p.startswith("mctoolamed:")] or ["mctoolamed: outside the bound only at the positions of MCTOOLAMED_RANGES"]
                note = f"mctoolamed, {streams[0]['channels']} channels" if reference is not None else f"nothing compared: {MCTOOLAMED_NOTHING.get(path.name)}"
                for name, reason in EXPLAINED.get(path.name, {}).items():
                    listed = [p for p in problems if p.startswith(name + ":")]
                    if listed:
                        problems = [p for p in problems if p not in listed]
                        note += f"; {name} listed: {reason}"
                    elif name == "mctoolamed" and reference is not None and not problems:
                        problems.append(f"{name} agrees with the analyzer, so its EXPLAINED entry for {path.name} is not needed: remove it")
                multichannel += reference is not None
                uncompared += reference is None
                failed += 1 if problems else 0
                print(f"FAIL {path.name}: " + "; ".join(problems) if problems else f"ok   {path.name} ({note})")
                continue
            # The references read the frames of a .mpp unpacked; the analyzer's positions are those of the frames either way.
            stream_path = unpacked(path, work) if path.suffix == ".mpp" else path
            reference = minimp3_reference(binary, stream_path, work, None if path.suffix == ".mpp" else streams[0].get("frameOffsets"))
            layer = reference[3] if reference is not None else None
            if reference is None:
                seen_minimp3.add(path.name)
                if path.name in MINIMP3_NOTHING:
                    notes.append(f"minimp3 gives no output: {MINIMP3_NOTHING[path.name]}")
                else:
                    problems.append("minimp3 decodes no frames or changes its channels, and the file is not in MINIMP3_NOTHING")
            else:
                if path.name in MINIMP3_NOTHING:
                    problems.append("minimp3 decodes the file, so its MINIMP3_NOTHING entry is not needed: remove it")
                raw, channels, skipped, _, _ = reference
                if streams[0].get("codec") == "mp3pro" and streams[0]["channels"] == 2 and channels == 1:
                    # The pseudo-stereo latch makes the stream two channels over a mono core, which the core decoder writes to both.
                    raw, channels = doubled(raw), 2
                note_emphasis_decode(emphasis_decodes, "minimp3", path, raw)
                if streams[0]["channels"] != channels:
                    problems.append(f"the analyzer decoded {streams[0]['channels']} channels, minimp3 {channels}")
                else:
                    cut = [a for first, end in skipped for a in ("--exclude", f"{first}:{end}")]
                    outcome, found = compare(manifest, raw, channels, "minimp3", cut)
                    for number_, stale in enumerate(MINIMP3_RANGES.get(path.name, [])):
                        # A range is needed only if the bound fails with every other range left out and this one not.
                        others = [a for k, r in enumerate(MINIMP3_RANGES[path.name]) if k != number_ for a in ("--exclude", f"{r[0]}:{r[1]}")]
                        _, without = compare(manifest, raw, channels, "minimp3", cut + others)
                        if not without:
                            problems.append(f"the comparison with minimp3 is within the bound without the range {stale} of MINIMP3_RANGES: remove it")
                        for smaller, end in shrunk_ranges(MINIMP3_RANGES[path.name], number_):
                            result_, shorter = compare(manifest, raw, channels, "minimp3", cut + [a for first, last in smaller for a in ("--exclude", f"{first}:{last}")])
                            if result_ is None or not shorter:
                                problems.append(f"the range {stale} of MINIMP3_RANGES is too wide: without its {end} granule it is still within the bound")
                    if found and path.name in MINIMP3_RANGES:
                        _, again = compare(manifest, raw, channels, "minimp3", cut + [a for first, end in MINIMP3_RANGES[path.name] for a in ("--exclude", f"{first}:{end}")])
                        found = ["minimp3: outside the bound only at the positions of MINIMP3_RANGES"] if not again else [f"minimp3 is outside the bound beyond the positions of MINIMP3_RANGES ({again[0]})"]
                    problems += found
                    if outcome is not None:
                        compared += 1
                        if not found:
                            agreeing.add("minimp3")
                        only = outcome["notComparedOnlyInAnalyzer"] + outcome["notComparedOnlyInReference"]
                        if only:
                            notes.append(f"minimp3: positions only one side has: analyzer {outcome['notComparedOnlyInAnalyzer']}, reference {outcome['notComparedOnlyInReference']}")
                        problems += position_problems(stream_path, outcome, layer, reference[4])
            if path.suffix == ".mpp":
                _, third = compare(manifest, mpg123_reference(stream_path), streams[0]["channels"], "mpg123")
                problems += third
            second = ffmpeg_reference(args.ffmpeg, stream_path, layer)
            if second is None:
                seen_ffmpeg.add(path.name)
                if path.name in FFMPEG_NOTHING:
                    notes.append(f"ffmpeg decodes nothing: {FFMPEG_NOTHING[path.name]}")
                else:
                    problems.append("ffmpeg decodes nothing, and the file is not in FFMPEG_NOTHING")
            else:
                if streams[0].get("codec") == "mp3pro" and streams[0]["channels"] == 2 and len(second) == 4 * streams[0]["samples"]:
                    second = doubled(second)
                note_emphasis_decode(emphasis_decodes, "ffmpeg", path, second)
                if path.name in FFMPEG_NOTHING:
                    problems.append("ffmpeg decodes the file, so its FFMPEG_NOTHING entry is not needed: remove it")
                outcome, found = compare(manifest, second, streams[0]["channels"], "ffmpeg")
                if outcome is not None and not found:
                    agreeing.add("ffmpeg")
                for number_, stale in enumerate(FFMPEG_RANGES.get(path.name, [])):
                    # A range is needed only if the bound fails with every other range left out and this one not.
                    others = [r for k, r in enumerate(FFMPEG_RANGES[path.name]) if k != number_]
                    _, without = compare(manifest, second, streams[0]["channels"], "ffmpeg", [a for first, end in others for a in ("--exclude", f"{first}:{end}")])
                    if not without:
                        problems.append(f"the comparison with FFmpeg is within the bound without the range {stale} of FFMPEG_RANGES: remove it")
                    for smaller, end in shrunk_ranges(FFMPEG_RANGES[path.name], number_):
                        result_, shorter = compare(manifest, second, streams[0]["channels"], "ffmpeg", [a for first, last in smaller for a in ("--exclude", f"{first}:{last}")])
                        if result_ is None or not shorter:
                            problems.append(f"the range {stale} of FFMPEG_RANGES is too wide: without its {end} granule it is still within the bound")
                if found and path.name in FFMPEG_RANGES:
                    _, again = compare(manifest, second, streams[0]["channels"], "ffmpeg", [a for first, end in FFMPEG_RANGES[path.name] for a in ("--exclude", f"{first}:{end}")])
                    # Listed (and so removed below) only if the bound holds outside the ranges; the message of a failure there has no "ffmpeg:" prefix to be listed by.
                    found = ["ffmpeg: outside the bound only at the positions of FFMPEG_RANGES"] if not again else [f"FFmpeg is outside the bound beyond the positions of FFMPEG_RANGES ({again[0]})"]
                problems += found
                if outcome is not None:
                    only = outcome["notComparedOnlyInAnalyzer"] + outcome["notComparedOnlyInReference"]
                    if only:
                        notes.append(f"ffmpeg: positions only one side has: analyzer {outcome['notComparedOnlyInAnalyzer']}, reference {outcome['notComparedOnlyInReference']}")
            note = "; ".join(notes)
            for reference, reason in EXPLAINED.get(path.name, {}).items():
                listed = [p for p in problems if p.startswith(reference + ":")]
                if listed:
                    problems = [p for p in problems if p not in listed]
                    note = (note + "; " if note else "") + f"{reference} listed: {reason}"
                elif reference in agreeing:
                    problems.append(f"{reference} agrees with the analyzer, so its EXPLAINED entry for {path.name} is not needed: remove it")
            if problems:
                failed += 1
                print(f"FAIL {path.name}: " + "; ".join(problems))
            else:
                print(f"ok   {path.name}" + (f" ({note})" if note else ""))
    for (reference, stem), decodes in sorted(emphasis_decodes.items()):
        if len(set(decodes.values())) != 1:
            print(f"FAIL {stem}-*: {reference} decodes the streams of the set that differ in the emphasis field to different samples ({', '.join(sorted(decodes))}); the docs say it applies no de-emphasis")
            failed += 1
    if not args.files:
        for table, reference, label in ((MCTOOLAMED_RANGES, "mctoolamed", "MCTOOLAMED_RANGES"), (FFMPEG_RANGES, "ffmpeg", "FFMPEG_RANGES"), (MINIMP3_RANGES, "minimp3", "MINIMP3_RANGES")):
            for name in sorted(table):
                if not any((FIXTURES / "mpeg-audio").rglob(name)) and not (name.startswith("mixed-") and any((FIXTURES / "mpeg-audio").rglob(name[len("mixed-"):]))):
                    print(f"FAIL {name}: in {label} and no fixture")
                    failed += 1
                elif reference not in EXPLAINED.get(name, {}):
                    print(f"FAIL {name}: in {label} and has no {reference} entry in EXPLAINED")
                    failed += 1
        for name in sorted(set(MULTIPLE_STREAMS) - seen_multiple):
            print(f"FAIL {name}: listed in MULTIPLE_STREAMS and has one decoded stream: remove it")
            failed += 1
        for name in sorted(set(NO_STREAM) - seen_none):
            print(f"FAIL {name}: listed in NO_STREAM and decodes a stream: remove it")
            failed += 1
        for name in sorted(set(MINIMP3_NOTHING) - seen_minimp3):
            print(f"FAIL {name}: listed in MINIMP3_NOTHING and minimp3 decodes it: remove it")
            failed += 1
        for name in sorted(set(FFMPEG_NOTHING) - seen_ffmpeg):
            print(f"FAIL {name}: listed in FFMPEG_NOTHING and FFmpeg decodes it, or it is not compared: remove it")
            failed += 1
    print(f"{compared} files compared with minimp3, {multichannel} with mctoolamed, {uncompared} multichannel with nothing, {failed} failed")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
