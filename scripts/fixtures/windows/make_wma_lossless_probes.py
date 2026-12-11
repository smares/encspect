#!/usr/bin/env python3
"""Writes WMA Lossless probe files for Microsoft's decoder: a subframe of a committed Microsoft-encoded file with LPC parameters or the arithmetic coding flag written into it
(docs/development.md, "WMA Lossless LPC and arithmetic coding probe").

    python3 make_wma_lossless_probes.py <fixtures folder> <out folder>

Each file is one of the three committed Windows Lossless files (stereo 44.1 kHz in 16 and 24 bits, 5.1 at 48 kHz in 24 bits) with one frame in the middle of the stream
changed, the frames' bits repacked into the packets (every other frame keeps its bits; the packet headers' counts, seekable bits and the trailer bits are made right) and the
frames that no longer fit in the packets left out at the end. Not an encoder's output. The frames and subframe fields come from the committed `.report.json` of the source
(the analyzer's nodes), so no decoder of Encspect is needed to write them; `check_wma_lossless_probes.py` reads the files back with the analyzer.

Names: wmal-probe-<base>-<variant>.asf, with base stereo16, stereo24 or surround24 and the variants of VARIANTS; `identity` is the source's frames repacked (it must equal
the source in every byte up to the last bit of the last frame, with zero bits after it, where the encoder's files hold other bits), and `ctl-object-lost` is the committed derived file whose third media object is gone.
"""

import json
import pathlib
import shutil
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import asf_model  # noqa: E402
import make_wma_damaged_variants as damaged  # noqa: E402

BASES = {
    "stereo16": ("external-windows-wma92lossless-stereo-44k-16.wma", 16),
    "stereo24": ("external-windows-wma92lossless-stereo-44k-24.wma", 24),
    "surround24": ("external-windows-wma92lossless-5.1-48k-24.wma", 24),
}


def signed(value, width):
    assert -(1 << (width - 1)) <= value < (1 << (width - 1)), (value, width)
    return format(value & ((1 << width) - 1), f"0{width}b")


def lpc_bits(order, scaling, int_code, coefficients, channels):
    """LPC parameters (docs/design/wma-lossless-format.md, "Seekable subframe parameters"): order code u(5), scaling u(4), integer bits code u(3), then per channel
    order coefficients of s(scaling + integer bits) each; `coefficients` is a list of raw values (order of them), the same for every channel."""
    assert 1 <= order <= 32 and 0 <= scaling <= 15 and 0 <= int_code <= 7 and len(coefficients) == order
    width = scaling + int_code + 1
    out = format(order - 1, "05b") + format(scaling, "04b") + format(int_code, "03b")
    return out + "".join(signed(c, width) for _ in range(channels) for c in coefficients)


def lcg_values(count, amplitude, seed=12345):
    out = []
    for _ in range(count):
        seed = (seed * 1103515245 + 12345) & 0x7FFFFFFF
        out.append((seed >> 8) % (2 * amplitude + 1) - amplitude)
    return out


# (name, kind, parameters). kind "lpc": (order, scaling, integer bits code, coefficients); "arith": none; "zlb": P above the sample size (a control).
# At scaling s a raw value r is r / 2^s if the coefficient is a fixed-point number with s fractional bits (the reading the names use); where one coefficient is written twice at two
# scalings, a decoder that reads it so gives the same filter for both.
VARIANTS = [
    ("lpc-o1-zero", "lpc", (1, 8, 1, [0])),
    ("lpc-o1-half-s4", "lpc", (1, 4, 1, [8])),
    ("lpc-o1-one-s4", "lpc", (1, 4, 1, [16])),
    ("lpc-o1-half-s8", "lpc", (1, 8, 1, [128])),
    ("lpc-o1-one-s8", "lpc", (1, 8, 1, [256])),
    ("lpc-o1-minus-half-s8", "lpc", (1, 8, 1, [-128])),
    ("lpc-o2-extrapolate", "lpc", (2, 8, 2, [512, -256])),
    ("lpc-o2-small", "lpc", (2, 8, 1, [128, 64])),
    ("lpc-o32-small", "lpc", (32, 12, 0, lcg_values(32, 40))),
    ("arith-seekable", "arith", None),
    ("ctl-zero-low-bits-above-sample-size", "zlb", None),
    ("identity", "identity", None),
]


