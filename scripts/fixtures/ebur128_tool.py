"""Builds libebur128 as a black-box tool for the loudness cross-checks (docs/design/spectral-analysis.md, "Cross-checks").

libebur128 (Jan Kokemuller, MIT) is fetched at the commit of its tag v1.2.6 (from the private repository's copy where the repository does not serve it), and its single source file is compiled with ebur128_driver.c, a
small program of Encspect's own that calls the library's public API and prints the figures. The source is neither committed nor followed by Encspect's
code; the program is a tool the cross-check runs, as mp3guessenc is. Needs git and a C compiler.

    python3 scripts/fixtures/ebur128_tool.py [directory]     # builds into the directory (default .cache/ebur128) and prints the path of the driver
"""

import pathlib
import subprocess
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import downloads  # noqa: E402

REPOSITORY = "https://github.com/jiixyj/libebur128"
COMMIT = "67b33abe1558160ed76ada1322329b0e9e058b02"  # tag v1.2.6
NAME = f"libebur128-{COMMIT[:12]}"
# The private repository's copy: a git bundle of the commit, for when the repository is gone.
BUNDLE = f"{NAME}.bundle"
BUNDLE_PATH = f"mirrors/tools/decoders/{BUNDLE}"
BUNDLE_SHA256 = "9d3a11aeb137c93b35cb9ee9beb21752937c2dd798ca40876fdcbfe9dc35d2ea"
ROOT = pathlib.Path(__file__).resolve().parents[2]


def build(directory):
    """The path of the built ebur128_driver; fetches and compiles only when it is not there."""
    directory = pathlib.Path(directory)
    driver = directory / "ebur128_driver"
    if driver.exists():
        return driver
    source = directory / "libebur128"
    directory.mkdir(parents=True, exist_ok=True)
    downloads.fetch_commit(source, REPOSITORY, COMMIT, BUNDLE_PATH, BUNDLE_SHA256)
    subprocess.run(["gcc", "-O2", "-I", str(source / "ebur128"), "-I", str(source / "ebur128" / "queue"), str(source / "ebur128" / "ebur128.c"),
                    str(ROOT / "scripts" / "fixtures" / "ebur128_driver.c"), "-lm", "-o", str(driver)], check=True)
    return driver


if __name__ == "__main__":
    print(build(sys.argv[1] if len(sys.argv) > 1 else ROOT / ".cache" / "ebur128"))
