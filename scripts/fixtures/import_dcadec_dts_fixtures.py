#!/usr/bin/env python3
"""Writes the manifests of the dcadec project's test samples in tests/fixtures/dts/dcadec (github.com/foo86/dcadec-samples, commit
8665d5718888f2b9192516f86014cc3642ed653a; its README: "Sample files for dcadec project test suite, released in public domain."). The files are
committed as published and each is checked against its SHA-256 here. The manifests are worked out from the set's names and the files' chunk
layout, not by the analyzer. FFmpeg's FATE suite has the same files.

The files are renamed external-dcadec-*. Nine are DTS-HD Master Audio. They come with the signals they were encoded from (original/*.wav): every channel of every
file is one of them bit for bit, so a decoder's output is known input. "source_pcm_md5" is the MD5 of those signals, interleaved in the WAVE channel
order as 32-bit integers, which the decoded samples must have from "source_skip" on (the encoder's delay); "pcm_md5" is that of the whole decoded
output, which FFmpeg gives too (crosscheck_dts_fixtures.py).

Ten are lossy, of about 3,072 samples at 48 kHz with a core, 96/24, XBR, XCh and XXCH, alone and together. The set has one reference WAV
per channel for them, which crosscheck_dts_pcm.py compares the analyzer's PCM with; who made the references is not stated.

One file more is made from them (derived-dcadec-*): xxch_71_24_48_2046 with the XXCH of its extension substream moved into the core frame,
where the analyzer decodes it, to be held to the same references.

    python3 scripts/fixtures/import_dcadec_dts_fixtures.py [--sources <dcadec-samples checkout>]

--sources recomputes source_pcm_md5 from the signals and stops where it differs."""
import argparse
import array
import hashlib
import json
import pathlib
import sys

FOLDER = pathlib.Path(__file__).resolve().parents[2] / "tests" / "fixtures" / "dts" / "dcadec"
COMMIT = "8665d5718888f2b9192516f86014cc3642ed653a"
URL = "https://raw.githubusercontent.com/foo86/dcadec-samples/" + COMMIT + "/"
MIRROR = "mirrors/samples/dcadec-samples/"

FIVE_ONE = ["front center", "front left", "front right", "back left", "back right", "LFE"]
SEVEN_ONE = ["front center", "front left", "front right", "LFE", "back left", "back right", "side left", "side right"]
SIX_ONE = ["front center", "front left", "front right", "side left", "side right", "LFE", "back center"]
WAVE_ORDER = ["front left", "front right", "front center", "LFE", "back left", "back right", "back center", "side left", "side right"]

NOISE = {"front center": 2, "front left": 0, "front right": 1, "LFE": 3, "back left": 4, "back right": 5}
SINES = {"front center": 2, "front left": 1, "front right": 1, "LFE": 0, "back left": 3, "back right": 3, "side left": 3, "side right": 3, "back center": 4}
# In the 7.1 files the side pair holds the surround signal and the back pair the fifth.
SINES_SEVEN_ONE = {**SINES, "back left": 4, "back right": 4}

# (name in dcadec-samples, SHA-256, sample rate, channel layout, channel mode, samples, source signals or None where the analyzer does not decode it,
# source_skip, pcm_md5, source_pcm_md5, what the file is)
SAMPLES = [
    ("xll_51_16_192_768_0", "34441a4f2df89e086f67a7b0f72aa871e1cbb3b04b301470a7727038bb91b618", 192000, FIVE_ONE, "3/2", 12288, None,
     "5.1 at 192 kHz and 16 bits, two frequency bands, beside a 768 kbps core"),
    ("xll_51_16_192_768_1", "ff9067cf5685d38f6d20d607559b69f14b43d6c5a20fa8438bd8862ab98f375d", 192000, FIVE_ONE, "3/2", 12288, None,
     "5.1 at 192 kHz and 16 bits, two frequency bands and several channel sets, beside a 768 kbps core"),
    ("xll_51_24_48_768", "c0830af121ec78a8271d008999cc54b99843f17b9b33203bb9adbcbc3271d0a9", 48000, FIVE_ONE, "3/2", 3072, ("sine_24_48", SINES),
     "5.1 at 48 kHz and 24 bits beside a 768 kbps core"),
    ("xll_51_24_48_none", "c445bb746c6afc920761b55b00932053d64a96d3d08cd9cad4c759a892fae4cd", 48000, FIVE_ONE, None, 3072, ("noise_24_48", NOISE),
     "5.1 noise at 48 kHz and 24 bits without a core"),
    ("xll_71_24_48_768_0", "8d380d1323a6fff90a8885d65697217b1bbc4f2c027e30af870fa0dfa50f8eb3", 48000, SEVEN_ONE, "3/2", 3072, ("sine_24_48", SINES_SEVEN_ONE),
     "7.1 at 48 kHz and 24 bits beside a 768 kbps core, loud enough that the scaled core passes 24 bits"),
    ("xll_71_24_48_768_1", "267828d7db493d16a43d238a7e94c0c20ecd35426f11143683079e67bb2dab2b", 48000, SEVEN_ONE, "3/2", 3072, ("sine_24_48", SINES_SEVEN_ONE),
     "7.1 at 48 kHz and 24 bits in three channel sets with embedded downmixes, one of them with negative scales, beside a 768 kbps core"),
    ("xll_71_24_96_768", "d2911b34183f7379359cf914ee93228796894e0b0f0055e6ee5baefa4fd6a923", 96000, SEVEN_ONE, "3/2", 6144, ("sine_24_96", SINES_SEVEN_ONE),
     "7.1 at 96 kHz and 24 bits beside a 768 kbps core, loud enough that the scaled core passes 24 bits"),
    ("xll_x96_51_24_96_1509", "ac8de7e1f2875145aff90db2953f62fb4910e301d7fb48007eb3db0a36d09e90", 96000, FIVE_ONE, "3/2", 6144, None,
     "5.1 at 96 kHz and 24 bits coded against a 1509 kbps core with X96"),
    ("xll_xch_61_24_48_768", "ab29359bd0fbb958ce730496243aa082f4e8cdbd4cf058fe59867db130d755ad", 48000, SIX_ONE, "3/2", 3072, ("sine_24_48", SINES),
     "6.1 at 48 kHz and 24 bits beside a 768 kbps core with XCh"),
]

