# Fixtures in `dcc-studio`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

MPEG audio.

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `make_extension_fixtures.py`, `make_mpeg_fixtures.py`, `make_layer2_fixtures.py`, `make_layer3_fixtures.py`, `make_layer3_derived_fixtures.py`, `make_mp3pro_fixtures.py`, `mp3pro_elements.py`, `import_mp3pro_encodes.py`, `make_mp3_surround_fixtures.py`, `import_mp3hd_encodes.py`, `make_plusv_fixtures.py`, `plusv_blocks.py`, `make_vbr_fixtures.py`, `make_stats_fixtures.py`, `make_emphasis_fixtures.py`, `make_external_mpeg_fixtures.py`, `make_dcc_studio_fixtures.py`.

- Fixtures: 20.
- With a manifest: 20, of which without a description: 0.
- Without a manifest: 0.

Back to the [index of the folders](../README.md).

## Hand-built (15)

- [`built-bytes-removed.mpp`](built-bytes-removed.mpp): DCC-Studio; hand-built.
  - A .mpp with 100 bytes missing from its third record, which the next record cuts.
  - Alongside: [manifest](built-bytes-removed.expected.json), [report](built-bytes-removed.report.json), [decode golden](built-bytes-removed.decode.json).
- [`built-filling-not-zero.mpp`](built-filling-not-zero.mpp): DCC-Studio; hand-built.
  - A .mpp with a byte that is not zero in the filling of its third record.
  - Alongside: [manifest](built-filling-not-zero.expected.json), [report](built-filling-not-zero.report.json), [decode golden](built-filling-not-zero.decode.json).
- [`built-first-record-lost.mpp`](built-first-record-lost.mpp): DCC-Studio; hand-built.
  - A .mpp whose first frame header is damaged: the file is found by the records after it.
  - Alongside: [manifest](built-first-record-lost.expected.json), [report](built-first-record-lost.report.json), [decode golden](built-first-record-lost.decode.json).
- [`built-frame-cut.mpp`](built-frame-cut.mpp): DCC-Studio; hand-built.
  - A .mpp cut inside its last frame.
  - Alongside: [manifest](built-frame-cut.expected.json), [report](built-frame-cut.report.json), [decode golden](built-frame-cut.decode.json).
- [`built-padded-records.mpp`](built-padded-records.mpp): DCC-Studio; hand-built.
  - A 44.1 kHz .mpp whose frames keep their padding bit: a 420-byte frame fills its record, a 416-byte one is followed by four zero bytes.
  - Alongside: [manifest](built-padded-records.expected.json), [report](built-padded-records.report.json), [decode golden](built-padded-records.decode.json).
- [`built-padding-bit-set.mpp`](built-padding-bit-set.mpp): DCC-Studio; hand-built.
  - A 48 kHz .mpp whose second frame sets its padding bit, for which its record has no room.
  - Alongside: [manifest](built-padding-bit-set.expected.json), [report](built-padding-bit-set.report.json), [decode golden](built-padding-bit-set.decode.json).
- [`built-rate-change-44-48-44.mpp`](built-rate-change-44-48-44.mpp): DCC-Studio; hand-built.
  - A .mpp with three records at 44.1 kHz, three at 48 kHz and three at 44.1 kHz again.
  - Alongside: [manifest](built-rate-change-44-48-44.expected.json), [report](built-rate-change-44-48-44.report.json), [decode golden](built-rate-change-44-48-44.decode.json).
- [`built-rate-change-48-32.mpp`](built-rate-change-48-32.mpp): DCC-Studio; hand-built.
  - A .mpp with three records at 48 kHz and then three at 32 kHz.
  - Alongside: [manifest](built-rate-change-48-32.expected.json), [report](built-rate-change-48-32.report.json), [decode golden](built-rate-change-48-32.decode.json).
- [`built-rate-mismatch.mpp`](built-rate-mismatch.mpp): DCC-Studio; hand-built.
  - A .mpp whose rate field states 48 kHz while its frames are at 44.1 kHz.
  - Alongside: [manifest](built-rate-mismatch.expected.json), [report](built-rate-mismatch.report.json), [decode golden](built-rate-mismatch.decode.json).
- [`built-record-cut.mpp`](built-record-cut.mpp): DCC-Studio; hand-built.
  - A .mpp cut two bytes short of its last record, after the whole frame: read as cut, since bytes lost inside the frame look the same.
  - Alongside: [manifest](built-record-cut.expected.json), [report](built-record-cut.report.json), [decode golden](built-record-cut.decode.json).
