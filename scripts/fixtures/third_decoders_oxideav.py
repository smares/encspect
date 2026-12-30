"""The OxideAV half of third_decoders.py: oxideav-aac and oxideav-dts (MIT, Rust) built from pinned commits into the download cache, and the files the cross-checks list against libxaac and libdca."""

import json
import os
import pathlib
import shutil
import subprocess
import sys

HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import downloads  # noqa: E402

CRATES = {
    "aac": ("https://github.com/OxideAV/oxideav-aac.git", "18f9487887472a32294334b8bd391d8666bf6c57", "oxideav_aac_Cargo.lock", "aac_tool", None),
    "dts": ("https://github.com/OxideAV/oxideav-dts.git", "1a994eab7fa7f9b9f366c6ccc1d2ef702ddff305", "oxideav_dts_Cargo.lock", "dts_pcm", "oxideav_dts_pcm.rs"),
}


# The SHA-256 of each crate's copy in the private repository, a git bundle of its commit.
BUNDLES = {
    "aac": "79260af45dd6a7b5c45192024c00006024b9bcf380c1a40e23c49e6072069da1",
    "dts": "f614d4904cfedf58162756db3c5b32972c1fd43d483fe6ca14dbdbf78adbccd7",
}


def pin(part):
    repository, commit = CRATES[part][:2]
    return downloads.pin("decoders", f"oxideav-{part}", repository, commit, BUNDLES[part])


def pins():
    return [pin(part) for part in CRATES]


def build(part, cache):
    """Fetches the crate into the cache at its pinned commit, builds its decoder program with the lock file next to this script (--locked) and returns the program's path."""
    for tool in ("git", "cargo"):
        if shutil.which(tool) is None:
            raise SystemExit(f"{tool} is not installed: third_decoders.py fetches the crate and builds it with cargo")
    _, _, lock, example, source = CRATES[part]
    directory = cache / f"oxideav-{part}"
    pin(part).fetch(directory)
    if source:
        (directory / "examples").mkdir(exist_ok=True)
        shutil.copy(HERE / source, directory / "examples" / f"{example}.rs")
    shutil.copy(HERE / lock, directory / "Cargo.lock")
    subprocess.run(["cargo", "build", "--quiet", "--release", "--locked", "--example", example], cwd=directory, check=True)
    return directory / "target" / "release" / "examples" / example


def access_units(path, work):
    """A file of the harness's .aus form ([u32 length][AudioSpecificConfig]([u32 length][access unit])*, little-endian) for an MP4 file, from unit_list.py's list."""
    lines = subprocess.run([sys.executable, str(HERE / "unit_list.py"), "--tsv", str(path)], capture_output=True, text=True).stdout.splitlines()
    config = next(bytes.fromhex(line[2:].strip()) for line in lines if line.startswith("C "))
    data = path.read_bytes()
    out = bytearray(len(config).to_bytes(4, "little") + config)
    for line in lines:
        if line.startswith("U "):
            _, offset, _, received = line.split()
            unit = data[int(offset):int(offset) + int(received)]
            out += len(unit).to_bytes(4, "little") + unit
    target = work / "input.aus"
    target.write_bytes(bytes(out))
    return target


def fit_gain(analyzer, other, third_decoders):
    """other with its channels put in the analyzer's order (each analyzer channel takes the channel of other that correlates best with it) and scaled by the one gain that fits the two (least
    squares over the samples both have, at the lag of the best agreement); the gain is relative to other's own scale. Returns (the channels, the gain, the order)."""
    import numpy  # here, not at the top: check_sources.py imports this module for pins() on runners without numpy
    channels = min(analyzer.shape[0], other.shape[0])
    norm = float(numpy.sqrt((analyzer[:channels] ** 2).sum() / max((other[:channels] ** 2).sum(), 1e-300)))
    scaled = other * norm
    lag = third_decoders.best_lag(analyzer, scaled)
    start = max(0, -lag)
    end = min(analyzer.shape[1], scaled.shape[1] - lag)
    order = []
    for c in range(channels):
        x = analyzer[c, start:end]
        scores = [abs(float((x * scaled[d, start + lag:end + lag]).sum())) / max(float(numpy.sqrt((x ** 2).sum() * (scaled[d, start + lag:end + lag] ** 2).sum())), 1e-300) for d in range(other.shape[0])]
        order.append(int(numpy.argmax(scores)))
    if len(set(order)) != len(order):
        order = list(range(channels))
    scaled = scaled[order]
    x = analyzer[:channels, start:end]
    y = scaled[:, start + lag:end + lag]
    gain = float((x * y).sum() / max((y * y).sum(), 1e-300))
    return scaled * gain, gain * norm, order


