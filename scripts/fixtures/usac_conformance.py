#!/usr/bin/env python3
"""The ISO/IEC 23003-3:2019 conformance sequences (ISO's maintenance portal, one ZIP of 3.48 GB with 906 streams and 892 reference waveforms) by member: the subset
tests/conformance/usac-conformance.json pins (docs/design/usac.md, "Downloaded, never committed"), fetched one member at a time by byte range, so that nothing but the member
is read; a stream is kept only in the download cache (ENCSPECT_DOWNLOAD_CACHE), by its SHA-256. ISO's licence for the portal's electronic inserts allows their use for the purposes of the standard, unchanged; the files are never committed.

    usac_conformance.py list                       the subset the rules below choose from the ZIP's member list, with the sizes
    usac_conformance.py manifest                   fetches each stream of the subset, once, and writes tests/conformance/usac-conformance.json (pins by SHA-256)
    usac_conformance.py structure [--cli PATH] [--only PREFIX] [--seconds N] [--record]
                                                   fetches each pinned stream, checks its SHA-256, analyzes it with the encspect CLI and checks the findings against the
                                                   manifest (none, or the ones it lists); the stream is deleted before the next is fetched

The subset (decision 10 of the design): the FD core (Fd_) one stream per test case, the 48 kHz stream where the case has one; the LPD core (Lpd_), the combined core (Cct_),
eSBR (eSbr_) and the extensions (Ext_) all of them; MPEG Surround 2-1-2 (Mps_) one stream per test condition (the channel configuration, frame size and the tool's name with its numbers
left out). The references of the comparison (referencesWav/<stream>.wav, 24 bits) are pinned by the CRC-32 the ZIP's directory states, and are read by the decoder's cross-check.
"""
import argparse
import collections
import hashlib
import http.client
import json
import pathlib
import re
import struct
import subprocess
import sys
import tempfile
import time
import urllib.request
import zlib

HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))

import downloads  # noqa: E402

ROOT = HERE.parents[1]
MANIFEST = ROOT / "tests" / "conformance" / "usac-conformance.json"
URL = "https://standards.iso.org/iso-iec/23003/-3/ed-2/en/ISO_IEC_23003-3_2019(E)_Conformance_Sequences.zip"
SUFFIX = re.compile(r"_0x[0-9a-f]{2}\.mp4$")
TOOLS = ("Fd", "Lpd", "Cct", "eSbr", "Mps", "Ext")


def request(first, last, retries=4, url=URL):
    for attempt in range(retries):
        try:
            req = urllib.request.Request(url, headers={"Range": f"bytes={first}-{last}"})
            with urllib.request.urlopen(req, timeout=180) as response:
                return response.read()
        except (OSError, http.client.HTTPException):
            if attempt == retries - 1:
                raise
            time.sleep(2 * (attempt + 1))


def length(url=URL, retries=4):
    for attempt in range(retries):
        try:
            req = urllib.request.Request(url, method="HEAD")
            with urllib.request.urlopen(req, timeout=60) as response:
                return int(response.headers["Content-Length"])
        except (OSError, http.client.HTTPException):
            if attempt == retries - 1:
                raise
            time.sleep(2 * (attempt + 1))


