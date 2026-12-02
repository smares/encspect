#!/usr/bin/env python3
"""The decimation filters of the DSD to PCM conversion (docs/design/dsd-to-pcm.md), as integer tables.

Designs the stages for every total decimation M = 16 to 256 (a first stage on the 1-bit samples decimating by 8, then
halfband stages decimating by 2 down to the output rate), checks them, and writes or checks the tables of
src/Encspect.Host/Measurement/DsdTables.cs.

  python3 scripts/dsd_filters.py --write   rewrite the tables
  python3 scripts/dsd_filters.py --check   check the committed tables against the specification and against this design

The design method is the Kaiser window (Kaiser 1974; Oppenheim and Schafer, Discrete-Time Signal Processing, chapter 7) with
the length formula N = ceil((A - 7.95) / (14.36 df)) + 1 and beta = 0.1102 (A - 8.7); the halfband stages follow Mintzer 1982
and Vaidyanathan 1993, chapter 4. No code of any other project is used. Needs numpy.

Specification of every stage, with fp the passband edge (200/441 of the output rate: 80 kHz at 176.4 kHz) and fo the output rate:
  - passband 0 to fp, ripple under 0.001 dB (of the composite);
  - stopband from (the stage's output rate) - fp to the stage's input Nyquist frequency, at least 140 dB at the integer scale;
  - symmetric taps; the first stage has 8m taps with m odd (its center falls in the middle of a byte) and sums to exactly 2^29;
    a halfband has 4q + 3 taps, every other tap 0, the center 2^29 and a sum of exactly 2^30.
"""

import argparse
import math
import re
import sys
from pathlib import Path

import numpy as np

REPOSITORY = Path(__file__).resolve().parent.parent
TABLES = REPOSITORY / "src" / "Encspect.Host" / "Measurement" / "DsdTables.cs"

VERSION = "dsd-pcm 1"
FIRST_SCALE = 1 << 29
HALFBAND_SCALE = 1 << 30
STOPBAND_AIM_DB = 140.0
RIPPLE_LIMIT_DB = 0.001
STEP_DB = 0.25
MIN_K, MAX_K = 4, 8

# The passband edge as a fraction of the output rate: 80 kHz at 176.4 kHz, 87.07 kHz at 192 kHz.
FP = 200.0 / 441.0


def kaiser_lowpass(length, cutoff, attenuation):
    beta = 0.1102 * (attenuation - 8.7)
    n = np.arange(length)
    c = (length - 1) / 2
    window = np.i0(beta * np.sqrt(1 - ((n - c) / c) ** 2)) / np.i0(beta)
    return 2 * cutoff * np.sinc(2 * cutoff * (n - c)) * window


def response(taps, frequencies):
    """The real amplitude response of symmetric taps at frequencies in cycles per sample of the taps' own rate."""
    n = np.arange(len(taps)) - (len(taps) - 1) / 2
    out = np.empty(len(frequencies))
    for i in range(0, len(frequencies), 4096):
        f = frequencies[i:i + 4096]
        out[i:i + 4096] = np.cos(2 * np.pi * np.outer(f, n)) @ taps
    return out


def kaiser_length(attenuation, transition):
    return int(math.ceil((attenuation - 7.95) / (14.36 * transition))) + 1


