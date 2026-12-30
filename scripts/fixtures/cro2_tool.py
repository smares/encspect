"""CrO2 (a PASC and MPEG-1 Layer I encoder, MIT), built from its release on crates.io.

The crate is downloaded into the download cache, checked against a pinned SHA-256, unpacked into a temporary directory and built with cargo against its own Cargo.lock. The encoder is
run on signals this project generates; what it writes is committed as test files, the program is not.
"""

import atexit
import pathlib
import shutil
import subprocess
import tarfile
import tempfile

import downloads

VERSION = "0.5.0"
ARCHIVE = f"cro2-{VERSION}.crate"
SHA256 = "ee4aaa464428542789383391867d5c60a45461db13c663d3ae64c29a30aa894f"
ADDRESSES = [f"https://static.crates.io/crates/cro2/{ARCHIVE}", downloads.private(f"mirrors/tools/encoders/{ARCHIVE}")]


def build():
    """Downloads, checks, builds and returns the path of the cro2 program."""
    if shutil.which("cargo") is None:
        raise SystemExit("cargo is not installed: cro2_tool.py builds CrO2 with it (the CrO2 fixtures are not rebuilt without it)")
    directory = pathlib.Path(tempfile.mkdtemp(prefix="cro2-"))
    atexit.register(shutil.rmtree, directory, ignore_errors=True)
    archive = directory / ARCHIVE
    downloads.fetch(ADDRESSES, SHA256, archive)
    with tarfile.open(archive) as files:
        files.extractall(directory, filter="data")
    source = directory / f"cro2-{VERSION}"
    subprocess.run(["cargo", "build", "--quiet", "--release", "--locked"], cwd=source, check=True)
    binary = source / "target" / "release" / "cro2"
    reported = subprocess.run([str(binary), "-V"], capture_output=True, text=True).stdout.strip()
    if reported != f"cro2 {VERSION}":
        raise SystemExit(f"expected cro2 {VERSION}, got {reported}")
    return binary


def encode(binary, arguments, source, path):
    """Encodes the WAV source to path; arguments are the program's options (-m, -b)."""
    subprocess.run([str(binary), str(source), "-o", str(path), "-f", *arguments], check=True, capture_output=True)


def encode_studio(binary, source, directory):
    """Writes the .mpp and .lvl of source into directory (the program cuts the name to 8 characters)."""
    subprocess.run([str(binary), str(source), "-s", "-o", str(directory), "-f"], check=True, capture_output=True)
