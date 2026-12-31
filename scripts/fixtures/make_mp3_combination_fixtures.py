#!/usr/bin/env python3
"""Writes the fixtures of tests/fixtures/mpeg-audio/mp3-combinations (docs/design/mp3-combinations.md): the frames of two extensions' files one after the other,
and hand-built frames with an extension's data where no encoder can write them.

    python3 scripts/fixtures/make_mp3_combination_fixtures.py

The script uses only the standard library and the shared helpers, and is deterministic, so CI reruns it and fails when the committed files differ.
"""

import json
import pathlib

import make_mp3_surround_fixtures as surround_fixtures
import plusv_blocks as blocks

FIXTURES = pathlib.Path(__file__).resolve().parents[2] / "tests" / "fixtures" / "mpeg-audio"
OUT = FIXTURES / "mp3-combinations"
MP3PRO = "mp3pro/external-impload-mp3pro-44k-cbr64.mp3"
HALF_RATE = "mp3v/external-plusv-44k-stereo-cbr64.mp3"
FULL_RATE = "mp3v/external-plusv-44k-full-rate.mp3"
SURROUND = "layer3/external-fhg-surround-cbr.mp3"
MONO_CORE = "mp3v/external-plusv-44k-stereo-input-mono-core.mp3"

# kbit/s of Layer III by bitrate index, and the sample rates, for MPEG-1 and MPEG-2.
BITRATES = {3: [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320], 2: [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160]}
RATES = {3: [44100, 48000, 32000], 2: [22050, 24000, 16000]}


def frames(name, count):
    """The first audio frames of a fixture, without its ID3v2 tag and its VBR header frame."""
    data = (FIXTURES / name).read_bytes()
    at = 0
    if data[:3] == b"ID3":
        at = 10 + sum(data[6 + k] << 7 * (3 - k) for k in range(4))
    found = []
    while len(found) < count and at + 4 <= len(data):
        head = data[at : at + 4]
        if head[0] != 0xFF or head[1] & 0xE0 != 0xE0:
            at += 1
            continue
        version = head[1] >> 3 & 3
        length = (144 if version == 3 else 72) * BITRATES[version][head[2] >> 4] * 1000 // RATES[version][head[2] >> 2 & 3] + (head[2] >> 1 & 1)
        frame = data[at : at + length]
        at += length
        if not found and any(tag in frame[:60] for tag in (b"Xing", b"Info", b"VBRI")):
            continue
        found.append(frame)
    return b"".join((found * (count // max(len(found), 1) + 1))[:count])


def element(size=30):
    """An MP3 Surround element of the 5.1 configuration with a right CRC-12."""
    data = bytes([0x60, 0x30] + list(range(2, size - 4)))
    crc = surround_fixtures.crc12(data)
    return bytes([0xCF, 0x30 | size >> 4, (size & 15) << 4 | crc >> 8, crc & 255]) + data


def plusv_segments(count):
    out, counter = [], 0
    for i in range(count):
        if i % 20 == 0:
            data = blocks.fat(3, 0, 2, noise=((10, 10, 10),) * 2) + blocks.lean(1, 0, noise_diffs=((0, 0, 0),) * 2)
            counter = 1
        else:
            data = b""
            for _ in range(2):
                counter = (counter + 1) % 3
                data += blocks.lean(counter, 0, noise_diffs=((0, 0, 0),) * 2)
        out.append(data)
    return out


def mpeg25(segments):
    """MPEG-2.5 Layer III frames at 11025 Hz and 64 kbit/s: silent, without a bit reservoir."""
    return b"".join(bytes([0xFF, 0xE3, 0x80, 0x00]) + bytes(17) + data + b"\x55" * (417 - 21 - len(data)) for data in segments)


def write(name, data, source, description, findings):
    OUT.mkdir(exist_ok=True)
    (OUT / f"{name}.mp3").write_bytes(data)
    manifest = {"description": description, "derived": {"from": source, "tool": "make_mp3_combination_fixtures.py"}, "findings": findings}
    (OUT / f"{name}.expected.json").write_text(json.dumps(manifest, indent=1) + "\n", encoding="utf-8", newline="\n")


def main():
    pro, plusv = frames(MP3PRO, 110), frames(HALF_RATE, 40)
    both = [f"mpeg-audio/{MP3PRO}", f"mpeg-audio/{HALF_RATE}"]
    findings = ["mpeg-audio.unexpected-extension"]
    write("mp3pro-then-mp3v", pro + plusv, both, "110 mp3PRO frames, then 40 MP3+V frames: the stream is named mp3PRO and the MP3+V frames are counted.", findings)
    write("mp3v-then-mp3pro", plusv + pro, both, "40 MP3+V frames, then 110 mp3PRO frames: the stream is named mp3PRO, which has more readable frames.", findings)
    write(
        "surround-then-mp3v",
        frames(SURROUND, 20) + frames(FULL_RATE, 30),
        [f"mpeg-audio/{SURROUND}", f"mpeg-audio/{FULL_RATE}"],
        "20 MP3 Surround frames, then 30 full-rate MP3+V frames: the elements' CRC-12 names the stream and the MP3+V frames are counted.",
        findings,
    )
    write("mp3pro-short-then-mp3v", frames(MP3PRO, 20) + plusv, both, "20 mp3PRO frames, then 40 MP3+V frames: the stream is named MP3+V, which has more readable frames, and the mp3PRO frames are counted.", findings)
    write("mp3pro-100-then-mp3v", frames(MP3PRO, 100) + frames(HALF_RATE, 30), both, "100 mp3PRO frames, then 30 MP3+V frames: the join is at the last frame the MP3+V scan reads before it knows the stream.", findings)
    write(
        "mp3v-mono-core-then-mp3pro",
        frames(MONO_CORE, 60) + frames(MP3PRO, 30),
        [f"mpeg-audio/{MONO_CORE}", f"mpeg-audio/{MP3PRO}"],
        "60 MP3+V frames whose blocks declare two channels over a mono core, then 30 mp3PRO frames: the stream is named MP3+V, decoded as the core alone.",
        findings + ["mpeg-audio.mp3v-channels-mismatch"],
    )
    write("surround-in-mpeg2", blocks.stream([element()] * 20, blocks.MPEG2), "hand-built", "20 silent MPEG-2 Layer III frames, each with an MP3 Surround element.", findings)
    write("mp3v-in-mpeg25", mpeg25(plusv_segments(40)), "hand-built", "40 silent MPEG-2.5 Layer III frames with MP3+V blocks.", findings)


if __name__ == "__main__":
    main()
