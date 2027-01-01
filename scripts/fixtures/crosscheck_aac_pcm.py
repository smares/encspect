#!/usr/bin/env python3
"""Compares the PCM that Encspect's AAC LC decoder delivers with FFmpeg's, and with libxaac's test decoder where it is built
(docs/formats/aac.md, "Decoding"; docs/design/lossy-decoders.md, "The PCM cross-checks"; docs/development.md, "AAC decoding").

    crosscheck_aac_pcm.py [--pcmdump CMD] [--ffmpeg PATH] [--libxaac] [--keep DIR] [FILE ...]

CMD runs a built tests/Encspect.PcmDump, for example "dotnet tests/Encspect.PcmDump/bin/Release/net11.0/Encspect.PcmDump.dll" (the default is that path relative to
the repository). With no FILE the script takes every ADTS, M4A and MP4 file of tests/fixtures/aac whose first stream the analyzer decodes. A stream the analyzer decodes as HE-AAC (SBR or parametric stereo; the stream's
codec in PcmDump's manifest) is left to crosscheck_he_aac_pcm.py: its output is not the core's, which is all FFmpeg's and libxaac's decoders are compared with here.

For each file:

- PcmDump writes the samples of the first decoded stream (floats at full scale 1.0, interleaved, in the coded order of the channels) with the runs of positions they cover.
  Positions are untrimmed, at the coded stage: the first block's output is the first 1,024 samples.
- FFmpeg (a black box, as in the other cross-checks; its source is not read) decodes the file to 32-bit floats with the edit list ignored. It drops a priming of its own at the
  start of a container's stream, so the script finds the number of analyzer samples before its first sample (0 for ADTS, 1,024 or 2,112 for M4A and MP4 files, else a search over the
  first 4,200) and compares from there. Its channels of more than two come in WAV order, which the script maps from the analyzer's layout.
- compare_pcm.py compares by position within the bounds of the design (per channel the RMS of the difference at most 2^-15 / sqrt(12) of full scale, its largest magnitude at
  most 2^-14): floats against floats, nothing rounded to 16 bits.
- Frames that use noise substitution cannot match sample by sample (each decoder draws its own noise): NOISE lists the files, with the edges of their scalefactor bands, and for
  them compare_pcm.py compares the energy of each band over windows of frames, within 0.5 dB.
- DIFFERENCES lists the files whose output FFmpeg's decoder differs from the analyzer's on purpose or by what the file is, each with the reason. An entry that no longer differs
  fails the run (the stale-entry rule of docs/development.md), as does a difference that has no entry.
- With --libxaac the test decoder of libxaac (github.com/ittiam-systems/libxaac, the commit libxaac_tool.py pins, built with its default CMake options and no fused multiply-add)
  decodes each file to 16 bits with its peak limiter off, and the analyzer's floats are rounded to nearest and compared within an RMS of 1 LSB and 32 LSB at the most (LIBXAAC_MAX_LSB), from the position
  the script finds (libxaac's output starts about 200 samples later than the coded stage, a figure of its own), the samples at full scale left out where it clips. A file with samples over full scale is not compared: libxaac's 16-bit output does not saturate them.

Exit status 0 where every bound holds, 1 where one fails, 2 for a usage error.
"""

import argparse
import array
import json
import math
import pathlib
import shlex
import subprocess
import sys
import tempfile

HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))

ROOT = HERE.parents[1]
FIXTURES = ROOT / "tests" / "fixtures"
DEFAULT_PCMDUMP = "dotnet " + str(ROOT / "tests" / "Encspect.PcmDump" / "bin" / "Release" / "net11.0" / "Encspect.PcmDump.dll")
EXTENSIONS = {".aac", ".m4a", ".mp4"}

import aac_tables  # noqa: E402

RATES = [96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000, 7350]


def band_edges(rate):
    """The edges, in hertz, of the long scalefactor bands at the sample rate (ISO/IEC 14496-3 Tables 4.147 to 4.159, aac_tables.SWB_LONG), without the first and the last."""
    index = min(range(len(RATES)), key=lambda i: abs(RATES[i] - rate))
    offsets = aac_tables.SWB_LONG[index]
    return ",".join(f"{o * rate / 2.0 / 1024:.1f}" for o in offsets[1:-1])


# The files that code noise substitution (each decoder draws its own noise, so the samples cannot match): compared by the energy of each band over windows of frames.
NOISE = {
    "windows-lc-adts-vbr-st44.aac": "codes noise substitution",
    "windows-lc-m4a-vbr-st44.m4a": "codes noise substitution",
    "faac-1.31.1-adts.aac": "codes noise substitution",
    "faac-1.31.1.m4a": "codes noise substitution",
    "faac-1.40-adts.aac": "codes noise substitution",
    "faac-1.40-pink-equal-adts.aac": "codes noise substitution",
    "faac-1.40-pink-side-12-db-adts.aac": "codes noise substitution",
    "faac-1.40.m4a": "codes noise substitution",
    "faac-1.50-adts.aac": "codes noise substitution",
    "faac-1.50.m4a": "codes noise substitution",
    "faac-2.2-adts.aac": "codes noise substitution",
    "faac-2.2-tags.m4a": "codes noise substitution",
    "faac-2.2.m4a": "codes noise substitution",
    "faac-3.0.m4a": "codes noise substitution",
    "faac-3.0-adts.aac": "codes noise substitution",
    "faac-3.0-cbr.m4a": "codes noise substitution",
    "faac-3.0-cbr-adts.aac": "codes noise substitution",
    "faac-3.0-chapters.m4a": "codes noise substitution",
    "faac-3.0-drc.m4a": "codes noise substitution",
    "faac-3.0-drc-adts.aac": "codes noise substitution",
    "faac-3.0-mix-adts.aac": "codes noise substitution",
    "faac-3.0-mix-intensity-adts.aac": "codes noise substitution",
    "faac-3.0-mix-left-right-adts.aac": "codes noise substitution",
    "faac-3.0-no-encoder-info.m4a": "codes noise substitution",
    "faac-3.0-vbr.m4a": "codes noise substitution",
    "faac-3.0-vbr-adts.aac": "codes noise substitution",
    "faac-adts.aac": "codes noise substitution",
    "fdkaac-lc-noise.m4a": "codes noise substitution",
    "faac.m4a": "codes noise substitution",
    "ffmpeg-adts.aac": "codes noise substitution",
    "ffmpeg91-nmr-mono.m4a": "codes noise substitution",
    "ffmpeg91-twoloop-ms-all.aac": "codes noise substitution",
    "er-lc-twin-plain.m4a": "codes noise substitution",
    "er-ld-twin-plain.m4a": "codes noise substitution",
    "er-ld-window-sequence.m4a": "codes noise substitution",
    "ffmpeg-ltp.aac": "codes noise substitution",
    "ffmpeg-main.aac": "codes noise substitution",
    "ltp-tns-noise.aac": "codes noise substitution",
    "ffmpeg-fast.aac": "codes noise substitution",
    "ffmpeg-fragmented.mp4": "codes noise substitution",
    "ffmpeg-lc-vbr.m4a": "codes noise substitution",
    "ffmpeg-lc.m4a": "codes noise substitution",
    "ffmpeg-mono-faststart.m4a": "codes noise substitution",
    "mp4box-mux.m4a": "codes noise substitution",
    "stereo.aac": "codes noise substitution",
    "loud-noise-pair.aac": "codes noise substitution",
    "intensity-noise.aac": "codes noise substitution",
    "apple-intel-passthru-m4a-from-faac-m4a.m4a": "codes noise substitution",
    "apple-intel-passthru-m4a-from-ffmpeg-adts.m4a": "codes noise substitution",
    "apple-passthru-adts-from-ffmpeg-adts.aac": "codes noise substitution",
    "apple-passthru-m4a-from-faac-m4a.m4a": "codes noise substitution",
    "apple-passthru-m4a-from-ffmpeg-adts.m4a": "codes noise substitution",
}

# libxaac computes in fixed point and interpolates its table of q^(4/3) linearly (at most about 12 LSB of the 16-bit output, at loud peaks): on the music files its RMS is 0.6 LSB and
# the largest difference of an unlisted file is 21 LSB, so the design's 2 LSB is widened to 32 for it (the RMS bound of 1 LSB stays).
LIBXAAC_MAX_LSB = 32

# The first block's left window half has its own shape in the standard (4.6.11.3.2: for the first raw_data_block to be decoded the left and right halves have the same shape),
# where FFmpeg's decoder and libxaac's start from the sine window; the analyzer follows the standard, so for the files whose first block has the Kaiser-Bessel derived shape and differs
# for that reason alone (FIRST_BLOCK_KBD, found by the run: a file that agrees with FFmpeg without the exclusion fails the run, as a stale entry does) the first 1,024 samples (the first
# block's output) are left out of both comparisons.
FIRST_BLOCK = 1024
FIRST_BLOCK_KBD = {"blocks-missing.aac", "pce-6-1.aac", "blocks-trailing-bytes.aac", "corrupt-syntax.aac", "crc-short-element.aac", "crc-stereo-damaged.aac", "crc-stereo.aac", "fill-and-data.aac", "drc-ancillary-data.aac", "drc-ancillary-mode-one.aac", "drc-ancillary-data-invalid.aac", "drc-dynamic-range-info.aac", "drc-uni-drc.aac", "drc-uni-drc-info.aac",
                   "first-block-kbd.aac", "lfe-restrictions-pce.aac", "tns-order-above-12.aac", "loud-pulse-tns.aac", "sbr-in-truncated-frame.aac", "streams-limited.aac", "two-signature-streams.aac", "loud-noise-pair.aac",
                   "windows.aac", "main-prediction.aac", "main-prediction-bands.aac", "main-prediction-crc-failed.aac", "main-prediction-gap.aac", "main-prediction-largest.aac", "main-prediction-overdue.aac", "main-prediction-reset-cycle.aac",
                   "main-prediction-short.aac", "main-tns-order-20.aac", "ltp.aac", "ltp-crc-failed.aac", "ltp-feedback-growth.aac", "ltp-lags.aac", "ltp-gap.aac", "ltp-tns-noise.aac"}
# Damaged files libxaac stops on after its first block: with the first block left out nothing is left to compare, which is no failure.
LIBXAAC_FIRST_BLOCK_ONLY = {"blocks-missing.aac", "blocks-trailing-bytes.aac"}

# Files where libxaac's test decoder differs from the analyzer beyond that, each with the reason, the blocks of 1,024 samples where it does (the positions at the coded stage) and the
# largest difference in LSB it is expected not to pass: a change of the analyzer on these files, or a difference elsewhere in them, fails the run. The analyzer computes the
# standard's arithmetic in each case, and FFmpeg's decoder agrees with it to about 10^-8 on the music files; four of the entries are one cause.
LIBXAAC_TNS = ("libxaac's 16-bit path for TNS filters in one or two channels (ixheaacd_tns_decode_coef, ixheaacd_tns_parcor_lpc_convert and ixheaacd_tns_ar_filter in "
               "ixheaacd_pns_js_thumb.c): the filter's coefficients are 16 bits, and near 0.996 the all-pole filter amplifies their rounding, where the analyzer filters with the "
               "standard's real values (a libxaac build with 32-bit TNS agrees within 22 LSB on all four files)")
LIBXAAC_ORDER = ("the order of the tools: libxaac generates noise after intensity stereo (ixheaacd_channel.c), so an intensity band over a noise band of the first channel copies zeros, where "
                 "Figure 4.2 and 4.6.8.2.3 scale the noise (FFmpeg's decoder gives the second channel the noise too; OxideAV's follows libxaac); block 0 differs by the first block's window shape (4.6.11.3.2)")
LIBXAAC_SBR_SPARSE = ("SBR data in blocks after the first of an AAC LC stream, as for FFmpeg's decoder (DIFFERENCES): the analyzer stays at the core rate (the first block decides, aac.sbr-data-sparse) and writes "
                      "10,240 samples a channel, where libxaac writes {} and its samples differ from the analyzer's after the first blocks; the cause is not established")
