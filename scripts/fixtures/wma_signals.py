#!/usr/bin/env python3
"""The test signals the WMA fixtures are encoded from: deterministic PCM, so ffmpeg on Linux and
the Windows Media Format SDK on a Windows runner encode the same audio.

    python3 wma_signals.py out.wav --channels 2 --rate 44100 --bits 16 --seconds 3 --kind tones

- "tones": per channel a tone of 330 Hz plus 55 Hz per channel number, with noise bursts of 400
  samples every 9000, at about a third of full scale.
- "quiet": the same tone at a tenth, with faint noise throughout, for the lossless coding, which a
  loud noise burst would make large.
- "clicks": per channel a tone of 220 Hz plus 35 Hz per channel number at a tenth of full scale, with
  a decaying noise burst of 160 samples every 2500 to 7000 samples (irregular, from the same generator), so
  that a transform codec switches block sizes at other places than the "tones" signal does.
- "speech": for the speech coder, a second that repeats: a vowel of a pulse train (110 Hz gliding
  to 150 Hz) through three resonances, a pause with faint noise, a fricative of noise, a second
  vowel with other resonances (the pulses 130 Hz gliding to 100 Hz) and a pause. The same for every
  channel.

- "extremes": samples at both ends of the integer range, -2^(B-1) and 2^(B-1)-1, and next to them: each half second in turn holds a faint noise
  with a single extreme every 97 samples (the two in turn), a clipped 110 Hz tone, and a loud noise. The channels start at different extremes.

- Targeted kinds, "<type>-<level>-<relation>" (for the Lossless encoder probe of docs/development.md, "WMA Lossless LPC and arithmetic coding probe"): signals a short-term predictor
  could win on. Types: intnoise (integrated noise, 6 dB per octave tilt), int2noise (twice integrated, 12 dB), arnoise (noise through two resonators with poles at radius 0.998 near
  0.5 and 2 percent of the sampling rate's half), lftone (20 Hz tone), lfstack (five tones from 20 to 109 Hz), dc (a large offset with faint noise), ramp (a triangle of 0.7 Hz with faint
  noise) and switch (the other types in turn, a new one every three frames of the encoder's frame length). Levels: full (0.98 of full scale), mid (0.3), quiet (1.2e-4, a few steps of 16 bits).
  Relations between the channels: same, anti (odd channels inverted), indep (other seeds and tone frequencies) and corr (0.7 of a common signal plus 0.3 of an own one) and left (silence in the
  other channels).

Bits are 16 or 24. The noise is a linear congruential generator, so the files do not depend on the
interpreter. The WAV is a plain PCM one (the wave module), which the Windows script reads.
"""

import argparse
import math
import pathlib
import struct
import sys
import wave


def samples(rate, channels, bits, seconds, kind):
    """Yields the interleaved samples as integers."""
    full = (1 << (bits - 1)) - 1
    seed = 12345
    click_at = [0] * channels
    for i in range(int(rate * seconds)):
        t = i / rate
        for ch in range(channels):
            seed = (seed * 1103515245 + 12345) & 0x7FFFFFFF
            noise = (seed / 0x7FFFFFFF) * 2 - 1
            tone = math.sin(2 * math.pi * (330 + 55 * ch) * t)
            if kind == "quiet":
                value = 0.1 * tone + 0.004 * noise
            elif kind == "noise":
                value = 0.9 * noise
            elif kind == "silence":
                value = 0.0
            elif kind == "clicks":
                value = 0.1 * math.sin(2 * math.pi * (220 + 35 * ch) * t) + 0.004 * noise
                since = (i + ch * 977) - click_at[ch]
                if since >= 0:
                    value += 0.7 * noise * math.exp(-since / 40.0) if since < 160 else 0
                    if since >= 160:
                        click_at[ch] += 2500 + (seed >> 8) % 4500
            else:
                burst = 0.3 if (i + ch * 1777) % 9000 < 400 else 0
                value = 0.35 * tone + burst * noise
            yield int(max(-1, min(1, value)) * full * 0.98)


# The speech signal: (start, end) in seconds of a one-second cycle, then its kind and the formants (center Hz, bandwidth Hz).
SPEECH = [
    (0.00, 0.30, "vowel", ((730, 90), (1090, 110), (2440, 160)), (110, 150)),
    (0.30, 0.42, "pause", (), ()),
    (0.42, 0.58, "fricative", (), ()),
    (0.58, 0.88, "vowel", ((270, 60), (2290, 120), (3010, 200)), (130, 100)),
    (0.88, 1.00, "pause", (), ()),
]


