#!/usr/bin/env python3
"""Analysis of the round 3 probes (make_voice_probes.py round 3; docs/design/wma-voice-decoding-microsoft.md, "Round 3: impulse probes").

Microsoft's samples (the runner's .f32 files) against ffmpeg's decode of the same stream with the postfilter flag off (the known stages: LSPs, excitation,
synthesis). Two things are computed:
  - the equality of Microsoft's samples between streams that differ only in the denoise strength, the DC level or the tilt flag;
  - for a stream that sounds in every frame, the filter that Microsoft applies after the synthesis, fitted as the model of the document:
    per half frame of 80 samples y = mu * (c * x), mu = 0.99 mu + g per sample with g = 0.01 sum|x| / sum|c * x| over the half, c of 47 taps with sum c^2 = 4.

    analyze_voice_impulse.py <probe folder> <Microsoft folder of .f32> [--stream NAME]

Needs numpy and ffmpeg (not for the Windows runner).
"""

import argparse
import pathlib
import subprocess
import sys

import numpy as np

HALF = 80


def ffmpeg_samples(path):
    done = subprocess.run(["ffmpeg", "-v", "quiet", "-i", str(path), "-f", "f32le", "-ar", "8000", "-"], capture_output=True, check=False)
    return np.frombuffer(done.stdout, dtype="<f4").astype(np.float64) * 32768


def microsoft_samples(folder, name):
    return np.fromfile(pathlib.Path(folder) / f"{name}.asf.f32", dtype="<f4").astype(np.float64) * 32768


def sdr(ref, test):
    noise = float(np.sum((ref - test) ** 2))
    return 999.0 if noise == 0 else 10 * np.log10(float(np.sum(ref ** 2)) / noise)


def gain_series(x, filtered):
    """mu per sample: mu = 0.99 mu + g, g = 0.01 sum|x| / sum|filtered| per half of 80 samples (mu starts at 0)."""
    mu = np.zeros(len(x))
    m = 0.0
    for h in range(len(x) // HALF):
        sx = np.abs(x[h * HALF:(h + 1) * HALF]).sum()
        sy = np.abs(filtered[h * HALF:(h + 1) * HALF]).sum()
        g = 0.0 if sy == 0 else 0.01 * sx / sy
        for i in range(HALF):
            m = 0.99 * m + g
            mu[h * HALF + i] = m
    return mu


def fit_filter(x, y, taps=47, start=480, iterations=8):
    """The taps c (norm 2) and the signal-to-difference ratio of y against mu * (c * x), by alternating the least-squares fit of c with the gain series."""
    n = len(x)
    c = np.zeros(taps)
    c[0] = 1
    index = np.arange(start, n)
    for _ in range(iterations + 1):
        mu = gain_series(x, np.convolve(x, c)[:n])
        X = np.stack([mu[index] * np.concatenate([np.zeros(j), x[:n - j]])[index] for j in range(taps)], axis=1)
        c, *_ = np.linalg.lstsq(X, y[index], rcond=None)
        c = c / np.linalg.norm(c) * 2
    mu = gain_series(x, np.convolve(x, c)[:n])
    X = np.stack([mu[index] * np.concatenate([np.zeros(j), x[:n - j]])[index] for j in range(taps)], axis=1)
    return c, sdr(y[index], X @ c)


def round_four(probes, ms, step):
    """The filter c of every step-th stream of round 4 (r4-base-* and r4-sweep-*, postfilter off), and how well one fixed c (their mean) does against each stream's own."""
    names = sorted(p.stem for p in pathlib.Path(probes).glob("r4-*-off.asf") if "impulse" not in p.stem)[::step]
    fits = {}
    for n in names:
        x = ffmpeg_samples(pathlib.Path(probes) / f"{n}.asf")
        y = microsoft_samples(ms, n)
        fits[n] = (x, y, *fit_filter(x, y, iterations=5))
    mean = np.mean([f[2] for f in fits.values()], axis=0)
    own, fixed, raw = [], [], []
    for x, y, c, ratio in fits.values():
        own.append(ratio)
        raw.append(sdr(y[480:], x[480:]))
        mu = gain_series(x, np.convolve(x, mean)[:len(x)])
        fixed.append(sdr(y[480:], (mu * np.convolve(x, mean)[:len(x)])[480:]))
    print(f"{len(fits)} streams, median signal-to-difference ratio in dB: unfiltered {np.median(raw):.1f}, one fixed c {np.median(fixed):.1f}, each stream's own c {np.median(own):.1f}")


def main():
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("probes")
    ap.add_argument("microsoft")
    ap.add_argument("--stream", default="r3-type-01-dn00-off")
    ap.add_argument("--round4", type=int, metavar="STEP", help="analyze every STEP-th clean stream of round 4 instead")
    args = ap.parse_args()
    probes, ms = pathlib.Path(args.probes), args.microsoft
    if args.round4:
        round_four(probes, ms, args.round4)
        return 0
    for t in (1, 3, 5, 7, 9, 12, 16):
        base = f"r3-type-{t:02d}-"
        ref = microsoft_samples(ms, base + "dn05-on")
        strengths = max(float(np.abs(microsoft_samples(ms, base + f"dn{s:02d}-on") - ref).max()) for s in range(16))
        dc = max(float(np.abs(microsoft_samples(ms, base + f"dc{d:02d}-on") - ref).max()) for d in (0, 8, 9, 16, 31))
        tilt = float(np.abs(microsoft_samples(ms, base + "tilt-on") - ref).max())
        print(f"type {t:2}: largest difference in LSB over strengths 0-15 {strengths:g}, DC levels {dc:g}, tilt flag {tilt:g}")
    x = ffmpeg_samples(probes / f"{args.stream}.asf")
    y = microsoft_samples(ms, args.stream)
    c, ratio = fit_filter(x, y)
    print(f"{args.stream}: mu * (c * x) fits at {ratio:.1f} dB; c = {np.round(c[:16], 3).tolist()}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
