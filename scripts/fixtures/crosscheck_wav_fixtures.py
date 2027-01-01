#!/usr/bin/env python3
"""Checks the WAV and AIFF fixtures' manifests against independent tools.

For every manifest in tests/fixtures/wav and tests/fixtures/aiff (make_external_wav_fixtures.py, make_wav_fixtures.py, make_external_aiff_fixtures.py,
make_aiff_fixtures.py), on the fixtures whose manifest lists no finding or only findings the parsers raise as information (a file the specifications
accept, with a note: a coding the analyzer has no parser for, a fact chunk it would want; a damaged file is read differently by every tool, and its
manifest rests on the model's reading of the specifications, docs/development.md):

- FFmpeg 8.0.1 (ffprobe, built with the wav, w64 and spdif demuxers): the codec (as FFMPEG_CODECS maps the manifest's), the sample rate, the channels
  and the duration; the bits per sample of the linear codings; for a file whose data FFmpeg routes to a codec (MPEG audio, AC-3, E-AC-3, DTS) the
  codec's name, sample rate and channels. For IEC 61937 bursts in the samples: the duration, which is the bursts times the repetition period over the
  link rate, and, where FFmpeg finds the bursts (AC-3 and DTS), the codec, sample rate and channels.
  For an AIFF file with a CHAN chunk the speakers of ffprobe's channel_layout (see ffprobe_speakers).
- FFmpeg 8.0.1 (ffmpeg): the MD5 of the decoded samples against the manifest's pcm.md5 (pcm_model.py), where the analyzer's decoder "pcm" decodes the file:
  `ffmpeg -i f -map 0:a:0 -c:a pcm_<format> -f md5 -`, the format being the canonical layout of the decoder's output (pcm_s8, pcm_s16le, pcm_s24le,
  pcm_s32le, pcm_f32le or pcm_f64le; the A-law and mu-law files as pcm_s16le, the scale of FFmpeg's own expansion), so the 12-bit, 20-in-24, `sowt`, `in24`,
  `raw `, A-law and mu-law cases are compared too.
- MediaInfo 26.01 (mediainfo_tool.py): the audio stream's format (as MEDIAINFO_FORMATS maps the manifest's codec), sample rate, channels, the bit
  depth of the linear codings, the duration and the speakers of ChannelLayout, where it reports them. For IEC 61937 bursts: the format family and the
  duration, where MediaInfo finds the bursts (AC-3, MPEG audio and AAC in some files).

Every skipped check prints its reason. Disagreements fail the run (exit status 1).

    python3 scripts/fixtures/crosscheck_wav_fixtures.py [name ...]
"""

import json
import pathlib
import re
import subprocess
import sys

import mediainfo_tool as mi
import tool_versions

ROOT = pathlib.Path(__file__).resolve().parents[2]
DIRECTORIES = [ROOT / "tests" / "fixtures" / "wav", ROOT / "tests" / "fixtures" / "aiff"]
SOURCES = [ROOT / "src" / "Encspect.Formats.Wav", ROOT / "src" / "Encspect.Formats.Aiff"]
SKIPS = {}


def information_codes():
    """The finding codes the parsers raise only as information (never as a warning or an error): the sources are read, so a code whose severity
    changes leaves or joins the compared fixtures with the change."""
    severities = {}
    for directory in SOURCES:
        for path in directory.glob("*.cs"):
            for severity, code in re.findall(r'Severity\.(Info|Warning|Error),\s*"((?:wav|aiff)\.[a-z0-9-]+)"', path.read_text(encoding="utf-8")):
                severities.setdefault(code, set()).add(severity)
    return {code for code, found in severities.items() if found == {"Info"}}

# The manifest's codec -> the codec_name values ffprobe gives, by byte order and sample width where the manifest does not say them.
FFMPEG_CODECS = {
    "A-law": {"pcm_alaw"},
    "Mu-law": {"pcm_mulaw"},
    "Microsoft ADPCM": {"adpcm_ms"},
    "IMA ADPCM": {"adpcm_ima_wav", "adpcm_ima_qt"},
    "GSM 6.10": {"gsm_ms", "gsm"},
    "MACE 3-to-1": {"mace3"},
    "MACE 6-to-1": {"mace6"},
}

# The manifest's codec -> MediaInfo's Format. MediaInfo names every AIFF sample coding "PCM", and the A-law and mu-law WAVE tags "ADPCM"
# (MediaInfoLib's Riff_Format_Tag table); the others it names as the manifest does.
MEDIAINFO_FORMATS = {
    "PCM": {"PCM"},
    "PCM (floating-point)": {"PCM"},
    "A-law": {"ADPCM", "PCM"},
    "Mu-law": {"ADPCM", "PCM"},
    "Microsoft ADPCM": {"ADPCM"},
    "IMA ADPCM": {"ADPCM"},
    "GSM 6.10": {"GSM 6.10"},
}

# FFmpeg's channel layout names (ffmpeg-utils, "Channel Layout") for the layouts the CHAN fixtures produce, as the speakers in the project's terms.
FFMPEG_SPEAKERS = {"FL": "front left", "FR": "front right", "FC": "front center", "LFE": "LFE", "BL": "back left", "BR": "back right", "BC": "back center",
                   "SL": "side left", "SR": "side right", "FLC": "front left of center", "FRC": "front right of center", "UNK": "discrete"}
FFMPEG_LAYOUTS = {
    "mono": "FC", "stereo": "FL+FR", "2.1": "FL+FR+LFE", "3.0": "FL+FR+FC", "4.0": "FL+FR+FC+BC", "quad": "FL+FR+BL+BR", "quad(side)": "FL+FR+SL+SR",
    "5.0": "FL+FR+FC+BL+BR", "5.0(side)": "FL+FR+FC+SL+SR", "5.1": "FL+FR+FC+LFE+BL+BR", "5.1(side)": "FL+FR+FC+LFE+SL+SR", "6.0": "FL+FR+FC+BC+SL+SR",
    "hexagonal": "FL+FR+FC+BL+BR+BC", "6.1": "FL+FR+FC+LFE+BC+SL+SR", "7.0": "FL+FR+FC+BL+BR+SL+SR", "7.1": "FL+FR+FC+LFE+BL+BR+SL+SR",
}


