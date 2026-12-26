#!/usr/bin/env python3
"""A second reading of mp3HD's lossless layer: residual code, check field, inverse quantizer, joint stereo, mapping and inverse integer MDCT.

Written from the clean-room description, not from the C# code. It writes what the encoder would write, which the analyzer must read back, and computes the MP3
lines from random granules, which the analyzer's own computation must reproduce. Run without arguments, it prints the vectors of Mp3HdVectorTests.cs; with
--check, it compares them with the ones in that file and in Mp3HdDataTests.cs.
"""

import base64
import hashlib
import json
import pathlib
import re
import struct
import sys

import mp3hd_tables

SCALE = [0, 59053, 29526, 19684, 14763, 11810, 9842, 8435, 7381, 6561, 5905]
MASK = 0xFFFFFFFF


class Random:
    """xorshift32, which the C# test repeats."""

    def __init__(self, seed):
        self.state = seed

    def next(self, bound):
        x = self.state
        x ^= (x << 13) & MASK
        x ^= x >> 17
        x ^= (x << 5) & MASK
        self.state = x
        return x % bound


class Writer:
    """Bits, the most significant first. After a byte 0xFF, a byte that starts with 111 carries a 0 as its fourth bit."""

    def __init__(self):
        self.data = bytearray()
        self.bits = []

    def start_granule(self):
        assert not self.bits
        self.previous = 0xFF
        self.first = True

    def bit(self, value):
        self.bits.append(value & 1)
        # A byte after 0xFF that starts 111 gets the stuffed bit; a granule's first byte takes one of 0xF0 and above as it is.
        if self.previous == 0xFF and self.bits[:3] == [1, 1, 1] and len(self.bits) == 3:
            self.stuffed = True
            self.bits.append(0)
        if len(self.bits) == 8:
            self.flush()

    def flush(self):
        byte = int("".join(map(str, self.bits)), 2)
        self.data.append(byte)
        self.previous = byte
        self.bits = []
        self.first = False

    def put(self, value, count):
        for i in range(count - 1, -1, -1):
            self.bit(value >> i)


def parameter(total, count):
    if total <= count:
        return 32 if count == 0 else 1
    return ((total * SCALE[count] + 32768) >> 16) & MASK


def code_of(value):
    """The unsigned code of a residual: 1, -1, 2, -2 are 1, 2, 3, 4."""
    return 2 * value - 1 if value > 0 else -2 * value


def write_block(writer, values):
    """values[0] is line 0; line 575 is written first."""
    history = [0] * 10
    total = count = index = 0
    for line in range(575, -1, -1):
        m = parameter(total, count)
        v = code_of(values[line])
        q, r = divmod(v, m)
        if q <= 6:
            for _ in range(q):
                writer.bit(1)
            writer.bit(0)
        else:
            k = (q - 5).bit_length() - 1 + 6
            assert 7 <= k <= 37
            for _ in range(k):
                writer.bit(1)
            writer.bit(0)
            writer.put(~(q - 5 - (1 << (k - 6))), k - 6)
        if m > 1:
            b = (m - 1).bit_length()
            unused = (1 << b) - m
            if r < unused:
                writer.put(~r, b - 1)
            else:
                long = r + unused
                writer.put(~(long >> 1), b - 1)
                writer.put(~long, 1)
        total = (total + v - history[index]) & MASK
        history[index] = v
        index = (index + 1) % 10
        count = min(count + 1, 10)


def residual_case(name, seed, amplitude, sparse):
    random = Random(seed)
    values = []
    for _ in range(576):
        if random.next(100) < sparse:
            values.append(0)
        else:
            values.append(random.next(2 * amplitude + 1) - amplitude)
    writer = Writer()
    writer.start_granule()
    write_block(writer, values)
    while writer.bits:
        writer.bit(1)
    packed = b"".join(struct.pack("<i", v) for v in values)
    return {
        "name": name,
        "data": base64.b64encode(bytes(writer.data)).decode(),
        "sha256": hashlib.sha256(packed).hexdigest(),
        "stuffed": getattr(writer, "stuffed", False),
    }


def residual_cases():
    return [
        residual_case("silence", 1, 0, 100),
        residual_case("ones", 2, 1, 50),
        residual_case("small", 3, 40, 10),
        residual_case("sparse peaks", 4, 2_000_000, 97),
        residual_case("loud", 5, 30_000, 0),
    ]


def is_stuffed(writer):
    """Whether the byte being written has had its stuffed bit."""
    return writer.previous == 0xFF and writer.bits[:3] == [1, 1, 1]


def field_case(name, unread, first, second, total, checked, seed):
    """A mono granule whose check field lies as one of the description's examples: unread bits left in the byte its block ends in, that byte or the next one
    stuffed. The residual is searched for; the first MP3 line makes the sum of lines and residual the wanted one."""
    random = Random(seed)
    while True:
        values = [random.next(5) - 2 for _ in range(576)]
        for line in range(3):
            values[line] = random.next(1 << (2 + random.next(14))) * (1 - 2 * random.next(2))
        writer = Writer()
        writer.start_granule()
        write_block(writer, values)
        if 8 - len(writer.bits) != unread or is_stuffed(writer) != first:
            continue
        shift = int(second if unread < 4 else first)
        length = unread + 8 - shift if unread < 4 else unread
        value = (total & ((1 << (length + shift)) - 1)) >> shift
        next_stuffed = False
        for position, i in enumerate(range(length - 1, -1, -1)):
            writer.bit(~value >> i)
            next_stuffed = next_stuffed or (position >= unread and is_stuffed(writer))
        if writer.bits or next_stuffed != second:
            continue
        return {
            "name": name,
            "data": base64.b64encode(bytes(writer.data)).decode(),
            "line": total - sum(values),
            "value": value,
            "bits": length,
            "checked": checked,
        }


