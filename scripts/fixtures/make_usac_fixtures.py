#!/usr/bin/env python3
"""Writes the encoder-written USAC fixtures of tests/fixtures/aac/ (xaac-*.m4a) with libxaac's encoder (github.com/ittiam-systems/libxaac at the commit of libxaac_tool.py, built
here with CMake, Apache License 2.0), and wraps each elementary stream, which the encoder writes as the AudioSpecificConfig followed by the access units with a list of their sizes, in
an MP4 file of one track (a minimal muxer below: the access units are the samples, the configuration is the esds box's decoder specific info).

    python3 scripts/fixtures/make_usac_fixtures.py [--out <directory>] [--encoder <path to xaacenc>] [--keep <directory for the raw streams>]

The input is a synthetic stereo signal of two seconds at 48 kHz (noise, tones and clicks, so that the encoder finds transients, noise and tonal parts), made by FFmpeg; each file is
named for what the encoder was asked to write, and the table below is the manifest: the options of the encoder and what the walk is expected to find."""
import argparse
import math
import pathlib
import random
import re
import struct
import subprocess
import sys
import tempfile
import wave

HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import libxaac_tool  # noqa: E402

# name: (options, channels)
CASES = {
    "xaac-fd-1024": (["-usac:1", "-ccfl_idx:1", "-esbr:0", "-br:64000", "-nf:1", "-tns:1", "-cmpx_pred:1"], 2),
    "xaac-fd-768": (["-usac:1", "-ccfl_idx:0", "-esbr:0", "-br:64000", "-nf:1", "-tns:1"], 2),
    "xaac-fd-mono": (["-usac:1", "-ccfl_idx:1", "-esbr:0", "-br:32000", "-nf:1", "-tns:1"], 1),
    # The encoder asks for PVC here (HasPvc in the configuration) but writes bs_pvc_mode 0 in every frame; xaac-esbr-pvc-mode3 below is made from it.
    "xaac-esbr-pvc-mono": (["-usac:1", "-ccfl_idx:3", "-br:32000", "-nf:1", "-pvc_enc:1", "-harmonic_sbr:1", "-inter_tes_enc:1"], 1),
    "xaac-esbr-2-1": (["-usac:1", "-ccfl_idx:3", "-br:48000", "-nf:1", "-pvc_enc:1", "-harmonic_sbr:1", "-inter_tes_enc:1"], 2),
    "xaac-esbr-copy-up": (["-usac:1", "-ccfl_idx:3", "-br:48000", "-nf:1", "-inter_tes_enc:1"], 2),
    "xaac-esbr-copy-up-mono": (["-usac:1", "-ccfl_idx:3", "-br:32000", "-nf:1", "-inter_tes_enc:1"], 1),
    "xaac-esbr-8-3": (["-usac:1", "-ccfl_idx:2", "-br:48000", "-nf:1", "-harmonic_sbr:1"], 2),
    "xaac-esbr-4-1": (["-usac:1", "-ccfl_idx:4", "-br:32000", "-nf:1", "-harmonic_sbr:1"], 2),
    "xaac-lpd": (["-usac:2", "-ccfl_idx:1", "-br:24000"], 1),
    "xaac-lpd-768": (["-usac:2", "-ccfl_idx:0", "-br:24000"], 1),
    # Random access points every second: the 46th access unit is independent and carries pre-roll units; xaac-lpd-cut-preroll is cut from it.
    "xaac-lpd-random-access": (["-usac:2", "-ccfl_idx:1", "-br:24000", "-rap:1000"], 1),
    # The same with both cores (switched): the pre-roll units of xaac-switched-cut-preroll and xaac-switched-cut-preroll-one come from it.
    "xaac-switched-random-access": (["-usac:0", "-ccfl_idx:3", "-br:32000", "-rap:1000"], 2),
    # Both cores without SBR, whose span after a unit does not hide what a pre-roll leaves wrong in the linear prediction core's filter, memory and gain threshold, on a voiced signal.
    "xaac-switched-random-access-no-sbr": (["-usac:0", "-ccfl_idx:1", "-esbr:0", "-br:24000", "-rap:1000"], 1),
    # The linear prediction domain core without SBR over speech-like audio, long enough that a lost unit leaves its filter and memory unknown for seconds unless the trial decoders
    # agree (UsacLpdTrial): nothing in the other LPD files does.
    "xaac-lpd-long": (["-usac:2", "-ccfl_idx:1", "-esbr:0", "-br:24000"], 1),
    "xaac-switched": (["-usac:0", "-ccfl_idx:3", "-br:32000"], 2),
    "xaac-mps212": (["-usac:1", "-mps:1", "-ccfl_idx:3", "-br:24000", "-harmonic_sbr:1"], 2),
    # MPEG Surround 2-1-2 on the linear prediction domain core, with a random access point every second: the independence test of the stand-in filter is cut from it.
    "xaac-mps212-lpd": (["-usac:2", "-mps:1", "-ccfl_idx:3", "-br:24000", "-rap:1000"], 2),
    "xaac-random-access": (["-usac:1", "-ccfl_idx:3", "-br:48000", "-rap:500"], 2),
    # MPEG-D DRC (-drc:1): the encoder reads its DRC sets from impd_drc_config_params.txt in its working directory (README_enc_drc.md); drc_config below writes libxaac's own sample
    # file with the gain set channel counts of the signal.
    "xaac-drc-stereo": (["-usac:1", "-ccfl_idx:1", "-esbr:0", "-br:64000", "-nf:1", "-tns:1", "-drc:1"], 2),
    "xaac-drc-mono": (["-usac:1", "-ccfl_idx:1", "-esbr:0", "-br:64000", "-nf:1", "-tns:1", "-drc:1"], 1),
    # The sample file as it is, with its gain sets and instructions for 8 channels, on a stereo signal: many DRC sets, channel groups and downmix cases that the cut files do not have.
    "xaac-drc-sets": (["-usac:1", "-ccfl_idx:1", "-esbr:0", "-br:64000", "-nf:1", "-tns:1", "-drc:1"], 2),
}