def ffprobe_speakers(layout):
    """(speakers, is_ordered) of ffprobe's channel_layout: "5.1(side)" is a named layout, whose order is FFmpeg's and not the file's, and "8 channels
    (FL+FR+...)" lists the channels in the file's order; None for a layout this table does not hold (unknown)."""
    match = re.fullmatch(r"\d+ channels \((.*)\)", layout or "")
    names = match.group(1) if match else FFMPEG_LAYOUTS.get(layout or "")
    if names is None or any(n not in FFMPEG_SPEAKERS for n in names.split("+")):
        return None
    return [FFMPEG_SPEAKERS[n] for n in names.split("+")], bool(match)


def surround_normalized(speakers):
    """The speakers with the surround pair named alike: this project (Speaker) calls the only surround pair of a layout the back pair, FFmpeg's
    5.1 and 5.1(side) differ in what the same channels are called, and the pair is the same two channels."""
    if ("back left" in speakers) != ("side left" in speakers):
        return ["surround left" if s in ("back left", "side left") else "surround right" if s in ("back right", "side right") else s for s in speakers]
    return list(speakers)


# IEC 61937 bursts: the codec_name ffprobe gives the data types its WAVE demuxer finds, by the codec the manifest routes to; the data type's name -> the
# Format MediaInfo gives when it finds them.
IEC_FFPROBE = {"ac-3": "ac3", "dts": "dts"}
IEC_MEDIAINFO_FORMATS = {"AC-3": {"AC-3"}, "E-AC-3": set(), "MPEG": {"MPEG Audio"}, "AAC": {"AAC"}}


def iec_family(name):
    """The family of a data type's name for IEC_MEDIAINFO_FORMATS."""
    if name.startswith("MPEG") and "AAC" in name:
        return "AAC"
    if name.startswith("MPEG"):
        return "MPEG"
    return name if name in IEC_MEDIAINFO_FORMATS else None


# The manifest's stream "routed": the codec FFmpeg reads from the data chunk is not in the manifest, so only its presence is compared.
ROUTED_FORMATS = {"mp3", "mp2", "ac3", "eac3", "dts", "wmav1", "wmav2", "wmapro", "wmalossless", "wmavoice"}


