#!/usr/bin/env python3
"""Compares the PCM that Encspect's HE-AAC decoder (SBR and parametric stereo) delivers with FFmpeg's (docs/formats/aac.md, "Decoding"; docs/development.md, "AAC decoding").

    crosscheck_he_aac_pcm.py [--pcmdump CMD] [--ffmpeg PATH] [--max-ratio R] [FILE ...]

With no FILE the script takes every ADTS and M4A file of tests/fixtures/aac and the hand-built mp4/ps-34-bands.m4a and mp4/ps-mixed-bands.m4a (intensity differences in 34 bands, coherences in 20) and mp4/ps-phase-10-bands.m4a, ps-phase-20-bands.m4a and ps-phase-34-bands.m4a (inter-channel and overall phase differences and mixing procedure Rb) and mp4/sbr-downsampled.m4a (downsampled SBR of AAC LC: the analyzer's output equals FFmpeg's to 2e-4 of its RMS, and so on matroska/aac-legacy-sbr-core-rate.mka) and mp4/ps-downsampled.m4a (parametric stereo over downsampled SBR: two channels at the core's rate) and mp4/sbr-crossover-rises.m4a (a start frequency that rises and falls every second block: FFmpeg's output equals the analyzer's to 0.0 with the clearing of the low band columns where the crossover rises, to 0.7 % without) and, downloaded and pinned, the two MPEG-4 conformance streams al_sbr_ps_04_new.mp4 (parametric stereo that starts in the second half, with inter-channel phase differences in 53 of its 106 blocks) and al_sbr_ps_06_new.mp4 (parametric stereo in 34 bands, which no encoder's file uses; it agrees with FFmpeg to under 5e-5) whose first decoded stream the analyzer reports as HE-AAC (version 1 or 2, SBR or parametric stereo, signaled or implicit: PcmDump's "streamCodec"). A stream it reports as AAC LC, SBR data in some blocks included, is
crosscheck_aac_pcm.py's, which compares its core and lists what FFmpeg decodes otherwise. FFmpeg (a black box, as in the other cross-checks; its source is not read) decodes to 32-bit floats with the edit list ignored.

The two decoders cut their output differently (priming, and parametric stereo's delay of 6 QMF slots), so the script finds the shift between them by the cross-correlation of the
first channel over the whole file (the five highest peaks, the one with the smallest difference wins: a tonal file has many), and compares each channel from there. The bound is the
RMS of the difference relative to FFmpeg's RMS (MAX_RATIO, 6 %): both decoders reconstruct the high band from envelope data in single precision and differ by about 1 % for SBR and
up to 4 % where parametric stereo's decorrelators differ in the last details.

A mono core with SBR and no parametric stereo is compared with the first of FFmpeg's two (equal) channels, and a stream of more than two channels in FFmpeg's WAV order, mapped from the analyzer's layout as crosscheck_aac_pcm.py maps it. LAYOUTS names the layout of the one file whose PCM format carries none. Exit status 0 where every bound holds, 1 where one fails, 2 for a usage
error. Needs numpy.
"""

import argparse
import json
import os
import pathlib
import shlex
import subprocess
import sys
import tempfile

import numpy as np

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import check_sbr_samples  # noqa: E402
import downloads  # noqa: E402

HERE = pathlib.Path(__file__).resolve().parent
ROOT = HERE.parents[1]
FIXTURES = ROOT / "tests" / "fixtures"
DEFAULT_PCMDUMP = "dotnet " + str(ROOT / "tests" / "Encspect.PcmDump" / "bin" / "Release" / "net11.0" / "Encspect.PcmDump.dll")
EXTENSIONS = {".aac", ".m4a", ".mp4"}
MAX_RATIO = 0.06
# Samples left out at each end of the overlap (the two decoders' starts and ends differ), fewer in a file too short for that to leave an eighth of it.
TRIM = 4096

# The MPEG-4 audio parametric stereo conformance streams of FFmpeg's FATE suite (pinned by tests/conformance/sbr-samples.json, downloaded into .cache/sbr): a mono core with SBR whose PS data starts
# in the second half of the stream, so that the channels are equal until it does (ISO/IEC 14496-3 1.6.6.3). The signal repeats, so the correlation's peaks do not tell the alignment: both start at 0.
CONFORMANCE = ["al_sbr_ps_04_new.mp4", "al_sbr_ps_06_new.mp4"]
FIXED_SHIFT = {name: 0 for name in CONFORMANCE}


def conformance_files():
    manifest = json.loads(check_sbr_samples.MANIFEST.read_text())
    cache = ROOT / ".cache" / "sbr"
    cache.mkdir(parents=True, exist_ok=True)
    out = []
    for sample in manifest["samples"]:
        if sample["file"] in CONFORMANCE:
            downloads.fetch(check_sbr_samples.addresses(sample), sample["sha256"], cache / sample["file"])
            out.append(cache / sample["file"])
    return out


