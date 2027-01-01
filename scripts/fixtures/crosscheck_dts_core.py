#!/usr/bin/env python3
"""Cross-check of the analyzer's integer DTS core (docs/design/dts-xll-core.md) with FFmpeg 8.0.1's fixed-point output, sample for sample, on core frames with random
values from fixed seeds: every tool of the core in random combinations, the largest slots the filter banks can get, and the frames at twice the sampling frequency through
a lossless extension with residuals of 0. It also

- compares the core of the scripts (dts_integer_core.py) with FFmpeg on a part of these frames,
- compares the fixtures DtsIntegerCoreTests holds by hash with FFmpeg and with those hashes, which come from here, and
- measures the LFE channel's step and the two taps that double it, and compares them with dts_core_tables.json.

The analyzer's samples come from Encspect.PcmDump --integer-core (build it in Release first). No FFmpeg source was read: it runs as a program.

    python3 scripts/fixtures/crosscheck_dts_core.py [--pcmdump COMMAND] [--keep FOLDER]
"""

import argparse
import array
import hashlib
import json
import math
import pathlib
import random
import re
import shlex
import subprocess
import sys
import tempfile

sys.dont_write_bytecode = True

import dts_coded  # noqa: E402
import dts_integer_core  # noqa: E402
import dts_model as m  # noqa: E402
import dts_xll_encoder  # noqa: E402
import tool_versions  # noqa: E402
from crosscheck_dts_pcm import DEFAULT_PCMDUMP, wave_rank  # noqa: E402

ROOT = pathlib.Path(__file__).resolve().parents[2]
FIXTURES = ROOT / "tests" / "fixtures" / "dts"
TESTS = ROOT / "tests" / "Encspect.Tests" / "Formats" / "Dts" / "DtsIntegerCoreTests.cs"
MEASURED = pathlib.Path(__file__).with_name("dts_core_tables.json")

FRAMES = 6
SEEDS = 12
DOUBLED_SEEDS = 3
# The channels of AMODE in the core's order (Table 5-4).
ARRANGEMENTS = {0: ["front center"], 2: ["front left", "front right"], 5: ["front center", "front left", "front right"], 6: ["front left", "front right", "back center"],
                7: ["front center", "front left", "front right", "back center"], 8: ["front left", "front right", "back left", "back right"],
                9: ["front center", "front left", "front right", "back left", "back right"]}
# AMODE: the asset's speaker activity mask (Table 7-10) and the channel set's mask (Table 6-22); the LFE channel adds 8 and 0x20.
MASKS = {0: (0x1, 0x1), 2: (0x2, 0x6), 5: (0x3, 0x7), 6: (0x12, 0x46), 7: (0x13, 0x47), 8: (0x6, 0x1E), 9: (0x7, 0x1F)}

# Each case: what it fixes of the random frames. "vary": the active subbands and the joint sources change from frame to frame.
CASES = [
    dict(),
    dict(rate=31),
    dict(amode=2, lff=0, adpcm=False, transient=False),
    dict(amode=0, lff=0, filts=0),
    dict(amode=5, lff=0, joinx=[0, 1, 1], vary=True),
    dict(amode=9, joinx=[0, 0, 0, 1, 2], vary=True),
    dict(amode=5, lff=0, joinx=[2, 0, 2], vary=True),  # a source after the channel
    dict(amode=2, lff=0, joinx=[2, 0], vary=True, hflag=1),
    dict(amode=8, scale=(90, 122), spread=2.2),  # loud, clipped
    dict(amode=2, scale=(100, 125), spread=2, abits=[11, 12, 13], subs=[32, 32], vqsub=[32, 32]),
    dict(amode=7, lff=0, subs=[32, 32, 32, 32], vqsub=[1, 1, 1, 1]),
    dict(amode=2, lff=0, scale=(118, 125), subs=[32, 32], vqsub=[1, 1], adpcm=False),  # slots near the largest there is
    dict(amode=2, lff=0, scale=(118, 125), spread=2, abits=[5, 8, 11]),  # adjusted scale factors beyond 24 bits
    dict(amode=9, scale=(0, 40)),
    dict(amode=6, scale=(60, 90), subs=[8, 8, 8], vqsub=[4, 8, 6]),
]
# The cases also compared at twice the sampling frequency.
DOUBLED = (0, 2, 3, 5, 8, 9, 10, 11, 14)


