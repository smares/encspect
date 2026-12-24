#!/usr/bin/env python3
"""Writes the encoder-made WavPack fixtures in tests/fixtures/wavpack (external-*.wv, and *.wvc for the
hybrid ones that have a correction file).

They come from wavpack 5.6.0 of Ubuntu 24.04 (the wavpack package, libwavpack 5.6.0, the version of
the pinned source wavpack_tool.py lists): lossless 8, 16, 24 and 32-bit integer and 32-bit floating
point, mono, stereo and multichannel with a channel mask, hybrid with and without a correction file at
several bitrates (among them targets below the lowest the encoder stores), every speed mode and extra processing level, joint stereo and left/right, high and
non-standard sample rates, DSD from a DSF file, an APEv2 tag, an MD5 digest, a RIFF header with chunks
before and after the audio, and AIFF and CAF sources. The inputs are deterministic signals written by
wavpack_signal.py.

FFmpeg 6.1's native WavPack encoder and its wv muxer write the others (FFMPEG_FIXTURES): a stream of version
0x410 with neither a new config block nor block checksums, and an APEv2 tag whose "encoder" item names
Lavf, which the analyzer weighs against the blocks.

The encoder's output depends on its version, so the files are committed and --manifests-only
recomputes the manifests from them without the encoder. Each manifest is worked out by
wavpack_model.py from the file, plus the encoder and its settings and the findings the analyzer must
report. crosscheck_wavpack_fixtures.py confirms them with wvunpack, ffprobe and libwavpack's own
reading of every block.
"""

import json
import pathlib
import shutil
import struct
import subprocess
import sys
import tempfile

import flac_signal as flac_sig
import wavpack_model as m
import wavpack_signal as sig

ROOT = pathlib.Path(__file__).resolve().parents[2]
OUT = ROOT / "tests" / "fixtures" / "wavpack"

SHORT = 24000
LIST_CHUNK = sig.chunk(b"LIST", b"INFOISFT" + (12).to_bytes(4, "little") + b"Lavf60.16.100\0" + b"\0")
BEXT = sig.chunk(b"bext", bytes(602))

