#!/usr/bin/env python3
"""Writes the MPEG Layer III fixtures of tests/fixtures/mpeg-audio/layer3 that are derived from an encoder-written file by changing a few bytes.

    python3 scripts/fixtures/make_layer3_derived_fixtures.py

derived-nero-rom-mp3pro-cbr64-count1-signs-past-part2-3-length.mp3: the Nero mp3PRO fixture external-nero-rom-mp3pro-cbr64.mp3 (MPEG-2 Layer III, 22,050 Hz, joint stereo, 64 kbps) with the
part2_3_length of the second channel of its 301st frame raised by 96 bits. The first 12 of the 13 bytes of ancillary data that follow that channel's data in the source then
belong to its Huffman data (ISO/IEC 11172-3 2.4.2.7): the bits are read as count1 quadruples (11172-3 2.4.3.4.6), and the last quadruple that fits has its code word inside
part2_3_length and 2 of its 3 sign bits beyond it. The standard does not say what a decoder does with such a quadruple; Encspect drops it, as the outputs of FFmpeg and libmad
on this file show them doing, where minimp3 decodes it with the sign bits from beyond the granule (docs/formats/mpeg-audio.md, "Decoding"). That field
is the only field that differs from the source.

The manifest is the one of an encoder-written file (the encoder is the source's), with the statistics stream_stats.py computes from the frames. The script uses only the
standard library and the shared helpers, and is deterministic, so CI reruns it and fails when the committed files differ.
"""

import hashlib
import json
import pathlib

import stream_stats

ROOT = pathlib.Path(__file__).resolve().parents[2]
FIXTURES = ROOT / "tests" / "fixtures" / "mpeg-audio"
SOURCE = FIXTURES / "sample-kit" / "external-nero-rom-mp3pro-cbr64.mp3"
OUT = FIXTURES / "layer3"

NAME = "derived-nero-rom-mp3pro-cbr64-count1-signs-past-part2-3-length"
FRAME = 300
EXTRA_BITS = 96
# MPEG-2 stereo side information (ISO/IEC 13818-3 2.4.1.7): main_data_begin 8 bits, private bits 2, then per channel part2_3_length 12 bits, big_values 9, global_gain 8,
# scalefac_compress 9, window switching and the rest: 63 bits.
SIDE_INFO_BITS = 8 + 2
CHANNEL_BITS = 63
CHANNEL = 1


def frames_of(data):
    """The (offset, length) of each frame of the 64 kbps, 22,050 Hz MPEG-2 Layer III stream that follows the ID3v2 tag."""
    assert data[:3] == b"ID3"
    frames, at = [], 10 + ((data[6] << 21) | (data[7] << 14) | (data[8] << 7) | data[9])
    while at + 4 <= len(data) and data[at] == 0xFF and data[at + 1] & 0xFE == 0xF2:
        length = 72 * 64000 // 22050 + ((data[at + 2] >> 1) & 1)
        frames.append((at, length))
        at += length
    assert at == len(data), (at, len(data))
    return frames


def derive():
    source = SOURCE.read_bytes()
    data = bytearray(source)
    frames = frames_of(bytes(data))
    offset, length = frames[FRAME]
    assert data[offset + 1] & 1, "a protected frame's CRC would cover the side information"
    # The second channel's part2_3_length starts after the 4-byte header, main_data_begin, the private bits and the first channel's fields.
    bit = offset * 8 + 32 + SIDE_INFO_BITS + CHANNEL * CHANNEL_BITS
    assert bit % 8 + 12 <= 16
    field = int.from_bytes(data[bit // 8 : bit // 8 + 2], "big")
    shift = 16 - (bit % 8) - 12
    value = (field >> shift) & 0xFFF
    assert value == 706, value
    field = (field & ~(0xFFF << shift)) | ((value + EXTRA_BITS) << shift)
    data[bit // 8 : bit // 8 + 2] = field.to_bytes(2, "big")
    return bytes(data), frames


def manifest(data, frames):
    infos = []
    for offset, length in frames:
        coding = stream_stats.read_frame(data, offset, length)
        bitrate = stream_stats.BITRATES[("1" if coding["version"] == "MPEG-1" else "2", coding["layer"])][coding["bitrate_index"]]
        infos.append(stream_stats.FrameInfo(offset, length, coding["version"], "III", coding["rate"], bitrate, coding=coding))
    statistics = stream_stats.coding_fields(infos, infos, sum(f.ticks for f in infos))
    return {
        "description": (
            "Nero's mp3PRO 64 kbps file (MPEG-2 Layer III, 22,050 Hz, joint stereo) with the part2_3_length of the second channel of frame 300 raised by "
            f"{EXTRA_BITS} bits: its ancillary data become count1 quadruples, and the last one that fits has its code word inside part2_3_length and 2 of its 3 sign bits beyond it."
        ),
        "crosscheck": True,
        "derived": {
            "from": "sample-kit/external-nero-rom-mp3pro-cbr64.mp3",
            "sha256": hashlib.sha256(SOURCE.read_bytes()).hexdigest(),
            "note": "Not an encoder's output: the source file with one field of its side information changed.",
            "changes": [f"frame {FRAME} (counting from 0), channel {CHANNEL}: part2_3_length 706 to {706 + EXTRA_BITS}"],
        },
        "encoder": {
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
        },
        # The analyzer names no encoder: the signature of mp3PRO is gone with the ancillary data of frame 300 (the report's golden has no Encoder node).
        "detected_encoder": None,
        "ffprobe_packets": [[o, n] for o, n in frames],
        "findings": ["id3v2.frame-empty"],
        "statistics": statistics,
    }


def main():
    data, frames = derive()
    OUT.mkdir(parents=True, exist_ok=True)
    (OUT / f"{NAME}.mp3").write_bytes(data)
    text = json.dumps(manifest(data, frames), indent=1, ensure_ascii=False) + "\n"
    (OUT / f"{NAME}.expected.json").write_text(text, encoding="utf-8", newline="\n")


if __name__ == "__main__":
    main()
