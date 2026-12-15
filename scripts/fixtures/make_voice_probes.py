#!/usr/bin/env python3
"""Writes the WMA Voice probe streams for the Windows run that compares Microsoft's decoder with the analyzer's, stage by stage
(docs/design/wma-voice-decoding-microsoft.md, "The probes"). Each stream is 8 kHz mono with every field stated and nothing left to chance (rounds 3 and 4 draw positions, signs, pitches and gains from generators seeded by the frame's number, so every stream is reproducible): fixed
LSPs, then one stage at a time (the synthesis filter's response to one frame of pulses, silence frames, hardcoded blocks, pulse sets with and
without an adaptive codebook, the postfilter and the denoise filter's strength). Not fixtures: the files are written where the
argument says (the workflow's runner, or a scratch folder) and their audio is no recording.

    make_voice_probes.py <folder> [round]
"""

import argparse
import json
import pathlib
import random
import sys

import make_voice_fixtures as f
import voice_lsp
import voice_model as v

L0 = (128, 32, 16, 16)
L1 = (60, 10, 8, 24)
L2 = (200, 50, 25, 5)


def silence(gain, lsps=L0):
    return lambda c: v.probe_frame(c, 0, lsps, gain=gain)


def hardcoded(start, gain, lsps=L0):
    return lambda c: v.probe_frame(c, 1, lsps, blocks=[{"start": start, "gain": gain}, {"start": start + 80, "gain": gain}])


def pulses(type_, pitch=20, gain=90, signs=None, first=None, second=None, lsps=L0, blocks=None):
    def make(c):
        base = {"signs": signs or [1] * 5, "first": first or [0] * 5, "second": second or [0] * 5, "gain": gain}
        count = v.FRAME_DESCRIPTORS[type_][0]
        return v.probe_frame(c, type_, lsps, pitch=pitch, blocks=blocks or [dict(base) for _ in range(count)])
    return make


def per_block(type_, pitch=200, gain=90, lsps=L0):
    def make(c):
        count = v.FRAME_DESCRIPTORS[type_][0]
        return v.probe_frame(c, type_, lsps, blocks=[{"pitch": pitch if n == 0 else 4, "signs": [1, 0, 1, 0, 1], "first": [0, 1, 2, 3, 0], "gain": gain} for n in range(count)])
    return make


PROBES = {}


def probe(name, frames, **config):
    PROBES[name] = (frames, config)


def groups_of(frames, count=24):
    """The frames padded with silence frames of gain 0 to count; more than count is a mistake, cut where the caller means it."""
    if len(frames) > count:
        raise ValueError(f"{len(frames)} frames do not fit {count}")
    out = list(frames)
    while len(out) < count:
        out.append(silence(0))
    return out


# Stage 1 and 2: the filter and the excitation, the postfilter off.
for pf, tag in ((False, "off"), (True, "on")):
    base = {"postfilter": pf, "denoise": 5, "dc_level": 3}
    probe(f"p-one-frame-{tag}", groups_of([pulses(3, gain=90, pitch=20)]), **base)  # one frame of five pulses, then silence frames of gain 0
    probe(f"p-one-frame-l1-{tag}", groups_of([pulses(3, gain=90, pitch=20, lsps=L1)] + [silence(0, L1)] * 23), **base)
    probe(f"p-one-frame-l2-{tag}", groups_of([pulses(3, gain=90, pitch=20, lsps=L2)] + [silence(0, L2)] * 23), **base)
    probe(f"p-silence-{tag}", groups_of([silence(100)] * 24), **base)
    probe(f"p-silence-ramp-{tag}", groups_of([silence(g) for g in (10, 30, 50, 70, 90, 20, 40, 60)] * 3), **base)
    probe(f"p-hardcoded-{tag}", groups_of([hardcoded(0, 40), hardcoded(33, 20)] * 12), **base)
    probe(f"p-adaptive-{tag}", groups_of([pulses(3, pitch=p, gain=g, first=[0, 1, 2, 3, 4]) for p, g in ((20, 90), (22, 100), (24, 60), (20, 120)) * 6]), **base)
    probe(f"p-types-4-5-{tag}", groups_of([pulses(t, pitch=18, gain=80, first=[1, 0, 2, 1, 0]) for t in (4, 5, 6, 7) * 6]), **base)
    probe(f"p-per-block-{tag}", groups_of([per_block(t, pitch=100 + 20 * (n % 7), gain=30) for n, t in enumerate((8, 9, 10, 11, 12, 13, 14, 15, 16) * 3)][:24]), **base)
    probe(f"p-lsp-switch-{tag}", groups_of([silence(100, L0), silence(100, L1), silence(100, L2)] * 8), **base)
    probe(f"p-mixed-{tag}", groups_of(([pulses(3, gain=90), silence(60), hardcoded(5, 30), pulses(4, pitch=25, gain=70, first=[2, 1, 0, 1, 2]),
                                       per_block(9, 150), silence(120), pulses(6, pitch=30, gain=100, first=[1, 1, 2, 3, 4]), hardcoded(90, 50), per_block(12, 180, 80)] * 3)[:24]), **base)

