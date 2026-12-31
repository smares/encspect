#!/usr/bin/env python3
"""Records how FFmpeg and mpg123 trim a stream by a LAME tag, as the sample counts of their output (black box: only what the tools print and write).

Each case takes a committed LAME file (external-lame3101-cbr.mp3, LAME 3.101: 78 frames of 1152 samples, delay 576, padding 1080), changes the bytes the case names (the
tag CRC is computed again unless the case breaks it) and decodes the result with both tools. A case passes when the counts equal what the script states. The
statements are observations about those versions, scoped to this file; the analyzer's gapless figures (docs/formats/mpeg-audio.md) do not depend on them except
the first, which is what the report's "Sample Count" follows.

    python3 -I scripts/fixtures/crosscheck_mpeg_gapless.py
"""

import pathlib
import struct
import subprocess
import sys
import tempfile

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))

import tool_versions  # noqa: E402
import vbr_tags  # noqa: E402

SOURCE = pathlib.Path(__file__).resolve().parents[2] / "tests" / "fixtures" / "mpeg-audio" / "layer3" / "external-lame3101-cbr.mp3"
FRAMES = 78
SAMPLES = FRAMES * 1152
INFO = 36  # the Info header in an MPEG-1 stereo frame
TAG = INFO + 8 + 4 + 4 + 100 + 4  # after the flags, the frame and byte counts, the TOC and the quality
DECODER_DELAY = 529


def patched(data, encoder=None, delay=None, padding=None, keep_crc=False):
    b = bytearray(data)
    if encoder is not None:
        b[TAG : TAG + len(encoder)] = encoder
    old_delay = (b[TAG + 21] << 4) | (b[TAG + 22] >> 4)
    old_padding = ((b[TAG + 22] & 15) << 8) | b[TAG + 23]
    d = old_delay if delay is None else delay
    p = old_padding if padding is None else padding
    b[TAG + 21], b[TAG + 22], b[TAG + 23] = d >> 4, ((d & 15) << 4) | (p >> 8), p & 255
    if not keep_crc:
        b[TAG + 34 : TAG + 36] = struct.pack(">H", vbr_tags.crc16(bytes(b[: TAG + 34])))
    return bytes(b)


def counts(data):
    with tempfile.TemporaryDirectory() as folder:
        path = pathlib.Path(folder) / "case.mp3"
        path.write_bytes(data)
        ffmpeg = subprocess.run(["ffmpeg", "-v", "error", "-i", str(path), "-f", "s16le", "-"], capture_output=True, check=True).stdout
        mpg123 = subprocess.run(["mpg123", "-q", "-s", str(path)], capture_output=True, check=True).stdout
    return len(ffmpeg) // 4, len(mpg123) // 4


def main():
    tool_versions.require("ffmpeg", "mpg123")
    data = SOURCE.read_bytes()
    assert data[INFO : INFO + 4] == b"Info" and data[TAG : TAG + 9] == b"LAME3.101"
    trimmed = SAMPLES - 576 - 1080
    cases = [
        # Both tools drop the delay and the padding the tag states (the 529 samples of their decoders' own delay are inside the figures).
        ("the file as written", data, (trimmed, trimmed)),
        # Delay plus 529 at the start and the padding less 529 (not below 0) at the end, whatever the figures.
        ("delay 100, padding 200", patched(data, delay=100, padding=200), (SAMPLES - 100 - DECODER_DELAY,) * 2),
        ("delay 600, padding 400", patched(data, delay=600, padding=400), (SAMPLES - 600 - DECODER_DELAY,) * 2),
        ("delay 100, padding 1000", patched(data, delay=100, padding=1000), (SAMPLES - 100 - DECODER_DELAY - (1000 - DECODER_DELAY),) * 2),
        ("delay 1000, padding 0", patched(data, delay=1000, padding=0), (SAMPLES - 1000 - DECODER_DELAY,) * 2),
        # The tag alone, with zero delay and padding, still drops the decoders' 529 samples.
        ("delay 0, padding 0", patched(data, delay=0, padding=0), (SAMPLES - DECODER_DELAY,) * 2),
        # A tag CRC that fails does not stop either tool from trimming.
        ("delay 100, padding 200, tag CRC wrong", patched(data, delay=100, padding=200, keep_crc=True), (SAMPLES - 100 - DECODER_DELAY,) * 2),
        # FFmpeg trims for encoder strings that start "LAME", "Lavf" or "Lavc" and not for the three others tried; mpg123 trims for all of them.
        ("encoder string Lavf", patched(data, encoder=b"Lavf\0\0\0\0\0"), (trimmed, trimmed)),
        ("encoder string Lavc60.31", patched(data, encoder=b"Lavc60.31"), (trimmed, trimmed)),
        ("encoder string LAMEH5.24", patched(data, encoder=b"LAMEH5.24"), (trimmed, trimmed)),
        ("encoder string XXXX3.101", patched(data, encoder=b"XXXX3.101"), (SAMPLES, trimmed)),
        ("encoder string lame3.101", patched(data, encoder=b"lame3.101"), (SAMPLES, trimmed)),
        ("encoder string L3.99a12", patched(data, encoder=b"L3.99a12\0"), (SAMPLES, trimmed)),
    ]
    failed = 0
    for name, case, expected in cases:
        found = counts(case)
        ok = found == expected
        failed += not ok
        print(f"{'ok  ' if ok else 'FAIL'} {name}: ffmpeg {found[0]}, mpg123 {found[1]} samples" + ("" if ok else f" (expected {expected[0]} and {expected[1]})"))
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
