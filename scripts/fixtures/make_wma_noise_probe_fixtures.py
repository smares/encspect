#!/usr/bin/env python3
"""Hand-built Windows Media Audio version 1 files whose frames code no coefficient at all, so that every line of every block is noise alone: the noise-substituted
decoding of docs/design/wma-standard-decoding.md, "With noise substitution", gives (0 + r) x X(x) x m with the exponents' curve constant and no band flagged, so a
decoder's output of such a file shows the noise generator's values r and nothing else. Used to recover Microsoft's noise values (the decoder object's and the Source Reader's output) and
compare them with the analyzer's.

The container and the stream header are those of the committed ffmpeg wmav1 file external-ffmpeg-wmav1-mono-22k-24k.wma (22.05 kHz mono, scale factor exponents,
noise substitution, three high bands, 139-byte superframes without the bit reservoir); every media object is replaced by one frame: channel 1 coded, a total gain,
no band flagged, the exponents' differences all 0, and the end-of-block code. Bit syntax: docs/design/wma-standard-format.md, "Block layout".

    python3 scripts/fixtures/make_wma_noise_probe_fixtures.py OUTPUT.wma
"""

import pathlib
import re
import sys

import asf_model
from make_wma_noise_fixtures import Bits, tables as _unused  # noqa: F401  (Bits writes the frame)

ROOT = pathlib.Path(__file__).resolve().parents[2]
ASF = ROOT / "tests" / "fixtures" / "asf"
SOURCE = "external-ffmpeg-wmav1-mono-22k-24k.wma"
LENGTH, RATE, SIZE = 1024, 22050, 139
GAIN = 95
NAME = "derived-ffmpeg-wmav1-noise-probe-mono-22k"
DESCRIPTION = ("The ffmpeg wmav1 file external-ffmpeg-wmav1-mono-22k-24k.wma (22.05 kHz mono, noise substitution) with every media object replaced by a frame that codes no coefficient: "
               "channel 1 coded at total gain 96, no band flagged, every exponent difference 0, so each line of each block is noise alone. Not an encoder's output.")


def table(name, text):
    body = re.search(r"public static readonly \w+\[\] " + name + r"\s*=\s*\[(.*?)\];", text, re.S).group(1)
    return [int(v, 16) if v.strip().lower().startswith("0x") else int(v) for v in re.findall(r"0[xX][0-9a-fA-F]+|\d+", re.sub(r"//[^\n]*", "", body))]


def load():
    text = (ROOT / "src" / "Encspect.Formats.Wma" / "Tables.cs").read_text(encoding="utf-8")
    return {n: table(n, text) for n in ["CriticalFrequencies", "ExponentCodes", "ExponentLengths", "Coefficient4Codes", "Coefficient4Lengths"]}


def band_widths(t):
    widths, previous = [], 0
    for a in t["CriticalFrequencies"]:
        p = min(LENGTH, (2 * LENGTH * a + RATE // 2) // RATE)
        widths.append(p - previous)
        previous = p
        if p >= LENGTH:
            break
    return widths


def high_bands(widths):
    start, end = 717, 932  # S_0 and E_0 of this stream ("High bands", "Coefficient range")
    count, position = 0, 0
    for w in widths:
        if min(position + w, end) > max(position, start):
            count += 1
        position += w
    return count


def frame(t):
    widths = band_widths(t)
    w = Bits()
    w.write(1, 1)  # channel 1 coded
    w.write(GAIN, 7)
    for _ in range(high_bands(widths)):
        w.write(0, 1)  # no band flagged
    w.write(5, 5)  # the first band's value is u(5) + 10
    covered, band = widths[0], 1
    while covered < LENGTH:
        w.write(t["ExponentCodes"][60], t["ExponentLengths"][60])
        width = widths[band] if band < len(widths) else 0
        covered += width if width > 0 else 4
        band += 1
    w.write(t["Coefficient4Codes"][1], t["Coefficient4Lengths"][1])  # the end of the block
    return w.bytes(SIZE)


def build():
    data = bytearray((ASF / SOURCE).read_bytes())
    crafted = frame(load())
    for _, _, size, _, ranges in asf_model.parse(bytes(data))["media_objects"]:
        assert size == SIZE and len(ranges) == 1
        data[ranges[0][0]:ranges[0][0] + SIZE] = crafted
    return bytes(data)


if __name__ == "__main__":
    pathlib.Path(sys.argv[1]).write_bytes(build())
