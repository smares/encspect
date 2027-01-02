"""Hand-built fixtures of media authenticity data (ISO/IEC 14496-3:2019/Amd 1:2026 4.5.2.17, ISO/IEC 23003-3:2020/Amd 2:2026 7.19) and of the iif_specific_config of
AAC IIF (ISO/IEC 14496-3:2019/Amd 1:2026 4.6.21.10). The payloads are written from the syntax tables; the signatures are arbitrary bytes that sign nothing."""

import json
from pathlib import Path

import aac_model as M
from aac_block_fixtures import RATE, adts_frames, channel, concat, manifest, mp4_only, stream
from aac_usac_fixtures import CHECK, config as usac_config, escaped, preroll_unit
from mp4_boxes import Bits, rate_index, sync_table

AUTH_START, AUTH_SIG, AUTH_UUID, AUTH_TIME, AUTH_RESILIENCE, AUTH_COUNTER = range(6)
URI = "https://example.invalid/auth"
UUID = bytes.fromhex("6ba7b8109dad11d180b400c04fd430c8")


def entry(w, sequence, kind):
    w.put(sequence, 1).put(kind, 3)


def start(w, usac, sequence, ident, hash_type=2, key=1, provider=0, levels=1, counter=True, first=True, crc=False, extra=None):
    """authExtConfig() or authExtConfigAAC(): extra is (inclusion, [types]) for AAC and (inclusion, [(is config extension, type)]) for USAC."""
    entry(w, sequence, AUTH_START)
    w.put(ident, 8)
    escaped(w, hash_type, 4, 8, 8)
    escaped(w, key, 3, 8, 8)
    if usac:
        w.put(1 if extra else 0, 1)
    escaped(w, provider, 8, 8, 16)
    if provider == 0:
        w.put(len(URI) - 1, 8)
        for byte in URI.encode():
            w.put(byte, 8)
    w.put(levels, 4).put(counter, 1).put(first, 1).put(crc, 1)
    if not usac:
        w.put(1 if extra else 0, 1)
    if extra:
        inclusion, types = extra
        w.put(inclusion, 1).put(len(types) - 1, 7 if usac else 3)
        for kind in types:
            if usac:
                w.put(kind[0], 1)
                escaped(w, kind[1], 7, 8, 16)
            else:
                w.put(kind, 4)


def signature(w, sequence, ident, values, abr=0, extreme=0, partial=None):
    """authExtSig(): values holds the signatures of every level and stream in order; partial, where given, is (start, stop) of each segment."""
    entry(w, sequence, AUTH_SIG)
    w.put(ident, 8).put(1 if partial else 0, 1).put(abr, 2)
    if abr:
        w.put(extreme, 2)
    for number, value in enumerate(values):
        if partial:
            w.put(partial[number][0], 1).put(partial[number][1], 1).put(len(value) - 1, 5)
        else:
            w.put(len(value) - 1, 7)
        for byte in value:
            w.put(byte, 8)


def uuid_entry(w, sequence, first, last, value):
    entry(w, sequence, AUTH_UUID)
    w.put(first, 1).put(last, 1).put(len(value) - 1, 4)
    for byte in value:
        w.put(byte, 8)


def timestamp(w, usac, sequence, ident, kind, samples, values):
    entry(w, sequence, AUTH_TIME)
    w.put(ident, 8).put(kind, 7).put(samples, 1)
    if kind == 0:
        escaped(w, values[0], 12, 16, 32) if usac else escaped(w, values[0], 28, 32, 0)
        w.put(values[1], 12)
    elif kind == 1:
        escaped(w, values[0], 4, 8, 8)
        escaped(w, values[1], 4, 8, 8)
    elif kind == 2:
        w.put(values[0], 64).put(values[1], 8)


def resilience(w, sequence, ident, levels):
    entry(w, sequence, AUTH_RESILIENCE)
    w.put(ident, 8).put(len(levels), 4)
    for level in levels:
        w.put(level, 4)


def counter(w, sequence, ident, value):
    entry(w, sequence, AUTH_COUNTER)
    w.put(ident, 8)
    escaped(w, value, 8, 16, 16)


def entries(w, count, *writers):
    escaped(w, count - 1, 4, 4, 4)
    for write in writers:
        write(w)


