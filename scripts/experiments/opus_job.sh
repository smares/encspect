#!/bin/bash
# Experiment: builds libopus 1.5.2 and 1.6.1 (pinned by SHA-256) and runs the matrix. Usage: opus_job.sh <out directory>
set -eu
HERE="$(cd "$(dirname "$0")" && pwd)"
mkdir -p "$1"; OUT="$(cd "$1" && pwd)"
WORK="${RUNNER_TEMP:-/tmp}/opus-exp"; mkdir -p "$WORK"
binaries=()
while read -r version sha; do
    python3 -I - "$HERE/../fixtures" "$WORK" "$version" "$sha" <<'PY'
import sys
sys.path.insert(0, sys.argv[1])
import opus_tool
work, version, sha = sys.argv[2:]
name = f"opus-{version}.tar.gz"
opus_tool.fetch(work, name, sha, [f"https://downloads.xiph.org/releases/opus/{name}", f"https://github.com/xiph/opus/releases/download/v{version}/{name}"])
PY
    tar -xzf "$WORK/opus-$version.tar.gz" -C "$WORK"
    cmake -S "$WORK/opus-$version" -B "$WORK/build-$version" -DCMAKE_BUILD_TYPE=Release -DCMAKE_INSTALL_PREFIX="$WORK/$version" > /dev/null
    cmake --build "$WORK/build-$version" -j4 > /dev/null
    cmake --install "$WORK/build-$version" > /dev/null
    cc -O2 -I"$WORK/$version/include/opus" -o "$WORK/opus_switch-$version" "$HERE/opus_switch.c" "$WORK/$version/lib/libopus.a" -logg -lm
    binaries+=("$version=$WORK/opus_switch-$version")
done <<'V'
1.6.1 6ffcb593207be92584df15b32466ed64bbec99109f007c82205f0194572411a1
1.5.2 65c1d2f78b9f2fb20082c38cbe47c951ad5839345876e46941612ee87f9a7ce1
V
python3 "$HERE/opus_run.py" "$WORK/pcm" "$OUT" "${binaries[@]}"
python3 "$HERE/opusenc_run.py" "$WORK/pcm" "$OUT"
