#!/usr/bin/env python3
"""Checks the ASF and WMA fixtures' manifests against independent tools.

For every manifest in tests/fixtures/asf:

- ffprobe (FFmpeg 8.0's ASF demuxer): the streams' codec, channels and rate,
  and the packets it reads. For a hand-built fixture the packets are the media objects the model
  works out from the payloads: the same count, and for each one the stream, the size and the
  presentation time, which also covers fragmented objects put together and compressed payloads split.
  For an ffmpeg-encoded WMA file they are the superframes the manifest records. The Marker Object's entries
  are ffprobe's chapters (`-show_chapters`): the start times and titles equal the golden report's markers'.
  ffprobe reads no Script Command Object, so the commands have no cross-check by another tool.
- ffmpeg decoding to PCM: no error, and for the WMA files the sample count the manifest records. For
  the Lossless fixtures of Microsoft's encoder (external-windows-*), the decoded samples equal the
  input signal bit for bit. For Windows Media Audio Voice, the samples ffmpeg decodes equal the
  analyzer's (the golden report's) for every fixture: the hand-built ones (voice-*, from
  voice_model.py) too, damaged as they are, where ffmpeg must print the errors the manifest names
  (a configuration it rejects, a music superframe, a frame type code or a sample count it refuses) and
  drop the same packets and superframes as the analyzer does; that agreement of the sample counts is
  the independent check of the superframe boundaries, the spillover and the packets' resync.
  For Windows Media Audio versions 1 and 2, whose
  frames the analyzer reads, the decoded samples per channel equal the golden report's, and its
  frame statistics are consistent with them (the valid frames less the first, times the frame
  length); the hand-built damaged streams (writer-stamp-*, fragments-in-two-streams) must make
  ffmpeg print the messages the superframes' damage causes and decode no samples.
- ffmpeg decoding of the MPEG audio, AC-3 and PCM files (external-ffmpeg-mp3-*, -mp2-*, -ac3-*, -pcm-*, -alaw-*, -mulaw-*): the samples ffmpeg decodes are the golden report's;
  MediaInfo's codec ID of them is the format tag (50 for MPEG Layer II, 1, 6 and 7 for PCM, A-law and mu-law, FFFE where ffmpeg writes the extensible format).
- MediaInfo (26.01): the format, the codec ID, the channels, the sampling rate and the duration of
  the WMA files against ffprobe's; and against the analyzer's golden report: the bit rate mode (the
  IsVBR attribute), the description of the codec (the Codec List), the format profile, title and
  performer, the encoded date (the File Properties' creation date) and the maximum overall bit rate.
  For Voice, MediaInfo's words map to the analyzer's: Format "WMA" with the Format_Profile "Voice" and the
  CodecID "A" are the format tag 0x000A (Windows Media Audio Voice), its BitRate is the nominal bitrate
  the container states (the statistic "Nominal Bitrate"), and its SamplingCount the container's duration
  times the rate, which the analyzer's samples equal within a hundredth of a second.

- the protection objects, on every hand-built fixture (those without any are the negative control): ffmpeg's ASF demuxer warns "DRM
  protected stream detected" for a Content Encryption Object and "Ext DRM protected stream detected" for an Extended Content Encryption Object, and
  never for the Advanced one, which it does not read; it exports the Content Encryption Object's protection type, key ID and license URL as the tags
  ASF_Protection_Type, ASF_Key_ID and ASF_License_URL, which equal the analyzer's nodes; MediaInfo reports the Encryption field "Encrypted" of an audio
  track exactly where its Stream Properties Object sets the Encrypted Content Flag, whatever the encryption objects say. The analyzer's protected
  streams are those of the golden report, which the tests hold to the manifest's "protection".

Fixtures whose manifest says ffprobe does not apply say why; every skipped check prints its reason.
Disagreements fail the run (exit status 1).

    python3 scripts/fixtures/crosscheck_asf_fixtures.py [name ...]

The voice-* manifests pin what ffmpeg decodes (samples and superframes); make_voice_fixtures.py writes the pins.

The frames of WMA Voice are held to ffmpeg's decoder by the samples it decodes and the superframes it reads
(check_voice_frames). For versions 1 and 2 the frame boundaries inside a superframe rest on the encoder's own padding
(ffmpeg's fills each superframe with 'N' bytes, which the encoder trait uses) and, for Microsoft's files, on the decoder
reading every superframe without error and outputting exactly the analyzer's samples, which count the frames the analyzer
read. Professional and Lossless are read, and for their Microsoft-encoded fixtures the golden report is held to ffmpeg's
decoder by the sample count of each frame (check_wma_frames): the samples of each frame ffmpeg outputs (ffmpeg -f framecrc)
are the frame's samples less its trims, in the analyzer's order (Professional drops the first frame, which only fills the
overlap; Lossless outputs it), and their total is ffmpeg's count. The golden report's samples are that total, except for a Professional stream with
no finding of the WMA parser but the information that its last packet ends in an unfinished frame (wma.frame-unfinished), whose samples are the rule of
Microsoft's decoder (pro_rule_samples), which is 512 more where the last frame ends in two subframes of 1,024 samples, and for a stream without the
length prefix, whose last packet's frames the analyzer reads and ffmpeg never does (docs/design/wma-pro-format.md, "What Microsoft's decoder outputs").
Frame boundaries in the file are not compared: framecrc
gives no input offsets, and every frame but the last outputs the same number of samples.
"""

import json
import pathlib
import re
import shutil
import subprocess
import sys
import tempfile

import mediainfo_tool
import tool_versions
import wma_signals

ROOT = pathlib.Path(__file__).resolve().parents[2]
DIRECTORY = ROOT / "tests" / "fixtures" / "asf"
SKIPS = []


def skip(name, what, reason):
    SKIPS.append((name, what, reason))
    print(f"  skipped {what}: {reason}")


def tool(name):
    return shutil.which(name)


def run(command, **kw):
    return subprocess.run(command, capture_output=True, **kw)


def ffprobe_json(path, *args):
    result = run(["ffprobe", "-v", "error", "-of", "json", *args, str(path)], text=True)
    return result.returncode, (mediainfo_tool.plain(json.loads(result.stdout)) if result.stdout.strip() else {})


def check_noise_line(pcm, channels, line, problems):
    """The fixtures of make_wma_noise_fixtures.py hold one escape-coded coefficient per frame in channel 1, at the line the analyzer's golden report
    gives as its coded bandwidth; ffmpeg, run as a program, decodes a tone at that line (docs/design/wma-standard-format.md, "Coefficients"). A frame of
    2,048 lines is 4,096 samples of window; padded to 8,192 points the FFT has two bins to a line. A tone at line T peaks at bin 2T (flagged-band: 894) or 2T + 2 (control: 830 for line 829) in the committed files:
    the peak of one coefficient depends on the phase of the frames' sign pattern, so it is held to within one line, which the 65 lines between the files' placements exceed."""
    try:
        import numpy
    except ImportError:
        print("skipped: the noise substitution line check needs numpy")
        return
    samples = numpy.frombuffer(pcm, dtype="<i2").reshape(-1, channels)[:, 0].astype(float)
    window = samples[16 * 2048:18 * 2048]
    bin_ = int(numpy.abs(numpy.fft.rfft(window * numpy.hanning(len(window)), 8192)).argmax())
    if abs(bin_ - 2 * line) > 2:
        problems.append(f"ffmpeg decodes a tone at line {bin_ / 2}, where the analyzer places the coefficient at line {line}")