# The denoise strengths and the DC level, on a stream that sounds in every frame.
for strength in range(0, 16):
    probe(f"p-denoise-{strength:02d}", groups_of([pulses(3, pitch=p, gain=g, first=[0, 1, 2, 3, 4]) for p, g in ((20, 90), (22, 100), (24, 60), (20, 120)) * 6]),
          postfilter=True, denoise=strength, dc_level=3)
for dc in (8, 9):
    probe(f"p-dc-{dc}", groups_of([pulses(3, pitch=p, gain=g, first=[0, 1, 2, 3, 4]) for p, g in ((20, 90), (22, 100), (24, 60), (20, 120)) * 6]),
          postfilter=True, denoise=0, dc_level=dc)
probe("p-tilt", groups_of([pulses(3, pitch=p, gain=g, first=[0, 1, 2, 3, 4]) for p, g in ((20, 90), (22, 100), (24, 60), (20, 120)) * 6]),
      postfilter=True, denoise=5, dc_level=3, tilt=True)


def round_two():
    """The second round (docs/design/wma-voice-decoding-microsoft.md, "The probes"): what the first round's differences depend on."""
    PROBES.clear()
    off = {"postfilter": False, "denoise": 5, "dc_level": 3}
    on = {"postfilter": True, "denoise": 5, "dc_level": 3}
    for tag, lsps in (("l1", L1), ("l2", L2)):
        probe(f"r2-hardcoded-{tag}", groups_of([hardcoded(0, 40, lsps), hardcoded(33, 20, lsps)] * 12), **off)
    for gain in (10, 63):
        probe(f"r2-hardcoded-g{gain}", groups_of([hardcoded(0, gain), hardcoded(33, gain)] * 12), **off)
    # Silence, then hardcoded, then silence again: is the start-up of the first round a stream start or a start of sound.
    for tag, cfg in (("off", off), ("on", on)):
        probe(f"r2-switch-{tag}", groups_of([silence(60)] * 6 + [hardcoded(0, 40), hardcoded(33, 20)] * 3 + [silence(60)] * 6 + [hardcoded(0, 40), hardcoded(33, 20)] * 3), **cfg)
        probe(f"r2-switch-long-{tag}", groups_of([silence(60)] * 18 + [hardcoded(0, 40), hardcoded(33, 20)] * 3), **cfg)
    # Each pulse set type alone between silence frames: its gains and its excitation, not the start of the stream.
    for t in range(3, 17):
        make = per_block(t, pitch=120, gain=60) if t >= 8 else pulses(t, pitch=18, gain=60, first=[1, 0, 2, 1, 0], second=[2, 1, 0, 0, 0])
        probe(f"r2-type-{t:02d}", groups_of([silence(60)] * 6 + [make] * 6 + [silence(60)] * 12), **off)
    probe("r2-type-05-on", groups_of([silence(60)] * 6 + [pulses(5, pitch=18, gain=60, first=[1, 0, 2, 1, 0])] * 6 + [silence(60)] * 12), **on)
    probe("r2-type-09-on", groups_of([silence(60)] * 6 + [per_block(9, pitch=120, gain=60)] * 6 + [silence(60)] * 12), **on)
    probe("r2-adaptive-on", groups_of([silence(60)] * 6 + [pulses(3, pitch=p, gain=g, first=[0, 1, 2, 3, 4]) for p, g in ((20, 90), (22, 100), (24, 60), (20, 120)) * 3] + [silence(60)] * 6), **on)


SWEEP_BASES = {"b0": L0, "b1": L1, "b2": L2}
SWEEP_OFFSETS = (-0.12, -0.06, -0.025, 0.025, 0.06, 0.12)  # radians added to one LSP of the base set
IMPULSE_BASES = {**SWEEP_BASES, "b3": (100, 20, 12, 8)}
TYPES_ROUND_3 = (1, 3, 5, 7, 9, 12, 16)


