#!/usr/bin/env python3
"""Takes the encodes of the mp3HD encoder 1.5.0 (mp3hdEncoder, Technicolor and Fraunhofer IIS, Linux build) into tests/fixtures/mpeg-audio/mp3hd.

    python3 scripts/fixtures/import_mp3hd_encodes.py path/to/encodes

The encodes are not reproducible in CI: the program is under a license that forbids distributing it, so it is never committed, only the files it wrote, with its SHA-256.
The directory holds st44-cbr128.mp3, mo48-cbr64.mp3 and st44-title.mp3, encodes of one second of the project's own signals (a decaying chord of tones and seeded noise,
44.1 kHz stereo and 48 kHz mono, 16 bits). For each the script writes external-mp3hd-<name>.mp3, its .provenance.json and its .expected.json (the manifest the MPEG
fixture tests check), with the packets ffprobe finds.
"""

import hashlib
import json
import pathlib
import shutil
import sys

import make_external_mpeg_fixtures as external
import vbr_tags

ROOT = pathlib.Path(__file__).resolve().parents[2]
OUT = ROOT / "tests" / "fixtures" / "mpeg-audio" / "mp3hd"
ENCODER_SHA256 = "61d75dd27e226b18afcdc7c2bfc4166e7fbe7789bf7d558dd54d324a8439d9cd"
# name -> (arguments, sample rate, channel mode, bit rate, signal)
ENCODES = {
    "st44-cbr128": (["-br", "128000"], 44100, "Joint stereo", 128, "1 s of a stereo chord and noise at 44100 Hz"),
    "mo48-cbr64": (["-br", "64000"], 48000, "Mono", 64, "1 s of a mono chord and noise at 48000 Hz"),
    "st44-title": (["-br", "128000", "-Title", "Signal", "-Artist", "Encspect"], 44100, "Joint stereo", 128, "the same signal as external-mp3hd-st44-cbr128, with a title and an artist"),
}


def main():
    source = pathlib.Path(sys.argv[1])
    OUT.mkdir(parents=True, exist_ok=True)
    for name, (arguments, rate, mode, bitrate, signal) in ENCODES.items():
        stem = f"external-mp3hd-{name}"
        target = OUT / f"{stem}.mp3"
        shutil.copyfile(source / f"{name}.mp3", target)
        command = ["mp3hdEncoder", *arguments]
        manifest = {
            "description": f"mp3hdEncoder 1.5.0 {' '.join(arguments)} on {signal}. The ID3v2.4 tag holds the lossless data in an XHD3 frame before the MP3 stream.",
            "crosscheck": True,
            "encoder": {"command": command, "version": "1", "layer": 3, "sample_rate": rate, "channel_mode": mode, "bitrate": bitrate, "info_frame": True, "enhancement": None},
            "ffprobe_packets": external.ffprobe_packets(target),
        }
        # The encoder writes a Xing header frame after the ID3v2 tag, which ffprobe does not list; an ID3v1 tag ends the titled file.
        data = target.read_bytes()
        start, length = external.first_frame(data)
        end = len(data) - (128 if data[-128:-125] == b"TAG" else 0)
        tag = vbr_tags.read(data[start:start + length], data[start + length:end])
        tag["frame_offset"] = start
        manifest["vbr_header"] = tag
        manifest["vbr_header_fields"] = vbr_tags.report_fields(tag)
        manifest["vbr_findings"] = [{"code": code, "contains": contains} for code, contains in vbr_tags.findings(tag, start, audio_header=data[start + length:start + length + 4])]
        manifest["detected_encoder"] = {"name": "Fraunhofer", "confidence": "Medium"}
        manifest["mp3guessenc_stream"] = external.guessenc_stream(target)
        manifest["mp3guessenc_guess"] = external.guessenc_guess(target)
        manifest["mp3guessenc_encoder_string"] = external.guessenc_tag_lines(target).get("Encoder string")
        manifest["enhancement"] = None
        if (ofl := external.guessenc_ofl(target)) is not None:
            manifest["mp3guessenc_ofl"] = ofl
        manifest["statistics"] = external.coding_statistics(target, manifest)
        provenance = {
            "tool": "mp3hdEncoder 1.5.0 (Linux, library 1.1.7)",
            "tool_sha256": ENCODER_SHA256,
            "command": command,
            "signal": signal,
            "sha256": hashlib.sha256(target.read_bytes()).hexdigest(),
        }
        for suffix, value in ((".expected.json", manifest), (".provenance.json", provenance)):
            (OUT / f"{stem}{suffix}").write_text(json.dumps(value, indent=1) + "\n", encoding="utf-8", newline="\n")


if __name__ == "__main__":
    main()
