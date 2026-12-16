#!/usr/bin/env python3
"""Takes the mp3PRO encodes of Musicmatch Jukebox 10's encoder plug-in and of iMPload complete MP3pro 1.0 (files named external-impload-mp3pro-<name>.mp3 and .wav in the directory) into tests/fixtures/mpeg-audio/mp3pro.

    python3 scripts/fixtures/import_mp3pro_encodes.py path/to/encodes path/to/encspect [--only NAME ...]

The encodes are not reproducible in CI: the plug-in (MP3Pro.out, build 10.0.4033) is Musicmatch's, runs under Wine 9.0 in a host program of the project's, and is not
redistributable, so the files are committed as written and checked by their content. Each was made from a 5 s passage (2.0 s to 7.0 s) of one of the sample kit's generated
sources, music-44k-stereo.wav or music-48k-stereo.wav (sources/make_sources.py writes them from nothing), with no resampler in the path: the plug-in takes 44.1 and 48 kHz
16-bit stereo directly. Mono sources would need Musicmatch's own resampler, which the host replaces with a stand-in, so none are committed. The directory holds <name>.mp3 and the
passage <name>.wav of each encode; the analyzer's findings and the statistics of the frames go into the manifest.

For each encode the script writes tests/fixtures/mpeg-audio/mp3pro/external-musicmatch10-mp3pro-<name>.mp3, its .provenance.json (tool, plug-in file and SHA-256, settings, source
and passage) and its .expected.json (the manifest the MPEG fixture tests check). No installer or binary is copied.
"""

import hashlib
import json
import pathlib
import subprocess
import sys

import make_external_mpeg_fixtures as external
import mp3pro_elements as pro
import stream_stats

ROOT = pathlib.Path(__file__).resolve().parents[2]
OUT = ROOT / "tests" / "fixtures" / "mpeg-audio" / "mp3pro"
PLUGIN_SHA256 = "82a2de8b491a9b17848751a5993851826753eef52ef9ef9916ca45686f705d82"
SOURCES = {
    "44k": ("music-44k-stereo.wav", "5272121c7f1c5b652f3f94287cd87cdbe5e2351a299a276d973557974166aa27"),
    "48k": ("music-48k-stereo.wav", "63967407fa940f76f7a94a2f5fa3de2a4539888c30b3e70bd3fc29e03d138e48"),
}
MONO_SHA256 = "5e1561907808ac2eca1c9073e3cc45a5ae03e143e7bd551ea1c2082035741c9a"
SOURCES["44kmono"] = ("music-44k-mono.wav", MONO_SHA256)
IMPLOAD_INSTALLER_SHA256 = "29ad4f1d2031da591e2a0ca596498016460fd5c4d16782ad2d1259c315870f68"
IMPLOAD_ZIP_SHA256 = "e15ffa1f0a0cbf08331f89a1eb8b2945881e4e10b738d7723837a7e848e2e41e"
# name -> (settings text, why the encode is here)
ENCODES = {
    "44k-cbr18": ("constant bit rate 18 kbit/s", "the lowest constant bit rate: mono at a 16 kHz core, frames that mix 16 and 24 kbit/s, header extras"),
    "44k-cbr24": ("constant bit rate 24 kbit/s", "mono at a 16 kHz core, a start frequency of 5"),
    "44k-cbr32": ("constant bit rate 32 kbit/s", "mono at a 22.05 kHz core with pseudo-stereo"),
    "44k-cbr40": ("constant bit rate 40 kbit/s", "the lowest joint stereo rate, with coupled and uncoupled frames"),
    "44k-cbr64": ("constant bit rate 64 kbit/s", "joint stereo at the usual rate; border changes between frames"),
    "44k-cbr96": ("constant bit rate 96 kbit/s", "the highest rate: every frame uncoupled, a stop frequency of 13"),
    "44k-cbr64-dual": ("constant bit rate 64 kbit/s, stereo mode setting 1 (SetParam 85=1: frames marked dual channel)", "dual channel frames"),
    "44k-vbr-q25": ("quality 25 (variable bit rate, with a VBRI header frame)", "variable bit rate with a VBRI header frame"),
    "48k-cbr32": ("constant bit rate 32 kbit/s", "mono at a 24 kHz core with pseudo-stereo"),
    "48k-cbr64": ("constant bit rate 64 kbit/s", "joint stereo at a 24 kHz core"),
    "48k-vbr-q50": ("quality 50 (variable bit rate, with a VBRI header frame)", "variable bit rate whose last frames are the plug-in's end of stream quirk: a stereo frame, a mono frame and an element that runs into main data"),
}
PREFIX = "external-musicmatch10-mp3pro-"
IMPLOAD_PREFIX = "external-impload-mp3pro-"
IMPLOAD = {
    "44k-cbr64": ("constant bit rate 64 kbit/s, Fraunhofer encoder, quality Fast, mp3PRO on", "the Fraunhofer encoder at the usual rate, for comparison with the Musicmatch encode of the same passage"),
    "48k-cbr40": ("constant bit rate 40 kbit/s, Fraunhofer encoder, quality Fast, mp3PRO on", "a 48 kHz source, which the application resamples to a 22.05 kHz core (Musicmatch keeps a 24 kHz core), at the lowest joint stereo rate"),
    "44kmono-cbr40": ("constant bit rate 40 kbit/s, Fraunhofer encoder, quality Fast, mp3PRO on", "a mono source, which the application makes joint stereo (Musicmatch encodes mono sources as mono)"),
}
AUDITION_INSTALLER_SHA256 = "df3c0010dda588f1e5e81d35f8b1939f31c3b3acf7392e006c79177591b6d6ef"
AUDITION_PREFIX = "external-audition3-mp3pro-"
AUDITION = {
    "44k-cbr64": ("constant bit rate 64 kbit/s, current codec (Current - Best Quality), joint stereo allowed", "Adobe Audition 3.0's mp3PRO encoder at the usual rate, for comparison with the Musicmatch and iMPload encodes of the same passage"),
    "44k-cbr64-legacy": ("constant bit rate 64 kbit/s, codec Legacy - High Quality (Slow), joint stereo allowed", "the legacy codec at the rate of the current codec's encode"),
    "44k-cbr48-lcs": ("constant bit rate 48 kbit/s, current codec, Low Complexity Stereo on", "the Low Complexity Stereo setting, which no other encode here uses"),
}
START, DURATION = 2.0, 5.0


