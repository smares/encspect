#!/usr/bin/env python3
"""Compares the PCM that Encspect's DTS core decoder delivers with FFmpeg's, by position (docs/formats/dts.md, "Decoding"; docs/design/lossy-decoders.md, "As built: DTS core").

    crosscheck_dts_pcm.py [--pcmdump CMD] [--ffmpeg PATH] [--keep DIR] [--work DIR] [FILE ...]

CMD runs a built tests/Encspect.PcmDump, as for crosscheck_musepack_pcm.py. With no FILE the script takes every file of tests/fixtures/dts the decoder decodes, the ones with a decode golden: FFmpeg's encoder files
(external-ffmpeg-*.dts) and the hand-built subframes-* files, the reconstruct ones of which use no prediction and no vector quantization (frames with prediction and vector quantization decode with the tables of Annex D.10, which dts_tables.py reads from FFmpeg 6.1.1 because the PDF omits them).

The real files of tests/conformance/dts-hd-samples.json, if downloaded to .cache/dts-hd (check_dts_hd_samples.py does it), are compared too, their first 3 MB, as cores (`-core_only 1`): they use vector quantization.

A stream with XCh is compared with FFmpeg's decoder with the extension on (7 channels), and with libdca, which reads no XCh, as the core's downmix made of the analyzer's channels.

For each file the analyzer's samples (floats at full scale 1.0, in the stream's channel order, the LFE channel last) are compared by position with FFmpeg's decoder's (`ffmpeg -f dts`, 32-bit
float output in WAVE order, which the script puts into the core's order by the names of the speakers) under compare_pcm.py's bounds for a float reference: per channel the RMS of the
difference at most 2^-15 / sqrt(12) of full scale and its largest magnitude at most 2^-14. FFmpeg is a black box here; no source of it is read.

What the bounds rest on and what they hide: the decoder follows the specification's reconstruction in single precision, FFmpeg's decoder its own, so they agree to the rounding of
single precision (about 3e-7 RMS on these files). The specification gives no PCM scale; the decoder's scale was set from this comparison (FrameDecoder.OutputScale and LfeOutputScale), so a
wrong common factor would not show here. FFmpeg's interpolation of the LFE channel for LFF 1 (128 times) differs from Table D.8's filter in some taps (measured with a single-sample
impulse: taps 64, 65, 127, 255 and 511 of 512 differ by up to 15%); the analyzer follows the table, and the LFE channel of the file that uses it passes the bounds because its amplitude is small.

A second reference, libdca 0.0.7 (Ubuntu's libdca-dev; dca_pcm.c, a black box used through its public API, source never read), is independent of FFmpeg and so of the vector tables, which come from FFmpeg:

- dca_pcm.c decodes a raw stream in its own channel configuration (no downmix, level 1, bias 0); its samples are on the analyzer's scale and in its channel order (the LFE channel last).
- The real cores and FFmpeg's encoder files are compared as they are. libdca rounds its quantizer step sizes differently from Table D.2.1 for ABITS 22 to 26 (it uses the nominal 0.00008, 0.00004, ...; the table has the integers 336, 168, 84, 42 and 21 over 2^22, 0.14% more), which a 16-bit source at high resolution shows
  as a gain of 0.99864 on the lower bands (Master Audio 2.0 16bit: replacing the steps of those five ABITS by the nominal ones in a test build gave a difference of 7e-8 RMS and 1.2e-6 at most). So the bounds are those of the FFmpeg comparison plus 1.5e-3 of the channel's
  peak (and of its RMS): that margin is the table's rounding and is no bound for anything else.
- Every one of the 4,096 ADPCM coefficient vectors (D.10.1) and every one of the 1,024 high-frequency vectors (D.10.2) is checked alone: one frame for each, with one coded subband (prediction) or one vector quantized subband, compared frame by frame, with a bound of 1e-5 of the
  frame's peak (the figures reached are 1e-6 or less).
- The hand-built subframe files in HAND_BUILT_SKIP (the subframes-* files but the two quantizer ones and subframes-prediction-vector-quantized, and 14le-subframes) are not compared with libdca, each for the reason the script prints; the run fails when libdca agrees with one of them: its default is FILTS 1, the perfect reconstruction bank, which libdca decodes differently from the specification and FFmpeg (a gain of about 0.03 on the same frames with FILTS 0
  agreeing to 1e-5); sum/difference coding (libdca's output differs by a factor of about 2) and ADJ (about 1% in gain) are applied differently too; joint intensity coding is not decoded (the manifests say so).

- REAL_LIBDCA_SKIP lists the real files that only FFmpeg is compared with: libdca is outside the bounds on them by its step sizes (the figures stand there).
- FFMPEG_SKIP lists the files FFmpeg is not compared with: those whose X96 it cannot read in some frame, so that its output has another length.
- FFMPEG_DIFFERENCES lists the hand-built and real files where FFmpeg's decoder differs from the analyzer on purpose (subframes-prediction-vector-quantized.dts: FFmpeg predicts on vector quantized subbands, where the
  reading of 5.6, Table 5-29 does not). A listed file is held to caps of its own on the RMS and the largest magnitude, fails when FFmpeg agrees within the plain bounds, and is still compared with libdca.

The lossless extension's fixtures (tests/fixtures/dts/xll-coded with a pcm_md5 in their manifest; those without one hold damage or are refused on purpose) are compared exactly: the analyzer's
integers with FFmpeg's decoder's, the same length and every sample equal (docs/design/dts-xll-decoding.md, "FFmpeg comparison in CI").

Exit status 0 where every bound holds, 1 where one fails, 2 for a usage error.
"""

import argparse
import contextlib
import io
import json
import os
import pathlib
import array
import math
import shlex
import subprocess
import sys
import tempfile

