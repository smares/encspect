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
- the dither is tested, not assumed: the same file with every dither flag cleared (crosscheck_ac3_pcm.clear_dither, the CRCs written again) is decoded too, and Nero's samples are
  compared with it as well. If Nero and the analyzer both add independent noise of equal energy D to the mantissas that have zero bits, then against the analyzer with dither the
  difference holds 2 D, against the analyzer without it D (the 3.0 dB the ratio should gain), and the analyzer's own dither (its output with the flags set less without) holds D;
- the band energies are compared by the rule of docs/design/lossy-decoders.md ("Bands of random noise"): the power of each of the 50 bit allocation bands of A/52 Table 7.10
  (Tables.cs of the analyzer), from Hann-windowed frames of 512 samples (one block's 256 new samples and the 256 before), averaged over every frame, within 0.5 dB; a band whose estimate
  spread (compare_pcm.band_sigma_db, three times it) does not fit in 0.5 dB, or that lies under -100 dB, is not compared (the cleared comparison counts a band that is above the floor in Nero's output and under it in the cleared decode as "lost", the bands the dither alone fills). Nero against the analyzer with its dither, and against the
  analyzer without it, where the missing noise must show as Nero's higher level in the bands the dither fills;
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

HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import ac3_model as m  # noqa: E402
import compare_pcm as cp  # noqa: E402
import crosscheck_ac3_pcm as x  # noqa: E402

ROOT = HERE.parents[1]
DEFAULT_ENCSPECT = x.DEFAULT_ENCSPECT
# A/52 Table 7.10: the first bin of each of the 50 bit allocation bands, and the end of the last (Tables.cs).
BAND_STARTS = [*range(0, 29), 31, 34, 37, 40, 43, 46, 49, 55, 61, 67, 73, 79, 85, 97, 109, 121, 133, 157, 181, 205, 229, 253]
BAND_FRAME = 512
BAND_TOLERANCE_DB = 0.5
BAND_FLOOR_DB = -100.0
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


def fresh(folder):
    """An empty folder, so that a rerun with the same --keep directory finds no old PcmDump files."""
    folder.mkdir(exist_ok=True)
    for old in folder.glob("*.pcm*"):
        old.unlink()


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


def band_power(channel):
    """The mean power of each of the 50 bands over every frame of BAND_FRAME samples (Hann window, one-sided), with the frame count and the bins of each band."""
    window = np.hanning(BAND_FRAME + 1)[:-1]
    norm = float(np.sum(window ** 2)) * BAND_FRAME
    count = len(channel) // BAND_FRAME
    frames = channel[:count * BAND_FRAME].reshape(count, BAND_FRAME) * window
    power = np.abs(np.fft.rfft(frames, axis=1)) ** 2 * 2 / norm
    cumulative = np.concatenate([np.zeros((count, 1)), np.cumsum(power, axis=1)], axis=1)
    edges = BAND_STARTS
    sums = cumulative[:, edges[1:]] - cumulative[:, edges[:-1]]
    return sums.mean(axis=0), count, [b - a for a, b in zip(edges, edges[1:])]


def to_db(power):
    return 10 * np.log10(np.maximum(power, 1e-30))


def band_figures(reference, ours):
    """Over the bands whose estimate is steady enough: how many are compared (both sides above the floor), how many of those are within the tolerance, the largest difference in dB, the
    median signed difference (reference less ours), and how many have the reference above the floor and ours under it (a band that only noise fills: counted apart, not compared)."""
    pr, count, bins = band_power(reference)
    po, _, _ = band_power(ours)
    differences, lost = [], 0
    for r, o, n in zip(pr, po, bins):
        er, eo = to_db(r), to_db(o)
        if 3 * cp.band_sigma_db(count, n) > BAND_TOLERANCE_DB:
            continue
        if er >= BAND_FLOOR_DB and eo < BAND_FLOOR_DB:
            lost += 1
        if er < BAND_FLOOR_DB or eo < BAND_FLOOR_DB:
            continue
        differences.append(er - eo)
    if not differences:
        return {"compared": 0, "within": 0, "largest": 0.0, "median": 0.0, "lost": lost}
    d = np.array(differences)
    return {"compared": len(d), "within": int(np.sum(np.abs(d) <= BAND_TOLERANCE_DB)), "largest": round(float(np.max(np.abs(d))), 2), "median": round(float(np.median(d)), 2), "lost": lost}


def residual_figures(nero, stripped, dithered):
    """The spectrum of the noise: Nero less the analyzer without dither against the analyzer's dither (with less without), per band: the median of the first over the second in dB
    and the correlation of the two levels across the bands, over the bands where the second is above the floor and compared."""
    pn, count, bins = band_power(nero - stripped)
    pa, _, _ = band_power(dithered - stripped)
    keep = [i for i in range(len(bins)) if to_db(pa[i]) > BAND_FLOOR_DB and 3 * cp.band_sigma_db(count, bins[i]) <= BAND_TOLERANCE_DB]
    if len(keep) < 3:
        return None
    ln, la = to_db(pn[keep]), to_db(pa[keep])
    return {"bands": len(keep), "median_ratio_db": round(float(np.median(ln - la)), 2), "correlation": round(float(np.corrcoef(ln, la)[0, 1]), 3)}


def file_frames(path):
    data = path.read_bytes()
    return [(at, h["length"]) for at, h in m.walk(data)]


def check(args, kit, name, work):
    flac = kit / "nero-decoded" / f"{name}.flac"
    wav = work / f"{name}.wav"
    subprocess.run([args.flac, "-s", "-f", "-d", "--keep-foreign-metadata", "-o", str(wav), str(flac)], check=True)
    sums_path = kit / "nero-decoded" / "SHA256SUMS-wav"
    problems = []
    sums = {}
    if sums_path.exists():
        sums = {line.split("  ", 1)[1].strip(): line.split("  ", 1)[0] for line in sums_path.read_text(encoding="utf-8").splitlines() if "  " in line}
    expected = sums.get(f"{name}.wav")
    if expected is None:
        problems.append("SHA256SUMS-wav is missing or has no entry for the WAV, so the restored WAV is not checked")
    if expected and hashlib.sha256(wav.read_bytes()).hexdigest() != expected:
        problems.append("the restored WAV does not match SHA256SUMS-wav")
    nero, nero_rate, mask = read_wav(wav)
    folder = work / f"{name}-dump"
    fresh(folder)
    ours, rate, samples = encspect_pcm(args.pcmdump, kit / f"{name}.ac3", folder)
    channels = ours.shape[1]
    source = kit / f"{name}.ac3"
    stripped_path = work / f"{name}.nodither.ac3"
    x.clear_dither(args.encspect, source, file_frames(source), stripped_path)
    stripped_folder = work / f"{name}-stripped"
    fresh(stripped_folder)
    stripped, _, _ = encspect_pcm(args.pcmdump, stripped_path, stripped_folder)
    if nero.shape[1] != channels or nero_rate != rate:
        return [f"channels {nero.shape[1]} against {channels} or rate {nero_rate} against {rate}"], None
    shift = best_shift(nero[:, 0], ours[:, 0])
    row = {"name": name, "channels": channels, "nero_samples": len(nero), "samples": samples, "shift": shift, "mask": mask, "channel": [], "bands": [], "noise": []}
    if len(nero) != samples:
        problems.append(f"Nero has {len(nero)} samples, the analyzer {samples}")
    if shift != 0:
        problems.append(f"the best shift is {shift} samples")
    for c in range(channels):
        r, o = aligned(nero[:, c], ours[:, c], shift)
        gain = float(np.dot(r, o) / np.dot(o, o)) if np.dot(o, o) else 0.0
        cross = [float(np.dot(aligned(nero[:, c], ours[:, d], shift)[0], aligned(nero[:, c], ours[:, d], shift)[1]) /
                       (np.linalg.norm(nero[:, c]) * np.linalg.norm(ours[:, d]) or 1)) for d in range(channels)]
        rs, os_ = aligned(nero[:, c], stripped[:, c], shift)
        row["bands"].append({"dithered": band_figures(r, o), "cleared": band_figures(r, os_)})
        _, od = aligned(nero[:, c], ours[:, c], shift)
        row["noise"].append({"sdr_cleared": round(sdr(rs, os_), 2), "sdr_own": round(sdr(os_, od), 2), "residual": residual_figures(rs, os_, od)})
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
    parser.add_argument("--encspect", default=DEFAULT_ENCSPECT, help="the built command line, which finds the dither flags")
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
                for c in range(row["channels"]):
                    b, n = row["bands"][c], row["noise"][c]
                    res = n["residual"]
                    print(f"    channel {c}: SDR {row['channel'][c]['sdr']} dB with the analyzer's dither, {n['sdr_cleared']} cleared (the analyzer's own dither {n['sdr_own']} dB); "
                          f"bands within {BAND_TOLERANCE_DB} dB: {b['dithered']['within']} of {b['dithered']['compared']} (largest {b['dithered']['largest']} dB), "
                          f"cleared {b['cleared']['within']} of {b['cleared']['compared']} and {b['cleared']['lost']} under the floor (largest {b['cleared']['largest']} dB, median Nero less analyzer {b['cleared']['median']} dB)"
                          + ("" if not res else f"; noise spectrum over {res['bands']} bands: Nero's residual less the analyzer's dither {res['median_ratio_db']} dB (median), correlation {res['correlation']}"))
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
