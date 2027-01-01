#!/usr/bin/env python3
"""Checks that a pull request changes golden reports only as its change files say (docs/design/coding-graphs.md,
"Golden reports"; docs/development.md, "Golden-change files").

    golden_additions.py [--repo DIR] [--base REV] [--head REV] [change-file ...]

It compares each changed golden (tests/**/*.report.json, and the measurement goldens *.measure.json, below) at the merge base of --base and --head with its version at
--head, as parsed JSON trees and never as bytes. A golden is the JSON array of reports the writer writes (one report
for a file): the old and new arrays must have the same length and are compared pairwise. The change file removes from the new tree what it lists as added,
reverses what it lists as renamed or moved, ignores the fields it lists as changed, maps the paths of findings and
streams through the nodes that shifted, and requires the rest to equal the old tree.

Without change-file arguments the change files are those the pull request adds or changes,
tests/fixtures/*/golden-changes.json, and tests/fixtures/golden-changes.json for a change of every format; with none, a pull request that changes at most 20 goldens passes (it is reviewed by eye) and one that
changes more fails. A changed golden that no change file covers fails. Names below are node names, as a path from the report's root (the root itself is []); a step matches
every child of that name. A change file:

    {
      "goldens": ["tests/fixtures/mpeg-audio/", "tests/fixtures/mp4/some.report.json"],   # files or folders it covers
      "added":   [{"scope": "stream", "key": "categorySeries"},                      # a key of every stream
                  {"scope": "stream", "array": "series", "name": "Coded Bandwidth"}, # elements of a stream's array; "streams": [0] limits it to those streams
                  {"scope": "stream", "array": "series", "name": "Bitrate", "key": "concept"},  # a key of those elements
                  {"scope": "report", "key": "someKey"},
                  {"scope": "streams", "codec": "PCM"},                                  # whole streams of that codec the golden gains (a container that reports one it did not)
                  {"scope": "finding", "code": "speex.granule-beyond-packets"},          # a finding the golden gains; one the old report has stays
                  {"scope": "node", "parent": ["MPEG Audio", "Statistics"], "name": "Stereo Coding"},
                  {"scope": "node", "parent": ["MP4", "Track 1 Samples", "AAC"], "name": "Access Unit", "last": 1}],  # one more node of a kind the parent has, last
      "renamed": [{"parent": ["MPEG Audio", "Statistics"], "from": "Bandwidth", "to": "Coded Bandwidth"}],  # only where the old report has it
      "renamedSeries": [{"array": "categorySeries", "from": "Window Sequences", "to": "Block Usage"}],  # a series of a stream renamed (and the groupOf and xSeries that name it); only where the old stream has it
      "moved":   [{"name": "Long Blocks", "from": ["Ogg", "Statistics"], "fromPosition": 4,
                   "to": ["Ogg", "Statistics", "Block Sizes"], "position": 0}],
      "changed": [{"path": ["MPEG Audio", "Statistics", "Channel Pairs"], "fields": ["value"],
                   "goldens": ["tests/fixtures/mpeg-audio/some.report.json"]},   # an entry may name the goldens it applies to, else it applies to all
                  {"scope": "stream", "fields": ["samples", "duration"]},  # fields of every stream (a companion's too) whose values may differ
                  {"scope": "stream", "array": "series", "name": "Intensity Stereo Bound", "fields": ["quantity"]},  # fields of a stream's series of that name
                  {"scope": "finding", "code": "vorbis.end-trimming-large", "fields": ["message"]}],  # fields of every finding of the code (a companion's too)
      "removed": [{"parent": ["ASF", "Data Object", "Windows Media Audio Voice", "Statistics"], "name": "Lost Samples",     # a node only the old report has;
                   "goldens": ["tests/fixtures/asf/voice-truncated.report.json"]},                                        # an entry may name the goldens it applies to
                  {"scope": "finding", "code": "wma.voice-unfinished"}],   # a finding only the old report has; "messageContains" limits it to those with that text
      "bitrate": [{"goldens": ["tests/fixtures/mp4/some.report.json"], "reason": "why the average bitrate differs"}]  # goldens whose averageBitrate may differ without lost samples
    }

"separators": true lets a text gain thousands separators in its whole numbers of four digits or more, and "renamedTexts": {"Bits Per Sample": "Bits per Sample"}
requires every text with those words, wherever in the golden it stands, to have the new ones; both hold for all three kinds of golden, and the rest of the text must be the same.
"rewritten": [{"fixtures": ["tests/fixtures/aac/some.m4a"], "reason": "why the bytes differ"}] names fixtures whose bytes the pull request changes, such as a muxer that now writes
one more box: every offset behind it moves, which no entry above can state, so the report goldens of those files are not compared. Their decode and measurement goldens are
compared with the offsets in messages masked. An entry needs a reason, and a listed fixture that the pull request does not change fails.

"addedUnits": {"Tag Size": "bytes"} lets a node of that name gain that unit where it had none.

A decode golden (*.decode.json, the JSON object {"verification": ..., "findings": ...} or {"streams": [...]} that the decoder fixture tests write) is compared the same way,
with {"scope": "decode", "fields": ["decodedSamples", "decoding"]} under "changed" (the fields may differ wherever they occur, and may be only in the new golden or only in the old one; "goldens" names the files) and
{"scope": "decode", "path": ["verification"], "from": "withCorrection", "to": "isCorrected"} under "renamedKeys". A key renamed in the streams of a report golden is
listed the same way with "scope": "stream" (the path starts at the stream).

A measurement golden (tests/fixtures/measurement/*.measure.json, the JSON object {"measurements": ..., "findings": ...} that MeasurementFixtureTests writes) is
compared the same way, with two kinds of entry: {"scope": "measurement", "path": ["levels"], "key": "lowBitsPerSpan"} under "added" takes the key out of the object
at the path under "measurements" (a step that names an array goes into each of its elements, so "perChannel" reaches every channel), and
{"scope": "measurement", "path": ["levels", "digitalSilence"], "fields": ["atStart", "atEnd"], "to": 0, "goldens": [...]} under "changed" lets those fields
differ from the old golden, but only to the value "to" (an unchanged field is fine), and with "below": "minimumLength" only where the old value was under the golden's
levels.digitalSilence.minimumLength; the rest must equal the old golden. A key renamed in an object of a measurement golden is listed under "renamedKeys":
{"path": ["spectrum", "slope"], "from": "from", "to": "fromFrequency"} (the path as for added: a step that names an array goes into each element); the new
golden has the key under the new name and the old golden under the old one, with the same value.

Paths and names are those of the new report, except "from" of renamed and moved, which are the old names. A rename counts only
where the old report has a node of the old name under the parent; where it has none, the node of the new name is an addition and the
change lists it as added too (the AAC step's "Coded Bandwidth" replaces "Bandwidth" in some goldens and is new in the others). A node
whose value or children change with its name is listed as changed under both names.
"""