class Source:
    def __init__(self, raw, report, bits_per_sample):
        self.raw = raw
        self.bits_per_sample = bits_per_sample
        model = asf_model.parse(raw)
        self.objects = model["media_objects"]
        assert all(len(o[4]) == 1 for o in self.objects), "a media object is split"
        self.block = self.objects[0][4][0][1]
        assert all(o[4][0][1] == self.block for o in self.objects), "media objects of different sizes"
        self.width = self.block.bit_length() - 1 + 4
        self.header = 6 + self.width
        self.payload = 8 * self.block - self.header
        self.starts = [o[4][0][0] for o in self.objects]
        stream = next(n for n in nodes(report["root"]) if n.get("kind") == "Stream" and str(n.get("name", "")).startswith("Windows Media Audio"))
        frames = next(c for c in stream["children"] if c["name"] == "Frames")["children"]
        self.frame_nodes = [f for f in frames if f["name"] == "Frame"]
        self.frames = []
        for f in self.frame_nodes:
            start = self.frames[-1][1] if self.frames else 0
            end_node = next(c for c in f["children"] if c["name"] == "Has More Frames")
            end = self.position(end_node) + 1
            self.frames.append((start, end))
        self.stream = "".join(self.payload_bits(i) for i in range(len(self.objects)))

    def object_bits(self, i):
        data = self.raw[self.starts[i]:self.starts[i] + self.block]
        return format(int.from_bytes(data, "big"), f"0{8 * self.block}b")

    def payload_bits(self, i):
        return self.object_bits(i)[self.header:]

    def position(self, node):
        offset = node["offset"]
        for i, s in enumerate(self.starts):
            if s <= offset < s + self.block:
                return i * self.payload + (offset - s) * 8 + node.get("bitOffset", 0) - self.header
        raise ValueError(f"offset {offset} is in no media object")

    def first_subframe(self, k):
        return next(c for c in self.frame_nodes[k]["children"] if c["name"] == "Subframe")

    def is_seekable_frame(self, k):
        children = {c["name"]: c["value"] for c in self.first_subframe(k)["children"] if "value" in c}
        return children.get("Is Seekable Subframe") is True or children.get("Is Raw PCM Subframe") is True

    def has_bit_fields(self, k, names):
        found = {c["name"]: c for c in self.first_subframe(k)["children"]}
        return all(n in found and "bitOffset" in found[n] and "ranges" not in found[n] for n in names)

    def field(self, k, name):
        node = next(c for c in self.first_subframe(k)["children"] if c["name"] == name)
        return self.position(node) - self.frames[k][0]

    def channel_count(self):
        coded = next(c for c in self.first_subframe(0)["children"] if c["name"] == "Coded Channels")["value"]
        return len(str(coded).split(","))

    def frame_bits(self, k):
        s, e = self.frames[k]
        return self.stream[s:e]


def nodes(node):
    yield node
    for child in node.get("children", []) or []:
        yield from nodes(child)