# Files that FFmpeg reads otherwise than the analyzer, each with the reason: the comparison runs and must fail (an entry that no longer differs fails the run, the stale-entry rule of
# docs/development.md).
DIFFERENCES = {
    "sbr-in-first-block-only.aac": "the analyzer decides the stream HE-AAC from the first block and loses the nine blocks with no SBR payload, so it writes the first block alone, too short to compare (FFmpeg upsamples the other nine from the core)",
    "ps-phase-then-none.aac": "six blocks with phase differences, then six whose ps_data has enable_ext 0: 8.4.2 sets enable_ipdopd to 0 without the extension, so the analyzer's phases stop with block 6, where FFmpeg 6.1.1 keeps "
                              "them (from block 6 the difference is 6 to 18 %, 76 % in the right channel of block 6; docs/formats/aac.md, Decoding)",
    "sbr-after-first-frame-failing-crc.aac": "the first frame fails its CRC and holds no SBR data: the analyzer takes no evidence from it and decodes the stream as HE-AAC at twice the core rate, "
                                              "where FFmpeg checks no CRC, finds no SBR data in its first block and decodes the core alone, at 22,050 Hz (docs/formats/aac.md, Reference for sample counts)",
    "ezcd-iis-hev2-m4a-cbr32-st44.m4a": "the core codes noise substitution in 10 of its 219 blocks, and each decoder draws its own noise: the difference passes the bound only around two of them (output "
                                        "blocks 126 to 128 and 178 to 180 of 2,048 samples). libxaac, which draws its noise as the analyzer does, equals the analyzer in blocks 178 to 180",
}

# Samples of a file that are left out of the comparison, with the reason: all the others are held to the bound, and these must differ (an entry that no longer differs fails the run). ADTS, so the shift is 0.
# For a file of LOSSY the window lies in its first run.
PS_START = ("the analyzer applies no parametric stereo data until the first that is coded across frequency and has a PS header, in the fifth access unit (ISO/IEC 14496-3 8.6.6.2): until then its two channels are equal, "
            "and from there its matrices start at the mono output, where FFmpeg applies what it reads at once and starts them at 0")
LEFT_OUT = {
    "ps-late-start.aac": (0, 10240, PS_START),
    "ps-headerless.aac": (8192, 12288, "the first frame with a PS header and the one after it, where parametric stereo starts: FFmpeg starts the mixing matrices from 0 there, the analyzer from the mono output before it (the first 2,048 samples are the start of SBR, where FFmpeg differs too)"),
    "sbr-ps-cut-before-header.aac": (8192, 12288, "the first frame with parametric stereo data and the one after it: FFmpeg starts the mixing matrices from 0 there, the analyzer from the mono output before it (docs/formats/aac.md, Decoding)"),
}

# The short hand-built parametric stereo files (24,576 samples), whose first 6,144 samples (the first three output blocks) are left out: FFmpeg differs there from the standard in the start of the matrices (8.6.5.6.4 a: they
# start at 0) and of the SBR, and a start-up this large is most of a file this short; from block 3 the phase-free files and ps-phase-high-core.m4a agree to 0.003 to 0.02 %.
START_UP = ["ps-34-bands.m4a", "ps-mixed-bands.m4a", "ps-phase-10-bands.m4a", "ps-phase-20-bands.m4a", "ps-phase-34-bands.m4a", "ps-phase-high-core.m4a", "ps-phase-then-none.aac", "ps-phase.aac", "ps-downsampled.m4a"]
START_UP_SAMPLES = 6144
# The files of DIFFERENCES that agree with FFmpeg up to this many output samples (block 6 of 2,048 is where the entry's difference starts): the comparison of the samples before it must
# hold the bound, so a difference there fails; the file as a whole must still differ.
AGREES_UNTIL = {"ps-phase-then-none.aac": 12288}

# Files whose phase differences FFmpeg's decoder applies otherwise below 344 Hz, the sub subbands of the lowest QMF channel (the 8-band split of Figure 8.20, Table 8.48): the cores of these
# fixtures lie in the first sixteen lines (5 to 170 Hz). In `flat_const`-style variants 99 % of the difference energy lies below 344 Hz, 85 % below 86 Hz, and above 344 Hz the two agree to -77 dB;
# at 16, 38, 59 and 81 Hz the right channel's phase against the left is -43, -70, -80 and -82 degrees in the analyzer and -31, -60, -75 and -77 in FFmpeg, where the standard's 90 degrees is
# approached by both from above 130 Hz (docs/formats/aac.md, Decoding). Removing the conjugate of Table 8.48 does not make the two agree, so the cause is not identified. The bound is raised to
# LOW_BAND_RATIO (steady state, from block 3: 1.3 % at most) and a file that agrees better than LOW_BAND_STALE fails (the stale-entry rule); ps-phase-high-core.m4a, whose core lies above 690 Hz,
# is held to HIGH_CORE_RATIO. Both are far under the 4 to 12 % that the same files give where the phases are left out.
LOW_BAND = ["ps-phase-10-bands.m4a", "ps-phase-20-bands.m4a", "ps-phase-34-bands.m4a", "ps-downsampled.m4a"]
LOW_BAND_RATIO = 0.02
LOW_BAND_STALE = 0.003
HIGH_CORE = ["ps-phase-high-core.m4a"]
HIGH_CORE_RATIO = 0.001

# Files whose PCM format names no channel layout although the report does (a stream configured by a program config element in its blocks, not by an audio specific config or a
# channel configuration): the layout the report states, so that the channels are mapped to FFmpeg's order like any other.
LAYOUTS = {
    "ps-in-pce-multichannel.aac": ["front center", "front left", "front right"],
}


# FFmpeg's channel order for more than two channels is the WAV one.
WAV_ORDER = ["front left", "front right", "front center", "LFE", "back left", "back right", "front left of center", "front right of center", "back center", "side left", "side right"]


def to_ffmpeg_order(samples, layout):
    """The analyzer's channels in the order FFmpeg writes them, where the layout names every channel with a WAV position."""
    if samples.shape[1] <= 2 or not layout or any(name not in WAV_ORDER for name in layout):
        return samples
    order = sorted(range(samples.shape[1]), key=lambda c: WAV_ORDER.index(layout[c]))
    return samples[:, order]


