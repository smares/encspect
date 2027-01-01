#!/usr/bin/env python3
"""Checks tests/conformance/dts-hd-samples.json against real DTS files from the FFmpeg sample archive, which this repository does not commit: DTS-HD
Master Audio streams, 6.1, 96/24 and plain cores, frames padded with zero bytes and DTS in a WAVE file. The script downloads them into
a cache directory and checks each file's SHA-256 against the manifest before using it.

The Master Audio files are the only real source of the lossless extension's channel set sub-headers and navigation index (ETSI TS 102 114 8.3.2, 8.4.2): that
every CRC-16 of the headers holds, that the channel masks are in the order of Table 6-22 (the 7.1 file's sets are 0x627 and 0x180), and that
the downmix coefficients are counted as 8.3.2 (DownmixCoeffs) counts them (12 and 18) are what the real data settles. No real DTS:X or .dtshd file
could be found at a public address, so those have hand-built fixtures only.

Per file, ffprobe and MediaInfo must agree with the manifest, with their words mapped to the analyzer's (ffprobe's profile "DTS-HD MA" and
channel layout names, channel_layouts.py; MediaInfo's channels, sampling rate, bit depth, compression mode and commercial name). With --analyzer, the
analyzer's report (encspect --ndjson --hide frames) must match instead: the first stream, of a Master Audio file the lossless statistics and the DTS:X flags, and exactly
the warnings "findings" and the infos "info_findings" list.

With --pcmdump (and --analyzer), the lossless decoder is also compared with FFmpeg's, sample for sample, on real coded data. The analyzer does not decode
these files losslessly: their channels are coded against the lossy core. So the script takes each Master Audio file's first 300 frames and, in every channel
set sub-header, sets the residual flags to "coded as the original" and clears the embedded downmix flag (and remakes the CRC-16), at the places the
analyzer's report names. The band data stays as it is; both decoders then give the channels after prediction, pairwise decorrelation and assembly. The
derived files are FFmpeg's input only and stay in a temporary folder.

Needs curl, ffprobe and mediainfo. Usage:

    python3 scripts/fixtures/check_dts_hd_samples.py [cache directory]
    python3 scripts/fixtures/check_dts_hd_samples.py --analyzer path/to/encspect [--pcmdump CMD] [cache directory]
"""

import json
import pathlib
import subprocess
import sys
import tempfile
import types

import channel_layouts
import crosscheck_dts_pcm
import downloads
import dts_model
import mediainfo_tool as mi
import tool_versions

ROOT = pathlib.Path(__file__).resolve().parents[2]
MANIFEST = ROOT / "tests" / "conformance" / "dts-hd-samples.json"


def addresses(sample):
    """The file's address, then the Wayback Machine's copy of it where it has one."""
    return [sample["url"], *([downloads.archived(sample["url"], 2026)] if sample.get("archived", True) else [])]


def fetch(manifest, cache):
    cache.mkdir(parents=True, exist_ok=True)
    for sample in manifest["samples"]:
        downloads.fetch(addresses(sample), sample["sha256"], cache / sample["file"])


def normalized(speakers):
    speakers = list(speakers)
    if "side left" in speakers and "back left" not in speakers:
        speakers = ["back left" if s == "side left" else "back right" if s == "side right" else s for s in speakers]
    return sorted(speakers)


def tool_problems(path, sample):
    problems = []
    probe = json.loads(subprocess.run(["ffprobe", "-v", "error", *(["-f", "dts"] if sample["format"] == "DTS" else []), "-select_streams", "a:0", "-show_entries",
                                       "stream=codec_name,profile,sample_rate,channels,channel_layout,bits_per_raw_sample", "-of", "json", str(path)],
                                      capture_output=True, text=True, check=True).stdout)["streams"][0]
    expected = sample["ffprobe"]
    if probe["codec_name"] != "dts" or probe.get("profile") != expected["profile"]:
        problems.append(f"ffprobe finds {probe['codec_name']} with the profile {probe.get('profile')!r}, expected dts, {expected['profile']!r}")
    if int(probe["sample_rate"]) != sample["sample_rate"] or int(probe["channels"]) != sample["channels"]:
        problems.append(f"ffprobe finds {probe['sample_rate']} Hz and {probe['channels']} channels, the manifest {sample['sample_rate']} and {sample['channels']}")
    if probe.get("channel_layout") != expected["channel_layout"]:
        problems.append(f"ffprobe's channel layout is {probe.get('channel_layout')!r}, expected {expected['channel_layout']!r}")
    known = channel_layouts.FFMPEG.get(probe.get("channel_layout"))
    if known is None or normalized(known) != normalized(sample["layout"]):
        problems.append(f"ffprobe's channel layout {probe.get('channel_layout')} does not feed the manifest's speakers {sample['layout']}")
    if "storage_width" in sample and int(probe.get("bits_per_raw_sample", 0)) != sample["storage_width"]:
        problems.append(f"ffprobe's bits per raw sample {probe.get('bits_per_raw_sample')} is not the storage width {sample['storage_width']}")
    info = mi.read_or_problem(path, problems, full=True)
    if info is None:
        return problems
    audio = info["Audio"][0] if info["Audio"] else {}
    for key, value in sample["mediainfo"].items():
        if audio.get(key) != value:
            problems.append(f"MediaInfo's {key} is {audio.get(key)!r}, expected {value!r}")
    return problems


def statistic(report, name):
    return next((n["value"] for n in mi.walk(report["root"]) if n["name"] == name and n.get("kind") != "Frame"), None)


