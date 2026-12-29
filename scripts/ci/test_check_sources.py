#!/usr/bin/env python3
"""Tests of how check_sources.py weighs a failed address, and that every pinned program has a private copy:
python3 scripts/ci/test_check_sources.py"""

import importlib
import pathlib
import re
import sys
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1] / "fixtures"))
import check_sources  # noqa: E402
import downloads  # noqa: E402

WAYBACK = "https://web.archive.org/web/20010611205504id_/http://example.invalid/a.tar.gz"
ORIGINAL = "https://example.invalid/a.tar.gz"


def never(name, digest, address):
    return False


def always(name, digest, address):
    return True


# Pins that are not programs or source packages: samples, test vectors and documents.
NOT_PROGRAMS = (".wma", ".wmv", ".flac", ".ac3", ".eac3", ".mp4", ".mp2", ".tak", ".ape", ".doc", ".pdf", ".txt", ".html", ".xml")
NOT_PROGRAM_PARTS = ("opus_testvectors",)

# The pinned programs without a private copy, each with why.
NO_PRIVATE_COPY = {
    "mpg123-1.34.1-mp3pro.patch": "its private copy is compressed, a pin of its own (mp3pro_mpg123_tool.py)",
}


def programs_without_copy():
    """The names of the pinned files that are programs or source packages and have no private address."""
    addresses = {}
    for entry in check_sources.listing():
        if entry["kind"] == "download":
            addresses.setdefault((entry["name"], entry["sha256"]), []).append(entry["address"])
    return {name for (name, _), found in addresses.items()
            if not name.endswith(NOT_PROGRAMS) and not any(part in name for part in NOT_PROGRAM_PARTS)
            and not any(address.startswith(downloads.PRIVATE) for address in found)}


class PrivateCopyTests(unittest.TestCase):
    def test_every_pinned_program_has_a_private_copy_or_is_listed_with_a_reason(self):
        missing = programs_without_copy()
        self.assertEqual(missing - NO_PRIVATE_COPY.keys(), set(), "add downloads.private(...) as the last address, or list the program")

    def test_no_listed_program_has_a_private_copy_or_is_no_longer_pinned(self):
        self.assertEqual(NO_PRIVATE_COPY.keys() - programs_without_copy(), set())


# The scripts that run git clone or git fetch themselves, each with why; every other script goes through downloads.fetch_commit, which has
# the private copy to fall back on.
GIT_FETCHERS = {"downloads.py": "fetch_commit and commit_problems"}


class GitCopyTests(unittest.TestCase):
    def test_every_source_pinned_by_git_has_a_private_bundle(self):
        listed = check_sources.listing()
        bundles = {item["name"].removesuffix(".bundle").rsplit("-", 1)[1] for item in listed
                   if item["name"].endswith(".bundle") and item["address"].startswith(downloads.PRIVATE)}
        pinned = {item["sha256"].removeprefix("commit:")[:12] for item in listed if item["kind"] in ("commit", "tag")}
        self.assertEqual(pinned - bundles, set(), "add the bundle to the tool's pins()")

    def test_every_svn_tree_has_a_private_copy(self):
        listed = check_sources.listing()
        copies = {item["name"] for item in listed if item["address"].startswith(downloads.PRIVATE)}
        for item in listed:
            if item["kind"] == "svn":
                self.assertIn(f"lame-svn-{item['name']}.tar.gz", copies)

    def test_every_script_with_a_pin_is_listed(self):
        listed = {copy.bundle for copy in check_sources.git_copies()}
        checked = {item["sha256"].removeprefix("commit:")[:12] for item in check_sources.listing() if item["kind"] in ("commit", "tag")}
        for path in pathlib.Path(check_sources.__file__).parent.glob("*.py"):
            text = path.read_text(encoding="utf-8")
            if path.name == "downloads.py":
                continue
            self.assertNotRegex(text, r"\bfetch_commit\(", f"{path.name}: pin the source with downloads.pin in pins()")
            if path.name != "check_sources.py" and re.search(r"\bdownloads\.[Pp]in\(", text):
                for copy in importlib.import_module(path.stem).pins():
                    self.assertIn(copy.bundle, listed, f"{path.name}: add it to git_copies() in check_sources.py")
                    self.assertIn(copy.commit[:12], checked, f"{path.name}: add it to commits() in check_sources.py")

    def test_no_other_script_fetches_from_git_itself(self):
        scripts = pathlib.Path(check_sources.__file__).parent.glob("*.py")
        found = {path.name for path in scripts if re.search(r"""["'](clone|fetch)["']""", path.read_text(encoding="utf-8"))}
        self.assertEqual(found, GIT_FETCHERS.keys(), "pin the source with downloads.Pin, or list the script with why")


