#!/usr/bin/env python3
"""Writes the byte-exact MP4 fixtures in tests/fixtures/mp4 and the raw AAC (ADTS and ADIF) ones in
tests/fixtures/aac/adts.

The MP4 files are built box by box (mp4_boxes.py): every size, table and offset is under control, and the
access units are AAC raw data blocks that decoders play as silence, so the files decode while the parser
is checked against exactly what was written. Each fixture has a <name>.expected.json manifest:

- "length": the file's length, and "format": the format the analyzer must detect.
- "boxes": every box the analyzer must report, as the path of box types from the top level, its offset and
  the bytes it takes in its parent.
- "streams": the streams the codecs report: codec, output sample rate, channels, channel mode, samples,
  whether the bitrate varies and, where one is named, the encoder and its confidence.
- "units": every access unit (ADTS: frame; MPEG audio: frame) of those streams, as offset and length.
- "fields": node paths (names separated by "/", from the report's root) and the value each must have.
- "findings": the findings the analyzer must produce, as a code plus a string its message contains; no
  others.
- "crosscheck": what crosscheck_mp4_fixtures.py confirms with independent tools: "ffprobe" (the packets),
  "mp4box" (the box structure) and "faad" (the object type and SBR and PS that faad -i reads from the
  configuration, or the ADTS duration and rate). A tool that cannot read a fixture is listed in "skip" with
  the reason.

The ADTS frames follow ISO/IEC 14496-3 1.A.2.2; with protection, the CRC covers the header and, in each raw
data block, the first 192 bits of each single channel element after its ID (filled up with zeros where it is
shorter), as fdk-aac's decoder checks it; with several raw data blocks, the header's CRC covers the header
and the block positions, and each block ends in its own CRC.

The script uses only the standard library and is deterministic, so CI reruns it and fails when the
committed files differ.
"""

import hashlib
import json
import math
import pathlib
import struct
import sys
import zlib

import joint_stereo
from mp4_boxes import (
    Bits, Box, Track, asc, box, chan, chnl, chnl_v1, dmix, cpe, data_atom, dinf, elng, entity_group, kind, labl, elst, esds, freeform, fullbox, ftyp, hdlr, ilst_meta, interleave, item, mdhd, meta_hdlr, movie, mp4a,
    mvhd, pce_5_1, pce_6_1, raw_data_block, rate_index, frma, schm, sinf, tenc, sbgp, sgpd_roll, sync_table, stco, stsc, stsd, stsz, stts, text_item, tkhd, u8, u16, u32, u64, udta, units, write,
)

ROOT = pathlib.Path(__file__).resolve().parents[2] / "tests" / "fixtures"
MP4 = ROOT / "mp4"
ADTS = ROOT / "aac" / "adts"
LATM = ADTS.parent / "latm"

STSD = "MP4/moov/trak/mdia/minf/stbl/stsd/mp4a"
ESDS = STSD + "/esds/ES_Descriptor/DecoderConfigDescriptor"
ASC = ESDS + "/DecoderSpecificInfo/AudioSpecificConfig"
MOOV_AFTER = ["mp4.moov-after-mdat", "not optimized for streaming"]


# The speakers of AAC's channel configurations 1, 2, 6, 11 and 12 in their order (ISO/IEC 14496-3 Table
# 1.19); the 5.1 program config elements here list the same elements in the same order.
SPEAKERS = {1: ["front center"], 2: ["front left", "front right"],
            6: ["front center", "front left", "front right", "back left", "back right", "LFE"],
            7: ["front center", "front left", "front right", "side left", "side right", "back center", "LFE"],
            8: ["front center", "front left", "front right", "side left", "side right", "back left", "back right", "LFE"]}


def stream(codec, rate, channels, mode, samples, vbr=False, encoder=None, writer=None, lost_samples=0):
    entry = {"codec": codec, "sample_rate": rate, "channels": channels, "channel_mode": mode, "channel_layout": SPEAKERS[channels],
             "samples": samples, "is_vbr": vbr}
    if encoder:
        entry["encoder"] = list(encoder)
    if writer:
        entry["writer"] = list(writer)
    if lost_samples:
        entry["lost_samples"] = lost_samples
    return entry


def boxes_of(records, length):
    """The boxes as the analyzer shows them: a box that runs past the end of the file is cut there."""
    def printable(path):
        return "".join(c if 0x20 <= ord(c) < 0x7F or c == "©" or c == "/" else "." for c in path)

    return [[printable(path), offset, min(size, length - offset)] for path, offset, size in records if offset < length]


def unit_list(offsets, samples, chunk):
    result = []
    for number, start in enumerate(offsets):
        position = start
        for sample in samples[number * chunk:(number + 1) * chunk]:
            result.append([position, len(sample)])
            position += len(sample)
    return result


def aac_entry(config, rate, channels, average=0, maximum=0, oti=0x40, extra=()):
    return mp4a(channels, rate, esds(oti, config, average, maximum), *extra)


# --- MP4 fixtures ---------------------------------------------------------------------------------

SKIP_CHNL_V1 = {"ffprobe": "FFmpeg 8.0.1 does not open a file with a chnl box of version 1 (\"Unsupported 'chnl' box with version 1\")."}

SKIP_DMIX = {"mp4box": "MP4Box 2.2 does not know the dmix box (\"Unknown box type dmix\", observed), so its box list lacks it."}


def faad_line(label, channels, rate):
    return {"label": label, "channels": channels, "rate": rate}


def plain(name, description, config, layout, codec, rate, channels, mode, samples=None, output_rate=None, output_channels=None, frame=1024,
          findings=(), fields=None, faad=None, chunk=10, timescale=None, ffprobe_channels=None, faad_channels=None, extra=(), skip=None, ffprobe_layout=None, **options):
    samples = samples or units(layout, 30)
    output_rate = output_rate or rate
    entry = aac_entry(config, rate, channels, extra=extra)
    track = Track(1, samples, rate, channels, entry, timescale=timescale, chunk=chunk)
    data, records, offsets = movie([track], **options)
    entry = stream(codec, output_rate, output_channels or channels, mode, len(samples) * frame, vbr=True)
    if ffprobe_channels is not None:
        entry["ffprobe_channels"] = ffprobe_channels
    if ffprobe_layout:
        entry["ffprobe_channel_layout"] = ffprobe_layout
    manifest = {
        "description": description,
        "length": len(data),
        "format": "MP4",
        "boxes": boxes_of(records, len(data)),
        "streams": [entry],
        "units": unit_list(offsets[0], samples, chunk),
        "fields": fields or {},
        "findings": [list(f) for f in findings],
        "crosscheck": {"ffprobe": True, "mp4box": True,
                       "faad": faad_line(faad, output_channels or channels if faad_channels is None else faad_channels, output_rate) if faad else None},
    }
    if skip:
        manifest["crosscheck"]["skip"] = skip
        manifest["crosscheck"]["ffprobe"] = "ffprobe" not in skip
        manifest["crosscheck"]["mp4box"] = "mp4box" not in skip
    return name, data, manifest


FAAD_PCE_6_1 = {"faad": "faad 2.11.2 prints nothing for this 6.1 program config element (observed as a black box).",
                "faad_trace": "faad 2.11.2 prints nothing for this 6.1 program config element (observed as a black box)."}


def with_layout(layout, fixture):
    """A fixture of plain() whose stream names other speakers than its layout name does."""
    fixture[2]["streams"][0]["channel_layout"] = layout
    return fixture


def he_aac_configs():
    lc = asc(2, 44100, 2)
    return [
        plain("lc-implicit", "AAC LC, stereo, 44100 Hz, with a configuration that signals nothing about SBR: SBR stays possible.", lc, "stereo",
              "AAC LC", 44100, 2, "Stereo", findings=[],
              fields={ASC + "/Audio Object Type": "2 (AAC LC)", ASC + "/Sample Rate": "44100 Hz", ASC + "/Channel Configuration": "2 (stereo)",
                      ASC + "/Frame Length": "1024 samples"}, faad="LC AAC"),
        plain("lc-sbr-absent", "AAC LC whose configuration signals SBR absent through the sync extension 0x2B7, as ffmpeg writes it.",
              asc(2, 44100, 2, sbr=False, signaling="backward"), "stereo", "AAC LC", 44100, 2, "Stereo",
              fields={ASC + "/Sync Extension": "SBR absent", ASC + "/Sync Extension/HasSbr": "false"}, faad="LC AAC"),
        plain("he-aac-hierarchical", "HE-AAC signaled hierarchically: audio object type 5, the output rate, then the AAC LC core at half the rate.",
              asc(2, 22050, 2, sbr=True, signaling="hierarchical", extension_rate=44100), "stereo", "HE-AAC", 22050, 2, "Stereo", output_rate=44100,
              frame=2048, fields={ASC + "/Audio Object Type": "5 (SBR)", ASC + "/Extension Sample Rate": "44100 Hz", ASC + "/Core Audio Object Type": "2 (AAC LC)"},
              findings=[["aac.sbr-signaled-without-payload", "holds an SBR payload"]], faad="LC AAC"),
        plain("he-aac-backward", "HE-AAC signaled backward compatibly: an AAC LC configuration followed by the sync extension 0x2B7 with SBR present.",
              asc(2, 22050, 2, sbr=True, signaling="backward", extension_rate=44100), "stereo", "HE-AAC", 22050, 2, "Stereo", output_rate=44100, frame=2048,
              fields={ASC + "/Sync Extension": "SBR present", ASC + "/Sync Extension/Extension Sample Rate": "44100 Hz"}, findings=[["aac.sbr-signaled-without-payload", "holds an SBR payload"]], faad="HE AAC"),
        plain("he-aac-v2-hierarchical", "HE-AAC v2 signaled hierarchically: audio object type 29 over a mono AAC LC core.",
              asc(2, 22050, 1, sbr=True, ps=True, signaling="hierarchical", extension_rate=44100), "mono", "HE-AAC v2", 22050, 1, "Parametric stereo",
              output_rate=44100, output_channels=2, frame=2048, fields={ASC + "/Audio Object Type": "29 (PS)"}, findings=[["aac.sbr-signaled-without-payload", "holds an SBR payload"]], faad="LC AAC"),
        plain("he-aac-v2-backward", "HE-AAC v2 signaled backward compatibly: the sync extensions 0x2B7 (SBR) and 0x548 (PS) after a mono AAC LC configuration.",
              asc(2, 22050, 1, sbr=True, ps=True, signaling="backward", extension_rate=44100), "mono", "HE-AAC v2", 22050, 1, "Parametric stereo",
              output_rate=44100, output_channels=2, frame=2048, fields={ASC + "/Sync Extension": "SBR and PS present", ASC + "/Sync Extension/HasPs": "true"},
              findings=[["aac.sbr-signaled-without-payload", "holds an SBR payload"]], faad="HE AAC"),
        plain("he-aac-mono", "HE-AAC over a mono core, signaled hierarchically with object type 5: PS stays possible.",
              asc(2, 22050, 1, sbr=True, signaling="hierarchical", extension_rate=44100), "mono", "HE-AAC", 22050, 1, "Mono",
              output_rate=44100, frame=2048, findings=[["aac.sbr-signaled-without-payload", "holds an SBR payload"]], faad="LC AAC", ffprobe_channels=2, faad_channels=2),
        plain("pce-5-1", "AAC LC 5.1 at 48000 Hz whose channel configuration 0 leaves the layout to a program config element in the configuration.",
              asc(2, 48000, 0, pce=pce_5_1), "5.1", "AAC LC", 48000, 6, "5.1", samples=units("5.1", 20),
              fields={ASC + "/Channel Configuration": "0 (defined in a program config element)", ASC + "/Program Config Element": "6 channels",
                                           ASC + "/Program Config Element/Front Channel Elements": "2"}, faad="LC AAC", faad_channels=0),
    ]


# Core Audio's layout tags (CoreAudioBaseTypes.h): the upper 16 bits name the layout, the lower the channels.
TAG_STEREO = (101 << 16) | 2
TAG_AAC_5_1 = (124 << 16) | 6
TAG_MPEG_7_1_C = (128 << 16) | 8
TAG_AAC_6_1 = (142 << 16) | 7
USE_BITMAP = 1 << 16
USE_DESCRIPTIONS = 0
CHAN = STSD + "/chan"
CHNL = STSD + "/chnl"
DIFFERS = "mp4.channel-layout-differs"
# FFmpeg's decoder names configuration 11's surround pair back left and back right ("6.1(back)"); the analyzer names it side (the lead, 2026-12-19; Table 1.23).
FFPROBE_6_1 = ["front center", "front left", "front right", "back left", "back right", "back center", "LFE"]
AAC_6_1 = "6.1 (front center, front left, front right, side left, side right, back center, LFE)"
AAC_5_1 = "5.1 (front center, front left, front right, back left, back right, LFE)"


def channel_layouts():
    """The container's statement of the speakers, in QuickTime's chan atom (a layout tag, a channel bitmap or
    channel descriptions) and ISO/IEC 14496-12's chnl box (a defined layout or a position per channel), next to
    AAC configurations that state their own."""
    five = asc(2, 48000, 6)
    lc = "AAC LC"
    return [
        plain("chan-layout-tag", "AAC LC 5.1 with a chan atom whose layout tag is AAC_5_1 (MPEG_5_1_D: C L R Ls Rs LFE), as Apple's encoder "
              "labels AAC 5.1: the same speakers as the channel configuration.", five, "5.1", lc, 48000, 6, "5.1", samples=units("5.1", 20),
              findings=[], extra=[chan(TAG_AAC_5_1)],
              fields={CHAN: AAC_5_1, CHAN + "/Layout Tag": "MPEG_5_1_D: C L R Ls Rs LFE (0x007C0006)"}, faad="LC AAC"),
        plain("chan-bitmap", "AAC LC stereo with a chan atom that names its channels by the bitmap: left and right (bits 0 and 1).",
              asc(2, 44100, 2), "stereo", lc, 44100, 2, "Stereo", findings=[], extra=[chan(USE_BITMAP, 0x3)],
              fields={CHAN: "stereo (front left, front right)", CHAN + "/Layout Tag": "UseChannelBitmap (0x00010000)", CHAN + "/Channel Bitmap": "0x00000003"},
              faad="LC AAC"),
        plain("chan-bitmap-side", "AAC LC 5.1 with a chan atom whose bitmap puts the surround pair at the sides (left and right surround "
              "direct, bits 9 and 10), where the channel configuration's surround pair is at the back: the codec's speakers count, with a warning.",
              five, "5.1", lc, 48000, 6, "5.1", samples=units("5.1", 20), extra=[chan(USE_BITMAP, 0x60F)],
              findings=[[DIFFERS, "states 5.1 (front left, front right, front center, LFE, side left, side right), but the " + lc]],
              fields={CHAN: "5.1 (front left, front right, front center, LFE, side left, side right)", CHAN + "/Channel Bitmap": "0x0000060F"},
              faad="LC AAC"),
        plain("chan-descriptions", "AAC LC 5.1 with a chan atom that describes each channel by its label, in the WAVE order L R C LFE Ls Rs, "
              "the first with spherical coordinates: the same speakers as the channel configuration in another order, so no finding.",
              five, "5.1", lc, 48000, 6, "5.1", samples=units("5.1", 20), findings=[],
              extra=[chan(USE_DESCRIPTIONS, 0, [(1, 2, (-30.0, 0.0, 1.0)), (2, 0, (0, 0, 0)), (3, 0, (0, 0, 0)), (4, 0, (0, 0, 0)),
                                                (5, 0, (0, 0, 0)), (6, 0, (0, 0, 0))])],
              fields={CHAN: "5.1 (front left, front right, front center, LFE, back left, back right)", CHAN + "/Channel Descriptions": "6",
                      CHAN + "/Channel Description": "Left (1)", CHAN + "/Channel Description/Coordinates": "-30, 0, 1"}, faad="LC AAC"),
        plain("chan-mono-core", "AAC LC mono with a chan atom that says stereo: its access units carry no parametric stereo, so they stay mono, "
              "with a warning.", asc(2, 44100, 1), "mono", lc, 44100, 1, "Mono", extra=[chan(TAG_STEREO)],
              findings=[[DIFFERS, "states stereo (front left, front right), but the AAC LC stream states mono"]],
              fields={CHAN: "stereo (front left, front right)", CHAN + "/Layout Tag": "Stereo: L R (0x00650002)"}, faad="LC AAC", faad_channels=2),
        plain("chan-completes-reserved", "AAC LC whose configuration names the reserved channel configuration 8, so it states no speakers, "
              "with a chan atom that says stereo: the stream reports the container's layout.", asc(2, 44100, 8), "stereo", lc, 44100, 2,
              "Reserved", extra=[chan(TAG_STEREO)],
              findings=[["aac.reserved-channel-configuration", "channel configuration 8 is reserved"]],
              fields={CHAN: "stereo (front left, front right)"}, faad=None,
              skip={"ffprobe": "ffmpeg's decoder rejects the reserved channel configuration.", "faad": "faad2 rejects the reserved channel configuration.",
                    "faad_trace": "faad2 rejects the reserved channel configuration."}),
        plain("chan-7-1-rear", "AAC LC 7.1 (channel configuration 12: C L R Ls Rs Lsr Rsr LFE) with a chan atom whose layout tag is "
              "MPEG_7_1_C (L R C LFE Ls Rs Rls Rrs): with a rear pair, both put the surround pair at the sides, so they agree.",
              asc(2, 48000, 12), "7.1", lc, 48000, 8, "7.1", samples=units("7.1", 20), findings=[], extra=[chan(TAG_MPEG_7_1_C)],
              fields={CHAN: "7.1 (front left, front right, front center, LFE, side left, side right, back left, back right)",
                      ASC + "/Channel Configuration": "12 (7.1: center, left/right, left/right surround, left/right rear, LFE)"},
              skip={"faad": "faad2 2.11 does not read channel configuration 12.", "faad_trace": "faad2 2.11 does not read channel configuration 12."}),
        plain("chan-aac-6-1", "AAC LC 6.1 (channel configuration 11: C L R Ls Rs Cs LFE) with a chan atom whose layout tag is AAC_6_1 (C L R Ls Rs Cs LFE), "
              "Core Audio's tag for the configuration: both name the surround pair beside the back center side left and side right, so they agree "
              "(the lead's decision of 2026-12-19).", asc(2, 44100, 11), "6.1", lc, 44100, 7, "6.1", samples=units("6.1", 20), findings=[],
              extra=[chan(TAG_AAC_6_1)], ffprobe_layout=FFPROBE_6_1,
              fields={CHAN: "6.1 (front center, front left, front right, side left, side right, back center, LFE)",
                      ASC + "/Channel Configuration": "11 (6.1: center, left/right, left/right surround, rear center, LFE)"},
              skip={"faad": "faad 2.11.2 decodes no raw data block of a channel configuration 11 file and prints nothing (observed as a black box).", "faad_trace": "faad 2.11.2 decodes no raw data block of a channel configuration 11 file and prints nothing (observed as a black box)."}),
        *[with_layout(FFPROBE_6_1, plain(f"{kind}-pce-6-1", "AAC LC 6.1 whose program config element holds the surround pair in the back list, so that the pair is back left and back right, "
                f"with {box_text}, which names the pair beside the back center side left and side right: with a back center and one pair, both are the same pair, and no "
                "finding follows.", asc(2, 44100, 0, pce=pce_6_1), "6.1", lc, 44100, 7, "6.1", samples=units("6.1", 20), findings=[], extra=[box],
                fields={path: AAC_6_1, ASC + "/Program Config Element": "7 channels"}, skip={**FAAD_PCE_6_1, **skip}))
          for kind, box_text, box, path, skip in (
              ("chan", "a chan atom of Core Audio's tag AAC_6_1", chan(TAG_AAC_6_1), CHAN, {}),
              ("chnl", "a chnl box of ISO/IEC 23091-3's ChannelConfiguration 11", chnl(defined=11), CHNL,
               {"mp4box": "MP4Box 2.2 reports \"not enough bytes in box chnl\" and skips the box (observed), so its box list lacks it.",
               "ffprobe": "FFmpeg 8.0.1 does not open the file (\"error reading header\"); 6.1.1 does."}))],
        plain("chnl-defined", "AAC LC 5.1 with a chnl box that gives ISO/IEC 23091-3's ChannelConfiguration 6 (C L R Ls Rs LFE) and omits "
              "no channel.", five, "5.1", lc, 48000, 6, "5.1", samples=units("5.1", 20), findings=[], extra=[chnl(defined=6)],
              fields={CHNL: AAC_5_1, CHNL + "/Defined Layout": "6 (" + AAC_5_1 + ")", CHNL + "/Omitted Channels": "0x0000000000000000"},
              faad="LC AAC"),
        plain("chnl-defined-6-1", "AAC LC 6.1 (channel configuration 11) with a chnl box that gives ISO/IEC 23091-3's ChannelConfiguration 11 (C L R Ls Rs Cs LFE): "
              "the surround pair beside the back center is the side pair in both, so no finding (the lead's decision of 2026-12-19).",
              asc(2, 44100, 11), "6.1", lc, 44100, 7, "6.1", samples=units("6.1", 20), findings=[], extra=[chnl(defined=11)], ffprobe_layout=FFPROBE_6_1,
              fields={CHNL: AAC_6_1, CHNL + "/Omitted Channels": "0x0000000000000000"},
              skip={"faad": "faad 2.11.2 decodes no raw data block of a channel configuration 11 file and prints nothing (observed as a black box).", "faad_trace": "faad 2.11.2 decodes no raw data block of a channel configuration 11 file and prints nothing (observed as a black box)."}),
        plain("chnl-positions-6-1", "AAC LC 6.1 (channel configuration 11) with a chnl box that lists the speaker positions 2, 0, 1, 4, 5, 10 and 3 (center, left front, "
              "right front, left surround, right surround, back center, LFE) and an object count of 0: positions 4 and 5 beside 10 are the side pair, as the configuration's.",
              asc(2, 44100, 11), "6.1", lc, 44100, 7, "6.1", samples=units("6.1", 20), findings=[], extra=[chnl(positions=(2, 0, 1, 4, 5, 10, 3), objects=0)], ffprobe_layout=FFPROBE_6_1,
              fields={CHNL: AAC_6_1},
              skip={"faad": "faad 2.11.2 decodes no raw data block of a channel configuration 11 file and prints nothing (observed as a black box).", "faad_trace": "faad 2.11.2 decodes no raw data block of a channel configuration 11 file and prints nothing (observed as a black box).", "mp4box": "MP4Box 2.2 reports \"not enough bytes in box chnl\" and skips the box (observed), so its box list lacks it."}),
        plain("chnl-omitted", "AAC LC 5.1 with a chnl box that gives ChannelConfiguration 6 but omits its sixth channel, the LFE: 5.0 "
              "against the configuration's 5.1, a warning.", five, "5.1", lc, 48000, 6, "5.1", samples=units("5.1", 20), extra=[chnl(defined=6, omitted=1 << 5)],
              findings=[[DIFFERS, "states 5.0 (front center, front left, front right, back left, back right)"]],
              fields={CHNL: "5.0 (front center, front left, front right, back left, back right)", CHNL + "/Omitted Channels": "0x0000000000000020"},
              faad="LC AAC", skip={"ffprobe": "ffmpeg 6.1 does not read a chnl box that omits channels (\"Not yet implemented\")."}),
        plain("chnl-positions", "AAC LC stereo with a chnl box that lists a speaker position per channel (0, left front, and 1, right front) "
              "and an object count of 0.", asc(2, 44100, 2), "stereo", lc, 44100, 2, "Stereo", findings=[],
              extra=[chnl(positions=(0, 1), objects=0)],
              fields={CHNL: "stereo (front left, front right)", CHNL + "/Stream Structure": "3 (channels and objects)",
                      CHNL + "/Speaker Position": "0 (left front)", CHNL + "/Object Count": "0"}, faad="LC AAC",
              skip={"mp4box": "MP4Box 2.2 reports \"not enough bytes in box chnl\" and skips the box (observed), so its box list lacks it."}),
        plain("chnl-v1-defined", "AAC LC 5.1 with a chnl box of version 1 that gives ChannelConfiguration 6 in the order ISO/IEC 23091-3 lists it, and a base channel count of 6.",
              five, "5.1", lc, 48000, 6, "5.1", samples=units("5.1", 20), findings=[], extra=[chnl_v1(defined=6, base=6)],
              fields={CHNL: AAC_5_1, CHNL + "/Base Channel Count": "6 channels", CHNL + "/Channel Order Definition": "0 (as ISO/IEC 23091-3 lists the configuration)"}, faad="LC AAC", skip=SKIP_CHNL_V1),
        plain("chnl-v1-codec-order", "AAC LC 5.1 with a chnl box of version 1 that gives ChannelConfiguration 6 in the codec's default order and omits no channel.",
              five, "5.1", lc, 48000, 6, "5.1", samples=units("5.1", 20), findings=[], extra=[chnl_v1(defined=6, order=1, omitted=0, base=6)],
              fields={CHNL: AAC_5_1, CHNL + "/Channel Order Definition": "1 (the codec's default order)", CHNL + "/Omitted Channels": "0x0000000000000000"}, faad="LC AAC", skip=SKIP_CHNL_V1),
        plain("chnl-v1-positions", "AAC LC stereo with a chnl box of version 1 that lists two speaker positions (left and right front) and a base channel count of 3: one object beside them.",
              asc(2, 44100, 2), "stereo", lc, 44100, 2, "Stereo", findings=[], extra=[chnl_v1(positions=(0, 1), objects=1)],
              fields={CHNL: "stereo (front left, front right)", CHNL + "/Stream Structure": "3 (channels and objects)", CHNL + "/Base Channel Count": "3 channels",
                      CHNL + "/Layout Channel Count": "2 channels"}, faad="LC AAC", skip=SKIP_CHNL_V1),
        plain("dmix-version-0", "AAC LC 5.1 with a chnl box (ChannelConfiguration 6) and a dmix box of version 0: one downmix to stereo, its LFE coefficients in Table 10's codes.",
              five, "5.1", lc, 48000, 6, "5.1", samples=units("5.1", 20), findings=[], extra=[chnl(defined=6), dmix([(2, 1, [(0, 15, 6, 10, 15, 5), (15, 0, 6, 15, 10, 15)])])],
              fields={STSD + "/dmix": "to 2 channels", STSD + "/dmix/Downmix/Downmix ID": "1", STSD + "/dmix/Downmix/Coefficients": "channel 1: 0.0 dB, off, -3.0 dB, -5.0 dB, off, 0.0 dB"},
              faad="LC AAC", skip=SKIP_DMIX),
        plain("dmix-version-1", "AAC LC 5.1 with a chnl box (version 1, ChannelConfiguration 6) and a dmix box of version 1: a downmix to stereo with stored coefficients and one to "
              "mono whose coefficients are in the stream.", five, "5.1", lc, 48000, 6, "5.1", samples=units("5.1", 20), findings=[],
              extra=[chnl_v1(defined=6, base=6), dmix([(2, 1, [(11, 31, 5, 17, 31, 31), (31, 11, 5, 31, 17, 31)]), (1, 2, 1)], version=1)],
              fields={STSD + "/dmix": "to 2 channels, to 1 channel", STSD + "/dmix/Downmix/Coefficients": "channel 1: -3.0 dB, off, 0.0 dB, -6.0 dB, off, off"},
              faad="LC AAC", skip={**SKIP_CHNL_V1, **SKIP_DMIX}),
        plain("dmix-version-unknown", "AAC LC stereo with a dmix box of version 2, which ISO/IEC 14496-12 does not define.", asc(2, 44100, 2), "stereo", lc, 44100, 2, "Stereo",
              extra=[dmix([(1, 1, [(6, 6)])], version=2)], findings=[["mp4.dmix-version-not-read", "is of version 2, which is not read"]], fields={}, faad="LC AAC", skip=SKIP_DMIX),
        plain("dmix-reserved-id", "AAC LC stereo with a dmix box of version 0 whose downmix_ID is 0, which is reserved.", asc(2, 44100, 2), "stereo", lc, 44100, 2, "Stereo",
              extra=[dmix([(1, 0, [(6, 6)])])], findings=[["mp4.dmix-reserved-id", "has downmix_ID 0, which"]], fields={}, faad="LC AAC", skip=SKIP_DMIX),
    ]


