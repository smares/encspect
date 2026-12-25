#!/usr/bin/env python3
"""Writes the fixtures of tests/fixtures/mpeg-audio/extension: MPEG-1 Layer II streams and their MPEG-2 extension bitstreams (ISO/IEC 13818-3 2.5).

Without arguments: the crafted pair, built from the Layer II fixture writer and an extension frame writer of this script.
With --encode: the pairs of Philips' multichannel encoder (philips_mc_tool.py, under Wine), from a synthetic six-channel
source. CI has no Wine for them, so they are written by hand and committed.
"""

import array
import json
import math
import pathlib
import random
import shutil
import sys
import tempfile
import wave

import make_layer2_fixtures as layer2

OUT = pathlib.Path(__file__).resolve().parents[2] / "tests" / "fixtures" / "mpeg-audio" / "extension"


def extension_crc(data):
    """The CRC of an extension frame: that of the Layer II frames, over the 128 bits from ext_length (bit 28) on, or to the frame's end where that is
    nearer. 13818-3 2.5.2.10 words it as fewer bits where ext_data ends earlier; Philips' encoder writes 128 there too, and mctoolamed checks them so."""
    bits = [(byte >> (7 - i)) & 1 for byte in data for i in range(8)]
    return layer2.crc16(bits[28 : min(28 + 128, len(bits))])


def extension_frame(length, payload, id_bit=0):
    """An extension frame of length bytes: the 40-bit header, then payload, cut or padded with zero bytes."""
    data = bytearray(length)
    data[5 : 5 + length - 5] = payload[: length - 5].ljust(length - 5, b"\0")
    data[0] = 0x7F
    data[1] = 0xF0
    data[3] = (length >> 7) & 0x0F
    data[4] = ((length & 0x7F) << 1) | id_bit
    crc = extension_crc(data)
    data[1] |= crc >> 12
    data[2] = (crc >> 4) & 0xFF
    data[3] |= (crc & 0x0F) << 4
    return bytes(data)


def write(name, data, manifest):
    """Writes a fixture and its manifest."""
    OUT.mkdir(parents=True, exist_ok=True)
    (OUT / name).write_bytes(data)
    stem = pathlib.Path(name).stem
    (OUT / f"{stem}.expected.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")


def crafted():
    frames = layer2.mc_stream(6, 384, 48000, lambda i: layer2.Multichannel(center=1, surround=2, n_ad_bytes=12, seed=i),
                              ancillary=layer2.text(12, b"MPEG-1 anc. "))
    sizes = [5, 12, 19, 5, 64, 5]
    extension = b"".join(extension_frame(size, bytes((i * 17 + k) % 251 for k in range(size - 5)), id_bit=1 if i == 4 else 0)
                         for i, size in enumerate(sizes))
    base = b"".join(frame.bytes() for frame in frames)
    write("built-frame-sizes.mp2", base, {
        "description": "MPEG-1 Layer II at 48000 Hz and 384 kbps, 3/2, whose frames announce an extension bitstream and 12 bytes of MPEG-1 "
                       "ancillary data; its multichannel data fit the base frames. Beside built-frame-sizes-ext.ext.",
        "companion": "built-frame-sizes-ext.ext",
        "extension": {"status": "consistent", "frames": len(sizes)},
        "findings": [],
    })
    write("built-frame-sizes-ext.ext", extension, {
        "description": "An extension bitstream of six frames of 5, 12, 19, 5, 64 and 5 bytes: headers alone, frames that end before the 128 bits the CRC "
                       "covers, and one with the reserved ID bit set.",
        "frames": len(sizes),
        "findings": ["mpeg-audio.extension-id-bit", "mpeg-audio.extension-bitstream"],
    })


def variants():
    """A tagged file alone and a pair whose base file lost the first half of its first frame."""
    extension = (OUT / "built-frame-sizes-ext.ext").read_bytes()
    base = (OUT / "built-frame-sizes.mp2").read_bytes()
    tag = b"TAG" + b"Extension".ljust(30, b"\0") + bytes(95)
    write("built-tagged-ext.ext", extension + tag, {
        "description": "built-frame-sizes-ext.ext with an ID3v1 tag at its end, alone.",
        "frames": 6,
        "findings": ["mpeg-audio.extension-id-bit", "mpeg-audio.extension-bitstream"],
    })
    write("built-front-cut.mp2", base[576:], {
        "description": "built-frame-sizes.mp2 without the first 576 bytes: what is left of its first frame is no frame, so how many frames were lost before "
                       "the first one is not known, and the extension bitstream built-front-cut-ext.ext is not used.",
        "companion": "built-front-cut-ext.ext",
        "extension": {"status": "inconsistent", "frames": 6},
        "findings": [{"code": "mpeg-audio.extension-mismatch", "contains": "before the stream's first frame"}],
    })
    write("built-front-cut-ext.ext", extension, {
        "description": "The extension bitstream of built-front-cut.mp2: that of built-frame-sizes.mp2 whole.",
        "frames": 6,
        "findings": ["mpeg-audio.extension-id-bit", "mpeg-audio.extension-bitstream"],
    })


