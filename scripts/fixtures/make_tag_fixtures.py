#!/usr/bin/env python3
"""Writes the byte-exact tag fixtures in tests/fixtures/tags.

Each fixture is a <name>.mp3 file plus a <name>.expected.json manifest that states what the
analyzer must report:

- "regions": the top-level regions in file order, tags and the untagged "Data" between them,
  with offset, length, version, confidence and selected field values. A field path is a
  sequence of node names separated by "/", relative to the tag node; "Name[i]" picks the i-th
  sibling with that name. A list value means "all nodes matching the last segment".
- "findings": the findings the analyzer must produce, as a code plus a string the message has
  to contain. "format.unrecognized" is left out because no format parser exists yet.

The script uses only the standard library and is deterministic, so CI reruns it and fails when
the committed files differ. The "Data" filler stands in for audio and never contains a tag
signature.
"""

import json
import pathlib
import struct
import sys
import zlib

OUT = pathlib.Path(__file__).resolve().parents[2] / "tests" / "fixtures" / "tags"

SIGNATURES = (b"TAG", b"ID3", b"3DI", b"APETAGEX", b"LYRICS")


# --- Helpers ----------------------------------------------------------------------------------


class Rng:
    """xorshift32, so the bytes do not depend on the Python version."""

    def __init__(self, seed):
        self.state = seed

    def next(self):
        x = self.state
        x ^= (x << 13) & 0xFFFFFFFF
        x ^= x >> 17
        x ^= (x << 5) & 0xFFFFFFFF
        self.state = x
        return x

    def bytes(self, count):
        return bytes(self.next() & 0xFF for _ in range(count))


def filler(length, seed=1):
    data = bytes(((i * 37) + seed * 11 + (i >> 8)) % 251 for i in range(length))
    for sig in SIGNATURES:
        assert sig not in data, sig
    return data


def syncsafe(value, width=4):
    assert 0 <= value < 1 << (7 * width)
    return bytes((value >> (7 * (width - 1 - i))) & 0x7F for i in range(width))


def unsynchronize(data):
    """ID3v2.4 section 6.1: insert $00 after every $FF that precedes $00 or %111xxxxx."""
    out = bytearray()
    for i, b in enumerate(data):
        out.append(b)
        if b == 0xFF and (i + 1 == len(data) or data[i + 1] == 0x00 or data[i + 1] >= 0xE0):
            out.append(0x00)
    return bytes(out)


LATIN1, UTF16, UTF16BE, UTF8 = 0, 1, 2, 3
ENCODING_NAMES = {LATIN1: "ISO-8859-1", UTF16: "UTF-16", UTF16BE: "UTF-16BE", UTF8: "UTF-8"}


def encode(encoding, text, big_endian_bom=False):
    if encoding == LATIN1:
        return text.encode("latin-1")
    if encoding == UTF16:
        if big_endian_bom:
            return b"\xfe\xff" + text.encode("utf-16-be")
        return b"\xff\xfe" + text.encode("utf-16-le")
    if encoding == UTF16BE:
        return text.encode("utf-16-be")
    return text.encode("utf-8")


def terminator(encoding):
    return b"\x00\x00" if encoding in (UTF16, UTF16BE) else b"\x00"


# --- ID3v2 ------------------------------------------------------------------------------------


def text_frame_data(encoding, values, big_endian_bom=False):
    parts = [encode(encoding, v, big_endian_bom) for v in values]
    return bytes([encoding]) + terminator(encoding).join(parts)


def txxx_data(encoding, description, value):
    return bytes([encoding]) + encode(encoding, description) + terminator(encoding) + encode(encoding, value)


def comm_data(encoding, language, description, text):
    return (
        bytes([encoding])
        + language.encode("latin-1")
        + encode(encoding, description)
        + terminator(encoding)
        + encode(encoding, text)
    )


def apic_data(encoding, mime, picture_type, description, picture):
    return (
        bytes([encoding])
        + mime.encode("latin-1")
        + b"\x00"
        + bytes([picture_type])
        + encode(encoding, description)
        + terminator(encoding)
        + picture
    )


def pic_data(encoding, image_format, picture_type, description, picture):
    return (
        bytes([encoding])
        + image_format.encode("latin-1")
        + bytes([picture_type])
        + encode(encoding, description)
        + terminator(encoding)
        + picture
    )


def wxxx_data(encoding, description, url):
    return bytes([encoding]) + encode(encoding, description) + terminator(encoding) + url.encode("latin-1")


def frame22(frame_id, data):
    assert len(frame_id) == 3
    return frame_id.encode("ascii") + len(data).to_bytes(3, "big") + data


def frame23(frame_id, data, flags=0):
    return frame_id.encode("ascii") + struct.pack(">IH", len(data), flags) + data


def frame24(frame_id, data, status=0, unsync=False, data_length_indicator=False, plain_size=False, data_length=None):
    """An ID3v2.4 frame. With unsync the data is unsynchronized and the flag set (section 4.1.2).

    data_length overrides the value of the data length indicator, which is otherwise len(data).
    """
    fmt = 0
    body = data
    if unsync:
        fmt |= 0x02
        body = unsynchronize(data)
    if data_length_indicator:
        fmt |= 0x01
        body = syncsafe(len(data) if data_length is None else data_length) + body
    size = len(body).to_bytes(4, "big") if plain_size else syncsafe(len(body))
    return frame_id.encode("ascii") + size + bytes([status, fmt]) + body


def id3v2(major, frames, flags=0, padding=0, extended_header=b"", footer=False, unsync=False, size_override=None):
    """Header (section 3.1), optional extended header, frames, padding and optional footer.

    For 2.2 and 2.3, unsynchronization applies to everything after the header.
    """
    body = extended_header + b"".join(frames) + b"\x00" * padding
    if extended_header:
        flags |= 0x40
    if unsync:
        flags |= 0x80
        if major in (2, 3):
            body = unsynchronize(body)
    if footer:
        flags |= 0x10
    size = len(body) if size_override is None else size_override
    header = b"ID3" + bytes([major, 0, flags]) + syncsafe(size)
    tag = header + body
    if footer:
        tag += b"3DI" + bytes([major, 0, flags]) + syncsafe(size)
    return tag


def ext_header23(padding_size, crc=None):
    flags = 0x8000 if crc is not None else 0
    size = 10 if crc is not None else 6
    data = struct.pack(">IHI", size, flags, padding_size)
    if crc is not None:
        data += struct.pack(">I", crc)
    return data


def ext_header24(update=False, crc=None, restrictions=None):
    flags = 0
    data = b""
    if update:
        flags |= 0x40
        data += b"\x00"
    if crc is not None:
        flags |= 0x20
        data += b"\x05" + syncsafe(crc, 5)
    if restrictions is not None:
        flags |= 0x10
        data += b"\x01" + bytes([restrictions])
    body = b"\x01" + bytes([flags]) + data
    return syncsafe(4 + len(body)) + body


# --- ID3v1 ------------------------------------------------------------------------------------


def pad(text, width, fill=b"\x00"):
    data = text.encode("latin-1")
    assert len(data) <= width
    return data + fill * (width - len(data))


def id3v1(title="", artist="", album="", year="", comment="", track=None, genre=255):
    if track is None:
        comment_bytes = pad(comment, 30)
    else:
        comment_bytes = pad(comment, 28) + b"\x00" + bytes([track])
    return b"TAG" + pad(title, 30) + pad(artist, 30) + pad(album, 30) + pad(year, 4) + comment_bytes + bytes([genre])


def enhanced_tag(title="", artist="", album="", speed=0, genre="", start="", end=""):
    data = (
        b"TAG+"
        + pad(title, 60)
        + pad(artist, 60)
        + pad(album, 60)
        + bytes([speed])
        + pad(genre, 30)
        + pad(start, 6)
        + pad(end, 6)
    )
    assert len(data) == 227
    return data


# --- APE --------------------------------------------------------------------------------------

APE_TEXT, APE_BINARY, APE_EXTERNAL = 0, 1, 2


def ape_item(key, value, item_type=APE_TEXT, read_only=False):
    if isinstance(value, str):
        value = value.encode("utf-8")
    elif isinstance(value, list):
        value = b"\x00".join(v.encode("utf-8") for v in value)
    flags = (item_type << 1) | (1 if read_only else 0)
    return struct.pack("<II", len(value), flags) + key.encode("ascii") + b"\x00" + value


def ape_tag(items, version=2000, header=True, footer=True, footer_overrides=None, header_overrides=None, item_bytes=None):
    """APE tag: optional header, items, optional footer (APEv2 specification, "APE Tag Header/Footer").

    The size covers the items and the footer if there is one, never the header. A tag without a
    footer is only valid at the start of a file, with a header.
    """
    body = b"".join(items) if item_bytes is None else item_bytes
    size = len(body) + (32 if footer else 0)
    count = len(items)
    has_header = header and version == 2000
    base_flags = ((1 << 31) if has_header else 0) | (0 if footer else (1 << 30))

    def block(is_header, overrides):
        fields = {
            "version": version,
            "size": size,
            "count": count,
            "flags": base_flags | ((1 << 29) if is_header else 0),
        }
        fields.update(overrides or {})
        return b"APETAGEX" + struct.pack("<IIII", fields["version"], fields["size"], fields["count"], fields["flags"]) + b"\x00" * 8

    tag = body
    if footer:
        tag += block(False, footer_overrides)
    if has_header:
        tag = block(True, header_overrides) + tag
    return tag


def raw_ape_item(key, value_bytes, flags=0):
    return struct.pack("<II", len(value_bytes), flags) + key.encode("ascii") + b"\x00" + value_bytes


# --- Lyrics3 ----------------------------------------------------------------------------------


def lyrics3v1(lyrics):
    return b"LYRICSBEGIN" + lyrics.encode("latin-1") + b"LYRICSEND"


def lyrics3v2(fields, size_override=None):
    body = b"LYRICSBEGIN"
    for field_id, value in fields:
        data = value.encode("latin-1")
        body += field_id.encode("ascii") + b"%05d" % len(data) + data
    size = len(body) if size_override is None else size_override
    return body + b"%06d" % size + b"LYRICS200"


# --- Fixture assembly -------------------------------------------------------------------------


class Fixture:
    def __init__(self, name, description):
        self.name = name
        self.description = description
        self.data = bytearray()
        self.regions = []
        self.findings = []
        # What the analyzer lists as stated, from the values written here, worked out by hand; None where the fixture is not about it.
        self.stated = None

    def add(self, data, region=None):
        if region is not None:
            region = dict(region)
            region["offset"] = len(self.data)
            region["length"] = len(data)
            self.regions.append(region)
        self.data += data
        return self

    def tag(self, name, version, data, confidence, fields=None):
        region = {"name": name}
        if version is not None:
            region["version"] = version
        region["confidence"] = confidence
        if fields:
            region["fields"] = fields
        return self.add(data, region)

    def audio(self, length=512, seed=1):
        return self.add(filler(length, seed), {"name": "Data"})

    def raw(self, data):
        return self.add(data)

    def finding(self, code, contains):
        self.findings.append({"code": code, "contains": contains})
        return self

    @property
    def size(self):
        return len(self.data)

    def write(self):
        (OUT / f"{self.name}.mp3").write_bytes(bytes(self.data))
        manifest = {
            "description": self.description,
            "length": len(self.data),
            "regions": self.regions,
            "findings": self.findings,
        }
        if self.stated is not None:
            manifest["statedLevels"] = self.stated
        text = json.dumps(manifest, indent=2, ensure_ascii=False) + "\n"
        (OUT / f"{self.name}.expected.json").write_text(text, encoding="utf-8", newline="\n")


def hex_offset(value):
    return f"0x{value:X}"


FIXTURES = []


def fixture(func):
    FIXTURES.append(func)
    return func


# Common tag contents, so several fixtures can stack the same tags.

def basic_id3v1():
    return id3v1("Song Title", "Artist Name", "Album Name", "2001", "A comment", track=7, genre=17)


BASIC_ID3V1_FIELDS = {
    "Title": "Song Title",
    "Artist": "Artist Name",
    "Album": "Album Name",
    "Year": "2001",
    "Comment": "A comment",
    "Track": "7",
    "Genre": "17 (Rock)",
}


def basic_ape():
    return ape_tag([ape_item("Title", "APE Title"), ape_item("Artist", "APE Artist")])


BASIC_APE_FIELDS = {"Items/Title/Value": "APE Title", "Items/Artist/Value": "APE Artist"}


def basic_lyrics3v2():
    return lyrics3v2([("IND", "100"), ("LYR", "First line\r\nSecond line")])


BASIC_LYRICS3V2_FIELDS = {"LYR/Data": "First line\r\nSecond line", "LYR/Data/Line": ["First line", "Second line"]}


def basic_id3v23():
    return id3v2(3, [frame23("TIT2", text_frame_data(LATIN1, ["ID3 Title"]))], padding=16)


BASIC_ID3V23_FIELDS = {"TIT2/Text": "ID3 Title"}


# Silent MPEG-1 Layer III frames (128 kbit/s, 44100 Hz, mono, side information and main data all zero), for the fixtures whose tags state figures of the audio: a
# stated figure is listed with an audio stream, which the filler bytes of audio() are not.
def mpeg_frames(f, count=4):
    return f.add((bytes.fromhex("fffb90c0") + bytes(413)) * count, {"name": "MPEG Audio"})


# --- ID3v1 fixtures ---------------------------------------------------------------------------


@fixture
def id3v1_basic():
    f = Fixture("id3v1-basic", "ID3v1.0 tag with every field filled, after untagged data.")
    f.audio()
    f.tag(
        "ID3v1",
        "1.0",
        id3v1("Title", "Artist", "Album", "1999", "Thirty character comment field", genre=13),
        "Medium",
        {"Title": "Title", "Comment": "Thirty character comment field", "Genre": "13 (Pop)"},
    )
    return f


@fixture
def id3v11_track():
    f = Fixture("id3v11-track", "ID3v1.1 tag: zero byte at comment offset 28, track number in the last comment byte.")
    f.audio()
    f.tag("ID3v1", "1.1", basic_id3v1(), "Medium", BASIC_ID3V1_FIELDS)
    return f


@fixture
def id3v1_enhanced():
    f = Fixture("id3v1-enhanced", "Enhanced TAG (TAG+, 227 bytes) directly before an ID3v1.1 tag; a separate region that only counts in front of ID3v1.")
    f.audio()
    f.tag(
        "Enhanced TAG",
        None,
        enhanced_tag("Extended title text", "Extended artist", "Extended album", 3, "Progressive Psytrance", "001:05", "004:30"),
        "Medium",
        {
            "Title": "Extended title text",
            "Speed": "3 (fast)",
            "Genre": "Progressive Psytrance",
            "Start Time": "001:05",
            "End Time": "004:30",
        },
    )
    f.tag("ID3v1", "1.1", basic_id3v1(), "Medium", BASIC_ID3V1_FIELDS)
    return f


@fixture
def id3v1_enhanced_tag_in_artist():
    f = Fixture(
        "id3v1-enhanced-tag-in-artist",
        "Enhanced TAG whose artist holds TAG exactly 128 bytes before the end of the Enhanced TAG, then an ID3v1 tag. "
        "At that anchor the Enhanced TAG and a forged ID3v1 tag inside its artist tie on confidence; the forged tag "
        "lies inside the Enhanced TAG, so the Enhanced TAG wins.",
    )
    f.audio()
    artist = "The Band Who Played Too Loud Again TAG Team"
    tag = enhanced_tag("Long title", artist, "Long album", 0, "Genre", "001:00", "003:30")
    assert tag[99:102] == b"TAG"
    f.tag("Enhanced TAG", None, tag, "Medium", {"Artist": artist})
    f.finding("tag.near-miss", "part of Enhanced TAG > Artist")
    f.tag("ID3v1", "1.1", basic_id3v1(), "Medium", BASIC_ID3V1_FIELDS)
    return f


@fixture
def enhanced_tag_without_id3v1():
    f = Fixture(
        "enhanced-tag-without-id3v1",
        "Enhanced TAG at the end of the file with no ID3v1 tag after it: kept, with a layout finding and lower confidence.",
    )
    f.audio(300)
    f.tag("Enhanced TAG", None, enhanced_tag("Alone"), "Low", {"Title": "Alone"})
    f.finding("layout.enhanced-tag-without-id3v1", "not directly followed by an ID3v1 tag")
    return f


@fixture
def id3v1_control_bytes():
    f = Fixture("id3v1-control-bytes", "TAG at EOF-128 followed by binary data: still an ID3v1 tag by position, but low confidence.")
    f.audio()
    data = b"TAG" + bytes(range(1, 126))
    f.tag("ID3v1", "1.0", data, "Low")
    f.finding("id3v1.not-text", "Title")
    f.finding("id3v1.year-not-numeric", "[\\]^")
    return f


@fixture
def id3v1_too_short():
    f = Fixture("id3v1-too-short", "A 100-byte file that starts with TAG: too short for ID3v1, nothing is detected.")
    f.add(b"TAG" + filler(97), {"name": "Data"})
    return f


@fixture
def empty_file():
    return Fixture("empty", "Zero-byte file.").finding("file.empty", "empty")


# --- ID3v2 fixtures ---------------------------------------------------------------------------


