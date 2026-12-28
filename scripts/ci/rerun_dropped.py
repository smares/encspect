#!/usr/bin/env python3
"""Starts the dropped jobs of the newest nightly run again, once (.github/workflows/rerun-dropped.yml, every two hours).

    rerun_dropped.py --repo owner/name        # reads GH_TOKEN, which needs actions: write

GitHub cancels a job that waits too long for a runner ("The job was not acquired by Runner"), which leaves the
run red with no test failed. When the newest nightly run of main is red, this is its first attempt, it ended three
hours ago or more (restarted at once, jobs met the same shortage and were dropped again) and every job that is neither green nor skipped, the gate aside, was canceled without ever having a runner, its failed
jobs are started again. A failed test, a job that hit its time limit on a runner or a job canceled while it ran
leaves the run as it is: it is to be looked at. So does a run a person canceled, which ends as "cancelled".
"""

import argparse
import datetime
import json
import os
import sys
import time
import urllib.error
import urllib.request

API = "https://api.github.com"
# The gate of ci.yml fails whenever a job it needs did not pass, so it says nothing of why.
GATE = "all checks passed"
PAGE = 30
WAIT = datetime.timedelta(hours=3)


def restartable(run, now):
    """Whether a run is a red first attempt that ended long enough ago (a finished run changes no more, so updated_at is its end)."""
    if run["status"] != "completed" or run["conclusion"] != "failure" or run["run_attempt"] != 1:
        return False
    return now - datetime.datetime.fromisoformat(run["updated_at"]) >= WAIT


def dropped(jobs):
    """The names of the dropped jobs when nothing else went wrong, else an empty list."""
    lost = [j for j in jobs if j["conclusion"] not in ("success", "skipped") and j["name"] != GATE]
    if all(j["conclusion"] == "cancelled" and not j.get("runner_id") and not j.get("steps") for j in lost):
        return [j["name"] for j in lost]
    return []


def call(path, token, method="GET", pause=30):
    """GitHub's answer. A read it fails to serve (5xx, which a long job list has given) is tried three times."""
    headers = {"Accept": "application/vnd.github+json", "X-GitHub-Api-Version": "2022-11-28", "User-Agent": "encspect-ci",
               "Authorization": f"Bearer {token}"}
    tries = 3 if method == "GET" else 1
    for attempt in range(1, tries + 1):
        try:
            with urllib.request.urlopen(urllib.request.Request(API + path, headers=headers, method=method), timeout=120) as response:
                return response.read()
        except urllib.error.HTTPError as error:
            if error.code < 500 or attempt == tries:
                raise
            time.sleep(pause * attempt)


def jobs_of(repo, run, token):
    """Every job of the run's latest attempt. Small pages: GitHub has answered 502 for 100 jobs of a nightly run."""
    jobs, page = [], 1
    while True:
        batch = json.loads(call(f"/repos/{repo}/actions/runs/{run}/jobs?filter=latest&per_page={PAGE}&page={page}", token))["jobs"]
        jobs += batch
        if len(batch) < PAGE:
            return jobs
        page += 1


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--repo", required=True)
    args = parser.parse_args()
    token = os.environ["GH_TOKEN"]
    runs = json.loads(call(f"/repos/{args.repo}/actions/workflows/ci.yml/runs?event=schedule&branch=main&per_page=1", token))["workflow_runs"]
    if not runs or not restartable(runs[0], datetime.datetime.now(datetime.timezone.utc)):
        print("Not started again: the newest nightly run is not a red first attempt that ended three hours ago or more.")
        return 0
    run = runs[0]["id"]
    names = dropped(jobs_of(args.repo, run, token))
    if not names:
        print(f"Run {run} not started again: no job was dropped, or something else went wrong too.")
        return 0
    print(f"Starting the failed jobs of run {run} again; {len(names)} never had a runner:", *names, sep="\n  ")
    call(f"/repos/{args.repo}/actions/runs/{run}/rerun-failed-jobs", token, method="POST")
    return 0


if __name__ == "__main__":
    sys.exit(main())
