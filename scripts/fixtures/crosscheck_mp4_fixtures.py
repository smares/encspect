#!/usr/bin/env python3
"""Checks the MP4 and raw AAC fixtures' manifests against independent tools.

For every fixture in tests/fixtures/mp4, tests/fixtures/aac/adts and tests/fixtures/aac, its manifest's
"crosscheck" says what to confirm:

- "ffprobe": ffprobe (ffmpeg 8.0) must list exactly the manifest's access units as its audio packets,
  stream by stream and with edit lists ignored, and report each stream's sample rate and channels (unless
  "ffprobe_streams" is false, for ADTS frames of several protected raw data blocks, which ffmpeg does not
  decode, so it reports no rate). ffmpeg outputs two channels for any mono
  stream with SBR whose configuration does not rule PS out, since PS may be signaled implicitly; the
  manifest counts the channels the configuration signals, so there ffprobe's 2 is expected
  ("ffprobe_channels"); likewise ffmpeg doubles the rate of an ADTS stream whose access units carry SBR,
  which ADTS can only signal implicitly ("ffprobe_sample_rate"). Where the
  manifest records ffprobe's profile ("ffprobe_profile"), it must match: for an MP4 track ffmpeg names a stream HE-AAC only
  once it finds SBR data in an access unit, which the hand-built ones do not carry, so those record none; for a raw ADTS stream it names the profile
  of the ADTS header, since FFmpeg 8.0's parser sets it for every frame header, after the decoder
  has named the stream from its SBR data, so those record "LC".
  ffprobe's channel layout must feed the speakers of the stream's "channel_layout", in any order
  (channel_layouts.py), where ffprobe's channels are the manifest's: ffmpeg's decoder gives an AAC
  stream the layout its configuration states, whatever a chan or chnl box says. Where the manifest has "ffprobe_channel_layout" (channel configuration 11,
  whose surround pair ffmpeg names back where the analyzer names it side), ffprobe's layout is compared with that instead; null where ffprobe names no layout (a program config element's side pair beside a back center).
- "ffprobe_packets": false where ffmpeg's parser does not list the samples as packets (ciphertext that an AC-3, DTS or MPEG audio parser merges until it finds
  a sync word); then only the streams are compared. Where a manifest has "samples" (the protected track's samples, as offset and size, since the analyzer
  reads no frames of them), those are the packets ffprobe must list.
- "encryption": what the tools report of a protected track: "ffprobe" is whether the first packet carries the "Encryption info" side data that ffmpeg
  attaches to the packets of a track whose tenc box protects by default (null where the track is protected another way), and "mediainfo" the track's
  Encryption field ("Encrypted" for an enca entry whatever its tenc says, "iTunes" for drms, absent for aavd). Every other fixture must have no
  Encryption field in MediaInfo.
- "mp4box": MP4Box -diso (GPAC 2.2) must list the same boxes with the same sizes, in the same order and
  nesting. MP4Box writes the type of an iTunes item whose first byte is 0xA9 as "A9" and three letters.
- "mp4box_samples": where ffmpeg cannot read a track (USAC), MP4Box -dtsx must list the same sample sizes.
- "faad": faad -i (faad2 2.11) must print, for an MP4, the label, channels and sample rate the manifest
  gives: faad names the object type its reading of the configuration ends with, the core's "LC AAC" under
  hierarchical signaling and "HE AAC" where the sync extension follows the core, with the output rate
  either way; it prints 2 channels for any mono stream, since it decodes PS that a stream may signal
  implicitly, and 0 for a program config element. For
  ADTS, it must print the duration of 1024 samples per frame (whatever number of raw data blocks a frame
  holds) and the sample rate.
- the faad2 trace (faad_trace_tool.py, faad2 2.11.1 built with a trace of what it reads): for every raw data block the analyzer read, the
  golden report (<name>.report.json, which the tests hold equal to the analyzer's report) must show what faad2 reads: the elements and the
  bit each starts at, each channel pair's common window, ms_mask_present and ms_used flags, each channel stream's window sequence and
  shape, max_sfb, window groups, global gain, pulse, TNS and gain control flags, predictor flag, TNS filters and the codebook of every
  band, the extension payloads' types, the SBR headers' start, stop and crossover fields, the parametric stereo extension, and the
  block's length in bits. It runs on every fixture whose report holds read raw data blocks.
  Blocks that "faad_trace_skip" lists, by index, are not compared, each for the reason given.
- the same trace, per unit, against the coding series of the golden report (check_series): the window sequence of every channel stream, the
  stereo coding of every channel pair (intensity stereo where the second channel has a band of codebook 14 or 15, whether or not the pair has a
  common window; mid/side stereo where a band that is no intensity stereo band has its ms_used flag set, ms_mask_present 2 setting every band; computed from the
  trace's flags and codebooks by the rule of ISO/IEC 14496-3 4.6.8, not read from the analyzer) and the coded bandwidth (the top of band max_sfb of the highest
  channel stream, in whole hertz from the band tables of aac_tables.py) and the intensity stereo bound (the lowest lower edge, in whole hertz, of a band of codebook 14
  or 15 in a pair's second channel, from the same tables; a unit without such a band has no point), for the units of a file with one stream. A unit holds the raw data blocks of
  an ADTS frame, and a block of "faad_trace_skip" or one the analyzer could not read leaves its unit out.
- "decode": ffmpeg must decode every access unit without printing an error (ffmpeg -v error ... -f null -).
- "skip": the tools that are not run on the fixture, each with the reason.
- the PCM, FLAC and Dolby TrueHD tracks of the external-ffmpeg-* fixtures (make_external_mp4_fixtures.py) are held to the same tools: ffprobe's packets for FLAC and Dolby TrueHD (not for
  PCM, which ffmpeg's demuxer cuts into packets of its own size), and MediaInfo's format, byte order, rate, channels and stream size for PCM, with "ffprobe_channels" set where ffmpeg names
  the six channels of FLAC and Dolby TrueHD 5.1(side). Their decoded samples are held to ffmpeg's by Mp4RouteTests, from the "pcm" MD5 of each manifest.
- MediaInfo 26.01 (mediainfo_tool.py, check_mediainfo), on every fixture, against its golden
  report: each track's format and AAC profile, ADTS's MPEG version, sample rate, channels and
  layout, SBR and parametric stereo signaling (implicit, explicit or hierarchical), access units
  and stream size, the track header's and sample table's durations (for a fragmented file, the track
  runs' sample durations), the encoding tool (©too) and the iTunes metadata's title, artist and album.
  Its own readings are asserted as such: the AAC bitrate mode, which follows frame sizes more than
  the encoder's declaration (mediainfo_aac_mode), no duration for
  ADTS, and one frame for ADIF with the duration and stream size from its bitrate. Fixtures on
  which it reads a field otherwise are listed with the evidence (MEDIAINFO_READS_OTHERWISE).

The analyzer's agreement with the manifests is checked by the tests (Mp4FixtureTests). Exits non-zero
when anything disagrees. Needs ffmpeg, gpac, faad and mediainfo.
"""

import bisect
import json
import math
import pathlib
import re
import subprocess
import sys
import tempfile

import aac_tables
import channel_layouts
import faad_trace_tool
import mediainfo_tool as mi
import tool_versions

ROOT = pathlib.Path(__file__).resolve().parents[2] / "tests" / "fixtures"
DIRECTORIES = [ROOT / "mp4", ROOT / "aac" / "adts", ROOT / "aac"]
EXTENSIONS = {".m4a", ".mp4", ".mov", ".m4b", ".3gp", ".aac", ".mp3"}


def ffprobe_packets(path):
    # Every packet, also those before an edit list's start, which ffmpeg otherwise drops.
    result = subprocess.run(["ffprobe", "-v", "error", "-ignore_editlist", "1", "-select_streams", "a", "-show_entries", "packet=stream_index,pos,size", "-of", "json",
                             str(path)], capture_output=True, text=True, check=True)
    streams = {}
    for packet in json.loads(result.stdout).get("packets", []):
        streams.setdefault(int(packet["stream_index"]), []).append([int(packet["pos"]), int(packet["size"])])
    return [row for index in sorted(streams) for row in streams[index]]


def ffprobe_encrypted(path):
    """Whether ffprobe attaches the "Encryption info" side data to the first audio packet."""
    result = subprocess.run(["ffprobe", "-v", "error", "-show_entries", "packet_side_data", "-select_streams", "a", "-read_intervals", "%+#1", "-of", "json", str(path)],
                            capture_output=True, text=True)
    try:
        packets = json.loads(result.stdout).get("packets", []) if result.stdout.strip() else []
    except json.JSONDecodeError:
        packets = []
    return any(data.get("side_data_type") == "Encryption info" for packet in packets for data in packet.get("side_data_list", []))


def ffprobe_streams(path):
    result = subprocess.run(["ffprobe", "-v", "error", "-select_streams", "a", "-show_entries", "stream=sample_rate,channels,channel_layout,profile", "-of", "json", str(path)],
                            capture_output=True, text=True, check=True)
    return json.loads(result.stdout).get("streams", [])


def mp4box_boxes(path):
    """The boxes of MP4Box's XML dump as (path, size), read tolerantly: values of binary atoms make the dump ill-formed XML."""
    with tempfile.TemporaryDirectory() as directory:
        out = pathlib.Path(directory) / "dump.xml"
        subprocess.run(["MP4Box", "-quiet", "-diso", str(path), "-out", str(out)], capture_output=True)
        if not out.exists():
            return None
        text = out.read_text(encoding="utf-8", errors="replace")
    rows = []
    stack = []
    for match in re.finditer(r"<(/?)(\w+)((?:\s+[\w:]+=\"[^\"]*\")*)\s*(/?)>", text):
        closing, tag, attributes, selfclosing = match.groups()
        if closing:
            if stack and stack[-1][0] == tag:
                stack.pop()
            continue
        size = re.search(r'\sSize="(\d+)"', attributes)
        kind = re.search(r'\sType="([^"]*)"', attributes)
        if not size or not kind:
            continue
        name = kind.group(1)
        if len(name) == 5 and name.startswith("A9"):
            name = "©" + name[2:]
        elif re.fullmatch(r"[0-9A-F]{8}", name):
            name = "".join(chr(b) if 0x20 <= b < 0x7F else "." for b in bytes.fromhex(name))
        full = "/".join([s[1] for s in stack] + [name])
        rows.append((full, int(size.group(1))))
        if not selfclosing:
            stack.append((tag, name))
    return rows


