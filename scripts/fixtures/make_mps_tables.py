#!/usr/bin/env python3
"""Writes the table files of MPEG Surround 2-1-2 from libxaac (github.com/ittiam-systems/libxaac at 2fbadd5, Apache License 2.0):

- src/Encspect.Formats.Aac/UsacMpsTableData.cs, the Huffman trees of the parameter data: ixheaacd_huff_cld_nodes, ixheaacd_huff_icc_nodes, ixheaacd_huff_ipd_nodes,
  ixheaacd_huff_part0_nodes, ixheaacd_huff_lav_idx_nodes and ixheaacd_huff_reshape_nodes in decoder/ixheaacd_mps_rom.c, in the order of the structures of
  decoder/ixheaacd_mps_huff_tab.h;
- src/Encspect.Formats.Aac/Decoding/LdMpsTableData.cs, the tables of low delay MPEG Surround (LD_TABLES below);
- src/Encspect.Formats.Aac/Decoding/MpsTableData.cs, the tables of the decoder that the 2-1-2 path of libxaac's floating point code reads (DECODER_TABLES below names each, with the file
  it is in): the dequantization, the band maps, the matrices of the upmix, the hybrid filters, the decorrelators, the temporal shaping and the synthesis filter bank.

    python3 -I scripts/fixtures/make_mps_tables.py [--check] <libxaac checkout>

A tree is a list of nodes of two entries each: a positive entry is the next node, a negative one a leaf (the symbol is -(entry + 1)), as the decoder walks it one bit at a time.
A table of the decoder keeps libxaac's values as they are written there (a float as its decimal text), flattened in the order of C (the last index runs fastest).
With --check the files are compared with what the tables give and nothing is written. The tables are format data (the codebooks of ISO/IEC 23003-1 Annex A and 23003-3, the
dequantization tables and filter prototypes of ISO/IEC 23003-1 and 23003-3)."""
import re
import sys
from pathlib import Path

OUT = Path(__file__).resolve().parents[2] / "src/Encspect.Formats.Aac/UsacMpsTableData.cs"
DECODER_OUT = Path(__file__).resolve().parents[2] / "src/Encspect.Formats.Aac/Decoding/MpsTableData.cs"

