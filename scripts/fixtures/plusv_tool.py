"""VLSI Solution's PlusV 1.10 programs for Windows (2001), for the MP3+V fixtures.

    python3 scripts/fixtures/plusv_tool.py

plusv.exe encodes a WAV file to a low band WAV file and a run of PlusV blocks and decodes the two,
lamepv.exe writes MP3+V files (it runs plusv.exe and the LAME 3.90 beside it) and deinterleave.exe
takes the blocks out of an MP3+V file. They are 32-bit Windows console programs, run here with Wine
and only as black boxes; the package is fetched from Rarewares by its pinned SHA-256 and never
committed. Run as a script, this writes the encoder-written fixtures of
tests/fixtures/mpeg-audio/mp3v from signals this file generates; each with its manifest (the hand-built ones are
make_plusv_fixtures.py's). The programs' output is committed because CI has no Wine for them.
"""

import atexit
import hashlib
import io
import math
import os
import pathlib
import random
import shutil
import struct
import subprocess
import tempfile
import wave
import zipfile

import downloads
import json
import make_external_mpeg_fixtures
import plusv_blocks
import plusv_manifest

URL = "https://www.rarewares.org/rrw/files/mpeg/plusv110-win32bin.zip"
ADDRESSES = [URL, downloads.private("mirrors/tools/encoders/plusv110-win32bin.zip")]
SHA256 = "61beb2e65d4a594320ee0fc7d6920d9426bfb2d02d6349c9f7586b2480e09b83"
PROGRAMS = ("plusv.exe", "lamepv.exe", "deinterleave.exe", "lame.exe")
WINE_PREFIX = pathlib.Path(tempfile.gettempdir()) / "encspect-wine"
ROOT = pathlib.Path(__file__).resolve().parents[2]
OUT = ROOT / "tests" / "fixtures" / "mpeg-audio" / "mp3v"
SECONDS = 2


def fetch():
    """Downloads the package, checks it and unpacks the four programs into a temporary directory, removed when the script ends."""
    directory = pathlib.Path(tempfile.mkdtemp(prefix="plusv-"))
    atexit.register(shutil.rmtree, directory, ignore_errors=True)
    archive = directory / "plusv.zip"
    downloads.fetch(ADDRESSES, SHA256, archive)
    with zipfile.ZipFile(io.BytesIO(archive.read_bytes())) as packed:
        for name in PROGRAMS:
            (directory / name).write_bytes(packed.read(name))
    return directory


def run(programs, program, arguments, directory, check=True):
    # lamepv.exe starts plusv.exe and lame.exe through the search path, so the programs' folder is in it.
    path = "Z:" + str(programs).replace("/", "\\")
    environment = dict(os.environ, WINEPREFIX=str(WINE_PREFIX), WINEDEBUG="-all", WINEPATH=path)
    result = subprocess.run(["wine", str(programs / program), *arguments], cwd=directory, env=environment, capture_output=True,
                            stdin=subprocess.DEVNULL, timeout=600)
    if check and result.returncode != 0:
        raise SystemExit(f"{program} {' '.join(arguments)} failed: {(result.stdout + result.stderr).decode('latin1')[-800:]}")
    return result


def write_wav(path, rate, channels):
    """channels: one list of samples in -1..1 for each channel."""
    frames = bytearray()
    for samples in zip(*channels):
        for value in samples:
            frames += struct.pack("<h", max(-32768, min(32767, int(round(value * 32767)))))
    with wave.open(str(path), "wb") as out:
        out.setnchannels(len(channels))
        out.setsampwidth(2)
        out.setframerate(rate)
        out.writeframes(bytes(frames))


def music(rate, channels, seconds=SECONDS, seed=1):
    """A chord with decaying notes and noise, with energy up to 0.45 of the sample rate."""
    notes = (220.0, 277.2, 329.6, 440.0, 554.4, 659.3)
    out = []
    for channel in range(channels):
        noise = random.Random(seed + channel)
        samples = []
        previous = 0.0
        for n in range(rate * seconds):
            t = n / rate
            envelope = math.exp(-3.0 * (t % 0.5))
            value = 0.0
            for k, note in enumerate(notes):
                value += math.sin(2 * math.pi * note * (1 + channel * 0.003) * t + k) * 0.05
            white = noise.uniform(-1, 1)
            value = value * envelope + (white - previous) * 0.05 * envelope + white * 0.02
            previous = white
            samples.append(value)
        out.append(samples)
    return out


def bursts(rate, channels, seconds=SECONDS):
    """Noise bursts of 20 ms every 0.2 s over a quiet tone, for transition blocks."""
    out = []
    for channel in range(channels):
        noise = random.Random(7 + channel)
        samples = []
        for n in range(rate * seconds):
            t = n / rate
            value = 0.01 * math.sin(2 * math.pi * 440 * t)
            white = noise.uniform(-1, 1)
            if (t % 0.2) < 0.02:
                value += white * 0.5
            samples.append(value)
        out.append(samples)
    return out


