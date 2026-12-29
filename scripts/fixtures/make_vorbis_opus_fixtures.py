#!/usr/bin/env python3
"""Writes the byte-exact Vorbis and Opus fixtures in tests/fixtures/ogg.

Pages come from ogg_model.py, packets from vorbis_opus_model.py: Vorbis streams use a minimal setup
header (or a few richer ones) whose audio packets code silence, so libvorbis decodes them; Opus
packets carry frames of zero bytes in every TOC configuration and frame packing, which libopus
decodes. The manifests have the parts make_ogg_fixtures.py describes; a Vorbis stream's entry adds
"vorbis" with the identification header's fields, the comment, the setup header's summary, every
audio packet with its block ("L1" a long block of mode 1, "S0" a short one, or why it codes none) and
the statistics; an Opus stream's adds "opus" with OpusHead's fields, the comment and the data after
it, every audio packet with each stream's TOC (configuration, stereo flag, code, frames) and the
statistics. The expectations are worked out by vorbis_opus_model.py from the specifications.

Standard library only and deterministic, so CI reruns it and fails when the committed files differ.
"""

import pathlib
import random
import struct

import make_ogg_fixtures as hand
import make_ogg_matroska_damaged_units_fixtures as damaged
import ogg_model as m
import vorbis_opus_model as v
import vorbis_walk as w
import joint_stereo

VENDOR = b"Encspect fixture"


# --- Expectations ---------------------------------------------------------------------------------


def positions_of(page_ends, first_audio):
    out = []
    for r, ends, clean in page_ends:
        # A first position on a page that fails its CRC does not start the stream (the analyzer judges the start on the first page that passes).
        if ends and r["granule"] != -1 and ends[-1] >= first_audio and (out or r.get("crc_ok", True)):
            out.append((ends[-1] - first_audio, r["granule"], bool(r["flags"] & m.EOS) and clean))
    return out


