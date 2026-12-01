#!/usr/bin/env python3
"""Writes tests/fixtures/README.md (an index of the folders) and a README.md in every folder that holds fixtures: its files, what
format each is, where it comes from and what the manifest's "description" says it tests.

    python3 scripts/fixtures/make_fixture_readmes.py             writes the READMEs
    python3 scripts/fixtures/make_fixture_readmes.py --check     fails when a README differs from what this writes, and when a
                                                                 fixture that is not on the list below has no description

A fixture is the media file or files that share a name (`x.flac`, `x.wav`) in a folder. Its manifest is `x.expected.json`; the
other files that start with its name (`.report.json`, `.decode.json`, `.measure.json`, `.provenance.json`) are its goldens and
records and are linked from its entry. Everything is read from the manifests, the name prefixes (`built-`, `external-`, `derived-`,
`apple-`), the encoder a manifest names and the scripts' own docstrings and the table of docs/development.md; nothing is guessed:
a fixture that none of these says anything about is listed as "origin not recorded".

scripts/fixtures/fixtures_without_description.json lists the fixtures (folder and name, no extension) that had no description when
the READMEs were introduced (2026-12-01). It may only shrink: a fixture that is not on it needs a description, and an entry whose
fixture now has one, or is gone, is removed (this script does it when it writes). `--create-missing-list` writes the list once.
Files with no manifest (the fuzzer's finds, files whose checksum a script changed) are listed by name and are not held to this.
"""

import argparse
import ast
import json
import os
import pathlib
import re
import sys
import urllib.parse

ROOT = pathlib.Path(__file__).resolve().parents[2]
FIXTURES = ROOT / "tests" / "fixtures"
SCRIPTS = ROOT / "scripts" / "fixtures"
MISSING_LIST = SCRIPTS / "fixtures_without_description.json"
THIS_SCRIPT = "scripts/fixtures/make_fixture_readmes.py"

SIDECARS = (".expected.json", ".report.json", ".decode.json", ".measure.json", ".provenance.json")
SIDECAR_LABELS = {".expected.json": "manifest", ".report.json": "report", ".decode.json": "decode golden",
                  ".measure.json": "measurements", ".provenance.json": "provenance"}

FORMATS = {
    ".mp1": "MPEG audio Layer I", ".mp2": "MPEG audio Layer II", ".mp3": "MPEG audio", ".flac": "FLAC", ".ogg": "Ogg",
    ".spx": "Ogg Speex", ".opus": "Ogg Opus", ".m4a": "MP4", ".m4b": "MP4", ".mp4": "MP4", ".mov": "QuickTime", ".3gp": "3GP",
    ".aac": "AAC", ".wav": "WAV", ".w64": "Wave64", ".aiff": "AIFF", ".aifc": "AIFF-C", ".caf": "CAF", ".wv": "WavPack",
    ".wvc": "WavPack correction file", ".ape": "Monkey's Audio", ".mpc": "Musepack", ".tak": "TAK", ".tta": "TTA",
    ".ofr": "OptimFROG", ".ofs": "OptimFROG", ".ofc": "OptimFROG", ".dts": "DTS", ".dtshd": "DTS-HD", ".ac3": "AC-3",
    ".eac3": "E-AC-3", ".thd": "Dolby TrueHD", ".mlp": "MLP", ".mka": "Matroska", ".mkv": "Matroska", ".webm": "WebM",
    ".asf": "ASF", ".wma": "ASF (WMA)", ".bin": "Raw bytes",
}

# Folders whose purpose the scripts' docstrings and the table do not say; each sentence is from docs/development.md.
FOLDER_NOTES = {
    "fuzz": "Inputs the fuzzer (`tests/Encspect.Fuzz`) once failed on, kept as regression inputs of `FuzzRegressionTests`; the "
            "name starts with the format. Covers several formats and has no manifests.",
    "ogg/fuzz": "Inputs the fuzzer once failed on in Ogg streams, kept as regression inputs. No manifests.",
    "measurement": "Signals, encoder-written lossy files decoded and stored as FLAC, and resampled files, each with the figures "
                   "the measurements must give (`.measure.json`). Covers several formats.",
    "aac/apple": "Files written by Apple's AAC encoder (`afconvert`) on macOS runners, with their `.provenance.json` records.",
}

