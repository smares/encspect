#!/usr/bin/env python3
"""Variants of WMA Professional files whose extended header fill bits are changed, to ask Microsoft's decoder what the bits code
(investigation, docs/design/wma-pro-decoding.md "The extended header").

    python3 make_wma_pro_extheader_variants.py positions <encspect.dll> <file>... > positions.json
    python3 make_wma_pro_extheader_variants.py make <positions.json> <fixtures folder> <public folder> <output folder> [extra|zero|enum|gain|list]

positions writes, per file, the extended headers' places as the analyzer reports them (frame number, the header's first bit in
the file, the fill bit count, the header's width). make writes copies in which only fill bits change: the structure stays valid,
since the decoder skips them by count. Names: <base>-<kind>.wma; a "cut" variant ends after frame k (as make_wma_pro_variants.py).
The variants are not committed. Without a mode, the first round's set is written; an unknown mode is refused.
"""

import json
import pathlib
import subprocess
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
from make_wma_pro_variants import ProFile, cut_after  # noqa: E402


def frame_map(pro, frame):
    """The file bit position of each bit of a frame (its length prefix first); a frame that spans packets resumes after the
    next packet's 6 + w header bits."""
    s_index, s_pos, s_len, e_index, e_pos = frame
    def span(index, first, count):
        offset, length = pro.payloads[index]
        first_bit = offset * 8 + first
        return list(range(first_bit, first_bit + count))
    total = pro.payloads[s_index][1] * 8
    if s_index == e_index:
        return span(s_index, s_pos, s_len)
    head = span(s_index, s_pos, total - s_pos)
    if e_index != s_index + 1:
        raise SystemExit("a frame over three packets")
    return head + span(e_index, 6 + pro.w, s_len - len(head))


def read_bits(raw, mapping, first, count):
    v = 0
    for p in mapping[first:first + count]:
        v = v * 2 + ((raw[p >> 3] >> (7 - (p & 7))) & 1)
    return v


def header_at(raw, mapping, at):
    if read_bits(raw, mapping, at, 1) != 1:
        return None
    n = read_bits(raw, mapping, at + 1, 2)
    q = 3
    if n == 0:
        k = read_bits(raw, mapping, at + 3, 4)
        q = 7 + k
        n = read_bits(raw, mapping, at + 7, k) + 1 if k else 1
    return n, q


def positions(dll, files):
    out = {}
    for path in files:
        raw = pathlib.Path(path).read_bytes()
        pro = ProFile(raw)
        walked = pro.walk()
        starts = []
        for k, fr in enumerate(walked):
            m = frame_map(pro, fr)
            starts.append((m[0] >> 3, k, m))
        starts.sort(key=lambda t: t[0])
        tree = json.loads(subprocess.run(["dotnet", dll, "--json", path], capture_output=True, text=True, check=True).stdout)
        frames = []
        skipped = []

        def walk(x, current):
            if x.get("name") == "Frame" and any(c["name"] == "Subframe" for c in x.get("children", [])):
                import bisect
                i = bisect.bisect_right([t[0] for t in starts], x["offset"]) - 1
                _, k, m = starts[i]
                current = {"frame": k, "subframes": [], "map": m}
                frames.append(current)
            if x.get("name") == "Subframe" and current is not None:
                e = next(c for c in x["children"] if c["name"] == "Extended Header")
                if e["value"] != "none":
                    n = int(e["value"].split()[0])
                    m = current["map"]
                    lo = e["offset"] * 8
                    hi = (e["offset"] + e["length"]) * 8
                    last = current["subframes"][-1]["at"] + 1 if current["subframes"] else 0
                    found = [at for at in range(last, len(m)) if lo <= m[at] < hi and header_at(raw, m, at) is not None
                             and header_at(raw, m, at)[0] == n]
                    if not found:
                        skipped.append(current["frame"])
                        return
                        raise SystemExit(f"cannot place an extended header of {n} bits in frame {current['frame']} at bytes {lo // 8}..{hi // 8}")
                    at = found[0]
                    current["subframes"].append({"at": at, "n": n, "header": header_at(raw, m, at)[1], "size": int(x["value"].split()[0])})
            for c in x.get("children", []):
                walk(c, current)

        walk(tree[0]["root"], None)
        print(path, "frames not placed:", len(set(skipped)), file=sys.stderr)
        for f in frames:
            del f["map"]
        out[pathlib.Path(path).name] = frames
    return out