import argparse
import copy
import fnmatch
import functools
import json
import pathlib
import re
import subprocess
import sys

TAG = "__path"
CHANGE_FILES = ("tests/fixtures/*/golden-changes.json", "tests/fixtures/golden-changes.json")
GOLDENS = (".report.json", ".measure.json", ".decode.json")
LONG_NUMBER = re.compile(r"(?<![\w.,#/-])-?\d{4,}(?!\w)")
# A pull request that changes more goldens than this without a change file fails: the changes of that many files are not reviewed by eye.
UNSTATED_LIMIT = 20


class ChangeError(Exception):
    pass


def matching(root, names):
    """Every node whose path of names from root is names (root for [])."""
    found = [root]
    for name in names:
        found = [child for node in found for child in node.get("children", []) if child.get("name") == name]
    return found


def tag(node, path):
    node[TAG] = path
    for index, child in enumerate(node.get("children", [])):
        tag(child, path + [index])


def untag(node):
    node.pop(TAG, None)
    for child in node.get("children", []):
        untag(child)


def has_child(report, parent, name):
    return any(child.get("name") == name for node in matching(report["root"], parent) for child in node.get("children", []))


def node_at(root, path):
    node = root
    for index in path:
        children = node.get("children", [])
        if index >= len(children):
            return None
        node = children[index]
    return node


def remove_added_streams(report, added, old):
    """Whole streams the change adds (entry: {"scope": "streams", "codec": "PCM"}): of the streams of that codec, as many as the new report has more of than the old,
    taken from the front (a stream a container did not report before is as likely to come first as last: a clear stream before a protected one), and only those whose
    first node is one the change adds under a name it lists (a node entry of the change has that name), so that a stream the change does not account for stays and fails."""
    names = {e["name"] for e in added if e.get("scope", "node") == "node"}
    for entry in added:
        if entry.get("scope") != "streams":
            continue
        surplus = sum(1 for x in report.get("streams", []) if x.get("codec") == entry["codec"]) - (sum(1 for x in old.get("streams", []) if x.get("codec") == entry["codec"]) if old is not None else 0)
        kept = []
        for stream in report.get("streams", []):
            first = node_at(report["root"], stream["nodes"][0]) if stream.get("nodes") else None
            if surplus > 0 and stream.get("codec") == entry["codec"] and first is not None and first.get("name") in names:
                surplus -= 1
                continue
            kept.append(stream)
        report["streams"] = kept


