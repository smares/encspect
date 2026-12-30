#!/usr/bin/env python3
"""Writes the VBRX fixtures: encodes of LAME-X 4.1.1 (Poikosoft's mp3PRO-capable fork of LAME, built by lamex_tool.py and run as a black box)
into tests/fixtures/mpeg-audio/mp3pro, and files patched from one of them that break one check of the VBRX header each into
tests/fixtures/mpeg-audio/vbr.

    python3 scripts/fixtures/make_vbrx_fixtures.py [--analyzer path/to/encspect] [--crafted-only] [name ...]

LAME-X writes a VBRX header after the VBRI seek table of every mp3PRO stream it encodes, not into plain MP3 (which gets LAME's Xing or Info
header with the LAME tag). Each encode is of a generated source (a sum of tones and noise from a seeded generator; its SHA-256 is in the
provenance file) whose length is odd where the VBRX header's exact sample count should show it. The patched files start from the
committed encode external-lamex-mp3pro-cbr64-brief.mp3 (about 30 frames) and, where a field changes, recompute the header's CRC-16 so that only the named
check fails; --crafted-only writes them without the encoder.

What the encodes show (docs/formats/mpeg-audio.md, "The VBRX header"): the LAME block is a LAME tag laid out as LAME's, the header's CRC-16 is the
tag CRC over the frame's bytes before it, the delay is 1,057 and the padding at least 529 core samples with
ceil(source samples / 2) + delay + padding = 576 x the audio frames, and the quality field is a big-endian 32-bit integer (60 for constant bit rate and
80 for -V2).
"""

import hashlib
import json
import math
import pathlib
import random
import struct
import subprocess
import sys
import wave

import lamex_tool
import make_external_mpeg_fixtures as external
import mp3pro_elements as pro
import stream_stats

ROOT = pathlib.Path(__file__).resolve().parents[2]
ENCODES_OUT = ROOT / "tests" / "fixtures" / "mpeg-audio" / "mp3pro"
CRAFTED_OUT = ROOT / "tests" / "fixtures" / "mpeg-audio" / "vbr"
PREFIX = "external-lamex-mp3pro-"
PLAIN_PREFIX = "external-lamex-mp3-"
BASE = "cbr64-brief"
VBRI_OFFSET = 36
VBRI_FIXED = 26

# name -> (source name, settings handed to the encoder, why the encode is here)
SOURCES = {
    "st44": (88201, 2, 44100),
    "mo44": (88201, 1, 44100),
    "st48": (96000, 2, 48000),
    "st44-short": (1000, 2, 44100),
    "st44-brief": (34561, 2, 44100),
    "mo44-brief": (34561, 1, 44100),
    "st48-brief": (38401, 2, 48000),
}
ENCODES = {
    "cbr64-stereo": ("st44", ["-b64"], "an odd source length (88,201) at 44.1 kHz stereo, constant bit rate 64 kbit/s: the VBRX header's exact count is odd"),
    "vbr-v2-stereo": ("st44", ["-V2"], "the same source at -V2, variable bit rate: the quality field is 80 where constant bit rate writes 60"),
    "cbr32-mono": ("mo44", ["-b32"], "mono input: the sample count is per channel"),
    "vbr-v2-mono": ("mo44", ["-V2"], "mono, variable bit rate"),
    "cbr64-48k": ("st48", ["-b64"], "a 48 kHz source of an even length: the core is 24 kHz and the padding 1,055 samples"),
    "cbr64-brief": ("st44-brief", ["-b64"], "an odd source length (34,561) of about 30 frames: the file the crafted vbrx-* fixtures are made from, so that their goldens stay small"),
    "cbr48-lc-stereo": ("st44-brief", ["--mp3pro-lc-stereo", "-b48"], "low-complexity stereo"),
    "cbr96-48k-crc": ("st48-brief", ["-b96", "-p"], "a 48 kHz source with a CRC-16 on every frame"),
    "cbr64-short": ("st44-short", ["-b64"], "a source of 1,000 samples, shorter than two frames of the core"),
}

