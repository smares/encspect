#!/usr/bin/env python3
"""Compares what the analyzer reads of AAC's dynamic_range_info (ISO/IEC 14496-3 4.4.2.7) and of MPEG4_ancillary_data in the data stream element (Table 4.12) with what libxaac's decoder
reads (a copy of libxaac at the pinned commit with fprintf calls in decoder/ixheaacd_drc_freq_dec.c and decoder/ixheaacd_common_lpfuncs.c, made and built here).

    python3 scripts/fixtures/crosscheck_aac_drc_trace.py [--build DIRECTORY] [--xaacdec PATH] [--encspect PATH] [file.aac ...]

--build DIRECTORY fetches libxaac at the pinned commit (libxaac_tool.py) into DIRECTORY, adds the trace lines below to a copy and builds its test decoder there with CMake; the traced
decoder's path is printed and used. Without --build, --xaacdec names a decoder built so. The trace lines are text insertions at fixed anchors of the copy; nothing of libxaac is committed.
Without files, the AAC fixtures named drc-*, the FAAC 3.0 DRC fixtures (ADTS) and the hand-built fixture of the same fields are compared. The exit status is the number of files that differ.

What libxaac reads, and so what is compared:
- dynamic_range_info (ixheaacd_drc_element_read), per payload and in order: the program tag, the number of bytes of excluded channels, the interpolation scheme, the number of bands, the
  band tops, the program reference level (where present) and the gain of each band in quarter dB (sign and 7-bit control). libxaac keeps no reserved bits and no excluded channel flags.
- MPEG4_ancillary_data: ixheaacd_read_data_stream_element reads the fields of every data stream element that begins with 0xBC (it checks neither mpeg_audio_type nor the element's
  length), skipping their values; the trace prints the raw bits: bs_info (the audio type, dolby_surround_mode, drc_presentation_mode and stereo_downmix_mode, its last bit left out),
  the extension flag, the byte of the downmix levels (center and surround mix level with their on bits), compression_on and compression_value, and the coarse and fine grain
  timecodes. The analyzer's side is read from the file at its nodes' positions, so the comparison is of bits, not of formatted values. libxaac's own use of the compression value
  (ixheaacd_drc_read_compression) reads a stale position in a stream with several elements and is not traced. It keeps nothing of the extension (the downmix levels after the
  extension flag) or of what follows it, so those fields have no libxaac side.
- libxaac reads the first block twice, once while it finds the configuration ("T frame init 1" in the trace), which is left out; where it stops before it decodes any block, that pass
  is the one compared (LIBXAAC_STOPS).
"""
import argparse
import json
import pathlib
import shutil
import subprocess
import sys
import tempfile

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import libxaac_tool  # noqa: E402

ROOT = pathlib.Path(__file__).resolve().parents[2]
FIXTURES = ROOT / "tests/fixtures/aac"