import downloads
from import_dcadec_dts_fixtures import MIRROR as DCADEC_MIRROR, MOVED, MOVED_FROM, URL as DCADEC_URL

HERE = pathlib.Path(__file__).resolve().parent
ROOT = HERE.parents[1]
FIXTURES = ROOT / "tests" / "fixtures" / "dts"
DEFAULT_PCMDUMP = f"dotnet {ROOT / 'tests' / 'Encspect.PcmDump' / 'bin' / 'Release' / 'net11.0' / 'Encspect.PcmDump.dll'}"

# FFmpeg writes the channels of a layout in WAVE order.
WAVE_ORDER = ["front left", "front right", "front center", "LFE", "back left", "back right", "front left of center", "front right of center", "back center", "side left", "side right"]


def wave_rank(name):
    return WAVE_ORDER.index(name) if name in WAVE_ORDER else len(WAVE_ORDER)


def reorder(reference, layout):
    """FFmpeg's interleaved floats put into the order of layout (the core's), by the speakers' names."""
    import array

    channels = len(layout)
    samples = array.array("f")
    samples.frombytes(reference)
    wave = sorted(range(channels), key=lambda c: (wave_rank(layout[c]), c))
    out = array.array("f", bytes(len(samples) * 4))
    for position, core in enumerate(wave):
        out[core::channels] = samples[position::channels]
    return out.tobytes()


def has_xch(layout):
    """Whether the analyzer's channels are those of a 6.1 stream with XCh: a back center beside a side pair (the back center of a core's single surround comes without one)."""
    return "back center" in layout and "side left" in layout


def default_files():
    """The files the decoder decodes: those with a decode golden, so that this list and the decoder's fixture tests cannot drift."""
    return sorted(p for p in FIXTURES.glob("*.dts") if p.with_suffix(".decode.json").exists())


def core_frames(data):
    """The core frames of a stream alone, its extension substreams left out."""
    out, at = bytearray(), data.find(bytes.fromhex("7FFE8001"))
    while at >= 0:
        size = ((int.from_bytes(data[at:at + 12].ljust(12, b"\0"), "big") >> 36) & 0x3FFF) + 1
        out += data[at:at + size]
        at = data.find(bytes.fromhex("7FFE8001"), at + size)
    return bytes(out)


def real_files(work):
    """The first 3 MB of each real file in the cache, where they are; the two WAVE files hold their stream in the samples. Of a Master Audio file, which the analyzer
    decodes losslessly (check_dts_hd_samples.py compares that), the core frames alone are taken."""
    samples = json.loads((ROOT / "tests" / "conformance" / "dts-hd-samples.json").read_text(encoding="utf-8"))["samples"]
    lossless = {sample["file"] for sample in samples if "channel_sets" in sample}
    files = []
    cache = ROOT / ".cache" / "dts-hd"
    for path in sorted([*cache.glob("*.dts"), *cache.glob("*.wav")]):
        cut = work / ("real-" + path.name.replace(" ", "-"))
        data = path.read_bytes()[: 3 * 1024 * 1024]
        cut.write_bytes(core_frames(data) if path.name in lossless else data)
        files.append(cut)
    return files


# The files that get a margin, as a share of the channel's peak and RMS, beyond the float bounds, and why: libdca uses the nominal quantizer step sizes of D.2.1's third column
# (0.035, 0.019, ... 0.00008, 0.00004, 0.00002, 0.00001, 0.000005 for ABITS 11 to 26) where the table has the integers over 2^22, which differ by 2e-4 at ABITS 19 and 20 and by 0.14% at ABITS 22 to 26
# (336, 168, 84, 42 and 21 for 0.00008 ... 0.000005). Measured on each file by decoding with the nominal steps: the 2.0 16-bit file (ABITS 22 to 26 only) went from 4.3e-5 RMS and 3.3e-4 at most to
# 7e-8 and 1.2e-6; the 7.1 core's center channel from 8.8e-6 and 2.2e-4 to 3.4e-6 and 3.3e-5; the 11.025 kHz 5.1 file (ABITS 11 to 26) from 2.7e-5 to 3.4e-5 RMS and 8.5e-5 to 1.5e-4 at most
# to 2.1e-7 and 2.7e-6. Every other file is held to the plain bounds.
LIBDCA_STEP_MARGIN = {"real-Master-Audio-2.0-16bit.dts": 1.5e-3, "real-Master-Audio-7.1.dts": 1.5e-3, "external-ffmpeg-5.1-11k-384k.dts": 5e-4}
FLOAT_RMS = 2.0 ** -15 / math.sqrt(12.0)
FLOAT_MAX = 2.0 ** -14

# The real files not compared with libdca. The cause is its step sizes alone (LIBDCA_STEP_MARGIN above): for ABITS 11 to 26 it uses the nominal values of Table D.2.1's third
# column where the table has integers over 2^22. With the nominal values built into the analyzer in a test build, libdca agreed with it in every channel of each of these files
# (largest difference 5.4e-6, RMS at most 1.7e-7), and FFmpeg then differed by what libdca differs now. Measured as the tables stand (first 3 MB, libdca 0.0.7; bounds: RMS
# 8.8e-6, largest 6.1e-5), largest difference and RMS where that is outside too: 5.1 24bit channel 0 7.9e-5; 96-24 channels 1 to 4 1.3e-4 to 6.7e-4, RMS 1.7e-5 to 4.2e-5;
# ES 6.1 16bit channels 0 and 4 6.5e-5 and 6.2e-5; ES 6.1 - 5.1 16bit channel 0 1.8e-4; padded channels 0 to 2 1.0e-4 to 4.7e-4, RMS 1.0e-5 to 1.4e-5; scissorhands channels 0 to 2 9.4e-5 to 4.0e-4, RMS 1.3e-5 to
# 1.9e-5; 06_NEW_JAZZ channels 1 to 4 1.4e-4 to 9.0e-4, RMS 1.5e-5 in channel 3; dtswavsample14 channels 1 and 2 1.4e-4 and 1.5e-4, RMS 9.9e-6 and 1.2e-5. libdca's tool
# also reads raw streams only, not a WAVE file.
REAL_LIBDCA_SKIP = {name: "libdca's nominal quantizer step sizes (ABITS 11 to 26), which put it outside the bounds where FFmpeg agrees (see REAL_LIBDCA_SKIP)" for name in (
    "real-5.1-24bit.dts", "real-ES-6.1-16bit.dts", "real-ES-6.1---5.1-16bit.dts", "real-padded.dts", "real-scissorhands-4.0-48_24.dts", "real-06_NEW_JAZZ_SSQ3_ENERGY_DTS.wav",
    "real-dtswavsample14.wav")}

