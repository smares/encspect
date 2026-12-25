#!/usr/bin/env python3
"""Compares the PCM of Encspect's MPEG audio decoder with the reference output of the ISO/IEC 13818-4 conformance streams that the decoder covers
(docs/design/lossy-decoders.md, "Conformance material per format"; docs/development.md, "MPEG audio decoding").

    conformance_mpeg_pcm.py [--pcmdump CMD] [--analyzer CLI] [--only NAME ...] [CACHE]

ISO publishes 35 audio conformance streams of ISO/IEC 13818-4 with the output of its reference decoder (the 16-bit samples of each channel, `testNN_l.pcm`
and `testNN_r.pcm`). They are downloaded into CACHE (default .cache/conformance, checked by SHA-256 against tests/conformance/mpeg2-audio.json, the manifest
conformance_mpeg_audio.py uses) and never committed (ISO's license lets them be used unmodified for the purpose of the standard).

The decoder outputs the channels of the configuration, left, right, center, the surround channels or the second stereo program, then the LFE, which it holds for 96 samples
(the reference's LFE file has a twelfth of the samples of a frame), so the 22 MPEG-1 Layer II streams with the multichannel extension are compared with the reference's dematrixed
channel files, the eight (test07, 08, 10, 12, 13, 17, 20 and 21) that keep part of their data in an extension bitstream with that file beside them. test22 (MPEG-1 Layer I with an
extension, whose archive holds only dematrixed channels) and test23's multichannel part (Layer III) are left out, so test23's base stereo and test24 to test34 are compared besides. mctoolamed
(derived from the ISO reference software, built from the pinned source and run as a black box, with the extension bitstream where there is one) is a second column: its channel files
against the same reference, for every multichannel stream; it says "n/a" where it cannot be built.

Each stream is dumped by tests/Encspect.PcmDump and compared by compare_pcm.py against the interleaved 16-bit reference: the analyzer's floats are rounded
to nearest (halves up) and clipped to 16 bits, then per channel the largest difference may be 2 LSB and the RMS 1 LSB (docs/development.md, "Comparing decoded
PCM"). A stream outside the bound fails the run and is reported to the lead, not widened for.

The MPEG-1 compliance bitstreams of ISO/IEC 11172-4 (tests/conformance/mpeg1-audio.json) follow. They are ISO's, bought, so only the private repository serves them
(without ENCSPECT_PRIVATE_TOKEN they are skipped) and they are never committed. The Layer I and II streams fl1 to fl16 and the Layer III stream compl have a reference output of
24 bits, against which the floats are held to 2.6.3 and Annex A of 11172-4 (RMS below 2^-15 / sqrt(12) of full scale, largest magnitude at most 2^-14; compare_pcm.py's float bounds).
The standard defines that criterion on its sine sweep (fl8 and compl); the other streams are held to it too, which is stricter.
The reference outputs of the Layer I and II streams are text, one hex string a line. The other ten Layer III streams have no reference output: the analyzer (--analyzer, the release CLI) must report
exactly the findings the manifest lists, and they are decoded and compared with minimp3 and FFmpeg as crosscheck_mpeg_pcm.py compares the fixtures.

Exit status 0 where every stream is within the bound, 1 where one is not.
"""

import argparse
import array
import json
import os
import pathlib
import shlex
import subprocess
import sys
import tarfile
import tempfile

HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import crosscheck_mpeg_pcm  # noqa: E402
import downloads  # noqa: E402
import mctoolamed_tool  # noqa: E402
import minimp3_tool  # noqa: E402

ROOT = HERE.parents[1]
MANIFEST = ROOT / "tests" / "conformance" / "mpeg2-audio.json"
MANIFEST_MPEG1 = ROOT / "tests" / "conformance" / "mpeg1-audio.json"
DEFAULT_ANALYZER = ROOT / "src" / "Encspect.Cli" / "bin" / "Release" / "net10.0" / "encspect"
DEFAULT_PCMDUMP = "dotnet " + str(ROOT / "tests" / "Encspect.PcmDump" / "bin" / "Release" / "net10.0" / "Encspect.PcmDump.dll")


