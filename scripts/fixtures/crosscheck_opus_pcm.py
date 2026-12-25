#!/usr/bin/env python3
"""Compares the PCM that Encspect's Opus decoder delivers with libopus's and FFmpeg's, by position
(docs/formats/opus.md, "Decoding"; docs/design/lossy-decoders.md, "The PCM cross-checks"; docs/development.md, "Opus decoding").

    crosscheck_opus_pcm.py [--pcmdump CMD] [--ffmpeg PATH] [--keep DIR] [--work DIR] [--no-vectors] [FILE ...]

CMD runs a built tests/Encspect.PcmDump, for example "dotnet tests/Encspect.PcmDump/bin/Release/net10.0/Encspect.PcmDump.dll" (the default is that path relative to
the repository). With no FILE the script takes every Opus file of tests/fixtures/ogg and the 12 test vectors of RFC 8251 (downloaded at a pinned SHA-256, never committed,
and written as Ogg Opus files: one packet a page, the header of two channels, no pre-skip).

For each file:

- PcmDump writes the samples of the decoded stream (floats at full scale 1.0, interleaved) with the runs of positions they cover. Positions are untrimmed, at the coded
  stage.
- libopus 1.6.1 (opus_tool.py builds the pinned release, with 1.5.2's pi in two places (opus_tool.PRECISION), without SIMD intrinsics, so that it is the plain C code that RFC 6716's decoder is; opus_pcm.c) is given each
  packet alone, with the header's output gain, and writes floats at the same stage. A file whose headers libopus refuses must not be decoded by the analyzer either.
- FFmpeg's native Opus decoder is a second reference for mono and stereo files; it trims by the pre-skip and the end, which leaves positions only the analyzer has.
- compare_pcm.py compares by position within the bounds of the design (per channel the RMS of the difference at most 2^-15 / sqrt(12) of full scale, its largest
  magnitude at most 2^-14): the floats are compared as floats, nothing is rounded to 16 bits.
- Positions only one side has are listed: those the analyzer withheld after a gap or a frame of no data (3,840 samples, 80 ms), and those a reference conceals. A file
  with positions listed that EXPECTED does not pin fails.

For the test vectors the final range coder state of every packet is a second, stricter check: tests/Encspect.Tests/Formats/Opus/OpusRangeStateTests.cs holds the entropy pass to the
state the encoder stored, and this script holds the decoder's samples to libopus's.

Exit status 0 where every bound holds, 1 where one fails, 2 for a usage error.
"""

import argparse
import json
import pathlib
import shlex
import shutil
import struct
import subprocess
import sys
import tempfile

HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import opus_tool  # noqa: E402
import work_folder  # noqa: E402

ROOT = HERE.parents[1]
FIXTURES = ROOT / "tests" / "fixtures"
DEFAULT_PCMDUMP = "dotnet " + str(ROOT / "tests" / "Encspect.PcmDump" / "bin" / "Release" / "net10.0" / "Encspect.PcmDump.dll")

