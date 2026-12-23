#!/usr/bin/env python3
"""Experiment (temporary branch only): builds FFmpeg 9.1 and fdk-aac 3.0.0 from pinned release
tarballs and encodes a matrix of AAC and xHE-AAC settings. Both are run as black boxes.

    python3 scripts/fixtures/exp_ffmpeg91.py <work directory> <output directory>
"""

import json
import os
import pathlib
import re
import subprocess
import sys

import downloads
import make_external_aac_fixtures as old

FFMPEG = ("https://ffmpeg.org/releases/ffmpeg-9.1.tar.xz", "1a4d394ae63d190a526cd052eb4415c156b5c5e2df37efab41a7de0b8fde2433")
FDK = ("https://downloads.sourceforge.net/project/opencore-amr/fdk-aac/fdk-aac-3.0.0.tar.gz",
       "70b95857b958fb8f794489307a87845dde4cc1fcea060f3f29f40e4b2fe16c82")

work, out = (pathlib.Path(p).resolve() for p in sys.argv[1:3])
build_log = out / "build"
for d in (work, out, build_log, out / "files", out / "signals"):
    d.mkdir(parents=True, exist_ok=True)


def sh(command, name, cwd=None, env=None, check=True):
    result = subprocess.run(command, cwd=cwd, env=env, capture_output=True, text=True, errors="replace")
    (build_log / f"{name}.txt").write_text("$ " + " ".join(map(str, command)) + f"\nexit {result.returncode}\n{result.stdout}\n{result.stderr}")
    if check and result.returncode:
        print((result.stdout + result.stderr)[-6000:])
        sys.exit(f"{name} failed")
    return result.stdout + result.stderr


def source(pin, name):
    url, digest = pin
    archive = work / url.rsplit("/", 1)[1]
    downloads.fetch([url], digest, archive)
    directory = work / name
    directory.mkdir(exist_ok=True)
    subprocess.run(["tar", "-xf", str(archive), "-C", str(directory), "--strip-components=1"], check=True)
    return directory


def build():
    prefix = work / "prefix"
    fdk = source(FDK, "fdk")
    sh(["cmake", "-S", str(fdk), "-B", str(fdk / "build"), "-DCMAKE_BUILD_TYPE=Release", "-DBUILD_SHARED_LIBS=ON",
        "-DBUILD_PROGRAMS=OFF", f"-DCMAKE_INSTALL_PREFIX={prefix}", "-DCMAKE_INSTALL_LIBDIR=lib"], "fdk-configure")
    sh(["cmake", "--build", str(fdk / "build"), "-j4"], "fdk-build")
    sh(["cmake", "--install", str(fdk / "build")], "fdk-install")
    ffmpeg = source(FFMPEG, "ffmpeg")
    env = dict(os.environ, PKG_CONFIG_PATH=str(prefix / "lib" / "pkgconfig"))
    sh(["./configure", "--disable-everything", "--disable-autodetect", "--disable-doc", "--disable-ffplay", "--disable-ffprobe",
        "--enable-libfdk-xhe-aac", "--enable-nonfree",
        "--enable-encoder=aac,libfdk_xhe_aac,pcm_s16le", "--enable-decoder=aac,pcm_s16le",
        "--enable-muxer=mp4,ipod,adts,wav,null", "--enable-demuxer=mov,aac,wav", "--enable-parser=aac",
        "--enable-filter=aresample,aformat,anull", "--enable-protocol=file,pipe", "--enable-bsf=aac_adtstoasc"],
       "ffmpeg-configure", cwd=ffmpeg, env=env)
    sh(["make", "-j4"], "ffmpeg-build", cwd=ffmpeg, env=env)
    return ffmpeg / "ffmpeg", dict(os.environ, LD_LIBRARY_PATH=str(prefix / "lib"))


binary, environment = build()
sh([str(binary), "-version"], "version", env=environment)
helps = {e: sh([str(binary), "-hide_banner", "-h", f"encoder={e}"], f"help-{e}", env=environment) for e in ("aac", "libfdk_xhe_aac")}
sh([str(binary), "-hide_banner", "-h", "muxer=mp4"], "help-mp4", env=environment)
for text in helps.values():
    print(text)


def options(text):
    """{option: (type, [named values])} of `-h encoder=` output."""
    found = {}
    current = None
    for line in text.splitlines():
        option = re.match(r"^\s{1,3}-(\S+)\s+<(\w+)>", line)
        if option:
            current = option.group(1)
            found[current] = (option.group(2), [])
            continue
        value = re.match(r"^\s{4,}(\S+)\s+(-?\d+)?\s+[E.][.A-Z]{5,}", line)
        if value and current:
            found[current][1].append(value.group(1))
    return found


