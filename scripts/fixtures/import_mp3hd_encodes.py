#!/usr/bin/env python3
"""Makes the encodes of the mp3HD encoder 1.5.0 (mp3hdEncoder, Technicolor and Fraunhofer IIS, Linux build) in tests/fixtures/mpeg-audio/mp3hd.

    python3 scripts/fixtures/import_mp3hd_encodes.py path/to/mp3hdEncoder [name ...]

The encodes are not reproducible in CI: the program is under a license that forbids distributing it, so it is never committed, only the files it wrote, with its
SHA-256. The signals are the project's own, generated here, 16 bits; each manifest holds the SHA-256 of its samples (little endian, interleaved), which a lossless
decoder must give back. The first three encodes predate the generator: their signals are not here, and their hashes are of what Fraunhofer's mp3HD decoder, run as
a black box, writes for them. They are kept as they are.

For each encode the script writes external-mp3hd-<name>.mp3, its .provenance.json and its .expected.json (the manifest the MPEG fixture tests check), with the
packets ffprobe finds. Without names, all are made.
"""

import array
import hashlib
import json
import math
import pathlib
import random
import shutil
import subprocess
import sys
import tempfile
import wave

import make_external_mpeg_fixtures as external
import vbr_tags

ROOT = pathlib.Path(__file__).resolve().parents[2]
OUT = ROOT / "tests" / "fixtures" / "mpeg-audio" / "mp3hd"
ENCODER_SHA256 = "61d75dd27e226b18afcdc7c2bfc4166e7fbe7789bf7d558dd54d324a8439d9cd"


# The signals: a function of the sample's time and the channel, clipped to 16 bits.
def chord(noise, t, channel):
    return 3000 * math.sin(2 * math.pi * 330 * (channel + 1) * t) + noise.gauss(0, 200)


def clicks(noise, t, channel):
    since = t % 0.09
    return 26000 * math.exp(-since * 900) * noise.uniform(-1, 1) + noise.gauss(0, 30)


def left_clicks(noise, t, channel):
    return clicks(noise, t, channel) if channel == 0 else 2000 * math.sin(2 * math.pi * 440 * t)


def loud_noise(noise, t, channel):
    return noise.uniform(-22000, 22000)


def low_tone(noise, t, channel):
    return 32000 * math.sin(2 * math.pi * (60 + 10 * channel) * t)


def silence(noise, t, channel):
    return 0


def one_silent(noise, t, channel):
    return chord(noise, t, 0) if channel == 0 else 0


def opposite(noise, t, channel):
    value = 8000 * math.sin(2 * math.pi * 500 * t) + 4000 * math.sin(2 * math.pi * 3100 * t)
    return value if channel == 0 else -value


def high_tones(noise, t, channel):
    # Different tones high up in the two channels, which a low bit rate at 32 kHz codes as intensity stereo.
    return 5000 * math.sin(2 * math.pi * 9000 * t) * (1 + channel) + 4000 * math.sin(2 * math.pi * 12000 * t) * (2 - channel) + noise.gauss(0, 1500)


def mostly_silent(noise, t, channel):
    return chord(noise, t, channel) if t % 1.0 < 0.03 else 0


# name -> (arguments, sample rate, channels, samples, signal, what the signal is)
SIGNALS = {
    "clicks-st44-cbr128": (["-br", "128000"], 44100, 2, 11025, clicks, "0.25 s of decaying noise clicks in both channels"),
    "clicks-st44-cbr320": (["-br", "320000"], 44100, 2, 11025, clicks, "0.25 s of decaying noise clicks in both channels"),
    "left-clicks-st44-cbr128": (["-br", "128000"], 44100, 2, 11025, left_clicks, "0.25 s of noise clicks in the left channel beside a tone"),
    "noise-st44-cbr128": (["-br", "128000"], 44100, 2, 8820, loud_noise, "0.2 s of loud noise (peaks of 22,000)"),
    "tone-st44-cbr320": (["-br", "320000"], 44100, 2, 11025, low_tone, "0.25 s of loud low tones"),
    "high-st32-cbr80": (["-br", "80000"], 32000, 2, 8000, high_tones, "0.25 s of high tones and noise, different in the two channels"),
    "chord-st48-vbr2": (["-mode", "2"], 48000, 2, 12000, chord, "0.25 s of a stereo chord and noise"),
    "chord-mo32-cbr64": (["-br", "64000"], 32000, 1, 8000, chord, "0.25 s of a mono chord and noise"),
    "silence-st44": (["-br", "128000"], 44100, 2, 8820, silence, "0.2 s of silence"),
    "one-silent-st44": (["-br", "128000"], 44100, 2, 8820, one_silent, "0.2 s of a chord in the left channel and silence in the right"),
    "opposite-st44": (["-br", "128000"], 44100, 2, 8820, opposite, "0.2 s of two tones, the right channel the left inverted"),
    "one-sample-st44": (["-br", "128000"], 44100, 2, 1, chord, "one sample"),
    "samples-1151-st44": (["-br", "128000"], 44100, 2, 1151, loud_noise, "1151 samples of loud noise (peaks of 22,000)"),
    "samples-1344-st44": (["-br", "128000"], 44100, 2, 1344, chord, "1344 samples of a chord and noise"),
    "sparse-5s-st44": (["-br", "128000"], 44100, 2, 242550, mostly_silent, "5.5 s, silent but for 30 ms of a chord each second"),
    "comment-mo44-cbr64": (["-br", "64000", "-com", "A comment of the encoder"], 44100, 1, 6615, chord, "0.15 s of a mono chord and noise"),
}
# The first three: name -> (arguments, sample rate, channels, signal, SHA-256 of the decoded samples)
FIRST = {
    "st44-cbr128": (["-br", "128000"], 44100, 2, "1 s of a stereo chord and noise", "1f98cae4d824cfd7505326cf34b7fd1bbcd8f24b24a4aacc3b0ec8e3445907f2"),
    "mo48-cbr64": (["-br", "64000"], 48000, 1, "1 s of a mono chord and noise", "75307610e09c2f67a71c5d8e4172aeb095efa74ec043d4fb3daceb1eb294d4f5"),
    "st44-title": (["-br", "128000", "-Title", "Signal", "-Artist", "Encspect"], 44100, 2, "the same signal as external-mp3hd-st44-cbr128, with a title and an artist", "1f98cae4d824cfd7505326cf34b7fd1bbcd8f24b24a4aacc3b0ec8e3445907f2"),
}


