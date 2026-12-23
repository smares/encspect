#!/usr/bin/env python3
"""Takes files of the windows-wma-formats.yml run 51221369025 (part `formats`, artifact wma-av-formats) into tests/fixtures/asf: the encodes of the Windows Media Format SDK writer
that show a rule by which Microsoft's decoder differed from the analyzer (docs/development.md, "Where our samples differ from Microsoft's").

    python3 scripts/fixtures/import_windows_wma_format_fixtures.py <artifact folder>

The folder is the unpacked artifact with files.tgz unpacked into it (sdk/none/<key>-<signal>.wma, encodes.jsonl). For each file below it writes external-windows-<name>.wma, byte for byte
(the file is committed once: the File Properties object's file ID and creation date change with every run), and external-windows-<name>.provenance.json.
make_external_asf_fixtures.py --manifests-only then writes the manifests. Standard library only.
"""

import hashlib
import json
import pathlib
import shutil
import subprocess
import sys
import tempfile

from import_windows_wma_fixtures import stream_format

ROOT = pathlib.Path(__file__).resolve().parent
OUT = ROOT.parents[1] / "tests" / "fixtures" / "asf"
RUN = 51221369025
# The run's job log. The Windows Media Format SDK's version was not recorded.
RUNNER = {"image_os": "windows-2025-vs2026", "image_version": "20261213.340.1", "windows": "Microsoft Windows Server 2025", "windows_version": "10.0.26100", "architecture": "AMD64"}
FILES = {
    "000A-cbr1-002-noise": "wmavoice-cbr-mono-8k-8-noise",
    "000A-cbr1-003-noise": "wmavoice-cbr-mono-11k-10-noise",
    "0161-cbr1-012-clicks": "wma92-cbr-mono-22k-20-clicks",
    "0161-cbr1-051-av-tones": "wma92-cbr-mono-22k-16-av-tones",
    "0162-cbr1-020-clicks": "wma10pro-cbr-5.1-44k-256-clicks",
}


def pcm_hash(signal, f, seconds):
    with tempfile.TemporaryDirectory() as folder:
        path = pathlib.Path(folder) / "input.wav"
        subprocess.run([sys.executable, str(ROOT / "wma_signals.py"), str(path), "--channels", str(f["Channels"]), "--rate", str(f["Rate"]), "--bits", str(f["Bits"]), "--seconds", str(seconds),
                        "--kind", signal], check=True, stdout=subprocess.DEVNULL)
        return hashlib.sha256(path.read_bytes()).hexdigest()


def main():
    if len(sys.argv) != 2:
        raise SystemExit(__doc__)
    folder = pathlib.Path(sys.argv[1])
    records = {r["File"]: r for r in map(json.loads, (folder / "encodes.jsonl").read_text(encoding="utf-8-sig").splitlines())}
    for key, name in FILES.items():
        record = records[f"none/{key}.wma"]
        f = record["Format"]
        source = folder / "sdk" / "none" / f"{key}.wma"
        data = source.read_bytes()
        target = OUT / f"external-windows-{name}"
        shutil.copyfile(source, f"{target}.wma")
        label = " ".join(f["Name"].split())
        provenance = {
            "description": f"Encoded by the Windows Media Format SDK writer (wmvcore.dll) as {f['Codec']}, \"{label}\", from the {record['Kind']} signal.",
            "encoder": {"tool": "the Windows Media Format SDK writer (wmvcore.dll)", "path": "wmf-sdk", "codec": f["Codec"], "format_index": f["Index"], "format_description": label,
                        "format_tag": f["Tag"], "mode": "cbr"},
            "input": {"signal": record["Kind"], "channels": f["Channels"], "rate": f["Rate"], "bits": f["Bits"], "seconds": int(f["Seconds"]) if f["Seconds"] == int(f["Seconds"]) else f["Seconds"],
                      "generator": "wma_signals.py", "pcm_sha256": pcm_hash(record["Kind"], f, f["Seconds"])},
            # What the file's own header states, as the run's writer wrote it.
            "actual": dict(zip(("format_tag", "channels", "rate", "bytes_per_second", "bits"), stream_format(data))),
            "run": RUN,
            "runner": RUNNER,
            "bytes": len(data),
            "sha256": hashlib.sha256(data).hexdigest(),
            "reproducible": False,
            "note": "The File Properties object's file ID and creation date change with every run; the file is committed as written.",
        }
        pathlib.Path(f"{target}.provenance.json").write_text(json.dumps(provenance, indent=1) + "\n", encoding="utf-8")
        print(f"external-windows-{name}: {len(data)} bytes")
    return 0


if __name__ == "__main__":
    sys.exit(main())
