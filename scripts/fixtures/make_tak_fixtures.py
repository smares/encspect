#!/usr/bin/env python3
"""Writes the hand-built TAK fixtures in tests/fixtures/tak (built-*.tak) from the committed external-preset-p2.tak, which Takc.exe 2.3.3 wrote
(docs/design/tak-optimfrog-headers.md, "Hand-built"). The objects and frames are the encoder's; only the bytes around them are written here: a failing CRC-24, a cut
file, an object that runs past the data, a missing End object, an unknown object, a sync-like object, a stream info that is not first, a missing last frame info, bytes after
the last frame and an ID3v2 tag before the stream ID. The manifests come from tak_model.py, which reads takStream.pas and not the analyzer.

    python3 scripts/fixtures/make_tak_fixtures.py
"""

import hashlib
import json
import pathlib
import struct

import tak_model as m

ROOT = pathlib.Path(__file__).resolve().parents[2]
OUT = ROOT / "tests" / "fixtures" / "tak"
SOURCE = OUT / "external-preset-p2.tak"
SCRIPT = "scripts/fixtures/make_tak_fixtures.py"


def objects_of(base):
    """The objects of the source as (id, bytes) and the offset where the audio starts."""
    entries, audio = m.walk(base)
    return [(o["id"], base[o["offset"]:o["end"]]) for o in entries], audio


def build(parts, audio_bytes):
    return b"tBaK" + b"".join(parts) + audio_bytes


def with_crc_flipped(data):
    """The object with its CRC-24 (the last 3 bytes) changed."""
    return data[:-3] + bytes(b ^ 0x5A for b in data[-3:])


def id3v2():
    frame = b"TIT2" + struct.pack(">I", 6) + bytes(2) + b"\x00Song\x00"
    size = len(frame)
    return b"ID3\x03\x00\x00" + bytes([(size >> 21) & 127, (size >> 14) & 127, (size >> 7) & 127, size & 127]) + frame


def header(object_id, size, reserved=0):
    return struct.pack("<I", object_id | (reserved << 7) | (size << 8))


