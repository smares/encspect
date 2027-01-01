#!/usr/bin/env python3
"""Decides which jobs of ci.yml a change needs, and the platforms and test shards to run them on.

    changes.py --event pull_request          # diffs HEAD^1..HEAD (the merge commit of a pull request)
    changes.py --event pull_request --files-from list.txt   # for tests and local runs
    changes.py --event push                  # every job, on one platform

On a pull request only the jobs whose inputs changed run, and when the .NET-relevant changes all belong to format or tag
projects only the unit tests those can affect (scope.py, areas.json); on a push to main, the nightly schedule and
a manual run no job is skipped (except a manual run limited to one platform or shard). A pull request and a push run on one platform, the other two on all six; in the
nightly run the unit tests take one kind of Mac a night, Apple silicon and Intel in turn, and the unit tests of the Macs are a job of
their own, a few at a time. Whenever the change cannot be read, or a path is not known to any
area, everything runs: a skipped check must always be a deliberate decision.

Prints key=value lines for $GITHUB_OUTPUT (and to standard output with --print). A job's output has its
own job ID as its name, so the aggregate job (check_results.py) can tell a deliberate skip from a
skipped dependency.
"""

import argparse
import datetime
import fnmatch
import itertools
import json
import os
import pathlib
import re
import subprocess
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import scope as test_scope  # noqa: E402
import shards as shard_config  # noqa: E402

ROOT = pathlib.Path(__file__).resolve().parents[2]
FIXTURE_SCRIPTS = "scripts/fixtures"

