#!/usr/bin/env python3
"""Downloads the specification the CCITT J.17 de-emphasis of the MPEG audio decoder is read against,
pinned by its SHA-256, into a directory outside the repository, which may not hold it:

- ITU-T Recommendation J.17 (Blue Book, 1988), "Pre-emphasis used on sound-programme circuits": the pre-emphasis insertion loss
  10 log10((75 + (w / 3000)^2) / (1 + (w / 3000)^2)) dB, Table 1/J.17 with its values, the complementary de-emphasis and the tolerance of
  0.25 dB with the levels at 800 Hz made to coincide.

    python3 scripts/fixtures/mpeg_specs.py [directory]
"""

import pathlib
import sys

import downloads

NAME = "itu-t-j17-1988.pdf"
SHA256 = "a123a1a6bd9587d041010f0e7c9509c1a1086c192c3c382826668401bbe499e7"
ADDRESSES = ["https://www.itu.int/rec/dologin_pub.asp?lang=e&id=T-REC-J.17-198811-I!!PDF-E&type=items"]


def fetch(directory):
    directory = pathlib.Path(directory)
    directory.mkdir(parents=True, exist_ok=True)
    downloads.fetch(ADDRESSES, SHA256, directory / NAME)
    return directory / NAME


def main():
    path = fetch(sys.argv[1] if len(sys.argv) > 1 else "mpeg-specs")
    print(f"{path}: SHA-256 {SHA256}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
