"""The Opus tools of the cross-checks, and the sources the decoder and the notices refer to.

- opus-1.5.2.tar.gz, pinned by SHA-256: libopus 1.5.2 (BSD-3-Clause, Copyright (c) 2001-2023 Xiph.Org, Skype Limited, Octasic, Jean-Marc Valin, Timothy B. Terriberry,
  CSIRO, Gregory Maxwell, Mark Borgerding, Erik de Castro Lopo, Mozilla, Amazon). The decoder follows its decoding code (the reference
  decoder of RFC 6716 as RFC 8251 updates it, and libopus where the RFC calls its repository current) and takes its tables as format data. The source is not
  redistributed; its COPYING (the same text in 1.6.1) is the text scripts/release/make_notices.py puts in THIRD-PARTY-NOTICES.md (--fetch checks the hash). opus_tables.py writes the decoder's tables from it, and
  opus_enc.c (build_enc, libopus' encoder) is built against it for the fixtures of make_external_vorbis_opus_fixtures.py that the other encoders cannot write: the
  committed files are 1.5.2's.
- opus-1.6.1.tar.gz, pinned by SHA-256 (the value opus-codec.org publishes for the release): libopus 1.6.1, the reference of the PCM and range coder cross-check
  (crosscheck_opus_pcm.py), with one change (PRECISION): 1.6.1 takes pi to 17 digits where 1.5.2 took it to 10, in the float MDCT and FFT twiddles of
  celt/static_modes_float.h and in the cosine of exp_rotation (PI of celt/mathops.h). The decoder keeps 1.5.2's values, so the reference is built with them too and stays
  bit exact where it was; without the change its output differs by the last bits of each sample, and by more on random packets. build_libopus() builds it in a temporary
  directory with the default configuration (float decoding; OSCE, deep PLC, DRED and QEXT (Opus HD) off, as `configure.ac` and CMakeLists.txt leave them) and without the SIMD intrinsics, so that
  the reference is the plain C code RFC 6716's decoder is: the intrinsics sum in another order and with fused multiply-adds, which moves the concealment of a mode change (a
  few 10^-3 of full scale in the 5 ms it covers) and nothing else.
- rfc6716.txt and rfc8251.txt: the specifications, pinned (the RFC's code is Simplified BSD under its copyright notice).
- rfc7845.txt and rfc8486.txt: the Ogg encapsulation of Opus and its ambisonics channel mapping families, pinned, which the parser's descriptions and articles cite.
- opus_testvectors-rfc8251.tar.gz and opus_testvectors.tar.gz: the test vectors of RFC 8251 and of RFC 6716, downloaded and never committed (their license is unverified,
  docs/design/lossy-decoders.md): per vector the packets with the encoder's final range coder state (testvectorNN.bit, the opus_demo format) and the reference output
  (testvectorNN.dec, and the mono decode testvectorNNm.dec).
- opus_pcm.c (build_pcm, decode_ogg, decode_bit) is built against libopus 1.6.1 and decodes to floats.
"""

import json
import os
import pathlib
import shutil
import subprocess
import tarfile
import tempfile

import downloads

LIBOPUS_NAME = "opus-1.6.1.tar.gz"
LIBOPUS_SHA256 = "6ffcb593207be92584df15b32466ed64bbec99109f007c82205f0194572411a1"
# The release has no GitHub release asset (a tag archive differs), so the mirrors are Xiph's and the Internet Archive's copy.
LIBOPUS_ADDRESSES = [
    "https://downloads.xiph.org/releases/opus/opus-1.6.1.tar.gz",
    "https://ftp.osuosl.org/pub/xiph/releases/opus/opus-1.6.1.tar.gz",
    downloads.archived("https://downloads.xiph.org/releases/opus/opus-1.6.1.tar.gz", "2026"),
]

# The release the decoder's code and tables were written from, and the encoder of the committed external-libopus fixtures.
DERIVED_NAME = "opus-1.5.2.tar.gz"
DERIVED_SHA256 = "65c1d2f78b9f2fb20082c38cbe47c951ad5839345876e46941612ee87f9a7ce1"
DERIVED_ADDRESSES = [
    "https://github.com/xiph/opus/releases/download/v1.5.2/opus-1.5.2.tar.gz",
    "https://downloads.xiph.org/releases/opus/opus-1.5.2.tar.gz",
]

RFC6716_NAME = "rfc6716.txt"
RFC6716_SHA256 = "41caac5240a4a22661efd0031d5b7aee48f3c0bde3b2cdcee8165932e485f98c"
RFC6716_ADDRESSES = ["https://www.rfc-editor.org/rfc/rfc6716.txt", downloads.archived("https://www.rfc-editor.org/rfc/rfc6716.txt", "2026")]

RFC8251_NAME = "rfc8251.txt"
RFC8251_SHA256 = "86abdb8c0fa1b0b6e1b9c1f324163ca152a8d2d9debd10461da3d56438489ecd"
RFC8251_ADDRESSES = ["https://www.rfc-editor.org/rfc/rfc8251.txt", downloads.archived("https://www.rfc-editor.org/rfc/rfc8251.txt", "2026")]