# The cross-check jobs and what each one reads. "projects" are directories under src, "fixtures" are
# directories under tests/fixtures, "scripts" are the entry scripts whose imports (followed in
# scripts/fixtures) belong to the job, "globs" are the rest (C, C++ and PHP sources, the manifests).
AREAS = {
    "mpeg-crosscheck": {
        "projects": ["Encspect.Formats.MpegAudio", "Encspect.Tags.Id3", "Encspect.Tags.Ape", "Encspect.Tags.Lyrics3"],
        "fixtures": ["mpeg-audio", "dcc-studio", "tags"],
        "scripts": ["crosscheck_mpeg_fixtures.py", "conformance_mpeg_audio.py", "check_mp3pro_samples.py", "check_mpeg_sample_sets.py", "crosscheck_mpeg_pcm.py", "conformance_mpeg_pcm.py", "crosscheck_mpeg_dematrix.py", "compare_pcm.py", "crosscheck_mp3pro_pcm.py",
                    "mpeg_tables.py", "minimp3_tool.py", "crosscheck_mpeg_bandwidth.py", "minimp3_coded.py", "crosscheck_mpeg_gapless.py"],
        "globs": ["scripts/fixtures/*.c", "scripts/fixtures/*.php", "scripts/fixtures/make_*mpeg*", "scripts/fixtures/make_layer*",
                  "scripts/fixtures/make_vbr*", "scripts/fixtures/make_stats*", "scripts/fixtures/make_dcc_studio*", "scripts/fixtures/cro2_tool.py", "scripts/fixtures/make_*tag*", "scripts/fixtures/stream_stats.py",
                  "tests/conformance/mpeg2-audio.json", "tests/conformance/mpeg1-audio.json", "tests/conformance/mp3pro-samples.json", "tests/conformance/thomson-mp3-samples.json", "tests/conformance/private-mp3-samples.json", "third_party/**"],
    },
    "mp4-crosscheck": {
        "projects": ["Encspect.Formats.Mp4", "Encspect.Formats.Aac"],
        "fixtures": ["mp4", "aac", "alac"],
        "scripts": ["crosscheck_mp4_fixtures.py", "crosscheck_aac_pcm.py", "crosscheck_aac_drc_trace.py", "crosscheck_usac_pcm.py", "crosscheck_he_aac_pcm.py", "make_sbr_tables.py", "make_sbr_transposer_tables.py", "make_sbr_pvc_tables.py", "make_usac_lpd_tables.py", "make_usac_tables.py", "make_mps_tables.py", "make_ps_tables.py", "compare_pcm.py", "libxaac_tool.py", "check_usac_samples.py", "check_sbr_samples.py", "check_aac_conformance.py", "check_aac_tables.py", "dashif_systems.py", "gpac_tool.py"],
        "globs": ["scripts/fixtures/make_mp4*", "scripts/fixtures/aac_*", "scripts/fixtures/make_*aac*", "scripts/fixtures/make_*protection*",
                  "tests/conformance/usac-samples.json", "tests/conformance/sbr-samples.json", "tests/conformance/aac-conformance.json"],
    },
    "ogg-crosscheck": {
        "projects": ["Encspect.Formats.Matroska", "Encspect.Formats.Ogg", "Encspect.Formats.Opus", "Encspect.Formats.Speex", "Encspect.Formats.Vorbis", "Encspect.Tags.VorbisComment"],
        "fixtures": ["matroska", "ogg"],
        "scripts": ["crosscheck_ogg_fixtures.py", "crosscheck_vorbis_pcm.py", "crosscheck_vorbis_trims.py", "compare_pcm.py", "vorbis_tool.py", "speex_tool.py", "speex_tables.py", "crosscheck_speex_pcm.py", "vorbis_tables.py", "vorbis_walk.py", "vorbis_opus_model.py", "make_vorbis_stress_fixtures.py",
                    "crosscheck_opus_pcm.py", "opus_tool.py", "opus_tables.py", "make_opus_stress_fixtures.py"],
        "globs": ["scripts/fixtures/make_*ogg*", "scripts/fixtures/make_*vorbis*", "scripts/fixtures/ogg_model.py", "scripts/fixtures/vorbis_pcm.c", "scripts/fixtures/opus_pcm.c", "scripts/fixtures/speex_pcm.c"],
    },
    "musepack-crosscheck": {
        "projects": ["Encspect.Formats.Musepack", "Encspect.Tags.Ape"],
        "fixtures": ["musepack"],
        "scripts": ["crosscheck_musepack_fixtures.py", "crosscheck_musepack_pcm.py", "compare_pcm.py", "musepack_tables.py"],
        "globs": ["scripts/fixtures/*.c", "scripts/fixtures/*.cpp", "scripts/fixtures/make_*musepack*"],
    },
    "wavpack-crosscheck": {
        "projects": ["Encspect.Formats.WavPack", "Encspect.Tags.Ape"],
        "fixtures": ["wavpack"],
        "scripts": ["crosscheck_wavpack_fixtures.py", "crosscheck_wavpack_legacy_fixtures.py", "crosscheck_wavpack_dsd_pcm.py"],
        "globs": ["scripts/fixtures/*.c", "scripts/fixtures/make_*wavpack*", "scripts/fixtures/wavpack_*"],
    },
    "monkeys-audio-crosscheck": {
        "projects": ["Encspect.Formats.MonkeysAudio", "Encspect.Tags.Ape"],
        "fixtures": ["monkeys-audio"],
        "scripts": ["crosscheck_monkeys_audio_fixtures.py", "check_monkeys_audio_samples.py"],
        "globs": ["scripts/fixtures/make_*monkeys_audio*", "scripts/fixtures/monkeys_audio_*", "tests/conformance/monkeys-audio-samples.json"],
    },
    "flac-crosscheck": {
        "projects": ["Encspect.Formats.Flac", "Encspect.Tags.VorbisComment"],
        "fixtures": ["flac", "measurement"],
        "scripts": ["crosscheck_flac_fixtures.py", "crosscheck_measurement_fixtures.py", "nyquist_edge_model.py", "crosscheck_lossywav_figures.py", "crosscheck_lossywav_behavior.py", "ebur128_tool.py", "ebur128_driver.c", "check_ebu_loudness_set.py", "check_flac_test_bench.py"],
        "globs": ["scripts/fixtures/make_*flac*", "scripts/fixtures/flac_*", "scripts/fixtures/make_*measurement*", "scripts/fixtures/measurement_model.py", "tests/conformance/flac-test-bench.json"],
    },
    "tta-crosscheck": {
        "projects": ["Encspect.Formats.Tta", "Encspect.Tags.Ape"],
        "fixtures": ["tta"],
        "scripts": ["crosscheck_tta_fixtures.py", "crosscheck_tta_pcm.py", "compare_pcm.py", "libtta_tool.py"],
        "globs": ["scripts/fixtures/make_*tta*", "scripts/fixtures/tta_*"],
    },
    "optimfrog-crosscheck": {
        "projects": ["Encspect.Formats.OptimFrog", "Encspect.Tags.Ape"],
        "fixtures": ["optimfrog"],
        "scripts": ["crosscheck_optimfrog_fixtures.py", "optimfrog_tool.py"],
        "globs": ["scripts/fixtures/make_*optimfrog*", "scripts/fixtures/import_optimfrog*", "scripts/fixtures/optimfrog_*"],
    },
    "tak-crosscheck": {
        "projects": ["Encspect.Formats.Tak", "Encspect.Tags.Ape"],
        "fixtures": ["tak"],
        "scripts": ["crosscheck_tak_fixtures.py", "crosscheck_tak_pcm.py", "compare_pcm.py", "tak_tool.py", "check_tak_samples.py"],
        "globs": ["scripts/fixtures/make_*tak*", "scripts/fixtures/import_windows_tak*", "scripts/fixtures/tak_*", "scripts/fixtures/windows/*tak*", "scripts/fixtures/windows/TakTools.cs",
                  "tests/conformance/tak-samples.json"],
    },
    "alac-crosscheck": {
        "projects": ["Encspect.Formats.Alac"],
        "fixtures": ["alac"],
        "scripts": ["crosscheck_alac_fixtures.py", "crosscheck_alac_pcm.py", "alac_tool.py", "compare_pcm.py"],
        "globs": ["scripts/fixtures/make_*alac*", "scripts/fixtures/alac_*"],
    },
    "wav-crosscheck": {
        "projects": ["Encspect.Formats.Wav", "Encspect.Formats.Aiff"],
        "fixtures": ["wav", "aiff"],
        "scripts": ["crosscheck_wav_fixtures.py", "crosscheck_adpcm_gsm_pcm.py", "adpcm_model.py", "gsm_tool.py"],
        "globs": ["scripts/fixtures/make_wav_fixtures.py", "scripts/fixtures/make_external_wav_fixtures.py", "scripts/fixtures/make_aiff_fixtures.py",
                  "scripts/fixtures/make_external_aiff_fixtures.py", "scripts/fixtures/make_external_libsndfile_aiff_fixtures.py", "scripts/fixtures/aiff_model.py", "scripts/fixtures/wav_model.py", "scripts/fixtures/pcm_model.py"],
    },
    "asf-crosscheck": {
        "projects": ["Encspect.Formats.Asf", "Encspect.Formats.Wma"],
        "fixtures": ["asf"],
        "scripts": ["crosscheck_asf_fixtures.py", "crosscheck_wma_pcm.py", "wma_tables.py", "check_wmavoice_samples.py", "check_wma_samples.py", "wma1_microsoft_samples.py"],
        "globs": ["scripts/fixtures/make_*asf*", "scripts/fixtures/make_voice*", "scripts/fixtures/windows/**", "tests/conformance/wmavoice-samples.json",
                  "tests/conformance/wma-samples.json", "tests/conformance/wma1-microsoft-samples.json"],
    },
    "matroska-crosscheck": {
        "projects": ["Encspect.Formats.Matroska", "Encspect.Formats.Aac", "Encspect.Formats.Ac3", "Encspect.Formats.Dts", "Encspect.Formats.MpegAudio",
                     "Encspect.Formats.Opus", "Encspect.Formats.Vorbis"],
        "fixtures": ["matroska"],
        "scripts": ["crosscheck_matroska_fixtures.py", "matroska_tables.py"],
        "globs": ["scripts/fixtures/make_*matroska*", "scripts/fixtures/matroska_*model.py"],
    },
    "ac3-crosscheck": {
        "projects": ["Encspect.Formats.Ac3", "Encspect.Formats.Mp4"],
        "fixtures": ["ac3"],
        "scripts": ["crosscheck_ac3_fixtures.py", "crosscheck_ac3_pcm.py", "crosscheck_ac3_coreaudio.py", "crosscheck_ac3_oxideav.py", "crosscheck_ac3_dolby_mft.py", "crosscheck_ac3_nero_decode.py", "check_eac3_samples.py"],
        "globs": ["scripts/fixtures/*.c", "scripts/fixtures/make_*ac3*", "scripts/fixtures/emdf_model.py", "tests/conformance/eac3-samples.json"],
    },
    "dts-crosscheck": {
        "projects": ["Encspect.Formats.Dts", "Encspect.Formats.DtsHd", "Encspect.Formats.Mp4"],
        "fixtures": ["dts"],
        "scripts": ["crosscheck_dts_fixtures.py", "crosscheck_dts_pcm.py", "crosscheck_dts_core.py", "compare_pcm.py", "check_dts_hd_samples.py"],
        "globs": ["scripts/fixtures/*.c", "scripts/fixtures/make_*dts*", "scripts/fixtures/dts_*", "tests/conformance/dts-hd-samples.json"],
    },
    "truehd-crosscheck": {
        "projects": ["Encspect.Formats.TrueHd"],
        "fixtures": ["truehd"],
        "scripts": ["crosscheck_truehd_fixtures.py", "check_truehd_samples.py"],
        "globs": ["scripts/fixtures/make_*truehd*", "scripts/fixtures/truehd_*", "tests/conformance/truehd-samples.json"],
    },
    "sample-kit-crosscheck": {
        "projects": [],
        "fixtures": [],
        "scripts": ["crosscheck_sample_kit_fixtures.py"],
        "globs": ["scripts/fixtures/import_sample_kit*", "tests/fixtures/*/sample-kit/**"],
    },
}

