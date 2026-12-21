"""A model of the error resilient raw data block writer of ER AAC LC, LTP and LD (ISO/IEC 14496-3 4.4.2.3, 4.5.2.4 and 4.6.16), on top of aac_model.py: the
elements without IDs in the order of the channel configuration, each element's data in the order of the error sensitivity categories (Tables 4.166 and 4.167),
and the three tools: the virtual codebooks of the section data (4.6.16.1), RVLC for the scalefactors (4.6.16.2, Tables 4.185 to 4.187) and the Huffman codeword
reordering of the spectral data (4.6.16.3, with the encoder description of 4.6.16.3.3.4).

It follows the specification's tables, not the analyzer's C# reader. Standard library only; deterministic.
"""

import aac_model as M
import aac_tables as T
from mp4_boxes import Bits, rate_index

# Table 4.185: the RVLC codewords of the values -7 to 7, as (length, codeword).
RVLC = [(7, 65), (9, 257), (8, 129), (6, 33), (5, 17), (4, 9), (3, 5), (1, 0), (3, 7), (5, 27), (6, 51), (7, 107), (8, 195), (9, 427), (7, 99)]

# Table 4.187: the codewords of the escape values 0 to 53.
ESCAPES = [(2, 2), (2, 0), (3, 6), (3, 2), (4, 14), (5, 31), (5, 15), (5, 13), (6, 61), (6, 29), (6, 25), (6, 24), (7, 120), (7, 56), (8, 242), (8, 114), (9, 486),
           (9, 230), (10, 974), (10, 463), (11, 1950), (11, 1951), (11, 925), (12, 1848), (14, 7399), (13, 3698), (15, 14797)] \
    + [(20, 473482 + i) for i in range(22)] + [(19, 236736 + i) for i in range(5)]

# Table 4.169: the largest absolute value of the codebooks 16 to 31 (the virtual codebooks of codebook 11).
VIRTUAL_LARGEST = {16: 15, 17: 31, 18: 47, 19: 63, 20: 95, 21: 127, 22: 159, 23: 191, 24: 223, 25: 255, 26: 319, 27: 383, 28: 511, 29: 767, 30: 1023, 31: 2047}

# Table 4.189: the longest codeword of each codebook, and the pre-sorting priority of 4.6.16.3.3.1 (lower first).
MAX_CODEWORD = {0: 0, 1: 11, 2: 9, 3: 20, 4: 16, 5: 13, 6: 11, 7: 14, 8: 12, 9: 17, 10: 14, 11: 49, 16: 14, 17: 17, 18: 21, 19: 21, 20: 25, 21: 25, 22: 29, 23: 29,
                24: 29, 25: 29, 26: 33, 27: 33, 28: 33, 29: 37, 30: 37, 31: 41}
PRIORITY = [99, 21, 21, 20, 20, 19, 19, 18, 18, 17, 17, 0, 99, 99, 99, 99] + list(range(16, 0, -1))

# Tables 4.160 to 4.165: the scalefactor bands of the low delay windows of 480 and 512 lines.
_B512_48 = [0, 4, 8, 12, 16, 20, 24, 28, 32, 36, 40, 44, 48, 52, 56, 60, 68, 76, 84, 92, 100, 112, 124, 136, 148, 164, 184, 208, 236, 268, 300, 332, 364, 396, 428, 460, 512]
_B512_32 = [0, 4, 8, 12, 16, 20, 24, 28, 32, 36, 40, 44, 48, 52, 56, 64, 72, 80, 88, 96, 108, 120, 132, 144, 160, 176, 192, 212, 236, 260, 288, 320, 352, 384, 416, 448, 480, 512]
_B512_24 = [0, 4, 8, 12, 16, 20, 24, 28, 32, 36, 40, 44, 52, 60, 68, 80, 92, 104, 120, 140, 164, 192, 224, 256, 288, 320, 352, 384, 416, 448, 480, 512]
_B480_48 = [0, 4, 8, 12, 16, 20, 24, 28, 32, 36, 40, 44, 48, 52, 56, 64, 72, 80, 88, 96, 108, 120, 132, 144, 156, 172, 188, 212, 240, 272, 304, 336, 368, 400, 432, 480]
_B480_32 = [0, 4, 8, 12, 16, 20, 24, 28, 32, 36, 40, 44, 48, 52, 56, 60, 64, 72, 80, 88, 96, 104, 112, 124, 136, 148, 164, 180, 200, 224, 256, 288, 320, 352, 384, 416, 448, 480]
_B480_24 = [0, 4, 8, 12, 16, 20, 24, 28, 32, 36, 40, 44, 52, 60, 68, 80, 92, 104, 120, 140, 164, 192, 224, 256, 288, 320, 352, 384, 416, 448, 480]


