#!/usr/bin/env python3
"""Writes the fixtures of FLAC encoders other than libFLAC and FFmpeg's: tests/fixtures/flac/external-{flaco,flake,flacgpu,flaccl,flaccid,flacout,cuetools}-*.flac
(docs/formats/flac.md, "Other encoders").

The encoders are built or unpacked by flac_encoders_tool.py from files pinned by SHA-256 and run as black boxes on a GitHub runner; each fixture is a file that
shows a case the libFLAC and FFmpeg fixtures lack. flacout and CUETools' Flake run on Windows only, FLACCL needs an OpenCL CPU device (pocl, `--device 0`). The
inputs are deterministic signals of this script and flac_signal.py. The output depends on the encoder's version, so the files are committed and
--manifests-only recomputes the manifests from them (flac_model.py, written from RFC 9639 apart from the analyzer) without the encoders.

    make_external_flac_encoder_fixtures.py [name ...]      encodes those fixtures (all that this platform can write when none is named)
    make_external_flac_encoder_fixtures.py --manifests-only
"""

import json
import pathlib
import struct
import subprocess
import sys
import tempfile

import flac_encoders_tool as tools
import flac_model as m
import flac_signal as sig

ROOT = pathlib.Path(__file__).resolve().parents[2]
OUT = ROOT / "tests" / "fixtures" / "flac"

WINDOWS_ONLY = ("flacout", "cuetools-2.1.6")


def wav_of(frames, rate, channels, bits=16):
    data = b"".join(struct.pack("<h", v) for f in frames for v in f)
    head = struct.pack("<HHIIHH", 1, channels, rate, rate * channels * 2, channels * 2, bits)
    return b"RIFF" + struct.pack("<I", 36 + len(data)) + b"WAVEfmt " + struct.pack("<I", 16) + head + b"data" + struct.pack("<I", len(data)) + data


def transitions(count, rate=44100):
    """Segments of unequal lengths of a tone, silence, loud noise and a quiet tone with noise: what a variable block size is for."""
    import math
    state, segment = 99, 0
    lengths = [3000, 700, 5000, 900, 12000, 333, 8000, 2500]
    left = lengths[0]
    for i in range(count):
        if left == 0:
            segment += 1
            left = lengths[segment % len(lengths)]
        left -= 1
        frame = []
        for channel in range(2):
            state = (state * 1103515245 + 12345) & 0x7FFFFFFF
            white = (((state >> 8) & 0x3FFF) - 0x2000) / 0x2000
            value = [0.4 * math.sin(2 * math.pi * 440 * i / rate + channel), 0.0, 0.7 * white, 0.01 * math.sin(2 * math.pi * 3000 * i / rate) + 0.0003 * white][segment % 4]
            frame.append(max(-32768, min(32767, int(value * 32768))))
        yield frame


def even_span(silence=2048, even=4096, rest=2048):
    """Silence, a span of even samples (one wasted bit) and samples as they come: the input of CUETools.Flake's variable block size modes (cuetools.net issue 220)."""
    music = list(sig.samples("music", 44100, 2, even + rest, 16))
    return [[0, 0]] * silence + [[v >> 1 << 1 for v in f] for f in music[:even]] + music[even:]


def signal(spec):
    kind, *rest = spec
    if kind == "transitions":
        return wav_of(transitions(rest[0]), 44100, 2)
    if kind == "even-span":
        return wav_of(even_span(), 44100, 2)
    rate, channels, count, *shift = rest
    return sig.wav(kind, rate, channels, count, 16, None, None, shift[0] if shift else 0)


def describe(spec):
    kind, *rest = spec
    if kind == "transitions":
        return {"kind": kind, "rate": 44100, "channels": 2, "bits": 16, "samples": rest[0]}
    if kind == "even-span":
        return {"kind": kind, "rate": 44100, "channels": 2, "bits": 16, "samples": 8192}
    rate, channels, count, *shift = rest
    return {"kind": kind, "rate": rate, "channels": channels, "bits": 16, "samples": count, **({"shift": shift[0]} if shift else {})}