- [`built-record-short.mpp`](built-record-short.mpp): DCC-Studio; hand-built.
  - A .mpp with 3 bytes missing from its third record, which the next record cuts short.
  - Alongside: [manifest](built-record-short.expected.json), [report](built-record-short.report.json), [decode golden](built-record-short.decode.json).
- [`built-sync-lost.mpp`](built-sync-lost.mpp): DCC-Studio; hand-built.
  - A .mpp whose fourth frame header is damaged: sync is lost for that record.
  - Alongside: [manifest](built-sync-lost.expected.json), [report](built-sync-lost.report.json), [decode golden](built-sync-lost.decode.json).
- [`built-tagged.mpp`](built-tagged.mpp): DCC-Studio; hand-built.
  - A .mpp between an ID3v2 and an ID3v1 tag.
  - Alongside: [manifest](built-tagged.expected.json), [report](built-tagged.report.json), [decode golden](built-tagged.decode.json).
- [`built-trailing.mpp`](built-trailing.mpp): DCC-Studio; hand-built.
  - A .mpp with eight bytes of text after its last record.
  - Alongside: [manifest](built-trailing.expected.json), [report](built-trailing.report.json), [decode golden](built-trailing.decode.json).
- [`built-two-records.mpp`](built-two-records.mpp): DCC-Studio; hand-built.
  - The first two records of a .mpp: a file as short as this is still found.
  - Alongside: [manifest](built-two-records.expected.json), [report](built-two-records.report.json), [decode golden](built-two-records.decode.json).

## Written by an encoder (5)

- [`external-cro2-32k.mpp`](external-cro2-32k.mpp): DCC-Studio; encoder: CrO2 0.5.0 -s (crate SHA-256 ee4aaa464428542789383391867d5c60a45461db13c663d3ae64c29a30aa894f).
  - CrO2 0.5.0 -s on 0.5 s of tones with noise bursts, 32000 Hz, 2 channels: the .mpp it writes for DCC-Studio.
  - Alongside: [manifest](external-cro2-32k.expected.json), [report](external-cro2-32k.report.json), [decode golden](external-cro2-32k.decode.json).
- [`external-cro2-44k.mpp`](external-cro2-44k.mpp): DCC-Studio; encoder: CrO2 0.5.0 -s (crate SHA-256 ee4aaa464428542789383391867d5c60a45461db13c663d3ae64c29a30aa894f).
  - CrO2 0.5.0 -s on 0.5 s of tones with noise bursts, 44100 Hz, 2 channels: the .mpp it writes for DCC-Studio.
  - Alongside: [manifest](external-cro2-44k.expected.json), [report](external-cro2-44k.report.json), [decode golden](external-cro2-44k.decode.json).
- [`external-cro2-48k.mpp`](external-cro2-48k.mpp): DCC-Studio; encoder: CrO2 0.5.0 -s (crate SHA-256 ee4aaa464428542789383391867d5c60a45461db13c663d3ae64c29a30aa894f).
  - CrO2 0.5.0 -s on 0.5 s of tones with noise bursts, 48000 Hz, 2 channels: the .mpp it writes for DCC-Studio.
  - Alongside: [manifest](external-cro2-48k.expected.json), [report](external-cro2-48k.report.json), [decode golden](external-cro2-48k.decode.json).
- [`external-cro2-mixed.mpp`](external-cro2-mixed.mpp): DCC-Studio; encoder: CrO2 0.5.0 -m x (crate SHA-256 ee4aaa464428542789383391867d5c60a45461db13c663d3ae64c29a30aa894f).
  - The .mp1 that CrO2 0.5.0 -m x writes for 0.5 s of tones with noise bursts, 44100 Hz, stereo and joint stereo frames, in records of 420 bytes: no .mpp is written in this mode.
  - Alongside: [manifest](external-cro2-mixed.expected.json), [report](external-cro2-mixed.report.json), [decode golden](external-cro2-mixed.decode.json).
- [`external-cro2-mono.mpp`](external-cro2-mono.mpp): DCC-Studio; encoder: CrO2 0.5.0 -m m (crate SHA-256 ee4aaa464428542789383391867d5c60a45461db13c663d3ae64c29a30aa894f).
  - The .mp1 that CrO2 0.5.0 -m m writes for 0.5 s of tones with noise bursts, 44100 Hz, single channel frames, in records of 420 bytes: no .mpp is written in this mode.
  - Alongside: [manifest](external-cro2-mono.expected.json), [report](external-cro2-mono.report.json), [decode golden](external-cro2-mono.decode.json).

## Other files

JSON files that belong to no fixture of this folder:

- [`golden-changes.json`](golden-changes.json)