def aac_payload(*writers, count=None, nibble=0):
    """The EXT_AUTH_DATA payload of the entries that writers write."""
    def write(w):
        w.put(5, 4).put(nibble, 4)
        entries(w, count or len(writers), *writers)
    return M.payload_bytes(write)


def usac_payload(*writers, count=None, trailing=0):
    def write(w):
        entries(w, count or len(writers), *writers)
    return M.payload_bytes(write) + bytes(trailing)


def sig(number, length=8):
    return bytes((0xAB + number * 16 + i) & 0xFF for i in range(length))


def adts_blocks(payloads):
    ics = channel(M.ONLY_LONG, 0, [[(11, 4), (3, 16)]], gain=150, seed=20)
    return [M.raw_data_block([M.Element(M.SCE, ics=ics), M.Element(M.FIL, payload=p)]) for p in payloads]


def adts_fixture():
    added = M.other_payload(b"", kind=8)
    payloads = [
        aac_payload(
            lambda w: start(w, False, 0, 7, extra=(1, [13, 5])),
            lambda w: uuid_entry(w, 0, 1, 1, UUID),
            lambda w: timestamp(w, False, 0, 7, 0, 0, (63158400, 250)),
            lambda w: counter(w, 0, 7, 0)),
        aac_payload(lambda w: resilience(w, 0, 7, [1]), lambda w: counter(w, 0, 7, 1)) + bytes([0x80, 0xA5, 0x5A]),
        aac_payload(lambda w: signature(w, 0, 7, [sig(n) for n in range(6)], abr=1), lambda w: timestamp(w, False, 0, 7, 1, 1, (20, 480))),
        aac_payload(
            lambda w: signature(w, 0, 7, [sig(n, 4) for n in range(2)], partial=[(1, 0), (0, 1)]),
            lambda w: timestamp(w, False, 0, 7, 2, 0, (0x0123456789ABCDEF, 0x80))),
    ]
    data, rows = concat(adts_frames(adts_blocks(payloads)))
    p = "ADTS/Frame{}/Raw Data Block/FIL/Extension Payload{}/Authentication Extension"
    fields = {
        p.format("", "") + "/AUTH_START/Hash Type": "2 (SHA-256)",
        p.format("", "") + "/AUTH_START/Source URI": URI,
        p.format("", "") + "/AUTH_UUID/UUID": "6ba7b810-9dad-11d1-80b4-00c04fd430c8",
        p.format("", "") + "/AUTH_TIME/Time": "63158400 s",
        p.format("[1]", "") + "/AUTH_RESILIENCE/Resilience Level": "1",
        p.format("[2]", "") + "/AUTH_SIG/Signature[5]/Value": sig(5).hex(),
        p.format("[3]", "") + "/AUTH_TIME/TAI Timestamp": "0x0123456789ABCDEF",
        "ADTS/Frame[1]/Raw Data Block/FIL/Extension Payload[1]/Extension Type Add": "0 (extension_type 15)",
    }
    return "media-authenticity.aac", data, manifest(
        "Four mono blocks whose fill elements carry EXT_AUTH_DATA: the start of an authentication sequence with a source URI and a list of extension types, a UUID, "
        "timestamps of the three kinds, the access unit counter, resilience tags and signatures, whole and in segments; one also an EXT_ADD_TYPES payload.",
        data, rows, [stream("AAC LC", RATE, 1, "Mono", 4 * 1024)], fields,
        trace_skip={1: "faad2 2.11 names no extension type 8 (EXT_ADD_TYPES) in its trace."})


