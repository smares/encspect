#!/usr/bin/env python3
"""Checks tests/conformance/truehd-samples.json against real Dolby TrueHD and MLP files from the FFmpeg sample archive, which this repository
does not commit: a commercial 5.1 stream of two substreams that begins with 13 units before its first major sync, two MLP stereo files, one
of them with IIR filters that carry state, and a Matroska file with a Dolby Atmos TrueHD stream, of which only what it states about its 16-channel
presentation is checked, against MediaInfo. The script downloads them into a cache directory and checks each file's SHA-256 against the manifest
before using it.

They are the real data the format description was checked against (docs/design/truehd-format.md, "Sources"): the lossless check of every
presentation holds over the whole of each file. Per file, ffprobe and MediaInfo must agree with the manifest, with their words mapped to the analyzer's
(ffprobe's codec and channel layout names, channel_layouts.py; MediaInfo's format, channels, sampling rate, bit depth and compression mode). With
--analyzer, the analyzer's report (encspect --ndjson --verify --hide frames) must match instead: the first stream, its samples, a verification that
holds with decoding, the units of its "Stereo Coding" tally by category ("stereo_coding"), and exactly the warnings "findings" and the infos
"info_findings" list. Without it, truehd_model.py's own count of the units by stereo coding must equal "stereo_coding", so the model and the analyzer
meet on the real files.

Needs curl, ffprobe and mediainfo. Usage:

    python3 scripts/fixtures/check_truehd_samples.py [cache directory]
    python3 scripts/fixtures/check_truehd_samples.py --analyzer path/to/encspect [cache directory]
"""

import json
import pathlib
import subprocess
import sys

import channel_layouts
import downloads
import mediainfo_tool as mi
import tool_versions
import truehd_model as model

ROOT = pathlib.Path(__file__).resolve().parents[2]
MANIFEST = ROOT / "tests" / "conformance" / "truehd-samples.json"


def addresses(sample):
    """The file's address, then the Wayback Machine's copy of it where it has one."""
    return [sample["url"], *([downloads.archived(sample["url"], 2026)] if sample.get("archived", True) else [])]


def fetch(manifest, cache):
    cache.mkdir(parents=True, exist_ok=True)
    for sample in manifest["samples"] + manifest["atmos_samples"]:
        downloads.fetch(addresses(sample), sample["sha256"], cache / sample["file"])


def normalized(speakers):
    """FFmpeg's 5.1(side) puts the surrounds at the side; the analyzer names a TrueHD surround pair back where no rear pair or center surround exists, as for AC-3 and DTS."""
    speakers = list(speakers)
    if "side left" in speakers and "back left" not in speakers:
        speakers = ["back left" if s == "side left" else "back right" if s == "side right" else s for s in speakers]
    return sorted(speakers)


def model_codings(path):
    """The units of the file by the coding of substream 0's matrices, the model's reading of each unit's first block."""
    data = path.read_bytes()
    framing = [("unit", offset, length) for offset, length in model.split_units(data)]
    codes = model.substream0_codings(data, framing, model.simulate(data, framing)["status"])
    return [codes.count(code) for code in range(len(model.STEREO_CODINGS))]


def tool_problems(path, sample):
    problems = []
    found = model_codings(path)
    if found != sample["stereo_coding"]:
        problems.append(f"the model counts the units by stereo coding as {found}, the manifest {sample['stereo_coding']}")
    forced = "truehd" if sample["codec"] == "Dolby TrueHD" else "mlp"
    probe = json.loads(subprocess.run(["ffprobe", "-v", "error", "-f", forced, "-select_streams", "a:0", "-show_entries",
                                       "stream=codec_name,sample_rate,channels,channel_layout,bits_per_raw_sample", "-of", "json", str(path)],
                                      capture_output=True, text=True, check=True).stdout)["streams"][0]
    expected = sample["ffprobe"]
    if probe["codec_name"] != expected["codec_name"]:
        problems.append(f"ffprobe finds {probe['codec_name']}, expected {expected['codec_name']}")
    if int(probe["sample_rate"]) != sample["sample_rate"] or int(probe["channels"]) != sample["channels"]:
        problems.append(f"ffprobe finds {probe['sample_rate']} Hz and {probe['channels']} channels, the manifest {sample['sample_rate']} and {sample['channels']}")
    if probe.get("channel_layout") != expected["channel_layout"]:
        problems.append(f"ffprobe's channel layout is {probe.get('channel_layout')!r}, expected {expected['channel_layout']!r}")
    known = channel_layouts.FFMPEG.get(probe.get("channel_layout"))
    if known is None or normalized(known) != normalized(sample["layout"]):
        problems.append(f"ffprobe's channel layout {probe.get('channel_layout')} does not feed the manifest's speakers {sample['layout']}")
    if int(probe.get("bits_per_raw_sample", 0)) != expected["bits_per_raw_sample"]:
        problems.append(f"ffprobe's bits per raw sample {probe.get('bits_per_raw_sample')} is not {expected['bits_per_raw_sample']}")
    info = mi.read_or_problem(path, problems, full=True)
    if info is None:
        return problems
    audio = info["Audio"][0] if info["Audio"] else {}
    for key, value in sample["mediainfo"].items():
        if audio.get(key) != value:
            problems.append(f"MediaInfo's {key} is {audio.get(key)!r}, expected {value!r}")
    return problems


def find_node(node, name):
    if node.get("name") == name:
        return node
    for child in node.get("children") or []:
        if (found := find_node(child, name)) is not None:
            return found
    return None