RFC7845_NAME = "rfc7845.txt"
RFC7845_SHA256 = "c2e6041543a315c4944a8cdf47be7c701fae70f380868d8d538f35b6edb08edd"
RFC7845_ADDRESSES = ["https://www.rfc-editor.org/rfc/rfc7845.txt", downloads.archived("https://www.rfc-editor.org/rfc/rfc7845.txt", "2026")]

RFC8486_NAME = "rfc8486.txt"
RFC8486_SHA256 = "8e8b557c5bfc6b521da863414db0b7af556ff27164ff4ef78c73fb5951342974"
RFC8486_ADDRESSES = ["https://www.rfc-editor.org/rfc/rfc8486.txt", downloads.archived("https://www.rfc-editor.org/rfc/rfc8486.txt", "2026")]

VECTORS_8251_NAME = "opus_testvectors-rfc8251.tar.gz"
VECTORS_8251_SHA256 = "6b26a22f9ba87b2b836906a9bb7afec5f8e54d49553b1200382520ee6fedfa55"
VECTORS_8251_ADDRESSES = [
    "https://opus-codec.org/static/testvectors/opus_testvectors-rfc8251.tar.gz",
    downloads.archived("https://opus-codec.org/static/testvectors/opus_testvectors-rfc8251.tar.gz", "2026"),
]

VECTORS_6716_NAME = "opus_testvectors.tar.gz"
VECTORS_6716_SHA256 = "94ac78ca4f74c4e43bc9fe4ec1ad0aa36f38ab90f45b0727c40dd1e96096e767"
VECTORS_6716_ADDRESSES = [
    "https://opus-codec.org/static/testvectors/opus_testvectors.tar.gz",
    downloads.archived("https://opus-codec.org/static/testvectors/opus_testvectors.tar.gz", "2026"),
]


def sources():
    """(name, SHA-256, addresses) of every file this script downloads."""
    yield LIBOPUS_NAME, LIBOPUS_SHA256, LIBOPUS_ADDRESSES
    yield DERIVED_NAME, DERIVED_SHA256, DERIVED_ADDRESSES
    yield RFC6716_NAME, RFC6716_SHA256, RFC6716_ADDRESSES
    yield RFC8251_NAME, RFC8251_SHA256, RFC8251_ADDRESSES
    yield RFC7845_NAME, RFC7845_SHA256, RFC7845_ADDRESSES
    yield RFC8486_NAME, RFC8486_SHA256, RFC8486_ADDRESSES
    yield VECTORS_8251_NAME, VECTORS_8251_SHA256, VECTORS_8251_ADDRESSES
    yield VECTORS_6716_NAME, VECTORS_6716_SHA256, VECTORS_6716_ADDRESSES


def fetch(directory, name, digest, addresses):
    path = pathlib.Path(directory) / name
    downloads.fetch(addresses, digest, path)
    return path


def fetch_libopus(directory):
    """The release the decoder's code and tables were written from (1.5.2)."""
    return fetch(directory, DERIVED_NAME, DERIVED_SHA256, DERIVED_ADDRESSES)


def fetch_reference(directory):
    return fetch(directory, LIBOPUS_NAME, LIBOPUS_SHA256, LIBOPUS_ADDRESSES)


def fetch_vectors(directory, which="8251"):
    """Downloads the test vectors and returns the directory that holds testvectorNN.bit and .dec (extracted below directory)."""
    name, digest, addresses = (VECTORS_8251_NAME, VECTORS_8251_SHA256, VECTORS_8251_ADDRESSES) if which == "8251" else (VECTORS_6716_NAME, VECTORS_6716_SHA256, VECTORS_6716_ADDRESSES)
    archive = fetch(directory, name, digest, addresses)
    target = pathlib.Path(directory) / ("vectors" + which)
    if not target.exists():
        target.mkdir()
        with tarfile.open(archive) as tar:
            tar.extractall(target, filter="data")
    folders = {path.parent for path in target.rglob("testvector*.bit")}
    return sorted(folders)[0]


# The change the reference build of 1.6.1 gets (see the module's docstring): 1.5.2's twiddle tables and its PI.
PRECISION = ("#define PI 3.1415926535897931", "#define PI 3.141592653f")


def extract_libopus(directory, reference=False):
    """Extracts the pinned libopus (1.5.2, or with reference 1.6.1 with PRECISION applied) below directory and returns the folder of its source."""
    archive = fetch_reference(directory) if reference else fetch_libopus(directory)
    target = pathlib.Path(directory) / archive.name.removesuffix(".tar.gz")
    if not target.exists():
        with tarfile.open(archive) as tar:
            tar.extractall(target, filter="data")
        if reference:
            source = next(target.iterdir())
            shutil.copyfile(extract_libopus(directory) / "celt" / "static_modes_float.h", source / "celt" / "static_modes_float.h")
            header = source / "celt" / "mathops.h"
            text = header.read_text(encoding="utf-8")
            if text.count(PRECISION[0]) != 1:
                raise SystemExit(f"{header}: PI is not where PRECISION expects it")
            header.write_text(text.replace(*PRECISION), encoding="utf-8", newline="\n")
    return next(target.iterdir())


