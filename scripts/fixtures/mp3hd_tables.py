#!/usr/bin/env python3
"""Writes the C# table files of mp3HD: Mp3Hd/Mp3HdTables.cs (read by the parser) and Decoding/Lossless/Mp3HdMappingTables.cs and Mp3HdTransformTables.cs (the
decoder's). With --check, it compares them with what is committed and writes nothing.

The computed tables follow their formulas (docs/design/mp3hd.md, "Tables"). The 49 data tables of the mapping have no formula: they are the numbers of the
clean-room description, in mp3hd_tables.json, whose SHA-256 is pinned here.
"""

import hashlib
import json
import math
import pathlib
import struct
import sys

ROOT = pathlib.Path(__file__).resolve().parents[2]
DATA = pathlib.Path(__file__).resolve().parent / "mp3hd_tables.json"
DATA_SHA256 = "c0183e1dfc4ae9b2e3c553d0f03196b68eae0d0297b6bae768f1f6550e17c703"
SOURCE = ROOT / "src/Encspect.Formats.MpegAudio"
ONE = 2**31 - 1


def single(value):
    return struct.unpack("<f", struct.pack("<f", value))[0]


def q31(value):
    """A value in single precision, times 2^31 - 1, rounded to the nearest."""
    return math.floor(single(value) * ONE + 0.5)


def toward_zero(value):
    """The twiddles: double precision, halves toward zero."""
    scaled = abs(value) * ONE
    whole = math.floor(scaled)
    return int(math.copysign(whole + (1 if scaled - whole > 0.5 else 0), value))


def computed():
    pi = math.pi
    power = [q31(i ** (4 / 3) / 2**11) for i in range(257)]
    power[256] += 1  # The one value that the formula misses, by one.
    gain = [q31(2 ** (-i / 4)) for i in range(16)]
    ratio = [0.0 if p == 0 else single(math.tan(p * pi / 12) / (1 + math.tan(p * pi / 12))) for p in range(6)] + [1.0]
    intensity = [q31(r) for r in ratio]
    # The left factors of positions 0 to 6, then the right ones, then 0: position 7, legal in one case, reads entries 7 and 14.
    intensity = intensity + intensity[::-1] + [0]
    twiddles = []
    for m in range(1, 16):
        for k in range(1, 9):
            # The angle 2 pi k m / 144, formed in this order: the values beside a half depend on its last bit.
            angle = (k * m) * (pi / 72)
            twiddles += [toward_zero(math.cos(angle)), toward_zero(math.sin(angle))]
    tangent = lambda count, angle: [q31(math.tan(single(angle(i)))) for i in range(count)]
    sine = lambda count, angle: [q31(math.sin(angle(i))) for i in range(count)]
    return {
        "Power43": power,
        "Gain": gain,
        "Intensity": intensity,
        "T576": [-v for v in tangent(288, lambda i: pi * (2 * i + 1) / 4608)],
        "S576": sine(288, lambda i: pi * (2 * i + 1) / 2304),
        "T192": [-v for v in tangent(96, lambda i: pi * (2 * i + 1) / 1536)],
        "S192": sine(96, lambda i: pi * (2 * i + 1) / 768),
        "PreT": tangent(144, lambda i: pi * (2 * i + 1) / 2304),
        "PreS": sine(144, lambda i: pi * (2 * i + 1) / 1152),
        "PostT": tangent(72, lambda i: pi * i / 576),
        "PostS": sine(72, lambda i: pi * i / 288),
        "Sin16": sine(9, lambda i: pi * i / 16),
        "Twiddles": twiddles,
    }


def data_tables():
    raw = DATA.read_bytes()
    if hashlib.sha256(raw).hexdigest() != DATA_SHA256:
        raise SystemExit(f"{DATA.name} is not the pinned file")
    return json.loads(raw)


def rows(values, per_line):
    return "".join("        " + " ".join(f"{v}," for v in values[i : i + per_line]) + "\n" for i in range(0, len(values), per_line))


def table(kind, name, values, comment=None, per_line=12):
    head = f"    // {comment}\n" if comment else ""
    return f"{head}    public static ReadOnlySpan<{kind}> {name} =>\n    [\n{rows(values, per_line)}    ];\n"


def file(namespace, comment, name, members):
    head = "// Written by scripts/fixtures/mp3hd_tables.py, which --check compares this file with.\n"
    head += f"namespace {namespace};\n\n" + "".join(f"// {line}\n" for line in comment)
    return head + f"internal static class {name}\n{{\n" + "\n".join(members) + "}\n"


def outputs():
    c = computed()
    data = data_tables()
    parser = file(
        "Encspect.Formats.MpegAudio.Mp3Hd",
        [
            "The tables of the inverse quantizer and joint stereo whose lines mp3HD's lossless data were coded against (the clean-room description), all in 32 bits:",
            "i^(4/3) in units of 2^-11 times 2^31 - 1 (the last entry is one more than that formula gives), 2^(-i/4) and the intensity stereo ratios.",
        ],
        "Mp3HdTables",
        [
            table("int", "Power43", c["Power43"], per_line=8),
            table("int", "Gain", c["Gain"], per_line=8),
            table(
                "int",
                "Intensity",
                c["Intensity"],
                "The left channel's factor at entry p, the right channel's at p + 7 (p: the position, 0 to 7). Position 7 is illegal but in short band 12 where the\n"
                "    // right channel's window 2 ends in band 11, so entries 7 (the right channel's first) and 14 (0) are read there.",
                per_line=7,
            ),
        ],
    )
    transform = file(
        "Encspect.Formats.MpegAudio.Decoding.Lossless",
        ["The sines, tangents and twiddles of the inverse integer MDCT, in units of 2^-31. T is -tan, S sin, at the angles of docs/design/mp3hd.md."],
        "Mp3HdTransformTables",
        [table("int", n, c[n], per_line=8) for n in ("T576", "S576", "T192", "S192", "PreT", "PreS", "PostT", "PostS", "Sin16", "Twiddles")],
    )
    members = []
    for n, value in data.items():
        flat = value if not isinstance(value[0], list) else [x for row in value for x in row]
        comment = f"{len(value)} rows of {len(value[0])}." if isinstance(value[0], list) else None
        public = "".join(part[:1].upper() + part[1:] for part in n.split("_"))
        members.append(table("short", public, flat, comment, per_line=len(value[0]) if comment and len(value[0]) <= 18 else 16))
    mapping = file(
        "Encspect.Formats.MpegAudio.Decoding.Lossless",
        ["The matrices and filters of the mapping from MP3's lines to the lines of the MDCT, in units of 2^-16; matrices row after row."],
        "Mp3HdMappingTables",
        members,
    )
    return {
        SOURCE / "Mp3Hd/Mp3HdTables.cs": parser,
        SOURCE / "Decoding/Lossless/Mp3HdTransformTables.cs": transform,
        SOURCE / "Decoding/Lossless/Mp3HdMappingTables.cs": mapping,
    }


def main():
    check = "--check" in sys.argv
    stale = []
    for path, text in outputs().items():
        if check:
            if not path.exists() or path.read_text(encoding="utf-8") != text:
                stale.append(path.name)
        else:
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text(text, encoding="utf-8", newline="\n")
    if check:
        print(f"mp3HD tables: {'out of date: ' + ', '.join(stale) if stale else 'current'}")
        sys.exit(1 if stale else 0)


if __name__ == "__main__":
    main()
