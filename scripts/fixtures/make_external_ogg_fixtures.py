#!/usr/bin/env python3
"""Writes the encoder-made Ogg Speex fixtures in tests/fixtures/ogg (external-*.spx).

speexenc from Ubuntu's speex package (1.2.1) encodes narrowband, wideband and ultra-wideband at
several qualities, in VBR, ABR and CBR at a bitrate, stereo, with VAD and DTX, several frames per
packet, with comments and with a Skeleton stream; ffmpeg's libspeex wrapper encodes CBR, VBR and
ABR with several frames per packet, and remuxes a speexenc file with -c copy; and two of them joined
make a chained file. The inputs are deterministic signals, written here: 1.5 s of two tones under a
slow tremolo with half a second of silence in the middle, so VBR, VAD and DTX have something to do,
and for the decaying-notes file 6 s of a note struck once a second, on which two trial decodes can
agree after a lost packet and part again (MeasuredBoundTests).

speexenc picks a random serial number, so the bytes depend on the run as well as on the encoder;
the files are committed, and --manifests-only recomputes the manifests from them without the
encoders. Each manifest has the same parts as a hand-built one (make_ogg_fixtures.py), worked out
by ogg_model.py from the file's pages, plus the encoder and its settings, and the encoder the
analyzer must name ("detected_encoder"). crosscheck_ogg_fixtures.py confirms them with oggz,
ogginfo, ffprobe and speexdec.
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

import make_ogg_fixtures as hand
import ogg_model as m

OUT = hand.OUT

SPEEXENC = "speexenc"
FFMPEG = "ffmpeg"

DESCRIPTIONS = {
    "external-speexenc-wb-high-band": "Voice-like bursts under 24 wavering tones above 4 kHz, so that the wideband layer carries much: the packets from which TwinSpanDecodingTests builds a "
                                      "stream whose span after a loss ends right before the layer returns.",
    "external-speexenc-nb-decaying-notes": "A note struck once a second and decaying, on which two trial decodes can agree after a lost packet and part "
                                           "again: with one further disturbance in place of two, what is measured after losing packet 121 is 44 LSB off.",
}

SPEEXENC_NAME = {"name": "speexenc 1.2.1", "confidence": "High"}
# ffmpeg writes "Lavf60.16.100" as the vendor, which names the writer, and "Lavc60.31.102 libspeex" as the ENCODER field when it encodes,
# which is a libavcodec encoder ID and names the encoder; the header's version names libspeex, whatever program encodes.
FFMPEG_WRITER = {"name": "FFmpeg (Lavf60.16.100)", "confidence": "Low"}
FFMPEG_NAME = {"name": "FFmpeg (Lavc60.31.102 libspeex)", "confidence": "Medium", "writer": FFMPEG_WRITER}

# name: (tool, rate, channels, arguments, detected encoder, expected findings)
FIXTURES = {
    "external-speexenc-nb": ("speexenc", 8000, 1, ["-n"], SPEEXENC_NAME, []),
    "external-speexenc-nb-q2": ("speexenc", 8000, 1, ["-n", "--quality", "2"], SPEEXENC_NAME, []),
    "external-speexenc-nb-cbr-bitrate": ("speexenc", 8000, 1, ["-n", "--bitrate", "8000"], SPEEXENC_NAME, []),
    "external-speexenc-nb-vbr-dtx": ("speexenc", 8000, 1, ["-n", "--vbr", "--dtx"], SPEEXENC_NAME, []),
    # Complexity 2, libspeex's default: with speexenc's 3 the lost packet of MeasuredBoundTests does not show the fault.
    "external-speexenc-nb-decaying-notes": ("speexenc", 8000, 1, ["-n", "--comp", "2"], SPEEXENC_NAME, []),
    "external-speexenc-wb": ("speexenc", 16000, 1, ["-w"], SPEEXENC_NAME, []),
    "external-speexenc-wb-high-band": ("speexenc", 16000, 1, ["-w", "--quality", "8"], SPEEXENC_NAME, []),
    "external-speexenc-wb-q4": ("speexenc", 16000, 1, ["-w", "--quality", "4"], SPEEXENC_NAME, []),
    "external-speexenc-wb-vbr": ("speexenc", 16000, 1, ["-w", "--vbr"], SPEEXENC_NAME, []),
    "external-speexenc-wb-abr": ("speexenc", 16000, 1, ["-w", "--abr", "16000"], SPEEXENC_NAME, []),
    "external-speexenc-wb-vad-dtx": ("speexenc", 16000, 1, ["-w", "--vad", "--dtx"], SPEEXENC_NAME, []),
    "external-speexenc-wb-stereo": ("speexenc", 16000, 2, ["-w", "--stereo"], SPEEXENC_NAME, []),
    "external-speexenc-wb-nframes": ("speexenc", 16000, 1, ["-w", "--nframes", "4"], SPEEXENC_NAME, []),
    "external-speexenc-wb-comments": ("speexenc", 16000, 1, ["-w", "--title", "Fixture title", "--author", "Ünïcödé author",
                                                             "--comment", "DESCRIPTION=Comment with = sign"], SPEEXENC_NAME, []),
    "external-speexenc-wb-skeleton": ("speexenc", 16000, 1, ["-w", "--skeleton"], SPEEXENC_NAME, [("ogg.codec-not-analyzed", "holds Skeleton")]),
    "external-speexenc-uwb": ("speexenc", 32000, 1, ["-u"], SPEEXENC_NAME, []),
    "external-speexenc-uwb-vbr-q10": ("speexenc", 32000, 1, ["-u", "--vbr", "--quality", "10"], SPEEXENC_NAME, []),
    "external-ffmpeg-libspeex-wb": ("ffmpeg", 16000, 1, ["-c:a", "libspeex"], FFMPEG_NAME, []),
    "external-ffmpeg-libspeex-nb-vbr": ("ffmpeg", 8000, 1, ["-c:a", "libspeex", "-q:a", "6"], FFMPEG_NAME, []),
    "external-ffmpeg-libspeex-uwb-abr": ("ffmpeg", 32000, 1, ["-c:a", "libspeex", "-abr", "1", "-b:a", "24k"], FFMPEG_NAME, []),
    "external-ffmpeg-libspeex-frames": ("ffmpeg", 16000, 1, ["-c:a", "libspeex", "-frames_per_packet", "3", "-metadata", "title=ffmpeg title"],
                                        FFMPEG_NAME, []),
    # Bit-exact: the vendor string is "ffmpeg" and the encoder ID "Lavc libspeex" has no version.
    "external-ffmpeg-libspeex-bitexact": ("ffmpeg", 16000, 1, ["-fflags", "+bitexact", "-flags:a", "+bitexact", "-c:a", "libspeex"],
                                          {"name": "FFmpeg (Lavc libspeex)", "confidence": "Medium", "writer": {"name": "FFmpeg", "confidence": "Low"}}, []),
    # ffmpeg rewrites the granule positions of a stream it copies without the encoder's lookahead.
    "external-ffmpeg-remux": ("remux", 16000, 1, ["-c", "copy"], {"name": "libspeex 1.2.1", "confidence": "Low", "writer": FFMPEG_WRITER},
                              [("speex.delay-unusual", "an encoder delay of 0 samples")]),
    # Two files joined end to end: speexenc's narrowband stream, then ffmpeg's wideband one.
    "external-chained": ("join", 0, 0, [], [SPEEXENC_NAME, FFMPEG_NAME], []),
}


def signal(rate, channels):
    """1.5 s: tones of 300 Hz and 1100 Hz (1700 Hz on the second channel) under a 3 Hz tremolo,
    silent from 0.5 s to 1 s."""
    out = bytearray()
    for i in range(int(1.5 * rate)):
        t = i / rate
        envelope = 0 if 0.5 <= t < 1.0 else 8000 * (0.5 + 0.5 * math.sin(2 * math.pi * 3 * t))
        for channel in range(channels):
            value = envelope * (math.sin(2 * math.pi * 300 * t) + 0.5 * math.sin(2 * math.pi * (1100 + 600 * channel) * t + 0.3))
            out += struct.pack("<h", max(-32768, min(32767, int(value))))
    return bytes(out)


def decaying_notes(rate):
    """6 s: 220, 440.7 and 663 Hz struck together once a second, decaying."""
    out = bytearray()
    for i in range(6 * rate):
        t = i / rate
        value = 0.0
        for k, frequency in enumerate((220, 440.7, 663), 1):
            value += math.exp(-2 * (t % 1.0)) * math.sin(2 * math.pi * frequency * t) / k
        out += struct.pack("<h", int(max(-1.0, min(1.0, value * 0.3)) * 32767))
    return bytes(out)


def high_band_voice(rate):
    """3 s: voice-like bursts (the harmonics of a pitch) under 24 wavering tones from 4.6 to 7.4 kHz, so that Speex's wideband layer carries much."""
    rng = random.Random(1)
    high = [(rng.uniform(4600, 7400), rng.uniform(0, 2 * math.pi)) for _ in range(24)]
    wobble = rng.uniform(3, 9)
    level = rng.uniform(0.15, 0.45)
    out = bytearray()
    voiced_until = 0
    voiced = False
    phase = 0.0
    for i in range(3 * rate):
        t = i / rate
        if i == voiced_until:
            voiced = not voiced
            voiced_until = i + int(rate * (rng.uniform(0.4, 1.4) if voiced else rng.uniform(0.05, 0.3)))
            pitch = rng.uniform(90, 220)
        value = level / 6 * (0.6 + 0.4 * math.sin(2 * math.pi * wobble * t)) * sum(math.sin(2 * math.pi * f * t + p) for f, p in high)
        value += 0.02 * rng.uniform(-1, 1)
        if voiced:
            phase += 2 * math.pi * pitch / rate
            value += 0.12 * sum(math.sin(k * phase) / k ** 0.8 for k in range(1, 16))
        out += struct.pack("<h", max(-32768, min(32767, int(value * 32767))))
    return bytes(out)


