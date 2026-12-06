#!/usr/bin/env python3
"""Writes the WMA Voice probe streams for the Windows run that compares Microsoft's decoder with the analyzer's, stage by stage
(docs/design/wma-voice-decoding-microsoft.md, "The probes"). Each stream is 8 kHz mono with every field stated, nothing random: fixed
LSPs, then one stage at a time (the synthesis filter's impulse response, silence frames, hardcoded blocks, pulse sets with and
without an adaptive codebook, the postfilter and the denoise filter's strength). Not fixtures: the files are written where the
argument says (the workflow's runner, or a scratch folder) and their audio is no recording.

    make_voice_probes.py <folder> [round]
"""

import argparse
import pathlib
import sys

import make_voice_fixtures as f
import voice_model as v

L0 = (128, 32, 16, 16)
L1 = (60, 10, 8, 24)
L2 = (200, 50, 25, 5)
IMPULSE = {"signs": [1] * 5, "first": [0] * 5, "gain": 90}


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


def stream(frames):
    """frames: callables of the configuration, padded to whole superframes."""
    return frames


PROBES = {}


def probe(name, frames, **config):
    PROBES[name] = (frames, config)


def groups_of(frames, count=24):
    out = list(frames)[:count]
    while len(out) < count:
        out.append(silence(0))
    return out


# Stage 1 and 2: the filter and the excitation, the postfilter off.
for pf, tag in ((False, "off"), (True, "on")):
    base = {"postfilter": pf, "denoise": 5, "dc_level": 3}
    probe(f"p-impulse-{tag}", groups_of([pulses(3, gain=90, pitch=20)]), **base)
    probe(f"p-impulse-l1-{tag}", groups_of([pulses(3, gain=90, pitch=20, lsps=L1)] + [silence(0, L1)] * 23), **base)
    probe(f"p-impulse-l2-{tag}", groups_of([pulses(3, gain=90, pitch=20, lsps=L2)] + [silence(0, L2)] * 23), **base)
    probe(f"p-silence-{tag}", groups_of([silence(100)] * 24), **base)
    probe(f"p-silence-ramp-{tag}", groups_of([silence(g) for g in (10, 30, 50, 70, 90, 20, 40, 60)] * 3), **base)
    probe(f"p-hardcoded-{tag}", groups_of([hardcoded(0, 40), hardcoded(33, 20)] * 12), **base)
    probe(f"p-fixed-only-{tag}", groups_of([pulses(3, gain=90)] + [silence(0)] * 23), **base)
    probe(f"p-adaptive-{tag}", groups_of([pulses(3, pitch=p, gain=g, first=[0, 1, 2, 3, 4]) for p, g in ((20, 90), (22, 100), (24, 60), (20, 120)) * 6]), **base)
    probe(f"p-types-4-5-{tag}", groups_of([pulses(t, pitch=18, gain=80, first=[1, 0, 2, 1, 0]) for t in (4, 5, 6, 7) * 6]), **base)
    probe(f"p-per-block-{tag}", groups_of([per_block(t, pitch=100 + 20 * (n % 7), gain=30) for n, t in enumerate((8, 9, 10, 11, 12, 13, 14, 15, 16) * 3)]), **base)
    probe(f"p-lsp-switch-{tag}", groups_of([silence(100, L0), silence(100, L1), silence(100, L2)] * 8), **base)
    probe(f"p-mixed-{tag}", groups_of([pulses(3, gain=90), silence(60), hardcoded(5, 30), pulses(4, pitch=25, gain=70, first=[2, 1, 0, 1, 2]),
                                       per_block(9, 150), silence(120), pulses(6, pitch=30, gain=100, first=[1, 1, 2, 3, 4]), hardcoded(90, 50), per_block(12, 180, 80)] * 3), **base)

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
    hc = [hardcoded(0, 40), hardcoded(33, 20)] * 12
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


def build(name):
    frames, kw = PROBES[name]
    config = v.Config(8000, 120, residual=False, **kw)
    superframes = [v.probe_superframe(config, [make(config) for make in frames[i:i + 3]]) for i in range(0, len(frames), 3)]
    blocks, _ = f.packetize(config, superframes, 0, 1)
    return f.asf(config, blocks, 1, len(superframes) * 480 / config.rate)


def main():
    parser = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    parser.add_argument("folder")
    parser.add_argument("round", nargs="?", choices=["1", "2"], default="1")
    args = parser.parse_args()
    if args.round == "2":
        round_two()
    out = pathlib.Path(args.folder)
    out.mkdir(parents=True, exist_ok=True)
    for name in PROBES:
        (out / f"{name}.asf").write_bytes(build(name))
    print(f"{len(PROBES)} probes written to {out}.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