native = options(helps["aac"])
xhe = options(helps["libfdk_xhe_aac"])
print(native, xhe, sep="\n")

# Signals: the project's own (make_external_aac_fixtures.py), at the matrix's rates, written by the
# runner's ffmpeg (6.1.1, as for the committed fixtures).
RATES = (32000, 44100, 48000)
SIGNALS = out / "signals"


def lavfi(path, sources, graph=None, channels=2):
    command = ["ffmpeg", "-v", "error", "-y"]
    for s in sources:
        command += ["-f", "lavfi", "-i", s]
    if graph:
        command += ["-filter_complex", graph]
    subprocess.run([*command, "-ac", str(channels), "-c:a", "pcm_s16le", str(path)], check=True)


def signal(kind, rate, seconds=1.5):
    path = SIGNALS / f"{kind}-{rate}-{seconds}.wav"
    if path.exists():
        return path
    tone = lambda f: f"sine=f={f}:d={seconds}:r={rate}"
    if kind == "tone1":
        lavfi(path, [tone(440)], channels=1)
    elif kind == "tone2":
        lavfi(path, [tone(440), tone(660)], "amerge")
    elif kind in ("mix1", "mix2"):
        graph = "[0][1]amix=inputs=2:normalize=0"
        graph += ",asplit[a][b];[b]volume=0.8[c];[a][c]amerge" if kind == "mix2" else ""
        lavfi(path, [f"anoisesrc=d={seconds}:c=pink:r={rate}:a=0.3:s=7", tone(440)], graph, channels=1 if kind == "mix1" else 2)
    elif kind == "six":
        lavfi(path, [tone(f) for f in (440, 660, 550, 330, 880, 110)], "amerge=inputs=6", channels=6)
    elif kind == "lead":
        old.write_silent_lead(path)
    return path


records = []


def encode(name, source_path, arguments, ext="m4a", codec="aac"):
    target = out / "files" / f"{name}.{ext}"
    command = [str(binary), "-hide_banner", "-nostdin", "-v", "info", "-y", "-i", str(source_path), "-c:a", codec, *arguments, str(target)]
    result = subprocess.run(command, env=environment, capture_output=True, text=True, errors="replace", timeout=300)
    messages = [line for line in result.stderr.splitlines() if line.startswith("[") or re.search(r"(?i)error|warn|invalid|not |unsupported|fail", line)]
    record = {"name": target.name, "command": " ".join(["ffmpeg", "-i", source_path.name, "-c:a", codec, *arguments, target.name]),
              "exit": result.returncode, "size": target.stat().st_size if target.exists() else None, "messages": messages}
    if result.returncode == 0:
        decode = subprocess.run([str(binary), "-hide_banner", "-nostdin", "-v", "warning", "-i", str(target), "-f", "null", "-"],
                                env=environment, capture_output=True, text=True, errors="replace", timeout=300)
        record["ffmpeg_decode_exit"] = decode.returncode
        record["ffmpeg_decode_messages"] = decode.stderr.splitlines()[:20]
    records.append(record)


