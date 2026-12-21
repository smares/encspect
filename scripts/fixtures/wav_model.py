"""An independent reading of RIFF/WAVE files, for the manifests of the WAV fixtures and their cross-check.

Written from Microsoft's "Multimedia Programming Interface and Data Specifications 1.0" (RIFF, WAVE, LIST/INFO, cue, plst, adtl), the
"Multimedia Data Standards Update" of April 1994 (fact, inst, smpl, the extra fields of the WAVE types), mmreg.h and ksmedia.h (format tags,
sub-format GUIDs and the channel mask), the sub-format GUIDs of ksuuids.h and mfapi.h that Microsoft's "Multiple channel audio data and WAVE files" and
"Audio Subtype GUIDs" name, EBU Tech 3285 (bext) and Tech 3306-2009 (RF64, ds64), ITU-R BS.2088 (BW64, ds64, chna, axml), apart from the analyzer: the chunk tree, the fmt
fields and the figures of the stream that a manifest states come from here. The signal generators and the byte builders the fixture scripts use
live here too.

    read(data)          the chunk tree of a file: {"magic", "size", "form", "end", "chunks": [...], "ds64", ...}; a Wave64 file (the layout
                        that dr_wav and PRONOM fmt/951 give and FFmpeg's w64 files show) is read by read_w64 with the same result
    manifest(data)      what the analyzer must report about a file that is well formed enough to have a stream: the length, the chunks, the stream
"""

import math
import struct
import uuid

import adpcm_model
import pcm_model

SPEAKERS = [
    "front left", "front right", "front center", "LFE", "back left", "back right", "front left of center", "front right of center", "back center",
    "side left", "side right", "top center", "top front left", "top front center", "top front right", "top back left", "top back center", "top back right",
]

BASE_GUID = bytes.fromhex("00001000" "800000aa00389b71")  # the twelve bytes after the format tag in a sub-format GUID (ksmedia.h)

LINEAR = (0x0001, 0x0003, 0x0006, 0x0007)
ROUTED = {0x0050: "mpeg-audio", 0x0055: "mpeg-audio", 0x0008: "dts", 0x2000: "ac-3", 0x2001: "dts", 0x0160: "wma", 0x0161: "wma", 0x0162: "wma-pro", 0x0163: "wma-lossless", 0x000A: "wma-voice"}
# The sub-format GUIDs of Ambisonic B-format (Richard Dobson, "Developments in Audio File Formats", ICMC 2000, Appendix A, {00000001-0721-11d3-8644-C8C1CA000000}
# and {00000003-0721-11d3-8644-C8C1CA000000}) with the format tag whose samples they store.
B_FORMAT_GUIDS = {
    uuid.UUID("00000001-0721-11d3-8644-c8c1ca000000").bytes_le: 1,
    uuid.UUID("00000003-0721-11d3-8644-c8c1ca000000").bytes_le: 3,
}

# Sub-format GUIDs that are no format tag but are named in Microsoft's headers (as stored in the file: the first three groups little-endian):
# MEDIASUBTYPE_DOLBY_AC3 and MEDIASUBTYPE_MPEG2_AUDIO (ksuuids.h), MFAudioFormat_Dolby_DDPlus (mfapi.h).
NAMED_GUIDS = {
    uuid.UUID("e06d802c-db46-11cf-b4d1-00805f6cbbea").bytes_le: "ac-3",
    uuid.UUID("a7fb87af-2d02-42fb-a4d4-05cd93843bdd").bytes_le: "e-ac-3",
    uuid.UUID("e06d802b-db46-11cf-b4d1-00805f6cbbea").bytes_le: "mpeg-audio",
}
LIST_TYPES = (b"INFO", b"adtl", b"wavl")


def u16(data, at, big=False):
    return struct.unpack_from(">H" if big else "<H", data, at)[0]


def u32(data, at, big=False):
    return struct.unpack_from(">I" if big else "<I", data, at)[0]


def u64(data, at):
    return struct.unpack_from("<Q", data, at)[0]


def is_id(raw):
    return len(raw) == 4 and raw[0] != 0x20 and all(0x20 <= b <= 0x7E for b in raw)


# The IDs of the top-level chunks the analyzer lists, and in any case fmt , fact and data (the chunks it reads under another case).
KNOWN_IDS = ("fmt ", "fact", "data", "ds64", "bext", "cue ", "plst", "LIST", "smpl", "inst", "chna", "axml", "bxml", "sxml", "iXML", "id3 ", "ID3 ", "JUNK", "PAD ", "levl", "link", "dbmd", "qlty", "r64m", "CSET")


def is_known(raw):
    text = raw.decode("latin1")
    return text in KNOWN_IDS or text.lower() in ("fmt ", "fact", "data")


