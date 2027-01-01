#!/usr/bin/env python3
"""Writes the fixtures of FFmpeg 9.1's two AAC encoders into tests/fixtures/aac: its own encoder (AAC LC; the default coder, nmr, and the twoloop coder with mid/side forced for
every band) and libfdk_xhe_aac (Extended HE-AAC, fdk-aac 3.0.0), each on a signal that brings a case no other committed fixture has (docs/formats/aac.md). FFmpeg 9.1 is built by
ffmpeg91_tool.py; xhe-fdk-mono-switch is two of the encoder's streams joined at a random access point (SWITCHED); the signals are written by the system's ffmpeg 6.1.1. Each file has a manifest (<name>.expected.json, as make_external_aac_fixtures.py writes them, from
ffprobe and MP4Box) and a provenance file (<name>.provenance.json). The same command gave the same bytes on two x86-64 machines; no other CPU was tried.

    python3 scripts/fixtures/make_ffmpeg91_aac_fixtures.py [--manifests-only] [name ...]

Needs ffmpeg and ffprobe 6.1, MP4Box (gpac 2.2), faad, cmake, make, pkg-config, nasm and a C and C++ compiler.
"""

import hashlib
import json
import pathlib
import subprocess
import sys
import tempfile

import ffmpeg91_tool
import make_external_aac_fixtures as external
import make_usac_fixtures
from mp4_boxes import sync_marks
import joint_stereo

OUT = external.OUT
LAVC = ("FFmpeg (Lavc63.24.100)", "High")
LAVF = ("FFmpeg (Lavf63.16.100)", "Low")
ASC = external.ASC
STREAM_ID = ASC + "/UsacConfig/UsacConfigExtension/Stream ID"
LOUDNESS = ASC + "/UsacConfig/UsacConfigExtension/LoudnessInfoSet/LoudnessInfo/LoudnessMeasurement/Method Value"

# The signals, each {kind}-{rate}-{seconds}.wav as the system's ffmpeg writes it from lavfi sources.
SIGNALS = {
    "mix1-44100-1.5.wav": "pink noise (seed 7, amplitude 0.3) with a 440 Hz tone, mono, 1.5 s",
    "mix2-44100-1.5.wav": "pink noise with a 440 Hz tone, the right channel the left at 0.8, 1.5 s",
    "mix1-48000-1.5.wav": "pink noise (seed 7, amplitude 0.3) with a 440 Hz tone, mono, 1.5 s",
    "mix2-48000-1.5.wav": "pink noise with a 440 Hz tone, the right channel the left at 0.8, 1.5 s",
    "mix1-48000-10.wav": "pink noise (seed 7, amplitude 0.3) with a 440 Hz tone, mono, 10 s",
    "tone2-48000-1.5.wav": "a 440 Hz tone in the left channel and a 660 Hz tone in the right, 1.5 s",
    "lead-44100-3.wav": "the stereo signal of write_silent_lead (0.3 s of digital silence, tone bursts and noise steps), 3 s",
}


def write_signal(path):
    kind, rate, seconds = path.stem.split("-")
    if kind == "lead":
        external.write_silent_lead(path)
        return
    tone = lambda f: f"sine=f={f}:d={seconds}:r={rate}"
    if kind == "tone2":
        sources, graph, channels = [tone(440), tone(660)], "amerge", 2
    else:
        sources, channels = [f"anoisesrc=d={seconds}:c=pink:r={rate}:a=0.3:s=7", tone(440)], 1 if kind == "mix1" else 2
        graph = "[0][1]amix=inputs=2:normalize=0" + (",asplit[a][b];[b]volume=0.8[c];[a][c]amerge" if kind == "mix2" else "")
    command = ["ffmpeg", "-v", "error", "-y"]
    for source in sources:
        command += ["-f", "lavfi", "-i", source]
    subprocess.run([*command, "-filter_complex", graph, "-ac", str(channels), "-c:a", "pcm_s16le", str(path)], check=True)


def native(rate, channels, mode, extension):
    writer = LAVF if extension == ".m4a" else None
    return external.stream("AAC LC", rate, channels, mode, 1024, True, LAVC, "LC", writer=writer)


def xhe(rate, channels, mode, frame):
    return external.stream("Extended HE-AAC (USAC)", rate, channels, mode, frame, True, ("Fraunhofer FDK xHE-AAC encoder (libfdk-xhe-aac)", "Medium"), writer=LAVF)


def fdk(*arguments):
    return ["-c:a", "libfdk_xhe_aac", *arguments]


