#!/usr/bin/env python3
"""Crafted streams of the 32 kbit/s mode of WMA Professional (docs/design/wma-pro-decoding.md, "The 32 kbit/s mode").

    python3 make_wma_pro_32k_probes.py <set> <template.wma> <folder>

The template is any long file of the mode (the workflow encodes one); only its header and packet sizes are used. Every frame codes
the first channel with known lines and carries an extended header whose bits are partly random, so that the output shows what each
code means. Set r2: codes of the levels, codes of the stereo parameters, start lines, the second signal.
"""

import json
import pathlib
import random
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
from make_wma_pro_layer_probes import Maker, signs  # noqa: E402
from wma_pro_stream import build_file, ub, write_frame  # noqa: E402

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

    def write(self, out, name, frames):
        (out / f"{name}.wma").write_bytes(build_file(self.raw, [write_frame(f, self.par) for f in frames]))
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


SETS = {"r2": set_r2}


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