TOKEN = re.compile(r"`([^`]+)`")
SCRIPT_NAME = re.compile(r"^[\w.-]+\.(?:py|ps1)$")
NOT_WRITERS = re.compile(r"(_model|_tool|_signal|_signals|_cases|_specs|_tables|_decoded|_old|_legacy)\.(py|ps1)$|^(check|crosscheck|compare)_")


def rel(path):
    return path.relative_to(FIXTURES).as_posix()


def load_json(path):
    with open(path, encoding="utf-8") as handle:
        return json.load(handle)


def scan():
    """The folders of tests/fixtures that hold media files: {folder: {stem: {"media": [...], "sidecars": {suffix: name}}}},
    and the JSON files no fixture owns."""
    folders = {}
    for directory, subdirs, files in os.walk(FIXTURES):
        subdirs.sort()
        folder = pathlib.Path(directory)
        name = rel(folder) if folder != FIXTURES else ""
        media = sorted(f for f in files if not f.endswith(".json") and f != "README.md")
        json_files = sorted(f for f in files if f.endswith(".json"))
        if not media:
            continue
        fixtures = {}
        for f in media:
            fixtures.setdefault(os.path.splitext(f)[0], {"media": [], "sidecars": {}})["media"].append(f)
        owned = set()
        for stem, entry in fixtures.items():
            for suffix in SIDECARS:
                if stem + suffix in json_files:
                    entry["sidecars"][suffix] = stem + suffix
                    owned.add(stem + suffix)
        folders[name] = {"fixtures": fixtures, "other": [f for f in json_files if f not in owned]}
    return folders


def development_table():
    """{folder: (format label, [scripts])} from the table of fixtures in docs/development.md."""
    rows = {}
    lines = (ROOT / "docs" / "development.md").read_text(encoding="utf-8").splitlines()
    start = next(i for i, line in enumerate(lines) if line.startswith("| Format | Fixtures | Scripts"))
    for line in lines[start + 2:]:
        if not line.startswith("|"):
            break
        cells = [c.strip() for c in line.strip().strip("|").split(" | ")]
        if len(cells) < 3:
            continue
        label, folders, scripts = cells[0], cells[1], cells[2]
        names = []
        for token in TOKEN.findall(scripts):
            if SCRIPT_NAME.match(token) and not NOT_WRITERS.search(token) and token not in names \
                    and any(SCRIPTS.rglob(token)):
                names.append(token)
        for token in TOKEN.findall(folders):
            token = token[len("tests/fixtures/"):] if token.startswith("tests/fixtures/") else token
            rows.setdefault(token, (label, names))
    return rows


def docstring_folders(folder_names):
    """{folder with a slash: [(script, first docstring line)]}: the scripts whose docstring names the folder."""
    found = {}
    for path in sorted(SCRIPTS.glob("*.py")):
        try:
            doc = ast.get_docstring(ast.parse(path.read_text(encoding="utf-8")))
        except SyntaxError:
            continue
        if not doc or not path.name.startswith(("make_", "import_")) or NOT_WRITERS.search(path.name):
            continue
        first = " ".join(doc.split("\n\n")[0].split())
        for folder in folder_names:
            if "/" not in folder:
                continue
            pattern = r"tests/fixtures/%s(?![\w-])|(?<![\w/-])%s(?![\w-])" % (re.escape(folder), re.escape(folder))
            if re.search(pattern, doc):
                found.setdefault(folder, []).append((path.name, first))
    return found


