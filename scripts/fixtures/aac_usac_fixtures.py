"""Hand-built USAC fixtures (docs/design/usac.md, "Hand-built, committed"): MP4 files of Extended HE-AAC whose access units break the syntax of a tool in the way each
aac.usac-* finding names, so that every code the walk raises has a committed input. The units are bits written here: a unit's header and the damaged field are exact,
and where a tool's values would have to be arithmetic-coded (a spectrum that escapes beyond the largest value, SBR and MPEG Surround data), the bytes after the header
come from a seeded generator whose seed `python3 aac_usac_fixtures.py --search <case>` finds (it runs the CLI named by ENCSPECT_CLI on candidates until the case's finding
appears); the seeds found are the SEEDS table, so the files regenerate byte for byte. make_mp4_fixtures.py writes them with the others.

    ENCSPECT_CLI=src/Encspect.Cli/bin/Release/net11.0/encspect python3 scripts/fixtures/aac_usac_fixtures.py --search <case> [first seed] [last seed]
"""

import json
import os
import struct
import random
import subprocess
import sys
import tempfile
from pathlib import Path

from aac_block_fixtures import mp4_only, stream
from aac_model import Writer, sbr_bands, sbr_envelope, sbr_grid, sbr_noise
from alac_model import find
from mp4_boxes import Bits, Track, csgp, fullbox, movie, rate_index, sgpd_prol, sgpd_roll, sync_table, u32

RATE = 44100
ASC_PATH = "MP4/moov/trak/mdia/minf/stbl/stsd/mp4a/esds/ES_Descriptor/DecoderConfigDescriptor/DecoderSpecificInfo/AudioSpecificConfig"
CHECK = {"ffprobe": False, "mp4box": True, "mp4box_samples": True, "faad": None,
         "skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
                  "faad": "faad2 2.11 does not read USAC configurations (it fails to open the file)."}}

# Seeds found by --search: the case and the seed of the generator that fills the bytes after its header.
SEEDS = {"usac-spectral-value-invalid": 2, "usac-fac-invalid": 0, "usac-sbr-data-invalid": 3, "usac-mps-data-invalid": 1}


# Mps212Config with residual coding (stereoConfigIndex 2): bsFreqRes 2, bsFixedGainDMX 0, bsTempShapeConfig 2, bsDecorrConfig 0, bsHighRateMode 1, bsPhaseCoding 0,
# bsOttBandsPhasePresent 1 with bsOttBandsPhase 7, bsResidualBands 5, bsPseudoLr 1, bsEnvQuantMode 0.
MPS212 = [(2, 3), (0, 3), (2, 2), (0, 2), (1, 1), (0, 1), (1, 1), (7, 5), (5, 5), (1, 1), (0, 1)]


def escaped(bits, value, first, second, third):
    """escapedValue (ISO/IEC 23003-3 5.2, Table 15)."""
    if value < (1 << first) - 1:
        bits.put(value, first)
        return
    bits.put((1 << first) - 1, first)
    value -= (1 << first) - 1
    if value < (1 << second) - 1:
        bits.put(value, second)
        return
    bits.put((1 << second) - 1, second)
    bits.put(value - ((1 << second) - 1), third)


def config(elements, ccfl=1, channels=1, rate=RATE, asc=True):
    """A UsacConfig of 44.1 kHz in an AudioSpecificConfig. coreSbrFrameLengthIndex 1 is 1,024 lines without SBR, 3 is 2:1 SBR. An element is ("SCE", noise filling),
    ("CPE", noise filling), ("EXT", type) or ("SBR-SCE" / "SBR-CPE", noise filling) with the default header of start 5, stop 9."""
    bits = Bits()
    if asc:
        bits.put(31, 5).put(42 - 32, 6).put(rate_index(rate), 4).put(channels if channels < 8 else 0, 4)
    bits.put(rate_index(rate), 5).put(ccfl, 3).put(channels, 5)
    escaped(bits, len(elements) - 1, 4, 8, 16)
    for kind, option in elements:
        sbr = kind.startswith("SBR-")
        kind = kind.removeprefix("SBR-")
        if kind in ("SCE", "CPE", "LFE"):
            bits.put({"SCE": 0, "CPE": 1, "LFE": 2}[kind], 2)
            if kind != "LFE":
                stereo = option.get("stereo", 0) if isinstance(option, dict) else 0
                bits.put(1 if (isinstance(option, dict) and option.get("tw")) else 0, 1).put(1 if (option.get("nf") if isinstance(option, dict) else option) else 0, 1)
                if ccfl in (2, 3, 4):
                    pvc = 1 if isinstance(option, dict) and option.get("pvc") else 0
                    bits.put(0, 1).put(0, 1).put(pvc, 1).put(5, 4).put(9, 4).put(0, 1).put(0, 1)
                if kind == "CPE" and ccfl in (2, 3, 4):
                    bits.put(stereo, 2)
                    if stereo:
                        for value, width in MPS212:
                            bits.put(value, width)
            else:
                bits.put(0, 1)
        else:
            bits.put(3, 2)
            kind_, default, fragmented = (option["type"], option.get("default"), option.get("fragmented")) if isinstance(option, dict) else (option, None, False)
            escaped(bits, kind_, 4, 8, 16)
            escaped(bits, 0, 4, 8, 16)
            bits.put(1 if default else 0, 1)
            if default:
                escaped(bits, default - 1, 8, 16, 0)
            bits.put(1 if fragmented else 0, 1)
    bits.put(0, 1)
    return bits.align().bytes()