# (file, anchor, replacement); each anchor must occur exactly once in the file, and is replaced.
COMMON = "decoder/ixheaacd_common_lpfuncs.c"
FREQ = "decoder/ixheaacd_drc_freq_dec.c"
INSERTIONS = [
    (COMMON,
     "VOID ixheaacd_read_data_stream_element(ia_bit_buf_struct *it_bit_buff,",
     "#include <stdio.h>\nstatic int xt_dse_count = 0;\nVOID ixheaacd_read_data_stream_element(ia_bit_buf_struct *it_bit_buff,"),
    (COMMON,
     "      int coarse_gain_present, fine_grain_present;\n",
     "      int coarse_gain_present, fine_grain_present;\n      int xt_bs, xt_ext, xt_dmx = -1, xt_comp = -1, xt_coarse = -1, xt_fine = -1;\n"),
    (COMMON,
     "      ixheaacd_read_bits_buf(&temp_bs, 8);\n\n      ixheaacd_read_bits_buf(&temp_bs, 3);\n",
     "      xt_bs = ixheaacd_read_bits_buf(&temp_bs, 8);\n\n      ixheaacd_read_bits_buf(&temp_bs, 3);\n"),
    (COMMON,
     "      ixheaacd_read_bits_buf(&temp_bs, 1);\n      compression_present",
     "      xt_ext = ixheaacd_read_bits_buf(&temp_bs, 1);\n      compression_present"),
    (COMMON,
     "      if (dmx_level_present) ixheaacd_read_bits_buf(&temp_bs, 8);\n",
     "      if (dmx_level_present) xt_dmx = ixheaacd_read_bits_buf(&temp_bs, 8);\n"),
    (COMMON,
     "      if (compression_present) ixheaacd_read_bits_buf(&temp_bs, 16);\n",
     "      if (compression_present) xt_comp = ixheaacd_read_bits_buf(&temp_bs, 16);\n"),
    (COMMON,
     "      if (coarse_gain_present) ixheaacd_read_bits_buf(&temp_bs, 16);\n",
     "      if (coarse_gain_present) xt_coarse = ixheaacd_read_bits_buf(&temp_bs, 16);\n"),
    (COMMON,
     "      if (fine_grain_present) ixheaacd_read_bits_buf(&temp_bs, 16);\n",
     "      if (fine_grain_present) xt_fine = ixheaacd_read_bits_buf(&temp_bs, 16);\n"
     "      xt_dse_count++;\n"
     "      fprintf(stderr, \"T dse %d bsinfo %d ext %d dmx %d comp %d coarse %d fine %d complete %d\\n\", xt_dse_count, xt_bs, xt_ext, xt_dmx, xt_comp, xt_coarse, xt_fine, (int)(temp_bs.cnt_bits >= 0));\n"),
    ("decoder/ixheaacd_aacdecoder.c",
     "  WORD ch, ele_type;\n  ia_aac_dec_state_struct *p_state_enhaacplus_dec;\n  ia_aac_decoder_struct *aac_dec_handle;\n",
     "  WORD ch, ele_type;\n  ia_aac_dec_state_struct *p_state_enhaacplus_dec;\n  ia_aac_decoder_struct *aac_dec_handle;\n  fprintf(stderr, \"T frame init %d\\n\", (int)is_init);\n"),
    (FREQ,
     "static WORD32 ixheaacd_drc_excluded_channels(ia_bit_buf_struct *it_bit_buf,",
     "#include <stdio.h>\nstatic int xt_excl = 0, xt_pce = -1;\n"
     "static WORD32 ixheaacd_drc_excluded_channels(ia_bit_buf_struct *it_bit_buf,"),
    (FREQ,
     "    num_excl_chan += 7;\n  }\n\n  return nbyte;\n",
     "    num_excl_chan += 7;\n  }\n  xt_excl = nbyte;\n\n  return nbyte;\n"),
    (FREQ,
     "  pstr_bs_data->drc_num_bands = 1;\n\n  pce_tag_present",
     "  pstr_bs_data->drc_num_bands = 1;\n  xt_excl = 0;\n  xt_pce = -1;\n\n  pce_tag_present"),
    (FREQ,
     "    ixheaacd_read_bits_buf(it_bit_buf, 4);/*pce_instance_tag*/",
     "    xt_pce = ixheaacd_read_bits_buf(it_bit_buf, 4);/*pce_instance_tag*/"),
    (FREQ,
     "  pstr_bs_data->max_dyn_rng_dlbl = max_dyn_rng_dlbl;\n\n  return nbyte;\n",
     "  pstr_bs_data->max_dyn_rng_dlbl = max_dyn_rng_dlbl;\n"
     "  {\n    WORD32 t;\n"
     "    fprintf(stderr, \"T dri pce %d excl %d interp %d bands %d ref %d\", (int)xt_pce, (int)xt_excl, (int)pstr_bs_data->drc_interpolation_scheme, (int)pstr_bs_data->drc_num_bands,\n"
     "            pstr_bs_data->prog_ref_level_present ? (int)pstr_bs_data->prog_ref_level : -1);\n"
     "    fprintf(stderr, \" tops\");\n"
     "    for (t = 0; t < pstr_bs_data->drc_num_bands; t++) fprintf(stderr, \" %d\", (int)pstr_bs_data->drc_band_top[t]);\n"
     "    fprintf(stderr, \" gains\");\n"
     "    for (t = 0; t < pstr_bs_data->drc_num_bands; t++) fprintf(stderr, \" %d\", (int)pstr_bs_data->dyn_rng_dlbl[t]);\n"
     "    fprintf(stderr, \"\\n\");\n  }\n\n  return nbyte;\n"),
]