# The positions only one side has in the fixtures where they differ, by file: [first, end) of samples at the coded stage. Pinned, so that a change in what the analyzer
# withholds or decodes fails here. "exclude" lists samples both sides have and that are left out of the bound, as FIRST:END:
# - opus-packets-corrupt.opus: a packet of no bytes, then packets whose framing breaks RFC 6716, section 3.4, between valid ones. libopus refuses the broken ones and decodes
#   the valid ones on the state it has; the analyzer counts each broken packet as lost, starts over at the next valid one and withholds its 80 ms, which is longer than the
#   packets (960 samples) between two broken ones, so it outputs the first valid packet only.
# - opus-toc-configs.opus: frames of no bytes. libopus conceals them and goes on with the state concealment leaves; the analyzer starts over, withholds the frame and the
#   80 ms after it (decision 5 of docs/design/lossy-decoders.md) and decodes the next frames on a fresh state, whose energy prediction (CELT) and filters (SILK) have not
#   converged to libopus's in the 1,920 samples that follow the withheld span before the next frame of no bytes: the largest difference there is 1.9e-3 of full scale.
#
# - opus-empty-page-bad-crc.opus and opus-start-negative-crc-failed.opus: libogg drops a page that fails its CRC and the packets that were pending across it or that it holds, which the analyzer decodes
#   and writes (and withholds from the measurements, docs/design/damaged-units.md); the positions are the analyzer's alone, the rest equals libopus's.
# - opus-gap-then-end-page.opus: the packet of the end-of-stream page that follows a lost page is decoded and written, and its 960 positions are withheld as after a gap (80 ms of
#   pre-roll, RFC 7845 section 4.6), so they are the reference's alone; the page is kept whole, where opusdec drops it (docs/formats/opus.md).
# - opus-empty-first-frame.opus and opus-multistream-empty-frames.opus: the same, for packets whose first frame (or, in the second, one frame of each stream) holds no data; the
#   frames of a packet after the withheld span are written, and they and the packets that follow are excluded for as long as the difference is outside the bound (largest 1.2e-3 right after the span). The tail
#   frames the fix writes lie inside these ranges and are not compared by value, because libopus conceals where the analyzer starts over; their presence is pinned all the same, since a
#   dropped tail grows the reference-only part: the state libopus's concealment leaves differs from the fresh state the analyzer decodes them on, and these streams are random bytes, which converge slowly.
#
# Bit exact: the family 3 fixtures libopus's projection encoder wrote and the dense crafted one (EXACT_PREFIXES): the demixing matrix is applied in the order libopus adds, so the bound is 0.0, which a
# mis-scaled matrix or another summation order would break where the general bound (2^-14) would not.
#
# Skipped, a divergence on purpose: the crafted family 3 headers whose decoded channel count N + M differs from the output channel count (opus-ambisonics-family-3-fewer-decoded
# and -more-decoded). The analyzer follows RFC 8486 section 3.2 (S = D X over all N + M columns, any count); libopus refuses N + M < C (validate_layout) and routes only the first C
# decoded channels when N + M > C.
EXACT_PREFIXES = ("external-libopus-ambisonics-", "opus-ambisonics-family-3-dense")
EXPECTED = {
    "opus-ambisonics-family-3-fewer-decoded.opus": {"analyzer": [], "reference": [], "skip": "family 3 with N + M < C: RFC 8486 decodes it, libopus's projection decoder refuses it"},
    "opus-ambisonics-family-3-more-decoded.opus": {"analyzer": [], "reference": [], "skip": "family 3 with N + M > C: RFC 8486 sums all N + M columns, libopus's projection decoder routes only the first C decoded channels"},
    "opus-packets-corrupt.opus": {"analyzer": [], "reference": [[960, 30720]]},
    "matroska/size-past-parent.mka": {"analyzer": [], "reference": [], "skip": "an element whose size runs past its parent: FFmpeg's demuxer reads other blocks than the analyzer, so the packets differ"},
    "matroska/block-group-damaged.mka": {"analyzer": [], "reference": [], "skip": "a damaged block group: FFmpeg's demuxer reads other blocks than the analyzer, so the packets differ"},
    "opus-empty-first-frame.opus": {"analyzer": [], "reference": [[9600, 14400], [24960, 28920]], "exclude": ["14400:19200", "28920:32760"]},
    "opus-empty-page-bad-crc.opus": {"analyzer": [[27840, 28800]], "reference": []},
    "opus-start-negative-crc-failed.opus": {"analyzer": [[9600, 19200]], "reference": []},
    "opus-multistream-empty-frames.opus": {"analyzer": [], "reference": [[9600, 15360]], "exclude": ["15360:20160"]},
    "external-libopus-mono-silk-dtx.opus": {"analyzer": [], "reference": [], "skip": "the analyzer starts over at each frame of no data where libopus conceals and goes on with the state concealment leaves: the samples differ for the whole burst after each span (up to 0.074 of full scale in this file, 69,077 samples), and the comparison that holds is the one against libopus reset at each such frame (RESET_COMPARED), bit for bit"},
    "opus-toc-configs.opus": {"analyzer": [], "reference": [[61440, 67200], [69120, 71040]], "exclude": ["67200:69120"]},
    "opus-cut-mid-page.opus": {"analyzer": [[19200, 23040]], "reference": []},
    "opus-gap-then-end-page.opus": {"analyzer": [], "reference": [[7680, 8640]]},
    "opus-zero-frames-packet.opus": {"analyzer": [], "reference": [[19200, 23040]], "exclude": ["23040:27840"]},
}


