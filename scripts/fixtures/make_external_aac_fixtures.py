#!/usr/bin/env python3
"""Writes MP4 and raw AAC fixtures with real encoders and muxers into tests/fixtures/aac: ffmpeg 6.1 with its
own AAC encoder (M4A, ADTS with the fast coder, without its stereo, noise and TNS tools, AAC Main with
prediction and AAC LTP, fragmented MP4, and MP3 in MP4 with libmp3lame), fdkaac 1.0.0 with libfdk-aac 4.0.1
built from source (fdk_tool.py; LC, VBR, HE-AAC and HE-AAC v2 with both explicit signaling modes and implicit
signaling, in MP4 and ADTS, and ADTS with CRCs), FAAC 1.30 to 2.2 (faac_tool.py), exhale 1.2.2 for Extended HE-AAC (exhale_tool.py) and GPAC's MP4Box 2.2 as a muxer. Each
encodes 1.5 seconds of a 440/660 Hz tone, or for the ffmpeg encoder's tool settings ({mix}), of pink noise with a
tone, on which the encoder uses its stereo and noise tools (the pink noise and WMA signals have their own descriptions; the Extended HE-AAC
silent-lead files encode the 3 s signal of write_silent_lead).

Each <name>.expected.json manifest records the command and the encoder's version, and what the analyzer
must report, mostly from independent tools at the time of encoding:

- "boxes": the boxes MP4Box -diso lists, as path and size (the offset is null: MP4Box gives none).
- "units": the packets ffprobe lists with edit lists ignored (offset and size), or for Extended HE-AAC, which ffmpeg
  6.1 cannot read, the sample sizes MP4Box -dtsx lists (offset null).
- "streams": the codec, rate, channels, samples, encoder and writer (each with its confidence, where the analyzer names one) the settings give, with ffprobe's profile where
  ffmpeg names one, and "ffprobe_sample_rate" where ffmpeg finds SBR the configuration does not signal.
- "fields": the values MP4Box reads from the movie, track and media headers, the first edit, the audio sample
  entry and the decoder configuration (crosscheck_mp4_fixtures.mp4box_fields), and the fields the settings give.
- "findings" and "crosscheck" as in make_mp4_fixtures.py; "fdk_crc_errors" for protected ADTS,
  the access units fdk-aac's decoder rejects for their CRC.

    python3 scripts/fixtures/make_external_aac_fixtures.py --manifests-only [name ...]

rewrites the manifests from the committed files without the encoders.

    python3 scripts/fixtures/make_external_aac_fixtures.py --entries-only [name ...]

rewrites only what comes from the entries below and the files' lengths, without ffprobe and MP4Box: the description, command, format,
streams, findings, cross-check settings and the fields the entries give. CI runs it and fails on a difference. It does not check the
boxes, the units (nor the sample counts and faad's duration, which follow from their number), the fields MP4Box reads or fdk-aac's CRC
verdicts (fdk_crc_errors), which it keeps from the committed manifest, so a field removed from an entry stays there too. Running the script also checks the
hand-built ADTS CRC fixtures with fdk-aac's decoder, the one decoder at
hand that verifies ADTS CRCs, and fails where its verdicts differ from what their manifests imply.

Needs ffmpeg 6.1, faac 1.30, MP4Box (gpac 2.2), faad, git, cmake, make, autoconf, automake, libtool, meson, ninja
and a C and C++ compiler:

    apt-get install ffmpeg faac gpac faad cmake autoconf automake libtool meson ninja-build
"""

import json
import pathlib
import re
import shutil
import subprocess
import sys
import tempfile

import exhale_tool
import faac_tool
import fdk_tool
from crosscheck_mp4_fixtures import ffprobe_packets, mp4box_boxes, mp4box_fields, mp4box_sample_sizes, with_unlisted
import joint_stereo
from make_usac_fixtures import speech

ROOT = pathlib.Path(__file__).resolve().parents[2] / "tests" / "fixtures"
OUT = ROOT / "aac"
# Provenance: the tool versions (Ubuntu 24.04) that wrote the committed files this script produced. The cross-check jobs run Ubuntu 26.04 and
# assert its versions (tool_versions.py); the committed files and goldens stay as written, so these strings stay as they are.
FFMPEG_VERSION = "ffmpeg version 6.1.1-3ubuntu5"
FAAC_VERSION = "FAAC 1.30"
# The 2.0 and 2.1 front ends' tool atoms carry no commit, the 2.2 front end's tool atom: its version and, from `git describe`, the abbreviated commit (faac_tool.py).
FAAC_2_2 = "FAAC 2.2.0 (6acbe23)"
FAAC_2_0 = "FAAC 2.0.0"
# 3.0's tool atom names the release's tag (git describe) and then the rate or mode, the sample rate, the cutoff and the profile, and the settings that
# differ from the defaults; the tag is the version's source, so it does not change with the build (faac_tool.py).
FAAC_3_0 = "FAAC 3.0.0 (faac-3.0)"
FAAC_3_2 = "FAAC 3.2.0 (faac-3.2)"
# FAAC 3.2 writes no stss box, which makes every access unit a sync sample (ISO/IEC 14496-12 8.6.2), the dependent ones too.
FAAC_NO_STSS = ["aac.usac-sync-sample-dependent", "track without an stss box"]
FAAC_XHE = {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
                     "faad": "faad2 2.11 does not read USAC configurations."}}
LAVC = "FFmpeg (Lavc60.31.102)"
FDKAAC = "fdkaac 1.0.0 (libfdk-aac 4.0.1)"
ASC = "MP4/moov/trak/mdia/minf/stbl/stsd/mp4a/esds/ES_Descriptor/DecoderConfigDescriptor/DecoderSpecificInfo/AudioSpecificConfig"
WINDOW_SEQUENCE = ["aac.window-slopes-differ", "a window sequence whose left slope differs"]
MOOV_AFTER = ["mp4.moov-after-mdat", "not optimized for streaming"]
IMPLICIT_SBR = ["aac.implicit-sbr", "35 of 35 raw data blocks hold SBR data"]
IMPLICIT_PS = ["aac.implicit-sbr", "36 of 36 raw data blocks hold SBR data, and 36 carry the parametric stereo extension"]
IMPLICIT_PS_35 = ["aac.implicit-sbr", "35 of 35 raw data blocks hold SBR data, and 35 carry the parametric stereo extension"]
LAVF = "FFmpeg (Lavf60.16.100)"
APPLE = "Apple AudioToolbox"
APPLE_ENCODER = "Apple AAC encoder (AudioToolbox)"
FDK_ENCODER = "Fraunhofer FDK AAC encoder (fdk-aac)"
STREAM_TYPE = "MP4/moov/trak/mdia/minf/stbl/stsd/mp4a/esds/ES_Descriptor/DecoderConfigDescriptor/Stream Type"
GAPLESS = "MP4/moov/trak/Gapless/"
FAAD_ADTS_RATE = "faad -i prints twice the rate of any ADTS stream at 24 kHz or less, whatever its frames hold; the trace check reads the SBR data instead."
STATS = "ADTS/Statistics"


# The speakers of one and two channels: AAC's channel configurations 1 and 2 (ISO/IEC 14496-3 Table
# 1.23), parametric stereo's output, and MPEG audio's mono and stereo.
SPEAKERS = {1: ["front center"], 2: ["front left", "front right"], 6: ["front center", "front left", "front right", "back left", "back right", "LFE"],
            8: ["front center", "front left of center", "front right of center", "front left", "front right", "back left", "back right", "LFE"]}


# ffprobe's profile of a raw ADTS stream is the profile of the ADTS header, whatever SBR the frames hold: FFmpeg 8.0's parser sets it for every
# frame header, after the decoder named the stream HE-AAC or HE-AACv2 from the SBR data it found (6.1's
# parser left the profile alone). The ADTS rows below pin "LC" for the checking tool; the MP4 rows name the profile the decoder finds from the
# configuration or the frames.
def stream(codec, rate, channels, mode, frame, vbr, encoder, profile=None, writer=None, layout=None, **extra):
    entry = {"codec": codec, "sample_rate": rate, "channels": channels, "channel_mode": mode, "channel_layout": layout or SPEAKERS[channels], "frame": frame,
             "is_vbr": vbr}
    if encoder:
        entry["encoder"] = list(encoder)
    if writer:
        entry["writer"] = list(writer)
    if profile:
        entry["ffprobe_profile"] = profile
    entry.update(extra)
    return entry


WINDOWS_DURATION = ["mp4.duration-mismatch", ""]
SMALL_GOLDEN = {"golden_hides": ["frames", "side-info"]}
WRONG_RATE = ["aac.header-rate-not-core", "read to their end at 22050 Hz"]
# What reading the blocks at the stated rate breaks, besides.
WRONG_RATE_HE = [WRONG_RATE] + [[f"aac.{code}", ""] for code in ("codebook-reserved", "sbr-before-header", "section-overrun")]
WRONG_RATE_HEV2 = [WRONG_RATE] + [[f"aac.{code}", ""] for code in ("block-trailing-bytes", "codebook-reserved", "element-past-end", "elements-mismatch", "ics-reserved-bit", "max-sfb-too-large",
                                                                  "prediction-not-allowed", "sbr-before-header", "section-overrun")]
# FFmpeg's layout of channel configuration 7 without -strict 1: not the standard's pairs.
FFMPEG_7_1 = ["front left", "front right", "front center", "LFE", "back left", "back right", "side left", "side right"]
WINDOWS_BROKEN = {
    "faad": "The ADTS headers state the output rate, so faad2 reads the frames with the wrong tables.",
    "faad_trace": "The ADTS headers state the output rate, so faad2 reads the frames with the wrong tables.",
    "mediainfo": "MediaInfo reads the headers, which state the output rate.",
}