# Boxes MP4Box skips without listing: Apple's sbtd box inside an audio sample entry (an unknown box there). The manifests
# list them, with the size the file states, and the comparison with MP4Box's list leaves them out.
UNLISTED_BOXES = {"sbtd"}
# and the QuickTime text sample entry of the chapter track faam 3.0 writes, which MP4Box does not list in the sample description (it lists the media header's text box, gmhd/text)
UNLISTED_SAMPLE_ENTRIES = {"text"}


def is_unlisted(path):
    return path.rsplit("/", 1)[-1] in UNLISTED_BOXES or ("/stsd/" in path and path.rsplit("/", 1)[-1] in UNLISTED_SAMPLE_ENTRIES)


def with_unlisted(path, rows):
    """MP4Box's rows with the unlisted boxes added after the esds box of the sample entry that holds them, sized by the file."""
    data = pathlib.Path(path).read_bytes()
    out = list(rows)
    # the first sample entry of each sample description box, where it is an unlisted kind (the rows' stsd boxes are in the file's order)
    # only in the movie box, found by walking the top-level boxes: the media data before it may hold the bytes by chance
    start, end, at = 0, len(data), 0
    while at + 8 <= len(data):
        size = int.from_bytes(data[at:at + 4], "big") or len(data) - at
        if data[at + 4:at + 8] == b"moov":
            start, end = at, min(at + size, len(data))
            break
        if size < 8:
            break
        at += size
    at = data.find(b"stsd", start, end)
    stsd_positions = []
    while at >= 4:
        if data[at + 4:at + 8] == b"\0\0\0\0":
            stsd_positions.append(at)
        at = data.find(b"stsd", at + 1, end)
    stsd_rows = [i for i, (row_path, _) in enumerate(out) if row_path.endswith("/stsd")]
    for position, row in reversed(list(zip(stsd_positions, stsd_rows))):
        # after the type: version and flags (4 bytes), the entry count (4), then the first entry's size and type
        entry_type = data[position + 16:position + 20].decode("latin-1")
        entry_size = int.from_bytes(data[position + 12:position + 16], "big")
        if entry_type in UNLISTED_SAMPLE_ENTRIES and entry_size >= 8:
            out.insert(row + 1, (out[row][0] + "/" + entry_type, entry_size))
    # only inside the sample description box, not in the media data
    stsd = data.find(b"stsd")
    if stsd < 4:
        return out
    stsd_end = stsd - 4 + int.from_bytes(data[stsd - 4:stsd], "big")
    for kind in UNLISTED_BOXES:
        at = data.find(kind.encode("ascii"), stsd, stsd_end)
        while 4 <= at < stsd_end:
            size = int.from_bytes(data[at - 4:at], "big")
            index = next((i for i, (p, _) in enumerate(out) if p.endswith("/esds")), None)
            if index is not None and size >= 8:
                out.insert(index + 1, (out[index][0].rsplit("/", 1)[0] + "/" + kind, size))
            at = data.find(kind.encode("ascii"), at + 1, stsd_end)
    return out


def mp4box_fields(path):
    """Fields of the first movie, track and media header, edit, audio sample entry and decoder configuration that MP4Box reads, as the
    analyzer's node paths and the values it must show for them."""
    with tempfile.TemporaryDirectory() as directory:
        out = pathlib.Path(directory) / "dump.xml"
        subprocess.run(["MP4Box", "-quiet", "-diso", str(path), "-out", str(out)], capture_output=True)
        if not out.exists():
            return {}
        text = out.read_text(encoding="utf-8", errors="replace")

    def attributes(element):
        match = re.search(rf"<{element}\s([^>]*)>", text)
        return dict(re.findall(r'(\w+)="([^"]*)"', match.group(1))) if match else {}

    def duration(value, scale):
        return f"{value} ({int(value) / int(scale):.3f} s)" if int(scale) else f"{value} (no timescale)"

    fields = {}
    movie = attributes("MovieHeaderBox")
    if movie:
        fields["MP4/moov/mvhd/Timescale"] = f"{movie['TimeScale']} units per second"
        fields["MP4/moov/mvhd/Duration"] = duration(movie["Duration"], movie["TimeScale"])
    track = attributes("TrackHeaderBox")
    if track:
        fields["MP4/moov/trak/tkhd/Track ID"] = track["TrackID"]
        if movie:
            fields["MP4/moov/trak/tkhd/Duration"] = duration(track["Duration"], movie["TimeScale"])
    media = attributes("MediaHeaderBox")
    if media:
        fields["MP4/moov/trak/mdia/mdhd/Timescale"] = f"{media['TimeScale']} units per second"
        fields["MP4/moov/trak/mdia/mdhd/Duration"] = duration(media["Duration"], media["TimeScale"])
    edit = attributes("EditListEntry")
    if edit and movie:
        fields["MP4/moov/trak/edts/elst/Edit/Segment Duration"] = duration(edit["Duration"], movie["TimeScale"])
        fields["MP4/moov/trak/edts/elst/Edit/Media Time"] = edit["MediaTime"] if edit["MediaTime"] == "-1" else f"{edit['MediaTime']} units of the media's timescale"
    entry = attributes("MPEGAudioSampleDescriptionBox")
    if entry:
        fields["MP4/moov/trak/mdia/minf/stbl/stsd/mp4a/Channels"] = entry["Channels"]
        fields["MP4/moov/trak/mdia/minf/stbl/stsd/mp4a/Sample Size"] = f"{entry['BitsPerSample']} bits"
    decoder = attributes("DecoderConfigDescriptor")
    if decoder:
        path = "MP4/moov/trak/mdia/minf/stbl/stsd/mp4a/esds/ES_Descriptor/DecoderConfigDescriptor"
        if "maxBitrate" in decoder:
            fields[path + "/Maximum Bitrate"] = f"{decoder['maxBitrate']} bit/s"
        if "avgBitrate" in decoder:
            fields[path + "/Average Bitrate"] = "0 (variable bitrate)" if decoder["avgBitrate"] == "0" else f"{decoder['avgBitrate']} bit/s"
    return fields


def mp4box_sample_sizes(path):
    """The sample sizes MP4Box -dtsx lists, track after track."""
    with tempfile.TemporaryDirectory() as directory:
        out = pathlib.Path(directory) / "samples.txt"
        subprocess.run(["MP4Box", "-quiet", "-dtsx", str(path), "-out", str(out)], capture_output=True)
        if not out.exists():
            return None
        lines = out.read_text(encoding="utf-8", errors="replace").splitlines()
    return [int(line.split("\t")[3]) for line in lines if line.startswith("Sample ")]


def faad_info(path):
    result = subprocess.run(["faad", "-i", str(path)], capture_output=True)
    text = (result.stdout + result.stderr).replace(b"\0", b"").decode("latin-1")
    for line in text.splitlines():
        line = line.strip()
        if re.match(r"^(LC|HE|Main|LTP|SSR|LD) AAC\s", line) or line.startswith("ADTS,"):
            return line
    return None


def analyzer_blocks(report):
    """The raw data blocks the analyzer read, from a report's JSON: MP4 access units, the raw data blocks of ADTS frames and ADIF's."""
    blocks = []

    def walk(node):
        children = node.get("children") or []
        if node.get("kind") == "Frame":
            if node["name"] == "Raw Data Block" and (node.get("children") or []):
                blocks.append(node)
            if node["name"] == "Access Unit" and any(c["name"] == "END" or child_id(c) is not None for c in children):
                blocks.append(node)
            blocks.extend(c for c in children if c["name"] == "Raw Data Block" and (c.get("children") or []))
            return
        for child in children:
            walk(child)

    walk(report["root"])
    return blocks


def child_id(node):
    element = next((c for c in node.get("children") or [] if c["name"] == "Element ID"), None)
    return int(element["value"].split()[0]) if element else None


def bit_of(node, base):
    return (node["offset"] - base) * 8 + (node.get("bitOffset") or 0)


def end_of(node, base):
    return bit_of(node, base) + (node.get("bitLength") if node.get("bitLength") is not None else node["length"] * 8)


def field(node, name, default=None):
    found = next((c for c in node.get("children") or [] if c["name"] == name), None)
    return found["value"] if found else default


def flag(node, name):
    return 1 if field(node, name, False) is True else 0


def analyzer_records(block):
    """A block of the report as faad2's trace records it (faad_trace_tool.py)."""
    base = block["offset"]
    records = []
    end = None
    for element in block.get("children") or []:
        if element["name"] == "END":
            end = end_of(element, base)
            continue
        if element["name"] == "Byte Alignment":
            end = end_of(element, base)
            continue
        number = child_id(element)
        if number is None:
            continue
        records.append(["EL", str(number), str(bit_of(element, base))])
        shared = next((c for c in element.get("children") or [] if c["name"] == "ICS Info"), None)
        if element["name"] == "CPE":
            mask = field(element, "Mid/Side Mask Present", "0").split()[0] if shared else "0"
            flags = ""
            if mask == "1":
                flags = band_flags(field(element, "Mid/Side Bands", "none"), groups_of(shared), int(field(shared, "Max SFB")))
            records.append(["CPE", str(flag(element, "HasCommonWindow")), mask, flags] if flags else ["CPE", str(flag(element, "HasCommonWindow")), mask])
        for child in element.get("children") or []:
            if child["name"].startswith("Channel"):
                records.append(stream_record(child, shared))
            elif child["name"] == "Extension Payload":
                kind = int(field(child, "Extension Type").split()[0])
                records.append(["EXT", str(kind)])
                header = next((c for c in child.get("children") or [] if c["name"] == "SBR Header"), None)
                if header:
                    records.append(["SBRHDR", str(field(header, "bs_start_freq")), str(field(header, "bs_stop_freq")), str(field(header, "bs_xover_band"))])
                data = next((c for c in child.get("children") or [] if c["name"] == "SBR Data"), None)
                if data and any(c["name"] == "Parametric Stereo Extension" for c in data.get("children") or []):
                    records.append(["PS"])
    return end, records


def groups_of(info):
    grouping = field(info, "Scale Factor Grouping")
    match = re.search(r"\((\d+) groups", grouping) if grouping else None
    return int(match.group(1)) if match else 1