def members(url=URL):
    """Name -> (compressed size, size, method, offset of the local header, CRC-32) from the ZIP's central directory (read by range, 215 KB)."""
    size = length(url)
    tail = request(size - 70000, size - 1, url=url)
    end = tail.rfind(b"PK\x05\x06")
    entries, directory_size, directory_offset = struct.unpack("<HII", tail[end + 10:end + 20][0:2] + tail[end + 12:end + 20])
    # ZIP64 (APPNOTE 4.3.14), for an archive past 4 GB: its own end record has the real figures, and an entry's extra field 1 the sizes and offset that do not fit 32 bits.
    if directory_offset == 0xFFFFFFFF:
        _, _, _, _, _, _, entries, directory_size, directory_offset = struct.unpack("<QHHIIQQQQ", tail[tail.rfind(b"PK\x06\x06") + 4:][:52])
    directory = request(directory_offset, directory_offset + directory_size - 1, url=url)
    found = {}
    at = 0
    while at < len(directory):
        (_, _, _, method, _, _, crc, compressed, plain, name_length, extra_length, comment_length, _, _, _, offset) = struct.unpack("<HHHHHHIIIHHHHHII", directory[at + 4:at + 46])
        name = directory[at + 46:at + 46 + name_length].decode("utf-8", "replace")
        extra = directory[at + 46 + name_length:at + 46 + name_length + extra_length]
        position = 0
        while position + 4 <= len(extra):
            tag, size_of_field = struct.unpack("<HH", extra[position:position + 4])
            if tag == 1:
                values = iter(struct.unpack(f"<{size_of_field // 8}Q", extra[position + 4:position + 4 + size_of_field // 8 * 8]))
                plain = next(values) if plain == 0xFFFFFFFF else plain
                compressed = next(values) if compressed == 0xFFFFFFFF else compressed
                offset = next(values) if offset == 0xFFFFFFFF else offset
            position += 4 + size_of_field
        found[name] = (compressed, plain, method, offset, crc)
        at += 46 + name_length + extra_length + comment_length
    assert len(found) == entries
    return found


def subset(found):
    """The stream names of the subset, in order."""
    streams = sorted(n.split("/", 1)[1] for n in found if n.startswith("compressedMp4/") and n.endswith(".mp4"))
    groups = collections.defaultdict(list)
    for name in streams:
        parts = SUFFIX.sub("", name).split("_")
        tool = parts[0]
        if tool in ("Lpd", "Cct", "eSbr", "Ext"):
            key = (name,)
        elif tool == "Fd":
            key = (SUFFIX.sub("", name),)
        elif tool == "Mps":
            key = (parts[1], parts[2], parts[3]) + tuple(re.sub(r"\d+", "N", p) for p in parts[4:])
        else:
            continue
        groups[(tool,) + key].append(name)
    return [sorted(names, key=lambda n: (0 if "_0x03" in n else 1, n))[0] for _, names in sorted(groups.items())]


def fetch(found, member, url=URL):
    """The bytes of a member, by range: its local header, then its deflated data, checked against the directory's CRC-32."""
    compressed, plain, method, offset, crc = found[member]
    header = request(offset, offset + 29, url=url)
    name_length, extra_length = struct.unpack("<HH", header[26:30])
    start = offset + 30 + name_length + extra_length
    data = request(start, start + compressed - 1, url=url) if compressed else b""
    if method == 8:
        data = zlib.decompressobj(-15).decompress(data)
    assert method in (0, 8) and len(data) == plain and zlib.crc32(data) == crc, member
    return data


def list_command(found):
    names = subset(found)
    total = collections.Counter()
    for name in names:
        total[name.split("_")[0]] += found["compressedMp4/" + name][1]
    for tool in TOOLS:
        count = sum(1 for n in names if n.split("_")[0] == tool)
        print(f"{tool:5} {count:4} streams {total[tool] / 1e6:7.1f} MB")
    print(f"total {len(names):4} streams {sum(total.values()) / 1e6:7.1f} MB")
    return names


def manifest_command(found):
    entries = []
    for name in subset(found):
        data = fetch(found, "compressedMp4/" + name)
        reference = "referencesWav/" + SUFFIX.sub(lambda m: m.group(0)[:-4] + ".wav", name)
        entry = {"file": name, "member": "compressedMp4/" + name, "size": len(data), "sha256": hashlib.sha256(data).hexdigest()}
        if reference in found:
            entry["reference"] = {"member": reference, "size": found[reference][1], "crc32": f"{found[reference][4]:08x}"}
        entries.append(entry)
        print(name, len(data))
    document = {
        "description": "The subset of the ISO/IEC 23003-3:2019 conformance sequences that the structure check and the decoders' comparisons use (usac_conformance.py states the rules): one MP4 stream of each case, fetched "
                       "by byte range from one member of the portal's ZIP, pinned by SHA-256, never committed. Each reference waveform (24-bit WAV) is pinned by the CRC-32 the ZIP's directory gives. "
                       "A stream whose analysis has findings lists them under \"findings\" (code and a part of the message); a stream with none is read to the end of every access unit.",
        "source": URL,
        "streams": entries,
    }
    MANIFEST.write_text(json.dumps(document, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")


# The part of each finding's message that the manifest lists.
FRAGMENTS = {
    "aac.usac-extension-past-end": "holds a payload longer than the bytes left in its access unit",
    "aac.usac-dependent-without-context": "is not independent but follows no unit that gives it",
    "aac.usac-lpd-mode-reserved": "has a reserved lpd_mode",
    # The Ex streams of 2019 fill an extension of type 15, then reserved, with arbitrary bytes; ISO/IEC 23003-3:2020/Amd 2:2026 made the type authentication data.
    "aac.auth-reserved-value": "a value the specification reserves",
    "aac.auth-signature-without-config": "whose configuration was not read before it",
    "aac.auth-trailing": "after its last entry",
    "aac.auth-unreadable": "ends inside an entry",
}


def stream_bytes(found, entry, url=URL):
    """A stream of the manifest, checked against its SHA-256: from the download cache (ENCSPECT_DOWNLOAD_CACHE, which CI keeps between runs by the manifest's hash) or, where it is not
    there, by range from ISO's ZIP, whose directory is read at the first stream that needs it (found is a list that holds it once read). A stream fetched is kept in the cache."""
    cached = downloads.cached(entry["sha256"])
    if cached is not None:
        return cached.read_bytes()
    if not found:
        found.append(members(url))
    data = fetch(found[0], entry["member"], url)
    if hashlib.sha256(data).hexdigest() == entry["sha256"]:
        with tempfile.TemporaryDirectory() as directory:
            path = pathlib.Path(directory) / "stream"
            path.write_bytes(data)
            downloads.remember(path, entry["sha256"])
    return data


def verified_bytes(found, entry):
    """stream_bytes, stopping where what was fetched is not the manifest's stream."""
    data = stream_bytes(found, entry)
    if hashlib.sha256(data).hexdigest() != entry["sha256"]:
        raise SystemExit(f"{entry['file']}: SHA-256 differs from the manifest's")
    return data


def structure_command(found, cli, only, seconds, record=False):
    document = json.loads(MANIFEST.read_text(encoding="utf-8"))
    started = time.monotonic()
    problems = []
    checked = 0
    for entry in document["streams"]:
        if only and not entry["file"].startswith(tuple(only.split(","))):
            continue
        if seconds and time.monotonic() - started > seconds:
            print("time is up: the rest is not checked")
            break
        data = stream_bytes(found, entry)
        if hashlib.sha256(data).hexdigest() != entry["sha256"]:
            problems.append(f"{entry['file']}: SHA-256 differs from the manifest")
            continue
        with tempfile.TemporaryDirectory() as directory:
            path = pathlib.Path(directory) / entry["file"]
            path.write_bytes(data)
            done = subprocess.run([cli, "--json", str(path)], capture_output=True, text=True)
            report = json.loads(done.stdout)
            report = report[0] if isinstance(report, list) else report
        got = sorted((f["code"], f["message"]) for f in report.get("findings", []))
        if record:
            entry["findings"] = [[c, FRAGMENTS[c]] for c in sorted({c for c, _ in got})] if got else []
            if not entry["findings"]:
                entry.pop("findings")
        want = entry.get("findings", [])
        unexpected = [c for c, m in got if not any(c == w[0] and w[1] in m for w in want)]
        missing = [w for w in want if not any(c == w[0] and w[1] in m for c, m in got)]
        if unexpected or missing:
            problems.append(f"{entry['file']}: unexpected {unexpected}, missing {missing}")
        checked += 1
        print(f"{entry['file']}: {'ok' if not (unexpected or missing) else 'differs'}")
    if record:
        MANIFEST.write_text(json.dumps(document, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
    print(f"{checked} streams checked, {len(problems)} problems")
    for line in problems:
        print(line)
    return 1 if problems else 0


def main():
    parser = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    parser.add_argument("command", choices=["list", "manifest", "structure"])
    parser.add_argument("--cli", default=str(ROOT / "src/Encspect.Cli/bin/Release/net11.0/encspect"))
    parser.add_argument("--only", default="")
    parser.add_argument("--seconds", type=float, default=0)
    parser.add_argument("--record", action="store_true", help="write the findings the analysis gives into the manifest (for a stream whose findings are explained)")
    args = parser.parse_args()
    if args.command == "list":
        list_command(members())
    elif args.command == "manifest":
        manifest_command(members())
    else:
        sys.exit(structure_command([], args.cli, args.only, args.seconds, args.record))


if __name__ == "__main__":
    main()