LX_COUPLING = "a coupling channel element, which libxaac's test decoder does not take as the standard gives it: it writes no sample for the dependently switched files (FFmpeg's decoder and the analyzer agree to 2e-7) and 1,270 LSB RMS different for the independently switched one"
LIBXAAC_DIFFERENCES = {
    "coupling-independent-pce.aac": (LX_COUPLING, [1, 2, 3, 4, 5], 7500),
    "faac-1.31.1-adts.aac": (LIBXAAC_ORDER, [0, 1], 340),
    "faac-1.31.1.m4a": (LIBXAAC_ORDER, [0, 1], 340),
    "faac-1.40-adts.aac": (LIBXAAC_ORDER, [0, 1], 340),
    "faac-1.40.m4a": (LIBXAAC_ORDER, [0, 1], 340),
    "faac-1.40-pink-equal-adts.aac": (LIBXAAC_ORDER, [3, 4, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32, 33, 34, 35, 36, 37, 38, 39, 40, 41, 42, 43, 44, 45, 46, 47, 48, 49, 50, 51, 52, 53, 54, 55, 56, 57, 58, 59, 60, 61, 62, 63, 64, 65, 66, 67, 68, 69, 70, 71, 72, 73, 74, 75, 76, 77, 78, 79, 80, 81, 82, 83, 84, 85, 86], 4723),
    "faac-1.40-pink-side-12-db-adts.aac": (LIBXAAC_ORDER, [8, 9, 12, 13, 14, 15, 16, 17, 18, 19, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32, 33, 34, 37, 38, 39, 40, 41, 42, 43, 44, 45, 46, 47, 48, 49, 50, 52, 53, 54, 55, 56, 57, 58, 59, 60, 61, 62, 63, 64, 65, 67, 68, 69, 70, 71, 72, 73, 74, 75, 76, 78, 79, 80, 81, 82, 83, 84, 85, 86], 2317),
    "faac-1.50-adts.aac": (LIBXAAC_ORDER, [0, 1], 340),
    "faac-1.50.m4a": (LIBXAAC_ORDER, [0, 1], 340),
    "apple-passthru-m4a-from-faac-m4a.m4a": (LIBXAAC_ORDER, [0, 1], 340),
    "apple-intel-passthru-m4a-from-faac-m4a.m4a": (LIBXAAC_ORDER, [0, 1], 340),
    "loud-noise-pair.aac": ("grouped short windows whose noise both channels share: libxaac reuses the first channel's seed variable for the second, which starts from the first channel's "
                            "last window of the group (ixheaacd_pns_js_thumb.c), so the second channel draws other noise there; the analyzer gives both the same noise in each window", [1, 2], 4862),
    "stereo-coding.aac": ("block 10, a pair without a common window: libxaac reads the mid/side flags only for a common window and never clears them (ixheaacd_read_ms_data), so its "
                          "intensity stereo inverts bands by the pair before's flags, where the standard transmits none and inverts nothing", [10], 8111),
    "stereo-tool-order.aac": ("intensity bands under ms_mask_present 2 and noise substitution, as for FFmpeg's decoder (DIFFERENCES): libxaac's output differs from the analyzer's in the same stretches, "
                              "block 1 (and 2, the overlap) and blocks 5 to 14, up to 993 LSB; each decoder draws its own noise, and the cause of the rest is not established", [1, 2, 5, 6, 9, 10, 11, 12, 13, 14], 993),
    "ffmpeg91-twoloop-ms-all.aac": ("intensity bands under ms_mask_present 2: libxaac inverts them by ms_used, which that mask sets for every band (ixheaacd_intensity_stereo_process in "
                                    "ixheaacd_stereo.c), where 4.6.8.2.3 inverts under mask 1 alone; the source's right channel is its left at 0.8, and the analyzer's output keeps them in phase. The noise "
                                    "bands differ sample by sample as each decoder draws its own (their energies agree within 0.05 dB), the bands below them agree", list(range(66)), 3801),
    "sbr-in-one-block.aac": (LIBXAAC_SBR_SPARSE.format(11154), [6, 7, 8, 9], 961),
    "sbr-in-three-blocks.aac": (LIBXAAC_SBR_SPARSE.format(13202), [4, 5, 6, 7, 8, 9], 8479),
    "sbr-in-all-but-first-block.aac": (LIBXAAC_SBR_SPARSE.format(19346), [5, 6, 7, 8, 9], 8479),
    "sbr-lc-decided-broken-grid.aac": (LIBXAAC_SBR_SPARSE.format(19346), [5, 6, 7, 8, 9], 8479),
    "tns-order-above-12.aac": ("a TNS filter of an order above 12, which FFmpeg's decoder refuses (DIFFERENCES): libxaac decodes blocks 2 to 4 and its output differs from the analyzer's, which takes the first 12 "
                               "coefficients (4.6.9.3, Table 4.174), in blocks 2 and 3, up to 6,198 LSB; the cause is not established", [2, 3], 6198),
    "apple-win-lc-m4a-q127-cbr128-tones.m4a": (LIBXAAC_TNS, [130], 57),
    "external-nero-rom-aac-22k-vbr-q050.mp4": (LIBXAAC_TNS, [146], 154),
    "apple-win-lc-m4a-q127-cbr64-clicks.m4a": (LIBXAAC_TNS + "; up to 30 % of full scale at the clicks", [72, 85, 86, 103, 117, 148, 207, 238], 9739),
    "loud-pulse-tns.aac": (LIBXAAC_TNS + "; block 3 holds filters, blocks 1 and 4 hold the overlap of filters (the pulses are applied alike; block 0, whose filters also differ, is left out with the first block)", [1, 3, 4], 165),
}

# The error resilient files libxaac's test decoder is held to (docs/design/aac-main-ltp-er.md, "The cross-checks"): None where it decodes the file, else why it does not. libxaac applies RVLC
# only in ER AAC LD and ELD (its ixheaacd_channel.c reads the scalefactors of ER AAC LC as Huffman codes) and refuses ER AAC LTP (object type 19) and epConfig 1 to 3.
LIBXAAC_ER_NO_RVLC = "libxaac reads the scalefactors of ER AAC LC with Huffman codes also where aacScalefactorDataResilienceFlag is set (ixheaacd_channel.c applies RVLC to ER AAC LD and ELD only)"
LIBXAAC_ER_NO_LTP = "libxaac refuses ER AAC LTP (object type 19) at initialization"
LIBXAAC_ER_RESERVED = "an MPEG Surround configuration with the reserved bsFreqRes 0"
LIBXAAC_ER_FIRST_BLOCK = set()
# Hand-built DRC files whose output libxaac's test decoder cuts short: it reports "Element instance tag mismatch, because of new channel mode" (non fatal) and writes fewer samples than the
# file holds (observed with this tool's build: 5,120 of the 8,192 of drc-dynamic-range-info, 3,072 of the 6,144 of drc-ancillary-data). A bisection with this build (blocks of one
# SCE with the fill and data stream elements below, each stream four blocks long) found two triggers, each with every block decoding fully when read alone:
#   - a block with two dynamic_range_info payloads in its fill elements (two payloads in one fill element, or two fill elements);
#   - in a stream whose blocks carry a data stream element, a block with dynamic_range_info that follows a block without it.
# Why libxaac drops its output there is not traced. FFmpeg's decoder agrees with the analyzer on all three files.
LIBXAAC_CUT_SHORT = {"drc-dynamic-range-info.aac", "drc-ancillary-data.aac", "drc-ancillary-data-invalid.aac"}
# ELD v2 (ER AAC ELD with low-delay MPEG Surround, tests/fixtures/aac): both outputs start at the coded stage, so the comparison is at lag 0 (find_start would settle on another
# alignment for the files that withhold frames or that libxaac writes fewer of).
ELD_MPS_PREFIXES = ("xaac-eld-v2-", "apple-aacg-")
ELD_MPS_TNS = ("libxaac's 16-bit path for TNS filters in one or two channels (ixheaacd_pns_js_thumb.c): a libxaac build with 32-bit TNS agrees within 14 LSB on the files of 512 samples; "
               "the same blocks differ where the MPEG Surround configuration is taken out of the file (a mono stream), so the difference is not the upmix's")
ELD_MPS_480 = ("low-delay SBR over a core of 480 samples: the same blocks differ where the MPEG Surround configuration is taken out of the file (a mono stream), so the difference is not the upmix's, "
               "and a libxaac build with 32-bit TNS differs as much, so it is not libxaac's TNS path either; the cause is open")
ELD_MPS_APPLE = ("Apple's AudioConverter ends some MPEG Surround payloads before their smoothing data, which the analyzer reads as not smoothed (aac.ld-mps-smoothing-missing); libxaac writes no "
                 "output for some of those units (in dual-b32 for 11 of the 16, and for no other unit), so its samples fall out of step")
ELD_MPS_MONO = "the analyzer does not apply this configuration's upmix (decode.mps-not-applied) and writes the mono core, where libxaac writes two channels"
# ELD v2 without SBR. FFmpeg's decoder writes the mono core (ELD_MPS_NO_SBR). libxaac's test decoder writes the upmix at about a third of the level of the analyzer's on these two files, cause
# open, so they are not in the libxaac comparison (ELD_MPS_LIBXAAC_LEVEL); FDK AAC 2.0.2, run as a black box by hand, has the analyzer's output to 1 LSB for the smoothing file, and on temporal
# processing differs from the analyzer and from libxaac (docs/design/eld-mps.md).
ELD_MPS_LIBXAAC_LEVEL = "without SBR libxaac's test decoder writes the upmix at about a third of the level of the analyzer's (cause open), and reads these MP4 files in its MP4 mode only, where the run does not take them"
ELD_MPS_NO_SBR = "low-delay MPEG Surround without SBR, which FFmpeg's decoder does not apply: it writes the mono core"
# The ELD v2 files libxaac's output cannot be compared with by position or channel, each with the reason. An entry whose channels and length agree fails the run.
LIBXAAC_ER_NOT_COMPARED = {
    "apple-aacg-m4a-default-b24-st44.m4a": ELD_MPS_APPLE,
    "apple-aacg-m4a-default-b64-st44.m4a": ELD_MPS_APPLE,
    "apple-aacg-m4a-dual-b32-st44.m4a": ELD_MPS_APPLE,
    "xaac-eld-v2-frame-length.m4a": ELD_MPS_MONO + " (the configuration states 15 time slots for a core frame of 16)",
    "xaac-eld-v2-tree-5151.m4a": ELD_MPS_MONO + " (tree configuration 0, not 2-1-2)",
}
# Where libxaac's test decoder differs from the analyzer on an error resilient file otherwise, with the reason and the largest difference in LSB of 16 bits it is expected not to pass.
LDSBR_REASON = "low-delay SBR of a hand-built file: libxaac's output bursts in blocks of the file (several times the analyzer's level in some, near silence in others), where FDK AAC 2.0.2 run as a black box has the analyzer's level"

LTP_960 = ("long-term prediction over frames of 960 samples, which libxaac's decoder does not follow: the file's output differs from the analyzer's by up to 25,700 LSB, where the analyzer's equals the "
           "standard's N = 1,920 formulas (4.6.7.3) with the filter bank of the frame length and agrees with the ISO/IEC 14496-26 reference waveforms of the 1,024-sample streams")