@fixture
def id3v22_basic():
    f = Fixture("id3v22-basic", "ID3v2.2 tag with three-character frame IDs, UTF-16 text and a PIC frame.")
    frames = [
        frame22("TT2", text_frame_data(LATIN1, ["v2.2 Title"])),
        frame22("TP1", text_frame_data(UTF16, ["Ärtist"])),
        frame22("COM", comm_data(LATIN1, "eng", "", "v2.2 comment")),
        frame22("PIC", pic_data(LATIN1, "PNG", 3, "cover", b"\x89PNG\r\n\x1a\nfake")),
    ]
    f.tag(
        "ID3v2",
        "2.2.0",
        id3v2(2, frames, padding=32),
        "High",
        {
            "TT2/Text": "v2.2 Title",
            "TP1/Encoding": "UTF-16",
            "TP1/Text": "Ärtist",
            "COM/Language": "eng",
            "COM/Text": "v2.2 comment",
            "PIC/Image Format": "PNG",
            "PIC/Picture Type": "3 (Cover (front))",
            "PIC/Picture Data": "12 bytes",
            "Padding": "32 bytes",
        },
    )
    f.audio()
    return f


@fixture
def id3v23_basic():
    f = Fixture("id3v23-basic", "ID3v2.3 tag with common frame types, both UTF-16 byte orders and padding.")
    frames = [
        frame23("TIT2", text_frame_data(LATIN1, ["Latin-1 Title"])),
        frame23("TPE1", text_frame_data(UTF16, ["Künstler"])),
        frame23("TALB", text_frame_data(UTF16, ["Big-endian Album"], big_endian_bom=True)),
        frame23("TRCK", text_frame_data(LATIN1, ["3/12"])),
        frame23("COMM", comm_data(UTF16, "deu", "Beschreibung", "Kommentar")),
        frame23("TXXX", txxx_data(LATIN1, "REPLAYGAIN_TRACK_GAIN", "-6.50 dB")),
        frame23("WXXX", wxxx_data(LATIN1, "Homepage", "https://example.com/")),
        frame23("WOAR", b"https://example.com/artist"),
        frame23("APIC", apic_data(LATIN1, "image/jpeg", 4, "back", b"\xff\xd8\xff\xe0JFIF\x00\xff\xd9")),
        frame23("UFID", b"http://example.com/id\x00ABC-123"),
        frame23("PRIV", b"com.example.private\x00\x01\x02\x03\x04"),
        frame23("POPM", b"rater@example.com\x00\xc4\x00\x00\x01\x00"),
        frame23("PCNT", b"\x00\x00\x00\x2a"),
    ]
    f.tag(
        "ID3v2",
        "2.3.0",
        id3v2(3, frames, padding=64),
        "High",
        {
            "Header/Size": f"{sum(len(x) for x in frames) + 64:,} bytes",
            "TIT2/Encoding": "ISO-8859-1",
            "TIT2/Text": "Latin-1 Title",
            "TPE1/Text": "Künstler",
            "TALB/Text": "Big-endian Album",
            "TRCK/Text": "3/12",
            "COMM/Language": "deu",
            "COMM/Description": "Beschreibung",
            "COMM/Text": "Kommentar",
            "TXXX/Description": "REPLAYGAIN_TRACK_GAIN",
            "TXXX/Text": "-6.50 dB",
            "WXXX/Description": "Homepage",
            "WXXX/URL": "https://example.com/",
            "WOAR/URL": "https://example.com/artist",
            "APIC/MIME Type": "image/jpeg",
            "APIC/Picture Type": "4 (Cover (back))",
            "APIC/Description": "back",
            "APIC/Picture Data": "11 bytes",
            "UFID/Owner": "http://example.com/id",
            "UFID/Identifier": "ABC-123",
            "PRIV/Owner": "com.example.private",
            "PRIV/Data": "4 bytes",
            "POPM/Email": "rater@example.com",
            "POPM/Rating": "196",
            "POPM/Counter": "256",
            "PCNT/Counter": "42",
            "Padding": "64 bytes",
        },
    )
    f.audio()
    return f


@fixture
def id3v23_unsync():
    f = Fixture(
        "id3v23-unsync",
        "ID3v2.3 tag with tag-level unsynchronization and an extended header with CRC; the APIC data contains $FF $E0 and $FF $00.",
    )
    picture = b"\xff\xd8\xff\xe0\x00\x10JFIF\xff\x00\xff"
    frames = [
        frame23("TIT2", text_frame_data(LATIN1, ["Unsynchronized"])),
        frame23("APIC", apic_data(LATIN1, "image/jpeg", 3, "", picture)),
        frame23("TPE1", text_frame_data(UTF16, ["ÿÿ Artist"])),
    ]
    # ID3v2.3 section 3.2: the CRC covers the frames only, before unsynchronization.
    crc = zlib.crc32(b"".join(frames))
    data = id3v2(3, frames, padding=8, extended_header=ext_header23(8, crc=crc), unsync=True)
    f.tag(
        "ID3v2",
        "2.3.0",
        data,
        "High",
        {
            "Header/Flags/IsUnsynchronized": "true",
            "Header/Flags/HasExtendedHeader": "true",
            "Extended Header/Padding Size": "8 bytes",
            "Extended Header/CRC": f"0x{crc:08X}",
            "Extended Header/CRC/Computed": f"0x{crc:08X}",
            "TIT2/Text": "Unsynchronized",
            "APIC/Picture Data": f"{len(picture)} bytes",
            "TPE1/Text": "ÿÿ Artist",
            "Padding": "8 bytes",
        },
    )
    f.audio()
    return f


@fixture
def id3v23_crc_mismatch():
    f = Fixture("id3v23-crc-mismatch", "ID3v2.3 tag whose extended header CRC does not match its frames: kept, with a finding.")
    frames = [frame23("TIT2", text_frame_data(LATIN1, ["Checked"]))]
    wrong = zlib.crc32(b"".join(frames)) ^ 0x1
    f.tag("ID3v2", "2.3.0", id3v2(3, frames, padding=4, extended_header=ext_header23(4, crc=wrong)), "Medium", {"Extended Header/CRC": f"0x{wrong:08X}", "TIT2/Text": "Checked"})
    f.audio()
    f.finding("id3v2.crc-mismatch", f"0x{wrong:X}")
    return f


@fixture
def id3v23_padding_size_mismatch():
    f = Fixture("id3v23-padding-size-mismatch", "ID3v2.3 tag whose extended header declares 16 bytes of padding; the tag has 4.")
    frames = [frame23("TIT2", text_frame_data(LATIN1, ["Padded"]))]
    f.tag("ID3v2", "2.3.0", id3v2(3, frames, padding=4, extended_header=ext_header23(16)), "Medium", {"Extended Header/Padding Size": "16 bytes", "TIT2/Text": "Padded"})
    f.audio()
    f.finding("id3v2.padding-size-mismatch", "declares 16 bytes of padding, but the tag has 4")
    return f


@fixture
def id3v23_text_after_terminator():
    f = Fixture(
        "id3v23-text-after-terminator",
        "ID3v2.3 TPE1 frame holding two artists separated by $00, as some taggers write them and as ID3v2.4 writes a list; "
        "ID3v2.3 section 4.2 says to ignore what follows the terminator, so the analyzer shows both strings and says so.",
    )
    frames = [frame23("TIT2", text_frame_data(LATIN1, ["Duet"])), frame23("TPE1", text_frame_data(LATIN1, ["First", "Second"]))]
    f.tag("ID3v2", "2.3.0", id3v2(3, frames, padding=8), "High", {"TPE1/Text": ["First", "Second"]})
    f.audio()
    f.finding("id3v2.text-after-terminator", "Frame TPE1 has 2 strings")
    return f


@fixture
def id3v23_text_empty_strings():
    f = Fixture(
        "id3v23-text-empty-strings",
        "ID3v2.3 TPE1 frame with an empty string between two artists: the empty string keeps its node but stays out of "
        "the frame's value and of the count the finding gives.",
    )
    frames = [frame23("TIT2", text_frame_data(LATIN1, ["Gap"])), frame23("TPE1", text_frame_data(LATIN1, ["First", "", "Second"]))]
    f.tag("ID3v2", "2.3.0", id3v2(3, frames, padding=8), "High", {"TPE1/Text": ["First", "", "Second"]})
    f.audio()
    f.finding("id3v2.text-after-terminator", "Frame TPE1 has 2 strings")
    return f


@fixture
def id3v24_frame_from_id3v23():
    f = Fixture(
        "id3v24-frame-from-id3v23",
        "ID3v2.4 tag with TYER and TDAT, frames ID3v2.3 defines and ID3v2.4 replaced with TDRC.",
    )
    frames = [frame24("TYER", text_frame_data(UTF8, ["2001"])), frame24("TDAT", text_frame_data(UTF8, ["0105"]))]
    f.tag("ID3v2", "2.4.0", id3v2(4, frames, padding=8), "High", {"TYER/Text": "2001", "TDAT/Text": "0105"})
    f.audio()
    f.finding("id3v2.frame-not-in-version", "Frame TYER is defined in ID3v2.3 (section 4.2.1), not in ID3v2.4")
    f.finding("id3v2.frame-not-in-version", "Frame TDAT is defined in ID3v2.3 (section 4.2.1), not in ID3v2.4, the version of this tag; ID3v2.4 replaced it with TDRC (ID3v2.4.0 changes section 4)")
    return f


@fixture
def id3v23_frame_from_id3v24():
    f = Fixture(
        "id3v23-frame-from-id3v24",
        "ID3v2.3 tag with TDRC and TSOA, frames only ID3v2.4 defines.",
    )
    frames = [frame23("TDRC", text_frame_data(LATIN1, ["2001-05"])), frame23("TSOA", text_frame_data(LATIN1, ["Album, The"]))]
    f.tag("ID3v2", "2.3.0", id3v2(3, frames, padding=8), "High", {"TDRC/Text": "2001-05", "TSOA/Text": "Album, The"})
    f.audio()
    f.finding("id3v2.frame-not-in-version", "Frame TDRC is defined in ID3v2.4 (frames section 4.2.5), not in ID3v2.3")
    f.finding("id3v2.frame-not-in-version", "Frame TSOA is defined in ID3v2.4 (frames section 4.2.5), not in ID3v2.3")
    return f


@fixture
def id3v23_frame_flags_unknown():
    f = Fixture("id3v23-frame-flags-unknown", "ID3v2.3 TIT2 frame with flag bits ID3v2.3 does not define (section 3.3.1: \"All unused flags must be cleared\").")
    frames = [frame23("TIT2", text_frame_data(LATIN1, ["Flagged"]), flags=0x1010)]
    f.tag("ID3v2", "2.3.0", id3v2(3, frames, padding=8), "Medium", {"TIT2/Text": "Flagged"})
    f.audio()
    f.finding("id3v2.frame-flags-unknown", "Frame TIT2")
    return f


@fixture
def id3v24_frame_flags_unknown():
    f = Fixture("id3v24-frame-flags-unknown", "ID3v2.4 TIT2 frame with flag bits ID3v2.4 does not define (section 4.1: \"All unused flags MUST be cleared\").")
    frames = [frame24("TIT2", text_frame_data(UTF8, ["Flagged"]), status=0x81)]
    f.tag("ID3v2", "2.4.0", id3v2(4, frames, padding=8), "Medium", {"TIT2/Text": "Flagged"})
    f.audio()
    f.finding("id3v2.frame-flags-unknown", "Frame TIT2")
    return f


@fixture
def id3v24_crc_mismatch():
    f = Fixture("id3v24-crc-mismatch", "ID3v2.4 tag whose extended header CRC does not match its frames and padding: kept, with a finding.")
    frames = [frame24("TIT2", text_frame_data(UTF8, ["Checked"]))]
    wrong = zlib.crc32(b"".join(frames)) ^ 0x80000000
    f.tag("ID3v2", "2.4.0", id3v2(4, frames, padding=4, extended_header=ext_header24(crc=wrong)), "Medium", {"Extended Header/CRC": f"0x{wrong:X}", "TIT2/Text": "Checked"})
    f.audio()
    f.finding("id3v2.crc-mismatch", f"0x{wrong:X}")
    return f


@fixture
def id3v24_basic():
    f = Fixture(
        "id3v24-basic",
        "ID3v2.4 tag with UTF-8 and UTF-16BE text, multiple values, a data length indicator, per-frame unsynchronization and an extended header.",
    )
    frames = [
        frame24("TIT2", text_frame_data(UTF8, ["Ünïcödé Title"])),
        frame24("TPE1", text_frame_data(UTF8, ["Artist One", "Artist Two"])),
        frame24("TALB", text_frame_data(UTF16BE, ["UTF-16BE Album"])),
        frame24("TDRC", text_frame_data(LATIN1, ["2024-05-01"])),
        frame24("TCON", text_frame_data(UTF16, ["Rock", "Pop"])),
        frame24("TXXX", txxx_data(UTF8, "MusicBrainz Album Id", "0f0e0d0c"), data_length_indicator=True),
        frame24("APIC", apic_data(UTF8, "image/png", 3, "Front", b"\x89PNG\xff\xe2\xff\x00end"), unsync=True, data_length_indicator=True),
        frame24("TCOP", text_frame_data(LATIN1, ["Read-only"]), status=0x10),
    ]
    restrictions = 0b01_0_10_1_01
    # ID3v2.4 section 3.2: the CRC covers everything after the extended header up to the end of
    # the tag size, padding included, as stored.
    crc = zlib.crc32(b"".join(frames) + b"\x00" * 20)
    ext = ext_header24(update=True, crc=crc, restrictions=restrictions)
    f.tag(
        "ID3v2",
        "2.4.0",
        id3v2(4, frames, padding=20, extended_header=ext),
        "High",
        {
            "Extended Header/Flags/IsUpdate": "true",
            "Extended Header/Flags/HasCrc": "true",
            "Extended Header/Flags/HasRestrictions": "true",
            "Extended Header/CRC": f"0x{crc:X}",
            "Extended Header/CRC/Computed": f"0x{crc:X}",
            "Extended Header/Restrictions/Tag Size": "No more than 64 frames and 128 KB",
            "Extended Header/Restrictions/Text Encoding": "No restrictions",
            "Extended Header/Restrictions/Text Size": "No more than 128 characters",
            "Extended Header/Restrictions/Image Encoding": "PNG or JPEG only",
            "Extended Header/Restrictions/Image Size": "256x256 pixels or less",
            "TIT2/Encoding": "UTF-8",
            "TIT2/Text": "Ünïcödé Title",
            "TPE1/Text": ["Artist One", "Artist Two"],
            "TALB/Encoding": "UTF-16BE",
            "TALB/Text": "UTF-16BE Album",
            "TDRC/Text": "2024-05-01",
            "TCON/Text": ["Rock", "Pop"],
            "TXXX/Header/Flags/HasDataLengthIndicator": "true",
            "TXXX/Header/Data Length": f"{len(txxx_data(UTF8, 'MusicBrainz Album Id', '0f0e0d0c')):,} bytes",
            "TXXX/Description": "MusicBrainz Album Id",
            "TXXX/Text": "0f0e0d0c",
            "APIC/Header/Flags/IsUnsynchronized": "true",
            "APIC/Description": "Front",
            "APIC/Picture Data": "11 bytes",
            "TCOP/Header/Flags/IsReadOnly": "true",
            "Padding": "20 bytes",
        },
    )
    f.audio()
    return f


@fixture
def id3v24_footer_appended():
    f = Fixture("id3v24-footer-appended", "ID3v2.4 tag with a footer appended after the audio and before ID3v1, found through its 3DI footer.")
    f.audio()
    tag = id3v2(4, [frame24("TIT2", text_frame_data(UTF8, ["Appended"]))], footer=True)
    f.tag("ID3v2", "2.4.0", tag, "High", {"Header/Flags/HasFooter": "true", "TIT2/Text": "Appended", "Footer/Identifier": "3DI"})
    f.tag("ID3v1", "1.1", basic_id3v1(), "Medium", BASIC_ID3V1_FIELDS)
    return f


def appended_id3v24(title, **kwargs):
    return id3v2(4, [frame24("TIT2", text_frame_data(UTF8, [title]))], footer=True, **kwargs)


@fixture
def id3v24_footer_at_eof():
    f = Fixture("id3v24-footer-at-eof", "ID3v2.4 tag with a footer as the very last bytes of the file.")
    f.audio()
    f.tag("ID3v2", "2.4.0", appended_id3v24("At EOF"), "High", {"TIT2/Text": "At EOF"})
    return f


@fixture
def id3v24_footer_before_ape():
    f = Fixture("id3v24-footer-before-ape", "Appended ID3v2.4 tag with a footer, followed by APEv2 and ID3v1.")
    f.audio()
    f.tag("ID3v2", "2.4.0", appended_id3v24("Before APE"), "High", {"TIT2/Text": "Before APE"})
    f.tag("APE", "2.0", basic_ape(), "High", BASIC_APE_FIELDS)
    f.tag("ID3v1", "1.1", basic_id3v1(), "Medium", BASIC_ID3V1_FIELDS)
    return f


@fixture
def id3v24_footer_leading_and_trailing():
    f = Fixture("id3v24-footer-leading-and-trailing", "ID3v2.4 tags with footers at both the start and the end of the file.")
    f.tag("ID3v2", "2.4.0", appended_id3v24("Start"), "High", {"TIT2/Text": "Start", "Footer/Identifier": "3DI"})
    f.audio()
    f.tag("ID3v2", "2.4.0", appended_id3v24("End"), "High", {"TIT2/Text": "End"})
    return f


