#!/usr/bin/env python3
"""Writes the byte-exact MPEG Layer III side-information and bit-reservoir fixtures in tests/fixtures/mpeg-audio/layer3.

Each Layer III frame here carries explicit side information (ISO/IEC 11172-3 2.4.1.7 and
2.4.2.7, ISO/IEC 13818-3 2.4.1.7) and main data that is a valid Huffman coding of all-zero
values: zero scalefactors, then big-value pairs coded as (0, 0), then count1 quadruples coded as
0000. part2_3_length is the exact number of those bits, so every decoder outputs pure silence,
and any disagreement about where a granule's bits start or end makes the output non-silent. The
main data is laid out through the bit reservoir: main_data_begin points back into the data of
earlier frames, and bytes no frame uses are ancillary data.

Manifests extend the ones from make_mpeg_fixtures.py. Per frame:

- "fields": header and side-information fields as the report shows them, by node path.
- "side_info": the raw side-information values, compared with minimp3 by crosscheck_mpeg_fixtures.py.
- "reservoir": bytes left in the bit reservoir before the frame: the free bytes after the
  previous frame's main data, the bytes main_data_begin may point back into. The report's
  "Side Info/Reservoir Fill" field shows them up to what main_data_begin can reach (511 bytes in
  MPEG-1, 255 in MPEG-2 and 2.5).
- "data": the frame's bytes after the side information, split by owner: "Main Data" (this
  frame's own, always present, possibly empty), "Bit Reservoir" (main data of a later frame) and
  "Ancillary Data" (bytes no frame's main data uses).

The reservoir model, which the analyzer must follow: main data runs through the data of
consecutive frames of one stream (same version, layer and sample rate, and free format or not),
skipping headers and side information, and continues across junk and tags between frames; a
stream change starts an empty reservoir. A frame's main data starts main_data_begin bytes before
its own data and is ceil(sum of part2_3_length / 8) bytes long. Where main data starts before the
stream, overlaps the previous frame's main data, reaches back across a gap, or does not fit the
frame, the bytes are kept with the earlier owner and the analyzer reports a finding. So it does
where main_data_begin and the frame's length together exceed the length of a frame at the highest
bitrate (bitrate_index 14) at the stream's sample rate, the decoder buffer ISO/IEC 11172-3 sets.

The Huffman code of the pair (0, 0) for each table is in ZERO_PAIR_CODE (Table B.7). Where the
regions of a granule use different tables, every table of the granule has the same (0, 0) code,
so the region boundaries do not matter. Scalefactor bit counts follow 2.4.2.7 (MPEG-1,
scalefac_compress to slen1 and slen2, and scfsi) and ISO/IEC 13818-3 2.4.3.2 (MPEG-2 and 2.5,
including the intensity stereo right channel).

The script uses only the standard library and is deterministic, so CI reruns it and fails when
the committed files differ.
"""

from units import bits_text, bytes_text
import json
import pathlib
import random
import sys

import ancillary_scan
import make_mpeg_fixtures as mpeg
import stream_stats
from make_mpeg_fixtures import Fixture, Frame, cbr_padding, junk, side_info_size

OUT = pathlib.Path(__file__).resolve().parents[2] / "tests" / "fixtures" / "mpeg-audio" / "layer3"

BLOCK_TYPES = ["Normal", "Start", "Short", "Stop"]
SHORT = 2

ZERO_PAIR_CODE = {0: "", 1: "1", 2: "1", 3: "11", 5: "1", 6: "111", 7: "1", 8: "11", 9: "111", 10: "1", 11: "11",
                  12: "1001", 13: "1", 15: "111"}
ZERO_PAIR_CODE.update({t: "1" for t in range(16, 24)})
ZERO_PAIR_CODE.update({t: "1111" for t in range(24, 32)})
ZERO_QUAD_CODE = ["1", "1111"]  # count1 table A codes 0000 as 1, table B as 1111.

SLEN = [(0, 0), (0, 1), (0, 2), (0, 3), (3, 0), (1, 1), (1, 2), (1, 3), (2, 1), (2, 2), (2, 3), (3, 1), (3, 2), (3, 3), (4, 2), (4, 3)]

# ISO/IEC 13818-3 Table B.? (nr_of_sfb_block): for each scalefactor partition table, the number of
# scalefactors per slen for long, short and mixed blocks.
NR_OF_SFB = [
    [[6, 5, 5, 5], [9, 9, 9, 9], [6, 9, 9, 9]],
    [[6, 5, 7, 3], [9, 9, 12, 6], [6, 9, 12, 6]],
    [[11, 10, 0, 0], [18, 18, 0, 0], [15, 18, 0, 0]],
    [[7, 7, 7, 0], [12, 12, 12, 0], [6, 15, 12, 0]],
    [[6, 6, 6, 3], [12, 9, 9, 6], [6, 12, 9, 6]],
    [[8, 8, 5, 0], [15, 12, 9, 0], [6, 18, 9, 0]],
]