# name: (input, wavpack arguments, files); an input is (kind, parameters). files lists what the encoder
# writes: the main file always, and the correction file when it creates one.
FIXTURES = {
    "silence-16-in-24-merge-blocks": (("silence-16-in-24", 44100, 2, 46000), ["--blocksize=512", "--merge-blocks"], ["wv"]),
    # The samples lossyWAV 1.4.2 wrote (standard preset, a noise floor at -100 dBFS: tests/fixtures/flac/external-lossyflac-floor-44k.flac) as a WAVE file without
    # the fact chunk, so the file holds no marker: only the counts of zero bits can name lossyWAV. Blocks of whole multiples of 512 samples, as the lossyWAV
    # fixtures with the marker (docs/formats/wavpack.md, "Wasted Bits").
    "lossywav-floor-44k-merge-blocks": (("lossywav", 44100, 2, 24, 44223), ["--blocksize=512", "--merge-blocks"], ["wv"]),
    "lossless-16-stereo": (("wav", 44100, 2, 16, SHORT), [], ["wv"]),
    "lossless-16-stereo-blocks": (("wav", 44100, 2, 16, SHORT), ["--blocksize=2048"], ["wv"]),
    "lossless-16-stereo-small-blocks": (("wav", 44100, 2, 16, SHORT), ["--blocksize=1000"], ["wv"]),
    "lossless-16-mono": (("wav", 44100, 1, 16, SHORT), [], ["wv"]),
    "lossless-8-stereo": (("wav", 44100, 2, 8, SHORT), [], ["wv"]),
    "lossless-24-stereo": (("wav", 44100, 2, 24, SHORT), [], ["wv"]),
    "lossless-32-stereo": (("wav", 44100, 2, 32, SHORT), [], ["wv"]),
    "lossless-float-stereo": (("float", 44100, 2, SHORT), [], ["wv"]),
    "lossless-float-mono-48k": (("float", 48000, 1, SHORT), [], ["wv"]),
    "lossless-51-16": (("wav", 48000, 6, 16, SHORT, 0x3F), [], ["wv"]),
    "lossless-71-16": (("wav", 48000, 8, 16, 12000, 0x63F), [], ["wv"]),
    "lossless-3ch-unassigned": (("wav", 44100, 3, 16, SHORT, 0), [], ["wv"]),
    "lossless-4ch-two-unassigned": (("wav", 44100, 4, 16, 12000, 0), ["--channel-order=FL,FR,..."], ["wv"]),
    "lossless-16-stereo-md5": (("wav", 44100, 2, 16, SHORT), ["-m"], ["wv"]),
    "lossless-16-stereo-md5-small-blocks": (("wav", 44100, 2, 16, SHORT), ["-m", "--blocksize=1000"], ["wv"]),
    "lossless-16-mono-md5": (("wav", 44100, 1, 16, SHORT), ["-m"], ["wv"]),
    "lossless-8-stereo-md5": (("wav", 44100, 2, 8, SHORT), ["-m"], ["wv"]),
    "lossless-24-stereo-md5": (("wav", 44100, 2, 24, SHORT), ["-m"], ["wv"]),
    "lossless-32-stereo-md5": (("wav", 44100, 2, 32, SHORT), ["-m"], ["wv"]),
    "lossless-float-stereo-md5": (("float", 44100, 2, SHORT), ["-m"], ["wv"]),
    "lossless-51-16-md5": (("wav", 48000, 6, 16, SHORT, 0x3F), ["-m"], ["wv"]),
    "lossless-16-stereo-chunks": (("wav", 44100, 2, 16, SHORT, None, BEXT, LIST_CHUNK), [], ["wv"]),
    "lossless-16-stereo-no-wrapper": (("wav", 44100, 2, 16, SHORT), ["-r"], ["wv"]),
    "hybrid-lossy-b4": (("wav", 44100, 2, 16, SHORT), ["-b4"], ["wv"]),
    "hybrid-b4-correction": (("wav", 44100, 2, 16, SHORT), ["-b4", "-c"], ["wv", "wvc"]),
    "hybrid-b4-md5": (("wav", 44100, 2, 16, SHORT), ["-b4", "-m"], ["wv"]),
    "hybrid-b4-correction-md5": (("wav", 44100, 2, 16, SHORT), ["-b4", "-c", "-m"], ["wv"]),
    "hybrid-b4-correction-md5-pair": (("wav", 44100, 2, 16, SHORT), ["-b4", "-c", "-m"], ["wv", "wvc"]),
    "hybrid-mono-b3-md5": (("wav", 44100, 1, 16, SHORT), ["-b3", "-m"], ["wv"]),
    "hybrid-mono-b3": (("wav", 44100, 1, 16, SHORT), ["-b3"], ["wv"]),
    "hybrid-mono-b3-correction": (("wav", 44100, 1, 16, SHORT), ["-b3", "-c"], ["wv", "wvc"]),
    "hybrid-kbps-b256": (("wav", 44100, 2, 16, SHORT), ["-b256"], ["wv"]),
    "hybrid-24-b8-correction": (("wav", 44100, 2, 24, SHORT), ["-b8", "-c"], ["wv", "wvc"]),
    "hybrid-32-b12-correction": (("wav", 44100, 2, 32, SHORT), ["-b12", "-c"], ["wv", "wvc"]),
    "hybrid-32-b12": (("wav", 44100, 2, 32, SHORT), ["-b12"], ["wv"]),
    "hybrid-float-b8-correction": (("float", 44100, 2, SHORT), ["-b8", "-c"], ["wv", "wvc"]),
    "hybrid-51-b3-correction": (("wav", 48000, 6, 16, SHORT, 0x3F), ["-b3", "-c"], ["wv", "wvc"]),
    "hybrid-b4-maximum": (("wav", 44100, 2, 16, SHORT), ["-b4", "-cc"], ["wv", "wvc"]),
    "hybrid-b2": (("wav", 44100, 2, 16, SHORT), ["-b2"], ["wv"]),
    "hybrid-false-stereo-b2": (("wav-identical", 44100, 16, SHORT), ["-b2"], ["wv"]),
    "hybrid-false-stereo-b4": (("wav-identical", 44100, 16, SHORT), ["-b4"], ["wv"]),
    "hybrid-clip-16": (("wav-extremes", 44100, 2, 16, SHORT), ["-b2"], ["wv"]),
    "hybrid-clip-24": (("wav-extremes", 44100, 2, 24, SHORT), ["-b2"], ["wv"]),
    "hybrid-b22": (("wav", 44100, 2, 16, SHORT), ["-b2.2"], ["wv"]),
    "hybrid-b4-flat-noise": (("wav", 44100, 2, 16, SHORT), ["-b4", "-s0"], ["wv"]),
    "hybrid-b4-left-right": (("wav", 44100, 2, 16, SHORT), ["-b4", "-j0", "-c"], ["wv", "wvc"]),
    "mode-fast": (("wav", 44100, 2, 16, SHORT), ["-f"], ["wv"]),
    "mode-high": (("wav", 44100, 2, 16, SHORT), ["-h"], ["wv"]),
    "mode-very-high": (("wav", 44100, 2, 16, SHORT), ["-hh"], ["wv"]),
    "mode-extra-1": (("wav", 44100, 2, 16, SHORT), ["-x"], ["wv"]),
    "mode-extra-3": (("wav", 44100, 2, 16, SHORT), ["-hx3"], ["wv"]),
    "mode-extra-6": (("wav", 44100, 2, 16, SHORT), ["-hhx6"], ["wv"]),
    "joint-stereo-off": (("wav", 44100, 2, 16, SHORT), ["-j0"], ["wv"]),
    "joint-stereo-on": (("wav", 44100, 2, 16, SHORT), ["-j1"], ["wv"]),
    "rate-96000-mono": (("wav", 96000, 1, 24, SHORT), [], ["wv"]),
    "rate-192000-mono": (("wav", 192000, 1, 24, SHORT), [], ["wv"]),
    "rate-12345": (("wav", 12345, 2, 16, 12000), [], ["wv"]),
    "rate-8000-mono-8": (("wav", 8000, 1, 8, 8000), [], ["wv"]),
    "dsd-64": (("dsf", 2822400, 2, 65536), ["--blocksize=8192"], ["wv"]),
    "dsd-64-high": (("dsf", 2822400, 2, 65536), ["-h", "--blocksize=8192"], ["wv"]),
    "dsd-64-mono": (("dsf", 2822400, 1, 32768), [], ["wv"]),
    "dsd-128": (("dsf", 5644800, 2, 32768), [], ["wv"]),
    # 2 s of stereo DSD from a fifth-order one-bit modulator (wavpack_dsd_signal.py): the sine at -6 dB, two tones, a stretch of 0x55, the sine 40 dB quieter and 39 tones from 500 Hz to 19.5 kHz at random phases.
    "dsd-64-modulator-2s": (("dsd-modulator", 2822400, 2, 2), ["--blocksize=8192"], ["wv"]),
    "dsd-128-modulator-2s": (("dsd-modulator", 5644800, 2, 2), ["--blocksize=8192"], ["wv"]),
    "dsd-64-md5": (("dsf", 2822400, 2, 65536), ["-m", "--blocksize=8192"], ["wv"]),
    "dsd-64-high-md5": (("dsf", 2822400, 2, 65536), ["-m", "-h", "--blocksize=8192"], ["wv"]),
    "dsd-64-mono-md5": (("dsf", 2822400, 1, 32768), ["-m"], ["wv"]),
    "apev2-tag": (("wav", 44100, 2, 16, SHORT), ["-w", "Artist=Fixture artist", "-w", "Title=Fixture title", "-w", "Encoder", "-w", "Settings"], ["wv"]),
    "wvgain-replaygain": (("wav", 44100, 2, 16, SHORT), [], ["wv"]),
    "from-aiff": (("aiff", 44100, 2, SHORT, 16), [], ["wv"]),
    "from-aiff-md5": (("aiff", 44100, 2, SHORT, 16), ["-m"], ["wv"]),
    "from-caf-md5": (("caf", 44100, 2, SHORT, 16, (100 << 16) | 2), ["-m"], ["wv"]),
    "from-caf-51-md5": (("caf", 48000, 6, 12000, 16, (121 << 16) | 6), ["-m"], ["wv"]),
    "from-caf": (("caf", 44100, 2, SHORT, 16, (100 << 16) | 2), [], ["wv"]),
    "from-caf-51": (("caf", 48000, 6, 12000, 16, (121 << 16) | 6), [], ["wv"]),
}