def channel_values(rng, o, k, subs, vqsub, joinx, ssc):
    row = {name: [0] * 32 for name in ("abits", "tmode", "scale0", "scale1", "pmode", "pvq", "join", "vq")}
    row["samples"] = [None] * 32
    row["join_shuff"] = o["shuff"][k]
    for n in range(vqsub[k]):
        abits = rng.choice(o["abits"])
        row["abits"][n] = abits
        if not abits:
            continue
        if ssc > 1 and o["transient"]:
            row["tmode"][n] = rng.randrange(ssc)
        row["scale0"][n], row["scale1"][n] = rng.randrange(*o["scale"]), rng.randrange(*o["scale"])
        _, low, high = dts_coded.value_range(abits, o["sel"][k][abits - 1] if abits <= 10 else 0)
        row["samples"][n] = [max(low, min(high, int(rng.gauss(0, max(1, (high - low) / o["spread"]))))) for _ in range(8 * ssc)]
    for n in range(vqsub[k], subs[k]):
        row["vq"][n], row["scale0"][n] = rng.randrange(1024), rng.randrange(*o["scale"])
    for n in range(subs[k]):
        if o["adpcm"] and rng.random() < o.get("share", 0.5):
            row["pmode"][n], row["pvq"][n] = 1, rng.randrange(4096)
    if joinx[k]:
        # The codes of JOIN_SHUFF 5 (6 bits) and 6 (7 bits) start at the index 64.
        lowest, highest = {5: (64, 127), 6: (64, 128)}.get(o["shuff"][k], (0, 128))
        for n in range(subs[k], subs[joinx[k] - 1]):
            row["join"][n] = rng.randrange(lowest, highest + 1)
    return row


def stream(seed, case):
    """(descriptions, bytes) of FRAMES core frames of one size."""
    rng = random.Random(seed)
    amode, lff = case.get("amode", 9), case.get("lff", 2)
    channels = m.primary_channels(amode)
    books = [1, 3, 3, 3, 3, 7, 7, 7, 7, 7]
    sel = [[rng.randrange(books[a] + 1) for a in range(10)] for _ in range(channels)]
    adj = {(ch, a + 1): rng.randrange(4) for ch in range(channels) for a in range(10) if sel[ch][a] < books[a]}
    o = dict(abits=[0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 16, 20, 23, 26], adpcm=True, transient=True, scale=(20, 80), spread=6)
    o.update(case)
    o["sel"] = sel

    def layout():
        subs = case.get("subs") or [rng.randrange(20, 33) for _ in range(channels)]
        if case.get("joinx") and case.get("vary"):
            subs = [rng.choice([8, 12, 20, 32]) for _ in range(channels)]
        vqsub = case.get("vqsub") or [rng.randrange(max(1, s - 8), s + 1) for s in subs]
        joinx = list(case.get("joinx") or [0] * channels)
        if case.get("vary"):
            joinx = [j if rng.random() < 0.7 else 0 for j in joinx]
        return subs, vqsub, joinx

    fixed = layout()
    # Frames of one size, of two subsubframes or more: FFmpeg loses the LFE channel's history where the size grows or a frame has fewer than 8 decimated samples.
    sscs = [rng.randrange(2, 5) for _ in range(rng.randrange(1, 4))]
    extra = dict(sel=sel, thuff=[rng.randrange(4) for _ in range(channels)], aspf=rng.randrange(2), dynf=rng.randrange(2), range=rng.randrange(256), dialnorm=rng.randrange(16))
    descriptions = []
    for index in range(FRAMES):
        subs, vqsub, joinx = layout() if case.get("vary") else fixed
        o["shuff"] = [rng.choice([4, 4, 5, 6]) for _ in range(channels)]
        subframes = []
        for ssc in sscs:
            frame = dict(ssc=ssc, channels=[channel_values(rng, o, k, subs, vqsub, joinx, ssc) for k in range(channels)])
            if lff:
                frame["lfe"] = [rng.randrange(-128, 128) for _ in range(4 * ssc)]
                frame["lfe_index"] = rng.randrange(124)
            subframes.append(frame)
        descriptions.append(dict(amode=amode, lff=lff, filts=case.get("filts", rng.randrange(2)), hflag=case.get("hflag", rng.randrange(2) if index else 1),
                                 rate=case.get("rate", 15), subs=subs, vqsub=vqsub, joinx=joinx, adj=adj, subframes=subframes))
    return descriptions, b"".join(m.values_frame(d, **extra) for d in descriptions)


