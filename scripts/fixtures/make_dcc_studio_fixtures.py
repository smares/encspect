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

OUT = pathlib.Path(__file__).resolve().parents[2] / "tests" / "fixtures" / "dcc-studio"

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


def write(name, data, description, findings, listed=None, shows_frames=False):
    OUT.mkdir(parents=True, exist_ok=True)
    (OUT / f"{name}.mpp").write_bytes(data)
    listed = frames(data) if listed is None else listed
    start = listed[0][0] - 2
    rate = frame_rate(data[listed[0][0] :])
    manifest = {
        "description": description,
        "rate_field": struct.unpack_from("<H", data, start)[0],
        "sample_rate": rate,
        "record_bytes": RECORDS[rate],
        "frames": listed,
        "findings": findings,
    }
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
            write(f"external-cro2-{label}", data, f"CrO2 {cro2_tool.VERSION} -s on 0.5 s of tones with noise bursts, {rate} Hz, 2 channels: the .mpp it writes for DCC-Studio.", [])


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
    write("built-padding-bit-set", changed(starts[1] + 2, base[starts[1] + 2] | 2),
          "A .mpp whose second frame sets its padding bit, so that the frame takes the whole record.", ["dcc-studio.padding-bit-set"], shows_frames=True)
    write("built-record-cut", base[: starts[7] + 418], "A .mpp cut two bytes short of its last record, after the whole frame.", ["dcc-studio.record-cut"], shows_frames=True)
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
