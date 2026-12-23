#!/usr/bin/env python3
"""Crafted WMA Professional streams that ask Microsoft's decoder about the layer in the extended header (investigation,
docs/design/wma-pro-decoding.md, "Round 7"). Standard library only.

    python3 make_wma_pro_layer_probes.py <set> <template file> <output folder>

Every file holds frames written from chosen values (wma_pro_stream.py): the coded lines are flat (one magnitude, random
signs) or of known sizes, so that a copied band shows its source and its edges, and the layer's bits follow the syntax under
test. manifest.json holds, per file, the frames' subframes with everything that was chosen (deterministic: a set always
gives the same files). The first and the last frame of a file are plain frames, since their output is not complete.
"""

import json
import pathlib
import random
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
from wma_pro_stream import ProFile, Params, band_edges, build_file, ub, write_frame  # noqa: E402

# codes known before round 7 from the fixture's levels; the enumerations ask for the rest
FIRST = "0010000100110"
DELTA = {0: "11", -1: "011", 1: "001", 2: "1000", -2: "0000", -3: "0100", -4: "1010", 3: "01010", 4: "10110", 6: "101111", 7: "0101101"}
EXP = {0: "0", 1: "10", 2: "11"}


def band_bits(b, flags, seen, noise):
    """One band of one channel: its scale factor code and its shape. seen is a one-element list: the resolution was coded."""
    ex, nf, sg = flags
    out = [b["sf"]]
    cb = b["cb"]
    out.append("1" if cb == 1 else "0" + (("1" if cb == 2 else "0") if nf else ""))
    if cb != 1 and not seen[0]:
        out.append(ub(b.get("res", 0), 2))
        seen[0] = True
    if ex and cb != 2:
        out.append(EXP[b.get("exp", 1)])
    if sg:
        out.append(str(b.get("sign", 1)))
    out.append(ub(b["mv"], 6))
    if cb == 2:
        if not noise[0]:
            out.append(ub(b["mv2"], 6))
        out.append(b["sfn"])
    return "".join(out)


def layer(first, channels, ft="11100000", split=0, flags=((0, 0, 0), (0, 0, 0)), noise=None, noise_first=True, rng=0, pred=(0, 0),
          impl=(1, 1), overlay=0, uni=0, arb=0, nb=None, all_rest=1, tail="", start=""):
    out = ["0", "1", ft if first else "", str(split)]
    out += ["".join(map(str, f)) for f in flags]
    if noise and noise_first:
        out.append(ub(noise[0], 1) + ub(noise[1], 2))
    out.append(ub(rng, 2) + ub(pred[0], 1) + ub(pred[1], 1))
    out.append(str(impl[0]) + (str(overlay) if first and any(impl) else "") + str(impl[1]))
    out.append(start)
    if nb is None:
        nb = len(channels[0]) - 1
    out.append(ub(uni, 1) + ub(arb, 1) + ub(nb, 4) + ub(all_rest, 1))
    seen = [False]
    for c, bands in enumerate(channels):
        out += [band_bits(b, flags[c], seen, noise) for b in bands]
    return "".join(out) + tail


class Maker:
    def __init__(self, template):
        self.raw = pathlib.Path(template).read_bytes()
        pro = ProFile(self.raw)
        self.par = Params(pro)
        self.packets = len(pro.payloads)
        self.files = {}

    def tile(self, size, coefs, ext, step=-30, transform=None, scale=None, sent=None):
        bands = len(band_edges(size, self.par.rate)) - 1
        sent = sent if sent is not None else [int(any(c)) for c in coefs]
        t = {"size": size, "channels": [0, 1], "ext": ext, "transform": transform, "sent": sent}
        if any(sent):
            t.update(step=step, modifier_width=0, modifiers=[0, 0], scale=scale or [None, None], _bands=bands,
                     coefficients=[{"book": 0, "values": list(c) + [0] * (size - len(c))} if s else None for c, s in zip(coefs, sent)])
        return t

    def frame(self, tiles, first=False):
        """Aligned subframes; the first subframe that codes coefficients sends flat scale factors, the others keep them."""
        flat = True
        at = 0
        for t in tiles:
            t["at"] = at
            at += t["size"]
            if any(t["sent"]) and flat:
                t["scale"] = [{"step": 1, "values": [45] * t["_bands"]} for _ in range(2)]
                flat = False
        assert at == self.par.f
        sizes = [t["size"] for t in tiles]
        return {"aligned": 1, "sizes": [sizes, list(sizes)], "gain": 0, "trim": (self.par.f, None) if first else None, "subframes": tiles,
                "stop": 1, "trailer": 1}

    def plain(self, first=False):
        r = random.Random(1)
        c = [r.choice((-1, 1)) for _ in range(64)]
        return self.frame([self.tile(2048, [c, c], None)], first)

    def add(self, out, name, frames, notes):
        """notes: one entry per frame, a list with one dict per subframe."""
        all_frames = [self.plain(True)] + frames + [self.plain()]
        bits = [write_frame(f, self.par) for f in all_frames]
        (out / f"{name}.wma").write_bytes(build_file(self.raw, bits))
        self.files[name] = {"sizes": [f["sizes"][0] for f in all_frames], "notes": [None] + notes + [None]}