# libxaac's test decoder stops reading a file after some blocks: it reports "Element instance tag mismatch, because of new channel mode" (non fatal) and drops what follows
# (docs/development.md, "AAC decoding"; the hand-built DRC files are in LIBXAAC_CUT_SHORT of crosscheck_aac_pcm.py). The file's name, the number of dynamic_range_info payloads libxaac
# and data stream elements with the sync byte libxaac reads, and the reason; the analyzer's first ones are compared and the rest is not.
STOP = ("libxaac reports \"Element instance tag mismatch, because of new channel mode\" (non fatal) at the first block that follows a block with dynamic_range_info in a stream whose blocks carry a "
        "data stream element, or that holds two dynamic_range_info payloads, and drops the output (bisected with this build, docs/development.md); why is not traced")
LIBXAAC_STOPS = {
    "drc-dynamic-range-info.aac": (5, 0, "decoded", STOP),
    "drc-ancillary-data.aac": (1, 4, "decoded", STOP),
    "drc-ancillary-data-invalid.aac": (0, 8, "decoded", STOP),
    "faac-3.0-drc-adts.aac": (1, 0, "configuration", "libxaac stops before it decodes the first block (an element instance tag mismatch on its second, then lost ADTS synchronization): only the payload it reads of the first block while it finds the configuration is compared"),
}

# Data stream elements that begin with the sync byte 0xBC, which libxaac reads fields from (it does not look at mpeg_audio_type or at any length) and the analyzer does not read as
# MPEG4_ancillary_data: file name, 1-based index among such elements, the reason. Each must be a data stream element that libxaac read and the analyzer left as bytes.
NOT_ANCILLARY = {
    ("drc-ancillary-data-invalid.aac", 7): "mpeg_audio_type 0, which libxaac's data stream element reader does not look at (its compression reader does, ixheaacd_drc_read_compression)",
    ("drc-ancillary-data-invalid.aac", 8): "three bytes whose status bits announce a downmix level byte that the element does not hold: libxaac reads it from the bytes after the element (it reads a copy of the whole buffer)",
}


def build(directory):
    directory = pathlib.Path(directory).resolve()
    binary = directory / "aac-traced-build" / "xaacdec"
    if binary.exists():
        return binary
    source = libxaac_tool.fetch(directory)
    copy = directory / "aac-traced-source"
    if copy.exists():
        shutil.rmtree(copy)
    shutil.copytree(source, copy, ignore=shutil.ignore_patterns(".git"))
    for name, anchor, text in INSERTIONS:
        path = copy / name
        data = path.read_text()
        if data.count(anchor) != 1:
            raise SystemExit(f"{name}: the anchor {anchor!r} occurs {data.count(anchor)} times, not once")
        path.write_text(data.replace(anchor, text))
    out = directory / "aac-traced-build"
    out.mkdir(exist_ok=True)
    subprocess.run(["cmake", str(copy), "-DCMAKE_BUILD_TYPE=Release", "-DCMAKE_C_FLAGS=-O2 -ffp-contract=off"], cwd=out, check=True, capture_output=True)
    subprocess.run(["cmake", "--build", ".", "--target", "xaacdec", "-j4"], cwd=out, check=True, capture_output=True)
    return binary


def parse_payload(parts):
    at = parts.index("tops")
    gains = parts.index("gains")
    return {"pce": int(parts[3]), "excl": int(parts[5]), "interp": int(parts[7]), "bands": int(parts[9]), "ref": int(parts[11]),
            "tops": [int(v) for v in parts[at + 1:gains]], "gains": [int(v) for v in parts[gains + 1:]]}


