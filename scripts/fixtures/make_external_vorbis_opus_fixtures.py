#!/usr/bin/env python3
"""Writes the encoder-made Vorbis and Opus fixtures in tests/fixtures/ogg (external-*.ogg, .opus).

oggenc from Ubuntu's vorbis-tools (1.4.2, libvorbis 1.3.7) encodes at several qualities, with
managed bitrate, in mono, stereo and 5.1, and also with aoTuV's libraries of beta 5.7, beta 6.03 and
its 2020 rebuild in their place (aotuv_tool.py), and with Xiph's libvorbis releases 1.0 to 1.2.3 built from source (xiph_tool.py); Rarewares' oggenc2.88 builds on aoTuV b6.03 (2020)
and on Lancer, run under Wine, write their own vendor strings; opusenc from opus-tools (0.2, libopus 1.4) at several
bitrates, in hard CBR and constrained VBR, mono, stereo and 5.1, with speech tuning and other
frame sizes; ffmpeg encodes with libvorbis and libopus (also in the ambisonic mapping family 2)
and with its native vorbis and opus encoders. The inputs are deterministic signals written here:
two tones under a slow tremolo with a click train and a quarter second of silence, so block
switching, VBR and the encoders' speech and music decisions have something to do; and, for the
mode and bandwidth switching of opusenc, varied_signal's mono sources of the project in turn (the
speech of wma_signals.py, the synthetic music of make_measurement_fixtures.py band-limited or not,
pink noise and a tone).

The encoders pick random serial numbers, so the bytes depend on the run; the files are committed,
and --manifests-only recomputes the manifests from them without the encoders. Each manifest has
the parts make_vorbis_opus_fixtures.py describes, worked out by vorbis_opus_model.py from the
file's pages, plus the encoder and its settings and the encoder the analyzer must name.
crosscheck_ogg_fixtures.py confirms them with oggz, ogginfo, opusinfo, ffprobe, oggdec and opusdec.
"""

import json
import math
import pathlib
import random
import shutil
import struct
import subprocess
import sys
import tempfile

import aotuv_tool
import joint_stereo
import make_ogg_fixtures as hand
import make_vorbis_opus_fixtures as hand_vo
import ogg_model as m
import opus_tool
import xiph_tool

OUT = hand.OUT

LIBVORBIS = {"name": "libvorbis 1.3.7", "confidence": "High"}
OLD_LIBVORBIS = {release: {"name": f"libvorbis {release}", "confidence": "High"} for release in ("1.0", "1.0.1", "1.1.0", "1.2.0", "1.2.2", "1.2.3")}
OLD_LIBVORBIS["1.1.2"] = {"name": "libvorbis 1.1.1 or 1.1.2", "confidence": "High"}
# What the analyzer names: the encoder, from the vendor string (libopusenc writes libopus' version into it) or an ENCODER field that is a
# libavcodec encoder ID (ffmpeg writes "Lavc60.31.102 libvorbis" there when it encodes), and the writer, from the ENCODER field of an
# application (opusenc) and a vendor string that is a muxer's version. ffmpeg writes "Lavf60.16.100" as the vendor.
FFMPEG_WRITER = {"name": "FFmpeg (Lavf60.16.100)", "confidence": "Low"}
OPUSENC = {"name": "libopus 1.4", "confidence": "Medium", "writer": {"name": "opusenc 0.2", "confidence": "Low"}}
LIBOPUS_152 = {"name": "libopus 1.5.2", "confidence": "Medium"}
LIBOPUS_161 = {"name": "libopus 1.6.1", "confidence": "Medium"}
FFMPEG_LIBVORBIS = {"name": "FFmpeg (Lavc60.31.102 libvorbis)", "confidence": "Medium", "writer": FFMPEG_WRITER}
FFMPEG_VORBIS = {"name": "FFmpeg (Lavc60.31.102 vorbis)", "confidence": "Medium", "writer": FFMPEG_WRITER}
FFMPEG_LIBOPUS = {"name": "FFmpeg (Lavc60.31.102 libopus)", "confidence": "Medium", "writer": FFMPEG_WRITER}
AOTUV_B57 = {"name": "aoTuV b5.7 (20090301)", "confidence": "High"}
AOTUV_B603 = {"name": "aoTuV b6.03 (20110424)", "confidence": "High"}
AOTUV_2020 = {"name": "aoTuV b6.03 (20110424, 2020 build on libvorbis 1.3.7)", "confidence": "High"}
AOTUV_RAREWARES = {"name": "aoTuV b6.03 (2020, Rarewares build)", "confidence": "High"}
LANCER = {"name": "Lancer (SSE2, based on aoTuV 6.03 (2020))", "confidence": "High"}
# Bit-exact (-fflags +bitexact -flags:a +bitexact): ffmpeg writes "ffmpeg" as the vendor string and "Lavc libvorbis" as the
# encoder ID, without a version (tests/fixtures/ogg/external-ffmpeg-libvorbis-bitexact.ogg).
BITEXACT_WRITER = {"name": "FFmpeg", "confidence": "Low"}
FFMPEG_LIBVORBIS_BITEXACT = {"name": "FFmpeg (Lavc libvorbis)", "confidence": "Medium", "writer": BITEXACT_WRITER}
FFMPEG_LIBOPUS_BITEXACT = {"name": "FFmpeg (Lavc libopus)", "confidence": "Medium", "writer": BITEXACT_WRITER}
FFMPEG_OPUS = {"name": "FFmpeg (Lavc60.31.102 opus)", "confidence": "Medium", "writer": FFMPEG_WRITER}