# Plain MP3 (no --mp3pro): LAME-X writes a Xing or Info header with the LAME tag, no VBRX header.
PLAIN = {
    "cbr128-brief": ("st44-brief", ["-b128"], "plain MP3 without --mp3pro: an Info header with a LAME tag whose encoder string is \"LAMEX4.1\" and no VBRI or VBRX header"),
    "vbr-v2-brief": ("st44-brief", ["-V2"], "plain MP3 without --mp3pro, variable bit rate: a Xing header with a LAME tag whose encoder string is \"LAMEX4.1\" and no VBRI or VBRX header"),
}

# The patched files: name -> (what it breaks, the function that patches the committed encode's bytes).
CRAFTED = {}


def source_wave(name, directory):
    frames, channels, rate = SOURCES[name]
    path = directory / f"{name}.wav"
    random.seed(1)
    data = bytearray()
    for i in range(frames):
        for c in range(channels):
            v = 0.3 * math.sin(2 * math.pi * (440 + 110 * c) * i / rate) + 0.2 * math.sin(2 * math.pi * 3000 * i / rate) + 0.1 * (random.random() - 0.5)
            data += struct.pack("<h", int(v * 32767))
    with wave.open(str(path), "wb") as f:
        f.setnchannels(channels)
        f.setsampwidth(2)
        f.setframerate(rate)
        f.writeframes(bytes(data))
    return path


def crc16(data):
    """CRC-16, polynomial 0xA001 reflected, initial value 0: the LAME tag's CRC, which the VBRX header stores too."""
    crc = 0
    for byte in data:
        crc ^= byte
        for _ in range(8):
            crc = (crc >> 1) ^ 0xA001 if crc & 1 else crc >> 1
    return crc


def vbrx_offset(data):
    entries = struct.unpack(">H", data[VBRI_OFFSET + 18 : VBRI_OFFSET + 20])[0]
    size = struct.unpack(">H", data[VBRI_OFFSET + 22 : VBRI_OFFSET + 24])[0]
    return VBRI_OFFSET + VBRI_FIXED + entries * size


def sample_count(data):
    return struct.unpack(">Q", data[vbrx_offset(data) + 8 : vbrx_offset(data) + 16])[0]


def padding_of(data):
    block = vbrx_offset(data) + 20
    return ((data[block + 22] & 15) << 8) | data[block + 23]


def patched(data, **fields):
    """A copy of the first frame's VBRX header with fields changed (version, length, samples, delay, padding) and the CRC-16 recomputed."""
    out = bytearray(data)
    p = vbrx_offset(data)
    assert out[p : p + 4] == b"VBRX"
    block = p + 20
    if "version" in fields:
        out[p + 4 : p + 6] = struct.pack(">H", fields["version"])
    if "length" in fields:
        out[p + 6 : p + 8] = struct.pack(">H", fields["length"])
    if "samples" in fields:
        out[p + 8 : p + 16] = struct.pack(">Q", fields["samples"])
    delay = fields.get("delay", (out[block + 21] << 4) | (out[block + 22] >> 4))
    padding = fields.get("padding", ((out[block + 22] & 15) << 8) | out[block + 23])
    out[block + 21 : block + 24] = bytes([delay >> 4, (delay & 15) << 4 | padding >> 8, padding & 255])
    out[p + 54 : p + 56] = struct.pack(">H", crc16(out[: p + 54]))
    return bytes(out)


def crc_mismatch(data):
    out = bytearray(data)
    out[vbrx_offset(data) + 19] ^= 1
    return bytes(out)