# name, extension, command (with {in}, {mono}, {out}, {fdkaac}, {exhale}), streams, fields, findings, crosscheck
FIXTURES = [
    ("fdkaac-lc-noise", ".m4a", ["{fdkaac}", "-S", "-p", "2", "-b", "64000", "-o", "{out}", "{pink_equal}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, (FDK_ENCODER, "Medium"), "LC", writer=(FDKAAC, "Low"))], {}, [MOOV_AFTER, WINDOW_SEQUENCE], {"faad": {"label": "LC AAC", "channels": 2, "rate": 44100}}),
    ("ffmpeg-lc", ".m4a", ["ffmpeg", "-v", "error", "-y", "-i", "{in}", "-c:a", "aac", "-b:a", "128k", "{out}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, (LAVC, "High"), "LC", writer=(LAVF, "Low"))],
     {ASC + "/Sync Extension": "SBR absent"}, [MOOV_AFTER], {"faad": {"label": "LC AAC", "channels": 2, "rate": 44100}}),
    ("ffmpeg-lc-vbr", ".m4a", ["ffmpeg", "-v", "error", "-y", "-i", "{in}", "-c:a", "aac", "-q:a", "1", "{out}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, (LAVC, "High"), "LC", writer=(LAVF, "Low"))], {}, [MOOV_AFTER], {"faad": {"label": "LC AAC", "channels": 2, "rate": 44100}}),
    ("ffmpeg-mono-faststart", ".m4a", ["ffmpeg", "-v", "error", "-y", "-i", "{mono}", "-ar", "48000", "-c:a", "aac", "-b:a", "64k", "-movflags", "+faststart", "{out}"],
     [stream("AAC LC", 48000, 1, "Mono", 1024, True, (LAVC, "High"), "LC", writer=(LAVF, "Low"))], {}, [], {"faad": {"label": "LC AAC", "channels": 2, "rate": 48000}}),
    ("ffmpeg-adts", ".aac", ["ffmpeg", "-v", "error", "-y", "-i", "{in}", "-c:a", "aac", "-b:a", "96k", "{out}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, (LAVC, "High"), "LC")], {"ADTS/Frame/Buffer Fullness": "0x7FF (variable bitrate)"}, [],
     {"faad": "adts"}),
    ("ffmpeg-fragmented", ".mp4", ["ffmpeg", "-v", "error", "-y", "-i", "{in}", "-c:a", "aac", "-b:a", "128k", "-movflags", "frag_keyframe+empty_moov+default_base_moof",
                                   "-frag_duration", "500000", "{out}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, (LAVC, "High"), "LC", writer=(LAVF, "Low"))], {}, [],
     {"skip": {"faad": "faad2's MP4 reader reads samples from the sample tables only, which a fragmented file leaves empty.",
               "faad_trace": "faad2's MP4 reader reads samples from the sample tables only, which a fragmented file leaves empty."}}),
    ("ffmpeg-mp3", ".mp4", ["ffmpeg", "-v", "error", "-y", "-i", "{in}", "-c:a", "libmp3lame", "-b:a", "128k", "{out}"],
     [stream("MPEG-1 Layer III", 44100, 2, "Joint stereo", 1152, False, ("LAME 3.100", "Low"), writer=(LAVF, "Low"))], {}, [MOOV_AFTER], {"skip": {"faad": "faad2 reads AAC only."}}),
    ("fdkaac-lc", ".m4a", ["{fdkaac}", "-S", "-p", "2", "-b", "128000", "-G", "2", "-o", "{out}", "{in}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, (FDK_ENCODER, "Medium"), "LC", writer=(FDKAAC, "Low"))], {"MP4/moov/trak/Gapless/Encoder Delay (Edit List)": "2048 samples"},
     [MOOV_AFTER, ["mp4.duration-mismatch", "tkhd box of track 1 gives a duration of 68608"], WINDOW_SEQUENCE],
     {"faad": {"label": "LC AAC", "channels": 2, "rate": 44100}}),
    ("fdkaac-lc-vbr", ".m4a", ["{fdkaac}", "-S", "-p", "2", "-m", "4", "-o", "{out}", "{in}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, (FDK_ENCODER, "Medium"), "LC", writer=(FDKAAC, "Low"))], {}, [MOOV_AFTER, WINDOW_SEQUENCE],
     {"faad": {"label": "LC AAC", "channels": 2, "rate": 44100}}),
    ("fdkaac-he", ".m4a", ["{fdkaac}", "-S", "-p", "5", "-b", "48000", "-o", "{out}", "{in}"],
     [stream("HE-AAC", 44100, 2, "Stereo", 2048, True, (FDK_ENCODER, "Medium"), "HE-AAC", writer=(FDKAAC, "Low"))], {ASC + "/Sync Extension": "SBR present"}, [MOOV_AFTER, WINDOW_SEQUENCE],
     {"faad": {"label": "HE AAC", "channels": 2, "rate": 44100}}),
    ("fdkaac-he-v2", ".m4a", ["{fdkaac}", "-S", "-p", "29", "-b", "32000", "-o", "{out}", "{in}"],
     [stream("HE-AAC v2", 44100, 2, "Parametric stereo", 2048, True, (FDK_ENCODER, "Medium"), "HE-AACv2", writer=(FDKAAC, "Low"))], {ASC + "/Sync Extension": "SBR and PS present"}, [MOOV_AFTER],
     {"faad": {"label": "HE AAC", "channels": 2, "rate": 44100}}),
    ("fdkaac-he-hierarchical", ".m4a", ["FDKAAC_SBR_SIGNALING=2", "{fdkaac}", "-S", "-p", "5", "-b", "48000", "-o", "{out}", "{in}"],
     [stream("HE-AAC", 44100, 2, "Stereo", 2048, True, (FDK_ENCODER, "Medium"), "HE-AAC", writer=(FDKAAC, "Low"))], {ASC + "/Audio Object Type": "5 (SBR)"}, [MOOV_AFTER, WINDOW_SEQUENCE],
     {"faad": {"label": "LC AAC", "channels": 2, "rate": 44100}}),
    ("fdkaac-he-v2-hierarchical", ".m4a", ["FDKAAC_SBR_SIGNALING=2", "{fdkaac}", "-S", "-p", "29", "-b", "32000", "-o", "{out}", "{in}"],
     [stream("HE-AAC v2", 44100, 2, "Parametric stereo", 2048, True, (FDK_ENCODER, "Medium"), "HE-AACv2", writer=(FDKAAC, "Low"))], {ASC + "/Audio Object Type": "29 (PS)"}, [MOOV_AFTER],
     {"faad": {"label": "LC AAC", "channels": 2, "rate": 44100}}),
    ("fdkaac-crc-mono", ".aac", ["{fdkaac}", "-S", "-p", "2", "-b", "64000", "-f", "2", "-C", "-o", "{out}", "{mono}"],
     [stream("AAC LC", 44100, 1, "Mono", 1024, False, (FDK_ENCODER, "Medium"), "LC")], {"ADTS/Frame[1]/CRC/Check": "verified", "ADTS/Frame[40]/CRC/Check": "verified"},
     [WINDOW_SEQUENCE], {"faad": "adts"}),
    ("fdkaac-he-adts", ".aac", ["{fdkaac}", "-S", "-p", "5", "-b", "48000", "-f", "2", "-o", "{out}", "{in}"],
     [stream("HE-AAC", 44100, 2, "Stereo", 2048, False, (FDK_ENCODER, "Medium"), "LC")], {STATS + "/SBR": "35 access units (100.0%)"},
     [IMPLICIT_SBR, WINDOW_SEQUENCE], {"skip": {"faad": FAAD_ADTS_RATE}}),
    ("fdkaac-he-v2-adts", ".aac", ["{fdkaac}", "-S", "-p", "29", "-b", "32000", "-f", "2", "-o", "{out}", "{in}"],
     [stream("HE-AAC v2", 44100, 2, "Parametric stereo", 2048, False, (FDK_ENCODER, "Medium"), "LC")], {STATS + "/SBR/Parametric Stereo": "36 access units (100.0%)"},
     [IMPLICIT_PS], {"skip": {"faad": FAAD_ADTS_RATE}}),
    ("fdkaac-he-implicit", ".m4a", ["FDKAAC_SBR_SIGNALING=0", "{fdkaac}", "-S", "-p", "5", "-b", "48000", "-o", "{out}", "{in}"],
     [stream("HE-AAC", 44100, 2, "Stereo", 2048, True, (FDK_ENCODER, "Medium"), "HE-AAC", writer=(FDKAAC, "Low"))], {ASC + "/Audio Object Type": "2 (AAC LC)"}, [MOOV_AFTER, IMPLICIT_SBR, WINDOW_SEQUENCE],
     {"faad": {"label": "LC AAC", "channels": 2, "rate": 44100}}),
    ("fdkaac-he-v2-implicit", ".m4a", ["FDKAAC_SBR_SIGNALING=0", "{fdkaac}", "-S", "-p", "29", "-b", "32000", "-o", "{out}", "{in}"],
     [stream("HE-AAC v2", 44100, 2, "Parametric stereo", 2048, True, (FDK_ENCODER, "Medium"), "HE-AACv2", writer=(FDKAAC, "Low"))], {ASC + "/Audio Object Type": "2 (AAC LC)"},
     [MOOV_AFTER, IMPLICIT_PS], {"faad": {"label": "LC AAC", "channels": 2, "rate": 44100}}),
    ("faac", ".m4a", ["faac", "-o", "{out}", "{in}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, ("FAAC 1.30", "High"), "LC", writer=("FAAC 1.30", "Low"))], {}, [MOOV_AFTER, ["mp4.duration-mismatch", "mdhd box of track 1"]],
     {"faad": {"label": "LC AAC", "channels": 2, "rate": 44100}}),
    ("faac-adts", ".aac", ["faac", "-o", "{out}", "{in}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, ("FAAC 1.30", "High"), "LC")], {}, [], {"faad": "adts"}),
    ("faac-1.31.1", ".m4a", ["{faac 1.31.1}", "-o", "{out}", "{in}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, ("FAAC 1.31.1", "High"), "LC", writer=("FAAC 1.31.1", "Low"))], {}, [MOOV_AFTER, ["mp4.duration-mismatch", "mdhd box of track 1"]],
     {"faad": {"label": "LC AAC", "channels": 2, "rate": 44100}}),
    ("faac-1.31.1-adts", ".aac", ["{faac 1.31.1}", "-o", "{out}", "{in}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, ("FAAC 1.31.1", "High"), "LC")], {}, [], {"faad": "adts"}),
    ("faac-1.40", ".m4a", ["{faac 1.40}", "-o", "{out}", "{in}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, ("FAAC 1.40.0", "High"), "LC", writer=("FAAC 1.40.0", "Low"))], {}, [MOOV_AFTER, ["mp4.duration-mismatch", "mdhd box of track 1"]],
     {"faad": {"label": "LC AAC", "channels": 2, "rate": 44100}}),
    # Step 8 (inter-channel coherence): FAAC 1.40.0 states an intensity stereo bound in all its frames; its decodes of the two pink-noise sources are measured beside it (docs/design/spectral-analysis.md, "As built: step 8").
    ("faac-1.40-pink-equal-adts", ".aac", ["{faac 1.40}", "-b", "64", "-o", "{out}", "{pink_equal}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, ("FAAC 1.40.0", "High"), "LC")], {}, [], {"faad": "adts"}),
    ("faac-1.40-pink-side-12-db-adts", ".aac", ["{faac 1.40}", "-b", "64", "-o", "{out}", "{pink_side}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, ("FAAC 1.40.0", "High"), "LC")], {}, [], {"faad": "adts"}),
    ("faac-1.40-adts", ".aac", ["{faac 1.40}", "-o", "{out}", "{in}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, ("FAAC 1.40.0", "High"), "LC")], {}, [], {"faad": "adts"}),
    ("faac-1.50", ".m4a", ["{faac 1.50}", "-o", "{out}", "{in}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, ("FAAC 1.50.0", "High"), "LC", writer=("FAAC 1.50.0", "Low"))], {}, [MOOV_AFTER, ["mp4.duration-mismatch", "mdhd box of track 1"]],
     {"faad": {"label": "LC AAC", "channels": 2, "rate": 44100}}),
    ("faac-1.50-adts", ".aac", ["{faac 1.50}", "-o", "{out}", "{in}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, ("FAAC 1.50.0", "High"), "LC")], {}, [], {"faad": "adts"}),
    ("faac-2.2", ".m4a", ["{faac 2.2}", "-o", "{out}", "{in}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, None, "LC", writer=(FAAC_2_2, "Low"))], {}, [MOOV_AFTER, ["mp4.duration-mismatch", "tkhd box of track 1"]],
     {"faad": {"label": "LC AAC", "channels": 2, "rate": 44100}}),
    ("faac-2.2-adts", ".aac", ["{faac 2.2}", "-o", "{out}", "{in}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, None, "LC")], {}, [], {"faad": "adts"}),
    ("faac-2.2-tags", ".m4a", ["{faac 2.2}", "--title", "Two tones", "--artist", "encspect", "--album", "Fixtures", "--year", "2026", "-o", "{out}", "{in}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, None, "LC", writer=(FAAC_2_2, "Low"))], {}, [MOOV_AFTER, ["mp4.duration-mismatch", "tkhd box of track 1"]],
     {"faad": {"label": "LC AAC", "channels": 2, "rate": 44100}}),
    ("faac-2.2-he", ".m4a", ["{faac 2.2}", "--object-type", "he-aac-v1", "-b", "48", "-o", "{out}", "{in}"],
     [stream("HE-AAC", 44100, 2, "Stereo", 2048, True, (FAAC_2_2, "Medium"), "HE-AAC", writer=(FAAC_2_2, "Low"))], {ASC + "/Sync Extension": "SBR present"},
     [MOOV_AFTER, ["mp4.duration-mismatch", "tkhd box of track 1"]], {"faad": {"label": "HE AAC", "channels": 2, "rate": 44100}}),
    ("faac-2.2-he-adts", ".aac", ["{faac 2.2}", "--object-type", "he-aac-v1", "-b", "48", "-o", "{out}", "{in}"],
     [stream("HE-AAC", 44100, 2, "Stereo", 2048, True, ("FAAC", "Medium"), "LC")], {STATS + "/SBR": "35 access units (100.0%)"},
     [IMPLICIT_SBR], {"skip": {"faad": FAAD_ADTS_RATE}}),
    ("faac-2.2-he-24k", ".m4a", ["{faac 2.2}", "--object-type", "he-aac-v1", "-b", "24", "-o", "{out}", "{in}"],
     [stream("HE-AAC", 44100, 2, "Stereo", 2048, True, (FAAC_2_2, "Medium"), "HE-AAC", writer=(FAAC_2_2, "Low"))], {ASC + "/Sync Extension": "SBR present"},
     [MOOV_AFTER, ["mp4.duration-mismatch", "tkhd box of track 1"]], {"faad": {"label": "HE AAC", "channels": 2, "rate": 44100}}),
    ("faac-2.2-he-24k-adts", ".aac", ["{faac 2.2}", "--object-type", "he-aac-v1", "-b", "24", "-o", "{out}", "{in}"],
     [stream("HE-AAC", 44100, 2, "Stereo", 2048, True, ("FAAC", "Medium"), "LC")], {STATS + "/SBR": "35 access units (100.0%)"},
     [IMPLICIT_SBR], {"skip": {"faad": FAAD_ADTS_RATE}}),
    ("faac-2.2-he-mono", ".m4a", ["{faac 2.2}", "--object-type", "he-aac-v1", "-b", "32", "-o", "{out}", "{mono48}"],
     [stream("HE-AAC", 48000, 1, "Mono", 2048, True, (FAAC_2_2, "Medium"), "HE-AAC", writer=(FAAC_2_2, "Low"))], {ASC + "/Sync Extension": "SBR present"},
     [MOOV_AFTER, ["mp4.duration-mismatch", "tkhd box of track 1"]], {"faad": {"label": "HE AAC", "channels": 2, "rate": 48000}}),
    ("faac-2.2-he-mono-adts", ".aac", ["{faac 2.2}", "--object-type", "he-aac-v1", "-b", "32", "-o", "{out}", "{mono48}"],
     [stream("HE-AAC", 48000, 1, "Mono", 2048, True, ("FAAC", "Medium"), "LC", ffprobe_channels=2)], {STATS + "/SBR": "38 access units (100.0%)"},
     [["aac.implicit-sbr", "38 of 38 raw data blocks hold SBR data"]], {"skip": {"faad": FAAD_ADTS_RATE}}),
    # 2.0 and 2.1 count their SBR headers like 2.2 but send them again in their last access units, which are flush frames (FaacSbr).
    ("faac-2.1-he-24k-adts", ".aac", ["{faac 2.1}", "--object-type", "he-aac-v1", "-b", "24", "-o", "{out}", "{in}"],
     [stream("HE-AAC", 44100, 2, "Stereo", 2048, True, ("FAAC", "Medium"), "LC")], {STATS + "/SBR": "34 access units (100.0%)",
      STATS + "/SBR/SBR Headers": "5 headers"},
     [["aac.implicit-sbr", "34 of 34 raw data blocks hold SBR data"], ["aac.noise-substitution-in-one-channel", "in only one channel"]], {"skip": {"faad": FAAD_ADTS_RATE}}),
    ("faac-2.0-he-24k", ".m4a", ["{faac 2.0}", "--object-type", "he-aac-v1", "-b", "24", "-o", "{out}", "{in}"],
     [stream("HE-AAC", 44100, 2, "Stereo", 2048, True, (FAAC_2_0, "Medium"), "HE-AAC", writer=(FAAC_2_0, "Low"))], {ASC + "/Sync Extension": "SBR present"},
     [MOOV_AFTER, ["mp4.duration-mismatch", "mdhd box of track 1"], ["aac.noise-substitution-in-one-channel", "in only one channel"]], {"faad": {"label": "HE AAC", "channels": 2, "rate": 44100}}),
    # 2.2 writes the SBR data of each channel element after it, so a 5.1 stream is named; 2.0 and 2.1 write one payload after the whole
    # frame, typed as a channel pair element, which a 5.1 stream does not have (aac.sbr-without-channel-element), and so do not.
    ("faac-2.2-he-51-adts", ".aac", ["{faac 2.2}", "--object-type", "he-aac-v1", "-b", "16", "-o", "{out}", "{six}"],
     [stream("HE-AAC", 44100, 6, "5.1", 2048, True, ("FAAC", "Medium"), "LC")], {STATS + "/SBR": "35 access units (100.0%)"},
     [["aac.implicit-sbr", "35 of 35 raw data blocks hold SBR data"], ["aac.lfe-restrictions", "35 raw data blocks hold an LFE channel stream"]], {"skip": {"faad": FAAD_ADTS_RATE}}),
    ("faac-2.1-he-51-adts", ".aac", ["{faac 2.1}", "--object-type", "he-aac-v1", "-b", "16", "-o", "{out}", "{six}"],
     [stream("HE-AAC", 44100, 6, "5.1", 2048, True, None, "LC")], {STATS + "/SBR": "34 access units (100.0%)"},
     [["aac.implicit-sbr", "34 of 34 raw data blocks hold SBR data"], ["aac.lfe-restrictions", "34 raw data blocks hold an LFE channel stream"], ["aac.sbr-without-channel-element", "SBR data"], ["aac.noise-substitution-in-one-channel", "in only one channel"]], {"skip": {"faad": FAAD_ADTS_RATE, "faad_trace": "faad2 does not read the stream: its SBR payload follows no channel element (aac.sbr-without-channel-element), and its trace holds one raw data block."}}),
    # FAAC 3.0 (faac_tool.py): KBD long windows, rate or mode, gapless data and the encoder tag in every M4A; its HE-AAC v2 encoder only in the "3.0-ps" build.
    ("faac-3.0", ".m4a", ["{faac 3.0}", "-o", "{out}", "{in}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, None, "LC", writer=(FAAC_3_0 + ", ABR 128kbps, 44100Hz, cutoff 19293Hz, LC", "Low"))],
     {GAPLESS + "Encoder Delay (iTunSMPB)": "1024 samples", GAPLESS + "Samples (iTunSMPB)": "66150 samples", GAPLESS + "Encoder Padding (iTunSMPB)": "410 samples"},
     [MOOV_AFTER, ["mp4.duration-mismatch", "tkhd box of track 1"]], {"faad": {"label": "LC AAC", "channels": 2, "rate": 44100}}),
    ("faac-3.0-adts", ".aac", ["{faac 3.0}", "-o", "{out}", "{in}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, None, "LC")], {}, [], {"faad": "adts"}),
    ("faac-3.0-vbr", ".m4a", ["{faac 3.0}", "-q", "100", "-o", "{out}", "{in}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, None, "LC", writer=(FAAC_3_0 + ", VBR quality 100, 44100Hz, cutoff 19293Hz, LC", "Low"))], {},
     [MOOV_AFTER, ["mp4.duration-mismatch", "tkhd box of track 1"]], {"faad": {"label": "LC AAC", "channels": 2, "rate": 44100}}),
    ("faac-3.0-vbr-adts", ".aac", ["{faac 3.0}", "-q", "100", "-o", "{out}", "{in}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, None, "LC")], {}, [], {"faad": "adts"}),
    ("faac-3.0-cbr", ".m4a", ["{faac 3.0}", "-b", "128", "--cbr", "-o", "{out}", "{in}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, None, "LC", writer=(FAAC_3_0 + ", CBR 128kbps, 44100Hz, cutoff 19293Hz, LC", "Low"))], {},
     [MOOV_AFTER, ["mp4.duration-mismatch", "tkhd box of track 1"]], {"faad": {"label": "LC AAC", "channels": 2, "rate": 44100}}),
    ("faac-3.0-cbr-adts", ".aac", ["{faac 3.0}", "-b", "128", "--cbr", "-o", "{out}", "{in}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, False, None, "LC")], {}, [], {"faad": "adts"}),
    ("faac-3.0-mix-adts", ".aac", ["{faac 3.0}", "--profile", "lc", "-b", "96", "-o", "{out}", "{mix}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, None, "LC")], {}, [], {"faad": "adts"}),
    ("faac-3.0-mix-left-right-adts", ".aac", ["{faac 3.0}", "--profile", "lc", "-b", "96", "--stereo-mode", "lr", "-o", "{out}", "{mix}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, None, "LC")], {}, [], {"faad": "adts"}),
    ("faac-3.0-mix-intensity-adts", ".aac", ["{faac 3.0}", "--profile", "lc", "-b", "96", "--stereo-mode", "is", "-o", "{out}", "{mix}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, None, "LC")], {}, [], {"faad": "adts"}),
    ("faac-3.0-drc", ".m4a", ["{faac 3.0}", "--drc", "music", "-o", "{out}", "{mix}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, None, "LC", writer=(FAAC_3_0 + ", ABR 128kbps, 44100Hz, cutoff 19293Hz, LC, drc music (ref -23.00 LUFS)", "Low"))], {},
     [MOOV_AFTER, ["mp4.duration-mismatch", "tkhd box of track 1"]], {"faad": {"label": "LC AAC", "channels": 2, "rate": 44100}}),
    ("faac-3.0-drc-adts", ".aac", ["{faac 3.0}", "--drc", "film", "--drc-ref-level", "-18", "-o", "{out}", "{mix}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, None, "LC")], {}, [], {"faad": "adts"}),
    ("faac-3.0-he", ".m4a", ["{faac 3.0}", "--profile", "he-v1", "-b", "48", "-o", "{out}", "{in}"],
     [stream("HE-AAC", 44100, 2, "Stereo", 2048, True, None, "HE-AAC", writer=(FAAC_3_0 + ", ABR 48kbps, 44100Hz, cutoff 8268Hz, HE v1", "Low"))], {ASC + "/Sync Extension": "SBR present"},
     [MOOV_AFTER, ["mp4.duration-mismatch", "tkhd box of track 1"]], {"faad": {"label": "HE AAC", "channels": 2, "rate": 44100}}),
    ("faac-3.0-he-adts", ".aac", ["{faac 3.0}", "--profile", "he-v1", "-b", "48", "-o", "{out}", "{in}"],
     [stream("HE-AAC", 44100, 2, "Stereo", 2048, True, None, "LC")], {STATS + "/SBR": "35 access units (100.0%)"},
     [IMPLICIT_SBR], {"skip": {"faad": FAAD_ADTS_RATE}}),
    ("faac-3.0-he-v2", ".m4a", ["{faac 3.0-ps}", "--profile", "he-v2", "-b", "24", "-o", "{out}", "{in}"],
     [stream("HE-AAC v2", 44100, 2, "Parametric stereo", 2048, True, None, "HE-AACv2", writer=(FAAC_3_0 + ", ABR 24kbps, 44100Hz, cutoff 11025Hz, HE v2", "Low"))], {ASC + "/Sync Extension": "SBR and PS present"},
     [MOOV_AFTER, ["mp4.duration-mismatch", "tkhd box of track 1"]], {"faad": {"label": "HE AAC", "channels": 2, "rate": 44100}}),
    ("faac-3.0-he-v2-adts", ".aac", ["{faac 3.0-ps}", "--profile", "he-v2", "-b", "24", "-o", "{out}", "{in}"],
     [stream("HE-AAC v2", 44100, 2, "Parametric stereo", 2048, True, None, "LC")], {STATS + "/SBR/Parametric Stereo": "35 access units (100.0%)"},
     [IMPLICIT_PS_35], {"skip": {"faad": FAAD_ADTS_RATE}}),
    ("faac-3.0-51-adts", ".aac", ["{faac 3.0}", "--profile", "lc", "-b", "384", "-o", "{out}", "{six}"],
     [stream("AAC LC", 44100, 6, "5.1", 1024, True, None, "LC")], {}, [], {"faad": "adts"}),
    ("faac-3.0-settings", ".m4a", ["{faac 3.0}", "-q", "200", "-c", "16000", "--no-tns", "--no-pns", "--stereo-mode", "lr", "-o", "{out}", "{in}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, None, "LC", writer=(FAAC_3_0 + ", VBR quality 200, 44100Hz, cutoff 16537Hz, LC, stereo L/R, no TNS, no PNS", "Low"))], {},
     [MOOV_AFTER, ["mp4.duration-mismatch", "tkhd box of track 1"]], {"faad": {"label": "LC AAC", "channels": 2, "rate": 44100}}),
    ("faac-3.0-no-encoder-info", ".m4a", ["{faac 3.0}", "--no-encoder-info", "-o", "{out}", "{in}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, None, "LC")], {},
     [MOOV_AFTER, ["mp4.duration-mismatch", "tkhd box of track 1"]], {"faad": {"label": "LC AAC", "channels": 2, "rate": 44100}}),
    ("faac-3.0-chapters", ".m4a", ["{faac 3.0}", "-o", "{out}", "{in}", "&&", "{faam 3.0}", "chapter", "import", "--chapters", "{chapters}", "{out}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, None, "LC", writer=(FAAC_3_0 + ", ABR 128kbps, 44100Hz, cutoff 19293Hz, LC", "Low"))], {},
     [MOOV_AFTER, ["mp4.duration-mismatch", "tkhd box of track 1"]], {"faad": {"label": "LC AAC", "channels": 2, "rate": 44100}}),
    # FAAC 3.2's Extended HE-AAC encoder (-Dencoder-usac=true). A core rate of 8 kHz takes the scale factor band offsets of the 8,000 Hz row (ISO/IEC 14496-3 Table 4.87);
    # mono at 16 kHz and 24 kbit/s is its speech mode (the linear prediction domain core); --drc adds MPEG-D DRC.
    # FAAC 3.2's layouts that its program config element states: a side pair beside a back center (6.0) and two back pairs (7.1).
    ("faac-3.2-6.0-adts", ".aac", ["{faac 3.2}", "--profile", "lc", "-b", "384", "--channels", "6.0", "-o", "{out}", "{six}"],
     [stream("AAC LC", 44100, 6, "6.0", 1024, True, None, "LC", layout=["front center", "front left", "front right", "side left", "side right", "back center"],
             ffprobe_channel_layout=None)], {}, [], {"faad": "adts"}),
    ("faac-3.2-7.1-adts", ".aac", ["{faac 3.2}", "--profile", "lc", "-b", "384", "--channels", "7.1", "-o", "{out}", "{eight}"],
     [stream("AAC LC", 44100, 8, "7.1", 1024, True, None, "LC", layout=["front center", "front left", "front right", "side left", "side right", "back left", "back right", "LFE"])], {}, [], {"faad": "adts"}),
    ("faac-3.2-xhe-8khz", ".m4a", ["{faac 3.2-usac}", "--profile", "xhe-aac", "-b", "32", "--rate", "8000", "-o", "{out}", "{mix}"],
     [stream("Extended HE-AAC (USAC)", 8000, 2, "Joint stereo", 1024, True, None, writer=(FAAC_3_2 + ", ABR 32kbps, 44100Hz->8000Hz, cutoff 4000Hz, xHE", "Low"))], {ASC + "/Audio Object Type": "42 (USAC)"},
     [MOOV_AFTER, ["mp4.duration-mismatch", "tkhd box of track 1"], FAAC_NO_STSS], FAAC_XHE),
    ("faac-3.2-xhe-speech", ".m4a", ["{faac 3.2-usac}", "--profile", "xhe-aac", "-b", "24", "-o", "{out}", "{speech}"],
     [stream("Extended HE-AAC (USAC)", 16000, 1, "Mono", 1024, True, None, writer=(FAAC_3_2 + ", ABR 24kbps, 16000Hz, cutoff 8000Hz, xHE", "Low"))], {ASC + "/Audio Object Type": "42 (USAC)"},
     [MOOV_AFTER, ["mp4.duration-mismatch", "tkhd box of track 1"], FAAC_NO_STSS], FAAC_XHE),
    ("faac-3.2-xhe-drc", ".m4a", ["{faac 3.2-usac}", "--profile", "xhe-aac", "-b", "32", "--drc", "music", "-o", "{out}", "{mix}"],
     [stream("Extended HE-AAC (USAC)", 44100, 2, "Joint stereo", 2048, True, None, writer=(FAAC_3_2 + ", ABR 32kbps, 44100Hz, cutoff 7019Hz, xHE, drc music (ref -17.98 LUFS)", "Low"))], {ASC + "/Audio Object Type": "42 (USAC)"},
     [MOOV_AFTER, ["mp4.duration-mismatch", "tkhd box of track 1"], FAAC_NO_STSS], FAAC_XHE),
    ("ffmpeg-fast", ".aac", ["ffmpeg", "-v", "error", "-y", "-i", "{mix}", "-c:a", "aac", "-b:a", "64k", "-aac_coder", "fast", "{out}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, (LAVC, "High"), "LC")], {}, [], {"faad": "adts"}),
    ("ffmpeg-no-tools", ".aac", ["ffmpeg", "-v", "error", "-y", "-i", "{mix}", "-c:a", "aac", "-b:a", "64k", "-aac_tns", "0", "-aac_pns", "0", "-aac_is", "0",
                                 "-aac_ms", "0", "{out}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, (LAVC, "High"), "LC")],
     {STATS + "/Channel Pairs/Mid/Side Masks/None (0)": "66 elements (100.0%)", STATS + "/Channel Pairs/Intensity Stereo": "0 elements (0.0%)",
      STATS + "/Noise Substitution": "0 channel streams (0.0%)", STATS + "/TNS": "0 channel streams (0.0%)"}, [], {"faad": "adts"}),
    ("ffmpeg-main", ".aac", ["ffmpeg", "-v", "error", "-y", "-i", "{mix}", "-c:a", "aac", "-b:a", "64k", "-profile:a", "aac_main", "-aac_pred", "1", "{out}"],
     [stream("AAC Main", 44100, 2, "Stereo", 1024, True, (LAVC, "High"), "Main")], {}, [], {"faad": "adts"}),
    # AAC Main without noise substitution, so that the samples can be compared with other decoders' (their noise differs), in ADTS and, in mono, in M4A.
    ("ffmpeg-main-no-noise", ".aac", ["ffmpeg", "-v", "error", "-y", "-i", "{mix}", "-c:a", "aac", "-b:a", "96k", "-profile:a", "aac_main", "-aac_pred", "1", "-aac_pns", "0", "{out}"],
     [stream("AAC Main", 44100, 2, "Stereo", 1024, True, (LAVC, "High"), "Main")], {}, [], {"faad": "adts"}),
    ("ffmpeg-main-mono", ".m4a", ["ffmpeg", "-v", "error", "-y", "-i", "{mono}", "-c:a", "aac", "-b:a", "64k", "-profile:a", "aac_main", "-aac_pred", "1", "-aac_pns", "0", "{out}"],
     [stream("AAC Main", 44100, 1, "Mono", 1024, True, (LAVC, "High"), "Main", writer=(LAVF, "Low"))], {}, [MOOV_AFTER], {"skip": {"faad": "the label faad2 gives a Main stream in an M4A file was not read (faad2 was not at hand when the fixture was added)."}}),
    ("ffmpeg-ltp", ".aac", ["ffmpeg", "-v", "error", "-y", "-i", "{mix}", "-c:a", "aac", "-b:a", "64k", "-profile:a", "aac_ltp", "-aac_ltp", "1", "-strict", "-2",
                            "{out}"],
     [stream("AAC LTP", 44100, 2, "Stereo", 1024, True, (LAVC, "High"), "LTP")], {}, [], {"faad": "adts"}),
    ("exhale", ".m4a", ["{exhale}", "3", "{in}", "{out}"],
     [stream("Extended HE-AAC (USAC)", 44100, 2, "Stereo", 1024, True, ("exhale 1.2.2", "Medium"), writer=("exhale 1.2.2", "Low"))], {ASC + "/Audio Object Type": "42 (USAC)"},
     [],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("exhale-sbr", ".m4a", ["{exhale}", "b", "{in}", "{out}"],
     [stream("Extended HE-AAC (USAC)", 44100, 2, "Stereo", 2048, True, ("exhale 1.2.2", "Medium"), writer=("exhale 1.2.2", "Low"))], {ASC + "/Audio Object Type": "42 (USAC)"},
     [],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("exhale-silent-lead", ".m4a", ["{exhale}", "2", "{silent_lead}", "{out}"],
     [stream("Extended HE-AAC (USAC)", 44100, 2, "Stereo", 1024, True, ("exhale 1.2.2", "Medium"), writer=("exhale 1.2.2", "Low"))], {ASC + "/Audio Object Type": "42 (USAC)"},
     [],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("exhale-sbr-silent-lead", ".m4a", ["{exhale}", "a", "{silent_lead}", "{out}"],
     [stream("Extended HE-AAC (USAC)", 44100, 2, "Stereo", 2048, True, ("exhale 1.2.2", "Medium"), writer=("exhale 1.2.2", "Low"))], {ASC + "/Audio Object Type": "42 (USAC)"},
     [],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("xaac-fd-1024", ".m4a", ["xaacenc", "-aot:42", "-usac:1", "-ccfl_idx:1", "-esbr:0", "-br:64000", "-nf:1", "-tns:1", "-cmpx_pred:1"],
     [stream("Extended HE-AAC (USAC)", 48000, 2, "Stereo", 1024, True, None)], {ASC + "/Audio Object Type": "42 (USAC)"}, [],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("xaac-drc-stereo", ".m4a", ["xaacenc", "-aot:42", "-usac:1", "-ccfl_idx:1", "-esbr:0", "-br:64000", "-nf:1", "-tns:1", "-drc:1"],
     [stream("Extended HE-AAC (USAC)", 48000, 2, "Stereo", 1024, True, None)], {ASC + "/Audio Object Type": "42 (USAC)"}, [],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("xaac-drc-mono", ".m4a", ["xaacenc", "-aot:42", "-usac:1", "-ccfl_idx:1", "-esbr:0", "-br:64000", "-nf:1", "-tns:1", "-drc:1"],
     [stream("Extended HE-AAC (USAC)", 48000, 1, "Mono", 1024, True, None)], {ASC + "/Audio Object Type": "42 (USAC)"}, [],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("xaac-drc-sets", ".m4a", ["xaacenc", "-aot:42", "-usac:1", "-ccfl_idx:1", "-esbr:0", "-br:64000", "-nf:1", "-tns:1", "-drc:1"],
     [stream("Extended HE-AAC (USAC)", 48000, 2, "Stereo", 1024, True, None)], {ASC + "/Audio Object Type": "42 (USAC)"}, [],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("xaac-fd-768", ".m4a", ["xaacenc", "-aot:42", "-usac:1", "-ccfl_idx:0", "-esbr:0", "-br:64000", "-nf:1", "-tns:1"],
     [stream("Extended HE-AAC (USAC)", 48000, 2, "Stereo", 768, True, None)], {ASC + "/Audio Object Type": "42 (USAC)"}, [],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("xaac-fd-mono", ".m4a", ["xaacenc", "-aot:42", "-usac:1", "-ccfl_idx:1", "-esbr:0", "-br:32000", "-nf:1", "-tns:1"],
     [stream("Extended HE-AAC (USAC)", 48000, 1, "Mono", 1024, True, None)], {ASC + "/Audio Object Type": "42 (USAC)"}, [],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("xaac-esbr-2-1", ".m4a", ["xaacenc", "-aot:42", "-usac:1", "-ccfl_idx:3", "-br:48000", "-nf:1", "-pvc_enc:1", "-harmonic_sbr:1", "-inter_tes_enc:1"],
     [stream("Extended HE-AAC (USAC)", 48000, 2, "Stereo", 2048, True, None)], {ASC + "/Audio Object Type": "42 (USAC)"}, [],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("xaac-esbr-copy-up", ".m4a", ["xaacenc", "-aot:42", "-usac:1", "-ccfl_idx:3", "-br:48000", "-nf:1", "-inter_tes_enc:1"],
     [stream("Extended HE-AAC (USAC)", 48000, 2, "Stereo", 2048, True, None)], {ASC + "/Audio Object Type": "42 (USAC)"}, [],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("xaac-esbr-copy-up-mono", ".m4a", ["xaacenc", "-aot:42", "-usac:1", "-ccfl_idx:3", "-br:32000", "-nf:1", "-inter_tes_enc:1"],
     [stream("Extended HE-AAC (USAC)", 48000, 1, "Mono", 2048, True, None)], {ASC + "/Audio Object Type": "42 (USAC)"}, [],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("xaac-esbr-pvc-mono", ".m4a", ["xaacenc", "-aot:42", "-usac:1", "-ccfl_idx:3", "-br:32000", "-nf:1", "-pvc_enc:1", "-harmonic_sbr:1", "-inter_tes_enc:1"],
     [stream("Extended HE-AAC (USAC)", 48000, 1, "Mono", 2048, True, None)], {ASC + "/Audio Object Type": "42 (USAC)"}, [],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("xaac-esbr-pvc-mode3", ".m4a", ["make_usac_fixtures.py", "--derive", "xaac-esbr-pvc-mono"],
     [stream("Extended HE-AAC (USAC)", 48000, 1, "Mono", 2048, True, None)], {ASC + "/Audio Object Type": "42 (USAC)"}, [["aac.unit-trailing-bytes", "access units hold bytes after the last element of their unit"]],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("xaac-lpd-cut-preroll", ".m4a", ["make_usac_fixtures.py", "--derive", "xaac-lpd-random-access"],
     [stream("Extended HE-AAC (USAC)", 48000, 1, "Mono", 2048, True, None)], {ASC + "/Audio Object Type": "42 (USAC)"}, [],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("xaac-esbr-tools", ".m4a", ["make_usac_fixtures.py", "--derive", "xaac-esbr-copy-up"],
     [stream("Extended HE-AAC (USAC)", 48000, 2, "Stereo", 2048, True, None)], {ASC + "/Audio Object Type": "42 (USAC)"}, [["aac.unit-trailing-bytes", "access units hold bytes after the last element of their unit"]],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("xaac-esbr-tools-mono", ".m4a", ["make_usac_fixtures.py", "--derive", "xaac-esbr-copy-up-mono"],
     [stream("Extended HE-AAC (USAC)", 48000, 1, "Mono", 2048, True, None)], {ASC + "/Audio Object Type": "42 (USAC)"}, [["aac.unit-trailing-bytes", "access units hold bytes after the last element of their unit"]],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("xaac-esbr-8-3", ".m4a", ["xaacenc", "-aot:42", "-usac:1", "-ccfl_idx:2", "-br:48000", "-nf:1", "-harmonic_sbr:1"],
     [stream("Extended HE-AAC (USAC)", 48000, 2, "Stereo", 2048, True, None)], {ASC + "/Audio Object Type": "42 (USAC)"}, [],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("xaac-esbr-4-1", ".m4a", ["xaacenc", "-aot:42", "-usac:1", "-ccfl_idx:4", "-br:32000", "-nf:1", "-harmonic_sbr:1"],
     [stream("Extended HE-AAC (USAC)", 48000, 2, "Stereo", 4096, True, None)], {ASC + "/Audio Object Type": "42 (USAC)"}, [],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("xaac-lpd", ".m4a", ["xaacenc", "-aot:42", "-usac:2", "-ccfl_idx:1", "-br:24000"],
     [stream("Extended HE-AAC (USAC)", 48000, 1, "Mono", 2048, True, None)], {ASC + "/Audio Object Type": "42 (USAC)"}, [],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("xaac-lpd-random-access", ".m4a", ["xaacenc", "-aot:42", "-usac:2", "-ccfl_idx:1", "-br:24000", "-rap:1000"],
     [stream("Extended HE-AAC (USAC)", 48000, 1, "Mono", 2048, True, None)], {ASC + "/Audio Object Type": "42 (USAC)"}, [],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("xaac-lpd-768", ".m4a", ["xaacenc", "-aot:42", "-usac:2", "-ccfl_idx:0", "-br:24000"],
     [stream("Extended HE-AAC (USAC)", 48000, 1, "Mono", 2048, True, None)], {ASC + "/Audio Object Type": "42 (USAC)"}, [],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("xaac-lpd-long", ".m4a", ["xaacenc", "-aot:42", "-usac:2", "-ccfl_idx:1", "-esbr:0", "-br:24000"],
     [stream("Extended HE-AAC (USAC)", 16000, 1, "Mono", 1024, True, None)], {ASC + "/Audio Object Type": "42 (USAC)"}, [],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("xaac-switched-random-access", ".m4a", ["xaacenc", "-aot:42", "-usac:0", "-ccfl_idx:3", "-br:32000", "-rap:1000"],
     [stream("Extended HE-AAC (USAC)", 48000, 2, "Stereo", 2048, True, None)], {ASC + "/Audio Object Type": "42 (USAC)"}, [["aac.usac-preroll-unit-invalid", "an audio pre-roll element whose access unit breaks the syntax"],
      ["aac.usac-short-fac-differs", "a linear prediction frame whose short_fac_flag does not match the window of the frame before"]],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("xaac-switched-crossfade", ".m4a", ["xaacenc", "-aot:42", "-usac:0", "-ccfl_idx:3", "-br:32000", "-rap:1000", "-nf:1"],
     [stream("Extended HE-AAC (USAC)", 48000, 2, "Stereo", 2048, True, None)], {ASC + "/Audio Object Type": "42 (USAC)"}, [["aac.usac-preroll-config-differs", "an audio pre-roll element whose UsacConfig differs from the one the stream is read with"]],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("xaac-lpd-crossfade-no-sbr", ".m4a", ["xaacenc", "-aot:42", "-usac:2", "-ccfl_idx:1", "-esbr:0", "-br:24000", "-rap:1000", "-nf:1"],
     [stream("Extended HE-AAC (USAC)", 16000, 1, "Mono", 1024, True, None)], {ASC + "/Audio Object Type": "42 (USAC)"}, [["aac.usac-preroll-config-differs", "an audio pre-roll element whose UsacConfig differs from the one the stream is read with"]],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("xaac-switched-random-access-no-sbr", ".m4a", ["xaacenc", "-aot:42", "-usac:0", "-ccfl_idx:1", "-esbr:0", "-br:24000", "-rap:1000"],
     [stream("Extended HE-AAC (USAC)", 16000, 1, "Mono", 1024, True, None)], {ASC + "/Audio Object Type": "42 (USAC)"}, [],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("xaac-fd-config-change", ".m4a", ["xaacenc", "-aot:42", "-usac:1", "-ccfl_idx:1", "-esbr:0", "-br:24000", "-rap:1000", "-nf:1"],
     [stream("Extended HE-AAC (USAC)", 16000, 1, "Mono", 1024, True, None)], {ASC + "/Audio Object Type": "42 (USAC)"}, [["aac.usac-preroll-config-differs", "an audio pre-roll element whose UsacConfig differs from the one the stream is read with"]],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("xaac-fd-preroll-cut-fill", ".m4a", ["xaacenc", "-aot:42", "-usac:1", "-ccfl_idx:1", "-esbr:0", "-br:64000", "-rap:1000"],
     [stream("Extended HE-AAC (USAC)", 16000, 1, "Mono", 1024, True, None)], {ASC + "/Audio Object Type": "42 (USAC)"}, [["aac.usac-preroll-unit-invalid", "an audio pre-roll element whose access unit breaks the syntax"]],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("xaac-fd-preroll-cut-audio", ".m4a", ["xaacenc", "-aot:42", "-usac:1", "-ccfl_idx:1", "-esbr:0", "-br:64000", "-rap:1000"],
     [stream("Extended HE-AAC (USAC)", 16000, 1, "Mono", 1024, True, None)], {ASC + "/Audio Object Type": "42 (USAC)"}, [["aac.usac-preroll-unit-invalid", "an audio pre-roll element whose access unit breaks the syntax"]],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("xaac-switched-cut-preroll", ".m4a", ["make_usac_fixtures.py", "--derive", "xaac-switched-random-access"],
     [stream("Extended HE-AAC (USAC)", 48000, 2, "Stereo", 2048, True, None)], {ASC + "/Audio Object Type": "42 (USAC)"}, [],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("xaac-switched-cut-preroll-one", ".m4a", ["make_usac_fixtures.py", "--derive", "xaac-switched-random-access"],
     [stream("Extended HE-AAC (USAC)", 48000, 2, "Stereo", 2048, True, None)], {ASC + "/Audio Object Type": "42 (USAC)"}, [],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("xaac-switched-preroll-ends-fd-fd", ".m4a", ["make_usac_fixtures.py", "--derive", "xaac-switched-random-access"],
     [stream("Extended HE-AAC (USAC)", 48000, 2, "Joint stereo", 2048, True, None)], {ASC + "/Audio Object Type": "42 (USAC)"}, [["aac.usac-short-fac-differs", "a linear prediction frame whose short_fac_flag does not match the window of the frame before"]],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("xaac-switched-preroll-ends-fd-lpd", ".m4a", ["make_usac_fixtures.py", "--derive", "xaac-switched-random-access"],
     [stream("Extended HE-AAC (USAC)", 48000, 2, "Stereo", 2048, True, None)], {ASC + "/Audio Object Type": "42 (USAC)"}, [],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("xaac-switched", ".m4a", ["xaacenc", "-aot:42", "-usac:0", "-ccfl_idx:3", "-br:32000"],
     [stream("Extended HE-AAC (USAC)", 48000, 2, "Stereo", 2048, True, None)], {ASC + "/Audio Object Type": "42 (USAC)"}, [],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("xaac-mps212", ".m4a", ["xaacenc", "-aot:42", "-usac:1", "-mps:1", "-ccfl_idx:3", "-br:24000", "-harmonic_sbr:1"],
     [stream("Extended HE-AAC (USAC)", 48000, 2, "Stereo", 2048, True, None)], {ASC + "/Audio Object Type": "42 (USAC)"}, [],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("xaac-mps212-lpd", ".m4a", ["xaacenc", "-aot:42", "-usac:2", "-mps:1", "-ccfl_idx:3", "-br:24000", "-rap:1000"],
     [stream("Extended HE-AAC (USAC)", 48000, 2, "Stereo", 2048, True, None)], {ASC + "/Audio Object Type": "42 (USAC)"}, [],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("xaac-random-access", ".m4a", ["xaacenc", "-aot:42", "-usac:1", "-ccfl_idx:3", "-br:48000", "-rap:500"],
     [stream("Extended HE-AAC (USAC)", 48000, 2, "Stereo", 2048, True, None)], {ASC + "/Audio Object Type": "42 (USAC)"}, [],
     {"skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("mp4box-mux", ".m4a", ["MP4Box", "-quiet", "-add", "{fixture ffmpeg-adts.aac}", "-new", "{out}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, (LAVC, "High"), "LC", writer=("GPAC-2.2.1-rev2.2.1+dfsg1-3.1build2", "Low"))], {},
     [], {"faad": {"label": "LC AAC", "channels": 2, "rate": 44100}}),
    # ELD v2 (low-delay MPEG Surround) of libxaac's encoder (make_eld_mps_fixtures.py) and of Apple's AudioConverter (scripts/fixtures/macos/eld_encode.c): committed once, these entries only write the manifests
    # (--manifests-only). ffmpeg 8.0.1 does not decode low-delay SBR, so the access units come from MP4Box.
    ("xaac-eld-v2-48-512", ".m4a", ["make_eld_mps_fixtures.py", "--encoder", "xaacenc", "xaac-eld-v2-48-512"],
     [stream("ER AAC ELD with SBR and MPEG Surround", 48000, 2, "Stereo", 1024, True, None, "ELD")], {}, [],
     {"skip": {"faad": "faad2 reads AAC LD and ELD in no MP4 file here.", "faad_trace": "faad2 does not decode the file."}}),
    ("xaac-eld-v2-48-480", ".m4a", ["make_eld_mps_fixtures.py", "--encoder", "xaacenc", "xaac-eld-v2-48-480"],
     [stream("ER AAC ELD with SBR and MPEG Surround", 48000, 2, "Stereo", 960, True, None, "ELD")], {}, [],
     {"skip": {"faad": "faad2 reads AAC LD and ELD in no MP4 file here.", "faad_trace": "faad2 does not decode the file."}}),
    ("xaac-eld-v2-44-512", ".m4a", ["make_eld_mps_fixtures.py", "--encoder", "xaacenc", "xaac-eld-v2-44-512"],
     [stream("ER AAC ELD with SBR and MPEG Surround", 44100, 2, "Stereo", 1024, True, None, "ELD")], {}, [],
     {"skip": {"faad": "faad2 reads AAC LD and ELD in no MP4 file here.", "faad_trace": "faad2 does not decode the file."}}),
    ("xaac-eld-v2-32-480", ".m4a", ["make_eld_mps_fixtures.py", "--encoder", "xaacenc", "xaac-eld-v2-32-480"],
     [stream("ER AAC ELD with SBR and MPEG Surround", 32000, 2, "Stereo", 960, True, None, "ELD")], {}, [],
     {"skip": {"faad": "faad2 reads AAC LD and ELD in no MP4 file here.", "faad_trace": "faad2 does not decode the file."}}),
    ("xaac-eld-v2-split-frame", ".m4a", ["make_eld_mps_fixtures.py", "--derive", "split-frame"],
     [stream("ER AAC ELD with SBR and MPEG Surround", 48000, 2, "Stereo", 1024, True, None, "ELD")], {}, [["aac.ld-mps-data-not-read", "segment of a split"]],
     {"skip": {"faad": "faad2 reads AAC LD and ELD in no MP4 file here.", "faad_trace": "faad2 does not decode the file."}}),
    ("xaac-eld-v2-header-differs", ".m4a", ["make_eld_mps_fixtures.py", "--derive", "header-differs"],
     [stream("ER AAC ELD with SBR and MPEG Surround", 48000, 2, "Stereo", 1024, True, None, "ELD")], {}, [["aac.ld-mps-header-differs", "differs from the one"]],
     {"skip": {"faad": "faad2 reads AAC LD and ELD in no MP4 file here.", "faad_trace": "faad2 does not decode the file."}}),
    ("xaac-eld-v2-frame-length", ".m4a", ["make_eld_mps_fixtures.py", "--derive", "frame-length"],
     [stream("ER AAC ELD with SBR and MPEG Surround", 48000, 1, "Mono", 1024, True, None, "ELD")], {}, [["aac.ld-mps-frame-length", "15 time slots"]],
     {"skip": {"faad": "faad2 reads AAC LD and ELD in no MP4 file here.", "faad_trace": "faad2 does not decode the file."}}),
    ("xaac-eld-v2-payloads", ".m4a", ["make_eld_mps_fixtures.py", "--derive", "payloads"],
     [stream("ER AAC ELD with SBR and MPEG Surround", 48000, 2, "Stereo", 1024, True, None, "ELD")], {}, [["aac.ld-mps-data-not-read", "undefined ancillary type"]],
     {"skip": {"faad": "faad2 reads AAC LD and ELD in no MP4 file here.", "faad_trace": "faad2 does not decode the file."}}),
    ("xaac-eld-v2-decorr-1", ".m4a", ["make_eld_mps_fixtures.py", "--derive", "decorr-1"],
     [stream("ER AAC ELD with SBR and MPEG Surround", 48000, 2, "Stereo", 1024, True, None, "ELD")], {}, [],
     {"skip": {"faad": "faad2 reads AAC LD and ELD in no MP4 file here.", "faad_trace": "faad2 does not decode the file."}}),
    ("xaac-eld-v2-decorr-2", ".m4a", ["make_eld_mps_fixtures.py", "--derive", "decorr-2"],
     [stream("ER AAC ELD with SBR and MPEG Surround", 48000, 2, "Stereo", 1024, True, None, "ELD")], {}, [],
     {"skip": {"faad": "faad2 reads AAC LD and ELD in no MP4 file here.", "faad_trace": "faad2 does not decode the file."}}),
    ("xaac-eld-v2-reserved-resolution", ".m4a", ["make_eld_mps_fixtures.py", "--derive", "reserved-resolution"],
     [stream("ER AAC ELD with SBR and MPEG Surround", 48000, 1, "Mono", 1024, True, None, "ELD")], {}, [["aac.ld-mps-config-invalid", "bsFreqRes 0"]],
     {"skip": {"faad": "faad2 reads AAC LD and ELD in no MP4 file here.", "faad_trace": "faad2 does not decode the file."}}),
    ("xaac-eld-v2-tree-5151", ".m4a", ["make_eld_mps_fixtures.py", "--derive", "tree-5151"],
     [stream("ER AAC ELD with SBR and MPEG Surround", 48000, 1, "Mono", 1024, True, None, "ELD")], {}, [],
     {"skip": {"faad": "faad2 reads AAC LD and ELD in no MP4 file here.", "faad_trace": "faad2 does not decode the file."}}),
    ("xaac-eld-v2-no-configuration", ".m4a", ["make_eld_mps_fixtures.py", "--derive", "no-configuration"],
     [stream("ER AAC ELD with SBR", 48000, 1, "Mono", 1024, True, None, "ELD")], {}, [["aac.ld-mps-missing", "47 of 47"]],
     {"skip": {"faad": "faad2 reads AAC LD and ELD in no MP4 file here.", "faad_trace": "faad2 does not decode the file."}}),
    ("xaac-eld-v2-unit-lost", ".m4a", ["make_eld_mps_fixtures.py", "--derive", "unit-lost"],
     [stream("ER AAC ELD with SBR and MPEG Surround", 48000, 2, "Stereo", 1024, True, None, "ELD")], {}, [],
     {"skip": {"faad": "faad2 reads AAC LD and ELD in no MP4 file here.", "faad_trace": "faad2 does not decode the file."}}),
    ("xaac-eld-v2-payload-cut", ".m4a", ["make_eld_mps_fixtures.py", "--derive", "payload-cut"],
     [stream("ER AAC ELD with SBR and MPEG Surround", 48000, 2, "Stereo", 1024, True, None, "ELD")], {}, [["aac.ld-mps-data-invalid", "runs past its payload"]],
     {"skip": {"faad": "faad2 reads AAC LD and ELD in no MP4 file here.", "faad_trace": "faad2 does not decode the file."}}),
    ("eld-mps-smoothing-480", ".m4a", ["make_eld_mps_fixtures.py", "--derive", "eld-mps-smoothing-480"],
     [stream("ER AAC ELD with MPEG Surround", 24000, 2, "Stereo", 480, True, None, "ELD", ffprobe_channels=1)], {}, [],
     {"skip": {"faad": "faad2 reads AAC LD and ELD in no MP4 file here.", "faad_trace": "faad2 does not decode the file."}}),
    ("eld-mps-temporal-shaping-512", ".m4a", ["make_eld_mps_fixtures.py", "--derive", "eld-mps-temporal-shaping-512"],
     [stream("ER AAC ELD with MPEG Surround", 24000, 2, "Stereo", 512, True, None, "ELD", ffprobe_channels=1)], {}, [],
     {"skip": {"faad": "faad2 reads AAC LD and ELD in no MP4 file here.", "faad_trace": "faad2 does not decode the file."}}),
    ("apple-aacg-m4a-default-b24-st44", ".m4a", ["eld_encode", "encode", "pcm/st44h.wav", "aacg", "0", "2", "24000", "default", "encoded/aacg-m4a-default-b24-st44"],
     [stream("ER AAC ELD with SBR and MPEG Surround", 24000, 2, "Stereo", 512, True, None, "ELD", writer=(APPLE, "Low"))],
     {STREAM_TYPE: "5 (audio), reserved bit 0", GAPLESS + "Encoder Delay (iTunSMPB)": "352 samples", GAPLESS + "Samples (iTunSMPB)": "24000 samples", GAPLESS + "Encoder Padding (iTunSMPB)": "736 samples"},
     [["aac.ld-mps-smoothing-missing", "ends before its smoothing data"]], {"skip": {"faad": "faad2 reads AAC LD and ELD in no MP4 file here.", "faad_trace": "faad2 does not decode the file."}}),
    ("apple-aacg-m4a-default-b64-st44", ".m4a", ["eld_encode", "encode", "pcm/st44h.wav", "aacg", "0", "2", "64000", "default", "encoded/aacg-m4a-default-b64-st44"],
     [stream("ER AAC ELD with SBR and MPEG Surround", 24000, 2, "Stereo", 512, True, None, "ELD", writer=(APPLE, "Low"))],
     {STREAM_TYPE: "5 (audio), reserved bit 0", GAPLESS + "Encoder Delay (iTunSMPB)": "352 samples", GAPLESS + "Samples (iTunSMPB)": "24000 samples", GAPLESS + "Encoder Padding (iTunSMPB)": "736 samples"},
     [["aac.ld-mps-smoothing-missing", "ends before its smoothing data"]], {"skip": {"faad": "faad2 reads AAC LD and ELD in no MP4 file here.", "faad_trace": "faad2 does not decode the file."}}),
    ("apple-aacg-m4a-dual-b32-st44", ".m4a", ["eld_encode", "encode", "pcm/st44h.wav", "aacg", "44100", "2", "32000", "default", "encoded/aacg-m4a-dual-b32-st44"],
     [stream("ER AAC ELD with SBR and MPEG Surround", 44100, 2, "Stereo", 1024, True, None, "ELD", writer=(APPLE, "Low"))],
     {STREAM_TYPE: "5 (audio), reserved bit 0", GAPLESS + "Encoder Delay (iTunSMPB)": "355 samples", GAPLESS + "Samples (iTunSMPB)": "45090 samples", GAPLESS + "Encoder Padding (iTunSMPB)": "635 samples"},
     [["aac.ld-mps-smoothing-missing", "ends before its smoothing data"], ["mp4.itunsmpb-total", "add up to 46080"]], {"skip": {"faad": "faad2 reads AAC LD and ELD in no MP4 file here.", "faad_trace": "faad2 does not decode the file."}}),
    # Apple's AudioToolbox, through afconvert on the macOS 15.7 runners (import_macos_aac_fixtures.py, scripts/fixtures/macos): macOS only, so
    # the files are committed once and these entries only write the manifests (--manifests-only); "pcm/..." is a source file of wma_signals.py.
    ("apple-aace-m4a-cbr-mono44", ".m4a", ["afconvert", "-f", "m4af", "-d", "aace", "-s", "0", "-b", "32000", "pcm/mono44.wav", "{out}"],
     [stream("ER AAC ELD", 44100, 1, "Mono", 512, True, (APPLE_ENCODER, "Medium"), "ELD", writer=(APPLE, "Low"))],
     {STREAM_TYPE: "5 (audio), reserved bit 0", GAPLESS + "Encoder Delay (iTunSMPB)": "328 samples", GAPLESS + "Samples (iTunSMPB)": "22050 samples", GAPLESS + "Encoder Padding (iTunSMPB)": "150 samples"},
     [["mp4.channels-differ", "states 2 channels, but the ER AAC ELD stream has 1"]], {"skip": {"faad": "faad2 reads AAC LD and ELD in no MP4 file here; ffmpeg decodes them.", "faad_trace": "faad2 does not decode the file."}}),
    ("apple-aacl-m4a-cbr-mono44", ".m4a", ["afconvert", "-f", "m4af", "-d", "aacl", "-s", "0", "-b", "32000", "pcm/mono44.wav", "{out}"],
     [stream("ER AAC LD", 44100, 1, "Mono", 512, True, (APPLE_ENCODER, "Medium"), "LD", writer=(APPLE, "Low"))],
     {STREAM_TYPE: "5 (audio), reserved bit 0", GAPLESS + "Encoder Delay (iTunSMPB)": "584 samples", GAPLESS + "Samples (iTunSMPB)": "22050 samples", GAPLESS + "Encoder Padding (iTunSMPB)": "406 samples"},
     [["mp4.channels-differ", "states 2 channels, but the ER AAC LD stream has 1"]], {"skip": {"faad": "faad2 reads AAC LD and ELD in no MP4 file here; ffmpeg decodes them.", "faad_trace": "faad2 does not decode the file."}}),
    ("apple-he-m4a-cbr-mono44", ".m4a", ["afconvert", "-f", "m4af", "-d", "aach", "-s", "0", "-b", "32000", "pcm/mono44h.wav", "{out}"],
     [stream("HE-AAC", 44100, 1, "Mono", 2048, True, (APPLE_ENCODER, "Medium"), "HE-AAC", writer=(APPLE, "Low"), ffprobe_channels=2)],
     {STREAM_TYPE: "5 (audio), reserved bit 0", GAPLESS + "Encoder Delay (iTunSMPB)": "2112 samples", GAPLESS + "Samples (iTunSMPB)": "22050 samples", GAPLESS + "Encoder Padding (iTunSMPB)": "1438 samples", ASC + "/Sync Extension": "SBR present"},
     [], {"faad": {"label": "HE AAC", "channels": 2, "rate": 44100}}),
    ("apple-he-m4a-cbr-st44", ".m4a", ["afconvert", "-f", "m4af", "-d", "aach", "-s", "0", "-b", "64000", "pcm/st44h.wav", "{out}"],
     [stream("HE-AAC", 44100, 2, "Stereo", 2048, True, (APPLE_ENCODER, "Medium"), "HE-AAC", writer=(APPLE, "Low"))],
     {STREAM_TYPE: "5 (audio), reserved bit 0", GAPLESS + "Encoder Delay (iTunSMPB)": "2112 samples", GAPLESS + "Samples (iTunSMPB)": "22050 samples", GAPLESS + "Encoder Padding (iTunSMPB)": "1438 samples", ASC + "/Sync Extension": "SBR present"},
     [], {"faad": {"label": "HE AAC", "channels": 2, "rate": 44100}}),
    ("apple-hev2-adts-cbr-st44", ".aac", ["afconvert", "-f", "adts", "-d", "aacp", "-s", "0", "-b", "32000", "pcm/st44h.wav", "{out}"],
     [stream("HE-AAC v2", 44100, 2, "Parametric stereo", 2048, False, None, "LC", writer=(APPLE, "Low"))],
     {},
     [["aac.implicit-sbr", "25 of 25 raw data blocks hold SBR data, and 25 carry the parametric stereo extension"]], {"skip": {"faad": FAAD_ADTS_RATE}}),
    ("apple-hev2-m4a-cbr-st44", ".m4a", ["afconvert", "-f", "m4af", "-d", "aacp", "-s", "0", "-b", "32000", "pcm/st44h.wav", "{out}"],
     [stream("HE-AAC v2", 44100, 2, "Parametric stereo", 2048, True, (APPLE_ENCODER, "Medium"), "HE-AACv2", writer=(APPLE, "Low"))],
     {STREAM_TYPE: "5 (audio), reserved bit 0", GAPLESS + "Encoder Delay (iTunSMPB)": "2112 samples", GAPLESS + "Samples (iTunSMPB)": "22050 samples", GAPLESS + "Encoder Padding (iTunSMPB)": "1438 samples", ASC + "/Sync Extension": "SBR and PS present"},
     [], {"faad": {"label": "HE AAC", "channels": 2, "rate": 44100}}),
    ("apple-lc-adts-cbr-st44", ".aac", ["afconvert", "-f", "adts", "-d", "aac", "-s", "0", "-b", "128000", "pcm/st44.wav", "{out}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, False, None, "LC", writer=(APPLE, "Low"))],
     {},
     [], {"faad": "adts"}),
    ("apple-lc-m4a-cbr-st44", ".m4a", ["afconvert", "-f", "m4af", "-d", "aac", "-s", "0", "-b", "128000", "pcm/st44.wav", "{out}"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, (APPLE_ENCODER, "Medium"), "LC", writer=(APPLE, "Low"))],
     {STREAM_TYPE: "5 (audio), reserved bit 0", GAPLESS + "Encoder Delay (iTunSMPB)": "2112 samples", GAPLESS + "Samples (iTunSMPB)": "22050 samples", GAPLESS + "Encoder Padding (iTunSMPB)": "414 samples"},
     [], {"faad": {"label": "LC AAC", "channels": 2, "rate": 44100}}),
    # Windows' encoder (import_windows_aac_fixtures.py): the files are committed once and these entries only write the manifests. faad2 -i prints the core's "LC AAC" for explicit hierarchical signaling,
    # and 7 channels for channel configuration 7. Three goldens keep their frames, for the faad2 trace; the others hide them.
    ("windows-he-m4a-cbr-st44", ".m4a", ["aac-fixtures", "windows-he-m4a-cbr-st44"],
     [stream("HE-AAC", 44100, 2, "Stereo", 2048, True, None, "HE-AAC")], {}, [MOOV_AFTER], {"faad": {"label": "LC AAC", "channels": 2, "rate": 44100}}),
    ("windows-hev2-m4a-cbr-st44", ".m4a", ["aac-fixtures", "windows-hev2-m4a-cbr-st44"],
     [stream("HE-AAC v2", 44100, 2, "Parametric stereo", 2048, True, None, "HE-AACv2")], {}, [MOOV_AFTER, WINDOWS_DURATION], {"faad": {"label": "LC AAC", "channels": 2, "rate": 44100}}),
    ("windows-he-m4a-cbr-six44", ".m4a", ["aac-fixtures", "windows-he-m4a-cbr-six44"],
     [stream("HE-AAC", 44100, 6, "5.1", 2048, True, None, "HE-AAC")], {}, [MOOV_AFTER], {**SMALL_GOLDEN, "faad": {"label": "LC AAC", "channels": 6, "rate": 44100}}),
    ("windows-he-m4a-cbr-eight44", ".m4a", ["aac-fixtures", "windows-he-m4a-cbr-eight44"],
     [stream("HE-AAC", 44100, 8, "7.1", 2048, True, None, "HE-AAC", ffprobe_channel_layout=FFMPEG_7_1)], {}, [MOOV_AFTER], {**SMALL_GOLDEN, "faad": {"label": "LC AAC", "channels": 7, "rate": 44100}}),
    ("windows-lc-adts-vbr-st44", ".aac", ["aac-fixtures", "windows-lc-adts-vbr-st44"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, None, "LC")], {}, [], {"faad": "adts"}),
    ("windows-lc-m4a-vbr-st44", ".m4a", ["aac-fixtures", "windows-lc-m4a-vbr-st44"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, True, None, "LC")], {}, [MOOV_AFTER], {**SMALL_GOLDEN, "faad": {"label": "LC AAC", "channels": 2, "rate": 44100}}),
    ("windows-he-m4a-vbr-st44", ".m4a", ["aac-fixtures", "windows-he-m4a-vbr-st44"],
     [stream("HE-AAC", 44100, 2, "Stereo", 2048, True, None, "HE-AAC")], {}, [MOOV_AFTER], {**SMALL_GOLDEN, "faad": {"label": "LC AAC", "channels": 2, "rate": 44100}}),
    ("windows-hev2-m4a-vbr-st44", ".m4a", ["aac-fixtures", "windows-hev2-m4a-vbr-st44"],
     [stream("HE-AAC v2", 44100, 2, "Parametric stereo", 2048, True, None, "HE-AACv2")], {}, [MOOV_AFTER, WINDOWS_DURATION], {**SMALL_GOLDEN, "faad": {"label": "LC AAC", "channels": 2, "rate": 44100}}),
    ("windows-he-adts-sinkwriter-st44", ".aac", ["aac-fixtures", "windows-he-adts-sinkwriter-st44"],
     [stream("HE-AAC", 88200, 2, "Stereo", 2048, False, None, lost_samples=57344)], {}, WRONG_RATE_HE, {**SMALL_GOLDEN, "skip": WINDOWS_BROKEN}),
    ("windows-hev2-adts-sinkwriter-st44", ".aac", ["aac-fixtures", "windows-hev2-adts-sinkwriter-st44"],
     [stream("AAC LC", 44100, 2, "Stereo", 1024, False, None, lost_samples=27648)], {}, WRONG_RATE_HEV2, {**SMALL_GOLDEN, "skip": WINDOWS_BROKEN}),
    # EZ CD Audio Converter's encoders, a black box: the files are committed once and these entries only write the manifests.
    ("ezcd-fdk-hev2-m4a-cbr32-st44", ".m4a", ["ezcd", "Fraunhofer FDK", "HE-AAC v2, constant bitrate 32 kbit/s"],
     [stream("HE-AAC v2", 44100, 2, "Parametric stereo", 2048, False, (FDK_ENCODER, "Medium"), "HE-AACv2")], {}, [], {**SMALL_GOLDEN, "faad": {"label": "LC AAC", "channels": 2, "rate": 44100}}),
    ("ezcd-fdk-he-m4a-vbr-q4-st44", ".m4a", ["ezcd", "Fraunhofer FDK", "HE-AAC, variable bitrate Q 4"],
     [stream("HE-AAC", 44100, 2, "Stereo", 2048, True, (FDK_ENCODER, "Medium"), "HE-AAC")], {}, [], {**SMALL_GOLDEN, "faad": {"label": "LC AAC", "channels": 2, "rate": 44100}}),
    ("ezcd-fdk-hev2-m4a-vbr-q2-st44", ".m4a", ["ezcd", "Fraunhofer FDK", "HE-AAC v2, variable bitrate Q 2"],
     [stream("HE-AAC v2", 44100, 2, "Parametric stereo", 2048, True, (FDK_ENCODER, "Medium"), "HE-AACv2")], {}, [], {**SMALL_GOLDEN, "faad": {"label": "LC AAC", "channels": 2, "rate": 44100}}),
    ("ezcd-iis-hev2-m4a-cbr32-st44", ".m4a", ["ezcd", "Fraunhofer IIS 4.5.7", "HE-AAC v2, constant bitrate 32 kbit/s"],
     [stream("HE-AAC v2", 44100, 2, "Parametric stereo", 2048, False, None, "HE-AACv2")], {}, [], {**SMALL_GOLDEN, "faad": {"label": "LC AAC", "channels": 2, "rate": 44100}}),
    ("ezcd-fdk-xhe-m4a-cbr32-st44", ".m4a", ["ezcd", "xHE-AAC Fraunhofer FDK", "constant bitrate 32 kbit/s"],
     [stream("Extended HE-AAC (USAC)", 44100, 2, "Stereo", 2048, True, None)], {ASC + "/Audio Object Type": "42 (USAC)"}, [],
     {**SMALL_GOLDEN, "skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
    ("ezcd-iis-xhe-m4a-cbr32-st44", ".m4a", ["ezcd", "xHE-AAC Fraunhofer IIS 4.5.7", "constant bitrate 32 kbit/s"],
     [stream("Extended HE-AAC (USAC)", 44100, 2, "Stereo", 2048, True, None)], {ASC + "/Audio Object Type": "42 (USAC)"}, [],
     {**SMALL_GOLDEN, "skip": {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
               "faad": "faad2 2.11 does not read USAC configurations."}}),
]


def check_versions():
    ffmpeg = subprocess.run(["ffmpeg", "-version"], capture_output=True, text=True).stdout.splitlines()[0]
    if not ffmpeg.startswith(FFMPEG_VERSION):
        sys.exit(f"{FFMPEG_VERSION} is required, found {ffmpeg}")
    faac = subprocess.run(["faac", "--help"], capture_output=True, text=True)
    if FAAC_VERSION not in faac.stdout + faac.stderr:
        sys.exit(f"{FAAC_VERSION} is required")


def write_tone(path, channels, rate=44100):
    sources = ["-f", "lavfi", "-i", f"sine=f=440:d=1.5:r={rate}"]
    if channels == 2:
        sources += ["-f", "lavfi", "-i", f"sine=f=660:d=1.5:r={rate}", "-filter_complex", "amerge"]
    subprocess.run(["ffmpeg", "-v", "error", "-y", *sources, "-ac", str(channels), "-c:a", "pcm_s16le", str(path)], check=True)


def write_pink(path, side_db):
    """2 s of the measurement fixtures' stereo pink noise at 44.1 kHz (docs/design/spectral-analysis.md, Step 8): left = mid + side, right = mid - side, the mid signal at -20 dBFS RMS and the
    side signal at side_db (-20, uncorrelated channels, or -32)."""
    import math
    import struct
    import wave
    from make_measurement_fixtures import pink
    mid = pink(88200, 201, -20.0, tone_db=-200.0, rate=44100)
    side = pink(88200, 202, side_db, tone_db=-200.0, rate=44100)
    clamp = lambda v: max(-32768, min(32767, math.floor(v * 32768 + 0.5)))
    with wave.open(str(path), "wb") as out:
        out.setnchannels(2)
        out.setsampwidth(2)
        out.setframerate(44100)
        out.writeframes(b"".join(struct.pack("<hh", clamp(a + b), clamp(a - b)) for a, b in zip(mid, side)))


def write_silent_lead(path):
    """3 s of stereo at 44.1 kHz for exhale: 0.3 s of digital silence, then in the left channel three bursts of a tone that sweeps 9 to 17 kHz (0.4 s each, 0.3 s apart, -12 dBFS) over
    white noise at -60 dBFS, and in the right channel white noise at -30 dBFS that steps up by 10 dB every 0.6 s twice (to -10 dBFS), with a click. The silence makes exhale write short access units (7 bytes with preset 2, 12 with preset a)
    that libxaac's reader can refuse without padding (crosscheck_aac_pcm.py, er_inputs); the bursts and the noise put the eSBR band's energy in noise and tones, differently in the two channels."""
    import math
    import struct
    import wave
    rate = 44100
    state = 12345

    def noise():
        nonlocal state
        state = (state * 1103515245 + 12345) & 0x7FFFFFFF
        return (state >> 8) / (1 << 22) - 1.0

    frames = []
    for n in range(3 * rate):
        t = n / rate
        left = right = 0.0
        if t >= 0.3:
            u = t - 0.3
            left = 0.01 * noise() * 0.1
            phase = u % 0.7
            if phase < 0.4 and u < 2.1:
                left += 0.25 * math.sin(2 * math.pi * (9000.0 * phase + 8000.0 * phase * phase / 0.8))
            level = 0.0316 * (3.1623 ** min(int(u / 0.6), 2))
            right = level * noise()
            if n == int(1.5 * rate):
                right += 0.5
        frames.append(struct.pack("<hh", max(-32768, min(32767, math.floor(left * 32768 + 0.5))), max(-32768, min(32767, math.floor(right * 32768 + 0.5)))))
    with wave.open(str(path), "wb") as out:
        out.setnchannels(2)
        out.setsampwidth(2)
        out.setframerate(rate)
        out.writeframes(b"".join(frames))


def write_surround(path, channels=6):
    """One tone per channel (six: a 5.1 layout; eight: 7.1), for 1.5 seconds."""
    tones = (440, 660, 550, 330, 880, 110, 770, 990)[:channels]
    sources = [arg for frequency in tones for arg in ("-f", "lavfi", "-i", f"sine=f={frequency}:d=1.5:r=44100")]
    subprocess.run(["ffmpeg", "-v", "error", "-y", *sources, "-filter_complex", f"amerge=inputs={channels}", "-ac", str(channels), "-c:a", "pcm_s16le", str(path)], check=True)


def write_mix(path):
    """Pink noise with a 440 Hz tone, in both channels, the second 2 dB quieter: material on which ffmpeg's encoder uses mid/side,
    intensity stereo and noise substitution."""
    subprocess.run(["ffmpeg", "-v", "error", "-y", "-f", "lavfi", "-i", "anoisesrc=d=1.5:c=pink:r=44100:a=0.3:s=7", "-f", "lavfi", "-i", "sine=f=440:d=1.5:r=44100",
                    "-filter_complex", "[0][1]amix=inputs=2:normalize=0,asplit[a][b];[b]volume=0.8[c];[a][c]amerge", "-ac", "2", "-c:a", "pcm_s16le", str(path)],
                   check=True)


def run(command, values, library):
    # "&&" chains commands (a muxer after an encoder).
    if "&&" in command:
        at = command.index("&&")
        run(command[:at], values, library)
        run(command[at + 1:], values, library)
        return
    env = None
    args = list(command)
    if args[0].startswith("FDKAAC_SBR_SIGNALING="):
        env = {"FDKAAC_SBR_SIGNALING": args.pop(0).split("=", 1)[1]}
    resolved = []
    for arg in args:
        match = re.fullmatch(r"\{fixture (.+)\}", arg)
        faac = re.fullmatch(r"\{faac (.+)\}", arg)
        faam = re.fullmatch(r"\{faam (.+)\}", arg)
        resolved.append(str(OUT / match.group(1)) if match else str(values["faacs"][faac.group(1)]) if faac
                        else str(values["faacs"][faam.group(1)].parent / "faam") if faam else arg.format(**values))
    environment = None
    if resolved[0] == values["fdkaac"] or env:
        import os
        environment = dict(os.environ, LD_LIBRARY_PATH=str(library), **(env or {}))
    subprocess.run(resolved, check=True, capture_output=True, env=environment)


# The files of Windows' AAC encoder (import_windows_aac_fixtures.py), committed once: what each was asked for. The signal is make_signals.py's of scripts/fixtures/windows/AacFixtures.
WINDOWS_ENCODES = {
    "windows-he-m4a-cbr-st44": "HE-AAC, stereo 44.1 kHz, constant bitrate (the offered type of 64 kbit/s), M4A through the Sink Writer.",
    "windows-hev2-m4a-cbr-st44": "HE-AAC v2, stereo 44.1 kHz, constant bitrate (24 kbit/s), M4A through the Sink Writer.",
    "windows-he-m4a-cbr-six44": "HE-AAC, 5.1 at 44.1 kHz, constant bitrate (128 kbit/s), M4A through the Sink Writer.",
    "windows-he-m4a-cbr-eight44": "HE-AAC, 7.1 at 44.1 kHz (channel configuration 7), constant bitrate (64 kbit/s), M4A through the Sink Writer.",
    "windows-lc-adts-vbr-st44": "AAC LC, stereo 44.1 kHz, variable bitrate (the encoder's undocumented switch, the offered type of 128 kbit/s), ADTS from the encoder transform by itself; every header states a buffer fullness of 0x7FF.",
    "windows-lc-m4a-vbr-st44": "AAC LC, stereo 44.1 kHz, variable bitrate (the encoder's undocumented switch, the offered type of 128 kbit/s), M4A through the Sink Writer.",
    "windows-he-m4a-vbr-st44": "HE-AAC, stereo 44.1 kHz, variable bitrate (the encoder's undocumented switch), M4A through the Sink Writer.",
    "windows-hev2-m4a-vbr-st44": "HE-AAC v2, stereo 44.1 kHz, variable bitrate (the encoder's undocumented switch), M4A through the Sink Writer.",
    "windows-he-adts-sinkwriter-st44": "HE-AAC, stereo 44.1 kHz (48 kbit/s) as ADTS through the Sink Writer, whose headers state 44100 Hz where the core runs at 22050 Hz (aac.header-rate-not-core).",
    "windows-hev2-adts-sinkwriter-st44": ("HE-AAC v2, stereo 44.1 kHz (24 kbit/s) as ADTS through the Sink Writer, whose headers state 44100 Hz and channel configuration 2 where the core is mono at 22050 Hz "
                                          "(aac.header-rate-not-core)."),
}


def description(command, name=None):
    if command[0] == "xaacenc" and "-drc:1" in command and name == "xaac-drc-sets":
        return (f"{' '.join(command)} on the synthetic two-second stereo signal of make_usac_fixtures.py, with libxaac's sample DRC configuration (impd_drc_config_params.txt of the pinned "
                "commit) as it stands, its gain sets and DRC instructions written for 8 channels: MPEG-D DRC with a loudnessInfoSet, a downmix, three gain sets, three DRC sets and a "
                "uniDrcGain() in every access unit (make_usac_fixtures.py).")
    if command[0] == "xaacenc" and "-drc:1" in command:
        return (f"{' '.join(command)} on the synthetic two-second signal of make_usac_fixtures.py (noise, tones and clicks), with libxaac's sample DRC configuration "
                "(impd_drc_config_params.txt of the pinned commit, its gain set channels cut to the signal's): MPEG-D DRC with a loudnessInfoSet, a downmix, three gain sets and DRC sets of the "
                "effects night and Duck/Level self (one with its ducking-only set), and a uniDrcGain() in every access unit (make_usac_fixtures.py).")
    if command[0] == "xaacenc" and "-inter_tes_enc:1" in command and "-pvc_enc:1" not in command:
        return f"{' '.join(command)} on the synthetic two-second signal of make_usac_fixtures.py (noise, tones and clicks, {'mono' if '-br:32000' in command else 'stereo'}); the encoder's output differs from run to run, so this file is committed and xaac-esbr-tools derives from it."
    if command[0] == "xaacenc" and name == "xaac-esbr-pvc-mono":
        return (f"{' '.join(command)} on the synthetic two-second mono signal of make_usac_fixtures.py (noise, tones and clicks): PVC is enabled in the configuration, but the encoder writes bs_pvc_mode 0 "
                "in every frame; the encoder's output differs from run to run, so this file is committed and xaac-esbr-pvc-mode3 derives from it.")
    if command[0] == "make_usac_fixtures.py" and command[-1] == "xaac-esbr-pvc-mono":
        return ("xaac-esbr-pvc-mono.m4a with bs_pvc_mode set to 3 in the 42nd access unit (make_usac_fixtures.py --derive): the SBR header stays until the next one, so that unit and the two after it "
                "read as PVC frames of mode 3, which libxaac does not decode (its test decoder stops with an error) and the analyzer withholds; the encoder writes no PVC.")
    if command[0] == "xaacenc" and name == "xaac-lpd-random-access":
        return (f"{' '.join(command)} on a synthetic three-second mono signal (make_usac_fixtures.py: noise, tones and clicks): the linear prediction domain core with a random access point every second, so "
                "the 46th access unit is independent and carries two pre-roll access units; the encoder's output differs from run to run, so this file is committed and xaac-lpd-cut-preroll derives from it.")
    if command[0] == "xaacenc" and name == "xaac-lpd-long":
        return (f"{' '.join(command)} on six seconds of speech-like audio at 16 kHz (make_usac_fixtures.py, speech: pulses at a changing pitch and noise through a changing formant), the linear prediction "
                "domain core alone: a lost unit leaves its filter and memory unknown for seconds unless the trial decoders agree; the encoder's output differs from run to run, so this file is committed.")
    if command[0] == "xaacenc" and name == "xaac-mps212-lpd":
        return (f"{' '.join(command)} on a synthetic three-second stereo signal (make_usac_fixtures.py: noise, tones and clicks): MPEG Surround 2-1-2 on the linear prediction domain core with a random access "
                "point every second; UsacStartUpIndependenceTests cuts it at its access units 43 and 44; the encoder's output differs from run to run, so this file is committed.")
    if command[0] == "xaacenc" and name == "xaac-switched-random-access-no-sbr":
        return (f"{' '.join(command)} on a synthetic three-second voiced signal at 16 kHz (make_usac_fixtures.py: harmonics of a swinging pitch, gated, in noise): both cores without SBR with a random access "
                "point every second (access units 14, 28 and 42 carry pre-roll units); MeasuredBoundTests damages units of it; the encoder's output differs from run to run, so this file is committed.")
    if command[0] == "xaacenc" and name == "xaac-switched-crossfade":
        return (f"{' '.join(command)} on a synthetic three-second stereo signal (make_usac_fixtures.py, CROSSFADE), and the same with -nf:0 on that signal with its sign reversed from access unit 45 (numbers count from 0) on, six units: "
                "a change of configuration inside the stream, with the pre-roll of that unit rebuilt from the second encode's two units before and its applyCrossfade set to 1 by the script (libxaac writes 0); the encoder's output differs from run to run, so this file is committed.")
    if command[0] == "xaacenc" and name == "xaac-lpd-crossfade-no-sbr":
        return (f"{' '.join(command)} on a synthetic three-second voiced signal at 16 kHz (make_usac_fixtures.py, CROSSFADE), and the same with -nf:0 on that signal with its sign reversed from access unit 28 (numbers count from 0) on, six units: "
                "a change of configuration inside a stream of the linear prediction core without SBR, whose last frame before it is of that core, with applyCrossfade of that unit's pre-roll set to 1 by the script (libxaac writes 0); the encoder's output differs from run to run, so this file is committed.")
    if command[0] == "xaacenc" and name == "xaac-fd-config-change":
        return (f"{' '.join(command)}, and the same with -nf:0 from its access unit 14 (numbers count from 0) on, on the same synthetic three-second voiced signal at 16 kHz (make_usac_fixtures.py, JOINED): "
                "the configuration changes (noise filling) at a unit that states it in its audio pre-roll; MeasuredBoundTests damages that unit; the encoder's output differs from run to run, so this file is committed.")
    if command[0] == "xaacenc" and name.startswith("xaac-fd-preroll-cut-"):
        cut = "a fill element only, so its audio is whole and the analyzer starts from it" if name.endswith("-fill") else "a channel element, so its audio is not and the analyzer leaves the first unit out of the measurements"
        return (f"{' '.join(command)} on a synthetic three-second voiced signal at 16 kHz, eight access units from the one at a random access point on (make_usac_fixtures.py, CUT): in this committed file a pre-roll "
                f"access unit's auLen ends inside {cut}; the encoder's output differs from run to run, so this file is committed.")
    if command[0] == "xaacenc" and name == "xaac-switched-random-access":
        return (f"{' '.join(command)} on a synthetic three-second stereo signal (make_usac_fixtures.py: noise, tones and clicks): both cores with a random access point every second, so the 46th "
                "access unit is independent and carries two pre-roll access units, the first of the frequency domain core, which the analyzer reports as breaking the syntax. Observed in this file, written by xaacenc of libxaac at commit 2fbadd57bca4: each pre-roll access unit's auLen equals the size of the unit before the independent one (512 bytes), the frequency domain unit reads to its end only with more bytes than that (zero-padded, other such files complete after 10 to 46 more), and the analyzer reads the unit as cut off inside its auLen (ISO/IEC 23003-3 Table 71 and 7.18.2); its access unit 3, the first of the linear prediction core, follows eight short windows and states short_fac_flag 0, where 8.3.5.2 asks for 1 (aac.usac-short-fac-differs); the other files of this encoder were not examined beyond that; the encoder's output differs from run to run, so this file is committed and the two "
                "xaac-switched-cut-preroll files derive from it.")
    if command[0] == "make_usac_fixtures.py" and name == "xaac-switched-cut-preroll":
        return ("xaac-switched-random-access.m4a cut at its access unit 45 (the 46th; numbers count from 0) with the pre-roll rebuilt from its access units 43 (a linear prediction unit stating Previous Core 1), 2 (a frequency domain "
                "unit) and 3 (a linear prediction unit after it; make_usac_fixtures.py --derive): the last pre-roll unit starts from its own filter; what may depend on unit 43's filter reaches the first access unit only through the eSBR delay, and is left out of the measurements (start-up filter).")
    if command[0] == "make_usac_fixtures.py" and name == "xaac-switched-cut-preroll-one":
        return ("xaac-switched-random-access.m4a cut at its access unit 45 (the 46th; numbers count from 0) with a one-unit pre-roll, its access unit 43 (a linear prediction unit stating Previous Core 1; make_usac_fixtures.py --derive): "
                "the first access unit depends on state before the pre-roll that the pre-roll does not rebuild, so it starts from the stand-in filter of ISO/IEC 23003-3 7.13.12: written, and what may depend on it is left out of the measurements (start-up filter, decode.preroll-state-unknown).")
    if command[0] == "make_usac_fixtures.py" and name.startswith("xaac-switched-preroll-ends-fd-"):
        unit = "45 (linear prediction)" if name.endswith("lpd") else "0 (frequency domain)"
        undefined = (" Unit 45 states Previous Core 1 (linear prediction) although its pre-roll now ends in the frequency domain core, which no clause of ISO/IEC 23003-3 defines a result for (8.3.5.2 asks for the core of the frame before)."
                     if name.endswith("lpd") else "")
        return (f"xaac-switched-random-access.m4a's access units from its unit {unit} on, five of them, with that unit's pre-roll rebuilt from its access units 43 (a linear prediction unit stating Previous Core 1) and 2 "
                "(a frequency domain unit; make_usac_fixtures.py --derive): the frequency domain frame ends what the first leaves unknown, so only what eSBR carries over is left out (start-up filter); the source's access unit 3 keeps its short_fac_flag against the window before it (numbers count from 0)." + undefined)
    if command[0] == "make_usac_fixtures.py" and command[-1] == "xaac-lpd-random-access":
        return ("xaac-lpd-random-access.m4a cut at its 46th access unit, the independent one that carries pre-roll units, whose pre-roll units are replaced by copies of the two access units before it "
                "(make_usac_fixtures.py --derive), as the pre-roll of a stream made for random access holds: the first of them starts from a filter that is not in the file (Previous Core 1). The first "
                "access unit then depends on state before the pre-roll that the pre-roll does not rebuild, so it starts from the stand-in filter of ISO/IEC 23003-3 7.13.12: written, and what may depend on it is left out of the measurements (start-up filter, decode.preroll-state-unknown).")
    if command[0] == "make_usac_fixtures.py":
        return (f"{command[-1]}.m4a with bs_sbr_preprocessing set in the sbr_info of its first access unit and inter-TES (bs_temp_shape and bs_inter_temp_shape_mode) inserted in up to two envelopes of each other "
                "access unit, by make_usac_fixtures.py --derive: the encoder writes neither tool.")
    if command[0] == "ezcd":
        return (f"EZ CD Audio Converter 14.1.0, encoder \"{command[1]}\" ({command[2]}, stereo 44.1 kHz, M4A) on the project's 10 s stereo music signal; committed as it wrote it. "
                "Poikosoft names the encoder; EZ CD's files were not read.")
    if command[0] == "aac-fixtures":
        return WINDOWS_ENCODES[command[1]] + " Written by mfAACEnc.dll 6.2.26100.7309 (windows-2025 image) with scripts/fixtures/windows/AacFixtures."
    if command[0] == "make_eld_mps_fixtures.py" and command[1] == "--encoder":
        return (f"{' '.join(command)}: libxaac's encoder (xaacenc -aot:39 -mps:1) on one second of gated tones and clicks in stereo: ER AAC ELD with low-delay SBR and low-delay MPEG Surround 2-1-2.")
    if command[0] == "make_eld_mps_fixtures.py" and command[-1].startswith("eld-mps-"):
        tool = "smoothing modes 0 to 3 (bsSmoothMode)" if "smoothing" in command[-1] else "subband temporal processing (bsTempShapeConfig 1) on neither, one and both channels"
        return (f"Written by make_eld_mps_fixtures.py --derive: {name.rsplit('-', 1)[-1]}-sample frames of ER AAC ELD with no SBR, mono at 24000 Hz (a pattern, not audio), and low-delay MPEG Surround "
                f"2-1-2 frames with {tool}, which none of the encoded streams uses.")
    if command[0] == "make_eld_mps_fixtures.py":
        return {
            "split-frame": "xaac-eld-v2-48-512.m4a with IsStart 0 in its 21st access unit: a segment of a split MPEG Surround frame (make_eld_mps_fixtures.py --derive).",
            "header-differs": "xaac-eld-v2-48-512.m4a with a header of ancType 1 in two access units: one whose bsDecorrConfig differs, and one with the stream's own configuration, a time alignment and an escaped length (make_eld_mps_fixtures.py --derive).",
            "frame-length": "xaac-eld-v2-48-512.m4a with bsFrameLength 14, 15 time slots for an access unit of 16 (make_eld_mps_fixtures.py --derive).",
            "payloads": "xaac-eld-v2-48-512.m4a with access units whose two extension payloads do not start on a byte (dynamic range and fill data; MPEG Surround data in EXT_DATA_LENGTH and fill data), an MPEG Surround payload of no data and one of ancillary type 2 (make_eld_mps_fixtures.py --derive).",
            "decorr-1": "xaac-eld-v2-48-512.m4a with bsDecorrConfig 1 (make_eld_mps_fixtures.py --derive).",
            "decorr-2": "xaac-eld-v2-48-512.m4a with bsDecorrConfig 2 (make_eld_mps_fixtures.py --derive).",
            "reserved-resolution": "xaac-eld-v2-48-512.m4a with bsFreqRes 0, a reserved value (make_eld_mps_fixtures.py --derive).",
            "tree-5151": "xaac-eld-v2-48-512.m4a with bsTreeConfig 0, a tree whose frames are not read (make_eld_mps_fixtures.py --derive).",
            "no-configuration": "xaac-eld-v2-48-512.m4a without the ELDEXT_LDSAC extension of its ELDSpecificConfig (make_eld_mps_fixtures.py --derive).",
            "unit-lost": "xaac-eld-v2-48-512.m4a without its 21st access unit (make_eld_mps_fixtures.py --derive).",
            "payload-cut": "xaac-eld-v2-48-512.m4a with the last 8 bytes of its 21st access unit cut off (make_eld_mps_fixtures.py --derive).",
        }[command[-1]]
    if command[0] == "eld_encode":
        return (f"{' '.join(command)} (scripts/fixtures/macos/eld_encode.c, AudioConverter) on 1.0 s of the tones signal of wma_signals.py: AAC ELD v2 written by Apple's AudioToolbox "
                "(macOS 15.8.3, the provenance beside the file).")
    if command[0] == "afconvert":
        return f"{' '.join(command)} on the deterministic signal of wma_signals.py ({command[-2]})."
    if "{silent_lead}" in command:
        return (f"{' '.join(command)} on 3 s of stereo (0.3 s of digital silence, then tone bursts sweeping 9 to 17 kHz in the left channel and white noise stepping up 10 dB twice in the right, "
                "write_silent_lead): exhale writes " + ("12-byte access units for the silence, and eSBR for the high band." if command[1] == "a" else "7-byte access units for the silence; libxaac decodes it only with the units padded (er_inputs)."))
    if "{pink_equal}" in command or "{pink_side}" in command:
        return f"{' '.join(command)} on 2 s of stereo pink noise, a mid signal and a side signal {'as loud (uncorrelated channels)' if '{pink_equal}' in command else '12 dB lower'}."
    if "{speech}" in command:
        return (f"{' '.join(command)} on 3 s of speech-like audio at 16 kHz (make_usac_fixtures.py, speech: pulses at a changing pitch and noise through a changing formant): FAAC's speech mode, "
                "the linear prediction domain core.")
    signal = ("one tone per input channel (write_surround)" if "--channels" in command else "pink noise with a 440 Hz tone" if "{mix}" in command else "six tones, one per channel of a 5.1 layout (write_surround)" if "{six}" in command
              else "a 440/660 Hz tone")
    chapters = (", then the three chapters of 'faam chapter import' (Intro at 0 s, Middle at 0.5 s, Outro at 1 s: a Nero chpl box and a QuickTime text track)"
                if "{chapters}" in command else "")
    return f"{' '.join(command)} on 1.5 s of {signal}{chapters}."


def manifest_for(name, path, command, streams, fields, findings, check, values, committed=None):
    """The manifest of an entry and its file. With a committed manifest, its units, boxes and fields stand in for what ffprobe and MP4Box read."""
    data = path.read_bytes()
    is_mp4 = path.suffix != ".aac"
    usac = streams[0]["codec"].startswith("Extended HE-AAC")
    no_ffprobe = usac or streams[0]["codec"].startswith("ER AAC ELD with SBR")
    if committed:
        units, boxes, read_fields = committed["units"], committed["boxes"], committed["fields"]
    else:
        units = [[None, s] for s in mp4box_sample_sizes(path)] if no_ffprobe else ffprobe_packets(path)
        boxes = [[p, None, s] for p, s in with_unlisted(path, mp4box_boxes(path))] if is_mp4 else []
        read_fields = mp4box_fields(path) if is_mp4 else {}
    out = []
    for entry in streams:
        entry = dict(entry)
        entry["samples"] = len(units) * entry.pop("frame")
        out.append(entry)
    crosscheck = {"ffprobe": not no_ffprobe, "mp4box": is_mp4, "mp4box_samples": no_ffprobe}
    faad = check.get("faad")
    if faad == "adts":
        faad = {"seconds": f"{len(units) * 1024 / streams[0]['sample_rate']:.3f}", "rate": streams[0]["sample_rate"]}
    crosscheck["faad"] = faad
    if "skip" in check:
        crosscheck["skip"] = check["skip"]
    manifest = {
        "description": description(command, path.stem),
        "encoder": {"command": command},
        "length": len(data),
        "format": "MP4" if is_mp4 else "AAC",
        "boxes": boxes,
        "streams": out,
        "units": units,
        "fields": {**read_fields, **fields},
        "findings": findings,
        "crosscheck": crosscheck,
    }
    if "golden_hides" in check:
        manifest["golden_hides"] = check["golden_hides"]
    if name == "fdkaac-crc-mono" and values is not None:
        manifest["fdk_crc_errors"] = fdk_tool.crc_errors(values["checker"], values["library"], path)
    return manifest


def check_hand_built_crcs(checker, library):
    """fdk-aac's decoder must reject exactly the hand-built ADTS frames whose CRC was written wrong."""
    expected = {"crc-mono.aac": [], "crc-mono-damaged.aac": [5], "crc-blocks.aac": [], "crc-blocks-damaged.aac": [10], "crc-stereo.aac": [],
                "crc-stereo-damaged.aac": [3], "crc-short-element.aac": []}
    for name, errors in expected.items():
        found = fdk_tool.crc_errors(checker, library, ROOT / "aac" / "adts" / name)
        if found != errors:
            sys.exit(f"fdk-aac rejects access units {found} of aac/adts/{name} for their CRC, expected {errors}")
    print("fdk-aac's decoder confirms the hand-built ADTS CRCs.")


def rewrite_manifests(names, entries_only):
    """Rewrites the manifests of the committed files from their entries above and the tools that read them, without the encoders; fdk-aac's CRC
    verdicts are kept from the manifest. With entries_only no tool is run either: the units, boxes and fields of the committed manifest are kept
    (CI's "fixtures are reproducible" job, which has neither the ffprobe nor the MP4Box the manifests were written with)."""
    for name, extension, command, streams, fields, findings, check in FIXTURES:
        if names and name not in names:
            continue
        path = OUT / (name + extension)
        manifest_path = OUT / (name + ".expected.json")
        old = json.loads(manifest_path.read_text(encoding="utf-8")) if manifest_path.exists() else {}
        if entries_only and not old:
            sys.exit(f"{name}: no committed manifest; write it with --manifests-only")
        manifest = manifest_for(name, path, command, streams, fields, findings, check, None, old if entries_only else None)
        if "fdk_crc_errors" in old:
            manifest["fdk_crc_errors"] = old["fdk_crc_errors"]
        manifest_path.write_text(json.dumps(joint_stereo.apply(manifest_path, manifest), indent=1, ensure_ascii=False) + "\n", encoding="utf-8")


def main(names):
    if names[:1] in (["--manifests-only"], ["--entries-only"]):
        rewrite_manifests(names[1:], names[0] == "--entries-only")
        return
    check_versions()
    selected = [f for f in FIXTURES if (not names or f[0] in names) and f[2][0] not in ("afconvert", "xaacenc", "make_usac_fixtures.py", "make_eld_mps_fixtures.py", "eld_encode", "ezcd")]
    commands = [" ".join(f[2]) for f in selected]
    # FAAC's releases and the other encoders are built only for the fixtures that use them.
    versions = sorted({m for c in commands for m in re.findall(r"\{faa[cm] ([^}]+)\}", c)})
    uses_fdk = any("{fdkaac}" in c for c in commands) or not names
    uses_exhale = any("{exhale}" in c for c in commands)
    fdkaac = library = checker = exhale = None
    if uses_fdk:
        fdkaac, library, checker = fdk_tool.build()
        check_hand_built_crcs(checker, library)
    if uses_exhale:
        exhale = exhale_tool.build()
    faacs = {version: faac_tool.build(version) for version in versions}
    OUT.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory() as directory:
        temp = pathlib.Path(directory)
        stereo = temp / "tone.wav"
        mono = temp / "mono.wav"
        mono48 = temp / "mono48.wav"
        write_tone(stereo, 2)
        write_tone(mono, 1)
        write_tone(mono48, 1, 48000)
        mix = temp / "mix.wav"
        write_mix(mix)
        six = temp / "six.wav"
        write_surround(six)
        eight = temp / "eight.wav"
        write_surround(eight, 8)
        pink_equal = temp / "pink-equal.wav"
        pink_side = temp / "pink-side-12-db.wav"
        write_pink(pink_equal, -20.0)
        write_pink(pink_side, -32.0)
        chapters = temp / "chapters.txt"
        chapters.write_text("00:00:00.000\tIntro\n00:00:00.500\tMiddle\n00:00:01.000\tOutro\n", encoding="utf-8")
        silent_lead = temp / "silent-lead.wav"
        write_silent_lead(silent_lead)
        speech_signal = temp / "speech.wav"
        speech(speech_signal, 3)
        for name, extension, command, streams, fields, findings, check in selected:
            path = OUT / (name + extension)
            values = {"in": str(stereo), "mono": str(mono), "mono48": str(mono48), "six": str(six), "eight": str(eight), "mix": str(mix), "silent_lead": str(silent_lead), "speech": str(speech_signal), "chapters": str(chapters), "pink_equal": str(pink_equal), "pink_side": str(pink_side), "out": str(path), "fdkaac": str(fdkaac),
                      "exhale": str(exhale), "faacs": faacs, "checker": checker, "library": library}
            # FAAC refuses to overwrite its output.
            path.unlink(missing_ok=True)
            run(command, values, library)
            manifest = manifest_for(name, path, command, streams, fields, findings, check, values)
            (OUT / (name + ".expected.json")).write_text(json.dumps(joint_stereo.apply(path, manifest), indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
            print(f"{path.name}: {len(manifest['units'])} access units")
    for tool in (fdkaac and fdkaac.parents[1], exhale and exhale.parents[1], *(binary.parent for binary in faacs.values())):
        if tool:
            shutil.rmtree(tool, ignore_errors=True)


if __name__ == "__main__":
    main(sys.argv[1:])