def remove_added(report, added, renamed_nodes=frozenset(), old=None):
    """Takes what the change adds out of the new report. A node that the old report has under another name (renamed_nodes: its parent's
    path and its new name) is the renamed node and stays, and so does one that the old report has under that name; a node comes out only
    when its children have come out too, which takes an entry for each (the deepest entries run first), so a child nobody listed fails."""
    remove_added_streams(report, added, old)
    for entry in sorted(added, key=lambda e: -len(e["parent"]) if e.get("scope") == "node" else 1):
        if entry.get("scope") == "finding" and "code" not in entry:
            raise ChangeError(f"an added entry with the scope finding needs a code: {json.dumps(entry)}")
        scope = entry.get("scope")
        if scope == "report":
            report.pop(entry["key"], None)
        elif scope == "streams":
            continue  # taken before the nodes, while the streams' node paths still lead somewhere
        elif scope == "stream":
            for index, stream in enumerate(report.get("streams", [])):
                # An entry may name the streams it applies to (a file of two codings, one of which had the figure before).
                if "streams" in entry and index not in entry["streams"]:
                    continue
                if "array" not in entry:
                    stream.pop(entry["key"], None)
                elif "key" in entry:
                    for element in stream.get(entry["array"], []):
                        if element.get("name") == entry["name"]:
                            element.pop(entry["key"], None)
                else:
                    # An array that the stream has empty stays; one that holds only what the change adds is the absent one.
                    elements = stream.get(entry["array"], [])
                    kept = [e for e in elements if e.get("name") != entry["name"]]
                    if len(kept) == len(elements):
                        continue
                    if kept:
                        stream[entry["array"]] = kept
                    else:
                        stream.pop(entry["array"], None)
        elif scope == "node" and "last" in entry:
            # The entry adds up to N children of that name at the end, nodes of a kind the parent already has (a unit that the data ends
            # inside, after the whole ones): only the surplus over the old report's count of them is taken back, so a golden without the
            # addition is left alone.
            olds = matching(old["root"], entry["parent"]) if old is not None else []
            for number, parent in enumerate(matching(report["root"], entry["parent"])):
                children = parent.get("children", [])
                positions = [i for i, c in enumerate(children) if c.get("name") == entry["name"]]
                known = sum(1 for c in olds[number].get("children", []) if c.get("name") == entry["name"]) if number < len(olds) else 0
                surplus = min(entry["last"], max(0, len(positions) - known)) if old is not None else entry["last"]
                dropped = set(positions[len(positions) - surplus:]) if surplus > 0 else set()
                kept = [c for i, c in enumerate(children) if i not in dropped]
                if kept:
                    parent["children"] = kept
                else:
                    parent.pop("children", None)
        elif scope == "finding":
            # A finding the change adds (entry: {"scope": "finding", "code": ...}): every finding of the code comes out of the new report.
            report["findings"] = [f for f in report.get("findings", []) if f.get("code") != entry["code"] or (old is not None and any(g.get("code") == entry["code"] for g in old.get("findings", [])))]
        elif scope == "node":
            if (tuple(entry["parent"]), entry["name"]) in renamed_nodes:
                continue
            # Parents that several nodes share (two streams of one file) are taken one by one: a parent comes out only where the old report's parent
            # at the same place lacks the node.
            olds = matching(old["root"], entry["parent"]) if old is not None else []
            for place, parent in enumerate(matching(report["root"], entry["parent"])):
                if place < len(olds) and any(c.get("name") == entry["name"] for c in olds[place].get("children", [])):
                    continue
                kept = [c for c in parent.get("children", []) if c.get("name") != entry["name"] or c.get("children")]
                if kept:
                    parent["children"] = kept
                else:
                    parent.pop("children", None)
        else:
            raise ChangeError(f"unknown scope in added: {entry}")


def detach_moved(report, moved):
    """Takes every moved node out of its new parent, and returns what to put back where it came from."""
    detached = []
    for entry in sorted(moved, key=lambda e: e["fromPosition"]):
        nodes = []
        for target in matching(report["root"], entry["to"]):
            children = target.get("children", [])
            nodes += [c for c in children if c.get("name") == entry["name"]]
            kept = [c for c in children if c.get("name") != entry["name"]]
            if kept:
                target["children"] = kept
            else:
                target.pop("children", None)
        detached.append((entry, nodes))
    return detached


def reattach_moved(report, detached):
    """Puts the moved nodes back at their old positions, once the added nodes are gone, so that the positions count
    the same siblings as in the old report."""
    for entry, nodes in detached:
        origins = matching(report["root"], entry["from"])
        if not origins:
            raise ChangeError(f"moved: no node at {entry['from']}")
        for origin in origins:
            siblings = origin.setdefault("children", [])
            siblings[entry["fromPosition"]:entry["fromPosition"]] = copy.deepcopy(nodes)


def reverse_renames(report, renamed):
    for entry in renamed:
        for parent in matching(report["root"], entry["parent"]):
            for child in parent.get("children", []):
                if child.get("name") == entry["to"]:
                    child["name"] = entry["from"]