def cut_by_frame_end(data):
    """The first frame at 32 kbit/s (104 bytes) with a seek table of one entry: the VBRX header starts at byte 64 and the frame ends 40 bytes into it."""
    p = vbrx_offset(data)
    audio = data[first_frame_length(data) :]
    header = bytes([data[0], data[1], (data[2] & 0x0F) | 0x40, data[3]])
    vbri = bytearray(data[VBRI_OFFSET : VBRI_OFFSET + VBRI_FIXED])
    new_length = 72 * 32000 // 22050
    vbri[10:14] = struct.pack(">I", new_length + len(audio))
    vbri[18:20] = struct.pack(">H", 1)
    entry = struct.pack(">H", min(len(audio), 65535))
    frame = bytearray(header + bytes(VBRI_OFFSET - 4) + bytes(vbri) + entry + data[p : p + 56])
    return bytes(frame[:new_length]) + audio


def first_frame_length(data):
    rates = [22050, 24000, 16000]
    bitrates = [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160]
    bitrate = bitrates[data[2] >> 4]
    rate = rates[(data[2] >> 2) & 3]
    return 72000 * bitrate // rate + ((data[2] >> 1) & 1)


CRAFTED = {
    "vbrx-crc-mismatch": ("The CRC-16 of the VBRX header does not match the frame's bytes before it (one bit of the quality field changed): only the VBRI header is used.", crc_mismatch),
    "vbrx-version-unknown": ("A VBRX header of version 2, where only version 1 is known; the CRC-16 is recomputed.", lambda d: patched(d, version=2)),
    "vbrx-length-invalid": ("A VBRX header of version 1 that gives its length as 60 bytes, where version 1 has 56; the CRC-16 is recomputed.", lambda d: patched(d, length=60)),
    "vbrx-sample-count-zero": ("A VBRX header that gives a source sample count of 0; the CRC-16 is recomputed.", lambda d: patched(d, samples=0)),
    "vbrx-sample-count-mismatch": ("A VBRX header whose source sample count is 2,000 more than the frames hold with its delay and padding; the CRC-16 is recomputed.",
                                   lambda d: patched(d, samples=sample_count(d) + 2000)),
    "vbrx-gapless-unusual": ("A VBRX header with a delay of 1,000 and a padding 57 samples more than the encode's (the sum the frames need, but outside the delay of 1,057 its specification documents); the CRC-16 is recomputed.",
                             lambda d: patched(d, delay=1000, padding=padding_of(d) + 57)),
    "vbrx-truncated": ("A VBRX header that starts 64 bytes into a first frame of 104 bytes (a seek table of one entry), so the frame ends 40 bytes into it.", cut_by_frame_end),
}


def is_vbr_finding(code):
    return code.startswith(("mpeg-audio.vbr-", "mpeg-audio.xing-", "mpeg-audio.lame-", "mpeg-audio.music-"))


def analyzer_report(analyzer, path):
    return json.loads(subprocess.run([analyzer, "--ndjson", str(path)], capture_output=True, text=True, check=True).stdout)


