#!/usr/bin/env python3
"""Writes the hand-built WavPack fixtures in tests/fixtures/wavpack (built-*.wv) and their manifests.

Each is made from an encoder-written fixture of make_external_wavpack_fixtures.py by changing bytes: a
block cut short, bytes between blocks, a changed header field, a sub-block inserted, removed or made
to overrun its block, a changed flag, a tag after the blocks. Where a block changes, its checksum
sub-block is worked out again (unless the fixture is about the checksum), so the damage is the only
one. The standard library only: CI regenerates them from the committed encoder-written fixtures and
fails if the files differ.

The manifest of each is worked out by wavpack_model.py from the bytes, plus the findings the
analyzer must report and whether libwavpack's tools read the file as valid (crosscheck).
"""

import hashlib
import json
import pathlib
import struct

import wavpack_model as m
import wavpack_signal as sig

ROOT = pathlib.Path(__file__).resolve().parents[2]
DIRECTORY = ROOT / "tests" / "fixtures" / "wavpack"


def base(name):
    return (DIRECTORY / f"external-{name}.wv").read_bytes()


def junk(length, seed=7):
    """Bytes of 0x80 to 0xFE: no signature of a block or a tag, and no ASCII."""
    out = bytearray()
    state = seed
    for _ in range(length):
        state = (state * 1103515245 + 12345) & 0x7FFFFFFF
        out.append(0x80 + (state >> 16) % 0x7F)
    return bytes(out)


def blocks(data):
    """The raw blocks of a file made of blocks only."""
    return [data[e["offset"]:e["offset"] + e["length"]] for e in m.walk(data, 0, len(data)) if e["kind"] == "block"]


def subs(block):
    """The sub-blocks of a block as raw bytes, header included."""
    found, left = m.sub_blocks(block)
    assert left == 0
    return [block[p:p + hl + size] for i, p, hl, size, length, clipped in found], [i for i, *_ in found]


def where(ids, function):
    """The place of the sub-block with this function among the raw ID bytes."""
    return [i & 0x3F for i in ids].index(function)


def sub(function, data, large=False):
    """A sub-block with this ID byte function and data, padded to an even length."""
    odd = len(data) % 2
    padded = data + b"\0" * odd
    ident = function | (0x40 if odd else 0) | (0x80 if large or len(padded) > 510 else 0)
    words = len(padded) // 2
    head = bytes([ident, words & 0xFF]) if ident < 0x80 else bytes([ident, words & 0xFF, words >> 8 & 0xFF, words >> 16 & 0xFF])
    return head + padded


def join(block, parts, checksum=True):
    """The block with these sub-blocks, its size field set and, with checksum, the checksum
    sub-block (already among the parts, in its last place) worked out again."""
    out = bytearray(block[:m.HEADER])
    body = b"".join(parts)
    struct.pack_into("<I", out, 4, m.HEADER + len(body) - 8)
    result = bytes(out) + body
    if checksum:
        found, _ = m.sub_blocks(result)
        i, p, hl, size, length, clipped = next(f for f in found if f[0] & 0x3F == 0x2F)
        total = m.checksum(result, p + hl - 2)
        stored = struct.pack("<I", total) if size == 4 else struct.pack("<H", (total ^ (total >> 16)) & 0xFFFF)
        result = result[:p + hl] + stored + result[p + hl + size:]
    return result


def patch(block, **fields):
    """The block with header fields changed, its checksum worked out again."""
    out = bytearray(block)
    layout = {"version": ("<H", 8), "index_high": ("<B", 10), "total_high": ("<B", 11), "total": ("<I", 12), "index": ("<I", 16), "samples": ("<I", 20),
              "flags": ("<I", 24)}
    for key, value in fields.items():
        fmt, at = layout[key]
        struct.pack_into(fmt, out, at, value)
    return join(bytes(out), subs(bytes(out))[0])


def flags(block):
    return struct.unpack_from("<I", block, 24)[0]


def checksum_start(block):
    found, _ = m.sub_blocks(block)
    return next(p for i, p, hl, size, length, clipped in found if i & 0x3F == 0x2F)


def with_flags(block, mask, value=None):
    """Flags with bits cleared (value None) or set."""
    f = flags(block)
    return patch(block, flags=(f & ~mask) if value is None else (f | mask))


def without(block, function):
    parts, ids = subs(block)
    return join(block, [p for p, i in zip(parts, ids) if i & 0x3F != function])


def with_crc(block, crc):
    """The block with the CRC of its audio set in the header, its checksum worked out again."""
    out = bytearray(block)
    struct.pack_into("<I", out, 28, crc)
    return join(bytes(out), subs(bytes(out))[0])


def with_sub(block, function, change):
    """The block with the data of its first sub-block of this function changed by change(bytes) -> bytes, its checksum worked out again."""
    parts, ids = subs(block)
    at = where(ids, function)
    head = 4 if parts[at][0] & 0x80 else 2
    parts[at] = sub(function, change(parts[at][head:]))
    return join(block, parts)


def insert_before_checksum(block, *new):
    parts, ids = subs(block)
    return join(block, parts[:-1] + list(new) + parts[-1:])


def id3v1():
    return b"TAG" + b"Hand-built title".ljust(30, b"\0") + b"Hand-built artist".ljust(30, b"\0") + b"Album".ljust(30, b"\0") + b"2026" + b"Comment".ljust(28, b"\0") + b"\0\x01\x11"


def id3v2():
    frame = b"TIT2" + (6).to_bytes(4, "big") + b"\0\0" + b"\0Title"
    size = len(frame)
    return b"ID3\x03\0\0" + bytes([size >> 21 & 0x7F, size >> 14 & 0x7F, size >> 7 & 0x7F, size & 0x7F]) + frame


def id3v2_seek(distance):
    """An ID3v2.4 tag whose SEEK frame says the next tag starts distance bytes after this one's end."""
    seek = b"SEEK" + (4).to_bytes(4, "big") + b"\0\0" + distance.to_bytes(4, "big")
    size = len(seek)
    return b"ID3\x04\0\0" + bytes([size >> 21 & 0x7F, size >> 14 & 0x7F, size >> 7 & 0x7F, size & 0x7F]) + seek


def id3v2_title():
    frame = b"TIT2" + (6).to_bytes(4, "big") + b"\0\0" + b"\0Title"
    size = len(frame)
    return b"ID3\x04\0\0" + bytes([size >> 21 & 0x7F, size >> 14 & 0x7F, size >> 7 & 0x7F, size & 0x7F]) + frame


def ape_tag(*items):
    """An APEv2 tag with a header and a footer, its text items (key, value) sorted ascending by size."""
    body = b"".join(struct.pack("<II", len(value), 0) + key.encode() + b"\0" + value.encode() for key, value in sorted(items, key=lambda kv: len(kv[0]) + len(kv[1])))
    size = len(body) + 32
    block = lambda flags: b"APETAGEX" + struct.pack("<IIII", 2000, size, len(items), flags) + bytes(8)
    return block(0xA0000000) + body + block(0x80000000)


