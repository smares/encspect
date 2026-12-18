"""Reads and rewrites the band replication elements of an mp3PRO stream's frames, for the scripts that derive fixtures from encoder-written files.

The helpers know only what the committed encodes need: MPEG-2 Layer III at 16, 22.05 or 24 kHz, no CRC protection, an ID3v2 tag in front or none, constant bit rate. An element's place follows docs/design/mp3pro.md, "The segment": it starts at the first byte after the frame's main data and ends at
the end of the frame's own bytes.
"""

CRC_POLYNOMIAL = 0x45


def crc7(data, first_bit, count):
    """The 7 bits the element's CRC stores: CRC-8 of count bits from first_bit, register 0xFF, polynomial x^8 + x^6 + x^2 + 1, most significant bit first."""
    register = 0xFF
    for i in range(count):
        position = first_bit + i
        bit = (data[position >> 3] >> (7 - (position & 7))) & 1
        feedback = ((register >> 7) & 1) ^ bit
        register = (register << 1) & 0xFF
        if feedback:
            register ^= CRC_POLYNOMIAL
    return register & 0x7F


def get_bits(data, position, count):
    value = 0
    for i in range(count):
        p = position + i
        value = (value << 1) | ((data[p >> 3] >> (7 - (p & 7))) & 1)
    return value


def set_bits(data, position, count, value):
    for i in range(count):
        p = position + i
        bit = (value >> (count - 1 - i)) & 1
        mask = 0x80 >> (p & 7)
        data[p >> 3] = (data[p >> 3] & ~mask & 0xFF) | (mask if bit else 0)


def frames_of(data, rate=None):
    """(offset, length) of each frame of the stream that follows the ID3v2 tag, if there is one, up to the end or an ID3v1 tag. The rate is the stream's core rate where it is given, else each frame header's."""
    rates = {0: 22050, 1: 24000, 2: 16000}
    at = 10 + ((data[6] << 21) | (data[7] << 14) | (data[8] << 7) | data[9]) if data[:3] == b"ID3" else 0
    frames = []
    bitrates = [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160]
    while at + 4 <= len(data) and data[at] == 0xFF and data[at + 1] & 0xFE == 0xF2:
        bitrate = bitrates[data[at + 2] >> 4] * 1000
        length = 72 * bitrate // (rate or rates[(data[at + 2] >> 2) & 3]) + ((data[at + 2] >> 1) & 1)
        frames.append((at, length))
        at += length
    assert at == len(data) or data[at : at + 3] == b"TAG" and at + 128 == len(data), (at, len(data))
    return frames


def segments_of(data, frames):
    """For each frame: dict(frame, offset, length, mono, positions), where positions lists the file position of each byte of the frame's segment (from the first byte after
    its main data, in the order of the bit reservoir, to the end of the frame's own bytes), which lie in earlier frames where the main data end does."""
    areas, result, position = [], [], 0
    for index, (offset, length) in enumerate(frames):
        mono = (data[offset + 3] >> 6) == 3
        side = 9 if mono else 17
        begin = get_bits(data, (offset + 4) * 8, 8)
        if mono:
            part = [get_bits(data, (offset + 4) * 8 + 9, 12)]
        else:
            part = [get_bits(data, (offset + 4) * 8 + 10 + c * 63, 12) for c in range(2)]
        areas.append((position, offset + 4 + side, length - 4 - side))
        main_end = position - begin + (sum(part) + 7) // 8
        position += length - 4 - side
        positions = []
        for stream, file, size in areas:
            low, high = max(main_end, stream), min(position, stream + size)
            positions.extend(file + (q - stream) for q in range(low, high))
        result.append(dict(frame=index, offset=offset, length=length, mono=mono, positions=positions))
    return result


def segment_bits(data, positions, bit, count):
    """count bits from bit of the segment, whose bytes are at positions."""
    value = 0
    for i in range(count):
        p = bit + i
        value = (value << 1) | ((data[positions[p >> 3]] >> (7 - (p & 7))) & 1)
    return value


def set_segment_bits(data, positions, bit, count, value):
    for i in range(count):
        p = bit + i
        mask = 0x80 >> (p & 7)
        at = positions[p >> 3]
        data[at] = (data[at] & ~mask & 0xFF) | (mask if (value >> (count - 1 - i)) & 1 else 0)