def usac_config():
    """UsacConfig (ISO/IEC 23003-3 5.2): 44100 Hz, 1024 core samples with 2:1 SBR, stereo, one channel pair element with SBR and stereoConfigIndex
    0, no configuration extension."""
    bits = Bits()
    bits.put(31, 5).put(42 - 32, 6).put(rate_index(44100), 4).put(2, 4)
    bits.put(rate_index(44100), 5).put(3, 3).put(2, 5)
    bits.put(0, 4)  # numElements - 1 = 0
    bits.put(1, 2)  # ID_USAC_CPE
    bits.put(0, 1).put(1, 1)  # tw_mdct, noiseFilling
    bits.put(0, 1).put(0, 1).put(0, 1)  # harmonicSBR, bs_interTes, bs_pvc
    bits.put(5, 4).put(9, 4).put(0, 1).put(0, 1)  # dflt_start_freq, dflt_stop_freq, no header extras
    bits.put(0, 2)  # stereoConfigIndex
    bits.put(0, 1)  # usacConfigExtensionPresent
    return bits.align().bytes()


def silent_usac_units(count, independent_length, dependent_length, default_header_bit=None):
    """Access units that code silence: every tool's coded values are zero bits, which are valid (the delta codewords are all zeros), so only the
    lengths matter; usacIndependencyFlag leads every tenth unit, and where the unit holds an SBR header, the bit that says it is the default one."""
    units = []
    for i in range(count):
        independent = i % 10 == 0
        unit = bytearray(independent_length if independent else dependent_length)
        if independent:
            unit[0] |= 0x80
            if default_header_bit is not None:
                unit[default_header_bit // 8] |= 0x80 >> (default_header_bit % 8)
        units.append(bytes(unit))
    return units


def xhe():
    config = usac_config()
    samples = silent_usac_units(30, 19, 19, default_header_bit=63)
    entry = aac_entry(config, 44100, 2)
    track = Track(1, samples, 44100, 2, entry, durations=[2048] * 30)
    data, records, offsets = movie([track], ftyp_box=ftyp(b"mp42", 0, (b"mp42", b"isom")))
    return "xhe-aac-config", data, {
        "description": "Extended HE-AAC: audio object type 42 with a UsacConfig of one channel pair element with 2:1 SBR; each access unit starts with usacIndependencyFlag.",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)),
        "streams": [stream("Extended HE-AAC (USAC)", 44100, 2, "Stereo", 30 * 2048, vbr=True)],
        "units": unit_list(offsets[0], samples, 10),
        "fields": {ASC + "/Audio Object Type": "42 (USAC)", ASC + "/UsacConfig/Core SBR Frame Length Index": "3 (1024 core samples, 2:1 SBR, 2048 output samples)",
                   ASC + "/UsacConfig/UsacDecoderConfig": "1 element", ASC + "/UsacConfig/UsacDecoderConfig/Element": "CPE"},
        # The one Extended HE-AAC file of these muxers kept without an stss box, as FAAC 3.2's are.
        "findings": [["aac.usac-sync-sample-dependent", "track without an stss box"]],
        "crosscheck": {"ffprobe": False, "mp4box": True, "mp4box_samples": True, "faad": None,
                       "skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
                                "faad": "faad2 2.11 does not read USAC configurations (it fails to open the file)."}},
    }


# exhale's loudness info (ISO/IEC 23003-4 loudnessInfoSet) as its bitStreamWriter.cpp writes it without SBR: one loudnessInfo with a sample
# peak and one program loudness measurement, then loudnessInfoSetExtPresent set and a terminating extension type to fill 9 bytes.
EXHALE_LOUDNESS = bytes.fromhex("001000530823385C00")


def usac_layout_config(fill_element):
    """UsacConfig (ISO/IEC 23003-3 5.2): 44100 Hz, 1024 samples without SBR, stereo; an audio pre-roll extension element with an empty
    configuration, a channel pair element with noise filling, a fill extension element where fill_element is set, and a loudness info
    configuration extension."""
    bits = Bits()
    bits.put(31, 5).put(42 - 32, 6).put(rate_index(44100), 4).put(2, 4)
    bits.put(rate_index(44100), 5).put(1, 3).put(2, 5)
    bits.put(2 if fill_element else 1, 4)  # numElements - 1
    bits.put(3, 2).put(3, 4).put(0, 4).put(0, 1).put(0, 1)  # ID_USAC_EXT, ID_EXT_ELE_AUDIOPREROLL, no config, no default length, no fragmentation
    bits.put(1, 2).put(0, 1).put(1, 1)  # ID_USAC_CPE, tw_mdct, noiseFilling
    if fill_element:
        bits.put(3, 2).put(0, 4).put(0, 4).put(0, 1).put(0, 1)  # ID_USAC_EXT, ID_EXT_ELE_FILL
    bits.put(1, 1).put(0, 2).put(2, 4).put(len(EXHALE_LOUDNESS), 4)  # one configuration extension: ID_CONFIG_EXT_LOUDNESS_INFO
    for byte in EXHALE_LOUDNESS:
        bits.put(byte, 8)
    return bits.align().bytes()


def xhe_layouts():
    """The element layout exhale writes, which names it as the encoder, the same with the fill element Fraunhofer's demonstration files and
    libxaac write, which names none, exhale's layout with a tool atom that names other software, the same with a tool atom that names software that cannot write Extended HE-AAC, and MPEG Surround 2-1-2."""
    out = []
    for name, description, fill_element, tool, encoder, findings in [
        ("xhe-aac-exhale-layout", "Extended HE-AAC whose UsacConfig has the layout exhale writes: an audio pre-roll element first, then a channel pair "
         "element, no fill element, and loudness info as its only configuration extension. It names exhale as the encoder with medium "
         "confidence.", False, None, ("exhale", "Medium"), []),
        ("xhe-aac-fill-element", "Extended HE-AAC with exhale's layout but for a fill element after the channel pair element, as Fraunhofer's "
         "demonstration files and libxaac write: no encoder is named.", True, None, None, []),
        ("xhe-aac-exhale-layout-claim", "exhale's layout of the UsacConfig with a tool atom that names other software: the stream's evidence "
         "names exhale as the encoder and the tool atom names the writer, two facts that do not conflict.", False, "hand-built", ("exhale", "Medium"),
         []),
        ("xhe-aac-writer-other-format", "exhale's layout of the UsacConfig with a tool atom that names FAAC 1.30: the stream's evidence "
         "names exhale as the encoder, and FAAC, which writes AAC and not Extended HE-AAC, as the writer, which is a finding of its own.", False, "FAAC 1.30", ("exhale", "Medium"),
         [["aac.writer-other-format", "which writes AAC, not Extended HE-AAC (USAC)"]]),
    ]:
        config = usac_layout_config(fill_element)
        samples = silent_usac_units(30, 8, 8)
        track = Track(1, samples, 44100, 2, aac_entry(config, 44100, 2), extra=sync_table(samples))
        extra = [udta(ilst_meta(text_item(b"\xa9too", tool)))] if tool else []
        data, records, offsets = movie([track], ftyp_box=ftyp(b"mp42", 0, (b"mp42", b"isom")), moov_extra=extra)
        elements = ASC + "/UsacConfig/UsacDecoderConfig"
        out.append((name, data, {
            "description": description, "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)),
            "streams": [stream("Extended HE-AAC (USAC)", 44100, 2, "Stereo", 30 * 1024, vbr=True, encoder=encoder, writer=(tool, "Low") if tool else None)],
            "units": unit_list(offsets[0], samples, 10),
            "fields": {elements: f"{3 if fill_element else 2} elements", elements + "/Element[0]/Extension Element Type": "3 (audio pre-roll)",
                       elements + "/Element[1]": "CPE", ASC + "/UsacConfig/UsacConfigExtension/Extension Type": "2 (loudness info)"},
            "findings": findings,
            "crosscheck": {"ffprobe": False, "mp4box": True, "mp4box_samples": True, "faad": None,
                           "skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
                                    "faad": "faad2 2.11 does not read USAC configurations (it fails to open the file)."}},
        }))
    return out + [xhe_mps212(), xhe_mps212(3), xhe_mps212(3, 'harmonic'), xhe_mps212(3, 'tes')]


UNIT_LENGTH_INDEX3 = {None: (16, 16), 'harmonic': (17, 17), 'tes': (17, 17)}

# Bit of a unit where the first envelope of the first channel says whether inter-TES is used (the two bits after it are its mode); the same in independent and dependent units.
TES_BIT = 91


def set_bit(unit, position):
    unit = bytearray(unit)
    unit[position // 8] |= 0x80 >> (position % 8)
    return bytes(unit)


def xhe_mps212(index=2, variant=None):
    """A channel pair element with MPEG Surround 2-1-2 stereo and residual coding (stereoConfigIndex 2, or 3 where the SBR runs after the upmix), whose
    Mps212Config is read, then a fill element: Fraunhofer's encoder writes MPEG Surround 2-1-2 at low rates, exhale never."""
    bits = Bits()
    bits.put(31, 5).put(42 - 32, 6).put(rate_index(44100), 4).put(2, 4)
    bits.put(rate_index(44100), 5).put(3, 3).put(2, 5)  # 2:1 SBR, stereo
    bits.put(2, 4)  # numElements - 1
    bits.put(3, 2).put(3, 4).put(0, 4).put(0, 1).put(0, 1)  # ID_USAC_EXT, ID_EXT_ELE_AUDIOPREROLL
    bits.put(1, 2).put(0, 1).put(1, 1)  # ID_USAC_CPE, tw_mdct, noiseFilling
    # SbrConfig: harmonicSBR, bs_interTes, bs_pvc, then the default header without extras
    bits.put(int(variant == 'harmonic'), 1).put(int(variant == 'tes'), 1).put(0, 1).put(15, 4).put(9, 4).put(0, 1).put(0, 1)
    bits.put(index, 2)  # stereoConfigIndex 2 or 3: MPEG Surround 2-1-2 with residual coding
    # Mps212Config: bsFreqRes 2, bsFixedGainDMX 0, bsTempShapeConfig 2, bsDecorrConfig 0, bsHighRateMode 1, bsPhaseCoding 0,
    # bsOttBandsPhasePresent 1 with bsOttBandsPhase 7, bsResidualBands 5, bsPseudoLr 1, bsEnvQuantMode 0.
    bits.put(2, 3).put(0, 3).put(2, 2).put(0, 2).put(1, 1).put(0, 1).put(1, 1).put(7, 5).put(5, 5).put(1, 1).put(0, 1)
    bits.put(3, 2).put(0, 4).put(0, 4).put(0, 1).put(0, 1)  # ID_USAC_EXT, ID_EXT_ELE_FILL
    bits.put(0, 1)  # usacConfigExtensionPresent
    config = bits.align().bytes()
    independent_length, dependent_length = (13, 13) if index == 2 else UNIT_LENGTH_INDEX3[variant]
    samples = silent_usac_units(30, independent_length, dependent_length, default_header_bit=64)
    if variant == 'tes':
        samples = [set_bit(set_bit(unit, TES_BIT), TES_BIT + 2) for unit in samples]
    track = Track(1, samples, 44100, 2, aac_entry(config, 44100, 2), durations=[2048] * 30, extra=sync_table(samples))
    data, records, offsets = movie([track], ftyp_box=ftyp(b"mp42", 0, (b"mp42", b"isom")))
    pair = ASC + "/UsacConfig/UsacDecoderConfig/Element[1]"
    mps = pair + "/Mps212Config"
    name = "xhe-aac-mps212" if index == 2 else "xhe-aac-mps212-sbr-after-upmix" + {None: "", "harmonic": "-harmonic", "tes": "-inter-tes"}[variant]
    silence = ("Hand-built units that code silence (every tool's values are zero bits): the output is the SBR noise floor made after the upmix, about -87 dBFS, and the upmix sees zeros. "
               "Built by make_mp4_fixtures.py; no encoder is named.")
    refused = ("Hand-built units that code silence (every tool's values are zero bits); the decoder refuses the stream, so there is no output. Built by make_mp4_fixtures.py; no encoder is named.")
    silence_tes = silence.replace("every tool's values", "every other tool's values")
    descriptions = {
        (2, None): "Extended HE-AAC with 2:1 SBR whose channel pair element uses MPEG Surround 2-1-2 with residual coding: its Mps212Config is read and the fill element after it too. No encoder is named.",
        (3, None): "Extended HE-AAC with 2:1 SBR whose channel pair element uses MPEG Surround 2-1-2 with residual coding and stereoConfigIndex 3 (the SBR data of the pair follows the core and its high band is made after the upmix): "
                   "its Mps212Config is read and the fill element after it too. " + silence,
        (3, "harmonic"): "Hand-built, and kept only for the refusal: harmonic SBR in the configuration with stereoConfigIndex 3, which the decoder refuses because harmonic SBR after the MPEG Surround upmix is not defined by ISO/IEC 23003-3 "
                         "(every unit codes sbrPatchingMode 0 and zero values). " + refused,
        (3, "tes"): "The same with inter-TES in the configuration and in the first envelope of the first channel of every unit (mode 1), derived by setting those bits, which the high band after the upmix takes as the single channel element does. "
                    "The comparison with libxaac runs at the noise floor (about -87 dBFS, one LSB of 16 bits), not on signal. " + silence_tes,
    }
    return name, data, {
        "description": descriptions[(index, variant)],
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)),
        "streams": [stream("Extended HE-AAC (USAC)", 44100, 2, "Stereo", 30 * 2048, vbr=True)],
        "units": unit_list(offsets[0], samples, 10),
        "fields": {ASC + "/UsacConfig/UsacDecoderConfig": "3 elements", pair + "/Stereo Config Index": str(index),
                   mps + "/Frequency Resolution": "2 (20 parameter bands)", mps + "/Temporal Shaping Config": "2", mps + "/OTT Bands Phase": "7",
                   mps + "/Residual Bands": "5", mps + "/HasPseudoLr": "true", mps + "/Envelope Quantization Mode": "0",
                   ASC + "/UsacConfig/UsacDecoderConfig/Element[2]/Extension Element Type": "0 (fill)", ASC + "/UsacConfig/HasConfigExtension": "false"},
        "findings": [],
        "crosscheck": {"ffprobe": False, "mp4box": True, "mp4box_samples": True, "faad": None,
                       "skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
                                "faad": "faad2 2.11 does not read USAC configurations (it fails to open the file)."}},
    }


def eld():
    """AAC ELD (object type 39) with ELDSpecificConfig: 480 samples, no low-delay SBR, no extensions, epConfig 0."""
    bits = Bits()
    bits.put(31, 5).put(39 - 32, 6).put(rate_index(48000), 4).put(1, 4)
    bits.put(1, 1).put(0, 1).put(0, 1).put(0, 1).put(0, 1)  # frameLengthFlag 480, resilience flags, ldSbrPresentFlag
    bits.put(0, 4)  # ELDEXT_TERM
    bits.put(0, 2)  # epConfig
    config = bits.align().bytes()
    samples = [bytes((i * 7) % 30 + 40) for i in range(20)]
    track = Track(1, samples, 48000, 1, aac_entry(config, 48000, 1), durations=[480] * 20)
    data, records, offsets = movie([track])
    return "eld", data, {
        "description": "AAC ELD, mono, 48000 Hz, 480 samples per frame: an error resilient object type, whose access units have no element IDs.",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)),
        "streams": [stream("ER AAC ELD", 48000, 1, "Mono", 20 * 480, vbr=True)],
        "units": unit_list(offsets[0], samples, 10),
        "fields": {ASC + "/Audio Object Type": "39 (ER AAC ELD)", ASC + "/Frame Length": "480 samples", ASC + "/HasLowDelaySbr": "false", ASC + "/Error Protection Config": "0"},
        "findings": [],
        "crosscheck": {"ffprobe": True, "mp4box": True, "faad": None,
                       "skip": {"faad": "faad2 decodes ER AAC LD but not ELD."}},
    }


def layout_variants():
    lc = asc(2, 44100, 2, sbr=False, signaling="backward")
    out = []
    samples = units("stereo", 30)
    track = Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2, average=128000, maximum=160000))
    data, records, offsets = movie([track], moov_first=False, wide=True, large_mdat=True)
    out.append(("co64-largesize", data, {
        "description": "64-bit chunk offsets (co64) and an mdat box with a 64-bit size (size 1 and largesize), before moov.",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)),
        "streams": [stream("AAC LC", 44100, 2, "Stereo", 30 * 1024, vbr=True)],
        "units": unit_list(offsets[0], samples, 10),
        "fields": {"MP4/mdat/Size": "1 (a 64-bit size follows)", "MP4/mdat/Large Size": f"{next(s for p, o, s in records if p == 'mdat')} bytes",
                   "MP4/moov/trak/mdia/minf/stbl/co64": "3 chunks", ESDS + "/Average Bitrate": "128000 bit/s"},
        "findings": [MOOV_AFTER], "crosscheck": {"ffprobe": True, "mp4box": True, "faad": None,
                                                 "skip": {"faad": "faad2's MP4 reader does not read 64-bit box sizes or chunk offsets.",
                                                          "faad_trace": "faad2's MP4 reader does not read 64-bit box sizes or chunk offsets."}},
    }))

    track = Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2))
    data, records, offsets = movie([track], moov_first=False)
    out.append(("moov-after-mdat", data, {
        "description": "moov after mdat: playable, but a player must reach the end of the file first.",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)),
        "streams": [stream("AAC LC", 44100, 2, "Stereo", 30 * 1024, vbr=True)],
        "units": unit_list(offsets[0], samples, 10), "fields": {},
        "findings": [MOOV_AFTER], "crosscheck": {"ffprobe": True, "mp4box": True, "faad": faad_line("LC AAC", 2, 44100)},
    }))

    # Two tracks whose chunks alternate in mdat, so each track's samples are not contiguous.
    first = Track(1, units("stereo", 24), 44100, 2, aac_entry(lc, 44100, 2), chunk=6)
    second = Track(2, units("mono", 18, step=11), 22050, 1, aac_entry(asc(2, 22050, 1, sbr=False, signaling="backward"), 22050, 1), chunk=6)
    data, records, offsets = movie([first, second])
    out.append(("two-tracks", data, {
        "description": "Two audio tracks, stereo at 44100 Hz and mono at 22050 Hz, with their chunks interleaved in mdat.",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)),
        "streams": [stream("AAC LC", 44100, 2, "Stereo", 24 * 1024, vbr=True), stream("AAC LC", 22050, 1, "Mono", 18 * 1024, vbr=True)],
        "units": unit_list(offsets[0], first.samples, 6) + unit_list(offsets[1], second.samples, 6), "fields": {},
        "findings": [], "crosscheck": {"ffprobe": True, "mp4box": True, "faad": faad_line("LC AAC", 2, 44100),
                                       "skip": {"faad_trace": "faad2 decodes the first track only."}},
    }))
    return out


def gapless():
    lc = asc(2, 44100, 2, sbr=False, signaling="backward")
    out = []
    # 2112 samples of encoder delay, 44100 samples of audio (one second), the rest padding, as Apple's encoder counts them.
    samples = units("stereo", 46)
    total = 46 * 1024
    delay, length = 2112, 44100
    padding = total - delay - length
    smpb = f" 00000000 {delay:08X} {padding:08X} {length:016X} 00000000 00000000 00000000 00000000 00000000 00000000 00000000 00000000".encode()
    for name, description, edits, value, finding in [
        ("edit-list-itunsmpb", "An edit list and iTunSMPB that agree: 2112 samples of encoder delay, one second of audio, the rest padding.",
         [(1000, delay)], smpb, None),
        ("gapless-disagree", "An edit list that skips 1024 samples while iTunSMPB gives 2112 samples of encoder delay.",
         [(1000, 1024)], smpb, ["mp4.gapless-disagree", "skips 1024 samples at the start, but iTunSMPB gives an encoder delay of 2112"]),
        ("itunsmpb-only", "iTunSMPB without an edit list.", None, smpb, None),
    ]:
        track = Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2), edits=edits, extra=[sgpd_roll(-1), sbgp(len(samples))])
        meta = udta(ilst_meta(text_item(b"\xa9too", "hand-built"), freeform("iTunSMPB", value)))
        data, records, offsets = movie([track], moov_extra=[meta])
        fields = {"MP4/moov/trak/Gapless/Encoder Delay (iTunSMPB)": f"{delay} samples", "MP4/moov/trak/Gapless/Encoder Padding (iTunSMPB)": f"{padding} samples",
                  "MP4/moov/trak/Gapless/Samples (iTunSMPB)": f"{length} samples", "MP4/moov/trak/Gapless/Roll Distance": "-1 samples",
                  "MP4/moov/udta/meta/iTunes Metadata/iTunSMPB/data/Value/Encoder Delay": f"{delay} samples"}
        if edits:
            fields["MP4/moov/trak/Gapless/Encoder Delay (Edit List)"] = f"{edits[0][1]} samples"
            fields["MP4/moov/trak/Gapless/Samples (Edit List)"] = f"{length} samples"
        out.append((name, data, {
            "description": description, "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)),
            "streams": [stream("AAC LC", 44100, 2, "Stereo", total, vbr=True, writer=("hand-built", "Low"))],
            "units": unit_list(offsets[0], samples, 10), "fields": fields,
            "findings": [finding] if finding else [], "crosscheck": {"ffprobe": True, "mp4box": True, "faad": faad_line("LC AAC", 2, 44100)},
        }))
    return out