def dsd_with(block, data):
    """The first block of a DSD file with its DSD sub-block replaced by one of this data after the rate
    power byte (which keeps its value)."""
    parts, ids = subs(block)
    at = where(ids, 0x0E)
    raw = parts[at]
    power = raw[4 if raw[0] & 0x80 else 2]
    parts[at] = sub(0x0E, bytes([power]) + data)
    return join(block, parts)


def dsd_rate_overflow(block):
    """A DSD block of rate index 15, a sample rate sub-block of 2,147,483,647 Hz and a rate power of 31."""
    block = patch(block, flags=flags(block) | (0xF << 23))
    parts, ids = subs(block)
    at = where(ids, 0x0E)
    raw = parts[at]
    hl = 4 if raw[0] & 0x80 else 2
    parts[at] = raw[:hl] + bytes([31]) + raw[hl + 1:]
    parts.insert(at, sub(0x27, b"\xff\xff\xff\x7f"))
    return join(block, parts)


# What libwavpack's decoder does with each file: WavpackOpenFileInputEx64 as wvunpack opens it (block checksums verified), then
# WavpackUnpackSamples to the end. crosscheck_wavpack_fixtures.py runs both and fails on any difference. None: libwavpack refuses to
# open the file, because the init or metadata code of a block rejects it (a decorrelation term of 0, weights without terms, a DSD block of
# a mode or size it cannot read, a layout it cannot take, an unknown sub-block that is not optional, a stream version it does not
# decode). Else (samples unpacked, errors counted): an error is a block it skips, or a checksum or CRC that fails; a cut file decodes
# up to the cut.
DECODES = {
    "ape-and-id3v1": (24000, 0),
    "ape-encoder-claim": (24000, 0),
    "ape-encoder-wavpack": (24000, 0),
    "audio-without-bitstream": (24000, 2),
    "bad-checksum": (24000, 1),
    "bad-signature": (24000, 1),
    "block-index-40-bit": (24000, 0),
    "block-index-gap": (24000, 1),
    "block-index-overlap": (24000, 1),
    "block-size-too-large": (6488, 1),
    "block-size-too-small": (12975, 1),
    "block-trailing-byte": (6488, 1),
    "channel-identities": (12000, 0),
    "channel-info-four": (24000, 2),
    "channel-info-ignored": (24000, 0),
    "channel-info-no-count": (24000, 0),
    "channel-info-zero": None,
    "channel-info-after-first-block": (24000, 0),
    "channel-info-after-bad-block": (12975, 1),
    "channels-change": (24000, 2),
    "checksum-missing": (24000, 1),
    "decorr-terms-invalid": None,
    "dsd-fast-history-only": None,
    "dsd-high-rate-step": None,
    "dsd-high-short": None,
    "dsd-invalid": None,
    "dsd-rate-overflow": (65536, 0),
    "dsd-stored-mode": (65536, 1),
    "dsd-stored-size": None,
    "dummy-and-large-subblocks": (24000, 0),
    "extra-bitstream-missing": (24000, 0),
    "flags-invalid": None,
    "garbage-between-blocks": (24000, 0),
    "garbage-prefix": (24000, 0),
    "id3v1": (24000, 0),
    "leading-id3v2": (24000, 0),
    "missing-first-block": (12975, 0),
    "no-audio": None,
    "reorder-too-long": None,
    "reserved-flag": (24000, 0),
    "sample-rate-missing": (12000, 0),
    "sample-rate-zero-custom": (12000, 0),
    "sample-rate-zero": (24000, 0),
    "seek-tag-between-blocks": (24000, 0),
    "set-without-final-limit": (1000, 23),
    "set-without-final": (24000, 0),
    "set-without-initial": (24000, 1),
    "shift-too-large": (24000, 0),
    "subblock-overrun": (24000, 1),
    "subblock-sizes-mixed": None,
    "tag-inside-block": (24000, 1),
    "total-samples-40-bit": (24000, 0),
    "total-samples-mismatch": (24000, 0),
    "total-samples-unknown": (24000, 0),
    "trailing-garbage": (24000, 0),
    "truncated-header": (17512, 0),
    "truncated-last-block": (17512, 0),
    "unknown-subblocks": None,
    "version-unsupported": None,
    "version-too-old": None,
    "weights-without-terms": (24000, 2),
    "audio-bit-flipped": (24000, 1),
    "bitstream-cut": (24000, 1),
    "block-crc-changed": (24000, 1),
    "block-removed-md5": (24000, 1),
    "block-repeated-md5": (24000, 1),
    "blocks-swapped-md5": (24000, 2),
    "cut-after-block": (17512, 0),
    "dsd-md5-changed": (65536, 0),
    "extra-crc-changed": (24000, 1),
    "inner-block-index-md5": (24000, 0),
    "md5-digest-changed": (24000, 0),
    "samples-out-of-range": (24000, 0),
    "samples-out-of-range-16": (24000, 0),
    "md5-file-cut": (17512, 0),
    "md5-layout-differs": (24000, 0),
    "set-channels-missing": (24000, 3),
    "stereo-mute-limit": (24000, 1),
    "leading-block-without-set-md5": (24000, 1),
}


# name: (description, builder, findings, valid). A builder takes no arguments and returns the file's bytes.
# valid: whether wvunpack and ffprobe read the file as they would an undamaged one (None: not applicable).
def A():
    return blocks(base("lossless-16-stereo"))


