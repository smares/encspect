#!/usr/bin/env python3
"""Takes the files of the windows-wma-encoder-matrix.yml artifacts (plan `fixtures`) into tests/fixtures/asf.

    python3 scripts/fixtures/import_windows_wma_encoder_fixtures.py <artifact folder>... [--force] [--allow-large]

Each folder is an unpacked artifact (`wma/<file>.wma`, `records/<file>.wma.json`, `environment-<codec>.json`). For each file that encoded (status ok) it writes next to the other ASF fixtures:

- external-windows-<name>.wma, the file as Media Foundation's Sink Writer wrote it, byte for byte (the File Properties object's file ID and creation date change with every run, so the file is
  committed once and checked by its content, never regenerated). The name comes from the file's own header: codec, channels, rate, bits or bitrate, then the setting (`complexity100`, `latency-enc100`).
- external-windows-<name>.provenance.json: the encoder (Microsoft's WMA encoder in the Sink Writer's ASF sink), the properties set and the route, the PCM (the arguments of wma_signals.py and the SHA-256
  of its WAV), what the encoder read back, the runner, the library versions and the file's SHA-256.

make_external_asf_fixtures.py --manifests-only then writes the manifests. Files over 600 KB are refused unless --allow-large is given. Standard library only.
"""

import hashlib
import json
import pathlib
import shutil
import struct
import sys

ROOT = pathlib.Path(__file__).resolve().parent
OUT = ROOT.parents[1] / "tests" / "fixtures" / "asf"
LARGE = 600_000
AUDIO_GUID = bytes.fromhex("409e69f84d5bcf11a8fd00805f5c442b")
CODECS = {0x0161: "wma92", 0x0162: "wma10pro", 0x0163: "wma92lossless"}
NAMES = {0x0161: "Windows Media Audio 9.2 Standard", 0x0162: "Windows Media Audio 10 Professional", 0x0163: "Windows Media Audio 9.2 Lossless"}
TOOL = "Media Foundation's Sink Writer with Microsoft's WMA encoder (wmadmoe.dll), the properties set through the encoder's IPropertyStore"
LAYOUT = {1: "mono", 2: "stereo", 6: "5.1"}


def stream_format(data):
    at = data.find(AUDIO_GUID)
    if at < 0 or len(data) < at + 70:
        raise SystemExit("no audio stream in the file")
    tag, channels, rate, average, _, bits = struct.unpack_from("<HHIIHH", data, at + 54)
    return tag, channels, rate, average, bits


def fixture_name(record, data):
    tag, channels, rate, average, bits = stream_format(data)
    layout = LAYOUT.get(channels, f"{channels}ch")
    if tag == 0x0163:
        base = f"{CODECS[tag]}-{layout}-{round(rate / 1000)}k-{bits}"
    else:
        base = f"{CODECS[tag]}-cbr-{layout}-{round(rate / 1000)}k-{round(average * 8 / 1000)}"
    return f"{base}-{record['job']}", {"format_tag": tag, "channels": channels, "rate": rate, "bytes_per_second": average, "bits": bits}


def describe(record, actual):
    props = ", ".join(f"{p['name']} {str(p['value']).lower()}" for p in record["props"] if not p.get("base"))
    base = [p for p in record["props"] if p.get("base")]
    text = f"Encoded by Media Foundation's Sink Writer with Microsoft's WMA encoder as {NAMES[actual['format_tag']]} with {props}."
    if base:
        text += " Variable bitrate at quality 100, as the encoder lists its Lossless mode only so."
    else:
        text += f" Constant bitrate, {round(actual['bytes_per_second'] * 8 / 1000)} kbit/s as the header states."
    return text


def main():
    folders = [pathlib.Path(a) for a in sys.argv[1:] if not a.startswith("--")]
    if not folders:
        raise SystemExit(__doc__)
    force, allow_large = "--force" in sys.argv, "--allow-large" in sys.argv
    imported = 0
    for folder in folders:
        environment = {}
        for path in folder.glob("environment-*.json"):
            environment = json.loads(path.read_text(encoding="utf-8-sig"))
        for path in sorted((folder / "records").glob("*.json")):
            record = json.loads(path.read_text(encoding="utf-8"))
            if record.get("status") != "ok":
                print(f"{record['file']}: skipped, {record.get('status')}")
                continue
            if any(h["hr"] != "0x00000000" for key in ("configSetProps", "serviceSetProps") for h in record.get(key, [])):
                print(f"{record['file']}: skipped, a property was refused")
                continue
            source = folder / "wma" / record["file"]
            data = source.read_bytes()
            name, actual = fixture_name(record, data)
            if len(data) > LARGE and not allow_large:
                print(f"{name}: skipped, {len(data)} bytes is over {LARGE}; pass --allow-large")
                continue
            target = OUT / f"external-windows-{name}.wma"
            if target.exists() and target.read_bytes() != data and not force:
                print(f"{name}: skipped, {target.name} exists with other bytes; pass --force")
                continue
            shutil.copyfile(source, target)
            after = record.get("after") or {}
            readback = {k: v.get("value") for k, v in after.items() if isinstance(v, dict) and v.get("hr") == "0x00000000" and k in {p["name"] for p in record["props"]} | {"DECODERCOMPLEXITYPROFILE"}}
            provenance = {
                "description": describe(record, actual),
                "encoder": {
                    "tool": TOOL,
                    "path": "media-foundation-sink-writer",
                    "codec": NAMES[actual["format_tag"]],
                    "mode": "vbr" if any(p.get("base") for p in record["props"]) else "cbr",
                    "format_tag": f"0x{actual['format_tag']:04X}",
                    "route": record["route"],
                    "properties": record["props"],
                    "properties_read_back_after_the_encode": readback,
                    "output_format": record.get("outputFormat"),
                },
                "input": {
                    "signal": record["signal"], "channels": record["channels"], "rate": record["sampleRate"], "bits": record["bits"],
                    "seconds": record["pcmBytes"] / (record["channels"] * record["bits"] // 8) / record["sampleRate"],
                    "generator": "wma_signals.py", "wav_sha256": record.get("wavSha256") or record.get("pcmSha256"),
                },
                "runner": {"environment": environment},
                "requested_name": record["file"],
                "actual": actual,
                "bytes": len(data),
                "sha256": hashlib.sha256(data).hexdigest(),
                "reproducible": False,
                "note": "The File Properties object's file ID and creation date change with every run; the file is committed as written.",
            }
            (OUT / f"external-windows-{name}.provenance.json").write_text(json.dumps(provenance, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
            print(f"{name}: {len(data)} bytes")
            imported += 1
    print(f"{imported} fixtures imported into {OUT}.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