def native_matrix():
    # The committed FFmpeg fixtures' commands, as they are.
    mix = signal("mix2", 44100)
    for name, src, args, ext in (
            ("old-lc", signal("tone2", 44100), ["-b:a", "128k"], "m4a"),
            ("old-lc-vbr", signal("tone2", 44100), ["-q:a", "1"], "m4a"),
            ("old-mono-faststart", signal("tone1", 44100), ["-ar", "48000", "-b:a", "64k", "-movflags", "+faststart"], "m4a"),
            ("old-adts", signal("tone2", 44100), ["-b:a", "96k"], "aac"),
            ("old-fragmented", signal("tone2", 44100), ["-b:a", "128k", "-movflags", "frag_keyframe+empty_moov+default_base_moof", "-frag_duration", "500000"], "mp4"),
            ("old-fast", mix, ["-b:a", "64k", "-aac_coder", "fast"], "aac"),
            ("old-no-tools", mix, ["-b:a", "64k", "-aac_tns", "0", "-aac_pns", "0", "-aac_is", "0", "-aac_ms", "0"], "aac"),
            ("old-main", mix, ["-b:a", "64k", "-profile:a", "aac_main", "-aac_pred", "1"], "aac"),
            ("old-ltp", mix, ["-b:a", "64k", "-profile:a", "aac_ltp", "-aac_ltp", "1", "-strict", "-2"], "aac")):
        encode(name, src, args, ext)
    coders = native.get("aac_coder", ("", []))[1]
    layouts = {1: ("mix1", ("32k", "64k", "160k")), 2: ("mix2", ("48k", "128k", "256k")), 6: ("six", ("128k", "320k", "512k"))}
    modes = {"cbr": lambda b: ["-b:a", b], "abr": lambda b: ["-b:a", b, "-aac_rc", "abr"]}
    for coder in coders:
        for channels, (kind, rates) in layouts.items():
            for rate in RATES:
                src = signal(kind, rate)
                for mode, arguments in modes.items():
                    for bitrate in rates:
                        encode(f"n-{coder}-{mode}-{channels}ch-{rate}-{bitrate}", src, ["-aac_coder", coder, *arguments(bitrate)])
                for q in ("0.3", "1", "4"):
                    encode(f"n-{coder}-q{q}-{channels}ch-{rate}", src, ["-aac_coder", coder, "-q:a", q])
    # ADTS of the default coder, and a tone and the silent-lead signal.
    for channels, (kind, rates) in layouts.items():
        for mode, arguments in modes.items():
            for bitrate in rates:
                encode(f"n-default-{mode}-{channels}ch-44100-{bitrate}", signal(kind, 44100), arguments(bitrate), "aac")
    for name, args in (("lead-cbr", ["-b:a", "96k"]), ("lead-low", ["-b:a", "32k"]), ("lead-q1", ["-q:a", "1"]), ("lead-abr", ["-b:a", "96k", "-aac_rc", "abr"])):
        for ext in ("m4a", "aac"):
            encode(f"n-{name}", signal("lead", 44100), args, ext)
    for mode, args in (("abr", ["-b:a", "128k", "-aac_rc", "abr"]), ("cbr", ["-b:a", "128k"]), ("q1", ["-q:a", "1"])):
        encode(f"n-long-{mode}", signal("mix2", 44100, 30), args)
    # Each documented tool switch, one at a time, for each coder.
    switches = []
    for option, (kind, values) in native.items():
        if option in ("aac_coder", "aac_rc"):
            continue
        tried = values or (["0", "1"] if kind == "boolean" else [])
        switches += [(option, [f"-{option}", v]) for v in tried]
    switches += [("cutoff", ["-cutoff", v]) for v in ("8000", "20000")]
    switches += [("profile", ["-profile:a", v]) for v in ("aac_low", "mpeg2_aac_low", "aac_ltp", "aac_main")]
    switches += [("strict", ["-profile:a", "aac_ltp", "-aac_ltp", "1", "-strict", "-2"]), ("pred", ["-profile:a", "aac_main", "-aac_pred", "1", "-strict", "-2"])]
    for coder in coders:
        for option, args in switches:
            label = f"{option}-{args[-1] if option != 'strict' else 'ltp'}".replace("+", "")
            for bitrate in ("64k", "128k"):
                encode(f"s-{coder}-{label}-{bitrate}", mix, ["-aac_coder", coder, "-b:a", bitrate, *args], "aac")
            encode(f"s-{coder}-{label}-lead", signal("lead", 44100), ["-aac_coder", coder, "-b:a", "64k", *args], "aac")
    for option, args in switches:
        encode(f"s6-{option}-{args[-1]}", signal("six", 44100), ["-b:a", "256k", *args], "m4a")
    # Rates outside the matrix that the help allows.
    for rate in (8000, 22050, 96000):
        encode(f"n-rate-{rate}", signal("mix2", rate), ["-b:a", "64k"])