def analyzer_problems(analyzer, path, sample):
    report = mi.plain(json.loads(subprocess.run([analyzer, "--ndjson", "--verify", "--hide", "frames", str(path)], capture_output=True, text=True, check=True).stdout))
    problems = []
    if report.get("schemaVersion") != 1:
        problems.append(f"the analyzer writes report schema {report.get('schemaVersion')}, this script reads 1")
    if report["root"].get("value") != sample["format"]:
        problems.append(f"the analyzer's format is {report['root'].get('value')}, the manifest {sample['format']}")
    stream = report["streams"][0]
    for key, expected in (("codec", sample["codec"]), ("sampleRate", sample["sample_rate"]), ("channels", sample["channels"]), ("channelLayout", sample["layout"]),
                          ("bitsPerSample", sample["bits_per_sample"]), ("samples", sample["samples"])):
        if stream.get(key) != expected:
            problems.append(f"the analyzer's {key} is {stream.get(key)}, the manifest {expected}")
    verification = stream.get("verification") or {}
    if verification.get("isVerified") is not True or verification.get("decoding") != "decoded" or verification.get("decodedSamples") != sample["samples"]:
        problems.append(f"the analyzer's verification is {verification}, expected a verified stream decoded to {sample['samples']} samples")
    tally = find_node(report["root"], "Stereo Coding")
    counted = [int(next((c["value"] for c in (tally or {}).get("children", []) if c["name"] == name), "0").split()[0]) for name in model.STEREO_CODINGS]
    if counted != sample["stereo_coding"]:
        problems.append(f"the analyzer's Stereo Coding tally is {counted}, the manifest {sample['stereo_coding']}")
    series = next((c for c in stream.get("categorySeries", []) if c["name"] == "Stereo Coding"), None)
    if (series["total"] if series else 0) != sum(sample["stereo_coding"]):
        problems.append(f"the analyzer's Stereo Coding series counts {series['total'] if series else 0} units, the manifest {sum(sample['stereo_coding'])}")
    serious = sorted({f["code"] for f in report["findings"] if f["severity"] != "Info"})
    if serious != sorted(sample["findings"]):
        problems.append(f"the analyzer reports {serious}, the manifest {sample['findings']}")
    infos = sorted({f["code"] for f in report["findings"] if f["severity"] == "Info"})
    if infos != sorted(sample["info_findings"]):
        problems.append(f"the analyzer reports the infos {infos}, the manifest {sample['info_findings']}")
    return problems


def atmos_problems(analyzer, path, sample):
    """What the file states about its 16-channel presentation: the analyzer's statistics, or without --analyzer MediaInfo's figures."""
    if analyzer:
        report = mi.plain(json.loads(subprocess.run([analyzer, "--ndjson", "--verify", "--hide", "frames", str(path)], capture_output=True, text=True, check=True).stdout))
        found = {name: (find_node(report["root"], name) or {}).get("value") for name in sample["statistics"]}
        problems = [f"the analyzer's {name} is {found[name]!r}, the manifest {value!r}" for name, value in sample["statistics"].items() if found[name] != value]
        stream = report["streams"][0]
        # Each check the stream stores, as [checked, failed].
        checks = {c["name"]: [c["checked"], c["failed"]] for c in (stream.get("verification") or {}).get("checksums", []) if c["name"] in sample["checks"]}
        warnings = sorted({f["code"] for f in report["findings"] if f["severity"] != "Info"})
        infos = sorted({f["code"] for f in report["findings"] if f["severity"] == "Info"})
        levels = [[e["scope"], e.get("value")] for e in stream.get("statedLevels", []) if e["quantity"] == "dialogueLevel"]
        for what, value, expected in (("checks", checks, sample["checks"]), ("warnings", warnings, []), ("infos", infos, sample["info_findings"]),
                                      ("dialogue levels", levels, sample["dialogue_levels"])):
            if value != expected:
                problems.append(f"the analyzer's {what} are {value}, the manifest {expected}")
        return problems
    problems = []
    info = mi.read_or_problem(path, problems, full=True)
    if info is None:
        return problems
    extra = (info["Audio"][0] if info["Audio"] else {}).get("extra", {})
    return [f"MediaInfo's {key} is {extra.get(key)!r}, expected {value!r}" for key, value in sample["mediainfo"].items() if extra.get(key) != value]


def main():
    arguments = sys.argv[1:]
    analyzer = None
    if arguments[:1] == ["--analyzer"]:
        analyzer, arguments = arguments[1], arguments[2:]
    cache = pathlib.Path(arguments[0] if arguments else ROOT / ".cache" / "truehd")
    manifest = json.loads(MANIFEST.read_text(encoding="utf-8"))
    mi.require()
    if analyzer is None:
        tool_versions.require("ffprobe")
    fetch(manifest, cache)
    problems = 0
    for sample in manifest["samples"]:
        path = cache / sample["file"]
        found = analyzer_problems(analyzer, path, sample) if analyzer else tool_problems(path, sample)
        for problem in found:
            problems += 1
            print(f"{sample['file']}: {problem}")
    for sample in manifest["atmos_samples"]:
        for problem in atmos_problems(analyzer, cache / sample["file"], sample):
            problems += 1
            print(f"{sample['file']}: {problem}")
    what = "Analyzed" if analyzer else "Checked"
    print(f"{what} {len(manifest['samples']) + len(manifest['atmos_samples'])} Dolby TrueHD and MLP samples, {problems} problems.", file=sys.stderr)
    sys.exit(1 if problems else 0)


if __name__ == "__main__":
    main()