# name, extension, signal, arguments after -i, streams, fields, findings, faad's check (None: faad reads no Extended HE-AAC)
FIXTURES = [
    ("ffmpeg91-nmr-default", ".aac", "mix2-44100-1.5.wav", ["-c:a", "aac", "-b:a", "128k"], [native(44100, 2, "Stereo", ".aac")], {}, [], "adts"),
    ("ffmpeg91-nmr-mono", ".m4a", "mix1-44100-1.5.wav", ["-c:a", "aac", "-aac_coder", "nmr", "-b:a", "32k"], [native(44100, 1, "Mono", ".m4a")], {},
     [external.MOOV_AFTER], {"label": "LC AAC", "channels": 2, "rate": 44100}),
    ("ffmpeg91-twoloop-ms-all", ".aac", "mix2-44100-1.5.wav", ["-c:a", "aac", "-aac_coder", "twoloop", "-b:a", "64k", "-aac_ms", "1"], [native(44100, 2, "Stereo", ".aac")], {},
     [["aac.ms-mask-all-with-intensity", ""]], "adts"),
    ("xhe-fdk-stereo-16k", ".m4a", "mix2-48000-1.5.wav", fdk("-b:a", "16k"), [xhe(48000, 2, "Stereo", 4096)], {STREAM_ID: "16", LOUDNESS: "-24.00 LUFS"}, [external.MOOV_AFTER], None),
    ("xhe-fdk-tones-24k", ".m4a", "tone2-48000-1.5.wav", fdk("-b:a", "24k"), [xhe(48000, 2, "Stereo", 2048)], {}, [external.MOOV_AFTER], None),
    ("xhe-fdk-lead-24k", ".m4a", "lead-44100-3.wav", fdk("-b:a", "24k"), [xhe(44100, 2, "Stereo", 2048)], {}, [external.MOOV_AFTER], None),
    ("xhe-fdk-mono-rap1", ".m4a", "mix1-48000-10.wav", fdk("-b:a", "12k", "-rap_interval", "1"), [xhe(48000, 1, "Mono", 4096)], {}, [external.MOOV_AFTER], None),
    ("xhe-fdk-loudness-10", ".m4a", "mix2-48000-1.5.wav", fdk("-b:a", "64k", "-live_loudness_level", "-10"), [xhe(48000, 2, "Stereo", 2048)], {LOUDNESS: "-10.00 LUFS"}, [external.MOOV_AFTER], None),
    ("xhe-fdk-stream-id", ".m4a", "mix2-48000-1.5.wav", fdk("-b:a", "64k", "-stream_id", "65535"), [xhe(48000, 2, "Stereo", 2048)], {STREAM_ID: "65535"}, [external.MOOV_AFTER], None),
]


# A change of configuration at the encoder's own random access points: the first SWITCH_UNIT access units of the file named, then six from the same command at another bitrate, whose
# audio pre-roll element at SWITCH_UNIT states its configuration with applyCrossfade 1. name -> (the file, the other bitrate).
SWITCHED = {"xhe-fdk-mono-switch": ("xhe-fdk-mono-rap1", "16k")}
SWITCH_UNIT = 22


def switch_command(name):
    first, bitrate = SWITCHED[name]
    command = next(command_line(entry) for entry in FIXTURES if entry[0] == first)
    return " ".join(command), " ".join([*command[:-1], f"{name}.m4a"]).replace(command[command.index("-b:a") + 1], bitrate)


def write_switched(name, ffmpeg, variables, signals):
    """The file of SWITCHED: the two commands' access units, joined."""
    source, bitrate = SWITCHED[name]
    entry = next(entry for entry in FIXTURES if entry[0] == source)
    _, _, signal, arguments = entry[:4]
    if not (signals / signal).exists():
        write_signal(signals / signal)
    streams = []
    for rate in (arguments[arguments.index("-b:a") + 1], bitrate):
        path = signals / f"{name}-{rate}.m4a"
        encode = [rate if i and arguments[i - 1] == "-b:a" else argument for i, argument in enumerate(arguments)]
        subprocess.run([str(ffmpeg), "-hide_banner", "-nostdin", "-v", "error", "-y", "-i", str(signals / signal), *encode, str(path)], env=variables, check=True)
        streams.append(make_usac_fixtures.read_units(path))
    (config, units), (_, after) = streams
    (OUT / f"{name}.m4a").write_bytes(make_usac_fixtures.mp4(config, units[:SWITCH_UNIT] + after[SWITCH_UNIT:SWITCH_UNIT + 6], 48000, 4096, 1))