# (file, C name, C# name, type, what it is). Only what the floating point code of the 2-1-2 path reads: the code of the LD and ELD variants (ixheaacd_ld_mps_*, the *_ldmps tables), of
# the MPEG Surround of HE-AAC (the fixed point ixheaacd_mps_dec_*_tables structures) and of the 64-band tables of ELD is left out.
PARSE = "decoder/ixheaacd_mps_parse.c"
ROM = "decoder/ixheaacd_mps_rom.c"
DECORR = "decoder/ixheaacd_mps_decorr.c"
DECODER_TABLES = [
    (PARSE, "ixheaacd_mps_clip_gain_table", "FixedGainDownmix", "float", "The gain of the downmix by bsFixedGainDMX."),
    (PARSE, "ixheaacd_ipd_de_quant_table_q28", "IpdDequantizationQ28", "int", "The phase difference by index, in radians with 28 fractional bits."),
    (PARSE, "ixheaacd_hybrid_band_71_to_processing_band_4_map", "ProcessingBands4", "int", "The parameter band of each of the 71 hybrid bands, for 4 parameter bands."),
    (PARSE, "ixheaacd_hybrid_band_71_to_processing_band_5_map", "ProcessingBands5", "int", "The same for 5 parameter bands."),
    (PARSE, "ixheaacd_hybrid_band_71_to_processing_band_7_map", "ProcessingBands7", "int", "The same for 7 parameter bands."),
    (PARSE, "ixheaacd_hybrid_band_71_to_processing_band_10_map", "ProcessingBands10", "int", "The same for 10 parameter bands."),
    (PARSE, "ixheaacd_hybrid_band_71_to_processing_band_14_map", "ProcessingBands14", "int", "The same for 14 parameter bands."),
    (PARSE, "ixheaacd_hybrid_band_71_to_processing_band_20_map", "ProcessingBands20", "int", "The same for 20 parameter bands."),
    (PARSE, "ixheaacd_hybrid_band_71_to_processing_band_28_map", "ProcessingBands28", "int", "The same for 28 parameter bands."),
    ("decoder/ixheaacd_mps_dec.c", "ixheaacd_tsd_mul_re", "TsdRotationReal", "float", "The real part of the phase rotation of a transient slot by its phase (bsTsdTrPhaseData)."),
    ("decoder/ixheaacd_mps_dec.c", "ixheaacd_tsd_mul_im", "TsdRotationImaginary", "float", "The imaginary part of the same."),
    (ROM, "ixheaacd_c_l_table", "LevelGain", "float", "The gain of the left channel by CLD index + 15 (the right channel's is the entry at 30 minus the index)."),
    (ROM, "ixheaacd_cos_table", "CosineTable", "float", "The cosine of the angle of the upmix by ICC index and CLD index + 15, 8 x 31."),
    (ROM, "ixheaacd_sin_table", "SineTable", "float", "The sine of the same angle, 8 x 31."),
    (ROM, "ixheaacd_atan_table_Q28", "PhaseAngleQ28", "int", "The overall phase difference in radians with 28 fractional bits by IPD, ICC and CLD index + 15 (16 x 8 x 31)."),
    (ROM, "ixheaacd_weight", "PredictionWeight", "float", "The weight of the downmix in the prediction with a residual, by IPD, ICC and CLD index + 15 (16 x 8 x 31)."),
    (ROM, "ixheaacd_re_weight", "PredictionRealWeight", "float", "The real part of the cross weight of the prediction, by the same indexes."),
    (ROM, "ixheaacd_im_weight", "PredictionImaginaryWeight", "float", "The imaginary part of the cross weight of the prediction, by the same indexes."),
    (ROM, "ixheaacd_beta", "PredictionBeta", "float", "The weight of the decorrelated signal in the prediction above the residual's bands, by the same indexes."),
    (ROM, "ixheaacd_mps_gain_set_indx", "ResidualStartBand", "int", "The hybrid band at which the bands above a number of residual bands (0 to 28) start."),
    (ROM, "ixheaacd_ia_mps_hyb_filter_coeff_8", "HybridFilter8", "float", "The prototype of the 8-band hybrid filter of the lowest QMF band (13 taps)."),
    (ROM, "ixheaacd_mps_hyb_filter_coeff_2", "HybridFilter2", "float", "The prototype of the 2-band hybrid filter of the next two QMF bands (13 taps)."),
    (ROM, "ixheaacd_sine", "HybridSine", "float", "The sine of the modulation of the 8-band hybrid filter, 8 x 8."),
    (ROM, "ixheaacd_cosine", "HybridCosine", "float", "The cosine of the same, 8 x 8."),
    (DECORR, "ixheaacd_decorr_delay", "DecorrelatorDelay", "int", "The delay in time slots of each of the four regions of the decorrelator."),
    (DECORR, "ixheaacd_qmf_split_freq_0", "DecorrelatorRegionsConfig0", "int", "The band limits of the four regions of the decorrelator for bsDecorrConfig 0."),
    (DECORR, "ixheaacd_qmf_split_freq_1", "DecorrelatorRegionsConfig1", "int", "The same for bsDecorrConfig 1."),
    (DECORR, "ixheaacd_qmf_split_freq_2", "DecorrelatorRegionsConfig2", "int", "The same for bsDecorrConfig 2."),
    (DECORR, "ixheaacd_hybrid_to_qmf_map", "HybridToQmf", "int", "The QMF band of each of the 71 hybrid bands."),
    (DECORR, "ixheaacd_lattice_coeff_0_filt_den_coeff", "DecorrelatorDenominator0", "float", "The denominator coefficients of the all-pass filter of region 0 (order 10, 11 values)."),
    (DECORR, "ixheaacd_lattice_coeff_0_filt_num_coeff", "DecorrelatorNumerator0", "float", "The numerator coefficients of the same."),
    (DECORR, "ixheaacd_lattice_coeff_1_filt_den_coeff", "DecorrelatorDenominator1", "float", "The denominator coefficients of region 1 (order 8)."),
    (DECORR, "ixheaacd_lattice_coeff_1_filt_num_coeff", "DecorrelatorNumerator1", "float", "The numerator coefficients of region 1."),
    (DECORR, "ixheaacd_lattice_coeff_2_filt_den_coeff", "DecorrelatorDenominator2", "float", "The denominator coefficients of region 2 (order 3)."),
    (DECORR, "ixheaacd_lattice_coeff_2_filt_num_coeff", "DecorrelatorNumerator2", "float", "The numerator coefficients of region 2."),
    (DECORR, "ixheaacd_lattice_coeff_3_filt_den_coeff", "DecorrelatorDenominator3", "float", "The denominator coefficients of region 3 (order 2)."),
    (DECORR, "ixheaacd_lattice_coeff_3_filt_num_coeff", "DecorrelatorNumerator3", "float", "The numerator coefficients of region 3."),
    ("decoder/ixheaacd_mps_temp_process.c", "ixheaacd_bp", "TemporalProcessingBandPass", "float", "The band pass weights of the subband domain temporal processing (STP)."),
    ("decoder/ixheaacd_mps_temp_process.c", "ixheaacd_gf", "TemporalProcessingGuardFilter", "float", "The guard filter weights of the same."),
]


LD_OUT = Path(__file__).resolve().parents[2] / "src/Encspect.Formats.Aac/Decoding/LdMpsTableData.cs"

