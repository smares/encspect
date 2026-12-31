"""Ogg pages, Speex packets and Vorbis comments, written and read for the Ogg fixtures.

Writing: page() builds one page (RFC 3533, section 6) with its CRC-32 (polynomial 0x04C11DB7,
initial value 0, no reflection, over the page with the CRC field zeroed); pages_for() cuts a
stream's packets into pages by segment counts, so a packet may span pages; the Speex helpers build
headers (speex_header.h), Vorbis comments (Vorbis I specification, section 5) and frames whose
submode bits are real and whose coded data is zero bits, which libspeex decodes without complaint.

Reading: read_pages() lists the pages of a well-formed file, stream_packets() puts each logical
stream's packets together, and walk() follows a Speex packet's frames the way libspeex 1.2.1 does
(nb_celp.c nb_decode, sb_celp.c sb_decode, speex_callbacks.c). speex_expectations() turns a
stream's pages and packets into what the analyzer must report, and speexdec_samples() into what
speexdec outputs, which crosscheck_ogg_fixtures.py confirms with the real tools.

Standard library only, so the hand-built fixtures regenerate identically in CI.
"""

import struct

# --- Ogg pages ----------------------------------------------------------------------------------

CONTINUED, BOS, EOS = 0x01, 0x02, 0x04


def _crc_table():
    table = []
    for i in range(256):
        r = i << 24
        for _ in range(8):
            r = ((r << 1) ^ 0x04C11DB7) if r & 0x80000000 else (r << 1)
        table.append(r & 0xFFFFFFFF)
    return table


CRC_TABLE = _crc_table()


def ogg_crc(data):
    crc = 0
    for b in data:
        crc = ((crc << 8) & 0xFFFFFFFF) ^ CRC_TABLE[(crc >> 24) ^ b]
    return crc


def page(serial, sequence, granule, flags, lacing, body, crc=None, version=0):
    """One page; crc replaces the computed CRC when given."""
    header = b"OggS" + struct.pack("<BBqIIIB", version, flags, granule, serial, sequence, 0, len(lacing)) + bytes(lacing)
    data = header + bytes(body)
    computed = ogg_crc(data)
    value = computed if crc is None else crc
    return data[:22] + struct.pack("<I", value) + data[26:], computed