def signs(r, n, m=1):
    return [r.choice((-m, m)) for _ in range(n)]


def chunks(items, n):
    for i in range(0, len(items), n):
        yield i // n, items[i:i + n]


def set_r1(mk, out):
    r = random.Random(7)

    def small(name, exts, per_file=8, cut=24):
        """16 subframes of 128 per frame, each with its own layer bits (a function of whether it is the frame's first)."""
        for i, part in chunks(exts, 16 * per_file):
            frames, notes = [], []
            for _, tiles in chunks(part, 16):
                tiles = tiles + [tiles[-1]] * (16 - len(tiles))
                frames.append(mk.frame([mk.tile(128, [signs(r, cut), signs(r, cut)], ext(j == 0)) for j, (ext, _) in enumerate(tiles)]))
                notes.append([n for _, n in tiles])
            mk.add(out, f"{name}-{i:03d}", frames, notes)

    def raw_layer(prefix, nb):
        """Layer bits whose bands are given as text."""
        return lambda first: layer(first, [[]], nb=nb, tail=prefix)

    def rand(n):
        return "".join(r.choice("01") for _ in range(n))

    # A: every 13-bit start of the first scale factor, twice with other bits after it; one band per channel
    items = []
    for v in range(1 << 13):
        for _ in range(2):
            tail = rand(48)
            items.append((raw_layer(ub(v, 13) + tail, 0), {"s": ub(v, 13), "tail": tail}))
    small("a", items)
    # B: every 11-bit start of a later scale factor, four times; two bands per channel, the first a noise band of known level
    items = []
    for v in range(1 << 11):
        for _ in range(4):
            tail = rand(48)
            items.append((raw_layer(FIRST + "1" + "000000" + ub(v, 11) + tail, 1), {"s": ub(v, 11), "tail": tail}))
    small("b", items)

    def bands(n, res, cb=0, mvs=None, sf=None, **more):
        """n bands per channel with levels that go up and down by turns, so that the edges show."""
        chans = []
        for c in range(2):
            row = []
            for b in range(n):
                code = (sf or FIRST) if b == 0 and c == 0 else DELTA[0] if b == 0 else DELTA[4 if b % 2 else -4]
                row.append({"sf": code, "cb": cb, "res": res, "mv": mvs[c][b] if mvs else r.randrange(64), "sign": r.randrange(2), **{k: v(r) for k, v in more.items()}})
            chans.append(row)
        return chans

    # C: band edges and vector positions: all sizes, 1 to 16 bands, several bandwidths, the four resolutions
    for size in (2048, 1024, 512, 256, 128):
        for nb in range(16):
            frames, notes = [], []
            todo = [(cut, res) for cut in (0.13, 0.3, 0.47, 0.61) for res in range(4)]
            r.shuffle(todo)
            per = 2048 // size
            while len(todo) % per:
                todo.append(todo[len(todo) % 7])
            for _, part in chunks(todo, per):
                tiles, ns = [], []
                for j, (cut, res) in enumerate(part):
                    n = max(4, int(size * cut) + r.randrange(-3, 4))
                    ch = bands(nb + 1, res)
                    base = [signs(r, n), signs(r, n)]
                    step = r.randrange(-40, -20)
                    tiles.append(mk.tile(size, base, layer(j == 0, ch, flags=((0, 0, 1), (0, 0, 1)), tail="0" * 0), step=step))
                    ns.append({"cut": n, "res": res, "ch": ch, "base": base, "step": step})
                frames.append(mk.frame(tiles))
                notes.append(ns)
            mk.add(out, f"c-{size}-{nb:02d}", frames, notes)
    # D: vector ranges and the two prediction flags
    for size in (2048, 256):
        for rng in range(4):
            for pred in ((0, 0), (0, 1), (1, 0), (1, 1)):
                frames, notes = [], []
                for res in range(4):
                    tiles, ns = [], []
                    for j in range(2048 // size):
                        n = int(size * r.choice((0.2, 0.4, 0.6)))
                        ch = bands(6, res)
                        base = [signs(r, n), signs(r, n)]
                        tiles.append(mk.tile(size, base, layer(j == 0, ch, flags=((0, 0, 1), (0, 0, 1)), rng=rng, pred=pred, tail="0" * 24)))
                        ns.append({"cut": n, "res": res, "ch": ch, "base": base, "rng": rng, "pred": pred})
                    frames.append(mk.frame(tiles))
                    notes.append(ns)
                mk.add(out, f"d-{size}-{rng}-{pred[0]}{pred[1]}", frames, notes)
    # E: the eight bits only a frame's first subframe has, three frames each
    for v in range(256):
        frames, notes = [], []
        for k in range(3):
            n = 700
            ch = bands(8, 0)
            base = [signs(r, n), signs(r, n)]
            frames.append(mk.frame([mk.tile(2048, base, layer(True, ch, ft=ub(v, 8), flags=((0, 0, 1), (0, 0, 1)), tail="0" * 40))]))
            notes.append([{"cut": n, "res": 0, "ch": ch, "base": base, "ft": ub(v, 8)}])
        mk.add(out, f"e-{v:03d}", frames, notes)

    # F: noise bands: every vector position as one wide band, then several bands, sizes, signs and exponents; everything twice
    def noise_frame(size, chans, flags, cut):
        tiles, ns = [], []
        for j in range(2048 // size):
            n = int(size * cut)
            base = [signs(r, n), signs(r, n)]
            ch = chans(j)
            tiles.append(mk.tile(size, base, layer(j == 0, ch, flags=flags)))
            ns.append({"cut": n, "ch": ch, "flags": flags})
        return mk.frame(tiles), ns

    todo = []
    for again in range(2):
        for v in range(0, 64, 2):
            todo.append(noise_frame(2048, lambda j: [[{"sf": FIRST, "cb": 1, "mv": v}], [{"sf": DELTA[0], "cb": 1, "mv": v + 1}]], ((0, 0, 0), (0, 0, 0)), 0.2))
    for size in (2048, 1024, 512, 256, 128):
        for ex in range(3):
            for sg in (0, 1):
                v = r.randrange(60)
                todo.append(noise_frame(size, lambda j: [[{"sf": FIRST if (b, c) == (0, 0) else DELTA[0], "cb": 1, "mv": v + (j + b + c) % 4, "exp": ex, "sign": sg} for b in range(5)] for c in range(2)],
                                        ((1, 0, 1), (1, 0, 1)), 0.2))
    for i, part in chunks(todo, 16):
        mk.add(out, f"f-{i:02d}", [f for f, _ in part], [n for _, n in part])

    # G: a copy with noise added (the noise floor flag), sources of varied sizes with gaps
    def varied(n, zeros=0.3):
        return [0 if r.random() < zeros else r.choice((-1, 1)) * r.choice((1, 2, 3, 5, 8, 13)) for _ in range(n - 1)] + [3]

    for rand_mv in (0, 1):
        for thresh in range(4):
            frames, notes = [], []
            for k in range(16):
                n = 640
                ch = []
                for c in range(2):
                    ch.append([{"sf": FIRST if (b, c) == (0, 0) else DELTA[0], "cb": 2 if k < 12 else r.randrange(3), "res": 0, "exp": 1, "sign": r.randrange(2), "mv": r.randrange(64),
                                "mv2": r.randrange(64), "sfn": DELTA[(0, 2, -2, 4, -4, 7)[(k + b) % 6]]} for b in range(4)])
                base = [varied(n, (0, 0.3, 0.8)[k % 3]), varied(n, (0, 0.3, 0.8)[k % 3])]
                frames.append(mk.frame([mk.tile(2048, base, layer(True, ch, flags=((0, 1, 1), (0, 1, 1)), noise=(rand_mv, thresh)))]))
                notes.append([{"cut": n, "ch": ch, "base": base, "noise": (rand_mv, thresh)}])
            mk.add(out, f"g-{rand_mv}{thresh}", frames, notes)
    # H: exponents on sources of varied sizes
    for size in (2048, 512, 128):
        frames, notes = [], []
        for k in range(8):
            tiles, ns = [], []
            for j in range(2048 // size):
                n = int(size * 0.4)
                ch = bands(6, k % 4, exp=lambda q: q.randrange(3))
                base = [varied(n), varied(n)]
                tiles.append(mk.tile(size, base, layer(j == 0, ch, flags=((1, 0, 1), (1, 0, 1)))))
                ns.append({"cut": n, "res": k % 4, "ch": ch, "base": base})
            frames.append(mk.frame(tiles))
            notes.append(ns)
        mk.add(out, f"h-{size}", frames, notes)
    # I: where the layer starts and what it copies: channels of other bandwidths, silent channels, the pair's transform, gaps
    cases = {
        "lr": (None, 500, 700), "rl": (None, 700, 500), "l": (None, 600, 0), "r": (None, 0, 600), "ms": ("all", 500, 700), "sm": ("all", 700, 500),
        "m": ("all", 600, 0), "s": ("all", 0, 600), "half": ("half", 600, 600), "none": (None, 0, 0),
    }
    for name, (transform, a, b) in cases.items():
        frames, notes = [], []
        for k in range(3):
            base = [varied(a) if a else [], varied(b) if b else []]
            ch = bands(6, 0)
            t = [i % 2 for i in range(len(band_edges(2048, mk.par.rate)) - 1)] if transform == "half" else transform
            frames.append(mk.frame([mk.tile(2048, base, layer(True, ch, flags=((0, 0, 1), (0, 0, 1))), transform=t)]))
            notes.append([{"cut": (a, b), "res": 0, "ch": ch, "base": base, "transform": t}])
        mk.add(out, f"i-{name}", frames, notes)


# codes known after run 1, for the levels run 2 needs
LEVEL = {0: "010010101100000000", 150: "00001011100000110"}
# leaves of the two prefix codes that no encoder file showed after run 1: (code, the code of the first level or of a difference)
LEAVES = [(c, "first") for c in ("0100101011001", "000010111000001110000", "000010111000001111111")]
LEAVES += [("0001010110100101" + ub(v, 6), "delta") for v in range(26, 32)] + [("0001010110100101" + ub(v, 5), "delta") for v in range(16, 26)]


def set_r2(mk, out):
    """One untested code per file (a wrong one stops the file), the noise table as wide bands, silent channels."""
    r = random.Random(11)

    def noise(sf, mv=0, **more):
        return {"sf": sf, "cb": 1, "mv": mv, **more}

    def one(name, frames):
        """frames: (cut of left, cut of right, layer bits, notes)"""
        done, notes = [], []
        for a, b, ext, note in frames:
            base = [signs(r, a), signs(r, b)]
            done.append(mk.frame([mk.tile(2048, base, ext)]))
            notes.append([{"cut": (a, b), "base": base, "ext": ext, **note}])
        mk.add(out, name, done, notes)

    # A: the leaves. The bands are noise bands of vector 0; the level follows from the output
    for i, (code, where) in enumerate(LEAVES):
        if where == "first":
            chans = [[noise(code)], [noise(DELTA[0])]]
        else:
            chans = [[noise(LEVEL[150]), noise(code)], [noise(DELTA[0]), noise(DELTA[0])]]
        one(f"a-{i:02d}", [(1200, 1200, layer(True, chans), {"code": code, "where": where})] * 2)

    # B: the noise table: a quiet band (a level code alone) of 1,856 lines, then vectors 0 and 63 as wide bands, plain and with both exponents
    quiet = layer(True, [[], []], nb=0, tail=LEVEL[0] + DELTA[0])
    wide = [(8, 8, quiet, {"kind": "quiet"})] * 4
    for mv in (0, 1, 31, 63):
        wide.append((8, 8, layer(True, [[noise(LEVEL[150], mv)], [noise(DELTA[0], mv)]]), {"kind": "noise", "mv": mv}))
        wide.append((8, 8, layer(True, [[noise(LEVEL[150], mv, exp=0)], [noise(DELTA[0], mv, exp=2)]], flags=((1, 0, 0), (1, 0, 0))), {"kind": "exp", "mv": mv}))
    one("b-table", wide)

    # C: a silent channel, with the layer's bits for both channels, for one, and for one without the flag for the rest
    for name, (a, b) in {"left": (600, 0), "right": (0, 600), "none": (0, 0)}.items():
        both = layer(True, [[noise(LEVEL[150], 5), noise(DELTA[-4], 9)], [noise(DELTA[0], 13), noise(DELTA[-4], 17)]])
        single = "01" + "11100000" + "0" + "000" + "0000" + "10" + "000001"
        bands = LEVEL[150] + "1" + ub(5, 6) + DELTA[-4] + "1" + ub(9, 6)
        one(f"c-{name}-both", [(a, b, both, {})] * 2)
        one(f"c-{name}-one", [(a, b, single + bands, {})] * 2)
        one(f"c-{name}-one1", [(a, b, single + "1" + bands, {})] * 2)


def set_r3(mk, out):
    """Silent channels in every place of a frame, and channels that are sent with no line (the tables of wma_pro_layer.py)."""
    from wma_pro_layer import TABLES, vector_bits, layer_edges, layer_end

    r = random.Random(13)

    def text(first, starts, size, flags=(0, 0, 0), bands=5):
        """The layer of the channels whose start is not 0, with bands of all kinds the flags allow."""
        parts = [c for c in (0, 1) if starts[c]]
        ex, nf, sg = flags
        t = ["01", (ub(26, 5) + ("0" if len(parts) > 1 else "") + "00") if first else "", "0", "".join(map(str, flags)) * len(parts)]
        t.append("011" if nf and first else "")
        t += ["0000", "1" + ("0" if first else ""), "1" * (len(parts) - 1), "00", ub(bands - 1, 4), "1" * (len(parts) - 1)]
        sent = False
        for i, c in enumerate(parts):
            edges = layer_edges(starts[c], layer_end(26, mk.par.rate, mk.par.f, size), bands)
            for b in range(bands):
                t.append(TABLES["first"]["120"] if (i, b) == (0, 0) else TABLES["difference"][str(r.choice((-3, -1, 0, 1, 2)))])
                kind = r.choice((0, 1, 2) if nf else (0, 1))
                t.append("1" if kind == 1 else "0" + (str(kind // 2) if nf else ""))
                if kind != 1 and not sent:
                    t.append(ub(r.randrange(3), 2))
                    sent = True
                if ex and kind != 2:
                    t.append(r.choice(list(EXP.values())))
                if sg:
                    t.append(r.choice("01"))
                n = 6 if kind == 1 else vector_bits(starts[c] - edges[b + 1] + edges[b] + 1)
                t.append(ub(r.randrange(1 << n), n) if n else "")
                if kind == 2:
                    t.append(ub(r.randrange(64), 6) + TABLES["difference"][str(r.choice((-4, -2, 0)))])
        return "".join(t)

    def make(name, plan, flags=(0, 0, 0), sent=None):
        """plan: per subframe (size, share of left, share of right) coded; the frame twice."""
        frames, notes = [], []
        for _ in range(2):
            tiles, first = [], True
            for size, a, b in plan:
                starts = [int(size * a), int(size * b)]
                # vectors stay inside the source: only R's own bits are random
                has = any(starts)
                ext = text(first, starts, size, flags) if has else None
                first = first and not has
                tiles.append(mk.tile(size, [signs(r, starts[0]), signs(r, starts[1])], ext, sent=sent))
            frames.append(mk.frame(tiles))
            notes.append([{} for _ in plan])
        mk.add(out, name, frames, notes)

    for f, flags in {"000": (0, 0, 0), "111": (1, 1, 1)}.items():
        make(f"left-{f}", [(2048, 0.4, 0)], flags)
        make(f"right-{f}", [(2048, 0, 0.4)], flags)
        make(f"left-both-{f}", [(1024, 0.4, 0), (1024, 0.4, 0.3)], flags)
        make(f"both-right-{f}", [(1024, 0.4, 0.4), (1024, 0, 0.3)], flags)
        make(f"none-left-both-{f}", [(1024, 0, 0), (512, 0.5, 0), (512, 0.3, 0.5)], flags)
        # sent with no line: the layer written for the one channel that has lines
        make(f"empty-right-{f}", [(2048, 0.4, 0)], flags, sent=[1, 1])


SETS = {"r1": set_r1, "r2": set_r2, "r3": set_r3}


def main():
    if len(sys.argv) != 4 or sys.argv[1] not in SETS:
        print(__doc__)
        return 2
    out = pathlib.Path(sys.argv[3])
    out.mkdir(parents=True, exist_ok=True)
    mk = Maker(sys.argv[2])
    SETS[sys.argv[1]](mk, out)
    (out / "manifest.json").write_text(json.dumps(mk.files))
    print(len(mk.files), "files,", sum(len(f["sizes"]) for f in mk.files.values()), "frames")
    return 0


if __name__ == "__main__":
    sys.exit(main())
