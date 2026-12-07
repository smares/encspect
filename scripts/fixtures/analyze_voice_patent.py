#!/usr/bin/env python3
"""Round 5 of the WMA Voice investigation: the postfilter of US 6,941,263 B2 (voice_patent.py) against Microsoft's output
(docs/design/wma-voice-decoding-microsoft.md, "Round 5: the patent's postfilter"). Needs ffmpeg 6.1.1 and numpy; never runs on the Windows runner.
The archive is that of analyze_voice_impulse.py (SHA-256 in the document). Every figure of the section is printed by:

    analyze_voice_patent.py <archive.npz> round5 [--work DIR]

The 82 distinct LSP sets of round 4 are the ones analyze_voice_impulse.py round4 counts; the training sets are those whose index in the sorted list of
their stream names is not a multiple of 5 and the 17 held-out sets those that are (the split of round 4's table fit). A fit is global: one parameter set for all
sets, chosen on the training sets only.
"""

import argparse
import itertools
import pathlib
import pickle
import sys
import tempfile

import numpy as np

import analyze_voice_impulse as avi
import make_voice_probes as mvp
import voice_lsp
import voice_patent as vp

TAPS = avi.TAPS
START = 480


def gain_series(x, filtered):
    """avi.gain_series without the per-sample loop (the recursion mu = 0.99 mu + g solved within each half of 80)."""
    n = len(x) // avi.HALF * avi.HALF
    sx = np.abs(x[:n]).reshape(-1, avi.HALF).sum(axis=1)
    sy = np.abs(filtered[:n]).reshape(-1, avi.HALF).sum(axis=1)
    g = np.divide(0.01 * sx, sy, out=np.zeros_like(sx), where=sy != 0)
    p = 0.99 ** np.arange(1, avi.HALF + 1)
    mu = np.zeros(len(x))
    m = 0.0
    for h in range(len(g)):
        seg = p * m + g[h] * (1 - p) / 0.01
        mu[h * avi.HALF:(h + 1) * avi.HALF] = seg
        m = seg[-1]
    return mu


def run(x, taps):
    """Microsoft-model output of the stream x: the filter, then the half-frame gain control."""
    full = np.convolve(x, taps)[:len(x)]
    return gain_series(x, full) * full


def norm2(c):
    return c / np.linalg.norm(c) * 2


def model_taps(a, **kw):
    return np.array(vp.patent_filter(list(a), **kw))


def tap_sdr(fit, taps):
    n = len(fit)
    return avi.sdr(fit, norm2(taps[:n]))


def sets_and_fits(archive, work):
    work.mkdir(parents=True, exist_ok=True)
    sets = avi.stage_sets()
    firsts = {}
    for name, (stages, _, _) in sets.items():
        firsts.setdefault(stages, name)
    names = sorted(firsts.values())
    cache = work / "round4-fits.pkl"
    fits = pickle.loads(cache.read_bytes()) if cache.exists() else {}
    for n in names:
        if n not in fits:
            x, y = avi.ffmpeg_samples("r4", n), archive.microsoft("r4", n)
            c, ratio = avi.fit_filter(x, y)
            fits[n] = (c, ratio, avi.sdr(y[START:], x[START:]))
            cache.write_bytes(pickle.dumps(fits))
    return sets, names, fits


class Eval:
    def __init__(self, archive, sets, names, fits):
        self.names = names
        self.fits = fits
        self.a = {n: tuple(voice_lsp.lpc(voice_lsp.dequantize(sets[n][0]))[1:]) for n in names}
        self.x = {n: avi.ffmpeg_samples("r4", n) for n in names}
        self.y = {n: archive.microsoft("r4", n) for n in names}
        self.train = [n for i, n in enumerate(names) if i % 5]
        self.held = [n for i, n in enumerate(names) if i % 5 == 0]

    def taps(self, subset, **kw):
        return np.array([tap_sdr(self.fits[n][0], model_taps(self.a[n], **kw)) for n in subset])

    def output(self, subset, **kw):
        return np.array([avi.sdr(self.y[n][START:], run(self.x[n], model_taps(self.a[n], **kw))[START:]) for n in subset])