def make(positions_path, fixtures, public, out, mode=None):
    if mode not in (None, "extra", "zero", "enum", "gain", "list"):
        raise SystemExit(f"unknown mode {mode!r}: extra, zero, enum, gain or list")
    pos = json.loads(pathlib.Path(positions_path).read_text())
    out = pathlib.Path(out)
    out.mkdir(parents=True, exist_ok=True)
    written = set()
    maps = {}

    def source(name):
        for folder in (pathlib.Path(fixtures), pathlib.Path(public)):
            if (folder / name).exists():
                return (folder / name).read_bytes()
        return None

    def frame_maps(name):
        if name not in maps:
            pro = ProFile(source(name))
            maps[name] = [frame_map(pro, f) for f in pro.walk()]
        return maps[name]

    def put(data, name, frame, sub, first, values):
        m = frame_maps(name)[frame]
        for i, v in enumerate(values):
            p = m[sub["at"] + sub["header"] + first + i]
            byte, bit = p >> 3, 7 - (p & 7)
            if v is None:  # flip
                data[byte] ^= 1 << bit
            elif v:
                data[byte] |= 1 << bit
            else:
                data[byte] &= ~(1 << bit) & 0xFF

    def variant(name, label, edit, cut=None):
        data = bytearray(source(name))
        edit(data)
        if cut is not None:
            pro = ProFile(bytes(data))
            cut_after(pro, pro.walk(), cut)
            data = pro.data
        stem = name.rsplit(".", 1)[0]
        (out / f"{stem}-{label}.wma").write_bytes(bytes(data))
        written.add(f"{stem}-{label}")

    def all_fill(name, value):
        def edit(data):
            for f in pos[name]:
                for s in f["subframes"]:
                    put(data, name, f["frame"], s, 0, [value] * s["n"])
        return edit

    def one(name, frame, first, values):
        f = next(f for f in pos[name] if f["frame"] == frame)
        s = f["subframes"][0]
        return lambda data: put(data, name, frame, s, first, values), s

    def one_sub(name, frame, j):
        f = next(f for f in pos[name] if f["frame"] == frame)
        return f["subframes"][j]

    c64 = "external-windows-wma10pro-cbr-stereo-44k-64.wma"
    if mode == "enum":
        # round 4: every value of the 9-bit field of three bands of v3c frame 4 (the second channel, index 1: bits 771, 798 and 807 on), other bits as written
        v3c_name = "classical_22_16_2_16000_v3c_0_exclusive_0_29.wma"
        s = one_sub(v3c_name, 4, 0)
        variant(v3c_name, "cut6-ctl", lambda d: None, cut=6)
        for first in (798, 771, 807):
            for v in range(512):
                bits = [(v >> (8 - i)) & 1 for i in range(9)]
                variant(v3c_name, f"cut6-f4-e{first}-{v}",
                        lambda d, first=first, bits=bits: put(d, v3c_name, 4, s, first, bits), cut=6)
        print(len(written), "variants")
        return
    if mode == "list":
        # round 6: v3c frame 4, all 64 values of the 6-bit step (bits 53 to 58) and every pair of flipped bits in the gain list (bits 4 to 52)
        v3c_name = "classical_22_16_2_16000_v3c_0_exclusive_0_29.wma"
        s = one_sub(v3c_name, 4, 0)
        variant(v3c_name, "cut6-ctl", lambda d: None, cut=6)
        for v in range(64):
            bits = [(v >> (5 - i)) & 1 for i in range(6)]
            variant(v3c_name, f"cut6-f4-s{v}", lambda d, bits=bits: put(d, v3c_name, 4, s, 53, bits), cut=6)
        for a in range(4, 53):
            for b in range(a + 1, 53):
                variant(v3c_name, f"cut6-f4-p{a}-{b}",
                        lambda d, a=a, b=b: (put(d, v3c_name, 4, s, a, [None]), put(d, v3c_name, 4, s, b, [None])), cut=6)
        print(len(written), "variants")
        return
    if mode == "gain":
        # round 5: every value of 10 bits that hold per-band gain deltas (v3c frame 4, bits 728 to 737) and of the 10-bit band field at bit 75 of a 64 kbit/s subframe (frame 2)
        v3c_name = "classical_22_16_2_16000_v3c_0_exclusive_0_29.wma"
        for name, frame, cut, first, tag in ((v3c_name, 4, 6, 728, "g"), (c64, 2, 4, 75, "h")):
            s = one_sub(name, frame, 0)
            variant(name, f"cut{cut}-ctl", lambda d: None, cut=cut)
            for v in range(1024):
                bits = [(v >> (9 - i)) & 1 for i in range(10)]
                variant(name, f"cut{cut}-f{frame}-{tag}{first}-{v}",
                        lambda d, name=name, frame=frame, s=s, first=first, bits=bits: put(d, name, frame, s, first, bits), cut=cut)
        print(len(written), "variants")
        return
    if mode == "zero":
        # round 4: from an all-zero fill (an empty layer), one bit set at a time
        v3c_name = "classical_22_16_2_16000_v3c_0_exclusive_0_29.wma"
        for name, frame, cut in ((v3c_name, 4, 6), (c64, 2, 4), (c64, 0, 1)):
            s = one_sub(name, frame, 0)
            variant(name, f"cut{cut}-f{frame}-zero", lambda d, name=name, frame=frame, s=s: put(d, name, frame, s, 0, [0] * s["n"]), cut=cut)
            for b in range(s["n"]):
                variant(name, f"cut{cut}-f{frame}-z{b}",
                        lambda d, name=name, frame=frame, s=s, b=b: (put(d, name, frame, s, 0, [0] * s["n"]), put(d, name, frame, s, b, [1])),
                        cut=cut)
        print(len(written), "variants")
        return
    if mode == "extra":
        # round 2: the bits round 1 skipped, so that every bit of one 2,048-sample and one 128-sample subframe and of a v3c frame is flipped
        v3c_name = "classical_22_16_2_16000_v3c_0_exclusive_0_29.wma"
        s = one_sub(c64, 2, 0)
        done = set(list(range(0, 80)) + list(range(80, s["n"], 4)))
        for b in range(s["n"]):
            if b not in done:
                variant(c64, f"cut4-f2-b{b}", lambda d, s=s, b=b: put(d, c64, 2, s, b, [None]), cut=4)
        s = one_sub(c64, 0, 0)
        done = set(list(range(0, 60)) + list(range(60, s["n"], 3)))
        for b in range(s["n"]):
            if b not in done:
                variant(c64, f"cut1-f0s0-b{b}", lambda d, s=s, b=b: put(d, c64, 0, s, b, [None]), cut=1)
        s = one_sub(v3c_name, 4, 0)
        done = set(list(range(0, 80)) + list(range(80, s["n"], 8)))
        for b in range(s["n"]):
            if b not in done:
                variant(v3c_name, f"cut6-f4-b{b}", lambda d, s=s, b=b: put(d, v3c_name, 4, s, b, [None]), cut=6)
        print(len(written), "variants")
        return
    q10 = "external-windows-wma10pro-vbr-stereo-44k-q10.wma"
    v3c = "classical_22_16_2_16000_v3c_0_exclusive_0_29.wma"
    for name in (c64, q10, v3c):
        variant(name, "ctl", lambda d: None)
        variant(name, "all-zero", all_fill(name, 0))
        if name != v3c:
            variant(name, "all-ones", all_fill(name, 1))
    variant(c64, "cut4-ctl", lambda d: None, cut=4)
    for k in (1, 2):
        s = one_sub(c64, k, 0)
        variant(c64, f"cut4-f{k}-zero", lambda d, k=k, s=s: put(d, c64, k, s, 0, [0] * s["n"]), cut=4)
        variant(c64, f"cut4-f{k}-ones", lambda d, k=k, s=s: put(d, c64, k, s, 0, [1] * s["n"]), cut=4)
        for b in list(range(0, 80)) + list(range(80, s["n"], 4)):
            variant(c64, f"cut4-f{k}-b{b}", lambda d, k=k, s=s, b=b: put(d, c64, k, s, b, [None]), cut=4)
    for j, s in enumerate(next(f for f in pos[c64] if f["frame"] == 0)["subframes"]):
        variant(c64, f"cut1-f0s{j}-zero", lambda d, s=s: put(d, c64, 0, s, 0, [0] * s["n"]), cut=1)
        variant(c64, f"cut1-f0s{j}-ones", lambda d, s=s: put(d, c64, 0, s, 0, [1] * s["n"]), cut=1)
    s = one_sub(c64, 0, 0)
    variant(c64, "cut1-ctl", lambda d: None, cut=1)
    for b in list(range(0, 60)) + list(range(60, s["n"], 3)):
        variant(c64, f"cut1-f0s0-b{b}", lambda d, s=s, b=b: put(d, c64, 0, s, b, [None]), cut=1)
    s = one_sub(v3c, 4, 0)
    variant(v3c, "cut6-ctl", lambda d: None, cut=6)
    variant(v3c, "cut6-f4-zero", lambda d, s=s: put(d, v3c, 4, s, 0, [0] * s["n"]), cut=6)
    for b in list(range(0, 80)) + list(range(80, s["n"], 8)):
        variant(v3c, f"cut6-f4-b{b}", lambda d, s=s, b=b: put(d, v3c, 4, s, b, [None]), cut=6)
    print(len(written), "variants")


def main():
    if len(sys.argv) >= 4 and sys.argv[1] == "positions":
        json.dump(positions(sys.argv[2], sys.argv[3:]), sys.stdout)
        return 0
    if len(sys.argv) in (6, 7) and sys.argv[1] == "make":
        make(*sys.argv[2:6], mode=sys.argv[6] if len(sys.argv) == 7 else None)
        return 0
    print(__doc__)
    return 2


if __name__ == "__main__":
    sys.exit(main())
