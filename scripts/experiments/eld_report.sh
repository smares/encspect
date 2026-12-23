#!/bin/bash
# Experiment: the whole macOS job. Usage: eld_report.sh <out directory>
set -u
HERE="$(cd "$(dirname "$0")" && pwd)"
OUT="$1"
mkdir -p "$OUT"; OUT="$(cd "$OUT" && pwd)"
{
    sw_vers; uname -a; clang --version
    for b in /System/Library/Frameworks/AudioToolbox.framework /System/Library/Components/AudioCodecs.component; do
        for p in "$b/Versions/A/Resources/Info.plist" "$b/Contents/Info.plist"; do
            [ -f "$p" ] && echo "$b: $(/usr/libexec/PlistBuddy -c 'Print :CFBundleVersion' "$p")"
        done
    done
    afconvert -hf | grep -E "aac[lefg]|'aac "
} > "$OUT/environment.txt" 2>&1
python3 "$HERE/../fixtures/macos/macos_aac_support.py" signals "$OUT" || exit 1
clang -O1 -Wall -o "$OUT/eld_encode" "$HERE/eld_encode.c" -framework AudioToolbox -framework CoreAudio -framework CoreFoundation || exit 1
python3 "$HERE/eld_run.py" "$OUT" || exit 1
python3 "$HERE/eld_asc.py" "$OUT"/enc/*.cookie > "$OUT/configs.jsonl"
: > "$OUT/afconvert-decode.tsv"
for f in "$OUT"/enc/*.m4a; do
    n="$(basename "$f" .m4a)"
    afinfo "$f" > "$OUT/enc/$n.afinfo.txt" 2>&1
    afconvert -f WAVE -d LEF32 "$f" "$OUT/enc/$n.afconvert.wav" > "$OUT/enc/$n.afconvert.log" 2>&1
    printf '%s\t%s\n' "$n" "$?" >> "$OUT/afconvert-decode.tsv"
done
rm -rf "$OUT/eld_encode" "$OUT/foreign" "$OUT"/pcm/win-* "$OUT"/pcm/six*
du -sh "$OUT"