def folder_facts(folder, table, discovered):
    """(label, scripts, one line) for a folder."""
    if folder in table:
        label, scripts = table[folder]
    elif folder.split("/")[-1] == "sample-kit" and "<format>/sample-kit" in table:
        label, scripts = table["<format>/sample-kit"]
    else:
        label, scripts = None, []
    found = discovered.get(folder)
    if found:
        scripts = [name for name, _ in found]
    elif folder not in table and not scripts:
        parent = folder
        while "/" in parent and not scripts:
            parent = parent.rsplit("/", 1)[0]
            if parent in table:
                scripts = table[parent][1]
    note = FOLDER_NOTES.get(folder)
    if not note and folder.endswith("/damaged-units"):
        note = "Files whose stored checksum of one unit was changed, so that unit fails its check while its data stays intact (docs/design/damaged-units.md)."
    if not note and folder.endswith("/sample-kit"):
        note = "A selection of the files of a private sample kit, imported without running an encoder."
    if note:
        line = note
    elif label:
        line = label + "."
    elif "/" in folder:
        line = "A topic folder of `%s`; its scripts are those of that format." % folder.rsplit("/", 1)[0]
    else:
        line = ""
    return label, scripts, line


def clip(text, limit=200):
    text = " ".join(str(text).split())
    return text if len(text) <= limit else text[:limit - 1].rstrip() + "…"


def escape(text):
    """Collapses white space and keeps a '<' of the text from being read as HTML, outside code spans."""
    parts = " ".join(str(text).split()).split("`")
    return "`".join(p.replace("<", "&lt;") if i % 2 == 0 else p for i, p in enumerate(parts))


def encoder_text(encoder):
    """What a manifest's `encoder` value says, or None."""
    if isinstance(encoder, str):
        return clip(encoder.splitlines()[0]) if encoder.strip() else None
    if not isinstance(encoder, dict):
        return None
    if isinstance(encoder.get("tool"), str) and encoder["tool"].strip():
        return clip(encoder["tool"].splitlines()[0])
    if isinstance(encoder.get("command"), list) and encoder["command"]:
        return "`%s`" % clip(" ".join(str(c) for c in encoder["command"]), 120)
    if isinstance(encoder.get("name"), str):
        return clip(" ".join(x for x in (encoder["name"], str(encoder.get("version") or "")) if x))
    return None


def provenance_text(record):
    for key in ("encoder", "tool"):
        value = record.get(key)
        if isinstance(value, str) and value.strip():
            return clip(value.splitlines()[0])
        if isinstance(value, dict):
            text = encoder_text(value)
            if text:
                return text
    return None


def origin(stem, manifest, provenance):
    """(group, text): where the fixture comes from, as the manifest and the name say."""
    name = stem.split("/")[-1]
    encoder = manifest.get("encoder") if manifest else None
    built = encoder.get("built") if isinstance(encoder, dict) else None
    tool = encoder_text(encoder) if built is None else None
    if tool is None and provenance:
        tool = provenance_text(provenance)
    if built is not None or name.startswith("built-"):
        return "built", "hand-built" + (": " + clip(built) if isinstance(built, str) else (" (%s)" % tool if tool else ""))
    if name.startswith("derived-"):
        return "derived", "derived from another file" + (", encoder: " + tool if tool else "")
    if tool or name.startswith(("external-", "apple-")):
        return "encoder", "encoder: " + tool if tool else "encoder-written (name prefix), tool not recorded in the manifest"
    return "unrecorded", "origin not recorded"


GROUP_TITLES = [
    ("built", "Hand-built"),
    ("encoder", "Written by an encoder"),
    ("derived", "Derived from other files"),
    ("unrecorded", "Origin not recorded"),
    ("nomanifest", "Files without a manifest"),
]


def link(name):
    return "[`%s`](%s)" % (name, urllib.parse.quote(name))


