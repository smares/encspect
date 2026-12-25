#!/usr/bin/env python3
"""Crafted streams of the 32 kbit/s mode of WMA Professional (docs/design/wma-pro-decoding.md, "The 32 kbit/s mode").

    python3 make_wma_pro_32k_probes.py <set> <template.wma> <folder>

The template is any long file of the mode (the workflow encodes one); only its header and packet sizes are used. Every frame codes
the first channel with known lines and carries an extended header whose bits are partly random, so that the output shows what each
code means. Set r2: codes of the levels, codes of the stereo parameters, start lines, the second signal. Set r3: the codes r2 and
the encoder's files left open, band counts of the coding-domain extension, stereo parameters at other tiles, the second signal over
changes of the tile size, the fields nobody sets, every bit of the superframe header. Set r4: the codes still open, each in a packet
of its own, stereo parameters at every tile, every split of the tiles, the field of the superframe header the encoder varies, and
random frames of all parts. Set r5: every short code of the superframe header's start line, the noise levels still open, and a run of
24 cells at a group's end. Set r6: every string that can go on from the noise level codes still open, bands of the coding-domain
extension with levels near 0 and in pairs, and the longest escapes of the upper band's levels.
"""

import json
import pathlib
import random
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
from make_wma_pro_layer_probes import Maker, signs  # noqa: E402
from wma_pro_stream import build_file, ub, write_frame  # noqa: E402

TABLES = json.loads((pathlib.Path(__file__).resolve().parent / "wma_pro_32k_tables.json").read_text())

HEADER = "101000000001100001000101110111000000000000001110010001000000011000000101011101010100000"
SAME = "11111" + "100" * 20  # both channels equal the coded one
STEREO = {
    # parameters the encoder wrote for unlike channels (run 51319813073), after the flags of the reconstruction tiles
    "a": "10111100000001111100111" + "0" * 80,
    "b": "11111111111111011001011111110000111110100001111001010111011111110011111101010101011101110111100101011001111110",
}


