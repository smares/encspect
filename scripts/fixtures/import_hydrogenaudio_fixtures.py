#!/usr/bin/env python3
"""Copies the chosen files of the HydrogenAudio decoder test packs into tests/fixtures/<format>/hydrogenaudio and writes their manifests and
provenance records.

The packs' test files are MIT-licensed, as their author states in reply #45 of STATEMENT; the copyright holder is HydrogenAudio. Only files
whose case no other fixture covers are taken, each pinned by SHA-256. The packs are not committed and CI does not have them: run this with the
folder that holds the unpacked packs, or with --manifests-only to write the manifests again from the committed files.

  python3 scripts/fixtures/import_hydrogenaudio_fixtures.py <folder with the unpacked packs>
  python3 scripts/fixtures/import_hydrogenaudio_fixtures.py --manifests-only

A manifest is worked out by the format's model (flac_model and the like), never from the analyzer's report. The MP4 files, which no model reads whole, take
their boxes and access units from make_external_mp4_fixtures (boxes, tables), and their streams from the table below."""

import hashlib
import json
import pathlib
import shutil
import sys
import joint_stereo

ROOT = pathlib.Path(__file__).resolve().parents[2] / "tests" / "fixtures"
STATEMENT = "https://hydrogenaudio.org/index.php/topic,130307.msg1093627.html#msg1093627"
AUTHOR = "the author of the HydrogenAudio decoder test packs"
HOLDER = "HydrogenAudio"
PACKS = {
    "flac": "FLAC", "alac": "ALAC", "monkeys-audio": "Monkey's Audio", "wavpack": "WavPack", "wav": "WAV", "aiff": "AIFF",
    "vorbis": "Vorbis", "opus": "Opus", "aac": "AAC",
}
AAC_WRITER = "src.hydrogenaudio.org AAC test generator"
VORBIS_WRITER = "src.hydrogenaudio.org vorbis test generator"
OPUS_WRITER = "src.hydrogenaudio.org opus test generator"
# What the analyzer names from the streams of these AAC files (the FDK AAC encoder's traits); the packs state no encoder.
FDK_AAC = {"name": "Fraunhofer FDK AAC encoder (fdk-aac)", "confidence": "Medium"}

# name: (fixtures folder, pack, SHA-256, the case the file adds, what a model cannot work out)
FILES = {}


def add(folder, pack, name, sha256, description, **extra):
    FILES[name] = (folder, pack, sha256, description, extra)


add("flac", "flac", "01_bitdepth-17bit.flac",
    "6ccc0866f9f8cae3004244ab8c4b8f4ba432cb011a0356810133d514a43ece99",
    "17 bits per sample, a depth between those of the other FLAC fixtures; the frame headers cannot code it, so it is STREAMINFO's.")
add("flac", "flac", "03_channels-7ch.flac",
    "ea85148b56a709a3a244e19ff86d6909fe1616a9cc6e7e14e85b6599c38cc60f",
    "Seven channels (the 6.1 assignment of RFC 9639), a channel count the other FLAC fixtures lack.")
add("flac", "flac", "09_invalid-partition_equal_to_order.flac",
    "2b425d61ac881613b47f31ad9f7efef1eb546823f0e10077410502c8390748e5",
    "Residuals whose partition order makes the first partition no larger than the predictor order, leaving it empty: decoded as flac and FFmpeg do, with flac.partition-order-too-high.")
add("alac", "alac", "03_channels-5ch.m4a",
    "7406aa6b6085b52a24e512b72715f22ac0473e4034c766294efe25c2c9fb1522",
    "Five channels in the ALAC 5.0 layout, in a channel layout box after the cookie.",
    layout=["front center", "front left", "front right", "back left", "back right"])
add("alac", "alac", "03_channels-7ch.m4a",
    "7874e51e6e9a571d94f7f6c078dc6c9329c62063b95b11bc301a1f92ff514d58",
    "Seven channels in the ALAC 6.1 layout, in a channel layout box after the cookie.",
    layout=["front center", "front left", "front right", "side left", "side right", "back center", "LFE"])