def unit(spec, length=None):
    """Bytes from (value, width) pairs, zero-padded to length."""
    bits = Bits()
    for value, width in spec:
        bits.put(value, width)
    data = bits.align().bytes()
    return data + bytes(max(0, (length or 0) - len(data)))


SILENT_SCE = 16
LATE_ZEROS = 11
TW_ZEROS = 13
SIX_ZEROS = 112
PLAIN_ZEROS = 20
FILL_ZEROS = 20


def preroll_unit(inner_config, units, zeros=None):
    """An access unit whose first element is an audio pre-roll extension element (Table 71): the configuration, crossfade off, the units as (stated length or None, bytes),
    then a mono channel element of silence."""
    payload = Bits()
    escaped(payload, len(inner_config), 4, 4, 8)
    for byte in inner_config:
        payload.put(byte, 8)
    payload.put(0, 1).put(0, 1)
    escaped(payload, len(units), 2, 4, 0)
    for stated, data in units:
        escaped(payload, len(data) if stated is None else stated, 16, 16, 0)
        for byte in data:
            payload.put(byte, 8)
    body = payload.align().bytes()
    bits = Bits()
    bits.put(1, 1).put(1, 1).put(0, 1).put(len(body), 8)
    for byte in body:
        bits.put(byte, 8)
    bits.put(0, SILENT_SCE if zeros is None else zeros)
    return bits.align().bytes()


def bits_unit(spec, zeros):
    """Bytes of (value, width) pairs followed by zeros zero bits."""
    bits = Bits()
    for value, width in spec:
        bits.put(value, width)
    bits.put(0, zeros)
    return bits.align().bytes()


def noise(seed, length, prefix=b"", ones=0.5):
    rng = random.Random(seed)
    return prefix + bytes(sum((1 << b) for b in range(8) if rng.random() < ones) for _ in range(length))


def sbr_mono_unit(number, independent, pvc, coded_along_time):
    """A mono access unit of silence with 2:1 SBR: the core codes no spectral line, and the SBR data holds one envelope and noise floor and a sinusoid in every band, so
    that the output is loud or quiet as the envelope values say. A PVC frame (bs_pvc_mode 1) codes no envelope. Every unit states the SBR header, so that it can be read after a gap. number is the unit's global_gain, which
    scales no line here and tells the units apart."""
    counts = sbr_bands({"start": 5, "stop": 9, "xover": 0}, RATE)
    high, _, noise_count = counts
    w = Writer()
    w.put(independent, 1)
    w.put(0, 1).put(0, 1).put(number, 8).put(0, 2).put(0, 1).put(0, 6)  # core_mode, tns_data_present, global_gain, ics_info with max_sfb 0
    if not independent:
        w.put(1, 1)                                  # arith_reset_flag
    w.put(0, 1)                                      # fac_data_present
    if not independent:
        w.put(1, 1).put(1, 1)                        # sbrInfoPresent, sbrHeaderPresent
    w.put(0, 1).put(0, 4).put(0, 1).put(1 if pvc else 0, 2)  # bs_amp_res, bs_xover_band, bs_pre_flat, bs_pvc_mode
    w.put(1, 1)                                      # useDfltHeader
    if pvc:
        w.put(0, 4).put(0, 1)                        # bs_noise_position, bs_var_len_flag
        if not independent:
            w.put(0, 1)                              # bs_df_noise
        w.put(0, 2 * noise_count)                    # bs_invf_mode
        w.put(0, 3).put(0, 1)                        # divMode, nsMode
        if not independent:
            w.put(0, 1)                              # reuse_pvcID
        w.put(20, 7)                                 # pvcID
        sbr_noise(w, counts, 6, False)
    else:
        sbr_grid(w)
        if not independent:
            w.put(coded_along_time, 1).put(0, 1)     # bs_df_env, bs_df_noise
        w.put(0, 2 * noise_count)                    # bs_invf_mode
        sbr_envelope(w, counts, 30, False, time=coded_along_time)
        sbr_noise(w, counts, 6, False)
    w.put(1, 1).put((1 << high) - 1, high)           # bs_add_harmonic_flag, bs_add_harmonic
    if pvc:
        w.put(0, 1)                                  # bs_sinusoidal_position_flag
    return w.align().bytes()


def pvc_switch_units():
    """An independent unit, envelopes coded along time, twelve PVC frames, envelopes coded along time again, which add to the values from before the PVC frames, then an
    independent unit and more along time."""
    independent, along_time, predicted = (True, False, False), (False, False, True), (False, True, False)
    kinds = [independent] + [along_time] * 11 + [predicted] * 12 + [along_time] * 12 + [independent] + [along_time] * 11
    return [sbr_mono_unit(number, *kind) for number, kind in enumerate(kinds)]