# The tables of low delay MPEG Surround (ISO/IEC 23003-2, Annex B and 7.14.2), in the same form. The prototype is libxaac's table of 1,280 values, which holds the 640 of Table A.21
# twice; its first half is taken.
LD_TABLES = [
    (ROM, "ixheaacd_ldmps_polyphase_filter_coeff", "Prototype", "float", "The window of the low delay QMF banks (Table A.21)."),
    *[(PARSE, f"ixheaacd_hybrid_band_64_to_processing_band_{n}_map", f"ParameterBands{n}", "int", f"The parameter band of each of the 64 subbands, for {n} parameter bands.") for n in (4, 5, 7, 9, 12, 15, 23)],
    (DECORR, "ixheaacd_decorr_delay_ldmps", "DecorrelatorDelay", "int", "The delay in time slots of each of the four regions of the decorrelator (B.3.4)."),
    *[(DECORR, f"ixheaacd_qmf_split_freq_{c}_ldmps", f"DecorrelatorRegionsConfig{c}", "int", f"The band limits of the regions of the decorrelator for bsDecorrConfig {c}, each one above the band they start at (Table B.14).") for c in (0, 1, 2)],
    *[(DECORR, f"ixheaacd_lattice_coeff_{i}_filt_{kind}_ldmps", f"Decorrelator{word}{i}", "float", f"The {word.lower()} coefficients of the all-pass filter of region {i} (Tables B.15 to B.17).")
      for i in (1, 2, 3) for kind, word in (("num", "Numerator"), ("den", "Denominator"))],
]


def block(source, name):
    match = re.search(rf"{name}\s*=\s*(\{{.*?\}});\s*\n", source, flags=re.S)
    if not match:
        raise SystemExit(f"{name} not found")
    return [int(x) for x in re.findall(r"-?\d+", re.sub(r"/\*.*?\*/|//[^\n]*", "", match.group(1)))]


def take(values, count):
    head, values[:] = values[:count], values[count:]
    assert len(head) == count
    return head


def two_dimensional(values, lavs):
    return [take(values, 2 * n) for n in lavs]


def strip_comments(text):
    return re.sub(r"/\*.*?\*/|//[^\n]*", "", text, flags=re.S)


def nested(text):
    """The nested lists of a C initializer, with the entries as text."""
    tokens = re.findall(r"[{}]|[^{},\s][^{},]*", text)

    def parse(at):
        out = []
        while at < len(tokens):
            if tokens[at] == "{":
                child, at = parse(at + 1)
                out.append(child)
            elif tokens[at] == "}":
                return out, at + 1
            else:
                out.append(tokens[at].strip())
                at += 1
        return out, at

    return parse(0)[0][0]


def flat(node):
    return [x for child in node for x in (flat(child) if isinstance(child, list) else [child])]


def dims(node):
    return [len(node)] + (dims(node[0]) if node and isinstance(node[0], list) else [])


def array(source, name):
    """The (dimensions, entries) of the array NAME of a C file."""
    text = strip_comments(source)
    match = re.search(rf"\b{name}\s*(?:\[[^\]]*\]\s*)+=\s*\{{", text)
    if not match:
        raise SystemExit(f"{name} not found")
    start = match.end() - 1
    depth = 0
    for at in range(start, len(text)):
        depth += {"{": 1, "}": -1}.get(text[at], 0)
        if depth == 0:
            break
    node = nested(text[start:at + 1])
    return dims(node), flat(node)


def literal(entry, ctype):
    entry = entry.strip().strip("()").strip()
    if ctype == "int":
        return str(int(entry, 0))
    entry = re.sub(r"[fF]$", "", entry)
    if "/" in entry or "*" in entry:
        raise SystemExit(f"{entry}: an expression where a value was expected")
    entry = re.sub(r"\.($|[eE])", r".0\1", entry)
    if not re.search(r"[.eE]", entry):
        entry += ".0"
    return entry + "f"


def decoder_text(root, tables, class_name, title):
    sources = {}
    out = ["// Generated by scripts/fixtures/make_mps_tables.py from libxaac (Apache License 2.0, see THIRD-PARTY-NOTICES.md); do not edit.",
           "namespace Encspect.Formats.Aac.Decoding;", "",
           f"// {title} as libxaac's floating point code has them (its file named at each), flattened in the order of C: the last index runs fastest.",
           f"internal static class {class_name}", "{"]
    for path, cname, name, ctype, comment in tables:
        if path not in sources:
            sources[path] = (root / path).read_text()
        shape, entries = array(sources[path], cname)
        if name == "Prototype":
            assert shape == [1280] and entries[640:] == entries[:640]
            shape, entries = [640], entries[:640]
        out.append(f"    // {comment} {cname} of {path.rsplit('/', 1)[1]}, {' x '.join(map(str, shape))}.")
        out.append(f"    public static readonly {ctype}[] {name} =")
        out.append("    [")
        values = [literal(e, ctype) for e in entries]
        for i in range(0, len(values), 8):
            out.append("        " + ", ".join(values[i:i + 8]) + ",")
        out.append("    ];")
        out.append("")
    out[-1:] = ["}", ""]
    return "\n".join(out)