def manifest_of(path, data, analyzer, description, tool, header=True):
    packets = external.ffprobe_packets(path)
    frames = pro.frames_of(data) if data[1] & 0xFE == 0xF2 else [(0, packets[0][0])] * header + [tuple(p) for p in packets]
    audio = frames[int(header):]
    assert len(frames) == len(packets) + header
    infos = []
    for offset, length in audio:
        coding = stream_stats.read_frame(data, offset, length)
        bitrate = stream_stats.BITRATES[("1" if coding["version"] == "MPEG-1" else "2", coding["layer"])][coding["bitrate_index"]]
        infos.append(stream_stats.FrameInfo(offset, length, coding["version"], "III", coding["rate"], bitrate, coding=coding))
    statistics = stream_stats.coding_fields(infos, infos, sum(f.ticks for f in infos))
    raw = int.from_bytes(data[audio[0][0] : audio[0][0] + 4], "big")
    mpeg1 = (raw >> 19) & 3 == 3
    rate = ([44100, 48000, 32000] if mpeg1 else [22050, 24000, 16000])[(raw >> 10) & 3]
    mode = ["Stereo", "Joint stereo", "Dual channel", "Mono"][(raw >> 6) & 3]
    encoder = {"tool": tool, "info_frame": header, "version": "1" if mpeg1 else "2", "layer": 3, "sample_rate": rate, "channel_mode": mode, "protected": not (raw >> 16) & 1,
               "emphasis": "None"}
    bitrates = {coding.bitrate for coding in infos}
    if len(bitrates) == 1:
        encoder["bitrate"] = bitrates.pop()
    report = analyzer_report(analyzer, path)
    codes = sorted({f["code"] for f in report["findings"]})
    stream = report["streams"][0]
    frame = next(n for n in report["root"]["children"][0]["children"] if n["name"] == "Frame")
    fields = {}
    if header and not any(c["name"] == "VBRI" for c in frame["children"]):
        fields["Xing"] = next(c["value"] for c in frame["children"] if c["name"] == "Xing")
        fields["LAME Tag/Encoder"] = next(c for c in frame["children"] if c["name"] == "LAME Tag")["value"]
    for header in ("VBRI", "VBRX"):
        node = next((c for c in frame["children"] if c["name"] == header), None)
        if node is None:
            continue
        for c in node.get("children", []):
            if "value" in c and not c.get("children"):
                fields[f"{header}/{c['name']}"] = str(c["value"]) + (" bytes" if c["name"] in ("TOC Entry Size", "Length") else " samples" if c["name"] == "Sample Count" else "")
        if header == "VBRX":
            fields["VBRX"] = str(node["value"])
            lame = next((c for c in node.get("children", []) if c["name"] == "LAME Tag"), None)
            for c in (lame or {"children": []})["children"]:
                if c["name"] in ("Encoder", "Encoder Delay", "Encoder Padding", "Tag CRC") and "value" in c:
                    fields[f"VBRX/LAME Tag/{c['name']}"] = f"0x{c['value']:04X}" if c["name"] == "Tag CRC" else str(c["value"]) + (" samples" if c["name"] in ("Encoder Delay", "Encoder Padding") else "")
    manifest = {
        "description": description,
        "crosscheck": True,
        "encoder": encoder,
        "ffprobe_packets": [[o, n] for o, n in packets],
        "vbr_header_fields": fields,
        "vbr_findings": [{"code": code} for code in codes if is_vbr_finding(code)],
        "findings": [code for code in codes if not is_vbr_finding(code)],
        "statistics": statistics,
        "detected_encoder": {"name": stream["encoder"], "confidence": stream["encoderConfidence"]} if stream.get("encoder") else None,
    }
    if "mpeg-audio.mp3pro" in codes:
        manifest["enhancement"] = "mp3PRO"
    return manifest


def provenance(description, settings, source, wav, data, stem):
    frames, channels, rate = SOURCES[source]
    return {
        "description": description,
        "encoder": {
            "tool": "LAME-X (LAME eXtended 4.1), Poikosoft's fork of LAME, LGPL, built from its Autotools sources and run as a black box (only --help was read)",
            "repository": lamex_tool.REPOSITORY,
            "tag": lamex_tool.TAG,
            "commit": lamex_tool.COMMIT,
            "source_tree_sha256": lamex_tool.TREE_SHA256,
            "binary_sha256": lamex_tool.BINARY_SHA256,
            "command": ["lame", "-S", *settings, "<source>.wav", f"{stem}.mp3"],
        },
        "input": {"name": f"{source}.wav", "frames": frames, "channels": channels, "rate": rate, "sha256": hashlib.sha256(wav.read_bytes()).hexdigest(),
                  "generator": "source_wave() in make_vbrx_fixtures.py: tones at 440 Hz (+110 Hz per channel) and 3 kHz with seeded noise"},
        "file": {"bytes": len(data), "sha256": hashlib.sha256(data).hexdigest()},
        "reproducible": True,
    }


