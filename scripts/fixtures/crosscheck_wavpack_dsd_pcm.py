#!/usr/bin/env python3
"""Black-box cross-check of the DSD to PCM conversion (docs/design/dsd-to-pcm.md, "Checks") on the modulator fixtures
external-dsd-64-modulator-2s.wv and external-dsd-128-modulator-2s.wv, with wvunpack --raw-pcm (libwavpack, 24-bit PCM at the bit rate over 8;
CI installs wvunpack 5.9.0 from Ubuntu 26.04, the manifests were made with 5.6.0) and FFmpeg's decode of the same file. For the left channel it asserts:

  - the 1 kHz sine of the first 0.8 s (input amplitude 0.5) reads 0.5 within 0.005 dB in each tool (measured: 0.001 dB; the analyzer's converter reads
    0.5000004 in DsdModulatorTests, so the tools and the analyzer agree through the closed form);
  - the stretch of 0x55 (0.85 to 1.05 s) reads under -120 dBFS in each tool (measured: exact zeros, as the analyzer's converter gives);
  - the rms of the whole file in 0 to 20 kHz agrees between the tools and the analyzer within 0.1 dB (measured: 0.02 dB; the analyzer's figure comes from the average spectrum
    in the committed golden of the first fixture, whose rows are kept whole: its row powers times the bins of a row over 1.5, summed to 20 kHz, over 2).
No code of any of the tools is read. Needs numpy, wvunpack, ffmpeg and ffprobe."""
import json
import pathlib
import subprocess
import sys
import tempfile

import numpy as np

ROOT = pathlib.Path(__file__).resolve().parents[2]
WAVPACK = ROOT / "tests" / "fixtures" / "wavpack"
FILES = {"external-dsd-64-modulator-2s": 2822400, "external-dsd-128-modulator-2s": 5644800}
TONE_DB = 0.005
SILENCE_DBFS = -120.0
RMS_DB = 0.1


def tone(x, rate, start, stop, f=1000.0):
    seg = x[int(start * rate):int(stop * rate)]
    t = np.arange(len(seg)) / rate
    return 2 * abs(np.sum(seg * np.exp(-2j * np.pi * f * t))) / len(seg)


def band_rms(x, rate, top=20000.0):
    spectrum = np.fft.rfft(x)
    freqs = np.fft.rfftfreq(len(x), 1 / rate)
    spectrum[freqs > top] = 0
    return np.sqrt(2 * np.sum(np.abs(spectrum[1:]) ** 2) / len(x) ** 2 + (abs(spectrum[0]) / len(x)) ** 2 * 0)


def analyzer_rms(name):
    """The analyzer's rms of the left channel in 0 to 20 kHz, from its average spectrum in the committed golden (rows in tenths of a dB)."""
    golden = json.loads((WAVPACK / f"{name}.measure.json").read_text())["measurements"]
    spectrum = golden["spectrum"]
    if not isinstance(spectrum["rows"]["perChannel"][0], list):
        return None
    rows = np.array(spectrum["rows"]["perChannel"][0], dtype=float) / spectrum["rows"]["valuesPerUnit"]
    rate = golden["sampleRate"]
    width = rate / 2 / 512
    power = 0.0
    for r, level in enumerate(rows):
        if level <= -3000:
            continue
        overlap = max(0.0, min(20000.0, (r + 1) * width) - r * width) / width
        power += overlap * 10 ** (level / 10) * spectrum["binsPerRow"] / 1.5
    return np.sqrt(power / 2)


def ffprobe_rate(path):
    out = subprocess.run(["ffprobe", "-v", "error", "-select_streams", "a:0", "-show_entries", "stream=sample_rate", "-of", "csv=p=0", str(path)], check=True, capture_output=True, text=True)
    return int(out.stdout.strip())


def check(name, bit_rate):
    path = WAVPACK / f"{name}.wv"
    with tempfile.TemporaryDirectory() as work:
        raw = pathlib.Path(work) / "o.pcm"
        subprocess.run(["wvunpack", "-y", "-q", "--raw-pcm", "-o", str(raw), str(path)], check=True, capture_output=True)
        wv = np.frombuffer(raw.read_bytes(), dtype=np.uint8).reshape(-1, 3)
        v = (wv[:, 0].astype(np.int32) | (wv[:, 1].astype(np.int32) << 8) | (wv[:, 2].astype(np.int32) << 16))
        v = np.where(v >= 1 << 23, v - (1 << 24), v).reshape(-1, 2)[:, 0] / float(1 << 23)
        out = pathlib.Path(work) / "f.f32"
        subprocess.run(["ffmpeg", "-y", "-loglevel", "error", "-i", str(path), "-f", "f32le", "-ac", "2", str(out)], check=True, capture_output=True)
        ff = np.frombuffer(out.read_bytes(), dtype="<f4").reshape(-1, 2)[:, 0].astype(np.float64)
        ff_rate = ffprobe_rate(path)
    reference = analyzer_rms(name)
    ok = True
    for label, x, rate in (("wvunpack --raw-pcm", v, bit_rate / 8), ("ffmpeg", ff, ff_rate)):
        db = 20 * np.log10(tone(x, rate, 0.1, 0.7) / 0.5)
        silence = x[int(0.85 * rate):int(1.05 * rate)]
        floor = 20 * np.log10(max(np.sqrt(np.mean(silence ** 2)), 1e-12))
        text = f"{name}: {label} at {rate:.0f} Hz: 1 kHz sine {db:+.4f} dB against 0.5, 0x55 stretch {floor:.1f} dBFS"
        good = abs(db) <= TONE_DB and floor < SILENCE_DBFS
        if reference is not None:
            rms_db = 20 * np.log10(band_rms(x, rate) / reference)
            text += f", rms in 0 to 20 kHz {rms_db:+.3f} dB against the analyzer's"
            good &= abs(rms_db) <= RMS_DB
        ok &= bool(good)
        print(f"{text}: {'ok' if good else 'FAIL'}")
    return ok


def main():
    return 0 if all([check(n, r) for n, r in FILES.items()]) else 1


if __name__ == "__main__":
    sys.exit(main())
