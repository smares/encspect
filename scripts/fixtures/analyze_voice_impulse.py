#!/usr/bin/env python3
"""Analysis of the WMA Voice probes of rounds 3 and 4 (make_voice_probes.py; docs/design/wma-voice-decoding-microsoft.md, "Round 3: impulse probes" and "Round 4: clean sweeps").

Microsoft's samples come from an archive of the runs' decoded output (an .npz of 16-bit integers, key "<run>/<stream>" with run r1 to r4; kept in the project's private notes, SHA-256
in the document), the known stages from ffmpeg's decode of the same stream with the postfilter flag off (a stream with the flag on is read through its off twin). Written for
ffmpeg 6.1.1 (the version of the document's figures) and numpy; not for the Windows runner. Every figure the two sections state is printed by one of these commands:

    analyze_voice_impulse.py <archive.npz> equality              # fields that change nothing, with the share of unclipped samples
    analyze_voice_impulse.py <archive.npz> filter                # the filter of a hardcoded stream, with the postfilter flag off and on, and the fade-in
    analyze_voice_impulse.py <archive.npz> round4 [--work DIR]   # the distinct LSP sets of round 4, the taps, the table fit and the impulse frames
"""

import argparse
import math
import pathlib
import pickle
import subprocess
import sys
import tempfile

import numpy as np

import make_voice_probes as mvp
import voice_lsp

HALF = 80
TAPS = 47  # the length of the fit, not a property of Microsoft's decoder
CLIP = 32767
ROUNDS = {"r3": mvp.round_three, "r4": mvp.round_four}
_cache = {}


class Archive:
    def __init__(self, path):
        self.z = np.load(path)

    def microsoft(self, run, name):
        return self.z[f"{run}/{name}"].astype(np.float64)


def off_twin(name):
    """The stream with the postfilter flag off whose excitation and LSPs are the stream's own (the type streams of round 3 share one excitation per type)."""
    if name.startswith("r3-type-"):
        return name[:len("r3-type-00-")] + "dn00-off"
    return name[:-3] + "off" if name.endswith("-on") else name


def ffmpeg_samples(run, name):
    """ffmpeg's decode of the stream's off twin, in units of 1/32,768."""
    twin = off_twin(name)
    if (run, twin) not in _cache:
        ROUNDS[run]()
        with tempfile.TemporaryDirectory() as d:
            path = pathlib.Path(d) / "x.asf"
            path.write_bytes(mvp.build(twin))
            done = subprocess.run(["ffmpeg", "-v", "quiet", "-i", str(path), "-f", "f32le", "-ar", "8000", "-"], capture_output=True, check=False)
        _cache[(run, twin)] = np.frombuffer(done.stdout, dtype="<f4").astype(np.float64) * 32768
    return _cache[(run, twin)]


def sdr(ref, test):
    n = min(len(ref), len(test))
    ref, test = ref[:n], test[:n]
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


def regressors(x, mu, c_len, index):
    n = len(x)
    return np.stack([mu[index] * np.concatenate([np.zeros(j), x[:n - j]])[index] for j in range(c_len)], axis=1)


def fit_filter(x, y, taps=TAPS, start=480, iterations=6):
    """The filter c of y = mu * (c * x) (mu from gain_series, c scaled to norm 2) and the signal-to-difference ratio, fitted by alternating least squares on samples from start."""
    n = min(len(x), len(y))
    x, y = x[:n], y[:n]
    index = np.arange(start, n)
    c = np.zeros(taps)
    c[0] = 1
    for _ in range(iterations + 1):
        mu = gain_series(x, np.convolve(x, c)[:n])
        c, *_ = np.linalg.lstsq(regressors(x, mu, taps, index), y[index], rcond=None)
        c = c / np.linalg.norm(c) * 2
    mu = gain_series(x, np.convolve(x, c)[:n])
    return c, sdr(y[index], regressors(x, mu, taps, index) @ c)


def apply_filter(x, c):
    full = np.convolve(x, c)[:len(x)]
    return gain_series(x, full) * full


