#!/usr/bin/env python3
"""Hand-built Windows Media Audio version 2 files that show what a decoder does with the held exponents of a channel not coded in a block that sends exponents
(docs/design/wma-standard-decoding.md, "A channel not coded when exponents are sent"): Microsoft's decoder makes them flat at their largest value, whatever the size of the
block they were held at. No committed file of an encoder tells that rule from the others.

The blocks and the syntax are those of the probe set that asked Microsoft's decoder (windows/make_wma_exponent_probes.py, whose cases these files join), in the container of a
committed Windows-encoded file.

    python3 scripts/fixtures/make_wma_exponent_fixtures.py NAME OUTPUT.asf
"""

import pathlib
import sys

HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
sys.path.insert(0, str(HERE / "windows"))
import asf_model  # noqa: E402
import make_wma_exponent_probes as probes  # noqa: E402

ASF = HERE.parents[1] / "tests" / "fixtures" / "asf"
TOOL = "scripts/fixtures/make_wma_exponent_fixtures.py"
NOTE = "Not an encoder's output: the source file's superframes replaced by hand-built ones, and the media objects after them removed."

# name: (the set of the probe script, whose template and cases are used; the cases taken; the description)
FIXTURES = {
    "derived-windows-wma92-stereo-22k-32-held-exponents": (
        "plain", ("s-eq-ms-2", "s-short-ms-2", "s-short-lr-2", "s-long-ms-2"),
        "The Windows file external-windows-wma92-cbr-stereo-22k-32.wma (no noise substitution) with its superframes replaced by hand-built ones: blocks that send exponents and leave one "
        "channel uncoded, which holds exponents of a block of the same, a shorter or a longer size, then blocks that reuse them. Not an encoder's output."),
    "derived-windows-wma92-stereo-22k-20-held-exponents": (
        "noise", ("n-eq-ms-2", "n-eq-lr-2"),
        "The Windows file external-windows-wma92-cbr-stereo-22k-20-sdk.wma (noise substitution) with its superframes replaced by hand-built ones: blocks that send exponents and leave one "
        "channel uncoded, which holds exponents of a block of the same size, then blocks that reuse them. Not an encoder's output."),
}


def source(name):
    return probes.TEMPLATES[FIXTURES[name][0]]


def build(name):
    key, cases, _ = FIXTURES[name]
    raw = (ASF / probes.TEMPLATES[key]).read_bytes()
    stream = asf_model.parse(raw)["streams"][0]
    p = probes.Params(probes.read_tables(), stream)
    if key == "plain":
        p.stride = 24  # coefficients spread further, so that the frames of all four cases fit the format's bit offsets
    by_name = {case[0]: case for case in probes.CASES[key]}
    return probes.build_cases(raw, p, [by_name[c] for c in cases])[0]


if __name__ == "__main__":
    pathlib.Path(sys.argv[2]).write_bytes(build(sys.argv[1]))
