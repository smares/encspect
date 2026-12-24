#!/usr/bin/env python3
"""Writes the encoder-made FLAC fixtures in tests/fixtures/flac (external-*.flac, and external-*-ogg.* for Ogg FLAC).

They come from flac 1.4.3 of Ubuntu 24.04 (the flac package, libFLAC 1.4.3) and FFmpeg 6.1.1's native FLAC encoder (and, for the
compression levels, from the releases flac_tool.py builds): every compression level, block sizes the 4-bit code names and sizes it does not (stated in 8 and in 16 bits), every channel assignment, 1 to 8 channels, bit
depths of 8, 16, 20, 24 and 32 bits (among them the 33-bit side channel of a 32-bit stream), the sample rates the header codes and those it
states, silence, loud noise, samples with wasted bits, seek points, tags, a cue sheet and a picture, and Ogg FLAC. FFmpeg's encoder writes
a Vorbis comment of its own, and, to a pipe, a STREAMINFO block that does not know the MD5 or the length. The inputs are deterministic
signals written by flac_signal.py.

The encoders' output depends on their versions, so the files are committed and --manifests-only recomputes the manifests from them without
the encoders. Each manifest is worked out by flac_model.py from the file (its own parser and decoder, written from RFC 9639 apart from the
analyzer), plus the encoder and its settings. crosscheck_flac_fixtures.py confirms them with flac, metaflac, ffprobe, MediaInfo and FFmpeg.
"""

import json
import pathlib
import shutil
import struct
import subprocess
import sys
import tempfile
import zlib

import flac_model as m
import flac_signal as sig
import ffmpeg_tool
import flac_tool

ROOT = pathlib.Path(__file__).resolve().parents[2]
OUT = ROOT / "tests" / "fixtures" / "flac"

SHORT = 24000
# Fixtures a tagger writes ReplayGain into after flac: name: the input of the second file of the album, which is not kept.
REPLAYGAIN = {"metaflac-replaygain": ("loud", 44100, 2, 16, SHORT)}
# What the analyzer lists, from the tags metaflac wrote (metaflac --show-tag): gains as written, peaks in dB relative to full scale.
STATED = {"external-metaflac-replaygain": ["track gain -2.77 dB @ 89.00 dB SPL; Vorbis comment REPLAYGAIN_TRACK_GAIN", "track peak -9.78 dBFS; Vorbis comment REPLAYGAIN_TRACK_PEAK", "album gain -11.75 dB @ 89.00 dB SPL; Vorbis comment REPLAYGAIN_ALBUM_GAIN", "album peak 0.00 dBFS; Vorbis comment REPLAYGAIN_ALBUM_PEAK"]}