def comment_accepted(packet):
    """What libvorbis 1.3.7 checks of the comment header (_vorbis_unpack_comment): the lengths of the vendor string and of each comment lie inside the packet, and a framing bit follows."""
    if len(packet) < 15 or packet[:7] != b"\x03vorbis":
        return False
    body = packet[7:]
    bits = len(body) * 8
    position = 0
    def take(count):
        nonlocal position
        value = int.from_bytes(body[position // 8:position // 8 + count // 8], "little")
        position += count
        return value
    vendor = take(32)
    if vendor > len(body) - 8:
        return False
    position += vendor * 8
    if position + 32 > bits:
        return False
    comments = take(32)
    if comments > (len(body) - position // 8) >> 2:
        return False
    for _ in range(comments):
        if position + 32 > bits:
            return False
        length = take(32)
        if length > len(body) - position // 8:
            return False
        position += length * 8
    if position >= bits:
        return False
    return (body[position // 8] >> (position % 8)) & 1 == 1


def expect_vorbis(entry, data, packets, page_ends, s):
    ident = packets[0]["data"]
    fields = v.vorbis_identification_fields(ident)
    channels = ident[11] if len(ident) >= 30 else 0
    vorbis = {"header": fields}
    first_audio = 3
    setup = None
    if len(packets) > 1 and packets[1]["data"][:7] == b"\x03vorbis":
        vorbis["comment"] = m.read_comment(packets[1]["data"][7:])
    if len(packets) > 2 and packets[2]["data"][:7] == b"\x05vorbis":
        setup = v.read_setup(packets[2]["data"], channels)
        vorbis["setup"] = {"value": setup["value"], "groups": setup["groups"]}
    audio = packets[first_audio:]
    gaps = [i - first_audio for i, p in enumerate(packets) if p["gap"] and i >= first_audio]
    cuts = [i - first_audio for i, p in enumerate(packets) if p["cut"] and i >= first_audio]
    # The coded bandwidth is read where libvorbis would accept the three headers: the setup header raises no finding but an info, the identification header is one it decodes
    # (version 0, framing bit, channels and rate above 0, block sizes 64 to 8192) and the comment header's lengths lie inside the packet and its framing bit is set.
    hertz = None
    if setup and not [c for c in setup["problems"] if c != "vorbis.header-extra-data"] and ident[:7] == b"\x01vorbis" and len(ident) >= 30 and ident[11] > 0 and ident[12:16] != bytes(4) \
            and ident[29] & 1 and int.from_bytes(ident[7:11], "little") == 0 and 6 <= ident[28] & 15 <= ident[28] >> 4 <= 13 and int.from_bytes(ident[12:16], "little") <= 2 ** 31 - 1 \
            and comment_accepted(packets[1]["data"]):
        hertz = w.hertz(ident, packets[2]["data"], [p["data"] for p in audio])
    result = v.vorbis_expectations(ident, setup, [(p["offset"], p["data"], p["ranges"]) for p in audio], positions_of(page_ends, first_audio), gaps, cuts=cuts, hertz=hertz)
    vorbis.update({"packets": result["packets"], "blocks": result["blocks"], "statistics": result["statistics"]})
    if s.get("encoder"):
        vorbis["encoder"] = s["encoder"]
    if s.get("writer"):
        vorbis["writer"] = s["writer"]
    entry["vorbis"] = vorbis
    entry["model_findings"] = sorted(set(result["findings"] + (setup["problems"] if setup else [])))
    info = result["stream_info"]
    if info and channels:
        info["channel_mode"] = v.VORBIS_LAYOUTS[channels][0] if channels in v.VORBIS_LAYOUTS else f"{channels} channels"
        if channels == 2 and v.vorbis_is_coupled(setup, result["used_modes"]):
            info["channel_mode"] = "Joint stereo"
    if info and s.get("encoder"):
        info["encoder"], info["encoder_confidence"] = s["encoder"]["name"], s["encoder"]["confidence"]
    if info and s.get("writer"):
        info["writer"], info["writer_confidence"] = s["writer"]["name"], s["writer"]["confidence"]
    return entry, info


def expect_opus(entry, data, packets, page_ends, s):
    head = packets[0]["data"]
    opus = {"header": v.opus_head_fields(head)}
    first_audio = 1
    if len(packets) > 1 and packets[1]["data"][:8] == b"OpusTags":
        first_audio = 2
        tags = packets[1]["data"]
    if len(packets) > 1 and packets[1]["data"][:8] == b"OpusTags" and len(packets[1]["data"]) > 8:
        comment = m.read_comment(tags[8:])
        opus["comment"] = comment
        end = 8 + comment_end(tags[8:])
        if end < len(tags):
            opus["extra"] = f"{m.plural(len(tags) - end, 'byte', 'bytes')}, {'binary data to keep' if tags[end] & 1 else 'padding, which may be discarded'}"
    audio = packets[first_audio:]
    gaps = [i - first_audio for i, p in enumerate(packets) if p["gap"] and i >= first_audio]
    cuts = [i - first_audio for i, p in enumerate(packets) if p["cut"] and i >= first_audio]
    result = v.opus_expectations(head, [(p["offset"], p["data"], p["ranges"]) for p in audio], positions_of(page_ends, first_audio), gaps, cuts)
    opus.update({"packets": result["packets"], "tocs": result["tocs"], "statistics": result["statistics"]})
    if s.get("encoder"):
        opus["encoder"] = s["encoder"]
    if s.get("writer"):
        opus["writer"] = s["writer"]
    entry["opus"] = opus
    entry["model_findings"] = sorted(set(result["findings"]))
    return entry, result["stream_info"]


def comment_end(data):
    """Where a Vorbis comment that fits its data ends."""
    length = struct.unpack_from("<I", data, 0)[0]
    position = 4 + length
    count = struct.unpack_from("<I", data, position)[0]
    position += 4
    for _ in range(count):
        position += 4 + struct.unpack_from("<I", data, position)[0]
    return position


hand.CODECS["Vorbis"] = expect_vorbis
hand.CODECS["Opus"] = expect_opus


class Fixture(hand.Fixture):
    def write(self):
        super().write()
        # Every finding the models predict must be listed, with the text its message holds.
        import json
        path = hand.OUT / (self.name + ".expected.json")
        manifest = json.loads(path.read_text(encoding="utf-8"))
        listed = {f["code"] for f in self.findings}
        for stream in manifest["streams"]:
            missing = set(stream.pop("model_findings", [])) - listed - {"vorbis.header-extra-data"}
            if missing:
                raise SystemExit(f"{self.name}: the model predicts {sorted(missing)}, which the fixture does not list")
        if getattr(self, "stated", None) is not None:
            manifest["statedLevels"] = self.stated
        path.write_text(json.dumps(joint_stereo.apply(path, manifest), indent=1, ensure_ascii=False) + "\n", encoding="utf-8")


# --- Vorbis streams -------------------------------------------------------------------------------

LONG, SHORT = 11, 8


def returned(blocks, b0=1 << SHORT, b1=1 << LONG):
    """The samples each audio packet returns by the overlap rule (section 4.3.8), from its block
    flags (None for a packet that codes no block)."""
    out, previous = [], None
    for flag in blocks:
        if flag is None:
            out.append(0)
            continue
        size = b1 if flag else b0
        out.append(0 if previous is None else previous // 4 + size // 4)
        previous = size
    return out


def vorbis_audio_packets(blocks, channels, mode_count=2, sizes=None):
    """Audio packets of the minimal codec for a list of block flags (1 long, 0 short), with window
    flags that match the neighbors, padded with zero bytes to the given sizes."""
    out = []
    for i, flag in enumerate(blocks):
        previous = blocks[i - 1] if i > 0 else 1
        following = blocks[i + 1] if i + 1 < len(blocks) else 1
        packet = v.vorbis_audio(flag, mode_count, flag == 1, previous, following, channels)
        if sizes:
            packet += bytes(max(0, sizes[i % len(sizes)] - len(packet)))
        out.append(packet)
    return out


def vorbis_stream(channels, rate, blocks, comments=(), sizes=None, end_trim=0, start_offset=0, coupling=None, bitrates=(0, 0, 0), setup=None,
                  ident=None, audio=None, vendor=VENDOR):
    """The packets and granule positions of a Vorbis stream: the headers at 0, then each audio
    packet's returned samples plus the start offset; end_trim less on the last."""
    packets = [ident or v.vorbis_identification(channels, rate, (SHORT, LONG), bitrates),
               v.vorbis_comment_header(vendor, list(comments)),
               setup or v.vorbis_setup(channels, coupling=coupling)]
    audio = audio if audio is not None else vorbis_audio_packets(blocks, channels, sizes=sizes)
    packets += audio
    total, granules = start_offset, [0, 0, 0]
    for r in returned(blocks):
        total += r
        granules.append(total)
    granules[-1] -= end_trim
    return packets, granules


class Cuts:
    """Pages by packets rather than segments: each entry is how many packets a page completes,
    turned into segment counts once the packets are known."""

    def __init__(self, *groups):
        self.groups = list(groups)

    def segments(self, packets):
        out, index = [], 0
        for count in self.groups:
            if index >= len(packets):
                break
            out.append(sum(len(m.lacing_of(len(p))) for p in packets[index:index + count]))
            index += count
        return out


def vorbis_cuts(audio_count, per_page=16):
    """libvorbis' layout: the identification header alone, the comment and setup on the second
    page, then the audio."""
    return Cuts(1, 2, *[per_page] * (audio_count // per_page + 1))


def pages_for(serial, packets, granules, cuts):
    return m.pages_for(serial, packets, granules, cuts.segments(packets) if isinstance(cuts, Cuts) else cuts)


def single(name, packets, granules, cuts, serial=0x0B0B0001, extension=".ogg", **stream):
    f = Fixture(name, extension)
    if stream.get("codec") == "Vorbis":
        f.crosscheck = {"valid": True, "skip": {}}
    pages = pages_for(serial, packets, granules, cuts)
    for p in pages:
        f.w.write(p)
    f.stream(serial, pages, **stream)
    return f


def switching(count, attacks=(10, 30)):
    """Long blocks with short ones around each attack, as an encoder switches at transients."""
    blocks = [1] * count
    for a in attacks:
        for i in range(a, min(a + 4, count)):
            blocks[i] = 0
    return blocks


def vorbis_mono():
    blocks = switching(48)
    packets, granules = vorbis_stream(1, 44100, blocks, comments=[b"TITLE=Minimal Vorbis"], end_trim=300)
    f = single("vorbis-minimal-mono", packets, granules, vorbis_cuts(len(blocks)), codec="Vorbis")
    f.write()


def vorbis_writer_claims_differ():
    # Three ENCODER fields that name different software, the last LAME, which writes MPEG audio: the writer is the first.
    blocks = switching(24)
    packets, granules = vorbis_stream(1, 44100, blocks, comments=[b"ENCODER=Foo Muxer 1.0", b"ENCODER=Bar Tool 2.0", b"ENCODER=LAME 3.100"])
    f = single("vorbis-writer-claims-differ", packets, granules, vorbis_cuts(len(blocks)), codec="Vorbis")
    f.finding("vorbis.writer-claim-differs", "ENCODER field names \"Bar Tool 2.0\"")
    f.finding("vorbis.writer-other-format", "which writes MPEG audio, not Vorbis")
    f.write()


def vorbis_encoder_other_format():
    # A libavcodec encoder ID of another codec in the ENCODER field never becomes the encoder, and a finding says it is not Vorbis'.
    blocks = switching(24)
    packets, granules = vorbis_stream(1, 44100, blocks, comments=[b"ENCODER=Lavc60.31.102 libopus"])
    f = single("vorbis-encoder-other-format", packets, granules, vorbis_cuts(len(blocks)), codec="Vorbis")
    f.finding("vorbis.encoder-other-format", "ENCODER field names \"Lavc60.31.102 libopus\"")
    f.write()


def vorbis_encoder_vendor_wins():
    # The same foreign ID, and one of libvorbis' own, next to libvorbis' vendor string: the vendor names the encoder, both IDs stay as evidence under it.
    blocks = switching(24)
    packets, granules = vorbis_stream(1, 44100, blocks, comments=[b"ENCODER=Lavc60.31.102 libopus", b"ENCODER=Lavc60.31.102 libvorbis"], vendor=b"Xiph.Org libVorbis I 20200704 (Reducing Environment)")
    f = single("vorbis-encoder-vendor-wins", packets, granules, vorbis_cuts(len(blocks)), codec="Vorbis")
    f.finding("vorbis.encoder-other-format", "ENCODER field names \"Lavc60.31.102 libopus\"")
    f.write()


def vorbis_encoder_fields():
    # A foreign ENCODER field before an own one, with no vendor that names an encoder: every field is weighed, so ffmpeg's libvorbis ID names the encoder.
    blocks = switching(24)
    packets, granules = vorbis_stream(1, 44100, blocks, comments=[b"ENCODER=Lavc60.31.102 libopus", b"ENCODER=Lavc60.31.102 libvorbis"])
    f = single("vorbis-encoder-fields", packets, granules, vorbis_cuts(len(blocks)), codec="Vorbis")
    f.finding("vorbis.encoder-other-format", "ENCODER field names \"Lavc60.31.102 libopus\"")
    f.write()


def vorbis_stereo():
    # Two channels coupled by one square polar step, all three bitrate hints equal, and packets of
    # varying sizes, two of which span pages.
    blocks = switching(40, attacks=(5, 20))
    sizes = [30, 45, 61, 700, 52, 38, 1200, 44]
    packets, granules = vorbis_stream(2, 48000, blocks, comments=[b"ARTIST=Encspect"], sizes=sizes, coupling=[(0, 1)], bitrates=(128000, 128000, 128000),
                                      end_trim=1000)
    f = single("vorbis-stereo-coupled", packets, granules, [1, 2, 3, 2, 5, 9, 9, 9, 9], serial=0x0B0B0002, codec="Vorbis")
    f.write()


def vorbis_surround():
    # Six channels, which section 4.3.9 orders as 5.1, with two coupling steps.
    blocks = [1] * 20
    packets, granules = vorbis_stream(6, 48000, blocks, coupling=[(0, 2), (3, 4)], bitrates=(0, 256000, 0), end_trim=50)
    f = single("vorbis-surround-51", packets, granules, vorbis_cuts(len(blocks)), serial=0x0B0B0006, codec="Vorbis")
    f.write()


def vorbis_start_offset():
    # A stream cut from a longer one: the first audio page, which ends after the second audio
    # packet as section A.2 asks, has a granule position 44100 samples beyond what the packets
    # return.
    blocks = [1] * 30
    packets, granules = vorbis_stream(2, 44100, blocks, start_offset=44100, end_trim=100)
    f = single("vorbis-start-offset", packets, granules, [1, 2, 2, 10, 20], serial=0x0B0B0007, codec="Vorbis")
    f.finding("vorbis.start-offset", "starts the stream at a later time")
    f.write()


def vorbis_start_trim():
    # Samples discarded at the start: the first audio page's granule position is 500 below the
    # samples the first two packets return, within the 1024 they return.
    blocks = [1] * 30
    packets, granules = vorbis_stream(2, 44100, blocks, start_offset=-500)
    f = single("vorbis-start-trimming", packets, granules, [1, 2, 2, 10, 20], serial=0x0B0B0008, codec="Vorbis")
    f.write()


def vorbis_end_trim_large():
    # The last granule position is 3100 samples below what the packets return, where the last packet returns 1024 (section A.2 lets
    # a position indicate "less audio data than the final packet would normally return"); libvorbis strips only the 1024 it has
    # buffered for that packet, which oggdec's output confirms.
    blocks = [1] * 30
    packets, granules = vorbis_stream(1, 44100, blocks, end_trim=3100)
    f = single("vorbis-end-trimming-large", packets, granules, [1, 2, 2, 10, 14], serial=0x0B0B000A, codec="Vorbis")
    f.finding("vorbis.end-trimming-large", "trims 3100 samples from the end, more than the 1024 the last audio packet returns")
    f.crosscheck = {"valid": True, "skip": {}}
    f.write()


def vorbis_granule_errors():
    # A first audio page that discards more than the first two packets return and does not end
    # after the second packet, a granule position in the middle that does not match the packets,
    # and a last one beyond what the packets return.
    blocks = [1] * 30
    packets, granules = vorbis_stream(1, 44100, blocks, start_offset=-3000)
    granules[3 + 15] += 77
    granules[-1] += 2000
    f = single("vorbis-granule-errors", packets, granules, [1, 2, 5, 11, 20], serial=0x0B0B0009, codec="Vorbis")
    f.finding("vorbis.start-page-layout", "ends after audio packet 5")
    f.finding("vorbis.start-trimming-large", "discards 3000 samples at the start, more than the 1024")
    f.finding("vorbis.granule-inconsistent", "not match the samples the packets before")
    f.finding("vorbis.granule-beyond-packets", "samples beyond the count continued from the granule position before it")
    f.write()


def vorbis_packet_repeated():
    # An audio packet written twice in the middle of a page, the granule positions as they were before the repeat (so from the
    # page that holds it they are 1024 below what the packets return), and the last position 500 below its page's: libvorbis
    # continues its count from every page's position, so it trims the 500 and writes the repeated packet's 1024 samples, which
    # oggdec's output confirms. Counted from the first page, the trim would be 1524, more than the 1024 the last packet returns.
    blocks = [1] * 30
    packets, granules = vorbis_stream(1, 44100, blocks, end_trim=500)
    at = 3 + 14
    packets.insert(at + 1, packets[at])
    granules.insert(at + 1, granules[at])
    f = single("vorbis-packet-repeated", packets, granules, Cuts(1, 2, 8, 12, 11), serial=0x0B0B000B, codec="Vorbis")
    f.finding("vorbis.granule-inconsistent", "not match the samples the packets before")
    f.write()


def vorbis_granule_midstream():
    # The positions from the 16th audio packet on (the page that ends at the 20th, and the last) are 300 below what the packets
    # return, and the last is 500 below its page's: the end trimming is counted from the latest page's position (libvorbis does so
    # at every page), so it is the 500, not the 800 that counting from the first page would give.
    blocks = [1] * 30
    packets, granules = vorbis_stream(1, 44100, blocks, end_trim=500)
    for i in range(3 + 15, len(granules)):
        granules[i] -= 300
    f = single("vorbis-granule-midstream", packets, granules, Cuts(1, 2, 8, 12, 11), serial=0x0B0B000C, codec="Vorbis")
    f.finding("vorbis.granule-inconsistent", "not match the samples the packets before")
    f.write()


def vorbis_granule_extreme():
    # A position in the middle at the smallest 64-bit value: the count continues from it, and the last position is far beyond it,
    # so nothing is trimmed and no figure overflows (libvorbis writes all 29,696 samples).
    blocks = [1] * 30
    packets, granules = vorbis_stream(1, 44100, blocks, end_trim=500)
    granules[3 + 19] = -(1 << 63)
    f = single("vorbis-granule-extreme", packets, granules, Cuts(1, 2, 8, 12, 10), serial=0x0B0B000D, codec="Vorbis")
    f.finding("vorbis.granule-inconsistent", "not match the samples the packets before")
    f.finding("vorbis.granule-beyond-packets", "beyond the count continued from the granule position before it")
    f.finding("ogg.granule-backwards", "goes back once")
    f.crosscheck = {"valid": False, "oggz_validate": ["Granulepos decreasing within track"], "not_compared": {
        "oggdec, ogginfo and ffprobe": "oggz validate refuses the position that decreases; oggdec writes the 29,696 samples the manifest expects (OggFixtureTests holds that constant)"}}
    f.write()


def vorbis_empty_carrier():
    # The last packet of a page is empty and carries a position 1,024 low: libvorbis is given no position with a packet it refuses,
    # and loses its count at the packet after it, so the position is not taken and the last page cuts nothing (29,696 samples).
    blocks = [1] * 30
    packets, granules = vorbis_stream(1, 44100, blocks, end_trim=500)
    packets.insert(3 + 20, b"")
    granules.insert(3 + 20, granules[3 + 19] - 1024)
    f = single("vorbis-empty-carrier", packets, granules, Cuts(1, 2, 8, 13, 10), serial=0x0B0B000E, codec="Vorbis")
    f.finding("vorbis.empty-packet", "empty")
    f.write()


def vorbis_end_page_repeated():
    # The end-of-stream page written twice: libvorbis trims the 500 at the first, loses its count at the hole libogg reports for the
    # copy, and trims nothing at the copy (30,720 less 500 plus the copy's packets).
    blocks = [1] * 30
    packets, granules = vorbis_stream(1, 44100, blocks, end_trim=500)
    serial = 0x0B0B000F
    pages = pages_for(serial, packets, granules, Cuts(1, 2, 8, 12, 10))
    pages = pages + [pages[-1]]
    f = Fixture("vorbis-end-page-repeated", ".ogg")
    f.crosscheck = {"valid": True, "skip": {}}
    for page in pages:
        f.w.write(page)
    f.stream(serial, pages, codec="Vorbis")
    f.finding("ogg.page-after-eos", "comes after its end-of-stream page")
    f.finding("ogg.sequence-repeat", "pages are repeated or out of order")
    f.crosscheck = {"valid": False, "oggz_validate": ["missing *** bos"], "not_compared": {
        "oggz dump, ogginfo and ffprobe": "oggz validate refuses the copy of the last page (it reads it as a second stream's first page); oggdec writes the 39,436 samples the manifest expects (OggFixtureTests holds that constant)"}}
    f.write()


def vorbis_eos_then_eos():
    # An end-of-stream page 500 below its packets, then a page that follows in sequence and also ends the stream, 300 below its
    # own: libvorbis takes the first page's position as its count, so the second page trims 300 and the file 800 (oggdec 28,896).
    blocks = [1] * 30
    packets, granules = vorbis_stream(1, 44100, blocks)
    for i in range(3 + 19, len(granules)):
        granules[i] -= 500
    granules[-1] -= 300
    serial = 0x0B0B0010
    pages = pages_for(serial, packets, granules, Cuts(1, 2, 8, 12, 10))
    pages[3].flags |= 4
    f = Fixture("vorbis-eos-then-eos", ".ogg")
    f.finding("ogg.page-after-eos", "come after its end-of-stream page" if "mid" in "vorbis-eos-then-eos" else "comes after its end-of-stream page")
    f.crosscheck = {"valid": False, "oggz_validate": ["missing *** bos"], "not_compared": {
        "oggz dump, ogginfo and ffprobe": "oggz validate reads the pages after the end of the stream as another stream and refuses them; oggdec writes the 28,896 samples the manifest expects (OggFixtureTests holds that constant)"}}
    for page in pages:
        f.w.write(page)
    f.stream(serial, pages, codec="Vorbis")
    f.write()


def vorbis_eos_mid_then_more():
    # An end-of-stream page 500 below its packets in the middle, then a normal page that follows from it and a last page 300 below:
    # the pages after the first are consistent with the position libvorbis took at the end-of-stream page (oggdec 28,896).
    blocks = [1] * 30
    packets, granules = vorbis_stream(1, 44100, blocks)
    for i in range(3 + 19, len(granules)):
        granules[i] -= 500
    granules[-1] -= 300
    serial = 0x0B0B0011
    pages = pages_for(serial, packets, granules, Cuts(1, 2, 8, 12, 5, 5))
    pages[3].flags |= 4
    f = Fixture("vorbis-eos-mid-then-more", ".ogg")
    f.finding("ogg.page-after-eos", "come after its end-of-stream page" if "mid" in "vorbis-eos-mid-then-more" else "comes after its end-of-stream page")
    f.crosscheck = {"valid": False, "oggz_validate": ["missing *** bos"], "not_compared": {
        "oggz dump, ogginfo and ffprobe": "oggz validate reads the pages after the end of the stream as another stream and refuses them; oggdec writes the 28,896 samples the manifest expects (OggFixtureTests holds that constant)"}}
    for page in pages:
        f.w.write(page)
    f.stream(serial, pages, codec="Vorbis")
    f.write()


def vorbis_first_extreme():
    # The first audio page's position at the smallest 64-bit value: the start trimming is the 1,024 the first two blocks return,
    # and the end trimming the 500 (oggdec 28,172).
    blocks = [1] * 30
    packets, granules = vorbis_stream(1, 44100, blocks, end_trim=500)
    granules[3 + 7] = -(1 << 63)
    f = single("vorbis-first-extreme", packets, granules, Cuts(1, 2, 8, 12, 10), serial=0x0B0B0012, codec="Vorbis")
    f.finding("vorbis.start-page-layout", "ends after audio packet")
    f.finding("vorbis.start-trimming-large", "at least 9223372036854775807 samples")
    f.finding("vorbis.granule-inconsistent", "not match the samples the packets before")
    f.finding("ogg.granule-backwards", "goes back once")
    f.crosscheck = {"valid": False, "oggz_validate": ["Granulepos decreasing within track"], "not_compared": {
        "oggdec, ogginfo and ffprobe": "oggz validate refuses the position that decreases; oggdec writes the 28,172 samples the manifest expects (OggFixtureTests holds that constant)"}}
    f.write()


def vorbis_skip_before_first():
    # An empty packet between the first two audio packets, then a first position 500 below the packets: libvorbis loses its count
    # at the packet after the empty one and measures the position by the samples since, so it trims nothing (the libvorbis run with
    # the granule positions writes 29,696; oggdec writes 28,672, a reader behavior like the one of vorbis-packet-errors.ogg).
    blocks = [1] * 30
    packets, granules = vorbis_stream(1, 44100, blocks, start_offset=-500)
    packets.insert(3 + 1, b"")
    granules.insert(3 + 1, -1)
    f = single("vorbis-skip-before-first", packets, granules, Cuts(1, 2, 3, 12, 16), serial=0x0B0B0013, codec="Vorbis")
    f.finding("vorbis.empty-packet", "empty")
    f.finding("vorbis.start-page-layout", "ends after audio packet")
    f.crosscheck["skip"]["oggdec"] = ("oggdec writes 28,672 samples, 1,024 fewer than the libvorbis run with the granule positions, which the manifest follows (29,696): "
                                   "the reader's handling of a refused packet is not modeled, as in vorbis-packet-errors.ogg")
    f.write()


def vorbis_skip_then_small():
    # An empty packet in the middle, then a page whose position is far below the samples counted since: libvorbis drops the
    # samples of that page's last packet, at most the 1,024 it returns (oggdec and the libvorbis run: 28,672).
    blocks = [1] * 30
    packets, granules = vorbis_stream(1, 44100, blocks, end_trim=500)
    packets.insert(3 + 10, b"")
    granules.insert(3 + 10, -1)
    granules[3 + 20] = 1000
    f = single("vorbis-skip-then-small", packets, granules, Cuts(1, 2, 8, 13, 10), serial=0x0B0B0014, codec="Vorbis")
    f.finding("ogg.granule-backwards", "goes back once")
    f.finding("vorbis.empty-packet", "empty")
    f.finding("vorbis.granule-beyond-packets", "beyond the count continued from the granule position before it")
    f.crosscheck = {"valid": False, "oggz_validate": ["Packet out of order"], "not_compared": {
        "oggdec, ogginfo and ffprobe": "oggz validate refuses the position that goes back; oggdec writes the 28,672 samples the manifest expects (OggFixtureTests holds that constant)"}}
    f.write()


def vorbis_short_start_trim():
    # Four short blocks, a first position 900 below the packets, and the first page ending after the fifth audio packet: libvorbis
    # discards no more than that packet returns (64 + 512), not the 128 of the first two blocks (oggdec 25,684).
    blocks = [0] * 4 + [1] * 26
    packets, granules = vorbis_stream(1, 44100, blocks, start_offset=-900, end_trim=300)
    f = single("vorbis-short-start-trim", packets, granules, Cuts(1, 2, 5, 12, 13), serial=0x0B0B0015, codec="Vorbis")
    f.finding("vorbis.start-page-layout", "ends after audio packet 5")
    f.finding("vorbis.start-trimming-large", "discards 900 samples at the start, more than the 128")
    f.write()


def vorbis_packet_errors():
    # Three modes, so the mode takes two bits and 3 is undefined; window flags that contradict the
    # neighbors; a packet with the type bit set; and an empty packet.
    modes = ((0, 0), (1, 0), (1, 0))
    setup = v.vorbis_setup(1, modes=modes)
    blocks = [1] * 12
    audio = [v.vorbis_audio(1, 3, True, 1, 1) for _ in blocks]
    audio[3] = v.vorbis_audio(2, 3, True, 0, 1)                   # previous flag says short
    audio[6] = v.vorbis_audio(1, 3, True, 1, 0)                   # next flag says short
    w = v.BitWriter()
    w.put(0, 1)
    w.put(3, 2)
    audio.insert(8, w.bytes())                                     # mode 3 is undefined
    audio.insert(9, b"\x01 not audio")
    audio.insert(10, b"")
    flags = [1] * 8 + [None, None, None] + [1] * 4
    packets = [v.vorbis_identification(1, 22050, (SHORT, LONG)), v.vorbis_comment_header(VENDOR, []), setup] + audio
    total, granules = 0, [0, 0, 0]
    for r in returned(flags):
        total += r
        granules.append(total)
    f = single("vorbis-packet-errors", packets, granules, vorbis_cuts(len(audio)), serial=0x0B0B000A, codec="Vorbis")
    f.crosscheck["skip"]["oggdec"] = ("libvorbisfile's handling of the packets it skips is not modeled: oggdec writes 3072 samples fewer, "
                                      "a long block's worth for each of the three packets that code no block")
    f.finding("vorbis.window-flag-mismatch", "2 window flags do not match the size of the neighboring block")
    f.finding("vorbis.mode-invalid", "names a mode the setup header does not define")
    f.finding("vorbis.not-audio", "has the packet type bit set")
    f.finding("vorbis.empty-packet", "1 audio packet is empty")
    f.write()


def vorbis_ident_invalid():
    # Link 1: version 1, block sizes 32 and 2048, no framing bit; link 2: no channels and a sample
    # rate of 0. Decoders refuse both; their audio packets are only counted.
    f = Fixture("vorbis-ident-invalid", ".ogg")
    links = [
        (0x0B0B0010, v.vorbis_identification(1, 44100, (5, LONG), version=1, framing=0), 1),
        (0x0B0B0011, v.vorbis_identification(0, 0, (SHORT, LONG)), 0),
    ]
    for link, (serial, ident, channels) in enumerate(links, 1):
        packets, granules = vorbis_stream(channels, 44100, [1] * 8, ident=ident)
        pages = pages_for(serial, packets, [0] * len(packets), vorbis_cuts(8))
        for p in pages:
            f.w.write(p)
        f.stream(serial, pages, link=link, codec="Vorbis")
    f.finding("vorbis.version", "gives the Vorbis version 1")
    f.finding("vorbis.blocksize-invalid", "gives the block sizes 32 and 2048")
    f.finding("vorbis.framing-missing", "identification header's framing bit is 0")
    f.finding("vorbis.channels-invalid", "gives 0 channels")
    f.finding("vorbis.rate-invalid", "sample rate of 0 Hz")
    f.crosscheck = {"valid": False, "oggz_validate": "ok", "packets": True, "not_compared": {
        "ogginfo, ffprobe and oggdec": "they refuse the headers, as the findings say"}}
    f.write()


def vorbis_header_layout():
    # The identification header shares its page with the comment header, the setup header's page
    # goes on with audio, and the comment header has no framing bit but trailing bytes in its
    # place.
    blocks = [1] * 20
    packets, granules = vorbis_stream(1, 44100, blocks)
    packets[1] = v.vorbis_comment_header(VENDOR, [b"TITLE=Layout"], framing=False) + b"\x00XY"
    f = single("vorbis-header-layout", packets, granules, [2, 3, 20], serial=0x0B0B0012, codec="Vorbis")
    f.finding("vorbis.page-layout", "identification header shares its page")
    f.finding("vorbis.framing-missing", "comment header's framing bit is 0")
    f.finding("vorbis.comment-trailing-data", "holds 2 bytes after its framing bit")
    f.crosscheck = {"valid": False, "oggz_validate": "ok", "packets": True, "not_compared": {
        "ogginfo, ffprobe and oggdec": "libvorbis refuses the comment header without its framing bit, as the finding says"}}
    f.write()


def vorbis_setup_truncated():
    # Three links whose setup headers end inside the codeword lengths, the floors and the modes.
    full = v.vorbis_setup(1)
    cuts = [17, 32, len(full) - 4]
    f = Fixture("vorbis-setup-truncated", ".ogg")
    for link, cut in enumerate(cuts, 1):
        serial = 0x0B0B0020 + link
        packets, _ = vorbis_stream(1, 44100, [1] * 6, setup=full[:cut])
        pages = pages_for(serial, packets, [0] * len(packets), vorbis_cuts(6))
        for p in pages:
            f.w.write(p)
        f.stream(serial, pages, link=link, codec="Vorbis")
    f.finding("vorbis.setup-truncated", "ends inside the codeword lengths")
    f.finding("vorbis.setup-truncated", "ends inside the floor type field")
    f.finding("vorbis.setup-truncated", "ends inside the transform type field")
    f.crosscheck = {"valid": False, "oggz_validate": "ok", "packets": True, "not_compared": {
        "ogginfo, ffprobe and oggdec": "libvorbis refuses a setup header cut short, as the findings say"}}
    f.write()


def vorbis_residue_types_and_modes():
    # What no encoder here writes and Vorbis I allows: a codebook of 32 dimensions, three modes, residues of types 0, 1 and 2 and channels with floors and residues of
    # their own. Every codebook's codewords have one length, so the codeword of an entry is its number, sent from the most significant bit (section 3.2.1).
    rng = random.Random(0x32D)
    lengths = [4] * 16

    def books(w):
        w.put(3, 8)
        v.codebook(w, 2, [2] * 4)                                                                     # 0: the class words of two partitions
        v.codebook(w, 32, lengths, lookup=(2, -0.5, 0.0625, 4, 0, [rng.randrange(16) for _ in range(16 * 32)]))  # 1: vectors of 32 values
        v.codebook(w, 2, lengths, lookup=(1, -0.75, 0.5, 2, 0, [0, 1, 2, 3]))                           # 2: vectors of 2 values
        v.codebook(w, 1, lengths)                                                                     # 3: floor values

    # Floor 1: one partition of two points with the given X values, multiplier 2.
    points = [(7, (32, 64)), (7, (24, 80)), (10, (128, 384)), (10, (96, 640))]

    def floors(w):
        w.put(len(points) - 1, 6)
        for bits, xs in points:
            w.put(1, 16)
            w.put(1, 5)                     # one partition, of class 0
            w.put(0, 4)
            w.put(1, 3); w.put(0, 2)        # class 0: two dimensions, no subclasses
            w.put(3 + 1, 8)
            w.put(1, 2)
            w.put(bits, 4)
            for x in xs:
                w.put(x, bits)

    # (type, end): partitions of 32, two classes; class 0 has pass 0 with the 2-dimensional book, class 1 pass 0 with the 32-dimensional one and pass 1 with the 2-dimensional one.
    residue_list = [(0, 128), (1, 128), (2, 1024), (1, 512), (0, 512)]
    cascades = [{0: 2}, {0: 1, 1: 2}]

    def residues(w):
        w.put(len(residue_list) - 1, 6)
        for kind, end in residue_list:
            w.put(kind, 16)
            w.put(0, 24); w.put(end, 24); w.put(31, 24)
            w.put(1, 6); w.put(0, 8)
            for cascade in cascades:
                w.put(sum(1 << bit for bit in cascade), 3); w.put(0, 1)
            for cascade in cascades:
                for bit in sorted(cascade):
                    w.put(cascade[bit], 8)

    # Each mapping: the submaps as (floor, residue), one for both channels (then coupled) or one for each.
    mapping_list = [[(0, 0), (1, 1)], [(2, 2)], [(2, 4), (3, 3)]]

    def mappings(w):
        w.put(len(mapping_list) - 1, 6)
        for submaps in mapping_list:
            w.put(0, 16)
            w.put(len(submaps) > 1, 1)
            if len(submaps) > 1:
                w.put(len(submaps) - 1, 4)
            w.put(len(submaps) == 1, 1)
            if len(submaps) == 1:
                w.put(0, 8); w.put(0, 1); w.put(1, 1)  # one square polar step: channel 0 magnitude, channel 1 angle
            w.put(0, 2)
            if len(submaps) > 1:
                w.put(0, 4); w.put(1, 4)
            for floor, residue in submaps:
                w.put(0, 8); w.put(floor, 8); w.put(residue, 8)

    modes = ((0, 0), (1, 1), (1, 2))
    setup = v.vorbis_setup(2, modes=modes, books=books, floors=floors, residues=residues, mappings=mappings)

    def word(w, entry, bits):
        for bit in reversed(range(bits)):
            w.put((entry >> bit) & 1, 1)

    def residue(w, kind, end, half, vectors):
        partitions = min(end, half * (2 if kind == 2 else 1)) // 32
        classes = [[rng.randrange(2) for _ in range(partitions)] for _ in range(vectors)]
        for number in range(2):
            for first in range(0, partitions, 2):
                if number == 0:
                    for chosen in classes:
                        word(w, chosen[first] * 2 + chosen[first + 1], 2)
                for partition in range(first, first + 2):
                    for chosen in classes:
                        book = cascades[chosen[partition]].get(number)
                        if book == 1:
                            word(w, rng.randrange(16), 4)
                        elif book == 2:
                            for _ in range(16):
                                word(w, rng.randrange(16), 4)

    def packet(mode, previous, following):
        long_block, mapping = modes[mode]
        w = v.BitWriter()
        w.put(0, 1)
        w.put(mode, 2)
        if long_block:
            w.put(previous, 1)
            w.put(following, 1)
        submaps = mapping_list[mapping]
        half = (1 << (LONG if long_block else SHORT)) // 2
        for channel in range(2):
            w.put(1, 1)
            w.put(rng.randrange(78, 90), 7)
            w.put(rng.randrange(78, 90), 7)
            word(w, rng.randrange(16), 4)
            word(w, rng.randrange(16), 4)
        for floor, number in submaps:
            kind, end = residue_list[number]
            residue(w, kind, end, half, 2 if len(submaps) == 1 and kind != 2 else 1)
        return w.bytes()

    # About a second: long blocks of both long modes with runs of short ones.
    chosen, total = [], 0
    while total < 44100:
        chosen.append([1, 2, 1, 0, 0, 0, 2, 1, 2, 2][len(chosen) % 10])
        total = sum(returned([modes[c][0] for c in chosen]))
    blocks = [modes[c][0] for c in chosen]
    audio = [packet(mode, blocks[i - 1] if i else 1, blocks[i + 1] if i + 1 < len(blocks) else 1) for i, mode in enumerate(chosen)]
    packets, granules = vorbis_stream(2, 44100, blocks, setup=setup, audio=audio, end_trim=sum(returned(blocks)) - 44100)
    f = single("vorbis-residue-types-and-modes", packets, granules, vorbis_cuts(len(audio)), serial=0x0B0B0020, codec="Vorbis")
    f.description = ("A stereo Vorbis stream of one second with what libvorbis' encoder does not write and Vorbis I allows: a codebook of 32 dimensions, three modes, residues of "
                     "types 0, 1 and 2 and channels with floors and residues of their own. The floors and the codewords are seeded random numbers, so it sounds as noise.")
    f.crosscheck["skip"]["ffprobe"] = ("ffmpeg 8.0.1's native Vorbis decoder refuses the codebook of 32 dimensions (\"Codebook's dimension is invalid (32)\") and its Vorbis parser does not take "
                                       "three modes; libvorbis 1.3.7 decodes the whole stream")
    f.write()


def book_sets(*books):
    def write(w):
        w.put(len(books) - 1, 8)
        for b in books:
            b(w)
    return write


def minimal_book(w):
    v.codebook(w, 1, [1, 1], lookup=(1, 0.0, 1.0, 1, 0, [0, 1]))


def vorbis_setup_invalid():
    # One link per setup header that breaks the specification or what libvorbis accepts.
    variants = [
        ("bad sync", v.vorbis_setup(1, books=book_sets(lambda w: v.codebook(w, 1, [1, 1], sync=0x424242)))),
        ("overpopulated", v.vorbis_setup(1, books=book_sets(lambda w: v.codebook(w, 1, [1, 1, 1], lookup=(1, 0.0, 1.0, 2, 0, [0, 1, 2]))))),
        ("underpopulated", v.vorbis_setup(1, books=book_sets(lambda w: v.codebook(w, 1, [1, 2], lookup=(1, 0.0, 1.0, 1, 0, [0, 1]))))),
        ("too large", v.vorbis_setup(1, books=book_sets(minimal_book, lambda w: v.codebook(w, 32768, [10] * 1024)))),
        ("floor type", v.vorbis_setup(1, floors=lambda w: (w.put(0, 6), w.put(2, 16)))),
        ("mode window", v.vorbis_setup(1, modes=((0, 0), (1, 1)))),
        ("framing", v.vorbis_setup(1, framing=0)),
    ]
    f = Fixture("vorbis-setup-invalid", ".ogg")
    for link, (_, setup) in enumerate(variants, 1):
        serial = 0x0B0B0030 + link
        packets, granules = vorbis_stream(1, 44100, [1] * 6, setup=setup)
        pages = pages_for(serial, packets, granules, vorbis_cuts(6))
        for p in pages:
            f.w.write(p)
        f.stream(serial, pages, link=link, codec="Vorbis")
    f.finding("vorbis.setup-invalid", "does not start with the sync pattern 0x564342 but 0x424242")
    f.finding("vorbis.codebook-overpopulated", "ask for more codewords than a prefix code of those lengths holds")
    f.finding("vorbis.codebook-underpopulated", "leave codewords unused")
    f.finding("vorbis.codebook-too-large", "has 32768 dimensions and 1024 entries")
    f.finding("vorbis.setup-invalid", "Floor 0 has the type 2")
    f.finding("vorbis.setup-invalid", "Mode 1 uses mapping 1, but the setup header has 1 mapping")
    f.finding("vorbis.framing-missing", "setup header's framing bit is 0")
    f.crosscheck = {"valid": False, "oggz_validate": "ok", "packets": True, "not_compared": {
        "ogginfo, ffprobe and oggdec": "libvorbis refuses each of these setup headers, or with the codebooks that are no complete prefix code to decode the stream (oggdec: \"Vorbis library reported a stream error\" and no samples), as the findings say"}}
    f.write()


def vorbis_setup_rich():
    # A setup header that takes the other paths: an ordered codebook, a sparse one, one with a
    # lookup of type 2, a floor of type 0, a residue of type 2 and a mapping of two submaps with
    # a channel mux. The audio packets code no floor, which decodes to silence.
    def books(w):
        w.put(3, 8)
        v.codebook(w, 1, [1, 1], lookup=(1, 0.0, 1.0, 1, 0, [0, 1]))                    # 0: classbook
        v.codebook(w, 2, [2, 2, 3, 3, 3, 3], ordered=True, lookup=(2, -1.0, 0.5, 3, 0, list(range(8)) + [1, 2, 3, 4]))  # 1
        v.codebook(w, 1, [1, 0, 2, 0, 2], lookup=(1, 0.0, 1.0, 3, 1, [0, 1, 2, 3, 4]))   # 2: sparse
        v.codebook(w, 4, [2] * 4, lookup=(1, -1.0, 1.0, 1, 0, [1]))                      # 3: lookup1_values(4, 4) = 1

    def floors(w):
        w.put(1, 6)
        w.put(0, 16)          # floor 0 of type 0
        w.put(16, 8)
        w.put(44100 & 0xFFFF, 16)
        w.put(256, 16)
        w.put(6, 6)
        w.put(140, 8)
        w.put(1, 4)
        w.put(1, 8)
        w.put(2, 8)
        w.put(1, 16)          # floor 1 of type 1 with one partition of a class with a subclass bit
        w.put(1, 5)
        w.put(0, 4)
        w.put(1, 3)           # class dimensions 2
        w.put(1, 2)           # one subclass bit
        w.put(0, 8)           # masterbook 0
        w.put(0, 8)           # subclass book none
        w.put(3, 8)           # subclass book 2
        w.put(1, 2)           # multiplier 2
        w.put(7, 4)           # range bits
        w.put(30, 7)
        w.put(90, 7)

    def residues(w):
        w.put(0, 6)
        w.put(2, 16)
        w.put(0, 24)
        w.put(256, 24)
        w.put(15, 24)
        w.put(1, 6)           # two classifications
        w.put(0, 8)           # classbook 0
        w.put(1, 3)
        w.put(0, 1)
        w.put(3, 3)
        w.put(1, 1)
        w.put(1, 5)           # cascade 0x0B
        w.put(1, 8)
        w.put(1, 8)
        w.put(2, 8)
        w.put(3, 8)

    def mappings(w):
        w.put(0, 6)
        w.put(0, 16)
        w.put(1, 1)
        w.put(1, 4)           # two submaps
        w.put(1, 1)
        w.put(0, 8)
        w.put(0, 1)
        w.put(1, 1)
        w.put(0, 2)
        w.put(0, 4)
        w.put(1, 4)           # channel 0 in submap 0, channel 1 in submap 1
        for floor in (0, 1):
            w.put(0, 8)
            w.put(floor, 8)
            w.put(0, 8)

    setup = v.vorbis_setup(2, books=books, floors=floors, residues=residues, mappings=mappings)
    blocks = switching(24, attacks=(8,))
    audio = []
    for i, flag in enumerate(blocks):
        w = v.BitWriter()
        w.put(0, 1)
        w.put(flag, 1)
        if flag:
            w.put(blocks[i - 1] if i else 1, 1)
            w.put(blocks[i + 1] if i + 1 < len(blocks) else 1, 1)
        w.put(0, 6)           # floor 0: amplitude 0, no curve
        w.put(0, 1)           # floor 1: not used
        audio.append(w.bytes() + bytes(3))
    packets, granules = vorbis_stream(2, 44100, blocks, setup=setup, audio=audio, end_trim=10)
    f = single("vorbis-setup-rich", packets, granules, vorbis_cuts(len(blocks)), serial=0x0B0B0040, codec="Vorbis")
    f.crosscheck["skip"]["ffprobe"] = ("ffmpeg's native Vorbis decoder supports codebooks with lookup type 1 only and refuses codebook 1's "
                                       "type 2 (\"Codebook lookup type not supported\"), which libvorbis decodes; oggdec's samples are compared")
    f.write()


def vorbis_codebook_millions():
    # A codebook of 6,291,456 entries (2^21 of 22 bits and 2^22 of 23), more than the 4 Mi the analyzer once took and less than the 2^23 - 1 libvorbis accepts for a
    # book of one dimension; its lookup of type 1 makes the setup header 768 KiB, so that the entries per byte of the header stay within the analyzer's bound. Residue 0
    # (type 1, partition size 256) reads it for the long blocks' partitions of class 1, with entries chosen over the whole book.
    first, second = 1 << 21, 1 << 22
    entries = first + second
    rng = random.Random(0x6D69)

    def books(w):
        w.put(1, 8)
        v.codebook(w, 1, [1, 1], lookup=(1, 0.0, 1.0, 1, 0, [0, 1]))
        lengths = [22] * first + [23] * second
        v.codebook(w, 1, lengths, ordered=True, lookup=(1, -1.0, 1.0, 1, 0, [rng.getrandbits(1) for _ in range(entries)]))

    def residues(w):
        w.put(0, 6)
        w.put(1, 16)
        w.put(0, 24)
        w.put(1024, 24)
        w.put(255, 24)
        w.put(1, 6)           # two classifications
        w.put(0, 8)           # classbook 0
        w.put(0, 3)           # class 0 has no book
        w.put(0, 1)
        w.put(1, 3)           # class 1 reads book 1 in its first stage
        w.put(0, 1)
        w.put(1, 8)

    def codeword(w, entry):
        code, length = (entry, 22) if entry < first else (entry + first, 23)
        for bit in range(length - 1, -1, -1):
            w.put((code >> bit) & 1, 1)

    setup = v.vorbis_setup(1, books=books, residues=residues)
    blocks = [1] * 12 + [0, 0] + [1] * 6
    audio = []
    for i, flag in enumerate(blocks):
        w = v.BitWriter()
        w.put(0, 1)
        w.put(flag, 1)
        if flag:
            w.put(blocks[i - 1] if i else 1, 1)
            w.put(blocks[i + 1] if i + 1 < len(blocks) else 1, 1)
        w.put(1, 1)           # floor 1 nonzero: two posts
        w.put(90, 8)
        w.put(60, 8)
        if flag:
            for _ in range(4):
                if rng.random() < 0.75:
                    w.put(1, 1)
                    for _ in range(256):
                        codeword(w, rng.choice((rng.randrange(entries), rng.randrange(entries - 8, entries), rng.randrange(first - 8, first + 8))))
                else:
                    w.put(0, 1)
        audio.append(w.bytes() + bytes(2))
    packets, granules = vorbis_stream(1, 44100, blocks, setup=setup, audio=audio, end_trim=100)
    segments = [len(m.lacing_of(len(p))) for p in packets]
    header = segments[1] + segments[2]
    cuts = [segments[0]] + [255] * (header // 255) + ([header % 255] if header % 255 else [])
    index = 3
    while index < len(packets):
        cuts.append(sum(segments[index:index + 8]))
        index += 8
    f = single("vorbis-codebook-millions", packets, granules, cuts, serial=0x0B0B0041, codec="Vorbis")
    f.description = ("A mono Vorbis stream whose setup header holds one codebook of 6,291,456 entries (2^21 codewords of 22 bits and 2^22 of 23 bits, one dimension, a lookup of "
                     "type 1 with 1-bit values), which a type 1 residue reads for the long blocks. It tests the entry bound of a setup (8 Mi entries in all, raised from 4 Mi): the "
                     "analyzer walks and decodes the stream, and libvorbis 1.3.7 decodes it to the same samples when its stack is raised (it builds the table with alloca). FFmpeg "
                     "6.1.1 refuses the book.")
    f.crosscheck["skip"]["ffprobe"] = ("ffmpeg 6.1.1's native Vorbis decoder refuses this codebook of 6,291,456 entries (\"Codebook has too many entries\"), which libvorbis 1.3.7 "
                                       "decodes with a stack of more than 48 MiB (its decoding table is built with alloca), so the cross-checks raise the stack of libvorbis and oggdec")
    f.write()


def vorbis_vendors():
    # Vendor strings of aoTuV's and Lancer's form that no known release writes: an aoTuV version
    # the analyzer does not list, and the vendor string of Lancer's SSE3 build, which its binary
    # holds but no fixture confirms. Both name their encoder with medium confidence.
    f = Fixture("vorbis-vendor-variants", ".ogg")
    variants = [
        (b"AO; aoTuV b7 [20990101] (based on Xiph.Org's libVorbis)", {"name": "aoTuV (b7 [20990101] (based on Xiph.Org's libVorbis))", "confidence": "Medium"}),
        (b"BS; LancerMod(SSE3) (based on aoTuV 6.03 (2020))", {"name": "Lancer (SSE3, based on aoTuV 6.03 (2020))", "confidence": "Medium"}),
    ]
    for link, (vendor, encoder) in enumerate(variants, 1):
        serial = 0x0B0B0050 + link
        packets, granules = vorbis_stream(2, 44100, [1] * 8, vendor=vendor)
        pages = pages_for(serial, packets, granules, vorbis_cuts(8))
        for p in pages:
            f.w.write(p)
        f.stream(serial, pages, link=link, codec="Vorbis", encoder=encoder)
    f.crosscheck = {"valid": False, "oggz_validate": "ok", "packets": True, "not_compared": {
        "ogginfo, ffprobe and oggdec": "the links differ only in their vendor strings, which the minimal fixtures' other checks already cover"}}
    f.write()


# --- Opus streams ---------------------------------------------------------------------------------


def opus_stream(head, audio, pre_skip=None, tags=None, end_trim=0, start_offset=0):
    """The packets and granule positions of an Opus stream: the headers at 0, then each packet's
    samples at 48 kHz plus the start offset; end_trim less on the last."""
    packets = [head, tags if tags is not None else v.opus_tags(VENDOR, [b"TITLE=Opus fixture"])] + audio
    total, granules = start_offset, [0, 0]
    for packet in audio:
        total += v.declared_samples(packet)
        granules.append(total)
    granules[-1] -= end_trim
    return packets, granules


def opus_cuts(count, per_page=50):
    return Cuts(1, 1, *[per_page] * (count // per_page + 1))


def opus_toc_configs():
    # Every configuration with code 0, stereo and mono alternating; then codes 1 and 2; then code 3
    # in CBR and VBR, with padding, and with frames of no data; one packet whose frames span pages.
    audio = []
    for config in range(32):
        audio.append(v.opus_packet(config, config % 2, [3 + config]))
    for config in (1, 9, 13, 17, 29):
        audio.append(v.opus_packet(config, 1, [20, 20]))
        audio.append(v.opus_packet(config, 0, [10, 30]))
        audio.append(v.opus_packet(config, 0, [300, 2]))
    audio.append(v.opus_packet(16, 0, [8] * 48))                 # 48 frames of 2.5 ms: 120 ms
    audio.append(v.opus_packet(19, 1, [40] * 6, code=3, vbr=False))
    audio.append(v.opus_packet(19, 1, [40, 0, 0, 12], vbr=True))
    audio.append(v.opus_packet(23, 0, [20, 20], code=3, vbr=False, padding=10))
    audio.append(v.opus_packet(27, 1, [5, 6, 7], vbr=True, padding=600))
    audio.append(v.opus_packet(31, 1, [0]))
    audio.append(v.opus_packet(31, 1, [1000]))
    packets, granules = opus_stream(v.opus_head(1, pre_skip=312, rate=44100), audio, end_trim=500)
    f = single("opus-toc-configs", packets, granules, [1, 1, 20, 20, 3, 3, 10], serial=0x0F0F0001, extension=".opus", codec="Opus")
    f.write()


def opus_cbr():
    # Every packet the same size, code 3 CBR with padding, as a CBR encoder writes them.
    audio = [v.opus_packet(31, 1, [140], code=3, vbr=False, padding=8) for _ in range(60)]
    packets, granules = opus_stream(v.opus_head(2, pre_skip=312, rate=48000, gain=-384), audio, end_trim=200)
    f = single("opus-stereo-cbr", packets, granules, opus_cuts(len(audio)), serial=0x0F0F0002, extension=".opus", codec="Opus")
    f.write()


def multistream_packet(parts):
    """An Ogg packet of several streams' Opus packets: each but the last self-delimited."""
    out = b""
    for i, (config, stereo, frames, kwargs) in enumerate(parts):
        out += v.opus_packet(config, stereo, frames, self_delimited=i < len(parts) - 1, **kwargs)
    return out


def opus_multistream():
    # 5.1 in mapping family 1: four streams, two of them coupled, in every frame packing, each
    # stream but the last self-delimited.
    head = v.opus_head(6, family=1, streams=4, coupled=2, mapping=[0, 4, 1, 2, 3, 5])
    audio = []
    for i in range(30):
        kinds = [
            (31, 1, [60], {}),
            (30, 1, [30, 30], {}),
            (30, 1, [25, 35], {}),
            (31, 0, [10] if i % 2 else [12], {}),
        ]
        if i % 5 == 4:
            kinds = [(30, 1, [20, 20], {"code": 3, "vbr": False, "padding": 3}), (30, 1, [5, 9], {"code": 3, "vbr": True}),
                     (30, 0, [7, 7], {}), (30, 0, [4, 6], {})]
        audio.append(multistream_packet(kinds))
    packets, granules = opus_stream(head, audio, end_trim=100)
    f = single("opus-multistream-51", packets, granules, opus_cuts(len(audio), 12), serial=0x0F0F0003, extension=".opus", codec="Opus")
    f.write()


def opus_family255():
    head = v.opus_head(3, family=255, streams=3, coupled=0, mapping=[0, 1, 255])
    audio = [multistream_packet([(29, 0, [20], {}), (29, 0, [21], {}), (29, 0, [22], {})]) for _ in range(20)]
    packets, granules = opus_stream(head, audio)
    f = single("opus-family-255", packets, granules, opus_cuts(len(audio)), serial=0x0F0F0004, extension=".opus", codec="Opus")
    f.crosscheck = {"valid": True, "skip": {"opusdec": "libopusfile 0.12, which opusdec reads with, refuses channel mapping family 255 (\"Failed to open\": info.c, opus_head_parse returns OP_EIMPL for it; checked with 0.12 and opus-tools 0.2 of Ubuntu 26.04)"}}
    f.write()


def opus_ambisonics2():
    # Second-order ambisonics with non-diegetic stereo in family 2 (RFC 8486): 11 channels from
    # ten streams, the first coupled for the stereo pair, the ACN channels from the mono streams.
    head = v.opus_head(11, family=2, streams=10, coupled=1, mapping=list(range(2, 11)) + [0, 1])
    audio = [multistream_packet([(31, 1, [30], {})] + [(31, 0, [10 + s], {}) for s in range(9)]) for _ in range(15)]
    packets, granules = opus_stream(head, audio)
    f = single("opus-ambisonics-family-2", packets, granules, opus_cuts(len(audio)), serial=0x0F0F0005, extension=".opus", codec="Opus")
    f.crosscheck = {"valid": True, "skip": {"opusdec": "libopusfile 0.12, which opusdec reads with, refuses channel mapping family 2 (\"Failed to open\": info.c, opus_head_parse accepts families 0 and 1 only (OP_EIMPL for 255, OP_EBADHEADER otherwise); checked with 0.12 and opus-tools 0.2 of Ubuntu 26.04)"}}
    f.write()


def opus_ambisonics3():
    # First-order ambisonics in family 3 (RFC 8486): two coupled streams, four decoded channels,
    # and a 4 by 4 demixing matrix of Q15 coefficients (identity), stored column by column.
    matrix = b"".join(struct.pack("<h", 32767 if r == c else 0) for c in range(4) for r in range(4))
    head = v.opus_head(4, family=3, streams=2, coupled=2, mapping=list(matrix))
    audio = [multistream_packet([(31, 1, [40], {}), (31, 1, [41], {})]) for _ in range(15)]
    packets, granules = opus_stream(head, audio)
    f = single("opus-ambisonics-family-3", packets, granules, opus_cuts(len(audio)), serial=0x0F0F0006, extension=".opus", codec="Opus")
    f.crosscheck = {"valid": True, "skip": {
        "opusdec": "libopusfile 0.12, which opusdec reads with, refuses channel mapping family 3 (\"Failed to open\": info.c, opus_head_parse accepts families 0 and 1 only "
                   "(OP_EIMPL for 255, OP_EBADHEADER otherwise)); libopus 1.6.1 of Ubuntu 26.04 has the projection decoder (opus_projection_decoder.c), opusfile never calls it",
        "ffprobe": "FFmpeg 8.0.1's Opus extradata parser reads mapping families 0, 1, 2 and 255 only and returns AVERROR_PATCHWELCOME for family 3 (libavcodec/opus/parse.c, "
                   "ff_opus_parse_extradata: \"Mapping type\"), so ffprobe lists no stream"}}
    f.write()


def opus_ambisonics3_counts():
    DESCRIPTIONS3 = {
        "opus-ambisonics-family-3-fewer-decoded": "A family 3 Opus file (RFC 8486) with nine output channels from four decoded channels, four of the output rows being zeros and a fifth holding one extra coefficient. "
                                                  "It tests a demixing matrix with fewer decoded channels than outputs, which libopus's projection decoder refuses.",
        "opus-ambisonics-family-3-more-decoded": "A family 3 Opus file (RFC 8486) with four output channels from six decoded channels, each output summing two or three of them. "
                                                 "It tests a demixing matrix with more decoded channels than outputs, of which libopus's projection decoder drops the last two columns.",
    }

    # Family 3 where the decoded channel count N + M differs from the output channel count C (RFC 8486, section 3.2 allows it): nine outputs from four decoded channels, four of
    # them rows of zeros (a fifth row holds one coefficient), and four outputs from six, where each sums two or three decoded channels. libopus's projection decoder refuses the first and drops
    # the last two columns of the second, so the crosscheck skips both (crosscheck_opus_pcm.py, EXPECTED).
    def q15(rows, cols, fn):
        return list(b"".join(struct.pack("<h", fn(r, c)) for c in range(cols) for r in range(rows)))

    for name, serial, channels, streams, matrix in (
        ("opus-ambisonics-family-3-fewer-decoded", 0x0F0F0007, 9, 2, q15(9, 4, lambda r, c: 24576 if r == c else (-8192 if r == 4 and c == 1 else 0))),
        ("opus-ambisonics-family-3-more-decoded", 0x0F0F0008, 4, 3, q15(4, 6, lambda r, c: 16384 if c % 4 == r else -4096)),
    ):
        audio = [multistream_packet([(31, 1, [40 + s], {}) for s in range(streams)]) for _ in range(15)]
        head = v.opus_head(channels, family=3, streams=streams, coupled=streams, mapping=matrix)
        packets, granules = opus_stream(head, audio)
        f = single(name, packets, granules, opus_cuts(len(audio)), serial=serial, extension=".opus", codec="Opus")
        f.description = DESCRIPTIONS3[name]
        f.crosscheck = {"valid": True, "skip": {
            "opusdec": "libopusfile 0.12 refuses channel mapping family 3 (see opus-ambisonics-family-3)",
            "ffprobe": "FFmpeg 8.0.1 returns AVERROR_PATCHWELCOME for family 3 (see opus-ambisonics-family-3)"}}
        f.write()


def opus_ambisonics3_dense():
    # Family 3 with 171 mono streams and a 171 by 171 demixing matrix (58,482 bytes of the 65,004 the header can hold, C times N + M at most 32,502): the matrix costs 29,241 multiplies and adds a sample, far
    # more than the streams' decoding, so DecoderWorkTests measures the demixing weight on it. Seeded coefficients, signed, summing to well under full scale.
    rng = random.Random(171)
    matrix = list(b"".join(struct.pack("<h", rng.randint(-600, 600)) for _ in range(171 * 171)))
    head = v.opus_head(171, family=3, streams=171, coupled=0, mapping=matrix)
    audio = [multistream_packet([(31, 0, [3 + (s + i) % 5], {}) for s in range(171)]) for i in range(15)]
    packets, granules = opus_stream(head, audio)
    f = single("opus-ambisonics-family-3-dense", packets, granules, opus_cuts(len(audio)), serial=0x0F0F0009, extension=".opus", codec="Opus")
    f.description = ("A family 3 Opus file (RFC 8486) of 171 mono streams and a 171 by 171 demixing matrix of seeded coefficients, the largest the header can hold. "
                     "It tests the demixing weight of the decoder's work charge, which DecoderWorkTests measures on it.")
    f.crosscheck = {"valid": True, "skip": {
        "opusdec": "libopusfile 0.12 refuses channel mapping family 3 (see opus-ambisonics-family-3)",
        "ffprobe": "FFmpeg 8.0.1 returns AVERROR_PATCHWELCOME for family 3 (see opus-ambisonics-family-3)"}}
    f.write()


# oggz validate counts a stream's header pages by its header count (oggz-validate.c, "Terminal header page ..."). oggz 1.1.1 did not know Opus and used the
# default 3 (oggz.c, oggz_add_stream), which the pages of opus-granule-edges and opus-tags-variants break and which made it give up on opus-head-invalid; oggz 1.1.3
# sets 2 for a stream with a complete identification header (oggz_auto.c, auto_opus: oggz_stream_set_numheaders) and passes all three: their damage is in
# Opus's own rules (RFC 7845 section 3), which oggz does not check.
def opus_head_invalid():
    # One link per identification header that breaks RFC 7845 or RFC 8486.
    heads = [
        (v.opus_head(2, version=16), [("opus.version", "gives the version 16")]),
        (v.opus_head(2, version=2), [("opus.version-minor", "gives the version 2")]),
        (v.opus_head(0, family=0), [("opus.channels-invalid", "gives 0 output channels")]),
        (v.opus_head(3, family=0), [("opus.channels-invalid", "family 0 allows one or two channels, but the header gives 3")]),
        (v.opus_head(9, family=1, streams=9, coupled=0, mapping=list(range(9))), [("opus.channels-invalid", "family 1 allows one to eight channels, but the header gives 9")]),
        (v.opus_head(2, family=1, streams=1, coupled=2, mapping=[0, 1]), [("opus.coupled-count-invalid", "gives 2 coupled streams of 1")]),
        (v.opus_head(1, family=255, streams=0, coupled=0, mapping=[255]), [("opus.stream-count-invalid", "gives 0 streams")]),
        (v.opus_head(2, family=1, streams=1, coupled=1, mapping=[0, 7]), [("opus.mapping-invalid", "channel 1, names 7")]),
        (v.opus_head(5, family=2, streams=5, coupled=0, mapping=list(range(5))), [("opus.channels-invalid", "family 2 allows (1 + n)² + 2j channels")]),
        (v.opus_head(2, family=7, streams=1, coupled=1, mapping=[0, 1]), [("opus.mapping-family-reserved", "Channel mapping family 7 is reserved")]),
        (v.opus_head(2, family=1, streams=1, coupled=1, mapping=[0]), [("opus.header-short", "fewer than the 23 its channel mapping needs")]),
        (b"OpusHead\x01\x02\x38\x01", [("opus.header-short", "holds 12 bytes, too few for its fields")]),
        (v.opus_head(1, extra=b"future"), [("opus.header-extra-data", "holds 6 bytes after its fields")]),
    ]
    f = Fixture("opus-head-invalid", ".opus")
    for link, (head, findings) in enumerate(heads, 1):
        serial = 0x0F0F0100 + link
        streams = max(1, head[19]) if len(head) >= 21 and head[18] != 0 else 1
        audio = [multistream_packet([(28, 0, [20], {})] * streams) for _ in range(5)]
        packets, granules = opus_stream(head, audio)
        pages = pages_for(serial, packets, granules, opus_cuts(len(audio)))
        for p in pages:
            f.w.write(p)
        f.stream(serial, pages, link=link, codec="Opus")
        for code, text in findings:
            f.finding(code, text)
    f.crosscheck = {"valid": False, "oggz_validate": "ok", "not_compared": {
        "opusinfo, opusdec and ffprobe": "they refuse most of these headers, as the findings say, and read a chain's later links as one stream",
        "oggz validate's other checks": "oggz 1.1.3 passes the file: it checks the generic Ogg rules (oggz-validate.c), which a cut identification header does not break"}}
    f.write()


def opus_granules():
    # One link per granule position case of RFC 7845, section 4: a stream that starts later; a
    # first audio page smaller than its samples; end trimming before the last page; trimming more
    # than the last packet; a pre-skip larger than the stream; a last position beyond the packets;
    # header pages with granule positions; an identification header that shares its page and a
    # comment header that does not end its page.
    f = Fixture("opus-granule-edges", ".opus")
    audio = [v.opus_packet(31, 0, [30]) for _ in range(20)]

    def link(number, packets, granules, cuts, findings):
        serial = 0x0F0F0200 + number
        pages = pages_for(serial, packets, granules, cuts)
        for p in pages:
            f.w.write(p)
        f.stream(serial, pages, link=number, codec="Opus")
        for code, text in findings:
            f.finding(code, text)

    head = v.opus_head(1, pre_skip=312)
    packets, granules = opus_stream(head, audio, start_offset=48000, end_trim=100)
    link(1, packets, granules, opus_cuts(20, 10), [("opus.start-offset", "48000 samples beyond what the packets before it hold")])
    packets, granules = opus_stream(head, audio, start_offset=-960)
    link(2, packets, granules, opus_cuts(20, 10), [("opus.start-negative", "960 samples smaller")])
    packets, granules = opus_stream(head, audio)
    granules[2 + 9] -= 50
    link(3, packets, granules, opus_cuts(20, 5), [("opus.end-trimming-early", "before the last page")])
    packets, granules = opus_stream(head, audio, end_trim=2000)
    link(4, packets, granules, opus_cuts(20, 10), [("opus.end-trimming-large", "trims 2000 samples from the end, more than the 960")])
    packets, granules = opus_stream(v.opus_head(1, pre_skip=30000), audio)
    link(5, packets, granules, opus_cuts(20, 10), [("opus.pre-skip-beyond", "pre-skip of 30000 samples")])
    packets, granules = opus_stream(head, audio, end_trim=-500)
    link(6, packets, granules, opus_cuts(20, 10), [("opus.granule-beyond-packets", "500 samples beyond")])
    packets, granules = opus_stream(head, audio)
    granules[0], granules[1] = 5, 7
    link(7, packets, granules, opus_cuts(20, 10), [("opus.header-granule", "identification header has the granule position 5")])
    packets, granules = opus_stream(head, audio)
    link(8, packets, granules, [2, 1, 10, 10], [("opus.page-layout", "The identification header does not end its page")])
    packets, granules = opus_stream(head, audio)
    link(9, packets, granules, [1, 2, 10, 10], [("opus.page-layout", "The comment header does not end its page")])
    f.crosscheck = {"valid": False, "oggz_validate": "ok", "not_compared": {
        "opusinfo, opusdec and ffprobe": "they read a chain's later links as one stream or stop at the first, and the granule position cases are what the findings report"}}
    f.write()


def opus_packets_corrupt():
    # Link 1: packets that break each of R1 to R7 of RFC 6716, section 3.4, between valid ones.
    # Link 2: multistream packets whose self-delimited framing runs past the packet, and whose
    # streams code different durations.
    f = Fixture("opus-packets-corrupt", ".opus")
    good = v.opus_packet(31, 0, [20])
    bad = [
        b"",                                                     # R1
        bytes([31 << 3]) + bytes(1300),                          # R2: a code 0 frame of 1300 bytes
        bytes([(31 << 3) | 1]) + bytes(21),                      # R3: code 1 with an odd rest
        bytes([(31 << 3) | 2, 252, 200]) + bytes(10),            # R4: code 2 whose first length exceeds the packet
        bytes([(31 << 3) | 3, 0]) + bytes(10),                   # R5: code 3 without frames
        bytes([(31 << 3) | 3, 7]) + bytes(10),                   # R5: seven frames of 20 ms
        bytes([(31 << 3) | 3, 3]) + bytes(10),                   # R6: CBR, 10 bytes in three frames
        bytes([(31 << 3) | 3, 0x40 | 2, 255, 255]),              # R6: padding length runs past the packet
        bytes([(31 << 3) | 3, 2]) + bytes(2 * 1276),             # R2: CBR, two implicit frames of 1276 bytes
        bytes([(31 << 3) | 3, 0x80 | 3, 100, 100]) + bytes(50),  # R7: VBR lengths beyond the packet
    ]
    audio = []
    for packet in bad:
        audio += [good, packet]
    audio.append(good)
    packets, granules = opus_stream(v.opus_head(1), audio)
    serial = 0x0F0F0301
    pages = pages_for(serial, packets, granules, opus_cuts(len(audio)))
    for p in pages:
        f.w.write(p)
    f.stream(serial, pages, link=1, codec="Opus")

    head = v.opus_head(3, family=1, streams=2, coupled=1, mapping=[0, 2, 1])
    good = multistream_packet([(31, 1, [30], {}), (31, 0, [20], {})])
    overrun = bytes([31 << 3 | 4, 200]) + bytes(20)
    durations = multistream_packet([(31, 1, [30], {}), (30, 0, [20], {})])
    audio = [good, good, overrun, good, durations, good]
    packets, granules = opus_stream(head, audio)
    serial = 0x0F0F0302
    pages = pages_for(serial, packets, granules, opus_cuts(len(audio)))
    for p in pages:
        f.w.write(p)
    f.stream(serial, pages, link=2, codec="Opus")
    f.finding("opus.packet-r1", "the packet is empty")
    f.finding("opus.packet-r2", "2 packets break rule R2")
    f.finding("opus.packet-r3", "do not split into two frames of equal size")
    f.finding("opus.packet-r4", "the first frame's length is missing or larger")
    f.finding("opus.packet-r5", "2 packets break rule R5")
    f.finding("opus.packet-r6", "2 packets break rule R6")
    f.finding("opus.packet-r7", "take more bytes than the packet holds")
    f.finding("opus.self-delimiting", "self-delimited framing (RFC 6716, appendix B) does not fit")
    f.finding("opus.stream-durations-differ", "stream 1 codes 480 samples where stream 0 codes 960")
    f.crosscheck = {"valid": False, "oggz_validate": "ok", "packets": True, "not_compared": {
        "opusinfo, opusdec and ffprobe": "they read a chain's later links as one stream, and libopus refuses the corrupt packets, as the findings say"}}
    f.write()


def opus_writer_claims_differ():
    # Three ENCODER fields that name different software, the last LAME, which writes MPEG audio: the writer is the first.
    f = Fixture("opus-writer-claims-differ", ".opus")
    audio = [v.opus_packet(28, 1, [25]) for _ in range(10)]
    serial = 0x0F0F0500
    packets, granules = opus_stream(v.opus_head(2), audio, tags=v.opus_tags(VENDOR, [b"ENCODER=Foo Muxer 1.0", b"ENCODER=Bar Tool 2.0", b"ENCODER=LAME 3.100"]))
    pages = pages_for(serial, packets, granules, opus_cuts(len(audio)))
    for p in pages:
        f.w.write(p)
    f.stream(serial, pages, codec="Opus")
    f.finding("opus.writer-claim-differs", "ENCODER field names \"Bar Tool 2.0\"")
    f.finding("opus.writer-other-format", "which writes MPEG audio, not Opus")
    f.write()


def opus_encoder_other_format():
    # A libavcodec encoder ID of another codec in the ENCODER field never becomes the encoder, and a finding says it is not Opus'.
    f = Fixture("opus-encoder-other-format", ".opus")
    audio = [v.opus_packet(28, 1, [25]) for _ in range(10)]
    serial = 0x0F0F0510
    packets, granules = opus_stream(v.opus_head(2), audio, tags=v.opus_tags(VENDOR, [b"ENCODER=Lavc60.31.102 libvorbis"]))
    pages = pages_for(serial, packets, granules, opus_cuts(len(audio)))
    for p in pages:
        f.w.write(p)
    f.stream(serial, pages, codec="Opus")
    f.finding("opus.encoder-other-format", "ENCODER field names \"Lavc60.31.102 libvorbis\"")
    f.write()


def opus_encoder_vendor_wins():
    # The same foreign ID, and one of libopus' own, next to libopus' vendor string: the vendor names the encoder, both IDs stay as evidence under it.
    f = Fixture("opus-encoder-vendor-wins", ".opus")
    audio = [v.opus_packet(28, 1, [25]) for _ in range(10)]
    serial = 0x0F0F0511
    packets, granules = opus_stream(v.opus_head(2), audio, tags=v.opus_tags(b"libopus 1.4, libopusenc 0.2.1", [b"ENCODER=Lavc60.31.102 libvorbis", b"ENCODER=Lavc60.31.102 libopus"]))
    pages = pages_for(serial, packets, granules, opus_cuts(len(audio)))
    for p in pages:
        f.w.write(p)
    f.stream(serial, pages, codec="Opus")
    f.finding("opus.encoder-other-format", "ENCODER field names \"Lavc60.31.102 libvorbis\"")
    f.write()


def opus_encoder_fields():
    # A foreign ENCODER field before an own one, with no vendor that names an encoder: every field is weighed, so ffmpeg's libopus ID names the encoder.
    f = Fixture("opus-encoder-fields", ".opus")
    audio = [v.opus_packet(28, 1, [25]) for _ in range(10)]
    serial = 0x0F0F0512
    packets, granules = opus_stream(v.opus_head(2), audio, tags=v.opus_tags(VENDOR, [b"ENCODER=Lavc60.31.102 libvorbis", b"ENCODER=Lavc60.31.102 libopus"]))
    pages = pages_for(serial, packets, granules, opus_cuts(len(audio)))
    for p in pages:
        f.w.write(p)
    f.stream(serial, pages, codec="Opus")
    f.finding("opus.encoder-other-format", "ENCODER field names \"Lavc60.31.102 libvorbis\"")
    f.write()


def opus_gain_tags(name, description, comments, findings, stated):
    f = Fixture(name, ".opus")
    f.description = description
    audio = [v.opus_packet(28, 1, [25]) for _ in range(10)]
    serial = 0x0F0F0520 + len(comments)
    packets, granules = opus_stream(v.opus_head(2, gain=-594), audio, tags=v.opus_tags(VENDOR, comments))
    pages = pages_for(serial, packets, granules, opus_cuts(len(audio)))
    for p in pages:
        f.w.write(p)
    f.stream(serial, pages, codec="Opus")
    for code, contains in findings:
        f.finding(code, contains)
    f.stated = stated
    f.write()


# The header's output gain, -594 / 256 = -2.32 dB.
OUTPUT_GAIN = "- gain -2.32 dB applied; OpusHead Output Gain"


def opus_r128_gains():
    # RFC 7845, section 5.2.1: the track gain, the album gain with a plus sign and leading zeros, a second album gain, which may not be there, and a REPLAYGAIN comment.
    opus_gain_tags("opus-r128-gains", "An Opus stream with an output gain of -2.32 dB and comments R128_TRACK_GAIN, R128_ALBUM_GAIN (with a plus sign and leading zeros), a second album gain and a REPLAYGAIN comment (RFC 7845, section 5.2.1).", [b"R128_TRACK_GAIN=-1234", b"R128_ALBUM_GAIN=+00256", b"R128_ALBUM_GAIN=1", b"REPLAYGAIN_TRACK_GAIN=-2.00 dB"],
                   [("opus.r128-gain-duplicate", "at most once"), ("opus.replaygain-tags", "1 REPLAYGAIN comment")],
                   [OUTPUT_GAIN, "track gain -4.82 dB @ -23.00 LUFS; Vorbis comment R128_TRACK_GAIN", "album gain 1.00 dB @ -23.00 LUFS; Vorbis comment R128_ALBUM_GAIN",
                    "track gain -2.00 dB @ 89.00 dB SPL; Vorbis comment REPLAYGAIN_TRACK_GAIN"])


def opus_r128_invalid():
    # A value with a space and one that is no integer.
    opus_gain_tags("opus-r128-invalid", "An Opus stream whose R128_TRACK_GAIN holds a space and whose R128_ALBUM_GAIN is no integer.", [b"R128_TRACK_GAIN= 12", b"R128_ALBUM_GAIN=1.5"], [("opus.r128-gain-invalid", "not an integer")], [OUTPUT_GAIN])


def opus_tags_variants():
    # Link 1: binary data after the comments, which RFC 7845 asks tools to keep; link 2: a comment
    # header of "OpusTags" alone; link 3: no comment header at all.
    f = Fixture("opus-tags-variants", ".opus")
    audio = [v.opus_packet(28, 1, [25]) for _ in range(10)]
    variants = [
        (v.opus_tags(VENDOR, [b"ARTIST=Binary"], extra=b"\x01binary data"), [], 2),
        (b"OpusTags", [("opus.tags-empty", "ends after \"OpusTags\"")], 2),
    ]
    for link, (tags, findings, _) in enumerate(variants, 1):
        serial = 0x0F0F0400 + link
        packets, granules = opus_stream(v.opus_head(2), audio, tags=tags)
        pages = pages_for(serial, packets, granules, opus_cuts(len(audio)))
        for p in pages:
            f.w.write(p)
        f.stream(serial, pages, link=link, codec="Opus")
        for code, text in findings:
            f.finding(code, text)
    serial = 0x0F0F0403
    packets = [v.opus_head(2)] + audio
    total, granules = 0, [0]
    for packet in audio:
        total += v.declared_samples(packet)
        granules.append(total)
    pages = pages_for(serial, packets, granules, [1, 10])
    for p in pages:
        f.w.write(p)
    f.stream(serial, pages, link=3, codec="Opus")
    f.finding("opus.tags-missing", "second packet is not the comment header")
    f.crosscheck = {"valid": False, "oggz_validate": "ok", "not_compared": {
        "opusinfo, opusdec and ffprobe": "they read a chain's later links as one stream, and refuse the links without a comment, as the findings say"}}
    f.write()


def cut_last_page(name, extension, packets, granules, cuts, serial, codec, cut_bytes, description=None):
    """A stream whose last page the file ends inside, so the last packet is cut (docs/design/samples-definition.md, "New fixtures")."""
    f = Fixture(name, extension)
    f.description = description
    pages = pages_for(serial, packets, granules, cuts)
    for p in pages[:-1]:
        f.w.write(p)
    last = pages[-1]
    f.w.write(last, cut=27 + len(last.lacing) + len(last.body) - cut_bytes)
    f.stream(serial, pages, codec=codec)
    f.finding("ogg.page-truncated", "is cut short")
    f.finding("ogg.eos-missing", "")
    f.crosscheck = {"valid": False, "oggz_validate": ["missing *** eos"], "packets": True, "not_compared": {
        "ogginfo, opusinfo, ffprobe and the decoders": "they do not report a page cut short; libogg never returns it, so oggz dump lacks its packets, as the analyzer's packets do"}}
    f.write()


def vorbis_cut_last_packet():
    # The file ends inside the last page, 2 bytes before its end: the last packet is cut, and its mode still reads, so its block counts and is lost.
    blocks = switching(48)
    packets, granules = vorbis_stream(1, 44100, blocks, comments=[b"TITLE=Cut Vorbis"], sizes=[40, 52, 33], end_trim=300)
    cut_last_page("vorbis-cut-last-packet", ".ogg", packets, granules, vorbis_cuts(len(blocks)), 0x0B0B0030, "Vorbis", 2)


def opus_empty_frame_tail():
    # Packets whose first frame holds no data: the frame and the 80 ms after it are withheld, and the frames of the same packet past that span are decoded and written.
    # Six frames of 20 ms (the span ends at 4,800 of 5,760) and 48 frames of 2.5 ms (the span ends at 3,960 of 5,760), each between ordinary packets.
    plain = [v.opus_packet(19, 0, [40]) for _ in range(10)]
    audio = plain + [v.opus_packet(19, 0, [0] + [40] * 5, code=3, vbr=True)] + plain + [v.opus_packet(16, 0, [0] + [8] * 47, code=3, vbr=True)] + plain
    packets, granules = opus_stream(v.opus_head(1, pre_skip=312, rate=48000), audio)
    f = single("opus-empty-first-frame", packets, granules, opus_cuts(len(audio)), serial=0x0F0F0031, extension=".opus", codec="Opus")
    f.description = ("A mono Opus stream of 20 ms packets with two packets whose first frame holds no data: six frames of 20 ms and 48 frames of 2.5 ms. The empty frame and the 80 ms after "
                     "it are withheld, and the frames of the same packet after that span are written.")
    f.write()


def opus_multistream_empty_frames():
    # A family 1 file of two streams in packets of two frames of 20 ms: stream 0 is [40, 0] and stream 1 is [0, 40], so the empty frames' spans come stream by stream, the later one first.
    head = v.opus_head(2, family=1, streams=2, coupled=0, mapping=[0, 1], pre_skip=312, rate=48000)
    plain = [multistream_packet([(19, 0, [40], {}), (19, 0, [40], {})]) for _ in range(10)]
    odd = multistream_packet([(19, 0, [40, 0], {}), (19, 0, [0, 40], {})])
    audio = plain + [odd] + plain
    packets, granules = opus_stream(head, audio)
    f = single("opus-multistream-empty-frames", packets, granules, opus_cuts(len(audio)), serial=0x0F0F0032, extension=".opus", codec="Opus")
    f.description = ("A family 1 Opus file of two mono streams, with one packet in which stream 0 holds a frame and then an empty one and stream 1 an empty one and then a frame, "
                     "so the withheld spans of the streams are not in position order.")
    f.write()


def opus_cut_last_packet():
    # The file ends inside the last page: the last packet, a code 0 packet, reads as a valid shorter one, so only the container shows the cut.
    audio = [v.opus_packet(31, 1, [140]) for _ in range(30)]
    packets, granules = opus_stream(v.opus_head(2, pre_skip=312, rate=48000), audio, end_trim=200)
    cut_last_page("opus-cut-last-packet", ".opus", packets, granules, opus_cuts(len(audio)), 0x0F0F0030, "Opus", 20)


def opus_zero_frames_packet():
    # A code 3 packet that declares no frames (RFC 6716, section 3.4, R5) in the middle of 20 ms packets, whose page granule positions still count its 20 ms, as a muxer that
    # replaced a packet would leave them. The decoders' count gives the packet no time, so the granule positions of the pages after it are 960 above the packets' count: the
    # end trimming of the last page is measured against the page before it (libopusfile's way), and applies.
    good = v.opus_packet(31, 1, [140])
    bad = bytes([(31 << 3) | 4 | 3, 0]) + bytes(40)
    audio = [good] * 20 + [bad] + [good] * 19
    packets, granules = opus_stream(v.opus_head(2, pre_skip=312, rate=48000), audio, end_trim=648)
    for k in range(22, len(granules)):
        granules[k] += 960
    f = single("opus-zero-frames-packet", packets, granules, [1, 1] + [5] * 8, serial=0x0F0F0042, extension=".opus", codec="Opus")
    f.description = ("An Opus stream of 20 ms packets with one code 3 packet that declares no frames. It lasts no time in the decoders' count, but the pages' granule positions after it "
                     "count its 20 ms; the end trimming of the last page is measured against the page before it and applies.")
    f.finding("opus.packet-r5", "1 packet breaks rule R5")
    f.finding("opus.granule-inconsistent", "1 granule position does not match the samples")
    f.crosscheck = {"valid": False, "oggz_validate": "ok", "packets": True, "not_compared": {
        "opusinfo and ffprobe": "they take the packet's duration from its TOC byte and frame count, and libopus refuses the packet, as the findings say"}}
    f.write()


def opus_start_negative():
    # The first audio page's granule position is 960 samples smaller than the samples of the packets up to it, and it is not the end-of-stream page: RFC 7845, section 4.5 makes
    # the stream invalid, so the analyzer keeps the parse and the finding and decodes nothing (decode.not-possible), where libopus decodes the packets one by one.
    audio = [v.opus_packet(31, 1, [140]) for _ in range(20)]
    packets, granules = opus_stream(v.opus_head(2, pre_skip=312, rate=48000), audio, start_offset=-960)
    f = single("opus-start-negative", packets, granules, opus_cuts(len(audio), per_page=10), serial=0x0F0F0043, extension=".opus", codec="Opus")
    f.description = ("An Opus stream whose first audio page, which is not its last, has a granule position 960 samples smaller than the samples of the packets up to it. RFC 7845 "
                     "section 4.5 requires such a stream to be treated as invalid: the parse and the opus.start-negative warning stay, and nothing is decoded or measured "
                     "(decode.not-possible).")
    f.finding("opus.start-negative", "960 samples smaller")
    f.crosscheck = {"valid": False, "oggz_validate": "ok", "packets": True, "not_compared": {
        "opusdec and ffprobe": "they decode the packets of the stream, which the analyzer refuses as RFC 7845, section 4.5 requires"}}
    f.write()


def vorbis_cut_mid_page():
    # The file ends inside the last page, about halfway through its body, with several whole packets before the cut: they are handed over and decoded, the packet the cut falls in is lost
    # (the rule of docs/formats/ogg.md, the same for every codec), where libogg drops the whole page.
    blocks = switching(48)
    packets, granules = vorbis_stream(1, 44100, blocks, comments=[b"TITLE=Cut Vorbis"], sizes=[400, 520, 330], end_trim=300)
    pages = pages_for(0x0B0B0041, packets, granules, vorbis_cuts(len(blocks), per_page=20))
    cut_last_page("vorbis-cut-mid-page", ".ogg", packets, granules, vorbis_cuts(len(blocks), per_page=20), 0x0B0B0041, "Vorbis", len(pages[-1].body) // 2,
                  "A Vorbis stream whose file ends inside its last page, halfway through the page's body. The packets whole before the cut are decoded and written, the packet the cut falls in is lost, and the packets after it are not in the file.")


def opus_cut_mid_page():
    audio = [v.opus_packet(31, 1, [140]) for _ in range(30)]
    packets, granules = opus_stream(v.opus_head(2, pre_skip=312, rate=48000), audio, end_trim=200)
    pages = pages_for(0x0F0F0041, packets, granules, opus_cuts(len(audio), per_page=20))
    cut_last_page("opus-cut-mid-page", ".opus", packets, granules, opus_cuts(len(audio), per_page=20), 0x0F0F0041, "Opus", len(pages[-1].body) // 2 + 50,
                  "An Opus stream whose file ends inside its last page, halfway through the page's body. The packets whole before the cut are decoded and written, the packet the cut falls in is lost, and the packets after it are not in the file.")


def empty_pages(name, extension, packets, granules, serial, codec, header_groups, bad_crc=False):
    """A stream whose packets span pages, with pages of no segments between the pages of a packet. The headers come first, header_groups packets to a page."""
    headers = sum(header_groups)
    cuts = Cuts(*header_groups).segments(packets)
    cuts += [5] * (sum(len(m.lacing_of(len(p))) for p in packets[headers:]) // 5 + 1)
    pages = m.with_empty_pages(m.pages_for(serial, packets, granules, cuts))
    empty = sum(1 for p in pages if not p.lacing)
    assert empty >= 4, empty
    f = Fixture(name, extension)
    broken = False
    for p in pages:
        # The first page of no segments gets a CRC that does not hold.
        f.w.write(p, crc=0x12345678 if bad_crc and not p.lacing and not broken else None)
        broken |= not p.lacing
    f.stream(serial, pages, codec=codec)
    f.crosscheck = {"valid": not bad_crc, "skip": {}} if codec == "Vorbis" else {"valid": not bad_crc}
    return f, empty


def vorbis_empty_pages_between():
    blocks = switching(48)
    packets, granules = vorbis_stream(1, 44100, blocks, comments=[b"TITLE=Empty pages"], sizes=[700, 300, 900], end_trim=300)
    f, empty = empty_pages("vorbis-empty-pages-between", ".ogg", packets, granules, 0x0B0B0040, "Vorbis", (1, 2))
    f.description = (f"A Vorbis stream whose packets of 300 to 900 bytes span pages, with {empty} pages of no segments between the pages of a packet. An empty page changes nothing: "
                     "the packets continue across it, none is lost and no continuation finding is raised.")
    f.write()


def opus_empty_pages_between():
    audio = [v.opus_packet(31, 1, [700]) for _ in range(30)]
    packets, granules = opus_stream(v.opus_head(2, pre_skip=312, rate=48000), audio, end_trim=200)
    f, empty = empty_pages("opus-empty-pages-between", ".opus", packets, granules, 0x0F0F0040, "Opus", (1, 1))
    f.description = (f"An Opus stream whose packets of 700 bytes span pages, with {empty} pages of no segments between the pages of a packet. An empty page changes nothing: "
                     "the packets continue across it, none is lost and no continuation finding is raised.")
    f.write()


def opus_empty_page_bad_crc():
    # An empty page between the pages of a packet fails its CRC: libogg drops the page and loses the packet that was pending across it, so the packet is not trusted: it is decoded
    # and written, and its output withheld (checksum failed) with the span after it, as for any page that fails its CRC.
    audio = [v.opus_packet(31, 1, [700]) for _ in range(30)]
    packets, granules = opus_stream(v.opus_head(2, pre_skip=312, rate=48000), audio, end_trim=200)
    f, empty = empty_pages("opus-empty-page-bad-crc", ".opus", packets, granules, 0x0F0F0044, "Opus", (1, 1), bad_crc=True)
    f.description = (f"An Opus stream whose packets of 700 bytes span pages, with {empty} pages of no segments between the pages of a packet, the first of which fails its CRC. "
                     "The packet that continues across that page is flagged as one on a page that fails its CRC, as if the page held bytes of it: it is decoded and written, and its output is withheld from the measurements.")
    f.finding("ogg.crc-mismatch", "fails the CRC check")
    f.crosscheck = {"valid": False, "oggz_validate": "ok", "packets": True, "not_compared": {
        "the decoders": "libogg drops the page and loses the packet pending across it, which the analyzer decodes and withholds from the measurements"}}
    f.write()


def extension(ident, data=b"", flag=None):
    """An extension (draft-ietf-mlcodec-opus-extension-07): a short one (ID 3 to 31) with no data or one byte, a long one with its length coded unless flag is 0."""
    if ident < 32:
        return bytes([ident << 1 | len(data)]) + data
    if flag == 0:
        return bytes([ident << 1]) + data
    return bytes([ident << 1 | 1]) + b"\xff" * (len(data) // 255) + bytes([len(data) % 255]) + data


def opus_extensions():
    # One case a packet: the padding's content, and the frames of the packet.
    repeated = bytes([4 << 1 | 1, 0x55, 50 << 1 | 1, 2, 0x61, 0x62, 2 << 1, 0x66, 1, 2, 3, 4])  # frame 0: a short one and a long one; "Repeat These Extensions" without L; frame 1's payloads
    cases = [
        bytes(16),                                                       # plain zero padding
        extension(5, b"\xaa") + extension(40, b"\x01\x02\x03"),           # unassigned IDs, short and long
        extension(124, bytes(range(1, 13)), flag=0),                     # Opus HD's experimental ID, taking the rest
        extension(126, b"D\x0c" + bytes(range(1, 21))),                  # DRED's marker
        extension(126, b"\x01\x02"),                                      # ID 126 without the marker
        (repeated, 2),
        (bytes([1 << 1, 3 << 1, 1 << 1 | 1, 0, 6 << 1, 1 << 1 | 1, 1, 7 << 1]), 2),  # separators; an increment of 0; a frame past the last
        bytes([40 << 1 | 1, 50, 1, 2, 3]),                                # a length past the padding
        extension(5) + bytes([40 << 1 | 1, 50, 1, 2]),                   # one that fits, then one that does not
        b"\xff" * 12,                                                     # not extension data
        bytes([1, 1]) + extension(6) + bytes([0, 9, 9]),                  # padding bytes, an extension, then plain padding
        bytes([3 << 1]) * 70,                                            # more than are listed one by one
    ]
    audio = []
    for case in cases * 2:
        data, frames = case if isinstance(case, tuple) else (case, 1)
        audio.append(v.opus_packet(31, 0, [40] * frames, code=3, vbr=False, padding_data=data))
    packets, granules = opus_stream(v.opus_head(1, pre_skip=312, rate=48000), audio)
    f = single("opus-extensions", packets, granules, opus_cuts(len(audio)), serial=0x0F0F0050, extension=".opus", codec="Opus")
    f.description = ("An Opus stream whose packets carry extensions in their padding (draft-ietf-mlcodec-opus-extension-07): plain zero padding, unassigned IDs, ID 124 (Opus HD) taking the rest, "
                     "DRED's marker on ID 126 and ID 126 without it, \"Repeat These Extensions\" over two frames, frame separators, a cut extension, padding that is not extension data, padding "
                     "bytes before an extension and more extensions than are listed one by one. The payloads are not real coded data.")
    f.finding("opus.hd-not-decoded", "2 packets carry extension 124")
    f.write()


def opus_extensions_multistream():
    head = v.opus_head(2, family=255, streams=2, coupled=0, mapping=[0, 1])
    first = extension(124, bytes(range(1, 9)), flag=0)
    second = extension(32, b"\x07\x08\x09")
    audio = [multistream_packet([(31, 0, [30], {"code": 3, "vbr": False, "padding_data": first}), (31, 0, [30], {"code": 3, "vbr": False, "padding_data": second})]) for _ in range(20)]
    packets, granules = opus_stream(head, audio)
    f = single("opus-extensions-multistream", packets, granules, opus_cuts(len(audio)), serial=0x0F0F0051, extension=".opus", codec="Opus")
    f.description = ("An Opus stream of two streams per packet (mapping family 255): the first, self-delimited, carries extension 124 in its padding, before the second "
                     "stream's frames, and the second, the last, extension 32.")
    f.finding("opus.hd-not-decoded", "20 packets carry extension 124")
    f.crosscheck = {"valid": True, "skip": {"opusdec": "libopusfile 0.12, which opusdec reads with, refuses channel mapping family 255 (\"Failed to open\": info.c, opus_head_parse returns OP_EIMPL for it; checked with 0.12 and opus-tools 0.2 of Ubuntu 26.04)"}}
    f.write()


def opus_start_negative_crc_failed():
    # The first audio page's granule position is smaller than its samples, but the page fails its CRC (the damaged byte is the position): libogg drops the page, so the start is judged
    # on the first page that passes, and the stream is decoded.
    audio = [v.opus_packet(31, 1, [140]) for _ in range(20)]
    packets, granules = opus_stream(v.opus_head(2, pre_skip=312, rate=48000), audio)
    granules[2 + 9] = 960
    pages = pages_for(0x0F0F0045, packets, granules, opus_cuts(len(audio), per_page=10))
    f = Fixture("opus-start-negative-crc-failed", ".opus")
    for k, p in enumerate(pages):
        f.w.write(p, crc=0x12345678 if k == 2 else None)
    f.stream(0x0F0F0045, pages, codec="Opus")
    f.description = ("An Opus stream whose first audio page has a granule position smaller than its samples and fails its CRC. A page that fails its CRC does not say where the stream "
                     "starts: the start is judged on the first page that passes, which is consistent, so the stream is decoded (the page's output is withheld from the measurements).")
    f.finding("ogg.crc-mismatch", "fails the CRC check")
    f.crosscheck = {"valid": False, "oggz_validate": "ok", "packets": True, "not_compared": {
        "the decoders": "libogg drops the page that fails its CRC, which the analyzer decodes and withholds from the measurements"}}
    f.write()


def opus_gap_then_end_page():
    # A page is lost between the third page and the end-of-stream page, which holds one packet and trims 300 samples of it. RFC 7845 section 4.4 trims against the granule position
    # of the most recent audio data page with completed packets, which the lost page held, so the end page cannot be trimmed: the analyzer keeps the packet whole
    # (opus.md, "Not covered"), where libopusfile drops the page.
    audio = [v.opus_packet(19, 0, [40]) for _ in range(12)]
    packets, granules = opus_stream(v.opus_head(1, pre_skip=312, rate=48000), audio, end_trim=300)
    pages = pages_for(0x0F0F0046, packets, granules, Cuts(1, 1, 4, 4, 3, 1))
    f = Fixture("opus-gap-then-end-page", ".opus")
    for k, p in enumerate(pages):
        if k != 4:
            f.w.write(p)
    f.stream(0x0F0F0046, pages[:4] + pages[5:], codec="Opus")
    f.description = ("A mono Opus stream of 12 packets of 20 ms on four audio pages, the third of which is missing, so that the end-of-stream page, which holds one packet and states a "
                     "granule position 300 samples below the packets, follows a gap. The page's end trimming is measured against the page before it, which is lost, so it is not applied: "
                     "the packet is kept whole.")
    f.finding("ogg.sequence-gap", "jumps from 3 to 5")
    f.crosscheck = {"valid": True, "skip": {"opusinfo": "opusinfo takes the playback length from the granule positions, which count the lost page's samples (0.227 s), where the analyzer counts what it has"}, "pins": {
        "opusdec": {"fewer": 960, "reason": "libopusfile drops an end-of-stream page that follows a gap, since it cannot trim it, and so writes the 960 samples of the page's packet fewer than the analyzer, "
                                            "which keeps the packet whole (docs/formats/opus.md)"}}}
    f.write()


def vorbis_packet_ends_in_floors():
    # external-oggenc-q10.ogg (stereo, oggenc 1.4.0) with two audio packets cut short inside their floors, so that each ends before it has read its floors (Vorbis I specification,
    # section 4.3.2: the packet decode then zeroes all channel output vectors and goes on to the overlap-add): the first packet from the 21st on that has a floor to cut inside is cut
    # inside the first channel's floor, the first from the 41st on inside the second channel's (the model's walk finds the floors' ends). Each still codes a block, which returns its samples: its own contribution is silence and the overlap with its neighbors is as in the source.
    # The container hands the packets over whole, so neither is a cut packet and none is lost (a packet the container cut is a lost block).
    source = pathlib.Path(__file__).resolve().parents[2] / "tests" / "fixtures" / "ogg" / "external-oggenc-q10.ogg"
    data = source.read_bytes()
    found, page_granules = damaged.ogg_packets(data)
    packets = [p for p, _ in found]
    setup = w.Setup(packets[2], 2)
    audio_start = 3

    def floor_ends(packet):
        reader = v.BitReader(packet, 1)
        mode = reader.read(setup.mode_bits)
        if setup.modes[mode][0]:
            reader.read(2)
        _, _, mux, submap = setup.mappings[setup.modes[mode][1]]
        ends = []
        for ch in range(setup.channels):
            w.floor1_nonzero(setup, setup.floors[submap[mux[ch]][0]], reader)
            ends.append(reader.position)
        return ends

    cuts_at = {}
    for first, where in ((audio_start + 20, 0), (audio_start + 40, 1)):
        for index in range(first, len(packets)):
            ends = floor_ends(packets[index])
            before = ends[where - 1] if where else 0
            keep = max(2, (before + 8) // 8)
            if before < 8 * keep < ends[where] and len(packets[index]) > keep:
                cuts_at[index] = keep
                break
        else:
            raise AssertionError("no packet with a floor to cut inside")
    for index, keep in cuts_at.items():
        packets[index] = packets[index][:keep]
    granules = [0] * len(packets)
    segments = []
    for page in range(len(page_granules)):
        on_page = [i for i, (_, pg) in enumerate(found) if pg == page]
        granules[on_page[-1]] = page_granules[page]
        segments.append(sum(len(m.lacing_of(len(packets[i]))) for i in on_page))
    f = single("vorbis-packet-ends-in-floors", packets, granules, segments, serial=struct.unpack("<I", data[14:18])[0], codec="Vorbis")
    first, second = sorted(cuts_at)
    f.description = (f"external-oggenc-q10.ogg with two of its audio packets cut short inside their floors: packet {first + 1} after {cuts_at[first]} bytes, inside the first channel's floor, "
                     f"and packet {second + 1} after {cuts_at[second]} bytes, inside the second channel's floor. Each still codes a block: its output vectors are zero and it goes on to the overlap-add, so it returns the samples of every block "
                     "(Vorbis I, section 4.3.2) and nothing is lost.")
    f.write()


FIXTURES = [
    vorbis_mono, vorbis_writer_claims_differ, vorbis_encoder_other_format, vorbis_encoder_vendor_wins, vorbis_encoder_fields, vorbis_stereo, vorbis_surround, vorbis_start_offset, vorbis_start_trim, vorbis_end_trim_large, vorbis_granule_errors, vorbis_packet_repeated, vorbis_granule_midstream, vorbis_granule_extreme, vorbis_empty_carrier, vorbis_end_page_repeated, vorbis_eos_then_eos, vorbis_eos_mid_then_more, vorbis_first_extreme, vorbis_skip_before_first, vorbis_skip_then_small, vorbis_short_start_trim, vorbis_packet_errors,
    vorbis_ident_invalid, vorbis_header_layout, vorbis_setup_truncated, vorbis_residue_types_and_modes, vorbis_setup_invalid, vorbis_setup_rich, vorbis_codebook_millions, vorbis_vendors,
    opus_toc_configs, opus_cbr, opus_multistream, opus_extensions, opus_extensions_multistream, opus_family255, opus_ambisonics2, opus_ambisonics3, opus_ambisonics3_counts, opus_ambisonics3_dense, opus_head_invalid, opus_granules,
    opus_packets_corrupt, opus_writer_claims_differ, opus_encoder_other_format, opus_encoder_vendor_wins, opus_encoder_fields, opus_tags_variants, opus_r128_gains, opus_r128_invalid,
    vorbis_cut_last_packet, opus_cut_last_packet, opus_empty_frame_tail, opus_multistream_empty_frames,
    vorbis_empty_pages_between, opus_empty_pages_between, vorbis_cut_mid_page, opus_cut_mid_page, opus_zero_frames_packet, opus_start_negative, opus_empty_page_bad_crc, opus_start_negative_crc_failed, opus_gap_then_end_page, vorbis_packet_ends_in_floors,
]


def main():
    hand.OUT.mkdir(parents=True, exist_ok=True)
    for build in FIXTURES:
        build()
    print(f"Wrote {len(FIXTURES)} fixtures to {hand.OUT}")


if __name__ == "__main__":
    main()