PCM_SOURCE = pathlib.Path(__file__).resolve().parent / "opus_pcm.c"


def build_libopus(directory, reference):
    """Builds a pinned libopus (float, default options; 1.6.1 with reference, else 1.5.2) below directory and returns the folder that holds include/ and lib/."""
    source = extract_libopus(directory, reference)
    suffix = "-1.6.1" if reference else "-1.5.2"
    build = pathlib.Path(directory) / ("libopus-build" + suffix)
    prefix = pathlib.Path(directory) / ("libopus-install" + suffix)
    if not (prefix / "lib" / "libopus.a").exists():
        build.mkdir(exist_ok=True)
        subprocess.run(["cmake", str(source), "-DCMAKE_BUILD_TYPE=Release", "-DOPUS_BUILD_PROGRAMS=OFF", "-DOPUS_BUILD_TESTING=OFF", "-DOPUS_DISABLE_INTRINSICS=ON", "-DCMAKE_C_FLAGS=-ffp-contract=off -O2",
                        f"-DCMAKE_INSTALL_PREFIX={prefix}"], cwd=build, check=True, capture_output=True)
        subprocess.run(["cmake", "--build", ".", "-j4"], cwd=build, check=True, capture_output=True)
        subprocess.run(["cmake", "--install", "."], cwd=build, check=True, capture_output=True)
    return prefix


def build_pcm(directory):
    """Compiles opus_pcm.c against the pinned libopus 1.6.1 and returns the binary."""
    prefix = build_libopus(directory, reference=True)
    binary = pathlib.Path(directory) / "opus_pcm"
    if not binary.exists():
        subprocess.run(["cc", "-O1", "-ffp-contract=off", f"-I{prefix / 'include'}", "-o", str(binary), str(PCM_SOURCE), str(prefix / "lib" / "libopus.a"), "-logg", "-lm"], check=True)
    return binary


ENC_SOURCE = pathlib.Path(__file__).resolve().parent / "opus_enc.c"


def build_enc(directory):
    """Compiles opus_enc.c (libopus 1.5.2's encoder, writing Ogg Opus files) and returns the binary."""
    prefix = build_libopus(directory, reference=False)
    binary = pathlib.Path(directory) / "opus_enc"
    if not binary.exists():
        subprocess.run(["cc", "-O1", "-ffp-contract=off", f"-I{prefix / 'include'}", "-o", str(binary), str(ENC_SOURCE), str(prefix / "lib" / "libopus.a"), "-logg", "-lm"], check=True)
    return binary


def build_enc_extensions(directory):
    """Compiles opus_enc.c against libopus 1.6.1 with Opus HD (--enable-qext) and DRED (--enable-dred), which write extensions into the packet padding, and returns the binary."""
    target = pathlib.Path(directory) / "libopus-release-1.6.1"
    if not target.exists():
        with tarfile.open(fetch_reference(directory)) as tar:
            tar.extractall(target, filter="data")
    source = next(target.iterdir())
    build = pathlib.Path(directory) / "libopus-build-extensions"
    binary = pathlib.Path(directory) / "opus_enc_extensions"
    prefix = pathlib.Path(directory) / "libopus-install-extensions"
    library = prefix / "lib" / "libopus.a"
    if not binary.exists():
        build.mkdir(exist_ok=True)
        if not library.exists():
            subprocess.run([str(source / "configure"), "--enable-qext", "--enable-dred", "--disable-shared", "--disable-doc", "--disable-extra-programs", "CFLAGS=-ffp-contract=off -O2", f"--prefix={prefix}"],
                           cwd=build, check=True, capture_output=True)
            subprocess.run(["make", "-j4", "install"], cwd=build, check=True, capture_output=True)
        subprocess.run(["cc", "-O1", "-ffp-contract=off", f"-I{prefix / 'include'}", "-o", str(binary), str(ENC_SOURCE), str(library), "-logg", "-lm"], check=True)
    return binary


def decode_pcm(binary, mode, arguments, output, reset_empty=False):
    """Runs opus_pcm (mode "ogg": [INPUT]; mode "bit": [CHANNELS, INPUT]; reset_empty resets the decoder at each packet of no frame data) and returns (the packets, one dict each, and the stream's channels)."""
    environment = {**os.environ, "OPUS_PCM_RESET_EMPTY": "1"} if reset_empty else None
    result = subprocess.run([str(binary), mode, *[str(a) for a in arguments], str(output)], capture_output=True, text=True, env=environment)
    if result.returncode != 0:
        return None
    lines = [json.loads(line) for line in result.stdout.splitlines()]
    return lines[:-1], lines[-1]


def work_directory():
    return tempfile.mkdtemp(prefix="opus-")