@fixture
def id3v24_footer_whole_file():
    f = Fixture(
        "id3v24-footer-whole-file",
        "A file that is one ID3v2.4 tag with a footer. The trailing walk finds the same tag through its footer, "
        "which is neither a second tag nor a near miss.",
    )
    f.tag("ID3v2", "2.4.0", appended_id3v24("Whole File"), "High", {"TIT2/Text": "Whole File"})
    f.finding("layout.tags-only", "")
    return f


@fixture
def id3v24_footer_tag_collision():
    f = Fixture(
        "id3v24-footer-tag-collision",
        "Appended ID3v2.4 tag with a footer whose TXXX value puts TAG exactly at EOF-128. The tag validates by header "
        "and footer, so it owns the bytes and the ID3v1 signature is a near miss.",
    )
    f.audio()
    tag = id3v2(4, [frame24("TXXX", txxx_data(LATIN1, "note", "x" * 50 + "TAG" + "y" * 115))], footer=True)
    assert tag[-128:-125] == b"TAG"
    f.tag("ID3v2", "2.4.0", tag, "High", {"TXXX/Description": "note"})
    f.finding("tag.near-miss", hex_offset(f.size - 128))
    return f


@fixture
def id3v24_footer_mismatch():
    f = Fixture("id3v24-footer-mismatch", "3DI footer at the end whose size does not lead to a matching ID3 header: rejected.")
    tag = appended_id3v24("Mismatch")
    f.add(filler(300) + tag[:-4] + syncsafe(3), {"name": "Data"})
    f.finding("tag.rejected", "does not match a header")
    return f


@fixture
def id3v24_padding_with_footer():
    f = Fixture("id3v24-padding-with-footer", "Appended ID3v2.4 tag with both padding and a footer, which section 3.3 forbids.")
    f.audio()
    f.tag("ID3v2", "2.4.0", appended_id3v24("Padded", padding=16), "Medium", {"TIT2/Text": "Padded", "Padding": "16 bytes"})
    f.finding("id3v2.padding-with-footer", "footer")
    return f


@fixture
def id3v24_appended_without_footer():
    f = Fixture(
        "id3v24-appended-without-footer",
        "ID3v2.4 tag appended at the end without a footer. Section 3.4 makes the footer the only way to find a tag "
        "from the end, so it stays part of the data.",
    )
    f.add(filler(300) + id3v2(4, [frame24("TIT2", text_frame_data(UTF8, ["No Footer"]))]), {"name": "Data"})
    return f


def seek_tag(title, offset, extra_seek=None):
    """ID3v2.4 tag with a SEEK frame: "Minimum offset to next tag $xx xx xx xx" (frames 4.29)."""
    frames = [frame24("TIT2", text_frame_data(UTF8, [title])), frame24("SEEK", struct.pack(">I", offset))]
    if extra_seek is not None:
        frames.append(frame24("SEEK", struct.pack(">I", extra_seek)))
    return id3v2(4, frames)


def plain_id3v24(title):
    return id3v2(4, [frame24("TIT2", text_frame_data(UTF8, [title]))])


@fixture
def id3v24_extended_header_flag_bytes():
    f = Fixture("id3v24-extended-header-flag-bytes", "ID3v2.4 extended header with 2 flag bytes; section 3.2 defines \"Number of flag bytes $01\".")
    frames = [frame24("TIT2", text_frame_data(UTF8, ["Flags"]))]
    f.tag("ID3v2", "2.4.0", id3v2(4, frames, padding=8, extended_header=syncsafe(7) + b"\x02\x00\x00"), "Medium",
          {"Extended Header/Flag Bytes": "2 bytes", "TIT2/Text": "Flags"})
    f.finding("id3v2.extended-header-invalid", "2 flag bytes")
    f.audio()
    return f


@fixture
def id3v24_extended_header_crc_length():
    f = Fixture("id3v24-extended-header-crc-length", "ID3v2.4 extended header whose CRC data is 4 bytes; section 3.2 defines 5, so the CRC is not verified.")
    frames = [frame24("TIT2", text_frame_data(UTF8, ["CRC"]))]
    f.tag("ID3v2", "2.4.0", id3v2(4, frames, padding=8, extended_header=syncsafe(11) + b"\x01\x20\x04\x01\x02\x03\x04"), "Medium",
          {"Extended Header/CRC": "4 bytes", "TIT2/Text": "CRC"})
    f.finding("id3v2.extended-header-invalid", "crc data is 4 bytes; ID3v2.4 defines 5")
    f.audio()
    return f


@fixture
def id3v24_extended_header_size_and_flags():
    f = Fixture(
        "id3v24-extended-header-size-and-flags",
        "ID3v2.4 extended header that declares 16 bytes, of which its flags take 6, followed by zeros, and sets the "
        "undefined flags 0x8F, which section 3.2 requires to be unset. The frames follow at the declared size.",
    )
    frames = [frame24("TIT2", text_frame_data(UTF8, ["Size"]))]
    f.tag("ID3v2", "2.4.0", id3v2(4, frames, padding=8, extended_header=syncsafe(16) + b"\x01\x8f" + bytes(10)), "Medium",
          {"Extended Header/Flags": "0x8F", "TIT2/Text": "Size"})
    f.finding("id3v2.extended-header-invalid", "undefined flags (0x8F)")
    f.finding("id3v2.extended-header-invalid", "declares 16 bytes, but its flags and their data take 6")
    f.audio()
    return f


@fixture
def id3v24_compressed_without_data_length():
    f = Fixture(
        "id3v24-compressed-without-data-length",
        "ID3v2.4 TIT2 frame compressed with zlib without a data length indicator, which section 4.1.2 requires with "
        "compression. It is decompressed anyway, as mutagen does.",
    )
    compressed = zlib.compress(text_frame_data(UTF8, ["Packed"]))
    frame = b"TIT2" + syncsafe(len(compressed)) + b"\x00\x08" + compressed
    f.tag("ID3v2", "2.4.0", id3v2(4, [frame, frame24("TPE1", text_frame_data(UTF8, ["Artist"]))], padding=8), "Medium",
          {"TIT2/Compressed Data": f"{len(compressed)} bytes", "TIT2/Text": "Packed", "TPE1/Text": "Artist"})
    f.finding("id3v2.frame-compressed", "Frame TIT2")
    f.finding("id3v2.compressed-without-data-length", "Frame TIT2")
    f.audio()
    return f


@fixture
def id3v24_no_frames():
    f = Fixture("id3v24-no-frames", "ID3v2.4 tag of 64 padding bytes and no frame; section 4: \"A tag MUST contain at least one frame.\"")
    f.tag("ID3v2", "2.4.0", id3v2(4, [], padding=64), "Medium")
    f.finding("id3v2.no-frames", "no frame")
    f.audio()
    return f


@fixture
def id3v23_duplicate_frames():
    f = Fixture(
        "id3v23-duplicate-frames",
        "ID3v2.3 tag with two TIT2 frames and two APIC frames of picture type 1, each allowed only once (sections 4.2 "
        "and 4.15), next to two TXXX and two COMM frames with different descriptions, which may repeat.",
    )
    icon = bytes(range(16))
    frames = [
        frame23("TIT2", text_frame_data(LATIN1, ["One"])),
        frame23("TXXX", txxx_data(LATIN1, "A", "1")),
        frame23("TXXX", txxx_data(LATIN1, "B", "2")),
        frame23("COMM", comm_data(LATIN1, "eng", "A", "First")),
        frame23("COMM", comm_data(LATIN1, "eng", "B", "Second")),
        frame23("APIC", apic_data(LATIN1, "image/png", 1, "Icon", icon)),
        frame23("APIC", apic_data(LATIN1, "image/png", 1, "Another icon", icon)),
        frame23("TIT2", text_frame_data(LATIN1, ["Two"])),
    ]
    f.tag("ID3v2", "2.3.0", id3v2(3, frames, padding=8), "Medium", {"TIT2/Text": "One"})
    f.finding("id3v2.frame-duplicate", "2 TIT2 frames")
    f.finding("id3v2.frame-duplicate", "2 APIC picture type 1 (32x32 pixels file icon (PNG only)) frames")
    f.audio()
    return f


@fixture
def id3v23_utf16_second_string_without_bom():
    f = Fixture(
        "id3v23-utf16-second-string-without-bom",
        "ID3v2.3 COMM frame in UTF-16 whose description has a BOM and whose text has none; section 3.3 requires one on "
        "every Unicode string. The description's byte order is used.",
    )
    data = b"\x01eng" + encode(UTF16, "Description") + terminator(UTF16) + "Text".encode("utf-16-le")
    frames = [frame23("TIT2", text_frame_data(LATIN1, ["BOM"])), frame23("COMM", data)]
    f.tag("ID3v2", "2.3.0", id3v2(3, frames, padding=8), "Medium", {"COMM/Description": "Description", "COMM/Text": "Text"})
    f.finding("id3v2.utf16-without-bom", "after one with it")
    f.audio()
    return f


@fixture
def id3v23_utf8_text():
    f = Fixture(
        "id3v23-utf8-text",
        "ID3v2.3 TIT2 frame in UTF-8 (encoding $03), which only ID3v2.4 defines; taggers write it anyway. The text is "
        "decoded as UTF-8.",
    )
    frames = [frame23("TIT2", text_frame_data(UTF8, ["Björk – Jóga"])), frame23("TPE1", text_frame_data(LATIN1, ["Künstler"]))]
    f.tag("ID3v2", "2.3.0", id3v2(3, frames, padding=8), "Medium", {"TIT2/Text": "Björk – Jóga", "TPE1/Text": "Künstler"})
    f.finding("id3v2.encoding-not-allowed", "UTF-8, which ID3v2.3 does not define")
    f.audio()
    return f


@fixture
def id3v23_utf16be_text():
    f = Fixture(
        "id3v23-utf16be-text",
        "ID3v2.3 TIT2 frame in UTF-16BE without a BOM (encoding $02), which only ID3v2.4 defines. The text is decoded "
        "as UTF-16BE.",
    )
    frames = [frame23("TIT2", text_frame_data(UTF16BE, ["Björk"])), frame23("TPE1", text_frame_data(UTF16, ["Jóga"]))]
    f.tag("ID3v2", "2.3.0", id3v2(3, frames, padding=8), "Medium", {"TIT2/Text": "Björk", "TPE1/Text": "Jóga"})
    f.finding("id3v2.encoding-not-allowed", "UTF-16BE, which ID3v2.3 does not define")
    f.audio()
    return f


@fixture
def id3v24_undefined_encoding():
    f = Fixture(
        "id3v24-undefined-encoding",
        "ID3v2.4 TIT2 frame whose encoding byte is $04, which no version defines (ID3v2.4 main structure, section 4). "
        "The text is shown as ISO-8859-1.",
    )
    frames = [frame24("TIT2", b"\x04" + "Café".encode("latin-1")), frame24("TPE1", text_frame_data(UTF8, ["Jóga"]))]
    f.tag("ID3v2", "2.4.0", id3v2(4, frames, padding=8), "Medium", {"TIT2/Text": "Café", "TPE1/Text": "Jóga"})
    f.finding("id3v2.encoding-invalid", "undefined text encoding 4")
    f.audio()
    return f


@fixture
def id3v24_seek_to_appended():
    f = Fixture(
        "id3v24-seek-to-appended",
        "Prepended ID3v2.4 tag whose SEEK frame points at an appended tag with a footer (ID3v2.4 section 5, case 2): "
        "the appended tag is found from the end and satisfies the SEEK frame.",
    )
    f.tag("ID3v2", "2.4.0", seek_tag("Lead", 512), "High", {"TIT2/Text": "Lead", "SEEK/Minimum Offset": "512"})
    f.audio(512)
    f.tag("ID3v2", "2.4.0", appended_id3v24("Appended"), "High", {"TIT2/Text": "Appended"})
    return f


@fixture
def id3v24_seek_embedded():
    f = Fixture(
        "id3v24-seek-embedded",
        "ID3v2.4 tag whose SEEK frame points exactly at a tag in the middle of the stream; the data around it is split.",
    )
    f.tag("ID3v2", "2.4.0", seek_tag("Lead", 300), "High", {"SEEK/Minimum Offset": "300"})
    f.audio(300, 2)
    f.tag("ID3v2", "2.4.0", plain_id3v24("Middle"), "High", {"TIT2/Text": "Middle"})
    f.audio(200, 3)
    return f


@fixture
def id3v24_seek_guided():
    f = Fixture(
        "id3v24-seek-guided",
        "ID3v2.4 SEEK frame giving a minimum offset 50 bytes short of the next tag; the tag is found by searching from there.",
    )
    f.tag("ID3v2", "2.4.0", seek_tag("Lead", 250), "High", {"SEEK/Minimum Offset": "250"})
    f.audio(300, 2)
    f.tag("ID3v2", "2.4.0", plain_id3v24("Middle"), "High", {"TIT2/Text": "Middle"})
    f.audio(200, 3)
    return f


@fixture
def id3v24_seek_chain():
    f = Fixture("id3v24-seek-chain", "Three ID3v2.4 tags linked by SEEK frames, each followed by data.")
    f.tag("ID3v2", "2.4.0", seek_tag("First", 200), "High", {"TIT2/Text": "First"})
    f.audio(200, 2)
    f.tag("ID3v2", "2.4.0", seek_tag("Second", 150), "High", {"TIT2/Text": "Second"})
    f.audio(150, 3)
    f.tag("ID3v2", "2.4.0", plain_id3v24("Third"), "High", {"TIT2/Text": "Third"})
    f.audio(100, 4)
    return f


@fixture
def id3v24_seek_missing():
    f = Fixture("id3v24-seek-missing", "ID3v2.4 SEEK frame pointing into data where no tag follows.")
    f.tag("ID3v2", "2.4.0", seek_tag("Lead", 100), "High", {"SEEK/Minimum Offset": "100"})
    f.audio(500)
    f.finding("tag.next-missing", "none was found")
    return f


@fixture
def id3v24_seek_beyond_eof():
    f = Fixture("id3v24-seek-beyond-eof", "ID3v2.4 SEEK frame pointing past the end of the file.")
    f.tag("ID3v2", "2.4.0", seek_tag("Lead", 100000), "High", {"SEEK/Minimum Offset": "100000"})
    f.audio(500)
    f.finding("tag.next-beyond-file", "beyond the end of the file")
    return f


@fixture
def id3v24_seek_too_early():
    f = Fixture(
        "id3v24-seek-too-early",
        "ID3v2.4 SEEK frame whose minimum offset lies past the appended tag that actually follows.",
    )
    f.tag("ID3v2", "2.4.0", seek_tag("Lead", 310), "High", {"SEEK/Minimum Offset": "310"})
    f.audio(300)
    f.tag("ID3v2", "2.4.0", appended_id3v24("Appended"), "High", {"TIT2/Text": "Appended"})
    f.finding("tag.next-too-early", "but the next one starts at")
    return f


@fixture
def id3v24_seek_duplicate():
    f = Fixture("id3v24-seek-duplicate", "ID3v2.4 tag with two SEEK frames; only one is allowed, the first is used.")
    f.tag("ID3v2", "2.4.0", seek_tag("Lead", 300, extra_seek=10), "Medium", {"SEEK[0]/Minimum Offset": "300"})
    f.audio(300)
    f.tag("ID3v2", "2.4.0", appended_id3v24("Appended"), "High", {"TIT2/Text": "Appended"})
    f.finding("id3v2.seek-duplicate", "more than one SEEK")
    return f


@fixture
def id3v24_itunes_plain_sizes():
    f = Fixture(
        "id3v24-itunes-plain-sizes",
        "ID3v2.4 tag whose frame sizes are all plain integers, as old iTunes versions wrote them, with no byte that "
        "rules out syncsafe: TIT2's 300 bytes are $00 00 01 2C. Only the plain reading leads from TIT2 to TPE1 and on to "
        "the padding; read as syncsafe, TIT2 would end after 172 bytes, inside its text.",
    )
    title = "t" * 299
    frames = [
        frame24("TIT2", text_frame_data(LATIN1, [title]), plain_size=True),
        frame24("TPE1", text_frame_data(LATIN1, ["Artist"]), plain_size=True),
    ]
    f.tag("ID3v2", "2.4.0", id3v2(4, frames, padding=20), "Medium", {"TIT2/Text": title, "TPE1/Text": "Artist"})
    f.finding("id3v2.frame-size-not-syncsafe", "TIT2")
    f.audio()
    return f


@fixture
def id3v23_extended_flag_without_header():
    f = Fixture(
        "id3v23-extended-flag-without-header",
        "ID3v2.3 tag that sets the extended header flag but starts with a frame, as some taggers wrote it; mutagen "
        "reads it without an extended header, and so does the analyzer, with a finding.",
    )
    frames = [frame23("TIT2", text_frame_data(LATIN1, ["Title"])), frame23("TPE1", text_frame_data(LATIN1, ["Artist"]))]
    f.tag("ID3v2", "2.3.0", id3v2(3, frames, flags=0x40, padding=16), "Medium", {"TIT2/Text": "Title", "TPE1/Text": "Artist"})
    f.finding("id3v2.extended-header-missing", "follows it directly")
    f.audio()
    return f