# Two encodes of the voiced signal that differ in their configuration (noise filling), the second taking over at a unit with its audio pre-roll, which states it: a change of
# configuration inside one stream. name -> (the options of both, the option of the first, the option of the second, the access unit, seconds).
JOINED = {"xaac-fd-config-change": (["-usac:1", "-ccfl_idx:1", "-esbr:0", "-br:24000", "-rap:1000"], "-nf:1", "-nf:0", 14, 3)}

# A change of configuration (noise filling) with applyCrossfade set, which libxaac's encoder does not set: as JOINED, with that bit of the audio pre-roll element at the change patched
# to 1, ending six units after it. name -> (the options of both, the option of the first, of the second, the access unit, channels, sampling rate, frame length, seconds, whether the signal
# is the voiced one, whether the pre-roll is rebuilt from the second encode's two units before, as preroll_picks does, because libxaac states too short a length for a unit of the
# frequency domain core). The second encode is of the signal with its sign reversed, which puts the old and the new output far apart at the change. The first switches an eSBR stream of both cores, the second a stream of the linear prediction core without SBR, whose last frame before the change is of that core.
CROSSFADE = {
    "xaac-switched-crossfade": (["-usac:0", "-ccfl_idx:3", "-br:32000", "-rap:1000"], "-nf:1", "-nf:0", 45, 2, 48000, 2048, 3, False, True),
    "xaac-lpd-crossfade-no-sbr": (["-usac:2", "-ccfl_idx:1", "-esbr:0", "-br:24000", "-rap:1000"], "-nf:1", "-nf:0", 28, 1, 16000, 1024, 3, True, False),
}

# The files that start at a random access point of one encode, whose pre-roll units state a length too short for their bytes: name -> (options, the unit they start at); the voiced signal at
# 16 kHz, three seconds, mono, eight units. Which part of a unit the cut falls in differs from run to run: in the committed files, a fill element's and a channel element's.
CUT = {"xaac-fd-preroll-cut-fill": (["-usac:1", "-ccfl_idx:1", "-esbr:0", "-br:64000", "-rap:1000"], 28),
       "xaac-fd-preroll-cut-audio": (["-usac:1", "-ccfl_idx:1", "-esbr:0", "-br:64000", "-rap:1000"], 14)}

# The cases whose signal is longer than two seconds: name -> seconds.
SECONDS = {"xaac-lpd-long": 6, "xaac-mps212-lpd": 3, "xaac-lpd-random-access": 3, "xaac-switched-random-access": 3, "xaac-switched-random-access-no-sbr": 3}

# The cases with the voiced signal at 16 kHz: the encoder takes no linear prediction core without SBR at 48 kHz.
VOICED = {"xaac-switched-random-access-no-sbr"}

# The case with the speech-like signal of speech() at 16 kHz.
SPEECH = {"xaac-lpd-long"}

# The cases whose DRC configuration is libxaac's sample file as it stands.
DRC_UNCUT = {"xaac-drc-sets"}