# name: (tool, rate, channels, seconds, arguments, detected encoder, expected findings)
FIXTURES = {
    "external-oggenc-q0": ("oggenc", 44100, 2, 1.5, ["-q", "0"], LIBVORBIS, []),
    "external-oggenc-q5": ("oggenc", 44100, 2, 1.5, ["-q", "5"], LIBVORBIS, []),
    "external-oggenc-q10": ("oggenc", 48000, 2, 1.0, ["-q", "10"], LIBVORBIS, []),
    "external-oggenc-managed": ("oggenc", 44100, 2, 1.5, ["--managed", "-b", "96", "-m", "64", "-M", "128"], LIBVORBIS, []),
    "external-oggenc-mono": ("oggenc", 22050, 1, 1.5, ["-q", "3", "-t", "Mono title", "-a", "Ünïcödé artist"], LIBVORBIS, []),
    "external-oggenc-51": ("oggenc", 48000, 6, 1.0, ["-q", "4"], LIBVORBIS, []),
    # oggenc with aoTuV's libraries (aotuv_tool.py), and Rarewares' oggenc2.88 builds under Wine.
    "external-aotuv-b5.7-q5": ("aotuv:b5.7", 44100, 2, 1.5, ["-q", "5"], AOTUV_B57, []),
    "external-aotuv-b6.03-q5": ("aotuv:b6.03", 44100, 2, 1.5, ["-q", "5"], AOTUV_B603, []),
    "external-aotuv-b6.03-2020-q3": ("aotuv:b6.03 (2020)", 44100, 2, 1.5, ["-q", "3"], AOTUV_2020, []),
    "external-aotuv-b6.03-2020-managed": ("aotuv:b6.03 (2020)", 44100, 2, 1.5, ["--managed", "-b", "96", "-m", "64", "-M", "128"], AOTUV_2020, []),
    "external-oggenc2-aotuv-rarewares": ("wine:aotuv-rarewares", 44100, 2, 1.5, ["-q", "5"], AOTUV_RAREWARES, []),
    "external-oggenc2-lancer-sse2": ("wine:lancer-sse2", 44100, 2, 1.5, ["-q", "5"], LANCER, []),
    # Xiph's libvorbis releases before 1.3, built from the tags of xiph/vorbis (xiph_tool.py) under Ubuntu's oggenc.
    "external-libvorbis-1.0-q5": ("xiph:1.0", 44100, 2, 1.5, ["-q", "5"], OLD_LIBVORBIS["1.0"], []),
    "external-libvorbis-1.0-managed": ("xiph:1.0", 44100, 2, 1.5, ["--managed", "-b", "96", "-m", "64", "-M", "128"], OLD_LIBVORBIS["1.0"], []),
    "external-libvorbis-1.0.1-q5": ("xiph:1.0.1", 44100, 2, 1.5, ["-q", "5"], OLD_LIBVORBIS["1.0.1"], []),
    "external-libvorbis-1.0.1-q10": ("xiph:1.0.1", 48000, 2, 1.0, ["-q", "10"], OLD_LIBVORBIS["1.0.1"], []),
    "external-libvorbis-1.1.0-q5": ("xiph:1.1.0", 44100, 2, 1.5, ["-q", "5"], OLD_LIBVORBIS["1.1.0"], []),
    "external-libvorbis-1.1.0-mono": ("xiph:1.1.0", 22050, 1, 1.5, ["-q", "3"], OLD_LIBVORBIS["1.1.0"], []),
    "external-libvorbis-1.1.2-q-1": ("xiph:1.1.2", 44100, 2, 1.5, ["-q", "-1"], OLD_LIBVORBIS["1.1.2"], []),
    "external-libvorbis-1.2.0-q5": ("xiph:1.2.0", 44100, 2, 1.5, ["-q", "5"], OLD_LIBVORBIS["1.2.0"], []),
    "external-libvorbis-1.2.0-managed": ("xiph:1.2.0", 44100, 2, 1.5, ["--managed", "-b", "96", "-m", "64", "-M", "128"], OLD_LIBVORBIS["1.2.0"], []),
    "external-libvorbis-1.2.2-q10": ("xiph:1.2.2", 48000, 2, 1.0, ["-q", "10"], OLD_LIBVORBIS["1.2.2"], []),
    "external-libvorbis-1.2.3-q5": ("xiph:1.2.3", 44100, 2, 1.5, ["-q", "5"], OLD_LIBVORBIS["1.2.3"], []),
    "external-libvorbis-1.2.3-51": ("xiph:1.2.3", 48000, 6, 1.0, ["-q", "4"], OLD_LIBVORBIS["1.2.3"], []),
    "external-ffmpeg-libvorbis": ("ffmpeg", 44100, 2, 1.5, ["-c:a", "libvorbis", "-q:a", "4"], FFMPEG_LIBVORBIS, []),
    "external-ffmpeg-vorbis": ("ffmpeg", 44100, 2, 1.5, ["-strict", "-2", "-c:a", "vorbis"], FFMPEG_VORBIS, []),
    "external-ffmpeg-libvorbis-bitexact": ("ffmpeg", 44100, 2, 1.5, ["-fflags", "+bitexact", "-flags:a", "+bitexact", "-c:a", "libvorbis", "-q:a", "4"],
                                           FFMPEG_LIBVORBIS_BITEXACT, []),
    "external-ffmpeg-libopus-bitexact": ("ffmpeg", 48000, 2, 1.5, ["-fflags", "+bitexact", "-flags:a", "+bitexact", "-c:a", "libopus", "-b:a", "96k"],
                                         FFMPEG_LIBOPUS_BITEXACT, []),
    "external-opusenc-96": ("opusenc", 48000, 2, 1.5, ["--bitrate", "96"], OPUSENC, []),
    "external-opusenc-24-mono": ("opusenc", 16000, 1, 1.5, ["--bitrate", "24"], OPUSENC, []),
    "external-opusenc-hard-cbr": ("opusenc", 48000, 2, 1.5, ["--bitrate", "64", "--hard-cbr"], OPUSENC, []),
    "external-opusenc-cvbr": ("opusenc", 44100, 2, 1.5, ["--bitrate", "64", "--cvbr"], OPUSENC, []),
    "external-opusenc-speech": ("opusenc", 16000, 1, 1.5, ["--bitrate", "12", "--speech", "--framesize", "60"], OPUSENC, []),
    # The stated gain's R128 tag as a public encoder writes it: opusenc reads a FLAC's ReplayGain comments, moves the album gain into the header's output
    # gain and writes the track gain as R128_TRACK_GAIN.
    "external-opusenc-replaygain": ("opusenc", 48000, 2, 1.0, ["--bitrate", "64", "--serial", "128"], OPUSENC, []),
    "external-opusenc-music-5ms": ("opusenc", 48000, 2, 1.0, ["--bitrate", "128", "--music", "--framesize", "5"], OPUSENC, []),
    # Step 8 (inter-channel coherence): 2 s of the measurement fixtures' pink noise at 24 kbit/s, which states an intensity stereo bound; the FLAC decodes are measurement/lossy-stereo-*opus-24k.
    "external-opusenc-24-pink-equal": ("opusenc", 48000, 2, 2.0, ["--bitrate", "24"], OPUSENC, []),
    "external-opusenc-24-pink-side-12-db": ("opusenc", 48000, 2, 2.0, ["--bitrate", "24"], OPUSENC, []),
    # Mono at 48 kHz, 24.4 kbit/s in hard CBR, on varied_signal's sources: the speech first, which libopus 1.4 codes as hybrid and then CELT-only frames; and, with opusenc's --speech and 8 kHz music
    # first, hybrid frames that narrow from fullband through super-wideband to a SILK-only wideband stretch and widen to fullband again: the mode and bandwidth switching of a real encode.
    "external-opusenc-varied-24-4-hard-cbr": ("opusenc", 48000, 1, 14.0, ["--bitrate", "24.4", "--hard-cbr"], OPUSENC, []),
    "external-opusenc-bandlimited-speech-24-4-hard-cbr": ("opusenc", 48000, 1, 13.0, ["--bitrate", "24.4", "--hard-cbr", "--speech"], OPUSENC, []),
    "external-opusenc-51": ("opusenc", 48000, 6, 1.0, ["--bitrate", "192"], OPUSENC, []),
    # Step 9 (replicated bands): 4 s at 16 and 32 kbit/s of the same stereo pink noise (a side signal 12 dB lower) and of a harmonic source whose pitch changes every 0.5 s, for CELT's
    # folding on content that is not noise alone; the FLAC decodes are measurement/lossy-opusenc-*.
    "external-opusenc-16-pink-side-12-db": ("opusenc", 48000, 2, 4.0, ["--bitrate", "16"], OPUSENC, []),
    "external-opusenc-32-pink-side-12-db": ("opusenc", 48000, 2, 4.0, ["--bitrate", "32"], OPUSENC, []),
    "external-opusenc-16-harmonic": ("opusenc", 48000, 2, 4.0, ["--bitrate", "16"], OPUSENC, []),
    "external-opusenc-32-harmonic": ("opusenc", 48000, 2, 4.0, ["--bitrate", "32"], OPUSENC, []),
    # libopus 1.5.2's own encoder (opus_enc.c, built by opus_tool.py), for the syntax the others do not write: arguments are application, bitrate, frame length in ms, in-band FEC, the highest
    # bandwidth and the mode the encoder is forced to. Stereo SILK frames of 40 and 60 ms with FEC read their LBRR flags after both channels' header bits (RFC 6716, section 4.2.4).
    "external-libopus-stereo-silk-40ms-fec": ("libopus", 48000, 2, 1.5, ["voip", "32000", "40", "1", "wb", "silk"], LIBOPUS_152, []),
    "external-libopus-stereo-silk-60ms-fec": ("libopus", 48000, 2, 1.5, ["voip", "32000", "60", "1", "wb", "silk"], LIBOPUS_152, []),
    "external-libopus-stereo-silk-20ms-fec": ("libopus", 48000, 2, 1.5, ["voip", "32000", "20", "1", "wb", "silk"], LIBOPUS_152, []),
    "external-libopus-mono-silk-60ms-fec": ("libopus", 48000, 1, 1.5, ["voip", "20000", "60", "1", "wb", "silk"], LIBOPUS_152, []),
    "external-libopus-stereo-hybrid-20ms": ("libopus", 48000, 2, 1.5, ["audio", "40000", "20", "1", "fb", "hybrid"], LIBOPUS_152, []),
    "external-libopus-stereo-celt-lowdelay": ("libopus", 48000, 2, 1.0, ["lowdelay", "96000", "5", "0", "fb", "celt"], LIBOPUS_152, []),
    # libopus 1.6.1 built with the extensions (opus_enc.c, opus_tool.build_enc_extensions): Opus HD (QEXT, at 96 kHz) and DRED in the packet padding.
    "external-libopus-qext": ("libopus-extensions", 96000, 2, 0.3, ["audio", "320000", "20", "0", "auto", "celt", "qext"], LIBOPUS_161, [("opus.hd-not-decoded", "Opus HD")]),
    "external-libopus-dred": ("libopus-extensions", 48000, 1, 1.5, ["voip", "32000", "20", "0", "auto", "auto", "dred"], LIBOPUS_161, []),
    "external-ffmpeg-libopus": ("ffmpeg", 48000, 2, 1.5, ["-c:a", "libopus", "-b:a", "96k"], FFMPEG_LIBOPUS, []),
    "external-ffmpeg-libopus-ambisonics": ("ffmpeg", 48000, 4, 0.5, ["-c:a", "libopus", "-mapping_family", "2"], FFMPEG_LIBOPUS, []),
    "external-ffmpeg-opus": ("ffmpeg", 48000, 2, 1.5, ["-strict", "-2", "-c:a", "opus", "-b:a", "96k"], FFMPEG_OPUS, []),
    # Mapping family 3 (RFC 8486), written by libopus 1.5.2's projection encoder (opus_enc.c, the last argument "ambisonics"): an ambisonic signal of order 1 to 3, with and without the non-diegetic
    # stereo pair, 16 kbit/s a channel.
    "external-libopus-ambisonics-o1": ("libopus", 48000, 4, 0.5, ["audio", "64000", "20", "0", "fb", "auto", "ambisonics"], LIBOPUS_152, []),
    "external-libopus-ambisonics-o1-stereo": ("libopus", 48000, 6, 0.5, ["audio", "96000", "20", "0", "fb", "auto", "ambisonics"], LIBOPUS_152, []),
    "external-libopus-ambisonics-o2": ("libopus", 48000, 9, 0.5, ["audio", "144000", "20", "0", "fb", "auto", "ambisonics"], LIBOPUS_152, []),
    "external-libopus-ambisonics-o2-stereo": ("libopus", 48000, 11, 0.5, ["audio", "176000", "20", "0", "fb", "auto", "ambisonics"], LIBOPUS_152, []),
    "external-libopus-ambisonics-o3": ("libopus", 48000, 16, 0.5, ["audio", "256000", "20", "0", "fb", "auto", "ambisonics"], LIBOPUS_152, []),
    "external-libopus-ambisonics-o3-stereo": ("libopus", 48000, 18, 0.5, ["audio", "288000", "20", "0", "fb", "auto", "ambisonics"], LIBOPUS_152, []),
    # Voiced narrowband and 10 ms SILK frames, whose pitch contour codebooks no other fixture reads (RFC 6716, section 4.2.7.6.1): dtx_signal's harmonics of a 140 Hz pitch.
    "external-libopus-mono-silk-nb-20ms-pitched": ("libopus", 48000, 1, 0.8, ["voip", "12000", "20", "0", "nb", "silk"], LIBOPUS_152, []),
    "external-libopus-mono-silk-nb-10ms-pitched": ("libopus", 48000, 1, 0.8, ["voip", "16000", "10", "0", "nb", "silk"], LIBOPUS_152, []),
    "external-libopus-mono-silk-wb-10ms-pitched": ("libopus", 48000, 1, 0.8, ["voip", "24000", "10", "0", "wb", "silk"], LIBOPUS_152, []),
    # Discontinuous transmission (the last argument "dtx"): SILK frames of 20 ms in voice-like bursts with digital silence between them, where the encoder sends packets of no frame data. The
    # decoder's state after such a frame is the one the analyzer's decoder is compared on against libopus reset at each (crosscheck_opus_pcm.py, docs/formats/opus.md).
    # Noise with level steps under a switched voice: trial decoders that had agreed once could still part (docs/design/measured-bound.md).
    "external-libopus-mono-silk-wb-level-steps": ("libopus", 48000, 1, 5.0, ["voip", "24000", "10", "0", "wb", "silk"], LIBOPUS_152, []),
    "external-libopus-mono-silk-dtx": ("libopus", 48000, 1, 7.5, ["voip", "16000", "20", "0", "wb", "silk", "dtx"], LIBOPUS_152, []),
    # Changes between SILK-only and CELT-only (switch_signal). With the default bandwidth and nothing changed in mid-stream, libopus 1.5.2 and 1.6.1 (trial encodes) made no direct change
    # between the two. opusenc (libopus 1.4) made them with the bandwidth capped at wideband (--set-ctl-int 4004=1103, OPUS_SET_MAX_BANDWIDTH) and, once, at hard CBR 14 kbit/s.
    # The libopus 1.5.2 file changes the bitrate in mid-stream: from SILK-only through one hybrid frame to CELT-only, then directly to SILK-only.
    "external-opusenc-wideband-silk-to-celt": ("opusenc", 48000, 1, 2.6, ["--bitrate", "17", "--vbr", "--set-ctl-int", "4004=1103", "--serial", "1"], OPUSENC, []),
    "external-opusenc-wideband-celt-to-silk": ("opusenc", 48000, 2, 3.16, ["--bitrate", "14", "--vbr", "--set-ctl-int", "4004=1103", "--serial", "2"], OPUSENC, []),
    "external-opusenc-hard-cbr-celt-to-silk": ("opusenc", 48000, 2, 4.0, ["--bitrate", "14", "--hard-cbr", "--serial", "3"], OPUSENC, []),
    "external-libopus-mono-mode-switches": ("libopus", 48000, 1, 2.3, ["voip", "24000", "20", "0", "auto", "auto", "alternate:12000:32000:1"], LIBOPUS_152, []),
}