SPEAKERS = {"front left": "l", "front right": "r", "front center": "c", "back left": "ls", "back right": "rs", "back center": "s", "LFE": "lfe"}


def channel_files(directory, stream):
    """The reference's file of each speaker of the stream's layout, in the layout's order; the two channels of a second program are testNN_l2.pcm and testNN_r2.pcm."""
    discrete = iter(["l2", "r2"])
    files = []
    for speaker in stream["channel_layout"]:
        suffix = next(discrete) if speaker == "discrete" else SPEAKERS[speaker]
        files.append((speaker, find(directory, f"{stream['name']}_{suffix}.pcm")))
    return files


def hold(samples, width, times):
    """Each sample of a file repeated times: the reference's LFE at the output's rate."""
    out = bytearray()
    for i in range(0, len(samples), width):
        out += samples[i:i + width] * times
    return bytes(out)


def multichannel_reference(directory, stream, samples):
    """The reference of a multichannel stream as one raw file of interleaved little-endian samples in the layout's order, and the sample width."""
    files = channel_files(directory, stream)
    planes = []
    width = None
    for speaker, path in files:
        if path is None:
            return None, None
        data = path.read_bytes()
        if speaker == "LFE":
            frames = len(data) // 2
            data = hold(data, 2, samples // frames)
        planes.append(data)
        width = len(data) // samples
    planes = [swap(p, width) for p in planes]
    out = bytearray(len(planes[0]) * len(planes))
    for c, plane in enumerate(planes):
        for k in range(width):
            out[c * width + k::width * len(planes)] = plane[k::width]
    return bytes(out), width


def mctoolamed_column(binary, directory, stream):
    """Largest difference in LSB between mctoolamed's channels and the reference's, over the samples both have; None where it cannot be run."""
    if binary is None or stream["name"] == "test35":
        # test35's reference has 24 bits ("represented with 24 bit accuracy") and mctoolamed writes 16.
        return None
    path = directory / stream["file"]
    extension = directory / stream["extension_file"] if stream.get("extension_file") else None
    channels, lfe = mctoolamed_tool.decode_pcm(binary, path, extension)
    files = channel_files(directory, stream)
    worst = 0
    wide = [(s, f) for s, f in files if s != "LFE"]
    if len(channels) < len(wide):
        return float("inf")
    pairs = [(c, f) for c, (s, f) in zip(channels, wide)]
    if lfe is not None:
        pairs.extend((lfe, f) for s, f in files if s == "LFE")
    for samples, reference in pairs:
        if reference is None:
            continue
        ref = swap(reference.read_bytes(), 2)
        count = min(len(samples), len(ref)) // 2
        a = memoryview(samples[:2 * count]).cast("h")
        b = memoryview(ref[:2 * count]).cast("h")
        worst = max(worst, max((abs(x - y) for x, y in zip(a, b)), default=0))
    return worst


def fetch(manifest, stream, cache):
    cache.mkdir(parents=True, exist_ok=True)
    archive = cache / f"{stream['name']}.tar.gz"
    url = manifest["source"] + archive.name
    downloads.fetch([url, downloads.archived(url, manifest["archive_year"]), downloads.private(f"mirrors/conformance/mpeg2-audio/{archive.name}")], stream["archive_sha256"], archive)
    target = cache / stream["name"]
    if not (target / "done").exists():
        with tarfile.open(archive) as tar:
            tar.extractall(target, filter="data")
        (target / "done").write_text("")
    return target


def find(directory, name):
    matches = [p for p in directory.rglob(name) if p.is_file()]
    return matches[0] if matches else None


def swap(samples, width):
    """The reference's samples are big-endian (the first samples of test24_l.pcm read -6306, -7145 as 0xE75E, 0xE417 in file order); returns little-endian ones."""
    out = bytearray(samples)
    for k in range(width):
        out[k::width] = samples[width - 1 - k::width]
    return bytes(out)


def interleave(left, right, width):
    """Two files of mono samples as one of interleaved stereo samples."""
    out = bytearray(len(left) * 2)
    for i in range(0, len(left), width):
        out[2 * i:2 * i + width] = left[i:i + width]
        out[2 * i + width:2 * i + 2 * width] = right[i:i + width]
    return bytes(out)


def to_float(samples24):
    """Little-endian 24-bit samples as float32 at full scale 1.0 (the reference of test34 "represented with 24 bit accuracy")."""
    import array
    values = array.array("f", (int.from_bytes(samples24[i:i + 3], "little", signed=True) / 8388608.0 for i in range(0, len(samples24), 3)))
    return values.tobytes()


def compare_multichannel(args, stream, directory, path, temporary, mctoolamed):
    """One multichannel stream: Encspect's channels against the reference's dematrixed files, and mctoolamed's against the same; returns 1 where Encspect is outside the bound."""
    column = mctoolamed_column(mctoolamed, directory, stream)
    second = "n/a" if column is None else f"largest {column} LSB"
    label = f"{stream['name']} ({stream['version']} Layer {stream['layer']}, {stream['multichannel']['configuration']}, {stream['sample_rate']} Hz)"
    dump = temporary / stream["name"]
    result = subprocess.run(shlex.split(args.pcmdump) + [str(dump), str(path)], capture_output=True)
    manifest_file = dump / f"0000-{path.name}.pcm.json"
    if result.returncode != 0 or not manifest_file.exists():
        print(f"FAIL {label}: PcmDump exits {result.returncode}")
        return 1
    info = json.loads(manifest_file.read_text())["streams"][0]
    reference, width = multichannel_reference(directory, stream, info["samples"])
    if reference is None or info["channels"] != len(stream["channel_layout"]):
        print(f"FAIL {label}: the decoder outputs {info['channels']} channels of the stream's {len(stream['channel_layout'])}, or a reference file is missing")
        return 1
    fmt = "int16"
    if width == 3:
        reference, fmt = to_float(reference), "float32"
    raw = dump / "reference.raw"
    raw.write_bytes(reference)
    outcome = subprocess.run([sys.executable, str(HERE / "compare_pcm.py"), str(manifest_file), "--reference", str(raw), "--reference-format", fmt,
                              "--reference-channels", str(info["channels"]), "--json"], capture_output=True, text=True)
    if outcome.returncode == 2:
        print(f"FAIL {label}: {outcome.stderr.strip()}")
        return 1
    data = json.loads(outcome.stdout)
    worst = max(data["channels"], key=lambda c: c["max"])
    state = "FAIL" if outcome.returncode != 0 else "ok  "
    print(f"{state} {label}: largest {worst['max']:.3g} {data['unit']}, RMS {worst['rms']:.3g} {data['unit']}; mctoolamed: {second}")
    failed = 1 if outcome.returncode != 0 else 0
    if stream.get("multilingual_channels"):
        failed |= compare_multilingual(stream, directory, label, manifest_file, dump)
    return failed


def compare_multilingual(stream, directory, label, manifest_file, dump):
    """The multilingual channels, which Encspect decodes as a stream of their own, against testNN_m1.pcm and on; returns 1 where they are outside the bound."""
    count = stream["multilingual_channels"]
    info = next((s for s in json.loads(manifest_file.read_text())["streams"] if s["codec"] == "mpeg-multilingual"), None)
    files = [find(directory, f"{stream['name']}_m{i + 1}.pcm") for i in range(count)]
    if info is None or info["channels"] != count or None in files:
        print(f"FAIL {label}: no stream of {count} multilingual channels, or a reference file is missing")
        return 1
    planes = [swap(f.read_bytes(), 2) for f in files]
    reference = bytearray(len(planes[0]) * count)
    for c, plane in enumerate(planes):
        for k in range(2):
            reference[c * 2 + k::2 * count] = plane[k::2]
    raw = dump / "multilingual.raw"
    raw.write_bytes(bytes(reference))
    only = dump / "multilingual.pcm.json"
    only.write_text(json.dumps({"file": "", "streams": [info]}))
    outcome = subprocess.run([sys.executable, str(HERE / "compare_pcm.py"), str(only), "--reference", str(raw), "--reference-format", "int16",
                              "--reference-channels", str(count), "--json"], capture_output=True, text=True)
    if outcome.returncode == 2:
        print(f"FAIL {label}: {outcome.stderr.strip()}")
        return 1
    data = json.loads(outcome.stdout)
    worst = max(data["channels"], key=lambda c: c["max"])
    state = "FAIL" if outcome.returncode != 0 else "ok  "
    print(f"{state} {label}, {count} multilingual channels at {info['sampleRate']} Hz: largest {worst['max']:.3g} {data['unit']}, RMS {worst['rms']:.3g} {data['unit']}; "
          f"{info['samples']} samples written of {len(planes[0]) // 2} in the reference")
    return 1 if outcome.returncode != 0 else 0

# The differences of the MPEG-1 compliance streams without a reference output from minimp3 and FFmpeg, added to the tables of crosscheck_mpeg_pcm.py for this run
# (docs/development.md, "MPEG audio decoding").
EMPHASIS_FRAMES = [[9 * 1152, 10 * 1152], [11 * 1152, 12 * 1152]]  # hecommon's frames with the emphasis field 50/15 us and CCITT J.17
MPEG1_EXPLAINED = {
    "he_mode.bit": {"ffmpeg": "the command line downmixes the stereo frames of this mono-first stream with a gain of 1/sqrt(2) a channel, the analyzer averages them"},
    "hecommon.bit": {reference: "the analyzer applies the de-emphasis the header names, the reference decoder does not" for reference in ("minimp3", "ffmpeg")},
}
MPEG1_FFMPEG_RANGES = {"he_mode.bit": [[10 * 1152, 110 * 1152]], "hecommon.bit": EMPHASIS_FRAMES}
MPEG1_MINIMP3_RANGES = {"hecommon.bit": EMPHASIS_FRAMES}
MPEG1_ONLY_IN_MINIMP3 = {"sin1k0db.bit": [[0, 3360], [365184, 366336]]}  # main data before the stream, and the last frame, cut short


def fetch_mpeg1(manifest, entry, cache):
    """The pinned file of the private repository in the cache, or None without a token where neither the download cache nor the path holds its pinned bytes."""
    address = downloads.private(f"{manifest['private_folder']}/{entry['file']}")
    path = cache / entry["file"]
    path.parent.mkdir(parents=True, exist_ok=True)
    held = path.exists() and downloads.sha256(path) == entry["sha256"]
    if not downloads.has_token(address) and not held and downloads.cached(entry["sha256"]) is None:
        return None
    downloads.fetch([address], entry["sha256"], path)
    return path


def hex_bytes(path):
    """The bytes a text file of the insert spells in hex."""
    return bytes.fromhex("".join(path.read_text(encoding="ascii").split()))


def pcm_dump(args, path, directory):
    """The stream's manifest and its entry, or None."""
    result = subprocess.run(shlex.split(args.pcmdump) + [str(directory), str(path)], capture_output=True)
    manifest_file = directory / f"0000-{path.name}.pcm.json"
    if result.returncode != 0 or not manifest_file.exists():
        return None
    return manifest_file, json.loads(manifest_file.read_text())["streams"][0]


def analyzer_findings(args, path):
    """The codes of the report's findings."""
    result = subprocess.run([str(args.analyzer), "--ndjson", str(path)], capture_output=True, text=True)
    codes = set()

    def walk(node):
        if isinstance(node, dict):
            if "severity" in node and "code" in node:
                codes.add(node["code"])
            for value in node.values():
                walk(value)
        elif isinstance(node, list):
            for value in node:
                walk(value)

    for line in result.stdout.splitlines():
        walk(json.loads(line))
    return codes if result.stdout else None


def compare_reference(args, stream, path, reference, temporary):
    """A stream of the insert with a reference output; returns 1 where the analyzer is outside the bound."""
    label = f"{stream['name']} (MPEG-1 Layer {stream['layer']}, {stream['sample_rate']} Hz)"
    dumped = pcm_dump(args, path, temporary / stream["name"])
    if dumped is None:
        print(f"FAIL {label}: PcmDump writes no stream")
        return 1
    manifest_file, info = dumped
    per_frame = 384 if stream["layer"] == "I" else 1152
    if info["channels"] != stream["channels"] or info["samples"] != stream["frames"] * per_frame:
        print(f"FAIL {label}: the decoder outputs {info['channels']} channels of {info['samples']} samples")
        return 1
    text = reference.read_text(encoding="ascii").split()
    samples = array.array("f", (int.from_bytes(bytes.fromhex(x), "big", signed=True) / 8388608.0 for x in text))
    if sys.byteorder == "big":
        samples.byteswap()
    raw = temporary / stream["name"] / "reference.raw"
    raw.write_bytes(samples.tobytes())
    outcome = subprocess.run([sys.executable, str(HERE / "compare_pcm.py"), str(manifest_file), "--reference", str(raw), "--reference-format", "float32",
                              "--reference-channels", str(info["channels"]), "--json"], capture_output=True, text=True)
    if outcome.returncode == 2:
        print(f"FAIL {label}: {outcome.stderr.strip()}")
        return 1
    data = json.loads(outcome.stdout)
    worst = max(data["channels"], key=lambda c: c["max"])
    # The reference goes on after the last frame (the synthesis filter's tail and zeros to a whole block), which the analyzer does not output; nothing else may be left out.
    length = len(samples) // info["channels"]
    tail = [[info["samples"], length]] if length > info["samples"] else []
    failed = outcome.returncode != 0 or data["notComparedOnlyInAnalyzer"] or data["notComparedOnlyInReference"] != tail
    left_out = "" if data["notComparedOnlyInReference"] == tail else f"; reference positions not compared {data['notComparedOnlyInReference']}"
    print(f"{'FAIL' if failed else 'ok  '} {label}: largest {worst['max']:.3g} {data['unit']}, RMS {worst['rms']:.3g} {data['unit']}{left_out}")
    return 1 if failed else 0


def he_mode_against_minimp3(args, path, temporary):
    """crosscheck_mpeg_pcm.py compares no file whose frames change their number of channels with minimp3, so minimp3's stereo frames are averaged here as the analyzer
    averages them."""
    dumped = pcm_dump(args, path, temporary / "he_mode_minimp3")
    if dumped is None:
        print("FAIL he_mode.bit: PcmDump writes no stream")
        return 1
    target = temporary / "he_mode_minimp3" / "minimp3.f32"
    frames = minimp3_tool.decode_pcm(minimp3_tool.build_pcm(), path, target)
    raw = array.array("f", target.read_bytes())
    mixed = array.array("f")
    offset = 0
    for frame in frames:
        count, channels = frame["samples"], frame["channels"]
        mixed.extend(sum(raw[offset + i * channels:offset + (i + 1) * channels]) / channels for i in range(count))
        offset += count * channels
    _, problems = crosscheck_mpeg_pcm.compare(dumped[0], mixed.tobytes(), 1, "minimp3")
    print(f"FAIL he_mode.bit: {'; '.join(problems)}" if problems else "ok   he_mode.bit (minimp3, stereo frames averaged)")
    return 1 if problems else 0


def mpeg1(args, temporary):
    """The compliance bitstreams of ISO/IEC 11172-4; returns (streams compared, failures)."""
    manifest = json.loads(MANIFEST_MPEG1.read_text(encoding="utf-8"))
    streams = [s for s in manifest["streams"] if not args.only or s["name"] in args.only]
    cache = args.cache / "mpeg1-insert"
    decoded = temporary / "mpeg1-streams"
    decoded.mkdir()
    failed = checked = 0
    bare = []
    for stream in streams:
        stored = fetch_mpeg1(manifest, stream["stream"], cache)
        reference = fetch_mpeg1(manifest, stream["reference"], cache) if "reference" in stream else None
        if stored is None or ("reference" in stream and reference is None):
            print(f"skip {stream['name']}: the private repository needs ENCSPECT_PRIVATE_TOKEN")
            continue
        checked += 1
        path = decoded / stored.name
        path.write_bytes(hex_bytes(stored) if stored.suffix == ".mpg" else stored.read_bytes())
        found = analyzer_findings(args, path)
        if found != set(stream["findings"]):
            print(f"FAIL {stream['name']}: the analyzer reports {sorted(found) if found is not None else 'nothing'}, the manifest {stream['findings']}")
            failed += 1
        if reference is not None:
            failed += compare_reference(args, stream, path, reference, temporary)
        else:
            bare.append(path)
    if bare:
        for table, added in ((crosscheck_mpeg_pcm.EXPLAINED, MPEG1_EXPLAINED), (crosscheck_mpeg_pcm.FFMPEG_RANGES, MPEG1_FFMPEG_RANGES),
                             (crosscheck_mpeg_pcm.MINIMP3_RANGES, MPEG1_MINIMP3_RANGES), (crosscheck_mpeg_pcm.ONLY_IN_MINIMP3, MPEG1_ONLY_IN_MINIMP3)):
            table.update(added)
        crosscheck_mpeg_pcm.FFMPEG_NOTHING["he_free.bit"] = "FFmpeg does not read free format"
        crosscheck_mpeg_pcm.MINIMP3_NOTHING["he_mode.bit"] = "its frames change from one channel to two, so it is compared apart"
        failed += 1 if crosscheck_mpeg_pcm.main(["--pcmdump", args.pcmdump] + [str(p) for p in bare]) else 0
        if any(p.name == "he_mode.bit" for p in bare):
            failed += he_mode_against_minimp3(args, decoded / "he_mode.bit", temporary)
    if streams and not checked and os.environ.get("GITHUB_EVENT_NAME") in ("push", "schedule", "workflow_dispatch"):
        # Only a pull request from a fork has no secret; elsewhere a missing secret must not pass as a check.
        print("FAIL: no MPEG-1 compliance bitstream was checked: ENCSPECT_PRIVATE_TOKEN is not set")
        failed += 1
    return checked, failed


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("cache", nargs="?", type=pathlib.Path, default=ROOT / ".cache" / "conformance")
    parser.add_argument("--pcmdump", default=DEFAULT_PCMDUMP)
    parser.add_argument("--analyzer", type=pathlib.Path, default=DEFAULT_ANALYZER)
    parser.add_argument("--only", nargs="*", default=[])
    args = parser.parse_args(argv)
    manifest = json.loads(MANIFEST.read_text(encoding="utf-8"))
    streams = [s for s in manifest["streams"] if not args.only or s["name"] in args.only]
    failed = 0
    try:
        mctoolamed = mctoolamed_tool.build() if any("multichannel" in s for s in streams) else None
    except (SystemExit, OSError, Exception) as error:  # the source is fetched and built: a failure leaves the second column out
        print(f"note: mctoolamed is not available: {error}")
        mctoolamed = None
    with tempfile.TemporaryDirectory() as temporary:
        for stream in streams:
            directory = fetch(manifest, stream, args.cache)
            path = directory / stream["file"]
            if "multichannel" in stream:
                failed += compare_multichannel(args, stream, directory, path, pathlib.Path(temporary), mctoolamed)
                continue
            # Mono streams state their one file as testNN.pcm, dual channel streams name their programs testNN_I.pcm and testNN_II.pcm.
            left = next((f for n in (f"{stream['name']}_l.pcm", f"{stream['name']}.pcm", f"{stream['name']}_I.pcm") if (f := find(directory, n))), None)
            right = next((f for n in (f"{stream['name']}_r.pcm", f"{stream['name']}_II.pcm") if (f := find(directory, n))), None)
            if left is None or not path.exists():
                print(f"FAIL {stream['name']}: no stream or no left reference in the archive")
                failed += 1
                continue
            channels = 1 if stream["channels"] == 1 else 2
            both = find(directory, f"{stream['name']}.pcm")
            dump = pathlib.Path(temporary) / stream["name"]
            result = subprocess.run(shlex.split(args.pcmdump) + [str(dump), str(path)], capture_output=True)
            manifest_file = dump / f"0000-{path.name}.pcm.json"
            if result.returncode != 0 or not manifest_file.exists():
                print(f"FAIL {stream['name']}: PcmDump exits {result.returncode}")
                failed += 1
                continue
            # A stream with a multichannel extension (test22, test23) states the reference of its base stereo as testNN.pcm, interleaved; test22 has none, and its
            # left and right files are dematrixed channels the base does not carry.
            samples = json.loads(manifest_file.read_text())["streams"][0]["samples"]
            if both is not None and channels == 2 and both.stat().st_size == 2 * left.stat().st_size:
                reference, width = both.read_bytes(), both.stat().st_size // (2 * samples)
            elif find(directory, f"{stream['name']}.ext") is not None and both is None:
                print(f"skip {stream['name']}: its extension makes its left and right files dematrixed channels, and no file holds the base stereo")
                continue
            else:
                width = left.stat().st_size // samples
                reference = left.read_bytes() if channels == 1 else interleave(left.read_bytes(), right.read_bytes(), width)
            reference = swap(reference, width)
            fmt = "int16"
            bounds = []
            if width == 3:
                reference, fmt, bounds = to_float(reference), "float32", []
            raw = dump / "reference.raw"
            raw.write_bytes(reference)
            outcome = subprocess.run([sys.executable, str(HERE / "compare_pcm.py"), str(manifest_file), "--reference", str(raw), "--reference-format", fmt,
                                      "--reference-channels", str(channels), "--json"], capture_output=True, text=True)
            if outcome.returncode == 2:
                print(f"FAIL {stream['name']}: {outcome.stderr.strip()}")
                failed += 1
                continue
            data = json.loads(outcome.stdout)
            worst = max(data["channels"], key=lambda c: c["max"])
            only = data["notComparedOnlyInAnalyzer"] + data["notComparedOnlyInReference"]
            note = f"; positions only one side has: analyzer {data['notComparedOnlyInAnalyzer']}, reference {data['notComparedOnlyInReference']}" if only else ""
            if outcome.returncode != 0:
                failed += 1
                print(f"FAIL {stream['name']} (MPEG layer {stream['layer']}): largest {worst['max']:.3g} {data['unit']}, RMS {worst['rms']:.3g} {data['unit']}{note}")
            else:
                print(f"ok   {stream['name']} ({stream['version']} Layer {stream['layer']}, {stream['sample_rate']} Hz): largest {worst['max']:.3g} {data['unit']}, RMS {worst['rms']:.3g} {data['unit']}{note}")
    with tempfile.TemporaryDirectory() as temporary:
        count, failures = mpeg1(args, pathlib.Path(temporary))
    failed += failures
    print(f"{len(streams)} conformance streams of ISO/IEC 13818-4 and {count} of 11172-4 checked, {failed} outside the bound")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
