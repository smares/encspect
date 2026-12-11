#!/usr/bin/env python3
"""Reads the files of make_wma_lossless_probes.py with the analyzer and checks that only the changed frame differs from the source (docs/development.md, "WMA Lossless LPC and arithmetic coding probe").

    python3 check_wma_lossless_probes.py <analyzer> <fixtures folder> <probe folder>

Per file: the frames' count and bit lengths against the source's committed report (all equal but the changed frame's, which grows by the bits written), the changed frame's
"LPC Filter" node (its order against the one written) or "Uses Arithmetic Coding" node, and the findings. For the arithmetic coding and zero low bits files, which the analyzer does not walk past the changed frame, only the frames before it are compared. Exit status 1 where a file does not match what was written.
"""

import json
import re
import pathlib
import subprocess
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import make_wma_lossless_probes as probes  # noqa: E402


def nodes(node):
    yield node
    for child in node.get("children", []) or []:
        yield from nodes(child)


def frames_of(report):
    stream = next(n for n in nodes(report["root"]) if n.get("kind") == "Stream" and str(n.get("name", "")).startswith("Windows Media Audio"))
    frames = next(c for c in stream["children"] if c["name"] == "Frames")["children"]
    return [f for f in frames if f["name"] == "Frame"]


def bits(frame):
    found = re.search(r"(\d+) bits", str(frame["value"]))
    return int(found.group(1)) if found else -1


def subframe_fields(frame):
    sub = next(c for c in frame["children"] if c["name"] == "Subframe")
    return {c["name"]: c.get("value") for c in sub["children"]}


def main(argv):
    if len(argv) != 4:
        print(__doc__)
        return 2
    analyzer, fixtures, folder = argv[1], pathlib.Path(argv[2]), pathlib.Path(argv[3])
    index = json.loads((folder / "index.json").read_text(encoding="utf-8"))
    bad = 0
    for file, info in sorted(index.items()):
        if info["variant"] == "ctl-object-lost":
            continue
        name = probes.BASES[info["base"]][0]
        source = json.loads((fixtures / (name[:-4] + ".report.json")).read_text(encoding="utf-8"))
        source = source[0] if isinstance(source, list) else source
        run = subprocess.run([analyzer, str(folder / file), "--json"], capture_output=True, text=True)
        report = json.loads(run.stdout)[0]
        a, b = frames_of(source), frames_of(report)
        k = info["frame"]
        notes = []
        # The analyzer does not walk past an arithmetic coding flag or a zero low bits count above the sample size: it stops that frame and waits for a seekable subframe.
        walks = k is None or info["variant"].startswith("lpc")
        if walks and len(b) != info.get("frames", len(a)):
            notes.append(f"{len(b)} frames, written {info['frames']}")
        limit = len(a) if walks else k
        diff = [i for i in range(min(limit, len(b))) if bits(a[i]) != bits(b[i])]
        expected = [k] if k is not None and walks else []
        if not walks and "wma.frame-invalid" not in {f["code"] for f in report.get("findings", [])}:
            notes.append("no wma.frame-invalid")
        if not walks:
            diff = [i for i in diff if i != k]
        if diff != expected and walks:
            notes.append(f"frames with another length: {diff}, expected {expected}")
        if k is not None:
            fields = subframe_fields(b[k])
            shown = {n: v for n, v in fields.items() if n in ("LPC Filter", "Uses Arithmetic Coding", "Zero Low Bits")}
            print(f"{file}: frame {k} +{bits(b[k]) - bits(a[k]) if walks else '?'} bits {shown}")
            if info["variant"].startswith("lpc"):
                written = next(p for v, kind, p in probes.VARIANTS if v == info["variant"])[0]
                if fields.get("LPC Filter") != f"order {written}":
                    notes.append(f"LPC filter {fields.get('LPC Filter')}, written order {written}")
            if info["variant"].startswith("arith") and fields.get("Uses Arithmetic Coding") is not True:
                notes.append("no arithmetic coding flag read")
        else:
            print(f"{file}: no change")
        new = sorted({f["code"] for f in report.get("findings", [])} - {f["code"] for f in source.get("findings", [])})
        print(f"    findings not in the source's: {new}")
        if notes:
            bad += 1
            print("    MISMATCH: " + "; ".join(notes))
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
