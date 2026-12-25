#!/usr/bin/env bash
# Installs packages after scripts/ci/apt_update.sh: `bash scripts/ci/apt_install.sh <packages>`. The runner image's first
# mirror, azure.archive.ubuntu.com, is slow on some runs: on 2026-12-25 it sent 73 MB in 58 minutes (20.8 kB/s), and two jobs
# ran into their time limit. So the download gets five minutes from it (it takes seconds on an ordinary run); after that the
# mirror is dropped and the rest comes from the next one of the image's list. What was downloaded is kept.
set -euo pipefail
mirrors="${APT_MIRRORS:-/etc/apt/apt-mirrors.txt}"
if ! sudo timeout "${APT_DOWNLOAD_SECONDS:-300}" apt-get install -y --download-only "$@"; then
  if [ -f "$mirrors" ] && grep -q 'azure\.archive\.ubuntu\.com' "$mirrors" && grep -qv 'azure\.archive\.ubuntu\.com' "$mirrors"; then
    echo "The download failed or took too long: the next mirror is used."
    sudo sed -i '/azure\.archive\.ubuntu\.com/d' "$mirrors"
    sudo apt-get update
  fi
fi
sudo apt-get install -y "$@"