def write_json(path, value):
    path.write_text(json.dumps(value, indent=1, ensure_ascii=False) + "\n", encoding="utf-8", newline="\n")


def main():
    argv = sys.argv[1:]
    analyzer = argv[argv.index("--analyzer") + 1] if "--analyzer" in argv else str(ROOT / "src" / "Encspect.Cli" / "bin" / "Release" / "net11.0" / "encspect")
    crafted_only = "--crafted-only" in argv
    names = [a for i, a in enumerate(argv) if not a.startswith("--") and (i == 0 or argv[i - 1] != "--analyzer")]
    ENCODES_OUT.mkdir(parents=True, exist_ok=True)
    CRAFTED_OUT.mkdir(parents=True, exist_ok=True)
    if not crafted_only:
        binary = lamex_tool.build()
        if lamex_tool.sha256(binary) != lamex_tool.BINARY_SHA256:
            raise SystemExit(f"{binary} has SHA-256 {lamex_tool.sha256(binary)}, expected {lamex_tool.BINARY_SHA256}")
        work = pathlib.Path(lamex_tool.cache_directory()) / "work"
        work.mkdir(exist_ok=True)
        for name, (source, settings, why) in ENCODES.items():
            if names and name not in names and PREFIX + name not in names:
                continue
            wav = source_wave(source, work)
            stem = PREFIX + name
            path = ENCODES_OUT / f"{stem}.mp3"
            command = [str(binary), "-S", "--mp3pro", *settings, str(wav), str(path)]
            subprocess.run(command, check=True, capture_output=True)
            data = path.read_bytes()
            frames, channels, rate = SOURCES[source]
            description = (f"An encode of LAME-X 4.1.1 ({' '.join(['--mp3pro', *settings])}) of {frames:,} samples per channel, {channels} channel{'s' if channels > 1 else ''} "
                           f"at {rate} Hz: {why}. A VBRI header and a VBRX header in the first frame.")
            manifest = manifest_of(path, data, analyzer, description, "LAME-X 4.1.1 (LAME eXtended 4.1), built from source, as a black box")
            write_json(ENCODES_OUT / f"{stem}.expected.json", manifest)
            write_json(ENCODES_OUT / f"{stem}.provenance.json", provenance(description, ["--mp3pro", *settings], source, wav, data, stem))
            print(stem, len(data), manifest["findings"])
    if not crafted_only:
        for name, (source, settings, why) in PLAIN.items():
            if names and name not in names and PLAIN_PREFIX + name not in names:
                continue
            wav = source_wave(source, work)
            stem = PLAIN_PREFIX + name
            path = CRAFTED_OUT / f"{stem}.mp3"
            subprocess.run([str(binary), "-S", *settings, str(wav), str(path)], check=True, capture_output=True)
            data = path.read_bytes()
            description = f"An encode of LAME-X 4.1.1 ({' '.join(settings)}) of {SOURCES[source][0]:,} samples per channel, stereo at 44.1 kHz: {why}."
            write_json(CRAFTED_OUT / f"{stem}.expected.json", manifest_of(path, data, analyzer, description, "LAME-X 4.1.1 (LAME eXtended 4.1), built from source, as a black box"))
            write_json(CRAFTED_OUT / f"{stem}.provenance.json", provenance(description, settings, source, wav, data, stem))
            print(stem, len(data))
    base = (ENCODES_OUT / f"{PREFIX}{BASE}.mp3").read_bytes()
    for name, (why, make) in CRAFTED.items():
        if names and name not in names:
            continue
        data = make(base)
        path = CRAFTED_OUT / f"{name}.mp3"
        path.write_bytes(data)
        description = f"{why} Made from {PREFIX}{BASE}.mp3 by make_vbrx_fixtures.py."
        write_json(CRAFTED_OUT / f"{name}.expected.json", manifest_of(path, data, analyzer, description, f"patched from {PREFIX}{BASE}.mp3"))
        print(name, len(data))


if __name__ == "__main__":
    main()
