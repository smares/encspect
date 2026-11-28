#!/usr/bin/env python3
"""Writes the synthetic measurement fixtures in tests/fixtures/measurement (synthetic-*.flac) and their manifests (*.expected.json).

The signals are made here with the standard library (docs/design/spectral-analysis.md, "Synthetic fixtures") and written as FLAC files with
flac_model.py's writer, so the files are reproducible byte for byte on every machine and CI regenerates and compares them. Step 3 of the rollout
(the PCM route) adds twins of some of them as WAV files, and of two as Wave64 and AIFF files, which hold the same integers (the measurements and the
decoded audio of a twin equal its FLAC file's), and fixtures that only WAV can hold (floats, non-finite samples, 33 and 65,535 channels).

    - sines at a bin center and between bins, a logarithmic sweep, and sines of 8, 24 and 32 bits;
    - noise band-limited exactly at 11, 16, 19 and 20.5 kHz at 44.1 kHz and at 16 kHz also at 48 kHz (lines at bin centers with fixed random phases, repeating
      with the period of the frame, so the edge is as sharp as the bins), the 16 kHz one with TPDF dither and quiet (-30, -45 and -60 dB,
      with dither), and at 8, 11.025 and 192 kHz; white noise at 2 kHz (the cutoff is not searched under 8 kHz);
    - natural rolloff: white noise through one, two and four cascaded biquad lowpass sections at 16 kHz;
    - mixed content (half band-limited, half wideband), band-limited noise followed by digital silence, an impulse then silence;
    - lines falling in a sloped lowpass (`lines-slope-*`) and pink noise upsampled by a windowed-sinc filter (`upsampled-*`, the spectral bandwidth and slope);
    - harmonics of 440 Hz (sparse spectra), stereo pairs with the side under the mid or equal to it (mid/side spectra) and lines with bins left out (holes);
    - 5.1 with a wideband LFE that must not set the cutoff;
    - a stream shorter than one frame, and one of more than 1,024 hops (the grids merge columns);
    - gaps: frames removed, and a jump of 2^40 samples; and the same audio at two block sizes;
    - loudness and true peak (step 5): 1 kHz sines at known levels (EBU Tech 3341's case 1 at 48 kHz, two levels 10 LU apart, a tone between silence and
      a quiet tone for the gates), 5.1 and 7.1 with the same tone in the back pair (weights 1.41 and 1.0), a gap, and sines at a quarter of the rate whose peaks
      lie between samples (44.1, 96 and 192 kHz: oversampling 4, 2 and none);
    - levels (step 2): a full-scale sine, the most negative code (8 bits), a full-scale square wave, DC offsets, clipping runs of 1, 2, 3, 5, 100 and
      across block boundaries, leading, trailing and middle silence (mono and stereo), 16-bit audio in 24-bit samples, an all-silent stream, runs
      and silence that a gap must keep apart, and 32-bit samples at full scale (sums wider than 64 bits).

Each manifest is worked out from the file by measurement_model.py (its own FFT, spectrum and waveform; its cutoff method is transliterated from the analyzer), plus what the signal
was built to have: the cutoff in hertz, or none. MeasurementFixtureTests holds the analyzer to the model and the construction.
"""

import hashlib
import json
import math
import pathlib
import struct
import sys

import aiff_model as aiff
import flac_model as m
import lossywav_figures as lf
import make_lossywav_fixtures as ml
import measurement_model as mm
import wav_model as wav

ROOT = pathlib.Path(__file__).resolve().parents[2]
OUT = ROOT / "tests" / "fixtures" / "measurement"


class Lcg:
    """A fixed linear congruential generator, so every run writes the same bytes."""

    def __init__(self, seed):
        self.state = seed & 0x7FFFFFFF

    def next(self):
        self.state = (self.state * 1103515245 + 12345) & 0x7FFFFFFF
        return self.state

    def uniform(self):
        """A number in [0, 1)."""
        return (self.next() >> 7) / 16777216.0

    def signed(self):
        return self.uniform() * 2 - 1


def quantize(values, bits, dither_seed=None, level=1.0):
    """Integers of bits bits: round(v * scale), with TPDF dither of one least significant bit before rounding where a seed is given."""
    scale = 1 << (bits - 1)
    low, high = -scale, scale - 1
    rng = Lcg(dither_seed) if dither_seed is not None else None
    out = []
    for v in values:
        x = v * level * scale
        if rng is not None:
            x += rng.uniform() + rng.uniform() - 1.0
        out.append(max(low, min(high, math.floor(x + 0.5))))
    return out


def lines(rate, highest_hz, rms_db, seed, length, lowest_hz=40.0, slope=None, gaps=()):
    """Lines at the centers of the bins of the frame the analyzer uses at this rate, from lowest_hz to highest_hz, with fixed random
    phases, repeated to length samples, at the given RMS level in dB relative to full scale. slope=(pass_hz, stop_db): the lines above pass_hz
    fall linearly in dB to stop_db at highest_hz (a sloped lowpass, as a long FIR filter makes); none lie above highest_hz. gaps: (first bin, bins)
    pairs of bins that hold no line (the phase of each is still drawn, so the other lines are the same as without the gaps)."""
    n = mm.fft_size(rate)
    low = math.ceil(lowest_hz * n / rate)
    high = math.floor(highest_hz * n / rate)
    rng = Lcg(seed)
    spectrum = [0j] * n
    for k in range(low, high + 1):
        phase = rng.uniform() * 2 * math.pi
        gain = 1.0
        if slope is not None and k * rate / n > slope[0]:
            gain = 10 ** (slope[1] * ((k * rate / n) - slope[0]) / (highest_hz - slope[0]) / 20)
        if any(first <= k < first + count for first, count in gaps):
            continue
        spectrum[k] = gain * complex(math.cos(phase), math.sin(phase))
        spectrum[n - k] = spectrum[k].conjugate()
    period = [v.real for v in mm.fft([c.conjugate() for c in spectrum])]
    rms = math.sqrt(sum(v * v for v in period) / n)
    gain = 10 ** (rms_db / 20) / rms
    return [period[i % n] * gain for i in range(length)]


def lines_q(rate, highest_hz, rms_db, seed, length, bits=16, dither=True):
    """The lines as integers, with TPDF dither of one least significant bit unless dither is off: a signal that repeats with the frame's
    period has quantization error that repeats too and so is itself a set of lines, which does not average away over frames as the floor of a
    recording does."""
    return quantize(lines(rate, highest_hz, rms_db, seed, length), bits, dither_seed=seed + 1 if dither else None)


def white(length, seed, rms_db):
    rng = Lcg(seed)
    gain = 10 ** (rms_db / 20) * math.sqrt(3)
    return [rng.signed() * gain for _ in range(length)]


def pink(length, seed, rms_db, tone_hz=330.0, tone_db=-30.0, rate=44100):
    """Pink noise (Paul Kellet's three-pole filter on white noise) at the given RMS level, with a sine of tone_hz added."""
    rng = Lcg(seed)
    b0 = b1 = b2 = 0.0
    out = []
    for _ in range(length):
        x = rng.signed()
        b0 = 0.99765 * b0 + x * 0.0990460
        b1 = 0.96300 * b1 + x * 0.2965164
        b2 = 0.57000 * b2 + x * 1.0526913
        out.append(b0 + b1 + b2 + x * 0.1848)
    rms = math.sqrt(sum(v * v for v in out) / length)
    gain = 10 ** (rms_db / 20) / rms
    tone = 10 ** (tone_db / 20) * math.sqrt(2)
    return [v * gain + tone * math.sin(2 * math.pi * ((tone_hz * 10 * i / rate) % 10) / 10) for i, v in enumerate(out)]


def biquad_lowpass(values, rate, hertz, sections):
    w0 = 2 * math.pi * hertz / rate
    alpha = math.sin(w0) / (2 * 0.7071067811865476)
    c = math.cos(w0)
    b0, b1, b2 = (1 - c) / 2, 1 - c, (1 - c) / 2
    a0, a1, a2 = 1 + alpha, -2 * c, 1 - alpha
    for _ in range(sections):
        x1 = x2 = y1 = y2 = 0.0
        out = []
        for x in values:
            y = (b0 * x + b1 * x1 + b2 * x2 - a1 * y1 - a2 * y2) / a0
            x2, x1, y2, y1 = x1, x, y1, y
            out.append(y)
        values = out
    return values


