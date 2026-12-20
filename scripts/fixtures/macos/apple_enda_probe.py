#!/usr/bin/env python3
"""A black-box probe of what Apple's SDK headers and afconvert say about the 'enda' atom (never a check; nothing from it is committed to main).

    apple_enda_probe.py OUT

Writes OUT/headers.txt (matching lines of the SDK headers with 3 lines of context, with their paths and the SDK version) and OUT/enda.json
(afconvert of the committed in24/in32 AIFF-C files with a wave chunk to WAVE, compared with both byte orders of the input's samples; afconvert of
little-endian sources to AIFF-C, with the chunk IDs and the bytes of any wave chunk).
"""
import hashlib
import json
import struct
import subprocess
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
OUT = Path(sys.argv[1])
OUT.mkdir(parents=True, exist_ok=True)
LOG = []


def run(cmd):
    p = subprocess.run(cmd, capture_output=True, text=True, errors="replace")
    rec = {"cmd": " ".join(str(c) for c in cmd), "status": p.returncode, "out": (p.stdout + p.stderr).strip()[:3000]}
    LOG.append(rec)
    return p.stdout.strip()


def chunks(data):
    out = []
    at = 12
    while at + 8 <= len(data):
        cid = data[at:at + 4].decode("latin1")
        size = struct.unpack(">I", data[at + 4:at + 8])[0]
        out.append((cid, at, size))
        at += 8 + size + (size & 1)
    return out


def ssnd(data):
    for cid, at, size in chunks(data):
        if cid == "SSND":
            off = struct.unpack(">I", data[at + 8:at + 12])[0]
            return data[at + 16 + off:at + 8 + size]
    return b""


def wav_data(data):
    at = 12
    while at + 8 <= len(data):
        cid = data[at:at + 4]
        size = struct.unpack("<I", data[at + 4:at + 8])[0]
        if cid == b"data":
            return data[at + 8:at + 8 + size]
        at += 8 + size + (size & 1)
    return b""


def swap(data, width):
    return b"".join(data[i:i + width][::-1] for i in range(0, len(data) - width + 1, width))


def wave_file(width, frames=2000):
    bits = width * 8
    vals = [((i * 7919 + 12345) % (1 << (bits - 1))) - (1 << (bits - 2)) for i in range(frames)]
    body = b"".join((v & ((1 << bits) - 1)).to_bytes(width, "little") for v in vals)
    fmt = struct.pack("<HHIIHH", 1, 1, 44100, 44100 * width, width, bits)
    return b"RIFF" + struct.pack("<I", 36 + len(body)) + b"WAVEfmt " + struct.pack("<I", 16) + fmt + b"data" + struct.pack("<I", len(body)) + body


# 1. The SDK headers.
sdk = run(["xcrun", "--show-sdk-path"])
version = run(["xcrun", "--show-sdk-version"])
lines = [f"sdk: {sdk}", f"sdk version: {version}"]
for framework in ("AudioToolbox", "CoreAudio", "CoreAudioTypes", "CoreMedia", "AudioUnit", "CoreFoundation"):
    for headers in (Path(sdk) / "System/Library/Frameworks" / f"{framework}.framework" / "Headers",):
        if headers.is_dir():
            text = run(["grep", "-rn", "-i", "-B3", "-A3", "-E", r"enda|AudioEndian|EndianAtom", str(headers)])
            lines.append(f"== {framework}: {headers}")
            lines.append(text or "(no match)")
(OUT / "headers.txt").write_text("\n".join(lines) + "\n", encoding="utf-8")

# 2. Apple's reading of a wave chunk's enda atom.
reading = {}
for name, width in (("built-aifc-in24-enda-little", 3), ("built-aifc-in24-enda-big", 3), ("built-aifc-in32-enda-little", 4)):
    src = HERE / "enda" / f"{name}.aifc"
    raw = ssnd(src.read_bytes())
    target = OUT / f"{name}.wav"
    fmt = "LEI24" if width == 3 else "LEI32"
    run(["afconvert", str(src), "-f", "WAVE", "-d", fmt, str(target)])
    run(["afinfo", str(src)])
    got = wav_data(target.read_bytes()) if target.exists() else b""
    reading[name] = {"input_bytes": len(raw), "output_bytes": len(got),
                     "equals_input_as_little_endian": got == raw, "equals_input_as_big_endian": got == swap(raw, width),
                     "output_md5": hashlib.md5(got).hexdigest(), "input_md5": hashlib.md5(raw).hexdigest(), "swapped_md5": hashlib.md5(swap(raw, width)).hexdigest()}

# 3. What Apple writes for little-endian integers in AIFF-C.
writing = {}
for width in (2, 3, 4):
    wav = OUT / f"src{width * 8}.wav"
    wav.write_bytes(wave_file(width))
    for flag, fmt in (("LE", f"LEI{width * 8}"), ("BE", f"BEI{width * 8}")):
        target = OUT / f"write-{flag}{width * 8}.aifc"
        run(["afconvert", str(wav), "-f", "AIFC", "-d", fmt, str(target)])
        if target.exists():
            data = target.read_bytes()
            info = run(["afinfo", str(target)])
            wave = [data[at:at + 8 + size].hex() for cid, at, size in chunks(data) if cid == "wave"]
            comm = [data[at + 8:at + 8 + size][18:22].decode("latin1") for cid, at, size in chunks(data) if cid == "COMM"]
            writing[f"{flag}{width * 8}"] = {"chunks": [c[0] for c in chunks(data)], "compression_type": comm, "wave_chunks_hex": wave, "afinfo": info[:600],
                                             "sound_equals_input_le": ssnd(data) == wav_data(wav.read_bytes()), "sound_equals_input_be": ssnd(data) == swap(wav_data(wav.read_bytes()), width)}
        else:
            writing[f"{flag}{width * 8}"] = {"written": False}
(OUT / "enda.json").write_text(json.dumps({"sdk_version": version, "reading": reading, "writing": writing, "log": LOG}, indent=1), encoding="utf-8")
print(json.dumps({"reading": reading, "writing": writing}, indent=1))