LIBXAAC_ER_DIFFERENCES = {
    "xaac-eld-v2-32-480.m4a": (ELD_MPS_480, [11, 12, 23], 187),
    "xaac-eld-v2-44-512.m4a": (ELD_MPS_TNS, [32, 35], 76),
    "xaac-eld-v2-48-480.m4a": (ELD_MPS_480, [17, 34, 35], 93),
    "xaac-eld-v2-48-512.m4a": (ELD_MPS_TNS, [35], 33),
    "xaac-eld-v2-decorr-1.m4a": (ELD_MPS_TNS, [35], 33),
    "xaac-eld-v2-decorr-2.m4a": (ELD_MPS_TNS, [35], 33),
    "xaac-eld-v2-no-configuration.m4a": (ELD_MPS_TNS, [35], 34),
    "xaac-eld-v2-unit-lost.m4a": (ELD_MPS_TNS + " (an RMS of 1.1 LSB, the largest within the bound)", [], 32),
    "xaac-eld-v2-header-differs.m4a": ("the header of unit 20 states another decorrelator configuration, which libxaac applies and the analyzer does not (aac.ld-mps-header-differs: the AudioSpecificConfig's holds, since ISO/IEC 23003-2 8.2.3 requires the two to be identical); block 35 as the other files", [20, 21, 22, 23, 24, 35], 8791),
    "apple-aacl-m4a-cbr-mono44.m4a": ("AAC LD (object type 23) of an Apple encoder, decoded by libxaac's MP4 mode: its output differs from the analyzer's by an RMS of 7.6 LSB over the file, in block 0 (the largest difference is below); the cause is unverified", [0], 143),
    "ltp-960.m4a": (LTP_960, [2, 5, 6, 9, 10, 12, 13], 26000),
    "eld-sbr-mono-fixfix.m4a": (LDSBR_REASON, [0, 1, 2, 3, 4, 5], 563),
    "eld-sbr-mono-ldtran.m4a": (LDSBR_REASON, [0, 1, 2, 3, 4], 494),
    "eld-sbr-mono-480.m4a": (LDSBR_REASON, [0, 1, 2, 3, 4], 583),
    "eld-sbr-mono-480-fixfix4.m4a": (LDSBR_REASON, [0, 1], 94),
    "eld-sbr-stereo.m4a": (LDSBR_REASON, [0, 1, 2, 3, 4], 562),
    "eld-sbr-crc.m4a": (LDSBR_REASON, [0, 1, 2, 3], 109),
    "eld-sbr-downsampled.m4a": (LDSBR_REASON, [0], 130),
    "eld-sbr-truncated.m4a": (LDSBR_REASON + "; the analyzer loses the block whose SBR payload is cut short and withholds the two after it (5,120 samples were decoded before), so libxaac's burst in the fourth block is no longer compared", [0, 1], 327),
    "eld-sbr-unfilled-bands.m4a": (LDSBR_REASON, [0, 1, 2, 3, 4], 232),
    "er-lc-tns-pulse.m4a": ("libxaac's 16-bit path for TNS filters in one channel (ixheaacd_tns_decode_coef, ixheaacd_tns_parcor_lpc_convert and ixheaacd_tns_ar_filter in ixheaacd_pns_js_thumb.c): "
                            "the filter's coefficients are 16 bits, and the all-pole filter of order 8 amplifies their rounding, where the analyzer filters with the standard's real values", [3], 40),
}
LIBXAAC_ER = {
    "er-lc-plain.m4a": None,
    "er-lc-tns-pulse.m4a": None,
    "er-lc-virtual-codebooks.m4a": None,
    "er-lc-rvlc.m4a": LIBXAAC_ER_NO_RVLC,
    "er-lc-hcr.m4a": None,
    "er-lc-pair-all-tools.m4a": LIBXAAC_ER_NO_RVLC,
    "er-lc-extension-payload.m4a": None,
    "er-ltp-mono.m4a": LIBXAAC_ER_NO_LTP,
    "er-ltp-pair-all-tools.m4a": LIBXAAC_ER_NO_LTP,
    "er-ld-512-plain.m4a": None,
    "er-ld-512-no-prediction.m4a": None,
    "er-ld-512-all-tools.m4a": None,
    "er-ld-512-pair-all-tools.m4a": None,
    "er-ld-512-hcr.m4a": None,
    "er-ld-480-plain.m4a": None,
    "er-ld-480-no-prediction.m4a": None,
    "er-ld-480-all-tools.m4a": None,
    "er-ld-480-rvlc.m4a": None,
    "er-ld-51.m4a": None,
    "er-lc-channel-configuration-11.m4a": None,
    "er-lc-channel-configuration-12.m4a": None,
    "er-lc-channel-configuration-13.m4a": None,
    "er-lc-channel-configuration-14.m4a": None,
    "er-ld-channel-configuration-11.m4a": None,
    "er-ld-channel-configuration-13.m4a": None,
    "eld.m4a": None,
    "eld-sbr-mono-fixfix.m4a": None,
    "eld-sbr-mono-ldtran.m4a": None,
    "eld-sbr-mono-480.m4a": None,
    "eld-sbr-mono-480-fixfix4.m4a": None,
    "eld-sbr-stereo.m4a": None,
    "eld-sbr-crc.m4a": None,
    "eld-sbr-downsampled.m4a": None,
    "eld-sbr-truncated.m4a": None,
    "eld-sbr-unfilled-bands.m4a": None,
    "eld-mono-plain.m4a": None,
    # ELD v2: ER AAC ELD with low-delay MPEG Surround (docs/design/eld-mps.md), decoded by libxaac's MP4 mode.
    "xaac-eld-v2-32-480.m4a": None, "xaac-eld-v2-44-512.m4a": None, "xaac-eld-v2-48-480.m4a": None, "xaac-eld-v2-48-512.m4a": None, "xaac-eld-v2-decorr-1.m4a": None, "xaac-eld-v2-decorr-2.m4a": None, "xaac-eld-v2-frame-length.m4a": None, "xaac-eld-v2-header-differs.m4a": None, "xaac-eld-v2-no-configuration.m4a": None, "xaac-eld-v2-payload-cut.m4a": None, "xaac-eld-v2-payloads.m4a": None, "xaac-eld-v2-reserved-resolution.m4a": LIBXAAC_ER_RESERVED, "xaac-eld-v2-split-frame.m4a": None, "xaac-eld-v2-tree-5151.m4a": None, "xaac-eld-v2-unit-lost.m4a": None, "apple-aacg-m4a-default-b24-st44.m4a": None, "apple-aacg-m4a-default-b64-st44.m4a": None, "apple-aacg-m4a-dual-b32-st44.m4a": None,
    "apple-aace-m4a-cbr-mono44.m4a": None,
    "er-lc-twin-plain.m4a": None,
    "er-ld-window-sequence.m4a": None,
    "apple-aacl-m4a-cbr-mono44.m4a": None,
    "er-ld-twin-plain.m4a": None,
    "er-lc-960-plain.m4a": None,
    "er-lc-960-pair-all-tools.m4a": LIBXAAC_ER_NO_RVLC,
    "er-ltp-960-mono.m4a": LIBXAAC_ER_NO_LTP,
    "er-ltp-960-pair-all-tools.m4a": LIBXAAC_ER_NO_LTP,
    "lc-960-windows.m4a": None,
    "lc-960-tns-pulse.m4a": None,
    "lc-960-pair.m4a": None,
    "ltp-960.m4a": None,
}

# The HE-AAC files over frames of 960 samples, which FFmpeg's decoder decodes without SBR, so crosscheck_he_aac_pcm.py cannot hold them to it: libxaac's output is held to the analyzer's
# within an RMS of HE960_RMS_LSB and a largest difference of HE960_MAX_LSB of 16 bits (libxaac's fixed point against the analyzer's floats: 0.7 to 0.9 LSB RMS on the mono-source streams, up to 1.6 on the
# pairs, whose second channel adds to the RMS over both), unless
# the entry gives its own bounds and the reason. The bounds of an entry hold the part with SBR; the core part before the first header is held to the default bounds apart (HE960_PS_CORE_MAX_LSB for the parametric stereo files). FDK AAC 2.0.2, run as a black box by hand, agrees with the analyzer to 0.3 to 0.5 LSB on the mono-channel streams of the conformance set where
# libxaac differs (docs/development.md, "AAC Main, LTP and ER conformance"). The conformance streams are downloaded by --conformance (tests/conformance/aac-conformance.json).
HE960_RMS_LSB = 2.0
HE960_MAX_LSB = 25
HE960_PS_CORE_MAX_LSB = 120
HE960_PS_CHECKS = "parametric stereo with procedure Rb or 34 bands: libxaac and FDK AAC 2.0.2 agree with each other and differ from the analyzer by 0.2 % to 0.5 % of the signal's RMS (the 34 bands libxaac maps to 20, docs/formats/aac.md); the cause of the rest is unverified"
PAIR = "hand-built SBR data of a channel pair (or parametric stereo over a mono core), whose envelopes start at 12 and do not vary: the second channel of libxaac's output is about four times as loud as the analyzer's (the first channel agrees within 1 LSB RMS), and FDK AAC 2.0.2's two channels equal each other at levels between the two; the mono files of the same model agree within 1 LSB (sbr-960-crossover, sbr-crossover-rises), and so do FFmpeg and the analyzer at 1,024 samples; the cause is unverified"
LIBXAAC_I = "SBR with the inverse filtering and limiter settings of the conformance stream `i`: libxaac's output differs from the analyzer's by up to 0.3 % of the signal's RMS while FDK AAC 2.0.2's equals the analyzer's to 0.4 LSB; the cause in libxaac is unverified"
HE960 = {
    "sbr-960-stereo.m4a": (PAIR, 30, 400), "ps-960.m4a": (PAIR, 10, 50), "sbr-960-crossover.m4a": None, "sbr-crossover-rises.m4a": None, "implicit-sbr.m4a": (PAIR, 5, 80),
    **{f"al960_sbr_{kind}_{rate}_{n}.mp4": None for kind in ("e", "gh", "s") for rate in (32, 44, 48) for n in (1, 2)},
    **{f"al960_sbr_qmf_{rate}_1.mp4": None for rate in (32, 44, 48)},
    # These files agree within the default bounds on their SBR part. Their core part (the blocks before the first SBR header and the frames until the first ps_data that codes across frequency, which the
    # analyzer writes as the core and the measurements leave out) differs from libxaac's in bursts of one or two blocks (RMS 1.1 to 1.7 over the part, largest 54 to 112: HE960_PS_CORE_MAX_LSB); FDK AAC 2.0.2 agrees with the analyzer to 0.32 LSB RMS there on ps_00 (docs/development.md), so libxaac is the outlier.
    **{f"al960_sbr_ps_0{n}.mp4": None for n in (0, 1, 2, 4, 5)},
    **{f"al960_sbr_i_{rate}_{n}.mp4": (LIBXAAC_I, 13, 100) for rate in (32, 44, 48) for n in (1, 2)},
    "al960_sbr_ps_03.mp4": (HE960_PS_CHECKS, 13, 120),
    "al960_sbr_ps_06.mp4": (HE960_PS_CHECKS, 29, 260),
}

# The files FFmpeg's decoder decodes nothing of (observed with FFmpeg 8.0.1), each with the reason. The stale-entry rule of docs/development.md holds both ways: a file in the table
# that FFmpeg now decodes fails the run, and a file that FFmpeg decodes nothing of and that is in no table fails it.
FF_ER_TOOLS = ("FFmpeg refuses to open the decoder for this error resilient track (\"Not yet implemented in FFmpeg\"): the track's syntax uses an error resilience tool FFmpeg's decoder "
               "has none of")
FF_ER_LTP = "FFmpeg refuses to open the decoder for this error resilient track with long-term prediction (\"Function not implemented\", ER AAC LTP, object type 19)"
FF_ELD_SBR = ("FFmpeg refuses to open the decoder for this enhanced low delay track (\"Not yet implemented in FFmpeg\"): the track's syntax uses a tool FFmpeg's decoder has none of; "
              "the track carries low-delay SBR, and eld.m4a and eld-mono-plain.m4a, which have none, decode")
# The files FFmpeg decodes only the first part of, each with what was observed: the positions it leaves out (the analyzer's own) are printed with the reason.
FFMPEG_STOPS_EARLY = {
    "zero-bytes-after-every-frame.aac": "observed with ffmpeg 8.0.1: it decodes the first four of the eight frames and stops, where it decodes all eight of the file without the zero bytes, so the last four have no reference here",
}

