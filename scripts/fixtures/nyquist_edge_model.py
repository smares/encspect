#!/usr/bin/env python3
"""A second model of the Nyquist edge (docs/design/spectral-analysis.md, "Step 10"), written from the design's text alone, without reading the analyzer's
code or measurement_model.py's edge code: its own reading of the samples (flac_model.py's decoder for FLAC, wav_model.py's and aiff_model.py's chunks for WAV, Wave64 and AIFF), its own
spectrum, counters and tests. measurement_model.py follows the analyzer line by line and so cannot catch a wrong rule; this one can.

    python3 scripts/fixtures/nyquist_edge_model.py              checks every measurement fixture's manifest
    python3 scripts/fixtures/nyquist_edge_model.py NAME ...     prints the figures of the named fixtures

Rates, frequencies and frame counts must equal the manifest's; the step and the level above may differ by one tenth of a dB, since this model's FFT
(two real frames in one complex transform, Python's double precision) rounds apart from the other model's and the analyzer's, and a figure that lies on
a rounding boundary can land either way (MeasurementFixtureTests holds the analyzer to the manifests with the same bound).

Where the design leaves a rule open, the reading taken here is marked "Reading:".
"""
import json
import math
import struct
import sys
from fractions import Fraction
from operator import add, mul, sub
from pathlib import Path

import aiff_model
import flac_model
import pcm_model
import wav_model

FIXTURES = Path(__file__).resolve().parents[2] / "tests/fixtures/measurement"
CANDIDATE_RATES = (8000, 11025, 12000, 16000, 22050, 24000, 32000, 44100, 48000, 88200, 96000, 176400, 192000)
ROWS = 512
TOP_ROW = 506
MAX_CHANNELS = 32
STEP_THRESHOLD = 25000  # thousandths of a dB
TOLERANCE_TENTHS = 1


# Reading the samples: the channels that enter the combined spectrum, as stretches without a gap.

def flac_stretches(data):
    stream = flac_model.Stream(data)
    info = stream.info
    channels = min(info["channels"], MAX_CHANNELS)
    # The FLAC format's channel order: the LFE is the fourth of 6, 7 and 8 channels.
    lfe = {3} if info["channels"] >= 6 else set()
    keep = [c for c in range(channels) if c not in lfe]
    scale = 2.0 ** -(info["bits"] - 1)
    stretches, end = [], None
    for frame in stream.frames:
        if "crc16" in frame["status"] or "channels" not in frame:  # a unit whose checksum fails is withheld, with a gap after it
            end = None
            continue
        if frame["first_sample"] != end:
            stretches.append([[] for _ in keep])
        for out, c in zip(stretches[-1], keep):
            out.extend(v * scale for v in frame["channels"][c])
        end = frame["first_sample"] + len(frame["channels"][0])
    return info["sample_rate"], stretches


def clamp_float(v):
    return 0.0 if math.isnan(v) or math.isinf(v) else max(-1024.0, min(1024.0, v))


def wav_stretches(data):
    riff = wav_model.read(data)
    fmt = riff["fmt"]
    total, width = fmt["channels"], fmt["align"] // fmt["channels"]
    at = riff["data"]["offset"] + 8
    body = data[at:at + riff["data"]["length"]]
    frames = len(body) // (width * total)
    names = wav_model.layout(fmt)
    keep = [c for c in range(min(total, MAX_CHANNELS)) if c >= len(names) or names[c] != "LFE"]
    order = ">" if riff["big"] else "<"

    def sample(p):
        raw = body[p:p + width]
        if fmt["coding"] == 3:
            return clamp_float(struct.unpack(order + ("f" if width == 4 else "d"), raw)[0])
        if fmt["coding"] in (6, 7):
            return (pcm_model.alaw if fmt["coding"] == 6 else pcm_model.mulaw)(raw[0]) / 32768
        if width == 1:
            return (raw[0] - 128) / 128
        return int.from_bytes(raw, "big" if riff["big"] else "little", signed=True) / (1 << (8 * width - 1))

    stretch = [[sample((i * total + c) * width) for i in range(frames)] for c in keep]
    return fmt["rate"], [stretch]


def aiff_stretches(data):
    aiff = aiff_model.read(data)
    comm, ssnd = aiff["comm"], aiff["ssnd"]
    if comm["type"] != "NONE":
        raise ValueError(f"AIFF coding {comm['type']} is not read by this model")
    total, width = comm["channels"], (comm["size"] + 7) // 8
    at = ssnd["chunk"]["offset"] + 16 + ssnd["offset"]  # past the chunk header, the offset and the block size
    values = [int.from_bytes(data[p:p + width], "big", signed=True) / (1 << (8 * width - 1)) for p in range(at, at + comm["frames"] * total * width, width)]
    return int(comm["rate"]), [[values[c::total] for c in range(min(total, MAX_CHANNELS))]]


def read_stretches(path):
    reader = {".flac": flac_stretches, ".aiff": aiff_stretches}.get(path.suffix, wav_stretches)
    return reader(path.read_bytes())


# The spectrum: periodic Hann, hop half a frame, 512 rows of mean power (bins n / 1,024 a row), 0 dB a full-scale sine centered on a bin.

