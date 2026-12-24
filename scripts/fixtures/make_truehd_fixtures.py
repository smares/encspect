#!/usr/bin/env python3
"""Writes the hand-built Dolby TrueHD and MLP fixtures in tests/fixtures/truehd (built-*): one fault each, in a stream cut from an encoder-made
fixture (make_external_truehd_fixtures.py), with the checks that the fault leaves alone recomputed so that only it shows.

Each manifest states what truehd_model.py (apart from the analyzer) reads from the file and what the analyzer must report: the units, the
checks that differ, the findings, the verification without and with decoding, and, where FFmpeg decodes the file as the analyzer must, the
MD5 of the decoded audio. crosscheck_truehd_fixtures.py confirms them with FFmpeg and MediaInfo where the tools read the file.

    python3 scripts/fixtures/make_truehd_fixtures.py [--manifests-only] [--ffmpeg-lossless] [name ...]

--ffmpeg-lossless works the lossless checks of the stereo coding fixtures out again from FFmpeg's decoding; without it they are read from the committed files.
"""

import hashlib
import json
import pathlib
import subprocess
import sys

import make_external_truehd_fixtures as ext
import truehd_model as m

ROOT = pathlib.Path(__file__).resolve().parents[2]
OUT = ROOT / "tests" / "fixtures" / "truehd"
BUILDERS = {}


class Base:
    """The units of an encoder-made fixture, from the first, to be edited: bytearrays and the samples each holds."""

    def __init__(self, name, units, skip=0):
        path = next(p for p in OUT.glob(f"external-{name}.*") if p.suffix in (".thd", ".mlp"))
        data = path.read_bytes()
        framing = m.split_units(data)
        manifest = json.loads(path.with_name(path.name.rsplit(".", 1)[0] + ".expected.json").read_text(encoding="utf-8"))
        n = manifest["sampling"]["unit_samples"]
        counts = [n] * (len(framing) - 1) + [manifest["decoded_samples"] - n * (len(framing) - 1)]
        self.name = name
        self.extension = path.suffix
        self.units = [bytearray(data[o:o + l]) for o, l in framing][skip:skip + units]
        self.counts = counts[skip:skip + units]
        self.unit_samples = n
        self.count = m.Unit(data, framing[0][0], framing[0][1]).sync.count
        self.is_mlp = path.suffix == ".mlp"


class Built:
    """A fixture under construction: pieces ("unit", bytes), ("cut", bytes), ("junk", bytes), the samples of each unit, and what the fault means."""

    def __init__(self, base, description):
        self.base = base
        self.pieces = [["unit", u] for u in base.units]
        self.counts = list(base.counts)
        self.description = description
        self.unreadable = {}
        self.lossless_failures = set()
        self.findings = []
        self.decode_findings = []
        self.ffmpeg = False
        self.extension = base.extension
        self.base.count = base.count

    def unit(self, index):
        return self.pieces[index][1]

    def refresh(self, index, **options):
        m.refresh(self.pieces[index][1], count=self.base.count, is_mlp=False, **options)


def builder(name):
    def register(function):
        BUILDERS[name] = function
        return function
    return register


def substream(unit, k, count):
    parsed = m.Unit(bytes(unit), 0, len(unit), count)
    return parsed.substreams[k]["start"], parsed.substreams[k]["end"]


def finding(code, contains):
    return {"code": code, "contains": contains}


@builder("sync-crc-mismatch")
def sync_crc_mismatch():
    b = Built(Base("truehd-stereo-48k-24", 80), "The CRC of the major sync of unit 32 differs: the unit cannot be read, and the stream waits for the next major sync, 15 units on.")
    b.unit(32)[4 + 28 - 1] ^= 1
    b.refresh(32, sync_crc_too=False)
    b.findings = [finding("truehd.major-sync-crc-mismatch", "is computed over it"), finding("truehd.units-after-damage", "follow damage")]
    return b


@builder("parity-mismatch")
def parity_mismatch():
    b = Built(Base("truehd-stereo-48k-24", 80), "The check nibble of unit 20 is changed, so the parity of its header and directory fails: the unit cannot be read and the next 11 wait for the next major sync.")
    b.unit(20)[0] ^= 0x10
    b.findings = [finding("truehd.parity-mismatch", "does not come out right"), finding("truehd.units-after-damage", "follow damage")]
    return b


@builder("substream-crc-mismatch")
def substream_crc_mismatch():
    b = Built(Base("truehd-stereo-48k-24", 80), "The CRC-8 of unit 10's substream is changed: the unit is read and decodes, the stream is not verified.")
    start, end = substream(b.unit(10), 0, 1)
    b.unit(10)[end - 1] ^= 1
    b.findings = [finding("truehd.substream-crc-mismatch", "differs from the one computed")]
    b.ffmpeg = True
    return b


@builder("substream-parity-mismatch")
def substream_parity_mismatch():
    b = Built(Base("truehd-stereo-48k-24", 80), "The parity byte of unit 11's substream is changed; its CRC-8 does not cover it and holds.")
    start, end = substream(b.unit(11), 0, 1)
    b.unit(11)[end - 2] ^= 0x10
    b.findings = [finding("truehd.substream-parity-mismatch", "0xA9")]
    b.ffmpeg = True
    return b


@builder("restart-crc-mismatch")
def restart_crc_mismatch():
    b = Built(Base("truehd-stereo-48k-24", 80), "The CRC-8 of the restart header in unit 16 differs; the header's values are intact, and the substream's own checks are recomputed.")
    u = b.unit(16)
    start, end = substream(u, 0, 1)
    body = bytearray(u[start:end])
    header = m.restart_header(body, 2)
    m.set_bits(body, header["bit"] + header["bits"], 8, header["crc_computed"] ^ 0x55)
    u[start:end] = body
    b.refresh(16)
    b.findings = [finding("truehd.restart-header-crc-mismatch", "is computed over it")]
    b.ffmpeg = True
    return b


@builder("lossless-check-mismatch")
def lossless_check_mismatch():
    b = Built(Base("truehd-stereo-48k-24", 80), "The lossless check in the restart header of unit 32 is changed, with its CRC-8 and the substream's checks recomputed, so that only the lossless check of the interval before it fails.")
    u = b.unit(32)
    start, end = substream(u, 0, 1)
    body = bytearray(u[start:end])
    header = m.restart_header(body, 2)
    m.set_bits(body, header["bit"] + 89, 8, header["lossless"] ^ 0x5A)
    m.set_restart_crc(body, header)
    u[start:end] = body
    b.refresh(32)
    b.lossless_failures = {(32, 0)}
    b.decode_findings = ["truehd.lossless-check-failed"]
    return b


@builder("audio-bit-flipped")
def audio_bit_flipped():
    b = Built(Base("truehd-stereo-48k-24", 80), "One bit of the coded residual of unit 20 is flipped and the unit's checks are recomputed, so every coded check holds and only the lossless check at the restart header of unit 32 shows it.")
    u = b.unit(20)
    start, end = substream(u, 0, 1)
    # 14 bits before the end of the blocks: FFmpeg's decoder reads the file and reports nothing but the lossless check (found by trying bits from the end back).
    position = (end - 2) * 8 - 1 - 14
    u[position >> 3] ^= 0x80 >> (position & 7)
    b.refresh(20)
    b.lossless_failures = {(32, 0)}
    b.decode_findings = ["truehd.lossless-check-failed"]
    return b