# The hand-built files not compared with libdca, each with the reason (the causes below apply to the hand-built subframe files as a set). A listed name that is no fixture, a listed file that
# is not decoded, and a listed file that libdca now agrees with, fail the run; every other file is compared with libdca.
SKIP_REASON = "FILTS 1 (libdca's perfect reconstruction bank differs from the specification's), sum/difference coding and ADJ (applied differently), and joint intensity coding (not decoded); the files are hand-built with these tools in every subframe, and libdca differs from the analyzer in every block of 512 samples of each of the six (checked with libdca 0.0.7), so the entry covers the whole file"

HAND_BUILT_SKIP = {name: SKIP_REASON for name in (
    "14le-subframes.dts", "subframes-five-one.dts", "subframes-huffman.dts", "subframes-linear.dts",
    "subframes-reconstruct-five-one.dts", "subframes-reconstruct-stereo.dts", "subframes-sum-difference-uneven.dts", "zero-bytes-subframes.dts")}
X96_LIBDCA = "libdca 0.0.7 reads the core alone, at half the sampling frequency"
HAND_BUILT_SKIP |= {name: X96_LIBDCA for name in ("x96-coded.dts", "x96-coded-highres.dts", "x96-tones.dts", "x96-unreadable.dts", "x96-lost-frame.dts")}
REAL_LIBDCA_SKIP |= {name: X96_LIBDCA for name in ("real-96-24.dts", "real-chronos---96-24.dts")}
HAND_BUILT_SKIP |= {name: "joint intensity coding (libdca 0.0.7 does not decode it and rejects every frame)" for name in (
    "subframes-joint-linear.dts", "subframes-joint-later-source.dts", "subframes-joint-prediction.dts")}


# The files where FFmpeg's decoder differs from the analyzer's, each as (the reason, the largest RMS per channel, the largest magnitude per channel, both in full scale): the file is held
# to these caps, so a difference that grows beyond what the rule explains fails. The run fails when FFmpeg agrees with a listed file within the plain bounds (remove the entry) and when a listed name
# is no fixture with a decode golden, the real files (real-*) left out, which are compared only where they were downloaded. A file may be in HAND_BUILT_SKIP as well; libdca compares the others.
FFMPEG_DIFFERENCES = {
    "subframes-prediction-vector-quantized.dts": (
        "FFmpeg 8.0.1 applies subband prediction to the vector quantized subbands (28 to 30 counted from 1) where the file sets a prediction mode, and the analyzer does not. The analyzer reads ETSI TS 102 114 "
        "5.6, Table 5-29 so (its loop over the subbands below nVQSUB holds InverseADPCM; the text is not explicit, C.3.3 gives no exception, and X96's Table 6-10 predicts there), "
        "and libdca 0.0.7 (compared on this file, within 1.4e-8) and oxideav-dts (MIT, commit 1a994ea, a black-box run) agree with it. Measured against FFmpeg: RMS 1.3e-4 and largest 5.8e-4 in channel 1, "
        "9e-6 and 3.5e-5 in channel 0",
        3e-4, 1e-3),
    "xch-not-es.dts": (
        "FFmpeg 8.0.1 takes the XCh channel out of the surround pair only where the ES flag of PCMR is set (observed on this file and its twin xch-tones.dts, which differ in that flag alone); the analyzer "
        "always does, as 6.4.1 makes the down-mix a condition of XCh. Measured against FFmpeg: channels 3 and 4 RMS 5.3e-3 and largest 8.2e-3, the center surround's share",
        6e-3, 9e-3),
    "x96-coded.dts": (
        "X96's noise subbands and the subbands that predict from them hold each decoder's own noise. Without the noise the two agree with a model of the text to 1e-9 RMS (docs/formats/dts.md, \"Decoding\")", 3e-4, 3e-3),
    "x96-coded-highres.dts": ("as x96-coded.dts: each decoder's own noise", 2e-4, 1e-3),
    "xbr-unreadable.dts": ("FFmpeg adds the XBR of a subframe that does not end with 0xFFFF; the analyzer decodes that unit from its core", 1e-4, 5e-4),
    "xbr-lost-frame.dts": ("FFmpeg adds the XBR of a frame whose header CRC-16 fails; the analyzer decodes that unit from its core", 1e-4, 5e-4),
    "xbr-x96.dts": ("FFmpeg 8.0.1 adds XBR beside X96 in the core frame; the analyzer does not yet (the lead's decision 4: no real file)", 3e-4, 1e-3),
    "xbr-set-short.dts": ("FFmpeg adds residuals of the first channel from a set that states a size ending inside its last subframe; the analyzer decodes that unit from its core", 3e-4, 1e-3),
    "real-96-24.dts": (
        "X96's noise is each decoder's own, and FFmpeg interpolates the LFE channel to 96 kHz linearly where the analyzer uses the filter of Table 6-11. With the noise subbands taken out of the difference the primary channels "
        "agree to about 4e-7 RMS (docs/formats/dts.md, \"Decoding\")", 3e-4, 1e-3),
    "real-chronos---96-24.dts": ("X96's noise is each decoder's own, as for real-96-24.dts", 2e-5, 2e-4),
}

