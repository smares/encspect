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

The bounds: a file not listed in EXPECTED agrees within 1 LSB with at least 99.3 % of the samples equal. A listed file has bounds just
beyond the figures observed on 2026-12-26 (the largest difference plus 1 or 1 %, the share of equal samples minus 0.5 points) and what differs; a
larger difference or a smaller share fails, and so does a file that changes between mp3PRO and the core alone. Exit status: 0 where all hold.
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

# name: (largest difference in LSB, smallest share of equal samples in percent, why)
EXPECTED = {
    "external-impload-mp3pro-44kmono-cbr40": (3, 99.1, "2 LSB, above the start frequency"),
    "external-impload-mp3pro-48k-cbr40": (10, 98.8, "frames 103 (5 LSB, at 6.1 kHz) and 156 (9 LSB, at 14 kHz), the frames of two Musicmatch 10 residuals"),
    "external-musicmatch10-mp3pro-44k-cbr40": (3, 99.2, "2 LSB, above the start frequency"),
    "external-musicmatch10-mp3pro-48k-cbr64": (4, 99.2, "frame 126 (3 LSB, at 9.3 kHz), the frame of a Musicmatch 10 residual"),
    "external-musicmatch10-mp3pro-48k-vbr-q50": (3, 99.1, "2 LSB, above the start frequency"),
    "derived-musicmatch10-mp3pro-44k-cbr64-border-mismatches": (5450, 56.7, "frames 114 to 158 after a lost frame, 156 and 157 by far the most; mpg123 writes there what it writes for the source file"),
    "derived-musicmatch10-mp3pro-44k-cbr64-crossover-above-band-32": (11850, 90.4, "frames 147 to 156: Encspect writes the slot-coded blocks above the top band (as Musicmatch 10 does after an unbuildable header), mpg123 does not"),
    "derived-nero-rom-mp3pro-cbr64-channels-changed": (7650, 96.1, "frames 80 and 81, where the stereo frames come back after mono ones, and 101 to 103"),
    "derived-nero-rom-mp3pro-cbr64-crc-at-gap-span-end": (65, 51.2, "every frame after the lost ones, about 10 LSB RMS above the start frequency"),
    "derived-nero-rom-mp3pro-cbr64-crc-in-gap-span": (46, 23.7, "as crc-at-gap-span-end"),
    "derived-nero-rom-mp3pro-cbr64-damaged-elements": (46, 34.5, "as crc-at-gap-span-end"),
    "derived-nero-rom-mp3pro-cbr64-gap-span": (46, 23.7, "as crc-at-gap-span-end"),
    "derived-nero-rom-mp3pro-cbr64-damaged-headers": (10, 97.9, "frames 78 and 79"),
    "derived-nero-rom-mp3pro-cbr64-element-crc-fails": (62, 55.7, "frames 40 to 76: mpg123 differs from the undamaged file's decode there, Encspect by 1 LSB RMS"),
    "derived-nero-rom-mp3pro-cbr64-frame-dropped": (11, 79.8, "frames 77, 78 and 102"),
    "derived-nero-rom-mp3pro-cbr64-header-crc-fails-mid-stream": (37, 65.7, "from the frame of the failed header on, decaying"),
    "derived-nero-rom-mp3pro-cbr64-stereo-after-mono": (234, 44.4, "frames 24 and 25 and from frame 46 on, where the channel count changed"),
    "derived-nero-rom-mp3pro-cbr64-stop-band-down-later-leading-border": (43, 98.8, "the two frames that change the tables (38 and 76)"),
    "derived-nero-rom-mp3pro-cbr64-stop-band-one-step-down": (45, 97.0, "the frames that change the tables (38, 39, 76, 77)"),
    "derived-nero-rom-mp3pro-cbr64-unbuildable-header-then-previous": (969, 95.9, "frames 42 to 46: the slot-coded blocks above the top band, which mpg123 does not write"),
}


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
    """(samples compared, samples left out, share equal in percent, largest difference, the differences) of Encspect's samples against mpg123's."""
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
    return int(kept.sum()), int((~kept).sum()), float((difference == 0).mean() * 100), int(np.abs(difference).max()), difference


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
        print(f"{'file':70} {'mode':8} {'samples':>8} {'left':>6} {'equal':>7} {'max':>6} {'rms':>8} {'below':>7} {'above':>7}")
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
            compared, left, equal, largest, difference = compare(ours, theirs, shift)
            rms = float(np.sqrt((difference ** 2).mean()))
            frequency = start_frequency(path)
            split = split_rms(difference, ours[0], frequency) if frequency and mode == "mp3PRO" else None
            print(f"{name[:70]:70} {mode:8} {compared:8} {left:6} {equal:7.2f} {largest:6} {rms:8.2f} "
                  + (f"{split[0]:7.2f} {split[1]:7.2f}" if split else f"{'-':>7} {'-':>7}"))
            limit, floor, why = EXPECTED.get(name, (DEFAULT_MAX, DEFAULT_EQUAL, ""))
            if largest > limit or equal < floor:
                failures.append(f"{name}: largest difference {largest} LSB (bound {limit}), {equal:.2f} % equal (bound {floor} %)")
            if mode != MODES.get(name, "mp3PRO"):
                failures.append(f"{name}: compared as {mode}, expected {MODES.get(name, 'mp3PRO')}")
            if left:
                failures.append(f"{name}: {left} of Encspect's samples have no counterpart")
            core_bound = CORE_BOUNDS.get(name, CORE_MAX)
            if core_bound is not None:
                core_largest = compare(core, their_core, frame // 2)[3]
                if core_largest > core_bound:
                    failures.append(f"{name}: the cores differ by up to {core_largest} LSB (bound {core_bound})")
    for failure in failures:
        print(f"FAIL {failure}")
    print(f"{len(paths)} files, {len(failures)} failures")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
