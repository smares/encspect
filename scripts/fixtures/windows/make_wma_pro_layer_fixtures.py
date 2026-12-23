#!/usr/bin/env python3
"""The crafted WMA Professional fixtures of the upper band layer (docs/design/wma-pro-decoding.md, "The layer of low-bitrate files"): a few files of the probe set r1
(make_wma_pro_layer_probes.py), written from the committed 64 kbit/s file. make_asf_fixtures.py writes them; the bytes are deterministic. Standard library only.
"""

import hashlib
import pathlib
import sys
import tempfile

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import make_wma_pro_layer_probes as probes  # noqa: E402

TEMPLATE = "external-windows-wma10pro-cbr-stereo-44k-64.wma"
TOOL = "scripts/fixtures/windows/make_wma_pro_layer_fixtures.py"
NOTE = "Not an encoder's output: the source file's header and packets with frames written from chosen values."
PREFIX = "derived-windows-wma10pro-layer-"

# fixture name -> (file of the set, description)
FIXTURES = {
    PREFIX + "copy-noise": ("g-03", "Crafted frames whose upper band layer copies lines and fills their zeros with noise, over sources with few and many zeros."),
    PREFIX + "exponents": ("h-512", "Crafted frames of subframes of 512 samples whose upper bands have the exponents 0.5, 1 and 2."),
    PREFIX + "transform": ("i-ms", "Crafted frames whose pair has its channel transform on, so both channels' layers start at the later of the two last lines."),
    PREFIX + "not-rebuilt": ("i-l", "Crafted frames with the right channel silent and layer bits for both channels, which Microsoft's encoder was not seen to write: the layer is not rebuilt."),
}


class _Picking(probes.Maker):
    def __init__(self, template):
        super().__init__(template)
        self.wanted = {source for source, _ in FIXTURES.values()}

    def add(self, out, name, frames, notes):
        if name in self.wanted:
            super().add(out, name, frames, notes)


def build(fixtures):
    """name -> bytes, for every fixture of FIXTURES."""
    maker = _Picking(pathlib.Path(fixtures) / TEMPLATE)
    with tempfile.TemporaryDirectory() as folder:
        probes.set_r1(maker, pathlib.Path(folder))
        return {name: (pathlib.Path(folder) / f"{source}.wma").read_bytes() for name, (source, _) in FIXTURES.items()}


def provenance(name, data, source):
    return {
        "description": FIXTURES[name][1],
        "bytes": len(data),
        "sha256": hashlib.sha256(data).hexdigest(),
        "reproducible": True,
        "note": "Written by the script from the committed source; running it again gives the same bytes.",
        "derived": {"from": TEMPLATE, "tool": TOOL, "note": NOTE, "source": source},
    }