# {fixture: {field: reason}}: a tool's own reading of a field on a fixture, with the evidence. The field must still differ from the manifest, so
# the list stays current.
EXPLAINED = {
    "wav/built-mp3pro-in-mpeglayer3": {"ffprobe sample_rate": "the stream is mp3PRO, whose rate the analyzer gives as the decoded rate (the band replication doubles the Layer III core's 22,050 Hz, docs/formats/mpeg-audio.md); ffprobe 8.0.1 gives the core's rate (observed), and the format chunk states the decoded rate",
                                       "MediaInfo SamplingRate": "the stream is mp3PRO, whose rate the analyzer gives as the decoded rate (the band replication doubles the Layer III core's 22,050 Hz, docs/formats/mpeg-audio.md); MediaInfo gives the core's rate (observed), and the format chunk states the decoded rate"},
    "wav/built-wavl-list-without-fact": {"ffprobe audio stream": "FFmpeg 6.1.1 and 8.0.1 stop with \"no 'data' tag found\": ffmpeg looks for a data chunk at the top level and does not enter a wavl list", "ffmpeg decoded MD5": "FFmpeg 6.1.1 and 8.0.1 stop with \"no 'data' tag found\": ffmpeg looks for a data chunk at the top level and does not enter a wavl list"},
    "wav/built-wavl-list-8-bit": {"ffprobe audio stream": "FFmpeg 6.1.1 and 8.0.1 stop with \"no 'data' tag found\": ffmpeg looks for a data chunk at the top level and does not enter a wavl list", "ffmpeg decoded MD5": "FFmpeg 6.1.1 and 8.0.1 stop with \"no 'data' tag found\": ffmpeg looks for a data chunk at the top level and does not enter a wavl list"},
    "wav/built-wavl-list-a-law": {"ffprobe audio stream": "FFmpeg 6.1.1 and 8.0.1 stop with \"no 'data' tag found\": ffmpeg looks for a data chunk at the top level and does not enter a wavl list", "ffmpeg decoded MD5": "FFmpeg 6.1.1 and 8.0.1 stop with \"no 'data' tag found\": ffmpeg looks for a data chunk at the top level and does not enter a wavl list"},
    "wav/built-chunk-limit-wavl-after": {"ffprobe audio stream": "FFmpeg 6.1.1 and 8.0.1 stop with \"no 'data' tag found\": ffmpeg looks for a data chunk at the top level and does not enter a wavl list", "ffmpeg decoded MD5": "FFmpeg 6.1.1 and 8.0.1 stop with \"no 'data' tag found\": ffmpeg looks for a data chunk at the top level and does not enter a wavl list"},
    "wav/built-pcm-64-bit-big-endian": {"MediaInfo audio stream": "MediaInfo 26.01 reads no audio stream in a RIFX file of 64-bit samples (observed)", "ffmpeg decoded MD5": "FFmpeg 8.0.1 names the stream pcm_s64le although the file is RIFX: it reads the big-endian samples as little-endian (ffprobe codec_name), so its output differs; the analyzer takes the top 32 bits of the big-endian samples"},
    "wav/built-w64-chunk-limit-format-after": {"MediaInfo audio stream": "MediaInfo 26.01 reads no audio stream in a Wave64 file with 5,000 chunks before its fmt chunk (observed)"},
    "wav/built-b-format-pcm-4ch": {"MediaInfo Format": "MediaInfo 26.01 names the format of an Ambisonic B-format sub-format Extensible (observed); the analyzer names the PCM the sub-format stands for"},
    "wav/built-b-format-float-4ch": {"MediaInfo Format": "MediaInfo 26.01 names the format of an Ambisonic B-format sub-format Extensible (observed); the analyzer names the floating-point PCM the sub-format stands for"},
    "wav/built-b-format-pcm-3ch-horizontal": {"MediaInfo Format": "MediaInfo 26.01 names the format of an Ambisonic B-format sub-format Extensible (observed); the analyzer names the PCM the sub-format stands for"},
    "wav/built-b-format-pcm-6ch-second-order": {"MediaInfo Format": "MediaInfo 26.01 names the format of an Ambisonic B-format sub-format Extensible (observed); the analyzer names the PCM the sub-format stands for"},
    "wav/built-b-format-pcm-7ch": {"MediaInfo Format": "MediaInfo 26.01 names the format of an Ambisonic B-format sub-format Extensible (observed); the analyzer names the PCM the sub-format stands for"},
    "aiff/built-aifc-42ni": {"ffprobe audio stream": "FFmpeg 8.0.1 knows no compression type 42ni (nor 42n1 or 23ni), so ffprobe reports no audio stream", "ffmpeg decoded MD5": "FFmpeg 8.0.1 knows no compression type 42ni (nor 42n1 or 23ni) and cannot open the file"},
    "aiff/external-libsndfile-42n1-stereo-44100": {"ffprobe audio stream": "FFmpeg 8.0.1 knows no compression type 42n1 (nor 23ni or 42ni), so ffprobe reports no audio stream", "ffmpeg decoded MD5": "FFmpeg 8.0.1 knows no compression type 42n1 and cannot open the file; the manifest's samples are the input's, which the generator checks against the sound data"},
    "aiff/external-libsndfile-23ni-stereo-44100": {"ffprobe audio stream": "FFmpeg 8.0.1 knows no compression type 23ni (nor 42n1 or 42ni), so ffprobe reports no audio stream", "ffmpeg decoded MD5": "FFmpeg 8.0.1 knows no compression type 23ni and cannot open the file; the manifest's samples are the input's, which the generator checks against the sound data"},
    "aiff/built-aifc-in24-enda-little": {"ffmpeg decoded MD5": "FFmpeg 8.0.1 ignores the wave chunk's enda atom (observed: its output is that of the same samples with enda 0, built-aifc-in24-enda-big) and reads in24 as big-endian; the analyzer follows the atom, as Apple's afconvert does (the probe in development.md)"},
    "aiff/built-aifc-in32-enda-little": {"ffmpeg decoded MD5": "FFmpeg 8.0.1 ignores the wave chunk's enda atom and reads in32 as big-endian; the analyzer follows the atom, as Apple's afconvert does (the probe in development.md)"},
    "aiff/built-aifc-name-pad-missing": {"ffmpeg decoded MD5": "FFmpeg 8.0.1 decodes no sample of a Common Chunk whose compression name lacks its pad byte (the md5 of no data), where the analyzer reads the stream the chunk states"},
    "aiff/built-aifc-ace2": {"ffprobe audio stream": "FFmpeg 6.1.1 and 8.0.1 list no ACE2 coding (it has MACE 3:1 and 6:1 only) and ffprobe reports no audio stream"},
    "aiff/built-aifc-ace8": {"ffprobe audio stream": "FFmpeg 6.1.1 and 8.0.1 list no ACE8 coding (it has MACE 3:1 and 6:1 only) and ffprobe reports no audio stream",
                            "MediaInfo Duration": "MediaInfo takes the Common Chunk's frame count of compressed sample frames for a count of sample frames"},
    "aiff/built-aifc-gsm": {"ffprobe channels": "FFmpeg's GSM decoder is mono whatever the Common Chunk states",
                           "ffprobe duration": "ffmpeg takes the Common Chunk's count for blocks of 160 samples (33 bytes) for GSM; no source read says what that count counts, so the analyzer states no length",
                           "MediaInfo Duration": "MediaInfo takes the Common Chunk's frame count for a count of sample frames; no source read says what it counts for GSM, so the analyzer states no length"},
    "aiff/built-aifc-mac3": {"MediaInfo Duration": "MediaInfo takes the Common Chunk's frame count of compressed sample frames for a count of sample frames"},
    "aiff/built-aifc-mac6": {"MediaInfo Duration": "MediaInfo takes the Common Chunk's frame count of compressed sample frames for a count of sample frames"},
    "aiff/built-aifc-unknown-type": {"ffprobe audio stream": "FFmpeg 6.1.1 and 8.0.1 refuse a compression type they do not know (\"unknown or unsupported codec tag\") and ffprobe reports no audio stream"},
    "wav/built-extensible-ebu-mask": {"MediaInfo ChannelLayout": "MediaInfo lists the two speakers of the mask and none of the discrete channels the mask leaves over"},
    "wav/built-leading-id3v2": {"MediaInfo audio stream": "MediaInfo does not find the RIFF header behind a leading ID3v2 tag and reports no audio stream"},
    "aiff/built-leading-id3v2": {"MediaInfo audio stream": "MediaInfo does not find the FORM header behind a leading ID3v2 tag and reports no audio stream"},
    "wav/built-pcm-24-bit-extensible-in-32": {"ffmpeg decoded MD5": "FFmpeg reads the samples as pcm_f24le (see ffprobe codec), a coding that is not the signed 24-bit integers the file states", "ffprobe codec": "FFmpeg 6.1.1 and 8.0.1 read 24 valid bits in a 32-bit block as pcm_f24le (wavdec.c, wav_read_header: a pcm_s24le coding whose block align is 4 bytes for each channel)",
                                             "ffprobe bits": "ffprobe gives that coding a width of 32 bits"},
    "wav/built-dts-format-tag-0008": {"ffprobe codec": "FFmpeg 6.1.1 and 8.0.1 name no codec for the format tag 0x0008 (it maps only 0x2001 to DTS), so ffprobe gives the stream no codec_name"},
    "wav/built-extensible-mask-fewer": {"MediaInfo ChannelLayout": "MediaInfo lists the two speakers of the mask and none of the discrete channels the mask leaves over"},
    "wav/built-extensible-mask-mismatch": {"MediaInfo ChannelLayout": "MediaInfo lists all six speakers of the mask for two channels; Microsoft's rule ignores the extra, most significant bits"},
    "wav/built-extensible-samples-per-block": {"ffprobe audio stream": "FFmpeg 6.1.1 and 8.0.1 cannot open the IMA ADPCM decoder for an extensible header with a container size of 0: \"unspecified number of channels\""},
    "wav/built-rf64-table": {"ffmpeg decoded MD5": "FFmpeg 6.1.1 and 8.0.1 cannot open the file (see ffprobe audio stream), so they decode nothing", "ffprobe audio stream": "FFmpeg 6.1.1 and 8.0.1 stop with \"Cannot allocate memory\": the bext chunk of the fixture has the size 0xFFFFFFFF, which its ds64 table resolves, and wavdec.c reads the 32-bit size (wav_parse_bext_tag allocates the coding history by it) and takes only the data size from the ds64 chunk"},
    "wav/built-riffx-pcm-16": {"MediaInfo audio stream": "MediaInfo reports no audio stream for a big-endian RIFX file",
                               "ffmpeg decoded MD5": "FFmpeg 6.1.1 and 8.0.1 read the samples of a RIFX file as little-endian (ffprobe reports pcm_s16le); the analyzer reads them big-endian, as the file states (observed)"},
    "wav/built-wavl-list": {"ffprobe audio stream": "FFmpeg 6.1.1 and 8.0.1 stop with \"no 'data' tag found\": ffmpeg looks for a data chunk at the top level and does not enter a wavl list", "ffmpeg decoded MD5": "FFmpeg 6.1.1 and 8.0.1 stop with \"no 'data' tag found\": ffmpeg looks for a data chunk at the top level and does not enter a wavl list"},
    "wav/built-bw64-table": {"ffmpeg decoded MD5": "FFmpeg 8.0.1 stops with \"no 'data' tag found\" (see ffprobe audio stream), so it decodes nothing", "ffprobe audio stream": "FFmpeg 8.0.1 stops with \"no 'data' tag found\": the axml chunk of the fixture has the size 0xFFFFFFFF, which its ds64 table resolves, and wavdec.c takes the 32-bit size and skips past the end of the file (as for built-rf64-table)"},
    "wav/built-w64-unknown-chunks": {"ffmpeg decoded MD5": "FFmpeg 8.0.1 refuses the file (see ffprobe audio stream), so it decodes nothing", "ffprobe audio stream": "FFmpeg 8.0.1 refuses a Wave64 file with a chunk of no data (the chunk 'zz  ' of size 24): \"Invalid data found when processing input\" (observed: the same file without that chunk, and with chunks of 3, 5 and 9 bytes or a LIST, is read)"},
    "wav/external-w64-adpcm-ima": {"ffmpeg decoded MD5": "FFmpeg 8.0.1 rounds each IMA ADPCM step difference as ((2 * code + 1) * step) >> 3; the analyzer adds the series of the IMA recommendation (the result sox gives, see crosscheck_adpcm_gsm_pcm.py), so the samples differ", "MediaInfo Duration": "MediaInfo gives 0.706 s for 0.25 s of audio: it does not use the fact chunk of a Wave64 file (observed)"},
    "wav/built-w64-fact-ima-adpcm": {"MediaInfo Duration": "MediaInfo does not use the fact chunk of a Wave64 file (observed, as for external-w64-adpcm-ima)"},
    "wav/external-w64-pcm-u8-mono-8000": {"MediaInfo Duration": "MediaInfo's duration of a Wave64 file is 24 samples too long for 8-bit mono (0.253 s for 2,000 samples at 8,000 Hz): it counts the 24 bytes of the data chunk's header (observed)"},
    "wav/external-w64-alaw-mono-8000": {"MediaInfo Duration": "MediaInfo's duration of a Wave64 file is 24 samples too long for 8-bit mono (0.253 s for 2,000 samples at 8,000 Hz): it counts the 24 bytes of the data chunk's header (observed)"},
    "wav/built-w64-pcm-8-bit-mono-odd": {"MediaInfo Duration": "MediaInfo's duration of a Wave64 file counts the bytes of the data chunk's header too (observed, as for external-w64-pcm-u8-mono-8000)"},
    "wav/built-pcm-with-late-dts": {k: "MediaInfo looks for DTS further into the samples than a core frame is long and reports the frames after 20,000 bytes of tone as the format; the analyzer reads the samples as the PCM the fmt chunk describes" for k in ("MediaInfo Format", "MediaInfo SamplingRate", "MediaInfo BitDepth")},
    "wav/built-iec61937-ac3-after-silence": {"ffprobe duration": "ffprobe's duration is that of the whole data chunk, the silence before the first burst included; the analyzer times the bursts",
                                            "MediaInfo Duration": "MediaInfo's duration is that of the whole data chunk, the silence before the first burst included; the analyzer times the bursts"},
    "wav/built-iec61937-ac3-pause-bursts": {"ffprobe duration": "ffprobe's duration is that of the whole data chunk, the pause bursts included; the analyzer times the bursts of the stream",
                                           "MediaInfo Duration": "MediaInfo's duration is that of the whole data chunk, the pause bursts included; the analyzer times the bursts of the stream"},
    "wav/built-iec61937-ac3-leading-pause-bursts": {"ffprobe duration": "ffprobe's duration is that of the whole data chunk, the pause bursts before the first burst included; the analyzer times the bursts of the stream"},
    "wav/built-iec61937-ac3-pause-gap": {"ffprobe duration": "ffprobe's duration is that of the whole data chunk, the pause bursts included; the analyzer times the bursts of the stream",
                                         "MediaInfo Duration": "MediaInfo's duration is that of the whole data chunk, the pause bursts included; the analyzer times the bursts of the stream"},
    "wav/built-iec61937-ac3-silence-between": {"ffprobe duration": "ffprobe's duration is that of the whole data chunk, the silent periods included; the analyzer times the bursts",
                                              "MediaInfo Duration": "MediaInfo's duration is that of the whole data chunk, the silent periods included; the analyzer times the bursts"},
    "wav/built-iec61937-ac3-fmt-tag-0092": {"ffprobe codec": "ffprobe gives the format tag 0x0092 no codec_name (it finds the bursts, whose duration it reads)"},
    "wav/built-iec61937-in-24-bits": {"ffmpeg decoded MD5": "FFmpeg decodes the AC-3 stream it finds in the data (see ffprobe codec); the analyzer decodes the 24-bit samples the fmt chunk states", "ffprobe codec": "ffprobe's WAVE demuxer looks for IEC 61937 bursts at the start of the data whatever the fmt chunk states (24 bits here) and finds AC-3; the analyzer takes only 16-bit stereo PCM for a carrier"},
    "wav/built-iec61937-in-mono": {"ffmpeg decoded MD5": "FFmpeg decodes the AC-3 stream it finds in the data (see ffprobe codec); the analyzer decodes the one channel the fmt chunk states", "ffprobe codec": "ffprobe's WAVE demuxer looks for IEC 61937 bursts at the start of the data whatever the fmt chunk states (one channel here) and finds AC-3; the analyzer takes only 16-bit stereo PCM for a carrier",
                                  "ffprobe channels": "ffprobe gives the AC-3 stream its two channels, not the fmt chunk's one"},
    "wav/built-iec61937-in-rifx": {"ffmpeg decoded MD5": "FFmpeg decodes the AC-3 stream it finds in the data (see ffprobe codec); the analyzer decodes the big-endian samples the file states", "ffprobe codec": "ffprobe's WAVE demuxer finds the bursts in the data of a RIFX file, which are little-endian samples there and no big-endian ones; the analyzer takes only little-endian PCM for a carrier",
                                  "MediaInfo Format": "MediaInfo finds the bursts in the data of a RIFX file too (observed)",
                                  "MediaInfo Duration": "MediaInfo's duration for this RIFX file is 1.248 s for 0.16 s of data (observed)"},
    "wav/built-iec61937-payload-too-long-at-start": {"ffmpeg decoded MD5": "FFmpeg takes the first burst alone for AC-3 (see ffprobe codec) and decodes nothing from it; the analyzer decodes the samples the fmt chunk states", "ffprobe codec": "ffprobe takes the first burst alone for AC-3, whatever its length code states (the analyzer needs a chain of three bursts that fit their period)",
                                                    "MediaInfo Format": "MediaInfo takes the first burst alone for AC-3, whatever its length code states"},
    "wav/built-iec61937-sync-word-alone": {"MediaInfo Format": "MediaInfo takes the sync words and a burst-info at the start for AC-3; the analyzer needs a chain of three bursts",
                                          "MediaInfo SamplingRate": "MediaInfo reports no rate for that AC-3 stream",
                                          "MediaInfo Channels": "MediaInfo reports no channels for that AC-3 stream"},
    "wav/built-iec61937-two-bursts": {"MediaInfo Format": "MediaInfo takes two bursts at the start for an AC-3 stream; the analyzer needs a chain of three"},
    "aiff/built-chan-descriptions-rear-labels": {"ffprobe channel_layout": "ffprobe 8.0.1 gives the channel labels 33 and 34 (RearSurroundLeft and RearSurroundRight) no speaker (UNK); the Core Audio Format Specification lists them"},
    "aiff/built-aifc-ima4": {"MediaInfo Duration": "MediaInfo takes the Common Chunk's frame count of packets for a count of sample frames"},
    "aiff/built-block-aligned": {"ffmpeg decoded MD5": "FFmpeg decodes all 512 bytes of the sound data; the analyzer decodes the 50 sample frames the Common Chunk states"},
    "aiff/built-sound-data-extra": {"ffmpeg decoded MD5": "FFmpeg decodes all the bytes of the sound data; the analyzer decodes the sample frames the Common Chunk states"},
    "wav/built-pcm-40-bit": {"ffprobe codec": "FFmpeg 6.1.1 gives PCM samples of 40 bits no codec_name (it maps 8, 16, 24, 32 and 64 bits); the analyzer names the coding PCM and refuses to decode integers of 40 bits, which are none of the widths it reads (8, 16, 24, 32 and 64)"},
    "aiff/built-aifc-sowt-24-bit": {"ffprobe bits": "FFmpeg 6.1.1 reads sowt as 16-bit (see ffmpeg decoded MD5)", "ffmpeg decoded MD5": "FFmpeg 6.1.1 reads sowt as 16-bit little-endian whatever the sample size (aiff.c maps sowt to pcm_s16le); the analyzer reads the 24 bits the Common Chunk states"},
    "aiff/built-aifc-sowt-32-bit": {"ffprobe bits": "FFmpeg 6.1.1 reads sowt as 16-bit (see ffmpeg decoded MD5)", "ffmpeg decoded MD5": "FFmpeg 6.1.1 reads sowt as 16-bit little-endian whatever the sample size (aiff.c maps sowt to pcm_s16le); the analyzer reads the 32 bits the Common Chunk states"},
    "wav/built-gsm-610-fact-missing": {"ffmpeg decoded MD5": "FFmpeg 8.0.1's native GSM 6.10 decoder differs from libgsm 1.0.22 on frames of noise; the analyzer follows libgsm (see crosscheck_adpcm_gsm_pcm.py)"},
    "wav/built-gsm-610-random-cut-block": {"ffmpeg decoded MD5": "FFmpeg 8.0.1's native GSM 6.10 decoder differs from libgsm 1.0.22 on frames of noise; the analyzer follows libgsm (see crosscheck_adpcm_gsm_pcm.py)"},
    "wav/built-gsm-610-random": {"ffmpeg decoded MD5": "FFmpeg 8.0.1's native GSM 6.10 decoder differs from libgsm 1.0.22 on frames of noise; the analyzer follows libgsm (see crosscheck_adpcm_gsm_pcm.py)"},
    "wav/external-gsm-ms-noise-8000": {"ffmpeg decoded MD5": "FFmpeg 8.0.1's native GSM 6.10 decoder differs from libgsm 1.0.22 on frames of noise; the analyzer follows libgsm (see crosscheck_adpcm_gsm_pcm.py)"},
    "wav/built-ima-adpcm-random-mono-cut-block": {"ffmpeg decoded MD5": "FFmpeg 8.0.1 rounds each IMA ADPCM step difference as ((2 * code + 1) * step) >> 3; the analyzer adds the series of the IMA recommendation (the result sox gives, see crosscheck_adpcm_gsm_pcm.py), so the samples differ"},
    "wav/built-ima-adpcm-random-stereo": {"ffmpeg decoded MD5": "FFmpeg 8.0.1 rounds each IMA ADPCM step difference as ((2 * code + 1) * step) >> 3; the analyzer adds the series of the IMA recommendation (the result sox gives, see crosscheck_adpcm_gsm_pcm.py), so the samples differ"},
    "wav/built-ima-adpcm-three-channels": {"ffprobe audio stream": "FFmpeg 8.0.1 refuses IMA ADPCM with three channels (\"Invalid number of channels\") and ffprobe reports no audio stream", "ffmpeg decoded MD5": "FFmpeg 8.0.1 refuses IMA ADPCM with three channels (see ffprobe audio stream), so it decodes nothing"},
    "wav/built-ms-adpcm-fact-missing": {"ffprobe duration": "ffprobe estimates the duration of Microsoft ADPCM without a fact chunk from the data size (the average bytes per second); the analyzer counts the samples the blocks hold"},
    "wav/built-ms-adpcm-random-stereo": {"ffprobe duration": "ffprobe's duration is that of all the blocks of the data chunk; the analyzer cuts it to the samples the fact chunk states"},
    "wav/external-adpcm-ima-noise-mono-22050": {"ffmpeg decoded MD5": "FFmpeg 8.0.1 rounds each IMA ADPCM step difference as ((2 * code + 1) * step) >> 3; the analyzer adds the series of the IMA recommendation (the result sox gives, see crosscheck_adpcm_gsm_pcm.py), so the samples differ"},
    "wav/external-adpcm-ima-noise-stereo-8000": {"ffmpeg decoded MD5": "FFmpeg 8.0.1 rounds each IMA ADPCM step difference as ((2 * code + 1) * step) >> 3; the analyzer adds the series of the IMA recommendation (the result sox gives, see crosscheck_adpcm_gsm_pcm.py), so the samples differ", "ffprobe duration": "ffprobe's duration is that of all the blocks of the data chunk; the analyzer cuts it to the samples the fact chunk states"},
    "wav/external-adpcm-ima": {"ffmpeg decoded MD5": "FFmpeg 8.0.1 rounds each IMA ADPCM step difference as ((2 * code + 1) * step) >> 3; the analyzer adds the series of the IMA recommendation (the result sox gives, see crosscheck_adpcm_gsm_pcm.py), so the samples differ"},
    "wav/external-adpcm-ms-noise-stereo-8000": {"ffprobe duration": "ffprobe's duration is that of all the blocks of the data chunk; the analyzer cuts it to the samples the fact chunk states"},
    "aiff/built-aifc-gsm-bad-magic": {"MediaInfo Duration": "MediaInfo takes the Common Chunk's frame count of compressed sample frames for a count of sample frames", "ffmpeg decoded MD5": "FFmpeg 8.0.1's native GSM 6.10 decoder differs from libgsm 1.0.22 on frames of noise; the analyzer follows libgsm (see crosscheck_adpcm_gsm_pcm.py) (and a frame without its magic is lost in the analyzer, decoded by FFmpeg)"},
    "aiff/built-aifc-gsm-random-mono": {"MediaInfo Duration": "MediaInfo takes the Common Chunk's frame count of compressed sample frames for a count of sample frames", "ffmpeg decoded MD5": "FFmpeg 8.0.1's native GSM 6.10 decoder differs from libgsm 1.0.22 on frames of noise; the analyzer follows libgsm (see crosscheck_adpcm_gsm_pcm.py)"},
    "aiff/built-aifc-ima4-count-short": {"MediaInfo Duration": "MediaInfo takes the Common Chunk's frame count of packets for a count of sample frames"},
    "aiff/built-aifc-ima4-random-mono": {"MediaInfo Duration": "MediaInfo takes the Common Chunk's frame count of packets for a count of sample frames"},
    "aiff/built-aifc-ima4-random-stereo": {"MediaInfo Duration": "MediaInfo takes the Common Chunk's frame count of packets for a count of sample frames"},
    "aiff/external-ima4-noise-mono-22050": {"MediaInfo Duration": "MediaInfo takes the Common Chunk's frame count of packets for a count of sample frames", "ffmpeg decoded MD5": "FFmpeg 8.0.1 carries the predictor from one ima4 packet to the next; the analyzer resets it from each packet's header as Apple's coding does, so the samples differ"},
    "aiff/external-ima4-noise-stereo-8000": {"MediaInfo Duration": "MediaInfo takes the Common Chunk's frame count of packets for a count of sample frames", "ffmpeg decoded MD5": "FFmpeg 8.0.1 carries the predictor from one ima4 packet to the next; the analyzer resets it from each packet's header as Apple's coding does, so the samples differ"},
    "aiff/external-ima4-stereo-44100": {"MediaInfo Duration": "MediaInfo takes the Common Chunk's frame count of packets for a count of sample frames", "ffmpeg decoded MD5": "FFmpeg 8.0.1 carries the predictor from one ima4 packet to the next; the analyzer resets it from each packet's header as Apple's coding does, so the samples differ"},
}
USED = set()


