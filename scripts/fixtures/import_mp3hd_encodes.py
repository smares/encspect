#!/usr/bin/env python3
"""Makes the encodes of the mp3HD encoder 1.5.0 (mp3hdEncoder, Technicolor and Fraunhofer IIS, Linux build) in tests/fixtures/mpeg-audio/mp3hd.

    python3 scripts/fixtures/import_mp3hd_encodes.py path/to/mp3hdEncoder [name ...]

The encodes are not reproducible in CI: the program is under a license that forbids distributing it, so it is never committed, only the files it wrote, with its
SHA-256. The signals are the project's own, generated here, 16 bits; each manifest holds the SHA-256 of its samples (little endian, interleaved), which a lossless
decoder must give back. The first three encodes predate the generator: their signals are not here, and their hashes are of what Fraunhofer's mp3HD decoder, run as
a black box, writes for them. They are kept as they are.

Crafted files, which no encoder writes (mixed blocks, unlike block types, rare modes, tiny values), are kept too: the project's and its reviewers' own scripts
wrote them from the MP3 frames and lossless data laid out as the format has them, and Fraunhofer's mp3HD decoder 1.5.0, run as a black box, gave the samples whose
SHA-256 the manifest holds. `--crafted <folder>` takes those listed in CRAFTED from a folder and writes their manifests.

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


# Very quiet signals of whole numbers, whose residuals reach the cases of the decoder's transform and mapping that loud audio does not. Their streams come
# from Python's `random`, whose integer methods give the same numbers in every version.
def sparse(seed, every):
    r = random.Random(seed)
    return [-int(r.randrange(every) == 0) for _ in range(8000)]


def short_clicks(seed, count):
    r = random.Random(seed)
    samples = [0] * 8820
    for _ in range(count):
        position = r.randrange(len(samples) - 8)
        value = r.randrange(-900, 901)
        for i, divisor in enumerate((8, 4, 2, 2, 8)):
            samples[position + i] += value // divisor
    return samples


# name -> (arguments, sample rate, the channels' samples, what the signal is)
QUIET = {
    "sparse-250-mo32-cbr64": (["-br", "64000"], 32000, lambda: [sparse(1, 250)], "0.25 s of silence with a few samples of -1 (about one in 250)"),
    "sparse-60-mo32-cbr64": (["-br", "64000"], 32000, lambda: [sparse(0, 60)], "0.25 s of silence with a few samples of -1 (about one in 60)"),
    "short-clicks-st44-cbr128": (["-br", "128000"], 44100, lambda: [short_clicks(6, 4), short_clicks(1006, 2)], "0.2 s of short quiet clicks in silence"),
}


# name -> (arguments, sample rate, channels, samples, signal, what the signal is)
SIGNALS = {
    "clicks-st44-cbr128": (["-br", "128000"], 44100, 2, 11025, clicks, "0.25 s of decaying noise clicks in both channels"),
    "clicks-st44-cbr320": (["-br", "320000"], 44100, 2, 11025, clicks, "0.25 s of decaying noise clicks in both channels"),
    "left-clicks-st44-cbr128": (["-br", "128000"], 44100, 2, 11025, left_clicks, "0.25 s of noise clicks in the left channel beside a tone"),
    "noise-st44-cbr128": (["-br", "128000"], 44100, 2, 8820, loud_noise, "0.2 s of loud noise (peaks of 22,000)"),
    "noise-st32-cbr320": (["-br", "320000"], 32000, 2, 6400, loud_noise, "0.2 s of loud noise (peaks of 22,000), whose MP3 lines reach the top of the band"),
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


# Kept files: name -> (file it was made as, SHA-256 of the MP3, what it holds, SHA-256 of Fraunhofer's samples)
CRAFTED = {
    "joint-mixed-positions-st44": ("jm-00-44k.mp3", "dec063ff9e892003b8dac4ff734597d705af89e7f32321f26a661575187735bc",
                                   "intensity stereo with short blocks in the left channel and mixed blocks in the right, which puts short bands 0 to 2 at position 0", "4d4445ba73ae8c96bf2997d111d581b479e2d8093c72c4045628adf3c6995ade"),
    "joint-mixed-limit-st48": ("jm-01-48k.mp3", "bd4ab0c6653b0844df924a506405d63c4b86080c4253a9cdbcae1c4c6483eff3",
                               "intensity stereo with short blocks in the left channel and mixed blocks of 31 to 36 lines in the right", "5ee605350a4c826c03bcb8a79a02d6e608402d830afb5ba40da71f7d806d2332"),
    "block-types-st48": ("js-01-48k-a2.mp3", "8eca6ce9c5eb13dea8a6fb4b9b343e6dcdbde9ab43cbefaca5c5c674c35e5199",
                         "all 25 pairs of block types, intensity positions 0 to 7 and lossless stereo modes 0 to 3", "815d18c4cbb64dfda98090e8bd0a716cb7944597d2d288fc122638eb27ec5ac4"),
    "mixed-blocks-st44": ("c181-m2w1s1-left-clicks-st44-cbr128.mp3", "45fa76bf62fb25ef21647f5ce68b93f35aee10e45fad0cd9eec86fed2ae665cf",
                          "mixed blocks and a 1-bit stereo mode field", "c1853c6f5f4631a4357817fac996fb3e2a72df8364f273fca0922443483a17f7"),
    "no-mode-field-st32": ("c042-m1w0s1-high-st32-cbr80.mp3", "6c216f94c8a121d26077ffd23a3c9e93f7168de97df5c2445e3836c18e0d3cfb",
                           "no stereo mode field, at 32 kHz", "57d3677254e1fe14ce1578ad93dd2790217eb2f95aebcc28183602d46f79ce72"),
    "no-stuffing-mo32": ("c239-m1w2s0-chord-mo32-cbr64.mp3", "480050a9a11d99c1765cec73c27be0922aed1772441cb5aac6c6cf318e8f174c",
                         "mono without bit stuffing", "4d931d13abad606f22941ca1c7a0837f4adef5d11074ebbc79053f3d2fb2d3db"),
    "no-stuffing-st48": ("c139-m1w1s0-chord-st48-vbr2.mp3", "28807c4e53ef6a75262ed89cbd6e8fdb5387a0ae35cf5075c76b795f5f696c6d",
                         "stereo without bit stuffing, at 48 kHz", "41d42e38b99e8f8245e59b557f9d506ab2ec708578087ee1d81d938ce387a3d3"),
    "right-mixed-bands-st44": ("ns-0-44k-ms.mp3", "cedd72d6deb35f7216dc0d1bfe27ad5df08b11814285be19c7fba97c090d54a5",
                               "mixed blocks of 31 to 36 lines in the right channel beside short blocks that end below line 25 in the left, so that the band count of the mixed block decides", "eb1367574b1c4e761ee9c592506d1d9ea890281d67c1256d38f16941c50c094d"),
    "short-lengths-mo44": ("mp3hd-length-short-mo44.mp3", "76e27fc2679875aa7be0cbabcf035077d075907a93cabfb008e26c66176c230f",
                           "short blocks, pure and mixed, with at most 8 lines, which end the mapping's collections at 9 or 10 lines", "04a81dbba52ca941543b0b40aba9ffeb592e4e28a946b9e4813f26398790319d"),
    "shift-quiet-mo44": ("mp3hd-shift-quiet-mo44.mp3", "671ebcfeeee1be064578255c0e13ae8c029f749a64518e82e054a482c0cabe19",
                         "residuals so small over silent MP3 lines that the transform's block scale is -6", "c8c063be3fc6abc33ac2f3f28c3a23f88704f8913900229dc00b9c5e0f712718"),
    "shift-flag-st44": ("mp3hd-shift-flag-st44.mp3", "99d34e09fa2f7babbe77cbdabb02441f0df5e56a76bacf9b4e713efd76b6f2fa",
                        "all block types and stereo modes, the transform's block scale at -6 with the noise flag off and on", "f7dfe760fe938a6523eaffeaa02a12b2c03fcb239348e0486fa4cb653345abb1"),
}


# These are MP3 frames of the project's own encodes with changed fields and new lossless data; the others are written whole by the script.
FROM_ENCODES = {"mixed-blocks-st44", "no-mode-field-st32", "no-stuffing-mo32", "no-stuffing-st48"}


def take_crafted(folder):
    for name, (made_as, mp3, holds, pcm) in CRAFTED.items():
        source = folder / made_as
        if not source.exists():
            continue
        data = source.read_bytes()
        if hashlib.sha256(data).hexdigest() != mp3:
            raise SystemExit(f"{made_as} is not the file listed")
        stem = f"built-mp3hd-{name}"
        (OUT / f"{stem}.mp3").write_bytes(data)
        made = "MP3 frames of an encode of the project's own with changed fields and new lossless data, made by the project's script" if name in FROM_ENCODES else "Written by the project's own script, not by an encoder"
        manifest = {
            "description": f"Crafted: {holds}. {made}, and checked by the black-box comparison with Fraunhofer's mp3HD decoder 1.5.0, whose samples the manifest names.",
            "source_sha256": pcm,
            "length": len(data),
            "crosscheck": False,
            "golden_hides": ["frames"],
        }
        (OUT / f"{stem}.expected.json").write_text(json.dumps(manifest, indent=1) + "\n", encoding="utf-8", newline="\n")


def samples_of(name, rate, channels, count, signal):
    noise = random.Random(name)
    pcm = array.array("h", (max(-32768, min(32767, int(signal(noise, i / rate, channel)))) for i in range(count) for channel in range(channels)))
    if sys.byteorder == "big":
        pcm.byteswap()
    return pcm.tobytes()


# The golden reports of these four show every frame; the others' leave the frames out, which keeps them small. Between them they have intensity
# stereo, short blocks, and stuffed and unchecked check fields.
SHOWS_FRAMES = {"chord-mo32-cbr64", "high-st32-cbr80", "clicks-st44-cbr128", "tone-st44-cbr320"}


def encode(encoder, arguments, rate, channels, pcm, target):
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
    OUT.mkdir(parents=True, exist_ok=True)
    if sys.argv[1] == "--crafted":
        take_crafted(pathlib.Path(sys.argv[2]).resolve())
        return
    encoder = pathlib.Path(sys.argv[1]).resolve()
    if hashlib.sha256(encoder.read_bytes()).hexdigest() != ENCODER_SHA256:
        raise SystemExit("not the encoder the fixtures are made with")
    names = sys.argv[2:] or [*FIRST, *SIGNALS, *QUIET]
    for name in names:
        target = OUT / f"external-mp3hd-{name}.mp3"
        if name in FIRST:
            arguments, rate, channels, description, sha = FIRST[name]
        else:
            if name in QUIET:
                arguments, rate, samples, description = QUIET[name]
                sequences = samples()
                channels = len(sequences)
                pcm = array.array("h", (value for together in zip(*sequences) for value in together))
                if sys.byteorder == "big":
                    pcm.byteswap()
                pcm = pcm.tobytes()
            else:
                arguments, rate, channels, count, signal, description = SIGNALS[name]
                pcm = samples_of(name, rate, channels, count, signal)
            sha = hashlib.sha256(pcm).hexdigest()
            encode(encoder, arguments, rate, channels, pcm, target)
        take(name, arguments, rate, channels, description, sha, target)


if __name__ == "__main__":
    main()
