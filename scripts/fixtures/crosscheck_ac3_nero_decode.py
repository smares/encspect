#!/usr/bin/env python3
"""Compares the PCM of Encspect's AC-3 decoder with Nero Burning ROM 2026 28.0.1.7's own decodes of the same files, as a black-box cross-check.

    python3 scripts/fixtures/crosscheck_ac3_nero_decode.py KIT_DIR [--pcmdump CMD] [--flac PATH] [--keep DIR] [--min-sdr DB] [NAME ...]

KIT_DIR is the private sample kit's folder samples-request/submissions/ac3/nero-burning-rom-28.0.1.7, which holds the 27 AC-3 files and nero-decoded/<name>.flac, each WAV that
Nero's AC3 plugin wrote when the lead decoded the file on a Windows machine, stored losslessly (`flac -d --keep-foreign-metadata` restores it byte for byte; SHA256SUMS-wav there
holds the WAVs' hashes, which the script checks). The WAVs and FLAC files stay in the private kit and are never copied to the repository. Needs numpy; the CI runner's job that runs
scripts without a kit does not run this one.

For each file (or each NAME, a file's name without .ac3):

- the analyzer's PCM comes from tests/Encspect.PcmDump (floats at full scale 1.0, the coded channel order) and is put in WAVE order (left, right, center, LFE, left surround, right
  surround), the order of the WAVs (A/52 Table 5.8 coded order against WAVEFORMATEXTENSIBLE's mask 0x3F);
- the sample counts are compared as they are;
- the offset is found, not assumed: the shift in samples (searched from -4,096 to 4,096) at which the cross-correlation of each channel is highest, and the gain by which Nero's
  output stands against the analyzer's at that shift (a least squares fit), so a dialogue normalization or a dynamic range gain would show;
- the signal-to-difference ratio of each channel is 10 log10 of Nero's power over the power of the difference with the analyzer's samples at that shift (and gain 1), in dB, over the
  samples both have;
- the channel order is checked by correlation: the channel at which each of Nero's channels correlates most with the analyzer's (the identity where the order agrees).

Both decoders add dither to the mantissas that have zero bits where the dither flags are set, with generators of their own (A/52 7.3.4), and Nero's output is quantized to 24 bits, so the
two never agree sample by sample on a file that dithers; --min-sdr (default 20 dB) is the least signal-to-difference ratio of any channel that the run accepts.
Exit status 0 where the counts agree, the offset is 0, the channels are in order and every ratio holds, 1 where one fails, 2 for a usage error.
"""

import argparse
import hashlib
import json
import pathlib
import shlex
import struct
import subprocess
import sys
import tempfile

import numpy as np

ROOT = pathlib.Path(__file__).resolve().parents[2]
DEFAULT_PCMDUMP = "dotnet " + str(ROOT / "tests" / "Encspect.PcmDump" / "bin" / "Release" / "net10.0" / "Encspect.PcmDump.dll")

# The slot of each name PcmDump gives a channel, in WAVE order.
WAVE_SLOT = {"front left": 0, "front right": 1, "front center": 2, "LFE": 3, "back left": 4, "back right": 5}
MAX_SHIFT = 4096


