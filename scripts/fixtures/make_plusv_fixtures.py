#!/usr/bin/env python3
"""Writes the hand-built MP3+V fixtures of tests/fixtures/mpeg-audio/mp3v, each with its manifest.

    python3 scripts/fixtures/make_plusv_fixtures.py

The blocks are written from values by plusv_blocks.py and placed in silent Layer III frames without a bit reservoir, so that a frame's ancillary bytes are exactly
what the fixture says. The script uses only the standard library and the shared helpers, and is deterministic, so CI reruns it and fails when the committed
files differ. The fixtures the programs wrote are plusv_tool.py's.
"""

import pathlib

import make_mpeg_fixtures as mpeg
import plusv_blocks as blocks
import plusv_manifest

OUT = pathlib.Path(__file__).resolve().parents[2] / "tests" / "fixtures" / "mpeg-audio" / "mp3v"
PREFIX = "handbuilt-plusv-"


class Writer:
    """The frames of one stream of PlusV frames: the settings the last fat block gave and the counter of the next lean block."""

    def __init__(self, step=0, bands=6, channels=2, short=0):
        self.step, self.bands, self.channels, self.short = step, bands, channels, short
        self.counter = 1

    @property
    def blocks(self):
        return 3 if self.short else 2

    def silent(self):
        return [[0] * self.bands for _ in range(self.channels)]

    def fat(self, sines=None, sine_levels=None, noise=None, **kwargs):
        sines = sines or {}
        levels = sine_levels or [{s: 30 for s in sines}] * self.channels
        self.counter = 1
        return blocks.fat(self.bands, self.step, self.channels, self.short, sines=sines, sine_levels=levels, noise=noise or self.silent(), **kwargs)

    def lean(self, sines=None, sine_diffs=None, noise_diffs=None, **kwargs):
        sines = sines or {}
        diffs = sine_diffs or [{s: 0 for s in sines}] * self.channels
        data = blocks.lean(self.counter, self.step, sines=sines, sine_diffs=diffs, noise_diffs=noise_diffs or self.silent(), **kwargs)
        self.counter = (self.counter + 1) % 3
        return data

    def mixed(self, **kwargs):
        first = self.fat(**kwargs)
        return first + b"".join(self.lean(sines=dict.fromkeys(kwargs.get("sines") or {}, 0)) for _ in range(self.blocks - 1))

    def lean_frame(self, sines=None, **kwargs):
        return b"".join(self.lean(sines=sines, **kwargs) for _ in range(self.blocks))


def levels(channels, bands, level):
    return [[level + c + n for n in range(bands)] for c in range(channels)]


def sines_alone():
    w = Writer()
    sines = {3: 100, 2: 64, 1: 32, 0: 0}
    first = w.mixed(sines=sines, sine_levels=[{3: 40, 2: 38, 1: 36, 0: 34}, {3: 30, 2: 28, 1: 26, 0: 24}])
    return [first] + [w.lean_frame(sines=dict.fromkeys(sines, 0)) for _ in range(3)]


def steps():
    frames = []
    w = Writer(step=1, bands=7)
    frames.append(w.mixed(sines={0: 5}, sine_levels=[{0: 95}] * 2, noise=levels(2, 7, 80)))
    frames.append(w.lean_frame(sines={0: 1}))
    w = Writer(step=2, bands=4, short=1)
    frames.append(w.mixed(sines={3: 9}, sine_levels=[{3: 191}] * 2, noise=levels(2, 4, 180), pad=5))
    frames.append(w.lean_frame())
    w = Writer(step=0, bands=2)
    frames.append(w.mixed(noise=levels(2, 2, 45)))
    frames.append(w.lean_frame())
    return frames