def samples_of(name, rate, channels, count, signal):
    noise = random.Random(name)
    pcm = array.array("h", (max(-32768, min(32767, int(signal(noise, i / rate, channel)))) for i in range(count) for channel in range(channels)))
    if sys.byteorder == "big":
        pcm.byteswap()
    return pcm.tobytes()


# The golden reports of these four show every frame; the others' leave the frames out, which keeps them small. Between them they have intensity
# stereo, short blocks, and stuffed and unchecked check fields.
SHOWS_FRAMES = {"chord-mo32-cbr64", "high-st32-cbr80", "clicks-st44-cbr128", "tone-st44-cbr320"}


def take(name, arguments, rate, channels, description, source_sha256, target):
    stem = f"external-mp3hd-{name}"
    command = ["mp3hdEncoder", *arguments]
    data = target.read_bytes()
    start, length = external.first_frame(data)
    end = len(data) - (128 if data[-128:-125] == b"TAG" else 0)
    tag = vbr_tags.read(data[start:start + length], data[start + length:end])
    tag["frame_offset"] = start
    header = data[start + length:start + length + 4]
    mode = "Mono" if channels == 1 else "Joint stereo"
    bitrate = int(arguments[1]) // 1000 if arguments[0] == "-br" else None
    manifest = {
        "description": f"mp3hdEncoder 1.5.0 {' '.join(arguments)} on {description} at {rate} Hz. The ID3v2.4 tag holds the lossless data in an XHD3 frame before the MP3 stream.",
        "source_sha256": source_sha256,
        "crosscheck": True,
        "encoder": {"command": command, "version": "1", "layer": 3, "sample_rate": rate, "channel_mode": mode, "bitrate": bitrate, "info_frame": True, "enhancement": None},
        "ffprobe_packets": external.ffprobe_packets(target),
    }
    # The encoder writes a Xing header frame after the ID3v2 tag, which ffprobe does not list; an ID3v1 tag ends a titled file.
    manifest["vbr_header"] = tag
    manifest["vbr_header_fields"] = vbr_tags.report_fields(tag)
    manifest["vbr_findings"] = [{"code": code, "contains": contains} for code, contains in vbr_tags.findings(tag, start, audio_header=header)]
    manifest["detected_encoder"] = {"name": "Fraunhofer", "confidence": "Medium"}
    manifest["mp3guessenc_stream"] = external.guessenc_stream(target)
    manifest["mp3guessenc_guess"] = external.guessenc_guess(target)
    manifest["mp3guessenc_encoder_string"] = external.guessenc_tag_lines(target).get("Encoder string")
    manifest["enhancement"] = None
    if (ofl := external.guessenc_ofl(target)) is not None:
        manifest["mp3guessenc_ofl"] = ofl
    # The stream is reported as mp3HD, whose statistics keep the MP3 frames' under "Core".
    manifest["statistics"] = {key.replace("Statistics/", "Statistics/Core/", 1): value for key, value in external.coding_statistics(target, manifest).items()}
    if name not in SHOWS_FRAMES:
        manifest["golden_hides"] = ["frames"]
    provenance = {
        "tool": "mp3hdEncoder 1.5.0 (Linux, library 1.1.7)",
        "tool_sha256": ENCODER_SHA256,
        "command": command,
        "signal": description,
        "sha256": hashlib.sha256(data).hexdigest(),
    }
    for suffix, value in ((".expected.json", manifest), (".provenance.json", provenance)):
        (OUT / f"{stem}{suffix}").write_text(json.dumps(value, indent=1) + "\n", encoding="utf-8", newline="\n")


def main():
    encoder = pathlib.Path(sys.argv[1]).resolve()
    if hashlib.sha256(encoder.read_bytes()).hexdigest() != ENCODER_SHA256:
        raise SystemExit("not the encoder the fixtures are made with")
    OUT.mkdir(parents=True, exist_ok=True)
    names = sys.argv[2:] or [*FIRST, *SIGNALS]
    for name in names:
        target = OUT / f"external-mp3hd-{name}.mp3"
        if name in FIRST:
            arguments, rate, channels, description, sha = FIRST[name]
        else:
            arguments, rate, channels, count, signal, description = SIGNALS[name]
            pcm = samples_of(name, rate, channels, count, signal)
            sha = hashlib.sha256(pcm).hexdigest()
            with tempfile.TemporaryDirectory() as work:
                source = pathlib.Path(work) / "source.wav"
                with wave.open(str(source), "wb") as out:
                    out.setnchannels(channels)
                    out.setsampwidth(2)
                    out.setframerate(rate)
                    out.writeframes(pcm)
                encoded = pathlib.Path(work) / "encoded.mp3"
                subprocess.run([str(encoder), "-if", str(source), "-of", str(encoded), "-quiet", *arguments], check=True, capture_output=True)
                shutil.copyfile(encoded, target)
        take(name, arguments, rate, channels, description, sha, target)


if __name__ == "__main__":
    main()
