"""What the analyzer finds in the ancillary data of a Layer III stream: mp3PRO, MP3 Surround and an
Original File Length (OFL) block, computed from the stream's ancillary segments (scan is called once per
stream).

This is the second implementation the analyzer is checked against; mp3guessenc 0.27.6, whose rules
it follows, confirms both (crosscheck_mpeg_fixtures.py). The definitions:

- A frame's ancillary segment is what follows its main data in the bit reservoir's byte stream,
  rounded up to a whole byte, until the next frame's main data starts; the last frame's runs to
  the end of its data. A segment is skipped (None) where the next frame's main data starts before
  the stream, overlaps this frame's main data, or this frame's main data does not fit; a frame
  holding a VBR header is not part of the scan.
- mp3PRO encoders start every segment with two signature bytes: the AND of the first two bytes of
  all segments must keep the bits 0xC0 and 0x08, in MPEG-2 and 2.5. An empty segment clears both.
- MP3 Surround, in MPEG-1 at 44100 or 48000 Hz with two channels, is named by its elements:
  12 bits 0xCF3, the length in 8 bits, a CRC-12 (0x80F, initial value 0xFFF) over the bytes from
  bit 32 on. MIN_SEGMENTS elements with a right CRC, anywhere in their segments, and at least one
  in 1,000 segments name it; or else that many with a length that fits at the segment's start (byte
  10 behind a first segment's 0xB4 0x08 block), in three quarters of the segments.
- The first segment of an MPEG-1 stream may instead hold an OFL block: 0xB4, a 16-bit delay and a
  32-bit original length in samples, recognized as mp3guessenc does by its second byte, the delay's
  high byte, being 0x04 (plain MP3) or 0x08 (MP3 Surround, whose signature then follows at bytes
  10 and 11). The delay counts the samples before the audio in a plain decoder's output, its own
  529 included; mp3guessenc adds 576 for MP3 Surround, the analyzer reports the value as stored.
- In MPEG-2 and 2.5, the first segment may hold mp3PRO's OFL block instead: more than 20 bytes
  starting 0xE0 0xBA, with a 16-bit delay at byte 14 and a 32-bit length at byte 16, counted at
  twice the core's sample rate, the rate an mp3PRO decoder outputs. Its first two bytes keep the
  mp3PRO signature, so they count towards it like any segment's.
- Unlike mp3guessenc, the analyzer requires at least MIN_SEGMENTS scanned segments, so a short
  stream does not match a signature by chance (1 in 8 per frame for mp3PRO's three bits).
"""

MIN_SEGMENTS = 8

MP3PRO = "mp3PRO"
SURROUND = "MP3 Surround"


PLAIN, SURROUND_OFL, MP3PRO_OFL = "plain", "surround", "mp3pro"


def ofl(segment, version):
    """The OFL block at the start of a stream's first segment: (delay, original length, kind)."""
    if segment is None:
        return None
    if version != "MPEG-1":
        if len(segment) <= 20 or segment[0] != 0xE0 or segment[1] != 0xBA:
            return None
        return int.from_bytes(segment[14:16], "big"), int.from_bytes(segment[16:20], "big"), MP3PRO_OFL
    if len(segment) <= 9 or segment[0] != 0xB4 or segment[1] not in (0x04, 0x08):
        return None
    return int.from_bytes(segment[1:3], "big"), int.from_bytes(segment[3:7], "big"), SURROUND_OFL if segment[1] == 0x08 else PLAIN


def surround_crc(data):
    crc = 0xFFF
    for byte in data:
        crc ^= byte << 4
        for _ in range(8):
            crc = ((crc << 1) ^ 0x80F if crc & 0x800 else crc << 1) & 0xFFF
    return crc


def surround_element(data):
    """An MP3 Surround element around data."""
    length = len(data) + 4
    crc = surround_crc(data)
    return bytes([0xCF, 0x30 | length >> 4, (length & 15) << 4 | crc >> 8, crc & 0xFF]) + data


def element_at(segment, at):
    """Where a segment has the sync pattern at at: the element's CRC as verified (True), failed (False), or None."""
    if len(segment) < at + 4 or segment[at] != 0xCF or segment[at + 1] >> 4 != 3:
        return None
    length = (segment[at + 1] & 15) << 4 | segment[at + 2] >> 4
    if not 4 <= length <= len(segment) - at:
        return None
    return surround_crc(segment[at + 4 : at + length]) == ((segment[at + 2] & 15) << 8 | segment[at + 3])


def is_surround(segments, scanned):
    verified = in_place = failed = 0
    for k, segment in enumerate(segments):
        if segment is None:
            continue
        place = 10 if k == 0 and len(segment) > 10 and segment[:2] == b"\xb4\x08" else 0
        found = next((at for at in range(len(segment)) if element_at(segment, at)), None)
        if found is not None:
            verified += 1
            in_place += found == place
        elif element_at(segment, place) is False:
            failed += 1
    marked = in_place + failed
    return (verified >= MIN_SEGMENTS and verified * 1000 >= scanned) or (marked >= MIN_SEGMENTS and marked * 4 >= scanned * 3)


def scan(segments, version, rate, mono=False):
    """segments: each audio frame's ancillary segment in stream order (bytes, or None when skipped).
    Returns the enhancement (MP3PRO, SURROUND or None), the scanned bytes, and the OFL block."""
    signature = [0xFF, 0xFF]
    scanned = 0
    total = 0
    block = ofl(segments[0], version) if segments else None
    for k, segment in enumerate(segments):
        if segment is None:
            continue
        scanned += 1
        total += len(segment)
        if not segment:
            signature = [0, 0]
        else:
            for i in (0, 1):
                if len(segment) > i:
                    signature[i] &= segment[i]
    enhancement = None
    if version != "MPEG-1":
        if scanned >= MIN_SEGMENTS and total > 0 and signature[0] & 0xC0 == 0xC0 and signature[1] & 0x08 == 0x08:
            enhancement = MP3PRO
    elif rate in (44100, 48000) and not mono and is_surround(segments, scanned):
        enhancement = SURROUND
    return enhancement, total, block
