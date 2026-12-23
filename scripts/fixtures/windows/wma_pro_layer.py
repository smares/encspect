#!/usr/bin/env python3
"""The upper band layer that low-bitrate WMA Professional files keep in the extended header (version 1 of its syntax), rebuilt
as an investigation tool (docs/design/wma-pro-decoding.md, "Round 7"). Not part of the analyzer. Needs numpy.

    python3 wma_pro_layer.py <file.wma> <Microsoft's samples, interleaved 32-bit floats>

It decodes the stereo file, adds the layer and prints the largest difference from Microsoft's samples, with and without the
layer. The samples are those `wma-decode-probe wma-pcm` writes on a Windows runner.

wma_pro_layer_tables.json holds what was measured from Microsoft's decoder and encoder as black boxes: the code of every first
level and of every level difference (as text of bits), and the noise table (1,023 values, RMS 1, to about 10^-6).
"""

import functools
import json
import math
import pathlib
import sys

import numpy as np

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
from wma_pro_stream import Params, ProFile, Reader, Unreadable, band_edges, frame_bits, read_frame  # noqa: E402

TABLES = json.loads((pathlib.Path(__file__).resolve().parent / "wma_pro_layer_tables.json").read_text())
FIRST = {code: int(level) for level, code in TABLES["first"].items()}
DIFFERENCE = {code: int(value) for value, code in TABLES["difference"].items()}
NOISE = np.array(TABLES["noise"])
LONGEST = 28
# a level l is a band's RMS of (l + 0.5) x 0.703125 dB, in the scale of the dequantized lines of 16-bit streams
LEVEL_STEP = 0.703125
QUIET = 1
NOISE_LINES = 769
WEIGHTS = [1, 1, 2, 2, 4, 4, 4, 4] + [8] * 8
COPY, NOISE_BAND, COPY_WITH_NOISE, QUIET_BAND = 0, 1, 2, 3


def level_rms(level):
    return 10 ** ((level + 0.5) * LEVEL_STEP / 20)


def rms(x):
    return math.sqrt(float(np.mean(x * x))) if len(x) else 0.0


def read_code(r, table):
    for n in range(2, LONGEST + 1):
        word = r.b[r.p:r.p + n]
        if len(word) == n and word in table:
            r.p += n
            return table[word]
    raise Unreadable("level code")


def layer_end(index, rate, frame, size):
    """The end of the layer in lines: 32 steps between 4 kHz and half the sampling rate, the middle of the step."""
    low = 8000 * frame / rate
    return int((low + (index + 0.5) * (frame - low) / 32) * size / frame + 1e-6)


def layer_edges(start, end, bands):
    """Band edges by the weights, the unit in 16 fractional bits rounded down."""
    weights = WEIGHTS[:bands]
    unit = ((end - start) << 16) // sum(weights)
    edges, at = [start], 0
    for w in weights:
        at += w
        edges.append(start + (at * unit >> 16))
    edges[-1] = end
    return edges


def vector_bits(starts):
    """starts: the number of places a copy of the band's width can start at below the layer."""
    return 0 if starts <= 1 else min(6, (starts - 1).bit_length())


def copy_start(vector, resolution, starts):
    if resolution == 0:
        window = starts
    elif resolution == 1:
        window = max(starts - (starts >> 1), min(starts, 64))
    else:
        window = min(starts, 128 if resolution == 2 else 256)
    return starts - window + (vector if window <= 64 else math.floor((vector + 0.5) * window / 64 + 0.5))


def layer_starts(s, channels):
    """Per channel the line after its last coded line; members of a transformed group share the largest."""
    ends = [0] * channels
    for ch, c in zip(s["channels"], s.get("coefficients") or []):
        if c:
            values = c["values"]
            ends[ch] = max((i + 1 for i, v in enumerate(values) if v), default=0)
    return [max(ends)] * channels if s["transform"] is not None and len(s["channels"]) > 1 else ends