def drc_config(channels):
    """libxaac's sample DRC configuration (test/encoder/impd_drc_config_params.txt at the pinned commit, Apache License 2.0), which lists its gain sets for 8 channels, with
    gain_set_channels and the gain_set_index lines of each DRC instruction cut to the channels of the signal."""
    source = libxaac_tool.fetch(HERE.parents[1] / ".cache" / "libxaac") / "test/encoder/impd_drc_config_params.txt"
    text = source.read_text()

    def cut(match):
        indexes = re.findall(r"gain_set_index:\d+\n", match.group(0))
        return f"gain_set_channels:{channels}\n" + "".join(indexes[:channels])

    return re.sub(r"gain_set_channels:8\n(?:gain_set_index:\d+\n)+", cut, text)


# The tools the encoder does not write (its inter-TES and bs_sbr_preprocessing flags stay 0), set in the committed encoder-written file xaac-esbr-copy-up.m4a (the ratio 2:1, copy-up
# patching, bs_inter_tes in the configuration) by flipping and inserting bits, which writes xaac-esbr-tools.m4a (--derive, with xaac-esbr-copy-up-mono the same way for xaac-esbr-tools-mono): bs_sbr_preprocessing is set in the sbr_info of the three
# independent units of the first access unit (the audio pre-roll's two and the access unit's own), which every unit keeps until the next header, and bs_temp_shape is set, with bs_inter_temp_shape_mode
# of 2 bits inserted after it (modes 1 to 3: gamma 1, 2 and 4), in up to two envelopes of every access unit after the first, taken in turn from the envelopes of the unit. The encoder's output
# differs from run to run, so the bit positions belong to the committed file: the PREPROCESSING_BITS are the bits of bs_sbr_preprocessing of each of the first unit's three payloads and
# the TEMP_SHAPE_BITS the bits of bs_temp_shape after each envelope's data in each other unit, both counted from the unit's first bit, as the analyzer's walk of the file reads them (a
# patched bit that is not 0 stops the script). libxaac's decoder reads the result (docs/design/usac.md, "As built: eSBR 3a").
STEREO_PREPROCESSING_BITS = [272, 10027, 14675]
STEREO_TEMP_SHAPE_BITS = {
    1: [4110, 4142],
    2: [4072, 4105],
    3: [4041, 4073],
    4: [4027, 4060],
    5: [3939, 3972],
    6: [4129, 4161],
    7: [4771, 4803],
    8: [3468, 3487, 3515, 3542, 3567, 3586, 3614, 3641],
    9: [3697, 3713, 3736, 3752],
    10: [4081, 4100, 4125, 4144],
    11: [3865, 3899],
    12: [3910, 3941],
    13: [3925, 3957],
    14: [3926, 3957],
    15: [3919, 3951],
    16: [4931, 4949, 4968, 4986],
    17: [3678, 3700, 3725, 3738, 3760, 3785],
    18: [3736, 3769],
    19: [3817, 3850],
    20: [3893, 3923],
    21: [3842, 3862, 3884, 3904],
    22: [4266, 4300],
    23: [3944, 3975],
    24: [4796, 4828],
    25: [3744, 3766, 3787, 3806, 3828, 3849],
    26: [3914, 3938, 3962, 3984],
    27: [3932, 3967],
    28: [4016, 4050],
    29: [3997, 4029],
    30: [4279, 4309],
    31: [3887, 3918],
    32: [3759, 3777, 3796, 3814],
    33: [4188, 4207, 4234, 4253],
    34: [4161, 4178, 4195, 4220, 4236, 4253, 4270, 4295],
    35: [3880, 3902, 3926, 3948],
    36: [3970, 4000],
    37: [3938, 3969],
    38: [4065, 4098],
    39: [4010, 4042],
    40: [4003, 4035],
    41: [4054, 4081],
    42: [4934, 4958, 4978, 5001],
    43: [3659, 3684, 3703, 3721, 3746, 3765],
    44: [3765, 3784, 3797, 3816],
}

MONO_PREPROCESSING_BITS = [250, 8877, 12925]
MONO_TEMP_SHAPE_BITS = {
    1: [3992],
    2: [3989],
    3: [4074],
    4: [4072],
    5: [4020],
    6: [4084],
    7: [4472],
    8: [3846, 3864, 3892, 3921],
    9: [3913, 3934],
    10: [3897, 3919],
    11: [3968, 3991],
    12: [4116],
    13: [4081],
    14: [4066],
    15: [4047],
    16: [4485, 4513],
    17: [3811, 3830, 3857],
    18: [3983],
    19: [4033],
    20: [4036, 4058],
    21: [4030, 4059],
    22: [4216, 4243],
    23: [3976, 4000],
    24: [4440],
    25: [3781, 3804, 3825],
    26: [4050, 4069],
    27: [4089],
    28: [4077],
    29: [4152],
    30: [4221, 4250],
    31: [3942],
    32: [3995, 4017],
    33: [4073, 4095],
    34: [4183, 4202, 4222, 4254],
    35: [3994, 4020],
    36: [3946],
    37: [4123],
    38: [4034],
    39: [4020],
    40: [4109],
    41: [4047],
    42: [4506, 4533],
    43: [3986, 4011, 4044],
    44: [3819, 3835],
}