def fft_size(rate):
    n = 1024
    while n < 32768 and n * 1000 < 85 * rate:  # the smallest power of two of at least 0.085 s
        n *= 2
    return n


def make_fft(n):
    bits = n.bit_length() - 1
    reverse = [int(format(i, f"0{bits}b")[::-1], 2) for i in range(n)]
    stages, half = [], 1
    while half < n:
        stages.append((half, [complex(math.cos(math.pi * k / half), -math.sin(math.pi * k / half)) for k in range(half)]))
        half *= 2

    def fft(values):
        x = [values[i] for i in reverse]
        for half, twiddles in stages:
            for s in range(0, n, 2 * half):
                low = x[s:s + half]
                high = list(map(mul, x[s + half:s + 2 * half], twiddles))
                x[s:s + half] = map(add, low, high)
                x[s + half:s + 2 * half] = map(sub, low, high)
        return x

    return fft


def frame_rows(stretches, n):
    """The combined power of each frame as 512 rows (mean over the row's bins and the channels)."""
    window = [0.5 - 0.5 * math.cos(2 * math.pi * i / n) for i in range(n)]
    fft = make_fft(n)
    signals = []  # one windowed frame of one channel each, in frame order
    for stretch in stretches:
        for start in range(0, len(stretch[0]) - n + 1, n // 2):
            signals.extend(list(map(mul, channel[start:start + n], window)) for channel in stretch)
    channels = len(stretches[0]) if stretches else 0
    if not signals and channels:  # a stream without a complete frame: one frame padded with zeros
        signals = [list(map(mul, (stretches[0][c] + [0.0] * n)[:n], window)) for c in range(channels)]
    per_row = n // 1024
    # |X|^2 * 16 / n^2: the periodic Hann window sums to n / 2, so a full-scale sine centered on a bin reads 1.
    scale = 16.0 / (n * n)
    powers = []
    for i in range(0, len(signals), 2):  # two real frames as the real and imaginary parts of one transform
        first = signals[i]
        second = signals[i + 1] if i + 1 < len(signals) else [0.0] * n
        z = fft(list(map(complex, first, second)))
        mirrored = [z[0].conjugate()] + [v.conjugate() for v in z[:0:-1]]
        for pair in (map(add, z[:n // 2], mirrored), map(sub, z[:n // 2], mirrored)):
            powers.append([(v.real * v.real + v.imag * v.imag) * 0.25 * scale for v in pair])
    del powers[len(signals):]
    frames = []
    for i in range(0, len(powers), channels or 1):
        combined = powers[i] if channels == 1 else [sum(v) / channels for v in zip(*powers[i:i + channels])]
        frames.append([sum(combined[r * per_row:(r + 1) * per_row]) / per_row for r in range(ROWS)])
    return frames


def thousandths(power):
    if power <= 0:
        return -200000
    return max(-2000000, min(2000000, math.floor(10000 * math.log10(power) + 0.5)))


# The edge.

def band_width(rate):
    """W, 1 kHz in rows of rate / 1,024 Hz. Reading: rounded to the nearest (the design gives 23 at 44.1 kHz only)."""
    return max(1, (1024000 + rate // 2) // rate)


def nearest(value):
    return math.floor(value + Fraction(1, 2))


def mean(values):
    return Fraction(sum(values), len(values))


def candidates(rate):
    """The lower rates tested: under the stream's rate, N at least 2 kHz and at least half of W rows, rounded up, from the first row above N through row 506."""
    if rate < 8000:
        return []
    w = band_width(rate)
    return [low for low in CANDIDATE_RATES if low < rate and low >= 4000 and TOP_ROW + 1 - math.ceil(Fraction(low * 512, rate)) >= math.ceil(Fraction(w, 2))]


def step(levels, w, k):
    """The step at the boundary above row k: the mean of the W rows up to k minus the mean of the W rows over it, clipped at row 506."""
    return mean(levels[max(0, k - w + 1):k + 1]) - mean(levels[k + 1:min(k + w, TOP_ROW) + 1])


def window_rows(rate, low):
    """The rows whose upper boundary is in the window: from N less 3 % up to the first boundary above N."""
    return [k for k in range(TOP_ROW) if 200 * (k + 1) * rate >= 97 * low * 1024 and 2 * k * rate <= low * 1024]


def frames_showing(frames, w, k):
    """(showing, with signal) at row k, by the cutoff's counters: the level is the binary exponent of the mean power under the row."""
    rows = []
    for frame in frames:
        under = sum(frame[max(0, k - w + 1):k + 1])
        over = frame[k + 1:min(k + w, TOP_ROW) + 1]
        level = math.frexp(under / w)[1] - 1 if under > 0 else -64
        rows.append((max(-64, min(7, level)), under * len(over) >= 10 ** 1.5 * w * sum(over)))
    levels = sorted((level for level, _ in rows), reverse=True)
    reference = levels[(len(levels) + 99) // 100 - 1]  # the highest level that 1 % of the frames reach
    signal = [show for level, show in rows if level >= reference - 10]
    return sum(signal), len(signal)


def edge(frames, levels, rate, low):
    """The edge at the Nyquist frequency of the rate low, or None."""
    w = band_width(rate)
    window = window_rows(rate, low)
    if not window:
        return None
    steps = {k: step(levels, w, k) for k in window}
    k = max(window, key=lambda row: (steps[row], -row))
    size = steps[k]
    if size < STEP_THRESHOLD or not (step(levels, w, k - 1) < size and step(levels, w, k + 1) <= size):
        return None
    # Reading: "the first row above N" is the first whose lower edge is at or over N.
    first = -(-low * 512 // rate)
    above = levels[first:min(first + w - 1, TOP_ROW) + 1]
    further = levels[first + w:min(first + 2 * w - 1, TOP_ROW) + 1]
    # Reading: where no row of the next band lies at or under row 506 there is nothing to fall to.
    if further and 4 * (mean(above) - mean(further)) > size:
        return None
    showing, signal = frames_showing(frames, w, k)
    if 2 * showing < signal:
        return None
    # The mirror of the band's lower edge (row first) about N, as a row boundary; the rows under it, from the highest down.
    top = math.floor(Fraction(low * 1024, rate) - first)
    mirrored = levels[top - len(above):top]
    return {
        "lower_rate": low,
        "step_frequency": nearest(Fraction((k + 1) * rate, 1024)),
        "step_tenths": nearest(size / 100),
        "above_tenths": nearest((mean(above) - mean(mirrored)) / 100),
        "frames_showing": showing,
        "frames_with_signal": signal,
    }


def nyquist_edges(path):
    """{"is_searched": ..., "edges": [...]} of a fixture, as the manifests' model.nyquist_edges, highest first."""
    rate, stretches = read_stretches(path)
    if rate < 8000:
        return {"is_searched": False, "edges": []}
    frames = frame_rows(stretches, fft_size(rate))
    if not frames:
        return {"is_searched": True, "edges": []}
    levels = [thousandths(sum(row) / len(frames)) for row in zip(*frames)]
    found = (edge(frames, levels, rate, low) for low in reversed(candidates(rate)))
    return {"is_searched": True, "edges": [e for e in found if e]}


# The check against the manifests.

def differences(expected, actual):
    """What differs between a manifest's figures and the model's, beyond the tolerance."""
    if expected["is_searched"] != actual["is_searched"]:
        return [f"searched: manifest {expected['is_searched']}, model {actual['is_searched']}"]
    rates = [e["lower_rate"] for e in expected["edges"]], [e["lower_rate"] for e in actual["edges"]]
    if rates[0] != rates[1]:
        return [f"lower rates: manifest {rates[0]}, model {rates[1]}"]
    out = []
    for e, a in zip(expected["edges"], actual["edges"]):
        for key, value in e.items():
            bound = TOLERANCE_TENTHS if key.endswith("_tenths") else 0
            if abs(value - a[key]) > bound:
                out.append(f"{e['lower_rate']} Hz {key}: manifest {value}, model {a[key]}")
    return out


def golden_figures(path):
    """The figures of the golden report, for the fixtures whose manifest holds no model (the WAV files)."""
    spectrum = json.loads(path.read_text(encoding="utf-8"))["measurements"].get("spectrum")
    if spectrum is None:
        return None
    return {"is_searched": spectrum.get("isNyquistEdgeSearched", True), "edges": [
        {"lower_rate": e["lowerRate"]["value"], "step_frequency": e["stepFrequency"]["value"], "step_tenths": round(10 * e["step"]["value"]),
         "above_tenths": round(10 * e["above"]["value"]), "frames_showing": e["framesShowing"], "frames_with_signal": e["framesWithSignal"]}
        for e in spectrum["nyquistEdges"]]}


def check(audio):
    """The differences of one fixture, or None where neither its manifest nor its golden report holds a spectrum."""
    name = audio.with_suffix("")
    manifest = json.loads(Path(f"{name}.expected.json").read_text(encoding="utf-8"))
    expected = manifest.get("model", {}).get("nyquist_edges") or golden_figures(Path(f"{name}.measure.json"))
    if expected is None:
        return None
    actual = nyquist_edges(audio)
    out = differences(expected, actual)
    stated = manifest.get("expect_nyquist")
    if stated is not None and sorted(stated) != sorted(e["lower_rate"] for e in actual["edges"]):
        out.append(f"expect_nyquist {stated}, model {[e['lower_rate'] for e in actual['edges']]}")
    return out


def audio_files():
    return sorted(p for p in FIXTURES.iterdir() if p.suffix in (".flac", ".wav", ".w64", ".aiff"))


def main(names):
    if names:
        for name in names:
            path = next(p for p in audio_files() if p.stem == name)
            print(name, nyquist_edges(path))
        return 0
    checked = skipped = failed = found = 0
    for audio in audio_files():
        result = check(audio)
        if result is None:
            skipped += 1
            continue
        checked += 1
        for line in result:
            print(f"{audio.name}: {line}")
        failed += bool(result)
    print(f"{checked} files checked, {failed} differ, {skipped} without a spectrum")
    return 1 if failed or skipped or not checked else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