def too_lavc():
    """ffmpeg's AAC encoder signs an access unit (every 256th, unless bit-exact) with its identification in a fill element before the channel
    pair element. The tool atom is set to an encoder ID and name to exercise the rule that such text names the encoder; ffmpeg's muxer writes
    its Lavf version there by default."""
    text = b"Lavc60.31.102"
    bits = Bits()
    # The layout of the first access unit of tests/fixtures/aac/ffmpeg-adts.aac (ffmpeg 6.1.1's encoder): the fill element's count (len + 2, with
    # the escape count past 14), the extension type EXT_FILL, padding up to a byte boundary (3 + 4 + 8 + 4 bits put, so 5), the name, and
    # zeros, then the first channel pair element.
    bits.put(6, 3).put(15, 4).put(len(text) + 2 - 14, 8).put(0, 4).put(0, 5)
    for byte in text:
        bits.put(byte, 8)
    bits.put(0, 7)
    cpe(bits)
    bits.put(7, 3)
    lc = asc(2, 44100, 2, sbr=False, signaling="backward")
    samples = [bits.align().bytes()] + units("stereo", 29)
    track = Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2))
    data, records, offsets = movie([track], moov_extra=[udta(ilst_meta(text_item(b"\xa9too", text.decode() + " aac")))])
    return [("aac-too-lavc", data, {
        "description": "AAC LC with ffmpeg's signature in a fill element of its first access unit, laid out as the first access unit of tests/fixtures/aac/ffmpeg-adts.aac shows it, and a tool atom set to "
                       "a libavcodec encoder ID: the atom adds to the encoder's evidence and names no writer.",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)),
        "streams": [stream("AAC LC", 44100, 2, "Stereo", 30 * 1024, vbr=True, encoder=("FFmpeg (Lavc60.31.102)", "High"))],
        "units": unit_list(offsets[0], samples, 10), "fields": {},
        "findings": [], "crosscheck": {"ffprobe": True, "mp4box": True, "faad": faad_line("LC AAC", 2, 44100)},
    })]


def metadata():
    lc = asc(2, 44100, 2, sbr=False, signaling="backward")
    samples = units("stereo", 20)
    jpeg = b"\xff\xd8\xff\xe0" + bytes(28) + b"\xff\xd9"
    png = b"\x89PNG\r\n\x1a\n" + bytes(24)
    encoding = b"vers" + u32(1) + b"acbf" + u32(2) + b"brat" + u32(256000) + b"cdcv" + u32(0x00010700)
    items = [
        text_item(b"\xa9nam", "Hand-built title"),
        item(b"\xa9ART", data_atom(2, "Artist in UTF-16".encode("utf-16-be"))),
        item(b"soar", data_atom(4, "Sort artist".encode())),
        item(b"sonm", data_atom(5, "Sort title".encode("utf-16-be"))),
        item(b"trkn", data_atom(0, u16(0) + u16(3) + u16(12) + u16(0))),
        item(b"disk", data_atom(0, u16(0) + u16(1) + u16(2))),
        item(b"gnre", data_atom(0, u16(18))),
        item(b"tmpo", data_atom(21, u16(120))),
        item(b"cpil", data_atom(21, u8(1))),
        item(b"rtng", data_atom(21, u8(0xFF))),
        item(b"plID", data_atom(21, struct.pack(">q", -2))),
        item(b"cnID", data_atom(22, u32(4000000000))),
        item(b"geID", data_atom(22, u8(7))),
        item(b"covr", data_atom(13, jpeg), data_atom(14, png), data_atom(27, b"BM" + bytes(14))),
        item(b"xi08", data_atom(65, struct.pack(">b", -5))),
        item(b"xi16", data_atom(66, struct.pack(">h", -300))),
        item(b"xi32", data_atom(67, struct.pack(">i", -70000))),
        item(b"xi64", data_atom(74, struct.pack(">q", -5000000000))),
        item(b"xu08", data_atom(75, u8(200))),
        item(b"xu16", data_atom(76, u16(60000))),
        item(b"xu32", data_atom(77, u32(4000000000))),
        item(b"xu64", data_atom(78, u64(9000000000))),
        item(b"xf32", data_atom(23, struct.pack(">f", 1.5))),
        item(b"xf64", data_atom(24, struct.pack(">d", -2.25))),
        item(b"xpnt", data_atom(70, struct.pack(">ff", 1.0, 2.0))),
        item(b"xrct", data_atom(72, struct.pack(">ffff", 0, 0, 640, 480))),
        item(b"xsjs", data_atom(3, b"S-JIS text")),
        item(b"xbin", data_atom(0, bytes(range(8)))),
        freeform("iTunNORM", b" 00000150 00000160 00001000 00001100 00007D00 00007D00 00007FFF 00007FFF 00007D00 00007D00"),
        freeform("Encoding Params", encoding, kind=0),
        freeform("Custom", b"A freeform text", mean=b"org.example"),
    ]
    track = Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2))
    data, records, offsets = movie([track], moov_extra=[udta(ilst_meta(*items))])
    tag = "MP4/moov/udta/meta/iTunes Metadata"
    fields = {
        tag: "31 items",
        tag + "/Title": "Hand-built title", tag + "/Artist": "Artist in UTF-16", tag + "/Sort Artist": "Sort artist", tag + "/Sort Title": "Sort title",
        tag + "/Track Number": "3 of 12", tag + "/Disc Number": "1 of 2", tag + "/Genre (ID3v1)": "18 (ID3v1 genre 17)", tag + "/Tempo": "120",
        tag + "/Compilation": "1", tag + "/Content Rating": "-1", tag + "/Playlist ID": "-2", tag + "/Catalog ID": "4000000000", tag + "/Genre ID": "7",
        tag + "/Cover Art/data[0]": "JPEG image, 34 bytes", tag + "/Cover Art/data[1]": "PNG image, 32 bytes", tag + "/Cover Art/data[2]": "BMP image, 16 bytes",
        tag + "/xi08": "-5", tag + "/xi16": "-300", tag + "/xi32": "-70000", tag + "/xi64": "-5000000000", tag + "/xu08": "200", tag + "/xu16": "60000",
        tag + "/xu32": "4000000000", tag + "/xu64": "9000000000", tag + "/xf32": "1.500", tag + "/xf64": "-2.250", tag + "/xpnt": "1, 2",
        tag + "/xrct": "0, 0, 640, 480", tag + "/xsjs": "S-JIS text", tag + "/xbin": "0x0001020304050607",
        tag + "/iTunNORM/data/Data Type": "1 (UTF-8)",
        tag + "/Encoding Params/data/Value/Bitrate Mode": "2 (constrained VBR)", tag + "/Encoding Params/data/Value/Bitrate": "256000 bit/s",
        tag + "/Encoding Params/data/Value/Version": "1", tag + "/Encoding Params/data/Value/Codec Version": "0x00010700",
        tag + "/Custom": "A freeform text", tag + "/Custom/mean": "org.example",
    }
    return [("ilst-all-types", data, {
        "description": "iTunes metadata with every data type: UTF-8, UTF-16, their sort variants, S/JIS, implicit (track and disc number, ID3v1 genre, binary), "
                       "signed and unsigned integers of every width, floats, point, rectangle, JPEG, PNG and BMP images, and freeform atoms: iTunNORM, "
                       "Encoding Params and one of another mean. Encoding Params says constrained VBR, so the stream's bitrate is variable.",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)),
        "streams": [stream("AAC LC", 44100, 2, "Stereo", 20 * 1024, vbr=True)],
        "units": unit_list(offsets[0], samples, 10), "fields": fields, "findings": [],
        "crosscheck": {"ffprobe": True, "mp4box": True, "faad": faad_line("LC AAC", 2, 44100), "taglib": True},
    })]


def id3v24(frames):
    body = b""
    for frame_id, text in frames:
        payload = b"\x03" + text.encode("utf-8")
        size = len(payload)
        syncsafe = bytes([(size >> 21) & 0x7F, (size >> 14) & 0x7F, (size >> 7) & 0x7F, size & 0x7F])
        body += frame_id.encode() + syncsafe + b"\0\0" + payload
    size = len(body)
    return b"ID3\x04\x00\x00" + bytes([(size >> 21) & 0x7F, (size >> 14) & 0x7F, (size >> 7) & 0x7F, size & 0x7F]) + body


def id32():
    lc = asc(2, 44100, 2, sbr=False, signaling="backward")
    samples = units("stereo", 20)
    tag = id3v24([("TIT2", "Title in ID3"), ("TSSE", "LAME 3.100")])
    meta = fullbox("meta", 0, 0, b"", meta_hdlr(b"ID32"), fullbox("ID32", 0, 0, u16(((ord("e") - 0x60) << 10) | ((ord("n") - 0x60) << 5) | (ord("g") - 0x60)) + tag))
    track = Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2))
    data, records, offsets = movie([track], moov_extra=[meta])
    return [("id32", data, {
        "description": "An ID32 box (ID3 in MP4) in a meta box with the ID32 handler, holding an ID3v2.4 tag with a title and a TSSE frame. The TSSE "
                       "frame names LAME, which names the AAC stream's encoder with low confidence, as a claim alone does.",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)),
        "streams": [stream("AAC LC", 44100, 2, "Stereo", 20 * 1024, vbr=True, encoder=("LAME 3.100", "Low"))],
        "units": unit_list(offsets[0], samples, 10),
        "fields": {"MP4/moov/meta/ID32/Language": "eng", "MP4/moov/meta/ID32/ID3v2/TIT2": "Title in ID3"},
        "findings": [], "crosscheck": {"ffprobe": True, "mp4box": True, "faad": faad_line("LC AAC", 2, 44100)},
    })]


def mpeg_frames(count):
    """MPEG-1 Layer III frames at 128 kbps, 44100 Hz, stereo, without padding: 417 bytes each, silent (zero side information)."""
    frame = bytes([0xFF, 0xFB, 0x90, 0x00]) + bytes(413)
    return [frame] * count


def mp3_in_mp4():
    frames = mpeg_frames(12)
    entry = mp4a(2, 44100, esds(0x6B, None, 128000, 128000))
    track = Track(1, frames, 44100, 2, entry, durations=[1152] * 12, chunk=12)
    data, records, offsets = movie([track])
    return [("mp3-in-mp4", data, {
        "description": "MPEG-1 Layer III in MP4 (object type 0x6B), one chunk of 12 frames, which the MPEG audio parser reads as the same bytes in a file.",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)),
        "streams": [{"codec": "MPEG-1 Layer III", "sample_rate": 44100, "channels": 2, "channel_mode": "Stereo", "channel_layout": SPEAKERS[2],
                     "samples": 12 * 1152, "is_vbr": False}],
        "units": unit_list(offsets[0], frames, 12),
        "fields": {ESDS: "0x6B (MPEG-1 audio)"},
        "findings": [], "crosscheck": {"ffprobe": True, "mp4box": True, "faad": None, "skip": {"faad": "faad2 reads AAC only."}},
    })]


def ogg_opus_packets(name, count):
    """The first count audio packets of an Ogg Opus fixture (tests/fixtures/ogg), whole."""
    data = (ROOT / "ogg" / name).read_bytes()
    packets, current, position = [], bytearray(), 0
    while position + 27 <= len(data) and data[position:position + 4] == b"OggS":
        segments = data[position + 26]
        body = position + 27 + segments
        for i in range(segments):
            length = data[position + 27 + i]
            current += data[body:body + length]
            if length < 255:
                packets.append(bytes(current))
                current = bytearray()
            body += length
        position = body
    return packets[2:2 + count]


def dops(channels, pre_skip, rate, gain=0, family=0, streams=0, coupled=0, mapping=(), version=0):
    """The Opus specific box (dOps) of the Opus in ISO base media encapsulation: the identification header's fields, big-endian, without the magic."""
    body = u8(version) + u8(channels) + u16(pre_skip) + u32(rate) + struct.pack(">h", gain) + u8(family)
    if family:
        body += u8(streams) + u8(coupled) + bytes(mapping)
    return box(b"dOps", body)


def opus_in_mp4():
    out = []
    for name, source, count, channels, family, streams, coupled, mapping, mode, layout in (
            ("opus-stereo-in-mp4", "external-libopus-stereo-silk-20ms-fec.opus", 40, 2, 0, 0, 0, (), "Stereo", SPEAKERS[2]),
            ("opus-mono-in-mp4", "external-libopus-mono-silk-60ms-fec.opus", 12, 1, 0, 0, 0, (), "Mono", SPEAKERS[1]),
            ("opus-51-in-mp4", "external-opusenc-51.opus", 20, 6, 1, 4, 2, (0, 4, 1, 2, 3, 5), "5.1", ["front left", "front center", "front right", "back left", "back right", "LFE"])):
        packets = ogg_opus_packets(source, count)
        durations = [opus_packet_samples(p) for p in packets]
        entry = mp4a(channels, 48000, dops(channels, 312, 48000, 0, family, streams, coupled, mapping), format=b"Opus")
        track = Track(1, packets, 48000, channels, entry, durations=durations, chunk=10)
        data, records, offsets = movie([track])
        samples = sum(durations) - 312
        out.append((name, data, {
            "description": f"{channels} channel{'s' if channels > 1 else ''} of Opus in MP4: the Opus sample entry with its dOps box (pre-skip 312, mapping family {family}), {len(packets)} packets of "
                           f"{source} in chunks of 10, one packet a sample; the Opus parser reads the header the box holds as the identification header.",
            "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)),
            "streams": [{"codec": "Opus", "sample_rate": 48000, "channels": channels, "channel_mode": mode, "channel_layout": layout, "samples": samples, "is_vbr": True}],
            "units": unit_list(offsets[0], packets, 10),
            "fields": {"MP4/moov/trak/mdia/minf/stbl/stsd/Opus/dOps/Opus Head/Pre-skip": "312 samples"},
            "findings": [], "crosscheck": {"ffprobe": True, "mp4box": True, "faad": None, "skip": {"faad": "faad2 reads AAC only."}},
        }))
    return out


def opus_edit_list():
    """The packets of external-opusenc-96.opus in MP4 with an edit list that starts at the pre-skip and plays 72,000 samples (1.5 s): the track holds 76 packets of 960 samples, 72,960, so
    the edit leaves 648 samples at the end, which the end trimming takes; the stream's samples are 72,000, as the Ogg file's and as the edit list plays them."""
    packets = ogg_opus_packets("external-opusenc-96.opus", 1000)
    durations = [opus_packet_samples(p) for p in packets]
    entry = mp4a(2, 48000, dops(2, 312, 48000), format=b"Opus")
    track = Track(1, packets, 48000, 2, entry, durations=durations, chunk=10, edits=[(1500, 312)])
    data, records, offsets = movie([track])
    return [("opus-edit-list-in-mp4", data, {
        "description": "Opus in MP4 with an edit list: pre-skip 312 in the dOps box and the edit's media time, 1.5 s of presentation, so the 648 samples after it are the end trimming (the encapsulation, 4.4).",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)),
        "streams": [{"codec": "Opus", "sample_rate": 48000, "channels": 2, "channel_mode": "Stereo", "channel_layout": SPEAKERS[2], "samples": 72000, "is_vbr": True}],
        "units": unit_list(offsets[0], packets, 10),
        "fields": {"MP4/moov/trak/Gapless/Samples (Edit List)": "72000 samples", "MP4/moov/trak/Gapless/Encoder Padding (Edit List)": "648 samples"},
        "findings": [], "crosscheck": {"ffprobe": True, "mp4box": True, "faad": None, "skip": {"faad": "faad2 reads AAC only."}},
    })]


def opus_too_lavf():
    """Opus in MP4 with a tool atom of ffmpeg's muxer version, which names the writer as it does for AAC and AC-3 in MP4 (the Opus encapsulation has no comment header)."""
    packets = ogg_opus_packets("external-libopus-stereo-silk-20ms-fec.opus", 10)
    durations = [opus_packet_samples(p) for p in packets]
    entry = mp4a(2, 48000, dops(2, 312, 48000), format=b"Opus")
    track = Track(1, packets, 48000, 2, entry, durations=durations, chunk=10)
    data, records, offsets = movie([track], moov_extra=[udta(ilst_meta(text_item(b"\xa9too", "Lavf60.16.100")))])
    return [("opus-too-lavf-in-mp4", data, {
        "description": "Opus in MP4 with a tool atom that holds ffmpeg's muxer version: the atom names the writer, as it does for AAC and AC-3 in MP4.",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)),
        "streams": [stream("Opus", 48000, 2, "Stereo", sum(durations) - 312, vbr=True, writer=("FFmpeg (Lavf60.16.100)", "Low"))],
        "units": unit_list(offsets[0], packets, 10),
        "fields": {"MP4/moov/trak/mdia/minf/stbl/stsd/Opus/dOps/Opus Head/Pre-skip": "312 samples"},
        "findings": [], "crosscheck": {"ffprobe": True, "mp4box": True, "faad": None, "skip": {"faad": "faad2 reads AAC only."}},
    })]


def opus_version():
    """An Opus specific box of version 1, which the encapsulation does not define: the track is not read."""
    packets = ogg_opus_packets("external-libopus-stereo-silk-20ms-fec.opus", 10)
    durations = [opus_packet_samples(p) for p in packets]
    entry = mp4a(2, 48000, dops(2, 312, 48000, version=1), format=b"Opus")
    track = Track(1, packets, 48000, 2, entry, durations=durations, chunk=10)
    data, records, offsets = movie([track])
    return [("opus-dops-version-1-in-mp4", data, {
        "description": "An Opus specific box of version 1: the encapsulation defines version 0 only, so the analyzer reads none of its fields and does not analyze the track.",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)),
        "streams": [], "units": [], "fields": {},
        "findings": [["mp4.opus-version", "version 1"], ["mp4.codec-not-analyzed", "holds Opus"]],
        "crosscheck": {"ffprobe": False, "mp4box": False, "faad": None, "skip": {"faad": "faad2 reads AAC only.", "ffprobe": "FFmpeg refuses an Opus specific box that is not version 0, so it lists no packet.",
                                                                              "mp4box": "MP4Box 2.2 cannot read the file (the cross-check job found no box listing for it): the Opus specific box is not version 0, which the encapsulation defines only."}},
    })]


def opus_packet_samples(packet):
    """The samples at 48 kHz a packet holds (RFC 6716, section 3.1), from its TOC byte and frame count."""
    toc = packet[0]
    config = toc >> 3
    frame = [480, 960, 1920, 2880][config % 4] if config < 12 else [480, 960][config % 2] if config < 16 else [120, 240, 480, 960][config % 4]
    code = toc & 3
    frames = 1 if code == 0 else 2 if code in (1, 2) else packet[1] & 0x3F
    return frame * frames


def mp3_gap():
    """The frames of mp3-in-mp4 in two chunks with 16 bytes between them, which the MPEG audio parser does not read as one stretch."""
    frames = mpeg_frames(12)
    entry = mp4a(2, 44100, esds(0x6B, None, 128000, 128000))
    track = Track(1, frames, 44100, 2, entry, durations=[1152] * 12, chunk=6)
    data, records, offsets = movie([track])
    second = offsets[0][1]
    mdat = next(o for p, o, s in records if p == "mdat")
    stco_at = next(o for p, o, s in records if p.endswith("stco"))
    data = data[:second] + bytes(16) + data[second:]
    data = data[:mdat] + u32(struct.unpack(">I", data[mdat:mdat + 4])[0] + 16) + data[mdat + 4:]
    data = data[:stco_at + 20] + u32(second + 16) + data[stco_at + 24:]
    records = [(p, o, s + 16 if p == "mdat" else s) for p, o, s in records]
    result = hand_built(
        "mp3-two-chunks-gap", "MPEG-1 Layer III in MP4 (object type 0x6B), 12 frames in two chunks of 6 with 16 bytes between them: the MPEG audio parser reads the two stretches as one stream, "
        "and the bytes between them are no part of it.",
        data, records,
        [{"codec": "MPEG-1 Layer III", "sample_rate": 44100, "channels": 2, "channel_mode": "Stereo", "channel_layout": SPEAKERS[2], "samples": 12 * 1152, "is_vbr": False}],
        unit_list([offsets[0][0], second + 16], frames, 6),
        [], fields={ESDS: "0x6B (MPEG-1 audio)"},
        crosscheck={"ffprobe": True, "mp4box": True, "faad": None, "skip": {"faad": "faad2 reads AAC only."}})
    return [result]


def quicktime():
    lc = asc(2, 44100, 2, sbr=False, signaling="backward")
    out = []
    samples = units("stereo", 20)
    terminator = Box(b"\0\0\0\0")
    # QuickTime sound sample description version 1: 16 more bytes, then a wave box with frma, mp4a, esds and a terminator.
    v1 = mp4a(2, 44100, box("wave", b"", box("frma", b"mp4a"), box("mp4a", u32(0)), esds(0x40, lc), terminator), version=1, extra=u32(1024) + u32(0) + u32(0) + u32(2))
    # Version 2: the fields of version 0 hold fixed values, the rate is a 64-bit float, the channels a 32-bit count.
    v2_extra = u32(72) + struct.pack(">d", 44100.0) + u32(2) + u32(0x7F000000) + u32(0) + u32(0) + u32(0) + u32(1024)
    v2 = Box(b"mp4a", bytes(6) + u16(1) + u16(2) + u16(0) + u32(0) + u16(3) + u16(16) + struct.pack(">h", -2) + u16(0) + u32(0x10000) + v2_extra,
             [box("wave", b"", box("frma", b"mp4a"), esds(0x40, lc), terminator)])
    for name, entry, version, fields in [
        ("quicktime-sound-v1", v1, 1, {STSD + "/Samples per Packet": "1024", STSD + "/Version": "1"}),
        ("quicktime-sound-v2", v2, 2, {STSD + "/Audio Sample Rate": "44100.000 Hz", STSD + "/Audio Channels": "2", STSD + "/Version": "2"}),
    ]:
        track = Track(1, samples, 44100, 2, entry)
        data, records, offsets = movie([track], ftyp_box=ftyp(b"qt  ", 0x200, (b"qt  ",)))
        asc_path = STSD + "/wave/esds/ES_Descriptor/DecoderConfigDescriptor/DecoderSpecificInfo/AudioSpecificConfig"
        fields = dict(fields)
        fields[asc_path] = "AAC LC"
        out.append((name, data, {
            "description": f"A QuickTime movie (brand qt) with a sound sample description of version {version}, whose esds box sits in a wave box.",
            "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)),
            "streams": [stream("AAC LC", 44100, 2, "Stereo", 20 * 1024, vbr=True)],
            "units": unit_list(offsets[0], samples, 10), "fields": fields, "findings": [],
            "crosscheck": {"ffprobe": True, "mp4box": True, "faad": None, "skip": {"faad": "faad2's MP4 reader does not look for esds inside a wave box.",
                                                                                 "faad_trace": "faad2's MP4 reader does not look for esds inside a wave box."}},
        }))
    return out + quicktime_text()


def u16_of(data):
    return int.from_bytes(data, "big")


