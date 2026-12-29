#!/usr/bin/env python3
"""Writes the hand-built OptimFROG fixtures in tests/fixtures/optimfrog (built-*.ofr) from the committed external-chunks.ofr, with tags after the blocks and tag-like
bytes inside a data block (docs/design/tak-optimfrog-headers.md, "Hand-built"), a stored header of fewer valid bits (from external-24-stereo.ofr), and the damaged pairs of a DualStream .ofs file and its correction file
(built-pair-*.ofs, with the .ofc its manifest names as `companion`; docs/design/correction-files.md, "Hand-built"). The blocks are the encoder's; only the bytes
around them and the payload of one data block are written here. The manifests come from optimfrog_model.py, which reads the specification and not the analyzer.

    python3 scripts/fixtures/make_optimfrog_fixtures.py
"""

import json
import pathlib
import struct
import zlib

import optimfrog_model as m

ROOT = pathlib.Path(__file__).resolve().parents[2]
OUT = ROOT / "tests" / "fixtures" / "optimfrog"
SOURCE = OUT / "external-chunks.ofr"


def ape_footer_only():
    """An APEv2 tag without a header: one item, and the 32-byte footer whose size counts the items and the footer."""
    item = struct.pack("<II", 4, 0) + b"Title\0" + b"Song"
    footer = b"APETAGEX" + struct.pack("<IIII", 2000, len(item) + 32, 1, 0) + bytes(8)
    return item + footer


def ape_with_header():
    item = struct.pack("<II", 4, 0) + b"Title\0" + b"Song"
    size = len(item) + 32
    header = b"APETAGEX" + struct.pack("<IIII", 2000, size, 1, 0xA0000000) + bytes(8)
    footer = b"APETAGEX" + struct.pack("<IIII", 2000, size, 1, 0x80000000) + bytes(8)
    return header + item + footer


def id3v1(title=b"Song", artist=b"Artist", comment=b""):
    return b"TAG" + title.ljust(30, b"\0") + artist.ljust(30, b"\0") + bytes(30) + bytes(4) + comment.ljust(30, b"\0") + b"\xff"


def lyrics3():
    fields = b"LYR" + b"00004" + b"abcd"
    return b"LYRICSBEGIN" + fields + f"{len(fields) + 11:06d}".encode() + b"LYRICS200"


def block(block_id, data):
    return block_id + struct.pack("<I", len(data)) + data


def with_tag_bytes_in_comp(base):
    """The file with its data block's payload replaced by bytes that hold an APEv2 footer's signature and an ID3v1 tag's, and the CRC-32 recomputed."""
    blocks, _ = m.walk(base)
    parts = []
    for b in blocks:
        data = base[b["offset"] + 8:b["end"]]
        if b["id"] == "COMP":
            head = data[4:14]
            payload = bytes(range(64)) + b"APETAGEX" + struct.pack("<IIII", 2000, 32, 0, 0) + bytes(8) + id3v1() + bytes(range(64))
            body = head + payload
            data = struct.pack("<I", zlib.crc32(body) & 0xFFFFFFFF) + body
        parts.append(block(b["id"].encode(), data))
    return b"".join(parts)


def bad_ape_footer():
    """An APEv2 footer whose tag size and item count fit no tag: the host's search for trailing tags finds the signature at the end of the data and rejects it."""
    return b"APETAGEX" + struct.pack("<IIII", 2000, 4000, 9, 0) + bytes(8)


MONO = OUT / "external-ofs-mono-quality3.ofs"
MONO_CORRECTION = OUT / "external-ofs-mono-quality3-correction-data.ofc"
STEREO = OUT / "external-ofs-quality0.ofs"
THREE_BLOCKS_CORRECTION = OUT / "external-ofs-blocks-quality3-correction-data.ofc"
OFR_AS_COMPANION = OUT / "external-8-mono.ofr"


def twice(ofs):
    """The .ofs with its data block twice and the sample count of its main block doubled: two data blocks whose CRC-32s hold."""
    blocks, _ = m.walk(ofs)
    parts = []
    for b in blocks:
        data = ofs[b["offset"] + 8:b["end"]]
        if b["id"] == "OFR ":
            samples = int.from_bytes(data[:6], "little") * 2
            data = samples.to_bytes(6, "little") + data[6:]
        parts.append(block(b["id"].encode(), data))
        if b["id"] == "COMP":
            parts.append(block(b"COMP", ofs[b["offset"] + 8:b["end"]]))
    return b"".join(parts)


def flip_crc(corr):
    """The .ofc with the first CRC-32 of its blocks changed in one bit."""
    return corr[:8] + bytes([corr[8] ^ 1]) + corr[9:]


def twice_corr(corr):
    return corr + corr