def band_flags(text, groups, max_sfb):
    flags = [["0"] * max_sfb for _ in range(groups)]
    if text != "none":
        for part in text.split("; "):
            group = 0
            match = re.match(r"group (\d+): (.*)", part)
            if match:
                group, part = int(match.group(1)), match.group(2)
            for item in part.split(", "):
                first, _, last = item.partition("-")
                for band in range(int(first), int(last or first) + 1):
                    flags[group][band] = "1"
    return "".join("".join(row) for row in flags)


def stream_record(channel, shared):
    info = next((c for c in channel.get("children") or [] if c["name"] == "ICS Info"), shared)
    sequence = int(field(info, "Window Sequence").split()[0])
    shape = int(field(info, "Window Shape").split()[0])
    max_sfb = int(field(info, "Max SFB"))
    groups = groups_of(info)
    books = [[0] * max_sfb for _ in range(groups)]
    sections = next((c for c in channel.get("children") or [] if c["name"] == "Section Data"), None)
    for section in (sections or {}).get("children") or []:
        match = re.match(r"(?:group (\d+): )?codebook (\d+) \(.*\), (?:bands? (\d+)(?:-(\d+))?|no bands)$", section["value"])
        if match and match.group(3) is not None:
            for band in range(int(match.group(3)), int(match.group(4) or match.group(3)) + 1):
                books[int(match.group(1) or 0)][band] = int(match.group(2))
    tns = next((c for c in channel.get("children") or [] if c["name"] == "TNS Data"), None)
    filters = int(str(tns["value"]).split()[0]) if tns else 0
    return ["ICS", str(sequence), str(shape), str(max_sfb), str(groups), str(field(channel, "Global Gain")), str(flag(channel, "HasPulseData")),
            str(flag(channel, "HasTnsData")), str(flag(channel, "HasGainControlData")), str(flag(info, "HasPredictorData")), str(filters),
            "".join(format(b, "x") for row in books for b in row)]


def faad_records(block):
    """faad2's trace of a block in the same form: its first SBR extension ID only, as the analyzer reads only the first, and that as PS where it is 2."""
    records = []
    previous = None
    for record in block["records"]:
        if record[0] == "SBREXT":
            if previous == "EXT" or previous == "SBRHDR":
                if record[1] == "2":
                    records.append(["PS"])
            previous = record[0]
            continue
        if record[0] == "MS":
            continue
        if record[0] == "CPE" and len(record) == 3:
            record = record[:3]
        records.append(record)
        previous = record[0]
    return block.get("bits"), records


def decode_messages(path):
    result = subprocess.run(["ffmpeg", "-nostdin", "-v", "error", "-i", str(path), "-f", "null", "-"], capture_output=True)
    return result.stderr.decode("utf-8", "replace").strip()


WINDOW_SEQUENCES = ["Only Long", "Long Start", "Eight Short", "Long Stop"]
STEREO_CODINGS = ["Left/right stereo", "Mid/side stereo", "Intensity stereo", "Mid/side and intensity stereo", "Reserved"]
BLOCK_SIZES = ["Long, start and stop", "Short"]


def config_values(report, name, default=None, holders=("AudioSpecificConfig", "Frame", "Program Config Element")):
    """A field of the AudioSpecificConfig, an ADTS header or ADIF's program config element in the golden: the first node named so that
    one of them holds."""
    for node in mi.walk(report["root"]):
        if node["name"] in holders:
            for child in node.get("children") or []:
                if child["name"] == name and isinstance(child.get("value"), int):
                    return child["value"]
    return default


def core_rate(report):
    """The core's sample rate from the golden."""
    return config_values(report, "Sample Rate")


def trace_unit(blocks, rate, is960=False):
    """The coding values of a unit that faad2's trace states for its raw data blocks: the window sequence of each channel stream, the stereo
    coding of each channel pair, the highest top of a band, in whole hertz (None for a unit without a channel stream) and the lowest lower edge of a band
    of a pair's second channel with codebook 14 or 15, the intensity stereo bound (None where the unit has none)."""
    index = aac_tables_index(rate)
    windows, pairs, top, bound = [], [], None, None
    for block in blocks:
        records = block["records"]
        decisions = iter(r for r in records if r[0] == "MS")      # in the order of the pairs that have ms_mask_present 1 or 2
        skip = 0
        i = 0
        while i < len(records):
            record = records[i]
            if record[0] == "EL" and record[1] == "2":
                skip = 1                                    # the coupling channel element's stream is no channel stream of the tally
            elif record[0] in ("CPE", "ICS"):
                streams = []
                common = mask = 0
                if record[0] == "CPE":
                    common, mask = int(record[1]), int(record[2])
                    streams = [r for r in records[i + 1:i + 3] if r[0] == "ICS"]
                    i += len(streams)
                elif skip:
                    skip -= 1
                else:
                    streams = [record]
                for stream in streams:
                    windows.append(int(stream[1]))
                    short = int(stream[1]) == 2
                    table = (aac_tables.SWB_SHORT_120 if is960 else aac_tables.SWB_SHORT) if short else (aac_tables.SWB_LONG_960 if is960 else aac_tables.SWB_LONG)
                    lines = (120 if is960 else 128) if short else (960 if is960 else 1024)
                    hertz = round_half_even(table[index][int(stream[3])] * rate, 2 * lines)
                    top = hertz if top is None else max(top, hertz)
                if record[0] == "CPE" and len(streams) == 2:
                    decision = next(decisions, None) if common and mask in (1, 2) else None
                    pairs.append(trace_pair(streams[1][11], decision[2] if decision and len(decision) > 2 else ""))
                    second = streams[1]
                    short = int(second[1]) == 2
                    table = (aac_tables.SWB_SHORT_120 if is960 else aac_tables.SWB_SHORT) if short else (aac_tables.SWB_LONG_960 if is960 else aac_tables.SWB_LONG)
                    lines = (120 if is960 else 128) if short else (960 if is960 else 1024)
                    max_sfb = int(second[3])
                    for band, book in enumerate(second[11]):
                        if book in "ef":
                            hertz = round_half_even(table[index][band % max_sfb] * rate, 2 * lines)
                            bound = hertz if bound is None else min(bound, hertz)
            i += 1
    return windows, pairs, top, bound


def trace_pair(books, applied):
    """The stereo coding of a channel pair from what faad2 decides (ISO/IEC 14496-3 4.6.8): intensity stereo where a band of the second
    channel has codebook 14 or 15 ('e' or 'f' in the trace), and mid/side stereo where the faad2 trace marks a band mid/side ("@@MS": ms_used or
    mask 2, and neither intensity stereo in the second channel nor noise substitution in the first), also taking the rule of ISO/IEC 14496-3
    4.6.8.1.3 that a noise band of the second channel gets none (the trace marks only the first channel's). The codes of ms_mask_present 3 are not traced: faad2 rejects it."""
    intensity = any(book in "ef" for book in books)
    midside = any(bit == "1" and books[band] != "d" for band, bit in enumerate(applied))
    return 3 if intensity and midside else 2 if intensity else 1 if midside else 0


def round_half_even(numerator, denominator):
    quotient, rest = divmod(numerator, denominator)
    return quotient + (1 if rest * 2 > denominator or (rest * 2 == denominator and quotient % 2) else 0)


# The sampling frequency index of a rate: the first whose lower limit the rate reaches, the ranges ffmpeg and faad2 both use.
RATE_LIMITS = [92017, 75132, 55426, 46009, 37566, 27713, 23004, 18783, 13856, 11502, 9391]


def aac_tables_index(rate):
    return next((index for index, limit in enumerate(RATE_LIMITS) if rate >= limit), 11)


def series_units(series, count):
    """The values of each unit of a category series of the report, from its run-length codes."""
    flat = [code for code, length in series["runs"] for _ in range(length)]
    counts = [c for c, units in series["valueCounts"] for _ in range(units)] if "valueCounts" in series else [series.get("valuesPerUnit", 1)] * count
    out, at = [], 0
    for c in counts:
        out.append(flat[at:at + c])
        at += c
    return out


# What check_series compared, and the fixtures it left out with the reason: printed at the end of a run.
SERIES_COMPARED = []
SERIES_SKIPPED = []


def check_series(ours, theirs, report, problems, skipped=()):
    """Holds the coding series of the golden report to faad2's trace, unit by unit (see the module's documentation). Returns the number of
    units compared and the reason it compared none, or None."""
    streams = [s for s in report["streams"] if any(c["name"] == "Block Usage" for c in s.get("categorySeries", []))]
    rate = core_rate(report)
    if len(streams) != 1:
        return 0, f"{len(streams)} streams have coding series"
    if rate is None:
        return 0, "no core sample rate in the report"
    if len(ours) != len(theirs):
        return 0, f"faad2 reads {len(theirs)} raw data blocks, the analyzer {len(ours)}"
    is960 = config_values(report, "Frame Length", 1024, ("AudioSpecificConfig",)) == 960
    stream = streams[0]
    by_name = {c["name"]: c for c in stream["categorySeries"]}
    windows, pairs, sizes = by_name["Block Usage"], by_name.get("Stereo Coding"), by_name["Block Sizes"]
    if [c["name"] for c in windows["categories"]] != WINDOW_SEQUENCES or (pairs and [c["name"] for c in pairs["categories"]] != STEREO_CODINGS):
        problems.append("the coding series' categories are not the window sequences and stereo codings the check expects")
        return 0, None
    if [c["name"] for c in sizes["categories"]] != BLOCK_SIZES or sizes.get("groupOf") != "Block Usage" or sizes.get("map") != [0, 0, 1, 0]:
        problems.append("Block Sizes is not the grouping of Block Usage into long (with start and stop) and short windows")
    xs = next((s["x"] for s in stream["series"] if s["name"] == windows.get("xSeries", "Bitrate")), None)
    if xs is None or len(xs) != len(series_units(windows, len(xs))):
        return 0, "the series' units have no x values in the report"
    bandwidth = next((s for s in stream["series"] if s["name"] == "Coded Bandwidth"), None)
    points = dict(zip(bandwidth["x"], bandwidth["values"])) if bandwidth else {}
    expected_windows, expected_pairs, expected_top, expected_bound = [[] for _ in xs], [[] for _ in xs], [None] * len(xs), [None] * len(xs)
    bound_series = next((s for s in stream["series"] if s["name"] == "Intensity Stereo Bound"), None)
    bound_points = dict(zip(bound_series["x"], bound_series["values"])) if bound_series else {}
    damaged = set()
    blocks = [[] for _ in xs]
    for index, (mine, faad) in enumerate(zip(ours, theirs)):
        unit = max(0, bisect.bisect_right(xs, mine["offset"]) - 1)
        if analyzer_records(mine)[0] is None or str(index) in skipped:
            damaged.add(unit)
        blocks[unit].append(faad)
    unit_windows, unit_pairs = series_units(windows, len(xs)), series_units(pairs, len(xs)) if pairs else [[] for _ in xs]
    compared = 0
    for unit, group in enumerate(blocks):
        if unit in damaged or not group:
            continue
        expected_windows[unit], expected_pairs[unit], expected_top[unit], expected_bound[unit] = trace_unit(group, rate, is960)
        compared += 1
        if unit_windows[unit] != expected_windows[unit]:
            problems.append(f"unit {unit}: window sequences {unit_windows[unit]}, faad2 reads {expected_windows[unit]}")
        if unit_pairs[unit] != expected_pairs[unit]:
            problems.append(f"unit {unit}: stereo codings {unit_pairs[unit]}, faad2's decisions give {expected_pairs[unit]}")
        if points.get(xs[unit]) != expected_top[unit]:
            problems.append(f"unit {unit}: coded bandwidth {points.get(xs[unit])} Hz, faad2's max_sfb gives {expected_top[unit]} Hz")
        if bound_points.get(xs[unit]) != expected_bound[unit]:
            problems.append(f"unit {unit}: intensity stereo bound {bound_points.get(xs[unit])} Hz, faad2's codebooks give {expected_bound[unit]} Hz")
        if len(problems) > 5:
            break
    return compared, (None if compared else "every unit holds a block the manifest skips or the analyzer could not read")