def route_fixtures():
    """The tracks of FLAC, Dolby TrueHD and PCM that ffmpeg wrote (make_external_mp4_fixtures.py), put into sample entries that disagree with them or that the analyzer cannot read, and
    QuickTime's linear PCM entry, which no writer at hand produces."""
    import make_external_mp4_fixtures as external

    def source(name):
        data = (MP4 / name).read_bytes()
        units, _, _, durations = external.tables(data)
        rows = {path.rsplit("/", 1)[-1]: (offset, size) for path, offset, size in external.boxes(data)}
        return data, [data[o:o + n] for o, n in units], durations, rows

    def audio_entry(format, channels, bits, rate_field, *children):
        return box(format, bytes(6) + u16(1) + u16(0) + u16(0) + u32(0) + u16(channels) + u16(bits) + u16(0) + u16(0) + rate_field, *children)

    out = []
    flac, frames, flac_durations, rows = source("external-ffmpeg-flac-in-mp4.mp4")
    dfla = flac[rows["dfLa"][0] + 12:rows["dfLa"][0] + rows["dfLa"][1]]
    flac_stream_entry = stream("FLAC", 22050, 2, external.flac_mode([f[:4] for f in frames]), sum(flac_durations), vbr=True)
    flac_stream_entry["channel_layout"] = ["front left", "front right"]

    track = Track(1, frames, 22050, 1, audio_entry(b"fLaC", 1, 24, u32(44100 << 16), fullbox("dfLa", 0, 0, dfla)), durations=flac_durations, chunk=10)
    data, records, offsets = movie([track])
    out.append(("flac-entry-differs-in-mp4", data, {
        "description": "FLAC in MP4 whose sample entry states 44,100 Hz, 1 channel and samples of 24 bits where the STREAMINFO block in its dfLa box has 22,050 Hz, 2 channels and 16 bits.",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)), "streams": [flac_stream_entry],
        "units": unit_list(offsets[0], frames, 10), "fields": {},
        "findings": [["mp4.sample-rate-differs", "states a sample rate of 44100 Hz, but its FLAC stream has 22050 Hz"], ["mp4.channels-differ", "states 1 channel, but its FLAC stream has 2"],
                     ["mp4.bit-depth-differs", "states samples of 24 bits, but its FLAC stream has 16"]],
        "crosscheck": {"ffprobe": True, "mp4box": True, "faad": None, "ffprobe_streams": False, "skip": {
            "faad": "faad2 reads AAC only.", "ffprobe_streams": "the sample entry and the STREAMINFO block disagree, and ffmpeg takes the figures of the entry"}}}))

    # A Vorbis comment block after STREAMINFO: libFLAC's vendor string and an ENCODER field name the encoder, as in a FLAC file.
    vendor = b"reference libFLAC 1.4.3 20230623"
    body = struct.pack("<I", len(vendor)) + vendor + struct.pack("<I", 1) + struct.pack("<I", 13) + b"TITLE=A title"
    comment = bytes([0x84]) + len(body).to_bytes(3, "big") + body
    commented = bytes([dfla[0] & 0x7F]) + dfla[1:] + comment
    track = Track(1, frames, 22050, 2, audio_entry(b"fLaC", 2, 16, u32(22050 << 16), fullbox("dfLa", 0, 0, commented)), durations=flac_durations, chunk=10)
    data, records, offsets = movie([track])
    out.append(("flac-vorbis-comment-in-mp4", data, {
        "description": "FLAC in MP4 whose dfLa box holds a Vorbis comment block after the STREAMINFO block, with libFLAC's vendor string: the tag is read as in a FLAC file and names the encoder.",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)),
        "streams": [dict(flac_stream_entry, encoder=["libFLAC 1.4.3 (20230623)", "High"])],
        "units": unit_list(offsets[0], frames, 10), "fields": {}, "findings": [],
        "crosscheck": {"ffprobe": True, "mp4box": True, "faad": None, "skip": {"faad": "faad2 reads AAC only."}}}))

    truehd, units, truehd_durations, rows = source("external-ffmpeg-truehd-in-mp4.mp4")
    dmlp = truehd[rows["dmlp"][0] + 8:rows["dmlp"][0] + rows["dmlp"][1]]
    thd_stream = stream("Dolby TrueHD", 48000, 1, "Mono", sum(truehd_durations), vbr=True)

    def mlpa(channels, rate, *children):
        # FFmpeg writes the sampling rate as a 32-bit integer where the entry has a 16.16 fixed-point number.
        return audio_entry(b"mlpa", channels, 16, u32(rate), *children)

    changed = dmlp[:4] + u16(u16_of(dmlp[4:6]) ^ 0x0100) + dmlp[6:]
    track = Track(1, units, 48000, 2, mlpa(2, 44100, box("dmlp", changed)), durations=truehd_durations, chunk=10)
    data, records, offsets = movie([track])
    out.append(("truehd-entry-differs-in-mp4", data, {
        "description": "Dolby TrueHD in MP4 whose sample entry states 44,100 Hz and 2 channels where the stream has 48,000 Hz and 1 channel, and whose dmlp box states another peak data rate than the first "
                       "major sync.",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)), "streams": [thd_stream],
        "units": unit_list(offsets[0], units, 10), "fields": {},
        "findings": [["mp4.sample-rate-differs", "states a sample rate of 44100 Hz, but its Dolby TrueHD stream has 48000 Hz"], ["mp4.channels-differ", "states 2 channels, but its Dolby TrueHD stream has 1"],
                     ["truehd.dmlp-differs", "a peak data rate of"]],
        "crosscheck": {"ffprobe": True, "mp4box": True, "faad": None, "ffprobe_streams": False, "skip": {
            "faad": "faad2 reads AAC only.", "ffprobe_streams": "the sample entry and the stream disagree, and ffmpeg takes the figures of the entry"}}}))
    track = Track(1, units, 48000, 1, mlpa(1, 48000, box("dmlp", dmlp[:6])), durations=truehd_durations, chunk=10)
    data, records, offsets = movie([track])
    out.append(("truehd-dmlp-short-in-mp4", data, {
        "description": "Dolby TrueHD in MP4 whose dmlp box holds 6 bytes, fewer than the format information, peak data rate and reserved bits it needs: the box is not read.",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)), "streams": [thd_stream],
        "units": unit_list(offsets[0], units, 10), "fields": {}, "findings": [["truehd.dmlp-short", "holds 6 bytes of fields"]],
        "crosscheck": {"ffprobe": False, "mp4box": False, "faad": None, "skip": {
            "faad": "faad2 reads AAC only.", "ffprobe": "ffmpeg refuses a track whose dmlp box is shorter than its fields", "mp4box": "MP4Box (GPAC 2.2.1) refuses the file (\"Invalid IsoMedia File\")",
            "mediainfo": "MediaInfo gives a Dolby TrueHD track whose dmlp box is short no channels, and names the format TrueHD"}}}))

    # Integer PCM of 16 bits, 100 sample frames and 3 bytes more, which do not fill a sample frame.
    pcm = b"".join(struct.pack("<hh", (i * 300) % 20000 - 10000, (i * 170) % 16000 - 8000) for i in range(100))
    pcmc = fullbox("pcmC", 0, 0, bytes([1, 16]))
    entry = audio_entry(b"ipcm", 2, 16, u32(8000 << 16), pcmc)
    track = Track(1, [pcm, b"\x01\x02\x03"], 8000, 2, entry, durations=[100, 1], chunk=10)
    data, records, offsets = movie([track])
    pcm_stream = stream("PCM", 8000, 2, "Stereo", 100)
    out.append(("ipcm-partial-frame-in-mp4", data, {
        "description": "16-bit stereo integer PCM in MP4 whose samples end with 3 bytes that do not fill a sample frame of 4 bytes: they are not counted.",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)), "streams": [pcm_stream], "units": [], "fields": {},
        "findings": [["pcm.partial-sample-frame", "are not a whole number of sample frames of 4 bytes; 3 bytes are left over"]],
        "crosscheck": {"ffprobe": True, "ffprobe_packets": False, "mp4box": True, "faad": None, "ffprobe_streams": False, "skip": {
            "faad": "faad2 reads AAC only.", "ffprobe_packets": "the samples are not whole sample frames", "ffprobe_streams": "ffmpeg lists the sample entry's figures; the bytes after the frames are no part of them",
            "mediainfo": "MediaInfo reports 96 samples and 0.012 s for this track, from its two table samples of 100 and 1 time units, where the analyzer counts the 100 sample frames the bytes hold"}}}))

    # PCM 5.1 whose chnl box of version 1 says the channels lie in the codec's default order, which states no position for any of them, and a dmix box whose coefficients so stay codes.
    frames = b"".join(struct.pack("<6h", *((i * (c + 1) * 100) % 16000 - 8000 for c in range(6))) for i in range(100))
    ordered = audio_entry(b"ipcm", 6, 16, u32(8000 << 16), pcmc, chnl_v1(defined=6, order=1, omitted=0, base=6), dmix([(2, 1, [(0, 15, 6, 10, 15, 0), (15, 0, 6, 15, 10, 0)])]))
    data, records, offsets = movie([Track(1, [frames[i:i + 120] for i in range(0, len(frames), 120)], 8000, 6, ordered, durations=[10] * 10, chunk=2)])
    out.append(("chnl-v1-codec-order-pcm", data, {
        "description": "16-bit PCM of six channels with a chnl box of version 1 that gives ChannelConfiguration 6 in the codec's default order, so no channel layout is stated for the stream, and a dmix box of "
        "version 0, whose coefficients are shown as codes.",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)), "streams": [{**stream("PCM", 8000, 6, "Multichannel", 100), "channel_layout": []}], "units": [],
        "fields": {"MP4/moov/trak/mdia/minf/stbl/stsd/ipcm/dmix/Downmix/Coefficients": "channel 1: code 0, code 15, code 6, code 10, code 15, code 0"}, "findings": [],
        "crosscheck": {"ffprobe": False, "mp4box": False, "faad": None, "skip": {
            "faad": "faad2 reads AAC only.", "ffprobe": "FFmpeg 8.0.1 does not open a file with a chnl box of version 1.", "mp4box": "MP4Box 2.2 does not know the dmix box, so its box list lacks it."}}}))

    # An ID3v2 tag in front of a file whose chunk offsets still count from where the MP4 data began.
    track = Track(1, [pcm[i:i + 40] for i in range(0, len(pcm), 40)], 8000, 2, entry, durations=[10] * 10, chunk=2)
    data, records, _ = movie([track])
    tag = id3v24([("TIT2", "Added in front")])
    shifted = [(path, offset + len(tag), size) for path, offset, size in records]
    boxes = boxes_of(shifted, len(tag) + len(data))
    out.append(("chunk-offsets-before-id3v2", tag + data, {
        "description": "An ID3v2 tag in front of a file whose chunk offsets were not moved for it: they point the tag's length short of the audio, so the first chunk lies in moov, outside every mdat box.",
        "length": len(tag) + len(data), "format": "MP4", "boxes": boxes, "streams": [pcm_stream], "units": [], "fields": {},
        "findings": [["mp4.sample-outside-mdat", "stand before the MP4 data"]],
        "crosscheck": {**SKIP_ALL, "mediainfo": False, "skip": {**SKIP_ALL["skip"], "mediainfo": "MediaInfo lists no audio stream of an MP4 file with an ID3v2 tag in front"}}}))

    # The same with mdat before moov, ffmpeg's default layout, and a tag longer than the first chunk's offset: that offset points into the tag.
    data, records, _ = movie([track], moov_first=False)
    tag = id3v24([("TIT2", "A tag longer than the first chunk offset: " + "added in front " * 10)])
    shifted = [(path, offset + len(tag), size) for path, offset, size in records]
    out.append(("chunk-offsets-into-id3v2", tag + data, {
        "description": "An ID3v2 tag longer than the first chunk offset in front of a file with mdat before moov, whose chunk offsets were not moved: the first ones point into the tag, before the MP4 data.",
        "length": len(tag) + len(data), "format": "MP4", "boxes": boxes_of(shifted, len(tag) + len(data)), "streams": [stream("PCM", 8000, 2, "Stereo", 50)], "units": [], "fields": {},
        "findings": [["mp4.moov-after-mdat", ""], ["mp4.sample-outside-file", "before the MP4 data"], ["mp4.sample-outside-mdat", "stand before the MP4 data"]],
        "crosscheck": {**SKIP_ALL, "mediainfo": False, "skip": {**SKIP_ALL["skip"], "mediainfo": "MediaInfo lists no audio stream of an MP4 file with an ID3v2 tag in front"}}}))

    # An ipcm entry with no pcmC box: nothing says the byte order and the sample size, so the samples are not read.
    track = Track(1, [pcm], 8000, 2, audio_entry(b"ipcm", 2, 16, u32(8000 << 16)), durations=[100], chunk=10)
    data, records, offsets = movie([track])
    out.append(("ipcm-without-pcmc-in-mp4", data, {
        "description": "Integer PCM in MP4 whose sample entry has no pcmC box, so nothing says the samples' byte order and size: the track is named by its sample entry and its samples are not analyzed.",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)),
        "streams": [], "units": [], "fields": {},
        "findings": [["mp4.codec-not-analyzed", "ipcm (integer PCM)"]],
        "crosscheck": {"ffprobe": False, "mp4box": True, "faad": None, "skip": {
            "faad": "faad2 reads AAC only.", "ffprobe": "ffmpeg reads no ipcm entry without a pcmC box",
            "mediainfo": "MediaInfo lists the audio track from its sample entry; the analyzer reports a stream only for a coding it analyzes (mp4.codec-not-analyzed)"}}}))

    # QuickTime's linear PCM entry of version 2: 32-bit little-endian floats, packed, in a movie of brand qt.
    floats = b"".join(struct.pack("<ff", math.sin(i / 7) * 0.5, math.cos(i / 5) * 0.25) for i in range(200))
    v2 = Box(b"lpcm", bytes(6) + u16(1) + u16(2) + u16(0) + u32(0) + u16(3) + u16(16) + struct.pack(">h", -2) + u16(0) + u32(0x10000)
             + u32(72) + struct.pack(">d", 8000.0) + u32(2) + u32(0x7F000000) + u32(32) + u32(1) + u32(8) + u32(1))
    track = Track(1, [floats], 8000, 2, v2, durations=[200], chunk=10)
    data, records, offsets = movie([track], ftyp_box=ftyp(b"qt  ", 0x200, (b"qt  ",)))
    out.append(("quicktime-lpcm-float", data, {
        "description": "A QuickTime movie with a linear PCM sample entry of sound description version 2: 32-bit floats, little-endian, packed, 2 channels at 8,000 Hz, 200 sample frames.",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)),
        "streams": [dict(stream("PCM (floating-point)", 8000, 2, "Stereo", 200), ffprobe_channels=2)], "units": [], "fields": {}, "findings": [],
        "crosscheck": {"ffprobe": True, "ffprobe_packets": False, "mp4box": False, "faad": None, "skip": {
            "mp4box": "MP4Box (GPAC 2.2.1) lists the lpcm entry of sound description version 2 with the size 0",
            "ffprobe_layout": "ffmpeg gives a track of this entry no channel layout",
            "faad": "faad2 reads AAC only.", "ffprobe_packets": "ffmpeg's demuxer lists a PCM track's samples as packets of its own size",
            "mediainfo": "MediaInfo 24.01 reads no byte order from a linear PCM entry of sound description version 2"}}}))
    return out


def text_atom(kind, *items, tail=b""):
    """A user data text atom (QuickTime File Format, "User data atoms"): items of a 16-bit size, a 16-bit language code and the text."""
    return Box(kind, b"".join(u16(len(text)) + u16(language) + text for language, text in items) + tail)


ENG, DEU = 0x15C7, 0x10B5  # packed ISO 639-2/T "eng" and "deu"


def quicktime_text():
    """The text atoms of moov/udta and trak/udta shown as tags: several languages and encodings in one atom, and the damage of a size and of a tail."""
    lc = asc(2, 44100, 2, sbr=False, signaling="backward")
    samples = units("stereo", 20)
    # 0x8E is an e with an acute accent in Macintosh Roman.
    atoms = [
        text_atom(b"\xa9nam", (0, b"Caf\x8e title"), (DEU, "Handgefertigter Titel \u00fcber Caf\u00e9".encode("utf-8"))),
        text_atom(b"\xa9ART", (ENG, b"Hand-built artist")),
        text_atom(b"\xa9alb", (0x7FFF, b"Unspecified album")),
        text_atom(b"\xa9day", (0, b"2026")),
        text_atom(b"\xa9swr", (0, b"hand-built 1.0")),
        text_atom(b"\xa9des", (ENG, b"\xfe\xff" + "Utf sixteen".encode("utf-16-be"))),
        text_atom(b"\xa9xyz", (ENG, b"Unlisted text atom")),
        Box(b"\xa9qqq", b"not text"),
        text_atom(b"\xa9cmt", (ENG, b"cut"), tail=u16(40) + u16(ENG) + b"short"),
        text_atom(b"\xa9cpy", (ENG, b"Hand-built copyright"), tail=b"\0\0"),
        ilst_meta(text_item(b"\xa9gen", "Hand-built genre")),
        box("WLOC", u16(10) + u16(20)),
    ]
    track = Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2), after_mdia=[udta(text_atom(b"\xa9nam", (ENG, b"Track title")))])
    data, records, offsets = movie([track], ftyp_box=ftyp(b"qt  ", 0x200, (b"qt  ",)), moov_extra=[udta(*atoms)])
    tag = "MP4/moov/QuickTime User Data/Title"
    return [("quicktime-udta-text", data, {
        "description": "A QuickTime movie whose user data holds text atoms: a title in two languages and encodings (Macintosh Roman, UTF-8), an artist, an album of the unspecified "
                       "Macintosh language, a UTF-16 description, a software atom (the writer), an item list (genre), an unlisted atom that follows the text layout and one that does not, a comment whose second "
                       "item states more bytes than the atom holds, a copyright with two bytes left over, and a window location. The track's user data holds a title.",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)),
        "streams": [stream("AAC LC", 44100, 2, "Stereo", 20 * 1024, vbr=True, writer=("hand-built 1.0", "Low"))],
        "units": unit_list(offsets[0], samples, 10),
        "fields": {tag: "Caf\u00e9 title", tag + "/Text Item[0]/Language": "0 (English, Macintosh language code)", tag + "/Text Item[1]/Language": "deu",
                   tag + "/Text Item[1]/Text": "Handgefertigter Titel \u00fcber Caf\u00e9", "MP4/moov/QuickTime User Data/Artist": "Hand-built artist",
                   "MP4/moov/QuickTime User Data/Album/Text Item/Language": "32767 (unspecified Macintosh language)",
                   "MP4/moov/QuickTime User Data/Description": "Utf sixteen", "MP4/moov/QuickTime User Data/Software": "hand-built 1.0",
                   "MP4/moov/QuickTime User Data/\u00a9xyz": "Unlisted text atom", "MP4/moov/QuickTime User Data/meta/iTunes Metadata/Genre": "Hand-built genre", "MP4/moov/trak/QuickTime User Data/Title": "Track title"},
        "findings": [["mp4.text-size-invalid", "states 40 bytes, but 5 follow"], ["mp4.text-item-truncated", "fewer than the 4 bytes"]],
        "crosscheck": {"ffprobe": True, "mp4box": True, "faad": faad_line("LC AAC", 2, 44100)},
    })]


def chapters():
    lc = asc(2, 44100, 2, sbr=False, signaling="backward")
    samples = units("stereo", 20)
    titles = [(0, "Intro"), (2500000, "Second chapter")]
    chpl = fullbox("chpl", 1, 0, u32(0) + u8(len(titles)) + b"".join(u64(t) + u8(len(s.encode())) + s.encode() for t, s in titles))
    track = Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2))
    data, records, offsets = movie([track], moov_extra=[udta(chpl)])
    return [("nero-chapters", data, {
        "description": "Nero chapters (chpl, version 1) in udta.",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)),
        "streams": [stream("AAC LC", 44100, 2, "Stereo", 20 * 1024, vbr=True)],
        "units": unit_list(offsets[0], samples, 10),
        "fields": {"MP4/moov/udta/chpl/Chapters": "2", "MP4/moov/udta/chpl/Chapter[1]": "00:00:00.250 Second chapter"},
        "findings": [], "crosscheck": {"ffprobe": True, "mp4box": True, "faad": faad_line("LC AAC", 2, 44100)},
    })]


