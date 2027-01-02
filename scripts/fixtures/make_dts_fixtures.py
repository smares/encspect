#!/usr/bin/env python3
"""Writes the hand-built DTS fixtures into tests/fixtures/dts, with the standard library only, so CI
regenerates them and fails on any difference.

The frames come from dts_model.py: every field written as ETSI TS 102 114 V1.6.1 lays it out, the
subframes silent (no subband has bits allocated), so decoders play silence and the fields are all
there is to check. The fixtures cover what encoders do not write: the four forms of the core stream,
XCh, X96 and XXCH in the core, extension substreams with lossless, low bit rate, extended bit rate,
96 kHz and extra channel assets, a substream without a core, and damage: a truncated and a cut
frame, wrong sizes, junk before, between and after frames, reserved and invalid values, a stream that
changes, bad CRCs and sizes in the extension substream, embedded tags, and MP4 files whose ddts box
disagrees with the frames.

Each <name>.expected.json manifest lists what the analyzer must report: the file's length and
format, every frame and gap (offset and length), the streams with their codec, rate, channels,
channel mode and layout, samples and whether the bitrate varies, fields by node path, exactly the
findings by code with a part of their message, the top-level regions where tags are embedded, and
what crosscheck_dts_fixtures.py checks with ffprobe, ffmpeg and libdca, with a reason for each
check it skips.
"""

import copy
import json
import pathlib
import random
import struct
import sys

import dts_coded
import dts_model as m
import mp4_boxes as mp4

OUT = pathlib.Path(__file__).resolve().parents[2] / "tests" / "fixtures" / "dts"

FIXTURES = {}

STEREO = ["front left", "front right"]
SURROUND_2_2 = ["front left", "front right", "back left", "back right"]
SURROUND_2_1 = ["front left", "front right", "back center"]
SURROUND_5_1 = ["front center", "front left", "front right", "back left", "back right", "LFE"]
# A back center makes the surround pair beside it the side pair.
SURROUND_6_0 = ["front center", "front left", "front right", "side left", "side right", "back center"]
SURROUND_5_1_WITH_REAR = ["front center", "front left", "front right", "side left", "side right", "back left", "back right", "LFE"]


def stream(codec, rate, layout, mode, samples, vbr=False, lost=0):
    return {"codec": codec, "sample_rate": rate, "channels": len(layout), "channel_mode": mode, "channel_layout": layout, "samples": samples, "is_vbr": vbr, **({"lost_samples": lost} if lost else {})}


# The lost samples of the fixtures whose generator call does not state them, by the stream's index: the units whose core, XCh or lossless frame cannot be read, each with
# the samples it declares.
LOST_SAMPLES = {
    "invalid-core-fields": {0: 2176},
    "reserved-values": {0: 2048},
    "subframe-invalid": {0: 1536},
    "subframe-invalid-joint-scale": {0: 512},
    "subframe-overrun": {0: 512},
    "subframe-partial": {0: 1536},
    "subframe-sync": {0: 512},
    "xch-begins-damaged": {1: 1024},
    "xch-lost-frame": {0: 1024},
    "xch-lost-start": {0: 2048},
    "xch-unreadable-four": {0: 4096},
    "xch-unreadable-middle": {0: 1024},
    "xch-unreadable-start": {0: 2048},
    "xll-coded/beside-xch-core-both-late": {0: 4096},
    "xll-coded/beside-xch-core-headers-late": {0: 2048},
    "xll-coded/beside-xch-core-residual-late": {0: 2048},
    "xll-coded/channel-order-invalid": {0: 512},
    "xll-coded/first-header-damaged": {0: 512},
    "xll-coded/first-header-damaged-96k-beside-core": {0: 1024},
    "xll-coded/first-header-damaged-beside-core": {0: 512},
    "xll-coded/first-header-damaged-residual-beside-core": {0: 512},
    "xll-coded/first-set-header-damaged": {0: 512},
    "xll-coded/headers-damaged-two-beside-core": {0: 1024},
    "xll-coded/mid-residual": {0: 1536},
    "xll-coded/mid-sample-count": {0: 3072},
    "xll-coded/mid-storage": {0: 1536},
    "xll-coded/reflection-index-invalid": {0: 512},
    "xll-coded/segment-overrun": {0: 512},
    "xll-coded/segment-short": {0: 512},
}


def fixture(name, extension, description, data, frames, streams, findings, fields=None, gaps=(), crosscheck=None, fmt="DTS", boxes=None, regions=None, golden_hides=None, zero_bytes=()):
    for index, lost in LOST_SAMPLES.get(name, {}).items():
        streams[index] = {**streams[index], "lost_samples": lost}
    FIXTURES[name + extension] = (data, {
        "description": description,
        "length": len(data),
        "format": fmt,
        "frames": frames,
        "gaps": [list(g) for g in gaps],
        **({"zero_bytes": [list(z) for z in zero_bytes]} if zero_bytes else {}),
        "streams": streams,
        "fields": fields or {},
        "findings": [list(f) for f in findings],
        "crosscheck": crosscheck or {},
        **({"boxes": boxes} if boxes else {}),
        **({"regions": regions} if regions else {}),
        **({"golden_hides": golden_hides} if golden_hides else {}),
    })


def core(form="16be", size=512, **options):
    return m.to_form(m.core_frame(size=size, **options), form)


def run(count, form="16be", size=512, **options):
    return [core(form, size, **options) for _ in range(count)]


def rows(parts, start=0):
    """The (offset, length) of each part laid one after another from start."""
    out = []
    at = start
    for part in parts:
        out.append([at, len(part)])
        at += len(part)
    return out


def junk(count, seed=11):
    # No byte of it starts a sync word.
    return bytes(0x80 | ((i * 37 + seed) % 97) for i in range(count))


def id3v1():
    return b"TAG" + b"Hand-built title".ljust(30, b"\0") + b"Hand-built artist".ljust(30, b"\0") + b"Album".ljust(30, b"\0") + b"2026" + b"Comment".ljust(28, b"\0") + b"\0\x01\x11"


def id3v2(*encoders):
    frame = b"TIT2" + (6).to_bytes(4, "big") + b"\0\0" + b"\0Title"
    for encoder in encoders:
        frame += b"TSSE" + (len(encoder) + 1).to_bytes(4, "big") + b"\0\0" + b"\0" + encoder.encode("latin-1")
    size = len(frame)
    return b"ID3\x03\0\0" + bytes([size >> 21 & 0x7F, size >> 14 & 0x7F, size >> 7 & 0x7F, size & 0x7F]) + frame


def ape_tag(*items):
    body = b"".join(struct.pack("<II", len(value), 0) + key.encode() + b"\0" + value.encode() for key, value in sorted(items, key=lambda kv: len(kv[0]) + len(kv[1])))
    size = len(body) + 32
    block = lambda flags: b"APETAGEX" + struct.pack("<IIII", 2000, size, len(items), flags) + bytes(8)
    return block(0xA0000000) + body + block(0x80000000)


INVALID_FIELDS_ERRORS = {"0": "Deficit samples are not supported", "512": "Unsupported number of PCM sample blocks (20)", "1024": "Subband sample buffer overflow",
                         "1536": "Invalid number of primary audio channels (3) for audio channel arrangement (2)", "2048": "Invalid subband activity count", "2560": None}


def cc(ffprobe=True, decode=True, libdca=True, skip=None, **extra):
    """A manifest's crosscheck: which tools check the fixture (see crosscheck_dts_fixtures.py), the reason for each check that is off."""
    result = {"ffprobe": ffprobe, "decode": decode, "libdca": libdca, **extra}
    if skip:
        result["skip"] = skip
    return result


JOINT_INTENSITY_LIBDCA = ("libdca 0.0.7 does not decode joint intensity coding: it prints 'Joint stereo coding not supported' and rejects every frame "
                          "(measured with Ubuntu's libdca 0.0.7); ffmpeg decodes the frames")
LOSSLESS_BITRATE = "ffmpeg's lossless decoder sets the bit rate to 0 so ffprobe lists none"


def cc_lossless(**extra):
    """The crosscheck of a lossless stream: ffprobe names its profile and rate from the decoded XLL frames, and lists no bit rate."""
    skip = {"ffprobe_bitrate": LOSSLESS_BITRATE, **extra.pop("skip", {})}
    return cc(ffprobe_bitrate=False, skip=skip, **extra)


CUT_NOTE = ("ffmpeg decodes the damaged frame without an error: the frame's silent subframes take a few dozen of its bytes, the rest is padding that no decoder reads, "
            "and a core frame without CRC words (CPF 0) has no other check of its own")
PROFILE_STUB = ("ffmpeg's decoder sets the profile itself when it has decoded a frame (as ffprobe shows), and DTS-HD Master Audio or DTS-HD High Resolution Audio only after it has decoded the "
                "extension, which the stub components do not allow")
XLL_STUB = "ffmpeg rejects the XLL stub, a common header followed by filler, for its missing channel set sub-header ('Invalid XLL sub-header checksum')"


def build():
    # The four forms of the core stream, the same six stereo frames.
    for form, name, size in (("16be", "core-16be", 512), ("16le", "core-16le", 512), ("14be", "core-14be", 504), ("14le", "core-14le", 504)):
        parts = run(6, form, size)
        data = b"".join(parts)
        wide = "14-bit words with 14 bits in each 16-bit word" if form.startswith("14") else "16-bit words"
        order = "big endian" if form.endswith("be") else "little endian"
        fixture(name, ".dts", f"Six stereo core frames of 512 samples at 48 kHz in {wide}, {order}.", data, rows(parts),
                [stream("DTS", 48000, STEREO, "2/0", 6 * 512)], [],
                crosscheck={"ffprobe": True, "decode": True, "libdca": True})

    # A 5.1 core frame with an LFE channel, dialogue normalization and the optional header fields.
    parts = run(6, "16be", 1024, amode=9, lff=1, dialnorm=7, dynf=1, timef=1, fixed=0, hdcd=1, aspf=1, nch=5, subs=[30] * 5, vqsub=[31] * 5,
                joinx=[0] * 5, thuff=[0] * 5, shuff=[6] * 5, bhuff=[5] * 5, sel=[[1, 3, 3, 3, 3, 7, 7, 7, 7, 7] for _ in range(5)])
    data = b"".join(parts)
    fixture("core-5-1", ".dts", "Six 3/2 core frames with an LFE channel, dialogue normalization 7, dynamic range coefficients, a time stamp and the HDCD flag.", data,
            rows(parts), [stream("DTS", 48000, SURROUND_5_1, "3/2", 6 * 512)], [],
            crosscheck={"ffprobe": True, "decode": True, "libdca": True})

    # The same frames with a dynamic range coefficient other than code 0: RANGE 104 is -32 dB + 0.25 dB x 105 = -5.75 dB (Annex D.4).
    parts = run(6, "16be", 1024, amode=9, lff=1, dialnorm=7, dynf=1, timef=1, fixed=0, hdcd=1, aspf=1, nch=5, subs=[30] * 5, vqsub=[31] * 5, range=104,
                joinx=[0] * 5, thuff=[0] * 5, shuff=[6] * 5, bhuff=[5] * 5, sel=[[1, 3, 3, 3, 3, 7, 7, 7, 7, 7] for _ in range(5)])
    data = b"".join(parts)
    fixture("core-5-1-range", ".dts", "Six 3/2 core frames with an LFE channel, dialogue normalization 7 and a dynamic range coefficient of code 104 (-5.75 dB) in every subframe.", data,
            rows(parts), [stream("DTS", 48000, SURROUND_5_1, "3/2", 6 * 512)], [],
            crosscheck={"ffprobe": True, "decode": True, "libdca": True})

    # Mono at 11.025 kHz, which has the smallest frames.
    parts = run(8, "16be", 256, amode=0, sfreq=6, nblks=7)
    data = b"".join(parts)
    fixture("core-mono-11k", ".dts", "Eight mono core frames of 256 samples at 11.025 kHz.", data, rows(parts),
            [stream("DTS", 11025, ["front center"], "1/0", 8 * 256)], [],
            crosscheck={"ffprobe": True, "decode": True, "libdca": True})

    # CPF set: the header, audio header and subframe CRC words are there.
    parts = run(4, "16be", 512, cpf=1)
    data = b"".join(parts)
    fixture("core-crc-words", ".dts", "Four stereo core frames with CPF set, so the header, audio header and subframe CRC words follow their fields.", data, rows(parts),
            [stream("DTS", 48000, STEREO, "2/0", 4 * 512)], [("dts.crc-present", "CPF is 1")],
            crosscheck={"ffprobe": True, "decode": True, "libdca": True})

    # Core extensions.
    p = m.defaults()
    xch_ext = m.xch(p=p)
    parts = [m.to_form(m.core_frame(size=1024, amode=9, nch=5, ext_id=0, ext=1, extensions=[xch_ext], subs=[30] * 5, vqsub=[31] * 5, joinx=[0] * 5, thuff=[0] * 5,
                                    shuff=[6] * 5, bhuff=[5] * 5, sel=[[1, 3, 3, 3, 3, 7, 7, 7, 7, 7] for _ in range(5)]), "16be") for _ in range(4)]
    data = b"".join(parts)
    fixture("xch", ".dts", "Four 3/2 core frames with an XCh extension for a back center channel (DTS-ES 6.1).", data, rows(parts),
            [stream("DTS-ES", 48000, SURROUND_6_0, "3/2", 4 * 512)], [],
            crosscheck=cc(libdca_channels=5))
    legacy = m.xch(p=p, legacy=True)
    parts = [m.core_frame(size=1024, amode=9, nch=5, ext_id=0, ext=1, extensions=[legacy], subs=[30] * 5, vqsub=[31] * 5, joinx=[0] * 5, thuff=[0] * 5,
                          shuff=[6] * 5, bhuff=[5] * 5, sel=[[1, 3, 3, 3, 3, 7, 7, 7, 7, 7] for _ in range(5)]) for _ in range(4)]
    data = b"".join(parts)
    fixture("xch-legacy-size", ".dts", "Four 3/2 core frames whose XCh size field gives the extension's size itself, not one less.", data, rows(parts),
            [stream("DTS-ES", 48000, SURROUND_6_0, "3/2", 4 * 512)], [("dts.extension-size-legacy", "not one less")],
            crosscheck=cc(libdca_channels=5))
    parts = [m.core_frame(size=1024, amode=9, nch=5, ext_id=2, ext=1, extensions=[m.x96(p=m.defaults(amode=9, nch=5))], subs=[30] * 5, vqsub=[31] * 5,
                          joinx=[0] * 5, thuff=[0] * 5, shuff=[6] * 5, bhuff=[5] * 5, sel=[[1, 3, 3, 3, 3, 7, 7, 7, 7, 7] for _ in range(5)], sfreq=13)
             for _ in range(4)]
    data = b"".join(parts)
    fixture("x96", ".dts", "Four 3/2 core frames with an X96 extension, which doubles the sampling frequency to 96 kHz.", data, rows(parts),
            [stream("DTS 96/24", 96000, SURROUND_5_1[:5], "3/2", 8 * 512)], [],
            fields={"DTS/Statistics/Extension Sample Rate": "96000 Hz"},
            crosscheck={"ffprobe": True, "decode": True, "libdca": True})
    parts = [m.core_frame(size=1024, amode=9, nch=5, ext_id=6, ext=1, extensions=[m.xxch(chsets=((2, 0x180),), core_mask=0x1F)], subs=[30] * 5,
                          vqsub=[31] * 5, joinx=[0] * 5, thuff=[0] * 5, shuff=[6] * 5, bhuff=[5] * 5, sel=[[1, 3, 3, 3, 3, 7, 7, 7, 7, 7] for _ in range(5)])
             for _ in range(4)]
    data = b"".join(parts)
    fixture("xxch", ".dts", "Four 3/2 core frames with an XXCH extension that adds a pair of rear channels (DTS-ES 7.1, XXCH).", data, rows(parts),
            [stream("DTS-ES", 48000, ["front center", "front left", "front right", "side left", "side right", "back left", "back right"], "3/2", 4 * 512)], [("dts.subframe-sync", "XXCH subframe 1")],
            crosscheck=cc(ffprobe=False, decode=False, decode_error="DSYNC check failed", libdca_channels=5, skip={"ffprobe": "ffmpeg's decoder rejects the XXCH stub, whose channel set data is filler ('DSYNC check failed'), so ffprobe gets 5 channels from the core and no profile of the extension", "decode": "The XXCH channel set data is filler, which ffmpeg rejects at its DSYNC check."}))
    return build_substreams()


def build_substreams():
    five_one = dict(channels=6, mask=0x0F)
    # Core with an extension substream: lossless, the core component inside.
    def unit(assets, **options):
        return m.core_frame(size=512) + m.exss([dict(a) for a in assets], **options)

    parts = [unit([dict(components=["core", "xll"], sizes={"core": 96, "xll": 64}, channels=2, mask=0x02)]) for _ in range(4)]
    data = b"".join(parts)
    fixture("exss-lossless", ".dts", "Four units of a stereo core frame and an extension substream whose asset has a core and a lossless (XLL) component.", data, rows(parts),
            [stream("DTS-HD Master Audio", 48000, STEREO, "2/0", 4 * 512, vbr=True)], [],
            crosscheck=cc_lossless())
    parts = [unit([dict(components=["xbr", "x96", "xxch"], channels=2, mask=0x02, component_options={"xxch": {"core_mask": 0x06}})]) for _ in range(4)]
    data = b"".join(parts)
    fixture("exss-high-resolution", ".dts", "Four units of a core frame and an extension substream with XBR, X96 and XXCH components.", data, rows(parts),
            [stream("DTS-HD High Resolution Audio", 48000, STEREO, "2/0", 4 * 512)], [("dts.subframe-invalid", "XBR subframe 1")],
            crosscheck=cc(ffprobe_profile=False, decode=False, decode_error="Invalid number of bits for XBR scale factor index", skip={"ffprobe_profile": PROFILE_STUB, "decode": "ffmpeg reads the XBR frame header and its CRC, then rejects the channel set data, which is filler ('Invalid number of bits for XBR scale factor index')"}))
    # ETSI TS 102 114 V1.3.1 (2011-08) has no revision 2 flag after the secondary decoder flag (V1.4.1 adds it), and encoders of that time filled the descriptor exactly:
    # the next bit is the header's bBcCorePresent, set here, which is not the flag.
    parts = [unit([dict(components=["xbr"], channels=7, mask=0x1F, v131=True)], bc_core=True) for _ in range(4)]
    data = b"".join(parts)
    fixture("exss-descriptor-v131", ".dts", "Four units of a stereo core frame and an extension substream with an XBR asset whose descriptor, as V1.3.1 of the specification lays it out, is 10 bytes "
            "that end after the secondary decoder flag: the revision 2 flag of V1.4.1 has no bit there, and the set bit that follows the descriptor is the header's bBcCorePresent.",
            data, rows(parts), [stream("DTS-HD High Resolution Audio", 48000, ["front center", "front left", "front right", "side left", "side right", "LFE", "back center"], "2/0", 4 * 512)], [("dts.subframe-invalid", "XBR subframe 1")],
            crosscheck=cc(ffprobe=False, decode=False, libdca=False, skip={"ffprobe": "ffprobe rejects the XBR channel set data, which is filler, and reports the stereo core's 2 channels",
                          "decode": "ffmpeg reads the XBR frame header and its CRC, then rejects the channel set data, which is filler",
                          "libdca": "libdca decodes the core alone, 2 channels"}))
    parts = [unit([dict(mode=2, channels=2, mask=0x02)]) for _ in range(4)]
    data = b"".join(parts)
    fixture("exss-lbr", ".dts", "Four units of a core frame and an extension substream with a low bit rate (LBR) asset.", data, rows(parts),
            [stream("DTS Express", 48000, STEREO, "2/0", 4 * 512)], [],
            crosscheck=cc(ffprobe_profile=False, skip={"ffprobe_profile": PROFILE_STUB}))
    parts = [m.exss([dict(mode=2, channels=2, mask=0x02)]) for _ in range(4)]
    data = b"".join(parts)
    fixture("exss-only", ".dts", "Four extension substreams alone, each with an LBR asset: no core frame.", data, rows(parts),
            [stream("DTS Express", 48000, STEREO, None, 4 * 512)], [],
            crosscheck=cc(ffprobe=False, decode=False, decode_error="No valid DCA sub-stream found", libdca=False, skip={"ffprobe": "ffmpeg's parser reads the sampling frequency and the profile (DTS Express) from the LBR header, but its decoder rejects the substream ('No valid DCA sub-stream found', dcadec.c), so ffprobe gets no channels", "decode": "ffmpeg rejects the LBR stub, whose component is a header followed by filler", "libdca": "libdca reads core frames only."}))
    build_substream_drc()
    build_component_cores()
    build_rev2_edges()
    return build_damage()


