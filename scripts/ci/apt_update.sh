#!/usr/bin/env bash
# `apt-get update` for the Linux jobs. The runner image lists packages.microsoft.com, from which no job
# installs anything, and its InRelease answered 403 Forbidden on some runs (2026-12-11 and 2026-12-12),
# which failed the update and the job before any check ran; the source is dropped first.
set -euo pipefail
if [ -d /etc/apt/sources.list.d ]; then
  sudo find /etc/apt/sources.list.d -type f -exec grep -q 'packages\.microsoft\.com' {} ';' -delete
fi
sudo apt-get update