def check_trace(path, report, problems, skipped=()):
    """Compares the raw data blocks of the golden report with faad2's trace; returns how many blocks were compared."""
    ours = analyzer_blocks(report)
    if not ours:
        return 0
    theirs = faad_trace_tool.trace(path)
    units, reason = check_series(ours, theirs, report, problems, skipped)
    if units:
        SERIES_COMPARED.append((path.name, units))
    elif reason and any(c["name"] == "Block Usage" for st in report["streams"] for c in st.get("categorySeries", [])):
        SERIES_SKIPPED.append((path.name, reason))
    if len(theirs) != len(ours):
        problems.append(f"faad2 reads {len(theirs)} raw data blocks, the analyzer {len(ours)}")
    for index, (mine, faad) in enumerate(zip(ours, theirs)):
        # A block the analyzer could not read to its end is damaged, which decoders handle each in their own way.
        if analyzer_records(mine)[0] is None or str(index) in skipped:
            continue
        if analyzer_records(mine) != faad_records(faad):
            end, records = analyzer_records(mine)
            bits, theirs_records = faad_records(faad)
            first = next((i for i, (a, b) in enumerate(zip(records, theirs_records)) if a != b), min(len(records), len(theirs_records)))
            problems.append(f"raw data block {index}: the analyzer reads {records[first:first + 2]} (block of {end} bits), "
                            f"faad2 {theirs_records[first:first + 2]} (block of {bits} bits)")
            break
    compared = min(len(ours), len(theirs))
    return compared - sum(1 for key in skipped if int(key) < compared)


LAYERS = {"I": "1", "II": "2", "III": "3"}
# MediaInfo's format and its AAC profile (Format_AdditionalFeatures) for each of the analyzer's codecs.
MEDIAINFO_FORMATS = {"Dolby TrueHD": ("MLP FBA", None), "AAC LC": ("AAC", "LC"), "HE-AAC": ("AAC", "LC SBR"), "HE-AAC v2": ("AAC", "LC SBR PS"), "AAC Main": ("AAC", "Main"),
                     "AAC LTP": ("AAC", "LTP"), "AAC SSR": ("AAC", "SSR"), "Extended HE-AAC (USAC)": ("USAC", None), "ER AAC LC": ("ER AAC", "LC"),
                     "ER AAC LTP": ("ER AAC", "LTP"), "ER AAC ELD": ("ER AAC ELD", None),
                     "ER AAC ELD with SBR": ("ER AAC ELD", None), "ER AAC ELD with MPEG Surround": ("ER AAC ELD", None), "ER AAC ELD with SBR and MPEG Surround": ("ER AAC ELD", None)}
# MediaInfo's format of the streams whose frames the analyzer does not read; the analyzer's name for the others is MediaInfo's.
ENCRYPTED_FORMATS = {"MPEG-1 audio": "MPEG Audio", "HE-AAC": "AAC", "HE-AAC v2": "AAC", "AAC Main": "AAC", "Apple Lossless": "ALAC"}
# MediaInfo counts the samples that stts gives a duration (File_Mpeg4.cpp lines 774, 799 and 852
# fill FrameCount and Source_FrameCount from stts_FrameCount, which File_Mpeg4_Elements.cpp line 8755
# sums) and takes the stream size from the sizes stsz lists (stsz_StreamSize, File_Mpeg4.cpp lines
# 801 and 855), whether or not a chunk places the samples in the file; the analyzer leaves out what
# has no place, with a finding.
STTS_COUNT = "MediaInfo counts the samples stts gives a duration (File_Mpeg4.cpp lines 774, 799 and 852: FrameCount from stts_FrameCount, summed in File_Mpeg4_Elements.cpp line 8755)"
UNPLACED_UNITS = STTS_COUNT + ", whether or not the chunks place them in the file; the analyzer leaves out the samples that have no place, with a finding"
UNPLACED_SIZE = "MediaInfo sums the sizes stsz lists (File_Mpeg4_Elements.cpp, stsz: stsz_StreamSize, filled in File_Mpeg4.cpp lines 801 and 855), whether or not the chunks place the samples in the file; the analyzer leaves out the samples that have no place, with a finding"
ADTS_ERRORS = "MediaInfo counts only the ADTS frames whose raw data blocks it parses without an error; its trace (--Details=1) lists every frame"
LTP_SCE = ("MediaInfo 26.01 reads the second ltp_data_present flag of an ics_info when its member common_window is set (File_Aac_GeneralAudio.cpp, ics_info), which only channel_pair_element sets "
          "and File_Aac's constructor does not initialize, so for a mono LTP frame with ltp_data (single_channel_element) it depends on the heap's content whether MediaInfo misreads the frame, "
          "to \"Missing ID_END\", and does not count it; with the heap zero-filled (MALLOC_PERTURB_=255) it counts every frame of these fixtures as the analyzer does")
# Explained differences that MediaInfo may also not show: its reading is undefined behavior (LTP_SCE).
MEDIAINFO_MAY_AGREE = {("adts/ltp-crc-failed", "access units"), ("adts/ltp-gap", "access units"), ("adts/ltp-tns-noise", "access units"), ("adts/ltp-feedback-growth", "access units")}
# Fixtures on which MediaInfo reads a field differently, with the evidence.
SBR_ANYWHERE = "MediaInfo 26.01 names a stream HE-AAC, with SBR signaled \"Yes (Implicit)\", from the first SBR payload it meets, anywhere in the file and in any frame (File_Aac_GeneralAudio_Sbr.cpp, sbr_extension_data); the analyzer decides on the first block read to its end in an intact frame, by whether it holds SBR data after a channel element (aac.sbr-inconsistent and aac.sbr-data-sparse where later blocks differ, docs/formats/aac.md)"
PS_ONE_CHANNEL = "MediaInfo 26.01 names the stream HE-AAC v2 with two channels and the layout L R from the parametric stereo extension in the single channel element's SBR data (File_Aac_GeneralAudio_Sbr_Ps.cpp line 80 and FillInfosHEAACv2 in File_Aac_GeneralAudio.cpp; for a program config element, program_config_element calls FillInfosHEAACv2(\"NBC\"), lines 3109-3110, which gives PS \"Yes (NBC)\"), whatever the core; the analyzer, like the decoders, applies it to a core of one channel only (fdk-aac's sbrdecoder.cpp, ffmpeg's aacdec_template.c)"
NO_CHANNELS = "MediaInfo 26.01 gives this track no channel count; it takes the channels of a coding from its frames (File_Ac3, File_Dts, File_Mpega), which are encrypted"
NO_FORMAT = "MediaInfo names the coding from the esds box of the sample entry (File_Mpeg4_Elements.cpp, the sample entry's codec); the analyzer, with no frma box to name the original format, reports the sample entry's own kind"
MOOV_TRACKS = "MediaInfo lists the audio tracks of moov; the analyzer reports a stream only for samples its tables or fragments place, and these fragments place them for one track or none"
FIRST_ENTRY = "MediaInfo reads the first sample entry of the track (File_Mpeg4_Elements.cpp), which does not say that the track is encrypted; the analyzer reads the entries the chunks use"
ALAC_TRACK = "MediaInfo lists the audio track from its sample entry; the analyzer reports a stream only for a coding it analyzes (mp4.codec-not-analyzed)"
LD_SBR_DUAL_RATE = ("MediaInfo 26.01 skips ldSbrSamplingRate in ELDSpecificConfig (File_Aac_GeneralAudio.cpp, ELDSpecificConfig: Skip_SB(\"ldSbrSamplingRate\")) "
                    "and reports the core rate; with dual-rate low-delay SBR the output is twice that rate (ISO/IEC 14496-3, 4.6.19), which the analyzer reports")
LD_MPS_CHANNELS = ("MediaInfo 26.01 gives an ER AAC ELD stream with low delay MPEG Surround 2-1-2 the channels of its core, one (it does not read the MPEG Surround configuration, ELDEXT_LDSAC); "
                   "the analyzer states the two channels of the upmix (ISO/IEC 23003-2 Annex B), which it applies")
SBR_UNREADABLE = "observed with MediaInfo 26.01: it leaves out of its access unit count the frames whose SBR data breaks a rule or runs past its fill element (one fewer for each such frame in these files); it counts the frames of a bad SBR header"
AAC_IIF = ("MediaInfo 26.01 does not know audio object type 47 (AAC IIF): it names the codec mp4a-40-47, reads no channels and calls the bitrate constant from the equal "
           "sizes of the access units; the analyzer names the object type and reads no channel count (channel configuration 0, ISO/IEC 14496-3:2019/Amd 1:2026)")
