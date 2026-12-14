#!/usr/bin/env python3
"""Writes the exponent-rule probe set for Microsoft's decoder of Windows Media Audio versions 1 and 2 (docs/design/wma-standard-decoding.md, "Points to settle against Microsoft's decoder"; docs/plan.md,
"WMA standard, two exponent rules against Microsoft's decoder").

    python3 make_wma_exponent_probes.py <fixtures folder> <out folder> [--list]

Crafted streams (the syntax of docs/design/wma-standard-format.md, the Huffman codes of src/Encspect.Formats.Wma/Tables.cs, standard library only) in the container of a Windows-encoded file, the
superframes of which are replaced by ones this script packs with the bit reservoir the file's options state. Each file asks one question of "A channel not coded when exponents are sent": a
block sends exponents and leaves one channel uncoded; that channel holds exponents of an earlier block, which a later block reuses, so the decoded output depends on what Microsoft's decoder did
to the held exponents.

  Template                                         noise substitution   frame   sizes
  external-windows-wma92-cbr-stereo-22k-20-sdk     on                   1,024   1,024 to 128    (the questions with noise substitution)
  external-windows-wma92-cbr-stereo-22k-32         off                  1,024   1,024 to 128    (the questions without it)

File names: expo-<key>-<case>.asf. The cases (block sizes are indexes: 0 is the frame length, 1 half of it, 2 a quarter, 3 an eighth; "held" is the block that sent the exponents the channel holds):

  noise (template 22k-20-sdk):
    n-eq-ms-2     held size 1, the block size 1, mid/side, channel 2 uncoded                    (rule 1: e = k, the new question)
    n-eq-ms-1     the same with channel 1 uncoded
    n-eq-lr-2     the same without mid/side
    n-short-ms-2  held size 2 (shorter), the block size 1, mid/side, channel 2 uncoded          (control: known to be flat)
    n-long-ms-2   held size 1 (longer), the block size 2, mid/side, channel 2 uncoded           (control: known to be flat)
  no noise (template 22k-32):
    s-short-ms-2  held size 2 (shorter), the block size 1, mid/side, channel 2 uncoded          (rule 2, the new question)
    s-far-ms-2    held size 3, the block size 1                                                  (rule 2, two sizes apart)
    s-short-ms-1  the first with channel 1 uncoded
    s-short-lr-2  the first without mid/side
    s-eq-ms-2     held size 1, the block size 1 (e = k)
    s-long-ms-2   held size 1 (longer), the block size 2                                         (control: known conversion, the largest value of the band)
    s-long-lr-2   the same without mid/side

Not committed as fixtures: the workflow's `exponent_probe` input writes them on the runner. `--list` prints the names. The writer's own check is the analyzer's: every file must read with no finding.
"""

import pathlib
import re
import struct
import sys

HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
sys.path.insert(0, str(HERE))
import asf_model  # noqa: E402
import make_wma_damaged_variants as damaged  # noqa: E402

ROOT = HERE.parents[2]
NOISE_TEMPLATE = "external-windows-wma92-cbr-stereo-22k-20-sdk.wma"
PLAIN_TEMPLATE = "external-windows-wma92-cbr-stereo-22k-32.wma"
GAIN = 75
LEVEL = 60


def f32(x):
    return struct.unpack("<f", struct.pack("<f", x))[0]


def floor_log2(x):
    return x.bit_length() - 1 if x > 0 else 0


def read_tables():
    text = (ROOT / "src" / "Encspect.Formats.Wma" / "Tables.cs").read_text(encoding="utf-8")

    def numbers(name, bracketed=False):
        body = re.search(r"public static readonly [\w\[\]]+ " + name + r"\s*=\s*\[(.*?)\n    \];", text, re.S).group(1)
        body = re.sub(r"//[^\n]*", "", body)
        if bracketed:
            return [[int(v, 0) for v in re.findall(r"0[xX][0-9a-fA-F]+|\d+", row)] for row in re.findall(r"\[([^\[\]]*)\]", body)]
        return [int(v, 0) for v in re.findall(r"0[xX][0-9a-fA-F]+|\d+", body)]

    names = ["CriticalFrequencies", "ExponentCodes", "ExponentLengths", "HighBandGainSymbols", "HighBandGainLengths"]
    tables = {n: numbers(n) for n in names}
    tables["ExponentBands22050"] = numbers("ExponentBands22050", True)
    tables["CoefficientCodes"] = [numbers(f"Coefficient{i}Codes") for i in range(6)]
    tables["CoefficientLengths"] = [numbers(f"Coefficient{i}Lengths") for i in range(6)]
    return tables