def lossless_problems(report, sample):
    problems = []
    for name, expected in (("Lossless Channel Sets", sample["channel_sets"]), ("Lossless Channels", sample["channels"]), ("Lossless Sample Rate", sample["sample_rate"]),
                           ("Lossless Source PCM Resolution", sample["bits_per_sample"]), ("Lossless Storage Bit Width", sample["storage_width"])):
        if statistic(report, name) != expected:
            problems.append(f"the analyzer's {name} is {statistic(report, name)}, the manifest {expected}")
    for name in ("HasDtsX", "HasDtsXImax"):
        if statistic(report, name) is not sample["has_dts_x"]:
            problems.append(f"the analyzer's {name} is {statistic(report, name)}, the manifest {sample['has_dts_x']}")
    return problems


def analyzer_problems(analyzer, path, sample):
    report = json.loads(subprocess.run([analyzer, "--ndjson", "--hide", "frames", str(path)], capture_output=True, text=True, check=True).stdout)
    problems = []
    if report.get("schemaVersion") != 1:
        problems.append(f"the analyzer writes report schema {report.get('schemaVersion')}, this script reads 1")
    if report["root"].get("value") != sample["format"]:
        problems.append(f"the analyzer's format is {report['root'].get('value')}, the manifest {sample['format']}")
    stream = report["streams"][0]
    for key, expected in (("codec", sample["codec"]), ("sampleRate", sample["sample_rate"]), ("channels", sample["channels"]), ("channelLayout", sample["layout"]),
                          ("bitsPerSample", sample["bits_per_sample"])):
        if stream.get(key) != expected:
            problems.append(f"the analyzer's {key} is {stream.get(key)}, the manifest {expected}")
    if "channel_sets" in sample:
        problems += lossless_problems(report, sample)
    serious = sorted({f["code"] for f in report["findings"] if f["severity"] != "Info"})
    if serious != sorted(sample["findings"]):
        problems.append(f"the analyzer reports {serious}, the manifest {sample['findings']}")
    infos = sorted({f["code"] for f in report["findings"] if f["severity"] == "Info"})
    if infos != sorted(sample["info_findings"]):
        problems.append(f"the analyzer reports the infos {infos}, the manifest {sample['info_findings']}")
    return problems


LOSSLESS_FRAMES = 300


def without_residual(analyzer, path):
    """The file with every channel set's channels stated as coded as the original audio and no embedded downmix."""
    report = json.loads(subprocess.run([analyzer, "--ndjson", str(path)], capture_output=True, text=True, check=True).stdout)
    data = bytearray(path.read_bytes())

    def put(node, value):
        for i in range(node["bitLength"]):
            at = node["offset"] * 8 + node["bitOffset"] + i
            mask = 0x80 >> (at % 8)
            data[at // 8] = data[at // 8] | mask if (value >> (node["bitLength"] - 1 - i)) & 1 else data[at // 8] & ~mask

    count = 0
    for node in mi.walk(report["root"]):
        fields = {child["name"]: child for child in node.get("children", [])}
        if not node["name"].startswith("Channel Set ") or "Residual Channel Encoding" not in fields:
            continue
        put(fields["Residual Channel Encoding"], (1 << fields["Residual Channel Encoding"]["bitLength"]) - 1)
        if "IsDownmixEmbedded" in fields:
            put(fields["IsDownmixEmbedded"], 0)
        start, size = fields["Header Size"]["offset"], fields["Header Size"]["value"]
        data[start + size - 2:start + size] = dts_model.crc16(data[start:start + size - 2]).to_bytes(2, "big")
        count += 1
    assert count > LOSSLESS_FRAMES // 2, f"{path.name}: only {count} channel set sub-headers in {LOSSLESS_FRAMES} frames"
    return bytes(data)


def pcm_problems(analyzer, pcmdump, path, work):
    data = path.read_bytes()
    sync = bytes.fromhex("7FFE8001")
    end = data.index(sync)
    for _ in range(LOSSLESS_FRAMES):
        end = data.index(sync, end + 4)
    cut = work / (path.stem.replace(" ", "-") + ".dts")
    cut.write_bytes(data[:end])
    cut.write_bytes(without_residual(analyzer, cut))
    difference = crosscheck_dts_pcm.compare_lossless(cut, types.SimpleNamespace(pcmdump=pcmdump, ffmpeg="ffmpeg"), work)
    return [f"the lossless decoding of the first {LOSSLESS_FRAMES} frames, residual flags set: {difference}"] if difference else []


def main():
    arguments = sys.argv[1:]
    analyzer = None
    if arguments[:1] == ["--analyzer"]:
        analyzer, arguments = arguments[1], arguments[2:]
    pcmdump = None
    if analyzer and arguments[:1] == ["--pcmdump"]:
        pcmdump, arguments = arguments[1], arguments[2:]
    cache = pathlib.Path(arguments[0] if arguments else ROOT / ".cache" / "dts-hd")
    manifest = json.loads(MANIFEST.read_text(encoding="utf-8"))
    mi.require()
    if analyzer is None:
        tool_versions.require("ffprobe")
    fetch(manifest, cache)
    problems = 0
    for sample in manifest["samples"]:
        path = cache / sample["file"]
        found = analyzer_problems(analyzer, path, sample) if analyzer else tool_problems(path, sample)
        if pcmdump and "channel_sets" in sample:
            with tempfile.TemporaryDirectory() as work:
                found += pcm_problems(analyzer, pcmdump, path, pathlib.Path(work))
        for problem in found:
            problems += 1
            print(f"{sample['file']}: {problem}")
    what = "Analyzed" if analyzer else "Checked"
    print(f"{what} {len(manifest['samples'])} DTS samples, {problems} problems.", file=sys.stderr)
    sys.exit(1 if problems else 0)


if __name__ == "__main__":
    main()
