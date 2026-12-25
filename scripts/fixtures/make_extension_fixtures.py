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


def encode():
    import philips_mc_tool

    binary = philips_mc_tool.fetch()
    with tempfile.TemporaryDirectory(prefix="extension-") as temp:
        work = pathlib.Path(temp)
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
    if "--encode" in sys.argv[1:]:
        encode()


if __name__ == "__main__":
    main()