def aac_files(root):
    import crosscheck_aac_pcm as aac
    names = sorted(set(aac.LIBXAAC_DIFFERENCES) | set(aac.LIBXAAC_ER_DIFFERENCES) | set(aac.LIBXAAC_CUT_SHORT))
    found = []
    for name in names:
        matches = sorted((root / "tests" / "fixtures").glob(f"*/{name}")) or sorted((root / "tests" / "fixtures").glob(f"*/*/{name}"))
        found.append(matches[0])
    return found


def run_aac(files, work, pcmdump, base, cache):
    import crosscheck_aac_pcm as aac
    import libxaac_tool
    xaacdec = libxaac_tool.build(cache / "libxaac")
    tool = build("aac", cache)
    for path in files or aac_files(base.ROOT):
        group = "differences" if path.name in aac.LIBXAAC_DIFFERENCES else "error resilient" if path.name in aac.LIBXAAC_ER_DIFFERENCES else "cut short"
        print(f"{path.name} (libxaac {group})")
        mine = base.analyzer_pcm(path, work, pcmdump)
        wav = work / "xaac.wav"
        wav.unlink(missing_ok=True)
        if path.name in aac.LIBXAAC_ER_DIFFERENCES:
            raw, meta = aac.er_inputs(path, work)
            subprocess.run([str(xaacdec), f"-ifile:{raw}", f"-imeta:{meta}", f"-ofile:{wav}", "-mp4:1", "-pcmsz:16", "-peak_limiter_off:1"], capture_output=True)
        else:
            source = path
            if path.suffix != ".aac":
                source = work / "xaac-input.aac"
                subprocess.run(["ffmpeg", "-v", "error", "-y", "-ignore_editlist", "1", "-i", str(path), "-c", "copy", "-f", "adts", str(source)], capture_output=True)
            subprocess.run([str(xaacdec), f"-ifile:{source}", f"-ofile:{wav}", "-pcmsz:16", "-peak_limiter_off:1"], capture_output=True)
        xaac = base.wav_pcm(wav) if wav.exists() else None
        out = work / "oxideav.s16"
        out.unlink(missing_ok=True)
        source = path if path.suffix == ".aac" else access_units(path, work)
        info = subprocess.run([str(tool), "dec", str(source), str(out)], capture_output=True, text=True)
        print(f"  oxideav-aac: {info.stdout.strip()}" + (f" [{info.stderr.strip().splitlines()[0]}]" if info.stderr.strip() else ""))
        third = None
        fields = info.stdout.split()
        if out.exists() and out.stat().st_size and len(fields) >= 2:
            third = (base.int16_pcm(out.read_bytes(), int(fields[1])), int(fields[0]))
        outputs = {"analyzer": mine, "libxaac": xaac, "oxideav-aac": third}
        base.compare(path.name, outputs)
        base.disputed(outputs, "libxaac", "oxideav-aac", 32)


def dts_files(root):
    import crosscheck_dts_pcm as dts
    names = sorted(set(dts.HAND_BUILT_SKIP) | set(dts.LIBDCA_STEP_MARGIN))
    return [root / "tests" / "fixtures" / "dts" / n for n in names]


