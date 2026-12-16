#!/usr/bin/env python3
"""Writes the mp3PRO fixtures of tests/fixtures/mpeg-audio/layer3 that are derived from Nero's mp3PRO files by changing a few bits of one element.

    python3 scripts/fixtures/make_mp3pro_fixtures.py

Each fixture is Nero's mp3PRO 64 kbps file (external-nero-rom-mp3pro-cbr64.mp3) with one change to the mp3PRO element of one frame (or, for the channel change, the
second half replaced by Nero's mono file), made with mp3pro_elements.py, which also recomputes the element's 7-bit CRC where the change should not fail it. Each raises the
one finding named in its manifest. The manifests are the one of an encoder-written file (the encoder is the source's) with the statistics stream_stats.py computes from the
frames. The script uses only the standard library and the shared helpers, and is deterministic, so CI reruns it and fails when the committed files differ.
"""

import hashlib
import json
import pathlib

import mp3pro_elements as pro
import stream_stats

ROOT = pathlib.Path(__file__).resolve().parents[2]
FIXTURES = ROOT / "tests" / "fixtures" / "mpeg-audio"
KIT = FIXTURES / "sample-kit"
SOURCE = KIT / "external-nero-rom-mp3pro-cbr64.mp3"
# The fixtures keep the first FRAMES frames of the files: the golden report of a frame is 20 kB.
FRAMES = 44
MONO = KIT / "external-nero-rom-mp3pro-mono-cbr32.mp3"
OUT = FIXTURES / "layer3"
PREFIX = "derived-nero-rom-mp3pro-cbr64-"


def flip(data, element, bit, fix):
    pro.put(data, element, bit, 1, 1 - pro.get(data, element, bit, 1))
    if fix:
        pro.fix_crc(data, element)


# The fixtures whose edit takes the mp3PRO signature (which every frame's ancillary data must carry) or the stream's evidence away: they have no Enhancement, Encoder or mpeg-audio.mp3pro.
NO_SIGNATURE = ("decoded-as-core", "element-missing")


# name, finding, frame, description of the change, edit(data, element). Bits count from the first bit of the element's segment (4-bit prefix, 8-bit length, the CRC-present bit
# and the 7-bit CRC at bits 12 to 19, then the first bit of the header or the data at bit 20).
CASES = [
    dict(name="crc-mismatch", code="mpeg-audio.mp3pro-crc-mismatch", frame=20, text="one bit it covers flipped, the CRC left as it was",
         edit=lambda d, e: flip(d, e, 33, False)),
    dict(name="continuity-mismatch", code="mpeg-audio.mp3pro-continuity-mismatch", frame=20, text="the continuity bit flipped, the CRC recomputed",
         edit=lambda d, e: flip(d, e, 20, True)),
    dict(name="data-invalid", code="mpeg-audio.mp3pro-data-invalid", frame=20, text="a bit of its grid flipped, the CRC recomputed",
         edit=lambda d, e: flip(d, e, 21, True)),
    dict(name="header-rejected", code="mpeg-audio.mp3pro-header-rejected", frame=38, text="the first bit of its header's field 1 flipped, the CRC recomputed",
         edit=lambda d, e: flip(d, e, 20, True)),
    dict(name="header-invalid", code="mpeg-audio.mp3pro-header-invalid", frame=38, text="a bit of its header's start or stop band flipped, the CRC recomputed",
         edit=lambda d, e: flip(d, e, 24, True)),
    dict(name="envelope-out-of-range", code="mpeg-audio.mp3pro-envelope-out-of-range", frame=20, text="a bit of its header or data flipped, the CRC recomputed",
         edit=lambda d, e: flip(d, e, 35, True)),
    dict(name="reserved-bits", code="mpeg-audio.mp3pro-reserved-bits", frame=38, text="a reserved bit of its header set, the CRC recomputed",
         edit=lambda d, e: flip(d, e, 34, True)),
    dict(name="element-missing", code="mpeg-audio.mp3pro-element-missing", frame=20, text="the first byte of its element set to 0",
         edit=lambda d, e: d.__setitem__(e["positions"][0], 0)),
    dict(name="decoded-as-core", code="mpeg-audio.mp3pro-decoded-as-core", frame=0, text="the first byte of its element set to 0, which leaves the stream without the evidence of the first frames",
         edit=lambda d, e: d.__setitem__(e["positions"][0], 0)),
    dict(name="before-header", code="mpeg-audio.mp3pro-before-header", frame=0, text="the header flag of its element cleared",
         edit=lambda d, e: d.__setitem__(e["positions"][0], d[e["positions"][0]] & ~0x20)),
    dict(name="element-overlaps-main-data", code="mpeg-audio.mp3pro-element-overlaps-main-data", frame=20, text="the length of its element raised by 1 byte",
         edit=lambda d, e: raise_length(d, e)),
]


