"""The integer DTS core under the lossless extension in Python, written from docs/design/dts-xll-core.md and sharing no code with the analyzer's (it reads the generated tables out of the C# files): what the fixture
scripts form residuals against, and what measure_dts_core.py derives the measured taps with.

Its input is the description of a core frame that dts_coded.write_values serializes, not a bit stream: a dict with amode, lff, filts, hflag, rate (RATE), subs and vqsub (the
counts of subbands, per channel), joinx, optionally adj (per channel, ADJ index by ABITS 1 to 10) and subframes, each with ssc, lfe (decimated samples) and lfe_index, and
channels, each a dict of lists over the 32 subbands: abits, tmode, scale0, scale1 (indexes of the scale factor table of D.1.2), pmode, pvq, join (indexes 0 to 128), vq and
samples (the quantization indexes, 8 for each subsubframe). Output is a list of channels of 24-bit integers, the LFE channel last.

The constants are the generated integers of CoreTableData.cs and the vectors of VectorData.cs (data, not code); the cosines are computed here from math.cos.
"""

import json
import math
import pathlib
import re

DECODING = pathlib.Path(__file__).resolve().parents[2] / "src" / "Encspect.Formats.Dts" / "Decoding"
PARSER_TABLES = DECODING.parent / "SubframeTables.cs"

ADJUSTMENTS = [16, 18, 20, 23]
_LFE = json.loads(pathlib.Path(__file__).with_name("dts_core_tables.json").read_text(encoding="utf-8"))["lfe"]
LFE_STEP = _LFE["step"]
DOUBLING_NEAR, DOUBLING_FAR = _LFE["doubling"]

_TABLES = {}


def _arrays(path, element):
    text = path.read_text(encoding="utf-8")
    return {name: [int(v) for v in re.findall(r"-?\d+", body)] for name, body in re.findall(rf"(\w+) => new {element}\[\]\s*\{{(.*?)\}};", text, re.S)}


def tables():
    """CoreTableData's integer tables, the vectors of D.10 and the step sizes and scale factors of D.1 and D.2."""
    if not _TABLES:
        _TABLES.update(_arrays(DECODING / "Lossless" / "CoreTableData.cs", "int"))
        _TABLES.update(_arrays(PARSER_TABLES, "int"))
        _TABLES.update(_arrays(DECODING / "VectorData.cs", "short"))
        _TABLES.update(_arrays(DECODING / "VectorData.cs", "sbyte"))
    return _TABLES


def round_shift(x, n):
    return x if n == 0 else (x + (1 << (n - 1))) >> n


def clip24(x):
    return max(-(1 << 23), min((1 << 23) - 1, x))


def _factor(value):
    """A real value as (round(v * 2^p), p), p 23 for |v| up to 1, 22 up to 2 and so on."""
    p, limit = 23, 1
    while abs(value) > limit:
        limit, p = limit * 2, p - 1
    return math.floor(value * (1 << p) + 0.5), p


def _cosines(n, angle):
    return [[_factor(math.cos(angle(i, k)))[0] for i in range(n)] for k in range(n)]


def _merge_factors(n, gain):
    return [_factor(gain / math.cos((2 * j + 1) * math.pi / (4 * n))) for j in range(n)]


A8 = _cosines(8, lambda i, k: (2 * i + 1) * (2 * k + 1) * math.pi / 32)
B8 = _cosines(8, lambda i, k: i * (2 * k + 1) * math.pi / 16)
P4 = _cosines(4, lambda i, k: (2 * i + 1) * (2 * k + 1) * math.pi / 16)
Q4 = _cosines(4, lambda i, k: i * (2 * k + 1) * math.pi / 8)
F8 = _merge_factors(8, 0.5)
F16 = _merge_factors(16, 0.5)
F32_CORE = _merge_factors(32, 0.125)
F32_WIDE = _merge_factors(32, 0.5)
F64 = _merge_factors(64, 0.0625 * math.sqrt(2))


def _split(x):
    half = len(x) // 2
    return [clip24(x[2 * i] + x[2 * i + 1]) for i in range(half)], [clip24(x[2 * i] + (x[2 * i - 1] if i else 0)) for i in range(half)]


