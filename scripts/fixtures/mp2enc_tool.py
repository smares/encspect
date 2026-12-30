"""CDex's mp2enc 0.10 (2002), Albert Faber's Layer II encoder forked from tooLAME, as the command-line program Rarewares' ReallyRareWares offers, run with Wine.

The archive (mp2enc.zip) holds only mp2enc.exe and no license text. What it writes is committed as test files; the program is fetched here and not committed. The archive is checked against a pinned SHA-256 and unpacked into .cache/encoders.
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

ARCHIVE = "mp2enc.zip"
SHA256 = "b2314df0527dd722ee17cf71ba8c3ea49a0e320cca296632df9aa8ead343f6bf"
ADDRESSES = ["https://www.rarewares.org/rrw/files/mpeg/mp2enc.zip", downloads.private(f"mirrors/tools/encoders/{ARCHIVE}")]
BINARY_SHA256 = "fb7a52d35344a9d9f8b3a5c973f16fd4f85569222338b03048ab8093d0580783"
BANNER = "MP2Enc version 0.10"


def fetch():
    """Downloads and checks the archive, unpacks mp2enc.exe into .cache/encoders/mp2enc and returns its path."""
    CACHE.mkdir(parents=True, exist_ok=True)
    archive = CACHE / ARCHIVE
    downloads.fetch(ADDRESSES, SHA256, archive)
    directory = CACHE / "mp2enc"
    if directory.exists():
        shutil.rmtree(directory)
    directory.mkdir()
    with zipfile.ZipFile(archive) as files:
        data = files.read("mp2enc.exe")
    if hashlib.sha256(data).hexdigest() != BINARY_SHA256:
        raise SystemExit(f"mp2enc.exe has SHA-256 {hashlib.sha256(data).hexdigest()}, expected {BINARY_SHA256}")
    binary = directory / "mp2enc.exe"
    binary.write_bytes(data)
    return binary


def encode(binary, arguments, source, path):
    """Encodes source to path from a temporary directory, where Wine reads and writes plain names."""
    if shutil.which("wine") is None:
        raise SystemExit("wine is not installed: mp2enc.exe is a Windows program (the mp2enc fixtures are not rebuilt without it)")
    environment = {k: v for k, v in os.environ.items() if k != "TMPDIR"} | {"WINEPREFIX": str(xing_tool.WINE_PREFIX), "WINEDEBUG": "-all"}
    with tempfile.TemporaryDirectory() as temp:
        shutil.copy(source, pathlib.Path(temp) / "in.wav")
        result = subprocess.run(["wine", str(binary), *arguments, "in.wav", "out.mp2"], cwd=temp, env=environment, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                                stdin=subprocess.DEVNULL, timeout=600, errors="replace", text=True)
        output = pathlib.Path(temp) / "out.mp2"
        if not output.exists() or output.stat().st_size == 0:
            raise SystemExit(f"mp2enc {' '.join(arguments)} failed: {result.stdout[-500:]}")
        shutil.move(output, path)
