#!/usr/bin/env python3
"""Compares what the analyzer reads of the MPEG-D DRC data of an Extended HE-AAC file (the DRC sets, the stated loudness and the lowest gain of each access unit's DRC payload) with what libxaac's
decoder reads (a copy of libxaac at the pinned commit with fprintf calls in decoder/drc_src, made and built here).

    python3 scripts/fixtures/usac_drc_trace.py [--build DIRECTORY] [--xaacdec PATH] [--encspect PATH] file.m4a...

--build DIRECTORY fetches libxaac at the pinned commit (libxaac_tool.py) into DIRECTORY, adds the trace lines below to a copy and builds its test decoder there with CMake; the traced
decoder's path is printed and used. Without --build, --xaacdec names a decoder built so. The trace lines are text insertions at fixed anchors of the copy; nothing of libxaac is committed.
The decoder runs with -effect and -target_loudness, which switch on its MPEG-D DRC path (mpeg_d_drc_on). Prints the first difference per file, or that all agree; the exit status is the number of files that differ.

What is compared:
- the DRC sets: set ID and drcSetEffect of every drcInstructionsUniDrc() and drcInstructionsUniDrcV1() (impd_parse_drc_config);
- the loudness measurements: method definition and value of every loudnessInfo() (impd_parse_loudness_measure);
- the gains: for every uniDrcGain() the lowest gain, in dB, over the nodes of its gain sequences (impd_drc_uni_gain_read), against the series "DRC Gain", which has one value per access unit
  that states a gain. libxaac also reads the gains of the units that an audio pre-roll element carries, which the analyzer's series does not count: the lists are compared from the end,
  and the units libxaac read before them are the pre-roll units (a pre-roll element in the middle of a stream is a difference to look at).
"""
import argparse
import json
import os
import pathlib
import re
import shutil
import subprocess
import sys
import tempfile

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import crosscheck_aac_pcm as c  # noqa: E402
import libxaac_tool  # noqa: E402

ROOT = pathlib.Path(__file__).resolve().parents[2]

# (file, the text the insertion follows, the text inserted); each anchor must occur exactly once in the file.
INSERTIONS = [
    ("decoder/drc_src/impd_drc_dynamic_payload.c",
     "&(pstr_uni_drc_gain->drc_gain_sequence[seq]));\n        if (err) return (err);\n",
     '        {\n'
     '          ia_spline_nodes_struct* sn = &(pstr_uni_drc_gain->drc_gain_sequence[seq].str_spline_nodes[0]);\n'
     '          FLOAT32 lowest = sn->str_node[0].loc_db_gain;\n'
     '          WORD32 q;\n'
     '          for (q = 1; q < sn->num_nodes; q++)\n'
     '            if (sn->str_node[q].loc_db_gain < lowest) lowest = sn->str_node[q].loc_db_gain;\n'
     '          fprintf(stderr, "T drc seq %d nodes %d lowest %.4f\\n", (int)seq, (int)sn->num_nodes, (double)lowest);\n'
     '        }\n'),
    ("decoder/drc_src/impd_drc_dynamic_payload.c",
     "    pkt_loss_frame_cnt = 0;\n    drc_config->apply_drc = 1;\n  }\n",
     '  fprintf(stderr, "T drc unit\\n");\n'),
    ("decoder/drc_src/impd_drc_static_payload.c",
     "  impd_drc_gen_instructions_for_drc_off(drc_config);\n  return (0);\n}\n",
     None),
    ("decoder/drc_src/impd_drc_static_payload.c",
     "  loudness_measure->reliability = temp & 3;\n",
     '  fprintf(stderr, "T loud method %d value %.4f system %d\\n", (int)loudness_measure->method_def, (double)loudness_measure->method_val, (int)loudness_measure->measurement_system);\n'),
]

SETS = ('  {\n    WORD32 t;\n    for (t = 0; t < drc_config->drc_instructions_uni_drc_count; t++)\n'
        '      fprintf(stderr, "T drc set %d effect %d\\n", (int)drc_config->str_drc_instruction_str[t].drc_set_id, (int)drc_config->str_drc_instruction_str[t].drc_set_effect);\n  }\n')


def build(directory):
    directory = pathlib.Path(directory).resolve()
    binary = directory / "traced-build" / "xaacdec"
    if binary.exists():
        return binary
    source = libxaac_tool.fetch(directory)
    copy = directory / "traced-source"
    if copy.exists():
        shutil.rmtree(copy)
    shutil.copytree(source, copy, ignore=shutil.ignore_patterns(".git"))
    for name, anchor, text in INSERTIONS:
        path = copy / name
        data = path.read_text()
        if data.count(anchor) != 1:
            raise SystemExit(f"{name}: the anchor {anchor!r} occurs {data.count(anchor)} times, not once")
        if text is None:
            # The trace of the sets goes before the anchor, which ends the parse of the configuration.
            data = data.replace(anchor, SETS + anchor)
        else:
            data = data.replace(anchor, anchor + text)
        path.write_text(data)
    out = directory / "traced-build"
    out.mkdir(exist_ok=True)
    subprocess.run(["cmake", str(copy), "-DCMAKE_BUILD_TYPE=Release", "-DCMAKE_C_FLAGS=-O2 -ffp-contract=off"], cwd=out, check=True, capture_output=True)
    subprocess.run(["cmake", "--build", ".", "--target", "xaacdec", "-j4"], cwd=out, check=True, capture_output=True)
    return binary