# A change here concerns every job: the analysis every format goes through, the front end the
# cross-checks run, the modules every cross-check shares, and the pipeline itself.
SHARED = [
    "src/Encspect.Core.Abstractions/**", "src/Encspect.Host/**", "src/Encspect.Cli/**",
    "scripts/fixtures/downloads.py", "scripts/fixtures/mediainfo_tool.py", "scripts/fixtures/channel_layouts.py",
    ".github/workflows/**", ".github/actions/**", "scripts/ci/**",
    "Directory.Build.props", "Directory.Packages.props", "global.json", "Encspect.slnx", ".editorconfig", ".gitattributes",
]

# What the .NET jobs (build, tests, fuzz, formatting) read. Anything under these runs them.
DOTNET = ["src/**", "tests/**", "Directory.*.props", "Directory.Packages.props", "global.json", "*.slnx", ".editorconfig", ".gitattributes",
          "scripts/*.sh", ".github/workflows/**", ".github/actions/**", "scripts/ci/**", ".claude/settings.json"]

# Data only the cross-check scripts read (test_changes.py fails if a .NET project or test names it): not .NET input.
NOT_DOTNET = ["tests/conformance/**"]

# Documentation only: nothing here changes what the analyzer does. Markdown under src is a topic article
# (the host serves it, and DescriptionTests reads it), so it is code.
DOCS = ["docs/**", "LICENSE", "**/*.md"]

