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
    done = subprocess.run([encspect, "--offsets", str(path)], capture_output=True, text=True)
    elements = []
    for line in done.stdout.splitlines():
        match = re.match(r"\s+(SCE|CPE|LFE): .*\[0x([0-9A-F]+)(?:\+(\d))?, (\d+) bits?\]", line)
        if match:
            elements.append({"start": int(match.group(2), 16) * 8 + int(match.group(3) or 0), "length": int(match.group(4)), "sbr": None})
            continue
        match = re.match(r"\s+SBR: .*\[0x([0-9A-F]+)(?:\+(\d))?, (\d+) bits?\]", line)
        if match and elements:
            elements[-1]["sbr"] = (int(match.group(1), 16) * 8 + int(match.group(2) or 0), int(match.group(3)))
    result = []
    for e in elements:
        if e["sbr"] is None:
            result.append((e["length"], 0))
        else:
            result.append((e["sbr"][0] - e["start"], e["sbr"][1]))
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
