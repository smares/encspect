#!/usr/bin/env python3
"""Compares the PCM that Encspect's decoders of Windows Media Audio versions 1 and 2 and Professional deliver with FFmpeg's, and where a Windows run exists with Microsoft's
(docs/formats/asf-wma.md, "Decoding"; docs/design/lossy-decoders.md, "The PCM cross-checks"; docs/development.md, "WMA versions 1 and 2 decoding").

    crosscheck_wma_pcm.py [--pcmdump CMD] [--microsoft DIR] [--samples DIR [--samples-only]] [--keep DIR] [FILE ...]

CMD runs a built tests/Encspect.PcmDump (the default is its Release build in the repository). With no FILE the script takes the fixtures of versions 1 and 2 in tests/fixtures/asf:
the encoder files of ffmpeg, the Windows files, the remuxes and the derived noise substitution files.

For each file:

- PcmDump writes the samples of the first decoded stream (floats at full scale 1.0, interleaved) with the runs of positions they cover. Positions are at the coded stage: the
  output of the first frames is the start the stream's own syntax trims (two frames with the bit reservoir, one without it, as Microsoft's decoder does), so the first run begins at
  twice or once the frame length.
- FFmpeg (a black box, as in the other cross-checks) decodes the file to 32-bit floats. It drops the first two frames, so it starts at the analyzer's first sample where the stream has the bit reservoir, and one frame after it where it has not. It does not
  decode the frame the last superframe announces, and outputs the last overlap whole, complete or not, so the last frame of its output is left out of the comparison (the analyzer's
  tail holds the frame it did not decode, and the samples its blocks no longer change).
- Per channel the RMS of the difference must be at most 2^-15 / sqrt(12) of full scale and its largest magnitude 2^-14: floats against floats, nothing rounded to 16 bits. The
  fixtures agree to 3 x 10^-7, the rounding of single precision, but for the files in DIFFERENCES. Noise substitution draws Microsoft's generator (docs/design/wma-standard-decoding.md,
  "The noise generator"), which FFmpeg's decoder does not, so the files that code it differ from ffmpeg's output and are listed.
- DIFFERENCES lists the files whose output FFmpeg's decoder differs from the analyzer's on purpose, each with the reason; an entry that no longer differs fails the run (the
  stale-entry rule of docs/development.md), as does a difference that has no entry. The committed fixtures have an entry where the analyzer follows Microsoft's decoder (its noise generator, the version 1 stereo coefficient limit, the exponents of a channel not coded, the
  files of Microsoft's own version 1 encoder), and six of the sample kit files under asf/sample-kit have one for their line spectral pairs in short blocks; so do the files of the private sample kit that have them (the block's own angles, item 1 of "Points to settle against Microsoft's decoder" in docs/design/wma-standard-decoding.md); name them on the command line to see it.

WMA Voice files (`external-windows-wmavoice-*` and `voice-*` of tests/fixtures/asf; docs/design/wma-voice-decoding.md): the signal over the difference against ffmpeg must be at least 80 dB over the
samples both write (but for the files of VOICE_DIFFERENCES), and with --microsoft at least 14 dB against Microsoft's output at 16 bits (the committed Windows files give 15.1 to 23.2 dB); damaged-input files print their figures only. The 11 public files (named on the command line) must reach 65 dB.

Professional files (the Windows files of tests/fixtures/asf, `external-windows-wma10pro-*` and `derived-windows-wma10pro-*`; docs/design/wma-pro-decoding.md):

- The analyzer writes Microsoft's output rule: the timeline from the start cut (a frame in these files) to the end of the last overlap's complete part, less the end trim, so its run is one that starts at
  the frame length and has the stream's samples. FFmpeg starts at the same position and ends where its last frame does, (F - last subframe)/2 samples earlier (512 in the stereo files), and the
  comparison covers what both write. The bounds are those above; the files agree to 2.4 x 10^-7 but for the three 5.1 files (below).
- With --microsoft the sample counts must be equal and the figures are compared with the same bounds. MICROSOFT_DIFFERENCES lists the files that differ from Microsoft's output and why (layer bits that are not
  rebuilt), with the largest difference allowed; an entry that no longer differs fails the run, as does a difference that has no entry (--strict).
  LISTED_FFMPEG lists the files that must differ from FFmpeg, with the cause (an upper band layer it does not add, frames or subframes it does not read), and FFMPEG_DIFFERENCES the two 5.1 files that differ from ffmpeg in the samples of the frames with
  matrices sent as angles (the first 1,344 and the last 1,152), both with the same stale-entry rule. FFMPEG_DIFFERENCE_FRAMES lists the third 5.1 file, whose frames with such matrices lie inside it.

With --microsoft DIR (the artifact of the Windows run: `wma-decode-probe wma-pcm`, `.github/workflows/windows-wma-decode.yml`, a folder of <name>.f32 and <name>.json) the same
files are compared with Microsoft's Source Reader output, which is the reference: the sample counts must be equal, and the RMS and the largest difference are printed for each file.
The files of Microsoft's own version 1 encoder (external-msaudio-wma1-*) are compared with the decoder object's samples (dmo-pcm/ of --microsoft-direct, at 16 bits, with bounds of their own) where that folder is given,
else with their second-build twins' Source Reader samples (the 48 kbit/s stereo file only with the decoder object's). The comparison is
informational (a difference between decoders is a finding, not a failure) unless --strict is given.

With --samples DIR (a folder wma1_microsoft_samples.py fills) the three version 1 files that Microsoft's encoder wrote (tests/conformance/wma1-microsoft-samples.json, downloaded, never
committed) are compared too, with Microsoft's output where --microsoft has it and with ffmpeg's for information: their figures are printed and decide nothing, since they are the
reference files of the decoder of version 1 and not fixtures with a bound of their own. A file the analyzer reads no stream of (the one whose audio is spread over packets, asf.audio-spread)
is listed as not read, with its reason, and is no failure.

Exit status 0 where every bound holds, 1 where one fails, 2 for a usage error.
"""

import argparse
import array
import json
import math
import pathlib
import re
import shlex
import shutil
import subprocess
import sys
import tempfile

import wma1_microsoft_samples
import wma_signals
import work_folder
from import_windows_wma_fixtures import AUDIO_GUID

HERE = pathlib.Path(__file__).resolve().parent
ROOT = HERE.parents[1]
FIXTURES = ROOT / "tests" / "fixtures" / "asf"
DEFAULT_PCMDUMP = "dotnet " + str(ROOT / "tests" / "Encspect.PcmDump" / "bin" / "Release" / "net10.0" / "Encspect.PcmDump.dll")

RMS_BOUND = 2.0 ** -15 / math.sqrt(12)
MAX_BOUND = 2.0 ** -14

# WMA Lossless (docs/design/wma-lossless-decoding.md): integers, so the comparison is bit for bit. The committed Windows files, the Matroska remux and the object-cut file (whose last frames
# ffmpeg writes whole, past the data) are compared with ffmpeg's and Microsoft's samples over the samples both write. The damaged-input files are compared apart (DAMAGED, below).
LOSSLESS_PATTERNS = ["external-windows-wma92lossless-*.wma", "derived-windows-wma92lossless-*.asf"]
LOSSLESS_EXTRA = [ROOT / "tests" / "fixtures" / "matroska" / "external-ffmpeg-acm-wma-lossless.mka"]
LOSSLESS_ORIGINAL = "external-windows-wma92lossless-stereo-44k-16.wma"

# WMA Voice (docs/design/wma-voice-decoding.md, docs/formats/asf-wma.md): ffmpeg 6.1.1 decodes the files to 32-bit floats and the analyzer's samples must agree with them to VOICE_FFMPEG_DB (the
# signal over the difference, over the samples both write; the lowest of the committed files is 82.1 dB, the 4 kbit/s file at 8 kHz). Microsoft's output is a bound only, after both are
# quantized to 16 bits and clipped (15.1 to 23.2 dB in the committed Windows files; where the difference comes from is not determined, docs/design/wma-voice-decoding-microsoft.md), and
# the bound is VOICE_MICROSOFT_DB. A file whose output is one run from 0 is held to the bound over the samples both write, also where the counts differ (a cut object, dropped superframes);
# a file with several runs, or one that starts after 0, is a damaged-input file (the analyzer withholds what follows a gap, docs/design/damaged-units.md, and ffmpeg does not): its figures are
# printed and decide nothing.
VOICE_FFMPEG_DB = 80.0

