#!/usr/bin/env python3
"""Black-box cross-check of the DSD to PCM conversion (docs/design/dsd-to-pcm.md, "Checks") on the modulator fixtures
external-dsd-64-modulator-2s.wv and external-dsd-128-modulator-2s.wv: wvunpack --raw-pcm (libwavpack 5.6.0, 24-bit PCM at the bit rate over 8)
and FFmpeg decode the same file, and each tool's level of the 1 kHz sine of the first 0.8 s (left channel, input amplitude 0.5) and the
rms of the stretch of 0x55 are compared with what the analyzer's converter gives for that sine in DsdModulatorTests (0.5 within 0.01 dB):
every tool must read the sine within 0.1 dB of 0.5 and the 0x55 stretch under -90 dBFS. No code of either tool is read. Needs numpy, wvunpack, ffmpeg."""
import pathlib
import subprocess
import sys
import tempfile

import numpy as np

ROOT = pathlib.Path(__file__).resolve().parents[2]
FILES = {"external-dsd-64-modulator-2s.wv": 2822400, "external-dsd-128-modulator-2s.wv": 5644800}


def tone(x, rate, start, stop, f=1000.0):
    seg = x[int(start * rate):int(stop * rate)]
    t = np.arange(len(seg)) / rate
    return 2 * abs(np.sum(seg * np.exp(-2j * np.pi * f * t))) / len(seg)


def check(name, bit_rate):
    path = ROOT / "tests" / "fixtures" / "wavpack" / name
    with tempfile.TemporaryDirectory() as work:
        raw = pathlib.Path(work) / "o.pcm"
        subprocess.run(["wvunpack", "-y", "-q", "--raw-pcm", "-o", str(raw), str(path)], check=True, capture_output=True)
        wv = np.frombuffer(raw.read_bytes(), dtype=np.uint8).reshape(-1, 3)
        v = (wv[:, 0].astype(np.int32) | (wv[:, 1].astype(np.int32) << 8) | (wv[:, 2].astype(np.int32) << 16))
        v = np.where(v >= 1 << 23, v - (1 << 24), v).reshape(-1, 2)[:, 0] / float(1 << 23)
        out = pathlib.Path(work) / "f.f32"
        subprocess.run(["ffmpeg", "-y", "-loglevel", "error", "-i", str(path), "-f", "f32le", "-ac", "2", str(out)], check=True, capture_output=True)
        ff = np.frombuffer(out.read_bytes(), dtype="<f4").reshape(-1, 2)[:, 0].astype(np.float64)
    ff_rate = len(ff) / 2.0
    ok = True
    for label, x, rate in (("wvunpack --raw-pcm", v, bit_rate / 8), ("ffmpeg", ff, ff_rate)):
        amp = tone(x, rate, 0.1, 0.7)
        silence = x[int(0.85 * rate):int(1.05 * rate)]
        floor = 20 * np.log10(max(np.sqrt(np.mean(silence ** 2)), 1e-12))
        db = 20 * np.log10(amp / 0.5)
        good = abs(db) <= 0.1 and floor < -90
        ok &= good
        print(f"{name}: {label} at {rate:.0f} Hz: 1 kHz sine {db:+.3f} dB against 0.5, 0x55 stretch {floor:.1f} dBFS: {'ok' if good else 'FAIL'}")
    return ok


def main():
    return 0 if all([check(n, r) for n, r in FILES.items()]) else 1


if __name__ == "__main__":
    sys.exit(main())
