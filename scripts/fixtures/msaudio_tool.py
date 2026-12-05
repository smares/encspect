"""MSAudio3752, a third-party command-line wrapper around Microsoft's Audio Codec 4.00.0.3752 (MSAUD32.ACM, April 1999; the WMA version 1 encoder), run with Wine.

The archive (MSAudio3752-Win11-x64.zip) holds MSAudio3752.exe, a console program that loads MSAUD32.ACM in its own 32-bit process, encodes a 16-bit PCM WAV file of one or two channels
and writes WMA version 1 in an ASF container of its own (two header objects and no Header Extension Object, one block in each packet); its README, MSAUD32.ACM and a checksum list are in
the zip. MSAUD32.ACM is the unmodified file of Microsoft's Audio redistributable that CDex keeps (https://cdex.mu/download_misc/wmaudioredist.exe, SHA-256 of the download
5f409e48feadd7767e120a4805a785cacf649fb7b591bb7b430b12f3259f63f1, a CAB self-extractor that 7z unpacks), byte-identical, checked when the fixtures were made.

The zip has no license text; what the encoder writes is committed as test files, the program and the codec are not. The second build, MSAudio3752_v2-Win11-x64.zip (MSAudio3752_v2.exe), writes the Header Extension Object and a random UUIDv4 File ID in the File Properties and Data Objects, and the same codec. Each zip is fetched from the project's private repository (it has no
public address that this project can name) and checked against a pinned SHA-256, as is each file in it. The program is untrusted third-party code: it runs only under Wine, here, on the
signals of the fixture script. It needs a Wine that runs 32-bit programs.

    python3 scripts/fixtures/msaudio_tool.py --list-profiles [v1|v2]   prints the profiles the encoder lists
    python3 scripts/fixtures/msaudio_tool.py --check-redistributable   checks the codec against the one in CDex's download (needs 7z)
"""

import hashlib
import os
import pathlib
import shutil
import subprocess
import sys
import tempfile
import zipfile

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))

import downloads  # noqa: E402
import xing_tool  # noqa: E402

CACHE = pathlib.Path(__file__).resolve().parents[2] / ".cache" / "encoders"

CODEC = ("MSAUD32.ACM", "9a90e2337c50e8a00c22f903b0a0e049bfa9f7facc8144238795ad02adc403bb")
# The two builds of the wrapper: v1 writes a container without a Header Extension Object, v2 (from the same author) writes it and a random UUIDv4 File ID; both carry the same codec.
VERSIONS = {
    "v1": {"archive": "MSAudio3752-Win11-x64.zip", "sha256": "6f2a462d4354988c74a28c6a17d2aa61c606c8f1cec127ee28de77677a7f5861",
           "exe": "MSAudio3752.exe", "exe_sha256": "92f2d514fa82c2d05b844a507fafb5f597ff36a4e3c744d783201fb90c9dd8d7"},
    "v2": {"archive": "MSAudio3752_v2-Win11-x64.zip", "sha256": "45a031ec7fdb113681a00236f5cfeb426111fe5dd7f5fb2bdfa5f9ebec8c5de4",
           "exe": "MSAudio3752_v2.exe", "exe_sha256": "1eb5ba467c38243d306648d7351c247b5b1122194b8c24aa113e0f25c6fea87e"},
}
for _v in VERSIONS.values():
    _v["addresses"] = [downloads.private("mirrors/tools/encoders/" + _v["archive"])]
ARCHIVE, SHA256, ADDRESSES = (VERSIONS["v1"][k] for k in ("archive", "sha256", "addresses"))
FILES = {VERSIONS["v1"]["exe"]: VERSIONS["v1"]["exe_sha256"], CODEC[0]: CODEC[1]}
REDISTRIBUTABLE = "https://cdex.mu/download_misc/wmaudioredist.exe"
# cdex.mu refuses GitHub's runners (403), so the private repository keeps the same bytes.
REDISTRIBUTABLE_ADDRESSES = [REDISTRIBUTABLE, downloads.private("mirrors/tools/encoders/wmaudioredist.exe")]
REDISTRIBUTABLE_SHA256 = "5f409e48feadd7767e120a4805a785cacf649fb7b591bb7b430b12f3259f63f1"
VERSION = "Microsoft Audio Codec 4.00.0.3752"
BANNER = "WMA1 written:"