def element_of(data, segment):
    """The element at the segment's start: dict(positions, has_header, mono, size, body_bit), with bit counts from the segment's first bit, or None where the segment holds no
    element."""
    positions = segment["positions"]
    if len(positions) < 3:
        return None
    first, second, third = (data[p] for p in positions[:3])
    if first >> 6 != 3:
        return None
    length = ((first & 0x0F) << 4) | (second >> 4)
    body = 12
    size = 2 + length
    if length == 255:
        length = 255 + (((second & 0x0F) << 4) | (third >> 4))
        body = 20
        size = 3 + length
    if size > len(positions) or length < 2 or not segment_bits(data, positions, body, 1):
        return None
    return dict(positions=positions[:size], segment=positions, has_header=bool(first & 0x20), mono=bool(first & 0x10), size=size, body_bit=body)


def get(data, element, bit, count):
    return segment_bits(data, element["positions"], bit, count)


def put(data, element, bit, count, value):
    set_segment_bits(data, element["positions"], bit, count, value)


def crc_of(data, element):
    first = element["body_bit"] + 8
    available = element["size"] * 8 - first
    covered = (92 if element["has_header"] else 60) if element["mono"] else (140 if element["has_header"] else 108)
    count = min(covered, available)
    register = 0xFF
    for i in range(count):
        bit = segment_bits(data, element["positions"], first + i, 1)
        feedback = ((register >> 7) & 1) ^ bit
        register = (register << 1) & 0xFF
        if feedback:
            register ^= CRC_POLYNOMIAL
    return register & 0x7F


def fix_crc(data, element):
    """Rewrites the element's 7-bit CRC for its covered bits, as the encoder wrote it."""
    put(data, element, element["body_bit"] + 1, 7, crc_of(data, element))


def element_bits(data, element):
    """The element's bits, from the first bit of its segment, as a list of 0 and 1."""
    return [segment_bits(data, element["positions"], i, 1) for i in range(element["size"] * 8)]


def layout(element, bits, has_header):
    """The bytes of the element as bits (the prefix with the length written for the new size, and the escape where the length reaches 255 bytes, docs/design/mp3pro.md, "The segment")
    for `bits` as element_bits gave them with edits applied to the data after the prefix, and the element's size in bytes. The header flag is set as given."""
    payload = list(bits[element["body_bit"]:])
    prefix = list(bits[:2]) + [1 if has_header else 0, 1 if element["mono"] else 0]
    size = (12 + len(payload) + 7) // 8
    if size - 2 < 255:
        out = prefix + [((size - 2) >> k) & 1 for k in range(7, -1, -1)] + payload
    else:
        size = max(258, (20 + len(payload) + 7) // 8)
        out = prefix + [1] * 8 + [((size - 3 - 255) >> k) & 1 for k in range(7, -1, -1)] + payload
    return out + [0] * (size * 8 - len(out)), size


def store_bits(data, element, bits, has_header):
    """Writes the element of layout(element, bits, has_header) at the element's place, with the CRC computed again. The bytes after the old element's end are not touched. Raises where
    the new element does not fit the segment; returns the new element."""
    out, size = layout(element, bits, has_header)
    if size > len(element["segment"]):
        raise ValueError(f"the element needs {size} bytes and the segment has {len(element['segment'])}")
    for i, bit in enumerate(out):
        set_segment_bits(data, element["segment"], i, 1, bit)
    rewritten = element_of(data, dict(positions=element["segment"]))
    assert rewritten is not None and rewritten["size"] == size, (size, rewritten and rewritten["size"])
    fix_crc(data, rewritten)
    return rewritten


def grow(data, frames, element, count):
    """Makes room for `count` more bytes after the element: the bytes of the bit reservoir that follow it move on by `count` bytes (the last `count` bytes, which must lie after the last frame's element (the main data of frames cut
    off after it), fall off the end), and each later frame's main_data_begin falls by `count`, so that every frame reads the same main data and the same elements as before.
    The stream's frames must be MPEG-2 (an 8-bit main_data_begin) and unprotected."""
    areas, position = [], 0
    for offset, length in frames:
        side = 9 if (data[offset + 3] >> 6) == 3 else 17
        areas.append((position, offset + 4 + side, length - 4 - side))
        position += length - 4 - side
    last = element["positions"][-1]
    start = next(p + (last - file) for p, file, size in areas if file <= last < file + size) + 1
    order = [file + q for p, file, size in areas for q in range(size)]
    final = element_of(data, segments_of(data, frames)[-1])
    where = {file: q for q, file in enumerate(order)}
    assert where[final["positions"][-1]] + 1 + count <= len(order), "the bytes that fall off the end belong to the last frame's element"
    for q in range(len(order) - 1, start + count - 1, -1):
        data[order[q]] = data[order[q - count]]
    for q in range(start, start + count):
        data[order[q]] = 0
    for index, (offset, length) in enumerate(frames):
        begin = get_bits(data, (offset + 4) * 8, 8)
        if areas[index][0] - begin >= start:
            assert begin >= count, (index, begin, count)
            set_bits(data, (offset + 4) * 8, 8, begin - count)