# Files that use noise substitution (most channel streams of FAAC's two, 6 to 22 % of those of the Windows files): each decoder fills the substituted bands with its own noise, so they are compared by the energy of each channel in
# bands of the spectrum (a Hann-windowed average over frames of 2,048 samples with half overlap, which keeps the strong band's leakage out of the weak ones), at most BAND_DB apart; a band
# more than QUIET_DB below the channel's total is left out. Measured with FFmpeg 6.1.1: 1.24 dB for FAAC 2.2's file and 0.41 dB for 2.1's (libxaac's test decoder, the outlier, differs from both FFmpeg and
# the analyzer by about 8.5 dB on the 2.2 file). The Windows files' bands differ by 0.02 to 0.06 dB.
NOISE_BANDS = ["faac-2.1-he-51-adts.aac", "faac-2.2-he-51-adts.aac", "windows-he-m4a-cbr-st44.m4a", "windows-he-m4a-vbr-st44.m4a", "windows-he-m4a-cbr-six44.m4a",
               "windows-hev2-m4a-vbr-st44.m4a"]
# Files FFmpeg reads with -strict 1: without it FFmpeg takes channel configuration 7 for another layout than the front pairs of ISO/IEC 14496-3 Table 1.23.
FFMPEG_STRICT = {"windows-he-m4a-cbr-eight44.m4a"}
BAND_EDGES = [0, 500, 1000, 2000, 4000, 8000, 16000]
BAND_DB = 3.0
QUIET_DB = 50.0
FRAME = 2048