def long_bands(index, frame=1024):
    """The long window's scalefactor band offsets for a sampling frequency index and a frame length of 1024, 960, 512 or 480."""
    if frame in (1024, 960):
        return M.bands(index, M.ONLY_LONG, frame == 960)
    tables = {512: (_B512_48, _B512_32, _B512_24), 480: (_B480_48, _B480_32, _B480_24)}[frame]
    return tables[0] if index <= 4 else tables[1] if index == 5 else tables[2]


class Config:
    """The object type, rate, channel configuration and resilience switches of an ER AAC stream (GASpecificConfig, Table 4.1)."""

    def __init__(self, object_type=17, rate=22050, channels=1, frame=None, section=False, scalefactor=False, spectral=False, extension=None):
        self.ep = 0
        self.object_type = object_type
        self.rate = rate
        self.channel_configuration = channels
        self.frame = frame or (512 if object_type == 23 else 1024)
        self.section = section
        self.scalefactor = scalefactor
        self.spectral = spectral
        # extensionFlag: the three resilience flags are present with it only; by default it is set where a flag is.
        self.extension = (section or scalefactor or spectral) if extension is None else extension

    @property
    def index(self):
        return rate_index(self.rate)

    def asc(self):
        bits = Bits()
        bits.put(self.object_type, 5).put(self.index, 4).put(self.channel_configuration, 4)
        bits.put(1 if self.frame in (960, 480) else 0, 1).put(0, 1).put(1 if self.extension else 0, 1)
        if self.extension:
            bits.put(1 if self.section else 0, 1).put(1 if self.scalefactor else 0, 1).put(1 if self.spectral else 0, 1).put(0, 1)
        bits.put(self.ep, 2)
        return bits.align().bytes()

    def elements(self):
        return {1: [M.SCE], 2: [M.CPE], 3: [M.SCE, M.CPE], 4: [M.SCE, M.CPE, M.SCE], 5: [M.SCE, M.CPE, M.CPE], 6: [M.SCE, M.CPE, M.CPE, M.LFE],
                7: [M.SCE, M.CPE, M.CPE, M.CPE, M.LFE],
                # Table 1.23 of ISO/IEC 14496-3, the elements in the order received, for the configurations Table 4.21 does not list.
                11: [M.SCE, M.CPE, M.CPE, M.SCE, M.LFE], 12: [M.SCE, M.CPE, M.CPE, M.CPE, M.LFE],
                13: [M.SCE, M.CPE, M.CPE, M.CPE, M.CPE, M.SCE, M.LFE, M.LFE, M.SCE, M.CPE, M.CPE, M.SCE, M.CPE, M.SCE, M.SCE, M.CPE],
                14: [M.SCE, M.CPE, M.CPE, M.LFE, M.CPE]}[self.channel_configuration]


class ErIcs(M.Ics):
    """An Ics of the error resilient syntax: sections may name the virtual codebooks 16 to 31, values hold their bands' quantized values (codebook 11's and the
    virtual ones' up to their largest), and predictor is ltp_data as (lag, coefficient, used flags, update) or None; with a common window the pair's ics_info says
    only that prediction is present (predictor_data_present), which predictor_present gives."""

    def __init__(self, *args, predictor_present=None, **kwargs):
        super().__init__(*args, **kwargs)
        self.predictor_present = predictor_present


def _bit_string(writer):
    return format(writer.value, f"0{writer.count}b") if writer.count else ""


def codeword(book, values):
    """The bits of one spectral codeword of a codebook (11 for 16 to 31): the Huffman codeword, the sign bits of an unsigned codebook, then the escape sequences."""
    physical = 11 if book >= 16 else book
    w = M.Writer()
    index, signed = M.spectral_index(physical, values)
    w.code(T.SPECTRAL[physical - 1], index)
    for v in signed:
        if v:
            w.put(1 if v < 0 else 0, 1)
    if physical == 11:
        for v in values:
            if abs(v) >= 16:
                M.escape(w, abs(v))
    return _bit_string(w)


