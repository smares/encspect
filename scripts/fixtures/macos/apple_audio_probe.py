#!/usr/bin/env python3
"""A black-box probe of Apple's afconvert and afinfo (never a check; nothing from it is committed to main).

    apple_audio_probe.py aiff OUT      question 1 and 2: AIFF-C as Apple writes it, and how Apple reads the libsndfile codes
    apple_audio_probe.py decode OUT    question 3, Apple's half: HE-AAC and LC fixtures decoded to WAV with afconvert

Every tool call is recorded with its command line, exit status and output, in OUT/log.jsonl; the findings are in OUT/aiff-write.json,
OUT/aiff-read.json and OUT/decode.json. Only afconvert and afinfo are run, as black boxes.
"""
import array
import json
import math
import os
import struct
import subprocess
import sys
from pathlib import Path

LOG = None


def run(cmd, label=""):
    p = subprocess.run(cmd, capture_output=True, text=True, errors="replace")
    rec = {"cmd": " ".join(cmd), "status": p.returncode, "out": (p.stdout + p.stderr).strip(), "label": label}
    LOG.write(json.dumps(rec) + "\n")
    LOG.flush()
    return rec


def ext80(rate):
    """IEEE 754 80-bit extended, big-endian, for a positive integer rate."""
    e = rate.bit_length() - 1
    mant = rate << (63 - e)
    return struct.pack(">HQ", 0x3FFF + e, mant)


def read_ext80(b):
    e, m = struct.unpack(">HQ", b)
    return m * 2.0 ** ((e & 0x7FFF) - 16383 - 63)


def make_signal(bits, frames=4096, rate=44100):
    """A ramp plus a tone, mono, as integers of the width (full scale 2^(bits-1)), every byte of every sample distinct enough to tell an order."""
    top = 2 ** (bits - 1) - 1
    out = []
    for n in range(frames):
        v = int(0.45 * top * math.sin(2 * math.pi * 440 * n / rate) + 0.25 * top * (n / frames * 2 - 1))
        out.append(max(-top - 1, min(top, v)))
    return out


def pack_le(vals, bits):
    w = bits // 8
    return b"".join((v & ((1 << bits) - 1)).to_bytes(w, "little") for v in vals)


def pack_be(vals, bits):
    w = bits // 8
    return b"".join((v & ((1 << bits) - 1)).to_bytes(w, "big") for v in vals)


def write_wav(path, vals, bits, rate=44100, channels=1, floats=None):
    if floats is not None:
        data = array.array("f", floats).tobytes()
        fmt, bits = 3, 32
    else:
        data = pack_le(vals, bits)
        fmt = 1
    align = channels * bits // 8
    body = b"WAVE" + b"fmt " + struct.pack("<IHHIIHH", 16, fmt, channels, rate, rate * align, align, bits) + b"data" + struct.pack("<I", len(data)) + data
    Path(path).write_bytes(b"RIFF" + struct.pack("<I", len(body)) + body)


def chunks(data):
    """The chunks of a FORM file: (id, offset, size, payload) in order; returns (form type, list)."""
    if data[:4] != b"FORM":
        return None, []
    form = data[8:12].decode("latin1")
    pos, out = 12, []
    while pos + 8 <= len(data):
        cid = data[pos:pos + 4].decode("latin1")
        size = struct.unpack(">I", data[pos + 4:pos + 8])[0]
        out.append((cid, pos, size, data[pos + 8:pos + 8 + size]))
        pos += 8 + size + (size & 1)
    return form, out


def describe(path):
    data = Path(path).read_bytes()
    form, cs = chunks(data)
    d = {"bytes": len(data), "form": form, "chunks": []}
    for cid, off, size, pl in cs:
        c = {"id": cid, "offset": off, "size": size}
        if cid == "COMM":
            ch, fr, bits = struct.unpack(">hIh", pl[:8])
            c.update(channels=ch, frames=fr, bits=bits, rate=read_ext80(pl[8:18]))
            if len(pl) > 18:
                c["compression_type"] = pl[18:22].decode("latin1")
                n = pl[22]
                c["compression_name"] = pl[23:23 + n].decode("latin1")
            c["hex"] = pl.hex()
        elif cid == "SSND":
            c["offset_field"], c["block_size"] = struct.unpack(">II", pl[:8])
            c["first_16_data_bytes"] = pl[8 + c["offset_field"]:8 + c["offset_field"] + 16].hex()
        elif cid != "FVER" or True:
            c["hex"] = pl.hex() if len(pl) <= 4096 else pl[:4096].hex() + "..."
        d["chunks"].append(c)
    return d