class BitWriter:
    """The bit structures of takStream.pas: items start at the least significant bits."""

    def __init__(self):
        self.bits = []

    def put(self, value, count):
        self.bits.extend((value >> i) & 1 for i in range(count))

    def bytes(self):
        out = bytearray((len(self.bits) + 7) // 8)
        for i, bit in enumerate(self.bits):
            out[i // 8] |= bit << (i % 8)
        return bytes(out)


def with_crc(data):
    return data + m.crc24(data).to_bytes(3, "little")


def metadata_object(object_id, data):
    body = with_crc(data)
    return header(object_id, len(body)) + body


def coded_channel(writer, samples, bits):
    """One channel's data (docs/design/tak-format.md, sections 3 to 5): no wasted bits, the first sample as it is, difference order 1, one subframe without
    prediction and one unpartitioned residual block in mode 35, whose codes of fewer than 2^19 are written plain."""
    writer.put(0, 1)
    writer.put(samples[0] & ((1 << bits) - 1), bits)
    writer.put(1, 2)
    writer.put(0, 3)
    writer.put(0, 1)
    writer.put(0, 1)
    writer.put(35, 6)
    k, t = 19, 11 << 15
    for previous, sample in zip(samples, samples[1:]):
        difference = sample - previous
        code = 2 * difference if difference >= 0 else -2 * difference - 1
        assert code < 1 << k
        writer.put(code, k)
        if code >= t:
            writer.put(0, 1)


def confined(value, bits):
    return ((value + (1 << (bits - 1))) & ((1 << bits) - 1)) - (1 << (bits - 1))


def out_of_range(bits):
    """(the file, the MD5 of the samples a decoder writes): a stereo file of one frame of 1,000 samples at 8,000 Hz whose two channels each hold four values
    beyond the depth, which no encoder writes, and whose MD5 object holds the MD5 of the low bits."""
    count, rate, size_type = 1000, 8000, 3
    high = 1 << (bits - 1)
    channels = [[(i % 50) - 20 for i in range(count)], [15 - (i % 35) for i in range(count)]]
    for i, value in enumerate([high - 1, high, high + 5, -high, -high - 1, -high - 7]):
        channels[0][200 + i] = value
        channels[1][600 + i] = value
    info = BitWriter()
    for value, width in ((2, 6), (2, 4), (size_type, 4), (count, 35), (0, 3), (rate - 6000, 18), (bits - 8, 5), (1, 4), (0, 1)):
        info.put(value, width)
    md5, canonical = hashlib.md5(), hashlib.md5()
    for pair in zip(*channels):
        for value in pair:
            low = confined(value, bits)
            signed = (low & ((1 << bits) - 1)).to_bytes(bits // 8, "little")
            md5.update(bytes([low + 128]) if bits == 8 else signed)
            canonical.update(signed)

    body = BitWriter()
    for channel in channels:
        coded_channel(body, channel, bits)
    body.put(0, 1)
    body.put(0, 3)
    # The frame header: sync, the flags of a last frame and an info frame, the frame number, the sample count, the stream info and its own zero bits.
    head = BitWriter()
    for value, width in ((0xA0FF, 16), (1, 1), (1, 1), (0, 1), (0, 21), (count - 1, 14), (0, 2)):
        head.put(value, width)
    head.bits.extend(info.bits)
    head.put(0, 1)
    head.put(0, 5)
    frame = with_crc(head.bytes()) + with_crc(body.bytes())
    version = bytes([3, 3, 2, 2])
    last = (0).to_bytes(5, "little") + len(frame).to_bytes(3, "little")
    parts = [metadata_object(1, info.bytes()), metadata_object(7, last), metadata_object(4, version), metadata_object(6, md5.digest()), header(0, 0)]
    return build(parts, frame), canonical.hexdigest()


def cases():
    base = SOURCE.read_bytes()
    objects, audio = objects_of(base)
    audio_bytes = base[audio:]
    by_id = {i: b for i, b in objects}
    order = [i for i, _ in objects]
    stream_info, last_frame, encoder_info, wave_data, end = by_id[1], by_id[7], by_id[4], by_id[3], by_id[0]

    def make(replacements=None, drop=(), extra_before_end=b"", cut=None, tail=b"", sequence=None, keep_end=True, prefix=b""):
        parts = []
        for i in (sequence or order):
            if i in drop or (i == 0 and not keep_end):
                continue
            body = (replacements or {}).get(i, by_id[i])
            parts.append(extra_before_end + body if i == 0 else body)
        data = prefix + build(parts, audio_bytes) + tail
        return data if cut is None else data[:cut]

    wave_at = 4 + len(stream_info) + len(last_frame) + len(encoder_info)
    sync_like = header(127, 160, reserved=1) + bytes(160)
    unknown = header(20, 10) + bytes(10)
    # The stored header's fmt chunk made extensible, stating 12 valid bits of 16; the wave data object and the RIFF size are written anew.
    head_size = int.from_bytes(wave_data[4:7], "little")
    wav, footer = wave_data[10:10 + head_size], wave_data[10 + head_size:-3]
    at = wav.index(b"fmt ") + 8
    extensible = struct.pack("<H", 0xFFFE) + wav[at + 2:at + 16] + struct.pack("<HHI", 22, 12, 3) + bytes.fromhex("0100000000001000800000aa00389b71")
    wav = b"RIFF" + struct.pack("<I", struct.unpack_from("<I", wav, 4)[0] + 24) + wav[8:at - 4] + struct.pack("<I", 40) + extensible + wav[at + 16:]
    fewer_valid = metadata_object(3, len(wav).to_bytes(3, "little") + wave_data[7:10] + wav + footer)

    return {
        "built-valid-bits-12": (make({3: fewer_valid}), "the stored WAV header's fmt chunk is made extensible and states 12 valid bits of 16"),
        "built-crc-stream-info": (make({1: with_crc_flipped(stream_info)}), "the CRC-24 of the stream info changed"),
        "built-crc-encoder-info": (make({4: with_crc_flipped(encoder_info)}), "the CRC-24 of the encoder info changed"),
        "built-crc-last-frame-info": (make({7: with_crc_flipped(last_frame)}), "the CRC-24 of the last frame info changed, so there is no declared end"),
        "built-cut-metadata": (make(cut=wave_at + 30), "the data ends 30 bytes into the wave data object"),
        "built-cut-audio": (make(cut=len(base) - 1000), "the last 1000 bytes of the audio are missing"),
        "built-object-past-data": (make({3: header(3, 1_000_000) + wave_data[4:]}), "the wave data object states 1,000,000 bytes"),
        "built-end-missing": (make(keep_end=False), "the End object is removed, so the first frame follows the last object"),
        "built-sync-like-object": (make(extra_before_end=sync_like), "an object with ID 127 and the reserved bit set before the End object: its bytes begin FF A0 but are no frame header"),
        "built-unknown-object": (make(extra_before_end=unknown), "an object with ID 20 before the End object"),
        "built-stream-info-not-first": (make(sequence=[3, 1, 7, 4, 0]), "the wave data object comes before the stream info"),
        "built-no-last-frame-info": (make(drop=(7,)), "the last frame info is removed, so there is no declared end"),
        "built-data-after-frames": (make(tail=b"these bytes are no tag at all"), "29 bytes after the last frame that are no tag"),
        "built-id3v2-before": (make(prefix=id3v2()), "an ID3v2.3 tag before the stream ID"),
    }


def main():
    built = cases()
    digests = {}
    for bits, name in ((16, "built-samples-out-of-range-16"), (8, "built-samples-out-of-range-8")):
        data, digests[name] = out_of_range(bits)
        built[name] = (data, f"one stereo frame of {bits}-bit audio written by this script whose two channels each hold four values beyond the depth, which no encoder writes; a decoder writes their low {bits} bits, sign-extended, which the MD5 object is of")
    for name, (data, what) in built.items():
        (OUT / f"{name}.tak").write_bytes(data)
        source = "nothing: written by the script" if name.startswith("built-samples") else SOURCE.name
        extra = {"built": {"from": source, "script": SCRIPT, "change": what}}
        if name.startswith(("built-samples", "built-valid-bits")):
            extra["description"] = what[0].upper() + what[1:] + "."
        result = m.manifest(data, extra)
        if name in digests:
            result["decoded_samples"] = 1000
            # The decoders' canonical layout is signed, at 8 bits too (tak_decoded.py); the MD5 object is over WAVE's unsigned bytes.
            result["decoded_pcm_md5"] = digests[name]
        elif name.startswith("built-valid-bits"):
            # The frames are the source's, so the samples are.
            original = json.loads((OUT / SOURCE.name.replace(".tak", ".expected.json")).read_text(encoding="utf-8"))
            result["decoded_samples"], result["decoded_pcm_md5"] = original["decoded_samples"], original["decoded_pcm_md5"]
        (OUT / f"{name}.expected.json").write_text(json.dumps(result, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
        (OUT / f"{name}.tak.provenance.json").write_text(json.dumps({"source": f"written by {SCRIPT}" if name.startswith("built-samples") else f"{SOURCE.name} changed by {SCRIPT}", "change": what, "size": len(data)}, indent=1) + "\n", encoding="utf-8")
    print(f"Wrote {len(built)} files into {OUT}")


if __name__ == "__main__":
    main()