def fixture(name, description, cfg, units, finding, channels=1, frame=1024, fields=None, lost=0):
    """The MP4 fixture of units under cfg and its manifest; finding is the (code, text of its message) the walk reports, or a list of them."""
    findings = [finding] if isinstance(finding, tuple) else list(finding)
    return mp4_only(name, description, cfg, RATE, channels, units, [frame] * len(units),
                    [stream("Extended HE-AAC (USAC)", RATE, channels, {1: "Mono", 2: "Stereo", 6: "5.1"}[channels], len(units) * frame, vbr=True, lost_samples=lost * frame)],
                    fields or {}, [list(f) for f in findings], CHECK, extra=sync_table(units))


def filled(head, zeros, seed, length, ones=0.5):
    """Units of head (value, width) pairs, zeros zero bits and then bits from the generator of seed, length bytes in all."""
    bits = Bits()
    for value, width in head:
        bits.put(value, width)
    bits.put(0, zeros)
    rng = random.Random(seed)
    total = length * 8 - sum(w for _, w in head) - zeros
    for _ in range(total):
        bits.put(1 if rng.random() < ones else 0, 1)
    return bits.align().bytes()


def seeded(name, seed):
    """The three units of a seeded case: (config, head, zeros, length, ones) with the seed's bits after the head, each unit from the next seed."""
    config_, head, zeros, length, ones, channels = SEEDED[name]
    return config_, [filled(head, zeros, seed, length, ones)] * 3, channels


# name: (config, head bits, zero bits after them, unit length in bytes, share of ones, channels). Mono: indep, core_mode, global_gain, ics_info with max_sfb 20 (spectral values),
# or LPD with acelp_core_mode 0, lpd_mode 0 and the facs; SBR: the default header bit set at bit 27 (mono) or 47 (pair with MPEG Surround).
SEEDED = {
    "usac-spectral-value-invalid": (config([("SCE", False)]), [(1, 1), (0, 1), (60, 8), (0, 2), (0, 1), (12, 6)], 0, 60, 0.15, 1),
    "usac-fac-invalid": (config([("SCE", False)]), [(1, 1), (1, 1), (0, 3), (0, 5), (0, 1), (1, 1), (1, 1), ((1 << 70) - 1, 70)], 0, 40, 0.5, 1),
    "usac-sbr-data-invalid": (config([("SBR-SCE", False)], ccfl=3), [(1, 1), (0, 26), (1, 1)], 0, 40, 0.5, 1),
    "usac-mps-data-invalid": (config([("CPE", {"nf": False, "stereo": 2})], ccfl=3, channels=2), [(1, 1), (0, 46), (1, 1)], 0, 40, 0.5, 2),
}

SEED_DESCRIPTIONS = {
    "usac-spectral-value-invalid": ("Extended HE-AAC whose arithmetic-coded spectrum escapes beyond the largest value decoders take.", "codes a spectral value beyond what decoders take", 1024),
    "usac-fac-invalid": ("Extended HE-AAC whose linear prediction frame's forward aliasing cancellation data codes a quantizer beyond what the syntax allows.", "has a forward aliasing cancellation quantizer beyond what the syntax allows", 1024),
    "usac-sbr-data-invalid": ("Extended HE-AAC whose eSBR data states what the standard does not allow.", "holds SBR data with", 2048),
    "usac-mps-data-invalid": ("Extended HE-AAC whose MPEG Surround 2-1-2 data states what the standard does not allow.", "holds MPEG Surround data with", 2048),
}


