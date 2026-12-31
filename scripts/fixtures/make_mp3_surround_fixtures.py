#!/usr/bin/env python3
"""Writes the fixtures of tests/fixtures/mpeg-audio/mp3-surround, derived from external-fhg-surround-cbr.mp3 (Fraunhofer's MP3 Surround encoder 1.5) by changing bytes of
its MP3 Surround elements (docs/design/mp3-surround.md, "What the files show": sync pattern 0xCF3, a length in bytes, a CRC-12 over the bytes after them).

    python3 scripts/fixtures/make_mp3_surround_fixtures.py

- element-crc-changed.mp3: one byte of the fifth element's data changed, so its CRC-12 fails.
- element-length-past-frame.mp3: the fifth element's length byte set to 255, which runs past the frame's ancillary data.
- element-sync-changed.mp3: the fifth element's first byte changed, so that segment has no element: one element fewer and the finding that a frame has none.
- element-cut.mp3: the file cut ten bytes into the last element, which cuts its last frame.
"""

import json
import pathlib

FIXTURES = pathlib.Path(__file__).resolve().parents[2] / "tests" / "fixtures" / "mpeg-audio"
SOURCE = "layer3/external-fhg-surround-cbr.mp3"
OUT = FIXTURES / "mp3-surround"


def crc12(data):
    crc = 0xFFF
    for byte in data:
        for bit in range(7, -1, -1):
            top = crc & 0x800
            crc = (crc << 1) & 0xFFF
            if bool(top) != bool(byte >> bit & 1):
                crc ^= 0x80F
    return crc


def elements(data):
    """The offsets and lengths of the elements that lie in one piece in the file."""
    found = []
    for at in range(len(data) - 4):
        if data[at] == 0xCF and data[at + 1] >> 4 == 3:
            length = (data[at + 1] & 15) << 4 | data[at + 2] >> 4
            stored = (data[at + 2] & 15) << 8 | data[at + 3]
            if length >= 4 and at + length <= len(data) and crc12(data[at + 4:at + length]) == stored:
                found.append((at, length))
    return found


def write(name, data, description, findings, elements_reported):
    OUT.mkdir(exist_ok=True)
    (OUT / f"{name}.mp3").write_bytes(bytes(data))
    manifest = {
        "description": description,
        "derived": {"from": f"mpeg-audio/{SOURCE}", "tool": "make_mp3_surround_fixtures.py"},
        "findings": findings,
        "elements": elements_reported,
        # The report golden is compared without the frames and the elements, which make it long.
        "golden_hides": ["frames"],
    }
    (OUT / f"{name}.expected.json").write_text(json.dumps(manifest, indent=1) + "\n", encoding="utf-8", newline="\n")


def main():
    source = (FIXTURES / SOURCE).read_bytes()
    found = elements(source)
    at, length = found[4]

    data = bytearray(source)
    data[at + 6] ^= 0x55
    write("element-crc-changed", data, "One byte of the fifth MP3 Surround element's data changed, so its CRC-12 fails; the stereo downmix is intact.",
          ["mpeg-audio.mp3-surround-crc-mismatch"], 22)

    data = bytearray(source)
    data[at + 1] = data[at + 1] & 0xF0 | 0x0F
    data[at + 2] = data[at + 2] & 0x0F | 0xF0
    write("element-length-past-frame", data, "The fifth MP3 Surround element's length set to 255 bytes, more than the frame's ancillary data holds.",
          ["mpeg-audio.mp3-surround-element-length"], 22)

    data = bytearray(source)
    data[at] ^= 0x10
    write("element-sync-changed", data, "The fifth MP3 Surround element's sync pattern changed, so the segment has no element.", ["mpeg-audio.mp3-surround-element-missing"], 21)

    last, _ = found[-1]
    write("element-cut", source[:last + 10], "The file cut ten bytes into its last MP3 Surround element, which cuts the last frame.", ["mpeg-audio.frame-truncated"], 21)
    print(f"Elements found in one piece: {len(found)}")


if __name__ == "__main__":
    main()
