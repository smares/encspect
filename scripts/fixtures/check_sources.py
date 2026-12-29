#!/usr/bin/env python3
"""Downloads every pinned file the scripts fetch from every one of its addresses (downloads.py)
and checks its SHA-256 (and that FFmpeg's release holds every file ffmpeg_sources.py extracts), so the scheduled sources workflow notices when an original address or one
of its copies stops serving it, before the fallback is all that is left. A Wayback Machine address that fails while another address of
the same file serves its pinned bytes is a warning, not a problem: the Wayback Machine answers 404 now and then for captures
it lists (BladeEnc 0.92.0, 2026-11-08), and the file is still at hand. So is any address whose server answers with an error (HTTP 5xx) while
an address other than a Wayback Machine capture serves the pinned bytes: an outage of the original site (id3.org answered 500 for every page, 2026-11-28) is not a moved or
changed file, as a 404 or another SHA-256 would be, and those stay problems. A file that no address serves is always a problem. FAAC's releases are pinned by
the commits of their tags (faac_tool.py), which it asks the repositories that serve them for (both, but for 3.0, which the old one lacks), Apple's ALAC source by its commit (alac_tool.py), lossyWAV for POSIX by its commit (lossywav_tool.py), r8brain-free-src by its commit (r8brain_tool.py), the Helix A1 fork by its commit (helix_tool.py), Xiph's libvorbis releases by the commits of their tags (xiph_tool.py) and LAME-X 4.1.1 by the commit of its tag (lamex_tool.py).

Usage: python3 scripts/fixtures/check_sources.py [--list | --only FILE]
  --list       prints every (name, SHA-256, address, kind) as sorted JSON, without downloading; the LAME svn trees
               (tree digest), FAAC's tags (commit, one entry per repository) and each file of FFmpeg's release that
               ffmpeg_sources.py extracts (name "<archive>/<member>", the archive's digest and address) are entries too
  --only FILE  checks only the entries in FILE, in that form (the pull request check passes the ones it adds or changes)
"""

import id3_specs
import json
import pathlib
import re
import sys
import tempfile
import time

import a52_trace_tool
import alac_tool
import libxaac_tool
import aotuv_tool
import old_mkvmerge_tool
import aac_specs
import asf_specs
import blade_tool
import check_eac3_samples
import check_flac_test_bench
import check_monkeys_audio_samples
import check_mp3pro_samples
import check_mpeg_sample_sets
import check_sbr_samples
import check_tak_samples
import check_usac_samples
import check_wma_samples
import check_wmavoice_samples
import conformance_mpeg_audio
import dashif_systems
import downloads
import dts_specs
import faac_tool
import ffmpeg_sources
import ffmpeg91_tool
import ffmpeg_tool
import fhg_acm_tool
import fhg_tool
import flac_tool
import flac_encoders_tool
import gogo_tool
import hz8_mp3_tool
import lamex_tool
import msaudio_tool
import oxideav_mp3_tool
import flame_tool
import mp2enc_tool
import third_decoders_oxideav
import uzura_tool
import cro2_tool
import gpac_tool
import helix_tool
import lame_win_tool
import libdca_source
import libtta_tool
import lossywav_tool
import make_lossywav_fixtures
import matroska_specs
import mctoolame_tool
import m3e_tool
import mctoolamed_tool
import mp3pro_mpg123_tool
import monkeys_audio_tool
import musopen_tool
import optimfrog_tool
import mpeg_specs
import qtff_specs
import r8brain_tool
import philips_mc_tool
import plugger_tool
import plusv_tool
import musepack_tool
import old_lame_tool
import gsm_tool
import speex_tool
import opus_tool
import vorbis_tool
import tak_tool
import wavpack_legacy_tool
import wma1_microsoft_samples
import wavpack_tool
import xing_tool
import xiph_tool

ROOT = pathlib.Path(__file__).resolve().parents[2]
ARCHIVE_PAUSE = 5