def reverse_series_renames(report, renamed, old):
    """Gives a stream's series back the name the old report's stream (the same index) has them under; a series the old stream lacks under
    the old name is an addition, which the change lists as added."""
    for entry in renamed:
        for number, stream in enumerate(report.get("streams", [])):
            before = old.get("streams", []) if old is not None else []
            if old is not None and (number >= len(before) or not any(e.get("name") == entry["from"] for e in before[number].get(entry["array"], []))):
                continue
            for element in stream.get(entry["array"], []):
                if element.get("name") == entry["to"]:
                    element["name"] = entry["from"]
            for element in stream.get("categorySeries", []):
                if element.get("groupOf") == entry["to"]:
                    element["groupOf"] = entry["from"]
            for element in stream.get("series", []) + stream.get("categorySeries", []):
                if element.get("xSeries") == entry["to"]:
                    element["xSeries"] = entry["from"]


def drop_changed(report, changed):
    for entry in changed:
        if entry.get("scope") == "stream":
            # The streams of the file and those of its companions, such as a correction file's.
            holders = [report, *report.get("companions", [])]
            for stream in [stream for holder in holders for stream in holder.get("streams", [])]:
                if "array" in entry:
                    for element in stream.get(entry["array"], []):
                        if element.get("name") == entry["name"]:
                            for field in entry["fields"]:
                                element.pop(field, None)
                    continue
                for field in entry["fields"]:
                    stream.pop(field, None)
            continue
        if entry.get("scope") == "finding":
            if "code" not in entry or "fields" not in entry:
                raise ChangeError(f"a changed entry with the scope finding needs a code and fields: {json.dumps(entry)}")
            for finding in [finding for holder in [report, *report.get("companions", [])] for finding in holder.get("findings", [])]:
                if finding.get("code") == entry["code"]:
                    for field in entry["fields"]:
                        finding.pop(field, None)
            continue
        if entry.get("scope") == "decode":
            continue
        for node in matching(report["root"], entry["path"][:-1]):
            for child in node.get("children", []):
                if child.get("name") == entry["path"][-1]:
                    for field in entry["fields"]:
                        child.pop(field, None)


def final_paths(node, path, mapping):
    if TAG in node:
        mapping[tuple(node[TAG])] = path
    for index, child in enumerate(node.get("children", [])):
        final_paths(child, path + [index], mapping)


def map_path(path, mapping):
    """The path in the old tree of a path in the new one, or None where its node is one the change adds."""
    if path is None:
        return None
    return mapping.get(tuple(path), ["<added node>"])


def renamed_in(old, renamed):
    """The renames the old report shows: where it has a node of the old name under the parent, the node of the new name is that one
    renamed; where it has none, the node of the new name is an addition, which the change lists as added."""
    return frozenset((tuple(entry["parent"]), entry["to"]) for entry in renamed
                     if any(child.get("name") == entry["from"] for parent in matching(old["root"], entry["parent"]) for child in parent.get("children", [])))


def changed_in_old(changed, renamed, counted):
    """The changed entries as they read in the old report: a path through a node that the old report has under the old name of a
    rename goes by that name, so a change file lists such a node once, under its new name."""
    out = []
    for entry in changed:
        if entry.get("scope") in ("stream", "finding", "decode"):
            out.append(entry)
            continue
        path = list(entry["path"])
        for rename in renamed:
            parent = list(rename["parent"])
            if (tuple(parent), rename["to"]) in counted and path[:len(parent) + 1] == parent + [rename["to"]]:
                path[len(parent)] = rename["from"]
        out.append({**entry, "path": path})
    return out


def transform(new, change, old=None):
    """A new report with the change taken back, ready to compare with the old one. Without the old report every rename counts as one."""
    report = copy.deepcopy(new)
    tag(report["root"], [])
    drop_changed(report, change.get("changed", []))
    detached = detach_moved(report, change.get("moved", []))
    renamed = change.get("renamed", [])
    remove_added(report, change.get("added", []), renamed_in(old, renamed) if old is not None else frozenset((tuple(e["parent"]), e["to"]) for e in renamed), old)
    reattach_moved(report, detached)
    reverse_renames(report, change.get("renamed", []))
    reverse_series_renames(report, change.get("renamedSeries", []), old)
    mapping = {}
    final_paths(report["root"], [], mapping)
    for finding in report.get("findings", []):
        if "path" in finding:
            finding["path"] = map_path(finding["path"], mapping)
    for stream in report.get("streams", []):
        if "nodes" in stream:
            stream["nodes"] = [map_path(p, mapping) for p in stream["nodes"]]
    untag(report["root"])
    return report