FFMPEG_NOTHING = {
    **{name: FF_ELD_SBR for name in ("xaac-eld-v2-32-480.m4a", "xaac-eld-v2-44-512.m4a", "xaac-eld-v2-48-480.m4a", "xaac-eld-v2-48-512.m4a", "xaac-eld-v2-decorr-1.m4a", "xaac-eld-v2-decorr-2.m4a", "xaac-eld-v2-frame-length.m4a", "xaac-eld-v2-header-differs.m4a", "xaac-eld-v2-no-configuration.m4a", "xaac-eld-v2-payload-cut.m4a", "xaac-eld-v2-payloads.m4a", "xaac-eld-v2-reserved-resolution.m4a", "xaac-eld-v2-split-frame.m4a", "xaac-eld-v2-tree-5151.m4a", "xaac-eld-v2-unit-lost.m4a", "apple-aacg-m4a-default-b24-st44.m4a", "apple-aacg-m4a-default-b64-st44.m4a", "apple-aacg-m4a-dual-b32-st44.m4a")},
    **{name: FF_ELD_SBR for name in ("eld-sbr-crc.m4a", "eld-sbr-downsampled.m4a", "eld-sbr-mono-480.m4a", "eld-sbr-mono-480-fixfix4.m4a", "eld-sbr-mono-fixfix.m4a", "eld-sbr-mono-ldtran.m4a", "eld-sbr-stereo.m4a",
                                     "eld-sbr-truncated.m4a", "eld-sbr-unfilled-bands.m4a")},
    "zero-bytes-between-frames.aac": "observed with ffmpeg 8.0.1: FFmpeg refuses to open the file (\"Invalid data found when processing input\"): one or two zero bytes lie between its ADTS frames",
    **{name: "observed with ffmpeg 8.0.1: FFmpeg's decoder does not implement the error resilient channel configuration (\"Unknown ER channel configuration " + name[-6:-4] + " is not implemented\")" for name in ("er-lc-channel-configuration-13.m4a", "er-lc-channel-configuration-14.m4a", "er-ld-channel-configuration-13.m4a")},
    "adif.aac": "FFmpeg refuses to open the file (\"End of file\"): an ADIF stream, which its AAC demuxer does not read",
    "junk-around.aac": "FFmpeg refuses to open the file (\"Invalid data found when processing input\"): the stream has junk before it and after it",
    "coupling.aac": "FFmpeg's decoder does not allocate a coupling channel element (\"channel element 2.0 is not allocated\"), and every block of the file holds one",
    "ltp-dependent-coupling.aac": "FFmpeg's decoder does not allocate a coupling channel element (\"channel element 2.0 is not allocated\"), and every block of the file holds one",
    "crc-blocks.aac": "FFmpeg's decoder rejects every block (\"Reserved bit set\", \"Prediction is not allowed in AAC-LC\"); the cause is not established",
    "crc-blocks-damaged.aac": "FFmpeg's decoder rejects every block (\"Reserved bit set\", \"Prediction is not allowed in AAC-LC\"); the cause is not established",
    "crc-blocks-audible.aac": ("observed with ffmpeg 8.0.1: FFmpeg's decoder rejects the blocks (\"Reserved bit set\", \"Number of bands (20) exceeds limit (4)\"), which are its own encoder's, "
                               "from ffmpeg-mono-faststart.m4a: it does not get at the blocks of a protected frame of several"),
    **{name: FF_ER_TOOLS for name in (
        "er-hcr-length-mismatch.m4a", "er-hcr-no-codewords-length.m4a", "er-hcr-no-segment.m4a", "er-hcr-reserved-lengths.m4a", "er-lc-960-pair-all-tools.m4a", "er-lc-hcr.m4a",
        "er-lc-pair-all-tools.m4a", "er-lc-rvlc.m4a", "er-lc-twin-tools.m4a", "er-lc-virtual-codebooks.m4a", "er-ld-480-all-tools.m4a", "er-ld-480-rvlc.m4a", "er-ld-51.m4a",
        "er-ld-512-all-tools.m4a", "er-ld-512-hcr.m4a", "er-ld-512-pair-all-tools.m4a", "er-ld-lag-after-loss.m4a", "er-ld-twin-tools.m4a", "er-rvlc-forbidden-codeword.m4a",
        "er-rvlc-length-mismatch.m4a", "er-rvlc-reverse-gain.m4a", "er-virtual-codebook-value.m4a")},
    **{name: FF_ER_LTP for name in ("er-ltp-960-mono.m4a", "er-ltp-960-pair-all-tools.m4a", "er-ltp-mono.m4a", "er-ltp-pair-all-tools.m4a", "er-ltp-twin-plain.m4a", "er-ltp-twin-tools.m4a")},
}

# The files outside LIBXAAC_ER that libxaac's test decoder writes no sample of (observed with the build of the pinned commit), each with the reason: the files of LIBXAAC_ER go
# through their own table above. The same rule, both ways.
LX_OBJECT = "AAC {} (libxaac's test decoder reports \"Audio object type is not supported\" at initialization or, for the first block, \"Input bytes insufficient for decoding\"): it decodes AAC LC only"
LX_MAIN = LX_OBJECT.format("Main")
LX_LTP = LX_OBJECT.format("LTP")
LX_SYNC = "libxaac's test decoder loses ADTS synchronization at the start (\"ADTS syncronization is lost. Re-syncing\") and writes no sample"
LIBXAAC_NOTHING = {
    **{name: ELD_MPS_LIBXAAC_LEVEL for name in ("eld-mps-smoothing-480.m4a", "eld-mps-temporal-shaping-512.m4a")},
    "windows-hev2-adts-sinkwriter-st44.aac": "the headers state the output rate, so libxaac reads the blocks with the wrong tables (aac.header-rate-not-core)",
    **{name: "a coupling channel element, which libxaac's test decoder does not take (it writes no sample)" for name in ("coupling-dependent-after-tns-pce.aac", "coupling-dependent-before-tns-pce.aac", "coupling-gain-elements-pce.aac", "coupling-short-windows-pce.aac", "coupling-unsigned-pce.aac", "coupling-window-mismatch-pce.aac")},
    **{name: LX_MAIN for name in ("main-prediction-bands.aac", "main-prediction-crc-failed.aac", "main-prediction-gap.aac", "main-prediction-overdue.aac", "main-prediction-reset-cycle.aac",
                                  "main-prediction-reset-group-invalid.aac", "main-prediction-short.aac", "main-prediction.aac", "main-tns-order-20.aac", "ffmpeg-main-mono.m4a",
                                  "ffmpeg-main-no-noise.aac", "ffmpeg-main.aac")},
    **{name: LX_LTP for name in ("ltp-crc-failed.aac", "ltp-gap.aac", "ltp-lags.aac", "ltp-tns-noise.aac", "ltp.aac", "ffmpeg-ltp.aac")},
    "sbr-in-frames-failing-crc.aac": "every frame fails its CRC, which libxaac's test decoder answers with \"ADTS Header CRC failed. Re-syncing\" and no sample",
    "streams-limited.aac": "the stream holds more channels than libxaac's test decoder takes (\"No. of channels in stream greater than max channels defined\", a fatal error: exit status 1)",
    "faac-3.0-drc-adts.aac": LX_SYNC,
    "faac-3.0-drc.m4a": LX_SYNC,
    "ffmpeg-mp3.mp4": "the track holds MP3, not AAC: FFmpeg cannot copy it into ADTS for libxaac's test decoder",
    "zero-bytes-after-every-frame.aac": ("zero bytes follow the first ADTS frame, and libxaac's test decoder reports \"Audio object type is not supported\" at initialization and writes no sample "
                                         "(where the first run lies later, as in zero-bytes-between-frames.aac, it stops there with \"ADTS syncronization is lost. Re-syncing\")"),
}

# Each entry says what differs: "positions", positions that only one of the two decodes (a block the analyzer refuses, or one FFmpeg refuses), and the samples the two share then
# differ too, since FFmpeg reads such a block its own way.
# Files whose output FFmpeg's decoder differs from the analyzer's, with the reason. The analyzer follows libxaac (docs/design/lossy-decoders.md, decision 1); the differences are
# in what the specification leaves to the decoder and the hand-built files exercise.