def sources():
    """(name, SHA-256, addresses) of every file the scripts download."""
    iso = json.loads((ROOT / "tests" / "conformance" / "mpeg2-audio.json").read_text(encoding="utf-8"))
    for stream in iso["streams"]:
        name = f"{stream['name']}.tar.gz"
        yield name, stream["archive_sha256"], conformance_mpeg_audio.addresses(iso, name)
    mp3pro = json.loads((ROOT / "tests" / "conformance" / "mp3pro-samples.json").read_text(encoding="utf-8"))
    for sample in mp3pro["samples"]:
        yield sample["file"], sample["sha256"], check_mp3pro_samples.addresses(mp3pro, sample)
    for manifest in check_mpeg_sample_sets.load():
        for sample in manifest["samples"]:
            yield sample["file"], sample["sha256"], check_mpeg_sample_sets.addresses(manifest, sample)
    mpeg1 = json.loads((ROOT / "tests" / "conformance" / "mpeg1-audio.json").read_text(encoding="utf-8"))
    for stream in mpeg1["streams"]:
        for entry in (stream["stream"], stream.get("reference")):
            if entry:
                yield entry["file"], entry["sha256"], [downloads.private(f"{mpeg1['private_folder']}/{entry['file']}")]
    eac3 = json.loads((ROOT / "tests" / "conformance" / "eac3-samples.json").read_text(encoding="utf-8"))
    for sample in eac3["samples"]:
        yield sample["file"], sample["sha256"], check_eac3_samples.addresses(sample)
    usac = json.loads((ROOT / "tests" / "conformance" / "usac-samples.json").read_text(encoding="utf-8"))
    for sample in usac["samples"]:
        yield sample["file"], sample["sha256"], check_usac_samples.addresses(sample)
    sbr = json.loads((ROOT / "tests" / "conformance" / "sbr-samples.json").read_text(encoding="utf-8"))
    for sample in sbr["samples"]:
        yield sample["file"], sample["sha256"], check_sbr_samples.addresses(sample)
    wmavoice = json.loads((ROOT / "tests" / "conformance" / "wmavoice-samples.json").read_text(encoding="utf-8"))
    for sample in wmavoice["samples"]:
        yield sample["file"], sample["sha256"], check_wmavoice_samples.addresses(sample)
    wma = json.loads((ROOT / "tests" / "conformance" / "wma-samples.json").read_text(encoding="utf-8"))
    for sample in wma["samples"]:
        yield sample["file"], sample["sha256"], check_wma_samples.addresses(sample)
    for sample in wma1_microsoft_samples.samples():
        yield sample["file"], sample["sha256"], wma1_microsoft_samples.addresses(sample)
    monkeys = json.loads((ROOT / "tests" / "conformance" / "monkeys-audio-samples.json").read_text(encoding="utf-8"))
    for sample in monkeys["samples"]:
        yield sample["file"], sample["sha256"], check_monkeys_audio_samples.addresses(sample)
    tak = json.loads((ROOT / "tests" / "conformance" / "tak-samples.json").read_text(encoding="utf-8"))
    for sample in tak["samples"]:
        yield sample["file"], sample["sha256"], check_tak_samples.addresses(sample)
    yield mp3pro_mpg123_tool.ARCHIVE, mp3pro_mpg123_tool.SHA256, mp3pro_mpg123_tool.ADDRESSES
    yield mp3pro_mpg123_tool.PATCH, mp3pro_mpg123_tool.PATCH_SHA256, mp3pro_mpg123_tool.PATCH_ADDRESSES
    yield "mctoolamed-01a.tgz", mctoolamed_tool.SHA256, mctoolamed_tool.ADDRESSES
    yield philips_mc_tool.ARCHIVE, philips_mc_tool.SHA256, philips_mc_tool.ADDRESSES
    yield "mctoolame-01a.tgz", mctoolame_tool.SHA256, mctoolame_tool.ADDRESSES
    yield "toolame-02a.tar.gz", mctoolame_tool.TABLES_SHA256, mctoolame_tool.TABLES_ADDRESSES
    yield "test.aiff-mpeg1-192.mp2", mctoolame_tool.SAMPLE_SHA256, mctoolame_tool.SAMPLE_ADDRESSES
    yield a52_trace_tool.ARCHIVE, a52_trace_tool.SHA256, a52_trace_tool.ADDRESSES
    yield "mp3sconsv15.zip", fhg_tool.SHA256, fhg_tool.ADDRESSES
    yield "tompg.zip", xing_tool.SHA256, xing_tool.ADDRESSES
    yield "plusv110-win32bin.zip", plusv_tool.SHA256, [plusv_tool.URL]
    for release in blade_tool.RELEASES.values():
        yield release["archive"], release["sha256"], blade_tool.addresses(release)
        if "tar" in release:
            yield release["tar"]["archive"], release["tar"]["sha256"], [downloads.private(release["tar"]["private"])]
    yield "helix_mp3enc_5.0r11.tar.gz", helix_tool.R11_SHA256, helix_tool.R11_ADDRESSES
    yield musopen_tool.ARCHIVE, musopen_tool.SHA256, musopen_tool.ADDRESSES
    yield "gogo3.12.zip", gogo_tool.SHA256, gogo_tool.ADDRESSES
    yield plugger_tool.ARCHIVE, plugger_tool.SHA256, plugger_tool.ADDRESSES
    yield hz8_mp3_tool.ARCHIVE, hz8_mp3_tool.SHA256, hz8_mp3_tool.ADDRESSES
    yield uzura_tool.ARCHIVE, uzura_tool.SHA256, uzura_tool.ADDRESSES
    yield uzura_tool.LAYER1_ARCHIVE, uzura_tool.LAYER1_SHA256, uzura_tool.LAYER1_ADDRESSES
    yield mp2enc_tool.ARCHIVE, mp2enc_tool.SHA256, mp2enc_tool.ADDRESSES
    yield cro2_tool.ARCHIVE, cro2_tool.SHA256, cro2_tool.ADDRESSES
    for _version in msaudio_tool.VERSIONS.values():
        yield _version["archive"], _version["sha256"], _version["addresses"]
    # cdex.mu refuses GitHub's runners (403, 2026-12-05), so only the private copy is checked; msaudio_tool.py still tries cdex.mu first.
    yield "wmaudioredist.exe", msaudio_tool.REDISTRIBUTABLE_SHA256, msaudio_tool.REDISTRIBUTABLE_ADDRESSES[1:]
    yield m3e_tool.ARCHIVE, m3e_tool.SHA256, m3e_tool.ADDRESSES
    yield fhg_acm_tool.ACMENC[0], fhg_acm_tool.ACMENC[1], [fhg_acm_tool.ACMENC[2]]
    for codec in fhg_acm_tool.CODECS.values():
        yield codec["archive"], codec["sha256"], [codec["address"]]
    for build in lame_win_tool.BUILDS.values():
        yield build["archive"], build["sha256"], build["addresses"]
    for version, digest in old_lame_tool.RELEASES.items():
        yield f"lame-{version}.tar.gz", digest, old_lame_tool.addresses(version)
    yield from old_mkvmerge_tool.sources()
    for archive, digest in aotuv_tool.SOURCES.values():
        yield archive, digest, aotuv_tool.addresses(archive)
    for archive, digest in aotuv_tool.WINDOWS.values():
        yield archive, digest, aotuv_tool.windows_addresses(archive)
    yield from musepack_tool.sources()
    yield from wavpack_tool.sources()
    yield from wavpack_legacy_tool.sources()
    yield from speex_tool.sources()
    yield from gsm_tool.sources()
    yield from vorbis_tool.sources()
    yield from opus_tool.sources()
    yield from monkeys_audio_tool.sources()
    yield from libtta_tool.sources()
    yield from optimfrog_tool.sources()
    yield from tak_tool.sources()
    yield from flac_tool.sources()
    yield from flac_encoders_tool.sources()
    yield from check_flac_test_bench.sources()
    yield from ffmpeg_tool.sources()
    yield from ffmpeg91_tool.sources()
    yield from make_lossywav_fixtures.sources()
    yield from lossywav_tool.sources()
    yield asf_specs.NAME, asf_specs.SHA256, asf_specs.ADDRESSES
    for name, digest, addresses in matroska_specs.SPECS:
        yield name, digest, addresses
    yield qtff_specs.NAME, qtff_specs.SHA256, qtff_specs.ADDRESSES
    yield mpeg_specs.NAME, mpeg_specs.SHA256, mpeg_specs.ADDRESSES
    yield from id3_specs.SPECS
    yield dts_specs.NAME, dts_specs.SHA256, dts_specs.ADDRESSES
    yield from aac_specs.SPECS
    yield libdca_source.ARCHIVE, libdca_source.SHA256, libdca_source.ADDRESSES
    yield from gpac_tool.sources()
    yield ffmpeg_sources.ARCHIVE, ffmpeg_sources.SHA256, ffmpeg_sources.ADDRESSES
    yield dashif_systems.NAME, dashif_systems.SHA256, dashif_systems.ADDRESSES