def multilingual_data(channels, scalefactor=10, is_too_long=False):
    """ml_audio_data (13818-3 2.5.1.18) at the full rate of 48 kHz: the subbands 0 to 3 of each channel with 3 levels and one scalefactor, all samples zero. A frame that
    is_too_long allocates the most levels to every subband and ends after its scalefactors."""

    def append(bits):
        table = layer2.TABLES[0]
        allocation = {sb: len(table[sb]) - 1 if is_too_long else 1 if sb < 4 else 0 for sb in range(len(table))}
        for sb, index in allocation.items():
            for _ in range(channels):
                bits.put(index, layer2.NBAL[len(table[sb])])
        for value, count in [(2, 2), (scalefactor, 6)]:
            for sb, index in allocation.items():
                for _ in range(channels if index else 0):
                    bits.put(value, count)
        if not is_too_long:
            for _ in range(12):
                for sb in range(4):
                    for _ in range(channels):
                        bits.put(13, 5)  # the digits 1, 1 and 1: three samples of zero

    return append


def multilingual():
    """Crafted frames with multilingual channels: one with a scalefactor index of 63, one whose data run past the frame; and channels in Layer III."""
    frames = layer2.mc_stream(6, 384, 48000, lambda i: layer2.Multichannel(
        center=1, surround=2, ml=2, seed=i, ml_data=multilingual_data(2, scalefactor=63 if i == 2 else 10, is_too_long=i == 4)))
    write("built-multilingual.mp2", b"".join(frame.bytes() for frame in frames), {
        "description": "MPEG-1 Layer II at 48000 Hz and 384 kbps, 3/2 with two multilingual channels in the base frames: the third frame has a scalefactor index of 63 "
                       "and the multilingual data of the fifth run past the frame.",
        "findings": ["mpeg-audio.multilingual-value-forbidden", "mpeg-audio.multilingual-too-long"],
    })
    frames = layer2.mc_stream(4, 384, 48000, lambda i: layer2.Multichannel(center=1, surround=2, ml=2, ml_layer=1, seed=i))
    write("built-multilingual-layer3.mp2", b"".join(frame.bytes() for frame in frames), {
        "description": "MPEG-1 Layer II at 48000 Hz and 384 kbps, 3/2, whose header states two multilingual channels in Layer III, which are not read.",
        "findings": ["mpeg-audio.multilingual-not-decoded"],
    })


def source(path, frames=16, rate=48000):
    """Six channels of 16 bits: a sine of its own frequency in each, with a little noise."""
    noise = random.Random(5)
    samples = array.array("h")
    for i in range(frames * 1152):
        for channel in range(6):
            samples.append(int(6000 * math.sin(2 * math.pi * (200 + 170 * channel) * i / rate) + noise.randint(-300, 300)))
    with wave.open(str(path), "wb") as wav:
        wav.setnchannels(6)
        wav.setsampwidth(2)
        wav.setframerate(rate)
        wav.writeframes(samples.tobytes())


ENCODED = {
    "philips-448-384": (["-C", "320", "-L", "-b", "448", "-B", "384"], "448 kbps over 384", "part of the multichannel data of each frame continues"),
    "philips-384-192": (["-C", "320", "-L", "-b", "384", "-B", "192"], "384 kbps over 192", "the multichannel side information of every frame continues"),
    "philips-392-384": (["-C", "320", "-L", "-b", "392", "-B", "384"], "392 kbps over 384", "the few multichannel bytes of each frame that do not fit continue"),
}


# Name: the encoder's options, the source's channels and rate, the multilingual channels and their rate, and what the description says.
MULTILINGUAL = {
    "philips-ml-1": (["-C", "200", "-b", "384", "-B", "384"], 2, 48000, 1, 48000, "2/0 with one multilingual channel, all in the base frames"),
    "philips-ml-7": (["-C", "320", "-L", "-b", "640", "-B", "384"], 6, 48000, 7, 48000, "3/2 with LFE and seven multilingual channels, which continue in the extension bitstream"),
    "philips-ml-2-half": (["-C", "320", "-L", "-b", "448", "-B", "384"], 6, 48000, 2, 24000, "3/2 with LFE and two multilingual channels at half the sample rate, with an extension bitstream"),
    "philips-ml-2-441": (["-C", "200", "-b", "384", "-B", "384"], 2, 44100, 2, 44100, "2/0 with two multilingual channels at 44100 Hz"),
    "philips-ml-2-16": (["-C", "200", "-b", "320", "-B", "320"], 2, 32000, 2, 16000, "2/0 at 32000 Hz with two multilingual channels at 16000 Hz"),
}


