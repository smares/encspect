#!/usr/bin/env python3
"""A writer of MP3 Surround elements from values, and the crafted fixtures of tests/fixtures/mpeg-audio/mp3-surround built with it, each a stream of silent Layer III
frames without a bit reservoir whose ancillary data hold one element. The syntax is that of docs/formats/mpeg-audio.md; the prefix codes are read from the analyzer's
SurroundTables.cs, the only copy of them.

    python3 scripts/fixtures/surround_elements.py

The expected.json of each fixture states the decision of every frame and the values written, which Mp3SurroundElementTests compares with what the analyzer reads.
"""

import json
import math
import pathlib
import random
import re

import plusv_blocks

ROOT = pathlib.Path(__file__).resolve().parents[2]
TABLES = ROOT / "src" / "Encspect.Formats.MpegAudio" / "Surround" / "SurroundTables.cs"
OUT = ROOT / "tests" / "fixtures" / "mpeg-audio" / "mp3-surround"
BANDS = [20, 20, 1, 20, 20]
GROUPS = {3: 5, 5: 3, 7: 1, 8: 1, 9: 5, 11: 2, 13: 4, 15: 1, 17: 5}


def books(name):
    """The books of one array: a list of 16, each a list of (code, length, pair or None for the escape), in the order D, over frequency or over time, k."""
    text = TABLES.read_text(encoding="utf-8")
    body = text[text.index(name + " =") :]
    body = body[: body.index("    ];")]
    found = []
    for block in re.findall(r"\n        \[\n(.*?)\n        \],", body, re.S):
        book = []
        for word in re.findall(r"0x([0-9A-F]{8})", block):
            packed = int(word, 16)
            pair = None if packed >> 30 & 1 else (packed >> 20 & 31, packed >> 25 & 31)
            book.append((packed & 0xFFFF, packed >> 16 & 15, pair))
        found.append(book)
    assert len(found) == 16
    return found


LEVEL_BOOKS = books("LevelBooks")
COHERENCE_BOOKS = books("CoherenceBooks")


def crc12(data):
    crc = 0xFFF
    for byte in data:
        for bit in range(7, -1, -1):
            top = crc & 0x800
            crc = (crc << 1) & 0xFFF
            if bool(top) != bool(byte >> bit & 1):
                crc ^= 0x80F
    return crc


class Bits:
    def __init__(self):
        self.bits = []

    def put(self, value, count):
        assert 0 <= value < 1 << count or count == 0, (value, count)
        self.bits += [value >> (count - 1 - i) & 1 for i in range(count)]

    def extend(self, other):
        self.bits += other.bits

    def __len__(self):
        return len(self.bits)

    def bytes(self):
        padded = self.bits + [0] * (-len(self.bits) % 8)
        return bytes(int("".join(map(str, padded[i : i + 8])), 2) for i in range(0, len(padded), 8))


def element(payload):
    """The element around the payload's bytes."""
    length = len(payload) + 4
    assert length <= 255, length
    crc = crc12(payload)
    return bytes([0xCF, 0x30 | length >> 4, (length & 15) << 4 | crc >> 8, crc & 255]) + payload


def grouped(out, levels, values):
    size = GROUPS[levels]
    for at in range(0, len(values), size):
        group = values[at : at + size]
        number = 0
        for value in group:
            number = number * levels + value
        out.put(number, (levels ** len(group) - 1).bit_length())


def pair_of(code_pair, largest, negate, swap):
    """The two differences a code stands for with the given sign and swap bits, and the bits that are written for them."""
    h, l = code_pair
    x, y = h + l, h - l
    if x > largest:
        x, y = 2 * largest + 1 - x, -y
    extra = []
    if x + y != 0:
        extra.append(int(negate))
        if negate:
            x, y = -x, -y
    if x != y:
        extra.append(int(swap))
        if swap:
            x, y = y, x
    return (x, y), extra