XBR_LIBDCA = "libdca 0.0.7 reads the core alone, without XBR"
HAND_BUILT_SKIP |= {name: XBR_LIBDCA for name in ("xbr-tones.dts", "xbr-coded.dts", "xbr-coded-xch.dts", "xbr-unreadable.dts", "xbr-lost-frame.dts", "xbr-x96.dts",
                                                  "xbr-joint-sum-difference.dts", "xbr-xch-stereo.dts", "xbr-ends.dts", "xbr-set-short.dts", "xbr-x96-above-32.dts")}
REAL_LIBDCA_SKIP |= {name: XBR_LIBDCA for name in ("real-Hi-Res-5.1-24bit.dts", "real-Hi-Res-6.1-24bit.dts")}
# The files whose samples FFmpeg cannot be compared with position by position.
FFMPEG_SKIP = {name: "FFmpeg gives a frame whose X96 it cannot read at 48 kHz, so its output is shorter than the analyzer's" for name in ("x96-unreadable.dts", "x96-lost-frame.dts")}
HAND_BUILT_SKIP |= {name: "libdca 0.0.7 reads the core alone, with XXCH's channels left in the downmix" for name in ("xxch-coded.dts", "xxch-sum-difference.dts", "xxch-side-core.dts",
                                                                                                             "xxch-not-embedded.dts", "xxch-mask-change.dts", "xxch-sets-change.dts", "xxch-bad-fields.dts", "xxch-xbr.dts")}
FFMPEG_DIFFERENCES["xxch-sum-difference.dts"] = ("FFmpeg 8.0.1 does not undo the core's sum/difference coding where XXCH is decoded; the analyzer does, as clause 5.4.1 has it for every core",
                                                  4e-3, 2e-2)
FFMPEG_SKIP |= {name: "FFmpeg decodes the frames whose XXCH the analyzer refuses, or decodes them otherwise, so its output differs around the analyzer's gaps"
                for name in ("xxch-bad-fields.dts", "xxch-sets-change.dts")}
FFMPEG_SKIP["xbr-xch-stereo.dts"] = "FFmpeg decodes XCh's channel beside a 2/0 core, which the analyzer does not, so its output has a channel more"


def build_libdca(work):
    tool = work / "dca_pcm"
    result = subprocess.run(["cc", "-O2", "-o", str(tool), str(HERE / "dca_pcm.c"), "-ldca"], capture_output=True, text=True)
    if result.returncode != 0:
        if os.environ.get("CI"):
            raise SystemExit("libdca is not available, which a CI run needs as the second reference (install libdca-dev): " + result.stderr[:200])
        print("libdca is not available, its comparison is not made:", result.stderr[:200])
        return None
    return tool


def read_floats(data):
    values = array.array("f")
    values.frombytes(data)
    return values


def compare_libdca(path, dump_command, tool, work):
    """The decoder's PCM against libdca's, per channel, in the same order (the analyzer's: the LFE channel last, libdca's too)."""
    dump = work / (path.stem + ".libdca")
    result = subprocess.run(shlex.split(dump_command) + [str(dump), str(path)], capture_output=True)
    info = json.loads((dump / f"0000-{path.name}.pcm.json").read_text())["streams"][0]
    channels = info["channels"]
    mine = read_floats((dump / info["pcm"]).read_bytes())
    layout = info["channelLayout"]
    if has_xch(layout):
        # libdca reads no XCh, so its surround pair is the core's downmix: the same is made of the analyzer's channels, Ls + 0.7071 Cs and Rs + 0.7071 Cs (6.4.1).
        center = layout.index("back center")
        kept = [mine[c::channels] for c in range(channels)]
        for pair in ("side left", "side right"):
            c = layout.index(pair)
            kept[c] = array.array("f", (x + math.sqrt(0.5) * y for x, y in zip(kept[c], kept[center])))
        del kept[center]
        channels -= 1
        mine = array.array("f", bytes(4 * channels * len(kept[0])))
        for c, plane in enumerate(kept):
            mine[c::channels] = plane
    out = work / (path.stem + ".libdca.f32")
    run = subprocess.run([str(tool), str(path), str(out)], capture_output=True, text=True)
    if run.returncode != 0 or not out.exists():
        return [f"libdca did not decode it: {run.stderr[:200]}"]
    theirs = read_floats(out.read_bytes())
    count = min(len(mine), len(theirs)) // channels
    problems = []
    if abs(len(mine) - len(theirs)) // channels > 2048:
        problems.append(f"the lengths differ: {len(mine) // channels} and {len(theirs) // channels} samples")
    for c in range(channels):
        a = mine[c::channels][:count]
        b = theirs[c::channels][:count]
        diff = [x - y for x, y in zip(a, b)]
        peak = max((abs(x) for x in a), default=0.0)
        rms_signal = math.sqrt(sum(x * x for x in a) / max(1, count))
        rms = math.sqrt(sum(d * d for d in diff) / max(1, count))
        largest = max((abs(d) for d in diff), default=0.0)
        margin = LIBDCA_STEP_MARGIN.get(path.name, 0.0)
        ok = rms <= FLOAT_RMS + margin * rms_signal and largest <= FLOAT_MAX + margin * peak
        print(f"  channel {c}: RMS {rms:.2e} (bound {FLOAT_RMS + margin * rms_signal:.2e}), largest {largest:.2e} (bound {FLOAT_MAX + margin * peak:.2e}) {'ok' if ok else 'OUTSIDE THE BOUND'}")
        if not ok:
            problems.append(f"channel {c} is outside the bounds")
    return problems