def field_cases():
    return [
        field_case("one byte, not stuffed", 6, False, False, 30581, True, 21),
        field_case("one stuffed byte", 4, True, False, 25204, True, 22),
        field_case("first byte stuffed", 2, True, False, 35527, True, 23),
        field_case("second byte stuffed", 2, False, True, 37913, True, 24),
        field_case("all stored bits zero", 6, False, False, 63, False, 25),
        field_case("all ones after a lost bit", 4, True, False, 30, True, 26),
    ]


def mode_case(mode, seed):
    """A stereo granule whose residual is coded in stereo mode 2 (left/side) or 3 (side/right), the mode in two inverted bits."""
    random = Random(seed)
    while True:
        first = [random.next(81) - 40 for _ in range(576)]
        second = [random.next(81) - 40 for _ in range(576)]
        x, y = random.next(100_000), random.next(100_000)
        total = x + y
        for a, b in zip(first, second):
            left, right = {2: (a, a - b), 3: (a + b, a)}[mode]
            total += left + right
        writer = Writer()
        writer.start_granule()
        writer.put(~mode, 2)
        write_block(writer, first)
        write_block(writer, second)
        unread = 8 - len(writer.bits)
        if is_stuffed(writer):
            continue
        length = unread if unread >= 4 else unread + 8
        value = total & ((1 << length) - 1)
        if value == (1 << length) - 1:
            continue
        stuffed = False
        for i in range(length - 1, -1, -1):
            writer.bit(~value >> i)
            stuffed = stuffed or is_stuffed(writer)
        if writer.bits or stuffed:
            continue
        return {"mode": mode, "data": base64.b64encode(bytes(writer.data)).decode(), "left": x, "right": y, "value": value, "bits": length}


def mode_cases():
    return [mode_case(2, 31), mode_case(3, 32)]


# The scalefactor band widths of ISO/IEC 11172-3 Table B.8 for MPEG-1 at 44.1 kHz.
LONG_WIDTHS = [4, 4, 4, 4, 4, 4, 6, 6, 8, 8, 10, 12, 16, 20, 24, 28, 34, 42, 50, 54, 76, 158]
SHORT_WIDTHS = [4, 4, 4, 4, 6, 8, 10, 12, 14, 18, 22, 30, 56]
MIXED_LONG = 8
PRETAB = [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 3, 3, 3, 2, 0]



def single(value):
    return struct.unpack("<f", struct.pack("<f", value))[0]


def tables():
    """The tables by their formulas (docs/design/mp3hd.md), so that the C# ones are compared with a second computation."""
    scale = 2**31 - 1
    power = [round(single(i ** (4 / 3) / 2**11) * scale) for i in range(257)]
    power[256] += 1
    gain = [round(single(2 ** (-i / 4)) * scale) for i in range(16)]
    return power, gain


POWER, GAIN = tables()


def wrap(value):
    value &= MASK
    return value - (1 << 32) if value >> 31 else value


def high(a, b):
    return (a * b) >> 32


class Granule:
    def __init__(self, random):
        kind = random.next(3)
        self.short = kind != 0
        self.mixed = kind == 2
        self.block_type = 2 if self.short else [0, 1, 3][random.next(3)]
        self.global_gain = 150 + random.next(101)
        self.scale = random.next(2)
        self.preflag = random.next(2) if not self.short or self.mixed else 0
        self.subblock = [random.next(8) for _ in range(3)]
        # Entries in coded order: (long, band, window, width).
        if not self.short:
            self.entries = [(True, b, 0, w) for b, w in enumerate(LONG_WIDTHS)]
        else:
            self.entries = [(True, b, 0, LONG_WIDTHS[b]) for b in range(MIXED_LONG)] if self.mixed else []
            first = 3 if self.mixed else 0
            self.entries += [(False, b, w, SHORT_WIDTHS[b]) for b in range(first, 13) for w in range(3)]


def random_channel(random):
    granule = Granule(random)
    count = random.next(577)
    limit = [1, 15, 255, 8206][random.next(4)]
    values = [0] * 576
    for i in range(count):
        if random.next(10) < 7:
            values[i] = random.next(2 * limit + 1) - limit
    factors = [random.next(8) for _ in range(40)]
    return granule, values, factors, count


def line_of(i, m, s):
    a = abs(i)
    if a == 0:
        return 0
    if a == 1:
        return (m if i > 0 else -m) >> (s + 3)
    if a <= 255:
        v = high(POWER[a], m)
        v = v >> (s - 9) if s >= 9 else wrap(v << (9 - s))
        return wrap(-v) if i < 0 else v
    n = a.bit_length() - 8
    h, f = a >> n, a & ((1 << n) - 1)
    t = POWER[1 << n]
    c = 2 * high(POWER[h], t)
    first = 2 * high(-c if i < 0 else c, m)
    d = ((POWER[h + 1] - POWER[h]) * f) >> n
    second = 2 * high(2 * high(d, t), m)
    total = wrap(first + (-second if i < 0 else second))
    return total >> (s - 19) if s > 18 else wrap(total << (19 - s))