def read_chunks(data, at, end, big, ds64=None, top=False, rf64=False, depth=0, in_list=None):
    """The chunks in [at, end): each {"id", "offset", "size" (as stated, resolved through ds64), "length" (the bytes the file holds), "pad", "children"?}.
    Reading stops at a chunk that runs past the end, a chunk without a plausible ID, and a data chunk whose size is a placeholder."""
    chunks = []
    stop = at
    listed = 0
    while at + 8 <= end:
        raw = data[at:at + 4]
        if not is_id(raw):
            break
        stated = u32(data, at + 4, big)
        cid = raw.decode("latin1")
        # Chunk IDs in another case than fmt , fact and data (at the top level, and data in a wavl list) are those chunks.
        key = cid
        if cid.lower() in ("fmt ", "fact", "data") and cid != cid.lower() and (not in_list or (in_list == "wavl" and cid.lower() == "data")):
            key = cid.lower()
        beyond = listed >= 2048
        body = at + 8
        resolved = stated
        if rf64 and top and stated == 0xFFFFFFFF and ds64 is not None:
            resolved = ds64["data_size"] if cid == "data" else ds64["table"].get(cid, stated)
        remaining = end - body
        placeholder = key == "data" and ((stated == 0xFFFFFFFF and resolved == stated) or (stated == 0 and remaining > 0 and not (body + 8 <= end and is_id(data[body:body + 4]))))
        if placeholder:
            length = remaining
        else:
            length = min(resolved, remaining)
        chunk = {"id": cid, "key": key, "offset": at, "size": resolved, "length": length, "stated": stated, "placeholder": placeholder, "pad": False}
        body_end = body + length
        nxt = body_end
        if length % 2 == 1 and resolved <= remaining and not placeholder:
            padded = body_end + 1 + 8 <= end and is_id(data[body_end + 1:body_end + 5])
            unpadded = body_end + 8 <= end and is_id(data[body_end:body_end + 4])
            # Where both places look like an ID, the one that is a chunk the format lists is the next chunk.
            both_known = padded and unpadded and is_known(data[body_end:body_end + 4]) and not is_known(data[body_end + 1:body_end + 5])
            if body_end < end and not (not padded and unpadded) and not both_known:
                chunk["pad"] = True
                nxt = body_end + 1
        chunk["end"] = nxt
        if cid == "LIST" and length >= 4 and depth < 8:
            kind = data[body:body + 4]
            chunk["list_type"] = kind.decode("latin1")
            chunk["children"], _ = read_chunks(data, body + 4, body_end, big, depth=depth + 1, in_list=chunk["list_type"])
        # Past the 2,048 chunks the report lists, the walk goes on for the fmt and data chunks only.
        if not beyond or key in ("fmt ", "data", "fact", "slnt") or (cid == "LIST" and data[body:body + 4] == b"wavl"):
            chunks.append(chunk)
        listed += 1
        stop = nxt
        if resolved > remaining or placeholder:
            break
        at = nxt
    return chunks, stop


W64_RIFF = uuid.UUID("66666972-912E-11CF-A5D6-28DB04C10000").bytes_le
W64_WAVE = uuid.UUID("65766177-ACF3-11D3-8CD1-00C04F8EDB8A").bytes_le
W64_LIST = uuid.UUID("7473696C-912F-11CF-A5D6-28DB04C10000").bytes_le
W64_TAIL = uuid.UUID("00000000-ACF3-11D3-8CD1-00C04F8EDB8A").bytes_le[4:]


def w64_guid(guid):
    """A chunk GUID as the analyzer shows it: the text of the GUID and, in brackets, the four characters that name it."""
    text = str(uuid.UUID(bytes_le=bytes(guid)))
    if guid == W64_RIFF:
        return f"{text} (riff)"
    if guid == W64_WAVE:
        return f"{text} (wave)"
    if guid == W64_LIST:
        return f"{text} (LIST)"
    if guid[4:] == W64_TAIL and is_id(guid[:4]):
        return f"{text} ({guid[:4].decode('latin1')})"
    return text


def w64_key(guid):
    """The RIFF ID a Wave64 chunk stands for: fmt, fact, data and the other four-character names, LIST, or the GUID text."""
    if guid == W64_LIST:
        return "LIST"
    if guid[4:] == W64_TAIL and is_id(guid[:4]):
        return guid[:4].decode("latin1")
    return str(uuid.UUID(bytes_le=bytes(guid)))


