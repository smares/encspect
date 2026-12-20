#!/usr/bin/env python3
"""Writes the AIFF-C fixtures libsndfile makes (tests/fixtures/aiff/external-libsndfile-*.aifc).

libsndfile's AIFF writer stores little-endian 24-bit and 32-bit integers under the compression types 42n1 and 23ni (libsndfile issue #1078 names them),
which no other tool the project uses writes. The files come from `sndfile-convert` of libsndfile 1.2.2 (Ubuntu 24.04's sndfile-programs), run as a
black box over a WAVE file of a deterministic sine signal written here; no libsndfile code is read or copied. The writer's output depends on its version,
so the files are committed and --manifests-only recomputes the manifests from them without the tool. Each manifest is worked out by aiff_model.py from the
file (its own reader, apart from the analyzer), plus the tool and its settings.

    python3 scripts/fixtures/make_external_libsndfile_aiff_fixtures.py [--manifests-only]
"""

import json
import pathlib
import subprocess
import sys
import tempfile

import aiff_model as m
import wav_model as w

ROOT = pathlib.Path(__file__).resolve().parents[2]
OUT = ROOT / "tests" / "fixtures" / "aiff"
TOOL = "sndfile-convert of libsndfile 1.2.2 (sndfile-programs package of Ubuntu 24.04)"

# name: (rate, channels, frames, bits, the sndfile-convert encoding option, the compression type libsndfile writes, the description).
FIXTURES = {
    "libsndfile-42n1-stereo-44100": (44100, 2, 300, 24, "-pcm24", "42n1", "A stereo AIFF-C file of little-endian 24-bit integers as libsndfile writes them, under the compression type 42n1: decoded as little-endian signed 24-bit PCM."),
    "libsndfile-23ni-stereo-44100": (44100, 2, 300, 32, "-pcm32", "23ni", "A stereo AIFF-C file of little-endian 32-bit integers as libsndfile writes them, under the compression type 23ni: decoded as little-endian signed 32-bit PCM."),
}


def wave_file(rate, channels, frames, bits):
    body = w.pcm("sine", rate, channels, frames, bits)
    fmt = w.fmt_body(1, channels, rate, bits)
    return w.riff([w.chunk("fmt ", fmt), w.chunk("data", body)])


def main():
    manifests_only = "--manifests-only" in sys.argv
    with tempfile.TemporaryDirectory() as folder:
        work = pathlib.Path(folder)
        for name, (rate, channels, frames, bits, option, kind, description) in FIXTURES.items():
            path = OUT / f"external-{name}.aifc"
            tool = TOOL
            old = path.with_name(f"external-{name}.expected.json")
            if manifests_only:
                tool = json.loads(old.read_text(encoding="utf-8"))["tool"] if old.exists() else TOOL
            else:
                (work / "in.wav").write_bytes(wave_file(rate, channels, frames, bits))
                result = subprocess.run(["sndfile-convert", option, "-endian=little", str(work / "in.wav"), str(work / "out.aifc")], capture_output=True, text=True)
                if result.returncode != 0:
                    raise SystemExit(f"sndfile-convert failed for {name}: {result.stderr}")
                path.write_bytes((work / "out.aifc").read_bytes())
            data = path.read_bytes()
            assert data[8:12] == b"AIFC" and kind.encode() in data[:80], f"{name}: expected the compression type {kind}"
            sound = data[data.index(b"SSND") + 16:]
            assert sound == w.pcm("sine", rate, channels, frames, bits), f"{name}: the sound data is not the input's samples, little-endian"
            manifest = m.manifest(data)
            manifest["findings"] = []
            manifest = {"description": description, **manifest, "tool": tool, "arguments": [option, "-endian=little"],
                        "input": {"kind": "sine", "rate": rate, "channels": channels, "frames": frames, "bits": bits}}
            old.write_text(json.dumps(manifest, indent=1) + "\n", encoding="utf-8")


if __name__ == "__main__":
    main()