def differences(old, new, path="", limit=10):
    """Readable differences between two parsed JSON trees, at most limit."""
    found = []

    def walk(a, b, where):
        if len(found) >= limit:
            return
        if isinstance(a, dict) and isinstance(b, dict):
            for key in sorted(set(a) | set(b)):
                if key not in a:
                    found.append(f"{where}/{key}: only in the new report")
                elif key not in b:
                    found.append(f"{where}/{key}: only in the old report")
                else:
                    walk(a[key], b[key], f"{where}/{key}")
        elif isinstance(a, list) and isinstance(b, list):
            if len(a) != len(b):
                found.append(f"{where}: {len(a)} entries in the old report, {len(b)} in the new")
            for index, (x, y) in enumerate(zip(a, b)):
                walk(x, y, f"{where}[{index}]")
        elif a != b or type(a) is not type(b):
            found.append(f"{where}: {json.dumps(a)} in the old report, {json.dumps(b)} in the new")

    walk(old, new, path)
    return found


def reports(golden):
    """The reports of a golden: the JSON array the writer writes, or one bare report."""
    return golden if isinstance(golden, list) else [golden]


def validate(change):
    """Readable errors for the entries of a change file that cannot work: a key an entry needs is missing, or the entry has the wrong shape."""
    needs = {
        "added": {"stream": ("key",), "streams": ("codec",), "report": ("key",), "finding": ("code",), "node": ("parent", "name"), "measurement": ("path", "key")},
        "removed": {"finding": ("code",), "node": ("parent", "name")},
    }
    for entry in change.get("changed", []):
        if entry.get("scope") == "stream" and "array" in entry and "name" not in entry:
            raise ChangeError(f"changed: an entry with the scope stream and an array needs name: {json.dumps(entry)}")
        if entry.get("scope") == "decode" and "fields" not in entry:
            raise ChangeError(f"changed: an entry with the scope decode needs fields: {json.dumps(entry)}")
        if entry.get("scope") == "measurement":
            for field in ("path", "fields", "to"):
                if field not in entry:
                    raise ChangeError(f"changed: an entry with the scope measurement needs {field}: {json.dumps(entry)}")
    for key, scopes in needs.items():
        for entry in change.get(key, []):
            scope = entry.get("scope", "node")
            if scope not in scopes:
                raise ChangeError(f"{key}: unknown scope {scope!r} in {json.dumps(entry)}")
            required = ("array", "name") if key == "added" and scope == "stream" and "array" in entry else scopes[scope]
            for field in required:
                if field not in entry:
                    raise ChangeError(f"{key}: an entry with the scope {scope} needs {field}: {json.dumps(entry)}")
    for entry in change.get("renamedSeries", []):
        for field in ("array", "from", "to"):
            if field not in entry:
                raise ChangeError(f"renamedSeries: an entry needs {field}: {json.dumps(entry)}")
        if entry["array"] not in ("series", "categorySeries"):
            raise ChangeError(f"renamedSeries: array must be series or categorySeries: {json.dumps(entry)}")
    for entry in change.get("rewritten", []):
        if not entry.get("fixtures") or not entry.get("reason"):
            raise ChangeError(f"rewritten: an entry needs fixtures and a reason: {json.dumps(entry)}")
    for entry in change.get("bitrate", []):
        if "goldens" not in entry or not entry.get("reason"):
            raise ChangeError(f"bitrate: an entry needs goldens and a reason: {json.dumps(entry)}")
    if "findings" in change:
        raise ChangeError('findings: no longer a key of a change file; list new findings under "added" and gone ones under "removed", each with the scope finding and a code')


def bitrate_problems(before, after, change, index):
    """A stream's average bitrate differs only where the stream has lost samples (the unit counted newly is in the samples), or where the change file says why."""
    if change.get("bitrate"):
        return []
    problems = []
    for number, (x, y) in enumerate(zip(before.get("streams", []), after.get("streams", []))):
        if x.get("averageBitrate") != y.get("averageBitrate") and not y.get("lostSamples", 0) > 0:
            problems.append(f"[{index}]/streams[{number}]/averageBitrate: {json.dumps(x.get('averageBitrate'))} in the old report, {json.dumps(y.get('averageBitrate'))} in the new, and the stream has no lost samples (the change file's \"bitrate\" entry gives the reason)")
    return problems