def sines(rate, channels, seconds=SECONDS):
    """Sines at 12, 14, 16 and 18 kHz with weak noise beside them."""
    out = []
    for channel in range(channels):
        noise = random.Random(11 + channel)
        out.append([sum(math.sin(2 * math.pi * f * n / rate) for f in (12000, 14000, 16000, 18000)) * 0.1
                    + noise.uniform(-0.002, 0.002) for n in range(rate * seconds)])
    return out


def dense(rate, channels, seconds=3):
    """Short noise bursts over a loud chord and low noise, so that the core fills its largest frames at 128 kbit/s and lamepv.exe leaves
    PlusV frames out."""
    out = []
    for channel in range(channels):
        noise = random.Random(10 + channel)
        samples = []
        low = 0.0
        for n in range(rate * seconds):
            x = n / rate
            value = noise.uniform(-1, 1) * (0.9 if (x % 0.11) < 0.012 else 0.05)
            low = 0.5 * low + 0.5 * noise.uniform(-1, 1)
            if (x % 0.7) > 0.35:
                value += low * 0.5
            for k in range(1, 25):
                value += 0.015 * math.sin(2 * math.pi * (173.1 * k * (1 + 0.013 * channel)) * x + k * k)
            samples.append(max(-1.0, min(1.0, value)))
        out.append(samples)
    return out


# Name, sample rate, channels, signal and lamepv.exe's arguments.
ENCODES = (
    ("external-plusv-44k-stereo-cbr64", 44100, 2, music, ("-b", "64")),
    ("external-plusv-44k-mono-cbr48", 44100, 1, music, ("-b", "48")),
    ("external-plusv-48k-stereo-cbr64", 48000, 2, music, ("-b", "64")),
    ("external-plusv-32k-stereo-cbr56", 32000, 2, music, ("-b", "56")),
    ("external-plusv-44k-bursts-cbr64", 44100, 2, bursts, ("-b", "64")),
    ("external-plusv-44k-sines-cbr64", 44100, 2, sines, ("-b", "64")),
    ("external-plusv-44k-stereo-cbr128", 44100, 2, dense, ("-b", "128")),
    ("external-plusv-44k-stereo-input-mono-core", 44100, 2, music, ("-m", "m", "-b", "48")),
)


def encode(programs, rate, channels, signal, arguments, directory):
    source = directory / "in.wav"
    write_wav(source, rate, signal(rate, channels))
    run(programs, "lamepv.exe", [*arguments, "in.wav", "out.mp3"], directory)
    output = directory / "out.mp3"
    if not output.exists() or output.stat().st_size == 0:
        raise SystemExit(f"lamepv.exe {' '.join(arguments)} wrote nothing")
    return output.read_bytes()


def deinterleave(programs, data, directory):
    (directory / "a.mp3").write_bytes(data)
    run(programs, "deinterleave.exe", ["a.mp3", "a.pv"], directory, check=False)
    blocks = directory / "a.pv"
    return blocks.read_bytes() if blocks.exists() else b""