def decode(path, fmt="s16le", level="error"):
    """Decodes every audio stream, one ffmpeg run each, and joins the PCM: ffmpeg 7.0 and later refuse a raw PCM output with more
    than one audio stream (ffmpeg 7.0 and 8.0.1 refuse it), where 6.1 interleaved them. The samples
    of all streams count, as before."""
    probe = run(["ffprobe", "-v", "error", "-select_streams", "a", "-show_entries", "stream=index", "-of", "csv=p=0", str(path)], text=True)
    count = max(1, len(probe.stdout.split()))
    code, pcm, lines = 0, b"", []
    for index in range(count):
        result = run(["ffmpeg", "-v", level, "-i", str(path), "-map", f"0:a:{index}", "-f", fmt, "-"])
        code = code or result.returncode
        pcm += result.stdout
        # The raw PCM muxer warns about timestamps of the decoder's packets for some Lossless files; the samples are what is checked.
        lines += [l for l in result.stderr.decode("utf-8", "replace").splitlines() if "non monotonically increasing dts" not in l]
    return code, pcm, "\n".join(lines).strip()


def analyzer_samples(path):
    """The stream's samples less its lost samples: the units a decoder outputs (docs/design/samples-definition.md, the cross-check statuses)."""
    report = golden_report(path)
    return report["streams"][0]["samples"] - report["streams"][0].get("lostSamples", 0) if report and report["streams"] else None


def report_stream(report):
    """The Windows Media Audio version 1 or 2 stream nodes of a golden report."""
    return [n for n in nodes_of(report["root"]) if n["name"] in ("Windows Media Audio 1", "Windows Media Audio 2")] if report else []


def statistic_of(stream_node, name):
    stats = next((c for c in stream_node["children"] if c["name"] == "Statistics"), None)
    return next((c.get("value") for c in stats["children"] if c["name"] == name), None) if stats else None


# What Microsoft's decoder (WMADMOD.DLL 10.0.26100.33438, the DMO and the Source Reader agree) outputs for the committed standard files that
# have a bit reservoir (records of windows-wma-decode.yml, run 41252306359; the two cuts: windows-wma-std.yml, run 41375872453; the two encoder-complexity
# files: windows-wma-decode.yml, run 48218423853), samples per channel.
MICROSOFT_STANDARD_SAMPLES = {
    "external-windows-wma92-cbr-mono-44k-48": 133632, "external-windows-wma92-cbr-stereo-22k-20-sdk": 66816,
    "external-windows-wma92-cbr-stereo-22k-32": 66816, "external-windows-wma92-cbr-stereo-44k-128-sdk": 133632,
    "external-windows-wma92-cbr-stereo-44k-128": 133632, "external-windows-wma92-cbr-stereo-44k-192": 133632,
    "external-windows-wma92-cbr-stereo-44k-32-sdk": 133632, "external-windows-wma92-cbr-stereo-44k-48-sdk": 133632,
    "external-windows-wma92-cbr-stereo-44k-64": 133632, "external-windows-wma92-cbr-stereo-48k-128": 145408,
    "external-windows-wma92-vbr-stereo-44k-q10": 133632, "external-windows-wma92-vbr-stereo-44k-q25": 133632,
    "external-windows-wma92-vbr-stereo-44k-q75-tagged": 90112, "external-windows-wma92-vbr-stereo-44k-q75": 133632,
    "external-windows-wma92-vbr-stereo-44k-q90": 133632, "external-remux-ffmpeg-wma92-cbr-stereo-22k-20-sdk": 66816,
    "external-windows-wma92-cbr-stereo-44k-128-cut-30": 60160, "external-windows-wma92-cbr-stereo-44k-128-cut-36": 72448,
    "external-remux-ffmpeg-wma92-cbr-stereo-22k-32": 66816,
    "external-windows-wma92-cbr-stereo-44k-128-complexity0": 90112, "external-windows-wma92-cbr-stereo-44k-128-complexity50": 90112,
    # windows-wma-decode.yml run 51256457114.
    "external-windows-wma92-cbr-mono-22k-20-clicks": 66816, "external-windows-wma92-cbr-mono-22k-16-av-tones": 66816,
}

# The Voice files of Microsoft's writer whose counts differ from FFmpeg's (docs/development.md, "Where our samples differ from Microsoft's"): the analyzer's samples and superframes, then
# FFmpeg's samples and frames. An entry that no longer matches, equal counts among them, fails.
VOICE_COUNT_DIFFERENCES = {
    # FFmpeg's decoder keeps 256 bytes of a packet's end and loses the superframes of longer ones; Microsoft's decoder outputs 33,075 samples (run 51256457114).
    "external-windows-wmavoice-cbr-mono-11k-10-noise": ((33075, 69), (29760, 62)),
}


# The hand-built files on which Microsoft's decoder writes one frame (1,024 samples) more, at the start, than the rule gives (windows-wma-decode.yml,
# run 50910768084): the golden report's samples, then Microsoft's. Microsoft drops one frame at their start, not two; the start its pipeline trims appears to follow the
# presentation times, which these files keep from their template (docs/development.md, the held-exponent files).
HAND_BUILT_SAMPLES = {
    "derived-windows-wma92-stereo-22k-20-held-exponents": (3072, 4096),
    "derived-windows-wma92-stereo-22k-32-held-exponents": (5120, 6144),
}


