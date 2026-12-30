#!/usr/bin/env python3
"""Checks the AC-3 and E-AC-3 fixtures' manifests (tests/fixtures/ac3) against independent tools.

For every fixture, its manifest's "crosscheck" says what to confirm:

- "ffprobe": ffprobe (ffmpeg 8.0) must report the first stream's codec, sample rate and channels
  ("ffprobe_channels" where ffmpeg takes them from elsewhere, such as an MP4 box or the dependent
  substreams it mixes in), a channel layout that feeds the manifest's speakers (channel_layouts.py;
  ffmpeg places AC-3's only surround pair at the sides, the analyzer at the back as the WAVE channel
  mask does, so a lone pair counts as one position), and exactly the packets the manifest's frames
  make: ffmpeg's parser starts a packet at each AC-3 frame and each independent E-AC-3 frame, and
  joins dependent frames to the one before ("ffprobe_packets": "substream 0" where it starts one only at an independent
  frame of substream 0, and "ffprobe_fields": false where it then reads no sample rate or channels, "channels" where it reads only no channels). For raw files, ffprobe's bitrate must be the first
  packet's, unless "ffprobe_bitrate" is false (ffmpeg gives none for frames it cannot decode).
- "liba52" also holds the golden report's coding series to the audio blocks liba52 decodes, frame by frame (check_coding_series): a patched
  build of liba52 0.7.4's original source (a52_trace_tool.py) prints blksw of every channel, chincpl, rematflg and the end bins of each block, from
  which the checker computes, by the rules of ATSC A/52:2018 5.4.3.1, 5.4.3.8, 5.4.3.20 and 7.2.2.1, whether the block switches, couples and
  rematrixes, and the highest end bin; the series "Blocks with Block Switching", "Blocks with Coupling", "Blocks with Rematrixing" and "Coded
  Bandwidth" must hold exactly those, for every frame of a raw AC-3 file that liba52 decodes to its sixth block. E-AC-3 has no such reference,
  liba52 not decoding it; the coding fixtures' manifests carry the expected values ("coding"), computed by make_ac3_fixtures.py's model and held
  to the series by Ac3CodingSeriesTests.
- "decode": ffmpeg with CRC checking must decode each packet alone without an error, unless the
  packet holds a frame the manifest lists as one decoders reject ("damaged": cut or failing a CRC,
  or a dependent frame without its independent one), which it must reject, as it rejects the frames
  of independent substreams other than 0, which ffmpeg 8.0 does not decode (it refuses a substream ID but 0). MP4 files are decoded
  whole, without an error.
- "liba52": liba52 (a52_blocks.c, built here) must end each audio block of every frame in
  "block_ends" at the manifest's bit, and must not reject those frames.
- "skip_insertion" (E-AC-3): with the analyzer's report (--analyzer), every frame is rewritten with
  skip fields of one byte of 0xA5 inserted where the report puts each block's mantissas, the
  skip field syntax switched on and the frame size and CRC updated; ffmpeg must decode the rewritten
  file to exactly the same samples as the original, which it only does when every block's mantissas
  start where the report says. As a negative control, the skip field of each block of the first
  frame is moved a bit earlier and a bit later in turn, and each move must change the samples;
  a block whose mantissas take no bits cannot show a wrong position, so a fixture of such blocks
  turns the control off ("skip_control": false) with its reason. A block's mantissas end where the
  next block's start; the last block's end is not checked this way.
- "skip": the checks that are not run on the fixture, each with its reason.

Object audio (ETSI TS 103 420) is compared with both tools, by mapping their words to the analyzer's rather than
copying them:

- ffprobe's stream profile "Dolby Digital Plus + Dolby Atmos" is ffmpeg's reading of flag_ec3_extension_type_a in
  the additional bit stream information of the frames it decodes (the profile shows on the fixtures that set it), not of the EMDF payloads and not of the dec3 box
  (the fixtures' dec3 boxes carry neither the extension nor the JOC payload). It must name the profile exactly when
  a frame of the golden report sets HasExtensionTypeA.
- MediaInfo's "JOC" among the additional features (Format_AdditionalFeatures, "E-AC-3 JOC" as the format) is the
  analyzer's stream with object audio; its commercial name "Dolby Digital Plus with Dolby Atmos" follows from it;
  its ComplexityIndex is the dec3 box's complexity_index_type_a, "Not present" where the box does not set the
  flag, and the last frame's from the additional bit stream information (the analyzer's "Complexity Index Type
  A"), read only after a JOC payload has been seen (File_Ac3.cpp, Streams_Fill and Core_Frame); its
  NumberOfDynamicObjects is the object count of the last OAMD payload (object_audio_metadata_payload and
  program_assignment: the fixtures send dynamic objects only, so it equals the analyzer's "Object Count").
  MediaInfo takes a container wherever Ac3_EMDF_Test finds one before the frame's auxiliary data field; the
  fixtures that put it in that field, or break the test, name their evidence.

Every fixture is also compared with MediaInfo 26.01 (mediainfo_tool.py, check_mediainfo), against
its golden report: the format, dependent substreams, sample rate, channels and layout, bsid,
acmod, lfeon, bsmod (ServiceKind), dialnorm and its range, compr, dynrng, dsurmod and the Dolby
Surround modes, the nominal bitrate and mode, and the frames, samples, duration and stream size
(in MP4, the sample table's frame count). MediaInfo's own readings are asserted as such: it names the service "CM" where
bsmod is absent and gives dsurmod 0 where it is not coded. Fixtures on which it reads otherwise
name their evidence.

The analyzer's agreement with the manifests is checked by the tests (Ac3FixtureTests). Needs ffmpeg,
liba52-0.7.4-dev, mediainfo and a C compiler. Exits non-zero when anything disagrees.

    python3 scripts/fixtures/crosscheck_ac3_fixtures.py [--analyzer path/to/encspect]
"""

import json
import math
import pathlib
import re
import subprocess
import sys
import tempfile