def full_rate(programs, temp):
    """plusv.exe -b 3 (full rate) over a LAME encode at 44.1 kHz without a bit reservoir: each frame's side information and main data as LAME
    wrote them, then the frame's two blocks, in a frame of 192 kbit/s so that they fit."""
    write_wav(temp / "in.wav", 44100, music(44100, 2, 1))
    run(programs, "plusv.exe", ["-b", "3", "in.wav", "low.wav", "blocks.bin"], temp, check=False)  # it returns a failure though it wrote the blocks
    run(programs, "lame.exe", ["-b", "128", "--nores", "-t", "in.wav", "core.mp3"], temp)
    blocks = plusv_blocks.split_blocks((temp / "blocks.bin").read_bytes())
    core = (temp / "core.mp3").read_bytes()
    out = bytearray()
    at = 0
    for i in range(len(blocks) // 2):
        header = core[at:at + 4]
        assert header[0] == 0xFF and header[1] == 0xFB, at
        length = 144 * 128000 // 44100 + ((header[2] >> 1) & 1)
        side = core[at + 4:at + 36]
        bits = int.from_bytes(side, "big")
        assert bits >> (256 - 9) == 0
        # main_data_begin (9), private bits (3), scfsi (8), then 59 bits for each granule and channel that start with part2_3_length (12).
        used = sum((bits >> (256 - 20 - 59 * k - 12)) & 0xFFF for k in range(4))
        main = core[at + 36:at + 36 + (used + 7) // 8]
        at += length
        head = bytes([0xFF, 0xFB, 11 << 4, header[3]])
        size = 144 * 192000 // 44100
        body = side + main + blocks[2 * i] + blocks[2 * i + 1]
        assert len(body) <= size - 4, (i, len(body))
        out += head + body + b"\x55" * (size - 4 - len(body))
    return bytes(out)


# What each fixture is and covers, and the findings it raises besides mpeg-audio.mp3v.
ABOUT = {
    "external-plusv-44k-stereo-cbr64": ("a chord with decaying notes, noise and clicks", "the usual case: fat and lean blocks, six noise bands", ()),
    "external-plusv-44k-mono-cbr48": ("the same signal in one channel", "one channel", ()),
    "external-plusv-48k-stereo-cbr64": ("the same signal at 48 kHz", "five noise bands", ()),
    "external-plusv-32k-stereo-cbr56": ("the same signal at 32 kHz", "384-sample blocks, three per frame, seven noise bands", ()),
    "external-plusv-44k-bursts-cbr64": ("short noise bursts", "transition blocks", ()),
    "external-plusv-44k-sines-cbr64": ("sines at 12, 14, 16 and 18 kHz", "four active sines", ()),
    "external-plusv-44k-stereo-cbr128": ("bursts over a loud chord and noise", "frames without PlusV data, which the core's full frames leave",
                                          ("mpeg-audio.mp3v-data-missing", "mpeg-audio.main-data-overflow")),
    "external-plusv-44k-stereo-input-mono-core": ("a stereo signal", "a mono core with PlusV data of two channels, which the specification forbids",
                                                  ("mpeg-audio.mp3v-channels-mismatch",)),
}


def encoder_of(data, frame_count, tool):
    """The settings the manifest states, read from the first frame's header."""
    header = data[:4]
    version = "1" if header[1] & 0x18 == 0x18 else "2"
    mode = ("Stereo", "Joint stereo", "Dual channel", "Mono")[header[3] >> 6]
    rate = {"1": (44100, 48000, 32000), "2": (22050, 24000, 16000)}[version][(header[2] >> 2) & 3]
    return {"tool": tool, "info_frame": False, "version": version, "layer": 3, "sample_rate": rate, "channel_mode": mode}


def decisions_of(frame_segments, mono):
    """The decisions of a file an encoder wrote, where nothing is broken: a frame without data makes the lean frames after it wait for a fat block, and
    data for another channel count than the core's are decoded nowhere (lamepv.exe -m m)."""
    letters = []
    waiting = True
    differ = False
    for segment in frame_segments:
        if segment is None:
            letters.append("W")
            waiting = True
            continue
        if len(segment) < 3 or segment.strip(b"U") == b"" or segment.strip(b"\0") == b"":
            letters.append("N")
            waiting = True
            continue
        if segment[:4] == plusv_blocks.SYNC:
            waiting = False
            # fChannels after the sync word, version, length, bands and step (4.1.1).
            differ |= ((int.from_bytes(segment[:8], "big") >> (63 - 47)) & 7) != (1 if mono else 2)
        letters.append("W" if waiting else "D")
    return "".join(letters).replace("D", "C") if differ else "".join(letters)


def write_manifest(name, data, description, tool, findings):
    packets = make_external_mpeg_fixtures.ffprobe_packets(OUT / f"{name}.mp3")
    encoder = encoder_of(data, len(packets), tool)
    frame_segments = plusv_manifest.segments(data, packets)
    plusv = plusv_manifest.values(decisions_of(frame_segments, encoder["channel_mode"] == "Mono"), frame_segments)
    result = plusv_manifest.manifest(data, description, encoder, ["mpeg-audio.mp3v", *findings], packets=packets, plusv=plusv)
    result["crosscheck"] = False
    (OUT / f"{name}.expected.json").write_text(json.dumps(result, indent=1, ensure_ascii=False) + "\n", encoding="utf-8", newline="\n")


def main():
    programs = fetch()
    OUT.mkdir(parents=True, exist_ok=True)
    for name, rate, channels, signal, arguments in ENCODES:
        with tempfile.TemporaryDirectory() as temp:
            data = encode(programs, rate, channels, signal, arguments, pathlib.Path(temp))
        (OUT / f"{name}.mp3").write_bytes(data)
        source, covers, findings = ABOUT[name]
        write_manifest(name, data, f"lamepv.exe {' '.join(arguments)} (lamepv.exe 1.0 with plusv.exe 1.10 and LAME 3.90) on {source}, {rate} Hz, {channels} channels. Covers {covers}.",
                       "VLSI Solution's lamepv.exe 1.0 with plusv.exe 1.10", findings)
        print(name, hashlib.sha256(data).hexdigest()[:16])
    with tempfile.TemporaryDirectory() as temp:
        data = full_rate(programs, pathlib.Path(temp))
    name = "external-plusv-44k-full-rate"
    (OUT / f"{name}.mp3").write_bytes(data)
    write_manifest(name, data, "Full-rate MP3+V: the blocks of plusv.exe -b 3 after the main data of each frame of a LAME 3.90 encode (-b 128 --nores -t) of a chord with noise and "
                   "clicks, 44100 Hz, stereo, in frames of 192 kbit/s; plusv_tool.py builds it, since the package writes no full-rate MP3.",
                   "VLSI Solution's plusv.exe 1.10 and LAME 3.90, muxed by scripts/fixtures/plusv_tool.py", ())
    print(name, hashlib.sha256(data).hexdigest()[:16])


if __name__ == "__main__":
    main()