# name: (input, arguments of flac). An input is (kind, rate, channels, bits, samples, options); options may hold valid_bits and shift.
FLAC_FIXTURES = {
    "metaflac-replaygain": (("music", 44100, 2, 16, SHORT), ["-5"]),
    "16-stereo-l0": (("music", 44100, 2, 16, 8000), ["-0"]),
    "16-stereo-l5": (("music", 44100, 2, 16, SHORT), ["-5"]),
    "16-stereo-l8": (("music", 44100, 2, 16, SHORT), ["-8"]),
    "16-stereo-l8-exhaustive": (("music", 44100, 2, 16, SHORT), ["-8", "-e"]),
    "16-stereo-adaptive-mid-side": (("music", 44100, 2, 16, SHORT), ["-8", "-M"]),
    "16-stereo-independent": (("music", 44100, 2, 16, SHORT), ["-8", "--no-mid-side"]),
    "16-stereo-b576": (("music", 44100, 2, 16, 6000), ["-5", "-b", "576"]),
    "16-stereo-b1152": (("music", 44100, 2, 16, 6000), ["-5", "-b", "1152"]),
    "16-stereo-b4608": (("music", 44100, 2, 16, SHORT), ["-5", "-b", "4608"]),
    "16-stereo-b100": (("music", 44100, 2, 16, 2400), ["-5", "-b", "100"]),
    "16-stereo-b5000": (("music", 44100, 2, 16, 15000), ["-5", "-b", "5000", "--lax"]),
    "16-stereo-b16384": (("music", 44100, 2, 16, 40000), ["-5", "-b", "16384", "--lax"]),
    "8-mono-b65535": (("music", 22050, 1, 8, 70000), ["-5", "-b", "65535", "--lax"]),
    "16-stereo-seekpoints": (("music", 44100, 2, 16, SHORT), ["-5", "-S", "0.1s"]),
    "16-stereo-no-padding": (("music", 44100, 2, 16, SHORT), ["-5", "-P", "0"]),
    "16-stereo-tags": (("music", 44100, 2, 16, SHORT), ["-5", "-T", "ARTIST=Fixture artist", "-T", "TITLE=Fixture title", "-T", "ARTIST=Second artist"]),
    "16-stereo-cuesheet-picture": (("music", 44100, 2, 16, SHORT), ["-5", "--cuesheet=cue.cue", "--picture=3|image/png|Front cover|1x1x24|cover.png", "-T", "ALBUM=Fixture album"]),
    "16-mono": (("music", 44100, 1, 16, SHORT), ["-5"]),
    "8-stereo": (("music", 44100, 2, 8, SHORT), ["-5"]),
    "20-stereo": (("music", 44100, 2, 20, SHORT, {"valid_bits": 20}), ["-5"]),
    "24-stereo": (("music", 48000, 2, 24, SHORT), ["-5"]),
    "16-stereo-b4608-q15": (("music", 44100, 2, 16, SHORT), ["-5", "-b", "4608", "-q", "15"]),
    "24-stereo-b4608": (("music", 48000, 2, 24, SHORT), ["-5", "-b", "4608"]),
    "32-stereo": (("music", 44100, 2, 32, SHORT), ["-5", "--lax"]),
    "32-opposed": (("opposed", 44100, 2, 32, 12000), ["-8", "--lax"]),
    "16-3ch": (("music", 44100, 3, 16, 8000), ["-5"]),
    "16-4ch": (("music", 44100, 4, 16, 8000), ["-5"]),
    "16-5ch": (("music", 48000, 5, 16, 8000), ["-5"]),
    "16-6ch": (("music", 48000, 6, 16, 8000), ["-5"]),
    "24-8ch": (("music", 48000, 8, 24, 8000), ["-5"]),
    "8000-mono": (("music", 8000, 1, 16, 8000), ["-5"]),
    "11025-stereo": (("music", 11025, 2, 16, 11025), ["-5"]),
    "12000-stereo": (("music", 12000, 2, 16, 12000), ["-5"]),
    "22050-stereo": (("music", 22050, 2, 16, 12000), ["-5"]),
    "32000-stereo": (("music", 32000, 2, 16, 12000), ["-5"]),
    "88200-stereo": (("music", 88200, 2, 24, 20000), ["-5"]),
    "96000-stereo": (("music", 96000, 2, 24, 20000), ["-5"]),
    "176400-stereo": (("music", 176400, 2, 24, 20000), ["-5"]),
    "192000-stereo": (("music", 192000, 2, 24, 20000), ["-5"]),
    "640000-mono": (("music", 640000, 1, 24, 20000), ["-5", "--lax"]),
    "16-silent": (("silent", 44100, 2, 16, SHORT), ["-5"]),
    "16-loud-noise": (("loud", 44100, 2, 16, 12000), ["-5"]),
    "16-wasted-bits": (("music", 44100, 2, 16, SHORT, {"shift": 3}), ["-5"]),
    "ogg-16-stereo": (("music", 44100, 2, 16, SHORT), ["-5", "--ogg"]),
    "ogg-16-mono-l8": (("music", 44100, 1, 16, SHORT), ["-8", "--ogg"]),
    "ogg-24-stereo-spanning": (("loud", 48000, 2, 24, 40000), ["-5", "--ogg", "-b", "16384", "--lax"]),
    "ogg-24-8ch-tags": (("music", 48000, 8, 24, 8000), ["-5", "--ogg", "-T", "TITLE=Ogg fixture"]),
}

