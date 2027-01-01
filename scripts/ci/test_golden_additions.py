#!/usr/bin/env python3
"""Tests of golden_additions.py: python3 scripts/ci/test_golden_additions.py"""

import contextlib
import io
import json
import pathlib
import subprocess
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import golden_additions  # noqa: E402


def node(name, children=None, **fields):
    result = {"name": name, **fields}
    if children:
        result["children"] = children
    return result


def report(statistics, findings=None, streams=None):
    return {
        "schemaVersion": 1,
        "root": node("File", [node("Header"), node("MPEG Audio", [node("Frame"), node("Statistics", statistics)])]),
        "streams": streams if streams is not None else [{"nodes": [[1]], "codec": "MPEG-1 Layer III", "series": [{"name": "Bitrate"}]}],
        "findings": findings if findings is not None else [],
    }


OLD_STATS = [node("Frames", value=10), node("Bandwidth", value=16000), node("Stereo Coding", value=3), node("Long Blocks", value=7)]


ROOT = pathlib.Path(__file__).resolve().parents[2]
REAL = ROOT / "tests" / "fixtures" / "mpeg-audio" / "layer3" / "channel-mode-change.report.json"


class CheckTests(unittest.TestCase):
    def check(self, old, new, change):
        # A golden is a JSON array of one report, as the writer writes it.
        return golden_additions.check_golden([old], [new], change)

    def test_an_unchanged_golden_passes(self):
        self.assertEqual(self.check(report(OLD_STATS), report(OLD_STATS), {}), [])

    def test_a_change_nobody_listed_fails(self):
        new = report([node("Frames", value=11), *OLD_STATS[1:]])
        problems = self.check(report(OLD_STATS), new, {})
        self.assertEqual(len(problems), 1)
        self.assertIn("10 in the old report, 11 in the new", problems[0])

    def test_added_keys_array_elements_and_nodes_are_taken_back(self):
        new = report([node("Frames", value=10), node("Coded Bandwidth", value=1), *OLD_STATS[1:]])
        new["streams"][0]["categorySeries"] = [{"name": "Block Usage"}]
        new["streams"][0]["series"].append({"name": "Coded Bandwidth"})
        change = {"added": [
            {"scope": "stream", "key": "categorySeries"},
            {"scope": "stream", "array": "series", "name": "Coded Bandwidth"},
            {"scope": "node", "parent": ["MPEG Audio", "Statistics"], "name": "Coded Bandwidth"},
        ]}
        self.assertEqual(self.check(report(OLD_STATS), new, change), [])
        self.assertTrue(self.check(report(OLD_STATS), new, {"added": change["added"][:1]}))

    def test_an_added_series_can_name_the_streams_it_applies_to(self):
        # A file of two streams, the first of which gains the series and the second had it before.
        old = report(OLD_STATS, streams=[
            {"nodes": [[1]], "codec": "MPEG-1 Layer III", "series": [{"name": "Bitrate"}]},
            {"nodes": [[1]], "codec": "MPEG-1 Layer II", "series": [{"name": "Bitrate"}, {"name": "Coded Bandwidth"}]},
        ])
        new = report(OLD_STATS, streams=[
            {"nodes": [[1]], "codec": "MPEG-1 Layer III", "series": [{"name": "Bitrate"}, {"name": "Coded Bandwidth"}]},
            {"nodes": [[1]], "codec": "MPEG-1 Layer II", "series": [{"name": "Bitrate"}, {"name": "Coded Bandwidth"}]},
        ])
        everywhere = {"added": [{"scope": "stream", "array": "series", "name": "Coded Bandwidth"}]}
        first = {"added": [{"scope": "stream", "array": "series", "name": "Coded Bandwidth", "streams": [0]}]}
        self.assertTrue(self.check(old, new, everywhere))
        self.assertEqual(self.check(old, new, first), [])

    def test_a_renamed_series_is_given_its_old_name_back_where_the_old_stream_has_it(self):
        old = report(OLD_STATS)
        old["streams"][0]["categorySeries"] = [{"name": "Window Sequences"}, {"name": "Block Sizes", "groupOf": "Window Sequences"}]
        new = report(OLD_STATS)
        new["streams"][0]["categorySeries"] = [{"name": "Block Usage"}, {"name": "Block Sizes", "groupOf": "Block Usage"}]
        change = {"renamedSeries": [{"array": "categorySeries", "from": "Window Sequences", "to": "Block Usage"}]}
        self.assertEqual(self.check(old, new, change), [])
        self.assertTrue(self.check(old, new, {}))
        # A stream whose old report lacks the series under the old name keeps the new name: that is an addition.
        none = report(OLD_STATS)
        self.assertTrue(self.check(none, new, change))

    def test_a_renamed_numeric_series_is_given_its_old_name_back(self):
        old = report(OLD_STATS, streams=[{"nodes": [[1]], "codec": "WMA", "series": [{"name": "Bit Reservoir"}]}])
        new = report(OLD_STATS, streams=[{"nodes": [[1]], "codec": "WMA", "series": [{"name": "Reservoir Fill", "concept": "bitDistribution"}]}])
        change = {"renamedSeries": [{"array": "series", "from": "Bit Reservoir", "to": "Reservoir Fill"}],
                  "added": [{"scope": "stream", "array": "series", "name": "Reservoir Fill", "key": "concept"}]}
        self.assertEqual(self.check(old, new, change), [])
        self.assertTrue(self.check(old, new, {"renamedSeries": change["renamedSeries"]}))

    def test_nodes_and_findings_listed_as_removed_or_added_are_taken_out_before_the_reports_are_compared(self):
        old = report([*OLD_STATS, node("Invalid Frames", value=1)], findings=[{"code": "a", "message": "m"}, {"code": "gone", "message": "g"}])
        new = report(OLD_STATS, findings=[{"code": "a", "message": "m"}, {"code": "new", "message": "n"}])
        change = {"removed": [{"parent": ["MPEG Audio", "Statistics"], "name": "Invalid Frames"}, {"scope": "finding", "code": "gone"}],
                  "added": [{"scope": "finding", "code": "new"}]}
        self.assertTrue(self.check(old, new, {}))
        self.assertEqual(self.check(old, new, change), [])
        self.assertTrue(self.check(old, new, {"removed": change["removed"]}))
        self.assertTrue(self.check(old, new, {"added": change["added"]}))
        self.assertTrue(self.check(old, new, {"removed": change["removed"][:1], "added": change["added"]}))

    def test_a_removed_node_shifts_the_paths_of_the_old_reports_findings_and_streams(self):
        old = report([node("Frames", value=10), node("Gone"), *OLD_STATS[1:]], findings=[{"code": "x", "path": [1, 1, 4]}],
                     streams=[{"nodes": [[1, 1, 3]], "codec": "MPEG-1 Layer III", "series": []}])
        new = report(OLD_STATS, findings=[{"code": "x", "path": [1, 1, 3]}], streams=[{"nodes": [[1, 1, 2]], "codec": "MPEG-1 Layer III", "series": []}])
        change = {"removed": [{"parent": ["MPEG Audio", "Statistics"], "name": "Gone"}]}
        self.assertEqual(self.check(old, new, change), [])
        wrong = report(OLD_STATS, findings=[{"code": "x", "path": [1, 1, 4]}], streams=[{"nodes": [[1, 1, 2]], "codec": "MPEG-1 Layer III", "series": []}])
        self.assertTrue(self.check(old, wrong, change))

    def test_an_entry_that_cannot_work_is_a_readable_error(self):
        same = report(OLD_STATS)
        for change, words in (
            ({"removed": [{"name": "Gone"}]}, "needs parent"),
            ({"removed": [{"scope": "finding"}]}, "needs code"),
            ({"removed": [{"scope": "stream", "code": "x"}]}, "unknown scope"),
            ({"added": [{"scope": "finding"}]}, "needs code"),
            ({"added": [{"scope": "node", "name": "A"}]}, "needs parent"),
            ({"added": [{"scope": "stream", "array": "series"}]}, "needs name"),
            ({"added": [{"scope": "report"}]}, "needs key"),
            ({"bitrate": [{"goldens": ["a"]}]}, "needs goldens and a reason"),
            ({"findings": [{"gone": ["a"]}]}, "no longer a key"),
        ):
            problems = self.check(same, same, change)
            self.assertEqual(1, len(problems), change)
            self.assertIn(words, problems[0])

    def test_a_changed_field_of_a_named_series_is_ignored_in_that_series_only(self):
        def with_series(quantity, other):
            return report(OLD_STATS, streams=[{"nodes": [[1]], "codec": "Opus", "series": [
                {"name": "Intensity Stereo Bound", "unit": "Hz", "quantity": quantity},
                {"name": "Coded Bandwidth", "unit": "Hz", "quantity": other}]}])
        old = with_series("Coded Bandwidth", "Coded Bandwidth")
        change = {"changed": [{"scope": "stream", "array": "series", "name": "Intensity Stereo Bound", "fields": ["quantity"]}]}
        self.assertEqual(self.check(old, with_series("Intensity Stereo Bound", "Coded Bandwidth"), change), [])
        self.assertTrue(self.check(old, with_series("Intensity Stereo Bound", "Bandwidth"), change))

    def test_an_average_bitrate_that_differs_needs_lost_samples_or_a_reason(self):
        old = report(OLD_STATS, streams=[{"nodes": [[1]], "codec": "MPEG-1 Layer III", "series": [], "averageBitrate": 128.0}])
        new = report(OLD_STATS, streams=[{"nodes": [[1]], "codec": "MPEG-1 Layer III", "series": [], "averageBitrate": 127.0}])
        stream = {"scope": "stream", "fields": ["averageBitrate"]}
        problems = self.check(old, new, {"changed": [stream]})
        self.assertEqual(1, len(problems))
        self.assertIn("no lost samples", problems[0])
        new["streams"][0]["lostSamples"] = 1152
        self.assertEqual(self.check(old, new, {"changed": [stream, {"scope": "stream", "fields": ["lostSamples"]}]}), [])
        new["streams"][0].pop("lostSamples")
        self.assertEqual(self.check(old, new, {"changed": [stream], "bitrate": [{"goldens": ["x"], "reason": "the cut unit's bytes are in the tally"}]}), [])

    def test_a_key_of_the_report_and_an_element_key_of_a_series_are_taken_back(self):
        old = report(OLD_STATS)
        new = report(OLD_STATS)
        new["someKey"] = 1
        new["streams"][0]["series"][0]["concept"] = "x"
        change = {"added": [{"scope": "report", "key": "someKey"}, {"scope": "stream", "array": "series", "name": "Bitrate", "key": "concept"}]}
        self.assertEqual(self.check(old, new, change), [])
        self.assertTrue(self.check(old, new, {"added": change["added"][:1]}))

    def test_an_added_node_comes_out_only_of_the_parents_that_lack_it_in_the_old_report(self):
        def two_streams(second_has_statistics):
            streams = [node("Stream", [node("Statistics", value=1)]), node("Stream", [node("Statistics", value=2)] if second_has_statistics else [])]
            return {"schemaVersion": 1, "root": node("File", streams), "streams": [], "findings": []}
        change = {"added": [{"scope": "node", "parent": ["Stream"], "name": "Statistics"}]}
        self.assertEqual(golden_additions.check_golden([two_streams(False)], [two_streams(True)], change), [])
        self.assertTrue(golden_additions.check_golden([two_streams(True)], [two_streams(True)], {}) == [])

    def test_a_series_array_that_is_empty_in_both_reports_stays(self):
        old = report(OLD_STATS, streams=[{"nodes": [[1]], "codec": "PCM", "series": []}])
        change = {"added": [{"scope": "stream", "array": "series", "name": "Coded Bandwidth"}]}
        self.assertEqual(self.check(old, report(OLD_STATS, streams=[{"nodes": [[1]], "codec": "PCM", "series": []}]), change), [])

    def test_an_added_node_shifts_the_paths_of_findings_and_streams(self):
        old = report(OLD_STATS, findings=[{"code": "x", "path": [1, 1, 3]}])
        new = report([node("Frames", value=10), node("Added"), *OLD_STATS[1:]], findings=[{"code": "x", "path": [1, 1, 4]}])
        change = {"added": [{"scope": "node", "parent": ["MPEG Audio", "Statistics"], "name": "Added"}]}
        self.assertEqual(self.check(old, new, change), [])
        wrong = report([node("Frames", value=10), node("Added"), *OLD_STATS[1:]], findings=[{"code": "x", "path": [1, 1, 3]}])
        self.assertTrue(self.check(old, wrong, change))

        # An node inserted in front of a stream's node moves the stream's path.
        old = report(OLD_STATS)
        new = report(OLD_STATS, streams=[{"nodes": [[2]], "codec": "MPEG-1 Layer III", "series": [{"name": "Bitrate"}]}])
        new["root"]["children"].insert(0, node("Extra"))
        self.assertEqual(self.check(old, new, {"added": [{"scope": "node", "parent": [], "name": "Extra"}]}), [])

    def test_a_finding_inside_an_added_node_fails(self):
        new = report([*OLD_STATS, node("Added", [node("Child")])], findings=[{"code": "x", "path": [1, 1, 4, 0]}])
        change = {"added": [{"scope": "node", "parent": ["MPEG Audio", "Statistics"], "name": "Added"}]}
        self.assertTrue(self.check(report(OLD_STATS), new, change))

    def test_streams_of_a_codec_that_the_new_report_gains_are_taken_back_only_where_the_change_adds_their_nodes(self):
        old = report(OLD_STATS)
        new = report(OLD_STATS, streams=[{"nodes": [[2]], "codec": "PCM"}, {"nodes": [[1]], "codec": "MPEG-1 Layer III", "series": [{"name": "Bitrate"}]}])
        new["root"]["children"].append(node("PCM Stream"))
        change = {"added": [{"scope": "streams", "codec": "PCM"}]}
        # The node of the stream is not one the change lists as added: the stream stays, and fails.
        self.assertNotEqual(self.check(old, new, change), [])
        change["added"].append({"scope": "node", "parent": [], "name": "PCM Stream"})
        self.assertEqual(self.check(old, new, change), [])
        # A stream of the codec that the old report has stays.
        both = report(OLD_STATS, streams=[{"nodes": [[1]], "codec": "PCM"}])
        self.assertEqual(self.check(both, both, change), [])

    def test_a_removed_finding_can_be_limited_to_the_messages_that_have_a_text(self):
        old = report(OLD_STATS, findings=[{"code": "asf.codec-not-analyzed", "message": "PCM is not routed"}, {"code": "asf.codec-not-analyzed", "message": "Stream 2 is encrypted"}])
        new = report(OLD_STATS, findings=[{"code": "asf.codec-not-analyzed", "message": "Stream 2 is encrypted"}])
        self.assertNotEqual(self.check(old, new, {"removed": [{"scope": "finding", "code": "asf.codec-not-analyzed"}]}), [])
        self.assertEqual(self.check(old, new, {"removed": [{"scope": "finding", "code": "asf.codec-not-analyzed", "messageContains": "PCM"}]}), [])

    def test_a_rename_is_reversed(self):
        new = report([OLD_STATS[0], node("Coded Bandwidth", value=16000), *OLD_STATS[2:]])
        change = {"renamed": [{"parent": ["MPEG Audio", "Statistics"], "from": "Bandwidth", "to": "Coded Bandwidth"}]}
        self.assertEqual(self.check(report(OLD_STATS), new, change), [])
        self.assertTrue(self.check(report(OLD_STATS), new, {}))

    def test_a_rename_counts_only_where_the_old_report_has_the_old_name_and_the_node_is_an_addition_elsewhere(self):
        change = {"renamed": [{"parent": ["MPEG Audio", "Statistics"], "from": "Bandwidth", "to": "Coded Bandwidth"}],
                  "added": [{"scope": "node", "parent": ["MPEG Audio", "Statistics"], "name": "Coded Bandwidth"},
                            {"scope": "node", "parent": ["MPEG Audio", "Statistics", "Coded Bandwidth"], "name": "Lowest"}]}

        # Where the old report has Bandwidth, the new node is that one renamed and its new child is an addition.
        renamed = report([OLD_STATS[0], node("Coded Bandwidth", [node("Lowest", value=1)], value=16000), *OLD_STATS[2:]])
        self.assertEqual(self.check(report(OLD_STATS), renamed, change), [])

        # Where it has none, the same node is an addition, with its child.
        without = [OLD_STATS[0], *OLD_STATS[2:]]
        added = report([OLD_STATS[0], node("Coded Bandwidth", [node("Lowest", value=1)], value=16000), *OLD_STATS[2:]])
        self.assertEqual(self.check(report(without), added, change), [])

        # Neither is covered by the rename alone, and a node that is not listed as added is not taken for one.
        self.assertTrue(self.check(report(without), added, {"renamed": change["renamed"]}))
        self.assertTrue(self.check(report(OLD_STATS), renamed, {"renamed": change["renamed"]}))
        self.assertTrue(self.check(report(OLD_STATS), renamed, {"added": change["added"][:1]}))

    def test_a_renamed_node_with_a_changed_value_is_listed_once_under_its_new_name(self):
        change = {"renamed": [{"parent": ["MPEG Audio", "Statistics"], "from": "Bandwidth", "to": "Coded Bandwidth"}],
                  "changed": [{"path": ["MPEG Audio", "Statistics", "Coded Bandwidth"], "fields": ["value"]}]}
        new = report([OLD_STATS[0], node("Coded Bandwidth", value="none"), *OLD_STATS[2:]])
        self.assertEqual(self.check(report(OLD_STATS), new, change), [])

    def test_a_stream_field_that_the_change_lists_may_differ_and_no_other(self):
        old = report(OLD_STATS, streams=[{"nodes": [[1]], "samples": 10, "duration": 1.0, "codec": "WMA"}])
        new = report(OLD_STATS, streams=[{"nodes": [[1]], "samples": 12, "duration": 1.2, "codec": "WMA"}])
        change = {"changed": [{"scope": "stream", "fields": ["samples", "duration"]}]}
        self.assertEqual(self.check(old, new, change), [])
        other = report(OLD_STATS, streams=[{"nodes": [[1]], "samples": 12, "duration": 1.2, "codec": "WMB"}])
        self.assertTrue(self.check(old, other, change))
        self.assertTrue(self.check(old, new, {"changed": [{"scope": "stream", "fields": ["samples"]}]}))

    def test_a_decode_entry_beside_report_entries_neither_fails_nor_hides_a_change(self):
        old = report(OLD_STATS, streams=[{"nodes": [[1]], "samples": 10, "duration": 1.0, "codec": "WMA"}])
        new = report(OLD_STATS, streams=[{"nodes": [[1]], "samples": 12, "duration": 1.2, "codec": "WMA"}])
        decode = {"scope": "decode", "fields": ["decodedSamples"], "reason": "a decode golden"}
        change = {"changed": [decode, {"scope": "stream", "fields": ["samples", "duration"]}]}
        self.assertEqual(self.check(old, new, change), [])
        self.assertTrue(self.check(old, new, {"changed": [decode]}))

    def test_a_finding_field_that_the_change_lists_may_differ_for_that_code_only(self):
        old = report(OLD_STATS, findings=[{"code": "a.b", "message": "one", "severity": "warning"}, {"code": "c.d", "message": "same", "severity": "warning"}])
        new = report(OLD_STATS, findings=[{"code": "a.b", "message": "two", "severity": "warning"}, {"code": "c.d", "message": "same", "severity": "warning"}])
        change = {"changed": [{"scope": "finding", "code": "a.b", "fields": ["message"]}]}
        self.assertEqual(self.check(old, new, change), [])
        self.assertTrue(self.check(old, new, {"changed": [{"scope": "finding", "code": "c.d", "fields": ["message"]}]}))
        self.assertTrue(self.check(old, new, {"changed": [{"scope": "finding", "code": "a.b", "fields": ["severity"]}]}))

    def test_a_finding_entry_without_a_code_is_a_readable_error(self):
        old = report(OLD_STATS, findings=[{"code": "a.b", "message": "one"}])
        new = report(OLD_STATS, findings=[{"code": "a.b", "message": "two"}])
        problems = self.check(old, new, {"changed": [{"scope": "finding", "fields": ["message"]}]})
        self.assertEqual(len(problems), 1)
        self.assertIn("needs a code", problems[0])

    def test_a_rename_that_did_not_happen_fails_whatever_the_value(self):
        change = {"renamed": [{"parent": ["MPEG Audio", "Statistics"], "from": "Bandwidth", "to": "Coded Bandwidth"}],
                  "added": [{"scope": "node", "parent": ["MPEG Audio", "Statistics"], "name": "Coded Bandwidth"}],
                  "changed": [{"path": ["MPEG Audio", "Statistics", "Coded Bandwidth"], "fields": ["value"]}]}
        # The node kept its name and changed its value.
        stale = report([OLD_STATS[0], node("Bandwidth", value=99999), *OLD_STATS[2:]])
        self.assertTrue(self.check(report(OLD_STATS), stale, change))
        # The old node is kept beside the new one.
        both = report([OLD_STATS[0], node("Bandwidth", value=16000), node("Coded Bandwidth"), *OLD_STATS[2:]])
        self.assertTrue(self.check(report(OLD_STATS), both, change))

    def test_an_added_node_takes_out_only_the_children_the_change_lists(self):
        change = {"added": [{"scope": "node", "parent": ["MPEG Audio", "Statistics"], "name": "Block Sizes"},
                            {"scope": "node", "parent": ["MPEG Audio", "Statistics", "Block Sizes"], "name": "Short"}]}
        listed = report([*OLD_STATS, node("Block Sizes", [node("Short", value=1)])])
        self.assertEqual(self.check(report(OLD_STATS), listed, change), [])
        unlisted = report([*OLD_STATS, node("Block Sizes", [node("Short", value=1), node("Bogus", value=2)])])
        self.assertTrue(self.check(report(OLD_STATS), unlisted, change))

    def test_nodes_of_a_kind_the_parent_has_are_taken_back_from_the_end_when_the_entry_says_how_many(self):
        old = report([node("Frames", value=10)])
        new = report([node("Frames", value=10)])
        old["root"]["children"][1]["children"] = [node("Frame"), node("Frame"), node("Statistics", [node("Frames", value=10)])]
        new["root"]["children"][1]["children"] = [node("Frame"), node("Frame"), node("Frame"), node("Statistics", [node("Frames", value=10)])]
        change = {"added": [{"scope": "node", "parent": ["MPEG Audio"], "name": "Frame", "last": 1}]}
        self.assertEqual([], self.check(old, new, change))
        self.assertNotEqual([], self.check(old, new, {"added": [{"scope": "node", "parent": ["MPEG Audio"], "name": "Frame", "last": 0}]}))

        # Only the surplus over the old report goes: an unchanged golden of the same folder is left alone.
        self.assertEqual([], self.check(old, old, change))

    def test_an_added_node_that_the_old_report_has_is_not_an_addition(self):
        change = {"added": [{"scope": "node", "parent": ["MPEG Audio", "Statistics"], "name": "Stereo Coding"}],
                  "changed": [{"path": ["MPEG Audio", "Statistics", "Stereo Coding"], "fields": ["value"]}]}
        new = report([OLD_STATS[0], OLD_STATS[1], node("Stereo Coding", value=4), OLD_STATS[3]])
        self.assertEqual(self.check(report(OLD_STATS), new, change), [])
        other = report([OLD_STATS[0], OLD_STATS[1], node("Stereo Coding", value=4), node("Long Blocks", value=8)])
        self.assertTrue(self.check(report(OLD_STATS), other, change))

    def test_a_move_is_reversed_with_the_path_shift(self):
        old = report(OLD_STATS, findings=[{"code": "x", "path": [1, 1, 3]}])
        new = report([*OLD_STATS[:3], node("Block Sizes", [node("Long Blocks", value=7)])], findings=[{"code": "x", "path": [1, 1, 3, 0]}])
        change = {"moved": [{"name": "Long Blocks", "from": ["MPEG Audio", "Statistics"], "fromPosition": 3,
                             "to": ["MPEG Audio", "Statistics", "Block Sizes"], "position": 0}],
                  "added": [{"scope": "node", "parent": ["MPEG Audio", "Statistics"], "name": "Block Sizes"}]}
        # The moved node goes back before its new parent is taken away as added.
        self.assertEqual(self.check(old, new, change), [])

    def test_a_listed_field_may_differ_and_no_other(self):
        new = report([node("Frames", value=10), node("Bandwidth", value=17000), *OLD_STATS[2:]])
        change = {"changed": [{"path": ["MPEG Audio", "Statistics", "Bandwidth"], "fields": ["value"]}]}
        self.assertEqual(self.check(report(OLD_STATS), new, change), [])
        other = report([node("Frames", value=11), node("Bandwidth", value=17000), *OLD_STATS[2:]])
        self.assertTrue(self.check(report(OLD_STATS), other, change))

    def test_the_vorbis_case_an_added_parent_takes_two_moved_nodes_from_their_old_positions(self):
        old_stats = [node("Frames"), node("Modes"), node("Long Blocks", value=3), node("Short Blocks", value=4), node("Samples")]
        new_stats = [node("Frames"), node("Block Sizes", [node("Long Blocks", value=3), node("Short Blocks", value=4)]), node("Modes"), node("Samples")]
        old = report(old_stats, findings=[{"code": "x", "path": [1, 1, 3]}])
        new = report(new_stats, findings=[{"code": "x", "path": [1, 1, 1, 1]}])
        change = {
            "added": [{"scope": "node", "parent": ["MPEG Audio", "Statistics"], "name": "Block Sizes"}],
            "moved": [
                {"name": "Long Blocks", "from": ["MPEG Audio", "Statistics"], "fromPosition": 2, "to": ["MPEG Audio", "Statistics", "Block Sizes"], "position": 0},
                {"name": "Short Blocks", "from": ["MPEG Audio", "Statistics"], "fromPosition": 3, "to": ["MPEG Audio", "Statistics", "Block Sizes"], "position": 1},
            ],
        }
        self.assertEqual(self.check(old, new, change), [])
        late = dict(change, moved=[dict(m, fromPosition=m["fromPosition"] + 1) for m in change["moved"]])
        self.assertTrue(self.check(old, new, late))

    def test_a_key_added_to_existing_series_is_taken_back(self):
        new = report(OLD_STATS)
        new["streams"][0]["series"][0]["concept"] = "bitDistribution"
        change = {"added": [{"scope": "stream", "array": "series", "name": "Bitrate", "key": "concept"}]}
        self.assertEqual(self.check(report(OLD_STATS), new, change), [])
        self.assertTrue(self.check(report(OLD_STATS), new, {}))

    def test_goldens_of_different_lengths_fail(self):
        self.assertEqual(len(golden_additions.check_golden([report(OLD_STATS)], [report(OLD_STATS), report(OLD_STATS)], {})), 1)

    def test_a_real_golden_with_a_node_a_key_and_a_shifted_finding(self):
        old = json.loads(REAL.read_text())
        self.assertIsInstance(old, list)
        # The committed golden has the category series its format produces since the MPEG step; the test adds one of its own, so
        # it starts from the report without.
        old[0]["streams"][0].pop("categorySeries", None)
        new = json.loads(json.dumps(old))
        new[0]["root"]["children"][0]["children"].insert(0, node("Added", value=1))
        shifted = 0
        for finding in new[0]["findings"]:
            if finding.get("path", [None, None])[:1] == [0] and len(finding["path"]) > 1:
                finding["path"][1] += 1
                shifted += 1
        self.assertTrue(shifted)
        new[0]["streams"][0]["categorySeries"] = [{"name": "Block Usage"}]
        new[0]["streams"][0]["nodes"] = [[0]]
        change = {"added": [{"scope": "stream", "key": "categorySeries"},
                            {"scope": "node", "parent": [old[0]["root"]["children"][0]["name"]], "name": "Added"}]}
        self.assertEqual(golden_additions.check_golden(old, new, change), [])
        self.assertTrue(golden_additions.check_golden(old, new, {"added": change["added"][:1]}))
        new[0]["findings"][0]["path"][1] -= 1
        self.assertTrue(golden_additions.check_golden(old, new, change))

    def test_covers_matches_files_and_folders(self):
        change = {"goldens": ["tests/fixtures/mpeg-audio/", "tests/fixtures/mp4/a.report.json"]}
        self.assertTrue(golden_additions.covers(change, "tests/fixtures/mpeg-audio/x.report.json"))
        self.assertTrue(golden_additions.covers(change, "tests/fixtures/mp4/a.report.json"))
        self.assertFalse(golden_additions.covers(change, "tests/fixtures/mp4/b.report.json"))
        self.assertFalse(golden_additions.covers(change, "tests/fixtures/mpeg2/x.report.json"))


