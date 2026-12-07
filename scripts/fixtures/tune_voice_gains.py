#!/usr/bin/env python3
"""Writes voice_round4_gains.json: for each family of make_voice_probes.py round 4 the largest gain index whose ffmpeg decode (postfilter off) peaks under the target, so that
Microsoft's 16-bit output does not clip and still sits far above its rounding. The peak is that of ffmpeg 6.1.1's decode, not of Microsoft's output (the document checks no sample of Microsoft's output at full scale). Needs ffmpeg and numpy.

    tune_voice_gains.py [--peak 12000]
"""

import argparse
import json
import subprocess
import sys
import tempfile
import pathlib

import numpy as np

import make_voice_probes as m


def peak_of(frames, config):
    config = m.v.Config(8000, 120, residual=False, **config)
    superframes = [m.v.probe_superframe(config, [make(config) for make in frames[i:i + 3]]) for i in range(0, len(frames), 3)]
    blocks, _ = m.f.packetize(config, superframes, 0, 1)
    data = m.f.asf(config, blocks, 1, len(superframes) * 480 / config.rate)
    with tempfile.TemporaryDirectory() as d:
        path = pathlib.Path(d) / "x.asf"
        path.write_bytes(data)
        out = subprocess.run(["ffmpeg", "-v", "quiet", "-i", str(path), "-f", "f32le", "-ar", "8000", "-"], capture_output=True, check=False).stdout
    x = np.frombuffer(out, dtype="<f4") * 32768
    return float(np.abs(x).max()) if len(x) else 0.0


def largest(build, limit, high):
    lo, hi = 0, high
    while lo < hi:
        mid = (lo + hi + 1) // 2
        if build(mid) <= limit:
            lo = mid
        else:
            hi = mid - 1
    return lo


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--peak", type=float, default=12000)
    args = ap.parse_args()
    cfg = {"postfilter": False, "denoise": 5, "dc_level": 3}
    gains = {}
    for b, lsps in m.IMPULSE_BASES.items():
        gains[f"hardcoded-{b}"] = largest(lambda g: peak_of(m.clean_stream(lsps, g), cfg), args.peak, 60)
        for variant in range(3):
            g0 = gains[f"hardcoded-{b}"]
            gains[f"pulses-{b}-v{variant}"] = largest(lambda g: peak_of(m.groups_of([m.clean(i, lsps, g0) for i in range(9)] + [m.pulse_frame(lsps, g, variant)] + [m.silence(0, lsps)] * 14), cfg), args.peak, 127)
    for b, lsps in m.SWEEP_BASES.items():
        for k in range(10):
            for n, offset in enumerate(m.SWEEP_OFFSETS):
                stages = m.sweep_stages(lsps, k, offset)
                gains[f"hardcoded-{b}-{k}-{n}"] = largest(lambda g: peak_of(m.clean_stream(stages, g), cfg), args.peak, 60)
    m.GAINS_FILE.write_text(json.dumps(gains, indent=1, sort_keys=True) + "\n")
    print(json.dumps({k: v for k, v in gains.items() if k.count("-") < 3}))
    return 0


if __name__ == "__main__":
    sys.exit(main())
