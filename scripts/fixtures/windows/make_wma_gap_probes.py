#!/usr/bin/env python3
"""Writes the gap-withholding probe set for Microsoft's WMA decoder (docs/design/samples-definition.md, "WMA", question 9; docs/plan.md, "WMA: the samples Microsoft's decoder withholds after a gap").

    python3 make_wma_gap_probes.py <fixtures folder> <out folder> [--list]

Microsoft's decoder withholds 896 samples after the third media object of external-windows-wma92-cbr-stereo-44k-128.wma is lost and none after the seventh. One Windows run
decides which property of the stream decides it, so the set varies the state at the gap: for each of many Microsoft-encoded WMA files, every interior media object lost once
(its packet removed, the later objects keep their numbers: make_wma_damaged_variants.lose_packet), with other block structures, bit reservoir use (the bufferless file has
none), frame lengths, rates and bit rates; on the 44.1 kHz 128 kbit/s file also two and three adjacent objects lost, and each object made short.
Streams without the bit reservoir: the bufferless file also has two adjacent objects lost, and three other files (ffmpeg's version 1 and 2, Microsoft's version 1 of the second
build) have some objects lost. No short object there: shorten_object does not fit the bufferless file's packets. Professional files: each object
lost and each sequence number changed (the 960 samples of `sequence-changed`). The undamaged sources are written too (`<key>-source.asf`), as the references the analysis aligns to.

File names: gap-<key>-<kind>[-<index>].asf, with <key> the source's name without `external-windows-` and `.wma`, and <kind> one of source, lost (one object from index),
lost2, lost3 (adjacent objects from index), short (the last 1,000 bytes of object index made padding), seq (the sequence number of object index changed by 5). Index counts
from 0, as in make_wma_damaged_variants.py. Not committed as fixtures: the workflow's `gap_probe` input writes them on the runner.
"""

import pathlib
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
import asf_model  # noqa: E402
import make_wma_damaged_variants as v  # noqa: E402

STANDARD_SOURCES = [
    "external-windows-wma92-cbr-stereo-44k-128.wma",
    "external-windows-wma92-cbr-stereo-44k-128-sdk.wma",
    "external-windows-wma92-cbr-stereo-44k-128-bufferless.wma",
    "external-windows-wma92-cbr-stereo-44k-128-complexity0.wma",
    "external-windows-wma92-cbr-stereo-44k-192.wma",
    "external-windows-wma92-cbr-stereo-44k-64.wma",
    "external-windows-wma92-cbr-stereo-44k-48-sdk.wma",
    "external-windows-wma92-cbr-stereo-44k-32-sdk.wma",
    "external-windows-wma92-cbr-stereo-48k-128.wma",
    "external-windows-wma92-cbr-mono-44k-48.wma",
    "external-windows-wma92-cbr-stereo-22k-32.wma",
    "external-windows-wma92-cbr-stereo-22k-20-sdk.wma",
    "external-windows-wma92-vbr-stereo-44k-q75.wma",
    "external-windows-wma92-vbr-stereo-44k-q25.wma",
    "external-windows-wma92-vbr-stereo-44k-q10.wma",
]
BASE = "external-windows-wma92-cbr-stereo-44k-128.wma"
VERSION1 = "external-msaudio-wma1-stereo-44k-128.wma"
VERSION1_INDEXES = (3, 10, 20, 30, 40)
# Streams without the bit reservoir. All are read with one block size (the bufferless file sets variable block lengths, which its encode options disable).
BUFFERLESS = "external-windows-wma92-cbr-stereo-44k-128-bufferless.wma"
NO_RESERVOIR_SOURCES = ["external-ffmpeg-wmav2-stereo-44k-128k.wma", "external-ffmpeg-wmav1-stereo-44k-128k.wma", "external-msaudio-v2-wma1-stereo-44k-128.wma"]
NO_RESERVOIR_INDEXES = (3, 5, 10, 20)
PROFESSIONAL_SOURCES = [
    "external-windows-wma10pro-cbr-stereo-44k-128.wma",
    "external-windows-wma10pro-cbr-stereo-44k-256.wma",
    "external-windows-wma10pro-cbr-stereo-44k-192.wma",
]


def key(source):
    return source.replace("external-windows-", "").replace("external-", "").removesuffix(".wma")


def variants():
    """(name, source, builder) for every file of the set."""
    out = []
    for source in STANDARD_SOURCES + [VERSION1] + NO_RESERVOIR_SOURCES + PROFESSIONAL_SOURCES:
        out.append((f"gap-{key(source)}-source", source, lambda raw: raw))
    for source in STANDARD_SOURCES:
        count = len(v.packets((FOLDER / source).read_bytes()))
        for i in range(1, count - 1):
            out.append((f"gap-{key(source)}-lost-{i}", source, lambda raw, i=i: v.lose_packet(raw, i)))
    for i in VERSION1_INDEXES:
        out.append((f"gap-{key(VERSION1)}-lost-{i}", VERSION1, lambda raw, i=i: v.lose_packet(raw, i)))
    for i in range(1, 7):
        out.append((f"gap-{key(BASE)}-lost2-{i}", BASE, lambda raw, i=i: v.lose_packets(raw, i, 2)))
    for i in range(1, 6):
        out.append((f"gap-{key(BASE)}-lost3-{i}", BASE, lambda raw, i=i: v.lose_packets(raw, i, 3)))
    for i in range(1, 7):
        out.append((f"gap-{key(BASE)}-short-{i}", BASE, lambda raw, i=i: v.shorten_object(raw, i, 1000)))
    for source in NO_RESERVOIR_SOURCES:
        count = len(v.packets((FOLDER / source).read_bytes()))
        for i in (i for i in NO_RESERVOIR_INDEXES if i < count - 1):
            out.append((f"gap-{key(source)}-lost-{i}", source, lambda raw, i=i: v.lose_packet(raw, i)))
    for i in range(1, 7):
        out.append((f"gap-{key(BUFFERLESS)}-lost2-{i}", BUFFERLESS, lambda raw, i=i: v.lose_packets(raw, i, 2)))
    for source in PROFESSIONAL_SOURCES:
        count = len(v.packets((FOLDER / source).read_bytes()))
        for i in range(1, count - 1):
            out.append((f"gap-{key(source)}-lost-{i}", source, lambda raw, i=i: v.lose_packet(raw, i)))
        for i in range(1, count):
            out.append((f"gap-{key(source)}-seq-{i}", source, lambda raw, i=i: v.set_sequence(raw, i, 5)))
    return out


FOLDER = pathlib.Path(".")


def main():
    global FOLDER
    args = [a for a in sys.argv[1:] if a != "--list"]
    if len(args) != 2:
        print(__doc__)
        return 2
    FOLDER = pathlib.Path(args[0])
    target = pathlib.Path(args[1])
    items = variants()
    if "--list" in sys.argv:
        for name, source, _ in items:
            print(name, source)
        return 0
    target.mkdir(parents=True, exist_ok=True)
    for name, source, build in items:
        (target / (name + ".asf")).write_bytes(build((FOLDER / source).read_bytes()))
    print(len(items), "files")
    return 0


if __name__ == "__main__":
    sys.exit(main())
