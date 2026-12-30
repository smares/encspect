"""The GSM 6.10 source the GSM decoder and the notices refer to: libgsm 1.0.22 (Jutta Degener and Carsten Bormann, Technische Universitaet Berlin), pinned by SHA-256.

- gsm-1.0.22.tar.gz from www.quut.com, with the Internet Archive's capture as a fallback. The source is not redistributed. Its COPYRIGHT says: "Any use of this software is permitted
  provided that this notice is not removed and that neither the authors nor the Technische Universitaet Berlin are deemed to have made any representations as to the suitability of this
  software for any purpose nor are held responsible for any defects of this software", and its 2009 addition: "Permission to use, copy, modify, and distribute this software for any
  purpose with or without fee is hereby granted, provided that this notice is not removed ...".
- Its COPYRIGHT is the text scripts/release/make_notices.py puts in THIRD-PARTY-NOTICES.md (--fetch checks the hash).
- The decoder follows src/decode.c, short_term.c, long_term.c, rpe.c, add.c, table.c and gsm_decode.c of this archive; the library the system's FFmpeg links (libgsm 1.0.19) is run only as a
  black box by crosscheck_adpcm_gsm_pcm.py. The ChangeLog of 1.0.22 lists, after patchlevel 17 (which avoids left shifts of signed integers), only changes to the Makefile, the C++ guards of gsm.h
  and the archive's compression, so the decoding path of patchlevel 19 equals 1.0.22's.
"""

import pathlib

import downloads

NAME = "gsm-1.0.22.tar.gz"
SHA256 = "f0072e91f6bb85a878b2f6dbf4a0b7c850c4deb8049d554c65340b3bf69df0ac"
ADDRESSES = [
    "https://www.quut.com/gsm/gsm-1.0.22.tar.gz",
    downloads.archived("https://www.quut.com/gsm/gsm-1.0.22.tar.gz", "2024"),
    downloads.private(f"mirrors/tools/encoders/{NAME}"),
]


def sources():
    """(name, SHA-256, addresses) of every file this script downloads."""
    yield NAME, SHA256, ADDRESSES


def fetch(directory):
    path = pathlib.Path(directory) / NAME
    downloads.fetch(ADDRESSES, SHA256, path)
    return path