def libxaac_trace(xaac, path):
    """(payloads, elements): the dynamic_range_info payloads in order, each a dict of the fields printed (libxaac reads the first block twice, once while it finds the configuration: the lines of that
    pass, which "T frame init 1" marks, are left out), and the fields of the data stream elements that begin with 0xBC, in order."""
    with tempfile.TemporaryDirectory() as tmp:
        wav = pathlib.Path(tmp) / "out.wav"
        done = subprocess.run([str(xaac), f"-ifile:{path}", f"-ofile:{wav}", "-pcmsz:16", "-peak_limiter_off:1"], capture_output=True, text=True)
    payloads, elements, configuration = [], [], []
    skip = False
    for line in done.stderr.splitlines():
        parts = line.split()
        if line.startswith("T frame "):
            skip = parts[3] == "1"
        elif skip and line.startswith("T dri "):
            configuration.append(parse_payload(parts))
        elif skip:
            continue
        elif line.startswith("T dri "):
            payloads.append(parse_payload(parts))
        elif line.startswith("T dse "):
            values = [int(v) for v in parts[4::2]]
            elements.append(dict(zip(["bsinfo", "ext", "dmx", "comp", "coarse", "fine", "complete"], values)))
    return payloads, elements, configuration


def walk(node, visit):
    visit(node)
    for child in node.get("children", []):
        walk(child, visit)