def sweep_stages(base, k, offset):
    """The stage indexes whose set is the base set with LSP k moved by offset (nearest in the tables)."""
    target = voice_lsp.dequantize(base)
    target[k] += offset
    return voice_lsp.quantize(target)


def rich(type_, i, lsps):
    """Frame i of a stream that sounds in every frame: positions, signs, pitches and gains that change from frame to frame, from a generator seeded by i."""
    rng = random.Random(1000 * type_ + i)
    gain = rng.randrange(60, 111)
    if type_ == 1:
        return hardcoded(rng.randrange(0, 160), rng.randrange(10, 50), lsps)
    pitch = 16 + rng.randrange(0, 12)
    if type_ >= 8:
        return per_block(type_, pitch=rng.randrange(60, 200), gain=gain, lsps=lsps)
    positions = 1 << (5 - v.FRAME_DESCRIPTORS[type_][1])
    return pulses(type_, pitch=pitch, gain=gain, signs=[rng.randrange(2) for _ in range(5)], first=[rng.randrange(positions) for _ in range(5)],
                  second=[rng.randrange(positions) for _ in range(5)], lsps=lsps)


def round_three():
    """The third round (docs/design/wma-voice-decoding-microsoft.md, "Round 3: impulse probes"): the filter after the synthesis, measured with fixed LSPs.

    r3-sweep-<base>-<k>-<n>: one LSP of a base set moved by one of SWEEP_OFFSETS, sound in every frame, the postfilter off and on (-off, -on);
    r3-base-*: the base sets themselves. r3-impulse-*: one frame of pulses (after 0 or 9 frames of sound) between silence frames of the same LSPs (with 0 frames of sound, the group's 9 padding silence frames have the L0 LSPs; round 3 did not use those streams).
    r3-type-<t>-dn<s>-<flag>: strengths 0 to 15, DC levels and the tilt flag on several frame types, the postfilter on (and off for some).
    """
    PROBES.clear()
    for pf, tag in ((False, "off"), (True, "on")):
        cfg = {"postfilter": pf, "denoise": 5, "dc_level": 3}
        for b, lsps in SWEEP_BASES.items():
            probe(f"r3-base-{b}-{tag}", groups_of([rich(3, i, lsps) for i in range(24)]), **cfg)
            for k in range(10):
                for n, offset in enumerate(SWEEP_OFFSETS):
                    stages = sweep_stages(lsps, k, offset)
                    probe(f"r3-sweep-{b}-{k}-{n}-{tag}", groups_of([rich(3, i, stages) for i in range(24)]), **cfg)
        for b, lsps in IMPULSE_BASES.items():
            for pre in (0, 9):
                for variant, first in enumerate(([0] * 5, [3] * 5, [0, 1, 2, 3, 4])):
                    sound = [rich(3, i, lsps) for i in range(pre)]
                    probe(f"r3-impulse-{b}-p{pre}-v{variant}-{tag}",
                          groups_of(sound + [pulses(3, gain=100, pitch=20, signs=[1, 0, 1, 0, 1], first=first, lsps=lsps)] + [silence(0, lsps)] * 14), **cfg)
    for t in TYPES_ROUND_3:
        stream = groups_of([rich(t, i, L0) for i in range(24)])
        for strength in range(16):
            probe(f"r3-type-{t:02d}-dn{strength:02d}-on", stream, postfilter=True, denoise=strength, dc_level=3)
        for strength in (0, 5, 12, 15):
            probe(f"r3-type-{t:02d}-dn{strength:02d}-off", stream, postfilter=False, denoise=strength, dc_level=3)
        for dc in (0, 8, 9, 16, 31):
            probe(f"r3-type-{t:02d}-dc{dc:02d}-on", stream, postfilter=True, denoise=5, dc_level=dc)
        probe(f"r3-type-{t:02d}-tilt-on", stream, postfilter=True, denoise=5, dc_level=3, tilt=True)
        probe(f"r3-type-{t:02d}-tilt-off", stream, postfilter=False, denoise=5, dc_level=3, tilt=True)


GAINS_FILE = pathlib.Path(__file__).with_name("voice_round4_gains.json")


def tuned(name, default):
    """The gain index that tune_voice_gains.py found for a stream's family (the level its decode reaches without clipping)."""
    try:
        return json.loads(GAINS_FILE.read_text()).get(name, default)
    except OSError:
        return default


