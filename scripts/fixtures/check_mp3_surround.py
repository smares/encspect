#!/usr/bin/env python3
"""The black-box comparison of Encspect's MP3 Surround decoder with Fraunhofer's MP3 Surround decoder 1.4 (docs/design/mp3-surround.md, "Cross-check").

The script never starts that decoder. It is run by hand on the files first, and the script reads what it wrote: a folder of 16-bit WAV files `<fixture>.wav`.

    python3 scripts/fixtures/check_mp3_surround.py --write-variants <folder>    # the sounding variants of the crafted fixtures, to decode too (needs lame)
    python3 scripts/fixtures/check_mp3_surround.py --list                       # every file to decode, one path a line
    python3 scripts/fixtures/check_mp3_surround.py --reference <folder> [--variants <folder>]

Encspect's output (tests/Encspect.PcmDump, built in Release) is rounded to 16 bits, halves away from zero, and clipped. The bar is 1 LSB on every sample and at
least 99% of the samples equal, outside the frames listed below with their reasons. A sample above 1 LSB is sorted by the test of the mp3PRO comparison: the core
is scaled by 1 ± 2^-21, and where that moves the sample as much it is core precision and listed, otherwise a defect.
"""

import argparse
import json
import pathlib
import random
import struct
import subprocess
import sys
import tempfile
import wave

import numpy as np

import surround_elements

ROOT = pathlib.Path(__file__).resolve().parents[2]
FIXTURES = ROOT / "tests" / "fixtures" / "mpeg-audio"
PCM_DUMP = ROOT / "tests" / "Encspect.PcmDump" / "bin" / "Release" / "net10.0" / "Encspect.PcmDump.dll"
FRAME = 1152

DAMAGE = "a damaged or missing element and the frames after it: the program stands still and skips one frame more, Encspect goes on with the downmix (design, \"Synthesis\")"
STEREO = "the program writes the whole file as stereo, since its first frame has no usable element"
BEFORE = "frames before the first element is applied, and the one after them, in which the smoothed values still differ"
REFUSED = "a refused configuration: the program stays off until one of another version or form, Encspect comes back with any accepted one"
FLAW = "the frame of a version change with sized or unknown layers, which the program reads from the wrong place, and the two frames after it"
MONO = "frames after a missing, failed or waiting element, and after a mono frame, where the program writes 576 samples less"

# fixture: [(first frame, last frame or None for the end, reason)], in frames of 1,152 samples of Encspect's output; None in place of the list: nothing is compared.
LISTED = {
    "element-crc-changed": [(4, 7, DAMAGE)],
    "element-length-past-frame": [(4, 7, DAMAGE)],
    "element-sync-changed": [(4, 7, DAMAGE)],
    "elements-configurations": (None, STEREO),
    "elements-missing": (None, STEREO),
    "elements-configurations-noise-led": [(1, 4, BEFORE), (25, 27, FLAW), (32, 37, REFUSED)],
    "elements-invalid-noise": [(8, 16, DAMAGE)],
    "elements-missing-noise-led": [(1, 4, BEFORE), (13, None, MONO)],
}
# The converter's files with a Xing or VBRI frame: the program drops that frame and its element but keeps its bytes for the bit reservoir, which the first audio frame
# reaches into; Encspect's core feeds no header frame, so that frame is lost and the synthesis starts a frame later. The synthesis is compared on a copy whose header
# frame is an audio frame without an element (the tag's name and the element's sync pattern changed), which Encspect's output then follows 1,152 samples later.
HEADER_RESERVOIR = ("external-mp3sx-lame-v2-xing", "external-mp3sx-fhg-vbr-vbri")


