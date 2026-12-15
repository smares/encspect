#!/usr/bin/env python3
"""The filter item of the WMA Voice investigation (docs/design/wma-voice-decoding-microsoft.md, "Round 6: where the difference lies and the pulse frames").
Needs numpy and ffmpeg 6.1.1; never runs on the Windows runner. The archive (Microsoft's samples as int16, keys fx/<fixture> for the six Windows fixtures
and r5/<stream> for round 5's streams; SHA-256 in the document) stays private. Every figure of the section is printed by:

    analyze_voice_filter.py <archive.npz> fixtures --decoded DIR     split by frame type, and the pitch-direction variants
    analyze_voice_filter.py <archive.npz> measure --decoded DIR --cli "dotnet encspect.dll" --work DIR
    analyze_voice_filter.py <archive.npz> round5 --asf DIR --work DIR    (DIR of make_voice_probes.py round 5; --work holds analyze_voice_impulse.py's round4-fits.pkl)
    analyze_voice_filter.py <archive-r6.npz> round6 --asf DIR --work DIR    (DIR of make_voice_probes.py round 6; the pitch postfilter)

DIR of --decoded holds the decoder's PCM per variant, v0 to v5, as tests/Encspect.PcmDump writes it (docs/design/wma-voice-decoding-microsoft.md says how the variants
are made: the branch exp/wma-voice-pitch-direction, ENCSPECT_PITCH_VARIANT). The frame types come from the fixtures' report files.
"""

import argparse
import collections
import glob
import json
import pathlib
import pickle
import subprocess
import sys
import wave

import numpy as np

import analyze_voice_impulse as avi

FIXTURES = pathlib.Path(__file__).resolve().parents[2] / "tests" / "fixtures" / "asf"
FRAME = 160


def sdr(ref, test):
    n = min(len(ref), len(test))
    noise = float(np.sum((ref[:n] - test[:n]) ** 2))
    return 999.0 if noise == 0 else 10 * np.log10(float(np.sum(ref[:n] ** 2)) / noise)


def quantize(x):
    return np.clip(np.rint(x * 32768), -32768, 32767)


def frame_types(name):
    report = json.loads((FIXTURES / f"{name}.report.json").read_text())[0]
    out = []

    def walk(node):
        if node.get("name") == "Frame":
            out.extend(int(c["value"]) for c in node.get("children", []) if c.get("name") == "Frame Type")
        for child in node.get("children") or []:
            walk(child)

    walk(report["root"])
    return out


def decoded(directory, variant, name):
    path = glob.glob(f"{directory}/v{variant}/*-{name}.wma.s0.pcm")[0]
    return quantize(np.fromfile(path, "<f4").astype(np.float64))


def fixture_names(archive):
    return [k[3:] for k in archive.z.files if k.startswith("fx/")]


