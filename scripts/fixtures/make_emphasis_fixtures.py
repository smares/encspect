#!/usr/bin/env python3
"""Writes the MPEG audio fixtures of tests/fixtures/mpeg-audio/emphasis, which test the de-emphasis the decoder applies (docs/formats/mpeg-audio.md, "Decoding").

    python3 scripts/fixtures/make_emphasis_fixtures.py

The hand-built ones are Layer I streams whose twelve samples of one subband are all the same value in a run of frames, which the synthesis filterbank turns into a steady tone: a constant
subband sample makes the output repeat every 64 samples, and an odd subband k passes the line at (k + 1) * sample rate / 64 (found by decoding, not from a specification),
with eight subbands (1, 5, 9 to 29) one after the other (a stepped sweep from 1.4 kHz at 44.1 kHz to 20.7 kHz). The
streams of each set differ in the header's emphasis field only, so the decoded PCM of the "none" stream is what the others are de-emphasized from:

    layer1-steps-44k-{none,5015,j17,reserved}.mp1   MPEG-1, mono, 44,100 Hz, 96 kbps, the emphasis field the name gives in every frame;
    layer1-steps-44k-changes.mp1                    the same, the field changing every 5 frames through none, 50/15 µs, CCITT J.17 and the reserved value (a tone lasts 6 frames, so the changes fall inside tones);
    layer1-steps-16k-{none,5015,j17}.mp1            MPEG-2, mono, 16,000 Hz, 64 kbps;
    layer1-steps-32k-stereo-{none,5015}.mp1         MPEG-1, stereo, 32,000 Hz, 128 kbps, the right channel's tone one subband above the left's;
    layer1-steps-32k-switch-{none,j17}.mp1          MPEG-1, 32,000 Hz, 128 kbps, stereo frames with mono frames in the middle of the stream;
    layer1-steps-44k-gap-{none,j17}.mp1             the 44.1 kHz mono set with 300 bytes of junk inside a tone;
    layer1-steps-44k-crc-{none,j17}.mp1             the 44.1 kHz mono set with CRC-16 and a wrong CRC in one frame.

The derived ones are encoder-written files with the field of every frame's header set (bits 1 and 0 of header byte 3, which an unprotected frame's CRC does not cover): LAME 3.100's
Layer III at 44.1 kHz (50/15 µs), LAME's MPEG-2.5 Layer III at 8 kHz (CCITT J.17) and TwoLAME's Layer II at 48 kHz (50/15 µs). The decoded PCM of each is the source's de-emphasized,
which the tests check against a reference filter. The script uses only the standard library and the shared helpers, and is deterministic, so CI reruns it and fails when the
committed files differ.
"""

import hashlib
import json
import pathlib
import sys

import make_mpeg_fixtures as mpeg
import mpeg_audio_layers
from make_mpeg_fixtures import Fixture, Frame, Layer1Audio, cbr_padding, junk

ROOT = pathlib.Path(__file__).resolve().parents[2]
SOURCES = ROOT / "tests" / "fixtures" / "mpeg-audio"
OUT = SOURCES / "emphasis"

NONE, MICROSECONDS_5015, RESERVED, J17 = 0, 1, 2, 3
FIELD_NAMES = {NONE: "none", MICROSECONDS_5015: "50/15 µs", RESERVED: "the reserved value", J17: "CCITT J.17"}
SEGMENT = 6
STEP = 4
# Eight bits a sample, scalefactor index 18 (a sixth of full scale for a value of 100): tones that stay well inside the range of a 16-bit output (no de-emphasis raises a frequency).
ALLOCATION = 7
VALUE = 100
SCALEFACTOR = 18


class EmphasisFixture(Fixture):
    out = OUT