def dequantize(channel):
    granule, values, factors, coded = channel
    nonzero = [i for i in range(coded) if values[i]]
    n = 0 if coded == 0 else max((nonzero[-1] + 1) if nonzero else 0, 1)
    lines = [0] * 576
    start = 0
    for entry, (long, band, window, width) in enumerate(granule.entries):
        factor = factors[entry] + (granule.preflag * PRETAB[band] if long else 0)
        exponent = 210 - granule.global_gain + (0 if long else 8 * granule.subblock[window]) + 2 * (1 + granule.scale) * factor
        if 0 <= exponent <= 127:
            m, s = GAIN[exponent & 15], 4 * (exponent >> 4)
            for i in range(start, min(start + width, n)):
                lines[i] = line_of(values[i], m, s)
        start += width
    return lines, n


class Stereo:
    """The positions of intensity stereo, the right channel's last read scalefactors of each kind."""

    def __init__(self, is_left, is_right):
        self.long = [7] * 22
        self.short = [[7] * 3 for _ in range(13)]
        self.had_long = False
        self.had_short = False
        self.left_of, self.right_of = is_left, is_right

    def remember(self, other, factors):
        """Every two-channel granule's right scalefactors, whatever the header's mode."""
        for entry, (long, band, window, _) in enumerate(other.entries):
            if long:
                self.long[band] = factors[entry]
            else:
                self.short[band][window] = factors[entry]

        # Short bands 0 to 2, which a mixed block does not have, are at position 0 where no short or mixed block came before it.
        if other.mixed and not self.had_short:
            self.short[:3] = [[0] * 3 for _ in range(3)]
        self.had_short = self.had_short or other.short

        # Long bands above a mixed block's are at position 0, a legal one, where only mixed blocks have come.
        if other.mixed and not self.had_long:
            self.long[MIXED_LONG:] = [0] * (22 - MIXED_LONG)
        self.had_long = self.had_long or not other.short

    def apply(self, mid_side, intensity, left, right, left_lines, right_lines):
        granule = left[0]
        other, values, factors = right[:3]
        left_count, right_count = left[4], right[4]
        only_long = lambda g, n: not g.short or (g.mixed and n <= sum(LONG_WIDTHS[:7]))
        right_only_long = only_long(other, right_count)

        def bands_below(g, n):
            """nl: the long bands of a channel that start below its count; none where its long part is not the whole of it."""
            if g.short and not (g.mixed and only_long(g, n)):
                return 0
            widths = LONG_WIDTHS[: MIXED_LONG if g.mixed else 22]
            return sum(1 for b in range(len(widths)) if sum(widths[:b]) < n)

        def short_spans(g, n):
            """ns, and each window of each short band with its first line in the coded order."""
            position = sum(LONG_WIDTHS[:MIXED_LONG]) if g.mixed else 0
            # A mixed block whose lines reach past long band 7's start counts short bands 0 to 2 as well.
            count, spans = 3 if g.mixed and n > sum(LONG_WIDTHS[:7]) else 0, []
            for long, band, window, width in g.entries:
                if long:
                    continue
                if window == 0 and position < n:
                    count = band + 1
                spans.append((band, window, position, width))
                position += width
            return count, spans

        left_long = bands_below(granule, left_count)
        right_long = bands_below(other, right_count)
        left_short = short_spans(granule, left_count)[0] if granule.short else 0
        windows = [0, 0, 0]
        right_short = 0
        if other.short and not right_only_long:
            right_short, spans = short_spans(other, right_count)
            # A mixed block also counts the values in the places that short bands 0 to 2 of short blocks have, from line 0.
            if other.mixed:
                for band in range(3):
                    for window in range(3):
                        if any(values[12 * band + 4 * window : 12 * band + 4 * window + 4]):
                            windows[window] = band + 1
            for band, window, position, width in spans:
                if band < right_short and any(values[position : position + width]):
                    windows[window] = band + 1

        self.remember(other, factors)

        start = 0
        for long, band, window, width in granule.entries:
            illegal = 7
            if long:
                treated = granule.mixed or band < max(left_long, right_long)
                use = intensity and band >= right_long and (not granule.mixed or right_only_long)
                position = (0 if right_long == 21 else self.long[20]) if band == 21 else self.long[band]
            else:
                treated = band < max(left_short, right_short)
                use = intensity and windows[window] <= band
                position = (0 if windows[window] == 12 else self.short[11][window]) if band == 12 else self.short[band][window]
                if band == 12 and windows[2] == 12:
                    illegal = 1
            span = range(start, min(start + width, 576))
            # From the larger count on, both channels keep their own lines.
            if not treated:
                pass
            elif use and position != illegal:
                if position > 7:
                    return False
                for i in span:
                    value = left_lines[i]
                    left_lines[i] = wrap(2 * high(value, self.left_of[position]))
                    right_lines[i] = wrap(2 * high(value, self.right_of[position]))
            elif mid_side:
                for i in span:
                    m, s = left_lines[i], right_lines[i]
                    left_lines[i] = wrap(2 * high(wrap(m + s), 0x5A82797F))
                    right_lines[i] = wrap(2 * high(wrap(m - s), 0x5A82797F))
            start += width
        return True


