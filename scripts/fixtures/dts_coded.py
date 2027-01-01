"""Subframes with content for the hand-built DTS core frames (ETSI TS 102 114 V1.6.1, 5.5 and 5.6), written from the specification's pseudo-code by a writer apart from the
analyzer's walk (SubframeWalker.cs): bit allocation, transient modes, scale factors, joint intensity scale factors, vector quantization addresses, the LFE channel and subband
samples in every coding (plain, Huffman and block code), from a seeded generator, so the fixtures that use them regenerate without a difference. dts_model.py calls it where a
frame asks for coded content; without it the subframes are silent.

The Huffman code books are those of SubframeTables.cs, which scripts/fixtures/dts_tables.py generates from Annex D.5 and which is committed, so this script needs no download. What it
returns is what the analyzer's figures must equal: the highest subband that carries audio and which subframes have a transient.
"""

import pathlib
import random
import re

SOURCE = pathlib.Path(__file__).resolve().parents[2] / "src" / "Encspect.Formats.Dts" / "SubframeTables.cs"

_BOOKS = None


def books():
    """Every Huffman book of D.5 as {name: {symbol: (length, code)}}, read from the generated table file."""
    global _BOOKS
    if _BOOKS is None:
        text = SOURCE.read_text(encoding="utf-8")
        _BOOKS = {}
        for name, body in re.findall(r"Book(\w+) => new int\[\]\s*\{(.*?)\};", text, re.S):
            numbers = [int(x) for x in re.findall(r"-?\d+", body)]
            _BOOKS[name] = {numbers[i]: (numbers[i + 1], numbers[i + 2]) for i in range(0, len(numbers), 3)}
    return _BOOKS


def put_huffman(bits, name, symbol):
    length, code = books()[name][symbol]
    bits.put(code, length)


# The Huffman books of each quantizer ABITS 1 to 10 by SEL (Table 5-26), and the levels and code widths of the block codes of ABITS 1 to 7.
QUANTIZER_BOOKS = [["A3"], ["A5", "B5", "C5"], ["A7", "B7", "C7"], ["A9", "B9", "C9"], ["A13", "B13", "C13"], ["A17", "B17", "C17", "D17", "E17", "F17", "G17"],
                   ["A25", "B25", "C25", "D25", "E25", "F25", "G25"], ["A33", "B33", "C33", "D33", "E33", "F33", "G33"], ["A65", "B65", "C65", "D65", "E65", "F65", "G65"],
                   ["A129", "B129", "C129", "D129", "E129", "F129", "G129"]]
LEVELS = [3, 5, 7, 9, 13, 17, 25]
BLOCK_BITS = [7, 10, 12, 13, 15, 17, 19]
SCALE_BOOKS = ["SA129", "SB129", "SC129", "SD129", "SE129"]
TRANSIENT_BOOKS = ["A4", "B4", "C4", "D4"]
ABITS_BOOKS = ["A12", "B12", "C12", "D12", "E12"]


def value_range(abits, sel):
    """The quantization indexes an ABITS and SEL can code: (kind, low, high)."""
    if abits >= 11:
        width = abits - 3
        return "plain", -(1 << (width - 1)), (1 << (width - 1)) - 1
    books_of = QUANTIZER_BOOKS[abits - 1]
    if sel < len(books_of):
        symbols = list(books()[books_of[sel]])
        return "huffman", min(symbols), max(symbols)
    if abits <= 7:
        half = (LEVELS[abits - 1] - 1) // 2
        return "block", -half, half
    width = abits - 3
    return "plain", -(1 << (width - 1)), (1 << (width - 1)) - 1


def put_samples(bits, rng, abits, sel, books_of_ch, fixed=None):
    """Eight quantization indexes: from the generator, or the next eight of the list fixed (cycled), which must be codable."""
    kind, low, high = value_range(abits, sel)
    if fixed is not None:
        values = [fixed.pop(0) for _ in range(8)]
        assert all(low <= v <= high for v in values), (abits, sel, values)
    else:
        values = [min(high, max(low, round(rng.gauss(0, max(1, (high - low) / 6))))) for _ in range(8)]
    if kind == "huffman":
        for v in values:
            put_huffman(bits, QUANTIZER_BOOKS[abits - 1][sel], v)
    elif kind == "block":
        levels = LEVELS[abits - 1]
        half = (levels - 1) // 2
        for block in range(2):
            code = 0
            for k in range(4):
                code += (values[block * 4 + k] + half) * levels ** k
            bits.put(code, BLOCK_BITS[abits - 1])
    else:
        width = abits - 3
        for v in values:
            bits.put(v & ((1 << width) - 1), width)


