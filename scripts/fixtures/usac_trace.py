#!/usr/bin/env python3
"""Compares where the analyzer's walk of USAC access units puts each element's end with where libxaac's decoder does (a copy of libxaac at the pinned commit with fprintf calls at the
start and end of each element in ixheaacd_usac_process, built by the caller; its path is --xaacdec).

    python3 scripts/fixtures/usac_trace.py [--xaacdec <path to the traced xaacdec>] [--encspect <path to the encspect CLI>] file.mp4

Prints the first access unit whose element boundaries differ, or that every access unit agrees. The positions are bits from the start of the access unit."""
import argparse
import pathlib
import re
import subprocess
import sys
import tempfile

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import crosscheck_aac_pcm as c  # noqa: E402


def libxaac_elements(xaac, path):
    """The channel elements libxaac read, in order: (core bits, SBR bits), the SBR bits being those up to the end of its SBR parse (or None where the element has no SBR)."""
    with tempfile.TemporaryDirectory() as tmp:
        raw, meta = c.er_inputs(pathlib.Path(path), pathlib.Path(tmp))
        wav = pathlib.Path(tmp) / "out.wav"
        done = subprocess.run([xaac, f"-ifile:{raw}", f"-imeta:{meta}", f"-ofile:{wav}", "-mp4:1", "-pcmsz:16", "-peak_limiter_off:1"], capture_output=True, text=True)
    elements = []
    current = None
    for line in done.stderr.splitlines():
        match = re.match(r"T elem (\d+) (?:id \d+ start|core-end|sbr-end|mps-end) (\d+)", line)
        if not match:
            continue
        kind = line.split()[3] if line.split()[3] != "id" else "start"
        value = int(match.group(2))
        if kind == "start":
            current = {"start": value}
            elements.append(current)
        elif kind == "core-end":
            current["core"] = value
        elif kind == "sbr-end":
            current["sbr"] = value
        elif kind == "mps-end":
            current["mps"] = value
    return [(e["core"] - e["start"], e["sbr"] - e["core"], e.get("mps", e["sbr"]) - e["sbr"]) for e in elements if "core" in e and "sbr" in e]


def analyzer_elements(encspect, path):
    """The channel elements of the analyzer's report, in order: (core bits, SBR bits, MPEG Surround bits). A node's bit length is its length in bytes times 8, or its bitLength where it has one."""
    import json
    report = json.loads(subprocess.run([encspect, "--json", str(path)], capture_output=True, text=True).stdout)
    root = (report[0] if isinstance(report, list) else report)["root"]
    result = []

    def bits(node):
        return node["bitLength"] if "bitLength" in node else node["length"] * 8

    def start(node):
        return node["offset"] * 8 + node.get("bitOffset", 0)

    def walk(node):
        if node["name"] in ("SCE", "CPE", "LFE") and "children" in node:
            sbr = next((c for c in node["children"] if c["name"] == "SBR"), None)
            mps = next((c for c in node["children"] if c["name"] == "MPEG Surround Data"), None)
            core = (start(sbr) if sbr else start(mps) if mps else start(node) + bits(node)) - start(node)
            result.append((core, bits(sbr) if sbr else 0, bits(mps) if mps else 0))
        for child in node.get("children", []):
            walk(child)

    walk(root)
    return result


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--xaacdec", default="/home/user/encspect/.cache/usac/trace-build/xaacdec")
    parser.add_argument("--encspect", default=str(pathlib.Path(__file__).resolve().parents[2] / "src/Encspect.Cli/bin/Release/net10.0/encspect"))
    parser.add_argument("file")
    args = parser.parse_args()
    theirs = libxaac_elements(args.xaacdec, args.file)
    ours = analyzer_elements(args.encspect, args.file)
    print(f"libxaac read {len(theirs)} channel elements, the analyzer walked {len(ours)}")
    for i, (a, b) in enumerate(zip(theirs, ours)):
        if a != b:
            print(f"element {i}: libxaac (core bits, SBR bits) {a}, the analyzer's {b}")
            return 1
    print("every element agrees" if len(theirs) == len(ours) else "the elements both read agree")
    return 0


sys.exit(main())