def version(tool):
    if tool == "speexenc":
        line = subprocess.run([SPEEXENC, "--version"], capture_output=True, text=True).stdout.splitlines()[0]
        return line.split("version ")[1].split(" ")[0]
    return subprocess.run([FFMPEG, "-version"], capture_output=True, text=True).stdout.split()[2]


def encode(name, tool, rate, channels, arguments, work):
    target = OUT / (name + ".spx")
    if tool == "join":
        target.write_bytes((OUT / "external-speexenc-nb.spx").read_bytes() + (OUT / "external-ffmpeg-libspeex-wb.spx").read_bytes())
        return {"tool": "cat", "inputs": ["external-speexenc-nb.spx", "external-ffmpeg-libspeex-wb.spx"]}
    if tool == "remux":
        subprocess.run([FFMPEG, "-v", "error", "-y", "-i", str(OUT / "external-speexenc-wb.spx"), *arguments, str(target)], check=True)
        return {"tool": f"ffmpeg {version('ffmpeg')}", "arguments": arguments, "input": "external-speexenc-wb.spx"}
    raw = work / f"in-{rate}-{channels}.raw"
    if name.endswith("-high-band"):
        raw.write_bytes(high_band_voice(rate))
    else:
        raw.write_bytes(decaying_notes(rate) if name.endswith("-decaying-notes") else signal(rate, channels))
    if tool == "speexenc":
        subprocess.run([SPEEXENC, *arguments, "--rate", str(rate), str(raw), str(target)], check=True, capture_output=True)
        return {"tool": f"speexenc {version('speexenc')}", "arguments": arguments, "rate": rate, "channels": channels}
    subprocess.run([FFMPEG, "-v", "error", "-y", "-f", "s16le", "-ar", str(rate), "-ac", str(channels), "-i", str(raw), *arguments, str(target)],
                   check=True)
    return {"tool": f"ffmpeg {version('ffmpeg')}", "arguments": arguments, "rate": rate, "channels": channels}