def clean(i, lsps, gain):
    """Hardcoded frame i of a stream at a stated gain index (plus a change of up to 3 from frame to frame), start positions from a generator seeded by i."""
    rng = random.Random(7000 + i)
    return hardcoded(rng.randrange(0, 160), max(0, min(63, gain + rng.randrange(-3, 4))), lsps)


def clean_stream(lsps, gain, frames=24):
    return groups_of([clean(i, lsps, gain) for i in range(frames)])


def pulse_frame(lsps, gain, variant):
    signs, first = {0: ([1, 0, 1, 0, 1], [0] * 5), 1: ([1, 0, 1, 0, 1], [0, 3, 6, 9, 12]), 2: ([1] * 5, [0] * 5)}[variant]
    return pulses(3, gain=gain, pitch=20, signs=signs, first=first, lsps=lsps)


def round_four():
    """The fourth round (docs/design/wma-voice-decoding-microsoft.md, "Round 4: clean sweeps"): hardcoded frames at levels below clipping.

    r4-base-<b>-<off|on>, r4-sweep-<b>-<k>-<n>-off: as round 3, with the gain index of voice_round4_gains.json (the gain of the base set's family);
    r4-impulse-<b>-v<variant>-<off|on>: 9 hardcoded frames (1,440 samples, the fade-in settled), one frame of pulses (v0 mixed signs, v1 spread, v2 step: five
    positive pulses in a row), then silence frames of the same LSPs.
    """
    PROBES.clear()
    for b, lsps in IMPULSE_BASES.items():
        gain = tuned(f"hardcoded-{b}", 30)
        for tag, pf in (("off", False), ("on", True)):
            probe(f"r4-base-{b}-{tag}", clean_stream(lsps, gain), postfilter=pf, denoise=5, dc_level=3)
            for variant in range(3):
                pg = tuned(f"pulses-{b}-v{variant}", 60)
                probe(f"r4-impulse-{b}-v{variant}-{tag}", groups_of([clean(i, lsps, gain) for i in range(9)] + [pulse_frame(lsps, pg, variant)] + [silence(0, lsps)] * 14),
                      postfilter=pf, denoise=5, dc_level=3)
    for b, lsps in SWEEP_BASES.items():
        gain = tuned(f"hardcoded-{b}", 30)
        for k in range(10):
            for n, offset in enumerate(SWEEP_OFFSETS):
                stages = sweep_stages(lsps, k, offset)
                probe(f"r4-sweep-{b}-{k}-{n}-off", clean_stream(stages, tuned(f"hardcoded-{b}-{k}-{n}", gain)), postfilter=False, denoise=5, dc_level=3)


PITCH_GAINS = {"a005": 6, "a02": 7, "a04": 30, "a06": 34, "a08": 55, "a10": 107}  # gain indexes whose adaptive codebook gain is 0.05, 0.2, 0.4, 0.6, 0.8 and 1.0 with the larger fixed gain corrections that keep the pulse frames near the level of the lead-in


def round_five():
    """The fifth round (docs/design/wma-voice-decoding-microsoft.md, "Round 6: where the difference lies and the pulse frames", its part on pulse frames and the postfilter flag): do pulse frames pass a long-term postfilter.

    r5-<type>-l<lag field>-<gain>-<off|on>: 9 hardcoded frames (the fade-in settled), 5 frames of one pulse pattern with a fixed pitch field (the lag is the
    field plus 20) and the gain index of PITCH_GAINS (the adaptive codebook gain; the fixed gain follows the index and the stream), then silence frames of the
    same LSPs, on the base set b1 (b0 and b2 at one gain and lag), types 3 and 5, the postfilter off and on. r5-lead-<b>-<off|on>: the lead-in alone.
    """
    PROBES.clear()
    for tag, pf in (("off", False), ("on", True)):
        cfg = {"postfilter": pf, "denoise": 5, "dc_level": 3}

        def stream(b, type_, lag, gain_key):
            lsps = IMPULSE_BASES[b]
            frames = [clean(i, lsps, tuned(f"hardcoded-{b}", 30)) for i in range(9)]
            frames += [pulses(type_, pitch=lag, gain=PITCH_GAINS[gain_key], signs=[1, 0, 1, 1, 0], first=[0, 1, 2, 3, 0], second=[1, 0, 1, 0, 1], lsps=lsps)] * 5
            return groups_of(frames + [silence(0, lsps)] * 10)

        for b in IMPULSE_BASES:
            lsps = IMPULSE_BASES[b]
            if b in ("b0", "b1", "b2"):
                probe(f"r5-lead-{b}-{tag}", groups_of([clean(i, lsps, tuned(f"hardcoded-{b}", 30)) for i in range(9)] + [silence(0, lsps)] * 10), **cfg)
        for gain_key in PITCH_GAINS:
            for lag in (10, 50):
                probe(f"r5-t3-l{lag:02d}-{gain_key}-b1-{tag}", stream("b1", 3, lag, gain_key), **cfg)
        for gain_key in ("a02", "a06"):
            probe(f"r5-t5-l10-{gain_key}-b1-{tag}", stream("b1", 5, 10, gain_key), **cfg)
        for b in ("b0", "b2"):
            probe(f"r5-t3-l10-a06-{b}-{tag}", stream(b, 3, 10, "a06"), **cfg)