def member_name(member):
    return f"{ffmpeg_sources.ARCHIVE}/{member}"


def entries():
    """(kind, name, SHA-256 or commit, address) of everything the full run checks: "download" for a file,
    "member" for a file of FFmpeg's release that must be in the archive (the archive's digest and address),
    "svn" for a LAME tree (its digest is the tree digest), "tag" for a FAAC tag in one repository or a libvorbis tag, "commit" for the commit of Apple's ALAC source, of lossyWAV for POSIX and of the Helix A1 fork."""
    for name, digest, addresses in sources():
        for address in addresses:
            yield "download", name, digest, address
    for member in ffmpeg_sources.FILES:
        for address in ffmpeg_sources.ADDRESSES:
            yield "member", member_name(member), ffmpeg_sources.SHA256, address
    for version, (tag, digest) in old_lame_tool.SVN_TREES.items():
        yield "svn", tag, digest, old_lame_tool.svn_url(version)
    for faac_tag, commit, _, _ in faac_tool.RELEASES.values():
        for repository in faac_tool.repositories(faac_tag):
            yield "tag", faac_tag, f"commit:{commit}", f"{repository} refs/tags/{faac_tag}"
    for tag, commit in xiph_tool.TAGS.values():
        yield "tag", tag, f"commit:{commit}", f"{xiph_tool.REPOSITORY} refs/tags/{tag}"
    yield "tag", lamex_tool.TAG, f"commit:{lamex_tool.COMMIT}", f"{lamex_tool.REPOSITORY} refs/tags/{lamex_tool.TAG}"
    yield "commit", alac_tool.NAME, f"commit:{alac_tool.COMMIT}", f"{alac_tool.REPOSITORY} {alac_tool.COMMIT}"
    yield "commit", libxaac_tool.NAME, f"commit:{libxaac_tool.COMMIT}", f"{libxaac_tool.REPOSITORY} {libxaac_tool.COMMIT}"
    yield "commit", helix_tool.A1_NAME, f"commit:{helix_tool.A1_COMMIT}", f"{helix_tool.A1_REPOSITORY} {helix_tool.A1_COMMIT}"
    yield "commit", lossywav_tool.NAME, f"commit:{lossywav_tool.COMMIT}", f"{lossywav_tool.REPOSITORY} {lossywav_tool.COMMIT}"
    yield "commit", oxideav_mp3_tool.NAME, f"commit:{oxideav_mp3_tool.COMMIT}", f"{oxideav_mp3_tool.REPOSITORY} {oxideav_mp3_tool.COMMIT}"
    yield "commit", flame_tool.NAME, f"commit:{flame_tool.COMMIT}", f"{flame_tool.REPOSITORY} {flame_tool.COMMIT}"
    for name, repository, commit in third_decoders_oxideav.pins():
        yield "commit", name, f"commit:{commit}", f"{repository} {commit}"
    yield "commit", r8brain_tool.NAME, f"commit:{r8brain_tool.COMMIT}", f"{r8brain_tool.REPOSITORY} {r8brain_tool.COMMIT}"