def fragmented(name="fragmented", edits=None, description=None, findings=(), fields=None, tfhd_duration=None, run_durations=None, decode_start=0, mehd=True, data_entries=(), moof_base=True, imda=False, base_offset=None, mdhd_duration=0):
    lc = asc(2, 44100, 2, sbr=False, signaling="backward")
    samples = units("stereo", 30)
    entry = aac_entry(lc, 44100, 2)
    stbl = box("stbl", b"", stsd(entry), stts([]), stsc([]), stsz([]), stco([]))
    trak = box("trak", b"", tkhd(1, 0), *([elst(edits)] if edits else []), box("mdia", b"", mdhd(44100, mdhd_duration), hdlr(b"soun"), box("minf", b"", fullbox("smhd", 0, 0, bytes(4)), dinf(*data_entries), stbl)))
    mvex = box("mvex", b"", *([fullbox("mehd", 0, 0, u32(30 * 1024 * 1000 // 44100))] if mehd else []), fullbox("trex", 0, 0, u32(1) + u32(1) + u32(1024) + u32(0) + u32(0)))
    moov = box("moov", b"", mvhd(1000, 0), trak, mvex)
    head = [ftyp(b"iso6", 0, (b"iso6", b"dash", b"mp41")), moov]
    data, records = write(head)

    def fragment(sequence, chunk, decode_time, offset):
        def build(data_offset):
            sizes = b"".join((u32(run_durations) if run_durations else b"") + u32(len(s)) for s in chunk)
            trun = fullbox("trun", 0, 0x201 | (0x100 if run_durations else 0), u32(len(chunk)) + struct.pack(">i", data_offset) + sizes)
            flags = (0x20000 if moof_base else 0) | (0x1 if base_offset is not None else 0) | (0x8 if tfhd_duration else 0)
            tfhd = fullbox("tfhd", 0, flags, u32(1) + (u64(base_offset) if base_offset is not None else b"") + (u32(tfhd_duration) if tfhd_duration else b""))
            traf = box("traf", b"", tfhd, fullbox("tfdt", 1, 0, u64(decode_time)), trun)
            return box("moof", b"", fullbox("mfhd", 0, 0, u32(sequence)), traf)

        moof_bytes, _ = write([build(0)], offset)
        # An imda box starts with its identifier, the fragment's sequence number; its offsets count from its payload.
        # From the moof box the data lies past it and the header (and identifier) of the box that holds it; from an imda box's payload, past its identifier.
        identifier = 4 if imda else 0
        moof = build(identifier if imda and not moof_base and base_offset is None else len(moof_bytes) + 8 + identifier)
        return [moof, box("imda", u32(sequence) + b"".join(chunk)) if imda else box("mdat", b"".join(chunk))]

    boxes = list(head)
    unit_rows = []
    decode = decode_start
    elsewhere = any(code == "mp4.samples-elsewhere" for code, _ in findings)
    for sequence, start in enumerate(range(0, 30, 10)):
        offset = len(write(boxes)[0])
        chunk = samples[start:start + 10]
        moof, mdat = fragment(sequence + 1, chunk, decode, offset)
        boxes += [moof, mdat]
        moof_length = len(write([moof], offset)[0])
        position = offset + moof_length + 8 + (4 if imda else 0)
        for sample in chunk:
            unit_rows.append([position, len(sample)])
            position += len(sample)
        decode += len(chunk) * (run_durations or tfhd_duration or 1024)
    mfra_body = fullbox("tfra", 1, 0, u32(1) + u32(0) + u32(1) + u64(0) + u64(len(write(head)[0])) + u8(1) + u8(1) + u8(1))
    tail = box("mfra", b"", mfra_body, fullbox("mfro", 0, 0, u32(0)))
    data, records = write(boxes + [tail])
    # mfro states the size of mfra.
    mfra_size = len(write([tail])[0])
    data = data[:-4] + u32(mfra_size)
    return [(name, data, {
        "description": description or "A fragmented MP4: moov with empty sample tables and mvex, then three moof and mdat pairs whose track runs give each sample's size "
                       "and the data offset from the moof (default-base-is-moof), and an mfra with a tfra and mfro.",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)),
        "streams": [] if elsewhere else [stream("AAC LC", 44100, 2, "Stereo", 30 * 1024, vbr=True)],
        "units": [] if elsewhere else unit_rows,
        "fields": {"MP4/moof[1]/mfhd": "Movie Fragment Header, sequence 2", "MP4/moof/traf/trun": "10 samples", "MP4/moov/mvex/trex": "Track Extends, track 1", **(fields or {})},
        "findings": [list(f) for f in findings], "crosscheck": {"ffprobe": True, "mp4box": True, "faad": None,
                                       "skip": {"faad": "faad2's MP4 reader reads samples from the sample tables only, which a fragmented file leaves empty.",
                                                "faad_trace": "faad2's MP4 reader reads samples from the sample tables only, which a fragmented file leaves empty."}},
    })]


SKIP_ALL = {"ffprobe": False, "mp4box": False, "faad": None, "skip": {"all": "a damaged or oddly built file, which tools read in their own ways"}}


def skip_mediainfo(reason, crosscheck=SKIP_ALL):
    return {**crosscheck, "mediainfo": False, "skip": {**crosscheck.get("skip", {}), "mediainfo": reason}}


def mp4_pack_gaps():
    """The fixtures of the gaps the AAC decoder test pack showed: an unknown top-level box, an empty edit at the start, and edit lists of fragmented files."""
    lc = asc(2, 44100, 2, sbr=False, signaling="backward")
    samples = units("stereo", 20)
    out = []
    stream_row = [stream("AAC LC", 44100, 2, "Stereo", 20 * 1024, vbr=True)]
    crosscheck = {"ffprobe": True, "mp4box": True, "faad": faad_line("LC AAC", 2, 44100)}
    track = Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2))
    data, records, offsets = movie([track], before=[box("abcd", bytes(7))])
    out.append(hand_built(
        "box-unknown-before-moov", "A 15-byte top-level box of the unknown type abcd between ftyp and moov: ISO/IEC 14496-12 4.2 has a reader skip a box of a type it does not know by its size, so the movie after it is read and decoded.",
        data, records, stream_row, unit_list(offsets[0], samples, 10), [], crosscheck=crosscheck))

    # Several unknown boxes in a row before moov, and one between moov and mdat.
    data, records, offsets = movie([track], before=[box("abcd", bytes(7)), box("efgh", bytes(20))], between=[box("ijkl", bytes(100))])
    out.append(hand_built(
        "box-unknown-run", "Three top-level boxes of unknown types: abcd (15 bytes) and efgh (28 bytes) before moov, and ijkl between moov and mdat: all are skipped by their sizes.",
        data, records, stream_row, unit_list(offsets[0], samples, 10), [], crosscheck=crosscheck))
    data, records, offsets = movie([track], before=[box("efgh", bytes(20), large=True)])
    out.append(hand_built(
        "box-unknown-64-bit", "A top-level box of the unknown type efgh with a 64-bit size before moov: it is skipped by its size.",
        data, records, stream_row, unit_list(offsets[0], samples, 10),
        [], crosscheck={"ffprobe": True, "mp4box": True, "faad": None, "skip": {"faad": "faad2's MP4 reader stops at a box with a 64-bit size (invalid atom size 1).", "faad_trace": "faad2's MP4 reader stops at a box with a 64-bit size (invalid atom size 1)."}}))
    data, records, offsets = movie([track], after=[box("abcd", bytes(7))])
    out.append(hand_built(
        "box-unknown-at-end", "A 15-byte top-level box of the unknown type abcd after mdat, ending exactly at the end of the file: it is skipped by its size, not reported as trailing data.",
        data, records, stream_row, unit_list(offsets[0], samples, 10), [], crosscheck=crosscheck))
    data, records, offsets = movie([track], after=[box("abcd", bytes(7))], trailer=b"TAG" + bytes(125))
    out.append(hand_built(
        "box-unknown-before-id3v1", "A 15-byte box of the unknown type abcd after mdat, then an ID3v1 tag at the end of the file: the box is skipped by its size and the tag is read as a tag.",
        data, records, stream_row, unit_list(offsets[0], samples, 10), [], crosscheck=SKIP_ALL))
    # A box of a known type that does not belong at the top level ends the run of boxes, as an unreadable one does.
    data, records, offsets = movie([track], between=[track.trak([0], 1000)])
    out.append(hand_built(
        "box-trak-between-moov-mdat", "A trak box at the top level between moov and mdat: a known type out of place is not skipped, so the reading of boxes ends before it and the mdat box after it is trailing data, which leaves the track's samples outside every mdat box.",
        data, [r for r in records if r[0] == "ftyp" or r[0].startswith("moov")], stream_row, unit_list(offsets[0], samples, 10),
        [["mp4.sample-outside-mdat", "lie outside every mdat box"], ["mp4.trailing-data", "after the last box"]]))
    data, records, offsets = movie([track], between=[box("ilst", b"", text_item(b"\xa9nam", "Out of place"))])
    out.append(hand_built(
        "box-ilst-between-moov-mdat", "An ilst box at the top level between moov and mdat: a known type out of place is not skipped, so the reading of boxes ends before it and the mdat box after it is trailing data, which leaves the track's samples outside every mdat box.",
        data, [r for r in records if r[0] == "ftyp" or r[0].startswith("moov")], stream_row, unit_list(offsets[0], samples, 10),
        [["mp4.sample-outside-mdat", "lie outside every mdat box"], ["mp4.trailing-data", "after the last box"]]))

    # Empty edits: two at the start add up (0.25 s), one after the media does not count.
    track_empty = Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2), edits=[(100, -1), (150, -1), (464, 0)])
    data, records, offsets = movie([track_empty])
    out.append(hand_built(
        "edit-list-leading-empty-two", "An edit list of two empty edits (0.1 s and 0.15 s) and then the media: the Start Offset is their sum, 11,025 samples.",
        data, records, stream_row, unit_list(offsets[0], samples, 10), [["mp4.edit-list-empty-edit", "empty edit"]],
        fields={"MP4/moov/trak/Gapless/Start Offset": "11025 samples"}, crosscheck=crosscheck))
    track_empty = Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2), edits=[(464, 0), (250, -1)])
    data, records, offsets = movie([track_empty])
    out.append(hand_built(
        "edit-list-empty-after-media", "An edit list that plays the media and then an empty edit of 0.25 s: the empty edit is not at the start, so there is no Start Offset.",
        data, records, stream_row, unit_list(offsets[0], samples, 10), [["mp4.edit-list-empty-edit", "empty edit"]],
        fields={"MP4/moov/trak/Gapless/Encoder Delay (Edit List)": "0 samples"}, crosscheck=crosscheck))

    # 0.25 s of empty edit, then the whole media (20,480 samples, 0.464 s; the movie's timescale is 1,000).
    track = Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2), edits=[(250, -1), (464, 0)])
    data, records, offsets = movie([track])
    out.append(hand_built(
        "edit-list-leading-empty", "An edit list whose first edit is empty (media time -1) for 0.25 s and whose second plays the media from its start: the Gapless node states the leading empty time as its Start Offset, next to the edit list's other figures, and the decode holds the media's samples only.",
        data, records, stream_row, unit_list(offsets[0], samples, 10), [["mp4.edit-list-empty-edit", "empty edit"]],
        fields={"MP4/moov/trak/Gapless/Start Offset": "11025 samples", "MP4/moov/trak/Gapless/Encoder Delay (Edit List)": "0 samples"},
        crosscheck=crosscheck))

    # The media of a fragmented file is 30 samples of 1,024 (0.696 s); mdhd holds 0.
    out += fragmented("fragmented-edit-list", [(650, 1024)],
                      "A fragmented MP4 whose edit list skips 1,024 samples and plays 0.65 s of its 0.696 s of media: the media's duration is in the fragments' track runs (mdhd holds 0), so the edit lies within it and nothing is reported.",
                      fields={"MP4/moov/trak/Gapless/Encoder Delay (Edit List)": "1024 samples"})
    out += fragmented("fragmented-edit-open", [(0, 1024)],
                      "A fragmented MP4 without an mehd box whose edit list skips 1,024 samples and has an edit duration of 0, which stands for all samples of the movie and its fragments (ISO/IEC 14496-12 8.6.6.1).",
                      fields={"MP4/moov/trak/Gapless/Encoder Delay (Edit List)": "1024 samples", "MP4/moov/trak/Gapless/Samples (Edit List)": "29696 samples"}, mehd=False)
    out += fragmented("fragmented-edit-open-whole-mdhd", [(0, 1024)],
                      "A fragmented MP4 with an open edit whose mdhd box states the whole 30,720 samples, which the fragments hold again: the open edit's samples are those of the fragments' runs.",
                      fields={"MP4/moov/trak/Gapless/Samples (Edit List)": "29696 samples"}, mehd=False, mdhd_duration=30720)
    out += fragmented("fragmented-edit-open-decode-time", [(0, 1024)],
                      "A fragmented MP4 with an open edit whose fragments start at a base media decode time of an hour: the open edit's samples are those of the fragments' runs.",
                      fields={"MP4/moov/trak/Gapless/Samples (Edit List)": "29696 samples"}, mehd=False, decode_start=3600 * 44100)
    out += fragmented("fragmented-edit-open-dwell", [(0, 1024, 0)],
                      "A fragmented MP4 with an open edit at a media rate of 0, which holds one moment: the Gapless node states no samples for it.",
                      findings=[("mp4.edit-list-rate", "other than 1")], mehd=False)
    out += fragmented("fragmented-edit-tfhd-duration", [(1300, 1024)],
                      "A fragmented MP4 whose tfhd boxes give a default sample duration of 2,048 (the trex default is 1,024) and whose edit list plays 1.3 s of the 1.393 s the fragments add up to: nothing is reported.",
                      tfhd_duration=2048)
    out += fragmented("fragmented-edit-run-durations", [(1300, 1024)],
                      "A fragmented MP4 whose track runs give each sample a duration of 2,048 (the trex default is 1,024) and whose edit list plays 1.3 s of the 1.393 s the fragments add up to: nothing is reported.",
                      run_durations=2048)
    out += fragmented("fragmented-edit-decode-time", [(650, 441000 + 1024)],
                      "A fragmented MP4 whose track fragments start at a base media decode time of 441,000 (10 s) and whose edit list plays 0.65 s from 441,000 + 1,024: the media lasts to 471,720, so nothing is reported.",
                      decode_start=441000)
    out += fragmented("fragmented-edit-beyond-media", [(800, 1024)],
                      "A fragmented MP4 whose edit list plays 0.8 s of media from sample 1,024, past the 0.696 s the track runs of its fragments add up to: the finding names the media's duration from the fragments, 30,720 units.",
                      findings=[["mp4.edit-beyond-media", "past the media's 30720"]])
    return out


def loudness_entry(eq, downmix, drc, sample_peak, true_peak, system, reliability, measurements, version=1, reserved=0):
    """One entry of a tlou or alou box (ISO/IEC 14496-12 12.2.7.2): the coded peaks in 12 bits and each measurement as method, value, system and reliability."""
    head = u8((reserved << 6) | eq) if version >= 1 else b""
    peaks = ((sample_peak << 12) | true_peak).to_bytes(3, "big")
    body = head + u16((downmix << 6) | drc) + peaks + u8((system << 4) | reliability) + u8(len(measurements))
    return body + b"".join(u8(method) + u8(value) + u8((s << 4) | r) for method, value, s, r in measurements)


def loudness_box(kind, entries, version=1, info_type=0, count=None, extra=b"", group=None):
    """A tlou or alou box: from version 1 a byte of the loudness info type (version 2; reserved bits in version 1) and the entry count, then for types 1 to 3 the group byte."""
    head = u8((info_type << 6) | (len(entries) if count is None else count)) if version >= 1 else b""
    if group is not None:
        head += u8(group)
    return fullbox(kind, version, 0, head + b"".join(entries) + extra)


def aac_track(number, samples, config, after=()):
    return Track(number, samples, 44100, 2, aac_entry(config, 44100, 2), after_mdia=list(after))


def loudness():
    """What MP4 states about its loudness: ludt boxes, freeform ReplayGain items and iTunNORM (docs/design/stated-gain.md). Values are coded as 23003-4 Tables A.47 to A.53 code them:
    a peak is 20 dB less the coded value in 1/32 dB, a loudness -57.75 LUFS and a quarter dB per step, a range in quarter LU from 0."""
    lc = asc(2, 44100, 2, sbr=False, signaling="backward")
    samples = units("stereo", 20)
    out = []
    faad = {"ffprobe": True, "mp4box": True, "faad": faad_line("LC AAC", 2, 44100)}

    every = [(1, 139, 2, 3), (2, 135, 2, 1), (3, 179, 1, 0), (4, 192, 1, 2), (5, 189, 1, 2), (6, 40, 5, 3), (7, 3, 4, 0), (8, 2, 0, 0), (9, 100, 2, 3)]
    track = aac_track(1, samples, lc, after=[udta(box("ludt", b"",
        loudness_box("tlou", [loudness_entry(0, 0, 0, 767, 705, 2, 3, every), loudness_entry(5, 2, 9, 800, 0, 0, 0, [(1, 131, 0, 0)])]),
        loudness_box("alou", [loudness_entry(0, 0, 63, 640, 672, 1, 1, [(1, 143, 2, 3)])])))])
    data, records, offsets = movie([track], moov_extra=[udta(box("ludt", b"", loudness_box("tlou", [loudness_entry(0, 0, 0, 0, 0, 0, 0, [(1, 147, 1, 1)], version=0)], version=0)))])
    out.append(("loudness-boxes", data, {
        "description": "A track's ludt box with a tlou of two entries (every measurement method, and one of EQ set 5, downmix 2 and DRC set 9 without a true peak) and an alou of any DRC set, and a version 0 tlou in moov/udta, which is the file's.",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)),
        "streams": [stream("AAC LC", 44100, 2, "Stereo", 20 * 1024, vbr=True)], "units": unit_list(offsets[0], samples, 10), "fields": {}, "findings": [], "crosscheck": faad,
        "statedLevels": [
            "track SamplePeak -3.97 dBFS; ludt Sample Peak", "track TruePeak -2.03 dBTP; ludt True Peak", "track IntegratedLoudness -23.00 LUFS; ludt Program Loudness",
            "track AnchorLoudness -24.00 LUFS; ludt Anchor Loudness", "track MaximumLoudnessRange -13.00 LUFS; ludt Maximum of Loudness Range",
            "track MaximumMomentaryLoudness -9.75 LUFS; ludt Maximum Momentary Loudness", "track MaximumShortTermLoudness -10.50 LUFS; ludt Maximum Short-Term Loudness",
            "track LoudnessRange 10.00 LU; ludt Loudness Range",
            "track SamplePeak -5.00 dBFS; ludt Sample Peak", "track IntegratedLoudness -25.00 LUFS; ludt Program Loudness",
            "album SamplePeak 0.00 dBFS; ludt Sample Peak", "album TruePeak -1.00 dBTP; ludt True Peak", "album IntegratedLoudness -22.00 LUFS; ludt Program Loudness",
            "track IntegratedLoudness -21.00 LUFS; ludt Program Loudness",
        ],
    }))

    good = loudness_entry(0, 0, 0, 767, 705, 2, 3, [(1, 139, 2, 3)])
    # Each box in a ludt box of its own: one ludt box holds one tlou and one alou of version 1 or later (ISO/IEC 14496-12 12.2.7.2).
    faults = [
        loudness_box("tlou", [good, good[:6]]),
        loudness_box("alou", [good], extra=b"\x01\x02\x03"),
        loudness_box("tlou", [loudness_entry(0, 0, 0, 0, 0, 12, 0, [(12, 1, 2, 3), (1, 139, 9, 0), (7, 200, 0, 0), (8, 3, 0, 0)], reserved=1)]),
        loudness_box("tlou", [good], version=3),
        loudness_box("alou", [good], info_type=1),
    ]
    track = aac_track(1, samples, lc, after=[udta(*[box("ludt", b"", item) for item in faults])])
    data, records, offsets = movie([track])
    out.append(("loudness-box-faults", data, {
        "description": "tlou and alou boxes that break the layout or are not read: an entry the box cuts short, bytes after the last entry, reserved bits, method, mixing level, room type and measurement systems, version 3 and reserved bits in the count byte of version 1.",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)),
        "streams": [stream("AAC LC", 44100, 2, "Stereo", 20 * 1024, vbr=True)], "units": unit_list(offsets[0], samples, 10), "fields": {},
        "findings": [["mp4.loudness-box-truncated", "tlou"], ["mp4.loudness-box-extra-data", "3 bytes"], ["mp4.loudness-reserved", "reserved"], ["mp4.loudness-box-unread", "version 3"]],
        "crosscheck": SKIP_ALL,
        "statedLevels": [
            "track SamplePeak -3.97 dBFS; ludt Sample Peak", "track TruePeak -2.03 dBTP; ludt True Peak", "track IntegratedLoudness -23.00 LUFS; ludt Program Loudness",
            "album SamplePeak -3.97 dBFS; ludt Sample Peak", "album TruePeak -2.03 dBTP; ludt True Peak", "album IntegratedLoudness -23.00 LUFS; ludt Program Loudness",
            "track IntegratedLoudness -23.00 LUFS; ludt Program Loudness",
            "album SamplePeak -3.97 dBFS; ludt Sample Peak", "album TruePeak -2.03 dBTP; ludt True Peak", "album IntegratedLoudness -23.00 LUFS; ludt Program Loudness",
        ],
    }))

    # Version 2: each loudness info type in a ludt box of its own; those of a group or preset are not the track's stated levels.
    of_group = [loudness_entry(0, 0, 0, 640, 672, 1, 1, [(1, 143, 2, 3)])]
    boxes = [
        loudness_box("tlou", [good], version=2),
        loudness_box("tlou", of_group, version=2, info_type=1, group=5),
        loudness_box("tlou", of_group, version=2, info_type=2, group=100),
        loudness_box("tlou", of_group, version=2, info_type=3, group=7),
        loudness_box("alou", [loudness_entry(0, 0, 0, 640, 672, 1, 1, [(1, 147, 2, 3)])], version=2),
    ]
    track = aac_track(1, samples, lc, after=[udta(*[box("ludt", b"", item) for item in boxes])])
    data, records, offsets = movie([track])
    out.append(("loudness-boxes-version-2", data, {
        "description": "ludt boxes of version 2, one for each loudness info type: a tlou of the track (type 0), of the groups 5 and 100 (types 1 and 2) and of the group preset 7 (type 3), and an alou of type 0; only those of type 0 state levels of the track or album.",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)),
        "streams": [stream("AAC LC", 44100, 2, "Stereo", 20 * 1024, vbr=True)], "units": unit_list(offsets[0], samples, 10), "fields": {}, "findings": [],
        "crosscheck": {**faad, "mp4box": False, "skip": {"mp4box": "MP4Box 2.2.1 gathers the loudness boxes of several ludt boxes and lists them in another order than the file's."}},
        "statedLevels": [
            "track SamplePeak -3.97 dBFS; ludt Sample Peak", "track TruePeak -2.03 dBTP; ludt True Peak", "track IntegratedLoudness -23.00 LUFS; ludt Program Loudness",
            "album SamplePeak 0.00 dBFS; ludt Sample Peak", "album TruePeak -1.00 dBTP; ludt True Peak", "album IntegratedLoudness -21.00 LUFS; ludt Program Loudness",
        ],
    }))

    track = aac_track(1, samples, lc, after=[udta(box("ludt", b"",
        loudness_box("tlou", [good]), loudness_box("tlou", [loudness_entry(1, 0, 0, 0, 0, 0, 0, [(1, 147, 1, 1)])])))])
    data, records, offsets = movie([track])
    out.append(("loudness-box-repeated", data, {
        "description": "A ludt box with two tlou boxes of version 1, where the standard allows one: both are listed, with a finding.",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)),
        "streams": [stream("AAC LC", 44100, 2, "Stereo", 20 * 1024, vbr=True)], "units": unit_list(offsets[0], samples, 10), "fields": {},
        "findings": [["mp4.duplicate-box", "tlou"]], "crosscheck": faad,
        "statedLevels": [
            "track SamplePeak -3.97 dBFS; ludt Sample Peak", "track TruePeak -2.03 dBTP; ludt True Peak", "track IntegratedLoudness -23.00 LUFS; ludt Program Loudness",
            "track IntegratedLoudness -21.00 LUFS; ludt Program Loudness",
        ],
    }))

    first = aac_track(1, samples, lc)
    second = aac_track(2, samples, lc, after=[udta(ilst_meta(freeform("replaygain_track_gain", b"+1.25 dB"), freeform("replaygain_track_peak", b"0.500000")))])
    items = [
        freeform("replaygain_track_gain", b"-6.50 dB"), freeform("replaygain_track_peak", b"0.988553"), freeform("replaygain_reference_loudness", b"89.0 dB"),
        freeform("replaygain_album_gain", b"loud"), freeform("replaygain_album_peak", b"1.0", mean=b"org.example"), freeform("iTunNORM", b" 00000150 zz"),
    ]
    tag = id3v24([("COMM", "engiTunNORM\0 00000150 00000160")])
    id32_box = fullbox("ID32", 0, 0, u16(((ord("e") - 0x60) << 10) | ((ord("n") - 0x60) << 5) | (ord("g") - 0x60)) + tag)
    data, records, offsets = movie([first, second], moov_extra=[udta(ilst_meta(*items)), fullbox("meta", 0, 0, b"", meta_hdlr(b"ID32"), id32_box)])
    out.append(("two-tracks-replaygain", data, {
        "description": "Two AAC tracks: ReplayGain freeform items of the file (with a reference loudness, an album gain that is no number and one of another mean, which is not read) and of the second track, "
                       "and iTunNORM in a freeform item and in an ID32 box's comment that do not hold ten hexadecimal words.",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)),
        "streams": [stream("AAC LC", 44100, 2, "Stereo", 20 * 1024, vbr=True), stream("AAC LC", 44100, 2, "Stereo", 20 * 1024, vbr=True)],
        "units": unit_list(offsets[0], samples, 10) + unit_list(offsets[1], samples, 10), "fields": {},
        "findings": [["mp4.replaygain-invalid", "REPLAYGAIN_ALBUM_GAIN"], ["mp4.itunnorm-invalid", "iTunNORM"], ["id3v2.itunnorm-invalid", "iTunNORM"]],
        "crosscheck": {"ffprobe": True, "mp4box": True, "faad": faad_line("LC AAC", 2, 44100), "skip": {"faad_trace": "faad2 decodes the first track only."}},
        "statedLevels": [
            "track gain -6.50 dB @ 89.00 dB SPL; MP4 REPLAYGAIN_TRACK_GAIN", "track peak -0.10 dBFS; MP4 REPLAYGAIN_TRACK_PEAK",
            "track gain 1.25 dB @ 89.00 dB SPL; MP4 REPLAYGAIN_TRACK_GAIN", "track peak -6.02 dBFS; MP4 REPLAYGAIN_TRACK_PEAK",
            "track gain -6.50 dB @ 89.00 dB SPL; MP4 REPLAYGAIN_TRACK_GAIN", "track peak -0.10 dBFS; MP4 REPLAYGAIN_TRACK_PEAK",
        ],
    }))
    return out


def hand_built(name, description, data, records, streams, units_rows, findings, fields=None, crosscheck=None):
    return (name, data, {
        "description": description, "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)), "streams": streams,
        "units": units_rows, "fields": fields or {}, "findings": [list(f) for f in findings], "crosscheck": crosscheck or SKIP_ALL,
    })