# Fixtures wvgain -a tags: their album holds a second file, a loud signal of the FLAC generator, which is not kept.
REPLAYGAIN = {"wvgain-replaygain"}
# What the analyzer lists, from the items wvgain wrote (wvtag -l): gains as written, peaks in dB relative to full scale.
STATED = {"wvgain-replaygain": ["track gain -3.37 dB @ 89.00 dB SPL; APEv2 REPLAYGAIN_TRACK_GAIN", "track peak -8.54 dBFS; APEv2 REPLAYGAIN_TRACK_PEAK", "album gain -11.68 dB @ 89.00 dB SPL; APEv2 REPLAYGAIN_ALBUM_GAIN", "album peak 0.00 dBFS; APEv2 REPLAYGAIN_ALBUM_PEAK"]}


# name: (input, files); the encoder is ffmpeg with its defaults, which stamps the "encoder" item.
FFMPEG_FIXTURES = {
    # ffmpeg's encoder writes 24-bit input as 32-bit samples with 16 zero bits and no INT32_INFO, and a silent block of 52 bytes; blocks of 512 samples.
    "ffmpeg-silence-16-in-24": (("silence-16-in-24", 44100, 2, 46000), ["wv"]),
    "ffmpeg-apev2-tag": (("wav", 44100, 2, 16, SHORT), ["wv"]),
    "ffmpeg-16-stereo": (("wav", 44100, 2, 16, SHORT), ["wv"]),
    "ffmpeg-24-stereo": (("wav", 44100, 2, 24, SHORT), ["wv"]),
    "ffmpeg-float-stereo": (("float", 44100, 2, SHORT), ["wv"]),
    "ffmpeg-8-mono": (("wav", 44100, 1, 8, SHORT), ["wv"]),
    "ffmpeg-51-16": (("wav", 48000, 6, 16, SHORT, 0x3F), ["wv"]),
}


