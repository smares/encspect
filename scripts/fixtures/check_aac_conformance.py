#!/usr/bin/env python3
"""Holds the analyzer's AAC Main and AAC LTP output to the ISO/IEC 14496-26 reference waveforms of tests/conformance/aac-conformance.json
(docs/design/aac-main-ltp-er.md, "The cross-checks"; docs/development.md, "AAC Main, LTP and ER conformance").

The streams and their reference waveforms (24-bit WAV, one file for each channel where the reference is several) are downloaded into a cache directory and checked
against their SHA-256; the address list is ISO's publicly available standards site, then the private repository's copy. PcmDump (tests/Encspect.PcmDump) writes what the
decoder delivers, and compare_pcm.py compares it by position with the reference read as floats, within the bound of the float cross-checks: per channel the RMS of the
difference at most 2^-15 / sqrt(12) of full scale and its largest magnitude at most 2^-14 (docs/design/lossy-decoders.md, "The PCM cross-checks").

The manifest's "structure" streams (ISO's second edition's ELD v2 streams, which its portal holds only inside one ZIP) are fetched one member at a time by byte range and
analyzed with the encspect CLI: each must be ER AAC ELD with MPEG Surround, give exactly the AAC findings the manifest lists and the figures it pins (access units, frames read, one for
each unit, parameter bands and sets, and no payload that leaves a byte or a set bit after its frame). Their decoded PCM (PcmDump) is compared with their references of 16 bits, within
2 LSB and an RMS of 1 LSB; `er_eld_ldmps_ldqmf_2`, whose SBR sinusoids have another phase than the reference's, by its band energies. They are kept in the download cache; the private
repository holds no copy.

    python3 scripts/fixtures/check_aac_conformance.py [--pcmdump CMD] [--cli PATH] [cache directory]

Exit status 0 where every stream is within the bound, 1 where one is not or one cannot be fetched.
"""

import array
import hashlib
import http.client
import json
import pathlib
import shlex
import struct
import subprocess
import sys
import tempfile
import urllib.parse
import zlib

import downloads
import usac_conformance

HERE = pathlib.Path(__file__).resolve().parent
ROOT = HERE.parents[1]
MANIFEST = ROOT / "tests" / "conformance" / "aac-conformance.json"
STRUCTURE_ZIP = "https://standards.iso.org/iso-iec/14496/-26/ed-2/en/compressedMp4.zip"
REFERENCE_ZIP = "https://standards.iso.org/iso-iec/14496/-26/ed-2/en/referencesWav.zip"
DEFAULT_CLI = str(ROOT / "src" / "Encspect.Cli" / "bin" / "Release" / "net10.0" / "encspect")
DEFAULT_PCMDUMP = "dotnet " + str(ROOT / "tests" / "Encspect.PcmDump" / "bin" / "Release" / "net10.0" / "Encspect.PcmDump.dll")


def addresses(entry):
    return [entry["url"], downloads.private(urllib.parse.quote(entry["private"]))]


def wav_samples(path):
    """The samples of a mono or multichannel PCM WAV file as floats at full scale 1.0, and its channel count (16 or 24 bits)."""
    data = path.read_bytes()
    position = 12
    channels = bits = 0
    while position + 8 <= len(data):
        tag, size = data[position:position + 4], struct.unpack("<I", data[position + 4:position + 8])[0]
        if tag == b"fmt ":
            channels, bits = struct.unpack("<H", data[position + 10:position + 12])[0], struct.unpack("<H", data[position + 22:position + 24])[0]
        if tag == b"data":
            body = data[position + 8:position + 8 + size]
            break
        position += 8 + size + (size & 1)
    else:
        raise SystemExit(f"{path}: no data chunk")
    width = bits // 8
    count = len(body) // width
    out = array.array("f", [0.0]) * count
    scale = 1.0 / (1 << (bits - 1))
    for i in range(count):
        out[i] = int.from_bytes(body[i * width:(i + 1) * width], "little", signed=True) * scale
    return out, channels


def reference_floats(files):
    """The reference as interleaved floats: the one file's samples, or the files of the channels interleaved in the order the manifest lists them."""
    channels = [wav_samples(f) for f in files]
    if len(channels) == 1:
        return channels[0][0], channels[0][1]
    length = min(len(c[0]) for c in channels)
    out = array.array("f", [0.0]) * (length * len(channels))
    for c, (samples, _) in enumerate(channels):
        out[c::len(channels)] = samples[:length]
    return out, len(channels)


