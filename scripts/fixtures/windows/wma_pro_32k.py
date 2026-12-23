#!/usr/bin/env python3
"""The 32 kbit/s mode of WMA Professional (codec data word C6 20, 32 kHz, two channels) rebuilt as an investigation tool
(docs/design/wma-pro-decoding.md, "The 32 kbit/s mode"). Not part of the analyzer. Needs numpy.

    python3 wma_pro_32k.py <file.wma> <Microsoft's samples, interleaved 32-bit floats>

It decodes the coded channel, adds the coding-domain extension, the upper band of the reconstruction domain and the stereo
part, and prints the error against Microsoft's samples. All rules and tables were measured from Microsoft's encoder and
decoder as black boxes, with US 7,885,819 B2 as the outline; wma_pro_32k_tables.json holds the codes.
"""

import functools
import json
import math
import pathlib
import sys

import numpy as np

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
from wma_pro_layer import NOISE, coded_lines, extra_data, layer_edges, rms, window  # noqa: E402
from wma_pro_stream import Params, ProFile, Reader, Unreadable, frame_bits, read_frame  # noqa: E402

TABLES = json.loads((pathlib.Path(__file__).resolve().parent / "wma_pro_32k_tables.json").read_text())
INTRA, INTER, BETWEEN = ({code: tuple(map(int, key.split(","))) for key, code in TABLES[name].items()} for name in ("intra", "inter", "between"))
DIFFERENCE, NOISE_LEVEL = ({code: int(key) for key, code in TABLES[name].items()} for name in ("coding difference", "coding noise level"))
ESCAPE, REST = TABLES["intra escape"], TABLES["between rest"]
FRAME, TILE, UPPER_END, CODING_END = 2048, 256, 248, 1984
HEADER = "101000000001100001000101110111000000000000001110010001000000011000000101011"
STEREO_EDGES = [0, 1, 2, 3, 4, 6, 8, 10, 12, 16, 20, 24, 28, 32, 36, 44, 56, 72, 92, 140, 256]
PHASES = {"0": 0, "100": 1, "1011": 2, "1101": 3, "1111": 4, "1110": 5, "1100": 6, "1010": 7}
SECTIONS = ((0.7, 1, -1.2), (0.6, 2, -1.6), (0.5, 3, 1.2))
LARGEST_POWER = 25
LARGEST_LEVEL = 27
LOWEST_LEVEL = 2  # of the coding-domain extension, dB; up to it a band is noise from the table's start
LONGEST_RUN = 24  # of the third table; past a group's end it stands for the run alone
BEFORE, INTERPOLATED, OWN = "before", "interpolated", "own"


def code(r, table, name):
    for n in range(1, 25):
        value = table.get(r.b[r.p:r.p + n])
        if value is not None:
            r.p += n
            return value
    raise Unreadable(f"{name} code {r.b[r.p:r.p + 20]}")


def kind(r):
    """0, 10 or 11 as 0, 1 or 2"""
    return 1 + r.u(1) if r.u(1) else 0


def read_header(r):
    """A superframe's header: constant bits and the line at which the upper band starts."""
    if r.text(75) != HEADER:
        raise Unreadable("superframe header")
    start = 96
    if r.u(1):
        start, more = 112, 3
        while more == 3:
            more = r.u(2)
            start += 16 * more
    if r.u(1):
        step = r.u(2)
        start += 4 * step + 4 if step < 3 else 2 + 4 * r.u(2)
    if r.text(8) != "10100000":
        raise Unreadable("superframe header")
    return start


# stereo part

def level_step(r):
    if not r.u(1):
        return 0
    m = 1
    while m < 8 and not r.u(1):
        m += 1
    if m == 8:
        while m < 13 and r.u(1):
            m += 1
        if m == 13:
            m += r.u(6)
    return m if r.u(1) else -m


LEVEL_FROM_6 = {"1": 6, "00": 7, "011": 9, "0100": 8, "01010": 10, "010110": 11, "010111": 12}