def skip(name, check, reason):
    SKIPS.setdefault((check, reason), []).append(name)


def differs(name, field, found, expected, problems, detail=None):
    """Records a disagreement unless the fixture's difference in the field is explained, in which case the tool must still differ."""
    reason = EXPLAINED.get(name, {}).get(field)
    if reason is not None:
        USED.add((name, field))
        if found == expected:
            problems.append(f"{field} now agrees ({found!r}); drop it from the explained differences")
        else:
            skip(name, field, reason)
        return
    if found != expected:
        problems.append(detail or f"{field} is {found!r}, the manifest {expected!r}")


def find(manifest):
    stem = manifest.name[:-len(".expected.json")]
    return next(p for p in manifest.parent.glob(stem + ".*") if not p.name.endswith(".json") and p.name[:-len(p.suffix)] == stem)


def ffprobe_codec_ok(stream, codec):
    name = stream.get("codec_name", "")
    if codec == "PCM":
        return name.startswith("pcm_s") or name.startswith("pcm_u")
    if codec == "PCM (floating-point)":
        return name.startswith("pcm_f")
    return name in FFMPEG_CODECS.get(codec, set())


def check_ffprobe(name, manifest, path, problems):
    probe = subprocess.run(["ffprobe", "-v", "error", "-show_streams", "-show_format", "-of", "json", str(path)], capture_output=True)
    try:
        document = json.loads(probe.stdout or b"{}")
    except json.JSONDecodeError:
        document = {}
    stream = next((s for s in document.get("streams", []) if s.get("codec_type") == "audio"), None)
    expected = manifest["stream"]
    differs(name, "ffprobe audio stream", stream is not None, True, problems, "ffprobe finds no audio stream")
    if stream is None:
        return
    if "iec61937" in manifest:
        check_iec_ffprobe(name, manifest, stream, document, problems)
        return
    if name.startswith("aiff/") and any(c["id"] == "CHAN" for c in manifest["chunks"]) and expected.get("layout"):
        found = ffprobe_speakers(stream.get("channel_layout"))
        if found is None:
            skip(name, "ffprobe channel_layout", f"ffprobe gives no layout this script maps ({stream.get('channel_layout')!r})")
        else:
            speakers, is_ordered = found
            ours = surround_normalized(expected["layout"])
            theirs = surround_normalized(speakers)
            differs(name, "ffprobe channel_layout", ours == theirs if is_ordered else sorted(ours) == sorted(theirs), True, problems,
                    f"ffprobe channel_layout {stream.get('channel_layout')!r} is {theirs}, the manifest {ours}")
    if expected.get("carried"):
        skip(name, "ffprobe stream", "ffprobe reads the PCM carrier: ffmpeg has no probe for a DTS stream written straight into the samples, so the codec, rate and channels are the fmt chunk's")
        return
    differs(name, "ffprobe sample_rate", str(stream.get("sample_rate")), str(expected["sample_rate"]), problems)
    differs(name, "ffprobe channels", stream.get("channels"), expected["channels"], problems)
    if "routed" in expected:
        codec = str(stream.get("codec_name"))
        differs(name, "ffprobe codec", codec in ROUTED_FORMATS, True, problems, f"ffprobe codec_name is {codec}, expected a codec the data chunk is routed to")
        skip(name, "ffprobe duration", "a routed stream's length is the codec parser's, which its own fixtures check")
        return
    if expected["codec"] == "Other":
        skip(name, "ffprobe codec", "the analyzer names no coding for a format tag it does not list")
    else:
        differs(name, "ffprobe codec", ffprobe_codec_ok(stream, expected["codec"]), True, problems,
                f"ffprobe codec_name is {stream.get('codec_name')}, the manifest {expected['codec']}")
    bits = expected["bits"]
    if bits in (8, 16, 24, 32, 64) and expected["codec"] in ("PCM", "PCM (floating-point)"):
        differs(name, "ffprobe bits", int(stream.get("bits_per_sample") or bits), bits, problems)
    elif bits is not None and expected["codec"] in ("PCM", "PCM (floating-point)"):
        skip(name, "ffprobe bits", "the sample width is not a whole number of bytes, which FFmpeg reports as the container's width")
    duration = stream.get("duration") or document.get("format", {}).get("duration")
    if duration is None:
        skip(name, "ffprobe duration", "ffprobe reports no duration")
    else:
        differs(name, "ffprobe duration", abs(float(duration) - expected["duration"]) <= 0.0015, True, problems,
                f"ffprobe duration is {duration}, the manifest {expected['duration']}")