def main():
    check = "--check" in sys.argv
    root = Path([a for a in sys.argv[1:] if not a.startswith("--")][0])
    source = (root / "decoder/ixheaacd_mps_rom.c").read_text()
    cld = block(source, "ixheaacd_huff_cld_nodes")
    icc = block(source, "ixheaacd_huff_icc_nodes")
    ipd = block(source, "ixheaacd_huff_ipd_nodes")
    part0 = block(source, "ixheaacd_huff_part0_nodes")
    lav = block(source, "ixheaacd_huff_lav_idx_nodes")
    reshape = block(source, "ixheaacd_huff_reshape_nodes")
    out = ["// Generated by scripts/fixtures/make_mps_tables.py from libxaac (Apache License 2.0, see THIRD-PARTY-NOTICES.md); do not edit.",
           "namespace Encspect.Formats.Aac;", "",
           "// The Huffman trees of the parameter data of MPEG Surround 2-1-2 (ISO/IEC 23003-3, with the codebooks of ISO/IEC 23003-1): per node the entry after a 0 bit and after a 1 bit, a",
           "// positive entry being the next node and a negative one the leaf -(entry + 1).",
           "internal static class UsacMpsTableData", "{"]

    def array(name, values, comment):
        out.append(f"    // {comment}")
        out.append(f"    public static readonly short[] {name} = [{', '.join(map(str, values))}];")
        out.append("")

    def arrays(name, rows, comment):
        out.append(f"    // {comment}")
        out.append(f"    public static readonly short[][] {name} =")
        out.append("    [")
        for row in rows:
            out.append(f"        [{', '.join(map(str, row))}],")
        out.append("    ];")
        out.append("")

    cld_1d = [take(cld, 60) for _ in range(3)]
    cld_2d = [two_dimensional(cld, (15, 35, 63, 99)) for _ in range(6)]
    assert not cld
    icc_1d = [take(icc, 14) for _ in range(3)]
    icc_2d = [two_dimensional(icc, (3, 15, 35, 63)) for _ in range(6)]
    assert not icc
    ipd_0 = take(ipd, 14)
    ipd_1d = [take(ipd, 14) for _ in range(3)]
    ipd_2d = [two_dimensional(ipd, (3, 15, 35, 63)) for _ in range(6)]
    assert not ipd
    arrays("CldOneDimensional", cld_1d, "CLD, one dimension: by the coding (0 for frequency differences, 1 for time differences, 2 for the pilot).")
    arrays("CldTwoDimensional", [row for sets in cld_2d for row in sets], "CLD, two dimensions: by coding * 2 + pair (0 frequency pair, 1 time pair), then by LAV 3, 5, 7 and 9, flattened as a list per LAV.")
    arrays("IccOneDimensional", icc_1d, "ICC, one dimension.")
    arrays("IccTwoDimensional", [row for sets in icc_2d for row in sets], "ICC, two dimensions, LAV 1, 3, 5 and 7.")
    array("IpdFirstBand", ipd_0, "The first band of IPD data coded across frequency.")
    arrays("IpdOneDimensional", ipd_1d, "IPD, one dimension.")
    arrays("IpdTwoDimensional", [row for sets in ipd_2d for row in sets], "IPD, two dimensions, LAV 1, 3, 5 and 7.")
    array("CldFirstBand", take(part0, 60), "The first band of CLD data coded across frequency.")
    array("IccFirstBand", take(part0, 14), "The first band of ICC data coded across frequency.")
    array("LargestAbsoluteValue", lav, "The tree of the LAV index of two-dimensional data (3 nodes).")
    array("EnvelopeShape", reshape, "The tree of the run-length coded temporal envelope shape (bs_env_shape_data).")
    out[-1:] = ["}", ""]
    text = "\n".join(out)
    decoder = decoder_text(root, DECODER_TABLES, "MpsTableData", "The tables of MPEG Surround 2-1-2 (ISO/IEC 23003-3 and 23003-1)")
    low_delay = decoder_text(root, LD_TABLES, "LdMpsTableData", "The tables of low delay MPEG Surround (ISO/IEC 23003-2)")
    for target, content in ((OUT, text), (DECODER_OUT, decoder), (LD_OUT, low_delay)):
        if check:
            if target.read_text() != content:
                raise SystemExit(f"{target} differs from what libxaac's tables give")
            print(f"{target.name} matches")
        else:
            target.write_text(content)
            print(f"wrote {target} ({len(content)} bytes)")


main()