def code_words():
    """Every value of the three tables: the noise and sine level differences walk the table of the step, the frequency differences table 3."""
    frames = []
    frequency = blocks.range_of(2)[0]
    for step in range(3):
        low, high = blocks.range_of(step)
        w = Writer(step=step, bands=6)
        sines = {3: 1, 2: 2, 1: 3, 0: 4}
        frames.append(w.mixed(sines=sines, sine_levels=[dict.fromkeys(sines, 20)] * 2, noise=levels(2, 6, 20)))
        value = low
        for _ in range(8):
            group = []
            for _ in range(2):
                moves = {}
                for s in range(4):
                    moves[s] = frequency
                    frequency = blocks.range_of(2)[0] if frequency == blocks.range_of(2)[1] else frequency + 1
                sine_diffs, noise_diffs = [], []
                for _ in range(2):
                    one = {}
                    for s in (3, 2, 1, 0):
                        one[s] = value
                        value = low if value == high else value + 1
                    sine_diffs.append(one)
                    row = []
                    for _ in range(6):
                        row.append(value)
                        value = low if value == high else value + 1
                    noise_diffs.append(row)
                group.append(w.lean(sines=moves, sine_diffs=sine_diffs, noise_diffs=noise_diffs))
            frames.append(b"".join(group))
    return frames


def ramps():
    w = Writer()
    both = {1: 127, 0: 0}
    frames = [w.mixed(sines=both, sine_levels=[{1: 40, 0: 40}] * 2, noise=levels(2, 6, 30))]
    still = {1: 0, 0: 0}
    frames.append(w.lean(sines=still, trans=0) + w.lean(sines=still, trans=1))
    frames.append(w.lean(sines=still, trans=2) + w.lean(sines=still, trans=3))
    # 127 + 3 wraps to 2; sine 0 goes off and comes back.
    frames.append(w.lean(sines={1: 3}) + w.lean(sines={1: 0}))
    frames.append(w.lean(sines=still) + w.lean(sines=still, sine_diffs=[{1: 0, 0: 1}] * 2))
    frames.append(w.lean_frame(sines=still, noise_diffs=[[4] * 6] * 2))
    frames.append(w.mixed(sines=still, sine_levels=[{1: 10, 0: 10}] * 2, noise=levels(2, 6, 12)))
    return frames


def broken_blocks():
    """Each broken frame after a good mixed one, so that each is told apart and the stream recovers at the next fat block."""
    frames = []

    def good(short=0):
        w = Writer(short=short)
        frames.append(w.mixed(noise=levels(2, 6, 20)))
        return w

    def bad(make, short=0):
        w = good(short)
        frames.append(make(w))

    def fat_with(**kwargs):
        return lambda w: w.fat(**kwargs) + w.lean()

    w = good()
    frames.append(w.lean_frame())
    bad(fat_with(version=1))
    bad(lambda w: blocks.fat(6, 3, 2, noise=[[0] * 6] * 2) + w.lean())
    bad(fat_with(reserved=1))
    bad(lambda w: blocks.lean(3, 0, noise_diffs=[[0] * 6] * 2))
    bad(lambda w: blocks.lean(0, 0, noise_diffs=[[0] * 6] * 2))
    bad(lambda w: w.lean(length=0))
    bad(lambda w: w.lean(length=2))
    # Three blocks of 63 bytes end 2 bytes past the 187 ancillary bytes of a frame.
    bad(lambda w: b"".join(w.lean(length=63).ljust(63, b"\0") for _ in range(3))[:187], short=1)
    bad(lambda w: w.lean(noise_diffs=[[3] * 6] * 2, length=3) + bytes(20))
    bad(lambda w: w.lean(pad=1)[:-1] + b"\x01" + w.lean())
    bad(lambda w: w.lean() + Writer().fat())
    w = good()
    frames.append(w.lean_frame())
    # A block too few in the middle of the stream: the lean frame after it shows that the data do not start anew there.
    w = good()
    frames.append(w.lean())
    frames.append(w.lean_frame())
    return frames


def plain(count):
    w = Writer()
    first = w.mixed(noise=levels(2, 6, 20))
    return w, [first] + [w.lean_frame() for _ in range(count - 1)]


def frame_without_data():
    w, frames = plain(3)
    frames.append(b"")
    frames += [w.lean_frame(), w.lean_frame()]
    frames += [w.mixed(noise=levels(2, 6, 25)), w.lean_frame()]
    return frames


def lost_frame(short):
    w = Writer(short=short)
    frames = [w.mixed(noise=levels(2, 6, 20))] + [w.lean_frame() for _ in range(6)]
    frames += [w.mixed(noise=levels(2, 6, 25)), w.lean_frame()]
    return frames


