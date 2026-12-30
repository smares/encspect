"""FLAME (github.com/marcoarment/flame, a LAME 4.1 beta 1 build tuned for constant bitrate, LGPL), built from a pinned commit.

The commit is fetched into a temporary directory (from a git bundle in the private repository where the original no longer serves it) and built with its configure script. The encoder is a black box here: its sources are not read. FLAME is on by default for CBR. Its README says that
mixed blocks are available but off by default, and names no command-line option that turns them on, so no fixture has them.
"""

import pathlib
import subprocess
import sys
import tempfile

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import downloads  # noqa: E402

REPOSITORY = "https://github.com/marcoarment/flame.git"
COMMIT = "7f495df1fab3872e51bdd28ddcdc6dec3a5777c1"
NAME = "flame"
BANNER = "version 4.1 (beta 1 git-7f495df,"


BUNDLE_SHA256 = "603ccbce27003688f7dc4d30cc880aab7d0f1ebba04cb72be2b93ad5ad2d257a"


def pins():
    return [downloads.pin("encoders", NAME, REPOSITORY, COMMIT, BUNDLE_SHA256)]


def build():
    """Fetches and builds the lame front end in a temporary directory and returns its path."""
    directory = pathlib.Path(tempfile.mkdtemp(prefix="flame-"))
    pins()[0].fetch(directory)
    source = directory / "lame"
    subprocess.run(["sh", "configure", "--disable-shared", "--enable-static", "--disable-decoder"], cwd=source, check=True, capture_output=True)
    subprocess.run(["make", "-j8"], cwd=source, check=True, capture_output=True)
    binary = source / "frontend" / "lame"
    banner = subprocess.run([str(binary), "--version"], capture_output=True, text=True).stdout
    if BANNER not in banner:
        raise SystemExit(f"{binary} is not FLAME at {COMMIT}: {banner[:100]}")
    return binary
