#!/usr/bin/env python3
"""Compares the samples that Encspect's measurements keep of a Vorbis stream with the samples FFmpeg and oggdec write for it
(docs/formats/vorbis.md, "Decoding"; docs/design/lossy-decoders.md, "As built: Vorbis"; docs/development.md, "Vorbis decoding").

    crosscheck_vorbis_trims.py [--cli CMD] [--ffmpeg PATH] [FILE ...]

CMD runs the built CLI, for example "dotnet src/Encspect.Cli/bin/Release/net11.0/encspect.dll" (the default is that path relative to the repository). With no FILE
the script takes every Vorbis file of tests/fixtures/ogg and tests/fixtures/matroska whose only audio stream is one Vorbis stream.

For each file the analyzer's `--measure` figure "samples" (what its measurements keep after the start and end trimming, Matroska's DiscardPadding and Gap Trimming) is
compared with:

- FFmpeg (`-f f32le`) for Matroska files, which trims the end by the DiscardPadding of the last block (FFmpeg does not drop what a page's position discards, so it is
  not compared on Ogg files);
- oggdec for Ogg files, which trims by granule positions as libvorbis does (the start, the end and what a position after a gap discards).

A file the analyzer does not measure (libvorbis refuses its headers, and it is not decoded) is skipped. DIFFERENT pins the counts of the files where a reference writes
another count, with what is known; such a line prints OPEN, and the run fails if either count changes. The exit status is 1 where a count differs without being listed.
"""

import argparse
import json
import pathlib
import shlex
import subprocess
import sys
import tempfile

import vorbis_tool

import mediainfo_tool

HERE = pathlib.Path(__file__).resolve().parent
ROOT = HERE.parents[1]
FIXTURES = ROOT / "tests" / "fixtures"
DEFAULT_CLI = "dotnet " + str(ROOT / "src" / "Encspect.Cli" / "bin" / "Release" / "net11.0" / "encspect.dll")

# Files where a reference's count is known to differ from the analyzer's, by reference, with what is known. Printed as OPEN; not a failure.
DIFFERENT = {
    ("vorbis-discard-padding-large.mka", "ffmpeg"): (21504, 21632, "the padding (2,646 samples) is more than the last packet returns (128): the analyzer takes 128, FFmpeg 6.1.1 drops nothing from a frame shorter than the padding, so it writes every sample of the packet"),
    ("vorbis-discard-padding-laced.mka", "ffmpeg"): (21432, 21232, "the padding (200 samples) is on a laced block of three frames: FFmpeg 6.1.1 applies a block's padding to every frame of a laced block and drops nothing from a frame shorter than the padding (probed with 1 to 4 laced frames and paddings of 50, 100 and 200: the shortfall is frames x padding, and 0 for 200 on one frame of 128), so it writes 400 fewer than the file's 21,632; RFC 9559 gives the padding per Block, as the analyzer reads it"),
    ("vorbis-cut-last-packet.ogg", "oggdec"): (39936, 26816, "the file ends inside its last page, whose whole packets the analyzer decodes and libogg drops with the page"),
    ("vorbis-cut-mid-page.ogg", "oggdec"): (35840, 32768, "the file ends inside its last page, whose whole packets the analyzer decodes and libogg drops with the page"),
    ("vorbis-end-page-repeated.ogg", "oggdec"): (38412, 39436, "oggdec decodes the packet after the repeated end-of-stream page, which the analyzer withholds after a gap (1,024 samples, the same packet crosscheck_vorbis_pcm.py lists): 38,412 kept and 1,024 withheld make the report's 39,436"),
    ("vorbis-packet-errors.ogg", "oggdec"): (11264, 8192, "oggdec writes 1,024 fewer for each packet that codes no block, a reader behavior (docs/design/official-decoder-crosschecks.md, \"Today\"; docs/formats/ogg.md, \"keep\"): the analyzer agrees with libvorbis fed packet by packet"),
    ("vorbis-skip-before-first.ogg", "oggdec"): (29696, 28672, "the same difference: oggdec writes 1,024 fewer for the one packet that codes no block"),
}


# The files that hold a Vorbis stream beside another stream (of Vorbis or of another codec), which the check does not take (it counts one stream's samples), each with the reason. A listed file
# of one Vorbis stream, and an unlisted file of several streams, fails the run.
SEVERAL_STREAMS = {
    "vorbis-ident-invalid.ogg": "its manifest lists two Vorbis streams",
    "vorbis-setup-invalid.ogg": "its manifest lists seven Vorbis streams",
    "vorbis-setup-truncated.ogg": "its manifest lists three Vorbis streams",
    "vorbis-vendor-variants.ogg": "its manifest lists two Vorbis streams",
    "external-ffmpeg-two-audio.mka": "its manifest lists an AAC stream and a Vorbis stream",
    "external-mkvmerge-pcm-vorbis.mka": "its manifest lists a PCM stream and a Vorbis stream",
    "external-mkvmerge-vorbis-aac.mka": "its manifest lists a Vorbis stream and an AAC stream",
    "external-mkvmerge-vorbis-pcm.mka": "its manifest lists a Vorbis stream and a PCM stream",
}

# The files the analyzer measures no stream of (libvorbis refuses the headers, or the track is encrypted), each with the reason. A listed file the analyzer measures, and an unlisted file it does
# not, fails the run.
NOT_MEASURED = {
    "vorbis-header-layout.ogg": "the stream is not decoded: libvorbis refuses its headers",
    "encrypted-vorbis.mka": "the track is encrypted, so its frames are not read",
    "vorbis-private-zlib-framing.mka": "the track's frames are in a private zlib framing, which the analyzer does not read",
}