# The Matroska and MP4 files that hold Opus and that FFmpeg cannot copy into an Ogg file (the container is the one it opens or the track it writes is not Opus), each with the reason. A listed
# file that FFmpeg copies, and an unlisted file it does not, fails the run (with --containers).
REMUX_REFUSED = {
    "matroska/compression-private-bzlib.mka": "FFmpeg cannot write the Ogg header: the copied track stays bzlib-compressed, so its codec parameters are incorrect",
    "matroska/cut-at-segment-seeks.mka": "FFmpeg's demuxer refuses the file (invalid data) where the Segment is cut",
    "matroska/cut-at-segment.mka": "FFmpeg's demuxer refuses the file (invalid data) where the Segment is cut",
    "matroska/eight-octet-id.mka": "FFmpeg's demuxer does not read an element ID of eight octets (\"Not yet implemented\")",
    "matroska/encrypted-empty.mka": "FFmpeg's demuxer reaches the end of the file before it finds a track",
    "matroska/external-mkvmerge-two-tracks.mka": "the first audio track is not the Opus one, and FFmpeg cannot write the other codec into Ogg",
    "matroska/five-byte-id-in-block-group.mka": "FFmpeg's demuxer does not read an element ID of five octets (\"Not yet implemented\")",
    "matroska/header-fields.mka": "FFmpeg's demuxer does not read an element size or ID the file uses (\"Not yet implemented\")",
    "matroska/header-limits-large.mka": "FFmpeg's demuxer does not read an element size or ID the file uses (\"Not yet implemented\")",
    "matroska/missing-top-level.mka": "FFmpeg finds no audio track to write (invalid argument for the output)",
    "matroska/text-and-values.mka": "FFmpeg finds no audio track to write (invalid argument for the output)",
    "mp4/opus-dops-version-1-in-mp4.m4a": "FFmpeg's demuxer refuses the file (invalid data): the dOps box has version 1",
}

# The container files whose Opus track FFmpeg copies and the analyzer reads no audio of, each with the reason; the comparison has nothing to hold the reference to. A listed file the analyzer decodes,
# and an unlisted file it does not, fails the run.
CONTAINER_NO_AUDIO = {
    "matroska/compression-bzlib.mka": "a track compressed with bzlib, which the analyzer does not undo",
    "matroska/compression-hides-compression.mka": "header stripping over a zlib compression: the settings are unreadable, so the frames are not read",
    "matroska/compression-hides-encryption.mka": "header stripping over an encryption: the frames count as encrypted by an unknown algorithm and are not read",
    "matroska/encoding-order.mka": "two ContentEncodings with the same order: they cannot be ordered, so the frames are not read",
    "matroska/encrypted-3des-aes-settings.mka": "a track encrypted with 3DES: its frames are not read",
    "matroska/encrypted-3des.mka": "a track encrypted with 3DES: its frames are not read",
    "matroska/encrypted-cbc.mka": "a track encrypted with AES-CBC: its frames are not read",
    "matroska/encrypted-chain.mka": "a chain of encryptions and stripping: the frames are encrypted and not read",
    "matroska/encrypted-in-chain-middle.mka": "a chain with an encryption in the middle: the frames are encrypted and not read",
    "matroska/encrypted-next-encoding.mka": "AES-CTR over header stripping: the frames are encrypted and not read",
    "matroska/encrypted-over-3des.mka": "AES-CTR over 3DES: the frames are encrypted and not read",
    "matroska/encrypted-over-algorithm-none.mka": "AES-CTR over an encoding of algorithm 0: the frames count as encrypted and are not read",
    "matroska/encrypted-track-timestamp-scale.mka": "an encrypted track: its frames are not read",
    "matroska/encrypted-under-bzlib.mka": "bzlib compression over AES-CTR: the frames are encrypted and not read",
    "matroska/encrypted.mka": "a track encrypted with AES-CTR: its frames are not read",
    "matroska/encryption-missing.mka": "a ContentEncoding of type 1 without a ContentEncryption: the track counts as encrypted and its frames are not read",
    "matroska/same-order-aes-modes.mka": "two encryptions of the same order: they cannot be ordered, so the frames are not read",
    "matroska/same-order-encryption-and-stripping.mka": "an encryption and header stripping of the same order: nothing is read",
    "matroska/same-order-over-encryption.mka": "two compressions of the same order over an encryption: nothing is read",
    "matroska/same-order-stray-encryption.mka": "two header strippings of the same order: nothing is read",
    "matroska/same-order-two-compressions.mka": "header stripping and zlib of the same order: nothing is read",
    "mp4/ffmpeg-cenc-opus.mp4": "a track protected by common encryption: its samples are not read",
}

