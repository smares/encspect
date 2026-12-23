#!/usr/bin/env python3
"""Figures of Microsoft's WMA Voice decoder on the public files of tests/conformance/wmavoice-samples.json that differ from FFmpeg's output (a tilt correction flag or a packet's end longer than 256 bytes), and on
voice-cache-overflow.asf, the one file whose tail and spillover together pass 256 bytes. Run by windows-wma-decode.yml.

    python3 scripts/fixtures/windows/voice_public_figures.py <probe.exe> <Encspect.PcmDump.dll> <work folder>

The public files are downloaded into the work folder and no sample of them leaves the runner: the output is each file's SHA-256, the sample counts, the SHA-256 of Microsoft's samples and ratios in decibels of
Microsoft's samples over their difference from the analyzer's and ffmpeg's, at 16 bits, whole and counted over blocks of 480 samples below 10 dB. Standard library only.
"""

import array
import hashlib
import json
import math
import pathlib
import subprocess
import sys

ROOT = pathlib.Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / "scripts" / "fixtures"))

import check_wmavoice_samples as voice  # noqa: E402
import downloads  # noqa: E402

FILES = ["streaming_CBR-11K.wma", "webserv-prog_CBR-11K.wma", "streaming_CBR-19K-timecomp.wma"]
BLOCK = 480


def floats(path):
    values = array.array("f")
    values.frombytes(pathlib.Path(path).read_bytes())
    return values


def sixteen(values):
    return [min(32767, max(-32768, round(x * 32768))) for x in values]


def ratio(reference, other):
    signal = sum(x * x for x in reference)
    noise = sum((x - y) ** 2 for x, y in zip(reference, other))
    return 10 * math.log10(max(signal, 1) / max(noise, 1e-9))


def figures(theirs, other):
    n = min(len(theirs), len(other))
    low = sum(1 for at in range(0, n, BLOCK) if ratio(theirs[at:at + BLOCK], other[at:at + BLOCK]) < 10)
    return f"{ratio(theirs[:n], other[:n]):.1f} dB, {low} blocks below 10 dB"


def main():
    probe, dump, work = sys.argv[1], sys.argv[2], pathlib.Path(sys.argv[3])
    work.mkdir(parents=True, exist_ok=True)
    manifest = json.loads(voice.MANIFEST.read_text(encoding="utf-8"))
    paths = []
    for sample in manifest["samples"]:
        if sample["file"] in FILES:
            downloads.fetch(voice.addresses(sample), sample["sha256"], work / sample["file"])
            paths.append(work / sample["file"])
    paths.append(ROOT / "tests" / "fixtures" / "asf" / "voice-cache-overflow.asf")
    for path in paths:
        theirs_folder, ours_folder = work / (path.name + ".microsoft"), work / (path.name + ".analyzer")
        subprocess.run([probe, "wma-pcm", str(theirs_folder), str(path)], check=False, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        subprocess.run(["dotnet", dump, str(ours_folder), str(path)], check=True, stdout=subprocess.DEVNULL)
        stream = json.loads(next(ours_folder.glob("*.pcm.json")).read_text(encoding="utf-8"))["streams"][0]
        ours = sixteen(floats(ours_folder / stream["pcm"]))
        ffmpeg = work / (path.name + ".ffmpeg.f32")
        subprocess.run(["ffmpeg", "-v", "quiet", "-y", "-i", str(path), "-f", "f32le", "-ac", "1", str(ffmpeg)], check=False)
        reference = sixteen(floats(ffmpeg))
        record = theirs_folder / (path.name + ".f32")
        print(f"{path.name}: sha256 {hashlib.sha256(path.read_bytes()).hexdigest()}")
        if not record.exists():
            print("  Microsoft's decoder wrote nothing")
            continue
        theirs = sixteen(floats(record))
        print(f"  samples: Microsoft {len(theirs)}, the analyzer {len(ours)}, ffmpeg {len(reference)}; runs {stream['runs'][:4]}; Microsoft's samples sha256 {hashlib.sha256(record.read_bytes()).hexdigest()}")
        print(f"  Microsoft against the analyzer: {figures(theirs, ours)}; against ffmpeg: {figures(theirs, reference)}")


if __name__ == "__main__":
    main()