def scan_frames(kind):
    """One frame for each ADPCM coefficient vector (a coded subband with prediction) or each high-frequency vector (a vector quantized subband), mono, FILTS 0 (the vector quantized frames have 4 subsubframes, 1,024 samples, so all 32 elements of a vector count)."""
    sys.path.insert(0, str(HERE))
    import dts_coded as coded
    import dts_model as model

    index = [0]

    def silent(bits, p, nch, subs, vqsub, joinx, bhuff, shuff, ssc, header="core"):
        import random

        rng = random.Random(index[0] + 7)
        bits.put(ssc[0] - 1, 2)
        bits.put(0, 3)
        if kind == "adpcm":
            bits.put(1, 1)
            bits.put(0, 1)
            bits.put(index[0], 12)
            for n in range(vqsub[0]):
                bits.put(4 if n == 0 else 0, 4)
            coded.put_huffman(bits, "A4", 0)
            bits.put(30, 6)
            for sub in range(ssc[0]):
                coded.put_samples(bits, rng, 4, 0, None)
                if sub == ssc[0] - 1:
                    bits.put(0xFFFF, 16)
        else:
            for _ in range(subs[0]):
                bits.put(0, 1)
            for _ in range(vqsub[0]):
                bits.put(0, 4)
            for _ in range(subs[0] - vqsub[0]):
                bits.put(30, 6)
            for _ in range(subs[0] - vqsub[0]):
                bits.put(index[0], 10)
            for sub in range(ssc[0]):
                if sub == ssc[0] - 1:
                    bits.put(0xFFFF, 16)

    original = model.silent_subframes
    model.silent_subframes = silent
    try:
        frames = []
        count = 4096 if kind == "adpcm" else 1024
        for i in range(count):
            index[0] = i
            if kind == "adpcm":
                frames.append(model.core_frame(size=256, rate=29, amode=0, nch=1, subs=[0], vqsub=[31], joinx=[0], thuff=[0], shuff=[5], bhuff=[5], sel=[[0] * 10], nblks=15, hflag=1, filts=0))
            else:
                frames.append(model.core_frame(size=256, rate=29, amode=0, nch=1, subs=[30], vqsub=[30], joinx=[0], thuff=[0], shuff=[5], bhuff=[5], sel=[[0] * 10], nblks=31, hflag=1, filts=0))
        return b"".join(frames), count
    finally:
        model.silent_subframes = original


def scan_libdca(kind, dump_command, tool, work):
    data, count = scan_frames(kind)
    path = work / f"scan-{kind}.dts"
    path.write_bytes(data)
    dump = work / f"scan-{kind}.dump"
    subprocess.run(shlex.split(dump_command) + [str(dump), str(path)], capture_output=True)
    mine = read_floats((dump / f"0000-{path.name}.s0.pcm").read_bytes())
    out = work / f"scan-{kind}.f32"
    subprocess.run([str(tool), str(path), str(out)], capture_output=True)
    theirs = read_floats(out.read_bytes())
    frame = 512 if kind == "adpcm" else 1024
    worst = 0.0
    bad = []
    for i in range(count):
        a = mine[i * frame:(i + 1) * frame]
        b = theirs[i * frame:(i + 1) * frame]
        if len(a) < frame or len(b) < frame:
            bad.append(i)
            continue
        peak = max(abs(x) for x in a)
        largest = max(abs(x - y) for x, y in zip(a, b))
        relative = largest / peak if peak > 0 else (0.0 if largest == 0 else 1.0)
        worst = max(worst, relative)
        if relative > 1e-5:
            bad.append(i)
    print(f"scan of the {'ADPCM coefficient' if kind == 'adpcm' else 'high-frequency'} vectors against libdca: {count} frames, largest difference {worst:.1e} of the frame's peak, {len(bad)} outside 1e-5 {'ok' if not bad else bad[:10]}")
    return bad


def lossless_files():
    folder = FIXTURES / "xll-coded"
    return sorted(p for p in [*folder.glob("*.dts"), *folder.glob("*.mp4")] if "pcm_md5" in json.loads(p.with_name(p.stem + ".expected.json").read_text())["crosscheck"])


def compare_lossless(path, args, work):
    """The analyzer's integers against FFmpeg's, sample for sample; returns what differs, or None."""
    dump = work / ("xll-" + path.stem)
    result = subprocess.run(shlex.split(args.pcmdump) + [str(dump), str(path)], capture_output=True)
    if result.returncode != 0:
        return f"PcmDump failed: {result.stderr.decode(errors='replace')[:300]}"
    info = json.loads((dump / f"0000-{path.name}.pcm.json").read_text())["streams"][0]
    demuxer = ["-f", "dts"] if path.suffix == ".dts" else []
    reference = subprocess.run([args.ffmpeg, "-v", "error", "-nostdin", *demuxer, "-i", str(path), "-f", "s32le", "-acodec", "pcm_s32le", "-"], capture_output=True)
    if reference.returncode != 0 or not reference.stdout:
        return f"FFmpeg did not decode it: {reference.stderr.decode(errors='replace')[:300]}"
    bits, channels, layout = info["bitsPerSample"], info["channels"], info["channelLayout"]
    width = (bits + 7) // 8
    data = (dump / f"0000-{path.name}.s0.pcm").read_bytes()
    ours = array.array("i", (int.from_bytes(data[k:k + width], "little", signed=True) for k in range(0, len(data), width)))
    # FFmpeg writes the channels in WAVE order, its samples at the top of 32 bits.
    order = sorted(range(channels), key=lambda c: (wave_rank(layout[c]), c))
    theirs = array.array("i")
    theirs.frombytes(reference.stdout)
    if len(theirs) != len(ours):
        return f"{len(ours)} samples, FFmpeg gives {len(theirs)}"
    for position, channel in enumerate(order):
        if any(a != b >> (32 - bits) for a, b in zip(ours[channel::channels], theirs[position::channels])):
            return f"channel {channel} differs"
    return None