def dts_variants(work):
    """Files that take the tools of subframes-huffman.dts (make_dts_fixtures.py: build_coded) away one at a time, so that a difference between the analyzer and oxideav-dts is traced to a tool."""
    import dts_model as m
    sel_a = [[0, 1, 0, 2, 1, 0, 3, 5, 7, 1], [1, 3, 2, 0, 3, 7, 7, 6, 2, 7]]
    adj = {(0, 0): 1, (0, 2): 2, (1, 3): 3, (1, 7): 1}
    full = dict(coded=True, rate=29, subs=[30, 30], vqsub=[27, 27], bhuff=[0, 3], shuff=[1, 4], thuff=[2, 1], sel=sel_a, adj=adj, adpcm=True, ssc=[3, 1], nblks=31, scale_range=(5, 30))
    changes = {"full": {}, "no-adpcm": {"adpcm": False}, "no-vq": {"vqsub": [31, 31]}, "no-adj": {"adj": {}}, "no-vq-no-adpcm": {"vqsub": [31, 31], "adpcm": False},
               "plain-books": {"bhuff": [1, 0], "shuff": [2, 3], "thuff": [0, 1]}, "equal-subframes": {"ssc": [2, 2]}, "one-sel": {"sel": [[0] * 10, [0] * 10]},
               "adpcm-only": {"vqsub": [31, 31], "adj": {}, "bhuff": [1, 0], "shuff": [2, 3], "thuff": [0, 1], "sel": [[0] * 10, [0] * 10], "ssc": [2, 2]}}
    files = []
    for name, change in changes.items():
        parts = [m.to_form(m.core_frame(**{**full, **change, "seed": 1 + i}), "16be") for i in range(3)]
        path = work / f"variant-{name}.dts"
        path.write_bytes(b"".join(parts))
        files.append(path)
    return files


def run_dts(files, work, pcmdump, base, cache):
    import numpy  # here, not at the top: check_sources.py imports this module for pins() on runners without numpy
    import crosscheck_dts_pcm as dts
    tool = build("dts", cache)
    libdca = work / "dca_pcm"
    subprocess.run(["cc", "-O2", "-o", str(libdca), str(HERE / "dca_pcm.c"), "-ldca"], check=True)
    for path in files or dts_files(base.ROOT):
        group = "not compared with libdca" if path.name in dts.HAND_BUILT_SKIP else "libdca's quantizer steps" if path.name in dts.LIBDCA_STEP_MARGIN else "variant"
        print(f"{path.name} ({group})")
        mine = base.analyzer_pcm(path, work, pcmdump)
        if mine is None:
            print("  analyzer: no output")
            continue
        out = work / "libdca.f32"
        out.unlink(missing_ok=True)
        subprocess.run([str(libdca), str(path), str(out)], capture_output=True, text=True)
        channels = mine[0].shape[0]
        reference = None
        if out.exists() and out.stat().st_size:
            raw = numpy.fromfile(out, dtype="<f4")
            reference = (raw[:len(raw) // channels * channels].reshape(-1, channels).T.astype(numpy.float64), mine[1])
        out = work / "oxideav.s32"
        out.unlink(missing_ok=True)
        info = subprocess.run([str(tool), str(path), str(out)], capture_output=True, text=True)
        print(f"  oxideav-dts: {info.stdout.strip()}")
        third = None
        if out.exists() and out.stat().st_size:
            description = json.loads(info.stdout)
            raw = numpy.fromfile(out, dtype="<i4")
            n = description["channels"]
            planes = raw[:len(raw) // n * n].reshape(-1, n).T.astype(numpy.float64)
            if n == channels:
                planes, gain, order = fit_gain(mine[0], planes, base)
                print(f"  oxideav-dts: scaled by {gain / 2 ** -31:.4g} x 2^-31 to the analyzer's level (its output scale is its own); its channels in the analyzer's order: {order}")
                third = (planes, mine[1])
            else:
                print(f"  oxideav-dts: {n} channels, the analyzer {channels}: not compared")
        outputs = {"analyzer": mine, "libdca": reference, "oxideav-dts": third}
        base.compare(path.name, outputs)
        base.disputed(outputs, "libdca", "oxideav-dts", 32)


def run(part, files, work, pcmdump, base):
    cache = base.CACHE
    (run_aac if part == "aac" else run_dts)(files, work, pcmdump, base, cache)
