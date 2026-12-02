#!/usr/bin/env python3
"""Writes the hand-built Vorbis streams that once broke the walk or the decoder (the independent review of the Vorbis decoder), into tests/fixtures/fuzz as .bin files that
FuzzRegressionTests analyzes within 20 s each and crosscheck_vorbis_pcm.py also compares with libvorbis:

- vorbis-residue-book-without-dimensions.bin: a residue pass whose book has lookup type 2 and 0 dimensions (the walk divided by zero);
- vorbis-two-mappings-different-muxes.bin: two mappings that mux the two channels differently, with a residue of type 2 (the decoder took the first mapping's bundles);
- vorbis-partitions-without-books-255-channels.bin: one class word naming 65,535 partitions in 255 channels and eight passes whose book reads nothing (the walk's cost was not
  bounded by the packet's bytes);
- vorbis-setup-states-millions-of-entries-chained.bin: 64 chained streams whose 218-byte setup headers each state a codebook of 4,194,302 entries (the tables cost 0.37 s each);
- vorbis-setup-codebooks-past-the-entry-bound.bin: a setup header of 768 KiB whose two codebooks of 6,291,456 entries each (12,582,912 in all) pass the 8 Mi entries the analyzer
  takes in a setup, though the header is large enough to pay for them by the byte (libvorbis accepts both books, with the stack its table building needs);
- vorbis-setup-codebooks-at-the-entry-bound.bin and vorbis-setup-codebooks-one-past-the-entry-bound.bin: two books that state 2^23 and 2^23 + 1 entries in all, the first decoded and the
  second not (the bound counts with ">", as the test holds);
- vorbis-setup-lookup-values-at-the-bound.bin and vorbis-setup-lookup-values-one-past-the-bound.bin: setups of about 1 MiB whose two codebooks hold 2^23 and 2^23 + 1 lookup values in
  all, the first decoded and the second refused with vorbis.setup-too-large (the multiplicands cost 4 bytes each, so a header could ask for 32 bytes for each byte of the file).

    make_vorbis_stress_fixtures.py [--check]
"""

import pathlib
import random
import sys

import ogg_model
import vorbis_opus_model as v

OUT = pathlib.Path(__file__).resolve().parents[2] / "tests" / "fixtures" / "fuzz"


def pages(serial, packets, granules, cuts):
    return b"".join(ogg_model.page(p.serial, p.sequence, p.granule, p.flags, p.lacing, p.body)[0] for p in ogg_model.pages_for(serial, packets, granules, cuts))


def dimensionless():
    def books(w):
        w.put(1, 8)
        v.codebook(w, 1, [1, 1], lookup=(1, 0.0, 1.0, 1, 0, [0, 1]))
        v.codebook(w, 0, [1, 1], lookup=(2, 0.0, 1.0, 1, 0, []))

    def residues(w):
        w.put(0, 6)
        w.put(1, 16)
        w.put(0, 24); w.put(64, 24); w.put(15, 24)
        w.put(0, 6); w.put(0, 8)
        w.put(1, 3); w.put(0, 1)
        w.put(1, 8)

    setup = v.vorbis_setup(1, books=books, residues=residues)
    audio = []
    for _ in range(8):
        w = v.BitWriter(); w.put(0, 1); w.put(0, 1)
        w.put(1, 1); w.put(100, 8); w.put(100, 8)
        audio.append(w.bytes() + bytes([0x55]) * 8)
    packets = [v.vorbis_identification(1, 44100, (8, 11), (0, 0, 0)), v.vorbis_comment_header(b"test", []), setup] + audio
    return pages(7, packets, [0, 0, 0] + [128 * i for i in range(len(audio))], [1, 2, len(audio)])


