#!/usr/bin/env python3
"""Writes WMA fixtures with a cut media object and with damage from committed Windows files (docs/design/samples-definition.md, "Lost samples").

    python3 make_wma_damaged_variants.py <fixtures folder>

Each file is a committed Windows file with bytes of its Data Object changed, or one packet of it removed with the stated sizes and counts made right
(the other counts and sizes stay the source's, so the findings that follow are the container's or the codec's). The first four:

- derived-windows-wma92-stereo-44k-128-object-cut.asf: external-windows-wma92-cbr-stereo-44k-128.wma cut 2,500 bytes into its last media object.
- derived-windows-wma92lossless-stereo-44k-16-object-cut.asf: external-windows-wma92lossless-stereo-44k-16.wma cut 6,000 bytes into its last media object.
- derived-windows-wma92-stereo-44k-128-damaged.asf: the same standard file with 300 bytes of its fifth media object overwritten with 0xFF from byte 1,000 on.
- derived-windows-wma92lossless-stereo-44k-16-damaged.asf: the same Lossless file with the sequence number of its seventh media object changed, so that a
  packet seems to be lost.

and the cases that Microsoft's decoder was run on (docs/development.md, "Damaged input"): a media object lost (its packet removed, the later
objects keep their numbers), a media object short (its last bytes made padding, so the next object cuts it off), a changed sequence number and
frames damaged (bytes overwritten with 0xFF where a frame's header or its first bits lie), for a standard, a Professional and a Lossless
file. Not encoders' output. The bytes are deterministic. `--probes <fixtures> <folder>` writes the larger exploration set that run 46742264741 used to find the rules (not committed). The
`lost` probes of that run were written before the sizes and counts were made right, so their bytes differ from today's; the outcomes of the Windows decoder are the same.
"""

import hashlib
import json
import pathlib
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
import asf_model  # noqa: E402

STANDARD = "external-windows-wma92-cbr-stereo-44k-128.wma"
BUFFERLESS = "external-windows-wma92-cbr-stereo-44k-128-bufferless.wma"
LOSSLESS = "external-windows-wma92lossless-stereo-44k-16.wma"
PRO = "external-windows-wma10pro-cbr-stereo-44k-128.wma"
LOSSLESS_LONG = "external-windows-wma92lossless-stereo-44k-16-latency-enc100.wma"
PRO_LONG = "external-windows-wma10pro-cbr-stereo-44k-256.wma"
PRO_LOW_RATE = "external-windows-wma10pro-cbr-32k-sangle.wma"
PRO_LOW_RATE_DRUMS = "external-windows-wma10pro-cbr-32k-vdrums.wma"
VOICE8 = "external-windows-wmavoice-cbr-mono-8k-5-speech.wma"
VOICE16 = "external-windows-wmavoice-cbr-mono-16k-16-speech.wma"


def objects(raw):
    return asf_model.parse(raw)["media_objects"]


def cut_standard(raw):
    start = objects(raw)[-1][4][0][0]
    return raw[:start + 2500]


def cut_lossless(raw):
    start = objects(raw)[-1][4][0][0]
    return raw[:start + 6000]


def packets(raw):
    return asf_model.parse(raw)["packets"]


def lose_packet(raw, index):
    """The packet of the media object index removed, and the stated sizes and counts made right (the file size, the Data Object's size and
    the packet counts): the later objects keep their numbers, so the objects' numbers (and a Professional or Lossless stream's sequence
    numbers) skip one, and nothing else about the file is damaged."""
    model = asf_model.parse(raw)
    start, size = model["packets"][index][:2]
    data = bytearray(raw[:start] + raw[start + size:])
    properties = next(o for o in model["header_objects"] if o[0] == "File Properties Object")[1]
    data_object = next(o for o in model["objects"] if o[0] == "Data Object")[1]
    packets = int.from_bytes(data[properties + 56:properties + 64], "little") - 1
    data[properties + 56:properties + 64] = packets.to_bytes(8, "little")
    data[properties + 40:properties + 48] = len(data).to_bytes(8, "little")
    object_size = int.from_bytes(data[data_object + 16:data_object + 24], "little") - size
    data[data_object + 16:data_object + 24] = object_size.to_bytes(8, "little")
    data[data_object + 40:data_object + 48] = packets.to_bytes(8, "little")
    return bytes(data)