def search(ev, subset, sign, free, fixed=None, objective="taps"):
    """Grid search, then coordinate refinement with shrinking steps, of the mean tap agreement (objective "taps") or the mean output signal-to-difference
    ratio (objective "output") over subset: free is {name: grid}, fixed {name: value} replaces the patent's own value of a parameter that stays."""
    best = {**dict(gamma=vp.GAMMA, c=vp.C_UNVOICED, tilt=vp.TILT, offset=vp.OFFSET, width=vp.WIDTH, sign=sign), **(fixed or {})}
    measure = ev.taps if objective == "taps" else ev.output
    score = lambda p: float(np.mean(measure(subset, **p)))
    # a coarse grid over the free parameters first, then refinement around the best
    keys = list(free)
    top = None
    for values in itertools.product(*[free[k] for k in keys]):
        p = {**best, **dict(zip(keys, values))}
        s = score(p)
        if top is None or s > top[0]:
            top = (s, p)
    s, best = top
    step = {k: (free[k][1] - free[k][0]) / 2 for k in keys}
    for _ in range(6):
        for k in keys:
            for d in (-step[k], step[k]):
                p = {**best, k: best[k] + d}
                if p.get("gamma", 1) <= 0 or p.get("c", 1) <= 0 or p.get("width", 1) <= 0:
                    continue
                t = score(p)
                if t > s:
                    s, best = t, p
        step = {k: v / 2 for k, v in step.items()}
    return best, s


def describe(ev, title, subset_name, subset, **kw):
    t = ev.taps(subset, **kw)
    o = ev.output(subset, **kw)
    print(f"{title}, {subset_name} ({len(subset)} sets): taps {t.min():.1f} to {t.max():.1f} dB, median {np.median(t):.1f}; output {o.min():.1f} to {o.max():.1f} dB, median {np.median(o):.1f}")
    return t, o