def level_alone(r):
    if r.u(1):
        return 0
    m = 1
    while m < 6 and r.u(1):
        m += 1
    if m == 6:
        m = code(r, LEVEL_FROM_6, "stereo level")
        if m == 12:
            m += r.u(5)
    return m if r.u(1) else -m


def correlation_step(r, at):
    largest, m = max(at, 10 - at), 0
    while m < largest and r.u(1):
        m += 1
    if m == 0:
        return 0
    if m > at:
        return m
    if m > 10 - at:
        return -m
    return -m if r.u(1) else m


def read_stereo(r, tiles, last):
    """The frame's sets of parameters: each the position it holds at (in tiles of the frame) and, per band, level, correlation
    index and phase."""
    if not r.u(1):
        return None
    anchors = []
    for i in range(tiles):
        if r.u(1):
            at = i if r.u(1) else i + 0.5
            last = read_parameters(r, last)
            anchors.append((at, last))
    if not anchors:
        raise Unreadable("no stereo parameters")
    return anchors


def read_parameters(r, last):
    levels, correlations, phases = [], [], []
    level_type, correlation_type, phase_type = kind(r), r.u(1), kind(r)
    if last is None and (level_type == 0 or correlation_type == 0 or phase_type == 0):
        raise Unreadable("stereo parameters predicted from a frame that is not there")
    for b in range(len(STEREO_EDGES) - 1):
        if level_type == 2:
            levels.append(level_alone(r))
        else:
            levels.append(level_step(r) + (last[0][b] if level_type == 0 else levels[-1] if b else 0))
        at = (correlations[-1] if b else 0) if correlation_type else last[1][b]
        correlations.append(at + correlation_step(r, at))
        if correlations[-1] == 10:
            phases.append(0)
        else:
            phases.append((code(r, PHASES, "phase") + (last[2][b] if phase_type == 0 else phases[-1] if phase_type == 1 and b else 0)) % 8)
    return levels, correlations, phases


# coding-domain extension