def check_values(ics, offsets):
    for g, books in enumerate(ics.codebooks()):
        for sfb, book in enumerate(books):
            if book >= 16:
                for v in ics.values.get((g, sfb), []):
                    assert abs(v) <= VIRTUAL_LARGEST[book], (book, v)


def section_data(w, ics, resilient):
    """Table 4.54: five bits of codebook with the section resilience, and no length for codebook 11 and the virtual codebooks (one band each)."""
    width = 3 if ics.sequence == M.EIGHT_SHORT else 5
    escape = (1 << width) - 1
    for group in ics.sections:
        for book, length in group:
            if resilient:
                w.put(book, 5)
                if book == 11 or book >= 16:
                    assert length == 1, "a section of codebook 11 or a virtual codebook is one band long with the section resilience"
                    continue
            else:
                w.put(book, 4)
            while length >= escape:
                w.put(escape, width)
                length -= escape
            w.put(length, width)


def rvlc_value(value, escapes_present):
    """The RVLC bits of a dpcm value and, where it is +7 or -7 and escapes are present, the escape bits."""
    code = Bits()
    escape = Bits()
    if abs(value) >= 7 and escapes_present:
        length, bits = RVLC[(7 if value > 0 else -7) + 7]
        code.put(bits, length)
        extra = abs(value) - 7
        length, bits = ESCAPES[extra]
        escape.put(bits, length)
    else:
        assert abs(value) <= 7, "a difference beyond 7 needs sf_escapes_present"
        length, bits = RVLC[value + 7]
        code.put(bits, length)
    return code, escape


def rvlc_sequence(ics):
    """The scalefactor data of RVLC (Table 4.55): the header fields and the bits of the codes and of the escapes."""
    scalefactor = ics.global_gain
    position = 0
    noise = ics.global_gain - 90
    first_noise = None
    last_noise = None
    last_factor = None
    intensity = False
    entries = []
    for g, books in enumerate(ics.codebooks()):
        for sfb, book in enumerate(books):
            if book == 0:
                continue
            value = ics.gains.get((g, sfb))
            if book in (14, 15):
                value = position if value is None else value
                entries.append(value - position)
                position = value
                intensity = True
            elif book == 13:
                value = noise if value is None else value
                if first_noise is None:
                    first_noise = value - noise + 256
                else:
                    entries.append(value - noise)
                noise = value
                last_noise = value
            else:
                value = scalefactor if value is None else value
                entries.append(value - scalefactor)
                scalefactor = value
                last_factor = value
    return entries, first_noise, last_noise, last_factor, intensity, position


def scalefactors_rvlc(ics, damage=None):
    """(header writer function, codes bits, escape bits): the category 1 header and the category 2 codes of the RVLC scalefactors."""
    entries, first_noise, last_noise, last_factor, intensity, last_position = rvlc_sequence(ics)
    escapes_present = any(abs(e) >= 7 for e in entries + ([last_position] if intensity else []))
    codes = Bits()
    escapes = Bits()
    for value in entries + ([last_position] if intensity else []):
        code, escape = rvlc_value(value, escapes_present)
        codes.put(code.value, code.count)
        escapes.put(escape.value, escape.count)
    if damage == "rvlc-forbidden":
        # An asymmetric codeword (Table 4.186, length 6, 50) in front of the codes, counted in the length so that only the codeword is wrong.
        codes = Bits().put(50, 6).put(codes.value, codes.count)
    reverse_gain = last_factor if last_factor is not None else ics.global_gain
    noise_bits = 9 if first_noise is not None else 0
    length = codes.count + noise_bits
    assert length < (2048 if ics.sequence == M.EIGHT_SHORT else 512), length
    assert escapes.count < 256

    def header(w):
        w.put(0, 1).put(reverse_gain + (1 if damage == "rvlc-gain" else 0), 8).put(length + (4 if damage == "rvlc-length" else 0), 11 if ics.sequence == M.EIGHT_SHORT else 9)
        if first_noise is not None:
            w.put(first_noise, 9)
        w.put(1 if escapes_present else 0, 1)
        if escapes_present:
            w.put(escapes.count, 8)
        if first_noise is not None:
            w.put(last_noise - reverse_gain + 90 + 256, 9)

    return header, codes, escapes