def check_standard_frames(path, samples, problems):
    """For a stream of Windows Media Audio version 1 or 2 the analyzer reads the frames: the samples ffmpeg decodes (per channel) equal the
    golden report's valid frames less one times the frame length where the golden has "Coded Samples" (the frames it declares, the frame the last superframe announces included, times the frame length), else its samples less its lost ones;
    where the golden has "Coded Samples", its samples follow the rule fitted to Microsoft's decoder, which the figures of
    MICROSOFT_STANDARD_SAMPLES hold."""
    report = golden_report(path)
    streams = report_stream(report)
    if not streams or len(report["streams"]) != 1:
        return
    analyzed = report["streams"][0]["samples"]
    lost = report["streams"][0].get("lostSamples", 0)
    coded = statistic_of(streams[0], "Coded Samples")
    length = statistic_of(streams[0], "Frame Length")
    # ffmpeg decodes the frames the analyzer reads: the declared frames it counts and loses (lostSamples) are none of them.
    if coded is None:
        if analyzed - lost != samples:
            problems.append(f"the analyzer's golden report has {analyzed} samples of which {lost} are lost, ffmpeg decodes {samples}")
    else:
        frames, invalid = (statistic_of(streams[0], n) for n in ("Frames", "Invalid Frames"))
        if length and frames is not None and (frames - (invalid or 0) - 1) * length != samples:
            problems.append(f"the analyzer's golden report has {frames} frames of which {invalid or 0} are invalid, ffmpeg decodes {samples}, which are one valid frame of {length} less")
        wanted = HAND_BUILT_SAMPLES[path.stem][0] if path.stem in HAND_BUILT_SAMPLES else MICROSOFT_STANDARD_SAMPLES.get(path.stem)
        if wanted is None:
            problems.append("the golden report counts by the rule fitted to Microsoft's decoder, and no figure of Microsoft's decoder is pinned for the file")
        elif analyzed != wanted:
            problems.append(f"the analyzer's golden report has {analyzed} samples, Microsoft's decoder outputs {wanted}")
    frames, invalid = (statistic_of(streams[0], n) for n in ("Frames", "Invalid Frames"))
    if frames is not None and not invalid and length and (frames - 1) * length != samples:
        problems.append(f"the golden report has {frames} frames of {length} samples, ffmpeg decodes {samples} samples")


# What ffmpeg's decoder says of the hand-built Windows Media Audio streams that are damaged on purpose, in the order of the superframes (the media
# objects are constant bytes, not encoder output), and the samples it decodes: none. The analyzer's golden report has the same: a superframe inside a
# frame, an invalid frame, and a bit offset past the superframe, and no samples; its lost frames lie inside the start trim, so they count as lost
# outside the samples (samples-definition.md, "WMA").
DAMAGED_WMA = {
    "writer-stamp-last": ["nb_frames is 0 bits left 792", "overflow (117 > 116) in spectral RLE, ignoring"],
    "writer-stamp-not-last": ["nb_frames is 0 bits left 792", "overflow (117 > 116) in spectral RLE, ignoring"],
    "fragments-in-two-streams": ["nb_frames is 0 bits left 792", "overflow (117 > 116) in spectral RLE, ignoring", "Invalid last frame bit offset 1092 > buf size 779 (100)"],
}


# Files of Microsoft's encoder with a form of Professional frame that ffmpeg's decoder does not read (docs/design/wma-pro-decoding.md): the reason, and what ffmpeg then does, by a part of the
# problem's text. Exactly these problems are expected of the file; one that does not occur fails the run, and so does any other. The analyzer's samples are held against Microsoft's decoder
# (windows-wma-formats.yml) and, outside these frames, against ffmpeg's (crosscheck_wma_pcm.py, LISTED_FFMPEG).
LONG_FRAMES = "ffmpeg's decoder takes a frame that is longer than its length prefix for a damaged one"
FFMPEG_NOT_READ = {
    "external-windows-wma10pro-cbr-stereo-44k-48-av-long-frames": (LONG_FRAMES, ["frame[4] would have to skip -2443 bits", "ffmpeg outputs 66 frames of 133836 samples"]),
    "external-windows-wma10pro-cbr-stereo-48k-48-av-long-frames": (LONG_FRAMES, ["frame[4] would have to skip -2672 bits"]),
    "external-windows-wma10pro-cbr-stereo-48k-256-lossless-subframe": ("ffmpeg's decoder does not read a lossless subframe", ["ffmpeg outputs 69 frames of 141056 samples"]),
}


# Professional's 32 kbit/s mode (codec data word C6 20; docs/design/wma-pro-decoding.md). FFmpeg's decoder reads these files without a message and outputs the one coded signal on both channels:
# nothing of the stereo part, so the two channels are equal sample for sample, and neither upper band, so its output ends below 8 kHz. Microsoft's decoder is the reference.
LOW_RATE = "external-windows-wma10pro-cbr-32k-"


def check_low_rate(path, problems):
    code, pcm, errors = decode(path, "f32le")
    samples = memoryview(pcm).cast("f")
    if code != 0 or errors:
        problems.append(f"ffmpeg decoding: {errors or code}")
    elif not any(samples) or samples[0::2].tolist() != samples[1::2].tolist():
        problems.append("ffmpeg's two channels of the 32 kbit/s mode are no longer equal, or silent: its decoder has changed")


def without_expected(name, problems):
    """The problems less those FFMPEG_NOT_READ expects of the file, plus one for each it expects that did not occur."""
    if name not in FFMPEG_NOT_READ:
        return problems
    reason, expected = FFMPEG_NOT_READ[name]
    print(f"  expected: {reason}")
    return ([p for p in problems if not any(part in p for part in expected)]
            + [f"listed in FFMPEG_NOT_READ with {part!r}, which did not occur" for part in expected if not any(part in p for p in problems)])


def check_damaged_wma(name, path, problems):
    code, pcm, errors = decode(path, level="warning")
    for message in DAMAGED_WMA[name]:
        if message not in errors:
            problems.append(f"ffmpeg does not report {message!r}; it says {errors.splitlines()[:3]}")
    report = golden_report(path)
    analyzed = sum(s["samples"] for s in report["streams"] if s["codec"].startswith("Windows Media Audio ")) if report else None
    if pcm or analyzed != 0:
        problems.append(f"ffmpeg decodes {len(pcm) // 4} samples, the analyzer's golden report has {analyzed}")


def analyzer_statistic(path, name):
    """A statistic of the Voice stream in the golden report."""
    report = golden_report(path)
    voice = next((n for n in nodes_of(report["root"]) if n["name"] == "Windows Media Audio Voice"), None) if report else None
    stats = next((c for c in voice["children"] if c["name"] == "Statistics"), None) if voice else None
    return next((c.get("value") for c in stats["children"] if c["name"] == name), None) if stats else None


def check_voice_frames(path, problems, pinned=None, analyzer_pinned=None):
    """ffprobe -count_frames decodes the stream: each superframe it decodes is a frame, so the count is the analyzer's superframes (and
    the manifest's, where it pins the count)."""
    code, data = ffprobe_json(path, "-count_frames", "-select_streams", "a:0", "-show_entries", "stream=nb_read_frames")
    counted = int(data["streams"][0].get("nb_read_frames", 0)) if code == 0 and data.get("streams") else None
    # A fixture whose analyzer figure differs from ffmpeg's pins both, with the reason in the manifest.
    expected = analyzer_pinned if analyzer_pinned is not None else counted
    if expected != analyzer_statistic(path, "Superframes"):
        problems.append(f"ffprobe decodes {counted} frames, the analyzer's golden report has {analyzer_statistic(path, 'Superframes')} superframes")
    if pinned is not None and counted != pinned:
        problems.append(f"ffprobe decodes {counted} frames, the manifest pins {pinned}")