def split_frames(data):
    frames, at = [], 0
    while at < len(data):
        size = ((int.from_bytes(data[at:at + 12], "big") >> 36) & 0x3FFF) + 1
        frames.append(data[at:at + size])
        at += size
    return frames


def with_lossless_extension(descriptions, data):
    """The stream at twice the sampling frequency: after each core frame an extension substream whose lossless residuals are 0, so that a decoder writes the core."""
    amode, lff = descriptions[0]["amode"], descriptions[0]["lff"]
    speakers, mask = MASKS[amode]
    channels = len(ARRANGEMENTS[amode])
    if lff:
        speakers, mask, channels = speakers | 8, mask | 0x20, channels + 1
    out = b""
    for core, d in zip(split_frames(data), descriptions):
        count = 512 * sum(sf["ssc"] for sf in d["subframes"])
        segment = min(count.bit_length() - 1, 8)
        sets = [dts_xll_encoder.ChannelSet([[0] * count for _ in range(channels)], mask, rate=96000, residual=0)]
        frame = dts_xll_encoder.frame(sets, count.bit_length() - 1 - segment, segment, lambda a, b: "linear")
        out += core + dts_xll_encoder.unit(frame, channels, speakers, 96000, 24, count)
    return out


def ffmpeg_core(path, names, doubled):
    """FFmpeg's samples in 24 bits, the channels of a sample together in the order of names (the core's)."""
    options = [] if doubled else ["-core_only", "1"]
    command = ["ffmpeg", "-v", "error", "-nostdin", "-f", "dts", *options, "-flags", "+bitexact", "-i", str(path), "-f", "s32le", "-c:a", "pcm_s32le", "-"]
    result = subprocess.run(command, capture_output=True)
    if result.returncode != 0 or result.stderr:
        raise SystemExit(f"{path.name}: FFmpeg did not decode it: {result.stderr.decode(errors='replace')[:300]}")
    samples = array.array("i", result.stdout)
    count = len(names)
    out = array.array("i", bytes(len(samples) * 4))
    for position, channel in enumerate(sorted(range(count), key=lambda c: (wave_rank(names[c]), c))):
        out[channel::count] = array.array("i", (v >> 8 for v in samples[position::count]))
    return out


def analyzer_cores(command, paths, doubled, folder):
    folder.mkdir(parents=True, exist_ok=True)
    result = subprocess.run([*shlex.split(command), "--integer-core", *(["--doubled"] if doubled else []), str(folder), *map(str, paths)], capture_output=True, text=True)
    if result.returncode != 0:
        raise SystemExit("PcmDump failed: " + result.stderr[:2000])
    return [array.array("i", (folder / f"{i:04d}-{path.name}.core").read_bytes()) for i, path in enumerate(paths)]


def differing(a, b, channels):
    if len(a) != len(b):
        return f"{len(a) // channels} samples, FFmpeg {len(b) // channels}"
    count = sum(x != y for x, y in zip(a, b))
    return f"{count} of {len(a)} samples differ" if count else None


