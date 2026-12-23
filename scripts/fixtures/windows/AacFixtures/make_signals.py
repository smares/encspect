#!/usr/bin/env python3
"""The signals the aac-fixtures tool encodes: python3 make_signals.py OUT writes OUT/s-44100-<channels>.wav (16-bit), 0.4 s of tones, 0.4 s of clicks, 0.2 s of
digital silence and 0.4 s of noise in turn, each from wma_signals.py."""
import array
import pathlib
import sys
import wave

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[2]))
from wma_signals import samples  # noqa: E402

RATE = 44100
PARTS = (("tones", 0.4), ("clicks", 0.4), ("silence", 0.2), ("noise", 0.4))


def main(out):
    out = pathlib.Path(out)
    out.mkdir(parents=True, exist_ok=True)
    for channels in (2, 6, 8):
        data = array.array("h")
        for kind, seconds in PARTS:
            data.extend(samples(RATE, channels, 16, seconds, kind))
        with wave.open(str(out / f"s-{RATE}-{channels}.wav"), "wb") as w:
            w.setnchannels(channels)
            w.setsampwidth(2)
            w.setframerate(RATE)
            w.writeframes(data.tobytes())


if __name__ == "__main__":
    main(sys.argv[1])