def raise_length(data, element):
    first, second = element["positions"][0], element["positions"][1]
    length = ((data[first] & 15) << 4 | data[second] >> 4) + 1
    data[first] = (data[first] & 0xF0) | (length >> 4)
    data[second] = (data[second] & 15) | ((length & 15) << 4)


def truncated(path, count=FRAMES):
    data = path.read_bytes()
    return data[: pro.frames_of(data)[count][0]]


def derive(case):
    source = truncated(SOURCE)
    data = bytearray(source)
    frames = pro.frames_of(source)
    segments = pro.segments_of(source, frames)
    element = pro.element_of(source, segments[case["frame"]])
    case["edit"](data, element)
    return bytes(data), frames


def joined(start, count):
    """The source's first 20 frames, then `count` frames of the mono file from its frame `start` on."""
    first, second = truncated(SOURCE), MONO.read_bytes()
    frames_a, frames_b = pro.frames_of(first), pro.frames_of(second)
    data = first[: frames_a[20][0]] + second[frames_b[start][0] : frames_b[start + count][0]]
    return data, pro.frames_of(data)


def manifest(data, frames, description, change, code, also=(), is_detected=True, joined_mono=False):
    infos = []
    for offset, length in frames:
        coding = stream_stats.read_frame(data, offset, length)
        bitrate = stream_stats.BITRATES[("1" if coding["version"] == "MPEG-1" else "2", coding["layer"])][coding["bitrate_index"]]
        infos.append(stream_stats.FrameInfo(offset, length, coding["version"], "III", coding["rate"], bitrate, coding=coding))
    statistics = stream_stats.coding_fields(infos, infos, sum(f.ticks for f in infos))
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
    if joined_mono:
        del encoder["bitrate"]
        encoder["channel_mode_changes"] = True
    result = {
        "description": description,
        "crosscheck": False,
        "derived": {
            "from": "sample-kit/external-nero-rom-mp3pro-cbr64.mp3",
            "sha256": hashlib.sha256(SOURCE.read_bytes()).hexdigest(),
            "note": f"Not an encoder's output: the first {FRAMES} frames of the source file with the bits of one mp3PRO element changed.",
            "changes": [change],
        },
        "encoder": encoder,
        "ffprobe_packets": [[o, n] for o, n in frames],
        "findings": sorted({"id3v2.frame-empty", code, *also}),
        "statistics": statistics,
    }
    if is_detected:
        result["enhancement"] = "mp3PRO"
        result["detected_encoder"] = {"name": "mp3PRO encoder", "confidence": "Medium"}
    return result


def write(name, data, result):
    OUT.mkdir(parents=True, exist_ok=True)
    (OUT / f"{name}.mp3").write_bytes(data)
    (OUT / f"{name}.expected.json").write_text(json.dumps(result, indent=1, ensure_ascii=False) + "\n", encoding="utf-8", newline="\n")


def main():
    for case in CASES:
        data, frames = derive(case)
        change = f"frame {case['frame']} (counting from 0): {case['text']}"
        description = f"The first {FRAMES} frames of Nero's mp3PRO 64 kbps file (MPEG-2 Layer III, 22,050 Hz, joint stereo) with the mp3PRO element of frame {case['frame']} changed: {case['text']}."
        write(PREFIX + case["name"], data, manifest(data, frames, description, change, case["code"], case.get("also", [] if case["name"] in NO_SIGNATURE else ["mpeg-audio.mp3pro"]), case["name"] not in NO_SIGNATURE))
    data, frames = joined(0, 24)
    change = "frames 20 on (counting from 0): the audio of Nero's mp3PRO mono 32 kbps file (external-nero-rom-mp3pro-mono-cbr32.mp3) instead of the source's"
    description = "The first 20 frames of Nero's mp3PRO 64 kbps file (joint stereo), then 24 frames of Nero's mp3PRO mono 32 kbps file from its first frame, so that the core's channel mode changes mid-stream."
    write(PREFIX + "channels-changed", data, manifest(data, frames, description, change, "mpeg-audio.mp3pro-channels-changed", ["mpeg-audio.mp3pro", "mpeg-audio.channel-mode-changed"], True, True))
    data, frames = joined(10, 14)
    change = "frames 20 on (counting from 0): the audio of Nero's mp3PRO mono 32 kbps file (external-nero-rom-mp3pro-mono-cbr32.mp3) from its frame 10 on, which is not a header frame"
    description = (
        "The first 20 frames of Nero's mp3PRO 64 kbps file (joint stereo), then 14 frames of Nero's mp3PRO mono 32 kbps file from its frame 10 on: the mono elements that follow have no header "
        "of their own, and the stored header is a stereo one."
    )
    write(PREFIX + "element-type-changed", data, manifest(data, frames, description, change, "mpeg-audio.mp3pro-element-type-changed",
                                                         ["mpeg-audio.channel-mode-changed", "mpeg-audio.mp3pro-channels-changed", "mpeg-audio.mp3pro-element-missing"], False, True))


if __name__ == "__main__":
    main()
