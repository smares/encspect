"""FLAME (github.com/marcoarment/flame, a LAME 4.1 beta 1 build tuned for constant bitrate, LGPL), built from a pinned commit.

The commit is fetched into a temporary directory and built with its configure script. The encoder is a black box here: its sources are not read. FLAME is on by default for CBR. Its README says that
mixed blocks are available but off by default, and names no command-line option that turns them on, so no fixture has them.
"""

import pathlib
import subprocess
import tempfile

REPOSITORY = "https://github.com/marcoarment/flame.git"
COMMIT = "7f495df1fab3872e51bdd28ddcdc6dec3a5777c1"
NAME = "flame"
BANNER = "version 4.1 (beta 1 git-7f495df,"


def commit_problems(only=None):
    """For check_sources.py: the problem, if any, with the repository serving the pinned commit; only, if given, is a set of addresses to check."""
    address = f"{REPOSITORY} {COMMIT}"
    if only is not None and address not in only:
        return []
    with tempfile.TemporaryDirectory(prefix="flame-check-") as directory:
        subprocess.run(["git", "init", "-q", directory], check=True)
        result = subprocess.run(["git", "-C", directory, "fetch", "-q", "--depth", "1", REPOSITORY, COMMIT], capture_output=True, text=True)
        if result.returncode != 0:
            return [f"{address}: {result.stderr.strip().splitlines()[-1] if result.stderr.strip() else f'git exit {result.returncode}'}"]
        head = subprocess.run(["git", "-C", directory, "rev-parse", "FETCH_HEAD"], capture_output=True, text=True).stdout.strip()
        return [] if head == COMMIT else [f"{address}: serves {head}"]


def build():
    """Fetches and builds the lame front end in a temporary directory and returns its path."""
    directory = pathlib.Path(tempfile.mkdtemp(prefix="flame-"))
    subprocess.run(["git", "init", "-q", str(directory)], check=True)
    subprocess.run(["git", "-C", str(directory), "fetch", "-q", "--depth", "1", REPOSITORY, COMMIT], check=True)
    subprocess.run(["git", "-C", str(directory), "checkout", "-q", "--detach", "FETCH_HEAD"], check=True)
    source = directory / "lame"
    subprocess.run(["sh", "configure", "--disable-shared", "--enable-static", "--disable-decoder"], cwd=source, check=True, capture_output=True)
    subprocess.run(["make", "-j8"], cwd=source, check=True, capture_output=True)
    binary = source / "frontend" / "lame"
    banner = subprocess.run([str(binary), "--version"], capture_output=True, text=True).stdout
    if BANNER not in banner:
        raise SystemExit(f"{binary} is not FLAME at {COMMIT}: {banner[:100]}")
    return binary