def read_layer(text, state, starts, size, rate, frame):
    """The layer's bits of one subframe: per channel its bands. state is a dictionary that lives for one frame."""
    r = Reader(text)
    if not any(starts):
        return None
    if r.u(1):
        raise Unreadable("base plus layer")
    if not r.u(1):
        return None
    channels = [c for c, n in enumerate(starts) if n]
    if "end" not in state:
        state["end"] = r.u(5)
        if len(channels) > 1 and r.u(1):
            raise Unreadable("one vector for both channels")
        if r.u(2):
            raise Unreadable("band multipliers")
    if r.u(1):
        raise Unreadable("split subframe")
    flags = [(r.u(1), r.u(1), r.u(1)) for _ in channels]
    if any(f[1] for f in flags) and "noise" not in state:
        state["noise"] = (r.u(1), r.u(2))
    if r.u(4):
        raise Unreadable("vector range or prediction")
    for _ in channels:
        if not r.u(1):
            raise Unreadable("explicit start")
        if "overlay" not in state:
            state["overlay"] = r.u(1)
            if state["overlay"]:
                raise Unreadable("overlay")
    if r.u(2):
        raise Unreadable("uniform or arbitrary bands")
    count = r.u(4) + 1
    if len(channels) > 1 and not r.u(1):
        raise Unreadable("bands per channel")
    end = layer_end(state["end"], rate, frame, size)
    resolution, level, first, out = None, None, None, {}
    for c, (exponent, floor, sign) in zip(channels, flags):
        edges, bands = layer_edges(starts[c], end, count), []
        for b, (a, e) in enumerate(zip(edges, edges[1:])):
            if first is None:
                level = first = read_code(r, FIRST)
            else:
                level = (first if b == 0 else level) + 2 * read_code(r, DIFFERENCE) - 1
            level = max(level, -0.5)
            band = {"level": level, "from": a, "to": e, "kind": QUIET_BAND, "exponent": 1, "sign": 0}
            bands.append(band)
            if level < QUIET:
                continue
            band["kind"] = NOISE_BAND if r.u(1) else COPY_WITH_NOISE if floor and r.u(1) else COPY
            band["starts"] = starts[c] - (e - a) + 1
            if band["kind"] != NOISE_BAND and resolution is None:
                resolution = r.u(2)
            band["resolution"] = resolution
            if exponent and band["kind"] != COPY_WITH_NOISE:
                band["exponent"] = (2 if r.u(1) else 1) if r.u(1) else 0.5
            if sign:
                band["sign"] = r.u(1)
            band["vector"] = r.u(6 if band["kind"] == NOISE_BAND else vector_bits(band["starts"]))
            if band["kind"] != NOISE_BAND and 1 < band["starts"] <= 64 and band["vector"] >= band["starts"]:
                raise Unreadable("vector past the last place")
            if band["kind"] == COPY_WITH_NOISE:
                if state["noise"][0]:
                    raise Unreadable("random noise vector")
                band["noise_vector"] = r.u(6)
                band["noise_level"] = level + 2 * read_code(r, DIFFERENCE) - 1
        out[c] = bands
    if r.p != len(text):
        raise Unreadable(f"{len(text) - r.p} bits left")
    return out


def band_lines(band, lines, start, threshold):
    """One band's lines from the channel's coded lines (below start)."""
    width = band["to"] - band["from"]
    y = np.zeros(width)
    if width <= 0:
        return y
    n = min(width, NOISE_LINES)
    if band["kind"] in (NOISE_BAND, QUIET_BAND):
        at = 4 * band["vector"] + 2 if band["kind"] == NOISE_BAND else 0
        y[:n] = NOISE[at:at + n]
    else:
        n = width
        at = copy_start(band["vector"], band["resolution"], band["starts"]) if band["starts"] > 64 else band["vector"]
        source = lines[at:min(at + width, start)]
        y[:len(source)] = source
    y = np.sign(y) * np.abs(y) ** band["exponent"]
    target = level_rms(band["level"])
    if band["kind"] == COPY_WITH_NOISE:
        empty = y == 0 if threshold == 3 else np.abs(y) < np.abs(y).max() * 2.0 ** -(threshold + 1)
        share, noise_rms = float(empty.mean()), level_rms(band["noise_level"])
        noise = NOISE[4 * band["noise_vector"] + 2:][:width]
        noise = np.concatenate([noise, np.zeros(width - len(noise))])
        kept = ~empty
        out = np.zeros(width)
        if empty.any():
            out[empty] = noise[empty] * (noise_rms / rms(noise[empty]))
        if kept.any():
            gain = (target - share * noise_rms) / ((1 - share) * rms(y[kept]))
            out[kept] = y[kept] * (-gain if band["sign"] else gain)
        return out
    return y * ((-target if band["sign"] else target) / rms(y[:n])) if y.any() else y


# The coded part (docs/design/wma-pro-decoding.md): stereo files without the features wma_pro_stream.py refuses


def coded_lines(frames, par):
    last, out = [None] * par.channels, {}
    for k, frame in enumerate(frames):
        for j, s in enumerate(frame["subframes"]):
            size, edges = s["size"], band_edges(s["size"], par.rate)
            bands = len(edges) - 1
            lines = out[k, j] = np.zeros((par.channels, size))
            if not any(s["sent"]):
                continue
            c = np.zeros((par.channels, size))
            for ch, coded in zip(s["channels"], s["coefficients"]):
                if coded:
                    c[ch] = coded["values"]
            if len(s["channels"]) == 2 and s["transform"] is not None:
                for b in range(bands):
                    a, e = edges[b], edges[b + 1]
                    if s["transform"] == "all" or s["transform"][b]:
                        c[0, a:e], c[1, a:e] = c[0, a:e] - c[1, a:e], c[0, a:e] + c[1, a:e]
                    else:
                        c[:, a:e] *= 181 / 128
            for i, ch in enumerate(s["channels"]):
                sf = s["scale"][i]
                if sf and "values" in sf:
                    values, step = list(sf["values"]), sf["step"]
                else:
                    values, step = carry(last[ch], size, edges, par)
                    for b, d in sf["deltas"] if sf else ():
                        values[b] += d
                if sf:
                    last[ch] = (list(values), size, step)
                q = (90 * par.bits >> 4) + s["step"] + s.get("modifiers", [0] * par.channels)[i]
                for b in range(bands):
                    lines[ch, edges[b]:edges[b + 1]] = c[ch, edges[b]:edges[b + 1]] * 10 ** ((q - (max(values) - values[b]) * step) / 20)
    return out


