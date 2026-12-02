"""The GSM 6.10 source the GSM decoder and the notices refer to: libgsm 1.0.22 (Jutta Degener and Carsten Bormann, Technische Universitaet Berlin), pinned by SHA-256.

- gsm-1.0.22.tar.gz from www.quut.com, with the Internet Archive's capture as a fallback. The source is not redistributed; its COPYRIGHT permits use, copying, modification and
  distribution for any purpose with or without fee, provided that the notice is not removed.
- Its COPYRIGHT is the text scripts/release/make_notices.py puts in THIRD-PARTY-NOTICES.md (--fetch checks the hash).
- The decoder follows src/decode.c, short_term.c, long_term.c, rpe.c, add.c, table.c and gsm_decode.c of this archive; the library the system's FFmpeg links (libgsm 1.0.19) is run only as a
  black box by crosscheck_adpcm_gsm_pcm.py.
"""

import pathlib

import downloads

NAME = "gsm-1.0.22.tar.gz"
SHA256 = "f0072e91f6bb85a878b2f6dbf4a0b7c850c4deb8049d554c65340b3bf69df0ac"
ADDRESSES = [
    "https://www.quut.com/gsm/gsm-1.0.22.tar.gz",
    downloads.archived("https://www.quut.com/gsm/gsm-1.0.22.tar.gz", "2024"),
]


def sources():
    """(name, SHA-256, addresses) of every file this script downloads."""
    yield NAME, SHA256, ADDRESSES


def fetch(directory):
    path = pathlib.Path(directory) / NAME
    downloads.fetch(ADDRESSES, SHA256, path)
    return path