def tones(path, channels, rate, frames):
    """frames frames of 16-bit sines with a little noise, one frequency a channel."""
    noise = random.Random(7)
    samples = array.array("h")
    for i in range(frames * (1152 if rate >= 32000 else 576)):
        for channel in range(channels):
            samples.append(int(5000 * math.sin(2 * math.pi * (300 + 210 * channel) * i / rate) + noise.randint(-200, 200)))
    with wave.open(str(path), "wb") as wav:
        wav.setnchannels(channels)
        wav.setsampwidth(2)
        wav.setframerate(rate)
        wav.writeframes(samples.tobytes())


def encode_multilingual(philips_mc_tool, binary, work):
    for name, (arguments, channels, rate, count, ml_rate, what) in MULTILINGUAL.items():
        if channels == 6:
            source(work / "source.wav", 16, rate)
        else:
            tones(work / "source.wav", channels, rate, 16)
        tones(work / "ml.wav", count, ml_rate, 16)
        (work / f"{name}.ext").unlink(missing_ok=True)
        philips_mc_tool.encode(binary, [*arguments, "-g"], work / "source.wav", work / f"{name}.mpg", multilingual=work / "ml.wav")
        has_extension = (work / f"{name}.ext").exists()
        manifest = {
            "description": f"MPEG-1 Layer II, {what}, encoded by Philips' multichannel encoder 2.5 (pub_enc {' '.join(arguments)} -g) from sines with noise.",
            "encoder": {"tool": "philips_mc_tool.py", "name": "Philips multichannel encoder", "version": "2.5"},
            "multilingual": {"channels": count, "sample_rate": ml_rate},
            "findings": [],
        }
        # The frames of one golden are kept, the half-rate channels that continue in an extension bitstream; MultilingualTests holds the others' frame nodes.
        if name != "philips-ml-2-half":
            manifest["golden_hides"] = ["frames"]
        if has_extension:
            manifest["companion"] = f"{name}-ext.ext"
            manifest["extension"] = {"status": "consistent", "frames": 16}
            write(f"{name}-ext.ext", (work / f"{name}.ext").read_bytes(), {
                "description": f"The extension bitstream of {name}.mp2, as Philips' multichannel encoder 2.5 wrote it.",
                "encoder": manifest["encoder"],
                "frames": 16,
                "findings": ["mpeg-audio.extension-bitstream"],
            })
        write(f"{name}.mp2", (work / f"{name}.mpg").read_bytes(), manifest)


def encode():
    import philips_mc_tool

    binary = philips_mc_tool.fetch()
    with tempfile.TemporaryDirectory(prefix="extension-") as temp:
        work = pathlib.Path(temp)
        encode_multilingual(philips_mc_tool, binary, work)
        source(work / "six.wav")
        for name, (arguments, rates, continued) in ENCODED.items():
            philips_mc_tool.encode(binary, arguments, work / "six.wav", work / f"{name}.mpg")
            write(f"{name}.mp2", (work / f"{name}.mpg").read_bytes(), {
                "description": f"MPEG-1 Layer II, 3/2 with LFE, {rates}, encoded by Philips' multichannel encoder 2.5 (pub_enc {' '.join(arguments)}) "
                               f"from six sines with noise: {continued} in the extension bitstream {name}-ext.ext.",
                "companion": f"{name}-ext.ext",
                "encoder": {"tool": "philips_mc_tool.py", "name": "Philips multichannel encoder", "version": "2.5"},
                "extension": {"status": "consistent", "frames": 16},
                "findings": [],
            })
            write(f"{name}-ext.ext", (work / f"{name}.ext").read_bytes(), {
                "description": f"The extension bitstream of {name}.mp2, as Philips' multichannel encoder 2.5 wrote it.",
                "encoder": {"tool": "philips_mc_tool.py", "name": "Philips multichannel encoder", "version": "2.5"},
                "frames": 16,
                "findings": ["mpeg-audio.extension-bitstream"],
            })


def main():
    crafted()
    variants()
    multilingual()
    if "--encode" in sys.argv[1:]:
        encode()


if __name__ == "__main__":
    main()