def figures(report):
    """What the analyzer read of an ELD v2 stream: its access units and the low-delay MPEG Surround frames read in them, the parameter bands and sets, and the payloads that leave a
    whole byte or a set bit after their frame."""
    nodes = []

    def walk(node):
        if isinstance(node, dict):
            if "name" in node:
                nodes.append(node)
            for value in node.values():
                walk(value)
        elif isinstance(node, list):
            for value in node:
                walk(value)

    walk(report)

    def count(value):
        return int(str(value).split()[0].replace(",", ""))

    named = {}
    for node in nodes:
        named.setdefault(node["name"], []).append(node)
    sets = next((n for n in named.get("MPEG Surround Parameter Sets", []) if n.get("children")), {})
    return {
        "access_units": len(named.get("Access Unit", [])),
        "frames": next((count(n["value"]) for n in named.get("MPEG Surround", []) if "value" in n), 0),
        "bands": next((n["value"] for n in named.get("Frequency Resolution", [])), None),
        "parameter_sets": {c["name"]: count(c["value"]) for c in sets.get("children", [])},
        "bits_after_frame": len(named.get("Bits After Frame", [])),
    }


def compare_reference(entry, path, found, pcmdump):
    """Decodes a stream with PcmDump and compares it with its reference waveform (16 bits, so within 2 LSB and an RMS of 1; the band energies where the manifest says so, for the
    stream whose SBR sinusoids may have another phase, ISO/IEC 14496-26 7.26.2.3). Returns whether it holds, and the figures."""
    reference = entry["reference"]
    data = usac_conformance.stream_bytes(found, reference, REFERENCE_ZIP)
    if hashlib.sha256(data).hexdigest() != reference["sha256"]:
        return False, "the reference does not have the pinned SHA-256"
    with tempfile.TemporaryDirectory() as temporary:
        dump = pathlib.Path(temporary)
        result = subprocess.run([*shlex.split(pcmdump), str(dump), str(path)], capture_output=True, text=True)
        if result.returncode != 0:
            return False, f"PcmDump exits {result.returncode}: {result.stderr[-300:]}"
        position = 12
        while data[position:position + 4] != b"data":
            position += 8 + struct.unpack("<I", data[position + 4:position + 8])[0]
        raw = dump / "reference.s16"
        raw.write_bytes(data[position + 8:position + 8 + struct.unpack("<I", data[position + 4:position + 8])[0]])
        command = [sys.executable, str(HERE / "compare_pcm.py"), str(next(dump.glob("*.pcm.json"))), "--reference", str(raw), "--reference-format", "int16", "--reference-channels", "2", "--json"]
        command += reference.get("compare", [])
        outcome = subprocess.run(command, capture_output=True, text=True)
        if outcome.returncode == 2:
            return False, outcome.stderr.strip()
        figures = json.loads(outcome.stdout)
        text = "band energies compared" if "--no-sample-bounds" in command else f"largest {max(c['max'] for c in figures['channels']):.3f} LSB"
        return outcome.returncode == 0, f"{text} over {figures['compared']} positions"


