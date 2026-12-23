#!/usr/bin/env python3
"""Counts the samples at and next to the ends of the integer range in samples stored as 32-bit floats at full scale 1.0 (docs/development.md, "WMA audio beside video").

    python3 count_wma_extremes.py <samples.f32> <bits>

Also prints how many samples are no integers of that bit depth and the SHA-256 of the samples as 32-bit little-endian integers, whole and
with every -2^(B-1) replaced by the value above it, so that a decode elsewhere can be compared without the samples. Standard library only.
"""

import array
import hashlib
import sys


def main(argv):
    if len(argv) != 3:
        print(__doc__)
        return 2
    scale, counts, total, uneven = float(1 << (int(argv[2]) - 1)), {}, 0, 0
    low, high = -int(scale), int(scale) - 1
    whole, moved = hashlib.sha256(), hashlib.sha256()
    with open(argv[1], "rb") as f:
        while block := f.read(1 << 20):
            floats = array.array("f", block)
            values = [int(round(v * scale)) for v in floats]
            uneven += sum(v * scale != i for v, i in zip(floats, values))
            for v in (low, low + 1, high - 1, high):
                counts[v] = counts.get(v, 0) + values.count(v)
            counts["below"] = counts.get("below", 0) + sum(v < low for v in values)
            counts["above"] = counts.get("above", 0) + sum(v > high for v in values)
            total += len(values)
            whole.update(array.array("i", values).tobytes())
            moved.update(array.array("i", [max(v, low + 1) for v in values]).tobytes())
    print({"samples": total, "counts": counts, "not integers": uneven, "sha256": whole.hexdigest(), "sha256 without the lowest value": moved.hexdigest()})
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
