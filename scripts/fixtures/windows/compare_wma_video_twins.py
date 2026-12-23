#!/usr/bin/env python3
"""Compares WMA audio written beside a video stream with its audio-only twin (docs/development.md, "WMA audio beside video").

    python3 compare_wma_video_twins.py <analyzer> <result.jsonl> <twins folder> <other folder>...

Files of the same name are twins. Prints a line per file whose audio differs or that uses arithmetic coding or an LPC filter, and the
totals; writes a record per file: the audio stream's codec data, media objects, SHA-256 of their bytes, whether they equal the twin's, the video
stream's media objects and, for Lossless, the subframes, those with arithmetic coding and those with an LPC filter. Standard library only.
"""

import collections
import concurrent.futures
import hashlib
import json
import pathlib
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import asf_model  # noqa: E402
from count_wma_lossless_targeted import examine  # noqa: E402

TAGS = (0x160, 0x161, 0x162, 0x163, 0xA)


def streams(path):
    data = path.read_bytes()
    parsed = asf_model.parse(data)
    audio = next(s for s in parsed["streams"] if s.get("tag") in TAGS)
    payloads = [b"".join(data[o:o + n] for o, n in m[4]) for m in parsed["media_objects"] if m[0] == audio["number"]]
    others = sum(m[0] != audio["number"] for m in parsed["media_objects"])
    head = audio["tag"].to_bytes(2, "little") + audio["channels"].to_bytes(2, "little")
    at = data.index(head)
    size = int.from_bytes(data[at + 16:at + 18], "little")
    return {"tag": audio["tag"], "format": data[at:at + 18 + size].hex(), "objects": len(payloads), "bytes": sum(map(len, payloads)), "sha256": hashlib.sha256(b"".join(payloads)).hexdigest(),
            "videoObjects": others}


def row(analyzer, path):
    try:
        out = streams(path)
    except (StopIteration, ValueError, KeyError) as problem:
        return {"error": repr(problem)}
    if out["tag"] == 0x163:
        counts = examine(analyzer, path)
        out.update({k: counts.get(k) for k in ("analyzed", "frames", "subframes", "lpc", "arithmetic", "arithmeticFinding", "findings")})
    return out


def main(argv):
    if len(argv) < 5:
        print(__doc__)
        return 2
    analyzer, result, folders = argv[1], pathlib.Path(argv[2]), [pathlib.Path(a) for a in argv[3:]]
    files = [p for folder in folders for p in sorted(folder.glob("*.wma")) if p.stat().st_size]
    with concurrent.futures.ThreadPoolExecutor(4) as pool:
        rows = dict(zip(files, pool.map(lambda p: row(analyzer, p), files)))
    totals = collections.defaultdict(collections.Counter)
    with result.open("w", encoding="utf-8") as out:
        for path, r in rows.items():
            twin = rows.get(folders[0] / path.name)
            r["equalsTwin"] = None if twin is None or path.parent == folders[0] else r.get("sha256") == twin.get("sha256") and r.get("format") == twin.get("format")
            out.write(json.dumps({"folder": path.parent.name if path.parent.name != "wma" else path.parent.parent.name, "file": path.name, **r}) + "\n")
            t = totals[str(path.parent)]
            t["files"] += 1
            t["with video objects"] += bool(r.get("videoObjects"))
            t["equal to the twin"] += r["equalsTwin"] is True
            t["different from the twin"] += r["equalsTwin"] is False
            t["errors"] += "error" in r or r.get("analyzed") is False
            for name in ("subframes", "lpc", "arithmetic"):
                t[name] += r.get(name) or 0
            if r["equalsTwin"] is False or r.get("lpc") or r.get("arithmetic") or r.get("arithmeticFinding") or r.get("findings") or "error" in r:
                print(path, {k: v for k, v in r.items() if k not in ("format", "sha256")})
    for folder, t in totals.items():
        print(folder, dict(t))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