# The 11 public files of Microsoft's encoder (tests/conformance/wmavoice-samples.json; check_wmavoice_samples.py downloads them, and they are named on the command line): they hold silence frames,
# frames of every type in the proportions of speech and 19 kbit/s superframes, which the committed files do not, and their lowest figure is 70.6 dB (the two 19 kbit/s files).
VOICE_PUBLIC_DB = 65.0
VOICE_PUBLIC = {sample["file"] for sample in json.loads((ROOT / "tests" / "conformance" / "wmavoice-samples.json").read_text())["samples"]}
VOICE_MICROSOFT_DB = 14.0
VOICE_PATTERNS = ["external-windows-wmavoice-*.wma", "voice-*.asf", "derived-windows-wmavoice-*.asf"]

PRO_PATTERNS = ["external-windows-wma10pro-*.wma", "derived-windows-wma10pro-*.asf"]

# Professional files whose output differs from Microsoft's, each with the reason and the largest difference allowed (of full scale). The upper band layer of the other files with extended
# headers is rebuilt, so they hold the bounds above (docs/design/wma-pro-decoding.md, "The layer of low-bitrate files"). The crafted file's largest difference was 3.46 x 10^-3.
MICROSOFT_DIFFERENCES = {
    "derived-windows-wma10pro-layer-not-rebuilt.asf": ("its layer bits are in a form Microsoft's encoder was not seen to write, which is not rebuilt", 4.0e-3),
}

# Professional files with an upper band layer, which FFmpeg's decoder does not add: they must differ from its output, and an entry that no longer does fails the run. The crafted files'
# layers are too quiet to break the bounds, so they are held against ffmpeg as any file.
LAYER_FFMPEG = "FFmpeg's decoder does not add the upper band layer"
UPPER_BAND_LAYER = (
    "external-windows-wma10pro-cbr-stereo-44k-64.wma", "external-windows-wma10pro-vbr-stereo-44k-q10.wma", "external-windows-wma10pro-cbr-stereo-48k-48-left.wma",
    "external-windows-wma10pro-cbr-stereo-44k-96-anti.wma", "external-windows-wma10pro-vbr-stereo-44k-24-q10-left.wma",
)
# Samples per channel that Microsoft's decoder writes after the analyzer's end: these files are cut after a frame that says another follows, and the 32 kbit/s mode withholds what needs
# the missing frame, where Microsoft's decoder writes it with that frame as 0 (docs/design/wma-pro-decoding.md, "The 32 kbit/s mode as built").
MICROSOFT_WRITES_MORE = {f"external-windows-wma10pro-cbr-32k-{name}.wma": count for name, count in (("iclicks", 1600), ("mbands", 640), ("sangle", 640), ("vdrums", 1152))}

# Files with a form of frame that FFmpeg's decoder does not read, listed with the same rule: it fails on them and drops frames.
LOW_RATE_FFMPEG = "FFmpeg's decoder outputs the one coded signal on both channels of the 32 kbit/s mode, without its stereo part and upper bands"
LONG_FFMPEG = "FFmpeg's decoder takes a frame that is longer than its length prefix for a damaged one"
LISTED_FFMPEG = {name: LAYER_FFMPEG for name in UPPER_BAND_LAYER} | {
    "external-windows-wma10pro-cbr-stereo-48k-48-av-long-frames.wma": LONG_FFMPEG,
    "external-windows-wma10pro-cbr-stereo-44k-48-av-long-frames.wma": LONG_FFMPEG,
    "external-windows-wma10pro-cbr-stereo-48k-256-lossless-subframe.wma": "FFmpeg's decoder does not read a lossless subframe",
} | {f"external-windows-wma10pro-cbr-32k-{name}.wma": LOW_RATE_FFMPEG for name in ("iclicks", "mbands", "sangle", "vdrums")} | {"derived-windows-wma10pro-32k-cut-end.asf": LOW_RATE_FFMPEG}

# Professional files whose output differs from ffmpeg's: the 5.1 files send channel matrices as angles in three frames of the first, and ffmpeg keeps the matrix at the precision of the
# angles where Microsoft's decoder (and the analyzer) rounds it to steps of 1/256. The difference lies in the samples of those frames, which the entry lists as ranges (the start of the output
# and the last FFMPEG_TAIL samples); outside them the whole-file bounds hold. The largest figures were 1.19 x 10^-3 and 2.05 x 10^-3.
MATRIX_ANGLES = "matrices sent as angles are rounded to steps of 1/256 (Microsoft's decoder); ffmpeg does not"
FFMPEG_HEAD = 1344
FFMPEG_TAIL = 1152
FFMPEG_LARGEST = 2.5e-3
FFMPEG_DIFFERENCES = {
    "external-windows-wma10pro-cbr-5.1-48k-384.wma": MATRIX_ANGLES,
    "external-windows-wma10pro-vbr-5.1-48k-q50.wma": MATRIX_ANGLES,
}
# A 5.1 file whose matrices sent as angles lie inside it: the frames (2,048 samples, from the first compared) that differ from ffmpeg, pinned like DIFFERENCE_FRAMES.
FFMPEG_DIFFERENCE_FRAMES = {
    "external-windows-wma10pro-cbr-5.1-44k-256-clicks.wma": [[0, 1], [7, 11], [14, 17], [19, 20], [21, 23], [28, 31]],
}

PATTERNS = ["derived-windows-wma92-stereo-44k-128-*.asf", "derived-windows-wma92-stereo-22k-*.asf", "external-ffmpeg-wmav*.wma", "external-windows-wma92-[cv]*.wma", "external-remux-ffmpeg-wma92-*.wma", "derived-ffmpeg-wmav2-*.asf", "derived-ffmpeg-wmav1-noise-probe-*.asf", "external-msaudio-*.wma", "sample-kit/external-wme9-*.wma"]

# Files whose output follows Microsoft's decoder where ffmpeg's differs (docs/design/wma-standard-decoding.md, "What Microsoft's output showed"), and the files of the private sample kit whose
# line spectral pair exponents sit in short blocks: ffmpeg evaluates the curve at the angles of a block as long as the frame.
LIMIT = "version 1 stereo codes fewer positions (Microsoft's coefficient limit)"
CONVERSION = "a channel not coded when exponents are sent is converted (Microsoft's rule)"
CONVERSION_NOISE = CONVERSION + ", flat with noise substitution, and the noise generator and the exponent index of a longer block that reuses a shorter block's exponents are Microsoft's"
TILT = "the tilt correction flag, which FFmpeg's decoder applies and Microsoft's ignores"
TAIL = "a packet's end longer than 256 bytes, which FFmpeg's decoder does not keep and Microsoft's does"
# WMA Voice files that differ from FFmpeg's output (docs/development.md, "Where our samples differ from Microsoft's"): the cause, whether the files are compared with FFmpeg's output of a copy
# whose tilt correction flag is cleared (codec data byte 18, bit 6), the analyzer's and FFmpeg's sample counts, and the samples, from the first, that must then reach the file's usual bound
# (all, where None; before the first superframe of a long end otherwise). The file as it is must still differ: an entry that no longer does fails.
VOICE_DIFFERENCES = {
    "external-windows-wmavoice-cbr-mono-8k-8-noise.wma": (TILT, True, (24000, 24000), None),
    "external-windows-wmavoice-cbr-mono-8k-8-speech.wma": (TILT + ", and " + TAIL, True, (48000, 48000), 47520),
    "voice-16k-independent.asf": (TILT, True, (9539, 9539), None),
    "external-windows-wmavoice-cbr-mono-11k-10-noise.wma": (TAIL, False, (33075, 29760), 4320),
    "voice-cache-overflow.asf": (TAIL, False, (9600, 5280), 2880),
    "streaming_CBR-11K.wma": (TILT, True, (132007, 132007), None),
    "webserv-prog_CBR-11K.wma": (TILT, True, (132007, 132007), None),
    "streaming_CBR-19K-timecomp.wma": (TAIL, False, (232739, 232800), 232320),
}
UNREAD = {"weird_al_yankovic_-_the_saga_begins.asf": "its audio is spread over packets, asf.audio-spread"}
NOISE_GENERATOR = "the analyzer draws Microsoft's noise (wma-standard-decoding.md, \"The noise generator\"), which FFmpeg's decoder does not"
NOISE_FFMPEG = ("derived-ffmpeg-wmav1-noise-probe-mono-22k.asf", "derived-ffmpeg-wmav2-noise-control.asf", "derived-ffmpeg-wmav2-noise-flagged-band.asf", "external-ffmpeg-wmav1-mono-22k-24k.wma",
                "external-ffmpeg-wmav2-stereo-44k-32k.wma", "external-msaudio-wma1-mono-22k-12.wma", "external-msaudio-v2-wma1-mono-22k-12.wma", "external-wme9-wma9-cbr-10k-11k-mono.wma",
                "external-wme9-wma9-cbr-12k-8k-stereo.wma", "external-wme9-wma9-cbr-5k-8k-mono.wma", "external-wme9-wma9-cbr-6k-8k-mono.wma", "external-wme9-wma9-cbr-8k-11k-mono.wma")