import a52_trace_tool
import ac3_model as m
import channel_layouts
import mediainfo_tool as mi
import tool_versions

ROOT = pathlib.Path(__file__).resolve().parent
FIXTURES = ROOT.parents[1] / "tests" / "fixtures" / "ac3"
CHECKS = ("ffprobe", "ffprobe_fields", "ffprobe_bitrate", "decode", "liba52", "skip_insertion", "skip_control")


def ffprobe(path):
    out = subprocess.run(["ffprobe", "-v", "error", "-select_streams", "a", "-show_entries",
                          "stream=codec_name,profile,sample_rate,channels,channel_layout,bit_rate:packet=pos,size", "-of", "json", str(path)],
                         capture_output=True, text=True, check=True).stdout
    return mi.plain(json.loads(out))


def packets_of(data, frames):
    out = []
    for offset, length in frames:
        h = m.header(data, offset)
        if out and h and h["eac3"] and h["dependent"]:
            out[-1][1] += length
        else:
            out.append([offset, length])
    return out


def normalized(speakers):
    speakers = list(speakers)
    if "side left" in speakers and "back left" not in speakers:
        speakers = ["back left" if s == "side left" else "back right" if s == "side right" else s for s in speakers]
    return sorted(speakers)


def frame_nodes(report):
    return [n for n in mi.walk(report["root"]) if n.get("kind") == "Frame"]


def extension_complexities(report):
    """Per frame, complexity_index_type_a where the frame's additional bit stream information sets
    flag_ec3_extension_type_a, else None."""
    out = []
    for frame in frame_nodes(report):
        flag = next(find(frame, "HasExtensionTypeA"), None)
        complexity = next(find(frame, "Complexity Index Type A"), None)
        out.append(complexity["value"] if flag is not None and flag.get("value") is True and complexity is not None else None)
    return out


def objects_of(node):
    return int(str(node["value"]).split()[0]) if isinstance(node["value"], str) else int(node["value"])


def mediainfo_complexity(report):
    """What MediaInfo 26.01 reports as ComplexityIndex (File_Ac3.cpp, Streams_Fill): the dec3 box's
    value or "Not present", and the frames' where it differs. The frames' value is set by a frame's
    additional bit stream information once a JOC payload has been parsed, and cleared by every
    container."""
    stream_value = None
    seen_joc = False
    for frame in frame_nodes(report):
        if next(find(frame, "EMDF Container"), None) is not None:
            stream_value = None
        if next(find(frame, "JOC Header"), None) is not None:
            seen_joc = True
        flag = next(find(frame, "HasExtensionTypeA"), None)
        complexity = next(find(frame, "Complexity Index Type A"), None)
        if seen_joc and flag is not None and flag.get("value") is True and complexity is not None:
            stream_value = complexity["value"]
    box = next(find(report["root"], "dec3"), None)
    container = None
    if box is not None:
        flag = next(find(box, "HasExtensionTypeA"), None)
        complexity = next(find(box, "Complexity Index Type A"), None)
        if flag is not None and flag.get("value") is True and complexity is not None:
            container = complexity["value"]
    parts = []
    if box is not None and container is not None:
        parts.append(container)
    if box is not None and container is None and stream_value is not None:
        parts.append("Not present")
    if stream_value is not None and stream_value != container:
        parts.append(stream_value)
    if box is not None and container is not None and stream_value is None:
        parts.append("Not present")
    return " / ".join(str(p) for p in parts) or None