def cases():
    """Case name: (description, config, units, findings, channels, frame)."""
    out = {}
    mono = config([("SCE", False)])
    out["usac-sbr-pvc-switch"] = ("Extended HE-AAC whose eSBR switches from envelopes coded along time to predictive vector coding and back.", config([("SBR-SCE", {"pvc": True})], ccfl=3), pvc_switch_units(), [], 1, 2048)
    out["usac-max-sfb-invalid"] = ("Extended HE-AAC whose first window states max_sfb 63, more scalefactor bands than a long window of 1,024 lines at 44.1 kHz has.", mono,
                                   [unit([(1, 1), (0, 1), (0, 8), (0, 2), (0, 1), (63, 6)], 12)] * 3,
                                   ("aac.usac-max-sfb-invalid", "has more scalefactor bands than its window has"), 1, 1024)
    out["usac-lpd-mode-reserved"] = ("Extended HE-AAC whose linear prediction domain frame states lpd_mode 31, which the standard reserves.", mono,
                                     [unit([(1, 1), (1, 1), (0, 3), (31, 5)], 12)] * 3,
                                     ("aac.usac-lpd-mode-reserved", "has a reserved lpd_mode"), 1, 1024)
    ext_first = config([("EXT", 0), ("SCE", False)])
    out["usac-extension-past-end"] = ("Extended HE-AAC whose fill extension element states a payload of 200 bytes in an access unit of 12.", ext_first,
                                      [unit([(1, 1), (1, 1), (0, 1), (200, 8)], 12)] * 3,
                                      ("aac.usac-extension-past-end", "holds a payload longer than the bytes left in its access unit"), 1, 1024)
    # An audio pre-roll element first, then a mono channel element, whose silent unit is a few zero bits.
    pre = config([("EXT", 3), ("SCE", False)])
    inner = config([("EXT", 3), ("SCE", False)], asc=False)
    silent = bytes([0x80]) + bytes(8)
    out["usac-preroll-config-differs"] = ("Extended HE-AAC whose audio pre-roll element carries a UsacConfig of other settings than the stream's (noise filling): "
                                          "the first unit rebuilds the decoder with it, as libxaac does, and the units after it are read with noise filling too.", pre,
                                          [preroll_unit(config([("EXT", 3), ("SCE", True)], asc=False), [], zeros=24) for _ in range(3)],
                                          ("aac.usac-preroll-config-differs", "whose UsacConfig differs from the one the stream is read with"), 1, 1024)
    out["usac-preroll-config-invalid"] = ("Extended HE-AAC whose audio pre-roll element carries a configuration that is no UsacConfig.", pre,
                                          [preroll_unit(b"\xff\xff", []) for _ in range(3)],
                                          ("aac.usac-preroll-config-invalid", "whose UsacConfig cannot be read"), 1, 1024)
    out["usac-preroll-invalid"] = ("Extended HE-AAC whose audio pre-roll element states a pre-roll access unit of 100 bytes in a payload of a few.", pre,
                                   [preroll_unit(inner, [(100, silent)]) for _ in range(3)],
                                   ("aac.usac-preroll-invalid", "has a pre-roll access unit longer than its payload"), 1, 1024)
    out["usac-preroll-unit-invalid"] = ("Extended HE-AAC whose audio pre-roll element holds an access unit that ends before its channel element does.", pre,
                                        [preroll_unit(inner, [(None, bytes([0x80]))]) for _ in range(3)],
                                        ("aac.usac-preroll-unit-invalid", "whose access unit breaks the syntax"), 1, 1024)
    out["usac-preroll-dependent"] = ("Extended HE-AAC whose audio pre-roll element starts with an access unit that is not independent (usacIndependencyFlag 0), where ISO/IEC 23003-3 7.18.2 asks for 1.", pre,
                                     [preroll_unit(inner, [(None, bytes(9)), (None, silent)]) for _ in range(3)],
                                     ("aac.usac-preroll-dependent", "whose first access unit is not independent"), 1, 1024)
    tw = config([("SCE", {"tw": True})])
    out["usac-time-warped-mdct"] = ("Extended HE-AAC with time-warped MDCT: the time warping data of a channel stream is read, not applied.", tw,
                                    [bits_unit([(1, 1), (0, 1), (0, 8), (0, 9), (1, 1), (0x2A5A5A5A5A5A, 48)], TW_ZEROS)] * 3, [], 1, 1024)
    out["usac-starts-dependent"] = ("Extended HE-AAC whose first access unit is dependent, as in a file cut from a longer stream: the arithmetic coder's context is missing.", mono,
                                    [bits_unit([(0, 1)], 22), bits_unit([(1, 1)], 22), bits_unit([(0, 1)], 22)],
                                    ("aac.usac-dependent-without-context", "is not independent but follows no unit"), 1, 1024)
    out["usac-lpd-unit"] = ("Extended HE-AAC of frequency domain units with one unit of the linear prediction domain core between them (core_mode 1, acelp_core_mode 0, lpd_mode 0, all values zero): "
                            "valid, and not decoded by the frequency domain decoder, which withholds its samples.", mono,
                            [bits_unit([(1, 1), (0, 1)], PLAIN_ZEROS), bits_unit([(1, 1), (1, 1)], 695), bits_unit([(1, 1), (0, 1)], PLAIN_ZEROS)], [], 1, 1024)
    out["usac-lpd-tcx"] = ("Extended HE-AAC of three units of the linear prediction domain core, each one TCX frame of 1,024 lines (core_mode 1, acelp_core_mode 0, lpd_mode 25, then the pseudo-random bits of seed 12 as the seeded cases have them, "
                           "which the walk reads to the last byte).", mono,
                           [filled([(1, 1), (1, 1), (0, 3), (25, 5)], 0, 12, 12, 0.1)] * 3, [], 1, 1024)
    out["usac-three-channel-elements"] = ("Extended HE-AAC of 5.1: a single channel element, two channel pair elements and a low frequency element, each in the order of the configuration.",
                                          config([("SCE", False), ("CPE", False), ("CPE", False), ("LFE", False)], channels=6),
                                          [bits_unit([(1, 1)], SIX_ZEROS)] * 3, [], 6, 1024)
    out["usac-preroll-mid-stream"] = ("Extended HE-AAC whose first and last access units carry an audio pre-roll element with the stream's own configuration and one access unit, "
                                      "and whose middle unit carries none.", pre,
                                      [preroll_unit(inner, [(None, silent)]), bits_unit([(1, 1), (0, 1)], PLAIN_ZEROS), preroll_unit(inner, [(None, silent)])], [], 1, 1024)
    nf = config([("EXT", 3), ("SCE", True)], asc=False)
    wide = config([("CPE", False)] * 33, channels=2, asc=False)
    out["usac-preroll-config-unreadable"] = ("Extended HE-AAC whose audio pre-roll element carries a UsacConfig of 33 channel pair elements, which the walk reads and cannot walk (66 channel streams): libxaac rebuilds the decoder "
                                             "with it, so the unit and those after it are not read.", pre, [preroll_unit(wide, []) for _ in range(3)],
                                             [("aac.usac-units-not-read", "whose UsacConfig the walk cannot read"), ("aac.usac-preroll-config-differs", "whose UsacConfig differs from the one the stream is read with")], 1, 1024)
    out["usac-preroll-config-changes"] = ("Extended HE-AAC whose third access unit carries an audio pre-roll element with a UsacConfig of other settings (noise filling) than the first's: the decoder is rebuilt "
                                          "with it there, and the unit and those after it are read with noise filling.", pre,
                                          [preroll_unit(inner, []), bits_unit([(1, 1), (0, 1)], PLAIN_ZEROS), preroll_unit(nf, [], zeros=24), bits_unit([(1, 1), (0, 1)], PLAIN_ZEROS + 8)],
                                          ("aac.usac-preroll-config-differs", "whose UsacConfig differs from the one the stream is read with"), 1, 1024)
    out["usac-sbr-envelope-borders"] = ("Extended HE-AAC whose eSBR frame is of class VARVAR with a lead border of 3 and three relative borders after it of 8 slots each: its envelopes start at 3, 11, 19 and 27 and end at 16, "
                                        "borders that do not rise.", config([("SBR-SCE", False)], ccfl=3),
                                        [bits_unit([(1, 1), (0, 26), (1, 1), (3, 2), (3, 2), (0, 2), (3, 2), (0, 2), (0x3F, 6), (0, 3), (0, 4)], 40)] * 3,
                                        ("aac.usac-sbr-data-invalid", "envelope borders that do not rise"), 1, 2048)
    late = config([("SCE", False), ("EXT", 3)])
    out["usac-preroll-position"] = ("Extended HE-AAC whose audio pre-roll extension element comes after the channel element, where libxaac reads one only as the first element of the unit.", late,
                                    [bits_unit([(1, 1), (0, LATE_ZEROS), (1, 1), (0, 1), (1, 8), (0, 8)], 0) for _ in range(3)], ("aac.usac-preroll-position", "is not the first element of the unit"), 1, 1024)
    fill = config([("EXT", {"type": 0, "default": 3, "fragmented": True}), ("EXT", 0), ("SCE", False)])
    out["usac-extension-lengths"] = ("Extended HE-AAC with two fill extension elements: the first of a default length of 3 bytes with payload fragmentation (a whole payload), the second of "
                                     "an escaped length of 300 bytes, and in the last two units of 253 and 254 bytes, whose escape adds 0 and 1 to 255 and takes 2 off (ISO/IEC 23003-3 Table 31).", fill,
                                     [bits_unit([(1, 1), (1, 1), (1, 1), (3, 2), (0, 24), (1, 1), (0, 1), (255, 8), (47, 16), (0, 2400)], FILL_ZEROS),
                                      bits_unit([(1, 1), (0, 1), (0, 1)], FILL_ZEROS),
                                      bits_unit([(1, 1), (1, 1), (1, 1), (3, 2), (0, 24), (1, 1), (0, 1), (255, 8), (0, 16), (0, 253 * 8)], FILL_ZEROS),
                                      bits_unit([(1, 1), (1, 1), (1, 1), (3, 2), (0, 24), (1, 1), (0, 1), (255, 8), (1, 16), (0, 254 * 8)], FILL_ZEROS)] * 2, [], 1, 1024)
    out["usac-units-not-read"] = ("Extended HE-AAC whose UsacConfig lists 33 channel pair elements, 66 channel streams, more than the walk reads (64).",
                                  config([("CPE", False)] * 33, channels=2), [bytes([0x80]) + bytes(40)] * 3,
                                  ("aac.usac-units-not-read", "read only up to their usacIndependencyFlag"), 2, 1024)
    return out