def intensity_tables():
    """The left and right factors of the intensity positions 0 to 6, as the description gives them."""
    left = [0, 453816704, 786033600, 1073741824, 1361450111, 1693666943, 2147483647]
    # Position 7, legal in one case, reads on: the right channel's first factor for the left, then 0.
    return left + left[::-1][:1], left[::-1] + [0]


def lines_hash(seed, cases):
    random = Random(seed)
    digest = hashlib.sha256()
    for _ in range(cases):
        channel = random_channel(random)
        lines, n = dequantize(channel)
        digest.update(struct.pack("<i", n) + b"".join(struct.pack("<i", v) for v in lines))
    return digest.hexdigest()


def stereo_hash(seed, cases):
    random = Random(seed)
    digest = hashlib.sha256()
    stereo = Stereo(*intensity_tables())
    for _ in range(cases):
        mode = random.next(4)
        left, right = random_channel(random), random_channel(random)
        (left_lines, left_n), (right_lines, right_n) = dequantize(left), dequantize(right)
        ok = stereo.apply(mode & 2 != 0, mode & 1 != 0, (*left, left_n), (*right, right_n), left_lines, right_lines)
        digest.update(struct.pack("<i", ok))
        if ok:
            digest.update(b"".join(struct.pack("<i", v) for v in left_lines + right_lines))
    return digest.hexdigest()


def plain_between_hash(seed, cases):
    """Joint stereo granules between plain stereo (0) and dual channel (2) ones, whose right scalefactors are positions too."""
    random = Random(seed)
    digest = hashlib.sha256()
    stereo = Stereo(*intensity_tables())
    for _ in range(cases):
        channel_mode = [1, 0, 2][random.next(3)]
        mode = random.next(4)
        left, right = random_channel(random), random_channel(random)
        (left_lines, left_n), (right_lines, right_n) = dequantize(left), dequantize(right)
        if channel_mode != 1:
            stereo.remember(right[0], right[2])
            continue
        ok = stereo.apply(mode & 2 != 0, mode & 1 != 0, (*left, left_n), (*right, right_n), left_lines, right_lines)
        digest.update(struct.pack("<i", ok))
        if ok:
            digest.update(b"".join(struct.pack("<i", v) for v in left_lines + right_lines))
    return digest.hexdigest()


class ShortGranule:
    """A short block of window switching, unmixed, with no subblock gain."""

    short, mixed, block_type, global_gain, scale, preflag, subblock = True, False, 2, 200, 0, 0, [0, 0, 0]
    entries = [(False, band, window, width) for band, width in enumerate(SHORT_WIDTHS) for window in range(3)]