# The derived files: name -> (the committed file, bs_sbr_preprocessing bits, bs_temp_shape bits, channels)
DERIVED = {
    "xaac-esbr-tools": ("xaac-esbr-copy-up", STEREO_PREPROCESSING_BITS, STEREO_TEMP_SHAPE_BITS, 2),
    "xaac-esbr-tools-mono": ("xaac-esbr-copy-up-mono", MONO_PREPROCESSING_BITS, MONO_TEMP_SHAPE_BITS, 1),
}


# The file with a frame of bs_pvc_mode 3, which libxaac does not decode: name -> (the committed file, the access unit, the bit of its 2-bit bs_pvc_mode, counted from the unit's first
# bit as the analyzer's walk of the file reads it, and its channels). The 2 bits are 0 in the committed file (a patched bit that is not 0 stops the script); the SBR header is kept
# until the next one, so the unit and the two after it read as PVC frames.
PVC_MODE_3 = {
    "xaac-esbr-pvc-mode3": ("xaac-esbr-pvc-mono", 41, 4506, 1),
}


# The cut file: name -> (the committed file, its independent access unit that carries pre-roll units, the samples of its access units' timing frame, its channels). The pre-roll units of
# that unit are replaced by copies of the two units before it (as the pre-roll of the pack's Extended HE-AAC files is: bit for bit the units before the point), and the file starts there. The
# decode of the whole stream with that pre-roll is the reference of what the cut decode gets from the state before the pre-roll (docs/design/usac.md, "Withheld after a gap, per tool"). The
# units are 512 bytes in this file, as the two they replace, so their bits are written over the old ones at the offsets the analyzer's walk shows (the first unit's data at bit 215 of the
# access unit, the second's at bit 4,327). Both are flagged independent, as the pack's are, and the first states Previous Core 1.
CUT_PREROLL = {
    "xaac-lpd-cut-preroll": ("xaac-lpd-random-access", 45, 1024, 1),
}

# Cuts of xaac-switched-random-access (the units are numbered from 0, as in the manifests' descriptions) at its independent unit 45 (a linear prediction unit), with the audio pre-roll rebuilt from the access units of the numbers given: unit 43 is an
# independent linear prediction unit that states Previous Core 1, unit 2 a frequency domain unit, unit 3 a linear prediction unit after it (it states Previous Core 0).
# name -> (the committed file, unit, the pre-roll units, the access units the file ends before (None: the source's end), frame length, channels). The first has a linear prediction frame, a frequency domain frame and a linear prediction frame that
# starts from its own filter: only what eSBR carries over is left out of the measurements. The second has the first unit only, so unit 0 depends on state before the pre-roll: it is written and left out of the measurements. (The carry of unit 43 is
# short, so the first tells the rule that a frame of the frequency domain core ends the taint of the frame before it from its absence only by a first unit that follows a linear prediction
# frame: the two files that end with a frequency domain frame hold it for a first unit of either core. xaac-switched-preroll-ends-fd-lpd is the source's unit 45 (linear prediction) with units 43 and 2 as its
# pre-roll, xaac-switched-preroll-ends-fd-fd its unit 0 (frequency domain) with the same two, and the four units after it.
PREROLL_PICKS = {
    "xaac-switched-cut-preroll": ("xaac-switched-random-access", 45, [43, 2, 3], None, 2048, 2),
    "xaac-switched-cut-preroll-one": ("xaac-switched-random-access", 45, [43], None, 2048, 2),
    "xaac-switched-preroll-ends-fd-lpd": ("xaac-switched-random-access", 45, [43, 2], 50, 2048, 2),
    "xaac-switched-preroll-ends-fd-fd": ("xaac-switched-random-access", 0, [43, 2], 5, 2048, 2),
}


def preroll_copies(units, at):
    """The access units with the pre-roll units of unit `at` replaced by copies of units at - 2 and at - 1."""
    bits = "".join(f"{byte:08b}" for byte in units[at])
    assert len(units[at - 2]) == len(units[at - 1]) == 512
    assert bits[199:215] == bits[4311:4327] == f"{512:016b}"
    for position, unit in ((215, units[at - 2]), (4327, units[at - 1])):
        bits = bits[:position] + "".join(f"{byte:08b}" for byte in unit) + bits[position + 4096:]
    units = list(units)
    units[at] = bytes(int(bits[i:i + 8], 2) for i in range(0, len(bits), 8))
    return units