def speech(rate, seconds):
    """The speech signal as floats in [-1, 1], one per sample."""
    seed = 54321
    state = {}
    phase = 0.0
    for i in range(int(rate * seconds)):
        t = i / rate
        cycle = t % 1.0
        seed = (seed * 1103515245 + 12345) & 0x7FFFFFFF
        noise = (seed / 0x7FFFFFFF) * 2 - 1
        for start, end, kind, formants, pitch in SPEECH:
            if start <= cycle < end:
                break
        if kind == "vowel":
            f0 = pitch[0] + (pitch[1] - pitch[0]) * (cycle - start) / (end - start)
            phase += f0 / rate
            pulse = 1.0 if phase >= 1.0 else 0.0
            phase %= 1.0
            value = 0.0
            for n, (center, bandwidth) in enumerate(formants):
                radius = math.exp(-math.pi * bandwidth / rate)
                a1 = 2 * radius * math.cos(2 * math.pi * center / rate)
                a2 = -radius * radius
                y1, y2 = state.get((kind, start, n), (0.0, 0.0))
                y = pulse + a1 * y1 + a2 * y2
                state[(kind, start, n)] = (y, y1)
                value += y * (1 - 0.25 * n)
            envelope = min(1.0, (cycle - start) / 0.02, (end - cycle) / 0.02)
            result = 0.12 * value * envelope
        elif kind == "fricative":
            result = 0.12 * noise
        else:
            result = 0.002 * noise
        yield max(-1.0, min(1.0, result))


TARGETED_TYPES = ("intnoise", "int2noise", "arnoise", "lftone", "lfstack", "dc", "ramp", "switch")
LEVELS = {"full": 0.98, "mid": 0.3, "quiet": 1.2e-4}
RELATIONS = ("same", "anti", "indep", "corr", "left")
SWITCH_ORDER = ("intnoise", "lftone", "dc", "ramp", "arnoise", "lfstack", "int2noise")


def lcg(seed):
    while True:
        seed = (seed * 1103515245 + 12345) & 0x7FFFFFFF
        yield seed / 0x7FFFFFFF * 2 - 1


def unit(values):
    peak = max(max(values), -min(values), 1e-12)
    return [v / peak for v in values]


def frame_length(rate):
    return 1 << (9 if rate <= 16000 else 10 if rate <= 22050 else 11 if rate <= 48000 else 12 if rate <= 96000 else 13)


def one_type(kind, rate, n, seed, shift):
    """n samples in [-1, 1] of one type; `shift` (0 for a common signal, else the channel number) moves the tone frequencies."""
    noise = lcg(seed)
    if kind in ("intnoise", "int2noise"):
        out = []
        a = b = 0.0
        for _ in range(n):
            a = 0.9995 * a + next(noise)
            if kind == "int2noise":
                b = 0.999 * b + a
                out.append(b)
            else:
                out.append(a)
        return unit(out)
    if kind == "arnoise":
        out = []
        stages = []
        for angle in (0.005, 0.02):
            radius = 0.998
            stages.append((2 * radius * math.cos(math.pi * angle), -radius * radius, [0.0, 0.0]))
        for _ in range(n):
            v = next(noise)
            for a1, a2, state in stages:
                y = v + a1 * state[0] + a2 * state[1]
                state[1] = state[0]
                state[0] = y
                v = y
            out.append(v)
        return unit(out)
    scale = 1 + 0.37 * shift
    if kind == "lftone":
        return [math.sin(2 * math.pi * 20 * scale * i / rate) for i in range(n)]
    if kind == "lfstack":
        freqs = (20, 31, 47, 73, 109)
        return unit([sum(math.sin(2 * math.pi * f * scale * i / rate + k) for k, f in enumerate(freqs)) for i in range(n)])
    if kind == "dc":
        smooth = 0.0
        out = []
        for _ in range(n):
            smooth = 0.99 * smooth + 0.01 * next(noise)
            out.append(0.85 + 0.1 * smooth * 10)
        return [min(1.0, max(-1.0, v)) for v in out]
    if kind == "ramp":
        period = rate / (0.7 * scale)
        return [4 * abs((i / period) % 1 - 0.5) - 1 + 0.0005 * next(noise) for i in range(n)]
    raise SystemExit(f"Unknown type {kind}.")


