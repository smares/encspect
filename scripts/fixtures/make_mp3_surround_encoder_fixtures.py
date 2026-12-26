#!/usr/bin/env python3
"""Writes the fixtures of tests/fixtures/mpeg-audio/mp3-surround that Fraunhofer's MP3 Surround encoder 1.5 makes (fhg_tool.py) from 5.1 signals this script
generates (docs/design/mp3-surround.md, "Fixtures"). The channels are in WAVE order: left, right, center, LFE, left surround, right surround.

    python3 scripts/fixtures/make_mp3_surround_encoder_fixtures.py [<fixture>...]
"""

import hashlib
import json
import math
import pathlib
import random
import struct
import sys
import tempfile
import wave

import fhg_tool

OUT = pathlib.Path(__file__).resolve().parents[2] / "tests" / "fixtures" / "mpeg-audio" / "mp3-surround"


def moving_voices(rate):
    """Six voices, each a harmonic tone with a syllable-like envelope, that move round the five full-range speakers at their own speeds; a low tone in the LFE."""
    ring = (0, 2, 1, 5, 4)
    voices = ((220, 0.09), (277, -0.17), (330, 0.23), (415, -0.31), (494, 0.41), (587, -0.53))
    for i in range(4 * rate):
        t = i / rate
        out = [0.0] * 6
        for index, (frequency, turns) in enumerate(voices):
            envelope = 0.55 + 0.45 * math.sin(2 * math.pi * (2.1 + 0.37 * index) * t)
            voice = envelope * sum(math.sin(2 * math.pi * frequency * h * t) / h for h in range(1, 9 + 3 * index))
            place = (index * 5 / 6 + turns * t * 5) % 5
            near = int(place)
            part = place - near
            out[ring[near]] += 2200 * voice * math.cos(part * math.pi / 2)
            out[ring[(near + 1) % 5]] += 2200 * voice * math.sin(part * math.pi / 2)
        out[3] = 5000 * math.sin(2 * math.pi * 50 * t)
        yield out


