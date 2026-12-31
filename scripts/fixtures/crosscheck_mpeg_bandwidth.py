"""Checks the Layer III "Coded Bandwidth" and "Intensity Stereo Bound" of every committed MPEG fixture report against minimp3.

minimp3's Huffman loop, patched to record where it ends (minimp3_coded.py), gives each granule's and channel's coded lines; the band widths it used place
a short block's lines on the 576-line scale (a line of window w in a band of width n at index i is at 3 * (start of the band / 3 + i)), and a frame's
bandwidth is the highest of its granules' edges, 576ths of half the sample rate, rounded half to even. The report's series must equal that at every frame it
has a value for.

The intensity stereo bound is the lowest of the granules' first bands that minimp3's L3_stereo_process takes the intensity branch for (patched to record them),
at 576ths of half the sample rate, half to even; the series has a point at a frame exactly where one does.

    python3 -I scripts/fixtures/crosscheck_mpeg_bandwidth.py [file.mp3 ...]
"""

import json
import pathlib
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))

import minimp3_coded  # noqa: E402

import mediainfo_tool

# Files whose frames minimp3 reads differently from the specification, each with the reason and the offsets of the frames that differ (pinned: a frame that differs and is not
# listed fails the run, and so does a listed frame that agrees).
EXPLAINED = {
    "side-info-long-blocks.mp3": ("the private bits are 111, which minimp3 reads as scfsi bits of the first granule, so its Huffman data of the second channel start 35 bits early", [1253]),
    "intensity-mixed-windows.mp3": ("the right channel's windows of a mixed block end in different short bands; the analyzer takes the intensity stereo bound per window as ISO/IEC 11172-3 2.4.3.4.9.3 and ISO/IEC 13818-3 2.4.3.2 require, minimp3 takes one bound for the block", [0, 417]),
    "derived-nero-rom-mp3pro-cbr64-count1-signs-past-part2-3-length.mp3": ("the last count1 quadruple of the second channel of frame 300 has its code word inside part2_3_length and 2 of its 3 sign bits beyond it; ISO/IEC 11172-3 2.4.2.7 ends the granule's Huffman data at part2_3_length and 2.4.3.4.6 says nothing of a quadruple that crosses it; minimp3 reads the sign bits from beyond the granule and counts the quadruple's lines, the analyzer drops the quadruple (as the outputs of FFmpeg 6.1.1 and libmad on this file show), so its coded bandwidth of that frame is 9,685 Hz against minimp3's 9,762 Hz", [63718]),
    "intensity-mixed-windows-mpeg2.mp3": ("the right channel's windows of a mixed block end in different short bands; the analyzer takes the intensity stereo bound per window as ISO/IEC 11172-3 2.4.3.4.9.3 and ISO/IEC 13818-3 2.4.3.2 require, minimp3 takes one bound for the block", [0, 208, 417, 626]),
    "built-mp3hd-block-types-st48.mp3": ("a crafted intensity stereo frame whose channels have different block types (short and stop), which ISO/IEC 11172-3 2.4.2.7 does not allow in joint stereo; the analyzer and minimp3 take the bound from different band layouts", [12482]),
    "built-mp3hd-no-mode-field-st32.mp3": ("a crafted frame in stereo mode whose mode extension says intensity stereo, which ISO/IEC 11172-3 2.4.2.3 gives a meaning in joint stereo only; minimp3 applies it, the analyzer does not", [6055]),
    "built-mp3hd-no-stuffing-st48.mp3": ("a crafted frame in stereo mode whose mode extension says intensity stereo, which ISO/IEC 11172-3 2.4.2.3 gives a meaning in joint stereo only; minimp3 applies it, the analyzer does not", [12330]),
}

FIXTURES = pathlib.Path(__file__).resolve().parents[2] / "tests" / "fixtures" / "mpeg-audio"


def top(granule):
    end = granule["end"]
    if end <= 0:
        return 0
    widths = granule["widths"]
    if granule["block_type"] != 2:
        return min(end, 576)
    long_lines = sum(widths[: granule["long_bands"]])
    if end <= long_lines:
        return end
    result, window_start, entry = long_lines, long_lines // 3, long_lines
    band = granule["long_bands"]
    while band + 2 < len(widths) and widths[band] != 0:
        width = widths[band]
        for window in range(3):
            start = entry + window * width
            if end > start:
                result = max(result, 3 * (window_start + min(width, end - start)))
        entry += 3 * width
        window_start += width
        band += 3
    return min(result, 576)