@fixture
def id3v2_size_beyond_file():
    f = Fixture(
        "id3v2-size-beyond-file",
        "ID3v2.3 tag whose header declares 5,000,000 bytes in a much shorter file, followed by data, an APEv2 tag and "
        "ID3v1. The size cannot say where the tag ends, so it ends where its frames stop, and the tags at the end keep "
        "their bytes.",
    )
    frames = [frame23("TIT2", text_frame_data(LATIN1, ["Title"]))]
    f.tag("ID3v2", "2.3.0", id3v2(3, frames, size_override=5_000_000), "Low", {"TIT2/Text": "Title"})
    f.finding("id3v2.truncated", "declares 5000000 bytes")
    f.finding("id3v2.ends-before-size", "taken to end there")
    f.audio()
    f.tag("APE", "2.0", basic_ape(), "High", BASIC_APE_FIELDS)
    f.tag("ID3v1", "1.1", basic_id3v1(), "Medium", BASIC_ID3V1_FIELDS)
    return f


@fixture
def id3v24_plain_frame_sizes():
    f = Fixture(
        "id3v24-plain-frame-sizes",
        "ID3v2.4 tag whose frame size is written as a plain 32-bit integer (an old iTunes bug); the byte $80 cannot be syncsafe.",
    )
    long_text = "x" * 200
    frames = [
        frame24("TIT2", text_frame_data(LATIN1, [long_text]), plain_size=True),
        frame24("TPE1", text_frame_data(LATIN1, ["After"])),
    ]
    f.tag("ID3v2", "2.4.0", id3v2(4, frames), "Medium", {"TIT2/Text": long_text, "TPE1/Text": "After"})
    f.finding("id3v2.frame-size-not-syncsafe", "TIT2")
    f.audio()
    return f


@fixture
def id3v24_syncsafe_looks_plain():
    f = Fixture(
        "id3v24-syncsafe-looks-plain",
        "Valid ID3v2.4 tag with a TIT2 of 130 bytes (syncsafe $00 00 01 02, 258 as a plain integer). Read as plain, TIT2 "
        "jumps into the data of the PRIV frame behind it, where a TPE1 header and zero bytes make a chain that also ends "
        "exactly at the end of the tag. The syncsafe reading is consistent, so it is the one used.",
    )
    title = "t" * 129
    fake = frame24("TPE1", text_frame_data(LATIN1, ["Fake"]))
    priv = b"owner\x00" + b"\x01" * 112 + fake + b"\x00" * 20
    frames = [frame24("TIT2", text_frame_data(LATIN1, [title])), frame24("PRIV", priv)]
    tag = id3v2(4, frames)
    assert tag[10 + 10 + 130 + 10 + 118 : 10 + 10 + 130 + 10 + 122] == b"TPE1"
    f.tag("ID3v2", "2.4.0", tag, "High", {"TIT2/Text": title})
    f.audio()
    return f


@fixture
def id3v24_plain_sizes_extended_header():
    f = Fixture(
        "id3v24-plain-sizes-extended-header",
        "ID3v2.4 tag with an extended header whose frame sizes are plain integers: TIT2's 300 bytes are $00 00 01 2C. "
        "The frames start after the extended header, and only the plain reading leads from TIT2 to TPE1 and the padding.",
    )
    title = "t" * 299
    frames = [
        frame24("TIT2", text_frame_data(LATIN1, [title]), plain_size=True),
        frame24("TPE1", text_frame_data(LATIN1, ["Artist"]), plain_size=True),
    ]
    tag = id3v2(4, frames, padding=12, extended_header=ext_header24())
    f.tag("ID3v2", "2.4.0", tag, "Medium", {"TIT2/Text": title, "TPE1/Text": "Artist"})
    f.finding("id3v2.frame-size-not-syncsafe", "TIT2")
    f.audio()
    return f


@fixture
def id3v24_plain_sizes_experimental_frame():
    f = Fixture(
        "id3v24-plain-sizes-experimental-frame",
        "ID3v2.4 tag whose frame sizes are plain integers and whose first frame has the experimental ID XTST (ID3v2.4 "
        "section 4) and 300 bytes, $00 00 01 2C. An ID the analyzer does not know is still a frame, so the plain reading "
        "leads from XTST to TIT2 and the padding.",
    )
    frames = [
        frame24("XTST", b"\x05" * 300, plain_size=True),
        frame24("TIT2", text_frame_data(LATIN1, ["Title"]), plain_size=True),
    ]
    f.tag("ID3v2", "2.4.0", id3v2(4, frames, padding=16), "Medium", {"TIT2/Text": "Title"})
    f.finding("id3v2.frame-size-not-syncsafe", "XTST")
    f.audio()
    return f


@fixture
def id3v24_plain_sizes_truncated():
    f = Fixture(
        "id3v24-plain-sizes-truncated",
        "ID3v2.4 tag whose frame sizes are plain integers, cut by the end of the file: the header declares the whole tag, "
        "and the file ends 50 bytes into TIT2's 300. The syncsafe reading of TIT2 (172 bytes) would end inside the file "
        "and lead to bytes that are no frame header; the plain one runs past the end, as the cut tag does. The plain "
        "reading is used.",
    )
    title = "t" * 299
    frames = [
        frame24("TPE1", text_frame_data(LATIN1, ["Artist"]), plain_size=True),
        frame24("TIT2", text_frame_data(LATIN1, [title]), plain_size=True),
    ]
    tag = id3v2(4, frames)
    f.tag("ID3v2", "2.4.0", tag[: len(tag) - 50], "Low", {"TPE1/Text": "Artist"})
    f.finding("id3v2.truncated", "declares")
    f.finding("id3v2.frame-size-not-syncsafe", "TIT2")
    f.finding("id3v2.frame-too-large", "Frame TIT2")
    f.finding("layout.tags-only", "")
    return f


@fixture
def id3v2_two_leading():
    f = Fixture("id3v2-two-leading", "Two ID3v2 tags back to back at the start of the file.")
    f.tag("ID3v2", "2.3.0", basic_id3v23(), "High", BASIC_ID3V23_FIELDS)
    f.tag("ID3v2", "2.4.0", id3v2(4, [frame24("TIT2", text_frame_data(UTF8, ["Second"]))]), "High", {"TIT2/Text": "Second"})
    f.audio()
    return f


@fixture
def id3v2_bad_frame():
    f = Fixture(
        "id3v2-bad-frame",
        "ID3v2.3 tag where garbage follows the first frame: the tag keeps its declared size, the rest is reported as unparsed.",
    )
    frames = [frame23("TIT2", text_frame_data(LATIN1, ["Good"])), b"t!t2" + b"\x01\x02\x03\x04\x05\x06\x07\x08"]
    f.tag("ID3v2", "2.3.0", id3v2(3, frames), "Medium", {"TIT2/Text": "Good", "Unparsed": "12 bytes"})
    f.finding("id3v2.frame-id-invalid", "t!t2")
    f.audio()
    return f


@fixture
def id3v2_padding_garbage():
    f = Fixture("id3v2-padding-garbage", "ID3v2.3 tag whose padding contains non-zero bytes.")
    tag = bytearray(id3v2(3, [frame23("TIT2", text_frame_data(LATIN1, ["Padded"]))], padding=40))
    tag[-5] = 0x41
    f.tag("ID3v2", "2.3.0", bytes(tag), "Medium", {"TIT2/Text": "Padded", "Padding": "40 bytes"})
    f.finding("id3v2.padding-not-zero", "Padding")
    f.audio()
    return f


@fixture
def id3v2_truncated():
    f = Fixture("id3v2-truncated", "ID3v2.3 header that declares more bytes than the file has; the tag is clipped at EOF.")
    tag = id3v2(3, [frame23("TIT2", text_frame_data(LATIN1, ["Cut"]))], size_override=5000)
    f.tag("ID3v2", "2.3.0", tag, "Low", {"TIT2/Text": "Cut", "Header/Size": "5,000 bytes"})
    f.finding("id3v2.truncated", "5000")
    f.finding("layout.tags-only", "")
    return f


@fixture
def id3v2_invalid_header():
    f = Fixture("id3v2-invalid-header", "ID3 at offset 0 with a size byte of $80: not syncsafe, so no tag; the bytes stay data.")
    f.add(b"ID3\x03\x00\x00\x00\x00\x80\x10" + filler(500), {"name": "Data"})
    f.finding("tag.rejected", "size")
    return f


@fixture
def id3v2_unknown_flags():
    f = Fixture("id3v2-unknown-flags", "ID3v2.3 header with an undefined flag bit set: still a tag, reported with a finding.")
    tag = bytearray(basic_id3v23())
    tag[5] = 0x01
    f.tag("ID3v2", "2.3.0", bytes(tag), "Medium", BASIC_ID3V23_FIELDS)
    f.audio(300)
    f.finding("id3v2.header-flags-unknown", "$01")
    return f


@fixture
def id3v2_truncated_padding():
    f = Fixture(
        "id3v2-truncated-padding",
        "ID3v2.3 tag whose header declares 100,000 bytes in a much shorter file: one frame and 64 bytes of zero "
        "padding, then data. The size cannot say where the tag ends, so it ends where its zero padding stops, and the "
        "data after it is not swallowed as padding.",
    )
    frames = [frame23("TIT2", text_frame_data(LATIN1, ["Title"]))]
    f.tag("ID3v2", "2.3.0", id3v2(3, frames, padding=64, size_override=100_000), "Low", {"TIT2/Text": "Title", "Padding": "64 bytes"})
    f.finding("id3v2.truncated", "declares 100000 bytes")
    f.finding("id3v2.ends-before-size", f"frames and zero padding of the ID3v2 tag stop at {hex_offset(f.size)}")
    f.audio()
    return f


@fixture
def id3v24_data_length_mismatch():
    f = Fixture(
        "id3v24-data-length-mismatch",
        "ID3v2.4 frames whose data length indicator (section 4.1.2 p) disagrees with their data: an unsynchronized TIT2 "
        "and a PRIV frame that both claim 99 bytes. The sizes shown are the measured ones.",
    )
    text = text_frame_data(LATIN1, ["A\xff\xe0B"])
    private = b"com.example\x00\x01\xff\xe0\x02"
    frames = [
        frame24("TIT2", text, unsync=True, data_length_indicator=True, data_length=99),
        frame24("PRIV", private, data_length_indicator=True, data_length=99),
    ]
    f.tag("ID3v2", "2.4.0", id3v2(4, frames, padding=8), "Medium",
          {"TIT2/Header/Data Length": "99 bytes", "TIT2/Text": "A\xff\xe0B", "PRIV/Header/Data Length": "99 bytes", "PRIV/Data": "4 bytes"})
    f.finding("id3v2.data-length-mismatch", f"Frame TIT2 at 0xA has a data length indicator of 99 bytes, but its data is {len(text)} bytes")
    f.finding("id3v2.data-length-mismatch", f"data length indicator of 99 bytes, but its data is {len(private)} bytes")
    f.audio()
    return f


@fixture
def id3v24_text_invalid_utf8():
    f = Fixture(
        "id3v24-text-invalid-utf8",
        "ID3v2.4 TIT2 frame in UTF-8 holding the bytes $FF $FE, which UTF-8 does not allow. Readers show them as "
        "U+FFFD, and so does the report, with a finding.",
    )
    frames = [frame24("TIT2", b"\x03ab\xff\xfecd"), frame24("TPE1", text_frame_data(UTF8, ["Artist"]))]
    f.tag("ID3v2", "2.4.0", id3v2(4, frames, padding=8), "Medium", {"TIT2/Text": "ab��cd", "TPE1/Text": "Artist"})
    f.finding("id3v2.text-invalid", "Frame TIT2 has text that is not valid UTF-8")
    f.audio()
    return f


@fixture
def id3v23_text_invalid_utf16():
    f = Fixture(
        "id3v23-text-invalid-utf16",
        "ID3v2.3 TIT2 frame in UTF-16 with an unpaired surrogate ($D800), which UCS-2 and UTF-16 do not allow. It is "
        "shown as U+FFFD, with a finding.",
    )
    frames = [frame23("TIT2", b"\x01\xff\xfeA\x00\x00\xd8B\x00"), frame23("TPE1", text_frame_data(LATIN1, ["Artist"]))]
    f.tag("ID3v2", "2.3.0", id3v2(3, frames, padding=8), "Medium", {"TIT2/Text": "A�B", "TPE1/Text": "Artist"})
    f.finding("id3v2.text-invalid", "Frame TIT2 has text that is not valid UTF-16")
    f.audio()
    return f


@fixture
def id3v24_unsync_flag_mismatch():
    f = Fixture(
        "id3v24-unsync-flag-mismatch",
        "ID3v2.4 tag with the unsynchronization flag in its header, where TIT2 is unsynchronized but TPE1 is not; "
        "section 6.1 says the header flag MUST NOT be set then. TPE1 is still read as unsynchronized.",
    )
    frames = [frame24("TIT2", text_frame_data(LATIN1, ["A\xff\xe0B"]), unsync=True), frame24("TPE1", text_frame_data(LATIN1, ["Plain"]))]
    f.tag("ID3v2", "2.4.0", id3v2(4, frames, padding=8, unsync=True), "Medium",
          {"Header/Flags/IsUnsynchronized": "true", "TIT2/Text": "A\xff\xe0B", "TPE1/Text": "Plain"})
    f.finding("id3v2.unsync-flag-mismatch", f"frame TPE1 at {hex_offset(10 + len(frames[0]))} is not")
    f.audio()
    return f


@fixture
def id3v23_false_sync():
    f = Fixture(
        "id3v23-false-sync",
        "ID3v2.3 tag with the unsynchronization flag whose TIT2 still holds $FF $E0, a false synchronization that "
        "unsynchronization removes (section 5).",
    )
    frames = [frame23("TIT2", text_frame_data(LATIN1, ["A\xff\xe0B"])), frame23("TPE1", text_frame_data(LATIN1, ["Artist"]))]
    f.tag("ID3v2", "2.3.0", id3v2(3, frames, flags=0x80, padding=8), "Medium", {"TIT2/Text": "A\xff\xe0B", "TPE1/Text": "Artist"})
    f.finding("id3v2.false-sync", "The tag is marked as unsynchronized, but holds a false synchronization at 0x16")
    f.audio()
    return f


@fixture
def id3v24_false_sync():
    f = Fixture(
        "id3v24-false-sync",
        "ID3v2.4 TIT2 frame with the unsynchronization flag whose data still holds $FF $FB, a false synchronization "
        "(section 6.1: \"A completely unsynchronised tag has no false synchonisations in it\").",
    )
    data = text_frame_data(LATIN1, ["A\xff\xfbB"])
    frames = [b"TIT2" + syncsafe(len(data)) + b"\x00\x02" + data, frame24("TPE1", text_frame_data(LATIN1, ["Artist"]))]
    f.tag("ID3v2", "2.4.0", id3v2(4, frames, padding=8), "Medium", {"TIT2/Header/Flags/IsUnsynchronized": "true", "TIT2/Text": "A\xff\xfbB"})
    f.finding("id3v2.false-sync", "Frame TIT2 is unsynchronized, but holds a false synchronization at 0x16")
    f.audio()
    return f


@fixture
def id3v24_text_cut():
    # A frame is decoded up to 1 MiB (the analyzer's memory bound). The text starts 5 bytes in, so
    # the limit falls inside the "é" placed there.
    limit = 1 << 20
    text = "x" * (limit - 6) + "é" + "y" * 15
    data = comm_data(UTF8, "eng", "", text)
    assert data[limit - 1 : limit + 1] == "é".encode("utf-8")
    f = Fixture(
        "id3v24-text-cut",
        "ID3v2.4 USLT frame whose UTF-8 text runs past the 1 MiB the analyzer decodes of one frame. The text is shown "
        "up to there, without the character the limit cuts, its node spans the whole text, and an info finding gives "
        "both lengths.",
    )
    frames = [frame24("TIT2", text_frame_data(UTF8, ["Lyrics"])), frame24("USLT", data)]
    f.tag("ID3v2", "2.4.0", id3v2(4, frames, padding=8), "High", {"TIT2/Text": "Lyrics", "USLT/Language": "eng"})
    f.finding("id3v2.frame-text-cut", f"Frame USLT holds {len(text.encode('utf-8'))} bytes of text; the first {limit - 5} are decoded")
    f.audio()
    return f


@fixture
def id3v23_extended_header_undefined_flags():
    f = Fixture(
        "id3v23-extended-header-undefined-flags",
        "ID3v2.3 extended header of 10 bytes with the undefined flag $4000 and without the CRC flag; section 3.2 defines "
        "only the CRC flag, and only a CRC makes the header 10 bytes. The 4 unexplained bytes get their own node.",
    )
    ext = struct.pack(">IHII", 10, 0x4000, 8, 0)
    frames = [frame23("TIT2", text_frame_data(LATIN1, ["Title"]))]
    f.tag("ID3v2", "2.3.0", id3v2(3, frames, padding=8, extended_header=ext), "Medium",
          {"Extended Header/Flags": "0x4000", "Extended Header/Flags/HasCrc": "false", "Extended Header/Data": "4 bytes", "TIT2/Text": "Title"})
    f.finding("id3v2.extended-header-invalid", "undefined flags (0x4000)")
    f.finding("id3v2.extended-header-invalid", "its CRC flag is clear")
    f.audio()
    return f