def muxes():
    def books(w):
        w.put(1, 8)
        v.codebook(w, 1, [1, 1], lookup=(1, 0.0, 1.0, 1, 0, [0, 1]))
        v.codebook(w, 1, [1, 1], lookup=(1, 0.0, 1.0, 1, 0, [0, 1]))

    def residues(w):
        w.put(0, 6)
        w.put(2, 16)
        w.put(0, 24); w.put(2048, 24); w.put(15, 24)
        w.put(0, 6); w.put(0, 8)
        w.put(1, 3); w.put(0, 1)
        w.put(1, 8)

    def mappings(w):
        w.put(1, 6)
        w.put(0, 16); w.put(0, 1); w.put(0, 1); w.put(0, 2)
        w.put(0, 8); w.put(0, 8); w.put(0, 8)
        w.put(0, 16); w.put(1, 1); w.put(1, 4); w.put(0, 1); w.put(0, 2)
        w.put(0, 4); w.put(1, 4)
        for _ in range(2):
            w.put(0, 8); w.put(0, 8); w.put(0, 8)

    setup = v.vorbis_setup(2, modes=((0, 1), (1, 0)), books=books, residues=residues, mappings=mappings)
    rnd = random.Random(1)
    seq = [0, 1, 1, 0, 0, 1, 1, 1] * 4
    audio = []
    for i, m in enumerate(seq):
        w = v.BitWriter(); w.put(0, 1); w.put(m, 1)
        if m == 1:
            w.put(seq[i - 1] if i else 1, 1); w.put(seq[i + 1] if i + 1 < len(seq) else 1, 1)
        for _ in range(2):
            w.put(1, 1); w.put(200, 8); w.put(200, 8)
        audio.append(w.bytes() + bytes(rnd.randrange(256) for _ in range(300)))
    packets = [v.vorbis_identification(2, 44100, (8, 11), (0, 0, 0)), v.vorbis_comment_header(b"test", []), setup] + audio
    return pages(7, packets, [0, 0, 0] + [-1] * len(audio), [1, 2, len(audio)])