@builder("unit-cut")
def unit_cut():
    b = Built(Base("truehd-stereo-48k-24", 80), "The file ends in the middle of its last unit.")
    last = b.pieces[-1][1]
    b.pieces[-1] = ["cut", last[:len(last) // 2]]
    b.findings = [finding("truehd.unit-cut", "ends inside the access unit")]
    b.unreadable_last = True
    return b


@builder("directory-end-past-unit")
def directory_end_past_unit():
    b = Built(Base("truehd-stereo-48k-24", 80), "The directory of unit 40 puts the end of its substream 100 words past the unit: the unit cannot be read and the next seven wait for the next major sync.")
    u = b.unit(40)
    parsed = m.Unit(bytes(u), 0, len(u), 1)
    at = parsed.dir_start
    word = int.from_bytes(u[at:at + 2], "big")
    u[at:at + 2] = ((word & 0xF000) | min(0xFFF, (word & 0xFFF) + 100)).to_bytes(2, "big")
    b.refresh(40, substreams=False)
    b.findings = [finding("truehd.directory-invalid", "ends past the end of the unit"), finding("truehd.units-after-damage", "follow damage")]
    return b


@builder("data-skipped")
def data_skipped():
    b = Built(Base("truehd-stereo-48k-24", 80), "37 bytes of junk lie between units 20 and 21: the stream is found again at the next major sync, in unit 32.")
    junk = bytes((0xA5 ^ (7 * i)) & 0xFF for i in range(37))
    # The junk and the units up to the next major sync are one stretch the analyzer skips.
    stretch = junk + b"".join(bytes(p[1]) for p in b.pieces[21:32])
    b.pieces[21:32] = [["junk", stretch]]
    b.counts[21:32] = [None]
    b.findings = [finding("truehd.data-skipped", "no access unit that checks out")]
    return b


@builder("leading-units")
def leading_units():
    b = Built(Base("truehd-stereo-48k-24", 72, skip=8), "The stream starts eight units before its first major sync, as a stream cut out of a longer one does.")
    b.findings = [finding("truehd.units-before-major-sync", "before the first major sync")]
    b.ffmpeg = True
    return b


@builder("signature-unexpected")
def signature_unexpected():
    b = Built(Base("truehd-stereo-48k-24", 48), "The signature field of the first major sync is 0xB753, with the CRC recomputed.")
    u = b.unit(0)
    u[4 + 8 + 1] = 0x53
    b.refresh(0)
    b.findings = [finding("truehd.unexpected-value", "signature")]
    b.ffmpeg = True
    return b


@builder("parameters-change")
def parameters_change():
    first = Base("truehd-stereo-48k-24", 40)
    b = Built(first, "A second stream, 96 kHz, follows the first one: its major sync changes the sampling rate. Decoding does not follow the change and the units of the second stretch are not handed to the decoder; the duration counts each stretch at its own rate.")
    other = Base("truehd-stereo-96k-24", 40)
    b.pieces += [["unit", u] for u in other.units]
    b.counts += other.counts
    b.findings = [finding("truehd.stream-parameters-change", "changes the stream's format")]
    return b


def append_extra(b, index, tail):
    """Appends EXTRA_DATA of whole words to a unit, with the unit's length and check nibble set again."""
    u = b.unit(index)
    words = ((u[0] & 0xF) << 8 | u[1]) + len(tail) // 2
    u[0] = (u[0] & 0xF0) | (words >> 8)
    u[1] = words & 0xFF
    u += tail
    b.refresh(index, substreams=False)


def extra(data, parity=None, length=None):
    """EXTRA_DATA of the data and padding given: its first word (the check nibble and the length, one less than the words) and its parity byte."""
    words = (len(data) + 3) // 2
    length = words - 1 if length is None else length
    nibble = 0xF ^ (length >> 8) ^ ((length >> 4) & 0xF) ^ (length & 0xF)
    value = 0xA9
    for byte in data:
        value ^= byte
    return ((nibble << 12) | length).to_bytes(2, "big") + bytes(data) + bytes([value if parity is None else parity])


@builder("extra-data")
def extra_data():
    b = Built(Base("truehd-stereo-48k-24", 24), "Bytes after the substreams of five units: EXTRA_DATA of 5 and of 39 words (unit 1 and 2), padding only (unit 3), EXTRA_DATA whose parity byte differs (unit 4) and one whose check nibble does not fit its length (unit 5), which belongs to no substream.")
    append_extra(b, 1, extra(bytes(range(1, 8))))
    append_extra(b, 2, extra(bytes((7 * i) & 0xFF for i in range(75))))
    append_extra(b, 3, bytes(6))
    append_extra(b, 4, extra(b"abc", parity=0x00))
    wrong = bytearray(extra(b"abc"))
    wrong[0] ^= 0x10
    append_extra(b, 5, wrong)
    b.findings = [finding("truehd.extra-data-parity-mismatch", "differs from the one computed"), finding("truehd.unexpected-value", "belong to no substream")]
    b.ffmpeg = True
    return b


@builder("mlp-trailing-bytes")
def mlp_trailing_bytes():
    b = Built(Base("mlp-stereo-48k-24", 24), "An MLP stream with bytes after the substreams of two units: zeros (unit 1) and what Dolby TrueHD would read as EXTRA_DATA whose parity byte differs (unit 2). MLP has no EXTRA_DATA, so both belong to no substream.")
    append_extra(b, 1, bytes(6))
    append_extra(b, 2, extra(b"abc", parity=0x00))
    b.findings = [finding("truehd.unexpected-value", "belong to no substream")]
    b.ffmpeg = True
    return b


@builder("tiny-truehd-stereo")
def tiny_truehd_stereo():
    b = Built(Base("truehd-stereo-48k-24", 12), "Twelve units of a stereo stream, a major sync and eleven units, for a golden report that lists every node.")
    b.golden_full = True
    b.ffmpeg = True
    return b


@builder("tiny-truehd-51")
def tiny_truehd_51():
    b = Built(Base("truehd-51-48k-24-cholesky", 12), "Twelve units of a 5.1 stream of two substreams, for a golden report that lists every node.")
    b.golden_full = True
    b.ffmpeg = True
    return b


@builder("tiny-mlp-stereo")
def tiny_mlp_stereo():
    b = Built(Base("mlp-stereo-48k-24", 12), "Twelve units of an MLP stream, for a golden report that lists every node.")
    b.golden_full = True
    b.ffmpeg = True
    return b


@builder("mlp-substream-crc-mismatch")
def mlp_substream_crc_mismatch():
    b = Built(Base("mlp-stereo-48k-24", 64), "The CRC-8 of unit 9's substream is changed in an MLP stream: the unit is read and decodes, the stream is not verified.")
    start, end = substream(b.unit(9), 0, 1)
    b.unit(9)[end - 1] ^= 1
    b.findings = [finding("truehd.substream-crc-mismatch", "differs from the one computed")]
    b.ffmpeg = True
    return b


@builder("mlp-sync-crc-mismatch")
def mlp_sync_crc_mismatch():
    b = Built(Base("mlp-stereo-48k-24", 64), "The CRC of the major sync of unit 16 differs in an MLP stream.")
    b.unit(16)[4 + 28 - 1] ^= 1
    b.findings = [finding("truehd.major-sync-crc-mismatch", "is computed over it"), finding("truehd.units-after-damage", "follow damage")]
    return b


def with_substreams(units, base_count, add, atmos, fourth_check=True, fourth_bytes=40):
    """Rewrites units of a two-substream stream with one or two more substreams: a copy of the second (the third) and, for Atmos, a fourth of
    other bytes; the major sync states the count, and with atmos, bit 7 of its substream info."""
    out = []
    for unit in units:
        parsed = m.Unit(bytes(unit), 0, len(unit), base_count)
        sync_length = parsed.sync.length if parsed.sync else 0
        entries = [dict(e) for e in parsed.directory]
        bodies = [bytes(unit[s["start"]:s["end"]]) for s in parsed.substreams]
        bodies.append(bodies[1])
        entries.append(dict(entries[1]))
        if add == 2:
            fourth = bytes((0x3C ^ (i * 29)) & 0xFF for i in range(fourth_bytes))
            bodies.append(fourth)
            entries.append({"extra": False, "non_restart": entries[0]["non_restart"], "check": fourth_check, "reserved": False, "end": 0})
        new = bytearray(unit[:4 + sync_length])
        if parsed.sync:
            new[4 + 16] = (len(bodies) << 4) | (new[4 + 16] & 0x0F)
            if atmos:
                # Bit 7, and 100 in bits 6 to 4, the 8-channel presentation in substream 2, which more than three substreams require.
                new[4 + 17] = (new[4 + 17] & 0x0F) | 0x80 | 0x40
        end_words = 0
        directory = bytearray()
        for e, body in zip(entries, bodies):
            end_words += len(body) // 2
            word = (0x8000 if e["extra"] else 0) | (0x4000 if e["non_restart"] else 0) | (0x2000 if e["check"] else 0) | (0x1000 if e["reserved"] else 0) | end_words
            directory += word.to_bytes(2, "big")
            if e["extra"]:
                directory += e["extra_word"].to_bytes(2, "big")
        new += directory
        for body in bodies:
            new += body
        length = len(new) // 2
        new[0] = (new[0] & 0xF0) | (length >> 8)
        new[1] = length & 0xFF
        m.refresh(new, count=len(bodies))
        out.append(new)
    return out


@builder("three-substreams")
def three_substreams():
    base = Base("truehd-51-48k-24-cholesky", 48)
    b = Built(base, "A 5.1 stream with a third substream, a copy of the second: the highest substream the analyzer reads outputs the presentation, and every presentation has its lossless check.")
    b.pieces = [["unit", u] for u in with_substreams(base.units, 2, 1, False)]
    b.base.count = 3
    b.ffmpeg = True
    return b


@builder("back-center")
def back_center():
    base = Base("truehd-51-48k-24-cholesky", 48)
    b = Built(base, "A 5.1 stream with a third substream, a copy of the second, whose major syncs give the eight-channel presentation left and right, center, a surround pair and a center surround (6.0): the surround pair beside the back center is named side left and side right.")
    b.pieces = [["unit", u] for u in with_substreams(base.units, 2, 1, False)]
    b.base.count = 3
    assignment = (1 << 0) | (1 << 1) | (1 << 3) | (1 << 7)
    for _, unit in b.pieces:
        if m.Unit(bytes(unit), 0, len(unit), 3).sync:
            unit[4 + 6] = (unit[4 + 6] & 0xE0) | (assignment >> 8)
            unit[4 + 7] = assignment & 0xFF
            m.refresh(unit, count=3)
    b.ffmpeg = True
    return b


@builder("atmos-signaled")
def atmos_signaled():
    base = Base("truehd-51-48k-24-cholesky", 48)
    b = Built(base, "A 5.1 stream with a copy of the second substream as the third and a fourth of other bytes, and bit 7 of the substream info set: what a stream with Dolby Atmos signals. The first three substreams are read, the fourth is checked against the directory and its parity byte and CRC-8.")
    b.pieces = [["unit", u] for u in with_substreams(base.units, 2, 2, True)]
    b.base.count = 4
    b.findings = [finding("truehd.atmos-signaled", "Dolby Atmos")]
    b.ffmpeg = True
    return b


@builder("atmos-fourth-substream-damaged")
def atmos_fourth_substream_damaged():
    base = Base("truehd-51-48k-24-cholesky", 48)
    b = Built(base, "As atmos-signaled with a byte of the fourth substream of unit 3 changed, so that its parity byte and CRC-8 both differ. The other substreams are decoded and measured as they are.")
    b.pieces = [["unit", u] for u in with_substreams(base.units, 2, 2, True)]
    b.base.count = 4
    start, _ = substream(b.unit(3), 3, 4)
    b.unit(3)[start + 8] ^= 0x5A
    b.findings = [finding("truehd.atmos-signaled", "Dolby Atmos"), finding("truehd.substream-parity-mismatch", "substream 3"), finding("truehd.substream-crc-mismatch", "substream 3")]
    b.ffmpeg = True
    return b


@builder("atmos-fourth-substream-unchecked")
def atmos_fourth_substream_unchecked():
    base = Base("truehd-51-48k-24-cholesky", 48)
    b = Built(base, "As atmos-signaled with the fourth substream's directory entry saying that it has no parity byte and CRC-8, so it is counted as a substream without checksums.")
    b.pieces = [["unit", u] for u in with_substreams(base.units, 2, 2, True, fourth_check=False)]
    b.base.count = 4
    b.findings = [finding("truehd.atmos-signaled", "Dolby Atmos")]
    b.ffmpeg = True
    return b


@builder("atmos-fourth-substream-empty")
def atmos_fourth_substream_empty():
    base = Base("truehd-51-48k-24-cholesky", 48)
    b = Built(base, "As atmos-signaled with a fourth substream of no bytes whose directory entry says that it has a parity byte and CRC-8: too short for them, which is a finding, while the unit is still read.")
    b.pieces = [["unit", u] for u in with_substreams(base.units, 2, 2, True, fourth_bytes=0)]
    b.base.count = 4
    b.findings = [finding("truehd.atmos-signaled", "Dolby Atmos"), finding("truehd.substream-end-invalid", "Substream 3")]
    b.ffmpeg = True
    return b


@builder("atmos-substream-info-not-permitted")
def atmos_substream_info_not_permitted():
    base = Base("truehd-51-48k-24-cholesky", 24)
    b = Built(base, "As atmos-signaled with 010 in bits 6 to 4 of the substream info, which the description does not permit in a stream of more than three substreams.")
    b.pieces = [["unit", u] for u in with_substreams(base.units, 2, 2, True)]
    b.base.count = 4
    for _, unit in b.pieces:
        if m.Unit(bytes(unit), 0, len(unit), 4).sync:
            unit[4 + 17] = (unit[4 + 17] & 0x8F) | 0x20
            m.refresh(unit, count=4)
    b.findings = [finding("truehd.atmos-signaled", "Dolby Atmos"), finding("truehd.unexpected-value", "does not permit")]
    return b


@builder("substream-without-restart-header")
def substream_without_restart_header():
    base = Base("truehd-51-48k-24-cholesky", 48)
    b = Built(base, "The first block of unit 16's second substream does not state a restart header (its second bit is cleared), though the unit has a major sync: the substream cannot be read.")
    u = b.unit(16)
    start, end = substream(u, 1, 2)
    u[start] &= ~0x40 & 0xFF
    b.refresh(16)
    b.unreadable = {16: 1}
    b.findings = [finding("truehd.substream-without-restart-header", "no restart header"), finding("truehd.units-after-damage", "follow damage")]
    return b


@builder("restart-sync-invalid")
def restart_sync_invalid():
    base = Base("truehd-51-48k-24-cholesky", 48)
    b = Built(base, "The sync of the restart header in unit 16's first substream is damaged (a bit of 0x18F5 flipped), with the substream's checks recomputed: the substream cannot be read.")
    u = b.unit(16)
    start, end = substream(u, 0, 2)
    u[start + 1] ^= 0x04
    b.refresh(16)
    b.unreadable = {16: 0}
    b.findings = [finding("truehd.restart-header-invalid", "does not begin with its sync"), finding("truehd.units-after-damage", "follow damage")]
    return b


@builder("block-size-invalid")
def block_size_invalid():
    base = Base("truehd-stereo-48k-24", 48)
    b = Built(base, "The block size in the first decoding parameters of unit 32 is 0, with the substream's checks recomputed: the substream cannot be read.")
    u = b.unit(32)
    start, end = substream(u, 0, 1)
    body = bytearray(u[start:end])
    header = m.restart_header(body, 2)
    at = header["bit"] + header["bits"] + 8
    # The presence flags' present bit, then the block size's present bit and its nine bits.
    assert (body[at >> 3] >> (7 - (at & 7))) & 1 == 0
    m.set_bits(body, at + 2, 9, 0)
    u[start:end] = body
    b.refresh(32)
    b.unreadable = {32: 0}
    b.findings = [finding("truehd.parameters-invalid", "block size"), finding("truehd.units-after-damage", "follow damage")]
    return b


@builder("splice-channel-count")
def splice_channel_count():
    first = Base("truehd-51-48k-24", 33)
    b = Built(first, "A 5.1 stream of two substreams, then a 4.0 stream of two substreams at the same rate, then the 5.1 stream again, each a run of 33 units cut before its end of stream marker. The decoder was opened for six channels, so it cannot decode the 4.0 stretch and starts again at the next 5.1 major sync; no lossless check is compared across the splices, and none may fail.")
    second = Base("truehd-40-48k-16", 33)
    third = Base("truehd-51-48k-24", 41)
    b.pieces += [["unit", u] for u in second.units] + [["unit", u] for u in third.units]
    b.counts += second.counts + third.counts
    b.findings = [finding("truehd.stream-parameters-change", "channel assignments or bit depth")]
    b.decode_findings = ["decode.frame-invalid"]
    return b


@builder("mlp-group-rates")
def mlp_group_rates():
    base = Base("mlp-51-48k-24", 64)
    b = Built(base, "The major syncs of units 16 and 32 give the second MLP channel group the same depth as the first and the sampling rate code 1: not damage, but not read either. Those units and the ones after them up to the major sync of unit 48 are not read, and the stream goes on there.")
    for index in (16, 32):
        u = b.unit(index)
        assert u[4 + 5] & 0x0F == 0x0F, "the second group has no rate of its own"
        u[4 + 4] = (u[4 + 4] & 0xF0) | (u[4 + 4] >> 4)
        u[4 + 5] = (u[4 + 5] & 0xF0) | 1
        b.refresh(index)
    b.findings = [finding("truehd.unsupported", "different sampling rates"), finding("truehd.unsupported", "carry no major sync")]
    return b


# --- units written again with bits inserted --------------------------------------------------------------------------------------------------

# Where the blocks of the first three units of external-truehd-stereo-48k-24.thd lie, as (start bit, end bit of the decoding parameters, end bit of the
# block's last flag) counted from the first bit of the substream, one list for each unit. Read once from the analyzer's tree of the file (the "Block"
# nodes and their "Decoding Parameters"); a wrong entry makes the fixtures below fail TrueHdFixtureTests, which reads the result.
BLOCKS = [[(0, 224, 561), (561, 888, 1401)], [(0, 38, 759)], [(0, 29, 685)]]


def bits_of_unit(data, start, stop):
    return [(data[i >> 3] >> (7 - (i & 7))) & 1 for i in range(start, stop)]


def rewrite_substream(unit, count, blocks, inserts, replaces=()):
    """The unit (a bytearray) with bits inserted into its first substream and its lengths, padding, parity byte, CRC-8 and parity nibble worked
    out again. inserts maps a bit of the substream to the bits (a list) inserted before it; replaces maps a bit to a bit that replaces it."""
    parsed = m.Unit(bytes(unit), 0, len(unit), count)
    sub = parsed.substreams[0]
    body = bits_of_unit(unit[sub["start"]:sub["end"]], 0, (sub["end"] - sub["start"]) * 8)
    content_end = blocks[-1][2]
    tail = body[content_end:]
    assert not any(tail[:(-content_end) % 16 or 0]), "padding bits are used"
    padding = (-content_end) % 16
    assert len(tail) == padding + 16, "the unit has an end of stream marker"
    bits = body[:content_end]
    for at, value in dict(replaces).items():
        bits[at] = value
    out = []
    for i, value in enumerate(bits):
        out += inserts.get(i, [])
        out.append(value)
    out += [0] * ((-len(out)) % 16)
    data = bytearray(int("".join(map(str, out[i:i + 8])), 2) for i in range(0, len(out), 8))
    data += b"\0\0"
    sync_length = parsed.sync.length if parsed.sync else 0
    head = bytearray(unit[:parsed.dir_end])
    end_words = len(data) // 2
    word = int.from_bytes(head[parsed.dir_start:parsed.dir_start + 2], "big")
    head[parsed.dir_start:parsed.dir_start + 2] = ((word & 0xF000) | end_words).to_bytes(2, "big")
    result = head + data
    words = len(result) // 2
    result[0] = (result[0] & 0xF0) | (words >> 8)
    result[1] = words & 0xFF
    m.refresh(result, count=count)
    return result


@builder("block-size-check")
def block_size_check():
    base = Base("truehd-stereo-48k-24", 3)
    b = Built(base, "The restart header of the first unit states the block size check, so every block carries the 16-bit size field before its residuals and the check byte after them: the three units are written again that way, and their blocks are read.")
    units = []
    for index, unit in enumerate(base.units):
        blocks = BLOCKS[index]
        inserts = {}
        replaces = []
        for start, parameters_end, block_end in blocks:
            data_end = block_end - 1
            inserts[parameters_end] = [int(c) for c in format(16 + data_end - parameters_end, "016b")]
            inserts[data_end] = [0] * 8
        if index == 0:
            parsed = m.Unit(bytes(unit), 0, len(unit), 1)
            sub = parsed.substreams[0]
            header = sub["restart"]
            replaces = [(header["bit"] + 88, 1)]
        new = rewrite_substream(unit, 1, blocks, inserts, replaces)
        if index == 0:
            parsed = m.Unit(bytes(new), 0, len(new), 1)
            sub = parsed.substreams[0]
            body = bytearray(new[sub["start"]:sub["end"]])
            m.set_restart_crc(body, m.restart_header(body, 2))
            new[sub["start"]:sub["end"]] = body
            m.refresh(new, count=1)
        units.append(new)
    b.pieces = [["unit", u] for u in units]
    b.findings = [finding("truehd.block-size-check", "carries the check data")]
    return b


@builder("parameters-change-within-unit")
def parameters_change_within_unit():
    base = Base("truehd-stereo-48k-24", 3)
    b = Built(base, "The second block of the first unit states output shifts, which the first block's parameters do not: the unit changes them within itself.")
    blocks = BLOCKS[0]
    assert len(blocks) == 2
    start, parameters_end, block_end = blocks[1]
    unit = base.units[0]
    parsed = m.Unit(bytes(unit), 0, len(unit), 1)
    sub = parsed.substreams[0]
    body = bits_of_unit(unit[sub["start"]:sub["end"]], 0, (sub["end"] - sub["start"]) * 8)
    # The parameters begin with the presence flags' present bit, the block size's present bit and its nine bits, then the matrices' present bit and
    # the output shifts' present bit.
    at = start + 2
    assert body[at] == 0 and body[at + 1] == 1, "block size present"
    at += 11
    assert body[at] == 0 and body[at + 1] == 0, "no matrices, no output shifts"
    channels = sub["restart"]["matrix_last"] + 1
    new = rewrite_substream(unit, 1, blocks, {at + 2: [0, 0, 0, 1] * channels}, [(at + 1, 1)])
    b.pieces = [["unit", new]] + [["unit", u] for u in base.units[1:]]
    b.findings = [finding("truehd.parameters-change-within-unit", "changes the matrices")]
    return b

# --- the coding of the two-channel presentation's matrices ----------------------------------------------------------------------------------

# A primitive matrix as (output channel, fractional bits, LSB bypass, the coded coefficient of each input channel or None, matrix noise shift). The
# block data of a 24-bit stream written by FFmpeg carries one bypassed bit per sample for its one matrix with LSB bypass, so each coding below keeps one
# matrix with the bypass (a coding without matrices would need the block data written again).
KEEP = [(0, 0, 1, [1])]
FLIP = [(0, 0, 1, [-1])]
LEFT_SIDE = [(1, 0, 1, [1, -1])]
SIDE_RIGHT = [(0, 0, 1, [-1, 1])]
MID_SIDE = [(0, 1, 1, [1, 1]), (1, 0, 0, [1, -1])]
MID_SIDE_WITHOUT_BYPASS = [(0, 1, 0, [1, 1]), (1, 0, 0, [1, -1])]
SINGULAR = [(1, 0, 1, [1])]
LEFT_SIDE_NOISE = [(1, 4, 1, [16, -16, 1])]
SCALE = [(0, 3, 1, [12])]


def to_bits(value, width):
    return [(value >> (width - 1 - i)) & 1 for i in range(width)]


def matrix_bits(matrices, last, noise_type):
    """The bits of a matrix parameters group that states these matrices, its present bit first (docs/design/truehd-format.md, "Matrix parameters")."""
    bits = [1] + to_bits(len(matrices), 4)
    for out, fractional, bypass, coefficients, *shift in matrices:
        bits += to_bits(out, 4) + to_bits(fractional, 4) + [bypass]
        for i in range(last + 1 + (2 if noise_type == 0 else 0)):
            value = coefficients[i] if i < len(coefficients) else None
            if value is None:
                bits.append(0)
            else:
                width = fractional + 2
                assert -(1 << (width - 1)) <= value < (1 << (width - 1))
                bits += [1] + to_bits(value & ((1 << width) - 1), width)
        if noise_type == 1:
            bits += to_bits(shift[0] if shift else 0, 4)
    return bits


def matrix_span(body):
    """Where the matrix parameters group of a substream's first block lies, as (start bit of its present bit, end bit, matrix_last, noise type, the
    restart header or None). The presence flags stay 0xFF, as in every file the fixtures are made from."""
    bits = m._Bits(body, 0)
    assert bits.read(1) == 1, "the block has parameters"
    header = None
    if bits.read(1):
        header = m.restart_header(body, 2)
        bits.at = 2 + header["bits"] + 8
    assert bits.read(1) == 0, "the presence flags are not stated"
    if bits.read(1):
        bits.read(9)
    start = bits.at
    return start, header, bits


def edit_matrices(unit, count, k, matrices, state):
    """The unit (a bytearray) with substream k's first block stating these matrices in place of what its matrix parameters group holds (None: no
    change); state is (matrix_last, noise_type) where the unit carries no restart header."""
    parsed = m.Unit(bytes(unit), 0, len(unit), count)
    sub = parsed.substreams[k]
    body = bytes(unit[sub["start"]:sub["end"]])
    start, header, bits = matrix_span(body)
    last, noise = (header["matrix_last"], header["noise_type"]) if header else state
    if bits.read(1):
        m.read_matrices(bits, last, noise)
    return edit_substream(unit, count, k, start, bits.at, matrix_bits(matrices, last, noise))


def edit_substream(unit, count, k, start, stop, new_bits):
    """The unit with the bits start to stop of substream k's blocks replaced by new_bits, and its lengths, directory, padding, parity byte, CRC-8 and
    parity nibble worked out again. The substream has no end of stream marker."""
    parsed = m.Unit(bytes(unit), 0, len(unit), count)
    subs = parsed.substreams
    body = bits_of_unit(unit[subs[k]["start"]:subs[k]["end"]], 0, (subs[k]["end"] - subs[k]["start"]) * 8)
    content = body[:-16]
    content_end = len(content) - next(i for i, bit in enumerate(reversed(content)) if bit)
    assert len(content) - content_end < 16, "the substream has an end of stream marker or more than padding after its blocks"
    bits = body[:start] + list(new_bits) + body[stop:content_end]
    bits += [0] * ((-len(bits)) % 16)
    data = bytearray(int("".join(map(str, bits[i:i + 8])), 2) for i in range(0, len(bits), 8)) + b"\0\0"
    delta = (len(data) - (subs[k]["end"] - subs[k]["start"])) // 2
    head = bytearray(unit[:parsed.dir_end])
    at = parsed.dir_start
    for j, entry in enumerate(parsed.directory):
        if j >= k:
            word = int.from_bytes(head[at:at + 2], "big")
            head[at:at + 2] = ((word & 0xF000) | ((word & 0xFFF) + delta)).to_bytes(2, "big")
        at += 4 if entry["extra"] else 2
    result = head
    for j, sub in enumerate(subs):
        result += data if j == k else unit[sub["start"]:sub["end"]]
    result += unit[subs[-1]["end"]:]
    words = len(result) // 2
    result[0] = (result[0] & 0xF0) | (words >> 8)
    result[1] = words & 0xFF
    m.refresh(result, count=count)
    return result


def set_assignments(unit, count, k, assignments):
    """The unit with the channel assignment of substream k's restart header replaced, the header's CRC-8 and the substream's checks computed again."""
    parsed = m.Unit(bytes(unit), 0, len(unit), count)
    sub = parsed.substreams[k]
    body = bytearray(unit[sub["start"]:sub["end"]])
    header = m.restart_header(body, 2)
    for i, position in enumerate(assignments):
        m.set_bits(body, header["bit"] + 113 + 6 * i, 6, position)
    m.set_restart_crc(body, header)
    unit[sub["start"]:sub["end"]] = body
    m.refresh(unit, count=count)
    return unit


def stored_lossless_pass(b, substreams, path):
    """Sets the lossless checks to the ones the committed file holds, which lossless_pass worked out from FFmpeg's decoding (run with
    --ffmpeg-lossless to work them out again): the generator then needs no external tool and writes the committed bytes."""
    stored = path.read_bytes()
    units = [m.Unit(stored, o, l, b.base.count) for o, l in m.split_units(stored)]
    assert len(units) == len(b.pieces), f"{path.name} holds {len(units)} units, the builder {len(b.pieces)}: run with --ffmpeg-lossless"
    for k, _ in substreams:
        for index, kept in enumerate(units):
            if len(kept.substreams) <= k or kept.substreams[k]["restart"] is None:
                continue
            value = kept.substreams[k]["restart"]["lossless"]
            unit = b.pieces[index][1]
            sub = m.Unit(bytes(unit), 0, len(unit), b.base.count).substreams[k]
            body = bytearray(unit[sub["start"]:sub["end"]])
            header = m.restart_header(body, 2)
            m.set_bits(body, header["bit"] + 89, 8, value)
            m.set_restart_crc(body, header)
            unit[sub["start"]:sub["end"]] = body
            m.refresh(unit, count=b.base.count)


def lossless_pass(b, substreams):
    """Works the lossless check of every restart header out again from FFmpeg's decoding of the file, since the matrices change the audio: each header
    after the first of its substream states the XOR over the output of the interval before it (docs/design/truehd-format.md, "Lossless check").
    substreams: the substreams to do, each with the arguments that make FFmpeg output its presentation."""
    import tempfile
    base = b.base
    n = base.unit_samples
    data, framing = framing_of(b.pieces)
    with tempfile.TemporaryDirectory() as directory:
        path = pathlib.Path(directory) / f"file{b.extension}"
        path.write_bytes(data)
        for k, options in substreams:
            raw = subprocess.run(["ffmpeg", "-v", "error", *options, "-f", "mlp" if base.is_mlp else "truehd", "-i", str(path), "-f", "s32le", "-"], capture_output=True, check=True).stdout
            import struct
            values = struct.unpack(f"<{len(raw) // 4}i", raw)
            headers = []
            for index, piece in enumerate(b.pieces):
                parsed = m.Unit(bytes(piece[1]), 0, len(piece[1]), base.count)
                if len(parsed.substreams) > k and parsed.substreams[k]["restart"] is not None:
                    headers.append((index, parsed.substreams[k]["restart"]))
            channels = headers[0][1]["matrix_last"] + 1
            assert len(values) == channels * n * len(b.pieces), (len(values), channels, n, len(b.pieces))
            for (previous, earlier), (index, _) in zip(headers, headers[1:]):
                register = 0
                for frame in range(previous * n, index * n):
                    for c in range(channels):
                        register ^= (((values[frame * channels + earlier["assignments"][c]] >> 8) & 0xFFFFFF) << c) & 0xFFFFFFFF
                folded = (register ^ (register >> 8) ^ (register >> 16) ^ (register >> 24)) & 0xFF
                unit = b.pieces[index][1]
                parsed = m.Unit(bytes(unit), 0, len(unit), base.count)
                sub = parsed.substreams[k]
                body = bytearray(unit[sub["start"]:sub["end"]])
                header = m.restart_header(body, 2)
                m.set_bits(body, header["bit"] + 89, 8, folded)
                m.set_restart_crc(body, header)
                unit[sub["start"]:sub["end"]] = body
                m.refresh(unit, count=base.count)


STEREO_INTERVALS = [
    # (what the interval's first unit states, the coding the model must read from it)
    (None, 4), (KEEP, 0), (FLIP, 0), (LEFT_SIDE, 1), (SIDE_RIGHT, 2), (MID_SIDE, 3), (SINGULAR, 4), (LEFT_SIDE_NOISE, 1), ("swapped", 2), (None, 4), (SCALE, 0),
]


@builder("stereo-coding")
def stereo_coding_fixture():
    base = Base("truehd-stereo-48k-24-interval-8", 88)
    b = Built(base, "Eleven restart intervals of eight units, each coding the stereo pair differently by the matrices of its first unit: FFmpeg's channel less half the other, a matrix that keeps its channel, one that flips its sign, left and side, side and right, mid and side by two matrices, a matrix that rebuilds both channels from one, left and side with a noise coefficient, left and side under a restart header that swaps the channel assignment, the first coding again with left and side stated in the fourth unit, in the middle of the interval, and a matrix that scales its channel by 1.5. The lossless checks are worked out again from FFmpeg's decoding.")
    for i, (spec, _) in enumerate(STEREO_INTERVALS):
        unit = b.unit(8 * i)
        if spec == "swapped":
            b.pieces[8 * i][1] = set_assignments(edit_matrices(unit, 1, 0, LEFT_SIDE, None), 1, 0, [1, 0])
        elif spec is not None:
            b.pieces[8 * i][1] = edit_matrices(unit, 1, 0, spec, None)
    # The fourth unit of the last interval has parameters and no restart header; it states left and side.
    b.pieces[8 * 9 + 3][1] = edit_matrices(b.pieces[8 * 9 + 3][1], 1, 0, LEFT_SIDE, (1, 0))
    b.lossless = [(0, [])]
    b.ffmpeg = True
    b.expected_codings = [code for _, code in STEREO_INTERVALS[:9] for _ in range(8)] + [4, 4, 4, 1, 1, 1, 1, 1] + [0] * 8
    return b


@builder("mlp-stereo-coding")
def mlp_stereo_coding():
    base = Base("mlp-stereo-48k-24", 48)
    b = Built(base, "Three restart intervals of sixteen units of an MLP stream, each coding the stereo pair differently by the matrices of its first unit: left and side, mid and side by two matrices, and FFmpeg's channel less half the other. The lossless checks are worked out again from FFmpeg's decoding.")
    b.pieces[0][1] = edit_matrices(b.unit(0), 1, 0, LEFT_SIDE, None)
    b.pieces[16][1] = edit_matrices(b.unit(16), 1, 0, MID_SIDE, None)
    b.lossless = [(0, [])]
    b.ffmpeg = True
    b.expected_codings = [1] * 16 + [3] * 16 + [4] * 16
    return b


# The matrices of a 5.1 presentation in the substream that outputs it, shaped like those of the real file TrueHD.raw: the front channels rebuilt from the
# two-channel presentation's coded channels less the center and the surrounds.
SIX_CHANNELS = [(0, 6, 0, [-64, 0, -45, 0, -45]), (1, 6, 0, [-64, -64, -45, 0, -45, -45]), (2, 6, 0, [10, 20, 30, 40, 50, 60])]
SIX_CHANNELS_AGAIN = [(0, 6, 0, [-64, 0, -45, 0, -45]), (1, 6, 0, [-64, -64, -45, 0, -45, -45]), (2, 6, 0, [-10, 20, -30, 40, -50, 60]), (4, 6, 0, [0, 0, 0, 0, 64, 0])]


@builder("stereo-coding-51")
def stereo_coding_51():
    base = Base("truehd-51-48k-24", 48)
    b = Built(base, "A 5.1 stream of two substreams in three restart intervals of sixteen units. The two-channel presentation of substream 0 is coded as mid and side, then as left and side, then without matrices; substream 1 states matrices over all six channels in the first two intervals. Only substream 0 counts. The lossless checks of both presentations are worked out again from FFmpeg's decoding.")
    b.pieces[0][1] = edit_matrices(edit_matrices(b.unit(0), 2, 0, MID_SIDE_WITHOUT_BYPASS, None), 2, 1, SIX_CHANNELS, None)
    b.pieces[16][1] = edit_matrices(edit_matrices(b.unit(16), 2, 0, [(1, 0, 0, [1, -1])], None), 2, 1, SIX_CHANNELS_AGAIN, None)
    b.lossless = [(0, ["-downmix", "stereo"]), (1, [])]
    b.ffmpeg = True
    b.expected_codings = [3] * 16 + [1] * 16 + [0] * 16
    return b


@builder("stereo-coding-second-block")
def stereo_coding_second_block():
    base = Base("truehd-stereo-48k-24", 3)
    b = Built(base, "The second block of the first unit states left and side, which the first block's FFmpeg matrices do not: the unit codes left and side at its end, and the two units after it keep it.")
    blocks = BLOCKS[0]
    start, parameters_end, block_end = blocks[1]
    unit = base.units[0]
    parsed = m.Unit(bytes(unit), 0, len(unit), 1)
    sub = parsed.substreams[0]
    body = bits_of_unit(unit[sub["start"]:sub["end"]], 0, (sub["end"] - sub["start"]) * 8)
    at = start + 2
    assert body[at] == 0 and body[at + 1] == 1, "block size present"
    at += 11
    assert body[at] == 0, "no matrices"
    last, noise = sub["restart"]["matrix_last"], sub["restart"]["noise_type"]
    new = rewrite_substream(unit, 1, blocks, {at + 1: matrix_bits(LEFT_SIDE, last, noise)[1:]}, [(at, 1)])
    b.pieces = [["unit", new]] + [["unit", u] for u in base.units[1:]]
    b.findings = [finding("truehd.parameters-change-within-unit", "changes the matrices")]
    b.stereo_overrides = {0: 1, 1: 1, 2: 1}
    return b



@builder("samples-out-of-range")
def samples_out_of_range():
    base = Base("truehd-stereo-48k-24-interval-8", 24)
    b = Built(base, "The first unit states four primitive matrices that each multiply channel 0 by -2, which no encoder writes: the channel's samples of the first restart interval leave 24 bits. A decoder writes their low 24 bits, sign-extended, as FFmpeg does; the lossless checks are worked out again from FFmpeg's decoding and hold over those bits.")
    b.pieces[0][1] = edit_matrices(b.unit(0), 1, 0, [(0, 0, 1, [-2]), (0, 0, 0, [-2]), (0, 0, 0, [-2]), (0, 0, 0, [-2])], None)
    b.lossless = [(0, [])]
    b.ffmpeg = True
    b.decode_findings = ["truehd.sample-out-of-range"]
    return b


# --- the channel meaning (Dolby TrueHD (MLP), High-level bitstream description, 7 February 2018, sections 3.3, 4.3 and 4.4) --------------------------

def sync_indices(b):
    return [i for i, piece in enumerate(b.pieces) if piece[1][4:8] == m.SYNC_WORD + b"\xba"]


def set_meaning(unit, offset, width, value):
    """Sets a field of the 64 bits of channel meaning, which start at byte 18 of the major sync (byte 22 of the unit)."""
    m.set_bits(unit, (4 + 18) * 8 + offset, width, value)


def stated_dialogue(channels, lowest, highest=None):
    """An entry of the Stated block, as StatedRouteTests writes it."""
    levels = f"{lowest:.2f}" if highest is None else f"{lowest:.2f} to {highest:.2f}"
    return f"{channels}ch DialogueLevel {levels} LUFS; Dolby TrueHD {channels}ch_dialogue_norm"


@builder("dialogue-normalization")
def dialogue_normalization():
    b = Built(Base("truehd-51-48k-24", 80), "A 5.1 stream whose first major sync states dialogue normalization -23, -27 and -31 LUFS for its 2-, 6- and 8-channel presentations and mixing levels of 105, 100 and 95 dB SPL, and whose later major syncs state -26, the reserved 0 (read as -31) and -29: the levels are listed as ranges. The flags say the 8-channel assignment is read with side and height channels, and it names a top side pair.")
    for n, index in enumerate(sync_indices(b)):
        unit = b.unit(index)
        two, six, eight = (23, 27, 31) if n == 0 else (26, 0, 29)
        # Flag bit 11 and an 8-channel assignment of bits 0 to 4: the top side pair in place of bit 4's surround pair.
        m.set_bits(unit, (4 + 10) * 8 + 4, 1, 1)
        m.set_bits(unit, (4 + 4) * 8 + 19, 13, 0x1F)
        set_meaning(unit, 17, 6, two)
        set_meaning(unit, 23, 6, 35)
        set_meaning(unit, 29, 5, six)
        set_meaning(unit, 34, 6, 30)
        set_meaning(unit, 45, 5, eight)
        set_meaning(unit, 50, 6, 25)
        b.refresh(index)
    b.stated = [stated_dialogue(2, -26, -23), stated_dialogue(6, -31, -27), stated_dialogue(8, -31, -29)]
    return b


def sixteen(description, fields, findings=(), channels=None, speakers=None, spatial=None, objects=None):
    """A 5.1 stream of two substreams whose major syncs set bit 7 of the substream info and carry, in an extension, 16ch_channel_meaning of the
    given fields, each a value and its width, after a dialogue normalization of -27 LUFS and a mixing level of 105 dB SPL. The fields are laid
    out from Dolby TrueHD (MLP), High-level bitstream description, 7 February 2018, sections 3.3 and 4.4, alone."""
    bits = "".join(format(value, f"0{width}b") for value, width in [(27, 5), (35, 6), *fields])
    words = (len(bits) + 4 + 15) // 16 - 1
    extension = int(format(words, "04b") + bits.ljust(16 * (words + 1) - 4, "0"), 2).to_bytes(2 * (words + 1), "big")
    b = Built(Base("truehd-51-48k-24", 80), f"A 5.1 stream of two substreams whose major syncs carry 16ch_channel_meaning in an extension: {description} It is not taken as Dolby Atmos, having fewer than four substreams.")
    for index in sync_indices(b):
        unit = b.unit(index)
        unit[4 + 17] |= 0x80
        unit[4 + 25] |= 0x01
        unit[4 + 26:4 + 26] = extension
        length = ((unit[0] & 0x0F) << 8 | unit[1]) + len(extension) // 2
        unit[0] = (unit[0] & 0xF0) | (length >> 8)
        unit[1] = length & 0xFF
        b.refresh(index)
    b.findings = list(findings)
    # The statistics the analyzer lists, from the fields written here; Intermediate Spatial Format channels are listed only where there are any.
    counts = {"16-Channel Presentation Channels": channels, "16-Channel Presentation Speaker Channels": speakers,
              "16-Channel Presentation Intermediate Spatial Format Channels": spatial or None, "16-Channel Presentation Dynamic Objects": objects}
    b.statistics = {name: value for name, value in counts.items() if value is not None}
    # The file this is built from stores the reserved code 0 for its presentations, which stands for -31 LUFS.
    b.stated = [stated_dialogue(n, -31) for n in (2, 6, 8)] + [stated_dialogue(16, -27)]
    return b


# The fields after the mixing level: the channel count less one (5), dyn_object_only (1), then, for dynamic objects only, lfe_present (1), or the
# content description (4) with, in turn, chan_distribute, a reserved bit, lfe_only and, where that is 0, a reserved bit set to 1 and the channel
# assignment (10); the Intermediate Spatial Format (3); the dynamic object count less one (5).
def counted(channels, *fields):
    return [(channels - 1, 5), *fields]


def feeds(assignment):
    return [(0, 1), (0, 1), (0, 1), (1, 1), (assignment, 10)]


@builder("sixteen-channel-objects")
def sixteen_objects():
    return sixteen("12 channels, all dynamic objects.", counted(12, (1, 1), (0, 1)), channels=12, speakers=0, spatial=0, objects=12)


@builder("sixteen-channel-lfe-objects")
def sixteen_lfe_objects():
    return sixteen("12 channels, an LFE channel and 11 dynamic objects.", counted(12, (1, 1), (1, 1)), channels=12, speakers=1, spatial=0, objects=11)


@builder("sixteen-channel-feeds")
def sixteen_feeds():
    return sixteen("content description 1, loudspeaker feeds L/R, C, LFE and Ls/Rs.", counted(6, (0, 1), (1, 4), *feeds(0b1111)), channels=6, speakers=6, spatial=0, objects=0)


@builder("sixteen-channel-spatial")
def sixteen_spatial():
    return sixteen("content description 2, the 10-channel Intermediate Spatial Format BH7.3.0.0.", counted(10, (0, 1), (2, 4), (2, 3)), channels=10, speakers=0, spatial=10, objects=0)


@builder("sixteen-channel-feeds-spatial")
def sixteen_feeds_spatial():
    return sixteen("content description 3, an LFE channel as the only loudspeaker feed and the 10-channel format BH7.3.0.0.",
                   counted(11, (0, 1), (3, 4), (0, 1), (0, 1), (1, 1), (2, 3)), channels=11, speakers=1, spatial=10, objects=0)


@builder("sixteen-channel-feeds-objects")
def sixteen_feeds_objects():
    return sixteen("content description 5, loudspeaker feeds L/R, C, LFE and Ls/Rs and 5 dynamic objects.", counted(11, (0, 1), (5, 4), *feeds(0b1111), (4, 5)), channels=11, speakers=6, spatial=0, objects=5)


@builder("sixteen-channel-spatial-objects")
def sixteen_spatial_objects():
    return sixteen("content description 6, the 14-channel format BH9.5.0.0 and 2 dynamic objects.", counted(16, (0, 1), (6, 4), (3, 3), (1, 5)), channels=16, speakers=0, spatial=14, objects=2)


@builder("sixteen-channel-all-kinds")
def sixteen_all_kinds():
    return sixteen("content description 7, loudspeaker feeds C and LFE, the 10-channel format BH7.3.0.0 and 2 dynamic objects, the document's example.",
                   counted(14, (0, 1), (7, 4), *feeds(0b110), (2, 3), (1, 5)), channels=14, speakers=2, spatial=10, objects=2)


@builder("sixteen-channel-illegal")
def sixteen_illegal():
    return sixteen("content description 0, which is illegal.", counted(6, (0, 1), (0, 4)), [finding("truehd.sixteen-channel-invalid", "content description 0")], channels=6)


@builder("sixteen-channel-reserved")
def sixteen_reserved():
    return sixteen("content description 4, which is reserved.", counted(6, (0, 1), (4, 4)), [finding("truehd.sixteen-channel-reserved", "content description 4")], channels=6)


@builder("sixteen-channel-count")
def sixteen_count():
    return sixteen("8 channels, but loudspeaker feeds of 6.", counted(8, (0, 1), (1, 4), *feeds(0b1111)), [finding("truehd.sixteen-channel-invalid", "states 8 channels")], channels=8, speakers=6, spatial=0, objects=0)


@builder("sixteen-channel-cut")
def sixteen_cut():
    return sixteen("an extension of one word, which ends before the channel count.", [], [finding("truehd.sixteen-channel-length", "too short")])


# --- the manifests --------------------------------------------------------------------------------------------------------------------------

def framing_of(pieces):
    data = bytearray()
    framing = []
    for kind, piece in pieces:
        framing.append(("unit" if kind in ("unit", "cut") else "skipped", len(data), len(piece)) + ((True,) if kind == "cut" else ()))
        data += piece
    return bytes(data), framing


def manifest_of(b, path, data, framing, previous):
    """The manifest of a built fixture: what the model reads and the analyzer must report."""
    result = m.manifest(data, framing, b.counts, b.unreadable, b.lossless_failures, stereo_overrides=getattr(b, "stereo_overrides", None))
    manifest = {"description": b.description, **result, "findings": b.findings, "decode_findings": b.decode_findings, "regions": [{"name": result["format"], "offset": 0, "length": len(data)}],
                "crosscheck": {"ffmpeg": b.ffmpeg}}
    if getattr(b, "stated", None) is not None:
        manifest["statedLevels"] = b.stated
    if getattr(b, "statistics", None) is not None:
        manifest["statistics"] = b.statistics
    if not getattr(b, "golden_full", False):
        manifest["golden_hides"] = ["frames"]
    if b.ffmpeg:
        if previous is not None and "decoded_pcm_md5" in previous and previous.get("length") == len(data):
            manifest["decoded_pcm_md5"] = previous["decoded_pcm_md5"]
        else:
            values, channels, ff_layout = ext.ffmpeg_pcm(path)
            info = result["stream_infos"][0]
            samples, digest = ext.canonical(values, channels, ff_layout, info["layout"], info["bits_per_sample"])
            assert samples == result["decoded_samples"], f"{path.name}: the model counts {result['decoded_samples']} samples, FFmpeg {samples}"
            manifest["decoded_pcm_md5"] = digest
    return manifest


def main():
    only_manifests = "--manifests-only" in sys.argv
    chosen = [a for a in sys.argv[1:] if not a.startswith("--")]
    count = 0
    for name, function in BUILDERS.items():
        if chosen and name not in chosen:
            continue
        b = function()
        path = OUT / f"built-{name}{b.extension}"
        if getattr(b, "lossless", None):
            if only_manifests:
                # The file holds the lossless checks worked out from FFmpeg's decoding, which this run does not repeat.
                stored = path.read_bytes()
                b.pieces = [["unit", stored[o:o + l]] for o, l in m.split_units(stored)]
            elif "--ffmpeg-lossless" in sys.argv:
                lossless_pass(b, b.lossless)
            else:
                stored_lossless_pass(b, b.lossless, path)
        data, framing = framing_of(b.pieces)
        if getattr(b, "expected_codings", None) is not None:
            status = m.simulate(data, framing)["status"]
            assert m.substream0_codings(data, framing, status) == b.expected_codings, f"{name}: the model reads other codings than the ones the builder wrote"
        manifest_path = ext.manifest_path(path)
        previous = json.loads(manifest_path.read_text(encoding="utf-8")) if manifest_path.exists() else None
        if not only_manifests:
            path.write_bytes(data)
        ext.write_manifest(path, manifest_of(b, path, data, framing, previous))
        count += 1
    print(f"Wrote {count} {'manifests' if only_manifests else 'fixtures'} to {OUT}")


if __name__ == "__main__":
    main()