# The encoder FFmpeg writes the canonical layout of a decoded stream with, by the manifest's pcm format and bits.
FFMPEG_CANONICAL = {("integer", 8): "pcm_s8", ("integer", 16): "pcm_s16le", ("integer", 24): "pcm_s24le", ("integer", 32): "pcm_s32le",
                    ("float", 32): "pcm_f32le", ("float", 64): "pcm_f64le"}


def check_ffmpeg_md5(name, manifest, path, problems):
    """The MD5 of the samples FFmpeg decodes against the one pcm_model.py gives, both over the canonical layout of docs/design/decoders.md."""
    pcm = (manifest["stream"] or {}).get("pcm")
    if pcm is None:
        skip(name, "ffmpeg decoded MD5", "the analyzer's decoder takes no samples of this file (not PCM, or a layout it does not describe)")
        return
    if "not_possible" in pcm or pcm["samples"] == 0:
        skip(name, "ffmpeg decoded MD5", "the analyzer decodes no sample of this file (a width it refuses, or no sample frame)")
        return
    run = subprocess.run(["ffmpeg", "-v", "error", "-i", str(path), "-map", "0:a:0", "-c:a", FFMPEG_CANONICAL[(pcm["format"], pcm["bits"])], "-f", "md5", "-"],
                         capture_output=True, text=True, errors="replace")
    found = run.stdout.strip().removeprefix("MD5=")
    differs(name, "ffmpeg decoded MD5", found, pcm["md5"], problems, f"FFmpeg's decoded MD5 is {found or run.stderr.strip()[:120]!r}, the manifest's {pcm['md5']}")