# name: (input, arguments before the output). ffmpeg's native encoder; Lavf writes the vendor string and Lavc the ENCODER comment.
FFMPEG_FIXTURES = {
    "ffmpeg-16-stereo": (("music", 44100, 2, 16, SHORT), ["-c:a", "flac"], "flac"),
    "ffmpeg-24-stereo": (("music", 48000, 2, 24, SHORT), ["-c:a", "flac", "-sample_fmt", "s32", "-bits_per_raw_sample", "24"], "flac"),
    "ffmpeg-8ch": (("music", 48000, 8, 16, 8000), ["-c:a", "flac"], "flac"),
    "ffmpeg-mono": (("music", 48000, 1, 16, SHORT), ["-c:a", "flac"], "flac"),
    "ffmpeg-indep": (("music", 44100, 2, 16, SHORT), ["-c:a", "flac", "-ch_mode", "indep"], "flac"),
    "ffmpeg-left-side": (("music", 44100, 2, 16, SHORT), ["-c:a", "flac", "-ch_mode", "left_side"], "flac"),
    "ffmpeg-right-side": (("music", 44100, 2, 16, SHORT), ["-c:a", "flac", "-ch_mode", "right_side"], "flac"),
    "ffmpeg-mid-side": (("music", 44100, 2, 16, SHORT), ["-c:a", "flac", "-ch_mode", "mid_side"], "flac"),
    # 16-bit audio in 24 bits (8 wasted bits) in frames of 512 with some frames mid/side: a mid subframe states one wasted bit fewer than left and right, which the
    # behavior claim for lossyWAV must not read as a change (docs/design/lossywav-detection.md, False positives).
    "ffmpeg-16-in-24-mid-side-b512": (("music", 44100, 2, 24, 132300, {"shift": 8}), ["-c:a", "flac", "-sample_fmt", "s32", "-bits_per_raw_sample", "24", "-frame_size", "512"], "flac"),
    "ffmpeg-level0-fixed": (("music", 44100, 2, 16, SHORT), ["-c:a", "flac", "-compression_level", "0"], "flac"),
    "ffmpeg-pipe": (("music", 44100, 2, 16, SHORT), ["-c:a", "flac"], "pipe"),
    "ogg-ffmpeg-16-stereo": (("music", 44100, 2, 16, SHORT), ["-c:a", "flac", "-f", "ogg"], "ogg"),
}

# The compression levels, for the guess of docs/formats/flac.md ("Compression level"): the signal "levels" in stereo (1.2 s, 26 subframes at 4096 samples) and
# in mono (2 s), at every level of libFLAC 1.4.3 and of FFmpeg 6.1.1; and, from the releases flac_tool.py builds, the levels whose table differs from 1.4.3's
# (level 7 sets a highest predictor order of 8 up to 1.3.0 and of 12 from 1.3.1; 1.5.0 chooses stereo coding differently at level 1).
LEVELS_STEREO = ("levels", 44100, 2, 16, 52920)
LEVELS_MONO = ("levels", 44100, 1, 16, 88200)
for level in range(9):
    FLAC_FIXTURES[f"level-{level}-stereo"] = (LEVELS_STEREO, [f"-{level}"])
    FLAC_FIXTURES[f"level-{level}-mono"] = (LEVELS_MONO, [f"-{level}"])
for level in range(13):
    FFMPEG_FIXTURES[f"ffmpeg-level-{level}-stereo"] = (LEVELS_STEREO, ["-c:a", "flac", "-compression_level", str(level)], "flac")
    FFMPEG_FIXTURES[f"ffmpeg-level-{level}-mono"] = (LEVELS_MONO, ["-c:a", "flac", "-compression_level", str(level)], "flac")

# FFmpeg sizes its blocks by the sample rate, and the guess knows only the rates below, each with a file at a small-block level (0) and a large-block level (5), mono, of
# ten large blocks; 44.1 kHz has the level fixtures above.
for rate, large in {8000: 576, 22050: 2304, 48000: 4608, 96000: 8192, 192000: 16384}.items():
    for level in (0, 5):
        FFMPEG_FIXTURES[f"ffmpeg-level-{level}-mono-{rate}"] = (("levels", rate, 1, 16, large * 10), ["-c:a", "flac", "-compression_level", str(level)], "flac")