def gap_fixtures():
    """Silent mono units of which one lies outside the file (its chunk offset points beyond the end), so that the unit after it follows a gap (decision 2 of the design): a dependent one
    cannot be read, an independent one can, and a dependent one whose first spectrum resets the arithmetic coder's context can too."""
    from make_mp4_fixtures import aac_entry, boxes_of, unit_list
    cfg = config([("SCE", False)])
    independent = bytes([0x80, 0, 0])
    dependent = bytes(3)
    # indep, dep, (outside), X, dep: arith_reset_flag is the first bit after the 9 bits of ics_info, the 8 of global_gain, the core mode and the flag of tns_data_present.
    reset = bits_unit([(0, 1), (0, 1), (0, 8), (0, 9), (0, 1), (1, 1)], 3)
    out = []
    for name, description, after, findings, lost in [
        ("usac-gap-before-dependent", "Extended HE-AAC whose third access unit lies outside the file, so that the dependent unit after it follows a gap and has no arithmetic coder context to be read with.", dependent,
         [("mp4.sample-outside-file", "lies outside the file"), ("aac.usac-dependent-without-context", "is not independent but follows no unit")], 2),
        ("usac-gap-before-independent", "Extended HE-AAC whose third access unit lies outside the file, followed by an independent unit, which needs nothing before it.", independent,
         [("mp4.sample-outside-file", "lies outside the file")], 0),
        ("usac-gap-before-resetting-dependent", "Extended HE-AAC whose third access unit lies outside the file, followed by a dependent unit whose spectrum states arith_reset_flag: it is read.", reset,
         [("mp4.sample-outside-file", "lies outside the file")], 0),
    ]:
        units = [independent, dependent, dependent, after, dependent]
        track = Track(1, units, RATE, 1, aac_entry(cfg, RATE, 1), durations=[1024] * len(units), chunk=1, extra=sync_table(units))
        data, records, offsets = movie([track])
        stco = next(o for p, o, s in records if p.endswith("stco"))
        data = data[:stco + 16 + 4 * 2] + u32(len(data) + 1000) + data[stco + 16 + 4 * 2 + 4:]
        rows = unit_list(offsets[0], units, 1)
        rows = rows[:2] + rows[3:]
        out.append(("mp4", name, data, {
            "description": description, "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)),
            "streams": [stream("Extended HE-AAC (USAC)", RATE, 1, "Mono", len(rows) * 1024, vbr=True, lost_samples=lost * 1024)],
            "units": rows, "fields": {}, "findings": [list(f) for f in findings],
            "crosscheck": {"ffprobe": False, "mp4box": False, "faad": None, "skip": {"all": "a damaged file, which tools read in their own ways"}}}))
    return out