# pcm_md5 and source_pcm_md5 of the files the analyzer decodes.
MD5 = {
    "xll_51_24_48_768": ("25209026b9a27f47d6faa3ff5b4f0daf", "cee039063cf3224a97413542954f4d8b"),
    "xll_51_24_48_none": ("de40645e13272cdeb09e94d6a6100e8a", "c3b549494182d44c012897f596316ff9"),
    "xll_71_24_48_768_0": ("4e3513a58602ea8bb93660c6563d00e7", "acc5a604fd48ad6747902558446d23bc"),
    "xll_71_24_48_768_1": ("4e3513a58602ea8bb93660c6563d00e7", "acc5a604fd48ad6747902558446d23bc"),
    "xll_71_24_96_768": ("307bab8feed5bcf81d551eebd1fe126c", "39d4cfb4029ec06b0a69f57feda30674"),
    "xll_xch_61_24_48_768": ("0ec89e314b8a1120101a7bacfb3cc7b8", "25af60fbc2c54dfdb5ec99ec109953ec"),
}


SIX_ONE_CORE = ["front center", "front left", "front right", "side left", "side right", "back center", "LFE"]
HRA = "DTS-HD High Resolution Audio"

# name: (SHA-256, codec, sample rate, layout, first frame's offset, frame size, what the file holds)
LOSSY = {
    "core_51_24_48_768_0": ("95653e7d94307a9d467c28ae10883440dcc39f06ac79d7401b27eb422cd99009",
        "DTS", 48000, FIVE_ONE, 116, 1024, "a 5.1 core at 768 kbit/s"),
    "core_51_24_48_768_1": ("3b85a3bd2723c93e4c341403a45c111bc6777cfc6de890108938580f59886cc4",
        "DTS", 48000, FIVE_ONE, 116, 1024, "a second 5.1 core at 768 kbit/s"),
    "x96_51_24_96_1509": ("d4d4df6d83042799df124fe48d3465381c57f4f3b2483cb0fe8aa52ea403a9f5",
        "DTS 96/24", 96000, FIVE_ONE, 116, 2012, "a 5.1 core with X96"),
    "x96_xch_61_24_96_3840": ("3c68b08ca9809a589f6d5ad10cd75f1f6458bcef9ce5bbf97d9b0e2c3f9d4e7e",
        HRA, 96000, SIX_ONE, 140, 5120, "XCh in the core and X96 in the extension substream"),
    "x96_xxch_71_24_96_3840": ("c8c1ddabb3850f4ff3d25bbed94259a2b53c0336ce0f2b0185a65761f82346a2",
        HRA, 96000, SEVEN_ONE, 140, 5120, "XXCH and X96 in the extension substream"),
    "xbr_51_24_48_3840": ("72af29c81314deeab71cd798f38fde136a01f72a1d6c57d981278c82fe1d3f27",
        HRA, 48000, FIVE_ONE, 140, 5120, "XBR in the extension substream beside a 5.1 core"),
    "xbr_xch_61_24_48_3840": ("0ce33593cdf6914131f8b3eba664b215a6ce09ba66c444d6ce342301b214153e",
        HRA, 48000, SIX_ONE, 140, 5120, "XCh in the core and XBR in the extension substream"),
    "xbr_xxch_71_24_48_3840": ("b24e66db937a45b7ce522b773388d29492a88e83fc8680930be00c5987ac93a1",
        HRA, 48000, SEVEN_ONE, 140, 5120, "XXCH and XBR in the extension substream"),
    "xch_61_24_48_768": ("db7c44e47b3c01c57829ac9947a0e77aa93798475773e1f2fd74f99a607c48b7",
        "DTS-ES", 48000, SIX_ONE_CORE, 116, 1024, "a 6.1 core with XCh at 768 kbit/s"),
    "xxch_71_24_48_2046": ("aa9055e58c50a055ed730b280b48c29ee447ae46af71f7c1ba71c621c0e742a1",
        HRA, 48000, SEVEN_ONE, 140, 2728, "XXCH in the extension substream"),
}