class SettleTests(unittest.TestCase):
    def test_wayback_failure_is_a_warning_when_another_address_served_the_file(self):
        failures = [("a.tar.gz", "d", WAYBACK, "does not serve it: 404")]
        problems, warnings = check_sources.settle(failures, {("a.tar.gz", "d")}, {("a.tar.gz", "d")}, never)
        self.assertEqual(problems, [])
        self.assertEqual(warnings, failures)

    def test_wayback_failure_is_a_warning_when_an_unchecked_address_serves_the_file(self):
        failures = [("a.tar.gz", "d", WAYBACK, "does not serve it: 404")]
        problems, warnings = check_sources.settle(failures, set(), set(), always)
        self.assertEqual((problems, warnings), ([], failures))

    def test_wayback_failure_is_a_problem_when_no_address_serves_the_file(self):
        failures = [("a.tar.gz", "d", WAYBACK, "does not serve it: 404")]
        problems, warnings = check_sources.settle(failures, set(), set(), never)
        self.assertEqual((problems, warnings), (failures, []))

    def test_other_failures_stay_problems_even_when_the_file_is_served(self):
        failures = [("a.tar.gz", "d", ORIGINAL, "does not serve it: curl: (22) The requested URL returned error: 404")]
        problems, warnings = check_sources.settle(failures, {("a.tar.gz", "d")}, {("a.tar.gz", "d")}, always)
        self.assertEqual((problems, warnings), (failures, []))

    def test_a_server_error_at_the_original_is_a_warning_when_another_address_served_the_file(self):
        failures = [("a.tar.gz", "d", ORIGINAL, "does not serve it: curl: (22) The requested URL returned error: 500")]
        problems, warnings = check_sources.settle(failures, {("a.tar.gz", "d")}, {("a.tar.gz", "d")}, never)
        self.assertEqual((problems, warnings), ([], failures))

    def test_a_server_error_at_the_original_is_a_problem_when_only_a_wayback_capture_served_the_file(self):
        failures = [("a.tar.gz", "d", ORIGINAL, "does not serve it: curl: (22) The requested URL returned error: 500")]
        problems, warnings = check_sources.settle(failures, {("a.tar.gz", "d")}, set(), never)
        self.assertEqual((problems, warnings), (failures, []))

    def test_a_server_error_at_the_original_is_a_warning_when_an_unchecked_address_serves_the_file(self):
        failures = [("a.tar.gz", "d", ORIGINAL, "does not serve it: curl: (22) The requested URL returned error: 502")]
        problems, warnings = check_sources.settle(failures, {("a.tar.gz", "d")}, set(), always)
        self.assertEqual((problems, warnings), ([], failures))

    def test_a_server_error_at_the_original_is_a_problem_when_no_address_serves_the_file(self):
        failures = [("a.tar.gz", "d", ORIGINAL, "does not serve it: curl: (22) The requested URL returned error: 503")]
        problems, warnings = check_sources.settle(failures, set(), set(), never)
        self.assertEqual((problems, warnings), (failures, []))

    def test_a_wrong_digest_at_the_original_stays_a_problem(self):
        failures = [("a.tar.gz", "d", ORIGINAL, "serves SHA-256 e")]
        problems, warnings = check_sources.settle(failures, {("a.tar.gz", "d")}, {("a.tar.gz", "d")}, always)
        self.assertEqual((problems, warnings), (failures, []))

    def test_a_wayback_failure_is_a_warning_when_only_another_capture_served_the_file(self):
        failures = [("a.tar.gz", "d", WAYBACK, "does not serve it: curl: (22) The requested URL returned error: 404")]
        problems, warnings = check_sources.settle(failures, {("a.tar.gz", "d")}, set(), never)
        self.assertEqual((problems, warnings), ([], failures))

    def test_a_wrong_digest_at_wayback_counts_like_a_failed_download(self):
        failures = [("a.tar.gz", "d", WAYBACK, "serves SHA-256 e")]
        problems, warnings = check_sources.settle(failures, {("a.tar.gz", "d")}, {("a.tar.gz", "d")}, never)
        self.assertEqual((problems, warnings), ([], failures))

    def test_a_warning_is_an_annotation_that_names_the_file_and_address(self):
        line = check_sources.warning_line("a.tar.gz", WAYBACK, "does not serve it: 404")
        self.assertTrue(line.startswith("::warning "))
        self.assertIn("a.tar.gz", line)
        self.assertIn(WAYBACK, line)
        self.assertIn("title=Address of a%2Cb%3Ac::", check_sources.warning_line("a,b:c", WAYBACK, "x"))
        self.assertIn("Wayback Machine copy is lost", line)
        self.assertIn("server error", check_sources.warning_line("a.tar.gz", ORIGINAL, "does not serve it: curl: (22) The requested URL returned error: 500"))


if __name__ == "__main__":
    unittest.main()
