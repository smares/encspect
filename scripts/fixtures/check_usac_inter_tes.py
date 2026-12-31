#!/usr/bin/env python3
"""Checks inter-TES at stereoConfigIndex 3 on signal: ISO's eSbr_2_*_Mps3 conformance streams (which have signal and no temporal shaping) with inter-TES switched on in some envelopes,
decoded by the analyzer and by libxaac's test decoder (github.com/ittiam-systems/libxaac at the commit of libxaac_tool.py, Apache License 2.0). The streams are ISO's, so nothing made
from them is committed: they are fetched as usac_conformance.py fetches them. No second decoder is compared: FDK AAC 2.0.2 (a black box, fdk_pcm.c) decodes the unchanged streams (the
analyzer within 3 LSB of 16 bits, 2026-12-28) and takes two units of a changed one (error 0x0005), also with every bs_temp_shape 0.

    python3 scripts/fixtures/check_usac_inter_tes.py [--pcmdump CMD] [--encspect PATH] [--work DIRECTORY]

What is changed: HasInterTes (bs_interTes) in the UsacConfig, and after every SBR envelope's data a bs_temp_shape bit, set for every third envelope with bs_inter_temp_shape_mode 1, 2 and 3 in
turn (ISO/IEC 23003-3 Table 85, sbr_envelope). Where the envelope data end is read from a second build of libxaac with two fprintf calls, which this script adds.

Fails where the analyzer's difference from libxaac on a changed stream is more than 2 LSB of 16 bits above the difference on the unchanged one, or where inter-TES changes the output by less
than 100 LSB (the check would say nothing)."""
import argparse
import array
import json
import math
import pathlib
import re
import shlex
import shutil
import struct
import subprocess
import sys
import tempfile

HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import crosscheck_aac_pcm as aac  # noqa: E402
import libxaac_tool  # noqa: E402
import make_usac_fixtures as usac  # noqa: E402
import usac_conformance as conformance  # noqa: E402

STREAMS = ("eSbr_2_c2_Mps3_0x03.mp4", "eSbr_2_c3_Mps3_0x03.mp4", "eSbr_2_c4_Mps3_0x03.mp4")

# (file, the code before which the line goes, the line)
TRACE = (
    ("ixheaacd_process.c", "    pstr_usac_data->usac_independency_flg = ixheaacd_read_bits_buf(it_bit_buff, 1);\n  }\n", '    fprintf(stderr, "T au %d\\n", it_bit_buff->cnt_bits);\n'),
    ("ixheaacd_env_extr.c", "      ptr_frame_data->inter_temp_shape_mode[j] = 0;\n", '      fprintf(stderr, "T env %d\\n", it_bit_buff->cnt_bits);\n'),
)


def build_traced(directory):
    """xaacdec with a line on stderr at the start of every access unit and at the end of every SBR envelope's data, each with the bits left in the unit."""
    source = libxaac_tool.fetch(directory)
    copy = directory / "traced-source"
    build = directory / "traced-build"
    binary = build / "xaacdec"
    if binary.exists():
        return binary
    shutil.copytree(source, copy, dirs_exist_ok=True)
    for name, anchor, line in TRACE:
        path = copy / "decoder" / name
        text = path.read_text(encoding="latin-1")
        if text.count(anchor) != 1:
            raise SystemExit(f"{name}: the place of the trace line is not found exactly once")
        text = text.replace(anchor, line + anchor)
        first = text.index("#include")
        path.write_text(text[:first] + "#include <stdio.h>\n" + text[first:], encoding="latin-1")
    build.mkdir(exist_ok=True)
    subprocess.run(["cmake", str(copy), "-DCMAKE_BUILD_TYPE=Release", "-DCMAKE_C_FLAGS=-O2 -ffp-contract=off"], cwd=build, check=True, capture_output=True)
    subprocess.run(["cmake", "--build", ".", "--target", "xaacdec", "-j2"], cwd=build, check=True, capture_output=True)
    return binary


