#!/usr/bin/env python3
"""Cross-checks the MP3+V decoder against VLSI Solution's plusv.exe (docs/design/mp3v.md, "Cross-check with the program").

    python3 scripts/fixtures/check_plusv.py

Run by hand, since it needs Wine (and numpy). plusv.exe gets the blocks of a fixture and Encspect's own core rounded to 16 bits (PcmDump --core), so that the two differ in the
high band and the upsampling only; its output is shifted by the 4 samples between the two delays. The program's noise is recorded with crafted blocks over a silent core and handed
to Encspect's decoder (PcmDump --plusv-noise), which takes the noise out of the comparison; with Encspect's own noise each band's power is compared. Nothing of the program's output
is committed. Build Encspect.PcmDump (Release) first.
"""

import json
import pathlib
import struct
import subprocess
import sys
import tempfile
import wave

import numpy as np

import make_plusv_fixtures as handbuilt
import plusv_blocks as blocks
import plusv_tool

ROOT = pathlib.Path(__file__).resolve().parents[2]
FIXTURES = ROOT / "tests" / "fixtures" / "mpeg-audio" / "mp3v"
DUMP = ROOT / "tests" / "Encspect.PcmDump" / "bin" / "Release" / "net10.0" / "Encspect.PcmDump.dll"
# The program's delay at the output rate less Encspect's.
SHIFT = 4
# Below level 188 the program's noise is this much louder than the formula of 4.1.1 gives from its own noise at 188 (measured: the same factor at any level).
PROGRAM_NOISE_GAIN = 1.00095
# Largest and RMS difference in LSB of 16 bits with the program's noise, and the band power with Encspect's own over ten seconds, in dB. The RMS bar is that of the loudest
# fixture, four loud sines, where the two upsamplers' taps differ most.
LARGEST = 12.0
RMS = 2.0
BAND = 0.5

HALF_RATE = ("external-plusv-44k-stereo-cbr64", "external-plusv-44k-mono-cbr48", "external-plusv-48k-stereo-cbr64", "external-plusv-32k-stereo-cbr56",
             "external-plusv-44k-bursts-cbr64", "external-plusv-44k-sines-cbr64", "handbuilt-plusv-sines-alone")


def dump(temp, path, *options):
    """Encspect's decode of the file as (rate, samples by channel) in -1..1."""
    out = pathlib.Path(tempfile.mkdtemp(dir=temp))
    subprocess.run(["dotnet", str(DUMP), *options, str(out), str(path)], check=True, capture_output=True)
    description = json.loads(next(out.glob("*.pcm.json")).read_text())
    stream = description["streams"][0]
    assert stream["format"] == "float32", stream["format"]
    x = np.fromfile(out / stream["pcm"], "<f4").reshape(-1, stream["channels"]).astype(float)
    assert len(stream["runs"]) == 1 and stream["runs"][0][0] == 0, f"{path}: the decode has gaps"
    return stream["sampleRate"], x


def read_wav(path):
    data = path.read_bytes()
    fmt = data.index(b"fmt ")
    _, channels, rate, _, _, bits = struct.unpack("<HHIIHH", data[fmt + 8:fmt + 24])
    at = data.index(b"data", fmt) + 8
    count = (len(data) - at) // (channels * bits // 8) * channels
    x = np.frombuffer(data, {16: "<i2", 32: "<i4"}[bits], count, at)
    return rate, x.reshape(-1, channels).astype(float) / (1 << (bits - 1))


def write_wav(path, rate, x):
    with wave.open(str(path), "wb") as out:
        out.setnchannels(x.shape[1])
        out.setsampwidth(2)
        out.setframerate(rate)
        out.writeframes(np.clip(np.round(x * 32768), -32768, 32767).astype("<i2").tobytes())


def program(temp, programs, rate, core, pv):
    """plusv.exe's decode of a core and a run of blocks."""
    directory = pathlib.Path(tempfile.mkdtemp(dir=temp))
    write_wav(directory / "c.wav", rate, core)
    (directory / "p.pv").write_bytes(pv)
    plusv_tool.run(programs, "plusv.exe", ["-d", "c.wav", "o.wav", "p.pv"], directory, check=False)
    return read_wav(directory / "o.wav")[1]


def record_noise(temp, programs, samples):
    """The program's noise of each band at the level of a sine of amplitude one quarter, per sample at half the output rate, as far as `samples`."""
    bands = []
    frames = samples // 576 + 2
    for band in range(7):
        noise = [[47 if b == band else 0 for b in range(7)]]
        run = bytearray()
        counter = 1
        for index in range(2 * frames):
            if index % 66 == 0:
                run += blocks.fat(7, 0, 1, noise=noise)
                counter = 1
            else:
                run += blocks.lean(counter, 0, noise_diffs=[[0] * 7])
                counter = (counter + 1) % 3
        y = program(temp, programs, 22050, np.zeros((576 * frames, 1)), bytes(run))
        # The program delays by 67 output samples, so that its noise sample n is output sample 67 + 2n.
        bands.append(y[67::2, 0][:samples])
    return np.array(bands)


def lsb(a, b):
    d = (a - b) * 32768
    return float(np.abs(d).max()), float(np.sqrt((d ** 2).mean()))


def clipped(core, scale, n):
    """The output samples near a core sample at full scale: plusv.exe gets the core clipped to 16 bits, Encspect's decoder keeps it as it is."""
    at = np.nonzero((np.abs(core) >= 32767 / 32768).any(axis=1))[0]
    mask = np.zeros(n, bool)
    for i in at:
        mask[max(0, scale * i - 8):scale * i + 160] = True
    return mask