def AUDITION_ENCODER_PROVENANCE(settings):
    return {
        "tool": "Adobe Audition 3.0 (mp3PRO (FhG) export), run under Wine 9.0 in its own 32-bit prefix under Xvfb, driven through its Save As dialog, as a black box",
        "version": "3.0",
        "installer_sha256": AUDITION_INSTALLER_SHA256,
        "settings": settings + "; Mid/Side and Intensity joint stereo allowed, narrowing of the stereo image off, CRC checksums on, ISO padding, no private, copyright or original bits",
        "resampler": "none: the source is 16-bit stereo at 44.1 kHz and the application's own sample rate conversion was not used",
        "license": "installed from a licensed copy of Audition 3.0 with the serial number Adobe published for its CS2-era products (the serial is not recorded); the optional registration was declined and no activation or trial prompt appeared",
    }


def IMPLOAD_ENCODER_PROVENANCE(settings):
    return {
        "tool": "iMPload complete MP3pro (MAYAH), run under Wine 9.0 in its own 32-bit prefix under Xvfb, driven through its Export Files dialog, as a black box",
        "version": "1.0 (readme dated 2002-07-16)",
        "installer_sha256": IMPLOAD_INSTALLER_SHA256,
        "installer_zip_sha256": IMPLOAD_ZIP_SHA256,
        "settings": settings + "; Apply Eq & Fx, metanormalize, crossfade and make Playlist off",
        "resampler": "the application's own: whatever the source rate, the stream has a 22.05 kHz core (or 16 kHz at 32 kbit/s) and a mono source comes out as joint stereo; its output rate is not stated by the file",
        "license": "runs unregistered: no serial number or activation prompt appeared",
    }


def read_only(argv):
    return argv[argv.index("--only") + 1 :] if "--only" in argv else []


def analyzer_report(analyzer, path):
    return json.loads(subprocess.run([analyzer, "--ndjson", str(path)], capture_output=True, text=True, check=True).stdout)


