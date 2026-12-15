#!/usr/bin/env python3
"""Where Microsoft's WMA decoder resumes after a gap, against the analyzer's (docs/design/samples-definition.md, "WMA", question 9).

    python3 analyze_wma_gap_probes.py <decode-out/pcm of the gap_probe run> <PcmDump folder of the same files> [--cli "dotnet encspect.dll"] [--records decode-out/records]

Input: the Source Reader's floats of the files make_wma_gap_probes.py writes (`<name>.asf.f32`, from the workflow's gap_probe run; Microsoft's samples stay out of the repository, only the
figures this script prints may be committed) and the analyzer's dump of the same files (tests/Encspect.PcmDump: `<n>-<name>.asf.s0.pcm` and `.pcm.json`).
Each damaged file's output is aligned to the undamaged source's output of the same decoder (exact matches of runs of samples), which gives the stretches of the undamaged output it
contains: where the output before the gap ends (`pre`) and where it resumes (`res`), in positions of the undamaged output. The analyzer's output is aligned to its own undamaged output.
Per gap it prints Microsoft's and the analyzer's pre and res, and the difference (`W` = samples Microsoft withholds after the gap beyond the analyzer, `T` = samples Microsoft writes
before it beyond the analyzer), with the block of the undamaged stream (from the analyzer's tree of the source, with --cli) that the position falls in, so that the figures can be put
against the hypotheses: the blocks around the last valid frame, around the first resumed frame, the frame and superframe state, the gap's position in the stream and its size.
"""

import array
import json
import pathlib
import re
import shlex
import subprocess
import sys

BLOCK = 24


def floats(path):
    a = array.array("f")
    a.frombytes(pathlib.Path(path).read_bytes())
    return a


def stretches(data, reference, channels):
    """[(start in data, start in reference, length)] in samples (frames of `channels`): maximal runs of data that equal the reference exactly."""
    index = {}
    n = len(reference) // channels
    for i in range(0, n - BLOCK + 1):
        index.setdefault(reference[i * channels:(i + BLOCK) * channels].tobytes(), i)
    out = []
    m = len(data) // channels
    i = 0
    while i + BLOCK <= m:
        r = index.get(data[i * channels:(i + BLOCK) * channels].tobytes())
        if r is None:
            i += 1
            continue
        length = BLOCK
        while i + length < m and r + length < n and data[(i + length) * channels:(i + length + 1) * channels] == reference[(r + length) * channels:(r + length + 1) * channels]:
            length += 1
        if out and out[-1][0] + out[-1][2] == i and out[-1][1] + out[-1][2] == r:
            out[-1] = (out[-1][0], out[-1][1], out[-1][2] + length)
        else:
            out.append((i, r, length))
        i += length
    return out


def gaps(parts):
    """The jumps between consecutive stretches in reference positions: (end of the stretch before, start of the one after)."""
    return [(a[1] + a[2], b[1]) for a, b in zip(parts, parts[1:]) if b[1] != a[1] + a[2]]


def blocks_of(text):
    """The block sizes of a standard WMA stream's frames from the analyzer's tree, per frame: [[sizes], ...]."""
    frames = []
    started = False
    for line in text.split("\n"):
        if line.strip().startswith("Frames:") and "frames" in line:
            started = True
            continue
        if not started:
            continue
        m = re.match(r"^ {12}Frame: (\d+) blocks?, (\d+) bits", line)
        if m:
            frames.append([])
            continue
        m = re.match(r"^ {14}Block: (\d+) samples", line)
        if m and frames:
            frames[-1].append(int(m[1]))
    return frames


def describe(frames, position, skip):
    """Which frame and block of the source the output position falls in (coded position = position + skip), and the sizes around it."""
    coded = position + skip
    start = 0
    for k, sizes in enumerate(frames):
        for j, size in enumerate(sizes):
            if start + size > coded or (k == len(frames) - 1 and j == len(sizes) - 1):
                return f"frame {k} block {j}/{len(sizes)} size {size} at +{coded - start} prev {sizes[j - 1] if j else (frames[k - 1][-1] if k else 0)} next {sizes[j + 1] if j + 1 < len(sizes) else (frames[k + 1][0] if k + 1 < len(frames) else 0)}"
            start += size
    return "past the end"


