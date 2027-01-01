#!/usr/bin/env python3
"""Measures again the constants of dts_core_tables.json that no rule on a table of ETSI TS 102 114 gives (docs/design/dts-xll-core.md, "The integer core"), from FFmpeg's
fixed-point output of hand-built core frames, FFmpeg as a black box:

- the interpolation filter of the LFE channel for LFF 2 (512 taps in units of 2^-23): single decimated samples of known size, whose 512 output samples are the taps times the sample;
- the taps of the 32-band filters of D.8 (512 for each of FILTS 0 and 1, in units of 2^-21): one slot of known subbands in 32 silent slots, whose 16 output slots are the taps
  times the vectors D or E of that slot, which dts_integer_core.py computes.

Each output sample bounds its tap to an interval (the sample is the product rounded), and the intersection over the frames leaves one integer. It then checks that the filters are
(anti)symmetric and lists the D.8 taps that differ from round(tap x 2^28.5).

    python3 scripts/fixtures/measure_dts_core.py --check   fails where the measured constants differ from the committed file
    python3 scripts/fixtures/measure_dts_core.py --write   rewrites the values in the committed file

It needs FFmpeg 8.0.1 (on PATH) and runs by hand, not in CI.
"""

import argparse
import array
import decimal
import json
import pathlib
import random
import re
import subprocess
import sys

import dts_integer_core as core
import dts_model
import tool_versions

HERE = pathlib.Path(__file__).resolve().parent
MEASURED = HERE / "dts_core_tables.json"
FILTER_TABLES = core.DECODING / "FilterTables.cs"