def fir_fit(x, y, taps=32, start=1920, limit=30000):
    """A plain FIR fit y = h * x on the samples from start where nothing in the window reaches limit; returns h and the ratio."""
    n = np.arange(start, min(len(x), len(y)))
    X = np.stack([x[n - j] for j in range(taps)], axis=1)
    ok = (np.abs(X).max(axis=1) < limit) & (np.abs(y[n]) < limit)
    h, *_ = np.linalg.lstsq(X[ok], y[n][ok], rcond=None)
    return h, sdr(y[n][ok], X[ok] @ h)


def equality(archive):
    for t in (1, 3, 5, 7, 9, 12, 16):
        base = f"r3-type-{t:02d}-"
        ref = archive.microsoft("r3", base + "dn05-on")
        clipped = float(np.mean(np.abs(ref) >= CLIP))
        strengths_on = max(float(np.abs(archive.microsoft("r3", base + f"dn{s:02d}-on") - ref).max()) for s in range(16))
        dc = max(float(np.abs(archive.microsoft("r3", base + f"dc{d:02d}-on") - ref).max()) for d in (0, 8, 9, 16, 31))
        tilt_on = float(np.abs(archive.microsoft("r3", base + "tilt-on") - ref).max())
        off = archive.microsoft("r3", base + "dn05-off")
        strengths_off = max(float(np.abs(archive.microsoft("r3", base + f"dn{s:02d}-off") - off).max()) for s in (0, 12, 15))
        tilt_off = float(np.abs(archive.microsoft("r3", base + "tilt-off") - off).max())
        print(f"type {t:2}: clipped samples {100 * clipped:5.1f}%; largest difference in LSB: strengths 0-15 on {strengths_on:g}, DC levels {dc:g}, tilt on {tilt_on:g}, "
              f"strengths 0/12/15 off {strengths_off:g}, tilt off {tilt_off:g}")


def filter_report(archive, stream="r3-type-01-dn00-off"):
    x, y = ffmpeg_samples("r3", stream), archive.microsoft("r3", stream)
    h, ratio = fir_fit(x, y)
    print(f"{stream}: FIR of 32 taps {ratio:.1f} dB, h = {np.round(h[:6], 3).tolist()}")
    c, ratio = fit_filter(x, y)
    print(f"  mu * (c * x), c of {TAPS} taps: {ratio:.1f} dB; c = {np.round(c[:12], 3).tolist()}, taps from the 17th on at most {np.abs(c[16:]).max():.3f}")
    print(f"  largest zero radius of the first 16 taps {np.abs(np.roots(c[:16])).max():.2f}")
    bins = np.abs(np.fft.rfft(c, 128))
    print(f"  |C| at the bins 0, 20, 42 and 54-64 of 64: {bins[0]:.2f} {bins[20]:.2f} {bins[42]:.2f} {bins[54:65].mean():.2f}")
    on = archive.microsoft("r3", "r3-type-01-dn05-on")
    c_on, ratio_on = fit_filter(x, on)
    print(f"  postfilter flag on (dn05): the same fit {ratio_on:.1f} dB, first taps {np.round(c_on[:4], 3).tolist()}; the model with the flag-off c: {sdr(on[480:], apply_filter(x, c)[480:]):.1f} dB")
    print("  RMS of flag on over flag off per frame, first 6: " + " ".join(f"{np.sqrt(np.mean(on[i:i + 160] ** 2)) / np.sqrt(np.mean(y[i:i + 160] ** 2)):.3f}" for i in range(0, 960, 160)))
    on_off = sdr(y[480:], on[480:])
    print(f"  flag on against flag off from sample 480: {on_off:.1f} dB")
    name = "r3-impulse-b1-p0-v0-off"
    xi, yi = ffmpeg_samples("r3", name), archive.microsoft("r3", name)
    ratio_first = [yi[n] / xi[n] for n in range(6)]
    print(f"  fade-in, {name}, y over x at samples 0 to 5: {np.round(ratio_first, 3).tolist()}; 1 - 0.99^(n+1): {np.round([1 - 0.99 ** (n + 1) for n in range(6)], 3).tolist()}")


def stage_sets():
    """The streams of round 4 by their stage indexes: {name: (stages, base, k or None)}."""
    mvp.round_four()
    sets = {}
    for b, lsps in mvp.IMPULSE_BASES.items():
        sets[f"r4-base-{b}-off"] = (tuple(lsps), b, None)
    for b, lsps in mvp.SWEEP_BASES.items():
        for k in range(10):
            for n, offset in enumerate(mvp.SWEEP_OFFSETS):
                sets[f"r4-sweep-{b}-{k}-{n}-off"] = (tuple(mvp.sweep_stages(lsps, k, offset)), b, k)
    return sets