# The serial number each libvorbis fixture is written with (oggenc -s), so that the generator gives the committed bytes back.
SERIALS = {
    "external-libvorbis-1.0-managed": 1329520968,
    "external-libvorbis-1.0-q5": 1810573053,
    "external-libvorbis-1.0.1-q10": 1471755011,
    "external-libvorbis-1.0.1-q5": 723991667,
    "external-libvorbis-1.1.0-mono": 1616013014,
    "external-libvorbis-1.1.0-q5": 867278468,
    "external-libvorbis-1.1.2-q-1": 699633706,
    "external-libvorbis-1.2.0-managed": 848434487,
    "external-libvorbis-1.2.0-q5": 1451292698,
    "external-libvorbis-1.2.2-q10": 1596572388,
    "external-libvorbis-1.2.3-51": 361063990,
    "external-libvorbis-1.2.3-q5": 2055767113,
}

# The serial number of each libopus fixture (opus_enc's argument), by name, so that its place in FIXTURES does not change its bytes; a new fixture takes one of its own here.
LIBOPUS_SERIALS = {
    "external-libopus-stereo-silk-40ms-fec": 0x4F505300 + 35,
    "external-libopus-stereo-silk-60ms-fec": 0x4F505300 + 36,
    "external-libopus-stereo-silk-20ms-fec": 0x4F505300 + 37,
    "external-libopus-mono-silk-60ms-fec": 0x4F505300 + 38,
    "external-libopus-stereo-hybrid-20ms": 0x4F505300 + 39,
    "external-libopus-stereo-celt-lowdelay": 0x4F505300 + 40,
    "external-libopus-qext": 0x4F505300 + 80,
    "external-libopus-dred": 0x4F505300 + 81,
    "external-libopus-ambisonics-o1": 0x4F505300 + 46,
    "external-libopus-ambisonics-o1-stereo": 0x4F505300 + 47,
    "external-libopus-ambisonics-o2": 0x4F505300 + 48,
    "external-libopus-ambisonics-o2-stereo": 0x4F505300 + 49,
    "external-libopus-ambisonics-o3": 0x4F505300 + 50,
    "external-libopus-ambisonics-o3-stereo": 0x4F505300 + 51,
    "external-libopus-mono-silk-nb-20ms-pitched": 0x4F505300 + 58,
    "external-libopus-mono-silk-nb-10ms-pitched": 0x4F505300 + 59,
    "external-libopus-mono-silk-wb-10ms-pitched": 0x4F505300 + 60,
    "external-libopus-mono-silk-dtx": 0x4F505300 + 58,
    "external-libopus-mono-mode-switches": 0x4F505300 + 62,
    "external-libopus-mono-silk-wb-level-steps": 0x4F505300 + 14,
}

