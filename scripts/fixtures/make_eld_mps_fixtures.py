#!/usr/bin/env python3
"""Writes the ELD v2 fixtures of tests/fixtures/aac: ER AAC ELD with low-delay SBR and low-delay MPEG Surround 2-1-2 (docs/design/eld-mps.md).

    python3 scripts/fixtures/make_eld_mps_fixtures.py --encoder PATH/xaacenc [name ...]
    python3 scripts/fixtures/make_eld_mps_fixtures.py --derive

The first form runs libxaac's encoder, built from the commit libxaac_tool.py pins (cmake target xaacenc), with -aot:39 -mps:1 on a synthetic stereo signal (FFmpeg) and wraps its access units in the
minimal MP4 of make_usac_fixtures.py. --derive writes the files derived from the committed xaac-eld-v2-48-512.m4a: other decorrelator configurations, a reserved frequency resolution, another tree
configuration, no configuration, and two damaged ones. The manifests are written by make_external_aac_fixtures.py --manifests-only.
"""

import argparse
import pathlib
import subprocess
import tempfile

import make_usac_fixtures as usac

HERE = pathlib.Path(__file__).resolve().parent
FIXTURES = HERE.parents[1] / "tests" / "fixtures" / "aac"

# name: (input rate, frame length of the core); the output is at twice the core's rate, so a unit has twice the frame length
CASES = {
    "xaac-eld-v2-48-512": (48000, 512),
    "xaac-eld-v2-48-480": (48000, 480),
    "xaac-eld-v2-44-512": (44100, 512),
    "xaac-eld-v2-32-480": (32000, 480),
}
BASE = "xaac-eld-v2-48-512"
# The offsets and widths of the fields of LDSpatialSpecificConfig (ISO/IEC 23003-2 Annex B, as libxaac's ixheaacd_ld_mps_config.c reads them), from the start of its content.
FREQUENCY_RESOLUTION = (9, 3)
TREE_CONFIGURATION = (12, 4)
DECORRELATION_CONFIGURATION = (24, 2)
# The access unit the damaged files change.
DAMAGED_UNIT = 20


def signal(path, rate, seconds=1):
    """Gated tones of two pitches in the two channels and clicks: levels and correlation that change."""
    left = "0.3*sin(2*PI*440*t)*lt(mod(t\\,0.5)\\,0.35)+0.4*gt(mod(t\\,0.37)\\,0.365)*random(0)"
    right = "0.3*sin(2*PI*660*t)*lt(mod(t\\,0.4)\\,0.3)"
    subprocess.run(["ffmpeg", "-loglevel", "error", "-y", "-f", "lavfi", "-i", f"aevalsrc={left}|{right}:s={rate}:d={seconds}:c=stereo", "-c:a", "pcm_s16le", str(path)], check=True)


def encode(encoder, wav, frame, directory):
    out, meta = directory / "out.es", directory / "out.txt"
    out.unlink(missing_ok=True)
    done = subprocess.run([str(encoder), f"-ifile:{wav}", f"-ofile:{out}", "-aot:39", "-mps:1", f"-framesize:{frame}"], capture_output=True, text=True, cwd=directory)
    if done.returncode != 0 or not out.exists():
        raise SystemExit(f"xaacenc failed: {done.stdout[-300:]} {done.stderr[-300:]}")
    data = out.read_bytes()
    lines = meta.read_text().splitlines()
    sizes = [int(line.split(":")[1]) for line in lines if line.startswith("-ia_mp4_stsz_size:")]
    length = int([line for line in lines if line.startswith("-dec_info_init:")][0].split(":")[1])
    units, at = [], length
    for size in sizes:
        units.append(data[at:at + size])
        at += size
    return data[:length], units


def bits_of(data):
    return "".join(f"{byte:08b}" for byte in data)


def bytes_of(bits):
    bits += "0" * (-len(bits) % 8)
    return bytes(int(bits[i:i + 8], 2) for i in range(0, len(bits), 8))


def extension_at(config):
    """The bit position of the eldExtType of the LDSpatialSpecificConfig: type 2, length 4 bytes, then a sampling frequency index of 3 (48 kHz)."""
    bits = bits_of(config)
    pattern = "0010" + "0100" + "0011"
    assert bits.count(pattern) == 1
    return bits.index(pattern)


def patched(config, field, value):
    offset, width = field
    at = extension_at(config) + 8 + offset
    bits = bits_of(config)
    return bytes_of(bits[:at] + format(value, f"0{width}b") + bits[at + width:])


def without_extension(config):
    """The configuration with its ELD extension replaced by the terminator, then epConfig 0."""
    return bytes_of(bits_of(config)[:extension_at(config)] + "0000" + "00")


def derive(out):
    config, units = usac.read_units(out / f"{BASE}.m4a")
    cut = list(units)
    cut[DAMAGED_UNIT] = cut[DAMAGED_UNIT][:-3]
    derived = {
        "xaac-eld-v2-decorr-1": (patched(config, DECORRELATION_CONFIGURATION, 1), units),
        "xaac-eld-v2-decorr-2": (patched(config, DECORRELATION_CONFIGURATION, 2), units),
        "xaac-eld-v2-reserved-resolution": (patched(config, FREQUENCY_RESOLUTION, 0), units),
        "xaac-eld-v2-tree-5151": (patched(config, TREE_CONFIGURATION, 0), units),
        "xaac-eld-v2-no-configuration": (without_extension(config), units),
        "xaac-eld-v2-unit-lost": (config, units[:DAMAGED_UNIT] + units[DAMAGED_UNIT + 1:]),
        "xaac-eld-v2-payload-cut": (config, cut),
    }
    for name, (patched_config, patched_units) in derived.items():
        (out / f"{name}.m4a").write_bytes(usac.mp4(patched_config, patched_units, 48000, 1024, 1))
        print(f"{name}: {len(patched_units)} access units")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--derive", action="store_true")
    parser.add_argument("--out", default=str(FIXTURES))
    parser.add_argument("--encoder")
    parser.add_argument("only", nargs="*")
    args = parser.parse_args()
    out = pathlib.Path(args.out)
    if args.derive:
        derive(out)
        return
    if not args.encoder:
        raise SystemExit("--encoder is required")
    with tempfile.TemporaryDirectory() as tmp:
        directory = pathlib.Path(tmp)
        for name, (rate, frame) in CASES.items():
            if args.only and name not in args.only:
                continue
            wav = directory / f"{rate}.wav"
            signal(wav, rate)
            config, units = encode(pathlib.Path(args.encoder).resolve(), wav, frame, directory)
            (out / f"{name}.m4a").write_bytes(usac.mp4(config, units, rate, 2 * frame, 1))
            print(f"{name}: {len(units)} access units, {sum(len(u) for u in units)} bytes")


if __name__ == "__main__":
    main()