def run_libxaac(xaacdec, path, base):
    raw, meta = aac.er_inputs(path, base)
    wav = base / "xaac.wav"
    wav.unlink(missing_ok=True)
    done = subprocess.run([str(xaacdec), f"-ifile:{raw}", f"-imeta:{meta}", f"-ofile:{wav}", "-mp4:1", "-pcmsz:16", "-peak_limiter_off:1"], capture_output=True, text=True)
    if done.returncode != 0 or not wav.exists():
        raise SystemExit(f"{path.name}: libxaac failed: {done.stderr[-300:]}")
    return aac.read_wav(wav), done.stderr


def report_of(encspect, path):
    done = subprocess.run([str(encspect), "--json", str(path)], capture_output=True, text=True)
    return json.loads(done.stdout)[0]


def nodes(node, name):
    if node.get("name") == name:
        yield node
    for child in node.get("children", []):
        yield from nodes(child, name)


def read_units(data, report):
    """The access units, by the sizes and places the analyzer's walk states."""
    units = [n for n in nodes(report["root"], "Access Unit")]
    return [data[n["offset"]:n["offset"] + n["length"]] for n in units]


def box_value(data, box, at):
    start = data.index(box) + at
    return struct.unpack(">I", data[start:start + 4])[0]


def bit_spans(report):
    """Per access unit the first and the end bit, from the unit's first bit, of the SBR data the analyzer's walk reads."""
    spans = []
    for unit in nodes(report["root"], "Access Unit"):
        sbr = [n for n in nodes(unit, "SBR")]
        spans.append([(8 * (n["offset"] - unit["offset"]) + n.get("bitOffset", 0), n.get("bitLength", 8 * n["length"])) for n in sbr])
    return [[(start, start + length) for start, length in unit] for unit in spans]


def envelope_ends(traced, path, base, units, spans):
    """Per access unit the bit positions, from the unit's first bit, where each SBR envelope's data end."""
    _, log = run_libxaac(traced, path, base)
    ends, size = [], None
    for match in re.finditer(r"^T (au|env) (\d+)$", log, re.MULTILINE):
        if match.group(1) == "au":
            # libxaac counts up to 32 bits past the unit's end as left.
            size = int(match.group(2))
            ends.append([])
            if not 0 <= size - 8 * len(units[len(ends) - 1]) <= 32:
                raise SystemExit(f"{path.name}: unit {len(ends) - 1} has {len(units[len(ends) - 1])} bytes, libxaac reads {size} bits")
        else:
            position = size - int(match.group(2))
            if not any(start < position <= end for start, end in spans[len(ends) - 1]):
                raise SystemExit(f"{path.name}: unit {len(ends) - 1}: libxaac's envelope ends at bit {position}, outside the analyzer's SBR data {spans[len(ends) - 1]}")
            ends[-1].append(position)
    if len(ends) != len(units):
        raise SystemExit(f"{path.name}: libxaac read {len(ends)} access units of {len(units)}")
    return ends


def shaped(units, ends):
    """The units with bs_temp_shape after every envelope's data: 1 and a mode of 1, 2 or 3 for every third envelope, 0 for the others; the number of envelopes shaped."""
    out, envelope, count = [], 0, 0
    for unit, positions in zip(units, ends):
        bits = "".join(f"{byte:08b}" for byte in unit)
        inserted = []
        for position in positions:
            if envelope % 3 == 1:
                inserted.append((position, "1" + f"{1 + count % 3:02b}"))
                count += 1
            else:
                inserted.append((position, "0"))
            envelope += 1
        for position, piece in reversed(inserted):
            bits = bits[:position] + piece + bits[position:]
        bits += "0" * (-len(bits) % 8)
        out.append(bytes(int(bits[i:i + 8], 2) for i in range(0, len(bits), 8)))
    return out, count


def analyzer_pcm(pcmdump, path, base):
    dump = base / "dump"
    shutil.rmtree(dump, ignore_errors=True)
    subprocess.run(shlex.split(pcmdump) + [str(dump), str(path)], capture_output=True, check=True)
    stream = json.loads((dump / f"0000-{path.name}.pcm.json").read_text())["streams"][0]
    values = array.array("f")
    values.frombytes((dump / stream["pcm"]).read_bytes())
    if len(stream.get("runs", [])) > 1:
        raise SystemExit(f"{path.name}: the analyzer leaves units out ({len(stream['runs'])} runs)")
    return values, stream["channels"]