DESCRIPTIONS = {
    "external-libopus-qext": "Stereo at 96 kHz (0.3 s, 320 kbit/s), coded by libopus 1.6.1 with Opus HD (--enable-qext, OPUS_SET_QEXT): extension 124 in the padding of its packets.",
    "external-libopus-dred": "Mono speech-mode audio (1.5 s, 32 kbit/s) coded by libopus 1.6.1 with DRED (--enable-dred, 20% expected packet loss, up to 100 frames of 10 ms of redundancy): extension 126 with DRED's marker in the padding of its packets.",
    "external-opusenc-replaygain": "opusenc 0.2 (libopus 1.4) from a FLAC (written by ffmpeg) with a ReplayGain track gain of -1.00 dB and album gain of +2.68 dB: opusenc moves the album gain into the header's output gain and writes R128_TRACK_GAIN.",
    "external-opusenc-wideband-silk-to-celt": "opusenc 0.2 (libopus 1.4) at 17 kbit/s VBR with the bandwidth capped at wideband (--set-ctl-int 4004=1103), mono at 48 kHz, on 2.6 s of synthesized speech for 2 s and then synthetic music: SILK-only and then CELT-only, with no hybrid frame between, the last SILK-only frame carrying a redundant CELT frame (RFC 6716, section 4.5.1).",
    "external-opusenc-wideband-celt-to-silk": "opusenc 0.2 (libopus 1.4) at 14 kbit/s VBR with the bandwidth capped at wideband (--set-ctl-int 4004=1103), at 48 kHz, on 3.16 s of synthesized speech and pink noise in turn every 1.5 s, stereo input that libopus codes as mono: CELT-only and then SILK-only, the first SILK-only frame carrying a redundant CELT frame at its start (RFC 6716, section 4.5.1).",
    "external-opusenc-hard-cbr-celt-to-silk": "opusenc 0.2 (libopus 1.4) at 14 kbit/s in hard CBR with no bandwidth cap, at 48 kHz, on 4 s of synthesized speech and pink noise in turn every 1.5 s, stereo input that libopus codes as mono: CELT-only fullband and then SILK-only wideband, without a redundant frame.",
    "external-libopus-mono-mode-switches": "libopus 1.5.2's encoder (opus_enc.c), voip, CBR, complexity 10, mono at 48 kHz on 2.3 s of synthetic music, the bitrate changing between 12 and 32 kbit/s every second: SILK-only, one hybrid frame with a redundant CELT frame, CELT-only, and then directly SILK-only again without one, where the SILK decoder is reset (RFC 6716, section 4.5.2).",
    "external-libopus-mono-silk-wb-level-steps": "libopus 1.5.2's encoder (opus_enc.c), voip, wideband SILK frames of 10 ms at 24 kbit/s, mono at 48 kHz on 5 s of low-passed noise whose level steps every 0.2 s, "
                                                 "under voice-like bursts whose level switches every 80 ms (level_steps_signal): after a lost packet, decoders that have agreed once can part again.",
    "external-libopus-mono-silk-dtx": "libopus 1.5.2's encoder with discontinuous transmission (opus_enc.c, argument dtx): mono SILK frames of 20 ms at 16 kbit/s on voice-like bursts of 0.8 s with 1.7 s of digital silence between them, where the encoder sends packets of no frame data. The decoder starts over at each such frame and withholds 80 ms; the samples after the withheld spans equal libopus reset at each of them bit for bit.",
    "external-libopus-ambisonics-o1": "libopus 1.5.2's projection encoder (mapping family 3, RFC 8486) on a first-order ambisonic scene of four channels at 48 kHz, 0.5 s, 64 kbit/s: a tremolo tone moving from the front left to the back and a click train from above.",
    "external-libopus-ambisonics-o1-stereo": "The same encoder on a first-order ambisonic scene with a non-diegetic stereo pair (six channels, 96 kbit/s): the same two sources and two other tones in the pair.",
    "external-libopus-ambisonics-o2": "libopus 1.5.2's projection encoder (mapping family 3) on a second-order ambisonic scene of nine channels at 48 kHz, 0.5 s, 144 kbit/s, with the same two sources as the first-order file.",
    "external-libopus-ambisonics-o2-stereo": "The same encoder on a second-order scene with a non-diegetic stereo pair (11 channels, 176 kbit/s).",
    "external-libopus-ambisonics-o3": "libopus 1.5.2's projection encoder (mapping family 3) on a third-order ambisonic scene of 16 channels at 48 kHz, 0.5 s, with the same two sources as the first-order file.",
    "external-libopus-ambisonics-o3-stereo": "The same encoder on a third-order scene with a non-diegetic stereo pair (18 channels).",
    "external-libopus-mono-silk-nb-20ms-pitched": "libopus 1.5.2's encoder (opus_enc.c), voip, narrowband SILK frames of 20 ms at 12 kbit/s, mono at 48 kHz on 0.8 s of harmonics of a 140 Hz pitch with vibrato (dtx_signal): voiced frames at SILK's 8 kHz rate.",
    "external-libopus-mono-silk-nb-10ms-pitched": "libopus 1.5.2's encoder (opus_enc.c), voip, narrowband SILK frames of 10 ms at 16 kbit/s, mono at 48 kHz on 0.8 s of harmonics of a 140 Hz pitch with vibrato (dtx_signal): voiced frames of two subframes at SILK's 8 kHz rate.",
    "external-libopus-mono-silk-wb-10ms-pitched": "libopus 1.5.2's encoder (opus_enc.c), voip, wideband SILK frames of 10 ms at 24 kbit/s, mono at 48 kHz on 0.8 s of harmonics of a 140 Hz pitch with vibrato (dtx_signal): voiced frames of two subframes at SILK's 16 kHz rate.",
    "external-opusenc-16-pink-side-12-db": "opusenc at 16 kbit/s on 4 s of stereo pink noise with a side signal 12 dB lower, at 48 kHz, a source for CELT's folded high bands (the replicated bands figure).",
    "external-opusenc-32-pink-side-12-db": "opusenc at 32 kbit/s on the same 4 s of stereo pink noise, again with a side signal 12 dB lower.",
    "external-opusenc-16-harmonic": "opusenc at 16 kbit/s on 4 s of stereo harmonics up to 16 kHz of a pitch that changes every 0.5 s, at 48 kHz, a source for CELT's folded high bands on content that is not noise alone.",
    "external-opusenc-32-harmonic": "opusenc at 32 kbit/s on the same 4 s of changing-pitch harmonics.",
    "external-opusenc-varied-24-4-hard-cbr": "opusenc 0.2 (libopus 1.4) at 24.4 kbit/s in hard CBR, mono at 48 kHz, on 14 s of the project's synthesized speech, band-limited and fullband music, pink noise and a tone "
                                              "(varied_signal): hybrid for the first 84 frames (the speech, to 1.68 s), then CELT-only for 617, all fullband; one mode change, with one frame that carries a redundant CELT frame, "
                                              "and no SILK-only frames or bandwidth change.",
    "external-opusenc-bandlimited-speech-24-4-hard-cbr": "The same encoder and bitrate with --speech, on 13 s that start with music limited to 8 kHz (varied_signal): hybrid fullband for 6 frames, hybrid "
                                                        "super-wideband for 4, SILK-only wideband for 26 (0.2 to 0.72 s), then hybrid fullband for the other 615; the mode and the bandwidth change together, "
                                                        "with no frame that carries redundancy.",
}

