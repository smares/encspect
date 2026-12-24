#!/usr/bin/env python3
"""Test signals for the 32 kbit/s mode of WMA Professional (docs/design/wma-pro-decoding.md, "The 32 kbit/s mode"). Needs numpy.

    python3 wma_pro_32k_signals.py <folder> [kind ...]

Writes stereo WAVs of 32 kHz and 16 bits, named <kind>-2ch-32000-16.wav as the encoder matrix expects them. Kinds that start with
"m" have two equal channels, so that only the upper band part does anything; those with "s" have a chosen level ratio l, correlation
c and phase a between the channels, per band and time; the others hold l = 1 and c = 0, which leaves the second signal of the stereo
part as the difference of the channels. Kinds that start with "v" were made after the rebuild tool was complete and only test it.
"""

import pathlib
import sys
import wave

import numpy as np

RATE = 32000
HOP = 2048
BINS = HOP + 1


def carrier(rng, blocks):
    return rng.normal(size=(blocks, BINS)) + 1j * rng.normal(size=(blocks, BINS))


def overlap(spectra):
    """Blocks of spectra (4,096 samples, half overlapped, sine window twice) to samples."""
    w = np.sin((np.arange(2 * HOP) + 0.5) * np.pi / (2 * HOP))
    out = np.zeros((len(spectra) + 1) * HOP)
    for i, s in enumerate(spectra):
        out[i * HOP:(i + 2) * HOP] += w * np.fft.irfft(s, 2 * HOP)
    return out[HOP:-HOP]


def analyzed(x):
    """The windowed spectra of samples, the inverse of overlap up to the ends."""
    w = np.sin((np.arange(2 * HOP) + 0.5) * np.pi / (2 * HOP))
    x = np.concatenate([np.zeros(HOP), x, np.zeros(2 * HOP)])
    return np.array([np.fft.rfft(w * x[i:i + 2 * HOP]) for i in range(0, len(x) - 2 * HOP, HOP)])


def groups(rng, count, lowest=4):
    """count bands of random edges, as an index per bin."""
    edges = np.sort(rng.choice(np.arange(lowest, BINS - 40), count - 1, replace=False))
    return np.searchsorted(edges, np.arange(BINS), side="right")


def held(rng, blocks, count, draw, least=2, most=6):
    """Values drawn per band and held over some blocks; the bands change together or alone."""
    out = np.empty((blocks, BINS))
    i = 0
    while i < blocks:
        n = int(rng.integers(least, most + 1))
        out[i:i + n] = draw(count)[groups(rng, count)]
        i += n
    return out


def stereo(rng, seconds, level, correlation, angle, slope=0.0):
    """level (dB), correlation and angle (radians): arrays of blocks x bins or numbers."""
    blocks = int(seconds * RATE / HOP) + 1
    a, b = carrier(rng, blocks), carrier(rng, blocks)
    shape = 10 ** (-slope * np.arange(BINS) / BINS / 20)
    ratio = 10 ** (np.broadcast_to(level, (blocks, BINS)) / 20)
    c = np.broadcast_to(correlation, (blocks, BINS))
    loud = np.sqrt(ratio * ratio + 1)
    left = a * ratio / loud * shape
    right = (c * a + np.sqrt(1 - c * c) * b) * np.exp(-1j * np.broadcast_to(angle, (blocks, BINS))) / loud * shape
    return overlap(left), overlap(right)