def manifest(name, encoder, detected, findings):
    """The manifest of a well-formed file, worked out from its pages."""
    data = (OUT / (name + ".spx")).read_bytes()
    pages, end = m.read_pages(data)
    if end != len(data):
        raise SystemExit(f"{name}: the pages end at {end} of {len(data)} bytes")
    # A beginning-of-stream page after other pages, or after every stream of the link ended, starts
    # the next link of a chain.
    records, links, link, has_data, first, open_streams = [], {}, 1, False, {}, set()
    for p in pages:
        if p["flags"] & m.BOS and (has_data or (first and not open_streams)):
            link, has_data, open_streams = link + 1, False, set()
        has_data |= not p["flags"] & m.BOS
        if p["flags"] & m.BOS:
            open_streams.add(p["serial"])
        if p["flags"] & m.EOS:
            open_streams.discard(p["serial"])
        key = (p["serial"], link if p["flags"] & m.BOS else links.get(p["serial"], link))
        if p["flags"] & m.BOS:
            links[p["serial"]] = link
        computed = m.ogg_crc(data[p["offset"]:p["offset"] + 22] + bytes(4) + data[p["offset"] + 26:p["offset"] + p["length"]])
        record = {"name": "Page", "offset": p["offset"], "length": p["length"], "serial": p["serial"], "sequence": p["sequence"],
                  "granule": p["granule"], "flags": p["flags"], "crc_ok": computed == p["crc"]}
        records.append((key, record))
        first.setdefault(key, p)
    streams, infos = [], []
    named = list(detected) if isinstance(detected, list) else None
    for key in first:
        own = [r for k, r in records if k == key]
        start = data[first[key]["body"]:first[key]["body"] + 8]
        codec = "Speex" if start.startswith(b"Speex   ") else "Skeleton" if start.startswith(b"fishead\0") else "Unknown"
        spec = {"serial": key[0], "link": key[1], "codec": codec, "analyzed": codec == "Speex", "lost": set(), "extra_headers": 0}
        entry, info = hand.expect_stream(data, own, spec)
        name = (named.pop(0) if named else detected) if "speex" in entry else None
        if name:
            entry["speex"]["encoder"] = {k: name[k] for k in ("name", "confidence")}
            if "writer" in name:
                entry["speex"]["writer"] = name["writer"]
        streams.append(entry)
        if info:
            info["encoder"], info["encoder_confidence"] = name["name"], name["confidence"]
            if "writer" in name:
                info["writer"], info["writer_confidence"] = name["writer"]["name"], name["writer"]["confidence"]
            infos.append(info)
    return {
        "length": len(data), "regions": [{"name": "Ogg", "offset": 0, "length": len(data)}], "encoder": encoder,
        "pages": [r for _, r in records], "streams": streams, "stream_infos": infos,
        "findings": [{"code": code, "contains": text} for code, text in findings], "crosscheck": {"valid": True},
    }


