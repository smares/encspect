#!/usr/bin/env python3
"""Compares the samples of the WMA Voice probes (make_voice_probes.py): the analyzer's (PcmDump), ffmpeg's and, where given, Microsoft's
(the Source Reader's floats from a Windows run), per frame of 160 samples.

    compare_voice_probes.py <probe folder> <work folder> [--microsoft <folder of .f32>] [--pcmdump "<command>"]
"""

import argparse
import math
import pathlib
import shlex
import subprocess
import sys

import numpy as np

ROOT = pathlib.Path(__file__).resolve().parents[2]
DEFAULT_DUMP = f"dotnet {ROOT}/tests/Encspect.PcmDump/bin/Release/net10.0/Encspect.PcmDump.dll"


def sdr(ref, test):
    n = min(len(ref), len(test))
    ref, test = ref[:n].astype(np.float64), test[:n].astype(np.float64)
    noise = float(np.sum((ref - test) ** 2))
    signal = float(np.sum(ref ** 2))
    if noise == 0:
        return 999.0
    if signal == 0:
        return -999.0
    return 10 * math.log10(signal / noise)


def analyzer(files, work, dump):
    work.mkdir(parents=True, exist_ok=True)
    for old in [*work.glob("*.pcm"), *work.glob("*.pcm.json")]:  # an earlier run's files must not be read as this run's
        old.unlink()
    done = subprocess.run(shlex.split(dump) + [str(work)] + [str(p) for p in files], check=False, capture_output=True, text=True)
    if done.returncode not in (0, 1):  # 1 is a file PcmDump could not read or write; files without output are named below
        print(done.stderr[-2000:], file=sys.stderr)
        raise SystemExit(f"PcmDump failed with exit code {done.returncode}")
    out = {}
    for p in files:
        for q in work.glob(f"*-{p.name}.s0.pcm"):
            out[p.name] = np.fromfile(q, dtype="<f4")
    return out


def ffmpeg(path):
    r = subprocess.run(["ffmpeg", "-v", "error", "-i", str(path), "-f", "f32le", "-ar", "8000", "-"], capture_output=True, check=False)
    return np.frombuffer(r.stdout, dtype="<f4")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("probes")
    ap.add_argument("work")
    ap.add_argument("--microsoft")
    ap.add_argument("--pcmdump", default=DEFAULT_DUMP)
    ap.add_argument("--frames", action="store_true", help="print the first frames' ratios")
    args = ap.parse_args()
    files = sorted(pathlib.Path(args.probes).glob("*.asf"))
    mine = analyzer(files, pathlib.Path(args.work), args.pcmdump)
    print(f"{'probe':24} {'samples':>8} {'ana-ffmpeg':>10} {'ana-ms':>8} {'ms-rms':>8} {'ms-peak':>8}  first frames (ana vs ms, dB)")
    for p in files:
        a = mine.get(p.name)
        if a is None:
            print(f"{p.name:24} analyzer wrote nothing")
            continue
        ff = ffmpeg(p)
        line = f"{p.stem:24} {len(a):8} {sdr(ff, a):10.1f}"
        if args.microsoft:
            q = pathlib.Path(args.microsoft) / (p.name + ".f32")
            if not q.exists():
                print(line + "   no Microsoft samples")
                continue
            m = np.fromfile(q, dtype="<f4")
            rms = float(np.sqrt(np.mean(m.astype(np.float64) ** 2))) * 32768 if len(m) else 0
            line += f" {sdr(m, a):8.1f} {rms:8.0f} {float(np.max(np.abs(m))) * 32768 if len(m) else 0:8.0f}"
            if len(m) != len(a):
                line += f" (ms {len(m)} samples)"
            frames = []
            for i in range(0, min(len(m), len(a)), 160):
                frames.append(sdr(m[i:i + 160], a[i:i + 160]))
            line += "  " + " ".join(f"{x:.0f}" for x in frames[:(24 if args.frames else 12)])
        print(line)
    return 0


if __name__ == "__main__":
    sys.exit(main())