class Probes(Maker):
    def chex(self, sizes, text):
        n = sum(max(1, z // 256) for z in sizes)
        return "1" + "0" * (n // 2) + "1" + "10"[n % 2] + text, "0" * (n - 1 - n // 2)

    def make(self, k, sizes, lines, stereo, rest, r, sent=True, tail=True):
        """One frame: lines(size, index) gives a tile's coefficients; stereo and rest are bits."""
        tiles = []
        before, after = self.chex(sizes, stereo)
        text = before + (after if tail else "") + rest
        for i, z in enumerate(sizes):
            c = lines(z, i)
            on = sent or any(c)
            ext = None
            if i == len(sizes) - 1:
                ext = (HEADER if k % 10 == 0 else "0") * (len(sizes) == 1) + text
            elif i == 0:
                ext = HEADER if k % 10 == 0 else None
            tiles.append(self.tile(z, [c, []], ext, step=self.step, transform="all", sent=[int(on), 0]))
        return self.frame(tiles, first=k == 0)

    def write(self, out, name, frames, alone=False):
        (out / f"{name}.wma").write_bytes(build_file(self.raw, [write_frame(f, self.par) for f in frames], alone))
        self.files[name] = len(frames)


def bits(r, n, p=0.5):
    return "".join("1" if r.random() < p else "0" for _ in range(n))


def set_r2(mk, out):
    r = random.Random(32)
    mk.step = 20

    def dense(z, _):
        return signs(r, z // 2 - 1)

    def one(name, plan):
        """plan: (stereo, rest) per frame, whole-frame tiles with dense lines."""
        mk.write(out, name, [mk.make(k, [2048], dense, s, t, r) for k, (s, t) in enumerate(plan)])

    level = lambda v: ub(v, 5)
    start = "0000"  # no coding-domain part, all tiles, no update, start unchanged
    zeros = "01" * 5
    for i in range(10):
        p = (0.35, 0.5, 0.5, 0.65)[i % 4]
        one(f"own-{i}", [(SAME, start + "1" + level(20) + ("10" + level(20)) * 7 + bits(r, 260, p)) for _ in range(40)])
        one(f"before-{i}", [(SAME, start + "1" + level(20) + "0" * 7 + zeros + bits(r, 260, p)) for _ in range(40)])
    types = ("P" * 6 + "A", "P" * 7, "PPPAPPP", "PAPAPAP", "EPPEPPE", "PPEPPPE")
    for i in range(18):
        kind = types[i % 6]
        text = "".join({"P": "11", "A": "10" + level(24), "E": "0"}[t] for t in kind)
        zero = zeros * (1 + kind.count("A")) + "00" * 6 * kind.count("E")
        one(f"between-{i}-{kind}", [(SAME, start + "1" + level(20) + text + zero + bits(r, 220, (0.35, 0.5, 0.65)[i // 6])) for _ in range(40)])
    # stereo parameters without a reference to the frame before, each twice
    fixed = [a + b + c for a in ("10", "11") for b in "01" for c in ("10", "11")]
    for i in range(24):
        plan = []
        for _ in range(20):
            plan += [(fixed[i % 8] + bits(r, 330, (0.35, 0.5, 0.65)[i // 8]), "")] * 2
        one(f"stereo-{i}-{fixed[i % 8]}", plan)
    # with a reference: two frames of equal channels before and after
    timed = [a + b + c for a in ("0", "10", "11") for b in "01" for c in ("0", "10", "11") if a == "0" or b == "0" or c == "0"]
    for i, t in enumerate(timed + [x for x in timed if x[0] == "0"]):
        plan = []
        for _ in range(10):
            plan += [(SAME, start + "1" + level(20) + "11" * 7 + bits(r, 200))] * 2 + [(t + bits(r, 330, 0.4), "")]
        one(f"timed-{i}-{t}", plan)
    for i, way in enumerate("01"):
        plan = []
        for k in range(40):
            step = r.choice(("00", "01", "10", "11"))
            plan.append((SAME, "000" + "1" + step + way + "1" + level(20) + "11" * 7 + bits(r, 200)))
        one(f"start-{way}", plan)
    # the second signal: lines in one frame or tile only
    none = lambda z, i: []
    small = [128] * 8 + [1024]
    for key, text in STEREO.items():
        for name, when, sizes, lines, sent in (
            ("frame", {5, 20}, [2048], dense, True),
            ("unsent", {5, 20}, [2048], dense, False),
            ("tile", {5, 20}, small, lambda z, i: dense(z, i) if i == 4 else [], True),
            ("sparse", {5, 20}, [2048], lambda z, i: [int(j % 80 == 41) for j in range(1000)], True),
            ("all", set(range(40)), [2048], dense, True),
            ("alltiles", set(range(40)), small, dense, True),
        ):
            frames = []
            for k in range(40):
                on = k in when
                frames.append(mk.make(k, sizes if on else [2048], lines if on else none, text, "0", r, sent=sent))
            mk.write(out, f"second-{key}-{name}", frames)


LAYOUTS = ([2048], [1024, 1024], [512] * 4, [256] * 8, [128] * 16, [1024, 512, 256, 128, 128], [512, 256, 128, 128, 128, 128, 256, 512],
           [128, 128, 256, 512, 1024], [128] * 8 + [1024], [1024] + [128] * 8, [512, 128, 128, 256, 1024])
STEREO_BANDS = 20


def unfilled(name, extra=()):
    """The shortest bit strings no known code starts with or is the start of."""
    codes = set(TABLES[name].values()) | set(extra)

    def walk(prefix):
        if prefix in codes:
            return []
        if not any(c.startswith(prefix) for c in codes):
            return [prefix]
        return walk(prefix + "0") + walk(prefix + "1")

    return walk("")


def level_below_6(q):
    """Not the code from 6 on, which r3 wrote all the same."""
    return "1" if q == 0 else "0" + "1" * (abs(q) - 1) + "0" + ("1" if q > 0 else "0")


LEVEL_FROM_6 = {6: "1", 7: "00", 8: "0100", 9: "011", 10: "01010", 11: "010110"}


def level_alone(q):
    m = abs(q)
    if m < 6:
        return level_below_6(q)
    return "011111" + (LEVEL_FROM_6[m] if m < 12 else "010111" + ub(m - 12, 5)) + ("1" if q > 0 else "0")


def level_step(d):
    m = abs(d)
    if m == 0:
        return "0"
    size = "0" * (m - 1) + "1" if m < 8 else "0" * 7 + ("1" * (m - 8) + "0" if m < 13 else "11111" + ub(m - 13, 6))
    return "1" + size + ("1" if d > 0 else "0")


def correlation_step(p, i):
    m, largest = abs(i - p), max(p, 10 - p)
    return "1" * m + "0" * (m < largest) + (("1" if i < p else "0") if m and p - m >= 0 and p + m <= 10 else "")


PHASES = ("0", "100", "1011", "1101", "1111", "1110", "1100", "1010")


def parameters(levels, indices, phases, steps=False, alone=level_alone):
    """Stereo parameters without a reference to the frame before; steps: levels from the band before."""
    out, p, q = ["10" if steps else "11", "1", "11"], 0, 0
    for level, i, phase in zip(levels, indices, phases):
        out.append((level_step(level - q) if steps else alone(level)) + correlation_step(p, i) + ("" if i == 10 else PHASES[phase]))
        p, q = i, level
    return "".join(out)


def recon(sizes):
    return [z // max(1, z // 256) for z in sizes for _ in range(max(1, z // 256))]


def owned(sizes):
    """How many reconstruction tiles of a frame take its own upper band parameters; the others take the next frame's."""
    at, own = 0, 0
    for z in recon(sizes):
        own += at + z + z // 2 <= 1024
        at += z
    return own


def set_r3(mk, out):
    r = random.Random(33)
    level = lambda v: ub(v, 5)
    same = parameters([0] * STEREO_BANDS, [0] * STEREO_BANDS, [0] * STEREO_BANDS)
    open_vectors = lambda: "".join("1" + bits(r, 7) for _ in range(6))

    def chosen(sizes, text):
        n = len(recon(sizes))
        return "1" + "0" * (n // 2) + "1" + "10"[n % 2] + text + "0" * (n - 1 - n // 2)

    def upper(tiles):
        """All tiles, start unchanged, every level 60 dB, noise."""
        return "000" + "1" + level(20) + "0" * (tiles - 1) + "01" * 5 + "00" * 6 * (tiles - 1) + "0" + open_vectors()

    def write(name, plan):
        """plan: per frame the subframe sizes, a function that gives the last subframe's bits after the superframe header from the
        number of tiles the upper band covers, and optionally the other subframes' bits, the steps, the lines and the header."""
        frames, waiting = [], 0
        for k, f in enumerate(plan):
            sizes, n = f["sizes"], len(f["sizes"])
            own = owned(sizes)
            text = f["bits"](waiting + own * (not f.get("coded")))
            waiting = (len(recon(sizes)) - own) * (not f.get("coded"))
            exts = list(f.get("others") or [None] * (n - 1)) + [text]
            header = f.get("header", HEADER) if k % 10 == 0 else "0"
            if k % 10 == 0 or exts[0] is not None:
                exts[0] = header + (exts[0] or "")
            tiles = []
            for i, z in enumerate(sizes):
                c = f["lines"](z, i) if "lines" in f else signs(r, z // 2 - 1)
                tiles.append(mk.tile(z, [c, []], exts[i], step=f.get("steps", {}).get(i, 20), transform="all", sent=[int(any(c)), 0]))
            frames.append(mk.frame(tiles, first=k == 0))
        mk.write(out, name, frames)

    whole = [2048]
    plain = {"sizes": whole, "bits": lambda n: chosen(whole, same) + "0" + upper(n)}

    # codes of the levels that are not known, each followed by random bits
    kinds = {"intra": lambda n: ("10" + level(20)) * (n - 1), "inter": lambda n: "0" * (n - 1) + "01" * 5, "between": lambda n: "11" * (n - 1) + "01" * 5}
    for name, types in kinds.items():
        prefixes = unfilled(name, [TABLES["intra escape"]] if name == "intra" else [])
        items = [p for p in prefixes for _ in range(24)]
        r.shuffle(items)
        for i in range(0, len(items), 40):
            write(f"code-{name}-{i // 40}", [plain] + [
                {"sizes": whole, "bits": lambda n, p=p, types=types: chosen(whole, same) + "0" + "000" + "1" + level(20) + types(n) + p + bits(r, 220)}
                for p in items[i:i + 40]])

    # the coding-domain extension: level differences and noise levels
    flat = "1" + ub(70, 7)
    items = [p for p in unfilled("coding difference") for _ in range(24)]
    r.shuffle(items)
    sparse = lambda z, i: [r.choice((-1, 0, 0, 1)) for _ in range(z * 5 // 16)] + [1]
    for i in range(0, len(items), 40):
        write(f"difference-{i // 40}", [{"sizes": whole, "lines": sparse, "coded": True, "bits": lambda n, p=p: chosen(whole, same) + "1" + "0" + "000" + ub(22, 5) + flat + p + bits(r, 200)}
                                        for p in items[i:i + 40]])
    zero = TABLES["coding difference"]["0"]
    for i in range(2):
        write(f"noise-level-{i}", [{"sizes": whole, "lines": sparse, "coded": True, "bits": lambda n: chosen(whole, same) + "1" + "0" + "100" + ub(22, 5) + flat + zero * 11
                                    + "01" + bits(r, 12) + "110" + bits(r, 300)} for _ in range(40)])
    # its number of bands per size
    for z in (2048, 1024, 512, 256, 128):
        items = [v for v in range(32) for _ in range(3)]
        r.shuffle(items)
        for i in range(0, len(items), 48):
            plan = []
            for v in items[i:i + 48]:
                body = lambda first, v=v: ("0" if first else "") + "000" + ub(v, 5) + flat + bits(r, 260 if z > 256 else 160)
                n = 2048 // z
                plan.append({"sizes": [z] * n, "lines": sparse, "coded": True, "others": [body(j == 0) for j in range(n - 1)],
                             "bits": lambda t, body=body, n=n, z=z: chosen([z] * n, same) + "1" + body(n == 1)})
            write(f"bands-{z}-{i // 48}", plan)

    # the second signal over changes of the tile size
    def layouts(i):
        return LAYOUTS[4] if i % 4 == 3 else r.choice(LAYOUTS)

    def loud(sizes):
        return {i: r.randrange(8, 32) for i in range(len(sizes))}

    def random_parameters(low=0):
        return parameters([r.randrange(-6, 7) for _ in range(20)], [r.randrange(low, 11) for _ in range(20)], [r.randrange(8) for _ in range(20)], alone=level_below_6)

    for i in range(10):
        text = parameters([0] * 20, [10] * 20, [0] * 20) if i < 3 else random_parameters()
        plan = []
        for k in range(50):
            sizes = layouts(k if i % 3 else 3) if i else LAYOUTS[4]
            t = random_parameters() if i > 7 else text
            plan.append({"sizes": sizes, "steps": loud(sizes), "bits": lambda n, sizes=sizes, t=t: chosen(sizes, t) + "0" + upper(n)})
        write(f"second-{i}", plan)
    # frames without stereo parameters, silent and not
    for i in range(3):
        plan = []
        for k in range(40):
            f = {"sizes": whole, "bits": lambda n, t=random_parameters(): chosen(whole, t) + "0" + upper(n)}
            if k % 7 == 3:
                f["bits"] = lambda n: "0" + upper(n)
                if i:
                    f["lines"] = lambda z, _: []
                if i == 2:
                    f["bits"] = lambda n: "0"
            plan.append(f)
        write(f"without-{i}", plan)
    # large level steps
    for i in range(3):
        plan = []
        for k in range(40):
            q, levels = 0, []
            for _ in range(20):
                q = max(-60, min(60, q + r.choice((-1, 1)) * r.randrange(6, (10, 14, 40)[i])))
                levels.append(q)
            plan.append({"sizes": whole, "bits": lambda n, levels=levels: chosen(whole, parameters(levels, [r.randrange(8)] * 20, [r.randrange(8)] * 20, True)) + "0" + upper(n)})
        write(f"steps-{i}", plan)
    # parameters at other tiles, and at several
    for i in range(6):
        plan = [plain, plain]
        for k in range(40):
            sizes = LAYOUTS[4] if i == 5 else whole
            n = len(recon(sizes))
            at = {k % n} if i < 2 else {k % n, r.randrange(n)} if i < 4 else set(r.sample(range(n), 3))
            t = "1" + "".join("1" + ("01"[i] if i < 2 else r.choice("01")) + parameters([r.choice((-3, 0, 3))] * 20, [r.choice((0, 2, 10))] * 20, [r.choice((0, 2, 6))] * 20)
                              if j in at else "0" for j in range(n))
            plan.append({"sizes": sizes, "bits": lambda n, t=t: t + "0" + upper(n)})
            plan.append(plain)
        write(f"anchors-{i}", plan)
    # fields that are 0 in all files: parameter updates and vectors for some of the tiles
    for i in range(2):
        write(f"vectors-{i}", [plain if k % 3 == 0 else {"sizes": whole, "bits": lambda n: chosen(whole, same) + "0" + "000" + "1" + level(20) + "0" * (n - 1) + "01" * 5
                                                         + "00" * 6 * (n - 1) + "1" + bits(r, 400)} for k in range(60)])
        write(f"update-upper-{i}", [plain if k % 3 == 0 else {"sizes": whole, "bits": lambda n: chosen(whole, same) + "0" + "001" + bits(r, 300)} for k in range(60)])
        write(f"update-coding-{i}", [plain if k % 3 == 0 else {"sizes": whole, "lines": sparse, "coded": True, "bits": lambda n: chosen(whole, same) + "1" + "1" + bits(r, 300)}
                                     for k in range(60)])
    # which tiles the upper band covers, for other numbers of tiles
    for i in range(3):
        plan = []
        for k in range(50):
            sizes = r.choice(LAYOUTS)
            plan.append({"sizes": sizes, "bits": lambda n, sizes=sizes: chosen(sizes, same) + "0" + "110" + bits(r, 1) + ub(r.randrange(n - 1), max(1, (n - 1).bit_length()))
                         + "00" + "1" + level(20) + bits(r, 160)})
        write(f"split-{i}", plan)
    # the superframe header, one bit turned at a time
    state = r.getstate()
    for i in range(-1, len(HEADER)):
        r.setstate(state)
        header = HEADER if i < 0 else HEADER[:i] + "10"[int(HEADER[i])] + HEADER[i + 1:]
        plan = []
        for k in range(14):
            f = dict(plain)
            if k % 4 == 2:
                f = {"sizes": whole, "lines": sparse, "coded": True, "bits": lambda n: chosen(whole, same) + "1" + "0" + "000" + ub(22, 5) + flat + zero * 11 + "".join("0" + bits(r, 6) for _ in range(12)) + upper(n)}
            elif k % 4 == 1:
                f["bits"] = lambda n, t=random_parameters(): chosen(whole, t) + "0" + upper(n)
            if k == 10:
                f["header"] = header
            plan.append(f)
        write(f"header-{i + 1:02d}", plan)


def set_r4(mk, out):
    r = random.Random(34)
    level = lambda v: ub(v, 5)
    whole = [2048]
    same = [0] * STEREO_BANDS
    anything = lambda: ([r.randrange(-13, 14) for _ in same], [r.randrange(11) for _ in same], [r.randrange(8) for _ in same])
    flat = "1" + ub(70, 7)
    sparse = lambda z, i: [r.choice((-1, 0, 0, 1)) for _ in range(z * 5 // 16)] + [1]

    def at(tiles, chosen):
        """The stereo part: chosen has for some tiles whether the parameters hold at the tile's start, and the parameters."""
        return "1" + "".join("1" + str(int(chosen[j][0])) + parameters(*chosen[j][1]) if j in chosen else "0" for j in range(tiles))

    def middle(sizes, values):
        n = len(recon(sizes))
        return at(n, {n // 2: (n % 2 == 0, values)})

    def upper(tiles):
        return "1" + level(20) + "0" * (tiles - 1) + "01" * 5 + "00" * 6 * (tiles - 1) + "0" + "".join("1" + bits(r, 7) for _ in range(6))

    def frame(sizes, text, first, header=HEADER, others=None, lines=None):
        exts = list(others or [None] * (len(sizes) - 1)) + [text]
        exts[0] = header + (exts[0] or "")
        tiles = []
        for i, z in enumerate(sizes):
            c = lines(z, i) if lines else signs(r, z // 2 - 1)
            tiles.append(mk.tile(z, [c, []], exts[i], step=20 if lines else r.randrange(8, 32), transform="all", sent=[1, 0]))
        return mk.frame(tiles, first=first)

    def write(name, plan):
        """plan: frames as (sizes, function of the number of tiles the upper band part is for, options), each in a packet of its own."""
        frames, waiting = [], 0
        for sizes, text, options in plan:
            own = owned(sizes)
            frames.append(frame(sizes, text(waiting + own), not frames, **options))
            waiting = len(recon(sizes)) - own
        mk.write(out, name, frames, alone=True)

    def plain(sizes=whole, values=None):
        return sizes, lambda n: middle(sizes, values or (same,) * 3) + "0" + "000" + upper(n), {}

    def between_plain(name, items, most=40):
        for i in range(0, len(items), most):
            write(f"{name}-{i // most}", [plain()] + [f for item in items[i:i + most] for f in (item, plain())])

    # codes, each followed by random bits
    items = [(whole, lambda n, p=p: middle(whole, (same,) * 3) + "0" + "000" + "1" + level(20) + "11" * (n - 1) + "01" * 5 + p + bits(r, 260), {})
             for p in unfilled("between") for _ in range(14)]
    r.shuffle(items)
    between_plain("code-between", items)
    zero = TABLES["coding difference"]["0"]
    items = [(whole, lambda n, p=p: middle(whole, (same,) * 3) + "1" + "0" + "100" + ub(22, 5) + flat + zero * 11 + "01" + bits(r, 12) + p + bits(r, 300), {"lines": sparse})
             for p in ("1100110", "1101010", "1101001") for _ in range(24)]
    r.shuffle(items)
    between_plain("noise-level", items)
    # levels of the stereo part without prediction, one size per frame
    between_plain("stereo-level", [plain(whole, ([m if i % 2 else -m for i in range(20)], same, same)) for m in [*range(5, 28), 30, 36, 43] for _ in range(2)])
    # parameters at every tile, and at several
    for name, sizes in (("whole", whole), ("mixed", LAYOUTS[6])):
        n = len(recon(sizes))
        sets = [{j: way} for j in range(n) for way in (0, 1)] * 2 + [{j: r.randrange(2) for j in r.sample(range(n), 2 + k % 3)} for k in range(24)]
        between_plain(f"anchors-{name}", [(sizes, lambda t, s=s, n=n: at(n, {j: (way, anything()) for j, way in s.items()}) + "0" + "000" + upper(t), {}) for s in sets], 50)
    # every split of the tiles the upper band covers
    items = []
    for sizes in LAYOUTS:
        n = len(recon(whole)) - owned(whole) + owned(sizes)
        for e in (0, 1):
            for v in range(n):
                size = (n - 2).bit_length() if n > 2 else 0
                covered = v + 1 if e else n - 1 - v
                if v >> size == 0 and covered:
                    items.append((sizes, lambda t, sizes=sizes, e=e, v=v, size=size, covered=covered: middle(sizes, (same,) * 3) + "0" + "110" + str(e)
                                  + (ub(v, size) if size else "") + "00" + upper(covered), {}))
    between_plain("split", items, 50)
    # the field of the superframe header that the encoder varies
    for i, field in enumerate(FIELDS):
        header = HEADER[:75] + field + "10100000"
        plan = []
        for k in range(24):
            sizes, text, options = plain(r.choice(LAYOUTS[:4]) if k % 6 == 5 else whole, ([r.randrange(-27, 28) if k % 3 else r.randrange(-1, 2) for _ in same],
                                         [r.randrange(11) if k % 3 else r.randrange(3) for _ in same], [r.randrange(8) if k % 3 else r.choice((3, 4, 4, 5)) for _ in same]))
            plan.append((sizes, text, {**options, "header": header}))
        write(f"field-{i}", plan)
    # all parts at once: random bits, drawn again until the reader takes them, and cut where it stops
    import wma_pro_32k as reader

    def drawn(fixed, read):
        while True:
            taken = reader.Reader(fixed + bits(r, 1500, r.choice((0.35, 0.5, 0.65))))
            try:
                read(taken)
                return taken.b[:taken.p]
            except (reader.Unreadable, IndexError):
                pass

    for i in range(8):
        frames, waiting = [], []
        for k in range(50):
            sizes = r.choice([x for x in LAYOUTS if x != [128] * 16])
            exts, coded = [], []
            for j, z in enumerate(sizes):
                on = r.random() < (0, 0.5, 0.9)[i % 3]
                text = drawn(("0" if not any(coded) else "") + bits(r, 3) + ub(r.randrange(32), 5) + flat, lambda t: reader.read_coding(t, z * 5 // 16 + 1, z, not any(coded))) if on else None
                coded.append(on)
                exts.append(text)
            tiles = reader.recon_tiles(k, {"subframes": [{"at": sum(sizes[:j]), "size": z} for j, z in enumerate(sizes)]})
            region = waiting + [coded[j] for at_, z, j in tiles if reader.upper_owner(at_, z) == k]
            waiting = [coded[j] for at_, z, j in tiles if reader.upper_owner(at_, z) > k]
            text = middle(sizes, anything()) + ("1" + exts[-1] if coded[-1] else "0")
            if not all(region):
                text += drawn("0" + "0" + "0" + "1" + level(20), lambda t: reader.read_upper(t, region, {"start": reader.START}))
            frames.append(frame(sizes, text, not frames, others=exts[:-1], lines=sparse))
        mk.write(out, f"random-{i}", frames, alone=True)


def set_r5(mk, out):
    r = random.Random(35)
    level = lambda v: ub(v, 5)
    whole, same = [2048], parameters([0] * STEREO_BANDS, [0] * STEREO_BANDS, [0] * STEREO_BANDS)
    middle = "1" + "0" * 4 + "11" + same + "000"
    vectors = lambda: "0" + "".join("1" + bits(r, 7) for _ in range(6))
    flat = "1" + ub(70, 7)
    sparse = lambda z, i: [r.choice((-1, 0, 0, 1)) for _ in range(z * 5 // 16)] + [1]
    plain = lambda: (middle + "0" + "000" + "1" + level(20) + "0" * 7 + "01" * 5 + "00" * 42 + vectors(), {})

    def write(name, items):
        """Each item in a packet of its own and followed by a plain frame."""
        for i in range(0, len(items), 50):
            frames = []
            for text, options in [plain()] + [f for item in items[i:i + 50] for f in (item, plain())]:
                c = options.get("lines", lambda z, _: signs(r, z // 2 - 1))(2048, 0)
                frames.append(mk.frame([mk.tile(2048, [c, []], options.get("header", HEADER) + text, step=20, transform="all", sent=[1, 0])], first=not frames))
            mk.write(out, f"{name}-{i // 50}", frames, alone=True)

    fields = ["0100", "01100", "01101", "011101", "011111", "100100", "10011100", *FIELDS]
    fields += [a + ub(v, n) if n else a for a, longest in (("00", 7), ("11", 7), ("1011", 4)) for n in range(a != "1011", longest + 1) for v in range(1 << n)]
    write("start", [(plain()[0], {"header": HEADER[:75] + f + "10100000"}) for f in fields])
    zero = TABLES["coding difference"]["0"]
    write("noise-level", [(middle + "1" + "0" + "100" + ub(22, 5) + flat + zero * 11 + ("1" + ub(5, 6)) * 11 + "01" + ub(20, 6) + ub(9, 6) + a + ub(v, 5), {"lines": sparse})
                          for a in ("1100110", "1101010", "1101001") for v in range(32)])
    run, inter = TABLES["between"]["24,1"], TABLES["inter"]
    items = []
    for tiles in (4, 5):
        for before in range(4) if tiles == 4 else range(8):
            for sign in range(8):
                # the last tiles are predicted from the tile before, three of their values not 0
                kinds = "11" * tiles + "0" * (7 - tiles)
                cells = 6 * (7 - tiles)
                text = inter["0,2"] * 3 + inter["0,0"] * (cells - 3) + TABLES["between"]["0,1"] * before + run
                items.append((middle + "0" + "000" + "1" + level(20) + kinds + "01" * 5 + text + ub(sign, 3) + ub(0, before) + vectors(), {}))
    write("longest-run", items)


def set_r6(mk, out):
    r = random.Random(36)
    level = lambda v: ub(v, 5)
    same = parameters([0] * STEREO_BANDS, [0] * STEREO_BANDS, [0] * STEREO_BANDS)
    middle = "1" + "0" * 4 + "11" + same + "000"
    vectors = lambda: "0" + "".join("1" + bits(r, 7) for _ in range(6))
    difference = lambda a, b: TABLES["coding difference"][str(b - a)]
    noise = lambda: "1" + bits(r, 6)
    quiet = (middle + "0", {})

    def write(name, items):
        """Each item in a packet of its own and followed by a frame that ends after the stereo part."""
        for i in range(0, len(items), 50):
            frames = []
            for text, options in [quiet] + [f for item in items[i:i + 50] for f in (item, quiet)]:
                c = [r.choice((-1, 0, 0, 1)) for _ in range(options.get("count", 1000))] + [1]
                frames.append(mk.frame([mk.tile(2048, [c, []], options.get("header", HEADER) + text, step=20, transform="all", sent=[1, 0])], first=not frames))
            mk.write(out, f"{name}-{i // 50}", frames, alone=True)

    def bands(flags, v, levels, rest):
        return middle + "1" + "0" + flags + ub(v, 5) + "1" + ub(levels[0], 7) + "".join(map(difference, levels, levels[1:])) + rest, {}

    strings = lambda longest: [ub(v, n) for n in range(1, longest + 1) for v in range(1 << n)]
    codes = [a + s for a in ("1100110", "1101010", "1101001") for s in strings(4)]
    codes += [a + s for a in ("11001101010", "11010101010", "11010010101") for s in strings(5)]
    write("noise-level", [bands("100", 1, [70] * 4, noise() * 3 + "01" + ub(20, 6) + ub(9, 6) + c) for c in codes])
    # v = 1: four bands of their own; v = 0: two pairs
    items = [bands("000", 1, [low, 60, 60, 60], "".join(noise() for _ in range(n))) for low in range(5) for n in (3, 4)]
    items += [bands("000", 1, [60, 60, 60, low], "".join(noise() for _ in range(n))) for low in range(5) for n in (3, 4)]
    items += [bands("000", 0, [*pair, 60, 60], "".join(noise() for _ in range(n))) for pair in ((60, 0), (0, 60), (1, 60), (60, 1), (1, 0), (1, 1), (0, 0), (2, 0)) for n in (1, 2)]
    items += [bands("100", 0, [a, b, 60, 60], "01" + ub(20 + i, 6) + ub(9 + i, 6) + code + noise()) for i, (a, b) in enumerate(((60, 50), (50, 60), (60, 60), (65, 48))) for code in ("0", "11000", "110010")]
    write("low-levels", items)
    escape, intra = TABLES["intra escape"], TABLES["intra"]
    items = []
    # eight levels of their own with 40 cells: values of 1, one of 3, and what is left
    for tail, left in (("11111110", 2), ("11111111", 1), ("111111110000", 1), ("111111110001", 0)):
        for _ in range(4):
            items.append((middle + "0" + "000" + "1" + level(20) + ("10" + level(20)) * 7 + escape + tail + "010" + intra["0,0"] * left + bits(r, 40 - left) + vectors(), {}))
    write("escape", items)
    write("start", [(middle + "0" + "000" + "1" + level(20) + "0" * 7 + "01" * 5 + "00" * 42 + vectors(), {"header": HEADER[:75] + f + "10100000", "count": 700})
                    for f in ("00", "0110", "011110", "11111100", "1111110100")])


FIELDS = ("1010", "1000", "100101", "100110", "10011110", "10011111", "0101", "011100")
SETS = {"r2": set_r2, "r3": set_r3, "r4": set_r4, "r5": set_r5, "r6": set_r6}


def main():
    if len(sys.argv) != 4 or sys.argv[1] not in SETS:
        print(__doc__)
        return 2
    out = pathlib.Path(sys.argv[3])
    out.mkdir(parents=True, exist_ok=True)
    mk = Probes(sys.argv[2])
    SETS[sys.argv[1]](mk, out)
    (out / "manifest.json").write_text(json.dumps(mk.files))
    print(len(mk.files), "files,", sum(mk.files.values()), "frames")
    return 0


if __name__ == "__main__":
    sys.exit(main())
