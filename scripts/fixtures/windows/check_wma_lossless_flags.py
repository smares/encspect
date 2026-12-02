#!/usr/bin/env python3
"""Reports whether any frame of the WMA Lossless files in a folder sets the arithmetic coding flag or carries LPC parameters (docs/development.md, "WMA Lossless encoder flags").

    python3 check_wma_lossless_flags.py <analyzer> <folder> [<report.json>]

Runs the analyzer's CLI (--json) on every .wma file of the folder and walks the report's nodes for the subframe fields "Uses Arithmetic Coding" (true) and "LPC Filter" (anything but
"none"), and counts the files, streams, subframes and invalid frames. Prints one line per file and a summary; exit status 0 whether or not a flag is found (the answer is the
output). Standard library only.
"""

import json
import pathlib
import subprocess
import sys


def walk(node, counts):
    name = node.get("name", "")
    value = node.get("value")
    text = value.get("text") if isinstance(value, dict) and "text" in value else value
    if name == "Is Seekable Subframe" or name == "Uses Arithmetic Coding":
        counts["subframes"] += name == "Is Seekable Subframe"
    if name == "Uses Arithmetic Coding" and text in (True, "True", "true", "yes"):
        counts["arithmetic"] += 1
    if name == "LPC Filter" and text not in (None, "none", "None", False):
        counts["lpc"] += 1
    for child in node.get("children", []):
        walk(child, counts)


def main(argv):
    if len(argv) < 3:
        print(__doc__)
        return 2
    analyzer, folder = argv[1], pathlib.Path(argv[2])
    totals = {"files": 0, "frames": 0, "arithmetic": 0, "lpc": 0, "unreadable": 0, "flagged": []}
    report = []
    for path in sorted(folder.glob("*.wma")):
        run = subprocess.run([analyzer, str(path), "--json"], capture_output=True, text=True)
        try:
            top = json.loads(run.stdout)[0]
        except (json.JSONDecodeError, IndexError):
            totals["unreadable"] += 1
            print(f"{path.name}: the analyzer's output does not parse")
            continue
        counts = {"subframes": 0, "arithmetic": 0, "lpc": 0}
        walk(top["root"], counts)
        frames = sum(s.get("samples", 0) for s in top.get("streams", []))
        invalid = [f["code"] for f in top.get("findings", []) if f["code"].startswith("wma.") and "invalid" in f["code"]]
        totals["files"] += 1
        totals["frames"] += counts["subframes"]
        totals["arithmetic"] += counts["arithmetic"]
        totals["lpc"] += counts["lpc"]
        if counts["arithmetic"] or counts["lpc"]:
            totals["flagged"].append(path.name)
        print(f"{path.name}: {counts['subframes']} subframes with a seekable flag, arithmetic coding {counts['arithmetic']}, LPC {counts['lpc']}, samples {frames}{', ' + ','.join(invalid) if invalid else ''}")
        report.append({"file": path.name, **counts, "samples": frames, "invalid": invalid})
    print(json.dumps(totals))
    if len(argv) > 3:
        pathlib.Path(argv[3]).write_text(json.dumps({"totals": totals, "files": report}, indent=1) + "\n", encoding="utf-8")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