def check_golden(old, new, change):
    """The problems of one golden (an array of reports) against one change file."""
    olds, news = reports(old), reports(new)
    if len(olds) != len(news):
        return [f"{len(olds)} reports in the old golden, {len(news)} in the new"]
    problems = []
    for index, (before, after) in enumerate(zip(olds, news)):
        before = copy.deepcopy(before)
        counted = renamed_in(before, change.get("renamed", []))
        # A renamed node counts only if the new report has it under the new name and no longer under the old.
        for entry in change.get("renamed", []):
            if (tuple(entry["parent"]), entry["to"]) in counted:
                for parent in matching(after["root"], entry["parent"]):
                    names = [c.get("name") for c in parent.get("children", [])]
                    if entry["from"] in names:
                        problems.append(f"[{index}]: the node {entry['from']} is still there under {'/'.join(entry['parent'])}, which the change renames to {entry['to']}")
                    if entry["to"] not in names:
                        problems.append(f"[{index}]: the node {entry['to']} is missing under {'/'.join(entry['parent'])}, where the change renames {entry['from']} to it")
        # What the change lists as removed (nodes and findings only the old report has) is taken out of the old report before the two are compared,
        # and the old report's finding and stream paths follow the nodes that shifted.
        try:
            validate(change)
            tag(before["root"], [])
            for entry in change.get("removed", []):
                if entry.get("scope") == "finding":
                    # "messageContains" limits it to the findings of the code whose message has that text (one of two findings of a code that the change replaces).
                    before["findings"] = [f for f in before.get("findings", []) if f.get("code") != entry["code"] or entry.get("messageContains", "") not in f.get("message", "")]
                    continue
                for parent in matching(before["root"], entry["parent"]):
                    kept = [c for c in parent.get("children", []) if c.get("name") != entry["name"]]
                    if kept:
                        parent["children"] = kept
                    else:
                        parent.pop("children", None)
            mapping = {}
            final_paths(before["root"], [], mapping)
            for finding in before.get("findings", []):
                if "path" in finding:
                    finding["path"] = map_path(finding["path"], mapping)
            for stream in before.get("streams", []):
                if "nodes" in stream:
                    stream["nodes"] = [map_path(p, mapping) for p in stream["nodes"]]
            untag(before["root"])
        except ChangeError as error:
            return [str(error)]
        problems += bitrate_problems(before, after, change, index)

        try:
            drop_changed(before, changed_in_old(change.get("changed", []), change.get("renamed", []), counted))
            expected = transform(after, change, before)
        except ChangeError as error:
            return [str(error)]
        for stream in expected.get("streams", []):
            problem = rename_keys(stream, [e for e in change.get("renamedKeys", []) if e.get("scope") == "stream"])
            if problem:
                return [problem]
        problems += differences(before, expected, f"[{index}]")
    return problems


def measurement_targets(root, steps):
    """The objects at a path of a measurement golden: a step that names an array goes into each of its elements."""
    nodes = [root]
    for step in steps:
        found = []
        for node in nodes:
            child = node.get(step) if isinstance(node, dict) else None
            found += [c for c in child if isinstance(c, dict)] if isinstance(child, list) else [child] if isinstance(child, dict) else []
        nodes = found
    return nodes


def rename_keys(root, entries):
    """Puts the keys the entries rename back under their old names in root (the new golden): the new golden has the key under "to", the old one under "from". Returns a problem or None."""
    for entry in entries:
        for field in ("path", "from", "to"):
            if field not in entry:
                return f"renamedKeys: an entry needs {field}: {json.dumps(entry)}"
        for target in measurement_targets(root, entry["path"]):
            if entry["to"] in target and entry["from"] not in target:
                target[entry["from"]] = target.pop(entry["to"])
    return None


def check_decode_golden(old, new, change):
    """The problems of one decode golden (the verification and findings, or the streams, that a decoder fixture test writes): the keys the change renames put back
    and the fields it lets change (decodedSamples, decoding) set back to the old values; the rest must equal the old golden."""
    try:
        validate(change)
    except ChangeError as error:
        return [str(error)]
    expected = copy.deepcopy(new)
    problem = rename_keys(expected, [e for e in change.get("renamedKeys", []) if e.get("scope") == "decode"])
    if problem:
        return [problem]
    fields = {field for entry in change.get("changed", []) if entry.get("scope") == "decode" for field in entry["fields"]}
    # A decoder that starts decoding a stream it refused has the finding of its refusal gone and the findings of its decoding new: the change lists their codes as removed and added
    # ({"scope": "finding", "code": ...}), and a field it lists as changed that only the new golden has (the hash of the samples, an object such as `withheldReasons`) is the decoder's addition;
    # one that only the old golden has is a count that fell to 0, which the goldens leave out.
    old = copy.deepcopy(old)
    for entry in change.get("removed", []):
        if entry.get("scope") == "finding" and isinstance(old, dict) and "findings" in old:
            old["findings"] = [f for f in old["findings"] if f.get("code") != entry["code"]]
    for entry in change.get("added", []):
        if entry.get("scope") == "finding" and isinstance(expected, dict) and "findings" in expected:
            expected["findings"] = [f for f in expected["findings"] if f.get("code") != entry["code"]]

    def restore(before, after):
        if isinstance(before, dict) and isinstance(after, dict):
            for key in [k for k in after if k not in before and k in fields and not isinstance(after[k], list)]:
                del after[key]
            for key in [k for k in before if k not in after and k in fields and not isinstance(before[k], list)]:
                after[key] = before[key]
            for key in after:
                if key in before:
                    if key in fields and not isinstance(after[key], (dict, list)):
                        after[key] = before[key]
                    else:
                        restore(before[key], after[key])
        elif isinstance(before, list) and isinstance(after, list):
            for x, y in zip(before, after):
                restore(x, y)

    restore(old, expected)
    return differences(old, expected)


