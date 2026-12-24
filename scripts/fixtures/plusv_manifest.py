"""The manifest of an MP3+V fixture: what the frames of the file are, what the MP3 layer's statistics are (stream_stats.py, from the headers and side
information) and which findings it raises."""

import json

import make_mpeg_fixtures as mpeg
import stream_stats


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


def manifest(data, description, encoder, findings, packets=None, derived=None, cut=False):
    frames = packets or walk(data)
    infos = []
    for offset, length in frames:
        coding = stream_stats.read_frame(data, offset, length)
        version = "1" if coding["version"] == "MPEG-1" else "2"
        bitrate = stream_stats.BITRATES[(version, coding["layer"])][coding["bitrate_index"]]
        infos.append(stream_stats.FrameInfo(offset, length, coding["version"], "III", coding["rate"], bitrate, coding=coding))
    # A frame cut by the end of the file is no audio frame, and the statistics leave it out.
    audio = infos[:-1] if cut else infos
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
    return result


def write(directory, name, data, result):
    directory.mkdir(parents=True, exist_ok=True)
    (directory / f"{name}.mp3").write_bytes(data)
    (directory / f"{name}.expected.json").write_text(json.dumps(result, indent=1, ensure_ascii=False) + "\n", encoding="utf-8", newline="\n")