MSAUDIO_FFMPEG = "FFmpeg's decoder differs from Microsoft's on the files of Microsoft's own version 1 encoder; the analyzer equals Microsoft's"
DIFFERENCES = {
    **{name: NOISE_GENERATOR for name in NOISE_FFMPEG},
    "external-windows-wma92-cbr-mono-22k-16-av-tones.wma": NOISE_GENERATOR + "; the exponent of the one-line first high band is Microsoft's",
    "external-windows-wma92-cbr-mono-22k-20-clicks.wma": NOISE_GENERATOR + "; the exponent of the one-line first high band is Microsoft's",
    **{f"external-msaudio-{v}wma1-{n}.wma": MSAUDIO_FFMPEG for v in ("", "v2-") for n in ("stereo-44k-128", "stereo-44k-48", "mono-8k-8")},
    "external-ffmpeg-wmav1-stereo-44k-128k.wma": LIMIT,
    "external-ffmpeg-wmav1-stereo-44k-48k.wma": LIMIT,
    "derived-windows-wma92-stereo-22k-20-held-exponents.asf": CONVERSION_NOISE,
    "derived-windows-wma92-stereo-22k-32-held-exponents.asf": CONVERSION,
    "external-remux-ffmpeg-wma92-cbr-stereo-22k-20-sdk.wma": CONVERSION_NOISE,
    "external-remux-ffmpeg-wma92-cbr-stereo-22k-32.wma": CONVERSION,
    "external-windows-wma92-cbr-stereo-22k-20-sdk.wma": CONVERSION_NOISE,
    "external-windows-wma92-cbr-stereo-22k-32.wma": CONVERSION,
    "external-windows-wma92-cbr-stereo-44k-32-sdk.wma": CONVERSION_NOISE,
    "external-wme9-wma9-cbr-10k-16k-mono.wma": "line spectral pairs in short blocks",
    "external-wme9-wma9-cbr-12k-16k-mono.wma": "line spectral pairs in short blocks",
    "external-wme9-wma9-cbr-16k-16k-mono.wma": "line spectral pairs in short blocks",
    "external-wme9-wma9-cbr2pass-16k-16k-mono.wma": "line spectral pairs in short blocks",
    "external-wme9-wma9-cbr-16k-16k-stereo.wma": "line spectral pairs in short blocks",
    "external-wme9-wma9-cbr-20k-16k-stereo.wma": "line spectral pairs in short blocks",
    "music-16k-mono-wma9-cbr-10_16_1.wma": "line spectral pairs in short blocks",
    "music-16k-mono-wma9-cbr-12_16_1.wma": "line spectral pairs in short blocks",
    "music-16k-mono-wma9-cbr-16_16_1.wma": "line spectral pairs in short blocks",
    "music-16k-mono-wma9-cbr2pass-16_16_1.wma": "line spectral pairs in short blocks",
    "music-44k-stereo-wma9-cbr-16_16_2.wma": "line spectral pairs in short blocks",
    "music-44k-stereo-wma9-cbr-20_16_2.wma": "line spectral pairs in short blocks",
    "music-44k-stereo-moviemaker-16.wma": "line spectral pairs in short blocks",
}


# The frames (of the stream's frame length, counted from the first sample compared with FFmpeg's) whose samples are outside the bounds, for each file of DIFFERENCES, as [first, end) ranges.
# Pinned: a frame that differs and is not listed fails the run, and so does a listed frame that agrees. Most files differ in nearly every frame that holds signal (the noise generator, the
# version 1 encoder's files, line spectral pairs in short blocks); the two 22 kHz files of `-32` and the version 1 stereo files of FFmpeg's own encoder differ in few. The seven files of the
# private sample kit (music-*) are not in the repository and are not pinned: UNPINNED_PRIVATE names them, and every entry of DIFFERENCES is in one of the two tables.
DIFFERENCE_FRAMES = {
    "external-windows-wma92-cbr-mono-22k-16-av-tones.wma": [[0, 64]],
    "external-windows-wma92-cbr-mono-22k-20-clicks.wma": [[0, 64]],
    "derived-ffmpeg-wmav1-noise-probe-mono-22k.asf": [[0, 42]],
    "derived-ffmpeg-wmav2-noise-control.asf": [[0, 11], [30, 42]],
    "derived-ffmpeg-wmav2-noise-flagged-band.asf": [[0, 11], [30, 42]],
    "external-ffmpeg-wmav1-mono-22k-24k.wma": [[0, 42]],
    "external-ffmpeg-wmav2-stereo-44k-32k.wma": [[0, 42]],
    "external-msaudio-wma1-mono-22k-12.wma": [[0, 31], [32, 44]],
    "external-msaudio-v2-wma1-mono-22k-12.wma": [[0, 31], [32, 44]],
    "external-wme9-wma9-cbr-10k-11k-mono.wma": [[10, 109], [122, 125], [128, 200]],
    "external-wme9-wma9-cbr-12k-8k-stereo.wma": [[7, 145]],
    "external-wme9-wma9-cbr-5k-8k-mono.wma": [[7, 150]],
    "external-wme9-wma9-cbr-6k-8k-mono.wma": [[7, 150]],
    "external-wme9-wma9-cbr-8k-11k-mono.wma": [[10, 116], [117, 118], [119, 120], [121, 125], [127, 200]],
    "external-msaudio-wma1-stereo-44k-128.wma": [[0, 31], [32, 44]],
    "external-msaudio-wma1-stereo-44k-48.wma": [[0, 30], [32, 44]],
    "external-msaudio-wma1-mono-8k-8.wma": [[0, 22], [23, 32]],
    "external-msaudio-v2-wma1-stereo-44k-128.wma": [[0, 31], [32, 44]],
    "external-msaudio-v2-wma1-stereo-44k-48.wma": [[0, 30], [32, 44]],
    "external-msaudio-v2-wma1-mono-8k-8.wma": [[0, 22], [23, 32]],
    "external-ffmpeg-wmav1-stereo-44k-128k.wma": [[0, 1], [6, 9], [10, 18], [19, 23], [28, 31], [32, 40]],
    "external-ffmpeg-wmav1-stereo-44k-48k.wma": [[11, 13], [14, 17], [19, 21], [36, 40]],
    "derived-windows-wma92-stereo-22k-20-held-exponents.asf": [[0, 2]],
    "derived-windows-wma92-stereo-22k-32-held-exponents.asf": [[0, 4]],
    "external-remux-ffmpeg-wma92-cbr-stereo-22k-20-sdk.wma": [[0, 64]],
    "external-remux-ffmpeg-wma92-cbr-stereo-22k-32.wma": [[8, 9]],
    "external-windows-wma92-cbr-stereo-22k-20-sdk.wma": [[0, 64]],
    "external-windows-wma92-cbr-stereo-22k-32.wma": [[8, 9]],
    "external-windows-wma92-cbr-stereo-44k-32-sdk.wma": [[0, 64]],
    "external-wme9-wma9-cbr-10k-16k-mono.wma": [[15, 193], [194, 201], [202, 209], [210, 217], [218, 298]],
    "external-wme9-wma9-cbr-12k-16k-mono.wma": [[15, 193], [194, 201], [202, 209], [210, 217], [218, 298]],
    "external-wme9-wma9-cbr-16k-16k-mono.wma": [[15, 193], [194, 201], [202, 208], [210, 216], [218, 224], [225, 232], [233, 298]],
    "external-wme9-wma9-cbr2pass-16k-16k-mono.wma": [[15, 193], [194, 201], [202, 208], [210, 216], [218, 298]],
    "external-wme9-wma9-cbr-16k-16k-stereo.wma": [[15, 193], [194, 201], [202, 208], [210, 216], [218, 224], [225, 232], [233, 289]],
    "external-wme9-wma9-cbr-20k-16k-stereo.wma": [[15, 192], [194, 200], [202, 208], [210, 216], [218, 224], [225, 232], [233, 289]],
}

UNPINNED_PRIVATE = {name for name in DIFFERENCES if name.startswith("music-")}


