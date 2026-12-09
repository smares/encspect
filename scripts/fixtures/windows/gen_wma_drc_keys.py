#!/usr/bin/env python3
"""Writes the JSON of property keys for the DRC probe (WmaDecodeProbe, wma-drc): the GUID and property ID of the decoder's dynamic range properties, read from the Windows SDK's wmcodecdsp.h.

    python3 gen_wma_drc_keys.py <wmcodecdsp.h or the SDK's Include folder> <keys.json>

Reuses the header reader of gen_wma_keys.py. Exit status 1 when a name is not in the header. Standard library only."""
import json
import pathlib
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import gen_wma_keys  # noqa: E402

NAMES = ["WMADEC_DRCMODE", "WMADRC_AVGREF", "WMADRC_PEAKREF", "WMADRC_AVGTARGET", "WMADRC_PEAKTARGET"]


def main(argv):
    header = pathlib.Path(argv[1])
    if header.is_dir():
        candidates = sorted(header.glob("*/um/wmcodecdsp.h"), key=lambda p: [int(x) if x.isdigit() else 0 for x in p.parts[-3].split(".")])
        header = candidates[-1]
    found = gen_wma_keys.keys(header.read_text(encoding="utf-8", errors="replace"))
    out, missing = {}, []
    for n in NAMES:
        k = found.get("MFPKEY_" + n)
        if not k or len(k[3]) != 8:
            missing.append(n)
            continue
        l, w1, w2, tail, pid = k
        import uuid
        out[n] = {"guid": str(uuid.UUID(bytes_le=l.to_bytes(4, "little") + w1.to_bytes(2, "little") + w2.to_bytes(2, "little") + bytes(tail))), "pid": pid}
    pathlib.Path(argv[2]).write_text(json.dumps(out, indent=1) + "\n", encoding="utf-8")
    print(header, out, "missing:", missing)
    return 1 if missing else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