def lose_packets(raw, index, count):
    """count packets removed from index on, one after the other (a loss of a multiple of 16 packets leaves a Professional or Lossless stream's 4-bit sequence numbers lined up)."""
    for _ in range(count):
        raw = lose_packet(raw, index)
    return raw


def cut_after(raw, count):
    """The file's first count packets with the headers as they are: a file cut short at the end of a packet."""
    start, size = packets(raw)[count - 1][:2]
    return raw[:start + size]


def shorten_object(raw, index, count):
    """The last count bytes of the media object's payload become padding: the packet keeps its size, the object arrives short and the
    next object's first payload cuts it off (the Source Reader and the decoder get it flagged incomplete). A padding length of one byte
    becomes two (one byte of the packet's own padding makes room)."""
    start, size = packets(raw)[index][:2]
    out = bytearray(raw)
    assert out[start] == 0x82 and out[start + 3] & 0x67 == 0
    width = (0, 1, 2, 4)[(out[start + 3] >> 3) & 3]
    assert width in (1, 2)
    padding = int.from_bytes(out[start + 5:start + 5 + width], "little")
    if width == 1:
        assert padding >= 1
        out[start + 3] = (out[start + 3] & ~0x18) | 0x10
        end = start + size - 1
        del out[end]
        out[start + 5:start + 6] = (padding - 1 + count).to_bytes(2, "little")
    else:
        out[start + 5:start + 7] = (padding + count).to_bytes(2, "little")
    return bytes(out)


def cut_last(raw, count):
    start = objects(raw)[-1][4][0][0]
    return raw[:start + count]


def overwrite(raw, index, offset, count, value=0xFF):
    start = objects(raw)[index][4][0][0]
    out = bytearray(raw)
    out[start + offset:start + offset + count] = bytes([value]) * count
    return bytes(out)


def set_sequence(raw, index, delta):
    start = objects(raw)[index][4][0][0]
    out = bytearray(raw)
    out[start] = (out[start] & 0x0F) | (((out[start] >> 4) + delta) & 15) << 4
    return bytes(out)


def damage_standard(raw):
    start = objects(raw)[4][4][0][0]
    out = bytearray(raw)
    out[start + 1000:start + 1300] = b"\xff" * 300
    return bytes(out)


def damage_lossless(raw):
    start = objects(raw)[6][4][0][0]
    out = bytearray(raw)
    out[start] = (out[start] & 0x0F) | (((out[start] >> 4) + 5) & 15) << 4
    return bytes(out)