def adts_invalid_fixture():
    payloads = [
        aac_payload(lambda w: start(w, False, 0, 9, hash_type=7, provider=1, levels=0), lambda w: entry(w, 0, 6), nibble=1),
        aac_payload(lambda w: signature(w, 1, 200, [sig(1)])),
        aac_payload(lambda w: counter(w, 0, 9, 5), count=3),
        aac_payload(lambda w: counter(w, 0, 9, 6)),
    ]
    data, rows = concat(adts_frames(adts_blocks(payloads)))
    p = "ADTS/Frame{}/Raw Data Block/FIL/Extension Payload/Authentication Extension"
    fields = {p.format("") + "/AUTH_START/Hash Type": "7 (reserved)", p.format("[3]") + "/AUTH_SEQUENCE_AU_COUNTER/Access Unit Counter": "6"}
    return "media-authenticity-invalid.aac", data, manifest(
        "Four mono blocks whose EXT_AUTH_DATA breaks the syntax: a fill nibble of 1, a reserved hash and entry type, a signature for a sequence with no configuration "
        "before it, and an entry count larger than the payload holds.", data, rows, [stream("AAC LC", RATE, 1, "Mono", 4 * 1024)], fields,
        [["aac.auth-fill-nibble", "fill nibble is 1"], ["aac.auth-reserved-value", "reserves"], ["aac.auth-signature-without-config", "was not read before it"],
         ["aac.fill-payload-overrun", "more than"]],
        skip={"faad": "faad2 2.11 does not know extension type 5 and its frame count is not the subject."})


def usac_unit(payload, independent=1):
    """A USAC access unit of one extension element with payload, then a silent mono channel element."""
    bits = Bits()
    bits.put(independent, 1).put(1, 1).put(0, 1)
    if len(payload) < 255:
        bits.put(len(payload), 8)
    else:
        bits.put(255, 8).put(len(payload) - 253, 16)
    for byte in payload:
        bits.put(byte, 8)
    bits.put(0, 16)
    return bits.align().bytes()


def bits_of(data):
    return "".join(f"{b:08b}" for b in data)


