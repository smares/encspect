#!/usr/bin/env python3
"""Compares the PCM that Encspect's decoders "adpcm" and "gsm610" deliver with black-box tools, sample for sample
(docs/formats/wav.md, "ADPCM and GSM 6.10"; docs/development.md, "ADPCM and GSM 6.10 decoding").

    crosscheck_adpcm_gsm_pcm.py [--pcmdump CMD] [--ffmpeg PATH] [--sox PATH] [--keep DIR] [FILE ...]

CMD runs a built tests/Encspect.PcmDump, for example "dotnet tests/Encspect.PcmDump/bin/Release/net10.0/Encspect.PcmDump.dll" (the default is that path relative to
the repository). With no FILE the script takes every WAV, Wave64 and AIFF-C file of tests/fixtures whose manifest has a "pcm" stream for an ADPCM or GSM 6.10 coding.
FFmpeg and SoX are run as black boxes; no source of either is read.

For each file the analyzer's samples (16-bit, interleaved) must equal:

- the manifest's pcm.md5, which adpcm_model.py works out from the specifications apart from the analyzer (every file);
- FFmpeg's decode for Microsoft ADPCM and GSM 6.10, with no difference allowed;
- SoX's decode for IMA ADPCM in WAVE, with no difference allowed. FFmpeg's decoder rebuilds a code's difference as ((2 * code + 1) * step) >> 3 where IMA's recommendation adds
  step >> 3 and the shifted steps the code's bits select, so the two differ by a few least significant bits that build up; the script holds adpcm_model.py's variant that
  FFmpeg computes to FFmpeg's output exactly, which is the explanation of the difference;
- for IMA ADPCM of AIFF-C ("ima4"), no tool decodes it as the analyzer does: a packet's header holds only the top 9 bits of the predictor, and FFmpeg keeps the running predictor
  when the header's step index is the running one and its predictor is within 127 of it (observed black-box; the script holds adpcm_model.py's variant to FFmpeg's output exactly), where the
  analyzer takes the header's value as the format states it. Their difference is held to at most 127 least significant bits at every sample.

The script fails if a sample differs where no difference is allowed, if a tool fails on a file it should decode, or if no file was compared.
"""

import argparse
import hashlib
import json
import pathlib
import shlex
import struct
import subprocess
import sys
import tempfile

HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import adpcm_model  # noqa: E402

ROOT = HERE.parents[1]
FIXTURES = ROOT / "tests" / "fixtures"
DEFAULT_PCMDUMP = "dotnet " + str(ROOT / "tests" / "Encspect.PcmDump" / "bin" / "Release" / "net10.0" / "Encspect.PcmDump.dll")


def default_files():
    out = []
    for pattern in ("wav/*.wav", "wav/*.w64", "aiff/*.aifc"):
        for path in sorted(FIXTURES.glob(pattern)):
            manifest = manifest_of(path)
            stream = (manifest or {}).get("stream") or {}
            if isinstance(stream, dict) and "pcm" in stream and kind_of(path, manifest) is not None:
                out.append(path)
    return out


def manifest_of(path):
    manifest_file = path.with_name(path.name.rsplit(".", 1)[0] + ".expected.json")
    return json.loads(manifest_file.read_text(encoding="utf-8")) if manifest_file.exists() else None