def build():
    b = {}
    a = A()
    aa = b"".join

    b["truncated-last-block"] = ("The last block cut 1,000 bytes before its end.", aa(a)[:-1000],
                                 [("wavpack.block-truncated", "states")], False)
    b["truncated-header"] = ("The file cut ten bytes into the third block's header.", aa(a[:2]) + a[2][:10],
                             [("wavpack.block-truncated", "inside the header"), ("wavpack.total-samples-mismatch", "holds")], False)
    bad = bytearray(a[1])
    bad[200] ^= 0x10
    b["bad-checksum"] = ("One byte of the second block's audio changed, so its checksum no longer fits.", aa([a[0], bytes(bad), a[2]]),
                         [("wavpack.block-checksum-mismatch", "not the one worked out")], False)
    parts, ids = subs(a[1])
    dummy = sub(0, bytes(len(parts[-1]) - 2))
    b["checksum-missing"] = ("The second block says it ends with a checksum, but its checksum sub-block is a dummy.", aa([a[0], join(a[1], parts[:-1] + [dummy], checksum=False), a[2]]),
                             [("wavpack.block-checksum-missing", "holds none")], False)
    b["garbage-between-blocks"] = ("37 bytes that are no block between the first and the second block.", aa([a[0], junk(37), a[1], a[2]]),
                                   [("wavpack.data-skipped", "37 bytes")], True)
    b["garbage-prefix"] = ("100 bytes that are no block before the first block.", junk(100) + aa(a), [("wavpack.data-skipped", "100 bytes")], True)
    b["trailing-garbage"] = ("50 bytes that are no block after the last block.", aa(a) + junk(50), [("wavpack.data-skipped", "50 bytes")], True)
    b["bad-signature"] = ("The signature of the second block changed to \"wvpx\".", aa([a[0], a[1][:3] + b"x" + a[1][4:], a[2]]),
                          [("wavpack.data-skipped", f"{len(a[1])} bytes"), ("wavpack.block-index-gap", "samples are missing"), ("wavpack.total-samples-mismatch", "holds")], False)
    b["missing-first-block"] = ("The first block left out, as in a part cut from a longer stream.", aa(a[1:]),
                                [("wavpack.first-block-index", "begins at sample 11025")], True)
    b["block-index-gap"] = ("The second block left out.", aa([a[0], a[2]]),
                            [("wavpack.block-index-gap", "samples are missing"), ("wavpack.total-samples-mismatch", "holds")], False)
    b["block-index-overlap"] = ("The second block twice.", aa([a[0], a[1], a[1], a[2]]),
                                [("wavpack.block-index-overlap", "samples overlap"), ("wavpack.total-samples-mismatch", "holds")], False)
    big = bytearray(a[0])
    struct.pack_into("<I", big, 4, struct.unpack_from("<I", big, 4)[0] + 100)
    b["block-size-too-large"] = ("The first block states 100 bytes more than it has.", aa([bytes(big), a[1], a[2]]),
                                 [("wavpack.block-size-mismatch", "another block begins"), ("wavpack.block-checksum-mismatch", "not the one worked out")], False)
    small = bytearray(a[0])
    struct.pack_into("<I", small, 4, struct.unpack_from("<I", small, 4)[0] - 50)
    b["block-size-too-small"] = ("The first block states 50 bytes less than it has.", aa([bytes(small), a[1], a[2]]),
                                 [("wavpack.subblock-overrun", "are left in the block"), ("wavpack.block-checksum-missing", "holds none"), ("wavpack.data-skipped", "50 bytes")], False)
    trail = a[0] + b"\x55"
    trail = bytearray(trail)
    struct.pack_into("<I", trail, 4, len(trail) + 1 - 8)
    b["block-trailing-byte"] = ("The first block has a byte after its last sub-block, and states two.", aa([bytes(trail), a[1], a[2]]),
                                [("wavpack.block-size-mismatch", "another block begins"), ("wavpack.block-trailing-byte", "holds no sub-block"),
                                 ("wavpack.block-checksum-mismatch", "not the one worked out")], False)
    over = bytearray(a[1])
    found, _ = m.sub_blocks(a[1])
    stream = next(p for i, p, hl, size, length, clipped in found if i & 0x3F == 0x0A)
    over[stream + 1:stream + 4] = b"\xFF\xFF\x7F"
    b["subblock-overrun"] = ("The bitstream of the second block states 16,777,214 bytes.", aa([a[0], bytes(over), a[2]]),
                             [("wavpack.subblock-overrun", "states 16777214 bytes"), ("wavpack.block-checksum-missing", "holds none")], False)
    b["unknown-subblocks"] = ("A sub-block that is not optional and one that is, both unknown, in two blocks.",
                              aa([insert_before_checksum(a[0], sub(0x1E, b"\1\2\3\4")), insert_before_checksum(a[1], sub(0x3E, b"\5\6\7\x08")), a[2]]),
                              [("wavpack.subblock-unknown", "function 0x1E"), ("wavpack.optional-subblock-unknown", "function 0x3E")], False)
    b["version-unsupported"] = ("Stream version 0x411 in all three blocks.", aa([patch(x, version=0x411) for x in a]),
                                [("wavpack.version-unsupported", "0x411")], False)
    b["version-too-old"] = ("Stream version 0x3FF in all three blocks: below the range, and of another major version, which libwavpack takes for no block.",
                            aa([patch(x, version=0x3FF) for x in a]), [("wavpack.version-unsupported", "0x3FF")], False)
    b["reserved-flag"] = ("Bit 27, which is reserved, set in the first block.", aa([with_flags(a[0], 0x08000000, True), a[1], a[2]]),
                          [("wavpack.reserved-flag", "reserved flag")], True)
    mono = blocks(base("lossless-16-mono"))
    b["flags-invalid"] = ("The mono flag and the false stereo flag both set in the first block of a mono file.", aa([with_flags(mono[0], 0x40000000, True), *mono[1:]]),
                          [("wavpack.flags-invalid", "both set")], False)
    b["set-without-final"] = ("The second block without the final block flag.", aa([a[0], with_flags(a[1], 0x1000), a[2]]),
                              [("wavpack.block-set-broken", "ends without a final block")], False)
    b["set-without-initial"] = ("The second block without the initial block flag.", aa([a[0], with_flags(a[1], 0x800), a[2]]),
                                [("wavpack.block-set-broken", "without the initial block flag")], False)
    terms = bytearray(a[0])
    found, _ = m.sub_blocks(a[0])
    at = next(p + hl for i, p, hl, size, length, clipped in found if i & 0x3F == 2)
    terms[at] = 5
    b["decorr-terms-invalid"] = ("A decorrelation pass with the term 0 in the first block.", aa([join(bytes(terms), subs(bytes(terms))[0]), a[1], a[2]]),
                                 [("wavpack.decorr-terms-invalid", "not all valid")], False)
    b["audio-without-bitstream"] = ("The bitstream sub-block left out of the third block.", aa([a[0], a[1], without(a[2], 0x0A)]),
                                    [("wavpack.audio-without-bitstream", "holds no bitstream")], False)
    b["total-samples-mismatch"] = ("The first block says the file holds 30,000 samples.", aa([patch(a[0], total=30000), a[1], a[2]]),
                                   [("wavpack.total-samples-mismatch", "30000")], False)
    b["total-samples-unknown"] = ("The first block says the length is unknown.", aa([patch(a[0], total=0xFFFFFFFF), a[1], a[2]]),
                                  [("wavpack.total-samples-unknown", "-1")], True)
    b["total-samples-40-bit"] = ("The first block's total samples use the upper byte: 0x1 and 0x10.", aa([patch(a[0], total=0x10, total_high=1), a[1], a[2]]),
                                 [("wavpack.total-samples-mismatch", "4294967311")], False)
    b["block-index-40-bit"] = ("The block indexes use the upper byte: 0x1 in every block.", aa([patch(x, index_high=1, total=0xFFFFFFFF if i == 0 else struct.unpack_from("<I", x, 12)[0]) for i, x in enumerate(a)]),
                               [("wavpack.first-block-index", "begins at sample 4294967296")], True)
    dsd = blocks(base("dsd-64"))
    dsd_parts, dsd_ids = subs(dsd[0])
    at = where(dsd_ids, 0x0E)
    dsd_bad = bytearray(dsd_parts[at])
    dsd_bad[5] = 2
    dsd_parts[at] = bytes(dsd_bad)
    b["dsd-invalid"] = ("The DSD block of the first block with a mode of 2.", aa([join(dsd[0], dsd_parts), *dsd[1:]]),
                        [("wavpack.dsd-invalid", "mode is 2")], False)
    surround = blocks(base("lossless-51-16"))
    # The other sets' channel infos, which say 6 channels, are ignored once the first one gives channels (libwavpack keeps the first).
    for label, count, mask, text, found in (("zero", 0, 0x3F, "Channel info with no channels.",
                                             [("wavpack.channel-info-invalid", "refuses"), ("wavpack.channel-info-ignored", "gives 6 channels and a mask of 0x3F, but the flags of the first audio block that verifies gave 2 channels")]),
                                            ("four", 4, 0x33, "Channel info for four channels in a file of six.",
                                             [("wavpack.channel-count-mismatch", "says 4 channels"), ("wavpack.channel-info-ignored", "gives 6 channels and a mask of 0x3F, but an earlier one gave 4 channels")])):
        parts, ids = subs(surround[0])
        parts[where(ids, 0x0D)] = sub(0x0D, bytes([count, mask]))
        b[f"channel-info-{label}"] = (text, aa([join(surround[0], parts), *surround[1:]]), found, False)
    b["dsd-rate-overflow"] = ("A DSD file of 2,147,483,647 Hz with a rate power of 31, whose bit rate overflows 32 bits.", aa([dsd_rate_overflow(x) for x in dsd]),
                              [("wavpack.sample-rate-implausible", "more than the 2147483647 Hz")], False)
    samples = struct.unpack_from("<I", dsd[0], 20)[0]
    channels = 1 if flags(dsd[0]) & (m.MONO | m.FALSE_STEREO) else 2
    b["dsd-stored-mode"] = ("The first DSD block in the stored mode with exactly the bytes it counts.", aa([dsd_with(dsd[0], b"\0" + bytes(samples * channels)), *dsd[1:]]),
                            [], False)
    b["dsd-stored-size"] = ("The first DSD block in the stored mode with 37 bytes of audio, not the bytes it counts.", aa([dsd_with(dsd[0], b"\0" + bytes(37)), *dsd[1:]]),
                            [("wavpack.dsd-invalid", "its stored mode holds 37 bytes")], False)
    b["dsd-fast-history-only"] = ("The first DSD block in the fast mode with data that ends right after the history bits.", aa([dsd_with(dsd[0], b"\x01\x03"), *dsd[1:]]),
                                  [("wavpack.dsd-invalid", "ends right after the history bits")], False)
    digest = bytes(range(16))
    meta = join(patch(a[0], samples=0, index=0, flags=0x34BC1E59), [sub(0x26, digest), sub(0x2F, bytes(4))])
    b["no-audio"] = ("A single block with no samples, which holds an MD5 digest.", meta, [("wavpack.no-audio", "The only block counts no sample")], None)
    rate = blocks(base("rate-12345"))
    b["sample-rate-missing"] = ("The sample rate sub-block left out of a file of 12,345 Hz.", aa([without(rate[0], 0x27)]),
                                [("wavpack.sample-rate-missing", "44100 Hz")], True)
    stereo_parts, stereo_ids = subs(a[0])
    stereo_parts.insert(0, sub(0x0D, b"\0"))
    b["channel-info-no-count"] = ("A channel info of one byte, a count of 0 and no mask, in the first block: libwavpack takes the channels from the flags.",
                                  aa([join(a[0], stereo_parts), a[1], a[2]]), [], True)
    zero_rate = join(a[0], [sub(0x27, bytes(3))] + subs(a[0])[0])
    b["sample-rate-zero"] = ("A sample rate sub-block of 0 Hz in a file whose flags give 44100 Hz: libwavpack ignores it.", aa([zero_rate, a[1], a[2]]),
                             [("wavpack.sample-rate-zero", "gives 0 Hz")], True)
    parts, ids = subs(rate[0])
    parts[where(ids, 0x27)] = sub(0x27, bytes(3))
    b["sample-rate-zero-custom"] = ("The sample rate sub-block of a file of 12,345 Hz set to 0, so the flags' index 15 leaves libwavpack the 44100 Hz it takes then.",
                                    aa([join(rate[0], parts)]),
                                    [("wavpack.sample-rate-zero", "gives 0 Hz"), ("wavpack.sample-rate-missing", "44100 Hz")], True)
    pair = blocks(base("lossless-4ch-two-unassigned"))
    parts, ids = subs(pair[0])
    parts.insert(where(ids, 0x0D) + 1, sub(0x2B, b"\xFF\xFF"))
    b["channel-identities"] = ("Identities of the two channels the channel mask names none for.", aa([join(pair[0], parts), *pair[1:]]), [], True)
    b["dummy-and-large-subblocks"] = ("A dummy sub-block and a large, odd-sized one in the first block.",
                                      aa([insert_before_checksum(a[0], sub(0, bytes(6)), sub(0x22, b"LIST" + (689).to_bytes(4, "little") + bytes(689), large=True)), a[1], a[2]]),
                                      [], True)
    wide = blocks(base("lossless-32-stereo"))
    b["extra-bitstream-missing"] = ("The extra bitstreams of a 32-bit integer file left out.", aa([without(x, 0x0C) for x in wide]), [], False)
    b["id3v1"] = ("An ID3v1 tag after the blocks.", aa(a) + id3v1(), [], True)
    ape = base("apev2-tag")
    b["ape-and-id3v1"] = ("An ID3v1 tag after the APEv2 tag.", ape + id3v1(), [("ape.items-unsorted", "is smaller than the item before it")], True)
    tail = bytearray(aa(a))
    tail[-128:-125] = b"TAG"
    tail[-125:-95] = b"Inside the last block".ljust(30, b"\0")
    last = bytes(tail[len(aa(a[:2])):])
    b["tag-inside-block"] = ("Bytes that look like an ID3v1 tag 128 bytes before the end, inside the last block's audio.", aa(a[:2]) + join(last, subs(last)[0]),
                              [("tag.near-miss", "ID3v1 signature")], False)
    b["ape-encoder-claim"] = ("An APEv2 tag after the blocks whose \"encoder\" item names LAME, spelled in lower case: the writer, which the blocks' encoder does not contradict, but LAME writes MPEG audio, not WavPack.", aa(a) + ape_tag(("encoder", "LAME 3.100")),
                              [("wavpack.writer-other-format", "which writes MPEG audio, not WavPack")], True)
    b["ape-encoder-wavpack"] = ("An APEv2 tag after the blocks whose Encoder item names WavPack.", aa(a) + ape_tag(("Encoder", "WavPack 5.6.0")), [], True)
    small = blocks(base("lossless-16-stereo-small-blocks"))
    b["set-without-final-limit"] = ("24 stereo blocks of which only the first is initial and none is final, each 8 of them with one first sample: libwavpack ends a set at its 8 streams.",
                                    aa([patch(x, flags=(flags(x) & ~0x1800) | (0x800 if i == 0 else 0), index=i // 8 * 8000) for i, x in enumerate(small)]),
                                    [("wavpack.block-set-broken", "holds 8 blocks without a final block"), ("wavpack.block-set-broken", "follows a set that libwavpack ends at its stream limit"),
                                     ("wavpack.block-index-gap", "samples are missing"),
                                     ("wavpack.total-samples-mismatch", "hold 3000")], False)
    b["leading-id3v2"] = ("An ID3v2 tag before the blocks.", id3v2() + aa(a), [], True)

    # Cases libwavpack's decoder tells apart from what the block reader checks: they open or not, and count errors, as DECODES says.
    b["channels-change"] = ("The third block of a file of small stereo blocks with the mono flag set: its set holds 1 channel, the first set 2.",
                            aa([*small[:2], with_flags(small[2], 0x4, True), *small[3:]]),
                            [("wavpack.format-changes", "holds 1 channel, but the first holds 2 channels"), ("wavpack.subblock-size", "decorrelation weights sub-block"),
                             ("wavpack.subblock-size", "entropy variables sub-block")], False)
    dsd_high = blocks(base("dsd-64-high"))
    b["dsd-high-short"] = ("The DSD block of the first block of a high mode file cut to the mode and 8 bytes: the mode needs 20 for a stereo block.",
                           aa([dsd_with(dsd_high[0], b"\3" + bytes(8)), *dsd_high[1:]]),
                           [("wavpack.dsd-invalid", "its high mode needs at least 20 bytes after the mode in a stereo block, but 8 bytes follow")], False)
    dsd_parts, dsd_ids = subs(dsd_high[0])
    at = where(dsd_ids, 0x0E)
    raw = bytearray(dsd_parts[at])
    raw[(4 if raw[0] & 0x80 else 2) + 3] = 19
    dsd_parts[at] = bytes(raw)
    b["dsd-high-rate-step"] = ("The rate step of the high mode in the DSD block of the first block set to 19, not the 20 libwavpack takes.",
                               aa([join(dsd_high[0], dsd_parts), *dsd_high[1:]]),
                               [("wavpack.dsd-invalid", "its high mode has a rate step of 19, not 20")], False)
    b["weights-without-terms"] = ("The decorrelation terms left out of the second block, which keeps its weights and samples.", aa([a[0], without(a[1], 0x02), a[2]]),
                                  [("wavpack.subblock-size", "decorrelation weights sub-block"), ("wavpack.subblock-size", "decorrelation samples sub-block")], False)
    parts, ids = subs(a[0])
    parts[where(ids, 0x2A)] = sub(0x2A, bytes([0, 0, 0x93, 2, 1, 0, 1]))
    b["reorder-too-long"] = ("The new config block of the first block names a layout of 2 channels and 3 bytes of channel reordering.", aa([join(a[0], parts), *a[1:]]),
                             [("wavpack.subblock-size", "new config block sub-block")], False)
    later = next(i for i, x in enumerate(surround) if i > 0 and flags(x) & 0x800)
    b["channel-info-ignored"] = ("A channel info of 2 channels and a mask of 8 speakers in the initial block of the second set, after the first block's: libwavpack keeps the first.",
                                 aa([*surround[:later], insert_before_checksum(surround[later], sub(0x0D, bytes([2, 0xFF, 0x00]))), *surround[later + 1:]]),
                                 [("wavpack.channel-info-ignored", "gives 2 channels and a mask of 0xFF")], True)
    b["channel-info-after-first-block"] = ("Channel infos in the second and third block of a stereo file whose first block has none (6 channels with a 5.1 mask, then 2 channels with 8 speakers): libwavpack settled on the flags' stereo by then and takes neither.",
                                           aa([a[0], insert_before_checksum(a[1], sub(0x0D, bytes([6, 0x3F]))), insert_before_checksum(a[2], sub(0x0D, bytes([2, 0xFF, 0x00])))]),
                                           [("wavpack.channel-info-ignored", "gives 6 channels and a mask of 0x3F, but the flags of the first audio block that verifies gave 2 channels and a mask of 0x3")], False)
    first_bad = bytearray(a[0])
    first_bad[200] ^= 0x10
    b["channel-info-after-bad-block"] = ("The first block's audio changed so its checksum fails, and a channel info of 6 channels in the second: libwavpack skips the first block, so the second is the first audio block that verifies and its channel info settles the channels.",
                                         aa([bytes(first_bad), insert_before_checksum(a[1], sub(0x0D, bytes([6, 0x3F]))), a[2]]),
                                         [("wavpack.block-checksum-mismatch", "not the one worked out"), ("wavpack.channel-count-mismatch", "says 6 channels")], False)
    eight = blocks(base("lossless-8-stereo"))
    b["shift-too-large"] = ("A left shift of 31 bits in every block of a file of 8-bit samples.", aa([patch(x, flags=(flags(x) & ~(0x1F << 13)) | (31 << 13)) for x in eight]),
                            [("wavpack.flags-invalid", "left shift of the block at 0x0 is 31 bits, not less than the 8 bits")], False)
    mixed = blocks(base("lossless-16-stereo"))
    mixed[0] = join(mixed[0], [sub(0x05, bytes(8)) if i & 0x3F == 0x05 else p for p, i in zip(*subs(mixed[0]))])
    mixed[1] = insert_before_checksum(mixed[1], sub(0x26, bytes(10)), sub(0x26, bytes(12)))
    b["subblock-sizes-mixed"] = ("Entropy variables of 8 bytes in the first block, and two MD5 sub-blocks of 10 and 12 bytes in the second.", aa(mixed),
                                 [("wavpack.subblock-size", "entropy variables sub-block"), ("wavpack.subblock-size", "MD5 sub-block")], False)
    seek = id3v2_seek(100 + len(a[0]))
    b["seek-tag-between-blocks"] = ("Stray bytes and a block after an ID3v2.4 tag whose SEEK frame points at a second ID3v2 tag, then the other blocks: the stream declares no end, so it is read up to the second tag and the bytes after it are not read.",
                                    seek + junk(100) + a[0] + id3v2_title() + aa(a[1:]), [("wavpack.data-after-tag", "follow an ID3v2 tag"), ("wavpack.data-skipped", "100 bytes"), ("wavpack.total-samples-mismatch", "holds")], False)

    # Damage that only the decoded audio shows: every checksum over the coded data holds (the block checksums are worked out again),
    # and the CRC of a block's audio, the CRC of the extra bits or the MD5 differs.
    mb = blocks(base("lossless-16-stereo-md5"))
    flipped = bytearray(mb[0])
    found, _ = m.sub_blocks(mb[0])
    stream_at = next(p + hl for i, p, hl, size, length, clipped in found if i & 0x3F == 0x0A)
    flipped[stream_at + 3000] ^= 0x04
    b["audio-bit-flipped"] = ("One bit of the first block's bitstream flipped and the block checksum worked out again: every checksum over the coded data holds, and only the CRC of the block's audio and the MD5 differ.",
                              aa([join(bytes(flipped), subs(bytes(flipped))[0]), *mb[1:]]), [], False)
    b["bitstream-cut"] = ("The bitstream of the second block cut by 100 bytes, its sizes and checksum put right: the coded data ends before its samples do, so libwavpack mutes the block.",
                          aa([mb[0], with_sub(mb[1], 0x0A, lambda d: d[:-100]), *mb[2:]]), [], False)
    b["block-crc-changed"] = ("The CRC of the audio in the second block's header changed and the block checksum worked out again: the audio is intact, the CRC it should have is not.",
                              aa([mb[0], with_crc(mb[1], struct.unpack_from("<I", mb[1], 28)[0] ^ 0x1), *mb[2:]]), [], False)
    for bits, suffix in ((16, "-16"), (24, "")):
        data = out_of_range(f"lossless-{bits}-stereo-md5", bits, 2)[0]
        b[f"samples-out-of-range{suffix}"] = (f"A lossless {bits}-bit stereo file with a left shift of 2 set in every block's flags, which no encoder writes: the loud words leave {bits} bits. A decoder "
                                              f"writes their low {bits} bits, sign-extended, which the MD5 block is of.", data, [], True)
    b["md5-digest-changed"] = ("The MD5 digest in the last block changed and the block checksum worked out again: only the MD5 of the audio differs.",
                               aa([*mb[:3], with_sub(mb[3], 0x26, lambda d: bytes([d[0] ^ 0x80]) + d[1:])]), [], False)
    b["cut-after-block"] = ("The file cut after its second block: every checksum over the coded data holds, the audio is not all there and the MD5 block is gone.",
                            aa(mb[:2]), [("wavpack.total-samples-mismatch", "holds")], False)
    b["block-removed-md5"] = ("The second block left out of a file with an MD5: the first sample of the third block does not follow the first block.",
                              aa([mb[0], *mb[2:]]), [("wavpack.block-index-gap", "samples are missing"), ("wavpack.total-samples-mismatch", "holds")], False)
    b["block-repeated-md5"] = ("The second block twice in a file with an MD5.", aa([mb[0], mb[1], mb[1], *mb[2:]]),
                               [("wavpack.block-index-overlap", "samples overlap"), ("wavpack.total-samples-mismatch", "holds")], False)
    b["blocks-swapped-md5"] = ("The second and third block exchanged in a file with an MD5.", aa([mb[0], mb[2], mb[1], mb[3]]),
                               [("wavpack.block-index-gap", "samples are missing"), ("wavpack.block-index-overlap", "samples overlap")], False)
    b["md5-file-cut"] = ("A file with an MD5 cut 1,500 bytes before the end of its last block with audio, which takes the MD5 block with it.", aa(mb)[:-56 - 1500],
                         [("wavpack.block-truncated", "states")], False)
    wide = blocks(base("lossless-32-stereo-md5"))
    with_extra = next(i for i, x in enumerate(wide) if m.has(m.walk(x, 0, len(x))[0], 0x0C))
    b["extra-crc-changed"] = ("The CRC of the extra bits in the first block of a 32-bit file changed and the block checksum worked out again: the CRC of the block's audio and the MD5 hold, the CRC of the extra bits does not.",
                              aa([with_sub(x, 0x0C, lambda d: bytes([d[0] ^ 1]) + d[1:]) if i == with_extra else x for i, x in enumerate(wide)]), [], False)
    aiff = blocks(base("from-aiff-md5"))
    b["md5-layout-differs"] = ("The qualify mode in the new config block of a file from a big-endian source changed to little-endian, so the MD5 of the audio is worked out over another layout than the one stored.",
                               aa([with_sub(aiff[0], 0x2A, lambda d: bytes([d[0], 0]) + d[2:]), *aiff[1:]]), [], False)
    dsd_md5 = blocks(base("dsd-64-md5"))
    b["dsd-md5-changed"] = ("The MD5 digest in the last block of a DSD file changed and the block checksum worked out again.",
                            aa([*dsd_md5[:-1], with_sub(dsd_md5[-1], 0x29, lambda d: bytes([d[0] ^ 0x80]) + d[1:])]), [], False)
    sixteen = blocks(base("lossless-51-16-md5"))
    first_set = [i for i, x in enumerate(sixteen) if flags(x) & 0x1000][0]
    b["set-channels-missing"] = ("The second block of the first set of a 5.1 file left out, so the set holds five channels where the stream has six.",
                                 aa([sixteen[0], *sixteen[2:]]),
                                 [("wavpack.channel-count-mismatch", "first set of blocks holds 5 channels"), ("wavpack.format-changes", "holds 6 channels, but the first holds 5 channels")], False)
    b["inner-block-index-md5"] = ("The block index of the second block of the first set of a 5.1 file with an MD5 changed from 0 to 5, its checksum worked out again: libwavpack takes the index of each block of a set from the block itself (open_utils.c 357) and decodes the audio, whose MD5 holds.",
                                  aa([sixteen[0], patch(sixteen[1], index=5), *sixteen[2:]]), [("wavpack.block-set-broken", "begins at sample 5")], False)
    stereo_md5 = blocks(base("lossless-16-stereo-md5"))
    b["stereo-mute-limit"] = ("The magnitude field of the first block's flags changed from 15 to 8 and its checksum worked out again: samples of the block pass libwavpack's mute limit, so the block is muted and its CRC fails.",
                              aa([patch(stereo_md5[0], flags=(flags(stereo_md5[0]) & ~(0x1F << 18)) | (8 << 18)), *stereo_md5[1:]]),
                              [], False)
    leading = [patch(x, total=0xFFFFFFFF) for x in stereo_md5]
    first_audio = next(i for i, x in enumerate(leading) if struct.unpack_from("<I", x, 20)[0])
    leading[first_audio] = with_flags(leading[first_audio], 0x800)
    b["leading-block-without-set-md5"] = ("The total samples unknown in every block and the initial flag cleared in the first audio block: libwavpack reads on to the next block that starts a set, so the audio before it is missing and the MD5 is not compared.",
                                          aa(leading), [("wavpack.total-samples-unknown", "does not say how many"), ("wavpack.block-set-broken", "without the initial block flag")], False)
    return b


def out_of_range(name, bits, shift):
    """(the file, the MD5 of the samples a decoder writes): an encoder-written lossless file of the two-tone signal with a left shift set in every block's flags,
    which shifts the decoded words past the bytes per sample. The block CRCs are over the words before the shift, so they stand; the stored MD5 is replaced by that
    of the low bytes of the shifted words."""
    data = base(name)
    found = [patch(x, flags=flags(x) | (shift << 13)) if struct.unpack_from("<I", x, 20)[0] else x for x in blocks(data)]
    digest = hashlib.md5()
    for frame in sig.samples(44100, 2, 24000, 1 << (bits - 1)):
        for value in frame:
            digest.update(((value << shift) & ((1 << bits) - 1)).to_bytes(bits // 8, "little"))
    at = next(i for i, x in enumerate(found) if 0x26 in [f & 0x3F for f in subs(x)[1]])
    found[at] = with_sub(found[at], 0x26, lambda old: digest.digest())
    outside = sum(1 for frame in sig.samples(44100, 2, 24000, 1 << (bits - 1)) for value in frame if not -(1 << (bits - 1)) <= (value << shift) < 1 << (bits - 1))
    return b"".join(found), digest.hexdigest(), outside


def regions(data, name):
    """The top-level nodes."""
    if name in ("built-id3v1",):
        return [("WavPack", 0, len(data) - 128), ("ID3v1", len(data) - 128, 128)]
    if name in ("built-ape-encoder-claim", "built-ape-encoder-wavpack"):
        tag = data.rindex(b"APETAGEX", 0, len(data) - 32)
        return [("WavPack", 0, tag), ("APE", tag, len(data) - tag)]
    if name == "built-ape-and-id3v1":
        tag = data.rindex(b"APETAGEX", 0, len(data) - 160)
        return [("WavPack", 0, tag), ("APE", tag, len(data) - 128 - tag), ("ID3v1", len(data) - 128, 128)]
    if name == "built-leading-id3v2":
        size = len(id3v2())
        return [("ID3v2", 0, size), ("WavPack", size, len(data) - size)]
    if name == "built-seek-tag-between-blocks":
        first = len(id3v2_seek(0)) + 100 + len(blocks(base("lossless-16-stereo"))[0])
        tag = len(id3v2_title())
        return [("ID3v2", 0, len(id3v2_seek(0))), ("WavPack", len(id3v2_seek(0)), first - len(id3v2_seek(0))),
                ("ID3v2", first, tag), ("Data", first + tag, len(data) - first - tag)]
    return [("WavPack", 0, len(data))]


# The samples of the units the reader cannot read, worked out by hand from the file's sets (docs/design/samples-definition.md): a set with a
# block that is cut, malformed or refused is lost once, by its first block's samples. They equal the coded samples less the samples libwavpack
# unpacks (DECODES) where it decodes the rest of the file; a stream libwavpack refuses to open still has its refused units lost. DSD counts bits.
LOST = {
    "audio-without-bitstream": 6488,
    "block-size-too-small": 11025,
    "block-trailing-byte": 11025,
    "channel-info-zero": 12000,
    "channels-change": 1000,
    "decorr-terms-invalid": 11025,
    "dsd-fast-history-only": 65536,
    "dsd-high-rate-step": 65536,
    "dsd-high-short": 65536,
    "dsd-invalid": 65536,
    "dsd-stored-size": 65536,
    "flags-invalid": 12000,
    "leading-block-without-set-md5": 11025,
    "md5-file-cut": 6488,
    "reorder-too-long": 11025,
    "set-without-final-limit": 2000,
    "set-without-initial": 6487,
    "subblock-overrun": 6487,
    "subblock-sizes-mixed": 11025,
    "truncated-last-block": 6488,
    "unknown-subblocks": 11025,
    "weights-without-terms": 6487,
}


def committed(name):
    return (DIRECTORY / name).read_bytes()


def checksum_broken(block):
    """The block with one bit of its stored block checksum changed, so that the checksum fails and nothing else does."""
    out = bytearray(block)
    out[checksum_start(block) + 2] ^= 1
    return bytes(out)


def pair_cases():
    """The hand-built pairs (docs/design/correction-files.md, "Fixtures"): name -> (description, the main file, the correction file, the committed fixture the
    manifest names as the correction file where none is new). Each damage is made in the correction file of an encoder-written pair, or a file that is none is
    given in its place."""
    wvc = committed("external-hybrid-b4-correction-wvc.wvc")
    cb = blocks(wvc)
    main = base("hybrid-b4-correction")
    mono_blocks = blocks(committed("external-hybrid-mono-b3-correction-wvc.wvc"))
    multi = committed("external-hybrid-51-b3-correction-wvc.wvc")
    sets = blocks(multi)
    return {
        "checksum-broken": ("The correction file of hybrid-b4-correction with one bit of the third block's stored checksum changed: libwavpack does not use a block that fails its checksum.",
                            main, b"".join(cb[:2] + [checksum_broken(cb[2])] + cb[3:]), None),
        "block-removed": ("The correction file of hybrid-b4-correction without its third block: the third main block has none.",
                          main, b"".join(cb[:2] + cb[3:]), None),
        "block-repeated": ("The correction file of hybrid-b4-correction with its third block twice: one correction block matches no main block.",
                           main, b"".join(cb[:3] + cb[2:]), None),
        "cut": ("The correction file of hybrid-b4-correction cut inside its last block.", main, wvc[:-5], None),
        "empty": ("An empty file as the correction file of hybrid-b4-correction.", main, b"", None),
        "other-stream": ("The correction file of the mono hybrid-mono-b3-correction beside the stereo hybrid-b4-correction.",
                         main, None, "external-hybrid-mono-b3-correction-wvc.wvc"),
        "other-stream-damaged": ("The correction file of the mono hybrid-mono-b3-correction with one bit of its first block's stored checksum changed, beside the stereo hybrid-b4-correction: "
                                 "a file of another stream, whose checksums are not the stream's.", main, b"".join([checksum_broken(mono_blocks[0])] + mono_blocks[1:]), None),
        "first-block-removed": ("The correction file of hybrid-b4-correction without its first block: it states a first block index that is not the file's, so the pairing finds "
                               "another stream and the decoder uses none of it, though libwavpack takes the blocks that match.", main, b"".join(cb[1:]), None),
        "other-encode": ("The correction file of hybrid-b4-maximum (the same blocks encoded with -cc) beside hybrid-b4-correction: the blocks agree in index, samples and "
                         "size but not in flags, so libwavpack uses none of them.", main, None, "external-hybrid-b4-maximum-wvc.wvc"),
        "lossless-companion": ("A lossless WavPack file as the correction file of hybrid-b4-correction.", main, None, "external-lossless-16-stereo.wv"),
        "flags-differ": ("The correction file of hybrid-b4-correction with the initial block flag cleared in its first block, its checksum worked out again: the first main "
                         "block has none and the first correction block is skipped.", main, b"".join([with_flags(cb[0], INITIAL_FLAG)] + cb[1:]), None),
        "not-written": ("The correction file of hybrid-b4-correction beside hybrid-b4-md5, which was written without one: a companion that is found is checked as any other.",
                        base("hybrid-b4-md5"), None, "external-hybrid-b4-correction-wvc.wvc"),
        "set-block-removed": ("The correction file of hybrid-51-b3-correction without the second block of its first set: the main block takes the third, whose flags equal "
                              "its own, and the main block after it has none. The manifest's audio is the analyzer's: libwavpack mutes the block whose CRC fails and no tool keeps it.", base("hybrid-51-b3-correction"), b"".join(sets[:1] + sets[2:]), None),
    }


# What libwavpack's decoder does with each pair, the main file opened with its correction file as wvunpack opens it (crosscheck_wavpack_fixtures.py runs
# it and fails on a difference): whether the correction file is in use (MODE_WVC), the samples unpacked and the errors counted, one for each hybrid block
# decoded without its correction block or whose CRC fails.
PAIR_DECODES = {
    "checksum-broken": (True, 1),
    "block-removed": (True, 1),
    "block-repeated": (True, 0),
    "cut": (True, 1),
    # libwavpack opens no correction file that holds no byte.
    "empty": (False, 0),
    "other-stream": (True, 5),
    "other-stream-damaged": (True, 5),
    "first-block-removed": (True, 1),
    "other-encode": (True, 5),
    "lossless-companion": (True, 5),
    "flags-differ": (True, 1),
    "not-written": (True, 2),
    "set-block-removed": (True, 2),
}


# Pairs whose audio the analyzer decodes differently from libwavpack, with the analyzer's MD5 (the manifest's decoded_pcm_md5) and why: libwavpack mutes a block
# whose CRC fails (WavpackUnpackSamples, check_crc_error), and the analyzer keeps the audio the block decodes to and reports the CRC that differs.
# The MD5 is the analyzer's where no tool gives the audio it keeps (no tool keeps a block whose CRC fails), None where the manifest's audio is the model's own
# (wavpack_decode.py's lossy decode, independent of the analyzer).
PAIR_AUDIO_DIFFERS = {
    "set-block-removed": ("43b0804e9405fa2871bcb962be781d56", "the main block that takes the wrong correction block (the third of its set) decodes to audio whose CRC fails; libwavpack mutes it"),
    "first-block-removed": (None, "the pairing says another stream, so the analyzer decodes the lossy part; libwavpack uses the correction blocks that match"),
}


def decode(name):
    """The expectation of the decoder pass for the fixture: it does not open, or opens and unpacks this many samples with this many errors."""
    result = DECODES[name]
    return {"opens": False} if result is None else {"opens": True, "samples": result[0], "errors": result[1]}


INITIAL_FLAG = 0x800


def write_pairs():
    count = 0
    for stem, (description, data, correction, named) in pair_cases().items():
        full = f"built-pair-{stem}"
        (DIRECTORY / f"{full}.wv").write_bytes(data)
        if correction is not None:
            named = f"{full}-wvc.wvc"
            (DIRECTORY / named).write_bytes(correction)
        else:
            correction = committed(named)
        result = m.manifest(data, 0, len(data), {"regions": [{"name": "WavPack", "offset": 0, "length": len(data)}], "description": description, "findings": [],
                                                 "crosscheck": {"valid": True, "decode": alone_decode(data)}}, companion=correction)
        result["companion"] = named
        if stem in PAIR_AUDIO_DIFFERS and PAIR_AUDIO_DIFFERS[stem][0]:
            result["decoded_pcm_md5"] = PAIR_AUDIO_DIFFERS[stem][0]
        mode, errors = PAIR_DECODES[stem]
        passed = result["crosscheck"]["pair"]
        assert (passed["mode_wvc"], passed["errors"], passed["samples"]) == (mode, errors, result["crosscheck"]["decode"]["samples"]), (stem, passed)
        (DIRECTORY / f"{full}.expected.json").write_text(json.dumps(result, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
        count += 1
    return count


def alone_decode(data):
    """The decoder pass of the main file without its correction file: it unpacks every sample of its sets without an error (a hybrid file decodes to its lossy audio)."""
    info = m.stream_info(data, m.walk(data, 0, len(data)))
    return {"opens": True, "samples": info["samples"], "errors": 0}


def main():
    DIRECTORY.mkdir(parents=True, exist_ok=True)
    count = write_pairs()
    built = build()
    assert set(built) == set(DECODES), sorted(set(built) ^ set(DECODES))
    for name, (description, data, findings, valid) in built.items():
        full = f"built-{name}"
        (DIRECTORY / f"{full}.wv").write_bytes(data)
        top = regions(data, full)
        start = top[1][1] if full in ("built-leading-id3v2", "built-seek-tag-between-blocks") else 0
        end = top[0][1] + top[0][2] if full != "built-leading-id3v2" else len(data)
        if full == "built-seek-tag-between-blocks":
            end = top[1][1] + top[1][2]
        result = m.manifest(data, start, end, {"regions": [{"name": n, "offset": o, "length": l} for n, o, l in top], "description": description,
                                               "findings": [{"code": c, "contains": t} for c, t in findings], "crosscheck": {"valid": valid, "decode": decode(name)}})
        for info in result["stream_infos"]:
            info["lost_samples"] = LOST.get(name, 0)
        if name.startswith("samples-out-of-range"):
            bits = 16 if name.endswith("-16") else 24
            _, result["decoded_pcm_md5"], outside = out_of_range(f"lossless-{bits}-stereo-md5", bits, 2)
            result["decode_findings"] = [{"code": "wavpack.sample-out-of-range", "count": outside}]
        elif name == "shift-too-large":
            # A shift of 31 bits takes 8-bit words far past the depth; the count is the analyzer's.
            result["decode_findings"] = sorted(result["decode_findings"] + [{"code": "wavpack.sample-out-of-range", "count": 21944}], key=lambda f: f["code"])
        (DIRECTORY / f"{full}.expected.json").write_text(json.dumps(result, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
        count += 1
    print(f"Wrote {count} hand-built fixtures to {DIRECTORY}")


if __name__ == "__main__":
    main()