def read_w64(data):
    """A Wave64 file: the riff GUID, the size of the whole file, the wave GUID, then chunks of a GUID, a 64-bit size that counts these 24 bytes and
    the data, each padded to a multiple of 8 bytes from the start of the file."""
    if data[:16] != W64_RIFF or data[24:40] != W64_WAVE:
        raise ValueError("not a Wave64 file")
    size = u64(data, 16)
    placeholder = size < 40 or size > len(data) * 4 + (1 << 40)
    end = len(data) if placeholder else min(size, len(data))
    chunks = []
    at = 40
    stop = at
    listed = 0
    while at + 24 <= end:
        stated = u64(data, at + 16)
        if stated < 24:
            break
        past = stated > end - at
        length = end - at - 24 if past else stated - 24
        nxt = end if past else min(at + ((stated + 7) & ~7), end)
        guid = data[at:at + 16]
        key = w64_key(guid)
        # Past the 2,048 chunks the report lists, the walk goes on for the fmt and data chunks only.
        if listed < 2048 or key in ("fmt ", "data", "fact"):
            chunks.append({"id": w64_guid(guid), "key": key, "offset": at, "end": nxt, "size": stated - 24, "length": length, "placeholder": False, "stated": stated})
        listed += 1
        stop = nxt
        if past:
            break
        at = nxt
    result = {"magic": "Wave64", "size": size, "form": "WAVE", "big": False, "end": end, "placeholder": placeholder, "declared_end": None if placeholder else size,
              "chunks": chunks, "ds64": None, "stop": stop}
    for chunk in chunks:
        key = chunk["key"]
        if key == "fmt " and "fmt" not in result:
            result["fmt"] = parse_fmt(data, {"offset": chunk["offset"] + 16, "length": chunk["length"]}, False)
        elif key == "fact" and "fact" not in result and chunk["length"] >= 4 and not (
                "data" not in result and data[chunk["offset"] + 24:chunk["offset"] + 33] == b"lossyWAV "):
            result["fact"] = u32(data, chunk["offset"] + 24)
        elif key == "data" and "data" not in result:
            result["data"] = {**chunk, "offset": chunk["offset"] + 16}
    return result