def structure():
    """Boxes where ISO/IEC 14496-12 does not place them, tables that overlap, and the long lists whose entries are not all shown."""
    lc = asc(2, 44100, 2, sbr=False, signaling="backward")
    samples = units("stereo", 20)
    out = []

    data, records = write([ftyp(), box("mdat", bytes(64)), box("mfra", b"", box("moov", b"", mvhd(1000, 0)))])
    out.append(hand_built(
        "moov-in-mfra", "ftyp, mdat and an mfra box that holds a moov box: moov belongs at the top level (8.2.1), so it is shown and reported but is not the movie.",
        data, records, [], [], [["mp4.box-misplaced", "lies in a mfra box"], ["mp4.moov-missing", "no moov box"]]))

    track = Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2))
    offsets = movie([track])[2]
    second = box("moov", b"", mvhd(1000, 20 * 1024 * 1000 // 44100), track.trak(offsets[0], 1000))
    data, records, offsets = movie([track], after=[second])
    out.append(hand_built(
        "second-moov-with-track", "A second moov box after mdat, with a track over the same samples: players read the first moov box, so the second one's track is shown and not analyzed.",
        data, records, [stream("AAC LC", 44100, 2, "Stereo", 20 * 1024, vbr=True)], unit_list(offsets[0], samples, 10), [["mp4.duplicate-box", "second moov box"]]))

    # A moov box that is not the movie, with another timescale, before the real one: it sets none of the movie's figures.
    data, records, offsets = movie([track], before=[box("mfra", b"", box("moov", b"", mvhd(1, 0)))])
    out.append(hand_built(
        "moov-in-mfra-before-moov", "An mfra box before the movie, holding a moov box whose mvhd has a timescale of 1: it is shown and reported, and the movie is read in the real moov box's timescale.",
        data, records, [stream("AAC LC", 44100, 2, "Stereo", 20 * 1024, vbr=True)], unit_list(offsets[0], samples, 10), [["mp4.box-misplaced", "lies in a mfra box"]]))

    track = Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2), before_mdia=[udta(ilst_meta(text_item(b"\xa9nam", "Metadata before mdia")))])
    data, records, offsets = movie([track])
    out.append(hand_built(
        "track-meta-before-mdia", "A trak box whose udta box holds a meta box with the metadata handler mdir before mdia: the track's handler is the one in mdia (8.4.3), so the track is read as sound.",
        data, records, [stream("AAC LC", 44100, 2, "Stereo", 20 * 1024, vbr=True)], unit_list(offsets[0], samples, 10), [],
        crosscheck={"ffprobe": True, "mp4box": True, "faad": faad_line("LC AAC", 2, 44100)}))

    # 1,000 empty edits and one that plays media past the end of the track's media: the edits past the 1,000 shown have no node.
    track = Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2), edits=[(1, -1)] * 1000 + [(1000, 0)])
    data, records, offsets = movie([track])
    out.append(hand_built(
        "edit-list-beyond-unlisted", "An edit list of 1,001 entries, the first 1,000 empty edits and the last one playing a second of a media that lasts 0.46 s: the last edit is not listed, so the finding points to the box that counts the entries past 1,000.",
        data, records, [stream("AAC LC", 44100, 2, "Stereo", 20 * 1024, vbr=True)], unit_list(offsets[0], samples, 10),
        [["mp4.edit-list-empty-edit", "empty edit"], ["mp4.edit-beyond-media", "past the media's 20480"]],
        fields={"MP4/moov/trak/edts/elst/More Entries": "1 entry"}))

    track = Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2), extra=[])
    data, records, offsets = movie([track], moov_extra=[udta(ilst_meta(item(b"\xa9too", data_atom(0, b"fdkaac 1.0.0"))))])
    out.append(hand_built(
        "too-data-type-0", "A \u00a9too item whose data atom has the implicit type 0 and holds bytes that read as text: only a text data type names software, so no writer is claimed.",
        data, records, [stream("AAC LC", 44100, 2, "Stereo", 20 * 1024, vbr=True)], unit_list(offsets[0], samples, 10), [],
        fields={"MP4/moov/udta/meta/iTunes Metadata/Encoding Tool/data/Data Type": "0 (implicit)"},
        crosscheck={"ffprobe": True, "mp4box": True, "faad": faad_line("LC AAC", 2, 44100)}))

    text = b"hand-built"
    track = Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2))
    data, records, offsets = movie([track], ftyp_box=ftyp(b"qt  ", 0x200, (b"qt  ",)), moov_extra=[box("udta", b"", Box(b"\xa9nam", u16(len(text)) + u16(0) + text), after=u32(0))])
    out.append(hand_built(
        "quicktime-udta-terminator", "A QuickTime movie whose user data list ends in the optional 32-bit zero (QuickTime File Format, \"User data list\"): it is shown as a terminator, with no warning.",
        data, records, [stream("AAC LC", 44100, 2, "Stereo", 20 * 1024, vbr=True)], unit_list(offsets[0], samples, 10), [],
        fields={"MP4/moov/QuickTime User Data/Terminator": "0", "MP4/moov/QuickTime User Data/Title": "hand-built"},
        crosscheck={"ffprobe": True, "mp4box": True, "faad": faad_line("LC AAC", 2, 44100)}))

    # Samples of 6 bytes in 50 chunks that all start at the same 600 bytes: 5,000 samples from a few hundred bytes of mdat.
    entry = mp4a(2, 44100, format=b"alac")
    track = Track(1, [bytes(6)] * 100, 44100, 2, entry, chunk=100, stsz_box=fullbox("stsz", 0, 0, u32(6) + u32(5000)), stsc_box=stsc([(1, 100, 1)]),
                  stts_entries=[(5000, 1024)], mdhd_duration=5000 * 1024)
    start = movie([track], stco_boxes=[stco([0] * 50)])[2][0][0]
    data, records, offsets = movie([track], stco_boxes=[stco([start] * 50)])
    out.append(hand_built(
        "samples-overlap-chunks", "An alac track of 5,000 samples of 6 bytes in 50 chunks that all start at the same offset: valid samples do not overlap, so the walk over the chunks stops where the samples add up to more bytes than the file holds.",
        data, records, [], [], [["mp4.samples-overlap", "add up to more bytes than the file has left"], ["mp4.codec-not-analyzed", "Apple Lossless"]]))

    # 30 runs of 20 samples of 30 bytes, each placed at the start of the same 600 bytes of mdat.
    stbl = box("stbl", b"", stsd(entry), stts([]), stsc([]), stsz([]), stco([]))
    trak = box("trak", b"", tkhd(1, 0), box("mdia", b"", mdhd(44100, 0), hdlr(b"soun"), box("minf", b"", fullbox("smhd", 0, 0, bytes(4)), dinf(), stbl)))
    moov = box("moov", b"", mvhd(1000, 0), trak, box("mvex", b"", fullbox("trex", 0, 0, u32(1) + u32(1) + u32(1024) + u32(0) + u32(0))))
    mdat = box("mdat", bytes(600))
    runs = [fullbox("trun", 0, 0x201, u32(20) + struct.pack(">i", 0) + b"".join(u32(30) for _ in range(20))) for _ in range(30)]

    def build(base):
        return [ftyp(b"iso6", 0, (b"iso6", b"dash", b"mp41")), moov, box("moof", b"", fullbox("mfhd", 0, 0, u32(1)), box("traf", b"", fullbox("tfhd", 0, 1, u32(1) + u64(base)), *runs)), mdat]
    data, records = write(build(0))
    data, records = write(build(next(o for p, o, s in records if p == "mdat") + 8))
    out.append(hand_built(
        "samples-overlap-fragments", "An alac track whose track fragment holds 30 runs of 20 samples of 30 bytes, every run placed at the same 600 bytes of mdat: the samples of the fragments are cut where they add up to more bytes than the file holds.",
        data, records, [], [], [["mp4.samples-overlap", "track fragments add up to more bytes than the file has left"], ["mp4.codec-not-analyzed", "Apple Lossless"]]))
    return out


def corrupt():
    lc = asc(2, 44100, 2, sbr=False, signaling="backward")
    out = []
    samples = units("stereo", 20)

    def file(name, description, findings, tracks=None, units_rows=None, streams=None, fields=None, crosscheck=None, mutate=None, keep=None, **options):
        tracks = tracks if tracks is not None else [Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2))]
        options.pop("hide", None)
        data, records, offsets = movie(tracks, **options)
        if keep:
            records = [r for r in records if keep(r)]
        if mutate:
            data = mutate(data, records)
        rows = units_rows if units_rows is not None else (unit_list(offsets[0], tracks[0].samples, tracks[0].chunk) if tracks else [])
        out.append((name, data, {
            "description": description, "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)),
            "streams": streams if streams is not None else [stream("AAC LC", 44100, 2, "Stereo", len(rows) * 1024, vbr=True)],
            "units": rows, "fields": fields or {}, "findings": [list(f) for f in findings],
            "crosscheck": crosscheck or {"ffprobe": False, "mp4box": False, "faad": None, "skip": {"all": "a damaged file, which tools read in their own ways"}},
        }))

    file("box-overruns-parent", "A free box in udta that declares 1000 bytes, more than udta holds; it is read up to udta's end.",
         [["mp4.box-overruns-parent", "declares 1000 bytes"]], moov_extra=[udta(Box(b"free", bytes(12), size=1000))])

    def cut(data, records):
        return data[:len(data) - 300]
    full = movie([Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2))], moov_first=True)
    cut_length = len(full[0]) - 300
    # A sample the file ends inside is a unit with the bytes present.
    rows = [[r[0], min(r[1], cut_length - r[0])] for r in unit_list(full[2][0], samples, 10) if r[0] < cut_length]
    file("truncated", "A file cut 300 bytes before the end of mdat: the mdat box declares more than the file holds, and the last samples lie outside it.",
         [["mp4.truncated", "but the file ends after"], ["mp4.sample-outside-file", "starts in the file, so it is analyzed as far as the file goes"]], mutate=cut, units_rows=rows,
         streams=[stream("AAC LC", 44100, 2, "Stereo", len(rows) * 1024, vbr=True, lost_samples=1024)])

    big = [Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2), stsz_box=None)]

    def outside(data, records):
        # The last chunk offset points beyond the end of the file.
        stco_offset = next(o for p, o, s in records if p.endswith("stco"))
        return data[:stco_offset + 16 + 4] + u32(len(data) + 1000) + data[stco_offset + 16 + 8:]
    file("chunk-outside-file", "A chunk offset beyond the end of the file: its 10 samples are reported and left out.",
         [["mp4.sample-outside-file", "10 samples of track 1 lie outside the file"]], tracks=big, mutate=outside,
         units_rows=unit_list(movie(big)[2][0], samples, 10)[:10])

    one = [Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2), chunk=1)]

    def lost_third(data, records):
        # The third sample's chunk offset points beyond the end of the file: the sample is lost in the middle of the stream, and the unit after it follows a gap.
        stco_offset = next(o for p, o, s in records if p.endswith("stco"))
        return data[:stco_offset + 16 + 4 * 2] + u32(len(data) + 1000) + data[stco_offset + 16 + 4 * 2 + 4:]
    rows = unit_list(movie(one)[2][0], samples, 1)
    rows = rows[:2] + rows[3:]
    file("sample-lost-mid-stream", "An AAC LC stream of 20 samples, one per chunk, whose third sample's chunk offset points beyond the end of the file: the sample is lost in the middle of the stream, and the decoder takes the unit after it from reset state, "
         "so that unit and its overlap are withheld from the measurements.",
         [["mp4.sample-outside-file", "lies outside the file"]], tracks=one, mutate=lost_third, units_rows=rows,
         streams=[stream("AAC LC", 44100, 2, "Stereo", len(rows) * 1024, vbr=True, lost_samples=0)])

    def into_moov(data, records):
        stco_offset = next(o for p, o, s in records if p.endswith("stco"))
        moov_offset = next(o for p, o, s in records if p == "moov")
        return data[:stco_offset + 16] + u32(moov_offset + 8) + data[stco_offset + 20:]
    plain_offsets = movie(big)[2][0]
    file("sample-outside-mdat", "The first chunk offset points into moov: its samples lie outside every mdat box and are still read.",
         # The samples read from moov are no raw data blocks, which their findings show.
         [["mp4.sample-outside-mdat", "lie outside every mdat box"], ["aac.prediction-not-allowed", "6 raw data blocks are not read to their end"],
          ["aac.max-sfb-too-large", "gives max_sfb 61"], ["aac.element-past-end", "ends before its END element"], ["aac.section-overrun", "past max_sfb 1"]],
         tracks=big, mutate=into_moov, streams=[stream("AAC LC", 44100, 2, "Stereo", 20 * 1024, vbr=True, lost_samples=10 * 1024)],
         units_rows=unit_list([next(o for p, o, s in movie(big)[1] if p == "moov") + 8] + plain_offsets[1:], samples, 10))

    file("box-size-zero-and-small", "A udta box whose last box has size 0, which only the last box of the file may have, so it is read to the end of udta; "
         "and a second udta box holding a box whose size of 4 is smaller than its header, which ends the reading of that udta.",
         [["mp4.box-to-end", "has size 0"], ["mp4.box-size-invalid", "states a size smaller than its header"]],
         moov_extra=[udta(Box(b"free", bytes(4)), Box(b"skip", bytes(8), size=0)), udta(Box(b"bad!", bytes(8), size=4))],
         keep=lambda r: not r[0].endswith("bad!"))

    nested = Box(b"free", bytes(4))
    for _ in range(60):
        nested = box("udta", b"", nested)
    file("deep-nesting", "udta boxes nested 60 deep inside moov: boxes deeper than 40 levels are not read.",
         [["mp4.nesting-too-deep", "nest more than 40 levels"]], moov_extra=[nested], keep=lambda r: r[0].count("/") <= 40)

    huge = Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2), stsz_box=fullbox("stsz", 0, 0, u32(0) + u32(0xFFFFFFF0) + b"".join(u32(len(s)) for s in samples)),
                 stts_entries=[(0xFFFFFFF0, 1024)])
    file("huge-sample-count", "stsz declares 4294967280 samples but holds 20 sizes, and stts gives 4294967280 samples a duration: nothing is allocated for them.",
         [["mp4.entries-exceed-box", "declares 4294967280 sample sizes, but holds room for 20"], ["mp4.sample-count-mismatch", "gives durations to 4294967280 samples"],
          ["mp4.duration-mismatch", "mdhd box of track 1"]], tracks=[huge])

    dup = Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2), extra=[stsd(aac_entry(lc, 44100, 2))])
    file("duplicate-boxes", "A second mvhd in moov and a second stsd in stbl.", [["mp4.duplicate-box", "second mvhd box"], ["mp4.duplicate-box", "second stsd box"]],
         tracks=[dup], moov_extra=[mvhd(1000, 0)])

    data, records = write([ftyp(), box("mdat", bytes(64))])
    out.append(("moov-missing", data, {
        "description": "ftyp and mdat without moov.", "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)),
        "streams": [], "units": [], "fields": {}, "findings": [["mp4.moov-missing", "no moov box"]],
        "crosscheck": {"ffprobe": False, "mp4box": True, "faad": None, "skip": {"ffprobe": "ffmpeg refuses a file without moov.", "faad": "faad2 finds no track."}},
    }))

    mismatch = Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2), stts_entries=[(21, 1024)])
    file("sample-count-mismatch", "stts gives 21 samples a duration, stsz sizes 20.",
         [["mp4.sample-count-mismatch", "gives durations to 21 samples, its stsz box sizes 20"], ["mp4.duration-mismatch", "mdhd box of track 1"]], tracks=[mismatch])

    longer = Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2), mdhd_duration=20 * 1024 + 4410)
    file("duration-mismatch", "mdhd gives a duration 0.1 s longer than the samples' durations in stts.",
         [["mp4.duration-mismatch", "but its samples' durations in stts add up to 20480"]], tracks=[longer])

    fewer = Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2), stsc_box=stsc([(1, 5, 1)]))
    # Chunk 1 holds samples 1 to 5 and chunk 2 samples 6 to 10, at the offsets of the chunks the file was laid out with, which held 10 each.
    chunk_offsets = movie([fewer])[2][0]
    placed = unit_list([chunk_offsets[0]], samples[:5], 5) + unit_list([chunk_offsets[1]], samples[5:10], 5)
    file("chunk-sample-mismatch", "stsc puts 5 samples into each of the 2 chunks, while stsz sizes 20: the last 10 samples have no place.",
         # From the sixth sample on, the sizes stsz gives do not fit the bytes at the second chunk, so what is read there is no raw data block.
         [["mp4.chunk-sample-mismatch", "hold 10 samples, but stsz sizes 20"], ["aac.unit-trailing-bytes", "holds 16 bytes after the END element"],
          ["aac.tns-order-too-high", "higher order than the 12"], ["aac.element-past-end", "The PCE at"], ["aac.ics-reserved-bit", "3 raw data blocks"],
          ["aac.prediction-not-allowed", "3 raw data blocks are not read to their end"]], tracks=[fewer], units_rows=placed,
         streams=[stream("AAC LC", 44100, 2, "Stereo", len(placed) * 1024, vbr=True, lost_samples=4 * 1024)])

    sizes_bad = Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2), edits=[(500, -5)])
    file("edit-list-invalid", "An edit list whose media time is -5, which ISO/IEC 14496-12 does not define.",
         [["mp4.edit-list-invalid-time", "media time below -1"]], tracks=[sizes_bad])
    return out


def trailing_tags():
    lc = asc(2, 44100, 2, sbr=False, signaling="backward")
    samples = units("stereo", 20)
    out = []
    id3v1 = b"TAG" + b"Appended title".ljust(30, b"\0") + bytes(30) + bytes(30) + b"2026" + bytes(30) + b"\xff"
    track = Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2))
    data, records, offsets = movie([track], trailer=id3v1)
    out.append(("trailing-id3v1", data, {
        "description": "An ID3v1 tag appended after the last box: it lies after the end the boxes declare, so it is the file's tag.",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)),
        "streams": [stream("AAC LC", 44100, 2, "Stereo", 20 * 1024, vbr=True)], "units": unit_list(offsets[0], samples, 10),
        "fields": {"ID3v1/Title": "Appended title"}, "findings": [],
        "crosscheck": {"ffprobe": True, "mp4box": False, "faad": faad_line("LC AAC", 2, 44100), "skip": {"mp4box": "MP4Box reports the 128 bytes after the last box as a box of its own."}},
    }))

    # mdat last, with "TAG" exactly 128 bytes before the end of the file: inside the box, so no ID3v1 tag.
    filler = b"TAG" + bytes(125)
    track = Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2))
    data, records, offsets = movie([track], moov_first=True, mdat_extra=filler)
    out.append(("tag-inside-mdat", data, {
        "description": "\"TAG\" 128 bytes before the end of the file, inside the last box (mdat): the box owns those bytes, so it is no ID3v1 tag.",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)),
        "streams": [stream("AAC LC", 44100, 2, "Stereo", 20 * 1024, vbr=True)], "units": unit_list(offsets[0], samples, 10),
        "fields": {}, "findings": [["tag.near-miss", "part of the MP4 data"]],
        "crosscheck": {"ffprobe": True, "mp4box": True, "faad": faad_line("LC AAC", 2, 44100)},
    }))
    return out


# --- ADTS -----------------------------------------------------------------------------------------

def crc16(bits_list):
    """CRC-16 (polynomial 0x8005, initial 0xFFFF) over a list of (value, width) bit fields."""
    crc = 0xFFFF
    for value, width in bits_list:
        for i in range(width - 1, -1, -1):
            bit = (value >> i) & 1
            top = (crc >> 15) & 1
            crc = (crc << 1) & 0xFFFF
            if top ^ bit:
                crc ^= 0x8005
    return crc