@fixture
def id3v22_utf16_without_bom():
    f = Fixture(
        "id3v22-utf16-without-bom",
        "ID3v2.2 TT2 frame in UCS-2 without a byte order mark. ID3v2.2 does not ask for one (unlike 2.3 and 2.4), so "
        "the assumed byte order is an info finding, not a violation.",
    )
    frames = [frame22("TT2", b"\x01" + "Hi".encode("utf-16-le")), frame22("TP1", text_frame_data(LATIN1, ["Artist"]))]
    f.tag("ID3v2", "2.2.0", id3v2(2, frames, padding=8), "High", {"TT2/Text": "Hi", "TP1/Text": "Artist"})
    f.finding("id3v2.utf16-byte-order-assumed", "Frame TT2 has UCS-2 text without a byte order mark")
    f.audio()
    return f


def png_header(width, height):
    """PNG signature and IHDR chunk (PNG section 11.2.2), enough to give the picture size."""
    ihdr = struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0)
    return b"\x89PNG\r\n\x1a\n" + struct.pack(">I", len(ihdr)) + b"IHDR" + ihdr + struct.pack(">I", zlib.crc32(b"IHDR" + ihdr))


def jpeg_header(width, height):
    """SOI, a JFIF APP0 segment and a baseline SOF0 frame header (ITU-T T.81 B.2.2), then EOI."""
    app0 = b"JFIF\x00\x01\x01\x00\x00\x01\x00\x01\x00\x00"
    sof0 = struct.pack(">BHHB", 8, height, width, 1) + b"\x01\x11\x00"
    return b"\xff\xd8" + b"\xff\xe0" + struct.pack(">H", len(app0) + 2) + app0 + b"\xff\xc0" + struct.pack(">H", len(sof0) + 2) + sof0 + b"\xff\xd9"


@fixture
def id3v24_restrictions_violated():
    f = Fixture(
        "id3v24-restrictions-violated",
        "ID3v2.4 extended header with restrictions $3E: ISO-8859-1 or UTF-8 only, strings of at most 30 characters, "
        "PNG or JPEG images of at most 64x64 pixels (section 3.2). The tag breaks each: a UTF-16 title of 40 "
        "characters, a GIF picture and a 100x80 PNG.",
    )
    title = "t" * 40
    frames = [
        frame24("TIT2", text_frame_data(UTF16, [title])),
        frame24("APIC", apic_data(LATIN1, "image/gif", 3, "gif", b"GIF89a" + bytes(10))),
        frame24("APIC", apic_data(LATIN1, "image/png", 4, "png", png_header(100, 80))),
    ]
    ext = ext_header24(restrictions=0b00_1_11_1_10)
    f.tag("ID3v2", "2.4.0", id3v2(4, frames, padding=8, extended_header=ext), "Medium",
          {"Extended Header/Restrictions": "0x3E", "TIT2/Text": title, "APIC[1]/Picture Type": "4 (Cover (back))"})
    at = [10 + len(ext) + sum(len(x) for x in frames[:i]) for i in range(len(frames))]
    f.finding("id3v2.restriction-violated", f"text to ISO-8859-1 and UTF-8, but frame TIT2 at {hex_offset(at[0])} uses UTF-16")
    f.finding("id3v2.restriction-violated", f"strings to 30 characters, but frame TIT2 at {hex_offset(at[0])} holds one of 40")
    f.finding("id3v2.restriction-violated", f"images to PNG and JPEG, but frame APIC at {hex_offset(at[1])} holds image/gif")
    f.finding("id3v2.restriction-violated", f"images to 64x64 pixels or less, but frame APIC at {hex_offset(at[2])} holds one of 100x80")
    f.audio()
    return f


@fixture
def id3v24_restrictions_tag_size():
    f = Fixture(
        "id3v24-restrictions-tag-size",
        "ID3v2.4 extended header with restrictions $C1: at most 32 frames and 4 KB, images of at most 256x256 pixels. "
        "The tag holds 33 TXXX frames, is larger than 4 KB, and holds a 300x200 JPEG.",
    )
    frames = [frame24("TXXX", txxx_data(LATIN1, f"key{i:02}", "v" * 120)) for i in range(33)]
    frames.append(frame24("APIC", apic_data(LATIN1, "image/jpeg", 3, "", jpeg_header(300, 200))))
    ext = ext_header24(restrictions=0b11_0_00_0_01)
    data = id3v2(4, frames, padding=8, extended_header=ext)
    f.tag("ID3v2", "2.4.0", data, "Medium", {"Extended Header/Restrictions/Tag Size": "No more than 32 frames and 4 KB"})
    f.finding("id3v2.restriction-violated", "the tag to 32 frames and 4 KB, but it holds 34 frames")
    f.finding("id3v2.restriction-violated", f"the tag to 32 frames and 4 KB, but it is {len(data)} bytes long")
    f.finding("id3v2.restriction-violated", "images to 256x256 pixels or less, but frame APIC")
    f.audio()
    return f


@fixture
def id3v24_seek_to_tag_with_warnings():
    f = Fixture(
        "id3v24-seek-to-tag-with-warnings",
        "ID3v2.4 SEEK frame pointing at a tag that sets an undefined frame flag. The guided search accepts only a fully "
        "validated tag (architecture.md, tag detection rule 1), so the tag stays data and the SEEK frame finds nothing.",
    )
    f.tag("ID3v2", "2.4.0", seek_tag("Lead", 300), "High", {"SEEK/Minimum Offset": "300"})
    flagged = id3v2(4, [frame24("TIT2", text_frame_data(UTF8, ["Flagged"]), status=0x80)])
    f.add(filler(300, 2) + flagged + filler(200, 3), {"name": "Data"})
    f.finding("tag.next-missing", "none was found")
    return f


@fixture
def id3v23_compressed_frame():
    f = Fixture(
        "id3v23-compressed-frame",
        "ID3v2.3 TSSE frame compressed with zlib (section 3.3.1 i), with its decompressed size. It is decompressed, so "
        "its text and encoder claim are reported; its fields point at the compressed bytes.",
    )
    raw = text_frame_data(LATIN1, ["LAME 3.100"])
    compressed = struct.pack(">I", len(raw)) + zlib.compress(raw)
    frames = [frame23("TIT2", text_frame_data(LATIN1, ["Title"])), frame23("TSSE", compressed, flags=0x0080)]
    f.tag("ID3v2", "2.3.0", id3v2(3, frames, padding=8), "High",
          {"TSSE/Header/Decompressed Size": f"{len(raw):,} bytes", "TSSE/Compressed Data": f"{len(compressed) - 4} bytes", "TSSE/Text": "LAME 3.100"})
    f.finding("id3v2.frame-compressed", "Frame TSSE is zlib-compressed; its content is shown decompressed")
    f.audio()
    return f


def compressed24(frame_id, data, data_length=None, payload=None):
    """An ID3v2.4 frame compressed with zlib, with a data length indicator (section 4.1.2 k and p)."""
    body = zlib.compress(data) if payload is None else payload
    size = len(data) if data_length is None else data_length
    return frame_id.encode("ascii") + syncsafe(4 + len(body)) + b"\x00\x09" + syncsafe(size) + body


@fixture
def id3v24_compressed_frame():
    f = Fixture(
        "id3v24-compressed-frame",
        "ID3v2.4 COMM frame compressed with zlib with a data length indicator; it is shown decompressed.",
    )
    frames = [frame24("TIT2", text_frame_data(UTF8, ["Title"])), compressed24("COMM", comm_data(UTF8, "eng", "Note", "Packed comment " * 8))]
    f.tag("ID3v2", "2.4.0", id3v2(4, frames, padding=8), "High",
          {"COMM/Language": "eng", "COMM/Description": "Note", "COMM/Text": "Packed comment " * 8})
    f.finding("id3v2.frame-compressed", "Frame COMM is zlib-compressed")
    f.audio()
    return f


@fixture
def id3v24_decompressed_size_mismatch():
    f = Fixture(
        "id3v24-decompressed-size-mismatch",
        "ID3v2.4 TIT2 frame compressed with zlib whose data length indicator says 50 bytes; it decompresses to 8.",
    )
    data = text_frame_data(UTF8, ["Packed"])
    frames = [compressed24("TIT2", data, data_length=50), frame24("TPE1", text_frame_data(UTF8, ["Artist"]))]
    f.tag("ID3v2", "2.4.0", id3v2(4, frames, padding=8), "Medium", {"TIT2/Text": "Packed", "TPE1/Text": "Artist"})
    f.finding("id3v2.frame-compressed", "Frame TIT2 is zlib-compressed")
    f.finding("id3v2.decompressed-size-mismatch", f"declares 50 bytes in its data length indicator, but decompresses to {len(data)}")
    f.audio()
    return f


@fixture
def id3v23_decompression_failed():
    f = Fixture(
        "id3v23-decompression-failed",
        "ID3v2.3 TIT2 frame marked as compressed whose data is not zlib, and a TPE1 frame whose zlib stream is cut "
        "short. Neither is decoded.",
    )
    text = text_frame_data(LATIN1, ["Artist " * 20])
    frames = [
        frame23("TIT2", struct.pack(">I", 6) + b"not zlib data", flags=0x0080),
        frame23("TPE1", struct.pack(">I", len(text)) + zlib.compress(text)[:-6], flags=0x0080),
    ]
    f.tag("ID3v2", "2.3.0", id3v2(3, frames, padding=8), "Medium", {"TIT2/Compressed Data": "13 bytes"})
    f.finding("id3v2.frame-decompression-failed", "Frame TIT2 at 0xA is marked as zlib-compressed")
    f.finding("id3v2.frame-decompression-failed", "Frame TPE1")
    f.audio()
    return f


@fixture
def id3v23_compressed_beyond_limit():
    f = Fixture(
        "id3v23-compressed-beyond-limit",
        "ID3v2.3 PRIV frame whose 2 KB of zlib data inflate to 2 MiB of zeros. Decompression stops past the 1 MiB the "
        "analyzer decodes of one frame, so the frame cannot exhaust memory; its content is not decoded.",
    )
    size = 2 << 20
    payload = zlib.compress(b"\x00" * size, 9)
    frames = [frame23("TIT2", text_frame_data(LATIN1, ["Title"])), frame23("PRIV", struct.pack(">I", size) + payload, flags=0x0080)]
    f.tag("ID3v2", "2.3.0", id3v2(3, frames, padding=8), "High", {"PRIV/Header/Decompressed Size": f"{size:,} bytes"})
    f.finding("id3v2.frame-compressed", "decompresses to more than the decode limit")
    f.audio()
    return f


@fixture
def id3v23_duplicate_descriptions():
    f = Fixture(
        "id3v23-duplicate-descriptions",
        "ID3v2.3 frames that may repeat, but not with the same description, language and description, owner, email or "
        "contents (section 4): two of each TXXX, WXXX, COMM, USLT, APIC, UFID, POPM and PRIV.",
    )
    frames = []
    for i in (1, 2):
        frames += [
            frame23("TXXX", txxx_data(LATIN1, "key", f"value {i}")),
            frame23("WXXX", wxxx_data(LATIN1, "site", f"https://example.com/{i}")),
            frame23("COMM", comm_data(LATIN1, "eng", "", f"Comment {i}")),
            frame23("USLT", comm_data(UTF16, "eng", "lyrics", f"Line {i}")),
            frame23("APIC", apic_data(LATIN1, "image/png", 3 + i, "cover", bytes([i]) * 8)),
            frame23("UFID", f"http://example.com/id\x00ID-{i}".encode("latin-1")),
            frame23("POPM", b"rater@example.com\x00" + bytes([i * 50]) + struct.pack(">I", i)),
            frame23("PRIV", b"com.example\x00same"),
        ]
    f.tag("ID3v2", "2.3.0", id3v2(3, frames, padding=8), "Medium", {"TXXX[0]/Text": "value 1", "TXXX[1]/Text": "value 2"})
    f.finding("id3v2.frame-duplicate", "2 TXXX frames with the same description, \"key\"")
    f.finding("id3v2.frame-duplicate", "2 WXXX frames with the same description, \"site\"")
    f.finding("id3v2.frame-duplicate", "2 COMM frames with the same language and description, eng, \"\"")
    f.finding("id3v2.frame-duplicate", "2 USLT frames with the same language and description, eng, \"lyrics\"")
    f.finding("id3v2.frame-duplicate", "2 APIC frames with the same description, \"cover\"")
    f.finding("id3v2.frame-duplicate", "2 UFID frames with the same owner, \"http://example.com/id\"")
    f.finding("id3v2.frame-duplicate", "2 POPM frames with the same email, \"rater@example.com\"")
    f.finding("id3v2.frame-duplicate", "2 PRIV frames with the same contents")
    f.audio()
    return f


@fixture
def id3v24_utf16_byte_order_mixed():
    f = Fixture(
        "id3v24-utf16-byte-order-mixed",
        "ID3v2.4 TXXX frame in UTF-16 whose description is little-endian and whose value is big-endian; section 4 says "
        "\"All strings in the same frame SHALL have the same byteorder.\"",
    )
    data = b"\x01" + encode(UTF16, "key") + terminator(UTF16) + encode(UTF16, "value", big_endian_bom=True)
    frames = [frame24("TXXX", data), frame24("TIT2", text_frame_data(UTF8, ["Title"]))]
    f.tag("ID3v2", "2.4.0", id3v2(4, frames, padding=8), "Medium", {"TXXX/Description": "key", "TXXX/Text": "value"})
    f.finding("id3v2.utf16-byte-order-mixed", "Frame TXXX has UTF-16 strings in both byte orders")
    f.audio()
    return f


# --- APE fixtures -----------------------------------------------------------------------------


@fixture
def ape_v2_full():
    f = Fixture("ape-v2-full", "APEv2 tag with header, text, multi-value, binary, external and read-only items, before ID3v1.")
    items = [
        ape_item("Title", "Ünïcödé APE Title"),
        ape_item("Artist", ["First Artist", "Second Artist"]),
        ape_item("Cover Art (Front)", b"front.jpg\x00\xff\xd8\xff\xe0data", APE_BINARY),
        ape_item("Related", "https://example.com/related", APE_EXTERNAL),
        ape_item("Year", "2010", read_only=True),
    ]
    f.audio()
    f.tag(
        "APE",
        "2.0",
        ape_tag(items),
        "High",
        {
            "Header/Version": "2000",
            "Header/Item Count": "5",
            "Header/Flags/IsHeader": "true",
            "Footer/Flags/HasHeader": "true",
            "Footer/Flags/IsHeader": "false",
            "Items/Title/Value": "Ünïcödé APE Title",
            "Items/Artist/Value": ["First Artist", "Second Artist"],
            "Items/Cover Art (Front)/Flags/Item Type": "Binary",
            "Items/Cover Art (Front)/Value": "18 bytes",
            "Items/Related/Flags/Item Type": "External",
            "Items/Related/Value": "https://example.com/related",
            "Items/Year/Flags/IsReadOnly": "true",
        },
    )
    f.tag("ID3v1", "1.1", basic_id3v1(), "Medium", BASIC_ID3V1_FIELDS)
    f.finding("ape.items-unsorted", "Related")
    return f


@fixture
def ape_v1():
    f = Fixture("ape-v1", "APEv1 tag: footer only, version 1000, at the very end of the file.")
    f.audio()
    tag = ape_tag([ape_item("Title", "Version One"), ape_item("Track", "5")], version=1000)
    f.tag("APE", "1.0", tag, "High", {"Footer/Version": "1000", "Items/Title/Value": "Version One", "Items/Track/Value": "5"})
    f.finding("ape.items-unsorted", "Track")
    return f


@fixture
def ape_v1_flags():
    f = Fixture(
        "ape-v1-flags",
        "APEv1 tag whose footer and item set flags. APEv1 defines none: they are reported and ignored, so the item stays text.",
    )
    f.audio()
    items = [raw_ape_item("Title", b"Flagged", flags=0x00000003)]
    tag = ape_tag(items, version=1000, item_bytes=b"".join(items), footer_overrides={"flags": 0x80000000})
    f.tag("APE", "1.0", tag, "Medium", {"Items/Title/Value": "Flagged", "Items/Title/Flags/Item Type": "Text", "Items/Title/Flags/IsReadOnly": "false"})
    f.finding("ape.v1-flags", "footer sets flags 0x80000000")
    f.finding("ape.v1-flags", "Item \"Title\" sets flags 0x00000003")
    return f


@fixture
def ape_v1_not_ascii():
    f = Fixture(
        "ape-v1-not-ascii",
        "APEv1 values that are not ASCII: one in ISO-8859-1 (as Windows writers produced), one in UTF-8. Both are read and reported.",
    )
    f.audio()
    items = [raw_ape_item("Title", "Café".encode("latin-1")), raw_ape_item("Artist", "Ünïcödé".encode("utf-8"))]
    f.tag("APE", "1.0", ape_tag(items, version=1000), "Medium", {"Items/Title/Value": "Café", "Items/Artist/Value": "Ünïcödé"})
    f.finding("ape.v1-not-ascii", "ISO-8859-1")
    f.finding("ape.v1-not-ascii", "UTF-8")
    return f


@fixture
def ape_v1_zero_byte():
    f = Fixture("ape-v1-zero-byte", "APEv1 value with a $00 byte: APEv1 has no value lists, so it stays one value, with a finding.")
    f.audio()
    items = [raw_ape_item("Title", b"One\x00Two")]
    f.tag("APE", "1.0", ape_tag(items, version=1000), "Medium", {"Items/Title/Value": ["One\x00Two"]})
    f.finding("ape.v1-zero-byte", "$00")
    return f


