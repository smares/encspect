"""AAC in LATM and LOAS (ISO/IEC 14496-3 1.7), written around the access units of committed MP4 fixtures, whose places their committed reports state.

The syntax is written from Tables 1.43, 1.48, 1.49, 1.51 and 1.52. aac_block_fixtures.py writes these with its other fixtures.

Run by itself it writes the files of FFmpeg's latm muxer, stream copies of the same MP4 fixtures, with ffmpeg of FFMPEG_VERSION on the path.
"""

import json
import subprocess
import sys
from pathlib import Path

from aac_block_fixtures import manifest

FIXTURES = Path(__file__).resolve().parents[2] / "tests" / "fixtures"


def find(node, name, out):
    if isinstance(node, dict):
        if node.get("name") == name:
            out.append(node)
        for value in node.values():
            find(value, name, out)
    elif isinstance(node, list):
        for value in node:
            find(value, name, out)
    return out


def last_bit(node):
    """Where the last field under a report's node ends, in bits: the bytes after it are padding."""
    ends = [last_bit(child) for child in node.get("children", [])]
    if "bitLength" in node:
        ends.append(node["offset"] * 8 + (node.get("bitOffset") or 0) + node["bitLength"])
    return max(ends)


def bits_of(data):
    return "".join(f"{b:08b}" for b in data)


def packed(text):
    text += "0" * (-len(text) % 8)
    return bytes(int(text[i:i + 8], 2) for i in range(0, len(text), 8))


def source(name, count):
    """The AudioSpecificConfig's bits and the first count access units of an MP4 fixture."""
    data = (FIXTURES / name).read_bytes()
    report = json.loads((FIXTURES / name).with_suffix(".report.json").read_text())
    asc = find(report, "AudioSpecificConfig", [])[0]
    units = [data[u["offset"]:u["offset"] + u["length"]] for u in find(report, "Access Unit", [])[:count]]
    return bits_of(data)[asc["offset"] * 8:last_bit(asc)], units