def read_wav(path):
    """A WAV's 24-bit samples as floats at full scale 1.0, shape (samples, channels), with the channel mask (0 where the file has none)."""
    data = pathlib.Path(path).read_bytes()
    position, fmt, samples, mask = 12, None, None, 0
    while position + 8 <= len(data):
        tag, size = data[position:position + 4], struct.unpack_from("<I", data, position + 4)[0]
        body = data[position + 8:position + 8 + size]
        if tag == b"fmt ":
            fmt = struct.unpack_from("<HHIIHH", body)
            if fmt[0] == 0xFFFE:
                mask = struct.unpack_from("<I", body, 20)[0]
        elif tag == b"data":
            samples = body
        position += 8 + size + (size & 1)
    if fmt is None or samples is None or fmt[5] != 24:
        raise ValueError(f"{path}: not a 24-bit WAV")
    channels = fmt[1]
    raw = np.frombuffer(samples, dtype=np.uint8)[:len(samples) // 3 // channels * 3 * channels].reshape(-1, 3).astype(np.int32)
    values = raw[:, 0] | (raw[:, 1] << 8) | (raw[:, 2] << 16)
    values = np.where(values >= 1 << 23, values - (1 << 24), values)
    return values.reshape(-1, channels).astype(np.float64) / (1 << 23), fmt[2], mask


def encspect_pcm(command, path, folder):
    subprocess.run([*shlex.split(command), str(folder), str(path)], check=True, capture_output=True)
    manifest = json.loads(sorted(folder.glob("*.pcm.json"))[0].read_text(encoding="utf-8"))
    stream = manifest["streams"][0]
    channels = stream["channels"]
    values = np.fromfile(folder / stream["pcm"], dtype="<f4").astype(np.float64).reshape(-1, channels)
    order = [WAVE_SLOT[name] for name in stream["channelLayout"]]
    out = np.zeros_like(values)
    for coded, slot in enumerate(order):
        out[:, slot if channels > 2 else coded] = values[:, coded]
    if len(stream["runs"]) != 1:
        raise ValueError(f"{path}: the analyzer's samples have {len(stream['runs'])} runs")
    return out, stream["sampleRate"], stream["samples"]


def best_shift(reference, ours):
    """The shift s (samples) at which reference[n + s] best matches ours[n], by FFT cross-correlation of the first 2^18 samples."""
    n = min(len(reference), len(ours), 1 << 18)
    a, b = reference[:n], ours[:n]
    size = 1 << (2 * n - 1).bit_length()
    corr = np.fft.irfft(np.fft.rfft(a, size) * np.conj(np.fft.rfft(b, size)), size)
    lags = np.concatenate([np.arange(0, MAX_SHIFT + 1), np.arange(-MAX_SHIFT, 0)])
    values = np.concatenate([corr[:MAX_SHIFT + 1], corr[size - MAX_SHIFT:]])
    return int(lags[np.argmax(values)])


def aligned(reference, ours, shift):
    """Both channels over the samples they share when reference[n + shift] stands against ours[n]."""
    if shift >= 0:
        count = min(len(reference) - shift, len(ours))
        return reference[shift:shift + count], ours[:count]
    count = min(len(reference), len(ours) + shift)
    return reference[:count], ours[-shift:-shift + count]


def sdr(reference, ours):
    difference = float(np.sum((reference - ours) ** 2))
    power = float(np.sum(reference ** 2))
    if power == 0:
        return float("inf") if difference == 0 else float("-inf")
    return float("inf") if difference == 0 else 10 * np.log10(power / difference)


def check(args, kit, name, work):
    flac = kit / "nero-decoded" / f"{name}.flac"
    wav = work / f"{name}.wav"
    subprocess.run([args.flac, "-s", "-f", "-d", "--keep-foreign-metadata", "-o", str(wav), str(flac)], check=True)
    sums = {line.split("  ", 1)[1].strip(): line.split("  ", 1)[0] for line in (kit / "nero-decoded" / "SHA256SUMS-wav").read_text(encoding="utf-8").splitlines() if "  " in line}
    expected = sums.get(f"{name}.wav")
    problems = []
    if expected and hashlib.sha256(wav.read_bytes()).hexdigest() != expected:
        problems.append("the restored WAV does not match SHA256SUMS-wav")
    nero, nero_rate, mask = read_wav(wav)
    folder = work / f"{name}-dump"
    folder.mkdir()
    ours, rate, samples = encspect_pcm(args.pcmdump, kit / f"{name}.ac3", folder)
    channels = ours.shape[1]
    if nero.shape[1] != channels or nero_rate != rate:
        return [f"channels {nero.shape[1]} against {channels} or rate {nero_rate} against {rate}"], None
    shift = best_shift(nero[:, 0], ours[:, 0])
    row = {"name": name, "channels": channels, "nero_samples": len(nero), "samples": samples, "shift": shift, "mask": mask, "channel": []}
    if len(nero) != samples:
        problems.append(f"Nero has {len(nero)} samples, the analyzer {samples}")
    if shift != 0:
        problems.append(f"the best shift is {shift} samples")
    for c in range(channels):
        r, o = aligned(nero[:, c], ours[:, c], shift)
        gain = float(np.dot(r, o) / np.dot(o, o)) if np.dot(o, o) else 0.0
        cross = [float(np.dot(aligned(nero[:, c], ours[:, d], shift)[0], aligned(nero[:, c], ours[:, d], shift)[1]) /
                       (np.linalg.norm(nero[:, c]) * np.linalg.norm(ours[:, d]) or 1)) for d in range(channels)]
        row["channel"].append({"sdr": round(sdr(r, o), 2), "gain": round(gain, 5), "best_match": int(np.argmax(cross))})
        if np.argmax(cross) != c and max(cross) > 0.05:
            problems.append(f"channel {c} matches channel {int(np.argmax(cross))} best")
        if sdr(r, o) < args.min_sdr:
            problems.append(f"channel {c}: {sdr(r, o):.1f} dB, below {args.min_sdr}")
    return problems, row


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("kit")
    parser.add_argument("names", nargs="*")
    parser.add_argument("--pcmdump", default=DEFAULT_PCMDUMP)
    parser.add_argument("--flac", default="flac")
    parser.add_argument("--keep", default=None)
    parser.add_argument("--min-sdr", type=float, default=20.0)
    parser.add_argument("--json", action="store_true")
    args = parser.parse_args(argv)
    kit = pathlib.Path(args.kit)
    names = args.names or sorted(p.stem for p in kit.glob("*.ac3"))
    if not names or not (kit / "nero-decoded").is_dir():
        print("usage: the kit folder holds no AC-3 files or no nero-decoded folder", file=sys.stderr)
        return 2
    failed = 0
    rows = []
    with tempfile.TemporaryDirectory() as temporary:
        work = pathlib.Path(args.keep or temporary)
        work.mkdir(parents=True, exist_ok=True)
        for name in names:
            problems, row = check(args, kit, name, work)
            if row:
                rows.append(row)
                ratios = " ".join(f"{c['sdr']:.1f}" for c in row["channel"])
                gains = " ".join(f"{c['gain']:.4f}" for c in row["channel"])
                print(f"{name}: samples {row['samples']} (Nero {row['nero_samples']}), shift {row['shift']}, mask {row['mask']:#x}, SDR per channel {ratios} dB, gain {gains}"
                      + ("" if not problems else "  FAIL: " + "; ".join(problems)))
            else:
                print(f"{name}: FAIL: {'; '.join(problems)}")
            failed += bool(problems)
    if args.json:
        print(json.dumps(rows, indent=1))
    print(f"{len(names) - failed} of {len(names)} files agree." if failed == 0 else f"{failed} of {len(names)} files fail.")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