def partitions(channels=255, count=300):
    end = 8192 * channels // 2

    def books(w):
        w.put(1, 8)
        v.codebook(w, 65535, [1], lookup=(1, 0.0, 1.0, 1, 0, [0]))
        v.codebook(w, 1, [0, 0], lookup=(1, 0.0, 1.0, 1, 0, [0, 1]), sparse=True)

    def residues(w):
        w.put(0, 6)
        w.put(2, 16)
        w.put(0, 24); w.put(end, 24); w.put(0, 24)
        w.put(0, 6); w.put(0, 8)
        w.put(7, 3); w.put(1, 1); w.put(31, 5)
        for _ in range(8):
            w.put(1, 8)

    setup = v.vorbis_setup(channels, modes=((0, 0), (1, 0)), books=books, residues=residues)
    w = v.BitWriter(); w.put(0, 1); w.put(1, 1); w.put(1, 1); w.put(1, 1)
    w.put(1, 1); w.put(100, 8); w.put(100, 8)
    for _ in range(channels - 1):
        w.put(0, 1)
    for _ in range(20):
        w.put(0, 1)
    packets = [v.vorbis_identification(channels, 44100, (8, 13), (0, 0, 0)), v.vorbis_comment_header(b"test", []), setup] + [w.bytes()] * count
    return pages(7, packets, [0, 0, 0] + [-1] * count, [1, 2] + [100] * (count // 100 + 1))


def millions(links=64):
    entries = (1 << 22) - 2

    def books(w):
        w.put(1, 8)
        v.codebook(w, 1, [1, 1], lookup=(1, 0.0, 1.0, 1, 0, [0, 1]))
        v.codebook(w, 1, [21, 21] + [22] * (entries - 2), ordered=True)

    setup = v.vorbis_setup(1, books=books)
    packets = [v.vorbis_identification(1, 44100, (8, 11), (0, 0, 0)), v.vorbis_comment_header(b"test", []), setup, bytes([0]), bytes([0])]
    return b"".join(pages(serial, packets, [0, 0, 0, 0, 128], [1, 2, 2]) for serial in range(7, 7 + links))


def past_the_bound():
    first, second = 1 << 21, 1 << 22
    lengths = [22] * first + [23] * second
    rng = random.Random(0x6D6A)

    def books(w):
        w.put(1, 8)
        v.codebook(w, 1, lengths, ordered=True, lookup=(1, -1.0, 1.0, 1, 0, [rng.getrandbits(1) for _ in lengths]))
        v.codebook(w, 1, lengths, ordered=True)

    setup = v.vorbis_setup(1, books=books)
    packets = [v.vorbis_identification(1, 44100, (8, 11), (0, 0, 0)), v.vorbis_comment_header(b"test", []), setup, bytes([0]), bytes([0])]
    segments = [len(ogg_model.lacing_of(len(p))) for p in packets]
    header = segments[1] + segments[2]
    cuts = [segments[0]] + [255] * (header // 255) + ([header % 255] if header % 255 else [])
    return pages(7, packets, [0, 0, 0, 0, 128], cuts + [2])


def at_the_bound(extra):
    """Two ordered books that state 2^23 + extra entries in all: one of 2^20 entries of 20 bits, whose lookup of 1-bit values makes the header (131,072 bytes) pay for the entries at 64 a
    byte, and a book of 22 and 23 bits for the rest. The analyzer takes 2^23 entries in a setup, so extra 0 is decoded and extra 1 is not."""
    first = 1 << 20
    second = (1 << 23) - first + extra
    short = (1 << 23) - second            # entries of 22 bits; the 23-bit ones fill the rest of the code
    lengths = [22] * short + [23] * (second - short)
    rng = random.Random(0x6D6B + extra)

    def books(w):
        w.put(1, 8)
        v.codebook(w, 1, [20] * first, ordered=True, lookup=(1, -1.0, 1.0, 1, 0, [rng.getrandbits(1) for _ in range(first)]))
        v.codebook(w, 1, lengths, ordered=True)

    setup = v.vorbis_setup(1, books=books)
    packets = [v.vorbis_identification(1, 44100, (8, 11), (0, 0, 0)), v.vorbis_comment_header(b"test", []), setup, bytes([0]), bytes([0])]
    segments = [len(ogg_model.lacing_of(len(p))) for p in packets]
    header = segments[1] + segments[2]
    cuts = [segments[0]] + [255] * (header // 255) + ([header % 255] if header % 255 else [])
    return pages(7, packets, [0, 0, 0, 0, 128], cuts + [2])


def lookup_values(extra):
    """Two books whose lookups of type 2 hold 2^23 + extra values in all, of 1 bit each (a header of 1 MiB): 2^20 entries of dimension 4, and 2^21 + extra entries of dimension 2
    (ilog of both at most 24, as libvorbis takes). Their 2^20 + 2^21 + extra entries are within the entries a header of that size pays for, so only the lookup values can
    refuse the setup: the analyzer takes 2^23 of them, so extra 0 is decoded and extra 1 is not."""
    rng = random.Random(0x6D6C + extra)
    first = 1 << 20
    second = (1 << 21) + extra
    # 2^21 - extra entries of 21 bits and 2 * extra of 22 bits fill the second book's code (extra 0: all of 21 bits).
    lengths = [21] * ((1 << 21) - extra) + [22] * (2 * extra) if extra else [21] * (1 << 21)

    def books(w):
        w.put(1, 8)
        v.codebook(w, 4, [20] * first, ordered=True, lookup=(2, -1.0, 1.0, 1, 0, [rng.getrandbits(1) for _ in range(first * 4)]))
        v.codebook(w, 2, lengths, ordered=True, lookup=(2, -1.0, 1.0, 1, 0, [rng.getrandbits(1) for _ in range(len(lengths) * 2)]))

    setup = v.vorbis_setup(1, books=books)
    packets = [v.vorbis_identification(1, 44100, (8, 11), (0, 0, 0)), v.vorbis_comment_header(b"test", []), setup, bytes([0]), bytes([0])]
    segments = [len(ogg_model.lacing_of(len(p))) for p in packets]
    header = segments[1] + segments[2]
    cuts = [segments[0]] + [255] * (header // 255) + ([header % 255] if header % 255 else [])
    return pages(7, packets, [0, 0, 0, 0, 128], cuts + [2])


FILES = {
    "vorbis-residue-book-without-dimensions.bin": dimensionless,
    "vorbis-two-mappings-different-muxes.bin": muxes,
    "vorbis-partitions-without-books-255-channels.bin": partitions,
    "vorbis-setup-states-millions-of-entries-chained.bin": millions,
    "vorbis-setup-codebooks-past-the-entry-bound.bin": past_the_bound,
    "vorbis-setup-codebooks-at-the-entry-bound.bin": lambda: at_the_bound(0),
    "vorbis-setup-codebooks-one-past-the-entry-bound.bin": lambda: at_the_bound(1),
    "vorbis-setup-lookup-values-at-the-bound.bin": lambda: lookup_values(0),
    "vorbis-setup-lookup-values-one-past-the-bound.bin": lambda: lookup_values(1),
}


def main(argv):
    check = argv[1:] == ["--check"]
    for name, build in FILES.items():
        data = build()
        path = OUT / name
        if check:
            if not path.exists() or path.read_bytes() != data:
                print(f"{name} differs from what the script writes")
                return 1
        else:
            path.write_bytes(data)
            print(f"{name}: {len(data)} bytes")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