def value(number):
    """LatmGetValue(): how many bytes follow, then the value."""
    size = max(1, (number.bit_length() + 7) // 8)
    return f"{size - 1:02b}" + f"{number:0{8 * size}b}"


def config(asc, version=0, subframes=1, programs=1, other=None, crc=False, same_timing=True, fixed=None, fill=0, reserved=False):
    """StreamMuxConfig() of programs of one layer each, all with the first's AudioSpecificConfig; fixed is the payload length of frame length type 1."""
    text = str(version)
    if version == 1:
        text += "1" if reserved else "0"
        if reserved:
            return text
        text += value(0xFF)
    text += ("1" if same_timing else "0") + f"{subframes - 1:06b}" + f"{programs - 1:04b}"
    for program in range(programs):
        text += "000"
        if program:
            text += "1"
        else:
            text += asc if version == 0 else value(len(asc) + fill) + asc + "0" * fill
        text += "000" + "11111111" if fixed is None else "001" + f"{fixed - 20:09b}"
    if other is None:
        text += "0"
    elif version == 1:
        text += "1" + value(other)
    else:
        text += "1" + "0" + f"{other:08b}"
    if not crc:
        return text + "0"
    remainder = 0
    for bit in text:
        remainder = crc8_step(remainder, int(bit))
    return text + "1" + f"{remainder:08b}"


def crc8_step(remainder, bit):
    """One bit of the CRC with the generator x^8 + x^2 + x + 1 and the initial value 0 (1.8.4.5)."""
    feedback = (remainder >> 7) ^ bit
    return ((remainder << 1) & 0xFF) ^ (0x07 if feedback else 0)


def element(units, mux=None, layers=1, fixed=False, other=0, extra=0, declared=None):
    """AudioMuxElement() with the StreamMuxConfig mux, or with useSameStreamMux 1: the subframes' payload lengths and payloads, the other data and extra whole bytes
    after them. units holds a list of payloads (one per subframe), each repeated for every layer; declared replaces the first length written. Returns the element and
    the bit at which each first layer's payload begins."""
    text = "1" if mux is None else "0" + mux
    places = []
    for number, unit in enumerate(units):
        for layer in range(layers):
            if not fixed:
                length = declared if declared is not None and number == 0 and layer == 0 else len(unit)
                text += "11111111" * (length // 255) + f"{length % 255:08b}"
        places.append((len(text), len(unit)))
        text += bits_of(unit) * layers
    text += "1" * other
    text += "0" * (-len(text) % 8) + "0" * (8 * extra)
    return packed(text), places


def frame(body):
    return packed(f"{0x2B7:011b}" + f"{len(body):013b}") + body


def loas(elements):
    """The frames of the elements, and for every payload [the byte it begins in, the bytes it touches]."""
    data = b""
    rows = []
    for item in elements:
        if isinstance(item, bytes):
            data += item
            continue
        body, places = item
        for bit, length in places:
            absolute = (len(data) + 3) * 8 + bit
            rows.append([absolute // 8, length + (1 if absolute % 8 else 0)])
        data += frame(body)
    return data, rows


def frame_places(data):
    """[offset, length in the data] of every LOAS frame."""
    places, offset = [], 0
    while offset + 3 <= len(data):
        if data[offset] == 0x56 and data[offset + 1] >> 5 == 0x7:
            length = 3 + ((data[offset + 1] & 0x1F) << 8 | data[offset + 2])
            places.append([offset, min(length, len(data) - offset)])
            offset += length
        else:
            offset += 1
    return places


def taken(name, samples, **more):
    """The stream of the source fixture's manifest, with this many samples."""
    entry = json.loads((FIXTURES / name).with_suffix(".expected.json").read_text())["streams"][0]
    keys = ("codec", "sample_rate", "channels", "channel_mode", "channel_layout")
    return {**{k: entry[k] for k in keys}, "samples": samples, "is_vbr": True, **more}


def fixture(name, description, elements, origin, samples, fields, findings, rows=None, named=True, **more):
    data, places = loas(elements)
    skip = {"ffprobe": "not compared", "decode": "not compared", "faad": "faad2 reads no LOAS."}
    if named and origin == "aac/fdkaac-lc.m4a" or origin == "aac/fdkaac-he-v2-hierarchical.m4a":
        more["encoder"] = ["Fraunhofer FDK AAC encoder (fdk-aac)", "Medium"]
    streams = [taken(origin, samples, **more)] if origin else []
    # The access units of fdkaac-lc.m4a hold a window transition that is reported.
    if named and origin == "aac/fdkaac-lc.m4a":
        findings = [*findings, ["aac.window-slopes-differ", ""]]
    return name + ".loas", data, manifest(description, data, places if rows is None else rows, streams, fields, findings, skip=skip, fmt="LOAS")


MUX = "LOAS/Frames/Frame/StreamMuxConfig"


def plain(name, what, origin, count, frame_samples, every=4, findings=()):
    asc, units = source(origin, count)
    mux = config(asc)
    elements = [element([u], mux if i % every == 0 else None) for i, u in enumerate(units)]
    return fixture(name, what, elements, origin, count * frame_samples, {f"{MUX}/latmBufferFullness": "255", f"{MUX}/numSubFrames": "0"}, list(findings))


def fixtures():
    lc = "aac/fdkaac-lc.m4a"
    asc, units = source(lc, 24)
    mux = config(asc)
    out = [
        plain("lc", "Eight access units of AAC LC from fdkaac-lc.m4a in LOAS, the StreamMuxConfig in every fourth frame.", lc, 8, 1024),
        plain("he-v2", "Eight access units of HE-AAC v2 with hierarchical signaling from fdkaac-he-v2-hierarchical.m4a in LOAS.", "aac/fdkaac-he-v2-hierarchical.m4a", 8, 2048),
        plain("usac", "Six access units of Extended HE-AAC from xaac-fd-mono.m4a in LOAS: a long configuration whose end the parser has to find.", "aac/xaac-fd-mono.m4a", 6, 1024),
        plain("eld", "Six access units of ER AAC ELD with low delay MPEG Surround from xaac-eld-v2-48-512.m4a in LOAS.", "aac/xaac-eld-v2-48-512.m4a", 6, 1024),
    ]
    first = config(asc, version=1, subframes=2, other=12, crc=True, fill=6)
    out.append(fixture("version-1-subframes", "audioMuxVersion 1 with a stated configuration length and fill bits, two subframes, 12 bits of other data and a CRC.",
                       [element(units[2 * i:2 * i + 2], first, other=12) for i in range(4)], lc, 8 * 1024,
                       {f"{MUX}/audioMuxVersion": "1", f"{MUX}/numSubFrames": "1", f"{MUX}/otherDataLenBits": "12"}, []))
    same = units[3]
    fixed = config(asc, fixed=len(same))
    out.append(fixture("fixed-length", "Frame length type 1: one access unit four times, its length stated in the StreamMuxConfig.",
                       [element([same], fixed, fixed=True) for _ in range(4)], lc, 4 * 1024, {f"{MUX}/frameLength": str(len(same) - 20)}, [], named=False, is_vbr=False))
    two = config(asc, programs=2)
    out.append(fixture("two-programs", "Two programs with the same configuration and payloads; the first is the stream.", [element([u], two, layers=2) for u in units[:4]], lc, 4 * 1024,
                       {f"{MUX}/numProgram": "1", f"{MUX}/useSameConfig": "true"}, [["aac.loas-layers-ignored", "2 programs with 2 layers"]]))
    start = [element([u]) for u in units[:2]] + [element([u], mux) for u in units[2:6]]
    data = [b"\x00\x11\x22\x33\x44"] + start
    built = fixture("starts-mid-stream", "Five bytes of junk, two frames before the first StreamMuxConfig and four with it.", data, lc, 4 * 1024, {},
                    [["aac.leading-junk", "5 bytes"], ["aac.loas-before-configuration", "2 frames"]], named=False)
    built[2]["units"] = built[2]["units"][2:]
    out.append(built)
    reserved = config(asc, version=1, reserved=True)
    damaged = [element([units[10]], mux), element([units[0]], mux), element([units[1]]), b"\x01\x02\x03\x04\x05\x06\x07", element([units[2]], mux), element([units[3]]), element([units[4]]),
               element([units[5]], extra=3), element([units[6]], declared=2000), element([units[7]], reserved), element([units[8]], mux), element([units[9]])]
    built = fixture("damaged", "Seven bytes of junk between frames, three bytes after a frame's payload, a payload length past its frame, a StreamMuxConfig with the reserved "
                    "audioMuxVersionA 1 and a last frame that is cut.", damaged, lc, 11 * 1024, {},
                    [["aac.sync-lost", "7 bytes"], ["aac.loas-leftover", "3 bytes"], ["aac.frame-damaged", ""], ["aac.loas-config-unreadable", "reserved"], ["aac.frame-truncated", ""]],
                    lost_samples=3 * 1024)
    data, entry = built[1][:-40], {**built[2], "length": built[2]["length"] - 40}
    # A lost unit is the rest of its frame: the units of frames 7 and 8 (counted from 0) and of the last.
    frames = frame_places(data)
    for number in (7, 8, 10):
        offset, length = frames[number]
        entry["units"][number] = [offset + 3, length - 3]
    out.append((built[0], data, entry))
    other = config(source("aac/fdkaac-he-v2-hierarchical.m4a", 1)[0])
    out.append(fixture("config-change", "Four frames of AAC LC, then the StreamMuxConfig of another configuration, and bytes after the last frame.",
                       [element([u], mux) for u in units[:4]] + [element([u], other) for u in units[4:6]] + [b"\xAA" * 12], lc, 4 * 1024, {},
                       [["aac.loas-config-changed", ""], ["aac.trailing-data", "12 bytes"]]))
    # The units after the change are not read.
    del out[-1][2]["units"][4:]
    chunks = config(asc, same_timing=False)
    built = fixture("chunks", "Four frames, then one whose StreamMuxConfig sends access units in chunks, then two more.",
                    [element([u], mux) for u in units[:4]] + [element([units[4]], chunks)] + [element([u], mux) for u in units[5:7]], lc, 6 * 1024, {},
                    [["aac.loas-framing-not-read", ""]])
    del built[2]["units"][4]
    out.append(built)
    built = fixture("no-configuration", "Eighteen frames, each with useSameStreamMux 1.", [element([u]) for u in units[:18]], None, 0, {},
                    [["aac.no-configuration", ""], ["aac.loas-before-configuration", "18 frames"]], rows=[])
    out.append(built)
    return [("latm",) + f for f in out]


FFMPEG_VERSION = "ffmpeg version 8.0.1"


def external(name, origin, count, samples):
    """A stream copy of origin's count access units by FFmpeg, whose payloads are looked for in the frames as runs of bits."""
    target = FIXTURES / "aac" / "latm" / f"external-ffmpeg-{name}.loas"
    command = ["ffmpeg", "-v", "error", "-y", "-i", str(FIXTURES / origin), "-c", "copy", "-bitexact", "-f", "latm", str(target)]
    subprocess.run(command, check=True)
    data = target.read_bytes()
    _, units = source(origin, count)
    rows = []
    for (offset, length), unit in zip(frame_places(data), units, strict=True):
        at = bits_of(data[offset:offset + length]).index(bits_of(unit))
        rows.append([offset + at // 8, len(unit) + (1 if at % 8 else 0)])
    description = f"FFmpeg 8.0.1's stream copy of {Path(origin).name} into LOAS: ffmpeg -i {Path(origin).name} -c copy -bitexact -f latm."
    skip = {"ffprobe": "not compared", "decode": "not compared", "faad": "faad2 reads no LOAS."}
    slopes = [["aac.window-slopes-differ", ""]] if name == "lc" else []
    stream = taken(origin, samples, encoder=["Fraunhofer FDK AAC encoder (fdk-aac)", "Medium"])
    return target.stem + ".loas", data, manifest(description, data, rows, [stream], {f"{MUX}/latmBufferFullness": "255"}, slopes, skip=skip, fmt="LOAS")


def main():
    found = subprocess.run(["ffmpeg", "-version"], capture_output=True, text=True, check=True).stdout.splitlines()[0]
    if not found.startswith(FFMPEG_VERSION):
        sys.exit(f"{FFMPEG_VERSION} is required, found {found}")
    from make_mp4_fixtures import write_fixture
    for name, origin, frame_samples in (("lc", "aac/fdkaac-lc.m4a", 1024), ("he-v2", "aac/fdkaac-he-v2-hierarchical.m4a", 2048)):
        count = len(find(json.loads((FIXTURES / origin).with_suffix(".report.json").read_text()), "Access Unit", []))
        write_fixture(FIXTURES / "aac" / "latm", *external(name, origin, count, count * frame_samples))


if __name__ == "__main__":
    main()