LOSSY_FRAMES = 6  # of 512 samples at 48 kHz


def frames(data):
    """The units of the stream data chunk as (offset, length): a core frame with the extension substream after it, or either alone."""
    at = 0
    while data[at:at + 8] != b"STRMDATA":
        at += 16 + int.from_bytes(data[at + 8:at + 16], "big")
    end = at + 16 + int.from_bytes(data[at + 8:at + 16], "big")
    at += 16
    rows = []
    while at + 10 <= end:
        start = at
        if data[at:at + 4] == bytes.fromhex("7FFE8001"):
            at += ((int.from_bytes(data[at + 4:at + 9], "big") >> 12) & 0x3FFF) + 1
            if data[at:at + 4] != bytes.fromhex("64582025"):
                at = (at + 3) & ~3
        if data[at:at + 4] == bytes.fromhex("64582025"):
            head = int.from_bytes(data[at + 4:at + 12], "big")
            # UserDefinedBits (8), nExtSSIndex (2), bHeaderSizeType (1), then the header's and the substream's sizes, each one less (ETSI TS 102 114, 7.4.2).
            wide = (head >> 53) & 1
            bits = (12, 20) if wide else (8, 16)
            at += ((head >> (53 - bits[0] - bits[1])) & ((1 << bits[1]) - 1)) + 1
        if at == start:
            break
        rows.append([start, at - start])
    return rows


def source_md5(checkout, signals, layout):
    prefix, indexes = signals
    channels = []
    for speaker in sorted(layout, key=WAVE_ORDER.index):
        data = (checkout / "original" / f"{prefix}_{indexes[speaker]}.wav").read_bytes()
        at = data.index(b"data") + 8
        raw = data[at:at + int.from_bytes(data[at - 4:at], "little")]
        channels.append([int.from_bytes(raw[i:i + 3], "little", signed=True) for i in range(0, len(raw), 3)])
    out = array.array("i")
    for frame in zip(*channels):
        out.extend(frame)
    return hashlib.md5(out.tobytes()).hexdigest()