class Bounds:
    """The integers a constant can be, narrowed by each observation R(constant * factor, shift) == output."""

    def __init__(self):
        self.low, self.high = -(1 << 40), 1 << 40

    def narrow(self, factor, output, shift):
        if factor == 0:
            return
        least = (output << shift) - (1 << (shift - 1))
        most = (output << shift) + (1 << (shift - 1)) - 1
        if factor < 0:
            factor, least, most = -factor, -most, -least
        self.low = max(self.low, -(-least // factor))
        self.high = min(self.high, most // factor)

    def value(self, what):
        if self.low != self.high:
            sys.exit(f"{what}: the observations leave {self.low} to {self.high}")
        return self.low


def decode(data, channels):
    """FFmpeg's fixed-point output of the core frames as 24-bit integers, interleaved in its channel order."""
    command = ["ffmpeg", "-v", "error", "-core_only", "1", "-flags", "+bitexact", "-f", "dts", "-i", "pipe:0", "-f", "s32le", "-c:a", "pcm_s32le", "pipe:1"]
    result = subprocess.run(command, input=data, capture_output=True, check=True)
    samples = array.array("i", result.stdout)
    assert len(samples) % channels == 0
    return [v >> 8 for v in samples]


def silent_channel(count):
    return {name: [0] * 32 for name in ("abits", "tmode", "scale0", "scale1", "pmode", "pvq", "join", "vq")} | {"samples": [[0] * count for _ in range(32)]}


def description(amode, filts, channels, lff, subframe):
    return dict(amode=amode, lff=lff, filts=filts, hflag=0, rate=15, subs=[32] * channels, vqsub=[32] * channels, joinx=[0] * channels, subframes=[subframe])


def measure_lfe(frames=48):
    """The 512 taps: each frame of 16 decimated samples has one nonzero, the first, and its 512 outputs are R(tap * sample, 23) for the taps at 64 j + k."""
    rng = random.Random(1)
    scale_table = core.tables()["ScaleFactor7"]
    data, inputs = b"", []
    while len(inputs) < frames:
        value, index = rng.choice([-1, 1]) * rng.randrange(30, 128), rng.randrange(60, 125)
        x = core.clip24((value * core.round_shift(scale_table[index] * core.LFE_STEP, 23)) >> 4)
        if not 1 << 22 <= abs(x) < (1 << 23) - 1:
            continue
        subframe = dict(ssc=4, channels=[silent_channel(32) for _ in range(2)], lfe=[value] + [0] * 15, lfe_index=index)
        data += dts_model.values_frame(description(2, 1, 2, 2, subframe))
        inputs.append(x)
    output = decode(data, 3)[2::3]
    taps = [Bounds() for _ in range(512)]
    for f, x in enumerate(inputs):
        frame = output[f * 1024:(f + 1) * 1024]
        for j in range(8):
            for k in range(64):
                taps[64 * j + k].narrow(x, frame[64 * j + k], 23)
    values = [t.value(f"LFE tap {i}") for i, t in enumerate(taps)]
    assert values == values[::-1], "the LFE filter is not symmetric"
    return values


def measure_synthesis(filts, frames=96):
    """The 512 taps of a 32-band filter: each frame of 32 slots has subbands in its first slot only, so output slot r (0 to 15) is R(C[r][i] * D[i], 21) for even r and
    R(C[r][i] * E[i], 21) for odd r."""
    rng = random.Random(2 + filts)
    step = core.tables()["StepSizeLossy"][13]
    scale_table = core.tables()["ScaleFactor7"]
    data, vectors = b"", []
    for _ in range(frames):
        channel = silent_channel(32)
        subbands = []
        for n in range(32):
            index, level = rng.randrange(-500, 501), rng.randrange(75, 100)
            channel["abits"][n] = 13
            channel["scale0"][n] = level
            channel["samples"][n][0] = index
            subbands.append(core.dequantize(index, step, scale_table[level], 0))
        data += dts_model.values_frame(description(0, filts, 1, 0, dict(ssc=4, channels=[channel])))
        vectors.append(core.transform(subbands, False))
    output = decode(data, 1)
    taps = [Bounds() for _ in range(512)]
    for f, (d, e) in enumerate(vectors):
        frame = output[f * 1024:(f + 1) * 1024]
        for r in range(16):
            for i in range(32):
                sample = frame[32 * r + i]
                if -(1 << 23) < sample < (1 << 23) - 1:
                    taps[32 * r + i].narrow(d[i] if r % 2 == 0 else e[i], sample, 21)
    values = [t.value(f"tap {i} of FILTS {filts}") for i, t in enumerate(taps)]
    assert all(values[511 - i] == -values[i] for i in range(512)), f"the filter of FILTS {filts} is not antisymmetric"
    return values


def rounded_taps(name):
    """round(tap * 2^28.5) of D.8's printed digits, as FilterTables.cs holds them."""
    text = FILTER_TABLES.read_text(encoding="utf-8")
    body = re.search(rf"{name} => new double\[\]\s*\{{(.*?)\}};", text, re.S).group(1)
    with decimal.localcontext() as context:
        context.prec = 60
        scale = decimal.Decimal(2) ** 28 * decimal.Decimal(2).sqrt()
        return [int((decimal.Decimal(v) * scale + decimal.Decimal("0.5")).to_integral_value(rounding=decimal.ROUND_FLOOR)) for v in re.findall(r"-?\d[\d.]*e[-+]\d+|-?\d+\.\d+", body)]


def measure():
    lfe = measure_lfe()
    synthesis = {}
    for key, table, filts in (("perfectReconstruction", "PerfectReconstruction", 1), ("nonPerfectReconstruction", "NonPerfectReconstruction", 0)):
        measured, rounded = measure_synthesis(filts), rounded_taps(table)
        assert len(rounded) == 512
        # The second half is the negative of the first, which was checked, so only the first half's differences are listed.
        synthesis[key] = {str(i): measured[i] for i in range(256) if measured[i] != rounded[i]}
    return lfe[:256], synthesis


def formatted(committed):
    """The committed file's layout: 16 taps a line, each filter's exceptions in one line."""
    taps = committed["lfe64"]["taps"]
    rows = ",\n".join("    " + ", ".join(str(v) for v in taps[i:i + 16]) for i in range(0, len(taps), 16))
    synthesis = committed["synthesis"]
    lfe = committed["lfe"]
    head = (f'  "lfe": {{\n    "description": {json.dumps(lfe["description"])},\n    "step": {lfe["step"]},\n    "doubling": {json.dumps(lfe["doubling"])}\n  }},\n')
    return ("{\n" + f'  "description": {json.dumps(committed["description"])},\n' + head + f'  "lfe64": {{\n    "description": {json.dumps(committed["lfe64"]["description"])},\n    "taps": [\n{rows}\n    ]\n  }},\n'
            + f'  "synthesis": {{\n    "description": {json.dumps(synthesis["description"])},\n    "perfectReconstruction": {json.dumps(synthesis["perfectReconstruction"])},\n'
            + f'    "nonPerfectReconstruction": {json.dumps(synthesis["nonPerfectReconstruction"])}\n  }}\n}}\n')


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--check", action="store_true")
    mode.add_argument("--write", action="store_true")
    args = parser.parse_args()
    tool_versions.require("ffmpeg")
    lfe, synthesis = measure()
    committed = json.loads(MEASURED.read_text(encoding="utf-8"))
    if args.write:
        committed["lfe64"]["taps"] = lfe
        committed["synthesis"].update(synthesis)
        MEASURED.write_text(formatted(committed), encoding="utf-8", newline="\n")
        print(f"wrote {MEASURED.name}")
        return 0
    differences = [name for name, measured, stored in (
        ("LFE taps", lfe, committed["lfe64"]["taps"]),
        ("perfect reconstruction exceptions", synthesis["perfectReconstruction"], committed["synthesis"]["perfectReconstruction"]),
        ("non-perfect reconstruction exceptions", synthesis["nonPerfectReconstruction"], committed["synthesis"]["nonPerfectReconstruction"])) if measured != stored]
    for name in differences:
        print(f"the measured {name} differ from {MEASURED.name}")
    if not differences:
        print(f"the measured constants equal {MEASURED.name}")
    return 1 if differences else 0


if __name__ == "__main__":
    sys.exit(main())