def check_voice_decode(name, manifest, path, problems):
    """ffmpeg's decoder against the manifest and the analyzer's report, for a hand-built Voice fixture."""
    crosscheck = manifest["crosscheck"]
    mode = crosscheck["decode"]
    code, pcm, errors = decode(path, level="warning")
    samples = len(pcm) // 2
    analyzed = analyzer_samples(path)
    pins = crosscheck.get("ffmpeg", {})
    if mode != "error":
        check_voice_frames(path, problems, pins.get("superframes"), crosscheck.get("analyzer", {}).get("superframes"))
    if "samples" in pins and samples != pins["samples"]:
        problems.append(f"ffmpeg decodes {samples} samples, the manifest pins {pins['samples']}")
    if mode == "clean":
        # No error at all, though the stream is not what the writer put in: the analysis must agree with what the decoder makes of it.
        if errors:
            problems.append(f"ffmpeg decoding: {errors.splitlines()[0]}")
        if analyzed != samples:
            problems.append(f"the analyzer's golden report has {analyzed} samples, ffmpeg decodes {samples}")
        return
    if mode == "ok":
        if errors:
            problems.append(f"ffmpeg decoding: {errors.splitlines()[0]}")
        if samples != manifest["voice"]["decoded_samples"]:
            problems.append(f"ffmpeg decodes {samples} samples, the writer put in {manifest['voice']['decoded_samples']}")
        if analyzed != samples:
            problems.append(f"the analyzer's golden report has {analyzed} samples, ffmpeg decodes {samples}")
        return
    for message in crosscheck.get("messages", []):
        if message not in errors:
            problems.append(f"ffmpeg does not report {message!r}; it says {errors.splitlines()[:2]}")
    if mode == "error":
        # The decoder does not open: nothing is decoded, and the analyzer states what the container says.
        if samples != 0 or code == 0:
            problems.append(f"ffmpeg decodes {samples} samples (exit status {code}) where it should refuse the configuration")
    elif analyzed != crosscheck.get("analyzer", {}).get("samples", samples):
        problems.append(f"the analyzer's golden report has {analyzed} samples, ffmpeg decodes {samples}"
                        + (f" and the manifest expects the analyzer's {crosscheck['analyzer']['samples']}" if "analyzer" in crosscheck else ""))


# What ffprobe's wmavoice decoder says of each damaged configuration (its wmavoice decoder's initialization), which it opens to read the stream.
VOICE_CONFIG_REJECTED = {
    "voice-config-align": "ffprobe's decoder rejects the configuration: invalid block alignment 0",
    "voice-config-denoise": "ffprobe's decoder rejects the configuration: invalid denoise filter strength 12 (maximum 11)",
    "voice-config-extra": "ffprobe's decoder rejects the configuration: invalid extradata size 50 (should be 46)",
    "voice-config-size": "ffprobe's decoder rejects the configuration: invalid extradata size 45 (should be 46)",
    "voice-config-rate": "ffprobe's decoder rejects the configuration: unsupported sample rate 100 (minimum 322)",
    "voice-config-rate-low": "ffprobe's decoder rejects the configuration: invalid delta pitch range",
    "voice-config-table": "ffprobe's decoder rejects the configuration: invalid VBM tree",
}


def check_protection(name, manifest, path, problems):
    """What ffmpeg and MediaInfo report of the protection objects and the Encrypted Content Flag, against the manifest's objects and the golden report."""
    objects = [o[0] for o in manifest["header_objects"]]
    result = run(["ffprobe", "-v", "warning", "-show_format", "-of", "json", str(path)], text=True)
    for message, object_name in (("Ext DRM protected stream detected", "Extended Content Encryption Object"), ("DRM protected stream detected", "Content Encryption Object")):
        heard = any(line.endswith(message + ", decoding will likely fail!") for line in result.stderr.splitlines())
        # The first message is a part of the second's text only in its tail ("Ext DRM ..." ends with "DRM protected stream detected ...").
        if message == "DRM protected stream detected":
            heard = any("] DRM protected stream detected" in line for line in result.stderr.splitlines())
        if heard != (object_name in objects):
            problems.append(f"ffprobe {'warns' if heard else 'does not warn'} {message!r}, the manifest {'lacks' if heard else 'has'} the {object_name}")
    try:
        tags = json.loads(result.stdout).get("format", {}).get("tags", {}) if result.stdout.strip() else {}
    except json.JSONDecodeError:
        skip(name, "ffprobe's ASF_ tags", VOICE_CONFIG_REJECTED.get(name, "ffprobe fails on the damaged file"))
        tags = None
    report = golden_report(path)
    encryption = next((n for n in nodes_of(report["root"]) if n["name"] == "Content Encryption Object"), None) if report else None
    exported = {k: v for k, v in (tags or {}).items() if k.startswith("ASF_")}
    if tags is None:
        pass
    elif encryption is None:
        if exported:
            problems.append(f"ffprobe exports {sorted(exported)} without a Content Encryption Object")
    else:
        for tag, field in (("ASF_Protection_Type", "Protection Type"), ("ASF_Key_ID", "Key ID"), ("ASF_License_URL", "License URL")):
            wanted = next((c.get("value") for c in encryption["children"] if c["name"] == field), None)
            if exported.get(tag) != wanted:
                problems.append(f"ffprobe's {tag} is {exported.get(tag)!r}, the analyzer's {field} {wanted!r}")
    if tool("mediainfo"):
        tracks = mediainfo_tool.read_or_problem(path, problems)
        if tracks is None:
            return
        audio = tracks["Audio"]
        flagged = [s["encrypted"] for s in manifest["streams"] if "tag" in s]
        if len(audio) == len(flagged):
            for track, flag in zip(audio, flagged):
                if (track.get("Encryption") == "Encrypted") != flag:
                    problems.append(f"MediaInfo's Encryption is {track.get('Encryption')!r} for a stream whose flag is {flag}")
        else:
            problems.append(f"MediaInfo finds {len(audio)} audio tracks, the manifest {len(flagged)}")


def check_markers(path, problems):
    """ffmpeg's ASF demuxer exports the Marker Object's entries as chapters: their start times and titles are
    the golden report's markers' presentation times and descriptions. It reads no Script Command Object, so the commands have no second reading here."""
    report = golden_report(path)
    markers = [n for n in nodes_of(report["root"]) if n["name"] == "Marker" and any(c["name"] == "Presentation Time" for c in n.get("children", []))] if report else []
    if not markers:
        return False
    code, data = ffprobe_json(path, "-show_chapters")
    if code != 0:
        problems.append("ffprobe -show_chapters failed")
        return True
    got = [(int(c["start"]), c.get("tags", {}).get("title", "")) for c in data.get("chapters", [])]
    want = []
    for n in markers:
        time = next(c["value"] for c in n["children"] if c["name"] == "Presentation Time")
        description = next((c["value"] for c in n["children"] if c["name"] == "Marker Description"), "")
        want.append((round(float(time) * 10_000_000), description))
    if got != want:
        problems.append(f"ffprobe's chapters are {got}, the golden report's markers {want}")
    return True