def build_substream_drc():
    """The extension substream's dynamic range codes (nuDRCCode and the revision 2 codes, 7.5.3.3 and 7.5.3.4), each a gain of -32 dB + 0.25 dB x (code + 1)."""
    lbr = dict(mode=2, channels=2, mask=0x02)
    # Without a core: codes 127, 107, 87, 147 and 127 are 0, -5, -10, +5 and 0 dB.
    parts = [m.exss([dict(lbr, drc=code)]) for code in (127, 107, 87, 147, 127)]
    fixture("exss-only-drc", ".dts", "Five extension substreams alone, each with an LBR asset whose dynamic range code changes from unit to unit (0, -5, -10, +5 and 0 dB): no core frame.",
            b"".join(parts), rows(parts), [stream("DTS Express", 48000, STEREO, None, 5 * 512)], [],
            fields={"DTS/Statistics/Frames with Dynamic Range Coefficients": "5 frames", "DTS/Frame[3]/Extension Substream/Asset Descriptor 1/Dynamic Range Code": "+5.00 dB"},
            crosscheck=cc(ffprobe=False, decode=False, decode_error="No valid DCA sub-stream found", libdca=False, skip={"ffprobe": "ffmpeg's parser reads the sampling frequency and the profile (DTS Express) from the LBR header, but its decoder rejects the substream ('No valid DCA sub-stream found', dcadec.c), so ffprobe gets no channels", "decode": "ffmpeg rejects the LBR stub, whose component is a header followed by filler", "libdca": "libdca reads core frames only."}))

    # A core frame whose RANGE is -5.75 dB and two assets (both active but in the last unit, where only the first is): the lowest of all of them is the frame's gain.
    def two(first, second, active=3):
        assets = [dict(components=["core", "xll"], sizes={"core": 96, "xll": 64}, channels=2, mask=0x02, index=0, **first), dict(lbr, index=1, **second)]
        return m.core_frame(size=512, dynf=1, range=104) + m.exss(assets, active=active)

    parts = [two(dict(drc=127), {}), two(dict(drc=83), dict(drc=107)), two(dict(drc=127), dict(drc=67)), two({}, {}), two(dict(drc=107), dict(drc=7), active=1)]
    fixture("exss-drc-two-assets", ".dts", "Five units of a core frame with a dynamic range coefficient of -5.75 dB and an extension substream of two assets with dynamic range codes; "
            "the last unit's audio presentation activates the first asset only, so the second's code of -30 dB does not count.", b"".join(parts), rows(parts),
            [stream("DTS-HD Master Audio", 48000, STEREO, "2/0", 5 * 512, vbr=True)], [],
            fields={"DTS/Statistics/Frames with Dynamic Range Coefficients": "5 frames", "DTS/Statistics/Audio Assets": "2 assets"},
            crosscheck=cc(ffprobe_profile=False, skip={"ffprobe_profile": PROFILE_STUB}))

    # Revision 2 codes, two per frame of 512 reference clock cycles, replace the asset's nuDRCCode; those of a version other than 1 are ignored.
    def revised(**asset):
        return m.core_frame(size=512) + m.exss([dict(components=["core", "xll"], sizes={"core": 96, "xll": 64}, channels=2, mask=0x02, **asset)])

    parts = [revised(drc=127, rev2=(1, [107, 87])), revised(drc=7, rev2=(1, [127, 147])), revised(drc=87, rev2=(2, [7, 7])), revised(drc=87), revised()]
    fixture("exss-drc-revision-2", ".dts", "Five units of a core frame and an extension substream whose asset has revision 2 dynamic range codes (lowest -10 and 0 dB), codes of a version "
            "other than 1, a dynamic range code alone (-10 dB) and none.", b"".join(parts), rows(parts),
            [stream("DTS-HD Master Audio", 48000, STEREO, "2/0", 5 * 512, vbr=True)], [],
            fields={"DTS/Statistics/Frames with Dynamic Range Coefficients": "4 frames", "DTS/Frame[0]/Extension Substream/Asset Descriptor 1/Dynamic Range Revision 2 Codes": "2 codes, lowest -10.00 dB"},
            crosscheck=cc_lossless())


    # The core's Rev2 auxiliary data chunk (5.8.3): its codes replace RANGE (-5.75 dB, or none in the last frame); a version other than 1 and a failing CRC-16.
    chunks = [m.rev2aux(drc=[107, 127], es=200), m.rev2aux(drc=[87, 67], dialnorm=4), m.rev2aux(drc=[7, 7], version=2), b"", m.rev2aux(dialnorm=4), m.rev2aux(drc=[7, 7], bad_crc=True)]
    parts = [m.core_frame(size=512, dynf=1, range=104, extensions=[chunk] if chunk else []) for chunk in chunks]
    parts.append(m.core_frame(size=512, extensions=[m.rev2aux(drc=[127, 127])]))
    fixture("core-rev2-aux", ".dts", "Seven core frames with Rev2 auxiliary data chunks: dynamic range codes that replace the core's -5.75 dB coefficient (lowest -5 and -15 dB), codes of a version "
            "other than 1, no chunk, a chunk with a dialogue normalization only, a chunk whose CRC-16 fails, and codes of 0 dB in a frame without coefficients.", b"".join(parts), rows(parts),
            [stream("DTS", 48000, STEREO, "2/0", 7 * 512)], [("dts.crc-mismatch", "Rev2 auxiliary data chunk's CRC-16")],
            fields={"DTS/Statistics/Frames with Dynamic Range Coefficients": "7 frames", "DTS/Statistics/Dialogue Normalization": "0 dB, -4 dB", "DTS/Frame[0]/Core Substream/Core Audio Data/Rev2 Auxiliary Data Chunk/Chunk CRC/Check": "verified"},
            crosscheck=cc())


    # Dynamic range codes before the sampling frequency is known: the first two substreams of a stream without a core have no static fields, so no duration.
    parts = [m.exss([dict(lbr, drc=code)], static=i >= 2) for i, code in enumerate((107, 87, 127, 67))]
    fixture("exss-drc-late-static", ".dts", "Four extension substreams alone, each with an LBR asset and a dynamic range code (-5, -10, 0 and -15 dB); the first two do not state the static fields, "
            "so their duration is not known.", b"".join(parts), rows(parts), [stream("DTS Express", 48000, STEREO, None, 2 * 512)], [],
            fields={"DTS/Statistics/Frames with Dynamic Range Coefficients": "4 frames"},
            crosscheck=cc(ffprobe=False, decode=False, decode_error="No valid DCA sub-stream found", libdca=False, skip={"ffprobe": "ffmpeg rejects the LBR stub", "decode": "ffmpeg rejects the LBR stub", "libdca": "libdca reads core frames only."}))

    # Substream index 1, two presentations that activate the first and the second of three assets: the third (-30 dB) is not active.
    assets = [dict(lbr, index=i, drc=code) for i, code in enumerate((107, 87, 7))]
    parts = [m.core_frame(size=512) + m.exss(assets, index=1, presentations=2, active=(1, 2)) for _ in range(3)]
    fixture("exss-drc-presentations", ".dts", "Three units of a core frame and an extension substream of index 1 with three LBR assets (dynamic range codes -5, -10 and -30 dB) and two audio "
            "presentations that activate the first and the second.", b"".join(parts), rows(parts), [stream("DTS Express", 48000, STEREO, "2/0", 3 * 512)], [],
            fields={"DTS/Statistics/Audio Assets": "3 assets"},
            crosscheck=cc(ffprobe_profile=False, skip={"ffprobe_profile": "ffmpeg names the core's profile (DTS): it decodes none of the substream's LBR stubs"}))


def build_rev2_edges():
    """A sync word of the Rev2 auxiliary data chunk that is audio data, a chunk without broadcast metadata and one whose fields run past its size."""
    clean = dict(size=1024, nblks=15, subs=[30, 30], vqsub=[0, 0], dynf=1, range=104)
    planted = bytearray(m.core_frame(**clean))
    planted[116:121] = bytes.fromhex("7004c07020")  # inside the vector quantization addresses, where every value is valid; size 17 fits, the CRC-16 fails
    parts = [m.core_frame(**clean), bytes(planted)]
    fixture("core-rev2-sync-in-audio", ".dts", "Two core frames, the second with the sync word of a Rev2 auxiliary data chunk and a size that fits inside its audio data: not a chunk.",
            b"".join(parts), rows(parts), [stream("DTS", 48000, STEREO, "2/0", 2 * 512)], [], fields={"DTS/Statistics/Failed Frame Checksums": "0 frames"}, crosscheck=cc())
    parts = [m.core_frame(size=512, dynf=1, range=104, extensions=[chunk]) for chunk in (m.rev2aux(), m.rev2aux(drc=[7, 7], short=5))]
    fixture("core-rev2-aux-edges", ".dts", "Two core frames with a Rev2 auxiliary data chunk of 3 bytes, too short for broadcast metadata, and one whose dynamic range codes run past its size.",
            b"".join(parts), rows(parts), [stream("DTS", 48000, STEREO, "2/0", 2 * 512)], [("dts.rev2-overrun", "run past its 5 bytes")],
            fields={}, crosscheck=cc())


def build_component_cores():
    """A core component in an extension substream and the XCh extension have audio headers of their own, which do not replace the core's channels and joint intensity."""
    def component(**options):
        frame = bytearray(m.core_frame(**options))
        frame[:4] = bytes.fromhex("02b09261")
        return bytes(frame)

    def with_component(inner, **outer):
        return m.core_frame(size=512, **outer) + m.exss([dict(components=["core"], sizes={"core": len(inner)}, raw={"core": inner}, channels=2, mask=0x02)])

    mono = component(size=512, amode=0, nch=1, subs=[30], vqsub=[31], joinx=[0], thuff=[0], shuff=[6], bhuff=[5], sel=[[1, 3, 3, 3, 3, 7, 7, 7, 7, 7]])
    parts = [with_component(mono, joinx=[0, 1]) for _ in range(3)]
    # A component cut inside its audio header.
    parts.append(with_component(mono[:16], joinx=[0, 1]))
    fixture("exss-core-component-mono", ".dts", "Four units of a stereo core frame with joint intensity coding and an extension substream whose core component is mono without it; "
            "the last unit's component is cut inside its header.", b"".join(parts), rows(parts), [stream("DTS", 48000, STEREO, "2/0", 4 * 512, lost=512, vbr=True)], [("dts.header-overrun", "core frame ends inside its header")],
            fields={}, crosscheck=cc())

    five = dict(size=1024, amode=9, nch=5, subs=[30] * 5, vqsub=[31] * 5, thuff=[0] * 5, shuff=[6] * 5, bhuff=[5] * 5, sel=[[1, 3, 3, 3, 3, 7, 7, 7, 7, 7] for _ in range(5)])
    parts = [m.core_frame(ext_id=0, ext=1, extensions=[m.xch(p=m.defaults())], joinx=[0, 0, 0, 1, 2], **five) for _ in range(4)]
    fixture("core-joint-xch", ".dts", "Four 3/2 core frames with joint intensity coding and the XCh extension, whose own audio header has none.", b"".join(parts), rows(parts),
            [stream("DTS-ES", 48000, ["front center", "front left", "front right", "side left", "side right", "back center"], "3/2", 4 * 512)], [], fields={}, crosscheck=cc(libdca=False, skip={"libdca": "libdca 0.0.7 reads the core's 5 channels without the XCh channel"}))


    # XCh's JOINX counts the frame's channels, so the extension channel, the sixth, can name any of the five primary ones.
    # A cut frame whose header, which is whole, says that no extension follows: a change from the frames with XCh, as any such frame is.
    with_xch = m.core_frame(ext_id=0, ext=1, extensions=[m.xch(p=m.defaults())], **five)
    plain = m.core_frame(**five)
    fixture("truncated-unit-plain", ".dts", "Three 3/2 core frames with the XCh extension, then 700 bytes of a frame whose header says that no extension follows: it starts another stream.",
            with_xch * 3 + plain[:700], rows([with_xch] * 3 + [plain[:700]]),
            [stream("DTS-ES", 48000, ["front center", "front left", "front right", "side left", "side right", "back center"], "3/2", 3 * 512),
             stream("DTS", 48000, ["front center", "front left", "front right", "back left", "back right"], "3/2", 512, lost=512)],
            [("dts.frame-truncated", "has 700 bytes"), ("dts.stream-changed", "DTS")],
            crosscheck={"ffprobe": False, "decode": False, "libdca": False,
                        "skip": {"ffprobe": "ffmpeg drops the truncated frame.", "decode": "ffmpeg drops the truncated frame.", "libdca": "libdca's tool reads whole frames only."}})

    for name, source, description, findings in (
            ("core-xch-joint", 4, "Four 3/2 core frames with the XCh extension, whose channel copies channel 4, the left surround, by joint intensity coding, as a real 6.1 stream does: "
             "the source comes before the extension channel, which is the sixth.", []),
            ("core-xch-joint-self", 6, "Four 3/2 core frames with the XCh extension, whose channel names itself, the sixth, as its joint intensity source.",
             [("dts.joint-source", "channel 6 copies channel 6")])):
        parts = [m.core_frame(ext_id=0, ext=1, extensions=[m.xch(p=m.defaults(), joinx=source)], **five) for _ in range(4)]
        category = "Intensity stereo" if source == 4 else "Left/right stereo"
        fixture(name, ".dts", description, b"".join(parts), rows(parts),
                [stream("DTS-ES", 48000, ["front center", "front left", "front right", "side left", "side right", "back center"], "3/2", 4 * 512)], findings,
                fields={"DTS/Statistics/Stereo Coding/" + category: "4 frames (100.0%)"}, crosscheck=cc(libdca=False, skip={"libdca": "libdca 0.0.7 reads the core's 5 channels without the XCh channel"}))


