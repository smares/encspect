#!/usr/bin/env python3
"""Writes the WMA Voice files that wmfdecode.exe (WmfSyncDecode) decodes on old versions of Windows: the probe streams of every round of
make_voice_probes.py, whose samples by a current Windows are known, and copies of the committed Windows encodes whose decoder settings (the flags in the
codec data) state another value: the postfilter flag, the denoise strength, the tilt correction flag, the DC level.

    make_xp_voice_set.py <folder>
"""

import pathlib
import struct
import subprocess
import sys
import tempfile

HERE = pathlib.Path(__file__).resolve().parent
FIXTURES = HERE.parents[2] / "tests" / "fixtures" / "asf"
WAVE_FORMAT_VOICE = struct.pack("<H", 0x000A)
CODEC_DATA = 46
FLAGS_OFFSET = 18


def flags_position(data):
    """The file offset of the 32-bit flags: WAVEFORMATEX with format tag 0x000A and 46 bytes of codec data, which one place in the header holds."""
    end = min(len(data), 8192)
    places = [p for p in range(end - 64) if data[p:p + 2] == WAVE_FORMAT_VOICE and data[p + 2:p + 4] == b"\x01\x00" and struct.unpack_from("<H", data, p + 16)[0] == CODEC_DATA
              and struct.unpack_from("<I", data, p + 4)[0] in (8000, 11025, 16000, 22050)]
    if len(places) != 1:
        raise SystemExit(f"{len(places)} WAVEFORMATEX structures of WMA Voice found, not one")
    return places[0] + 18 + FLAGS_OFFSET


def variants(flags):
    """The settings to try on one encode, by name: each value of the postfilter flag (bit 0) and of bit 1, whose meaning is not known and which the 8 kHz
    encodes set, with the encode's own other settings and with one of them changed."""
    for low in range(4):
        base = flags & ~3 | low
        name = f"apf{low & 1}-bit1{low >> 1}"
        yield name + (".as-is" if base == flags else ".own"), base
        yield f"{name}.denoise-00", base & ~(15 << 2)
        yield f"{name}.denoise-15", base | 15 << 2
        yield f"{name}.tilt-toggled", base ^ 0x40
        yield f"{name}.dc-08", base & ~(15 << 7) | 8 << 7


def main():
    out = pathlib.Path(sys.argv[1])
    out.mkdir(parents=True, exist_ok=True)
    probes = {}
    for number in range(1, 7):
        with tempfile.TemporaryDirectory() as folder:
            subprocess.run([sys.executable, str(HERE.parent / "make_voice_probes.py"), folder, str(number)], check=True, stdout=subprocess.DEVNULL)
            for path in pathlib.Path(folder).glob("*.asf"):
                data = path.read_bytes()
                if probes.setdefault(path.name, data) != data:
                    raise SystemExit(f"{path.name} differs between two rounds")
    for name, data in probes.items():
        (out / name).write_bytes(data)
    count = 0
    for path in sorted(FIXTURES.glob("external-windows-wmavoice-*.wma")):
        data = path.read_bytes()
        position = flags_position(data)
        flags = struct.unpack_from("<I", data, position)[0]
        for name, value in variants(flags):
            (out / f"{path.stem.removeprefix('external-windows-wmavoice-')}.{name}.wma").write_bytes(data[:position] + struct.pack("<I", value) + data[position + 4:])
            count += 1
        print(f"{path.name}: flags 0x{flags:08X}, postfilter {flags & 1}, denoise {flags >> 2 & 15}, tilt {flags >> 6 & 1}, DC level {flags >> 7 & 15}")
    print(f"{len(probes)} probe streams and {count} copies of encodes written")


if __name__ == "__main__":
    main()