def aiff_write(out):
    out = Path(out) / "aifc-write"
    out.mkdir(parents=True, exist_ok=True)
    src = out / "src"
    src.mkdir(exist_ok=True)
    sigs = {}
    for bits in (16, 24, 32):
        sigs[bits] = make_signal(bits)
        write_wav(src / f"i{bits}.wav", sigs[bits], bits)
    import math as _m
    fl = [0.5 * _m.sin(2 * _m.pi * 440 * n / 44100) + 0.25 * (n / 4096 * 2 - 1) for n in range(4096)]
    write_wav(src / "f32.wav", None, 32, floats=fl)
    results = []
    # Every spelling of a data format afconvert might take for a little-endian AIFC. -d takes [BE|LE](I|UI|F)bits[@rate]; -e and --bigendian-style
    # options are listed by afconvert -h, which is recorded as well.
    attempts = []
    for bits in (16, 24, 32):
        s = f"i{bits}.wav"
        for tag in (f"BEI{bits}", f"LEI{bits}", f"I{bits}", f"BEUI{bits}"):
            attempts.append((s, ["-f", "AIFC", "-d", tag], tag))
        attempts.append((s, ["-f", "AIFC", "-d", f"LEI{bits}", "-e", "little"], f"LEI{bits}+-e little"))
        attempts.append((s, ["-f", "AIFC", "-d", f"LEI{bits}", "--little-endian"], f"LEI{bits}+--little-endian"))
        attempts.append((s, ["-f", "AIFC", "-d", f"LEI{bits}", "-r", "0"], f"LEI{bits}+-r 0"))
    # AIFF (not AIFC) with little-endian formats, and little-endian PCM written to CAF first and then converted to AIFC (afconvert may take the
    # input's byte order or refuse it).
    for bits in (16, 24, 32):
        attempts.append((f"i{bits}.wav", ["-f", "AIFF", "-d", f"LEI{bits}"], f"AIFF-file LEI{bits}"))
        attempts.append((f"i{bits}.wav", ["-f", "AIFC", "-d", f"BEI{bits}", "-r", "127"], f"BEI{bits}+-r 127"))
    attempts.append(("i16.wav", ["-f", "AIFC", "-d", "I16@44100"], "I16@44100"))
    attempts.append(("i16.wav", ["-f", "AIFC", "-d", "-LEI16"], "-LEI16"))
    for tag in ("BEF32", "LEF32", "F32", "BEF64", "LEF64"):
        attempts.append(("f32.wav", ["-f", "AIFC", "-d", tag], tag))
    for tag in ("sowt", "in24", "in32", "42ni", "23ni", "42n1", "fl32", "NONE"):
        attempts.append(("i24.wav" if tag in ("in24", "42ni", "42n1") else "i32.wav" if tag in ("in32", "23ni") else "i16.wav", ["-f", "AIFC", "-d", tag], tag))
    for i, (s, args, label) in enumerate(attempts):
        dst = out / f"{i:02d}-{label.replace(' ', '_').replace('+', '_').replace('-', '')}.aifc"
        r = run(["afconvert", *args, str(src / s), str(dst)], f"aiff-write {label}")
        e = {"label": label, "source": s, "args": args, "status": r["status"], "message": r["out"]}
        if r["status"] == 0 and dst.exists():
            e["file"] = dst.name
            e["layout"] = describe(dst)
            e["afinfo"] = run(["afinfo", str(dst)], f"afinfo {dst.name}")["out"]
        results.append(e)
    run(["afconvert", "-h"], "afconvert -h")
    run(["afconvert", "-hf"], "afconvert -hf")
    (Path(out).parent / "aiff-write.json").write_text(json.dumps(results, indent=1))
    return results