add("monkeys-audio", "monkeys-audio", "02_bitdepth-20bit_c2000.ape",
    "3e0cb679cf936df923e713803baa0169579b09feccfe114eb9c345ec0dd85829",
    "20-bit audio in 24-bit samples, stated by the valid bits of a WAVEFORMATEXTENSIBLE header that the file stores; the analyzer reports 24 bits.")
add("monkeys-audio", "monkeys-audio", "04_channels-32ch.ape",
    "195f539318ae77ae85608c1dde60edf1e9bc8e3a34bcca06c35b6a1667cabd66",
    "32 channels, the most the format allows.")
add("wavpack", "wavpack", "02_bitdepth-12bit.wv",
    "a56129e8d948dd4c1c2a88a0e282e55fabf28af0b88caf72d94d499438f41957",
    "12 bits per sample.")
add("wavpack", "wavpack", "04_channels-12ch_no_mask.wv",
    "77b1b7f055a6b957fd4bc2199ebd6bf1e328aec25a92eae0f69347e56367b15a",
    "Twelve channels without a channel mask.")
add("wav", "wav", "02_extensible-alaw_subformat.wav",
    "bfea8cc7f96e38ffbd0f07d8f7062f59959fc9148529e04d8911cae10da52521",
    "A-law named by the sub-format of an extensible format chunk.")
add("wav", "wav", "02_extensible-pcm16_18ch_mask_3ffff.wav",
    "a14f190aca8a53f3838cff35e49b2f54591301fb8195b36b1336997a04b404d7",
    "18 channels with a channel mask that sets all 18 defined speaker positions.")
add("aiff", "aiff", "01_valid-pcm01_1ch_odd_bits.aif",
    "ec8edb418e619f5be0518c72ccfdcc6b37478c7ea5201c2cea01a9ca2dc4cdfd",
    "A sample size of 1 bit, the smallest AIFF allows.")
add("aiff", "aiff", "04_layout-comm_after_ssnd.aif",
    "2863ea6804bca3423d04bd7a85594b5a136c973da5f7da255f1d693a8eb34aaa",
    "The Common Chunk after the Sound Data Chunk in a plain AIFF file.")
add("aiff", "aiff", "05_damaged-aiff_with_aifc_style_comm.aif",
    "40af62d8c8c1e5128e0ad8eb08d26bfa98a8ea122413bd53a4b9c09722ec54e3",
    "An AIFF file (not AIFF-C) whose Common Chunk goes on with a compression type and name, as AIFF-C's does.")
add("ogg", "vorbis", "03_channels-3_0_l_c_r.ogg",
    "0d8fba34f0db7fbb1d993b666e55c3d8b83921b4330dd89d164249a5529f336f",
    "Vorbis with three channels (left, center, right).",
    encoder={"name": "libvorbis 1.3.7", "confidence": "High"}, writer={"name": VORBIS_WRITER, "confidence": "Low"})
add("ogg", "vorbis", "03_channels-6_1.ogg",
    "c8e64ac2f54621107848ae7bc5f3b641ed51e5ee73cc0db973d31a3e5620ad92",
    "Vorbis with seven channels, the 6.1 order of the Vorbis I specification.",
    encoder={"name": "libvorbis 1.3.7", "confidence": "High"}, writer={"name": VORBIS_WRITER, "confidence": "Low"})
add("ogg", "vorbis", "03_channels-7_1.ogg",
    "cc0e0a09eef3088dd6ef78e6cc816b519e79310112de5953cfa26492859dcdc3",
    "Vorbis with eight channels, the 7.1 order of the Vorbis I specification.",
    encoder={"name": "libvorbis 1.3.7", "confidence": "High"}, writer={"name": VORBIS_WRITER, "confidence": "Low"})
add("ogg", "vorbis", "07_invalid-identification_header_only.ogg",
    "f2b5c43cc3e5943a614a727899ef512e629d54876a81d20008d66cb3ab2511af",
    "A Vorbis stream that ends after its identification header.",
    findings=[("vorbis.header-missing", ""), ("vorbis.no-audio", "")])
add("ogg", "opus", "07_channels-4_0_quad.opus",
    "1a4cbda40cf8b71f6b42b18d0e4eeadd8f488dc8acd110b77cf1957ea25cf171",
    "Opus with four channels in channel mapping family 1 (quadraphonic).",
    encoder={"name": "libopus 1.6.1", "confidence": "Medium"}, writer={"name": OPUS_WRITER, "confidence": "Low"})