def set_crossfade(unit):
    """The access unit with applyCrossfade of its audio pre-roll element (Table 71, after the configuration) set to 1."""
    bits = "".join(f"{byte:08b}" for byte in unit)
    assert bits[:3] == "110"
    at = 11 if int(bits[3:11], 2) < 255 else 27
    length = int(bits[at:at + 4], 2)
    at += 4
    if length == 15:
        length += int(bits[at:at + 4], 2)
        at += 4
        assert length < 30
    assert length > 0
    at += 8 * length
    assert bits[at] == "0"
    bits = bits[:at] + "1" + bits[at + 1:]
    return bytes(int(bits[i:i + 8], 2) for i in range(0, len(bits), 8))


def put_escaped(bits, value, first, second, third):
    """escapedValue (ISO/IEC 23003-3 5.2, Table 15) as a string of bits."""
    for width in (first, second, third):
        if value < (1 << width) - 1 or width == third:
            return bits + f"{value:0{width}b}" if width else bits
        bits += "1" * width
        value -= (1 << width) - 1
    return bits


def preroll_picks(units, at, picks):
    """The access units with the audio pre-roll element of unit `at` rebuilt from the units of the numbers in picks (its own configuration kept): 1 usacIndependencyFlag,
    1 usacExtElementPresent, 0 usacExtElementUseDefaultLength, the payload length (escapedValue(8, 16, 0), whose second part states the length minus 253, as the encoder writes
    it), the payload (Table 71), and the rest of the unit as it was."""
    bits = "".join(f"{byte:08b}" for byte in units[at])
    assert bits[:3] == "110" and int(bits[3:11], 2) == 255
    config_length = int(bits[27:31], 2)
    assert config_length == 15
    config_length += int(bits[31:35], 2)
    old_config = bits[27:35 + 8 * config_length]
    rest = bits[27 + 8 * (int(bits[11:27], 2) + 253):]
    body = old_config + "00" + put_escaped("", len(picks), 2, 4, 0)
    for pick in picks:
        body += put_escaped("", len(units[pick]), 16, 16, 0) + "".join(f"{byte:08b}" for byte in units[pick])
    body += "0" * (-len(body) % 8)
    assert len(body) // 8 >= 255
    bits = "110" + "11111111" + f"{len(body) // 8 - 253:016b}" + body + rest
    units = list(units)
    units[at] = bytes(int(bits[i:i + 8], 2) for i in range(0, len(bits), 8))
    return units


def read_units(path):
    """The AudioSpecificConfig and the access units of a file this script wrote."""
    data = path.read_bytes()
    stsz = data.index(b"stsz") + 8
    count = struct.unpack(">I", data[stsz + 4:stsz + 8])[0]
    sizes = struct.unpack(f">{count}I", data[stsz + 8:stsz + 8 + 4 * count])
    at = data.index(b"mdat") + 4
    units = []
    for size in sizes:
        units.append(data[at:at + size])
        at += size
    descriptor_at = data.index(b"\x05\x80\x80\x80") + 4
    return data[descriptor_at + 1:descriptor_at + 1 + data[descriptor_at]], units


def patch_tools(units, preprocessing_bits, temp_shape_bits):
    """The units with bs_sbr_preprocessing set and inter-TES inserted at the bits above."""
    patched = []
    for number, unit in enumerate(units):
        bits = "".join(f"{byte:08b}" for byte in unit)
        if number == 0:
            for at in preprocessing_bits:
                assert bits[at] == "0"
                bits = bits[:at] + "1" + bits[at + 1:]
        elif number in temp_shape_bits:
            positions = temp_shape_bits[number]
            chosen = []
            for index in (number % len(positions), (number + 3) % len(positions)):
                if all(index != other for other, _ in chosen):
                    chosen.append((index, (number + index) % 3 + 1))
            for index, mode in sorted(chosen, reverse=True):
                at = positions[index]
                assert bits[at] == "0"
                bits = bits[:at] + "1" + format(mode, "02b") + bits[at + 1:]
        bits += "0" * (-len(bits) % 8)
        patched.append(bytes(int(bits[i:i + 8], 2) for i in range(0, len(bits), 8)))
    return patched


def box(kind, payload):
    return struct.pack(">I4s", 8 + len(payload), kind) + payload


def full(kind, version, flags, payload):
    return box(kind, struct.pack(">I", (version << 24) | flags) + payload)


def descriptor(tag, payload):
    return bytes([tag, 0x80, 0x80, 0x80, len(payload)]) + payload