def roll_fixtures():
    """Units of which the first and the third are independent and carry pre-roll access units, and the others are dependent, with the audio pre-roll group of the sample table (ISO/IEC 14496-12
    10.1: sgpd and sbgp of type prol, one description of the roll distance 1, as ISO/IEC 23003-3's conformance streams have it for their independent units): the group holds the independent
    units, a dependent one too, or only one of two independent ones."""
    inner = config([("EXT", 3), ("SCE", False)], asc=False)
    silent = bytes([0x80]) + bytes(8)
    units = [preroll_unit(inner, [(None, silent)]), bits_unit([(0, 1), (0, 1)], PLAIN_ZEROS), preroll_unit(inner, [(None, silent), (None, silent)]), bits_unit([(0, 1), (0, 1)], PLAIN_ZEROS)]
    cfg = config([("EXT", 3), ("SCE", False)])
    out = []
    for name, description, runs, findings in [
        ("usac-prol-group", "Extended HE-AAC whose audio pre-roll group (roll distance 1) holds the first and third access units, which are the independent ones.", [(1, 1), (1, 0), (1, 1), (1, 0)], []),
        ("usac-prol-group-differs", "Extended HE-AAC whose audio pre-roll group holds the second access unit, which is dependent, as well as the independent ones.", [(1, 1), (1, 1), (1, 1), (1, 0)],
         [("aac.usac-preroll-group-differs", "is dependent (usacIndependencyFlag 0) and its sample is in the audio pre-roll group of roll distance 1")]),
        ("usac-prol-group-partial", "Extended HE-AAC whose audio pre-roll group holds only the first of its two independent access units (both carry pre-roll units; the conformance streams leave out such units): no finding.", [(1, 1), (1, 0), (1, 0), (1, 0)], []),
    ]:
        sgpd = sgpd_roll(1, b"prol")
        sbgp = fullbox("sbgp", 0, 0, b"prol" + u32(len(runs)) + b"".join(u32(c) + u32(i) for c, i in runs))
        out.append(("mp4",) + mp4_only(name, description, cfg, RATE, 1, units, [1024] * len(units),
                                       [stream("Extended HE-AAC (USAC)", RATE, 1, "Mono", len(units) * 1024, vbr=True)], {}, [list(f) for f in findings], CHECK, extra=[*sync_table(units), sgpd, sbgp]))
    differs = ("aac.usac-preroll-group-differs", "access units are dependent (usacIndependencyFlag 0) and their samples are in the audio pre-roll group")
    for name, description, extra, findings in [
        ("usac-prol-default-group", "Extended HE-AAC whose audio pre-roll group is the default one of every sample (sgpd version 2, no sample-to-group box): the two dependent access units are in it.",
         [sgpd_prol([1], default=1)], [differs]),
        ("usac-prol-default-group-runs", "Extended HE-AAC whose sbgp box puts its first two access units in no group and the other two in no run, so that they are in the default pre-roll group: "
         "the fourth one is dependent.", [sgpd_prol([1], default=1), fullbox("sbgp", 0, 0, b"prol" + u32(1) + u32(2) + u32(0))],
         [("aac.usac-preroll-group-differs", "is dependent (usacIndependencyFlag 0) and its sample is in the audio pre-roll group")]),
        ("usac-prol-csgp", "Extended HE-AAC whose csgp box (fields of 4 bits) repeats a pattern of two indices, so that the audio pre-roll group holds its first and third access units: no finding.",
         [sgpd_roll(1, b"prol"), csgp([(4, [1, 0])])], []),
        ("usac-prol-csgp-differs", "Extended HE-AAC whose csgp box (fields of 8 and 16 bits) has two patterns, which put the first three access units in the audio pre-roll group: the second is dependent.",
         [sgpd_roll(1, b"prol"), csgp([(2, [1, 1]), (2, [1, 0])], length_bits=8, count_bits=16, index_bits=8)],
         [("aac.usac-preroll-group-differs", "is dependent (usacIndependencyFlag 0) and its sample is in the audio pre-roll group")]),
        ("usac-prol-csgp-invalid", "Extended HE-AAC whose csgp box states a pattern of two indices for one sample.", [sgpd_roll(1, b"prol"), csgp([(1, [1, 0])])],
         [("mp4.csgp-invalid", "fewer samples than its pattern")]),
        ("usac-prol-csgp-unread", "Extended HE-AAC whose audio pre-roll group is the default one of every sample, with a csgp box of version 1, which is not read: the samples' groups are unknown, "
         "so no access unit is compared with them.", [sgpd_prol([1], default=1), csgp([(4, [0])], version=1)], [("mp4.csgp-invalid", "has version 1")]),
        ("usac-prol-csgp-cut", "Extended HE-AAC whose audio pre-roll group is the default one of every sample, with a csgp box that declares four patterns and holds one: the samples' groups are "
         "unknown, so no access unit is compared with them.", [sgpd_prol([1], default=1), fullbox("csgp", 0, 0, b"prol" + u32(4) + bytes([0x14, 0x00]))], [("mp4.box-fields-truncated", "csgp")]),
    ]:
        check = {**CHECK, "mp4box": False, "mp4box_samples": False, "skip": {**CHECK.get("skip", {}), "mp4box": "MP4Box (GPAC 2.2.1) does not read a file with a box cut short."}} if name == "usac-prol-csgp-cut" else CHECK
        out.append(("mp4",) + mp4_only(name, description, cfg, RATE, 1, units, [1024] * len(units),
                                       [stream("Extended HE-AAC (USAC)", RATE, 1, "Mono", len(units) * 1024, vbr=True)], {}, [list(f) for f in findings], check,
                                       extra=[fullbox("stss", 0, 0, u32(2) + u32(1) + u32(3)), *extra]))
    return out


