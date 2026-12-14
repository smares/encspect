#!/usr/bin/env python3
"""Third decoders on the reference decoders' differences (docs/design/official-decoder-crosschecks.md, "Third decoders").

    third_decoders.py usac [--work DIR] [--pcmdump CMD] [FILE ...]
    third_decoders.py aac  [--work DIR] [--pcmdump CMD] [FILE ...]
    third_decoders.py dts  [--work DIR] [--pcmdump CMD] [FILE ...]

For the files the cross-checks list against a reference decoder, runs a third decoder as a black box and prints, per file and channel, the distance of its output from the analyzer's and from
each reference's: the RMS of the difference in LSB of 16 bits, the RMS of the signal, and the distance over the signal in dB. The distance is taken at the lag (in samples) at which the
two outputs agree best, found within LAG_LIMIT, over the samples both have. Nothing here is a bound: agreement with a third decoder is weak evidence, and the script exits 0 whatever it finds.

- usac: FDK AAC 2.0.2 (fdk_third_pcm.c, built from the commit fdk_tool.py pins, a black box) and libxaac's test decoder on the xHE-AAC fixtures of crosscheck_usac_pcm.py's FIXTURE_DIFFERENCES.
- aac: oxideav-aac (OxideAV, MIT; a commit pinned below, built with oxideav_aac_pcm.rs) and libxaac's test decoder on the files of crosscheck_aac_pcm.py's LIBXAAC_DIFFERENCES.
- dts: oxideav-dts (OxideAV, MIT; a commit pinned below, built with oxideav_dts_pcm.rs) and libdca (dca_pcm.c) on the files of crosscheck_dts_pcm.py's HAND_BUILT_SKIP.

Sources and builds go to the download cache (.cache, or ENCSPECT_DOWNLOAD_CACHE); the analyzer's PCM comes from tests/Encspect.PcmDump (built Release).
"""

import argparse
import json
import os
import pathlib
import shlex
import shutil
import subprocess
import sys
import tempfile

import numpy

HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
ROOT = HERE.parents[1]
FIXTURES = ROOT / "tests" / "fixtures"
CACHE = pathlib.Path(os.environ.get("ENCSPECT_DOWNLOAD_CACHE") or ROOT / ".cache")
DEFAULT_PCMDUMP = f"dotnet {ROOT / 'tests' / 'Encspect.PcmDump' / 'bin' / 'Release' / 'net10.0' / 'Encspect.PcmDump.dll'}"
LAG_LIMIT = 4096