def orientations(book, largest):
    """Every (code, length, sign and swap bits) of a book, by the differences it gives."""
    found = {}
    for code, length, pair in book:
        if pair is None:
            continue
        for negate in (False, True):
            for swap in (False, True):
                values, extra = pair_of(pair, largest, negate, swap)
                found.setdefault(values, (code, length, extra))
    return found


def differences(out, books_, step, count, d, time, over_time_pairs, k, used=None):
    """One parameter's differences: d[0] and d[1] the differences of the two sets."""
    if count % 2:
        over_time_pairs = True
    else:
        out.put(int(over_time_pairs), 1)
    out.put(k, 2)
    largest = 2 * k + step

    def write(is_time, pair_book, pairs):
        index = ((2 if is_time else 0) + (1 if pair_book else 0)) * 4 + k
        book = books_[index]
        found = orientations(book, largest)
        # The time-pair books for the largest value 8 hold the escape under both one-bit codes; an encoder writes the 1.
        escape = next(((code, length) for code, length, pair in reversed(book) if pair is None), None)
        escaped = []
        for x, y in pairs:
            assert abs(x) <= largest and abs(y) <= largest, (x, y, largest)
            if (x, y) in found:
                code, length, extra = found[(x, y)]
                out.put(code, length)
                for bit in extra:
                    out.put(bit, 1)
            else:
                code, length = escape
                out.put(code, length)
                escaped += [x + largest, y + largest]
            if used is not None:
                used.add((books_ is COHERENCE_BOOKS, index, code, length))
        grouped(out, 2 * largest + 1, escaped)

    if over_time_pairs:
        write(time[0] or time[1], True, list(zip(d[0], d[1])))
    else:
        for s in (0, 1):
            write(time[s], False, [(d[s][b], d[s][b + 1]) for b in range(0, count, 2)])


class Plan:
    """How one parameter is coded: plain numbers, or differences with their two time flags, the pairing and k (None for the smallest that fits)."""

    def __init__(self, plain=False, time=(False, False), over_time_pairs=False, k=None):
        self.plain, self.time, self.over_time_pairs, self.k = plain, time, over_time_pairs, k