# Frames of a higher level that do not use its extra room look like a lower level's, so the guess names every level the frames fit. Two committed measurement signals,
# decoded and coded again, show it: libFLAC 1.4.3's level 6 of the mono lines signal never uses partition order 6 (the earlier rule named "5" alone, at medium
# confidence), and FFmpeg's level 5 of the 24-bit stereo low-bits signal reaches order 8 and partition order 3 only (named "4" alone while 24-bit muxer strings were guessed; now unnamed above 16 bits, so a 16-bit signal, the stereo AAC decode, carries the FFmpeg case). name: (source, tool, arguments).
RECODES = {
    "level-6-from-lines-slope-mono": ("measurement/synthetic-lines-slope-15000-17000.flac", "flac", ["-6"]),
    "ffmpeg-level-5-from-aac-stereo": ("measurement/lossy-stereo-aac-64k.flac", "ffmpeg", ["-c:a", "flac", "-compression_level", "5"]),
    "ffmpeg-level-5-from-lowbits-mixed-stereo": ("measurement/synthetic-lowbits-mixed-16-24.flac", "ffmpeg", ["-c:a", "flac", "-compression_level", "5"]),
}

# name: (release, input, arguments of flac). The releases before 1.2.1 (1.1.0 is the first that was built and run and whose files carry a vendor string; 1.0.3 writes none and 1.0.4 does not build) write the signal in six blocks of their
# size (1.1.0 to 1.1.3: 4,608 samples; from 1.1.4: 4,096), which keeps the goldens small; 1.1.0 and 1.1.2 to 1.1.3 have the table of the earlier releases
# (partition orders 2, 2, 3, 3, 3, 3, 4, 6, 6), 1.1.4 and 1.2.0 the one of the later ones.
LEVELS_STEREO_OLD = ("levels", 44100, 2, 16, 27648)
LEVELS_STEREO_1_1_4 = ("levels", 44100, 2, 16, 24576)
FLAC_RELEASE_FIXTURES = {
    f"level-{level}-stereo-libflac-{release}": (release, LEVELS_STEREO, [f"-{level}"])
    for release, found in {"1.2.1": (6, 7, 8), "1.3.0": (7, 8), "1.3.1": (7,), "1.5.0": (1, 7)}.items()
    for level in found
}
FLAC_RELEASE_FIXTURES.update({
    f"level-{level}-stereo-libflac-{release}": (release, LEVELS_STEREO_OLD if release < "1.1.4" else LEVELS_STEREO_1_1_4, [f"-{level}"])
    for release, found in {"1.1.0": (1, 6, 8), "1.1.2": (4, 7), "1.1.3": (1, 6), "1.1.4": (1, 5, 8), "1.2.0": (4, 6)}.items()
    for level in found
})

# Files of libFLAC 1.2.1 written through its API by flac_unextended_driver.c, which passes the samples as unsigned values, not sign-extended to 32 bits, against the
# contract of stream_encoder.h: the decoded samples of the negative inputs leave the bit depth while the MD5 holds. name: (release, input, level).
UNEXTENDED_FIXTURES = {
    "unextended-24-stereo-libflac-1.2.1": ("1.2.1", ("music", 48000, 2, 24, 12288, {"from_zero_down": True}), 5),
    "unextended-16-stereo-libflac-1.2.1": ("1.2.1", ("music", 44100, 2, 16, 12288, {"from_zero_down": True}), 5),
}

# FFmpeg releases other than 6.1.1, built from their tarballs by ffmpeg_tool.py: the signal in ten large blocks, mono, at level 5 (the default) and at the levels whose
# orders differ in the releases up to 1.0.x (6 and 8, which wrote orders of 7 and 10). name: (release, input, arguments of ffmpeg).
FFMPEG_RELEASE_FIXTURES = {
    f"ffmpeg-level-{level}-mono-ffmpeg-{'7.1.0' if release == '7.1' else release}": (release, ("levels", 44100, 1, 16, 46080), ["-c:a", "flac", "-compression_level", str(level)])
    for release, found in {"0.11.5": (5, 6, 8), "1.0.10": (5, 6, 8), "1.2.12": (5,), "2.4.14": (5,), "2.8.22": (5,), "3.4.14": (5,), "4.3.9": (5,), "4.4.6": (5,), "5.0.3": (5,),
                           "5.1.8": (5,), "6.0.1": (5,), "7.0.2": (5,), "7.1": (5,), "7.1.3": (5,), "8.0.1": (5, 8)}.items()
    for level in found
}
# FFmpeg 0.11.5 and 1.0.10 write ENCODER=Lavf... in Ogg, not Lavc...: the guess reads their Ogg files through the writer. name: (release, input, arguments).
FFMPEG_OGG_RELEASE_FIXTURES = {
    f"ogg-ffmpeg-level-5-mono-ffmpeg-{release}": (release, ("levels", 44100, 1, 16, 46080), ["-c:a", "flac", "-compression_level", "5", "-f", "ogg"])
    for release in ("0.11.5", "1.0.10")
}