# Scripts that only write fixtures with encoders no job installs; a change reruns the reproducibility job.
FIXTURE_ONLY = ["scripts/fixtures/*_tool.py", "scripts/fixtures/make_*.py", "scripts/fixtures/import_*.py", "scripts/fixtures/*_specs.py",
                "scripts/fixtures/*_model.py", "scripts/fixtures/*_signal*.py", "scripts/fixtures/*_sources.py", "scripts/fixtures/*_source.py",
                "scripts/fixtures/check_sources.py", "scripts/fixtures/check_restricted_encoders.py", "scripts/fixtures/check_faac_sbr.py",
                "scripts/fixtures/ancillary_scan.py", "scripts/fixtures/vbr_tags.py", "scripts/fixtures/aac_tables.py",
                "scripts/fixtures/macos/**", "scripts/fixtures/r8brain_*"]

# Files that unit tests (and the GUI's) read without being .NET input themselves: a change runs the jobs listed and only the test classes of the files that
# name the token (scope.py), unless other changes decide otherwise. A background article is read by what loads the TopicLibrary; the GUI embeds the
# notices and the article files, so build-test runs for them. The release scripts are checked by the release workflow, which runs on a pull request that
# touches them, and by no job of this one; scripts/release/dotnet-pin.txt is read by the release workflow's test.
READERS = [
    {"paths": ["src/Encspect.Host/Topics/*.md"], "jobs": ["build-test", "unit-tests"], "token": "TopicLibrary"},
    {"paths": ["THIRD-PARTY-NOTICES.md"], "jobs": ["build-test", "unit-tests"], "token": "THIRD-PARTY-NOTICES.md"},
    {"paths": ["scripts/release/dotnet-pin.txt"], "jobs": ["unit-tests"], "token": "dotnet-pin.txt"},
    {"paths": ["LICENSE"], "jobs": ["unit-tests"], "token": '"LICENSE"'},
    {"paths": ["README.md", "CLAUDE.md", ".gitignore"], "jobs": ["unit-tests"], "token": "class RepositoryRootTests"},
    {"paths": ["docs/development.md", "docs/releases/**"], "jobs": ["unit-tests"], "token": '"docs"'},
]
RELEASE_SCRIPTS = ["scripts/release/**"]

CI_JOBS_DOTNET = ["build-test", "unit-tests", "shard-guard", "fuzz", "format"]
ALL_JOBS = CI_JOBS_DOTNET + ["fixtures"] + list(AREAS)
# The unit tests on the Macs, apart from the others so that few of them wait in GitHub's queue at a time (max-parallel in ci.yml).
MAC_JOB = "unit-tests-mac"
# Jobs of the nightly and manual runs only, never a pull request or a push, whatever changed (check_results.py): the random damage,
# half an hour of report, and the Macs, which only those events have.
NIGHTLY_JOBS = ["random-damage", MAC_JOB]

