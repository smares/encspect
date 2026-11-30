#!/usr/bin/env python3
"""Writes the encoder-written USAC fixtures of tests/fixtures/aac/ (xaac-*.m4a) with libxaac's encoder (github.com/ittiam-systems/libxaac at the commit of libxaac_tool.py, built
here with CMake, Apache License 2.0), and wraps each elementary stream, which the encoder writes as the AudioSpecificConfig followed by the access units with a list of their sizes, in
an MP4 file of one track (a minimal muxer below: the access units are the samples, the configuration is the esds box's decoder specific info).

    python3 scripts/fixtures/make_usac_fixtures.py [--out <directory>] [--encoder <path to xaacenc>] [--keep <directory for the raw streams>]

The input is a synthetic stereo signal of two seconds at 48 kHz (noise, tones and clicks, so that the encoder finds transients, noise and tonal parts), made by FFmpeg; each file is
named for what the encoder was asked to write, and the table below is the manifest: the options of the encoder and what the walk is expected to find."""
import argparse
import pathlib
import struct
import subprocess
import sys
import tempfile

HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))

# name: (options, channels)
CASES = {
    "xaac-fd-1024": (["-usac:1", "-ccfl_idx:1", "-esbr:0", "-br:64000", "-nf:1", "-tns:1", "-cmpx_pred:1"], 2),
    "xaac-fd-768": (["-usac:1", "-ccfl_idx:0", "-esbr:0", "-br:64000", "-nf:1", "-tns:1"], 2),
    "xaac-fd-mono": (["-usac:1", "-ccfl_idx:1", "-esbr:0", "-br:32000", "-nf:1", "-tns:1"], 1),
    "xaac-esbr-2-1": (["-usac:1", "-ccfl_idx:3", "-br:48000", "-nf:1", "-pvc_enc:1", "-harmonic_sbr:1", "-inter_tes_enc:1"], 2),
    "xaac-esbr-8-3": (["-usac:1", "-ccfl_idx:2", "-br:48000", "-nf:1", "-harmonic_sbr:1"], 2),
    "xaac-esbr-4-1": (["-usac:1", "-ccfl_idx:4", "-br:32000", "-nf:1", "-harmonic_sbr:1"], 2),
    "xaac-lpd": (["-usac:2", "-ccfl_idx:1", "-br:24000"], 1),
    "xaac-switched": (["-usac:0", "-ccfl_idx:3", "-br:32000"], 2),
    "xaac-mps212": (["-usac:1", "-mps:1", "-ccfl_idx:3", "-br:24000", "-harmonic_sbr:1"], 2),
    "xaac-random-access": (["-usac:1", "-ccfl_idx:3", "-br:48000", "-rap:500"], 2),
}


def box(kind, payload):
    return struct.pack(">I4s", 8 + len(payload), kind) + payload


def full(kind, version, flags, payload):
    return box(kind, struct.pack(">I", (version << 24) | flags) + payload)


def descriptor(tag, payload):
    return bytes([tag, 0x80, 0x80, 0x80, len(payload)]) + payload


