#!/usr/bin/env python3
"""Finds where each decoder starts Huffman region 1 in the mixed blocks of MPEG-2 and MPEG-2.5 (docs/formats/mpeg-audio.md, "Mixed blocks and region 1"):

    probe_mixed_region1.py [--pcmdump CMD]

For each sampling frequency and each candidate line it writes a mono stream whose mixed blocks hold 100 pairs of the values 0 and 1 (make_layer3_fixtures.mixed_region_frames), coded with
Huffman table 1 below the line and table 2 above it, and the same stream coded with table 1 throughout. A decoder whose region 1 starts at the line decodes the first like the second; one
whose region 1 starts elsewhere reads the pairs between the two starts with the wrong table and loses its place, so its output differs. The table printed is the candidate lines at
which each decoder (FFmpeg, mpg123, madplay, minimp3 and the analyzer through PcmDump) matches. The decoders are black boxes. Not run in CI (it needs the five tools).
"""

import argparse
import array
import pathlib
import shlex
import subprocess
import sys
import tempfile

HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import make_layer3_fixtures as m  # noqa: E402
import minimp3_tool  # noqa: E402

ROOT = HERE.parents[1]
DEFAULT_PCMDUMP = "dotnet " + str(ROOT / "tests" / "Encspect.PcmDump" / "bin" / "Release" / "net10.0" / "Encspect.PcmDump.dll")
CASES = [("2", 22050, 24, [36, 48, 54, 60, 72, 96, 108]), ("2.5", 11025, 16, [36, 48, 54, 72, 108]), ("2.5", 12000, 16, [36, 48, 54, 72, 108]),
         ("2.5", 8000, 16, [36, 48, 54, 64, 72, 96, 108, 144])]
TOOLS = ("ffmpeg", "mpg123", "madplay")


def floats(data):
    values = array.array("f")
    values.frombytes(data[: len(data) // 4 * 4])
    return values


def decode(tool, path, binary, pcmdump, work):
    if tool == "ffmpeg":
        return floats(subprocess.run(["ffmpeg", "-v", "error", "-nostdin", "-flags2", "+skip_manual", "-c:a", "mp3float", "-i", str(path), "-f", "f32le", "-"], capture_output=True).stdout)
    if tool == "mpg123":
        return floats(subprocess.run(["mpg123", "-q", "-e", "f32", "--no-gapless", "-s", "-m", str(path)], capture_output=True).stdout)
    if tool == "madplay":
        raw = work / "madplay.raw"
        subprocess.run(["madplay", "-q", "-m", "-d", "-b", "16", "-o", f"raw:{raw}", str(path)], capture_output=True)
        samples = array.array("h")
        samples.frombytes(raw.read_bytes())
        return array.array("f", (v / 32768 for v in samples))
    if tool == "minimp3":
        target = work / "minimp3.f32"
        minimp3_tool.decode_pcm(binary, path, target)
        return floats(target.read_bytes())
    dump = work / "dump"
    subprocess.run(shlex.split(pcmdump) + [str(dump), str(path)], capture_output=True, check=True)
    return floats(next(dump.glob("*.pcm")).read_bytes())


def same(a, b):
    count = min(len(a), len(b))
    return count > 0 and abs(len(a) - len(b)) < 2000 and all(abs(a[i] - b[i]) < 1e-5 for i in range(count))


def main():
    parser = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    parser.add_argument("--pcmdump", default=DEFAULT_PCMDUMP)
    args = parser.parse_args()
    binary = minimp3_tool.build_pcm()
    print("rate     " + " ".join(f"{t:>8}" for t in (*TOOLS, "minimp3", "analyzer")))
    with tempfile.TemporaryDirectory() as temp:
        for version, rate, bitrate, lines in CASES:
            found = {t: [] for t in (*TOOLS, "minimp3", "analyzer")}
            reference = {}
            variants = [(0, "reference")] + [(line, str(line)) for line in lines]
            for line, name in variants:
                work = pathlib.Path(temp) / f"{rate}-{name}"
                work.mkdir()
                path = work / "probe.mp3"
                path.write_bytes(b"".join(f.bytes() for f in m.pack(m.mixed_region_frames(version, rate, bitrate, line, reference=name == "reference"))))
                for tool in found:
                    out = decode(tool, path, binary, args.pcmdump, work)
                    if name == "reference":
                        reference[tool] = out
                    elif same(out, reference[tool]):
                        found[tool].append(line)
            print(f"{rate:>6} " + " ".join(f"{','.join(map(str, found[t])) or '-':>8}" for t in found))


if __name__ == "__main__":
    main()