def main():
    args = sys.argv[1:]
    cli = None
    records = None
    for flag in ("--cli", "--records"):
        if flag in args:
            i = args.index(flag)
            value = args[i + 1]
            del args[i:i + 2]
            if flag == "--cli":
                cli = value
            else:
                records = pathlib.Path(value)
    if len(args) != 2:
        print(__doc__)
        return 2
    microsoft = pathlib.Path(args[0])
    dump = pathlib.Path(args[1])
    analyzer = {}
    for j in dump.glob("*.pcm.json"):
        stream = json.loads(j.read_text())["streams"][0]
        name = pathlib.Path(json.loads(j.read_text())["file"]).name
        analyzer[name] = (dump / stream["pcm"], stream)
    sources = {}
    for f in sorted(microsoft.glob("gap-*-source.asf.f32")):
        key = f.name[len("gap-"):-len("-source.asf.f32")]
        sources[key] = f
    rows = []
    for f in sorted(microsoft.glob("gap-*.asf.f32")):
        name = f.name[:-4]
        stem = name[len("gap-"):-4]
        m = re.match(r"^(.*)-(lost|lost2|lost3|short|seq)-(\d+)$", stem)
        if not m:
            continue
        key, kind, index = m[1], m[2], int(m[3])
        if key not in sources or name not in analyzer:
            continue
        info = analyzer[name][1]
        channels = info["channels"]
        ms_source = floats(sources[key])
        theirs = floats(f)
        a_source_name = f"gap-{key}-source.asf"
        if a_source_name not in analyzer:
            continue
        mine = floats(analyzer[name][0])
        mine_source = floats(analyzer[a_source_name][0])
        ms_gaps = gaps(stretches(theirs, ms_source, channels))
        an_gaps = gaps(stretches(mine, mine_source, channels))
        rows.append((key, kind, index, len(ms_source) // channels, len(theirs) // channels, len(mine) // channels, ms_gaps, an_gaps))
    frames_of = {}
    if cli:
        fixtures = pathlib.Path(__file__).resolve().parents[3] / "tests" / "fixtures" / "asf"
        for key in sources:
            for prefix in ("external-windows-", "external-"):
                path = fixtures / (prefix + key + ".wma")
                if path.exists():
                    text = subprocess.run([*shlex.split(cli), str(path)], capture_output=True, text=True).stdout
                    frames_of[key] = blocks_of(text)
                    break
    print("key kind index | source samples, Microsoft samples, analyzer samples | per gap: Microsoft pre->res, analyzer pre->res, T (pre difference), W (res difference) | block at Microsoft's pre and res")
    for key, kind, index, n_source, n_ms, n_an, ms_gaps, an_gaps in rows:
        line = f"{key} {kind} {index} | {n_source} {n_ms} {n_an} |"
        for i, g in enumerate(ms_gaps):
            a = an_gaps[i] if i < len(an_gaps) else (None, None)
            t = None if a[0] is None else g[0] - a[0]
            w = None if a[1] is None else g[1] - a[1]
            line += f" [M {g[0]}->{g[1]} A {a[0]}->{a[1]} T {t} W {w}]"
            frames = frames_of.get(key)
            if frames:
                line += f" pre: {describe(frames, g[0], 4096)}; res: {describe(frames, g[1], 4096)}"
        if not ms_gaps:
            line += " no gap in Microsoft's output"
        print(line)
    # The rule the first run (2026-12-14) found: Microsoft resumes at the analyzer's position plus the samples it wrote before the gap beyond a frame boundary (the tail), so
    # W = (Microsoft's pre) mod the frame length. Files whose source decodes to repeated or silent stretches (the 32 kbit/s file) align ambiguously and are left out, and so is the file without the bit reservoir (`bufferless`, whose tail by the rule is 0), which this count does not check.
    agree = total = 0
    for key, kind, index, n_source, n_ms, n_an, ms_gaps, an_gaps in rows:
        frame = 1024 if "22k" in key else 2048
        if "bufferless" in key or "44k-32-sdk" in key:
            continue
        for i, g in enumerate(ms_gaps):
            if i < len(an_gaps):
                total += 1
                if g[1] - an_gaps[i][1] == g[0] % frame:
                    agree += 1
                else:
                    print(f"rule differs: {key} {kind} {index}: pre {g[0]} W {g[1] - an_gaps[i][1]}")
    print(f"W equals the tail before the gap in {agree} of {total} gaps")
    return 0


if __name__ == "__main__":
    sys.exit(main())