def position_seven():
    """Intensity position 7 where it is legal: the right channel's window 2 ends in short band 11 and window 0 has 7 there, so band 12 takes it. Writes the
    MP3 frame (every frame is the same) and the lossless granule (every granule too) that holds for its lines."""
    factors = [7 if (band, window) == (11, 0) else 1 for band in range(12) for window in range(3)] + [0] * 4

    def bits(value, count):
        return [value >> i & 1 for i in range(count - 1, -1, -1)]

    def channel(last):
        """One value 1 at line last of the coded order, coded with Huffman table 1."""
        values = [0] * 576
        values[last] = 1
        main = [bit for i, factor in enumerate(factors[:36]) for bit in bits(factor, 4 if i < 18 else 3)]
        for pair in range(0, last + 2, 2):
            main += [0, 1, 0] if pair == last else [1]
        side = bits(len(main), 12) + bits(last // 2 + 1, 9) + bits(200, 8) + bits(15, 4) + [1] + bits(2, 2) + [0] + bits(1, 5) * 2 + bits(0, 9) + [0, 0, 0]
        return (ShortGranule(), values, factors, last + 2), side, main

    left, right = channel(420), channel(380)
    side = bits(0, 9 + 3 + 8)
    main = []
    for _ in range(2):
        for _, one_side, one_main in (left, right):
            side += one_side
            main += one_main
    stream = side + main
    stream += [0] * (-len(stream) % 8)
    frame = bytes([0xFF, 0xFB, 0x90, 0x54]) + int("".join(map(str, stream)), 2).to_bytes(len(stream) // 8, "big")

    (left_lines, left_n), (right_lines, right_n) = dequantize(left[0]), dequantize(right[0])
    stereo = Stereo(*intensity_tables())
    assert stereo.apply(False, True, (*left[0], left_n), (*right[0], right_n), left_lines, right_lines)
    total = 576 + sum(left_lines) + sum(right_lines)
    for shift in (0, 1):
        writer = Writer()
        writer.start_granule()
        writer.put(~0, 1)
        write_block(writer, [1] * 576)
        write_block(writer, [0] * 576)
        unread = 8 - len(writer.bits)
        length = unread + 8 - shift if unread < 4 else unread
        stuffed = is_stuffed(writer)
        value = (total & ((1 << (length + shift)) - 1)) >> shift
        for i in range(length - 1, -1, -1):
            writer.bit(~value >> i)
            stuffed = stuffed or is_stuffed(writer)
        if not writer.bits and stuffed == bool(shift) and value != (1 << (length + shift)) - 1:
            break
    else:
        raise AssertionError("no check field fits")
    return {
        "frame": base64.b64encode(frame.rstrip(b"\0")).decode(),
        "granule": base64.b64encode(bytes(writer.data)).decode(),
        "lines": hashlib.sha256(b"".join(struct.pack("<i", v) for v in left_lines + right_lines)).hexdigest(),
    }


def clz(value):
    return 32 - value.bit_length()


def half_up(value, shift):
    # Shift counts are taken mod 32, as the program's are: a block scale of the transform can be negative.
    return ((value >> ((shift - 1) & 31)) + 1) >> 1


def taps(coefficient, value):
    return (coefficient * value) >> 16


def contributions(kind, n):
    """The lengths a granule of type kind with n lines gives to the three collections."""
    a = 9 if n <= 8 else n if n >= 567 else 27 + 18 * ((n - 9) // 18)
    if kind == 0:
        b = 9 if n <= 9 else 10 if n == 10 else n if n >= 567 else max(n, 7 + 18 * ((n - 9 + 17) // 18))
        return a, b, a
    if kind == 2:
        c = 18 if n <= 8 else 576 if n >= 549 else 36 + 18 * ((n - 9) // 18)
        return c, c, 9 if n <= 8 else c
    return a, a, a


class Mapping:
    """The mapping of one channel's scaled lines y to MDCT lines, a granule per call."""

    def __init__(self, data):
        self.data = data
        self.b = [[0] * 576 for _ in range(3)]
        self.q = [[0] * 576 for _ in range(4)]
        self.previous = 0
        self.lengths = [0, 0, 0]

    def product(self, name, row, values, shift=0):
        return 2 * sum(taps(c, v) >> shift for c, v in zip(self.data[name][row], values))

    def add_low(self, to, name, y, shift=0):
        for row in range(len(self.data[name])):
            to[row] += self.product(name, row, y, shift)

    def add_blocks(self, to, name, y, n):
        for v in range(9, min(n, 558) + 1, 18) if n >= 9 else []:
            for row in range(18):
                to[v + row] += self.product(name, row, y[v : v + 18])

    def add_short(self, to, name, y, n, w):
        for v in range(9, min(n, 558) + 1, 18) if n >= 9 else []:
            columns = y[v : v + 18] if len(self.data[name][0]) == 18 else y[v + w : v + 18 : 3]
            for row in range(36):
                if v - 9 + row < 576:
                    to[v - 9 + row] += self.product(name, row, columns)

    def helpers(self, y, n):
        b, g = self.data["B"], self.data["S1_alias"]
        a, f, alias = [0] * 576, [0] * 648, [0] * 648
        self.add_blocks(a, "A", y, n)
        p = 0
        while p + 9 < min(n, 567):
            q = (y[p : p + 36] + [0] * 36)[:36]
            for j in range(6):
                low, high_ = 10 + j, 25 - j
                f[p + low] += 2 * taps(b[2 + 2 * j], q[high_])
                f[p + high_] += 2 * taps(b[3 + 2 * j], q[low])
            for line, c0, i0, c1, i1 in ((16, 0, 16, 14, 19), (19, 0, 19, 15, 16), (17, 1, 17, 16, 18), (18, 1, 18, 17, 17)):
                f[p + line] += 2 * (taps(b[c0], q[i0]) + taps(b[c1], q[i1]))
            if n > 10:
                for j in range(3):
                    low, high_ = 11 + j, 24 - j
                    alias[p + low] += 2 * taps(g[4 + 2 * j], q[high_])
                    alias[p + high_] += 2 * taps(g[5 + 2 * j], q[low])
                for j in range(4):
                    low, high_ = 14 + j, 21 - j
                    alias[p + low] += 2 * (taps(g[10 + 2 * j], q[high_]) + taps(g[j], q[low]))
                    alias[p + high_] += 2 * (taps(g[j], q[high_]) + taps(g[11 + 2 * j], q[low]))
            p += 18
        return a, f[:576], alias[:576]

    def fir(self, name, values, i, negate=1):
        half = self.data[name]
        last = len(half) - 1
        at = lambda k: values[k] if 0 <= k < 576 else 0
        if name in ("h57", "h29"):
            total = taps(negate * half[last], at(i))
            total += sum(taps(negate * half[last - d], wrap(at(i - 2 * d) + at(i + 2 * d))) for d in range(1, last + 1))
        else:
            total = sum(taps(negate * half[last - d], wrap(at(i - 2 * d - 1) + at(i + 2 * d + 1))) for d in range(last + 1))
        return wrap(2 * total)

    def around(self, values, i):
        return 2 * (wrap((values[i - 1] if i > 0 else 0) + (values[i + 1] if i < 575 else 0)) >> 2)

    def window(self, name, x):
        return [wrap(2 * taps(c, v)) for c, v in zip(self.data[name], x)]

    def call(self, y, kind, count):
        data = self.data
        self.b = [self.b[1], self.b[2], [0] * 576]
        self.lengths = [self.lengths[1], self.lengths[2], 0]
        out = self.q[0]
        self.q = [self.q[1], self.q[2], self.q[3], [0] * 576]
        previous, self.previous = self.previous, kind
        n = count
        if kind == 2:
            n = max(1, max((i + 1 for i in range(576) if y[i]), default=0))
        b0, b1, b2 = self.b
        if kind != 2:
            a, f, alias = self.helpers(y, n)
            if kind == 3:
                self.add_blocks(b0, "S0_stop", y, n)
                self.add_low(b0, "S0_stop_low", y, 3)
            else:
                self.add_low(b0, "S0_low_01", y, 1)
                for i in range(576):
                    b0[i] += f[i] + a[i]
            self.add_low(b1, "S1_low", y, 1)
            for i in range(576):
                b1[i] += y[i] + alias[i]
            if kind == 1:
                self.add_blocks(b1, "S1_start", y, n)
                self.add_low(b1, "S1_start_low", y, 3)
                self.add_blocks(b2, "S2_start", y, n)
                self.add_low(b2, "S2_start_low", y, 3)
            else:
                if kind == 3:
                    self.add_blocks(b1, "S1_stop", y, n)
                    self.add_low(b1, "S1_stop_low", y, 3)
                self.add_low(b2, "S2_low_03", y, 1)
                for i in range(576):
                    b2[i] += f[i] - a[i]
        else:
            self.add_short(b0, "S0_short", y, n, 0)
            self.add_low(b0, "S0_short_low", y, 2)
            self.add_short(b1, "S1_short", y, n, 0)
            self.add_low(b1, "S1_short_low", y, 0)
            self.add_short(b2, "S2_short", y, n, 2)
            self.add_low(b2, "S2_short_low", y, 2)
        self.lengths = [max(a, b) for a, b in zip(self.lengths, contributions(kind, n))]
        x = [wrap(-v) if i % 36 >= 18 else wrap(v) for i, v in enumerate(b0)]

        # A collection of length 9 or 10 ends there: x is zero above it, and its line takes part in the middle step only.
        last, cut = 575, self.lengths[0]
        edge = 0
        if cut in (9, 10):
            last, edge = cut, x[cut]
            x[cut:] = [0] * (576 - cut)
        q0, q1, q2, q3 = self.q
        t = self.window("W_b" if previous >= 2 else "W_a", x)
        for i in range(576):
            out[i] += self.fir("h29", t, i) + self.fir("h28", t, i) if previous >= 2 else self.fir("h57", t, i) + self.around(t, i)

        if last != 575:
            x[last] = edge
        for i in range(last + 1):
            total = taps(data["M_D"][i], x[i]) >> 1
            if i > 0:
                total += taps(data["M_L"][i - 1], x[i - 1]) >> 1
            if i < 575:
                total += taps(data["M_U"][i], x[i + 1]) >> 1
            q0[i] += x[i] + 2 * total
        if previous:
            u = self.window("W_c", x)
            h = data["h15"]
            if previous == 1:
                filters = {d: h[7 - d] for d in range(1, 8)}
                center = h[7]
            elif previous == 3:
                filters = {d: (-1) ** (7 - d) * h[7 - d] for d in range(1, 8)}
                center = -h[7]
            else:
                filters = {d: 2 * h[7 - d] for d in (1, 3, 5, 7)}
                center = 0
            for i in range(576):
                total = 2 * taps(center, u[i])
                for d, c in filters.items():
                    if i < d:
                        total += 2 * taps(c, u[i + d])
                    elif i >= 576 - d:
                        total -= 2 * taps(c, u[i - d])
                    else:
                        total += 2 * taps(c, wrap(u[i + d] - u[i - d]))
                q0[i] += total

        if last != 575:
            x[last] = 0
        if previous == 1:
            t = self.window("W_b", x)
        elif previous == 3:
            t = self.window("W_a", x)
        for i in range(576):
            if previous == 0:
                q1[i] += self.around(t, i) - self.fir("h57", t, i)
            elif previous == 2:
                q1[i] += self.fir("h28", t, i) - self.fir("h29", t, i)
            elif previous == 1:
                q1[i] += self.fir("h29", t, i, -1) + self.fir("h28", t, i)
            else:
                q1[i] += self.fir("h57", t, i, -1) + self.around(t, i)

        def tri(to, diagonal, below, above):
            for i in range(576):
                total = taps(data[diagonal][i], y[i]) if diagonal else 0
                if i > 0:
                    total += taps(data[below][i - 1], y[i - 1])
                if i < 575:
                    total += taps(data[above][i], y[i + 1])
                to[i] += 2 * total

        if kind in (0, 1):
            tri(q0, "C0_D", "C0_L", "C0_U")
        self.add_low(q0, {0: "C0_low_01", 1: "C0_low_01", 2: "C0_low_2", 3: "C0_low_3"}[kind], y)
        if kind == 0:
            tri(q1, None, "C1_L", "C1_U")
        self.add_low(q1, f"C1_low_{kind}", y)
        if kind in (0, 3):
            tri(q2, "C2_D", "C2_L", "C2_U")
        self.add_low(q2, {0: "C2_low_03", 1: "C2_low_1", 2: "C2_low_2", 3: "C2_low_03"}[kind], y)
        if kind == 0:
            self.add_low(q3, "C3_low_0", y)
        self.q = [[wrap(v) for v in q] for q in self.q]
        self.b = [[wrap(v) for v in b] for b in self.b]
        return [wrap(wrap(v) + 256 - (1 if wrap(v) < 0 else 0)) >> 9 for v in out]


class Inverse:
    """The inverse integer MDCT of one channel."""

    def __init__(self, computed):
        self.c = computed
        self.overlap = [0] * 288

    def fft(self, w):
        turn = lambda v, c, s: (high(v[0], c) + high(v[1], s), high(v[1], c) - high(v[0], s))
        add = lambda a, b: (wrap(a[0] + b[0]), wrap(a[1] + b[1]))
        sub = lambda a, b: (wrap(a[0] - b[0]), wrap(a[1] - b[1]))
        down = lambda a, k: (a[0] >> k, a[1] >> k)
        h = lambda v: high(v, -0x6ED9EB7F)

        def three(u, v, w_, vh, wh):
            t = add(v, w_)
            p = sub(u, down(t, 1))
            er = (h(vh[1]) - h(wh[1])) >> 1
            ei = (h(vh[0]) - h(wh[0])) >> 1
            return add(u, t), (wrap(p[0] - er), wrap(p[1] + ei)), (wrap(p[0] + er), wrap(p[1] - ei))

        z = [(w[2 * i], w[2 * i + 1]) for i in range(144)]
        x = [[None] * 16 for _ in range(9)]
        for m in range(16):
            v = [z[16 * a + m] for a in range(9)]
            g = [list(three(down(v[q], 2), down(v[q + 3], 2), down(v[q + 6], 2), v[q + 3], v[q + 6])) for q in range(3)]
            g[0] = [down(e, 3) for e in g[0]]
            x[0][m], x[3][m], x[6][m] = three(g[0][0], down(g[1][0], 3), down(g[2][0], 3), down(g[1][0], 1), down(g[2][0], 1))
            constants = ((0x620DBE8A, 0x5246DD48), (0x163A1A7E, 0x7E0E2E31), (wrap(0x87B826F8), 0x2BC750E9))
            for k in (1, 2):
                b = turn(g[1][k], *constants[k - 1])
                a = turn(g[2][k], *constants[k])
                x[k][m], x[k + 3][m], x[k + 6][m] = three(g[0][k], down(b, 2), down(a, 2), b, a)
        twiddles = self.c["Twiddles"]
        for k in range(9):
            for m in range(16):
                at = 16 * (m - 1) + 2 * (k - 1)
                x[k][m] = down(x[k][m], 1) if k == 0 or m == 0 else turn(x[k][m], twiddles[at], twiddles[at + 1])
        sines = self.c["Sin16"]
        out = [0] * 288
        for k in range(9):
            y = x[k]
            line = []
            for m0, m1, m2, m3 in ((0, 8, 4, 12), (2, 10, 6, 14), (1, 9, 5, 13), (3, 11, 7, 15)):
                a, b, e, f = add(y[m0], y[m1]), sub(y[m0], y[m1]), add(y[m2], y[m3]), sub(y[m2], y[m3])
                line += [add(a, e), (wrap(b[0] + f[1]), wrap(b[1] - f[0])), sub(a, e), (wrap(b[0] - f[1]), wrap(b[1] + f[0]))]
            for size in (8, 16):
                for block in range(0, 16, size):
                    for j in range(size // 4):
                        s, c = sines[32 * j // size], sines[8 - 32 * j // size]
                        i, half = block + j, size // 2
                        t, u = turn(line[i + half], c, s), down(line[i], 1)
                        line[i], line[i + half] = add(u, t), sub(u, t)
                        i += half // 2
                        t, u = turn(line[i + half], c, s), down(line[i], 1)
                        line[i] = (wrap(u[0] + t[1]), wrap(u[1] - t[0]))
                        line[i + half] = (wrap(u[0] - t[1]), wrap(u[1] + t[0]))
            for m in range(16):
                out[2 * (9 * m + k)], out[2 * (9 * m + k) + 1] = line[m]
        return out

    def dct(self, u):
        c = self.c
        room = lambda values: 0 if not any(values) else max(v ^ (v >> 31) for v in values).bit_length()
        if not any(u):
            return [0] * 288, 8
        bits = 0
        for v in u:
            bits |= v ^ (v >> 31)
        # Lines of only 0 and -1 are not shifted at all.
        z = min(max(clz(bits) - 2, 0), 15) if bits else 0
        u = [wrap(v << z) for v in u]
        g = lambda a, b: wrap(2 * high(a, b))
        w = [0] * 288
        for j in range(0, 144, 2):
            a, b = u[j], u[287 - j]
            h = wrap(b + g(-c["PreT"][j], a))
            w[j] = wrap(a + g(c["PreS"][j], h))
            w[j + 1] = wrap(h + g(-c["PreT"][j], w[j]))
            a, b = u[j + 1], wrap(-u[286 - j])
            h = wrap(a + g(-c["PreT"][j + 1], b))
            im = wrap(b + g(c["PreS"][j + 1], h))
            w[286 - j] = wrap(h + g(-c["PreT"][j + 1], im))
            w[287 - j] = im
        y = self.fft(w)
        bits = 0
        for v in y:
            bits |= v ^ (v >> 31)
        z2 = min(clz(bits) - 1, 15) if bits else 0
        y = [high(wrap(v << z2), 0x78ADF777) for v in y]
        d = [0] * 288
        d[0], d[287] = y[0], wrap(-y[1])
        for i in range(1, 72):
            for a, b, first in ((y[2 * i], wrap(-y[2 * i + 1]), True), (y[288 - 2 * i], y[289 - 2 * i], False)):
                t = wrap(a + g(-c["PostT"][i], b))
                v = wrap(b + g(c["PostS"][i], t))
                e = wrap(t + g(-c["PostT"][i], v))
                if first:
                    d[2 * i], d[287 - 2 * i] = e, v
                else:
                    d[288 - 2 * i], d[2 * i - 1] = v, e
        d[143] = g(0x5A82797F, wrap(y[144] - y[145]))
        d[144] = g(0x5A82797F, wrap(y[144] + y[145]))
        return d, z + z2 - 6

    def call(self, s, short_slope, noisy, previous_noisy):
        c = self.c
        p, q = list(s[:288]), [wrap(-v) for v in s[288:]]
        for i in range(288):
            p[i] = wrap(p[i] - ((high(c["T576"][i], wrap(4 * q[287 - i])) + 1) >> 1))
        for i in range(288):
            q[287 - i] = wrap(q[287 - i] - ((high(c["S576"][i], wrap(4 * p[i])) + 1) >> 1))
        d, r = self.dct(q)
        p = [wrap(p[i] - (((d[i] >> (r & 31)) + high(c["T576"][i], wrap(4 * q[287 - i])) + 1) >> 1)) for i in range(288)]
        d, r = self.dct(p)
        q = [wrap(q[i] + half_up(d[i], r)) for i in range(288)]
        d, r = self.dct(q)
        shift = r + 1 if r <= 5 else 6
        carry = 0
        for i in range(288):
            t = wrap(d[i] - (q[i] << (r & 31))) if r <= 5 else wrap((d[i] >> (r - 5)) - 32 * q[i])
            if noisy:
                v = wrap(t + carry)
                e = half_up(v, shift)
                carry = wrap((e << (shift & 31)) - v)
            else:
                e = half_up(t, shift)
            p[i] = wrap(p[i] - e)
        z = [0] * 576
        for i in range(288):
            z[2 * i], z[2 * i + 1] = p[i], wrap(q[i] - p[i])
        for i in range(0, 576, 4):
            z[i + 2], z[i + 3] = z[i + 3], z[i + 2]
        z = [wrap(-v) for v in reversed(z)]
        a = self.overlap + z[:288]
        self.overlap = z[288:]
        start, size, tangent, sine = (192, 192, "T192", "S192") if short_slope else (0, 576, "T576", "S576")
        for name, low in ((tangent, True), (sine, False), (tangent, True)):
            carry = 0
            for i in range(size // 2):
                lo, hi = start + i, start + size - 1 - i
                to, source = (lo, hi) if low else (hi, lo)
                product = high(c[name][i], wrap(128 * a[source]))
                if previous_noisy:
                    v = wrap(product + carry)
                    e = half_up(v, 6)
                    carry = wrap(64 * e - v)
                else:
                    e = half_up(product, 6)
                a[to] = wrap(a[to] + e)
        return a


def granule_lines(random):
    amplitude = (0, 3, 200, 30000, 1 << 20)[random.next(5)]
    count = random.next(577)
    return [random.next(2 * amplitude + 1) - amplitude if i < count else 0 for i in range(576)], count


def mapping_hash(seed, calls):
    random = Random(seed)
    data = mp3hd_tables.data_tables()
    mapping = Mapping(data)
    digest = hashlib.sha256()
    for _ in range(calls):
        kind = random.next(4)
        y, count = granule_lines(random)
        for v in mapping.call(y, kind, count):
            digest.update(struct.pack("<i", v))
    return digest.hexdigest()


def inverse_hash(seed, calls):
    random = Random(seed)
    inverse = Inverse(mp3hd_tables.computed())
    digest = hashlib.sha256()
    for _ in range(calls):
        flags = random.next(8)
        lines, _ = granule_lines(random)
        for v in inverse.call(lines, flags & 1, flags & 2, flags & 4):
            digest.update(struct.pack("<i", v))
    return digest.hexdigest()


def vectors():
    return {"residual": residual_cases(), "lines": lines_hash(11, 400), "stereo": stereo_hash(12, 400), "plain_between": plain_between_hash(13, 600), "fields": field_cases(), "modes": mode_cases(), "seven": position_seven(), "mapping": mapping_hash(14, 60), "inverse": inverse_hash(15, 60)}


def main():
    out = vectors()
    if "--check" in sys.argv:
        tests = pathlib.Path(__file__).resolve().parents[2] / "tests/Encspect.Tests/Formats/MpegAudio"
        # The constants as the files have them, long strings joined again.
        text = re.sub(r'" \+\s+"', "", "".join((tests / name).read_text() for name in ("Mp3HdVectorTests.cs", "Mp3HdDataTests.cs")))
        wanted = [c["data"] for c in out["residual"]] + [c["sha256"] for c in out["residual"]] + [out["lines"], out["stereo"], out["plain_between"], out["mapping"], out["inverse"]]
        wanted += [c["data"] for c in out["fields"] + out["modes"]] + list(out["seven"].values())
        missing = [w for w in wanted if w not in text]
        print(f"mp3HD vectors: {len(wanted)} compared, {len(missing)} missing")
        sys.exit(1 if missing else 0)
    json.dump(out, sys.stdout, indent=1)


if __name__ == "__main__":
    main()