def sync_fixtures():
    """Silent mono units, every third an independent one, with an stss box (ISO/IEC 14496-12 8.6.2): one that lists the independent units only, and one that also lists a dependent unit."""
    cfg = config([("SCE", False)])
    units = [bytes([0x80, 0, 0]) if i % 3 == 0 else bytes(3) for i in range(7)]
    out = []
    for name, description, listed, finding in [
        ("usac-sync-samples", "Extended HE-AAC whose stss box lists exactly the access units that start with usacIndependencyFlag 1.", [1, 4, 7], []),
        ("usac-sync-samples-unordered", "Extended HE-AAC whose stss box lists the sync samples out of order (4, 1, 7): they are still the independent units.", [4, 1, 7],
         [("mp4.sync-samples-unordered", "sample numbers that do not increase")]),
        ("usac-sync-sample-dependent", "Extended HE-AAC whose stss box lists a sample 5 as a sync sample, an access unit that starts with usacIndependencyFlag 0.", [1, 4, 5, 7],
         [("aac.usac-sync-sample-dependent", "is marked as a sync sample by the container but its usacIndependencyFlag is 0")]),
    ]:
        stss = fullbox("stss", 0, 0, u32(len(listed)) + b"".join(u32(n) for n in listed))
        out.append(("mp4",) + mp4_only(name, description, cfg, RATE, 1, units, [1024] * len(units),
                                       [stream("Extended HE-AAC (USAC)", RATE, 1, "Mono", len(units) * 1024, vbr=True)], {}, [list(f) for f in finding], CHECK, extra=[stss]))
    return out


# The unit of xhe-fdk-mono-rap1.m4a each unit of usac-gain-span-harmonic-sbr comes from, the bit its core starts at (behind the extension elements, the audio pre-roll among them), its length
# in bytes without the harmonic transposer, the bit of its SBR data where the transposer's fields go, and its length with them.
GAIN_SPAN_FIRST = [
    (110, 2789, 133, 912, 133), (111, 20, 121, 811, 122), (112, 20, 125, 852, 126), (113, 20, 123, 829, 123), (114, 20, 127, 856, 127), (115, 20, 128, 857, 128),
    (116, 20, 152, 1083, 153), (117, 20, 33, 132, 33), (33, 2733, 141, 972, 142), (34, 20, 123, 831, 124), (35, 20, 126, 852, 126), (36, 20, 124, 851, 124), (37, 20, 121, 803, 122),
    (38, 20, 124, 851, 124), (39, 20, 127, 855, 127), (40, 20, 122, 835, 123), (41, 20, 121, 817, 121), (42, 36, 135, 915, 136), (44, 1787, 124, 853, 125),
]
GAIN_SPAN_LAST = [(44, 2797, 136, 931, 136), (45, 20, 122, 816, 122), (46, 20, 126, 851, 126), (47, 20, 129, 884, 129), (48, 20, 121, 838, 122), (49, 20, 126, 857, 126)]


