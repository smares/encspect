#!/usr/bin/env python3
"""FFmpeg 9.1 (LGPL) with fdk-aac 3.0.0's xHE-AAC library (the Fraunhofer FDK AAC license), built from their release tarballs for the fixtures that show what FFmpeg 9.1's two
AAC encoders write (make_ffmpeg91_aac_fixtures.py, docs/formats/aac.md). Both are used as black boxes: the programs are built and run, and the scripts read none of their source.
Neither is redistributed, and the build (--enable-nonfree) may not be.

The cross-checks keep their own FFmpeg versions; this build is for the fixtures only.

    python3 scripts/fixtures/ffmpeg91_tool.py   builds in .cache/encoders and prints the version line (needs cmake, make, pkg-config, nasm and a C and C++ compiler)
"""

import hashlib
import os
import pathlib
import subprocess
import tarfile
import tempfile

import downloads

CACHE = pathlib.Path(__file__).resolve().parents[2] / ".cache" / "encoders"
FFMPEG = ("ffmpeg-9.1.tar.xz", "1a4d394ae63d190a526cd052eb4415c156b5c5e2df37efab41a7de0b8fde2433", ["https://ffmpeg.org/releases/ffmpeg-9.1.tar.xz", downloads.private("mirrors/tools/decoders/ffmpeg-9.1.tar.xz")])
FDK = ("fdk-aac-3.0.0.tar.gz", "70b95857b958fb8f794489307a87845dde4cc1fcea060f3f29f40e4b2fe16c82",
       ["https://downloads.sourceforge.net/project/opencore-amr/fdk-aac/fdk-aac-3.0.0.tar.gz",
        downloads.private("mirrors/tools/encoders/fdk-aac-3.0.0.tar.gz")])

CONFIGURE = [
    "--disable-everything", "--disable-autodetect", "--disable-doc", "--disable-ffplay", "--disable-ffprobe", "--enable-libfdk-xhe-aac", "--enable-nonfree",
    "--enable-encoder=aac,libfdk_xhe_aac,pcm_s16le", "--enable-decoder=aac,pcm_s16le", "--enable-muxer=mp4,ipod,adts,wav,null", "--enable-demuxer=mov,aac,wav",
    "--enable-parser=aac", "--enable-filter=aresample,aformat,anull", "--enable-protocol=file,pipe", "--enable-bsf=aac_adtstoasc",
]


# Where the built program is cached: the name carries the pins and the configuration, so that a change of either builds again.
PREFIX = CACHE / f"ffmpeg-9.1-bin-{hashlib.sha256(repr((FFMPEG, FDK, CONFIGURE)).encode()).hexdigest()[:12]}"


def sources():
    yield from (FFMPEG, FDK)


def unpack(pin, directory):
    name, digest, addresses = pin
    CACHE.mkdir(parents=True, exist_ok=True)
    downloads.fetch(addresses, digest, CACHE / name)
    with tarfile.open(CACHE / name) as files:
        files.extractall(directory, filter="data")
    return next(p for p in directory.iterdir() if p.is_dir())


def environment():
    return dict(os.environ, LD_LIBRARY_PATH=str(PREFIX / "lib"))


def build():
    """Returns the ffmpeg program, built in .cache/encoders once, and the environment it runs in."""
    program = PREFIX / "bin" / "ffmpeg"
    if not program.exists():
        with tempfile.TemporaryDirectory() as temp:
            temp = pathlib.Path(temp)
            (temp / "fdk").mkdir()
            (temp / "ffmpeg").mkdir()
            fdk = unpack(FDK, temp / "fdk")
            for command in (["cmake", "-S", ".", "-B", "build", "-DCMAKE_BUILD_TYPE=Release", "-DBUILD_SHARED_LIBS=ON", "-DBUILD_PROGRAMS=OFF",
                             f"-DCMAKE_INSTALL_PREFIX={PREFIX}", "-DCMAKE_INSTALL_LIBDIR=lib"], ["cmake", "--build", "build", "-j4"], ["cmake", "--install", "build"]):
                subprocess.run(command, cwd=fdk, check=True, capture_output=True)
            ffmpeg = unpack(FFMPEG, temp / "ffmpeg")
            variables = dict(os.environ, PKG_CONFIG_PATH=str(PREFIX / "lib" / "pkgconfig"))
            for command in (["./configure", f"--prefix={PREFIX}", *CONFIGURE], ["make", "-j4"], ["make", "install"]):
                subprocess.run(command, cwd=ffmpeg, env=variables, check=True, capture_output=True)
    return program, environment()


if __name__ == "__main__":
    ffmpeg, variables = build()
    print(subprocess.run([str(ffmpeg), "-version"], env=variables, capture_output=True, text=True, check=True).stdout.splitlines()[0])