def listing(selected=None):
    """The entries as sorted, unique dicts, the form --list prints and --only reads."""
    found = {}
    for kind, name, digest, address in entries():
        found.setdefault((name, digest, address), kind)
    return [{"name": name, "sha256": digest, "address": address, "kind": found[name, digest, address]}
            for name, digest, address in sorted(found) if selected is None or (name, digest, address) in selected]


def is_wayback(address):
    return address.startswith("https://web.archive.org/")


def is_server_error(problem):
    """Whether a failed download is the server answering with an error (curl's "returned error: 5xx")."""
    return re.search(r"returned error: 5\d\d\b", problem) is not None


def settle(failures, served, served_original, serves_elsewhere):
    """Splits the failed downloads into problems and warnings. failures holds (name, digest, address, problem);
    served holds the (name, digest) some address served with its pinned bytes in this run, served_original those an
    address other than a Wayback Machine capture served; serves_elsewhere(name, digest, address) tells whether
    another address that is no Wayback Machine capture serves them, for a file no such address served yet.
    A Wayback Machine address is only a warning when the file is served elsewhere; an address whose server answers
    with an error is only a warning when an address other than a Wayback Machine capture serves the file, since a
    capture alone is the fallback the check exists to warn of; every other failure is a problem."""
    problems, warnings = [], []
    for name, digest, address, problem in failures:
        key = (name, digest)
        if is_wayback(address):
            covered = key in served
        elif is_server_error(problem):
            covered = key in served_original
        else:
            problems.append((name, digest, address, problem))
            continue
        if not covered and serves_elsewhere(name, digest, address):
            served.add(key)
            served_original.add(key)
            covered = True
        (warnings if covered else problems).append((name, digest, address, problem))
    return problems, warnings