def starts_lean():
    w = Writer()
    w.counter = 2
    frames = [w.lean_frame(), w.lean_frame()]
    return frames + [w.mixed(noise=levels(2, 6, 20)), w.lean_frame()]


def late_fat_block():
    w, frames = plain(36)
    return frames + [w.mixed(noise=levels(2, 6, 20)), w.lean_frame()]


def sync_alone():
    return [blocks.SYNC] * 4


def one_mixed_frame():
    return [Writer().mixed(noise=levels(2, 6, 20))] + [b""] * 3


# Which frames of the mixed stream have two channels, a letter a stretch of frames: stretches of 1 to 8, so that the frames after a loss change their mode inside the
# spans that depend on it (docs/design/damaged-units.md).
MIXED_STRETCHES = "SSSMSSMMMSMSSSMMSSMSMSSSSSMMMMSSSMSMMSSS"


def externals_core(name):
    """Each frame of a program's file as (header, side information with main_data_begin 0, main data), the bit reservoir taken out (ISO/IEC 13818-3 2.4.1.7)."""
    data = (OUT / f"{name}.mp3").read_bytes()
    reservoir = b""
    frames = []
    for offset, length in plusv_manifest.walk(data):
        mono = data[offset + 3] >> 6 == 3
        start = offset + 4 + (0 if data[offset + 1] & 1 else 2)
        side = bytearray(data[start:start + (9 if mono else 17)])
        bits = int.from_bytes(side, "big")
        size = len(side) * 8
        channels = 1 if mono else 2
        first = 8 + channels
        parts = sum(bits >> (size - first - 63 * c - 12) & 0xFFF for c in range(channels))
        at = len(reservoir) - side[0]
        reservoir += data[start + len(side):offset + length]
        side[0] = 0
        main = reservoir[at:at + (parts + 7) // 8] if at >= 0 else None
        frames.append((data[offset:offset + 4], bytes(side), main))
    return frames


def mixed_channels():
    """A half-rate stream whose channel mode changes: the core frames of the stereo and the mono encode of the same source, with blocks of this script, each stretch
    starting with a fat block. Protected, at 160 kbps so that every frame's main data fit it."""
    stereo = externals_core("external-plusv-44k-stereo-cbr64")
    mono = externals_core("external-plusv-44k-mono-cbr48")
    data = b""
    writer = None
    for i, letter in enumerate(MIXED_STRETCHES):
        head, side, main = (stereo if letter == "S" else mono)[i + 2]
        assert main is not None
        channels = 2 if letter == "S" else 1
        sines = {1: 0}
        if writer is None or writer.channels != channels:
            writer = Writer(channels=channels)
            segment = writer.mixed(sines=sines, noise=levels(channels, 6, 22))
        else:
            segment = writer.lean_frame(sines=sines)
        head = blocks.header(blocks.MPEG2, channels == 1, protected=True, bitrate_index=14)
        length = 72 * 160000 // blocks.MPEG2["rate"] + 0
        frame = head + mpeg.crc16(head[2:] + side).to_bytes(2, "big") + side + main + segment
        assert len(frame) <= length, (i, len(frame), length)
        data += frame + b"\x55" * (length - len(frame))
    return data


def mono_to_stereo():
    """A one-channel stream that turns stereo: a sine and a noise band in mono, then the same values in the right channel alone."""
    noise = [[0, 0, level, 0, 0, 0] for level in (0, 40)]
    frames = []
    for channels, levels_of_channels, noise_of_channels in ((1, [36], noise[1:]), (2, [0, 36], noise)):
        writer = Writer(channels=channels)
        segments = [writer.mixed(sines={1: 20}, sine_levels=[{1: level} for level in levels_of_channels], noise=noise_of_channels)]
        segments += [writer.lean_frame(sines={1: 0}) for _ in range(5)]
        frames += [blocks.frame(s, blocks.MPEG2, mono=channels == 1) for s in segments]
    return b"".join(frames)


def build(name, segments, description, findings, decisions=None, edit=None, kept=None, cut_frame=None, guessenc_reads_otherwise=None, **kwargs):
    """decisions: a letter for each audio frame (plusv_manifest.DECISIONS), worked out from the design's rules, not from the analyzer; kept: the indices
    of the segments of those frames, where an edit removes frames."""
    data = blocks.stream(segments, **kwargs)
    packets = plusv_manifest.walk(data)
    if edit:
        data, packets = edit(data, packets)
    encoder = {"tool": "hand-built (scripts/fixtures/make_plusv_fixtures.py)", "info_frame": False, "version": "2", "layer": 3, "sample_rate": 22050, "channel_mode": "Stereo",
               "bitrate": 64}
    if kwargs.get("protected"):
        encoder["protected"] = True
        encoder["protected_frames"] = list(range(len(segments)))[2:3]
    plusv = None
    if decisions:
        # A frame's ancillary bytes are its segment and the filler 0x55 to the frame's end.
        plusv = plusv_manifest.values(decisions, [segments[i] + b"UU" for i in (kept or range(len(decisions)))])
    result = plusv_manifest.manifest(data, description, encoder, findings, packets=packets, cut=cut_frame if cut_frame is not None else "mpeg-audio.frame-truncated" in findings, plusv=plusv)
    if guessenc_reads_otherwise:
        result["guessenc_reads_otherwise"] = guessenc_reads_otherwise
    plusv_manifest.write(OUT, PREFIX + name, data, result)


def lose(index):
    """Zeros the header of a frame: the MP3 stream loses it."""
    def edit(data, packets):
        offset, _ = packets[index]
        return data[:offset] + bytes(4) + data[offset + 4:], packets[:index] + packets[index + 1:]
    return edit


def cut_out(first, second):
    """Removes the bytes from the middle of one frame to the start of another: what is left of the first is cut, and the frames between are lost."""
    def edit(data, packets):
        start, length = packets[first]
        end, _ = packets[second]
        removed = end - (start + length // 2)
        rest = [(offset - removed, n) for offset, n in packets[second:]]
        return data[:start + length // 2] + data[end:], packets[:first] + [(start, length // 2)] + rest
    return edit


def cut(bytes_of_last):
    def edit(data, packets):
        offset, _ = packets[-1]
        return data[:offset + bytes_of_last], packets[:-1] + [(offset, bytes_of_last)]
    return edit


def crc_fails(index):
    def edit(data, packets):
        offset, _ = packets[index]
        return data[:offset + 4] + bytes([data[offset + 4] ^ 1]) + data[offset + 5:], packets
    return edit


def main():
    LOST = "mp3guessenc leaves out the ancillary bytes of the frame before the lost one, which the statistics count"
    mp3v = "mpeg-audio.mp3v"
    MODES = "mp3guessenc counts only the frames of the first frame's channel mode"
    invalid = "mpeg-audio.mp3v-data-invalid"
    build("sines-alone", sines_alone(), "Half-rate MP3+V with four sines and every noise level 0, over silent frames.", [mp3v], "D" * 4)
    build("steps", steps(), "Level steps of 2 and 1 dB, levels above 188, seven and four and two noise bands and 384-sample blocks, each changed at a fat block, "
                            "and a fat block with five zero bytes of padding.", [mp3v], "D" * 6)
    build("code-words", code_words(), "Every code word of the three tables of the PlusV Specification 4.3, in lean blocks: level differences with the table of each step, "
                                      "frequency differences with table 3.", [mp3v], "D" * 27)
    build("ramps", ramps(), "What the ramps of a decoder depend on: each transition quarter, a frequency that wraps from 127 to 2, a sine at a quarter of the output rate, "
                            "a sine switched off and on again and a fat block after loud lean blocks.", [mp3v], "D" * 7)
    build("broken-blocks", broken_blocks(), "Frames that each break one rule of the format, each after a good mixed frame: version 1, step 3, private bit 1, counter 3, a "
                                            "wrong counter, lengths 0 and 2, a block past the frame's bytes, a length too short for its fields, padding that is not zero "
                                            "and a fat block in second place; at the end a block too few before a lean frame.", [mp3v, invalid], "DD" + "DI" * 11 + "DD" + "DIW")
    build("frame-without-data", frame_without_data(), "One frame without PlusV data between frames with it: the lean frames after it wait for the next fat block.",
          [mp3v, "mpeg-audio.mp3v-data-missing"], "DDDNWWDD")
    build("lost-frame-576", lost_frame(0), "An MP3 frame lost (its header zeroed) in a stream of 576-sample blocks: the lean frames after it wait for a fat block.",
          [mp3v, "mpeg-audio.sync-lost"], "DDDDWWDD", edit=lose(4), kept=[0, 1, 2, 3, 5, 6, 7, 8], guessenc_reads_otherwise=LOST)
    build("lost-frame-384", lost_frame(1), "An MP3 frame lost in a stream of 384-sample blocks, where the block counter does not show it.",
          [mp3v, "mpeg-audio.sync-lost"], "DDDDWWDD", edit=lose(4), kept=[0, 1, 2, 3, 5, 6, 7, 8], guessenc_reads_otherwise=LOST)
    build("cut-frame-384", lost_frame(1), "The bytes from the middle of frame 3 to the start of frame 5 removed from a stream of 384-sample blocks: a whole frame is lost "
          "and another cut, and the block counter does not show it.", [mp3v, "mpeg-audio.frame-cut"], "DDDWWDD", edit=cut_out(3, 5), kept=[0, 1, 2, 5, 6, 7, 8], cut_frame=3)
    build("starts-with-lean-frames", starts_lean(), "A stream cut from a longer one: two frames of lean blocks before the first fat block.",
          [mp3v, "mpeg-audio.mp3v-before-fat-block"], "WWDD")
    build("cut-end", plain(4)[1], "A stream cut in its last frame.", [mp3v, "mpeg-audio.frame-truncated"], "DDD", edit=cut(60))
    build("fat-block-late", late_fat_block(), "A fat block that comes 72 blocks after the one before, past the 66 the specification allows.",
          [mp3v, "mpeg-audio.mp3v-fat-block-late"], "D" * 38)
    build("crc-failed", plain(5)[1], "Protected frames, the third with a CRC that does not match.", [mp3v, "mpeg-audio.crc-mismatch"], "D" * 5, edit=crc_fails(2), protected=True)
    data = mixed_channels()
    encoder = {"tool": "hand-built (scripts/fixtures/make_plusv_fixtures.py)", "info_frame": False, "version": "2", "layer": 3, "sample_rate": 22050, "channel_mode": "Stereo",
               "bitrate": 160, "channel_mode_changes": True, "protected": True, "protected_frames": list(range(len(MIXED_STRETCHES)))}
    result = plusv_manifest.manifest(data, "Half-rate MP3+V that changes between stereo and mono: the core frames of two of the program's files with blocks of this script, "
                                           "each stretch starting with a fat block; protected frames.", encoder, [mp3v, "mpeg-audio.channel-mode-changed"], packets=plusv_manifest.walk(data))
    result["guessenc_reads_otherwise"] = MODES
    plusv_manifest.write(OUT, PREFIX + "mixed-channels", data, result)
    data = mono_to_stereo()
    encoder = {"tool": "hand-built (scripts/fixtures/make_plusv_fixtures.py)", "info_frame": False, "version": "2", "layer": 3, "sample_rate": 22050, "channel_mode": "Mono",
               "bitrate": 64, "channel_mode_changes": True}
    result = plusv_manifest.manifest(data, "Half-rate MP3+V that turns from mono to stereo over silent frames, with a sine and a noise band in the right channel alone.",
                                     encoder, [mp3v, "mpeg-audio.channel-mode-changed"], packets=plusv_manifest.walk(data))
    result["guessenc_reads_otherwise"] = MODES
    plusv_manifest.write(OUT, PREFIX + "mono-to-stereo", data, result)
    build("lookalike-sync-alone", sync_alone(), "The sync word of a fat block and nothing that reads as one: plain MP3.", [])
    build("lookalike-one-mixed-frame", one_mixed_frame(), "One mixed frame followed by plain filler: plain MP3.", [])


if __name__ == "__main__":
    main()