# Each pair: the main file's name and bytes, the correction file's name (written as <stem>-data.ofc, or None where the pair names a committed file) and bytes,
# the committed file the manifest names where there is no new one. The pairs the analyzer tells apart by block counts and CRC-32s alone, and the one it cannot
# (an .ofc of another encode with as many blocks, which the check passes: docs/design/correction-files.md, "OptimFROG").
PAIRS = {
    "built-pair-crc-fails": (lambda: MONO.read_bytes(), lambda: flip_crc(MONO_CORRECTION.read_bytes()), None),
    "built-pair-cut": (lambda: MONO.read_bytes(), lambda: MONO_CORRECTION.read_bytes()[:-3], None),
    "built-pair-bytes-after": (lambda: MONO.read_bytes(), lambda: MONO_CORRECTION.read_bytes() + b"extra", None),
    "built-pair-block-more": (lambda: MONO.read_bytes(), lambda: twice_corr(MONO_CORRECTION.read_bytes()), None),
    "built-pair-block-fewer": (lambda: twice(MONO.read_bytes()), None, MONO_CORRECTION),
    "built-pair-empty": (lambda: MONO.read_bytes(), lambda: b"", None),
    "built-pair-ofr": (lambda: MONO.read_bytes(), None, OFR_AS_COMPANION),
    "built-pair-three-for-one": (lambda: STEREO.read_bytes(), None, THREE_BLOCKS_CORRECTION),
    "built-pair-other-encode": (lambda: STEREO.read_bytes(), None, MONO_CORRECTION),
}


FILES = {
    "built-tag-like-bytes-after-blocks.ofr": (lambda b: b + bad_ape_footer(), ["optimfrog.data-after-blocks", "tag.near-miss"]),
    "built-tag-ape-footer-only.ofr": (lambda b: b + ape_footer_only(), []),
    "built-tag-ape-with-header.ofr": (lambda b: b + ape_with_header(), []),
    "built-tag-ape-and-id3v1.ofr": (lambda b: b + ape_footer_only() + id3v1(), []),
    "built-tag-lyrics3-and-id3v1.ofr": (lambda b: b + lyrics3() + id3v1(), []),
    "built-tag-id3v1-short-title.ofr": (lambda b: b + id3v1(b"A", b"B"), []),
    # The tag's first bytes read as a block header "TAGx" whose length is the title's second character: one that ends exactly at the end of the data,
    # and one (with a comment whose characters read as a header that fits) that does not. The tag is stronger evidence than an unknown block.
    "built-tag-id3v1-title-reads-as-block-end.ofr": (lambda b: b + id3v1(b"Ax"), []),
    "built-tag-id3v1-title-reads-as-block-next.ofr": (lambda b: b + id3v1(b"Ab", comment=b"Hello, world!"), []),
    "built-tag-like-bytes-in-data-block.ofr": (with_tag_bytes_in_comp, []),
}


def main():
    base = SOURCE.read_bytes()
    for name, (build, findings) in FILES.items():
        data = build(base)
        (OUT / name).write_bytes(data)
        # The model walks the blocks; the tag after them is the host's, so the manifest's blocks end where the encoder's end.
        manifest = m.manifest(data, {"encoder": {"built": "make_optimfrog_fixtures.py from external-chunks.ofr"}})
        manifest["findings"] += [{"code": code} for code in findings]
        (OUT / name.replace(".ofr", ".expected.json")).write_text(json.dumps(manifest, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
        print("wrote", name, len(data))
    # The stored header of external-24-stereo.ofr with wValidBitsPerSample changed to 20 (the HEAD block has no checksum of its own).
    data = bytearray((OUT / "external-24-stereo.ofr").read_bytes())
    at = data.index(b"fmt ") + 8 + 18
    assert data[at:at + 2] == struct.pack("<H", 24)
    data[at:at + 2] = struct.pack("<H", 20)
    (OUT / "built-valid-bits-20.ofr").write_bytes(data)
    manifest = m.manifest(bytes(data), {"encoder": {"built": "make_optimfrog_fixtures.py from external-24-stereo.ofr"}})
    manifest["description"] = "The stored WAV header of a 24-bit file of the encoder's changed to state 20 valid bits."
    (OUT / "built-valid-bits-20.expected.json").write_text(json.dumps(manifest, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
    print("wrote built-valid-bits-20.ofr", len(data))
    for stem, (main, companion, committed) in PAIRS.items():
        data = main()
        (OUT / f"{stem}.ofs").write_bytes(data)
        if companion is not None:
            (OUT / f"{stem}-data.ofc").write_bytes(companion())
        named = OUT / f"{stem}-data.ofc" if companion is not None else committed
        manifest = m.manifest(data, {"encoder": {"built": f"make_optimfrog_fixtures.py, {stem}: committed .ofs and .ofc files of the encoder, changed as the name says"}}, named.read_bytes())
        manifest["companion"] = named.name
        manifest["golden_hides"] = ["frames"]
        (OUT / f"{stem}.expected.json").write_text(json.dumps(manifest, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
        print("wrote", stem, len(data), manifest["correction"])


if __name__ == "__main__":
    main()