def inverse_log_power(a, tilt=0.0):
    """The 65 log10 powers of the (optionally tilted) inverse filter 1 + sum a z^-k over a 128-point DFT; bin 64 from bin 32 as in the 6.1.1 reading is not used here."""
    n = len(a)
    t = np.zeros(128)
    t[0] = 1
    t[1:n + 1] = a
    if tilt:
        num = a[0] + sum(a[k] * a[k + 1] for k in range(n - 1))
        tau = tilt * num / (1 + sum(v * v for v in a))
        for k in range(n + 1, 0, -1):
            t[k] -= tau * t[k - 1]
    T = np.fft.fft(t)
    return np.array([math.log10(max(T[k].real ** 2 if k in (0, 64) else abs(T[k]) ** 2, 1e-30)) for k in range(65)])


def table_index(lg):
    mx, mn = max(-15, lg.max()), min(15, lg.min())
    rho = max(mx - mn, 1e-30)
    return np.array([min(max(0, int(round((mx - v) * 64 / rho - 1))), 63) for v in lg]), rho


def minimum_phase(magnitude65):
    mag = np.concatenate([magnitude65, magnitude65[-2:0:-1]])
    cep = np.fft.ifft(np.log(mag)).real
    w = np.zeros(128)
    w[0] = 1
    w[1:64] = 2
    w[64] = 1
    return np.fft.ifft(np.exp(np.fft.fft(cep * w))).real[:TAPS]


