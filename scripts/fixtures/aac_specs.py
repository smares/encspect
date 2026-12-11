#!/usr/bin/env python3
"""Downloads the specification the timecodes of the AAC parser's MPEG4_ancillary_data are written from,
pinned by its SHA-256, into a directory outside the repository, which may not hold it:

- ETSI TS 101 154 V2.7.1 (2021-07), Specification for the use of Video and Audio Coding in Broadcast
  and Broadband Applications: Annex C.4.2.13 and C.4.2.14 (the coarse and fine grain time codes) and
  C.5 (the ancillary data of MPEG-4 AAC).

    python3 scripts/fixtures/aac_specs.py [directory]

ETSI's servers refuse curl's own user agent; downloads.py names a browser's for them.
"""

import pathlib
import sys

import downloads

SPECS = [
    ("ts_101154v020701p.pdf", "cd7bd008832c81fbb12521cb5423ebfb02fc9068bde77772fab0fde04a4d8f50",
     ["https://www.etsi.org/deliver/etsi_ts/101100_101199/101154/02.07.01_60/ts_101154v020701p.pdf"]),
]


def main():
    target = pathlib.Path(sys.argv[1] if len(sys.argv) > 1 else "aac-specs")
    target.mkdir(parents=True, exist_ok=True)
    for name, digest, addresses in SPECS:
        downloads.fetch(addresses, digest, target / name)
        print(f"{target / name}: SHA-256 {digest}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