def round_six():
    """The sixth probe round (docs/design/wma-voice-decoding-microsoft.md, "Round 7: the pitch postfilter"): the long-term component of Microsoft's output on steady periodic pulse frames.

    r6-set-<n>: 9 hardcoded frames, then 12 frames of one pulse pattern at the frame pitch field 10 (lag 30) and the adaptive codebook gain 0.99 (gain index 107), then
    silence frames, the postfilter off, on each of the distinct LSP sets of round 4 (n counts them in the order of their stage indexes);
    r6-lag-<field>: the same on the base set b1 at pitch fields 0, 5, 20, 30, 50, 80, 110; r6-gain-<key>: 12 frames of the gains of PITCH_GAINS on b1.
    """
    PROBES.clear()
    cfg = {"postfilter": False, "denoise": 5, "dc_level": 3}
    distinct = {}
    for b, lsps in IMPULSE_BASES.items():
        distinct.setdefault(tuple(lsps), tuned(f"hardcoded-{b}", 30))
    for b, lsps in SWEEP_BASES.items():
        for k in range(10):
            for n, offset in enumerate(SWEEP_OFFSETS):
                distinct.setdefault(tuple(sweep_stages(lsps, k, offset)), tuned(f"hardcoded-{b}-{k}-{n}", tuned(f"hardcoded-{b}", 30)))

    def stream(lsps, gain, lag, gain_index, count=12):
        frames = [clean(i, lsps, gain) for i in range(9)]
        frames += [pulses(3, pitch=lag, gain=gain_index, signs=[1, 0, 1, 1, 0], first=[0, 1, 2, 3, 0], second=[1, 0, 1, 0, 1], lsps=lsps)] * count
        return groups_of(frames + [silence(0, lsps)] * 3)

    for number, (stages, gain) in enumerate(sorted(distinct.items())):
        probe(f"r6-set-{number:02d}", stream(stages, gain, 10, PITCH_GAINS["a10"]), **cfg)
    b1, gain = IMPULSE_BASES["b1"], tuned("hardcoded-b1", 30)
    for lag in (0, 5, 20, 30, 50, 80, 110):
        probe(f"r6-lag-{lag:03d}", stream(b1, gain, lag, PITCH_GAINS["a10"]), **cfg)
    for key in ("a04", "a06", "a08"):
        probe(f"r6-gain-{key}", stream(b1, gain, 10, PITCH_GAINS[key]), **cfg)


def build(name):
    frames, kw = PROBES[name]
    config = v.Config(8000, 120, residual=False, **kw)
    superframes = [v.probe_superframe(config, [make(config) for make in frames[i:i + 3]]) for i in range(0, len(frames), 3)]
    blocks, _ = f.packetize(config, superframes, 0, 1)
    return f.asf(config, blocks, 1, len(superframes) * 480 / config.rate)


def main():
    parser = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    parser.add_argument("folder")
    parser.add_argument("round", nargs="?", choices=["1", "2", "3", "4", "5", "6"], default="1")
    args = parser.parse_args()
    if args.round == "2":
        round_two()
    elif args.round == "3":
        round_three()
    elif args.round == "4":
        round_four()
    elif args.round == "5":
        round_five()
    elif args.round == "6":
        round_six()
    out = pathlib.Path(args.folder)
    out.mkdir(parents=True, exist_ok=True)
    for name in PROBES:
        (out / f"{name}.asf").write_bytes(build(name))
    print(f"{len(PROBES)} probes written to {out}.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