def gain_span_fixtures():
    """usac-gain-span-harmonic-sbr, from units of the committed xhe-fdk-mono-rap1.m4a (fdk-aac, 4:1 eSBR): the stream's linear prediction units in another order, with harmonicSBR set
    in the configuration and, in every unit's SBR data, sbrPatchingMode 0, sbrOversamplingFlag 0 and sbrPitchInBinsFlag 0 (ISO/IEC 23003-3, 5.2), and one ACELP gain raised in unit 6.
    Losing unit 14 leaves the ACELP gain threshold unknown in a unit whose output the transposer's delay carries into the second unit after it."""
    source = (Path(__file__).resolve().parents[2] / "tests" / "fixtures" / "aac" / "xhe-fdk-mono-rap1.m4a").read_bytes()
    stbl = find(source, 0, len(source), ["moov", "trak", "mdia", "minf", "stbl"])
    stsz, stco, stsc, stsd = (find(source, *stbl, [kind]) for kind in ("stsz", "stco", "stsc", "stsd"))
    count = struct.unpack(">I", source[stsz[0] + 8:stsz[0] + 12])[0]
    sizes = struct.unpack(f">{count}I", source[stsz[0] + 12:stsz[0] + 12 + 4 * count])
    runs = [struct.unpack(">III", source[stsc[0] + 8 + 12 * i:stsc[0] + 20 + 12 * i]) for i in range(struct.unpack(">I", source[stsc[0] + 4:stsc[0] + 8])[0])]
    offsets = struct.unpack(f">{struct.unpack('>I', source[stco[0] + 4:stco[0] + 8])[0]}I", source[stco[0] + 8:stco[1]])
    units = []
    for chunk, offset in enumerate(offsets):
        for _ in range([per for first, per, _ in runs if first <= chunk + 1][-1]):
            units.append(source[offset:offset + sizes[len(units)]])
            offset += len(units[-1])
    # The decoder specific info (tag 5) of the esds box, whose length the muxer writes in four bytes.
    at = source.index(b"\x05\x80\x80\x80", stsd[0]) + 4
    cfg = bytearray(source[at + 1:at + 1 + source[at]])
    cfg[53] |= 0x80  # harmonicSBR

    def rewritten(recipe, raised):
        number, start, length, position, total = recipe
        bits = "".join(f"{byte:08b}" for byte in units[number])
        # usacIndependencyFlag, then both extension elements absent. Bit 1787 of unit 44 starts a dependent unit inside its audio pre-roll.
        independent = "0" if start == 1787 else bits[0]
        body = (independent + "00" + bits[start:])[:8 * length].ljust(8 * length, "0")
        if number == 116:
            # The gain codebook's index of one ACELP subframe, raised.
            body = body[:249] + "1" + body[250:449] + "1110010" + body[456:] if raised else body
        body = (body[:position] + "000" + body[position:])[:8 * total].ljust(8 * total, "0")
        return int(body, 2).to_bytes(total, "big")

    out = [rewritten(recipe, raised) for raised, group in ((True, GAIN_SPAN_FIRST), (False, GAIN_SPAN_FIRST), (False, GAIN_SPAN_LAST)) for recipe in group]
    name = "usac-gain-span-harmonic-sbr"
    description = ("Extended HE-AAC at 48,000 Hz, mono, of linear prediction units of fdk-aac's xhe-fdk-mono-rap1.m4a in another order, with the harmonic transposer switched on and one ACELP "
                   "gain raised: the gain's threshold after a loss reaches the second unit after its own through the transposer's delay.")
    return [("mp4",) + mp4_only(name, description, bytes(cfg), 48000, 1, out, [4096] * len(out),
                                [stream("Extended HE-AAC (USAC)", 48000, 1, "Mono", len(out) * 4096, vbr=True, encoder=("Fraunhofer FDK xHE-AAC encoder (libfdk-xhe-aac)", "Medium"))], {}, [], CHECK, extra=sync_table(out))]


def fixtures():
    """(directory, name, data, manifest) of every fixture."""
    out = sync_fixtures() + gap_fixtures() + roll_fixtures() + gain_span_fixtures()
    for name, seed in SEEDS.items():
        description, text, frame = SEED_DESCRIPTIONS[name]
        cfg, units, channels = seeded(name, seed)
        code = name.replace("usac-", "aac.usac-")
        out.append(("mp4",) + fixture(name, description, cfg, units, (code, text), channels, frame, lost=3))
    for name, (description, cfg, units, finding, channels, frame) in cases().items():
        lost = {"usac-starts-dependent": 1, "usac-preroll-config-unreadable": 3, "usac-sbr-envelope-borders": 3, "usac-max-sfb-invalid": 3, "usac-lpd-mode-reserved": 3, "usac-extension-past-end": 3, "usac-preroll-invalid": 3}.get(name, 0)
        out.append(("mp4",) + fixture(name, description, cfg, units, finding, channels, frame, lost=lost))
    return out


def analyze(data):
    """The aac.* finding codes and messages of the CLI's report of an MP4 file."""
    with tempfile.TemporaryDirectory() as directory:
        path = Path(directory) / "x.m4a"
        path.write_bytes(data)
        done = subprocess.run([os.environ["ENCSPECT_CLI"], "--json", str(path)], capture_output=True, text=True)
    report = json.loads(done.stdout)
    report = report[0] if isinstance(report, list) else report
    return [(f["code"], f["message"]) for f in report.get("findings", []) if f["code"].startswith(("aac.", "parse."))]


if __name__ == "__main__":
    if sys.argv[1:2] == ["--probe"]:
        for _, name, data, _ in fixtures():
            print(name, [c for c, _ in analyze(data)])

    if sys.argv[1:2] == ["--search"]:
        name = sys.argv[2]
        first, last = (int(sys.argv[3]) if len(sys.argv) > 3 else 0), (int(sys.argv[4]) if len(sys.argv) > 4 else 2000)
        code = name.replace("usac-", "aac.usac-")
        for seed in range(first, last):
            cfg, units, channels = seeded(name, seed * 3)
            data = mp4_only(name, "", cfg, RATE, channels, units, [1024] * 3, [stream("Extended HE-AAC (USAC)", RATE, channels, "Mono", 3)], {}, [], CHECK)[1]
            if code in [c for c, _ in analyze(data)]:
                print(name, "seed", seed * 3, [c for c, _ in analyze(data)])
                break