class Facts:
    def __init__(self):
        self.subbands = 0
        self.transient_mask = []


def write_values(bits, p, nch, subs, vqsub, joinx, bhuff, shuff, thuff, sel, description, core_subs=None):
    """The subframes of a core frame whose values are given (a dict with, for each subframe, its subsubframes "ssc" and for each channel the lists of 32 values and samples), with no random choice: 5-bit allocation indexes (BHUFF 6),
    7-bit scale factor indexes (SHUFF 6) and joint scale factors in the code book of JOIN_SHUFF 4, or in the one a channel of the first subframe names as "join_shuff" (5 and 6 are the linear codes
    of 6 and 7 bits). The samples are coded in the coding the allocation and SEL name. With core_subs, the subframes are XCh's (6.4.4): no SSC, PSC, RANGE or LFE of their own, and a
    joint intensity source is a core channel, whose active subbands core_subs holds."""
    assert all(v == 6 for v in bhuff[:nch]) and all(v == 6 for v in shuff[:nch]), "the writer takes BHUFF 6 and SHUFF 6"
    for sf in description:
        channels, count = sf["channels"], sf["ssc"]
        if core_subs is None:
            bits.put(count - 1, 2)
            bits.put(0, 3)
        for ch in range(nch):
            for n in range(subs[ch]):
                bits.put(channels[ch]["pmode"][n], 1)
        for ch in range(nch):
            for n in range(subs[ch]):
                if channels[ch]["pmode"][n]:
                    bits.put(channels[ch]["pvq"][n], 12)
        for ch in range(nch):
            for n in range(vqsub[ch]):
                bits.put(channels[ch]["abits"][n], 5)
        if count > 1:
            for ch in range(nch):
                for n in range(vqsub[ch]):
                    if channels[ch]["abits"][n] > 0:
                        put_huffman(bits, TRANSIENT_BOOKS[thuff[ch]], channels[ch]["tmode"][n])
        for ch in range(nch):
            for n in range(vqsub[ch]):
                if channels[ch]["abits"][n] > 0:
                    bits.put(channels[ch]["scale0"][n], 7)
                    if channels[ch]["tmode"][n] > 0:
                        bits.put(channels[ch]["scale1"][n], 7)
            for n in range(vqsub[ch], subs[ch]):
                bits.put(channels[ch]["scale0"][n], 7)
        for ch in range(nch):
            if joinx[ch]:
                bits.put(channels[ch].get("join_shuff", 4), 3)
        for ch in range(nch):
            if joinx[ch]:
                select = channels[ch].get("join_shuff", 4)
                for n in range(subs[ch], (core_subs or subs)[joinx[ch] - 1]):
                    value = channels[ch]["join"][n] - 64
                    if select < 5:
                        put_huffman(bits, SCALE_BOOKS[select], value)
                    else:
                        bits.put(value, select + 1)
        if p.get("dynf") and core_subs is None:
            bits.put(p.get("range", 0), 8)
        if p.get("cpf"):
            bits.put(0, 16)
        for ch in range(nch):
            for n in range(vqsub[ch], subs[ch]):
                bits.put(channels[ch]["vq"][n], 10)
        if p.get("lff") and core_subs is None:
            for v in sf["lfe"]:
                bits.put(v & 0xFF, 8)
            bits.put(sf["lfe_index"], 8)
        for ssf in range(count):
            for ch in range(nch):
                for n in range(vqsub[ch]):
                    abits = channels[ch]["abits"][n]
                    if abits > 0:
                        fixed = list(channels[ch]["samples"][n][8 * ssf:8 * ssf + 8])
                        put_samples(bits, None, abits, sel[ch][abits - 1] if abits <= 10 else 0, None, fixed)
            if ssf == count - 1 or p.get("aspf"):
                bits.put(p.get("dsync", 0xFFFF), 16)