MEDIAINFO_READS_OTHERWISE = {
    "mp4/aac-iif-config": dict.fromkeys(["format", "channels", "bitrate mode"], AAC_IIF),
    "mp4/aac-iif-reserved": dict.fromkeys(["format", "channels", "bitrate mode"], AAC_IIF),
    "mp4/aac-iif-presentations": dict.fromkeys(["format", "channels", "bitrate mode"], AAC_IIF),
    "mp4/aac-iif-block-streams": dict.fromkeys(["format", "channels", "bitrate mode"], AAC_IIF),
    "aac/windows-he-m4a-cbr-eight44": {"channel layout": "MediaInfo 26.01 gives no channel layout for channel configuration 7 with explicit SBR, where the analyzer names the pairs as ISO/IEC 14496-3 Table 1.23 does"},
    "mp4/eld-sbr-crc": {"sample rate": LD_SBR_DUAL_RATE},
    "mp4/eld-sbr-mono-480": {"sample rate": LD_SBR_DUAL_RATE},
    "mp4/eld-sbr-mono-480-fixfix4": {"sample rate": LD_SBR_DUAL_RATE},
    "mp4/eld-sbr-mono-fixfix": {"sample rate": LD_SBR_DUAL_RATE},
    "mp4/eld-sbr-mono-ldtran": {"sample rate": LD_SBR_DUAL_RATE},
    "mp4/eld-sbr-stereo": {"sample rate": LD_SBR_DUAL_RATE},
    "mp4/eld-sbr-truncated": {"sample rate": LD_SBR_DUAL_RATE},
    "mp4/eld-sbr-unfilled-bands": {"sample rate": LD_SBR_DUAL_RATE},
    "aac/eld-mps-smoothing-480": {**dict.fromkeys(["channels", "channel layout"], LD_MPS_CHANNELS)},
    "aac/eld-mps-temporal-shaping-512": {**dict.fromkeys(["channels", "channel layout"], LD_MPS_CHANNELS)},
    "aac/apple-aacg-m4a-default-b24-st44": {**dict.fromkeys(["channels", "channel layout"], LD_MPS_CHANNELS)},
    "aac/apple-aacg-m4a-default-b64-st44": {**dict.fromkeys(["channels", "channel layout"], LD_MPS_CHANNELS)},
    "aac/xaac-eld-v2-payloads": {"sample rate": LD_SBR_DUAL_RATE, **dict.fromkeys(["channels", "channel layout"], LD_MPS_CHANNELS)},
    "aac/apple-aacg-m4a-dual-b32-st44": {"sample rate": LD_SBR_DUAL_RATE, **dict.fromkeys(["channels", "channel layout"], LD_MPS_CHANNELS)},
    "aac/xaac-eld-v2-32-480": {"sample rate": LD_SBR_DUAL_RATE, **dict.fromkeys(["channels", "channel layout"], LD_MPS_CHANNELS)},
    "aac/xaac-eld-v2-44-512": {"sample rate": LD_SBR_DUAL_RATE, **dict.fromkeys(["channels", "channel layout"], LD_MPS_CHANNELS)},
    "aac/xaac-eld-v2-48-480": {"sample rate": LD_SBR_DUAL_RATE, **dict.fromkeys(["channels", "channel layout"], LD_MPS_CHANNELS)},
    "aac/xaac-eld-v2-48-512": {"sample rate": LD_SBR_DUAL_RATE, **dict.fromkeys(["channels", "channel layout"], LD_MPS_CHANNELS)},
    "aac/xaac-eld-v2-decorr-1": {"sample rate": LD_SBR_DUAL_RATE, **dict.fromkeys(["channels", "channel layout"], LD_MPS_CHANNELS)},
    "aac/xaac-eld-v2-decorr-2": {"sample rate": LD_SBR_DUAL_RATE, **dict.fromkeys(["channels", "channel layout"], LD_MPS_CHANNELS)},
    "aac/xaac-eld-v2-frame-length": {"sample rate": LD_SBR_DUAL_RATE},
    "aac/xaac-eld-v2-header-differs": {"sample rate": LD_SBR_DUAL_RATE, **dict.fromkeys(["channels", "channel layout"], LD_MPS_CHANNELS)},
    "aac/xaac-eld-v2-no-configuration": {"sample rate": LD_SBR_DUAL_RATE},
    "aac/xaac-eld-v2-payload-cut": {"sample rate": LD_SBR_DUAL_RATE, **dict.fromkeys(["channels", "channel layout"], LD_MPS_CHANNELS)},
    "aac/xaac-eld-v2-reserved-resolution": {"sample rate": LD_SBR_DUAL_RATE},
    "aac/xaac-eld-v2-split-frame": {"sample rate": LD_SBR_DUAL_RATE, **dict.fromkeys(["channels", "channel layout"], LD_MPS_CHANNELS)},
    "aac/xaac-eld-v2-tree-5151": {"sample rate": LD_SBR_DUAL_RATE},
    "aac/xaac-eld-v2-unit-lost": {"sample rate": LD_SBR_DUAL_RATE, **dict.fromkeys(["channels", "channel layout"], LD_MPS_CHANNELS)},
    "adts/fill-sbr-with-other-payload": dict.fromkeys(["format", "sample rate", "SBR signaling"], "MediaInfo 26.01 finds no SBR in a fill element whose first extension payload is another type, which 4.5.2.1.5.2 does not allow next to SBR data: it names the stream AAC LC at the core rate, where the analyzer reads the SBR data and reports aac.fill-sbr-with-other-payload"),
    "mp4/ffmpeg-cenc-mp3": {"channels": NO_CHANNELS},
    "mp4/cenc-ac3": {"channels": NO_CHANNELS},
    "mp4/cenc-dts": {"channels": NO_CHANNELS},
    "mp4/cenc-mpeg-audio": {"channels": NO_CHANNELS},
    "mp4/cenc-second-entry": {"encryption": FIRST_ENTRY},
    "mp4/cenc-entry-out-of-range": {"encryption": FIRST_ENTRY},
    "mp4/cenc-fragmented-no-tfhd": {"encryption": FIRST_ENTRY},
    "mp4/cenc-fragmented-traf-in-trak": {"streams": MOOV_TRACKS},
    "mp4/cenc-fragmented-moof-in-trak": {"streams": MOOV_TRACKS},
    "mp4/cenc-fragmented-two-tfhd": {"streams": MOOV_TRACKS},
    "mp4/cenc-fragmented-two-tfhd-protecting": {"streams": MOOV_TRACKS},
    "mp4/cenc-clear-unparsed": {"channels": "MediaInfo 26.01 gives this track no channel count: it reads an ALAC track's channels from the alac box (File_Mpeg4_Elements.cpp), which the hand-built entry does not have"},
    "mp4/truncated-in-tenc": {"streams": "MediaInfo lists the audio track from its sample entry, which the cut leaves whole; the analyzer reports a stream only for samples its sample tables place (the cut file has no stts, stsc, stsz or stco box)"},
    "mp4/enca-no-sinf": {"format of an encrypted stream": NO_FORMAT},
    "mp4/sinf-no-frma": {"format of an encrypted stream": NO_FORMAT},
    "mp4/ps-in-channel-pair": dict.fromkeys(["format", "PS signaling"], "MediaInfo reads a parametric stereo extension in a channel pair's SBR data (File_Aac_GeneralAudio_Sbr.cpp, sbr_channel_pair_element: ps_data); the analyzer, like the decoders, does not apply it there: FFmpeg 8.0 turns PS off for a configuration of more than one channel (mpeg4audio.c, ff_mpeg4audio_get_config_gb: channels & ~0x01) and skips the extension (aacsbr_template.c, read_sbr_extension), and faad2 2.11 decodes a channel pair's SBR without PS (specrec.c, reconstruct_channel_pair: sbrDecodeCoupleFrame)"),
    "mp4/chunk-outside-file": {"access units": UNPLACED_UNITS, "stream size": UNPLACED_SIZE},
    "mp4/usac-gap-before-dependent": {"access units": UNPLACED_UNITS, "stream size": UNPLACED_SIZE},
    "mp4/usac-gap-before-independent": {"access units": UNPLACED_UNITS, "stream size": UNPLACED_SIZE},
    "mp4/usac-gap-before-resetting-dependent": {"access units": UNPLACED_UNITS, "stream size": UNPLACED_SIZE},
    "mp4/sample-lost-mid-stream": {"access units": UNPLACED_UNITS, "stream size": UNPLACED_SIZE},
    "mp4/chunk-sample-mismatch": {"access units": UNPLACED_UNITS, "stream size": UNPLACED_SIZE},
    "mp4/truncated": {"access units": UNPLACED_UNITS, "stream size": UNPLACED_SIZE},
    "adts/truncated": {"access units": "MediaInfo counts the complete ADTS frames only, and the last one is cut 5 bytes short"},
    "mp4/huge-sample-count": {"access units": STTS_COUNT + ": the 4294967280 that stts states, of which stsz sizes 20", "sample table duration": "MediaInfo takes the duration of the 4294967280 samples stts states (File_Mpeg4.cpp, Source_Duration), which no sample backs"},
    "mp4/sample-count-mismatch": {"access units": STTS_COUNT + ": 21, where stsz sizes 20"},
    "adts/ltp-crc-failed": {"access units": LTP_SCE + " (2 of 24 counted: the two frames without ltp_data)"},
    "adts/ltp-gap": {"access units": LTP_SCE + " (2 of 23 counted)"},
    "adts/ltp-tns-noise": {"access units": LTP_SCE + " (7 of 8 counted)"},
    "adts/ltp-feedback-growth": {"access units": LTP_SCE + " (1 of 260 counted: the first frame, which has no ltp_data; and past 128 frames it reports none, see main-prediction-overdue)"},
    "adts/main-prediction-overdue": {"access units": "MediaInfo stops parsing an ADTS file at 128 frames at its default parse speed (Frame_Count_Valid, File_Aac.cpp) and reports no frame count for a file of more (the first 128 frames of this file give 128, 129 frames give none); the file has 246"},
    "adts/corrupt-syntax": {"access units": ADTS_ERRORS + " (21 frames, 16 counted)"},
    "adts/damaged-length": {"access units": ADTS_ERRORS + " (30 frames, 28 counted)"},
    "adts/raw-blocks": {"access units": "MediaInfo reads a crc_check in a frame of several raw data blocks also without protection (File_Aac_Main.cpp, adts_frame), which adts_header_error_check holds only when protection_absent is 0 (ISO/IEC 14496-3 1.A.3.2.3), so it misreads those blocks and counts none of the frames"},
    "adts/sbr-in-three-blocks": dict.fromkeys(["format", "sample rate", "SBR signaling"], SBR_ANYWHERE),
    "adts/sbr-in-one-block": dict.fromkeys(["format", "sample rate", "SBR signaling"], SBR_ANYWHERE),
    "adts/sbr-in-frames-failing-crc": dict.fromkeys(["format", "sample rate", "SBR signaling"], SBR_ANYWHERE),
    "adts/sbr-in-all-but-first-block": dict.fromkeys(["format", "sample rate", "SBR signaling"], SBR_ANYWHERE),
    "adts/sbr-data-invalid": {"access units": SBR_UNREADABLE + " (15 of 16 counted: the sixth, whose grid breaks a rule)"},
    "adts/sbr-past-fill": {"access units": SBR_UNREADABLE + " (15 of 16 counted: the sixth, whose data runs past its fill element)"},
    "adts/sbr-first-and-last-invalid": {"access units": SBR_UNREADABLE + " (8 of 10 counted: the first and the last)"},
    "adts/sbr-ps-cut-before-header": {"access units": SBR_UNREADABLE + " (21 of 22 counted: the fifteenth)"},
    "adts/sbr-lost-then-broken-element": {"access units": SBR_UNREADABLE + " (11 of 12 counted: the sixth)"},
    "adts/sbr-two-elements": {"access units": SBR_UNREADABLE + " (13 of 14 counted: the tenth)"},
    "adts/sbr-lc-decided-broken-grid": {**dict.fromkeys(["format", "sample rate", "SBR signaling"], SBR_ANYWHERE), **{"access units": SBR_UNREADABLE + " (9 of 10 counted: the sixth)"}},
    "adts/sbr-enhancements": {"format": "MediaInfo 26.01 adds eSBR to the profile of a stream whose SBR data carries an extension of EXTENSION_ID_ESBR (\"LC SBR eSBR\"); the analyzer's codec stays HE-AAC and states the enhancements' SBR Delay"},
    "adts/sbr-in-truncated-frame": {"streams": "MediaInfo 26.01 synchronizes an ADTS file on three consecutive frame headers or on frames that end exactly at the end of the file (File_Aac.cpp, Synchronize_ADTS); two frames and a cut third are neither, so it finds no audio stream"},
    "adts/ps-in-multichannel-sce": dict.fromkeys(["format", "channels", "channel layout", "PS signaling"], PS_ONE_CHANNEL),
    "adts/ps-in-pce-multichannel": {**dict.fromkeys(["format", "channels", "channel layout", "PS signaling"], PS_ONE_CHANNEL),
                                    "SBR signaling": "MediaInfo 26.01 reads the program config element of every block, and program_config_element (File_Aac_GeneralAudio.cpp, lines 3095-3107) turns an SBR setting that is already there into \"Yes (NBC)\"; the program config elements of blocks 2 to 12 come after the first block's SBR payload has set \"Yes (Implicit)\", while the analyzer reports implicit SBR"},
    "mp4/ps-signaled-over-stereo-core": {"format": "MediaInfo 26.01 names the stream HE-AAC v2 from object type 29 (File_Aac_Main.cpp, AudioSpecificConfig); the analyzer, like the decoders, applies parametric stereo to a core of one channel only (fdk-aac's sbrdecoder.cpp, ffmpeg's aacdec_template.c)"},
    "adts/blocks-missing": {"access units": "MediaInfo reads a crc_check in a frame of several raw data blocks also without protection (File_Aac_Main.cpp, adts_frame), so it misreads these frames and counts none"},
    "adts/blocks-trailing-bytes": {"access units": "MediaInfo reads a crc_check in a frame of several raw data blocks also without protection (File_Aac_Main.cpp, adts_frame), so it misreads these frames and counts none"},
    "adts/two-signature-streams": dict.fromkeys(["streams", "access units"], "MediaInfo reports an ADTS file as one stream (File_Aac.cpp), where the analyzer starts a second one where the sample rate changes"),
    "mp4/usac-reserved-rate": {"sample rate": "MediaInfo 26.01 leaves the rate at the AudioSpecificConfig's 48000 Hz when the usacSamplingFrequencyIndex is reserved (File_Usac.cpp, UsacConfig, lines 2032-2044); the analyzer shows the rate as unknown"},
    "mp4/eld-ld-sbr-7": {"channel layout": "MediaInfo 26.01 names the outside front pair of channel configuration 7 \"Lw Rw\" (File_Aac_Main.cpp, Aac_ChannelLayout: CH_M_L060 and CH_M_R060), which mediainfo_tool does not map to speakers; the analyzer takes it as left and right of center, as ffmpeg's decoder maps it"},
    "mp4/eld-ld-sbr-13": {"channel layout": "MediaInfo 26.01 names the pair after the front left and right of channel configuration 13 \"Lw Rw\" (File_Aac_Main.cpp, Aac_ChannelLayout: CH_M_L060 and CH_M_R060), and the top, bottom and second LFE channels (CH_U_*, CH_T_000, CH_L_*, CH_LFE2), which mediainfo_tool does not map to speakers; the analyzer takes the pairs as ffmpeg's decoder maps them"},
    "mp4/er-lc-channel-configuration-13": {"channel layout": "MediaInfo 26.01 names the pair after the front left and right of channel configuration 13 \"Lw Rw\" (File_Aac_Main.cpp, Aac_ChannelLayout: CH_M_L060 and CH_M_R060), and the top, bottom and second LFE channels (CH_U_*, CH_T_000, CH_L_*, CH_LFE2), which mediainfo_tool does not map to speakers; the analyzer takes the pairs as ffmpeg's decoder maps them"},
    "mp4/er-ld-channel-configuration-13": {"channel layout": "MediaInfo 26.01 names the pair after the front left and right of channel configuration 13 \"Lw Rw\" (File_Aac_Main.cpp, Aac_ChannelLayout: CH_M_L060 and CH_M_R060), and the top, bottom and second LFE channels (CH_U_*, CH_T_000, CH_L_*, CH_LFE2), which mediainfo_tool does not map to speakers; the analyzer takes the pairs as ffmpeg's decoder maps them"},
    "mp4/er-lc-channel-configuration-14": {"channel layout": "MediaInfo 26.01 gives channel configuration 14 the layout \"ChannelLayout14\" (observed as a black box), which mediainfo_tool does not map to speakers; ffprobe names it 5.1.2(back), the speakers of the analyzer's layout"},
    "adts/adif-header-truncated": {"streams": "MediaInfo reads the fields of an ADIF header and reports a stream where the analyzer, whose header ends inside a field, reports none"},
    "adts/adif-header-no-channels": {"streams": "MediaInfo reports a stream from the header's bit rate where the analyzer, whose program config element names no channels, reports none"},
    "adts/adif-header-reserved-rate": {"streams": "MediaInfo reports a stream from the header's bit rate where the analyzer, whose program config element has a reserved sampling frequency index, reports none"},
    "adts/streams-limited": dict.fromkeys(["streams", "access units"], "MediaInfo reports an ADTS file as one stream (File_Aac.cpp), where the analyzer starts a new one at each change of the sample rate (64 of them, then the frames are in no stream)"),
    "adts/stream-change": dict.fromkeys(["streams", "access units"], "MediaInfo reports an ADTS file as one stream (File_Aac.cpp), where the analyzer starts a second one where the sample rate changes"),
    "adts/zero-bytes-before-stream-change": dict.fromkeys(["streams", "access units"], "MediaInfo reports an ADTS file as one stream (File_Aac.cpp), where the analyzer starts a second one where the sample rate changes"),
    "mp4/opus-dops-version-1-in-mp4": {"streams": ALAC_TRACK},
    "mp4/samples-overlap-chunks": {"streams": ALAC_TRACK},
    "mp4/samples-overlap-fragments": {"streams": ALAC_TRACK},
    "mp4/too-data-type-0": {"encoding tool": "MediaInfo shows a data atom of the implicit type 0 that it does not decode as \"(Binary)\" (File_Mpeg4_Elements.cpp, moov_meta_ilst_xxxx_data: case 0x00, default branch, lines 3849-3851); the analyzer shows the bytes as hexadecimal text"},
    "mp4/track-meta-before-mdia": dict.fromkeys(["tag title", "tag track"], "MediaInfo reads a meta box in a trak box (moov_trak_meta, File_Mpeg4_Elements.cpp line 1450) and has no entry for a udta box there, so it skips the item list in trak/udta/meta that the analyzer shows"),
    "mp4/id32": dict.fromkeys(["tag title", "tag track"], "MediaInfo skips the ID3v2 tag in an ID32 box (File_Mpeg4_Elements.cpp, moov_udta_ID32: Skip_XX \"ID3v2data\")"),
    "mp4/ilst-all-types": {"tag performer": "MediaInfo writes \"UTF-16 encoding not yet supported\" for an iTunes data atom of type 2 (File_Mpeg4_Elements.cpp, moov_meta_ilst_xxxx_data)"},
    "mp4/quicktime-udta-text": dict.fromkeys(["tag title", "tag track"], "MediaInfo reads a ©nam atom of the movie's user data as a version and flags (the size and language) and one UTF-8 text to the end of the atom (File_Mpeg4_Elements.cpp, moov_udta_xxxx: Method_String3, Get_UTF8), so it gives no title for an atom of two items whose first is Macintosh-encoded, where the analyzer decodes each item by its language code"),
    "mp4/trailing-id3v1": dict.fromkeys(["tag title", "tag track"], "MediaInfo's MP4 parser has no tag helper (File_Mpeg4.h: File_Mpeg4 derives from File__Analyze, not File__Tags_Helper), so it reads no ID3v1 tag after the boxes"),
}