def hcr_words(ics, offsets):
    """The codewords of the sections with their place for the pre-sorting: (bits, book, first line of the unit, window, order within the unit)."""
    words = []
    window_base = 0
    for g, books in enumerate(ics.codebooks()):
        length = ics.groups[g]
        for sfb, book in enumerate(books):
            width = offsets[sfb + 1] - offsets[sfb]
            if book == 0 or 12 <= book <= 15:
                continue
            values = ics.values.get((g, sfb), [0] * (width * length))
            physical = 11 if book >= 16 else book
            dimension = 4 if physical <= 4 else 2
            for window in range(length):
                for line in range(0, width, dimension):
                    chunk = values[window * width + line:window * width + line + dimension]
                    first = offsets[sfb] + line
                    words.append((codeword(book, chunk), book, first - (first % 4), window_base + window, first % 4))
        window_base += ics.groups[g]
    return words


def reorder(words, short):
    """The reordered spectral data of 4.6.16.3.3: the bits, and length_of_longest_codeword."""
    lines = 128 if short else 1024
    windows = 8 if short else 1
    words = sorted(words, key=lambda w: ((PRIORITY[w[1]] * lines + w[2]) * windows + w[3], w[4]))
    if not words:
        return "", 0
    total = sum(len(w[0]) for w in words)
    longest = max(len(w[0]) for w in words)
    assert longest <= 49
    low = []
    start = 0
    for word in words:
        width = min(MAX_CODEWORD[word[1]], longest)
        if start + width > total:
            break
        low.append([start, start + width])
        start += width
    assert low, "no segment"
    low[-1][1] = total
    segments = len(low)
    bits = ["?"] * total
    free = [list(s) for s in low]            # [left, right) of the remaining part of each segment
    written = [0] * len(words)
    for i in range(segments):                # the priority codewords, from the left
        text = words[i][0]
        left, right = free[i]
        assert len(text) <= right - left, "a priority codeword does not fit its segment"
        for k, ch in enumerate(text):
            bits[left + k] = ch
        free[i][0] += len(text)
        written[i] = len(text)
    sets = 1
    while sets * segments < len(words):
        backward = sets % 2 == 1
        for trial in range(segments):
            for base in range(segments):
                index = base + sets * segments
                if index >= len(words) or written[index] == len(words[index][0]):
                    continue
                segment = (trial + base) % segments
                left, right = free[segment]
                room = right - left
                text = words[index][0]
                count = min(room, len(text) - written[index])
                for k in range(count):
                    ch = text[written[index] + k]
                    if backward:
                        bits[right - 1 - k] = ch
                    else:
                        bits[left + k] = ch
                if backward:
                    free[segment][1] -= count
                else:
                    free[segment][0] += count
                written[index] += count
        sets += 1
    assert all(written[i] == len(words[i][0]) for i in range(len(words))), "codewords left over"
    assert "?" not in bits, "bits left over"
    return "".join(bits), longest


def spectral_plain(w, ics, offsets):
    for g, books in enumerate(ics.codebooks()):
        length = ics.groups[g]
        for sfb, book in enumerate(books):
            if book == 0 or 12 <= book <= 15:
                continue
            count = (offsets[sfb + 1] - offsets[sfb]) * length
            values = ics.values.get((g, sfb), [0] * count)
            assert len(values) == count
            dimension = 4 if (11 if book >= 16 else book) <= 4 else 2
            for i in range(0, count, dimension):
                text = codeword(book, values[i:i + dimension])
                w.put(int(text, 2), len(text))


def ltp_data(w, ltp, low_delay, max_sfb):
    """Table 4.57: ltp_data_present and the data; ltp is (lag, coefficient, used flags, update) or None."""
    if ltp is None:
        w.put(0, 1)
        return
    lag, coefficient, used = ltp[:3]
    w.put(1, 1)
    if low_delay:
        update = ltp[3] if len(ltp) > 3 else True
        w.put(1 if update else 0, 1)
        if update:
            w.put(lag, 10)
    else:
        w.put(lag, 11)
    w.put(coefficient, 3)
    for sfb in range(min(max_sfb, 40)):
        w.put(used[sfb] if sfb < len(used) else 0, 1)