def main():
    source_dir, analyzer = pathlib.Path(sys.argv[1]), sys.argv[2]
    only = read_only(sys.argv)
    OUT.mkdir(parents=True, exist_ok=True)
    jobs = [(name, v, PREFIX, "mm") for name, v in ENCODES.items()] + [(name, v, IMPLOAD_PREFIX, "imp") for name, v in IMPLOAD.items()] + [(name, v, AUDITION_PREFIX, "aud") for name, v in AUDITION.items()]
    for name, (settings, why), prefix, kind in jobs:
        from_impload = kind != "mm"
        if only and name not in only and prefix + name not in only:
            continue
        data = (source_dir / f"{prefix}{name}.mp3").read_bytes() if from_impload else (source_dir / f"{name}.mp3").read_bytes()
        passage = (source_dir / (f"{prefix}{name}.wav" if from_impload else f"{name}.wav")).read_bytes()
        source_name, source_sha = SOURCES[name.split("-")[0]]
        stem = prefix + name
        path = OUT / f"{stem}.mp3"
        path.write_bytes(data)
        packets = external.ffprobe_packets(path)
        # The VBRI header frame, which ffprobe does not list as a packet.
        frames = pro.frames_of(data)
        has_info = len(frames) == len(packets) + 1
        audio = frames[1:] if has_info else frames
        infos = []
        for offset, length in audio:
            coding = stream_stats.read_frame(data, offset, length)
            bitrate = stream_stats.BITRATES[("1" if coding["version"] == "MPEG-1" else "2", coding["layer"])][coding["bitrate_index"]]
            infos.append(stream_stats.FrameInfo(offset, length, coding["version"], "III", coding["rate"], bitrate, coding=coding))
        statistics = stream_stats.coding_fields(infos, infos, sum(f.ticks for f in infos))
        raw = int.from_bytes(data[audio[0][0] : audio[0][0] + 4], "big")
        rate = [22050, 24000, 16000][(raw >> 10) & 3]
        mode = ["Stereo", "Joint stereo", "Dual channel", "Mono"][(raw >> 6) & 3]
        bitrates = {coding.bitrate for coding in infos}
        tool = {"imp": "iMPload complete MP3pro 1.0 (readme 2002-07-16)", "aud": "Adobe Audition 3.0 (mp3PRO export)"}.get(kind) or "Musicmatch Jukebox 10 encoder plug-in (MP3Pro.out 10.0.4033)"
        encoder = {"tool": tool, "info_frame": has_info, "version": "2", "layer": 3, "sample_rate": rate,
                   "channel_mode": mode, "protected": not (raw >> 16) & 1, "emphasis": "None"}
        if len(bitrates) == 1 and not has_info:
            encoder["bitrate"] = bitrates.pop()
        report = analyzer_report(analyzer, path)
        codes = sorted({f["code"] for f in report["findings"]})
        stream = report["streams"][0]
        description = (f"A 5 s encode of { {"imp": "iMPload complete MP3pro 1.0's Fraunhofer encoder", "aud": "Adobe Audition 3.0's mp3PRO encoder", "mm": "Musicmatch Jukebox 10's mp3PRO plug-in"}[kind] } ({settings}) of a passage of the sample kit's {source_name}: {why}. "
                       f"MPEG-2 Layer III at {rate} Hz, {mode.lower()}, {len(audio)} frames.")
        manifest = {
            "description": description,
            "crosscheck": False,
            "encoder": encoder,
            "ffprobe_packets": [[o, n] for o, n in packets],
            "findings": codes,
            "statistics": statistics,
            "detected_encoder": {"name": stream["encoder"], "confidence": stream["encoderConfidence"]} if stream.get("encoder") else None,
        }
        modes = {(int.from_bytes(data[o : o + 4], "big") >> 6) & 3 for o, _ in audio}
        if len(modes) > 1:
            encoder["channel_mode_changes"] = True
        if {int.from_bytes(data[o : o + 4], "big") & 3 for o, _ in audio} != {0}:
            del encoder["emphasis"]
        ofl = external.guessenc_ofl(path)
        if ofl is not None:
            manifest["mp3guessenc_ofl"] = ofl
        if has_info:
            frame = next(n for n in report["root"]["children"][0]["children"] if n["name"] == "Frame")
            vbri = next(c for c in frame["children"] if c["name"] == "VBRI")
            fields = {}
            for c in vbri["children"]:
                if "value" in c and not c.get("children"):
                    fields[f"VBRI/{c['name']}"] = str(c["value"]) + (" bytes" if c["name"] == "TOC Entry Size" else "")
            manifest["vbr_header_fields"] = fields
        if any(n["name"] == "Enhancement" for n in report["root"]["children"][0]["children"]) or "mpeg-audio.mp3pro" in codes:
            manifest["enhancement"] = "mp3PRO"
        (OUT / f"{stem}.expected.json").write_text(json.dumps(manifest, indent=1, ensure_ascii=False) + "\n", encoding="utf-8", newline="\n")
        provenance = {
            "description": f"{ {"imp": "iMPload complete MP3pro 1.0 (Fraunhofer encoder)", "aud": "Adobe Audition 3.0 mp3PRO encoder", "mm": "Musicmatch Jukebox 10's mp3PRO encoder plug-in"}[kind] }, {settings}, on a 5 s passage ({START} s to {START + DURATION} s) of the generated source {source_name}.",
            "encoder": {"imp": IMPLOAD_ENCODER_PROVENANCE, "aud": AUDITION_ENCODER_PROVENANCE}[kind](settings) if from_impload else {
                "tool": "Musicmatch Jukebox 10 encoder plug-in (MP3Pro.out), run under Wine 9.0 by the project's own host program, as a black box",
                "version": "10.0.4033",
                "component": "MP3Pro.out",
                "component_sha256": PLUGIN_SHA256,
                "settings": settings,
                "resampler": "none: the source is 16-bit stereo at the plug-in's own input rate (44.1 or 48 kHz)",
            },
            "input": {
                "name": source_name,
                "sha256": source_sha,
                "generator": "sources/make_sources.py of the sample kit (written from nothing, reproducible byte for byte)",
                "passage": f"{START} s to {START + DURATION} s, cut with Python's wave module (the passage's own SHA-256 below)",
                "passage_sha256": hashlib.sha256(passage).hexdigest(),
            },
            "selected_for": why,
            "file": {"bytes": len(data), "sha256": hashlib.sha256(data).hexdigest()},
            "reproducible": False,
            "note": "The plug-in is Musicmatch's and is not redistributed; the file is committed as written and checked by its content.",
        }
        (OUT / f"{stem}.provenance.json").write_text(json.dumps(provenance, indent=1, ensure_ascii=False) + "\n", encoding="utf-8", newline="\n")
        print(stem, len(data), codes)


if __name__ == "__main__":
    main()