def carry(kept, size, edges, par):
    values, old, step = kept
    if old == size:
        return list(values), step
    upper = [e * (par.f // old) for e in band_edges(old, par.rate)[1:]]
    middles = [((a + e - 1) * (par.f // size)) >> 1 for a, e in zip(edges, edges[1:])]
    return [values[next(v for v, u in enumerate(upper) if u >= m)] for m in middles], step


@functools.lru_cache(None)
def cosines(size):
    return np.cos(np.pi / size * (np.arange(2 * size)[None, :] + 0.5 + size / 2) * (np.arange(size)[:, None] + 0.5))


def window(before, size, after):
    a, b, w = min(before, size), min(size, after), np.ones(2 * size)
    d = (size - a) // 2
    w[:d] = 0
    w[d:d + a] = np.sin((np.arange(a) + 0.5) * np.pi / (2 * a))
    d = (size - b) // 2
    w[size + d:size + d + b] = np.sin((np.arange(b) + 0.5) * np.pi / (2 * b))[::-1]
    w[size + d + b:] = 0
    return w


def decode(path, with_layer=True):
    """The samples from the stream's first output position on, and the subframes whose layer was not read."""
    pro = ProFile(pathlib.Path(path).read_bytes())
    par = Params(pro)
    par.bits = int.from_bytes(extra_data(pro)[:2], "little")
    frames = [read_frame(t, par) for t in frame_bits(pro)]
    lines, unread = coded_lines(frames, par), []
    scale = 2.0 ** (par.bits - 16)
    for k, frame in enumerate(frames if with_layer else []):
        state = {}
        for j, s in enumerate(frame["subframes"]):
            if not s["ext"]:
                continue
            starts = layer_starts(s, par.channels)
            try:
                layer = read_layer(s["ext"], state, starts, s["size"], par.rate, par.f)
            except Unreadable as problem:
                unread.append((k, j, str(problem)))
                continue
            for c, bands in (layer or {}).items():
                source = lines[k, j][c] / scale
                for band in bands:
                    lines[k, j][c, band["from"]:band["to"]] = band_lines(band, source, starts[c], state.get("noise", (0, 3))[1]) * scale
    f = par.f
    out = np.zeros(((len(frames) + 2) * f, par.channels))
    for c in range(par.channels):
        tiles = [(k, j, k * f + s["at"], s["size"]) for k, frame in enumerate(frames) for j, s in enumerate(frame["subframes"]) if c in s["channels"]]
        for i, (k, j, at, size) in enumerate(tiles):
            before = tiles[i - 1][3] if i else f
            after = tiles[i + 1][3] if i + 1 < len(tiles) else f
            p = at + f // 2 - size // 2
            out[p:p + 2 * size, c] -= 2 / size * 2.0 ** -(par.bits - 1) * (lines[k, j][c] @ cosines(size)) * window(before, size, after)
    return out[f:], unread, par


def extra_data(pro):
    """The codec data of the WAVEFORMATEX, found by its format tag, channels and sampling rate."""
    head = (0x162).to_bytes(2, "little") + pro.channels.to_bytes(2, "little") + pro.rate.to_bytes(4, "little")
    at = pro.data.index(head)
    return pro.data[at + 18:at + 18 + int.from_bytes(pro.data[at + 16:at + 18], "little")]


def main():
    if len(sys.argv) != 3:
        print(__doc__)
        return 2
    theirs = np.frombuffer(pathlib.Path(sys.argv[2]).read_bytes(), "<f4").astype(float)
    if not len(theirs):
        print("no samples to compare with")
        return 1
    for with_layer in (True, False):
        ours, unread, par = decode(sys.argv[1], with_layer)
        pcm = theirs.reshape(-1, par.channels)
        # a stream without a start cut puts one more frame out
        best = min((float(np.abs(pcm[:len(ours) - d] - ours[d:d + len(pcm)][:len(pcm)]).max()), d) for d in (0, par.f) if d + len(pcm) <= len(ours))
        print("with the layer:" if with_layer else "without it:", f"largest difference {best[0]:.2e} over {len(pcm)} samples per channel,", f"{len(unread)} subframes not read", unread[:3])
    return 0


if __name__ == "__main__":
    sys.exit(main())