def switched_manifest(name):
    path = OUT / f"{name}.m4a"
    first, second = switch_command(name)
    skip = {"ffprobe": "ffmpeg 6.1 does not implement audio object type 42 and lists no stream; MP4Box lists the samples instead.",
            "faad": "faad2 2.11 does not read USAC configurations."}
    manifest = external.manifest_for(name, path, ["make_ffmpeg91_aac_fixtures.py", name], [external.stream("Extended HE-AAC (USAC)", 48000, 1, "Mono", 4096, True, ("Fraunhofer FDK xHE-AAC encoder (libfdk-xhe-aac)", "Medium"))],
                                     {ASC + "/Audio Object Type": "42 (USAC)"}, [["aac.usac-preroll-config-differs", "an audio pre-roll element whose UsacConfig differs from the one the stream is read with"]],
                                     {"skip": skip}, None)
    manifest["description"] = (f"FFmpeg 9.1: the first {SWITCH_UNIT} access units of {first}, then units {SWITCH_UNIT} to {SWITCH_UNIT + 5} (numbers count from 0) of {second}, both on {SIGNALS['mix1-48000-10.wav']}, "
                               "in an MP4 of our own (make_ffmpeg91_aac_fixtures.py): a change of bitrate at a random access point, whose audio pre-roll element, as the encoder wrote it, states the new "
                               "configuration with applyCrossfade 1.")
    (OUT / f"{name}.expected.json").write_text(json.dumps(joint_stereo.apply(path, sync_marks(path.read_bytes(), manifest)), indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
    pins = {pin[0]: pin[1] for pin in ffmpeg91_tool.sources()}
    provenance = {
        "description": manifest["description"],
        "encoder": {"tool": "FFmpeg 9.1 with fdk-aac 3.0.0, built by ffmpeg91_tool.py", "sources_sha256": pins, "commands": [first, second]},
        "input": {"name": "mix1-48000-10.wav", "from": "written by the system's ffmpeg 6.1.1 (make_ffmpeg91_aac_fixtures.py)"},
        "bytes": path.stat().st_size,
        "sha256": hashlib.sha256(path.read_bytes()).hexdigest(),
        "reproducible": True,
        "reproducible_checked": "the same bytes twice on one x86-64 machine",
    }
    (OUT / f"{name}.provenance.json").write_text(json.dumps(provenance, indent=1) + "\n", encoding="utf-8")


def command_line(entry):
    name, extension, signal, arguments = entry[:4]
    return ["ffmpeg", "-i", signal, *arguments, name + extension]


def write_manifest(entry):
    name, extension, signal, _, streams, fields, findings, faad = entry
    path = OUT / (name + extension)
    command = command_line(entry)
    check = {"faad": faad} if faad else {}
    manifest = external.manifest_for(name, path, command, streams, fields, findings, check, None)
    manifest["description"] = f"FFmpeg 9.1: {' '.join(command)} on {SIGNALS[signal]} (make_ffmpeg91_aac_fixtures.py)."
    (OUT / (name + ".expected.json")).write_text(json.dumps(joint_stereo.apply(path, sync_marks(path.read_bytes(), manifest)), indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
    pins = {pin[0]: pin[1] for pin in ffmpeg91_tool.sources()}
    provenance = {
        "description": manifest["description"],
        "encoder": {"tool": "FFmpeg 9.1 with fdk-aac 3.0.0, built by ffmpeg91_tool.py", "sources_sha256": pins, "command": " ".join(command)},
        "input": {"name": signal, "from": "written by the system's ffmpeg 6.1.1 (make_ffmpeg91_aac_fixtures.py)"},
        "bytes": path.stat().st_size,
        "sha256": hashlib.sha256(path.read_bytes()).hexdigest(),
        "reproducible": True,
        "reproducible_checked": "the same bytes on a GitHub ubuntu-24.04 runner and on a second x86-64 machine",
    }
    (OUT / (name + ".provenance.json")).write_text(json.dumps(provenance, indent=1) + "\n", encoding="utf-8")


def main(arguments):
    manifests_only = arguments[:1] == ["--manifests-only"]
    names = arguments[1:] if manifests_only else arguments
    selected = [entry for entry in FIXTURES if not names or entry[0] in names]
    switched = [name for name in SWITCHED if not names or name in names]
    if not manifests_only:
        ffmpeg, variables = ffmpeg91_tool.build()
        with tempfile.TemporaryDirectory() as directory:
            signals = pathlib.Path(directory)
            for entry in selected:
                name, extension, signal, encode = entry[:4]
                if not (signals / signal).exists():
                    write_signal(signals / signal)
                subprocess.run([str(ffmpeg), "-hide_banner", "-nostdin", "-v", "error", "-y", "-i", str(signals / signal), *encode, str(OUT / (name + extension))],
                               env=variables, check=True)
            for name in switched:
                write_switched(name, ffmpeg, variables, signals)
    for entry in selected:
        write_manifest(entry)
        print(entry[0])
    for name in switched:
        switched_manifest(name)
        print(name)


if __name__ == "__main__":
    main(sys.argv[1:])