add("ogg", "opus", "07_channels-7_1.opus",
    "fbb5ca2779f2e4726260ed31cd6931f3a7aea4ff83696ff76adfe43f8f209a8e",
    "Opus with eight channels in channel mapping family 1 (7.1).",
    encoder={"name": "libopus 1.6.1", "confidence": "Medium"}, writer={"name": OPUS_WRITER, "confidence": "Low"})
add("ogg", "opus", "11_invalid-opushead_only.opus",
    "e449ce78779113f50608ee29284ea85258ac64a2859db3f1f8461b6067cfc18c",
    "An Opus stream that ends after its identification header.",
    findings=[("opus.tags-missing", ""), ("opus.no-audio", "")])
add("aac", "aac", "01_lc-rate_escape_37800.m4a",
    "6d54c84bce73d5d0183645ec9667bce73ec8d5a4a950252598d9ac23fd54451f",
    "Coded AAC audio in MP4 at 37,800 Hz, a rate no sampling frequency index stands for: the AudioSpecificConfig states it by the escape value, and the band tables are those of the range the rate falls in.",
    rate=37800, mode="Mono", layout=["front center"], writer=AAC_WRITER)
add("aac", "aac", "09_channels-4_0.m4a",
    "b2f95f07cb9bc0128f22e7cd16d18b6138ea36676c08ecf1843e655f022b9876",
    "AAC with channel configuration 4 (center, left and right front, back center).",
    rate=48000, mode="4.0", layout=["front center", "front left", "front right", "back center"], encoder=FDK_AAC, writer=AAC_WRITER)
add("aac", "aac", "09_channels-7_1_front_wide.m4a",
    "50e50b80a3bcc04eaf73f9499bda419b74ac524526ab18a146678af1cd41dbeb",
    "AAC with channel configuration 7, whose two front pairs are front left and right of center and front left and right.",
    rate=48000, mode="7.1", layout=["front center", "front left of center", "front right of center", "front left", "front right", "back left", "back right", "LFE"], encoder=FDK_AAC, writer=AAC_WRITER)
add("mp4", "aac", "11_container-no_ftyp.m4a",
    "6597493e969f9f8f85b7b5b31e3f115f4615d1ac5d48cd869adcf0dac0e3d23f",
    "An MP4 file without a file type box.",
    rate=44100, encoder=FDK_AAC, mode="Stereo", layout=["front left", "front right"])
add("mp4", "aac", "11_container-chapter_text_track.m4a",
    "7dec4bb1c2b1cce9c6c5c8401e993cbafa2ab391d8defc4652704c183aa34901",
    "A chpl box whose four chapter starts are all 0, beside a QuickTime text track that holds the real times (0 to 0.75 s in steps of 0.25 s), which Encspect does not read.",
    rate=44100, encoder=FDK_AAC, mode="Stereo", layout=["front left", "front right"])
add("mp4", "aac", "11_container-mp4a_rate_field_0_at_96000.m4a",
    "605f8c32ac66e4b609b74550fc90bbe28800548d75339b3b350587b49e926d30",
    "96,000 Hz, which the 16.16 rate field of the mp4a sample entry cannot hold: the field is 0.",
    rate=96000, encoder=FDK_AAC, mode="Stereo", layout=["front left", "front right"])
add("mp4", "aac", "14_damaged-zero_size_frames.m4a",
    "5b639620af9594da073d1744741c089c1318876bec843ae14827cab77d97d860",
    "Two samples of the sample table have a size of 0 bytes.",
    rate=44100, encoder=FDK_AAC, mode="Stereo", layout=["front left", "front right"], findings=[("mp4.empty-samples", "2 samples")])