def channels_in_turn(rate):
    """Each channel alone in turn, 0.5 s of a tone with noise (the LFE a low tone), then 0.25 s of silence."""
    rng = random.Random(11)
    for channel in range(6):
        for i in range(rate // 2):
            out = [0.0] * 6
            out[channel] = 9000 * math.sin(2 * math.pi * 60 * i / rate) if channel == 3 else 5000 * math.sin(2 * math.pi * (400 + 130 * channel) * i / rate) + rng.uniform(-2500, 2500)
            yield out
        for _ in range(rate // 4):
            yield [0.0] * 6


def quiet_tones(rate):
    """Quiet steady tones, a few in every channel; after two seconds the channels' levels move by up to 6 dB."""
    for i in range(4 * rate):
        t = i / rate
        out = []
        for channel in range(6):
            level = 220 * (1 if t < 2 else (0.5, 1.6, 0.8, 1.0, 2.0, 0.6)[channel])
            tones = (45,) if channel == 3 else (311 + 97 * channel, 1500 + 410 * channel, 5200 + 730 * channel)
            out.append(level * sum(math.sin(2 * math.pi * f * t) for f in tones))
        yield out


def noise_bursts(rate):
    """Independent noise in every channel in bursts of 100 ms, each burst at its own level from 0 to -50 dB per channel, a fifth of them silent."""
    rng = random.Random(12)
    levels = [0.0] * 6
    for i in range(4 * rate):
        if i % (rate // 10) == 0:
            levels = [0.0 if rng.random() < 0.2 else 14000 * 10 ** (-rng.uniform(0, 50) / 20) for _ in range(6)]
        yield [level * rng.uniform(-1, 1) for level in levels]


def lfe_sweep(rate):
    """A sweep from 20 to 400 Hz in the LFE, quiet noise in the other channels."""
    rng = random.Random(13)
    seconds = 4
    phase = 0.0
    for i in range(seconds * rate):
        phase += 2 * math.pi * (20 * 20 ** (i / (seconds * rate))) / rate
        out = [rng.uniform(-600, 600) for _ in range(6)]
        out[3] = 12000 * math.sin(phase)
        yield out


def coherence_pairs(rate):
    """Front and back pairs (left with left surround, right with right surround) from equal to independent noise in steps of 0.6 s, the right pair in the other order; quiet noise in the center."""
    rng = random.Random(14)
    steps = (1.0, 0.95, 0.8, 0.6, 0.35, 0.0, -0.6)
    for step, correlation in enumerate(steps):
        other = steps[len(steps) - 1 - step]
        for _ in range(rate * 6 // 10):
            left, right, a, b = (rng.gauss(0, 3000) for _ in range(4))
            yield [left, right, rng.gauss(0, 400), 0.0, correlation * left + math.sqrt(1 - correlation * correlation) * a,
                   other * right + math.sqrt(1 - other * other) * b]


# name: (signal, sample rate, the encoder's options, what the signal is, what it covers)
FIXTURES = {
    "external-fhg-moving-voices": (moving_voices, 44100, ["-br", "192000"], "six voices that move between the channels and a low tone in the LFE", "the usual case: bands, activity, both difference kinds"),
    "external-fhg-moving-voices-48k-vbr": (moving_voices, 48000, ["-br", "0", "-m", "2", "-vbri"], "six voices that move between the channels and a low tone in the LFE", "the 48 kHz band table, variable bit rate"),
    "external-fhg-channels-in-turn": (channels_in_turn, 44100, ["-br", "192000"], "each channel alone in turn with silence between", "channel order, activity and silence"),
    "external-fhg-quiet-tones": (quiet_tones, 44100, ["-br", "192000"], "quiet steady tones whose levels change once", "refined levels and the smoothing"),
    "external-fhg-noise-bursts": (noise_bursts, 44100, ["-br", "128000"], "noise bursts of changing levels", "large differences, escapes and frames without refinement"),
    "external-fhg-lfe-sweep": (lfe_sweep, 44100, ["-br", "192000"], "a sweep from 20 to 400 Hz in the LFE over quiet noise", "where the LFE band ends"),
    "external-fhg-coherence-pairs": (coherence_pairs, 44100, ["-br", "192000"], "front and back pairs from equal to independent and opposed noise", "the coherence values"),
}


def write_wav(path, rate, signal):
    with wave.open(str(path), "wb") as out:
        out.setnchannels(6)
        out.setsampwidth(2)
        out.setframerate(rate)
        out.writeframes(b"".join(struct.pack("<6h", *(max(-32768, min(32767, round(v))) for v in frame)) for frame in signal(rate)))


def main(names):
    if unknown := set(names) - set(FIXTURES):
        sys.exit(f"Unknown fixtures: {', '.join(sorted(unknown))}")
    encoder = fhg_tool.fetch()
    OUT.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory() as temp:
        for name, (signal, rate, options, text, covers) in FIXTURES.items():
            if names and name not in names:
                continue
            source = pathlib.Path(temp) / f"{name}.wav"
            write_wav(source, rate, signal)
            path = OUT / f"{name}.mp3"
            path.unlink(missing_ok=True)
            fhg_tool.encode(encoder, options, source, path)
            manifest = {
                "description": f"Fraunhofer's MP3 Surround encoder 1.5 ({' '.join(options)}) on {text}, 5.1 at {rate} Hz: {covers}. The signal is the project's own.",
                "derived": {"from": "none", "tool": "make_mp3_surround_encoder_fixtures.py"},
                "encoder_run": {"command": ["mp3sEncoder", "-if", f"{name}.wav", "-of", f"{name}.mp3", *options], "tool": fhg_tool.VERSION,
                                "tool_sha256": fhg_tool.BINARY_SHA256},
                "sha256": hashlib.sha256(path.read_bytes()).hexdigest(),
                "findings": ["mpeg-audio.mp3-surround"],
                # The report golden is compared without the frames and the elements, which make it long.
                "golden_hides": ["frames"],
            }
            (OUT / f"{name}.expected.json").write_text(json.dumps(manifest, indent=1) + "\n", encoding="utf-8", newline="\n")
            print(f"{name}: {path.stat().st_size} bytes")


if __name__ == "__main__":
    main(sys.argv[1:])