DIFFERENCES = {
    "eld-mps-smoothing-480.m4a": ("samples", ELD_MPS_NO_SBR),
    "eld-mps-temporal-shaping-512.m4a": ("samples", ELD_MPS_NO_SBR),
    "windows-hev2-adts-sinkwriter-st44.aac": ("samples", "the headers state the output rate, so the blocks are read with the wrong tables: the analyzer loses 27 of its 32 blocks and reads the other five with the wrong tables (aac.header-rate-not-core), and FFmpeg writes what it makes of them"),
    "coupling-extreme-gain-pce.aac": ("samples", "a gain element sum of -480 at the largest scale: a gain of 2^480, beyond a float: FFmpeg's float output overflows where the analyzer holds the gain to 10^8 (CouplingGainLimit) and its spectra to 10^30"),
    "coupling-element-tags-pce.aac": ("samples", "a coupling channel element whose targets have element instance tag 1: FFmpeg's decoder couples to the elements of tag 0 only, so its output has no coupling in the single channel element and the pair (every other coupling-*-pce.aac file, whose targets have tag 0, equals it)"),
    "ltp-960.m4a": ("samples", "long-term prediction over frames of 960 samples, which FFmpeg 6.1.1's decoder does not follow (its output grows by a factor of about 50 a block and overflows by the eighth block), where the "
                               "analyzer's output is stable and follows the standard's N = 1,920 formulas (4.6.7.3)"),
    "elements-order-changes.aac": ("samples", "the only block both decoders output is the first: every later one changes the order of the elements and is withheld (aac.layout-changed); the first block's left half takes its own Kaiser-Bessel derived shape (4.6.11.3.2), where FFmpeg starts with the sine window, as in FIRST_BLOCK_KBD, so it differs in that block alone"),
    "stereo-tool-order.aac": ("ranges", "intensity bands under ms_mask_present 2, which FFmpeg's decoder inverts where 4.6.8.2.3 inverts under mask 1 alone (block 1, up to 0.03 of full scale), and noise substitution, "
                                         "where each decoder draws its own noise (blocks 5 to 14); the second channel of the blocks with mid/side flags over the first channel's noise equals the one without them in both decoders"),
    "tns-order-above-12.aac": ("positions", "a TNS filter of an order above 12, which FFmpeg's decoder refuses (the analyzer takes its first 12 coefficients, 4.6.9.3, Table 4.174): FFmpeg decodes the blocks of order 12 only"),
    "main-prediction-largest.aac": ("samples", "the largest quantized values in every predicted line of AAC Main: the floats of both decoders reach 10^10 of full scale, where they differ in their last bits by up to 10^10 of the output's own size"),
    "main-tns-order-20.aac": ("positions", "a TNS filter of order 31 in AAC Main, which FFmpeg's decoder refuses (the analyzer takes its first 20 coefficients, 4.6.9.3, Table 4.174): FFmpeg decodes the blocks of order 20 and below only"),
    "main-prediction-reset-group-invalid.aac": ("samples", "predictor reset groups 0 and 31, which FFmpeg's decoder refuses (\"Invalid Predictor Reset Group.\"): it drops 4 of the 6 blocks and outputs the two with the groups 5 and 7 one after the other, from the state of a stream that holds them alone, "
                                                          "which is the analyzer's output for those two blocks decoded alone (largest difference 2 x 10^-12); the analyzer decodes the four invalid blocks with no group reset and their predictors carry on into the two, so the output of the file differs by up to 1.6 x 10^-5, the size of the file's own samples (peak 1.5 x 10^-5)"),
    "main-prediction.aac": ("absolute", "a hand-built file of patterned values with a peak of 0.4 to 2 LSB of 16 bits: FFmpeg's float decoder and the analyzer differ by 10^-8 to 10^-7 of full scale (about 10^-3 of the file's peak), the noise floor of float arithmetic that the same two decoders show on the ISO reference stream ap01_48 (0.001 LSB of 16 bits), which is over the relative bound a file this quiet gets"),
    "main-prediction-bands.aac": ("absolute", "a hand-built file of patterned values with a peak of 0.4 to 2 LSB of 16 bits: FFmpeg's float decoder and the analyzer differ by 10^-8 to 10^-7 of full scale (about 10^-3 of the file's peak), the noise floor of float arithmetic that the same two decoders show on the ISO reference stream ap01_48 (0.001 LSB of 16 bits), which is over the relative bound a file this quiet gets"),
    "main-prediction-overdue.aac": ("absolute", "a hand-built file of patterned values with a peak of 0.4 to 2 LSB of 16 bits: FFmpeg's float decoder and the analyzer differ by 10^-8 to 10^-7 of full scale (about 10^-3 of the file's peak), the noise floor of float arithmetic that the same two decoders show on the ISO reference stream ap01_48 (0.001 LSB of 16 bits), which is over the relative bound a file this quiet gets"),
    "ltp.aac": ("absolute", "a hand-built file of patterned values with a peak of 0.4 to 2 LSB of 16 bits: FFmpeg's float decoder and the analyzer differ by 10^-8 to 10^-7 of full scale (about 10^-3 of the file's peak), the noise floor of float arithmetic that the same two decoders show on the ISO reference stream ap01_48 (0.001 LSB of 16 bits), which is over the relative bound a file this quiet gets"),
    "ltp-lags.aac": ("absolute", "a hand-built file of patterned values with a peak of 0.4 to 2 LSB of 16 bits: FFmpeg's float decoder and the analyzer differ by 10^-8 to 10^-7 of full scale (about 10^-3 of the file's peak), the noise floor of float arithmetic that the same two decoders show on the ISO reference stream ap01_48 (0.001 LSB of 16 bits), which is over the relative bound a file this quiet gets"),
    "ltp-feedback-growth.aac": ("samples", "long-term prediction that feeds its output back at a gain of 1.37 in every block for 259 blocks: FFmpeg's float output overflows to infinity and NaN near block 210, where the analyzer holds the spectrum to 10^18 and its output stays finite"),
    "tns-overflow.aac": ("samples", "a TNS filter on the largest scalefactors: FFmpeg's float decoder overflows to infinity and NaN, the analyzer saturates the spectrum"),
    "corrupt-soft.aac": ("positions ranges", "raw data blocks with more channel streams than the stream's configuration states: the analyzer does not decode them (decode.frame-invalid), FFmpeg decodes the channels it can; both output the frame with a scalefactor of 270 (aac.scalefactor-out-of-range) and its overlap, at positions 10,240 to 12,287, where the analyzer's samples reach 2.0 x 10^6 of full scale and FFmpeg's stay at 6 x 10^-6: the analyzer clamps it to the 255 of 4.6.2.3.2 and decodes with the gain 2^38.75 that range allows, where FFmpeg rejects the access unit; the rest of the file agrees"),
    "window-sequences-invalid.aac": ("ranges", "five windows whose slopes do not match those of the window before: FFmpeg windows those transitions differently, in the blocks that hold them and the "
                                                "block after (a copy of the file 1,000 times as loud differs from FFmpeg's by up to 0.02 of full scale there and from libxaac's by 1 LSB at the most, so the analyzer follows libxaac; "
                                                "this file's own peak, -88 dBFS, is 1.3 LSB of 16 bits, too quiet for libxaac's output to show it)"),
    "er-ld-512-plain.m4a": ("samples", "long-term prediction in ER AAC LD (the file's long blocks use it): FFmpeg 6.1.1's output differs from the analyzer's by up to 2.3 x 10^-6 of full scale, "
                                      "where the analyzer's output equals the ISO/IEC 14496-26 reference waveforms of ER AAC LD streams with long-term prediction (er_ad1000_22: RMS 0.006 LSB of 16 bits)"),
    "er-ld-480-plain.m4a": ("samples", "frames of 480 samples of ER AAC LD, which FFmpeg 6.1.1 decodes far from the ISO/IEC 14496-26 reference waveform of er_ad1100np_22 (an RMS of 6,891 LSB of 16 bits, where the "
                                      "analyzer's output is within 0.0014 LSB): the file's own differences are of the same cause, and it uses long-term prediction as well"),
    "er-ld-480-no-prediction.m4a": ("samples", "frames of 480 samples of ER AAC LD, which FFmpeg 6.1.1 decodes far from the ISO/IEC 14496-26 reference waveform of er_ad1100np_22 (an RMS of 6,891 LSB of 16 bits, where "
                                               "the analyzer's output is within 0.0014 LSB)"),
    "sbr-in-one-block.aac": ("absolute ranges", "a raw data block with SBR data in a stream whose first block holds none, so that it stays AAC LC: FFmpeg reads the SBR data and its output differs in that block and the next "
                                        "by up to 0.06 of full scale, where the analyzer decodes the core (the first block decides, aac.sbr-data-sparse); the file's own peak is 7.7e-6 of full scale, so the design's absolute bounds hold it, with the later blocks within them (1e-5)"),
    "sbr-in-three-blocks.aac": ("absolute ranges", "raw data blocks with SBR data in a stream whose first block holds none, so that it stays AAC LC: FFmpeg reads the SBR data of the first of them (its output differs in that block and the next), where the analyzer decodes the core "
                                           "(the first block decides, aac.sbr-data-sparse); the file's own peak is 7.7e-6 of full scale, so the design's absolute bounds hold it, with the later blocks within them (1e-5)"),
    "sbr-in-all-but-first-block.aac": ("absolute ranges", "SBR data in every block but the first, which decides: the stream stays AAC LC at the core rate, and FFmpeg's output differs in every block that holds SBR data (all but the first); the file's own peak is 7.7e-6 of full scale, so the design's absolute bounds hold it"),
    "sbr-lc-decided-broken-grid.aac": ("absolute ranges", "SBR payloads in every block but the first, which decides: the stream stays AAC LC at the core rate and the analyzer never uses a payload (the sixth one's grid breaks a rule, and no block is lost), where FFmpeg reads the SBR data from the second block on and its output differs in the blocks before the one whose grid breaks a rule (the second to the fifth)"),
    "sbr-in-frames-failing-crc.aac": ("samples", "SBR data in frames that all fail their CRC: the analyzer takes no evidence from them and stays AAC LC at the core rate; FFmpeg checks no CRC and decodes HE-AAC at twice "
                                                 "the rate, so it has twice the samples and the ones both have differ"),
}

# A "samples" waiver covers the whole file, and the reason printed says so.
DIFFERENCES = {name: (kind, f"{reason}; this waiver covers the whole file" if kind == "samples" else reason) for name, (kind, reason) in DIFFERENCES.items()}


# The kinds of DIFFERENCES: "samples" (every block of the file differs: the waiver covers FFmpeg's comparison whole, and the reason says why), "ranges" (the samples differ in the
# positions DIFFERENCE_RANGES lists and agree outside them), "positions" (one decoder outputs positions the other does not; the positions both output agree, or differ in
# DIFFERENCE_RANGES) and "absolute" (the relative bounds of a quiet file fail and the design's absolute ones hold). "absolute ranges" and "positions ranges" combine them.
# DIFFERENCE_RANGES: the positions [first, end), end exclusive, at the coded stage, that a "ranges" or "positions" entry leaves out of the comparison with FFmpeg. A difference outside
# them fails, and a range the bound does not need (with every other range left out) fails as stale.
RANGE_UNIT = 1024
DIFFERENCE_RANGES = {
    "stereo-tool-order.aac": [[1024, 3072], [5120, 15360]],
    "window-sequences-invalid.aac": [[0, 3072], [4096, 5120], [6144, 9216], [10240, 11264]],
    "sbr-in-one-block.aac": [[4096, 6144]],
    "sbr-in-three-blocks.aac": [[1024, 3072]],
    "sbr-in-all-but-first-block.aac": [[1024, 10240]],
    "sbr-lc-decided-broken-grid.aac": [[1024, 6144]],
    "corrupt-soft.aac": [[10240, 12288]],
}
# The first position of FFmpeg's output at the coded stage for the files whose output differs too much for find_start to find it (it searches, and an entry's differences would
# make it settle on another alignment): 0 for ADTS.
DIFFERENCE_START = {"sbr-in-one-block.aac": 0, "sbr-in-three-blocks.aac": 0, "sbr-in-all-but-first-block.aac": 0, "sbr-lc-decided-broken-grid.aac": 0, "stereo-tool-order.aac": 0, "window-sequences-invalid.aac": 0}


def conformance_files(cache):
    """The al960_sbr_* streams of the conformance manifest, downloaded into cache (checked against their SHA-256, ISO's site first, then the private repository's copy)."""
    import downloads
    import urllib.parse
    manifest = json.loads((ROOT / "tests" / "conformance" / "aac-conformance.json").read_text())
    cache.mkdir(parents=True, exist_ok=True)
    out = []
    for sample in manifest["samples"]:
        if sample["file"].startswith("al960_sbr_"):
            downloads.fetch([sample["url"], downloads.private(urllib.parse.quote(sample["private"]))], sample["sha256"], cache / sample["file"])
            out.append(cache / sample["file"])
    return sorted(out)


def default_files():
    # The hand-built error resilient files (aac_er_fixtures.py) are MP4 files of tests/fixtures/mp4, whose names start with "er-"; those of frames of 960 samples (aac_960_fixtures.py) start
    # with "lc-960-" and "ltp-960".
    mp4 = [p for pattern in ("er-*", "eld*", "lc-960-*", "ltp-960*", "sbr-960-*", "ps-960*", "sbr-crossover-rises*", "implicit-sbr*") for p in (FIXTURES / "mp4").glob(pattern) if p.suffix in EXTENSIONS]
    return sorted([p for p in (FIXTURES / "aac").rglob("*") if p.suffix in EXTENSIONS] + mp4)


# Channel configuration 7 has two front pairs; FFmpeg takes such a stream for a wrongly labeled 7.1 with side speakers and reorders its channels unless told to follow the specification.
FFMPEG_STRICT = {"09_channels-7_1_front_wide.m4a"}


# FFmpeg's decoder refuses a sampling rate given by the escape value ("invalid sampling rate index 15", observed with ffmpeg 8.0.1), so it reads a copy whose AudioSpecificConfig names the
# index whose band tables the rate takes (ISO/IEC 14496-3 Table 4.87): 44,100 Hz for 37,800. The samples do not depend on the rate otherwise,
# and copies that name 48,000 or 32,000 Hz decode the same, so the comparison does not prove the mapping. The values are the configuration's bytes and the
# copy's, of the same length (the zero bytes after the two that are read are ignored).
FFMPEG_CONFIGURATION = {"01_lc-rate_escape_37800.m4a": (bytes.fromhex("178049d408"), bytes.fromhex("1208000000"))}


def configuration_copy(path, folder):
    """The file, or its copy with the FFMPEG_CONFIGURATION bytes; None where the file does not hold them once."""
    if path.name not in FFMPEG_CONFIGURATION:
        return path
    old, new = FFMPEG_CONFIGURATION[path.name]
    data = path.read_bytes()
    if data.count(old) != 1:
        return None
    copy = folder / path.name
    copy.write_bytes(data.replace(old, new))
    return copy


def decode_ffmpeg(ffmpeg, path, adapted=True):
    strict = ["-strict", "1"] if adapted and path.name in FFMPEG_STRICT else []
    with tempfile.TemporaryDirectory() as folder:
        if adapted:
            path = configuration_copy(path, pathlib.Path(folder))
            if path is None:
                return None
        return run_ffmpeg(ffmpeg, strict, path)


def run_ffmpeg(ffmpeg, strict, path):
    result = subprocess.run([ffmpeg, "-v", "error", *strict, "-i", str(path), "-ignore_editlist", "1", "-f", "f32le", "-acodec", "pcm_f32le", "-"], capture_output=True)
    return result.stdout if result.returncode == 0 and result.stdout else None


# FFmpeg's channel order for more than two channels is the WAV one.
WAV_ORDER = ["front left", "front right", "front center", "LFE", "back left", "back right", "front left of center", "front right of center", "back center",
             "side left", "side right"]