def coding_bands(v):
    """number of bands with a level, and the first of them for each band with a vector, for the 5-bit value v"""
    count, pairs = (v // 2 + 4, 2 * (1 - v % 2)) if v < 8 else ((v - 8) // 3 + 8, 2 - (v - 8) % 3)
    # 0: a vector per level; 1: one per two levels in the upper half; 2: one per two levels, the first alone where the number is odd
    joined = [0, (count // 2 + 1) // 2, count // 2][pairs]
    return count, list(range(count - 2 * joined)) + list(range(count - 2 * joined, count, 2))


def read_coding(r, start, size, first):
    """The bands above the coded lines of one subframe; first: whether it is the frame's first with this part."""
    if first and r.u(1):
        raise Unreadable("coding-domain parameter update")
    floor, exponent, sign = r.u(1), r.u(1), r.u(1)
    count, firsts = coding_bands(r.u(5))
    if not r.u(1):
        raise Unreadable("coding-domain first level")
    levels = [r.u(7)]
    while len(levels) < count:
        levels.append(levels[-1] + code(r, DIFFERENCE, "level difference"))
    edges, bands = layer_edges(start, CODING_END * size // FRAME, count), []
    for i, n in zip(firsts, firsts[1:] + [count]):
        band = {"level": levels[i], "levels": list(zip(edges[i:n], edges[i + 1:n + 1], levels[i:n])), "from": edges[i], "to": edges[n],
                "noise": 1, "mixed": 0, "exponent": 1, "sign": 0, "first": 0}
        bands.append(band)
        if levels[len(bands) - 1] <= LOWEST_LEVEL:  # the level of this number, also where bands are joined; nothing follows
            continue
        band["noise"] = r.u(1)
        del band["first"]
        if floor and not band["noise"]:
            band["mixed"] = r.u(1)
        if exponent and not band["mixed"]:
            band["exponent"] = (0.5, 1, 2)[kind(r)]
        if sign:
            band["sign"] = r.u(1)
        band["vector"] = r.u(vector_bits(band["noise"], start - edges[n] + edges[i] + 1))
        if band["mixed"]:
            band["noise vector"] = r.u(6)
            band["noise level"] = levels[i] + code(r, NOISE_LEVEL, "noise level")
    return bands


def vector_bits(noise, starts):
    """starts: the number of lines a copy can start from"""
    return 6 if noise else min(6, max(0, starts - 1).bit_length())


def copy_from(vector, starts):
    return vector if starts <= 64 else math.floor((vector + 0.5) * starts / 64 + 0.5)


def noise_lines(first, count):
    lines = NOISE[first:first + count]
    return np.concatenate([lines, np.zeros(count - len(lines))])


def shaped(x, band):
    """the lines with the band's exponent and sign, and the level of each of its bands with a level"""
    x = np.sign(x) * np.abs(x) ** band["exponent"] * (-1 if band["sign"] else 1)
    for a, e, level in band.get("levels", [(band["from"], band["to"], band["level"])]):
        part = slice(a - band["from"], e - band["from"])
        if rms(x[part]):
            x[part] *= 10 ** (level / 20) / rms(x[part])
    return x


def fill(lines, band, source, start, passed=0):
    a, e = band["from"], band["to"]
    width = e - a
    if band["noise"]:
        lines[a:e] = shaped(noise_lines(band["first"] if "first" in band else 4 * band["vector"] + 2 + passed, width), band)
        return
    p = max(0, band.get("copy", copy_from(band["vector"], start - width + 1)))
    x = np.concatenate([source[:start], np.zeros(width + 64)])[p:p + width]
    if not band["mixed"]:
        lines[a:e] = shaped(x, band)
        return
    # open: the noise of the second band where two are joined; the encoder does not join bands
    level = 10 ** (band["level"] / 20)
    noise, empty = noise_lines(4 * band["noise vector"] + 2, width), x == 0
    noise_level, share = 10 ** (band["noise level"] / 20), empty.mean()
    y = np.where(empty, noise * noise_level / max(math.sqrt(np.mean(noise[empty] ** 2)), 1e-30), 0) if share else noise * 0
    if share < 1:
        kept = (level - share * noise_level) / (1 - share)
        y += x * (kept / math.sqrt(np.mean(x[~empty] ** 2))) * (-1 if band["sign"] else 1)
    lines[a:e] = y


# upper band in the reconstruction domain

def first_level(r):
    level = r.u(5)
    return level + r.u(3) if level == 31 else level


def upper_code(r, group):
    """(run, value) of one code; None, None: all that is left of the group"""
    if group == OWN and r.b.startswith(ESCAPE, r.p):
        r.p += len(ESCAPE)
        run, more = 0, 15
        while more == 15:
            more = r.u(4)
            run += more
        value = r.u(3)
        if value == 7:
            value += r.u(3)
            if value == 14:
                value += r.u(3)
        value = value + 1 if value else 0
        return run + sum(1 for _, v in INTRA.values() if v == value), value
    if group == INTERPOLATED and r.b.startswith(REST, r.p):
        r.p += len(REST)
        return None, None
    return code(r, {OWN: INTRA, BEFORE: INTER, INTERPOLATED: BETWEEN}[group], "upper band level")


def tile_levels(kinds, firsts, values, places):
    """The levels in steps of 3 dB; a difference is from the band's last level that is not interpolated, and the line between
    two levels runs over the places of the tiles in the frame's region, those the part does not cover included."""
    levels = np.zeros((len(kinds), 6))
    for b in range(6):
        point = 0
        for t, k in enumerate(kinds):
            if k == INTERPOLATED and values[t, b] is None:
                continue
            if k == OWN:
                level = levels[t, b - 1] + values[t, b] if b else firsts[t]
            else:
                level = levels[point, b] + values[t, b]
            levels[point:t + 1, b] = np.interp(places[point:t + 1], (places[point], places[t]), (levels[point, b], level)) if t else level
            point = t
        levels[point:, b] = levels[point, b]
    return levels


def upper_tiles(r, coded):
    if not r.u(1):
        return [i for i, c in enumerate(coded) if not c]
    tiles = list(range(len(coded)))
    if not r.u(1):
        return tiles
    if r.u(1):
        return [i for i in tiles if r.u(1)]
    ends, at = r.u(1), r.u(3) + 1
    return tiles[:at] if ends else tiles[at:]


def upper_vector(r, starts):
    band = {"noise": r.u(1), "mixed": 0, "exponent": 1}
    if not band["noise"]:
        band["exponent"] = (0.5, 1, 2)[kind(r)]
    band["sign"] = r.u(1)
    band["vector"] = r.u(vector_bits(band["noise"], starts))
    return band


def upper_starts(start, size):
    """For each band of a tile the number of lines a copy can start from."""
    start = start * size // TILE
    return start + 1 - np.diff(layer_edges(start, UPPER_END * size // TILE, 6))


def read_upper(r, coded, sizes, state):
    """The levels of the upper band's six bands (dB) and the bands' vectors by the first tile they hold for, for the tiles
    covered. coded: per tile of the region whether the coding-domain extension covers it; sizes: of these tiles."""
    out = {"tiles": upper_tiles(r, coded)}
    if not out["tiles"]:
        raise Unreadable("no tile for the upper band")
    if r.u(1):
        raise Unreadable("upper band parameter update")
    if r.u(1):
        step = 2 << r.u(2)
        state["start"] += -step if r.u(1) else step
    out["start"] = state["start"]
    if not r.u(1):
        raise Unreadable("upper band first level")
    kinds, firsts = [OWN], [first_level(r)]
    for _ in out["tiles"][1:]:
        kinds.append((BEFORE, OWN, INTERPOLATED)[kind(r)])
        firsts.append(first_level(r) if kinds[-1] == OWN else 0)
    values, signs, unsent = {}, "", False
    for group in (OWN, BEFORE, INTERPOLATED):
        cells = [(t, b) for t, k in enumerate(kinds) if k == group for b in range(1 if group == OWN else 0, 6)]
        while cells:
            run, value = upper_code(r, group)
            run = len(cells) - 1 if run is None else run
            values.update((cell, None if group == INTERPOLATED else 1) for cell in cells[:run])
            if run < len(cells):
                values[cells[run]] = value
            else:
                # what passes the group's end goes on in the list of all signs
                past = run - len(cells)
                if group == INTERPOLATED and run == LONGEST_RUN:
                    signs += "0" * past
                elif group == INTERPOLATED:
                    signs += f"{value:0{past + 1}b}"[-past - 1:]
                    unsent = value == 0
                else:
                    signs += "1" * past + str(value & 1)
            cells = cells[run + 1:]
    signed = [cell for cell, value in values.items() if value]
    signs += r.text(max(0, len(signed) - len(signs) - unsent))
    for cell, sign in zip(signed, signs):
        if sign == "1":
            values[cell] = -values[cell]
    levels = tile_levels(kinds, firsts, values, out["tiles"])
    out["levels"], out["bands"] = 3 * levels, {}
    at = 0
    while at < len(out["tiles"]):
        count = len(out["tiles"]) - at
        if r.u(1):
            count, more = 1, 7
            while more == 7:
                more = r.u(3)
                count += more
        out["bands"][at] = [upper_vector(r, int(n)) for n in upper_starts(out["start"], sizes[out["tiles"][0]])]
        at += count
    return out


# one stream

def recon_tiles(k, frame):
    """first sample and size of the tiles of the reconstruction domain in one frame, and the subframe of each"""
    out = []
    for j, s in enumerate(frame["subframes"]):
        n = max(1, s["size"] // TILE)
        out += [(k * FRAME + s["at"] + i * s["size"] // n, s["size"] // n, j) for i in range(n)]
    return out


def upper_owner(at, size):
    """The frame whose parameters for the upper band a tile uses: the first after which the tile's input is complete."""
    return -(-(at + size + size // 2 - FRAME // 2) // FRAME)


def read_extension(frames, par):
    """What the extended headers hold: per frame a dictionary, with "problem" where a header was not read."""
    out, last, started, state = [], None, False, {}
    waiting = []
    for k, frame in enumerate(frames):
        got = {"coding": {}}
        tiles = recon_tiles(k, frame)
        out.append(got)
        for j, s in enumerate(frame["subframes"]):
            if not s["ext"]:
                continue
            r = Reader(s["ext"])
            try:
                if j == 0 and r.u(1):
                    r.p = 0
                    state["start"] = read_header(r)
                    started = True
                if not started or r.p == len(r.b):
                    continue
                final = j == len(frame["subframes"]) - 1
                if final:
                    got["stereo"] = read_stereo(r, len(tiles), last)
                    last = got["stereo"][-1][1] if got["stereo"] else last
                if not final or any(s["sent"]) and r.u(1):
                    coded = s["coefficients"][0]["values"] if s.get("coefficients") and s["coefficients"][0] else {}
                    start = 1 + max((i for i, v in (coded.items() if isinstance(coded, dict) else enumerate(coded)) if v), default=-1)
                    got["coding"][j] = start, read_coding(r, start, s["size"], not got["coding"])
                if final and "1" in r.b[r.p:]:
                    region = waiting + [(j in got["coding"], size) for at, size, j in tiles if upper_owner(at, size) == k]
                    got["upper"] = read_upper(r, *zip(*region), state)
                if "1" in r.b[r.p:]:
                    raise Unreadable(f"{len(r.b) - r.p} bits left")
            except (Unreadable, IndexError, ValueError) as problem:
                got["problem"] = f"subframe {j}: {problem}"
                if "stereo" not in got:
                    last = None
        waiting = [(j in got["coding"], size) for at, size, j in tiles if upper_owner(at, size) > k]
    return out


@functools.lru_cache(None)
def transforms(before, size, after):
    """windowed cosine and sine transforms of a tile, one row per line"""
    n, k = np.arange(2 * size), np.arange(size)[:, None]
    c, s = (f(np.pi / size * (n + 0.5 + size / 2) * (k + 0.5)) for f in (np.cos, np.sin))
    w = window(before, size, after)
    return c * w, s * w


def places(tiles):
    """per tile: its first sample (one frame of silence put in front) and its two transforms"""
    for i, (at, size) in enumerate(tiles):
        before = tiles[i - 1][1] if i else size
        after = tiles[i + 1][1] if i + 1 < len(tiles) else size
        yield at + FRAME // 2 - size // 2, *transforms(before, size, after)


def analyze(x, tiles, imaginary=False):
    pad = np.concatenate([x, np.zeros(2 * FRAME)])
    return [-32768 * ((c @ pad[p:p + c.shape[1]]) + (1j * (s @ pad[p:p + c.shape[1]]) if imaginary else 0)) for p, c, s in places(tiles)]


def synthesize(lines, tiles, length):
    out = np.zeros(length + 2 * FRAME)
    for x, (p, c, s) in zip(lines, places(tiles)):
        y = (x.real @ c + x.imag @ s) / 2 if np.iscomplexobj(x) else x @ c
        out[p:p + c.shape[1]] -= y / 32768 * 2 / len(x)
    return out[:length]


def stereo_bands(size):
    """first and end line of the stereo bands in a tile, with their numbers; 128 lines have no bands 0 and 2"""
    edges = [e * size // TILE for e in STEREO_EDGES]
    return [(b, a, e) for b, (a, e) in enumerate(zip(edges, edges[1:])) if e > a]


def second_signal(lines):
    """the all-pass cascade of every band over all tiles, on 256 lines, scaled down where it is stronger than the band"""
    grid = np.zeros((len(lines), TILE), complex)
    for row, x in zip(grid, lines):
        if len(x) == TILE:
            row[:] = x
        else:
            row[::2] = np.sqrt(2) * x
            row[1::2] = (x + np.append(x[1:], x[-1])) / np.sqrt(2)
    for a, e in zip(STEREO_EDGES, STEREO_EDGES[1:]):
        y = np.zeros((len(grid), e - a), complex)
        y[1:] = grid[:-1, a:e]
        for g, n, slope in SECTIONS[:1 if a >= 140 else 2 if a >= 72 else 3]:
            w = np.exp(1j * np.pi * (1 + slope * ((a + e) // 2) / TILE))
            z = g * y
            z[n:] -= w * y[:-n]
            for t in range(n, len(z)):
                z[t] += g * w * z[t - n]
            y = z
        grid[:, a:e] = y
    out = []
    for row, x in zip(grid, lines):
        y = row.copy() if len(x) == TILE else np.sqrt(2) * (row[::2] + row[1::2])
        for _, a, e in stereo_bands(len(x)):
            y[a:e] *= min(1, np.sqrt((np.abs(x[a:e]) ** 2).sum() / max((np.abs(y[a:e]) ** 2).sum(), 1e-30)))
        out.append(y)
    return out


def stereo_track(extension, tiles, owners):
    """amplitude ratio left to right, correlation and phase (45 degrees) of every tile and band:
    on straight lines between the parameters of a run of frames that all have some, and left = right in a frame without;
    and whether the tile's frame has parameters, since the second signal's filter stands still where it has none"""
    level, correlation, phase = np.ones((len(tiles), 20)), np.ones((len(tiles), 20)), np.zeros((len(tiles), 20))
    runs, before, used = [], None, np.zeros(len(tiles), bool)
    for k, got in enumerate(extension):
        own = [i for i, o in enumerate(owners) if o == k]
        if not got.get("stereo"):
            before = None
            continue
        if before is None:
            before = [own[0], own[-1] + 1, []]
            runs.append(before)
        before[1] = own[-1] + 1
        for at, parameters in got["stereo"]:
            steps, index, turns = map(np.array, parameters)
            before[2].append((own[0] + at, 10 ** (np.clip(steps, -LARGEST_LEVEL, LARGEST_LEVEL) / 10), 1 - index / 10, np.where(turns > 4, turns - 8, turns).astype(float)))
    for first, end, points in runs:
        used[first:end] = True
        points = [(-1e9, *points[0][1:])] + points + [(1e9, *points[-1][1:])]
        n = 0
        for i in range(first, end):
            while points[n + 1][0] <= i + 0.5:
                n += 1
            a, b = points[n], points[n + 1]
            f = (i + 0.5 - a[0]) / (b[0] - a[0])
            turn = b[3] - a[3]
            turn = np.where(turn > 4, turn - 8, np.where(turn < -4, turn + 8, turn))
            level[i], correlation[i], phase[i] = a[1] + f * (b[1] - a[1]), a[2] + f * (b[2] - a[2]), a[3] + f * turn
    return level, correlation, phase, used


def stereo(mid, track):
    """both channels' complex lines"""
    level, c, phase, used = track
    l, angle = level, -np.pi / 4 * phase
    sine, cosine = np.sin(angle), np.cos(angle)
    sine[np.abs(sine) < 1e-9] = 0
    along = l + c * cosine
    along[np.abs(along) < 1e-9] = 0
    power = np.minimum(4 * l * l / np.maximum(l * l + 1 + 2 * l * c * cosine, 1e-9), LARGEST_POWER * l)
    scale = np.sqrt(power / (l * l + 2 * l * c + 1))
    left = np.exp(1j * np.arctan2(c * sine, along))
    second = np.sqrt(np.maximum(0, 1 - c * c))

    def per_line(values, i):
        return np.concatenate([np.full(e - a, values[i, b]) for b, a, e in stereo_bands(len(mid[i]))])

    out = []
    for share, turn, sign in ((l + c, left, 1), (1 / l + c, left * np.exp(-1j * angle), -1)):
        direct = [x * per_line(scale * share * turn, i) for i, x in enumerate(mid)]
        filtered = iter(second_signal([x for x, on in zip(direct, used) if on]))
        out.append([x + per_line(sign * second / share, i) * next(filtered) if on else x for i, (x, on) in enumerate(zip(direct, used))])
    return out


def decode(path, parts=("coding", "upper", "stereo")):
    """The two channels from the stream's first output position on, the tiles and what the extended headers hold."""
    pro = ProFile(pathlib.Path(path).read_bytes())
    par = Params(pro)
    par.bits = int.from_bytes(extra_data(pro)[:2], "little")
    frames = [read_frame(t, par) for t in frame_bits(pro)]
    extension = read_extension(frames, par)
    coded = coded_lines(frames, par)
    base, lines = [], []
    for k, frame in enumerate(frames):
        for j, s in enumerate(frame["subframes"]):
            x = coded[k, j][0].copy()
            if "coding" in parts and j in extension[k]["coding"]:
                start, bands = extension[k]["coding"][j]
                source = x.copy()
                for band in bands:
                    fill(x, band, source, start)
            base.append((k * FRAME + s["at"], s["size"]))
            lines.append(x)
    length = (len(frames) + 2) * FRAME
    x = synthesize(lines, base, length)
    x[len(frames) * FRAME:] = 0  # the half of the last tile that no frame follows is not used
    tiles, owners = [], []
    for k, frame in enumerate(frames):
        own = [(at, size) for at, size, _ in recon_tiles(k, frame)]
        tiles += own
        owners += [k] * len(own)
    if "upper" in parts:
        real = analyze(x, tiles)
        for k, got in enumerate(extension):
            if "upper" in got:
                add_upper(real, got["upper"], [i for i, tile in enumerate(tiles) if upper_owner(*tile) == k], tiles)
        x = synthesize(real, tiles, length)
        x[len(frames) * FRAME:] = 0
    if "stereo" in parts:
        sides = stereo(analyze(x, tiles, True), stereo_track(extension, tiles, owners))
        out = np.stack([synthesize(side, tiles, length) for side in sides], 1)
    else:
        out = np.stack([x, x], 1)
    return out[FRAME:], extension, tiles


def add_upper(real, upper, region, tiles):
    first = tiles[region[upper["tiles"][0]]][1]
    for n, t in enumerate(upper["tiles"]):
        if n in upper["bands"]:
            bands, passed = upper["bands"][n], np.zeros(6, int)  # lines of noise each band has used in the tiles before
        i = region[t]
        size = tiles[i][1]
        start = upper["start"] * size // TILE
        edges, source = layer_edges(start, UPPER_END * size // TILE, 6), real[i].copy()
        starts = upper_starts(upper["start"], first)
        for b, band in enumerate(bands):
            position = copy_from(band["vector"], starts[b]) * size // first
            fill(real[i], {**band, "level": upper["levels"][n][b], "from": edges[b], "to": edges[b + 1], "copy": position}, source, start, passed[b])
        passed += np.diff(edges)
        real[i][edges[-1]:] = 0


def main():
    y, extension, tiles = decode(sys.argv[1])
    x = np.frombuffer(pathlib.Path(sys.argv[2]).read_bytes(), "<f4").reshape(-1, 2).astype(float)
    n = min(len(x), len(y))
    error, signal = np.sum((x[:n] - y[:n]) ** 2), np.sum(x[:n] ** 2)
    blocks = n // FRAME
    e, s = (((v[:blocks * FRAME]) ** 2).reshape(blocks, -1).sum(1) for v in (x[:n] - y[:n], x[:n]))
    ratio = 10 * np.log10(np.maximum(e, 1e-20) / np.maximum(s, 1e-20))
    problems = [(k, got["problem"]) for k, got in enumerate(extension) if "problem" in got]
    print(f"frames {len(extension)}, not read {len(problems)}, error {10 * math.log10(max(error, 1e-20) / signal):.1f} dB, median frame {np.median(ratio[s > 1e-6]):.1f} dB")
    for k, problem in problems[:8]:
        print("  frame", k, problem)


if __name__ == "__main__":
    main()
