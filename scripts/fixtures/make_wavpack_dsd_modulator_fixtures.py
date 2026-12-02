#!/usr/bin/env python3
"""Writes the WavPack DSD fixtures of tests/fixtures/wavpack/dsd, whose bits come from a fifth-order one-bit sigma-delta modulator
(docs/design/dsd-to-pcm.md, "Checks"): error feedback with a noise transfer function that is a fifth-order Chebyshev type II high-pass filter
(zeros in the audio band, 100 dB stopband, maximum gain 1.54; Schreier and Temes, Understanding Delta-Sigma Data Converters, chapter 4),
coefficients from scipy.signal.cheby2(5, 100, 0.015, "high") made monic, the same as the test modulator tests/Encspect.Tests/Support/DsdModulator.cs.

  modulator-dsd64-2s.wv    2 s of stereo DSD64: a 1 kHz sine at -6 dB of full modulation (left) and two tones, 1 kHz and 7 kHz (right); a stretch of
                           0x55 (digital silence in DSD); the sine 40 dB quieter; noise limited to 20 kHz
  modulator-dsd128-2s.wv   the same at DSD128
  modulator-dsd64-2s-block-checksum-changed.wv
                           the DSD64 file with the CRC of the decoded audio in one block's header changed (--derived-only: from the committed file, no encoder)

The encoder is wavpack 5.6.0 (Ubuntu 24.04), whose output depends on its version, so the two main files are committed and only the damaged one is derived
in CI. Needs numpy and scipy to write the main files.
"""

import math
import pathlib
import struct
import subprocess
import sys
import tempfile

ROOT = pathlib.Path(__file__).resolve().parents[2]
OUT = ROOT / "tests" / "fixtures" / "wavpack" / "dsd"


def modulate(rate, seconds, channels):
    import numpy as np
    import scipy.signal as ss

    b, a = ss.cheby2(5, 100, 0.015, "high")
    b = b / b[0] * a[0]
    a = a / a[0]
    b = b / b[0]
    d = [float(v) for v in (b - a)[1:]]
    ac = [float(v) for v in a[1:]]
    count = int(rate * seconds) // 8 * 8
    state = 12345
    phases = []
    for _ in range(40):
        state = (state * 1103515245 + 12345) & 0x7FFFFFFF
        phases.append(2 * math.pi * (state / 0x7FFFFFFF))

    def target(c, t):
        if t < 0.8:
            if c == 0:
                return 0.5 * math.sin(2 * math.pi * 1000 * t)
            return 0.25 * math.sin(2 * math.pi * 1000 * t) + 0.25 * math.sin(2 * math.pi * 7000 * t)
        if t < 1.1:
            return 0.0
        if t < 1.5:
            return 0.005 * math.sin(2 * math.pi * 1000 * t)
        return sum(0.04 * math.sin(2 * math.pi * (500 + 500 * k) * t + phases[k]) for k in range(40))

    bits = []
    for c in range(channels):
        e = [0.0] * 5
        s = [0.0] * 5
        out = bytearray(count // 8)
        silent = (int(0.8 * rate) // 8, int(1.1 * rate) // 8)
        for i in range(count):
            t = i / rate
            si = sum(d[k] * e[k] for k in range(5)) - sum(ac[k] * s[k] for k in range(5))
            u = target(c, t) + si
            v = 1.0 if u >= 0 else -1.0
            e = [v - u] + e[:4]
            s = [si] + s[:4]
            if v > 0:
                out[i // 8] |= 1 << (i % 8)
        for i in range(*silent):
            out[i] = 0x55
        bits.append(out)
    return bits


def dsf(rate, bits):
    channels = len(bits)
    block = 4096
    per = len(bits[0])
    blocks = -(-per // block)
    data = bytearray()
    for b in range(blocks):
        for c in range(channels):
            chunk = bytes(bits[c][b * block:(b + 1) * block])
            data += chunk + bytes(block - len(chunk))
    fmt = struct.pack("<IIIIIIQII", 1, 0, 2 if channels == 2 else 1, channels, rate, 1, per * 8, block, 0)
    fmt_chunk = b"fmt " + struct.pack("<Q", 12 + len(fmt)) + fmt
    data_chunk = b"data" + struct.pack("<Q", 12 + len(data)) + bytes(data)
    total = 28 + len(fmt_chunk) + len(data_chunk)
    return b"DSD " + struct.pack("<QQQ", 28, total, 0) + fmt_chunk + data_chunk


def encode(name, rate):
    bits = modulate(rate, 2.0, 2)
    with tempfile.TemporaryDirectory() as work:
        source = pathlib.Path(work) / "in.dsf"
        source.write_bytes(dsf(rate, bits))
        result = subprocess.run(["wavpack", "-y", "-q", "--blocksize=8192", str(source), "-o", str(pathlib.Path(work) / "out.wv")], capture_output=True, text=True)
        if result.returncode != 0:
            sys.exit(result.stderr)
        (OUT / f"{name}.wv").write_bytes((pathlib.Path(work) / "out.wv").read_bytes())


def blocks(data):
    at = 0
    while at + 32 <= len(data) and data[at:at + 4] == b"wvpk":
        size = struct.unpack_from("<I", data, at + 4)[0] + 8
        yield at, size
        at += size


def derive():
    data = bytearray((OUT / "modulator-dsd64-2s.wv").read_bytes())
    found = [b for b in blocks(data) if struct.unpack_from("<I", data, b[0] + 24)[0] & 0x80000000 or True]
    start, size = found[len(found) // 2]
    # The header's CRC of the decoded audio, at offset 28.
    crc = struct.unpack_from("<I", data, start + 28)[0]
    struct.pack_into("<I", data, start + 28, crc ^ 0x00FF00FF)
    (OUT / "modulator-dsd64-2s-block-checksum-changed.wv").write_bytes(data)


def main():
    OUT.mkdir(exist_ok=True)
    if "--derived-only" not in sys.argv:
        encode("modulator-dsd64-2s", 2822400)
        encode("modulator-dsd128-2s", 5644800)
    derive()


if __name__ == "__main__":
    main()
