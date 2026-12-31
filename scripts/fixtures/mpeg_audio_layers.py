"""Where a fixture of tests/fixtures/mpeg-audio lies: at the top (one that holds frames of several layers, or of none that can be told) or in the
folder of its layer."""

import pathlib

ROOT = pathlib.Path(__file__).resolve().parents[2] / "tests" / "fixtures" / "mpeg-audio"
LAYER_FOLDERS = ("layer1", "layer2", "layer3")


def find(name):
    """The file of that name (or path below mpeg-audio), looked up at the top and in the folders of the layers; the path at the top where there is none."""
    for folder in ("", *LAYER_FOLDERS):
        if (ROOT / folder / name).exists():
            return ROOT / folder / name
    return ROOT / name


def encoded(name, extension):
    """Where an encoder's fixture is written: where it is, or, for a new one without a folder in its name, in the folder of the layer its extension names."""
    path = find(name + extension)
    return path if path.exists() or "/" in name else ROOT / f"layer{extension[-1]}" / (name + extension)
