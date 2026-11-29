#!/usr/bin/env python3
"""Tests of check_docs.py's unlinked-reference and plan status checks: python3 scripts/ci/test_check_docs.py"""

import pathlib
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import check_docs  # noqa: E402

KNOWN = {"docs", "docs/development.md", "docs/design", "docs/design/decoders.md", "README.md"}


def found(text, name="docs/cli.md"):
    root = pathlib.Path(tempfile.mkdtemp())
    page = root / name
    page.parent.mkdir(parents=True, exist_ok=True)
    page.write_text(text, encoding="utf-8")
    original = check_docs.ROOT
    check_docs.ROOT = root
    try:
        return [token for _, token in check_docs.unlinked_references(page, KNOWN)]
    finally:
        check_docs.ROOT = original


class UnlinkedReferenceTests(unittest.TestCase):
    def test_plain_and_backticked_names_are_found(self):
        self.assertEqual(found("See decoders.md and `docs/development.md`."), ["decoders.md", "docs/development.md"])

    def test_links_are_not_found(self):
        self.assertEqual(found("See [decoders.md](design/decoders.md) and [`development.md`](development.md)."), [])

    def test_code_blocks_patterns_and_unknown_files_are_left_alone(self):
        text = "```\ndocs/development.md\n```\n`docs/formats/<name>.md` and notes.md\n"
        self.assertEqual(found(text), [])


PLAN = """## Milestones

- **Status:** an introduction, not an item.

### 0.9: Example

1. **First:** Done (#1, #2). Text.
2. **Second:** an item with parts.
   - **A part:** In progress. Text.
   - **Another part:** Planned, with 1.0. Text.
3. **Third:** Next. Text.

## Not planned

- **Parked:** text. **Trigger:** a file.
- **Out:** text. **Reason:** another domain.
  - a sub-entry, not checked.
"""


class PlanStatusTests(unittest.TestCase):
    def test_items_with_a_status_or_parts_pass(self):
        self.assertEqual(check_docs.plan_statuses(PLAN), [])

    def test_an_item_without_a_status_is_found(self):
        stale = PLAN.replace("3. **Third:** Next. Text.", "3. **Third:** text.")
        self.assertEqual([line for line, _ in check_docs.plan_statuses(stale)], [11])
        self.assertIn("'Third' has no status", check_docs.plan_statuses(stale)[0][1])

    def test_done_without_a_pull_request_and_old_markers_are_found(self):
        self.assertEqual(len(check_docs.plan_statuses(PLAN.replace("Done (#1, #2).", "Done."))), 1)
        self.assertEqual(len(check_docs.plan_statuses(PLAN.replace("Done (#1, #2).", "(done, 2026-01-02, #1):"))), 1)
        self.assertEqual(len(check_docs.plan_statuses(PLAN.replace("In progress.", "Built."))), 1)

    def test_an_entry_under_not_planned_without_a_trigger_is_found(self):
        stale = PLAN.replace(" **Trigger:** a file.", "")
        self.assertEqual([line for line, _ in check_docs.plan_statuses(stale)], [15])


if __name__ == "__main__":
    unittest.main()
