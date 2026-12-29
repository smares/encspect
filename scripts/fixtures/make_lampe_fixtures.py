#!/usr/bin/env python3
"""Writes the LAmPE fixtures: mp3PRO encodes of LAmPE 4.1 (a LAME 4.1 build that encodes mp3PRO with -P), run under Wine as a black box,
into tests/fixtures/mpeg-audio/mp3pro.

    python3 scripts/fixtures/make_lampe_fixtures.py [--analyzer path/to/encspect] [name ...]

The program is nowhere to download and is never committed: the script takes lampe.exe and the libssp-0.dll beside it from the folder ENCSPECT_LAMPE names (or
.cache/encoders/lampe) and checks the executable's SHA-256. Only its --help output and the files it writes are used. Each encode is of a generated source of
make_vbrx_fixtures.py, whose SHA-256 is in the provenance file.
"""

import hashlib
import os
import pathlib
import shutil
import subprocess
import sys
import tempfile

import make_vbrx_fixtures as vbrx

ROOT = pathlib.Path(__file__).resolve().parents[2]
OUT = ROOT / "tests" / "fixtures" / "mpeg-audio" / "mp3pro"
PREFIX = "external-lampe-mp3pro-"
BINARY_SHA256 = "8c5d2faae6e116ad6caba0515a4d6c7423565037df06117afc0f2ece539b981d"
TOOL = "LAmPE 4.1, run under Wine as a black box"

# name -> (source name in make_vbrx_fixtures.SOURCES, settings handed to the encoder, why the encode is here)
ENCODES = {
    "cbr64-stereo": ("st44-brief", ["-b", "64"], "constant bit rate 64 kbit/s, stereo at 44.1 kHz"),
    "cbr32-mono": ("mo44-brief", ["-b", "32"], "mono"),
    "cbr48-lc-stereo": ("st44-brief", ["-b", "48", "-m", "l"], "low-complexity stereo, which LAmPE offers for mp3PRO only"),
    "cbr96-48k-crc": ("st48-brief", ["-b", "96", "-p"], "a 48 kHz source with a CRC-16 on every frame"),
}


def main():
    argv = sys.argv[1:]
    analyzer = argv[argv.index("--analyzer") + 1] if "--analyzer" in argv else str(ROOT / "src" / "Encspect.Cli" / "bin" / "Release" / "net11.0" / "encspect")
    names = [a for i, a in enumerate(argv) if not a.startswith("--") and (i == 0 or argv[i - 1] != "--analyzer")]
    home = pathlib.Path(os.environ.get("ENCSPECT_LAMPE") or ROOT / ".cache" / "encoders" / "lampe")
    binary = home / "lampe.exe"
    if not binary.exists():
        raise SystemExit(f"{binary} is missing: set ENCSPECT_LAMPE to the folder that holds lampe.exe and libssp-0.dll (the LAmPE fixtures are not rebuilt without them)")
    if hashlib.sha256(binary.read_bytes()).hexdigest() != BINARY_SHA256:
        raise SystemExit(f"{binary} has SHA-256 {hashlib.sha256(binary.read_bytes()).hexdigest()}, expected {BINARY_SHA256}")
    wine = shutil.which("wine64") or shutil.which("/usr/lib/wine/wine64")
    if wine is None:
        raise SystemExit("wine64 is not installed: lampe.exe is a 64-bit Windows program")
    # A prefix of its own: the other encoders' is 32-bit.
    environment = {k: v for k, v in os.environ.items() if k != "TMPDIR"} | {"WINEPREFIX": "/tmp/encspect-wine64", "WINEDEBUG": "-all"}
    with tempfile.TemporaryDirectory() as temp:
        work = pathlib.Path(temp)
        for name, (source, settings, why) in ENCODES.items():
            if names and name not in names and PREFIX + name not in names:
                continue
            wav = vbrx.source_wave(source, work)
            stem = PREFIX + name
            subprocess.run([wine, str(binary), "-S", "-P", *settings, wav.name, "out.mp3"], cwd=work, env=environment, check=True, capture_output=True,
                           stdin=subprocess.DEVNULL, timeout=600)
            data = (work / "out.mp3").read_bytes()
            path = OUT / f"{stem}.mp3"
            path.write_bytes(data)
            frames, channels, rate = vbrx.SOURCES[source]
            command = ["-P", *settings]
            description = (f"An encode of LAmPE 4.1 ({' '.join(command)}) of {frames:,} samples per channel, {channels} channel{'s' if channels > 1 else ''} at {rate} Hz: "
                           f"{why}. No header frame and no tag.")
            manifest = vbrx.manifest_of(path, data, analyzer, description, TOOL, header=False)
            if "-p" in settings:
                # LAmPE's CRC-16 matches on no frame, and mp3guessenc leaves out the frames whose CRC fails.
                manifest["encoder"]["guessenc_skips_frames"] = True
            vbrx.write_json(OUT / f"{stem}.expected.json", manifest)
            vbrx.write_json(OUT / f"{stem}.provenance.json", {
                "description": description,
                "encoder": {"tool": "LAmPE 4.1 (lampe.exe, a LAME 4.1 build that encodes mp3PRO with -P), run under Wine as a black box",
                            "binary_sha256": BINARY_SHA256, "command": ["lampe.exe", "-S", *command, "<source>.wav", f"{stem}.mp3"]},
                "input": {"name": f"{source}.wav", "frames": frames, "channels": channels, "rate": rate, "sha256": hashlib.sha256(wav.read_bytes()).hexdigest(),
                          "generator": "source_wave() in make_vbrx_fixtures.py: tones at 440 Hz (+110 Hz per channel) and 3 kHz with seeded noise"},
                "file": {"bytes": len(data), "sha256": hashlib.sha256(data).hexdigest()},
                "reproducible": True,
            })
            print(stem, len(data))


if __name__ == "__main__":
    main()
