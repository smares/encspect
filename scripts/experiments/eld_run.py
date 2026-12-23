#!/usr/bin/env python3
"""Experiment: runs eld_encode over formats, inputs, rates and bitrates. Usage: eld_run.py <dir with pcm/> (the out directory of macos_aac_support.py signals)."""
import json
import pathlib
import subprocess
import sys

out = pathlib.Path(sys.argv[1]).resolve()
binary = out / "eld_encode"
(out / "enc").mkdir(exist_ok=True)
attempts = (out / "attempts.jsonl").open("w")
info = subprocess.run([str(binary), "info"], capture_output=True, text=True)
(out / "encoder-info.jsonl").write_text(info.stdout)
print(info.stdout, flush=True)

# input, output channels, output rates (0: the converter's own choice)
INPUTS = [("st48h", 2, [0, 48000, 44100, 32000, 24000, 22050, 16000]), ("st44h", 2, [0, 44100, 22050]), ("st44h", 1, [0, 44100]), ("mono44h", 1, [0, 44100, 22050]), ("st22", 2, [22050])]
BITRATES = [0, 16000, 24000, 32000, 48000, 64000, 96000, 128000]
done = {}


def run(source, fmt, rate, channels, bitrate, mode):
    name = f"{fmt}-{source}-{channels}ch-r{rate}-b{bitrate}-{mode}"
    prefix = out / "enc" / name
    r = subprocess.run([str(binary), "encode", f"pcm/{source}.wav", fmt, str(rate), str(channels), str(bitrate), mode, f"enc/{name}"], cwd=out, capture_output=True, text=True, timeout=60)
    line = r.stdout.strip().split("\n")[-1] if r.stdout.strip() else json.dumps({"output": f"enc/{name}"})
    try:
        record = json.loads(line)
    except ValueError:
        record = {"output": f"enc/{name}", "unparsed": line}
    record["exit"] = r.returncode
    record["stderr"] = r.stderr[-500:]
    attempts.write(json.dumps(record) + "\n")
    attempts.flush()
    # keep one set of files per distinct result (same units and cookie)
    if record.get("packets"):
        key = (prefix.with_suffix(".cookie").read_bytes(), prefix.with_suffix(".units").read_bytes())
        if key in done:
            for p in (out / "enc").glob(name + ".*"):
                p.unlink()
            record["sameAs"] = done[key]
            attempts.write(json.dumps({"output": f"enc/{name}", "sameAs": done[key]}) + "\n")
        else:
            done[key] = name
    return record


for fmt in ("aacg", "aacf", "aace"):
    for source, channels, rates in INPUTS:
        for rate in rates:
            for bitrate in BITRATES:
                run(source, fmt, rate, channels, bitrate, "default")
    for mode in ("cbr", "abr", "cvbr", "vbr"):
        run("st48h", fmt, 0, 2, 0 if mode == "vbr" else 48000, mode)
print(len(done), "distinct encodes")