def resample(values, rate_in, rate_out, cutoff_hz, half_width=115):
    """The values at rate_in resampled to rate_out (an upsampling, so rate_out is at least rate_in) by a windowed-sinc filter, in doubles: the
    kernel is a sinc of cutoff cutoff_hz under a four-term Blackman-Harris window of 2 * half_width + 1 input samples (the transition from the
    pass band to the stop band is about 8 / (2 * half_width + 1) of rate_in wide), and each output sample is a sum over the input samples that
    lie under it, in a fixed order, so the result is the same on every machine. Each phase of the output (rate_out / gcd(rate_in, rate_out)
    of them) has its own taps."""
    divisor = math.gcd(rate_in, rate_out)
    step_in, step_out = rate_in // divisor, rate_out // divisor
    fc = cutoff_hz / rate_in
    taps = {}
    count = len(values)
    out = []
    for j in range(count * step_out // step_in):
        position, phase = divmod(j * step_in, step_out)
        if phase not in taps:
            fraction = phase / step_out
            row = []
            for k in range(-half_width, half_width + 2):
                x = k - fraction
                if abs(x) >= half_width + 1:
                    row.append(0.0)
                    continue
                u = math.pi * x / (half_width + 1)
                window = 0.35875 + 0.48829 * math.cos(u) + 0.14128 * math.cos(2 * u) + 0.01168 * math.cos(3 * u)
                arg = 2 * math.pi * fc * x
                row.append(2 * fc * (math.sin(arg) / arg if arg else 1.0) * window)
            taps[phase] = row
        total = 0.0
        row = taps[phase]
        for t, k in enumerate(range(position - half_width, position + half_width + 2)):
            if 0 <= k < count:
                total += row[t] * values[k]
        out.append(total)
    return out


def harmonics(rate, fundamental_hz, highest_hz, rms_db, seed, length):
    """Sines at the multiples of fundamental_hz up to highest_hz, the n-th with amplitude 1 / n and a fixed random phase, at the given RMS level: a
    sparse spectrum (the gaps between the harmonics hold nothing but the window's leakage)."""
    rng = Lcg(seed)
    parts = [(n * fundamental_hz, 1.0 / n, rng.uniform() * 2 * math.pi) for n in range(1, int(highest_hz // fundamental_hz) + 1)]
    out = [sum(a * math.sin(2 * math.pi * f * i / rate + ph) for f, a, ph in parts) for i in range(length)]
    rms = math.sqrt(sum(v * v for v in out) / length)
    gain = 10 ** (rms_db / 20) / rms
    return [v * gain for v in out]


def linear_sweep(rate, seconds, f0, f1, amplitude):
    """A sweep from f0 to f1 hertz, linear in frequency over the seconds."""
    length = int(rate * seconds)
    return [amplitude * math.sin(2 * math.pi * (f0 * (i / rate) + (f1 - f0) * (i / rate) ** 2 / (2 * seconds))) for i in range(length)]


def music_notes(rate, length, rms_db, seed):
    """Synthetic music at the given RMS level: a decaying harmonic note every quarter second (a fundamental 110 Hz times 2 to the power of a
    random number of semitones from 0 to 35, partials 1 / n up to just under the Nyquist frequency, the n-th decaying with exp(-0.4 n t), partial
    amplitudes falling 6 dB an octave above 4 kHz, each note lasting up to 1.2 s) and, with every second note, a noise hit of 80 ms (decaying
    with exp(-40 t), through a one-pole lowpass at 4 kHz): a spectrum that reaches the Nyquist frequency, as recordings do."""
    rng = Lcg(seed)
    out = [0.0] * length
    seconds = length / rate
    for k in range(int(seconds * 4)):
        start = int(k * 0.25 * rate)
        fundamental = 110.0 * 2 ** (int(rng.uniform() * 36) / 12)
        span = min(length - start, int(1.2 * rate))
        parts = []
        h = 1
        while h * fundamental < rate / 2 * 0.999:
            f = h * fundamental
            parts.append((f, (4000.0 / f if f > 4000.0 else 1.0) / h, rng.uniform() * 2 * math.pi, 0.4 * h))
            h += 1
        for i in range(span):
            t = i / rate
            note = 0.0
            for f, a, phase, decay in parts:
                note += a * math.sin(2 * math.pi * f * t + phase) * math.exp(-t * decay)
            out[start + i] += 0.2 * note * math.exp(-t * 3.0)
        if k % 2 == 0:
            hit = min(length - start, int(0.08 * rate))
            smooth = 0.0
            alpha = 1.0 - math.exp(-2 * math.pi * 4000.0 / rate)
            for i in range(hit):
                smooth += alpha * (rng.signed() * 1.7 * math.exp(-i / rate * 40) - smooth)
                out[start + i] += 0.3 * smooth
    rms = math.sqrt(sum(v * v for v in out) / length)
    gain = 10 ** (rms_db / 20) / rms
    return [v * gain for v in out]


def patched(rate, seconds, highest_hz, patches, seed, mix=1.0, rms_db=-30.0, changing=0):
    """Blocks of one frame (the analyzer's FFT size at this rate), each with spectral lines at the bin centers from 40 Hz to highest_hz of random amplitude (Rayleigh) and phase from a
    generator of its own, so that the used frames of the replicated bands (every second frame, which start at block starts) hold one block each. patches: (source low Hz, source high Hz, offset
    Hz) copy the complex lines of the source bins onto the bins an offset higher (a multiple of 4 bins, whole rows), after the lines below them were drawn; mix is the share of the copy's power in the
    target (the rest is a line drawn on its own); changing: the offset grows by this many rows in each block, over five blocks in turn. The signal is scaled to rms_db over the whole of it."""
    n = mm.fft_size(rate)
    rng = Lcg(seed)
    low, high = math.ceil(40.0 * n / rate), math.floor(highest_hz * n / rate)
    out = []
    for block in range(int(seconds * rate) // n + 1):
        spectrum = [0j] * n
        for k in range(low, high + 1):
            amplitude = math.sqrt(-2.0 * math.log(1.0 - rng.uniform() * 0.999999))
            phase = rng.uniform() * 2 * math.pi
            spectrum[k] = amplitude * complex(math.cos(phase), math.sin(phase))
        for source_low, source_high, offset in patches:
            shift = (offset * n) // rate + (4 * changing * (block % 5))
            for k in range(math.ceil(source_low * n / rate), math.floor(source_high * n / rate) + 1):
                target = k + shift
                if target <= high:
                    spectrum[target] = math.sqrt(mix) * spectrum[k] + math.sqrt(1.0 - mix) * spectrum[target]
        for k in range(1, n // 2):
            spectrum[n - k] = spectrum[k].conjugate()
        out.extend(v.real for v in mm.fft([c.conjugate() for c in spectrum]))
    out = out[:int(seconds * rate)]
    gain = 10 ** (rms_db / 20) / math.sqrt(sum(v * v for v in out) / len(out))
    return [v * gain for v in out]


def gliding_harmonics(rate, seconds, f0, f1, highest_hz, rms_db, seed):
    """Harmonics of a fundamental that glides exponentially from f0 to f1 over the length, the n-th with amplitude 1 / n and a fixed random phase."""
    rng = Lcg(seed)
    phases = [rng.uniform() * 2 * math.pi for _ in range(int(highest_hz // f0) + 1)]
    length = int(seconds * rate)
    out = []
    theta = 0.0
    for i in range(length):
        f = f0 * (f1 / f0) ** (i / length)
        theta += 2 * math.pi * f / rate
        top = int(highest_hz // f)
        out.append(sum(math.sin(n * theta + phases[n]) / n for n in range(1, top + 1)))
    gain = 10 ** (rms_db / 20) / math.sqrt(sum(v * v for v in out) / length)
    return [v * gain for v in out]


def sine_bin(rate, bin_numerator, bin_denominator, length, amplitude):
    """A sine at bin_numerator / bin_denominator bins of the frame, with an integer phase."""
    n = mm.fft_size(rate)
    period = n * bin_denominator
    return [amplitude * math.sin(2 * math.pi * ((bin_numerator * i) % period) / period) for i in range(length)]


def sweep(rate, seconds, f0, f1, amplitude):
    length = int(rate * seconds)
    ratio = f1 / f0
    k = 2 * math.pi * f0 * seconds / math.log(ratio)
    return [amplitude * math.sin(k * (ratio ** (i / (rate * seconds)) - 1)) for i in range(length)]


# ---- The FLAC writer ----

def best_fixed(samples):
    """The fixed predictor order 0 to 4 with the smallest sum of residual magnitudes."""
    best = None
    for order in range(5):
        total = 0
        for n in range(order, len(samples)):
            if order == 0:
                p = 0
            elif order == 1:
                p = samples[n - 1]
            elif order == 2:
                p = 2 * samples[n - 1] - samples[n - 2]
            elif order == 3:
                p = 3 * samples[n - 1] - 3 * samples[n - 2] + samples[n - 3]
            else:
                p = 4 * samples[n - 1] - 6 * samples[n - 2] + 4 * samples[n - 3] - samples[n - 4]
            total += abs(samples[n] - p)
        if best is None or total < best[0]:
            best = (total, order)
    return best[1]


def subframe_writer(samples, bits, wasted=False, verbatim=False):
    if all(s == samples[0] for s in samples):
        return lambda w: m.write_subframe(w, samples, "constant", bits)
    if verbatim:
        return lambda w: m.write_subframe(w, samples, "verbatim", bits)
    shift = 0
    if wasted:
        combined = 0
        for sample in samples:
            combined |= sample
        shift = (combined & -combined).bit_length() - 1 if combined else 0
    order = best_fixed(samples)
    partition_order = 0
    while partition_order < 5 and len(samples) % (1 << (partition_order + 1)) == 0 and (len(samples) >> (partition_order + 1)) > order + 16:
        partition_order += 1
    return lambda w: m.write_subframe(w, samples, "fixed", bits, wasted=shift, order=order, partition_order=partition_order, method=1 if bits > 16 else 0)


def flac_file(channels, rate, bits, block=4096, numbers=None, drop=(), md5_of=None, wasted=False, verbatim=False):
    """A FLAC file of the channels (lists of integers). The frames are fixed-size blocks numbered from 0 (numbers: the frame number
    of each block instead), and the blocks whose index is in drop are left out."""
    length = len(channels[0])
    blocks = [(i, range(start, min(start + block, length))) for i, start in enumerate(range(0, length, block))]
    frames = []
    kept = []
    for i, span in blocks:
        if i in drop:
            continue
        part = [c[span.start:span.stop] for c in channels]
        number = numbers[i] if numbers else i
        header = m.frame_header(number, len(span), rate, len(channels) - 1, bits)
        frames.append(m.write_frame(header, [subframe_writer(s, bits, wasted, verbatim) for s in part]))
        kept.append(part)
    width = (bits + 7) // 8
    pcm = bytearray()
    total = 0
    for part in kept:
        for k in range(len(part[0])):
            for ch in part:
                pcm += (ch[k] & ((1 << width * 8) - 1)).to_bytes(width, "little")
        total += len(part[0])
    md5 = hashlib.md5(pcm).digest()
    sizes = [len(f) for f in frames]
    info = m.streaminfo_body(min(block, length), block, min(sizes), max(sizes), rate, len(channels), bits, total, md5)
    return b"fLaC" + m.metadata_block(0, info, last=True) + b"".join(frames)


def damage_frame(data, index):
    """The file with one bit flipped in the coded audio of frame index, so that its CRC-16 fails and nothing else does: the first bit, from the middle
    of the frame on, that leaves the frame decodable with every other frame as it was."""
    frames = m.Stream(data).frames
    frame = frames[index]
    for at in range(frame["offset"] + frame["length"] // 2, frame["offset"] + frame["length"] - 2):
        for bit in range(8):
            candidate = bytearray(data)
            candidate[at] ^= 1 << bit
            parsed = m.Stream(bytes(candidate)).frames
            if len(parsed) == len(frames) and "channels" in parsed[index] and parsed[index]["status"] == ["crc16"] and all(
                    a["status"] == b["status"] and a.get("channels") == b.get("channels") for i, (a, b) in enumerate(zip(parsed, frames)) if i != index):
                return bytes(candidate)
    raise ValueError(f"no bit of frame {index} can be flipped alone")


def manifest(data, description, construction, layout=None):
    result = {"description": description, "length": len(data), "construction": construction, "model": mm.measure(data, layout)}
    if "nyquist_edges" in construction:
        found = [e["lower_rate"] for e in result["model"]["nyquist_edges"]["edges"]]
        if found != construction["nyquist_edges"]:
            raise SystemExit(f"the model finds Nyquist edges of the rates {found}, the construction says {construction['nyquist_edges']}")
    return result


FIXTURES = {}

# The three sources of the Nyquist edge fixtures (resampled-*, make_external_measurement_fixtures.py), each as floats from -1 to 1 at its rate.
NYQUIST_SOURCES = {
    "pink": "Pink noise with a 330 Hz tone, -20 dBFS RMS",
    "sweep": "A linear sweep from 20 Hz to 99.9 % of the Nyquist frequency in 1 s at -6 dBFS",
    "music": "Synthetic music (a decaying harmonic note every quarter second with partials to the Nyquist frequency, noise hits, 6 dB an octave down above 4 kHz), -18 dBFS RMS",
}


def nyquist_source(kind, rate, seconds=1):
    """The source of the given kind (a key of NYQUIST_SOURCES) at the rate, 1 s."""
    length = rate * seconds
    if kind == "pink":
        return pink(length, 100, -20.0, rate=rate)
    if kind == "sweep":
        return linear_sweep(rate, seconds, 20.0, rate / 2 * 0.999, 0.5)
    return music_notes(rate, length, -18.0, 7)


def add(name, description, channels, rate, bits, construction, block=4096, layout=None, **options):
    FIXTURES[name] = (description, channels, rate, bits, construction, block, layout, options)


def build():
    rate44, rate48 = 44100, 48000
    seconds = 1.0
    one = rate44 // 2
    n44, n48 = int(rate44 * seconds), int(rate48 * seconds)

    # Sines: a bin center and a quarter between two bins, at -6 dBFS, in 8, 16, 24 and 32 bits.
    add("sine-bin-center", "A sine at the center of bin 400 of the 4,096-point frame (about 4,306.6 Hz), amplitude 0.5.",
        [quantize(sine_bin(rate44, 400, 1, one, 0.5), 16)], rate44, 16, {"cutoff_hz": None, "unspecified": True, "tone_bin": 400, "tone_dbfs": -6.0})
    add("sine-between-bins", "A sine halfway between bins 400 and 401, amplitude 0.5.",
        [quantize(sine_bin(rate44, 801, 2, one, 0.5), 16)], rate44, 16, {"cutoff_hz": None, "unspecified": True})
    add("sine-8-bits", "The sine of bin 400 in 8 bits.", [quantize(sine_bin(rate44, 400, 1, one, 0.5), 8)], rate44, 8, {"cutoff_hz": None, "unspecified": True, "tone_bin": 400})
    add("sine-24-bits", "The sine of bin 400 in 24 bits.", [quantize(sine_bin(rate44, 400, 1, one, 0.5), 24)], rate44, 24, {"cutoff_hz": None, "unspecified": True, "tone_bin": 400})
    add("sine-32-bits", "The sine of bin 400 in 32 bits.", [quantize(sine_bin(rate44, 400, 1, one, 0.5), 32)], rate44, 32, {"cutoff_hz": None, "unspecified": True, "tone_bin": 400})
    add("sweep", "A logarithmic sweep from 100 Hz to 20 kHz in 2 s at amplitude 0.5.", [quantize(sweep(rate44, 2.0, 100.0, 20000.0, 0.5), 16)], rate44, 16,
        {"cutoff_hz": None, "unspecified": True, "sweep": [100, 20000, 2.0]})

    # Noise band-limited exactly: lines at bin centers.
    for rate, count in ((rate44, n44), (rate48, n48)):
        # 44.1 kHz has the four edges; 48 kHz only the 16 kHz one, to keep the files few.
        for edge in ((11000, 16000, 19000, 20500) if rate == rate44 else (16000,)):
            add(f"lines-{edge}-{rate}", f"Lines at the bin centers from 40 Hz to {edge} Hz at {rate} Hz with fixed random phases, -20 dBFS RMS{', with TPDF dither of one least significant bit' if not (rate == rate44 and edge == 16000) else ', undithered'}: a brickwall at {edge} Hz.",
                [lines_q(rate, edge, -20.0, edge + rate, count, dither=not (rate == rate44 and edge == 16000))], rate, 16, {"cutoff_hz": edge})
    sloped = quantize(lines(rate44, 17000, -20.0, 21, n44, slope=(15000, -90.0)), 16, dither_seed=22)
    add("lines-slope-15000-17000", "Lines at the bin centers from 40 Hz to 17 kHz, flat to 15 kHz and falling linearly to -90 dB at 17 kHz (a sloped lowpass), with TPDF dither of one least significant bit.",
        [sloped], rate44, 16, {"cutoff_hz": None, "pass_hz": 15000, "stop_hz": 17000})
    # Step 7b: lines flat to a frequency and falling linearly in dB to the stop level at the top, 1 s of mono, TPDF dither of one least significant bit;
    # the construction states the fall per kilohertz and that the spectrum falls to the top of the search.
    for pass_hz, top_hz, stop_db, rate in ((21000, 23900, -20.0, 48000), (18000, 22000, -40.0, rate44), (20000, 22000, -12.0, rate44), (19000, 22000, -6.0, rate44)):
        add(f"lines-slope-{pass_hz}-{top_hz}-{rate}", f"Lines at the bin centers from 40 Hz to {top_hz:,} Hz at {rate:,} Hz, flat to {pass_hz:,} Hz and falling linearly to {stop_db:g} dB at {top_hz:,} Hz "
            f"({-stop_db / ((top_hz - pass_hz) / 1000):.1f} dB per kHz), with TPDF dither of one least significant bit: a spectrum still falling at the top of the search.",
            [quantize(lines(rate, top_hz, -20.0, 31, rate, slope=(pass_hz, stop_db)), 16, dither_seed=32)], rate, 16,
            {"cutoff_hz": None, "no_cutoff": True, "slope_from_hz": pass_hz, "slope_to_hz": top_hz, "stop_db": stop_db})
    base = lines(rate44, 16000, -20.0, 7, n44)
    add("lines-16000-44100-dithered", "The 16 kHz lines with TPDF dither of one least significant bit.", [quantize(base, 16, dither_seed=11)], rate44, 16, {"cutoff_hz": 16000})
    for db in (30, 45, 60):
        add(f"lines-16000-44100-quiet-{db}", f"The 16 kHz lines lowered by {db} dB, with TPDF dither of one least significant bit.",
            [quantize(base, 16, dither_seed=11, level=10 ** (-db / 20))], rate44, 16, {"cutoff_hz": 16000, "level_db": -db, "hidden_by_dither": db == 60})
    add("lines-16000-44100-b1152", "The audio of lines-16000-44100 in blocks of 1,152 samples.", [quantize(lines(rate44, 16000, -20.0, 16000 + rate44, n44), 16)], rate44, 16,
        {"cutoff_hz": 16000, "same_audio_as": "synthetic-lines-16000-44100"}, block=1152)

    # Other rates.
    add("lines-3200-8000", "Lines up to 3,200 Hz at 8,000 Hz (the frame is 1,024 points).", [lines_q(8000, 3200, -20.0, 5, 16000)], 8000, 16, {"cutoff_hz": 3200})
    add("lines-4400-11025", "Lines up to 4,400 Hz at 11,025 Hz.", [lines_q(11025, 4400, -20.0, 6, 22050)], 11025, 16, {"cutoff_hz": 4400})
    add("lines-8000-22050", "Lines up to 8,000 Hz at 22,050 Hz (the frame is 2,048 points).", [lines_q(22050, 8000, -20.0, 8, 44100)], 22050, 16, {"cutoff_hz": 8000})
    add("lines-20000-192000", "Lines up to 20 kHz at 192 kHz (the frame is 16,384 points), -40 dBFS RMS, with TPDF dither of one least significant bit.", [lines_q(192000, 20000, -40.0, 9, 57600, bits=24)], 192000, 24,
        {"cutoff_hz": 20000})
    add("white-2000", "White noise at 2,000 Hz: under 8,000 Hz no cutoff is searched.", [quantize(white(4000, 3, -20.0), 16)], 2000, 16, {"cutoff_hz": None, "no_cutoff": True, "is_searched": False})
    add("white-44100", "White noise, -20 dBFS RMS: no cutoff.", [quantize(white(n44, 4, -20.0), 16)], rate44, 16, {"cutoff_hz": None, "no_cutoff": True})

    # Natural rolloff.
    noise = pink(n44, 21, -20.0)
    for sections in (1, 2, 4):
        add(f"rolloff-{sections}", f"Pink noise with a 330 Hz tone through {sections} cascaded second-order lowpass sections at 16 kHz: a gradual rolloff, no cutoff.",
            [quantize(biquad_lowpass(noise, rate44, 16000.0, sections), 16)], rate44, 16, {"cutoff_hz": None, "no_cutoff": True})

    # Mixed content.
    half = n44 // 2
    mixed = lines_q(rate44, 16000, -20.0, 31, half) + quantize(white(n44 - half, 32, -20.0), 16)
    add("mixed-half-and-half", "Half a second of 16 kHz lines, then as much white noise at the same level: part of the stream has the edge.", [mixed], rate44, 16,
        {"cutoff_hz": None, "no_cutoff": True})
    with_silence = lines_q(rate44, 16000, -20.0, 33, int(rate44 * 0.5)) + [0] * int(rate44 * 0.5)
    add("lines-16000-then-silence", "Half a second of 16 kHz lines and as much digital silence: the silent frames count as without signal.", [with_silence], rate44, 16,
        {"cutoff_hz": 16000})

    # Mixed content with a smaller and a larger part from the band-limited source (the half is above).
    for percent in (20, 80):
        part = n44 * percent // 100
        add(f"mixed-lines-{percent}-percent", f"{percent} % of the stream (the first {part} samples) is 16 kHz lines and the rest white noise at the same level: part of the stream has the edge.",
            [lines_q(rate44, 16000, -20.0, 31, part) + quantize(white(n44 - part, 32, -20.0), 16)], rate44, 16, {"cutoff_hz": None, "no_cutoff": True, "partial_percent": percent})

    # Upsampled content: pink noise with a 330 Hz tone at the source's rate, resampled by the windowed-sinc filter of resample() with its cutoff 1 kHz
    # under the source's Nyquist rate, then quantized with TPDF dither of one least significant bit.
    for source, target, bits in ((rate44, rate48, 16), (rate44, 96000, 16), (22050, rate44, 16), (rate44, rate48, 24)):
        base = pink(source, 21, -20.0, rate=source)
        add(f"upsampled-{source}-to-{target}" + ("-24-bit" if bits == 24 else ""), f"Pink noise with a 330 Hz tone at {source} Hz, -20 dBFS RMS, resampled to {target} Hz by a windowed-sinc filter (cutoff {(source // 2 - 1000) / 1000:g} kHz) and "
            f"quantized to {bits} bits with TPDF dither of one least significant bit: no content above the old Nyquist rate less the filter's transition.",
            [quantize(resample(base, source, target, source // 2 - 1000), bits, dither_seed=23)], target, bits,
            {"cutoff_hz": None, "unspecified": True, "source_rate": source, "resampler_cutoff_hz": source // 2 - 1000})

    # Nyquist edge (docs/design/spectral-analysis.md, Step 10): the three sources of the resampled fixtures (`resampled-*`, make_external_measurement_fixtures.py)
    # generated at the rate they would be converted to, so the content is not resampled and has no edge at a lower rate's Nyquist frequency.
    for source, rate, bits in (("pink", rate48, 16), ("sweep", rate48, 16), ("music", rate48, 16), ("pink", 96000, 16)):
        values = nyquist_source(source, rate)
        add(f"nyquist-{source}-{rate}-{bits}", f"{NYQUIST_SOURCES[source]} at {rate} Hz, quantized to {bits} bits with TPDF dither of one least significant bit and not resampled: the content reaches the Nyquist frequency.",
            [quantize(values, bits, dither_seed=rate + len(source))], rate, bits, {"cutoff_hz": None, "unspecified": True, "nyquist_edges": []})
    # Lines that end at 22,050 Hz in a 48 kHz file: a lowpass at a lower rate's Nyquist frequency, by construction, which the edge cannot tell from a converter's.
    add("nyquist-lines-22050-48000", "Lines at the bin centers of the 4,096-point frame from 40 Hz to 22,050 Hz at 48 kHz, -20 dBFS RMS, TPDF dither of one least significant bit: a lowpass at the Nyquist frequency of 44,100 Hz.",
        [lines_q(rate48, 22050, -20.0, 41, n48)], rate48, 16, {"cutoff_hz": 22050, "nyquist_edges": [44100]})
    # Two edges: lines up to 16 kHz with the floor of 16 bits, taken from 44.1 to 96 kHz by the windowed-sinc filter and quantized to 24 bits: the 16-bit floor ends at the old Nyquist
    # frequency, over the 24-bit floor, and the lines end at 16 kHz over the 16-bit floor.
    base16 = lines_q(rate44, 16000, -20.0, 43, rate44)
    add("nyquist-two-edges-16000-22050-96000", "Lines to 16 kHz at 44.1 kHz with TPDF dither at 16 bits (-20 dBFS RMS), resampled to 96 kHz by a windowed-sinc filter (cutoff 21.8 kHz, 601 taps) and quantized to 24 bits with TPDF dither: "
        "the lines end at 16 kHz over the 16-bit floor, which ends at 22,050 Hz over the 24-bit floor.",
        [quantize(resample([v / 32768 for v in base16], rate44, 96000, 21800, half_width=300), 24, dither_seed=47)], 96000, 24,
        {"cutoff_hz": None, "unspecified": True, "nyquist_edges": [44100, 32000]})

    # Sparse spectra: a harmonic tone of 440 Hz with harmonics up to 20 kHz (the gaps between them are not a ceiling) and one whose harmonics end at 8 kHz
    # (a ceiling at 8 kHz in every frame, which the cutoff finds as well).
    add("harmonic-440-20000", "Harmonics of 440 Hz up to 20 kHz (amplitude 1 / n, fixed random phases), -20 dBFS RMS, with TPDF dither of one least significant bit: a sparse spectrum.",
        [quantize(harmonics(rate44, 440.0, 20000.0, -20.0, 81, n44), 16, dither_seed=82)], rate44, 16, {"cutoff_hz": None, "unspecified": True, "harmonics_to_hz": 20000})
    add("harmonic-440-8000", "Harmonics of 440 Hz up to 8 kHz (amplitude 1 / n, fixed random phases), -20 dBFS RMS, with TPDF dither of one least significant bit: the band of an instrument.",
        [quantize(harmonics(rate44, 440.0, 8000.0, -20.0, 83, n44), 16, dither_seed=84)], rate44, 16, {"cutoff_hz": None, "unspecified": True, "harmonics_to_hz": 8000})

    # Stereo, for the mid and side spectra (docs/design/spectral-analysis.md, Step 7 (c)): mid lines to 16 kHz and side lines to 11 kHz 10 dB lower (left is
    # mid + side, right mid - side, so the mid spectrum has the edge at 16 kHz and the side spectrum at 11 kHz), identical channels (a side of no
    # power), and independent noise in each channel (mid and side alike).
    mid_lines, side_lines = lines(rate44, 16000, -23.0, 91, n44), lines(rate44, 11000, -33.0, 92, n44)
    add("stereo-mid-16000-side-11000", "Stereo: left is mid + side and right mid - side, the mid signal lines at the bin centers from 40 Hz to 16 kHz (-23 dBFS RMS) and the side signal lines up to 11 kHz, 10 dB lower, "
        "each channel with TPDF dither of one least significant bit: a mid cutoff of 16 kHz and a side cutoff of 11 kHz.",
        [quantize([a + b for a, b in zip(mid_lines, side_lines)], 16, dither_seed=93), quantize([a - b for a, b in zip(mid_lines, side_lines)], 16, dither_seed=94)], rate44, 16,
        {"cutoff_hz": None, "unspecified": True, "mid_cutoff_hz": 16000, "side_cutoff_hz": 11000})
    shared = pink(n44, 97, -20.0)
    add("stereo-identical-channels", "Stereo with the same pink noise (and 330 Hz tone) in both channels, without dither: the side signal has no power at all.",
        [quantize(shared, 16), quantize(shared, 16)], rate44, 16, {"cutoff_hz": None, "unspecified": True, "side_has_power": False})
    add("stereo-independent-noise", "Stereo with white noise from two generators in the channels, -20 dBFS RMS each: the mid and side spectra are alike.",
        [quantize(white(n44, 95, -20.0), 16), quantize(white(n44, 96, -20.0), 16)], rate44, 16, {"cutoff_hz": None, "no_cutoff": True, "mid_and_side_alike": True})

    # The replicated bands (docs/design/spectral-analysis.md, Step 9), 3 s of mono each (32 frames used) of random lines in blocks of one frame, -30 dBFS RMS, TPDF dither of one least significant bit:
    # the lines of a source range copied onto the bins an offset higher (whole rows) in every block, as built, found from the copy's start; a copy blended with noise at half its power; an
    # offset that changes with every block (none); two patches; a patch narrower than a band; white noise; and sustained harmonic sounds, which match themselves at every multiple of the pitch.
    three = rate44 * 3
    replicated = [
        ("replicated-copy-5000", "lines from 40 Hz to 13 kHz, the lines from 3 to 8 kHz copied 5 kHz up onto the bins from 8 to 13 kHz in every block: found from about 8 kHz, 5 kHz up",
         {"highest_hz": 13000, "patches": [(3000, 8000, 5000)]}, 8000),
        ("replicated-two-patches", "lines from 40 Hz to 14 kHz, the lines from 2 to 6 kHz copied 6 kHz up and those from 2 to 4 kHz copied 10 kHz up (onto 12 to 14 kHz): found from about 8 kHz with two offsets",
         {"highest_hz": 14000, "patches": [(2000, 6000, 6000), (2000, 4000, 10000)]}, 8000),
        ("replicated-narrow-patch", "lines from 40 Hz to 13 kHz, a patch of 600 Hz (3 to 3.6 kHz copied 5 kHz up) and a patch of 3 kHz (3 to 6 kHz copied 10 kHz up, onto 13 to 16 kHz, cut at 13 kHz): "
         "the narrow patch is narrower than a band of 1 kHz", {"highest_hz": 13000, "patches": [(3000, 3600, 5000), (3000, 6000, 7500)]}, 10500),
        ("replicated-blend-50", "as replicated-copy-5000 with the copy blended with a line of its own at half the power each: lower shares",
         {"highest_hz": 13000, "patches": [(3000, 8000, 5000)], "mix": 0.5}, 8000),
        ("replicated-offset-changes", "as replicated-copy-5000 with the offset growing by one row (43 Hz) in each block over five blocks in turn: the offset changes with every frame, none found",
         {"highest_hz": 13000, "patches": [(3000, 8000, 5000)], "changing": 1}, None),
    ]
    for name, what, kwargs, from_hz in replicated:
        add(name, f"Mono, 3 s: {what}.", [quantize(patched(rate44, 3, seed=301 + len(name), **kwargs), 16, dither_seed=302)], rate44, 16,
            {"cutoff_hz": None, "unspecified": True, "replicated_from_hz": from_hz})
    add("replicated-white-noise", "Mono, 3 s of white noise, -30 dBFS RMS: no replicated bands.", [quantize(white(three, 311, -30.0), 16, dither_seed=312)], rate44, 16,
        {"cutoff_hz": None, "no_cutoff": True, "replicated_from_hz": None})
    add("replicated-sawtooth-220", "Mono, 3 s: harmonics of 220 Hz up to 20 kHz (amplitude 1 / n, fixed random phases), -30 dBFS RMS: the fine structure repeats at every multiple of 220 Hz, so the bands are periodic and none is found.",
        [quantize(harmonics(rate44, 220.0, 20000.0, -30.0, 313, three), 16, dither_seed=314)], rate44, 16, {"cutoff_hz": None, "unspecified": True, "replicated_from_hz": None})
    add("replicated-glide", "Mono, 3 s: harmonics of a fundamental gliding from 220 to 440 Hz (amplitude 1 / n, fixed random phases) up to 20 kHz, -30 dBFS RMS: periodic bands, none found.",
        [quantize(gliding_harmonics(rate44, 3, 220.0, 440.0, 20000.0, -30.0, 315), 16, dither_seed=316)], rate44, 16, {"cutoff_hz": None, "unspecified": True, "replicated_from_hz": None})


    # Inter-channel coherence (docs/design/spectral-analysis.md, Step 8), 0.6 s (11 frames) of lines at the bin centers in each channel, each with TPDF dither of one least significant bit:
    # a side 12 dB under the mid (the coherence of the two channels is about 0.78, 79 % at the top band: none found), independent low bands under 3.9 kHz with the same high signal above 4.1 kHz in both
    # channels at half the level in the right (coherence 1: a run from about 4 kHz), the same with the right's factor alternating between 1 and a half every 384 samples (a Layer II scale
    # factor part) and every 1,152 (a Layer III granule pair), with its sign flipping every 960 samples (the sign that cancels the cross-spectrum: none found), and the right channel the
    # left delayed by 1 ms (the phase turns once round a kilohertz: none found).
    short = int(rate44 * 0.6)
    mid_c, side_c = lines(rate44, 20000, -20.0, 111, short), lines(rate44, 20000, -32.0, 112, short)
    add("coherence-side-12-db", "Stereo, 0.6 s: left is mid + side and right mid - side, the mid signal lines at the bin centers from 40 Hz to 20 kHz (-20 dBFS RMS) and the side signal lines 12 dB lower, "
        "each channel with TPDF dither of one least significant bit: the coherence of the pair is about 0.78 (79 % at the top band), so no inter-channel coherence is found.",
        [quantize([a + b for a, b in zip(mid_c, side_c)], 16, dither_seed=113), quantize([a - b for a, b in zip(mid_c, side_c)], 16, dither_seed=114)], rate44, 16,
        {"cutoff_hz": None, "unspecified": True, "coherence_from_hz": None})
    low_l, low_r = lines(rate44, 3900, -20.0, 115, short), lines(rate44, 3900, -20.0, 116, short)
    high = lines(rate44, 20000, -20.0, 117, short, lowest_hz=4100.0)

    def shaped(gains):
        return [h * g for h, g in zip(high, gains)]

    steady = [0.5] * short
    cases = [
        ("coherence-above-4000", "the right channel's high signal half the left's all the time", steady, "a run of coherence 1 from about 4 kHz", 4000),
        ("coherence-factor-384", "the right channel's high factor alternating between 1 and 0.5 every 384 samples", [1.0 if (i // 384) % 2 == 0 else 0.5 for i in range(short)],
         "a run from about 4 kHz (the coherence of a factor that changes is 0.9)", 4000),
        ("coherence-factor-1152", "the right channel's high factor alternating between 1 and 0.5 every 1,152 samples", [1.0 if (i // 1152) % 2 == 0 else 0.5 for i in range(short)],
         "a run from about 4 kHz (0.9)", 4000),
        ("coherence-sign-960", "the right channel's high signal flipping its sign every 960 samples", [0.5 if (i // 960) % 2 == 0 else -0.5 for i in range(short)],
         "none found: the sign flips cancel the cross-spectrum", None),
    ]
    for name, what, gains, result, from_hz in cases:
        add(name, f"Stereo, 0.6 s: independent lines under 3.9 kHz in each channel and the same lines from 4.1 kHz to 20 kHz in both, -20 dBFS RMS, {what}, each channel with TPDF dither of one least significant bit: {result}.",
            [quantize([a + b for a, b in zip(low_l, high)], 16, dither_seed=118), quantize([a + b for a, b in zip(low_r, shaped(gains))], 16, dither_seed=119)], rate44, 16,
            {"cutoff_hz": None, "unspecified": True, "coherence_from_hz": from_hz})
    full = lines(rate44, 20000, -20.0, 121, short + 44)
    add("coherence-delay-1-ms", "Stereo, 0.6 s: lines at the bin centers from 40 Hz to 20 kHz in the left channel and the same signal 44 samples (1 ms) later in the right, each channel with TPDF dither of one least significant bit: "
        "the phase of the cross-spectrum turns once round a kilohertz, so no inter-channel coherence is found.",
        [quantize(full[44:], 16, dither_seed=122), quantize(full[:short], 16, dither_seed=123)], rate44, 16, {"cutoff_hz": None, "unspecified": True, "coherence_from_hz": None})

    # Spectral holes (Step 7 (d)): lines at every bin center to 20 kHz with bands of 2, 4, 8 and 16 rows (4 bins a row at 4,096 points) left out in every frame, at rows 80, 160, 240 and 360;
    # a row of a band that is next to content reads the window's leakage, so only the inner rows are holes (none for the band of 2 rows). And one band of 8 rows at row 200 left out in the second half of the stream only.
    bands = [(80 * 4, 2 * 4), (160 * 4, 4 * 4), (240 * 4, 8 * 4), (360 * 4, 16 * 4)]
    add("holes-bands-2-4-8-16", "Lines at every bin center from 40 Hz to 20 kHz, -20 dBFS RMS, with TPDF dither of one least significant bit, with bands of 2, 4, 8 and 16 rows (8, 16, 32 and 64 bins) left out "
        "in every frame at rows 80, 160, 240 and 360: holes in the inner rows of each band.",
        [quantize(lines(rate44, 20000, -20.0, 71, n44, gaps=bands), 16, dither_seed=72)], rate44, 16,
        {"cutoff_hz": 20000, "hole_bands": [{"first_row": 80, "rows": 2}, {"first_row": 160, "rows": 4}, {"first_row": 240, "rows": 8}, {"first_row": 360, "rows": 16}]})
    first_half = lines(rate44, 20000, -20.0, 73, half)
    second_half = lines(rate44, 20000, -20.0, 73, n44 - half, gaps=[(200 * 4, 8 * 4)])
    add("holes-band-in-half-of-the-frames", "The same lines at -20 dBFS RMS with a band of 8 rows left out at row 200 in the second half of the stream only: the band is a hole in the frames of the second half.",
        [quantize(first_half + second_half, 16, dither_seed=74)], rate44, 16, {"cutoff_hz": 20000, "hole_bands": [{"first_row": 200, "rows": 8, "second_half_only": True}]})

    # Silence after an impulse.
    for rate in (rate44, rate48):
        samples = [0] * int(rate * 1.5)
        samples[1000] = 30000
        add(f"impulse-silence-{rate}", "An impulse of 30,000 at sample 1,000, then digital silence.", [samples], rate, 16, {"cutoff_hz": None, "no_cutoff": True})

    # 5.1: five channels with a 8 kHz brickwall, the LFE wideband.
    rate22 = 22050
    channels = [lines_q(rate22, 8000, -30.0, 40 + c, 22050) for c in (0, 1, 2)]
    lfe = quantize(white(22050, 50, -30.0), 16)
    surrounds = [lines_q(rate22, 8000, -30.0, 43 + c, 22050) for c in (0, 1)]
    add("surround-5-1-wideband-lfe", "Six channels at 22,050 Hz: five with lines up to 8 kHz and a wideband LFE, which the combined spectrum leaves out.",
        channels + [lfe] + surrounds, rate22, 16, {"cutoff_hz": 8000, "lfe_channel": 3})

    # Short and long streams.
    add("short-1000-samples", "A stream of 1,000 samples, shorter than one frame: measured as one frame padded with zeros.", [quantize(white(1000, 61, -20.0), 16)], rate44, 16,
        {"cutoff_hz": None, "no_cutoff": True})
    long_samples = [0] * (rate44 * 48)
    burst = quantize(white(8192, 62, -10.0), 16)
    for second in (10, 25, 40):
        long_samples[rate44 * second:rate44 * second + 8192] = burst
    add("long-bursts-48-seconds", "48 s of digital silence with a burst of white noise at 10, 25 and 40 s: more than 1,024 hops, so the grid merges its columns.", [long_samples], rate44, 16,
        {"cutoff_hz": None, "no_cutoff": True, "bursts_at_seconds": [10, 25, 40]})

    # Gaps.
    gap_audio = lines_q(rate44, 16000, -20.0, 71, int(rate44 * 1.0))
    add("gap-frames-removed", "The 16 kHz lines with the fourth and fifth frames removed: the positions jump by 8,192 samples.", [gap_audio], rate44, 16,
        {"cutoff_hz": 16000, "lost_samples": 8192}, drop=(3, 4))
    add("gap-jump-2-40", "Two blocks, then two more numbered 2^28 frames later: the positions jump by about 2^40 samples.", [gap_audio[:16384]], rate44, 16,
        {"cutoff_hz": None, "unspecified": True, "jump": 1 << 40}, numbers=[0, 1, 1 << 28, (1 << 28) + 1])

    add_levels()
    add_lowbits()
    add_loudness()


def small_noise(length, seed, amplitude=300, nonzero=False):
    """Integers in [-amplitude, amplitude] from the fixed generator; with nonzero, never 0 (so silence is only where it is put)."""
    rng = Lcg(seed)
    out = []
    for _ in range(length):
        v = math.floor(rng.signed() * amplitude + 0.5)
        out.append(v if v != 0 or not nonzero else 1)
    return out


def add_levels():
    """The fixtures of the levels (docs/design/spectral-analysis.md, "Levels"). Each carries what it was built to have in construction["levels"]
    (stream and channels), exact where the construction fixes a figure; the model's figures are checked against the analyzer as for every fixture."""
    rate = 44100
    unspecified = {"cutoff_hz": None, "unspecified": True}

    sine = [max(-32768, min(32767, math.floor(32768 * math.sin(2 * math.pi * (i % 441) / 441) + 0.5))) for i in range(8820)]
    add("levels-sine-full-scale", "A sine of amplitude 1.0 with a period of 441 samples in 16 bits: its peak is clamped to 32,767.", [sine], rate, 16,
        dict(unspecified, levels={"stream": {"highest_magnitude": 32768 if min(sine) == -32768 else 32767}}))

    low = small_noise(4096, 3, 60)
    low[1000:1004] = [-128] * 4
    low[2000] = 127
    add("levels-most-negative-8-bits", "8-bit noise with four samples of the most negative code, -128, and one of +127: the most negative code counts as full scale.", [low], rate, 8,
        dict(unspecified, levels={"stream": {"highest_magnitude": 128, "sample_peak_tenths": 0, "clipping_runs": 1, "clipped_samples": 4, "longest_clipping_run": 4}}))

    square = [32767 if (i // 50) % 2 == 0 else -32768 for i in range(5000)]
    add("levels-square-full-scale", "A square wave between +32,767 and -32,768 with a half period of 50 samples: RMS and peak read 0 dBFS, every half period is a run.", [square],
        rate, 16, dict(unspecified, levels={"stream": {"sample_peak_tenths": 0, "rms_tenths": 0, "clipping_runs": 100, "clipped_samples": 5000, "longest_clipping_run": 50}}))

    left = [1000 + (200 if i % 2 == 0 else -200) for i in range(8192)]
    right = [-300 + (100 if i % 2 == 0 else -100) for i in range(8192)]
    add("levels-dc-offset", "Two channels alternating around a constant: 1,000 (left) and -300 (right) in 16 bits, so the means are exact.", [left, right], rate, 16,
        dict(unspecified, levels={"stream": {"dc_micropercent": 3051758}, "channels": [{"dc_micropercent": 3051758, "highest_magnitude": 1200}, {"dc_micropercent": -915527, "highest_magnitude": 400}]}))

    runs = small_noise(8192, 5, 300)
    runs[0:3] = [32767] * 3
    runs[100] = 32767
    runs[200:202] = [32767] * 2
    runs[300:303] = [32767] * 3
    runs[400:403] = [-32768] * 3
    runs[500:600] = [32767] * 100
    runs[700:704] = [32767, 32767, -32768, -32768]
    runs[4094:4099] = [-32768] * 5
    runs[8188:8192] = [32767] * 4
    add("levels-clipping-runs", "Noise with runs at the extreme codes: 1 and 2 samples (not runs), 3 at the start, 3 at each extreme, 100, two of 2 at opposite extremes side by side, 5 across a block boundary and 4 at the end.",
        [runs], rate, 16, dict(unspecified, levels={"stream": {"clipping_runs": 6, "clipped_samples": 118, "longest_clipping_run": 100}}))

    mono_silence = [0] * 1000 + small_noise(4000, 7, 299, nonzero=True) + [0] * 500 + small_noise(3000, 8, 299, nonzero=True) + [0] * 2000
    add("levels-silence-positions", "Noise that never reaches 0 with 1,000 samples of digital silence at the start, 500 in the middle and 2,000 at the end.", [mono_silence], rate, 16,
        dict(unspecified, levels={"stream": {"silent_at_start": 1000, "silent_at_end": 2000, "zero_samples": 3500, "low_bits_unused": 0}}))

    first = [0] * 3000 + small_noise(5192, 9, 299, nonzero=True)
    second = [0] * 1000 + small_noise(6692, 10, 299, nonzero=True) + [0] * 500
    add("levels-silence-stereo", "Two channels of noise that never reaches 0: the left silent for its first 3,000 samples, the right for its first 1,000 and last 500; the sample frames silent in both are the first 1,000.",
        [first, second], rate, 16, dict(unspecified, levels={"stream": {"silent_at_start": 1000, "silent_at_end": 0, "zero_samples": 1000},
                                                             "channels": [{"silent_at_start": 3000, "silent_at_end": 0, "zero_samples": 3000}, {"silent_at_start": 1000, "silent_at_end": 500, "zero_samples": 1500}]}))

    audio = small_noise(8192, 11, 20000)
    add("levels-low-bits-24-in-16", "16-bit noise as 24-bit samples shifted left by 8 (left) and by 12 (right): the low bits that are never set.",
        [[v << 8 for v in audio], [v << 12 for v in small_noise(8192, 12, 2000)]], rate, 24,
        dict(unspecified, levels={"stream": {"low_bits_unused": 8}, "channels": [{"low_bits_unused": 8}, {"low_bits_unused": 12}]}), wasted=True)

    add("levels-silent", "8,192 samples of digital silence: no peak, no level, no bit in use.", [[0] * 8192], rate, 16,
        dict(unspecified, levels={"stream": {"sample_peak_tenths": None, "rms_tenths": None, "dc_micropercent": 0, "silent_at_start": 8192, "silent_at_end": 8192, "zero_samples": 8192, "low_bits_unused": None}}))

    gap_audio = small_noise(8192, 13, 299, nonzero=True)
    gap_audio[0:1024] = [0] * 1024
    gap_audio[2048:2248] = [0] * 200
    gap_audio[3070:3072] = [32767] * 2
    gap_audio[4096] = 32767
    gap_audio[4820:5120] = [0] * 300
    gap_audio[6144:8192] = [0] * 2048
    add("levels-gaps", "Blocks of 1,024 samples with the second, fourth and sixth removed: the first block and the start of the third are silent (the stretch at the start ends at the gap), two samples at +32,767 end the third block and one starts the fifth (no run), 300 zeros end the fifth block, and the last two blocks are silent (the stretch at the end starts after the gap).",
        [gap_audio], rate, 16, dict(unspecified, levels={"stream": {"clipping_runs": 0, "silent_at_start": 1024, "silent_at_end": 2048, "zero_samples": 3572}}), block=1024, drop=(1, 3, 5))

    damaged = small_noise(8192, 14, 299, nonzero=True)
    damaged[0:1024] = [0] * 1024
    damaged[2548:3500] = [0] * 952
    damaged[3500:3503] = [32767] * 3
    damaged[3503:4640] = [0] * 1137
    add("levels-crc16-fails", "Blocks of 1,024 samples of noise that never reaches 0 but where silence is put: the first block, 2,548 to 3,500 and 3,503 to 4,640 are silent, and three samples at +32,767 "
        "stand in the fourth block, whose coded audio has one bit flipped, so its CRC-16 fails. The frame is decoded and written, but the measurements leave it out as withheld samples and "
        "measure after it as after a gap: the stretch of silence is cut in two at the frame and the full-scale run is not counted.",
        [damaged], rate, 16, dict(unspecified, levels={"stream": {"clipping_runs": 0, "silent_at_start": 1024, "silent_at_end": 0, "zero_samples": 1024 + 524 + 544}}, withheld_samples=1024,
                                  damaged_frame=3), block=1024, damage=3)

    wide = [2147483647 if i % 128 < 96 else -2147483648 for i in range(4096)]
    add("levels-full-scale-32-bits", "A 32-bit square wave between +2,147,483,647 and -2,147,483,648, high for 96 and low for 32 samples of every 128: the sum of squares passes 2^64 within two samples.",
        [wide], rate, 32, dict(unspecified, levels={"stream": {"sample_peak_tenths": 0, "clipping_runs": 64, "clipped_samples": 4096, "longest_clipping_run": 96, "highest_magnitude": 2147483648}}), verbatim=True)


    add_level_figures(rate, unspecified)


def add_level_figures(rate, unspecified):
    """The fixtures of the silence stretches and of clipping at the bits in use (docs/design/spectral-analysis.md, "Step 6")."""
    # Clipping at the extremes of the bits in use: 16-bit audio in 24-bit samples tops out at 0x7FFF00, which is its extreme; 0x7FFE00 is not.
    top16, bottom = 0x7FFF00, -0x800000
    left = [v << 8 for v in small_noise(8192, 21, 20000)]
    left[100:103] = [top16] * 3
    left[4080:4130] = [top16] * 50
    left[300:304] = [bottom] * 4
    left[500:502] = [top16] * 2
    left[600:603] = [0x7FFE00] * 3
    right = [v << 8 for v in small_noise(8192, 22, 20000)]
    right[2000:2003] = [top16] * 3
    add("levels-clipping-16-in-24", "24-bit stereo made of 16-bit noise shifted left by 8, so that its extremes are 0x7FFF00 and -0x800000. Left: runs of 3 and 50 at 0x7FFF00 (the 50 across the block boundary at 4,096) and 4 at -0x800000, "
        "a run of 2 at 0x7FFF00 and one of 3 at 0x7FFE00 (neither counts). Right: a run of 3 at 0x7FFF00. Both signs count at the 16 bits in use.",
        [left, right], rate, 24, dict(unspecified, levels={"stream": {"clipping_runs": 4, "clipped_samples": 60, "longest_clipping_run": 50, "low_bits_unused": 8},
                                                           "channels": [{"clipping_runs": 3, "clipped_samples": 57, "longest_clipping_run": 50}, {"clipping_runs": 1, "clipped_samples": 3, "longest_clipping_run": 3}]}), wasted=True)

    # The bits in use fall within the stream, and the runs counted at the extremes of the earlier ones are dropped.
    def falls(final):
        audio = [v << 8 for v in small_noise(3000, 23, 20000)] + [v << 4 for v in small_noise(3000, 24, 200000)]
        audio[200:205] = [top16] * 5
        audio[210:214] = [bottom] * 4
        audio[3500:3505] = [0x7FFFF0] * 5
        audio[3600:3603] = [bottom] * 3
        if final == 24:
            audio[5000] |= 1
        return audio
    add("levels-clipping-bits-in-use-falls", "24-bit mono: 16-bit noise shifted left by 8 with a run of 5 at 0x7FFF00 and one of 4 at -0x800000, then 20-bit noise shifted left by 4 with a run of 5 at 0x7FFFF0 and one of 3 at -0x800000, "
        "then one odd sample: the bits in use end at 24, so neither positive run is at an extreme and only the negative ones count.", [falls(24)], rate, 24,
        dict(unspecified, levels={"stream": {"clipping_runs": 2, "clipped_samples": 7, "longest_clipping_run": 4, "low_bits_unused": 0}}))
    add("levels-clipping-20-in-24", "The same without the odd sample: the bits in use end at 20, so only the run at 0x7FFFF0 counts at the positive end (and both negative runs).", [falls(20)], rate, 24,
        dict(unspecified, levels={"stream": {"clipping_runs": 3, "clipped_samples": 12, "longest_clipping_run": 5, "low_bits_unused": 4}}), wasted=True)

    # Digital silence of at least 10 ms: 221 samples at 22,050 Hz.
    rate22 = 22050

    def music(length, seed, frequency, amplitude):
        return [v if v != 0 else 1 for v in (math.floor(amplitude * (0.6 + 0.4 * math.sin(2 * math.pi * i / 3000)) * math.sin(2 * math.pi * frequency * i / rate22) + 0.5) for i in range(length))]

    def quiet(length, frequency):
        """A sine of amplitude 1.4 rounded without dither: it reads 0 near each zero crossing, about 25 samples at a time, which is under the minimum. The ends are not 0."""
        out = [math.floor(1.4 * math.sin(2 * math.pi * frequency * i / rate22) + 0.5) for i in range(length)]
        out[0], out[-1] = 2, 2
        return out

    zeros = lambda n: [0] * n
    left = zeros(1) + music(5000, 1, 440, 3000) + zeros(220) + music(3000, 2, 440, 3000) + zeros(221) + quiet(4000, 100) + zeros(2000) + music(2000, 3, 440, 3000) + zeros(1000)
    right = zeros(1) + music(5000, 4, 660, 3000) + zeros(220) + music(3000, 5, 660, 3000) + zeros(221) + quiet(4000, 130) + music(2000, 6, 660, 3000) + music(2000, 7, 660, 3000) + zeros(1000)
    add("levels-silence-stretches", "22,050 Hz stereo (the minimum is 221 samples): tones with an envelope, one zero frame at the start (under the minimum), stretches of 220 and 221 zero frames (only the second counts), "
        "a passage of a sine rounded without dither whose zero crossings make runs of about 25 zeros, a stretch of 2,000 zeros in the left channel only, and 1,000 zero frames at the end.",
        [left, right], rate22, 16, dict(unspecified, levels={"stream": {"silent_stretches": 2, "silent_samples": 1221, "longest_silent_stretch": 1000, "silent_at_start": 0, "silent_at_end": 1000},
                                                             "channels": [{"silent_stretches": 3, "silent_samples": 3221, "longest_silent_stretch": 2000, "silent_at_start": 0, "silent_at_end": 1000},
                                                                          {"silent_stretches": 2, "silent_samples": 1221, "longest_silent_stretch": 1000, "silent_at_start": 0, "silent_at_end": 1000}]}))

    gapped = small_noise(8192, 25, 299, nonzero=True)
    gapped[1748:2048] = zeros(300)
    gapped[3072:3372] = zeros(300)
    gapped[4620:5120] = zeros(500)
    add("levels-silence-stretches-gaps", "44.1 kHz noise in blocks of 1,024 with the third and the sixth removed: 300 zero frames end the block before the first gap and 300 start the block after it (two parts under the minimum of 441: no stretch), "
        "500 end the block before the second gap (a stretch).", [gapped], rate, 16,
        dict(unspecified, levels={"stream": {"silent_stretches": 1, "silent_samples": 500, "longest_silent_stretch": 500, "silent_at_start": 0, "silent_at_end": 0, "zero_samples": 1100}}), block=1024, drop=(2, 5))


def decoded_flac(relative):
    """The samples of a committed FLAC fixture (path under tests/fixtures), one list a channel."""
    stream = m.Stream((ROOT / "tests" / "fixtures" / relative).read_bytes())
    channels = [[] for _ in range(stream.info["channels"])]
    for frame in stream.frames:
        if "channels" in frame:
            for c, samples in enumerate(frame["channels"]):
                channels[c].extend(samples)
    return channels


def spans_built(channels, rate, bits):
    """What the low bits unused per span of the channels are, worked out by the prototype of the design (lossywav_figures.py, a separate
    implementation from the analyzer's): the stream's Low Bits Unused and the span figures."""
    r = lf.figures_of(lf.pcm_of(channels, rate, bits))
    distribution = [r["distribution"].get(z, 0) for z in range(max(r["distribution"]) + 1)] if r["distribution"] else []
    return {"stream": {"low_bits_unused": r["lowBitsUnused"]}, "spans": {
        "spans": r["spans"], "silent_spans": r["silentSpans"], "thin_spans": r["thinSpans"], "short_spans": r["shortSpans"], "distribution": distribution,
        "spans_above_low_bits_unused": r["spansAboveLowBitsUnused"], "changes": r["changes"], "change_moments": r["changeMoments"], "grid": r["grid"] or 0,
        "moments_on_grid": r["momentsOnGrid"] or 0, "times": r["times"] or 0, "times_with_equal_counts": r["timesWithEqualCounts"] or 0}}


def add_lowbits():
    """The fixtures of the low bits unused per span (docs/design/lossywav-detection.md, "False positives"), built from files of the repository
    without running lossyWAV: the samples of its committed output (the noise-floor fixtures in tests/fixtures/flac) with the edits the design
    lists, and audio that was truncated or scaled by other means. The figures each is built to have (construction.levels) come from the
    prototype lossywav_figures.py, a separate implementation from the analyzer's, which MeasurementFixtureTests holds the analyzer to."""
    rate = 44100
    unspecified = {"cutoff_hz": None, "unspecified": True}
    lossy = decoded_flac("flac/external-lossyflac-floor-44k.flac")
    other = decoded_flac("flac/external-lossyflac-b512.flac")
    lossy16 = [c[:rate] for c in decoded_flac("flac/external-lossyflac-floor-44k-16bit.flac")]
    rng = Lcg(2024)

    def source(count):
        return [list(c) for c in zip(*ml.floor_signal(rate, 2, 24, count, -20, -100))]

    def tpdf(span):
        return int(rng.uniform() * span) - int(rng.uniform() * span)

    def build(name, description, channels, bits):
        add("lowbits-" + name, description, channels, rate, bits, dict(unspecified, levels=spans_built(channels, rate, bits)))

    build("lossywav-cut-100", "The output of lossyWAV (standard, a noise floor at -100 dBFS, 24 bits, the fixture external-lossyflac-floor-44k) without its first 100 samples: the block grid of 512 stays.",
          [c[100:] for c in lossy], 24)
    build("pad-16-in-24", "16-bit audio (the 16-bit noise-floor fixture, whose lossyWAV run removed no bits) shifted left by 8 in 24 bits: one count, no change.",
          [[v << 8 for v in c] for c in lossy16], 24)
    unprocessed = source(rate)
    build("truncated-14", "A noise-floor signal in 24 bits truncated to 14 bits: one count, no change.", [[(v >> 10) << 10 for v in c] for c in unprocessed], 24)
    dithered = [[((v + tpdf(1024) + 512) >> 10) << 10 for v in c] for c in unprocessed]
    build("truncated-14-dither", "The same signal with TPDF dither of one least significant bit of 14 bits before the truncation.", dithered, 24)
    half = rate // 2
    build("mixed-16-24", "The same signal in 24 bits: the first half truncated to 16 bits, the second half whole.",
          [[((v >> 8) << 8) if i < half else v for i, v in enumerate(c)] for c in unprocessed], 24)
    long = source(5 * rate)
    blocks = [list(c) for c in long]
    for start in range(0, 5 * rate, 4096):
        for c in range(2):
            peak = max(1, max(abs(v) for v in blocks[c][start:start + 4096]))
            k = max(6, min(12, peak.bit_length() - 11))
            for i in range(start, min(5 * rate, start + 4096)):
                blocks[c][i] = (blocks[c][i] >> k) << k
    build("other-4096", "A noise-floor signal of 5 s in 24 bits with a count of 6 to 12 low bits zeroed per block of 4,096 samples and channel, as another tool might: its grid is 4,096.", blocks, 24)
    alaw_file = (ROOT / "tests" / "fixtures" / "wav" / "external-alaw-mono-8000.wav").read_bytes()
    at = alaw_file.index(b"data")
    codes = alaw_file[at + 8:at + 8 + int.from_bytes(alaw_file[at + 4:at + 8], "little")]

    def expand(a):
        # G.711 A-law to 16-bit linear.
        a ^= 0x55
        t = (a & 0xF) << 4
        seg = (a & 0x70) >> 4
        t = t + 8 if seg == 0 else (t + 0x108) << (seg - 1) if seg > 1 else t + 0x108
        return t if a & 0x80 else -t

    add("lowbits-alaw-8000", "The A-law fixture wav/external-alaw-mono-8000.wav expanded to 16 bits: A-law's step grows with the level, so the count follows the level of each span (40 changes) and has no grid.",
        [[expand(c) for c in codes]], 8000, 16, dict(unspecified, levels=spans_built([[expand(c) for c in codes]], 8000, 16)))
    # The negative set of the behavior claim (design: False positives): the same audio repeated to one second, labeled 44.1 kHz and coded in frames of 512
    # samples with the wasted bits each subframe states, as lossyFLAC codes lossyWAV's output. The count follows A-law's level, not a block grid: the frames' counts
    # change at most 3 times, and the FLAC parser must not claim lossyWAV.
    tiled = [[expand(codes[i % len(codes)]) for i in range(rate)]]
    add("lowbits-alaw-b512-44100", "The A-law fixture expanded to 16 bits, repeated to one second, labeled 44.1 kHz and coded in frames of 512 samples with wasted bits: the counts follow the level, not a block grid, so the behavior claim must not name lossyWAV.",
        tiled, rate, 16, dict(unspecified, levels=spans_built(tiled, rate, 16)), block=512, wasted=True)
    # Frames of 64 samples put 20 or more changes on a grid of 64, so this file reaches the rule's test of the grid (the frames of 512 above have none).
    add("lowbits-alaw-b64-44100", "The same audio coded in frames of 64 samples with wasted bits: its changes lie on a grid of 64, not lossyWAV's 512, so the behavior claim must not name lossyWAV.",
        tiled, rate, 16, dict(unspecified, levels=spans_built(tiled, rate, 16)), block=64, wasted=True)

    # 16-bit audio in 24 bits (8 wasted bits everywhere) with passages of digital silence: libFLAC states 0 wasted bits for a silent subframe, so without the
    # rule that a silent unit has no count every passage reads as two changes of every channel on frame boundaries.
    own = Lcg(77)

    def noise(count, channels, passages, scale):
        quiet = [[0] * count for _ in range(channels)]
        for c in range(channels):
            for i in range(count):
                quiet[c][i] = (int(own.uniform() * scale) - int(own.uniform() * scale)) << 8
        for start, length in passages:
            for c in range(channels):
                quiet[c][start:start + length] = [0] * length
        return quiet

    stereo = noise(rate, 2, [(1000 + 3600 * k, 1000) for k in range(10)], 400)
    add("lowbits-silence-16-in-24", "16-bit noise in 24 bits (8 wasted bits) with ten passages of digital silence, coded in frames of 512 with wasted bits: a silent subframe states 0, and has no count in the rule.",
        stereo, rate, 24, dict(unspecified, levels=spans_built(stereo, rate, 24)), block=512, wasted=True)
    many = noise(12000, 8, [(2500, 1500), (7000, 1500)], 300)
    add("lowbits-silence-8ch-16-in-24", "The same in eight channels at 48 kHz with two passages: many channels change at few positions, which the gate of 20 counts as few.",
        many, 48000, 24, dict(unspecified, levels=spans_built(many, 48000, 24)), block=512, wasted=True)
    gain = 0.9440608762859234
    build("lossywav-gain", "The output of lossyWAV after a gain of -0.5 dB, rounded: the pattern is gone.", [[math.floor(v * gain + 0.5) for v in c] for c in lossy], 24)
    build("lossywav-dither", "The output of lossyWAV (the 24-bit noise-floor fixture) with TPDF dither of one least significant bit: the zeroed bits are gone.",
          [[v + tpdf(2) for v in c] for c in lossy], 24)
    build("lossywav16-dither", "16-bit audio with TPDF dither of one least significant bit (the lossyWAV run of the 16-bit noise-floor fixture removed no bit, so this is dither on 16-bit audio).",
          [[v + tpdf(2) for v in c] for c in lossy16], 16)
    join = 22016 + 100
    build("lossywav-joined", "Two outputs of lossyWAV joined with the second shifted by 100 samples against the grid of the first: two phases, so no grid, while the changes stay.",
          [a[:join] + b[22016:] for a, b in zip(lossy, other)], 24)

    def faded(channels, start, length):
        return [list(c) for c in zip(*lf.faded(list(map(list, zip(*channels))), start, length))]

    build("lossywav-fade-end", "The output of lossyWAV faded to digital silence over its last 0.2 s: the unfaded part keeps its grid.",
          faded(lossy, len(lossy[0]) - rate // 5, rate // 5), 24)
    part = [c[:rate // 2] for c in lossy]
    again = faded(part, rate // 4, rate // 4)
    build("lossywav-fade-silence", "The first half second of lossyWAV's output faded out over a quarter second, a quarter second of digital silence, and the same half second again.",
          [a + [0] * (rate // 4) + b for a, b in zip(again, part)], 24)


def tone(rate, seconds, dbfs, hertz=1000.0, phase_degrees=0.0, count=None):
    """A sine with the given peak level in dBFS: whole samples (the length is seconds * rate) and the phase in degrees."""
    length = count if count is not None else int(round(seconds * rate))
    amplitude = 10 ** (dbfs / 20)
    return [amplitude * math.sin(2 * math.pi * hertz * i / rate + math.radians(phase_degrees)) for i in range(length)]


def add_loudness():
    """The fixtures of the loudness and the true peak (docs/design/spectral-analysis.md, "Loudness and loudness range" and "True peak"). construction["loudness"]
    holds what each was built to read, in LUFS or LU, with the tolerance of the document it follows where there is one; the model's figures are checked
    against the analyzer as for every fixture."""
    unspecified = {"cutoff_hz": None, "unspecified": True}
    r48, r8 = 48000, 8000
    low = r8 / 64

    # EBU Tech 3341 case 1 has a stereo sine of 1 kHz at -23.0 dBFS in both channels; in one channel the same loudness is a sine at -20.0 dBFS, which keeps the file
    # half the size (the stereo signal is a test of the program, in LoudnessEbuTests). M, S and I read -23.0 LUFS (+-0.1) at 48 kHz.
    ebu = quantize(tone(r48, 3.05, -20.0), 16)
    add("loudness-sine-mono-48000", "Tech 3341 case 1 as one channel: a sine of 1 kHz at -20.0 dBFS peak at 48 kHz for 3.05 s, which reads the loudness of the stereo sine at -23.0 dBFS.", [ebu], r48, 16,
        dict(unspecified, loudness={"integrated": -23.0, "momentary": -23.0, "short_term": -23.0, "tolerance": 0.1, "source": "EBU Tech 3341 Table 1, case 1"}))

    # Tech 3342 case 1 in miniature: two tones 10 dB apart (125 Hz, a period of 64 samples, which the fixed predictors of the writer code in few bits).
    steps = quantize(tone(r8, 4.0, -20.0, low) + tone(r8, 4.0, -30.0, low), 16)
    add("loudness-steps-8000", "A mono sine of 125 Hz at 8 kHz: 4 s at -20 dBFS and then 4 s at -30 dBFS (Tech 3342 case 1 shortened): a loudness range of 10 LU.", [steps], r8, 16,
        dict(unspecified, loudness={"range": 10.0, "range_tolerance": 1.0, "source": "EBU Tech 3342 Table 1, case 1"}))

    # A loudness range over 30 s, so that the 40-value rule of the cross-check holds (271 short-term values): six tones of 5 s with levels 15 LU apart at the
    # extremes. The 95th percentile lies on the -20 dBFS plateaus (40 values, 15 %) and the 10th on the -35 dBFS ones (40 values, 15 %): 15 LU (+-1).
    staircase = [lvl for level in (-20.0, -35.0, -25.0, -35.0, -30.0, -20.0) for lvl in quantize(tone(r8, 5.0, level, low), 16)]
    add("loudness-range-steps-8000", "A mono sine of 125 Hz at 8 kHz for 30 s in six steps of 5 s at -20, -35, -25, -35, -30 and -20 dBFS: 271 short-term values, a loudness range of 15 LU.", [staircase], r8, 16,
        dict(unspecified, loudness={"range": 15.0, "range_tolerance": 1.0, "short_term_values_at_least": 40}))

    # Both gates in one range, over 45 s: 5 s each at -18, -50 (more than 20 LU under the mean of the rest: below the relative gate), -24 and -85 dBFS (below
    # the absolute gate), then 20 s at -30 and 5 s at -18. The low end of the range lies on the long -30 plateau and the high end on the -18 ones, whether the
    # short-term loudness is taken every 100 ms (the analyzer, FFmpeg) or once a second (libebur128), which a range across short steps is not.
    gated = [v for level, seconds in ((-18.0, 5.0), (-50.0, 5.0), (-24.0, 5.0), (-85.0, 5.0), (-30.0, 20.0), (-18.0, 5.0)) for v in quantize(tone(r8, seconds, level, low), 16)]
    add("loudness-range-gates-8000", "A mono sine of 125 Hz at 8 kHz for 45 s: 5 s each at -18, -50, -24 and -85 dBFS, 20 s at -30 and 5 s at -18 dBFS: the -50 dBFS tone is below the relative gate of the loudness range and the -85 dBFS one below the absolute gate.",
        [gated], r8, 16, dict(unspecified, loudness={"short_term_values_at_least": 40}))

    # The gates: a loud tone, digital silence (below the absolute gate) and a tone 38 dB lower (below the relative gate): only the loud tone counts.
    gates = quantize(tone(r8, 2.0, -12.0, low) + [0.0] * (2 * r8) + tone(r8, 2.0, -50.0, low), 16)
    add("loudness-gates-8000", "A mono sine of 125 Hz at 8 kHz: 2 s at -12 dBFS, 2 s of digital silence, 2 s at -50 dBFS: the silence is below the absolute gate and the quiet tone below the relative gate, so only the loud tone's blocks count.",
        [gates], r8, 16, dict(unspecified, loudness={"gated_out": True}))

    # Many blocks in the one 0.01 LU bin that holds the relative gate (BS.1770-5 equation 7 keeps or drops each block on its own; a histogram that takes the
    # bin whole is wrong by up to -10 log10(1 - p) LU, here by 2 LU). 24-bit, so that two tones 0.02 % apart in amplitude are still different codes: 2 s at
    # -6 dBFS, then 4 s each at amplitudes 580,220 x (1 + 1e-4) and x (1 - 1e-4) of 2^23 codes, 0.5 s of silence between. 580,220 was found by bisection on
    # the gate: the gate (10 LU below the mean of the 105 blocks above -70 LUFS) lies between the two quiet tones' blocks, 4258.389 and 4258.563 in
    # floor(1000 log10(z) + 6930.9) with the gate at 4258.468: one bin. 56 blocks pass (the loud tone's and the first quiet tone's): -15.1 LUFS; all 105
    # would read about -17.1 and the loud tone alone about -10.8 (0.2 LU lower than before the K-weighting at 8 kHz kept the 48 kHz passband gain, decision 13).
    def quiet(amplitude, seconds):
        return [round(amplitude * math.sin(2 * math.pi * low * i / r8)) for i in range(int(seconds * r8))]
    straddle = quantize(tone(r8, 2.0, -6.0, low), 24) + [0] * (r8 // 2) + quiet(580220 * (1 + 1e-4), 4.0) + [0] * (r8 // 2) + quiet(580220 * (1 - 1e-4), 4.0)
    add("loudness-gate-straddle-8000", "A mono sine of 125 Hz at 8 kHz, 24-bit: 2 s at -6 dBFS, then two quiet tones of 4 s whose blocks straddle the relative gate within one 0.01 LU step (amplitudes differing by 0.02 %): only the first quiet tone passes the gate, -15.1 LUFS.",
        [straddle], r8, 24, dict(unspecified, loudness={"straddle": True, "integrated": -15.1, "tolerance": 0.1, "source": "BS.1770-5 equation 7, each block on its own"}))

    # Back channels: 7.1 has a rear pair (weight 1.00) beside its side pair, 5.1 a surround pair (1.41); the same tone in the back pair reads 1.49 dB louder in 5.1.
    back = quantize(tone(r8, 0.8, -20.0, low), 16)
    silent = [0] * len(back)
    add("loudness-7-1-rear-pair-8000", "Eight channels (front left and right, center, LFE, back left and right, side left and right) at 8 kHz: a sine of 125 Hz at -20 dBFS in the back pair, silence elsewhere. The back pair is the rear pair of a 7.1 (weight 1.00).",
        [silent, silent, silent, silent, back, back, silent, silent], r8, 16, dict(unspecified, loudness={"weights": [100, 100, 100, 0, 100, 100, 141, 141]}))
    add("loudness-5-1-surround-pair-8000", "Six channels (front left and right, center, LFE, back left and right) at 8 kHz: the same sine in the back pair, which is the surround pair of a 5.1 (weight 1.41).",
        [silent, silent, silent, silent, back, back], r8, 16, dict(unspecified, loudness={"weights": [100, 100, 100, 0, 141, 141]}))
    add("loudness-5-1-lfe-only-8000", "Six channels at 8 kHz: a sine of 125 Hz at -20 dBFS in the LFE alone, which loudness leaves out: no block is above the absolute gate.",
        [silent, silent, silent, back, silent, silent], r8, 16, dict(unspecified, loudness={"weights": [100, 100, 100, 0, 141, 141], "below_gate": True}))

    # A gap: 3 s of the sine in blocks of 1,024 samples with four blocks removed from the middle: no 400 ms block spans the gap.
    gap = quantize(tone(r8, 3.0, -20.0, low), 16)
    add("loudness-gap-8000", "A mono sine of 125 Hz at 8 kHz for 3 s in blocks of 1,024 samples with four blocks removed from the middle: the gating blocks do not span the gap.", [gap], r8, 16,
        dict(unspecified, loudness={"gap": True}), block=1024, drop=(8, 9, 10, 11))

    # True peak: a sine at a quarter of the rate with its peaks between the samples (phase 45 degrees: the samples read 0.707 of the amplitude).
    quarter44 = quantize(tone(44100, 0.25, -0.9151, 11025.0, 45.0), 16)
    other44 = quantize(tone(44100, 0.25, -6.0206, 44100 / 6, 60.0), 16)
    add("truepeak-fs4-44100", "Two channels at 44.1 kHz: left a sine at a quarter of the rate, phase 45 degrees, peak -0.9151 dBFS (0.9 of full scale): its samples reach only -3.9 dBFS, its true peak about -0.9 dBTP; right a sine at a sixth of the rate at -6.02 dBFS, phase 60 degrees.",
        [quarter44, other44], 44100, 16, dict(unspecified, loudness={"true_peak_left": -0.9, "true_peak_tolerance": 0.4}))
    add("truepeak-fs4-96000", "Two channels at 96 kHz (oversampling by 2): the same sine at a quarter of the rate in the left, silence in the right.",
        [quantize(tone(96000, 0.15, -0.9151, 24000.0, 45.0), 16), [0] * int(96000 * 0.15)], 96000, 16, dict(unspecified, loudness={"true_peak_left": -0.9, "true_peak_tolerance": 0.4}))
    add("truepeak-fs4-192000", "One channel at 192 kHz (the true peak is the sample peak): a sine at a quarter of the rate, phase 45 degrees, peak 0.9 of full scale.",
        [quantize(tone(192000, 0.08, -0.9151, 48000.0, 45.0), 16)], 192000, 16, dict(unspecified, loudness={"true_peak_equals_sample_peak": True}))


# ---- The twins: the same integers in WAV, Wave64 and AIFF files ----

# The fixtures that also exist as WAV files, chosen to cover each width, the channel layout with an LFE, the rates below and above 44.1 kHz, the stretches of
# silence and the clipping runs; the gap fixtures cannot be (the positions of a WAV file are contiguous), and the 48 s file would take 4 MB.
WAV_TWINS = ["sine-bin-center", "sine-8-bits", "sine-24-bits", "sine-32-bits", "lines-16000-44100", "lines-16000-then-silence", "lines-3200-8000", "lines-8000-22050",
             "lines-20000-192000", "white-2000", "short-1000-samples", "surround-5-1-wideband-lfe", "levels-sine-full-scale",
             "levels-most-negative-8-bits", "levels-square-full-scale", "levels-dc-offset", "levels-clipping-runs", "levels-silence-positions", "levels-silence-stereo",
             "levels-low-bits-24-in-16", "levels-silent", "levels-full-scale-32-bits", "levels-clipping-16-in-24", "levels-clipping-bits-in-use-falls",
             "levels-clipping-20-in-24", "levels-silence-stretches"]

# The WAVE channel mask of a channel count that has a layout (KSAUDIO_SPEAKER_5POINT1): front left and right, center, LFE, back left and right.
MASKS = {6: 0x3F}


def interleave(channels, bits, big=False, unsigned=False):
    """The samples of the channels one sample frame after another, each of ceil(bits / 8) bytes."""
    width = (bits + 7) // 8
    out = bytearray()
    for frame in zip(*channels):
        for v in frame:
            if unsigned:
                v += 1 << (bits - 1)
            out += (v & ((1 << (8 * width)) - 1)).to_bytes(width, "big" if big else "little")
    return bytes(out)


def wav_fmt(channels, rate, bits, tag=1, mask=None):
    """A fmt chunk body: WAVEFORMATEX for one or two channels and 8, 16 bits; the extensible form where there is a mask or the width is not 8 or 16 bits."""
    if mask is None and tag == 1 and bits in (8, 16) and channels <= 2:
        return wav.fmt_body(tag, channels, rate, bits)
    return wav.extensible(channels, rate, bits, mask=mask if mask is not None else (3 if channels == 2 else 4 if channels == 1 else 0), coding=tag)


def wav_file(channels, rate, bits):
    body = interleave(channels, bits, unsigned=bits == 8)
    return wav.riff([wav.chunk("fmt ", wav_fmt(len(channels), rate, bits, mask=MASKS.get(len(channels)))), wav.chunk("data", body)])


def w64_chunk(guid, body):
    out = guid + struct.pack("<Q", 24 + len(body)) + body
    return out + b"\0" * (-len(out) % 8)


def w64_file(channels, rate, bits):
    fmt = w64_chunk(b"fmt " + wav.W64_TAIL, wav_fmt(len(channels), rate, bits, mask=MASKS.get(len(channels))))
    data = w64_chunk(b"data" + wav.W64_TAIL, interleave(channels, bits, unsigned=bits == 8))
    return wav.W64_RIFF + struct.pack("<Q", 40 + len(fmt) + len(data)) + wav.W64_WAVE + fmt + data


def aiff_file(channels, rate, bits):
    """AIFF, big-endian signed samples left-justified in their bytes."""
    comm = aiff.comm(len(channels), len(channels[0]), bits, rate)
    return aiff.form([aiff.chunk("COMM", comm), aiff.chunk("SSND", aiff.ssnd(interleave(channels, bits, big=True)))])


# The fixtures only WAV can hold, each built with the figures in construction: (name, description, bytes, construction).
def float_sine(count, amplitude=0.5):
    return [amplitude * math.sin(2 * math.pi * ((400 * i) % 4096) / 4096) for i in range(count)]


def float_wav(channels, rate, bits, mask=None):
    code = "f" if bits == 32 else "d"
    body = b"".join(struct.pack("<" + code, v) for frame in zip(*channels) for v in frame)
    return wav.riff([wav.chunk("fmt ", wav_fmt(len(channels), rate, bits, tag=3, mask=mask)), wav.chunk("data", body)])


def wav_only():
    rate = 44100
    items = []
    sine = float_sine(16384)
    items.append(("pcm-float32-sine", "A sine at the center of bin 400, amplitude 0.5, as 32-bit floats: the floats are taken as they are.", float_wav([sine], rate, 32),
                  {"samples": 16384, "float_values": True}))
    items.append(("pcm-float64-sine", "The same sine as 64-bit floats.", float_wav([sine], rate, 64), {"samples": 16384, "float_values": True}))
    odd = float_sine(8192)
    inf = float("inf")
    for index, value in ((10, float("nan")), (11, float("nan")), (100, inf), (101, -inf), (2000, float("nan"))):
        odd[index] = value
    odd[3000] = 1e30
    items.append(("pcm-float32-non-finite", "32-bit floats with three NaN, +infinity and -infinity, and one sample of 1e30: the non-finite ones are counted and measured as 0, the large one is clamped.",
                  float_wav([odd], rate, 32), {"samples": 8192, "non_finite": 5, "clamped": True}))
    huge = float_sine(8192)
    huge[50], huge[51], huge[52], huge[900] = 1e300, -1e300, 5e-324, 1e-310
    items.append(("pcm-float64-huge", "64-bit floats with samples of 1e300 and -1e300 (clamped), a subnormal 5e-324 and a very small 1e-310: no figure is NaN.",
                  float_wav([huge], rate, 64), {"samples": 8192, "non_finite": 0, "clamped": True}))
    # A relative gate above +30 LUFS, which the first version's histograms ended at: a sine of amplitude 251 (+48 dBFS, about +45 LUFS) for 2 s and one of amplitude 56
    # (35 dBFS) for 1.5 s, which is below the gate 10 LU under the mean; the integrated loudness reads the loud tone's.
    loud = [251.0 * math.sin(2 * math.pi * ((125 * i) % 8000) / 8000) for i in range(16000)] + [56.0 * math.sin(2 * math.pi * ((125 * i) % 8000) / 8000) for i in range(12000)]
    items.append(("pcm-float32-loudness-above-30", "A mono sine of 125 Hz at 8 kHz as 32-bit floats: 2 s at amplitude 251 (+48 dBFS) and 1.5 s at amplitude 56: the quiet tone is below the relative gate, which lies above +30 LUFS.",
                  float_wav([loud], 8000, 32), {"samples": 28000, "float_values": True, "loudness": {"integrated_above": 40}}))
    # Floats that hold 16-bit and 24-bit values clip at the extremes of that grid (docs/design/spectral-analysis.md, "Step 6").
    def grid_sine(count, steps, amplitude, period=441):
        return [math.floor(amplitude * steps * math.sin(2 * math.pi * (i % period) / period) + 0.5) / steps for i in range(count)]
    top16, top24 = 32767 / 32768, 8388607 / 8388608
    on16 = grid_sine(8192, 32768, 0.5)
    for start, length, value in ((100, 4, top16), (300, 3, -1.0), (500, 2, top16), (700, 3, 32766 / 32768)):
        on16[start:start + length] = [value] * length
    items.append(("pcm-float32-16-bit-grid", "A sine of amplitude 0.5 as 32-bit floats that are all whole multiples of 2^-15, with runs of 4 and 2 at 32767/32768 (the largest 16-bit value, so one run), 3 at -1.0 and 3 at 32766/32768 (not an extreme): "
                  "the extremes are those of the 16-bit grid, so 2 runs.", float_wav([on16], rate, 32), {"samples": 8192, "float_values": True, "levels": {"clipping_runs": 2, "clipped_samples": 7, "bits_in_use": 16}}))
    on24 = grid_sine(8192, 8388608, 0.25)
    for start, length, value in ((100, 5, top24), (300, 3, -1.0), (500, 4, top16), (700, 2, top24)):
        on24[start:start + length] = [value] * length
    items.append(("pcm-float32-24-bit-grid", "A sine of amplitude 0.25 as 32-bit floats that are all whole multiples of 2^-23 and not all of 2^-15, with a run of 5 and one of 2 at 8388607/8388608 (one run), 3 at -1.0 and 4 at 32767/32768 (a 16-bit value, not "
                  "an extreme of the 24-bit grid): the extremes are those of the 24-bit grid, so 2 runs.", float_wav([on24], rate, 32), {"samples": 8192, "float_values": True, "levels": {"clipping_runs": 2, "clipped_samples": 8, "bits_in_use": 24}}))
    # Channels: the first 32 are measured.
    many = [[((c * 997 + i * 31) % 2001) - 1000 for i in range(1024)] for c in range(33)]
    items.append(("pcm-channels-33", "33 channels of 1,024 samples without a channel mask: 32 are measured.", wav_file(many, rate, 16), {"channels": 33, "measured": 32}))
    header = wav.riff([wav.chunk("fmt ", wav.fmt_body(1, 65535, rate, 8)), wav.chunk("data", bytes((i * 7) % 256 for i in range(65535)))])
    items.append(("pcm-channels-65535", "A header that declares 65,535 channels of 8-bit samples and a data chunk of one sample frame: 32 are measured.", header, {"channels": 65535, "measured": 32}))
    return items


def main():
    OUT.mkdir(parents=True, exist_ok=True)
    build()
    only = sys.argv[1:]
    for name, (description, channels, rate, bits, construction, block, layout, options) in FIXTURES.items():
        if only and not any(o in name for o in only):
            continue
        data = flac_file(channels, rate, bits, block=block, numbers=options.get("numbers"), drop=options.get("drop", ()), wasted=options.get("wasted", False),
                         verbatim=options.get("verbatim", False))
        if "damage" in options:
            data = damage_frame(data, options["damage"])
        stem = OUT / f"synthetic-{name}"
        stem.with_suffix(".flac").write_bytes(data)
        text = mm.dumps(manifest(data, description, construction, layout))
        stem.with_suffix(".expected.json").write_text(text)
        print(name, len(data))
        if name in WAV_TWINS:
            stem.with_suffix(".wav").write_bytes(wav_file(channels, rate, bits))
        if name == "sine-bin-center":
            stem.with_suffix(".w64").write_bytes(w64_file(channels, rate, bits))
            stem.with_suffix(".aiff").write_bytes(aiff_file(channels, rate, bits))
        if name == "sine-24-bits":
            stem.with_suffix(".aiff").write_bytes(aiff_file(channels, rate, bits))
    for name, description, data, construction in wav_only():
        if only and not any(o in name for o in only):
            continue
        stem = OUT / f"synthetic-{name}"
        stem.with_suffix(".wav").write_bytes(data)
        stem.with_suffix(".expected.json").write_text(mm.dumps({"description": description, "length": len(data), "construction": construction}))
        print(name, len(data))


if __name__ == "__main__":
    main()