# name: the committed fixture whose stream FFmpeg copies into a new file. The remuxed file names FFmpeg's muxer in its vendor string over libFLAC's frames, which the
# guess of the compression level must not take for FFmpeg's encoder.
REMUXES = {"ffmpeg-remux-libflac-level-2-stereo": "external-level-2-stereo.flac", "ffmpeg-remux-libflac-level-5-stereo": "external-level-5-stereo.flac",
           "ffmpeg-remux-libflac-24-stereo-b4608": "external-24-stereo-b4608.flac",
           "ffmpeg-remux-libflac-16-stereo-b4608-q15": "external-16-stereo-b4608-q15.flac"}

CUE = 'FILE "in.wav" WAVE\n  TRACK 01 AUDIO\n    INDEX 01 00:00:00\n  TRACK 02 AUDIO\n    INDEX 01 00:00:20\n'


def png():
    """A one-pixel PNG, the picture of the fixture with a picture block."""
    def chunk(kind, body):
        return struct.pack(">I", len(body)) + kind + body + struct.pack(">I", zlib.crc32(kind + body))
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", 1, 1, 8, 2, 0, 0, 0)) + chunk(b"IDAT", zlib.compress(b"\x00\xc8\x64\x32", 9)) + chunk(b"IEND", b"")


def make_input(spec):
    kind, rate, channels, bits, count, *rest = spec
    options = rest[0] if rest else {}
    return sig.wav(kind, rate, channels, count, bits, options.get("valid_bits"), None, options.get("shift", 0))


def describe(spec):
    kind, rate, channels, bits, count, *rest = spec
    return {"kind": kind, "rate": rate, "channels": channels, "bits": bits, "samples": count, **(rest[0] if rest else {})}


def tool_version(command):
    result = subprocess.run(command, capture_output=True, text=True)
    return (result.stdout or result.stderr).splitlines()[0].strip()


def encode_flac(name, spec, arguments, work, release=None):
    target = OUT / f"external-{name}.{'ogg' if '--ogg' in arguments else 'flac'}"
    for old in [*OUT.glob(f"external-{name}.flac"), *OUT.glob(f"external-{name}.ogg")]:
        old.unlink()
    (work / "in.wav").write_bytes(make_input(spec))
    (work / "cue.cue").write_text(CUE)
    (work / "cover.png").write_bytes(png())
    out = work / "out.flac"
    out.unlink(missing_ok=True)
    program = str(flac_tool.build(release)) if release else "flac"
    # 1.1.0 does not know -f; the output was removed above.
    result = subprocess.run([program, "-s", *([] if release else ["-f"]), *arguments, "in.wav", "-o", str(out)], cwd=work, capture_output=True, text=True)
    if result.returncode != 0 or not out.exists():
        raise SystemExit(f"flac failed for {name}: {result.stderr}")
    shutil.copy(out, target)
    # "Ubuntu 24.04" is the provenance of the committed files these tools wrote; the cross-check job runs Ubuntu 26.04 (tool_versions.py).
    provenance = f"{tool_version([program, '--version'])} ({'built from its release tarball by flac_tool.py' if release else 'flac package of Ubuntu 24.04'})"
    encoder = {"tool": provenance, "arguments": arguments, "input": describe(spec)}
    if name in REPLAYGAIN:
        (work / "other.wav").write_bytes(make_input(REPLAYGAIN[name]))
        subprocess.run(["flac", "-s", "-f", *arguments, "other.wav", "-o", "other.flac"], cwd=work, check=True)
        subprocess.run(["metaflac", "--add-replay-gain", str(target), "other.flac"], cwd=work, check=True)
        encoder["tagger"] = f"{tool_version(['metaflac', '--version'])} --add-replay-gain, over this file and a second one of its album, not kept"
    return target, encoder


