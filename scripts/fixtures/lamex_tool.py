"""Builds LAME-X (Poikosoft's mp3PRO-capable fork of LAME, LGPL) from source, for the fixtures of its VBRX header.

LAME-X is a black box here: its source is fetched at the release tag's commit below (from a git bundle in the
private repository where the original no longer serves it, downloads.fetch_commit) into the download cache
(the git-ignored .cache/lamex, or ENCSPECT_DOWNLOAD_CACHE) and built with its Autotools as configure and make; nothing in it
is read and nothing of it is committed. The build is checked against the commit of the tag and the
digest of its tree, and the built binary's SHA-256 is recorded in each fixture's manifest, so a
different build is noticed. Only the encoder's own --help output and the files it writes are used.

    LAME-X-4.1.1: https://github.com/jukkapoiko/LAME-X-MP3-mp3PRO-encoder-Poikosoft, the newest release tag of 2026-12-21
"""

import hashlib
import os
import pathlib
import shutil
import subprocess
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import downloads  # noqa: E402

REPOSITORY = "https://github.com/jukkapoiko/lame-x-mp3-mp3pro-encoder-poikosoft"
TAG = "LAME-X-4.1.1"
COMMIT = "c1ece112060e0c2bcf6432d5598eb3bae0d1931b"
# SHA-256 over every file's path and SHA-256 in path order, .git left out (tree_digest).
TREE_SHA256 = "1b8b358a1c9310fd4519a963a9c328662c31f49ad88cb6d6b76a9f3f08f333b6"
# The binary built on Ubuntu 26.04 with gcc as it is (BINARY below); a build elsewhere may differ in bytes.
BINARY = "frontend/lame"
BINARY_SHA256 = "c9c6e8e0254ee47272dc5cef34fbef98cb655a7a03cccc6cc0c13cff79118c46"


BUNDLE_SHA256 = "c927453ecfbacd478a8266ca4b6b484ca2114a50d18265817738fcaef7758167"


def pins():
    return [downloads.pin("encoders", TAG.lower(), REPOSITORY, COMMIT, BUNDLE_SHA256)]


def tag_problems(only=None):
    """For check_sources.py: the repository, if it no longer serves the tag with its pinned commit; only, if given, is a set of addresses."""
    address = f"{REPOSITORY} refs/tags/{TAG}"
    if only is not None and address not in only:
        return []
    result = subprocess.run(["git", "ls-remote", REPOSITORY, "refs/tags/*"], capture_output=True, text=True)
    if result.returncode != 0:
        return [f"{REPOSITORY}: {result.stderr.strip().splitlines()[-1] if result.stderr.strip() else f'git exit {result.returncode}'}"]
    # An annotated tag lists itself and, as tag^{}, its commit; a lightweight tag lists its commit.
    served = {}
    for line in result.stdout.splitlines():
        commit, name = line.split()
        name = name.removeprefix("refs/tags/")
        if name.endswith("^{}"):
            served[name[:-3]] = commit
        else:
            served.setdefault(name, commit)
    return [] if served.get(TAG) == COMMIT else [f"{REPOSITORY} {TAG}: names {served.get(TAG)}, expected {COMMIT}"]


def cache_directory():
    named = os.environ.get("ENCSPECT_DOWNLOAD_CACHE")
    base = pathlib.Path(named) if named else pathlib.Path(__file__).resolve().parents[2] / ".cache"
    return base / "lamex"


def tree_digest(directory):
    digest = hashlib.sha256()
    for path in sorted(p for p in directory.rglob("*") if p.is_file() and ".git" not in p.relative_to(directory).parts):
        digest.update(f"{path.relative_to(directory).as_posix()}\0{hashlib.sha256(path.read_bytes()).hexdigest()}\n".encode())
    return digest.hexdigest()


def sha256(path):
    return hashlib.sha256(pathlib.Path(path).read_bytes()).hexdigest()


def build():
    """The built encoder's path; fetches and builds it into the cache the first time."""
    root = cache_directory()
    source = root / "src"
    binary = source / BINARY
    if binary.exists():
        return binary
    # A checkout left from another build could hold its outputs.
    if source.exists():
        shutil.rmtree(source)
    pins()[0].fetch(source)
    if tree_digest(source) != TREE_SHA256:
        raise SystemExit(f"{REPOSITORY} tag {TAG} holds a tree with digest {tree_digest(source)}, expected {TREE_SHA256}")
    # The checkout carries no executable bits; --disable-decoder because the configure script would otherwise ask for libmpg123.
    for script in ("configure", "config.guess", "config.sub", "install-sh", "depcomp", "missing", "compile", "ltmain.sh"):
        if (source / script).exists():
            (source / script).chmod(0o755)
    subprocess.run(["./configure", "--disable-shared", "--enable-static", "--disable-gtktest", "--disable-frontend-gtk", "--disable-decoder"],
                   cwd=source, check=True, capture_output=True)
    subprocess.run(["make", "-j4"], cwd=source, check=True, capture_output=True)
    return binary