# A pull request and a push to main run on one platform; the nightly run and a manual run on all six (the lead, 2026-12-22): a merge
# started 28 macOS jobs, GitHub gives this repository two to four macOS runners at a time and drops a job that waits too long, so
# main's runs went red with every test passing.
FAST_PLATFORMS = [
    {"os": "ubuntu-26.04", "rid": "linux-x64"},
]
FULL_PLATFORMS = FAST_PLATFORMS + [
    {"os": "windows-latest", "rid": "win-x64"},
    {"os": "macos-latest", "rid": "osx-arm64"},
    {"os": "windows-11-arm", "rid": "win-arm64"},
    {"os": "ubuntu-26.04-arm", "rid": "linux-arm64"},
    {"os": "macos-15-intel", "rid": "osx-x64"},
]
# The nightly run's unit tests take these in turn: the 38 macOS jobs of one night waited for a runner longer than GitHub keeps a job.
MAC_PLATFORMS = ("osx-arm64", "osx-x64")
# The shards of the nightly run only are the timing tests (shards.json), which fail on the Intel Macs' runners: no run has them there.
NO_NIGHTLY_SHARDS = ("osx-x64",)


def glob_match(path, pattern):
    """fnmatch with ** crossing directories and * not."""
    regex = ""
    i = 0
    while i < len(pattern):
        if pattern.startswith("**/", i):
            regex += "(?:.*/)?"
            i += 3
        elif pattern.startswith("**", i):
            regex += ".*"
            i += 2
        elif pattern[i] == "*":
            regex += "[^/]*"
            i += 1
        elif pattern[i] == "?":
            regex += "[^/]"
            i += 1
        else:
            regex += re.escape(pattern[i])
            i += 1
    return re.fullmatch(regex, path) is not None


def matches(path, patterns):
    return any(glob_match(path, p) for p in patterns)


IMPORT = re.compile(r"^\s*import\s+(.+?)\s*(?:#.*)?$", re.MULTILINE)
FROM_IMPORT = re.compile(r"^\s*from\s+([A-Za-z_][A-Za-z0-9_]*)\s+import\b", re.MULTILINE)


def imported_modules(text):
    """The top-level module names a script imports: import a, b as c; from d import e."""
    names = set(FROM_IMPORT.findall(text))
    for clause in IMPORT.findall(text):
        for item in clause.split(","):
            name = item.strip().split(" ")[0].split(".")[0]
            if re.fullmatch(r"[A-Za-z_][A-Za-z0-9_]*", name):
                names.add(name)
    return names


def import_closure(entries, root=ROOT):
    """The scripts in scripts/fixtures that the entry scripts import, directly or not, entries included.
    A module is in the closure by name whether or not its file exists: a helper that a change deletes or
    renames must still run the jobs that imported it."""
    directory = root / FIXTURE_SCRIPTS
    seen = set()
    pending = list(entries)
    while pending:
        name = pending.pop()
        if name in seen:
            continue
        seen.add(name)
        if (directory / name).exists():
            text = (directory / name).read_text(encoding="utf-8", errors="replace")
            pending += [f"{module}.py" for module in imported_modules(text)]
    return seen


def area_matches(area, path, closure):
    spec = AREAS[area]
    if any(path.startswith(f"src/{p}/") for p in spec["projects"]):
        return True
    # The sample kit's folders are read by the sample-kit job alone: the other jobs walk the top of their fixture folders.
    if any(path.startswith(f"tests/fixtures/{d}/") for d in spec["fixtures"]) and not ("/sample-kit/" in path and area != "sample-kit-crosscheck"):
        return True
    if path.startswith(FIXTURE_SCRIPTS + "/") and path.count("/") == 2 and path.rsplit("/", 1)[1] in closure:
        return True
    return matches(path, spec["globs"])


def reader_of(path):
    return next((r for r in READERS if matches(path, r["paths"])), None)


def is_dotnet(path):
    return matches(path, DOTNET) and not is_docs(path) and not matches(path, NOT_DOTNET)


def is_fixture_readme(path):
    """The generated README of a fixture folder: read by the docs job's check alone, and no input to any other job."""
    return path.startswith("tests/fixtures/") and path.endswith("/README.md")


def is_docs(path):
    return matches(path, DOCS) and not path.startswith(("src/", "tests/"))