LEVELS = ("levels", 44100, 2, 24576)
# Level 10 codes blocks of 16,384 samples: three of them, the fewest a compression level is guessed from.
LEVELS_LONG = ("levels", 44100, 2, 49152)

# name (without "external-"): (encoder, input, arguments before the files, description).
FIXTURES = {
    **{f"flaco-level-{n}-stereo": ("flaco-0.1.1", LEVELS_LONG if n == 10 else LEVELS, [f"-{n}"],
                                     f"flaco 0.1.1 at level {n}: the reference file of its settings for the compression level guess.") for n in range(11)},
    "flaco-level-9-stereo-96000": ("flaco-0.1.1", ("levels", 96000, 2, 49152), ["-9"],
                                   "flaco 0.1.1 at level 9 above 48 kHz, where it has level 10's settings: blocks cut from 16,384 samples."),
    "flaco-level-9-music": ("flaco-0.1.1", ("music", 44100, 2, 24576), ["-9"],
                            "flaco 0.1.1 at level 9 on a signal it cuts no block of: every frame header says variable block sizes while STREAMINFO's two block sizes are equal."),
    "flaco-0.1.0-stereo": ("flaco-0.1.0", LEVELS, ["-9"], "flaco 0.1.0 at level 9: the frames of 0.1.1 without a Vorbis comment, so nothing names the encoder."),
    "flake-level-5-stereo": ("flake-0.11", ("levels", 44100, 2, 24576), ["-5"], "Flake 0.11 at level 5 in fixed blocks of 4,608 samples: the vendor string \"Flake0.11\" and no seek table."),
    "flake-vbr1": ("flake-0.11", ("transitions", 24576), ["-5", "-v", "1"],
                   "Flake 0.11 with variable block size method 1: the format before July 2007, headers that say fixed block sizes and count samples, STREAMINFO's smallest block size 0."),
    "flake-vbr2": ("flake-0.11", ("transitions", 24576), ["-5", "-v", "2"], "Flake 0.11 with variable block size method 2, the same old format."),
    "flacgpu-level-8-stereo": ("flacgpu-0.2.1", ("levels", 44100, 2, 24576), ["-8"], "FlacGPU 0.2.1 at level 8, its CPU path: the vendor string \"FlacGPU 0.2.1\"."),
    "flaccl-level-8-stereo": ("flaccl-1.0.0", ("levels", 44100, 2, 24576), ["-8"], "FLACCL 1.0.0 at level 8 on an OpenCL CPU device: the vendor string \"FLACCL\", no frame sizes in STREAMINFO."),
    "flaccl-wasted-bits": ("flaccl-1.0.0", ("music", 44100, 2, 16384, 3), ["-8"],
                           "FLACCL 1.0.0 at level 8 on a signal whose three low bits are 0: the file's CRCs hold, but the decoded audio leaves the 16-bit range and does not match the MD5 (flac 1.5.0 refuses it)."),
    "flaccid-preset-9": ("flaccid", ("transitions", 24576), ["--preset", "9"],
                         "flaccid at preset 9 (commit 777a62f): variable block sizes, STREAMINFO alone, so nothing names the encoder."),
    "flacout-default": ("flacout", ("transitions", 24576), [],
                        "flacout (2014) with its defaults: STREAMINFO alone with the block sizes 16 to 65,535 and no frame sizes, variable block sizes; nothing names the encoder."),
    "cuetools-flake-vbr": ("cuetools-2.1.6", ("even-span",), ["-5", "--vbr", "4"],
                           "CUETools.Flake of CUETools 2.1.6 with --vbr 4 (2.2.6 has the modes disabled) on silence followed by even samples: every frame's CRC holds, the decoded audio does not match the MD5 (cuetools.net issue 220)."),
}


def command_line(encoder, arguments, source, target, program):
    if encoder.startswith("flaco-"):
        return [*program, *arguments, "-o", target, source]
    if encoder == "flake-0.11":
        return [*program, *arguments, source, "-o", target]
    if encoder == "flacgpu-0.2.1":
        return [*program, source, "-o", target, *arguments]
    if encoder == "flaccl-1.0.0":
        return [*program, *arguments, "--device", "0", "-o", target, source]
    if encoder == "flaccid":
        return [*program, *arguments, "--in", source, "--out", target]
    if encoder == "flacout":
        return [*program, source, target, *arguments]
    return [*program, *arguments, source, "-o", target]


