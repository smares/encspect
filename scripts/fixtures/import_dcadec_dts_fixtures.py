#!/usr/bin/env python3
"""Writes the manifests of the DTS-HD Master Audio files in tests/fixtures/dts/dcadec, the lossless samples of the dcadec project's test suite
(github.com/foo86/dcadec-samples, commit 8665d5718888f2b9192516f86014cc3642ed653a; its README: "Sample files for dcadec project test suite, released in public
domain."). The files are committed as published, under another name; each is checked against its SHA-256 here.

The samples come with the signals they were encoded from (original/*.wav): every channel of every file is one of them bit for bit, so a decoder's output is known
input. "source_pcm_md5" is the MD5 of those signals, interleaved in the WAVE channel order as 32-bit integers, which the decoded samples must have from
"source_skip" on (the encoder's delay); "pcm_md5" is that of the whole decoded output, which FFmpeg gives too (crosscheck_dts_fixtures.py).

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
    ("xll_51_16_192_768_0", "34441a4f2df89e086f67a7b0f72aa871e1cbb3b04b301470a7727038bb91b618", 192000, FIVE_ONE, "3/2", 12288, ("sine_16_192", SINES),
     "5.1 at 192 kHz and 16 bits, two frequency bands, beside a 768 kbps core"),
    ("xll_51_16_192_768_1", "ff9067cf5685d38f6d20d607559b69f14b43d6c5a20fa8438bd8862ab98f375d", 192000, FIVE_ONE, "3/2", 12288, ("sine_16_192", SINES),
     "5.1 at 192 kHz and 16 bits, two frequency bands and two channel sets with an embedded downmix, beside a 768 kbps core"),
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
    "xll_51_16_192_768_0": ("b776e981162fa4ae8718875a3b3dc6f8", "92431061d0817f54fbebd628243370a3"),
    "xll_51_16_192_768_1": ("b776e981162fa4ae8718875a3b3dc6f8", "92431061d0817f54fbebd628243370a3"),
    "xll_51_24_48_768": ("25209026b9a27f47d6faa3ff5b4f0daf", "cee039063cf3224a97413542954f4d8b"),
    "xll_51_24_48_none": ("de40645e13272cdeb09e94d6a6100e8a", "c3b549494182d44c012897f596316ff9"),
    "xll_71_24_48_768_0": ("4e3513a58602ea8bb93660c6563d00e7", "acc5a604fd48ad6747902558446d23bc"),
    "xll_71_24_48_768_1": ("4e3513a58602ea8bb93660c6563d00e7", "acc5a604fd48ad6747902558446d23bc"),
    "xll_71_24_96_768": ("307bab8feed5bcf81d551eebd1fe126c", "39d4cfb4029ec06b0a69f57feda30674"),
    "xll_xch_61_24_48_768": ("0ec89e314b8a1120101a7bacfb3cc7b8", "25af60fbc2c54dfdb5ec99ec109953ec"),
}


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
        # The sample width of the format chunk: 2 or 3 bytes.
        width = int.from_bytes(data[data.index(b"fmt ") + 22:][:2], "little") // 8
        at = data.index(b"data") + 8
        raw = data[at:at + int.from_bytes(data[at - 4:at], "little")]
        channels.append([int.from_bytes(raw[i:i + width], "little", signed=True) for i in range(0, len(raw), width)])
    out = array.array("i")
    for frame in zip(*channels):
        out.extend(frame)
    return hashlib.md5(out.tobytes()).hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--sources", type=pathlib.Path)
    args = parser.parse_args()
    for name, sha256, rate, layout, mode, samples, signals, what in SAMPLES:
        stem = "external-dcadec-" + name.replace("_", "-")
        data = (FOLDER / (stem + ".dtshd")).read_bytes()
        if hashlib.sha256(data).hexdigest() != sha256:
            sys.exit(f"{stem}.dtshd is not {name}.dtshd of commit {COMMIT}")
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
        (FOLDER / (stem + ".expected.json")).write_text(json.dumps(manifest, indent=1) + "\n", encoding="utf-8")
    print(f"{len(SAMPLES)} manifests written to {FOLDER}.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
