#!/usr/bin/env python3
"""Compares the files of the WMA encoder matrix with the default encode of the same input (docs/development.md, "WMA encoder properties").

    python3 compare_wma_encoder_matrix.py <analyzer> <artifact folder> <out folder>

The artifact folder holds the unpacked artifacts of windows-wma-encoder-matrix.yml (any depth): `wma/<file>.wma` and `records/<file>.wma.json`. Runs the analyzer's CLI (--json) on every file
(the reports are kept in <out>/reports and reused), takes from each report the format data of the stream, the codec's Statistics node and a census of the per-frame fields that differ between
settings (Lossless: arithmetic coding, recursive and multichannel filters, LPC, raw PCM; Professional: extended header, postprocessing transform, channel transform; Standard: mid/side, noise
substitution), and lists per job, against the file of the same codec, format and signal with the job `base`, what differs. Writes <out>/compare.json and <out>/compare.txt. Standard library only.
"""

import collections
import json
import pathlib
import subprocess
import sys

CENSUS = {
    "Uses Arithmetic Coding", "Has Recursive Filter", "Has Multichannel Filter", "LPC Filter", "Is Raw PCM Subframe", "Uses Mid/Side Stereo", "Recursive Filter Parameters",
    "Cascaded Filters", "Zero Low Bits", "Extended Header", "Has Postprocessing Transform", "Vector Coefficients", "Coefficients Sent", "Channel Group", "Dynamic Range Gain", "Trim",
    "Uses Noise Substitution", "Exponents Sent", "Is Seekable Subframe", "Is Spliced",
}
SKIP = {"Object ID", "Object Size", "File ID", "Creation Date", "Send Time", "Play Duration"}


def flat(node, path, out, census):
    name = node.get("name", "")
    value = node.get("value")
    if isinstance(value, dict):
        value = value.get("text", json.dumps(value, sort_keys=True))
    if name in CENSUS:
        census[name + " = " + str(value)] += 1
    here = path + "/" + name
    if out is not None and name not in SKIP:
        out[here] = value
    for child in node.get("children", []):
        flat(child, here, out, census)


def find(node, name):
    if node.get("name") == name:
        return node
    for child in node.get("children", []):
        found = find(child, name)
        if found:
            return found
    return None


def features(report):
    top = report[0]
    result = {}
    census = collections.Counter()
    spec = find(top["root"], "Type-Specific Data")
    if spec:
        flat(spec, "format", result, collections.Counter())
    codec = None
    data = find(top["root"], "Data Object")
    for child in (data or {}).get("children", []):
        if child.get("name", "").startswith("Windows Media Audio"):
            codec = child
    if codec:
        for child in codec.get("children", []):
            if child["name"] == "Statistics":
                flat(child, "stats", result, collections.Counter())
            elif child["name"] in ("Frames", "Superframes", "Packets"):
                flat(child, child["name"], None, census)
    result["findings"] = sorted({f["code"] for f in top.get("findings", [])})
    return result, census


def analyze(analyzer, wma, reports):
    cache = reports / (wma.name + ".json")
    if not cache.exists():
        run = subprocess.run([analyzer, str(wma), "--json"], capture_output=True, text=True)
        cache.write_text(run.stdout, encoding="utf-8")
    try:
        return json.loads(cache.read_text(encoding="utf-8"))
    except json.JSONDecodeError:
        return None


def diff(base, other):
    changes = []
    for key in sorted(set(base) | set(other)):
        if key.startswith("stats/") and (key.endswith("/Duration") or "Container" in key):
            continue
        if base.get(key) != other.get(key):
            changes.append(f"{key}: {base.get(key)} -> {other.get(key)}")
    return changes


def main(argv):
    if len(argv) != 4:
        print(__doc__)
        return 2
    analyzer, root, out = argv[1], pathlib.Path(argv[2]), pathlib.Path(argv[3])
    reports = out / "reports"
    reports.mkdir(parents=True, exist_ok=True)
    records = {}
    for path in root.rglob("records/*.json"):
        rec = json.loads(path.read_text(encoding="utf-8"))
        records[rec["file"]] = rec
    wmas = {p.name: p for p in root.rglob("wma/*.wma")}
    data = {}
    for name, rec in sorted(records.items()):
        entry = {"record": rec, "file": name}
        if name in wmas:
            report = analyze(analyzer, wmas[name], reports)
            if report:
                entry["features"], census = features(report)
                entry["census"] = dict(census)
        data[name] = entry
    groups = collections.defaultdict(dict)
    for name, e in data.items():
        r = e["record"]
        groups[(r.get("codec"), r.get("format"), r.get("signal"))][r.get("job")] = e
    summary = []
    lines = []
    for key, jobs in sorted(groups.items(), key=lambda kv: tuple(str(x) for x in kv[0])):
        base = jobs.get("base")
        for job, e in sorted(jobs.items()):
            r = e["record"]
            row = {"file": e["file"], "codec": key[0], "format": key[1], "signal": key[2], "job": job, "status": r.get("status"), "bytes": r.get("bytes")}
            if "features" in e and base and "features" in base and job != "base":
                changes = diff(base["features"], e["features"])
                census_new = sorted(k for k in e["census"] if k not in base["census"])
                census_gone = sorted(k for k in base["census"] if k not in e["census"])
                row["changes"] = changes
                row["censusNew"] = census_new
                row["censusGone"] = census_gone
            summary.append(row)
            changed = row.get("changes")
            lines.append(f"{e['file']}: {r.get('status')}" + (f"; {len(changed)} changed" if changed else "") + (f"; new {row['censusNew']}" if row.get("censusNew") else ""))
    (out / "compare.json").write_text(json.dumps(summary, indent=1) + "\n", encoding="utf-8")
    (out / "compare.txt").write_text("\n".join(lines) + "\n", encoding="utf-8")
    print(f"{len(summary)} files")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