def ics_info(w, ics, config, common):
    w.put(ics.reserved, 1).put(ics.sequence, 2).put(ics.shape, 1)
    if ics.sequence == M.EIGHT_SHORT:
        grouping = 0
        windows = []
        for length in ics.groups:
            windows += [0] + [1] * (length - 1)
        for bit in windows[1:]:
            grouping = (grouping << 1) | bit
        w.put(ics.max_sfb, 4).put(grouping, 7)
        return
    w.put(ics.max_sfb, 6)
    predictor = ics.predictor_present if ics.predictor_present is not None else ics.predictor is not None
    w.put(1 if predictor else 0, 1)
    if predictor and not common:
        ltp_data(w, ics.predictor, config.object_type == 23, ics.max_sfb)


def channel_stream(w, ics, config, common, damage=None):
    """individual_channel_stream in the order of the categories (Table 4.52 with Table 4.166): global_gain, ics_info, section_data, the scalefactors or the RVLC header,
    pulse, TNS present, gain control present, the lengths of the reordered data, the RVLC codes, the TNS data and the spectral data."""
    offsets = long_bands(config.index, config.frame) if ics.sequence != M.EIGHT_SHORT else M.bands(config.index, ics.sequence, config.frame == 960)
    if damage != "vcb-value":
        check_values(ics, offsets)
    start = w.count
    w.put(ics.global_gain, 8)
    if not common:
        if config.object_type == 39:
            w.put(ics.max_sfb, 6)                    # ics_info of ER AAC ELD: max_sfb alone (Table 4.84)
        else:
            ics_info(w, ics, config, False)
    section_data(w, ics, config.section)
    codes = escapes = None
    if config.scalefactor:
        header, codes, escapes = scalefactors_rvlc(ics, damage)
        header(w)
    else:
        M.scale_factor_data(w, ics)
    if config.object_type != 39:
        w.put(1 if ics.pulse else 0, 1)
        if ics.pulse:
            M.pulse_data(w, ics.pulse)
    w.put(1 if ics.tns else 0, 1)
    if config.object_type != 39:
        w.put(0, 1)
    spectral = None
    if config.spectral:
        spectral, longest = reorder(hcr_words(ics, offsets), ics.sequence == M.EIGHT_SHORT)
        if damage == "hcr-extra":
            spectral += "00000"
        stated = 1 if damage == "hcr-no-segment" else len(spectral) + (5 if damage == "hcr-length" else 0)
        w.put(stated, 14).put(63 if damage == "hcr-reserved" else longest, 6)
    if config.scalefactor:
        w.put(codes.value, codes.count)
        w.put(escapes.value, escapes.count)
    if ics.tns:
        M.tns_data(w, ics)
    if config.spectral:
        if spectral:
            w.put(int(spectral, 2), len(spectral))
    else:
        spectral_plain(w, ics, offsets)
    return start


def raw_data_block(config, elements, damage=None, payload=None, sbr=None):
    """er_raw_data_block (Table 4.21) for the elements of the channel configuration, as M.Element objects (SCE with an "ics", CPE with "ics" (first, second), "common",
    "mask" and "ms_used"); the bytes are padded to a byte. Returns the bytes."""
    w = M.Writer()
    eld = config.object_type == 39
    for element in elements:
        f = element.fields
        if not eld:
            w.put(f.get("tag", 0), 4)
        if element.kind in (M.SCE, M.LFE):
            channel_stream(w, f["ics"], config, False, damage)
            continue
        first, second = f["ics"]
        common = f.get("common", True) or eld
        if not eld:
            w.put(1 if common else 0, 1)
        if eld:
            w.put(first.max_sfb, 6)                  # ics_info of the channel pair element of ER AAC ELD (Table 4.83)
            mask = f.get("mask", 0)
            w.put(mask, 2)
            if mask == 1:
                for group in f["ms_used"]:
                    for used in group:
                        w.put(used, 1)
        elif common:
            ics_info(w, first, config, True)
            mask = f.get("mask", 0)
            w.put(mask, 2)
            if mask == 1:
                for group in f["ms_used"]:
                    for used in group:
                        w.put(used, 1)
        for ics in (first, second):
            if common and config.object_type in (19, 23) and (first.predictor_present if first.predictor_present is not None else first.predictor is not None):
                ltp_data(w, ics.predictor, config.object_type == 23, first.max_sfb)
            channel_stream(w, ics, config, common, damage)
    if sbr:
        for write in sbr:
            write(w)
    if payload:
        for value, width in payload:
            w.put(value, width)
    w.align()
    return w.bytes()
