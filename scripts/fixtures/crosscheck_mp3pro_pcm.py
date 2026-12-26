#!/usr/bin/env python3
"""Compares the PCM of Encspect's mp3PRO decoder with that of mpg123 with dBpoweramp's mp3PRO patch (a black box, mp3pro_mpg123_tool.py), on every
committed mp3PRO fixture (docs/development.md, "mp3PRO decoding"; docs/plan.md, "A black-box cross-check of mp3PRO decoding").

    python3 scripts/fixtures/crosscheck_mp3pro_pcm.py [--pcmdump CMD] [--work DIR]

CMD runs a built tests/Encspect.PcmDump (the default is its Release build under tests/). Needs numpy.

Samples are compared at 16 bits (times 32,768, rounded to the nearest, halves up, saturated), by position. The alignment is the known one and is not
fitted per file: Encspect's positions are untrimmed, mpg123 (--no-gapless) writes one more frame (1,152 samples at the output rate, 576 at the core's)
for a VBR header frame, and both have the same delay otherwise. Where one of the two plays the core alone, the other's core is compared with it at the
core rate (PcmDump --core, mpg123 --no-mp3pro). Where one side has one channel and the other two, the one is compared with both. The two cores are compared
in every file as well. The difference's RMS is also given below and above the stream's start frequency of band replication (from the report golden).

The bounds: every sample agrees within 1 LSB and at least 99.3 % of them are equal, except in the frames EXPECTED names. A frame is the position
divided by 1,152, both counted from Encspect's start. In the frames of a range the largest difference and the largest RMS of one frame are bounded
just beyond the figures observed on 2026-12-26 (the difference plus 1 or 1 %, the RMS plus 5 % and 0.1 LSB); outside the ranges the bounds above
hold (OUTSIDE_EQUAL lowers the share for three files). A range of one frame holds both figures on both sides (the difference
within 1 LSB, the RMS within 0.2 % and 0.1 LSB), so that a change there is noticed although the difference is large. A file also fails where mpg123 has more samples that Encspect does not have than MISSING names (none by default), where one of Encspect's has
no counterpart, and where it changes between mp3PRO and the core alone.
Exit status: 0 where all hold.
"""

import argparse
import json
import pathlib
import re
import struct
import subprocess
import sys
import tempfile

import numpy as np

import mp3pro_mpg123_tool

ROOT = pathlib.Path(__file__).resolve().parents[2]
FIXTURES = ROOT / "tests" / "fixtures" / "mpeg-audio"
DEFAULT_PCMDUMP = "dotnet " + str(ROOT / "tests" / "Encspect.PcmDump" / "bin" / "Release" / "net10.0" / "Encspect.PcmDump.dll")
DEFAULT_MAX = 1
DEFAULT_EQUAL = 99.3
CORE_MAX = 1
# The files whose core differs between the decoders: crafted streams whose channel count changes (mpg123's raw output changes its interleaving
# there), and the dropped frame (18 LSB).
CORE_BOUNDS = {
    "derived-nero-rom-mp3pro-cbr64-channels-changed": None,
    "derived-nero-rom-mp3pro-cbr64-element-type-changed": None,
    "derived-nero-rom-mp3pro-cbr64-stereo-after-mono": None,
    "derived-nero-rom-mp3pro-cbr64-frame-dropped": 19,
}
# The files where one side plays the core alone; every other file is compared as mp3PRO.
MODES = {
    # Fewer frames than the evidence the decision to decode as mp3PRO asks for (docs/design/mp3pro.md); mpg123 has no such test.
    "external-lamex-mp3pro-cbr64-short": "our core",
    # A rejected header in the second frame gates in Encspect, as in Musicmatch 10.
    "derived-musicmatch10-mp3pro-44k-vbr-q25-first-header-rejected": "our core",
    # A stream cut mid-way, and a failed header CRC in the first frame: mpg123 plays the core for the whole file.
    "derived-nero-rom-mp3pro-cbr64-cut-mid-stream": "its core",
    "derived-nero-rom-mp3pro-cbr64-header-crc-fails": "its core",
}