def encode_unextended(name, spec, level, work, release):
    kind, rate, channels, bits, count, *rest = spec
    target = OUT / f"external-{name}.flac"
    target.unlink(missing_ok=True)
    width = bits // 8
    frames = list(sig.samples(kind, rate, channels, count, bits, 0))
    if (rest[0] if rest else {}).get("from_zero_down"):
        # Every channel starts at 0 and goes down (the first sample minus the signal), so the first residual of a fixed predictor crosses from 0 to a negative value.
        frames = [tuple(f0 - v for f0, v in zip(frames[0], frame)) for frame in frames]
    raw = b"".join((v & ((1 << bits) - 1)).to_bytes(width, "little") for frame in frames for v in frame)
    program = flac_tool.driver(release, "flac_unextended_driver.c")
    result = subprocess.run([str(program), str(target), str(bits), str(channels), str(rate), str(level), str(count)], input=raw, capture_output=True)
    if result.returncode != 0 or not target.exists():
        raise SystemExit(f"flac_unextended_driver failed for {name}: {result.stderr}")
    return target, {"tool": f"libFLAC {release} (built from its release tarball by flac_tool.py), called by flac_unextended_driver.c with samples not sign-extended to 32 bits",
                    "arguments": [f"level {level}"], "input": describe(spec)}


def encode_ffmpeg(name, spec, arguments, mode, work, release=None):
    suffix = "ogg" if mode == "ogg" else "flac"
    target = OUT / f"external-{name}.{'ogg' if mode == 'ogg' else 'flac'}"
    for old in [*OUT.glob(f"external-{name}.flac"), *OUT.glob(f"external-{name}.ogg")]:
        old.unlink()
    (work / "in.wav").write_bytes(make_input(spec))
    out = work / f"out.{suffix}"
    out.unlink(missing_ok=True)
    program = str(ffmpeg_tool.build(release)) if release else "ffmpeg"
    if mode == "pipe":
        result = subprocess.run([program, "-y", "-loglevel", "error", "-i", str(work / "in.wav"), *arguments, "-f", "flac", "pipe:1"], capture_output=True)
        out.write_bytes(result.stdout)
    else:
        result = subprocess.run([program, "-y", "-loglevel", "error", "-i", str(work / "in.wav"), *arguments, str(out)], capture_output=True)
    if result.returncode != 0 or not out.exists() or out.stat().st_size == 0:
        raise SystemExit(f"ffmpeg failed for {name}: {result.stderr}")
    shutil.copy(out, target)
    provenance = "built from its release tarball by ffmpeg_tool.py" if release else "ffmpeg package of Ubuntu 24.04"
    return target, {"tool": f"{tool_version([program, '-version'])} ({provenance})", "arguments": arguments, "input": describe(spec)}


def manifest_path(path):
    return path.with_name(path.name.rsplit(".", 1)[0] + ".expected.json")


# stem of a fixture: what its manifest's description says it tests.
DESCRIPTIONS = {
    "external-metaflac-replaygain": "A FLAC file that metaflac 1.4.3 --add-replay-gain tagged: the reference loudness, a track and an album gain that differ, and their peaks, in the Vorbis comment.",
    "external-unextended-24-stereo-libflac-1.2.1": "A 24-bit 48 kHz stereo file written by libFLAC 1.2.1 through its API (flac_unextended_driver.c) with samples that are not sign-extended to 32 bits, which stream_encoder.h says they must be, of a signal that starts at 0 and goes down: a negative sample goes in as an unsigned 24-bit value, so the fixed predictors' residuals where the signal crosses 0 are huge, the file is much larger than the flac program's encode of the same audio, the MD5 holds and the decoded samples leave the 24-bit range.",
    "external-unextended-16-stereo-libflac-1.2.1": "A 16-bit 44.1 kHz stereo file written by libFLAC 1.2.1 through its API (flac_unextended_driver.c) with samples that are not sign-extended to 32 bits: the same case as the 24-bit file, at 16 bits.",
    "external-ffmpeg-level-5-from-aac-stereo": "The 16-bit stereo decode of a 64 kbps AAC file (measurement/lossy-stereo-aac-64k.flac) coded again by FFmpeg's native encoder at level 5, a signal whose frames do not use all the room of level 5 (the guess names every level that fits).",
    "external-16-stereo-b4608-q15": "A 16-bit 44.1 kHz stereo file of flac 1.5.0 at level 5 with the block size set to 4,608 samples and the coefficient precision to 15 (`-q 15`), the source of the remux next to it.",
    "external-ffmpeg-remux-libflac-16-stereo-b4608-q15": "The file external-16-stereo-b4608-q15.flac copied by `ffmpeg -c copy`: FFmpeg's vendor string over libFLAC's frames, written by `flac -5 -b 4608 -q 15`, which gives predictors of 13 to 15 bits.",
    "external-24-stereo-b4608": "A 24-bit 48 kHz stereo file of flac 1.5.0 at level 5 with the block size set to 4,608 samples (libFLAC 1.1.0 to 1.1.3's default), the source of the remux next to it.",
    "external-ffmpeg-remux-libflac-24-stereo-b4608": "The file external-24-stereo-b4608.flac copied by `ffmpeg -c copy`: FFmpeg's vendor string over libFLAC's frames with linear predictors of precision 15 at 24 bits and a block of 4,608, which the compression level guess must not take for FFmpeg's levels.",
}