def lsf_slen(scalefac_compress, intensity_right):
    """slen1 to slen4 and the partition table of MPEG-2 and 2.5 scalefactors."""
    sfc = scalefac_compress
    if not intensity_right:
        if sfc < 400:
            return [(sfc >> 4) // 5, (sfc >> 4) % 5, (sfc % 16) >> 2, sfc % 4], 0
        if sfc < 500:
            x = sfc - 400
            return [(x >> 2) // 5, (x >> 2) % 5, x % 4, 0], 1
        x = sfc - 500
        return [x // 3, x % 3, 0, 0], 2
    i = sfc >> 1
    if i < 180:
        return [i // 36, (i % 36) // 6, (i % 36) % 6, 0], 3
    if i < 244:
        x = i - 180
        return [(x % 64) >> 4, (x % 16) >> 2, x % 4, 0], 4
    x = i - 244
    return [x // 3, x % 3, 0, 0], 5


class Bits:
    def __init__(self):
        self.bits = []

    def put(self, value, count):
        self.bits += [(value >> (count - 1 - i)) & 1 for i in range(count)]

    def put_code(self, code, repeat=1):
        self.bits += [int(c) for c in code] * repeat

    def __len__(self):
        return len(self.bits)

    def bytes(self):
        padded = self.bits + [0] * (-len(self.bits) % 8)
        return bytes(int("".join(map(str, padded[i : i + 8])), 2) for i in range(0, len(padded), 8))


class Granule:
    """Side information of one granule and channel, and its zero-valued main data."""

    def __init__(self, big_values=0, global_gain=0, scalefac_compress=0, block_type=0, switched=None, mixed=0,
                 tables=(0, 0, 0), subblock_gain=(0, 0, 0), regions=(0, 0), preflag=0, scalefac_scale=0,
                 count1_table=0, quads=0, part2_3_length=None):
        self.big_values, self.global_gain, self.scalefac_compress = big_values, global_gain, scalefac_compress
        self.block_type = block_type
        self.switched = block_type != 0 if switched is None else switched
        self.mixed, self.subblock_gain, self.regions = mixed, subblock_gain, regions
        self.tables = tuple(tables[:2]) if self.switched else tuple(tables)
        self.preflag, self.scalefac_scale, self.count1_table = preflag, scalefac_scale, count1_table
        self.quads, self.length_override = quads, part2_3_length
        self.part2 = self.data = None  # explicit scalefactor and Huffman bits, where the granule is not zero-valued
        assert big_values * 2 + quads * 4 <= 576 or big_values > 288

    def zero_pair_code(self):
        codes = {ZERO_PAIR_CODE.get(t) for t in self.tables}
        assert len(codes) == 1 or self.big_values == 0, f"tables {self.tables} code (0, 0) differently"
        return codes.pop() if len(codes) == 1 else ""

    def huffman_bits(self):
        bits = Bits()
        if self.big_values:
            bits.put_code(self.zero_pair_code(), self.big_values)
        bits.put_code(ZERO_QUAD_CODE[self.count1_table], self.quads)
        return bits.bits


class Layer3Frame(Frame):
    def __init__(self, granules, main_data_begin=0, private_bits=0, scfsi=(0, 0), **kwargs):
        super().__init__(layer=3, **kwargs)
        self.granules, self.main_data_begin, self.private_bits = granules, main_data_begin, private_bits
        self.scfsi = scfsi
        self.area = bytearray(self.area_length())
        assert len(granules) == self.granule_count() and all(len(g) == self.channels() for g in granules)

    def mpeg1(self):
        return self.version == "1"

    def channels(self):
        return 1 if self.mode == "Mono" else 2

    def granule_count(self):
        return 2 if self.mpeg1() else 1

    def side_info_length(self):
        return side_info_size(self.version, self.mode)

    def area_length(self):
        return self.length() - 4 - (2 if self.protected else 0) - self.side_info_length()

    def part2_bits(self, gr, ch):
        g = self.granules[gr][ch]
        short = g.switched and g.block_type == SHORT
        if self.mpeg1():
            slen1, slen2 = SLEN[g.scalefac_compress]
            if short:
                return (17 if g.mixed else 18) * slen1 + 18 * slen2
            groups = [6 * slen1, 5 * slen1, 5 * slen2, 5 * slen2]
            reused = self.scfsi[ch] if gr == 1 else 0
            return sum(bits for i, bits in enumerate(groups) if not reused >> (3 - i) & 1)
        intensity_right = ch == 1 and self.mode == "Joint stereo" and self.mode_ext & 1
        slen, table = lsf_slen(g.scalefac_compress, intensity_right)
        kind = (2 if g.mixed else 1) if short else 0
        return sum(s * n for s, n in zip(slen, NR_OF_SFB[table][kind]))

    def granule_bits(self, gr, ch):
        g = self.granules[gr][ch]
        if g.data is not None:
            assert len(g.part2) == self.part2_bits(gr, ch), (len(g.part2), self.part2_bits(gr, ch))
            return g.part2 + g.data
        return [0] * self.part2_bits(gr, ch) + self.granules[gr][ch].huffman_bits()

    def part2_3_length(self, gr, ch):
        g = self.granules[gr][ch]
        return len(self.granule_bits(gr, ch)) if g.length_override is None else g.length_override

    def main_data_length(self):
        total = sum(self.part2_3_length(gr, ch) for gr in range(self.granule_count()) for ch in range(self.channels()))
        return (total + 7) // 8

    def main_data(self):
        bits = Bits()
        for gr in range(self.granule_count()):
            for ch in range(self.channels()):
                bits.bits += self.granule_bits(gr, ch)
        return bits.bytes()

    def side_info(self):
        bits = Bits()
        if self.mpeg1():
            bits.put(self.main_data_begin, 9)
            bits.put(self.private_bits, 5 if self.channels() == 1 else 3)
            for ch in range(self.channels()):
                bits.put(self.scfsi[ch], 4)
        else:
            bits.put(self.main_data_begin, 8)
            bits.put(self.private_bits, 1 if self.channels() == 1 else 2)
        for gr in range(self.granule_count()):
            for ch in range(self.channels()):
                g = self.granules[gr][ch]
                bits.put(self.part2_3_length(gr, ch), 12)
                bits.put(g.big_values, 9)
                bits.put(g.global_gain, 8)
                bits.put(g.scalefac_compress, 4 if self.mpeg1() else 9)
                bits.put(1 if g.switched else 0, 1)
                if g.switched:
                    bits.put(g.block_type, 2)
                    bits.put(g.mixed, 1)
                    for table in g.tables:
                        bits.put(table, 5)
                    for gain in g.subblock_gain:
                        bits.put(gain, 3)
                else:
                    for table in g.tables:
                        bits.put(table, 5)
                    bits.put(g.regions[0], 4)
                    bits.put(g.regions[1], 3)
                if self.mpeg1():
                    bits.put(g.preflag, 1)
                bits.put(g.scalefac_scale, 1)
                bits.put(g.count1_table, 1)
        data = bits.bytes()
        assert len(data) == self.side_info_length()
        return data

    def bytes(self):
        header = self.header()
        side_info = self.side_info()
        if not self.protected:
            return header + side_info + bytes(self.area)
        self.crc = mpeg.crc16(header[2:4] + side_info) ^ (0x0001 if self.bad_crc else 0)
        return header + self.crc.to_bytes(2, "big") + side_info + bytes(self.area)

    def is_rejected_by_minimp3(self):
        """minimp3 rejects big_values above 288, block type 0 with window switching, and main data that does not fit."""
        slots = [(gr, ch) for gr in range(self.granule_count()) for ch in range(self.channels())]
        for gr, ch in slots:
            g = self.granules[gr][ch]
            if g.big_values > 288 or (g.switched and g.block_type == 0):
                return True
        return sum(self.part2_3_length(gr, ch) for gr, ch in slots) > (self.area_length() + self.main_data_begin) * 8

    def fields(self):
        fields = super().fields()
        fields["Side Info/Main Data Begin"] = bytes_text(self.main_data_begin)
        fields["Side Info/Private Bits"] = str(self.private_bits)
        if self.mpeg1():
            for ch in range(self.channels()):
                fields[f"Side Info/SCFSI/Channel {ch}"] = format(self.scfsi[ch], "04b")
        for gr in range(self.granule_count()):
            for ch in range(self.channels()):
                g = self.granules[gr][ch]
                path = f"Side Info/Granule {gr}/Channel {ch}/"
                fields[path + "Part 2 and 3 Length"] = bits_text(self.part2_3_length(gr, ch))
                fields[path + "Big Values"] = str(g.big_values)
                fields[path + "Global Gain"] = str(g.global_gain)
                fields[path + "Scalefactor Compress"] = str(g.scalefac_compress)
                fields[path + "Block Type"] = BLOCK_TYPES[g.block_type] if g.switched == (g.block_type != 0) else "Reserved"
                fields[path + "Table Select"] = ", ".join(map(str, g.tables))
                if g.switched:
                    fields[path + "IsMixedBlock"] = "true" if g.mixed else "false"
                    fields[path + "Subblock Gain"] = ", ".join(map(str, g.subblock_gain))
                else:
                    fields[path + "Region 0 Count"] = str(g.regions[0])
                    fields[path + "Region 1 Count"] = str(g.regions[1])
                if self.mpeg1():
                    fields[path + "HasPreflag"] = "true" if g.preflag else "false"
                fields[path + "HasCoarseScalefactors"] = "true" if g.scalefac_scale else "false"
                fields[path + "Count1 Table"] = "AB"[g.count1_table]
        return fields

    def raw_side_info(self):
        """The values minimp3_side_info.c prints for this frame."""
        if self.is_rejected_by_minimp3():
            return {"main_data_begin": -1}
        has_short = any(g.block_type == SHORT for row in self.granules for g in row)
        granules = []
        for gr in range(self.granule_count()):
            for ch in range(self.channels()):
                g = self.granules[gr][ch]
                entry = {
                    "part2_3_length": self.part2_3_length(gr, ch),
                    "big_values": g.big_values,
                    "global_gain": g.global_gain,
                    "scalefac_compress": g.scalefac_compress,
                    "block_type": g.block_type,
                    "scalefac_scale": g.scalefac_scale,
                    "count1_table": g.count1_table,
                    "table_select": list(g.tables),
                }
                if g.switched:
                    entry["mixed_block_flag"] = g.mixed
                    entry["subblock_gain"] = list(g.subblock_gain)
                else:
                    entry["region0_count"], entry["region1_count"] = g.regions
                if self.mpeg1():
                    entry["preflag"] = g.preflag
                    if not has_short and gr == 1:
                        entry["scfsi"] = self.scfsi[ch]
                granules.append(entry)
        return {"main_data_begin": self.main_data_begin, "granules": granules}


# --- Main data layout ---------------------------------------------------------------------------


def pack(frames, ancillary=b"\x00"):
    """Writes each frame's main data main_data_begin bytes before its own data; other bytes are ancillary."""
    stream = bytearray((ancillary * (sum(f.area_length() for f in frames) // len(ancillary) + 1))[: sum(f.area_length() for f in frames)])
    position = 0
    previous_end = 0
    for frame in frames:
        start = position - frame.main_data_begin
        data = frame.main_data()
        end = start + frame.main_data_length()
        if not frame.is_rejected_by_minimp3():
            assert start >= previous_end or start < 0, f"main data of frame {frames.index(frame)} overlaps the previous frame's"
            assert end <= position + frame.area_length(), f"main data of frame {frames.index(frame)} does not fit"
        for i, byte in enumerate(data):
            if 0 <= start + i < position + frame.area_length():
                stream[start + i] = byte
        previous_end = max(previous_end, min(end, position + frame.area_length()))
        position += frame.area_length()
    position = 0
    for frame in frames:
        frame.area[:] = stream[position : position + frame.area_length()]
        position += frame.area_length()
    return frames


# --- Expectations -------------------------------------------------------------------------------


def is_header(frame):
    """Whether the frame holds a Xing, Info or VBRI header: a frame without main data that keeps its
    place in the reservoir, as minimp3 and mp3guessenc keep it, and has no ancillary segment."""
    return getattr(frame, "is_header", False)


def area_length(frame):
    if is_header(frame):
        return frame.length() - 4 - (2 if frame.protected else 0) - side_info_size(frame.version, frame.mode)
    return frame.area_length()


def area(frame):
    return frame.bytes()[frame.length() - area_length(frame):] if is_header(frame) else frame.area


def main_data_begin(frame):
    return 0 if is_header(frame) else frame.main_data_begin


def main_data_length(frame):
    return 0 if is_header(frame) else frame.main_data_length()


class Layer3Fixture(Fixture):
    out = OUT

    def __init__(self, name, description, crosscheck=True, silent=True, guessenc=True):
        super().__init__(name, ".mp3", description, crosscheck)
        self.silent, self.guessenc = silent, guessenc
        self.layer3 = []
        self.extra = {}

    def finding(self, code, contains):
        # The analyzer reports each kind once per file, pointing at the first case.
        if all(existing["code"] != code for existing in self.findings):
            super().finding(code, contains)
        return self

    def add_frames(self, frames, truncate_last=None):
        start = len(self.frames)
        super().add_frames(frames, truncate_last)
        for frame, entry in zip(frames, self.frames[start:]):
            self.layer3.append((frame, entry))
        return self

    def model(self):
        """What the analyzer reports for main data, reservoir and ancillary bytes (see the module docstring)."""
        chains, chain = [], []
        for frame, entry in self.layer3:
            if chain and not same_stream(chain[-1][0], frame):
                chains.append(chain)
                chain = []
            chain.append((frame, entry))
        if chain:
            chains.append(chain)

        for chain in chains:
            # Positions in the chain's main-data stream: frame data only, without headers, side
            # information and anything between frames.
            starts, position = [], 0
            for frame, _ in chain:
                starts.append(position)
                position += area_length(frame)
            owner = [None] * position
            previous_end = 0
            ancillary_after = []
            for k, (frame, entry) in enumerate(chain):
                area_start, area_end = starts[k], starts[k] + area_length(frame)
                begin = area_start - main_data_begin(frame)
                end = begin + main_data_length(frame)
                if not is_header(frame):
                    entry["reservoir"] = area_start - previous_end
                    reach = 511 if frame.mpeg1() else 255
                    entry["fields"]["Side Info/Reservoir Fill"] = bytes_text(min(entry['reservoir'], reach))
                    entry["side_info"] = frame.raw_side_info()
                    if begin < 0:
                        self.finding("mpeg-audio.main-data-before-stream", f"0x{entry['offset']:X}")
                    elif frame.main_data_begin > entry["reservoir"]:
                        self.finding("mpeg-audio.main-data-overlap", f"0x{entry['offset']:X}")
                    elif begin < area_start and any(is_header(f) and begin < starts[j] + area_length(f) for j, (f, _) in enumerate(chain[:k])):
                        self.finding("mpeg-audio.main-data-in-vbr-header-frame", f"0x{entry['offset']:X}")
                    elif begin < area_start and crosses_gap(chain, starts, begin, k):
                        self.finding("mpeg-audio.reservoir-across-gap", f"0x{entry['offset']:X}")
                    if frame.mpeg1() and 0 < frame.main_data_begin and frame.main_data_begin + frame.length() > iso_buffer(frame):
                        self.finding("mpeg-audio.main-data-begin-exceeds-buffer", f"0x{entry['offset']:X}")
                if end > area_end:
                    self.finding("mpeg-audio.main-data-overflow", f"0x{entry['offset']:X}")
                for p in range(max(begin, previous_end, 0), min(end, area_end)):
                    owner[p] = k
                if k:
                    ancillary_after.append(max(begin, 0) - previous_end if begin > previous_end else 0)
                previous_end = max(previous_end, min(end, area_end))
                entry["main_data_length"] = main_data_length(frame)
            ancillary_after.append(position - previous_end)

            for k, (frame, entry) in enumerate(chain):
                file_start = entry["offset"] + entry["length"] - area_length(frame)
                if is_header(frame):
                    # After its header, the frame's bytes are unused or main data of later frames.
                    tag_end = frame.tag_end - (entry["length"] - area_length(frame))
                    for p in range(starts[k] + tag_end, starts[k] + area_length(frame)):
                        if owner[p] is not None:
                            name, value = "Bit Reservoir", f"of the main data of the frame at 0x{chain[owner[p]][1]['offset']:X}"
                        else:
                            name, value = "Unused", ""
                        length = 1
                        while p + length < starts[k] + area_length(frame) and owner[p + length] == owner[p]:
                            length += 1
                        if name not in entry["fields"]:
                            entry["fields"][name] = f"{length} bytes {value}".strip()
                    continue
                own = sum(1 for p in range(starts[k], starts[k] + frame.area_length()) if owner[p] == k)
                earlier = sum(1 for p in range(starts[k]) if owner[p] == k)
                value = bytes_text(frame.main_data_length()) + (f", {earlier} of them in earlier frames" if earlier else "")
                runs = []
                for p in range(starts[k], starts[k] + frame.area_length()):
                    o = owner[p]
                    name = "Ancillary Data" if o is None else "Main Data" if o == k else "Bit Reservoir"
                    if runs and runs[-1]["name"] == name and runs[-1]["owner"] == o:
                        runs[-1]["length"] += 1
                    else:
                        runs.append({"name": name, "offset": file_start + p - starts[k], "length": 1, "owner": o})
                if not any(r["name"] == "Main Data" for r in runs):
                    runs.insert(0, {"name": "Main Data", "offset": file_start, "length": 0, "owner": k})
                for run in runs:
                    o = run.pop("owner")
                    if run["name"] == "Main Data":
                        run["value"] = value
                    elif run["name"] == "Bit Reservoir":
                        run["value"] = f"{run['length']} bytes of the main data of the frame at 0x{chain[o][1]['offset']:X}"
                    else:
                        run["value"] = bytes_text(run['length'])
                entry["data"] = runs
                assert own == next(r for r in runs if r["name"] == "Main Data")["length"]
            for (frame, entry), anc in zip(chain, ancillary_after):
                entry["ancillary_after"] = anc

    def guessenc_summary(self):
        """The statistics mp3guessenc 0.27.6 prints, computed from the frames."""
        blocks = {"long": 0, "switch": 0, "short": 0, "mixed": 0}
        modes = {}
        gains = {}
        for frame, entry in self.layer3:
            if is_header(frame):
                continue
            ext = frame.mode_ext if frame.mode == "Joint stereo" else None
            modes[str(ext)] = modes.get(str(ext), 0) + 1
            for row in frame.granules:
                for ch, g in enumerate(row):
                    kind = "long" if not g.switched else ("mixed" if g.mixed else "short") if g.block_type == SHORT else "switch"
                    blocks[kind] += 1
                    gains.setdefault(ch, []).append(g.global_gain)
        ancillary = [entry["ancillary_after"] for _, entry in self.layer3 if entry["ancillary_after"] > 0]
        return {
            "blocks": blocks,
            "mode_extensions": modes,
            "global_gain": {str(ch): [min(v), max(v)] for ch, v in gains.items()},
            "max_main_data_begin": max(main_data_begin(frame) for frame, _ in self.layer3),
            "ancillary": [sum(ancillary), min(ancillary), max(ancillary)] if ancillary else [0, 0, 0],
            "scalefac_scale_used": any(g.scalefac_scale for f, _ in self.layer3 if not is_header(f) for row in f.granules for g in row),
            "scfsi_used": any(f.mpeg1() and any(f.scfsi) for f, _ in self.layer3 if not is_header(f)),
        }

    def segments(self):
        """Each frame's ancillary segment (ancillary_scan.py), by frame offset: from the end of its
        main data to the start of the next frame's, or None where that is not defined. A truncated
        frame or a stream change ends the stream, so the frame before it keeps the rest of its data."""
        result = {}
        stream, previous, previous_end, key = bytearray(), None, None, None
        for frame, entry in self.layer3 + [(None, None)]:
            if frame is None or entry.get("truncated") or key != stream_key(frame):
                if previous is not None:
                    result[previous] = None if previous_end is None else bytes(stream[previous_end:])
                stream, previous, previous_end, key = bytearray(), None, None, None
                if frame is None or entry.get("truncated"):
                    continue
                key = stream_key(frame)
            start = len(stream)
            stream += area(frame)
            if is_header(frame):
                continue
            begin = start - frame.main_data_begin
            end = begin + frame.main_data_length()
            if previous is not None:
                fits = previous_end is not None and 0 <= begin and previous_end <= begin
                result[previous] = bytes(stream[previous_end:begin]) if fits else None
            previous = entry["offset"]
            previous_end = end if begin >= 0 and end <= len(stream) else None
        return result

    def ancillary(self):
        """Adds what each stream's ancillary data holds (ancillary_scan.py) and its findings. A region
        that holds several streams gets each one's Enhancement and Original File Length nodes, the
        later ones as "Enhancement[1]" and so on."""
        segments = self.segments()
        for region in self.regions:
            if region["name"] != "MPEG Audio":
                continue
            inside = [(frame, entry) for frame, entry in self.layer3
                      if region["offset"] <= entry["offset"] < region["offset"] + region["length"] and entry["offset"] in segments]
            fields = {}
            counts = {"Enhancement": 0, "Original File Length": 0}
            for group in streams_of(inside):
                first = group[0][0]
                version = mpeg.VERSION_NAMES[first.version]
                mono = next((f.mode == "Mono" for f, entry in group if not is_header(f)), False)
                enhancement, total, block = ancillary_scan.scan([segments[entry["offset"]] for _, entry in group], version, first.rate, mono)
                offsets = {entry["offset"] for _, entry in group}
                audio = [frame for frame, entry in self.layer3
                         if entry["offset"] in offsets and not entry.get("truncated") and not is_header(frame)]
                ticks = sum(stream_stats.samples_per_frame(mpeg.VERSION_NAMES[f.version], "III") * (stream_stats.CLOCK // f.rate) for f in audio)

                def label(name):
                    index = counts[name]
                    counts[name] += 1
                    return name if index == 0 else f"{name}[{index}]"

                if enhancement:
                    name = label("Enhancement")
                    fields[name] = enhancement
                    fields[f"{name}/Ancillary Data"] = bytes_text(total)
                    fields[f"{name}/Data Rate"] = stream_stats.kbps_tenths_text(total * 8, ticks)
                    code = "mpeg-audio.mp3pro" if enhancement == ancillary_scan.MP3PRO else "mpeg-audio.mp3-surround"
                    self.finding(code, f"{total} bytes")
                if block:
                    delay, length, kind = block
                    rate = first.rate * (2 if kind == ancillary_scan.MP3PRO_OFL else 1)
                    name = label("Original File Length")
                    fields[name] = f"{length} samples"
                    fields[f"{name}/Delay"] = f"{delay} samples"
                    fields[f"{name}/Original Length"] = f"{length} samples"
                    fields[f"{name}/Sample Rate"] = f"{rate} Hz"
                    fields[f"{name}/Duration"] = stream_stats.duration_text(length * (stream_stats.CLOCK // rate))
                    samples = sum(stream_stats.samples_per_frame(mpeg.VERSION_NAMES[f.version], "III") for f in audio) * (rate // first.rate)
                    if delay + length > samples:
                        self.finding("mpeg-audio.ofl-exceeds-stream", f"{delay + length} samples")
            if fields:
                region["ancillary"] = fields

    def manifest(self):
        self.model()
        self.ancillary()
        manifest = super().manifest()
        manifest["silent"] = self.silent
        if self.guessenc:
            manifest["mp3guessenc"] = self.guessenc_summary()
        for entry in manifest["frames"]:
            entry.pop("ancillary_after", None)
        manifest.update(self.extra)
        return manifest


def stream_key(frame):
    """The analyzer's stream identity (IsSameStream) among Layer III frames."""
    return frame.version, frame.rate, frame.bitrate is None


def streams_of(frames):
    """The runs of consecutive (frame, entry) pairs of one stream."""
    groups = []
    for pair in frames:
        if groups and stream_key(groups[-1][0][0]) == stream_key(pair[0]):
            groups[-1].append(pair)
        else:
            groups.append([pair])
    return groups


def same_stream(a, b):
    return stream_key(a) == stream_key(b)


def iso_buffer(frame):
    """The length of a frame at bitrate_index 14 (320 kbps in MPEG-1, 160 kbps in MPEG-2 and 2.5) at
    the frame's sample rate, without padding. Only MPEG-1 frames are checked against it."""
    return mpeg.frame_length(frame.version, 3, 320 if frame.mpeg1() else 160, frame.rate, 0)


def crosses_gap(chain, starts, begin, k):
    """Whether main data starting at stream position begin reaches into a frame before a gap."""
    for j in range(k, 0, -1):
        previous, current = chain[j - 1][1], chain[j][1]
        if previous["offset"] + previous["length"] != current["offset"]:
            return True
        if starts[j - 1] <= begin:
            return False
    return False


FIXTURES = []


def fixture(func):
    FIXTURES.append(func)
    return func


def frames_with_padding(specs, bitrate, rate, **kwargs):
    padding = cbr_padding(len(specs), bitrate, rate)
    return [Layer3Frame(bitrate=bitrate, rate=rate, padding=p, **dict(kwargs, **spec)) for spec, p in zip(specs, padding)]


def fill(slots, total_bits):
    """Zero-valued granules for the given number of slots whose bits add up to total_bits."""
    granules, left = [], total_bits
    for i in range(slots):
        share = left // (slots - i)
        big_values = min(288, share // 4)
        quads = min((576 - 2 * big_values) // 4, share - 4 * big_values)
        granules.append(Granule(big_values=big_values, tables=(24, 25, 31), quads=quads, global_gain=150 + i, regions=(7, 7)))
        left -= 4 * big_values + quads
    assert left == 0, f"{total_bits} bits do not fit {slots} granules"
    return granules


def stereo_granules(bits_per_frame, granule_count=2, channels=2):
    flat = fill(granule_count * channels, bits_per_frame)
    return [flat[i * channels : (i + 1) * channels] for i in range(granule_count)]


# --- Side information -----------------------------------------------------------------------------


@fixture
def long_blocks():
    f = Layer3Fixture(
        "side-info-long-blocks",
        "MPEG-1 Layer III stereo, long blocks only: every side-information field with values away from zero, scfsi in "
        "both channels, private bits, and no bit reservoir (main_data_begin 0).",
    )
    specs = [
        dict(private_bits=0b101, scfsi=(0b1010, 0b0001), granules=[
            [Granule(big_values=100, global_gain=0, scalefac_compress=5, tables=(1, 5, 7), regions=(0, 0), quads=50),
             Granule(big_values=50, global_gain=255, tables=(3, 8, 11), regions=(15, 7), quads=30, count1_table=1, preflag=1)],
            [Granule(big_values=20, global_gain=128, scalefac_compress=12, tables=(6, 9, 15), regions=(7, 3), quads=10, scalefac_scale=1),
             Granule(big_values=288, global_gain=77, scalefac_compress=15, tables=(16, 20, 23), regions=(3, 1))],
        ]),
        dict(private_bits=0b010, scfsi=(0b1111, 0b0110), granules=[
            [Granule(big_values=200, global_gain=90, tables=(0, 0, 0), regions=(5, 2), quads=40),
             Granule(big_values=10, global_gain=91, scalefac_compress=9, tables=(24, 27, 31), regions=(9, 4), quads=100, count1_table=1)],
            [Granule(big_values=5, global_gain=92, scalefac_compress=9, tables=(12, 12, 12), regions=(2, 6), quads=12, preflag=1, scalefac_scale=1),
             Granule(big_values=0, global_gain=93, scalefac_compress=1, tables=(13, 2, 10), regions=(11, 5), quads=144)],
        ]),
        dict(granules=[
            [Granule(), Granule()],
            [Granule(), Granule(global_gain=210, quads=1)],
        ]),
        dict(private_bits=0b111, scfsi=(0b0101, 0b1000), granules=[
            [Granule(big_values=143, global_gain=140, scalefac_compress=4, tables=(5, 1, 17), regions=(4, 2), quads=1),
             Granule(big_values=143, global_gain=141, scalefac_compress=7, tables=(5, 1, 17), regions=(4, 2), quads=1)],
            [Granule(big_values=143, global_gain=142, scalefac_compress=4, tables=(5, 1, 17), regions=(4, 2), quads=1),
             Granule(big_values=143, global_gain=143, scalefac_compress=7, tables=(5, 1, 17), regions=(4, 2), quads=1)],
        ]),
    ]
    return f.add_frames(pack(frames_with_padding(specs, 128, 44100, mode="Stereo")))


@fixture
def mono_long_blocks():
    f = Layer3Fixture(
        "side-info-mono",
        "MPEG-1 Layer III mono at 48000 Hz: 17 bytes of side information, five private bits, one channel per granule.",
    )
    specs = [
        dict(private_bits=0b10101, scfsi=(0b1001,), granules=[
            [Granule(big_values=60, global_gain=170, scalefac_compress=14, tables=(7, 10, 13), regions=(6, 3), quads=20)],
            [Granule(big_values=60, global_gain=171, scalefac_compress=14, tables=(7, 10, 13), regions=(6, 3), quads=20, preflag=1)],
        ]),
        dict(private_bits=0b01010, scfsi=(0b0000,), granules=[
            [Granule(big_values=1, global_gain=1, tables=(9, 9, 9), quads=0, count1_table=1)],
            [Granule(big_values=0, global_gain=2, quads=143, count1_table=1, scalefac_scale=1)],
        ]),
        dict(granules=[[Granule(global_gain=210)], [Granule(global_gain=210)]]),
    ]
    return f.add_frames(pack(frames_with_padding(specs, 64, 48000, mode="Mono")))


@fixture
def block_types():
    f = Layer3Fixture(
        "side-info-block-types",
        "MPEG-1 Layer III joint stereo with CRC: start, short, mixed and stop blocks next to normal ones, subblock "
        "gains, and scfsi only on channels without short blocks. Frames with mid/side stereo give both channels the same "
        "block type; the others mix block types (libmad rejects both otherwise). The CRC covers the side "
        "information.",
    )
    specs = [
        dict(mode_ext=2, scfsi=(0b0011, 0b1100), granules=[
            [Granule(big_values=30, global_gain=160, scalefac_compress=3, tables=(1, 2, 5), regions=(3, 3), quads=10),
             Granule(big_values=30, global_gain=161, scalefac_compress=3, tables=(1, 2, 5), regions=(3, 3), quads=10)],
            [Granule(big_values=40, global_gain=162, scalefac_compress=6, block_type=1, tables=(7, 10), subblock_gain=(1, 2, 3), quads=5),
             Granule(big_values=40, global_gain=163, scalefac_compress=6, block_type=1, tables=(7, 10), subblock_gain=(0, 0, 7), quads=5)],
        ]),
        dict(mode_ext=0, scfsi=(0b0000, 0b0000), granules=[
            [Granule(big_values=50, global_gain=164, scalefac_compress=10, block_type=2, tables=(13, 16), subblock_gain=(7, 0, 5), quads=3),
             Granule(big_values=50, global_gain=165, scalefac_compress=10, block_type=2, mixed=1, tables=(13, 16), subblock_gain=(2, 2, 2), quads=3)],
            [Granule(big_values=60, global_gain=166, scalefac_compress=13, block_type=2, tables=(3, 11), subblock_gain=(4, 5, 6), quads=2, scalefac_scale=1),
             Granule(big_values=60, global_gain=167, scalefac_compress=13, block_type=3, tables=(3, 11), subblock_gain=(0, 1, 0), quads=2)],
        ]),
        dict(mode_ext=0, scfsi=(0b0101, 0b0000), granules=[
            [Granule(big_values=70, global_gain=168, scalefac_compress=8, block_type=3, tables=(6, 15), quads=0, preflag=1),
             Granule(big_values=70, global_gain=169, scalefac_compress=8, block_type=2, mixed=1, tables=(6, 15), subblock_gain=(3, 3, 3), quads=0)],
            [Granule(big_values=10, global_gain=170, scalefac_compress=2, tables=(15, 9, 6), regions=(1, 1), quads=0),
             Granule(big_values=10, global_gain=171, scalefac_compress=2, block_type=3, tables=(9, 6), quads=0, count1_table=1)],
        ]),
        dict(mode_ext=2, granules=[
            [Granule(global_gain=172), Granule(global_gain=173)],
            [Granule(global_gain=174), Granule(global_gain=175)],
        ]),
    ]
    return f.add_frames(pack(frames_with_padding(specs, 160, 44100, mode="Joint stereo", protected=True)))


@fixture
def mpeg2_intensity():
    f = Layer3Fixture(
        "side-info-mpeg2-intensity",
        "MPEG-2 Layer III joint stereo at 22050 Hz with mid/side and intensity stereo: 9-bit scalefac_compress values from "
        "each scalefactor partition table, including the intensity stereo right channel, one granule per frame, and "
        "two private bits.",
    )
    pairs = [(0, 0), (123, 100), (399, 359), (400, 360), (455, 487), (499, 488), (500, 511), (511, 2)]
    specs = []
    for i, (left, right) in enumerate(pairs):
        block = [0, 0, 1, 2, 2, 3, 0, 0][i]
        mixed = 1 if i == 4 else 0
        specs.append(dict(mode_ext=3, private_bits=i % 4, granules=[[
            Granule(big_values=40 + i, global_gain=150 + i, scalefac_compress=left, block_type=block, mixed=mixed,
                    tables=(2, 5, 7), regions=(i, 7 - i), subblock_gain=(i % 8, 0, 1), quads=8),
            Granule(big_values=20 + i, global_gain=140 + i, scalefac_compress=right, block_type=block, mixed=mixed,
                    tables=(11, 8, 3), regions=(7 - i, i), subblock_gain=(0, i % 8, 2), quads=4, count1_table=i % 2),
        ]]))
    f.finding("mpeg-audio.mixed-block-region-boundary", "mixed block")
    return f.add_frames(pack(frames_with_padding(specs, 64, 22050, version="2", mode="Joint stereo")))


@fixture
def mpeg25_mono():
    f = Layer3Fixture(
        "side-info-mpeg25-mono",
        "MPEG-2.5 Layer III mono at 8000 Hz: 9 bytes of side information, one private bit, short and mixed blocks.",
    )
    specs = []
    for i, (block, mixed) in enumerate([(0, 0), (1, 0), (2, 0), (2, 1), (3, 0), (0, 0)]):
        specs.append(dict(private_bits=i % 2, granules=[[
            Granule(big_values=30 + i, global_gain=180 + i, scalefac_compress=[0, 37, 222, 405, 503, 12][i], block_type=block,
                    mixed=mixed, tables=(16, 18, 21), regions=(3, 4), subblock_gain=(i, 7 - i, 1), quads=6, scalefac_scale=i % 2),
        ]]))
    f.finding("mpeg-audio.mixed-block-region-boundary", "mixed block")
    return f.add_frames(pack(frames_with_padding(specs, 16, 8000, version="2.5", mode="Mono")))


@fixture
def invalid_side_info():
    f = Layer3Fixture(
        "side-info-invalid",
        "MPEG-1 Layer III joint stereo with six broken frames between valid ones: big_values 300 (above 288), window "
        "switching with the reserved block type 0, the Huffman tables 4 and 14 that do not exist, scalefactors "
        "longer than part2_3_length, and two that libmad rejects: scfsi on a channel with short blocks, and mid/side "
        "stereo with different block types in the two channels. Frames stay frames; each problem is reported once.",
        crosscheck=False,
        silent=False,
        guessenc=False,
    )
    ok = lambda gain: [[Granule(global_gain=gain), Granule(global_gain=gain)], [Granule(global_gain=gain), Granule(global_gain=gain)]]
    specs = [
        dict(granules=ok(100)),
        dict(granules=[[Granule(big_values=300, global_gain=101), Granule(global_gain=101)], [Granule(), Granule()]]),
        dict(granules=ok(102)),
        dict(granules=[[Granule(global_gain=103, switched=True, block_type=0, tables=(1, 1)), Granule()], [Granule(), Granule()]]),
        dict(granules=ok(104)),
        dict(granules=[[Granule(global_gain=105, tables=(4, 0, 14)), Granule()], [Granule(), Granule()]]),
        dict(granules=[[Granule(global_gain=106, scalefac_compress=15, part2_3_length=50), Granule()], [Granule(), Granule()]]),
        dict(granules=ok(107)),
        dict(scfsi=(0b1010, 0), granules=[[Granule(global_gain=108), Granule()], [Granule(block_type=2), Granule()]]),
        dict(granules=ok(109)),
        dict(mode_ext=2, granules=[[Granule(global_gain=110, block_type=1), Granule(global_gain=110)], [Granule(), Granule()]]),
        dict(granules=ok(111)),
    ]
    f.add_frames(pack(frames_with_padding(specs, 128, 44100, mode="Joint stereo")))
    # The two frames whose coded data the parser cannot read: the Huffman tables that do not exist and the scalefactors longer than part2_3_length.
    for index in (5, 6):
        f.frames[index]["unreadable"] = True
    f.finding("mpeg-audio.big-values-too-large", "300")
    f.finding("mpeg-audio.block-type-reserved", "block type 0")
    f.finding("mpeg-audio.huffman-table-undefined", "table")
    f.finding("mpeg-audio.scalefactors-exceed-granule", "scalefactor")
    f.finding("mpeg-audio.scfsi-with-short-blocks", "scfsi")
    f.finding("mpeg-audio.stereo-block-types-differ", "block type")
    return f


# --- Bit reservoir ----------------------------------------------------------------------------------


def reservoir_chain(lengths_and_begins, bitrate=128, rate=44100, mode="Joint stereo", version="1", ancillary=b"Ancillary data. "):
    """Frames whose main data has the given lengths in bytes and main_data_begin values."""
    channels = 1 if mode == "Mono" else 2
    granule_count = 2 if version == "1" else 1
    specs = []
    for length, begin in lengths_and_begins:
        bits = length * 8 - (3 if length else 0)
        specs.append(dict(main_data_begin=begin, granules=stereo_granules(bits, granule_count, channels)))
    return pack(frames_with_padding(specs, bitrate, rate, version=version, mode=mode), ancillary)


CHAIN = [
    (100, 0),    # leaves 281 bytes
    (300, 200),  # 200 from the reservoir, 100 in its own data
    (560, 282),  # takes the whole reservoir and 278 bytes of its own data
    (50, 0),     # the 104 bytes left in frame 2 become ancillary data
    (20, 300),   # all of its main data lies in frame 3
    (10, 500),   # so does this one, after ancillary data of frame 4
    (560, 511),  # the largest main_data_begin MPEG-1 allows
    (382, 0),    # fills its own data exactly
    (0, 0),      # no main data at all
    (300, 381),
    (200, 81),
    (40, 0),     # the rest of the last frame is ancillary data
]


@fixture
def reservoir():
    f = Layer3Fixture(
        "reservoir-chain",
        "MPEG-1 Layer III frames whose main data runs through the bit reservoir: main data split across frames, frames "
        "whose main data lies entirely in an earlier frame, two frames' main data inside one frame, the largest "
        "main_data_begin (511), a frame with no main data, and text as ancillary data.",
    )
    return f.add_frames(reservoir_chain(CHAIN))


@fixture
def reservoir_mpeg2():
    f = Layer3Fixture(
        "reservoir-mpeg2-max",
        "MPEG-2 Layer III mono at 22050 Hz: frames without main data whose main_data_begin points back keep their "
        "data in the reservoir, then main_data_begin reaches its MPEG-2 maximum of 255.",
    )
    # An empty frame with main_data_begin 0 would give up the reservoir before it, so they point back.
    chain = [(0, 0), (0, 91), (0, 182), (140, 255), (30, 0), (60, 61), (20, 0)]
    return f.add_frames(reservoir_chain(chain, bitrate=32, rate=22050, mode="Mono", version="2"))


@fixture
def reservoir_cut():
    f = Layer3Fixture(
        "reservoir-cut-start",
        "The reservoir chain without its first two frames, as when a file is cut: the first frame's main data begins "
        "before the stream, so decoders lose it, and the frames after it are fine.",
        silent=False,
        guessenc=False,
    )
    return f.add_frames(reservoir_chain(CHAIN)[2:])


@fixture
def reservoir_splice():
    f = Layer3Fixture(
        "reservoir-splice",
        "The reservoir chain with frames 4 and 5 cut out: frame 6 points back 511 bytes, past the 332 free bytes "
        "after frame 3, into the main data of frames 2 and 3. Frames are missing, which nothing but the reservoir "
        "shows.",
        silent=False,
        guessenc=False,
    )
    frames = reservoir_chain(CHAIN)
    return f.add_frames(frames[:4] + frames[6:])


@fixture
def reservoir_gap():
    f = Layer3Fixture(
        "reservoir-across-gap",
        "The reservoir chain with 40 bytes of junk between frames 3 and 4: frame 4's main data lies in frame 3, "
        "across the junk. ffmpeg keeps the reservoir across the gap; libmad skips the two frames that reach back, and minimp3, which does not decode the four frames before the junk, starts after it with an empty reservoir. Four frames come "
        "first, because two frames before junk are not a chain.",
        crosscheck=False,
        silent=False,
        guessenc=False,
    )
    frames = reservoir_chain(CHAIN)
    f.add_frames(frames[:4])
    f.gap(junk(40, 61))
    f.add_frames(frames[4:])
    return f.finding("mpeg-audio.sync-lost", "40 bytes")


@fixture
def reservoir_stream_change():
    f = Layer3Fixture(
        "reservoir-stream-change",
        "Four frames at 44100 Hz, then frames at 48000 Hz whose first main_data_begin is 120: a new stream starts with "
        "an empty reservoir, so that main data begins before the stream.",
        silent=False,
        guessenc=False,
    )
    f.add_frames(reservoir_chain([(100, 0), (200, 0), (300, 100), (50, 0)]))
    second = reservoir_chain([(0, 0), (200, 0), (300, 120), (100, 50), (60, 0)], rate=48000)
    f.add_frames(second[2:])
    return f.finding("mpeg-audio.stream-changed", "48000 Hz")


@fixture
def reservoir_before_stream_later():
    f = Layer3Fixture(
        "reservoir-before-stream-later",
        "MPEG-1 Layer III stereo whose first frame starts its own main data at main_data_begin 0, and whose second "
        "frame's main_data_begin of 500 reaches back past the start of the stream, so its main data lies entirely "
        "before the file: it begins before the stream, as for a first frame, and overlaps nothing.",
        silent=False,
        guessenc=False,
    )
    return f.add_frames(reservoir_chain([(100, 0), (50, 500), (100, 0), (100, 0)]))


@fixture
def reservoir_free_to_fixed():
    f = Layer3Fixture(
        "reservoir-free-to-fixed",
        "Five free-format MPEG-1 Layer III frames of 400 bytes at 44100 Hz, then 128 kbps frames at the same version "
        "and rate whose first main_data_begin is 100. Leaving free format is a stream change, so the reservoir starts "
        "empty and that main data begins before the stream.",
        crosscheck=False,
        silent=False,
        guessenc=False,
    )
    free = [Layer3Frame(bitrate=None, free_length=400, rate=44100, mode="Joint stereo", main_data_begin=0,
                        granules=stereo_granules(50 * 8 - 3)) for _ in range(5)]
    fixed = reservoir_chain([(50, 100), (50, 0), (50, 0), (50, 0)], ancillary=b"\x00")
    pack(free)
    f.add_frames(free + fixed)
    f.finding("mpeg-audio.free-format", "400 bytes")
    return f.finding("mpeg-audio.stream-changed", "free format to MPEG-1 Layer III, 44100 Hz")


@fixture
def reservoir_iso_buffer():
    f = Layer3Fixture(
        "reservoir-iso-buffer",
        "MPEG-1 Layer III stereo at 48000 Hz, where a frame at 320 kbps, the highest bitrate, is 960 bytes long: the "
        "decoder buffer ISO/IEC 11172-3 sets. Frames at 256 kbps (768 bytes) may reach back 192 bytes; the second "
        "frame does, the third reaches back 250, and a 320 kbps frame reaches back 10 where ISO allows none. Encspect's "
        "LAME test files show such frames, in CBR streams too, in releases from 3.20 to 4.0, and decoders accept them.",
    )
    specs = [(256, 100, 0), (256, 300, 192), (256, 300, 250), (320, 100, 10), (256, 100, 0)]
    frames = [Layer3Frame(bitrate=bitrate, rate=48000, mode="Joint stereo", main_data_begin=begin,
                          granules=stereo_granules(length * 8 - 3)) for bitrate, length, begin in specs]
    f.add_frames(pack(frames, b"Ancillary data. "))
    return f


@fixture
def reservoir_iso_buffer_mpeg2():
    f = Layer3Fixture(
        "reservoir-iso-buffer-mpeg2",
        "MPEG-2 Layer III joint stereo at 22050 Hz and 128 kbps whose third frame reaches back 200 bytes, more than "
        "LAME's --strictly-enforce-ISO allows (a 160 kbps frame, 522 bytes). ISO/IEC 11172-3's buffer rule is only "
        "checked for MPEG-1, since its reading for ISO/IEC 13818-3 could not be confirmed, so there is no finding.",
    )
    return f.add_frames(reservoir_chain([(100, 0), (150, 100), (200, 200), (50, 0), (60, 0)], bitrate=128, rate=22050,
                                        version="2"))


@fixture
def main_data_overflow():
    f = Layer3Fixture(
        "main-data-overflow",
        "MPEG-1 Layer III stereo where the third frame declares more main data (part2_3_length) than the reservoir "
        "and its own data hold.",
        silent=False,
        guessenc=False,
    )
    frames = reservoir_chain([(100, 0), (300, 0), (40, 0), (100, 0), (60, 0)])
    frames[2].granules[0][0].length_override = 4000
    frames[2].granules[1][1].length_override = 4000
    for frame in frames:
        frame.area[:] = bytes(len(frame.area))
    return f.add_frames(pack(frames))


@fixture
def lone_frame_invalid_side_info():
    f = Layer3Fixture(
        "lone-frame-invalid-side-info",
        "Junk, then a single MPEG-1 Layer III frame that ends exactly at the end of the file and whose side "
        "information gives 300 big_values pairs, more than 288. Without a chain to follow, a frame only counts where "
        "its side information is valid, so no MPEG audio is recognized.",
        crosscheck=False,
        silent=False,
        guessenc=False,
    )
    frame = Layer3Frame(bitrate=128, rate=44100, mode="Joint stereo",
                        granules=[[Granule(big_values=300), Granule()], [Granule(), Granule()]])
    f.data += junk(400, 71) + frame.bytes()
    f.regions.append({"name": "Data", "offset": 0, "length": len(f.data)})
    return f.finding("format.unrecognized", "No format parser")


@fixture
def free_format_no_main_data():
    f = Layer3Fixture(
        "free-format-no-main-data",
        "Free-format MPEG-1 Layer III stereo frames of 36 bytes, the header and side information and nothing else, "
        "with 37-byte frames in between: the frames without data hold no bytes of the bit reservoir, which still "
        "runs through the others. libmad rejects frames this short (\"bad frame length\"), so only minimp3 and "
        "mpg123 read them.",
        crosscheck="mpg123",
        silent=False,
    )
    frames = []
    for i in range(12):
        frames.append(Layer3Frame(bitrate=None, free_length=36, padding=i % 3 == 2, rate=44100, mode="Stereo",
                                  granules=[[Granule(global_gain=i), Granule()], [Granule(), Granule()]]))
    f.add_frames(pack(frames, b"\x00"))
    return f.finding("mpeg-audio.free-format", "36 bytes")


@fixture
def ancillary_streams_apart():
    f = Layer3Fixture(
        "ancillary-streams-apart",
        "Five MPEG-2 Layer III frames at 22050 Hz and then five MPEG-1 frames at 44100 Hz, every ancillary segment "
        "starting 0xFF 0xFF. Each stream has fewer than the eight segments that detection needs, so neither is mp3PRO, "
        "though together they have ten.",
        silent=False,
        guessenc=False,
    )
    f.add_frames(enhanced_chain([b"\xff\xff"] * 5, **MP3PRO) + enhanced_chain([b"\xff\xff"] * 5, **SURROUND))
    return f.finding("mpeg-audio.stream-changed", "44100 Hz")


@fixture
def mp3pro_then_mpeg1():
    f = Layer3Fixture(
        "mp3pro-then-mpeg1",
        "Twelve MPEG-2 frames at 22050 Hz with the mp3PRO signature, then six MPEG-1 frames at 44100 Hz whose ancillary "
        "segments start 0x00 0x00. The signature is kept for each stream, so the first stream is still mp3PRO." + NO_ELEMENTS,
        silent=False,
        guessenc=False,
    )
    f.add_frames(enhanced_chain(signatures(12, 0xC0, 0x08), **MP3PRO) + enhanced_chain([b"\x00\x00"] * 6, **SURROUND))
    f.extra = {"detected_encoder": {"name": "mp3PRO encoder", "confidence": "Medium"}}
    return f.finding("mpeg-audio.stream-changed", "44100 Hz")


@fixture
def ofl_in_each_stream():
    first = signatures(8, 0xC0, 0x08)
    first[0] = mp3pro_ofl_block(1500, 6000)
    second = [b"\xff\xff"] * 6
    second[0] = ofl_block(1201, 5000, b"\x00\x00\x00")
    f = Layer3Fixture(
        "ofl-in-each-stream",
        "Eight MPEG-2 frames at 22050 Hz with an mp3PRO Original File Length block in the first frame's ancillary data, "
        "then six MPEG-1 frames at 44100 Hz with a plain Original File Length block in their first frame's: each stream's "
        "first frame carries its own block.",
        silent=False,
        guessenc=False,
    )
    f.add_frames(enhanced_chain(first, **MP3PRO) + enhanced_chain(second, **SURROUND))
    # mp3guessenc reads only the first stream's block.
    f.extra = {"detected_encoder": {"name": "mp3PRO encoder", "confidence": "Medium"},
               "mp3guessenc_ofl": {"delay": 1500, "length": 6000}}
    return f.finding("mpeg-audio.stream-changed", "44100 Hz")


# --- mp3PRO, MP3 Surround and OFL -------------------------------------------------------------------


def enhanced_chain(segments, main=100, **kwargs):
    """Frames with main bytes of main data each; every frame's ancillary segment starts with the
    given bytes, or is empty for None: the next frame's main data then starts right after it."""
    probe = reservoir_chain([(main, 0)] * len(segments), **kwargs)
    specs = [(main, probe[k - 1].area_length() - main if k and segments[k - 1] is None else 0) for k in range(len(segments))]
    frames = reservoir_chain(specs, ancillary=b"\x5a", **kwargs)
    stream = bytearray(b"".join(frame.area for frame in frames))
    position = 0
    for k, (frame, data) in enumerate(zip(frames, segments)):
        at = position - specs[k][1] + main
        if data:
            following = len(stream) if k + 1 == len(frames) else position + frame.area_length() - specs[k + 1][1]
            assert at + len(data) <= following, "the bytes do not fit the ancillary segment"
            stream[at : at + len(data)] = data
        position += frame.area_length()
    position = 0
    for frame in frames:
        frame.area[:] = stream[position : position + frame.area_length()]
        position += frame.area_length()
    return frames


def signatures(count, first, second):
    """Two-byte segment starts that all keep the bits first and second and vary in the others."""
    return [bytes([first | (k * 37 + 5) & 0xFF, second | (k * 91 + 17) & 0xFF]) for k in range(count)]


MP3PRO = dict(bitrate=64, rate=22050, version="2")
# mp3guessenc's guess for constant-bitrate frames without other evidence.
OLD_XING = "Xing (old)"
SURROUND = dict(bitrate=128, rate=44100)
# The elements built here hold made-up data, whose syntax does not read whole.
SURROUND_DATA_END_EARLY = ("mpeg-audio.mp3-surround-data-invalid", "data that end early")


def ofl_block(delay, length, rest=b""):
    return b"\xb4" + delay.to_bytes(2, "big") + length.to_bytes(4, "big") + rest


NO_ELEMENTS = (
    " Its ancillary data hold no mp3PRO elements (docs/formats/mpeg-audio.md, \"mp3PRO elements\"), so the stream does not pass the analyzer's test for band replication, "
    "and its sample rate stays the core's."
)


def enhancement_fixture(name, description, segments, guess, encoder=None, ofl=None, no_elements=False, **kwargs):
    if no_elements or (encoder and encoder["name"] == "mp3PRO encoder"):
        description += NO_ELEMENTS
    f = Layer3Fixture(name, description)
    f.add_frames(enhanced_chain(segments, **kwargs))
    f.extra = {"detected_encoder": encoder, "mp3guessenc_guess": guess, "mp3guessenc_ofl": ofl}
    return f


@fixture
def mp3pro_signature():
    return enhancement_fixture(
        "mp3pro-signature",
        "Twelve MPEG-2 Layer III frames at 22050 Hz whose ancillary data starts with the mp3PRO signature: every first "
        "byte keeps the bits 0xC0, every second byte the bit 0x08.",
        signatures(12, 0xC0, 0x08), "Fraunhofer IIS mp3PRO encoder", {"name": "mp3PRO encoder", "confidence": "Medium"}, **MP3PRO)


@fixture
def mp3pro_signature_broken():
    segments = signatures(12, 0xC0, 0x08)
    segments[6] = bytes([segments[6][0], segments[6][1] & ~0x08 & 0xFF])
    return enhancement_fixture(
        "mp3pro-signature-broken",
        "The mp3PRO signature with the bit 0x08 missing from the second byte of the seventh frame's ancillary data: not "
        "mp3PRO.", segments, OLD_XING, no_elements=True, **MP3PRO)


@fixture
def mp3pro_frame_without_ancillary():
    segments = signatures(12, 0xC0, 0x08)
    segments[5] = None
    return enhancement_fixture(
        "mp3pro-frame-without-ancillary",
        "The mp3PRO signature, except that the sixth frame has no ancillary data at all, as an mp3PRO encoder never "
        "writes: not mp3PRO.", segments, OLD_XING, no_elements=True, **MP3PRO)


@fixture
def mp3pro_signature_mpeg1():
    return enhancement_fixture(
        "mp3pro-signature-mpeg1",
        "The mp3PRO signature in MPEG-1 frames at 44100 Hz. mp3PRO only exists for MPEG-2 and 2.5, so it is not mp3PRO.",
        signatures(12, 0xC0, 0x08), OLD_XING, **SURROUND)


@fixture
def mp3pro_short_stream():
    return enhancement_fixture(
        "mp3pro-short-stream",
        "Six frames with the mp3PRO signature. mp3guessenc takes them as mp3PRO; the analyzer needs at least eight, so "
        "that the signature's three bits do not match by chance (1 in 8 per frame).",
        signatures(6, 0xC0, 0x08), "Fraunhofer IIS mp3PRO encoder", no_elements=True, **MP3PRO)


def surround_elements(count):
    """MP3 Surround elements of 20 bytes, each with other data and a right CRC-12."""
    return [ancillary_scan.surround_element(b"\x60\x30" + bytes((k * 37 + i * 5 + 3) & 0xFF for i in range(14))) for k in range(count)]


@fixture
def mp3_surround_elements():
    return enhancement_fixture(
        "mp3-surround-elements",
        "Twelve MPEG-1 Layer III frames at 44100 Hz whose ancillary data starts with an MP3 Surround element with a right CRC-12.",
        surround_elements(12), "Fraunhofer IIS mp3Surround 5.1 encoder",
        {"name": "Fraunhofer MP3 Surround encoder", "confidence": "Medium"}, **SURROUND).finding(*SURROUND_DATA_END_EARLY)


@fixture
def mp3_surround_signature():
    return enhancement_fixture(
        "mp3-surround-signature",
        "Twelve MPEG-1 Layer III frames at 44100 Hz whose ancillary data keeps the bits of MP3 Surround's signature (0xCF in every first byte, 0x30 in every "
        "second), which mp3guessenc takes for it, but holds no element with a right CRC-12: not MP3 Surround.",
        signatures(12, 0xCF, 0x30), "Fraunhofer IIS mp3Surround 5.1 encoder", **SURROUND)


@fixture
def mp3_surround_signature_32khz():
    return enhancement_fixture(
        "mp3-surround-signature-32khz",
        "The MP3 Surround signature at 32000 Hz, a sample rate MP3 Surround does not use: not MP3 Surround.",
        signatures(12, 0xCF, 0x30), OLD_XING, bitrate=128, rate=32000)


@fixture
def ofl_plain():
    segments = signatures(12, 0, 0)
    segments[0] = ofl_block(1201, 12000, b"\x00\x00\x00")
    return enhancement_fixture(
        "ofl-plain",
        "An Original File Length block at the start of the first frame's ancillary data, as Fraunhofer's encoders write "
        "it for plain MP3: a delay of 1201 samples and 12000 samples of original audio, which the 13824 samples of the "
        "twelve frames hold.",
        segments, OLD_XING, {"name": "Fraunhofer", "confidence": "Medium"}, {"delay": 1201, "length": 12000},
        **SURROUND)


@fixture
def ofl_surround():
    segments = surround_elements(12)
    segments[0] = ofl_block(2176, 11000, b"\x00\x00\x00" + segments[0])
    return enhancement_fixture(
        "ofl-surround",
        "MP3 Surround with an Original File Length block: the first frame's ancillary data starts with the block (delay "
        "2176, 11000 samples), and its first MP3 Surround element follows at byte 10. mp3guessenc adds 576 samples to the delay.",
        segments, "Fraunhofer IIS mp3Surround 5.1 encoder with OFL",
        {"name": "Fraunhofer MP3 Surround encoder", "confidence": "Medium"}, {"delay": 2752, "length": 11000}, **SURROUND).finding(*SURROUND_DATA_END_EARLY)


@fixture
def ofl_exceeds_stream():
    segments = signatures(12, 0, 0)
    segments[0] = ofl_block(1201, 20000, b"\x00\x00\x00")
    return enhancement_fixture(
        "ofl-exceeds-stream",
        "An Original File Length block that claims 20000 samples after a delay of 1201, more than the 13824 samples of "
        "the twelve frames, as when a file is cut after encoding.",
        segments, OLD_XING, {"name": "Fraunhofer", "confidence": "Medium"}, {"delay": 1201, "length": 20000},
        **SURROUND)


def mp3pro_ofl_block(delay, length):
    """mp3PRO's OFL block as mp3guessenc reads it: 0xE0 0xBA, twelve bytes it does not read (zero
    here), a 16-bit delay and a 32-bit length."""
    return b"\xe0\xba" + bytes(12) + delay.to_bytes(2, "big") + length.to_bytes(4, "big") + b"\x00"


@fixture
def mp3pro_ofl():
    segments = signatures(12, 0xC0, 0x08)
    segments[0] = mp3pro_ofl_block(1500, 12000)
    return enhancement_fixture(
        "mp3pro-ofl",
        "mp3PRO with an Original File Length block in the first frame's ancillary data: a delay of 1500 and 12000 "
        "samples at 44100 Hz, twice the 22050 Hz core, as Thomson's mp3PRO encoder counts them. The twelve frames "
        "hold 13824 samples at that rate, so the block fits, though it would not at the core's rate.",
        segments, "Fraunhofer IIS mp3PRO encoder with OFL", {"name": "mp3PRO encoder", "confidence": "Medium"},
        {"delay": 1500, "length": 12000}, **MP3PRO)


@fixture
def mp3pro_ofl_exceeds_stream():
    segments = signatures(12, 0xC0, 0x08)
    segments[0] = mp3pro_ofl_block(1500, 13000)
    return enhancement_fixture(
        "mp3pro-ofl-exceeds-stream",
        "mp3PRO with an Original File Length block that claims 13000 samples after a delay of 1500, more than the 13824 "
        "samples at twice the core rate that the twelve frames hold.",
        segments, "Fraunhofer IIS mp3PRO encoder with OFL", {"name": "mp3PRO encoder", "confidence": "Medium"},
        {"delay": 1500, "length": 13000}, **MP3PRO)


# --- Intensity stereo bounds in mixed blocks -------------------------------------------------------

# Band widths of the short part of a mixed block, from short band 3 on (the long part covers the first 36 lines), 44,100 Hz (MPEG-1) and 22,050 Hz (MPEG-2): ISO/IEC 11172-3
# and 13818-3 Table B.8 / B.2.
MIXED_SHORT_WIDTHS = {"1": [4, 6, 8, 10, 12, 14, 18, 22, 30, 56], "2": [6, 6, 8, 10, 14, 18, 26, 32, 42, 18]}
MIXED_LONG_BANDS = {"1": [4, 4, 4, 4, 4, 4, 6, 6], "2": [6, 6, 6, 6, 6, 6]}
TABLE1_PAIR = {(0, 0): "1", (0, 1): "001", (1, 0): "01", (1, 1): "000"}


def mixed_granule(version, scalefac_compress, sf_bits, last_bands, long_last):
    """One channel of a mixed block (Huffman table 1, values 0 and 1) whose nonzero lines end, in each of the three windows, in the short band last_bands[w] (3 to 12; None for
    no nonzero line) and, in the long part, in the long band long_last (or None); every band up to those has a nonzero pair at its start. sf_bits: the scalefactor bits."""
    long_bands, short = MIXED_LONG_BANDS[version], MIXED_SHORT_WIDTHS[version]
    values = [0] * 576
    if long_last is not None:
        start = 0
        for band, width in enumerate(long_bands):
            if band <= long_last:
                values[start] = 1
            start += width
    start = sum(long_bands)
    for k, width in enumerate(short):
        for w in range(3):
            if last_bands[w] is not None and k + 3 <= last_bands[w]:
                values[start + w * width] = 1
        start += 3 * width
    used = max(i for i, v in enumerate(values) if v) + 1
    pairs = (used + 1) // 2
    data = Bits()
    for i in range(pairs):
        x, y = values[2 * i], values[2 * i + 1]
        data.put_code(TABLE1_PAIR[(x, y)])
        data.bits += [0] * (x + y)
    g = Granule(big_values=pairs, global_gain=185, scalefac_compress=scalefac_compress, block_type=SHORT, mixed=1, tables=(1, 1, 0), subblock_gain=(0, 0, 0),
                part2_3_length=len(sf_bits) + len(data.bits))
    g.part2, g.data = sf_bits, data.bits
    return g


def scalefactor_bits(values, size):
    bits = Bits()
    for v in values:
        bits.put(v, size)
    return bits.bits


def mixed_intensity_frames(version, rate, bitrate, windows):
    """Joint stereo frames with intensity stereo whose granules are mixed blocks in both channels. windows lists, for each granule, the short band in which the right channel's
    last nonzero pair lies in each window, and the long band; the left channel codes every band up to short band 11 in all windows. The right channel's scalefactors are the
    intensity positions 0 to 6, different in each band."""
    mpeg1 = version == "1"
    row = []
    for k, (bands, long_last) in enumerate(windows):
        sfc_right = 13 if mpeg1 else 258 + k % 2  # slen 3, 3 and 3 (intensity_scale 0, then 1 in MPEG-2)
        count = 35 if mpeg1 else 33
        positions = [(i * 5 + 2) % 7 for i in range(count)]
        left = mixed_granule(version, 13 if mpeg1 else 0, scalefactor_bits([1] * 35, 3) if mpeg1 else [], [11, 11, 11], 5)
        right = mixed_granule(version, sfc_right, scalefactor_bits(positions, 3), bands, long_last)
        row.append([left, right])
    count = 2 if mpeg1 else 1
    specs = [dict(mode_ext=1, granules=row[i : i + count]) for i in range(0, len(row), count)]
    return frames_with_padding(specs, bitrate, rate, version=version, mode="Joint stereo")


MIXED_WINDOWS = [([5, 8, 4], 0), ([8, 4, 6], 0), ([4, 11, 7], 1), ([None, 6, None], 5)]


@fixture
def mixed_intensity_mpeg1():
    f = Layer3Fixture(
        "intensity-mixed-windows",
        "MPEG-1 Layer III joint stereo at 44100 Hz with intensity stereo and mixed blocks in both channels: the right channel's nonzero lines end in a different short band "
        "in each of the three windows, so each window has its own intensity stereo bound (ISO/IEC 13818-3 2.4.3.2, 11172-3 2.4.3.4.9.3).",
        silent=False,
        guessenc=False,
    )
    return f.add_frames(pack(mixed_intensity_frames("1", 44100, 128, MIXED_WINDOWS)))


@fixture
def mixed_intensity_mpeg2():
    f = Layer3Fixture(
        "intensity-mixed-windows-mpeg2",
        "MPEG-2 Layer III joint stereo at 22050 Hz with intensity stereo and mixed blocks in both channels: the right channel's nonzero lines end in a different short band "
        "in each of the three windows, so each window has its own intensity stereo bound (ISO/IEC 13818-3 2.4.3.2).",
        silent=False,
        guessenc=False,
    )
    return f.add_frames(pack(mixed_intensity_frames("2", 22050, 64, MIXED_WINDOWS)))


# --- The start of Huffman region 1 in mixed blocks (MPEG-2 and MPEG-2.5) ---------------------------

TABLE2_PAIR = {(0, 0): "1", (0, 1): "010", (1, 0): "011", (1, 1): "001"}


def mixed_region_frames(version, rate, bitrate, boundary, count=24, reference=False):
    """Mono frames whose granules are mixed blocks of 100 pairs of the values 0 and 1 (about 60 percent ones, the same in every granule): the pairs below the line boundary are coded with Huffman
    table 1 and the others with table 2, which gives (0, 1), (1, 0) and (1, 1) other codes. A decoder whose region 1 starts at that line reads the same values as it would from the all table 1 coding;
    one whose region 1 starts elsewhere reads the bits of the pairs between the two lines with the wrong table and loses its place. reference: table 1 throughout (both regions select it),
    which every decoder reads alike whatever its start of region 1 (boundary is then not used)."""
    rnd = random.Random(5)
    values = [1 if rnd.random() < 0.6 else 0 for _ in range(200)] + [0] * 376
    data = Bits()
    for i in range(100):
        pair = (values[2 * i], values[2 * i + 1])
        data.put_code((TABLE1_PAIR if reference or 2 * i < boundary else TABLE2_PAIR)[pair])
        data.bits += [0] * sum(pair)
    specs = []
    for _ in range(count):
        g = Granule(big_values=100, global_gain=170, scalefac_compress=0, block_type=SHORT, mixed=1, tables=(1, 1, 0) if reference else (1, 2, 0), subblock_gain=(0, 0, 0), part2_3_length=len(data.bits))
        g.part2, g.data = [], list(data.bits)
        specs.append(dict(granules=[[g]]))
    return frames_with_padding(specs, bitrate, rate, version=version, mode="Mono")


@fixture
def mixed_region_boundary_mpeg2():
    f = Layer3Fixture(
        "mixed-region-boundary-mpeg2",
        "MPEG-2 Layer III mono at 22050 Hz, mixed blocks of 100 pairs of 0 and 1 with Huffman table 1 below line 48 and table 2 above it: a decoder reads them as written only if its "
        "region 1 starts at line 48 (the start is in neither ISO/IEC 13818-3 nor the bitstream; minimp3 and libmad use 48, FFmpeg and mpg123 36).",
        silent=False,
        guessenc=False,
    )
    f.finding("mpeg-audio.mixed-block-region-boundary", "mixed block")
    return f.add_frames(pack(mixed_region_frames("2", 22050, 24, 48)))


@fixture
def mixed_region_boundary_mpeg25():
    f = Layer3Fixture(
        "mixed-region-boundary-mpeg25",
        "MPEG-2.5 Layer III mono at 8000 Hz, mixed blocks of 100 pairs of 0 and 1 with Huffman table 1 below line 96 and table 2 above it: a decoder reads them as written only if its "
        "region 1 starts at line 96 (the start is in neither ISO/IEC 13818-3 nor the bitstream; FFmpeg uses 72, minimp3 and libmad 64, mpg123 108).",
        silent=False,
        guessenc=False,
    )
    f.finding("mpeg-audio.mixed-block-region-boundary", "mixed block")
    return f.add_frames(pack(mixed_region_frames("2.5", 8000, 16, 96)))


# --- Block type transitions around mixed blocks (MPEG-1) -------------------------------------------

# Each granule's block type and mixed_block_flag: a start block, a mixed block and a stop block in a row, with the flag set on the start and stop blocks in the second run (a start or stop
# block with the flag keeps the long window in the two lowest subbands, ISO/IEC 11172-3 2.4.3.4.10), a longer run of mixed blocks, a mixed block that follows a start block with no flag, and short blocks without the flag that follow a mixed block or a start block with the flag.
MIXED_TRANSITIONS = [
    (0, 0), (1, 0), (2, 1), (3, 0), (0, 0),
    (1, 1), (2, 1), (3, 1), (0, 0),
    (1, 0), (2, 1), (2, 1), (2, 1), (3, 0), (0, 0),
    (1, 1), (2, 1), (3, 0), (0, 0), (1, 0), (2, 1), (3, 1), (0, 0), (0, 0),
    (1, 1), (2, 1), (2, 0), (2, 0), (3, 0), (0, 0), (1, 1), (2, 0), (3, 0), (0, 0), (1, 0), (2, 0), (2, 1), (3, 0), (0, 0), (0, 0),
]


def transition_granule(rnd, block_type, mixed):
    """One granule of mono Huffman table 1 pairs (values 0 and 1, about 60 percent ones) over the lowest 120 lines, so that the two lowest subbands, where a mixed block and its neighbors differ in
    window, carry a signal in every granule."""
    values = [1 if rnd.random() < 0.6 else 0 for _ in range(120)]
    data = Bits()
    for i in range(60):
        pair = (values[2 * i], values[2 * i + 1])
        data.put_code(TABLE1_PAIR[pair])
        data.bits += [0] * sum(pair)
    g = Granule(big_values=60, global_gain=184, scalefac_compress=0, block_type=block_type, mixed=mixed, tables=(1, 1, 1), subblock_gain=(0, 0, 0), regions=(7, 7),
                part2_3_length=len(data.bits))
    g.part2, g.data = [], data.bits
    return g


@fixture
def mixed_block_transitions():
    f = Layer3Fixture(
        "mixed-block-transitions",
        "MPEG-1 Layer III mono at 44100 Hz: start, mixed, short and stop blocks in a row, with and without the mixed block flag on the start and stop blocks. The two lowest subbands of a "
        "mixed block use the long window, so the overlap a start block leaves there, the overlap a mixed block leaves for a stop block and the overlap a mixed block or a start block "
        "with the flag leaves for a short block without it are windowed by the window of the block they come from (ISO/IEC 11172-3 2.4.3.4.10).",
        silent=False,
        guessenc=False,
    )
    rnd = random.Random(11)
    granules = [transition_granule(rnd, block_type, mixed) for block_type, mixed in MIXED_TRANSITIONS]
    specs = [dict(granules=[[granules[i]], [granules[i + 1]]]) for i in range(0, len(granules), 2)]
    return f.add_frames(pack(frames_with_padding(specs, 128, 44100, mode="Mono")))


# --- Intensity positions at the largest value their length codes (MPEG-2) --------------------


# Long band widths at 22050 Hz (ISO/IEC 13818-3 Table B.2), without the last band, which has no scalefactor.
LSF_LONG_WIDTHS = [6, 6, 6, 6, 6, 8, 10, 12, 14, 16, 20, 24, 28, 32, 38, 46, 52, 60, 68, 58, 54]


def long_granule(global_gain, scalefac_compress, sf_bits, last_band):
    """One channel of a long block (Huffman table 1, values 0 and 1) with a nonzero pair at the start of every band up to last_band (None: all lines zero)."""
    values = [0] * 576
    start = 0
    for band, width in enumerate(LSF_LONG_WIDTHS + [576 - sum(LSF_LONG_WIDTHS)]):
        if last_band is not None and band <= last_band:
            values[start] = 1
        start += width
    used = max((i for i, v in enumerate(values) if v), default=-1) + 1
    pairs = (used + 1) // 2
    data = Bits()
    for i in range(pairs):
        x, y = values[2 * i], values[2 * i + 1]
        data.put_code(TABLE1_PAIR[(x, y)])
        data.bits += [0] * (x + y)
    g = Granule(big_values=pairs, global_gain=global_gain, scalefac_compress=scalefac_compress, tables=(1, 1, 1), regions=(7, 7),
                part2_3_length=len(sf_bits) + len(data.bits))
    g.part2, g.data = sf_bits, data.bits
    return g


@fixture
def mpeg2_intensity_largest_position():
    f = Layer3Fixture(
        "intensity-mpeg2-largest-position",
        "MPEG-2 Layer III joint stereo at 22050 Hz with mid/side and intensity stereo whose right channel is all zero, so every band is intensity coded: the intensity positions are "
        "the largest value their scalefactor length codes (1 of 1 bit, 3 of 2 bits, 7 of 3 bits), in some granules alone and in others among smaller values.",
        silent=False,
        guessenc=False,
    )
    row = []
    # The intensity right channel's scalefac_compress / 2 is slen1 * 36 + slen2 * 6 + slen3 (13818-3 2.4.3.2): 86 and 87 give slen 1, 1 and 1, 172 and 173 give 2, 2 and 2, 258 and 259 give 3, 3 and 3,
    # each over 7, 7 and 7 bands; the odd value sets intensity_scale.
    for k, (sfc, size, positions) in enumerate([
        (86, 1, [1] * 21),
        (87, 1, [1, 0, 1, 1, 0, 1, 1] * 3),
        (172, 2, [3] * 21),
        (173, 2, [3, 2, 1, 0, 3, 3, 2] * 3),
        (258, 3, [7] * 21),
        (259, 3, [7, 6, 5, 7, 4, 7, 7] * 3),
    ]):
        left = long_granule(180, 0, [], 20)
        right = long_granule(180, sfc, scalefactor_bits(positions, size), None)
        row.append([left, right])
    specs = [dict(mode_ext=3, granules=[granules]) for granules in row]
    return f.add_frames(pack(frames_with_padding(specs, 64, 22050, version="2", mode="Joint stereo")))


# --- Encoder traits ------------------------------------------------------------------------------


def filled_chain(count, scalefac_scale=0, **kwargs):
    """Frames whose main data fills their own data exactly: main_data_begin 0, long blocks, no
    ancillary data, as Shine writes them."""
    probe = reservoir_chain([(100, 0)] * count, **kwargs)
    frames = reservoir_chain([(frame.area_length(), 0) for frame in probe], **kwargs)
    for frame in frames:
        for row in frame.granules:
            row[0].scalefac_scale = scalefac_scale
    return pack(frames)


@fixture
def shine_traits():
    f = Layer3Fixture(
        "shine-traits",
        "Twenty MPEG-1 frames whose main data fills each frame without the bit reservoir, short blocks, scalefactor "
        "scaling or ancillary data: Shine's traits in the fewest frames the analyzer guesses from.",
    )
    f.add_frames(filled_chain(20))
    f.extra = {"detected_encoder": {"name": "Shine", "confidence": "Low"}}
    return f


@fixture
def shine_traits_short():
    f = Layer3Fixture(
        "shine-traits-short",
        "Nineteen frames with Shine's traits: too few to guess an encoder from.",
    )
    f.add_frames(filled_chain(19))
    f.extra = {"detected_encoder": None}
    return f


@fixture
def mpeg2_scalefactor_scaling():
    f = Layer3Fixture(
        "mpeg2-scalefactor-scaling",
        "Twenty-four MPEG-2 frames that use scalefactor scaling and fill their data. MPEG-2 has no scfsi, so its absence "
        "points to no encoder, and scaling rules out Shine.",
    )
    f.add_frames(filled_chain(24, scalefac_scale=1, bitrate=64, rate=22050, version="2"))
    f.extra = {"detected_encoder": None}
    return f


def reservoir_habit_chain(begins, original=1):
    """MPEG-1 mono frames at 80 kbit/s and 44100 Hz with the original bit (unless `original` is 0), short blocks and no scalefactor scaling,
    whose main data follows one another without a gap with the given main_data_begin values; the last frame
    leaves its rest as ancillary data."""
    padding = cbr_padding(len(begins), 80, 44100)
    areas = [mpeg.frame_length("1", 3, 80, 44100, p) - 4 - side_info_size("1", "Mono") for p in padding]
    lengths = [areas[k] + begins[k] - begins[k + 1] for k in range(len(begins) - 1)] + [60]
    specs = []
    for k, (length, begin) in enumerate(zip(lengths, begins)):
        granules = stereo_granules(length * 8 - 3, 2, 1)
        for gr, block_type in enumerate({5: (1, 2), 6: (2, 3)}.get(k, ())):
            g = granules[gr][0]
            granules[gr][0] = Granule(big_values=g.big_values, global_gain=g.global_gain, block_type=block_type,
                                      tables=(24, 25), quads=g.quads)
        specs.append(dict(main_data_begin=begin, granules=granules, original=original))
    return pack(frames_with_padding(specs, 80, 44100, mode="Mono"))


@fixture
def bladeenc_habits_small_reservoir():
    f = Layer3Fixture(
        "bladeenc-habits-small-reservoir",
        "Forty MPEG-1 Layer III mono frames at 80 kbit/s and 44100 Hz with the original bit in every frame, short blocks, no scalefactor "
        "scaling and ancillary data only in the last frame, whose main_data_begin stays under 16 bytes: the traits the analyzer names "
        "BladeEnc and 8hz-MP3 from.",
    )
    f.add_frames(reservoir_habit_chain([[0, 3, 5, 8, 3, 6, 7, 6, 6, 3, 5, 6, 12, 9, 4, 15][k % 16] for k in range(40)]))
    f.extra = {"detected_encoder": {"name": "BladeEnc or 8hz-MP3", "confidence": "Low"}}
    return f


@fixture
def bladeenc_habits_no_flags():
    f = Layer3Fixture(
        "bladeenc-habits-no-flags",
        "The same forty mono frames as bladeenc-habits-small-reservoir with neither the copyright nor the original bit in any frame, as BladeEnc 0.94.2 "
        "writes them with `-copy` alone: still named, since the flag bits are not part of the rule.",
    )
    f.add_frames(reservoir_habit_chain([[0, 3, 5, 8, 3, 6, 7, 6, 6, 3, 5, 6, 12, 9, 4, 15][k % 16] for k in range(40)], original=0))
    f.extra = {"detected_encoder": {"name": "BladeEnc or 8hz-MP3", "confidence": "Low"}}
    return f


@fixture
def bladeenc_habits_full_reservoir():
    f = Layer3Fixture(
        "bladeenc-habits-full-reservoir",
        "The same forty mono frames as bladeenc-habits-small-reservoir, but with main_data_begin rising by 40 bytes a frame to 400 "
        "and staying there, as the mono encodes of Fastencc 1.02 fill the bit reservoir: not named BladeEnc.",
    )
    f.add_frames(reservoir_habit_chain([min(40 * k, 400) for k in range(40)]))
    f.extra = {"detected_encoder": None}
    return f


def main():
    OUT.mkdir(parents=True, exist_ok=True)
    kept = {build().name for build in mpeg.FIXTURES}
    for path in OUT.glob("*"):
        # The files of make_layer3_derived_fixtures.py (derived-*), of the encoders (external-*) and of make_mpeg_fixtures.py stay.
        if not path.name.endswith((".report.json", ".decode.json", ".measure.json")) and path.name not in ("golden-changes.json", "README.md") and not path.name.startswith(("derived-", "external-")) and path.name.split(".")[0] not in kept:
            path.unlink()
    names = set()
    for build in FIXTURES:
        f = build()
        assert f.name not in names, f.name
        names.add(f.name)
        f.write()
    print(f"Wrote {len(names)} fixtures to {OUT}", file=sys.stderr)


if __name__ == "__main__":
    main()
