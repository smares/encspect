"""oxideav-mp3 (OxideAV's Rust MPEG Layer III decoder and encoder, MIT license), built from a pinned commit.

The source is cloned into the download cache (.cache/oxideav-mp3, or ENCSPECT_DOWNLOAD_CACHE), checked out at COMMIT (v0.1.4, 2026-11-22) and built with cargo together with
oxideav_mp3_encode.rs, a small program of this repository that calls the crate's public encoder (the crate's own examples are not used). The encoder is a black box here.
"""

import hashlib
import os
import pathlib
import shutil
import subprocess
import tempfile

HERE = pathlib.Path(__file__).resolve().parent
REPOSITORY = "https://github.com/OxideAV/oxideav-mp3.git"
COMMIT = "9c8508ecef43080d155950c161bd7ab0dafff345"
NAME = "oxideav-mp3"
# The crate does not track a Cargo.lock, so its 73 packages (oxideav-core "0.1" and the dev-dependencies the example build compiles) would float: this one, written by the build that made the
# fixtures, is copied next to the sources and used with --locked.
LOCK = HERE / "oxideav_mp3_Cargo.lock"
LOCK_SHA256 = "77e1018072a3cc794e579284f37cdcbe0113cdc6679a6c3e62867820c7348368"


def commit_problems(only=None):
    """For check_sources.py: the problem, if any, with the repository serving the pinned commit; only, if given, is a set of addresses to check."""
    address = f"{REPOSITORY} {COMMIT}"
    if only is not None and address not in only:
        return []
    with tempfile.TemporaryDirectory(prefix="oxideav-mp3-check-") as directory:
        subprocess.run(["git", "init", "-q", directory], check=True)
        result = subprocess.run(["git", "-C", directory, "fetch", "-q", "--depth", "1", REPOSITORY, COMMIT], capture_output=True, text=True)
        if result.returncode != 0:
            return [f"{address}: {result.stderr.strip().splitlines()[-1] if result.stderr.strip() else f'git exit {result.returncode}'}"]
        head = subprocess.run(["git", "-C", directory, "rev-parse", "FETCH_HEAD"], capture_output=True, text=True).stdout.strip()
        return [] if head == COMMIT else [f"{address}: serves {head}"]


def build():
    """Clones and builds the encoder example and returns its path."""
    for tool in ("git", "cargo"):
        if shutil.which(tool) is None:
            raise SystemExit(f"{tool} is not installed: oxideav_mp3_tool.py clones the crate and builds it with cargo (the oxideav-mp3 fixtures are not rebuilt without it)")
    if hashlib.sha256(LOCK.read_bytes()).hexdigest() != LOCK_SHA256:
        raise SystemExit(f"{LOCK.name} is not the lock file pinned in oxideav_mp3_tool.py")
    cache = pathlib.Path(os.environ.get("ENCSPECT_DOWNLOAD_CACHE") or HERE.parents[1] / ".cache") / "oxideav-mp3"
    if not (cache / ".git").exists():
        cache.parent.mkdir(parents=True, exist_ok=True)
        subprocess.run(["git", "clone", "--quiet", REPOSITORY, str(cache)], check=True)
    if subprocess.run(["git", "-C", str(cache), "rev-parse", "HEAD"], capture_output=True, text=True).stdout.strip() != COMMIT:
        subprocess.run(["git", "-C", str(cache), "fetch", "--quiet", "origin", COMMIT], check=True)
        subprocess.run(["git", "-C", str(cache), "checkout", "--quiet", "--detach", COMMIT], check=True)
    examples = cache / "examples"
    examples.mkdir(exist_ok=True)
    shutil.copy(HERE / "oxideav_mp3_encode.rs", examples / "encode.rs")
    shutil.copy(LOCK, cache / "Cargo.lock")
    subprocess.run(["cargo", "build", "--quiet", "--release", "--locked", "--example", "encode"], cwd=cache, check=True)
    return cache / "target" / "release" / "examples" / "encode"


def encode(binary, arguments, source, path):
    """arguments: the bit rate in kbit/s and the block mode ("long" or "mixed")."""
    subprocess.run([str(binary), str(source), str(path), *arguments], check=True, capture_output=True)