@fixture
def ape_v2_undefined_flags():
    f = Fixture("ape-v2-undefined-flags", "APEv2 tag whose header, footer and one item set undefined flag bits: kept, with findings.")
    f.audio()
    items = [raw_ape_item("Title", b"Odd Flags", flags=0x00000010)]
    tag = ape_tag(items, item_bytes=b"".join(items), header_overrides={"flags": 0xA0000020}, footer_overrides={"flags": 0x80000020})
    f.tag("APE", "2.0", tag, "Medium", {"Items/Title/Value": "Odd Flags"})
    f.finding("ape.flags-unknown", "header sets undefined flag bits 0x00000020")
    f.finding("ape.flags-unknown", "footer sets undefined flag bits 0x00000020")
    f.finding("ape.item-flags-unknown", "0x00000010")
    return f


@fixture
def ape_leading():
    f = Fixture("ape-leading", "APEv2 tag with header and footer at the start of the file, found through its header.")
    f.tag("APE", "2.0", basic_ape(), "High", dict(BASIC_APE_FIELDS, **{"Header/Flags/IsHeader": "true", "Footer/Flags/IsHeader": "false"}))
    f.audio()
    f.tag("ID3v1", "1.1", basic_id3v1(), "Medium", BASIC_ID3V1_FIELDS)
    f.finding("ape.at-start", "strongly unrecommended")
    return f


@fixture
def ape_leading_header_only():
    f = Fixture(
        "ape-leading-header-only",
        "APEv2 tag at the start of the file with a header and no footer; its size covers only the items.",
    )
    tag = ape_tag([ape_item("Title", "Header Only"), ape_item("Album", "Start")], footer=False)
    f.tag("APE", "2.0", tag, "High", {"Items/Title/Value": "Header Only", "Header/Flags/HasFooter": "false", "Header/Tag Size": f"{len(tag) - 32:,} bytes"})
    f.audio()
    f.finding("ape.items-unsorted", "Album")
    f.finding("ape.at-start", "strongly unrecommended")
    return f


@fixture
def ape_leading_after_id3v2():
    f = Fixture("ape-leading-after-id3v2", "ID3v2.3 tag, then an APEv2 tag with a header, at the start of the file.")
    f.tag("ID3v2", "2.3.0", basic_id3v23(), "High", BASIC_ID3V23_FIELDS)
    f.tag("APE", "2.0", basic_ape(), "High", BASIC_APE_FIELDS)
    f.audio()
    f.finding("ape.at-start", "strongly unrecommended")
    return f


@fixture
def ape_leading_whole_file():
    f = Fixture(
        "ape-leading-whole-file",
        "A file that is one APEv2 tag with header and footer: found through its header, and found again through its footer "
        "without being reported twice.",
    )
    f.tag("APE", "2.0", basic_ape(), "High", BASIC_APE_FIELDS)
    f.finding("layout.tags-only", "")
    f.finding("ape.at-start", "strongly unrecommended")
    return f


@fixture
def ape_leading_footer_mismatch():
    f = Fixture("ape-leading-footer-mismatch", "Leading APEv2 tag whose footer declares a different item count than the header: kept, with a finding.")
    f.tag("APE", "2.0", ape_tag([ape_item("Title", "Mismatch")], footer_overrides={"count": 3}), "Medium", {"Items/Title/Value": "Mismatch"})
    f.audio()
    f.finding("ape.footer-mismatch", "item count 3 vs 1")
    f.finding("ape.at-start", "strongly unrecommended")
    return f


@fixture
def ape_leading_truncated():
    f = Fixture(
        "ape-leading-truncated",
        "Leading APEv2 header declaring more bytes than the file has: its size points outside the file, so the extent "
        "is unknown and the candidate is rejected (architecture.md, tag detection rule 2).",
    )
    f.add(ape_tag([ape_item("Title", "Cut")], header_overrides={"size": 5000})[:32 + 15], {"name": "Data"})
    f.finding("tag.rejected", "size points outside the file")
    return f


@fixture
def ape_leading_size_past_eof():
    f = Fixture(
        "ape-leading-size-past-eof",
        "A complete leading APEv2 tag with header and footer whose header size points past the end of the file, then "
        "data: the candidate is rejected and its bytes, with the data after them, are left to the format parser.",
    )
    tag = ape_tag([ape_item("Title", "Leading"), ape_item("Album", "Lost")], header_overrides={"size": 1000000})
    f.add(tag + filler(600), {"name": "Data"})
    f.finding("tag.rejected", "1000000")
    return f


@fixture
def ape_leading_v1_block():
    f = Fixture("ape-leading-v1-block", "An APETAGEX block with version 1000 at the start of the file: APEv1 has no header, so no tag starts there.")
    f.add(ape_tag([ape_item("Title", "Old")], version=1000)[-32:] + filler(400), {"name": "Data"})
    f.finding("tag.rejected", "APEv1")
    return f


@fixture
def ape_131_collision():
    f = Fixture(
        "ape-131-collision",
        "131-byte APEv2 tag (32 header, 67 items, 32 footer) ending the file: TAG inside APETAGEX lands at EOF-128. "
        "Expect the APE tag only, plus a near-miss finding for the ID3v1 signature.",
    )
    f.audio()
    item = ape_item("Title", "x" * 53)
    assert len(item) == 67
    tag = ape_tag([item])
    assert len(tag) == 131
    f.tag("APE", "2.0", tag, "High", {"Items/Title/Value": "x" * 53})
    assert f.data[-128:-125] == b"TAG"
    f.finding("tag.near-miss", hex_offset(f.size - 128))
    return f


@fixture
def ape_then_id3v1():
    f = Fixture("ape-then-id3v1", "APEv2 tag directly followed by a real ID3v1 tag.")
    f.audio()
    f.tag("APE", "2.0", basic_ape(), "High", BASIC_APE_FIELDS)
    f.tag("ID3v1", "1.1", basic_id3v1(), "Medium", BASIC_ID3V1_FIELDS)
    return f


@fixture
def id3v1_then_ape():
    f = Fixture("id3v1-then-ape", "ID3v1 tag followed by an APEv2 tag: both are found, ID3v1 not being last is reported.")
    f.audio()
    f.tag("ID3v1", "1.1", basic_id3v1(), "Medium", BASIC_ID3V1_FIELDS)
    f.tag("APE", "2.0", basic_ape(), "High", BASIC_APE_FIELDS)
    f.finding("layout.id3v1-not-last", f"is followed by the APEv2 tag at {hex_offset(f.size - len(basic_ape()))};")
    return f


@fixture
def ape_footer_only_whole_file():
    f = Fixture(
        "ape-footer-only-whole-file",
        "A file that is one APEv2 tag without a header and without items: the leading probe sees a footer, which "
        "starts no tag, but the trailing probe accepts it, so no rejection is reported.",
    )
    f.tag("APE", "2.0", ape_tag([], header=False), "High", {"Items": "0 items"})
    f.finding("layout.tags-only", "")
    return f


@fixture
def ape_key_case():
    f = Fixture(
        "ape-key-case",
        "APEv2 item with the key \"Tag\": keys are case sensitive and only \"TAG\" is forbidden, so the tag is valid.",
    )
    f.audio()
    f.tag("APE", "2.0", ape_tag([ape_item("Tag", "Live")]), "High", {"Items/Tag/Value": "Live"})
    return f


@fixture
def ape_key_forbidden():
    f = Fixture("ape-key-forbidden", "APEv2 item with the key \"TAG\", which the specification forbids: kept, with a finding.")
    f.audio()
    f.tag("APE", "2.0", ape_tag([ape_item("TAG", "Live")]), "Medium", {"Items/TAG/Value": "Live"})
    f.finding("ape.key-forbidden", "TAG")
    return f


@fixture
def ape_header_mismatch():
    f = Fixture("ape-header-mismatch", "APEv2 tag whose header declares a different item count than the footer: kept, with a finding.")
    f.audio(400)
    f.tag("APE", "2.0", ape_tag([ape_item("Title", "Mismatch")], header_overrides={"count": 2}), "Medium", {"Items/Title/Value": "Mismatch", "Header/Item Count": "2"})
    f.finding("ape.header-mismatch", "item count 2 vs 1")
    return f


@fixture
def ape_items_overrun():
    f = Fixture(
        "ape-items-overrun",
        "APEv2 footer whose item count (1) is smaller than the items present (2): the tag is kept, the second item is unparsed.",
    )
    f.audio(400)
    second = ape_item("Album", "Two")
    tag = ape_tag([ape_item("Title", "One"), second], footer_overrides={"count": 1}, header=False)
    f.tag("APE", "2.0", tag, "Low", {"Items/Title/Value": "One", "Unparsed": f"{len(second)} bytes"})
    f.finding("ape.items-invalid", "bytes before the end of the items")
    return f


@fixture
def ape_size_too_large():
    f = Fixture("ape-size-too-large", "APE footer declaring a tag larger than the file: rejected.")
    f.add(filler(100) + ape_tag([ape_item("Title", "Big")], header=False, footer_overrides={"size": 100000}), {"name": "Data"})
    f.finding("tag.rejected", "100000")
    return f


# --- Lyrics3 fixtures -------------------------------------------------------------------------


@fixture
def ape_text_not_utf8():
    f = Fixture("ape-text-not-utf8", "APEv2 Artist item in Windows-1252, not the UTF-8 APEv2 requires of text items.")
    f.audio()
    items = [ape_item("Title", "Title"), raw_ape_item("Artist", b"Bj\xf6rk \xff")]
    f.tag("APE", "2.0", ape_tag(items), "Medium", {"Items/Title/Value": "Title", "Items/Artist/Value": "Bj�rk �"})
    f.finding("ape.text-not-utf8", "Item \"Artist\"")
    return f


@fixture
def ape_footer_says_no_footer():
    f = Fixture(
        "ape-footer-says-no-footer",
        "APEv2 tag whose footer sets the contains-no-footer flag, so it also disagrees with its header, which does not; "
        "header and footer may differ only in the is-header flag.",
    )
    f.audio()
    f.tag("APE", "2.0", ape_tag([ape_item("Title", "Title")], footer_overrides={"flags": (1 << 31) | (1 << 30)}), "Medium",
          {"Items/Title/Value": "Title"})
    f.finding("ape.footer-flags", "contains-no-footer flag set")
    f.finding("ape.header-mismatch", "the contains-no-footer flag is not set")
    return f


@fixture
def ape_header_says_no_footer():
    f = Fixture("ape-header-says-no-footer", "APEv2 tag whose header sets the contains-no-footer flag although a matching footer follows.")
    f.audio()
    f.tag("APE", "2.0", ape_tag([ape_item("Title", "Title")], header_overrides={"flags": (1 << 31) | (1 << 30) | (1 << 29)}), "Medium",
          {"Items/Title/Value": "Title"})
    f.finding("ape.header-mismatch", "the contains-no-footer flag is set")
    return f


@fixture
def ape_header_before_file():
    f = Fixture(
        "ape-header-before-file",
        "A file that is only an APEv2 tag without a header, whose footer announces one: it would start 32 bytes before "
        "the start of the file.",
    )
    f.tag("APE", "2.0", ape_tag([ape_item("Title", "Title")], header=False, footer_overrides={"flags": 1 << 31}), "Medium",
          {"Items/Title/Value": "Title"})
    f.finding("ape.header-missing", "32 bytes before the start of the file")
    f.finding("layout.tags-only", "only tags")
    return f


@fixture
def lyrics3v1_basic():
    f = Fixture("lyrics3v1-basic", "Lyrics3 v1 block before ID3v1: text only within 5100 bytes, so full confidence.")
    f.audio()
    f.tag("Lyrics3", "1.00", lyrics3v1("Some lyrics\r\nMore lyrics"), "High", {"Lyrics": "Some lyrics\r\nMore lyrics"})
    f.tag("ID3v1", "1.1", basic_id3v1(), "Medium", BASIC_ID3V1_FIELDS)
    return f


@fixture
def lyrics3v1_begin_in_lyrics():
    f = Fixture(
        "lyrics3v1-begin-in-lyrics",
        "Lyrics3 v1 block whose lyrics mention LYRICSBEGIN, which the specification forbids: the tag starts at the "
        "first one, after which only text follows, and the second is a warning.",
    )
    f.audio()
    lyrics = "How to start: write LYRICSBEGIN first"
    f.tag("Lyrics3", "1.00", lyrics3v1(lyrics), "Medium", {"Lyrics": lyrics})
    f.finding("lyrics3.begin-in-lyrics", "the tag starts at the first one")
    f.tag("ID3v1", "1.1", basic_id3v1(), "Medium", BASIC_ID3V1_FIELDS)
    return f


@fixture
def lyrics3v1_end_in_lyrics():
    f = Fixture(
        "lyrics3v1-end-in-lyrics",
        "Lyrics3 v1 block whose lyrics mention LYRICSEND, which the specification forbids: the tag still starts at its "
        "only LYRICSBEGIN, with a warning.",
    )
    f.audio()
    lyrics = "He sang LYRICSEND loudly"
    f.tag("Lyrics3", "1.00", lyrics3v1(lyrics), "Medium", {"Lyrics": lyrics})
    f.finding("lyrics3.end-in-lyrics", "LYRICSEND")
    f.tag("ID3v1", "1.1", basic_id3v1(), "Medium", BASIC_ID3V1_FIELDS)
    return f


def space_padded_id3v1():
    """ID3v1.0 padded with spaces, as Winamp writes it: no $00 or $FF anywhere in the tag."""
    tag = b"TAG" + pad("Old title", 30, b" ") + pad("Old artist", 30, b" ") + pad("Old album", 30, b" ") + b"1999" + b" " * 30 + bytes([12])
    assert len(tag) == 128 and b"\x00" not in tag and b"\xff" not in tag
    return tag


@fixture
def lyrics3v1_stacked_after_lyrics3v1():
    f = Fixture(
        "lyrics3v1-stacked-after-lyrics3v1",
        "Two Lyrics3 v1 and ID3v1 pairs, the first ID3v1 tag padded with spaces, so only text lies between the two "
        "LYRICSBEGIN markers. The second tag's start search stops at the first tag's LYRICSEND, which lyrics cannot "
        "contain, so both pairs are found.",
    )
    f.audio()
    f.tag("Lyrics3", "1.00", lyrics3v1("Old lyrics\r\nline two"), "High", {"Lyrics": "Old lyrics\r\nline two"})
    f.tag("ID3v1", "1.0", space_padded_id3v1(), "Medium", {"Title": "Old title"})
    f.tag("Lyrics3", "1.00", lyrics3v1("New lyrics\r\nline two"), "High", {"Lyrics": "New lyrics\r\nline two"})
    f.tag("ID3v1", "1.1", basic_id3v1(), "Medium", BASIC_ID3V1_FIELDS)
    f.finding("layout.id3v1-not-last", "is followed by the Lyrics3 v1 tag")
    return f


@fixture
def lyrics3v1_stacked_after_lyrics3v2():
    f = Fixture(
        "lyrics3v1-stacked-after-lyrics3v2",
        "A Lyrics3 v2 tag, a space-padded ID3v1 tag, then a Lyrics3 v1 tag and an ID3v1 tag: the v1 start search stops "
        "at LYRICS200 and does not swallow the tags in front of it.",
    )
    f.audio()
    f.tag("Lyrics3", "2.00", lyrics3v2([("LYR", "Old lyrics")]), "High", {"LYR/Data": "Old lyrics"})
    f.tag("ID3v1", "1.0", space_padded_id3v1(), "Medium", {"Title": "Old title"})
    f.tag("Lyrics3", "1.00", lyrics3v1("New lyrics"), "High", {"Lyrics": "New lyrics"})
    f.tag("ID3v1", "1.1", basic_id3v1(), "Medium", BASIC_ID3V1_FIELDS)
    f.finding("layout.id3v1-not-last", "is followed by the Lyrics3 v1 tag")
    return f


@fixture
def lyrics3v1_after_id3v2_text():
    f = Fixture(
        "lyrics3v1-after-id3v2-text",
        "An ID3v2.3 tag without padding whose last frame ends in the text LYRICSBEGIN, directly followed by a Lyrics3 v1 "
        "tag and an ID3v1 tag. The earliest LYRICSBEGIN after which only text follows lies in the ID3v2 tag; the "
        "Lyrics3 tag is found again within the bytes the ID3v2 tag leaves, from its own LYRICSBEGIN.",
    )
    frames = [frame23("TIT2", text_frame_data(LATIN1, ["Lead"])), frame23("TXXX", txxx_data(LATIN1, "note", "write LYRICSBEGIN"))]
    f.tag("ID3v2", "2.3.0", id3v2(3, frames), "High", {"TIT2/Text": "Lead"})
    f.tag("Lyrics3", "1.00", lyrics3v1("Only these lyrics"), "High", {"Lyrics": "Only these lyrics"})
    f.tag("ID3v1", "1.1", basic_id3v1(), "Medium", BASIC_ID3V1_FIELDS)
    f.finding("layout.tags-only", "")
    return f