def design_first(m_total, attenuation):
    rate_in, rate_out = float(m_total), m_total / 8.0
    length = kaiser_length(attenuation, (rate_out - 2 * FP) / rate_in)
    m = (length + 7) // 8
    if m % 2 == 0:
        m += 1
    length = 8 * m
    taps = kaiser_lowpass(length, rate_out / 2 / rate_in, attenuation)
    taps = taps / taps.sum()
    ints = np.round(taps * FIRST_SCALE).astype(np.int64)
    difference = FIRST_SCALE - int(ints.sum())
    assert difference % 2 == 0
    ints[length // 2 - 1] += difference // 2
    ints[length // 2] += difference // 2
    return ints


def design_halfband(rate_in, attenuation):
    rate_out = rate_in / 2
    length = kaiser_length(attenuation, (rate_out - 2 * FP) / rate_in)
    while length % 4 != 3:
        length += 1
    c = (length - 1) // 2
    offsets = np.arange(length) - c
    taps = kaiser_lowpass(length, 0.25, attenuation)
    taps[offsets % 2 == 0] = 0
    odd_side = taps[c + 1:].sum()
    taps[offsets != 0] *= 0.25 / odd_side
    ints = np.round(taps * HALFBAND_SCALE).astype(np.int64)
    ints[offsets % 2 == 0] = 0
    ints[c] = HALFBAND_SCALE // 2
    difference = HALFBAND_SCALE // 4 - int(ints[c + 1:].sum())
    ints[c + 1] += difference
    ints[c - 1] += difference
    return ints


def stage_attenuation(taps, scale, rate_in, rate_out):
    points = max(8000, 60 * len(taps))
    f = np.linspace((rate_out - FP) / rate_in, 0.5, points)
    return -20 * math.log10(np.max(np.abs(response(taps / scale, f))))


def first_stage_for(m_total):
    attenuation = STOPBAND_AIM_DB
    while True:
        taps = design_first(m_total, attenuation)
        if stage_attenuation(taps, FIRST_SCALE, float(m_total), m_total / 8.0) >= STOPBAND_AIM_DB:
            return taps
        attenuation += STEP_DB


def halfband_for(rate_in):
    attenuation = STOPBAND_AIM_DB
    while True:
        taps = design_halfband(rate_in, attenuation)
        if stage_attenuation(taps, HALFBAND_SCALE, rate_in, rate_in / 2) >= STOPBAND_AIM_DB:
            return taps
        attenuation += STEP_DB


def design(k):
    m_total = 1 << k
    first = first_stage_for(m_total)
    halfbands = []
    rate = m_total / 8.0
    for _ in range(k - 3):
        halfbands.append(halfband_for(rate))
        rate /= 2
    return first, halfbands


def composite(first, halfbands, m_total, frequencies):
    """The composite amplitude response at frequencies in units of the output rate (0 to m_total / 2)."""
    h = response(first / FIRST_SCALE, frequencies / m_total)
    rate = m_total / 8.0
    for taps in halfbands:
        h = h * response(taps / HALFBAND_SCALE, frequencies / rate)
        rate /= 2
    return h


def evaluate(first, halfbands, m_total):
    """(worst passband ripple in dB, the composite stopband over every band that folds into the passband, in dB)."""
    passband = np.linspace(0, FP, 4001)
    ripple = float(np.max(np.abs(20 * np.log10(np.abs(composite(first, halfbands, m_total, passband))))))
    worst = 0.0
    for j in range(1, m_total // 2 + 1):
        low, high = j - FP, min(j + FP, m_total / 2)
        grid = np.linspace(low, high, 2400)
        worst = max(worst, float(np.max(np.abs(composite(first, halfbands, m_total, grid)))))
    return ripple, -20 * math.log10(worst)


def tables():
    result = []
    for k in range(MIN_K, MAX_K + 1):
        first, halfbands = design(k)
        ripple, stopband = evaluate(first, halfbands, 1 << k)
        result.append((k, first, halfbands, ripple, stopband))
    return result


def array(values):
    return "[" + ", ".join(str(int(v)) for v in values) + "]"


def render(designed):
    lines = [
        "// Generated by scripts/dsd_filters.py from the specification of docs/design/dsd-to-pcm.md; do not edit by hand.",
        "// python3 scripts/dsd_filters.py --check verifies these tables against the specification and against the design.",
        "namespace Encspect.Host.Measurement;",
        "",
        "// The integer taps of the decimation of each total decimation M = 2^k (k from 4 to 8): the first stage (on 1-bit samples, decimating by 8, 8m taps at scale 2^29, the first",
        "// half of its symmetric taps) and the halfband stages (decimating by 2, taps at scale 2^30, the taps at the odd offsets 1, 3, 5, ... from the center, which is 2^29 and",
        "// whose other taps are 0), and the composite figures the design reached, in thousandths of a dB.",
        "internal static class DsdTables",
        "{",
        f'    public const string Version = "{VERSION}";',
        "",
        f"    public const int FirstScaleBits = {FIRST_SCALE.bit_length() - 1};",
        "",
        f"    public const int HalfbandScaleBits = {HALFBAND_SCALE.bit_length() - 1};",
        "",
        "    // The first stage's taps (the first half), indexed by k - 4.",
        "    public static readonly int[][] FirstStageHalves =",
        "    [",
    ]
    for _, first, _, _, _ in designed:
        lines.append(f"        {array(first[:len(first) // 2])},")
    lines += ["    ];", "", "    // The halfband stages' taps at odd offsets from the center, first stage first, indexed by k - 4.", "    public static readonly int[][][] HalfbandSides =", "    ["]
    for _, _, halfbands, _, _ in designed:
        lines.append("        [")
        for taps in halfbands:
            c = (len(taps) - 1) // 2
            lines.append(f"            {array(taps[c + 1::2])},")
        lines.append("        ],")
    lines += [
        "    ];",
        "",
        "    // The worst passband ripple (millionths of a dB) and the composite stopband over every band that folds into the passband (thousandths of a dB, rounded down), indexed by k - 4.",
        f"    public static readonly int[] RippleMicrodecibels = {array(int(math.ceil(r * 1e6)) for _, _, _, r, _ in designed)};",
        f"    public static readonly int[] StopbandMillidecibels = {array(int(math.floor(s * 1000)) for _, _, _, _, s in designed)};",
        "}",
        "",
    ]
    return "\n".join(lines)


def parse(text):
    def ints(s):
        return [int(x) for x in re.findall(r"-?\d+", s)]

    firsts = [ints(m) for m in re.findall(r"^        \[(-?\d[^\]\[]*)\],$", text.split("FirstStageHalves")[1].split("];")[0], re.M)]
    sides_text = text.split("HalfbandSides")[1].split("    ];")[0]
    sides = []
    for block in re.findall(r"^        \[\n(.*?)^        \],$", sides_text, re.M | re.S):
        sides.append([ints(line) for line in re.findall(r"\[([^\]]*)\]", block)])
    return firsts, sides


def full_first(half):
    return np.array(half + half[::-1], dtype=np.int64)


def full_halfband(side):
    c = 2 * len(side) - 1
    taps = np.zeros(2 * c + 1, dtype=np.int64)
    taps[c] = HALFBAND_SCALE // 2
    for i, v in enumerate(side):
        taps[c + 1 + 2 * i] = v
        taps[c - 1 - 2 * i] = v
    return taps


def check():
    if not TABLES.exists():
        print(f"{TABLES} is missing")
        return 1
    committed = TABLES.read_text()
    firsts, sides = parse(committed)
    ok = len(firsts) == 5 and len(sides) == 5
    if not ok:
        print("the tables could not be read")
        return 1
    for index, k in enumerate(range(MIN_K, MAX_K + 1)):
        first = full_first(firsts[index])
        halfbands = [full_halfband(s) for s in sides[index]]
        m_total = 1 << k
        errors = []
        if len(first) % 16 != 8 or int(first.sum()) != FIRST_SCALE:
            errors.append("the first stage has not 8m taps with m odd, or does not sum to 2^29")
        if len(halfbands) != k - 3:
            errors.append("wrong number of halfband stages")
        for taps in halfbands:
            if int(taps.sum()) != HALFBAND_SCALE or len(taps) % 4 != 3:
                errors.append("a halfband does not sum to 2^30 or has not 4q + 3 taps")
        ripple, stopband = evaluate(first, halfbands, m_total)
        if ripple >= RIPPLE_LIMIT_DB:
            errors.append(f"passband ripple {ripple:.6f} dB")
        if stopband < STOPBAND_AIM_DB - 1e-9:
            errors.append(f"composite stopband {stopband:.2f} dB")
        rate = m_total / 8.0
        if stage_attenuation(first, FIRST_SCALE, float(m_total), rate) < STOPBAND_AIM_DB:
            errors.append("first stage stopband under the aim")
        for taps in halfbands:
            if stage_attenuation(taps, HALFBAND_SCALE, rate, rate / 2) < STOPBAND_AIM_DB:
                errors.append("a halfband stopband under the aim")
            rate /= 2
        print(f"M = {m_total}: first stage {len(first)} taps, halfbands {[len(t) for t in halfbands]}, ripple {ripple:.2e} dB, composite stopband {stopband:.2f} dB: {'ok' if not errors else errors}")
        if errors:
            ok = False
    regenerated = render(tables())
    if regenerated != committed:
        print("the committed tables differ from the ones this script designs; run it with --write")
        ok = False
    return 0 if ok else 1


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    group = parser.add_mutually_exclusive_group(required=True)
    group.add_argument("--write", action="store_true")
    group.add_argument("--check", action="store_true")
    args = parser.parse_args()
    if args.write:
        TABLES.write_text(render(tables()))
        print(f"wrote {TABLES}")
        return 0
    return check()


if __name__ == "__main__":
    sys.exit(main())