def samples(raw):
    return list(struct.unpack(f"<{len(raw) // 2}h", raw[:len(raw) // 2 * 2]))


def kind_of(path, manifest):
    stream = manifest["stream"]
    if stream.get("type") == "ima4":
        return "ima-qt"
    if stream.get("type") == "GSM ":
        return "gsm"
    return {"Microsoft ADPCM": "ms", "IMA ADPCM": "ima-wav", "GSM 6.10": "gsm-wav49"}.get(stream.get("codec"))


def sox_reference(sox, path):
    result = subprocess.run([sox, str(path), "-t", "raw", "-e", "signed", "-b", "16", "-L", "-"], capture_output=True)
    return result.stdout if result.returncode == 0 and result.stdout else None


def ffmpeg_reference(ffmpeg, path):
    result = subprocess.run([ffmpeg, "-v", "error", "-nostdin", "-i", str(path), "-f", "s16le", "-"], capture_output=True)
    return result.stdout if result.returncode == 0 and result.stdout else None


def data_of(path):
    """The bytes of the first data chunk (WAVE, Wave64) or the sound data of an AIFF-C file, and the format chunk's body."""
    data = path.read_bytes()
    if data[:4] == b"FORM":
        at = data.index(b"SSND")
        size, offset = struct.unpack_from(">II", data, at + 4)
        return data[at + 16 + offset:at + 8 + size], None
    if data[:4] == b"RIFF":
        position = 12
        body = None
        while position + 8 <= len(data):
            name = data[position:position + 4]
            size = int.from_bytes(data[position + 4:position + 8], "little")
            if name == b"fmt ":
                body = data[position + 8:position + 8 + size]
            if name == b"data":
                return data[position + 8:position + 8 + size], body
            position += 8 + size + (size & 1)
    # Wave64: 16-byte GUIDs and 8-byte sizes that include the header.
    position = 40
    body = None
    while position + 24 <= len(data):
        guid = data[position:position + 16]
        size = int.from_bytes(data[position + 16:position + 24], "little")
        if guid[:4] == b"fmt ":
            body = data[position + 24:position + size]
        if guid[:4] == b"data":
            return data[position + 24:position + size], body
        position += (size + 7) & ~7
    return None, None


def check(path, pcmdump, ffmpeg, sox, base, number):
    problems, notes = [], []
    manifest = manifest_of(path)
    kind = kind_of(path, manifest)
    dump = base / f"dump{number}"
    result = subprocess.run(shlex.split(pcmdump) + [str(dump), str(path)], capture_output=True)
    if result.returncode != 0:
        return [f"PcmDump exits {result.returncode}: {result.stderr.decode('utf-8', 'replace')[-300:]}"], notes
    dumped = list(dump.glob("0000-*.s0.pcm"))
    if not dumped:
        return ["the analyzer decodes no stream"], notes
    mine_raw = dumped[0].read_bytes()
    mine = samples(mine_raw)
    wanted = manifest["stream"]["pcm"]
    if hashlib.md5(mine_raw).hexdigest() != wanted["md5"] or len(mine) != wanted["samples"] * manifest["stream"]["channels"]:
        problems.append(f"the analyzer's samples hash to {hashlib.md5(mine_raw).hexdigest()}, the model's {wanted['md5']}")
    external = path.name.startswith("external-")
    if not external:
        return problems, ["model only (a file built for the analyzer)"]

    reference = ffmpeg_reference(ffmpeg, path)
    if reference is None:
        problems.append("ffmpeg does not decode the file")
        return problems, notes
    theirs = samples(reference)
    channels = manifest["stream"]["channels"]
    if kind in ("ms", "gsm-wav49", "gsm"):
        if theirs != mine:
            problems.append(f"the samples differ from ffmpeg's ({sum(1 for a, b in zip(mine, theirs) if a != b)} of {len(mine)})")
        else:
            notes.append(f"equal to ffmpeg, {len(mine)} samples")
    elif kind == "ima-wav":
        other = sox_reference(sox, path)
        if other is None:
            problems.append("sox does not decode the file")
        elif samples(other) != mine:
            problems.append("the samples differ from sox's")
        else:
            notes.append(f"equal to sox, {len(mine)} samples")
        body, fmt = data_of(path)
        align = struct.unpack_from("<H", fmt, 12)[0]
        columns = []
        for p in range(0, len(body), align):
            columns.append(adpcm_model.ima_wav_block(body[p:p + align], channels, rounding=True))
        rows = [[] for _ in range(channels)]
        for block in columns:
            for c in range(channels):
                rows[c] += block[c]
        model = [rows[c][i] for i in range(len(rows[0])) for c in range(channels)]
        if model != theirs:
            problems.append("the model of ffmpeg's rounding does not equal ffmpeg's output")
        else:
            worst = max(abs(a - b) for a, b in zip(mine, theirs))
            notes.append(f"ffmpeg's rounding model equals ffmpeg exactly; analyzer and ffmpeg differ by at most {worst} LSB")
    elif kind == "ima-qt":
        body, _ = data_of(path)
        carried = adpcm_model.ima_qt(body, channels, carry=True)
        model = [carried[c][i] for i in range(len(carried[0])) for c in range(channels)]
        if model != theirs:
            problems.append("the model of ffmpeg's carried predictor does not equal ffmpeg's output")
        else:
            worst = max(abs(a - b) for a, b in zip(mine, theirs))
            if worst > 127:
                problems.append(f"the analyzer differs from ffmpeg by {worst} LSB, more than the 127 the header drops")
            notes.append(f"ffmpeg's carried predictor model equals ffmpeg exactly; analyzer and ffmpeg differ by at most {worst} LSB")
    return problems, notes


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("files", nargs="*", type=pathlib.Path)
    parser.add_argument("--pcmdump", default=DEFAULT_PCMDUMP)
    parser.add_argument("--ffmpeg", default="ffmpeg")
    parser.add_argument("--sox", default="sox")
    parser.add_argument("--keep", type=pathlib.Path)
    args = parser.parse_args(argv)
    files = args.files or default_files()
    if not files:
        print("no ADPCM or GSM 6.10 file")
        return 2
    failed = 0
    with tempfile.TemporaryDirectory() as temporary:
        base = args.keep or pathlib.Path(temporary)
        base.mkdir(parents=True, exist_ok=True)
        for number, path in enumerate(files):
            problems, notes = check(path, args.pcmdump, args.ffmpeg, args.sox, base, number)
            for problem in problems:
                print(f"FAIL {path.name}: {problem}")
            if problems:
                failed += 1
            else:
                print(f"ok   {path.name} ({'; '.join(notes)})")
    print(f"{len(files)} files compared, {failed} failed")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
