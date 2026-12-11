#!/usr/bin/env python3
"""Counts, over the WMA Lossless files of the targeted-signal run of the encoder matrix, the files and subframes that use LPC or arithmetic coding (docs/development.md, "Targeted signals through the Lossless encoder").

    python3 count_wma_lossless_targeted.py <analyzer> <folder> <result folder> [--workers N]

The folder holds `wma/<file>.wma` and `records/<file>.wma.json` of windows-wma-encoder-matrix.yml (any depth). Runs the analyzer's CLI (--json) on every .wma file and takes from the report
the subframes (the "Is Raw PCM Subframe" nodes, which every subframe has but one that stops at the arithmetic coding flag: that one counts only under arithmetic coding), those with an "LPC Filter" other than "none", those with "Uses Arithmetic Coding" true, the statistic "Subframes with
an LPC Filter" (absent where the file's format lacks the V3 RTM flag, so that LPC cannot be coded), the findings and the seekable, raw PCM and recursive filter counts. Writes
<result>/counts.json (one row per file), <result>/summary.txt (the totals, and per signal type, level and relation, format and setting) and copies a file with LPC or arithmetic
coding to <result>/flagged/. Prints the summary. Exit status 0 whether or not a flag is found (the answer is the output). Standard library only.
"""

import collections
import concurrent.futures
import json
import pathlib
import shutil
import subprocess
import sys


def nodes(node):
    yield node
    for child in node.get("children", []) or []:
        yield from nodes(child)


def text(value):
    return value.get("text", value.get("value")) if isinstance(value, dict) else value


def examine(analyzer, path):
    run = subprocess.run([analyzer, str(path), "--json"], capture_output=True, text=True)
    try:
        report = json.loads(run.stdout)[0]
    except (json.JSONDecodeError, IndexError):
        return {"analyzed": False}
    row = {"analyzed": True, "subframes": 0, "lpc": 0, "arithmetic": 0, "lpcStat": None, "seekable": 0, "rawPcm": 0, "frames": 0, "findings": sorted({f["code"] for f in report.get("findings", [])}), "arithmeticFinding": False}
    for node in nodes(report["root"]):
        name = node.get("name")
        value = text(node.get("value"))
        if name == "Frame":
            row["frames"] += 1
        elif name == "Is Raw PCM Subframe":
            row["subframes"] += 1
            row["rawPcm"] += value is True
        elif name == "Is Seekable Subframe":
            row["seekable"] += value is True
        elif name == "LPC Filter" and value not in (None, "none"):
            row["lpc"] += 1
        elif name == "Uses Arithmetic Coding" and value is True:
            row["arithmetic"] += 1
        elif name == "Subframes with an LPC Filter":
            row["lpcStat"] = value
    row["arithmeticFinding"] = any("arithmetic" in str(f.get("message", "")).lower() for f in report.get("findings", []))
    return row


def main(argv):
    workers = 4
    args = [a for a in argv[1:]]
    if "--workers" in args:
        i = args.index("--workers")
        workers = int(args[i + 1])
        del args[i:i + 2]
    if len(args) != 3:
        print(__doc__)
        return 2
    analyzer, root, out = args[0], pathlib.Path(args[1]), pathlib.Path(args[2])
    out.mkdir(parents=True, exist_ok=True)
    records = {}
    for path in root.rglob("records/*.json"):
        rec = json.loads(path.read_text(encoding="utf-8"))
        records[rec["file"]] = rec
    files = {p.name: p for p in root.rglob("wma/*.wma")}
    names = sorted(set(records) | set(files))
    with concurrent.futures.ThreadPoolExecutor(workers) as pool:
        results = dict(zip(names, pool.map(lambda n: examine(analyzer, files[n]) if n in files else {"analyzed": False}, names)))
    rows = []
    for name in names:
        rec = records.get(name, {})
        row = {"file": name, "status": rec.get("status", "no record"), "format": rec.get("format"), "signal": rec.get("signal"), "job": rec.get("job"), "probe": rec.get("probe"), **results[name]}
        rows.append(row)
        if row.get("lpc") or row.get("arithmetic") or row.get("arithmeticFinding"):
            (out / "flagged").mkdir(exist_ok=True)
            shutil.copyfile(files[name], out / "flagged" / name)
    (out / "counts.json").write_text(json.dumps(rows, indent=1) + "\n", encoding="utf-8")

    def tally(rows_, key):
        groups = collections.defaultdict(lambda: collections.Counter())
        for r in rows_:
            g = groups[key(r)]
            g["files"] += 1
            g["encoded"] += r["status"] == "ok"
            if r["analyzed"]:
                g["analyzed"] += 1
                g["subframes"] += r["subframes"]
                g["lpc"] += r["lpc"]
                g["arithmetic"] += r["arithmetic"] or r["arithmeticFinding"]
                g["noLpcFlag"] += r["lpcStat"] is None
        return groups

    def show(title, groups):
        lines = [title]
        for key, g in sorted(groups.items(), key=lambda kv: str(kv[0])):
            lines.append(f"  {str(key):40s} files {g['files']:5d} encoded {g['encoded']:5d} analyzed {g['analyzed']:5d} subframes {g['subframes']:8d} LPC {g['lpc']} arithmetic {g['arithmetic']} files without the LPC flag {g['noLpcFlag']}")
        return lines

    statuses = collections.Counter(r["status"] for r in rows)
    lines = [f"{len(rows)} files; status {dict(statuses)}", f"analyzed {sum(r['analyzed'] for r in rows)}; subframes {sum(r.get('subframes', 0) for r in rows)}; with an LPC filter {sum(r.get('lpc', 0) for r in rows)}; with arithmetic coding "
             f"{sum(r.get('arithmetic', 0) for r in rows)} (finding in {sum(bool(r.get('arithmeticFinding')) for r in rows)} files); flagged files {sum(bool(r.get('lpc') or r.get('arithmetic') or r.get('arithmeticFinding')) for r in rows)}"]
    lines += show("per signal type", tally(rows, lambda r: (r["signal"] or "?").split("-")[0]))
    lines += show("per level and relation", tally(rows, lambda r: "-".join((r["signal"] or "?").split("-")[1:])))
    lines += show("per format", tally(rows, lambda r: r["format"]))
    lines += show("per setting", tally(rows, lambda r: r["job"]))
    odd = [r["file"] for r in rows if r["analyzed"] and r["findings"] and any(c.endswith("invalid") for c in r["findings"])]
    lines.append(f"files with an invalid frame: {len(odd)} {odd[:5]}")
    (out / "summary.txt").write_text("\n".join(lines) + "\n", encoding="utf-8")
    print("\n".join(lines[:2] + lines[2:60]))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