def mp4(config, units, rate, frame, channels):
    """A one-track MP4 file of the access units: ftyp, moov with the sample tables and mdat."""
    esds = full(b"esds", 0, 0, descriptor(3, struct.pack(">HB", 1, 0) + descriptor(4, bytes([0x40, 0x15, 0, 0, 0]) + struct.pack(">II", 0, 0) + descriptor(5, config)) + descriptor(6, b"\x02")))
    mp4a = box(b"mp4a", bytes(6) + struct.pack(">HHHHHHHHH", 1, 0, 0, 0, 0, channels, 16, 0, 0) + struct.pack(">I", rate << 16) + esds)
    stsd = full(b"stsd", 0, 0, struct.pack(">I", 1) + mp4a)
    stts = full(b"stts", 0, 0, struct.pack(">III", 1, len(units), frame))
    stsc = full(b"stsc", 0, 0, struct.pack(">IIII", 1, 1, len(units), 1))
    stsz = full(b"stsz", 0, 0, struct.pack(">II", 0, len(units)) + b"".join(struct.pack(">I", len(u)) for u in units))
    ftyp = box(b"ftyp", b"mp42" + struct.pack(">I", 0) + b"mp42isom")
    mdat_size = 8 + sum(len(u) for u in units)

    def moov(offset):
        stco = full(b"stco", 0, 0, struct.pack(">II", 1, offset))
        stbl = box(b"stbl", stsd + stts + stsc + stsz + stco)
        minf = box(b"minf", full(b"smhd", 0, 0, bytes(4)) + box(b"dinf", full(b"dref", 0, 0, struct.pack(">I", 1) + full(b"url ", 0, 1, b""))) + stbl)
        duration = len(units) * frame
        mdhd = full(b"mdhd", 0, 0, struct.pack(">IIII", 0, 0, rate, duration) + struct.pack(">HH", 0x55C4, 0))
        hdlr = full(b"hdlr", 0, 0, struct.pack(">I4s", 0, b"soun") + bytes(12) + b"SoundHandler\0")
        mdia = box(b"mdia", mdhd + hdlr + minf)
        tkhd = full(b"tkhd", 0, 7, struct.pack(">IIIII", 0, 0, 1, 0, duration) + bytes(8) + struct.pack(">HHHH", 0, 0, 0x0100, 0) + struct.pack(">9I", 0x10000, 0, 0, 0, 0x10000, 0, 0, 0, 0x40000000) + bytes(8))
        mvhd = full(b"mvhd", 0, 0, struct.pack(">IIII", 0, 0, rate, duration) + struct.pack(">IH", 0x10000, 0x100) + bytes(10) + struct.pack(">9I", 0x10000, 0, 0, 0, 0x10000, 0, 0, 0, 0x40000000) + bytes(24) + struct.pack(">I", 2))
        return box(b"moov", mvhd + box(b"trak", tkhd + mdia))

    offset = len(ftyp) + len(moov(0)) + 8
    return ftyp + moov(offset) + struct.pack(">I4s", mdat_size, b"mdat") + b"".join(units)


def signal(path, channels, seconds=2):
    """A synthetic signal: pink noise gated four times a second, a tone and clicks (FFmpeg)."""
    expression = "0.3*sin(2*PI*440*t)*lt(mod(t\\,0.5)\\,0.35)+0.4*gt(mod(t\\,0.37)\\,0.365)*random(0)"
    layout = "mono" if channels == 1 else "stereo"
    source = f"aevalsrc={expression}|{expression.replace('440', '660')}:s=48000:d={seconds}:c={layout}" if channels == 2 else f"aevalsrc={expression}:s=48000:d={seconds}:c=mono"
    noise = f"anoisesrc=color=pink:amplitude=0.06:duration={seconds}:sample_rate=48000,aformat=channel_layouts={layout}"
    subprocess.run(["ffmpeg", "-loglevel", "error", "-y", "-f", "lavfi", "-i", source, "-f", "lavfi", "-i", noise, "-filter_complex", "amix=inputs=2:duration=first,volume=2", "-c:a", "pcm_s16le", str(path)], check=True)


def encode(encoder, wav, options, directory):
    out = directory / "out.es"
    meta = directory / "out.txt"
    done = subprocess.run([str(encoder), f"-ifile:{wav}", f"-ofile:{out}", "-aot:42", *options], capture_output=True, text=True)
    if done.returncode != 0 or not out.exists():
        raise SystemExit(f"xaacenc failed for {options}: {done.stdout[-300:]} {done.stderr[-300:]}")
    data = out.read_bytes()
    sizes = [int(line.split(":")[1]) for line in meta.read_text().splitlines() if line.startswith("-ia_mp4_stsz_size:")]
    config_length = int([line for line in meta.read_text().splitlines() if line.startswith("-dec_info_init:")][0].split(":")[1])
    config = data[:config_length]
    units = []
    at = config_length
    for size in sizes:
        units.append(data[at:at + size])
        at += size
    return config, units


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--out", default=str(HERE.parents[1] / "tests/fixtures/aac"))
    parser.add_argument("--encoder", required=True)
    parser.add_argument("only", nargs="*")
    args = parser.parse_args()
    out = pathlib.Path(args.out)
    with tempfile.TemporaryDirectory() as tmp:
        directory = pathlib.Path(tmp)
        for name, (options, channels) in CASES.items():
            if args.only and name not in args.only:
                continue
            wav = directory / f"{channels}.wav"
            if not wav.exists():
                signal(wav, channels)
            config, units = encode(pathlib.Path(args.encoder), wav, options, directory)
            index = (config[1] >> 4) if False else None
            rate = 48000
            frame = 1024 if "-ccfl_idx:1" in options else 768 if "-ccfl_idx:0" in options else 2048 if "-ccfl_idx:3" in options or "-ccfl_idx:2" in options else 4096
            (out / f"{name}.m4a").write_bytes(mp4(config, units, rate, frame, channels))
            print(f"{name}: {len(units)} access units, {sum(len(u) for u in units)} bytes")


main()
