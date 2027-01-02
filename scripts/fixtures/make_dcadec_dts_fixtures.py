#!/usr/bin/env python3
"""Writes the DTS fixtures of the dcadec-samples set into tests/fixtures/dts (dcadec-*.dtshd): ten lossy .dtshd files of about 3,072 samples at 48 kHz
with a core, 96/24, XBR, XCh and XXCH, alone and together. The set (github.com/foo86/dcadec-samples, pinned below) says of itself: "Sample files
for dcadec project test suite, released in public domain." It also holds one reference WAV per channel, which crosscheck_dts_pcm.py compares the
analyzer's PCM with. Who made the references of the lossy files is not stated. FFmpeg's FATE suite has the same files.

The manifests are worked out here from the set's names and the files' chunk layout, not by the analyzer.

    python3 scripts/fixtures/make_dcadec_dts_fixtures.py --manifests-only

rewrites the manifests from the committed files without downloading.
"""

import json
import pathlib
import sys

import downloads

OUT = pathlib.Path(__file__).resolve().parents[2] / "tests" / "fixtures" / "dts"
COMMIT = "8665d5718888f2b9192516f86014cc3642ed653a"
URL = "https://raw.githubusercontent.com/foo86/dcadec-samples/" + COMMIT + "/"
MIRROR = "mirrors/samples/dcadec-samples/"

FC, FL, FR, BL, BR, SL, SR, BC, LFE = ("front center", "front left", "front right", "back left", "back right", "side left", "side right",
                                       "back center", "LFE")
FIVE_ONE = [FC, FL, FR, BL, BR, LFE]
SIX_ONE = [FC, FL, FR, SL, SR, LFE, BC]
SIX_ONE_CORE = [FC, FL, FR, SL, SR, BC, LFE]
SEVEN_ONE = [FC, FL, FR, LFE, BL, BR, SL, SR]
HRA = "DTS-HD High Resolution Audio"

# name: (SHA-256, codec, sample rate, layout, first frame's offset, frame size, what the file holds)
FILES = {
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

FRAMES = 6  # of 512 samples at 48 kHz


def address(path):
    return [URL + path, downloads.private(MIRROR + path)]


def manifest(name, length):
    _, codec, rate, layout, first, size, holds = FILES[name]
    skip = {"libdca": "libdca reads raw DTS only."}
    if codec == HRA:
        skip["ffprobe_bitrate"] = "ffprobe lists no bit rate for these files"
    return {
        "description": f"From the public-domain dcadec-samples set: {holds}.",
        "length": length,
        "format": "DTS-HD",
        "frames": [[first + index * size, size] for index in range(FRAMES)],
        "gaps": [],
        "streams": [{"codec": codec, "sample_rate": rate, "channels": len(layout), "channel_mode": "3/2", "channel_layout": layout,
                     "samples": FRAMES * 512 * (rate // 48000), "is_vbr": False}],
        "fields": {},
        "findings": [],
        "crosscheck": {"ffprobe": True, "decode": True, "libdca": False, **({"ffprobe_bitrate": False} if "ffprobe_bitrate" in skip else {}), "skip": skip},
    }


def main():
    only_manifests = "--manifests-only" in sys.argv
    for name, row in FILES.items():
        target = OUT / f"dcadec-{name}.dtshd"
        if not only_manifests:
            downloads.fetch(address(f"{name}.dtshd"), row[0], target)
        result = manifest(name, target.stat().st_size)
        (OUT / f"dcadec-{name}.expected.json").write_text(json.dumps(result, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
    print(f"{len(FILES)} manifests written to {OUT}.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