def crafted_variants(folder):
    """The crafted fixtures' elements in frames of broadband noise, since the fixtures' own frames are silent. A variant "-led" starts with a plain element."""
    captured = {}
    write = surround_elements.write
    surround_elements.write = lambda name, frames, description, findings, mono_at=(): captured.__setitem__(name, (list(frames), set(mono_at)))
    try:
        surround_elements.main()
    finally:
        surround_elements.write = write
    frames_of = {name if name.startswith("elements-") else "elements-" + name: value for name, value in captured.items()}
    first = frames_of["elements-every-code"][0][0]
    folder.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory() as temp:
        source, core_path = pathlib.Path(temp) / "noise.wav", pathlib.Path(temp) / "noise.mp3"
        rng = random.Random(21)
        with wave.open(str(source), "wb") as out:
            out.setnchannels(2)
            out.setsampwidth(2)
            out.setframerate(44100)
            out.writeframes(b"".join(struct.pack("<hh", *(max(-32768, min(32767, round(rng.gauss(0, 3000)))) for _ in range(2))) for _ in range(FRAME * 200)))
        subprocess.run(["lame", "--quiet", "--nores", "-t", "-b", "128", "-m", "s", str(source), str(core_path)], check=True)
        data = core_path.read_bytes()
    cores, at = [], 0
    while at + 4 <= len(data):
        length = 417 + (data[at + 2] >> 1 & 1)
        cores.append(data[at:at + length])
        at += length
    for name, led in (("elements-every-code", False), ("elements-configurations", True), ("elements-invalid", False), ("elements-missing", True)):
        frames, mono = frames_of[name]
        if led:
            frames, mono = [first, *frames], {i + 1 for i in mono}
        stream = bytearray()
        for i, frame in enumerate(frames):
            if i in mono:
                stream += surround_elements.plusv_blocks.frame(frame[0], surround_elements.plusv_blocks.MPEG1, mono=True)
                continue
            core = cores[5 + i % (len(cores) - 10)]
            body = bytes([0xFF, 0xFB, 0xE0, core[3]]) + core[4:] + frame[0]
            stream += body + b"\x55" * (1044 - len(body))
        (folder / f"{name}-noise{'-led' if led else ''}.mp3").write_bytes(stream)


def files(variants):
    found = sorted(FIXTURES.glob("external-fhg-surround-*.mp3")) + sorted((FIXTURES / "mp3-surround").glob("*.mp3"))
    return found + (sorted(variants.glob("*.mp3")) if variants else [])


def with_audio_header_frame(path, folder):
    data = bytearray(path.read_bytes())
    tag = max(data.find(b"Xing", 0, 200), data.find(b"VBRI", 0, 200))
    data[tag + 3] ^= 0x20
    element = next(k for k in range(4, 1500) if data[k] == 0xCF and data[k + 1] >> 4 == 3)
    data[element] ^= 0x10
    copy = folder / path.name
    copy.write_bytes(data)
    return copy


def dump(paths, folder, core_scale=None):
    """Each file's output as (first sample, samples x channels in 16-bit units, unrounded)."""
    scale = ["--surround-core-scale", repr(core_scale)] if core_scale else []
    subprocess.run(["dotnet", str(PCM_DUMP), *scale, str(folder), *map(str, paths)], check=True, stdout=subprocess.DEVNULL)
    outputs = []
    for index, path in enumerate(paths):
        meta = json.loads((folder / f"{index:04d}-{path.name}.pcm.json").read_text(encoding="utf-8"))
        (stream,) = meta["streams"]
        (run,) = stream["runs"]
        samples = np.fromfile(folder / stream["pcm"], "<f4").astype(np.float64).reshape(-1, stream["channels"]) * 32768
        outputs.append((run[0], samples))
    return outputs


def rounded(samples):
    return np.clip(np.sign(samples) * np.floor(np.abs(samples) + 0.5), -32768, 32767)


def read_reference(path):
    with wave.open(str(path), "rb") as source:
        assert source.getsampwidth() == 2, f"{path} is not 16-bit"
        return np.frombuffer(source.readframes(source.getnframes()), "<i2").astype(np.float64).reshape(-1, source.getnchannels())


