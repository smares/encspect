#!/usr/bin/env python3
"""A second reading of mp3HD's lossless layer: residual code, check field, inverse quantizer and joint stereo.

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
        self.left_of, self.right_of = is_left, is_right

    def remember(self, other, factors):
        """Every two-channel granule's right scalefactors, whatever the header's mode."""
        for entry, (long, band, window, _) in enumerate(other.entries):
            if long:
                self.long[band] = factors[entry]
            else:
                self.short[band][window] = factors[entry]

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
            count, spans = 0, []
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


def vectors():
    return {"residual": residual_cases(), "lines": lines_hash(11, 400), "stereo": stereo_hash(12, 400), "plain_between": plain_between_hash(13, 600), "fields": field_cases(), "modes": mode_cases(), "seven": position_seven()}


def main():
    out = vectors()
    if "--check" in sys.argv:
        tests = pathlib.Path(__file__).resolve().parents[2] / "tests/Encspect.Tests/Formats/MpegAudio"
        # The constants as the files have them, long strings joined again.
        text = re.sub(r'" \+\s+"', "", "".join((tests / name).read_text() for name in ("Mp3HdVectorTests.cs", "Mp3HdDataTests.cs")))
        wanted = [c["data"] for c in out["residual"]] + [c["sha256"] for c in out["residual"]] + [out["lines"], out["stereo"], out["plain_between"]]
        wanted += [c["data"] for c in out["fields"] + out["modes"]] + list(out["seven"].values())
        missing = [w for w in wanted if w not in text]
        print(f"mp3HD vectors: {len(wanted)} compared, {len(missing)} missing")
        sys.exit(1 if missing else 0)
    json.dump(out, sys.stdout, indent=1)


if __name__ == "__main__":
    main()