def check_spread(manifest, path, problems):
    """Spread audio (section 9.1.1) of a PCM stream, decoded by ffmpeg: its output is the media objects' bytes as they are where the manifest says
    "as is" and the same bytes in another order where it says "descrambled" (observed behavior). ffmpeg reorders only objects of the span times the virtual
    packet length: for any other size it prints the message the manifest names ("spread_message") and passes them as they are. The analyzer's rule
    (SpreadAudio.Scrambles) is checked against the manifest's "rule_scrambles" by AsfSpreadTests."""
    data = path.read_bytes()
    raw = b"".join(data[offset:offset + length] for o in manifest["media_objects"] for offset, length in o[4])
    code, pcm, errors = decode(path)
    message = manifest["crosscheck"].get("spread_message")
    # ffmpeg's repeat line is "Last message repeated N times"; any other line next to the named message is an error of its own.
    others = [line for line in errors.splitlines() if message is None or (message not in line and "Last message repeated" not in line)]
    if code != 0 or others or (message is not None and message not in errors):
        problems.append(f"ffmpeg decoding: {errors or code}" + (f", expected the message {message!r}" if message else ""))
    elif manifest["crosscheck"]["spread"] == "as is":
        if pcm != raw:
            problems.append("ffmpeg's output is not the media objects' bytes as they are")
    elif pcm == raw or sorted(pcm) != sorted(raw):
        problems.append(f"ffmpeg's output is not the media objects' bytes in another order ({len(pcm)} of {len(raw)} bytes, equal: {pcm == raw})")


