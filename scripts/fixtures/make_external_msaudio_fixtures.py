#!/usr/bin/env python3
"""Writes the WMA version 1 fixtures of Microsoft's Audio Codec 4.00.0.3752 (April 1999) into tests/fixtures/asf (external-msaudio-*), through MSAudio3752.exe under Wine
(msaudio_tool.py), on the "music" signal of make_external_mpeg_fixtures.py (two seconds at 44.1 kHz stereo, or the same at the rate and channel count of the profile).

Version 1 of the program writes its own container (two header objects, no Header Extension Object, one block in each packet; external-msaudio-wma1-*), version 2 adds the Header Extension Object and a random UUIDv4 File ID (external-msaudio-v2-wma1-*). What the files show is in docs/formats/asf-wma.md.
The encode is not reproducible byte for byte (a run writes other bytes in the header, and the audio packets of some profiles vary between runs too), so the manifests say so.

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
def program(version):
    info = msaudio_tool.VERSIONS[version]
    return (f"{msaudio_tool.VERSION} (MSAUD32.ACM, SHA-256 {msaudio_tool.CODEC[1]}) through {info['exe']} under Wine "
            f"(SHA-256 {info['exe_sha256']}) from {info['archive']} (SHA-256 {info['sha256']})")


# name prefix, version of the wrapper
VERSIONS = [("external-msaudio-wma1-", "v1"), ("external-msaudio-v2-wma1-", "v2")]
# suffix, sample rate, channels, nominal kbit/s (the profile of --list-profiles)
PROFILES = [
    ("stereo-44k-128", 44100, 2, 128),
    ("stereo-44k-48", 44100, 2, 48),
    ("mono-22k-12", 22050, 1, 12),
    ("mono-8k-8", 8000, 1, 8),
]


def manifest(name, version, rate, channels, kbps, path, command, tools):
    container = ("the program writes its own container (two header objects, no Header Extension Object, one block in each packet)" if version == "v1"
                 else "the program writes its own container (the Header Extension Object and a random UUIDv4 File ID, one block in each packet)")
    return {
        "description": (f"Microsoft Audio Codec 4.00.0.3752 (April 1999), WMA version 1 through {msaudio_tool.VERSIONS[version]['exe']} under Wine: two seconds of the music signal, {channels} channel{'s' if channels > 1 else ''}, "
                        f"{rate} Hz, the {kbps} kbit/s profile; {container}."),
        "format": "ASF",
        "encoder": program(version),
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
    binaries = {} if args.manifests_only else {version: msaudio_tool.fetch(version) for _, version in VERSIONS}
    for prefix, version in VERSIONS:
        for suffix, rate, channels, kbps in PROFILES:
            name = prefix + suffix
            path = OUT / f"{name}.wma"
            command = [msaudio_tool.VERSIONS[version]["exe"], "in.wav", f"{name}.wma", "--bitrate", str(kbps)]
            manifest_path = OUT / f"{name}.expected.json"
            if binaries:
                with tempfile.TemporaryDirectory() as tmp:
                    wav = pathlib.Path(tmp) / "music.wav"
                    mpeg.write_tone(wav, rate, channels, signal="music")
                    msaudio_tool.encode(binaries[version], command[3:], wav, path)
            elif not path.exists():
                raise SystemExit(f"{path} is missing.")
            if args.manifests_only and manifest_path.exists():
                tools = json.loads(manifest_path.read_text(encoding="utf-8"))["ffprobe"]
                tools["file_bytes"] = path.stat().st_size
            else:
                tools = asf.probe(path)
            manifest_path.write_text(json.dumps(manifest(name, version, rate, channels, kbps, path, command, tools), indent=1) + "\n", encoding="utf-8")
            print(f"{name}: {path.stat().st_size} bytes")
    return 0


if __name__ == "__main__":
    sys.exit(main())
