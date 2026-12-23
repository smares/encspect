#!/usr/bin/env python3
"""Writes tests/Encspect.Tests/Formats/Wma/ProLayerReference.cs: samples of the reference script's output (wma_pro_layer.py) for the fixtures with an upper band layer, which the
tests compare the decoder's with. Needs numpy.

    python3 make_wma_pro_layer_reference.py

Per fixture it takes, in each of 16 equal stretches of the output, the sample that the layer changes most.
"""

import pathlib
import sys

import numpy as np

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import wma_pro_layer  # noqa: E402

ROOT = pathlib.Path(__file__).resolve().parents[3]
FILES = [
    "external-windows-wma10pro-cbr-stereo-44k-64.wma", "external-windows-wma10pro-vbr-stereo-44k-q10.wma", "external-windows-wma10pro-cbr-stereo-48k-48-left.wma",
    "external-windows-wma10pro-cbr-stereo-44k-96-anti.wma", "external-windows-wma10pro-vbr-stereo-44k-24-q10-left.wma", "derived-windows-wma10pro-layer-copy-noise.asf",
    "derived-windows-wma10pro-layer-exponents.asf", "derived-windows-wma10pro-layer-transform.asf",
]
STRETCHES = 16


def main():
    rows = []
    for name in FILES:
        path = ROOT / "tests" / "fixtures" / "asf" / name
        with_layer, unread, _ = wma_pro_layer.decode(path, True)
        without, _, _ = wma_pro_layer.decode(path, False)
        assert not unread
        change = np.abs(with_layer - without)
        length = len(with_layer)
        picked = []
        for k in range(STRETCHES):
            low, high = k * length // STRETCHES, (k + 1) * length // STRETCHES
            at, channel = np.unravel_index(int(np.argmax(change[low:high])), change[low:high].shape)
            at += low
            picked.append(f"({at}, {channel}, {with_layer[at, channel]:.9e})")
        rows.append(f'        ["{name}"] =\n        [\n            ' + ",\n            ".join(", ".join(picked[i:i + 4]) for i in range(0, len(picked), 4)) + ",\n        ],")
    text = ("namespace Encspect.Tests.Formats.Wma;\n\n"
            "// Written by scripts/fixtures/windows/make_wma_pro_layer_reference.py: samples (position from the first output sample, channel, value) of the output of the project's reference of\n"
            "// the upper band layer, wma_pro_layer.py, for the fixtures with such a layer.\n"
            "internal static class ProLayerReference\n{\n"
            "    public static readonly Dictionary<string, (int At, int Channel, double Value)[]> Samples = new()\n    {\n" + "\n".join(rows) + "\n    };\n}\n")
    (ROOT / "tests" / "Encspect.Tests" / "Formats" / "Wma" / "ProLayerReference.cs").write_text(text, encoding="utf-8")


if __name__ == "__main__":
    main()
