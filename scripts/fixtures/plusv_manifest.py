"""The manifest of an MP3+V fixture: what the frames of the file are, what the MP3 layer's statistics are (stream_stats.py, from the headers and side
information) and which findings it raises."""

import collections
import json

import make_mpeg_fixtures as mpeg
import plusv_blocks
import stream_stats

# A frame's decision, by the letter the generators write it with (docs/design/mp3v.md, "Decisions per frame").
DECISIONS = {"D": "Decoded", "N": "No data", "I": "Data invalid", "W": "Waiting for a fat block", "C": "Channels differ"}


def walk(data):
    """(offset, length) of each frame that the headers chain to, from the start."""
    frames = []
    at = 0
    while at + 4 <= len(data):
        if data[at] != 0xFF or data[at + 1] & 0xE0 != 0xE0:
            at += 1
            continue
        version = "1" if data[at + 1] & 0x18 == 0x18 else "2"
        bitrate = mpeg.bitrate_table(version, 3)[data[at + 2] >> 4]
        rate = {"1": (44100, 48000, 32000), "2": (22050, 24000, 16000)}[version][(data[at + 2] >> 2) & 3]
        length = (144 if version == "1" else 72) * bitrate * 1000 // rate + ((data[at + 2] >> 1) & 1)
        frames.append((at, min(length, len(data) - at)))
        at += length
    return frames


def segments(data, frames):
    """Each frame's ancillary bytes, from the end of its main data to the start of the next frame's, in the frames' data areas laid end to end (the bit reservoir).
    For files without lost or cut data; a cut last frame is left out by the caller. None where the next frame's main data start inside this frame's, so that the
    reservoir places no segment."""
    reservoir = bytearray()
    spans = []
    for offset, length in frames:
        coding = stream_stats.read_frame(data, offset, length)
        side = coding["side_info"]
        begin = len(reservoir) - side["main_data_begin"]
        spans.append((begin, begin + side["main_data_length"]))
        reservoir += data[coding["side_info_end"]:offset + length]
    ends = [begin for begin, _ in spans[1:]] + [len(reservoir)]
    return [bytes(reservoir[end:next_begin]) if next_begin >= end else None for (_, end), next_begin in zip(spans, ends)]


def values(decisions, frame_segments):
    """What the parser must count: the decisions (a letter a frame), the blocks of the frames that are read and the bytes of the blocks and headers, where no frame
    is invalid (how much of a broken frame is data is the analyzer's rule)."""
    assert len(decisions) == len(frame_segments), (len(decisions), len(frame_segments))
    count = None
    fat = lean = total = 0
    for letter, segment in zip(decisions, frame_segments):
        if letter not in "DCW" or segment is None:
            continue
        is_fat = segment[:4] == plusv_blocks.SYNC
        at = blocks = 0
        limit = 2 if is_fat else count or 3
        while blocks < limit and at + 2 <= len(segment) and segment[at:at + 2] != b"UU":
            if is_fat and blocks == 0:
                length = segment[4] & 63
                # fPrivate's low bit, after the sync word, version, length, bands, step and channels (4.1.1, 7.2).
                count = 3 if (int.from_bytes(segment[:8], "big") >> (63 - 49)) & 1 else 2
                limit = count
                fat += letter != "W"
            else:
                length = segment[at] & 63
                lean += letter != "W"
            at += length
            blocks += 1
        total += at
    result = {"decisions": {DECISIONS[k]: n for k, n in sorted(collections.Counter(decisions).items())}}
    if "I" not in decisions:
        result.update({"fat_blocks": fat, "lean_blocks": lean, "data_bytes": total})
    return result


def manifest(data, description, encoder, findings, packets=None, derived=None, cut=False, plusv=None):
    """cut: the file ends inside its last frame (True), or the index of a frame that is cut in the middle of the stream."""
    frames = packets or walk(data)
    infos = []
    for offset, length in frames:
        coding = stream_stats.read_frame(data, offset, length)
        version = "1" if coding["version"] == "MPEG-1" else "2"
        bitrate = stream_stats.BITRATES[(version, coding["layer"])][coding["bitrate_index"]]
        infos.append(stream_stats.FrameInfo(offset, length, coding["version"], "III", coding["rate"], bitrate, coding=coding))
    # A frame cut by the end of the file is no audio frame, and the statistics leave it out.
    at = len(infos) - 1 if cut is True else cut
    audio = infos if at is False else infos[:at] + infos[at + 1:]
    result = {"description": description, "crosscheck": False}
    if derived:
        result["derived"] = derived
    result.update({
        "encoder": encoder,
        "ffprobe_packets": [[o, n] for o, n in frames],
        "findings": sorted(findings),
        "statistics": stream_stats.coding_fields(audio, audio, sum(f.ticks for f in audio)),
    })
    if "mpeg-audio.mp3v" in findings:
        result["enhancement"] = "MP3+V (PlusV)"
    if plusv:
        result["plusv"] = plusv
    return result


def write(directory, name, data, result):
    directory.mkdir(parents=True, exist_ok=True)
    (directory / f"{name}.mp3").write_bytes(data)
    (directory / f"{name}.expected.json").write_text(json.dumps(result, indent=1, ensure_ascii=False) + "\n", encoding="utf-8", newline="\n")