# Checks a tool cannot make on a fixture, with the reason.
SKIPS = {
    "external-ffmpeg-libopus-ambisonics": {"opusdec": "libopusfile 0.12, which opusdec reads with, refuses channel mapping family 2 (\"Failed to open\": info.c, opus_head_parse accepts families 0 and 1 only (OP_EIMPL for 255, OP_EBADHEADER otherwise); checked with 0.12 and opus-tools 0.2 of Ubuntu 26.04)"},
}
for _order in ("o1", "o1-stereo", "o2", "o2-stereo", "o3", "o3-stereo"):
    SKIPS[f"external-libopus-ambisonics-{_order}"] = {"opusdec": "libopusfile 0.12, which opusdec reads with, refuses channel mapping family 3 (\"Failed to open\"; opusinfo lists the header); the PCM is compared with libopus's projection decoder by crosscheck_opus_pcm.py",
                                                       "ffprobe": "FFmpeg's Opus decoder refuses channel mapping family 3 (\"Mapping type 3 is not implemented\", so ffprobe lists no stream and no packets; seen with FFmpeg 6.1.1 and the pinned 8.0.1); oggz and opusinfo read the packets and the header"}


def switch_signal(rate, kind, seconds):
    """The first seconds of 6 s of the project's sources in turn: "speech-music" (mono: wma_signals.py's speech for 2 s, then make_measurement_fixtures.py's synthetic music), "speech-noise"
    (stereo: the speech in the left channel and, a third of a second later in it, in the right, with the same pink noise in both, in turn every 1.5 s) and "music" (mono)."""
    from make_measurement_fixtures import music_notes, pink
    import wma_signals
    n = rate * 6
    clamp = lambda v: max(-32768, min(32767, math.floor(v * 32768 + 0.5)))

    def turns(a, b, length):
        step = int(rate * length)
        return [(a if (i // step) % 2 == 0 else b)[i] for i in range(n)]

    if kind == "music":
        channels = [music_notes(rate, n, -18.0, 14)]
    elif kind == "speech-music":
        channels = [turns(list(wma_signals.speech(rate, 6)), music_notes(rate, n, -18.0, 14), 2)]
    else:
        noise = pink(n, 301, -24.0, tone_db=-200.0, rate=rate)
        channels = [turns(list(wma_signals.speech(rate, 6)), noise, 1.5), turns(list(wma_signals.speech(rate, 7))[rate // 3:][:n], noise, 1.5)]
    count = round(rate * seconds)
    return b"".join(struct.pack("<h", clamp(values[i])) for i in range(count) for values in channels)


# The fixtures whose input is switch_signal's, by name.
SWITCH_SIGNALS = {
    "external-opusenc-wideband-silk-to-celt": "speech-music",
    "external-opusenc-wideband-celt-to-silk": "speech-noise",
    "external-opusenc-hard-cbr-celt-to-silk": "speech-noise",
    "external-libopus-mono-mode-switches": "music",
}


def switch_signal_name(kind):
    source = "music" if kind == "music" else "sources in turn"
    return f"the project's synthesized {source} (switch_signal, {kind})"


def extension(name):
    return ".ogg" if FIXTURES[name][0].startswith(("oggenc", "aotuv", "wine", "xiph")) or "vorbis" in name else ".opus"


def dtx_signal(rate, seconds):
    """Mono voice-like bursts with digital silence between them, so that an encoder with discontinuous transmission stops sending: 0.8 s of the harmonics of a 140 Hz pitch with a slow
    vibrato and a syllable rhythm, then 1.7 s of zeros, repeated."""
    out = bytearray()
    period = int(2.5 * rate)
    for i in range(int(seconds * rate)):
        at = i % period
        value = 0.0
        if at < int(0.8 * rate):
            t = at / rate
            pitch = 140 * (1 + 0.03 * math.sin(2 * math.pi * 5 * t))
            envelope = 6000 * (0.5 + 0.5 * math.sin(2 * math.pi * 3.5 * t)) ** 0.5
            value = envelope * sum(math.sin(2 * math.pi * pitch * k * t) / k for k in range(1, 9))
        out += struct.pack("<h", max(-32768, min(32767, int(value))))
    return bytes(out)


def level_steps_signal(rate, seconds):
    """Mono: low-passed noise whose level steps at random every 0.2 s between 0 and -60 dB, and over it voice-like bursts (the harmonics of a wavering pitch) whose level
    alternates every 80 ms between full and -60 dB."""
    rng = random.Random(14)
    count = int(rate * seconds)
    pole = math.exp(-2 * math.pi * 3000 / rate)
    low = second = 0.0
    level = 0.0
    phase = 0.0
    pitch = 130.0
    voiced_until = 0
    voiced = False
    out = bytearray()
    for i in range(count):
        if i % (rate // 5) == 0:
            level = 10 ** (rng.uniform(-60, 0) / 20)
        low = pole * low + (1 - pole) * rng.gauss(0, 1)
        second = pole * second + (1 - pole) * low
        if i == voiced_until:
            voiced = not voiced
            voiced_until = i + int(rate * (rng.uniform(0.3, 0.9) if voiced else rng.uniform(0.05, 0.2)))
            pitch = rng.uniform(90, 220)
        value = 0.9 * second * level
        if voiced:
            phase += 2 * math.pi * pitch * (1 + 0.03 * math.sin(2 * math.pi * 5 * i / rate)) / rate
            envelope = 1.0 if i % (rate * 16 // 100) < rate * 8 // 100 else 0.001
            value += 0.1 * envelope * sum(math.sin(k * phase) / k ** 0.7 for k in range(1, 20))
        out += struct.pack("<h", max(-32768, min(32767, int(value * 32767))))
    return bytes(out)


def signal(rate, channels, seconds):
    """Tones of 330 Hz and 1250 Hz (shifted per channel) under a 2 Hz tremolo, with a click every
    0.25 s and silence from 0.5 s to 0.75 s."""
    out = bytearray()
    for i in range(int(seconds * rate)):
        t = i / rate
        envelope = 0 if 0.5 <= t < 0.75 else 9000 * (0.6 + 0.4 * math.sin(2 * math.pi * 2 * t))
        click = 12000 if (i % (rate // 4)) < 8 else 0
        for channel in range(channels):
            value = envelope * (math.sin(2 * math.pi * 330 * t + channel) + 0.4 * math.sin(2 * math.pi * (1250 + 150 * channel) * t)) + click
            out += struct.pack("<h", max(-32768, min(32767, int(value))))
    return bytes(out)


def ambisonic_signal(rate, channels, seconds):
    """An ambisonic scene in ACN order and SN3D scaling, of order 1 to 3 (4, 9 or 16 channels), with the non-diegetic stereo pair after them when the count is 2 above: two sources, a tremolo
    tone moving from the front left to the back and a click train from above, each panned with the spherical harmonics of its direction (RFC 8486, section 3.1), and for the pair
    two other tones."""
    order = next(n for n in range(1, 4) if channels in ((n + 1) ** 2, (n + 1) ** 2 + 2))
    full = (order + 1) ** 2

    def harmonics(az, el):
        s, c, se, ce = math.sin(az), math.cos(az), math.sin(el), math.cos(el)
        r3, r5, r15 = math.sqrt(3), math.sqrt(5), math.sqrt(15)
        h = [1, s * ce, se, c * ce, r3 / 2 * math.sin(2 * az) * ce * ce, r3 / 2 * s * math.sin(2 * el), (3 * se * se - 1) / 2, r3 / 2 * c * math.sin(2 * el),
             r3 / 2 * math.cos(2 * az) * ce * ce, math.sqrt(5 / 8) * math.sin(3 * az) * ce ** 3, r15 / 2 * math.sin(2 * az) * se * ce * ce, math.sqrt(3 / 8) * s * ce * (5 * se * se - 1),
             se * (5 * se * se - 3) / 2, math.sqrt(3 / 8) * c * ce * (5 * se * se - 1), r15 / 2 * math.cos(2 * az) * se * ce * ce, math.sqrt(5 / 8) * math.cos(3 * az) * ce ** 3]
        return h[:full]

    out = bytearray()
    count = int(seconds * rate)
    for i in range(count):
        t = i / rate
        envelope = 9000 * (0.6 + 0.4 * math.sin(2 * math.pi * 2 * t))
        tone = envelope * (math.sin(2 * math.pi * 330 * t) + 0.4 * math.sin(2 * math.pi * 1250 * t))
        click = 12000 if (i % (rate // 4)) < 8 else 0
        moving = harmonics(math.radians(45 + 270 * t / seconds), 0.0)
        above = harmonics(0.0, math.radians(60))
        values = [tone * a + click * b for a, b in zip(moving, above)]
        if channels > full:
            values += [4000 * math.sin(2 * math.pi * 440 * t), 4000 * math.sin(2 * math.pi * 660 * t + 1)]
        for value in values:
            out += struct.pack("<h", max(-32768, min(32767, int(value))))
    return bytes(out)


def harmonic_signal(rate, seconds):
    """Stereo harmonics of a pitch that changes every 0.5 s (220, 247, 196, 262, 233, 175, 294 and 208 Hz, the phase carried across the changes), each harmonic h up to 16 kHz at 0.1 / h of
    full scale in the left channel and at the phase h * 0.3 later in the right."""
    pitches = [220.0, 247.0, 196.0, 262.0, 233.0, 175.0, 294.0, 208.0]
    count = int(seconds * rate)
    phase = 0.0
    out = bytearray()
    for i in range(count):
        f0 = pitches[min(len(pitches) - 1, int(i / (0.5 * rate)))]
        phase += 2 * math.pi * f0 / rate
        left = right = 0.0
        for h in range(1, int(16000 / f0) + 1):
            left += math.sin(h * phase) / h
            right += math.sin(h * phase + h * 0.3) / h
        out += struct.pack("<hh", max(-32768, min(32767, round(3276.8 * left))), max(-32768, min(32767, round(3276.8 * right))))
    return bytes(out)


def upsample(values, factor):
    """The values at factor times the rate, through a Hann-windowed sinc of 32 taps per side at the lower rate's Nyquist frequency (little content above it, which the encoder's bandwidth decision sees)."""
    taps = 32
    kernel = [(math.sin(math.pi * k / factor) / (math.pi * k / factor) if k else 1.0) * (0.5 + 0.5 * math.cos(math.pi * k / (taps * factor))) for k in range(-taps * factor, taps * factor + 1)]
    out = []
    for i in range(len(values) * factor):
        total = 0.0
        base, phase = divmod(i, factor)
        for j in range(-taps + 1, taps + 1):
            n = base + j
            if 0 <= n < len(values):
                total += values[n] * kernel[(phase - j * factor) + taps * factor]
        out.append(total)
    return out


VARIED_ORDERS = {"varied": ("sp", "m4", "m8", "m12", "mf", "pk", "tone"), "bandlimited": ("m8", "sp", "mf", "m4", "sp", "mf")}


def varied_signal(rate, seconds, kind):
    """Mono at 48 kHz, of seconds: the project's own sources in turn (all synthesized, no recording), so that the encoder's mode and bandwidth decisions have different material: the speech
    of wma_signals.py (sp: vowels and a fricative, 2 s), the synthetic music of make_measurement_fixtures.py (decaying notes with noise hits) band-limited to 4, 8 and 12 kHz (m4 for 3 s, m8
    and m12 for 2 s: generated at 8, 16 and 24 kHz and interpolated by upsample) and not at all (mf, 2 s), pink noise (pk, 1 s) and a tremolo tone (tone, 2 s), in the order VARIED_ORDERS gives for the kind."""
    from make_measurement_fixtures import music_notes, pink
    import wma_signals
    available = {"sp": lambda: list(wma_signals.speech(rate, 2)), "m4": lambda: upsample(music_notes(rate // 6, rate // 6 * 3, -18.0, 11), 6),
                 "m8": lambda: upsample(music_notes(rate // 3, rate // 3 * 2, -18.0, 12), 3), "m12": lambda: upsample(music_notes(rate // 2, rate // 2 * 2, -18.0, 13), 2),
                 "mf": lambda: music_notes(rate, rate * 2, -18.0, 14), "pk": lambda: pink(rate, 301, -24.0, tone_db=-200.0, rate=rate),
                 "tone": lambda: [0.3 * (0.6 + 0.4 * math.sin(2 * math.pi * 2 * i / rate)) * math.sin(2 * math.pi * 440 * i / rate) for i in range(rate * 2)]}
    clamp = lambda v: max(-32768, min(32767, math.floor(v * 32768 + 0.5)))
    values = [v for key in VARIED_ORDERS[kind] for v in available[key]()][:int(rate * seconds)]
    return b"".join(struct.pack("<h", clamp(v)) for v in values)


def pink_signal(rate, quiet_side, seconds=2):
    """Stereo pink noise of seconds (2 unless given), the measurement fixtures' source (docs/design/spectral-analysis.md, Step 8): left = mid + side, right = mid - side, the mid signal at -20 dBFS RMS and
    the side signal as loud (uncorrelated channels) or 12 dB lower."""
    from make_measurement_fixtures import pink
    mid = pink(int(rate * seconds), 201, -20.0, tone_db=-200.0, rate=rate)
    side = pink(int(rate * seconds), 202, -32.0 if quiet_side else -20.0, tone_db=-200.0, rate=rate)
    clamp = lambda v: max(-32768, min(32767, math.floor(v * 32768 + 0.5)))
    return b"".join(struct.pack("<hh", clamp(a + b), clamp(a - b)) for a, b in zip(mid, side))


def wav(raw, rate, channels):
    return (b"RIFF" + struct.pack("<I", 36 + len(raw)) + b"WAVEfmt " + struct.pack("<IHHIIHH", 16, 1, channels, rate, rate * channels * 2, channels * 2, 16)
            + b"data" + struct.pack("<I", len(raw)) + raw)


def version(tool):
    if tool == "ffmpeg":
        return "ffmpeg " + subprocess.run(["ffmpeg", "-version"], capture_output=True, text=True).stdout.split()[2]
    return subprocess.run([tool, "--version"], capture_output=True, text=True).stdout.splitlines()[0]


def encode(name, tool, rate, channels, seconds, arguments, work):
    arguments = [*arguments, "-s", str(SERIALS[name])] if name in SERIALS else arguments
    target = OUT / (name + extension(name))
    source = work / f"in-{rate}-{channels}-{seconds}.wav"
    if name in SWITCH_SIGNALS:
        raw = switch_signal(rate, SWITCH_SIGNALS[name], seconds)
    elif "-harmonic" in name:
        raw = harmonic_signal(rate, seconds)
    elif "-varied-" in name or "-bandlimited-" in name:
        raw = varied_signal(rate, seconds, "varied" if "-varied-" in name else "bandlimited")
    elif "-pink-" in name:
        raw = pink_signal(rate, "-side-12-db" in name, seconds)
    elif "-level-steps" in name:
        raw = level_steps_signal(rate, seconds)
    elif "-pitched" in name:
        raw = dtx_signal(rate, seconds)
    elif "-dtx" in name and tool == "libopus":
        raw = dtx_signal(rate, seconds)
    elif "-ambisonics-" in name and tool == "libopus":
        raw = ambisonic_signal(rate, channels, seconds)
    else:
        raw = signal(rate, channels, seconds)
    source.write_bytes(wav(raw, rate, channels))
    if name == "external-opusenc-replaygain":
        tagged = work / "in-replaygain.flac"
        subprocess.run(["ffmpeg", "-v", "error", "-y", "-i", str(source), "-metadata", "REPLAYGAIN_TRACK_GAIN=-1.00 dB",
                        "-metadata", "REPLAYGAIN_ALBUM_GAIN=+2.68 dB", "-fflags", "+bitexact", "-flags:a", "+bitexact", str(tagged)], check=True)
        source = tagged
    if tool == "oggenc":
        subprocess.run(["oggenc", "-Q", *arguments, "-o", str(target), str(source)], check=True)
    elif tool.startswith("aotuv:"):
        aotuv_tool.oggenc(tool[6:], arguments, source, target)
        return {"tool": f"{version('oggenc')} with aoTuV {tool[6:]}'s libvorbis (aotuv_tool.py)", "arguments": arguments, "rate": rate,
                "channels": channels, "seconds": seconds}
    elif tool.startswith("xiph:"):
        xiph_tool.oggenc(tool[5:], arguments, source, target)
        return {"tool": f"{version('oggenc')} with libvorbis {tool[5:]} (xiph_tool.py)", "arguments": arguments, "rate": rate,
                "channels": channels, "seconds": seconds}
    elif tool.startswith("wine:"):
        aotuv_tool.windows(tool[5:], arguments, source, target)
        return {"tool": f"{aotuv_tool.WINDOWS[tool[5:]][0]} (Rarewares) under Wine", "arguments": arguments, "rate": rate, "channels": channels,
                "seconds": seconds}
    elif tool == "libopus":
        serial = LIBOPUS_SERIALS[name]
        subprocess.run([str(opus_tool.build_enc(work)), str(source), str(target), str(serial), *arguments], check=True)
        result = {"tool": "opus_enc.c (opus_tool.py) with libopus 1.5.2", "arguments": arguments, "rate": rate, "channels": channels, "seconds": seconds}
        if name in SWITCH_SIGNALS:
            result["signal"] = switch_signal_name(SWITCH_SIGNALS[name])
        return result
    elif tool == "libopus-extensions":
        serial = LIBOPUS_SERIALS[name]
        subprocess.run([str(opus_tool.build_enc_extensions(work)), str(source), str(target), str(serial), *arguments], check=True)
        return {"tool": "opus_enc.c (opus_tool.py) with libopus 1.6.1, configured with --enable-qext and --enable-dred", "arguments": arguments, "rate": rate, "channels": channels, "seconds": seconds}
    elif tool == "opusenc":
        subprocess.run(["opusenc", "--quiet", *arguments, str(source), str(target)], check=True)
    else:
        subprocess.run(["ffmpeg", "-v", "error", "-y", "-i", str(source), *arguments, str(target)], check=True)
    result = {"tool": version(tool), "arguments": arguments, "rate": rate, "channels": channels, "seconds": seconds}
    if name in SWITCH_SIGNALS:
        result["signal"] = switch_signal_name(SWITCH_SIGNALS[name])
    elif "-harmonic" in name:
        result["signal"] = "stereo harmonics up to 16 kHz of a pitch that changes every 0.5 s (harmonic_signal)"
    elif "-varied-" in name or "-bandlimited-" in name:
        result["signal"] = "mono sources of the project in turn (" + ", ".join(VARIED_ORDERS["varied" if "-varied-" in name else "bandlimited"]) + "; varied_signal)"
    elif "-pink-" in name:
        result["signal"] = "stereo pink noise, a mid signal and a side signal " + ("12 dB lower" if "-side-12-db" in name else "as loud (uncorrelated channels)")
    return result


def manifest(name, encoder, detected, findings):
    """The manifest of a well-formed single-stream file, worked out from its pages."""
    data = (OUT / (name + extension(name))).read_bytes()
    pages, end = m.read_pages(data)
    if end != len(data):
        raise SystemExit(f"{name}: the pages end at {end} of {len(data)} bytes")
    serial = pages[0]["serial"]
    records = []
    for p in pages:
        computed = m.ogg_crc(data[p["offset"]:p["offset"] + 22] + bytes(4) + data[p["offset"] + 26:p["offset"] + p["length"]])
        records.append({"name": "Page", "offset": p["offset"], "length": p["length"], "serial": p["serial"], "sequence": p["sequence"],
                        "granule": p["granule"], "flags": p["flags"], "crc_ok": computed == p["crc"]})
    codec = "Vorbis" if data[pages[0]["body"]:pages[0]["body"] + 7] == b"\x01vorbis" else "Opus"
    named = {k: detected[k] for k in ("name", "confidence")} if "name" in detected else None
    spec = {"serial": serial, "link": 1, "codec": codec, "analyzed": True, "lost": set(), "extra_headers": 0, "encoder": named, "writer": detected.get("writer")}
    entry, info = hand.expect_stream(data, records, spec)
    model = set(entry.pop("model_findings", [])) - {"vorbis.header-extra-data"}
    unexpected = model - {code for code, _ in findings}
    if unexpected:
        raise SystemExit(f"{name}: the model predicts {sorted(unexpected)}, which the fixture does not list")
    if named:
        info["encoder"], info["encoder_confidence"] = named["name"], named["confidence"]
    if "writer" in detected:
        info["writer"], info["writer_confidence"] = detected["writer"]["name"], detected["writer"]["confidence"]
    result = {
        "length": len(data), "regions": [{"name": "Ogg", "offset": 0, "length": len(data)}], "encoder": encoder,
        "pages": records, "streams": [entry], "stream_infos": [info],
        "findings": [{"code": code, "contains": text} for code, text in findings],
        "crosscheck": {"valid": True, "skip": SKIPS[name]} if name in SKIPS else {"valid": True},
    }
    if name in DESCRIPTIONS:
        result["description"] = DESCRIPTIONS[name]
    if name in STATED:
        result["statedLevels"] = STATED[name]
    return result


# What the analyzer lists as stated: opusenc's output gain is the album gain less the 5 dB between the two references (2.68 - 5 = -2.32 dB), and its R128
# track gain what the track gain leaves beside it (-1.00 - 5 + 2.32 = -3.68 dB).
STATED = {
    "external-opusenc-replaygain": ["- gain -2.32 dB applied; OpusHead Output Gain", "track gain -3.68 dB @ -23.00 LUFS; Vorbis comment R128_TRACK_GAIN"],
}


def main():
    only_manifests = "--manifests-only" in sys.argv
    # --only PREFIX writes the fixtures whose names start with PREFIX and leaves the others alone (the other encoders pick random serials; the
    # libvorbis fixtures are written with their serials, so rerunning them leaves the files as committed).
    prefix = sys.argv[sys.argv.index("--only") + 1] if "--only" in sys.argv else ""
    names = [name for name in FIXTURES if name.startswith(prefix)]
    unused = sorted(set(STATED) - set(FIXTURES))
    if unused:
        raise SystemExit(f"STATED names no fixture: {', '.join(unused)}")
    if not only_manifests:
        needed = {"libopus": ("cc", "cmake"), "libopus-extensions": ("cc", "make"), "oggenc": ("oggenc",), "opusenc": ("opusenc",), "ffmpeg": ("ffmpeg",), "aotuv": ("oggenc", "autoreconf"), "wine": ("wine",),
                  "xiph": ("oggenc", "autoreconf", "gcc", "git")}
        missing = sorted({tool for name in names for tool in needed[FIXTURES[name][0].split(":")[0]] if shutil.which(tool) is None})
        if missing:
            raise SystemExit(f"Missing {', '.join(missing)}; install vorbis-tools, opus-tools, ffmpeg, wine and autoconf, or pass --manifests-only.")
    _ = hand_vo
    with tempfile.TemporaryDirectory() as work:
        for name in names:
            tool, rate, channels, seconds, arguments, detected, findings = FIXTURES[name]
            path = OUT / (name + ".expected.json")
            if only_manifests:
                encoder = json.loads(path.read_text(encoding="utf-8"))["encoder"]
            else:
                encoder = encode(name, tool, rate, channels, seconds, arguments, pathlib.Path(work))
            result = manifest(name, encoder, detected, findings)
            path.write_text(json.dumps(joint_stereo.apply(path, result), indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
    print(f"Wrote {len(names)} {'manifests' if only_manifests else 'fixtures'} to {OUT}")


if __name__ == "__main__":
    main()