def coarse_of(q):
    """The coarse value and refinement bit of a level index."""
    if q % 2 == 0:
        return q // 2, 0
    return ((q - 1) // 2, 1) if q < 8 else ((q + 1) // 2, 1)


class State:
    """What differences over time refer to: the coarse levels and coherence of the last set written."""

    def __init__(self):
        self.levels = [[4] * n for n in BANDS]
        self.coherence = [7] * 20


def parameter_differences(out, books_, step, count, sets, start, previous, plan, backward, used):
    d = [[0] * count, [0] * count]
    time = list(plan.time)
    if backward:
        v = start
        for b in range(count):
            d[1][b], v = sets[1][b] - v, sets[1][b]
        v = start
        for b in range(count):
            d[0][b] = sets[1][b] - sets[0][b] if time[0] else sets[0][b] - v
            v = sets[0][b]
    else:
        v = start
        for b in range(count):
            d[0][b] = sets[0][b] - (previous[b] if time[0] else v)
            v = sets[0][b]
        v = start
        for b in range(count):
            d[1][b] = sets[1][b] - (sets[0][b] if time[1] else v)
            v = sets[1][b]
    k = plan.k
    if k is None:
        largest = max(abs(x) for x in d[0] + d[1])
        k = next(k for k in range(4) if 2 * k + step >= largest)
    differences(out, books_, step, count, d, time, plan.over_time_pairs, k, used)


def block(state, q, active=(63, 63), independent=True, backward=False, plans=None, used=None, refine=None):
    """The parameter block of the level indices q[set][parameter][band], 0 to 16."""
    plans = plans or [Plan() for _ in range(5)]
    out = Bits()
    for mask in active:
        out.put(mask, 6)
    out.put(int(independent), 1)
    plain = [p.plain for p in plans]
    out.put(int("".join(str(int(x)) for x in plain), 2), 5)
    if not all(plain):
        out.put(int(backward), 1)
    coarse = [[[coarse_of(x)[0] for x in q[s][p]] for p in range(5)] for s in range(2)]
    for p, plan in enumerate(plans):
        sets = [coarse[0][p], coarse[1][p]]
        if plan.plain:
            grouped(out, 9, [x for pair in zip(sets[0], sets[1]) for x in pair])
            continue
        first, second = plan.time
        if backward or not independent:
            out.put(int(first), 1)
        else:
            assert not first
        if not backward:
            out.put(int(second), 1)
        else:
            assert not second
        parameter_differences(out, LEVEL_BOOKS, 2, BANDS[p], sets, 4, state.levels[p], plan, backward, used)
    for p in range(5):
        state.levels[p] = coarse[1][p]
    for s in range(2):
        count = sum(1 for p in range(5) for x in coarse[s][p] if x != 4)
        if count == 0:
            continue
        flag = any(coarse_of(x)[1] for p in range(5) for x in q[s][p])
        if refine is not None:
            flag = refine[s]
        out.put(int(flag), 1)
        if flag:
            for p in range(5):
                for x, v in zip(q[s][p], coarse[s][p]):
                    if v != 4:
                        out.put(coarse_of(x)[1], 1)
    return out


def coherence(state, values, independent=True, pcm=False, backward=False, plan=None, used=None):
    """The coherence block of values[set][band], 0 to 7."""
    plan = plan or Plan()
    out = Bits()
    out.put(int(independent), 1)
    out.put(int(pcm), 1)
    if pcm:
        grouped(out, 8, [x for pair in zip(values[0], values[1]) for x in pair])
    else:
        out.put(int(backward), 1)
        first, second = plan.time
        if backward or not independent:
            out.put(int(first), 1)
        if not backward:
            out.put(int(second), 1)
        parameter_differences(out, COHERENCE_BOOKS, 1, 20, values, 7, state.coherence, plan, backward, used)
    state.coherence = list(values[1])
    return out


def configuration(short=True, version=1, supported=True, gain=None, layers=((1, None), (3, None)), repeated=False):
    """layers: (type, size field width or None), the first of type 1."""
    out = Bits()
    out.put(int(repeated), 1)
    if repeated:
        return out
    out.put(int(short), 1)
    if not short:
        out.put(version, 3)
        out.put(int(supported), 1)
    if (version not in (1, 2)) or not supported:
        return out
    if version == 2:
        out.put(int(gain is not None), 1)
        if gain is not None:
            out.put(gain, 7)
    out.put(int(len(layers) > 1), 1)
    if len(layers) > 1:
        out.put(len(layers) - 2, 3)
    for at, (kind, width) in enumerate(layers[1:], 1):
        out.put(kind, 6)
        if at < len(layers) - 1:
            out.put(int(width is not None), 1)
            if width is not None:
                out.put(width - 1, 4)
    return out


def payload(config, layers, filling=0):
    """config, then the data of each layer as (Bits, size field width or None), then the filling bits."""
    out = Bits()
    out.extend(config)
    for data, width in layers:
        if width is not None:
            out.put(len(data), width)
        out.extend(data)
    pad = -len(out) % 8
    out.put(filling & ((1 << pad) - 1), pad)
    return out.bytes()


def levels_text(q):
    return [[", ".join(str((x - 8) * 3) for x in q[s][p]) + " dB" for p in range(5)] for s in range(2)]


def coherence_text(values):
    return [", ".join(f"{round(x * 100 / 7) / 100:.2f}" for x in values[s]) for s in range(2)]


def random_levels(rng):
    return [[[rng.choice((0, 2, 4, 6, 8, 10, 12, 14, 16, 8, 8, 7, 9)) for _ in range(BANDS[p])] for p in range(5)] for _ in range(2)]


def random_coherence(rng):
    return [[rng.randrange(8) for _ in range(20)] for _ in range(2)]


def random_plan(rng, backward, independent, p):
    if rng.random() < 0.1:
        return Plan(plain=True)
    first = rng.random() < 0.5 if (backward or not independent) else False
    second = rng.random() < 0.5 if not backward else False
    return Plan(time=(first, second), over_time_pairs=rng.random() < 0.5, k=None)


def walk(rng, books_, step, count, k, start, previous, high, time, over_time_pairs, backward, used):
    """Level or coherence values of both sets whose differences draw on codes of the books not used yet."""
    largest = 2 * k + step
    flag = books_ is COHERENCE_BOOKS

    def choose(is_time, pair_book, fits):
        index = ((2 if is_time else 0) + (1 if pair_book else 0)) * 4 + k
        book = books_[index]
        fresh = [c for c in book if (flag, index, c[0], c[1]) not in used]
        for code, length, pair in (rng.sample(fresh, len(fresh)) + rng.sample(book, len(book))):
            if pair is None:
                candidates = [(rng.randrange(-largest, largest + 1), rng.randrange(-largest, largest + 1)) for _ in range(30)]
                found = orientations(book, largest)
                candidates = [c for c in candidates if c not in found]
            else:
                candidates = [pair_of(pair, largest, n, s)[0] for n in (False, True) for s in (False, True)]
            for d in rng.sample(candidates, len(candidates)):
                got = fits(d)
                if got is not None:
                    return got
        return None

    def within(*values):
        return all(0 <= v <= high for v in values)

    sets = [[None] * count, [None] * count]
    if count % 2:
        over_time_pairs = True
    order = (1, 0) if backward else (0, 1)
    if over_time_pairs:
        is_time = time[0] or time[1]
        for b in range(count):
            def fits(d, b=b):
                if backward:
                    one = (start if b == 0 else sets[1][b - 1]) + d[1]
                    zero = one - d[0] if time[0] else (start if b == 0 else sets[0][b - 1]) + d[0]
                else:
                    zero = (previous[b] if time[0] else (start if b == 0 else sets[0][b - 1])) + d[0]
                    one = (zero if time[1] else (start if b == 0 else sets[1][b - 1])) + d[1]
                return (zero, one) if within(zero, one) else None

            sets[0][b], sets[1][b] = choose(is_time, True, fits)
    else:
        for s in order:
            for b in range(0, count, 2):
                def fits(d, b=b, s=s):
                    out = []
                    for i in (0, 1):
                        at = b + i
                        before = start if at == 0 else (sets[s][at - 1] if i == 0 else out[0])
                        if time[s]:
                            if backward:
                                value = sets[1][at] - d[i]
                            else:
                                value = (previous[at] if s == 0 else sets[0][at]) + d[i]
                        else:
                            value = before + d[i]
                        out.append(value)
                    return tuple(out) if within(*out) else None

                sets[s][b], sets[s][b + 1] = choose(time[s], False, fits)
    return sets


def every_code_stream(rng):
    """Elements until every code of all 32 books was written."""
    used = set()
    total = sum(sum(c[2] is not None for c in b) + any(c[2] is None for c in b) for b in LEVEL_BOOKS + COHERENCE_BOOKS)
    state = State()
    frames = []
    config = configuration()
    while len(used) < total:
        assert len(frames) < 1500, total - len(used)
        before, drawn = (state.levels[:], state.coherence), set(used)
        backward = rng.random() < 0.4
        independent = backward or rng.random() < 0.6
        plans, coarse = [], [[None] * 5, [None] * 5]
        for p in range(5):
            first = rng.random() < 0.6 if (backward or not independent) else False
            second = rng.random() < 0.5 if not backward else False
            plan = Plan(time=(first, second), over_time_pairs=rng.random() < 0.5 or p == 2, k=rng.randrange(4))
            sets = walk(rng, LEVEL_BOOKS, 2, BANDS[p], plan.k, 4, state.levels[p], 8, plan.time, plan.over_time_pairs, backward, used)
            plans.append(plan)
            coarse[0][p], coarse[1][p] = sets
        q = [[[2 * v for v in coarse[s][p]] for p in range(5)] for s in range(2)]
        coherent_backward = rng.random() < 0.4
        first = rng.random() < 0.5
        coherent_independent = coherent_backward or not first
        second = rng.random() < 0.5 if not coherent_backward else False
        plan = Plan(time=(first, second), over_time_pairs=rng.random() < 0.5, k=rng.randrange(4))
        values = walk(rng, COHERENCE_BOOKS, 1, 20, plan.k, 7, state.coherence, 7, plan.time, plan.over_time_pairs, coherent_backward, used)
        active = (rng.randrange(64), rng.randrange(64))
        parameters = block(state, q, active, independent, backward, plans, used)
        coherent = coherence(state, values, coherent_independent, False, coherent_backward, plan, used)
        data = payload(config, [(parameters, None), (coherent, None)])
        if len(data) + 4 > 255:
            state.levels, state.coherence, used = before[0], before[1], drawn
            continue
        frames.append((element(data), "Decoded", levels_text(q), coherence_text(values)))
    return frames


CHANNELS = ["Front Left", "Front Right", "Front Center", "LFE", "Back Left", "Back Right"]


def active_text(mask):
    return ", ".join(name for i, name in enumerate(CHANNELS) if mask >> (5 - i) & 1) or "none"


def gain_text(version=1, code=None):
    g = 13 if code is None else code
    gain = 0.63 if version != 2 or g == 8 else 2 ** ((g - 12 if g <= 92 else 2 * g - 104) / 6)
    return f"{20 * math.log10(gain):.2f} dB"


def plain_frame(state, rng, config=None, filling=0, decision="Decoded", independent=True, plans=None, values=None, q=None, layers=None, kind="Decoded", active=(63, 63), stated=None):
    q = q or random_levels(rng)
    values = values or random_coherence(rng)
    parameters = block(state, q, active, independent=independent, plans=plans or [Plan(plain=True) for _ in range(5)])
    coherent = coherence(state, values, pcm=True)
    data = payload(config or configuration(), layers(parameters, coherent) if layers else [(parameters, None), (coherent, None)], filling)
    refinement = [any(coarse_of(x)[1] for p in range(5) for x in q[s][p]) for s in range(2)]
    entry = {"active": [active_text(a) for a in active], "refinement": refinement, **(stated or {})}
    return (element(data), decision, levels_text(q), coherence_text(values), entry)


def coherence_over_time(state, rng):
    """An independent element whose coherence differs over time from an element whose coherence the reader does not have."""
    q = random_levels(rng)
    parameters = block(state, q, plans=[Plan(plain=True) for _ in range(5)])
    values = [[7] * 20, [7] * 20]
    coherent = coherence(state, values, independent=False, plan=Plan(time=(True, False)))
    data = payload(configuration(), [(parameters, None), (coherent, None)])
    return (element(data), "Decoded", levels_text(q), ["unknown", "unknown"])


def configurations(rng):
    state = State()
    # A repeated configuration before any has come, then channels that are silent and sets without a refinement bit.
    frames = [(element(payload(configuration(repeated=True), [])), "NoConfiguration", None, None)]
    steady = [[[8] * n for n in BANDS] for _ in range(2)]
    frames.append(plain_frame(state, rng, q=steady, active=(0b101010, 0), stated={"gain": gain_text()}))
    for _ in range(8):
        frames.append(plain_frame(state, rng))
    # Version 2 with its default gain and with gain codes, a repeated configuration.
    for gain in (None, 0, 8, 12, 92, 93, 127):
        frames.append(plain_frame(state, rng, configuration(short=False, version=2, gain=gain), stated={"gain": gain_text(2, gain)}))
        frames.append(plain_frame(state, rng, configuration(repeated=True)))
    # Layers with sizes, a converter flag, unknown types and a second parameter block, skipped.
    flag = Bits()
    flag.put(0x80, 8)
    unknown = Bits()
    unknown.put(0b1011, 4)
    sized = configuration(layers=((1, None), (2, 4), (17, 5), (1, 8), (3, None)))
    frames.append(plain_frame(state, rng, sized, layers=lambda p, c: [(p, None), (flag, 4), (unknown, 5), (unknown, 8), (c, None)], stated={"converterFlag": True}))
    frames.append(plain_frame(state, rng, configuration(layers=((1, None), (2, None), (3, None))), layers=lambda p, c: [(p, None), (flag, None), (c, None)]))
    # A second parameter block without a size ends the element, as does an unknown type: the coherence behind it is not read.
    for kind in (1, 40):
        last = configuration(layers=((1, None), (kind, None), (3, None)))
        element_, decision, levels, _, _ = plain_frame(state, rng, last, layers=lambda p, c: [(p, None), (unknown, None)])
        frames.append((element_, decision, levels, None))
    # A coherence layer without a size ends the element where layers follow it: they are not read.
    open_coherence = configuration(layers=((1, None), (3, None), (2, 4)))
    frames.append(plain_frame(state, rng, open_coherence, layers=lambda p, c: [(p, None), (c, None), (flag, 4)]))
    # A change from version 1 to 2 and back restarts; refused configurations switch off until an accepted one.
    frames.append(plain_frame(state, rng, configuration(short=False, version=2)))
    frames.append(plain_frame(state, rng))
    for config in (configuration(short=False, version=3), configuration(short=False, supported=False)):
        frames.append((element(payload(config, [])), "Unsupported", None, None))
        frames.append((element(payload(configuration(repeated=True), [])), "Unsupported", None, None))
        frames.append(plain_frame(state, rng))
    return frames


def errors(rng):
    state = State()
    frames = [plain_frame(state, rng) for _ in range(8)]
    # A level outside its 17 steps: a coarse value of 9, which differences over frequency can reach, is index 18.
    q = [[[18] * n for n in BANDS] for _ in range(2)]
    parameters = block(state, q)
    frames.append((element(payload(configuration(), [(parameters, None), (coherence(state, random_coherence(rng), pcm=True), None)])), "DataInvalid", None, None))
    # The coherence behind that block was not read, so differences over time to it give nothing to show.
    frames.append(coherence_over_time(state, rng))
    # Filling bits that are not 0.
    two = configuration(layers=((1, None),))
    while True:
        parameters = block(State(), random_levels(rng), plans=[Plan(plain=True) for _ in range(5)])
        if (len(two) + len(parameters)) % 8:
            break
    frames.append((element(payload(two, [(parameters, None)], filling=0xFF)), "DataInvalid", None, None))
    # Data that end in the configuration, in the parameter block and in the coherence block; the last changes nothing in the levels.
    state = State()
    frames.append((element(payload(configuration(), [])[:1]), "DataInvalid", None, None))
    frames.append(plain_frame(state, rng))
    q = random_levels(rng)
    whole = payload(configuration(), [(block(state, q, plans=[Plan(plain=True) for _ in range(5)]), None)])
    frames.append((element(whole[:20]), "DataInvalid", None, None))
    frames.append(plain_frame(state, rng))
    q = random_levels(rng)
    parameters = block(state, q, plans=[Plan(plain=True) for _ in range(5)])
    values = random_coherence(rng)
    whole = payload(configuration(), [(parameters, None), (coherence(state, values, pcm=True), None)])
    frames.append((element(whole[:-6]), "Decoded", levels_text(q), None))
    # A coherence value above 7 comes only of differences: all 7 from the start, then one step up.
    state = State()
    q = random_levels(rng)
    parameters = block(state, q, plans=[Plan(plain=True) for _ in range(5)])
    values = [[7] * 19 + [8], [7] * 20]
    bad = coherence(state, values, plan=Plan(k=0))
    frames.append((element(payload(configuration(), [(parameters, None), (bad, None)])), "Decoded", levels_text(q), None))
    frames.append(plain_frame(state, rng))
    # A group number above its group's range counts modulo it: 16 bits that are 1 stand for 65535, five values of 9 levels hold the number modulo 9 to the fifth.
    state = State()
    q = random_levels(rng)
    (q[0][0][0], q[1][0][0], q[0][0][1], q[1][0][1], q[0][0][2]) = (0, 16, 16, 0, 12)
    parameters = block(state, q, plans=[Plan(plain=True) for _ in range(5)])
    start = 12 + 1 + 5
    assert int("".join(map(str, parameters.bits[start : start + 16])), 2) == 65535 % 9**5
    parameters.bits[start : start + 16] = [1] * 16
    values = random_coherence(rng)
    data = payload(configuration(), [(parameters, None), (coherence(state, values, pcm=True), None)])
    frames.append((element(data), "Decoded", levels_text(q), coherence_text(values)))
    return frames


def structure(rng):
    state = State()
    time = [Plan(time=(True, False)) for _ in range(5)]
    steady = [[[8] * n for n in BANDS] for _ in range(2)]
    frames = [(b"", "NoElement", None, None)]
    # The first element refers to the one before it, which is missing, so it waits; an independent element ends the waiting.
    frames.append(plain_frame(state, rng, q=steady, independent=False, plans=time, decision="Waits"))
    frames.append(plain_frame(state, rng, q=steady))
    frames += [plain_frame(state, rng) for _ in range(8)]
    frames.append(plain_frame(state, rng, independent=False, plans=time))
    frames.append((b"", "NoElement", None, None))
    frames.append(plain_frame(state, rng, independent=False, plans=time, decision="Waits"))
    frames.append(plain_frame(state, rng))
    broken = bytearray(plain_frame(state, rng)[0])
    broken[-1] ^= 1
    frames.append((bytes(broken), "CrcFailed", None, None))
    frames.append(plain_frame(state, rng, independent=False, plans=time, decision="Waits"))
    frames.append(plain_frame(state, rng))
    frames.append(plain_frame(state, rng, decision="OneChannel"))
    frames.append(plain_frame(state, rng))
    return frames


def write(name, frames, description, findings, mono_at=()):
    OUT.mkdir(exist_ok=True)
    data = b"".join(plusv_blocks.frame(f[0], plusv_blocks.MPEG1, mono=i in mono_at) for i, f in enumerate(frames))
    (OUT / f"{name}.mp3").write_bytes(data)
    expected = []
    for _, decision, levels, coherent, *rest in frames:
        entry = {"decision": decision}
        if decision == "Decoded":
            entry["levels"] = levels
            if coherent is not None:
                entry["coherence"] = coherent
        if decision == "Decoded" and rest:
            entry.update(rest[0])
        expected.append(entry)
    manifest = {
        "description": description,
        "derived": {"from": "none", "tool": "surround_elements.py"},
        "findings": findings,
        "elements": sum(1 for f in frames if f[0]),
        "frames": expected,
    }
    (OUT / f"{name}.expected.json").write_text(json.dumps(manifest, separators=(",", ":")) + "\n", encoding="utf-8", newline="\n")


def main():
    write("elements-every-code", every_code_stream(random.Random(1)), "Built elements that use every prefix code of the 16 level books and the 16 coherence books, with escaped pairs, both directions and both pairings.", ["mpeg-audio.mp3-surround"])
    write("elements-configurations", configurations(random.Random(2)), "Built elements under both versions and several downmix gain codes, repeated and refused configurations, layers with sizes, the converter's flag, unknown layers and a second parameter block.", ["mpeg-audio.mp3-surround", "mpeg-audio.mp3-surround-configuration", "mpeg-audio.mp3-surround-late-start"])
    write("elements-invalid", errors(random.Random(3)), "Built elements with a right CRC-12 that break a rule: a level out of range, filling bits that are not 0, data that end early in each block, a coherence value above 7 and a group number above its range.",
          ["mpeg-audio.mp3-surround", "mpeg-audio.mp3-surround-data-invalid", "mpeg-audio.mp3-surround-coherence-invalid"])
    frames = structure(random.Random(4))
    mono = [i for i, f in enumerate(frames) if f[1] == "OneChannel"]
    write("elements-missing", frames, "Built elements with differences over time next to a first frame without an element, a missing one and one with a failed CRC-12, and a mono frame.",
          ["mpeg-audio.mp3-surround", "mpeg-audio.mp3-surround-crc-mismatch", "mpeg-audio.mp3-surround-element-missing", "mpeg-audio.mp3-surround-waits", "mpeg-audio.mp3-surround-late-start"], mono)


if __name__ == "__main__":
    main()