# The tool each file names as what wrote it (a vendor string, an encoding tool or a version); the others state none.
NAMED_ENCODERS = {
    "01_bitdepth-17bit.flac": "src.hydrogenaudio.org test writer",
    "03_channels-7ch.flac": "src.hydrogenaudio.org test writer",
    "09_invalid-partition_equal_to_order.flac": "src.hydrogenaudio.org test writer",
    "02_bitdepth-20bit_c2000.ape": "Monkey's Audio 13.72",
    "04_channels-32ch.ape": "Monkey's Audio 13.72",
    "03_channels-3_0_l_c_r.ogg": "libvorbis 1.3.7",
    "03_channels-6_1.ogg": "libvorbis 1.3.7",
    "03_channels-7_1.ogg": "libvorbis 1.3.7",
    "07_channels-4_0_quad.opus": "libopus 1.6.1",
    "07_channels-7_1.opus": "libopus 1.6.1",
    "01_lc-rate_escape_37800.m4a": AAC_WRITER,
    "09_channels-4_0.m4a": AAC_WRITER,
    "09_channels-7_1_front_wide.m4a": AAC_WRITER,
}

# Files whose report golden would be megabytes long with its frames: the golden leaves them out ("golden_hides", docs/development.md).
HIDDEN_FRAMES = {
    "09_channels-4_0.m4a", "09_channels-7_1_front_wide.m4a", "11_container-no_ftyp.m4a", "11_container-chapter_text_track.m4a",
    "11_container-mp4a_rate_field_0_at_96000.m4a", "14_damaged-zero_size_frames.m4a", "03_channels-7ch.flac", "03_channels-6_1.ogg", "03_channels-7_1.ogg",
    "07_channels-7_1.opus",
}


def sha256_of(data):
    return hashlib.sha256(data).hexdigest()


def ape_manifest(data):
    import monkeys_audio_model as m
    a = m.parse(data)
    n = len(a.frames)
    samples = (a.total_frames - 1) * a.blocks_per_frame + a.final_blocks
    decode = {"status": "decoded", "checked": n, "failed": 0, "samples": samples, "pcm_samples": samples, "findings": []}
    result = m.manifest(data, a, m.regions_of(data, a), {}, [], None, decode, stored_crcs=n)
    del result["encoder"]
    return result


def ogg_manifest(data, name, spec):
    import make_ogg_fixtures as hand
    import make_vorbis_opus_fixtures  # noqa: F401, adds Vorbis and Opus to the codecs expect_stream reads
    import ogg_model as m
    pages, end = m.read_pages(data)
    if end != len(data):
        raise SystemExit(f"{name}: the pages end at {end} of {len(data)} bytes")
    records = []
    for p in pages:
        computed = m.ogg_crc(data[p["offset"]:p["offset"] + 22] + bytes(4) + data[p["offset"] + 26:p["offset"] + p["length"]])
        records.append({"name": "Page", "offset": p["offset"], "length": p["length"], "serial": p["serial"], "sequence": p["sequence"],
                        "granule": p["granule"], "flags": p["flags"], "crc_ok": computed == p["crc"]})
    codec = "Vorbis" if data[pages[0]["body"]:pages[0]["body"] + 7] == b"\x01vorbis" else "Opus"
    entry, info = hand.expect_stream(data, records, {"serial": pages[0]["serial"], "link": 1, "codec": codec, "analyzed": True, "lost": set(),
                                                     "extra_headers": 0, "encoder": spec.get("encoder"), "writer": spec.get("writer")})
    entry.pop("model_findings", None)
    if info:
        for key in ("encoder", "writer"):
            if spec.get(key):
                info[key], info[f"{key}_confidence"] = spec[key]["name"], spec[key]["confidence"]
    return {"length": len(data), "regions": [{"name": "Ogg", "offset": 0, "length": len(data)}], "pages": records, "streams": [entry],
            "stream_infos": [info] if info else [], "findings": [{"code": code, "contains": text} for code, text in spec.get("findings", [])]}


def mp4_manifest(path, spec):
    import make_external_mp4_fixtures as mp4
    # The chapter track's reference sits in a track reference box, which that script's own files do not have.
    mp4.CONTAINERS = type(mp4.CONTAINERS)([*mp4.CONTAINERS, "tref"])
    boxes, tables = mp4.boxes, mp4.tables
    data = path.read_bytes()
    units = [[offset, size] for offset, size in tables(data)[0] if size > 0]
    rate, layout, mode = spec["rate"], spec["layout"], spec["mode"]
    stream = {"codec": "AAC LC", "sample_rate": rate, "channels": len(layout), "channel_mode": mode, "channel_layout": layout,
              "samples": spec.get("samples", len(units) * 1024), "is_vbr": True}
    if "encoder" in spec:
        stream["encoder"] = [spec["encoder"]["name"], spec["encoder"]["confidence"]]
    if "writer" in spec:
        stream["writer"] = [spec["writer"], "Low"]
    return {"length": len(data), "format": "MP4", "boxes": boxes(data), "streams": [stream], "units": units, "fields": {},
            "findings": [list(f) for f in spec.get("findings", [])]}