def analyzer_pcm(path, work, pcmdump):
    """(channels x samples array of floats at full scale 1.0, sample rate) of the analyzer's first decoded stream, or None."""
    dump = work / "dump"
    shutil.rmtree(dump, ignore_errors=True)
    subprocess.run(shlex.split(pcmdump) + [str(dump), str(path)], capture_output=True)
    manifests = sorted(dump.glob("*.pcm.json"))
    if not manifests:
        return None
    streams = json.loads(manifests[0].read_text())["streams"]
    if not streams or not streams[0].get("samples"):
        return None
    stream = streams[0]
    raw = numpy.fromfile(dump / stream["pcm"], dtype="<f4")
    channels = stream["channels"]
    return raw[:len(raw) // channels * channels].reshape(-1, channels).T.astype(numpy.float64), stream["sampleRate"]


def int16_pcm(data, channels):
    raw = numpy.frombuffer(data[:len(data) // 2 * 2], dtype="<i2")
    return raw[:len(raw) // channels * channels].reshape(-1, channels).T.astype(numpy.float64) / 32768.0


def wav_pcm(path):
    """(channels x samples floats at full scale 1.0, rate) of a 16-bit PCM WAVE file, or None."""
    data = pathlib.Path(path).read_bytes()
    if data[:4] != b"RIFF" or data[8:12] != b"WAVE":
        return None
    at, channels, rate = 12, 0, 0
    while at + 8 <= len(data):
        size = int.from_bytes(data[at + 4:at + 8], "little")
        if data[at:at + 4] == b"fmt ":
            channels = int.from_bytes(data[at + 10:at + 12], "little")
            rate = int.from_bytes(data[at + 12:at + 16], "little")
        if data[at:at + 4] == b"data":
            return (int16_pcm(data[at + 8:at + 8 + size], channels), rate) if channels else None
        at += 8 + size + (size & 1)
    return None


def best_lag(a, b):
    """The lag L (b[t + L] against a[t]) of the best agreement of the first channel's first LAG_WINDOW samples, by cross-correlation, refined by the RMS of the difference."""
    n = min(a.shape[1], b.shape[1], 1 << 17)
    x, y = a[0, :n], b[0, :n]
    size = 1 << (2 * n - 1).bit_length()
    corr = numpy.fft.irfft(numpy.fft.rfft(y, size) * numpy.conj(numpy.fft.rfft(x, size)), size)
    lags = list(range(-LAG_LIMIT, LAG_LIMIT + 1))
    scores = [corr[lag % size] for lag in lags]
    candidates = [lags[i] for i in numpy.argsort(scores)[-5:]]
    best = None
    for lag in candidates:
        d = distance(a, b, lag)
        if d is not None:
            total = sum(c[0] ** 2 for c in d)
            if best is None or total < best[0]:
                best = (total, lag)
    return best[1] if best else 0


def distance(a, b, lag):
    """Per channel (RMS of the difference in LSB, RMS of a in LSB, count) of b shifted by lag against a, or None where nothing overlaps."""
    start = max(0, -lag)
    end = min(a.shape[1], b.shape[1] - lag)
    if end - start < 64:
        return None
    channels = min(a.shape[0], b.shape[0])
    result = []
    for c in range(channels):
        x = a[c, start:end] * 32768.0
        y = b[c, start + lag:end + lag] * 32768.0
        result.append((float(numpy.sqrt(numpy.mean((x - y) ** 2))), float(numpy.sqrt(numpy.mean(x ** 2))), end - start))
    return result


def compare(name, outputs):
    """outputs: {decoder name: (channels x samples, rate) or None}. Prints each pair's distance per channel."""
    names = [n for n, v in outputs.items() if v is not None]
    for n, v in outputs.items():
        if v is None:
            print(f"  {n}: no output")
    for i, first in enumerate(names):
        for second in names[i + 1:]:
            a, b = outputs[first][0], outputs[second][0]
            lag = best_lag(a, b)
            d = distance(a, b, lag)
            if d is None:
                print(f"  {first} / {second}: nothing to compare")
                continue
            cells = []
            for c, (rms, signal, _) in enumerate(d):
                db = 20 * numpy.log10(signal / rms) if rms > 0 and signal > 0 else float("inf")
                cells.append(f"ch{c} {rms:.2f} LSB ({db:.0f} dB under {signal:.0f})")
            print(f"  {first} / {second}: lag {lag:+d}, " + "; ".join(cells))
    sys.stdout.flush()


# ---- usac ----

def usac_files():
    import crosscheck_usac_pcm as usac
    return [FIXTURES / "aac" / n if (FIXTURES / "aac" / n).exists() else FIXTURES / "mp4" / n for n in sorted(usac.FIXTURE_DIFFERENCES)]


def build_fdk():
    import fdk_tool
    root = CACHE / "fdk-aac-decoder"
    library = root / "fdk-aac" / "build"
    if not (library / "libfdk-aac.so").exists():
        root.mkdir(parents=True, exist_ok=True)
        fdk_tool.clone(fdk_tool.FDK_REPOSITORY, fdk_tool.FDK_COMMIT, root / "fdk-aac")
        subprocess.run(["cmake", "-S", str(root / "fdk-aac"), "-B", str(library), "-DCMAKE_BUILD_TYPE=Release", "-DBUILD_SHARED_LIBS=ON", "-DBUILD_PROGRAMS=OFF"], check=True, capture_output=True)
        subprocess.run(["cmake", "--build", str(library), "-j2"], check=True, capture_output=True)
        include = root / "include" / "fdk-aac"
        include.mkdir(parents=True, exist_ok=True)
        for header in [*(root / "fdk-aac").glob("libAACdec/include/*.h"), *(root / "fdk-aac").glob("libSYS/include/*.h")]:
            (include / header.name).write_bytes(header.read_bytes())
    binary = root / "fdk_third_pcm"
    source = HERE / "fdk_third_pcm.c"
    if not binary.exists() or binary.stat().st_mtime < source.stat().st_mtime:
        subprocess.run(["gcc", "-O2", "-w", f"-I{root / 'include'}", str(source), f"-L{library}", "-lfdk-aac", "-o", str(binary)], check=True)
    return binary, library


def run_usac(files, work, pcmdump):
    import crosscheck_aac_pcm as aac
    import libxaac_tool
    xaacdec = libxaac_tool.build(CACHE / "libxaac")
    fdk, library = build_fdk()
    for path in files:
        print(path.name)
        mine = analyzer_pcm(path, work, pcmdump)
        raw, meta = aac.er_inputs(path, work)
        wav = work / "xaac.wav"
        wav.unlink(missing_ok=True)
        subprocess.run([str(xaacdec), f"-ifile:{raw}", f"-imeta:{meta}", f"-ofile:{wav}", "-mp4:1", "-pcmsz:16", "-peak_limiter_off:1"], capture_output=True)
        xaac = wav_pcm(wav) if wav.exists() else None
        tsv = work / "units.tsv"
        tsv.write_bytes(subprocess.run([sys.executable, str(HERE / "unit_list.py"), "--tsv", str(path)], capture_output=True).stdout)
        out = work / "fdk.pcm"
        out.unlink(missing_ok=True)
        info = subprocess.run([str(fdk), str(path), str(tsv), str(out)], capture_output=True, text=True, env={"LD_LIBRARY_PATH": str(library)})
        third = None
        if mine and out.exists() and out.stat().st_size:
            third = (int16_pcm(out.read_bytes(), mine[0].shape[0]), mine[1])
        print(f"  FDK: {info.stdout.strip()}")
        compare(path.name, {"analyzer": mine, "libxaac": xaac, "FDK": third})


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("part", choices=["usac", "aac", "dts"])
    parser.add_argument("files", nargs="*", type=pathlib.Path)
    parser.add_argument("--pcmdump", default=DEFAULT_PCMDUMP)
    parser.add_argument("--work", type=pathlib.Path)
    args = parser.parse_args(argv)
    with tempfile.TemporaryDirectory() as temporary:
        work = args.work or pathlib.Path(temporary)
        work.mkdir(parents=True, exist_ok=True)
        if args.part == "usac":
            run_usac(args.files or usac_files(), work, args.pcmdump)
        else:
            import third_decoders_oxideav
            third_decoders_oxideav.run(args.part, args.files, work, args.pcmdump, sys.modules[__name__])
    return 0


if __name__ == "__main__":
    sys.exit(main())