def build_damage():
    frame = core()
    cut_note = "ffmpeg's parser keeps the damaged bytes in the packets around them."
    same = [[0, 512], [512, 512], [1024, 512], [1536, 512], [2048, 512], [2560, 512]]

    # A truncated last frame.
    data = frame * 5 + frame[:300]
    fixture("truncated", ".dts", "Six stereo core frames, the last cut after 300 bytes.", data, same[:5] + [[2560, 300]],
            [stream("DTS", 48000, STEREO, "2/0", 6 * 512, lost=512)], [("dts.frame-truncated", "has 300 bytes")],
            crosscheck={"ffprobe": False, "decode": False, "libdca": False,
                        "skip": {"ffprobe": "ffmpeg drops the truncated frame.", "decode": "ffmpeg drops the truncated frame.", "libdca": "libdca's tool reads whole frames only."}})

    # A last unit cut inside its core frame: its extension substream is lost with the rest, which is no change of stream.
    with_substream = frame + m.exss([dict(components=["xbr"], channels=2, mask=0x02)])
    data = with_substream * 3 + frame[:300]
    fixture("truncated-unit", ".dts", "Three stereo core frames, each with an extension substream (an XBR asset), then a fourth cut after 300 bytes of its core frame: "
            "the cut frame belongs to the stream, although its substream is lost with the cut.", data, rows([with_substream] * 3 + [frame[:300]]),
            [stream("DTS-HD High Resolution Audio", 48000, STEREO, "2/0", 4 * 512, lost=512)], [("dts.frame-truncated", "has 300 bytes"), ("dts.subframe-invalid", "XBR subframe 1")],
            crosscheck={"ffprobe": False, "decode": False, "libdca": False,
                        "skip": {"ffprobe": "ffmpeg drops the truncated frame.", "decode": "ffmpeg drops the truncated frame.", "libdca": "libdca's tool reads whole frames only."}})

    # A last unit that is cut and holds more than the frames before it (here an extension substream) is a change of stream as any other is.
    data = frame * 3 + with_substream[:-8]
    fixture("truncated-unit-gains", ".dts", "Three stereo core frames, then a unit of a core frame and an extension substream (an XBR asset) whose last 8 bytes are cut off: the cut "
            "unit holds a substream that the frames before it lack, so it starts another stream.", data, rows([frame] * 3 + [with_substream[:-8]]),
            [stream("DTS", 48000, STEREO, "2/0", 3 * 512), stream("DTS-HD High Resolution Audio", 48000, STEREO, "2/0", 512, lost=512)],
            [("dts.frame-truncated", "fewer than its header says"), ("dts.stream-changed", "with an extension substream")],
            crosscheck={"ffprobe": False, "decode": False, "libdca": False,
                        "skip": {"ffprobe": "ffmpeg drops the truncated frame.", "decode": "ffmpeg drops the truncated frame.", "libdca": "libdca's tool reads whole frames only."}})

    # A last unit cut inside its substream's header, where no CRC-16 can say that a substream starts there: still the stream's last unit, cut.
    data = with_substream * 3 + with_substream[:len(frame) + 12]
    fixture("truncated-substream-header", ".dts", "Three stereo core frames, each with an extension substream (an XBR asset), then a fourth core frame and the first 12 bytes of its "
            "substream: the data ends inside the substream's header, and the cut unit belongs to the stream.", data, rows([with_substream] * 3 + [with_substream[:len(frame) + 12]]),
            [stream("DTS-HD High Resolution Audio", 48000, STEREO, "2/0", 4 * 512, lost=512)], [("dts.frame-truncated", "inside the extension substream"), ("dts.subframe-invalid", "XBR subframe 1")],
            crosscheck={"ffprobe": False, "decode": False, "libdca": False,
                        "skip": {"ffprobe": "ffmpeg drops the truncated unit's substream.", "decode": "ffmpeg drops the truncated unit's substream.", "libdca": "libdca's tool reads whole frames only."}})

    # Junk before, between and after frames.
    junk_bytes = junk(100)
    data = junk_bytes[:30] + frame * 3 + junk_bytes[:50] + frame * 3 + junk_bytes[:20]
    parts = [[30 + i * 512, 512] for i in range(3)] + [[30 + 1536 + 50 + i * 512, 512] for i in range(3)]
    fixture("junk-around", ".dts", "30 bytes of junk, three frames, 50 bytes of junk, three frames, 20 bytes of junk.", data, parts,
            [stream("DTS", 48000, STEREO, "2/0", 6 * 512)],
            [("dts.leading-junk", "30 bytes before the first frame"), ("dts.sync-lost", "Sync is lost for 50 bytes"), ("dts.trailing-data", "20 bytes after")],
            gaps=[(0, 30), (30 + 1536, 50), (len(data) - 20, 20)],
            crosscheck={"ffprobe": False, "decode": True, "libdca": True, "skip": {"ffprobe": "ffmpeg's parser counts the junk into the packets around it."}})

    # Zero bytes between frames: up to two do not break the chain (the lead, 2026-12-15), three or more are junk, and a run between two streams is a gap.
    def laid(pieces):
        """The data of frames and runs of zero bytes laid one after another: the frames' and the zero runs' (offset, length)."""
        data, frame_rows, zeros = b"", [], []
        for piece in pieces:
            if isinstance(piece, int):
                zeros.append([len(data), piece])
                data += bytes(piece)
            else:
                frame_rows.append([len(data), len(piece)])
                data += piece
        return data, frame_rows, zeros

    zero_note = "ffmpeg's parser counts the zero bytes into the packets around them."
    zero_cross = cc(ffprobe=False, decode=True, libdca=True, skip={"ffprobe": zero_note})
    data, parts, zeros = laid([p for i in range(8) for p in ((frame, 1) if i < 7 else (frame,))])
    fixture("zero-bytes-after-every-frame", ".dts", "Eight stereo core frames, each but the last followed by one zero byte. Up to two zero bytes between frames do not break the chain: "
            "the frames are one stream and the zero bytes are reported, not lost sync (decided by the lead, 2026-12-15).", data, parts,
            [stream("DTS", 48000, STEREO, "2/0", 8 * 512)], [("dts.zero-bytes-between-frames", "7 places")], zero_bytes=zeros, crosscheck=zero_cross)
    data, parts, zeros = laid([p for i in range(12) for p in ((frame, i % 3) if i < 11 else (frame,)) if p != 0])
    fixture("zero-bytes-between-frames", ".dts", "Twelve stereo core frames, with none, one or two zero bytes after each in turn: one stream, with the zero bytes reported and no gap "
            "in the decoded output.", data, parts, [stream("DTS", 48000, STEREO, "2/0", 12 * 512)], [("dts.zero-bytes-between-frames", "7 places")],
            zero_bytes=zeros, crosscheck=zero_cross)
    data, parts, zeros = laid([frame] * 4 + [3] + [frame] * 4 + [4] + [frame] * 4)
    fixture("zero-bytes-between-chains", ".dts", "Twelve stereo core frames in three groups of four that follow each other directly, with three zero bytes between the first two groups "
            "and four between the last two. More than two zero bytes are junk like any other bytes: each run is a gap of lost sync, found again at the next chain.", data, parts,
            [stream("DTS", 48000, STEREO, "2/0", 12 * 512)],
            [("dts.sync-lost", "Sync is lost for 3 bytes"), ("dts.sync-lost", "Sync is lost for 4 bytes")], gaps=[tuple(z) for z in zeros], crosscheck=zero_cross)
    other = core("16be", 512, sfreq=8)
    data, parts, zeros = laid([frame] * 5 + [1] + [other] * 5)
    fixture("zero-bytes-before-stream-change", ".dts", "Five stereo core frames at 48000 Hz, one zero byte, then five at 44100 Hz. Zero bytes between frames of one stream do not break "
            "it, but these lie between two streams: they are a gap, not a place inside a stream.", data, parts,
            [stream("DTS", 48000, STEREO, "2/0", 5 * 512), stream("DTS", 44100, STEREO, "2/0", 5 * 512)],
            [("dts.sync-lost", "Sync is lost for 1 byte"), ("dts.stream-changed", "44100 Hz")], gaps=[tuple(z) for z in zeros],
            crosscheck=cc(ffprobe=False, decode=False, libdca=True, skip={"ffprobe": "ffprobe reports the first stream's parameters only.",
                                                                       "decode": "ffmpeg's decoder takes the first frame's sample rate and drops the frames that differ."}))
    # A core frame and its extension substream are one unit: a zero byte between them leaves the substream without its core, so it is a gap, as a run between two streams is.
    def pair(**asset):
        return m.core_frame(size=512), m.exss([dict(asset)])

    plain = b"".join(pair(mode=2, channels=2, mask=0x02))
    core_only, substream = pair(mode=2, channels=2, mask=0x02)
    data, parts, zeros = laid([plain, plain, plain, core_only, 1, substream, plain, plain, plain])
    fixture("zero-bytes-before-extension-substream", ".dts", "Three units of a stereo core frame and an extension substream, a fourth whose core frame and substream have one zero byte between them, "
            "then three more units. A zero byte inside a unit is a gap, not a place inside a stream: the core frame and the substream are then two units of two streams, not one.", data, parts,
            [stream("DTS Express", 48000, STEREO, "2/0", 3 * 512), stream("DTS", 48000, STEREO, "2/0", 512), stream("DTS Express", 48000, STEREO, None, 512),
             stream("DTS Express", 48000, STEREO, "2/0", 3 * 512)],
            [("dts.sync-lost", "Sync is lost for 1 byte"), ("dts.stream-changed", "3 times")], gaps=[tuple(z) for z in zeros],
            crosscheck=cc(ffprobe=False, decode=False, libdca=False, skip={"ffprobe": "ffprobe reports the first stream's parameters only.", "decode": "ffmpeg decodes the core frames only (3,584 samples, 7 frames), where the analyzer has four streams.",
                                                                          "libdca": "libdca decodes the core frames only."}))
    # The extension flag is part of the stream's configuration: a core frame with an XCh extension and one without are two streams, whatever lies between them.
    kw = dict(size=1024, amode=9, nch=5, subs=[30] * 5, vqsub=[31] * 5, joinx=[0] * 5, thuff=[0] * 5, shuff=[6] * 5, bhuff=[5] * 5, sel=[[1, 3, 3, 3, 3, 7, 7, 7, 7, 7] for _ in range(5)])
    with_xch = m.to_form(m.core_frame(ext_id=0, ext=1, extensions=[m.xch(p=m.defaults())], **kw), "16be")
    without_xch = m.to_form(m.core_frame(**kw), "16be")
    data, parts, zeros = laid([with_xch] * 4 + [1] + [without_xch] * 4)
    fixture("zero-bytes-before-extension-change", ".dts", "Four 3/2 core frames with an XCh extension, one zero byte, then four 3/2 core frames without it. The frames on both sides are not one stream, so "
            "the zero byte is a gap, not a place inside a stream: the report splits streams on the extension too.", data, parts,
            [stream("DTS-ES", 48000, SURROUND_6_0, "3/2", 4 * 512), stream("DTS", 48000, SURROUND_5_1[:5], "3/2", 4 * 512)],
            [("dts.sync-lost", "Sync is lost for 1 byte"), ("dts.stream-changed", "XCh")], gaps=[tuple(z) for z in zeros],
            crosscheck=cc(ffprobe=False, decode=False, libdca=False, skip={"ffprobe": "ffprobe reports the first stream's parameters only.",
                                                                          "decode": "ffmpeg decodes the XCh stub's frames, where the analyzer has two streams.", "libdca": "the file has two streams."}))
    # The null bytes of 7.5.1 belong to the unit, whatever follows them: one or two zero bytes after them are the run between two frames.
    padded = m.core_frame(size=1001) + bytes(3)
    data, parts, zeros = laid([padded, 1, padded, 2, padded, 1, padded])
    fixture("zero-bytes-after-padding", ".dts", "Four stereo core frames of 1,001 bytes, each followed by the three null bytes that align the next sync word to 32 bits (7.5.1), and "
            "between them one, two and one zero bytes more: the null bytes belong to the frames, the zero bytes are reported as between them.", data, parts,
            [stream("DTS", 48000, STEREO, "2/0", 4 * 512)], [("dts.zero-bytes-between-frames", "3 places")], zero_bytes=zeros, crosscheck=zero_cross)

    # Frames of 1,000 bytes kept 1,024 bytes apart by zero bytes, as files with frames at a constant distance are.
    short = core(size=1000)
    data = (short + bytes(24)) * 6
    parts = [[i * 1024, 1000] for i in range(6)]
    zeros = [[i * 1024 + 1000, 24] for i in range(6)]
    fixture("frames-zero-padded", ".dts", "Six stereo core frames of 1,000 bytes, each followed by 24 zero bytes up to the next frame's place, 1,024 bytes after its own, the last one too: "
            "the zero bytes pad the frames and the frames are one stream.", data, parts, [stream("DTS", 48000, STEREO, "2/0", 6 * 512)], [("dts.frame-padding", "to 1,024 bytes")],
            zero_bytes=zeros, crosscheck=zero_cross)

    # A frame whose second half is missing: the next frame's sync word starts inside it.
    data = frame * 2 + frame[:300] + frame * 3
    parts = [[0, 512], [512, 512], [1024, 300], [1324, 512], [1836, 512], [2348, 512]]
    fixture("cut-frame", ".dts", "Six stereo core frames, the third cut to its first 300 bytes.", data, parts, [stream("DTS", 48000, STEREO, "2/0", 6 * 512, lost=512)],
            [("dts.frame-damaged", "cut short by the next frame's sync word")],
            crosscheck=cc(ffprobe=False, libdca=False, decode_note=CUT_NOTE, skip={"ffprobe": cut_note, "libdca": "libdca's tool reads frames by their sizes, so it does not resync after the cut frame, and the next frame's bytes are the cut frame's missing ones."}))

    # FSIZE too small for the frame to be one: the header is invalid and the bytes are a gap.
    bad = m.core_frame(size=512, fsize=60)
    data = frame * 3 + bad + frame * 2
    parts = [[0, 512], [512, 512], [1024, 512], [2048, 512], [2560, 512]]
    fixture("bad-fsize", ".dts", "Six stereo core frames, the fourth with FSIZE 60, which no frame can have (a frame has at least 96 bytes).", data, parts,
            [stream("DTS", 48000, STEREO, "2/0", 5 * 512)],
            [("dts.header-invalid", "FSIZE is 60"), ("dts.sync-lost", "Sync is lost for 512 bytes")], gaps=[(1536, 512)],
            crosscheck=cc(ffprobe=False, libdca=False, decode=False, decode_errors={"1536": [512, "Invalid core frame size"]}, skip={"decode": "ffmpeg rejects the frame whose FSIZE is 60 ('Invalid core frame size')", "ffprobe": cut_note, "libdca": "libdca's tool stops at a frame size it rejects (frame sizes under 96 bytes)."}))

    # FSIZE too large: the frame would run over the next one, which starts a chain inside it.
    long_frame = m.core_frame(size=512, fsize=767)
    data = frame * 3 + long_frame + frame * 2
    fixture("fsize-too-large", ".dts", "Six stereo core frames, the fourth with an FSIZE that reaches 256 bytes into the fifth.", data, same,
            [stream("DTS", 48000, STEREO, "2/0", 6 * 512, lost=512)], [("dts.frame-damaged", "cut short by the next frame's sync word"), ("dts.rate-exceeded", "768 bytes")],
            crosscheck=cc(ffprobe=False, libdca=False, decode_note=CUT_NOTE, skip={"ffprobe": cut_note, "libdca": "libdca's tool reads frames by their sizes, so the frame with the large FSIZE swallows the next one."}))

    # Reserved and invalid values in the frame header and the audio header.
    parts = run(4, "16be", 512, fixed=1, lff=3, pcmr=7, shuff=[7, 7], bhuff=[7, 7], aspf=1)
    data = b"".join(parts)
    fixture("reserved-values", ".dts", "Four stereo core frames with FixedBit set, LFF 3, PCMR 7 and SHUFF and BHUFF 7.", data, rows(parts),
            [stream("DTS", 48000, STEREO, "2/0", 4 * 512)], [("dts.reserved-value", "reserves"), ("dts.subframe-invalid", "LFF 3 is reserved")],
            crosscheck=cc(ffprobe=False, decode=False, decode_error="Reserved bit set", libdca=False, skip={"ffprobe": "ffmpeg's decoder rejects the frames ('Reserved bit set': FixedBit), so ffprobe gets no sampling frequency or channels", "decode": "ffmpeg rejects the set FixedBit, the first invalid field it reads (dca.c, ff_dca_parse_core_frame_header)", "libdca": "libdca stops at the invalid tables."}))
    parts = run(4, "16be", 512, amode=20, nch=2)
    data = b"".join(parts)
    fixture("user-defined-arrangement", ".dts", "Four core frames with AMODE 20, a user defined channel arrangement of two channels.", data, rows(parts),
            [stream("DTS", 48000, ["discrete", "discrete"], "user defined", 4 * 512)], [("dts.user-defined-arrangement", "AMODE 20")],
            crosscheck=cc(ffprobe=False, decode=False, decode_error="Unsupported audio channel arrangement (20)", libdca=False, skip={"ffprobe": "ffmpeg's decoder rejects the arrangement, so ffprobe gets no sampling frequency or channels", "decode": "ffmpeg supports the arrangements up to 15 only (dca.c, DCA_AMODE_COUNT)", "libdca": "libdca does not decode user defined arrangements (its flags stop at DCA_CHANNEL_MAX)."}))
    parts = run(4, "16be", 512, rate=30)
    data = b"".join(parts)
    fixture("rate-code", ".dts", "Four stereo core frames with RATE 30 (variable), which Table 5-7 does not list.", data, rows(parts),
            [stream("DTS", 48000, STEREO, "2/0", 4 * 512, vbr=True)], [("dts.rate-code", "RATE is not one of the codes")],
            crosscheck={"ffprobe": True, "decode": True, "libdca": True})
    parts = run(4, "16be", 512, vernum=9, rate=0)
    data = b"".join(parts)
    fixture("revision-and-rate", ".dts", "Four stereo core frames with VERNUM 9 and a targeted rate of 32 kbit/s, far below what the frames use.", data, rows(parts),
            [stream("DTS", 48000, STEREO, "2/0", 4 * 512)], [("dts.revision-incompatible", "revision incompatible"), ("dts.rate-exceeded", "512 bytes")],
            crosscheck={"ffprobe": True, "decode": True, "libdca": True})

    # A stream that changes its configuration: stereo at 48 kHz, then 5.1 at 44.1 kHz.
    first = run(3, "16be", 512)
    second = run(3, "16be", 1024, amode=9, lff=1, sfreq=8, nch=5, subs=[30] * 5, vqsub=[31] * 5, joinx=[0] * 5, thuff=[0] * 5, shuff=[6] * 5, bhuff=[5] * 5,
                 sel=[[1, 3, 3, 3, 3, 7, 7, 7, 7, 7] for _ in range(5)])
    data = b"".join(first + second)
    fixture("stream-changed", ".dts", "Three stereo core frames at 48 kHz, then three 3/2 frames with an LFE channel at 44.1 kHz.", data, rows(first + second),
            [stream("DTS", 48000, STEREO, "2/0", 3 * 512), stream("DTS", 44100, SURROUND_5_1, "3/2", 3 * 512)], [("dts.stream-changed", "The stream changes at 0x600")],
            crosscheck=cc(ffprobe=False, skip={"ffprobe": "ffprobe reports the first stream only and its packets continue across the change."}))

    # A stream that changes at every frame: 64 streams of one frame, and the 2 frames after them in no stream.
    parts = [core("16be", 512, amode=0) if i % 2 else core("16be", 512) for i in range(66)]
    data = b"".join(parts)
    fixture("streams-limited", ".dts", "Sixty-six core frames that alternate between stereo and mono at 48 kHz: 64 streams of one frame, the last 2 frames in no stream.", data, rows(parts),
            [stream("DTS", 48000, ["front center"] if i % 2 else STEREO, "1/0" if i % 2 else "2/0", 512) for i in range(64)],
            [("dts.stream-changed", "The stream changes 65 times"), ("dts.streams-limited", "2 units are in no stream")],
            crosscheck=cc(ffprobe=False, libdca_streams_end=64 * 512, skip={"ffprobe": "ffprobe reports the first stream only and its packets continue across the changes."}),
            golden_hides=["frames"])

    # Tags around the stream.
    parts = run(5)
    body = b"".join(parts)
    tag2 = id3v2("dtsenc 1.0")
    ape = ape_tag(("Title", "Hand-built"), ("Encoder", "Hand-built"))
    data = tag2 + body + ape + id3v1()
    fixture("tags", ".dts", "An ID3v2 tag whose TSSE frame names the encoder, five stereo core frames, an APEv2 tag whose Encoder item names the writer and an ID3v1 tag.", data, rows(parts, len(tag2)),
            [stream("DTS", 48000, STEREO, "2/0", 5 * 512)], [],
            fields={"DTS/Encoder": "dtsenc 1.0", "DTS/Writer": "Hand-built"},
            regions=[["ID3v2", 0, len(tag2)], ["DTS", len(tag2), len(body)], ["APE", len(tag2) + len(body), len(ape)], ["ID3v1", len(data) - 128, 128]],
            crosscheck=cc(libdca=False, ffprobe_packets=[[47 + 512 * i, 512] for i in range(4)] + [[47 + 4 * 512, 754]],
                          ffprobe_packets_reason="ffmpeg's last packet takes the APEv2 and ID3v1 tags that end the file into it",
                          skip={"libdca": "libdca's tool does not skip tags."}))

    # Claims of one role that name different software are a finding; a TSSE frame that is ffmpeg's muxer version names the writer.
    tag3 = id3v2("dtsenc 1.0", "other 2.0", "Lavf60.16.100")
    ape3 = ape_tag(("Title", "Hand-built"), ("Encoder", "LAME 3.100"))
    data = tag3 + body + ape3
    ape = ape3
    fixture("tags-claims-differ", ".dts", "An ID3v2 tag with three TSSE frames, five stereo core frames and an APEv2 tag. Two TSSE frames name different encoders, "
            "the third is ffmpeg's muxer version and names the writer, and the APEv2 Encoder item names LAME, which writes MPEG audio and not DTS, as the writer.", data, rows(parts, len(tag3)),
            [stream("DTS", 48000, STEREO, "2/0", 5 * 512)], [("id3v2.frame-duplicate", "3 TSSE frames"), ("dts.encoder-claim", "other 2.0"), ("dts.writer-claim-differs", "APEv2 Encoder item"), ("dts.writer-other-format", "which writes MPEG audio, not DTS")],
            fields={"DTS/Encoder": "dtsenc 1.0", "DTS/Writer": "FFmpeg (Lavf60.16.100)"},
            regions=[["ID3v2", 0, len(tag3)], ["DTS", len(tag3), len(body)], ["APE", len(tag3) + len(body), len(ape)]],
            crosscheck=cc(libdca=False, ffprobe_packets=[[len(tag3) + 512 * i, 512] for i in range(4)] + [[len(tag3) + 4 * 512, 512 + len(ape)]],
                          ffprobe_packets_reason="ffmpeg's last packet takes the APEv2 tag that ends the file into it",
                          skip={"libdca": "libdca's tool does not skip tags."}))
    return build_invalid_fields()


def channels(n, **options):
    """Options for a frame that codes n channels whatever its arrangement says."""
    return dict(nch=n, subs=[30] * n, vqsub=[31] * n, joinx=[0] * n, thuff=[0] * n, shuff=[6] * n, bhuff=[5] * n,
                sel=[[1, 3, 3, 3, 3, 7, 7, 7, 7, 7] for _ in range(n)], **options)


def build_stereo_coding():
    """Stereo coding of the core's frames (Tables 5-18 and 5-19, 5-4 and 5.4.3): which flags count in which arrangement."""
    def coded(name, description, amode, frames, counts, layout, mode, crosscheck=None, **fixed):
        parts = [core(amode=amode, **fixed, **options) for options in frames]
        total = len(parts)
        fields = {"DTS/Statistics/Stereo Coding": f"{total} frames"}
        for category, count in counts.items():
            fields[f"DTS/Statistics/Stereo Coding/{category}"] = f"{count} {'frame' if count == 1 else 'frames'} ({round(count * 1000 / total) / 10:.1f}%)"
        fixture(name, ".dts", description, b"".join(parts), rows(parts), [stream("DTS", 48000, layout, mode, total * 512)], [], fields=fields,
                crosscheck=crosscheck or {"ffprobe": True, "decode": True, "libdca": True})

    two = lambda **o: {"joinx": [0, 0], **o}
    coded("stereo-coding-front", "Four stereo core frames: plain, with SUMF, with a joint intensity source (channel 2 copies channel 1), and with both.", 2, [two(), two(sumf=1), two(joinx=[0, 1]), two(sumf=1, joinx=[0, 1])],
          {"Left/right stereo": 1, "Mid/side stereo": 1, "Intensity stereo": 1, "Mid/side and intensity stereo": 1}, STEREO, "2/0")
    coded("stereo-coding-sum-difference", "Three 2/0 sum/difference core frames (AMODE 3), which are mid/side whatever SUMF says, one of them with SUMF set.", 3, [{}, {}, {"sumf": 1}], {"Mid/side stereo": 3}, STEREO, "2/0 sum/difference")
    coded("stereo-coding-left-total", "Two left total and right total core frames (AMODE 4), one with SUMF set, which counts since the arrangement has front left and right channels.", 4, [{}, {"sumf": 1}], {"Left/right stereo": 1, "Mid/side stereo": 1}, STEREO, "2/0 left total, right total")
    coded("stereo-coding-dual-mono", "Two dual mono core frames (AMODE 1), one with SUMF and SUMS set, which count for nothing: the channels are two mono signals.", 1, [{}, {"sumf": 1, "sums": 1}], {"Left/right stereo": 2}, ["discrete", "discrete"], "1+1",
          crosscheck={"ffprobe": True, "decode": True, "libdca": True, "ffprobe_layout": "stereo",
                      "skip": {"ffprobe layout": "ffprobe gives this AMODE 1 stream the layout stereo (measured in CI); Table 5-4 gives 1+1 no speaker positions, and the analyzer reports two unpositioned channels"}})
    coded("stereo-coding-surround", "Four 2/2 core frames: plain, with SUMS, with SUMF, and with a joint intensity source (channel 4 copies channel 1).", 8, [{}, {"sums": 1}, {"sumf": 1}, {"joinx": [0, 0, 0, 1]}], {"Left/right stereo": 1, "Mid/side stereo": 2, "Intensity stereo": 1}, SURROUND_2_2, "2/2")
    coded("stereo-coding-single-surround", "Two 2/1 core frames, one with SUMS set, which counts for nothing without a surround pair, and one with SUMF.", 6, [{"sums": 1}, {"sumf": 1}], {"Left/right stereo": 1, "Mid/side stereo": 1}, SURROUND_2_1, "2/1")


def joint_frame(joinx, subs, join=(), shuff=4, predicted=(), seed=0, hflag=1):
    """A 2/0 core frame of one subframe of two subsubframes with values: subbands 2, 10 and 20 of both channels carry samples (16-level quantizer of ABITS 13), below a channel's
    SUBS, and a channel that JOINX names a source for copies the subbands above with the joint scale factor indexes join. predicted lists (channel, subband) with PMODE set."""
    rng = random.Random(seed)
    channels = []
    for ch in range(2):
        row = {name: [0] * 32 for name in ("abits", "tmode", "scale0", "scale1", "pmode", "pvq", "join", "vq")}
        row["samples"] = [[0] * 16 for _ in range(32)]
        row["join_shuff"] = shuff
        for n in (2, 10, 20):
            if n < subs[ch]:
                row["abits"][n], row["scale0"][n] = 13, 65
                row["samples"][n] = [rng.randrange(-40, 41) for _ in range(16)]
        if joinx[ch]:
            for n in range(subs[ch], subs[joinx[ch] - 1]):
                row["join"][n] = join[n % len(join)]
        channels.append(row)
    for ch, n in predicted:
        channels[ch]["pmode"][n], channels[ch]["pvq"][n] = 1, 100
    return m.values_frame(dict(amode=2, lff=0, filts=0, hflag=hflag, rate=None, subs=subs, vqsub=subs, joinx=joinx, subframes=[dict(ssc=2, channels=channels)]), size=512)