def read(data):
    """The RIFF chunk of a file: its header, the chunks, and the figures of the fmt, fact, data and ds64 chunks."""
    if data[:16] == W64_RIFF:
        return read_w64(data)
    magic = data[:4].decode("latin1")
    if magic not in ("RIFF", "RIFX", "RF64", "BW64") or data[8:12] != b"WAVE":
        raise ValueError("not a WAVE file")
    big = magic == "RIFX"
    size = u32(data, 4, big)
    ds64 = None
    if magic in ("RF64", "BW64") and data[12:16] == b"ds64" and u32(data, 16) >= 24:
        table = {}
        count = u32(data, 12 + 8 + 24) if u32(data, 16) >= 28 else 0
        for i in range(min(count, (u32(data, 16) - 28) // 12, 1024)):
            entry = 12 + 8 + 28 + 12 * i
            if is_id(data[entry:entry + 4]):
                table.setdefault(data[entry:entry + 4].decode("latin1"), u32(data, entry + 4) | (u32(data, entry + 8) << 32))
        ds64 = {"riff_size": u64(data, 20), "data_size": u64(data, 28), "sample_count": u64(data, 36), "table": table}
    placeholder = False
    if magic in ("RF64", "BW64") and size == 0xFFFFFFFF:
        total = ds64["riff_size"] if ds64 else None
    elif size in (0, 0xFFFFFFFF) or size < 4:
        total = None
    else:
        total = size
    if total is None:
        placeholder = True
        end = len(data)
    else:
        end = min(8 + total, len(data))
    chunks, stop = read_chunks(data, 12, end, big, ds64, True, magic in ("RF64", "BW64"))
    result = {"magic": magic, "size": size, "form": "WAVE", "big": big, "end": end, "placeholder": placeholder, "declared_end": None if total is None else 8 + total, "chunks": chunks, "ds64": ds64, "stop": stop}
    for chunk in chunks:
        if chunk["key"] == "fmt " and "fmt" not in result:
            result["fmt"] = parse_fmt(data, chunk, big)
        elif chunk["key"] == "fact" and "fact" not in result and chunk["length"] >= 4 and not (
                "data" not in result and data[chunk["offset"] + 8:chunk["offset"] + 17] == b"lossyWAV "):
            # lossyWAV's text, which states no sample length.
            samples = u32(data, chunk["offset"] + 8, big)
            result["fact"] = ds64["sample_count"] if magic == "RF64" and samples == 0xFFFFFFFF and ds64 else samples
        elif chunk["key"] == "data" and "data" not in result:
            result["data"] = chunk
    return result


def parse_fmt(data, chunk, big):
    at = chunk["offset"] + 8
    length = chunk["length"]
    if length < 14:
        return None
    # The common fields of WAVEFORMAT are 14 bytes; wBitsPerSample follows them in a chunk of 16.
    fmt = {"tag": u16(data, at, big), "channels": u16(data, at + 2, big), "rate": u32(data, at + 4, big), "average": u32(data, at + 8, big),
           "align": u16(data, at + 12, big), "bits": u16(data, at + 14, big) if length >= 16 else 0, "short": length < 16, "valid": None, "mask": None,
           "coding": None, "named": None}
    fmt["coding"] = fmt["tag"]
    if length >= 18:
        fmt["cb"] = u16(data, at + 16, big)
        fmt["extra"] = data[at + 18:at + 18 + min(fmt["cb"], max(0, length - 18))]
        if fmt["tag"] == 0xFFFE and fmt["cb"] >= 22 and length >= 40:
            fmt["valid"] = u16(data, at + 18, big)
            fmt["mask"] = u32(data, at + 20, big)
            guid = data[at + 24:at + 40]
            if guid[4:] == BASE_GUID:
                fmt["coding"] = struct.unpack("<I", guid[:4])[0]
            elif guid in B_FORMAT_GUIDS:
                # Ambisonic B-format (Dobson, "Developments in Audio File Formats", ICMC 2000, Appendix A): plain PCM or IEEE float samples.
                fmt["coding"] = B_FORMAT_GUIDS[guid]
                fmt["bformat"] = True
            else:
                fmt["named"] = NAMED_GUIDS.get(guid)
    if fmt["tag"] == 0xFFFE and fmt["valid"] is None and fmt["mask"] is None:
        # An extension too short for the sub-format: the samples are read as integer PCM.
        fmt["coding"] = 1
    return fmt


def layout(fmt):
    """The speakers the stream's channels feed, as the analyzer words them."""
    channels = fmt["channels"]
    mask = fmt["mask"]
    if not 1 <= channels <= 64:
        return []
    if fmt.get("bformat"):
        # The signals are not speaker feeds; the AMB specification sets the channel mask to zero.
        return ["discrete"] * channels
    if fmt["tag"] == 0xFFFE and mask:
        # Microsoft, "Multiple channel audio data and WAVE files": bits past the channels are ignored, channels past the bits have no speaker.
        names = [SPEAKERS[bit] if bit < 18 else "discrete" for bit in range(32) if mask >> bit & 1][:channels]
        return names + ["discrete"] * (channels - len(names))
    return {1: ["front center"], 2: ["front left", "front right"]}.get(channels, [])


CODECS = {0x0001: "PCM", 0x0003: "PCM (floating-point)", 0x0006: "A-law", 0x0007: "Mu-law"}


def data_info(riff):
    """The first data chunk in document order and the bytes and silent samples of the audio it stands for: a data chunk of a wavl list is followed by the
    other data chunks and the silence of the list, which add to the audio."""
    first = None
    extra = 0
    silent = 0
    def walk(chunks, in_wavl):
        nonlocal first, extra, silent
        for c in chunks:
            if c.get("key", c["id"]) == "data":
                if first is None:
                    first = (c, in_wavl)
                    c["in_wavl"] = in_wavl
                elif in_wavl and first[1]:
                    extra += c["length"]
            elif c.get("key", c["id"]) == "slnt" and in_wavl and c["length"] >= 4:
                silent += u32(riff["_data"], c["offset"] + 8)
            elif c["id"] == "LIST" and c.get("list_type") == "wavl":
                walk(c["children"], True)
    walk(riff["chunks"], False)
    return (first[0] if first else None), extra, silent


def wavl_pieces(riff):
    """The pieces of the audio in a wavl list, in file order: ("data", start, length) and ("silence", frames), each with the list that holds it, or None where the first data chunk
    is not in a wavl list. A silence chunk of another list than the first data chunk's belongs to no piece the decoder joins."""
    pieces = []
    first_list = []

    def walk(chunks, current):
        for c in chunks:
            key = c.get("key", c["id"])
            if key == "data" and current is not None:
                if not first_list:
                    first_list.append(current)
                if current is first_list[0]:
                    pieces.append((current, "data", c["offset"] + 8, c["length"]))
            elif key == "slnt" and current is not None and c["length"] >= 4:
                pieces.append((current, "silence", u32(riff["_data"], c["offset"] + 8), 0))
            elif c["id"] == "LIST" and c.get("list_type") == "wavl":
                walk(c["children"], c)
    walk(riff["chunks"], None)
    return pieces, (first_list[0] if first_list else None)


# IEC 61937 (S/PDIF passthrough) bursts in 16-bit stereo samples, from the freely available previews of IEC 61937-1:2021 (the burst-preamble, 6.1.6 to
# 6.1.8), IEC 61937-2:2021 (Table 2, the data types) and IEC 61937-3:2017 (AC-3 and E-AC-3).
IEC_SYNC = b"\x72\xf8\x1f\x4e"  # Pa = F872h, Pb = 4E1Fh as the 16-bit samples they are, little-endian
# data type (bits 0 to 6 of Pc): (name, repetition period in IEC 60958 frames, unit of Pd, codec route)
IEC_TYPES = {
    1: ("AC-3", 1536, "bits", "ac-3"), 4: ("MPEG-1 Layer I", 384, "bits", "mpeg-audio"),
    5: ("MPEG-1 Layer II or III", 1152, "bits", "mpeg-audio"), 6: ("MPEG-2 audio with extension", 1152, "bits", "mpeg-audio"),
    7: ("MPEG-2 AAC", 1024, "bits", "aac-adts"), 8: ("MPEG-2 Layer I", 768, "bits", "mpeg-audio"),
    9: ("MPEG-2 Layer II", 2304, "bits", "mpeg-audio"), 10: ("MPEG-2 Layer III", 1152, "bits", "mpeg-audio"),
    11: ("DTS type I", 512, "bits", "dts"), 12: ("DTS type II", 1024, "bits", "dts"), 13: ("DTS type III", 2048, "bits", "dts"),
    14: ("ATRAC", 512, "bits", None), 15: ("ATRAC 2/3", 1024, "bits", None), 16: ("ATRAC-X", 2048, "bits", None),
    48: ("ATRAC-X low latency", 512, "bits", None), 80: ("ATRAC-X low latency", 256, "bits", None), 112: ("ATRAC-X low latency", 128, "bits", None),
    18: ("WMA Professional type I", 2048, "bits", None), 50: ("WMA Professional type II", 2048, "bits", None),
    82: ("WMA Professional type III", 1024, "bits", None), 114: ("WMA Professional type IV", 512, "bits", None),
    19: ("MPEG-2 AAC low sampling frequency", 2048, "bits", "aac-adts"), 51: ("MPEG-2 AAC low sampling frequency", 4096, "bits", "aac-adts"),
    20: ("MPEG-4 AAC", 1024, "bits", "aac-adts"), 52: ("MPEG-4 AAC", 2048, "bits", "aac-adts"), 84: ("MPEG-4 AAC", 4096, "bits", "aac-adts"),
    116: ("MPEG-4 AAC", 512, "bits", "aac-adts"), 21: ("E-AC-3", 6144, "bytes", "e-ac-3"), 22: ("MAT", 15360, "bytes", None),
}
IEC_CHAIN = 3


def iec_header(data, at):
    """(pc, pd) of the burst preamble at at, or None: the sync words are there and the data type is one of the table, null data (0) or pause (3)."""
    if at + 8 > len(data) or data[at:at + 4] != IEC_SYNC:
        return None
    pc, pd = struct.unpack_from("<HH", data, at + 4)
    return (pc, pd) if (pc & 0x7F) in IEC_TYPES or (pc & 0x7F) in (0, 3) else None


def iec_length(kind, pd, unit):
    return {"bits": (pd + 7) // 8, "bytes": pd, "8bytes": pd * 8}[unit]


def iec_pause_end(at, pd):
    """Where the frame after a pause or null burst at at lies: the preamble and the payload of Pd bits, up to a whole frame."""
    return at + -(-(8 + (pd + 7) // 8) // 4) * 4


def iec_chain(data):
    """The chain at the start of the data: after the zero frames and any pause or null bursts (at most 1 MiB of them together), IEC_CHAIN bursts of one
    audio data type and bitstream number at the repetition period, each with a payload that fits the period and the data. (first, data type) or None;
    first is where the first burst of any kind starts."""
    limit = min(len(data), 1 << 20)

    def skip_zeros(at):
        while at < limit and data[at:at + 4] == b"\0\0\0\0":
            at += 4
        return at

    first = at = skip_zeros(0)
    while True:
        if at >= limit:
            return None
        head = iec_header(data, at)
        if head is None:
            return None
        if (head[0] & 0x7F) not in (0, 3):
            break
        at = skip_zeros(iec_pause_end(at, head[1]))
    if (head[0] & 0x7F) not in IEC_TYPES:
        return None
    kind = head[0] & 0x7F
    name, repetition, unit, codec = IEC_TYPES[kind]
    period = repetition * 4
    for i in range(IEC_CHAIN):
        header = iec_header(data, at + i * period)
        if header is None or (header[0] & 0x7F) != kind or header[0] >> 13 != head[0] >> 13:
            return None
        length = iec_length(kind, header[1], unit)
        if length == 0 or length > period - 8 or at + i * period + 8 + length > len(data):
            return None
    return first, kind


def iec_walk(data, first, kind):
    """The bursts of the chain's data type and bitstream number, from the first burst of any kind: each is (offset, header, length of its payload
    read), found at the repetition period; where none starts, the next valid preamble is looked for, and a burst of another type is skipped. Pause and
    null bursts are stepped over by their length code and counted, with the runs of them, not listed. Returns {"bursts": [...], "pauses": n,
    "pause_runs": n, "findings": {code: count}, "nodes": [offsets of the listed bursts]}."""
    name, repetition, unit, codec = IEC_TYPES[kind]
    period = repetition * 4
    start = first
    while (iec_header(data, start)[0] & 0x7F) in (0, 3):
        start = iec_pause_end(start, iec_header(data, start)[1])
        while data[start:start + 4] == b"\0\0\0\0":
            start += 4
    bitstream = iec_header(data, start)[0] >> 13
    found = {"bursts": [], "pauses": 0, "pause_runs": 0, "findings": {}, "payload_bytes": 0, "nodes": []}

    def note(code):
        found["findings"][code] = found["findings"].get(code, 0) + 1

    def next_header(frm):
        at = frm + (-(frm) % 4)
        while at + 8 <= len(data):
            if data[at:at + 2] == b"\x72\xf8" and iec_header(data, at):
                return at
            at += 4
        return None

    def done():
        if found["pauses"]:
            note("wav.iec61937-pause-bursts")
        return found

    position = first
    expected = first
    search = first
    in_pause_run = False
    while True:
        header = iec_header(data, position)
        if header is None:
            nxt = next_header(search)
            if nxt is None:
                if any(data[search:]):
                    note("wav.iec61937-data-after-bursts")
                return done()
            if expected >= 0:
                note("wav.iec61937-burst-spacing" if nxt < expected else "wav.iec61937-burst-missing")
            position, expected = nxt, -1
            continue
        pc, pd = header
        if (pc & 0x7F) in (0, 3):
            found["pauses"] += 1
            if not in_pause_run:
                found["pause_runs"] += 1
                in_pause_run = True
            search = position + 8
            position = iec_pause_end(position, pd)
            expected = -1
            continue
        in_pause_run = False
        if (pc & 0x7F) != kind or pc >> 13 != bitstream:
            found["nodes"].append(position)
            note("wav.iec61937-type-changed")
            search = position + 8
            position = search
            expected = -1
            continue
        length = iec_length(kind, pd, unit)
        room = period - 8
        at = position + 8
        too_long = length > room
        cut = at + min(length, room) > len(data)
        payload = min(length, room, len(data) - at)
        if cut and payload % 2:
            payload -= 1
        if too_long or cut or payload == 0:
            note("wav.iec61937-length-invalid")
        if pc & 0x80:
            note("wav.iec61937-error-flag")
        found["nodes"].append(position)
        found["bursts"].append((position, header, payload))
        found["payload_bytes"] += payload
        expected = position + period
        search = len(data) if cut else at + (-(-payload // 4) * 4)
        position = expected


def shift(items, base):
    for item in items:
        item["offset"] += base
        item["end"] += base
        if "children" in item:
            shift(item["children"], base)


def manifest(data, extra_codec=None, base=0, carried=None):
    """The manifest of a file with a stream: the chunks and, for the codings that store samples one after another (and others with a fact chunk), the
    figures of the stream. carried is (codec, sample rate, channels) of a stream the PCM samples hold (a DTS stream, as on a DTS music CD), whose
    figures are the codec parser's and are stated by the script that built the file."""
    riff = read(data[base:])
    riff["_data"] = data[base:]
    result = {"length": len(data), "container": {"id": riff["magic"], "size": riff["size"], "end": riff["end"] + base}, "chunks": tree(riff["chunks"]), "stream": None}
    shift(result["chunks"], base)
    fmt = riff.get("fmt")
    chunk, wavl_bytes, silent = data_info(riff)
    if fmt is None or chunk is None or not fmt["channels"] or not fmt["rate"]:
        return result
    coding = fmt["coding"]
    routed = fmt["named"] or ROUTED.get(coding)
    if coding in (1, 0x92) and not riff["big"] and (coding == 0x92 or (fmt["bits"] == 16 and fmt["channels"] == 2)):
        start = base + chunk["offset"] + 8
        body = data[start:start + chunk["length"]]
        chain = iec_chain(body)
        if chain is not None:
            name, repetition, unit, codec = IEC_TYPES[chain[1]]
            walked = iec_walk(body, *chain)
            bursts = walked["bursts"]
            result["iec61937"] = {"first": start + chain[0], "data_type": chain[1], "name": name, "bursts": len(bursts), "pauses": walked["pauses"], "pause_runs": walked["pause_runs"],
                                  "listed": [start + o for o in walked["nodes"][:1024]], "findings": walked["findings"],
                                  "duration": len(bursts) * repetition / fmt["rate"], "link_rate": fmt["rate"]}
            if codec is not None:
                result["stream"] = {"routed": codec, "carried": True, "sample_rate": carried[1] if carried else 0, "channels": carried[2] if carried else 0}
            else:
                duration = len(bursts) * repetition / fmt["rate"]
                result["stream"] = {"codec": name, "sample_rate": 0, "channels": 0, "bits": None, "samples": 0, "duration": duration, "layout": [],
                                    "average_bitrate": walked["payload_bytes"] * 8 / duration / 1000 if duration > 0 else None}
            return result
    if carried is not None:
        result["stream"] = {"routed": carried[0], "carried": True, "sample_rate": carried[1], "channels": carried[2]}
        return result
    if routed:
        # The codec parser describes the audio (its samples include the padding of the last frame), so only what the fmt chunk states is expected.
        result["stream"] = {"routed": routed, "sample_rate": fmt["rate"], "channels": fmt["channels"]}
        return result
    pcm = None
    if coding in LINEAR:
        # The sample frame of a linear coding is the channels times the container's sample width, whatever block alignment is stated.
        # One whose alignment states a wider slot for each channel (24-bit samples in slots of 4 bytes) is the frame as the file states it, and its samples are not decoded.
        align = fmt["align"] if is_wide_slot(fmt) else fmt["channels"] * ((fmt["bits"] + 7) // 8) or fmt["align"]
        samples = (chunk["length"] + wavl_bytes) // align + silent
        bits = (fmt["valid"] if fmt["tag"] == 0xFFFE and fmt["valid"] and fmt["valid"] <= fmt["bits"] else fmt["bits"]) or None
        codec = CODECS[coding]
        pcm = pcm_decoding(riff, fmt, chunk, data, base, wavl_bytes, silent)
    else:
        samples = riff.get("fact", 0)
        bits = None
        codec = extra_codec
        pcm = block_decoding(riff, fmt, chunk, data, base, wavl_bytes, silent)
        if pcm and pcm.get("samples") and ("fact" not in riff or riff["fact"] == 0 or riff["fact"] > pcm["samples"]):
            # No count, a count of 0 (a placeholder) and a count past the blocks: the samples are what the blocks hold.
            samples = pcm["samples"]
    duration = samples / fmt["rate"]
    result["stream"] = {
        "codec": codec,
        "sample_rate": fmt["rate"],
        "channels": fmt["channels"],
        "bits": bits,
        "samples": samples,
        "duration": duration,
        "layout": layout(fmt),
        "average_bitrate": (chunk["length"] + wavl_bytes) * 8 / duration / 1000 if duration > 0 else (fmt["average"] * 8 / 1000 if fmt["average"] else None),
    }
    if pcm is not None:
        result["stream"]["pcm"] = pcm
    return result


def is_wide_slot(fmt):
    width = (fmt["bits"] + 7) // 8
    channels = fmt["channels"]
    return (fmt["coding"] in LINEAR and channels > 0 and width > 0 and fmt["align"] > 0 and fmt["align"] % channels == 0
            and fmt["align"] // channels in (2, 3, 4, 8) and fmt["align"] // channels > width)


def pcm_decoding(riff, fmt, chunk, data, base, wavl_bytes, silent):
    """What the decoder "pcm" outputs for the first data chunk (pcm_model.decode), or None where no session is started: samples spread over a wavl list, a
    container that is not a whole number of bytes per sample frame (the block alignment must be the channels times the sample width), a float of other than
    32 or 64 bits and a companded coding of other than 8."""
    coding = fmt["coding"]
    width = (fmt["bits"] + 7) // 8
    channels = fmt["channels"]
    if width < 1 or channels < 1 or is_wide_slot(fmt):
        return None
    pieces, first_list = wavl_pieces(riff)
    if first_list is None and silent:
        return None
    if first_list is not None and (any(p[0] is not first_list for p in pieces) or sum(p[2] for p in pieces if p[1] == "silence") != silent):
        return None
    if coding == 1:
        kind = "unsigned" if width == 1 else "signed"
    elif coding == 3 and fmt["bits"] in (32, 64):
        kind = "float"
    elif coding in (6, 7) and fmt["bits"] == 8:
        kind = "alaw" if coding == 6 else "mulaw"
    else:
        return None
    if first_list is not None:
        if kind in ("alaw", "mulaw") and silent:
            return None
        frame = width * channels
        body = b""
        for _, what, a, b in pieces:
            if what == "data":
                if b % frame:
                    return None
                body += data[base + a:base + a + b]
            else:
                body += (b"\x80" if kind == "unsigned" else b"\0") * (a * frame)
        return pcm_model.decode(kind, width, channels, riff["big"], body)
    start = base + chunk["offset"] + (24 if riff["magic"] == "Wave64" else 8)
    return pcm_model.decode(kind, width, channels, riff["big"], data[start:start + chunk["length"]])


def block_decoding(riff, fmt, chunk, data, base, wavl_bytes, silent):
    """What the decoders "adpcm" and "gsm610" output for the first data chunk (adpcm_model.decode), or None where no session is started: another coding, RIFX, samples
    spread over a wavl list, the extensible format, a width other than 4 bits for ADPCM, no extra fields or a block alignment that is not a whole number of the coding's groups."""
    tag, channels, align, bits = fmt["tag"], fmt["channels"], fmt["align"], fmt["bits"]
    extra = fmt.get("extra")
    if chunk.get("in_wavl") or wavl_bytes or silent or riff["big"]:
        return None
    # A session the decoder refuses with its reason: ADPCM or GSM 6.10 under the extensible format tag, and IMA ADPCM of a width other than 4 bits.
    if tag == 0xFFFE and fmt["coding"] in (2, 0x11, 0x31):
        return {"not_possible": "the coding is ADPCM or GSM 6.10 under the extensible format tag, whose blocks the decoders do not take"}
    if tag == 0x11 and bits != 4:
        return {"not_possible": f"the coding is IMA ADPCM of {bits} bits a sample, where the decoder takes 4"}
    if tag == 0x11 and (extra is None or len(extra) < 2):
        # IMA ADPCM's blocks are laid out by the block alignment alone, so a fmt chunk without wSamplesPerBlock still describes them.
        extra = b"\0\0"
    if extra is None or len(extra) < 2 or fmt["coding"] != tag:
        return None
    coefficients = ()
    if tag == 2 and bits == 4 and channels in (1, 2) and align >= 7 * channels and len(extra) >= 4:
        listed = struct.unpack_from("<H", extra, 2)[0]
        coefficients = [struct.unpack_from("<hh", extra, 4 + 4 * i) for i in range(min(listed, 256, (len(extra) - 4) // 4))]
        if not coefficients:
            return None
        kind = "ms"
    elif tag == 0x11 and bits == 4 and 1 <= channels <= 255 and align > 4 * channels and (align - 4 * channels) % (4 * channels) == 0:
        kind = "ima-wav"
    elif tag == 0x31 and channels == 1 and align == 65:
        kind = "gsm-wav49"
    else:
        return None
    start = base + chunk["offset"] + (24 if riff["magic"] == "Wave64" else 8)
    return adpcm_model.decode(kind, channels, align, data[start:start + chunk["length"]], coefficients)


def tree(chunks):
    items = []
    for chunk in chunks:
        item = {"id": chunk["id"], "offset": chunk["offset"], "end": chunk["end"], "size": chunk["size"], "length": chunk["length"]}
        if "children" in chunk:
            item["list_type"] = chunk["list_type"]
            item["children"] = tree(chunk["children"])
        items.append(item)
    return items


# Builders for the hand-built fixtures.

def chunk(cid, body, pad=True, size=None):
    """A chunk: the ID, the size (the body's unless given), the body and, if its size is odd, the pad byte."""
    cid = cid if isinstance(cid, bytes) else cid.encode("latin1")
    out = cid + struct.pack("<I", len(body) if size is None else size) + body
    if pad and len(body) % 2:
        out += b"\x00"
    return out


def riff(chunks, magic=b"RIFF", size=None, form=b"WAVE", big=False):
    body = form + b"".join(chunks)
    fmt = ">I" if big else "<I"
    return magic + struct.pack(fmt, len(body) if size is None else size) + body


def fmt_body(tag=1, channels=2, rate=44100, bits=16, align=None, average=None, extra=None):
    align = (channels * ((bits + 7) // 8)) if align is None else align
    average = rate * align if average is None else average
    body = struct.pack("<HHIIHH", tag, channels, rate, average, align, bits)
    if extra is not None:
        body += struct.pack("<H", len(extra)) + extra
    return body


def extensible(channels=2, rate=44100, bits=16, valid=None, mask=3, coding=1, container=None, align=None):
    guid = struct.pack("<I", coding) + BASE_GUID
    extra = struct.pack("<HI", bits if valid is None else valid, mask) + guid
    return fmt_body(0xFFFE, channels, rate, container or bits, align, None, extra)


def pcm(kind, rate, channels, count, bits, seed=0):
    """Deterministic samples as little-endian signed integers of ceil(bits / 8) bytes (unsigned for 8 bits), interleaved."""
    width = (bits + 7) // 8
    out = bytearray()
    amplitude = (1 << (bits - 1)) - 1
    state = 12345 + seed
    for i in range(count):
        for c in range(channels):
            if kind == "silent":
                v = 0
            elif kind == "noise":
                state = (state * 1103515245 + 12345) & 0x7FFFFFFF
                v = (state >> 8) % (2 * amplitude + 1) - amplitude
            else:
                v = round(0.4 * amplitude * math.sin(2 * math.pi * (220 * (c + 1)) * i / rate))
            if bits == 8:
                out.append((v >> 0) + 128 & 0xFF if kind != "silent" else 128)
            else:
                v = v << (width * 8 - bits)
                out += (v & ((1 << (8 * width)) - 1)).to_bytes(width, "little")
    return bytes(out)
