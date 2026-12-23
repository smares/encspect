#!/usr/bin/env python3
"""Compares the analyzer's samples of the encodes of windows-wma-formats.yml with those of Microsoft's decoder (docs/development.md, "WMA audio
beside video"). Needs numpy.

    python3 compare_wma_format_pcm.py <Encspect.PcmDump.dll> <result.jsonl> <files folder> <PCM folder>...

The PCM folders hold `wma-decode-probe wma-pcm`'s <file>.wma.f32, the files folder the .wma files at the same place (none, cbr, quality; the PCM
folder none-av belongs to none). A record per file: the samples of both, the largest difference and the RMS of the difference in steps of 16 bits,
and, for each stretch the analyzer's decoder leaves out, how well Microsoft's samples there follow the encoder's input: the signal-to-noise ratio
in dB in the stretch and in the rest of the file. A decoder that conceals the stretch is far worse in it; one that decodes it is not.
"""

import collections
import json
import math
import pathlib
import subprocess
import sys
import tempfile

import numpy as np

LEAD = 4096  # samples after a gap that may still lack the overlap before them
SIGNALS = pathlib.Path(__file__).resolve().parent.parent / "wma_signals.py"


def source(name, channels, rate, bits, seconds, folder):
    path = folder / f"{name}-{channels}-{rate}-{bits}.wav"
    if not path.exists():
        subprocess.run([sys.executable, str(SIGNALS), str(path), "--channels", str(channels), "--rate", str(rate), "--bits", str(bits), "--seconds", str(seconds), "--kind", name], check=True)
    data = path.read_bytes()
    at = data.index(b"data") + 8
    raw = np.frombuffer(data[at:at + (len(data) - at) // (bits // 8 * channels) * (bits // 8 * channels)], np.uint8).reshape(-1, bits // 8)
    wide = np.zeros((len(raw), 4), np.uint8)
    wide[:, 4 - bits // 8:] = raw
    return (wide.copy().view("<i4").ravel() / 2.0**31).reshape(-1, channels)


def ratio(reference, samples):
    noise = float(np.mean((reference - samples) ** 2))
    return None if noise == 0 or not len(samples) else round(10 * math.log10(max(float(np.mean(reference ** 2)), 1e-20) / noise), 1)


def compare(stream, ours, theirs, original):
    first = stream["runs"][0][0]
    out = {"samples": len(ours), "microsoft": len(theirs), "runs": len(stream["runs"])}
    covered = np.zeros(len(theirs), bool)
    at, worst, energy, count, moved, places = 0, 0.0, 0.0, 0, 0, []
    for start, length in stream["runs"]:
        p = start - first + moved
        if start != first:
            # the frames a reader skips up to the next packet are not in the positions: look for the run in Microsoft's samples
            part = ours[at + LEAD:at + LEAD + 2048]
            shifts = [m for m in range(0, 65536, 64) if p + m + LEAD + len(part) <= len(theirs)]
            if len(part) and shifts:
                shift = min(shifts, key=lambda m: float(np.abs(part - theirs[p + m + LEAD:p + m + LEAD + len(part)]).sum()))
                p, moved = p + shift, moved + shift
        n = min(length, len(theirs) - p)
        if n > 0:
            d = (ours[at:at + n].astype(np.float64) - theirs[p:p + n]) * 32768
            worst, energy, count = max(worst, float(np.abs(d).max())), energy + float((d * d).sum()), count + d.size
            covered[p:p + n] = True
            places += [int(x) + p for x in np.flatnonzero(np.abs(d).max(axis=1) >= 0.5)]
        at += length
    out["largest"], out["rms"] = round(worst, 4), round(math.sqrt(energy / count), 5) if count else None
    if places:
        # samples at least half a step apart: the first, the last, how many, and how many more than two frames before the end
        frame = 2048 if stream["sampleRate"] > 22050 else 1024 if stream["sampleRate"] > 16000 else 512
        out["apart"] = [places[0], places[-1], len(places)]
        out["apart before the end"] = sum(x < len(theirs) - 2 * frame for x in places)
    edges = np.flatnonzero(np.diff(np.concatenate(([1], covered.astype(int), [1]))))
    gaps = [(int(a), int(b)) for a, b in zip(edges[::2], edges[1::2])]
    if gaps and original is not None:
        n = min(len(original), len(theirs))
        out["rest dB"] = ratio(original[:n][covered[:n]], theirs[:n][covered[:n]])
        out["gaps"] = [{"at": a, "samples": b - a, "dB": ratio(original[a:min(b, n)], theirs[a:min(b, n)])} for a, b in gaps]
    return out


def main(argv):
    if len(argv) < 5:
        print(__doc__)
        return 2
    dump, result, files = argv[1], pathlib.Path(argv[2]), pathlib.Path(argv[3])
    formats = {}
    for line in (files / "encodes.jsonl").read_text(encoding="utf-8").splitlines():
        r = json.loads(line)
        formats[r["File"]] = r
    totals = collections.defaultdict(list)
    with result.open("w", encoding="utf-8") as out, tempfile.TemporaryDirectory() as signals:
        for folder in map(pathlib.Path, argv[4:]):
            place = folder.name.removesuffix("-av")
            for pcm in sorted(folder.glob("*.f32")):
                name = f"{place}/{pcm.name.removesuffix('.f32')}"
                f = formats[name]["Format"]
                row = {"file": name, "folder": folder.name, "tag": f["Tag"], "marked": f["IsMarked"], "word": f["CodecData"][-4:], "name": f["Name"].strip()}
                with tempfile.TemporaryDirectory() as work:
                    done = subprocess.run(["dotnet", dump, work, str(files / name)], capture_output=True, text=True)
                    note = next(pathlib.Path(work).glob("*.json"), None)
                    streams = json.loads(note.read_text())["streams"] if note else []
                    if not streams or not streams[0]["runs"]:
                        row["error"] = f"not decoded: {done.stdout[-200:]}{done.stderr[-200:]}"
                    else:
                        s = streams[0]
                        kind = "<i2" if s["format"] == "int16" else "<f4"
                        ours = np.fromfile(pathlib.Path(work) / s["pcm"], kind).reshape(-1, s["channels"])
                        if kind == "<i2":
                            ours = ours / 32768.0
                        theirs = np.fromfile(pcm, "<f4").reshape(-1, s["channels"]).astype(np.float64)
                        original = source(formats[name]["Kind"], f["Channels"], f["Rate"], f["Bits"], f["Seconds"], pathlib.Path(signals)) if len(s["runs"]) > 1 or s["samples"] != len(theirs) else None
                        row.update(compare(s, ours, theirs, original))
                out.write(json.dumps(row) + "\n")
                totals[folder.name, row["tag"], row["marked"], row["word"] if row["tag"] == "0x0162" else ""].append(row)
                if row.get("gaps") or "error" in row or row["samples"] != row["microsoft"]:
                    print(json.dumps(row))
    for key, rows in sorted(totals.items()):
        read = [r for r in rows if "largest" in r]
        print(*key, f"{len(rows)} files, {len(rows) - len(read)} not decoded, {sum(r['samples'] != r['microsoft'] for r in read)} of another length, "
              f"{sum(r['largest'] < 0.5 for r in read)} within half a 16-bit step, {sum(not r.get('apart before the end') for r in read)} but for the last two frames, largest difference {max((r['largest'] for r in read), default=None)}, "
              f"largest RMS {max((r['rms'] or 0 for r in read), default=None)}")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