def sbr_signaling(report, stream_node, codec):
    """MediaInfo's Format_Settings_SBR and _PS for the stream: "Implicit" where the access units
    carry SBR or PS that the configuration does not signal, "NBC" (not backward compatible) for
    hierarchical signaling, object type 5 or 29 first, "Explicit" for the backward-compatible sync
    extensions, which can also signal their absence (File_Aac_Main.cpp, AudioSpecificConfig)."""
    config = next((n for n in mi.walk(report["root"]) if n["name"] == "AudioSpecificConfig" and n.get("children")), None)
    implicit = any(f["code"] == "aac.implicit-sbr" for f in report["findings"])
    object_type = mi.leading_number(mi.value(config, "Audio Object Type")) if config else None
    flags = {n["name"]: n.get("value") for n in mi.walk(config)} if config else {}
    sbr = ps = None
    if object_type in (5, 29):
        sbr = "Yes (NBC)"
    elif "HasSbr" in flags:
        sbr = "Yes (Explicit)" if flags["HasSbr"] else "No (Explicit)"
    elif implicit:
        sbr = "Yes (Implicit)"
    if object_type == 29:
        ps = "Yes (NBC)"
    elif "HasPs" in flags:
        ps = "Yes (Explicit)" if flags["HasPs"] else "No (Explicit)"
    elif codec == "HE-AAC v2":
        ps = "Yes (Implicit)"
    return sbr, ps