SOURCE_PROJECTS = {project for spec in AREAS.values() for project in spec["projects"]} | {"Encspect.Gui"}
TEST_FOLDERS = {"Encspect.Tests", "Encspect.Gui.Tests", "Encspect.Fuzz", "Encspect.PcmDump", "fixtures", "conformance"}
PARSER_PREFIXES = ("src/Encspect.Formats.", "src/Encspect.Tags.")

# What the fixtures job's scripts read outside scripts/ and tests/: check_aac_tables.py compares the Huffman
# and band tables in the AAC parser, and the SBR codebooks in Core.Abstractions, with aac_tables.py (Core.Abstractions is SHARED, so the
# second entry only documents the dependency).
FIXTURES_READ = ["src/Encspect.Formats.Aac/**", "src/Encspect.Core.Abstractions/SbrFormatData*.cs"]


def unknown_path(path):
    """A path no job is known to read: a new format, a new shared library, a data file of the fixture scripts.
    Anything unknown runs everything."""
    parts = path.split("/")
    if parts[0] == "src":
        return len(parts) < 3 or parts[1] not in SOURCE_PROJECTS
    if parts[0] == "tests":
        if len(parts) < 3 or parts[1] not in TEST_FOLDERS:
            return True
        if parts[1] == "fixtures":
            return len(parts) < 4 or (parts[2] != "fuzz" and not any(parts[2] in spec["fixtures"] for spec in AREAS.values()))
        return False
    if path.startswith(FIXTURE_SCRIPTS + "/"):
        top_level_script = path.count("/") == 2 and path.endswith(".py")
        return (not top_level_script and not any(matches(path, spec["globs"]) for spec in AREAS.values())
                and not matches(path, FIXTURE_ONLY))
    return False


def known_elsewhere(path):
    """Paths no cross-check reads and that are not shared either."""
    return (matches(path, ["src/Encspect.Gui/**", "tests/Encspect.Gui.Tests/**", "tests/Encspect.Tests/**", "tests/Encspect.Fuzz/**", "tests/Encspect.PcmDump/**"])
            or is_docs(path) or matches(path, FIXTURE_ONLY) or path == "scripts/ci_report.py")


def decide(event, files, root=ROOT, removed=()):
    """The job flags for a change; files is None when the change cannot be read. removed are the paths a change
    deleted or renamed away from."""
    flags = {job: True for job in ALL_JOBS}
    reason = "every job runs on " + event
    if event == "pull_request" and files is not None:
        flags = {job: False for job in ALL_JOBS}
        files = [f for f in files if f]
        closures = {area: import_closure(AREAS[area]["scripts"], root) for area in AREAS}
        reasons = []
        gone = [r for r in removed if r.startswith("scripts/")]
        if gone:
            flags = {job: True for job in ALL_JOBS}
            reasons.append(f"{gone[0]} was deleted or renamed, and what imported it cannot be told")
            files = []
        for path in files:
            if is_fixture_readme(path):
                continue
            reader = reader_of(path)
            if reader:
                for job in reader["jobs"]:
                    flags[job] = True
                continue
            if matches(path, RELEASE_SCRIPTS):
                continue
            if matches(path, SHARED):
                flags = {job: True for job in ALL_JOBS}
                reasons.append(f"{path} is shared")
                break
            if unknown_path(path):
                flags = {job: True for job in ALL_JOBS}
                reasons.append(f"{path} belongs to no known area")
                break
            hit = False
            for area in AREAS:
                if area_matches(area, path, closures[area]):
                    flags[area] = True
                    hit = True
            if is_dotnet(path):
                for job in CI_JOBS_DOTNET:
                    flags[job] = True
                hit = True
            if path.startswith(FIXTURE_SCRIPTS + "/") or path.startswith("tests/fixtures/") or path.startswith("tests/conformance/") or matches(path, FIXTURES_READ):
                flags["fixtures"] = True
                hit = True
            if path.startswith(PARSER_PREFIXES):
                # The cross-checks that run the analyzer over downloaded samples (ISO conformance, mp3PRO, Extended HE-AAC,
                # HE-AAC, Dolby's and FFmpeg's E-AC-3 files, FFmpeg's DTS-HD Master Audio files) are in these four jobs; any
                # parser's detection could start claiming those streams.
                flags["mpeg-crosscheck"] = flags["mp4-crosscheck"] = flags["ac3-crosscheck"] = flags["dts-crosscheck"] = True
                hit = True
            if not hit and not known_elsewhere(path):
                # An unknown path might be a new format or a new check: run everything.
                flags = {job: True for job in ALL_JOBS}
                reasons.append(f"{path} belongs to no known area")
                break
            if (path.startswith(FIXTURE_SCRIPTS + "/") and path.rsplit("/", 1)[1].startswith(("crosscheck_", "check_", "conformance_"))
                    and not any(path.rsplit("/", 1)[1] in c for c in closures.values()) and not matches(path, FIXTURE_ONLY)):
                flags = {job: True for job in ALL_JOBS}
                reasons.append(f"{path} is a check no job is known to run")
                break
        reason = "; ".join(reasons) if reasons else f"{len(files)} changed file(s)"
    elif event == "pull_request":
        reason = "the change could not be read, so every job runs"
    return flags, reason


