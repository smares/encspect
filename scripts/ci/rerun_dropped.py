#!/usr/bin/env python3
"""Starts the dropped jobs of a nightly run again, once (.github/workflows/rerun-dropped.yml).

    rerun_dropped.py --repo owner/name --run 123        # reads GH_TOKEN, which needs actions: write

GitHub cancels a job that waits too long for a runner ("The job was not acquired by Runner"), which leaves the
run red with no test failed. When every job of the run that is neither green nor skipped, the gate aside, was
canceled without ever having a runner, the run's failed jobs are started again. A failed test, a job that hit
its time limit on a runner or a job canceled while it ran leaves the run as it is: it is to be looked at.
"""

import argparse
import json
import os
import sys
import urllib.request

API = "https://api.github.com"
# The gate of ci.yml fails whenever a job it needs did not pass, so it says nothing of why.
GATE = "all checks passed"


def dropped(jobs):
    """The names of the dropped jobs when nothing else went wrong, else an empty list."""
    lost = [j for j in jobs if j["conclusion"] not in ("success", "skipped") and j["name"] != GATE]
    if all(j["conclusion"] == "cancelled" and not j.get("runner_id") and not j.get("steps") for j in lost):
        return [j["name"] for j in lost]
    return []


def call(path, token, method="GET"):
    headers = {"Accept": "application/vnd.github+json", "X-GitHub-Api-Version": "2022-11-28", "User-Agent": "encspect-ci",
               "Authorization": f"Bearer {token}"}
    with urllib.request.urlopen(urllib.request.Request(API + path, headers=headers, method=method), timeout=120) as response:
        return response.read()


def jobs_of(repo, run, token):
    """Every job of the run's latest attempt: a nightly run has more than one page of 100."""
    jobs, page = [], 1
    while True:
        batch = json.loads(call(f"/repos/{repo}/actions/runs/{run}/jobs?filter=latest&per_page=100&page={page}", token))["jobs"]
        jobs += batch
        if len(batch) < 100:
            return jobs
        page += 1


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--repo", required=True)
    parser.add_argument("--run", required=True, type=int)
    args = parser.parse_args()
    token = os.environ["GH_TOKEN"]
    names = dropped(jobs_of(args.repo, args.run, token))
    if not names:
        print("Not started again: no job was dropped, or something else went wrong too.")
        return 0
    print(f"Starting the failed jobs again; {len(names)} never had a runner:", *names, sep="\n  ")
    call(f"/repos/{args.repo}/actions/runs/{args.run}/rerun-failed-jobs", token, method="POST")
    return 0


if __name__ == "__main__":
    sys.exit(main())