def check_structure(entries, cli, cache, pcmdump):
    """Fetches each stream (from the download cache, else out of ISO's ZIP by byte range), checks its SHA-256, the analyzer's findings and the figures the manifest pins, and compares
    its decoded PCM with the reference where the manifest names one. Returns how many failed."""
    failed = 0
    found_members = []
    found_references = []
    unreachable = False
    for entry in entries:
        path = cache / entry["file"]
        # A ZIP whose directory could not be read is not asked again for the next stream; the cached streams are still checked.
        if unreachable and downloads.cached(entry["sha256"]) is None:
            failed += 1
            print(f"FAIL {entry['file']}: not fetched, {STRUCTURE_ZIP} did not answer")
            continue
        try:
            data = usac_conformance.stream_bytes(found_members, entry, STRUCTURE_ZIP)
        except (OSError, http.client.HTTPException, AssertionError, KeyError, struct.error, zlib.error) as error:
            unreachable = not found_members
            failed += 1
            print(f"FAIL {entry['file']}: cannot be fetched from {STRUCTURE_ZIP} ({type(error).__name__}: {error})")
            continue
        if hashlib.sha256(data).hexdigest() != entry["sha256"]:
            failed += 1
            print(f"FAIL {entry['file']}: the ZIP's member does not have the pinned SHA-256")
            continue
        path.write_bytes(data)
        result = subprocess.run([*shlex.split(cli), "--json", str(path)], capture_output=True, text=True)
        report = json.loads(result.stdout)[0] if result.stdout else {}
        codecs = [s.get("codec", "") for s in report.get("streams", [])]
        found = sorted({f["code"] for f in report.get("findings", []) if f["code"].startswith(("aac.", "parse.", "decode."))})
        read = figures(report)
        if not any("MPEG Surround" in c for c in codecs) or found != entry["findings"] or read != entry["figures"] or read["frames"] != read["access_units"]:
            failed += 1
            print(f"FAIL {entry['file']}: codecs {codecs}, findings {found} (expected {entry['findings']}), figures {read} (expected {entry['figures']})")
            continue
        holds, text = (True, "not compared") if "reference" not in entry else compare_reference(entry, path, found_references, pcmdump)
        if not holds:
            failed += 1
            print(f"FAIL {entry['file']}: {text}")
        else:
            print(f"ok   {entry['file']}: {read['frames']} frames, {text}")
    print(f"{len(entries)} structure streams, {failed} failed")
    return failed


def main(argv):
    arguments = list(argv)
    pcmdump = DEFAULT_PCMDUMP
    cli = DEFAULT_CLI
    while arguments[:1] in (["--pcmdump"], ["--cli"]):
        if arguments[0] == "--pcmdump":
            pcmdump = arguments[1]
        else:
            cli = arguments[1]
        arguments = arguments[2:]
    cache = pathlib.Path(arguments[0] if arguments else ROOT / ".cache" / "aac-conformance")
    cache.mkdir(parents=True, exist_ok=True)
    manifest = json.loads(MANIFEST.read_text(encoding="utf-8"))
    failed = 0
    with tempfile.TemporaryDirectory() as temporary:
        for entry in manifest["samples"]:
            name = entry["file"]
            try:
                downloads.fetch(addresses(entry), entry["sha256"], cache / name)
                for reference in entry["references"]:
                    downloads.fetch(addresses(reference), reference["sha256"], cache / reference["file"])
            except SystemExit as error:
                failed += 1
                print(f"FAIL {name}: {error}")
                continue
            dump = pathlib.Path(temporary) / name
            dump.mkdir()
            result = subprocess.run([*shlex.split(pcmdump), str(dump), str(cache / name)], capture_output=True, text=True)
            if result.returncode != 0:
                failed += 1
                print(f"FAIL {name}: PcmDump exits {result.returncode}: {result.stderr[-300:]}")
                continue
            if not entry["references"]:
                # No reference waveform in the public set (the low-delay SBR streams): the stream must decode to the samples its configuration gives.
                described = json.loads(next(dump.glob("*.pcm.json")).read_text(encoding="utf-8"))["streams"][0]
                print(f"ok   {name}: decoded, no reference waveform ({described.get('samples', '?')} samples)")
                continue
            reference, channels = reference_floats([cache / r["file"] for r in entry["references"]])
            raw = dump / "reference.f32"
            raw.write_bytes(reference.tobytes())
            description = next(dump.glob("*.pcm.json"))
            outcome = subprocess.run([sys.executable, str(HERE / "compare_pcm.py"), str(description), "--reference", str(raw), "--reference-format", "float32", "--reference-channels", str(channels),
                                      "--json"], capture_output=True, text=True)
            if outcome.returncode == 2:
                failed += 1
                print(f"FAIL {name}: {outcome.stderr.strip()}")
                continue
            figures = json.loads(outcome.stdout)
            worst = max(figures["channels"], key=lambda c: c["max"])
            lsb = 32768.0
            text = f"RMS {max(c['rms'] for c in figures['channels']) * lsb:.4f} and largest {worst['max'] * lsb:.3f} LSB of 16 bits over {figures['compared']} positions"
            if outcome.returncode != 0:
                failed += 1
                print(f"FAIL {name}: outside the bound ({text})")
            else:
                print(f"ok   {name}: {text}")
    print(f"{len(manifest['samples'])} streams, {failed} failed")
    failed += check_structure(manifest.get("structure", []), cli, cache, pcmdump)
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