def _merge(a, b, factors, clips_sums=False):
    """y from two halves: the product with the factor is clipped, or where clips_sums is set the sum before it instead."""
    n = 2 * len(a)
    y = [0] * n
    for k in range(n // 2):
        for at, total in ((k, a[k] + b[k]), (n - 1 - k, b[k] - a[k])):
            value, shift = factors[at]
            y[at] = round_shift(clip24(total) * value, shift) if clips_sums else clip24(round_shift(total * value, shift))
    return y


def _mirror(p, q):
    n = 2 * len(p)
    y = [0] * n
    for k in range(n // 2):
        y[k] = clip24(p[k] + q[k])
        y[n - 1 - k] = clip24(p[k] - q[k])
    return y


def _direct(x, cosines):
    return [clip24(round_shift(sum(v * c for v, c in zip(x, row)), 23)) for row in cosines]


def _halved(x):
    a, b = _split(x)
    y = [0] * 8
    for k in range(4):
        p = sum(v * c for v, c in zip(a, P4[k]))
        q = sum(v * c for v, c in zip(b, Q4[k]))
        y[k] = round_shift(clip24(round_shift(p + q, 23)) * F8[k][0], F8[k][1])
        y[7 - k] = round_shift(clip24(round_shift(q - p, 23)) * F8[7 - k][0], F8[7 - k][1])
    return y


def _a16(x, leaf):
    a, b = _split(x)
    return _merge(leaf(a), _direct(b, B8), F16, leaf is _halved)


def _b16(x, leaf):
    return _mirror(_direct(x[0::2], B8), leaf(x[1::2]))


def transform(subbands, wide):
    """One slot of 32 subbands: (D, E), of 32 values or, for the 64-band path, of 64."""
    loud = sum(abs(v) for v in subbands) > 1 << 22
    x = [round_shift(v, 2) for v in subbands] if loud else list(subbands)
    direct = lambda v: _direct(v, A8)
    if wide:
        a, b = _split(x + [0] * 32)
        inner_a, inner_b = _split(a)
        first = _merge(_a16(inner_a, direct), _b16(inner_b, _halved), F32_WIDE)
        second = _mirror(_b16(b[0::2], _halved), _a16(b[1::2], _halved))
        t = _merge(first, second, F64)
    else:
        a, b = _split(x)
        t = _merge(_a16(a, direct), _b16(b, _halved), F32_CORE)
    if loud:
        t = [clip24(4 * v) for v in t]
    n = len(t)
    d, e = [0] * n, [0] * n
    for i in range(n // 2):
        d[i] = clip24(t[i] - t[n - 1 - i])
        d[n - 1 - i] = -d[i]
        e[i] = e[n - 1 - i] = -clip24(t[i] + t[n - 1 - i])
    return d, e


class Synthesis:
    """The filter bank of one channel over 16 slots of history."""

    def __init__(self, wide):
        self.wide = wide
        n = 64 if wide else 32
        self.history = [([0] * n, [0] * n) for _ in range(16)]
        # The odd taps' sum for the next slot, formed with this slot's filter (C.3.6 carries the second half of its sums to the next slot).
        self.carried = [0] * n

    def slot(self, subbands, filts):
        taps = tables()["Wide" if self.wide else "Perfect" if filts else "NonPerfect"]
        self.history = [transform(subbands, self.wide)] + self.history[:15]
        n = 64 if self.wide else 32
        shift = 20 if self.wide else 21
        out = []
        for i in range(n):
            even = sum(taps[r * n + i] * self.history[r][0][i] for r in range(0, 16, 2))
            out.append(clip24(round_shift(even, shift) + round_shift(self.carried[i], shift)))
        self.carried = [sum(taps[r * n + i] * self.history[r - 1][1][i] for r in range(1, 16, 2)) for i in range(n)]
        return out


def dequantize(index, step, scale, adjustment):
    p = step * clip24((scale * ADJUSTMENTS[adjustment]) >> 4)
    excess = max(0, p.bit_length() - 23)
    return clip24(round_shift(index * (p >> excess), max(0, 22 - excess)))


class Lfe:
    def __init__(self, doubled):
        self.doubled = doubled
        self.history = [0] * 8
        self.previous = 0

    def samples(self, values, index):
        """The decimated samples of a subframe to PCM (64 for each, 128 at twice the sampling frequency)."""
        t = tables()
        taps = t["Lfe"]
        scale = round_shift(t["ScaleFactor7"][index] * LFE_STEP, 23)
        out = []
        for value in values:
            self.history = [clip24((value * scale) >> 4)] + self.history[:7]
            for k in range(64):
                x = clip24(round_shift(sum(taps[64 * j + k] * self.history[j] for j in range(8)), 23))
                if self.doubled:
                    out.append(clip24(round_shift(DOUBLING_FAR * x + DOUBLING_NEAR * self.previous, 23)))
                    out.append(clip24(round_shift(DOUBLING_NEAR * x + DOUBLING_FAR * self.previous, 23)))
                    self.previous = x
                else:
                    out.append(x)
        return out


class Core:
    """The state of one stream."""

    def __init__(self, channels, has_lfe, doubled=False):
        self.channels, self.has_lfe, self.doubled = channels, has_lfe, doubled
        self.history = [[[0] * 4 for _ in range(32)] for _ in range(channels)]
        self.synthesis = [Synthesis(doubled) for _ in range(channels)]
        self.lfe = Lfe(doubled)

    def _subband(self, frame, channel, sf, n, steps):
        c = sf["channels"][channel]
        count = 8 * sf["ssc"]
        if n < frame["vqsub"][channel]:
            abits = c["abits"][n]
            if abits == 0:
                return [0] * count
            adj = frame.get("adj", {}).get((channel, abits), 0)
            transient = c["tmode"][n] or sf["ssc"]
            scales = [tables()["ScaleFactor7"][c["scale0"][n]], tables()["ScaleFactor7"][c["scale1"][n]]]
            return [dequantize(c["samples"][n][m], steps[abits], scales[0 if m // 8 < transient else 1], adj) for m in range(count)]
        if n < frame["subs"][channel]:
            vector = tables()["HighFrequency"][c["vq"][n] * 32:c["vq"][n] * 32 + 32]
            scale = tables()["ScaleFactor7"][c["scale0"][n]]
            return [clip24(round_shift(scale * vector[m], 4)) for m in range(count)]
        return [0] * count

    def _predict(self, vector, past, samples):
        coefficients = tables()["Adpcm"][4 * vector:4 * vector + 4]
        history = list(past)
        out = []
        for x in samples:
            prediction = clip24(round_shift(sum(c * h for c, h in zip(coefficients, history)), 13))
            out.append(clip24(x + prediction))
            history = [out[-1]] + history[:3]
        return out

    def _joint(self, frame, subband_samples):
        factors = tables()["JointFactor"]
        for channel in range(self.channels):
            source = frame["joinx"][channel] - 1
            if not 0 <= source < self.channels or source == channel:
                continue
            for s, sf in enumerate(frame["subframes"]):
                for n in range(frame["subs"][channel], frame["subs"][source]):
                    factor = factors[sf["channels"][channel]["join"][n]]
                    row = [clip24(round_shift(v * factor, 17)) for v in subband_samples[source][s][n]]
                    subband_samples[channel][s][n] = row
                    # The copied samples are the history a later frame predicts the subband from.
                    self.history[channel][n] = row[-1:-5:-1]

    def decode(self, frame):
        steps = tables()["StepSizeLossless" if frame["rate"] == 31 else "StepSizeLossy"]
        if not frame["hflag"]:
            self.history = [[[0] * 4 for _ in range(32)] for _ in range(self.channels)]
        samples = []
        for channel in range(self.channels):
            per_subframe = []
            for sf in frame["subframes"]:
                rows = []
                for n in range(32):
                    row = self._subband(frame, channel, sf, n, steps)
                    c = sf["channels"][channel]
                    if n < frame["subs"][channel] and c["pmode"][n]:
                        row = self._predict(c["pvq"][n], self.history[channel][n], row)
                    self.history[channel][n] = row[-1:-5:-1]
                    rows.append(row)
                per_subframe.append(rows)
            samples.append(per_subframe)
        self._joint(frame, samples)
        out = []
        for channel in range(self.channels):
            pcm = []
            for s, sf in enumerate(frame["subframes"]):
                for t in range(8 * sf["ssc"]):
                    slot = [samples[channel][s][n][t] for n in range(32)]
                    pcm += self.synthesis[channel].slot(slot, frame["filts"])
            out.append(pcm)
        if self.has_lfe:
            pcm = []
            for sf in frame["subframes"]:
                pcm += self.lfe.samples(sf["lfe"], sf["lfe_index"])
            out.append(pcm)
        return out


def check_values():
    """The check values of the design ("Check values"): {name: (first samples, SHA-256)}."""
    import hashlib
    import struct

    def digest(values):
        return hashlib.sha256(struct.pack(f"<{len(values)}i", *values)).hexdigest()

    def generator(r):
        s = 1
        while True:
            s = (s * 1103515245 + 12345) % (1 << 31)
            yield (s >> 8) % (2 * r + 1) - r

    out = {name: digest(tables()[name]) for name in ("Perfect", "NonPerfect", "Wide", "Lfe", "JointFactor")}
    for r in (60000, 480000):
        for name, filts, wide in (("32-1", 1, False), ("32-0", 0, False), ("64", 1, True)):
            values = generator(r)
            synthesis = Synthesis(wide)
            pcm = []
            for slot in range(64):
                pcm.append(synthesis.slot([next(values) for _ in range(32)], filts))
            flat = [v for row in pcm for v in row]
            out[f"{name}-{r}"] = (pcm[20][:4], digest(flat))
    values = generator(127)
    lfe = Lfe(False)
    decimated = [next(values) for _ in range(64)]
    index = tables()["ScaleFactor7"].index(2512)
    scale = round_shift(2512 * LFE_STEP, 23)
    flat = lfe.samples(decimated, index)
    out["lfe"] = ([clip24((v * scale) >> 4) for v in decimated[:4]], flat[640:644], digest(flat))
    return out
