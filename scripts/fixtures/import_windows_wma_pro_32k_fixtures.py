#!/usr/bin/env python3
"""Takes the 32 kbit/s fixtures of WMA Professional into tests/fixtures/asf from the encodes of the windows-wma-pro-32k.yml runs 51319813073 and, for vdrums, 51370660069 (artifact windows-wma-pro-32k).

    python3 scripts/fixtures/import_windows_wma_pro_32k_fixtures.py <folder with the run's .wma files>

Each fixture is the start of one encode: its header objects, the first data packets byte for byte, and the File Properties and Data objects' sizes, packet counts and durations
rewritten for that many packets. An index object after the data, where there is one, is left out. make_external_asf_fixtures.py --manifests-only then writes the manifests.
Standard library only.
"""

import hashlib
import json
import pathlib
import struct
import sys

from import_windows_wma_fixtures import stream_format

OUT = pathlib.Path(__file__).resolve().parents[2] / "tests" / "fixtures" / "asf"
RUN = 51319813073
# Of another run than the rest.
RUNS = {"vdrums": 51370660069}
RUNNER = {"image_os": "windows-2025-vs2026", "image_version": "20261213.340.1", "windows": "Microsoft Windows Server 2025", "windows_version": "10.0.26100", "architecture": "AMD64"}
FILE_PROPERTIES = bytes.fromhex("a1dcab8c47a9cf118ee400c00c205365")
DATA = bytes.fromhex("3626b2758e66cf11a6d900aa0062ce6c")
# name: (source file, signal, packets kept, what the start of the encode reaches)
FILES = {
    "mbands": ("pro-2ch-32000-16-mbands-32k.wma", "tones in separate bands", 6,
               "superframe headers, stereo parameters, tiles of 128 lines, the upper band, and coding-domain copies, copies with noise, noise bands and both other exponents"),
    "iclicks": ("pro-2ch-32000-16-iclicks-32k.wma", "clicks", 12, "coding-domain bands at a level of 2 dB or less, silent stretches and short tiles"),
    "sangle": ("pro-2ch-32000-16-sangle-32k.wma", "a tone whose channels change their phase", 10, "stereo parameters that change phase and correlation from frame to frame"),
    "vdrums": ("pro-2ch-32000-16-vdrums-32k.wma", "drum hits", 4, "a second packet that ends with a whole frame, so that nothing in a file cut there shows the loss"),
}


def trim(data, packets):
    properties = data.index(FILE_PROPERTIES)
    start = data.index(DATA)
    size = struct.unpack_from("<I", data, properties + 92)[0]
    total = struct.unpack_from("<Q", data, properties + 56)[0]
    play, send, preroll = struct.unpack_from("<QQQ", data, properties + 64)
    body = bytearray(data[: start + 50 + packets * size])
    ahead = preroll * 10000
    struct.pack_into("<Q", body, properties + 40, len(body))
    struct.pack_into("<Q", body, properties + 56, packets)
    struct.pack_into("<Q", body, properties + 64, ahead + (play - ahead) * packets // total)
    struct.pack_into("<Q", body, properties + 72, send * packets // total)
    struct.pack_into("<Q", body, start + 16, 50 + packets * size)
    struct.pack_into("<Q", body, start + 40, packets)
    return bytes(body), total


def main():
    if len(sys.argv) != 2:
        raise SystemExit(__doc__)
    folder = pathlib.Path(sys.argv[1])
    for name, (source, signal, packets, reaches) in FILES.items():
        original = (folder / source).read_bytes()
        data, total = trim(original, packets)
        target = OUT / f"external-windows-wma10pro-cbr-32k-{name}"
        target.with_name(target.name + ".wma").write_bytes(data)
        provenance = {
            "description": f"The first {packets} of {total} packets of a Windows Media Audio 10 Professional encode at 32 kbit/s (32 kHz, stereo, 16 bits) of {signal}: {reaches}.",
            "source": {"file": source, "sha256": hashlib.sha256(original).hexdigest(), "packets": total},
            "encoder": {"tool": "Media Foundation's Sink Writer with Microsoft's WMA encoder (wmadmoe.dll), the properties set through the encoder's IPropertyStore",
                        "path": "media-foundation-sink-writer", "mode": "cbr"},
            "derivation": "header objects and the first packets byte for byte; sizes, packet counts and durations rewritten",
            "input": {"signal": signal, "channels": 2, "rate": 32000, "bits": 16, "generator": "wma_pro_32k_signals.py"},
            "actual": dict(zip(("format_tag", "channels", "rate", "bytes_per_second", "bits"), stream_format(data))),
            "run": RUNS.get(name, RUN),
            "runner": RUNNER,
            "bytes": len(data),
            "sha256": hashlib.sha256(data).hexdigest(),
            "reproducible": False,
        }
        target.with_name(target.name + ".provenance.json").write_text(json.dumps(provenance, indent=1) + "\n", encoding="utf-8")
        print(f"{target.name}: {len(data)} bytes")
    return 0


if __name__ == "__main__":
    sys.exit(main())