# name: ranges of frames that differ by more than the default, as (first frame, last frame, largest difference in LSB, largest RMS of one frame in LSB)
EXPECTED = {
    # Above the start frequency.
    "external-impload-mp3pro-44kmono-cbr40": [
        (103, 103, 2, 0.5),
    ],
    # Frames 103 (at 6.1 kHz) and 156 (at 14 kHz) are those of two Musicmatch 10 residuals.
    "external-impload-mp3pro-48k-cbr40": [
        (101, 102, 2, 0.6), (103, 103, 5, 1.0), (156, 156, 9, 0.6),
    ],
    # Above the start frequency.
    "external-musicmatch10-mp3pro-44k-cbr40": [
        (101, 102, 2, 0.4),
    ],
    # Frame 126 (at 9.3 kHz) is that of a Musicmatch 10 residual.
    "external-musicmatch10-mp3pro-48k-cbr64": [
        (126, 126, 3, 0.7), (127, 127, 2, 0.3),
    ],
    # Above the start frequency.
    "external-musicmatch10-mp3pro-48k-vbr-q50": [
        (126, 127, 2, 0.5),
    ],
    # After the lost frame 3: 2 LSB from frame 40 on, more from 114 to 158 (most in 156 and 157), up to 13 LSB in 159 to 167.
    "derived-musicmatch10-mp3pro-44k-cbr64-border-mismatches": [
        (40, 113, 2, 0.7), (114, 124, 14, 5.1), (125, 127, 13, 4.3), (128, 128, 82, 20.7), (129, 130, 47, 9.2), (131, 131, 91, 22.8),
        (132, 132, 58, 13.2), (133, 133, 91, 20.8), (134, 140, 19, 4.6), (141, 154, 7, 2.0), (155, 155, 19, 3.6), (156, 156, 4269, 713.4),
        (157, 157, 5375, 586.2), (158, 158, 81, 12.0), (159, 163, 2, 0.6), (165, 167, 13, 2.4),
    ],
    # Encspect writes the slot-coded blocks above the top band (as Musicmatch 10 does after an unbuildable header), mpg123 does not.
    "derived-musicmatch10-mp3pro-44k-cbr64-crossover-above-band-32": [
        (147, 147, 1793, 309.9), (148, 148, 11694, 5247.0), (149, 154, 10791, 7076.8), (155, 155, 10807, 5634.6), (156, 156, 5192, 781.0),
    ],
    # Where the stereo frames come back after mono ones, and frames 101 to 103.
    "derived-nero-rom-mp3pro-cbr64-channels-changed": [
        (80, 80, 6807, 1765.4), (81, 81, 7542, 1964.3), (82, 82, 2, 0.4), (101, 101, 3, 0.6), (102, 102, 10, 1.7), (103, 103, 27, 4.9),
    ],
    # Every frame after the lost ones, decaying from frame 76 on.
    "derived-nero-rom-mp3pro-cbr64-crc-at-gap-span-end": [
        (40, 75, 63, 15.6), (76, 76, 38, 9.6), (77, 77, 23, 6.4), (78, 78, 17, 3.8), (79, 79, 8, 1.7), (81, 89, 2, 0.6),
    ],
    # As crc-at-gap-span-end.
    "derived-nero-rom-mp3pro-cbr64-crc-in-gap-span": [
        (40, 75, 45, 12.4), (76, 76, 36, 9.1), (77, 77, 20, 6.2), (78, 78, 18, 4.1), (79, 79, 10, 1.5),
    ],
    # As crc-at-gap-span-end.
    "derived-nero-rom-mp3pro-cbr64-damaged-elements": [
        (40, 75, 45, 12.4), (76, 76, 34, 8.8), (77, 77, 23, 6.2), (78, 78, 14, 3.8), (79, 79, 10, 1.6),
    ],
    # As crc-at-gap-span-end.
    "derived-nero-rom-mp3pro-cbr64-gap-span": [
        (40, 75, 45, 12.4), (76, 76, 36, 9.1), (77, 77, 20, 6.2), (78, 78, 18, 4.1), (79, 79, 10, 1.5),
    ],
    # The last two frames mpg123 and Encspect both have.
    "derived-nero-rom-mp3pro-cbr64-damaged-headers": [
        (78, 79, 9, 2.9),
    ],
    # mpg123 differs from the source file's decode there, Encspect by 1 LSB RMS.
    "derived-nero-rom-mp3pro-cbr64-element-crc-fails": [
        (40, 76, 61, 15.6),
    ],
    # Frames 77 and 78 by more, 79 to 119 by 2 or 3 LSB.
    "derived-nero-rom-mp3pro-cbr64-frame-dropped": [
        (77, 77, 9, 3.1), (78, 78, 10, 1.7), (79, 101, 2, 0.7), (102, 102, 3, 0.6), (103, 119, 2, 0.6),
    ],
    # From the failed header on, decaying, and a second burst in frames 76 to 79.
    "derived-nero-rom-mp3pro-cbr64-header-crc-fails-mid-stream": [
        (38, 39, 36, 9.6), (40, 44, 27, 6.2), (45, 75, 5, 1.3), (76, 77, 30, 7.0), (78, 79, 17, 3.8),
    ],
    # Where the channel count changed, and every frame from 46 to the end.
    "derived-nero-rom-mp3pro-cbr64-stereo-after-mono": [
        (24, 24, 170, 33.9), (25, 25, 231, 62.8), (26, 26, 2, 0.3), (45, 45, 2, 0.5), (46, 49, 43, 14.0), (50, 100, 64, 16.5), (101, 103, 24, 8.3),
    ],
    # The two frames that change the tables.
    "derived-nero-rom-mp3pro-cbr64-stop-band-down-later-leading-border": [
        (38, 38, 33, 5.8), (76, 76, 42, 6.0),
    ],
    # The frames that change the tables.
    "derived-nero-rom-mp3pro-cbr64-stop-band-one-step-down": [
        (38, 38, 44, 7.8), (39, 39, 8, 1.5), (76, 76, 34, 6.3), (77, 77, 6, 1.1),
    ],
    # The slot-coded blocks above the top band, which mpg123 does not write.
    "derived-nero-rom-mp3pro-cbr64-unbuildable-header-then-previous": [
        (42, 46, 959, 260.6),
    ],
}