def mediainfo_dynamic_objects(data, report):
    """What MediaInfo 26.01 reports as NumberOfDynamicObjects: the object count of the last OAMD
    payload, read as File_Ac3.cpp does (object_audio_metadata_payload, program_assignment): a
    program of dynamic objects only has that many less one for an LFE channel; otherwise the count
    program_assignment gives, 0 without one. data holds the file; the report's node offsets are in it."""
    last = None
    for frame in frame_nodes(report):
        for payload in find(frame, "Payload"):
            if str(payload.get("value", "")).startswith("11 "):
                count = next((c for c in payload.get("children", []) if c["name"] == "Object Count"), None)
                if count is not None:
                    last = count
    if last is None:
        return None
    position = last["offset"] * 8 + last.get("bitOffset", 0)

    def read(width):
        nonlocal position
        skip = position % 8
        span = (skip + width + 7) // 8
        chunk = int.from_bytes(data[position // 8:position // 8 + span], "big")
        position += width
        return (chunk >> (span * 8 - skip - width)) & ((1 << width) - 1)

    bits = read(5)
    if bits == 0x1F:
        bits += read(7)
    objects = bits + 1
    if read(1):
        return objects - read(1)
    mask = read(4)
    if mask & 1:
        read(1)
        beds = read(3) + 2 if read(1) else 1
        for _ in range(beds):
            if not read(1):
                read(10) if read(1) else read(17)
    if mask & 2:
        read(3)
    if mask & 4:
        dynamic = read(5)
        if dynamic == 0x1F:
            dynamic += read(7)
        return dynamic + 1
    return 0


def check_ffprobe(path, data, manifest, problems):
    probe = ffprobe(path)
    streams = probe.get("streams", [])
    if not streams:
        problems.append("ffprobe finds no audio stream")
        return
    actual, expected = streams[0], manifest["streams"][0]
    codec = "eac3" if expected["codec"] == "E-AC-3" else "ac3"
    channels = manifest["crosscheck"].get("ffprobe_channels", expected["channels"])
    fields = manifest["crosscheck"].get("ffprobe_fields", True)
    rate_only = fields == "channels"
    if actual.get("codec_name") != codec:
        problems.append(f"ffprobe: {actual.get('codec_name')}, expected {codec}")
    if rate_only:
        if int(actual.get("sample_rate", 0)) != expected["sample_rate"]:
            problems.append(f"ffprobe: {actual.get('sample_rate')} Hz, expected {expected['sample_rate']} Hz")
        # The manifest's reason is that the decoder leaves the stream without channels: it expires when ffmpeg reports them.
        if int(actual.get("channels", 0)) != 0 or actual.get("channel_layout") not in (None, "unknown"):
            problems.append(f"ffprobe now reports {actual.get('channels')} channels ({actual.get('channel_layout')}); drop the channels skip")
    elif fields and (int(actual.get("sample_rate", 0)) != expected["sample_rate"] or int(actual.get("channels", 0)) != channels):
        problems.append(f"ffprobe: {actual.get('sample_rate')} Hz, {actual.get('channels')} channels; expected {expected['sample_rate']} Hz, {channels}")
    known = channel_layouts.FFMPEG.get(actual.get("channel_layout"))
    if fields is True and "ffprobe_channels" not in manifest["crosscheck"] and (known is None or normalized(known) != normalized(expected["channel_layout"])):
        problems.append(f"ffprobe's channel layout {actual.get('channel_layout')}, expected {expected['channel_layout']}")
    flagged = extension_complexities(mi.golden(path))
    expected_profile = "Dolby Digital Plus + Dolby Atmos" if any(c is not None for c in flagged) else None
    if actual.get("profile") not in ([expected_profile] if expected_profile else [None, "unknown"]):
        problems.append(f"ffprobe's profile {actual.get('profile')!r}, expected {expected_profile!r} (flag_ec3_extension_type_a set in {sum(c is not None for c in flagged)} frames)")
    packets = [[int(p["pos"]), int(p["size"])] for p in probe.get("packets", [])]
    expected_packets = packets_of(data, manifest["frames"]) if manifest["format"] == "AC-3" else packets_of_samples(data, manifest["frames"])
    if manifest["crosscheck"].get("ffprobe_packets") == "substream 0":
        # FFmpeg 8.0.1's parser starts a packet only at a frame of substream 0 (it refuses any other substream ID), so the
        # frames of the other substreams join the packet before.
        expected_packets = packets_of_substream_0(data, manifest["frames"])
    if packets != expected_packets:
        problems.append(f"ffprobe lists {len(packets)} packets, the manifest's frames make {len(expected_packets)}")
    if manifest["format"] == "AC-3" and expected_packets and manifest["crosscheck"].get("ffprobe_bitrate", True):
        offset, length = expected_packets[0]
        h = m.header(data, offset)
        rate = length * 8 * h["rate"] // (h["blocks"] * 256) if h["eac3"] else [32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384, 448, 512,
                                                                                 576, 640][h["bitrate_code"]] * 1000 >> max(0, h["bsid"] - 8)
        if int(actual.get("bit_rate", 0)) != rate:
            problems.append(f"ffprobe's bitrate {actual.get('bit_rate')}, the first packet's {rate}")


def packets_of_substream_0(data, frames):
    out = []
    for offset, length in frames:
        h = m.header(data, offset)
        if out and h and h["eac3"] and (h["dependent"] or h["substream"] != 0):
            out[-1][1] += length
        else:
            out.append([offset, length])
    return out


def packets_of_samples(data, frames):
    """MP4 samples: ETSI TS 102 366 F.2 puts six blocks of every substream into one sample; the fixtures' samples start where ffmpeg's packets do."""
    return packets_of(data, frames)


def check_decode(path, data, manifest, problems, work):
    damaged = set(manifest["crosscheck"].get("damaged", []))
    if manifest["format"] != "AC-3":
        result = subprocess.run(["ffmpeg", "-v", "error", "-err_detect", "crccheck", "-i", str(path), "-f", "null", "-"], capture_output=True, text=True)
        if result.stderr.strip():
            problems.append(f"ffmpeg reports errors: {result.stderr.strip().splitlines()[0]}")
        return
    kind = "eac3" if manifest["streams"][0]["codec"] == "E-AC-3" else "ac3"
    for offset, length in packets_of(data, manifest["frames"]):
        piece = work / "packet.bin"
        piece.write_bytes(data[offset:offset + length])
        result = subprocess.run(["ffmpeg", "-v", "error", "-err_detect", "crccheck", "-f", kind, "-i", str(piece), "-f", "null", "-"],
                                capture_output=True, text=True)
        # ffmpeg 8.0.1 decodes independent substream 0 only (it skips any other substream ID), so it rejects the others.
        bad = any(f[0] in damaged for f in manifest["frames"] if offset <= f[0] < offset + length) or m.header(data, offset)["substream"] != 0
        failed = bool(result.stderr.strip())
        if failed != bad:
            problems.append(f"ffmpeg {'rejects' if failed else 'decodes'} the packet at {offset}, which the manifest calls {'damaged' if bad else 'intact'}")


def check_liba52(tool, path, manifest, problems):
    lines = subprocess.run([str(tool), str(path)], capture_output=True, text=True, check=True).stdout.splitlines()
    found = {line.split()[0]: line.split()[2:] for line in lines}
    for offset, ends in manifest.get("block_ends", {}).items():
        if found.get(offset) != [str(e) for e in ends]:
            problems.append(f"liba52 ends the blocks of the frame at {offset} at {found.get(offset)}, the manifest at {ends}")


def series_units(series, count):
    """The values of each unit of a category series of the report, from its run-length codes (None for a block without a value)."""
    flat = [code for code, length in series["runs"] for _ in range(length)]
    counts = [c for c, units in series["valueCounts"] for _ in range(units)] if "valueCounts" in series else [series.get("valuesPerUnit", 1)] * count
    out, at = [], 0
    for c in counts:
        out.append(flat[at:at + c])
        at += c
    return out


def round_half_even(numerator, denominator):
    quotient, rest = divmod(numerator, denominator)
    return quotient + (1 if rest * 2 > denominator or (rest * 2 == denominator and quotient % 2) else 0)


# What check_coding_series compared, and the units it left out: printed at the end of a run.
CODING_COMPARED = []


def check_coding_series(path, problems):
    """Holds the coding series of an AC-3 file's golden report to liba52's decisions, unit by unit (see the module's documentation). Every
    frame is a unit of an AC-3 stream; a frame liba52 rejects or stops inside is left out, and so is a unit whose stream is E-AC-3."""
    report = mi.golden(path)
    frames = {f["offset"]: f for f in a52_trace_tool.trace(path)}
    compared = left_out = 0
    for stream in report["streams"]:
        by_name = {c["name"]: c for c in stream.get("categorySeries", [])}
        if stream["codec"] != "AC-3" or "Blocks with Block Switching" not in by_name:
            continue
        xs = next(s for s in stream["series"] if s["name"] == "Bitrate")["x"]
        units = {name: series_units(series, len(xs)) for name, series in by_name.items()}
        bandwidth = next(s for s in stream["series"] if s["name"] == "Coded Bandwidth")
        hertz = dict(zip(bandwidth["x"], bandwidth["values"]))
        for unit, x in enumerate(xs):
            frame = frames.get(int(x))
            if frame is None or frame["rejected"] or frame["error"] or len(frame["blocks"]) != 6:
                left_out += 1
                continue
            blocks = frame["blocks"]
            channels = len(blocks[0]["blksw"])
            expected = {
                "Blocks with Block Switching": [0 if any(b["blksw"]) else 1 for b in blocks],
                "Blocks with Coupling": [0 if b["chincpl"] else 1 for b in blocks] if channels > 1 else None,
                "Blocks with Rematrixing": [0 if b["acmod"] == 2 and b["rematflg"] else 1 for b in blocks],
            }
            for name, codes in expected.items():
                if name in units and units[name][unit] != codes:
                    problems.append(f"unit {unit} at {int(x)}: {name} {units[name][unit]}, liba52 decides {codes}")
            # A series exists where its tally node does: coupling from acmod 2, rematrixing at acmod 2 only.
            acmod = blocks[0]["acmod"]
            for name, wanted in (("Blocks with Coupling", acmod >= 2), ("Blocks with Rematrixing", acmod == 2)):
                if (name in units) != wanted:
                    problems.append(f"unit {unit} at {int(x)}: acmod {acmod} {'has' if name in units else 'lacks'} the series {name}")
            top = max(max(b["endmant"] + ([b["cplendmant"]] if b["chincpl"] else [])) for b in blocks)
            if hertz.get(x) != round_half_even(top * stream["sampleRate"], 512):
                problems.append(f"unit {unit} at {int(x)}: coded bandwidth {hertz.get(x)} Hz, liba52's end bins give {round_half_even(top * stream['sampleRate'], 512)} Hz")
            compared += 1
            if len(problems) > 5:
                return
    CODING_COMPARED.append((path.name, compared, left_out))


def bits_of(data):
    return "".join(f"{b:08b}" for b in data)


def bytes_of(bits):
    return bytes(int(bits[i:i + 8], 2) for i in range(0, len(bits), 8))


def report_frames(analyzer, path):
    doc = mi.plain(json.loads(subprocess.run([analyzer, "--json", str(path)], capture_output=True, text=True, check=True).stdout))
    frames = []

    def walk(node):
        for child in node.get("children", []):
            if child.get("kind") == "Frame":
                frames.append(child)
            else:
                walk(child)

    walk(doc[0]["root"])
    return frames


def find(node, name):
    if node["name"] == name:
        yield node
    for child in node.get("children", []):
        yield from find(child, name)


def insert_skips(data, frames, moved=None):
    """Every frame with a one-byte skip field before each block's mantissas; moved = (frame, block,
    bits) shifts one of them."""
    rewritten = bytearray()
    for index, frame in enumerate(frames):
        start, length = frame["offset"], frame["length"]
        bits = bits_of(data[start:start + length])

        def bit(node):
            return (node["offset"] - start) * 8 + node.get("bitOffset", 0)

        flag = bit(next(find(frame, "HasSkipFields")))
        mantissas = [bit(n) for n in find(frame, "Mantissas")]
        if moved is not None and moved[0] == index:
            mantissas[moved[1]] += moved[2]
        out = bits[:flag] + "1"
        previous = flag + 1
        for position in mantissas:
            out += bits[previous:position] + "1" + f"{1:09b}" + "10100101"
            previous = position
        out += bits[previous:len(bits) - 17]
        out += "0" * (-(len(out) + 17) % 16)
        out += bits[len(bits) - 17]
        words = (len(out) + 16) // 16
        out = out[:21] + f"{words - 1:011b}" + out[32:]
        body = bytes_of(out)
        rewritten += body + m.crc16(body[2:]).to_bytes(2, "big")
    return bytes(rewritten)


def pcm(source):
    return subprocess.run(["ffmpeg", "-v", "error", "-err_detect", "crccheck", "-f", "eac3", "-i", str(source), "-f", "s32le", "-"],
                          capture_output=True).stdout


def check_skip_insertion(analyzer, path, problems, work, control):
    data = path.read_bytes()
    frames = report_frames(analyzer, path)
    target = work / "rewritten.eac3"
    target.write_bytes(insert_skips(data, frames))
    original = pcm(path)
    if original != pcm(target):
        problems.append("ffmpeg decodes the file with skip fields at the report's mantissa positions to other samples")
    if not control:
        return
    blocks = sum(1 for _ in find(frames[0], "Mantissas"))
    for block in range(blocks):
        for shift in (-1, 1):
            target.write_bytes(insert_skips(data, frames, (0, block, shift)))
            if pcm(target) == original:
                problems.append(f"moving the skip field of block {block} of the first frame by {shift:+d} bit leaves the samples unchanged")


# MediaInfo's names for the bit stream modes (File_Ac3.cpp, AC3_Mode).
MEDIAINFO_SERVICES = ["CM", "ME", "VI", "HI", "D", "C", "E", "VO"]

# MediaInfo takes an E-AC-3 stream's bitrate from the first frame of each substream
# (File_Ac3.cpp, frmsizplus1_Max, set once) and calls it CBR (Streams_Fill, "CBR" by default);
# without a frame count of its own, it derives the duration from the file size and that bitrate, and
# the samples and stream size from the duration rounded to the millisecond.
FIRST_FRAME_RATE = "MediaInfo takes the bitrate of the first frame of each substream (File_Ac3.cpp, frmsizplus1_Max) and derives the duration, samples and stream size from it and the file size"
COMPLETE_FRAMES = "MediaInfo counts the complete frames as the file size over the first frame's size (File_Ac3.cpp, Streams_Finish: \"Only complete frames\"), where the analyzer counts the complete frames in its frame count and the cut one, with a finding, in its samples and lost samples only"
LEADING_JUNK = "MediaInfo derives the duration from the file size, junk included (File_Ac3.cpp, Streams_Finish), and the samples and stream size from it, where the analyzer counts the frames"
DEPENDENT_FIRST = "MediaInfo adds the channels and bitrate of the dependent frame the stream starts with, which A/52 Annex E 2.3.1.2 places after an independent frame and the analyzer reports without it, and derives the samples, duration and stream size from that bitrate"

ZERO_BYTES = "observed with MediaInfo 26.01: it takes the duration from the file size, the zero bytes between the frames included, and the samples and stream size from it, where the analyzer counts the frames"

VARYING_BLOCKS = ("MediaInfo's bitrate is the sum of the first frame sizes of the substreams over the number of blocks of the last frame it parsed (File_Ac3.cpp, Streams_Fill: "
                  "frmsiz_Total * SamplingRate / 32 / numblks, numblkscod set by every frame), where the analyzer's averages over frames whose number of blocks varies; "
                  "it derives the duration, samples and stream size from that bitrate and the file size")
SEPARATE_DEPENDENT = ("MediaInfo ends a frame group at a dependent substream whose ID is not the number of independent substreams so far (File_Ac3.cpp, Core_Size_Get: "
                      "substreamid != substreams_Count_Independant), so each dependent substream after the first is a frame of its own: 28 frames where the analyzer counts 4 program frames")
EIGHTH_DEPENDENT = ("MediaInfo's sum of the first frame sizes stops at index 7 of the 9 it keeps (File_Ac3.cpp, Streams_Fill: Pos2<8; Core_Frame: index strmtyp+substreamid), "
                    "which leaves out the eighth dependent substream")
CORE_AND_DEPENDENT = ("MediaInfo names the stream AC-3 as soon as one frame has bsid 9 or lower (File_Ac3.cpp, Core_Frame: Formats[bsid<=0x09?0:1]++; Streams_Fill: Formats[0]?\"AC-3\":\"E-AC-3\"), "
                      "where the analyzer reports the E-AC-3 stream that an AC-3 core with dependent frames makes (ETSI TS 102 366 J.1.5.2.2); its bitrate adds the core's nominal frame size and "
                      "the dependent frame's over the last frame's number of blocks (Streams_Fill: frmsiz_Total), 272 kbps, where the analyzer gives the core's nominal 192 kbps; "
                      "it calls that constant and derives the duration, samples and stream size from it and the file size")

AUXILIARY_FIELD = "MediaInfo searches the frame for the container but parses it only if it starts before the auxiliary data field (File_Ac3.cpp, Core_Frame: BitsAtEnd<EMDF_RemainPos), which this fixture's container, inside that field, does not"

# Fixtures on which MediaInfo reads a field differently, with the evidence.
MEDIAINFO_READS_OTHERWISE = {
    "bsid-10": {"format": "MediaInfo knows the frame size of bsid 0 to 9 and 11 to 16 only (File_Ac3.cpp, FrameSynchPoint_Test), so it never syncs on bsid 10, which A/52 does not define (Annex E 2.3.1.6 has decoders mute bsid 9 and 10, as the analyzer's ac3 finding cites)"},
    "bsid-9": {"duration": "MediaInfo gives bsid 9 frames 16 ms (File_Ac3.cpp, Streams_Finish, \"Unofficial hack for low sample rate\"), which disagrees with its own 6144 samples at 24000 Hz, 0.256 s"},
    "zero-bytes-eac3": dict.fromkeys(["samples", "duration", "stream size"], ZERO_BYTES),
    "zero-bytes-between-substreams": dict.fromkeys(["samples", "duration", "stream size"], ZERO_BYTES),
    "zero-bytes-before-stream-change": {"sample rate": "observed with MediaInfo 26.01: it reports one sample rate for the file, 44100, where the analyzer reports two streams, at 48000 Hz and at 44100 Hz",
                                        **dict.fromkeys(["samples", "duration", "stream size"], ZERO_BYTES)},
    "zero-bytes-before-configuration-change": dict.fromkeys(["samples", "duration"], "observed with MediaInfo 26.01: it describes the whole file as one stream and counts all ten frames (15360 samples), where the analyzer's first stream is the first five 2/0 frames"),
    "cut-frame": dict.fromkeys(["frames", "samples", "duration", "stream size"], COMPLETE_FRAMES),
    "truncated": dict.fromkeys(["frames", "samples", "duration", "stream size"], COMPLETE_FRAMES),
    "junk-adts-in-frames": dict.fromkeys(["samples", "duration", "stream size"], LEADING_JUNK),
    "junk-adts-in-frames-cut": dict.fromkeys(["samples", "duration", "stream size"], LEADING_JUNK),
    "dependent-first": {**dict.fromkeys(["channels", "channel layout", "bitrate", "samples", "duration", "stream size"], DEPENDENT_FIRST)},
    "derived-ffmpeg-eac3-mono-48k-spx-delta": dict.fromkeys(["bitrate", "bitrate mode", "samples", "duration", "stream size"], FIRST_FRAME_RATE),
    "substreams": {**dict.fromkeys(["samples", "duration", "stream size"], FIRST_FRAME_RATE)},
    "external-aften-stereo-192k-dynrng-film-light": {"DRC Gain minimum": "MediaInfo reads the dynrng word of block 0 of each frame only (dynrng_Count 16 is the frame count), so its minimum, -1.32 dB, is the lowest of the blocks 0; the lowest word of a frame is in block 5 of the frame at 8448, -1.48 dB, which the series takes"},
    "gain-words-1plus1": {"DRC Gain minimum": "MediaInfo reads the dynrng word of the first channel only (+4.22 dB), where the series takes the lowest of dynrng and dynrng2 (-20.56 dB)"},
    "dependent-gain-words": {"channel layout": "MediaInfo gives no channel layout for the channel maps of two dependent substreams, the second of which adds the left and right of center locations",
                             "frames": "MediaInfo counts each dependent frame as a frame (6 of the 3 program frames the analyzer counts)"},
    "dependent-repeated": dict.fromkeys(["frames", "samples", "duration", "stream size"], FIRST_FRAME_RATE + "; it does not leave out the repeated dependent substreams that the analyzer leaves out of its program frames"),
    "stream-changes": dict.fromkeys(["samples", "duration"], "MediaInfo describes the whole file as one stream and counts all six frames (9216 samples), where the analyzer's first stream is the first two 2/0 frames"),
    "truncated-in-skip": dict.fromkeys(["frames", "samples", "duration", "stream size"], COMPLETE_FRAMES),
    "sample-short": {"frames in the sample table": "MediaInfo counts the samples of the sample table, the cut one included (6), where the analyzer leaves the cut frame out of its frame count (5): it is in the samples and the lost samples only"},
    "coding-ac3-core-dependent": dict.fromkeys(["format", "bitrate", "samples", "duration", "stream size"], CORE_AND_DEPENDENT),
    # The six frames are 512 bytes each and hold 6, 6, 3, 2, 1 and 6 blocks (numblkscod, A/52 Annex E 3.1), so each frame lasts a different time and its bitrate runs from
    # 128 to 768 kbps: variable, as the analyzer says. MediaInfo never sets a mode but CBR for E-AC-3 and sees equal frame sizes.
    "coding-eac3-blocks": {**dict.fromkeys(["bitrate", "samples", "duration"], VARYING_BLOCKS),
                           "bitrate mode": VARYING_BLOCKS + "; it calls the stream constant (Streams_Fill, \"CBR\" by default), though the equal frame sizes cover different numbers of blocks"},
    "coding-eac3-dependent": dict.fromkeys(["samples", "duration", "stream size"], VARYING_BLOCKS),
    "coding-eac3-nine-frames": {**dict.fromkeys(["bitrate", "samples", "duration", "stream size"], VARYING_BLOCKS + "; " + EIGHTH_DEPENDENT),
                                "frames": SEPARATE_DEPENDENT},
    "substreams-dependent-crc": {**dict.fromkeys(["samples", "duration", "stream size"], FIRST_FRAME_RATE)},
    # Measured on the CI runner; the reasons below say what the figures are, not which line of its source gives them.
    "eac3-chanmap-more": {"channel layout": "MediaInfo gives no channel layout for the dependent frame's channel map of four locations (0x0220: Lrs/Rrs and two wide locations) on a frame that codes two channels"},
    "eac3-dependent-cut": {**dict.fromkeys(["bitrate", "bitrate mode"], FIRST_FRAME_RATE + "; it calls the stream constant where the analyzer's bitrate varies, as the cut leaves the last program frame without its dependent frame"),
                           **dict.fromkeys(["samples", "duration"], COMPLETE_FRAMES + "; it derives them from the bitrate of the first frames and the file size")},
    "eac3-dependent-lost": {**dict.fromkeys(["bitrate", "bitrate mode", "stream size"], FIRST_FRAME_RATE + "; it takes the broken dependent frame's bytes as part of the file and calls the stream constant where the analyzer's bitrate varies")},
    "eac3-independent-lost": dict.fromkeys(["frames", "samples", "duration", "stream size"], "MediaInfo counts 12 frames (the figures follow: 18432 samples, 0.384 s, 98304 bytes) where the analyzer, whose sixth independent frame lost its sync word, counts 11"),
    "emdf-loudness-crc": {"frames": "MediaInfo counts 2 frames, without the second one, which fails its CRC, where the analyzer counts 3"},
    "joc-auxiliary-data": {"joint object coding": AUXILIARY_FIELD},
    "joc-short": {"frames": "MediaInfo reads the one-byte JOC payload's joc_header and joc_info past the payload and then skips to the end of the data (File_Ac3.cpp, emdf_container: \"Problem during emdf_payload parsing, going to end directly\"), so it does not count that frame",
                  "joint object coding": "MediaInfo reads joc_header and joc_info without regard to the payload's size (File_Ac3.cpp, joc_header, joc_info), so the one-byte JOC payload gives it a second joc_num_objects, and it reports JOC only when all frames agree on one (HasJOC: joc_num_objects_map.size()==1)"},
    "eac3-signal-spx-long": {"frames": "MediaInfo gives no frame count for this file of 63 frames (2 s), and MediaInfo 24.01 gives none either; its samples (96768), duration (2.016 s) and stream size (258048 bytes) agree with the analyzer's"},
    "external-ffmpeg-stereo-44k-64k": dict.fromkeys(["samples", "stream size"], "MediaInfo derives the samples and stream size from its duration rounded to the millisecond: 0.522 s at 44100 Hz is 23020 samples, at 64 kbps 4176 bytes, where 15 frames hold 23040 samples in 4180 bytes"),
}


def dialnorm(value):
    """A dialnorm as decoders read it: A/52 5.4.2.8 reads the reserved 0 as -31 dB, as the analyzer
    states and MediaInfo does (File_Ac3.cpp, "dialnorm==0?-31")."""
    match = re.search(r"read as (-?\d+) dB", str(value))
    return int(match.group(1)) if match else mi.leading_number(value)


def mediainfo_frames(report):
    return [n for n in mi.walk(report["root"]) if n.get("kind") == "Frame"]


def check_object_audio(path, audio, report, stream, features, tally):
    """MediaInfo's JOC reading against the analyzer's object audio, see the module's notes."""
    joc = "JOC" in features
    tally.compare("joint object coding", joc, bool(stream.get("hasObjectAudio")))
    if stream["codec"] != "E-AC-3":
        return
    tally.compare("commercial name", audio.get("Format_Commercial_IfAny"), "Dolby Digital Plus with Dolby Atmos" if joc else "Dolby Digital Plus")
    extra = audio.get("extra", {})
    tally.compare("complexity index", extra.get("ComplexityIndex"), mediainfo_complexity(report) if joc else None)
    objects = mediainfo_dynamic_objects(path.read_bytes(), report)
    tally.compare("dynamic objects", extra.get("NumberOfDynamicObjects"), None if not joc or objects is None else str(objects))


def check_mediainfo(path, tally):
    """MediaInfo must report the format, rate, channels and layout, bit stream mode, bsid, acmod and
    lfeon, dialnorm, compr, dynrng and Dolby Surround modes of the first frames, the nominal bitrate,
    and the frames, samples, duration and stream size of the complete frames."""
    tally.start(path.stem)
    report = mi.golden(path)
    # dialnorm_Minimum and dialnorm_Maximum are only in the full output.
    info = tally.read(path, full=True)
    audio = info["Audio"][0] if info and info["Audio"] else {}
    stream = report["streams"][0]
    tally.compare("format", audio.get("Format"), stream["codec"])
    if not audio:
        return tally.problems
    frames = mediainfo_frames(report)
    dependent = [f for f in frames if mi.value(f, "Bit Stream Information", "Stream Type") == "1 (dependent)"]
    features = (audio.get("Format_AdditionalFeatures") or "").split()
    tally.compare("dependent substreams", " ".join(t for t in features if t != "JOC") or None, "Dep" if dependent else None)
    check_object_audio(path, audio, report, stream, features, tally)
    tally.compare("sample rate", audio.get("SamplingRate"), str(stream["sampleRate"]))
    tally.compare("channels", audio.get("Channels"), str(stream["channels"]))
    layout = mi.speakers(audio.get("ChannelLayout"))
    if audio.get("ChannelLayout") == "M M":
        # acmod 0 is two independent mono channels, 1+1 (A/52 5.4.2.3), which the analyzer calls discrete; MediaInfo
        # names them like a pair of mono speakers (File_Ac3.cpp, AC3_ChannelLayout_lfeoff[0]).
        layout = ["discrete", "discrete"]
    tally.compare("channel layout", layout, mi.normalized(stream["channelLayout"]))
    extra = audio.get("extra", {})
    first = next(f for f in frames if f not in dependent)
    bsi = mi.child(first, "Bit Stream Information")

    def field(frame, *names):
        return mi.leading_number(mi.value(frame, "Bit Stream Information", *names))

    tally.compare("bsid", extra.get("bsid"), str(max(field(f, "Bit Stream ID") for f in frames)))
    # MediaInfo keeps these fields of the first frame of each substream, the independent one at index 0 and the dependent
    # substream n at index 1 + n, and lists them up to the first index no frame fills (File_Ac3.cpp, Core_Frame:
    # acmod_Max[...][strmtyp+substreamid]; Streams_Fill: break on -1).
    chain = []
    for f in dependent:
        if mi.leading_number(mi.value(f, "Bit Stream Information", "Substream ID")) == len(chain):
            chain.append(f)
    acmods = [str(field(f, "Audio Coding Mode")) for f in [first] + chain]
    lfes = ["1" if mi.value(f, "Bit Stream Information", "HasLfe") else "0" for f in [first] + chain]
    tally.compare("acmod", extra.get("acmod"), " / ".join(acmods))
    tally.compare("lfeon", extra.get("lfeon"), " / ".join(lfes))
    mode = mi.value(bsi, "Bit Stream Mode")
    if mode is None:
        # Without informational metadata an E-AC-3 frame carries no bsmod; MediaInfo then reports
        # CM (File_Ac3.cpp, bsmod=0).
        tally.compare("service kind without bsmod", audio.get("ServiceKind"), "CM")
    else:
        tally.compare("service kind", audio.get("ServiceKind"), MEDIAINFO_SERVICES[mi.leading_number(mode)])
    dialnorms = [dialnorm(mi.value(f, "Bit Stream Information", "Dialogue Normalization")) for f in frames if f not in dependent]
    tally.compare("dialnorm", extra.get("dialnorm"), str(dialnorms[0]))
    tally.compare("dialnorm minimum and maximum", (extra.get("dialnorm_Minimum"), extra.get("dialnorm_Maximum")), (str(min(dialnorms)), str(max(dialnorms))))
    # MediaInfo's single compr field is the compr of the last frame of the file's first access unit, the frame before the second frame of independent substream 0, and
    # absent where that frame has none (measured with MediaInfo 26.01 on the fixtures with dependent or several independent substreams and on the compr fixtures;
    # it still counts every word: compr_Count).
    zero = [i for i, f in enumerate(frames) if f not in dependent and (mi.leading_number(mi.value(f, "Bit Stream Information", "Substream ID")) or 0) == 0]
    reported = frames[zero[1] - 1] if len(zero) > 1 else frames[-1]
    compr = mi.value(mi.child(reported, "Bit Stream Information"), "Compression Gain")
    # MediaInfo gives compr to one decimal (6.0 for the code 0x10, 6.02 dB), so both sides are compared at that precision.
    tally.compare("compr", None if extra.get("compr") is None else round(float(extra["compr"]), 1),
                  None if mi.leading_number(compr) is None else round(float(mi.leading_number(compr)), 1))
    surround = mi.leading_number(mi.value(bsi, "Dolby Surround Mode"))
    if field(first, "Audio Coding Mode") != 2:
        pass
    elif surround is None:
        # Without informational metadata an E-AC-3 frame carries no dsurmod; MediaInfo then
        # reports 0 (File_Ac3.cpp, dsurmod=0).
        tally.compare("dsurmod without informational metadata", extra.get("dsurmod"), " / ".join(["0"] * len(acmods)))
    else:
        tally.compare("dsurmod", extra.get("dsurmod"), " / ".join([str(surround)] * len(acmods)))
    expected_mode = None
    if surround == 2:
        expected_mode = "Dolby Surround"
    block = next((c for c in first.get("children", []) if c.get("kind") == "SideInfo"), None)
    dynrng = mi.value(block, "Dynamic Range Gain") if block is not None and mi.value(block, "HasDynamicRange") else None
    if stream["codec"] == "E-AC-3":
        # MediaInfo does not read E-AC-3 audio blocks (File_Ac3.cpp, "Not finished, for reference only").
        tally.compare("E-AC-3 dynrng", extra.get("dynrng"), None)
    else:
        tally.compare("dynrng", None if extra.get("dynrng") is None else round(float(extra["dynrng"]), 2), dynrng)
        # "DRC Gain" is the lowest dynrng of each frame over all its blocks; MediaInfo reads block 0's word of each frame only (dynrng_Count is the frame count), so its
        # minimum is held to the minimum of the blocks 0, and the series' minimum to MediaInfo's wherever the lowest word is in block 0.
        drc = next((x for x in stream.get("series", []) if x["name"] == "DRC Gain"), None)
        first_blocks = [mi.value(b, "Dynamic Range Gain") for b in (next((c for c in f.get("children", []) if c.get("kind") == "SideInfo"), None) for f in frames if f not in dependent)
                        if b is not None and mi.value(b, "HasDynamicRange")]
        tally.compare("dynrng minimum of block 0", None if extra.get("dynrng_Minimum") is None else round(float(extra["dynrng_Minimum"]), 2),
                      min((mi.leading_number(v) for v in first_blocks), default=None))
        tally.compare("DRC Gain minimum", None if extra.get("dynrng_Minimum") is None else round(float(extra["dynrng_Minimum"]), 2),
                      None if drc is None else min(drc["values"]))
    ex = mi.leading_number(mi.value(bsi, "Extended Information 2", "Dolby Surround EX Mode"))
    headphone = mi.leading_number(mi.value(bsi, "Extended Information 2", "Dolby Headphone Mode"))
    expected_mode = {2: "Dolby Surround EX", 3: "Dolby Pro Logic IIz"}.get(ex, expected_mode)
    expected_mode = "Dolby Headphone" if headphone == 2 else expected_mode
    tally.compare("surround mode", audio.get("Format_Settings_Mode"), expected_mode)
    statistics = mi.statistics(report["root"], "Frames")
    nominal = mi.leading_number(mi.value(statistics, "Nominal Bitrate"))
    tally.compare("bitrate", audio.get("BitRate"), str(math.floor((nominal or stream["averageBitrate"]) * 1000 + 0.5)))
    tally.compare("bitrate mode", audio.get("BitRate_Mode"), "VBR" if stream["isVbr"] else "CBR")
    contained = path.suffix == ".mp4"
    if contained:
        tally.compare("frames in the sample table", audio.get("Source_FrameCount", audio.get("FrameCount")), str(mi.value(statistics, "Frames") and mi.leading_number(mi.value(statistics, "Frames"))))
        return tally.problems
    independent = [f for f in frames if f not in dependent]
    tally.compare("frames", audio.get("FrameCount"), str(len(independent)))
    tally.compare("samples", audio.get("SamplingCount"), str(stream["samples"]))
    tally.compare("duration", audio.get("Duration"), f"{stream['duration']:.3f}")
    tally.compare("stream size", audio.get("StreamSize"), str(sum(f["length"] for f in frames)))
    return tally.problems


def main():
    analyzer = sys.argv[sys.argv.index("--analyzer") + 1] if "--analyzer" in sys.argv else None
    failures = checked = 0
    mi.require()
    tool_versions.require("ffmpeg", "ffprobe", "a52")
    tally = mi.Tally(MEDIAINFO_READS_OTHERWISE)
    with tempfile.TemporaryDirectory() as directory:
        work = pathlib.Path(directory)
        tool = work / "a52_blocks"
        subprocess.run(["cc", "-O2", "-o", str(tool), str(ROOT / "a52_blocks.c"), "-la52", "-lm"], check=True)
        for manifest_path in sorted(FIXTURES.glob("*.expected.json")):
            manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
            stem = manifest_path.name[:-len(".expected.json")]
            path = next(p for p in FIXTURES.iterdir() if p.name.startswith(stem + ".") and not p.name.endswith(".json"))
            data = path.read_bytes()
            check = manifest["crosscheck"]
            problems = []
            for name in CHECKS:
                if check.get(name) not in (None, True) and name not in check.get("skip", {}):
                    problems.append(f"the {name} check is off without a reason")
            if check.get("ffprobe"):
                check_ffprobe(path, data, manifest, problems)
            if check.get("decode"):
                check_decode(path, data, manifest, problems, work)
            if check.get("liba52"):
                check_liba52(tool, path, manifest, problems)
                if path.suffix == ".ac3":
                    check_coding_series(path, problems)
            if check.get("skip_insertion"):
                if analyzer is None:
                    print(f"{path.name}: the skip insertion check needs --analyzer; not run")
                else:
                    check_skip_insertion(analyzer, path, problems, work, check.get("skip_control", True))
            problems += check_mediainfo(path, tally)
            checked += 1
            for problem in problems:
                print(f"{path.name}: {problem}")
            failures += bool(problems)
    for problem in tally.unused():
        print(problem)
        failures += 1
    tally.print()
    print(f"The coding series agree with liba52's decisions on {sum(c for _, c, _ in CODING_COMPARED)} frames of {len(CODING_COMPARED)} fixtures; "
          f"{sum(o for _, _, o in CODING_COMPARED)} frames it rejects or stops in are left out.")
    print(f"{checked} fixtures checked, {failures} disagree.")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