def write_subframes(bits, p, nch, subs, vqsub, joinx, bhuff, shuff, thuff, sel, ssc_list, seed=1, core_subs=None):
    """The subframes of a core frame with content, or of its XCh extension where core_subs holds the core channels' active subbands (write_values). p carries cpf, dynf, aspf and
    lff; the arrays are per channel. Returns the facts the walk must find."""
    rng = random.Random(seed)
    facts = Facts()
    probe_values = list(p["probe"][1]) * 64 if p.get("probe") else None
    for sf, count in enumerate(ssc_list):
        if core_subs is None:
            bits.put(count - 1, 2)
            bits.put(0, 3)
        # Prediction modes below nVQSUB, where 5.6 applies them; adpcm_vq also sets modes on the vector quantized subbands (read there and not applied).
        pmode = [[rng.randrange(2) if p.get("adpcm") and (n < vqsub[ch] or p.get("adpcm_vq")) else 0 for n in range(subs[ch])] for ch in range(nch)]
        for ch in range(nch):
            for m in pmode[ch]:
                bits.put(m, 1)
        for ch in range(nch):
            for m in pmode[ch]:
                if m:
                    bits.put(rng.randrange(4096), 12)
        abits = []
        for ch in range(nch):
            row = []
            for n in range(vqsub[ch]):
                low = 1 if bhuff[ch] < 5 else 0
                high = 12 if bhuff[ch] < 5 else 15 if bhuff[ch] == 5 else 26
                value = rng.choice([low, low, low + 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, high]) if p.get("rich", True) else low
                value = min(value, high, p.get("abits_max", 99))
                if p.get("probe"):
                    # One quantizer of ABITS probe[0] in the first subband of each channel, nothing else (bhuff 5 allows ABITS 0): the quantization indexes are probe[1].
                    value = p["probe"][0] if n == 0 else 0
                row.append(value)
                if bhuff[ch] < 5:
                    put_huffman(bits, ABITS_BOOKS[bhuff[ch]], value)
                else:
                    bits.put(value, 4 if bhuff[ch] == 5 else 5)
            abits.append(row)
        tmode = [[0] * 32 for _ in range(nch)]
        if count > 1:
            for ch in range(nch):
                for n in range(vqsub[ch]):
                    if abits[ch][n] > 0:
                        tmode[ch][n] = rng.choice([0, 0, 0, 0, 1, 2, 3]) % count if p.get("transients", True) else 0
                        put_huffman(bits, TRANSIENT_BOOKS[thuff[ch]], tmode[ch][n])
        if "tmode_out" in p:
            p["tmode_out"].append([row[:] for row in tmode])
        for ch in range(nch):
            total = 0

            def scale():
                nonlocal total
                low, high = p.get("scale_range", (0, 62))
                index = rng.randrange(low, high + 1)
                if shuff[ch] < 5:
                    put_huffman(bits, SCALE_BOOKS[shuff[ch]], index - total)
                    total = index
                else:
                    bits.put(index, 6 if shuff[ch] == 5 else 7)

            for n in range(vqsub[ch]):
                if abits[ch][n] > 0:
                    scale()
                    if tmode[ch][n] > 0:
                        scale()
            for n in range(vqsub[ch], subs[ch]):
                scale()
        join_shuff = [rng.randrange(5) if joinx[ch] else 0 for ch in range(nch)]
        for ch in range(nch):
            if joinx[ch]:
                bits.put(join_shuff[ch], 3)
        for ch in range(nch):
            if joinx[ch]:
                for n in range(subs[ch], (core_subs or subs)[joinx[ch] - 1]):
                    put_huffman(bits, SCALE_BOOKS[join_shuff[ch]], rng.randrange(-64, 65))
        if p.get("dynf") and core_subs is None:
            bits.put(rng.randrange(256), 8)
        if p.get("cpf"):
            bits.put(0, 16)
        for ch in range(nch):
            for n in range(vqsub[ch], subs[ch]):
                bits.put(rng.randrange(1024), 10)
        if p.get("lff") and core_subs is None:
            for _ in range(2 * p["lff"] * count):
                bits.put(rng.randrange(256), 8)
            low, high = p.get("scale_range", (0, 124))
            bits.put(rng.randrange(low, high + 1), 8)
        for ssf in range(count):
            for ch in range(nch):
                for n in range(vqsub[ch]):
                    if abits[ch][n] > 0:
                        a = abits[ch][n]
                        put_samples(bits, rng, a, sel[ch][a - 1] if a <= 10 else 0, None, probe_values if p.get("probe") else None)
            if ssf == count - 1 or p.get("aspf"):
                bits.put(p.get("dsync", 0xFFFF), 16)
        highest = 0
        for ch in range(nch):
            for n in range(vqsub[ch]):
                if abits[ch][n] > 0:
                    highest = max(highest, n + 1)
            if vqsub[ch] < subs[ch]:
                highest = max(highest, subs[ch])
            if joinx[ch] and (core_subs or subs)[joinx[ch] - 1] > subs[ch]:
                highest = max(highest, (core_subs or subs)[joinx[ch] - 1])
        facts.subbands = max(facts.subbands, highest)
        facts.transient_mask.append(any(t > 0 for row in tmode for t in row))
    return facts