# The events that run on every platform, and the tests of the nightly run only too (Category=Nightly, see shards.py): the schedule and a manual run.
NIGHTLY_EVENTS = ("schedule", "workflow_dispatch")


def test_matrix(os_list, shards, include_nightly, scope=None, chosen=None):
    """One entry per platform and shard the event runs: a shard of the nightly run only is left out of a pull request and a push,
    and so is a shard that the scope of a pull request leaves no test (the shard that takes the rest stays). chosen limits the entries to these shards; the filters still need all."""
    kept = [s for s in chosen or shards if shard_config.runs(s, include_nightly) and not (scope and test_scope.is_empty(scope, s))]
    return [{**p, "shard": s["name"], "filter": test_scope.shard_filter(scope, s, shards, include_nightly) if scope else shard_config.filter_for(shards, s["name"], include_nightly)}
            for p in os_list for s in kept if not (s.get("nightly") and p["rid"] in NO_NIGHTLY_SHARDS)]


def scope_of(event, files, removed=(), root=ROOT):
    """The scope of the unit tests of a pull request, or None when they run in full: every .NET-relevant changed path must
    belong to a format or tag area, and nothing may be deleted under scripts/."""
    if event != "pull_request" or files is None or any(r.startswith("scripts/") for r in removed):
        return None
    relevant = [f for f in files if f and is_dotnet(f)]
    readers = [r for f in files if f and (r := reader_of(f))]
    others = [f for f in relevant if not reader_of(f)]
    if readers and not others:
        return test_scope.plan_readers([r["token"] for r in readers], root)
    return test_scope.plan(others, root)


def platforms(event):
    """The platforms of the build and of the unit-test shards."""
    return FULL_PLATFORMS if event in NIGHTLY_EVENTS else FAST_PLATFORMS


def mac_of_the_night(day):
    """The Mac whose unit tests the nightly run of this day (UTC) runs. The count of days since year 1, not the day of the
    month, which has two odd days in a row where a month ends."""
    return MAC_PLATFORMS[day.toordinal() % 2]


def unit_platforms(event, os_list, day):
    """The platforms of the unit-test shards: the nightly run leaves out the Mac that is not the night's."""
    if event != "schedule":
        return os_list
    return [p for p in os_list if p["rid"] not in MAC_PLATFORMS or p["rid"] == mac_of_the_night(day)]


def split_by_mac(unit_tests, matrix):
    """The matrices of unit-tests and unit-tests-mac. Wanted unit tests with no entry at all are an error: without this,
    both jobs would be skipped on purpose."""
    if unit_tests and not matrix:
        raise SystemExit("the unit tests are wanted and no platform and shard is left")
    # A full manual run has both Macs: in turn, so that jobs waiting for one kind of runner do not hold up all of the other kind.
    kinds = [[e for e in matrix if e["rid"] == rid] for rid in MAC_PLATFORMS]
    macs = [e for pair in itertools.zip_longest(*kinds) for e in pair if e]
    return [e for e in matrix if e["rid"] not in MAC_PLATFORMS], macs


def only(flags, os_list, shards, platform, shard):
    """A manual run for one platform, one shard or both, to find the merge that broke a nightly run: the build and the unit tests
    of the platform, or the unit tests of the shard alone. Returns the flags, platforms and shards left; an unknown name is an error."""
    if platform:
        os_list = [p for p in os_list if platform in (p["os"], p["rid"])]
    if shard:
        shards = [s for s in shards if s["name"] == shard]
    if not os_list or not shards or not test_matrix(os_list, shards, True):
        raise SystemExit(f"no such platform or shard: {platform or 'all'}, {shard or 'all'}")
    if platform or shard:
        flags = {job: job == "unit-tests" or (job == "build-test" and not shard) for job in flags}
    return flags, os_list, shards


