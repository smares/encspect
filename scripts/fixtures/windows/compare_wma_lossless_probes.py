#!/usr/bin/env python3
"""Classifies what Microsoft's decoder made of the files of make_wma_lossless_probes.py (docs/development.md, "WMA Lossless LPC and arithmetic coding probe").

    python3 compare_wma_lossless_probes.py <artifact folder of windows-wma-decode.yml run with lossless_probe>

Reads decode-out's pcm/*.f32 (the Source Reader's floats at full scale) and records/*.json. Per base file, for each variant: the samples per channel, the frames (2,048 samples
per channel) of the output that differ from the untouched file's output at the same place, and, where frames are missing, the source frame each output frame equals.
"""

import array
import json
import pathlib
import sys

BASES = {"stereo16": 2, "stereo24": 2, "surround24": 6}


def load(folder, name):
    a = array.array("f")
    a.frombytes((folder / "pcm" / f"wmal-probe-{name}.asf.f32").read_bytes())
    return a


def main(argv):
    if len(argv) != 2:
        print(__doc__)
        return 2
    folder = pathlib.Path(argv[1])
    for base, channels in BASES.items():
        size = 2048 * channels
        ref = load(folder, f"{base}-untouched")
        same = {}
        for i in range(0, len(ref), size):
            same.setdefault(ref[i:i + size].tobytes(), []).append(i // size)
        print(base)
        for path in sorted((folder / "pcm").glob(f"wmal-probe-{base}-*.asf.f32")):
            variant = path.name[len(f"wmal-probe-{base}-"):-len(".asf.f32")]
            if variant == "untouched":
                continue
            out = load(folder, f"{base}-{variant}")
            frames = [out[i:i + size] for i in range(0, len(out), size)]
            differing = [k for k, f in enumerate(frames) if f != ref[k * size:(k + 1) * size]]
            line = f"  {variant:38s} {len(out) // channels:6d} samples, frames that differ {differing[:6]}{'...' if len(differing) > 6 else ''}"
            if len(out) != len(ref):
                line += " ; source frames " + str([same.get(f.tobytes(), ["?"])[0] if len(f) == size else "partial" for f in frames])
            print(line)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