# The decoder's PCM carries no channel layout for a stream whose channels come from a program config element; these files' layout is the one their manifests state.
PCE_LAYOUTS = {name: ["front center", "front left", "front right"] for name in ("coupling-targets-pce.aac", "coupling-shared-list-pce.aac", "coupling-element-tags-pce.aac", "coupling-silent-target-pce.aac")}
PCE_LAYOUTS["pce-6-1.aac"] = ["front center", "front left", "front right", "back left", "back right", "back center", "LFE"]
# FFmpeg orders two back pairs as a 7.1. It names no layout for a side pair beside a back center (faac-3.2-6.0-adts), whose channels it leaves in the elements' order.
PCE_LAYOUTS["faac-3.2-7.1-tags-swapped.aac"] = PCE_LAYOUTS["faac-3.2-7.1-adts.aac"] = ["front center", "front left", "front right", "side left", "side right", "back left", "back right", "LFE"]


# FFmpeg names the surround pair of channel configuration 11 back left and back right ("6.1(back)"), where the analyzer names it side left and side right, and so orders it
# before the rear center (ffprobe_channel_layout of mp4/channel-configuration-11): the channels of these files are ordered by FFmpeg's names.
FFMPEG_BACK_PAIR = {"er-lc-channel-configuration-11.m4a", "er-ld-channel-configuration-11.m4a"}


def ffmpeg_layout(path, layout):
    return [name.replace("side", "back") for name in layout] if layout and path.name in FFMPEG_BACK_PAIR else layout