def check_hand_built(name, manifest, path, problems):
    crosscheck = manifest.get("crosscheck", {})
    check_protection(name, manifest, path, problems)
    if "voice" in manifest or crosscheck.get("decode"):
        check_voice_decode(name, manifest, path, problems)
    if name in DAMAGED_WMA:
        check_damaged_wma(name, path, problems)
    if not crosscheck.get("ffprobe"):
        skip(name, "ffprobe" if crosscheck.get("decode") else "ffprobe and ffmpeg", crosscheck.get("reason", "the fixture is damaged on purpose"))
        return
    code, data = ffprobe_json(path, "-show_streams", "-show_packets")
    if code != 0:
        problems.append("ffprobe failed")
        return
    streams = {s["number"]: s for s in manifest["streams"]}
    audio = [s for s in manifest["streams"] if "tag" in s]
    # An attached picture (WM/Picture) is a video stream of its own to ffmpeg.
    data["streams"] = [e for e in data.get("streams", []) if not e.get("disposition", {}).get("attached_pic")]
    if len(data["streams"]) != len(manifest["streams"]):
        problems.append(f"ffprobe finds {len(data['streams'])} streams, the manifest {len(manifest['streams'])}")
    # ffmpeg numbers the streams in the order of their Stream Properties Objects.
    order = {e["index"]: manifest["streams"][e["index"]]["number"] for e in data.get("streams", []) if e["index"] < len(manifest["streams"])}
    for entry in data.get("streams", []):
        number = order.get(entry["index"])
        expected = streams.get(number)
        if expected and "tag" in expected and entry.get("codec_type") == "audio":
            if int(entry["channels"]) != expected["channels"] or int(entry["sample_rate"]) != expected["rate"]:
                problems.append(f"stream {number}: ffprobe says {entry['channels']} channels at {entry['sample_rate']} Hz, the manifest {expected['channels']} at {expected['rate']}")
    got = sorted((order[p["stream_index"]], int(p["size"]), round(float(p.get("pts_time", 0)) * 1000)) for p in data.get("packets", []) if p["stream_index"] in order)
    # The objects the container hands over cut (a sixth element) are objects ffmpeg's demuxer never returns.
    want = sorted((o[0], o[2], o[3] - manifest["file"]["preroll"]) for o in manifest["media_objects"] if len(o) <= 5)
    if len(got) != len(want):
        problems.append(f"ffprobe reads {len(got)} packets, the model {len(want)} media objects")
    else:
        for g, w in zip(got, want):
            if g != w:
                problems.append(f"packet of stream {g[0]}: ffprobe has size {g[1]} at {g[2]} ms, the model {w[1]} at {w[2]} ms")
                break
    check_markers(path, problems)
    if "spread" in crosscheck:
        check_spread(manifest, path, problems)
    elif audio and all(s["tag"] == 1 for s in audio) and len(audio) == len(manifest["streams"]):
        code, pcm, errors = decode(path)
        if code != 0 or errors:
            problems.append(f"ffmpeg decoding: {errors or code}")
    if audio and len(audio) == 1 and audio[0]["tag"] in (0x0160, 0x0161):
        # Only a fixture derived from ffmpeg's encoder holds real superframes; the others carry placeholder media objects.
        if "derived" not in manifest:
            skip(name, "ffmpeg decoding", "the media objects are not Windows Media Audio superframes")
        else:
            code, pcm, errors = decode(path)
            if code != 0 or errors:
                problems.append(f"ffmpeg decoding: {errors or code}")
            else:
                check_standard_frames(path, len(pcm) // (2 * audio[0]["channels"]), problems)
                if crosscheck.get("wma_noise_line"):
                    check_noise_line(pcm, audio[0]["channels"], crosscheck["wma_noise_line"], problems)
    if crosscheck.get("wma_frames"):
        # The frames of a Professional stream written without the length prefix, which ffmpeg reads one packet late (flushed_frames).
        check_wma_frames(path, crosscheck["wma_frames"], problems)
    if audio and all(s["tag"] == 0x000A for s in audio):
        check_mediainfo(name, path, data["streams"][0], problems, golden_report(path), count_samples=crosscheck.get("decode") == "ok")


def check_external_ffmpeg(name, manifest, path, problems, with_mediainfo=True):
    expected = manifest["ffprobe"]
    code, data = ffprobe_json(path, "-show_streams")
    if code != 0:
        problems.append("ffprobe failed")
        return
    stream = data["streams"][0]
    for key, field in (("codec", "codec_name"), ("channels", "channels"), ("rate", "sample_rate"), ("bit_rate", "bit_rate")):
        if str(expected[key]) != str(stream[field]):
            problems.append(f"ffprobe {field} is {stream[field]}, the manifest {expected[key]}")
    code, packets = ffprobe_json(path, "-select_streams", "0", "-show_packets")
    sizes = sorted({int(p["size"]) for p in packets["packets"]})
    if len(packets["packets"]) != expected["packets"] or sizes != expected["packet_sizes"]:
        problems.append(f"ffprobe reads {len(packets['packets'])} packets of {sizes}, the manifest {expected['packets']} of {expected['packet_sizes']}")
    code, pcm, errors = decode(path)
    samples = len(pcm) // (2 * expected["channels"])
    if code != 0 or errors:
        problems.append(f"ffmpeg decoding: {errors or code}")
    if samples != expected["decoded_samples"]:
        problems.append(f"ffmpeg decodes {samples} samples, the manifest {expected['decoded_samples']}")
    if expected["codec"] in ("wmav1", "wmav2"):
        check_standard_frames(path, samples, problems)
    if expected["codec"] in ("mp2", "mp3", "ac3", "pcm_s16le", "pcm_f32le", "pcm_alaw", "pcm_mulaw") and (report := golden_report(path)) is not None:
        # The MPEG audio and AC-3 frames and the PCM samples are the analyzer's: its samples are the samples ffmpeg decodes.
        if report["streams"][0]["samples"] != samples:
            problems.append(f"the golden report counts {report['streams'][0]['samples']} samples, ffmpeg decodes {samples}")
    if with_mediainfo:
        check_mediainfo(name, path, stream, problems, golden_report(path))


def golden_report(path):
    """The report the analyzer wrote for the fixture (checked by the tests), which carries what
    the parser says about the file: MediaInfo's figures are compared with it."""
    golden = path.with_suffix(".report.json")
    return mediainfo_tool.plain(json.loads(golden.read_text(encoding="utf-8")))[0] if golden.exists() else None


def nodes_of(node):
    yield node
    for child in node.get("children", []):
        yield from nodes_of(child)


def named(report, name, under=None):
    """The value of the first node called name (below the first node called under)."""
    start = next((n for n in nodes_of(report["root"]) if n["name"] == under), None) if under else report["root"]
    return next((n.get("value") for n in nodes_of(start) if n["name"] == name), None) if start else None


def check_against_report(audio, general, report, problems):
    """MediaInfoLib's File_Wm_Elements.cpp (BSD-2-Clause) reads the same header fields; every
    figure it states is compared with the parser's node for it."""
    stream = report["streams"][0]
    is_vbr = named(report, "IsVBR")
    # ffmpeg's ASF muxer writes the attributes it copies as Unicode strings (the external-ffmpeg remuxes), and neither the analyzer nor MediaInfo takes the
    # bit rate mode from a string: an ffmpeg remux's IsVBR is "0" or "1" as text, and MediaInfo states no mode for it.
    if is_vbr is not None and not isinstance(is_vbr, str):
        # The header's own statement: the stream's isVbr follows the Bitrate Mode decision, which the frames' bitrates may decide against it.
        parser = "VBR" if is_vbr else "CBR"
        for kind, track in (("audio", audio), ("overall", general)):
            mode = track.get("BitRate_Mode" if kind == "audio" else "OverallBitRate_Mode")
            if mode != parser:
                problems.append(f"MediaInfo's {kind} bit rate mode is {mode}, the parser's {parser} (IsVBR {is_vbr})")
    codec, description = named(report, "Codec Name"), named(report, "Codec Description")
    if codec is not None:
        wanted = f"{codec} - {description}" if description else codec
        if audio.get("CodecID_Description") != wanted:
            problems.append(f"MediaInfo's description of the codec is {audio.get('CodecID_Description')!r}, the Codec List's {wanted!r}")
    # MediaInfo names MPEG Layer III's profile "Layer 3" and Layer II's "Layer 2", A-law "A-Law" and mu-law "U-Law" (it states none for AC-3 and PCM).
    profile = {"Windows Media Audio Professional": "Pro", "Windows Media Audio Lossless": "Lossless", "Windows Media Audio Voice": "Voice", "MPEG-1 Layer III": "Layer 3", "MPEG-1 Layer II": "Layer 2", "A-law": "A-Law", "Mu-law": "U-Law"}.get(stream["codec"])
    if audio.get("Format_Profile") != profile:
        problems.append(f"MediaInfo's format profile is {audio.get('Format_Profile')}, the parser's codec {stream['codec']}")
    title, author = named(report, "Title", "Content Description Object"), named(report, "Author", "Content Description Object")
    if title and general.get("Title") != title:
        problems.append(f"MediaInfo's title is {general.get('Title')!r}, the parser's {title!r}")
    if author and general.get("Performer") != author:
        problems.append(f"MediaInfo's performer is {general.get('Performer')!r}, the parser's author {author!r}")
    created = named(report, "Creation Date", "File Properties Object")
    if isinstance(created, str) and created.startswith("20") and general.get("Encoded_Date") != created.split(".")[0] + " UTC":
        problems.append(f"MediaInfo's encoded date is {general.get('Encoded_Date')}, the File Properties' creation date {created}")
    maximum = named(report, "Maximum Bitrate", "File Properties Object")
    if maximum and general.get("OverallBitRate_Maximum") != str(maximum):
        problems.append(f"MediaInfo's maximum overall bit rate is {general.get('OverallBitRate_Maximum')}, the File Properties' {maximum} bps")


def check_mediainfo(name, path, stream, problems, report=None, count_samples=True):
    if not tool("mediainfo"):
        skip(name, "MediaInfo", "mediainfo is not installed")
        return
    tracks = mediainfo_tool.read_or_problem(path, problems, full=True)
    if tracks is None:
        return
    general = tracks["General"]
    audio = tracks["Audio"][0]
    if general.get("Format") != "Windows Media":
        problems.append(f"MediaInfo's container is {general.get('Format')}")
    if int(audio["Channels"]) != int(stream["channels"]) or int(audio["SamplingRate"]) != int(stream["sample_rate"]):
        problems.append(f"MediaInfo says {audio['Channels']} channels at {audio['SamplingRate']} Hz, ffprobe {stream['channels']} at {stream['sample_rate']}")
    # MPEG Layer III is the format tag 0x0055 and Layer II 0x0050, and ffmpeg writes AC-3 as 0x2000 or, for six channels, the extensible format (MediaInfo gives that tag, FFFE); it writes
    # PCM as 0x0001 for up to two channels, the extensible format for more, and floating point as the extensible format.
    tags = {"wmav1": "160", "wmav2": "161", "wmapro": "162", "wmalossless": "163", "wmavoice": "A", "mp3": "55", "mp2": "50", "pcm_s16le": "1" if int(stream["channels"]) < 3 else "FFFE", "pcm_f32le": "FFFE", "pcm_alaw": "6", "pcm_mulaw": "7", "ac3": "2000" if int(stream["channels"]) < 6 else "FFFE"}
    if tags.get(stream["codec_name"]) != audio.get("CodecID"):
        problems.append(f"MediaInfo's codec ID is {audio.get('CodecID')}, ffprobe's codec {stream['codec_name']}")
    if abs(float(audio["Duration"]) - float(stream.get("duration", audio["Duration"]))) > 0.01:
        problems.append(f"MediaInfo's duration is {audio['Duration']}, ffprobe's {stream['duration']}")
    if report is not None:
        check_against_report(audio, general, report, problems)
        if stream["codec_name"] == "wmavoice":
            check_voice_against_report(audio, report, problems, count_samples)


def check_voice_against_report(audio, report, problems, count_samples=True):
    """MediaInfoLib reads a Voice stream's format tag and the container's figures only: Format "WMA", Format_Profile "Voice" and the
    CodecID "A" are the tag 0x000A (checked above), BitRate the nominal bitrate, SamplingCount the container's duration times the rate."""
    stream = report["streams"][0]
    nominal = named(report, "Nominal Bitrate", "Windows Media Audio Voice")
    if nominal is not None and audio.get("BitRate") != str(round(nominal * 1000)):
        problems.append(f"MediaInfo's bit rate is {audio.get('BitRate')}, the analyzer's nominal bitrate {nominal} kbps")
    if audio.get("Format") != "WMA":
        problems.append(f"MediaInfo's format is {audio.get('Format')}, expected WMA for the format tag 0x000A")
    count = int(audio.get("SamplingCount", 0))
    # The superframes a damaged stream loses are in the container's duration and not in the analyzer's samples.
    if count_samples and stream.get("samples") and abs(count - stream["samples"]) > stream["sampleRate"] // 100:
        problems.append(f"MediaInfo's sampling count is {count}, the analyzer's samples {stream['samples']}")


def check_windows(name, provenance, path, problems):
    code, data = ffprobe_json(path, "-show_streams")
    if code != 0:
        problems.append("ffprobe failed")
        return
    stream = data["streams"][0]
    # The manifest's ffprobe block (packets, packet sizes, decoded samples, bit rate) is re-derived from the file.
    check_external_ffmpeg(name, json.loads((DIRECTORY / (name + ".expected.json")).read_text(encoding="utf-8")), path, problems, with_mediainfo=False)
    request = provenance["input"]
    actual = provenance["actual"]
    if int(stream["channels"]) != actual["channels"] or int(stream["sample_rate"]) != actual["rate"]:
        problems.append(f"ffprobe says {stream['channels']} channels at {stream['sample_rate']} Hz, the provenance {actual['channels']} at {actual['rate']}")
    if provenance["encoder"]["path"] == "wmf-sdk" and (int(stream["channels"]) != request["channels"] or int(stream["sample_rate"]) != request["rate"]):
        problems.append(f"ffprobe says {stream['channels']} channels at {stream['sample_rate']} Hz, the request to the SDK was {request['channels']} at {request['rate']}")
    if stream["codec_name"] == "wmalossless":
        bits = request["bits"]
        code, pcm, errors = decode(path, "s16le" if bits == 16 else "s32le")
        if code != 0 or errors:
            problems.append(f"ffmpeg decoding: {errors or code}")
        else:
            width = 2 if bits == 16 else 4
            with tempfile.TemporaryDirectory() as tmp:
                wav = pathlib.Path(tmp) / "input.wav"
                wma_signals.write(wav, request["rate"], request["channels"], bits, request["seconds"], request["signal"])
                import wave
                with wave.open(str(wav), "rb") as w:
                    original = w.readframes(w.getnframes())
            if bits == 24:
                original = b"".join(b"\0" + original[i:i + 3] for i in range(0, len(original), 3))
            if len(pcm) != len(original):
                problems.append(f"the decoded length is {len(pcm)} bytes, the input signal's {len(original)}")
            elif pcm != original:
                problems.append("the decoded samples differ from the input signal")
    else:
        code, pcm, errors = decode(path)
        if code != 0 or errors:
            problems.append(f"ffmpeg decoding: {errors or code}")
        elif stream["codec_name"] == "wmavoice":
            listed = VOICE_COUNT_DIFFERENCES.get(name)
            if listed is None:
                if analyzer_samples(path) != len(pcm) // 2:
                    problems.append(f"the analyzer's golden report has {analyzer_samples(path)} samples, ffmpeg decodes {len(pcm) // 2}")
                check_voice_frames(path, problems)
            else:
                (samples, superframes), (ffmpeg_samples, ffmpeg_frames) = listed
                if (analyzer_samples(path), len(pcm) // 2) != (samples, ffmpeg_samples):
                    problems.append(f"the analyzer's golden report has {analyzer_samples(path)} samples and ffmpeg decodes {len(pcm) // 2}, the listed difference is {samples} and {ffmpeg_samples}")
                check_voice_frames(path, problems, ffmpeg_frames, superframes)
    if name.startswith(LOW_RATE):
        check_low_rate(path, problems)
    if stream["codec_name"] in ("wmapro", "wmalossless"):
        check_wma_frames(path, {"wmapro": "Windows Media Audio Professional", "wmalossless": "Windows Media Audio Lossless"}[stream["codec_name"]], problems)
    check_mediainfo(name, path, stream, problems, golden_report(path))


def trim_of(frame):
    """The trims a Frame node of the golden report states: (at the start, at the end)."""
    trim = next((c.get("value", "none") for c in frame.get("children", []) if c["name"] == "Trim"), "none")
    if trim == "none":
        return 0, 0
    match = re.fullmatch(r"(?:(\d+) samples?|none) at the start, (\d+) at the end", trim)
    return int(match.group(1) or 0), int(match.group(2))


def frame_sizes(frame, length):
    """The first and last subframe size of each channel of a Professional Frame node: the Tile Header's "Channel c Subframes" lists,
    or one subframe of the whole frame where it has none."""
    tile = next(c for c in frame["children"] if c["name"] == "Tile Header")
    lists = [[int(x) for x in c["value"].split(",")] for c in tile.get("children", [])] or [[length]]
    return [x[0] for x in lists], [x[-1] for x in lists]


def pro_rule_samples(report, frames, length):
    """The samples Microsoft's decoder outputs by the rule of docs/design/wma-pro-format.md ("What Encspect reports"), worked out from the golden
    report's frames, or None where the rule does not apply to the stream: a finding of the WMA parser other than the information that the last packet
    ends in an unfinished frame, no frame read, an end trim in a frame but the last or a start trim in a frame but the first, or a one-frame stream
    with an end trim. Streams without the length prefix are counted by it, their last packet's frames read."""
    if any(f["code"].startswith("wma.") and f["code"] != "wma.frame-unfinished" for f in report["findings"]):
        return None
    valid = [f for f in frames if not str(f.get("value", "")).startswith("invalid")]
    if not valid:
        return None
    trims = [trim_of(f) for f in valid]
    stated = next((c.get("value", "none") for c in valid[0]["children"] if c["name"] == "Trim"), "none")
    has_start = bool(re.match(r"\d+ samples? at the start", stated))
    if any(t[0] for t in trims[1:]) or any(t[1] for t in trims[:-1]) or (len(valid) == 1 and trims[0][1]):
        return None
    n = len(valid)
    first, last = frame_sizes(valid[0], length)[0], frame_sizes(valid[-1], length)[1]
    end = n * length + (length - max(last)) // 2
    if n >= 2:
        previous_end = (n - 1) * length + (length - max(frame_sizes(valid[-2], length)[1])) // 2
        end_cut = min(trims[-1][1], end - previous_end)
    else:
        end_cut = trims[-1][1]
    start_cut = trims[0][0] if has_start else length // 2 + max(first) // 2
    return max(0, end - start_cut - end_cut)


def flushed_frames(report, stream):
    """The numbers of the frames ffmpeg never reads: those that start in the last packet of a Professional stream without the length prefix,
    which the analyzer reads after the last packet from the run it leaves (ffmpeg reads a packet's frames when the next packet arrives)."""
    if named(report, "HasLengthPrefix", stream["name"]) is not False:
        return set()
    packets = next((c for c in stream.get("children", []) if c["name"] == "Packets"), {}).get("children", [])
    frames = next((c for c in stream.get("children", []) if c["name"] == "Frames"), {}).get("children", [])
    if not packets:
        return set()
    return {i for i, f in enumerate(frames) if f["offset"] >= packets[-1]["offset"]}


def check_wma_frames(path, codec, problems):
    """The sample count of each frame ffmpeg's decoder outputs (framecrc's duration column) against the golden report's frames; where the
    frames start and end in the file is not compared. Their total is ffmpeg's count, which the frames give (the frames' count).
    Professional's first frame only fills the overlap of the transform and is not output; the frames that start in the last packet of a stream
    without the length prefix are not read by ffmpeg and are left out of the comparison (flushed_frames); a trim of a frame's whole length or more removes
    the frame. Lossless outputs every frame less the trim at its end (the trim at the start is read and not applied).
    The golden report's samples are ffmpeg's count, except for a Professional stream the rule of Microsoft's decoder applies to (pro_rule_samples):
    there they are that rule's figure, which differs from ffmpeg's where the last frame ends in subframes smaller than the frame."""
    report = golden_report(path)
    if report is None:
        return
    stream = next((n for n in nodes_of(report["root"]) if n["name"] == codec), None)
    frames = next((c for c in stream.get("children", []) if c["name"] == "Frames"), None) if stream else None
    length = named(report, "Frame Length", codec)
    if frames is None or length is None:
        problems.append(f"the golden report has no frames for {codec}")
        return
    expected = []
    skipped_first = codec == "Windows Media Audio Lossless"
    unread = flushed_frames(report, stream) if codec == "Windows Media Audio Professional" else set()
    for number, frame in enumerate(frames.get("children", [])):
        if str(frame.get("value", "")).startswith("invalid") or number in unread:
            continue
        start, end = trim_of(frame)
        if not skipped_first:
            skipped_first = True
            continue
        output = length
        if codec == "Windows Media Audio Professional":
            output = 0 if start >= output else output - start
        output = 0 if end >= output else output - end
        if output:
            expected.append(output)
    result = run(["ffmpeg", "-v", "error", "-i", str(path), "-map", "0:a:0", "-f", "framecrc", "-"], text=True)
    durations = [int(line.split(",")[3]) for line in result.stdout.splitlines() if line and not line.startswith("#")]
    if durations != expected:
        first = next((i for i, (a, b) in enumerate(zip(durations, expected)) if a != b), min(len(durations), len(expected)))
        problems.append(f"ffmpeg outputs {len(durations)} frames of {sum(durations)} samples, the golden report's frames give {len(expected)} of {sum(expected)} (the first difference is frame {first})")
    wanted = pro_rule_samples(report, frames.get("children", []), length) if codec == "Windows Media Audio Professional" else None
    if wanted is None:
        wanted = sum(durations)
    if report["streams"][0]["samples"] != wanted:
        problems.append(f"the golden report has {report['streams'][0]['samples']} samples, {'the rule of Microsoft' + chr(39) + 's decoder gives' if wanted != sum(durations) else 'ffmpeg outputs'} {wanted}")


def check_pinned_standard():
    """The golden reports' samples of the committed standard files equal what Microsoft's decoder output (MICROSOFT_STANDARD_SAMPLES). Needs no tool,
    so it holds the external-windows-* files, which the loop below leaves to check_windows, as well as the remuxes."""
    failures = 0
    for name, wanted in sorted(MICROSOFT_STANDARD_SAMPLES.items()):
        report = golden_report(DIRECTORY / (name + ".wma"))
        analyzed = report["streams"][0]["samples"] if report and len(report["streams"]) == 1 else None
        if analyzed != wanted:
            print(f"{name}: FAIL the golden report has {analyzed} samples, Microsoft's decoder outputs {wanted}")
            failures += 1
    print(f"{len(MICROSOFT_STANDARD_SAMPLES) - failures} of {len(MICROSOFT_STANDARD_SAMPLES)} pinned figures of Microsoft's decoder equal the golden reports' samples")
    return failures


def main():
    pinned_failures = check_pinned_standard()
    if not tool("ffprobe") or not tool("ffmpeg"):
        print("ffmpeg and ffprobe are needed.")
        return 1
    tool_versions.require("ffmpeg", "ffprobe")
    if tool("mediainfo"):
        mediainfo_tool.require()
    wanted = set(sys.argv[1:])
    failures = 0
    checked = 0
    for manifest_path in sorted(DIRECTORY.glob("*.expected.json")):
        name = manifest_path.name[:-len(".expected.json")]
        if wanted and name not in wanted or name.startswith("external-windows-"):
            continue
        manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
        path = next(DIRECTORY.glob(name + ".[aw][sm][fa]"), None)
        print(name)
        problems = []
        if name.startswith(("external-ffmpeg-", "external-remux-ffmpeg-", "external-msaudio-")):
            check_external_ffmpeg(name, manifest, path, problems)
        else:
            check_hand_built(name, manifest, path, problems)
        checked += 1
        for problem in problems:
            print(f"  FAIL {problem}")
        failures += bool(problems)
    for provenance_path in sorted(DIRECTORY.glob("external-windows-*.provenance.json")):
        name = provenance_path.name[:-len(".provenance.json")]
        if wanted and name not in wanted:
            continue
        print(name)
        problems = []
        check_windows(name, json.loads(provenance_path.read_text(encoding="utf-8")), DIRECTORY / (name + ".wma"), problems)
        problems = without_expected(name, problems)
        checked += 1
        for problem in problems:
            print(f"  FAIL {problem}")
        failures += bool(problems)
    if not any(DIRECTORY.glob("external-windows-*.provenance.json")):
        skip("external-windows-*", "ffprobe, ffmpeg and MediaInfo", "no Microsoft-encoded fixtures are committed yet (import_windows_wma_fixtures.py)")
    print(f"{checked} fixtures checked, {failures} failed, {len(SKIPS)} checks skipped.")
    return 1 if failures or pinned_failures else 0


if __name__ == "__main__":
    sys.exit(main())