# X96 (6.2.4, Tables 6-4, 6-9 and 6-10): its 64 subbands in the core's subframes. The header h holds start (nSBS96), end (one past the last subband of each channel), joinx, shuff, bhuff, sel
# (per channel the SEL96 of ABITS96 - 1) and highres. A subframe is a list of one dict per channel whose keys are subband numbers: "abits", "scale" (the scale factor index), "pvq" (a
# predicted subband), "vq" (a list of 10-bit indexes), "samples" (8 values for each subsubframe), "join" (the joint scale factor index) and the channel's "join_shuff".


def x96_rows(rng, h, ssc, adpcm=True, scale_range=(5, 30)):
    """One subframe of X96 with content of every coding from the generator."""
    rows = []
    for ch, end in enumerate(h["end"]):
        row = {name: {} for name in ("abits", "scale", "pvq", "vq", "samples", "join")}
        row["join_shuff"] = rng.randrange(7)
        value = 0
        for n in range(h["start"], end):
            # Small steps, as the differences of both bit allocation books cover them.
            value = min(15 if h["highres"] else 7, max(0, value + rng.choice([-2, -1, 0, 1, 2])))
            row["abits"][n] = value
            row["scale"][n] = rng.randrange(*scale_range) if value or rng.randrange(3) else 0
            if adpcm and rng.randrange(4) == 0:
                row["pvq"][n] = rng.randrange(4096)
            if value == 1:
                row["vq"][n] = [rng.randrange(1024) for _ in range((ssc + 1) // 2)]
        source = h["joinx"][ch] - 1
        if source >= 0:
            for n in range(end, h["end"][source]):
                # The linear codes (5 and 6) are read as unsigned, so their indexes are 64 and above.
                row["join"][n] = rng.randrange(40 if row["join_shuff"] < 5 else 64, 70)
        rows.append(row)
    return rows


def write_x96_subframes(bits, p, h, ssc_list, subframes, rng=None):
    """The subframes of X96 in the core frame. Returns (the highest subband that carries something, the subbands that do, those of them that are noise)."""
    highest, active, noise = 0, 0, 0
    nch = len(h["end"])
    rng = rng or random.Random(0)
    for ssc, rows in zip(ssc_list, subframes):
        bands = [range(h["start"], h["end"][ch]) for ch in range(nch)]
        for ch in range(nch):
            for n in bands[ch]:
                bits.put(1 if n in rows[ch]["pvq"] else 0, 1)
        for ch in range(nch):
            for n in bands[ch]:
                if n in rows[ch]["pvq"]:
                    bits.put(rows[ch]["pvq"][n], 12)
        for ch in range(nch):
            total = 0
            for n in bands[ch]:
                value = rows[ch]["abits"].get(n, 0)
                if h["bhuff"][ch] < 7:
                    put_huffman(bits, "ABCDEFG"[h["bhuff"][ch]] + ("33" if h["highres"] else "17"), value - total)
                    total = value
                else:
                    bits.put(value, 4 if h["highres"] else 3)
        for ch in range(nch):
            total = 0
            for n in bands[ch]:
                index = rows[ch]["scale"].get(n, 0)
                if h["shuff"][ch] < 5:
                    put_huffman(bits, SCALE_BOOKS[h["shuff"][ch]], index - total)
                    total = index
                else:
                    bits.put(index, 6)
        for ch in range(nch):
            if h["joinx"][ch]:
                bits.put(rows[ch]["join_shuff"], 3)
        for ch in range(nch):
            if h["joinx"][ch]:
                select = rows[ch]["join_shuff"]
                for n in range(h["end"][ch], h["end"][h["joinx"][ch] - 1]):
                    value = rows[ch]["join"][n] - 64
                    if select < 5:
                        put_huffman(bits, SCALE_BOOKS[select], value)
                    else:
                        bits.put(value & ((1 << (select + 1)) - 1), select + 1)
        if p.get("cpf"):
            bits.put(0, 16)
        for ch in range(nch):
            for n in bands[ch]:
                if rows[ch]["abits"].get(n, 0) == 1:
                    for index in rows[ch]["vq"][n]:
                        bits.put(index, 10)
        for ssf in range(ssc):
            for ch in range(nch):
                for n in bands[ch]:
                    a = rows[ch]["abits"].get(n, 0) - 1
                    if a > 0:
                        given = rows[ch]["samples"].get(n)
                        fixed = list(given[8 * ssf:8 * ssf + 8]) if given else None
                        put_samples(bits, rng, a, h["sel"][ch][a - 1] if a <= 10 else 0, None, fixed)
            if ssf == ssc - 1 or p.get("aspf"):
                bits.put(p.get("dsync", 0xFFFF), 16)
        for ch in range(nch):
            source = h["joinx"][ch] - 1
            if source >= 0 and h["end"][source] > h["end"][ch]:
                highest = max(highest, h["end"][source])
            for n in bands[ch]:
                value, scale = rows[ch]["abits"].get(n, 0), rows[ch]["scale"].get(n, 0)
                if value or scale:
                    highest = max(highest, n + 1)
                    active += 1
                    noise += 1 if value == 0 else 0
    return highest, active, noise


def xbr_rows(rng, bands, ssc, tmodes, shuff, used):
    """One subframe of an XBR channel set with content of every coding: for each channel its allocation, scale factor indexes (before and after a transient) and samples of each
    subband. tmodes are the core's transient modes of the set's channels; used is XBRTMODEFlag."""
    rows = []
    for ch, count in enumerate(bands):
        row = dict(abits=[0] * count, scale0=[0] * count, scale1=[0] * count, samples=[[] for _ in range(count)], transient=[0] * count)
        low, high = (20, 60) if shuff[ch] == 6 else (10, 30)
        for n in range(count):
            abits = rng.choice([0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 16, 20, 26])
            row["abits"][n] = abits
            if not abits:
                continue
            row["transient"][n] = tmodes[ch][n] if used and n < 32 else 0
            row["scale0"][n] = rng.randrange(low, high)
            row["scale1"][n] = rng.randrange(low, high)
            limit = (LEVELS[abits - 1] - 1) // 2 if abits <= 7 else min(40, (1 << (abits - 4)) - 1)
            row["samples"][n] = [rng.randrange(-limit, limit + 1) for _ in range(8 * ssc)]
        rows.append(row)
    return rows


def write_xbr_set(bits, bands, ssc_list, subframes, aspf=0, dsync=0xFFFF):
    """The data of an XBR channel set (6.3.7, Tables 6-14 and 6-15), from the rows of each subframe (xbr_rows)."""
    for ssc, rows in zip(ssc_list, subframes):
        widths = [max(2, max((a.bit_length() for a in row["abits"]), default=2)) for row in rows]
        for width in widths:
            bits.put(width - 2, 2)
        for row, width in zip(rows, widths):
            for abits in row["abits"]:
                bits.put(abits, width)
        index_widths = [max(1, max(row["scale0"] + row["scale1"]).bit_length()) for row in rows]
        for width in index_widths:
            bits.put(width, 3)
        for row, width in zip(rows, index_widths):
            for n, abits in enumerate(row["abits"]):
                if abits:
                    bits.put(row["scale0"][n], width)
                    if row["transient"][n] > 0:
                        bits.put(row["scale1"][n], width)
        for ssf in range(ssc):
            for row in rows:
                for n, abits in enumerate(row["abits"]):
                    if abits:
                        put_samples(bits, None, abits, 99, None, list(row["samples"][n][8 * ssf:8 * ssf + 8]))
            if ssf == ssc - 1 or aspf:
                bits.put(dsync, 16)