def analyzer_trace(encspect, path):
    """The same two lists from the analyzer's report: the payloads in file order (gains in quarter dB) and, per data stream element whose first data byte is the sync 0xBC (libxaac's own
    test), the raw bits of the fields libxaac reads, taken from the file at the nodes' positions, or None for one the analyzer leaves as bytes."""
    report = json.loads(subprocess.run([str(encspect), "--json", str(path)], capture_output=True, text=True, check=True).stdout)
    root = (report[0] if isinstance(report, list) else report)["root"]
    data = pathlib.Path(path).read_bytes()
    payloads, elements = [], []

    def raw(node):
        length = node["bitLength"] if "bitLength" in node else node["length"] * 8
        start = node["offset"] * 8 + node.get("bitOffset", 0)
        end = start + length
        chunk = int.from_bytes(data[start // 8:(end + 7) // 8], "big")
        return (chunk >> (((end + 7) // 8) * 8 - end)) & ((1 << length) - 1)

    def visit(node):
        kids = {k["name"]: k for k in node.get("children", []) if k["name"] not in ("DRC Band Top", "Dynamic Range")}
        if node["name"] == "Extension Payload" and "HasPceTag" in kids:
            children = node["children"]
            payload = {"pce": int(kids["PCE Instance Tag"]["value"]) if "PCE Instance Tag" in kids else -1,
                       "excl": int(kids["Excluded Channels"]["value"]) // 7 if "Excluded Channels" in kids else 0,
                       "interp": int(kids["DRC Interpolation Scheme"]["value"]) if "DRC Interpolation Scheme" in kids else 0,
                       "ref": round(-float(kids["Program Reference Level"]["value"]) * 4) if "Program Reference Level" in kids else -1,
                       "tops": [int(k["value"]) for k in children if k["name"] == "DRC Band Top"] or [255],
                       "gains": [round(float(k["value"]) * 4) for k in children if k["name"] == "Dynamic Range"]}
            payload["bands"] = len(payload["gains"])
            payloads.append(payload)
        elif node["name"] == "DSE" and "Element Instance Tag" in {k["name"] for k in node.get("children", [])}:
            payload_node = next((k for k in node["children"] if k["name"] in ("Data", "MPEG4 Ancillary Data")), None)
            if payload_node is None or payload_node["length"] < 1 or data[payload_node["offset"]] != 0xBC:
                return
            if payload_node["name"] == "Data":
                elements.append(None)
                return
            kids = {k["name"]: k for k in payload_node.get("children", [])}

            def field(name):
                return raw(kids[name]) if name in kids else -1

            entry = {"bsinfo": (3 << 5) | (field("Dolby Surround Mode") << 3) | (field("DRC Presentation Mode") << 1) | field("Stereo Downmix Mode"),
                     "ext": field("HasExtension"), "dmx": -1, "comp": -1, "coarse": field("Coarse Grain Timecode"), "fine": field("Fine Grain Timecode")}
            if "HasDownmixLevels" in kids and field("HasDownmixLevels"):
                entry["dmx"] = (field("HasCenterMixLevel") << 7) | (field("Center Mix Level") << 4) | (field("HasSurroundMixLevel") << 3) | field("Surround Mix Level")
            if "HasCompression" in kids and field("HasCompression"):
                entry["comp"] = (field("IsCompressionOn") << 8) | field("Compression Gain")
            elements.append(entry)

    walk(root, visit)
    return payloads, elements


def compare(xaac, encspect, path):
    theirs, read, configuration = libxaac_trace(xaac, path)
    ours, elements = analyzer_trace(encspect, path)
    name = pathlib.Path(path).name
    expected, expected_elements = LIBXAAC_STOPS[name][:2] if name in LIBXAAC_STOPS else (len(ours), len(elements))
    if name in LIBXAAC_STOPS and LIBXAAC_STOPS[name][2] == "configuration":
        # libxaac stops before it decodes the first block: the payloads it read of that block while it found the configuration (read twice) are what there is to compare.
        if not configuration or any(c != configuration[0] for c in configuration):
            return [f"libxaac read {len(configuration)} dynamic_range_info payloads of the first block, not all equal"], 0, 0
        theirs = configuration[:1]
    if (len(theirs), len(read)) != (expected, expected_elements):
        return [f"libxaac read {len(theirs)} dynamic_range_info payloads and {len(read)} data stream elements with the sync byte, expected {expected} and {expected_elements} (the analyzer's: {len(ours)} and {len(elements)})"], 0, 0
    problems = []
    for i, (a, b) in enumerate(zip(theirs, ours[:expected])):
        for key in ("pce", "excl", "interp", "bands", "ref", "tops", "gains"):
            if a[key] != b[key]:
                problems.append(f"payload {i}: {key}: libxaac {a[key]}, the analyzer {b[key]}")
    for index, (a, b) in enumerate(zip(read, elements[:expected_elements]), 1):
        if not a["complete"]:
            continue
        if b is None:
            if NOT_ANCILLARY.get((name, index)) is None:
                problems.append(f"data stream element {index}: libxaac reads its fields, the analyzer leaves it as bytes")
            continue
        if (name, index) in NOT_ANCILLARY:
            problems.append(f"data stream element {index}: listed in NOT_ANCILLARY, but the analyzer reads it")
        for key in ("bsinfo", "ext", "dmx", "coarse", "fine"):
            if (a[key] >> 1 if key == "bsinfo" else a[key]) != b[key]:
                problems.append(f"data stream element {index}: {key}: libxaac {a[key]}, the analyzer {b[key]}")
        if (a["comp"] & 0x1FF if a["comp"] >= 0 else -1) != b["comp"]:
            problems.append(f"data stream element {index}: compression_on and compression_value: libxaac {a['comp'] & 0x1FF if a['comp'] >= 0 else -1}, the analyzer {b['comp']}")
    return problems, expected, expected_elements


def default_files():
    files = sorted((FIXTURES / "adts").glob("drc-*.aac")) + sorted(FIXTURES.glob("faac-3.0-drc*.aac"))
    return [str(f) for f in files]


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--build", metavar="DIRECTORY")
    parser.add_argument("--xaacdec")
    parser.add_argument("--encspect", default=str(ROOT / "src/Encspect.Cli/bin/Release/net10.0/encspect"))
    parser.add_argument("files", nargs="*")
    args = parser.parse_args()
    if args.build:
        xaac = build(args.build)
        print(f"traced xaacdec: {xaac}")
    elif args.xaacdec:
        xaac = pathlib.Path(args.xaacdec)
    else:
        raise SystemExit("give --build DIRECTORY or --xaacdec PATH")
    different = 0
    for file in args.files or default_files():
        problems, payloads, elements = compare(xaac, args.encspect, file)
        print(f"{pathlib.Path(file).name}: " + ("; ".join(problems) if problems else f"{payloads} dynamic_range_info payloads and {elements} data stream elements agree"))
        different += bool(problems)
    return different


if __name__ == "__main__":
    sys.exit(main())
