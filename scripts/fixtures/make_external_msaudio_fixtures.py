#!/usr/bin/env python3
"""Writes the WMA version 1 fixtures of Microsoft's Audio Codec 4.00.0.3752 (April 1999) into tests/fixtures/asf (external-msaudio-*), through MSAudio3752.exe under Wine
(msaudio_tool.py), on the "music" signal of make_external_mpeg_fixtures.py (two seconds at 44.1 kHz stereo, or the same at the rate and channel count of the profile).

The program writes its own container: two header objects and no Header Extension Object, one block in each packet. What the files show is in docs/formats/asf-wma.md.
The encode is not reproducible byte for byte (a run writes other bytes in the first 755 bytes, the header), so the manifests say so.

    python3 scripts/fixtures/make_external_msaudio_fixtures.py [--manifests-only]

--manifests-only rewrites the manifests from the committed files, keeping what only ffprobe gives (the "ffprobe" part). Needs ffmpeg and ffprobe otherwise, as
make_external_asf_fixtures.py does, and wine.
"""

import argparse
import hashlib
import json
import pathlib
import sys
import tempfile

import make_external_asf_fixtures as asf
import make_external_mpeg_fixtures as mpeg
import msaudio_tool

OUT = asf.OUT
PROGRAM = (f"{msaudio_tool.VERSION} (MSAUD32.ACM, SHA-256 {msaudio_tool.FILES['MSAUD32.ACM']}) through MSAudio3752.exe under Wine "
           f"(SHA-256 {msaudio_tool.FILES['MSAudio3752.exe']}) from MSAudio3752-Win11-x64.zip (SHA-256 {msaudio_tool.SHA256})")

# name, sample rate, channels, nominal kbit/s (the profile of --list-profiles)
FIXTURES = [
    ("external-msaudio-wma1-stereo-44k-128", 44100, 2, 128),
    ("external-msaudio-wma1-stereo-44k-48", 44100, 2, 48),
    ("external-msaudio-wma1-mono-22k-12", 22050, 1, 12),
    ("external-msaudio-wma1-mono-8k-8", 8000, 1, 8),
]


def manifest(name, rate, channels, kbps, path, command, tools):
    return {
        "description": (f"Microsoft Audio Codec 4.00.0.3752 (April 1999), WMA version 1 through MSAudio3752.exe under Wine: two seconds of the music signal, {channels} channel{'s' if channels > 1 else ''}, "
                        f"{rate} Hz, the {kbps} kbit/s profile; the program writes its own container (two header objects, no Header Extension Object, one block in each packet)."),
        "format": "ASF",
        "encoder": PROGRAM,
        "command": command,
        "input": {"channels": channels, "rate": rate, "bits": 16, "seconds": 2, "kind": "music", "generator": "scripts/fixtures/make_external_mpeg_fixtures.py"},
        "sha256": hashlib.sha256(pathlib.Path(path).read_bytes()).hexdigest(),
        "reproducible": False,
        "ffprobe": tools,
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--manifests-only", action="store_true")
    args = parser.parse_args()
    binary = None if args.manifests_only else msaudio_tool.fetch()
    for name, rate, channels, kbps in FIXTURES:
        path = OUT / f"{name}.wma"
        command = ["MSAudio3752.exe", "in.wav", f"{name}.wma", "--bitrate", str(kbps)]
        manifest_path = OUT / f"{name}.expected.json"
        if binary is not None:
            with tempfile.TemporaryDirectory() as tmp:
                wav = pathlib.Path(tmp) / "music.wav"
                mpeg.write_tone(wav, rate, channels, signal="music")
                msaudio_tool.encode(binary, command[3:], wav, path)
        elif not path.exists():
            raise SystemExit(f"{path} is missing.")
        if args.manifests_only and manifest_path.exists():
            tools = json.loads(manifest_path.read_text(encoding="utf-8"))["ffprobe"]
            tools["file_bytes"] = path.stat().st_size
        else:
            tools = asf.probe(path)
        manifest_path.write_text(json.dumps(manifest(name, rate, channels, kbps, path, command, tools), indent=1) + "\n", encoding="utf-8")
        print(f"{name}: {path.stat().st_size} bytes")
    return 0


if __name__ == "__main__":
    sys.exit(main())