def aifc_file(bits, comp, name, data, frames, extra=b"", rate=44100, channels=1):
    """An AIFF-C file with FVER, COMM, optional extra chunks (e.g. wave) and SSND."""
    pname = bytes([len(name)]) + name.encode("latin1")
    if len(pname) & 1:
        pname += b"\0"
    comm = struct.pack(">hIh", channels, frames, bits) + ext80(rate) + comp.encode("latin1") + pname
    body = b"AIFC" + b"FVER" + struct.pack(">II", 4, 0xA2805140) + b"COMM" + struct.pack(">I", len(comm)) + comm + extra
    body += b"SSND" + struct.pack(">I", 8 + len(data)) + struct.pack(">II", 0, 0) + data
    if len(data) & 1:
        body += b"\0"
    return b"FORM" + struct.pack(">I", len(body)) + body


def qt_wave(fmt_code, enda):
    """The QuickTime sound-description wrapper: a 'wave' chunk holding atoms 'frma' (the format), 'enda' (1 = little-endian) and a terminator."""
    atoms = struct.pack(">I4s4s", 12, b"frma", fmt_code.encode("latin1"))
    atoms += struct.pack(">I4sH", 10, b"enda", enda)
    atoms += struct.pack(">I", 8) + b"\0\0\0\0"
    return b"wave" + struct.pack(">I", len(atoms)) + atoms


def apple_wave_chunk(layouts, bits):
    """The bytes of the 'wave' chunk (id, size, payload) Apple wrote for LEI<bits>, if it wrote one."""
    for e in layouts:
        if e["label"] == f"LEI{bits}" and "layout" in e:
            data = Path(e["_path"]).read_bytes()
            _, cs = chunks(data)
            for cid, off, size, pl in cs:
                if cid == "wave":
                    return data[off:off + 8 + size + (size & 1)]
    return None


def aiff_read(out):
    base = Path(out)
    out = base / "aifc-read"
    out.mkdir(parents=True, exist_ok=True)
    written = json.loads((base / "aiff-write.json").read_text())
    for e in written:
        if "file" in e:
            e["_path"] = str(base / "aifc-write" / e["file"])
    frames = 4096
    s16, s24, s32 = (make_signal(b) for b in (16, 24, 32))
    sig = {16: s16, 24: s24, 32: s32}
    cases = []

    def add(label, bits, comp, name, data, extra=b""):
        cases.append((label, bits, comp, name, data, extra))

    for bits, comp, name in ((32, "23ni", ""), (24, "42n1", ""), (24, "42ni", ""), (32, "23ni", "32-bit little-endian integer")):
        add(f"{comp} {bits}-bit LE data, name '{name}'", bits, comp, name, pack_le(sig[bits], bits))
    for bits, comp, name in ((24, "42ni", ""), (24, "42n1", "")):
        add(f"{comp} {bits}-bit BE data (control for byte order)", bits, comp, name, pack_be(sig[bits], bits))
    add("in24 BE data", 24, "in24", "", pack_be(s24, 24))
    add("in32 BE data", 32, "in32", "", pack_be(s32, 32))
    add("in24 BE data, name 'Signed 24-bit integer'", 24, "in24", "Signed 24-bit integer", pack_be(s24, 24))
    add("sowt 16-bit LE data (control)", 16, "sowt", "", pack_le(s16, 16))
    add("NONE 16-bit BE data (control)", 16, "NONE", "not compressed", pack_be(s16, 16))
    for bits in (24, 32):
        comp = f"in{bits}"
        apple = apple_wave_chunk(written, bits)
        qt = qt_wave(comp, 1)
        if apple is not None:
            add(f"{comp} LE data, wave chunk as Apple wrote it (copied from the LEI{bits} output)", bits, comp, "", (pack_le(sig[bits], bits)), apple)
        add(f"{comp} LE data, QuickTime wave chunk (frma, enda=1, terminator)", bits, comp, "", pack_le(sig[bits], bits), qt)
        add(f"{comp} BE data, QuickTime wave chunk with enda=0", bits, comp, "", pack_be(sig[bits], bits), qt_wave(comp, 0))
        add(f"{comp} BE data, QuickTime wave chunk with enda=1 (data not swapped, as a control for who swaps)", bits, comp, "", pack_be(sig[bits], bits), qt)
    results = []
    for i, (label, bits, comp, name, data, extra) in enumerate(cases):
        path = out / f"{i:02d}-{comp.strip()}-{bits}.aifc"
        path.write_bytes(aifc_file(bits, comp, name, data, frames, extra))
        # Intended LE bytes of the same samples, for the comparison of the decoded WAV.
        le = pack_le(sig[bits], bits)
        be = pack_be(sig[bits], bits)
        e = {"label": label, "file": path.name, "bits": bits, "compression_type": comp, "wave_chunk": extra.hex() if extra else None}
        e["afinfo"] = run(["afinfo", str(path)], f"afinfo {path.name}")
        wav = out / (path.stem + ".wav")
        r = run(["afconvert", "-f", "WAVE", "-d", f"LEI{bits}", str(path), str(wav)], f"afconvert {path.name}")
        e["afconvert"] = {"status": r["status"], "message": r["out"]}
        if r["status"] == 0 and wav.exists():
            form = wav.read_bytes()
            got, q = b"", 12
            while q + 8 <= len(form):
                sz = struct.unpack("<I", form[q + 4:q + 8])[0]
                if form[q:q + 4] == b"data":
                    got = form[q + 8:q + 8 + min(sz, len(form) - q - 8)]
                    break
                q += 8 + sz + (sz & 1)
            e["wav_bytes"] = len(got)
            if got == le:
                e["decoded_as"] = "intended samples"
            elif got == be:
                e["decoded_as"] = "byte-swapped samples"
            else:
                w = bits // 8
                e["decoded_as"] = "something else"
                e["first_intended"] = le[:4 * w].hex()
                e["first_got"] = got[:4 * w].hex()
                # A shift or a gain would show as the same ramp: report the best simple relation.
                if len(got) == len(le):
                    a = [int.from_bytes(got[k:k + w], "little", signed=True) for k in range(0, len(got), w)]
                    b = sig[bits]
                    for shift in (8, 16, -8, -16):
                        if all((v << shift if shift > 0 else v >> -shift) == u for v, u in zip(b, a)):
                            e["decoded_as"] = f"intended samples shifted by {shift} bits"
                            break
                    else:
                        e["max_abs_difference"] = max(abs(x - y) for x, y in zip(a, b))
        results.append(e)
    (base / "aiff-read.json").write_text(json.dumps(results, indent=1))


