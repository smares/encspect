# Fixtures in `aac/latm`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

MP4 and AAC.

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `make_mp4_fixtures.py`, `aac_block_fixtures.py`, `aac_latm_fixtures.py`, `make_protection_fixtures.py`, `make_external_aac_fixtures.py`, `make_external_protection_fixtures.py`, `make_external_mp4_fixtures.py`, `make_external_mpeg_in_mp4_fixtures.py`, `make_ffmpeg91_aac_fixtures.py`, `import_macos_aac_fixtures.py`, `import_windows_aac_fixtures.py`.

- Fixtures: 14.
- With a manifest: 14, of which without a description: 0.
- Without a manifest: 0.

Parent folder: [`aac`](../README.md).

Back to the [index of the folders](../../README.md).

## Written by an encoder (2)

- [`external-ffmpeg-he-v2.loas`](external-ffmpeg-he-v2.loas): LOAS; encoder-written (name prefix), tool not recorded in the manifest.
  - FFmpeg 8.0.1's stream copy of fdkaac-he-v2-hierarchical.m4a into LOAS: ffmpeg -i fdkaac-he-v2-hierarchical.m4a -c copy -bitexact -f latm.
  - Alongside: [manifest](external-ffmpeg-he-v2.expected.json), [report](external-ffmpeg-he-v2.report.json).
- [`external-ffmpeg-lc.loas`](external-ffmpeg-lc.loas): LOAS; encoder-written (name prefix), tool not recorded in the manifest.
  - FFmpeg 8.0.1's stream copy of fdkaac-lc.m4a into LOAS: ffmpeg -i fdkaac-lc.m4a -c copy -bitexact -f latm.
  - Alongside: [manifest](external-ffmpeg-lc.expected.json), [report](external-ffmpeg-lc.report.json).

## Origin not recorded (12)

- [`chunks.loas`](chunks.loas): LOAS; origin not recorded.
  - Four frames, then one whose StreamMuxConfig sends access units in chunks, then two more.
  - Alongside: [manifest](chunks.expected.json), [report](chunks.report.json).
- [`config-change.loas`](config-change.loas): LOAS; origin not recorded.
  - Four frames of AAC LC, then the StreamMuxConfig of another configuration, and bytes after the last frame.
  - Alongside: [manifest](config-change.expected.json), [report](config-change.report.json).
- [`damaged.loas`](damaged.loas): LOAS; origin not recorded.
  - Seven bytes of junk between frames, three bytes after a frame's payload, a payload length past its frame, a StreamMuxConfig with the reserved audioMuxVersionA 1 and a last frame that is cut.
  - Alongside: [manifest](damaged.expected.json), [report](damaged.report.json).
- [`eld.loas`](eld.loas): LOAS; origin not recorded.
  - Six access units of ER AAC ELD with low delay MPEG Surround from xaac-eld-v2-48-512.m4a in LOAS.
  - Alongside: [manifest](eld.expected.json), [report](eld.report.json).
- [`fixed-length.loas`](fixed-length.loas): LOAS; origin not recorded.
  - Frame length type 1: one access unit four times, its length stated in the StreamMuxConfig.
  - Alongside: [manifest](fixed-length.expected.json), [report](fixed-length.report.json).
- [`he-v2.loas`](he-v2.loas): LOAS; origin not recorded.
  - Eight access units of HE-AAC v2 with hierarchical signaling from fdkaac-he-v2-hierarchical.m4a in LOAS.
  - Alongside: [manifest](he-v2.expected.json), [report](he-v2.report.json).
- [`lc.loas`](lc.loas): LOAS; origin not recorded.
  - Eight access units of AAC LC from fdkaac-lc.m4a in LOAS, the StreamMuxConfig in every fourth frame.
  - Alongside: [manifest](lc.expected.json), [report](lc.report.json).
- [`no-configuration.loas`](no-configuration.loas): LOAS; origin not recorded.
  - Eighteen frames, each with useSameStreamMux 1.
  - Alongside: [manifest](no-configuration.expected.json), [report](no-configuration.report.json).
- [`starts-mid-stream.loas`](starts-mid-stream.loas): LOAS; origin not recorded.
  - Five bytes of junk, two frames before the first StreamMuxConfig and four with it.
  - Alongside: [manifest](starts-mid-stream.expected.json), [report](starts-mid-stream.report.json).
- [`two-programs.loas`](two-programs.loas): LOAS; origin not recorded.
  - Two programs with the same configuration and payloads; the first is the stream.
  - Alongside: [manifest](two-programs.expected.json), [report](two-programs.report.json).
- [`usac.loas`](usac.loas): LOAS; origin not recorded.
  - Six access units of Extended HE-AAC from xaac-fd-mono.m4a in LOAS: a long configuration whose end the parser has to find.
  - Alongside: [manifest](usac.expected.json), [report](usac.report.json).
- [`version-1-subframes.loas`](version-1-subframes.loas): LOAS; origin not recorded.
  - audioMuxVersion 1 with a stated configuration length and fill bits, two subframes, 12 bits of other data and a CRC.
  - Alongside: [manifest](version-1-subframes.expected.json), [report](version-1-subframes.report.json).