def ramp(low, high, blocks, hold=2):
    return np.repeat(np.linspace(low, high, (blocks + hold - 1) // hold), hold)[:blocks, None]


def music(rng, seconds, tail=None):
    """tail: seconds after which a tone is cut, None for never."""
    n = int(seconds * RATE)
    t = np.arange(n) / RATE
    out = np.zeros(n)
    at = 0.0
    while at < seconds:
        for _ in range(int(rng.integers(1, 4))):
            f = float(np.exp(rng.uniform(np.log(110), np.log(1800))))
            decay, bright = rng.uniform(1, 12), rng.uniform(0.3, 1.6)
            s = int(at * RATE)
            u = t[:n - s if tail is None else min(n - s, int(tail * RATE))]
            for h in range(1, int(15500 / f)):
                out[s:s + len(u)] += h ** -bright * np.exp(-decay * u * (1 + h / 30)) * np.sin(2 * np.pi * f * h * u + rng.uniform(0, 6.28)) * 0.2
        at += float(rng.uniform(0.15, 0.7))
    return out


def signals():
    def blocks(seconds):
        return int(seconds * RATE / HOP) + 1

    def rng(k):
        return np.random.default_rng([32, k])

    # a third test, after the second one had shown shorter vectors and longer runs
    yield ("vvoice3", *voice(rng(50), 70))
    yield ("vdrums3", *drums(rng(51), 70))
    yield ("vdrums4", *drums(rng(52), 70))
    left, right = voice(rng(53), 70)
    beat = drums(rng(54), 70)
    scale = [np.abs(x).max() for x in (left, beat[0])]
    n = min(len(left), len(beat[0]))
    yield "vmix3", left[:n] / scale[0] + beat[0][:n] / scale[1], right[:n] / scale[0] + beat[1][:n] / scale[1]

    # equal channels
    r = rng(1)
    s = carrier(r, blocks(40)) * 10 ** (held(r, blocks(40), 14, lambda n: r.uniform(-50, 0, n)) / 20)
    yield "mbands", overlap(s), None
    r = rng(2)
    x = overlap(carrier(r, blocks(30)))
    envelope = np.repeat(10 ** (r.uniform(-45, 0, len(x) // 700 + 1) / 20), 700)[:len(x)]
    high = overlap(analyzed(x * envelope)[:blocks(30)] * (np.arange(BINS) > 900))
    yield "mpulses", x[:len(high)] * 0.3 + high, None
    yield "mmusic", music(rng(3), 30), None
    r = rng(4)
    x = overlap(carrier(r, blocks(24)) * 10 ** (-20 * np.arange(BINS) / BINS / 20))
    yield "mlevels", x * 10 ** (-np.linspace(0, 6 * 96, len(x)) % 96 / 20), None
    # single parameters, the same in all bands
    r, n = rng(10), blocks(20)
    yield ("slevel", *stereo(r, 20, ramp(-42, 42, n), 1.0, 0.0))
    yield ("sangle", *stereo(r, 20, 0.0, 1.0, ramp(-np.pi, np.pi, n)))
    yield ("scorr", *stereo(r, 20, 0.0, ramp(1, 0, n), 0.0))
    # by band
    r = rng(11)
    n = blocks(30)
    yield ("sbandl", *stereo(r, 30, held(r, n, 16, lambda k: r.uniform(-30, 30, k)), 1.0, 0.0))
    yield ("sbandc", *stereo(r, 30, 0.0, held(r, n, 16, lambda k: r.uniform(0, 1, k)), 0.0))
    yield ("sbanda", *stereo(r, 30, 0.0, 1.0, held(r, n, 16, lambda k: r.uniform(-np.pi, np.pi, k))))
    n = blocks(50)
    yield ("sall", *stereo(r, 50, held(r, n, 12, lambda k: r.normal(0, 10, k)), held(r, n, 12, lambda k: r.uniform(0, 1, k) ** 0.5), held(r, n, 12, lambda k: r.normal(0, 1.2, k))))
    # l = 1, c = 0 and a = 0 in every band: the right channel has the left one's lines with every other pair inverted
    r = rng(20)
    flip = np.where(np.arange(BINS) // 4 % 2, -1.0, 1.0)
    for kind, seconds, x in (("inoise", 12, None), ("iclicks", 10, "clicks")):
        s = carrier(r, blocks(seconds))
        if x:
            y = np.zeros(seconds * RATE)
            y[3000::16000] = 30000
            s = analyzed(y)
        yield kind, overlap(s), overlap(s * flip)
    # for the test of the finished tool: a voice, drums, wide music that fades, two unrelated channels
    yield ("vvoice", *voice(rng(30), 20))
    yield ("vdrums", *drums(rng(31), 20))
    a, b, both = music(rng(32), 25), music(rng(33), 25), music(rng(34), 25)
    fade = 10 ** (-np.linspace(0, 70, len(a)) / 20)
    yield "vfade", (both + 0.6 * a) * fade, (both + 0.6 * b) * fade
    x = overlap(carrier(rng(36), blocks(25)))
    yield "vtwo", music(rng(35), 30)[:len(x)], x * 0.05
    # a second test, after the first one had shown five codes nobody had written before
    yield ("vvoice2", *voice(rng(40), 70))
    yield ("vdrums2", *drums(rng(41), 70))
    a, b = music(rng(42), 70, 4), music(rng(43), 70, 4)
    yield "vmusic2", a + 0.4 * b, 0.4 * a + b
    left, right = voice(rng(44), 70)
    beat = drums(rng(45), 70)
    n = min(len(left), len(a))
    scale = [np.abs(x).max() for x in (left, beat[0], a)]
    yield "vmix2", left[:n] / scale[0] + beat[0][:n] / scale[1] + 0.6 * a[:n] / scale[2], right[:n] / scale[0] + beat[1][:n] / scale[1] + 0.6 * b[:n] / scale[2]


def voice(rng, seconds):
    """Pulses of a gliding pitch through moving resonances, hiss between them, a short echo to one side."""
    n = seconds * RATE
    t = np.arange(n) / RATE
    pitch = 120 * 2 ** (0.4 * np.sin(2 * np.pi * 0.31 * t) + 0.1 * np.sin(2 * np.pi * 5 * t))
    turns = np.cumsum(pitch) / RATE
    pulses = np.diff(np.floor(turns), prepend=0.0)
    syllable = np.clip(np.sin(2 * np.pi * 1.7 * t) * 2, 0, 1)
    spectra = analyzed(pulses * syllable + 0.02 * rng.normal(size=n) * (1 - syllable))
    f = np.arange(BINS) * RATE / (2 * HOP)
    for i in range(len(spectra)):
        u = i * HOP / RATE
        gain = sum(1 / (1 + ((f - c * (1 + 0.35 * np.sin(2 * np.pi * r * u))) / w) ** 2)
                   for c, w, r in ((600, 80, 0.9), (1500, 120, 1.3), (2700, 200, 0.7), (6000, 1500, 0.4)))
        spectra[i] *= gain
    x = overlap(spectra)
    echo = np.concatenate([np.zeros(430), x[:-430]]) * 0.35
    return x, x * 0.8 + echo


def drums(rng, seconds):
    n = seconds * RATE
    left, right = np.zeros(n), np.zeros(n)
    at = 0
    while at < n:
        length = min(n - at, int(rng.integers(3000, 14000)))
        u = np.arange(length) / RATE
        hit = np.exp(-u * rng.uniform(15, 90)) * (rng.normal(size=length) if rng.random() < 0.6 else 3 * np.sin(2 * np.pi * rng.uniform(60, 400) * u * np.exp(-3 * u)))
        side = rng.uniform(0, 1)
        left[at:at + length] += hit * np.sqrt(side)
        right[at:at + length] += hit * np.sqrt(1 - side)
        at += int(rng.integers(1500, 9000))
    return left, right


def main():
    folder = pathlib.Path(sys.argv[1])
    folder.mkdir(parents=True, exist_ok=True)
    wanted = set(sys.argv[2:])
    for kind, left, right in signals():
        if len(sys.argv) > 2 and kind not in wanted:
            continue
        wanted.discard(kind)
        right = left if right is None else right
        peak = max(np.abs(left).max(), np.abs(right).max())
        pcm = np.round(np.stack([left, right], 1) * (26000 / peak)).astype("<i2")
        with wave.open(str(folder / f"{kind}-2ch-{RATE}-16.wav"), "wb") as w:
            w.setnchannels(2)
            w.setsampwidth(2)
            w.setframerate(RATE)
            w.writeframes(pcm.tobytes())
        print(kind, len(pcm) / RATE)
        if len(sys.argv) > 2 and not wanted:
            break


if __name__ == "__main__":
    main()