def build_manifest(path, encoder):
    result = build_frames_manifest(path, encoder)
    if path.stem in DESCRIPTIONS:
        result["description"] = DESCRIPTIONS[path.stem]
    if path.stem in STATED:
        result["statedLevels"] = STATED[path.stem]
    return result


def build_frames_manifest(path, encoder):
    data = path.read_bytes()
    is_ogg = data[:4] == b"OggS"
    if is_ogg:
        return ogg_manifest(path, data, encoder)
    result = m.manifest(data, 0, len(data), {"regions": [{"name": "FLAC", "offset": 0, "length": len(data)}], "encoder": encoder})
    # flac 1.5.0 refuses the samples that leave the bit depth of the files written without sign extension.
    result["crosscheck"] = {"flac_test": "unextended" not in path.stem}
    return result


def ogg_manifest(path, data, encoder):
    """The FLAC stream of an Ogg file: the packets the pages hold, as the Ogg mapping lays them out (RFC 9639, section 10.1), read as a
    native stream is from a copy whose packets are joined; each metadata block and frame then takes the place of its packet in the file."""
    import ogg_model as o
    pages, _ = o.read_pages(data)
    packets = next(iter(o.stream_packets(data, pages).values()))["packets"]
    first = packets[0]["data"]
    blocks = [packets[0]]
    index = 1
    last = bool(first[13] & 0x80)
    while not last and index < len(packets):
        blocks.append(packets[index])
        last = bool(packets[index]["data"][0] & 0x80)
        index += 1
    native = b"fLaC" + first[13:] + b"".join(p["data"] for p in packets[1:])
    result = m.manifest(native, 0, len(native), {"encoder": encoder})

    def place(ranges):
        return ranges[0][0], ranges[-1][0] + ranges[-1][1] - ranges[0][0]

    # The metadata blocks and frames of the native copy, in the order of the packets that hold them.
    metadata = result["metadata"]
    frames = result["frames"]
    result["metadata"] = []
    for k, block in enumerate(metadata):
        packet = packets[k]
        ranges = [(r[0] + 13, r[1] - 13) for r in packet["ranges"][:1]] if k == 0 else packet["ranges"]
        offset, length = place(ranges)
        result["metadata"].append({**block, "offset": offset, "length": length})
    result["frames"] = []
    for k, frame in enumerate(frames):
        packet = packets[len(metadata) + k]
        offset, length = place(packet["ranges"])
        result["frames"].append({**frame, "offset": offset, "length": length, "ranges": [list(r) for r in packet["ranges"]]})
    result["length"] = len(data)
    result["skipped"] = []
    result["regions"] = [{"name": "Ogg", "offset": 0, "length": len(data)}]
    result["ogg"] = {"header_packets": (first[7] << 8) | first[8], "packets": len(packets), "last_granule": pages[-1]["granule"]}
    result["crosscheck"] = {"flac_test": True}
    return result