def bit_fields(data, start, count):
    return [((data[(start + i) // 8] >> (7 - (start + i) % 8)) & 1, 1) for i in range(count)]


def element_region(block):
    """The bits an ADTS CRC covers in a raw data block whose first element is a single channel element of at least 192 bits."""
    assert block[0] >> 5 == 0
    return bit_fields(block, 3, 192)


def adts_header(length, rate=44100, channels=2, profile=1, mpeg2=False, protect=False, fullness=0x7FF, blocks=1, private=0):
    bits = Bits()
    bits.put(0xFFF, 12).put(1 if mpeg2 else 0, 1).put(0, 2).put(0 if protect else 1, 1).put(profile, 2).put(rate_index(rate), 4).put(private, 1)
    bits.put(channels, 3).put(0, 1).put(0, 1).put(0, 1).put(0, 1).put(length, 13).put(fullness, 11).put(blocks - 1, 2)
    return bits.bytes()


def adts_frame(blocks, rate=44100, channels=2, profile=1, mpeg2=False, protect=False, fullness=0x7FF, bad_header_crc=False, bad_block_crc=False):
    count = len(blocks)
    header_length = 7 + (2 + 2 * (count - 1) if protect else 0)
    length = header_length + sum(len(b) for b in blocks) + (2 * count if protect and count > 1 else 0)
    header = adts_header(length, rate, channels, profile, mpeg2, protect, fullness, count)
    if not protect:
        return header + b"".join(blocks)
    if count == 1:
        crc = crc16(bit_fields(header, 0, 56) + element_region(blocks[0]))
        return header + u16(crc ^ (0x0101 if bad_header_crc else 0)) + blocks[0]
    positions = []
    position = 0
    for block in blocks[:-1]:
        position += len(block) + 2
        positions.append(position)
    head = header + b"".join(u16(p) for p in positions)
    crc = crc16(bit_fields(head, 0, len(head) * 8))
    body = b""
    for number, block in enumerate(blocks):
        block_crc = crc16(element_region(block)) ^ (0x0101 if bad_block_crc and number == 1 else 0)
        body += block + u16(block_crc)
    return head + u16(crc ^ (0x0101 if bad_header_crc else 0)) + body


# The source of the audible multi-block fixture: an FFmpeg file of this repository, and which of its access units are taken.
AUDIBLE_SOURCE = "ffmpeg-mono-faststart.m4a"
AUDIBLE_UNITS = range(4, 20)


def audible_mono_blocks():
    """Raw data blocks of a mono AAC LC file that start with their single channel element, as element_region needs."""
    import make_external_mp4_fixtures as external

    data = (ROOT / "aac" / AUDIBLE_SOURCE).read_bytes()
    units = external.tables(data)[0]
    blocks = [data[o:o + n] for o, n in (units[i] for i in AUDIBLE_UNITS)]
    assert all(b[0] >> 5 == 0 and len(b) >= 25 for b in blocks)
    return blocks


def audible_provenance(data):
    """The provenance record of crc-blocks-audible.aac."""
    source = (ROOT / "aac" / AUDIBLE_SOURCE).read_bytes()
    return {"description": "Protected ADTS frames of four raw data blocks written around blocks of an FFmpeg file. Not an encoder's output.", "bytes": len(data),
            "sha256": hashlib.sha256(data).hexdigest(), "reproducible": True, "note": "Written by the script from the committed source; running it again gives the same bytes.",
            "derived": {"from": f"../{AUDIBLE_SOURCE}", "tool": "scripts/fixtures/make_mp4_fixtures.py", "source_sha256": hashlib.sha256(source).hexdigest(),
                        "access_units": [AUDIBLE_UNITS.start, AUDIBLE_UNITS.stop - 1]}}


def adts_fixtures():
    out = []

    def add(name, description, data, frames, streams, findings=(), fields=None, skip=None, units_rows=None, extension=".aac", format="AAC", ffprobe_streams=True, zero_bytes=()):
        rows = units_rows if units_rows is not None else [[o, l] for o, l in frames]
        # faad prints the duration of 1024 samples per frame, whatever number of raw data blocks a frame holds.
        rate = streams[0]["sample_rate"]
        check = {"ffprobe": "ffprobe" not in (skip or {}), "faad": None if "faad" in (skip or {}) else {"seconds": f"{len(frames) * 1024 / rate:.3f}", "rate": rate}}
        if skip:
            check["skip"] = skip
        if not ffprobe_streams or name == "raw-blocks":
            check.setdefault("skip", {})["faad_trace"] = "faad2 reads one raw data block per ADTS frame."
        if not ffprobe_streams:
            check["ffprobe_streams"] = False
            check.setdefault("skip", {})["ffprobe_streams"] = "ffmpeg 6.1 does not decode ADTS frames of several protected raw data blocks, so it reports no sample rate."
        out.append((name + extension, data, {
            "description": description, "length": len(data), "format": format, "boxes": [],
            "streams": streams, "units": rows, "fields": fields or {}, "findings": [list(f) for f in findings],
            **({"zero_bytes": [list(z) for z in zero_bytes]} if zero_bytes else {}),
            "crosscheck": check,
        }))

    def concat(frames):
        data = b""
        rows = []
        for frame in frames:
            rows.append((len(data), len(frame)))
            data += frame
        return data, rows

    stereo = units("stereo", 30)
    data, rows = concat([adts_frame([u], fullness=0x100) for u in stereo])
    add("cbr", "ADTS AAC LC stereo at 44100 Hz with a buffer fullness of 0x100 in every frame, so a constant bitrate.", data, rows,
        [stream("AAC LC", 44100, 2, "Stereo", 30 * 1024)], [],
        {"ADTS/Frame/Buffer Fullness": "256", "ADTS/Frame/Profile": "1 (AAC LC)", "ADTS/Frame/Raw Data Block": "CPE"})

    data, rows = concat([adts_frame([u]) for u in stereo])
    add("vbr", "ADTS with a buffer fullness of 0x7FF in every frame, which signals a variable bitrate.", data, rows,
        [stream("AAC LC", 44100, 2, "Stereo", 30 * 1024, vbr=True)], [],
        {"ADTS/Frame/Buffer Fullness": "0x7FF (variable bitrate)"})

    mono = units("mono", 20, zero_bands=40)
    data, rows = concat([adts_frame([u], channels=1, protect=True) for u in mono])
    add("crc-mono", "Protected ADTS frames of one single channel element longer than 192 bits each: the CRC covers the header and the element's first 192 "
        "bits, and every frame's verifies.", data, rows, [stream("AAC LC", 44100, 1, "Mono", 20 * 1024, vbr=True)], [],
        {"ADTS/Frame/CRC/Check": "verified", "ADTS/Frame/IsProtected": "true"})

    frames = [adts_frame([u], channels=1, protect=True, bad_header_crc=(i == 5)) for i, u in enumerate(mono)]
    data, rows = concat(frames)
    add("crc-mono-damaged", "Protected mono frames, one of which has a wrong CRC, which fails.", data, rows,
        [stream("AAC LC", 44100, 1, "Mono", 20 * 1024, vbr=True)], [["aac.crc-mismatch", "1 ADTS frame fails the CRC check"]],
        {"ADTS/Frame[5]/CRC/Check": "mismatch", "ADTS/Frame[4]/CRC/Check": "verified"})

    groups = [mono[i:i + 4] for i in range(0, 20, 4)]
    data, rows = concat([adts_frame(g, channels=1, protect=True) for g in groups])
    add("crc-blocks", "Protected frames of four raw data blocks each: the header's CRC covers the header and the block positions, and each block ends in a "
        "CRC over its single channel element's first 192 bits.", data, rows, [stream("AAC LC", 44100, 1, "Mono", 20 * 1024, vbr=True)],
        [], {"ADTS/Frame/Raw Data Blocks": "4", "ADTS/Frame/CRC/Check": "verified", "ADTS/Frame/Raw Data Block CRC[2]/Check": "verified"},
        ffprobe_streams=False)

    data, rows = concat([adts_frame(g, channels=1, protect=True, bad_header_crc=(i == 2), bad_block_crc=(i == 3)) for i, g in enumerate(groups)])
    add("crc-blocks-damaged", "Frames of four raw data blocks, one with a wrong header CRC, which fails, and one with a wrong CRC after its second block, "
        "which fails too.", data, rows, [stream("AAC LC", 44100, 1, "Mono", 20 * 1024, vbr=True)],
        [["aac.crc-mismatch", "2 ADTS frames fail the CRC check"]],
        {"ADTS/Frame[2]/CRC/Check": "mismatch", "ADTS/Frame[3]/Raw Data Block CRC[1]/Check": "mismatch"},
        ffprobe_streams=False)

    blocks = audible_mono_blocks()
    data, rows = concat([adts_frame(blocks[i:i + 4], rate=48000, channels=1, protect=True) for i in range(0, len(blocks), 4)])
    add("crc-blocks-audible", "Protected frames of four raw data blocks each, every block and header CRC correct: the blocks are the access units "
        f"{AUDIBLE_UNITS.start} to {AUDIBLE_UNITS.stop - 1} of {AUDIBLE_SOURCE}, a tone, so each block differs from the others.", data, rows,
        [stream("AAC LC", 48000, 1, "Mono", len(blocks) * 1024, vbr=True)], [],
        {"ADTS/Frame/Raw Data Blocks": "4", "ADTS/Frame/CRC/Check": "verified", "ADTS/Frame/Raw Data Block CRC[2]/Check": "verified"},
        ffprobe_streams=False)
    out[-1][2]["derived"] = {"from": f"../{AUDIBLE_SOURCE}", "tool": "scripts/fixtures/make_mp4_fixtures.py"}

    groups = [stereo[i:i + 3] for i in range(0, 30, 3)]
    data, rows = concat([adts_frame(g) for g in groups])
    add("raw-blocks", "Unprotected frames of three raw data blocks each: only the first block's start is known.", data, rows,
        [stream("AAC LC", 44100, 2, "Stereo", 30 * 1024, vbr=True)], [], {"ADTS/Frame/Raw Data Blocks": "3"})

    frames = [adts_frame([u]) for u in stereo]
    damaged = list(frames)
    damaged[10] = b"\x00\x00" + damaged[10][2:]
    data, rows = concat(damaged)
    rows = [r for i, r in enumerate(rows) if i != 10]
    add("damaged-header", "Frame 11's sync word is overwritten: its bytes are a gap, and sync is found again at the next frame.", data, rows,
        [stream("AAC LC", 44100, 2, "Stereo", 29 * 1024, vbr=True)], [["aac.sync-lost", "ADTS sync is lost for"]],
        skip={"ffprobe": "ffmpeg resyncs after damage in its own way.", "faad": "faad2 stops at the damaged frame."})

    long_frame = bytearray(frames[7])
    length = len(long_frame) + 50
    long_frame[3] = (long_frame[3] & 0xFC) | (length >> 11)
    long_frame[4] = (length >> 3) & 0xFF
    long_frame[5] = ((length & 7) << 5) | (long_frame[5] & 0x1F)
    damaged = list(frames)
    damaged[7] = bytes(long_frame)
    data, rows = concat(damaged)
    add("damaged-length", "Frame 8 states a length 50 bytes too long: the next frame's header inside it cuts it short where the damage is.", data, rows,
        [stream("AAC LC", 44100, 2, "Stereo", 30 * 1024, vbr=True, lost_samples=1024)], [["aac.frame-damaged", "cut short by the next frame's header"]],
        skip={"ffprobe": "ffmpeg resyncs after damage in its own way.", "faad": "faad2 stops at the damaged frame."})

    data, rows = concat(frames[:20])
    junk = bytes(range(1, 101))
    data = junk + data + b"trailing bytes"
    rows = [(o + 100, l) for o, l in rows]
    add("junk-around", "100 bytes of junk before the first frame and 14 after the last.", data, rows,
        [stream("AAC LC", 44100, 2, "Stereo", 20 * 1024, vbr=True)],
        [["aac.leading-junk", "100 bytes before the first ADTS frame"], ["aac.trailing-data", "14 bytes after the last ADTS frame"]],
        skip={"ffprobe": "ffmpeg's ADTS probe does not look past junk at the start.", "faad": "faad2 reads ADTS only from the first byte.",
              "faad_trace": "faad2 reads ADTS only from the first byte."})

    # A file cut inside a frame: the stream starts late, and its first block, whose overlap is missing, is left out as after a gap.
    cut = frames[10][len(frames[10]) // 2:]
    data, rows = concat(frames[11:31])
    data = cut + data
    rows = [(o + len(cut), l) for o, l in rows]
    add("cut-start", "The file starts inside a frame: its bytes are no audio, and the first block after them is left out as after a gap.", data, rows,
        [stream("AAC LC", 44100, 2, "Stereo", len(rows) * 1024, vbr=True)], [["aac.leading-junk", f"{len(cut)} bytes before the first ADTS frame"]],
        skip={"faad": "faad2 reads ADTS only from the first byte.",
              "faad_trace": "faad2 reads ADTS only from the first byte."})

    # Zero bytes between frames: up to two do not break the chain (the lead, 2026-12-15), three or more are junk, and a run between two streams is a gap.
    def laid(pieces):
        """The data of frames and runs of zero bytes laid one after another: the frames' and the zero runs' (offset, length)."""
        laid_data, laid_rows, zeros = b"", [], []
        for piece in pieces:
            if isinstance(piece, int):
                zeros.append((len(laid_data), piece))
                laid_data += bytes(piece)
            else:
                laid_rows.append((len(laid_data), len(piece)))
                laid_data += piece
        return laid_data, laid_rows, zeros

    zero_note = "observed with ffmpeg 8.0.1: ffprobe refuses to open the file (\"Invalid data found when processing input\")."
    faad_note = "observed with faad2 2.11.2: faad -i counts the frames before the first run of zero bytes only."
    zero_skip = {"ffprobe": zero_note, "faad": faad_note}
    data, rows, zeros = laid([p for i, fr in enumerate(frames[:8]) for p in ((fr, 1) if i < 7 else (fr,))])
    add("zero-bytes-after-every-frame", "Eight ADTS frames, each but the last followed by one zero byte. Up to two zero bytes between frames do not break the chain: the frames are one "
        "stream and the zero bytes are reported, not lost sync (decided by the lead, 2026-12-15).", data, rows,
        [stream("AAC LC", 44100, 2, "Stereo", 8 * 1024, vbr=True)], [["aac.zero-bytes-between-frames", "7 places"]], skip=zero_skip, zero_bytes=zeros)

    data, rows, zeros = laid([p for i, fr in enumerate(frames[:12]) for p in ((fr, i % 3) if i < 11 else (fr,)) if p != 0])
    add("zero-bytes-between-frames", "Twelve ADTS frames, with none, one or two zero bytes after each in turn: one stream, with the zero bytes reported and no gap in the decoded output.",
        data, rows, [stream("AAC LC", 44100, 2, "Stereo", 12 * 1024, vbr=True)], [["aac.zero-bytes-between-frames", "7 places"]], skip=zero_skip, zero_bytes=zeros)

    data, rows, zeros = laid(frames[:4] + [3] + frames[4:8] + [4] + frames[8:12])
    add("zero-bytes-between-chains", "Twelve ADTS frames in three groups of four that follow each other directly, with three zero bytes between the first two groups and four between "
        "the last two. More than two zero bytes are junk like any other bytes: each run is a gap of lost sync, found again at the next chain.", data, rows,
        [stream("AAC LC", 44100, 2, "Stereo", 12 * 1024, vbr=True)],
        [["aac.sync-lost", "ADTS sync is lost for 3 bytes"], ["aac.sync-lost", "ADTS sync is lost for 4 bytes"]], skip=zero_skip)

    data, rows, zeros = laid(frames[:5] + [1] + [adts_frame([u], rate=48000) for u in stereo[:5]])
    add("zero-bytes-before-stream-change", "Five ADTS frames at 44100 Hz, one zero byte, then five at 48000 Hz. Zero bytes between frames of one stream do not break it, but these lie "
        "between two streams: they are a gap, not a place inside a stream.", data, rows,
        [stream("AAC LC", 44100, 2, "Stereo", 5 * 1024, vbr=True), stream("AAC LC", 48000, 2, "Stereo", 5 * 1024, vbr=True)],
        [["aac.sync-lost", "ADTS sync is lost for 1 byte"], ["aac.stream-changed", "48000 Hz"]],
        skip=zero_skip)

    data, rows = concat(frames[:15] + [adts_frame([u], rate=48000) for u in stereo[:15]])
    add("stream-change", "15 frames at 44100 Hz, then 15 at 48000 Hz, as when two files are joined: two streams.", data, rows,
        [stream("AAC LC", 44100, 2, "Stereo", 15 * 1024, vbr=True),
         stream("AAC LC", 48000, 2, "Stereo", 15 * 1024, vbr=True)],
        [["aac.stream-changed", "from AAC LC, 44100 Hz, channel configuration 2 to AAC LC, 48000 Hz"]],
        skip={"ffprobe": "ffmpeg keeps one stream across the change of sample rate."})

    data, rows = concat([adts_frame([u], mpeg2=True) for u in stereo[:20]])
    add("mpeg2", "MPEG-2 ADTS (ID 1), whose profile 1 is LC as in MPEG-4.", data, rows,
        [stream("AAC LC", 44100, 2, "Stereo", 20 * 1024, vbr=True)], [], {"ADTS/Frame/Version": "MPEG-2"})

    data, rows = concat(frames[:12])
    data = data[:-5]
    rows = rows[:11] + [(rows[11][0], len(data) - rows[11][0])]
    add("truncated", "The last frame is cut 5 bytes short.", data, rows,
        [stream("AAC LC", 44100, 2, "Stereo", 12 * 1024, vbr=True, lost_samples=1024)], [["aac.frame-truncated", "of its"]],
        skip={"ffprobe": "ffmpeg drops the cut frame.", "faad": "faad2 does not count the cut frame."})

    # ADTS with channel configuration 0: each raw data block starts with a program config element.
    def pce_block():
        bits = Bits()
        bits.put(5, 3)
        start = bits.count
        bits.put(0, 4).put(1, 2).put(rate_index(48000), 4)
        bits.put(2, 4).put(0, 4).put(1, 4).put(1, 2).put(0, 3).put(0, 4)
        bits.put(0, 1).put(0, 1).put(0, 1)
        bits.put(0, 1).put(0, 4).put(1, 1).put(0, 4).put(1, 1).put(1, 4).put(0, 4)
        bits.align()
        bits.put(0, 8)
        _ = start
        from mp4_boxes import cpe, sce
        sce(bits)
        cpe(bits, 0)
        cpe(bits, 1)
        sce(bits, element=3)
        bits.put(7, 3)
        return bits.align().bytes()

    data, rows = concat([adts_frame([pce_block()], rate=48000, channels=0) for _ in range(12)])
    add("pce", "Channel configuration 0: every raw data block starts with a program config element for 5.1.", data, rows,
        [stream("AAC LC", 48000, 6, "5.1", 12 * 1024, vbr=True)], [],
        {"ADTS/Frame/Raw Data Block": "PCE, SCE, CPE, CPE, LFE", "ADTS/Frame/Channel Configuration": "0 (defined in a program config element)"})

    # ADIF: the header with one program config element, then raw data blocks with nothing between them.
    bits = Bits()
    bits.put(int.from_bytes(b"ADIF", "big"), 32).put(0, 1).put(0, 1).put(0, 1).put(0, 1).put(128000, 23).put(0, 4)
    bits.put(0, 20)
    bits.put(0, 4).put(1, 2).put(rate_index(44100), 4).put(1, 4).put(0, 4).put(0, 4).put(0, 2).put(0, 3).put(0, 4).put(0, 1).put(0, 1).put(0, 1)
    bits.put(1, 1).put(0, 4)
    bits.align()
    bits.put(0, 8)
    header = bits.bytes()
    body = b"".join(stereo[:20])
    data = header + body
    out.append(("adif.aac", data, {
        "description": "ADIF: a constant bitrate of 128000 bit/s and one program config element with a channel pair, then 20 raw data blocks.",
        "length": len(data), "format": "AAC", "boxes": [],
        "streams": [{"codec": "AAC LC", "sample_rate": 44100, "channels": 2, "channel_mode": "Stereo", "channel_layout": SPEAKERS[2],
                     "samples": 20 * 1024, "is_vbr": False}],
        "units": [[len(header) + sum(len(u) for u in stereo[:i]), len(stereo[i])] for i in range(20)],
        "fields": {"ADIF/ADIF Header/Bitrate": "128000 bit/s", "ADIF/Raw Data Block": "CPE", "ADIF/Raw Data Block[1]": "CPE, FIL",
                   "ADIF/Statistics/Blocks": "20 blocks", "ADIF/Statistics/Largest Block": f"{max(len(u) for u in stereo[:20])} bytes"},
        "findings": [],
        "crosscheck": {"ffprobe": False, "faad": None, "skip": {"ffprobe": "ffmpeg does not read ADIF.", "faad": "faad2 reads ADIF headers but reports no duration."}},
    }))

    # ADIF headers the detector hands to the parser although they are cut or name no channels or no sampling frequency: the parser reports them.
    def adif_header(index, front):
        bits = Bits()
        bits.put(int.from_bytes(b"ADIF", "big"), 32).put(0, 1).put(0, 1).put(0, 1).put(0, 1).put(128000, 23).put(0, 4)
        bits.put(0, 20)
        bits.put(0, 4).put(1, 2).put(index, 4).put(front, 4).put(0, 4).put(0, 4).put(0, 2).put(0, 3).put(0, 4).put(0, 1).put(0, 1).put(0, 1)
        if front:
            bits.put(1, 1).put(0, 4)
        bits.align()
        bits.put(0, 8)
        return bits.bytes() + b"".join(stereo[:2])

    for name, description, cut, finding in (
        ("adif-header-truncated", "ADIF whose header ends inside the program config element: the file stops after 12 bytes.", header[:12], ["aac.adif-header-truncated", "ends inside a field"]),
        ("adif-header-no-channels", "ADIF whose program config element lists no channel elements (sampling frequency index 4, 44100 Hz), then two raw data blocks that are not read.",
         adif_header(rate_index(44100), 0), ["aac.adif-header-invalid", "names no channels"]),
        ("adif-header-reserved-rate", "ADIF whose program config element lists a channel pair but has the reserved sampling frequency index 13, then two raw data blocks that are not read.",
         adif_header(13, 1), ["aac.adif-header-invalid", "sampling frequency index 13"]),
    ):
        out.append((name + ".aac", cut, {
            "description": description, "length": len(cut), "format": "AAC", "boxes": [], "streams": [], "units": [], "fields": {},
            "findings": [finding],
            "crosscheck": {"ffprobe": False, "faad": None, "skip": {"ffprobe": "ffmpeg does not read ADIF.", "faad": "faad2 reads ADIF headers but reports no duration."}},
        }))

    # ADTS headers inside an MP3: three consistent ADTS frames in the gap between MPEG frames ranks below the MPEG stream.
    mpeg = b"".join(mpeg_frames(10))
    adts = b"".join(frames[:3])
    data = mpeg[:417 * 5] + adts + mpeg[417 * 5:]
    out.append(("adts-inside-mp3.mp3", data, {
        "description": "Ten MPEG-1 Layer III frames with three consistent ADTS frames between the fifth and sixth: MPEG audio wins, the ADTS bytes are a gap.",
        "length": len(data), "format": "MPEG Audio", "boxes": [],
        "streams": [{"codec": "MPEG-1 Layer III", "sample_rate": 44100, "channels": 2, "channel_mode": "Stereo", "channel_layout": SPEAKERS[2],
                     "samples": 10 * 1152, "is_vbr": False}],
        "units": [[i * 417 + (len(adts) if i >= 5 else 0), 417] for i in range(10)], "fields": {},
        "findings": [["mpeg-audio.sync-lost", f"Sync is lost for {len(adts)} bytes"]],
        "crosscheck": {"ffprobe": False, "faad": None, "skip": {"ffprobe": "the MPEG fixtures' cross-check covers MPEG audio; ffmpeg resyncs inside the gap its own way."}},
    }))
    return out


def edition_2026():
    """What ISO/IEC 14496-12:2026 allows or asks and the parser did not follow before."""
    lc = asc(2, 44100, 2, sbr=False, signaling="backward")
    samples = units("stereo", 20)
    out = []
    faad = {"ffprobe": True, "mp4box": True, "faad": faad_line("LC AAC", 2, 44100)}
    stream_row = [stream("AAC LC", 44100, 2, "Stereo", 20 * 1024, vbr=True)]
    length = 20 * 1024 * 1000 // 44100

    def aac(name, description, findings=(), fields=None, crosscheck=faad, **options):
        track = Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2), **options)
        data, records, offsets = movie([track])
        return (name, data, {
            "description": description, "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)), "streams": stream_row,
            "units": unit_list(offsets[0], samples, 10), "fields": fields or {}, "findings": [list(f) for f in findings], "crosscheck": crosscheck})

    out.append(aac("sample-group-essential-unknown",
                   "A track whose sample table holds an sgpd box of version 3, which marks its group of the unknown type wxyz essential: ISO/IEC 14496-12 8.9.3.1 has a reader leave such a track alone, and the analyzer reads it and says so.",
                   [["mp4.essential-sample-group", "wxyz"]], extra=[fullbox("sgpd", 3, 0, b"wxyz" + u32(1) + u32(0) + u32(1) + u8(0)), fullbox("sbgp", 0, 0, b"wxyz" + u32(1) + u32(20) + u32(1))],
                   crosscheck=SKIP_ALL))
    out.append(aac("edit-list-repeated", "An edit list with RepeatEdits (flag 1) and a tkhd duration of two runs of it: the track is as long as its repetitions, so the durations are not compared with the edits' sum.",
                   edits=[(length, 0)], edit_flags=1, presented=2 * length, crosscheck=SKIP_ALL))
    out.append(aac("tkhd-duration-indefinite", "A tkhd duration of all ones without an edit list and with an mdhd duration of all ones: allowed (ISO/IEC 14496-12 8.3.2.3), so nothing is said.",
                   mdhd_duration=0xFFFFFFFF, presented=0xFFFFFFFF, crosscheck=skip_mediainfo("MediaInfo computes a track header duration from the media's duration of all ones.")))
    out.append(aac("tkhd-duration-indefinite-known", "A tkhd duration of all ones beside an edit list that does not repeat: ISO/IEC 14496-12 8.3.2.3 does not allow it, and the analyzer says so.",
                   [["mp4.tkhd-duration-indefinite", "indefinite duration"]], edits=[(length, 0)], presented=0xFFFFFFFF, crosscheck=skip_mediainfo("MediaInfo gives a tkhd duration of all ones as one unit more than its figure.")))
    out.append(aac("edit-list-single-dwell", "An edit list of one edit at a media rate of 0, which holds one moment: the Gapless node states no samples or padding for it.",
                   [["mp4.edit-list-rate", "other than 1"]], edits=[(10000, 1024, 0)], crosscheck=SKIP_ALL))
    out.append(aac("mdhd-composition-offsets", "A track whose ctts box delays every sample by 1,024 and whose mdhd duration counts it, as ISO/IEC 14496-12 8.4.2.3 recommends: no mismatch with stts.",
                   extra=[fullbox("ctts", 0, 0, u32(1) + u32(20) + u32(1024))], mdhd_duration=21 * 1024, crosscheck=SKIP_ALL))
    out.append(aac("edit-list-dwell", "An edit list whose second edit has a media rate of 0 (a dwell) of 10 seconds at media time 1,024: it holds one moment and uses up no media, so it does not end past the media.",
                   [["mp4.edit-list-several-edits", "2 stretches"], ["mp4.edit-list-rate", "other than 1"]], edits=[(length, 0), (10000, 1024, 0)], crosscheck=SKIP_ALL))

    data, records, offsets = movie([Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2))])
    patched = bytearray(data)
    at = patched.index(b"tkhd") + 36
    patched[at:at + 4] = struct.pack(">hh", -1, -2)
    out.append(("tkhd-negative-layer", bytes(patched), {
        "description": "A tkhd box whose layer is -1 and whose alternate group is -2: both fields are signed (ISO/IEC 14496-12 8.3.2.2).", "length": len(data), "format": "MP4",
        "boxes": boxes_of(records, len(data)), "streams": stream_row, "units": unit_list(offsets[0], samples, 10),
        "fields": {"MP4/moov/trak/tkhd/Layer": "-1", "MP4/moov/trak/tkhd/Alternate Group": "-2"}, "findings": [], "crosscheck": faad}))

    track = Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2))
    for name, first, description, findings in (
            ("ftyp-after-free", box("free", bytes(8)), "A free box, whose size is not fixed, before ftyp.", [["mp4.ftyp-not-first", "free box"]]),
            ("ftyp-after-pnot", box("pnot", u32(0) + u16(0) + b"PICT" + u16(1)), "QuickTime's pnot box, of a fixed size of 20 bytes, before ftyp, which the standard allows for a box of fixed size.", [])):
        data, records, offsets = movie([track], ftyp_box=first, before=[ftyp()])
        out.append((name, data, {
            "description": description, "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)), "streams": stream_row,
            "units": unit_list(offsets[0], samples, 10), "fields": {}, "findings": findings, "crosscheck": SKIP_ALL}))

    # PCM of 96,000 Hz whose sample entry holds half the rate in its 16.16 field and the actual one in an srat box.
    pcm = b"".join(struct.pack("<hh", (i * 300) % 20000 - 10000, (i * 170) % 16000 - 8000) for i in range(100))
    entry = box(b"ipcm", bytes(6) + u16(1) + u16(0) + u16(0) + u32(0) + u16(2) + u16(16) + u16(0) + u16(0) + u32(48000 << 16), fullbox("pcmC", 0, 0, bytes([1, 16])),
                fullbox("srat", 0, 0, u32(96000)))
    track = Track(1, [pcm[i:i + 40] for i in range(0, len(pcm), 40)], 96000, 2, entry, durations=[10] * 10, chunk=2)
    data, records, offsets = movie([track])
    out.append(("ipcm-with-srat", data, {
        "description": "16-bit stereo PCM of 96,000 Hz in MP4 whose sample entry states 48,000 Hz and whose srat box states the actual 96,000 Hz (ISO/IEC 14496-12 12.2.3).",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)), "streams": [stream("PCM", 96000, 2, "Stereo", 100)], "units": [],
        "fields": {"MP4/moov/trak/mdia/minf/stbl/stsd/ipcm/srat": "96000 Hz"}, "findings": [], "crosscheck": skip_mediainfo("MediaInfo reports the sample entry's 48,000 Hz, not the srat box's rate.")}))
    return out