def round4(archive, work):
    work.mkdir(parents=True, exist_ok=True)
    sets = stage_sets()
    firsts = {}
    for name, (stages, _, _) in sets.items():
        firsts.setdefault(stages, name)
    names = sorted(firsts.values())
    lsp = {n: np.array(voice_lsp.dequantize(sets[n][0])) for n in names}
    base_names = {b: f"r4-base-{b}-off" for b in mvp.IMPULSE_BASES}
    sweeps = [n for n in sets if "sweep" in n]
    same = {b: sum(1 for n in sweeps if sets[n][1] == b and sets[n][0] == sets[base_names[b]][0]) for b in mvp.SWEEP_BASES}
    print(f"{len(sets)} streams (4 bases, {len(sweeps)} sweeps) with {len(names)} distinct stage sets; sweeps equal to their base set: {same}")
    moves, own = [], []
    for n in sweeps:
        stages, b, k = sets[n]
        if stages != sets[base_names[b]][0]:
            d = np.array(voice_lsp.dequantize(stages)) - np.array(voice_lsp.dequantize(sets[base_names[b]][0]))
            others = np.delete(np.abs(d), k)
            moves.append((others.max(), abs(d[k])))
    print(f"where a sweep differs from its base: the other 9 LSPs move by up to {max(m[0] for m in moves):.3f} rad, LSP k by {min(m[1] for m in moves):.3f} to {max(m[1] for m in moves):.3f} rad ({len(moves)} streams)")
    cache = work / "round4-fits.pkl"
    fits = pickle.load(open(cache, "rb")) if cache.exists() else {}
    for n in names:
        if n not in fits:
            x, y = ffmpeg_samples("r4", n), archive.microsoft("r4", n)
            c, ratio = fit_filter(x, y)
            fits[n] = (c, ratio, sdr(y[480:], x[480:]))
            pickle.dump(fits, open(cache, "wb"))
    C = np.array([fits[n][0] for n in names])
    ratios = np.array([fits[n][1] for n in names])
    raw = np.array([fits[n][2] for n in names])
    print(f"the model mu * (c * x) with each set's own c: {ratios.min():.1f} to {ratios.max():.1f} dB, median {np.median(ratios):.1f}; unfiltered: {raw.min():.1f} to {raw.max():.1f}, median {np.median(raw):.1f}")
    mean = C.mean(axis=0)
    fixed = []
    for n, c in zip(names, C):
        x, y = ffmpeg_samples("r4", n), archive.microsoft("r4", n)
        fixed.append(sdr(y[480:], apply_filter(x, mean)[480:]))
    fixed = np.array(fixed)
    to_mean = np.array([sdr(c, mean) for c in C])
    print(f"one fixed c (the mean over the distinct sets): c is {to_mean.min():.1f} to {to_mean.max():.1f} dB from each set's c; output {fixed.min():.1f} to {fixed.max():.1f} dB, median {np.median(fixed):.1f}; "
          f"worse than no filter on {int(np.sum(fixed < raw))} of {len(names)} sets")
    first = {b: np.round(fits[base_names[b]][0][:4], 3).tolist() for b in mvp.IMPULSE_BASES}
    print(f"first four taps of the bases: {first}")
    pairs = []
    for n in names:
        stages, b, k = sets[n]
        if k is not None:
            pairs.append((np.abs(lsp[n] - lsp[base_names[b]]).max(), sdr(fits[base_names[b]][0], fits[n][0])))
    close = [p for p in pairs if p[0] <= 0.1]
    print(f"a set that differs from its base by at most 0.1 rad in every LSP ({len(close)} sets, differences {min(p[0] for p in close):.3f} to {max(p[0] for p in close):.3f}): c is {min(p[1] for p in close):.1f} to {max(p[1] for p in close):.1f} dB from the base's")
    print(f"largest zero radius of the first 16 taps over the distinct sets: {max(np.abs(np.roots(c[:16])).max() for c in C):.2f}")

    table = voice_lsp._table("DenoisePower")
    rows = np.array(table).reshape(-1, 64)
    magnitude = {n: np.abs(np.fft.rfft(fits[n][0], 128)) for n in names}
    lpc = {n: np.array(voice_lsp.lpc(lsp[n]))[1:] for n in names}

    def features(n, tilt=0.0):
        lg = inverse_log_power(lpc[n], tilt)
        idx, rho = table_index(lg)
        return idx, rho

    def row_residual(n, s, kappa, tilt=0.0):
        idx, rho = features(n, tilt)
        r = np.log10(np.maximum(magnitude[n], 1e-6)) - rho * kappa * rows[s][idx]
        return float(np.sqrt(np.mean((r - r.mean()) ** 2)))

    best = sorted((np.mean([row_residual(n, s, k, t) for n in names[::3]]), s, kn, t) for s in range(12) for k, kn in ((5 / 13, "5/13"), (5 / 14.7, "5/14.7")) for t in (0.0, 0.35, 0.7))
    print(f"power table row against log10 |C| (offset free per set), the five best (residual rms in log10, row, kappa, tilt factor): {[(round(b[0], 4), b[1], b[2], b[3]) for b in best[:5]]}; row 5, kappa 5/13, tilt 0: "
          f"{np.mean([row_residual(n, 5, 5 / 13) for n in names[::3]]):.4f}")
    rows_x, ys, rhos = [], [], []
    for j, n in enumerate(names):
        idx, rho = features(n)
        obs = np.log10(np.maximum(magnitude[n], 1e-6))
        for k in range(65):
            r = np.zeros(64 + len(names))
            r[idx[k]] = rho
            r[64 + j] = 1
            rows_x.append(r)
            ys.append(obs[k])
        rhos.append(rho)
    X, y = np.array(rows_x), np.array(ys)
    w, *_ = np.linalg.lstsq(X, y, rcond=None)
    resid = y - X @ w
    per_set = np.sqrt(np.mean(resid.reshape(len(names), 65) ** 2, axis=1))
    print(f"a free 64-value table: residual rms {np.sqrt(np.mean(resid ** 2)):.4f} (log10), correlation of the per-set residual with rho {np.corrcoef(per_set, rhos)[0, 1]:.2f}, rho {min(rhos):.2f} to {max(rhos):.2f}")
    W = w[:64]
    train = [n for i, n in enumerate(names) if i % 5]
    held = [n for i, n in enumerate(names) if i % 5 == 0]
    rows_t, ys_t = [], []
    for j, n in enumerate(train):
        idx, rho = features(n)
        obs = np.log10(np.maximum(magnitude[n], 1e-6))
        for k in range(65):
            r = np.zeros(64 + len(train))
            r[idx[k]] = rho
            r[64 + j] = 1
            rows_t.append(r)
            ys_t.append(obs[k])
    wt, *_ = np.linalg.lstsq(np.array(rows_t), np.array(ys_t), rcond=None)
    Wt = wt[:64]

    def model_c(n):
        idx, rho = features(n)
        c = minimum_phase(10 ** (rho * Wt[idx]))
        return c / np.linalg.norm(c) * 2

    c_ratio = np.array([sdr(fits[n][0], model_c(n)) for n in held])
    out_ratio = np.array([sdr(archive.microsoft("r4", n)[480:], apply_filter(ffmpeg_samples("r4", n), model_c(n))[480:]) for n in held])
    print(f"table fitted on {len(train)} distinct sets, {len(held)} held out: c from the table's minimum-phase filter {c_ratio.min():.1f} to {c_ratio.max():.1f} dB, median {np.median(c_ratio):.1f}; "
          f"the output with it {out_ratio.min():.1f} to {out_ratio.max():.1f} dB, median {np.median(out_ratio):.1f}")

    for b in mvp.IMPULSE_BASES:
        cb = fits[base_names[b]][0]
        for v in range(3):
            name = f"r4-impulse-{b}-v{v}-off"
            x, y = ffmpeg_samples("r4", name), archive.microsoft("r4", name)
            s = np.arange(1440, 1600)
            mu = gain_series(x, np.convolve(x, cb)[:len(x)])
            X16 = np.stack([mu[s] * x[s - j] for j in range(16)], axis=1)
            c16, *_ = np.linalg.lstsq(X16, y[s], rcond=None)
            silence = sdr(y[1600:1760], x[1600:1760])
            level = float(np.sqrt(np.mean(x[1600:1760] ** 2)))
            print(f"{name}: the base set's c on the pulse frame {sdr(y[s], apply_filter(x, cb)[s]):.1f} dB, a 16-tap c fitted on the frame {sdr(y[s], X16 @ c16):.1f} dB; the first silence frame after it (RMS {level:.1f} LSB in ffmpeg's decode) against ffmpeg {silence:.1f} dB")