def packed(text):
    return int(text + "0" * (-len(text) % 8), 2).to_bytes((len(text) + 7) // 8, "big")


def usac_element(payload):
    """A present extension element with payload, as a bit string."""
    head = "10" + (f"{len(payload):08b}" if len(payload) < 255 else "1" * 8 + f"{len(payload) - 253:016b}")
    return head + bits_of(payload)


# The audio of the clean fixture: the first four access units of xaac-fd-mono.m4a, whose places its committed report states.
SOURCE = Path(__file__).resolve().parents[2] / "tests" / "fixtures" / "aac" / "xaac-fd-mono"


def find(node, name, out):
    if isinstance(node, dict):
        if node.get("name") == name:
            out.append(node)
        for value in node.values():
            find(value, name, out)
    elif isinstance(node, list):
        for value in node:
            find(value, name, out)
    return out


def bit_start(node):
    return node["offset"] * 8 + (node.get("bitOffset") or 0)


def bit_end(node):
    return bit_start(node) + (node.get("bitLength") or node["length"] * 8)


def audible_source(payloads):
    """The configuration and access units of SOURCE with one more element, of type 15, after the last: its payload is payloads[i] in unit i. Unit 0's audio pre-roll is
    taken out, so no inner configuration disagrees with the new one."""
    data = SOURCE.with_suffix(".m4a").read_bytes()
    report = json.loads((SOURCE.parent / (SOURCE.name + ".report.json")).read_text())
    asc = find(report, "AudioSpecificConfig", [])[0]
    config = find(report, "UsacConfig", [])[0]
    count, elements = find(config, "Elements", [])[0], find(config, "Element", [])
    extensions = find(config, "HasConfigExtension", [])[0]
    text = bits_of(data)
    # Element type ID_USAC_EXT, then the extension type 15 as an escaped value (the marker and 0), no configuration bytes, no default length, no fragmentation.
    element = "11" + "1111" + "00000000" + "0000" + "00"
    start, end = asc["offset"] * 8, (asc["offset"] + asc["length"]) * 8
    changed = (text[start:bit_start(count)] + f"{len(elements):04b}" + text[bit_end(count):bit_start(extensions)] + element + text[bit_start(extensions):end])
    units = []
    for number, unit in enumerate(find(report, "Access Unit", [])[:4]):
        parts = [c for c in unit["children"] if c["name"] != "IsIndependent"]
        begin = unit["offset"] * 8
        body = text[begin:bit_end(parts[-1])]
        if number == 0:
            preroll = parts[0]
            body = text[begin:bit_start(preroll)] + "0" + text[bit_end(preroll):bit_end(parts[-1])]
        units.append(packed(body + usac_element(payloads[number])))
    return packed(changed), units


def usac_fixture():
    long_time = 70000
    payloads = [
        usac_payload(
            lambda w: start(w, True, 0, 3, extra=(0, [(0, 4), (1, 300)])),
            lambda w: uuid_entry(w, 0, 1, 0, UUID[:8]),
            lambda w: timestamp(w, True, 0, 3, 0, 0, (long_time, 250)),
            lambda w: counter(w, 0, 3, 0)),
        # authABREnable 2 at position 1 has three signatures in each level, and there are two levels (Table 159).
        usac_payload(lambda w: signature(w, 0, 3, [sig(n) for n in range(6)], abr=2, extreme=1), lambda w: counter(w, 0, 3, 300)),
        usac_payload(lambda w: timestamp(w, True, 0, 3, 1, 1, (20, 480)), lambda w: counter(w, 0, 3, 2)),
        usac_payload(lambda w: timestamp(w, True, 0, 3, 2, 0, (0x0123456789ABCDEF, 0x80)), lambda w: counter(w, 0, 3, 3)),
    ]
    cfg, units = audible_source(payloads)
    p = "MP4/mdat/Track 1 Samples/AAC/Access Unit{}/EXT[2]/Authentication Extension"
    fields = {
        p.format("") + "/AUTH_START/Extension Type[1]": "300",
        p.format("") + "/AUTH_TIME/Time": str(long_time) + " s",
        p.format("[1]") + "/AUTH_SIG/Signature[5]/Value": sig(5).hex(),
        p.format("[2]") + "/AUTH_TIME/Time Since Long Time": "20 s",
        p.format("[3]") + "/AUTH_TIME/TAI Timestamp": "0x0123456789ABCDEF",
    }
    return mp4_only("usac-media-authenticity.m4a",
                    "Extended HE-AAC with an extension element of type 15 in each access unit, carrying authExtension(): the start of an authentication sequence, a UUID, "
                    "timestamps of the three kinds, the access unit counter and the six signatures the start entry asks for. The audio is that of xaac-fd-mono.m4a.",
                    cfg, 48000, 1, units, [1024] * 4, [stream("Extended HE-AAC (USAC)", 48000, 1, "Mono", 4 * 1024, vbr=True)], fields,
                    [], CHECK, extra=sync_table(units))


def usac_cut_fixture():
    units = [
        usac_unit(usac_payload(lambda w: start(w, True, 0, 3), lambda w: counter(w, 0, 3, 0))),
        usac_unit(usac_payload(lambda w: counter(w, 0, 3, 1))),
        usac_unit(usac_payload(lambda w: counter(w, 0, 3, 2), trailing=2)),
        usac_unit(usac_payload(lambda w: counter(w, 0, 3, 3), count=2)),
    ]
    cfg = usac_config([("EXT", 15), ("SCE", False)])
    return mp4_only("usac-media-authenticity-cut.m4a",
                    "Extended HE-AAC whose authentication payloads break: the third access unit has bytes after its last entry, the fourth states one entry more than it "
                    "holds.",
                    cfg, RATE, 1, units, [1024] * 4, [stream("Extended HE-AAC (USAC)", RATE, 1, "Mono", 4 * 1024, vbr=True)], {},
                    [["aac.auth-trailing", "after its last entry"], ["aac.auth-unreadable", "ends inside an entry"]], CHECK, extra=sync_table(units))


def put_text(w, text):
    for byte in text.encode():
        w.put(byte, 8)


def iif_tag(w, ident, text, controllable=False):
    w.put(ident, 8).put(len(text.encode()), 4)
    put_text(w, text)
    w.put(1 if controllable else 0, 1)
    if controllable:
        w.put(1, 1)


def iif_asc(body):
    """An AudioSpecificConfig of object type 47, 48 kHz and channel configuration 0, then what body writes."""
    w = Bits()
    w.put(31, 5).put(47 - 32, 6).put(rate_index(48000), 4).put(0, 4)
    body(w)
    return w.align().bytes()


def iif_full(w):
    """Every part of iif_specific_config: two block streams with metadata, a stereo presentation with a mono subset, two target devices, one configuration update
    and block tags with zones."""
    w.put(7, 5).put(4, 4).put(0, 1).put(0, 2).put(0, 2)                          # frame properties
    w.put(4 - 1, 8)                                                              # audio bus width
    w.put(2, 5).put(0, 2).put(1, 1).put(0, 1)                                    # block 0: 2 signals, lossless priority 0
    w.put(1, 4).put(0, 8).put(1, 1).put(2, 4)                                    # metadata: type 0, instance tag 3
    w.put(1, 1).put(1, 2).put(0, 2).put(1, 1).put(15, 4).put(60000 - 1, 32).put(1001 - 1, 32).put(1, 1).put(4, 4)
    w.put(0, 1)                                                                  # use_explicit_metadata_signalling
    w.put(2, 5).put(0, 2).put(0, 1).put(0, 4).put(1, 1).put(0, 1)                # block 1, then no metadata block
    w.put(1, 1)                                                                  # pcm_word_length_index: 24 bits
    w.put(1, 2).put(2, 5).put(1, 3).put(1, 5)                                    # presentation: stereo, one subset: centre
    w.put(1, 1).put(0, 1).put(0, 7).put(2, 3).put(1, 7).put(2, 3)                # the centre mixed from channels 0 and 1
    w.put(0, 2)                                                                  # end of the presentations
    w.put(2, 4).put(1, 1).put(1, 1).put(0, 1).put(1, 2)                          # two devices; block 1 goes to device 0 only
    w.put(1, 1).put(0, 3).put(1, 1).put(20, 5).put(1, 1).put(5, 12)              # device 0, signal 0: main, -4 dB, 20 samples
    w.put(0, 1).put(0, 1).put(0, 1)                                              # device 0, signal 1: not connected
    w.put(0, 3).put(1, 3).put(0, 3)                                              # interleaving, one update of index 1
    w.put(0, 1).put(0, 3)                                                        # update: active subset 1
    w.put(1, 1)                                                                  # override defaults
    w.put(1, 1).put(1, 1).put(1, 3).put(0, 1)                                    # device 0 roles: signal 0 auxiliary 1
    w.put(1, 1).put(1, 1).put(0, 1).put(30, 5).put(1, 1).put(1, 1).put(70, 7)    # device 0 parameters of signal 0: +7 dB, relative delay
    w.put(0, 1).put(0, 1)                                                        # device 1: no overrides
    w.put(1, 1)                                                                  # block tags
    w.put(1, 1).put(3 - 1, 8)
    iif_tag(w, 3, "eng", controllable=True)
    iif_tag(w, 14, "")
    iif_tag(w, 13, "Käs")
    w.put(0, 1)                                                                  # default skip
    w.put(0, 1)                                                                  # block 1: no tags
    w.put(1, 1).put(2, 4).put(1, 8).put(2, 8)                                    # excluded zones of block 0


def iif_reserved(w):
    """Reserved frame_length_idx, window shape, rate multipliers and metadata type."""
    w.put(11, 5).put(0, 4).put(0, 1).put(3, 2).put(3, 2)
    w.put(1 - 1, 8)
    w.put(1, 5).put(3, 2).put(0, 1)
    w.put(1, 4).put(5, 8).put(0, 1).put(0, 1).put(1, 1).put(0, 1)
    w.put(0, 1).put(0, 1)
    w.put(0, 2)
    w.put(0, 4)
    w.put(0, 3).put(0, 3)
    w.put(1, 1).put(1, 1).put(0, 8)                                              # block tags: one, of the reserved ID 0
    iif_tag(w, 0, "")
    w.put(0, 1)


def iif_objects(w):
    """The presentations the first configuration lacks: a sent channel mask with a subset mixed as a channel pair, higher order Ambisonics and objects; and a metadata
    block after the block streams' signals."""
    w.put(7, 5).put(0, 4).put(1, 1).put(0, 2)                                    # frame properties, window switching
    w.put(8 - 1, 8)                                                              # audio bus width
    w.put(8, 5).put(0, 2).put(0, 1)                                              # one block of 8 signals
    w.put(1, 4).put(0, 8).put(0, 1).put(0, 1).put(1, 1).put(0, 1)                # metadata: type 0, byte aligned
    w.put(0, 1)                                                                  # use_explicit_metadata_signalling
    w.put(1, 1)                                                                  # a metadata block follows
    w.put(1, 4).put(0, 8).put(1, 1).put(1, 4).put(0, 1).put(1, 1).put(0, 1)      # its metadata: type 0, instance tag 2
    w.put(1, 1).put(0, 1)                                                        # explicit signalling; no further metadata block
    w.put(1, 2).put(0, 5).put(0, 2).put(0x3, 15)                                 # channels: a sent mask of front left and right
    w.put(1, 3).put(0, 5).put(0, 2).put(0xC, 15)                                 # one subset: centre and LFE, which the superset lacks
    w.put(1, 1).put(1, 1).put(0, 7).put(2, 3).put(1, 7).put(3, 3)                # mixed as a pair into channels 0 and 1
    w.put(2, 2).put(0, 3)                                                        # Ambisonics of order 1
    w.put(3, 2).put(5, 8).put(1, 1).put(2, 4).put(2 - 1, 8)                      # two objects, metadata type 5, instance tag 3
    w.put(0, 2)                                                                  # end of the presentations
    w.put(0, 3).put(0, 3)                                                        # interleaving, no update
    w.put(0, 1)                                                                  # no block tags


def iif_many(w):
    """257 block streams without a signal, more than the analyzer reads."""
    w.put(7, 5).put(0, 4).put(1, 1).put(0, 2)
    w.put(256 - 1, 8)
    for _ in range(257):
        w.put(0, 5).put(0, 4).put(0, 1)


IIF_CHECK = {"ffprobe": False, "mp4box": True, "mp4box_samples": True, "faad": None,
             "skip": {"ffprobe": "ffmpeg does not implement audio object type 47.", "faad": "faad2 2.11 does not read audio object type 47."}}


def iif_fixtures():
    out = []
    p = "MP4/moov/trak/mdia/minf/stbl/stsd/mp4a/esds/ES_Descriptor/DecoderConfigDescriptor/DecoderSpecificInfo/AudioSpecificConfig/IIF Specific Config"
    for name, body, description, findings, fields in [
        ("aac-iif-config.m4a", iif_full, "AAC IIF (audio object type 47) whose iif_specific_config has two block streams with metadata, a stereo presentation with a subset, "
         "two target devices, a configuration update and block tags with zones; the access units are zero bytes, which nothing reads.", [], {
             p + "/Frame Properties/Frame Length": "1024 samples",
             p + "/Audio Bus Source/PCM Word Length": "24 bits",
             p + "/Block Stream Tags/Block Tags/Tag/Tag Value": "eng"}),
        ("aac-iif-reserved.m4a", iif_reserved, "AAC IIF whose iif_specific_config has a reserved frame_length_idx, window shape, rate multiplier and metadata type.",
         [["aac.iif-reserved-value", "reserves"]], {p + "/Frame Properties/Frame Length": "11 (reserved)"}),
        ("aac-iif-presentations.m4a", iif_objects, "AAC IIF whose iif_specific_config has a channel presentation with a sent channel mask and a subset mixed as a channel "
         "pair, a higher order Ambisonics presentation, an object presentation and a metadata block.", [], {
             p + "/Audio Presentations/Presentation/Channel Mask": "0x3",
             p + "/Audio Presentations/Presentation/Channel Subset/Subset Mix/Upmix Gain": "2 (-3 dB)",
             p + "/Audio Presentations/Presentation[1]/Ambisonic Order": "1",
             p + "/Audio Presentations/Presentation[2]/Audio Objects": "2"}),
        ("aac-iif-block-streams.m4a", iif_many, "AAC IIF whose iif_specific_config has 257 block streams, more than any level allows.",
         [["aac.iif-too-many-block-streams", "more than 256 block streams"]], {}),
    ]:
        units = [bytes(8)] * 3
        out.append(mp4_only(name, description, iif_asc(body), 48000, 1, units, [1024] * 3,
                            [stream("AAC IIF", 48000, 0, None, 3 * 1024 if name.endswith(("config.m4a", "presentations.m4a")) else 0, vbr=True, layout=[])], fields,
                            findings + [["aac.object-type-not-analyzed", "audio data of AAC IIF"]], IIF_CHECK, extra=sync_table(units)))
    return out


def fixtures():
    return [("adts",) + adts_fixture(), ("adts",) + adts_invalid_fixture(), ("mp4",) + usac_fixture(), ("mp4",) + usac_cut_fixture()] + [("mp4",) + f for f in iif_fixtures()]