def check_measurement_golden(old, new, change):
    """The problems of one measurement golden: what the change adds (keys under "measurements") taken out of the new golden, and the fields it lets change
    set back to the old value where the new one is the stated one; the rest must equal the old."""
    try:
        validate(change)
    except ChangeError as error:
        return [str(error)]
    expected = copy.deepcopy(new)
    problem = rename_keys(expected.get("measurements"), [e for e in change.get("renamedKeys", []) if e.get("scope", "measurement") == "measurement"])
    if problem:
        return [problem]
    for entry in change.get("added", []):
        if entry.get("scope") == "measurement":
            for target in measurement_targets(expected.get("measurements"), entry["path"]):
                target.pop(entry["key"], None)
    for entry in change.get("changed", []):
        if entry.get("scope") != "measurement":
            continue
        after = measurement_targets(expected.get("measurements"), entry["path"])
        before = measurement_targets(old.get("measurements"), entry["path"])
        if len(after) != len(before):
            continue
        minimum = None
        if entry.get("below") == "minimumLength":
            silence = measurement_targets(new.get("measurements"), ["levels", "digitalSilence"])
            minimum = silence[0].get("minimumLength") if silence else None
        for target, original in zip(after, before):
            for field in entry["fields"]:
                if field in target and field in original and target[field] == entry["to"]:
                    # With "below", the old value must be under the golden's own minimum length: a real stretch may not vanish.
                    if entry.get("below") == "minimumLength" and not (isinstance(minimum, int) and original[field] < minimum):
                        continue
                    target[field] = original[field]
    return differences(old, expected)


def scoped(change, path):
    """The change as it applies to one golden: an entry of added, renamed, moved or changed that names "goldens" (files or folders, as the change
    file does) applies only to those, so a value that changes in one file is not allowed to change in the others."""
    out = dict(change)
    for key in ("added", "renamed", "renamedKeys", "renamedSeries", "moved", "changed", "removed", "bitrate"):
        if key in change:
            out[key] = [e for e in change[key] if "goldens" not in e or covers(e, path)]
    return out


def with_old_texts(old, new, change):
    """The new golden with the old text wherever the new one is the old one with the renamed words and with thousands separators added, and nothing else.
    A text that still holds an old word is a problem of its own: it stays as it is, with a mark, and so differs."""
    if isinstance(old, dict) and isinstance(new, dict):
        if "unit" in new and "unit" not in old and change.get("addedUnits", {}).get(new.get("name")) == new["unit"]:
            new = {key: value for key, value in new.items() if key != "unit"}
        return {key: with_old_texts(old[key], value, change) if key in old else value for key, value in new.items()}
    if isinstance(old, list) and isinstance(new, list) and len(old) == len(new):
        return [with_old_texts(before, after, change) for before, after in zip(old, new)]
    if not isinstance(old, str) or not isinstance(new, str):
        return new
    return with_old_text(old, new, tuple(change.get("renamedTexts", {}).items()), change.get("separators", False))


@functools.lru_cache(maxsize=None)
def renaming(renamed):
    words = "|".join(re.escape(text) for text, _ in sorted(renamed, key=lambda pair: len(pair[0]), reverse=True))
    return re.compile(rf"(?<!\w)(?:{words})(?!\w)"), dict(renamed)


# The goldens repeat the same texts many times.
@functools.lru_cache(maxsize=1 << 18)
def with_old_text(old, new, renamed, separators):
    expected = old
    if renamed:
        pattern, names = renaming(renamed)
        expected = pattern.sub(lambda match: names[match.group()], old)
    if new == expected or (separators and separators_added(expected, new)):
        return old
    return f"{new} (expected {expected})" if new == old else new


def separators_added(old, new):
    """Whether new is old with commas added to whole numbers of four digits or more, each written in groups of three."""
    parts, position = [], 0
    for match in LONG_NUMBER.finditer(old):
        plain = match.group()
        choices = [re.escape(plain)] if plain.lstrip("-").startswith("0") else [re.escape(plain), re.escape(f"{int(plain):,}")]
        parts += [re.escape(old[position:match.start()]), "(?:" + "|".join(choices) + ")"]
        position = match.end()
    return re.fullmatch("".join(parts) + re.escape(old[position:]), new, re.DOTALL) is not None