def table_problems(paths):
    """The keys of DIFFERENCES and of its two pinning tables must agree, and name files the run compares."""
    names = {p.name for p in paths}
    problems = [f"{k}: in DIFFERENCES, but in neither DIFFERENCE_FRAMES nor UNPINNED_PRIVATE" for k in sorted(set(DIFFERENCES) - set(DIFFERENCE_FRAMES) - UNPINNED_PRIVATE)]
    problems += [f"{k}: in DIFFERENCE_FRAMES, but not in DIFFERENCES" for k in sorted(set(DIFFERENCE_FRAMES) - set(DIFFERENCES))]
    problems += [f"{k}: in DIFFERENCES and DIFFERENCE_FRAMES, but the run compares no such fixture" for k in sorted(set(DIFFERENCE_FRAMES) - names)]
    return problems


# Damaged-input files (docs/development.md, "Damaged input"): the committed fixtures cut, shortened, lost, changed or overwritten from Windows files. Microsoft's decoder writes the samples it
# decodes one after the other, and the analyzer writes them at their positions, so the runs of the analyzer end to end are compared with Microsoft's output: the sample counts must be
# equal and the samples too (bit for bit for Lossless, within the bounds above for the others). DAMAGED_EXPLAINED lists the files that differ, each as (kind, index, count, reason): "analyzer"
# and "microsoft" name who writes `count` samples at `index` (of the samples end to end) that the other does not; "values" says that exactly `count` samples differ. The samples are left out, or
# counted, before the comparison, and an entry that no longer differs in the way it lists fails the run (the stale-entry rule).
DAMAGED = re.compile(r"^derived-windows-wma(92|10pro|92lossless)-.*-(object-cut|object-lost|objects-lost-16|object-short|damaged|sequence-changed|sequence-late|two-damages)\.asf$")
DAMAGED_EXPLAINED = {
    "derived-windows-wma92-stereo-44k-128-bufferless-object-lost.asf": ("microsoft", 14336, 2048, "without the bit reservoir Microsoft's decoder overlap-adds the frame after a missing object with the frame before the gap and writes it, and withholds nothing; the analyzer resets the overlap and withholds the 2,048 samples that depend on it (after a gap), and the samples around them are equal"),
    "derived-windows-wma92-stereo-44k-128-damaged.asf": ("microsoft", 60160, 2176, "Microsoft's decoder decodes the frame that goes on in the damaged object, whose last 86 bits are overwritten; the analyzer takes a coefficient run past the end of the block as an invalid frame"),
    "derived-windows-wma92lossless-stereo-44k-16-objects-lost-16.asf": ("microsoft", 2560, 512, "after 16 missing objects Microsoft's decoder writes 512 samples more than the analyzer at the loss (a partial frame of the one that goes on across it, as in -header-damaged: the first 222 equal the undamaged decode, the rest do not), and the frames from the next seekable packet are equal"),
    "derived-windows-wma10pro-stereo-44k-256-objects-lost-16.asf": ("analyzer", 7104, 268, "after 16 missing objects Microsoft's decoder writes nothing from the last packet, of which the analyzer decodes 268 samples after the 960 it withholds (equal to the end of the undamaged decode); the 7,104 samples before, the tail before the loss included, are equal"),
    "derived-windows-wma92lossless-stereo-44k-16-two-damages.asf": ("microsoft", 55296, 2048, "as -header-damaged, after an earlier loss (the changed sequence number): Microsoft's decoder writes the garbage frame of the damaged crossing frame, which the analyzer loses; everything else, the restart at the seekable packet included, is equal"),
    "derived-windows-wma92lossless-stereo-44k-16-header-damaged.asf": ("microsoft", 10240, 2048, "Microsoft's decoder writes the frame that goes on in the overwritten bytes as a garbage frame, and the analyzer loses it; the frames from the next packet with a seekable bit equal the undamaged decode in both"),
    "derived-windows-wma92lossless-stereo-44k-16-frame-damaged.asf": ("values", 0, 45, "45 samples of a frame decoded from overwritten bytes differ, whose values lie far outside the sample size: the decoders limit them at other stages"),
}


def read_floats(path):
    values = array.array("f")
    values.frombytes(pathlib.Path(path).read_bytes())
    if sys.byteorder == "big":
        values.byteswap()
    return values


def channel_figures(analyzer, reference, channels, count, limit=None):
    """The RMS of the difference and its largest magnitude, per channel, over the first count samples of each channel (the first limit where given)."""
    count = count if limit is None else min(count, limit)
    figures = []
    for c in range(channels):
        total = 0.0
        largest = 0.0
        for i in range(count):
            d = analyzer[i * channels + c] - reference[i * channels + c]
            total += d * d
            if abs(d) > largest:
                largest = abs(d)
        figures.append((math.sqrt(total / max(count, 1)), largest))
    return figures


