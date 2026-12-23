#!/usr/bin/env python3
"""Experiment: the distribution's opusenc over the same signals, the modes read from the Ogg packets. Usage: opusenc_run.py WORK OUT (after opus_run.py)."""
import itertools
import pathlib
import subprocess
import sys
from concurrent.futures import ThreadPoolExecutor


def packets(data):
    at, pending = 0, b""
    while at < len(data):
        segments = data[at + 27:at + 27 + data[at + 26]]
        body = at + 27 + len(segments)
        for s in segments:
            pending += data[body:body + s]
            body += s
            if s < 255:
                yield pending
                pending = b""
        at = body


def modes(path):
    return ["SHC"[0 if p[0] >> 3 < 12 else 1 if p[0] >> 3 < 16 else 2] for p in list(packets(path.read_bytes()))[2:]]


def main(work, out):
    version = subprocess.run(["opusenc", "--version"], capture_output=True, text=True).stdout.splitlines()[0]
    scratch = work / "opusenc"
    scratch.mkdir(exist_ok=True)
    pcm = sorted(work.glob("*.s16"))
    jobs = list(itertools.product(pcm, ("--vbr", "--cvbr", "--hard-cbr"), ("", "--speech", "--music"), [*range(6, 41, 2), 48, 64], (20,)))

    def run(item):
        number, (source, rc, tune, bitrate, frame) = item
        channels = 1 if source.stem.endswith("1ch") else 2
        path = scratch / f"{number}.opus"
        args = ["opusenc", "--quiet", "--raw", "--raw-rate", "48000", "--raw-chan", str(channels), rc, "--bitrate", str(bitrate), "--framesize", str(frame), "--serial", "1"] + ([tune] if tune else [])
        subprocess.run([*args, str(source), str(path)], check=True, capture_output=True)
        m = modes(path)
        pairs = list(zip(m, m[1:]))
        row = (pairs.count(("S", "C")), pairs.count(("C", "S")), len(set(m)), path.stat().st_size)
        path.unlink()
        return source.name, rc, tune, bitrate, frame, row, args[1:]

    with ThreadPoolExecutor(4) as pool:
        results = list(pool.map(run, enumerate(jobs)))
    with (out / "matrix-opusenc.tsv").open("w") as f:
        f.write(f"# {version}\nsignal\trc\ttune\tkbps\tframe_ms\tsilk_to_celt\tcelt_to_silk\tmodes\tbytes\n")
        for source, rc, tune, bitrate, frame, row, _ in results:
            f.write("\t".join(map(str, (source, rc, tune, bitrate, frame, *row))) + "\n")
    hits = [r for r in results if r[5][0] + r[5][1]]
    print(version, "encodes", len(results), "with a direct switch", len(hits), "with both", sum(1 for r in hits if r[5][0] and r[5][1]), "with three modes", sum(1 for r in results if r[5][2] == 3))
    for label, pick in (("direct", hits), ("both", [r for r in hits if r[5][0] and r[5][1]]), ("three", [r for r in hits if r[5][2] == 3])):
        if pick:
            source, rc, tune, bitrate, frame, row, args = min(pick, key=lambda r: r[5][3])
            subprocess.run(["opusenc", *args, str(work / source), str(out / "files" / f"opusenc-{label}.opus")], check=True, capture_output=True)
            (out / "files" / f"opusenc-{label}.txt").write_text(f"{version}: opusenc {' '.join(args)} {source} (whole 6 s; {row})\n")


if __name__ == "__main__":
    main(pathlib.Path(sys.argv[1]), pathlib.Path(sys.argv[2]))
