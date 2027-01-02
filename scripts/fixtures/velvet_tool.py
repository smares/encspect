"""Velvet MP3 (github.com/marcoarment/velvet-mp3, CC0-1.0 or 0BSD), built from a pinned commit.

The commit is fetched into a temporary directory (from a git bundle in the private repository where the original no longer serves it) and built with cargo, which needs
no crates. Its license allows reading it; src/info.rs writes the Info header and LAME tag the analyzer reads.
"""

import pathlib
import shutil
import subprocess
import sys
import tempfile

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import downloads  # noqa: E402

REPOSITORY = "https://github.com/marcoarment/velvet-mp3.git"
COMMIT = "3bcbb94808cf4d878a1f6e43792e5a28ec8b0daa"
NAME = "velvet-mp3"
VERSION = "0.1.2"


BUNDLE_SHA256 = "7858ed1d4b0c4a0aa12a77acd2574f8f84f4a2d36f8f512d55129db73ed0e268"


def pins():
    return [downloads.pin("encoders", NAME, REPOSITORY, COMMIT, BUNDLE_SHA256)]


def build():
    """Fetches and builds the velvetmp3 front end in a temporary directory and returns its path."""
    if shutil.which("cargo") is None:
        raise SystemExit("cargo is not installed: velvet_tool.py builds Velvet MP3 with it (the external-velvet-* fixtures are not rebuilt without it)")
    source = pathlib.Path(tempfile.mkdtemp(prefix="velvet-")) / NAME
    pins()[0].fetch(source)
    subprocess.run(["cargo", "build", "--quiet", "--release", "--locked", "--offline"], cwd=source, check=True)
    binary = source / "target" / "release" / "velvetmp3"
    if f'version = "{VERSION}"' not in (source / "Cargo.toml").read_text():
        raise SystemExit(f"{source} is not Velvet MP3 {VERSION}")
    return binary


def encode(binary, arguments, source, path):
    """arguments: the options, then "{in}" and "-" for an encode written to standard output, which states no counts; otherwise input and output are appended."""
    if "-" in arguments:
        with open(path, "wb") as out:
            subprocess.run([str(binary), *[str(source) if a == "{in}" else a for a in arguments]], stdout=out, check=True)
    else:
        subprocess.run([str(binary), *arguments, str(source), str(path)], check=True)