def xhe_matrix():
    codec = "libfdk_xhe_aac"
    mix1, mix2 = signal("mix1", 48000), signal("mix2", 48000)
    for channels, src in ((1, mix1), (2, mix2)):
        for rate in RATES:
            src = signal(f"mix{channels}", rate)
            for bitrate in ("12k", "16k", "24k", "32k", "48k", "64k", "96k", "128k", "192k", "320k"):
                encode(f"x-cbr-{channels}ch-{rate}-{bitrate}", src, ["-b:a", bitrate], codec=codec)
            for vbr in range(7):
                encode(f"x-vbr{vbr}-{channels}ch-{rate}", src, ["-vbr", str(vbr)], codec=codec)
    for channels in (1, 2):
        for kind, label in ((f"tone{channels}", "tone"), (f"mix{channels}", "long")):
            src = signal(kind, 48000, 1.5 if label == "tone" else 6)
            for bitrate in ("24k", "96k"):
                encode(f"x-{label}-{channels}ch-{bitrate}", src, ["-b:a", bitrate], codec=codec)
    for bitrate in ("24k", "64k", "128k"):
        encode(f"x-lead-{bitrate}", signal("lead", 44100), ["-b:a", bitrate], codec=codec)
    long2, long1 = signal("mix2", 48000, 6), signal("mix1", 48000, 6)
    for level in ("-31", "-27", "-24", "-16", "-10", "-32", "-9"):
        encode(f"x-loudness{level}-2ch", mix2, ["-b:a", "64k", "-live_loudness_level", level], codec=codec)
    encode("x-loudness-16-vbr3", mix2, ["-vbr", "3", "-live_loudness_level", "-16"], codec=codec)
    for rap in ("0", "1", "500", "1000", "2000", "10000", "100000"):
        for bitrate, src, ch in (("64k", long2, 2), ("24k", long1, 1)):
            encode(f"x-rap{rap}-{ch}ch", src, ["-b:a", bitrate, "-rap_length", rap], codec=codec)
    for stream_id in ("0", "1", "4660", "65535", "65536"):
        encode(f"x-streamid{stream_id}", mix2, ["-b:a", "64k", "-stream_id", stream_id], codec=codec)
    for name in ("a", "b"):
        encode(f"x-repeat-{name}", mix2, ["-b:a", "64k"], codec=codec)
    for option, (kind, values) in xhe.items():
        if option not in ("vbr", "live_loudness_level", "rap_length", "stream_id"):
            for value in values or ["0", "1"]:
                encode(f"x-opt-{option}-{value}", mix2, ["-b:a", "64k", f"-{option}", value], codec=codec)
    for profile in ("aac_low", "aac_he", "aac_he_v2", "xhe_aac", "42"):
        encode(f"x-profile-{profile}", mix2, ["-b:a", "64k", "-profile:a", profile], codec=codec)
    encode("x-51", signal("six", 48000), ["-b:a", "256k"], codec=codec)
    for rate in (8000, 16000, 22050, 24000, 88200, 96000):
        encode(f"x-rate-{rate}", signal("mix2", rate), ["-b:a", "48k"], codec=codec)
    encode("x-cutoff", mix2, ["-b:a", "64k", "-cutoff", "8000"], codec=codec)
    for ext in ("mp4", "aac"):
        encode(f"x-container-{ext}", mix2, ["-b:a", "64k"], ext, codec=codec)
    encode("x-fragmented", long2, ["-b:a", "64k", "-rap_length", "1000", "-movflags", "frag_keyframe+empty_moov+default_base_moof"], "mp4", codec=codec)


def extra_matrix():
    """The second run: what the first one could not do with the options `-h` names."""
    codec = "libfdk_xhe_aac"
    long2, long1 = signal("mix2", 48000, 10), signal("mix1", 48000, 10)
    for rap in ("0", "0.1", "0.5", "1", "2", "3", "10", "-1"):
        for bitrate, src, ch in (("64k", long2, 2), ("24k", long1, 1), ("12k", long1, 1)):
            encode(f"x-rap{rap}-{ch}ch-{bitrate}", src, ["-b:a", bitrate, "-rap_interval", rap], codec=codec)
        encode(f"x-rap{rap}-vbr3", long2, ["-vbr", "3", "-rap_interval", rap], codec=codec)
    encode("x-rap1-lead", signal("lead", 44100), ["-b:a", "48k", "-rap_interval", "1"], codec=codec)
    encode("x-rap1-frag", long2, ["-b:a", "64k", "-rap_interval", "1", "-movflags", "frag_keyframe+empty_moov+default_base_moof"], "mp4", codec=codec)
    for speed in ("1", "2", "3", "4"):
        for kind, ch, bitrate in (("mix2", 2, "128k"), ("lead", 2, "64k")):
            encode(f"n-speed{speed}-{kind}", signal(kind, 44100), ["-b:a", bitrate, "-aac_nmr_speed", speed], "aac")
    six = signal("six", 44100)
    for layout in ("quad", "5.0", "6.1", "7.1", "7.1(wide)"):
        path = SIGNALS / f"layout-{layout}.wav"
        count = {"quad": 4, "5.0": 5, "6.1": 7, "7.1": 8, "7.1(wide)": 8}[layout]
        sources = [f"sine=f={f}:d=1.5:r=44100" for f in (440, 660, 550, 330, 880, 110, 990, 770)[:count]]
        lavfi(path, sources, f"amerge=inputs={count},aformat=channel_layouts={layout}", channels=count)
        encode(f"n-layout-{layout}", path, ["-b:a", "256k"])
        encode(f"n-layout-{layout}-pce", path, ["-b:a", "256k", "-aac_pce", "1"], "aac")


try:
    extra_matrix()
finally:
    (out / "records.json").write_text(json.dumps(records, indent=1))
    failed = [r for r in records if r["exit"]]
    print(f"{len(records)} encodes, {len(failed)} failed")
    for r in failed:
        print(r["exit"], r["command"], r["messages"][-2:])
    for p in SIGNALS.glob("*.wav"):
        if "-30." in p.name:
            p.unlink()