def lossy_manifest(name, length):
    _, codec, rate, layout, first, size, holds = LOSSY[name]
    skip = {"libdca": "libdca reads raw DTS only."}
    if codec == HRA:
        skip["ffprobe_bitrate"] = "ffprobe lists no bit rate for these files"
    return {
        "description": f"{holds[0].upper()}{holds[1:]}: {name}.dtshd of the dcadec project's test samples, released in public domain "
                       f"(github.com/foo86/dcadec-samples, commit {COMMIT}).",
        "length": length,
        "format": "DTS-HD",
        "frames": [[first + index * size, size] for index in range(LOSSY_FRAMES)],
        "gaps": [],
        "streams": [{"codec": codec, "sample_rate": rate, "channels": len(layout), "channel_mode": "3/2", "channel_layout": layout,
                     "samples": LOSSY_FRAMES * 512 * (rate // 48000), "is_vbr": False}],
        "fields": {},
        "findings": [],
        "crosscheck": {"ffprobe": True, "decode": True, "libdca": False, **({"ffprobe_bitrate": False} if "ffprobe_bitrate" in skip else {}), "skip": skip},
    }


def stem(name):
    return "external-dcadec-" + name.replace("_", "-")


MOVED_FROM = "xxch_71_24_48_2046"
MOVED = "derived-dcadec-xxch-71-24-48-2046-core"


def moved_into_core():
    """The six units of MOVED_FROM as raw core frames, each with the XXCH of its extension substream behind the core's data on a 4-byte boundary:
    FSIZE counts both, EXT_AUDIO_ID is 6 (XXCH) and EXT_AUDIO is set (ETSI TS 102 114, 5.4.1 and Table 5-1)."""
    data = (FOLDER / (stem(MOVED_FROM) + ".dtshd")).read_bytes()
    units = []
    for start, length in frames(data):
        unit = data[start:start + length]
        core = ((int.from_bytes(unit[4:9], "big") >> 12) & 0x3FFF) + 1
        component = unit[unit.index(bytes.fromhex("47004A03"), core):]
        frame = bytearray(unit[:core] + bytes(-core % 4) + component)
        bits = len(frame) * 8
        word = int.from_bytes(frame, "big")
        # FSIZE starts at bit 46, EXT_AUDIO_ID at bit 80 and EXT_AUDIO follows it.
        for at, width, value in ((46, 14, len(frame) - 1), (80, 3, 6), (83, 1, 1)):
            shift = bits - at - width
            word = (word & ~(((1 << width) - 1) << shift)) | (value << shift)
        units.append(word.to_bytes(len(frame), "big"))
    return units


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--sources", type=pathlib.Path)
    args = parser.parse_args()
    for name, sha256, rate, layout, mode, samples, signals, what in SAMPLES:
        file = stem(name)
        data = (FOLDER / (file + ".dtshd")).read_bytes()
        if hashlib.sha256(data).hexdigest() != sha256:
            sys.exit(f"{file}.dtshd is not {name}.dtshd of commit {COMMIT}")
        check = {"ffprobe": True, "decode": True, "libdca": False, "ffprobe_bitrate": False,
                 "skip": {"ffprobe_bitrate": "ffmpeg's lossless decoder sets the bit rate to 0 so ffprobe lists none", "libdca": "libdca reads raw DTS only."}}
        if signals:
            whole, source = MD5[name]
            skip = 1024 * rate // 48000
            if args.sources and source_md5(args.sources, signals, layout) != source:
                sys.exit(f"{name}: the signals do not have the MD5 {source}")
            check.update(pcm_md5=whole, source_pcm_md5=source, source_skip=skip)
        manifest = {
            "description": f"{what[0].upper()}{what[1:]}: {name}.dtshd of the dcadec project's test samples, released in public domain "
                           f"(github.com/foo86/dcadec-samples, commit {COMMIT}).",
            "length": len(data),
            "format": "DTS-HD",
            "frames": frames(data),
            "gaps": [],
            "streams": [{"codec": "DTS-HD Master Audio", "sample_rate": rate, "channels": len(layout), "channel_mode": mode, "channel_layout": layout,
                         "samples": samples, "is_vbr": True}],
            "fields": {},
            "findings": [],
            "crosscheck": check,
        }
        (FOLDER / (file + ".expected.json")).write_text(json.dumps(manifest, indent=1) + "\n", encoding="utf-8")
    for name, row in LOSSY.items():
        target = FOLDER / f"{stem(name)}.dtshd"
        data = target.read_bytes()
        if hashlib.sha256(data).hexdigest() != row[0]:
            sys.exit(f"{target.name} is not {name}.dtshd of commit {COMMIT}")
        text = json.dumps(lossy_manifest(name, len(data)), indent=1, ensure_ascii=False) + "\n"
        (FOLDER / f"{stem(name)}.expected.json").write_text(text, encoding="utf-8")
    units = moved_into_core()
    (FOLDER / (MOVED + ".dts")).write_bytes(b"".join(units))
    offsets = [sum(map(len, units[:index])) for index in range(len(units))]
    moved = {
        "description": f"{MOVED_FROM}.dtshd of the dcadec project's test samples, released in public domain (github.com/foo86/dcadec-samples, commit "
                       f"{COMMIT}), with the XXCH of its extension substream moved into the core frame, and the substream and the file's chunks left out.",
        "derived": {"from": stem(MOVED_FROM) + ".dtshd", "tool": "import_dcadec_dts_fixtures.py"},
        "length": sum(map(len, units)),
        "format": "DTS",
        "frames": [[offset, len(unit)] for offset, unit in zip(offsets, units)],
        "gaps": [],
        "streams": [{"codec": "DTS-ES", "sample_rate": 48000, "channels": 8, "channel_mode": "3/2",
                     "channel_layout": ["front center", "front left", "front right", "side left", "side right", "back left", "back right", "LFE"],
                     "samples": LOSSY_FRAMES * 512, "is_vbr": False}],
        "fields": {},
        "findings": [],
        "crosscheck": {"ffprobe": True, "decode": True, "libdca": False, "skip": {"libdca": "libdca 0.0.7 reads the core alone"}},
    }
    (FOLDER / (MOVED + ".expected.json")).write_text(json.dumps(moved, indent=1) + "\n", encoding="utf-8")
    print(f"{len(SAMPLES) + len(LOSSY) + 1} manifests written to {FOLDER}.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
