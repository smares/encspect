#!/usr/bin/env python3
"""Writes the mp3PRO fixtures of tests/fixtures/mpeg-audio/mp3pro that are derived from Nero's and MusicMatch's mp3PRO files by changing a few bits of one element.

    python3 scripts/fixtures/make_mp3pro_fixtures.py

Each fixture is Nero's mp3PRO 64 kbps file (external-nero-rom-mp3pro-cbr64.mp3) with one change to the mp3PRO element of one frame (or, for the channel change, the
second half replaced by Nero's mono file), made with mp3pro_elements.py, which also recomputes the element's 7-bit CRC where the change should not fail it. Each raises the
one finding named in its manifest. The manifests are the one of an encoder-written file (the encoder is the source's) with the statistics stream_stats.py computes from the
frames. The script uses only the standard library and the shared helpers, and is deterministic, so CI reruns it and fails when the committed files differ.
"""

import hashlib
import json
import pathlib

import make_mpeg_fixtures as mpeg
import mp3pro_elements as pro
import stream_stats

ROOT = pathlib.Path(__file__).resolve().parents[2]
FIXTURES = ROOT / "tests" / "fixtures" / "mpeg-audio"
KIT = FIXTURES / "sample-kit"
SOURCE = KIT / "external-nero-rom-mp3pro-cbr64.mp3"
# The fixtures keep the first FRAMES frames of the files: the golden report of a frame is 20 kB.
FRAMES = 80
# "crc-at-gap-span-end" keeps more frames: the failed CRC chains the span to the frame after the next frequency-coded one (frame 77), and the frames past it are compared.
SPAN_END_FRAMES = 90
# The frame of the source the cut stream starts at: its main_data_begin (187 bytes) reaches back past the cut and its element lies before the cut too, so the first frame has no locatable element.
CUT_AT = 43
MUSICMATCH = FIXTURES / "mp3pro" / "external-musicmatch10-mp3pro-44k-cbr64.mp3"
MUSICMATCH_PREFIX = "derived-musicmatch10-mp3pro-44k-cbr64-"
# The frames the MusicMatch-based fixtures keep: the border edits are in frames 3 and 165.
MUSICMATCH_FRAMES = 168
MONO = KIT / "external-nero-rom-mp3pro-mono-cbr32.mp3"
OUT = FIXTURES / "mp3pro"
PREFIX = "derived-nero-rom-mp3pro-cbr64-"


def flip(data, element, bit, fix):
    pro.put(data, element, bit, 1, 1 - pro.get(data, element, bit, 1))
    if fix:
        pro.fix_crc(data, element)


# The bit at which the data of the source's element of each frame the growing fixtures change ends (the bit after its last extended data flag), counted from the first bit of the
# element's segment, as the analyzer's report of the source reads it (the "Extended Data" nodes); the bits of the element's last byte after it are padding.
DATA_END = {10: 62, 12: 62, 13: 62, 14: 62, 20: 62, 22: 77, 23: 77, 24: 70, 30: 64, 44: 64, 50: 66, 60: 65, 70: 63, 79: 95}


def source_header():
    """The 19 bits of the header of the source's first element (stereo, no extras): the header the fixtures below insert, with fields changed, into elements that have none."""
    data = truncated(SOURCE)
    element = pro.element_of(data, pro.segments_of(data, pro.frames_of(data))[0])
    bits = pro.element_bits(data, element)[20:39]
    assert len(bits) == 19 and bits[17] == 0 and bits[18] == 0
    return bits


def number(value, count):
    return [(value >> k) & 1 for k in range(count - 1, -1, -1)]


def extended_bits(count):
    """The extended data of a channel with `count` bytes: the flag, the 4-bit count (15 and an 8-bit addition beyond it) and the bytes."""
    bits = [1] + number(min(count, 15), 4) + (number(count - 15, 8) if count >= 15 else [])
    for i in range(count):
        bits += number((i * 37 + 11) & 255, 8)
    return bits


def edit_element(data, element, data_end, header=None, patch=None, frame_field_end=None, extended=None, extended_at=None, has_header=False):
    """Rewrites the element with fields inserted, the later positions first so that the positions of the source's element stay valid: `extended` bytes of extended data at the flag
    `extended_at`, the patch field(s) `patch` (3-bit values) after the frame field that ends at `frame_field_end`, and `header` (bits) at the start of the data."""
    bits = pro.element_bits(data, element)[:data_end]
    if extended is not None:
        assert bits[extended_at] == 0
        bits[extended_at:extended_at + 1] = extended_bits(extended)
    if patch is not None:
        bits[frame_field_end:frame_field_end] = [b for value in patch for b in number(value, 3)]
    if header is not None:
        bits[20:20] = header()
    return bits, has_header or element["has_header"] or header is not None


def header_with(extra2=None, patch=False):
    """The source's header with the extra 2 settings (limiter bands, limiter gains, interpolation, smoothing; the extra bit stays 0) and the patch field flag as given."""
    bits = source_header()
    if patch:
        bits[16] = 1
    if extra2 is not None:
        bands, gains, interpolation, smoothing = extra2
        bits[18] = 1
        bits += number(bands, 2) + number(gains, 2) + [interpolation, smoothing, 0]
    return bits


def inserted(**fields):
    return lambda d, e, end: edit_element(d, e, end, **fields)


def place(data, frames, frame, edit):
    """Applies `edit` (which gives the element's new bits) to the element of `frame`, making room for the bytes it adds by moving the reservoir on (pro.grow)."""
    segments = pro.segments_of(data, frames)
    element = pro.element_of(data, segments[frame])
    bits, has_header = edit(data, element, DATA_END[frame])
    _, size = pro.layout(element, bits, has_header)
    if size > element["size"]:
        pro.grow(data, frames, element, size - element["size"])
        element = pro.element_of(data, pro.segments_of(data, frames)[frame])
    pro.store_bits(data, element, bits, has_header)


