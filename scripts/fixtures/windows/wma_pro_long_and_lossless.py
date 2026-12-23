#!/usr/bin/env python3
"""Two forms of WMA Professional frames that the analyzer and FFmpeg do not read, as an investigation tool (docs/development.md, "WMA audio beside
video"). Not part of the analyzer. Needs numpy.

    python3 wma_pro_long_and_lossless.py <file.wma> [<Microsoft's samples, interleaved 32-bit floats>]

Prints the frames read to their last bit, the frames longer than their length prefix states and the lossless blocks, and with samples the largest
difference from them. Stereo files with the length prefix, on top of wma_pro_stream.py and wma_pro_layer.py.

- A frame longer than a packet: the encoder states no more than the block alignment's bits in the length prefix. The frame ends where the next
  packet's count of bits that finish the frame before says. A count of the packet's whole room or more, in a packet that another follows, gives the
  whole packet to the frame, which goes on in the packet after. In the last packet such a count covers the padding: the prefix holds, except where it
  states the packet's size, and then the frame is read over all the bits and ends where they say (none is read after it).
- A lossless block (the bit that was taken as reserved is 1): 20 bits, the same in every block seen, then per channel u(5) = k, the first sample
  s(17), and a Rice code with k remainder bits for each further sample (1 bits up to a 0 bit, then the remainder; even u: u / 2, odd u:
  -(u + 1) / 2), added to (61 x the sample before + 32) >> 6. The samples are the block's folded samples (windowed and aliased, before the
  transform), of left and right.
"""

import pathlib
import re
import sys

import numpy as np

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import wma_pro_layer as layer  # noqa: E402
import wma_pro_stream as stream  # noqa: E402
from wma_pro_stream import Params, ProFile, Unreadable  # noqa: E402

LOSSLESS_HEAD = "00111111010000000000"
_read_subframe, _coded_lines = stream.read_subframe, layer.coded_lines


def frames(pro):
    """Per frame its bits, whole also where the length prefix states fewer."""
    out, begun, w = [], None, pro.w
    for i, (offset, size) in enumerate(pro.payloads):
        text = "".join(f"{b:08b}" for b in pro.data[offset:offset + size])
        count, pos = int(text[6:6 + w], 2), 6 + w
        if begun is not None:
            whole = begun + text[pos:pos + count]
            if count >= len(text) - pos:
                if i + 1 < len(pro.payloads):
                    begun = whole
                    continue
                stated = int(whole[:w], 2)
                whole = read_to_its_end(whole, Params(pro)) if stated == pro.block_align * 8 and len(whole) > stated else whole[:stated]
            if whole:
                out.append(whole)
            begun = None
        pos += count
        while pos < len(text):
            length = int(text[pos:pos + w], 2) if len(text) - pos >= w else None
            if length == 0:
                break
            if length is None or pos + length > len(text):
                begun = text[pos:]
                break
            out.append(text[pos:pos + length])
            pos += length
            if text[pos - 1] == "0":
                break
    return out


def read_subframe(r, par, size, members, sets, at):
    if r.b[r.p:r.p + 2] != "01":
        return _read_subframe(r, par, size, members, sets, at)
    start = r.p
    r.u(2)
    if r.text(20) != LOSSLESS_HEAD:
        raise Unreadable("another head of a lossless block")
    folded = []
    for _ in members:
        k, samples = r.u(5), [r.s(17)]
        while len(samples) < size:
            q = 0
            while r.u(1):
                q += 1
            u = q << k | r.u(k)
            samples.append((61 * samples[-1] + 32 >> 6) + (-(u + 1 >> 1) if u & 1 else u >> 1))
        folded.append(samples)
    return {"size": size, "at": at, "channels": members, "ext": None, "sent": [0] * len(members), "transform": None, "folded": folded, "bits": r.p - start}


def read_to_its_end(text, par):
    """The frame at the start of text, whose length only its syntax says; nothing where the bits do not finish it."""
    try:
        read_frame(text, par)
    except Unreadable as problem:
        off = re.match(r"(\d+) bits off", str(problem))
        return text[:-int(off.group(1))] if off else ""
    except IndexError:
        return ""
    return text


def read_frame(text, par):
    # read_frame of wma_pro_stream.py holds a frame to its length prefix: give it the real length, in as many bits as that takes
    if int(text[:par.w], 2) == len(text):
        return stream.read_frame(text, par)
    wide = Params.__new__(Params)
    wide.__dict__.update(par.__dict__, w=par.w + 8)
    longer = len(text) + 8
    return stream.read_frame(format(longer, f"0{wide.w}b") + text[par.w:], wide)


def coded_lines(all_frames, par):
    out = _coded_lines(all_frames, par)
    for k, frame in enumerate(all_frames):
        for j, s in enumerate(frame["subframes"]):
            if "folded" in s:
                n = np.arange(s["size"])
                transform = np.cos(np.pi / s["size"] * (n[:, None] + 0.5) * (n[None, :] + 0.5))
                for c, samples in zip(s["channels"], s["folded"]):
                    out[k, j][c] = transform @ np.array(samples, float)
    return out


def main():
    if len(sys.argv) not in (2, 3):
        print(__doc__)
        return 2
    stream.read_subframe, layer.coded_lines, layer.frame_bits = read_subframe, coded_lines, frames
    pro = ProFile(pathlib.Path(sys.argv[1]).read_bytes())
    par, bad, blocks, longer = Params(pro), [], [], []
    texts = frames(pro)
    for k, text in enumerate(texts):
        if int(text[:par.w], 2) != len(text):
            longer.append((k, int(text[:par.w], 2), len(text)))
        try:
            blocks += [(k, s["at"], s["size"], s["bits"]) for s in read_frame(text, par)["subframes"] if "folded" in s]
        except (Unreadable, IndexError) as problem:
            bad.append((k, str(problem)))
    print(f"{pathlib.Path(sys.argv[1]).name}: {len(texts) - len(bad)} of {len(texts)} frames read to their last bit", bad or "")
    print("  frames longer than stated (frame, stated bits, bits):", longer, "| lossless blocks (frame, position, size, bits):", blocks)
    if len(sys.argv) == 3 and not bad:
        layer.read_frame = read_frame
        ours, unread, _ = layer.decode(sys.argv[1])
        theirs = np.fromfile(sys.argv[2], "<f4").astype(float).reshape(-1, par.channels)
        n = min(len(ours), len(theirs))
        difference = min(float(np.abs(ours[d:d + n] - theirs[:len(ours[d:d + n])]).max()) for d in (0, par.f))
        print(f"  against Microsoft's samples: largest difference {difference * 32768:.4f} of a 16-bit step over {n} of {len(theirs)} samples per channel, {len(unread)} layers not read")
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main())
