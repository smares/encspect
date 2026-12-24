"""VLSI Solution's PlusV 1.10 programs for Windows (2001), for the MP3+V fixtures.

    python3 scripts/fixtures/plusv_tool.py

plusv.exe encodes a WAV file to a low band WAV file and a run of PlusV blocks and decodes the two,
lamepv.exe writes MP3+V files (it runs plusv.exe and the LAME 3.90 beside it) and deinterleave.exe
takes the blocks out of an MP3+V file. They are 32-bit Windows console programs, run here with Wine
and only as black boxes; the package is fetched from Rarewares by its pinned SHA-256 and never
committed. Run as a script, this writes the encoder-written fixtures of
tests/fixtures/mpeg-audio/mp3v from signals this file generates; the manifests are in
make_plusv_fixtures.py. The programs' output is committed because CI has no Wine for them.
"""

import hashlib
import io
import math
import os
import pathlib
import random
import struct
import subprocess
import tempfile
import wave
import zipfile

import downloads

URL = "https://www.rarewares.org/rrw/files/mpeg/plusv110-win32bin.zip"
SHA256 = "61beb2e65d4a594320ee0fc7d6920d9426bfb2d02d6349c9f7586b2480e09b83"
PROGRAMS = ("plusv.exe", "lamepv.exe", "deinterleave.exe", "lame.exe")
WINE_PREFIX = pathlib.Path(tempfile.gettempdir()) / "encspect-wine"
ROOT = pathlib.Path(__file__).resolve().parents[2]
OUT = ROOT / "tests" / "fixtures" / "mpeg-audio" / "mp3v"
SECONDS = 2


def fetch():
    """Downloads the package, checks it and unpacks the four programs into a temporary directory."""
    directory = pathlib.Path(tempfile.mkdtemp(prefix="plusv-"))
    archive = directory / "plusv.zip"
    downloads.fetch([URL], SHA256, archive)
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


def main():
    programs = fetch()
    OUT.mkdir(parents=True, exist_ok=True)
    for name, rate, channels, signal, arguments in ENCODES:
        with tempfile.TemporaryDirectory() as temp:
            (OUT / f"{name}.mp3").write_bytes(encode(programs, rate, channels, signal, arguments, pathlib.Path(temp)))
        print(name, hashlib.sha256((OUT / f"{name}.mp3").read_bytes()).hexdigest()[:16])


if __name__ == "__main__":
    main()