def mediainfo_aac_mode(report, node, track_box):
    """The bitrate mode MediaInfo gives an AAC stream, which follows frame sizes more than the
    encoder's declaration that the analyzer reports (ADTS buffer fullness 0x7FF, ADIF's
    bitstream_type, esds avgBitrate 0 by ISO/IEC 14496-1 6.2.6.6.2):

    - ADIF: bitstream_type (File_Aac_Main.cpp, adif_header).
    - ADTS: VBR where the largest frame exceeds the smallest by more than 2 %, and none otherwise
      (File_Aac.cpp, Streams_Finish, which writes CBR only at parse speed 1, the default being 0.5).
      Streams_Update's reading of the buffer fullness reaches no output, since Open_Buffer_Finalize
      runs it after Streams_Fill has copied the stream's fields (File__Analyze.cpp).
    - MP4: from the esds's avgBitrate where it is set and not the "buggy" 0x1000 that also fills
      bufferSizeDB and maxBitrate: CBR where maxBitrate is 0 or within 0.5 % above it, VBR otherwise
      (File_Mpeg4_Descriptors.cpp, DecoderConfigDescriptor). Otherwise, in a file without fragments
      and a track without stss, VBR where the largest sample stsz sizes exceeds the smallest by more
      than 1 %, CBR otherwise (File_Mpeg4.cpp, Streams_Finish, lines 1379-1396), and none else."""
    if node["name"] == "ADIF":
        return "VBR" if str(mi.value(node, "ADIF Header", "Bitstream Type")).startswith("1") else "CBR"
    statistics = mi.child(node, "Statistics")
    if node["name"] == "ADTS":
        return "VBR" if mi.value(statistics, "Largest Frame") > mi.value(statistics, "Smallest Frame") * 1.02 else None
    if track_box is None:
        return None
    config = next((n for n in mi.walk(track_box) if n["name"] == "DecoderConfigDescriptor"), None)
    average, maximum, buffer = (mi.leading_number(mi.value(config, name)) or 0 for name in ("Average Bitrate", "Maximum Bitrate", "Buffer Size"))
    if average > 0 and not buffer == average == maximum == 0x1000:
        return "CBR" if not maximum or average <= maximum <= average * 1.005 else "VBR"
    if any(n["name"] == "moof" for n in mi.walk(report["root"])) or any(n["name"] == "stss" for n in mi.walk(track_box)):
        return None
    return "VBR" if mi.value(statistics, "Smallest Access Unit") * (1.005 + 0.005) < mi.value(statistics, "Largest Access Unit") else "CBR"


def fragment_ticks(report, track_box):
    """The sum of the track's sample durations over its movie fragments: each track run's own
    durations, or the track fragment header's default, or the track extends box's (ISO/IEC 14496-12
    8.8.3, 8.8.7, 8.8.8)."""
    track_id = mi.value(mi.child(track_box, "tkhd"), "Track ID")
    trex = next((n for n in mi.walk(report["root"]) if n["name"] == "trex" and mi.value(n, "Track ID") == track_id), None)
    ticks = 0
    for fragment in (n for n in mi.walk(report["root"]) if n["name"] == "traf"):
        header = mi.child(fragment, "tfhd")
        if mi.value(header, "Track ID") != track_id:
            continue
        default = mi.value(header, "Default Sample Duration") or mi.value(trex, "Default Sample Duration") or 0
        for run in (n for n in fragment.get("children", []) if n["name"] == "trun"):
            durations = [mi.value(sample, "Duration") for sample in run.get("children", []) if sample["name"] == "Sample"]
            ticks += sum(durations) if durations and None not in durations else mi.value(run, "Sample Count") * default
    return ticks


def movie_box(report):
    """The first top-level moov box: the movie. A moov box inside another box, or a second one, is shown and is not the movie (docs/formats/mp4.md)."""
    return mi.child(report["root"], "MP4", "moov")


def movie_tracks(report):
    """The movie's trak boxes, in order; the streams follow them."""
    return [n for n in (movie_box(report) or {}).get("children", []) if n["name"] == "trak"]


def milliseconds(seconds):
    """Seconds as MediaInfo writes a duration: rounded to the millisecond (ZenLib's float64_int64s)."""
    return f"{math.floor(seconds * 1000 + 0.5) / 1000:.3f}"


def check_mediainfo_pcm(tally, track, node):
    """The format and byte order MediaInfo reads from a PCM sample entry. Its fpcm (floating-point PCM of MP4), alaw and ulaw entries are named by their codes or as ADPCM in the
    version run here (24.01), so only the integer and the QuickTime float entries, which it names PCM, are compared; 8-bit samples have no byte order."""
    if track.get("CodecID") in ("fpcm", "alaw", "ulaw"):
        return
    tally.compare("format", track.get("Format"), "PCM")
    statistics = mi.child(node, "Statistics")
    if mi.value(statistics, "Bits per Sample") != 8:
        tally.compare("byte order", track.get("Format_Settings_Endianness"), "Little" if mi.value(statistics, "Byte Order") == "little-endian" else "Big")