def levels(archive):
    """Peak and RMS of ffmpeg's decode, the largest absolute value of Microsoft's samples, and the rounding limit of a fit: 20 log10(RMS / (1/sqrt(12)))."""
    limit = lambda rms: 20 * np.log10(rms / np.sqrt(1 / 12))
    x = ffmpeg_samples("r3", "r3-type-01-dn00-off")
    rms = float(np.sqrt(np.mean(x ** 2)))
    print(f"r3-type-01-dn00-off: ffmpeg RMS {rms:.0f}, rounding limit {limit(rms):.1f} dB")
    names = sorted(k.split("/", 1)[1] for k in archive.z.files if k.startswith("r4/"))
    offs = [n for n in names if n.endswith("-off")]
    peaks = {n: float(np.abs(ffmpeg_samples("r4", n)).max()) for n in offs}
    sweeps = [n for n in offs if "sweep" in n]
    rms_sweeps = {n: float(np.sqrt(np.mean(ffmpeg_samples("r4", n) ** 2))) for n in sweeps}
    print(f"round 4 off streams ({len(offs)}): ffmpeg peak up to {max(peaks.values()):.1f}; sweeps' ffmpeg RMS from {min(rms_sweeps.values()):.1f} to {max(rms_sweeps.values()):.1f}")
    print(f"round 4, Microsoft's largest absolute sample over all {len(names)} streams: {max(float(np.abs(archive.microsoft('r4', n)).max()) for n in names):.0f}")
    r = [float(np.sqrt(np.mean(ffmpeg_samples("r4", n)[1600:1760] ** 2))) for n in offs if "impulse" in n]
    print(f"round 4 impulse streams ({len(r)}): first silence frame's ffmpeg RMS {min(r):.1f} to {max(r):.1f}")


def main():
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("archive")
    ap.add_argument("command", choices=["equality", "filter", "round4", "levels"])
    ap.add_argument("--work", type=pathlib.Path, default=pathlib.Path(tempfile.gettempdir()) / "voice-impulse")
    args = ap.parse_args()
    archive = Archive(args.archive)
    if args.command == "equality":
        equality(archive)
    elif args.command == "filter":
        filter_report(archive)
    elif args.command == "levels":
        levels(archive)
    else:
        round4(archive, args.work)
    return 0


if __name__ == "__main__":
    sys.exit(main())