# The samples (per channel) mpg123 has that Encspect does not write: the frames Encspect loses, and the end of two variable bit rate files.
MISSING = {
    "external-musicmatch10-mp3pro-48k-vbr-q50": 2304,
    "external-nero-rom-mp3pro-vbr-low": 2114,
    "derived-musicmatch10-mp3pro-44k-cbr64-border-mismatches": 43586,
    "derived-musicmatch10-mp3pro-44k-cbr64-crossover-above-band-32": 47042,
    "derived-nero-rom-mp3pro-cbr64-crc-at-gap-span-end": 5570,
    "derived-nero-rom-mp3pro-cbr64-cut-mid-stream": 2208,
    "derived-nero-rom-mp3pro-cbr64-crc-in-gap-span": 35522,
    "derived-nero-rom-mp3pro-cbr64-damaged-elements": 26306,
    "derived-nero-rom-mp3pro-cbr64-damaged-headers": 47042,
    "derived-nero-rom-mp3pro-cbr64-element-type-changed": 16128,
    "derived-nero-rom-mp3pro-cbr64-frame-dropped": 43586,
    "derived-nero-rom-mp3pro-cbr64-gap-span": 35522,
    "derived-nero-rom-mp3pro-cbr64-level-out-of-range-first-channel": 26306,
    "derived-nero-rom-mp3pro-cbr64-level-out-of-range-then-blocks": 4418,
    "derived-nero-rom-mp3pro-cbr64-second-channel-failed": 21698,
    "derived-nero-rom-mp3pro-cbr64-unbuildable-header-then-previous": 5570,
}


# The share of equal samples outside the listed frames where it is under the default: files whose listed frames leave only a short stretch.
OUTSIDE_EQUAL = {
    "derived-musicmatch10-mp3pro-44k-cbr64-border-mismatches": 97.0,
    "derived-musicmatch10-mp3pro-44k-cbr64-crossover-above-band-32": 97.2,
    "derived-nero-rom-mp3pro-cbr64-crc-at-gap-span-end": 98.5,
}


# The margin of the RMS of a range of one frame, whose two figures are held on both sides: a muted band in a frame whose difference is large moves them
# by little.
SINGLE_FRAME_MARGIN = 0.002


def fixtures():
    found = sorted((FIXTURES / "mp3pro").glob("external-*.mp3")) + sorted((FIXTURES / "sample-kit").glob("external-nero-rom-mp3pro-*.mp3"))
    return found + sorted((FIXTURES / "mp3pro").glob("derived-*.mp3"))


def run(command):
    result = subprocess.run(command, capture_output=True)
    if result.returncode != 0:
        raise SystemExit(f"{command[0]} exits {result.returncode}: {result.stderr.decode('utf-8', 'replace')[-300:]}")