def python_core(descriptions):
    core = dts_integer_core.Core(len(descriptions[0]["subs"]), descriptions[0]["lff"] > 0)
    out = array.array("i")
    for d in descriptions:
        out.extend(v for row in zip(*core.decode(d)) for v in row)
    return out


def check_random(args, work):
    problems = 0
    for doubled in (False, True):
        cases = []
        for number, case in enumerate(CASES):
            if doubled and number not in DOUBLED:
                continue
            for seed in range(DOUBLED_SEEDS if doubled else SEEDS):
                descriptions, data = stream(1000 * number + seed, case)
                names = ARRANGEMENTS[descriptions[0]["amode"]] + (["LFE"] if descriptions[0]["lff"] else [])
                path = work / f"{'doubled' if doubled else 'random'}-{number:02d}-{seed}.dts"
                path.write_bytes(with_lossless_extension(descriptions, data) if doubled else data)
                core = work / ("core-" + path.name)
                core.write_bytes(data)
                cases.append((path, core, names, descriptions, seed))
        mine = analyzer_cores(args.pcmdump, [c[1] for c in cases], doubled, work / f"dump-{int(doubled)}")
        compared = 0
        for (path, _, names, descriptions, seed), samples in zip(cases, mine):
            theirs = ffmpeg_core(path, names, doubled)
            compared += len(theirs)
            found = differing(samples, theirs, len(names))
            if found:
                problems += 1
                print(f"{path.name}: the analyzer's core: {found}")
            if not doubled and seed == 0:
                found = differing(python_core(descriptions), theirs, len(names))
                if found:
                    problems += 1
                    print(f"{path.name}: dts_integer_core.py: {found}")
        print(f"{len(cases)} random streams at {'twice the sampling frequency' if doubled else 'the sampling frequency of the core'}: {compared} samples compared")
    return problems


def check_fixtures(args, work):
    """The fixtures whose core DtsIntegerCoreTests holds by the SHA-256 of its samples (32-bit little endian)."""
    held = re.findall(r'\[InlineData\("([^"]+\.dts)", "([0-9a-f]{64})"\)\]', TESTS.read_text(encoding="utf-8"))
    if not held:
        raise SystemExit(f"no fixture hashes found in {TESTS.name}")
    mine = analyzer_cores(args.pcmdump, [FIXTURES / name for name, _ in held], False, work / "dump-fixtures")
    problems = 0
    for (name, digest), samples in zip(held, mine):
        names = json.loads((FIXTURES / name).with_suffix(".expected.json").read_text(encoding="utf-8"))["streams"][0]["channel_layout"]
        theirs = ffmpeg_core(FIXTURES / name, names, False)
        found = differing(samples, theirs, len(names))
        actual = hashlib.sha256(theirs.tobytes()).hexdigest()
        if found or actual != digest:
            problems += 1
            print(f"{name}: {found or 'equal to the analyzer'}; FFmpeg's samples hash to {actual}, {TESTS.name} holds {digest}")
    print(f"{len(held)} fixtures compared with FFmpeg and with the hashes of {TESTS.name}")
    return problems


def lfe_frames(count, doubled):
    """Frames of silent stereo with random LFE samples and large scale factors, and what each decimated sample is."""
    rng = random.Random(count)
    silent = {name: [0] * 32 for name in ("abits", "tmode", "scale0", "scale1", "pmode", "pvq", "join", "vq")} | {"samples": [None] * 32}
    descriptions, values = [], []
    for _ in range(count):
        subframes = []
        for _ in range(2):
            lfe, index = [rng.randrange(-128, 128) for _ in range(16)], rng.randrange(100, 124)
            values += [(v, index) for v in lfe]
            subframes.append(dict(ssc=4, channels=[silent, silent], lfe=lfe, lfe_index=index))
        descriptions.append(dict(amode=2, lff=2, filts=0, hflag=0, rate=15, subs=[2, 2], vqsub=[2, 2], joinx=[0, 0], subframes=subframes))
    data = b"".join(m.values_frame(d) for d in descriptions)
    return (with_lossless_extension(descriptions, data) if doubled else data), values