def default_files():
    files = []
    for pattern in ("ogg/*.ogg", "matroska/*.mka", "matroska/*.webm"):
        for path in sorted(FIXTURES.glob(pattern)):
            manifest = path.with_suffix(".expected.json")
            if not manifest.exists():
                UNPINNED.append(f"{path.name}: has no manifest, so the check cannot tell whether it holds a Vorbis stream")
                continue
            data = json.loads(manifest.read_text(encoding="utf-8"))
            codecs = [s.get("codec") for s in data.get("stream_infos") or data.get("streams") or []]
            if codecs == ["Vorbis"]:
                files.append(path)
                if path.name in SEVERAL_STREAMS:
                    UNPINNED.append(f"{path.name}: holds one Vorbis stream, so its SEVERAL_STREAMS entry is not needed: remove it")
            elif "Vorbis" in codecs:
                if path.name not in SEVERAL_STREAMS:
                    UNPINNED.append(f"{path.name}: holds a Vorbis stream beside others ({codecs}) and is not in SEVERAL_STREAMS")
                seen_several.add(path.name)
    UNPINNED.extend(f"{name}: listed in SEVERAL_STREAMS and holds no several streams with Vorbis" for name in sorted(set(SEVERAL_STREAMS) - seen_several))
    return files


UNPINNED = []
seen_several = set()


def analyzer(cli, path):
    result = subprocess.run(shlex.split(cli) + ["--measure", "--json", str(path)], capture_output=True, text=True)
    if result.returncode not in (0, 1):
        return None
    streams = mediainfo_tool.plain(json.loads(result.stdout))[0]["streams"]
    if len(streams) != 1 or "measurements" not in streams[0]:
        return None
    m = streams[0]["measurements"]
    return m["samples"], m.get("trimmedSamples", 0), m["channels"]


def ffmpeg_samples(ffmpeg, path, channels):
    result = subprocess.run([ffmpeg, "-v", "error", "-nostdin", "-i", str(path), "-f", "f32le", "-acodec", "pcm_f32le", "-"], capture_output=True)
    if result.returncode != 0 or not result.stdout:
        return None
    return len(result.stdout) // (4 * channels)


def oggdec_samples(path, channels):
    with tempfile.TemporaryDirectory() as temp:
        target = pathlib.Path(temp) / "out.raw"
        result = subprocess.run(["oggdec", "--raw", "-o", str(target), str(path)], capture_output=True, preexec_fn=vorbis_tool.raise_stack)
        if result.returncode < 0:
            raise SystemExit(f"oggdec was ended by signal {-result.returncode} on {path}")
        if result.returncode != 0 or not target.exists():
            return None
        return target.stat().st_size // (2 * channels)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--cli", default=DEFAULT_CLI)
    parser.add_argument("--ffmpeg", default="ffmpeg")
    parser.add_argument("files", nargs="*", type=pathlib.Path)
    args = parser.parse_args()
    files = args.files or default_files()
    failed = compared = 0
    if not args.files:
        for problem in UNPINNED:
            print(f"FAIL {problem}")
            failed += 1
    not_measured = set()
    for path in files:
        found = analyzer(args.cli, path)
        if found is None:
            not_measured.add(path.name)
            if path.name in NOT_MEASURED:
                print(f"skip {path.name}: the analyzer does not measure the stream: {NOT_MEASURED[path.name]}")
            else:
                print(f"FAIL {path.name}: the analyzer does not measure the stream, and the file is not in NOT_MEASURED")
                failed += 1
            continue
        if path.name in NOT_MEASURED:
            print(f"FAIL {path.name}: the analyzer measures the stream, so its NOT_MEASURED entry is not needed: remove it")
            failed += 1
        samples, trimmed, channels = found
        notes = []
        problems = []
        for reference, count in (("ffmpeg", ffmpeg_samples(args.ffmpeg, path, channels) if path.suffix != ".ogg" else None),
                                 ("oggdec", oggdec_samples(path, channels) if path.suffix == ".ogg" else None)):
            if count is None:
                if (path.suffix == ".ogg") == (reference == "oggdec"):
                    problems.append(f"{reference} writes no samples")
                continue
            compared += 1
            pinned = DIFFERENT.get((path.name, reference))
            if pinned is not None:
                if (samples, count) == pinned[:2]:
                    notes.append(f"OPEN {reference} {count}: {pinned[2]}")
                else:
                    problems.append(f"{reference} writes {count}, the analyzer keeps {samples}; the pinned counts are {pinned[1]} and {pinned[0]}")
            elif count == samples:
                notes.append(f"{reference} {count}")
            else:
                problems.append(f"{reference} writes {count}")
        if problems:
            failed += 1
            print(f"FAIL {path.name}: the analyzer keeps {samples} ({trimmed} trimmed); " + "; ".join(problems))
        else:
            label = "OPEN" if any(n.startswith("OPEN") for n in notes) else "ok  "
            print(f"{label} {path.name}: {samples} samples ({trimmed} trimmed) = " + ", ".join(notes))
    if not args.files:
        for name in sorted(set(NOT_MEASURED) - not_measured):
            print(f"FAIL {name}: listed in NOT_MEASURED, and the analyzer measures it or it is no fixture: remove it")
            failed += 1
    print(f"{compared} counts compared with FFmpeg and oggdec over {len(files)} files, {failed} failed")
    sys.exit(1 if failed else 0)


if __name__ == "__main__":
    main()