def main():
    only_manifests = "--manifests-only" in sys.argv
    chosen = [a for a in sys.argv[1:] if not a.startswith("--")]
    if not only_manifests:
        missing = [tool for tool in ("flac", "ffmpeg") if shutil.which(tool) is None]
        if missing:
            raise SystemExit(f"Missing {', '.join(missing)}; install flac and ffmpeg, or pass --manifests-only.")
    OUT.mkdir(parents=True, exist_ok=True)
    count = 0
    everything = {**{n: ("flac", s, a, None, None) for n, (s, a) in FLAC_FIXTURES.items()},
                  **{n: ("flac", s, a, None, r) for n, (r, s, a) in FLAC_RELEASE_FIXTURES.items()},
                  **{n: ("unextended", s, [str(level)], None, r) for n, (r, s, level) in UNEXTENDED_FIXTURES.items()},
                  **{n: ("ffmpeg", s, a, mode, None) for n, (s, a, mode) in FFMPEG_FIXTURES.items()},
                  **{n: ("ffmpeg", s, a, "file", r) for n, (r, s, a) in FFMPEG_RELEASE_FIXTURES.items()},
                  **{n: ("ffmpeg", s, a, "ogg", r) for n, (r, s, a) in FFMPEG_OGG_RELEASE_FIXTURES.items()}}
    unused = sorted(set(STATED) - {f"external-{n}" for n in [*everything, *RECODES, *REMUXES]})
    if unused:
        raise SystemExit(f"STATED names no fixture: {', '.join(unused)}")
    with tempfile.TemporaryDirectory() as work:
        for name, (tool, spec, arguments, mode, release) in everything.items():
            ogg = "--ogg" in arguments or mode == "ogg"
            path = OUT / f"external-{name}.{'ogg' if ogg else 'flac'}"
            if only_manifests or (chosen and name not in chosen):
                if not path.exists() or not manifest_path(path).exists():
                    raise SystemExit(f"No fixture or manifest for {name} to take the encoder from; run the script without --manifests-only.")
                encoder = json.loads(manifest_path(path).read_text(encoding="utf-8"))["encoder"]
            elif tool == "unextended":
                path, encoder = encode_unextended(name, spec, int(arguments[0]), pathlib.Path(work), release)
            elif tool == "flac":
                path, encoder = encode_flac(name, spec, arguments, pathlib.Path(work), release)
            else:
                path, encoder = encode_ffmpeg(name, spec, arguments, mode, pathlib.Path(work), release)
            manifest_path(path).write_text(json.dumps(build_manifest(path, encoder), indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
            count += 1
        for name, (source, tool, arguments) in RECODES.items():
            path = OUT / f"external-{name}.flac"
            if only_manifests or (chosen and name not in chosen):
                encoder = json.loads(manifest_path(path).read_text(encoding="utf-8"))["encoder"]
            else:
                work_dir = pathlib.Path(work)
                decoded = work_dir / "recode.wav"
                subprocess.run(["flac", "-d", "-s", "-f", "-o", str(decoded), str(OUT.parent / source)], check=True)
                if tool == "flac":
                    result = subprocess.run(["flac", "-s", "-f", *arguments, str(decoded), "-o", str(path)], capture_output=True, text=True)
                    version = f"{tool_version(['flac', '--version'])} (flac package of Ubuntu 24.04)"
                else:
                    result = subprocess.run(["ffmpeg", "-y", "-loglevel", "error", "-i", str(decoded), *arguments, str(path)], capture_output=True, text=True)
                    version = f"{tool_version(['ffmpeg', '-version'])} (ffmpeg package of Ubuntu 24.04)"
                if result.returncode != 0:
                    raise SystemExit(f"{tool} failed for {name}: {result.stderr}")
                encoder = {"tool": version, "arguments": arguments, "recoded": f"tests/fixtures/{source}, decoded by flac -d"}
            manifest_path(path).write_text(json.dumps(build_manifest(path, encoder), indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
            count += 1
        for name, source in REMUXES.items():
            path = OUT / f"external-{name}.flac"
            if only_manifests or (chosen and name not in chosen):
                encoder = json.loads(manifest_path(path).read_text(encoding="utf-8"))["encoder"]
            else:
                result = subprocess.run(["ffmpeg", "-y", "-loglevel", "error", "-i", str(OUT / source), "-c", "copy", str(path)], capture_output=True)
                if result.returncode != 0:
                    raise SystemExit(f"ffmpeg failed for {name}: {result.stderr}")
                encoder = {"tool": f"{tool_version(['ffmpeg', '-version'])} (ffmpeg package of Ubuntu 24.04)", "arguments": ["-c", "copy"], "remuxed": source}
            manifest_path(path).write_text(json.dumps(build_manifest(path, encoder), indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
            count += 1
    print(f"Wrote {count} {'manifests' if only_manifests else 'fixtures'} to {OUT}")


if __name__ == "__main__":
    main()