def dump(pcmdump, folder, paths, core):
    """PcmDump's samples per file: (rate, samples as [n, channels] at 16 bits, positions, codec)."""
    run([*pcmdump.split(), *(["--core"] if core else []), str(folder), *map(str, paths)])
    streams = {}
    for manifest in sorted(folder.glob("*.pcm.json")):
        data = json.loads(manifest.read_text())
        stream = data["streams"][0]
        samples = to_16_bits(np.fromfile(folder / stream["pcm"], "<f4")).reshape(-1, stream["channels"])
        positions = np.concatenate([np.arange(first, first + count) for first, count in stream["runs"]] or [np.zeros(0, int)])
        streams[pathlib.Path(data["file"]).stem] = (stream["sampleRate"], samples, positions, stream["codec"])
    return streams


def to_16_bits(samples):
    return np.clip(np.floor(samples.astype(np.float64) * 32768 + 0.5), -32768, 32767)


def mpg123(binary, path, wav, core):
    """(rate, samples as [n, channels] at 16 bits). The rate and channel count are those of the WAV of the first frames; the samples are the raw
    output (-s), since mpg123 starts a WAV anew where the format changes, as it does at bytes after the audio that look like frames."""
    options = ["-q", "--no-gapless", *(["--no-mp3pro"] if core else []), "-e", "f32"]
    run([str(binary), *options, "-n", "10", "-w", str(wav), str(path)])
    channels, rate = struct.unpack_from("<HI", wav.read_bytes(), 22)
    result = subprocess.run([str(binary), *options, "-s", str(path)], capture_output=True)
    if result.returncode != 0:
        raise SystemExit(f"mpg123 exits {result.returncode} on {path.name}")
    raw = result.stdout[:len(result.stdout) // (4 * channels) * 4 * channels]
    return rate, to_16_bits(np.frombuffer(raw, "<f4")).reshape(-1, channels)


def has_vbr_header_frame(path):
    data = path.read_bytes()
    start = 0
    while data[start:start + 3] == b"ID3":
        start += 10 + sum(byte << shift for byte, shift in zip(data[start + 6:start + 10], (21, 14, 7, 0)))
    first = data[start:start + 200]
    return b"VBRI" in first or b"Xing" in first or b"Info" in first


def start_frequency(path):
    report = path.with_suffix(".report.json")
    found = re.search(r'"Start Frequency"[^}]*?QMF band \d+, (\d+) Hz', report.read_text()) if report.exists() else None
    return int(found.group(1)) if found else None


def split_rms(difference, rate, frequency):
    """The RMS of a difference below and above a frequency, over Hann-windowed frames of 1,152 samples."""
    window = np.hanning(1152)[:, None]
    count = len(difference) // 1152
    if count == 0:
        return None
    frames = difference[:count * 1152].reshape(count, 1152, -1) * window
    power = np.abs(np.fft.rfft(frames, axis=1)) ** 2
    low = np.fft.rfftfreq(1152, 1 / rate) < frequency
    scale = 2.0 / (1152 * (window ** 2).sum() * count * frames.shape[2])
    return tuple(float(np.sqrt(power[:, part].sum() * scale)) for part in (low, ~low))


def compare(ours, theirs, shift):
    """(the differences of Encspect's samples against mpg123's, their positions, Encspect's samples without a counterpart, mpg123's without one)."""
    _, samples, positions, _ = ours
    reference = theirs[1]
    if samples.shape[1] == 1 and reference.shape[1] == 2:
        samples = np.repeat(samples, 2, axis=1)
    elif samples.shape[1] == 2 and reference.shape[1] == 1:
        reference = np.repeat(reference, 2, axis=1)
    if samples.shape[1] != reference.shape[1]:
        raise SystemExit(f"{samples.shape[1]} channels against {reference.shape[1]}")
    at = positions + shift
    kept = at < len(reference)
    difference = samples[kept] - reference[at[kept]]
    if difference.size == 0:
        raise SystemExit("no sample to compare")
    return difference, positions[kept], int((~kept).sum()), max(0, len(reference) - shift - int(kept.sum()))


def bound_failures(name, difference, positions, left, missing):
    """What one file's differences break: the default outside the ranges of EXPECTED, their figures inside them, and the samples without a counterpart."""
    failures = []
    frames = positions // 1152
    outside = np.ones(len(positions), bool)
    for first, last, largest, rms in EXPECTED.get(name, []):
        inside = (frames >= first) & (frames <= last)
        outside &= ~inside
        for frame in np.unique(frames[inside]):
            part = difference[frames == frame]
            found, found_rms = int(np.abs(part).max()), float(np.sqrt((part ** 2).mean()))
            if first == last:
                broken = abs(found - largest) > 1 or abs(found_rms - rms) > rms * SINGLE_FRAME_MARGIN + 0.1
            else:
                broken = found > largest + max(1, largest // 100) or found_rms > rms * 1.05 + 0.1
            if broken:
                failures.append(f"{name}: frame {frame}: {found} LSB, {found_rms:.1f} RMS (observed for frames {first} to {last}: {largest}, {rms})")
    if outside.any():
        largest, equal = int(np.abs(difference[outside]).max()), float((difference[outside] == 0).mean() * 100)
        floor = OUTSIDE_EQUAL.get(name, DEFAULT_EQUAL)
        if largest > DEFAULT_MAX or equal < floor:
            frame = frames[outside][np.abs(difference[outside]).max(axis=1).argmax()]
            failures.append(f"{name}: outside the listed frames, {largest} LSB (frame {frame}) and {equal:.2f} % equal (bounds {DEFAULT_MAX} LSB, {floor} %)")
    if left:
        failures.append(f"{name}: {left} of Encspect's samples have no counterpart")
    if missing > MISSING.get(name, 0):
        failures.append(f"{name}: Encspect does not have {missing} of mpg123's samples (bound {MISSING.get(name, 0)})")
    return failures


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--pcmdump", default=DEFAULT_PCMDUMP)
    parser.add_argument("--work", type=pathlib.Path, help="keep the decodes in this folder")
    args = parser.parse_args(argv)
    binary = mp3pro_mpg123_tool.build()
    paths = fixtures()
    failures = []
    with tempfile.TemporaryDirectory() as temporary:
        work = args.work or pathlib.Path(temporary)
        for name in ("pro", "core"):
            (work / name).mkdir(parents=True, exist_ok=True)
        decoded = dump(args.pcmdump, work / "pro", paths, core=False)
        cores = dump(args.pcmdump, work / "core", paths, core=True)
        wav = work / "mpg123.wav"
        print(f"{'file':70} {'mode':8} {'samples':>8} {'missing':>7} {'equal':>7} {'max':>6} {'rms':>8} {'below':>7} {'above':>7}")
        for path in paths:
            name = path.stem
            ours, core = decoded[name], cores[name]
            frame = 1152 if has_vbr_header_frame(path) else 0
            theirs = mpg123(binary, path, wav, core=False)
            their_core = mpg123(binary, path, wav, core=True)
            mode = "mp3PRO"
            if theirs[0] != ours[0]:
                if ours[0] < theirs[0]:
                    mode, theirs = "our core", their_core
                else:
                    mode, ours = "its core", core
            shift = frame if ours[0] > their_core[0] else frame // 2
            difference, positions, left, missing = compare(ours, theirs, shift)
            equal, largest = float((difference == 0).mean() * 100), int(np.abs(difference).max())
            rms = float(np.sqrt((difference ** 2).mean()))
            frequency = start_frequency(path)
            split = split_rms(difference, ours[0], frequency) if frequency and mode == "mp3PRO" else None
            print(f"{name[:70]:70} {mode:8} {len(difference):8} {missing:7} {equal:7.2f} {largest:6} {rms:8.2f} "
                  + (f"{split[0]:7.2f} {split[1]:7.2f}" if split else f"{'-':>7} {'-':>7}"))
            if mode != MODES.get(name, "mp3PRO"):
                failures.append(f"{name}: compared as {mode}, expected {MODES.get(name, 'mp3PRO')}")
            failures += bound_failures(name, difference, positions, left, missing)
            core_bound = CORE_BOUNDS.get(name, CORE_MAX)
            if core_bound is not None:
                core_largest = int(np.abs(compare(core, their_core, frame // 2)[0]).max())
                if core_largest > core_bound:
                    failures.append(f"{name}: the cores differ by up to {core_largest} LSB (bound {core_bound})")
    for failure in failures:
        print(f"FAIL {failure}")
    print(f"{len(paths)} files, {len(failures)} failures")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