def libxaac_trace(xaac, path):
    with tempfile.TemporaryDirectory() as tmp:
        raw, meta = c.er_inputs(pathlib.Path(path), pathlib.Path(tmp))
        wav = pathlib.Path(tmp) / "out.wav"
        done = subprocess.run([str(xaac), f"-ifile:{raw}", f"-imeta:{meta}", f"-ofile:{wav}", "-mp4:1", "-pcmsz:16", "-peak_limiter_off:1", "-effect:1", "-target_loudness:-24"], capture_output=True, text=True)
    sets, loud, units, seqs = [], [], [], []
    for line in done.stderr.splitlines():
        if line.startswith("T drc set "):
            _, _, _, ident, _, effect = line.split()
            if (int(ident), int(effect)) not in sets:
                sets.append((int(ident), int(effect)))
        elif line.startswith("T loud method "):
            parts = line.split()
            loud.append((int(parts[3]), float(parts[5]), int(parts[7])))
        elif line.startswith("T drc seq "):
            seqs.append(float(line.split()[-1]))
        elif line.startswith("T drc unit"):
            units.append(min(seqs) if seqs else None)
            seqs = []
    return sets, loud[: len(loud)], units


def analyzer_trace(encspect, path):
    report = json.loads(subprocess.run([str(encspect), "--json", "--hide", "frames", str(path)], capture_output=True, text=True).stdout)
    root = (report[0] if isinstance(report, list) else report)
    sets, loud, gains = [], [], []

    def walk(node):
        if isinstance(node, dict):
            name = node.get("name")
            if name in ("DrcInstructionsUniDrc", "DrcInstructionsUniDrcV1"):
                kids = {k["name"]: k for k in node.get("children", [])}
                sets.append((int(kids["DRC Set ID"]["value"]), int(str(kids["DRC Set Effect"]["value"]).split()[0], 16)))
            elif name == "LoudnessMeasurement":
                kids = {k["name"]: k for k in node.get("children", [])}
                method = int(str(kids["Method Definition"]["value"]).split()[0])
                system = int(str(kids["Measurement System"]["value"]).split()[0])
                value = kids["Method Value"]["value"]
                loud.append((method, float(value) if isinstance(value, (int, float)) else None, system))
            elif name == "DRC Gain" and "values" in node and not gains:
                gains.extend(node["values"])
            for value in node.values():
                walk(value)
        elif isinstance(node, list):
            for value in node:
                walk(value)

    walk(root)
    return sets, loud, gains


def compare(xaac, encspect, path):
    theirs = libxaac_trace(xaac, path)
    ours = analyzer_trace(encspect, path)
    if sorted(theirs[0]) != sorted(set(ours[0])):
        return f"DRC sets: libxaac {sorted(theirs[0])}, the analyzer {sorted(set(ours[0]))}"
    # libxaac reads the loudness measurements once per configuration it parses; the analyzer's list is the first of them.
    count = len(ours[1])
    if count and theirs[1][:count] != [m for m in ours[1] if m[1] is not None][:count] and any(abs(a[1] - b[1]) > 1e-3 or a[0] != b[0] or a[2] != b[2] for a, b in zip(theirs[1][:count], ours[1]) if b[1] is not None):
        return f"loudness: libxaac {theirs[1][:count]}, the analyzer {ours[1]}"
    gains_theirs = [g for g in theirs[2] if g is not None]
    gains_ours = ours[2]
    if len(gains_theirs) < len(gains_ours):
        return f"gains: libxaac read {len(gains_theirs)} units with a gain, the analyzer {len(gains_ours)}"
    # libxaac also reads the gains of the units an audio pre-roll element carries, before the unit that holds it; the analyzer counts none of them (nested units are read without a tally).
    skipped = len(gains_theirs) - len(gains_ours)
    for i, value in enumerate(gains_ours):
        if abs(gains_theirs[skipped + i] - value) > 1e-6:
            return f"gains: unit {i} of those with a gain: libxaac {gains_theirs[skipped + i]} dB, the analyzer {value} dB (libxaac read {skipped} units before them)"
    return None


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--build", metavar="DIRECTORY")
    parser.add_argument("--xaacdec")
    parser.add_argument("--encspect", default=str(ROOT / "src/Encspect.Cli/bin/Release/net11.0/encspect"))
    parser.add_argument("files", nargs="+")
    args = parser.parse_args()
    if args.build:
        xaac = build(args.build)
        print(f"traced xaacdec: {xaac}")
    elif args.xaacdec:
        xaac = pathlib.Path(args.xaacdec)
    else:
        raise SystemExit("give --build DIRECTORY or --xaacdec PATH")
    different = 0
    for file in args.files:
        problem = compare(xaac, args.encspect, file)
        print(f"{file}: {problem or 'every set, loudness value and gain agrees'}")
        different += problem is not None
    return different


if __name__ == "__main__":
    sys.exit(main())
