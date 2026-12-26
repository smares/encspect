#!/usr/bin/env python3
"""Runs the analyzer on the FLAC decoder test bench and fails on any change of what it does with a file.

The bench is Martijn van Beurden's (https://github.com/ietf-wg-cellar/flac-test-files, CC0 1.0, commit COMMIT below), three groups of files whose READMEs say
what each file tests: subset (features any decoder should play or reject), uncommon (valid files outside the subset or rarely used) and faulty (invalid or
corrupted data). The files are not committed: each is downloaded once, pinned by its SHA-256 in tests/conformance/flac-test-bench.json, into .cache/flac-test-files.

For every file the JSON records the outcome of `encspect --verify`: each stream's decoding status, the decoded and stated samples, the sample rate, channels
and bit depth, whether the STREAMINFO MD5 of the decoded audio matched, differed or was not compared, and each finding's code with its count. A difference
fails the run (exit status 1); --record writes the outcomes of this run into the JSON, for a change that is meant.

    python3 scripts/fixtures/check_flac_test_bench.py [--analyzer PATH] [--record]

--analyzer is the CLI (default src/Encspect.Cli/bin/Release/net10.0/encspect).
"""

import json
import pathlib
import subprocess
import sys
import urllib.parse

import downloads

ROOT = pathlib.Path(__file__).resolve().parents[2]
PINS = ROOT / "tests" / "conformance" / "flac-test-bench.json"
CACHE = ROOT / ".cache" / "flac-test-files"
REPOSITORY = "https://raw.githubusercontent.com/ietf-wg-cellar/flac-test-files/"


def address(commit, name):
    return f"{REPOSITORY}{commit}/{urllib.parse.quote(name)}"


def sources():
    """(name, SHA-256, addresses) of every file, for check_sources.py."""
    pins = json.loads(PINS.read_text(encoding="utf-8"))
    for file in pins["files"]:
        yield file["name"], file["sha256"], [address(pins["commit"], file["name"])]


def download():
    paths = []
    for name, digest, addresses in sources():
        path = CACHE / name
        path.parent.mkdir(parents=True, exist_ok=True)
        downloads.fetch(addresses, digest, path)
        paths.append(path)
    return paths


def outcome(report):
    streams = []
    for stream in report["streams"]:
        verification = stream.get("verification", {})
        md5 = next((c for c in verification.get("checksums", []) if c["covers"] == "decodedAudio"), None)
        compared = "not compared" if md5 is None or not md5["checked"] else "differs" if md5["failed"] else "matches"
        streams.append({"decoding": verification.get("decoding"), "decodedSamples": verification.get("decodedSamples"), "samples": stream.get("samples"),
                        "sampleRate": stream.get("sampleRate"), "channels": stream.get("channels"), "bitsPerSample": stream.get("bitsPerSample"), "md5": compared})
    return {"streams": streams, "findings": {f["code"]: f.get("count", 1) for f in report["findings"]}}


def analyze(analyzer, paths):
    result = subprocess.run([str(analyzer), "--verify", "--ndjson", *map(str, paths)], capture_output=True, text=True, timeout=1800)
    if result.returncode != 0:
        raise SystemExit(f"{analyzer} exited with {result.returncode}: {result.stderr.strip()}")
    reports = {r["source"]: r for r in map(json.loads, result.stdout.splitlines())}
    return [outcome(reports[str(p)]) for p in paths]


def write(pins):
    files = ",\n".join("    " + json.dumps(f) for f in pins["files"])
    PINS.write_text(f'{{\n  "commit": "{pins["commit"]}",\n  "files": [\n{files}\n  ]\n}}\n', encoding="utf-8")


def main(arguments):
    analyzer = ROOT / "src" / "Encspect.Cli" / "bin" / "Release" / "net10.0" / "encspect"
    record = "--record" in arguments
    arguments = [a for a in arguments if a != "--record"]
    if arguments[:1] == ["--analyzer"] and len(arguments) == 2:
        analyzer = pathlib.Path(arguments[1]).resolve()
    elif arguments:
        raise SystemExit(__doc__)

    pins = json.loads(PINS.read_text(encoding="utf-8"))
    outcomes = analyze(analyzer, download())
    if record:
        for file, found in zip(pins["files"], outcomes):
            file["expected"] = found
        write(pins)
        print(f"recorded {len(outcomes)} outcomes in {PINS.relative_to(ROOT)}")
        return 0

    changed = 0
    for file, found in zip(pins["files"], outcomes):
        if file["expected"] != found:
            changed += 1
            print(f"{file['name']}:\n  expected {json.dumps(file['expected'])}\n  found    {json.dumps(found)}")
    print(f"{len(outcomes)} files, {changed} with another outcome than recorded")
    return 1 if changed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
