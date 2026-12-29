#!/usr/bin/env python3
"""FLAC encoders other than libFLAC and FFmpeg's, built from sources pinned by SHA-256, for the fixtures that show what they write (docs/formats/flac.md, "Other encoders").

flaco (MIT) 0.1.0 and 0.1.1, Flake 0.11 (LGPL 2.1), flaccid at a commit with its libFLAC fork (GPL 2.0), FlacGPU 0.2.1 (LGPL 2.1 or later) and FLACCL 1.0.0
(LGPL 2.1 or later by its source files' headers; the package also holds the text of GPL 2), and CUETools' Flake of CUETools 2.1.6 and 2.2.6 (LGPL 2.1 or later; a release package, Windows only). The LGPL and GPL ones are built and run as black boxes: their sources are never read by anyone who writes the analyzer. flacout (no source,
no stated license for it) runs on Windows only and its binary is never committed.

The programs run as black boxes on the GitHub runner that .github/workflows/flac-encoder-fixtures.yml starts; this module builds them there into .cache/encoders.

    python3 flac_encoders_tool.py build <encoder> ...   builds and prints each program's path
"""

import pathlib
import shutil
import subprocess
import sys
import tarfile
import tempfile
import zipfile

import downloads

ROOT = pathlib.Path(__file__).resolve().parents[2]
CACHE = ROOT / ".cache" / "encoders"

GITHUB = "https://codeload.github.com/"

# Name: (archive, SHA-256, addresses).
SOURCES = {
    "flaco-0.1.0": ("flaco-0.1.0.tar.gz", "6f4691e02acd4bc7538d4619484907c403b3db49acaf660acd0797ce841fee94", [GITHUB + "jorgeio/flaco/tar.gz/refs/tags/v0.1.0", downloads.private("mirrors/tools/encoders/flaco-0.1.0.tar.gz")]),
    "flaco-0.1.1": ("flaco-0.1.1.tar.gz", "a70aac79169915f912872ce219302272505b0545bd1367d2e96591105e26d2b5", [GITHUB + "jorgeio/flaco/tar.gz/refs/tags/v0.1.1", downloads.private("mirrors/tools/encoders/flaco-0.1.1.tar.gz")]),
    "flake-0.11": ("flake-0.11.tar.bz2", "8dd249888005c2949cb4564f02b6badb34b2a0f408a7ec7ab01e11ceca1b7f19", ["https://sourceforge.net/projects/flake-enc/files/flake/0.11/flake-0.11.tar.bz2/download", downloads.private("mirrors/tools/encoders/flake-0.11.tar.bz2")]),
    "flaccid": ("flaccid-777a62f.tar.gz", "9f138f89bb8e6bf05135d2125ddda92cf35fc15b4c027643e6b1f13b1928043e", [GITHUB + "chocolate42/flaccid/tar.gz/777a62f6f7d5f39a77a99fbf1411c87732325a15", downloads.private("mirrors/tools/encoders/flaccid-777a62f.tar.gz")]),
    "flaccid-libflac": ("flaccid-libflac-b614eb6.tar.gz", "fa0cfaca7f55a317a0ba41bb6fd7ae4a38a85f14e977ece3dffd4fcd9e759b41", [GITHUB + "chocolate42/flac/tar.gz/b614eb62bf8d1061b9b66184df4384a455deea7a", downloads.private("mirrors/tools/encoders/flaccid-libflac-b614eb6.tar.gz")]),
    "flacgpu-0.2.1": ("flacgpu-0.2.1.tar.gz", "5f3d7d14ac9afa123d8964ccde956bcfe3e326e2c8e26dedfd72eb575bf3036c", [GITHUB + "Selur/FlacGPU/tar.gz/refs/tags/0.2.1", downloads.private("mirrors/tools/encoders/flacgpu-0.2.1.tar.gz")]),
    "flaccl-1.0.0": ("flaccl-1.0.0.tar.gz", "1f3a47bfda5e2acbbd7e3e919ce651f30bfea2a1fdc2a7bb7f50b1525cc74e8e", [GITHUB + "LasmGratel/FLACCL/tar.gz/refs/tags/v1.0.0", downloads.private("mirrors/tools/encoders/flaccl-1.0.0.tar.gz")]),
    "cuetools-2.1.6": ("CUETools_2.1.6.zip", "1c4dbaab7bbfbc111f2c2c73321e67a3e948ca60e1e1e04f7381dbad1d75d273", ["https://github.com/gchudov/cuetools.net/releases/download/v2.1.6/CUETools_2.1.6.zip", downloads.private("mirrors/tools/encoders/CUETools_2.1.6.zip")]),
    "cuetools-2.2.6": ("CUETools_2.2.6.zip", "103b209502935c911f2162a5babfb21550476413aee13d88187e39783a2a2e32", ["https://github.com/gchudov/cuetools.net/releases/download/v2.2.6/CUETools_2.2.6.zip", downloads.private("mirrors/tools/encoders/CUETools_2.2.6.zip")]),
    "flacout": ("flacout.exe", "e7c5bc1f416b2463b51a8c5d70f2880c2aae8a074d1013b2e49a39beb27abe47", ["http://advsys.net/ken/util/flacout.exe", downloads.private("mirrors/tools/encoders/flacout.exe")]),
}