FILES = ["apple-he-m4a-cbr-st44.m4a", "apple-hev2-m4a-cbr-st44.m4a", "apple-he-m4a-cbr-mono44.m4a", "fdkaac-he.m4a", "fdkaac-he-implicit.m4a", "apple-lc-m4a-cbr-st44.m4a"]


def wav_frames(path):
    d = Path(path).read_bytes()
    pos = 12
    fmt = None
    while pos + 8 <= len(d):
        cid = d[pos:pos + 4]
        size = struct.unpack("<I", d[pos + 4:pos + 8])[0]
        if cid == b"fmt ":
            fmt = struct.unpack("<HHIIHH", d[pos + 8:pos + 24])
        if cid == b"data":
            size = min(size, len(d) - pos - 8)
            return fmt, size // fmt[4]
        pos += 8 + size + (size & 1)
    return fmt, None


def decode(out, fixtures):
    base = Path(out)
    out = base / "apple-decode"
    out.mkdir(parents=True, exist_ok=True)
    results = []
    for name in FILES:
        src = Path(fixtures) / name
        stem = src.stem
        e = {"file": name}
        e["afinfo_source"] = run(["afinfo", "-r", str(src)], f"afinfo -r {name}")["out"]
        e["afinfo"] = run(["afinfo", str(src)], f"afinfo {name}")["out"]
        for tag, label in (("LEI16", "i16"), ("LEF32", "f32")):
            wav = out / f"{stem}.{label}.wav"
            r = run(["afconvert", "-f", "WAVE", "-d", tag, str(src), str(wav)], f"afconvert {name} {tag}")
            ent = {"status": r["status"], "message": r["out"]}
            if r["status"] == 0 and wav.exists():
                fmt, frames = wav_frames(wav)
                ent.update(frames=frames, format=fmt)
            e[label] = ent
        # Also with the output rate and channels pinned to the source's, in case afconvert's default differs.
        results.append(e)
    (base / "decode.json").write_text(json.dumps(results, indent=1))


def main():
    global LOG
    mode, out = sys.argv[1], sys.argv[2]
    Path(out).mkdir(parents=True, exist_ok=True)
    LOG = open(Path(out) / f"log-{mode}.jsonl", "w")
    if mode == "aiff":
        aiff_write(out)
        aiff_read(out)
    elif mode == "decode":
        decode(out, sys.argv[3])
    else:
        sys.exit("unknown mode")


if __name__ == "__main__":
    main()