@fixture
def lyrics3v2_basic():
    f = Fixture(
        "lyrics3v2-basic",
        "Lyrics3 v2 tag with every field type before ID3v1. The extended fields start with the 30 characters of the "
        "ID3v1 fields they extend, as the specification requires.",
    )
    f.audio()
    album = "Extended Album Name That Runs Past Thirty Characters"
    artist = "Extended Artist Name That Runs Past Thirty Characters"
    title = "Extended Track Title That Runs Past Thirty Characters"
    fields = [
        ("IND", "110"),
        ("LYR", "[00:01]Timed line\r\n[00:05]Another"),
        ("INF", "Information"),
        ("AUT", "Lyrics Author"),
        ("EAL", album),
        ("EAR", artist),
        ("ETT", title),
        ("IMG", "cover.jpg||Front cover||[00:00]"),
    ]
    tag = lyrics3v2(fields)
    f.tag(
        "Lyrics3",
        "2.00",
        tag,
        "High",
        {
            "IND/HasLyrics": "true",
            "IND/HasTimestamps": "true",
            "IND/IsRandomSelectionInhibited": "false",
            "LYR/Data": "[00:01]Timed line\r\n[00:05]Another",
            "LYR/Data/Line[0]/Timestamp": "00:01",
            "AUT/Data": "Lyrics Author",
            "EAL/Data": album,
            "IMG/Data/Image/Filename": "cover.jpg",
            "Size": f"{len(tag) - 15:,} bytes",
        },
    )
    v1 = id3v1(title[:30], artist[:30], album[:30], "2001", "A comment", track=7, genre=17)
    f.tag("ID3v1", "1.1", v1, "Medium", {"Title": title[:30].rstrip(), "Album": album[:30].rstrip()})
    return f


@fixture
def lyrics3v2_bad_size():
    f = Fixture("lyrics3v2-bad-size", "Lyrics3 v2 tag whose size field does not point at LYRICSBEGIN: rejected, ID3v1 still found.")
    f.audio()
    f.add(lyrics3v2([("LYR", "Words")], size_override=7), {"name": "Data"})
    f.regions[-2]["length"] += f.regions[-1]["length"]
    f.regions.pop()
    f.tag("ID3v1", "1.1", basic_id3v1(), "Medium", BASIC_ID3V1_FIELDS)
    f.finding("tag.rejected", "LYRICSBEGIN")
    return f


@fixture
def lyrics3v2_invalid_byte():
    f = Fixture("lyrics3v2-invalid-byte", "Lyrics3 v2 tag whose LYR field holds a $00 byte, outside the allowed 01 to 254: kept, low confidence.")
    f.audio()
    f.tag("Lyrics3", "2.00", lyrics3v2([("LYR", "Before\x00After")]), "Low", {"LYR/Data": "Before\x00After"})
    f.tag("ID3v1", "1.1", basic_id3v1(), "Medium", BASIC_ID3V1_FIELDS)
    f.finding("lyrics3.invalid-byte", "$00")
    return f


@fixture
def lyrics3v2_no_fields():
    f = Fixture(
        "lyrics3v2-no-fields",
        "The 26 characters LYRICSBEGIN000011LYRICS200 form a Lyrics3 v2 tag without fields, which the specification "
        "rules out: kept, low confidence.",
    )
    f.audio()
    f.tag("Lyrics3", "2.00", b"LYRICSBEGIN000011LYRICS200", "Low", {"Size": "11 bytes"})
    f.tag("ID3v1", "1.1", basic_id3v1(), "Medium", BASIC_ID3V1_FIELDS)
    f.finding("lyrics3.no-fields", "no fields")
    return f


@fixture
def lyrics3v2_ind_not_first():
    f = Fixture("lyrics3v2-ind-not-first", "Lyrics3 v2 tag with the IND field after LYR; IND must come first.")
    f.audio()
    f.tag("Lyrics3", "2.00", lyrics3v2([("LYR", "Words"), ("IND", "100")]), "Medium", {"LYR/Data": "Words", "IND/HasLyrics": "true"})
    f.tag("ID3v1", "1.1", basic_id3v1(), "Medium", BASIC_ID3V1_FIELDS)
    f.finding("lyrics3.ind-not-first", "IND")
    return f


@fixture
def lyrics3v2_timestamps():
    f = Fixture(
        "lyrics3v2-timestamps",
        "Lyrics3 v2 lyrics with [mm:ss] timestamps at the start of lines, several on one line, and a line without one.",
    )
    f.audio()
    lyrics = "[00:01]First\r\n[00:05][00:06]Second\r\nNo stamp\r\nMid [01:30] line"
    f.tag(
        "Lyrics3",
        "2.00",
        lyrics3v2([("IND", "110"), ("LYR", lyrics)]),
        "High",
        {
            "LYR/Data/Line": ["[00:01]First", "[00:05][00:06]Second", "No stamp", "Mid [01:30] line"],
            "LYR/Data/Line[0]/Timestamp": "00:01",
            "LYR/Data/Line[1]/Timestamp": ["00:05", "00:06"],
            "LYR/Data/Line[3]/Timestamp": ["01:30"],
        },
    )
    f.tag("ID3v1", "1.1", basic_id3v1(), "Medium", BASIC_ID3V1_FIELDS)
    return f


@fixture
def lyrics3v2_images():
    f = Fixture(
        "lyrics3v2-images",
        "Lyrics3 v2 IMG field with three image lines: all parts, filename only, and filename plus timestamp without a "
        "description (\"||||\").",
    )
    f.audio()
    images = "cover.jpg||Front cover||[00:00]\r\nback.jpg\r\nbooklet.jpg||||[01:30]"
    f.tag(
        "Lyrics3",
        "2.00",
        lyrics3v2([("IND", "000"), ("IMG", images)]),
        "High",
        {
            "IMG/Data/Image[0]/Filename": "cover.jpg",
            "IMG/Data/Image[0]/Description": "Front cover",
            "IMG/Data/Image[0]/Timestamp": "[00:00]",
            "IMG/Data/Image[1]/Filename": "back.jpg",
            "IMG/Data/Image[2]/Description": "",
            "IMG/Data/Image[2]/Timestamp": "[01:30]",
        },
    )
    f.tag("ID3v1", "1.1", basic_id3v1(), "Medium", BASIC_ID3V1_FIELDS)
    return f


@fixture
def lyrics3v2_bad_timestamps():
    f = Fixture("lyrics3v2-bad-timestamps", "Lyrics3 v2 timestamps with 75 seconds and an IMG timestamp that is not [mm:ss].")
    f.audio()
    fields = [("IND", "110"), ("LYR", "[00:75]Too many seconds"), ("IMG", "cover.jpg||Front||0:10")]
    f.tag("Lyrics3", "2.00", lyrics3v2(fields), "Medium", {"LYR/Data/Line/Timestamp": "00:75"})
    f.tag("ID3v1", "1.1", basic_id3v1(), "Medium", BASIC_ID3V1_FIELDS)
    f.finding("lyrics3.timestamp-invalid", "[00:75]")
    f.finding("lyrics3.timestamp-invalid", "0:10")
    return f


@fixture
def lyrics3v2_ind_mismatch():
    f = Fixture("lyrics3v2-ind-mismatch", "Lyrics3 v2 IND field that claims timestamps the lyrics do not have, and no lyrics field.")
    f.audio()
    f.tag("Lyrics3", "2.00", lyrics3v2([("IND", "010"), ("INF", "Info only")]), "Medium", {"IND/HasTimestamps": "true"})
    f.tag("ID3v1", "1.1", basic_id3v1(), "Medium", BASIC_ID3V1_FIELDS)
    f.finding("lyrics3.ind-mismatch", "timestamps")
    return f


@fixture
def lyrics3v2_ind_size():
    f = Fixture("lyrics3v2-ind-size", "Lyrics3 v2 IND field with four characters; v2.00 defines two, a later revision three.")
    f.audio()
    f.tag("Lyrics3", "2.00", lyrics3v2([("IND", "1000"), ("LYR", "Words")]), "Medium", {"IND/HasLyrics": "true"})
    f.tag("ID3v1", "1.1", basic_id3v1(), "Medium", BASIC_ID3V1_FIELDS)
    f.finding("lyrics3.ind-size", "4 characters")
    return f


@fixture
def lyrics3v2_ind_two_characters():
    f = Fixture(
        "lyrics3v2-ind-two-characters",
        "Lyrics3 v2 IND field with the two characters the 1998 v2.00 text defines (lyrics, timestamps); id3.org's later "
        "text adds a third. Both are valid.",
    )
    f.audio()
    f.tag("Lyrics3", "2.00", lyrics3v2([("IND", "10"), ("LYR", "Words")]), "High", {"IND/HasLyrics": "true", "IND/HasTimestamps": "false"})
    f.tag("ID3v1", "1.1", basic_id3v1(), "Medium", BASIC_ID3V1_FIELDS)
    return f


@fixture
def lyrics3v2_unknown_field():
    f = Fixture("lyrics3v2-unknown-field", "Lyrics3 v2 tag with a field ID, XYZ, that v2.00 does not define.")
    f.audio()
    f.tag("Lyrics3", "2.00", lyrics3v2([("IND", "100"), ("LYR", "Words"), ("XYZ", "Extra")]), "Medium", {"IND/HasLyrics": "true"})
    f.tag("ID3v1", "1.1", basic_id3v1(), "Medium", BASIC_ID3V1_FIELDS)
    f.finding("lyrics3.unknown-field", "XYZ")
    return f


@fixture
def lyrics3v2_field_too_long():
    f = Fixture("lyrics3v2-field-too-long", "Lyrics3 v2 AUT field with 300 characters; the specification allows 250.")
    f.audio()
    f.tag("Lyrics3", "2.00", lyrics3v2([("IND", "000"), ("AUT", "a" * 300)]), "Medium", {"AUT/Size": "300 bytes"})
    f.tag("ID3v1", "1.1", basic_id3v1(), "Medium", BASIC_ID3V1_FIELDS)
    f.finding("lyrics3.field-too-long", "300")
    return f


@fixture
def lyrics3v2_extended_mismatch():
    f = Fixture(
        "lyrics3v2-extended-mismatch",
        "Lyrics3 v2 ETT field that does not start with the ID3v1 title after it, a warning that leaves the tag at "
        "medium confidence, and an EAR field no longer than the ID3v1 artist, which the specification recommends not "
        "to save.",
    )
    f.audio()
    fields = [("IND", "000"), ("ETT", "A Completely Different Long Track Title"), ("EAR", "Artist Name")]
    f.tag("Lyrics3", "2.00", lyrics3v2(fields), "Medium", {"ETT/Data": "A Completely Different Long Track Title"})
    f.tag("ID3v1", "1.1", basic_id3v1(), "Medium", BASIC_ID3V1_FIELDS)
    f.finding("lyrics3.extended-mismatch", "ETT")
    f.finding("lyrics3.extended-unneeded", "EAR")
    return f


@fixture
def lyrics3v1_invalid_byte():
    f = Fixture("lyrics3v1-invalid-byte", "Lyrics3 v1 block whose lyrics hold a $FF byte, which the specification forbids: kept, low confidence.")
    f.audio()
    f.tag("Lyrics3", "1.00", b"LYRICSBEGIN" + b"Sync \xff\xfb here" + b"LYRICSEND", "Low")
    f.tag("ID3v1", "1.1", basic_id3v1(), "Medium", BASIC_ID3V1_FIELDS)
    f.finding("lyrics3.invalid-byte", "$FF")
    return f


@fixture
def lyrics3v1_too_long():
    f = Fixture("lyrics3v1-too-long", "Lyrics3 v1 block with 6000 bytes of lyrics, more than the 5100 allowed: kept, medium confidence.")
    f.audio()
    lyrics = ("La la la\r\n" * 600)[:6000]
    f.tag("Lyrics3", "1.00", lyrics3v1(lyrics), "Medium")
    f.tag("ID3v1", "1.1", basic_id3v1(), "Medium", BASIC_ID3V1_FIELDS)
    f.finding("lyrics3.too-long", "6000")
    return f


@fixture
def lyrics3v1_tag_in_long_lyrics():
    f = Fixture(
        "lyrics3v1-tag-in-long-lyrics",
        "Lyrics3 v1 block with 5200 bytes of lyrics, too long but otherwise valid, with TAG 128 bytes before its end. "
        "The forged ID3v1 tag lies inside the lyrics and ties with the Lyrics3 tag on confidence, so the Lyrics3 tag, "
        "which contains it, wins.",
    )
    f.audio()
    lyrics = bytearray((b"la " * 2000)[:5200])
    pos = len(lyrics) - (128 - 9)
    lyrics[pos : pos + 3] = b"TAG"
    f.tag("Lyrics3", "1.00", lyrics3v1(lyrics.decode("latin-1")), "Medium")
    f.finding("lyrics3.too-long", "5200")
    f.finding("tag.near-miss", "part of Lyrics3 > Lyrics")
    f.tag("ID3v1", "1.1", basic_id3v1(), "Medium", BASIC_ID3V1_FIELDS)
    return f


@fixture
def id3v1_forged_lyrics3v1():
    f = Fixture(
        "id3v1-forged-lyrics3v1",
        "ID3v1 tag whose title starts with LYRICSBEGIN and whose comment ends in LYRICSEN with genre 68 (byte D), so "
        "its own bytes form a Lyrics3 v1 block ending at EOF. The zero padding of the ID3v1 fields is not lyrics text, "
        "so the Lyrics3 candidate is rejected and ID3v1 keeps its bytes.",
    )
    f.audio()
    comment = "Great track, play it lo" [:22] + "LYRICSEN"
    tag = id3v1("LYRICSBEGIN Song", "Artist", "Album", "1999", comment, genre=68)
    assert tag[-9:] == b"LYRICSEND"
    f.tag("ID3v1", "1.0", tag, "Medium", {"Title": "LYRICSBEGIN Song", "Comment": comment, "Genre": "68 (Rave)"})
    f.finding("tag.near-miss", "Lyrics3")
    return f


@fixture
def id3v1_forged_lyrics3v1_full_fields():
    f = Fixture(
        "id3v1-forged-lyrics3v1-full-fields",
        "Like id3v1-forged-lyrics3v1, but every ID3v1 field is filled to its last byte, so no zero padding betrays the "
        "forged Lyrics3 v1 block. It ends the file with no ID3v1 tag after it, against its specification, so its "
        "confidence drops below that of the ID3v1 tag, which keeps its bytes.",
    )
    f.audio()
    title = "LYRICSBEGIN Song Title Words"[:30].ljust(30, "!")
    comment = "A comment that fills the whole"[:22] + "LYRICSEN"
    tag = id3v1(title, "A" * 30, "B" * 30, "1999", comment, genre=68)
    assert tag[-9:] == b"LYRICSEND" and b"\x00" not in tag
    f.tag("ID3v1", "1.0", tag, "Medium", {"Title": title, "Comment": comment})
    f.finding("tag.near-miss", "Lyrics3")
    return f


@fixture
def lyrics3_without_id3v1():
    f = Fixture("lyrics3-without-id3v1", "Lyrics3 v2 tag at the very end without the ID3v1 tag its specification requires: kept, one level less confidence.")
    f.audio()
    f.tag("Lyrics3", "2.00", basic_lyrics3v2(), "Medium", BASIC_LYRICS3V2_FIELDS)
    f.finding("layout.lyrics3-without-id3v1", "Lyrics3")
    return f


# --- Stacking orders --------------------------------------------------------------------------

TRAILING = {
    "APE": lambda: ("APE", "2.0", basic_ape(), "High", BASIC_APE_FIELDS),
    "Lyrics3": lambda: ("Lyrics3", "2.00", basic_lyrics3v2(), "High", BASIC_LYRICS3V2_FIELDS),
    "ID3v1": lambda: ("ID3v1", "1.1", basic_id3v1(), "Medium", BASIC_ID3V1_FIELDS),
}

STACKING_ORDERS = [
    ("APE", "Lyrics3", "ID3v1"),
    ("Lyrics3", "APE", "ID3v1"),
    ("APE", "ID3v1", "Lyrics3"),
    ("Lyrics3", "ID3v1", "APE"),
    ("ID3v1", "APE", "Lyrics3"),
    ("ID3v1", "Lyrics3", "APE"),
]


def make_stack(order):
    def build():
        name = "stack-id3v2-" + "-".join(t.lower() for t in order)
        f = Fixture(name, f"ID3v2.3 at the start, then data, then {', '.join(order)}.")
        f.tag("ID3v2", "2.3.0", basic_id3v23(), "High", BASIC_ID3V23_FIELDS)
        f.audio()
        for i, tag_name in enumerate(order):
            name_, version, data, confidence, fields = TRAILING[tag_name]()
            following = order[i + 1] if i + 1 < len(order) else None
            if tag_name == "Lyrics3" and following != "ID3v1":
                confidence = "Medium"
            f.tag(name_, version, data, confidence, fields)
        for i, tag_name in enumerate(order):
            following = order[i + 1] if i + 1 < len(order) else None
            if tag_name == "Lyrics3" and following != "ID3v1":
                f.finding("layout.lyrics3-without-id3v1", "Lyrics3")
            if tag_name == "ID3v1" and following is not None:
                f.finding("layout.id3v1-not-last", "ID3v1")
        return f

    return build


for _order in STACKING_ORDERS:
    FIXTURES.append(make_stack(_order))


# --- Embedded signatures, random data, truncation, concatenation -----------------------------


def cover_art_fixture(name, trailer, trailer_name, near_miss_offset_from_end):
    f = Fixture(
        name,
        f"ID3v2.3 tag that is the whole file; its APIC picture data ends with a valid {trailer_name} tag. "
        "The trailing candidate lies inside the ID3v2 tag and is rejected as a near miss.",
    )
    picture = b"\xff\xd8\xff\xe0JFIF" + filler(200) + trailer
    frames = [frame23("TIT2", text_frame_data(LATIN1, ["Has Cover"])), frame23("APIC", apic_data(LATIN1, "image/jpeg", 3, "", picture))]
    f.tag("ID3v2", "2.3.0", id3v2(3, frames), "High", {"TIT2/Text": "Has Cover", "APIC/Picture Data": f"{len(picture)} bytes"})
    f.finding("tag.near-miss", hex_offset(f.size - near_miss_offset_from_end))
    f.finding("layout.tags-only", "")
    return f