def track_labels():
    """The boxes that tell tracks apart and restrict them (ISO/IEC 14496-12 8.3.3, 8.4.6, 8.10.4, 8.10.5, 8.15, 13.5, 13.6)."""
    lc = asc(2, 44100, 2, sbr=False, signaling="backward")
    samples = units("stereo", 20)
    role = b"urn:mpeg:dash:role:2011"
    two = lambda: [stream("AAC LC", 44100, 2, "Stereo", 20 * 1024, vbr=True)] * 2
    out = []

    first = Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2), after_mdhd=[elng(b"en-US")], after_mdia=[
        box("tref", b"", box("cdsc", u32(2)), box("adda", u32(2))),
        box("udta", b"", kind(role, b"main"), labl(1, b"en-US", b"Dialog"), labl(2, b"en", b"Languages", group=True))])
    second = Track(2, samples, 44100, 2, aac_entry(lc, 44100, 2), after_mdhd=[elng(b"de-CH")], after_mdia=[box("udta", b"", kind(b"urn:example:kind"))])
    groups = box("grpl", b"", entity_group("altr", 100, [1, 2]),
                 entity_group("prsl", 101, [2], 0x7000, b"de\0" + u8(1) + b"mhm2\0", elng(b"de"), kind(role, b"dub"), labl(1, b"de", b"Deutsch")))
    meta = fullbox("meta", 0, 0, b"", hdlr(b"null", b""), groups)
    data, records, offsets = movie([first, second], after=(meta,))
    out.append(("track-labels", data, {
        "description": "Two AAC LC tracks told apart by elng boxes, kind and label boxes in their user data, track references and, in a meta box, a group of alternatives and a preselection with all its optional fields.",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)), "streams": two(),
        "units": unit_list(offsets[0], samples, 10) + unit_list(offsets[1], samples, 10),
        "fields": {"MP4/moov/trak/mdia/elng": "en-US", "MP4/moov/trak/tref/cdsc": "track 2", "MP4/moov/trak/udta/kind": "main", "MP4/moov/trak/udta/labl": "Dialog",
                   "MP4/meta/grpl/altr": "group 100 of 1, 2", "MP4/meta/grpl/prsl": "group 101 of 2", "MP4/meta/grpl/prsl/Selection Priority": "1",
                   "MP4/meta/grpl/prsl/Interleaving Tag": "mhm2", "MP4/meta/grpl/prsl/kind": "dub"},
        "findings": [], "crosscheck": {"ffprobe": True, "mp4box": False, "faad": None, "skip": {"mp4box": "MP4Box 2.2 does not list the label boxes (observed).", "faad": "faad2 reads one track.",
                       "faad_trace": "faad2 reads one track."}}}))

    data, records, offsets = movie([Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2), after_mdia=[box("tref", b"", box("chap", u32(0) + u32(2) + u32(2)))])])
    out.append(("track-reference-invalid", data, {
        "description": "A track reference that names track ID 0 and track 2 twice, where the file has no track 2.", "length": len(data), "format": "MP4",
        "boxes": boxes_of(records, len(data)), "streams": two()[:1], "units": unit_list(offsets[0], samples, 10), "fields": {"MP4/moov/trak/tref/chap": "tracks 0, 2, 2"},
        "findings": [["mp4.track-reference-invalid", "names track ID 0 or one track twice"]], "crosscheck": SKIP_ALL}))

    # Apple's QuickTime File Format allows track ID 0 for an empty reference.
    data, records, offsets = movie([Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2), after_mdia=[box("tref", b"", box("chap", u32(0) + u32(2)))])], ftyp_box=ftyp(b"qt  ", 0, (b"qt  ",)))
    out.append(("track-reference-empty-quicktime", data, {
        "description": "A QuickTime file with a track reference whose first entry is track ID 0, an empty reference (Apple's QuickTime File Format): no finding.", "length": len(data), "format": "MP4",
        "boxes": boxes_of(records, len(data)), "streams": two()[:1], "units": unit_list(offsets[0], samples, 10), "fields": {"MP4/moov/trak/tref/chap": "tracks 0, 2"},
        "findings": [], "crosscheck": SKIP_ALL}))

    # Restriction together with encryption, in both orders (13.5.2, 13.6.1): the format behind both is named, and the samples are encrypted.
    protection = sinf(frma(b"mp4a"), schm(b"cenc"), box("schi", b"", tenc()))
    for name, code, children, description in [
        ("restricted-audio-under-encryption", b"enca", [sinf(frma(b"resa"), schm(b"cenc"), box("schi", b"", tenc())), box("rinf", b"", frma(b"mp4a"), schm(b"test"))],
         "An encrypted audio sample entry over a restricted one over mp4a: the stream is MPEG-4 audio, and its encrypted samples are not read."),
        ("encrypted-audio-under-restriction", b"resa", [box("rinf", b"", frma(b"enca"), schm(b"test")), protection],
         "A restricted audio sample entry over an encrypted one over mp4a: the stream is MPEG-4 audio, and its encrypted samples are not read."),
    ]:
        entry = mp4a(2, 44100, esds(0x40, lc), *children, format=code)
        data, records, offsets = movie([Track(1, samples, 44100, 2, entry)])
        out.append((name, data, {
            "description": description, "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)), "streams": [{**two()[0], "protection": {"scheme": "Common Encryption, AES-CTR (cenc)", "is_encrypted": True, "systems": []}}], "units": [], "fields": {},
            "findings": [["mp4.restricted-entry", "Its original format is mp4a"], ["mp4.samples-encrypted", ""]],
            # MediaInfo goes by the sample entry: enca is encrypted, whatever stands behind it.
            "crosscheck": {**SKIP_ALL, **({"encryption": {"mediainfo": "Encrypted"}} if code == b"enca" else {})}}))

    entry = mp4a(2, 44100, esds(0x40, lc), box("rinf", b"", frma(b"enca"), schm(b"test")), sinf(frma(b"mp4a"), schm(b"cenc"), box("schi", b"", tenc(is_protected=0, iv_size=0))), format=b"resa")
    data, records, offsets = movie([Track(1, samples, 44100, 2, entry)])
    out.append(("clear-audio-under-restriction", data, {
        "description": "A restricted audio sample entry over an encrypted one over mp4a whose tenc box says not protected: the samples are read, and no finding calls them encrypted.",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)), "streams": [{**two()[0], "protection": {"scheme": "Common Encryption, AES-CTR (cenc)", "is_encrypted": False, "systems": []}}],
        "units": unit_list(offsets[0], samples, 10), "fields": {},
        "findings": [["mp4.restricted-entry", "Its original format is mp4a"], ["mp4.protected-samples-clear", "no sample is protected"]],
        # MediaInfo goes by the sample entry, and faad2 rejects a restricted one.
        "crosscheck": {**SKIP_ALL}}))

    for name, code, children, findings, description, read in [
        ("restricted-audio", b"resa", [box("rinf", b"", frma(b"mp4a"), schm(b"test"))], [["mp4.restricted-entry", "is restricted (resa"]],
         "A restricted audio sample entry over mp4a, with a rinf box of a made-up scheme: its samples are analyzed as MPEG-4 audio.", True),
        ("restricted-audio-no-frma", b"resa", [box("rinf", b"", schm(b"test"))], [["mp4.restricted-entry-no-frma", "has no frma box in a rinf box"], ["mp4.codec-not-analyzed", "resa"]],
         "A restricted audio sample entry whose rinf box names no original format.", False),
        ("incomplete-audio", b"icpa", [box("cinf", b"", frma(b"mp4a"))], [["mp4.incomplete-entry", "is of an incomplete track (icpa"]],
         "An incomplete audio sample entry over mp4a: its samples are analyzed as MPEG-4 audio.", True),
        ("incomplete-audio-no-frma", b"icpa", [], [["mp4.incomplete-entry-no-frma", "has no frma box in a cinf box"], ["mp4.codec-not-analyzed", "icpa"]],
         "An incomplete audio sample entry without a cinf box.", False),
    ]:
        entry = mp4a(2, 44100, esds(0x40, lc), *children, format=code)
        data, records, offsets = movie([Track(1, samples, 44100, 2, entry)])
        out.append((name, data, {
            "description": description, "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)),
            "streams": two()[:1] if read else [], "units": unit_list(offsets[0], samples, 10) if read else [], "fields": {}, "findings": findings,
            "crosscheck": SKIP_ALL if read else {**SKIP_ALL, "mediainfo": False, "skip": {**SKIP_ALL["skip"], "mediainfo": "MediaInfo reports a track for a wrapper entry that names no original format."}}}))
    return out


def data_references():
    """Tracks whose dref box says that the media data is not in this file as the sample tables count it (ISO/IEC 14496-12 8.7.2)."""
    lc = asc(2, 44100, 2, sbr=False, signaling="backward")
    samples = units("stereo", 20)
    elsewhere = [["mp4.samples-elsewhere", "another file"]]
    out = []
    url = fullbox("url ", 0, 0, b"media.bin\0")
    data, records, offsets = movie([Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2), data_entries=[url])])
    out.append(("data-reference-url", data, {
        "description": "A track whose data reference is a url without the same-file flag, so its chunk offsets count in another file: its samples are not read from this one.",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)), "streams": [], "units": [], "fields": {}, "findings": elsewhere, "crosscheck": skip_mediainfo("MediaInfo takes the sample tables' offsets as this file's, whatever the data reference names.")}))

    second = aac_entry(lc, 44100, 2)
    second.payload = second.payload[:6] + u16(2) + second.payload[8:]
    track = Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2), more_entries=[second], stsc_box=stsc([(1, 10, 1), (2, 10, 2)]), data_entries=[fullbox("url ", 0, 1), url])
    data, records, offsets = movie([track])
    out.append(("data-reference-two-files", data, {
        "description": "A track of two sample descriptions, the second with a data reference to another file: the first chunk's 10 samples are read, the second chunk's are not.",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)), "streams": [stream("AAC LC", 44100, 2, "Stereo", 10 * 1024, vbr=True)],
        "units": unit_list(offsets[0][:10], samples[:10], 10), "fields": {}, "findings": [["mp4.samples-elsewhere", "10 samples of track 1"]], "crosscheck": skip_mediainfo("MediaInfo takes the sample tables' offsets as this file's, whatever the data reference names.")}))

    # The media in an imda box of identifier 7, which an imdt entry names; offsets count from the box's payload, which starts with the identifier.
    for name, named, boxes, description, streams, findings in [
        ("data-reference-imda", 7, 1, "A track whose data reference is an imdt entry, naming the imda box of identifier 7 that holds its samples and follows the moov box: they are read.",
         True, []),
        ("data-reference-imda-missing", 9, 1, "A track whose data reference is an imdt entry naming identifier 9, where the file's imda box has identifier 7: its samples are not read.",
         False, [["mp4.samples-elsewhere", "that the file does not have"]]),
        ("data-reference-imda-repeated", 7, 2, "A track whose data reference names identifier 7, which two imda boxes have: the first is read.",
         True, [["mp4.imda-identifier-repeated", "has the identifier 7 of one before it"]]),
    ]:
        track = Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2), data_entries=[fullbox("imdt", 0, 0, u32(named))])
        chunks = track.chunks()
        offsets = [4 + sum(len(s) for c in chunks[:i] for s in c) for i in range(len(chunks))]
        length = 20 * 1024 * 1000 // 44100
        data, records = write([ftyp(), box("moov", b"", mvhd(1000, length, next_track=2), track.trak(offsets, 1000))] + [box("imda", u32(7) + b"".join(samples)) for _ in range(boxes)])
        first = next(o for p, o, s in records if p.endswith("imda"))
        out.append((name, data, {
            "description": description, "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)),
            "streams": [stream("AAC LC", 44100, 2, "Stereo", 20 * 1024, vbr=True)] if streams else [],
            "units": unit_list([first + 8 + o for o in offsets], samples, 10) if streams else [],
            "fields": {"MP4/moov/trak/mdia/minf/dinf/dref/imdt/Identified Media Data ID": str(named)},
            "findings": findings, "crosscheck": skip_mediainfo("MediaInfo takes the sample tables' offsets as this file's, whatever the data reference names.")}))

    snim = [fullbox("snim", 0, 0)]
    fragments = fragmented("data-reference-snim", description="A fragmented MP4 whose data reference is an snim entry, with neither a base data offset nor default-base-is-moof: the offsets count from the payload of the imda box of the fragment's sequence number, which follows the moof box, so the samples are read there.",
                           data_entries=snim, imda=True, moof_base=False)
    fragments += fragmented("data-reference-snim-moof", description="An snim data reference with default-base-is-moof: the offsets count from the moof box, whatever the reference names, so the samples in the imda boxes after it are read (ISO/IEC 14496-12 8.8.7.1, Table 6).",
                            data_entries=snim, imda=True)
    fragments += fragmented("data-reference-url-moof", description="A url data reference without the same-file flag with default-base-is-moof: the offsets count from the moof box, so the samples are read from this file.",
                            data_entries=[url])
    fragments += fragmented("data-reference-url-base", description="A url data reference without the same-file flag with a base data offset past this file's end, which counts in the other file: the samples are not read, and nothing is said of this file's bounds.",
                            findings=[("mp4.samples-elsewhere", "another file")], data_entries=[url], base_offset=1 << 20)
    for name, data, manifest in fragments:
        manifest["crosscheck"] = skip_mediainfo("MediaInfo reads the fragments' samples whatever the data reference names.")
        out.append((name, data, manifest))

    # Track 1's samples are in another file, at offsets from its start and of more bytes than this file holds; track 2's are here.
    first = Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2), data_entries=[url], stsz_box=stsz([4000] * 20))
    data, records, offsets = movie([first, Track(2, samples, 44100, 2, aac_entry(lc, 44100, 2))], stco_boxes=[stco([0, 40000]), None])
    out.append(("data-reference-first-track", data, {
        "description": "Two tracks: the first with its samples in another file, at offsets from that file's start and of more bytes than this one holds; the second in this file, read whole.",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)), "streams": [stream("AAC LC", 44100, 2, "Stereo", 20 * 1024, vbr=True)],
        "units": unit_list(offsets[1], samples, 10), "fields": {}, "findings": [["mp4.samples-elsewhere", "20 samples of track 1"]], "crosscheck": skip_mediainfo("MediaInfo takes the sample tables' offsets as this file's, whatever the data reference names.")}))
    out.append(fragment_continuing_elsewhere(lc, samples, url))
    other = aac_entry(asc(2, 48000, 2, sbr=False, signaling="backward"), 48000, 2)
    here = aac_entry(lc, 44100, 2)
    here.payload = here.payload[:6] + u16(2) + here.payload[8:]
    track = Track(1, samples, 44100, 2, other, more_entries=[here], stsc_box=stsc([(1, 10, 1), (2, 10, 2)]), data_entries=[url, fullbox("url ", 0, 1)])
    data, records, offsets = movie([track])
    out.append(("data-reference-first-elsewhere", data, {
        "description": "A track whose first sample description, of 48,000 Hz, has its samples in another file, and whose second, of 44,100 Hz, has them in this one: the track is read by the second.",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)), "streams": [stream("AAC LC", 44100, 2, "Stereo", 10 * 1024, vbr=True)],
        "units": unit_list(offsets[0][1:], samples[10:], 10), "fields": {}, "findings": [["mp4.samples-elsewhere", "10 samples of track 1"]],
        "crosscheck": skip_mediainfo("MediaInfo takes the sample tables' offsets as this file's, whatever the data reference names.")}))
    data, records, offsets = movie([Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2), data_entries=[fullbox("url ", 0, 0, b"\0")])])
    out.append(("data-reference-no-location", data, {
        "description": "A url data reference with neither the same-file flag nor a location, which names no other file: the samples are read from this one.",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)), "streams": [stream("AAC LC", 44100, 2, "Stereo", 20 * 1024, vbr=True)],
        "units": unit_list(offsets[0], samples, 10), "fields": {}, "findings": [["mp4.data-reference-no-location", "neither the same-file flag nor a location"]], "crosscheck": SKIP_ALL}))
    return out


def fragment_continuing_elsewhere(lc, samples, url):
    """One moof of two track fragments: the first's data has a base offset in another file, and the second, with neither a base offset nor default-base-is-moof, continues from it."""
    def trak(number, entries):
        stbl = box("stbl", b"", stsd(aac_entry(lc, 44100, 2)), stts([]), stsc([]), stsz([]), stco([]))
        return box("trak", b"", tkhd(number, 0), box("mdia", b"", mdhd(44100, 0), hdlr(b"soun"), box("minf", b"", fullbox("smhd", 0, 0, bytes(4)), dinf(*entries), stbl)))

    def trex(number):
        return fullbox("trex", 0, 0, u32(number) + u32(1) + u32(1024) + u32(0) + u32(0))

    def traf(number, base):
        sizes = b"".join(u32(len(s)) for s in samples)
        tfhd = fullbox("tfhd", 0, 0x1 if base is not None else 0, u32(number) + (u64(base) if base is not None else b""))
        return box("traf", b"", tfhd, fullbox("trun", 0, 0x200, u32(len(samples)) + sizes))

    moov = box("moov", b"", mvhd(1000, 0, next_track=3), trak(1, [url]), trak(2, [fullbox("url ", 0, 1)]), box("mvex", b"", trex(1), trex(2)))
    data, records = write([ftyp(b"iso6", 0, (b"iso6", b"mp41")), moov, box("moof", b"", fullbox("mfhd", 0, 0, u32(1)), traf(1, 0), traf(2, None))])
    return ("data-reference-continued", data, {
        "description": "A movie fragment whose first track fragment has its data in another file and whose second continues where that data ends: neither track's samples are read (ISO/IEC 14496-12 8.8.7.1, Table 6).",
        "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)), "streams": [], "units": [], "fields": {},
        "findings": [["mp4.samples-elsewhere", "continue from the data"], ["mp4.samples-elsewhere", "another file"]],
        "crosscheck": skip_mediainfo("MediaInfo lists both tracks, whose samples are not in this file.")})


def unknown_versions():
    """mvhd, tkhd, mdhd and elst of version 2, which ISO/IEC 14496-12 does not define: read as version 0, with a finding."""
    lc = asc(2, 44100, 2, sbr=False, signaling="backward")
    samples = units("stereo", 20)
    length = 20 * 1024 * 1000 // 44100
    track = Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2), edits=[(length, 0)])
    data, records, offsets = movie([track])
    patched = bytearray(data)
    for kind in (b"mvhd", b"tkhd", b"mdhd", b"elst"):
        patched[patched.index(kind) + 4] = 2
    return [("full-box-versions-unknown", bytes(patched), {
        "description": "mvhd, tkhd, mdhd and elst boxes of version 2, which ISO/IEC 14496-12 does not define: they are read as version 0.", "length": len(data), "format": "MP4",
        "boxes": boxes_of(records, len(data)), "streams": [stream("AAC LC", 44100, 2, "Stereo", 20 * 1024, vbr=True)], "units": unit_list(offsets[0], samples, 10), "fields": {},
        "findings": [["mp4.box-version-unknown", "4 boxes"]], "crosscheck": skip_mediainfo("MediaInfo reads other figures from boxes of a version it does not know.")})]


def compressed_movie():
    """A movie in a compressed movie box (ISO/IEC 14496-12 8.16.6), with the original file type box (8.16.5) before it."""
    lc = asc(2, 44100, 2, sbr=False, signaling="backward")
    samples = units("stereo", 20)
    track = Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2))
    moov = box("moov", b"", mvhd(1000, 20 * 1024 * 1000 // 44100), track.trak([0, 0], 1000))
    deflate = zlib.compressobj(9, zlib.DEFLATED, -15)
    packed = deflate.compress(write([moov])[0][8:]) + deflate.flush()
    data, records = write([ftyp(b"cmfc", 0, (b"cmfc", b"iso6")), box("otyp", b"", ftyp()), box("!mov", packed), box("mdat", b"".join(samples))])
    return [("movie-compressed", data, {
        "description": "A movie in a compressed movie box (!mov), after an otyp box holding the original file's ftyp box: the movie is not decompressed, so no track is read.", "length": len(data), "format": "MP4",
        "boxes": boxes_of(records, len(data)), "streams": [], "units": [], "fields": {}, "findings": [["mp4.moov-compressed", "compressed movie box"]], "crosscheck": SKIP_ALL})]


def review_cases():
    """Further cases of ISO/IEC 14496-12: compressed fragments, a compressed and a plain movie together, saio of a later version and odd values."""
    lc = asc(2, 44100, 2, sbr=False, signaling="backward")
    samples = units("stereo", 20)
    stream_row = [stream("AAC LC", 44100, 2, "Stereo", 20 * 1024, vbr=True)]
    out = []

    def one(name, description, findings, data, records, offsets, streams=stream_row, rows=None, fields=None, crosscheck=SKIP_ALL):
        out.append((name, data, {
            "description": description, "length": len(data), "format": "MP4", "boxes": boxes_of(records, len(data)), "streams": streams,
            "units": unit_list(offsets[0], samples, 10) if rows is None else rows, "fields": fields or {}, "findings": [list(f) for f in findings], "crosscheck": crosscheck}))

    def built(**options):
        return movie([Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2), **options)])

    deflate = zlib.compressobj(9, zlib.DEFLATED, -15)
    packed = deflate.compress(box("mfhd", bytes(8)).write(0, [], [])) + deflate.flush()
    stbl = box("stbl", b"", stsd(aac_entry(lc, 44100, 2)), stts([]), stsc([]), stsz([]), stco([]))
    trak = box("trak", b"", tkhd(1, 0), box("mdia", b"", mdhd(44100, 0), hdlr(b"soun"), box("minf", b"", fullbox("smhd", 0, 0, bytes(4)), dinf(), stbl)))
    moov = box("moov", b"", mvhd(1000, 0), trak, box("mvex", b"", fullbox("trex", 0, 0, u32(1) + u32(1) + u32(1024) + u32(0) + u32(0))))
    data, records = write([ftyp(b"cmfc", 0, (b"cmfc", b"iso6")), moov, box("!mof", packed), box("mdat", b"".join(samples)), box("!mof", packed), box("mdat", b"")])
    one("fragments-compressed", "A plain movie whose two fragments are compressed movie fragment boxes (!mof), which are not decompressed: no samples are read, and the analyzer says why.",
        [["mp4.fragment-compressed", "2 movie fragments"]], data, records, None, streams=[], rows=[], crosscheck=skip_mediainfo("MediaInfo lists the movie's track, whose fragments are compressed."))

    data, records, offsets = built()
    deflate = zlib.compressobj(9, zlib.DEFLATED, -15)
    extra = box("!mov", deflate.compress(box("mvhd", bytes(100)).write(0, [], [])) + deflate.flush())
    data, records, offsets = movie([Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2))], after=[extra])
    one("moov-and-compressed", "A moov box and a compressed movie box (!mov) in one file, which ISO/IEC 14496-12 8.16.6.1 does not allow: the moov box is read.", [["mp4.moov-and-compressed", "only one"]], data, records, offsets)

    entry = aac_entry(lc, 44100, 2)
    entry.payload = entry.payload[:6] + u16(5) + entry.payload[8:]
    data, records, offsets = movie([Track(1, samples, 44100, 2, entry)])
    one("data-reference-index", "A sample description naming data reference 5 of a dref box that holds one: its samples are read from this file.", [["mp4.data-reference-index", "names data reference 5"]], data, records, offsets)

    data, records, offsets = built(extra=[fullbox("sgpd", 4, 0, b"roll" + u32(2) + u32(0) + u32(1) + struct.pack(">h", -1)), fullbox("sbgp", 0, 0, b"roll" + u32(1) + u32(20) + u32(1))])
    one("sample-group-later-version", "An sgpd box of version 4, which ISO/IEC 14496-12 does not define, holding a roll group: it is read as version 2.", [["mp4.sgpd-version", "read as version 2"]], data, records, offsets)

    entry = aac_entry(lc, 44100, 2, extra=[fullbox("srat", 0, 0, u32(0))])
    data, records, offsets = movie([Track(1, samples, 44100, 2, entry)])
    one("srat-zero", "A sample entry with an srat box that states a sampling rate of 0: the entry's own rate is used.", [["mp4.sampling-rate-zero", "0 Hz"]], data, records, offsets)

    data, records, offsets = built(extra=[fullbox("saio", 2, 0, u32(2) + u64(0x11) + u64(0x22))])
    one("saio-version-2", "A saio box of version 2: every version but 0 has offsets of 64 bits (ISO/IEC 14496-12 8.7.9.2).", [], data, records, offsets)

    video = Track(1, samples, 44100, 2, aac_entry(lc, 44100, 2), extra=[fullbox("sgpd", 3, 0, b"rap " + u32(1) + u32(0) + u32(1) + u8(0)), fullbox("sbgp", 0, 0, b"rap " + u32(1) + u32(20) + u32(1))])
    data, records, offsets = movie([video])
    one("sample-group-essential-rap", "An sgpd box of version 3 for the random access point grouping, which the analyzer names and does not apply.", [["mp4.essential-sample-group", "does not apply"]], data, records, offsets)
    return out


def write_fixture(directory, name, data, manifest):
    directory.mkdir(parents=True, exist_ok=True)
    path = directory / (name if "." in name else name + (".mp4" if manifest.get("boxes") and name in ("fragmented", "fragmented-edit-list", "fragmented-edit-open", "fragmented-edit-open-whole-mdhd", "fragmented-edit-open-decode-time", "fragmented-edit-open-dwell", "fragmented-edit-beyond-media", "fragmented-edit-tfhd-duration", "fragmented-edit-run-durations", "fragmented-edit-decode-time", "mp3-in-mp4", "mp3-two-chunks-gap") else ".m4a"))
    if "." not in name and name.startswith("quicktime"):
        path = directory / (name + ".mov")
    path.write_bytes(data)
    stem = path.with_suffix("")
    (stem.parent / (stem.name + ".expected.json")).write_text(json.dumps(joint_stereo.apply(path, manifest), indent=1, ensure_ascii=False) + "\n", encoding="utf-8")


def main():
    import aac_block_fixtures

    fixtures = he_aac_configs() + [xhe(), eld()] + xhe_layouts() + layout_variants() + channel_layouts() + gapless() + too_lavc() + metadata() + id32() + mp3_in_mp4() + opus_in_mp4() + opus_edit_list() + opus_too_lavf() + opus_version() + route_fixtures() + quicktime() + chapters() + fragmented() + mp4_pack_gaps() + structure() + mp3_gap() + corrupt() + trailing_tags() + loudness() + edition_2026() + data_references() + unknown_versions() + track_labels() + compressed_movie() + review_cases()
    for name, data, manifest in fixtures:
        write_fixture(MP4, name, data, manifest)
    for name, data, manifest in adts_fixtures():
        write_fixture(ADTS, name, data, manifest)
        if name == "crc-blocks-audible.aac":
            (ADTS / "crc-blocks-audible.provenance.json").write_text(json.dumps(audible_provenance(data), indent=1) + "\n", encoding="utf-8")
    for directory, name, data, manifest in aac_block_fixtures.fixtures():
        write_fixture({"adts": ADTS, "mp4": MP4, "latm": LATM}[directory], name, data, manifest)
    print(f"{len(fixtures)} MP4 fixtures in {MP4}, the ADTS ones in {ADTS}")


if __name__ == "__main__":
    sys.exit(main())