# The file with XXCH moved into the core frame, whose channels the set names otherwise.
MOVED_CORE = "moved"
MOVED_NAMES = {"front center": "C", "front left": "L", "front right": "R", "side left": "Lss", "side right": "Rss", "back left": "Lsr", "back right": "Rsr"}
# The dcadec-samples set's reference WAVs (import_dcadec_dts_fixtures.py), per file and channel, by SHA-256. Only the files whose channels are all
# decoded are compared, and no LFE channel: the references' LFE differs from the analyzer's and FFmpeg's by about 13 % (it has a kink every 64
# samples, which the interpolation of clause C.3.7 does not give).
DCADEC_REFERENCES = {
    "core_51_24_48_768_0": {"C": "ea6fa3afe047c0247706b255c18776dc433672687f97734135a33cfcf5bfec2c", "L": "bc246bc485d128f0295cd3ec3b92681ecb4aa2ecb1311358f2bd6c5d6372a11b", "Ls": "3cbf9cee70b0e5e2f9c39507e1cc74336461d8343f3e66991d9baf76d8eaf90d", "R": "dfe47d1d731de7a4773a5d5b31257ce2a42bf345b2f3ec43d084c73d6d3f890a", "Rs": "4fdf9fb4c5ce8521447deaea129ab5a01c71f30a4c6ff9485a13e1315e73bfdc"},
    "core_51_24_48_768_1": {"C": "641857d30b04fcb439c53aefd884ef0ed41940befdfae3efda5e38f46617c563", "L": "f077d2268688595925b09336f548d6e142b708f03d504ade53e0248860ada2c1", "Ls": "5aa65525121561199e66685c0a63f21bdf095d7dacf556b147dca97c1142e44a", "R": "ebd82ed6d2e9fca8bb3a4d0bd4d2b52157600fe4eac6542d00c2088ce11be4aa", "Rs": "d1b1f8c2135fccc610b8675d9c4ca2beddb6c00863241ac7d3e1eb9045ee43b1"},
    "x96_51_24_96_1509": {"C": "826c2338b9cbbebec8a1eecfb0389dde9cb35f56b1353bb463d70f0bcebf97c9", "L": "6088a666b26c2b60c0c51c5f1a47b433f054a392c911c15c14f84c1d6d557856", "Ls": "40040698c323cec28a5cd93f6ae9bfdd0a3bbb675b1515d442d67674bfab12c1", "R": "6088a666b26c2b60c0c51c5f1a47b433f054a392c911c15c14f84c1d6d557856", "Rs": "edc351c601a23e2f8b2c0f97abb49c6cc4bef24946b53fbd897c3da8bb4e62d5"},
    "xbr_51_24_48_3840": {"C": "1836153f03fa0c7553085217f268ba5b23fc61b6f1ca85a79763880e1d6482de", "L": "f921d88a6faebc206977bee32b8a0be49f3ac3bf2cfd8ec62de4e5d81d15564d", "Ls": "3607e238c30231fff50d788355650982ba75ace8695b8884ba1944e4d282328e", "R": "680efd36c2a81cf60c0306f3da56827061ee3e20dbf69d95c95f21164ba28a3f", "Rs": "61199b0e3439363695cd20a6f22ddd33fb526406601834e590b36708cb05bc46"},
    "xbr_xch_61_24_48_3840": {"C": "c5a9b4d177b4b8b1b005215db2c28321ee96726d09334c7e551ab729e64c4523", "Cs": "4198984b949b7d60d3642f7956fc16a1f227ff49947b526757e912f988b799ac", "L": "5635e048f1033342d18ffb5db9ffc050a829a42fb9360fa1a54cf2cf47573686", "Ls": "427634c3908f951962027de6f9956d613df0ff953caaf90c4e4cb726d2423637", "R": "4eb89b690db9589e0f99fb1d2cb82191294a83183f167e78d3196dd53d09906b", "Rs": "317e4e8dce26fc433b3508baab6d21c2b05ce6fb46f8ec80c8841e05ca4b706b"},
    "xch_61_24_48_768": {"C": "7e4076a36b8dc26bdef4aa30e82e95657a99d0ba2e6289b870cd43467faf451c", "Cs": "7daad8b92ad1b2915aaaa9358fef9fff78bfa630c338af2fde5b7edb8e4382c7", "L": "1cd38fccb364dee7f8afe7a667561c3fdedea481cc43f7c76eb7d23de33a874e", "Ls": "55c97adc9c1e265686f1ecfde6c11b285249e31a59e5365751a69b69b4bef418", "R": "1cd38fccb364dee7f8afe7a667561c3fdedea481cc43f7c76eb7d23de33a874e", "Rs": "29ac4e8c11aea40c2eeaf043798074bced5a48c08f0e49f30ac6b4919dbcbd55"},
    MOVED_CORE: {"C": "1c8c47a7689dea2a2762d3fe027647cdd5e7c97e3569edbddf7b9b7cc140da03", "L": "e33a4b31010cee6901722a777d367c1beed97c79e67827591c6f45f4bd4ec23c", "R": "e33a4b31010cee6901722a777d367c1beed97c79e67827591c6f45f4bd4ec23c", "Lsr": "3c4e229f641a9c2bc6ae3a273f76854020d3fac4e19965fb6c9c90bffcb844b6", "Rsr": "6340101706b517aa6ce4e581a44a2a385fbdb20f0f255023ed327f8d4d8eef71", "Lss": "1049a8d0a6faa1381b5f2d93a28776cfd6ba9ab94525df3de09a4521def9b9dd", "Rss": "214c0608168892a1597641259e2b9f4910a41d74852ecdf80081f92d86c709fe"},
}
DCADEC_NAMES = {"front center": "C", "front left": "L", "front right": "R", "back left": "Ls", "back right": "Rs", "side left": "Ls", "side right": "Rs",
                "back center": "Cs"}