class RepositoryTests(unittest.TestCase):
    """The whole script on a small repository: a base commit, then a pull request branch."""

    def git(self, *args):
        subprocess.run(["git", "-c", "user.name=t", "-c", "user.email=t@t", *args], cwd=self.dir, check=True, capture_output=True)

    def write(self, path, data):
        target = pathlib.Path(self.dir, path)
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(json.dumps(data, indent=2) + "\n")

    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory()
        self.dir = self._tmp.name
        self.git("init", "-q", "-b", "main")
        self.write("tests/fixtures/mpeg-audio/a.report.json", [report(OLD_STATS)])
        self.write("tests/fixtures/mpeg-audio/b.report.json", [report(OLD_STATS)])
        self.git("add", "-A")
        self.git("commit", "-qm", "base")
        self.git("checkout", "-qb", "pr")

    def tearDown(self):
        self._tmp.cleanup()

    def commit(self):
        self.git("add", "-A")
        self.git("commit", "-qm", "pr")

    def run_check(self, *files):
        return golden_additions.run(self.dir, "main", "HEAD", list(files))

    def measurement(self, levels):
        return {"measurements": {"status": "complete", "levels": levels}, "findings": []}

    def test_only_the_report_golden_of_a_rewritten_fixture_is_not_compared(self):
        def decode(md5, message):
            return {"verification": {"decodedPcmMd5": md5}, "findings": [{"message": message}]}
        self.write("tests/fixtures/mpeg-audio/a.mp3", ["before"])
        self.write("tests/fixtures/mpeg-audio/a.report.json", [report([])])
        self.write("tests/fixtures/mpeg-audio/b.report.json", [report([])])
        self.write("tests/fixtures/mpeg-audio/a.decode.json", decode("01", "A box at 0x10."))
        self.git("add", "-A")
        self.git("commit", "-qm", "fixture")
        self.git("branch", "-f", "main")
        self.write("tests/fixtures/mpeg-audio/a.mp3", ["after"])
        self.write("tests/fixtures/mpeg-audio/a.report.json", [report([{"name": "New"}])])
        self.write("tests/fixtures/mpeg-audio/a.decode.json", decode("01", "A box at 0x20."))
        entry = {"goldens": ["tests/fixtures/mpeg-audio/"], "rewritten": [{"fixtures": ["tests/fixtures/mpeg-audio/a.mp3"], "reason": "a box more"}]}
        self.write("tests/fixtures/mpeg-audio/golden-changes.json", entry)
        self.commit()
        self.assertEqual(0, self.run_check())

        # A changed hash of the same fixture fails, and so does another fixture's report.
        self.write("tests/fixtures/mpeg-audio/a.decode.json", decode("02", "A box at 0x20."))
        self.commit()
        self.assertEqual(1, self.run_check())
        self.write("tests/fixtures/mpeg-audio/a.decode.json", decode("01", "A box at 0x20."))
        self.write("tests/fixtures/mpeg-audio/b.report.json", [report([{"name": "New"}])])
        self.commit()
        self.assertEqual(1, self.run_check())

    def test_a_rewritten_entry_needs_a_reason_and_a_listed_fixture_must_change(self):
        self.write("tests/fixtures/mpeg-audio/a.mp3", ["before"])
        self.git("add", "-A")
        self.git("commit", "-qm", "fixture")
        self.git("branch", "-f", "main")
        self.write("tests/fixtures/mpeg-audio/a.mp3", ["after"])
        self.write("tests/fixtures/mpeg-audio/a.report.json", [report([])])
        entry = {"goldens": ["tests/fixtures/mpeg-audio/"], "rewritten": [{"fixtures": ["tests/fixtures/mpeg-audio/a.mp3"]}]}
        self.write("tests/fixtures/mpeg-audio/golden-changes.json", entry)
        self.commit()
        self.assertEqual(1, self.run_check())
        entry["rewritten"][0]["reason"] = "a box more"
        self.write("tests/fixtures/mpeg-audio/golden-changes.json", entry)
        self.commit()
        self.assertEqual(0, self.run_check())

        entry["rewritten"][0]["fixtures"].append("tests/fixtures/mpeg-audio/b.mp3")
        self.write("tests/fixtures/mpeg-audio/golden-changes.json", entry)
        self.commit()
        self.assertEqual(1, self.run_check())

    def test_a_measurement_golden_may_gain_only_the_keys_its_change_file_lists(self):
        self.write("tests/fixtures/measurement/m.measure.json", self.measurement({"bitDepth": {"lowBitsUnused": 0}}))
        self.git("add", "-A")
        self.git("commit", "-qm", "measurement base")
        self.git("checkout", "-q", "main")
        self.git("merge", "-q", "--ff-only", "pr")
        self.git("checkout", "-qb", "pr2")
        self.write("tests/fixtures/measurement/m.measure.json", self.measurement({"bitDepth": {"lowBitsUnused": 0}, "lowBitsPerSpan": {"spans": 3}}))
        change = {"goldens": ["tests/fixtures/measurement/"], "added": [{"scope": "measurement", "path": ["levels"], "key": "lowBitsPerSpan"}]}
        self.write("tests/fixtures/measurement/golden-changes.json", change)
        self.commit()
        self.git("branch", "-f", "pr", "HEAD")
        self.assertEqual(golden_additions.run(self.dir, "main", "HEAD", ["tests/fixtures/measurement/golden-changes.json"]), 0)

        # Another field that differs is not covered.
        self.write("tests/fixtures/measurement/m.measure.json", self.measurement({"bitDepth": {"lowBitsUnused": 1}, "lowBitsPerSpan": {"spans": 3}}))
        self.commit()
        self.assertEqual(golden_additions.run(self.dir, "main", "HEAD", ["tests/fixtures/measurement/golden-changes.json"]), 1)

    def test_a_measurement_golden_may_change_fields_only_to_the_stated_value_and_gain_keys_in_arrays(self):
        def silence(start, with_stretches, per_channel):
            def group(value):
                return {"atStart": value, **({"stretches": 0} if with_stretches else {})}
            return {"digitalSilence": {**group(start), "perChannel": [group(per_channel)]}}
        self.write("tests/fixtures/measurement/m.measure.json", self.measurement(silence(1, False, 1)))
        self.git("add", "-A")
        self.git("commit", "-qm", "measurement base")
        self.git("checkout", "-q", "main")
        self.git("merge", "-q", "--ff-only", "pr")
        self.git("checkout", "-qb", "pr2")
        self.write("tests/fixtures/measurement/m.measure.json", self.measurement(silence(0, True, 0)))
        change = {"goldens": ["tests/fixtures/measurement/"],
                  "added": [{"scope": "measurement", "path": ["levels", "digitalSilence"], "key": "stretches"},
                            {"scope": "measurement", "path": ["levels", "digitalSilence", "perChannel"], "key": "stretches"}],
                  "changed": [{"scope": "measurement", "path": ["levels", "digitalSilence"], "fields": ["atStart"], "to": 0},
                              {"scope": "measurement", "path": ["levels", "digitalSilence", "perChannel"], "fields": ["atStart"], "to": 0}]}
        self.write("tests/fixtures/measurement/golden-changes.json", change)
        self.commit()
        self.git("branch", "-f", "pr", "HEAD")
        self.assertEqual(golden_additions.run(self.dir, "main", "HEAD", ["tests/fixtures/measurement/golden-changes.json"]), 0)

        # A field that changes to another value than the stated one is not covered.
        self.write("tests/fixtures/measurement/m.measure.json", self.measurement(silence(5, True, 0)))
        self.commit()
        self.assertEqual(golden_additions.run(self.dir, "main", "HEAD", ["tests/fixtures/measurement/golden-changes.json"]), 1)

    def test_a_measurement_golden_may_rename_a_key_the_change_file_lists(self):
        def golden(start, key, extra=0):
            return {"measurements": {"status": "complete", "spectrum": {"slope": {key: start}, "channelSlopes": [{key: start + extra}]}}, "findings": []}
        self.write("tests/fixtures/measurement/m.measure.json", golden(7, "from"))
        self.git("add", "-A")
        self.git("commit", "-qm", "measurement base")
        self.git("checkout", "-q", "main")
        self.git("merge", "-q", "--ff-only", "pr")
        self.git("checkout", "-qb", "pr5")
        change = {"goldens": ["tests/fixtures/measurement/"],
                  "renamedKeys": [{"path": ["spectrum", "slope"], "from": "from", "to": "fromFrequency"},
                                  {"path": ["spectrum", "channelSlopes"], "from": "from", "to": "fromFrequency"}]}
        self.write("tests/fixtures/measurement/golden-changes.json", change)
        self.write("tests/fixtures/measurement/m.measure.json", golden(7, "fromFrequency"))
        self.commit()
        self.git("branch", "-f", "pr", "HEAD")
        self.assertEqual(golden_additions.run(self.dir, "main", "HEAD", ["tests/fixtures/measurement/golden-changes.json"]), 0)

        # A renamed key whose value also changed is not covered.
        self.write("tests/fixtures/measurement/m.measure.json", golden(8, "fromFrequency"))
        self.commit()
        self.assertEqual(golden_additions.run(self.dir, "main", "HEAD", ["tests/fixtures/measurement/golden-changes.json"]), 1)

    def test_a_stretch_may_vanish_only_where_it_was_under_the_minimum(self):
        def silence(start):
            return {"digitalSilence": {"minimumLength": 441, "atStart": start}}
        self.write("tests/fixtures/measurement/m.measure.json", self.measurement(silence(1)))
        self.git("add", "-A")
        self.git("commit", "-qm", "measurement base")
        self.git("checkout", "-q", "main")
        self.git("merge", "-q", "--ff-only", "pr")
        self.git("checkout", "-qb", "pr3")
        change = {"goldens": ["tests/fixtures/measurement/"],
                  "changed": [{"scope": "measurement", "path": ["levels", "digitalSilence"], "fields": ["atStart"], "to": 0, "below": "minimumLength"}]}
        self.write("tests/fixtures/measurement/golden-changes.json", change)
        self.write("tests/fixtures/measurement/m.measure.json", self.measurement(silence(0)))
        self.commit()
        self.git("branch", "-f", "pr", "HEAD")
        self.assertEqual(golden_additions.run(self.dir, "main", "HEAD", ["tests/fixtures/measurement/golden-changes.json"]), 0)

        # A stretch of 500 samples (not under 441) that reads 0 is not covered.
        self.git("checkout", "-q", "main")
        self.write("tests/fixtures/measurement/m.measure.json", self.measurement(silence(500)))
        self.git("add", "-A")
        self.git("commit", "-qm", "base with a real stretch")
        self.git("checkout", "-qb", "pr4")
        self.write("tests/fixtures/measurement/golden-changes.json", change)
        self.write("tests/fixtures/measurement/m.measure.json", self.measurement(silence(0)))
        self.commit()
        self.assertEqual(golden_additions.run(self.dir, "main", "HEAD", ["tests/fixtures/measurement/golden-changes.json"]), 1)

    def test_without_a_change_file_the_check_is_not_asked_for(self):
        self.write("tests/fixtures/mpeg-audio/a.report.json", [report([node("Frames", value=99)])])
        self.commit()
        self.assertEqual(self.run_check(), 0)

    def test_more_than_twenty_changed_goldens_without_a_change_file_fail(self):
        def many(count):
            for number in range(count):
                self.write(f"tests/fixtures/mpeg-audio/many-{number}.report.json", [report(OLD_STATS)])
            self.git("add", "-A")
            self.git("commit", "-qm", "many")
            self.git("checkout", "-q", "main")
            self.git("merge", "-q", "--ff-only", "pr")
            self.git("checkout", "-qb", "next")
            for number in range(count):
                self.write(f"tests/fixtures/mpeg-audio/many-{number}.report.json", [report([node("Frames", value=99), *OLD_STATS[1:]])])
            self.commit()

        many(20)
        self.assertEqual(golden_additions.run(self.dir, "main", "HEAD", []), 0, "twenty are reviewed by eye")
        self.write("tests/fixtures/mpeg-audio/a.report.json", [report([node("Frames", value=99), *OLD_STATS[1:]])])
        self.commit()
        self.assertEqual(golden_additions.run(self.dir, "main", "HEAD", []), 1, "the twenty-first needs a change file")

    def test_a_decode_golden_may_change_only_the_fields_and_keys_the_change_file_lists(self):
        def golden(samples, decoding="Decoded", key="withCorrection"):
            return {"verification": {"decoding": decoding, "decodedSamples": samples, "isVerified": True, key: True, "checksums": [{"name": "MD5", "checked": 1}]}, "findings": []}
        self.write("tests/fixtures/mpeg-audio/d.decode.json", golden(100))
        self.git("add", "-A")
        self.git("commit", "-qm", "decode base")
        self.git("checkout", "-q", "main")
        self.git("merge", "-q", "--ff-only", "pr")
        self.git("checkout", "-qb", "pr6")
        files = ["tests/fixtures/mpeg-audio/golden-changes.json"]
        self.write(files[0], {"goldens": ["tests/fixtures/mpeg-audio/"],
                              "changed": [{"scope": "decode", "fields": ["decodedSamples", "decoding"]}],
                              "renamedKeys": [{"scope": "decode", "path": ["verification"], "from": "withCorrection", "to": "isCorrected"}]})
        self.write("tests/fixtures/mpeg-audio/d.decode.json", golden(101, "Stopped", "isCorrected"))
        self.commit()
        self.assertEqual(golden_additions.run(self.dir, "main", "HEAD", files), 0)

        # A field the change file does not list, and a decode golden no change file covers, fail.
        changed = golden(101, "Stopped", "isCorrected")
        changed["verification"]["isVerified"] = False
        self.write("tests/fixtures/mpeg-audio/d.decode.json", changed)
        self.commit()
        self.assertEqual(golden_additions.run(self.dir, "main", "HEAD", files), 1)
        # A changed decode golden that the change file does not cover fails, and the output names it.
        self.write("tests/fixtures/mpeg-audio/d.decode.json", golden(101, "Stopped", "isCorrected"))
        self.write("tests/fixtures/mpeg-audio/a.report.json", [report([node("Frames", value=99), *OLD_STATS[1:]])])
        self.write(files[0], {"goldens": ["tests/fixtures/mpeg-audio/a.report.json"], "changed": [{"path": ["MPEG Audio", "Statistics", "Frames"], "fields": ["value"]}]})
        self.commit()
        output = io.StringIO()
        with contextlib.redirect_stdout(output):
            status = golden_additions.run(self.dir, "main", "HEAD", files)
        self.assertEqual(status, 1)
        self.assertIn("d.decode.json: changed, and no change file covers it", output.getvalue())

    def test_a_decode_golden_may_gain_a_hash_and_swap_the_findings_the_change_file_lists(self):
        refused = {"streams": [{"decoding": "NotPossible", "decodedSamples": 0}], "findings": [{"code": "decode.not-possible", "message": "not decoded", "count": 1}]}
        decoded = {"streams": [{"decoding": "Decoded", "decodedSamples": 100, "pcmSha256": "ab"}], "findings": [{"code": "decode.frame-invalid", "message": "a frame", "count": 2}]}
        self.write("tests/fixtures/aac/d.decode.json", refused)
        self.git("add", "-A")
        self.git("commit", "-qm", "decode base")
        self.git("checkout", "-q", "main")
        self.git("merge", "-q", "--ff-only", "pr")
        self.git("checkout", "-qb", "pr7")
        files = ["tests/fixtures/aac/golden-changes.json"]
        change = {"goldens": ["tests/fixtures/aac/"], "changed": [{"scope": "decode", "fields": ["decodedSamples", "decoding", "pcmSha256"]}],
                  "removed": [{"scope": "finding", "code": "decode.not-possible"}], "added": [{"scope": "finding", "code": "decode.frame-invalid"}]}
        self.write(files[0], change)
        self.write("tests/fixtures/aac/d.decode.json", decoded)
        self.commit()
        self.assertEqual(golden_additions.run(self.dir, "main", "HEAD", files), 0)

        # A finding of another code that the change file does not list fails.
        decoded["findings"].append({"code": "decode.other", "message": "x", "count": 1})
        self.write("tests/fixtures/aac/d.decode.json", decoded)
        self.commit()
        self.assertEqual(golden_additions.run(self.dir, "main", "HEAD", files), 1)

    def test_a_decode_golden_may_gain_an_object_the_change_file_lists(self):
        old = {"streams": [{"decoding": "Decoded", "decodedSamples": 100}], "findings": []}
        new = {"streams": [{"decoding": "Decoded", "decodedSamples": 100, "withheldSamples": 5, "withheldReasons": {"afterGap": 5}, "gaps": 1}], "findings": []}
        change = {"changed": [{"scope": "decode", "fields": ["withheldSamples", "withheldReasons", "gaps"]}]}
        self.assertEqual(golden_additions.check_decode_golden(old, new, change), [])
        # An object the change file does not list, or one whose key already existed and changed, fails.
        self.assertTrue(golden_additions.check_decode_golden(old, new, {"changed": [{"scope": "decode", "fields": ["withheldSamples", "gaps"]}]}))
        before = {"streams": [{"decoding": "Decoded", "decodedSamples": 100, "withheldReasons": {"afterGap": 4}}], "findings": []}
        self.assertTrue(golden_additions.check_decode_golden(before, new, {"changed": [{"scope": "decode", "fields": ["withheldSamples", "gaps"]}]}))

    def test_a_decode_golden_may_lose_a_count_the_change_file_lists(self):
        old = {"streams": [{"decoding": "Decoded", "decodedSamples": 100, "lostSamples": 820, "gaps": 2}], "findings": []}
        new = {"streams": [{"decoding": "Decoded", "decodedSamples": 100, "gaps": 1}], "findings": []}
        self.assertEqual(golden_additions.check_decode_golden(old, new, {"changed": [{"scope": "decode", "fields": ["lostSamples", "gaps"]}]}), [])
        # A count the change file does not list may not go.
        self.assertTrue(golden_additions.check_decode_golden(old, new, {"changed": [{"scope": "decode", "fields": ["gaps"]}]}))

    def test_a_key_renamed_in_the_streams_of_a_report_golden_is_put_back(self):
        old = report(OLD_STATS, streams=[{"nodes": [[1]], "verification": {"withCorrection": True}}])
        new = report(OLD_STATS, streams=[{"nodes": [[1]], "verification": {"isCorrected": True}}])
        change = {"renamedKeys": [{"scope": "stream", "path": ["verification"], "from": "withCorrection", "to": "isCorrected"}]}
        self.assertEqual(golden_additions.check_golden([old], [new], change), [])
        self.assertTrue(golden_additions.check_golden([old], [new], {}))

    def test_a_covered_addition_passes_and_an_uncovered_change_fails(self):
        added = report([*OLD_STATS, node("Added", value=1)])
        self.write("tests/fixtures/mpeg-audio/a.report.json", [added])
        self.write("tests/fixtures/mpeg-audio/golden-changes.json", {
            "goldens": ["tests/fixtures/mpeg-audio/a.report.json"],
            "added": [{"scope": "node", "parent": ["MPEG Audio", "Statistics"], "name": "Added"}]})
        self.commit()
        self.assertEqual(self.run_check(), 0)

        self.write("tests/fixtures/mpeg-audio/b.report.json", [report([node("Frames", value=99)])])
        self.commit()
        self.assertEqual(self.run_check(), 1)

    def test_a_change_the_file_does_not_list_fails(self):
        self.write("tests/fixtures/mpeg-audio/a.report.json", [report([node("Frames", value=99), *OLD_STATS[1:]])])
        self.write("tests/fixtures/mpeg-audio/golden-changes.json", {"goldens": ["tests/fixtures/mpeg-audio/"], "added": []})
        self.commit()
        self.assertEqual(self.run_check(), 1)

    def test_a_changed_entry_that_names_goldens_applies_to_those_only(self):
        # a.report.json and b.report.json both change Frames; the entry names a, so b's change is not allowed.
        self.write("tests/fixtures/mpeg-audio/a.report.json", [report([node("Frames", value=99), *OLD_STATS[1:]])])
        self.write("tests/fixtures/mpeg-audio/b.report.json", [report([node("Frames", value=98), *OLD_STATS[1:]])])
        self.write("tests/fixtures/mpeg-audio/golden-changes.json", {
            "goldens": ["tests/fixtures/mpeg-audio/"],
            "changed": [{"path": ["MPEG Audio", "Statistics", "Frames"], "fields": ["value"], "goldens": ["tests/fixtures/mpeg-audio/a.report.json"]}]})
        self.commit()
        self.assertEqual(self.run_check(), 1)

        self.write("tests/fixtures/mpeg-audio/b.report.json", [report(OLD_STATS)])
        self.commit()
        self.assertEqual(self.run_check(), 0)

    def test_goldens_and_change_files_moved_unchanged_are_neither_deleted_nor_added(self):
        self.write("tests/fixtures/mpeg-audio/golden-changes.json", {"goldens": ["tests/fixtures/mpeg-audio/"], "added": []})
        self.commit()
        self.git("checkout", "-qb", "move")
        pathlib.Path(self.dir, "tests/fixtures/mpeg-audio/deeper").mkdir()
        self.git("mv", "tests/fixtures/mpeg-audio/a.report.json", "tests/fixtures/mpeg-audio/deeper/a.report.json")
        self.git("mv", "tests/fixtures/mpeg-audio/golden-changes.json", "tests/fixtures/mpeg-audio/deeper/golden-changes.json")
        self.commit()
        self.assertEqual(golden_additions.run(self.dir, "pr", "HEAD", []), 0)

    def test_a_copy_of_a_real_golden_goes_through_git(self):
        real = json.loads(REAL.read_text())
        real[0]["streams"][0].pop("categorySeries", None)
        self.write("tests/fixtures/mpeg-audio/real.report.json", real)
        self.git("add", "-A")
        self.git("commit", "-qm", "real")
        self.git("checkout", "-qb", "pr2")
        changed = json.loads(json.dumps(real))
        changed[0]["streams"][0]["categorySeries"] = []
        self.write("tests/fixtures/mpeg-audio/real.report.json", changed)
        self.write("tests/fixtures/mpeg-audio/golden-changes.json", {"goldens": ["tests/fixtures/mpeg-audio/real.report.json"], "added": [{"scope": "stream", "key": "categorySeries"}]})
        self.commit()
        self.assertEqual(golden_additions.run(self.dir, "pr", "HEAD", []), 0)


