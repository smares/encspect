#!/usr/bin/env python3
"""Experiment: the matrix over libopus versions. Usage: opus_run.py WORK OUT name=binary [name=binary ...]"""
import collections
import gzip
import itertools
import json
import math
import pathlib
import random
import struct
import subprocess
import sys
import time
from concurrent.futures import ThreadPoolExecutor

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1] / "fixtures"))
import wma_signals  # noqa: E402
from make_measurement_fixtures import music_notes, pink  # noqa: E402

RATE = 48000
SECONDS = 6
COLUMNS = ["id", "bytes", "silk", "hybrid", "celt", "silk_to_celt", "celt_to_silk", "first_s2c", "bytes_at_s2c", "first_c2s", "bytes_at_c2s", "first_all", "bytes_at_all", "packets", "runs"]


def sources():
    n = RATE * SECONDS
    speech = list(wma_signals.speech(RATE, SECONDS))
    speech2 = list(wma_signals.speech(RATE, SECONDS + 1))[RATE // 3:][:n]
    music = music_notes(RATE, n, -18.0, 14)
    music2 = music_notes(RATE, n, -18.0, 15)
    noise = pink(n, 301, -24.0, tone_db=-200.0, rate=RATE)

    def alternate(a, b, seconds):
        step = int(RATE * seconds)
        return [(a if (i // step) % 2 == 0 else b)[i] for i in range(n)]

    quiet = [0.0] * n
    result = {}
    for name, left, right in [
            ("speech", speech, speech2), ("music", music, music2),
            ("speech-music", alternate(speech, music, 2), alternate(speech2, music2, 2)),
            ("music-speech", alternate(music, speech, 2), alternate(music2, speech2, 2)),
            ("speech-music-1s", alternate(speech, music, 1), alternate(speech2, music2, 1)),
            ("speech-noise", alternate(speech, noise, 1.5), alternate(speech2, noise, 1.5)),
            ("speech-silence-music", alternate(speech, alternate(quiet, music, 4), 2), alternate(speech2, alternate(quiet, music2, 4), 2))]:
        result[name] = (left, right)
    return result


def pcm(values):
    return b"".join(struct.pack("<h", max(-32768, min(32767, math.floor(v * 32768 + 0.5)))) for v in values)


def write_sources(work):
    files = {}
    for name, (left, right) in sources().items():
        for channels in (1, 2):
            path = work / f"{name}-{channels}ch.s16"
            if channels == 1:
                path.write_bytes(pcm(left))
            else:
                path.write_bytes(pcm([v for pair in zip(left, right) for v in pair]))
            files[name, channels] = path
    return files


def jobs(files, full):
    bitrates = [b * 1000 for b in list(range(6, 33)) + list(range(36, 65, 4))]
    base = [k for k in files if k[0] not in ("speech-silence-music", "speech-music-1s")]
    for (name, channels), app, rc, bitrate, frame, complexity in itertools.product(base, ("voip", "audio"), ("vbr", "cvbr", "cbr"), bitrates if full else bitrates[::2], (10, 20, 40, 60), (0, 5, 10) if full else (10,)):
        yield "matrix", name, channels, app, rc, bitrate, frame, complexity, "const"
    for (name, channels), rc, bitrate, frame, complexity in itertools.product(base, ("vbr", "cbr"), bitrates[::3], (10, 20, 60), (0, 10)):
        yield "lowdelay", name, channels, "lowdelay", rc, bitrate, frame, complexity, "const"
    schedules = [f"{kind}:{lo}000:{hi}000:{every}" for kind, every in (("alt", 1), ("alt", 3), ("step", 3)) for lo, hi in ((8, 24), (12, 32), (12, 64), (16, 48), (6, 64), (20, 40), (32, 12), (48, 16), (64, 8))]
    for (name, channels), app, rc, frame, schedule in itertools.product(list(files), ("voip", "audio"), ("vbr", "cbr"), (20, 60), schedules):
        yield "bitrate-change", name, channels, app, rc, 24000, frame, 10, schedule
    for (name, channels), app, rc, bitrate, frame, schedule in itertools.product(list(files), ("voip", "audio"), ("vbr", "cbr"), bitrates[2::3], (20,), ("sig:1", "sig:3", "voice", "music", "wb")):
        yield "signal-or-bandwidth", name, channels, app, rc, bitrate, frame, 10, schedule


def main(work, out, binaries):
    files = write_sources(work)
    print("sources written", flush=True)
    start = time.monotonic()
    for spec, minutes in zip(binaries, (28, 34)):
        version, binary = spec.split("=")
        table = {f"j{index}": job for index, job in enumerate(jobs(files, spec == binaries[0]))}
        lines = {i: f"{i} {files[j[1], j[2]]} {j[2]} {j[3]} {j[4]} {j[5]} {j[6]} {j[7]} {j[8]}\n" for i, j in table.items()}
        ids = list(lines)
        random.Random(1).shuffle(ids)  # a run that reaches its deadline leaves a uniform sample
        chunks = [ids[k::256] for k in range(256)]
        print(version, len(lines), "jobs", flush=True)

        def run(chunk):
            if time.monotonic() - start > minutes * 60:
                return ""
            return subprocess.run([binary], input="".join(lines[i] for i in chunk), capture_output=True, text=True, check=True).stdout

        with ThreadPoolExecutor(4) as pool:
            rows = [dict(zip(COLUMNS, row.split("\t"))) for text in pool.map(run, chunks) for row in text.splitlines()]
        rows.sort(key=lambda r: int(r["id"][1:]))
        print(version, "ran", len(rows), "of", len(lines), "after", int(time.monotonic() - start), "s", flush=True)
        report(version, binary, rows, table, lines, files, out)


def report(version, binary, rows, table, lines, files, out):
    head = ["group", "signal", "channels", "application", "rate_control", "bitrate", "frame_ms", "complexity", "schedule"]
    with gzip.open(out / f"matrix-{version}.tsv.gz", "wt") as f:
        f.write("\t".join(head + COLUMNS) + "\n")
        for r in rows:
            f.write("\t".join(map(str, table[r["id"]])) + "\t" + "\t".join(r[c] for c in COLUMNS) + "\n")
    # summary: files with a direct switch, by every axis
    summary = {"encodes": len(rows)}
    for label, test in (("silk_to_celt", lambda r: int(r["silk_to_celt"]) > 0), ("celt_to_silk", lambda r: int(r["celt_to_silk"]) > 0),
                        ("both_directions", lambda r: int(r["silk_to_celt"]) > 0 and int(r["celt_to_silk"]) > 0),
                        ("all_three_modes", lambda r: int(r["first_all"]) >= 0),
                        ("all_three_and_direct", lambda r: int(r["first_all"]) >= 0 and int(r["silk_to_celt"]) + int(r["celt_to_silk"]) > 0)):
        hits = [r for r in rows if test(r)]
        axes = {a: collections.Counter(str(table[r["id"]][k]) for r in hits) for k, a in enumerate(head)}
        summary[label] = {"count": len(hits), "by": axes}
    (out / f"summary-{version}.json").write_text(json.dumps(summary, indent=1))
    print(version, json.dumps({k: v["count"] for k, v in summary.items() if k != "encodes"}), "of", len(rows), flush=True)

    # the smallest files: the stream cut 10 packets after the event
    def cut(r, at):
        return min(int(r["packets"]), at + 10)

    def size(r, at_bytes, at):
        return at_bytes + (cut(r, at) - at - 1) * int(r["bytes"]) // int(r["packets"])

    wanted = {
        "s2c": lambda r: (int(r["first_s2c"]), int(r["bytes_at_s2c"])) if int(r["first_s2c"]) >= 0 else None,
        "c2s": lambda r: (int(r["first_c2s"]), int(r["bytes_at_c2s"])) if int(r["first_c2s"]) >= 0 else None,
        "both": lambda r: max((int(r["first_s2c"]), int(r["bytes_at_s2c"])), (int(r["first_c2s"]), int(r["bytes_at_c2s"]))) if int(r["first_s2c"]) >= 0 and int(r["first_c2s"]) >= 0 else None,
        "three": lambda r: (int(r["first_all"]), int(r["bytes_at_all"])) if int(r["first_all"]) >= 0 and int(r["silk_to_celt"]) + int(r["celt_to_silk"]) > 0 else None,
    }
    chosen = []
    for label, event in wanted.items():
        for group in ("matrix", "bitrate-change", "signal-or-bandwidth"):
            for channels in (1, 2):
                for rc in ("vbr", "cbr"):
                    found = [(size(r, e[1], e[0]), int(r["id"][1:]), r, e) for r in rows for e in [event(r)]
                             if e and table[r["id"]][0] == group and table[r["id"]][2] == channels and table[r["id"]][4] == rc]
                    # the switch must be in the file as written, so the cut is after the event
                    if not found:
                        continue
                    _, _, r, (at, _) = min(found)
                    name = f"{label}-{group}-{channels}ch-{rc}-{version}"
                    path = out / "files" / f"{name}.opus"
                    subprocess.run([binary, "write", str(path), str(cut(r, at))], input=lines[r["id"]], text=True, check=True)
                    job = dict(zip(head, table[r["id"]]))
                    chosen.append({"file": path.name, "library": version, "event": label, **job, "packets_written": cut(r, at), "event_packet": at, "bytes": path.stat().st_size, "runs": r["runs"]})
    with (out / "chosen.jsonl").open("a") as f:
        for c in chosen:
            f.write(json.dumps(c) + "\n")


if __name__ == "__main__":
    work, out = pathlib.Path(sys.argv[1]), pathlib.Path(sys.argv[2])
    work.mkdir(parents=True, exist_ok=True)
    (out / "files").mkdir(parents=True, exist_ok=True)
    main(work, out, sys.argv[3:])