def round5(archive, work):
    sets, names, fits = sets_and_fits(archive, work)
    ev = Eval(archive, sets, names, fits)
    own = np.array([fits[n][1] for n in names])
    raw = np.array([fits[n][2] for n in names])
    print(f"{len(names)} distinct sets, {len(ev.train)} training and {len(ev.held)} held out; each set's own c: output median {np.median(own):.1f} dB; no filter: median {np.median(raw):.1f} dB")
    x0 = ev.x[names[0]]
    check = avi.sdr(avi.apply_filter(x0, fits[names[0]][0])[START:], run(x0, fits[names[0]][0])[START:])
    print(f"the vectorized gain control against avi.apply_filter: {check:.0f} dB")
    print("-- the patent's own values (gamma 0.25, tilt 0.7, 0.1 to 1.1, 49 taps)")
    for cc in (vp.C_UNVOICED, vp.C_VOICED):
        for sign in (1, -1):
            describe(ev, f"c {cc}, phase sign {sign:+d}", "all", names, c=cc, sign=sign)
    print("-- global fit of gamma and c on the training sets (tap agreement), minimum phase")
    p, s = search(ev, ev.train, 1, {"gamma": [0.02, 0.05, 0.1, 0.2, 0.35, 0.5, 1.0, 2.0, 4.0], "c": [0.6, 1.0, 1.3, 1.47, 2.0, 3.0, 4.5, 6.0]})
    print(f"gamma {p['gamma']:.3f}, c {p['c']:.3f}: training mean tap agreement {s:.1f} dB")
    describe(ev, "fitted gamma, c", "training", ev.train, **p)
    th, oh = describe(ev, "fitted gamma, c", "held out", ev.held, **p)
    print("-- gamma fixed at 0.25, c fitted")
    p1, s1 = search(ev, ev.train, 1, {"c": [0.6, 1.0, 1.3, 1.47, 2.0, 3.0, 4.5, 6.0, 9.0]})
    print(f"c {p1['c']:.3f} (gamma {p1['gamma']}): training mean tap agreement {s1:.1f} dB")
    describe(ev, "gamma 0.25, fitted c", "held out", ev.held, **p1)
    print("-- adding the tilt factor and the normalization (offset, width) as parameters")
    p2, s2 = search(ev, ev.train, 1, {"gamma": [0.05, 0.25, 1.0], "c": [1.0, 1.5, 3.0], "tilt": [0.0, 0.35, 0.7], "offset": [0.0, 0.1, 0.5], "width": [0.5, 1.0, 2.0]})
    print(f"gamma {p2['gamma']:.3f}, c {p2['c']:.3f}, tilt {p2['tilt']:.3f}, offset {p2['offset']:.3f}, width {p2['width']:.3f}: training mean tap agreement {s2:.1f} dB")
    describe(ev, "all five fitted", "training", ev.train, **p2)
    t2, o2 = describe(ev, "all five fitted", "held out", ev.held, **p2)
    print("-- the first four taps (norm 2) of the four bases: fit, patent defaults (c 1.3), five-parameter fit")
    for b in mvp.IMPULSE_BASES:
        n = f"r4-base-{b}-off"
        print(f"{b}: fit {np.round(fits[n][0][:4], 3).tolist()}; patent {np.round(norm2(model_taps(ev.a[n])[:TAPS])[:4], 3).tolist()}; fitted {np.round(norm2(model_taps(ev.a[n], **p2)[:TAPS])[:4], 3).tolist()}")
    print("-- per-stream tap agreement of the held-out sets with the five-parameter fit, dB: " + " ".join(f"{v:.1f}" for v in t2))
    print("-- the pulse frame (type 3, samples 1440 to 1600) of the impulse streams, base c fitted vs patent filter (c 1.3 and 1.47, gamma 0.25 and fitted)")
    for pname, kw in (("patent c 1.3", dict(c=1.3)), ("patent c 1.47", dict(c=1.47)), ("fitted", p2)):
        res = []
        for b in mvp.IMPULSE_BASES:
            n = f"r4-base-{b}-off"
            taps = model_taps(ev.a[n], **kw)
            for v in range(3):
                name = f"r4-impulse-{b}-v{v}-off"
                x, y = avi.ffmpeg_samples("r4", name), archive.microsoft("r4", name)
                s = np.arange(1440, 1600)
                res.append(avi.sdr(y[s], run(x, taps)[s]))
        print(f"{pname}: pulse frame of the 12 impulse streams {min(res):.1f} to {max(res):.1f} dB, median {np.median(res):.1f}; " + " ".join(f"{v:.1f}" for v in res))
    base = []
    for b in mvp.IMPULSE_BASES:
        cb = fits[f"r4-base-{b}-off"][0]
        for v in range(3):
            name = f"r4-impulse-{b}-v{v}-off"
            x, y = avi.ffmpeg_samples("r4", name), archive.microsoft("r4", name)
            s = np.arange(1440, 1600)
            base.append(avi.sdr(y[s], run(x, cb)[s]))
    print(f"the base set's own fitted c (round 4's figure): {min(base):.1f} to {max(base):.1f} dB, median {np.median(base):.1f}")
    print("-- the same forms fitted on the output (mean output signal-to-difference ratio of the training sets), scored on the held-out sets")
    print(f"for small gamma only gamma / c matters; the tap-objective fit above has gamma / c = {p['gamma'] / p['c']:.3f}")
    gammas = [0.03, 0.049, 0.1, 0.25]
    cases = (
        ("gamma and c", {}, {"gamma": gammas, "c": [0.5, 0.75, 1.0, 1.25, 1.5, 2.0, 3.0, 4.5, 6.0]}),
        ("c alone at gamma 0.03 (the ratio gamma / c)", {"gamma": 0.03}, {"c": [0.3, 0.5, 0.75, 1.0, 1.5, 2.0]}),
        ("c alone at gamma 0.03, tilt 0", {"gamma": 0.03, "tilt": 0.0}, {"c": [0.3, 0.5, 0.75, 1.0, 1.5, 2.0]}),
        ("c, tilt, offset and width at gamma 0.03", {"gamma": 0.03}, {"c": [0.5, 0.75, 1.0], "tilt": [0.0, 0.35], "offset": [0.1, 0.3], "width": [1.0, 1.5]}),
    )
    for title, fixed, free in cases:
        q, mean_out = search(ev, ev.train, 1, free, fixed, "output")
        shown = ", ".join(f"{k} {q[k]:.3f}" for k in ("gamma", "c", "tilt", "offset", "width"))
        print(f"{title}: {shown} (gamma / c {q['gamma'] / q['c']:.3f}); training mean output {mean_out:.1f} dB")
        describe(ev, "  output objective", "training", ev.train, **q)
        describe(ev, "  output objective", "held out", ev.held, **q)


def main():
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("archive")
    ap.add_argument("command", choices=["round5"])
    ap.add_argument("--work", type=pathlib.Path, default=pathlib.Path(tempfile.gettempdir()) / "voice-impulse")
    args = ap.parse_args()
    round5(avi.Archive(args.archive), args.work)
    return 0


if __name__ == "__main__":
    sys.exit(main())