def to_ffmpeg_order(samples, layout):
    channels = len(layout)
    if channels <= 2 or any(name not in WAV_ORDER for name in layout):
        return samples
    order = sorted(range(channels), key=lambda c: WAV_ORDER.index(layout[c]))
    mapped = array.array("f", [0.0]) * len(samples)
    for frame in range(len(samples) // channels):
        for target, source in enumerate(order):
            mapped[frame * channels + target] = samples[frame * channels + source]
    return mapped


def find_start(analyzer, reference, channels, candidates=(0, 1024, 2112)):
    """The number of analyzer samples before the reference's first one (negative where the reference starts later than the coded stage, as libxaac's does): the candidate, or
    the search from -1,500 to 4,200, with the smallest difference over a stretch."""
    count = min(len(analyzer), len(reference)) // channels
    stretch = min(2048, count // 4) * channels
    middle = (count // 2) * channels
    middle -= middle % channels

    def error(lag):
        start = middle + lag * channels
        if start + stretch > len(analyzer) or middle + stretch > len(reference):
            return math.inf
        return sum((analyzer[start + i] - reference[middle + i]) ** 2 for i in range(0, stretch, 3))

    best = min(candidates, key=error)
    energy = sum(reference[middle + i] ** 2 for i in range(0, stretch, 3)) if middle + stretch <= len(reference) else 0.0
    if error(best) > 1e-4 * energy + 1e-9:
        best = min(range(-1500, 4200), key=error)
    return best


def read_wav(path):
    """The 16-bit samples of the data chunk of a WAVE file (xaacdec writes one, with a header of 44 bytes that are no samples), or None."""
    data = pathlib.Path(path).read_bytes()
    if data[:4] != b"RIFF" or data[8:12] != b"WAVE":
        return None
    at = 12
    while at + 8 <= len(data):
        size = int.from_bytes(data[at + 4:at + 8], "little")
        if data[at:at + 4] == b"data":
            body = data[at + 8:at + 8 + size]
            body = body[:len(body) // 2 * 2]
            values = array.array("h")
            values.frombytes(body)
            return values
        at += 8 + size + (size & 1)
    return None


def libxaac_rms(mine, values, channels, lag):
    """The RMS and the largest of the difference in LSB of 16 bits between the analyzer's floats, rounded to nearest, and libxaac's samples over what both have, leaving out the first
    and the last 4,096 samples and every sample where either side is at full scale (libxaac wraps around there)."""
    total, count, largest = libxaac_sums(mine, values, channels, lag)
    return (math.sqrt(total / count) if count else 0.0), largest


def libxaac_sums(mine, values, channels, lag):
    """The sum of squares, the count and the largest of what libxaac_rms takes the RMS of, so that the runs of a stream with withheld frames add up to one RMS."""
    total = 0.0
    count = 0
    largest = 0
    begin = max(lag, 0) + 4096
    end = min(len(mine) // channels, len(values) // channels + lag) - 4096
    for position in range(begin, end):
        source = position - lag
        for c in range(channels):
            analyzer = mine[position * channels + c] * 32768.0
            reference = values[source * channels + c]
            if abs(analyzer) >= 32767.0 or abs(reference) >= 32767:
                continue
            difference = abs(math.floor(analyzer + 0.5) - reference)
            largest = max(largest, difference)
            total += difference * difference
            count += 1
    return total, count, largest


def libxaac_difference(mine, values, channels, lag, first=0, runs=None):
    """The blocks of 1,024 samples where the analyzer's floats, rounded to 16 bits, differ from libxaac's samples by more than LIBXAAC_MAX_LSB, and the largest difference over the file
    (the samples where either side is at full scale left out, as compare_pcm.py leaves them). The blocks are those of the stream's positions: runs (the PCM description's
    [position, length] of what the analyzer wrote) places each run of floats, where it withholds or loses frames."""
    blocks = set()
    largest = 0
    offset = 0
    for run_position, length in runs or [[0, len(mine) // channels]]:
        for index in range(max(lag, first, run_position) - run_position, length):
            position = run_position + index
            source = position - lag
            if source * channels + channels > len(values):
                break
            for c in range(channels):
                analyzer = mine[(offset + index) * channels + c] * 32768.0
                reference = values[source * channels + c]
                if abs(analyzer) >= 32767.0 or abs(reference) >= 32767:
                    continue
                difference = abs(math.floor(analyzer + 0.5) - reference)
                largest = max(largest, difference)
                if difference > LIBXAAC_MAX_LSB:
                    blocks.add(position // 1024)
        offset += length
    return sorted(blocks), largest


USAC_UNIT_PAD = 4


def decoder_specific_info(stsd):
    """The DecoderSpecificInfo of the sample entry's esds box, by walking its descriptors (ISO/IEC 14496-1 6.2.6): a tag byte, a length of seven bits a byte, then the body. A search for
    the tag bytes would stop at a bit rate of the DecoderConfigDescriptor that holds them."""
    at = stsd.index(b"esds") + 8
    for tag, fixed in ((3, 3), (4, 13), (5, 0)):
        if stsd[at] != tag:
            raise SystemExit(f"esds: descriptor {stsd[at]} where {tag} belongs")
        at += 1
        length = 0
        while True:
            length = length << 7 | stsd[at] & 0x7F
            at += 1
            if not stsd[at - 1] & 0x80:
                break
        if tag == 5:
            return stsd[at:at + length]
        at += fixed


def er_inputs(path, base):
    """What xaacdec's MP4 mode reads for an MP4 file of one error resilient track: the AudioSpecificConfig followed by the access units, and the metadata file that lists their sizes
    (xaacdec takes no ADTS for these types, which have no ADTS form). The boxes are walked here, not by the analyzer."""
    data = path.read_bytes()

    def children(start, end):
        at = start
        while at + 8 <= end:
            size = int.from_bytes(data[at:at + 4], "big")
            yield data[at + 4:at + 8].decode("latin-1"), at + 8, at + size
            at += size

    def find(start, end, names):
        for name, a, b in children(start, end):
            if name == names[0]:
                return (a, b) if len(names) == 1 else find(a, b, names[1:])
        raise SystemExit(f"{path}: no {names[0]} box")

    start, end = find(0, len(data), ["moov", "trak", "mdia", "minf", "stbl"])
    tables = {name: (a, b) for name, a, b in children(start, end)}
    esds = data[tables["stsd"][0] + 8:tables["stsd"][1]]
    config = decoder_specific_info(esds)
    at = tables["stsz"][0]
    count = int.from_bytes(data[at + 8:at + 12], "big")
    sizes = [int.from_bytes(data[at + 12 + 4 * i:at + 16 + 4 * i], "big") for i in range(count)]
    at = tables["stsc"][0]
    runs = [tuple(int.from_bytes(data[at + 8 + 12 * i + 4 * j:at + 12 + 12 * i + 4 * j], "big") for j in range(3)) for i in range(int.from_bytes(data[at + 4:at + 8], "big"))]
    at = tables["stco"][0]
    offsets = [int.from_bytes(data[at + 8 + 4 * i:at + 12 + 4 * i], "big") for i in range(int.from_bytes(data[at + 4:at + 8], "big"))]
    # xHE-AAC (audio object type 42, escaped: 31 then 10): libxaac stops a unit after the first with -1 ("error unlisted" in xaacdec) when a channel stream's section data would
    # start within 3 bytes of the unit's end and the unit is the largest so far (ixheaacd_fd_channel_stream, ixheaacd_spectrum_dec.c; the first unit is never checked). Four zero bytes
    # appended to each unit after the first are never read and keep the read pointer clear of it; the sizes of the metadata are the padded ones.
    is_usac = config[0] >> 3 == 31 and ((config[0] & 7) << 3 | config[1] >> 5) == 10
    out = bytearray(config)
    index = 0
    padded = []
    for chunk, offset in enumerate(offsets):
        per = [r for r in runs if r[0] <= chunk + 1][-1][1]
        for _ in range(per):
            if index >= count:
                break
            unit = data[offset:offset + sizes[index]]
            if is_usac and index > 0:
                unit += bytes(USAC_UNIT_PAD)
            padded.append(len(unit))
            out += unit
            offset += sizes[index]
            index += 1
    sizes = padded
    raw = base / "xaac-er.raw"
    raw.write_bytes(bytes(out))
    meta = base / "xaac-er.meta"
    meta.write_text(f"-dec_info_init:{len(config)}\n-g_track_count:1\n-ia_mp4_stsz_entries:{count}\n" + "".join(f"-ia_mp4_stsz_size:{z}\n" for z in sizes))
    return raw, meta


def compare(manifest, reference_file, channels, start, extra=(), fmt="float32", exclude_first=False):
    output = subprocess.run([sys.executable, str(HERE / "compare_pcm.py"), str(manifest), "--reference", str(reference_file), "--reference-format", fmt, "--reference-channels",
                             str(channels), "--reference-first-position", str(start), *(["--exclude", f"0:{FIRST_BLOCK}"] if exclude_first else []), "--json", *extra], capture_output=True, text=True)
    if output.returncode == 2:
        return None, output.stderr.strip()
    result = json.loads(output.stdout)
    if output.returncode == 0:
        return result, None
    worst = max(result["channels"], key=lambda c: c["max"])
    return result, f"outside the bound (largest difference {worst['max']:.3g}, RMS {worst['rms']:.3g}; {result['compared']} positions compared)"


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("files", nargs="*", type=pathlib.Path)
    parser.add_argument("--pcmdump", default=DEFAULT_PCMDUMP)
    parser.add_argument("--ffmpeg", default="ffmpeg")
    parser.add_argument("--libxaac", action="store_true", help="also compare with libxaac's test decoder (built from the pinned commit)")
    parser.add_argument("--keep", type=pathlib.Path, help="keep the dumps and the references in this folder")
    parser.add_argument("--conformance", type=pathlib.Path, nargs="?", const=ROOT / ".cache" / "aac-conformance",
                        help="also take the al960_sbr_* streams of tests/conformance/aac-conformance.json, downloaded into this folder (default .cache/aac-conformance); needs --libxaac")
    args = parser.parse_args(argv)
    files = args.files or default_files()
    if args.conformance is not None and not args.files:
        files += conformance_files(args.conformance)
    xaac = None
    failed = compared = decoded = hand_over = 0
    seen = set()
    seen_ffmpeg_nothing = set()
    seen_adapted = set()
    seen_stops_early = set()
    seen_er = set()
    seen_libxaac_nothing = set()
    with tempfile.TemporaryDirectory() as temporary:
        base = args.keep or pathlib.Path(temporary)
        base.mkdir(parents=True, exist_ok=True)
        if args.libxaac:
            import libxaac_tool
            xaac = libxaac_tool.build(base)
        dump = base / "dump"
        result = subprocess.run(shlex.split(args.pcmdump) + [str(dump)] + [str(f) for f in files], capture_output=True)
        if result.returncode not in (0, 1):
            print(f"PcmDump exits {result.returncode}: {result.stderr.decode('utf-8', 'replace')[-300:]}")
            return 2
        # The measurements run only for the files whose samples left out as "no SBR header" the comparison needs (they cost minutes over the whole set).
        measured = {}
        he960_files = [f for f in files if f.name in HE960]
        if args.libxaac and he960_files:
            measure_dump = base / "dump-measured"
            done = subprocess.run(shlex.split(args.pcmdump) + ["--measure", str(measure_dump)] + [str(f) for f in he960_files], capture_output=True)
            if done.returncode not in (0, 1):
                print(f"PcmDump --measure exits {done.returncode}: {done.stderr.decode('utf-8', 'replace')[-300:]}")
                return 2
            for position, f in enumerate(he960_files):
                listing = measure_dump / f"{position:04d}-{f.name}.pcm.json"
                if listing.exists() and (found := json.loads(listing.read_text())["streams"]):
                    measured[f.name] = (found[0].get("noSbrHeaderSamples", 0), found[0].get("noSbrHeaderLeads", False))
        for number, path in enumerate(files):
            manifest = dump / f"{number:04d}-{path.name}.pcm.json"
            streams = json.loads(manifest.read_text())["streams"] if manifest.exists() else []
            if not streams:
                if path.name in HE960:
                    failed += 1
                    print(f"FAIL {path.name}: listed in HE960, but the analyzer writes no samples for it")
                continue
            decoded += 1
            stream = streams[0]
            if stream.get("streamCodec", "").startswith("HE-AAC") and xaac is not None and path.name in HE960:
                # SBR over frames of 960 samples: FFmpeg decodes the core only, so libxaac is the comparison.
                channels = stream["channels"]
                mine = array.array("f")
                mine.frombytes((dump / stream["pcm"]).read_bytes())
                raw, meta = er_inputs(path, base)
                wav = base / "xaac.wav"
                wav.unlink(missing_ok=True)
                done = subprocess.run([str(xaac), f"-ifile:{raw}", f"-imeta:{meta}", f"-ofile:{wav}", "-mp4:1", "-pcmsz:16", "-peak_limiter_off:1"], capture_output=True)
                values = read_wav(wav) if done.returncode == 0 and wav.exists() else None
                if values is None or len(values) == 0:
                    failed += 1
                    print(f"FAIL {path.name}: libxaac decodes nothing")
                    continue
                # The conformance streams' output starts together (the coded stage), where a short or periodic file's search would find another alignment.
                lag = 0 if path.name.startswith("al960_") else find_start([v * 32768.0 for v in mine], [float(v) for v in values], channels, (0, 220))
                # Each run the analyzer writes is compared at its own position (after a gap it withholds frames that libxaac writes). The first noSbrHeaderSamples of what it writes (checked by noSbrHeaderLeads of PcmDump --measure) are the core upsampled before the
                # stream's first SBR header, which the measurements leave out: they are held to the default bounds apart, and the rest to the entry's, so that the half of a file with SBR is not diluted by the half without.
                left, leads = measured.get(path.name, (0, True))
                if left and not leads:
                    failed += 1
                    print(f"FAIL {path.name}: the samples left out as \"no SBR header\" are not the first written ones (a failed checksum or a trim comes before them), so the core part cannot be placed")
                    continue
                parts = {"core": [0.0, 0, 0, 0], "sbr": [0.0, 0, 0, 0]}
                offset = 0
                for position, length in stream.get("runs") or [[0, len(mine) // channels]]:
                    for kind, begin, end in (("core", 0, min(length, left)), ("sbr", min(length, left), length)):
                        if end > begin:
                            sums = libxaac_sums(mine[(offset + begin) * channels:(offset + end) * channels], values, channels, lag - position - begin)
                            parts[kind][:3] = [parts[kind][0] + sums[0], parts[kind][1] + sums[1], max(parts[kind][2], sums[2])]
                            parts[kind][3] += end - begin
                    left -= min(length, left)
                    offset += length
                reason, rms_bound, max_bound = HE960[path.name] or (None, HE960_RMS_LSB, HE960_MAX_LSB)
                compared += 1
                problems = []
                shown = []
                for kind, (total, count, largest, written) in parts.items():
                    if written and not count:
                        problems.append(f"the {kind} part ({written} samples) is too short to compare")
                        continue
                    if not written:
                        continue
                    rms = math.sqrt(total / count)
                    bounds = (rms_bound, max_bound) if kind == "sbr" else (HE960_RMS_LSB, HE960_PS_CORE_MAX_LSB if path.name.startswith("al960_sbr_ps_") else HE960_MAX_LSB)
                    shown.append(f"{kind} RMS {rms:.2f} LSB, largest {largest}")
                    if rms > bounds[0] or largest > bounds[1]:
                        problems.append(f"the {kind} part differs by an RMS of {rms:.2f} LSB and {largest} at the most (bounds {bounds[0]} and {bounds[1]})")
                    elif kind == "sbr" and reason is not None and rms <= HE960_RMS_LSB and largest <= HE960_MAX_LSB:
                        problems.append("listed in HE960 with a reason, but libxaac agrees within the default bounds")
                if problems:
                    failed += 1
                    print(f"FAIL {path.name}: libxaac: " + "; ".join(problems))
                else:
                    print(f"ok   {path.name} (libxaac, from sample {lag}: {'; '.join(shown)}" + (f"; {reason})" if reason else ")"))
                continue
            if stream.get("streamCodec", "").startswith("xHE-AAC"):
                # The analyzer decodes the frequency domain core of this xHE-AAC stream: crosscheck_usac_pcm.py compares it with ISO's reference waveforms and libxaac.
                hand_over += 1
                print(f"ok   {path.name} (decoded as {stream['streamCodec']}: compared by crosscheck_usac_pcm.py)")
                continue
            if stream.get("streamCodec", "").startswith("HE-AAC"):
                # The analyzer decodes SBR (and parametric stereo) for this stream: its output is not the core's, and crosscheck_he_aac_pcm.py compares it.
                hand_over += 1
                print(f"ok   {path.name} (decoded as {stream['streamCodec']}: compared by crosscheck_he_aac_pcm.py)")
                continue
            channels = stream["channels"]
            mine = array.array("f")
            mine.frombytes((dump / stream["pcm"]).read_bytes())
            problems = []
            note = ""
            if xaac is not None and path.name in LIBXAAC_ER:
                seen_er.add(path.name)
                # The error resilient files go to xaacdec's MP4 mode, whatever FFmpeg does with them; the ones it cannot decode are listed in LIBXAAC_ER with the reason.
                reason = LIBXAAC_ER[path.name]
                raw, meta = er_inputs(path, base)
                wav = base / "xaac.wav"
                wav.unlink(missing_ok=True)
                done = subprocess.run([str(xaac), f"-ifile:{raw}", f"-imeta:{meta}", f"-ofile:{wav}", "-mp4:1", "-pcmsz:16", "-peak_limiter_off:1"], capture_output=True)
                values = read_wav(wav) if done.returncode == 0 and wav.exists() else None
                if reason is not None:
                    if values is None or len(values) == 0:
                        print(f"ok   {path.name} (libxaac decodes nothing: {reason})")
                    else:
                        failed += 1
                        print(f"FAIL {path.name}: listed in LIBXAAC_ER as undecoded by libxaac, but it decodes it")
                elif values is None or len(values) == 0:
                    failed += 1
                    print(f"FAIL {path.name}: libxaac decodes nothing")
                elif path.name in LIBXAAC_ER_NOT_COMPARED:
                    if int.from_bytes(wav.read_bytes()[22:24], "little") == channels and len(values) // channels == len(mine) // channels:
                        failed += 1
                        print(f"FAIL {path.name}: listed in LIBXAAC_ER_NOT_COMPARED, but libxaac writes the analyzer's channels and samples")
                    else:
                        print(f"ok   {path.name} (libxaac not compared: {LIBXAAC_ER_NOT_COMPARED[path.name]})")
                else:
                    pcm = base / "xaac.pcm"
                    pcm.write_bytes(values.tobytes())
                    lag = 0 if path.name.startswith(ELD_MPS_PREFIXES) else find_start([v * 32768.0 for v in mine], [float(v) for v in values], channels, (220, 0, 1024, 2112))
                    outcome2, found2 = compare(manifest, pcm, channels, lag, ["--skip-full-scale", "--max-lsb", str(LIBXAAC_MAX_LSB), "--rms-lsb", "1"], fmt="int16",
                                               exclude_first=path.name in LIBXAAC_ER_FIRST_BLOCK)
                    if path.name in LIBXAAC_ER_DIFFERENCES:
                        reason, expected_blocks, expected_largest = LIBXAAC_ER_DIFFERENCES[path.name]
                        blocks, largest = libxaac_difference(mine, values, channels, lag, 0, stream.get("runs"))
                        if not found2:
                            failed += 1
                            print(f"FAIL {path.name}: listed in LIBXAAC_ER_DIFFERENCES, but libxaac agrees")
                        elif blocks != expected_blocks or largest > expected_largest:
                            failed += 1
                            print(f"FAIL {path.name}: libxaac differs otherwise than the entry says: blocks {blocks} (expected {expected_blocks}), largest {largest} LSB (at most {expected_largest})")
                        else:
                            print(f"ok   {path.name} (libxaac differs in blocks {blocks} by {largest} LSB at the most: {reason})")
                    elif found2:
                        failed += 1
                        print(f"FAIL {path.name}: libxaac: {found2}")
                    else:
                        print(f"ok   {path.name} (libxaac agrees from sample {lag})")
            reference_bytes = decode_ffmpeg(args.ffmpeg, path)
            if path.name in FFMPEG_STRICT or path.name in FFMPEG_CONFIGURATION:
                seen_adapted.add(path.name)
                if reference_bytes == decode_ffmpeg(args.ffmpeg, path, adapted=False):
                    failed += 1
                    print(f"FAIL {path.name}: listed in FFMPEG_STRICT or FFMPEG_CONFIGURATION, but FFmpeg reads it the same without")
            if reference_bytes is None or len(reference_bytes) < 4 * channels:
                seen_ffmpeg_nothing.add(path.name)
                if path.name in FFMPEG_NOTHING:
                    print(f"ok   {path.name} (ffmpeg decodes nothing: {FFMPEG_NOTHING[path.name]})")
                else:
                    failed += 1
                    print(f"FAIL {path.name}: ffmpeg decodes nothing, and the file is not in FFMPEG_NOTHING")
                continue
            if path.name in FFMPEG_NOTHING:
                failed += 1
                print(f"FAIL {path.name}: listed in FFMPEG_NOTHING, but ffmpeg decodes it")
                continue
            reference = array.array("f")
            reference.frombytes(reference_bytes)
            start = DIFFERENCE_START[path.name] if path.name in DIFFERENCE_START else find_start(to_ffmpeg_order(mine, ffmpeg_layout(path, stream.get("channelLayout") or PCE_LAYOUTS.get(path.name)) or [""] * channels), reference, channels)
            raw = base / "ffmpeg.f32"
            raw.write_bytes(reference_bytes)
            # The manifest's samples are in the analyzer's order; compare_pcm.py takes the reference in the same order, so the reference is mapped back.
            layout = ffmpeg_layout(path, stream.get("channelLayout") or PCE_LAYOUTS.get(path.name))
            if channels > 2 and layout and all(n in WAV_ORDER for n in layout):
                order = sorted(range(channels), key=lambda c: WAV_ORDER.index(layout[c]))
                back = array.array("f", [0.0]) * len(reference)
                for frame in range(len(reference) // channels):
                    for target, source in enumerate(order):
                        back[frame * channels + source] = reference[frame * channels + target]
                raw.write_bytes(back.tobytes())
            extra = []
            if path.name in NOISE:
                extra = ["--bands", band_edges(stream["sampleRate"]), "--no-sample-bounds", "--band-frame", "2048"]
                note = f"noise substitution: bands compared ({NOISE[path.name]})"
            peak = max(abs(v) for v in mine)
            # A hand-built file as quiet as -100 dBFS cannot fail the absolute bounds, so its bounds follow its level (FFmpeg's float tables agree within 3 x 10^-5 of the peak on loud-pulse-tns.aac, and within 5 x 10^-3 on the mixed channels of stereo-coding-elements.aac, whose peak is 22 steps of 16 bits).
            quiet = 0 < peak < 0.6
            bounds = ["--max-abs", str(min(2.0 ** -14, peak * 1e-2)), "--rms", str(min(2.0 ** -15 / math.sqrt(12.0), peak * 1e-3))] if quiet else []
            first_kbd = path.name in FIRST_BLOCK_KBD
            kind = DIFFERENCES[path.name][0] if path.name in DIFFERENCES else ""
            spans = DIFFERENCE_RANGES.get(path.name)

            def outside(kept, bounds_, first=first_kbd):
                cut = [a for f, e in kept for a in ("--exclude", f"{f}:{e}")]
                return compare(manifest, raw, channels, start, [*extra, *bounds_, *cut] if path.name not in NOISE else [*extra, *cut], exclude_first=first)

            quiet_bounds = bounds
            if "ranges" in kind.split() and spans is None:
                problems.append("listed in DIFFERENCES with ranges, but not in DIFFERENCE_RANGES")
            if spans is not None and "ranges" not in kind.split():
                problems.append("listed in DIFFERENCE_RANGES, but its entry in DIFFERENCES has no ranges")
            if "absolute" in kind.split():
                # The design's absolute bounds in place of the relative ones of a file this quiet; the relative ones must fail (outside the ranges), or the entry is not needed.
                relative, relative_found = outside(spans or [], bounds)
                if relative is not None and not relative_found:
                    problems.append("listed in DIFFERENCES as absolute, but the file holds the bounds of its own level")
                bounds = []
            outcome, found = outside(spans or [], bounds)
            if spans is not None:
                # The positions the entry waives: a difference outside them fails, and a range that is not needed fails as stale (as FFMPEG_RANGES does in crosscheck_mpeg_pcm.py).
                for number_, span in enumerate(spans):
                    _, without = outside([r for k, r in enumerate(spans) if k != number_], bounds)
                    if not without:
                        problems.append(f"within the bound without the range {span} of DIFFERENCE_RANGES: remove it")
                    # Tight: with the range shrunk by one block at either end (the other ranges as they are) the bound must fail, or the range is wider than the difference.
                    others = [r for k, r in enumerate(spans) if k != number_]
                    for shrunk, end in (([span[0] + RANGE_UNIT, span[1]], "first"), ([span[0], span[1] - RANGE_UNIT], "last")):
                        _, smaller = outside([*others, shrunk] if shrunk[0] < shrunk[1] else others, bounds)
                        if not smaller or "no position is in both" in smaller:
                            problems.append(f"the range {span} of DIFFERENCE_RANGES is too wide: without its {end} block of {RANGE_UNIT} samples it is still within the bound")
                if found and "no position is in both" in found:
                    found = None  # the ranges cover every position both sides have
                    outcome = None
                elif found:
                    found = f"outside the bound beyond the ranges of DIFFERENCE_RANGES ({found})"
            if first_kbd and path.name not in NOISE:
                # The stale-entry rule of FIRST_BLOCK_KBD: with the first block not left out (and the entry's ranges left out) the file must still miss the bound.
                whole, whole_found = outside(spans or [], quiet_bounds, first=False)
                if whole is not None and not whole_found:
                    problems.append("listed in FIRST_BLOCK_KBD, but the first block agrees with FFmpeg's")
            compared += 1
            if path.name in NOISE:
                plain, plain_found = compare(manifest, raw, channels, start, bounds, exclude_first=first_kbd)
                if plain is not None and not plain_found:
                    problems.append("listed in NOISE, but the samples agree with FFmpeg's")
            if path.name in NOISE and outcome is not None:
                # No sample bounds: the bands decide, and a file too short for a band to show 0.5 dB compares none (inconclusive, as compare_pcm.py says), which is no failure.
                bands = outcome["bands"]["channels"]
                outside = sum(b["bandsOutside"] for b in bands)
                found = f"{outside} bands differ by more than {outcome['bands']['toleranceDb']} dB" if outside else None
                if not outside and not sum(b["bandsCompared"] for b in bands):
                    note += "; too few frames for a band to show 0.5 dB (inconclusive)"
            if found:
                problems.append(f"ffmpeg: {found}")
            elif outcome is not None and path.name not in NOISE and outcome["notComparedOnlyInAnalyzer"] + outcome["notComparedOnlyInReference"] and start == 0 and not outcome["notComparedOnlyInReference"]:
                note = (note + "; " if note else "") + f"positions only the analyzer has: {outcome['notComparedOnlyInAnalyzer']}" + (f" ({FFMPEG_STOPS_EARLY[path.name]})" if path.name in FFMPEG_STOPS_EARLY else "")
                if path.name in FFMPEG_STOPS_EARLY:
                    seen_stops_early.add(path.name)
            owned = path.name in DIFFERENCES and DIFFERENCES[path.name][0] == "samples"
            if xaac is not None and (not problems or owned) and max(abs(v) for v in mine) >= 1.0:
                note = (note + "; " if note else "") + "libxaac not compared: the file has samples over full scale, which its 16-bit output does not saturate"
            elif xaac is not None and (not problems or owned) and path.name in LIBXAAC_ER:
                pass  # compared with libxaac's MP4 mode above
            elif xaac is not None and (not problems or owned) and path.name in LIBXAAC_CUT_SHORT:
                note = (note + "; " if note else "") + "libxaac not compared: its test decoder writes fewer samples than the file holds"
            elif xaac is not None and (not problems or owned) and channels > 2:
                note = (note + "; " if note else "") + "libxaac not compared: more than two channels"
            elif xaac is not None and (not problems or owned):
                wav = base / "xaac.wav"
                source = path
                if path.suffix != ".aac":
                    # xaacdec reads raw ADTS (its MP4 mode wants access units with a metadata file of its own): the access units are copied into ADTS, unchanged.
                    source = base / "xaac-input.aac"
                    # An ADTS header has no escape value for the rate either, so the copy of FFMPEG_CONFIGURATION is what goes into it.
                    subprocess.run([args.ffmpeg, "-v", "error", "-y", "-ignore_editlist", "1", "-i", str(configuration_copy(path, base) or path), "-c", "copy", "-f", "adts", str(source)], capture_output=True)
                wav.unlink(missing_ok=True)
                done = subprocess.run([str(xaac), f"-ifile:{source}", f"-ofile:{wav}", "-pcmsz:16", "-peak_limiter_off:1"], capture_output=True)
                values = read_wav(wav) if done.returncode == 0 and wav.exists() else None
                if values is None or len(values) == 0 or not source.exists():
                    seen_libxaac_nothing.add(path.name)
                    if path.name in LIBXAAC_NOTHING:
                        note = (note + "; " if note else "") + f"libxaac decodes nothing: {LIBXAAC_NOTHING[path.name]}"
                    else:
                        problems.append("libxaac decodes nothing, and the file is not in LIBXAAC_NOTHING")
                elif path.name in LIBXAAC_NOTHING:
                    problems.append("listed in LIBXAAC_NOTHING, but libxaac decodes it")
                else:
                    pcm = base / "xaac.pcm"
                    pcm.write_bytes(values.tobytes())
                    # Both on the scale of 16-bit steps; libxaac starts 220 samples after the coded stage on every file tried (its own delay).
                    lag = find_start([v * 32768.0 for v in mine], [float(v) for v in values], channels, (220, 0, 1024, 2112))
                    outcome2, found2 = compare(manifest, pcm, channels, lag, ["--skip-full-scale", "--max-lsb", str(LIBXAAC_MAX_LSB), "--rms-lsb", "1"], fmt="int16", exclude_first=first_kbd)
                    if path.name in LIBXAAC_DIFFERENCES:
                        reason, expected_blocks, expected_largest = LIBXAAC_DIFFERENCES[path.name]
                        blocks, largest = libxaac_difference(mine, values, channels, lag, FIRST_BLOCK if first_kbd else 0, stream.get("runs"))
                        if found2 is None:
                            problems.append("listed in LIBXAAC_DIFFERENCES, but libxaac agrees")
                        elif blocks != expected_blocks or largest > expected_largest:
                            problems.append(f"libxaac differs otherwise than the entry says: blocks {blocks} (expected {expected_blocks}), largest {largest} LSB (at most {expected_largest})")
                        else:
                            note = (note + "; " if note else "") + f"libxaac differs in blocks {blocks} by {largest} LSB at the most: " + reason
                    elif found2 and "no position is in both" in found2 and path.name in LIBXAAC_FIRST_BLOCK_ONLY:
                        # libxaac decodes only the first block of a damaged file, which the comparison leaves out (FIRST_BLOCK).
                        note = (note + "; " if note else "") + "libxaac not compared: it decodes only the first block, which is left out"
                    elif found2:
                        problems.append(f"libxaac: {found2}")
                    else:
                        note = (note + "; " if note else "") + f"libxaac agrees from sample {lag}"
            key = path.name
            seen.add(key)
            if key in DIFFERENCES:
                kind, reason = DIFFERENCES[key]
                one_sided = outcome is not None and (outcome["notComparedOnlyInReference"] or outcome["notComparedOnlyInAnalyzer"])
                words = kind.split()
                if "samples" in words:
                    # Every block differs: the waiver covers FFmpeg's comparison and nothing else (libxaac's stays).
                    waived = [p for p in problems if p.startswith("ffmpeg: ")]
                    if waived:
                        problems = [p for p in problems if p not in waived]
                        note = (note + "; " if note else "") + "differs throughout: " + reason
                    else:
                        problems.append("listed in DIFFERENCES, but the decoders no longer differ on it")
                elif "positions" in words and not one_sided:
                    problems.append("listed in DIFFERENCES as positions, but both decoders output the same positions")
                else:
                    note = (note + "; " if note else "") + "differs: " + reason
            if problems:
                failed += 1
                print(f"FAIL {path.name}: " + "; ".join(problems))
            else:
                print(f"ok   {path.name}" + (f" ({note})" if note else ""))
    if args.files == [] or not args.files:
        for key in sorted(set(DIFFERENCE_START) - set(DIFFERENCES)):
            failed += 1
            print(f"FAIL {key}: listed in DIFFERENCE_START, but not in DIFFERENCES")
        for key in sorted(set(DIFFERENCE_RANGES) - set(DIFFERENCES)):
            failed += 1
            print(f"FAIL {key}: listed in DIFFERENCE_RANGES, but not in DIFFERENCES")
        for key in DIFFERENCES:
            if key not in seen:
                failed += 1
                print(f"FAIL {key}: listed in DIFFERENCES, but the analyzer decodes no such file")
        for key in FFMPEG_NOTHING:
            if key not in seen_ffmpeg_nothing:
                failed += 1
                print(f"FAIL {key}: listed in FFMPEG_NOTHING, but the analyzer decodes no such file or ffmpeg decodes it")
        for key in sorted((FFMPEG_STRICT | set(FFMPEG_CONFIGURATION)) - seen_adapted):
            failed += 1
            print(f"FAIL {key}: listed in FFMPEG_STRICT or FFMPEG_CONFIGURATION, but the analyzer decodes no such file")
        for key in FFMPEG_STOPS_EARLY:
            if key not in seen_stops_early:
                failed += 1
                print(f"FAIL {key}: listed in FFMPEG_STOPS_EARLY, but ffmpeg decodes no fewer positions than the analyzer (or the file is not decoded): remove it")
        if xaac is not None:
            for key in sorted((set(LIBXAAC_ER) | set(LIBXAAC_ER_DIFFERENCES)) - seen_er):
                failed += 1
                print(f"FAIL {key}: listed in LIBXAAC_ER or LIBXAAC_ER_DIFFERENCES, but the run did not compare it with libxaac (no such file, or not in the default files)")
            for key in LIBXAAC_NOTHING:
                if key not in seen_libxaac_nothing:
                    failed += 1
                    print(f"FAIL {key}: listed in LIBXAAC_NOTHING, but libxaac decodes it or the file is not compared with it")
    print(f"{decoded} files decoded, {hand_over} of them as HE-AAC (compared by crosscheck_he_aac_pcm.py), {compared} compared with FFmpeg, {failed} failed")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