def mp4(config, units, rate, frame, channels):
    """A one-track MP4 file of the access units: ftyp, moov with the sample tables and mdat."""
    esds = full(b"esds", 0, 0, descriptor(3, struct.pack(">HB", 1, 0) + descriptor(4, bytes([0x40, 0x15, 0, 0, 0]) + struct.pack(">II", 0, 0) + descriptor(5, config)) + descriptor(6, b"\x02")))
    mp4a = box(b"mp4a", bytes(6) + struct.pack(">HHHHHHHHH", 1, 0, 0, 0, 0, channels, 16, 0, 0) + struct.pack(">I", rate << 16) + esds)
    stsd = full(b"stsd", 0, 0, struct.pack(">I", 1) + mp4a)
    stts = full(b"stts", 0, 0, struct.pack(">III", 1, len(units), frame))
    stsc = full(b"stsc", 0, 0, struct.pack(">IIII", 1, 1, len(units), 1))
    stsz = full(b"stsz", 0, 0, struct.pack(">II", 0, len(units)) + b"".join(struct.pack(">I", len(u)) for u in units))
    ftyp = box(b"ftyp", b"mp42" + struct.pack(">I", 0) + b"mp42isom")
    # Extended HE-AAC (audio object type 42, escaped as 31 and 10): the sync samples are the access units that start with usacIndependencyFlag 1, their first bit; no box where all
    # do (ISO/IEC 14496-12 8.6.2). Every access unit of the other object types is one.
    sync = [number for number, unit in enumerate(units, 1) if config[0] != 0xF9 or config[1] >> 5 != 2 or unit[:1] >= b"\x80"]
    stss = b"" if len(sync) == len(units) else full(b"stss", 0, 0, struct.pack(f">{len(sync) + 1}I", len(sync), *sync))
    mdat_size = 8 + sum(len(u) for u in units)

    def moov(offset):
        stco = full(b"stco", 0, 0, struct.pack(">II", 1, offset))
        stbl = box(b"stbl", stsd + stts + stss + stsc + stsz + stco)
        minf = box(b"minf", full(b"smhd", 0, 0, bytes(4)) + box(b"dinf", full(b"dref", 0, 0, struct.pack(">I", 1) + full(b"url ", 0, 1, b""))) + stbl)
        duration = len(units) * frame
        mdhd = full(b"mdhd", 0, 0, struct.pack(">IIII", 0, 0, rate, duration) + struct.pack(">HH", 0x55C4, 0))
        hdlr = full(b"hdlr", 0, 0, struct.pack(">I4s", 0, b"soun") + bytes(12) + b"SoundHandler\0")
        mdia = box(b"mdia", mdhd + hdlr + minf)
        tkhd = full(b"tkhd", 0, 7, struct.pack(">IIIII", 0, 0, 1, 0, duration) + bytes(8) + struct.pack(">HHHH", 0, 0, 0x0100, 0) + struct.pack(">9I", 0x10000, 0, 0, 0, 0x10000, 0, 0, 0, 0x40000000) + bytes(8))
        mvhd = full(b"mvhd", 0, 0, struct.pack(">IIII", 0, 0, rate, duration) + struct.pack(">IH", 0x10000, 0x100) + bytes(10) + struct.pack(">9I", 0x10000, 0, 0, 0, 0x10000, 0, 0, 0, 0x40000000) + bytes(24) + struct.pack(">I", 2))
        return box(b"moov", mvhd + box(b"trak", tkhd + mdia))

    offset = len(ftyp) + len(moov(0)) + 8
    return ftyp + moov(offset) + struct.pack(">I4s", mdat_size, b"mdat") + b"".join(units)


def signal(path, channels, seconds=2):
    """A synthetic signal: pink noise gated four times a second, a tone and clicks (FFmpeg)."""
    expression = "0.3*sin(2*PI*440*t)*lt(mod(t\\,0.5)\\,0.35)+0.4*gt(mod(t\\,0.37)\\,0.365)*random(0)"
    layout = "mono" if channels == 1 else "stereo"
    source = f"aevalsrc={expression}|{expression.replace('440', '660')}:s=48000:d={seconds}:c={layout}" if channels == 2 else f"aevalsrc={expression}:s=48000:d={seconds}:c=mono"
    noise = f"anoisesrc=color=pink:amplitude=0.06:duration={seconds}:sample_rate=48000,aformat=channel_layouts={layout}"
    subprocess.run(["ffmpeg", "-loglevel", "error", "-y", "-f", "lavfi", "-i", source, "-f", "lavfi", "-i", noise, "-filter_complex", "amix=inputs=2:duration=first,volume=2", "-c:a", "pcm_s16le", str(path)], check=True)


