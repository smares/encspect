"""Builds exhale, Christian Helmrich's Extended HE-AAC (USAC) encoder, for encoder-written fixtures: version 1.2.2
from gitlab.com/ecodis/exhale at its tag's commit (from a git bundle in the private repository where the
original no longer serves it), with its own makefile.

exhale is under the exhale Copyright License; it is built for encoding this project's own test signals and
not redistributed.
"""

import pathlib
import subprocess
import sys
import tempfile

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import downloads  # noqa: E402

REPOSITORY = "https://gitlab.com/ecodis/exhale.git"
COMMIT = "8cddccddec9d44b156fc7390a926e87691ce2668"  # v1.2.2
VERSION = "version 1.2.2"


BUNDLE_SHA256 = "3e72f4db1b3bdb9ed24110fa77dd429ab644100345a0bcfe0ed056f291a0f15b"


def pins():
    return [downloads.pin("encoders", "exhale", REPOSITORY, COMMIT, BUNDLE_SHA256)]


def build():
    directory = pathlib.Path(tempfile.mkdtemp(prefix="exhale-"))
    pins()[0].fetch(directory)
    subprocess.run(["make", "release", "-j4"], cwd=directory, check=True, capture_output=True)
    binary = directory / "bin" / "exhale"
    result = subprocess.run([str(binary)], capture_output=True, text=True)
    if VERSION not in result.stdout + result.stderr:
        raise SystemExit(f"{binary} is not exhale {VERSION}")
    return binary