def entry_lines(stem, entry, data, folder_note):
    name_links = ", ".join(link(m) for m in entry["media"])
    formats = []
    for m in entry["media"]:
        f = FORMATS.get(os.path.splitext(m)[1], os.path.splitext(m)[1].lstrip(".").upper())
        if f not in formats:
            formats.append(f)
    manifest = data["manifest"]
    lines = ["- %s: %s; %s." % (name_links, ", ".join(formats), data["origin"])]
    if manifest is not None:
        description = manifest.get("description")
        lines.append("  - %s" % (escape(description) if isinstance(description, str) and description.strip() else "No description yet."))
    else:
        description = data["provenance"].get("description") if data["provenance"] else None
        if isinstance(description, str) and description.strip():
            lines.append("  - %s" % escape(description))
    if entry["sidecars"]:
        lines.append("  - Alongside: " + ", ".join("[%s](%s)" % (SIDECAR_LABELS[s], urllib.parse.quote(n)) for s, n in sorted(entry["sidecars"].items(), key=lambda kv: SIDECARS.index(kv[0]))) + ".")
    return lines


def build():
    folders = scan()
    table = development_table()
    discovered = docstring_folders(list(folders))
    outputs = {}
    summary = {}
    missing = []
    for folder in sorted(folders):
        info = folders[folder]
        label, scripts, line = folder_facts(folder, table, discovered)
        groups = {key: [] for key, _ in GROUP_TITLES}
        with_manifest = without_description = 0
        for stem in sorted(info["fixtures"]):
            entry = info["fixtures"][stem]
            manifest = load_json(FIXTURES / folder / entry["sidecars"][".expected.json"]) if ".expected.json" in entry["sidecars"] else None
            provenance = load_json(FIXTURES / folder / entry["sidecars"][".provenance.json"]) if ".provenance.json" in entry["sidecars"] else None
            if manifest is None:
                group, text = "nomanifest", "no manifest"
                if provenance and provenance_text(provenance):
                    text = "encoder: " + provenance_text(provenance)
            else:
                with_manifest += 1
                group, text = origin(stem, manifest, provenance)
                description = manifest.get("description")
                if not (isinstance(description, str) and description.strip()):
                    without_description += 1
                    missing.append("%s/%s" % (folder, stem))
            groups[group].append("\n".join(entry_lines(stem, entry, {"manifest": manifest, "provenance": provenance, "origin": text}, line)))
        total = len(info["fixtures"])
        summary[folder] = (total, with_manifest, without_description, line)
        out = ["# Fixtures in `%s`" % folder, "",
               "Written by `%s`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated "
               "(`python3 scripts/fixtures/make_fixture_readmes.py`)." % THIS_SCRIPT, ""]
        if line:
            out += [line, ""]
        if scripts:
            out += ["Scripts of `scripts/fixtures` that write this folder (docs/development.md): " + ", ".join("`%s`" % s for s in scripts) + ".", ""]
        out += ["- Fixtures: %d." % total, "- With a manifest: %d, of which without a description: %d." % (with_manifest, without_description),
                "- Without a manifest: %d." % (total - with_manifest)]
        subfolders = sorted(f for f in folders if f.startswith(folder + "/") and "/" not in f[len(folder) + 1:])
        if subfolders:
            out += ["", "Subfolders: " + ", ".join("[`%s`](%s/README.md)" % (f[len(folder) + 1:], f[len(folder) + 1:]) for f in subfolders) + "."]
        if folder.count("/"):
            out += ["", "Parent folder: [`%s`](../README.md)." % folder.rsplit("/", 1)[0]]
        out += ["", "Back to the [index of the folders](%s)." % ("../" * (folder.count("/") + 1) + "README.md")]
        for key, title in GROUP_TITLES:
            if groups[key]:
                out += ["", "## %s (%d)" % (title, len(groups[key])), ""]
                out += groups[key]
        if info["other"]:
            out += ["", "## Other files", "", "JSON files that belong to no fixture of this folder:", ""]
            out += ["- " + link(f) for f in info["other"]]
        outputs[FIXTURES / folder / "README.md"] = "\n".join(out) + "\n"

    index = ["# Test fixtures", "",
             "Written by `%s`; do not edit it. Every folder below that holds fixtures has a README.md that lists its files, "
             "the format of each, where it comes from and what its manifest's `description` says it tests." % THIS_SCRIPT, "",
             "- A new fixture carries a `description` in its manifest (`x.expected.json`); `--check` fails on one without.",
             "- The fixtures that had none on 2026-12-01 are in `scripts/fixtures/fixtures_without_description.json`, which only shrinks.",
             "- Files with no manifest (the fuzzer's finds, files a script changed) are listed by name.",
             "- How the folders are made: \"Fixtures and cross-checks\" in [docs/development.md](../../docs/development.md).", ""]
    totals = [sum(s[i] for s in summary.values()) for i in range(3)]
    index += ["Fixtures: %d in %d folders; with a manifest: %d; without a description: %d." % (totals[0], len(summary), totals[1], totals[2]), "",
              "## Folders", ""]
    for folder in sorted(summary):
        total, with_manifest, no_description, line = summary[folder]
        text = "- [`%s`](%s/README.md): %d fixture%s" % (folder, folder, total, "" if total == 1 else "s")
        if no_description:
            text += ", %d without a description" % no_description
        index.append(text + ("." if not line else ". " + line))
    outputs[FIXTURES / "README.md"] = "\n".join(index) + "\n"
    return outputs, sorted(missing), summary