def repack(source, frame_bits, seekable):
    """The packets' bytes for these frames: counts, seekable bits and trailer bits made right. Frames at the end that do not fit the source's packets are dropped."""
    packets = len(source.objects)
    while True:
        starts = []
        position = 0
        for bits in frame_bits:
            starts.append(position)
            position += len(bits)
        if position <= packets * source.payload:
            break
        frame_bits = frame_bits[:-1]
        seekable = seekable[:-1]
    stream = []
    for k, bits in enumerate(frame_bits):
        more = k + 1 < len(frame_bits) and starts[k + 1] // source.payload == starts[k] // source.payload
        stream.append(bits[:-1] + ("1" if more else "0"))
    stream = "".join(stream)
    used = -(-len(stream) // source.payload)
    stream += "0" * (used * source.payload - len(stream))
    out = []
    for i in range(used):
        original = source.object_bits(i)
        here = [k for k, s in enumerate(starts) if s // source.payload == i]
        count = starts[here[0]] - i * source.payload if here else 8 * source.block
        flag = "1" if any(seekable[k] for k in here) else "0"
        header = original[:4] + flag + "0" + format(count, f"0{source.width}b")
        out.append(int(header + stream[i * source.payload:(i + 1) * source.payload], 2).to_bytes(source.block, "big"))
    return out, len(frame_bits)


def write(source, objects):
    data = bytearray(source.raw)
    for i, obj in enumerate(objects):
        data[source.starts[i]:source.starts[i] + source.block] = obj
    data = bytes(data)
    for index in range(len(source.objects) - 1, len(objects) - 1, -1):
        data = damaged.lose_packet(data, index)
    return data


def check_identity(source, data):
    """The repacked file equals the source in every byte up to the last bit of the last frame (the bits after it, which the encoder fills with whatever, are zero) and after the last packet."""
    end = source.frames[-1][1]
    last = (end - 1) // source.payload
    bit = source.header + (end - 1) % source.payload
    at = source.starts[last] + bit // 8
    keep = 0xFF << (7 - bit % 8) & 0xFF
    assert data[:at] == source.raw[:at], "identity differs before the last frame's last bit"
    assert data[at] & keep == source.raw[at] & keep, "identity differs in the byte of the last frame's last bit"
    after = source.starts[-1] + source.block
    assert not any(data[at + 1:after]) and data[after:] == source.raw[after:], "identity differs after the last frame"


def pick_frames(source):
    count = len(source.frames)
    middle = count // 2
    plain = next(k for k in range(middle, count - 1) if not source.is_seekable_frame(k) and source.has_bit_fields(k, ("LPC Filter", "Zero Low Bits")))
    seekable = next(k for k in range(middle, count - 1) if source.is_seekable_frame(k) and source.has_bit_fields(k, ("Uses Arithmetic Coding",)))
    return plain, seekable


def build(source, kind, parameters):
    plain, seekable_frame = pick_frames(source)
    frames = [source.frame_bits(k) for k in range(len(source.frames))]
    flags = [source.is_seekable_frame(k) for k in range(len(source.frames))]
    if kind == "lpc":
        at = source.field(plain, "LPC Filter")
        assert frames[plain][at] == "0"
        order, scaling, int_code, coefficients = parameters
        frames[plain] = frames[plain][:at] + "1" + lpc_bits(order, scaling, int_code, coefficients, source.channel_count()) + frames[plain][at + 1:]
    elif kind == "arith":
        at = source.field(seekable_frame, "Uses Arithmetic Coding")
        assert frames[seekable_frame][at] == "0"
        frames[seekable_frame] = frames[seekable_frame][:at] + "1" + frames[seekable_frame][at + 1:]
    elif kind == "zlb":
        at = source.field(plain, "Zero Low Bits")
        assert frames[plain][at] == "0"
        frames[plain] = frames[plain][:at] + "1" + format(source.bits_per_sample + 1, "05b") + frames[plain][at + 1:]
    objects, kept = repack(source, frames, flags)
    return write(source, objects), kept, (plain if kind in ("lpc", "zlb") else seekable_frame if kind == "arith" else None)


def main():
    if len(sys.argv) != 3:
        print(__doc__)
        return 2
    folder, target = pathlib.Path(sys.argv[1]), pathlib.Path(sys.argv[2])
    target.mkdir(parents=True, exist_ok=True)
    index = {}
    for base, (name, bits) in BASES.items():
        raw = (folder / name).read_bytes()
        report = json.loads((folder / (name[:-4] + ".report.json")).read_text(encoding="utf-8"))
        report = report[0] if isinstance(report, list) else report
        source = Source(raw, report, bits)
        (target / f"wmal-probe-{base}-untouched.asf").write_bytes(raw)
        index[f"wmal-probe-{base}-untouched.asf"] = {"base": base, "variant": "untouched", "frame": None}
        for variant, kind, parameters in VARIANTS:
            data, kept, frame = build(source, kind, parameters)
            if kind == "identity":
                check_identity(source, data)
            file = f"wmal-probe-{base}-{variant}.asf"
            (target / file).write_bytes(data)
            index[file] = {"base": base, "variant": variant, "frame": frame, "frames": kept, "of": len(source.frames), "bytes": len(data)}
            print(f"{file}: {len(data)} bytes, {kept} of {len(source.frames)} frames, changed frame {frame}")
    control = folder / "derived-windows-wma92lossless-stereo-44k-16-object-lost.asf"
    shutil.copyfile(control, target / "wmal-probe-stereo16-ctl-object-lost.asf")
    index["wmal-probe-stereo16-ctl-object-lost.asf"] = {"base": "stereo16", "variant": "ctl-object-lost", "frame": None}
    (target / "index.json").write_text(json.dumps(index, indent=1) + "\n", encoding="utf-8")
    return 0


if __name__ == "__main__":
    sys.exit(main())