def voice(path, seconds):
    """A mono signal at 16 kHz that the encoder codes as speech (FFmpeg): harmonics of a pitch that swings around 150 Hz, gated twice a second, in pink noise."""
    phase = "(2*PI*150*t-60*cos(2*PI*t))"
    harmonics = "+".join(f"{level}*sin({number}*{phase})" for number, level in [(1, 0.5), (2, 0.4), (3, 0.45), (4, 0.25), (5, 0.2), (6, 0.15), (8, 0.12), (10, 0.08), (12, 0.05)])
    source = f"aevalsrc=0.3*({harmonics})*lt(mod(t\\,0.5)\\,0.35):s=16000:d={seconds}:c=mono"
    noise = f"anoisesrc=color=pink:amplitude=0.03:duration={seconds}:sample_rate=16000"
    subprocess.run(["ffmpeg", "-loglevel", "error", "-y", "-f", "lavfi", "-i", source, "-f", "lavfi", "-i", noise, "-filter_complex", "amix=inputs=2:duration=first,volume=2", "-c:a", "pcm_s16le", str(path)], check=True)


# Pulses at a pitch that changes, and noise, through a formant that changes every fifth of a second, at three loudnesses; made at 48 kHz and decimated by averaging three samples.
def speech(path, seconds):
    source = random.Random(1)
    out = []
    first = second = 0.0
    period, wait, level, formant = 320, 0, 0.0, 0.0
    for i in range(48000 * seconds):
        if i % 9600 == 0:
            period = source.randrange(250, 480)
            level = source.choice([0.2, 0.6, 1.0])
            formant = source.uniform(400, 900)
        x = (3000 if wait <= 0 else 0) + source.gauss(0, 60)
        wait = period if wait <= 0 else wait - 1
        value = level * x + 2 * 0.97 * math.cos(2 * math.pi * formant / 48000) * first - 0.97 * 0.97 * second
        second, first = first, value
        out.append(max(-32768, min(32767, int(round(value)))))
    with wave.open(str(path), "wb") as file:
        file.setnchannels(1)
        file.setsampwidth(2)
        file.setframerate(16000)
        file.writeframes(struct.pack(f"<{len(out) // 3}h", *(sum(out[i:i + 3]) // 3 for i in range(0, len(out), 3))))


def reverse(wav, path):
    """The signal of wav with its sign reversed."""
    with wave.open(str(wav), "rb") as file:
        parameters, frames = file.getparams(), file.readframes(file.getnframes())
    samples = struct.unpack(f"<{len(frames) // 2}h", frames)
    with wave.open(str(path), "wb") as file:
        file.setparams(parameters)
        file.writeframes(struct.pack(f"<{len(samples)}h", *(min(-sample, 32767) for sample in samples)))


def encode(encoder, wav, options, directory, channels=2, cut=True):
    out = directory / "out.es"
    meta = directory / "out.txt"
    if "-drc:1" in options:
        (directory / "impd_drc_config_params.txt").write_text(drc_config(channels) if cut else drc_config(8))
    done = subprocess.run([str(encoder), f"-ifile:{wav}", f"-ofile:{out}", "-aot:42", *options], capture_output=True, text=True, cwd=directory)
    if done.returncode != 0 or not out.exists():
        raise SystemExit(f"xaacenc failed for {options}: {done.stdout[-300:]} {done.stderr[-300:]}")
    data = out.read_bytes()
    sizes = [int(line.split(":")[1]) for line in meta.read_text().splitlines() if line.startswith("-ia_mp4_stsz_size:")]
    config_length = int([line for line in meta.read_text().splitlines() if line.startswith("-dec_info_init:")][0].split(":")[1])
    config = data[:config_length]
    units = []
    at = config_length
    for size in sizes:
        units.append(data[at:at + size])
        at += size
    return config, units


def derive(out):
    """Writes the files of DERIVED from the committed ones in out."""
    for name, (source, preprocessing_bits, temp_shape_bits, channels) in DERIVED.items():
        config, units = read_units(out / f"{source}.m4a")
        (out / f"{name}.m4a").write_bytes(mp4(config, patch_tools(units, preprocessing_bits, temp_shape_bits), 48000, 2048, channels))
        print(f"{name}: {len(units)} access units")
    for name, (source, at, frame, channels) in CUT_PREROLL.items():
        config, units = read_units(out / f"{source}.m4a")
        (out / f"{name}.m4a").write_bytes(mp4(config, preroll_copies(units, at)[at:], 48000, frame, channels))
        print(f"{name}: {len(units) - at} access units")
    for name, (source, at, picks, end, frame, channels) in PREROLL_PICKS.items():
        config, units = read_units(out / f"{source}.m4a")
        cut = preroll_picks(units, at, picks)[at:end]
        (out / f"{name}.m4a").write_bytes(mp4(config, cut, 48000, frame, channels))
        print(f"{name}: {len(cut)} access units")
    for name, (source, number, at, channels) in PVC_MODE_3.items():
        data = (out / f"{source}.m4a").read_bytes()
        stsz = data.index(b"stsz") + 8
        count = struct.unpack(">I", data[stsz + 4:stsz + 8])[0]
        sizes = struct.unpack(f">{count}I", data[stsz + 8:stsz + 8 + 4 * count])
        position = data.index(b"mdat") + 4
        units = []
        for size in sizes:
            units.append(data[position:position + size])
            position += size
        descriptor_at = data.index(b"\x05\x80\x80\x80") + 4
        config = data[descriptor_at + 1:descriptor_at + 1 + data[descriptor_at]]
        bits = "".join(f"{byte:08b}" for byte in units[number])
        assert bits[at:at + 2] == "00"
        bits = bits[:at] + "11" + bits[at + 2:]
        units[number] = bytes(int(bits[i:i + 8], 2) for i in range(0, len(bits), 8))
        (out / f"{name}.m4a").write_bytes(mp4(config, units, 48000, 2048, channels))
        print(f"{name}: {count} access units")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--derive", action="store_true", help="write the files derived from committed ones (xaac-esbr-tools, xaac-lpd-cut-preroll, ...) instead of encoding")
    parser.add_argument("--out", default=str(HERE.parents[1] / "tests/fixtures/aac"))
    parser.add_argument("--encoder")
    parser.add_argument("only", nargs="*")
    args = parser.parse_args()
    out = pathlib.Path(args.out)
    if args.derive:
        derive(out)
        return
    if not args.encoder:
        raise SystemExit("--encoder is required")
    with tempfile.TemporaryDirectory() as tmp:
        directory = pathlib.Path(tmp)
        for name, (options, channels) in CASES.items():
            if args.only and name not in args.only:
                continue
            seconds = SECONDS.get(name, 2)
            voiced = name in VOICED or name in SPEECH
            rate = 16000 if voiced else 48000
            wav = directory / f"{channels}-{seconds}-{rate}{'-speech' if name in SPEECH else ''}.wav"
            if not wav.exists():
                if name in SPEECH:
                    speech(wav, seconds)
                else:
                    voice(wav, seconds) if voiced else signal(wav, channels, seconds)
            config, units = encode(pathlib.Path(args.encoder).resolve(), wav, options, directory, channels, name not in DRC_UNCUT)
            index = (config[1] >> 4) if False else None
            frame = 1024 if "-ccfl_idx:1" in options else 768 if "-ccfl_idx:0" in options else 2048 if "-ccfl_idx:3" in options or "-ccfl_idx:2" in options else 4096
            (out / f"{name}.m4a").write_bytes(mp4(config, units, rate, frame, channels))
            print(f"{name}: {len(units)} access units, {sum(len(u) for u in units)} bytes")
        for name, (options, first, second, at, seconds) in JOINED.items():
            if args.only and name not in args.only:
                continue
            wav = directory / f"joined-{seconds}.wav"
            voice(wav, seconds)
            encoder = pathlib.Path(args.encoder).resolve()
            config, units = encode(encoder, wav, [*options, first], directory, 1)
            _, after = encode(encoder, wav, [*options, second], directory, 1)
            (out / f"{name}.m4a").write_bytes(mp4(config, units[:at] + after[at:], 16000, 1024, 1))
            print(f"{name}: {len(after)} access units")
        for name, (options, first, second, at, channels, rate, frame, seconds, voiced, rebuilt) in CROSSFADE.items():
            if args.only and name not in args.only:
                continue
            wav = directory / f"crossfade-{channels}.wav"
            voice(wav, seconds) if voiced else signal(wav, channels, seconds)
            encoder = pathlib.Path(args.encoder).resolve()
            config, units = encode(encoder, wav, [*options, first], directory, channels)
            reversed_wav = directory / f"crossfade-{channels}-reversed.wav"
            reverse(wav, reversed_wav)
            _, after = encode(encoder, reversed_wav, [*options, second], directory, channels)
            change = preroll_picks(after, at, [at - 2, at - 1])[at] if rebuilt else after[at]
            joined = units[:at] + [set_crossfade(change)] + after[at + 1:at + 7]
            (out / f"{name}.m4a").write_bytes(mp4(config, joined, rate, frame, channels))
            print(f"{name}: {len(joined)} access units")
        for name, (options, at) in CUT.items():
            if args.only and name not in args.only:
                continue
            wav = directory / "cut.wav"
            voice(wav, 3)
            config, units = encode(pathlib.Path(args.encoder).resolve(), wav, options, directory, 1)
            (out / f"{name}.m4a").write_bytes(mp4(config, units[at:at + 8], 16000, 1024, 1))
            print(f"{name}: {len(units)} access units")


if __name__ == "__main__":
    main()