VARIANTS = [
    ("derived-windows-wma92-stereo-44k-128-object-cut", STANDARD, cut_standard,
     "external-windows-wma92-cbr-stereo-44k-128.wma cut 2,500 bytes into its last media object: the container hands the cut object over, flagged cut."),
    ("derived-windows-wma92lossless-stereo-44k-16-object-cut", LOSSLESS, cut_lossless,
     "external-windows-wma92lossless-stereo-44k-16.wma cut 6,000 bytes into its last media object: the container hands the cut object over, flagged cut."),
    ("derived-windows-wma92-stereo-44k-128-damaged", STANDARD, damage_standard,
     "external-windows-wma92-cbr-stereo-44k-128.wma with 300 bytes of its fifth media object overwritten with 0xFF from byte 1,000 on."),
    ("derived-windows-wma92lossless-stereo-44k-16-damaged", LOSSLESS, damage_lossless,
     "external-windows-wma92lossless-stereo-44k-16.wma with the sequence number of its seventh media object changed, so that a packet seems to be lost."),
    ("derived-windows-wma92-stereo-44k-128-object-lost", STANDARD, lambda raw: lose_packet(raw, 2),
     "external-windows-wma92-cbr-stereo-44k-128.wma without the packet of its third media object: the later objects keep their numbers."),
    ("derived-windows-wma92-stereo-44k-128-bufferless-object-lost", BUFFERLESS, lambda raw: lose_packet(raw, 8),
     "external-windows-wma92-cbr-stereo-44k-128-bufferless.wma, a stream without the bit reservoir, without the packet of its ninth media object: the later objects keep their numbers."),
    ("derived-windows-wma92-stereo-44k-128-reservoir-object-lost", STANDARD, lambda raw: lose_packet(raw, 3),
     "external-windows-wma92-cbr-stereo-44k-128.wma without the packet of its fourth media object: the bit reservoir holds a whole frame before the gap."),
    ("derived-windows-wma92-stereo-44k-128-reservoir-object-short", STANDARD, lambda raw: shorten_object(raw, 3, 1000),
     "external-windows-wma92-cbr-stereo-44k-128.wma with the last 1,000 bytes of its fourth media object made padding: the bit reservoir holds a whole frame before the gap."),
    ("derived-windows-wma92-stereo-44k-128-object-short", STANDARD, lambda raw: shorten_object(raw, 6, 1000),
     "external-windows-wma92-cbr-stereo-44k-128.wma with the last 1,000 bytes of its seventh media object made padding: the next object cuts it off."),
    ("derived-windows-wma92-stereo-44k-128-header-damaged", STANDARD, lambda raw: overwrite(raw, 2, 20, 4),
     "external-windows-wma92-cbr-stereo-44k-128.wma with 4 bytes of its third media object overwritten with 0xFF from byte 20 on: the frame that goes on from the object before."),
    ("derived-windows-wma10pro-stereo-44k-128-object-lost", PRO, lambda raw: lose_packet(raw, 2),
     "external-windows-wma10pro-cbr-stereo-44k-128.wma without the packet of its third media object: the later objects keep their numbers and the sequence numbers skip one."),
    ("derived-windows-wma10pro-32k-object-lost", PRO_LOW_RATE, lambda raw: lose_packet(raw, 3),
     "external-windows-wma10pro-cbr-32k-sangle.wma without the packet of its fourth media object: in the 32 kbit/s mode the frames after the gap wait for the next superframe header."),
    ("derived-windows-wma10pro-32k-cut-end", PRO_LOW_RATE_DRUMS, lambda raw: cut_after(raw, 2),
     "external-windows-wma10pro-cbr-32k-vdrums.wma cut after its second packet: the headers' counts and sizes show that audio is missing, and the last packet ends in a frame it does not finish."),
    ("derived-windows-wma10pro-stereo-44k-128-object-short", PRO, lambda raw: shorten_object(raw, 7, 1000),
     "external-windows-wma10pro-cbr-stereo-44k-128.wma with the last 1,000 bytes of its eighth media object made padding: the next object cuts it off."),
    ("derived-windows-wma10pro-stereo-44k-128-sequence-changed", PRO, lambda raw: set_sequence(raw, 7, 5),
     "external-windows-wma10pro-cbr-stereo-44k-128.wma with the sequence number of its eighth media object changed, so that a packet seems to be lost."),
    ("derived-windows-wma10pro-stereo-44k-128-header-damaged", PRO, lambda raw: overwrite(raw, 2, 20, 4),
     "external-windows-wma10pro-cbr-stereo-44k-128.wma with 4 bytes of its third media object overwritten with 0xFF from byte 20 on: the frame that goes on from the object before."),
    ("derived-windows-wma92lossless-stereo-44k-16-object-lost", LOSSLESS, lambda raw: lose_packet(raw, 2),
     "external-windows-wma92lossless-stereo-44k-16.wma without the packet of its third media object: the later objects keep their numbers and the sequence numbers skip one."),
    ("derived-windows-wma92lossless-stereo-44k-16-object-short", LOSSLESS, lambda raw: shorten_object(raw, 12, 1000),
     "external-windows-wma92lossless-stereo-44k-16.wma with the last 1,000 bytes of its thirteenth media object made padding: the next object cuts it off."),
    ("derived-windows-wma92lossless-stereo-44k-16-header-damaged", LOSSLESS, lambda raw: overwrite(raw, 2, 20, 4),
     "external-windows-wma92lossless-stereo-44k-16.wma with 4 bytes of its third media object overwritten with 0xFF from byte 20 on: the frame that goes on from the object before."),
    ("derived-windows-wma92lossless-stereo-44k-16-objects-lost-16", LOSSLESS_LONG, lambda raw: lose_packets(raw, 2, 16),
     "external-windows-wma92lossless-stereo-44k-16-latency-enc100.wma without the packets of its third to eighteenth media objects: the later objects keep their numbers, and the 4-bit sequence numbers line up again after the loss."),
    ("derived-windows-wma10pro-stereo-44k-256-objects-lost-16", PRO_LONG, lambda raw: lose_packets(raw, 1, 16),
     "external-windows-wma10pro-cbr-stereo-44k-256.wma without the packets of its second to seventeenth media objects: the later objects keep their numbers, and the 4-bit sequence numbers line up again after the loss."),
    ("derived-windows-wmavoice-mono-8k-5-speech-object-lost", VOICE8, lambda raw: lose_packet(raw, 6),
     "external-windows-wmavoice-cbr-mono-8k-5-speech.wma without the packet of its seventh media object: the later objects keep their numbers."),
    ("derived-windows-wmavoice-mono-8k-5-speech-object-short", VOICE8, lambda raw: shorten_object(raw, 6, 100),
     "external-windows-wmavoice-cbr-mono-8k-5-speech.wma with the last 100 bytes of its seventh media object made padding: the next object cuts it off."),
    ("derived-windows-wmavoice-mono-8k-5-speech-object-cut", VOICE8, lambda raw: cut_last(raw, 100),
     "external-windows-wmavoice-cbr-mono-8k-5-speech.wma cut 100 bytes into its last media object."),
    ("derived-windows-wmavoice-mono-8k-5-speech-damaged", VOICE8, lambda raw: overwrite(raw, 6, 60, 40),
     "external-windows-wmavoice-cbr-mono-8k-5-speech.wma with 40 bytes of its seventh media object overwritten with 0xFF from byte 60 on."),
    ("derived-windows-wmavoice-mono-16k-16-speech-object-lost", VOICE16, lambda raw: lose_packet(raw, 6),
     "external-windows-wmavoice-cbr-mono-16k-16-speech.wma without the packet of its seventh media object: the later objects keep their numbers."),
    ("derived-windows-wmavoice-mono-16k-16-speech-object-short", VOICE16, lambda raw: shorten_object(raw, 6, 300),
     "external-windows-wmavoice-cbr-mono-16k-16-speech.wma with the last 300 bytes of its seventh media object made padding: the next object cuts it off."),
    ("derived-windows-wmavoice-mono-16k-16-speech-object-cut", VOICE16, lambda raw: cut_last(raw, 300),
     "external-windows-wmavoice-cbr-mono-16k-16-speech.wma cut 300 bytes into its last media object."),
    ("derived-windows-wmavoice-mono-16k-16-speech-damaged", VOICE16, lambda raw: overwrite(raw, 6, 100, 80),
     "external-windows-wmavoice-cbr-mono-16k-16-speech.wma with 80 bytes of its seventh media object overwritten with 0xFF from byte 100 on."),
    ("derived-windows-wma92lossless-stereo-44k-16-two-damages", LOSSLESS, lambda raw: overwrite(set_sequence(raw, 3, 5), 12, 20, 4),
     "external-windows-wma92lossless-stereo-44k-16.wma with the sequence number of its fourth media object changed and 4 bytes of its thirteenth overwritten with 0xFF from byte 20 on: two losses in one file."),
    ("derived-windows-wma92lossless-stereo-44k-16-sequence-late", LOSSLESS, lambda raw: set_sequence(raw, 8, 5),
     "external-windows-wma92lossless-stereo-44k-16.wma with the sequence number of its ninth media object changed, a packet that holds no seekable frame: the decoder waits for the next packet that does."),
    ("derived-windows-wma92lossless-stereo-44k-16-frame-damaged", LOSSLESS, lambda raw: overwrite(raw, 2, 1000, 300),
     "external-windows-wma92lossless-stereo-44k-16.wma with 300 bytes of its third media object overwritten with 0xFF from byte 1,000 on: a frame that decodes to values past the sample size."),
]


