"""Reads and writes WMA Professional frames bit by bit (investigation of the extended header, docs/design/wma-pro-decoding.md,
"The extended header, probed with crafted streams").

A frame is a dict of the values its syntax holds (docs/design/wma-pro-format.md, "Frame" and "Subframe"); read_frame and
write_frame are inverses, and rewriting a frame of an encoder gives its bits back (check: `python3 wma_pro_stream.py <file>...`).
build_file puts frames into the packets of a template file. Mono and stereo streams with the length prefix only. Standard library
only, since the Windows runner has nothing else.
"""

import os
import pathlib
import re
import subprocess
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
from make_wma_pro_variants import ProFile, Unreadable, fix_counts  # noqa: E402

ROOT = pathlib.Path(__file__).resolve().parents[3]
TABLES = "src/Encspect.Formats.Wma/ProTables.cs"


def _tables_text():
    path = ROOT / TABLES
    if path.exists():
        return path.read_text()
    return subprocess.run(["git", "-C", str(ROOT), "show", f"HEAD:{TABLES}"], capture_output=True, text=True, check=True).stdout


_TEXT = _tables_text()


def table(name):
    m = re.search(r"public static readonly \w+\[\] " + name + r" =\s*\[(.*?)\];", _TEXT, re.S)
    return [int(x) for x in re.findall(r"-?\d+", re.sub(r"//.*", "", m.group(1)))]


class Codebook:
    def __init__(self, name):
        self.decode, self.encode = {}, {}
        code = 0
        for length, symbol in zip(table(name + "Lengths"), table(name + "Symbols")):
            if length:
                text = format(code >> (32 - length), f"0{length}b")
                code += 1 << (32 - length)
                self.decode[text] = symbol
                self.encode[symbol] = text


VEC4, VEC2, VEC1 = Codebook("Vector4"), Codebook("Vector2"), Codebook("Vector1")
COEF = (Codebook("Coefficient0"), Codebook("Coefficient1"))
RUN = (table("Coefficient0Run"), table("Coefficient1Run"))
LEVEL = (table("Coefficient0Level"), table("Coefficient1Level"))
SCALE, SCALE_RL = Codebook("Scale"), Codebook("ScaleRl")
SCALE_RUN, SCALE_LEVEL = table("ScaleRlRun"), table("ScaleRlLevel")
RL_SYMBOL = [{(r, v): s for s, (r, v) in reversed(list(enumerate(zip(RUN[b], LEVEL[b])))) if s > 1} for b in (0, 1)]
SCALE_SYMBOL = {(r, v): s for s, (r, v) in reversed(list(enumerate(zip(SCALE_RUN, SCALE_LEVEL)))) if s > 1}
CRITICAL = table("CriticalFrequencies")