class CompanionStreamTests(unittest.TestCase):
    def test_a_changed_finding_covers_the_findings_of_companions(self):
        def report(message):
            return {"root": {"name": "File"}, "streams": [], "findings": [], "companions": [{"findings": [{"code": "a.b", "message": message}]}]}

        change = {"changed": [{"scope": "finding", "code": "a.b", "fields": ["message"]}]}
        self.assertEqual(golden_additions.check_golden([report("old")], [report("new")], change), [])
        self.assertTrue(golden_additions.check_golden([report("old")], [report("new")], {}))

    def test_a_changed_stream_field_covers_the_streams_of_companions(self):
        def report(mode):
            return {"root": {"name": "File"}, "streams": [], "companions": [{"streams": [{"channelMode": mode}]}]}

        change = {"changed": [{"scope": "stream", "fields": ["channelMode"]}]}
        self.assertEqual(golden_additions.check_golden([report("old")], [report("new")], change), [])
        self.assertTrue(golden_additions.check_golden([report("old")], [report("new")], {}))

    def test_a_text_may_differ_by_separators_and_renamed_words_only(self):
        change = {"separators": True, "renamedTexts": {"Bits Per Sample": "Bits per Sample"}}

        def check(old, new, change=change):
            old, new = [report([node("Bits Per Sample", value=old)])], [report([node("Bits per Sample", value=new)])]
            return golden_additions.check_golden(old, golden_additions.with_old_texts(old, new, change), {})

        self.assertEqual(check("44100 Hz, 16 bits", "44,100 Hz, 16 bits"), [])
        self.assertEqual(check("tag of 121,210", "tag of 121,210"), [])
        self.assertTrue(check("44100 Hz", "44,101 Hz"))
        self.assertTrue(check("44100 Hz", "4,4100 Hz"))
        self.assertTrue(check(44100, "44,100"))
        for old, new in (("44,100 Hz", "44100 Hz"), ("5,100", "5100"), ("0x12345", "0x12,345"), ("00001234", "00,001,234"), ("2.1234", "2.1,234")):
            self.assertTrue(check(old, new), old)
        name = [report([node("Bits Per Sample", value="16")])]
        self.assertTrue(golden_additions.check_golden(name, golden_additions.with_old_texts(name, name, change), {}))
        self.assertTrue(check("44100 Hz", "44,100 Hz", {"separators": True}))
        self.assertTrue(check("44100 Hz", "44,100 Hz", {"renamedTexts": change["renamedTexts"]}))

    def test_a_listed_node_may_gain_its_unit_only(self):
        def check(name, new, change={"addedUnits": {"Size": "bytes"}}):
            old, new = [report([{**node(name), "value": 515}])], [report([{**node(name), **new}])]
            return golden_additions.check_golden(old, golden_additions.with_old_texts(old, new, change), {})

        self.assertEqual(check("Size", {"value": 515, "unit": "bytes"}), [])
        self.assertTrue(check("Size", {"value": 516, "unit": "bytes"}))
        self.assertTrue(check("Size", {"value": 515, "unit": "bits"}))
        self.assertTrue(check("Items", {"value": 515, "unit": "bytes"}))
        self.assertTrue(check("Size", {"value": 515, "unit": "bytes"}, {"separators": True}))


if __name__ == "__main__":
    unittest.main()
