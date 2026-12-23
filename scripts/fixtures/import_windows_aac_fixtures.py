#!/usr/bin/env python3
"""Takes the files of the windows-aac-fixtures workflow's artifact into tests/fixtures/aac.

    python3 scripts/fixtures/import_windows_aac_fixtures.py path/to/extracted/artifact [--force]

The artifact is the directory the aac-fixtures tool wrote (manifest.json and the files). The importer checks that every file's SHA-256 and size are the
manifest's, copies it byte for byte and writes its .provenance.json (the image, mfAACEnc.dll's version and the file's settings). The output is not
reproducible: the muxer stamps the time of the encode, and a later image may carry another encoder, so the files are committed once. The manifests
(.expected.json) come from make_external_aac_fixtures.py --manifests-only. A file that is already there is left alone unless it is the same bytes or
--force is given.
"""
import hashlib
import json
import pathlib
import sys

OUT = pathlib.Path(__file__).resolve().parents[2] / "tests" / "fixtures" / "aac"
ROUTES = {"SinkMp4": "Sink Writer, MPEG-4 container", "SinkAdts": "Sink Writer, ADTS container", "TransformAdts": "the encoder transform by itself, ADTS output (MF_MT_AAC_PAYLOAD_TYPE 1)"}


def main(argv):
    artifact = pathlib.Path(argv[0])
    manifest = json.loads((artifact / "manifest.json").read_text(encoding="utf-8-sig"))
    environment = manifest["environment"]
    for entry in manifest["files"]:
        data = (artifact / entry["file"]).read_bytes()
        if len(data) != entry["bytes"] or hashlib.sha256(data).hexdigest() != entry["sha256"]:
            sys.exit(f"{entry['file']}: not the bytes the manifest records")
        target = OUT / entry["file"]
        if target.exists() and target.read_bytes() != data and "--force" not in argv:
            print(f"{entry['file']}: exists with other bytes, left alone")
            continue
        target.write_bytes(data)
        settings = {"route": ROUTES[entry["route"]], "profileLevelIndication": entry["profileLevelIndication"], "sampleRate": entry["sampleRate"], "channels": entry["channels"],
                    "bytesPerSecondOfTheOfferedType": entry["kbps"] * 125, "variableBitrateSwitch": entry["variableBitrateSwitch"]}
        if entry["variableBitrateSwitch"]:
            settings["variableBitrateSwitchSource"] = ("ICodecAPI property e836bb98-fca3-44b6-9a39-24786be41be1, not documented by Microsoft, as published in aacmfenc 1.0.0 (MIT license, "
                                                       "posted on Hydrogenaudio)")
        provenance = {
            "description": "A file of Windows' AAC encoder, written by the windows-aac-fixtures workflow with scripts/fixtures/windows/AacFixtures.",
            "encoder": {"tool": "Microsoft AAC Audio Encoder (mfAACEnc.dll)", "version": environment["mfAACEnc"], "settings": settings},
            "runner": {"image": environment["image"], "imageVersion": environment["imageVersion"], "windowsBuild": environment["build"]},
            "input": {"signal": f"make_signals.py of the tool: 0.4 s tones, 0.4 s clicks, 0.2 s silence, 0.4 s noise (wma_signals.py), 16-bit, {entry['channels']} channels", "sha256": entry["signalSha256"]},
            "file": {"bytes": entry["bytes"], "sha256": entry["sha256"]},
            "reproducible": False,
        }
        (OUT / (entry["name"] + ".provenance.json")).write_text(json.dumps(provenance, indent=1) + "\n", encoding="utf-8")
        print(f"{entry['file']}: {len(data)} bytes")


if __name__ == "__main__":
    main(sys.argv[1:])