def difference(a, b, channels, scale_a, scale_b=1.0):
    """The largest difference and the RMS in LSB of 16 bits over what both have, without the first and last 4,096 samples and samples at full scale."""
    length = min(len(a), len(b)) // channels
    largest, total, count = 0.0, 0.0, 0
    for i in range(4096 * channels, (length - 4096) * channels):
        x, y = a[i] * scale_a, b[i] * scale_b
        if abs(x) >= 32767 or abs(y) >= 32767:
            continue
        d = abs(x - y)
        largest = max(largest, d)
        total += d * d
        count += 1
    return largest, math.sqrt(total / count) if count else 0.0


def main():
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--pcmdump", default=aac.DEFAULT_PCMDUMP)
    parser.add_argument("--encspect", type=pathlib.Path, default=HERE.parents[1] / "src/Encspect.Cli/bin/Release/net11.0/encspect")
    parser.add_argument("--work", type=pathlib.Path, help="keeps the libxaac builds between runs")
    args = parser.parse_args()
    manifest = {e["file"]: e for e in json.loads(conformance.MANIFEST.read_text(encoding="utf-8"))["streams"]}
    failed = 0
    with tempfile.TemporaryDirectory() as temporary:
        base = pathlib.Path(temporary)
        work = args.work or base / "libxaac"
        work.mkdir(parents=True, exist_ok=True)
        work = work.resolve()
        xaacdec = libxaac_tool.build(work)
        traced = build_traced(work)
        found = []
        for name in STREAMS:
            original = base / name
            original.write_bytes(conformance.verified_bytes(found, manifest[name]))
            data = original.read_bytes()
            report = report_of(args.encspect, original)
            units = read_units(data, report)
            config_node = next(nodes(report["root"], "AudioSpecificConfig"))
            flag = next(nodes(report["root"], "HasInterTes"))
            config = bytearray(data[config_node["offset"]:config_node["offset"] + config_node["length"]])
            bit = 8 * (flag["offset"] - config_node["offset"]) + flag.get("bitOffset", 0)
            assert not config[bit // 8] & (0x80 >> bit % 8), f"{name}: HasInterTes is set already"
            config[bit // 8] |= 0x80 >> bit % 8
            changed, count = shaped(units, envelope_ends(traced, original, base, units, bit_spans(report)))
            frame = box_value(data, b"stts", 16)
            rate = box_value(data, b"mdhd", 16)
            stream = report["streams"][0]
            path = base / ("inter-tes-" + name)
            path.write_bytes(usac.mp4(bytes(config), changed, rate, frame, stream["channels"]))
            after = report_of(args.encspect, path)
            bad = [f["code"] for f in after.get("findings", []) if f["code"].startswith(("aac.usac", "decode"))]
            if bad:
                raise SystemExit(f"{name}: the changed stream has findings: {bad}")
            results = {}
            for label, file in (("unchanged", original), ("inter-TES", path)):
                mine, channels = analyzer_pcm(args.pcmdump, file, base)
                theirs, _ = run_libxaac(xaacdec, file, base)
                theirs = array.array("h", theirs)
                results[label] = (mine, difference(mine, theirs, channels, 32768))
                print(f"{name} {label}: the analyzer against libxaac: largest {results[label][1][0]:.2f} LSB, RMS {results[label][1][1]:.3f}")
            effect = difference(results["unchanged"][0], results["inter-TES"][0], stream["channels"], 32768, 32768)
            print(f"{name}: {count} envelopes shaped; inter-TES changes the analyzer's output by up to {effect[0]:.0f} LSB (RMS {effect[1]:.2f})")
            if results["inter-TES"][1][0] > results["unchanged"][1][0] + 2 or effect[0] < 100:
                print(f"FAIL {name}")
                failed += 1
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
