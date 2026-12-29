#!/usr/bin/env python3
"""Tests of how check_sources.py weighs a failed address, and that every pinned program has a private copy:
python3 scripts/ci/test_check_sources.py"""

import pathlib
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

SAYS_NOTHING = "no license text with it says that it may be copied"
FORBIDDEN = "its license forbids copies"
WAYBACK_ONLY = "only the Wayback Machine serves it, and no copy has been fetched from there yet"
NOT_WANTED = "not to be copied, by decision"

# The pinned programs without a private copy, each with why.
NO_PRIVATE_COPY = {
    "plusv110-win32bin.zip": NOT_WANTED,
    "mpg123-1.34.1-mp3pro.patch": NOT_WANTED,
    "M3E_B099a.zip": FORBIDDEN,
    "mp3sconsv15.zip": FORBIDDEN,
    "8hz-mp3_02b.zip": SAYS_NOTHING,
    "l3codeca.exe": SAYS_NOTHING,
    "l3codecp-3.3.exe": SAYS_NOTHING,
    "l3codecp-3.4.exe": SAYS_NOTHING,
    "flacout.exe": SAYS_NOTHING,
    "mp2enc.zip": SAYS_NOTHING,
    "philipsmc.zip": SAYS_NOTHING,
    "plugger.zip": SAYS_NOTHING,
    "tompg.zip": SAYS_NOTHING,
    "uzura1.zip": SAYS_NOTHING,
    "uzura3.zip": SAYS_NOTHING,
    **{f"{name}.zip": SAYS_NOTHING for name in (
        "mppdec", "mppsv4", "mppsv5", "mppenc_1_7_8", "mppenc_1_7_9", "mppenc_1_7_9a", "mppenc_1_7_9c")},
    **{f"mppenc-windows-{version}.zip": SAYS_NOTHING for version in (
        "0.90i", "0.90k", "0.90m", "0.90o", "0.90s", "1.0", "1.01j", "1.02", "1.04", "1.05z1", "1.05z2", "1.05z3", "1.06", "1.1",
        "1.11a", "1.11b", "1.12", "1.13a", "1.13g", "1.14", "1.15f", "1.15i", "1.15r", "1.15t", "1.15u")},
    **{f"bladeenc-{version}.tar.gz": WAYBACK_ONLY for version in (
        "080-src-stable", "082-src-stable", "084-src-unstable", "0.92.7-src-stable", "0.93.7-src-unstable-2", "0.94.2-src-stable")},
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
