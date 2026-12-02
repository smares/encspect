#!/usr/bin/env python3
"""The DSD input of the WavPack fixtures external-dsd-64-modulator-2s and external-dsd-128-modulator-2s (make_external_wavpack_fixtures.py), whose bits come from a fifth-order one-bit sigma-delta modulator
(docs/design/dsd-to-pcm.md, "Checks"): error feedback with a noise transfer function that is a fifth-order Chebyshev type II high-pass filter
(zeros in the audio band, 80 dB stopband, maximum gain 1.31; Schreier and Temes, Understanding Delta-Sigma Data Converters, chapter 4),
coefficients from scipy.signal.cheby2(5, 80, 0.015, "high") made monic, the same as the test modulator tests/Encspect.Tests/Support/DsdModulator.cs.

  2 s of stereo DSD at the rate given: a 1 kHz sine at -6 dB of full modulation (left) and two tones, 1 kHz and 7 kHz (right) up to 0.8 s;
  a stretch of 0x55 (digital silence in DSD) to 1.1 s; the sine 40 dB quieter to 1.5 s; 39 tones from 500 Hz to 19.5 kHz at random phases after.
"""

import math
import struct


def modulate(rate, seconds, channels):
    import numpy as np
    import scipy.signal as ss

    b, a = ss.cheby2(5, 80, 0.015, "high")
    b = b / b[0] * a[0]
    a = a / a[0]
    b = b / b[0]
    d = [float(v) for v in (b - a)[1:]]
    ac = [float(v) for v in a[1:]]
    count = int(rate * seconds) // 8 * 8
    state = 12345
    phases = []
    for _ in range(39):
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
        return sum(0.02 * math.sin(2 * math.pi * (500 + 500 * k) * t + phases[k]) for k in range(39))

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