def fixtures(archive, directory):
    for name in sorted(fixture_names(archive)):
        ms = archive.z["fx/" + name].astype(np.float64)
        types = frame_types(name)
        x0 = decoded(directory, 0, name)
        by = collections.defaultdict(list)
        for i, t in enumerate(types[:len(ms) // FRAME]):
            by[t].append(i)
        parts = []
        for t, idx in sorted(by.items()):
            num = sum(float(np.sum(ms[i * FRAME:(i + 1) * FRAME] ** 2)) for i in idx)
            den = sum(float(np.sum((ms[i * FRAME:(i + 1) * FRAME] - x0[i * FRAME:(i + 1) * FRAME]) ** 2)) for i in idx)
            parts.append(f"t{t}: {10 * np.log10(num / max(den, 1e-9)):.1f} ({len(idx)})")
        print(f"{name}: variants 0 to 5 {[round(float(sdr(ms, decoded(directory, v, name))), 1) for v in range(6)]}; by frame type (frames): {' '.join(parts)}")
        if len(set(sdr(ms, decoded(directory, v, name)) for v in (0, 1))) > 1:
            x1 = decoded(directory, 1, name)
            print("  variant 1 by type: " + " ".join(f"t{t}: {sdr(np.concatenate([ms[i * FRAME:(i + 1) * FRAME] for i in idx]), np.concatenate([x1[i * FRAME:(i + 1) * FRAME] for i in idx])):.1f}" for t, idx in sorted(by.items())))


def write_wav(path, samples, rate):
    with wave.open(str(path), "wb") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(rate)
        w.writeframes(samples.astype("<i2").tobytes())


def measure(archive, directory, cli, work):
    work.mkdir(parents=True, exist_ok=True)
    value = lambda d: d["value"] if isinstance(d, dict) and "value" in d else d

    def figures(path):
        subprocess.run(f"{cli} --json --measure {path} > {path}.json", shell=True, check=True)
        m = json.loads(pathlib.Path(f"{path}.json").read_text())[0]["streams"][0]["measurements"]
        s = m["spectrum"]
        return dict(peak=value(m["levels"]["samplePeak"]), rms=value(m["levels"]["rms"]), lufs=value(m["loudness"]["integratedLoudness"]),
                    lra=value(m["loudness"]["loudnessRange"]), tp=value(m["truePeak"]["maximumTruePeakLevel"]), cutoff=s["cutoff"].get("isFound"),
                    bandwidth=s["bandwidth"].get("reason", s["bandwidth"].get("isFound")), spec=np.array(s["rows"]["combined"]) / 10)

    for name in sorted(fixture_names(archive)):
        rate = 16000 if "16k" in name else 8000
        paths = {"ms": work / f"{name}.ms.wav"}
        write_wav(paths["ms"], archive.z["fx/" + name], rate)
        for v in (0, 1):
            paths[v] = work / f"{name}.v{v}.wav"
            write_wav(paths[v], decoded(directory, v, name), rate)
        ref = figures(paths["ms"])
        print(f"{name}\n  Microsoft: peak {ref['peak']} rms {ref['rms']} loudness {ref['lufs']} range {ref['lra']} true peak {ref['tp']} cutoff found {ref['cutoff']} bandwidth {ref['bandwidth']}")
        for v in (0, 1):
            f = figures(paths[v])
            d = ref["spec"] - f["spec"]
            print(f"  variant {v}: peak {f['peak']} rms {f['rms']} loudness {f['lufs']} range {f['lra']} true peak {f['tp']} cutoff found {f['cutoff']} bandwidth {f['bandwidth']}; "
                  f"spectrum Microsoft minus decoder: mean {d.mean():.2f} dB, rms {np.sqrt(np.mean(d ** 2)):.2f}, largest {np.abs(d).max():.1f}")


def ffmpeg_decode(path):
    done = subprocess.run(["ffmpeg", "-v", "error", "-i", str(path), "-f", "f32le", "-ar", "8000", "-"], capture_output=True, check=True)
    return np.frombuffer(done.stdout, "<f4").astype(np.float64) * 32768


def lag_of(name):
    return 20 + int(name.split("-l")[1][:2])


def round5(archive, asf, work):
    fits = pickle.load(open(work / "round4-fits.pkl", "rb"))
    base = {b: fits[f"r4-base-{b}-off"][0] for b in ("b0", "b1", "b2")}
    names = sorted(k[3:-4] for k in archive.z.files if k.startswith("r5/") and k.endswith("-off"))
    segments = {"lead": (480, 1440), "pulse": (1440, 2240), "tail": (2240, 3040)}
    print("stream: Microsoft off against ffmpeg off, and Microsoft on against off, over the lead-in, the pulse frames and the silence frames (dB)")
    for n in names:
        off, on = archive.z[f"r5/{n}-off"].astype(np.float64), archive.z[f"r5/{n}-on"].astype(np.float64)
        x = ffmpeg_decode(asf / f"{n}-off.asf")
        a = [sdr(off[s:e], x[s:e]) for s, e in segments.values()]
        b = [sdr(off[s:e], on[s:e]) for s, e in segments.values()]
        print(f"  {n}: {' '.join(f'{v:.1f}' for v in a)} | {' '.join(f'{v:.1f}' for v in b)}")
    print("the flag's effect on the pulse frames as a filter from Microsoft's off output to its on output (taps from -lag-4 to 2 lag + 4, samples 1440 to 2300)")
    for n in names:
        if not n.startswith("r5-t3"):
            continue
        off, on = archive.z[f"r5/{n}-off"].astype(np.float64), archive.z[f"r5/{n}-on"].astype(np.float64)
        lag = lag_of(n)
        idx = np.arange(1440, 2300)
        X = np.stack([off[idx - j] for j in range(-lag - 4, 2 * lag + 5)], axis=1)
        h, *_ = np.linalg.lstsq(X, on[idx], rcond=None)
        center = lag + 4
        print(f"  {n}: lag {lag}, fit {sdr(on[idx], X @ h):.1f} dB, tap 0 {h[center]:.3f}, largest tap at the lag or its multiples {max(abs(h[center + k * lag + d]) for k in (-1, 1, 2) for d in (-1, 0, 1) if 0 <= center + k * lag + d < len(h)):.3f}")
    print("Microsoft's off output against the hardcoded frames' model (that set's c, the half-frame gain control) over the pulse frames, from the 20th half frame on (samples 1600 to 2240)")
    for n in names:
        if not n.startswith("r5-t"):
            continue
        b = n.split("-")[-1]
        off = archive.z[f"r5/{n}-off"].astype(np.float64)
        x = ffmpeg_decode(asf / f"{n}-off.asf")
        pred = avi.apply_filter(x, base[b])
        print(f"  {n}: unfiltered {sdr(off[1600:2240], x[1600:2240]):.1f}, model {sdr(off[1600:2240], pred[1600:2240]):.1f}")


def shifted(v, k):
    return np.concatenate([np.zeros(k), v[:-k]]) if k else v


def pitch_filter(f, lag, law, block=80):
    """y = (f + beta f(n - lag)) / (1 + beta) per block of 80 samples, beta = law(g), g the block's pitch gain <f, f_lag> / <f_lag, f_lag> clipped to 0 to 1."""
    out = f.copy()
    past = shifted(f, lag)
    for k in range(len(f) // block):
        i = slice(k * block, (k + 1) * block)
        den = float(np.sum(past[i] ** 2))
        g = 0.0 if den < 1e-9 else min(max(float(np.sum(f[i] * past[i])) / den, 0.0), 1.0)
        beta = law(g)
        out[i] = (f[i] + beta * past[i]) / (1 + beta)
    return out


def round6(archive, asf, work):
    import make_voice_probes as mvp
    fits = pickle.load(open(work / "round4-fits.pkl", "rb"))
    sets = avi.stage_sets()
    first = {}
    for n, (stages, _, _) in sets.items():
        first.setdefault(stages, n)
    distinct = {}
    for lsps in mvp.IMPULSE_BASES.values():
        distinct.setdefault(tuple(lsps), 1)
    for lsps in mvp.SWEEP_BASES.values():
        for k in range(10):
            for n, offset in enumerate(mvp.SWEEP_OFFSETS):
                distinct.setdefault(tuple(mvp.sweep_stages(lsps, k, offset)), 1)
    order = sorted(distinct)
    b1 = fits["r4-base-b1-off"][0]
    streams = [(f"r6-set-{i:02d}", fits[first[st]][0], 30) for i, st in enumerate(order)]
    streams += [(f"r6-lag-{lag:03d}", b1, 20 + lag) for lag in (0, 5, 20, 30, 50, 80, 110)] + [(f"r6-gain-{key}", b1, 30) for key in ("a04", "a06", "a08")]
    laws = {"no pitch filter": lambda g: 0.0, "beta 0.6": lambda g: 0.6, "beta 0.6 (g - 0.1) / 0.9": lambda g: 0.6 * max(0.0, (g - 0.1) / 0.9), "beta 0.6 g": lambda g: 0.6 * g}
    results = {name: [] for name in laws}
    for name, c, lag in streams:
        y = archive.z["r6/" + name].astype(np.float64)
        x = ffmpeg_decode(asf / f"{name}.asf")
        f = np.convolve(x, c)[:len(x)]
        fit = []
        for h in range(21, 34):
            i = np.arange(h * 80, h * 80 + 80)
            past = shifted(f, lag)[i]
            if np.sum(past ** 2) < 1e3:
                continue
            m = np.stack([f[i], past], axis=1)
            coef, *_ = np.linalg.lstsq(m, y[i], rcond=None)
            fit.append((coef[1] / coef[0], sdr(y[i], m @ coef), sdr(y[i], f[i])))
        fit = np.array(fit)
        if name.startswith(("r6-lag", "r6-gain")) or name in ("r6-set-00", "r6-set-40"):
            print(f"{name}: lag {lag}, per-block beta (median) {np.median(fit[:, 0]):.3f}, two-term fit {np.median(fit[:, 1]):.1f} dB, one term {np.median(fit[:, 2]):.1f} dB")
        for law_name, law in laws.items():
            q = pitch_filter(f, lag, law)
            out = avi.gain_series(x, q) * q
            results[law_name].append(sdr(y[1900:3000], out[1900:3000]))
    for law_name, r in results.items():
        r = np.array(r)
        print(f"{law_name}: the {len(order)} LSP sets median {np.median(r[:len(order)]):.1f} dB (lowest {r[:len(order)].min():.1f}); the gains 0.4, 0.6, 0.8 on b1 {np.round(r[-3:], 1).tolist()}")


def main():
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("archive")
    ap.add_argument("command", choices=["fixtures", "measure", "round5", "round6"])
    ap.add_argument("--decoded", type=pathlib.Path)
    ap.add_argument("--asf", type=pathlib.Path)
    ap.add_argument("--cli")
    ap.add_argument("--work", type=pathlib.Path, default=pathlib.Path(".cache/voice-filter-work"))
    args = ap.parse_args()
    archive = avi.Archive(args.archive)
    if args.command == "fixtures":
        fixtures(archive, args.decoded)
    elif args.command == "measure":
        measure(archive, args.decoded, args.cli, args.work)
    elif args.command == "round5":
        round5(archive, args.asf, args.work)
    else:
        round6(archive, args.asf, args.work)
    return 0


if __name__ == "__main__":
    sys.exit(main())