def current_readmes():
    return {p for p in FIXTURES.rglob("README.md")}


def read_list():
    if not MISSING_LIST.exists():
        return None
    return load_json(MISSING_LIST)


def write_list(entries):
    MISSING_LIST.write_text(json.dumps(sorted(entries), indent=1) + "\n", encoding="utf-8")


def main():
    parser = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    parser.add_argument("--check", action="store_true", help="fail when a README differs or a new fixture has no description")
    parser.add_argument("--create-missing-list", action="store_true", help="write fixtures_without_description.json from today's state")
    args = parser.parse_args()

    outputs, missing, summary = build()
    listed = read_list()
    if args.create_missing_list:
        if listed is not None:
            sys.exit("%s exists; the list only shrinks, so it is not written again." % MISSING_LIST.relative_to(ROOT))
        write_list(missing)
        listed = missing

    problems = []
    if listed is None:
        problems.append("%s is missing (--create-missing-list writes it once)." % MISSING_LIST.relative_to(ROOT))
        listed = []
    new = sorted(set(missing) - set(listed))
    stale = sorted(set(listed) - set(missing))
    for fixture in new:
        problems.append("%s has no description: add one to its manifest (the fixtures without one are frozen in %s)." % (fixture, MISSING_LIST.name))
    if stale and args.check:
        for fixture in stale:
            problems.append("%s is on the list but has a description now or is gone: remove it from %s." % (fixture, MISSING_LIST.name))

    if args.check:
        for path, text in outputs.items():
            if not path.exists() or path.read_text(encoding="utf-8") != text:
                problems.append("%s is not what %s writes." % (path.relative_to(ROOT).as_posix(), THIS_SCRIPT))
        for path in sorted(current_readmes() - set(outputs)):
            problems.append("%s should not exist (its folder holds no fixtures)." % path.relative_to(ROOT).as_posix())
        if problems:
            print("\n".join(problems[:50]))
            if len(problems) > 50:
                print("... and %d more" % (len(problems) - 50))
            print("Run: python3 %s" % THIS_SCRIPT)
            return 1
        print("%d READMEs are current; %d fixtures have no description yet (all on the list)." % (len(outputs), len(missing)))
        return 0

    if new:
        print("\n".join(problems))
        return 1
    if stale:
        write_list([f for f in listed if f in set(missing)])
    for path, text in outputs.items():
        if not path.exists() or path.read_text(encoding="utf-8") != text:
            path.write_text(text, encoding="utf-8", newline="\n")
    for path in current_readmes() - set(outputs):
        path.unlink()
    print("%d READMEs written; %d fixtures, %d without a description." % (len(outputs), sum(s[0] for s in summary.values()), len(missing)))
    return 0


if __name__ == "__main__":
    sys.exit(main())
