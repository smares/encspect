#!/usr/bin/env python3
"""Writes the fixtures of tests/fixtures/dcc-studio: DCC-Studio's .mpp files (docs/formats/dcc-studio.md).

Without arguments: the built files, each a few records of the committed 44.1 kHz encode (or of the 48 kHz one) with one thing changed. CI runs this.
With --encode: the encodes of CrO2 (cro2_tool.py), from wma_signals.py's "tones", first; written by hand and committed, since they need cargo.

A manifest records the rate field, the sampling rate, the record's length, the frames as [offset, length] (read here, independently of the analyzer) and the findings
the analyzer must report.
"""

import argparse
import json
import pathlib
import struct
import tempfile

import wma_signals

ROOT = pathlib.Path(__file__).resolve().parents[2]
OUT = ROOT / "tests" / "fixtures" / "dcc-studio"

RECORDS = {32000: 576, 44100: 420, 48000: 384}
BUILT_RECORDS = 8


def frame_rate(header):
    return (44100, 48000, 32000)[(header[2] >> 2) & 3]


def frames(data, start=2):
    """The frames of a file whose records are sound: [offset, length] per record that starts with a header, the length that of the header at most the record's."""
    found = []
    position = start
    while position + 4 <= len(data) and data[position] == 0xFF and data[position + 1] & 0xFE == 0xFE:
        header = data[position : position + 4]
        rate = frame_rate(header)
        length = (384000 * 12 // rate + ((header[2] >> 1) & 1)) * 4
        length = min(length, RECORDS[rate], len(data) - position)
        found.append([position, length])
        position += RECORDS[rate]
    return found


def write(name, data, description, findings, listed=None, shows_frames=False, tool=None):
    OUT.mkdir(parents=True, exist_ok=True)
    (OUT / f"{name}.mpp").write_bytes(data)
    listed = frames(data) if listed is None else listed
    # The rate field stands at the start of the audio, behind the ID3v2 tag where there is one.
    start = 10 + data[9] if data.startswith(b"ID3") else 0
    rate = frame_rate(data[listed[0][0] :])
    manifest = {
        "description": description,
        "rate_field": struct.unpack_from("<H", data, start)[0],
        "sample_rate": rate,
        "record_bytes": RECORDS[rate],
        "frames": listed,
        "findings": findings,
    }
    if tool is not None:
        manifest["tool"] = tool
    # The frames fill the golden report; it keeps them where a finding points into one, and in the two-record file.
    if not shows_frames:
        manifest["golden_hides"] = ["frames"]
    (OUT / f"{name}.expected.json").write_text(json.dumps(manifest, indent=1) + "\n", encoding="utf-8", newline="\n")


def encode():
    import cro2_tool

    binary = cro2_tool.build()
    with tempfile.TemporaryDirectory() as temp:
        temp = pathlib.Path(temp)
        for rate, label in ((32000, "32k"), (44100, "44k"), (48000, "48k")):
            source = temp / f"s{label}.wav"
            wma_signals.write(source, rate, 2, 16, 0.5, "tones")
            cro2_tool.encode_studio(binary, source, temp)
            data = (temp / f"s{label}.mpp").read_bytes()
            write(f"external-cro2-{label}", data, f"CrO2 {cro2_tool.VERSION} -s on 0.5 s of tones with noise bursts, {rate} Hz, 2 channels: the .mpp it writes for DCC-Studio.", [],
                  tool=f"CrO2 {cro2_tool.VERSION} -s (crate SHA-256 {cro2_tool.SHA256})")
        # CrO2 writes no .mpp in these modes (-s takes stereo and dual channel), so the frames of its .mp1 go into records as -s lays them out at 44.1 kHz.
        for label, mode, channels, what in (("mixed", "x", 2, "stereo and joint stereo frames"), ("mono", "m", 1, "single channel frames")):
            source, stream = temp / f"{label}.wav", temp / f"{label}.mp1"
            wma_signals.write(source, 44100, channels, 16, 0.5, "tones")
            cro2_tool.encode(binary, ["-m", mode], source, stream)
            write(f"external-cro2-{label}", b"\x2c\x00" + records(stream.read_bytes()),
                  f"The .mp1 that CrO2 {cro2_tool.VERSION} -m {mode} writes for 0.5 s of tones with noise bursts, 44100 Hz, {what}, in records of 420 bytes: no .mpp is written in this mode.",
                  ["mpeg-audio.channel-mode-changed"] if mode == "x" else [],
                  tool=f"CrO2 {cro2_tool.VERSION} -m {mode} (crate SHA-256 {cro2_tool.SHA256})")


def records(stream):
    """The frames of a 44.1 kHz Layer I stream at 384 kbit/s as -s stores them: 416 bytes with the padding bit clear, then 4 zero bytes."""
    packed, position = b"", 0
    while position + 416 <= len(stream):
        frame = bytearray(stream[position : position + 416])
        padding = frame[2] & 2
        frame[2] &= 0xFD
        packed += bytes(frame) + bytes(4)
        position += 416 + 2 * padding
    return packed


def built():
    source = (OUT / "external-cro2-44k.mpp").read_bytes()
    record = RECORDS[44100]
    base = source[: 2 + BUILT_RECORDS * record]
    starts = [2 + i * record for i in range(BUILT_RECORDS)]

    def changed(offset, value):
        data = bytearray(base)
        data[offset] = value
        return bytes(data)

    write("built-rate-mismatch", b"\x30\x00" + base[2:], "A .mpp whose rate field states 48 kHz while its frames are at 44.1 kHz.", ["dcc-studio.rate-mismatch"])
    write("built-filling-not-zero", changed(starts[2] + 417, 0x55), "A .mpp with a byte that is not zero in the filling of its third record.", ["dcc-studio.filling-not-zero"])
    source48 = (OUT / "external-cro2-48k.mpp").read_bytes()
    source32 = (OUT / "external-cro2-32k.mpp").read_bytes()
    base48 = source48[: 2 + BUILT_RECORDS * RECORDS[48000]]
    padded = bytearray(base48)
    padded[2 + RECORDS[48000] + 2] |= 2
    write("built-padding-bit-set", bytes(padded), "A 48 kHz .mpp whose second frame sets its padding bit, for which its record has no room.", ["dcc-studio.padding-bit-set"], shows_frames=True)

    # A .mp1 as DCCU (DCCU/DCCU/DCCU.c, MIT) lays it out in a .mpp: every frame unchanged, four zero bytes after the 416-byte ones.
    stream = (ROOT / "tests" / "fixtures" / "mpeg-audio" / "layer1" / "external-cro2-stereo.mp1").read_bytes()
    kept = bytearray(b"\x2c\x00")
    position = 0
    for _ in range(BUILT_RECORDS):
        length = 420 if stream[position + 2] & 2 else 416
        kept += stream[position : position + length] + bytes(record - length)
        position += length
    write("built-padded-records", bytes(kept), "A 44.1 kHz .mpp whose frames keep their padding bit: a 420-byte frame fills its record, a 416-byte one is followed by four zero bytes.", [])

    cut = base[: starts[2] + 100] + base[starts[2] + 103 :]
    write("built-record-short", cut, "A .mpp with 3 bytes missing from its third record, which the next record cuts short.", ["dcc-studio.record-short"],
          [[starts[0], 416], [starts[1], 416], [starts[2], 416]] + [[s - 3, 416] for s in starts[3:]], shows_frames=True)
    write("built-first-record-lost", changed(starts[0], 0), "A .mpp whose first frame header is damaged: the file is found by the records after it.", ["dcc-studio.records-lost"], frames(base)[1:])

    def part(data, rate, count):
        return data[2 : 2 + count * RECORDS[rate]]

    def listed_of(parts):
        found, position = [], 2
        for data, rate in parts:
            for offset in range(0, len(data), RECORDS[rate]):
                found.append([position + offset, frames(b"\x00\x00" + data[offset : offset + RECORDS[rate]])[0][1]])
            position += len(data)
        return found

    for name, field, description, parts in (
            ("built-rate-change-48-32", b"\x30\x00", "A .mpp with three records at 48 kHz and then three at 32 kHz.",
             [(part(source48, 48000, 3), 48000), (part(source32, 32000, 3), 32000)]),
            ("built-rate-change-44-48-44", b"\x2c\x00", "A .mpp with three records at 44.1 kHz, three at 48 kHz and three at 44.1 kHz again.",
             [(part(source, 44100, 3), 44100), (part(source48, 48000, 3), 48000), (part(source, 44100, 3), 44100)])):
        write(name, field + b"".join(data for data, _ in parts), description, ["mpeg-audio.stream-changed"], listed_of(parts), shows_frames=True)

    write("built-record-cut", base[: starts[7] + 418], "A .mpp cut two bytes short of its last record, after the whole frame: read as cut, since bytes lost inside the frame look the same.", ["dcc-studio.record-short"], shows_frames=True)
    write("built-frame-cut", base[: starts[7] + 200], "A .mpp cut inside its last frame.", ["mpeg-audio.frame-truncated"], shows_frames=True)
    write("built-sync-lost", changed(starts[3], 0), "A .mpp whose fourth frame header is damaged: sync is lost for that record.",
          ["mpeg-audio.sync-lost"], [f for f in frames(base) if f[0] != starts[3]])
    lost = base[: starts[2] + 100] + base[starts[2] + 200 :]
    write("built-bytes-removed", lost, "A .mpp with 100 bytes missing from its third record, which the next record cuts.", ["mpeg-audio.frame-cut"],
          [[starts[0], 416], [starts[1], 416], [starts[2], 320]] + [[s - 100, 416] for s in starts[3:]], shows_frames=True)
    write("built-trailing", base + b"trailing", "A .mpp with eight bytes of text after its last record.", ["mpeg-audio.trailing-data"])
    write("built-two-records", base[: 2 + 2 * record], "The first two records of a .mpp: a file as short as this is still found.", [], shows_frames=True)
    tag = b"TAG" + b"Encspect DCC-Studio".ljust(30, b"\0") + bytes(94) + b"\xff"
    id3v2 = b"ID3\x04\x00\x00\x00\x00\x00\x11TIT2\x00\x00\x00\x07\x00\x00\x03Test\x00\x00"
    write("built-tagged", id3v2 + base + tag, "A .mpp between an ID3v2 and an ID3v1 tag.", [], [[f[0] + len(id3v2), f[1]] for f in frames(base)])


def main():
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--encode", action="store_true", help="write the CrO2 encodes first")
    args = parser.parse_args()
    if args.encode:
        encode()
    built()


if __name__ == "__main__":
    main()