def encode(name, encoder, spec, arguments, work):
    target = OUT / f"external-{name}.flac"
    target.unlink(missing_ok=True)
    (work / "in.wav").write_bytes(signal(spec))
    out = work / "out.flac"
    out.unlink(missing_ok=True)
    program = tools.command(encoder)
    result = subprocess.run(command_line(encoder, arguments, "in.wav", "out.flac", program), cwd=work, capture_output=True, text=True, timeout=600)
    if result.returncode != 0 or not out.exists() or out.stat().st_size == 0:
        raise SystemExit(f"{encoder} failed for {name}: {result.returncode} {result.stdout[-2000:]} {result.stderr[-2000:]}")
    target.write_bytes(out.read_bytes())
    versions = {"flaco-0.1.0": "flaco 0.1.0", "flaco-0.1.1": "flaco 0.1.1", "flake-0.11": "Flake 0.11", "flacgpu-0.2.1": "FlacGPU 0.2.1", "flaccl-1.0.0": "FLACCL 1.0.0",
                "flaccid": "flaccid at commit 777a62f with its libFLAC fork at b614eb6", "flacout": "flacout.exe of 2014", "cuetools-2.1.6": "CUETools.Flake.exe of CUETools 2.1.6"}
    tool = versions[encoder]
    how = "unpacked from its pinned release" if encoder in WINDOWS_ONLY else "built from its pinned sources"
    return {"tool": f"{tool} ({how} by flac_encoders_tool.py)", "arguments": arguments, "input": describe(spec)}


def manifest(path, encoder, description):
    data = path.read_bytes()
    result = m.manifest(data, 0, len(data), {"regions": [{"name": "FLAC", "offset": 0, "length": len(data)}], "encoder": encoder})
    result["description"] = description
    # The model judges no STREAMINFO field on its own; Flake 0.11 and CUETools.Flake 2.1.6 write a smallest block size of 0 with variable block sizes.
    if result["stream_info"]["min_block"] < 16:
        result["findings"].append({"code": "flac.streaminfo-invalid"})
    # flac refuses the samples that leave the bit depth, and an MD5 mismatch fails its test.
    broken = result["verification"]["verify"]["isVerified"] is False
    result["crosscheck"] = {"flac_test": not broken}
    # FLACCL's broken frames: the predictor runs far out of range, where the model's exact sums and a decoder's 32-bit sums (libFLAC's rule, and the
    # analyzer's: docs/formats/flac.md, "Samples outside the bit depth") give different samples, so no PCM is expected of this file.
    if path.stem.endswith("flaccl-wasted-bits"):
        del result["decoded_pcm_md5"]
        result["pcm_depends_on_arithmetic"] = True
    # The frames of these files are checked against the manifest; the golden report need not repeat them.
    result["golden_hides"] = ["frames"]
    return result


def main():
    only_manifests = "--manifests-only" in sys.argv
    chosen = [a for a in sys.argv[1:] if not a.startswith("--")]
    OUT.mkdir(parents=True, exist_ok=True)
    count = 0
    with tempfile.TemporaryDirectory() as work:
        for name, (encoder, spec, arguments, description) in FIXTURES.items():
            path = OUT / f"external-{name}.flac"
            expected = path.with_name(path.stem + ".expected.json")
            if chosen and name not in chosen:
                continue
            if only_manifests:
                record = json.loads(expected.read_text(encoding="utf-8"))["encoder"]
            elif not chosen and (encoder in WINDOWS_ONLY) != (sys.platform == "win32"):
                continue
            else:
                record = encode(name, encoder, spec, arguments, pathlib.Path(work))
            expected.write_text(json.dumps(manifest(path, record, description), indent=1, ensure_ascii=False) + "\n", encoding="utf-8", newline="\n")
            count += 1
    print(f"Wrote {count} {'manifests' if only_manifests else 'fixtures'} to {OUT}")


if __name__ == "__main__":
    main()
