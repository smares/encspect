"""oxideav-mp3 (OxideAV's Rust MPEG Layer III decoder and encoder, MIT license), built from a pinned commit.

The source is cloned into the download cache (.cache/oxideav-mp3, or ENCSPECT_DOWNLOAD_CACHE), checked out at COMMIT (v0.1.4, 2026-11-22) and built with cargo together with
oxideav_mp3_encode.rs, a small program of this repository that calls the crate's public encoder (the crate's own examples are not used). The encoder is a black box here.
"""

import os
import pathlib
import shutil
import subprocess

HERE = pathlib.Path(__file__).resolve().parent
REPOSITORY = "https://github.com/OxideAV/oxideav-mp3.git"
COMMIT = "9c8508ecef43080d155950c161bd7ab0dafff345"


def build():
    """Clones and builds the encoder example and returns its path."""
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
    subprocess.run(["cargo", "build", "--quiet", "--release", "--example", "encode"], cwd=cache, check=True)
    return cache / "target" / "release" / "examples" / "encode"


def encode(binary, arguments, source, path):
    """arguments: the bit rate in kbit/s and the block mode ("long" or "mixed")."""
    subprocess.run([str(binary), str(source), str(path), *arguments], check=True, capture_output=True)