def build_joint(probe_cc):
    """Joint intensity coding where the reading of it decides the samples (5.5.1, C.3.4): the linear codes, a source after the channel and the history of a copied subband."""
    def add(name, description, parts, findings, crosscheck):
        fixture(name, ".dts", description, b"".join(parts), rows(parts), [stream("DTS", 48000, STEREO, "2/0", len(parts) * 512)], findings, crosscheck=crosscheck)

    add("subframes-joint-linear", "Six stereo core frames in which channel 2 copies the subbands above 7 of channel 1 with joint scale factors in the linear codes: JOIN_SHUFF 5 (6 bits, indexes 64, 96 and 127) "
        "and JOIN_SHUFF 6 (7 bits, indexes 64, 96 and 128). The codes are unsigned, as those of SCALES (5.5.1, Table 5-24), and the index is the value plus 64 (Table 5-28).",
        [joint_frame([0, 1], [32, 8], join=(64, 96, 127) if k % 2 == 0 else (64, 96, 128), shuff=5 if k % 2 == 0 else 6, seed=k) for k in range(6)], [], probe_cc)
    add("subframes-joint-later-source", "Four stereo core frames in which channel 1 copies the subbands above 7 of channel 2, the channel after it: 5.4.3 assumes the source's index is smaller, which the analyzer reports, "
        "and C.3.4 copies from whichever channel JOINX names.", [joint_frame([2, 0], [8, 32], join=(64,), seed=k) for k in range(4)], [("dts.joint-source", "copies a later channel")], probe_cc)
    add("subframes-joint-prediction", "Six stereo core frames with HFLAG 1, in turn: channel 2 copies the subbands above 7 of channel 1, then codes subband 10 itself with prediction, which predicts from the copied samples.",
        [joint_frame([0, 1], [32, 8], join=(64,), seed=k) if k % 2 == 0 else joint_frame([0, 0], [32, 32], predicted=[(1, 10)], seed=k) for k in range(6)], [], probe_cc)
    # The third frame is zeros, so the prediction history is unknown after it. Only channel 1 predicts in the next frame, which channel 2 copies from; later only channel 2 does.
    before = [joint_frame([0, 0], [32, 32], seed=k) for k in range(4)]
    after = [joint_frame([0, 1], [32, 8], join=(64,), predicted=[(0, 10)], seed=4)] + [joint_frame([0, 0], [32, 32], predicted=[(1, 10)], seed=k) for k in range(5, 9)]
    data = b"".join(before) + bytes(512) + b"".join(after)
    fixture("subframes-joint-lost-prediction", ".dts", "Nine stereo core frames with HFLAG 1 and 512 zero bytes after the fourth: in the first frame after the gap channel 1 predicts subband 10 from a history "
            "the gap left unknown, and channel 2 copies it; in the four frames after, only channel 2 predicts it, from the copied history, which is as unknown as its source, so the measurements leave those samples out too.",
            data, rows(before) + rows(after, 2560), [stream("DTS", 48000, STEREO, "2/0", 9 * 512)], [("dts.sync-lost", "Sync is lost for 512 bytes")], gaps=[(2048, 512)],
            crosscheck={**probe_cc, "ffprobe_packets": [[0, 512], [512, 512], [1024, 512], [1536, 1024]] + [[2560 + 512 * k, 512] for k in range(5)],
                        "ffprobe_packets_reason": "ffmpeg's parser ends a packet at the next sync word, so the zero bytes belong to the fourth packet"})
    plain = [joint_frame([0, 1], [32, 8], join=(64,), seed=k) for k in range(3)]
    plain.insert(2, joint_frame([0, 1], [32, 8], join=(129,), shuff=6, seed=3))
    add("subframe-invalid-joint-scale", "Four stereo core frames with joint intensity coding, the third with the 7-bit joint scale factor code 65 (JOIN_SHUFF 6), whose index 129 is beyond the table of D.3.", plain,
        [("dts.subframe-invalid", "joint scale factor")],
        cc(decode=False, libdca=False, skip={"decode": "ffmpeg rejects the frame ('Invalid joint scale factor index')", "libdca": JOINT_INTENSITY_LIBDCA}))


# One tone per channel of a 6.1 stream, each in a subband of its own (750 Hz wide at 48 kHz): C 1, L 3, R 5, Ls 7, Rs 9 and Cs 11, and a low tone in the LFE channel. The core's
# surround pair also holds Cs at -3 dB (6.4.1): the same subband with the sample 985 where XCh has 1,393, whose ratio is 1/sqrt(2) within 3e-7.
def xch_tones(frames, pcmr=0b101, unreadable=(), transient=False, plain=()):
    """The frames of a 3/2 + LFE stream with XCh whose decoded channels each carry one tone; PCMR with the ES flag, as real 6.1 streams have it."""
    def channel(tones):
        row = {name: [0] * 32 for name in ("abits", "tmode", "scale0", "scale1", "pmode", "pvq", "join", "vq")}
        row["samples"] = [[0] * 32 for _ in range(32)]
        for subband, level in tones:
            row["abits"][subband], row["scale0"][subband] = 15, 72
            row["samples"][subband] = [level, level, -level, -level] * 8
        return row

    core = [channel([(1, 1200)]), channel([(3, 1200)]), channel([(5, 1200)]), channel([(7, 1200), (11, 985)]), channel([(9, 1200), (11, 985)])]
    parts = []
    for i in range(frames):
        # The LFE channel: a square wave of 8 decimated samples, which holds whole periods in each frame.
        lfe = [40, 40, 40, 40, -40, -40, -40, -40] * 2
        description = dict(amode=9, lff=2, filts=0, hflag=1, rate=None, subs=[14] * 5, vqsub=[14] * 5, joinx=[0] * 5, subframes=[dict(ssc=4, channels=core, lfe=lfe, lfe_index=72)])
        sixth = channel([(11, 1393), (20, 1200)] if transient else [(11, 1393)])
        if transient:
            sixth["tmode"][20], sixth["scale1"][20] = 1, 72
        subs, vqsub = (21, 21) if transient else (12, 13)
        extension = m.xch(p=m.defaults(amode=9), subs=subs, vqsub=vqsub, ssc=[4], values=[dict(ssc=4, channels=[sixth])], core_subs=[14] * 5,
                          channel=dict(bhuff=[6], shuff=[6]), dsync=0x1234 if i in unreadable else None)
        # A plain frame is the same core, its header saying that no extension follows.
        parts.append(m.values_frame(description, ext_id=0, ext=0, pcmr=pcmr) if i in plain else m.values_frame(description, ext_id=0, ext=1, pcmr=pcmr, extensions=[extension]))
    return parts


SURROUND_6_1 = ["front center", "front left", "front right", "side left", "side right", "back center", "LFE"]


def build_xch():
    """Streams with XCh whose sixth channel carries audio, and streams in which it cannot be read, begins or ends (docs/design/lossy-decoders.md, "DTS XCh")."""
    ffmpeg_decodes = cc(libdca=False, skip={"libdca": "libdca 0.0.7 reads the core's channels without the XCh channel"})
    parts = xch_tones(6)
    fixture("xch-tones", ".dts", "Six 3/2 core frames with an LFE channel and XCh, each of the seven channels with one tone of its own: center, left, right, left surround, right surround and "
            "center surround in the subbands 1, 3, 5, 7, 9 and 11, and the LFE channel. The core's surround pair also holds the center surround at -3 dB, as 6.4.1 puts it.", b"".join(parts), rows(parts),
            [stream("DTS-ES", 48000, SURROUND_6_1, "3/2", 6 * 1024)], [], crosscheck=ffmpeg_decodes)

    core_subs = [30] * 5
    selects = [[0, 1, 0, 2, 1, 0, 3, 5, 7, 1], [1, 3, 2, 0, 3, 7, 7, 6, 2, 7]]
    parts = []
    for i in range(12):
        extension = m.xch(p=m.defaults(amode=9), subs=16, vqsub=15, ssc=[2, 2], joinx=4, core_subs=core_subs, channel=dict(bhuff=[1], shuff=[2], thuff=[1], sel=[selects[i % 2]]),
                          coded=dict(seed=20 + i, adpcm=True, scale_range=(5, 30)))
        parts.append(m.core_frame(coded=True, seed=1 + i, amode=9, nch=5, rate=29, lff=2, pcmr=0b101, filts=0, ext_id=0, ext=1, extensions=[extension], subs=[28] * 5, vqsub=[26] * 5, bhuff=[1, 2, 5, 6, 0],
                                  shuff=[0, 2, 3, 4, 1], thuff=[0, 1, 2, 3, 0], sel=[selects[0], selects[1], selects[0], selects[1], selects[0]], ssc=[2, 2], nblks=31, adpcm=True, scale_range=(5, 30)))
    fixture("xch-coded", ".dts", "Twelve 3/2 core frames with an LFE channel and an XCh extension with content: Huffman codes, block codes and linear samples, subband prediction, vector "
            "quantization, and joint intensity coding of the extension channel above its own subbands from the left surround.", b"".join(parts), rows(parts),
            [stream("DTS-ES", 48000, SURROUND_6_1, "3/2", 12 * 1024, vbr=True)], [], crosscheck=ffmpeg_decodes)

    parts = xch_tones(6, pcmr=0b110)
    fixture("xch-not-es", ".dts", "The frames of xch-tones with a PCMR whose ES flag is clear: the center surround is taken out of the surround pair all the same, as 6.4.1 makes the down-mix a "
            "condition of XCh. FFmpeg's decoder leaves it in the pair.", b"".join(parts), rows(parts), [stream("DTS-ES", 48000, SURROUND_6_1, "3/2", 6 * 1024)], [], crosscheck=ffmpeg_decodes)

    def unread(frame):
        """The frame with the first byte of XCh's sync word changed."""
        at = frame.rindex(bytes([0x5A, 0x5A, 0x5A, 0x5A]))
        return frame[:at] + bytes([0xA5]) + frame[at + 1:]

    def damaged(name, description, damage, streams, findings):
        frames = [unread(f) if i in damage else f for i, f in enumerate(xch_tones(8))]
        fixture(name, ".dts", description, b"".join(frames), rows(frames), streams, findings,
                crosscheck={"ffprobe": False, "decode": False, "libdca": False, "skip": {key: "ffmpeg and libdca go on without the XCh channel of a damaged frame." for key in ("ffprobe", "decode", "libdca")}})

    missing = ("dts.extension-missing", "XCh")
    damaged("xch-lost-frame", "Eight frames of a 6.1 stream, the fourth with a damaged XCh sync word: one stream, and that frame is not decoded.", {3},
            [stream("DTS-ES", 48000, SURROUND_6_1, "3/2", 8 * 1024)], [missing])
    damaged("xch-lost-start", "Eight frames of a 6.1 stream whose first two have a damaged XCh sync word: one 6.1 stream, whose first two frames are not decoded.", {0, 1},
            [stream("DTS-ES", 48000, SURROUND_6_1, "3/2", 8 * 1024)], [missing])
    core_layout = ["front center", "front left", "front right", "back left", "back right", "LFE"]
    damaged("xch-lost-long-start", "Eight frames whose headers say XCh, the first five with a damaged XCh sync word: the choice of the session waits for four frames, then takes the core, "
            "and the XCh found after that starts a stream of its own.", {0, 1, 2, 3, 4},
            [stream("DTS", 48000, core_layout, "3/2", 5 * 1024), stream("DTS-ES", 48000, SURROUND_6_1, "3/2", 3 * 1024)], [missing, ("dts.stream-changed", "XCh")])

    with_xch = xch_tones(3)
    plain = xch_tones(3, plain=range(3))
    five = ["front center", "front left", "front right", "back left", "back right", "LFE"]
    for name, description, frames, streams in (
            ("xch-ends", "Three 6.1 frames, then three 3/2 frames whose headers say that no extension follows: two streams.", with_xch + plain,
             [stream("DTS-ES", 48000, SURROUND_6_1, "3/2", 3 * 1024), stream("DTS", 48000, five, "3/2", 3 * 1024)]),
            ("xch-begins", "Three 3/2 frames, then three 6.1 frames: two streams.", plain + with_xch,
             [stream("DTS", 48000, five, "3/2", 3 * 1024), stream("DTS-ES", 48000, SURROUND_6_1, "3/2", 3 * 1024)])):
        fixture(name, ".dts", description, b"".join(frames), rows(frames), streams, [("dts.stream-changed", "DTS")],
                crosscheck={"ffprobe": False, "decode": False, "libdca": False, "skip": {key: "ffmpeg and libdca give one configuration for the file." for key in ("ffprobe", "decode", "libdca")}})

    build_xch_unreadable()

    parts = [m.core_frame(size=1024, ext_id=0, ext=1, extensions=[m.xch(p=m.defaults(), dsync=0x1234)], amode=2, subs=[30] * 2, vqsub=[31] * 2) for _ in range(2)]
    fixture("xch-sync-word", ".dts", "Two stereo core frames whose XCh subframes do not end with the word 0xFFFF.", b"".join(parts), rows(parts),
            [stream("DTS-ES", 48000, ["front left", "front right", "back center"], "2/0", 2 * 512)], [("dts.subframe-sync", "XCh subframe 1")],
            crosscheck={"libdca": False, "decode": False, "skip": {"libdca": "libdca reads no XCh.", "decode": "ffmpeg takes the damaged extension differently."}})


SURROUND_5_1_LEFT_RIGHT = ["front center", "front left", "front right", "back left", "back right", "LFE"]


def x96_tones(frames, unreadable=(), plain=()):
    """The frames of a 3/2 + LFE stream with X96 whose primary channels each carry one tone in the core's subbands and one above 24 kHz, in the X96 subbands 34, 36, 38, 40 and 42."""
    def core_channel(subband):
        row = {name: [0] * 32 for name in ("abits", "tmode", "scale0", "scale1", "pmode", "pvq", "join", "vq")}
        row["samples"] = [[0] * 32 for _ in range(32)]
        row["abits"][subband], row["scale0"][subband] = 15, 72
        row["samples"][subband] = [1200, 1200, -1200, -1200] * 8
        return row

    core = [core_channel(1 + 2 * ch) for ch in range(5)]
    high = [dict(abits={34 + 2 * ch: 15}, scale={34 + 2 * ch: 50}, pvq={}, vq={}, join={}, join_shuff=0, samples={34 + 2 * ch: [200, 200, -200, -200] * 8}) for ch in range(5)]
    header = dict(highres=1, start=27, end=[44] * 5)
    parts = []
    for i in range(frames):
        lfe = [40, 40, 40, 40, -40, -40, -40, -40] * 2
        description = dict(amode=9, lff=2, filts=0, hflag=1, rate=None, subs=[14] * 5, vqsub=[14] * 5, joinx=[0] * 5, subframes=[dict(ssc=4, channels=core, lfe=lfe, lfe_index=72)])
        extension = m.x96(p=m.defaults(amode=9, nch=5, dsync=0x1234 if i in unreadable else 0xFFFF), ssc=[4], highres=1, nch=5, content=dict(header, subframes=[high]))
        parts.append(m.values_frame(description, ext_id=2, ext=0 if i in plain else 1, extensions=[] if i in plain else [extension]))
    return parts


def build_x96():
    """Streams with X96 whose subbands carry audio, and streams in which it cannot be read (docs/design/dts-extension-decoders.md)."""
    ffmpeg_decodes = cc(libdca=False, skip={"libdca": "libdca 0.0.7 reads the core alone, at 48 kHz"})
    parts = x96_tones(6)
    fixture("x96-tones", ".dts", "Six 3/2 core frames with an LFE channel and X96: each primary channel has one tone below 24 kHz in the core's subbands and one above it in X96's subbands 34, 36, 38, 40 and 42.",
            b"".join(parts), rows(parts), [stream("DTS 96/24", 96000, SURROUND_5_1_LEFT_RIGHT, "3/2", 6 * 2048)], [], crosscheck=ffmpeg_decodes)

    selects = [[0, 1, 0, 2, 1, 0, 3, 5, 7, 1], [1, 3, 2, 0, 3, 7, 7, 6, 2, 7]]
    for name, description, highres, revno, aspf, ssc, header, count in (
            ("x96-coded", "Twelve 3/2 core frames with an LFE channel and X96 with content: every coding of a subband (Huffman codes, block codes, linear samples, vectors and noise), subband prediction and "
             "joint intensity coding, from subband 27, with subframes of two and one subsubframes.", 0, 1, 0, [2, 1, 1],
             dict(start=27, end=[46, 40, 40, 44, 36], joinx=[0, 1, 0, 3, 4], shuff=[0, 2, 3, 4, 5], bhuff=[0, 2, 4, 6, 7], sel=[selects[0], selects[1], selects[0], selects[1], selects[0]]), 12),
            ("x96-coded-highres", "Eight 3/2 core frames with X96 of REVNO 8, which starts at subband 32, with the 33-level bit allocation, a synchronization word after every subsubframe, subframes of four and "
             "three subsubframes and the remaining bit allocation books.", 1, 8, 1, [4, 3, 1],
             dict(start=32, end=[42, 40, 40, 38, 64], joinx=[0, 1, 1, 0, 1], shuff=[1, 2, 5, 0, 4], bhuff=[1, 3, 5, 7, 0], sel=[selects[1], selects[0], selects[1], selects[0], selects[1]]), 8)):
        parts = []
        for i in range(count):
            extension = m.x96(p=m.defaults(amode=9, nch=5, aspf=aspf), ssc=ssc, highres=highres, revno=revno, nch=5, content=dict(header, highres=highres, seed=40 + i, scale_range=(5, 30)))
            parts.append(m.core_frame(coded=True, seed=1 + i, amode=9, nch=5, rate=29, lff=2, filts=1, ext_id=2, ext=1, extensions=[extension], subs=[28] * 5, vqsub=[26] * 5, bhuff=[1, 2, 5, 6, 0],
                                      shuff=[0, 2, 3, 4, 1], thuff=[0, 1, 2, 3, 0], sel=[selects[0], selects[1], selects[0], selects[1], selects[0]], ssc=ssc, nblks=8 * sum(ssc) - 1, aspf=aspf, adpcm=True,
                                      scale_range=(5, 30)))
        fixture(name, ".dts", description, b"".join(parts), rows(parts), [stream("DTS 96/24", 96000, SURROUND_5_1_LEFT_RIGHT, "3/2", count * 2 * 256 * sum(ssc), vbr=True)], [], crosscheck=ffmpeg_decodes)

    alone = {"ffprobe": False, "decode": False, "libdca": False, "skip": {key: "ffmpeg and libdca treat a damaged X96 extension differently." for key in ("ffprobe", "decode", "libdca")}}
    parts = x96_tones(8, unreadable={3})
    fixture("x96-unreadable", ".dts", "Eight frames of x96-tones, the fourth with subframes of X96 that do not end with the word 0xFFFF: that frame is decoded from its core and left out of the measurements.",
            b"".join(parts), rows(parts), [stream("DTS 96/24", 96000, SURROUND_5_1_LEFT_RIGHT, "3/2", 8 * 2048)], [("dts.subframe-sync", "X96 subframe 1")], crosscheck=alone)
    parts = x96_tones(8)
    parts = [p[:p.rindex(bytes([0x1D, 0x95, 0xF2, 0x62]))] + b"\x00" + p[p.rindex(bytes([0x1D, 0x95, 0xF2, 0x62])) + 1:] if i in (0, 4) else p for i, p in enumerate(parts)]
    fixture("x96-lost-frame", ".dts", "Eight frames of x96-tones, the first and the fifth with a damaged X96 sync word: one 96 kHz stream, whose two frames are decoded from their core.",
            b"".join(parts), rows(parts), [stream("DTS 96/24", 96000, SURROUND_5_1_LEFT_RIGHT, "3/2", 8 * 2048)], [("dts.extension-missing", "X96")], crosscheck=alone)


def xbr_unit(core, sets, channels=6, mask=0x0F, tmode_used=1, duration_code=1, bits=24, beside=(), **damage):
    """A core frame and the extension substream with XBR after it (dts_model.xbr_coded)."""
    component = m.xbr_coded(sets, tmode_used, **damage)
    asset = dict(components=["xbr", *beside], channels=channels, mask=mask, bit_resolution=bits, sizes={"xbr": len(component)}, raw={"xbr": component})
    # The substream's frame lasts as long as the core's: 512 x (duration_code + 1) samples at 48 kHz.
    return core + m.exss([asset], duration_code=duration_code)


def xbr_set(bands, ssc, rows, aspf=0, dsync=0xFFFF):
    """An XBR channel set for xbr_unit: the active subbands of its channels and its data."""
    bits = m.Bits()
    dts_coded.write_xbr_set(bits, bands, ssc, rows, aspf, dsync)
    return bands, bits.align().bytes()


def xbr_tone_set(dsync=0xFFFF):
    """One tone of XBR for each of five channels, in the subbands 12, 14, 16, 18 and 20, which the core leaves empty."""
    rows = []
    for ch in range(5):
        subband = 12 + 2 * ch
        row = dict(abits=[0] * 22, scale0=[0] * 22, scale1=[0] * 22, transient=[0] * 22, samples=[[] for _ in range(22)])
        row["abits"][subband], row["scale0"][subband] = 15, 72
        row["samples"][subband] = [300, 300, -300, -300] * 8
        rows.append(row)
    return xbr_set([22] * 5, [4], [rows], dsync=dsync)


