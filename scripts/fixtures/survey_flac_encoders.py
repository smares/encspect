#!/usr/bin/env python3
"""The runs behind what docs/formats/flac.md, "Other encoders", says of every level or preset: the encoders of flac_encoders_tool.py over the project's signals
(flac_signal.py), each file checked with `flac -t` and, against STREAMINFO's MD5, with FFmpeg. Nothing is committed from it.

Run by .github/workflows/flac-encoder-fixtures.yml (input `survey`): on ubuntu-26.04 the source builds, on Windows flacout and CUETools' Flake.

    survey_flac_encoders.py <output folder>
"""

import pathlib
import shutil
import subprocess
import sys

import flac_encoders_tool as tools
import flac_model as m
import flac_signal as sig
import make_external_flac_encoder_fixtures as fixtures

# name: (signal of flac_signal.py, rate, channels, bits, samples, shift).
SIGNALS = {"levels": ("levels", 44100, 2, 16, 88200), "music": ("music", 44100, 2, 16, 66150), "mono": ("levels", 44100, 1, 16, 66150), "hi": ("levels", 96000, 2, 24, 96000),
           "m24": ("music", 48000, 2, 24, 48000), "silent": ("silent", 44100, 2, 16, 44100), "loud": ("loud", 44100, 2, 16, 22050), "ch6": ("music", 48000, 6, 16, 24000),
           "b8": ("music", 22050, 1, 8, 44100), "b32": ("music", 44100, 2, 32, 22050), "short": ("music", 44100, 2, 16, 1000), "tiny": ("music", 44100, 2, 16, 7),
           "r8k": ("levels", 8000, 1, 16, 16000), "r192": ("levels", 192000, 2, 24, 96000), "wasted": ("music", 44100, 2, 16, 66150, 3)}
FEW = ["levels", "trans", "mono", "hi", "silent", "short"]


def write_signals(folder):
    for name, (kind, rate, channels, bits, count, *shift) in SIGNALS.items():
        (folder / f"{name}.wav").write_bytes(sig.wav(kind, rate, channels, count, bits, None, None, shift[0] if shift else 0))
    (folder / "trans.wav").write_bytes(fixtures.wav_of(fixtures.transitions(110250), 44100, 2))
    for silence, even, rest in ((4096, 4096, 4096), (2048, 4096, 2048)):
        (folder / f"even-{silence}-{even}.wav").write_bytes(fixtures.wav_of(fixtures.even_span(silence, even, rest), 44100, 2))


def runs():
    """(encoder, label, arguments, signals) of every run."""
    every = [*SIGNALS, "trans"]
    if sys.platform == "win32":
        yield "flacout", "default", [], ["levels", "trans", "mono", "silent", "short", "b8", "hi", "ch6"]
        for encoder in ("cuetools-2.1.6", "cuetools-2.2.6"):
            for level in (5, 8):
                for vbr in range(5):
                    yield encoder, f"l{level}-vbr{vbr}", [f"-{level}", "--vbr", str(vbr)], ["even-4096-4096", "even-2048-4096"]
        return
    for encoder in ("flaco-0.1.0", "flaco-0.1.1"):
        for level in range(11):
            yield encoder, f"l{level}", [f"-{level}"], every
        for block in (256, 1024, 4096, 16384, 65535):
            for level in (5, 9):
                yield encoder, f"l{level}-b{block}", [f"-{level}", "-b", str(block)], FEW
    for level in [*range(13), 99]:
        yield "flake-0.11", f"l{level}", [f"-{level}"], every
    for level in (0, 5, 8, 12):
        for method in (1, 2):
            yield "flake-0.11", f"l{level}-v{method}", [f"-{level}", "-v", str(method)], every
    for preset in range(14):
        yield "flaccid", f"p{preset}", ["--preset", str(preset)], every
    for level in range(12):
        lax = ["--lax"] if level > 8 else []
        yield "flacgpu-0.2.1", f"l{level}", [f"-{level}", *lax], every
        yield "flaccl-1.0.0", f"l{level}", [f"-{level}", *lax], every


def check(path):
    """What `flac -t` and FFmpeg say of a file, where the two are installed."""
    said = []
    if shutil.which("flac") and subprocess.run(["flac", "-s", "-t", str(path)], capture_output=True).returncode != 0:
        said.append("flac -t fails")
    info = m.Stream(path.read_bytes()).info
    if shutil.which("ffmpeg") and info and info["bits"] in (16, 24):
        result = subprocess.run(["ffmpeg", "-v", "error", "-i", str(path), "-map", "0:a", "-c:a", f"pcm_s{info['bits']}le", "-f", "md5", "-"], capture_output=True, text=True)
        if result.stdout.strip() != f"MD5={info['md5']}":
            said.append("FFmpeg's audio differs from the MD5")
    return ", ".join(said) or ("ok" if shutil.which("flac") and shutil.which("ffmpeg") else "written, not checked")


def main():
    out = pathlib.Path(sys.argv[1]).resolve()
    (out / "signals").mkdir(parents=True, exist_ok=True)
    write_signals(out / "signals")
    programs, lines = {}, []
    for encoder, label, arguments, signals in runs():
        program = programs.setdefault(encoder, tools.command(encoder))
        folder = out / f"{encoder}-{label}"
        folder.mkdir(exist_ok=True)
        for signal in signals:
            source, target = str(out / "signals" / f"{signal}.wav"), folder / f"{signal}.flac"
            command = fixtures.command_line(encoder, arguments, source, str(target), program)
            result = subprocess.run(command, capture_output=True, text=True, timeout=900)
            if result.returncode != 0 or not target.exists() or target.stat().st_size == 0:
                target.unlink(missing_ok=True)
                said = f"no file (exit {result.returncode}): {(result.stderr or result.stdout).strip()[-200:]}"
            else:
                said = check(target)
            lines.append(f"{encoder} {label} {signal}: {said}")
            print(lines[-1], flush=True)
    (out / "record.txt").write_text("\n".join(lines) + "\n", encoding="utf-8")


if __name__ == "__main__":
    main()
