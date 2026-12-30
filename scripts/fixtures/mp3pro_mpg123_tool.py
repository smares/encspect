"""Builds mpg123 1.34.1 with dBpoweramp's mp3PRO patch, the second mp3PRO decoder of crosscheck_mp3pro_pcm.py.

The patched decoder is a black box: mpg123's release archive (LGPL 2.1) and the patch (the repository states the MIT license) are fetched by SHA-256
into the download cache (the git-ignored .cache/mp3pro-mpg123, or ENCSPECT_DOWNLOAD_CACHE), the patch is applied and the result built with its
Autotools; neither is read, nothing of them is committed, and the output of patch, autoreconf, configure and make goes to a log that is not shown, since a
compiler quotes source in its messages. A failed step reports its exit status and the log's path only.

    mpg123 1.34.1: https://mpg123.de, the release archive (SourceForge as the second address, the private repository as the last)
    the patch: https://github.com/dbpoweramp/mp3prosurpass at commit 6fde7f8889037316027ad52e16d892e19c3a4d14 (else the private repository)
"""

import gzip
import os
import pathlib
import shutil
import subprocess
import tarfile

import downloads

ARCHIVE = "mpg123-1.34.1.tar.bz2"
ADDRESSES = (f"https://mpg123.de/download/{ARCHIVE}", f"https://downloads.sourceforge.net/project/mpg123/mpg123/1.34.1/{ARCHIVE}",
             downloads.private(f"mirrors/tools/decoders/{ARCHIVE}"))
SHA256 = "e96ff1978a60511fa2e23c06bcd056d81f57e2a11de7d3dcbbaca71975fcb0ad"
PATCH = "mpg123-1.34.1-mp3pro.patch"
PATCH_ADDRESSES = (f"https://raw.githubusercontent.com/dbpoweramp/mp3prosurpass/6fde7f8889037316027ad52e16d892e19c3a4d14/{PATCH}",)
# mpg123 allows inexact math by default, and its samples then depend on the compiler (GCC 13 and 15 differ).
FLAGS = "-O2 -ffp-contract=off"
PATCH_SHA256 = "52b210b18fb59a7226e07248e32c002646e12edc98b3f3f905d4912ea78f2030"
# The private repository's copy is compressed, so that nobody who works on the mp3PRO decoder reads it by accident, in a search for example.
PATCH_COPY_ADDRESSES = (downloads.private(f"mirrors/tools/decoders/{PATCH}.gz"),)
PATCH_COPY_SHA256 = "b4d60f2f2147f999f85fce59bfc4848f6e0a09a3fdcc935e5f8e8adbc1dce9c7"


def cache_directory():
    named = os.environ.get("ENCSPECT_DOWNLOAD_CACHE")
    base = pathlib.Path(named) if named else pathlib.Path(__file__).resolve().parents[2] / ".cache"
    return base / "mp3pro-mpg123"


def step(command, directory, log):
    with open(log, "ab") as output:
        status = subprocess.run(command, cwd=directory, stdout=output, stderr=subprocess.STDOUT).returncode
    if status != 0:
        raise SystemExit(f"building the patched mpg123: {command[0]} exits {status}; its output is in {log}")


def fetch_patch(path):
    try:
        downloads.fetch(PATCH_ADDRESSES, PATCH_SHA256, path)
    except SystemExit as public:
        copy = path.with_name(f"{PATCH}.gz")
        try:
            downloads.fetch(PATCH_COPY_ADDRESSES, PATCH_COPY_SHA256, copy)
        except SystemExit as private:
            raise SystemExit(f"{public}; and the private copy: {private}") from None
        path.write_bytes(gzip.decompress(copy.read_bytes()))


def build():
    """The patched decoder's path; fetches and builds it into the cache the first time."""
    root = cache_directory()
    source = root / "mpg123-1.34.1"
    binary = source / "src" / "mpg123"
    stamp = root / f"built-{PATCH_SHA256[:16]}-strict-math"
    if binary.exists() and stamp.exists():
        return binary
    root.mkdir(parents=True, exist_ok=True)
    downloads.fetch(ADDRESSES, SHA256, root / ARCHIVE)
    fetch_patch(root / PATCH)
    if source.exists():
        shutil.rmtree(source)
    with tarfile.open(root / ARCHIVE) as archive:
        archive.extractall(root, filter="data")
    log = root / "build.log"
    log.unlink(missing_ok=True)
    step(["patch", "-p1", "--no-backup-if-mismatch", "-i", str(root / PATCH)], source, log)
    # The patch adds source files to the Automake input, so the build files are made anew; without this, make asks for the very Automake version of the release archive.
    step(["autoreconf", "-fi"], source, log)
    step(["./configure", "--disable-shared", "--enable-static", "--with-audio=dummy", f"CFLAGS={FLAGS}"], source, log)
    step(["make", f"-j{os.cpu_count() or 2}"], source, log)
    stamp.write_text("")
    return binary