def check_iec_ffprobe(name, manifest, stream, document, problems):
    """Bursts of IEC 61937 in the samples: the length is the bursts' (the carrier's too), and AC-3 and DTS bursts are found by the WAVE demuxer."""
    iec = manifest["iec61937"]
    expected = manifest["stream"]
    duration = stream.get("duration") or document.get("format", {}).get("duration")
    differs(name, "ffprobe duration", duration is not None and abs(float(duration) - iec["duration"]) <= 0.0015, True, problems,
            f"ffprobe duration is {duration}, the bursts' {iec['duration']}")
    codec = expected.get("routed")
    if codec in IEC_FFPROBE:
        differs(name, "ffprobe codec", stream.get("codec_name"), IEC_FFPROBE[codec], problems)
        differs(name, "ffprobe sample_rate", str(stream.get("sample_rate")), str(expected["sample_rate"]), problems)
        differs(name, "ffprobe channels", stream.get("channels"), expected["channels"], problems)
    else:
        skip(name, "ffprobe stream", "ffprobe 8.0.1 finds AC-3 and DTS bursts in a WAVE file and reads the others as the PCM carrier (observed; the layer II file of the low sampling frequency types as mp2 at the content rate)")


def check_iec_mediainfo(name, manifest, audio, problems):
    iec = manifest["iec61937"]
    expected = manifest["stream"]
    family = iec_family(iec["name"])
    found = audio.get("Format")
    if found not in {"AC-3", "MPEG Audio", "AAC"}:
        skip(name, "MediaInfo stream", "MediaInfo reports the PCM carrier for this file (observed: it finds AC-3, MPEG audio and AAC bursts in some files, DTS and E-AC-3 in none)")
        return
    differs(name, "MediaInfo Format", found in IEC_MEDIAINFO_FORMATS.get(family, set()), True, problems, f"MediaInfo Format is {found}, expected one of {sorted(IEC_MEDIAINFO_FORMATS.get(family, set()))}")
    if audio.get("Duration") is not None:
        differs(name, "MediaInfo Duration", abs(float(audio["Duration"]) - iec["duration"]) <= 0.0025, True, problems,
                f"MediaInfo Duration is {audio['Duration']}, the bursts' {iec['duration']}")
    if "routed" in expected:
        differs(name, "MediaInfo SamplingRate", audio.get("SamplingRate"), str(expected["sample_rate"]), problems)
        differs(name, "MediaInfo Channels", audio.get("Channels"), str(expected["channels"]), problems)
    else:
        skip(name, "MediaInfo rate and channels", "the analyzer states neither for bursts of a coding it has no parser for")