# The files libopus decodes no sample of (opusdec's libogg drops the page the file is cut in, or the packets' lacing is invalid) while the analyzer decodes its whole packets, each with the reason.
# A listed file libopus decodes, and an unlisted file it does not, fails the run.
LIBOPUS_NOTHING = {
    "opus-cut-last-packet.opus": "libogg drops the page the file is cut in, and the analyzer decodes the whole packets before it",
    "matroska/lacing-invalid.mka": "observed: libopus decodes nothing of FFmpeg's copy (the blocks' lacing headers do not add up), and the analyzer decodes the whole frames it can read",
}

# The files whose stream the analyzer refuses (decode.not-possible) where libopus decodes its packets one by one: a first audio page that is not the last and has a granule position
# smaller than the samples up to it, which RFC 7845, section 4.5 makes invalid (opus.start-negative). The analyzer decodes no stream of such a file. A listed file the analyzer decodes, and an
# unlisted one it refuses, fails the run.
ANALYZER_REFUSES = {
    "opus-start-negative.opus": "RFC 7845, section 4.5: the first audio page's granule position is smaller than its samples",
}


# The files whose frames of no data (discontinuous transmission) the analyzer's decoder is also compared on against libopus 1.6.1 reset at each such packet (OPUS_PCM_RESET_EMPTY of opus_pcm.c),
# which is what the analyzer does at a frame of no data (decision 5 of docs/design/lossy-decoders.md): the positions only libopus has are the spans the analyzer withholds, and every other
# sample, those after the withheld 80 ms included, is held to the general bound. Where the comparison with libopus's concealed state differs for longer, EXPECTED excludes that stretch.
RESET_COMPARED = {
    "external-libopus-mono-silk-dtx.opus": {"analyzer": [], "reference": [[48000, 123840], [168000, 243840], [288000, 360960]]},
}


def ogg_crc(data):
    table = []
    for i in range(256):
        r = i << 24
        for _ in range(8):
            r = ((r << 1) ^ 0x04C11DB7) & 0xFFFFFFFF if r & 0x80000000 else (r << 1) & 0xFFFFFFFF
        table.append(r)
    crc = 0
    for byte in data:
        crc = ((crc << 8) & 0xFFFFFFFF) ^ table[((crc >> 24) & 0xFF) ^ byte]
    return crc