def xbr_tones(frames, unreadable=(), damage=None, sets=None, **unit):
    """Frames of a 3/2 + LFE stream: a core whose primary channels each carry one tone and XBR that adds another one to each."""
    def channel(subband):
        row = {name: [0] * 32 for name in ("abits", "tmode", "scale0", "scale1", "pmode", "pvq", "join", "vq")}
        row["samples"] = [[0] * 32 for _ in range(32)]
        row["abits"][subband], row["scale0"][subband] = 15, 72
        row["samples"][subband] = [1200, 1200, -1200, -1200] * 8
        return row

    core = [channel(1 + 2 * ch) for ch in range(5)]
    parts = []
    for i in range(frames):
        lfe = [40, 40, 40, 40, -40, -40, -40, -40] * 2
        description = dict(amode=9, lff=2, filts=0, hflag=1, rate=None, subs=[14] * 5, vqsub=[14] * 5, joinx=[0] * 5, subframes=[dict(ssc=4, channels=core, lfe=lfe, lfe_index=72)])
        parts.append(xbr_unit(m.values_frame(description, ext=0), sets or [xbr_tone_set(0x1234 if i in unreadable else 0xFFFF)], **unit, **((damage or {}).get(i, {}))))
    return parts


def xbr_coded_frames(count, ssc, xch, aspf, used, **stereo):
    """Frames whose core and XBR have content of every coding, with XCh where xch is set."""
    selects = [[0, 1, 0, 2, 1, 0, 3, 5, 7, 1], [1, 3, 2, 0, 3, 7, 7, 6, 2, 7]]
    core_subs = [30] * 5
    shuff = [6, 2, 6, 4, 1]
    parts = []
    for i in range(count):
        rng = random.Random(70 + i)
        core_modes, extension_modes, extensions = [], [], []
        if xch:
            extensions = [m.xch(p=m.defaults(amode=9, aspf=aspf), subs=16, vqsub=15, ssc=ssc, core_subs=core_subs, channel=dict(bhuff=[1], shuff=[6], thuff=[1], sel=[selects[i % 2]]),
                                coded=dict(seed=20 + i, adpcm=True, scale_range=(10, 60), tmode_out=extension_modes))]
        core = dict(dict(subs=[28] * 5, vqsub=[26] * 5), **stereo)
        frame = m.core_frame(coded=True, seed=1 + i, amode=9, nch=5, rate=29, lff=2, pcmr=0b101 if xch else 0b000, filts=0, ext_id=0, ext=1 if xch else 0, extensions=extensions, **core,
                             bhuff=[1, 2, 5, 6, 0], shuff=shuff, thuff=[0, 1, 2, 3, 0], sel=[selects[0], selects[1], selects[0], selects[1], selects[0]],
                             ssc=ssc, nblks=8 * sum(ssc) - 1, aspf=aspf, adpcm=True, scale_range=(10, 30), tmode_out=core_modes)
        bands = [32, 20, 32, 25, 12]
        flag = used(i)
        sets = [xbr_set(bands, ssc, [dts_coded.xbr_rows(rng, bands, n, core_modes[sf], shuff, flag) for sf, n in enumerate(ssc)], aspf)]
        if xch:
            sets.append(xbr_set([24], ssc, [dts_coded.xbr_rows(rng, [24], n, extension_modes[sf], [6], flag) for sf, n in enumerate(ssc)], aspf))
        parts.append(xbr_unit(frame, sets, channels=7 if xch else 6, mask=0x1F if xch else 0x0F, tmode_used=flag, duration_code=sum(ssc) // 2 - 1, bits=24 if xch else 16))
    return parts


def build_xbr():
    """Streams with XBR whose subbands carry audio, and streams in which it cannot be read or is not decoded (docs/design/dts-extension-decoders.md)."""
    ffmpeg_decodes = cc(libdca=False, skip={"libdca": "libdca 0.0.7 reads the core alone"})
    # FFmpeg lists no bit rate for the constant rate streams of xbr-tones.
    tones_decode = cc(libdca=False, ffprobe_bitrate=False, skip={"libdca": "libdca 0.0.7 reads the core alone", "ffprobe_bitrate": "ffprobe lists no bit rate"})
    hr = "DTS-HD High Resolution Audio"
    parts = xbr_tones(6)
    fixture("xbr-tones", ".dts", "Six units of a 3/2 core frame with an LFE channel and XBR in the extension substream: each primary channel has one tone of the core and one that only XBR's residual adds, in subbands 12, 14, 16, 18 and 20.",
            b"".join(parts), rows(parts), [stream(hr, 48000, SURROUND_5_1, "3/2", 6 * 1024)], [], crosscheck=tones_decode)

    # The transient flag is clear in every third frame.
    parts = xbr_coded_frames(12, [2, 1, 1], False, 0, lambda i: 0 if i % 3 == 2 else 1)
    fixture("xbr-coded", ".dts", "Twelve units of a 3/2 core frame and XBR with content: every quantizer of XBR (block codes and linear samples), both scale factor tables, transient modes taken from the core (the flag clear in every third unit) and "
            "residuals in subbands the core leaves empty.", b"".join(parts), rows(parts), [stream(hr, 48000, SURROUND_5_1, "3/2", 12 * 1024, vbr=True)], [], crosscheck=ffmpeg_decodes)

    parts = xbr_coded_frames(8, [4, 2, 2], True, 1, lambda i: 1)
    fixture("xbr-coded-xch", ".dts", "Eight units of a 6.1 stream: a core frame with XCh and XBR whose two channel sets hold the core's channels and XCh's, with a synchronization word after every subsubframe.",
            b"".join(parts), rows(parts), [stream(hr, 48000, ["front center", "front left", "front right", "side left", "side right", "LFE", "back center"], "3/2", 8 * 2048, vbr=True)], [], crosscheck=ffmpeg_decodes)

    parts = xbr_coded_frames(8, [2, 1, 1], False, 0, lambda i: 1, joinx=[0, 0, 0, 2, 3], sumf=1, sums=1, subs=[28, 28, 28, 18, 18], vqsub=[26, 26, 26, 17, 17])
    fixture("xbr-joint-sum-difference", ".dts", "Eight units of a 3/2 core frame with joint intensity coding and sum/difference front and surround channels, and XBR whose residuals are added after both: "
            "the residuals of a pair's two channels reach different subbands.", b"".join(parts), rows(parts), [stream(hr, 48000, SURROUND_5_1, "3/2", 8 * 1024, vbr=True)], [], crosscheck=ffmpeg_decodes)

    # A 2/0 core with XCh, which has no surround pair to take the center surround out of, and XBR with a set for XCh's channel, which the decoded planes do not have.
    parts = []
    for i in range(4):
        extension = m.xch(p=m.defaults(amode=2), subs=16, vqsub=15, ssc=[2], core_subs=[30] * 2, channel=dict(bhuff=[1], shuff=[6], thuff=[1], sel=[[1, 3, 3, 3, 3, 7, 7, 7, 7, 7]]), coded=dict(seed=20 + i, scale_range=(10, 30)))
        frame = m.core_frame(coded=True, seed=1 + i, amode=2, rate=29, ext_id=0, ext=1, extensions=[extension], subs=[30] * 2, vqsub=[31] * 2, joinx=[0] * 2, ssc=[2], nblks=15, scale_range=(10, 30))
        rng = random.Random(70 + i)
        sets = [xbr_set(bands, [2], [dts_coded.xbr_rows(rng, bands, 2, [[0] * 32 for _ in bands], [6] * len(bands), 0)]) for bands in ([20, 20], [20])]
        parts.append(xbr_unit(frame, sets, channels=3, mask=0x12, tmode_used=0, duration_code=0))
    fixture("xbr-xch-stereo", ".dts", "Four units of a 2/0 core frame with XCh and XBR whose second channel set is for XCh's channel: XCh is not decoded without a surround pair, and that set is read and not added.",
            b"".join(parts), rows(parts), [stream(hr, 48000, ["front left", "front right", "back center"], "2/0", 4 * 512, vbr=True)], [], crosscheck=ffmpeg_decodes)

    # The first set's size ends before its last synchronization word: the walk over a set ends with the set.
    parts = []
    for i in range(4):
        rng = random.Random(90 + i)
        frame = m.core_frame(coded=True, seed=1 + i, amode=2, rate=29, subs=[30] * 2, vqsub=[31] * 2, ssc=[2], nblks=15, scale_range=(10, 30))
        sets = [xbr_set(bands, [2], [dts_coded.xbr_rows(rng, bands, 2, [[0] * 32 for _ in bands], [6] * len(bands), 0)]) for bands in ([20], [20])]
        bits = len(sets[0][1])
        sets[0] = (sets[0][0], sets[0][1][:bits - 8])
        parts.append(xbr_unit(frame, sets, channels=2, mask=0x02, tmode_used=0, duration_code=0))
    alone = {"ffprobe": False, "decode": False, "libdca": False, "skip": {key: "ffmpeg and libdca treat a damaged XBR extension differently." for key in ("ffprobe", "decode", "libdca")}}
    fixture("xbr-set-short", ".dts", "Four units of a 2/0 core frame and two XBR channel sets, the first of which states a size that ends inside its last subframe.",
            b"".join(parts), rows(parts), [stream(hr, 48000, STEREO, "2/0", 4 * 512, vbr=True)], [("dts.subframe-overrun", "XBR subframe 1")], crosscheck=alone)

    parts = xbr_tones(8, unreadable={3})
    fixture("xbr-unreadable", ".dts", "Eight units of xbr-tones, the fourth with a subframe of XBR that does not end with the word 0xFFFF: that unit is decoded from its core and left out of the measurements.",
            b"".join(parts), rows(parts), [stream(hr, 48000, SURROUND_5_1, "3/2", 8 * 1024)], [("dts.subframe-sync", "XBR subframe 1")], crosscheck=alone)

    parts = xbr_tones(8, damage={0: {"bad_sync": True}, 2: {"bad_crc": True}, 4: {"bad_sync": True}})
    fixture("xbr-lost-frame", ".dts", "Eight units of xbr-tones, the first and the fifth with a damaged XBR sync word and the third with a header CRC-16 that fails: one stream, whose three units are decoded from their core.",
            b"".join(parts), rows(parts), [stream(hr, 48000, SURROUND_5_1, "3/2", 8 * 1024)], [("dts.component-sync", "XBR"), ("dts.crc-mismatch", "XBR frame header's CRC-16")], crosscheck=alone)

    # Beside X96 a set may state up to 64 subbands (6.3.6); it is not read, which is no fault of the data.
    empty = dict(abits=[0] * 40, scale0=[0] * 40, scale1=[0] * 40, transient=[0] * 40, samples=[[] for _ in range(40)])
    parts = [xbr_unit(frame, [xbr_set([40] * 5, [4], [[empty] * 5])]) for frame in x96_tones(4)]
    fixture("xbr-x96-above-32", ".dts", "Four units of x96-tones with XBR whose channels state 40 active subbands, which only a stream with X96 may: nothing is reported as invalid.",
            b"".join(parts), rows(parts), [stream(hr, 96000, SURROUND_5_1_LEFT_RIGHT, "3/2", 4 * 2048)], [], crosscheck=alone)

    parts = xbr_tones(4, sets=[xbr_set([40] * 5, [4], [[empty] * 5])], beside=("x96",))
    fixture("xbr-x96-substream-above-32", ".dts", "Four units of xbr-tones' cores with X96 in the substream and XBR whose channels state 40 active subbands: XBR is not read, and the report says why.",
            b"".join(parts), rows(parts), [stream(hr, 48000, SURROUND_5_1, "3/2", 4 * 1024)], [],
            crosscheck={"ffprobe": False, "decode": False, "libdca": False, "skip": {key: "XBR above subband 32 has no other decoder, and its X96 is a stub." for key in ("ffprobe", "decode", "libdca")}})

    parts = xbr_tones(4)
    bare = dict(components=[], channels=6, mask=0x0F, bit_resolution=24, sizes={}, raw={}, data_pad=4)
    parts += [p[:p.index(bytes([0x64, 0x58, 0x20, 0x25]))] + m.exss([bare], duration_code=1) for p in xbr_tones(4)]
    fixture("xbr-ends", ".dts", "Four units of xbr-tones, then four whose extension substream goes on without an XBR component: one stream.", b"".join(parts), rows(parts),
            [stream(hr, 48000, SURROUND_5_1, "3/2", 8 * 1024, vbr=True)], [], crosscheck=alone)

    parts = [xbr_unit(frame, [xbr_tone_set()]) for frame in x96_tones(4)]
    fixture("xbr-x96", ".dts", "Four units of x96-tones with XBR in the extension substream: XBR is added to the core's subbands beside X96 in the core frame.",
            b"".join(parts), rows(parts), [stream(hr, 96000, SURROUND_5_1_LEFT_RIGHT, "3/2", 4 * 2048)], [], crosscheck=alone)


# A coefficient of XXCH's downmix (6.5.2): the top bit its sign, set for plus, and the code of the magnitude in D.11's DmixTable.
PLUS_55, MINUS_49 = 64 | 55, 49
XXCH_SELECTS = [[0, 1, 0, 2, 1, 0, 3, 5, 7, 1], [1, 3, 2, 0, 3, 7, 7, 6, 2, 7]]


def xxch_set(frame, mask, count, downmix=None, joinx=None, seed=0):
    """One channel set of XXCH with coded subframes for dts_model.xxch_coded; downmix is (scale code, one dict of speaker bit to coefficient per channel)."""
    return dict(mask=mask, subs=[14] * count, vqsub=[13] * count, joinx=joinx or [0] * count,
                downmix=None if downmix is None else dict(embedded=1, scale=downmix[0], coefficients=downmix[1]),
                channel=dict(bhuff=[1] * count, shuff=[6] * count, thuff=[1] * count, sel=[XXCH_SELECTS[(frame + k) % 2] for k in range(count)]),
                coded=dict(seed=seed + 20 + frame, adpcm=True, scale_range=(10, 55)))


def xxch_coded_frames(sets_of, count=6, damaged=(), core_mask=0x3F, mask_bits=16, **extra):
    """Frames of a 3/2 + LFE core with XXCH whose channel sets are sets_of(frame); in the frames in damaged, the first set's subframes end with the word 0xFFFE."""
    selects = [XXCH_SELECTS[i % 2] for i in range(5)]
    parts = []
    for i in range(count):
        p = m.defaults(amode=9, cpf=0)
        sets = sets_of(i)
        if i in damaged:
            sets[0]["coded"]["dsync"] = 0xFFFE
        extension = m.xxch_coded(sets, core_mask=core_mask, mask_bits=mask_bits, core_subs=[30] * 5, ssc=[2, 2], p=p)
        parts.append(m.core_frame(coded=True, seed=1 + i, amode=9, nch=5, rate=29, lff=2, filts=0, ext_id=6, ext=1, extensions=[extension], cpf=0, subs=[28] * 5, vqsub=[26] * 5,
                                  bhuff=[1, 2, 5, 6, 0], shuff=[0, 2, 3, 4, 1], thuff=[0, 1, 2, 3, 0], sel=selects, ssc=[2, 2], nblks=31, adpcm=True, scale_range=(5, 30), **extra))
    return parts


def build_xxch():
    ffmpeg_decodes = cc(libdca=False, skip={"libdca": "libdca 0.0.7 reads the core alone"})
    alone = {"ffprobe": False, "decode": False, "libdca": False, "skip": {key: "ffmpeg and libdca treat a damaged XXCH extension differently." for key in ("ffprobe", "decode", "libdca")}}
    layout = SURROUND_5_1_WITH_REAR
    # Bits of the speaker mask: 3 and 4 the core's surround pair, 0 the center, 5 the LFE channel; 7 and 8 the rear pair the set adds.
    pair = lambda i: [xxch_set(i, 0x180, 2, (50, [{3: PLUS_55, 5: MINUS_49}, {4: MINUS_49, 0: PLUS_55}]))]
    parts = xxch_coded_frames(pair)
    fixture("xxch-coded", ".dts", "Six 3/2 core frames with an LFE channel and XXCH that adds a pair of rear channels, mixed into the core's surround pair, its center and its LFE channel with a scale of the set.",
            b"".join(parts), rows(parts), [stream("DTS-ES", 48000, layout, "3/2", 6 * 1024, vbr=True)], [], crosscheck=ffmpeg_decodes)

    surrounds = lambda i: [xxch_set(i, 0x180, 2, (55, [{3: PLUS_55}, {4: PLUS_55}]))]
    parts = xxch_coded_frames(surrounds, sumf=1, sums=1)
    fixture("xxch-sum-difference", ".dts", "Six core frames with XXCH whose core codes the front and surround pairs as sum and difference, which is undone before XXCH's downmix is taken out.",
            b"".join(parts), rows(parts), [stream("DTS-ES", 48000, layout, "3/2", 6 * 1024, vbr=True)], [], crosscheck=ffmpeg_decodes)

    two = lambda i: [xxch_set(i, 0x80, 1, (55, [{3: PLUS_55}])), xxch_set(i, 0x100, 1, (52, [{4: PLUS_55, 7: PLUS_55}]), seed=7)]
    parts = xxch_coded_frames(two)
    fixture("xxch-two-sets", ".dts", "Six core frames with XXCH of two channel sets, which is not decoded: the core is, its channels still holding the downmix of the added ones.",
            b"".join(parts), rows(parts), [stream("DTS-ES", 48000, layout, "3/2", 6 * 1024, vbr=True)], [], crosscheck=alone)

    joint = lambda i: [xxch_set(i, 0x180, 2, (55, [{3: PLUS_55}, {4: PLUS_55}]), joinx=[4, 6])]
    parts = xxch_coded_frames(joint)
    fixture("xxch-joint", ".dts", "Six core frames with XXCH whose channels use joint intensity coding, which is not decoded.",
            b"".join(parts), rows(parts), [stream("DTS-ES", 48000, layout, "3/2", 6 * 1024, vbr=True)], [], crosscheck=alone)

    parts = xxch_coded_frames(surrounds, count=8, damaged={3})
    fixture("xxch-unreadable", ".dts", "Eight core frames with XXCH, the fourth with a subframe of XXCH that does not end with the word 0xFFFF: its audio is a gap, since its core holds the downmix of the added channels.",
            b"".join(parts), rows(parts), [stream("DTS-ES", 48000, layout, "3/2", 8 * 1024, vbr=True, lost=1024)], [("dts.subframe-sync", "XXCH subframe 1")], crosscheck=alone)

    kept = lambda i: [dict(xxch_set(i, 0x180, 2), downmix=dict(embedded=0, scale=55, coefficients=[{3: PLUS_55}, {4: PLUS_55}]))]
    parts = xxch_coded_frames(kept)
    fixture("xxch-not-embedded", ".dts", "Six core frames with XXCH that states a downmix and that the core's channels do not hold it: nothing is taken out of them.",
            b"".join(parts), rows(parts), [stream("DTS-ES", 48000, layout, "3/2", 6 * 1024, vbr=True)], [], crosscheck=ffmpeg_decodes)

    sides = lambda i: [xxch_set(i, 0x180, 2, (55, [{9: PLUS_55}, {10: PLUS_55}]))]
    parts = xxch_coded_frames(sides, core_mask=0x627)
    fixture("xxch-side-core", ".dts", "Six core frames with XXCH whose core mask names side channels where the core has its surround pair: the downmix into them is taken out of that pair.",
            b"".join(parts), rows(parts), [stream("DTS-ES", 48000, layout, "3/2", 6 * 1024, vbr=True)], [], crosscheck=ffmpeg_decodes)

    def bad(i):
        scale, second = {1: (10, {4: PLUS_55}), 2: (62, {4: PLUS_55}), 3: (55, {4: 64 + 62}), 4: (55, {12: PLUS_55})}.get(i, (55, {4: PLUS_55}))
        return [dict(xxch_set(i, 0x180, 2, (scale, [{3: PLUS_55}, second])), bad_crc=i == 5)]

    parts = xxch_coded_frames(bad, count=8)
    fixture("xxch-bad-fields", ".dts", "Eight core frames with XXCH, of which the second to sixth cannot be used: a scale code of 10 and one of 62, a coefficient code of 62, a downmix into a position nothing feeds and a channel set header that fails its CRC-16.",
            b"".join(parts), rows(parts), [stream("DTS-ES", 48000, layout, "3/2", 8 * 1024, vbr=True, lost=5120)], [("dts.reserved-value", "D.11"), ("dts.crc-mismatch", "channel set 1")], crosscheck=alone)

    refused = [
        ("xxch-nine-channels", "three channels to a 5.1 core, nine in all, which is more than is decoded", dict(sets_of=lambda i: [xxch_set(i, 0x1C0, 3)]), []),
        ("xxch-reserved-mask", "a speaker mask of bit 7 and the reserved bit 31: the core is decoded as without XXCH", dict(sets_of=lambda i: [xxch_set(i, 0x80000080, 2)], mask_bits=32),
         [("dts.reserved-value", "Table 6-22 reserves")]),
        ("xxch-core-mask", "a core speaker mask that names a back center the core has not: the core is decoded as without XXCH",
         dict(sets_of=lambda i: [xxch_set(i, 0x180, 2)], core_mask=0x7F), []),
        ("xxch-repeated-position", "a channel set that adds the side pair the core mask already names: the core is decoded as without XXCH",
         dict(sets_of=lambda i: [xxch_set(i, 0x600, 2)], core_mask=0x627), []),
        ("xxch-first-unreadable", "XXCH whose subframes cannot be read in any frame: the core is decoded, its channels still holding the downmix",
         dict(sets_of=pair, count=8, damaged=set(range(8))), [("dts.subframe-sync", "XXCH subframe 1")]),
        ("xxch-sets-change", "XXCH that has two channel sets in the third and sixth frames, which are gaps",
         dict(sets_of=lambda i: two(i) if i in (2, 5) else surrounds(i), count=8), []),
        ("xxch-mask-change", "XXCH whose last two frames add other speakers than the first, which are gaps",
         dict(sets_of=lambda i: [xxch_set(i, 0x180 if i < 4 else 0x600, 2)]), []),
    ]
    stated = {
        "xxch-nine-channels": ["front center", "front left", "front right", "side left", "side right", "back center", "back left", "back right", "LFE"],
        "xxch-reserved-mask": ["front center", "front left", "front right", "side left", "side right", "back left", "LFE"],
        "xxch-repeated-position": ["front center", "front left", "front right", "back left", "back right", "side left", "side right", "LFE"],
    }
    # The frames of these two that cannot be added to the stream's channels are lost.
    lost = {"xxch-sets-change": 2048, "xxch-mask-change": 2048}
    for name, holds, made, findings in refused:
        parts = xxch_coded_frames(**made)
        count = len(parts)
        # The stream states the speakers its XXCH names, whether or not they are decoded; a reserved position is none.
        speakers = stated.get(name, layout)
        fixture(name, ".dts", f"Core frames with {holds}.", b"".join(parts), rows(parts), [stream("DTS-ES", 48000, speakers, "3/2", count * 1024, vbr=True, lost=lost.get(name, 0))], findings, crosscheck=alone)

    core = xxch_coded_frames(surrounds)
    parts = []
    for frame in core:
        sets = []
        for base, channels in ((12, 5), (22, 2)):
            rows_of = []
            for ch in range(channels):
                row = dict(abits=[0] * 32, scale0=[0] * 32, scale1=[0] * 32, transient=[0] * 32, samples=[[] for _ in range(32)])
                subband = base + 2 * ch
                row["abits"][subband], row["scale0"][subband] = 15, 40
                row["samples"][subband] = [300, 300, -300, -300] * 4
                rows_of.append(row)
            sets.append(xbr_set([32] * channels, [2, 2], [rows_of, rows_of]))
        parts.append(xbr_unit(frame, sets, channels=8, mask=0x4F, tmode_used=0))
    fixture("xxch-xbr", ".dts", "Six core frames with XXCH, each followed by an extension substream with XBR that adds tones to the core's channels and to XXCH's pair.",
            b"".join(parts), rows(parts), [stream("DTS-HD High Resolution Audio", 48000, [*layout[:5], "LFE", "back left", "back right"], "3/2", 6 * 1024, vbr=True)], [], crosscheck=ffmpeg_decodes)


def patch_xch(frame, bit, width, value):
    """The frame with a field of XCh's audio header (Table 6-18) overwritten: bit counts from the sync word."""
    at = frame.rindex(bytes([0x5A, 0x5A, 0x5A, 0x5A]))
    length = len(frame) - at
    shift = length * 8 - bit - width
    word = int.from_bytes(frame[at:], "big")
    word = (word & ~(((1 << width) - 1) << shift)) | (value << shift)
    return frame[:at] + word.to_bytes(length, "big")


def build_xch_unreadable():
    """XCh that is found by its sync word and cannot be read, and the gaps and the end of a stream that waits for one that can be (DtsAnalysis.Xch)."""
    five = ["front center", "front left", "front right", "back left", "back right", "LFE"]
    alone = {"ffprobe": False, "decode": False, "libdca": False, "skip": {key: "ffmpeg and libdca treat a damaged XCh channel differently." for key in ("ffprobe", "decode", "libdca")}}

    def one(name, description, frames, streams, findings, gaps=()):
        parts = []
        spans = []
        at = 0
        for part in frames:
            if isinstance(part, int):
                parts.append(bytes([0x11]) * part)
            else:
                spans.append([at, len(part)])
                parts.append(part)
            at += len(parts[-1])
        fixture(name, ".dts", description, b"".join(parts), spans, streams, findings, crosscheck=alone, gaps=gaps)

    def six_one(count, lost=0):
        return stream("DTS-ES", 48000, SURROUND_6_1, "3/2", count * 1024, lost=lost)

    sync = ("dts.subframe-sync", "XCh subframe 1")
    one("xch-unreadable", "Six 6.1 frames whose XCh subframes all end with a wrong synchronization word: the core is decoded.", xch_tones(6, unreadable=range(6)), [six_one(6)], [sync])
    # SHUFF and BHUFF of XCh's audio header start 64 and 67 bits after its sync word, PCHS 46 bits after it.
    for name, field, bit, value, code in (("xch-unreadable-scales", "SHUFF 7", 64, 7, "dts.subframe-invalid"), ("xch-unreadable-bits", "BHUFF 7", 67, 7, "dts.subframe-invalid"),
                                          ("xch-unreadable-channels", "a PCHS of 2 channels", 46, 1, "dts.subframe-invalid")):
        reserved = [("dts.reserved-value", "")] + ([("dts.joint-source", "")] if name == "xch-unreadable-channels" else [])
        one(name, f"Six 6.1 frames whose XCh audio headers state {field}: the core is decoded.", [patch_xch(f, bit, 3, value) for f in xch_tones(6)], [six_one(6)], [(code, "XCh"), *reserved])
    one("xch-unreadable-start", "Eight 6.1 frames, the XCh subframes of the first two ending with a wrong synchronization word: one 6.1 stream, whose first two frames are not decoded.",
        xch_tones(8, unreadable=(0, 1)), [six_one(8)], [sync])
    one("xch-unreadable-middle", "Eight 6.1 frames, the XCh subframe of the fourth ending with a wrong synchronization word: that frame is not decoded.", xch_tones(8, unreadable=(3,)), [six_one(8)], [sync])
    one("xch-unreadable-four", "Eight 6.1 frames, the XCh subframes of the first four ending with a wrong synchronization word: the choice of the session still waits for the fifth.",
        xch_tones(8, unreadable=range(4)), [six_one(8)], [sync])
    frames = xch_tones(3, unreadable=range(3))
    one("xch-unreadable-short", "Three 6.1 frames, none of whose XCh can be read, which is fewer than the choice of the session waits for: the stream ends, and the core is decoded.", frames, [six_one(3)], [sync])
    frames = xch_tones(8, unreadable=range(8))
    for name, place, before in (("xch-unreadable-gaps", "between two of the frames it waits on", 3), ("xch-unreadable-late-gap", "between the last frame it waits on and the one that makes it", 4)):
        one(name, f"Eight 6.1 frames, none of whose XCh can be read, with 100 bytes that are no audio {place}: the choice of the session waits for four frames.",
            [*frames[:before], 100, *frames[before:]], [six_one(8)], [sync, ("dts.sync-lost", "100")], gaps=[[before * len(frames[0]), 100]])

    plain = xch_tones(3, plain=range(3))
    damaged = xch_tones(5)
    at = damaged[0].rindex(bytes([0x5A, 0x5A, 0x5A, 0x5A]))
    damaged[0] = damaged[0][:at] + bytes([0xA5]) + damaged[0][at + 1:]
    one("xch-begins-damaged", "Three 3/2 frames, then five 6.1 frames, the first of them with a damaged XCh sync word: two streams, and the change is at that frame.", plain + damaged,
        [stream("DTS", 48000, five, "3/2", 3 * 1024), six_one(5)], [("dts.stream-changed", "XCh follows"), ("dts.extension-missing", "XCh")])
    parts = xch_tones(4, transient=True)
    one("xch-figures", "Four 6.1 frames whose XCh channel reaches the 23rd subband, above the core's 16th, and has a transient: Coded Bandwidth and Block Switching count it.", parts, [six_one(4)], [])


def build_coded():
    """Core frames whose subframes have content (dts_coded.py): every coding of the samples, the scale factors and the bit allocation, with the figures the analyzer reports from them."""
    sel_a = [[0, 1, 0, 2, 1, 0, 3, 5, 7, 1], [1, 3, 2, 0, 3, 7, 7, 6, 2, 7]]
    adj = {(0, 0): 1, (0, 2): 2, (1, 3): 3, (1, 7): 1}

    def figures(frames, rate=48000):
        """The statistics fields the facts of the frames give: Coded Bandwidth and the subframes."""
        bands = [f.subbands for f in frames]
        hertz = lambda b: (b * rate + 32) // 64
        common = max(set(bands), key=lambda b: (bands.count(b), -b))
        read = sum(len(f.transient_mask) for f in frames)
        switched = sum(sum(f.transient_mask) for f in frames)
        return {"DTS/Statistics/Coded Bandwidth/Lowest": f"{hertz(min(bands))} Hz", "DTS/Statistics/Coded Bandwidth/Most Common": f"{hertz(common)} Hz",
                "DTS/Statistics/Coded Bandwidth/Highest": f"{hertz(max(bands))} Hz", "DTS/Statistics/Subframes Read": f"{read} subframes",
                "DTS/Statistics/Subframes with Block Switching": f"{switched} {'subframe' if switched == 1 else 'subframes'}"}

    def coded(name, description, count, form="16be", layout=STEREO, mode="2/0", rate=48000, extra=None, check=None, **options):
        options = {"coded": True, "rate": 29, **options}
        opts = [{**options, "seed": 1 + i} for i in range(count)]
        parts = [m.to_form(m.core_frame(**o), form) for o in opts]
        facts = [m.facts_of(**{k: v for k, v in o.items() if k not in ("rate", "size")}) for o in opts]
        fixture(name, ".dts", description, b"".join(parts), rows(parts), [stream("DTS", rate, layout, mode, count * 32 * (options.get("nblks", 15) + 1), vbr=True)], extra or [],
                fields=figures(facts, rate), crosscheck=check or cc())

    coded("subframes-huffman", "Three stereo core frames with Huffman codes everywhere: bit allocation (BHUFF 0 and 3), transient modes, scale factors (SHUFF 1 and 4), quantization indexes "
          "(SEL 0 to 6, block codes and no further encoding), ADJ, subband prediction, vector quantization from subband 28 (prediction modes only below it), two subframes of different lengths.", 3,
          subs=[30, 30], vqsub=[27, 27], bhuff=[0, 3], shuff=[1, 4], thuff=[2, 1], sel=sel_a, adj=adj, adpcm=True, ssc=[3, 1], nblks=31, scale_range=(5, 30))
    # The one file whose vector quantized subbands (the last three of 30, subbands 28 to 30 counted from 1) carry prediction modes. FILTS 0, no ADJ and no sum/difference coding, so libdca compares it.
    coded("subframes-prediction-vector-quantized", "Two stereo core frames with prediction modes set on the vector quantized subbands (28 to 30) as well as below them. The analyzer reads 5.6, Table 5-29 as applying no prediction there: "
          "the modes and their vector indexes are read and the subbands are the vectors times their scale factors. FFmpeg's decoder predicts on those subbands and differs.", 2,
          subs=[30, 30], vqsub=[27, 27], bhuff=[1, 0], shuff=[2, 3], thuff=[0, 1], sel=sel_a, adpcm=True, adpcm_vq=True, ssc=[2, 2], nblks=31, filts=0, scale_range=(5, 30))
    coded("subframes-linear", "Three stereo core frames with linear codes: 4-bit and 5-bit bit allocation, 6-bit and 7-bit scale factors, quantizers of up to 26 bits, a transient mode in one book.", 3,
          subs=[22, 30], vqsub=[21, 31], bhuff=[5, 6], shuff=[5, 6], thuff=[3, 0], sel=[[0] * 10, [1, 3, 3, 3, 3, 7, 7, 7, 7, 7]], ssc=[2, 2], nblks=31, scale_range=(5, 30))
    coded("subframes-five-one", "Three 3/2 core frames with an LFE channel of the 64 times interpolation, joint intensity coding (channels 4 and 5 copy channels 1 and 2 above their own bandwidth), "
          "a sync word after every subsubframe, dynamic range coefficients and four subframes of 2, 1, 3 and 2 subsubframes.", 3, check=cc(libdca=False, skip={"libdca": JOINT_INTENSITY_LIBDCA}), layout=SURROUND_5_1, mode="3/2",
          amode=9, lff=2, aspf=1, dynf=1, joinx=[0, 0, 0, 1, 2], subs=[30, 30, 30, 18, 18], vqsub=[27, 27, 27, 17, 17], bhuff=[1, 2, 5, 6, 0], shuff=[0, 2, 3, 4, 1], thuff=[0, 1, 2, 3, 0],
          sel=[sel_a[0], sel_a[1], sel_a[0], sel_a[1], sel_a[0]], ssc=[2, 1, 3, 2], nblks=63, extra=[], scale_range=(5, 30))
    # Without prediction or vector quantization, so that a decoder without the tables of Annex D.10 reconstructs them; scale factors below the range where a frame clips.
    coded("subframes-reconstruct-stereo", "Three stereo core frames that decoders reconstruct without Annex D.10's vectors: sum/difference front channels, Huffman bit allocation and quantization indexes, "
          "transient modes and ADJ, subframes of 3 and 1 subsubframes.", 3, subs=[30, 30], vqsub=[31, 31], sumf=1, bhuff=[1, 0], shuff=[2, 3], thuff=[0, 1], sel=sel_a, adj=adj, ssc=[3, 1], nblks=31,
          scale_range=(5, 30))
    # Sum and difference mix a pair over all its subbands, so each channel of it holds content up to the larger subband count of the two.
    coded("subframes-sum-difference-uneven", "Three 3/2 core frames with sum/difference front and surround channels whose two channels code different numbers of subbands (28 and 20 in front, 12 and 28 behind), "
          "without prediction or vector quantization.", 3, layout=SURROUND_5_1_LEFT_RIGHT[:5], mode="3/2", amode=9, sumf=1, sums=1, joinx=[0] * 5, subs=[30, 28, 20, 12, 28], vqsub=[30, 28, 20, 12, 28],
          bhuff=[1, 2, 5, 6, 0], shuff=[0, 2, 3, 4, 1], thuff=[0, 1, 2, 3, 0], sel=[sel_a[0], sel_a[1], sel_a[0], sel_a[1], sel_a[0]], ssc=[2, 2], nblks=31, scale_range=(5, 30))
    # The same frames with one and two zero bytes between them: one stream, and the decoded samples are those of the file without them.
    clean, manifest = FIXTURES["subframes-reconstruct-stereo.dts"]
    first, second, third = (clean[offset:offset + length] for offset, length in manifest["frames"])
    data = first + bytes(1) + second + bytes(2) + third
    fixture("zero-bytes-subframes", ".dts", "The three coded stereo frames of subframes-reconstruct-stereo with one zero byte after the first and two after the second: one stream, the "
            "zero bytes reported, and the decoded samples equal those of the file without them (no gap, nothing withheld).", data,
            [[0, len(first)], [len(first) + 1, len(second)], [len(first) + len(second) + 3, len(third)]], manifest["streams"],
            [("dts.zero-bytes-between-frames", "2 places")], fields=manifest["fields"], zero_bytes=[[len(first), 1], [len(first) + 1 + len(second), 2]],
            crosscheck=cc(ffprobe=False, skip={"ffprobe": "ffmpeg's parser counts the zero bytes into the packets around them."}))
    coded("subframes-reconstruct-five-one", "Three 3/2 core frames with an LFE channel of the 128 times interpolation, sum/difference front and surround channels, joint intensity coding (the surround "
          "channels copy the front ones above their own bandwidth), a sync word after every subsubframe and subframes of 2, 1, 3 and 2 subsubframes, without prediction or vector quantization.", 3,
          check=cc(libdca=False, skip={"libdca": JOINT_INTENSITY_LIBDCA}), layout=SURROUND_5_1, mode="3/2", amode=9, lff=1, aspf=1, sumf=1, sums=1, joinx=[0, 0, 0, 2, 3], subs=[30, 30, 30, 18, 18], vqsub=[31, 31, 31, 19, 19],
          bhuff=[1, 2, 5, 6, 0], shuff=[0, 2, 3, 4, 1], thuff=[0, 1, 2, 3, 0], sel=[sel_a[0], sel_a[1], sel_a[0], sel_a[1], sel_a[0]], ssc=[2, 1, 3, 2], nblks=63, scale_range=(5, 30))
    coded("14le-subframes", "Two stereo core frames with coded subframes in the 14-bit little endian form.", 2, form="14le", subs=[30, 30], vqsub=[27, 27], bhuff=[1, 0], shuff=[2, 3], thuff=[0, 1],
          sel=sel_a, ssc=[2, 2], nblks=31, size=1400, scale_range=(5, 30))
    # The two quantizer books whose tables the specification's PDF gets wrong (development.md): D65 stops at level -30, which leaves levels 31, -31, 32 and -32 to be derived, and D129 lists level 37 twice.
    probe = dict(layout=["front center"], mode="1/0", amode=0, nch=1, subs=[0], vqsub=[31], joinx=[0], thuff=[0], shuff=[5], bhuff=[5], ssc=[2], nblks=15, filts=0, scale_range=(40, 40),
                 check=cc())
    coded("subframes-quantizer-d65", "Three mono core frames whose first subband codes quantization indexes 31, -31, 32 and -32 with the book D65 (ABITS 9, SEL 3), the levels the PDF's table leaves out.", 3,
          sel=[[0, 0, 0, 0, 0, 0, 0, 0, 3, 0]], probe=(9, [31, -31, 32, -32]), **probe)
    coded("subframes-quantizer-d129", "Three mono core frames whose first subband codes quantization indexes 37, -37, 36 and -36 with the book D129 (ABITS 10, SEL 3), where the PDF lists 37 twice.", 3,
          sel=[[0, 0, 0, 0, 0, 0, 0, 0, 0, 3]], probe=(10, [37, -37, 36, -36]), **probe)
    build_joint(probe_cc=cc(libdca=False, skip={"libdca": JOINT_INTENSITY_LIBDCA}))
    # The damage the walk finds in subframes (5.5, 5.6).
    parts = run(3, "16be", 512) + [core("16be", 512, dsync=0xFFFE)] + run(2, "16be", 512)
    fixture("subframe-sync", ".dts", "Six stereo core frames, the fourth with 0xFFFE at the end of its subframe where 5.6 puts 0xFFFF.", b"".join(parts), rows(parts),
            [stream("DTS", 48000, STEREO, "2/0", 6 * 512)], [("dts.subframe-sync", "does not end with the word 0xFFFF")],
            crosscheck=cc(decode=False, libdca=False, skip={"decode": "ffmpeg rejects the frame ('DSYNC check failed')", "libdca": "libdca's reading of the damaged frame says nothing"}))
    # A frame whose FSIZE ends it inside its second subframe.
    short = m.core_frame(coded=True, rate=29, fsize=95)[:96]
    parts = run(2, "16be", 512) + [short] + run(2, "16be", 512)
    fixture("subframe-overrun", ".dts", "Five stereo core frames, the third of 96 bytes (FSIZE 95): its subframes run past its end.", b"".join(parts), [[0, 512], [512, 512], [1024, 96], [1120, 512], [1632, 512]],
            [stream("DTS", 48000, STEREO, "2/0", 5 * 512, vbr=True)], [("dts.subframe-overrun", "the data ends inside it")],
            crosscheck=cc(ffprobe=False, decode=False, libdca=False, skip={"ffprobe": "ffmpeg's parser sizes the frames from the sync words it finds, so its packets differ from the short frame's", "decode": "ffmpeg rejects the short frame ('Invalid data found when processing input')", "libdca": "libdca's reading of the damaged frame says nothing"}))
    parts = run(3, "16be", 512, bhuff=[6, 6], invalid_abits=True)
    fixture("subframe-invalid", ".dts", "Three stereo core frames whose first subband of the first channel has ABITS 31, which Table 5-26 marks invalid.", b"".join(parts), rows(parts),
            [stream("DTS", 48000, STEREO, "2/0", 3 * 512)], [("dts.subframe-invalid", "ABITS 31 is invalid")],
            crosscheck=cc(ffprobe=False, decode=False, libdca=False, skip={"ffprobe": "ffmpeg finds no stream parameters in frames whose first quantizer is invalid", "decode": "ffmpeg rejects the invalid quantizer", "libdca": "libdca's reading of the damaged frame says nothing"}))
    parts = run(3, "16be", 512, psc=1)
    fixture("subframe-partial", ".dts", "Three stereo core frames whose subframe says it has a partial subsubframe (PSC 1), whose coding 5.5.1 does not give.", b"".join(parts), rows(parts),
            [stream("DTS", 48000, STEREO, "2/0", 3 * 512)], [("dts.subframe-partial", "PSC is 1")],
            crosscheck=cc(libdca=False, skip={"libdca": "libdca's reading of a partial subsubframe says nothing: the specification gives none"}))


def build_invalid_fields():
    same6 = [[i * 512, 512] for i in range(6)]
    parts = [core(ftype=1, short=5), core(nblks=19), core(subfs=3), core(**channels(3, amode=2)), core(subs=[31, 31]), core(joinx=[1, 0])]
    data = b"".join(parts)
    fixture("invalid-core-fields", ".dts", "Six stereo core frames, each with one invalid field: SHORT 5 in a normal frame, 20 blocks, 4 subframes for 16 blocks, "
            "3 primary channels for 2/0, 33 active subbands, and a joint source that comes after its channel.", data, same6,
            [stream("DTS", 48000, STEREO, "2/0", 5 * 512 + 640, vbr=True)],
            [("dts.frame-type", "SHORT is 5"), ("dts.block-count", "20 blocks"), ("dts.subframe-count", "4 subframes"), ("dts.channel-count", "3 primary channels"),
             ("dts.subband-count", "33 active subbands"), ("dts.joint-source", "channel 1 copies channel 1"),
             ("dts.subframe-sync", "does not end with the word 0xFFFF")],
            crosscheck=cc(ffprobe_packets=False, decode=False, decode_errors=INVALID_FIELDS_ERRORS, libdca=False, skip={"ffprobe_packets": "ffmpeg's parser takes a sync word as a frame only when the bits after it are those of a normal frame, FTYPE 1 and SHORT 31 (dca_parser.c, IS_CORE_MARKER), so it skips the first frame and reports the first packet at position 0", "decode": "ffmpeg rejects five of the six frames, each with its own error (decode_errors), and accepts the joint source after its channel", "libdca": "libdca reads the frames with 3 primary channels, 33 subbands and the others as it can; its reading of invalid fields says nothing"}))
    # An extension the header announces and the frame does not hold.
    parts = run(4, "16be", 512, ext_id=0, ext=1)
    data = b"".join(parts)
    fixture("extension-missing", ".dts", "Four stereo core frames whose header says an XCh extension follows, with no sync word where its size would put it.", data,
            rows(parts), [stream("DTS", 48000, STEREO, "2/0", 4 * 512)], [("dts.extension-missing", "XCh")],
            crosscheck=cc(decode=False, decode_error="XCH sync word not found", skip={"decode": "ffmpeg looks for the XCh sync word as the frame's header says and rejects the frame without it ('XCH sync word not found')"}))
    return build_substream_damage()


def build_substream_damage():
    def unit(assets, core_size=512, **options):
        return m.core_frame(size=core_size) + m.exss([dict(a) for a in assets], **options)

    asset = dict(components=["core", "xll"], sizes={"core": 96, "xll": 64}, channels=2, mask=0x02)
    name = "DTS-HD Master Audio"

    parts = [unit([asset], bad_crc=True) for _ in range(4)]
    data = b"".join(parts)
    fixture("exss-bad-crc", ".dts", "Four units whose extension substream header CRC is wrong.", data, rows(parts),
            [stream(name, 48000, STEREO, "2/0", 4 * 512, vbr=True)], [("dts.crc-mismatch", "CRC")],
            crosscheck=cc_lossless(decode=False, decode_error="Invalid EXSS header checksum", skip={"decode": "ffmpeg checks the extension substream header's CRC-16 and rejects it ('Invalid EXSS header checksum'); its parser names the profile from the asset descriptor without that check (dca_parser.c)"}))
    broken = dict(asset, bad_sync=["xll"])
    parts = [unit([broken]) for _ in range(4)]
    data = b"".join(parts)
    fixture("exss-bad-component-sync", ".dts", "Four units whose lossless component does not start with its sync word.", data, rows(parts),
            [stream(name, 48000, STEREO, "2/0", 4 * 512, vbr=True)], [("dts.component-sync", "sync word")],
            crosscheck=cc(ffprobe_profile=False, skip={"ffprobe_profile": PROFILE_STUB}))
    two = [dict(components=["core", "xll"], sizes={"core": 96, "xll": 64}, channels=2, mask=0x02, index=0),
           dict(mode=2, channels=2, mask=0x02, index=1)]
    parts = [unit(two) for _ in range(4)]
    data = b"".join(parts)
    fixture("exss-two-assets", ".dts", "Four units whose extension substream holds two assets: a core with a lossless component, and a low bit rate one.", data, rows(parts),
            [stream(name, 48000, STEREO, "2/0", 4 * 512, vbr=True)], [],
            fields={"DTS/Statistics/Audio Assets": "2 assets"},
            crosscheck=cc(ffprobe_profile=False, skip={"ffprobe_profile": PROFILE_STUB}))
    parts = [unit([asset], wide=True) for _ in range(4)]
    data = b"".join(parts)
    fixture("exss-wide-header", ".dts", "Four units whose extension substream uses the wide header form (12-bit header size, 20-bit sizes).", data, rows(parts),
            [stream(name, 48000, STEREO, "2/0", 4 * 512, vbr=True)], [],
            crosscheck=cc_lossless())
    aux = dict(mode=3, sizes={"aux": 32}, data_pad=32, channels=2, mask=0x02)
    parts = [unit([aux]) for _ in range(4)]
    data = b"".join(parts)
    fixture("exss-auxiliary-asset", ".dts", "Four units whose extension substream holds an asset with coding mode 3, auxiliary.", data, rows(parts),
            [stream("DTS", 48000, STEREO, "2/0", 4 * 512)], [("dts.coding-mode-auxiliary", "coding mode 3")],
            crosscheck=cc(ffprobe_profile=False, skip={"ffprobe_profile": "ffmpeg reads no component of the auxiliary asset and leaves the profile DTS (coding mode 3 sets no extension mask)"}))
    parts = [unit([dict(asset, size_field=4)]) for _ in range(4)]
    data = b"".join(parts)
    fixture("exss-descriptor-overrun", ".dts", "Four units whose asset descriptor gives a size of 4 bytes, less than its fields take.", data, rows(parts),
            [stream(name, 48000, STEREO, "2/0", 4 * 512, vbr=True)], [("dts.asset-descriptor-overrun", "4 bytes")],
            crosscheck=cc(ffprobe_profile=False, decode=False, decode_error="Read past end of EXSS asset descriptor", skip={"ffprobe_profile": PROFILE_STUB, "decode": "ffmpeg rejects the descriptor whose fields run past its size ('Read past end of EXSS asset descriptor')"}))
    parts = [m.core_frame(size=512) + m.exss([dict(asset)], size=72)[:72] for _ in range(4)]
    data = b"".join(parts)
    fixture("exss-sizes-overrun", ".dts", "Four units whose extension substream is 72 bytes long, less than its header and the sizes of its assets' components add up to.", data,
            rows(parts), [stream(name, 48000, STEREO, "2/0", 4 * 512, vbr=True)], [("dts.substream-overrun", "more than the substream's")],
            crosscheck=cc(ffprobe_profile=False, decode=False, decode_error="EXSS asset out of bounds", skip={"ffprobe_profile": PROFILE_STUB, "decode": "ffmpeg rejects the assets' sizes that add up to more than the substream ('EXSS asset out of bounds')"}))
    short_core = m.core_frame(size=512, sync=m.SYNC_EXSS_CORE)[:20]
    stub = dict(components=["core"], sizes={"core": 20}, raw={"core": short_core}, channels=2, mask=0x02)
    parts = [unit([stub]) for _ in range(4)]
    data = b"".join(parts)
    fixture("exss-core-header-overrun", ".dts", "Four units whose extension substream holds a core component of 20 bytes, so the core frame ends inside its header.", data, rows(parts),
            [stream("DTS", 48000, STEREO, "2/0", 4 * 512, lost=4 * 512)], [("dts.header-overrun", "core frame ends inside its header")],
            crosscheck=cc(ffprobe_profile=False, skip={"ffprobe_profile": PROFILE_STUB}))
    # The last substream declares more bytes than the file has.
    whole = unit([asset])
    over = (m.core_frame(size=512) + m.exss([dict(asset)], size=2000))[:512 + 150]
    data = whole * 3 + over
    fixture("exss-overrun", ".dts", "Three units and a fourth whose extension substream declares 2,000 bytes but the file ends 150 bytes into it.", data,
            [[i * len(whole), len(whole)] for i in range(3)] + [[3 * len(whole), len(data) - 3 * len(whole)]],
            [stream(name, 48000, STEREO, "2/0", 4 * 512, vbr=True, lost=512)], [("dts.frame-truncated", "The last frame")],
            crosscheck=cc_lossless(decode=False, decode_errors={**{str(i * len(whole)): None for i in range(3)}, str(3 * len(whole)): "Packet too short for EXSS frame"}, skip={"decode": "the last packet is cut inside its extension substream, which ffmpeg rejects ('Packet too short for EXSS frame'); the packets before it decode"}))
    return build_mp4()


def sample_rows(track, chunks):
    rows_out = []
    for chunk, start in zip(track.chunks(), chunks[0]):
        at = start
        for sample in chunk:
            rows_out.append([at, len(sample)])
            at += len(sample)
    return rows_out


def build_mp4():
    frames = [m.core_frame(size=512) for _ in range(6)]
    skip = {"libdca": "libdca reads raw DTS only."}

    def movie(ddts, samples=frames):
        entry = mp4.mp4a(2, 48000, mp4.box("ddts", ddts), format=b"dtsc")
        track = mp4.Track(1, samples, 48000, 2, entry, durations=[512] * len(samples))
        data, boxes, chunks = mp4.movie([track])
        return data, [[p, o, s] for p, o, s in boxes], sample_rows(track, chunks)

    data, boxes, rows_ = movie(m.ddts(48000, 384000, 384000, duration=0, construction=1, core_layout=2, core_size=512))
    fixture("mp4-dtsc", ".mp4", "Six stereo core frames in MP4 with a dtsc sample entry and a ddts box that matches them.", data, rows_,
            [stream("DTS", 48000, STEREO, "2/0", 6 * 512)], [], fmt="MP4", boxes=boxes,
            fields={"MP4/moov/trak/mdia/minf/stbl/stsd/dtsc/ddts/Core Size": "512 bytes"},
            crosscheck=cc(libdca=False, skip=skip))
    # DTS-ES (a 3/2 core with an XCh extension for the back center) with a chan atom of the Core Audio tag EAC_6_0_A (L C R Ls Rs Cs): this project names the surround pair
    # beside a back center side, for such a tag as for the stream, so the two agree and there is no finding.
    xch_frames = [m.core_frame(size=1024, amode=9, nch=5, ext_id=0, ext=1, extensions=[m.xch(p=m.defaults())], subs=[30] * 5, vqsub=[31] * 5, joinx=[0] * 5,
                               thuff=[0] * 5, shuff=[6] * 5, bhuff=[5] * 5, sel=[[1, 3, 3, 3, 3, 7, 7, 7, 7, 7] for _ in range(5)]) for _ in range(4)]
    entry = mp4.mp4a(6, 48000, mp4.box("ddts", m.ddts(48000, 768000, 768000, duration=0, construction=2, core_layout=9, core_size=1024, layout=0x000F)), mp4.chan((155 << 16) | 6), format=b"dtsc")
    track = mp4.Track(1, xch_frames, 48000, 6, entry, durations=[512] * len(xch_frames))
    data, boxes, chunks = mp4.movie([track])
    fixture("mp4-dtsc-xch-chan", ".mp4", "Four DTS-ES frames (3/2 core with an XCh extension for a back center, 6.0) in MP4 with a chan atom whose layout tag is EAC_6_0_A (L C R Ls Rs Cs): "
            "both name the surround pair side left and side right, so there is no finding. The ddts box states 6 channels with ChannelLayout 0x000F (the value for which FFmpeg counts six channels and takes the chan atom into account).", data, sample_rows(track, chunks),
            [stream("DTS-ES", 48000, SURROUND_6_0, "3/2", 4 * 512)], [], fmt="MP4", boxes=[[p_, o, s_] for p_, o, s_ in boxes],
            crosscheck=cc(libdca=False, skip=skip))
    data, boxes, rows_ = movie(m.ddts(96000, 1000000, 500000, depth=16, duration=1, construction=5, core_lfe=1, core_layout=9, core_size=700, reserved=3))
    fixture("mp4-ddts-differs", ".mp4", "Six stereo core frames in MP4 whose ddts box gives 96 kHz, another frame duration, stream construction, LFE flag, layout and size, and sets reserved bits.",
            data, rows_, [stream("DTS", 48000, STEREO, "2/0", 6 * 512)],
            [("dts.config-differs", "DTSSamplingFrequency"), ("dts.config-differs", "FrameDuration"), ("dts.config-differs", "StreamConstruction"),
             ("dts.config-differs", "CoreLFEPresent"), ("dts.config-differs", "CoreLayout"), ("dts.config-differs", "CoreSize"), ("dts.config-differs", "avgBitrate"),
             ("dts.config-reserved", "Reserved bits")],
            fmt="MP4", boxes=boxes, crosscheck=cc(libdca=False, skip=skip))
    data, boxes, rows_ = movie(m.ddts(48000, 384000, 384000, construction=1, core_layout=2, core_size=512)[:12])
    fixture("mp4-ddts-truncated", ".mp4", "Six stereo core frames in MP4 whose ddts box ends after 12 bytes, inside its fields.", data, rows_,
            [stream("DTS", 48000, STEREO, "2/0", 6 * 512)], [("dts.config-truncated", "ends inside a field")], fmt="MP4", boxes=boxes,
            crosscheck=cc(libdca=False, skip=skip))
    samples = [frames[0] + bytes(range(1, 9))] + frames[1:]
    data, boxes, rows_ = movie(m.ddts(48000, 384000, 384000, core_layout=2, core_size=512), samples)
    fixture("mp4-sample-not-frame", ".mp4", "Six stereo core frames in MP4, the first sample followed by eight bytes that are no frame.", data,
            [[o, 512] for o, _ in rows_], [stream("DTS", 48000, STEREO, "2/0", 6 * 512)], [("dts.sample-not-frame", "no core frame")],
            gaps=[(rows_[0][0] + 512, 8)], fmt="MP4", boxes=boxes, crosscheck=cc(libdca=False, ffprobe_packets=[list(r) for r in rows_],
                          ffprobe_packets_reason="an MP4 file's packets are its samples, here the frame and the 8 bytes after it",
                          skip=skip))
    return build_review()


def derive(source, form, name, what):
    """The fixture `source` with every frame written in another form of the stream (m.to_form), under a new name: the same findings, streams and
    cross-checks, the frames at the offsets the form's lengths give."""
    data, manifest = FIXTURES[source + ".dts"]
    parts = [m.to_form(data[offset:offset + length], form) for offset, length in manifest["frames"]]
    assert not manifest["gaps"]
    derived = copy.deepcopy(manifest)
    derived["description"] = f"{manifest['description'].rstrip('.')}, written in {what}."
    derived["frames"] = rows(parts)
    derived["length"] = sum(len(part) for part in parts)
    derived["crosscheck"].pop("decode_errors", None)
    if form.startswith("14") and any(offset % 4 for offset, _ in derived["frames"]):
        derived["crosscheck"]["libdca"] = False
        derived["crosscheck"].setdefault("skip", {})["libdca"] = "libdca (dca_frames, 0.0.7) does not find a 14-bit frame that starts at an offset that is not a multiple of 4: its bitstream reader works on 32-bit words"
    FIXTURES[name + ".dts"] = (b"".join(parts), derived)


FORM_NAMES = {"16le": "16-bit words, little endian", "14be": "14-bit words, big endian", "14le": "14-bit words, little endian"}


def build_review():
    five = dict(components=["core", "xll"], sizes={"core": 96, "xll": 64}, channels=2, mask=0x02)
    name = "DTS-HD Master Audio"

    def unit(assets, core_size=512, **options):
        return m.core_frame(size=core_size) + m.exss([dict(a) for a in assets], **options)

    # Sizes that end inside a 16-bit word (7.5.1 aligns only what follows a core frame to 32 bits).
    for form, label, size, frame in (("16be", "core-odd-size-16be", 1001, 1001), ("16le", "core-odd-size-16le", 1001, 1002),
                                     ("14be", "core-odd-size-14be", 1000, 1144), ("14le", "core-odd-size-14le", 1000, 1144)):
        parts = [core(form, size) for _ in range(3)]
        assert all(len(part) == frame for part in parts)
        fixture(label, ".dts", f"Three stereo core frames whose FSIZE + 1 is {size}, which does not end on a whole {'16-bit' if form.startswith('16') else '14-bit'} word, in {FORM_NAMES.get(form, '16-bit words, big endian')}: each takes {frame} bytes in the file.",
                b"".join(parts), rows(parts), [stream("DTS", 48000, STEREO, "2/0", 3 * 512)], [], crosscheck=cc())

    # 7.5.1: one to three null bytes align the next sync word to 32 bits.
    parts = [m.core_frame(size=1001) + bytes(3) for _ in range(3)]
    fixture("core-padded", ".dts", "Three stereo core frames of 1,001 bytes, each followed by the three null bytes that align the next sync word to 32 bits.", b"".join(parts), rows(parts),
            [stream("DTS", 48000, STEREO, "2/0", 3 * 512)], [], crosscheck=cc())
    parts = [m.core_frame(size=1001) + bytes(3) + m.exss([dict(five)]) for _ in range(3)]
    parts = [part + bytes(-len(part) % 4) for part in parts]
    fixture("exss-padded", ".dts", "Three units of a core frame of 1,001 bytes, three null bytes, a lossless extension substream and the null bytes that align the next sync word.", b"".join(parts), rows(parts),
            [stream(name, 48000, STEREO, "2/0", 3 * 512, vbr=True)], [],
            crosscheck=cc_lossless())
    parts = [m.core_frame(size=1001) + m.exss([dict(five)]) for _ in range(3)]
    fixture("exss-misaligned", ".dts", "Three units of a core frame of 1,001 bytes followed at once by an extension substream, whose sync word is then not on a 32-bit boundary.", b"".join(parts), rows(parts),
            [stream("DTS", 48000, STEREO, "2/0", 3 * 512)], [("dts.substream-misaligned", "3 bytes before the boundary")],
            crosscheck=cc())

    # An extension substream's sync word after the last frame, with a header that states 4,096 bytes and a CRC-16 that fails.
    header = ((0x64582025 << 43) | (1 << 32) | (4095 << 20) | 0xFFFFF) << 5
    flood = header.to_bytes(10, "big") + bytes(6)
    frames = [m.core_frame(size=512) for _ in range(3)]
    data = b"".join(frames) + flood * 2
    fixture("trailing-substream-sync", ".dts", "Three stereo core frames, then two extension substream sync words with headers that state 4,096 bytes and fail their CRC-16.", data, rows(frames),
            [stream("DTS", 48000, STEREO, "2/0", 3 * 512)], [("dts.trailing-data", "32 bytes after the last frame")], gaps=[(1536, 32)],
            crosscheck=cc(ffprobe=False, decode=False, skip={"ffprobe": "ffmpeg's parser takes the bytes after the last frame into its last packet",
                                                              "decode": "ffmpeg's last packet holds the bytes after the last frame, which its decoder reads as an extension substream and rejects for its header CRC-16 ('Invalid EXSS header checksum')"}))

    # Findings on groups of fields, whose nodes differ between the forms.
    parts = [unit([dict(five, asset_size=60)]) for _ in range(2)]
    fixture("exss-assets-overrun", ".dts", "Two units whose asset has a size of 60 bytes, less than its core and lossless components add up to.", b"".join(parts), rows(parts),
            [stream(name, 48000, STEREO, "2/0", 2 * 512, vbr=True)], [("dts.substream-overrun", "asset 1's components add up to 160 bytes, more than the 60")],
            crosscheck=cc(ffprobe_profile=False, decode=False, decode_error="Invalid extension size in EXSS asset descriptor", skip={"ffprobe_profile": PROFILE_STUB, "decode": "ffmpeg rejects the asset whose size is less than its components ('Invalid extension size in EXSS asset descriptor')"}))
    stub = dict(components=["core", "xll"], sizes={"core": 96, "xll": 8}, raw={"xll": m.SYNC_XLL.to_bytes(4, "big") + bytes(4)}, channels=2, mask=0x02)
    parts = [unit([stub]) for _ in range(2)]
    fixture("exss-component-header-overrun", ".dts", "Two units whose lossless component is its sync word and four bytes, so the data ends inside its header.", b"".join(parts), rows(parts),
            [stream(name, 48000, STEREO, "2/0", 2 * 512, vbr=True, lost=2 * 512)], [("dts.header-overrun", "ends inside the XLL component's header")],
            crosscheck=cc(ffprobe_profile=False, decode=False, decode_error="Invalid XLL common header checksum", skip={"ffprobe_profile": PROFILE_STUB, "decode": XLL_STUB}))
    parts = [m.core_frame(size=1024, amode=9, nch=5, ext_id=6, ext=1, extensions=[m.xxch_overrun()], subs=[30] * 5, vqsub=[31] * 5, joinx=[0] * 5, thuff=[0] * 5,
                          shuff=[6] * 5, bhuff=[5] * 5, sel=[[1, 3, 3, 3, 3, 7, 7, 7, 7, 7] for _ in range(5)]) for _ in range(2)]
    fixture("xxch-header-overrun", ".dts", "Two 3/2 core frames with an XXCH extension of 12 bytes, whose header CRC-16 holds and whose fields need more bits than it has.", b"".join(parts), rows(parts),
            [stream("DTS-ES", 48000, SURROUND_5_1[:5], "3/2", 2 * 512, lost=2 * 512)], [("dts.header-overrun", "ends inside the XXCH extension's header")],
            crosscheck=cc(ffprobe_profile=False, libdca_channels=5, skip={"ffprobe_profile": "ffmpeg's decoder names the profile DTS-ES only when it has decoded the extension, which is cut short here"}))

    # A bad CRC-16 in the header of XXCH in the core, of XBR in a substream.
    ext_options = dict(amode=9, lff=2, ext=1, ext_id=6)
    p = m.defaults(amode=9, lff=2)
    parts = [m.core_frame(size=1024, extensions=[m.xxch(chsets=((2, 0x180),), core_mask=0x3F, bad_crc=(i == 1), crc_chset=True, p=p)], **ext_options) for i in range(3)]
    fixture("xxch-bad-crc", ".dts", "Three 3/2 core frames with an LFE channel and an XXCH extension whose frame header CRC-16 fails in the second.", b"".join(parts), rows(parts),
            [stream("DTS-ES", 48000, SURROUND_5_1_WITH_REAR, "3/2", 3 * 512)],
            [("dts.subframe-sync", "XXCH subframe 1"), ("dts.crc-mismatch", "XXCH frame header's CRC-16")], fields={"DTS/Statistics/Failed Frame Checksums": "1 frame"},
            crosscheck=cc(ffprobe=False, decode=False, decode_errors={"0": "DSYNC check failed", "1024": "XXCH sync word not found", "2048": "DSYNC check failed"}, libdca_channels=6,
                          skip={"ffprobe": "ffmpeg's decoder rejects the XXCH stub, whose channel set data is filler ('DSYNC check failed')",
                                "decode": "The XXCH channel set data is filler, which ffmpeg rejects at its DSYNC check; the frame whose header CRC-16 fails is not an XXCH frame to it at all ('XXCH sync word not found'), where the analyzer keeps the extension and reports dts.crc-mismatch"}))
    parts = [m.core_frame(size=512) + m.exss([dict(components=["xbr"], channels=2, mask=0x02, component_options={"xbr": {"bad_crc": True}})]) for _ in range(3)]
    fixture("xbr-bad-crc", ".dts", "Three units whose extension substream has an XBR component with a frame header CRC-16 that fails.", b"".join(parts), rows(parts),
            [stream("DTS-HD High Resolution Audio", 48000, STEREO, "2/0", 3 * 512)], [("dts.crc-mismatch", "XBR frame header's CRC-16")], fields={"DTS/Statistics/Failed Frame Checksums": "3 frames"},
            crosscheck=cc(ffprobe_profile=False, decode=False, decode_error="Invalid XBR frame header checksum", skip={"ffprobe_profile": PROFILE_STUB, "decode": "ffmpeg rejects the XBR frame header whose CRC-16 fails ('Invalid XBR frame header checksum')"}))

    # Profile precedence and the delivered sampling frequency.
    parts = [unit([dict(components=["lbr", "xll"], channels=2, mask=0x02)]) for _ in range(3)]
    fixture("exss-lbr-and-xll", ".dts", "Three units of a core frame and an extension substream whose asset has both a low bit rate (LBR) and a lossless (XLL) component.", b"".join(parts), rows(parts),
            [stream("DTS Express", 48000, STEREO, "2/0", 3 * 512, vbr=True)], [],
            crosscheck=cc_lossless(ffprobe_profile=False, skip={"ffprobe_profile": "ffmpeg's parser names a core with an extension substream by its XLL component first (dca_parser.c), so ffprobe reads DTS-HD MA where the analyzer names the stream by LBR first, as ffmpeg's decoder does, which the stub LBR component does not allow it to confirm"}))
    parts = [unit([dict(five, max_rate=96000)]) for _ in range(3)]
    fixture("exss-lossless-96k", ".dts", "Three units of a 48 kHz core frame and an extension substream whose lossless asset names 96 kHz as its highest sampling frequency.", b"".join(parts), rows(parts),
            [stream(name, 96000, STEREO, "2/0", 3 * 1024, vbr=True)], [], fields={"DTS/Statistics/Core Sample Rate": "48000 Hz", "DTS/Statistics/Extension Sample Rate": "96000 Hz"},
            crosscheck=cc_lossless())

    # RATE 31, which 5.6 uses for lossless streams; termination frames in every form.
    parts = run(4, "16be", 512, rate=31)
    fixture("rate-lossless", ".dts", "Four stereo core frames with RATE 31, which Table 5-7 does not list and 5.6 uses to select the lossless step-size table.", b"".join(parts), rows(parts),
            [stream("DTS", 48000, STEREO, "2/0", 4 * 512, vbr=True)], [("dts.rate-lossless", "RATE is 31")], crosscheck={"ffprobe": True, "decode": True, "libdca": True})
    for form, size in (("16be", 512), ("16le", 512), ("14be", 504), ("14le", 504)):
        parts = [core(form, size) for _ in range(3)] + [core(form, size, ftype=0, short=10, nblks=7)]
        label = {"16be": "16-bit words, big endian"}.get(form, FORM_NAMES.get(form))
        fixture(f"termination-{form}", ".dts", f"Three stereo core frames and a termination frame of 8 blocks, in {label}.", b"".join(parts), rows(parts),
                [stream("DTS", 48000, STEREO, "2/0", 3 * 512 + 256, vbr=True)], [], fields={"DTS/Statistics/Termination Frames": "1 frame"},
                crosscheck=cc(ffprobe_packets=False, decode_errors={str(rows(parts)[3][0]): "Deficit samples are not supported"}, decode=False, libdca=False,
                              skip={"ffprobe_packets": "ffmpeg's parser takes a sync word as a frame only when the bits after it are those of a normal frame, FTYPE 1 and SHORT 31 (dca_parser.c, IS_CORE_MARKER), so the termination frame is part of the packet before it",
                                    "decode": "ffmpeg's decoder rejects termination frames in every form (dca.c: 'Deficit samples are not supported')",
                                    "libdca": "libdca's sync search reads FTYPE 1 and SHORT 31 in the 14-bit forms and its tool stops at a frame it rejects"}))

    # Table 5-4's arrangements above 9, which FFmpeg and libdca reject; the labels rest on the table alone.
    nine = "ffmpeg (dca.c, DCA_AMODE_COUNT is 10: 'Unsupported audio channel arrangement') and libdca (arrangements up to 9) reject AMODE 10 to 15; the channels and layout in this manifest rest on ETSI TS 102 114 Table 5-4 alone, with no tool to confirm them"
    layouts = {
        10: ("4/2", ["front left of center", "front right of center", "front left", "front right", "back left", "back right"]),
        11: ("3/2 (overhead)", ["front center", "front left", "front right", "back left", "back right", "top center"]),
        12: ("3/3", ["front center", "back center", "front left", "front right", "back left", "back right"]),
        13: ("5/2", ["front left of center", "front center", "front right of center", "front left", "front right", "back left", "back right"]),
        14: ("4/4", ["front left of center", "front right of center", "front left", "front right", "discrete", "discrete", "discrete", "discrete"]),
        15: ("5/3", ["front left of center", "front center", "front right of center", "front left", "front right", "side left", "back center", "side right"]),
    }
    for amode, (mode, layout) in layouts.items():
        parts = run(2, "16be", 1024, amode=amode)
        fixture(f"amode-{amode}", ".dts", f"Two core frames with AMODE {amode}, which Table 5-4 lists with {len(layout)} channels.", b"".join(parts), rows(parts),
                [stream("DTS", 48000, layout, mode, 2 * 512)], [], crosscheck=cc(ffprobe=False, decode=False, libdca=False, skip={"ffprobe": nine, "decode": nine, "libdca": nine}))

    # The same damage in the little endian and 14-bit forms, where a group of fields covers other bytes than a field.
    for source in ("exss-lossless", "exss-bad-crc", "exss-bad-component-sync", "exss-descriptor-overrun", "exss-sizes-overrun", "exss-core-header-overrun",
                   "exss-two-assets", "exss-assets-overrun", "exss-component-header-overrun", "exss-auxiliary-asset", "exss-high-resolution"):
        derive(source, "16le", source.replace("exss-", "le16-exss-"), FORM_NAMES["16le"])
    for source in ("xch", "x96", "xxch", "extension-missing", "xxch-header-overrun"):
        for form in ("16le", "14be", "14le"):
            derive(source, form, f"{form}-{source}", FORM_NAMES[form])
    return None


def build_gate2():
    """Static fields carried over between extension substreams (7.5.2), an XXCH speaker mask too narrow for its channel sets, and encoder claims that agree."""
    name = "DTS-HD Master Audio"

    def unit(asset, static, **options):
        return m.core_frame(size=512) + m.exss([dict(asset)], static=static, **options)

    # 7.5.2: where bStaticFieldsPresent is 0 the header omits the static fields, and they keep the values of the last header that had them.
    # ffmpeg, run as a program, keeps them between frames, so its decoder plays every unit as the lossless stream the first one describes.
    asset = dict(components=["core", "xll"], sizes={"core": 96, "xll": 64}, channels=2, mask=0x02)
    parts = [unit(asset, static=i == 0) for i in range(4)]
    fixture("exss-static-first-only", ".dts", "Four units of a stereo core frame and an extension substream with a lossless asset, of which only the first states the static fields.",
            b"".join(parts), rows(parts), [stream(name, 48000, STEREO, "2/0", 4 * 512, vbr=True)], [],
            fields={"DTS/Statistics/Lossless Channel Sets": "1 channel set", "DTS/Statistics/Lossless Channels": "2 channels",
                    "DTS/Frame[1]/Extension Substream/Header Size": "24 bytes",
                    "DTS/Frame[3]/Extension Substream/Asset 1 Data/XLL/Channel Set 1/IsPrimaryChannelSet": "true"},
            crosscheck=cc_lossless())
    # 7.5.2: a header without static fields has one asset and one audio presentation (decoders set both counts to 1), also where no earlier header has stated the
    # fields, as in the first two units here: each has one asset size, one asset descriptor and one backward compatible core flag, and no figures of the asset.
    core_only = dict(components=["core"], sizes={"core": 96}, channels=2, mask=0x02)
    parts = [unit(core_only, static=i >= 2) for i in range(4)]
    fixture("exss-static-late", ".dts", "Four units of a stereo core frame and an extension substream with a core asset, of which only the last two state the static fields.",
            b"".join(parts), rows(parts), [stream("DTS", 48000, STEREO, "2/0", 4 * 512, vbr=True)], [],
            fields={"DTS/Frame[0]/Extension Substream/HasStaticFields": "false",
                    "DTS/Frame[0]/Extension Substream/Asset Sizes/Asset 1": "96 bytes",
                    "DTS/Frame[0]/Extension Substream/Asset Descriptor 1/Asset Index": "0",
                    "DTS/Frame[0]/Extension Substream/Backward Compatible Cores/HasBackwardCompatibleCore 1": "false",
                    "DTS/Frame[2]/Extension Substream/HasStaticFields": "true"},
            crosscheck=cc(decode_whole=True, skip={"decode_alone": "a unit whose header omits the static fields is rejected by ffmpeg when decoded alone; the whole file decodes without an error"}))
    # A stream none of whose headers states the static fields has no asset figures, so its channels and layout are the core's: ffprobe gives the core's for a stream whose
    # asset describes more, as the second fixture shows (7.5.2 does not say what a decoder outputs).
    parts = [unit(core_only, static=False) for _ in range(4)]
    fixture("exss-static-never", ".dts", "Four units of a stereo core frame and an extension substream with a core asset whose headers never state the static fields.",
            b"".join(parts), rows(parts), [stream("DTS", 48000, STEREO, "2/0", 4 * 512)], [],
            fields={"DTS/Frame[0]/Extension Substream/HasStaticFields": "false", "DTS/Frame[3]/Extension Substream/Asset Descriptor 1/Asset Index": "0"},
            crosscheck=cc(decode_whole=True, skip={"decode_alone": "a unit whose header omits the static fields is rejected by ffmpeg when decoded alone; the whole file decodes without an error"}))
    five_one = dict(components=["core", "xll"], sizes={"core": 96, "xll": 96}, channels=6, mask=0x0F)
    parts = [unit(five_one, static=False) for _ in range(4)]
    fixture("exss-static-never-5-1", ".dts", "Four units of a stereo core frame and an extension substream with a lossless 5.1 asset whose headers never state the static fields, so the stream has the core's two channels.",
            b"".join(parts), rows(parts), [stream(name, 48000, STEREO, "2/0", 4 * 512, vbr=True)], [],
            crosscheck=cc_lossless(ffprobe_profile=False, decode_whole=True, skip={"ffprobe_profile": "ffmpeg's decoder does not decode the lossless extension without the asset's static fields, so ffprobe names the core's profile (DTS) and its two channels",
                                                                                   "decode_alone": "a unit whose header omits the static fields is rejected by ffmpeg when decoded alone; the whole file decodes without an error"}))
    # 7.5.2: the static fields stay in force when a header that states other ones has a CRC-16 that fails. ffmpeg, which checks the CRC-16 with -err_detect crccheck (the cross-check's
    # setting), reports "Invalid EXSS header checksum" for the second unit and decodes the third and fourth, whose descriptors follow the first unit's fields (an embedded stereo
    # downmix); with the fields of the second unit in force it reads past the end of their descriptors ("Read past end of EXSS asset descriptor").
    first = dict(components=["core", "xll"], sizes={"core": 96, "xll": 96}, channels=6, mask=0x0F, embedded_stereo=True, drc=40, drc_stereo=60)
    second = dict(components=["core", "xll"], sizes={"core": 96, "xll": 96}, channels=6, mask=0x0F)
    parts = [unit(first, static=True), unit(second, static=True, bad_crc=True), unit(first, static=False), unit(first, static=False)]
    fixture("exss-static-bad-crc", ".dts", "Four units whose second extension substream header states other static fields (no embedded stereo downmix) and has a CRC-16 that fails: the third and fourth units follow the first unit's fields.",
            b"".join(parts), rows(parts), [stream(name, 48000, SURROUND_5_1, "2/0", 4 * 512, vbr=True)], [("dts.crc-mismatch", "extension substream header")],
            fields={"DTS/Frame[0]/Extension Substream/Asset Descriptor 1/HasEmbeddedStereo": "true", "DTS/Frame[1]/Extension Substream/Asset Descriptor 1/HasEmbeddedStereo": "false",
                    "DTS/Frame[2]/Extension Substream/Asset Descriptor 1/Dynamic Range Code for Stereo Downmix": "-16.75 dB",
                    "DTS/Frame[3]/Extension Substream/Asset Descriptor 1/Dynamic Range Code for Stereo Downmix": "-16.75 dB"},
            crosscheck=cc_lossless(libdca_channels=2, decode_whole=True, whole_message="Invalid EXSS header checksum", whole_not="Read past end of EXSS asset descriptor",
                                   skip={"decode_alone": "a unit whose header omits the static fields is rejected by ffmpeg when decoded alone; the whole file is decoded with its checksum error named"}))
    six = dict(components=["core", "xll"], sizes={"core": 96, "xll": 96}, channels=6, mask=0x0F, embedded_stereo=True, drc=40, drc_stereo=60)
    parts = [unit(six, static=i == 0) for i in range(4)]
    fixture("exss-static-embedded-stereo", ".dts", "Four units of a stereo core frame and an extension substream with a lossless 5.1 asset that has a dynamic range code and an embedded stereo downmix, of which only the first states the static fields.",
            b"".join(parts), rows(parts), [stream(name, 48000, SURROUND_5_1, "2/0", 4 * 512, vbr=True)], [],
            crosscheck=cc_lossless(libdca_channels=2, decode_whole=True,
                                   skip={"decode_alone": "ffmpeg keeps the static fields between frames, so a unit whose header omits them decodes only after the first: each packet decoded alone is rejected "
                                                         "('Read past end of EXSS asset descriptor'), the whole file decodes without an error"}))
    lbr = dict(mode=2, channels=2, mask=0x02)
    parts = [m.exss([dict(lbr)], static=i == 0) for i in range(4)]
    fixture("exss-only-static-first-only", ".dts", "Four extension substreams alone, each with an LBR asset, of which only the first states the static fields: no core frame.",
            b"".join(parts), rows(parts), [stream("DTS Express", 48000, STEREO, None, 4 * 512, vbr=True)], [],
            crosscheck=cc(ffprobe=False, decode=False, decode_error="No valid DCA sub-stream found", libdca=False, skip={"ffprobe": "ffmpeg's parser reads the sampling frequency and the profile (DTS Express) from the LBR header, but its decoder rejects the substream ('No valid DCA sub-stream found', dcadec.c), so ffprobe gets no channels", "decode": "ffmpeg rejects the LBR stub, whose component is a header followed by filler", "libdca": "libdca reads core frames only."}))

    # A second claim that names the same encoder (as written or in other case) adds nothing; the repeated frame is the tag parser's finding.
    parts = run(5)
    body = b"".join(parts)
    tag = id3v2("dtsenc 1.0", "DTSENC 1.0")
    fixture("tags-claims-same", ".dts", "An ID3v2 tag with two TSSE frames that name the same encoder, one in capitals, and five stereo core frames.", tag + body, rows(parts, len(tag)),
            [stream("DTS", 48000, STEREO, "2/0", 5 * 512)], [("id3v2.frame-duplicate", "2 TSSE frames")], fields={"DTS/Encoder": "dtsenc 1.0"},
            regions=[["ID3v2", 0, len(tag)], ["DTS", len(tag), len(body)]],
            crosscheck=cc(libdca=False, skip={"libdca": "libdca's tool does not skip tags."}))

    # 7.5.3.2 Table 7-5: speaker remapping sets whose layout masks have the width of the speaker activity mask, which the asset does not have.
    remap = dict(components=["core", "xll"], sizes={"core": 96, "xll": 64}, channels=2, mask=None, remap_sets=1)
    parts = [unit(remap, static=True) for _ in range(4)]
    fixture("exss-remapping-without-mask", ".dts", "Four units whose lossless asset states one speaker remapping set but no speaker activity mask, so the layout masks of the set have no width.",
            b"".join(parts), rows(parts), [stream(name, 48000, STEREO, "2/0", 4 * 512, vbr=True)], [("dts.reserved-value", "1 speaker remapping set but no speaker activity mask")],
            crosscheck=cc(ffprobe_profile=False, decode=False, decode_error="Speaker mask disabled yet there are remapping sets",
                          skip={"ffprobe_profile": "ffmpeg refuses the asset descriptor, so no extension is decoded and ffprobe names the core's profile", "decode": "ffmpeg refuses the asset descriptor ('Speaker mask disabled yet there are remapping sets')"}))

    # 6.5.2 Table 6-23 reads each channel set's mask with nuBits4SpkrMaskXXCh - 6 bits, so a width of 5 or less has no reading.
    ext = m.xxch(chsets=((1, 0),), core_mask=0x1F, mask_bits=5)
    parts = [m.core_frame(size=1024, extensions=[ext], ext=1, ext_id=6) for _ in range(4)]
    fixture("xxch-mask-bits-5", ".dts", "Four stereo core frames with an XXCH extension whose speaker mask has 5 bits, fewer than the 6 that Table 6-23 subtracts.", b"".join(parts), rows(parts),
            [stream("DTS", 48000, STEREO, "2/0", 4 * 512)], [("dts.reserved-value", "the mask has 5 bits")],
            crosscheck=cc(decode=False, decode_error="Invalid number of bits for XXCH speaker mask",
                          skip={"decode": "ffmpeg's decoder refuses the XXCH header ('Invalid number of bits for XXCH speaker mask')"}))


# The fixtures whose frames hold XCh while their PCMR leaves the ES flag clear, which is a finding (the generator's default PCMR, 6, is 24 bits without it).
XCH_WITHOUT_ES = ["core-joint-xch.dts", "core-xch-joint-self.dts", "core-xch-joint.dts", "xch.dts", "xch-legacy-size.dts", "14be-xch.dts", "14le-xch.dts", "16le-xch.dts",
                  "mp4-dtsc-xch-chan.mp4", "xch-not-es.dts", "truncated-unit-plain.dts", "zero-bytes-before-extension-change.dts"]


def main():
    build()
    build_gate2()
    build_stereo_coding()
    build_coded()
    build_xch()
    build_x96()
    build_xbr()
    build_xxch()
    import dts_lossless_fixtures
    api = dict(fixture=fixture, rows=rows, cc=cc, stream=stream, xch_tones=xch_tones)
    dts_lossless_fixtures.build(api)
    dts_lossless_fixtures.build_dtshd(api)
    import dts_xll_fixtures
    dts_xll_fixtures.build(api)
    for name in XCH_WITHOUT_ES:
        FIXTURES[name][1]["findings"].append(["dts.xch-without-es-flag", "PCMR"])
    for name, (data, manifest) in FIXTURES.items():
        (OUT / name).parent.mkdir(parents=True, exist_ok=True)
        (OUT / name).write_bytes(data)
        stem = name.rsplit(".", 1)[0]
        (OUT / (stem + ".expected.json")).write_text(json.dumps(manifest, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
    print(f"{len(FIXTURES)} fixtures written to {OUT}.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