# The MP3 files left out, each with the reason: a file with no committed report, or with no "Coded Bandwidth" series (no frame of the file is decoded). A listed file that is compared, a name that is
# no fixture and an unlisted file that is left out fail the run.
NOT_COMPARED = {
    **{f"elements-{name}.mp3": "built MP3 Surround elements in silent frames, with a decode golden and no committed report" for name in ("configurations", "every-code", "invalid", "missing")},
    "external-lame-crc-crc-changed.mp3": "a damaged-units fixture (the CRC of one frame changed) with a decode golden and a measure golden, and no committed report",
    **{name: "no chain of frames follows any header, so no frame is decoded and the report has no coded bandwidth (the NO_STREAM list of crosscheck_mpeg_pcm.py)" for name in (
        "free-format-period-4.mp3", "free-format-weak-chain.mp3", "free-format-weak-chain-layer2.mp3", "lone-frame-invalid-side-info.mp3", "no-frames.mp3", "protected-weak-chain.mp3",
        "unprotected-weak-chain-layer3.mp3")},
}


def half_even(numerator, denominator):
    quotient, remainder = divmod(numerator, denominator)
    if remainder * 2 > denominator or (remainder * 2 == denominator and quotient % 2):
        quotient += 1
    return quotient


def main(argv):
    binary = minimp3_coded.build()
    files = [pathlib.Path(a) for a in argv] or sorted(FIXTURES.rglob("*.mp3"))
    compared = compared_bounds = failed = 0
    left_out = set()
    for path in files:
        report = path.with_suffix(".report.json")
        series = []
        if report.exists():
            streams = mediainfo_tool.plain(json.loads(report.read_text()))[0]["streams"]
            series = [s for stream in streams for s in stream["series"] if s["name"] == "Coded Bandwidth"]
        if not series:
            left_out.add(path.name)
            if path.name not in NOT_COMPARED:
                failed += 1
                print(f"FAIL {path.name}: no report or no Coded Bandwidth series, and the file is not in NOT_COMPARED")
            continue
        if path.name in NOT_COMPARED:
            failed += 1
            print(f"FAIL {path.name}: it has a Coded Bandwidth series, so its NOT_COMPARED entry is not needed: remove it")
            continue
        values = {x: v for s in series for x, v in zip(s["x"], s["values"])}
        mismatches = []
        bounds = {}
        for s in streams:
            for series_ in s["series"]:
                if series_["name"] == "Intensity Stereo Bound":
                    bounds.update(zip(series_["x"], series_["values"]))
        frames = minimp3_coded.run(binary, path)
        for frame in frames:
            if frame["offset"] not in values or not frame["granules"]:
                continue
            expected = half_even(max(top(g) for g in frame["granules"]) * frame["hz"], 1152)
            compared += 1
            if values[frame["offset"]] != expected:
                mismatches.append((frame["offset"], f"frame at {frame['offset']}: {values[frame['offset']]} Hz, minimp3 gives {expected}"))
        for frame in frames:
            if frame["offset"] not in values or not frame["granules"]:
                continue
            starts = [i for i in frame["intensity"] if i >= 0]
            expected = half_even(min(starts) * frame["hz"], 1152) if starts else None
            compared_bounds += 1
            if bounds.get(frame["offset"]) != expected:
                mismatches.append((frame["offset"], f"frame at {frame['offset']}: intensity stereo bound {bounds.get(frame['offset'])} Hz, minimp3 gives {expected}"))
        offsets = sorted({offset for offset, _ in mismatches})
        if path.name in EXPLAINED:
            reason, listed = EXPLAINED[path.name]
            if not mismatches:
                failed += 1
                print(f"FAIL {path.name}: minimp3 agrees with the analyzer in every frame, so its EXPLAINED entry is not needed: remove it")
            elif offsets != listed:
                failed += 1
                print(f"FAIL {path.name}: the frames that differ are at {offsets}, the entry lists {listed}")
            else:
                print(f"ok   {path.name}: {len(offsets)} frames differ, as listed: {reason}")
        elif mismatches:
            failed += 1
            print(f"FAIL {path.name}: {len(mismatches)} frames differ; the first: {mismatches[0][1]}")
    if not argv:
        for name in sorted(set(NOT_COMPARED) - left_out):
            failed += 1
            print(f"FAIL {name}: listed in NOT_COMPARED, and it is compared or no fixture: remove it")
    print(f"{compared} frames compared for the coded bandwidth, {compared_bounds} for the intensity stereo bound, {failed} files failed")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