@fixture
def cover_art_embedded_id3v1():
    return cover_art_fixture("cover-art-embedded-id3v1", basic_id3v1(), "ID3v1", 128)


@fixture
def cover_art_embedded_ape():
    return cover_art_fixture("cover-art-embedded-ape", basic_ape(), "APEv2", 32)


@fixture
def random_seeded():
    f = Fixture(
        "random-seeded",
        "64 KiB of pseudo-random data with TAG, ID3, 3DI, APETAGEX and LYRICS signatures planted away from every anchor: nothing is detected.",
    )
    rng = Rng(0x5EED1234)
    data = bytearray(rng.bytes(65536))
    plants = [b"TAG", b"ID3\x03\x00\x00\x00\x00\x01\x00", b"APETAGEX\xd0\x07\x00\x00", b"LYRICSBEGIN", b"LYRICS200", b"LYRICSEND", b"3DI\x04\x00", b"TAG+"]
    for _ in range(64):
        sig = plants[rng.next() % len(plants)]
        offset = 1 + rng.next() % (len(data) - 400)
        data[offset : offset + len(sig)] = sig
    # Keep every anchor free of signatures: offset 0 and the trailing anchor offsets.
    assert data[0:3] != b"ID3"
    assert data[-128:-125] != b"TAG"
    assert data[-32:-24] != b"APETAGEX"
    assert data[-9:-3] != b"LYRICS"
    assert data[-10:-7] != b"3DI"
    f.add(bytes(data), {"name": "Data"})
    return f


@fixture
def truncated_tags():
    f = Fixture(
        "truncated-tags",
        "Data ending in the first 40 bytes of an APEv2 tag and half an ID3v1 tag: neither is detected.",
    )
    f.add(filler(300) + basic_ape()[:40] + basic_id3v1()[:64], {"name": "Data"})
    return f


@fixture
def concatenated_files():
    f = Fixture(
        "concatenated-files",
        "Two tagged files concatenated. Only the first file's ID3v2 and the second file's ID3v1 are at anchors; "
        "the inner ID3v1 and ID3v2 are inside the data and are left to the format parser.",
    )
    f.tag("ID3v2", "2.3.0", basic_id3v23(), "High", BASIC_ID3V23_FIELDS)
    inner = filler(400, 2) + basic_id3v1() + basic_id3v23() + filler(400, 3)
    f.add(inner, {"name": "Data"})
    f.tag("ID3v1", "1.1", basic_id3v1(), "Medium", BASIC_ID3V1_FIELDS)
    return f


@fixture
def tags_only():
    f = Fixture("tags-only", "ID3v2.4 tag immediately followed by an ID3v1 tag, no data between them.")
    f.tag("ID3v2", "2.4.0", id3v2(4, [frame24("TIT2", text_frame_data(UTF8, ["Only Tags"]))]), "High", {"TIT2/Text": "Only Tags"})
    f.tag("ID3v1", "1.1", basic_id3v1(), "Medium", BASIC_ID3V1_FIELDS)
    f.finding("layout.tags-only", "")
    return f


# --- Identifier collisions in user text ------------------------------------------------------
#
# Every trailing probe looks for an identifier at a fixed distance before an anchor. These cases
# put user-editable text (ID3v1 fields, an APE text item, Lyrics3 lyrics or fields, an appended
# ID3v2 text frame) at each of those distances and fill it with each identifier. The real tags
# must still be reported unchanged, and no forged identifier may produce a warning or an error
# beyond the case's "findings": an identifier written into the ID3v1 year makes it not a number.

COLLISIONS_OUT = OUT / "collisions"

COLLISION_IDENTIFIERS = ["TAG", "TAG+", "ID3", "3DI", "APETAGEX", "LYRICSBEGIN", "LYRICSEND", "LYRICS200", "000040LYRICS200"]

# Distances before the end of the tag at which some probe looks for an identifier: Lyrics3 end
# markers (9), the ID3v2.4 footer (10), the Lyrics3 v2 size (15), the APE footer (32), ID3v1 (128),
# and the Enhanced TAG in front of an ID3v1 tag that starts at the anchor (227 and 355).
COLLISION_DISTANCES = [9, 10, 15, 32, 128, 227, 355]

USER_TEXT = "q" * 400


def collision_containers():
    yield "id3v1", "ID3v1", id3v1("q" * 30, "q" * 30, "q" * 30, "1999", "q" * 30, genre=ord("q")), False
    for follow in (False, True):
        yield "ape", "APE", ape_tag([ape_item("Comment", USER_TEXT)]), follow
        yield "id3v2", "ID3v2", id3v2(4, [frame24("TXXX", txxx_data(LATIN1, "note", USER_TEXT))], footer=True), follow
    # Both Lyrics3 versions require an ID3 tag after them.
    yield "lyrics3v1", "Lyrics3", lyrics3v1(USER_TEXT), True
    yield "lyrics3v2", "Lyrics3", lyrics3v2([("IND", "100"), ("LYR", USER_TEXT)]), True


def collision_cases():
    audio = filler(64, 7)
    trailer = basic_id3v1()
    for container_name, tag_name, container, follow in collision_containers():
        # ID3v1 user text runs from the end of "TAG" through the genre byte.
        start = 3 if container_name == "id3v1" else container.index(b"q" * 30)
        end = len(container) if container_name == "id3v1" else start + len(USER_TEXT)
        for identifier in COLLISION_IDENTIFIERS:
            # The Lyrics3 specification forbids "LYRICSBEGIN" and "LYRICSEND" inside v1 lyrics, since
            # they would make the extent of the tag ambiguous; lyrics3v1-begin-in-lyrics and
            # lyrics3v1-end-in-lyrics cover them as spec violations.
            if container_name == "lyrics3v1" and identifier in ("LYRICSBEGIN", "LYRICSEND"):
                continue
            ident = identifier.encode("ascii")
            for distance in COLLISION_DISTANCES:
                pos = len(container) - distance
                if pos < start or pos + len(ident) > end:
                    continue
                data = bytearray(container)
                data[pos : pos + len(ident)] = ident
                regions = [
                    {"name": "Data", "offset": 0, "length": len(audio)},
                    {"name": tag_name, "offset": len(audio), "length": len(data)},
                ]
                body = audio + bytes(data)
                if follow:
                    regions.append({"name": "ID3v1", "offset": len(body), "length": len(trailer)})
                    body += trailer
                suffix = "-id3v1" if follow else ""
                year = bytes(data[93:97]) if container_name == "id3v1" else b"1999"
                yield {
                    "name": f"{container_name}{suffix}-{identifier}-at-{distance}",
                    "data": body.hex(),
                    "regions": regions,
                    "findings": [] if year.isdigit() else ["id3v1.year-not-numeric"],
                }


# --- Stated gain and loudness fixtures (docs/design/stated-gain.md) ----------------------------


def rva2_channel(kind, adjustment, bits=0, peak=b""):
    return bytes([kind]) + struct.pack(">h", adjustment) + bytes([bits]) + peak


def rva2_data(identification, *channels):
    return identification.encode("latin-1") + b"\x00" + b"".join(channels)


@fixture
def replaygain_two_tags():
    f = Fixture("replaygain-two-tags", "ReplayGain in an ID3v2.4 TXXX frame and, with other values, in an APEv2 tag: signs, a reference loudness of the ID3v2 tag in LUFS and a peak of 0, which has no level. Both tags' figures are listed.")
    frames = [frame24("TXXX", txxx_data(UTF8, key, value)) for key, value in [
        ("REPLAYGAIN_TRACK_GAIN", "+1.5 dB"), ("replaygain_track_peak", "0.5"), ("REPLAYGAIN_ALBUM_GAIN", "-7.895 dB"), ("REPLAYGAIN_REFERENCE_LOUDNESS", "-18.00 LUFS")]]
    f.tag("ID3v2", "2.4.0", id3v2(4, frames, padding=16), "High")
    mpeg_frames(f)
    f.tag("APE", "2.0", ape_tag([ape_item("REPLAYGAIN_ALBUM_PEAK", "0"), ape_item("replaygain_album_gain", "-4.10"), ape_item("REPLAYGAIN_TRACK_GAIN", "-3.20 dB"),
                                     ape_item("REPLAYGAIN_TRACK_PEAK", "1.000000")]), "High")
    f.stated = [
        "track gain 1.50 dB @ -18.00 LUFS; ID3v2 REPLAYGAIN_TRACK_GAIN",
        "track peak -6.02 dBFS; ID3v2 REPLAYGAIN_TRACK_PEAK",
        "album gain -7.89 dB @ -18.00 LUFS; ID3v2 REPLAYGAIN_ALBUM_GAIN",
        "album gain -4.10 dB @ 89.00 dB SPL; APEv2 REPLAYGAIN_ALBUM_GAIN",
        "track gain -3.20 dB @ 89.00 dB SPL; APEv2 REPLAYGAIN_TRACK_GAIN",
        "track peak 0.00 dBFS; APEv2 REPLAYGAIN_TRACK_PEAK",
    ]
    return f


@fixture
def replaygain_invalid():
    f = Fixture("replaygain-invalid", "ReplayGain values that are no number: a gain and a negative peak in ID3v2.3 TXXX frames and a gain in an APEv2 tag, next to values that read.")
    frames = [frame23("TXXX", txxx_data(LATIN1, key, value)) for key, value in [("REPLAYGAIN_TRACK_GAIN", "loud"), ("REPLAYGAIN_TRACK_PEAK", "-0.5"), ("REPLAYGAIN_ALBUM_GAIN", "2.00 dB")]]
    f.tag("ID3v2", "2.3.0", id3v2(3, frames, padding=16), "High")
    mpeg_frames(f)
    f.tag("APE", "2.0", ape_tag([ape_item("REPLAYGAIN_ALBUM_PEAK", "loud"), ape_item("REPLAYGAIN_ALBUM_GAIN", "1.25 dB")]), "High")
    f.finding("id3v2.replaygain-invalid", "2 ReplayGain fields")
    f.finding("ape.replaygain-invalid", "REPLAYGAIN_ALBUM_PEAK holds")
    f.stated = [
        "album gain 2.00 dB @ 89.00 dB SPL; ID3v2 REPLAYGAIN_ALBUM_GAIN",
        "album gain 1.25 dB @ 89.00 dB SPL; APEv2 REPLAYGAIN_ALBUM_GAIN",
    ]
    return f


@fixture
def id3v24_rva2():
    f = Fixture("id3v24-rva2", "ID3v2.4 RVA2 frames: identification strings \"track\", \"album\" and \"normalize\", master volume and other channels, peaks of 0, 8, 16 and 24 bits, and one frame that ends inside a peak.")
    frames = [
        frame24("RVA2", rva2_data("track", rva2_channel(1, -3 * 512, 16, b"\x80\x00"), rva2_channel(2, 0x0100, 8, b"\xff"))),
        frame24("RVA2", rva2_data("album", rva2_channel(1, 1280, 24, b"\x01\x02\x03"))),
        frame24("RVA2", rva2_data("normalize", rva2_channel(1, -1), rva2_channel(3, 512))),
        frame24("RVA2", rva2_data("cut", rva2_channel(1, 256, 16, b"\x10"))),
    ]
    f.tag("ID3v2", "2.4.0", id3v2(4, frames, padding=16), "Medium")
    mpeg_frames(f)
    f.finding("id3v2.rva2-invalid", "ends after the frame")
    f.stated = [
        "track gain -3.00 dB; ID3v2 RVA2 master volume",
        "album gain 2.50 dB; ID3v2 RVA2 master volume",
        "- gain 0.00 dB; ID3v2 RVA2 master volume",
    ]
    return f


@fixture
def id3v23_rvad():
    f = Fixture("id3v23-rvad", "An ID3v2.3 RVAD frame of 16 bits with all its channel groups, which states no unit, so it is shown as numbers and listed as no figure.")
    values = [0x0100, 0x0200, 0x7FFF, 0x4000, 0x0010, 0x0020, 0x1000, 0x2000, 0x0030, 0x3000, 0x0040, 0x5000]
    f.tag("ID3v2", "2.3.0", id3v2(3, [frame23("RVAD", bytes([0x3F, 16]) + b"".join(struct.pack(">H", v) for v in values))], padding=16), "High",
          {"RVAD/Relative Volume Change, Right": "256", "RVAD/Peak Volume Bass": "20480"})
    mpeg_frames(f)
    f.stated = []
    return f


@fixture
def id3v23_rvad_no_bits():
    f = Fixture("id3v23-rvad-no-bits", "An ID3v2.3 RVAD frame whose bits used for volume description is 0, which it may not be.")
    f.tag("ID3v2", "2.3.0", id3v2(3, [frame23("RVAD", bytes([0x03, 0, 0, 0, 0, 0]))], padding=16), "Medium")
    mpeg_frames(f)
    f.finding("id3v2.rvad-invalid", "0 bits")
    f.stated = []
    return f


@fixture
def id3v22_rva():
    f = Fixture("id3v22-rva", "An ID3v2.2 RVA frame of 16 bits for the right and left channels.")
    f.tag("ID3v2", "2.2.0", id3v2(2, [frame22("RVA", bytes([0x01, 16]) + struct.pack(">HHHH", 0x0100, 0x0080, 0x7000, 0x6000))], padding=16), "High",
          {"RVA/Relative Volume Change, Left": "128"})
    mpeg_frames(f)
    f.stated = []
    return f


# mp3HD's frame XHD3 (docs/design/mp3hd.md). The bytes of its data are this script's own filler, which does not start with the data's signature.
MP3HD_DATA = bytes((i * 7 + 3) % 251 for i in range(300))


@fixture
def id3v23_xhd3():
    f = Fixture("id3v23-xhd3", "An ID3v2.3 XHD3 frame (mp3HD's lossless data) of 300 bytes, its size stored as a plain integer, before MPEG frames.")
    f.tag("ID3v2", "2.3.0", id3v2(3, [frame23("XHD3", MP3HD_DATA)], padding=3), "High",
          {"XHD3": "mp3HD lossless data", "XHD3/Header/Size": "300 bytes", "XHD3/Lossless Data": "300 bytes"})
    mpeg_frames(f)
    f.finding("mp3hd.lossless-data", "300 bytes in an ID3v2 XHD3 frame")
    f.finding("mp3hd.header-invalid", "signature")
    f.stated = []
    return f


@fixture
def id3v24_xhd3():
    f = Fixture("id3v24-xhd3", "An ID3v2.4 XHD3 frame (mp3HD's lossless data) of 300 bytes, its size syncsafe, before MPEG frames, as the mp3HD encoder 1.5.0 writes it.")
    f.tag("ID3v2", "2.4.0", id3v2(4, [frame24("XHD3", MP3HD_DATA, status=0x10)], padding=3), "High",
          {"XHD3": "mp3HD lossless data", "XHD3/Header/Size": "300 bytes", "XHD3/Lossless Data": "300 bytes"})
    mpeg_frames(f)
    f.finding("mp3hd.lossless-data", "300 bytes in an ID3v2 XHD3 frame")
    f.finding("mp3hd.header-invalid", "signature")
    f.stated = []
    return f


@fixture
def id3v24_xhd3_truncated():
    f = Fixture("id3v24-xhd3-truncated", "An ID3v2.4 XHD3 frame that declares 1000 bytes where the tag holds 300.")
    frame = b"XHD3" + syncsafe(1000) + b"\x00\x00" + MP3HD_DATA
    f.tag("ID3v2", "2.4.0", id3v2(4, [frame]), "Medium", {"XHD3/Lossless Data": "300 bytes"})
    mpeg_frames(f)
    f.finding("id3v2.frame-too-large", "XHD3")
    f.finding("mp3hd.lossless-data", "300 bytes")
    f.finding("mp3hd.header-invalid", "signature")
    f.stated = []
    return f


def write_collisions():
    COLLISIONS_OUT.mkdir(parents=True, exist_ok=True)
    cases = list(collision_cases())
    text = json.dumps({"description": "Identifier collisions in user text; see make_tag_fixtures.py.", "cases": cases}, indent=1) + "\n"
    (COLLISIONS_OUT / "cases.json").write_text(text, encoding="utf-8", newline="\n")
    return len(cases)


def main():
    OUT.mkdir(parents=True, exist_ok=True)
    for path in OUT.glob("*"):
        if not path.name.startswith("external-") and path.suffix in (".mp3", ".json") and not path.name.endswith((".report.json", ".decode.json", ".measure.json")) and path.name not in ("golden-changes.json", "README.md"):
            path.unlink()
    names = set()
    for build in FIXTURES:
        f = build()
        assert f.name not in names, f.name
        names.add(f.name)
        covered = sum(r["length"] for r in f.regions)
        assert covered == f.size, (f.name, covered, f.size)
        f.write()
    print(f"Wrote {len(names)} fixtures to {OUT}", file=sys.stderr)
    print(f"Wrote {write_collisions()} collision cases to {COLLISIONS_OUT}", file=sys.stderr)


if __name__ == "__main__":
    main()