def steps(name, description, count_of_tones, version, rate, bitrate, mode, emphasis_of, protected=False, bad_crc_frame=None, gap_after=None):
    """A Layer I stream of count_of_tones tones in turn, SEGMENT frames each; emphasis_of(frame index) is the header's emphasis field, mode a channel mode or a function of
    the frame index. A frame can be protected (CRC-16), one of them with a wrong CRC, and 300 bytes of junk can follow a frame."""
    f = EmphasisFixture(name, ".mp1", description)
    frames_total = count_of_tones * SEGMENT
    padding = cbr_padding(frames_total, bitrate, rate, layer=1)
    frames = []
    for i in range(frames_total):
        frame_mode = mode(i) if callable(mode) else mode
        channels = 1 if frame_mode == "Mono" else 2
        subband = STEP * (i // SEGMENT) + 1
        allocation = [[0] * 32 for _ in range(channels)]
        values = {}
        for ch in range(channels):
            sb = subband + ch
            allocation[ch][sb] = ALLOCATION
            values[(ch, sb)] = VALUE
        scalefactors = {(ch, subband + ch): SCALEFACTOR for ch in range(channels)}
        frames.append(Frame(version=version, layer=1, bitrate=bitrate, rate=rate, mode=frame_mode, padding=padding[i], emphasis=emphasis_of(i),
                            protected=protected, bad_crc=(i == bad_crc_frame), payload=Layer1Audio(allocation, scalefactors, values=values)))
    if gap_after is None:
        f.add_frames(frames)
    else:
        f.add_frames(frames[:gap_after])
        f.gap(junk(300, 31))
        f.add_frames(frames[gap_after:])
    return f


def hand_built():
    sets = [
        ("layer1-steps-44k", "MPEG-1 Layer I mono at 44,100 Hz and 96 kbps", "1", 44100, 96, "Mono", [NONE, MICROSECONDS_5015, J17, RESERVED], 8),
        ("layer1-steps-16k", "MPEG-2 Layer I mono at 16,000 Hz and 64 kbps", "2", 16000, 64, "Mono", [NONE, MICROSECONDS_5015, J17], 8),
        ("layer1-steps-32k-stereo", "MPEG-1 Layer I stereo at 32,000 Hz and 128 kbps", "1", 32000, 128, "Stereo", [NONE, MICROSECONDS_5015], 8),
    ]
    labels = {NONE: "none", MICROSECONDS_5015: "5015", RESERVED: "reserved", J17: "j17"}
    fixtures = []
    for stem, what, version, rate, bitrate, mode, fields, tones in sets:
        for field in fields:
            fixtures.append(steps(
                f"{stem}-{labels[field]}",
                f"{what}: {tones} steady tones in turn, {SEGMENT} frames each, at (subband + 1) * rate / 64 for every fourth subband from 1 (Layer I samples of one subband all equal), with the emphasis field "
                f"of every header set to {FIELD_NAMES[field]}. The streams of the set differ in that field only, so the decoder's output for the others is the "
                f"de-emphasized output of the one with none.",
                tones, version, rate, bitrate, mode, lambda i, field=field: field))
    cycle = [NONE, MICROSECONDS_5015, J17, RESERVED]
    for f in fixtures:
        if f.name.endswith("-reserved"):
            f.finding("mpeg-audio.emphasis-reserved", "48 frames use the reserved emphasis value")
    fixtures.append(steps(
        "layer1-steps-44k-changes",
        "MPEG-1 Layer I mono at 44,100 Hz and 96 kbps: 8 steady tones in turn, 6 frames each, with the emphasis field changing every 5 frames through none, 50/15 µs, CCITT J.17 and "
        "the reserved value, so the changes fall inside tones. The decoder's filter starts from rest at each change.",
        8, "1", 44100, 96, "Mono", lambda i: cycle[(i // 5) % 4]).finding("mpeg-audio.emphasis-reserved", "10 frames use the reserved emphasis value"))
    for field, label in [(NONE, "none"), (J17, "j17")]:
        fixtures.append(steps(
            f"layer1-steps-32k-switch-{label}",
            f"MPEG-1 Layer I at 32,000 Hz and 128 kbps: 4 steady tones in turn, 6 frames each, stereo in the first 6 frames and the last 6 and mono in the 12 between (the mono frames come out in "
            f"both channels), with the emphasis field of every header set to {FIELD_NAMES[field]}. The two streams differ in that field only; the decoder's filter of each channel goes on across the switches.",
            4, "1", 32000, 128, lambda i: "Mono" if 6 <= i < 18 else "Stereo", lambda i, field=field: field).finding("mpeg-audio.channel-mode-changed", "Mono"))
        fixtures.append(steps(
            f"layer1-steps-44k-gap-{label}",
            f"MPEG-1 Layer I mono at 44,100 Hz and 96 kbps: 8 steady tones in turn, 6 frames each, with 300 bytes of junk after the 21st frame (inside a tone), so the decoder resets and withholds "
            f"the samples after the gap, with the emphasis field of every header set to {FIELD_NAMES[field]}. The two streams differ in that field only; the decoder's filter has run over the withheld samples.",
            8, "1", 44100, 96, "Mono", lambda i, field=field: field, gap_after=21).finding("mpeg-audio.sync-lost", "300 bytes"))
        fixtures.append(steps(
            f"layer1-steps-44k-crc-{label}",
            f"MPEG-1 Layer I mono at 44,100 Hz and 96 kbps, CRC-16 protected: 8 steady tones in turn, 6 frames each, the CRC of the 21st frame wrong, with the emphasis field of every header "
            f"set to {FIELD_NAMES[field]}. The two streams differ in that field only; the unit is decoded and written and the filter goes on through it.",
            8, "1", 44100, 96, "Mono", lambda i, field=field: field, protected=True, bad_crc_frame=20).finding("mpeg-audio.crc-mismatch", "1 frame"))
    return fixtures


# Fixtures made from an encoder-written file by setting the emphasis field of every frame.
DERIVED = [
    dict(name="derived-lame-cbr128-no-info-5015", source="external-lame-cbr128-no-info", emphasis=MICROSECONDS_5015,
         description="LAME 3.100 Layer III stereo at 44,100 Hz (the 440 and 660 Hz tone of external-lame-cbr128-no-info) with the emphasis field of every frame set to 50/15 µs."),
    dict(name="derived-lame-mpeg25-mono-j17", source="external-lame-mpeg25-mono", emphasis=J17,
         description="LAME Layer III mono at 8,000 Hz (MPEG-2.5, external-lame-mpeg25-mono) with the emphasis field of every frame set to CCITT J.17."),
    dict(name="derived-twolame-192-stereo-5015", source="external-twolame-192-stereo", emphasis=MICROSECONDS_5015, extension=".mp2",
         description="TwoLAME Layer II stereo at 48,000 Hz (the 0.5 s tone of external-twolame-192-stereo) with the emphasis field of every frame set to 50/15 µs."),
]

EMPHASIS_NAMES = {NONE: "None", MICROSECONDS_5015: "50/15 µs", RESERVED: "Reserved", J17: "CCITT J.17"}


def derive(spec):
    extension = spec.get("extension", ".mp3")
    source = mpeg_audio_layers.find(spec["source"] + extension)
    manifest = json.loads(mpeg_audio_layers.find(spec["source"] + ".expected.json").read_text(encoding="utf-8"))
    data = bytearray(source.read_bytes())
    for offset, _ in manifest["ffprobe_packets"]:
        assert data[offset + 1] & 1, "a protected frame's CRC covers the emphasis field"
        data[offset + 3] = (data[offset + 3] & ~3 & 0xFF) | spec["emphasis"]
    encoder = {key: value for key, value in manifest["encoder"].items() if key not in ("command", "signal")}
    encoder["tool"] = " ".join(manifest["encoder"]["command"]) + " (the source file's encoder)"
    encoder["emphasis"] = EMPHASIS_NAMES[spec["emphasis"]]
    result = dict(manifest, description=spec["description"], crosscheck=False, encoder=encoder)
    result["derived"] = {"from": spec["source"] + extension, "sha256": hashlib.sha256(source.read_bytes()).hexdigest(),
                         "note": "Not an encoder's output: the source file with the emphasis field of every frame's header changed.",
                         "changes": [f"every frame listed in ffprobe_packets: emphasis field set to {FIELD_NAMES[spec['emphasis']]}"]}
    for key in ("mp3guessenc_guess", "mp3guessenc_encoder_string"):
        result.pop(key, None)
    return bytes(data), result, extension


def main():
    OUT.mkdir(parents=True, exist_ok=True)
    for path in OUT.glob("*"):
        if path.name.endswith((".report.json", ".decode.json", ".measure.json")) or path.name in ("golden-changes.json", "README.md"):
            continue
        path.unlink()
    for f in hand_built():
        f.write()
    for spec in DERIVED:
        data, result, extension = derive(spec)
        (OUT / f"{spec['name']}{extension}").write_bytes(data)
        (OUT / f"{spec['name']}.expected.json").write_text(json.dumps(result, indent=1, ensure_ascii=False) + "\n", encoding="utf-8", newline="\n")
    print(f"Wrote {len(list(OUT.glob('*.expected.json')))} fixtures to {OUT}", file=sys.stderr)


if __name__ == "__main__":
    main()
