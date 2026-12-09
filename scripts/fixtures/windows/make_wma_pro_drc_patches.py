#!/usr/bin/env python3
"""Writes copies of a WMA Professional file whose per-frame Dynamic Range Gain (8 bits, packed most significant bit first) is set to chosen values, in place (the
frame sizes do not change). Probe input only (docs/development.md): the frame positions come from the analyzer's report of the file.

    make_wma_pro_drc_patches.py <file> <report.json> <out folder> <spec>...

A spec is name=value (every frame gets value), or name=ramp:a,b,c (frame i gets the (i // 4) % n-th value; blocks of four frames), or name=step:v0,v1,frames
(frame i gets v0 before frame `frames`, v1 from it). Standard library only."""
import json
import pathlib
import sys


def gain_nodes(report):
    found = []

    def walk(n):
        if isinstance(n, dict):
            if n.get("name") == "Dynamic Range Gain":
                found.append(n)
            for v in n.values():
                walk(v)
        elif isinstance(n, list):
            for v in n:
                walk(v)

    walk(report)
    return found


def positions(node):
    """The 8 bits of the node as (byte offset, bit in byte) pairs, most significant bit first, over the node's ranges."""
    if "ranges" in node:
        raise ValueError("split node")
    start = node["offset"] * 8 + node.get("bitOffset", 0)
    return [(p // 8, 7 - p % 8) for p in range(start, start + 8)]


def patch(data, nodes, values):
    out = bytearray(data)
    for node, value in zip(nodes, values):
        for i, (byte, bit) in enumerate(positions(node)):
            if (value >> (7 - i)) & 1:
                out[byte] |= 1 << bit
            else:
                out[byte] &= ~(1 << bit) & 0xFF
    return bytes(out)


def values_of(spec, count):
    kind, _, rest = spec.partition(":")
    if not rest:
        return [int(kind)] * count
    nums = [int(x) for x in rest.split(",")]
    if kind == "ramp":
        return [nums[(i // 4) % len(nums)] for i in range(count)]
    if kind == "step":
        return [nums[0] if i < nums[2] else nums[1] for i in range(count)]
    raise ValueError(spec)


def main(argv):
    path, report_path, out = pathlib.Path(argv[1]), pathlib.Path(argv[2]), pathlib.Path(argv[3])
    report = json.loads(report_path.read_text(encoding="utf-8"))
    nodes = gain_nodes(report)
    data = path.read_bytes()
    out.mkdir(parents=True, exist_ok=True)
    for spec in argv[4:]:
        name, _, rule = spec.partition("=")
        values = values_of(rule, len(nodes))
        (out / (path.stem + "-drc-" + name + path.suffix)).write_bytes(patch(data, nodes, values))
        print(name, len(nodes), values[:8])
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