def manifest_for(path, folder, description, extra):
    data = path.read_bytes()
    kind = folder.split("/")[0]
    if kind == "flac":
        import flac_model
        result = flac_model.manifest(data, 0, len(data), {"regions": [{"name": "FLAC", "offset": 0, "length": len(data)}]})
    elif kind == "alac":
        import alac_model
        result = alac_model.manifest(data, "mp4")
        # The model reads the layout inside the cookie's box; these files state it in a "chan" box after it.
        for info in result["stream_infos"]:
            info["layout"] = extra["layout"]
    elif kind == "monkeys-audio":
        result = ape_manifest(data)
    elif kind == "wavpack":
        import wavpack_model
        result = wavpack_model.manifest(data, 0, len(data), {"regions": [{"name": "WavPack", "offset": 0, "length": len(data)}], "findings": []})
    elif kind == "wav":
        import wav_model
        result = wav_model.manifest(data)
        result["findings"] = []
    elif kind == "aiff":
        import aiff_model
        result = aiff_model.manifest(data)
        result["findings"] = []
    elif kind == "ogg":
        result = ogg_manifest(data, path.name, extra)
    else:
        result = mp4_manifest(path, extra)
    return {"description": description, **{k: v for k, v in result.items() if k != "description"}}


def main(arguments):
    only_manifests = arguments == ["--manifests-only"]
    if not only_manifests and len(arguments) != 1:
        sys.exit(__doc__)
    found = {}
    if not only_manifests:
        for path in pathlib.Path(arguments[0]).rglob("*"):
            if path.name in FILES and path.is_file():
                found.setdefault(path.name, []).append(path)
    for name, (folder, pack, sha256, description, extra) in FILES.items():
        directory = ROOT / folder / "hydrogenaudio"
        target = directory / name
        if not only_manifests:
            # Packs share file names (the Vorbis and Opus packs), but not names with extensions; the digest picks among copies.
            sources = [p for p in found.get(name, []) if sha256_of(p.read_bytes()) == sha256]
            if not sources:
                sys.exit(f"{name}: no file with SHA-256 {sha256} under {arguments[0]}")
            directory.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(sources[0], target)
        data = target.read_bytes()
        if sha256_of(data) != sha256:
            sys.exit(f"{target}: its SHA-256 is not the pinned one")
        stem = target.with_suffix("")
        manifest = manifest_for(target, folder, description, extra)
        if name in HIDDEN_FRAMES:
            manifest["golden_hides"] = ["frames"]
        pathlib.Path(f"{stem}.expected.json").write_text(json.dumps(joint_stereo.apply(target, manifest), indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
        record = {
            "description": description,
            "bytes": len(data),
            "sha256": sha256,
            "reproducible": False,
            "note": "A file of a HydrogenAudio decoder test pack, committed byte for byte under its pack file name.",
            "encoder": NAMED_ENCODERS.get(name, "not stated"),
            "tool": "scripts/fixtures/import_hydrogenaudio_fixtures.py",
            "pack": f"HydrogenAudio {PACKS[pack]} decoder test pack",
            "test": target.stem,
            "author": AUTHOR,
            "license": "MIT",
            "licenseStatement": f"{AUTHOR}, reply #45 of {STATEMENT}",
            "copyrightHolder": HOLDER,
            "copyrightNotice": "Copyright (c) 2026 HydrogenAudio",
            "copyrightHolderSource": "the footer of HydrogenAudio's decoder results page: \"Copyright HydrogenAudio 2026, All Rights Reserved.\"",
        }
        pathlib.Path(f"{stem}.provenance.json").write_text(json.dumps(record, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
        print(f"{folder}/hydrogenaudio/{name}: {len(data)} bytes")


if __name__ == "__main__":
    sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
    main(sys.argv[1:])
