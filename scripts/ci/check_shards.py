#!/usr/bin/env python3
"""Fails unless the shard filters of shards.json partition the tests of Encspect.Tests: every test, theory
row included, is listed by exactly one shard, and no shard is empty or names a class that does not exist. A damaged-input
class (Corrupt*Tests) may run in the last shard only where that shard names it (damagedInputClasses in shards.json).

It also checks the scoped filters of a pull request (scope.py): with no area selected, they list no test of an excluded class or
method, and the shards the scope drops list nothing.

Needs the test project built in Release:   python3 scripts/ci/check_shards.py
"""

import collections
import concurrent.futures
import os
import pathlib
import subprocess
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import scope as test_scope  # noqa: E402
import shards as shard_config  # noqa: E402

ROOT = pathlib.Path(__file__).resolve().parents[2]


_LISTED = {}


def listed(filter_expression=None):
    if filter_expression not in _LISTED:
        _LISTED[filter_expression] = _list(filter_expression)
    return _LISTED[filter_expression]


def prefetch(filter_expressions):
    """Lists the filters in parallel, one listing per processor available to the process: each is a `dotnet test --list-tests` run
    of about 40 seconds, and the 50 or so the check needs crossed the job's budget one after another (main, run 47889815716)."""
    pending = [f for f in dict.fromkeys(filter_expressions) if f not in _LISTED]
    with concurrent.futures.ThreadPoolExecutor(max_workers=getattr(os, "process_cpu_count", os.cpu_count)() or 1) as pool:
        for expression, tests in zip(pending, pool.map(_list, pending)):
            _LISTED[expression] = tests


def _list(filter_expression):
    command = ["dotnet", "test", "tests/Encspect.Tests", "--no-build", "--configuration", "Release", "--list-tests"]
    if filter_expression:
        command += ["--filter", filter_expression]
    result = subprocess.run(command, cwd=ROOT, capture_output=True, text=True)
    if result.returncode != 0:
        sys.stderr.write(result.stdout + result.stderr)
        raise SystemExit(f"dotnet test --list-tests failed with exit code {result.returncode}")
    tests = [line[4:] for line in result.stdout.splitlines() if line.startswith("    ") and line.strip()]
    return collections.Counter(tests)


def main():
    shards = shard_config.load()
    scoped = test_scope.build(set())
    prefetch([None, shard_config.NIGHTLY_TRAIT]
             + [shard_config.filter_for(shards, shard["name"]) for shard in shards]
             + [shard_config.filter_for(shards, shard["name"], include_nightly=False) for shard in shards
                if shard_config.runs(shard, include_nightly=False)]
             + [test_scope.shard_filter(scoped, shard, shards, include_nightly=False) for shard in shards])
    everything = listed()
    problems = []
    classes = {name.split("(")[0].rsplit(".", 1)[0].rsplit(".", 1)[-1] for name in everything}
    for shard in shards[:-1]:
        for name in shard["classes"]:
            if name not in classes:
                problems.append(f"shard {shard['name']} lists {name}, which is not a test class")
    for name in shards[-1].get("damagedInputClasses", []):
        if name not in classes:
            problems.append(f"shard {shards[-1]['name']} names {name} among its damaged-input classes, which is not a test class")
    problems += [f"{name} falls into the shard {shards[-1]['name']}, which does not name it among its damaged-input classes: put it in a shard"
                 f" or add it to damagedInputClasses" for name in shard_config.damaged_input_in_rest(shards, classes)]

    owners = collections.defaultdict(list)
    for shard in shards:
        members = listed(shard_config.filter_for(shards, shard["name"]))
        print(f"{shard['name']}: {sum(members.values())} tests")
        if not members:
            problems.append(f"shard {shard['name']} runs no test")
        for test, count in members.items():
            owners[test].append((shard["name"], count))

    # The tests of the nightly run only (the trait Category=Nightly) are the ones a pull request and a push to main leave out, and
    # nothing else: every shard's filter without them lists the shard's tests less those, and there are some, or the exclusion is idle.
    nightly = listed(shard_config.NIGHTLY_TRAIT)
    if not nightly:
        problems.append("no test carries the trait Category=Nightly, so the exclusion of the pull request run excludes nothing")
    skipped = collections.Counter()
    for shard in shards:
        if shard_config.runs(shard, include_nightly=False):
            skipped.update(listed(shard_config.filter_for(shards, shard["name"], include_nightly=False)))
        else:
            # A shard of the nightly run only is left out of a pull request and a push, so it may hold nothing else.
            problems += [f"{test} is in the shard {shard['name']} of the nightly run only, but is no test of the nightly run only"
                         for test in listed(shard_config.filter_for(shards, shard["name"])) if test not in nightly]
    for test in everything:
        if (skipped[test] != 0) == (test in nightly):
            problems.append(f"{test} {'is' if test in nightly else 'is not'} a test of the nightly run only, and the shards without those tests run it {skipped[test]} times")
    print(f"{sum(nightly.values())} tests of the nightly run only, {sum(skipped.values())} in the shards of a pull request")

    for test, count in everything.items():
        found = owners.get(test, [])
        if len(found) == 0:
            problems.append(f"no shard runs {test}")
        elif len(found) > 1:
            problems.append(f"{test} is in shards {', '.join(n for n, _ in found)}")
        elif found[0][1] != count:
            problems.append(f"{test} is listed {count} times overall and {found[0][1]} times in {found[0][0]}")
    extra = set(owners) - set(everything)
    problems += [f"a shard lists {test}, which the full list does not" for test in sorted(extra)]

    # The scope of a pull request (scope.py) leaves out the tests of the areas it did not select. With no area selected its filters
    # leave out the most: they must list no test of an excluded class or method, and a shard it drops must list nothing at all.
    left_out = set(scoped.excluded_classes)
    for shard in shards:
        members = listed(test_scope.shard_filter(scoped, shard, shards, include_nightly=False))
        dropped = test_scope.is_empty(scoped, shard)
        if dropped and members:
            problems.append(f"the scope drops the shard {shard['name']}, which still lists {sum(members.values())} tests")
        for test in members:
            name = test.split("(")[0]
            cls, method = name.rsplit(".", 2)[-2:]
            if cls in left_out or method in scoped.excluded_methods.get(cls, []):
                problems.append(f"the scoped filter of {shard['name']} still lists {test}")
        print(f"{shard['name']} scoped to nothing: {sum(members.values())} tests{', dropped' if dropped else ''}")

    for problem in problems[:50]:
        print(f"::error::{problem}")
    total = sum(everything.values())
    print(f"{total} tests in {len(shards)} shards, {len(problems)} problems.")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
