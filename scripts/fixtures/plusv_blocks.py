"""Writes PlusV blocks from values (PlusV Specification revision 1.1, 4.1 and 4.3) and puts them into Layer III streams, for the hand-built MP3+V fixtures.

The values of a lean block are differences; the writer picks each one's code from the three tables. Nothing here reads an encoder's output or the analyzer's code.
"""

import make_mpeg_fixtures as mpeg

SYNC = bytes.fromhex("d653d6fd")
# The rows of the three tables of 4.3: (bits after the prefix, smallest non-negative value). Row r is r zeros and a 1, the last row four zeros.
TABLES = (
    ((1, 0), (1, 1), (2, 2), (3, 4), (5, 8)),
    ((2, 0), (2, 2), (3, 4), (4, 8), (6, 16)),
    ((3, 0), (3, 4), (4, 8), (5, 16), (7, 32)),
)


def range_of(table):
    """The values of a table's code words."""
    bits, low = TABLES[table][-1]
    return -(low + (1 << (bits - 1))), low + (1 << (bits - 1)) - 1


def code_word(table, value):
    """The code of a difference as a list of bits."""
    for row, (bits, low) in enumerate(TABLES[table]):
        half = 1 << (bits - 1)
        if low <= value < low + half:
            code = value - low
        elif -(low + half) <= value < -low:
            code = value + low + (1 << bits)
        else:
            continue
        prefix = [0] * row + ([1] if row < 4 else [])
        return prefix + number(code, bits)
    raise ValueError(f"no code for {value} in table {table}")


def number(value, count):
    assert 0 <= value < 1 << count, (value, count)
    return [(value >> k) & 1 for k in range(count - 1, -1, -1)]


def pack(bits, length):
    """The bits as `length` bytes, zeros after the last one."""
    assert len(bits) <= length * 8, (len(bits), length)
    bits = bits + [0] * (length * 8 - len(bits))
    return bytes(int("".join(map(str, bits[i:i + 8])), 2) for i in range(0, len(bits), 8))


def transition(trans):
    return [0] if trans is None else [1, *number(trans, 2)]


def mask(sines):
    return sum(1 << s for s in sines)


def fat(bands, step, channels, short=0, trans=None, sines=None, sine_levels=(), noise=(), pad=0, version=0, reserved=0, length=None):
    """A Fat Data Block. sines: {sine: frequency value}; sine_levels: per channel {sine: level}; noise: per channel a list of `bands` levels.
    step 0, 1 or 2 is 4, 2 or 1 dB. length states a block length other than the one that holds the fields; pad adds zero bytes."""
    sines = sines or {}
    head = [*number(version, 2)]
    body = [*number(bands, 3), *number(step, 2), *number(channels, 3), reserved, short, *transition(trans), *number(mask(sines), 4)]
    body += [b for s in sorted(sines, reverse=True) for b in number(sines[s], 7)]
    for c in range(channels):
        body += [b for s in sorted(sines, reverse=True) for b in number(sine_levels[c][s], 6 + step)]
        body += [b for n in range(bands) for b in number(noise[c][n], 6 + step)]
    size = (32 + 2 + 6 + len(body) + 7) // 8 + pad
    bits = [b for byte in SYNC for b in number(byte, 8)] + head + number(size if length is None else length, 6) + body
    return pack(bits, size)


def lean(counter, step, trans=None, sines=None, sine_diffs=(), noise_diffs=(), pad=0, length=None):
    """A Lean Data Block. sines: {sine: frequency difference}; sine_diffs: per channel {sine: difference}; noise_diffs: per channel a list,
    one difference per band in force (the number of channels is the list's length)."""
    sines = sines or {}
    body = [*transition(trans), *number(mask(sines), 4)]
    for s in sorted(sines, reverse=True):
        body += code_word(2, sines[s])
    for c in range(len(noise_diffs)):
        for s in sorted(sines, reverse=True):
            body += code_word(step, sine_diffs[c][s])
        for value in noise_diffs[c]:
            body += code_word(step, value)
    size = (2 + 6 + len(body) + 7) // 8 + pad
    return pack(number(counter, 2) + number(size if length is None else length, 6) + body, size)


# Silent Layer III frames without a bit reservoir: main_data_begin 0 and no main data, so a frame's segment is all of it after the side information.
MPEG2 = {"version": "2", "rate": 22050, "bitrate": 64, "length": 208}
MPEG1 = {"version": "1", "rate": 44100, "bitrate": 128, "length": 417}


def side_size(config, mono):
    return (9 if mono else 17) if config["version"] == "2" else (17 if mono else 32)


def header(config, mono, protected=False, bitrate_index=None):
    version = {"1": 3, "2": 2}[config["version"]]
    index = {("2", 64): 8, ("1", 128): 9}[(config["version"], config["bitrate"])] if bitrate_index is None else bitrate_index
    rate = {("2", 22050): 0, ("1", 44100): 0}[(config["version"], config["rate"])]
    return bytes([0xFF, 0xE0 | version << 3 | 1 << 1 | (0 if protected else 1), index << 4 | rate << 2, (3 if mono else 0) << 6])


def frame(segment, config=MPEG2, mono=False, protected=False, crc_error=False):
    """A frame whose ancillary bytes are the segment and the filler 0x55."""
    side = bytes(side_size(config, mono))
    head = header(config, mono, protected)
    checksum = b""
    if protected:
        checksum = (mpeg.crc16(head[2:] + side) ^ (1 if crc_error else 0)).to_bytes(2, "big")
    room = config["length"] - len(head) - len(checksum) - len(side)
    assert len(segment) <= room, (len(segment), room)
    return head + checksum + side + segment + b"\x55" * (room - len(segment))


def stream(segments, config=MPEG2, mono=False, **kwargs):
    return b"".join(frame(s, config, mono, **kwargs) for s in segments)


def split_blocks(data):
    """The blocks of a run of blocks as plusv.exe writes it."""
    blocks = []
    at = 0
    while at < len(data):
        length = (data[at + 4] if data[at:at + 4] == SYNC else data[at]) & 63
        assert length >= 3, at
        blocks.append(data[at:at + length])
        at += length
    return blocks
