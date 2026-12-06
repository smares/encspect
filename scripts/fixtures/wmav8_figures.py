#!/usr/bin/env python3
"""Downloads wmav_8.wma (tests/conformance/wmavoice-samples.json; public, never committed), has Microsoft's decoder write its samples through the probe's wma-pcm
mode and writes only figures of them: per block of 480 samples the RMS and the peak in units of 1/32,768 and the SHA-256 of the samples. No sample leaves the runner.

    wmav8_figures.py <work folder> <output folder> <probe executable>
"""

import hashlib
import json
import math
import pathlib
import struct
import subprocess
import sys

import downloads

ROOT = pathlib.Path(__file__).resolve().parents[2]


def main():
    work, out, probe = (pathlib.Path(a) for a in sys.argv[1:4])
    work.mkdir(parents=True, exist_ok=True)
    out.mkdir(parents=True, exist_ok=True)
    sample = next(s for s in json.loads((ROOT / "tests" / "conformance" / "wmavoice-samples.json").read_text())["samples"] if s["file"] == "wmav_8.wma")
    path = work / sample["file"]
    downloads.fetch([sample["url"]], sample["sha256"], path)
    pcm = work / "pcm"
    subprocess.run([str(probe), "wma-pcm", str(pcm), str(path)], check=False)
    data = (pcm / (sample["file"] + ".f32")).read_bytes()
    values = struct.unpack("<%df" % (len(data) // 4), data)
    lines = [f"samples {len(values)} sha256 {hashlib.sha256(data).hexdigest()}"]
    for i in range(0, len(values), 480):
        block = values[i:i + 480]
        rms = math.sqrt(sum(x * x for x in block) / len(block)) * 32768
        lines.append(f"block {i // 480} rms {rms:.1f} peak {max(abs(x) for x in block) * 32768:.0f}")
    (out / "figures.txt").write_text("\n".join(lines) + "\n")
    print("\n".join(lines[:5]), "...", len(lines) - 1, "blocks")
    return 0


if __name__ == "__main__":
    sys.exit(main())