def differing_frames(analyzer, reference, channels, count, frame):
    """The frames of `frame` samples, as [first, end) ranges of frame numbers, in which a channel's RMS or largest difference is outside the bounds."""
    ranges = []
    for k in range((count + frame - 1) // frame):
        low, high = k * frame, min((k + 1) * frame, count)
        outside = any(rms > RMS_BOUND or largest > MAX_BOUND for rms, largest in channel_figures(analyzer[low * channels:], reference[low * channels:], channels, high - low))
        if outside:
            if ranges and ranges[-1][1] == k:
                ranges[-1][1] = k + 1
            else:
                ranges.append([k, k + 1])
    return ranges


def dump(pcmdump, folder, path):
    subprocess.run([*shlex.split(pcmdump), str(folder), str(path)], check=True, capture_output=True)
    meta = json.loads(next(pathlib.Path(folder).glob("*.pcm.json")).read_text())
    stream = meta["streams"][0]
    return stream, read_floats(pathlib.Path(folder) / stream["pcm"])


def ffmpeg_pcm(path, out):
    subprocess.run(["ffmpeg", "-v", "error", "-y", "-i", str(path), "-f", "f32le", "-acodec", "pcm_f32le", str(out)], check=True)
    return read_floats(out)


def frame_length(stream, path, version1=None):
    rate = stream["sampleRate"]
    version1 = "wmav1" in path.name if version1 is None else version1
    return 512 if rate <= 16000 else 1024 if rate <= 22050 or (version1 and rate <= 32000) else 2048


def check_professional(path, args, work):
    """A Professional file: the analyzer's run against ffmpeg's output over the samples both write, and with --microsoft against Microsoft's."""
    folder = pathlib.Path(tempfile.mkdtemp(dir=work))
    stream, mine = dump(args.pcmdump, folder, path)
    channels = stream["channels"]
    runs = stream["runs"]
    messages = []
    failed = False
    if len(runs) != 1:
        return [f"the runs are {runs}, not one"], True
    reference = ffmpeg_pcm(path, folder / "ffmpeg.f32")
    # FFmpeg's first output is the position the analyzer's run starts at (the start trim is a frame in these files); it ends earlier.
    count = min(len(mine), len(reference)) // channels
    known = FFMPEG_DIFFERENCES.get(path.name)
    frames_listed = FFMPEG_DIFFERENCE_FRAMES.get(path.name)
    listed = LISTED_FFMPEG.get(path.name)
    if frames_listed is not None:
        frames_out = differing_frames(mine, reference, channels, count, 2048)
        largest = max(f[1] for f in channel_figures(mine, reference, channels, count))
        print(f"{path.name}: {stream['samples']} samples, {count} against ffmpeg, differs in the frames {frames_out}, largest {largest:.2e} (listed: {MATRIX_ANGLES})")
        if frames_out != frames_listed or largest > FFMPEG_LARGEST:
            messages.append(f"differs from ffmpeg in the frames {frames_out} (largest {largest:.2e}), the entry in FFMPEG_DIFFERENCE_FRAMES lists {frames_listed} and at most {FFMPEG_LARGEST:.2e}")
            failed = True
    elif listed is not None:
        figures = channel_figures(mine, reference, channels, count)
        rms = max(f[0] for f in figures)
        largest = max(f[1] for f in figures)
        print(f"{path.name}: {stream['samples']} samples, {count} against ffmpeg, RMS {rms:.2e}, largest {largest:.2e} (listed: {listed})")
        if rms <= RMS_BOUND and largest <= MAX_BOUND:
            messages.append(f"is listed as different from ffmpeg ({listed}) and no longer differs: remove the entry")
            failed = True
    elif known is None:
        figures = channel_figures(mine, reference, channels, count)
        rms = max(f[0] for f in figures)
        largest = max(f[1] for f in figures)
        holds = rms <= RMS_BOUND and largest <= MAX_BOUND
        print(f"{path.name}: {stream['samples']} samples, {count} against ffmpeg, RMS {rms:.2e}, largest {largest:.2e}: {'ok' if holds else 'differs'}")
        if not holds:
            messages.append(f"differs from ffmpeg: RMS {rms:.2e}, largest {largest:.2e} (bounds {RMS_BOUND:.2e} and {MAX_BOUND:.2e})")
            failed = True
    else:
        # The listed ranges hold the largest figure of the entry; the samples between them hold the whole-file bounds, and the entry fails when the listed ranges no longer differ.
        middle = max(0, min(count, stream["samples"]) - FFMPEG_TAIL - FFMPEG_HEAD)
        inner = channel_figures(mine[FFMPEG_HEAD * channels:], reference[FFMPEG_HEAD * channels:], channels, middle)
        edge = channel_figures(mine, reference, channels, FFMPEG_HEAD)
        tail_at = (stream["samples"] - FFMPEG_TAIL) * channels
        edge += channel_figures(mine[tail_at:], reference[tail_at:], channels, min(FFMPEG_TAIL, count - (stream["samples"] - FFMPEG_TAIL)) if count > stream["samples"] - FFMPEG_TAIL else 0)
        rms = max(f[0] for f in inner)
        largest = max(f[1] for f in inner)
        edge_largest = max(f[1] for f in edge)
        print(f"{path.name}: {stream['samples']} samples, between the listed ranges RMS {rms:.2e}, largest {largest:.2e}; listed ranges largest {edge_largest:.2e} (listed: {known})")
        if rms > RMS_BOUND or largest > MAX_BOUND:
            messages.append(f"differs from ffmpeg between the listed ranges: RMS {rms:.2e}, largest {largest:.2e}")
            failed = True
        if edge_largest <= MAX_BOUND:
            messages.append(f"is listed as different from ffmpeg ({known}) and no longer differs: remove the entry")
            failed = True
        elif edge_largest > FFMPEG_LARGEST:
            messages.append(f"differs from ffmpeg more than listed: largest {edge_largest:.2e} (bound {FFMPEG_LARGEST:.2e})")
            failed = True
    if args.microsoft:
        pcm = pathlib.Path(args.microsoft) / (path.name + ".f32")
        if not pcm.exists():
            return messages + [f"has no record of Microsoft's decoder in {args.microsoft}"], failed
        theirs = read_floats(pcm)
        note = []
        if len(theirs) - len(mine) != MICROSOFT_WRITES_MORE.get(path.name, 0) * channels:
            note.append(f"Microsoft's decoder gives {len(theirs) // channels} samples, the analyzer {len(mine) // channels}")
        n = min(len(theirs), len(mine)) // channels
        figures = channel_figures(mine, theirs, channels, n)
        ms_rms = max(f[0] for f in figures)
        ms_largest = max(f[1] for f in figures)
        entry = MICROSOFT_DIFFERENCES.get(path.name)
        within = ms_rms <= RMS_BOUND and ms_largest <= MAX_BOUND
        print(f"  against Microsoft's decoder: {n} samples, RMS {ms_rms:.2e}, largest {ms_largest:.2e}{'' if entry is None else ' (listed: ' + entry[0] + ')'}")
        if args.strict:
            if note:
                note.append("failed: the sample counts differ")
            elif entry is None and not within:
                note.append("failed: Microsoft's decoder differs beyond the bounds")
            elif entry is not None and within:
                note.append(f"failed: is listed as different ({entry[0]}) and no longer differs")
            elif entry is not None and ms_largest > entry[1]:
                note.append(f"failed: differs more than listed (largest {ms_largest:.2e}, bound {entry[1]:.2e})")
        messages += note
        failed |= any("failed" in m for m in note)
    return messages, failed


def read_integers(path, bits):
    """The samples of a PcmDump file of 16 or 24 bits as integers."""
    import numpy as np

    raw = np.fromfile(path, dtype=np.uint8)
    if bits == 16:
        return raw.view("<i2").astype(np.int64)
    triples = raw.reshape(-1, 3).astype(np.int64)
    values = triples[:, 0] | (triples[:, 1] << 8) | (triples[:, 2] << 16)
    return np.where(values >= 1 << 23, values - (1 << 24), values)


def lossless_reference(path, bits, channels, work):
    """ffmpeg's samples as integers (the 24-bit ones arrive in the high bits of 32)."""
    import numpy as np

    out = pathlib.Path(work) / "ffmpeg-lossless.raw"
    fmt = "s16le" if bits == 16 else "s32le"
    subprocess.run(["ffmpeg", "-v", "error", "-y", "-i", str(path), "-f", fmt, str(out)], check=True, stderr=subprocess.DEVNULL)
    values = np.fromfile(out, dtype="<i2" if bits == 16 else "<i4").astype(np.int64)
    return (values if bits == 16 else values >> 8).reshape(-1, channels)


def lossless_source(path):
    """The arguments of wma_signals.samples for a file whose provenance says its encoder was given one of its signals, else None. The Matroska remux is the 16-bit stereo file's."""
    provenance = path.with_suffix(".provenance.json")
    if path.suffix == ".mka":
        provenance = FIXTURES / (LOSSLESS_ORIGINAL.rsplit(".", 1)[0] + ".provenance.json")
    if not provenance.exists():
        return None
    given = json.loads(provenance.read_text()).get("input", {})
    if given.get("generator") != "wma_signals.py":
        return None
    return given["rate"], given["channels"], given["bits"], given["seconds"], given["signal"]


def check_lossless(path, args, work):
    """A Lossless file: the analyzer's samples equal ffmpeg's and Microsoft's, bit for bit, over the samples both write."""
    import numpy as np

    folder = pathlib.Path(tempfile.mkdtemp(dir=work))
    subprocess.run([*shlex.split(args.pcmdump), str(folder), str(path)], check=True, capture_output=True)
    stream = json.loads(next(pathlib.Path(folder).glob("*.pcm.json")).read_text())["streams"][0]
    channels = stream["channels"]
    bits = stream["bitsPerSample"]
    mine = read_integers(pathlib.Path(folder) / stream["pcm"], bits).reshape(-1, channels)
    messages = []
    failed = False
    runs = stream["runs"]
    reference = lossless_reference(path, bits, channels, work)
    n = min(len(mine), len(reference))
    holds = len(runs) == 1 and runs[0][0] == 0 and np.array_equal(mine[:n], reference[:n])
    print(f"{path.name}: {len(mine)} samples, {n} against ffmpeg: {'equal' if holds else 'DIFFERENT'}")
    if not holds:
        messages.append("differs from ffmpeg or does not start at 0")
        failed = True
    source = lossless_source(path)
    if source is not None:
        # Where the encoder was given a signal of wma_signals.py, the decoded samples are the signal: sample-identical over the whole length.
        rate, rate_channels, rate_bits, seconds, kind = source
        expected = np.array(list(wma_signals.samples(rate, rate_channels, rate_bits, seconds, kind)), dtype=np.int64).reshape(-1, rate_channels)
        n = min(len(expected), len(mine))
        holds = len(mine) == len(expected) and np.array_equal(mine[:n], expected[:n])
        print(f"  against its source ({kind}, {rate_channels} channels at {rate} Hz, {rate_bits} bits): {'sample-identical' if holds else 'DIFFERENT'}")
        if not holds:
            messages.append("differs from the signal it was encoded from")
            failed = True
    if args.microsoft:
        pcm = pathlib.Path(args.microsoft) / (path.name + ".f32")
        if not pcm.exists():
            return messages + [f"has no record of Microsoft's decoder in {args.microsoft}"], failed
        theirs = np.rint(np.array(read_floats(pcm)) * (1 << (bits - 1))).astype(np.int64).reshape(-1, channels)
        n = min(len(theirs), len(mine))
        equal = np.array_equal(theirs[:n], mine[:n])
        print(f"  against Microsoft's decoder: {len(theirs)} samples, the analyzer {len(mine)}; the first {n} {'equal' if equal else 'DIFFER'}")
        if not equal or len(theirs) != len(mine):
            messages.append("failed: Microsoft's decoder differs")
            failed = True
    return messages, failed



def decibels(reference, difference):
    import numpy as np

    return 10 * math.log10(float(np.sum(reference ** 2)) / max(float(np.sum(difference ** 2)), 1e-30))


def voice_reference(path, folder, clear_tilt=False):
    """FFmpeg's samples of a Voice file, or of a copy of it in the folder with the tilt correction flag of its codec data cleared."""
    import numpy as np

    if clear_tilt:
        data = bytearray(path.read_bytes())
        data[data.find(AUDIO_GUID) + 54 + 18 + 18] &= ~0x40
        path = folder / path.name
        path.write_bytes(data)
    out = folder / "ffmpeg.f32"
    subprocess.run(["ffmpeg", "-v", "error", "-y", "-i", str(path), "-f", "f32le", "-ac", "1", str(out)], check=True, stderr=subprocess.DEVNULL)
    return np.fromfile(out, dtype="<f4").astype(np.float64)


def check_voice(path, args, work):
    import numpy as np

    folder = pathlib.Path(tempfile.mkdtemp(dir=work))
    subprocess.run([*shlex.split(args.pcmdump), str(folder), str(path)], check=True, capture_output=True)
    streams = json.loads(next(pathlib.Path(folder).glob("*.pcm.json")).read_text())["streams"]
    if not streams:
        print(f"{path.name}: the analyzer decodes no stream of it (a configuration it does not decode)")
        return [], False
    stream = streams[0]
    mine = np.fromfile(pathlib.Path(folder) / stream["pcm"], dtype="<f4").astype(np.float64)
    runs = stream["runs"]
    reference = voice_reference(path, pathlib.Path(folder))
    messages = []
    failed = False
    whole = len(runs) == 1 and runs[0][0] == 0
    if not whole:
        if path.name in VOICE_DIFFERENCES:
            messages.append(f"is listed in VOICE_DIFFERENCES and its output is not one run from the start (runs {runs[:4]}): the listed counts and bound are not checked")
            failed = True
        print(f"{path.name}: runs {runs[:4]}, {len(mine)} samples, ffmpeg {len(reference)}: damaged input, the figures decide nothing")
    else:
        n = min(len(mine), len(reference))
        figure = decibels(reference[:n], mine[:n] - reference[:n])
        holds = figure >= (VOICE_PUBLIC_DB if path.name in VOICE_PUBLIC else VOICE_FFMPEG_DB)
        note = "" if len(mine) == len(reference) else f" (the analyzer writes {len(mine)}, ffmpeg {len(reference)})"
        bound = VOICE_PUBLIC_DB if path.name in VOICE_PUBLIC else VOICE_FFMPEG_DB
        known = VOICE_DIFFERENCES.get(path.name)
        if known is None:
            print(f"{path.name}: {n} samples against ffmpeg, {figure:.1f} dB{note}: {'ok' if holds else 'differs'}")
            if not holds:
                messages.append(f"differs from ffmpeg: {figure:.1f} dB, the bound is {bound} dB")
                failed = True
        else:
            cause, cleared, counts, same = known
            if cleared:
                reference = voice_reference(path, pathlib.Path(folder), clear_tilt=True)
            n = min(len(mine), len(reference), same or len(mine))
            part = decibels(reference[:n], mine[:n] - reference[:n])
            listed = (len(mine), len(reference)) == counts and part >= bound
            print(f"{path.name}: {figure:.1f} dB against ffmpeg{note}; its first {n} samples{' with the tilt flag cleared' if cleared else ''} {part:.1f} dB: {'differs as listed' if listed and not holds else 'DOES NOT DIFFER AS LISTED'} ({cause})")
            if holds and len(mine) == counts[1]:
                messages.append(f"is listed as different ({cause}) and no longer differs: remove the entry")
                failed = True
            if not listed:
                messages.append(f"differs from ffmpeg otherwise than listed: {len(mine)} and {len(reference)} samples (listed {counts[0]} and {counts[1]}), {part:.1f} dB over the first {n} (bound {bound} dB)")
                failed = True
    if args.microsoft:
        pcm = pathlib.Path(args.microsoft) / (path.name + ".f32")
        if not pcm.exists():
            return messages, failed
        theirs = np.fromfile(pcm, dtype="<f4").astype(np.float64)
        quantize = lambda x: np.clip(np.rint(x * 32768), -32768, 32767) / 32768
        n = min(len(mine), len(theirs))
        figure = decibels(quantize(theirs[:n]), quantize(mine[:n]) - quantize(theirs[:n]))
        counts = "" if len(theirs) == len(mine) else f", Microsoft {len(theirs)} samples, the analyzer {len(mine)}"
        print(f"  against Microsoft's decoder: {n} samples, {figure:.1f} dB at 16 bits{counts}")
        if figure < VOICE_MICROSOFT_DB or counts:
            messages.append(f"failed: Microsoft's decoder differs beyond the bound ({VOICE_MICROSOFT_DB} dB){counts}")
            failed = True
    return messages, failed


# Damaged-input WMA Voice files (docs/formats/asf-wma.md, "Damaged input and Microsoft's decoder"): the analyzer's samples end to end against the samples of the decoder DMO of
# `wmspdmod.dll` fed the media objects one at a time (`wma-decode-probe` writes them to dmo-pcm/ of the run's artifact; the Source Reader stops at the first damaged object of some of
# them and its totals change between Windows builds). Where the counts are equal the analyzer's samples must be within VOICE_MICROSOFT_DB of the decoder's at 16 bits before the
# first gap; where they differ the file has an entry here, (Microsoft's count, the analyzer's count, reason), and the run fails if the counts are no longer those (the stale-entry rule).
VOICE_DAMAGED = re.compile(r"^(derived-windows-wmavoice-.*-(object-lost|object-short|object-cut|damaged)|voice-(object-.*|invalid-superframes|truncated))\.asf$")
VOICE_DAMAGED_WITHHELD = "the analyzer withholds the superframes after a gap (ceil(0.65 R / 480) of them) where Microsoft's decoder writes its own recovery, which equals its undamaged output after 5.3 superframes at 8 kHz and 8.5 at 16 kHz (it ends in the sixth and the ninth); and the object it fails is not the one FFmpeg's rules drop"
VOICE_DAMAGED_HANDBUILT = "a hand-built file of random fields: Microsoft's decoder fails and skips other objects than FFmpeg's rules do (the analyzer follows FFmpeg's), and the values are not compared"
VOICE_DAMAGED_SHORT = "the decoder DMO answers 0x80040204 (not accepting) to every input after a short object, which is a state of the probe's feeding (its output was not drained or no discontinuity was sent), not evidence of a Microsoft rule; the Source Reader reads on, and the analyzer keeps FFmpeg's rules"
VOICE_DAMAGED_EXPLAINED = {
    "derived-windows-wmavoice-mono-16k-16-speech-damaged.asf": (90720, 81120, VOICE_DAMAGED_WITHHELD),
    "derived-windows-wmavoice-mono-16k-16-speech-object-cut.asf": (91200, 90720, VOICE_DAMAGED_WITHHELD),
    "derived-windows-wmavoice-mono-16k-16-speech-object-lost.asf": (90720, 80640, VOICE_DAMAGED_WITHHELD),
    "derived-windows-wmavoice-mono-16k-16-speech-object-short.asf": (27840, 80640, VOICE_DAMAGED_SHORT),
    "derived-windows-wmavoice-mono-8k-5-speech-damaged.asf": (46080, 41280, VOICE_DAMAGED_WITHHELD),
    "derived-windows-wmavoice-mono-8k-5-speech-object-lost.asf": (46080, 38880, VOICE_DAMAGED_WITHHELD),
    "derived-windows-wmavoice-mono-8k-5-speech-object-short.asf": (11040, 38880, VOICE_DAMAGED_SHORT),
    "voice-object-dropped-blocks.asf": (3840, 2400, VOICE_DAMAGED_HANDBUILT),
    "voice-object-dropped.asf": (7200, 2400, VOICE_DAMAGED_HANDBUILT),
    "voice-object-headerless-start.asf": (0, 4800, VOICE_DAMAGED_HANDBUILT),
    "voice-object-skip-kept.asf": (480, 0, VOICE_DAMAGED_HANDBUILT),
    "voice-object-start-in-lead.asf": (960, 2880, VOICE_DAMAGED_HANDBUILT),
    "voice-object-superframe-in-lead.asf": (960, 2880, VOICE_DAMAGED_HANDBUILT),
    "voice-invalid-superframes.asf": (7680, 3360, VOICE_DAMAGED_HANDBUILT),
}


def check_voice_damaged(path, args, work):
    import numpy as np

    folder = pathlib.Path(tempfile.mkdtemp(dir=work))
    subprocess.run([*shlex.split(args.pcmdump), str(folder), str(path)], check=True, capture_output=True)
    streams = json.loads(next(folder.glob("*.pcm.json")).read_text())["streams"]
    mine = np.fromfile(folder / streams[0]["pcm"], dtype="<f4").astype(np.float64) if streams else np.zeros(0)
    quantized = np.clip(np.rint(mine * 32768), -32768, 32767)
    runs = streams[0]["runs"] if streams else []
    print(f"{path.name}: {len(mine)} samples in runs {runs[:4]}{' ...' if len(runs) > 4 else ''}")
    if not args.microsoft_direct:
        return [], False
    pcm = pathlib.Path(args.microsoft_direct) / "dmo-pcm" / (path.name + ".s16")
    if not pcm.exists():
        return [f"has no record of the decoder DMO in {args.microsoft_direct}"], True
    theirs = np.fromfile(pcm, dtype="<i2").astype(np.float64)
    known = VOICE_DAMAGED_EXPLAINED.get(path.name)
    counts = (len(theirs), len(mine))
    if known is not None:
        ok = counts == (known[0], known[1])
        print(f"  against the decoder DMO: Microsoft {counts[0]} samples, the analyzer {counts[1]}: {'differs as listed' if ok else 'DOES NOT DIFFER AS LISTED'} ({known[2]})")
        return ([] if ok else ["is listed as different and the counts are not those listed: update VOICE_DAMAGED_EXPLAINED"]), not ok
    if counts[0] != counts[1]:
        return [f"failed: the decoder DMO gives {counts[0]} samples, the analyzer {counts[1]}"], True
    first = runs[0][1] if len(runs) > 1 else len(mine)
    figure = decibels(theirs[:first], quantized[:first] - theirs[:first]) if first else 0.0
    print(f"  against the decoder DMO: {counts[0]} samples equal in number, {figure:.1f} dB before the first gap")
    # The hand-built files hold random fields, whose samples the decoders do not agree on (the figures decide nothing); the Windows files are held to the bound.
    if first and figure < VOICE_MICROSOFT_DB and path.name.startswith("derived-windows-"):
        return [f"failed: {figure:.1f} dB is below {VOICE_MICROSOFT_DB} dB"], True
    return [], False


def check_damaged(path, args, work):
    """A damaged-input file: the analyzer's samples against Microsoft's decoder's, which writes what it decodes with no gap."""
    folder = pathlib.Path(tempfile.mkdtemp(dir=work))
    subprocess.run([*shlex.split(args.pcmdump), str(folder), str(path)], check=True, capture_output=True)
    stream = json.loads(next(folder.glob("*.pcm.json")).read_text())["streams"][0]
    channels = stream["channels"]
    isLossless = "wma92lossless" in path.name
    if isLossless:
        bits = stream["bitsPerSample"]
        raw = array.array("h" if bits == 16 else "i")
        raw.frombytes((folder / stream["pcm"]).read_bytes())
        mine = array.array("f", (v / (1 << (bits - 1)) for v in raw))
    else:
        mine = read_floats(folder / stream["pcm"])
    print(f"{path.name}: {len(mine) // channels} samples in runs {stream['runs'][:4]}{' ...' if len(stream['runs']) > 4 else ''}")
    if not args.microsoft:
        return [], False
    pcm = pathlib.Path(args.microsoft) / (path.name + ".f32")
    if not pcm.exists():
        return [f"has no record of Microsoft's decoder in {args.microsoft}"], True
    theirs = read_floats(pcm)
    messages = []
    failed = False
    known = DAMAGED_EXPLAINED.get(path.name)
    if known is not None:
        kind, at, count, reason = known
        left, right = mine, theirs
        if kind == "analyzer":
            left = mine[:at * channels] + mine[(at + count) * channels:]
        elif kind == "microsoft":
            right = theirs[:at * channels] + theirs[(at + count) * channels:]
        if len(left) != len(right):
            return ["is listed as different and the sample counts are not those listed: update DAMAGED_EXPLAINED"], True
        values = sum(1 for i in range(0, len(left), channels) if any(left[i + c] != right[i + c] for c in range(channels))) if kind == "values" else 0
        figures = channel_figures(left, right, channels, len(left) // channels)
        holds = (kind == "values" and values == count) or (kind != "values" and max(f[0] for f in figures) <= RMS_BOUND and max(f[1] for f in figures) <= MAX_BOUND)
        print(f"  against Microsoft's decoder: {len(theirs) // channels} samples, the analyzer {len(mine) // channels}; {'differs as listed' if holds else 'DOES NOT DIFFER AS LISTED'} ({reason})")
        return ([] if holds else ["is listed as different and does not differ in the way listed: update DAMAGED_EXPLAINED"]), not holds
    if len(mine) != len(theirs):
        return [f"failed: Microsoft's decoder gives {len(theirs) // channels} samples, the analyzer {len(mine) // channels}"], True
    figures = channel_figures(mine, theirs, channels, len(theirs) // channels)
    rms = max(f[0] for f in figures)
    largest = max(f[1] for f in figures)
    holds = (rms == 0 and largest == 0) if isLossless else (rms <= RMS_BOUND and largest <= MAX_BOUND)
    print(f"  against Microsoft's decoder: {len(theirs) // channels} samples, RMS {rms:.2e}, largest {largest:.2e}: {'equal' if holds else 'DIFFERENT'}")
    if not holds:
        messages.append("failed: Microsoft's decoder differs")
    return messages, not holds


def check(path, args, work):
    if VOICE_DAMAGED.match(path.name):
        return check_voice_damaged(path, args, work)
    if DAMAGED.match(path.name):
        return check_damaged(path, args, work)
    if "wmavoice" in path.name or path.name.startswith("voice-") or path.name in VOICE_PUBLIC:
        return check_voice(path, args, work)
    if "wma92lossless" in path.name or "wma-lossless" in path.name:
        return check_lossless(path, args, work)
    if "wma10pro" in path.name:
        return check_professional(path, args, work)
    folder = pathlib.Path(tempfile.mkdtemp(dir=work))
    stream, mine = dump(args.pcmdump, folder, path)
    channels = stream["channels"]
    frame = frame_length(stream, path)
    runs = stream["runs"]
    messages = []
    failed = False
    if len(runs) != 1 or runs[0][0] not in (frame, 2 * frame):
        return [f"the runs are {runs}, not one that starts at {frame} or {2 * frame}"], True
    reference = ffmpeg_pcm(path, folder / "ffmpeg.f32")

    # ffmpeg's output starts at twice the frame length; a stream without the bit reservoir starts one frame earlier here, and those samples are left out of this comparison.
    ahead = (2 * frame - runs[0][0]) * channels
    count = min(len(mine) - ahead, len(reference) - frame * channels) // channels
    figures = channel_figures(mine[ahead:], reference, channels, max(count, 0))
    rms = max(f[0] for f in figures)
    largest = max(f[1] for f in figures)
    holds = rms <= RMS_BOUND and largest <= MAX_BOUND
    known = DIFFERENCES.get(path.name)
    if known is not None:
        if holds:
            messages.append(f"is listed as different ({known}) and no longer differs")
            failed = True
        elif path.name in DIFFERENCE_FRAMES:
            frames_out = differing_frames(mine[ahead:], reference, channels, max(count, 0), frame)
            if frames_out != DIFFERENCE_FRAMES[path.name]:
                messages.append(f"differs in the frames {frames_out}, the entry in DIFFERENCE_FRAMES lists {DIFFERENCE_FRAMES[path.name]}")
                failed = True
    elif not holds:
        messages.append(f"differs from ffmpeg: RMS {rms:.2e}, largest {largest:.2e} (bounds {RMS_BOUND:.2e} and {MAX_BOUND:.2e})")
        failed = True
    status = "differs as listed" if known is not None and not holds else "ok" if holds else "differs"
    print(f"{path.name}: {count} samples against ffmpeg, RMS {rms:.2e}, largest {largest:.2e}: {status}")
    if args.microsoft:
        messages += microsoft(path, mine, channels, args, frame)
        failed |= any("failed" in m for m in messages)
    return messages, failed


def external(path, args, work):
    """A file of Microsoft's encoder, version 1: the analyzer's output against Microsoft's decoder's and ffmpeg's, the figures only."""
    folder = pathlib.Path(tempfile.mkdtemp(dir=work))
    subprocess.run([*shlex.split(args.pcmdump), str(folder), str(path)], check=True, capture_output=True)
    streams = json.loads(next(pathlib.Path(folder).glob("*.pcm.json")).read_text())["streams"]
    if not streams:
        print(f"{path.name}: not read by the analyzer, which decodes no stream of it ({UNREAD.get(path.name, 'no reason listed')})")
        theirs = pathlib.Path(args.microsoft or ".") / (path.name + ".f32")
        if args.microsoft and theirs.exists():
            print(f"  Microsoft's decoder gives {len(read_floats(theirs))} floats of it")
        return ([] if path.name in UNREAD else ["is downloaded, not read by the analyzer and not in UNREAD: add it with its reason"]), path.name not in UNREAD
    stream = streams[0]
    mine = read_floats(pathlib.Path(folder) / stream["pcm"])
    channels = stream["channels"]
    frame = frame_length(stream, path, True)
    messages = []
    listed_unread = path.name in UNREAD
    if listed_unread:
        messages.append("is listed as not read and now is: update UNREAD")
    runs = stream["runs"]
    print(f"{path.name}: {stream['samples']} samples, {channels} channels at {stream['sampleRate']} Hz, runs {runs[:4]}{' ...' if len(runs) > 4 else ''}")
    if len(runs) != 1 or runs[0][0] not in (frame, 2 * frame):
        messages.append(f"the runs are not one that starts at {frame} or {2 * frame}: the figures below cover the samples as written, runs end to end")
    try:
        reference = ffmpeg_pcm(path, folder / "ffmpeg.f32")
        ahead = (2 * frame - runs[0][0]) * channels
        count = max(min(len(mine) - ahead, len(reference) - frame * channels) // channels, 0)
        figures = channel_figures(mine[ahead:], reference, channels, count)
        print(f"  against ffmpeg: {count} samples, RMS {max(f[0] for f in figures):.2e}, largest {max(f[1] for f in figures):.2e}")
    except (subprocess.CalledProcessError, FileNotFoundError) as error:
        messages.append(f"ffmpeg does not decode it: {error}")
    if args.microsoft:
        messages += microsoft(path, mine, channels, args, frame)
    return messages, listed_unread


MICROSOFT_STARTS_LATER = {"derived-ffmpeg-wmav1-noise-probe-mono-22k.asf"}


# The decoder object's samples are 16-bit integers: the analyzer's floats differ from them by the rounding to 16 bits (0.5 LSB at the most, an RMS of 2^-15 / sqrt(12)), so the bounds are
# those of the rounding plus the decoder's own difference: the rounding alone gives an RMS of 8.8e-6, the version 1 files 8.7e-6 to 9.2e-6, so the RMS bound leaves about 8 %.
DMO_RMS_BOUND = 1.0e-5
DMO_MAX_BOUND = 5.0e-5


def microsoft(path, mine, channels, args, frame):
    # The Source Reader refuses the first build's container (no Header Extension Object). The version 1 files of Microsoft's encoder are compared with the decoder object's samples
    # (dmo-pcm/ of --microsoft-direct, which the Windows run writes for them); without that folder, with the second build's file of the same input and profile, whose Source Reader samples
    # exist, except for the 48 kbit/s stereo file, whose first packet the codec wrote differently in the two builds (docs/formats/asf-wma.md): that file is then not compared.
    dmo = False
    if path.name.startswith("external-msaudio-wma1-"):
        direct = pathlib.Path(args.microsoft_direct or ".") / "dmo-pcm" / (path.name + ".s16")
        if args.microsoft_direct and direct.exists():
            samples = array.array("h")
            samples.frombytes(direct.read_bytes())
            if sys.byteorder == "big":
                samples.byteswap()
            theirs = array.array("f", (v / 32768.0 for v in samples))
            dmo = True
        elif path.name == "external-msaudio-wma1-stereo-44k-48.wma":
            print("  not compared with Microsoft's samples: its first packet differs from the second build's file, and the decoder object's samples need --microsoft-direct")
            return []
    if not dmo:
        twin = path.name.replace("external-msaudio-wma1-", "external-msaudio-v2-wma1-")
        pcm = pathlib.Path(args.microsoft) / (twin + ".f32")
        if not pcm.exists():
            return [f"has no record of Microsoft's decoder in {args.microsoft}"]
        theirs = read_floats(pcm)
    # The files written by ffmpeg carry no start time, so Microsoft's output begins one frame before the analyzer's first sample; the Windows files' begin with it.
    lead = min((0, frame), key=lambda n: sum(f[0] for f in channel_figures(mine, theirs[n * channels:], channels, min(len(mine), len(theirs) - n * channels) // channels, 4 * frame)))
    note = []
    if path.name in MICROSOFT_STARTS_LATER:
        # Microsoft's decoder wrote no output for the first block of this file (every line of every block is noise, the probe of make_wma_noise_probe_fixtures.py): the analyzer's first block is left out.
        mine = mine[frame * channels:]
        lead = 0
    theirs = theirs[lead * channels:]
    # The note of an earlier start is printed and does not count against --strict in the files it is expected in: those written by ffmpeg carry no start time, and the hand-built
    # held-exponents files keep the presentation times of their template, so Microsoft's output of them begins one frame (1,024 samples) before the analyzer's. The samples are compared
    # from the matching position and the counts are held all the same. In any other file an earlier start is a difference.
    expected = lead == frame and (path.name.startswith(("external-ffmpeg-", "derived-ffmpeg-")) or path.name.endswith("-held-exponents.asf"))
    started = f"Microsoft's output starts {lead} samples before the analyzer's"
    if lead:
        note.append(started)
    if len(theirs) != len(mine):
        note.append(f"Microsoft's decoder gives {len(theirs) // channels} samples, the analyzer {len(mine) // channels}")
    count = min(len(theirs), len(mine)) // channels
    figures = channel_figures(mine, theirs, channels, count)
    rms = max(f[0] for f in figures)
    largest = max(f[1] for f in figures)
    source = "the decoder object's samples at 16 bits" if dmo else "Microsoft's decoder"
    print(f"  against {source}: {count} samples, RMS {rms:.2e}, largest {largest:.2e}")
    rms_bound, max_bound = (DMO_RMS_BOUND, DMO_MAX_BOUND) if dmo else (RMS_BOUND, MAX_BOUND)
    if args.strict and (rms > rms_bound or largest > max_bound or any(n != started or not expected for n in note)):
        note.append("failed: Microsoft's decoder differs beyond the bounds")
    return note


def remove_decoded(args, work):
    """Removes the decoded files of the file just checked, so that one run holds those of one file at a time; --keep leaves all of them."""
    if not args.keep:
        for folder in pathlib.Path(work).iterdir():
            if folder.is_dir():
                shutil.rmtree(folder)


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--pcmdump", default=DEFAULT_PCMDUMP)
    parser.add_argument("--microsoft", help="the folder of a Windows run's PCM files")
    parser.add_argument("--microsoft-direct", help="the folder of a Windows run's artifact with dmo-pcm/, the decoder DMO's samples of the Voice files and of the version 1 files of Microsoft's encoder")
    parser.add_argument("--samples", help="the folder wma1_microsoft_samples.py downloaded the files of Microsoft's version 1 encoder into")
    parser.add_argument("--samples-only", action="store_true", help="with --samples: compare those files only, not the fixtures")
    parser.add_argument("--strict", action="store_true", help="fail where Microsoft's decoder differs beyond the bounds")
    parser.add_argument("--keep", help="a folder to keep the decoded files in")
    parser.add_argument("files", nargs="*")
    args = parser.parse_args(argv)
    if args.samples_only and args.samples:
        paths = []
    else:
        paths = [pathlib.Path(f) for f in args.files] or sorted({p for pattern in PATTERNS + PRO_PATTERNS + LOSSLESS_PATTERNS + VOICE_PATTERNS for p in FIXTURES.glob(pattern)} | set(LOSSLESS_EXTRA))
    if not paths and not args.samples:
        print("no fixtures found", file=sys.stderr)
        return 2
    failures = 0
    if not args.files and not args.samples_only:
        for problem in table_problems(paths):
            print(problem + "  FAILS")
            failures += 1
    external_count = 0
    work = args.keep or work_folder.temporary("wma-pcm-")
    pathlib.Path(work).mkdir(parents=True, exist_ok=True)
    for path in paths:
        messages, failed = check(path, args, work)
        remove_decoded(args, work)
        for message in messages:
            print(f"  {path.name}: {message}")
        failures += failed
    if args.samples:
        for sample in wma1_microsoft_samples.samples():
            path = pathlib.Path(args.samples) / sample["file"]
            if not path.exists():
                print(f"{sample['file']}: not downloaded, left out")
                continue
            messages, bad = external(path, args, work)
            remove_decoded(args, work)
            for message in messages:
                print(f"  {path.name}: {message}")
            failures += bool(bad)
        external_count = len(wma1_microsoft_samples.samples())
    extra = f" and {external_count} of the version 1 encoder of Microsoft" if args.samples else ""
    print(f"{len(paths)} files{extra}, {failures} failed")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