def decide_with_scope(event, files, removed=(), root=ROOT):
    """decide, and the scope of the unit tests when the change allows one (the reason then names it)."""
    flags, reason = decide(event, files, root, removed)
    scope = scope_of(event, files, removed, root) if flags["unit-tests"] else None
    return flags, reason + ("; " + scope.describe() if scope else ""), scope


def parse_name_status(text):
    """(paths, removed) from git diff --name-status: removed are deleted paths and the old paths of renames."""
    files, removed = [], []
    for line in text.splitlines():
        fields = line.split("\t")
        if len(fields) < 2:
            continue
        files += fields[1:]
        if fields[0][:1] in ("D", "R"):
            removed.append(fields[1])
    return files, removed


def changed_files(root=ROOT):
    """The files the pull request changes: the merge commit's first parent (the base branch) against the commit."""
    parents = subprocess.run(["git", "rev-list", "--parents", "-n", "1", "HEAD"], cwd=root, capture_output=True, text=True)
    if parents.returncode != 0 or len(parents.stdout.split()) != 3:
        return None, []
    diff = subprocess.run(["git", "diff", "--name-status", "HEAD^1", "HEAD"], cwd=root, capture_output=True, text=True)
    return parse_name_status(diff.stdout) if diff.returncode == 0 else (None, [])


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--event", default=os.environ.get("GITHUB_EVENT_NAME", "push"))
    parser.add_argument("--files-from", help="a file with one changed path per line (or git diff --name-status lines), or - for standard input")
    parser.add_argument("--platform", default=os.environ.get("ONLY_PLATFORM", ""), help="a manual run for one platform (its runner label or rid), or all")
    parser.add_argument("--shard", default=os.environ.get("ONLY_SHARD", ""), help="a manual run for one shard of shards.json")
    parser.add_argument("--date", type=datetime.date.fromisoformat, default=datetime.datetime.now(datetime.timezone.utc).date(),
                        help="the day of a nightly run, YYYY-MM-DD (UTC), which gives the Mac its unit tests run on; today")
    parser.add_argument("--print", action="store_true", help="print the outputs instead of appending them to $GITHUB_OUTPUT")
    args = parser.parse_args()

    if args.files_from:
        text = sys.stdin.read() if args.files_from == "-" else pathlib.Path(args.files_from).read_text()
        files, removed = parse_name_status(text) if "\t" in text else (text.splitlines(), [])
    else:
        files, removed = changed_files() if args.event == "pull_request" else (None, [])
    flags, reason, scope = decide_with_scope(args.event, files, removed)

    os_list = platforms(args.event)
    shards = chosen = shard_config.load()
    platform = "" if args.platform == "all" else args.platform
    limited = args.event == "workflow_dispatch" and bool(platform or args.shard)
    if limited:
        flags, os_list, chosen = only(flags, os_list, shards, platform, args.shard)
        reason = f"a manual run of {args.shard or 'every shard'} on {platform or 'every platform'}"
    include_nightly = args.event in NIGHTLY_EVENTS
    matrix = test_matrix(unit_platforms(args.event, os_list, args.date), shards, include_nightly, scope, chosen)
    summary = ""
    if args.event == "schedule":
        summary = f"unit tests on {mac_of_the_night(args.date)} tonight ({args.date}), on the other Mac the next night"
        reason += "; " + summary
    unit_tests = flags["unit-tests"]
    others, macs = split_by_mac(unit_tests, matrix)
    flags["unit-tests"] = unit_tests and bool(others)
    outputs = {job: "true" if on else "false" for job, on in flags.items()}
    outputs["random-damage"] = "true" if include_nightly and not limited else "false"
    outputs[MAC_JOB] = "true" if unit_tests and macs else "false"
    outputs["reason"] = reason
    outputs["build-matrix"] = json.dumps(os_list, separators=(",", ":"))
    outputs["test-matrix"] = json.dumps(others, separators=(",", ":"))
    outputs["mac-test-matrix"] = json.dumps(macs, separators=(",", ":"))
    if summary and "GITHUB_STEP_SUMMARY" in os.environ and not args.print:
        with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as out:
            out.write(f"The nightly run has the {summary}.\n")
    lines = [f"{k}={v}" for k, v in outputs.items()]
    if args.print or "GITHUB_OUTPUT" not in os.environ:
        print("\n".join(lines))
    else:
        with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as out:
            out.write("\n".join(lines) + "\n")
        print("\n".join(f"{job}: {outputs[job]}" for job in [*flags, MAC_JOB]), f"({reason})", sep="\n")
    return 0


if __name__ == "__main__":
    sys.exit(main())