def length_escape(data, element, end):
    """Extended data on the last frame's first channel, long enough to take the element past 257 bytes, where its length field is 255 and a second byte follows."""
    bits = pro.element_bits(data, element)[:end]
    count = next(c for c in range(15, 270) if (12 + len(bits) - 12 + len(extended_bits(c)) - 1 + 7) // 8 >= 258)
    return edit_element(data, element, end, extended=count, extended_at=93)


# Each fixture: its name, the edits (frame counting from 0, what is done to the frame's element, how), and the findings it raises beyond mpeg-audio.mp3pro.
# Bits count from the first bit of the element's segment: the 4-bit prefix, the 8-bit length, the CRC-present bit and the 7-bit CRC at bits 12 to 19, and the first bit of the
# header or the data at bit 20. An edit that should not fail the CRC recomputes it.
FIXTURES = [
    dict(name="damaged-elements", edits=[
        (12, "the continuity bit flipped, the CRC recomputed", lambda d, e: flip(d, e, 20, True)),
        (14, "one bit the CRC covers flipped, the CRC left as it was", lambda d, e: flip(d, e, 31, False)),
        (18, "a bit of the envelope data flipped, the CRC recomputed", lambda d, e: flip(d, e, 35, True)),
        (20, "a bit of the grid flipped, the CRC recomputed", lambda d, e: flip(d, e, 21, True)),
        (24, "the first byte of the element set to 0", lambda d, e: d.__setitem__(e["positions"][0], 0)),
        (28, "the length of the element raised by 1 byte", lambda d, e: raise_length(d, e)),
    ], codes=["continuity-mismatch", "continuity-bit-clear", "crc-mismatch", "envelope-out-of-range", "data-invalid", "element-missing", "element-overlaps-main-data"]),
    dict(name="damaged-headers", edits=[
        (0, "a reserved bit of the header set, the CRC recomputed", lambda d, e: flip(d, e, 34, True)),
        (38, "the first bit of the header's field 1 flipped, the CRC recomputed", lambda d, e: flip(d, e, 20, True)),
    ], codes=["reserved-bits", "header-rejected"]),
    dict(name="element-crc-fails", edits=[
        (40, "one bit the CRC covers flipped, the CRC left as it was", lambda d, e: flip(d, e, 31, False)),
    ], codes=["crc-mismatch"]),
    dict(name="header-crc-fails", edits=[
        (0, "the last bit of the header's CRC flipped, the rest left as it was", lambda d, e: flip(d, e, 19, False)),
    ], codes=["crc-mismatch", "before-header"]),
    dict(name="header-crc-fails-mid-stream", edits=[
        (38, "the last bit of the header's CRC flipped, the rest left as it was", lambda d, e: flip(d, e, 19, False)),
    ], codes=["crc-mismatch", "before-header"]),
    dict(name="gap-span", edits=[
        (10, "the first byte of the element set to 0", lambda d, e: d.__setitem__(e["positions"][0], 0)),
    ], codes=["element-missing"]),
    dict(name="crc-in-gap-span", edits=[
        (10, "the first byte of the element set to 0", lambda d, e: d.__setitem__(e["positions"][0], 0)),
        (11, "one bit the CRC covers flipped, the CRC left as it was", lambda d, e: flip(d, e, 31, False)),
    ], codes=["element-missing", "crc-mismatch"]),
    dict(name="crc-at-gap-span-end", count=SPAN_END_FRAMES, edits=[
        (36, "the first byte of the element set to 0", lambda d, e: d.__setitem__(e["positions"][0], 0)),
        (39, "one bit the CRC covers flipped, the CRC left as it was, in the last frame of the span the missing element opens", lambda d, e: flip(d, e, 31, False)),
    ], codes=["element-missing", "crc-mismatch"]),
    dict(name="header-extra-2", grows=True, edits=[
        (10, "a header with the extra 2 fields inserted (limiter bands 2, limiter gains 0, interpolation 1, smoothing 0), the CRC recomputed", inserted(header=lambda: header_with((2, 0, 1, 0)))),
        (20, "a header with the extra 2 fields inserted (limiter bands 2, limiter gains 1, interpolation 0, smoothing 1), the CRC recomputed", inserted(header=lambda: header_with((2, 1, 0, 1)))),
        (30, "a header with the extra 2 fields inserted (limiter bands 2, limiter gains 3, interpolation 1, smoothing 1), the CRC recomputed", inserted(header=lambda: header_with((2, 3, 1, 1)))),
        (50, "a header with the extra 2 fields inserted (limiter bands 0, limiter gains 2, interpolation 0, smoothing 0), the CRC recomputed", inserted(header=lambda: header_with((0, 2, 0, 0)))),
        (60, "a header with the extra 2 fields inserted (limiter bands 3, limiter gains 2, interpolation 1, smoothing 1), the CRC recomputed", inserted(header=lambda: header_with((3, 2, 1, 1)))),
        (70, "a header with the extra 2 fields inserted (limiter bands 1, limiter gains 2, interpolation 0, smoothing 0), the CRC recomputed", inserted(header=lambda: header_with((1, 2, 0, 0)))),
    ], codes=[]),
    dict(name="patch-field", grows=True, edits=[
        (12, "a header with the patch field flag inserted and a patch field of 1 after the frame field, the CRC recomputed", inserted(header=lambda: header_with(patch=True), patch=[1], frame_field_end=35)),
        (13, "a header like the source's inserted, which ends the patch field, the CRC recomputed", inserted(header=lambda: header_with())),
        (22, "a header with the patch field flag inserted and a patch field of 3 after the frame field, the CRC recomputed", inserted(header=lambda: header_with(patch=True), patch=[3], frame_field_end=35)),
        (23, "a header like the source's inserted, which ends the patch field, the CRC recomputed", inserted(header=lambda: header_with())),
    ], codes=[]),
    dict(name="extended-data", grows=True, edits=[
        (14, "extended data of 3 bytes inserted in place of the flag of no extended data, the CRC recomputed", inserted(extended=3, extended_at=61)),
        (24, "extended data of 20 bytes (the count's escape) inserted in place of the flag of no extended data, the CRC recomputed", inserted(extended=20, extended_at=69)),
        (44, "extended data of 1 byte inserted in place of the flag of no extended data, the CRC recomputed", inserted(extended=1, extended_at=63)),
    ], codes=[]),
    dict(name="length-escape", grows=True, edits=[
        (79, "extended data of the first channel inserted in place of its flag, long enough to take the element past 257 bytes, where its length field is 255 and a second byte follows, the CRC recomputed", length_escape),
    ], codes=[]),
    dict(name="second-channel-failed", edits=[
        (22, "the first bit of the second channel's envelope data flipped, the CRC recomputed", lambda d, e: flip(d, e, 56, True)),
    ], codes=["envelope-out-of-range"]),
    dict(name="level-out-of-range-first-channel", edits=[
        (18, "the first bit of the first channel's envelope data flipped, the CRC recomputed", lambda d, e: flip(d, e, 35, True)),
    ], codes=["envelope-out-of-range"]),
    dict(name="before-header", edits=[
        (0, "the header flag of the element cleared", lambda d, e: d.__setitem__(e["positions"][0], d[e["positions"][0]] & ~0x20)),
    ], codes=["before-header"]),
    dict(name="decoded-as-core", edits=[
        (0, "the first byte of the element set to 0, which leaves the stream without the evidence of its first frames", lambda d, e: d.__setitem__(e["positions"][0], 0)),
    ], codes=["decoded-as-core"], keeps_signature=False),
]


def raise_length(data, element):
    first, second = element["positions"][0], element["positions"][1]
    length = ((data[first] & 15) << 4 | data[second] >> 4) + 1
    data[first] = (data[first] & 0xF0) | (length >> 4)
    data[second] = (data[second] & 15) | ((length & 15) << 4)


def truncated(path, count=FRAMES):
    data = path.read_bytes()
    return data[: pro.frames_of(data)[count][0]]


def derive(fixture):
    source = truncated(SOURCE, fixture.get("count", FRAMES))
    data = bytearray(source)
    frames = pro.frames_of(source)
    segments = pro.segments_of(source, frames)
    for frame, _, edit in fixture["edits"]:
        if fixture.get("grows"):
            place(data, frames, frame, edit)
        else:
            edit(data, pro.element_of(source, segments[frame]))
    return bytes(data), frames


# The frame whose core CRC-16 fails in "core-crc-fails": the frame after it codes its envelopes across frequency, so the band replication's own span ends there and only the core's
# dependent span (the frame and the three after it) reaches the frame 81; the file keeps 84 frames so that the frame is written.
CORE_CRC_FRAME = 78
CORE_CRC_FRAMES = 84
DROPPED_FRAME = 40
CUT_FRAME = FRAMES - 1
CUT_BYTES = 100
DROPPED_FRAMES = 120
DROPPED_CODES = ("mpeg-audio.mp3pro-element-missing", "mpeg-audio.main-data-overlap", "mpeg-audio.mp3pro")
CORE_CRC_FAR_FRAME = 40
CORE_CRC_FAR_FRAMES = 80


def core_crc_fails(core_frame=CORE_CRC_FRAME, count=CORE_CRC_FRAMES):
    """The source's first `count` frames with the core CRC-16 of frame core_frame stored and wrong. The source's frames are unprotected, so the 2 bytes of the CRC come out of
    the frame's own bytes: pro.grow first makes room (zero bytes) in the bit reservoir after the element of an earlier frame, up to the end of the frame's bytes, which no main data uses
    then, and the frame loses those 2 bytes at its end."""
    source = truncated(SOURCE, count)
    data = bytearray(source)
    frames = pro.frames_of(source)
    segments = pro.segments_of(source, frames)
    position, areas = 0, []
    for offset, length in frames:
        side = 9 if (data[offset + 3] >> 6) == 3 else 17
        areas.append((position, offset + 4 + side, length - 4 - side))
        position += length - 4 - side
    end = areas[core_frame][0] + areas[core_frame][2]
    place_of = {file + q: stream + q for stream, file, size in areas for q in range(size)}
    candidates = [k for k in range(core_frame + 1) if place_of[pro.element_of(source, segments[k])["positions"][-1]] + 1 <= end - 2]
    k = candidates[-1]
    element = pro.element_of(source, segments[k])
    count = end - (place_of[element["positions"][-1]] + 1)
    pro.grow(data, frames, element, count)
    offset, length = frames[core_frame]
    side = 9 if (data[offset + 3] >> 6) == 3 else 17
    header = bytearray(data[offset : offset + 4])
    header[1] &= 0xFE
    side_info = bytes(data[offset + 4 : offset + 4 + side])
    crc = mpeg.crc16(bytes(header[2:4]) + side_info) ^ 1
    area = bytes(data[offset + 4 + side : offset + length - 2])
    data[offset : offset + length] = bytes(header) + crc.to_bytes(2, "big") + side_info + area
    return bytes(data), frames


def joined(start, count):
    """The source's first FRAMES frames, then `count` frames of the mono file from its frame `start` on."""
    first, second = truncated(SOURCE), MONO.read_bytes()
    frames_b = pro.frames_of(second)
    data = first + second[frames_b[start][0] : frames_b[start + count][0]]
    return data, pro.frames_of(data)


def joined_to_stereo(count):
    """The mono file's first `count` frames, then the source's first FRAMES frames."""
    first = MONO.read_bytes()
    stereo = truncated(SOURCE)
    data = first[: pro.frames_of(first)[count][0]] + stereo[pro.frames_of(stereo)[0][0] :]
    return data, pro.frames_of(data)


def manifest(data, frames, description, change, code, also=(), is_detected=True, joined_mono=False, has_tag=True, note=None, first_mono=False, encoder_extra=None, confidence="Medium", cut_last=False):
    infos = []
    for index, (offset, length) in enumerate(frames):
        coding = stream_stats.read_frame(data, offset, length)
        bitrate = stream_stats.BITRATES[("1" if coding["version"] == "MPEG-1" else "2", coding["layer"])][coding["bitrate_index"]]
        infos.append(stream_stats.FrameInfo(offset, length, coding["version"], "III", coding["rate"], bitrate, coding=coding, truncated=cut_last and index == len(frames) - 1))
    audio = [f for f in infos if not f.truncated]
    statistics = stream_stats.coding_fields(infos, audio, sum(f.ticks for f in audio))
    encoder = {
        "tool": "Nero Burning ROM 2026 (28.0.1.7), mp3PRO output (the source file's encoder)",
        "info_frame": False,
        "version": "2",
        "layer": 3,
        "sample_rate": 22050,
        "channel_mode": "Joint stereo",
        "bitrate": 64,
        "protected": False,
        "copyright": False,
        "emphasis": "None",
    }
    encoder.update(encoder_extra or {})
    if first_mono:
        encoder["channel_mode"] = "Mono"
    if joined_mono:
        del encoder["bitrate"]
        encoder["channel_mode_changes"] = True
    result = {
        "description": description,
        "crosscheck": False,
        "derived": {
            "from": "sample-kit/external-nero-rom-mp3pro-cbr64.mp3",
            "sha256": hashlib.sha256(SOURCE.read_bytes()).hexdigest(),
            "note": note or f"Not an encoder's output: the first {FRAMES} frames of the source file with the bits of one mp3PRO element changed.",
            "changes": change if isinstance(change, list) else [change],
        },
        "encoder": encoder,
        "ffprobe_packets": [[o, CUT_BYTES if cut_last and k == len(frames) - 1 else n] for k, (o, n) in enumerate(frames)],
        "findings": sorted({*(["id3v2.frame-empty"] if has_tag else []), *([code] if code else []), *also}),
        "statistics": statistics,
    }
    if cut_last:
        result["guessenc_reads_otherwise"] = True
    result["detected_encoder"] = {"name": "mp3PRO encoder", "confidence": confidence} if is_detected else None
    if is_detected:
        result["enhancement"] = "mp3PRO"
    return result


def write(name, data, result):
    OUT.mkdir(parents=True, exist_ok=True)
    (OUT / f"{name}.mp3").write_bytes(data)
    (OUT / f"{name}.expected.json").write_text(json.dumps(result, indent=1, ensure_ascii=False) + "\n", encoding="utf-8", newline="\n")


def musicmatch_edits():
    """The MusicMatch-based fixtures: name, description, edits, findings. Bit numbers count from the first bit of the element's segment."""
    data = MUSICMATCH.read_bytes()
    frames = pro.frames_of(data)
    segments = pro.segments_of(data, frames)
    headers = [s["frame"] for s in segments if (e := pro.element_of(data, s)) and e["has_header"]]
    second = headers[1]
    # An element without a header codes its continuity bit, the coupling bit and then the grid, whose class takes two bits: the 3-bit border field starts at bit 24.
    return [
        dict(name="border-mismatches", edits=[
            (3, "the leading border of the first envelope, coded across time (class VARFIX), raised by 1 slot, the CRC recomputed", lambda d, e: put_field(d, e, 24, 3, 1)),
            (165, "the leading border of the first envelope, coded across frequency (class VARVAR), set to 0 where the frame before ended at 1, the CRC recomputed", lambda d, e: put_field(d, e, 24, 3, 0)),
        ], codes=["border-mismatch"]),
        dict(name="two-border-mismatches", edits=[
            (117, "the leading border of the first envelope, coded across time (class VARFIX), raised by 1 slot, the CRC recomputed", lambda d, e: put_field(d, e, 24, 3, 2)),
            (118, "the leading border of the first envelope, coded across time, raised by 1 slot, the CRC recomputed", lambda d, e: put_field(d, e, 24, 3, 1)),
        ], codes=["border-mismatch"]),
        dict(name="crossover-above-band-32", edits=[
            (second - 1, "the continuity bit cleared, the CRC recomputed", lambda d, e: put_field(d, e, 20, 1, 0)),
            (second, "the header's crossover band set to 6, which puts the crossover at band 36, the CRC recomputed", lambda d, e: put_field(d, e, 31, 3, 6)),
        ], codes=["header-invalid", "continuity-mismatch", "continuity-bit-clear"]),
        dict(name="continuity-clear-then-no-element", edits=[
            (second - 2, "the continuity bit cleared, the CRC recomputed", lambda d, e: put_field(d, e, 20, 1, 0)),
            (second - 1, "the first 2 bits of its ancillary data cleared, so that the frame carries no element", lambda d, e: pro.set_segment_bits(d, e["positions"], 0, 2, 0)),
            (second, "the header's crossover band set to 6, which puts the crossover at band 36, the CRC recomputed", lambda d, e: put_field(d, e, 31, 3, 6)),
        ], codes=["header-invalid", "continuity-mismatch", "continuity-bit-clear", "element-missing"]),
    ]


def put_field(data, element, bit, count, value):
    pro.put(data, element, bit, count, value)
    pro.fix_crc(data, element)


def musicmatch_manifest(data, frames, description, change, codes):
    source = json.loads(MUSICMATCH.with_suffix(".expected.json").read_text(encoding="utf-8"))
    audio = frames
    infos = []
    for offset, length in audio:
        coding = stream_stats.read_frame(data, offset, length)
        bitrate = stream_stats.BITRATES[("1" if coding["version"] == "MPEG-1" else "2", coding["layer"])][coding["bitrate_index"]]
        infos.append(stream_stats.FrameInfo(offset, length, coding["version"], "III", coding["rate"], bitrate, coding=coding))
    encoder = dict(source["encoder"])
    encoder["tool"] = "MusicMatch Jukebox 10 encoder plug-in (the source file's encoder)"
    return {
        "description": description,
        "crosscheck": False,
        "derived": {
            "from": "mp3pro/external-musicmatch10-mp3pro-44k-cbr64.mp3",
            "sha256": hashlib.sha256(MUSICMATCH.read_bytes()).hexdigest(),
            "note": f"Not an encoder's output: the first {MUSICMATCH_FRAMES} frames of the source file with the bits of one mp3PRO element changed.",
            "changes": change,
        },
        "encoder": encoder,
        "ffprobe_packets": [[o, n] for o, n in frames],
        "findings": sorted({"mpeg-audio.mp3pro", *codes}),
        "statistics": stream_stats.coding_fields(infos, infos, sum(f.ticks for f in infos)),
        "detected_encoder": source["detected_encoder"],
        "enhancement": "mp3PRO",
    }


def make_musicmatch():
    source = MUSICMATCH.read_bytes()
    frames = pro.frames_of(source)[:MUSICMATCH_FRAMES]
    cut = source[: pro.frames_of(source)[MUSICMATCH_FRAMES][0]]
    segments = pro.segments_of(cut, frames)
    for fixture in musicmatch_edits():
        data = bytearray(cut)
        for frame, _, edit in fixture["edits"]:
            element = pro.element_of(cut, segments[frame])
            assert element is not None and not element["has_header"] or not fixture["name"].endswith("-mismatches"), (fixture["name"], frame)
            edit(data, element)
        changes = [f"frame {frame} (counting from 0): {text}" for frame, text, _ in fixture["edits"]]
        description = (f"The first {MUSICMATCH_FRAMES} frames of MusicMatch's mp3PRO 64 kbps encode (MPEG-2 Layer III, 22,050 Hz, joint stereo) with the mp3PRO element of these frames changed: "
                       + "; ".join(f"frame {frame}, {text}" for frame, text, _ in fixture["edits"]) + ".")
        codes = [f"mpeg-audio.mp3pro-{c}" for c in fixture["codes"]]
        write(MUSICMATCH_PREFIX + fixture["name"], bytes(data), musicmatch_manifest(bytes(data), frames, description, changes, codes))


# The frames before the first accepted header (docs/design/mp3pro.md, "What is withheld"): MusicMatch Jukebox 10's encodes with the headers of their first frames removed, or the first header rejected.
HEADER_FRAMES = 80
HEADER_SOURCES = [
    dict(name="cbr64-before-header", source="external-musicmatch10-mp3pro-44k-cbr64", strips=[0], rejects=[], codes=["before-header"], kind="stereo, 64 kbps",
         what="the header of frame 0 removed from the element (the first header is in frame 38)",
         seen="MusicMatch Jukebox 10 writes the core upsampled to 44,100 Hz before the first accepted header, with band replication off."),
    dict(name="cbr32-before-header", source="external-musicmatch10-mp3pro-44k-cbr32", strips=[0, 3], rejects=[], codes=["before-header"], kind="mono, 32 kbps, with pseudo-stereo", frames=160,
         what="the headers of frames 0 and 3 removed from their elements (the first header is in frame 36)",
         seen="MusicMatch Jukebox 10 writes the core upsampled to 44,100 Hz before the first accepted header, with band replication off, to both channels alike (a mono core); the pseudo-stereo starts with the header."),
    dict(name="vbr-q25-before-header", source="external-musicmatch10-mp3pro-44k-vbr-q25", strips=[1], rejects=[], codes=["before-header"], kind="stereo, variable bit rate with a VBRI header frame",
         what="the header of frame 1, the first frame with an element, removed from its element (the first header is in frame 39)",
         seen="MusicMatch Jukebox 10 writes the core upsampled to 44,100 Hz before the first accepted header, with band replication off, after the 1,152 samples it writes for the VBRI header frame."),
    dict(name="vbr-q25-first-header-rejected", source="external-musicmatch10-mp3pro-44k-vbr-q25", strips=[], rejects=[1], codes=["header-rejected", "decoded-as-core"], kind="stereo, variable bit rate with a VBRI header frame",
         what="the first bit of the header's field 1 set in frame 1, the first frame with an element, so that its header is rejected",
         seen="MusicMatch Jukebox 10 plays the file as the core alone at 22,050 Hz, under a 44,100 Hz header."),
]


def strip_header(data, frames, frame):
    """Removes the header bits from the element of `frame` (the 19 bits, and the 7 of the second extra group where its flag is set), clears the header flag and recomputes the CRC."""
    element = pro.element_of(data, pro.segments_of(data, frames)[frame])
    assert element is not None and element["has_header"], frame
    bits = pro.element_bits(data, element)
    length = 19 + (7 if bits[38] else 0)
    pro.store_bits(data, element, bits[:20] + bits[20 + length:], False)


def make_before_header():
    for case in HEADER_SOURCES:
        path = OUT / (case["source"] + ".mp3")
        source = path.read_bytes()
        count = case.get("frames", HEADER_FRAMES)
        frames = pro.frames_of(source)[:count]
        cut = source[: pro.frames_of(source)[count][0]]
        data = bytearray(cut)
        for frame in case["strips"]:
            strip_header(data, frames, frame)
        for frame in case["rejects"]:
            element = pro.element_of(data, pro.segments_of(bytes(data), frames)[frame])
            assert element is not None and element["has_header"], frame
            put_field(data, element, 20, 1, 1)
        base = json.loads(path.with_suffix(".expected.json").read_text(encoding="utf-8"))
        has_info = base["encoder"]["info_frame"]
        audio = frames[1:] if has_info else frames
        infos = []
        for offset, length in audio:
            coding = stream_stats.read_frame(bytes(data), offset, length)
            bitrate = stream_stats.BITRATES[("1" if coding["version"] == "MPEG-1" else "2", coding["layer"])][coding["bitrate_index"]]
            infos.append(stream_stats.FrameInfo(offset, length, coding["version"], "III", coding["rate"], bitrate, coding=coding))
        numbers = [str(n) for n in case["strips"] or case["rejects"]]
        change = f"frame{'s' if len(numbers) > 1 else ''} {' and '.join(numbers)} (counting from 0): " + case["what"]
        manifest = {
            "description": f"The first {count} frames of MusicMatch's mp3PRO encode ({case['kind']}, MPEG-2 Layer III, 22,050 Hz) with {case['what']}. "
                           "Observed as a black box: " + case["seen"],
            "crosscheck": False,
            "derived": {
                "from": f"mp3pro/{case['source']}.mp3",
                "sha256": hashlib.sha256(source).hexdigest(),
                "note": f"Not an encoder's output: the first {count} frames of the source file with the bits of the mp3PRO elements changed.",
                "changes": [change],
            },
            "encoder": base["encoder"],
            "ffprobe_packets": [[o, n] for o, n in audio],
            "findings": sorted({"mpeg-audio.mp3pro", *[f"mpeg-audio.mp3pro-{c}" for c in case["codes"]]}),
            "statistics": stream_stats.coding_fields(infos, infos, sum(f.ticks for f in infos)),
            "detected_encoder": base["detected_encoder"],
        }
        if "vbr_header_fields" in base:
            manifest["vbr_header_fields"] = base["vbr_header_fields"]
            # The VBRI header frame's counts are the source's, so a cut file differs from them.
            manifest["vbr_findings"] = [{"code": "mpeg-audio.vbr-frame-count-mismatch", "contains": "0x0"}, {"code": "mpeg-audio.vbr-byte-count-mismatch", "contains": "0x0"}]
        manifest["enhancement"] = "mp3PRO"
        write("derived-musicmatch10-mp3pro-44k-" + case["name"], bytes(data), manifest)


def make_synthetic():
    """The manifests of the streams that are not derived with this script's bit edits: the first 50 frames of a private generator's rewrite of Nero's file in which every element is written afresh (levels
    of the source, no time-coded envelopes), frames 39 to 45 of which carry a slot-coded block on bands 50 to 53, above the range's top band 47. `unbuildable-header-then-previous`: frame 38's header has its
    stop band set to 15 (a range of 39 bands, which cannot be built) and frame 39 carries the source's header again. `level-out-of-range-then-blocks`: the second channel's first envelope level of frame 30 is
    below 0 and no header follows. The files are committed as the private generator wrote them (encspect-private, notes/mp3pro-spec-compare) and cannot be rebuilt by this script; only their manifests are written here."""
    common = ["remuxed at 160 kbps (bitrate index 14, 522-byte frames, main_data_begin recomputed) so that the rewritten elements fit; the ID3v2 tag removed",
              "every element rewritten by a private generator from the levels of Nero's source (no time-coded envelopes)"]
    WITH_BLOCKS = ("unbuildable-header-then-previous", "level-out-of-range-then-blocks")
    blocks = "frames 39 to 45: a slot-coded block on bands 50 to 53, above the replicated range's top band 47"
    cases = [
        ("unbuildable-header-then-previous", ["frame 38: the header's stop band set to 15, a range of 39 bands, which cannot be built", "frame 39: the source's header again"],
         "frame 38's header has a stop band whose range cannot be built, frame 39 carries the source's header again, and frames 39 to 45 carry a slot-coded block on bands 50 to 53, above the range's top band. "
         "MusicMatch Jukebox 10 writes the block's bands from the frame after the unbuildable header; the decoder writes them too (the replicated range stays unbuilt until a header rebuilds it).",
         "mpeg-audio.mp3pro-header-invalid"),
        ("level-out-of-range-then-blocks", ["frame 30: the second channel's envelope level below 0 (out of range), the CRC valid"],
         "frame 30 has an envelope level below 0 in the second channel, and frames 39 to 45 carry a slot-coded block on bands 50 to 53, above the range's top band. MusicMatch Jukebox 10 does not write the block's bands "
         "(no header rebuilt the range), and the decoder must not either: the lost frame leaves nothing set in its state.",
         "mpeg-audio.mp3pro-envelope-out-of-range"),
    ]
    cases.append(("stop-band-one-step-down", ["frame 38: the header's stop band one step lower (the range one band narrower at the top); the source's header again in frame 76 (frames 0 to 79 kept)"],
                  "frame 38's header has its stop band one step lower than the source's and frame 76 carries the source's header again, so the replicated range changes at both frames. MusicMatch Jukebox 10 and the decoder agree within 1 LSB there "
                  "(the first frame with new tables keeps the old tables' generation in its first six slots and adds only the rising half of the new prediction).",
                  None))
    cases.append(("stop-band-down-later-leading-border", ["frame 38: the header's stop band one step lower, after a frame 37 whose last border leaves slots to the next frame, so that the frame's leading border is at slot 4; the source's header again in frame 76"],
                  "frame 38's header has its stop band one step lower than the source's and its leading border at slot 4 (the frame before it ends after its last slot), and frame 76 carries the source's header again. "
                  "A decoder whose first six slots from the border are the new tables' alone (the low band copy from the new layout plus the rising half of the new prediction) agrees with MusicMatch Jukebox 10 within 1 LSB there.",
                  "mpeg-audio.mp3pro-border-mismatch"))
    for stem, own, text, code in cases:
        name = PREFIX + stem
        data = (OUT / f"{name}.mp3").read_bytes()
        frames = pro.frames_of(data)
        description = (f"The first {len(frames)} frames of a rewrite of Nero's mp3PRO 64 kbps file (remuxed at 160 kbps, without its ID3v2 tag; MPEG-2 Layer III, 22,050 Hz, joint stereo) whose elements a private generator wrote afresh: " + text)
        result = manifest(data, frames, description, common + ([blocks] if stem in WITH_BLOCKS else []) + own, code, ["mpeg-audio.mp3pro"], True, has_tag=False, encoder_extra={"bitrate": 160},
                          note="Not an encoder's output: the source's levels rewritten into new elements by a private generator; the bytes are committed as written (encspect-private, notes/mp3pro-spec-compare) and are not rebuilt by `make_mp3pro_fixtures.py`, which writes only the manifest.")
        result["derived"]["from"] = "sample-kit/external-nero-rom-mp3pro-cbr64.mp3"
        write(name, data, result)


def main():
    make_synthetic()
    make_musicmatch()
    make_before_header()
    for fixture in FIXTURES:
        data, frames = derive(fixture)
        changes = [f"frame {frame} (counting from 0): {text}" for frame, text, _ in fixture["edits"]]
        description = f"The first {fixture.get('count', FRAMES)} frames of Nero's mp3PRO 64 kbps file (MPEG-2 Layer III, 22,050 Hz, joint stereo) with the mp3PRO element of " + (
            f"frame {fixture['edits'][0][0]} changed: {fixture['edits'][0][1]}." if len(changes) == 1 else
            "these frames changed, each in its own way: " + "; ".join(f"frame {frame}, {text}" for frame, text, _ in fixture["edits"]) + ".")
        keeps = fixture.get("keeps_signature", True)
        codes = [f"mpeg-audio.mp3pro-{c}" for c in fixture["codes"]]
        write(PREFIX + fixture["name"], data, manifest(data, frames, description, changes, codes[0] if codes else ("mpeg-audio.mp3pro" if keeps else None), codes[1:] + (["mpeg-audio.mp3pro"] if keeps else []), keeps, note=f"Not an encoder's output: the first {fixture.get('count', FRAMES)} frames of the source file with the bits of one mp3PRO element changed."))
    for core_frame, count, name, tail in (
        (CORE_CRC_FRAME, CORE_CRC_FRAMES, "core-crc-fails", "The mp3PRO element of the next frame codes across frequency, so every frame it affects is among the core's dependent span, the frame and the three after it."),
        (CORE_CRC_FAR_FRAME, CORE_CRC_FAR_FRAMES, "core-crc-fails-far-from-frequency-coded", "The next frame whose elements all code across frequency is frame 76, far away: the core's dependent span, the frame and the three after it, is all that is left out, since the band replication's coded values are intact."),
    ):
        data, frames = core_crc_fails(core_frame, count)
        core_crc_encoder = {"protected_frames": [core_frame]}
        change = f"frame {core_frame} (counting from 0): the protection bit set and a wrong CRC-16 stored after the header, the two bytes taken from the frame's end"
        description = (f"The first {count} frames of Nero's mp3PRO 64 kbps file (MPEG-2 Layer III, 22,050 Hz, joint stereo) with the CRC-16 of the core's frame {core_frame} stored and wrong "
                       "(the source's frames are unprotected; the bit reservoir is moved on by the bytes the frame gives up, so that every frame reads the same main data as before). " + tail)
        write(PREFIX + name, data, manifest(data, frames, description, change, "mpeg-audio.crc-mismatch", ["mpeg-audio.mp3pro"], True, note=f"Not an encoder's output: the first {count} frames of the source file with one frame protected and its CRC-16 wrong.", encoder_extra=core_crc_encoder, confidence="Low"))
    # The last frame cut short and the first two bytes of its ancillary data zeroed: they lie before the cut, in the frame before it (the frame's main data begin 79 bytes back), and the analyzer
    # leaves the cut frame's segment out of the signature (its side information is intact, so the segment before it stays in) and finds the signature in the others, where mp3guessenc,
    # which ANDs every segment into its signature, finds none.
    source = truncated(SOURCE)
    source_frames = pro.frames_of(source)
    data = bytearray(source)
    positions = pro.segments_of(source, source_frames)[CUT_FRAME]["positions"]
    assert max(positions[:2]) < source_frames[CUT_FRAME][0] + CUT_BYTES
    data[positions[0]] = 0
    data[positions[1]] = 0
    data = bytes(data[: source_frames[CUT_FRAME][0] + CUT_BYTES])
    frames = source_frames[:CUT_FRAME + 1]
    change = [f"frame {CUT_FRAME} (counting from 0): the first two bytes of its ancillary data, at {positions[0]:#x} and {positions[1]:#x} in the file, set to zero", f"frame {CUT_FRAME}: cut after its first {CUT_BYTES} bytes, the end of the file"]
    description = (f"The first {FRAMES} frames of Nero's mp3PRO 64 kbps file (MPEG-2 Layer III, 22,050 Hz, joint stereo), the last one (frame {CUT_FRAME}) cut after {CUT_BYTES} of its {source_frames[CUT_FRAME][1]} bytes, "
                   f"and the first two bytes of its ancillary data (the mp3PRO signature and the start of its element, which lie in the frame before it) set to zero: the analyzer leaves the cut frame's segment out of the signature, "
                   "finds mp3PRO in the others and says so with a lower confidence; mp3guessenc ANDs the zero bytes into the signature and finds none.")
    write(PREFIX + "damaged-frame-signature", data, manifest(data, frames, description, change, "mpeg-audio.mp3pro", ["mpeg-audio.frame-truncated"], True, confidence="Low", cut_last=True,
                                                          note=f"Not an encoder's output: the first {FRAMES} frames of the source file with the last frame cut short and the signature bytes of its ancillary data zeroed."))
    # A whole frame of the stream removed: the next frame's main data begin in it, so the core cannot decode the frames that need them (a core frame whose main data are not
    # available, in the middle of a stream), and the decoder opens the span of a gap.
    source = truncated(SOURCE, DROPPED_FRAMES + 1)
    source_frames = pro.frames_of(source)
    data = source[: source_frames[DROPPED_FRAME][0]] + source[source_frames[DROPPED_FRAME + 1][0] :]
    data = bytearray(data)
    data[source_frames[DROPPED_FRAME][0] + 4] = 10
    data = bytes(data)
    frames = pro.frames_of(data)
    description = (f"The first {DROPPED_FRAMES + 1} frames of Nero's mp3PRO 64 kbps file (MPEG-2 Layer III, 22,050 Hz, joint stereo) with the whole of frame {DROPPED_FRAME} removed, and the main-data pointer of the next frame (now frame {DROPPED_FRAME}) set to 10 bytes, "
                   f"so that it decodes the last 10 bytes of the frame before it and bits that are not its own, and its mp3PRO element is missing (the frame is lost); the frame after it (now frame {DROPPED_FRAME + 1}) points back further than the reservoir holds, so its "
                   f"main data are not available, in the middle of a stream, and the span of a gap follows. {DROPPED_FRAMES} frames remain. Observed as a black box: MusicMatch Jukebox 10 decodes the file to {DROPPED_FRAMES * 1152:,} samples per channel, one frame of output for every frame of the file, where the analyzer writes none for the lost frame and the frames of its span.")
    write(PREFIX + "frame-dropped", data, manifest(data, frames, description, [f"frame {DROPPED_FRAME} (counting from 0): the whole frame removed", f"frame {DROPPED_FRAME + 1}, now frame {DROPPED_FRAME}: the main-data pointer set to 10 bytes"], DROPPED_CODES[0], list(DROPPED_CODES[1:]), True, note="Not an encoder's output: a frame of the source file removed.", confidence="Low"))
    data, frames = joined_to_stereo(24)
    change = "frames 24 on (counting from 0): the audio of Nero's mp3PRO 64 kbps file (external-nero-rom-mp3pro-cbr64.mp3) after the mono file's 24 frames"
    description = "The first 24 frames of Nero's mp3PRO mono 32 kbps file, then the first 80 frames of Nero's mp3PRO 64 kbps file (joint stereo), so that the core's channel mode changes mid-stream from mono to stereo, where an mp3PRO decoder would change its channel count."
    write(PREFIX + "stereo-after-mono", data, manifest(data, frames, description, change, "mpeg-audio.mp3pro-channels-changed", ["mpeg-audio.mp3pro", "mpeg-audio.channel-mode-changed"], True, True, note="Not an encoder's output: 24 frames of Nero's mono file, then 80 frames of the source file, with no change to a frame.", first_mono=True))
    data, frames = joined(0, 24)
    change = "frames 80 on (counting from 0): the audio of Nero's mp3PRO mono 32 kbps file (external-nero-rom-mp3pro-mono-cbr32.mp3) instead of the source's"
    description = "The first 80 frames of Nero's mp3PRO 64 kbps file (joint stereo), then 24 frames of Nero's mp3PRO mono 32 kbps file from its first frame, so that the core turns from stereo to mono mid-stream: the decoder keeps its two channels and applies each mono element to both."
    write(PREFIX + "channels-changed", data, manifest(data, frames, description, change, "mpeg-audio.channel-mode-changed", ["mpeg-audio.mp3pro"], True, True))
    data, frames = joined(10, 14)
    change = "frames 80 on (counting from 0): the audio of Nero's mp3PRO mono 32 kbps file (external-nero-rom-mp3pro-mono-cbr32.mp3) from its frame 10 on, which is not a header frame"
    description = (
        "The first 80 frames of Nero's mp3PRO 64 kbps file (joint stereo), then 14 frames of Nero's mp3PRO mono 32 kbps file from its frame 10 on: the mono elements that follow have no header "
        "of their own, and the stored header is a stereo one."
    )
    write(PREFIX + "element-type-changed", data, manifest(data, frames, description, change, "mpeg-audio.mp3pro-element-type-changed",
                                                         ["mpeg-audio.mp3pro", "mpeg-audio.channel-mode-changed", "mpeg-audio.mp3pro-element-missing"], True, True))

    cut = CUT_AT
    source = SOURCE.read_bytes()
    all_frames = pro.frames_of(source)
    data = source[all_frames[cut][0] : all_frames[cut + FRAMES][0]]
    description = (f"Nero's mp3PRO 64 kbps file (MPEG-2 Layer III, 22,050 Hz, joint stereo) cut from its frame {cut} (counting from 0) for {FRAMES} frames, as a stream cut mid-way: the first frame's main data begin before the cut and its element lies before the cut too, "
                   "so it cannot be located and gets no band replication; the first-frame gate judges the first element inside the stream, which it passes (MusicMatch Jukebox 10 decodes the same where it opens such a file).")
    note = f"Not an encoder's output: {FRAMES} frames of the source file from its frame {cut} on, with no tag and no change to a frame."
    write(PREFIX + "cut-mid-stream", data, manifest(data, pro.frames_of(data), description, f"frames 0 to {cut - 1} and from {cut + FRAMES} on removed", "mpeg-audio.mp3pro", ["mpeg-audio.main-data-before-stream"], True, False, False, note, confidence="Low"))


if __name__ == "__main__":
    main()
