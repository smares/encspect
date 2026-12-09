#!/usr/bin/env python3
"""Writes a quiet stereo 44.1 kHz 16-bit WAV (three seconds, two tones and faint noise, peak about -34 dBFS) for the DRC probe, so that gains up to +24 dB do not clip at 16 bits.

    python3 make_quiet_tone.py <out.wav> [bursts]

With bursts: 100 ms bursts of two loud tones (peak about -5 dBFS) every half second over the quiet bed."""
import math
import random
import struct
import sys
import wave

rate, seconds = 44100, 3
bursts = len(sys.argv) > 2 and sys.argv[2] == "bursts"
rnd = random.Random(1)
frames = bytearray()
for i in range(rate * seconds):
    t = i / rate
    burst = bursts and (i % 22050) < 4410
    l = 0.012 * math.sin(2 * math.pi * 440 * t) + 0.005 * math.sin(2 * math.pi * 3000 * t) + rnd.uniform(-0.0005, 0.0005)
    r = 0.010 * math.sin(2 * math.pi * 523 * t) + 0.006 * math.sin(2 * math.pi * 2500 * t) + rnd.uniform(-0.0005, 0.0005)
    if burst:
        l, r = l + 0.5 * math.sin(2 * math.pi * 1000 * t), r + 0.5 * math.sin(2 * math.pi * 1200 * t)
    frames += struct.pack("<hh", round(l * 32767), round(r * 32767))
with wave.open(sys.argv[1], "wb") as w:
    w.setnchannels(2)
    w.setsampwidth(2)
    w.setframerate(rate)
    w.writeframes(bytes(frames))