# Exploration set for Microsoft's decoder: every kind at two objects of each base ("probes", not committed as fixtures).
PROBE_BASES = {"std": (STANDARD, 9), "pro": (PRO, 10), "lossless": (LOSSLESS, 15)}


def probes():
    out = []
    for key, (source, count) in PROBE_BASES.items():
        for j in (2, count - 3):
            out.append((f"probe-{key}-lost-{j}", source, lambda raw, j=j: lose_packet(raw, j)))
            out.append((f"probe-{key}-lost2-{j}", source, lambda raw, j=j: lose_packet(lose_packet(raw, j), j)))
            for n in (1000, 3000):
                out.append((f"probe-{key}-short-{j}-{n}", source, lambda raw, j=j, n=n: shorten_object(raw, j, n)))
            for b, n in ((20, 4), (1000, 300), (3000, 40)):
                out.append((f"probe-{key}-corrupt-{j}-{b}", source, lambda raw, j=j, b=b, n=n: overwrite(raw, j, b, n)))
            if key != "std":
                out.append((f"probe-{key}-seq-{j}", source, lambda raw, j=j: set_sequence(raw, j, 5)))
    return out


def provenance(name, source, description, data, source_provenance):
    # The one variant Windows was not run on.
    decoded = "" if name.endswith("32k-cut-end") else " (decoded by Windows in run " + ("51057015768" if name.endswith("bufferless-object-lost") else "51063797803" if "reservoir-object" in name else "46820398909" if name.endswith("sequence-late") else "46811465897" if name.endswith("two-damages") else "48231841678" if name.endswith("objects-lost-16") else "46788211560" if "wmavoice" in name or name.endswith("lossless-stereo-44k-16-header-damaged") else "46756034959") + " of windows-wma-decode.yml)"
    return {
        "description": description + " Not an encoder's output" + decoded + ".",
        "bytes": len(data),
        "sha256": hashlib.sha256(data).hexdigest(),
        "reproducible": True,
        "note": "Written by the script from the committed source; running it again gives the same bytes.",
        "derived": {
            "from": source,
            "tool": "scripts/fixtures/windows/make_wma_damaged_variants.py",
            "note": "Not an encoder's output: the source's bytes with a cut or damage added.",
            "source": {k: x for k, x in source_provenance.items() if k not in ("description", "bytes", "sha256", "note", "derived", "reproducible")},
        },
    }


def main():
    if len(sys.argv) not in (2, 4):
        print(__doc__)
        return 2
    if sys.argv[1] == "--probes":
        folder = pathlib.Path(sys.argv[2])
        target = pathlib.Path(sys.argv[3])
        target.mkdir(parents=True, exist_ok=True)
        for name, source, build in probes():
            (target / (name + ".asf")).write_bytes(build((folder / source).read_bytes()))
        print(len(probes()), "probes")
        return 0
    folder = pathlib.Path(sys.argv[1])
    for name, source, build, description in VARIANTS:
        data = build((folder / source).read_bytes())
        (folder / (name + ".asf")).write_bytes(data)
        source_record = json.loads((folder / (source[:-4] + ".provenance.json")).read_text(encoding="utf-8"))
        record = provenance(name, source, description, data, source_record)
        (folder / (name + ".provenance.json")).write_text(json.dumps(record, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
        print(f"{name}: {len(data)} bytes")
    return 0


if __name__ == "__main__":
    sys.exit(main())