def check_mediainfo(name, manifest, path, problems):
    tracks = mi.read_or_problem(path, problems, full=True)
    if tracks is None:
        return
    audio = tracks["Audio"][0] if tracks["Audio"] else None
    differs(name, "MediaInfo audio stream", audio is not None, True, problems, "MediaInfo finds no audio stream")
    if audio is None:
        return
    expected = manifest["stream"]
    if "iec61937" in manifest:
        check_iec_mediainfo(name, manifest, audio, problems)
        return
    differs(name, "MediaInfo SamplingRate", audio.get("SamplingRate"), str(expected["sample_rate"]), problems)
    differs(name, "MediaInfo Channels", audio.get("Channels"), str(expected["channels"]), problems)
    if "routed" in expected:
        skip(name, "MediaInfo format and duration", "a routed stream's coding and length are the codec parser's, which its own fixtures check")
        return
    formats = {"PCM"} if name.startswith("aiff/") else MEDIAINFO_FORMATS.get(expected["codec"])
    if formats is None:
        skip(name, "MediaInfo format", f"{expected['codec']} has no MediaInfo name this script maps")
    else:
        differs(name, "MediaInfo Format", audio.get("Format") in formats, True, problems,
                f"MediaInfo Format is {audio.get('Format')}, expected one of {sorted(formats)} for {expected['codec']}")
    bits = expected["bits"]
    if expected["codec"] in ("PCM", "PCM (floating-point)") and bits is not None:
        if audio.get("BitDepth") is None:
            skip(name, "MediaInfo bit depth", "MediaInfo reports no bit depth")
        else:
            differs(name, "MediaInfo BitDepth", audio.get("BitDepth"), str(bits), problems)
    if audio.get("Duration") is None:
        skip(name, "MediaInfo duration", "MediaInfo reports no duration")
    else:
        differs(name, "MediaInfo Duration", abs(float(audio["Duration"]) - expected["duration"]) <= 0.0025, True, problems,
                f"MediaInfo Duration is {audio['Duration']}, the manifest {expected['duration']}")
    layout = audio.get("ChannelLayout")
    if layout is None:
        skip(name, "MediaInfo channel layout", "MediaInfo reports no channel layout")
    else:
        speakers = mi.speakers(layout)
        if speakers is None:
            skip(name, "MediaInfo channel layout", f"MediaInfo's name '{layout}' is not in the speaker table")
        else:
            differs(name, "MediaInfo ChannelLayout", speakers, mi.normalized(expected["layout"]), problems,
                    f"MediaInfo ChannelLayout {layout!r} is {speakers}, the manifest {mi.normalized(expected['layout'])}")