def main():
    only_manifests = "--manifests-only" in sys.argv
    if not only_manifests:
        missing = [tool for tool in (SPEEXENC, FFMPEG) if shutil.which(tool) is None]
        if missing:
            raise SystemExit(f"Missing {', '.join(missing)}; install speex and ffmpeg, or pass --manifests-only.")
    # --only PREFIX writes the fixtures whose names start with PREFIX and leaves the others, with their random serial numbers, alone.
    prefix = sys.argv[sys.argv.index("--only") + 1] if "--only" in sys.argv else ""
    names = [name for name in FIXTURES if name.startswith(prefix)]
    with tempfile.TemporaryDirectory() as work:
        for name in names:
            tool, rate, channels, arguments, detected, findings = FIXTURES[name]
            path = OUT / (name + ".expected.json")
            if only_manifests:
                encoder = json.loads(path.read_text(encoding="utf-8"))["encoder"]
            else:
                encoder = encode(name, tool, rate, channels, arguments, pathlib.Path(work))
            result = manifest(name, encoder, detected, findings)
            if name in DESCRIPTIONS:
                result = {"description": DESCRIPTIONS[name], **result}
            path.write_text(json.dumps(result, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
    print(f"Wrote {len(names)} {'manifests' if only_manifests else 'fixtures'} to {OUT}")


if __name__ == "__main__":
    main()
