"""Uzura3 0.4b (2002), the MPEG-1 Layer III encoder in Fortran 90 of "H.O." (ReallyRareWares), run with Wine.

The archive (uzura3.zip, from Rarewares' ReallyRareWares) holds uzura3.exe, a console program that reads file.wav and writes file.mp3 beside it (MPEG-1 only: 32, 44.1 and 48 kHz;
it refuses the lower rates). Its README lists no license; what it writes is committed as test files, the program is not. The source archive (uzura3srcs.zip) holds only the Compaq
Visual Fortran I/O module, which gfortran cannot build, so the shipped Windows program is the encoder. Its standard output must go to a pipe (a file redirect fails under Wine with
"Invalid handle"). The archive is checked against a pinned SHA-256 and unpacked into .cache/encoders. Wine's heap breaks when TMPDIR is set, so it is removed.
"""

import hashlib
import os
import pathlib
import shutil
import subprocess
import tempfile
import zipfile

import downloads
import xing_tool

CACHE = pathlib.Path(__file__).resolve().parents[2] / ".cache" / "encoders"

ARCHIVE = "uzura3.zip"
SHA256 = "22b4bf9aa77547d9c0af49a35ea0efb1c2dcd1dabc23c56e8d845dada9e616e3"
ADDRESSES = ["https://www.rarewares.org/rrw/files/mpeg/uzura3.zip"]
BINARY_SHA256 = "e8a58ea11df48f814783ed9f2429e60131766cac869e8b7c004eaf573b79511c"
BANNER = "UZURA3 (MP3 Encoder/FORTRAN90) Ver.0.4b"


def fetch():
    """Downloads and checks the archive, unpacks uzura3.exe into .cache/encoders/uzura3 and returns its path."""
    CACHE.mkdir(parents=True, exist_ok=True)
    archive = CACHE / ARCHIVE
    downloads.fetch(ADDRESSES, SHA256, archive)
    directory = CACHE / "uzura3"
    if directory.exists():
        shutil.rmtree(directory)
    directory.mkdir()
    with zipfile.ZipFile(archive) as files:
        data = files.read("uzura3.exe")
    if hashlib.sha256(data).hexdigest() != BINARY_SHA256:
        raise SystemExit(f"uzura3.exe has SHA-256 {hashlib.sha256(data).hexdigest()}, expected {BINARY_SHA256}")
    binary = directory / "uzura3.exe"
    binary.write_bytes(data)
    return binary


def run(binary, arguments, directory):
    environment = {k: v for k, v in os.environ.items() if k != "TMPDIR"} | {"WINEPREFIX": str(xing_tool.WINE_PREFIX), "WINEDEBUG": "-all"}
    return subprocess.run(["wine", str(binary), *arguments], cwd=directory, env=environment, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                          stdin=subprocess.DEVNULL, timeout=600, errors="replace", text=True)


def encode(binary, arguments, source, path):
    """Encodes source to path from a temporary directory, where Wine reads and writes plain names (the program writes in.mp3 beside in.wav)."""
    with tempfile.TemporaryDirectory() as temp:
        shutil.copy(source, pathlib.Path(temp) / "in.wav")
        result = run(binary, [*arguments, "in"], temp)
        if BANNER not in result.stdout:
            raise SystemExit(f"{binary} is not Uzura3 0.4b: {result.stdout[:200]}")
        output = pathlib.Path(temp) / "in.mp3"
        if not output.exists() or output.stat().st_size == 0:
            raise SystemExit(f"uzura3 {' '.join(arguments)} failed: {result.stdout[-500:]}")
        data = output.read_bytes()
        # The program ends every file with one byte, 0x0a, that no frame owns (a Fortran line end); it is cut, so that the file ends with its last frame as every other fixture's encoder writes it
        # (the cut is the one change to what the program wrote; it is stated in the manifests' program text).
        if data[-1:] != b"\n":
            raise SystemExit("uzura3 did not end its file with the byte 0x0a that this script cuts")
        path.write_bytes(data[:-1])