class Bits:
    def __init__(self):
        self.bits = []

    def write(self, value, count):
        assert 0 <= value < (1 << count) or count == 0, (value, count)
        self.bits.extend((value >> i) & 1 for i in range(count - 1, -1, -1))

    def __len__(self):
        return len(self.bits)


class Params:
    """What the codec data and the format header fix (docs/design/wma-standard-format.md, "Derived parameters"), for version 2."""

    def __init__(self, tables, stream):
        self.t = tables
        self.rate = stream["rate"]
        self.channels = stream["channels"]
        self.align = stream["block_align"]
        data = bytes.fromhex(stream["codec_data"])
        self.options = data[4] | (data[5] << 8)
        assert stream["tag"] == 0x0161 and self.channels == 2
        assert self.options & 1 and self.options & 2 and self.options & 4 and self.options != 0x0D
        bps = stream["avg_bytes"] * 8
        rate = self.rate
        self.frame_bits = 9 if rate <= 16000 else 10 if rate <= 22050 else 11
        self.frame = 1 << self.frame_bits
        b = f32(f32(bps) / f32(self.channels * rate))
        b_stereo = f32(b * 1.6)
        x = f32(b * self.frame) / 8.0
        self.offset_bits = floor_log2(int(x + 0.5)) + 2 + 3
        n = ((self.options >> 3) & 3) + 1
        if bps // self.channels >= 32000:
            n += 2
        n = min(n, self.frame_bits - 7)
        self.sizes = n + 1
        self.size_bits = floor_log2(self.sizes - 1) + 1
        assert 22050 <= rate < 44100
        h = f32(rate * 0.5)
        if b_stereo >= 1.16:
            self.high = None
        else:
            self.high = f32(h * (0.7 if b_stereo >= 0.72 else 0.6))
        self.lists = [self.band_list(self.frame >> k) for k in range(self.sizes)]
        self.ends = [(self.frame - 9 * self.frame // 100) >> k for k in range(self.sizes)]
        self.highs = [self.high_widths(self.lists[k], self.frame >> k, self.high, self.ends[k]) if self.high is not None else [] for k in range(self.sizes)]
        self.pair = 2
        self.payload = self.align * 8 - 8 - self.offset_bits

    def band_list(self, length):
        log = floor_log2(length) - 7
        if 0 <= log <= 2:
            row = self.t["ExponentBands22050"][log]
            return row[1:1 + row[0]]
        out, previous = [], 0
        for a in self.t["CriticalFrequencies"]:
            p = min((((2 * length * a + 2 * self.rate) // (4 * self.rate)) * 4), length)
            if p > previous:
                out.append(p - previous)
                previous = p
            if p >= length:
                break
        return out

    def high_widths(self, bands, length, h, end):
        quotient = f32(f32(f32(2 * length) * h) / f32(self.rate))
        start = int(quotient + 0.5)
        out, position = [], 0
        for width in bands:
            low, high = max(position, start), min(position + width, end)
            if high > low:
                out.append(high - low)
            position += width
        return out

    def band_count(self, size):
        length, covered, band = self.frame >> size, 0, 0
        bands = self.lists[size]
        while covered < length:
            width = bands[band] if band < len(bands) else 0
            covered += width if width > 0 else 4
            band += 1
        return band


class Block:
    def __init__(self, size, ms, coded, sent=True, exponents=None, coefficients=None, gain=GAIN):
        self.size, self.ms, self.coded, self.sent = size, ms, coded, sent
        self.exponents = exponents or [None, None]
        self.coefficients = coefficients or [None, None]
        self.gain = gain


def lcg(seed):
    state = seed & 0xFFFFFFFF
    while True:
        state = (state * 1664525 + 1013904223) & 0xFFFFFFFF
        yield state >> 8


def band_values(p, size, seed, low=14, high=56):
    """One exponent value per band: pseudo-random between low and high, so that neighbouring bands differ by many steps."""
    draw = lcg(seed)
    return [low + next(draw) % (high - low + 1) for _ in range(p.band_count(size))]


def coefficients(p, size, seed, stride=None):
    """(position, level, sign) triples spread over the block's coded positions."""
    draw = lcg(seed)
    stride = stride or (16 if p.high is not None else 10)
    n = p.ends[size] - 0
    out, position = [], 1 + next(draw) % stride
    while position < n:
        out.append((position, LEVEL // 2 + next(draw) % LEVEL, next(draw) & 1))
        position += 1 + stride // 2 + next(draw) % stride
    return out


def write_block(w, p, block, previous, following, reset):
    t = p.t
    if reset:
        w.write(previous, p.size_bits)
        w.write(block.size, p.size_bits)
    w.write(following, p.size_bits)
    w.write(1 if block.ms else 0, 1)
    for c in range(2):
        w.write(1 if block.coded[c] else 0, 1)
    if not any(block.coded):
        return
    value = block.gain - 1
    while value >= 127:
        w.write(127, 7)
        value -= 127
    w.write(value, 7)
    escape_width = 13 if block.gain < 15 else 12 if block.gain < 32 else 11 if block.gain < 40 else 10 if block.gain < 45 else 9
    if p.high is not None:
        for c in range(2):
            if block.coded[c]:
                w.write(0, len(p.highs[block.size]))
    if p.frame >> block.size < p.frame:
        w.write(1 if block.sent else 0, 1)
    if block.sent or p.frame >> block.size == p.frame:
        for c in range(2):
            if not block.coded[c]:
                continue
            value = 36
            for v in block.exponents[c]:
                delta = v - value
                assert -60 <= delta <= 60 and -60 <= v <= 95
                w.write(t["ExponentCodes"][delta + 60], t["ExponentLengths"][delta + 60])
                value = v
            assert len(block.exponents[c]) == p.band_count(block.size)
    for c in range(2):
        if not block.coded[c]:
            continue
        book = 2 * p.pair + (1 if block.ms and c == 1 else 0)
        codes, lengths = t["CoefficientCodes"][book], t["CoefficientLengths"][book]
        position = 0
        for at, level, sign in block.coefficients[c] or []:
            assert at >= position and level < (1 << escape_width)
            w.write(codes[0], lengths[0])
            w.write(level, escape_width)
            w.write(at - position, p.frame_bits)
            w.write(sign, 1)
            position = at + 1
        assert position <= p.ends[block.size]
        if position < p.ends[block.size]:
            w.write(codes[1], lengths[1])


def silent(p):
    return [Block(0, False, (False, False))]


def encode_frame(p, frame, previous, following, reset):
    """The bits of a frame (a list of blocks adding up to the frame length); previous is the size of the block before it and following that of the block after it."""
    assert sum(p.frame >> b.size for b in frame) == p.frame
    w = Bits()
    for i, block in enumerate(frame):
        before = frame[i - 1].size if i else previous
        after = frame[i + 1].size if i + 1 < len(frame) else following
        write_block(w, p, block, before, after, reset and i == 0)
    return w.bits


def pack(p, frames):
    """Superframes (A bytes each) holding the frames one after the other, each starting its frames' first block with the sizes sent again (the reset) where the frame is the first that begins in its
    superframe; the offset and count fields as the format's step 7 reads them. Returns the superframes and, for the report, the frames' superframes."""
    placed, position, last = [], 0, -1
    for i, frame in enumerate(frames):
        previous = frames[i - 1][-1].size if i else 0
        following = frames[i + 1][0].size if i + 1 < len(frames) else 0
        j = position // p.payload
        assert i == 0 or position % p.payload != 0, "a frame begins at a superframe's boundary"
        bits = encode_frame(p, frame, previous, following, j != last)
        placed.append((position, bits, j))
        last = j
        position += len(bits)
    count = (position + p.payload - 1) // p.payload
    stream = []
    for _, bits, _ in placed:
        stream.extend(bits)
    stream.extend([0] * (count * p.payload - len(stream)))
    out = []
    for j in range(count):
        starts = [s for s, _, _ in placed if j * p.payload <= s < (j + 1) * p.payload]
        assert len(starts) <= 15, f"{len(starts)} frames begin in superframe {j}"
        spanning = [(s, len(b)) for s, b, _ in placed if s < j * p.payload < s + len(b)]
        offset = spanning[0][0] + spanning[0][1] - j * p.payload if spanning else 0
        assert j == 0 or spanning, "no frame spans into superframe %d" % j
        w = Bits()
        w.write(j & 15, 4)
        w.write(len(starts), 4)
        w.write(offset, p.offset_bits)
        w.bits.extend(stream[j * p.payload:(j + 1) * p.payload])
        assert len(w) == p.align * 8
        padded = bytearray(p.align)
        for i, bit in enumerate(w.bits):
            if bit:
                padded[i // 8] |= 0x80 >> (i % 8)
        out.append(bytes(padded))
    return out


def exponents_for(p, size, seed):
    return band_values(p, size, seed)


def full(p, size, ms, seeds, sent=True, coded=(True, True)):
    """A block with both channels coded unless told otherwise, exponents from the seeds (None for a reuse or an uncoded channel) and coefficients of its own."""
    exponents = [exponents_for(p, size, seeds[c]) if (sent and coded[c]) else None for c in range(2)]
    coefs = [coefficients(p, size, seeds[c] + 77) if coded[c] else None for c in range(2)]
    return Block(size, ms, coded, sent, exponents, coefs)


def frames_for(p, case):
    """The frames of a case: a block of size `held` sends exponents for both channels, a block of size `size` sends them for one channel (the other not coded), and blocks of that size reuse them."""
    kind, held, size, ms, uncoded = case
    coded = (uncoded != 1, uncoded != 2)
    blocks = [full(p, held, ms, (101, 202)), full(p, size, ms, (303, 404), True, coded), full(p, size, ms, (0, 0), False)]
    return blocks


def layout(p, blocks):
    """Blocks cut into frames of the frame length, padded by silent blocks of the size that fits where a frame would otherwise overflow."""
    frames, current, used = [], [], 0
    for block in blocks:
        length = p.frame >> block.size
        if used + length > p.frame:
            frames.append(current)
            current, used = [], 0
        current.append(block)
        used += length
        if used == p.frame:
            frames.append(current)
            current, used = [], 0
    if current:
        raise AssertionError("blocks do not fill whole frames")
    return frames


def silent_run(p, gap):
    """Silent blocks that add up to gap samples, the largest sizes first."""
    out, size = [], 0
    while gap:
        while (p.frame >> size) > gap:
            size += 1
        out.append(Block(size, False, (False, False)))
        gap -= p.frame >> size
    return out


def fill(p, blocks):
    """Silent blocks added where a frame needs more length, so that the blocks of a case fall into whole frames."""
    out, used = [], 0
    for block in blocks:
        length = p.frame >> block.size
        if used + length > p.frame:
            out.extend(silent_run(p, p.frame - used))
            used = 0
        out.append(block)
        used = (used + length) % p.frame
    if used:
        out.extend(silent_run(p, p.frame - used))
    return out


CASES = {
    "noise": [
        ("n-eq-ms-2", 1, 1, True, 2),
        ("n-eq-ms-1", 1, 1, True, 1),
        ("n-eq-lr-2", 1, 1, False, 2),
        ("n-short-ms-2", 2, 1, True, 2),
        ("n-long-ms-2", 1, 2, True, 2),
    ],
    "plain": [
        ("s-short-ms-2", 2, 1, True, 2),
        ("s-far-ms-2", 3, 1, True, 2),
        ("s-short-ms-1", 2, 1, True, 1),
        ("s-short-lr-2", 2, 1, False, 2),
        ("s-eq-ms-2", 1, 1, True, 2),
        ("s-long-ms-2", 1, 2, True, 2),
        ("s-long-lr-2", 1, 2, False, 2),
    ],
}
TEMPLATES = {"noise": NOISE_TEMPLATE, "plain": PLAIN_TEMPLATE}


def build(raw, p, case):
    blocks = fill(p, frames_for(p, case))
    frames = layout(p, blocks)
    frames = [[Block(0, False, (False, False))]] + frames + [[Block(0, False, (False, False))]] * 2
    superframes = pack(p, frames)
    model = asf_model.parse(raw)
    objects = model["media_objects"]
    assert len(superframes) <= len(objects), "the template has too few media objects"
    data = bytearray(raw)
    for (_, _, size, _, ranges), body in zip(objects, superframes):
        assert size == p.align and len(ranges) == 1
        data[ranges[0][0]:ranges[0][0] + size] = body
    out = bytes(data)
    for index in range(len(model["packets"]) - 1, len(superframes) - 1, -1):
        out = damaged.lose_packet(out, index)
    return out, len(superframes), len(frames)


def variants(folder):
    tables = read_tables()
    out = []
    for key, template in TEMPLATES.items():
        raw = (folder / template).read_bytes()
        stream = asf_model.parse(raw)["streams"][0]
        p = Params(tables, stream)
        assert (p.high is not None) == (key == "noise"), "the template's noise substitution is not the one the cases need"
        for case in CASES[key]:
            out.append((f"expo-{case[0]}", lambda raw=raw, p=p, case=case: build(raw, p, case)))
    return out


def main():
    args = [a for a in sys.argv[1:] if a != "--list"]
    if "--list" in sys.argv:
        for key in CASES:
            for case in CASES[key]:
                print(f"expo-{case[0]}", TEMPLATES[key])
        return 0
    if len(args) != 2:
        print(__doc__)
        return 2
    folder, target = pathlib.Path(args[0]), pathlib.Path(args[1])
    target.mkdir(parents=True, exist_ok=True)
    for name, make in variants(folder):
        data, superframes, frames = make()
        (target / (name + ".asf")).write_bytes(data)
        print(name, len(data), "bytes,", superframes, "superframes,", frames, "frames")
    return 0


if __name__ == "__main__":
    sys.exit(main())