def mask_offsets(value, key=None):
    """The value with the offsets in every message replaced, for a golden of a rewritten fixture."""
    if isinstance(value, dict):
        return {k: mask_offsets(v, k) for k, v in value.items()}
    if isinstance(value, list):
        return [mask_offsets(v, key) for v in value]
    return re.sub(r"0x[0-9A-Fa-f]+", "0x?", value) if key == "message" and isinstance(value, str) else value


def covers(change, path):
    return any(path == g or (g.endswith("/") and path.startswith(g)) for g in change.get("goldens", []))


def git(repo, *args, check=True):
    result = subprocess.run(["git", *args], cwd=repo, capture_output=True, text=True)
    if check and result.returncode != 0:
        raise SystemExit(f"git {' '.join(args)} failed: {result.stderr.strip()}")
    return result.stdout


def run(repo, base, head, change_files):
    merge_base = git(repo, "merge-base", base, head).strip()
    # A file moved without a change of a byte (-M100%) is neither deleted nor added: a golden keeps its content, and a change file of an earlier pull request is not asked for again.
    status = [line for line in git(repo, "diff", "--name-status", "-M100%", merge_base, head).splitlines() if not line.startswith("R")]
    changes = {}
    if change_files:
        for name in change_files:
            changes[name] = json.loads(pathlib.Path(repo, name).read_text(encoding="utf-8"))
    else:
        for line in status:
            code, _, path = line.partition("\t")
            if code[0] in "AM" and any(fnmatch.fnmatch(path, pattern) for pattern in CHANGE_FILES):
                changes[path] = json.loads(git(repo, "show", f"{head}:{path}"))
    if not changes:
        unstated = [line.partition("\t")[2] for line in status if line[0] in "MD" and line.partition("\t")[2].endswith(GOLDENS)]
        if len(unstated) > UNSTATED_LIMIT:
            print(f"{len(unstated)} goldens are changed and no change file is added or changed (at most {UNSTATED_LIMIT} may change without one): "
                  "state the change in tests/fixtures/<folder>/golden-changes.json (docs/development.md, \"Golden-change files\").")
            return 1
        print(f"No change file added or changed, and {len(unstated)} golden(s) changed (at most {UNSTATED_LIMIT} may change without one): reviewed as before.")
        return 0

    problems = []
    checked = 0
    not_compared = 0
    modified = {line.partition("\t")[2] for line in status if line[0] == "M"}
    rewritten = set()
    for name, change in changes.items():
        if any(not entry.get("reason") for entry in change.get("rewritten", [])):
            problems.append(f"{name}: rewritten: an entry needs a reason")
        for fixture in [fixture for entry in change.get("rewritten", []) for fixture in entry.get("fixtures", [])]:
            if fixture in modified:
                rewritten.add(fixture.rpartition(".")[0])
            else:
                problems.append(f"{name}: lists {fixture} as rewritten, which is not changed")
    for line in status:
        code, _, path = line.partition("\t")
        if not path.endswith(GOLDENS):
            continue
        if code[0] == "A":
            continue
        if code[0] == "D":
            problems.append(f"{path}: the golden is deleted")
            continue
        owners = [name for name, change in changes.items() if covers(change, path)]
        is_rewritten = path.rsplit(".", 2)[0] in rewritten
        if is_rewritten and path.endswith(".report.json"):
            not_compared += 1
            continue
        if not owners and not is_rewritten:
            problems.append(f"{path}: changed, and no change file covers it")
            continue
        old = json.loads(git(repo, "show", f"{merge_base}:{path}"))
        new = json.loads(git(repo, "show", f"{head}:{path}"))
        if is_rewritten:
            old, new = mask_offsets(old), mask_offsets(new)
        check = check_measurement_golden if path.endswith(".measure.json") else check_decode_golden if path.endswith(".decode.json") else check_golden
        found = [check(old, with_old_texts(old, new, changes[owner]), scoped(changes[owner], path)) for owner in owners] or [differences(old, new)]
        if all(found):
            problems += [f"{path}: {d}" for d in found[0]]
        checked += 1
    for name, change in changes.items():
        if not any(covers(change, line.partition("\t")[2]) for line in status if line.partition("\t")[2].endswith(GOLDENS)):
            problems.append(f"{name}: covers no changed golden")
    for problem in problems:
        print(problem)
    skipped = f"; {not_compared} report golden(s) of rewritten fixtures not compared" if not_compared else ""
    print(f"{checked} golden(s) checked against {len(changes)} change file(s){skipped}; {len(problems)} problem(s).")
    return 1 if problems else 0


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--repo", default=".")
    parser.add_argument("--base", default="origin/main")
    parser.add_argument("--head", default="HEAD")
    parser.add_argument("change_files", nargs="*")
    args = parser.parse_args(argv)
    return run(args.repo, args.base, args.head, args.change_files)


if __name__ == "__main__":
    sys.exit(main())