def band_edges(size, rate):
    e = [0]
    for f in CRITICAL:
        if e[-1] >= size:
            break
        x = (size * 2 * f // rate + 2) // 4 * 4
        if x > e[-1]:
            e.append(x)
        if x >= size:
            break
    e[-1] = size
    return e


class Reader:
    def __init__(self, bits, pos=0):
        self.b, self.p = bits, pos

    def u(self, n):
        if self.p + n > len(self.b):
            raise Unreadable("past the end")
        v = int(self.b[self.p:self.p + n], 2) if n else 0
        self.p += n
        return v

    def s(self, n):
        v = self.u(n)
        return v - (1 << n) if v >> (n - 1) else v

    def text(self, n):
        if self.p + n > len(self.b):
            raise Unreadable("past the end")
        self.p += n
        return self.b[self.p - n:self.p]

    def code(self, book):
        for n in range(1, 33):
            v = book.decode.get(self.b[self.p:self.p + n])
            if v is not None and self.p + n <= len(self.b):
                self.p += n
                return v
        raise Unreadable("no code")

    def large(self):
        n = 8 if not self.u(1) else 16 if not self.u(1) else 24 if not self.u(1) else 31
        return self.u(n)


def ub(v, n):
    if v < 0 or v >> n:
        raise ValueError(f"{v} does not fit {n} bits")
    return format(v, f"0{n}b") if n else ""


def large_bits(v):
    for prefix, n in (("0", 8), ("10", 16), ("110", 24), ("111", 31)):
        if v < 1 << n:
            return prefix + ub(v, n)
    raise ValueError(v)


class Params:
    """What the frame syntax needs from the codec data."""

    def __init__(self, pro):
        self.channels, self.rate, self.f, self.w = pro.channels, pro.rate, pro.f, pro.w
        self.m, self.gain, self.f_log2, self.log2_m = 1 << pro.log2_m, pro.has_gain, pro.f_log2, pro.log2_m


def read_coefficients(r, size):
    book = r.u(1)
    out = [0] * size
    pos = zeros = 0
    switched = False
    while pos + 3 < size and not switched:
        s = r.code(VEC4)
        if s:
            values = [(s - 1) >> 12 & 15, (s - 1) >> 8 & 15, (s - 1) >> 4 & 15, (s - 1) & 15]
        else:
            values = []
            for _ in range(2):
                s = r.code(VEC2)
                if s:
                    values += [(s - 1) >> 4 & 15, (s - 1) & 15]
                else:
                    for _ in range(2):
                        v = r.code(VEC1)
                        values.append(v + r.large() if v == 100 else v)
        for i, v in enumerate(values):
            if v:
                out[pos + i] = v if r.u(1) else -v
                zeros = 0
            else:
                zeros += 1
                if zeros > size >> 8:
                    switched = True
        pos += 4
    end = "full"
    while pos < size:
        s = r.code(COEF[book])
        if s == 1:
            end = "eob"
            break
        if s:
            run, level = RUN[book][s], LEVEL[book][s]
        else:
            level = r.large()
            if not r.u(1):
                run = 0
            elif not r.u(1):
                run = r.u(2) + 1
            elif not r.u(1):
                run = r.u((size - 1).bit_length()) + 4
            else:
                raise Unreadable("broken escape")
        sign = r.u(1)
        pos += run
        if pos >= size:
            raise Unreadable("run past the end")
        out[pos] = level if sign else -level
        pos += 1
    return {"book": book, "values": out, "end": end}


def coefficient_bits(c, size):
    book, values = c["book"], c["values"]
    out = [str(book)]
    pos = zeros = 0
    switched = False
    last = max((i for i, v in enumerate(values) if v), default=-1)
    while pos + 3 < size and not switched:
        four = [abs(v) for v in values[pos:pos + 4]]
        symbol = None
        if max(four) < 16:
            symbol = (four[0] << 12 | four[1] << 8 | four[2] << 4 | four[3]) + 1
        if symbol in VEC4.encode:
            out.append(VEC4.encode[symbol])
        else:
            out.append(VEC4.encode[0])
            for pair in (four[:2], four[2:]):
                symbol = (pair[0] << 4 | pair[1]) + 1 if max(pair) < 16 else None
                if symbol in VEC2.encode:
                    out.append(VEC2.encode[symbol])
                else:
                    out.append(VEC2.encode[0])
                    out += [VEC1.encode[v] if v < 100 else VEC1.encode[100] + large_bits(v - 100) for v in pair]
        for v in values[pos:pos + 4]:
            if v:
                out.append("1" if v > 0 else "0")
                zeros = 0
            else:
                zeros += 1
                if zeros > size >> 8:
                    switched = True
        pos += 4
    while pos < size:
        if last < pos:
            if c.get("end", "eob") == "eob":
                out.append(COEF[book].encode[1])
            break
        run = next(i for i in range(pos, size) if values[i]) - pos
        level = abs(values[pos + run])
        symbol = RL_SYMBOL[book].get((run, level))
        if symbol is not None:
            out.append(COEF[book].encode[symbol])
        else:
            out.append(COEF[book].encode[0] + large_bits(level))
            out.append("0" if run == 0 else "10" + ub(run - 1, 2) if run < 5 else "110" + ub(run - 4, (size - 1).bit_length()))
        out.append("1" if values[pos + run] > 0 else "0")
        pos += run + 1
    return "".join(out)


def read_frame(bits, par):
    """The frame whose bits (length prefix first) are the string bits."""
    r = Reader(bits)
    c, f = par.channels, par.f
    length = r.u(par.w)
    if length != len(bits):
        raise Unreadable("length")
    aligned = par.m == 1 or r.u(1)
    sizes = [[] for _ in range(c)]
    smallest = f // par.m
    while min(map(sum, sizes)) < f:
        s = min(map(sum, sizes))
        takes = [i for i in range(c) if sum(sizes[i]) == s]
        if not (aligned or len(takes) == 1 or s == f - smallest):
            takes = [i for i in takes if r.u(1)]
        if s == f - smallest:
            n = smallest
        elif par.m in (4, 16):
            n = f if not r.u(1) else f >> (r.u((par.log2_m).bit_length() - 1) + 1)
        else:
            n = f >> r.u(par.log2_m.bit_length())
        for i in takes:
            sizes[i].append(n)
    frame = {"aligned": int(bool(aligned)), "sizes": sizes, "gain": 0, "trim": None}
    if c > 1 and r.u(1):
        raise Unreadable("postprocessing")
    if par.gain:
        frame["gain"] = r.u(8)
    if r.u(1):
        start = r.u(par.f_log2 + 1) if r.u(1) else None
        end = r.u(par.f_log2 + 1) if r.u(1) else None
        frame["trim"] = (start, end)
    done, count, sets, subs = [0] * c, [0] * c, [False] * c, []
    while min(done) < f:
        at = min(done)
        size = sizes[done.index(at)][count[done.index(at)]]
        members = [i for i in range(c) if done[i] == at and sizes[i][count[i]] == size]
        for i in members:
            done[i] += size
            count[i] += 1
        subs.append(read_subframe(r, par, size, members, sets, at))
    frame["subframes"] = subs
    if r.p + 2 != length:
        raise Unreadable(f"{length - r.p - 2} bits off")
    frame["stop"], frame["trailer"] = r.u(1), r.u(1)
    return frame


def read_subframe(r, par, size, members, sets, at):
    s = {"size": size, "at": at, "channels": members, "ext": None}
    edges = band_edges(size, par.rate)
    bands = len(edges) - 1
    if r.u(1):
        n = r.u(2)
        if n == 0:
            k = r.u(4)
            n = r.u(k) + 1
        s["ext"] = r.text(n)
    if r.u(1):
        raise Unreadable("reserved bit")
    if par.channels > 1:
        if r.u(1):
            raise Unreadable("channel transform bit")
        if len(members) == 2:
            if r.u(1):
                if r.u(1):
                    raise Unreadable("transform type")
                s["transform"] = None
            else:
                s["transform"] = "all" if r.u(1) else [r.u(1) for _ in range(bands)]
    s["sent"] = [r.u(1) for _ in members]
    if not any(s["sent"]):
        return s
    if r.u(1):
        raise Unreadable("vector counts")
    step = r.s(6)
    total = step
    if step in (31, -32):
        while True:
            v = r.u(5)
            total += v if step == 31 else -v
            if v != 31:
                break
    s["step"] = total
    if len(members) > 1:
        k = r.u(3)
        s["modifier_width"] = k
        s["modifiers"] = [(r.u(k) + 1 if k else 1) if r.u(1) else 0 for _ in members]
    s["scale"] = []
    for i in members:
        first = not sets[i]
        # the channel's first subframe in the frame has no flag; frame 0, whose first subframes code nothing, has one before a first set
        if at and not r.u(1):
            s["scale"].append(None)
            continue
        if first:
            t = r.u(2) + 1
            run, values = 45 // t, []
            for _ in range(bands):
                run += r.code(SCALE) - 60
                values.append(run)
            s["scale"].append({"step": t, "values": values})
            sets[i] = True
        else:
            b, deltas, ended = 0, [], False
            while b < bands:
                sym = r.code(SCALE_RL)
                if sym == 1:
                    ended = True
                    break
                if sym == 0:
                    v = r.u(14)
                    level, run, sign = v >> 6, v >> 1 & 31, v & 1
                else:
                    run, level = SCALE_RUN[sym], SCALE_LEVEL[sym]
                    sign = r.u(1)
                b += run
                if b >= bands:
                    raise Unreadable("scale factor run")
                deltas.append((b, level if sign else -level))
                b += 1
            s["scale"].append({"deltas": deltas, "ended": ended})
    s["coefficients"] = [read_coefficients(r, size) if sent else None for sent in s["sent"]]
    return s


def ext_bits(ext):
    if not ext:
        return "0"
    n = len(ext)
    if n < 4:
        return "1" + ub(n, 2) + ext
    k = (n - 1).bit_length()
    return "100" + ub(k, 4) + ub(n - 1, k) + ext


def write_subframe(s, par, sets):
    out = [ext_bits(s["ext"]), "0"]
    bands = len(band_edges(s["size"], par.rate)) - 1
    if par.channels > 1:
        out.append("0")
        if len(s["channels"]) == 2:
            t = s["transform"]
            out.append("10" if t is None else "01" if t == "all" else "00" + "".join(map(str, t)))
    out.append("".join(map(str, s["sent"])))
    if not any(s["sent"]):
        return "".join(out)
    out.append("0")
    step = s["step"]
    if -32 < step < 31:
        out.append(ub(step & 63, 6))
    else:
        first = 31 if step > 0 else -32
        rest = abs(step - first)
        out.append(ub(first & 63, 6) + "11111" * (rest // 31) + ub(rest % 31, 5))
    if len(s["channels"]) > 1:
        k = s["modifier_width"]
        out.append(ub(k, 3) + "".join(("1" + ub(m - 1, k)) if m else "0" for m in s["modifiers"]))
    for i, sf in zip(s["channels"], s["scale"]):
        first = not sets[i]
        if sf is None:
            out.append("0")
        elif first:
            run = 45 // sf["step"]
            out.append(("1" if s["at"] else "") + ub(sf["step"] - 1, 2))
            if len(sf["values"]) != bands:
                raise ValueError("scale factor count")
            for v in sf["values"]:
                out.append(SCALE.encode[v - run + 60])
                run = v
            sets[i] = True
        else:
            out.append("1")
            b = 0
            for band, delta in sf["deltas"]:
                sym = SCALE_SYMBOL.get((band - b, abs(delta)))
                if sym is not None:
                    out.append(SCALE_RL.encode[sym] + ("1" if delta > 0 else "0"))
                else:
                    out.append(SCALE_RL.encode[0] + ub(abs(delta) << 6 | (band - b) << 1 | (delta > 0), 14))
                b = band + 1
            if b < bands:
                out.append(SCALE_RL.encode[1])
    out += [coefficient_bits(c, s["size"]) for c in s["coefficients"] if c]
    return "".join(out)


def write_frame(frame, par):
    c, f = par.channels, par.f
    out = [str(frame["aligned"])] if par.m > 1 else []
    sizes, sums, count = frame["sizes"], [0] * c, [0] * c
    smallest = f // par.m
    while min(sums) < f:
        s = min(sums)
        candidates = [i for i in range(c) if sums[i] == s]
        n = sizes[candidates[0]][count[candidates[0]]]
        takes = candidates
        if not (frame["aligned"] or len(candidates) == 1 or s == f - smallest):
            takes = [i for i in candidates if sizes[i][count[i]] == n]
            out += ["1" if i in takes else "0" for i in candidates]
        if s != f - smallest:
            v = (f // n).bit_length() - 1
            if par.m in (4, 16):
                out.append("0" if v == 0 else "1" + ub(v - 1, par.log2_m.bit_length() - 1))
            else:
                out.append(ub(v, par.log2_m.bit_length()))
        for i in takes:
            sums[i] += n
            count[i] += 1
    if c > 1:
        out.append("0")
    if par.gain:
        out.append(ub(frame["gain"], 8))
    if frame["trim"] is None:
        out.append("0")
    else:
        out.append("1" + "".join("0" if t is None else "1" + ub(t, par.f_log2 + 1) for t in frame["trim"]))
    sets = [False] * c
    out += [write_subframe(s, par, sets) for s in frame["subframes"]]
    body = "".join(out) + str(frame.get("stop", 1)) + str(frame["trailer"])
    return ub(len(body) + par.w, par.w) + body


def frame_bits(pro):
    """The bits of every whole frame of a file, as strings. A frame may start with fewer bits than its length field has left
    in a packet (the trailer bit of the frame before says that it does); the count of the next packet says how many follow."""
    out, begun, w = [], None, pro.w
    for o, n in pro.payloads:
        text = "".join(f"{b:08b}" for b in pro.data[o:o + n])
        count, pos = int(text[6:6 + w], 2), 6 + w
        if begun is not None:
            whole = begun + text[pos:pos + count]
            length = int(whole[:w], 2) if len(whole) >= w else 0
            if 0 < length <= len(whole):
                out.append(whole[:length])
            begun = None
            if count >= len(text) - pos:
                continue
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


def build_file(template, frames, alone=False):
    """The template (bytes) with its audio replaced by frames (bit strings; their trailer bits are set here): the packets are
    filled one after another, or hold one frame each (alone), and the template's later packets are cut."""
    pro = ProFile(template)
    w, size = pro.w, pro.block_align * 8
    packets, payload, carry = [], "", 0
    room = size - 6 - w
    for i, text in enumerate(frames):
        if room - len(payload) <= w or alone and i:
            # a reader takes a frame only where more than w bits are left: pad this packet, start in the next
            packets.append((carry, payload.ljust(room, "0")))
            payload, carry = "", 0
        left = room - len(payload)
        # as in the encoder's files: the last frame that starts in a packet has trailer bit 0, the others 1
        after = left - len(text)
        text = text[:-1] + ("1" if after > w and i + 1 < len(frames) and not alone else "0")
        if after >= 0:
            payload += text
        else:
            if -after > room:
                raise ValueError("a frame over three packets")
            packets.append((carry, payload + text[:left]))
            payload, carry = text[left:], -after
    packets.append((carry, payload.ljust(room, "0")))
    if len(packets) > len(pro.payloads):
        raise ValueError(f"{len(packets)} packets, the template has {len(pro.payloads)}")
    for i, (count, bits) in enumerate(packets):
        offset, length = pro.payloads[i]
        pro.data[offset:offset + length] = int(ub(i & 15, 4) + "10" + ub(count, w) + bits, 2).to_bytes(length, "big")
    cut_packets(pro, len(packets))
    return bytes(pro.data)


def cut_packets(pro, objects):
    """Removes the ASF packets after the one that holds the last of the first objects media objects."""
    end_offset = pro.payloads[objects - 1][0]
    keep = max(i for i, p in enumerate(pro.packets) if p[0] <= end_offset) + 1
    end = pro.packets[keep - 1][0] + pro.packets[keep - 1][1]
    pro.data = pro.data[:end]
    fix_counts(pro, keep, end)


def main():
    bad = 0
    for path in sys.argv[1:]:
        raw = pathlib.Path(path).read_bytes()
        pro = ProFile(raw)
        par = Params(pro)
        texts = frame_bits(pro)
        same = failed = 0
        for k, text in enumerate(texts):
            try:
                same += write_frame(read_frame(text, par), par) == text
            except (Unreadable, ValueError, KeyError) as e:
                failed += 1
                if failed < 4:
                    print("  frame", k, type(e).__name__, e)
        print(f"{os.path.basename(path)}: {len(texts)} frames, {same} rewritten bit for bit, {failed} not read or written")
        bad += same != len(texts)
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main())