def targeted_channel(kind, rate, n, seed, shift):
    if kind != "switch":
        return one_type(kind, rate, n, seed, shift)
    length = 3 * frame_length(rate)
    parts = {k: one_type(k, rate, n, seed + 17 * j, shift) for j, k in enumerate(SWITCH_ORDER)}
    return [parts[SWITCH_ORDER[(i // length) % len(SWITCH_ORDER)]][i] for i in range(n)]


def targeted(rate, channels, bits, seconds, kind):
    """Interleaved integer samples of a targeted kind."""
    parts = kind.split("-")
    if len(parts) != 3 or parts[0] not in TARGETED_TYPES or parts[1] not in LEVELS or parts[2] not in RELATIONS:
        raise SystemExit(f"Unknown kind {kind}.")
    kind, level, relation = parts
    n = int(rate * seconds)
    full = (1 << (bits - 1)) - 1
    common = targeted_channel(kind, rate, n, 101, 0)
    columns = []
    for ch in range(channels):
        if relation == "same":
            x = common
        elif relation == "left":
            x = [0.0] * n if ch else common
        elif relation == "anti":
            x = common if ch % 2 == 0 else [-v for v in common]
        else:
            own = targeted_channel(kind, rate, n, 101 + 1000 * ch, ch) if ch else common
            x = own if relation == "indep" or ch == 0 else [0.7 * c + 0.3 * o for c, o in zip(common, own)]
        columns.append([int(round(max(-1.0, min(1.0, v * LEVELS[level])) * full)) for v in x])
    return [columns[ch][i] for i in range(n) for ch in range(channels)]


def extremes(rate, channels, bits, seconds):
    """Interleaved integer samples that reach both ends of the range of the bit depth."""
    low, high = -(1 << (bits - 1)), (1 << (bits - 1)) - 1
    part, out, state = rate // 2, [], 4242
    for i in range(int(rate * seconds)):
        for ch in range(channels):
            state = (state * 1103515245 + 12345) & 0x7FFFFFFF
            noise = (state >> 8) / (1 << 22) - 1.0
            if i // part % 3 == 0:
                at = i // 97 + ch
                value = (low if at % 2 else high) if i % 97 == 0 else (low + 1 if at % 2 else high - 1) if i % 97 == 1 else int(noise * high / 64)
            elif i // part % 3 == 1:
                value = int(1.5 * high * math.sin(2 * math.pi * 110 * i / rate + ch))
            else:
                value = int(noise * 1.05 * high)
            out.append(max(low, min(high, value)))
    return out


def write(path, rate, channels, bits, seconds, kind):
    if bits not in (16, 24):
        raise SystemExit("Bits are 16 or 24.")
    pack = (lambda v: struct.pack("<h", v)) if bits == 16 else (lambda v: struct.pack("<i", v)[:3])
    if kind.split("-")[0] in TARGETED_TYPES:
        data = b"".join(pack(v) for v in targeted(rate, channels, bits, seconds, kind))
    elif kind == "extremes":
        data = b"".join(pack(v) for v in extremes(rate, channels, bits, seconds))
    elif kind == "speech":
        full = (1 << (bits - 1)) - 1
        data = b"".join(pack(int(value * full * 0.98)) * channels for value in speech(rate, seconds))
    else:
        data = b"".join(pack(v) for v in samples(rate, channels, bits, seconds, kind))
    with wave.open(str(path), "wb") as w:
        w.setnchannels(channels)
        w.setsampwidth(bits // 8)
        w.setframerate(rate)
        w.writeframes(data)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("output")
    parser.add_argument("--channels", type=int, default=2)
    parser.add_argument("--rate", type=int, default=44100)
    parser.add_argument("--bits", type=int, default=16)
    parser.add_argument("--seconds", type=float, default=3)
    parser.add_argument("--kind", default="tones", help="tones, quiet, clicks, speech, noise, silence, extremes or <type>-<level>-<relation> (see above)")
    args = parser.parse_args()
    if args.kind not in ("tones", "quiet", "clicks", "speech", "noise", "silence", "extremes") and args.kind.split("-")[0] not in TARGETED_TYPES:
        parser.error(f"unknown kind {args.kind}")
    write(pathlib.Path(args.output), args.rate, args.channels, args.bits, args.seconds, args.kind)
    return 0


if __name__ == "__main__":
    sys.exit(main())