def page(serial, sequence, granule, flags, packets):
    lacing = bytearray()
    for packet in packets:
        lacing += bytes([255]) * (len(packet) // 255) + bytes([len(packet) % 255])
    body = b"".join(packets)
    header = b"OggS" + struct.pack("<BBqIII", 0, flags, granule, serial, sequence, 0) + bytes([len(lacing)]) + bytes(lacing)
    crc = ogg_crc(header + body)
    return header[:22] + struct.pack("<I", crc) + header[26:] + body


def vector_to_ogg(bit, channels, target):
    """Writes the packets of an opus_demo file as an Ogg Opus file: OpusHead, OpusTags, then a page for each packet with the granule position of its end."""
    data = bit.read_bytes()
    packets, position = [], 0
    while position + 8 <= len(data):
        length = struct.unpack(">I", data[position:position + 4])[0]
        packets.append(data[position + 8:position + 8 + length])
        position += 8 + length
    head = b"OpusHead" + bytes([1, channels]) + struct.pack("<HIhB", 0, 48000, 0, 0)
    tags = b"OpusTags" + struct.pack("<I", 7) + b"Encspect" [:7] + struct.pack("<I", 0)
    out = bytearray(page(1, 0, 0, 2, [head]) + page(1, 1, 0, 0, [tags]))
    granule = 0
    for i, packet in enumerate(packets):
        granule += samples_of(packet)
        out += page(1, 2 + i, granule, 4 if i == len(packets) - 1 else 0, [packet])
    target.write_bytes(bytes(out))


def ogg_packets(path):
    """The packets of the first logical stream of an Ogg file, whole."""
    data = path.read_bytes()
    packets, current, position, serial = [], bytearray(), 0, None
    while position + 27 <= len(data) and data[position:position + 4] == b"OggS":
        page_serial = data[position + 14:position + 18]
        serial = serial or page_serial
        segments = data[position + 26]
        body = position + 27 + segments
        for i in range(segments):
            length = data[position + 27 + i]
            if page_serial == serial:
                current += data[body:body + length]
                if length < 255:
                    packets.append(bytes(current))
                    current = bytearray()
            body += length
        position = body
    return packets


def write_bit(target, packets, ranges):
    """An opus_demo file: per packet its length and the final range coder state, both big-endian."""
    target.write_bytes(b"".join(struct.pack(">II", len(packet), final) + packet for packet, final in zip(packets, ranges)))


def random_streams(binary, folder):
    """Seeded random packets (SILK, hybrid and CELT frames, mono and stereo, 10 to 60 ms) that libopus accepts, as opus_demo files: (name, channels, path). A packet libopus refuses is dropped, so
    that both decoders see the same stream; the files hold libopus's final range coder state of each packet."""
    import random
    streams = []
    groups = {"silk": [c for c in range(0, 12)], "silk-long": [2, 3, 6, 7, 10, 11], "hybrid": [12, 13, 14, 15], "celt": list(range(16, 32)), "mixed": list(range(32))}
    for group, configs in groups.items():
        for channels in (1, 2):
            rng = random.Random(f"{group}{channels}")
            packets = []
            for _ in range(160):
                config = rng.choice(configs)
                stereo = 1 if (channels == 2 and rng.random() < 0.8) else 0
                length = rng.choice([8, 20, 40, 80, 150, 300])
                body = bytes(rng.getrandbits(8) for _ in range(length))
                packets.append(bytes([(config << 3) | (stereo << 2)]) + body)
            candidate = folder / f"random-{group}-{channels}.candidate.bit"
            write_bit(candidate, packets, [0] * len(packets))
            result = opus_tool.decode_pcm(binary, "bit", [channels, candidate], folder / "candidate.f32")
            kept = [packet for packet, line in zip(packets, result[0]) if line["samples"] > 0] if result else []
            final = folder / f"random-{group}.c{channels}.bit"
            write_bit(final, kept, [0] * len(kept))
            result = opus_tool.decode_pcm(binary, "bit", [channels, final], folder / "candidate.f32")
            write_bit(final, kept, [line["range"] for line in result[0]])
            streams.append((f"random-{group}-{channels}", channels, final))
    return streams


def samples_of(packet):
    toc = packet[0]
    config = toc >> 3
    if config < 12:
        size = [480, 960, 1920, 2880][config & 3]
    elif config < 16:
        size = 480 if config & 1 == 0 else 960
    else:
        size = 120 << (config & 3)
    code = toc & 3
    frames = 1 if code == 0 else 2 if code in (1, 2) else packet[1] & 0x3F
    return size * frames


def default_files():
    return sorted(FIXTURES.glob("ogg/*.opus"))


def ffmpeg_reference(ffmpeg, path):
    result = subprocess.run([ffmpeg, "-v", "error", "-nostdin", "-i", str(path), "-f", "f32le", "-acodec", "pcm_f32le", "-"], capture_output=True)
    return result.stdout if result.returncode == 0 and result.stdout else None


def compare(manifest, reference, channels, label, first_position=0, extra=()):
    raw = manifest.parent / f"{label}.f32"
    raw.write_bytes(reference)
    output = subprocess.run([sys.executable, str(HERE / "compare_pcm.py"), str(manifest), "--reference", str(raw), "--reference-format", "float32",
                             "--reference-channels", str(channels), "--reference-first-position", str(first_position), "--json", *extra], capture_output=True, text=True)
    if output.returncode == 2:
        return None, [f"{label}: {output.stderr.strip()}"]
    result = json.loads(output.stdout)
    problems = []
    if output.returncode != 0:
        worst = max(result["channels"], key=lambda c: c["max"])
        problems.append(f"{label}: outside the bound (largest {worst['max']:.3g}, RMS {worst['rms']:.3g})")
    return result, problems


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("files", nargs="*", type=pathlib.Path)
    parser.add_argument("--pcmdump", default=DEFAULT_PCMDUMP)
    parser.add_argument("--ffmpeg", default="ffmpeg")
    parser.add_argument("--keep", type=pathlib.Path, help="keep the dumps and the references in this folder")
    parser.add_argument("--work", type=pathlib.Path, help="build libopus and keep the downloads in this folder")
    parser.add_argument("--no-vectors", action="store_true")
    parser.add_argument("--bits", type=pathlib.Path, help="write the packets of every compared Ogg file with libopus's final range coder states as opus_demo files (name.cN.bit) in this folder, for OpusRangeStateTests")
    parser.add_argument("--no-random", action="store_true", help="leave out the seeded random streams")
    parser.add_argument("--containers", action="store_true", help="also the Opus tracks of the Matroska and MP4 fixtures: FFmpeg copies the first audio track into an Ogg file (the packets stay), which libopus decodes")
    args = parser.parse_args(argv)
    files = [p for p in (args.files or default_files()) if p.read_bytes()[:4] == b"OggS" and b"OpusHead" in p.read_bytes()[:600]]
    work = args.work or work_folder.temporary("opus-")
    work.mkdir(parents=True, exist_ok=True)
    binary = opus_tool.build_pcm(work)
    failed = compared = 0
    seen_refused, seen_no_audio, seen_nothing, seen_skipped, seen_refuses, seen_reset = set(), set(), set(), set(), set(), set()
    with tempfile.TemporaryDirectory() as temporary:
        base = args.keep or pathlib.Path(temporary)
        base.mkdir(parents=True, exist_ok=True)
        inputs = [(p, p.name, p) for p in files]
        if args.containers:
            for folder_name, patterns in (("matroska", ("*.mka", "*.mkv", "*.webm")), ("mp4", ("*.mp4", "*.m4a"))):
                for container in sorted(c for pattern in patterns for c in (FIXTURES / folder_name).glob(pattern)):
                    if b"Opus" not in container.read_bytes() and b"opus" not in container.read_bytes():
                        continue
                    remuxed = base / f"remux-{folder_name}-{container.stem}.opus"
                    result = subprocess.run([args.ffmpeg, "-v", "error", "-nostdin", "-y", "-i", str(container), "-map", "0:a:0", "-c", "copy", "-f", "ogg", str(remuxed)], capture_output=True)
                    listed = f"{folder_name}/{container.name}"
                    if result.returncode == 0 and remuxed.exists() and b"OpusHead" in remuxed.read_bytes()[:200]:
                        inputs.append((container, listed, remuxed))
                        if listed in REMUX_REFUSED:
                            print(f"FAIL {listed}: FFmpeg copies the track, so its REMUX_REFUSED entry is not needed: remove it")
                            failed += 1
                    else:
                        seen_refused.add(listed)
                        if listed in REMUX_REFUSED:
                            print(f"skip {listed}: FFmpeg cannot copy the track into an Ogg file: {REMUX_REFUSED[listed]}")
                        else:
                            print(f"FAIL {listed}: FFmpeg cannot copy the track into an Ogg file, and the file is not in REMUX_REFUSED")
                            failed += 1
        if not args.files and not args.no_random:
            for random_name, random_channels, random_bit in random_streams(binary, base):
                target = base / f"{random_name}.opus"
                vector_to_ogg(random_bit, random_channels, target)
                if args.bits:
                    args.bits.mkdir(parents=True, exist_ok=True)
                    shutil.copy(random_bit, args.bits / random_bit.name)
                inputs.append((target, f"{random_name}.opus", target))
        if not args.files and not args.no_vectors:
            vectors = opus_tool.fetch_vectors(work, "8251")
            for n in range(1, 13):
                target = base / f"testvector{n:02d}.opus"
                vector_to_ogg(vectors / f"testvector{n:02d}.bit", 2, target)
                if args.bits:
                    args.bits.mkdir(parents=True, exist_ok=True)
                    shutil.copy(vectors / f"testvector{n:02d}.bit", args.bits / f"testvector{n:02d}.bit")
                inputs.append((target, f"testvector{n:02d}.opus", target))
        for number, (path, name, ogg) in enumerate(inputs):
            dump = base / f"dump{number}"
            result = subprocess.run(shlex.split(args.pcmdump) + [str(dump), str(path)], capture_output=True)
            if result.returncode != 0:
                print(f"FAIL {name}: PcmDump exits {result.returncode}: {result.stderr.decode('utf-8', 'replace')[-300:]}")
                failed += 1
                continue
            manifest = dump / f"0000-{path.name}.pcm.json"
            streams = json.loads(manifest.read_text())["streams"] if manifest.exists() else []
            folder = base / f"work{number}"
            folder.mkdir(exist_ok=True)
            skip_reason = EXPECTED.get(name, {}).get("skip")
            if skip_reason:
                seen_skipped.add(name)
            reference = opus_tool.decode_pcm(binary, "ogg", [ogg], folder / "libopus.f32")
            problems, notes, reset_problems = [], [], []
            if args.bits and reference is not None and ogg == path and reference[1]["channels"] <= 2 and not name.startswith("testvector") and not name.startswith("random-"):
                args.bits.mkdir(parents=True, exist_ok=True)
                audio = ogg_packets(ogg)
                states = [line.get("range", 0) for line in reference[0] if "samples" in line][2:]
                # A packet of several streams (RFC 7845, section 5.1.1) holds self-delimited packets, which the .bit format and OpusRangeStateTests do not model.
                single_stream = len(audio[0]) > 18 and (audio[0][18] == 0 or (len(audio[0]) > 19 and audio[0][19] == 1))
                if single_stream and len(audio) - 2 == len(states) and all(line["samples"] > 0 for line in reference[0][2:] if "samples" in line):
                    write_bit(args.bits / f"{pathlib.Path(name).stem}.c{reference[1]['channels']}.bit", audio[2:], states)
            if reference is None:
                problems.append("libopus refuses the stream, and the analyzer " + ("decodes it" if streams else "decodes nothing"))
            elif not streams and ogg != path:
                seen_no_audio.add(name)
                if name in CONTAINER_NO_AUDIO:
                    notes.append(f"the container hands the analyzer no audio it can decode, which FFmpeg's copy does not show: {CONTAINER_NO_AUDIO[name]}")
                else:
                    problems.append("the container hands the analyzer no audio it can decode, and the file is not in CONTAINER_NO_AUDIO")
            elif not streams and name in ANALYZER_REFUSES:
                seen_refuses.add(name)
                print(f"ok   {name} (the analyzer refuses the stream, libopus decodes its packets: {ANALYZER_REFUSES[name]})")
                continue
            elif not streams:
                problems.append("the analyzer decodes no stream, libopus decodes one")
            else:
                if name in CONTAINER_NO_AUDIO:
                    problems.append("the analyzer decodes the file, so its CONTAINER_NO_AUDIO entry is not needed: remove it")
                channels = reference[1]["channels"]
                if streams[0]["channels"] != channels:
                    problems.append(f"the analyzer decoded {streams[0]['channels']} channels, libopus {channels}")
                else:
                    exclude = []
                    for span in EXPECTED.get(name, {}).get("exclude", []):
                        exclude += ["--exclude", span]
                    if not skip_reason and not (folder / "libopus.f32").stat().st_size:
                        seen_nothing.add(name)
                        if name in LIBOPUS_NOTHING:
                            print(f"ok   {name} (libopus decodes nothing, and the analyzer decodes its packets: {LIBOPUS_NOTHING[name]})")
                        else:
                            print(f"FAIL {name}: libopus decodes nothing, and the file is not in LIBOPUS_NOTHING")
                            failed += 1
                        continue
                    if name in LIBOPUS_NOTHING:
                        problems.append("libopus decodes the file, so its LIBOPUS_NOTHING entry is not needed: remove it")
                    outcome, found = compare(manifest, (folder / "libopus.f32").read_bytes(), channels, "libopus", extra=exclude)
                    problems += found
                    if outcome is not None:
                        compared += 1
                        if name.startswith(EXACT_PREFIXES) and any(c["max"] != 0 for c in outcome["channels"]):
                            problems.append(f"libopus: not bit exact (largest {max(c['max'] for c in outcome['channels']):.3g}), where family 3 fixtures must be")
                        pinned = EXPECTED.get(name, {"analyzer": [], "reference": []})
                        # Of a container the packets are the demuxers' reading, which differs for damaged files (FFmpeg drops, joins or keeps blocks another way): only the samples both decode are held.
                        if ogg == path and (outcome["notComparedOnlyInAnalyzer"] != pinned["analyzer"] or outcome["notComparedOnlyInReference"] != pinned["reference"]):
                            problems.append(f"libopus: positions only one side has: analyzer {outcome['notComparedOnlyInAnalyzer']}, reference {outcome['notComparedOnlyInReference']}, expected {pinned}")
                    if name in RESET_COMPARED:
                        seen_reset.add(name)
                        again = opus_tool.decode_pcm(binary, "ogg", [ogg], folder / "libopus-reset.f32", reset_empty=True)
                        if again is None:
                            reset_problems.append("libopus reset at the frames of no data refuses the stream")
                        else:
                            reset_outcome, found = compare(manifest, (folder / "libopus-reset.f32").read_bytes(), channels, "libopus-reset")
                            reset_problems += found
                            if reset_outcome is not None:
                                pinned = RESET_COMPARED[name]
                                if reset_outcome["notComparedOnlyInAnalyzer"] != pinned["analyzer"] or reset_outcome["notComparedOnlyInReference"] != pinned["reference"]:
                                    reset_problems.append(f"libopus reset: positions only one side has: analyzer {reset_outcome['notComparedOnlyInAnalyzer']}, reference {reset_outcome['notComparedOnlyInReference']}, expected {pinned}")
                                if any(c["max"] != 0 for c in reset_outcome["channels"]):
                                    reset_problems.append(f"libopus reset: not bit exact (largest {max(c['max'] for c in reset_outcome['channels']):.3g}), where the state after a frame of no data must be")
                    if channels <= 2 and not problems and name.startswith("testvector"):
                        second = ffmpeg_reference(args.ffmpeg, path)
                        if second is None:
                            problems.append("ffmpeg decodes nothing")
                        else:
                            notes.append("ffmpeg trims by the pre-skip and the end, as opusdec does, and is not compared sample by sample here")
            note = "; ".join(notes)
            if reset_problems:
                failed += 1
                print(f"FAIL {name}: " + "; ".join(reset_problems))
                continue
            if skip_reason:
                # A skipped file is still decoded and compared, and has to miss: where the comparison now holds, the skip is not needed.
                if problems:
                    print(f"ok   {name} (not compared: {skip_reason}; the comparison would fail: {problems[0]})")
                else:
                    failed += 1
                    print(f"FAIL {name}: the comparison holds, so its skip entry in EXPECTED is not needed: remove it")
            elif problems:
                failed += 1
                print(f"FAIL {name}: " + "; ".join(problems))
            else:
                print(f"ok   {name}" + (f" ({note})" if note else ""))
    if not args.files:
        for table, seen, what in ((REMUX_REFUSED, seen_refused, "FFmpeg copies the track"), (CONTAINER_NO_AUDIO, seen_no_audio, "the analyzer decodes it or it is not compared"),
                                  (LIBOPUS_NOTHING, seen_nothing, "libopus decodes it or it is not compared"), (ANALYZER_REFUSES, seen_refuses, "the analyzer decodes it"), (RESET_COMPARED, seen_reset, "it is not compared"), ({n: 1 for n, e in EXPECTED.items() if e.get("skip")}, seen_skipped, "it is not an input")):
            for name in sorted(n for n in set(table) - seen if args.containers or "/" not in n):
                print(f"FAIL {name}: listed as left out, and {what}: remove it")
                failed += 1
    print(f"{compared} files compared with libopus, {failed} failed")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