def measure_lfe(work):
    """(step, [near, far]) as FFmpeg's LFE samples give them: the one step in units of 2^-23, and the one pair of taps, that give every sample."""
    tables = dts_integer_core.tables()
    taps, factors = tables["Lfe"], tables["ScaleFactor7"]
    names = ["front left", "front right", "LFE"]
    output = {}
    for doubled in (False, True):
        data, values = lfe_frames(24, doubled)
        path = work / f"lfe-{int(doubled)}.dts"
        path.write_bytes(data)
        output[doubled] = ffmpeg_core(path, names, doubled)[2::3]
    clip24, round_shift = dts_integer_core.clip24, dts_integer_core.round_shift

    def fits(step):
        history = [0] * 8
        for at, (value, index) in enumerate(values):
            history = [clip24((value * round_shift(factors[index] * step, 23)) >> 4)] + history[:7]
            for k in range(64):
                if clip24(round_shift(sum(taps[64 * j + k] * history[j] for j in range(8)), 23)) != output[False][64 * at + k]:
                    return False
        return True

    # Around 0.035 * 16 (C.3.7 scales the channel by 0.035, and its decimated samples are multiples of 2^-4).
    nominal = round(0.035 * 16 * 2 ** 23)
    steps = [s for s in range(nominal - 16, nominal + 17) if fits(s)]
    # The taps: least squares over y[2n] = far * x[n] + near * x[n - 1] and y[2n + 1] = near * x[n] + far * x[n - 1], then every sample decides among the integers around it.
    x, y = output[False], output[True]
    pairs = []
    for n in range(1, len(x)):
        if all(abs(v) < (1 << 23) - 1 for v in (x[n], x[n - 1], y[2 * n], y[2 * n + 1])):
            pairs.append((x[n], x[n - 1], y[2 * n], y[2 * n + 1]))
    saa = sum(a * a + b * b for a, b, _, _ in pairs)
    sab = sum(2 * a * b for a, b, _, _ in pairs)
    u = sum(a * first + b * second for a, b, first, second in pairs)
    v = sum(b * first + a * second for a, b, first, second in pairs)
    # The normal equations in (far, near): [saa sab; sab saa].
    det = saa * saa - sab * sab
    far, near = (saa * u - sab * v) * 2 ** 23 / det, (saa * v - sab * u) * 2 ** 23 / det
    found = []
    for b in range(math.floor(far) - 3, math.ceil(far) + 4):
        for a in range(math.floor(near) - 3, math.ceil(near) + 4):
            if all(round_shift(b * p + a * q, 23) == first and round_shift(a * p + b * q, 23) == second for p, q, first, second in pairs):
                found.append([a, b])
    return steps, found


def check_lfe(work):
    committed = json.loads(MEASURED.read_text(encoding="utf-8"))["lfe"]
    steps, taps = measure_lfe(work)
    if steps != [committed["step"]] or taps != [committed["doubling"]]:
        print(f"the LFE channel: FFmpeg's samples give the step {steps} and the doubling taps {taps}, {MEASURED.name} has {committed['step']} and {committed['doubling']}")
        return 1
    print(f"the LFE channel's step {steps[0]} and doubling taps {taps[0]} are the only ones that give FFmpeg's samples")
    return 0


def main():
    parser = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    parser.add_argument("--pcmdump", default=DEFAULT_PCMDUMP)
    parser.add_argument("--keep", type=pathlib.Path, help="keep the streams in this folder")
    args = parser.parse_args()
    tool_versions.require("ffmpeg")
    with tempfile.TemporaryDirectory() as temporary:
        work = args.keep or pathlib.Path(temporary)
        work.mkdir(parents=True, exist_ok=True)
        problems = check_random(args, work) + check_fixtures(args, work) + check_lfe(work)
    print(f"{problems} problems")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