def band_energies(x, rate):
    window = np.hanning(FRAME)
    total = np.zeros(FRAME // 2 + 1)
    for at in range(0, len(x) - FRAME + 1, FRAME // 2):
        total += np.abs(np.fft.rfft(x[at:at + FRAME] * window)) ** 2
    freqs = np.fft.rfftfreq(FRAME, 1.0 / rate)
    return [float(total[(freqs >= low) & (freqs < high)].sum()) for low, high in zip(BAND_EDGES, BAND_EDGES[1:])]


def band_differences(a, b, shift, rate):
    """The largest difference in dB between the energies of a and b in the bands of BAND_EDGES, over the channels, from the samples both have."""
    start = max(0, -shift) + 4096
    stop = min(len(a), len(b) - shift) - 4096
    worst = 0.0
    for ch in range(a.shape[1]):
        x = band_energies(a[start:stop, ch], rate)
        y = band_energies(b[start + shift:stop + shift, ch], rate)
        loudest = max(max(x), max(y))
        for ex, ey in zip(x, y):
            if min(ex, ey) > 0 and max(ex, ey) > loudest * 10 ** (-QUIET_DB / 10):
                worst = max(worst, abs(10 * np.log10(ex / ey)))
    return worst


def ffmpeg_channels(path, channels):
    """The channels FFmpeg writes: those of the analyzer, but two for a mono core in ADTS (without an explicit configuration FFmpeg takes SBR on a single channel for HE-AAC v2)."""
    result = subprocess.run(["ffprobe", "-v", "error", "-select_streams", "a:0", "-show_entries", "stream=channels", "-of", "csv=p=0", str(path)], capture_output=True, text=True)
    return int(result.stdout.strip()) if result.returncode == 0 and result.stdout.strip().isdigit() else channels


def decode_ffmpeg(ffmpeg, path, channels):
    strict = ["-strict", "1"] if path.name in FFMPEG_STRICT else []
    result = subprocess.run([ffmpeg, "-v", "error", *strict, "-i", str(path), "-ignore_editlist", "1", "-f", "f32le", "-acodec", "pcm_f32le", "-"], capture_output=True)
    if result.returncode != 0 or not result.stdout:
        return None
    return np.frombuffer(result.stdout, dtype="<f4").reshape(-1, channels)


def analyzer_pcm(pcmdump, path, folder):
    subprocess.run(shlex.split(pcmdump) + [str(folder), str(path)], capture_output=True)
    descriptions = sorted(folder.glob("*.pcm.json"))
    if not descriptions:
        return None
    description = json.loads(descriptions[0].read_text())
    if not description["streams"]:
        return None
    fmt = description["streams"][0]
    channels = fmt["channels"]
    samples = np.fromfile(sorted(folder.glob("*.s0.pcm"))[0], dtype="<f4").reshape(-1, channels)
    return samples, fmt


def best_shift(a, b, skip=0):
    """The shift s with b[t + s] ~ a[t], from the five highest peaks of the cross-correlation of the first channels."""
    n = 1 << int(np.ceil(np.log2(len(a) + len(b))))
    x = np.fft.rfft(a[:, 0], n)
    y = np.fft.rfft(b[:, 0], n)
    c = np.fft.irfft(y * np.conj(x), n)
    candidates = np.argsort(-np.abs(np.concatenate([c[:len(b)], c[-len(a):]])))[:5]
    shifts = [int(i) if i < len(b) else int(i - len(b) - len(a)) for i in candidates]
    best = None
    for s in shifts:
        ratio = ratios(a, b, s, skip)
        if ratio is not None and (best is None or max(ratio) < max(best[1])):
            best = (s, ratio)
    return best


AGREES_AFTER = 2048


def window_ratio(a, b, shift, start, stop):
    stop = min(stop, len(a), len(b) - shift)
    return [float(np.sqrt(np.mean((a[start:stop, ch] - b[start + shift:stop + shift, ch]) ** 2) / max(np.mean(b[start + shift:stop + shift, ch] ** 2), 1e-30))) for ch in range(a.shape[1])]


def ratios(a, b, shift, skip=0):
    start = max(0, -shift, skip)
    stop = min(len(a), len(b) - shift)
    trim = min(TRIM, (stop - start) // 8)
    start += trim
    stop -= trim
    if stop - start < 2048:
        return None
    out = []
    for ch in range(a.shape[1]):
        reference = b[start + shift:stop + shift, ch]
        out.append(float(np.sqrt(np.mean((a[start:stop, ch] - reference) ** 2) / max(np.mean(reference ** 2), 1e-30))))
    return out


# Files with frames the analyzer loses or withholds (SBR data that cannot be used), whose written samples fall in runs apart. Each run is compared at the stream's own shift (the analyzer's position against
# FFmpeg's, 0 for ADTS), never at a searched one: the first AGREE runs are held to the bound, and the runs after them, which lie after a lost frame, must differ, with the reason. A run too short to compare fails.
# Observed on `sbr-data-invalid.aac` against FFmpeg 6.1.1: FFmpeg writes all 16 frames and conceals the frames from the lost one to its next SBR header; it restarts its SBR state there (the noise index and the
# smoothing), where the analyzer restarts at the gap, so the two states never line up again (the analyzer's frame 9 equals its own decode of the undamaged stream 6 frames earlier, FFmpeg's equals its own 8 frames
# earlier) and the output differs by the noise's phase after the loss, at every position.
RESTART = ("FFmpeg conceals the lost frame and the frames to its next SBR header and restarts its SBR state (noise index and smoothing) there, where the analyzer restarts it at the gap, so the noise's phase differs "
           "at every position after the loss")
START_UP_RUN = 2048
LOSSY = {
    "sbr-data-invalid.aac": (1, RESTART),
    "sbr-past-fill.aac": (1, "the same ratios as `sbr-data-invalid.aac`, so the same difference: " + RESTART),
    # The good header after the lost frame restarts both decoders at the same frame: the runs on both sides of the loss agree (the first run's first 2,048 samples are FFmpeg's start-up, as START_UP says for the short
    # parametric stereo files).
    "sbr-header-recovered.aac": (2, ""),
    "sbr-lost-then-broken-element.aac": (1, "the same difference as `sbr-data-invalid.aac` (ratios 1.41 against 1.45): " + RESTART),
    "sbr-payload-missing.aac": (1, "FFmpeg upsamples the block with no payload from the core (its RMS 0.0024 against 0.0062 around it), writes silence for the next frame, and restarts its SBR state at the header in the ninth block, where the analyzer loses the block and restarts at the gap, so the noise's phase differs at every position after it (ratios 1.41)"),
    "sbr-header-repeated-unbuildable.aac": (2, ""),
    # Both causes confirmed with undamaged twins (the same blocks with the broken grid replaced by a usable one, decoded by the analyzer and FFmpeg 6.1.1): the twins agree with each other (relative RMS of the
    # difference 1e-4 for the first, 2e-4 to 4e-4 for the second), so the difference below comes from the loss, not from the stream.
    "sbr-ps-cut-before-header.aac": (1, "FFmpeg conceals from the lost frame to its next SBR header and the stream has none after it (the headers are in the fifth and thirteenth blocks), so its output after the loss is about 13 times "
                                        "quieter (RMS 0.0012 against 0.0154); the analyzer's frames after the loss keep the undamaged twin's level and differ from it by the noise's phase (0.59 of the twin's RMS)"),
    "sbr-two-elements.aac": (1, "FFmpeg loses only the payload of the channel pair element and restarts the pair at its next header (the thirteenth block), keeping the single channel element's state, where the analyzer loses "
                                "the whole block and restarts both elements at the gap; the frame after the loss differs from FFmpeg's in every sample (0.8 to 0.9 of its RMS) though the undamaged twin agrees with it to 4e-4"),
}


def left_out_problems(a, b, low, high, bound):
    ratio = window_ratio(a, b, 0, low, high)
    return [] if max(ratio) > bound else [f"the samples LEFT_OUT names agree with FFmpeg's (ratios {[round(r, 4) for r in ratio]}): remove the entry"]


def run_ratios(a, b, runs, shift):
    """The ratios of each of the analyzer's runs of written samples (`runs` of the PCM description: where a run starts and how long it is) against FFmpeg's, at the stream's own shift, per run and channel; the edges of
    a run (a part of it) are left out as ratios() does. A run that cannot be compared is None."""
    out = []
    offset = 0
    for position, length in runs:
        stream_shift = shift + position - offset
        start = offset
        stop = min(offset + length, len(b) - stream_shift)
        # Tested before the trim: a run after a loss can be a frame less SBR's delayed output (1,086 samples), and less the trim under 1,024.
        is_short = stop - start < 1024
        trim = min(TRIM, (stop - start) // 8)
        start += max(trim, START_UP_RUN if offset == 0 else 0)
        start = max(start, -stream_shift)
        stop -= trim
        out.append(None if is_short or stop <= start else window_ratio(a, b, stream_shift, start, stop))
        offset += length
    return out


# Fraunhofer's FDK AAC 2.0.2 (commit 801f67f, built by hand: the cross-check's third opinion on the hand-built parametric stereo files, never part of a CI gate, since its build is not in the job): fdk_pcm.c
# feeds the access units of unit_list.py to its decoder and writes the 16-bit PCM it returns. FDK is a black box here (its headers and its output only). It is compared where --fdk-pcm is given, for the files of
# FDK_FILES (MP4 only), and its figures are printed beside the other two, never counted as failures.
FDK_FILES = ["ps-phase-10-bands.m4a", "ps-phase-20-bands.m4a", "ps-phase-34-bands.m4a", "ps-phase-high-core.m4a", "ps-phase-tones.m4a", "ps-34-bands.m4a", "ps-mixed-bands.m4a"]

# The tones of ps-phase-tones.m4a: the MDCT line of each segment of 16 blocks (aac_block_fixtures.py), the core rate 22,050 Hz and 2,048 output samples to a block. The phases of its extension are 2 (inter-channel) and 1
# (overall) in every band: 8.6.5.6.3.2 puts the left channel at +45 degrees and the right at -45 degrees, so the right channel's phase against the left is -90 degrees for a tone in a sub subband that is not conjugated.
TONE_LINES = [1, 3, 5, 7, 12, 30]
TONE_BLOCKS = 16
TONE_BLOCK_SAMPLES = 2048
TONE_WINDOW = (10, 14)


def explicit_config(hex_config):
    """The AudioSpecificConfig of a mono AAC LC stream at 22,050 Hz with the backward compatible explicit signaling of SBR (44,100 Hz) and parametric stereo appended (ISO/IEC 14496-3 1.6.6: sync extension 0x2B7,
    extension object type 5, sbrPresentFlag, extensionSamplingFrequencyIndex, sync extension 0x548, psPresentFlag): so that FDK AAC is also run with parametric stereo signaled."""
    bits = format(int(hex_config, 16), f"0{len(hex_config) * 4}b")
    bits += format(0x2B7, "011b") + format(5, "05b") + "1" + format(4, "04b") + format(0x548, "011b") + "1"
    bits += "0" * (-len(bits) % 8)
    return f"{int(bits, 2):0{len(bits) // 4}x}"


def decode_fdk(fdk_pcm, fdk_lib, path, explicit=False):
    """FDK AAC's PCM as floats, shape (samples, channels), or None; explicit replaces the configuration by explicit_config's."""
    listing = subprocess.run([sys.executable, str(HERE / "unit_list.py"), "--tsv", str(path)], capture_output=True, text=True)
    if explicit:
        listing.stdout = "".join(f"C {explicit_config(line[2:].strip())}\n" if line.startswith("C ") else line for line in listing.stdout.splitlines(True))
    with tempfile.TemporaryDirectory() as folder:
        tsv = pathlib.Path(folder) / "units.tsv"
        out = pathlib.Path(folder) / "out.pcm"
        tsv.write_text(listing.stdout)
        env = dict(os.environ, LD_LIBRARY_PATH=fdk_lib)
        result = subprocess.run([fdk_pcm, str(path), str(tsv), str(out)], capture_output=True, text=True, env=env)
        if result.returncode != 0 or not out.exists():
            return None
        info = json.loads(result.stdout.strip().splitlines()[-1])
        if info["failedUnits"] or info["frames"] != info["units"]:
            print(f"{path.name}: FDK AAC gave no PCM for {info['units'] - info['frames']} of {info['units']} units (first error {info['firstError']}), so its PCM is shorter or shifted")
        return np.fromfile(out, dtype="<i2").astype(np.float32).reshape(-1, info["channels"]) / 32768.0


def tone_phases(samples, rate=44100):
    """For each tone of ps-phase-tones.m4a: the right channel's phase against the left in degrees and its level against the left in dB, over blocks TONE_WINDOW of its segment (a Hann window, the correlation at the tone's frequency)."""
    out = []
    for index, line in enumerate(TONE_LINES):
        start = (index * TONE_BLOCKS + TONE_WINDOW[0]) * TONE_BLOCK_SAMPLES
        stop = (index * TONE_BLOCKS + TONE_WINDOW[1]) * TONE_BLOCK_SAMPLES
        if stop > len(samples) or samples.shape[1] < 2:
            out.append(None)
            continue
        n = np.arange(stop - start)
        window = np.hanning(len(n))
        phasor = np.exp(-2j * np.pi * (line + 0.5) * 22050 / 2048 / rate * n)
        left = np.sum(samples[start:stop, 0] * window * phasor)
        right = np.sum(samples[start:stop, 1] * window * phasor)
        out.append((float(np.degrees(np.angle(right * np.conj(left)))), float(20 * np.log10(abs(right) / max(abs(left), 1e-30)))))
    return out


# The tones of ps-phase-tones.m4a above this line (135 and 328 Hz) are rotated alike by the analyzer and FFmpeg (to 1 degree) and by the inter-channel phase the standard gives (-90 degrees, to 1.5); the four below it
# (16 to 81 Hz, the sub subbands of the lowest QMF channel) differ between the two by 4.5 to 14 degrees (FFmpeg 6.1.1 and 8.0.1 give the same figures), and a file that no longer differs by at least 3 degrees fails (the stale-entry rule).
TONE_AGREE = 3
TONE_AGREE_DEGREES = 1.0
TONE_STANDARD_DEGREES = 1.5
TONE_DIFFER_DEGREES = 3.0


def check_tones(samples, reference):
    """The failures of the tone check on ps-phase-tones.m4a: the high tones agree and follow the standard, the low ones differ."""
    failures = 0
    for line, ours, theirs in zip(TONE_LINES, tone_phases(samples), tone_phases(reference)):
        if ours is None or theirs is None:
            print(f"ps-phase-tones.m4a: line {line} not measured  FAILS")
            failures += 1
            continue
        difference = abs((ours[0] - theirs[0] + 180) % 360 - 180)
        if line > TONE_LINES[TONE_AGREE]:
            passes = difference <= TONE_AGREE_DEGREES and abs(ours[0] + 90) <= TONE_STANDARD_DEGREES
            print(f"ps-phase-tones.m4a: line {line}: analyzer {ours[0]:.1f}, FFmpeg {theirs[0]:.1f} degrees{'' if passes else '  FAILS'}")
        else:
            passes = difference >= TONE_DIFFER_DEGREES
            print(f"ps-phase-tones.m4a: line {line}: analyzer {ours[0]:.1f}, FFmpeg {theirs[0]:.1f} degrees, differ as listed{'' if passes else ', but they no longer differ  FAILS'}")
        failures += 0 if passes else 1
    return failures


def report_third_opinion(args, path, samples, reference):
    """The decoders' figures on one hand-built file, printed: the RMS of the differences between the three PCMs and, for the tones, the phases of each."""
    fdk = decode_fdk(args.fdk_pcm, args.fdk_lib, path, explicit=True)
    plain = decode_fdk(args.fdk_pcm, args.fdk_lib, path)
    if fdk is None or plain is None:
        print(f"{path.name}: FDK AAC gave no output")
        return
    print(f"{path.name}: FDK AAC {args.fdk_version} with the configuration as the file has it (no signaling of parametric stereo): "
          f"{'both channels equal' if np.array_equal(plain[:, 0], plain[:, 1]) else 'two different channels'}")
    skip = START_UP_SAMPLES if path.name in START_UP else 0
    parts = []
    for label, a, b in () if path.name == "ps-phase-tones.m4a" else (("analyzer to FDK", samples, fdk), ("FFmpeg to FDK", reference, fdk), ("analyzer to FFmpeg", samples, reference)):
        found = best_shift(a, b, skip) if a.shape[1] == b.shape[1] else None
        parts.append(f"{label} {[round(r, 4) for r in found[1]]} at shift {found[0]}" if found else f"{label} not compared")
    if parts:
        print(f"{path.name}: FDK AAC {args.fdk_version}, parametric stereo signaled explicitly: " + "; ".join(parts))
    if path.name == "ps-phase-tones.m4a":
        for name, pcm in (("analyzer", samples), ("FFmpeg", reference), ("FDK AAC", fdk), ("FDK AAC, no signaling", plain)):
            figures = tone_phases(pcm)
            print(f"  {name}: " + ", ".join(f"line {line} ({(line + 0.5) * 22050 / 2048:.0f} Hz) {f[0]:.1f} deg {f[1]:+.2f} dB" if f else f"line {line} none" for line, f in zip(TONE_LINES, figures)))


# The files the comparison with FFmpeg leaves out because one side gives no usable PCM, each with the reason. A listed file that is compared, and an unlisted file that is left out for this
# reason, fails the run. (A file whose stream the analyzer does not read as HE-AAC is no HE-AAC fixture: it is counted at the end, not listed.)
NOT_COMPARED = {
    "windows-he-adts-sinkwriter-st44.aac": "the analyzer decodes no stream of it: the headers state the output rate, so the blocks are read with the wrong tables (aac.header-rate-not-core)",
    "adif-header-truncated.aac": "the analyzer decodes no stream of it: the ADIF header ends inside a field",
    "adif-header-no-channels.aac": "the analyzer decodes no stream of it: the ADIF header names no channels",
    "adif-header-reserved-rate.aac": "the analyzer decodes no stream of it: the ADIF header has a reserved sampling frequency index",
    "sbr-after-coupling-channel.aac": "observed: FFmpeg decodes nothing of it (the SBR data follows a coupling channel element)",
    "sbr-after-coupling-element.aac": "observed: FFmpeg decodes nothing of it (the SBR data follows a coupling channel element)",
    "sbr-before-channel-element.aac": "observed: FFmpeg decodes nothing of it (its SBR payloads follow no channel element)",
    "sbr-header-unbuildable.aac": "observed: FFmpeg's output is silent (RMS under 1e-4); the SBR tables of the stream cannot be built, so the analyzer loses the header's frame, withholds the rest and writes no samples",
    "ssr-gain-control.aac": "the analyzer decodes no stream of it: SSR gain control is not decoded",
    "sbr-first-and-last-invalid.aac": "observed with FFmpeg 6.1.1: its output is silent (RMS 1.7e-6) for the whole stream after the first frame, whose SBR header comes with data it cannot read (\"too many SBR envelopes in FIXFIX type SBR frame: 8\"), "
                                      "while the analyzer decodes the frames between the lost first and last under the header the first carries; there is nothing to compare",
}


# The number of files of the default set whose stream the analyzer does not read as HE-AAC (AAC LC, Main, LTP, ER AAC, Extended HE-AAC and others), which are counted and left out. Pinned: a change fails
# the run until the number is checked and changed here.
FILES_NOT_HE_AAC = 260


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--pcmdump", default=DEFAULT_PCMDUMP)
    parser.add_argument("--ffmpeg", default="ffmpeg")
    parser.add_argument("--max-ratio", type=float, default=MAX_RATIO)
    parser.add_argument("--fdk-pcm", help="fdk_pcm built against FDK AAC (fdk_pcm.c): prints its figures for the hand-built parametric stereo files and their tones, as a third opinion that gates nothing")
    parser.add_argument("--fdk-lib", default="", help="the directory of libfdk-aac.so")
    parser.add_argument("--fdk-version", default="2.0.2 (801f67f)")
    parser.add_argument("files", nargs="*")
    args = parser.parse_args()
    files = [pathlib.Path(f) for f in args.files] or sorted(p for p in (FIXTURES / "aac").rglob("*") if p.suffix in EXTENSIONS) + [FIXTURES / "mp4" / "ps-34-bands.m4a", FIXTURES / "mp4" / "ps-mixed-bands.m4a"] + [FIXTURES / "mp4" / f"ps-phase-{n}-bands.m4a" for n in (10, 20, 34)] + [FIXTURES / "mp4" / "ps-phase-high-core.m4a", FIXTURES / "mp4" / "ps-phase-tones.m4a", FIXTURES / "mp4" / "sbr-crossover-rises.m4a", FIXTURES / "mp4" / "sbr-downsampled.m4a", FIXTURES / "mp4" / "ps-downsampled.m4a", FIXTURES / "matroska" / "aac-legacy-sbr-core-rate.mka"] + conformance_files()
    failures = 0
    compared = 0
    listed = set()
    left_out, not_hlc = set(), 0
    for path in files:
        with tempfile.TemporaryDirectory() as folder:
            dumped = analyzer_pcm(args.pcmdump, path, pathlib.Path(folder))
        if dumped is None:
            left_out.add(path.name)
            if path.name not in NOT_COMPARED:
                print(f"{path.name}: the analyzer decodes no stream of it, and the file is not in NOT_COMPARED  FAILS")
                failures += 1
            continue
        samples, fmt = dumped
        if not fmt.get("streamCodec", "").startswith("HE-AAC"):
            not_hlc += 1
            continue
        samples = to_ffmpeg_order(samples, fmt.get("channelLayout") or LAYOUTS.get(path.name))
        # A mono core with SBR is output on two channels by both decoders (equal where no parametric stereo data comes, ISO/IEC 14496-3 1.6.6.3); where the analyzer keeps one (PS signaled absent), it is compared with FFmpeg's first.
        reference = decode_ffmpeg(args.ffmpeg, path, ffmpeg_channels(path, samples.shape[1]))
        if reference is not None and samples.shape[1] == 1:
            reference = reference[:, :1]
        if reference is None or float(np.sqrt(np.mean(reference ** 2))) < 1e-4:
            left_out.add(path.name)
            if path.name not in NOT_COMPARED:
                print(f"{path.name}: FFmpeg gives no output or a silent one, and the file is not in NOT_COMPARED  FAILS")
                failures += 1
            continue
        if path.name in NOT_COMPARED:
            print(f"{path.name}: compared, so its NOT_COMPARED entry is not needed: remove it  FAILS")
            failures += 1
        if path.name in NOISE_BANDS:
            shift = best_shift(samples[:, :1], reference[:, :1])
            difference = band_differences(samples, reference, shift[0] if shift else 0, fmt["sampleRate"])
            passes = difference <= BAND_DB
            compared += 1
            print(f"{path.name}: noise substitution, band energies differ by at most {difference:.2f} dB{'' if passes else '  FAILS'}")
            failures += 0 if passes else 1
            continue
        if path.name == "ps-phase-tones.m4a":
            failures += check_tones(samples, reference)
        if args.fdk_pcm and path.name in FDK_FILES:
            report_third_opinion(args, path, samples, reference)
        skip = START_UP_SAMPLES if path.name in START_UP else 0
        runs = fmt.get("runs") or []
        if path.name in FIXED_SHIFT:
            # The first run starts where the decoder first writes: the frames before it are withheld.
            shift = FIXED_SHIFT[path.name] + (runs[0][0] if runs else 0)
            found = (shift, ratios(samples, reference, shift))
            if len(runs) > 1:
                # The frames before the first header are written (the core upsampled) and the frames after it that wait on it are not: each run is compared at its own position.
                per_run = run_ratios(samples, reference, runs, FIXED_SHIFT[path.name])
                if any(r is None for r in per_run):
                    print(f"{path.name}: a run of the analyzer's output is too short to compare  FAILS")
                    failures += 1
                    continue
                found = (FIXED_SHIFT[path.name], [max(r[ch] for r in per_run) for ch in range(samples.shape[1])])
        elif path.name in LOSSY:
            agree, reason = LOSSY[path.name]
            per_run = run_ratios(samples, reference, runs, 0)
            compared += 1
            problems = []
            if path.name in LEFT_OUT:
                # The first run again, as the two windows around the one that is left out.
                low, high, why = LEFT_OUT[path.name]
                length = runs[0][1]
                parts = [window_ratio(samples, reference, 0, START_UP_RUN, low), window_ratio(samples, reference, 0, high, length - min(TRIM, length // 8))]
                per_run[0] = [max(part[ch] for part in parts) for ch in range(samples.shape[1])]
                problems += left_out_problems(samples, reference, low, high, args.max_ratio)
                print(f"{path.name}: samples {low} to {high} left out: {why}")
            for index, ratio in enumerate(per_run):
                if ratio is None:
                    problems.append(f"run {index} is too short to compare")
                elif index < agree and max(ratio) > args.max_ratio:
                    problems.append(f"run {index} differs from FFmpeg's (ratios {[round(r, 4) for r in ratio]})")
                elif index >= agree and max(ratio) <= args.max_ratio:
                    problems.append(f"run {index} agrees with FFmpeg's (ratios {[round(r, 4) for r in ratio]}), but LOSSY says it differs: remove the entry")
            offsets = np.cumsum([0] + [length for _, length in runs])
            level = ", ".join(f"{float(np.sqrt(np.mean(samples[o:o + n, 0] ** 2))):.4f}/{float(np.sqrt(np.mean(reference[p:p + n, 0] ** 2))):.4f}" for o, (p, n) in zip(offsets, runs))
            shown = ", ".join("short" if r is None else str([round(x, 4) for x in r]) for r in per_run) + f" (RMS of the first channel, analyzer/FFmpeg: {level})"
            print(f"{path.name}: runs at the stream's own shift, ratios {shown}{'; the runs after the first ' + str(agree) + ' differ as listed: ' + reason if reason else ''}{'' if not problems else '  FAILS: ' + '; '.join(problems)}")
            failures += 1 if problems else 0
            continue
        elif path.name in LEFT_OUT:
            low, high, why = LEFT_OUT[path.name]
            ratio = window_ratio(samples, reference, 0, high, len(samples))
            problems = left_out_problems(samples, reference, low, high, args.max_ratio)
            if low:
                ratio = [max(pair) for pair in zip(ratio, window_ratio(samples, reference, 0, START_UP_RUN, low))]
            if max(ratio) > args.max_ratio:
                problems.append("the rest differs from FFmpeg's")
            compared += 1
            print(f"{path.name}: samples {low} to {high} left out: {why}; the rest agrees to ratios {[round(r, 4) for r in ratio]}{'' if not problems else '  FAILS: ' + '; '.join(problems)}")
            failures += 1 if problems else 0
            continue
        elif len(runs) > 1:
            # The analyzer wrote the frames before the first SBR header (the core upsampled) and withholds the frames after it that wait on the header, so its samples fall in runs apart. The shift is
            # searched on the longest run and applied by position, so that each run is compared with FFmpeg's samples at its own place; the figures are the worst of the runs that are long enough.
            longest = max(range(len(runs)), key=lambda i: runs[i][1])
            first = sum(length for _, length in runs[:longest])
            head = best_shift(samples[first:first + runs[longest][1]], reference, skip)
            found = None
            if head is not None:
                stream_shift = head[0] - runs[longest][0]
                per_run = run_ratios(samples, reference, runs, stream_shift)
                if any(r is None for r in per_run):
                    print(f"{path.name}: a run of the analyzer's output is too short to compare  FAILS")
                    failures += 1
                    continue
                found = (stream_shift, [max(r[ch] for r in per_run) for ch in range(samples.shape[1])])
        else:
            found = best_shift(samples, reference, skip)
        if found is None and path.name in DIFFERENCES:
            listed.add(path.name)
            compared += 1
            print(f"{path.name}: differs as listed: {DIFFERENCES[path.name]}")
            continue
        if found is None:
            print(f"{path.name}: fewer than 2,048 samples remain after the ends are left out, and it is not in DIFFERENCES  FAILS")
            failures += 1
            continue
        bound = LOW_BAND_RATIO if path.name in LOW_BAND else HIGH_CORE_RATIO if path.name in HIGH_CORE else args.max_ratio
        passes = found is not None and max(found[1]) <= bound
        if path.name in LOW_BAND and passes and max(found[1]) < LOW_BAND_STALE:
            print(f"{path.name}: listed in LOW_BAND, but the decoders no longer differ below 344 Hz  FAILS")
            failures += 1
            compared += 1
            continue
        compared += 1
        if path.name in AGREES_UNTIL:
            point = AGREES_UNTIL[path.name]
            head = best_shift(samples[:point], reference, skip)
            problem = None
            if head is None:
                problem = "no shift fits the first part"
            else:
                # Both sides over their full length, without the trim of ratios(): the whole part before the point agrees, and the next block after it does not.
                before = window_ratio(samples, reference, head[0], max(skip, -head[0]), point)
                after = window_ratio(samples, reference, head[0], point, point + AGREES_AFTER)
                if max(before) > bound:
                    problem = f"differs before sample {point} (ratios {[round(r, 4) for r in before]})"
                elif max(after) <= bound:
                    problem = f"still agrees in the {AGREES_AFTER} samples after {point} (ratios {[round(r, 4) for r in after]}): the difference starts later"
            if problem:
                print(f"{path.name}: AGREES_UNTIL says it agrees up to sample {point}, but it {problem}  FAILS")
                failures += 1
                continue
        if path.name in DIFFERENCES:
            listed.add(path.name)
            print(f"{path.name}: {'listed in DIFFERENCES, but the decoders no longer differ on it  FAILS' if passes else 'differs as listed: ' + DIFFERENCES[path.name]}")
            failures += 1 if passes else 0
            continue
        print(f"{path.name}: shift {found[0] if found else None}, RMS of the difference to FFmpeg's {[round(r, 4) for r in found[1]] if found else None}{'' if passes else '  FAILS'}")
        failures += 0 if passes else 1
    if not args.files:
        if not_hlc != FILES_NOT_HE_AAC:
            print(f"{not_hlc} files are not HE-AAC, FILES_NOT_HE_AAC says {FILES_NOT_HE_AAC}  FAILS")
            failures += 1
        for name in sorted(set(NOT_COMPARED) - left_out):
            print(f"{name}: listed in NOT_COMPARED, but it is compared or no such file  FAILS")
            failures += 1
        for name in sorted(set(AGREES_UNTIL) - set(DIFFERENCES)):
            print(f"{name}: listed in AGREES_UNTIL, but not in DIFFERENCES  FAILS")
            failures += 1
        for name in sorted(set(DIFFERENCES) - listed):
            print(f"{name}: listed in DIFFERENCES, but the analyzer decodes no such file as HE-AAC  FAILS")
            failures += 1
    print(f"{compared} files compared, {len(left_out)} left out (NOT_COMPARED), {not_hlc} not HE-AAC, {failures} failures")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