def main():
    tool_versions.require("ffmpeg", "ffprobe")
    mi.require()
    chosen = set(a for a in sys.argv[1:] if not a.startswith("-"))
    informational = information_codes()
    failures = 0
    checked = 0
    for directory in DIRECTORIES:
        for manifest_path in sorted(directory.glob("*.expected.json")):
            name = f"{directory.name}/{manifest_path.name[:-len('.expected.json')]}"
            if chosen and name not in chosen:
                continue
            manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
            if manifest["stream"] is None or any(finding["code"] not in informational for finding in manifest["findings"]):
                skip(name, "ffprobe and MediaInfo", "the fixture is damaged or unusual, so the tools do not agree on what it holds")
                continue
            path = find(manifest_path)
            problems = []
            check_ffprobe(name, manifest, path, problems)
            check_mediainfo(name, manifest, path, problems)
            check_ffmpeg_md5(name, manifest, path, problems)
            checked += 1
            if problems:
                failures += 1
                print(f"FAIL {name}")
                for problem in problems:
                    print(f"    {problem}")
    if not chosen:
        for name, fields in sorted(EXPLAINED.items()):
            for field in fields:
                if (name, field) not in USED:
                    failures += 1
                    print(f"FAIL {name}: the explained difference in {field} was not compared")
    for (check, reason), names in sorted(SKIPS.items()):
        print(f"skipped {check} for {len(names)} fixtures: {reason}")
    print(f"{checked} fixtures checked, {failures} with disagreements.")
    sys.exit(1 if failures else 0)


if __name__ == "__main__":
    main()