def fetch(version="v1"):
    """Downloads and checks the zip of a version, unpacks the program and the codec into .cache/encoders/msaudio3752-<version> and returns the program's path."""
    info = VERSIONS[version]
    CACHE.mkdir(parents=True, exist_ok=True)
    archive = CACHE / info["archive"]
    downloads.fetch(info["addresses"], info["sha256"], archive)
    directory = CACHE / f"msaudio3752-{version}"
    if directory.exists():
        shutil.rmtree(directory)
    directory.mkdir()
    with zipfile.ZipFile(archive) as files:
        for name, digest in ((info["exe"], info["exe_sha256"]), CODEC):
            member = next(n for n in files.namelist() if n.rsplit("/", 1)[-1] == name)
            data = files.read(member)
            if hashlib.sha256(data).hexdigest() != digest:
                raise SystemExit(f"{name} has SHA-256 {hashlib.sha256(data).hexdigest()}, expected {digest}")
            (directory / name).write_bytes(data)
    return directory / info["exe"]


def check_redistributable():
    """Downloads Microsoft's Audio redistributable from CDex (pinned by SHA-256), unpacks it with 7z and checks that its MSAUD32.ACM is the one in the zip."""
    CACHE.mkdir(parents=True, exist_ok=True)
    download = CACHE / "wmaudioredist.exe"
    downloads.fetch(REDISTRIBUTABLE_ADDRESSES, REDISTRIBUTABLE_SHA256, download)
    if shutil.which("7z") is None:
        raise SystemExit("7z is not installed: the redistributable is a CAB self-extractor")
    with tempfile.TemporaryDirectory() as temp:
        subprocess.run(["7z", "x", "-y", f"-o{temp}", str(download), "MSAUD32.ACM"], check=True, stdout=subprocess.DEVNULL)
        digest = hashlib.sha256((pathlib.Path(temp) / "MSAUD32.ACM").read_bytes()).hexdigest()
    if digest != CODEC[1]:
        raise SystemExit(f"MSAUD32.ACM of the redistributable has SHA-256 {digest}, the zip's is {FILES['MSAUD32.ACM']}")


def run(binary, arguments, directory):
    if shutil.which("wine") is None:
        raise SystemExit("wine is not installed: MSAudio3752.exe is a 32-bit Windows program (the MSAudio fixtures are not rebuilt without it)")
    environment = {k: v for k, v in os.environ.items() if k != "TMPDIR"} | {"WINEPREFIX": str(xing_tool.WINE_PREFIX), "WINEDEBUG": "-all"}
    return subprocess.run(["wine", str(binary), *arguments], cwd=directory, env=environment, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                          stdin=subprocess.DEVNULL, timeout=600, errors="replace", text=True)


def list_profiles(binary):
    """The encoder's profile table (CSV text, one row for each sample rate, channel count and bit rate)."""
    result = run(binary, ["--list-profiles"], binary.parent)
    if not result.stdout.startswith("sample_rate_hz,"):
        raise SystemExit(f"{binary} --list-profiles failed: {result.stdout[-500:]}")
    return result.stdout


def encode(binary, arguments, source, path):
    """Encodes source to path from a temporary directory, where Wine reads and writes plain names; the program and the codec are copied beside the files."""
    with tempfile.TemporaryDirectory() as temp:
        for name in (binary.name, CODEC[0]):
            shutil.copy(binary.parent / name, temp)
        shutil.copy(source, pathlib.Path(temp) / "in.wav")
        result = run(pathlib.Path(temp) / binary.name, ["in.wav", "out.wma", *arguments], temp)
        output = pathlib.Path(temp) / "out.wma"
        if BANNER not in result.stdout or not output.exists() or output.stat().st_size == 0:
            raise SystemExit(f"MSAudio3752 {' '.join(arguments)} failed: {result.stdout[-500:]}")
        shutil.move(output, path)


if __name__ == "__main__":
    if sys.argv[1:] in (["--list-profiles"], ["--list-profiles", "v1"], ["--list-profiles", "v2"]):
        sys.stdout.write(list_profiles(fetch(sys.argv[2] if len(sys.argv) > 2 else "v1")))
    elif sys.argv[1:] == ["--check-redistributable"]:
        fetch()
        check_redistributable()
        print("MSAUD32.ACM of the redistributable is the zip's")
    else:
        raise SystemExit(__doc__)
