#!/usr/bin/env python3
"""Compares what the analyzer reads of AAC's dynamic_range_info (ISO/IEC 14496-3 4.4.2.7) and of MPEG4_ancillary_data in the data stream element (Table 4.12) with what libxaac's decoder
reads (a copy of libxaac at the pinned commit with fprintf calls in decoder/ixheaacd_drc_freq_dec.c and decoder/ixheaacd_common_lpfuncs.c, made and built here).

    python3 scripts/fixtures/crosscheck_aac_drc_trace.py [--build DIRECTORY] [--xaacdec PATH] [--encspect PATH] [--scan] [file ...]

--build DIRECTORY fetches libxaac at the pinned commit (libxaac_tool.py) into DIRECTORY, adds the trace lines below to a copy and builds its test decoder there with CMake; the traced
decoder's path is printed and used (a build whose insertions differ from these is made again). Without --build, --xaacdec names a decoder built so. The trace lines are text
insertions at fixed anchors of the copy; nothing of libxaac is committed. Without files, FILES is compared: the fixtures of tests/fixtures/aac that carry dynamic_range_info or
MPEG4_ancillary_data (an MP4 file's access units are copied into ADTS with ffmpeg, as crosscheck_aac_pcm.py does). --scan lists the fixtures under tests/fixtures that carry them
and are not in FILES. The exit status is the number of files that differ.

The comparison is per block: the blocks libxaac decodes (a "T frame init 0" mark each) against the analyzer's raw data blocks or access units, with equal numbers of payloads and of
data stream elements with the sync byte on both sides. Where libxaac stops early (LIBXAAC_BLOCKS) or reads an element the analyzer does not (NOT_ANCILLARY), the entry says what it does.

What libxaac reads, and so what is compared (every analyzer value is the raw bits at its node's position in the file):
- dynamic_range_info (ixheaacd_drc_element_read), per payload: the program tag and its reserved bits, the excluded channel flags (b_channel_on, the first eight) and the bytes they take,
  the interpolation scheme, the number of bands, the band tops, the program reference level and its reserved bit, and the gain of each band (sign and 7-bit control).
- MPEG4_ancillary_data: ixheaacd_read_data_stream_element reads the fields of every data stream element that begins with 0xBC (it checks neither mpeg_audio_type nor the element's
  length) and drops their values; the trace prints the raw bits: bs_info (its last bit left out; it holds mpeg_audio_type, dolby_surround_mode, drc_presentation_mode and
  stereo_downmix_mode), the extension flag, the byte of the downmix levels (center and surround mix level with their on bits), compression_on and compression_value, and the
  coarse and fine grain timecodes. libxaac's own use of the compression value (ixheaacd_drc_read_compression) reads a position of an earlier block in a stream of several data stream
  elements and is not traced. It keeps nothing of the extension (the downmix levels after the extension flag) or of what follows it, so those fields have no libxaac side.
- libxaac reads the first block twice, once while it finds the configuration ("T frame init 1" in the trace): those lines are left out, except where it decodes no block.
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

import mediainfo_tool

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
     "#include <stdio.h>\nstatic int xt_excl = 0, xt_pce = -1, xt_pcer = -1, xt_refr = -1;\n"
     "static WORD32 ixheaacd_drc_excluded_channels(ia_bit_buf_struct *it_bit_buf,"),
    (FREQ,
     "    num_excl_chan += 7;\n  }\n\n  return nbyte;\n",
     "    num_excl_chan += 7;\n  }\n  xt_excl = nbyte;\n\n  return nbyte;\n"),
    (FREQ,
     "  pstr_bs_data->drc_num_bands = 1;\n\n  pce_tag_present",
     "  pstr_bs_data->drc_num_bands = 1;\n  xt_excl = 0;\n  xt_pce = -1;\n  xt_pcer = -1;\n  xt_refr = -1;\n\n  pce_tag_present"),
    (FREQ,
     "    ixheaacd_read_bits_buf(it_bit_buf, 4);/*drc_tag_reserved_bits*/",
     "    xt_pcer = ixheaacd_read_bits_buf(it_bit_buf, 4);/*drc_tag_reserved_bits*/"),
    (FREQ,
     "    ixheaacd_read_bits_buf(it_bit_buf, 1);/*prog_ref_level_reserved_bits*/",
     "    xt_refr = ixheaacd_read_bits_buf(it_bit_buf, 1);/*prog_ref_level_reserved_bits*/"),
    (FREQ,
     "    ixheaacd_read_bits_buf(it_bit_buf, 4);/*pce_instance_tag*/",
     "    xt_pce = ixheaacd_read_bits_buf(it_bit_buf, 4);/*pce_instance_tag*/"),
    (FREQ,
     "  pstr_bs_data->max_dyn_rng_dlbl = max_dyn_rng_dlbl;\n\n  return nbyte;\n",
     "  pstr_bs_data->max_dyn_rng_dlbl = max_dyn_rng_dlbl;\n"
     "  {\n    WORD32 t;\n"
     "    fprintf(stderr, \"T dri pce %d pcer %d excl %d flags\", (int)xt_pce, (int)xt_pcer, (int)xt_excl);\n"
     "    for (t = 0; t < MAX_AUDIO_CHANNELS; t++) fprintf(stderr, \" %d\", (int)!pstr_bs_data->b_channel_on[t]);\n"
     "    fprintf(stderr, \" interp %d bands %d ref %d refr %d\", (int)pstr_bs_data->drc_interpolation_scheme, (int)pstr_bs_data->drc_num_bands,\n"
     "            pstr_bs_data->prog_ref_level_present ? (int)pstr_bs_data->prog_ref_level : -1, (int)xt_refr);\n"
     "    fprintf(stderr, \" tops\");\n"
     "    for (t = 0; t < pstr_bs_data->drc_num_bands; t++) fprintf(stderr, \" %d\", (int)pstr_bs_data->drc_band_top[t]);\n"
     "    fprintf(stderr, \" gains\");\n"
     "    for (t = 0; t < pstr_bs_data->drc_num_bands; t++) fprintf(stderr, \" %d\", (int)pstr_bs_data->dyn_rng_dlbl[t]);\n"
     "    fprintf(stderr, \"\\n\");\n  }\n\n  return nbyte;\n"),
]

# The files that carry dynamic_range_info or MPEG4_ancillary_data in the committed fixtures (found with `--scan`, which reads every fixture's report), each with a folder under tests/fixtures/aac.
FILES = [
    "adts/drc-dynamic-range-info.aac",
    "adts/drc-ancillary-data.aac",
    "adts/drc-ancillary-data-invalid.aac",
    "adts/drc-ancillary-mode-one.aac",
    "adts/drc-uni-drc.aac",
    "adts/drc-uni-drc-info.aac",
    "adts/drc-uni-drc-sbr.aac",
    "adts/fill-and-data.aac",
    "adts/fill-sbr-with-other-payload.aac",
    "faac-3.0-drc-adts.aac",
    "faac-3.0-drc.m4a",
]

# Where libxaac's test decoder stops before the end of a file, each with what the trace and its messages show (the cause inside libxaac is not traced beyond that):
# - ("blocks", n, last, reason): it decodes n blocks (each has a "T frame init 0" mark) and reads `last` payloads in the nth, or all of the analyzer's where None; the analyzer's first n
#   blocks are compared and the rest have no libxaac side. The analyzer must have more than n blocks.
# - ("configuration", extra, reason): it decodes no block; what it reads of the first block is compared, which is the analyzer's payloads of that block followed by `extra` (a list of
#   payloads, or "repeat" for the same payloads read a second time).
FIRST_TWO = ("a fill element that holds two extension payloads: libxaac reads the first, reports the non fatal \"Element instance tag mismatch, because of new channel mode\" in that block "
             "and decodes no block after it")
LIBXAAC_BLOCKS = {
    "drc-dynamic-range-info.aac": ("blocks", 6, 1, "block 5, which holds two dynamic_range_info payloads in one fill element, of which libxaac reads the first; " + FIRST_TWO),
    "drc-ancillary-data.aac": ("blocks", 4, None, "libxaac writes the first three blocks, reads the dynamic_range_info payload of the fourth, and ends there with no message (xaacdec prints TOTAL FRAMES 5, "
                               "the configuration pass included)"),
    "fill-and-data.aac": ("blocks", 6, None, "block 5, whose fill element holds dynamic_range_info and EXT_FILL_DATA: libxaac reads the payload, reports the non fatal \"Element instance tag "
                          "mismatch, because of new channel mode\" and decodes no block after it"),
    "fill-sbr-with-other-payload.aac": ("configuration", [{"pce": -1, "pcer": -1, "excl": 0, "flags": [0] * 8, "interp": 0, "bands": 1, "ref": -1, "refr": -1, "tops": [4], "gains": [64]}],
                                        "its fill element holds dynamic_range_info and then an SBR payload: after the first payload libxaac reads a second dynamic_range_info payload from "
                                        "the bytes of the SBR payload (the extra payload listed) and stops with the fatal \"Invalid DRC data\" (ixheaacd_drc_freq_dec.c, two payloads covering the same channels)"),
    "faac-3.0-drc-adts.aac": ("configuration", "repeat", "the fill element stands before the channel pair element: libxaac reads its payload in the configuration pass and once more before it would decode "
                              "the block, reports the non fatal \"Element instance tag mismatch, because of new channel mode\" and decodes no block"),
    "faac-3.0-drc.m4a": ("configuration", "repeat", "the same as faac-3.0-drc-adts.aac (this file's access units are copied into ADTS)"),
}

# Differences in the data stream elements that begin with the sync byte 0xBC, which libxaac's reader reads fields from (it looks at neither mpeg_audio_type nor the element's length):
# (file name, 0-based block, 0-based position among the block's such elements) and the reason. A key is for an element the analyzer leaves as bytes or has no libxaac line for;
# each must be needed, and a pin that is not is a failure.
NOT_ANCILLARY = {
    ("drc-ancillary-data-invalid.aac", 6, 0): "mpeg_audio_type 0 (bc 00 04 01 40): libxaac's data stream element reader looks at no audio type (its compression reader does, ixheaacd_drc_read_compression)",
    ("drc-ancillary-data-invalid.aac", 8, 0): "three bytes (bc c0 10) whose status bits announce a downmix level byte that the element does not hold: libxaac reads it from the bytes after the element (it reads a copy of the whole buffer)",
    ("drc-ancillary-data-invalid.aac", 10, 0): "the last element of the file (bc c0 07 00 00) announces more bytes than it and the input hold: libxaac's read runs past the end of its input and prints no line",
}


def build(directory):
    directory = pathlib.Path(directory).resolve()
    binary = directory / "aac-traced-build" / "xaacdec"
    source = libxaac_tool.fetch(directory)
    copy = directory / "aac-traced-source"
    if binary.exists() and copy.exists() and all(anchor_ok(copy, name, text) for name, _, text in INSERTIONS):
        return binary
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
    for command in (["cmake", str(copy), "-DCMAKE_BUILD_TYPE=Release", "-DCMAKE_C_FLAGS=-O2 -ffp-contract=off"], ["cmake", "--build", ".", "--target", "xaacdec", "-j4"]):
        done = subprocess.run(command, cwd=out, capture_output=True, text=True)
        if done.returncode != 0:
            raise SystemExit(f"{' '.join(command[:2])} failed:\n{done.stdout[-2000:]}\n{done.stderr[-2000:]}")
    return binary


def anchor_ok(copy, name, text):
    """Whether the traced copy still holds an insertion (so that a binary built from an older version of the insertions is not reused)."""
    return text in (copy / name).read_text()


def parse_payload(parts):
    at = parts.index("tops")
    gains = parts.index("gains")
    flags = parts.index("flags")
    interp = parts.index("interp")
    fields = dict(zip(parts[2:flags:2], (int(v) for v in parts[3:flags:2])))
    rest = dict(zip(parts[interp:at:2], (int(v) for v in parts[interp + 1:at:2])))
    return {"pce": fields["pce"], "pcer": fields["pcer"], "excl": fields["excl"], "flags": [int(v) for v in parts[flags + 1:interp]], "interp": rest["interp"], "bands": rest["bands"],
            "ref": rest["ref"], "refr": rest["refr"], "tops": [int(v) for v in parts[at + 1:gains]], "gains": [int(v) for v in parts[gains + 1:]]}


def libxaac_trace(xaac, path):
    """(blocks, configuration, output): blocks are the blocks libxaac decoded, each {"dri": payloads, "dse": the 0xBC data stream elements' fields}; configuration is the payloads it read
    while it found the configuration (the first block, read in a pass of its own, marked "T frame init 1"); output is its message text."""
    with tempfile.TemporaryDirectory() as tmp:
        wav = pathlib.Path(tmp) / "out.wav"
        done = subprocess.run([str(xaac), f"-ifile:{path}", f"-ofile:{wav}", "-pcmsz:16", "-peak_limiter_off:1"], capture_output=True, text=True)
    blocks, configuration = [], []
    initial = False
    for line in done.stderr.splitlines():
        parts = line.split()
        if line.startswith("T frame "):
            initial = parts[3] == "1"
            if not initial:
                blocks.append({"dri": [], "dse": []})
        elif line.startswith("T dri "):
            (configuration if initial else blocks[-1]["dri"]).append(parse_payload(parts))
        elif line.startswith("T dse ") and not initial:
            values = [int(v) for v in parts[4::2]]
            blocks[-1]["dse"].append(dict(zip(["bsinfo", "ext", "dmx", "comp", "coarse", "fine"], values)))
    return blocks, configuration, done.stderr


def walk(node, visit):
    visit(node)
    for child in node.get("children", []):
        walk(child, visit)


def analyzer_trace(encspect, path):
    """The analyzer's blocks, each {"dri": payloads, "dse": entries}: every field is the raw bits at its node's position in the file (so a formatted value is never compared); a
    data stream element whose first data byte is the sync 0xBC (libxaac's own test) is an entry, None where the analyzer leaves it as bytes."""
    report = mediainfo_tool.plain(json.loads(subprocess.run([str(encspect), "--json", str(path)], capture_output=True, text=True, check=True).stdout))
    root = (report[0] if isinstance(report, list) else report)["root"]
    data = pathlib.Path(path).read_bytes()
    blocks = []

    def raw(node):
        length = node["bitLength"] if "bitLength" in node else node["length"] * 8
        start = node["offset"] * 8 + node.get("bitOffset", 0)
        end = start + length
        chunk = int.from_bytes(data[start // 8:(end + 7) // 8], "big")
        return (chunk >> (((end + 7) // 8) * 8 - end)) & ((1 << length) - 1)

    def payload(node):
        children = node["children"]
        kids = {k["name"]: k for k in children}

        def one(name):
            return raw(kids[name]) if name in kids else -1

        flags = [0] * 8
        masks = 0
        if "Excluded Channels" in kids:
            node_bits = kids["Excluded Channels"]["bitLength"] if "bitLength" in kids["Excluded Channels"] else kids["Excluded Channels"]["length"] * 8
            masks = node_bits // 8
            value = raw(kids["Excluded Channels"])
            for m in range(masks):
                for i in range(7):
                    if m * 7 + i < 8:
                        flags[m * 7 + i] = (value >> (node_bits - 1 - (m * 8 + i))) & 1
        gains = []
        for k in children:
            if k["name"] == "Dynamic Range":
                v = raw(k)
                gains.append(-(v & 127) if v >> 7 else v & 127)
        return {"pce": one("PCE Instance Tag"), "pcer": one("DRC Tag Reserved Bits"), "excl": masks, "flags": flags, "interp": max(one("DRC Interpolation Scheme"), 0),
                "bands": len(gains), "ref": one("Program Reference Level"), "refr": one("Program Reference Level Reserved Bit"),
                "tops": [raw(k) for k in children if k["name"] == "DRC Band Top"] or [255], "gains": gains}

    def element(node):
        payload_node = next((k for k in node["children"] if k["name"] in ("Data", "MPEG4 Ancillary Data")), None)
        if payload_node is None or payload_node["length"] < 1 or data[payload_node["offset"]] != 0xBC:
            return
        if payload_node["name"] == "Data":
            blocks[-1]["dse"].append(None)
            return
        kids = {k["name"]: k for k in payload_node.get("children", [])}

        def field(name):
            return raw(kids[name]) if name in kids else -1

        entry = {"bsinfo": (field("MPEG Audio Type") << 5) | (field("Dolby Surround Mode") << 3) | (field("DRC Presentation Mode") << 1) | field("Stereo Downmix Mode"),
                 "ext": field("HasExtension"), "dmx": -1, "comp": -1, "coarse": field("Coarse Grain Timecode"), "fine": field("Fine Grain Timecode")}
        if field("HasDownmixLevels") > 0:
            entry["dmx"] = (field("HasCenterMixLevel") << 7) | (field("Center Mix Level") << 4) | (field("HasSurroundMixLevel") << 3) | field("Surround Mix Level")
        if field("HasCompression") > 0:
            entry["comp"] = (field("IsCompressionOn") << 8) | field("Compression Gain")
        blocks[-1]["dse"].append(entry)

    def visit(node):
        if node["name"] in ("Raw Data Block", "Access Unit"):
            blocks.append({"dri": [], "dse": []})
        elif not blocks:
            return
        elif node["name"] == "Extension Payload" and any(k["name"] == "HasPceTag" for k in node.get("children", [])):
            blocks[-1]["dri"].append(payload(node))
        elif node["name"] == "DSE" and any(k["name"] == "Element Instance Tag" for k in node.get("children", [])):
            element(node)

    walk(root, visit)
    return blocks


def compare(xaac, encspect, path, source, used):
    """The problems of one file; used collects the NOT_ANCILLARY keys that were needed."""
    name = pathlib.Path(path).name
    theirs, configuration, output = libxaac_trace(xaac, source)
    ours = analyzer_trace(encspect, path)
    problems = []
    pin = LIBXAAC_BLOCKS.get(name)
    if pin is not None and pin[0] == "configuration":
        if theirs:
            return [f"listed as decoding no block, but libxaac decoded {len(theirs)}"], 0, 0
        first = ours[0]["dri"]
        expected = first + first if pin[1] == "repeat" else first + pin[1]
        if configuration != expected:
            return [f"first block, configuration pass: libxaac read {len(configuration)} payloads, expected {len(expected)} ({pin[0]} entry), or they differ"], 0, 0
        if ours[0]["dse"]:
            return ["the first block holds data stream elements with the sync byte, which libxaac does not read in this pass"], 0, 0
        return [], len(first), 0
    count = pin[1] if pin is not None else len(ours)
    if len(theirs) != count:
        return [f"libxaac decoded {len(theirs)} blocks, expected {count} of the analyzer's {len(ours)}"], 0, 0
    if pin is not None and not len(ours) > count:
        problems.append(f"listed in LIBXAAC_BLOCKS with {count} blocks, but the analyzer has {len(ours)}")
    last = pin[2] if pin is not None else None
    payloads = elements = 0
    for b in range(count):
        a, o = theirs[b], ours[b]
        wanted = last if last is not None and b == count - 1 else len(o["dri"])
        if len(a["dri"]) != wanted or len(o["dri"]) < wanted:
            problems.append(f"block {b}: libxaac read {len(a['dri'])} dynamic_range_info payloads, expected {wanted} of the analyzer's {len(o['dri'])}")
        for i, (x, y) in enumerate(zip(a["dri"], o["dri"])):
            payloads += 1
            for key in x:
                if x[key] != y[key]:
                    problems.append(f"block {b} payload {i}: {key}: libxaac {x[key]}, the analyzer {y[key]}")
        for k in range(max(len(a["dse"]), len(o["dse"]))):
            key = (name, b, k)
            x = a["dse"][k] if k < len(a["dse"]) else None
            y = o["dse"][k] if k < len(o["dse"]) else None
            if x is None or y is None:
                if key in NOT_ANCILLARY and k < len(o["dse"]):
                    used.add(key)
                else:
                    problems.append(f"block {b} element {k}: libxaac {'reads no fields' if x is None else 'reads its fields'}, the analyzer {'has none' if k >= len(o['dse']) else 'leaves it as bytes' if y is None else 'reads it'}")
                continue
            if key in NOT_ANCILLARY:
                problems.append(f"block {b} element {k}: listed in NOT_ANCILLARY, but both read it")
            elements += 1
            for field in ("bsinfo", "ext", "dmx", "coarse", "fine"):
                if (x[field] >> 1 if field == "bsinfo" else x[field]) != y[field]:
                    problems.append(f"block {b} element {k}: {field}: libxaac {x[field]}, the analyzer {y[field]}")
            lx = x["comp"] & 0x1FF if x["comp"] >= 0 else -1
            if lx != y["comp"]:
                problems.append(f"block {b} element {k}: compression_on and compression_value: libxaac {lx}, the analyzer {y['comp']}")
    return problems, payloads, elements


def adts_copy(path, directory):
    """The file itself where it is ADTS, else its access units copied into ADTS, unchanged, as crosscheck_aac_pcm.py does (xaacdec reads raw ADTS)."""
    if path.suffix == ".aac":
        return path
    copy = directory / "input.aac"
    subprocess.run(["ffmpeg", "-v", "error", "-y", "-ignore_editlist", "1", "-i", str(path), "-c", "copy", "-f", "adts", str(copy)], check=True, capture_output=True)
    return copy


def scan(encspect):
    """Prints the fixtures under tests/fixtures that carry dynamic_range_info or an ancillary data node and are not in FILES (a check for a new fixture, not a CI step)."""
    listed = {str(FIXTURES / f) for f in FILES}
    missing = 0
    done = subprocess.run([encspect, "--ndjson", str(ROOT / "tests/fixtures")], capture_output=True, text=True)
    for line in done.stdout.splitlines():
        if ("EXT_DYNAMIC_RANGE" in line or "MPEG4 Ancillary Data" in line) and json.loads(line)["source"] != "" :
            source = str(ROOT / json.loads(line)["source"]) if not json.loads(line)["source"].startswith("/") else json.loads(line)["source"]
            if source not in listed:
                print(f"not listed: {source}")
                missing += 1
    return missing


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--build", metavar="DIRECTORY")
    parser.add_argument("--xaacdec")
    parser.add_argument("--encspect", default=str(ROOT / "src/Encspect.Cli/bin/Release/net11.0/encspect"))
    parser.add_argument("--scan", action="store_true", help="list the fixtures with these fields that FILES lacks")
    parser.add_argument("files", nargs="*")
    args = parser.parse_args()
    if args.scan:
        return scan(args.encspect)
    if args.build:
        xaac = build(args.build)
        print(f"traced xaacdec: {xaac}")
    elif args.xaacdec:
        xaac = pathlib.Path(args.xaacdec)
    else:
        raise SystemExit("give --build DIRECTORY or --xaacdec PATH")
    different = 0
    used = set()
    names = []
    for file in args.files or [str(FIXTURES / f) for f in FILES]:
        names.append(pathlib.Path(file).name)
        with tempfile.TemporaryDirectory() as tmp:
            problems, payloads, elements = compare(xaac, args.encspect, pathlib.Path(file), adts_copy(pathlib.Path(file), pathlib.Path(tmp)), used)
        print(f"{pathlib.Path(file).name}: " + ("; ".join(problems) if problems else f"{payloads} dynamic_range_info payloads and {elements} data stream elements agree"))
        different += bool(problems)
    if not args.files:
        for key in sorted(set(NOT_ANCILLARY) - used):
            print(f"NOT_ANCILLARY {key} was not needed")
            different += 1
    return different


if __name__ == "__main__":
    sys.exit(main())