def check_mediainfo(path, tally, check=None):
    """MediaInfo must report each audio track's format and AAC profile, ADTS's MPEG version, sample
    rate, channels and layout, SBR and PS signaling, bitrate mode, access units and stream size, and
    for MP4 the duration, the encoding tool and the iTunes metadata's title, artist and album."""
    problems = tally.start(f"{path.parent.name}/{path.stem}")
    if "mediainfo" in (check or {}).get("skip", {}):
        return problems
    report = mi.plain(json.loads((path.parent / (path.stem + ".report.json")).read_text(encoding="utf-8")))[0]
    info = tally.read(path)
    audio = info["Audio"] if info else []
    tally.compare("streams", len(audio), len(report["streams"]))
    expected_encryption = (check or {}).get("encryption", {}).get("mediainfo")
    for stream, track in zip(report["streams"], audio):
        node = mi.stream_node(report, stream)
        codec = stream["codec"]
        # MediaInfo reads the sample entry only (File_Mpeg4_Elements.cpp, the sample entry's codec: drms is "iTunes", enca "Encrypted").
        tally.compare("encryption", track.get("Encryption"), expected_encryption if stream.get("protection") else None)
        if stream.get("protection", {}).get("isEncrypted") or (stream.get("isProtected") and not any(n.get("kind") == "Frame" for n in mi.walk(node))):
            # No frames are read (a coding with no parser reads none, encrypted or not), so neither side counts any: the configuration's figures are compared.
            tally.compare("format of an encrypted stream", track.get("Format"), ENCRYPTED_FORMATS.get(codec, codec if codec != "AAC LC" else "AAC"))
            tally.compare("sample rate", track.get("SamplingRate"), str(stream["sampleRate"]))
            tally.compare("channels", track.get("Channels", track.get("Channels_Original")), str(stream["channels"]))
            continue
        if codec.startswith("MPEG") and codec.split()[-1] not in LAYERS:
            # The stream of MPEG audio whose samples are not in one stretch (mp3-two-chunks-gap): described by its sample entry, its frames are not read, so
            # neither the layer nor any frame count can be compared. The format, sample rate and channels the entry states are.
            tally.compare("format", track.get("Format"), "MPEG Audio")
            tally.compare("sample rate", track.get("SamplingRate"), str(stream["sampleRate"]))
            tally.compare("channels", track.get("Channels", track.get("Channels_Original")), str(stream["channels"]))
            continue
        if codec.startswith("MPEG"):
            version, layer = codec.split()[0][5:], LAYERS[codec.split()[-1]]
            tally.compare("format", (track.get("Format"), track.get("Format_Version"), track.get("Format_Profile")), ("MPEG Audio", version, f"Layer {layer}"))
            continue
        is_pcm = codec.startswith("PCM") or codec in ("A-law", "Mu-law")
        if is_pcm:
            check_mediainfo_pcm(tally, track, node)
        else:
            tally.compare("format", (track.get("Format"), track.get("Format_AdditionalFeatures")), MEDIAINFO_FORMATS.get(codec, (codec, None)))
        frame = next((n for n in mi.walk(node) if n.get("kind") == "Frame"), None)
        if node["name"] == "ADTS" and frame is not None:
            tally.compare("MPEG version", track.get("Format_Version"), mi.value(frame, "Version").removeprefix("MPEG-"))
        tally.compare("sample rate", track.get("SamplingRate"), str(stream["sampleRate"]))
        # With a chan box, MediaInfo gives the configuration's channels as Channels_Original.
        tally.compare("channels", track.get("Channels", track.get("Channels_Original")), str(stream["channels"]))
        if stream.get("channelLayout"):
            # The analyzer gives the configuration's layout, and the container's where the configuration names none. MediaInfo 26.01 gives HE-AAC v2
            # the layout "L R" with its two channels (File_Aac_GeneralAudio.cpp, FillInfosHEAACv2), which is the analyzer's.
            reserved = any(f["code"] == "aac.reserved-channel-configuration" for f in report["findings"])
            layout = track.get("ChannelLayout") if reserved or codec == "HE-AAC v2" else track.get("ChannelLayout_Original", track.get("ChannelLayout"))
            tally.compare("channel layout", mi.speakers(layout), mi.normalized(stream["channelLayout"]))
        if codec.startswith(("AAC", "HE-AAC")):
            sbr, ps = sbr_signaling(report, node, codec)
            tally.compare("SBR signaling", track.get("Format_Settings_SBR"), sbr)
            tally.compare("PS signaling", track.get("Format_Settings_PS"), ps)
            tracks = movie_tracks(report)
            index = report["streams"].index(stream)
            tally.compare("bitrate mode", track.get("BitRate_Mode"), mediainfo_aac_mode(report, node, tracks[index] if index < len(tracks) else None))
        if node["name"] == "ADIF":
            # ADIF holds no frames: MediaInfo counts one, takes the file's duration from its size at
            # the header's bitrate, rounded to the millisecond, and the stream size from that duration
            # (File__Analyze_Streams_Finish.cpp, Streams_Finish_StreamOnly and Streams_Finish_Global).
            bitrate = mi.leading_number(mi.value(node, "ADIF Header", "Bitrate"))
            duration = math.floor(path.stat().st_size * 8000 / bitrate + 0.5) if bitrate else None
            tally.compare("frames, duration and stream size of ADIF", (track.get("FrameCount"), track.get("Duration"), track.get("StreamSize")),
                          ("1", f"{duration / 1000:.3f}", str(math.floor(bitrate * duration / 8000 + 0.5))) if duration else ("1", None, None))
            continue
        statistics = mi.child(node, "Statistics")
        if is_pcm:
            # A PCM track has no frames or access units: MediaInfo gives a frame count of 0 or none, and the analyzer counts sample frames. The bytes of its samples are compared.
            tally.compare("stream size", track.get("Source_StreamSize", track.get("StreamSize")), str(mi.byte_count(node)))
        # An Opus MP4 sample is one packet, which holds the frames of every stream of a multistream file: the packets are the access units, not the frames.
        if not is_pcm:
            units = mi.value(statistics, "Access Units") or (mi.value(statistics, "Packets") if codec == "Opus" else None) or mi.value(statistics, "Frames")
            tally.compare("access units", track.get("Source_FrameCount", track.get("FrameCount")), str(units))
            tally.compare("stream size", track.get("Source_StreamSize", track.get("StreamSize")), str(mi.byte_count(node)))
        if node["name"] == "ADTS":
            # MediaInfo gives an ADTS stream's duration only at parse speed 1 or from its risky
            # bitrate estimate, both off by default (File_Aac.cpp, Streams_Update and Streams_Finish).
            tally.compare("ADTS duration", track.get("Duration"), None)
            continue
        # File_Mpeg4.cpp, Streams_Finish: the duration is the track header's, in the movie's time
        # scale, and where the sample table's differs from it, that one is Source_Duration, rounded
        # to the millisecond.
        index = report["streams"].index(stream)
        tracks = movie_tracks(report)
        movie = mi.leading_number(mi.value(mi.child(movie_box(report), "mvhd"), "Timescale"))
        if index >= len(tracks) or not movie:
            continue
        header = mi.leading_number(mi.value(mi.child(tracks[index], "tkhd"), "Duration"))
        if not header:
            # A fragmented file's track header gives no duration; MediaInfo then sums the track
            # runs' sample durations (File_Mpeg4_Elements.cpp, moof_traf_trun).
            media = next((n for n in mi.walk(tracks[index]) if n["name"] == "mdhd"), None)
            tally.compare("fragments' duration", track.get("Duration"), milliseconds(fragment_ticks(report, tracks[index]) / mi.leading_number(mi.value(media, "Timescale"))))
        else:
            tally.compare("track header duration", track.get("Duration"), milliseconds(header / movie))
        media = next((n for n in mi.walk(tracks[index]) if n["name"] == "mdhd"), None)
        table = next((n for n in mi.walk(tracks[index]) if n["name"] == "stts"), None)
        ticks = re.match(r"\d+ samples?, (\d+)", str(mi.value(table) or ""))
        if "Source_Duration" in track and ticks:
            tally.compare("sample table duration", track["Source_Duration"], milliseconds(int(ticks.group(1)) / mi.leading_number(mi.value(media, "Timescale"))))
    general = info["General"] if info else {}
    # MediaInfo files ©swr and ©too of the movie's user data under the same field as an item list's ©too (File_Mpeg4.cpp, Metadata_Get), and keeps
    # the first value it meets, so the first tool by offset is compared; a track's user data is filed with the stream.
    tools = []

    def collect(node, parent=None, in_track=False):
        in_track = in_track or node["name"] == "trak"
        in_user_data = parent == "QuickTime User Data"
        if isinstance(node.get("value"), str) and not (in_track and in_user_data) and (node["name"] == "Encoding Tool" or (in_user_data and node["name"] == "Software")):
            tools.append((node["offset"], node["value"]))
        for c in node.get("children", []):
            collect(c, node["name"], in_track)

    collect(report["root"])
    tools.sort()
    tally.compare("encoding tool", general.get("Encoded_Application"), tools[0][1] if tools else None)
    mi.compare_tags(tally, general, report)
    return problems


def main():
    mi.require()
    tool_versions.require("ffmpeg", "ffprobe", "MP4Box", "faad")
    tally = mi.Tally(MEDIAINFO_READS_OTHERWISE, may_agree=MEDIAINFO_MAY_AGREE)
    failures = 0
    checked = 0
    traced = 0
    for directory in DIRECTORIES:
        if not directory.exists():
            continue
        for path in sorted(p for p in directory.iterdir() if p.suffix in EXTENSIONS):
            manifest = json.loads((directory / (path.stem + ".expected.json")).read_text(encoding="utf-8"))
            check = manifest.get("crosscheck", {})
            problems = []
            wanted = manifest.get("samples") or manifest["units"]
            if check.get("ffprobe"):
                packets = ffprobe_packets(path)
                if check.get("ffprobe_packets", True) and packets != wanted:
                    first = next((i for i, (a, b) in enumerate(zip(packets, wanted)) if a != b), min(len(packets), len(wanted)))
                    problems.append(f"ffprobe lists {len(packets)} packets, the manifest {len(wanted)} samples; first difference at {first}")
                probed = ffprobe_streams(path)
                if len(probed) != len(manifest["streams"]):
                    problems.append(f"ffprobe finds {len(probed)} audio streams, the manifest {len(manifest['streams'])}")
                for expected, actual in zip(manifest["streams"] if check.get("ffprobe_streams", True) else [], probed):
                    channels = expected.get("ffprobe_channels", expected["channels"])
                    rate = expected.get("ffprobe_sample_rate", expected["sample_rate"])
                    if int(actual.get("sample_rate", 0)) != rate or int(actual.get("channels", 0)) != channels:
                        problems.append(f"ffprobe: {actual.get('sample_rate')} Hz, {actual.get('channels')} channels; expected {rate} Hz, {channels}")
                    layout = expected.get("ffprobe_channel_layout", expected["channel_layout"])
                    found = actual.get("channel_layout")
                    agrees = found in (None, "unknown") if layout is None else channel_layouts.same_speakers(found, layout) is True
                    if "ffprobe_channels" not in expected and not agrees:
                        problems.append(f"ffprobe's channel layout {found}, expected {layout}")
                    if "ffprobe_profile" in expected and actual.get("profile") != expected["ffprobe_profile"]:
                        problems.append(f"ffprobe's profile {actual.get('profile')}, expected {expected['ffprobe_profile']}")
            if (encryption := check.get("encryption", {})).get("ffprobe") is not None:
                if ffprobe_encrypted(path) != encryption["ffprobe"]:
                    problems.append(f"ffprobe {'finds no' if encryption['ffprobe'] else 'finds'} \"Encryption info\" side data on the first packet")
            if check.get("mp4box"):
                boxes = mp4box_boxes(path)
                # MP4Box reads one data atom per iTunes item, so it does not list an item's further ones (cover art with several images).
                expected = [(b[0], b[2]) for i, b in enumerate(manifest["boxes"])
                            if not (re.search(r"/ilst/[^/]+/data$", b[0]) and i > 0 and manifest["boxes"][i - 1][0] == b[0])
                            and not is_unlisted(b[0])]
                if boxes != expected:
                    if boxes is None:
                        problems.append("MP4Box cannot read the file")
                    else:
                        first = next((i for i, (a, b) in enumerate(zip(boxes, expected)) if a != b), min(len(boxes), len(expected)))
                        problems.append(f"MP4Box: box {first} is {boxes[first] if first < len(boxes) else None}, the manifest's {expected[first] if first < len(expected) else None}")
            if check.get("mp4box_samples"):
                sizes = mp4box_sample_sizes(path)
                if sizes != [u[1] for u in wanted]:
                    problems.append(f"MP4Box lists {None if sizes is None else len(sizes)} samples of other sizes than the manifest's {len(wanted)}")
            if faad := check.get("faad"):
                line = faad_info(path) or ""
                if "seconds" in faad:
                    ok = line.startswith(f"ADTS, {faad['seconds']} sec") and line.endswith(f" {faad['rate']} Hz")
                else:
                    ok = line.startswith(faad["label"] + "\t") and f", {faad['channels']} ch, {faad['rate']} Hz" in line
                if not ok:
                    problems.append(f"faad -i prints {line!r}, expected {faad}")
            if not {"faad_trace", "all"} & set(check.get("skip", {})) and (directory / (path.stem + ".report.json")).exists():
                report = mi.plain(json.loads((directory / (path.stem + ".report.json")).read_text(encoding="utf-8")))[0]
                traced += check_trace(path, report, problems, check.get("faad_trace_skip", {}))
            elif (directory / (path.stem + ".report.json")).exists():
                skips = check.get("skip", {})
                reason = skips.get("faad_trace") or skips.get("all")
                if any(s.get("categorySeries") for s in json.loads((directory / (path.stem + ".report.json")).read_text(encoding="utf-8"))[0].get("streams", [])):
                    SERIES_SKIPPED.append((path.name, f"the manifest skips the faad2 trace: {reason}"))
            if check.get("decode"):
                messages = decode_messages(path)
                if messages:
                    problems.append(f"ffmpeg decodes with messages: {messages.splitlines()[0]}")
            problems += check_mediainfo(path, tally, check)
            checked += 1
            for problem in problems:
                print(f"{path.relative_to(ROOT)}: {problem}")
            failures += bool(problems)
    for problem in tally.unused():
        print(problem)
        failures += 1
    tally.print()
    print(f"{checked} fixtures checked, {traced} raw data blocks against faad2's trace, {failures} disagree.")
    print(f"Coding series: {len(SERIES_COMPARED)} fixtures, {sum(n for _, n in SERIES_COMPARED)} units compared with faad2's decisions.")
    for name, reason in SERIES_SKIPPED:
        print(f"Coding series of {name} not compared: {reason}")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