def band_powers(y, bands):
    """The power of each of the output's bands fs/4 + fs/4 * n / 8 to fs/4 + fs/4 * (n + 1) / 8, over windows of 1,024 samples."""
    window = np.hanning(1024)
    spectrum = sum(np.abs(np.fft.rfft(y[i:i + 1024] * window)) ** 2 for i in range(0, len(y) - 1024, 512))
    return [spectrum[256 + 32 * b:288 + 32 * b].sum() for b in range(bands)]


def compare(ref, ours, skip=None):
    n = min(len(ref) - SHIFT, len(ours))
    keep = np.ones(n, bool) if skip is None else ~skip[:n]
    ours = np.clip(ours, -1, 32767 / 32768)
    return lsb(ref[SHIFT:SHIFT + n][keep], ours[:n][keep]), n


def blocks_of(programs, path, directory):
    """deinterleave.exe's blocks of a file, without the filler it takes for a block after a last frame with fewer blocks."""
    run = blocks.split_blocks(plusv_tool.deinterleave(programs, path.read_bytes(), directory))
    while run and set(run[-1]) == {0x55}:
        run.pop()
    return b"".join(run)


def band_check(temp, programs, rate, channels):
    """The largest difference in band power, in dB, between the program's decode and Encspect's with its own noise, over a ten second encode. A band that lies 10 dB or
    more below its neighbor is left out: what leaks into it from there, more with the program's filters, decides its power."""
    directory = pathlib.Path(tempfile.mkdtemp(dir=temp))
    path = directory / "long.mp3"
    bitrate = {32000: "56"}.get(rate, "64" if channels == 2 else "48")
    path.write_bytes(plusv_tool.encode(programs, rate, channels, lambda r, c: plusv_tool.music(r, c, 10), ("-b", bitrate), directory))
    pv = blocks_of(programs, path, directory)
    core_rate, core = dump(temp, path, "--core")
    ref = program(temp, programs, core_rate, core, pv)
    _, own = dump(temp, path)
    n = min(len(ref) - SHIFT, len(own))
    bands = {48000: 5, 44100: 6, 32000: 7}[rate]
    powers = []
    for channel in range(own.shape[1]):
        a = band_powers(ref[SHIFT:SHIFT + n, channel], bands)
        b = band_powers(own[:n, channel], bands)
        for k in range(bands):
            if a[k] * 10 > max(a[max(0, k - 1):k + 2]):
                powers.append(10 * np.log10(b[k] / a[k]))
    return max(np.abs(powers))


def main():
    programs = plusv_tool.fetch()
    failures = []
    with tempfile.TemporaryDirectory(prefix="plusv-check-") as name:
        temp = pathlib.Path(name)
        noise = record_noise(temp, programs, 576 * 400)
        noise_file = temp / "noise.f64"
        (noise * PROGRAM_NOISE_GAIN).astype("<f8").tofile(noise_file)
        for fixture in HALF_RATE:
            path = FIXTURES / f"{fixture}.mp3"
            pv = blocks_of(programs, path, pathlib.Path(tempfile.mkdtemp(dir=temp)))
            rate, core = dump(temp, path, "--core")
            ref = program(temp, programs, rate, core, pv)
            output_rate, theirs = dump(temp, path, "--plusv-noise", str(noise_file))
            skip = clipped(core, output_rate // rate, len(theirs))
            # A last frame with fewer blocks than its count: the program ends it differently.
            run = blocks.split_blocks(pv)
            if len(run) % (3 if rate == 16000 else 2):
                skip[-1152 - SHIFT:] = True
            (largest, rms), _ = compare(ref, theirs, skip)
            print(f"{fixture}: program's noise: largest {largest:.2f} LSB, RMS {rms:.3f} LSB ({int(skip.sum())} samples left out)")
            if largest > LARGEST or rms > RMS:
                failures.append(fixture)
        for rate, channels in ((44100, 2), (44100, 1), (48000, 2), (32000, 2)):
            worst = band_check(temp, programs, rate, channels)
            print(f"{rate} Hz, {channels} channels, ten seconds, Encspect's noise: band power within {worst:.2f} dB")
            if worst > BAND:
                failures.append(f"band power {rate}/{channels}")
        # Full-rate: the high band alone over a silent core, since plusv.exe damages the core there.
        directory = pathlib.Path(tempfile.mkdtemp(dir=temp))
        plusv_tool.write_wav(directory / "in.wav", 44100, plusv_tool.music(44100, 2, 1))
        plusv_tool.run(programs, "plusv.exe", ["-b", "3", "in.wav", "low.wav", "blocks.bin"], directory, check=False)
        run = blocks.split_blocks((directory / "blocks.bin").read_bytes())
        silent = directory / "full.mp3"
        silent.write_bytes(blocks.stream([run[2 * i] + run[2 * i + 1] for i in range(len(run) // 2)], blocks.MPEG1))
        frames = len(run) // 2
        ref = program(temp, programs, 44100, np.zeros((1152 * frames, 2)), b"".join(run[:2 * frames]))
        _, theirs = dump(temp, silent, "--plusv-noise", str(noise_file))
        # The program's first output frame is damaged even over a silent core.
        first = np.zeros(len(theirs), bool)
        first[:1152] = True
        (largest, rms), _ = compare(ref, theirs, first)
        print(f"full-rate, high band alone: program's noise: largest {largest:.2f} LSB, RMS {rms:.3f} LSB")
        if largest > LARGEST or rms > RMS:
            failures.append("full-rate")
    if failures:
        sys.exit(f"outside the bars: {', '.join(failures)}")


if __name__ == "__main__":
    main()