def is_listed(frame, ranges):
    return any(first <= frame and (last is None or frame <= last) for first, last, _ in ranges)


def compare(name, path, output, reference, temp):
    start, samples = output
    shift = 0
    if name in HEADER_RESERVOIR:
        shift = -FRAME
    elif b"Info" in path.read_bytes()[:200]:
        shift = FRAME
    listed = LISTED.get(name, [])
    if isinstance(listed, tuple):
        print(f"{name}: not compared: {listed[1]}")
        return True
    if reference.shape[1] != samples.shape[1]:
        print(f"{name}: {reference.shape[1]} channels, Encspect writes {samples.shape[1]}: DEFECT")
        return False
    begin = start + shift
    skip = max(0, -begin)
    count = min(len(samples) - skip, len(reference) - max(0, begin))
    ours = samples[skip:skip + count]
    theirs = reference[max(0, begin):max(0, begin) + count]
    positions = start + skip + np.arange(count)
    keep = np.array([not is_listed(int(p) // FRAME, listed) for p in positions])
    difference = np.abs(rounded(ours) - theirs)
    held = difference[keep]
    equal = 100 * np.mean(held == 0)
    over = int((held > 1).sum())
    line = f"{name}: max {int(held.max())}, {equal:.3f}% equal, {int(keep.sum())} of {len(samples)} samples compared"
    if not listed and not shift and len(reference) != start + len(samples):
        line += f", length {len(reference)} against {start + len(samples)}: DEFECT"
        print(line)
        return False
    good = equal >= 99
    if over:
        explained = np.zeros_like(difference, dtype=bool)
        for scale in (1 + 2.0 ** -21, 1 - 2.0 ** -21):
            folder = temp / f"scaled-{name}-{scale > 1}"
            folder.mkdir()
            moved = dump([path], folder, scale)[0][1][skip:skip + count]
            explained |= np.abs(moved - ours) >= np.abs(ours - theirs) - 1
        defects = int(((difference > 1) & keep[:, None] & ~explained).sum())
        line += f", {over} above 1 LSB, {over - defects} of them core precision"
        good = good and defects == 0
    print(line + ("" if good else ": DEFECT"))
    for first, last, reason in listed:
        in_range = np.array([is_listed(int(p) // FRAME, [(first, last, reason)]) for p in positions])
        if in_range.any():
            print(f"    listed, frames {first} to {'the end' if last is None else last}: max {int(difference[in_range].max())}: {reason}")
    return good


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--reference", type=pathlib.Path, help="the folder of the program's 16-bit WAV files")
    parser.add_argument("--variants", type=pathlib.Path, help="the folder of the sounding variants")
    parser.add_argument("--write-variants", type=pathlib.Path, help="write the sounding variants into this folder and end")
    parser.add_argument("--list", action="store_true", help="list the files to decode")
    args = parser.parse_args()
    if args.write_variants:
        crafted_variants(args.write_variants)
        return
    paths = files(args.variants)
    if args.list:
        print("\n".join(map(str, paths)))
        return
    if not args.reference:
        parser.error("--reference is needed")
    with tempfile.TemporaryDirectory() as temporary:
        temp = pathlib.Path(temporary)
        (temp / "copies").mkdir()
        (temp / "dump").mkdir()
        inputs = [with_audio_header_frame(p, temp / "copies") if p.stem in HEADER_RESERVOIR else p for p in paths]
        outputs = dump(inputs, temp / "dump")
        failed = []
        for path, decoded, output in zip(paths, inputs, outputs):
            reference = args.reference / f"{path.stem}.wav"
            if not reference.exists():
                print(f"{path.stem}: no reference")
                failed.append(path.stem)
            elif not compare(path.stem, decoded, output, read_reference(reference), temp):
                failed.append(path.stem)
    print(f"{len(paths)} files, {len(failed)} failed" + (f": {', '.join(failed)}" if failed else ""))
    sys.exit(1 if failed else 0)


if __name__ == "__main__":
    main()