def make_input(spec, work):
    kind, *p = spec
    if kind == "wav":
        rate, channels, bits, count, *rest = p
        mask = rest[0] if rest else None
        before, after = (rest[1], rest[2]) if len(rest) > 2 else (b"", b"")
        data = sig.wav(rate, channels, count, bits, mask, False, before, after)
        name = "in.wav"
    elif kind == "lossywav":
        rate, channels, bits, count = p
        data = flac_sig.wav("lossywav-floor-44k", rate, channels, count, bits, None, None)
        name = "in.wav"
    elif kind == "silence-16-in-24":
        # 16-bit noise in 24 bits (8 zero bits in every sample) with a passage of digital silence every 3,600 samples: a silent block has a maximum magnitude of 0
        # and no zero bits, the counts of the others do not change, and no encoder of lossyWAV's output is involved (the negative case of the claim from behavior).
        rate, channels, count = p
        state = 99
        body = bytearray()
        for i in range(count):
            silent = i >= 1000 and (i - 1000) % 3600 < 1000
            for _ in range(channels):
                state = (state * 1103515245 + 12345) & 0x7FFFFFFF
                value = 0 if silent else ((((state >> 8) & 0x1FF) - ((state >> 17) & 0x1FF)) << 8)
                body += value.to_bytes(3, "little", signed=True)
        fmt = struct.pack("<HHIIHH", 1, channels, rate, rate * channels * 3, channels * 3, 24)
        chunks = b"fmt " + struct.pack("<I", len(fmt)) + fmt + b"data" + struct.pack("<I", len(body)) + bytes(body)
        data = b"RIFF" + struct.pack("<I", 4 + len(chunks)) + b"WAVE" + chunks
        name = "in.wav"
    elif kind == "wav-identical":
        # Stereo with the same samples in both channels, which the encoder codes once as a false stereo block.
        rate, bits, count = p
        body = sig.pcm_identical(rate, count, bits)
        fmt = struct.pack("<HHIIHH", 1, 2, rate, rate * 2 * bits // 8, 2 * bits // 8, bits)
        chunks = b"fmt " + struct.pack("<I", len(fmt)) + fmt + b"data" + struct.pack("<I", len(body)) + body
        data = b"RIFF" + struct.pack("<I", 4 + len(chunks)) + b"WAVE" + chunks
        name = "in.wav"
    elif kind == "wav-extremes":
        # Samples at the lowest or highest value only: the quantization error of a hybrid file at a low bitrate takes decoded samples
        # past the range of the sample size, which fixup_samples clips (unpack.c 764-787).
        rate, channels, bits, count = p
        data = sig.wav_extremes(rate, channels, count, bits)
        name = "in.wav"
    elif kind == "float":
        rate, channels, count = p
        data = sig.wav(rate, channels, count, 32, None, True)
        name = "in.wav"
    elif kind == "aiff":
        data = sig.aiff(*p)
        name = "in.aif"
    elif kind == "caf":
        data = sig.caf(*p)
        name = "in.caf"
    elif kind == "dsd-modulator":
        import wavpack_dsd_signal as dsd_sig
        rate, channels, seconds = p
        data = dsd_sig.dsf(rate, dsd_sig.modulate(rate, seconds, channels))
        name = "in.dsf"
    else:
        data = sig.dsf(*p)
        name = "in.dsf"
    path = work / name
    path.write_bytes(data)
    return path


# Main files whose test looks for a correction file and finds none: the one written with -c whose .wvc was not kept (missing), and the one written without
# -c (the encoder wrote none). The other hybrid files are analyzed from a stream, which has no folder, so their pair is unchecked.
NO_CORRECTION_FILE = {"hybrid-b4-correction-md5", "hybrid-b4-md5"}


DESCRIPTIONS = {
    "wvgain-replaygain": "A WavPack file that wvgain 5.6.0 -a tagged with ReplayGain: a track and an album gain and peak in an APEv2 tag.",
    "dsd-64-modulator-2s": "Two seconds of stereo DSD64 from a fifth-order one-bit sigma-delta modulator of the project's own: a 1 kHz sine at -6 dB of full modulation (left) and two tones, 1 kHz and 7 kHz (right), a stretch of 0x55, the sine 40 dB quieter and 39 tones from 500 Hz to 19.5 kHz at random phases. The file the DSD to PCM conversion is measured on (docs/design/dsd-to-pcm.md).",
    "dsd-128-modulator-2s": "The same two seconds at DSD128 (5,644,800 Hz): the conversion's total decimation is 32 and its output rate is the same 176.4 kHz.",
}


def encoder_version():
    return subprocess.run(["wavpack", "--version"], capture_output=True, text=True).stdout.strip()


def encode(name, spec, arguments, files, work):
    for old in OUT.glob(f"external-{name}.*"):
        old.unlink()
    source = make_input(spec, work)
    for old in work.glob("out.*"):
        old.unlink()
    result = subprocess.run(["wavpack", "-y", "-q", *arguments, str(source), "-o", str(work / "out.wv")], capture_output=True, text=True)
    if result.returncode != 0 or not (work / "out.wv").exists():
        raise SystemExit(f"wavpack failed for {name}: {result.stderr}")
    shutil.copy(work / "out.wv", OUT / f"external-{name}.wv")
    if "wvc" in files:
        shutil.copy(work / "out.wvc", OUT / f"external-{name}-wvc.wvc")
    # "Ubuntu 24.04" is the provenance of the committed files these tools wrote; the cross-check jobs run Ubuntu 26.04 (tool_versions.py).
    encoder = {"tool": f"{encoder_version()} (wavpack package of Ubuntu 24.04)", "arguments": arguments, "input": describe(spec)}
    if name in REPLAYGAIN:
        (work / "other.wav").write_bytes(flac_sig.wav("loud", 44100, 2, SHORT, 16, None, None))
        subprocess.run(["wavpack", "-y", "-q", str(work / "other.wav"), "-o", str(work / "other.wv")], capture_output=True, check=True)
        subprocess.run(["wvgain", "-a", "-q", str(OUT / f"external-{name}.wv"), str(work / "other.wv")], capture_output=True, check=True)
        encoder["tagger"] = "wvgain (wavpack package of Ubuntu 24.04) -a, over this file and a second one of its album, not kept"
    return encoder


def ffmpeg_version():
    return subprocess.run(["ffmpeg", "-version"], capture_output=True, text=True).stdout.splitlines()[0]


def encode_ffmpeg(name, spec, work):
    for old in OUT.glob(f"external-{name}.*"):
        old.unlink()
    source = make_input(spec, work)
    target = work / "ffmpeg.wv"
    target.unlink(missing_ok=True)
    result = subprocess.run(["ffmpeg", "-y", "-loglevel", "error", "-i", str(source), "-c:a", "wavpack", *(["-frame_size", "512"] if "silence" in name else []), str(target)], capture_output=True, text=True)
    if result.returncode != 0 or not target.exists():
        raise SystemExit(f"ffmpeg failed for {name}: {result.stderr}")
    shutil.copy(target, OUT / f"external-{name}.wv")
    # "Ubuntu 24.04" is the provenance of the committed files these tools wrote; the cross-check jobs run Ubuntu 26.04 (tool_versions.py).
    return {"tool": f"{ffmpeg_version()} (ffmpeg package of Ubuntu 24.04)", "arguments": ["-c:a", "wavpack", *(["-frame_size", "512"] if "silence" in name else [])], "input": describe(spec)}


def describe(spec):
    kind, *p = spec
    names = {"wav": ["rate", "channels", "bits", "samples", "channel_mask"], "lossywav": ["rate", "channels", "bits", "samples"], "silence-16-in-24": ["rate", "channels", "samples"], "wav-identical": ["rate", "bits", "samples"], "wav-extremes": ["rate", "channels", "bits", "samples"], "float": ["rate", "channels", "samples"], "aiff": ["rate", "channels", "samples", "bits"],
             "caf": ["rate", "channels", "samples", "bits", "layout_tag"], "dsf": ["rate", "channels", "bytes_per_channel"], "dsd-modulator": ["rate", "channels", "seconds"]}[kind]
    result = {"kind": kind}
    for key, value in zip(names, p):
        if isinstance(value, int):
            result[key] = value
    return result


def regions(data, path, apev2):
    """The top-level nodes: the WavPack stream and, after it, an APEv2 tag (FFmpeg's muxer always writes one)."""
    apev2 = apev2 or data[-32:-24] == b"APETAGEX"
    if apev2:
        tag = data.rindex(b"APETAGEX", 0, len(data) - 32)
        return tag, [{"name": "WavPack", "offset": 0, "length": tag}, {"name": "APE", "offset": tag, "length": len(data) - tag}]
    return len(data), [{"name": "WavPack", "offset": 0, "length": len(data)}]


def decode_expectation(path, result):
    """What libwavpack's decoder does with the file (crosscheck_wavpack_fixtures.py runs it): a correction file is refused alone, any other
    opens and unpacks every sample of its sets, counted as the decoder counts them (DSD as bytes, 8 to the bit samples the report counts),
    without an error."""
    if path.suffix == ".wvc":
        return {"opens": False}
    info = result["stream_infos"][0]
    is_dsd = int(result["blocks"][0]["flags"], 16) & 0x80000000 != 0
    return {"opens": True, "samples": info["samples"] // (8 if is_dsd else 1), "errors": 0}


def build_manifest(path, encoder, findings=(), companion=None):
    data = path.read_bytes()
    end, top = regions(data, path, "apev2" in path.name)
    result = m.manifest(data, 0, end, {"regions": top, "encoder": encoder, "findings": [{"code": c, "contains": t} for c, t in findings]}, companion=companion)
    result["crosscheck"] = {"valid": True, "decode": decode_expectation(path, result), **result.get("crosscheck", {})}
    if isinstance(companion, bytes):
        # An encoder's own pair: libwavpack opens it with the correction file and unpacks every sample without an error.
        assert result["crosscheck"]["pair"] == {**result["crosscheck"]["pair"], "opens": True, "mode_wvc": True, "samples": result["crosscheck"]["decode"]["samples"], "errors": 0}
    return result


def manifest_path(path):
    return path.with_name(path.name.rsplit(".", 1)[0] + ".expected.json")


def main():
    only_manifests = "--manifests-only" in sys.argv
    # Names given on the command line limit which fixtures the encoders write again.
    chosen = [a for a in sys.argv[1:] if not a.startswith("--")]
    if not only_manifests:
        missing = [tool for tool in ("wavpack", "ffmpeg") if shutil.which(tool) is None]
        if missing:
            raise SystemExit(f"Missing {', '.join(missing)}; install wavpack and ffmpeg, or pass --manifests-only.")
    OUT.mkdir(parents=True, exist_ok=True)
    count = 0
    everything = {**{n: (s, a, f, False) for n, (s, a, f) in FIXTURES.items()}, **{n: (s, [], f, True) for n, (s, f) in FFMPEG_FIXTURES.items()}}
    unused = sorted(set(STATED) - set(everything))
    if unused:
        raise SystemExit(f"STATED names no fixture: {', '.join(unused)}")
    with tempfile.TemporaryDirectory() as work:
        for name, (spec, arguments, files, is_ffmpeg) in everything.items():
            produced = {"wv": OUT / f"external-{name}.wv", "wvc": OUT / f"external-{name}-wvc.wvc"}
            if only_manifests or (chosen and name not in chosen):
                encoder = json.loads(manifest_path(produced["wv"]).read_text(encoding="utf-8"))["encoder"] if produced["wv"].exists() and manifest_path(produced["wv"]).exists() else None
                if encoder is None:
                    raise SystemExit(f"No manifest for {name} to take the encoder from; run the script without --manifests-only.")
            elif is_ffmpeg:
                encoder = encode_ffmpeg(name, spec, pathlib.Path(work))
            else:
                encoder = encode(name, spec, arguments, files, pathlib.Path(work))
            for kind in files:
                path = produced[kind]
                note = dict(encoder, file="main file" if kind == "wv" else "correction file written next to " + produced["wv"].name)
                findings = [("wavpack.correction-file", "correction data only")] if kind == "wvc" else []
                if name in ("apev2-tag", "wvgain-replaygain"):
                    # wavpack writes the items in the order given, not sorted by size, and wvgain likewise.
                    findings.append(("ape.items-unsorted", "is smaller than the item before it"))
                companion = None
                if kind == "wv" and "wvc" in files:
                    companion = produced["wvc"].read_bytes()
                elif kind == "wv" and name in NO_CORRECTION_FILE:
                    companion = m.MISSING
                manifest = build_manifest(path, note, findings, companion)
                if name in DESCRIPTIONS:
                    manifest["description"] = DESCRIPTIONS[name]
                if name in STATED:
                    manifest["statedLevels"] = STATED[name]
                if isinstance(companion, bytes):
                    manifest["companion"] = produced["wvc"].name
                elif companion is m.MISSING:
                    manifest["companion"] = None
                manifest_path(path).write_text(json.dumps(manifest, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
                count += 1
    print(f"Wrote {count} {'manifests' if only_manifests else 'fixtures'} to {OUT}")


if __name__ == "__main__":
    main()