def sources():
    for archive, digest, addresses in SOURCES.values():
        yield archive, digest, addresses


def fetch(name):
    archive, digest, addresses = SOURCES[name]
    CACHE.mkdir(parents=True, exist_ok=True)
    path = CACHE / archive
    downloads.fetch(addresses, digest, path)
    return path


def unpack(name, target):
    """Extracts the source of name into target, without its top folder."""
    with tempfile.TemporaryDirectory() as temp:
        with tarfile.open(fetch(name)) as files:
            files.extractall(temp, filter="data")
        top = next(p for p in pathlib.Path(temp).iterdir() if p.is_dir())
        shutil.rmtree(target, ignore_errors=True)
        shutil.move(str(top), str(target))


def run(arguments, cwd):
    result = subprocess.run(arguments, cwd=cwd, capture_output=True, text=True)
    if result.returncode != 0:
        raise SystemExit(f"{' '.join(map(str, arguments))} failed:\n{result.stdout[-3000:]}\n{result.stderr[-3000:]}")


def build(name):
    """Builds encoder `name` and returns the program's path."""
    tree = CACHE / f"build-{name}"
    if name.startswith("flaco-"):
        program = tree / "build" / "flaco"
        if not program.exists():
            unpack(name, tree)
            run(["make", "build/flaco"], tree)
    elif name == "flake-0.11":
        program = tree / "flake" / "flake"
        if not program.exists():
            unpack(name, tree)
            run(["./configure"], tree)
            run(["make"], tree)
    elif name == "flaccid":
        program = tree / "flaccid"
        if not program.exists():
            unpack(name, tree)
            library = tree / "libflac"
            unpack("flaccid-libflac", library)
            run(["cmake", "-S", ".", "-B", "build", "-DCMAKE_BUILD_TYPE=Release", "-DBUILD_SHARED_LIBS=OFF", "-DBUILD_CXXLIBS=OFF", "-DBUILD_PROGRAMS=OFF",
                 "-DBUILD_EXAMPLES=OFF", "-DBUILD_TESTING=OFF", "-DBUILD_DOCS=OFF", "-DINSTALL_MANPAGES=OFF", "-DWITH_OGG=OFF", "-DENABLE_MULTITHREADING=OFF"], library)
            run(["cmake", "--build", "build", "-j4"], library)
            archive = next(library.glob("build/**/libFLAC*.a"))
            units = ["chunk", "common", "fixed", "flaccid", "gasc", "gset", "load", "peakset", "seektable"]
            run(["gcc", "-O3", "-funroll-loops", "-fopenmp", "-o", "flaccid", *(f"{u}.c" for u in units), "-Ilibflac/include", str(archive), "-lmbedcrypto", "-lcrypto", "-lm", "-logg"], tree)
    elif name == "flacgpu-0.2.1":
        program = tree / "target" / "release" / "flacgpu"
        if not program.exists():
            unpack(name, tree)
            run(["cargo", "build", "--release", "--locked", "--no-default-features"], tree)
    elif name == "flaccl-1.0.0":
        program = tree / "out" / "FLACCL.dll"
        if not program.exists():
            unpack(name, tree)
            run(["dotnet", "build", "-c", "Release", "-o", "out", "-p:PublishAot=false", "FLACCL.csproj"], tree)
    elif name.startswith("cuetools-"):
        # CUETools' Flake command line (CUETools.Flake.exe), a .NET Framework program of the release package: Windows only, run as a black box.
        program = tree / f"CUETools_{name.split('-')[1]}" / "CUETools.Flake.exe"
        if not program.exists():
            with zipfile.ZipFile(fetch(name)) as files:
                files.extractall(tree)
    elif name == "flacout":
        return fetch(name)
    else:
        raise SystemExit(f"unknown encoder {name}")
    return program


def command(name):
    """The command line that starts encoder `name`."""
    program = build(name)
    return ["dotnet", str(program)] if program.suffix == ".dll" else [str(program)]


if __name__ == "__main__":
    if len(sys.argv) < 3 or sys.argv[1] != "build":
        raise SystemExit(__doc__)
    for chosen in sys.argv[2:]:
        print(build(chosen))