def warning_line(name, address, problem):
    """A GitHub annotation, so that a Wayback capture that is gone, or a site that is down, shows on the run summary of a weekly run that passes."""
    title = f"Address of {name}".replace("%", "%25").replace(",", "%2C").replace(":", "%3A").replace("\r", "%0D").replace("\n", "%0A")
    lost = "the Wayback Machine copy is lost" if is_wayback(address) else "the site answers with a server error, which may be an outage"
    return f"::warning title={title}::{address} {problem}; another address serves the pinned file, and {lost}"


def main():
    args = sys.argv[1:]
    if args == ["--list"]:
        print(json.dumps(listing(), indent=1))
        return
    selected = None
    if len(args) == 2 and args[0] == "--only":
        wanted = json.loads(pathlib.Path(args[1]).read_text(encoding="utf-8"))
        selected = {(item["name"], item["sha256"], item["address"]) for item in wanted}
        unknown = selected - {(name, digest, address) for _, name, digest, address in entries()}
        if unknown:
            sys.exit("--only lists entries that --list does not hold: " + ", ".join(sorted(f"{n} {a}" for n, _, a in unknown)))
    elif args:
        sys.exit("usage: check_sources.py [--list | --only FILE]")

    def wanted_entry(name, digest, address):
        return selected is None or (name, digest, address) in selected

    problems = 0
    checked = 0
    skipped = 0
    failures = []
    served = set()
    served_original = set()
    alternatives = {}
    with tempfile.TemporaryDirectory() as temp:
        path = pathlib.Path(temp) / "download"
        for name, digest, addresses in sources():
            alternatives[name, digest] = addresses
            for address in addresses:
                wanted_file = wanted_entry(name, digest, address)
                # The archive is the one the scripts extract FILES from: each must be in it.
                members = [m for m in ffmpeg_sources.FILES if name == ffmpeg_sources.ARCHIVE and wanted_entry(member_name(m), digest, address)]
                if not wanted_file and not members:
                    continue
                if not downloads.has_token(address):
                    skipped += 1
                    continue
                checked += int(wanted_file) + len(members)
                # The Wayback Machine limits how fast one client may download.
                if is_wayback(address):
                    time.sleep(ARCHIVE_PAUSE)
                error = downloads.download(address, path)
                if error is not None:
                    problem = f"does not serve it: {error}"
                elif downloads.sha256(path) != digest:
                    problem = f"serves SHA-256 {downloads.sha256(path)}"
                else:
                    served.add((name, digest))
                    if not is_wayback(address):
                        served_original.add((name, digest))
                    if members:
                        for absent in ffmpeg_sources.missing(path, members):
                            problems += 1
                            print(f"{name}: {address} does not hold {absent}")
                    continue
                failures.append((name, digest, address, problem))
                path.unlink(missing_ok=True)

        def serves_elsewhere(name, digest, failed):
            for other in alternatives.get((name, digest), []):
                if other == failed or is_wayback(other) or not downloads.has_token(other):
                    continue
                if downloads.download(other, path) is None and downloads.sha256(path) == digest:
                    return True
            return False

        failed, warned = settle(failures, served, served_original, serves_elsewhere)
        for name, _, address, problem in failed:
            problems += 1
            print(f"{name}: {address} {problem}")
        for name, _, address, problem in warned:
            print(warning_line(name, address, problem))
    note = f"; {skipped} in the private repository skipped, {downloads.TOKEN} is not set" if skipped else ""
    # LAME's betas, its alpha and 3.99.5 are trees of files in svn, checked by their digests.
    for version, (tag, expected) in old_lame_tool.SVN_TREES.items():
        if not wanted_entry(tag, expected, old_lame_tool.svn_url(version)):
            continue
        with tempfile.TemporaryDirectory() as temp:
            checked += 1
            tree = pathlib.Path(temp)
            try:
                old_lame_tool.fetch_tree(old_lame_tool.svn_url(version), tree)
                digest = old_lame_tool.tree_digest(tree)
            except OSError as error:
                digest = f"unreachable ({error})"
            if digest != expected:
                problems += 1
                print(f"{tag}: {old_lame_tool.svn_url(version)} holds tree digest {digest}")
    # FAAC's releases are pinned by their commits, which git checks against the tree: each repository must
    # still serve each tag with its commit.
    faac_wanted = {(tag, repository) for tag, commit, _, _ in faac_tool.RELEASES.values() for repository in faac_tool.repositories(tag)
                   if wanted_entry(tag, f"commit:{commit}", f"{repository} refs/tags/{tag}")}
    checked += len(faac_wanted)
    for problem in faac_tool.tag_problems(faac_wanted):
        problems += 1
        print(problem)
    # Xiph's libvorbis releases are pinned the same way, by the commits of their tags.
    xiph_wanted = {f"{xiph_tool.REPOSITORY} refs/tags/{tag}" for tag, commit in xiph_tool.TAGS.values()
                   if wanted_entry(tag, f"commit:{commit}", f"{xiph_tool.REPOSITORY} refs/tags/{tag}")}
    checked += len(xiph_wanted)
    for problem in xiph_tool.tag_problems(xiph_wanted):
        problems += 1
        print(problem)
    # LAME-X, which writes the VBRX fixtures, is pinned by the commit of its tag the same way.
    lamex_address = f"{lamex_tool.REPOSITORY} refs/tags/{lamex_tool.TAG}"
    if wanted_entry(lamex_tool.TAG, f"commit:{lamex_tool.COMMIT}", lamex_address):
        checked += 1
        for problem in lamex_tool.tag_problems({lamex_address}):
            problems += 1
            print(problem)
    # Apple's ALAC source is pinned by one commit, which the repository must still serve.
    alac_address = f"{alac_tool.REPOSITORY} {alac_tool.COMMIT}"
    if wanted_entry(alac_tool.NAME, f"commit:{alac_tool.COMMIT}", alac_address):
        checked += 1
        for problem in alac_tool.commit_problems({alac_address}):
            problems += 1
            print(problem)
    # Ittiam's libxaac, which the AAC decoder follows, is pinned by one commit as well.
    libxaac_address = f"{libxaac_tool.REPOSITORY} {libxaac_tool.COMMIT}"
    if wanted_entry(libxaac_tool.NAME, f"commit:{libxaac_tool.COMMIT}", libxaac_address):
        checked += 1
        for problem in libxaac_tool.commit_problems({libxaac_address}):
            problems += 1
            print(problem)
    # lossyWAV for POSIX is pinned the same way; the check only fetches the commit, nothing of it is read.
    lossywav_address = f"{lossywav_tool.REPOSITORY} {lossywav_tool.COMMIT}"
    if wanted_entry(lossywav_tool.NAME, f"commit:{lossywav_tool.COMMIT}", lossywav_address):
        checked += 1
        for problem in lossywav_tool.commit_problems({lossywav_address}):
            problems += 1
            print(problem)
    # r8brain-free-src, which resamples the Nyquist edge fixtures, is pinned by its commit the same way.
    r8brain_address = f"{r8brain_tool.REPOSITORY} {r8brain_tool.COMMIT}"
    if wanted_entry(r8brain_tool.NAME, f"commit:{r8brain_tool.COMMIT}", r8brain_address):
        checked += 1
        for problem in r8brain_tool.commit_problems({r8brain_address}):
            problems += 1
            print(problem)
    # oxideav-mp3, which writes the mixed blocks of the oxideav fixtures, is pinned by its commit (and its lock file, in oxideav_mp3_tool.py) the same way.
    oxideav_address = f"{oxideav_mp3_tool.REPOSITORY} {oxideav_mp3_tool.COMMIT}"
    if wanted_entry(oxideav_mp3_tool.NAME, f"commit:{oxideav_mp3_tool.COMMIT}", oxideav_address):
        checked += 1
        for problem in oxideav_mp3_tool.commit_problems({oxideav_address}):
            problems += 1
            print(problem)
    # FLAME is pinned by its commit the same way.
    flame_address = f"{flame_tool.REPOSITORY} {flame_tool.COMMIT}"
    if wanted_entry(flame_tool.NAME, f"commit:{flame_tool.COMMIT}", flame_address):
        checked += 1
        for problem in flame_tool.commit_problems({flame_address}):
            problems += 1
            print(problem)
    # The sources third_decoders.py clones (oxideav-aac, oxideav-dts, FDK AAC) are pinned by their commits the same way.
    for name, repository, commit in third_decoders_oxideav.pins():
        if wanted_entry(name, f"commit:{commit}", f"{repository} {commit}"):
            checked += 1
            for problem in third_decoders_oxideav.commit_problems({f"{repository} {commit}"}):
                problems += 1
                print(problem)
    # The Helix A1 fork is pinned by its commit the same way.
    helix_address = f"{helix_tool.A1_REPOSITORY} {helix_tool.A1_COMMIT}"
    if wanted_entry(helix_tool.A1_NAME, f"commit:{helix_tool.A1_COMMIT}", helix_address):
        checked += 1
        for problem in helix_tool.commit_problems({helix_address}):
            problems += 1
            print(problem)
    warn = f", {len(warned)} warnings" if warned else ""
    print(f"Checked {checked} entries, {problems} problems{warn}{note}.", file=sys.stderr)
    sys.exit(1 if problems else 0)


if __name__ == "__main__":
    main()