def lacing_of(length):
    return [255] * (length // 255) + [length % 255]


class PageSpec:
    """A page before it is written: the stream's serial and sequence, its granule position, flags,
    lacing values and body, and which of the stream's packets end on it."""

    def __init__(self, serial, sequence, granule, flags, lacing, body, ends):
        self.serial, self.sequence, self.granule, self.flags = serial, sequence, granule, flags
        self.lacing, self.body, self.ends = list(lacing), bytes(body), list(ends)
        self.crc = None


def pages_for(serial, packets, granules, cuts, first_sequence=0, bos=True, eos=True):
    """Cuts packets into pages of cuts[i] segments each (the last page takes the rest). A page's
    granule position is granules[k] of the last packet k that ends on it, or -1 where none does."""
    segments = []
    for index, packet in enumerate(packets):
        start = 0
        for value in lacing_of(len(packet)):
            segments.append((value, packet[start:start + value], index if value < 255 else None))
            start += value
    pages, position, sequence = [], 0, first_sequence
    cuts = list(cuts)
    while position < len(segments) or not pages:
        count = cuts.pop(0) if cuts else len(segments) - position
        chunk = segments[position:position + count]
        continued = position > 0 and segments[position - 1][0] == 255
        ends = [s[2] for s in chunk if s[2] is not None]
        flags = (CONTINUED if continued else 0) | (BOS if bos and not pages else 0)
        granule = granules[ends[-1]] if ends else -1
        pages.append(PageSpec(serial, sequence, granule, flags, [s[0] for s in chunk], b"".join(s[1] for s in chunk), ends))
        position += count
        sequence += 1
        if position >= len(segments):
            break
    if eos:
        pages[-1].flags |= EOS
    return pages


def with_empty_pages(pages):
    """The pages with pages of no segments between a page that ends inside a packet and the page that continues it (two after the first such page, one after each other),
    and the sequence numbers counted again. An empty page holds no packet, so RFC 3533 leaves it out of the packets' bytes: the granule position is -1 and no flag is set."""
    out, first = [], True
    for spec in pages:
        out.append(spec)
        if spec.lacing and spec.lacing[-1] == 255:
            for _ in range(2 if first else 1):
                out.append(PageSpec(spec.serial, 0, -1, 0, [], b"", []))
            first = False
    for number, spec in enumerate(out):
        spec.sequence = pages[0].sequence + number
    return out


class Writer:
    """Appends pages and other bytes, and records each as the analyzer's page list must show it."""

    def __init__(self):
        self.data = bytearray()
        self.records = []

    def write(self, spec, crc=None, cut=None):
        data, computed = page(spec.serial, spec.sequence, spec.granule, spec.flags, spec.lacing, spec.body, crc if crc is not None else spec.crc)
        record = {
            "name": "Page", "offset": len(self.data), "length": len(data), "serial": spec.serial, "sequence": spec.sequence,
            "granule": spec.granule, "flags": spec.flags, "crc_ok": crc is None and spec.crc is None,
        }
        if cut is not None:
            data = data[:cut]
            record["length"] = cut
            record["truncated"] = True
        self.records.append(record)
        self.data += data
        return record

    def junk(self, data):
        self.records.append({"name": "Gap", "offset": len(self.data), "length": len(data)})
        self.data += data

    def raw(self, data):
        """Bytes that are not part of the page list, such as a tag."""
        self.data += data


def read_pages(data, start=0, end=None):
    """The pages of well-formed Ogg data, in file order."""
    end = len(data) if end is None else end
    pages, position = [], start
    while position + 27 <= end and data[position:position + 4] == b"OggS":
        version, flags, granule, serial, sequence, crc, count = struct.unpack_from("<BBqIIIB", data, position + 4)
        lacing = list(data[position + 27:position + 27 + count])
        length = 27 + count + sum(lacing)
        pages.append({"offset": position, "length": length, "flags": flags, "granule": granule, "serial": serial, "sequence": sequence,
                      "crc": crc, "lacing": lacing, "body": position + 27 + count})
        position += length
    return pages, position


def stream_packets(data, pages):
    """Per serial number in order of first appearance: its pages and its packets, each packet as
    (offset of its first byte, bytes, ranges, index of the page it ends on)."""
    streams = {}
    for index, p in enumerate(pages):
        s = streams.setdefault(p["serial"], {"pages": [], "packets": [], "pending": None})
        s["pages"].append(index)
        at = p["body"]
        for value in p["lacing"]:
            if s["pending"] is None:
                s["pending"] = (bytearray(), [])
            buffer, ranges = s["pending"]
            buffer += data[at:at + value]
            if value:
                if ranges and ranges[-1][0] + ranges[-1][1] == at:
                    ranges[-1] = (ranges[-1][0], ranges[-1][1] + value)
                else:
                    ranges.append((at, value))
            at += value
            if value < 255:
                offset = ranges[0][0] if ranges else at
                s["packets"].append({"offset": offset, "data": bytes(buffer), "ranges": ranges, "page": index})
                s["pending"] = None
    return streams


# --- Vorbis comments ---------------------------------------------------------------------------


def vorbis_comment(vendor, comments):
    out = struct.pack("<I", len(vendor)) + vendor + struct.pack("<I", len(comments))
    for comment in comments:
        out += struct.pack("<I", len(comment)) + comment
    return out


def read_comment(data):
    """The vendor string and comments of a Vorbis comment, as far as they fit, decoded as UTF-8 with
    replacement characters."""
    if len(data) < 4:
        return None
    length = struct.unpack_from("<I", data, 0)[0]
    vendor = data[4:4 + length].decode("utf-8", "replace")
    comments, position = [], 4 + length
    if position + 4 > len(data):
        return {"vendor": vendor, "comments": comments}
    count = struct.unpack_from("<I", data, position)[0]
    position += 4
    for _ in range(count):
        if position + 4 > len(data):
            break
        length = struct.unpack_from("<I", data, position)[0]
        position += 4
        comments.append(data[position:position + length].decode("utf-8", "replace"))
        position += length
        if position > len(data):
            break
    return {"vendor": vendor, "comments": comments}


# --- Speex -----------------------------------------------------------------------------------

NB_BITS = [5, 43, 119, 160, 220, 300, 364, 492, 79]
WB_BITS = [4, 36, 112, 192, 352, -1, -1, -1]
UWB_BITS = [4, 36, -1, -1, -1, -1, -1, -1]
INBAND_BITS = [1, 1, 4, 4, 4, 4, 4, 4, 8, 8, 16, 16, 32, 32, 64, 64]
MODE_NAMES = ["Narrowband", "Wideband", "Ultra-wideband"]
ENCODER_LOOKAHEAD = [40, 143, 349]
DECODER_LOOKAHEAD = [40, 80, 160]


def speex_header(rate, mode, channels=1, bitrate=-1, frame_size=None, vbr=0, frames_per_packet=1, extra_headers=0,
                 version=b"1.2.1", version_id=1, header_size=80, bitstream=4, reserved=(0, 0)):
    return (b"Speex   " + version.ljust(20, b"\0") + struct.pack(
        "<13i", version_id, header_size, rate, mode, bitstream, channels, bitrate,
        frame_size if frame_size is not None else 160 << mode, vbr, frames_per_packet, extra_headers, reserved[0], reserved[1]))


class BitWriter:
    def __init__(self):
        self.bits = []

    def put(self, value, count):
        self.bits.extend((value >> (count - 1 - i)) & 1 for i in range(count))

    def terminate(self):
        """speex_bits_insert_terminator: a 0 bit, then 1 bits up to the byte boundary."""
        if len(self.bits) % 8:
            self.put(0, 1)
            while len(self.bits) % 8:
                self.put(1, 1)

    def bytes(self):
        bits = self.bits + [0] * (-len(self.bits) % 8)
        return bytes(int("".join(map(str, bits[i:i + 8])), 2) for i in range(0, len(bits), 8))


def speex_frame(writer, nb, wb=None, uwb=None, inband=(), data=None):
    """One frame: in-band requests (an ID, or an ID and the payload's value), the narrowband layer,
    then the wideband and ultra-wideband layers where given; coded data is zero bits, or the values
    of data (a layer's value for each of the narrowband, wideband and ultra-wideband layers)."""
    data = data or (0, 0, 0)
    for request in inband:
        request, payload = request if isinstance(request, tuple) else (request, 0)
        writer.put(0, 1)
        writer.put(14, 4)
        writer.put(request, 4)
        writer.put(payload, INBAND_BITS[request])
    writer.put(0, 1)
    writer.put(nb, 4)
    writer.put(data[0], NB_BITS[nb] - 5)
    for submode, table, value in ((wb, WB_BITS, data[1]), (uwb, UWB_BITS, data[2])):
        if submode is not None:
            writer.put(1, 1)
            writer.put(submode, 3)
            writer.put(value, table[submode] - 4)


def speex_packet(frames, terminate=True):
    """frames: (nb, wb, uwb, inband, data) tuples, the last three optional."""
    writer = BitWriter()
    for frame in frames:
        frame = tuple(frame) + (None,) * (5 - len(frame))
        speex_frame(writer, frame[0], frame[1], frame[2], frame[3] or (), frame[4])
    if terminate:
        writer.terminate()
    return writer.bytes()


def speex_header_fields(header):
    """The Speex header's fields as the report shows them (speex_header.h), or None for a packet
    shorter than 80 bytes."""
    if len(header) < 80:
        return None
    version = header[8:28].split(b"\0")[0].decode("latin-1")
    (version_id, size, rate, mode, bitstream, channels, bitrate, frame_size, vbr, nframes, extra, reserved1,
     reserved2) = struct.unpack_from("<13i", header, 28)
    return {
        "Speex String": "Speex   ", "Speex Version": version, "Version ID": str(version_id), "Header Size": plural(size, "byte", "bytes"),
        "Sample Rate": f"{rate} Hz", "Mode": MODE_NAMES[mode] if 0 <= mode <= 2 else f"{mode} (undefined)",
        "Mode Bitstream Version": str(bitstream), "Channels": str(channels),
        "Bitrate": "-1 (not given)" if bitrate == -1 else f"{bitrate} bps", "Frame Size": plural(frame_size, "sample", "samples"),
        "IsVbr": ("true" if vbr == 1 else "false") if vbr in (0, 1) else str(vbr), "Frames per Packet": str(nframes),
        "Extra Headers": str(extra), "Reserved 1": str(reserved1), "Reserved 2": str(reserved2),
    }


# walk() follows libspeex 1.2.1 (nb_decode and wb_skip_table of nb_celp.c, sb_decode of sb_celp.c, speex_inband_handler of speex_callbacks.c), and NB_BITS, WB_BITS, UWB_BITS and
# INBAND_BITS are its tables (modes.c, modes_wb.c, speex_callbacks.c), Copyright (c) 2002-2008 Jean-Marc Valin and
# Xiph.org Foundation and the other holders named in its COPYING, under the BSD 3-clause license. The license text is in THIRD-PARTY-NOTICES.md.
# The LSP codebooks a narrowband submode's indexes pick from, by the slots of the full quantizer: the first stage, the lower half 1 and 2, the upper half 1 and 2
# (the low-rate quantizer sends the first, the lower half 1 and the upper half 1).
NB_LSP_ROLES = {0: [], 1: [0, 1, 3], 2: [0, 1, 3], 3: [0, 1, 3], 4: [0, 1, 3], 5: [0, 1, 2, 3, 4], 6: [0, 1, 2, 3, 4], 7: [0, 1, 2, 3, 4], 8: [0, 1, 3]}
NB_LSP_NAMES = ["Narrowband Line Spectral Pairs, First Stage", "Narrowband Line Spectral Pairs, Lower Half 1", "Narrowband Line Spectral Pairs, Lower Half 2",
                "Narrowband Line Spectral Pairs, Upper Half 1", "Narrowband Line Spectral Pairs, Upper Half 2"]
HIGH_LSP_NAMES = [["Wideband Line Spectral Pairs, Stage 1", "Wideband Line Spectral Pairs, Stage 2"],
                  ["Ultra-Wideband Line Spectral Pairs, Stage 1", "Ultra-Wideband Line Spectral Pairs, Stage 2"]]


# What a narrowband submode sends after its 5 header bits, in this order (modes.c, libspeex 1.2.1): the LSP indexes of 6 bits, the 7-bit open-loop pitch, the 4-bit pitch
# coefficient of the forced-pitch submodes, the 5-bit global gain, 4 more bits in submode 1; then four subframes of the pitch bits, the pitch gain bits, the gain correction
# bits and the shape bits. (lsp indexes, open-loop pitch, pitch coefficient, extra bits, pitch bits, pitch gain bits, correction bits, shape bits of a subframe)
NB_LAYOUT = {1: (3, 1, 1, 4, 0, 0, 0, 0), 2: (3, 1, 0, 0, 0, 5, 0, 16), 3: (3, 0, 0, 0, 7, 5, 1, 20), 4: (3, 0, 0, 0, 7, 5, 1, 35),
             5: (5, 0, 0, 0, 7, 7, 3, 48), 6: (5, 0, 0, 0, 7, 7, 3, 64), 7: (5, 0, 0, 0, 7, 7, 3, 96), 8: (3, 1, 1, 0, 0, 0, 0, 10)}
for _m, (_l, _o, _c, _x, _p, _g, _k, _s) in NB_LAYOUT.items():
    assert 5 + 6 * _l + 7 * _o + 4 * _c + 5 + _x + 4 * (_p + _g + _k + _s) == NB_BITS[_m]


def nb_subframes(m, position, peek):
    """The pitch gain and gain correction indexes of the four subframes of a narrowband frame whose parameters start at position."""
    lsp, olpitch, coef, extra, pitch_bits, gain_bits, correction_bits, shape_bits = NB_LAYOUT[m]
    at = position + 6 * lsp + 7 * olpitch + 4 * coef + 5 + extra
    gains, corrections = [], []
    for _ in range(4):
        if gain_bits:
            gains.append(peek(at + pitch_bits, gain_bits))
        if correction_bits:
            corrections.append(peek(at + pitch_bits + gain_bits, correction_bits))
        at += pitch_bits + gain_bits + correction_bits + shape_bits
    return gains, corrections


def walk(packet, mode, max_frames):
    """The frames libspeex decodes from a packet: [(prefix bits, nb, wb, uwb)], wb and uwb None where
    the frame has no such layer, then why the walk stopped ("end", "terminator", "limit",
    "invalid", "overrun"), in-band requests and stereo requests."""
    total = len(packet) * 8
    position = 0

    def bit(p):
        return (packet[p >> 3] >> (7 - (p & 7))) & 1 if p < total else 0

    def peek(p, count):
        value = 0
        for i in range(count):
            value = (value << 1) | bit(p + i)
        return value

    def read(count):
        nonlocal position
        value = 0
        for i in range(count):
            value = (value << 1) | bit(position + i)
        position += count
        return value

    frames, inband, stereo = [], 0, 0
    while True:
        start = position
        if len(frames) == max_frames:
            return frames, "limit", inband, stereo
        while True:
            if total - position < 5:
                return frames, "end", inband, stereo
            if read(1):
                for layer in range(2):
                    submode = read(3)
                    # nb_decode skips by wb_skip_table {0, 36, 112, 192, 352, 0, 0, 0} and steps back over the 4 bits it has
                    # read, so submode 0 and 5 to 7 make it read the same layer again, until "More than two wideband layers
                    # found. The stream is corrupted." (nb_celp.c, libspeex 1.2.1).
                    if submode == 0 or submode > 4:
                        return frames, "invalid", inband, stereo
                    position += WB_BITS[submode] - 4
                    if layer == 0 and total - position < 5:
                        return frames, "end", inband, stereo
                    if not read(1):
                        break
                else:
                    return frames, "invalid", inband, stereo
            if total - position < 4:
                return frames, "end", inband, stereo
            m = read(4)
            if m == 15:
                return frames, "terminator", inband, stereo
            if m == 14:
                request = read(4)
                inband += 1
                stereo += request == 9
                position += INBAND_BITS[request]
            elif m == 13:
                size = read(4)
                inband += 1
                position += 5 + 8 * size
            elif m > 8:
                return frames, "invalid", inband, stereo
            else:
                break
            if position > total:
                return frames, "overrun", inband, stereo
        prefix = position - 5 - start
        nb_lsp = {role: peek(position + 6 * i, 6) for i, role in enumerate(NB_LSP_ROLES[m])}
        nb_gains = nb_subframes(m, position, peek) if m in NB_LAYOUT else ([], [])
        position += NB_BITS[m] - 5
        layers = []
        high_lsp = []
        for table, present in ((WB_BITS, mode >= 1), (UWB_BITS, mode >= 2)):
            submode = None
            if present and position <= total and total - position > 0 and bit(position):
                read(1)
                submode = read(3)
                if table[submode] < 0:
                    return frames, "invalid", inband, stereo
                high_lsp.append([peek(position, 6), peek(position + 6, 6)] if submode else None)
                position += table[submode] - 4
            else:
                high_lsp.append(None)
            layers.append(submode)
        if position > total:
            return frames, "overrun", inband, stereo
        frames.append((prefix, m, layers[0], layers[1], (nb_lsp, high_lsp[0], high_lsp[1], nb_gains)))


def frame_bits(frame):
    prefix, nb, wb, uwb = frame
    return prefix + NB_BITS[nb] + (WB_BITS[wb] if wb is not None else 0) + (UWB_BITS[uwb] if uwb is not None else 0)


def speexdec_bitrate(frame, mode, rate):
    """The bitrate speexdec -V prints for a frame (SPEEX_GET_BITRATE after decoding it): each layer's
    bits per frame over its own frame duration, an absent wideband layer counted as its 4 header
    bits, at the sampling rate the decoder was set to, halved for each lower band."""
    _, nb, wb, uwb = frame[:4]
    rates = [rate >> mode, rate >> (mode - 1) if mode >= 1 else 0, rate]
    total = rates[0] * NB_BITS[nb] // 160
    if mode >= 1:
        total += rates[1] * (WB_BITS[wb] if wb is not None else 4) // 320
    if mode >= 2:
        total += rate * (UWB_BITS[uwb] if uwb is not None else 4) // 640
    return total


def fmt_decimal(value, digits):
    """A decimal as the report shows it: rounded half to even."""
    from decimal import Decimal, ROUND_HALF_EVEN
    return str(Decimal(repr(value)).quantize(Decimal(1).scaleb(-digits), rounding=ROUND_HALF_EVEN)) if digits else str(round(value))


def plural(count, singular, plural_form):
    return f"{count} {singular if count == 1 else plural_form}"


def share(count, total, singular, plural_form):
    return f"{plural(count, singular, plural_form)} ({fmt_decimal(count * 100.0 / total, 1)}%)"


def is_variable(rates, stated=None):
    """Whether the bitrate is variable by the decision of "Bitrate Mode" (BitrateDistribution.IsVariable): the mode the stream states, else
    whether the units differ in bitrate; stated is True, False or None for none."""
    return stated if stated is not None else len(rates) > 1 and max(rates) > min(rates)


def distribution(statistics, rates, singular, plural_form, stated=None):
    """Bitrate Mode and Bitrate Distribution (BitrateDistribution.cs): ranges of 32 kbps, the last from 32,000 kbps."""
    if not rates:
        return
    statistics["Bitrate Mode"] = ("variable" if stated else "constant") if stated is not None else "unknown" if len(rates) == 1 else "variable" if max(rates) > min(rates) else "constant"
    statistics["Bitrate Distribution"] = None
    bins = {}
    for rate in rates:
        key = min(1000, int(rate // 32))
        bins[key] = bins.get(key, 0) + 1
    for key in sorted(bins):
        name = f"{key * 32} kbps and more" if key == 1000 else f"{key * 32} to {key * 32 + 31} kbps"
        count = bins[key]
        statistics[f"Bitrate Distribution/{name}"] = f"{count} {singular if count == 1 else plural_form} ({round(count * 1000.0 / len(rates)) / 10:.1f}%)"


def speex_expectations(header, packets, positions, gaps=(), cuts=()):
    """What the analyzer reports for a Speex stream.

    header: the header packet's bytes; packets: the audio packets as (offset, bytes, ranges);
    positions: (audio packet index, granule, is end of stream) for each packet that carries a
    granule position; gaps: the indexes of audio packets that follow packets the container lost; cuts: the indexes of audio packets the
    container handed over cut. A packet counts the samples of the frames per packet its header gives, empty or damaged ones included
    (docs/design/samples-definition.md, question 11); one that holds fewer frames than that without a fault counts the frames present
    (question 5); an empty, corrupt or cut packet is lost.
    """
    if len(header) >= 80:
        rate, mode, _, channels = struct.unpack_from("<4i", header, 36)
        nframes = struct.unpack_from("<i", header, 64)[0]
    else:
        rate, mode, channels, nframes = 0, -1, 0, 1
    valid_mode = 0 <= mode <= 2
    frame_size = 160 << mode if valid_mode else 0
    decoded_frames = walked = min(max(nframes, 1), 64)
    per_packet = frame_size * decoded_frames
    has_time = valid_mode and rate > 0

    frames, sizes, counts = [], {}, [{}, {}, {}]
    lsp_counts, pitch_counts = {}, {"Coded Pitch": 0, "Open-Loop Pitch": 0}
    gain_counts, correction_counts = {}, {}
    inband = stereo = total_frames = total_bytes = 0
    ends, coded_so_far, lost = [], 0, 0
    whole_coded = 0
    for number, (offset, data, ranges) in enumerate(packets):
        # The sizes and bitrates cover the packets handed over whole; a cut packet counts in the samples only.
        if number not in cuts:
            sizes[len(data)] = sizes.get(len(data), 0) + 1
            total_bytes += len(data)
        samples, is_lost = per_packet, number in cuts
        if not data or not valid_mode:
            frames.append([])
            is_lost = is_lost or (not data and valid_mode)
            coded_so_far += samples
            whole_coded += 0 if number in cuts else samples
            lost += samples if is_lost else 0
            ends.append(coded_so_far)
            continue
        found, end, requests, stereo_requests = walk(data, mode, walked + 1)
        faulty = end in ("invalid", "overrun")
        if len(found) > walked:
            broken = False
        elif faulty and len(found) == walked:
            broken = False
        else:
            broken = faulty
        found = found[:walked]
        if len(found) < walked and not faulty and number not in cuts:
            samples = frame_size * len(found)
        is_lost = is_lost or broken
        coded_so_far += samples
        whole_coded += 0 if number in cuts else samples
        lost += samples if is_lost else 0
        ends.append(coded_so_far)
        frames.append(found)
        if number in cuts:  # the frame tallies cover the packets handed over whole
            continue
        inband += requests
        stereo += stereo_requests
        total_frames += len(found)
        for frame in found:
            for layer, value in enumerate(frame[1:4]):
                key = value if value is not None else "absent"
                counts[layer][key] = counts[layer].get(key, 0) + 1
            nb_lsp, wb_lsp, uwb_lsp, (pitch_gains, corrections) = frame[4]
            for index in pitch_gains:
                gain_counts[index] = gain_counts.get(index, 0) + 1
            for index in corrections:
                correction_counts[index] = correction_counts.get(index, 0) + 1
            for role, index in nb_lsp.items():
                tally = lsp_counts.setdefault(NB_LSP_NAMES[role], {})
                tally[index] = tally.get(index, 0) + 1
            for layer, high in enumerate((wb_lsp, uwb_lsp)):
                for stage, index in enumerate(high or []):
                    tally = lsp_counts.setdefault(HIGH_LSP_NAMES[layer][stage], {})
                    tally[index] = tally.get(index, 0) + 1
            if frame[1] in (3, 4, 5, 6, 7):
                pitch_counts["Coded Pitch"] += 1
            elif frame[1] in (1, 2, 8):
                pitch_counts["Open-Loop Pitch"] += 1

    coded = coded_so_far
    first_delay = delay = None
    after_gap = False
    last = None
    previous = -1
    for index, granule, is_end in (positions if has_time else []):
        after_gap |= any(previous < g <= index for g in gaps)
        previous = index
        at = ends[index]
        d = at - granule
        if first_delay is None:
            # Only the last position: libspeex's lookahead is assumed.
            first_delay = delay = ENCODER_LOOKAHEAD[mode] if is_end else d
        elif after_gap:
            delay = d
        after_gap = False
        last = (at, granule, is_end)
    trim = 0
    if last and delay is not None and last[2]:
        trim = max(0, last[0] - delay - last[1])
    samples = min(max(coded - max(0, first_delay or 0) - trim, 0), coded) if has_time else 0

    is_variable_mode = False
    statistics = {"Packets": str(len(packets) - len(set(cuts))), "Frames": str(total_frames)}
    if has_time and packets:
        bitrate = lambda size: size * 8.0 * rate / per_packet / 1000
        statistics["Coded Samples"] = plural(coded, "sample", "samples")
        if first_delay is not None:
            statistics["Encoder Delay"] = plural(first_delay, "sample", "samples")
            statistics["End Trimming"] = plural(trim, "sample", "samples")
        statistics["Samples"] = plural(samples, "sample", "samples")
        if lost:
            statistics["Lost Samples"] = plural(lost, "sample", "samples")
        statistics["Duration"] = fmt_decimal(samples / rate, 3) + " s"
        if whole_coded and sizes:
            statistics["Average Bitrate"] = fmt_decimal(total_bytes * 8.0 * rate / whole_coded / 1000, 1) + " kbps"
            statistics["Minimum Bitrate"] = fmt_decimal(bitrate(min(sizes)), 1) + " kbps"
            statistics["Maximum Bitrate"] = fmt_decimal(bitrate(max(sizes)), 1) + " kbps"
            rates = [bitrate(size) for size, count in sorted(sizes.items()) for _ in range(count)]
            stated = True if len(header) >= 80 and struct.unpack_from("<i", header, 28 + 32)[0] == 1 else None
            is_variable_mode = is_variable(rates, stated)
            distribution(statistics, rates, "packet", "packets", stated)
    if packets:
        statistics["Packet Sizes"] = plural(len(sizes), "size", "sizes")
        for size in sorted(sizes):
            text = share(sizes[size], len(packets) - len(set(cuts)), "packet", "packets")
            if has_time:
                text += ", " + fmt_decimal(size * 8.0 * rate / per_packet / 1000, 1) + " kbps"
            statistics[f"Packet Sizes/{plural(size, 'byte', 'bytes')}"] = text
    if valid_mode and total_frames:
        names = [("Narrowband Submodes", NB_BITS, None), ("Wideband Submodes", WB_BITS, "No wideband layer"),
                 ("Ultra-Wideband Submodes", UWB_BITS, "No ultra-wideband layer")]
        for layer, (name, table, absent) in enumerate(names[:mode + 1]):
            statistics[name] = plural(len(counts[layer]), "submode", "submodes")
            for submode in sorted(k for k in counts[layer] if k != "absent"):
                statistics[f"{name}/Submode {submode} ({table[submode]} bits)"] = share(counts[layer][submode], total_frames, "frame", "frames")
            if absent and "absent" in counts[layer]:
                statistics[f"{name}/{absent}"] = share(counts[layer]["absent"], total_frames, "frame", "frames")
    if valid_mode and total_frames and rate > 0:
        # The highest layer each frame holds data for, 1 to 3 (a layer of submode 0 is its header bits alone): the highest reaches half the sample rate where all of the mode's
        # layers are there.
        held = [max((layer + 1 for layer, v in enumerate(frame[1:mode + 2]) if v), default=0) for number, found in enumerate(frames) if number not in cuts for frame in found]
        held = [layers for layers in held if layers]
        if held:
            edge = lambda layers: f"{rate >> (mode - layers + 2)} Hz"
            statistics["Coded Bandwidth"] = None
            statistics["Coded Bandwidth/Lowest"] = edge(min(held))
            statistics["Coded Bandwidth/Most Common"] = edge(max(sorted(set(held)), key=held.count))
            statistics["Coded Bandwidth/Highest"] = edge(max(held))
    if inband:
        statistics["In-band Requests"] = str(inband)
        statistics["Stereo Parameters"] = str(stereo)
    if valid_mode and total_frames:
        for name in NB_LSP_NAMES + HIGH_LSP_NAMES[0] + HIGH_LSP_NAMES[1]:
            tally = lsp_counts.get(name)
            if tally:
                statistics[name] = plural(len(tally), "entry", "entries")
                for index in sorted(tally):
                    statistics[f"{name}/Index {index}"] = share(tally[index], sum(tally.values()), "frame", "frames")
        for name, tally in (("Pitch Gain Index", gain_counts), ("Gain Correction Index", correction_counts)):
            if tally:
                statistics[name] = plural(len(tally), "entry", "entries")
                for index in sorted(tally):
                    statistics[f"{name}/Index {index}"] = share(tally[index], sum(tally.values()), "subframe", "subframes")
        used = {k: v for k, v in pitch_counts.items() if v}
        if used:
            statistics["Pitch Coding"] = plural(len(used), "coding", "codings")
            for name in ("Coded Pitch", "Open-Loop Pitch"):
                if name in used:
                    statistics[f"Pitch Coding/{name}"] = share(used[name], sum(used.values()), "frame", "frames")

    info = None if len(header) < 80 else {
        "codec": f"Speex {MODE_NAMES[mode].lower()}" if valid_mode else "Speex",
        "sample_rate": max(0, rate),
        "channels": min(max(channels, 1), 2),
        # Speex codes one channel, or two as intensity stereo, which decodes to left and right.
        "channel_layout": ["front center"] if channels <= 1 else ["front left", "front right"],
        "samples": samples,
        "lost_samples": lost if has_time else 0,
        "duration": samples / rate if has_time else 0,
        "average_bitrate": total_bytes * 8.0 * rate / whole_coded / 1000 if has_time and whole_coded else None,
        "is_vbr": is_variable_mode,
    }
    return {
        "packets": [[offset, len(data)] + ([list(r) for r in ranges] if len(ranges) > 1 else []) for offset, data, ranges in packets],
        "frames": [[[f[1], f[2], f[3], f[0]] for f in found] for found in frames],
        "statistics": statistics if packets else None,
        "stream_info": info,
    }


def speexdec_samples(pages, packet_frames, header, packet_count_before=0):
    """The samples speexdec 1.2.1 writes for a stream, per channel (speexdec.c main): for each page,
    skip_samples = page_nb_packets * frame_size * nframes - (granule - last granule), negated on
    the end-of-stream page; the first audio packet of a page loses skip_samples + the decoder's
    lookahead where that is positive, and the last packet of the end-of-stream page is cut to
    nframes * frame_size + skip_samples + lookahead.

    pages: (granule, number of packets that end on the page, end of stream) of the stream's pages;
    packet_frames: per packet of the stream, header packets included, the frames speexdec decodes
    (None for header packets)."""
    mode = struct.unpack_from("<i", header, 40)[0]
    nframes = max(1, struct.unpack_from("<i", header, 64)[0])
    frame_size = 160 << mode
    lookahead = DECODER_LOOKAHEAD[mode]
    total, last_granule, index = 0, 0, 0
    for granule, count, eos in pages:
        skip = count * frame_size * nframes - (granule - last_granule) if granule > 0 else 0
        if granule > 0 and eos:
            skip = -skip
        last_granule = granule
        packet_no = 0
        for _ in range(count):
            frames = packet_frames[index]
            index += 1
            if frames is None:
                continue
            packet_no += 1
            for j in range(min(frames, nframes)):
                size = frame_size
                if packet_no == 1 and j == 0 and skip > 0:
                    size -= skip + lookahead
                if packet_no == count and skip < 0:
                    size = min(max(nframes * frame_size + skip + lookahead - j * frame_size, 0), frame_size)
                total += max(size, 0)
    return total
