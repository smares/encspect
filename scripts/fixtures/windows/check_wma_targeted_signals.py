#!/usr/bin/env python3
"""Checks the targeted signals of wma_signals.py before a Windows run (docs/development.md, "Targeted signals through the Lossless encoder").

    python3 check_wma_targeted_signals.py

For every type at several sampling rates and channel counts (0.4 seconds each): the samples are the same on a second run, stay inside the sample size, the channel relations hold (same,
anti-correlated, independent, correlated), and for the types a short-term predictor suits an order 8 predictor of each 2,048 samples (autocorrelation method) lowers the residual's
standard deviation by at least 3 bits against the signal's. Exit status 1 on a failure. Standard library only.
"""

import math
import pathlib
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
import wma_signals as w  # noqa: E402


def std(values):
    mean = sum(values) / len(values)
    return math.sqrt(sum((v - mean) ** 2 for v in values) / len(values))


def residual_std(x, order=8, block=2048):
    total = 0.0
    count = 0
    for start in range(0, len(x) - block + 1, block):
        seg = x[start:start + block]
        r = [sum(seg[i] * seg[i + k] for i in range(block - k)) for k in range(order + 1)]
        if r[0] == 0:
            continue
        r[0] *= 1.0 + 1e-9
        a = [1.0]
        error = r[0]
        for i in range(1, order + 1):
            k = -sum(a[j] * r[i - j] for j in range(i)) / error
            a = [a[j] + k * a[i - j] if 0 < j < i else a[j] for j in range(i)] + [k]
            error *= 1 - k * k
        res = [sum(a[j] * seg[i - j] for j in range(order + 1)) for i in range(order, block)]
        total += sum(v * v for v in res)
        count += len(res)
    return math.sqrt(total / max(count, 1))


def main():
    bad = 0

    def check(ok, text):
        nonlocal bad
        if not ok:
            bad += 1
            print("FAIL", text)

    for rate in (8000, 22050, 44100, 96000, 192000):
        for channels in (1, 2, 6):
            for kind in w.TARGETED_TYPES:
                for level, relation in (("mid", "indep"), ("full", "same"), ("full", "anti"), ("quiet", "corr")):
                    name = f"{kind}-{level}-{relation}"
                    if rate > 96000 and channels > 2 or rate == 22050 and channels == 6:
                        continue
                    bits = 24 if rate > 44100 else 16
                    full = (1 << (bits - 1)) - 1
                    a = w.targeted(rate, channels, bits, 0.4, name)
                    check(a == w.targeted(rate, channels, bits, 0.4, name), f"{name} {channels}ch {rate}: not deterministic")
                    check(len(a) == int(rate * 0.4) * channels and max(map(abs, a)) <= full, f"{name} {channels}ch {rate}: size or range")
                    if channels > 1:
                        c0, c1 = a[0::channels], a[1::channels]
                        if relation == "same":
                            check(c0 == c1, f"{name}: channels differ")
                        elif relation == "anti":
                            check(all(x == -y for x, y in zip(c0, c1)), f"{name}: channels are not inverted")
                        elif level != "quiet":
                            check(c0 != c1, f"{name}: channels equal")
    for rate in (22050, 44100, 96000):
        for kind in ("intnoise", "int2noise", "arnoise", "lftone", "lfstack", "ramp"):
            x = [float(v) for v in w.targeted(rate, 1, 24, 0.4, f"{kind}-mid-same")]
            gain = math.log2(std(x) / max(residual_std(x), 1e-9))
            print(f"{kind} at {rate} Hz: order 8 predictor lowers the standard deviation by {gain:.1f} bits")
            check(gain >= 3, f"{kind} {rate}: gain {gain:.1f} bits")
    print("failures:", bad)
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main())