# The largest RMS difference of a channel, in LSB of 24 bits (2 to 6 measured, 10 for the surrounds beside XCh and XBR).
DCADEC_RMS = 12
# The surrounds of the file with XXCH moved into the core frame, which the limiting above only approximates (32 measured).
MOVED_SURROUND_RMS = 40


def compare_dcadec(args, work):
    """The analyzer's PCM against the references of the dcadec-samples set. Returns the number of files that differ.

    The references start 1,024 samples in at 48 kHz (2,048 at 96 kHz). They limit the samples to 24 bits, and beside XCh the core's surround pair and
    Cs already before Cs is taken out, with 23170 / 32768 (D.11's 16-bit value) for the 0,7071 of clause 6.4.1: the analyzer follows the clause and
    does not limit, as FFmpeg does not, so the pair is put back together and taken apart the reference's way here."""
    cache = HERE.parents[1] / ".cache" / "dcadec"
    cache.mkdir(parents=True, exist_ok=True)
    limit = lambda value: max(-(1 << 23), min((1 << 23) - 1, value))
    failed = 0
    for name, channels in DCADEC_REFERENCES.items():
        path = FIXTURES / "dcadec" / (f"external-dcadec-{name}.dtshd".replace("_", "-") if name != MOVED_CORE else MOVED + ".dts")
        dump = work / path.stem
        result = subprocess.run(shlex.split(args.pcmdump) + [str(dump), str(path)], capture_output=True)
        if result.returncode != 0:
            print(f"{path.name}: PcmDump failed: {result.stderr.decode(errors='replace')[:300]}")
            failed += 1
            continue
        info = json.loads((dump / f"0000-{path.name}.pcm.json").read_text())["streams"][0]
        samples = array.array("f")
        samples.frombytes((dump / f"0000-{path.name}.s0.pcm").read_bytes())
        layout = info["channelLayout"]
        names = MOVED_NAMES if name == MOVED_CORE else DCADEC_NAMES
        ours = {names[speaker]: [value * (1 << 23) for value in samples[index::len(layout)]] for index, speaker in enumerate(layout) if speaker != "LFE"}
        if name == MOVED_CORE:
            # The references limit the core's surround pair, which holds XXCH's rear pair at -3 dB (scale and coefficient alike), to 24 bits before it is taken out.
            scale = 23170 / 32768
            for side, rear in (("Lss", "Lsr"), ("Rss", "Rsr")):
                ours[side] = [limit(scale * (s + r)) / scale - limit(r) for s, r in zip(ours[side], ours[rear])]
        if "Cs" in ours:
            for side in ("Ls", "Rs"):
                ours[side] = [limit(limit(s + 0.70710678 * c) - 23170 / 32768 * limit(c)) for s, c in zip(ours[side], ours["Cs"])]
        offset = 1024 * (info["sampleRate"] // 48000)
        worst = []
        source = MOVED_FROM if name == MOVED_CORE else name
        for channel, digest in channels.items():
            file = f"reference/{source}_{channel}.wav"
            wav = cache / f"{source}_{channel}.wav"
            downloads.fetch([DCADEC_URL + file, downloads.private(DCADEC_MIRROR + file)], digest, wav)
            data = wav.read_bytes()
            width = int.from_bytes(data[34:36], "little") // 8
            start = data.index(b"data") + 8
            expected = [int.from_bytes(data[k:k + width], "little", signed=True) for k in range(start, len(data), width)]
            found = ours[channel][offset:offset + len(expected)]
            rms = math.sqrt(sum((limit(a) - b) ** 2 for a, b in zip(found, expected)) / len(expected)) if len(found) == len(expected) else math.inf
            worst.append((rms, channel))
        # Each channel against its own bound, and the one nearest to it reported.
        bounds = {"Lss": MOVED_SURROUND_RMS, "Rss": MOVED_SURROUND_RMS} if name == MOVED_CORE else {}
        _, rms, channel = max((rms / bounds.get(channel, DCADEC_RMS), rms, channel) for rms, channel in worst)
        print(f"{path.name}: {'agrees with' if rms <= bounds.get(channel, DCADEC_RMS) else 'DIFFERS from'} its references (largest RMS {rms:.1f} LSB of 24 bits, {channel})")
        failed += rms > bounds.get(channel, DCADEC_RMS)
    return failed


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("files", nargs="*", type=pathlib.Path)
    parser.add_argument("--pcmdump", default=DEFAULT_PCMDUMP)
    parser.add_argument("--ffmpeg", default="ffmpeg")
    parser.add_argument("--keep", type=pathlib.Path)
    parser.add_argument("--work", type=pathlib.Path)
    args = parser.parse_args()
    status = 0
    with tempfile.TemporaryDirectory() as temp:
        work = args.work or pathlib.Path(temp)
        work.mkdir(parents=True, exist_ok=True)
        files = args.files or default_files() + real_files(work)
        tool = build_libdca(work)
        seen_skipped = set()
        seen_differences = set()
        for path in files:
            dump = work / path.stem
            result = subprocess.run(shlex.split(args.pcmdump) + [str(dump), str(path)], capture_output=True)
            if result.returncode != 0:
                print(f"{path.name}: PcmDump failed: {result.stderr.decode(errors='replace')[:300]}")
                status = 2
                continue
            manifest = dump / f"0000-{path.name}.pcm.json"
            info = json.loads(manifest.read_text())["streams"][0]
            if path.name in FFMPEG_SKIP:
                print(f"{path.name}: FFmpeg skipped: {FFMPEG_SKIP[path.name]}")
            else:
                # FFmpeg's core alone, but for a stream with XCh, whose sixth channel FFmpeg decodes and takes out of the pair as the analyzer does, and for one with X96, which it decodes at 96 kHz.
                core_only = [] if has_xch(info["channelLayout"]) or len(info["channelLayout"]) > 6 or info["streamCodec"] in ("DTS 96/24", "DTS-HD High Resolution Audio") else ["-core_only", "1"]
                reference = subprocess.run([args.ffmpeg, "-v", "error", "-nostdin", *(["-f", "dts"] if path.suffix == ".dts" else []), *core_only, "-i", str(path), "-f", "f32le", "-acodec", "pcm_f32le", "-"], capture_output=True)
                if reference.returncode != 0 or not reference.stdout:
                    print(f"{path.name}: FFmpeg did not decode it: {reference.stderr.decode(errors='replace')[:300]}")
                    status = 2
                    continue
                raw = work / f"{path.stem}.ref"
                raw.write_bytes(reorder(reference.stdout, info["channelLayout"]))
                command = [sys.executable, str(HERE / "compare_pcm.py"), str(manifest), "--reference", str(raw), "--reference-format", "float32", "--reference-channels", str(info["channels"])]
                output = subprocess.run(command, capture_output=True, text=True)
                if path.name in FFMPEG_DIFFERENCES:
                    reason, rms_cap, max_cap = FFMPEG_DIFFERENCES[path.name]
                    seen_differences.add(path.name)
                    if output.returncode == 0:
                        print(f"{path.name}: FFmpeg now agrees, so its FFMPEG_DIFFERENCES entry is not needed: remove it")
                        status = 1
                    else:
                        capped = subprocess.run(command + ["--rms", str(rms_cap), "--max-abs", str(max_cap)], capture_output=True, text=True)
                        print(f"{path.name}: DIFFERS as listed, within its caps (RMS {rms_cap:.1e}, largest {max_cap:.1e}): {reason}" if capped.returncode == 0
                              else f"{path.name}: DIFFERS beyond its caps (RMS {rms_cap:.1e}, largest {max_cap:.1e}), more than the listed reason explains")
                        print(capped.stdout)
                        if capped.returncode != 0:
                            status = 1
                else:
                    print(f"{path.name}: {'agrees' if output.returncode == 0 else 'DIFFERS'}")
                    if output.returncode != 0:
                        print(output.stdout)
                        status = 1
            if tool is not None:
                if path.name in REAL_LIBDCA_SKIP:
                    # libdca's tool reads a raw stream: a WAVE file's is what follows its 44 bytes of headers.
                    stream = path
                    if path.suffix == ".wav":
                        stream = work / f"{path.stem}-stream.dts"
                        stream.write_bytes(path.read_bytes()[44:])
                    with contextlib.redirect_stdout(io.StringIO()):
                        differs = compare_libdca(stream, args.pcmdump, tool, work)
                    if not differs:
                        print(f"{path.name}: libdca now agrees, so its REAL_LIBDCA_SKIP entry is not needed: remove it")
                        status = 1
                    else:
                        print(f"  libdca skipped: {REAL_LIBDCA_SKIP[path.name]} ({len(differs)} findings: {differs[0][:80]})")
                elif path.name in HAND_BUILT_SKIP:
                    seen_skipped.add(path.name)
                    with contextlib.redirect_stdout(io.StringIO()):
                        differs = compare_libdca(path, args.pcmdump, tool, work)
                    if not differs:
                        print(f"{path.name}: libdca now agrees, so its HAND_BUILT_SKIP entry is not needed: remove it")
                        status = 1
                    else:
                        print(f"  libdca skipped: {HAND_BUILT_SKIP[path.name]}")
                else:
                    problems = compare_libdca(path, args.pcmdump, tool, work)
                    if problems:
                        print(f"{path.name}: libdca DIFFERS: {problems}")
                        status = 1
            if args.keep and path.name not in FFMPEG_SKIP:
                args.keep.mkdir(parents=True, exist_ok=True)
                (args.keep / f"{path.stem}.ref.f32").write_bytes(raw.read_bytes())
        if not args.files:
            for path in lossless_files():
                problem = compare_lossless(path, args, work)
                print(f"{path.name}: {'exact' if problem is None else 'DIFFERS: ' + problem}")
                if problem is not None:
                    status = 1
            if compare_dcadec(args, work):
                status = 1
            # A real file is compared only where it was downloaded (real_files); CI runs this script before that.
            for name in sorted(name for name in set(FFMPEG_DIFFERENCES) - seen_differences if not name.startswith("real-")):
                print(f"{name}: listed in FFMPEG_DIFFERENCES and not compared (it is no fixture with a decode golden, or PcmDump or FFmpeg failed on it above): remove it or fix the failure")
                status = 1
        if tool is not None and not args.files:
            for name in sorted(set(HAND_BUILT_SKIP) - seen_skipped):
                print(f"{name}: listed in HAND_BUILT_SKIP and not skipped (it is no fixture with a decode golden): remove it")
                status = 1
            for kind in ("adpcm", "vq"):
                if scan_libdca(kind, args.pcmdump, tool, work):
                    status = 1
    return status


if __name__ == "__main__":
    sys.exit(main())
