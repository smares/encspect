#!/usr/bin/env python3
"""Tests of rerun_dropped.py: python3 scripts/ci/test_rerun_dropped.py

The jobs are those of the nightly run 52083332970 (attempt 1), as GitHub listed them, cut to the fields the script reads.
"""

import pathlib
import sys
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import rerun_dropped  # noqa: E402


def job(name, conclusion, runner_id, steps):
    return {"name": name, "conclusion": conclusion, "runner_id": runner_id, "steps": [{}] * steps}


GREEN = [job("what changed", "success", 1000091709, 6), job("build and test (macos-15-intel)", "success", 1000091711, 31)]
DROPPED = job("unit tests (macos-latest, memory-b)", "cancelled", 0, 0)
FAILED = job("unit tests (ubuntu-26.04, timing-decoders-c)", "failure", 1000091858, 12)
GATE = job("all checks passed", "failure", 1000095000, 4)


class RerunDroppedTests(unittest.TestCase):
    def test_a_run_that_only_lost_jobs_is_started_again(self):
        self.assertEqual(rerun_dropped.dropped(GREEN + [DROPPED, GATE]), [DROPPED["name"]])

    def test_a_failed_test_beside_a_dropped_job_leaves_the_run(self):
        self.assertEqual(rerun_dropped.dropped(GREEN + [DROPPED, FAILED, GATE]), [])

    def test_a_job_canceled_on_a_runner_leaves_the_run(self):
        # The time limit of a job cancels it: it had a runner and steps.
        timed_out = job("unit tests (macos-latest, rest)", "cancelled", 1000091900, 12)
        self.assertEqual(rerun_dropped.dropped(GREEN + [DROPPED, timed_out, GATE]), [])

    def test_a_skipped_job_is_neither_lost_nor_in_the_way(self):
        skipped = job("random damage", "skipped", 0, 0)
        self.assertEqual(rerun_dropped.dropped(GREEN + [skipped, DROPPED, GATE]), [DROPPED["name"]])

    def test_a_green_run_and_a_red_gate_alone_start_nothing(self):
        self.assertEqual(rerun_dropped.dropped(GREEN), [])
        self.assertEqual(rerun_dropped.dropped(GREEN + [GATE]), [])

    def test_the_gate_has_the_name_ci_yml_gives_it(self):
        text = (pathlib.Path(__file__).resolve().parents[2] / ".github" / "workflows" / "ci.yml").read_text(encoding="utf-8")
        self.assertIn(f"|| '{rerun_dropped.GATE}' }}}}", text)


if __name__ == "__main__":
    unittest.main()
