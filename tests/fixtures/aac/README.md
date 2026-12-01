# Fixtures in `aac`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

MP4 and AAC.

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `make_mp4_fixtures.py`, `aac_block_fixtures.py`, `make_protection_fixtures.py`, `make_external_aac_fixtures.py`, `make_external_protection_fixtures.py`, `make_external_mp4_fixtures.py`, `make_external_mpeg_in_mp4_fixtures.py`, `import_macos_aac_fixtures.py`.

- Fixtures: 57.
- With a manifest: 57, of which without a description: 0.
- Without a manifest: 0.

Subfolders: [`adts`](adts/README.md), [`apple`](apple/README.md), [`sample-kit`](sample-kit/README.md).

Back to the [index of the folders](../README.md).

## Written by an encoder (57)

- [`apple-aace-m4a-cbr-mono44.m4a`](apple-aace-m4a-cbr-mono44.m4a): MP4; encoder: `afconvert -f m4af -d aace -s 0 -b 32000 pcm/mono44.wav {out}`.
  - afconvert -f m4af -d aace -s 0 -b 32000 pcm/mono44.wav {out} on the deterministic signal of wma_signals.py (pcm/mono44.wav).
  - Alongside: [manifest](apple-aace-m4a-cbr-mono44.expected.json), [report](apple-aace-m4a-cbr-mono44.report.json), [decode golden](apple-aace-m4a-cbr-mono44.decode.json), [provenance](apple-aace-m4a-cbr-mono44.provenance.json).
- [`apple-aacl-m4a-cbr-mono44.m4a`](apple-aacl-m4a-cbr-mono44.m4a): MP4; encoder: `afconvert -f m4af -d aacl -s 0 -b 32000 pcm/mono44.wav {out}`.
  - afconvert -f m4af -d aacl -s 0 -b 32000 pcm/mono44.wav {out} on the deterministic signal of wma_signals.py (pcm/mono44.wav).
  - Alongside: [manifest](apple-aacl-m4a-cbr-mono44.expected.json), [report](apple-aacl-m4a-cbr-mono44.report.json), [decode golden](apple-aacl-m4a-cbr-mono44.decode.json), [provenance](apple-aacl-m4a-cbr-mono44.provenance.json).
- [`apple-he-m4a-cbr-mono44.m4a`](apple-he-m4a-cbr-mono44.m4a): MP4; encoder: `afconvert -f m4af -d aach -s 0 -b 32000 pcm/mono44h.wav {out}`.
  - afconvert -f m4af -d aach -s 0 -b 32000 pcm/mono44h.wav {out} on the deterministic signal of wma_signals.py (pcm/mono44h.wav).
  - Alongside: [manifest](apple-he-m4a-cbr-mono44.expected.json), [report](apple-he-m4a-cbr-mono44.report.json), [decode golden](apple-he-m4a-cbr-mono44.decode.json), [provenance](apple-he-m4a-cbr-mono44.provenance.json).
- [`apple-he-m4a-cbr-st44.m4a`](apple-he-m4a-cbr-st44.m4a): MP4; encoder: `afconvert -f m4af -d aach -s 0 -b 64000 pcm/st44h.wav {out}`.
  - afconvert -f m4af -d aach -s 0 -b 64000 pcm/st44h.wav {out} on the deterministic signal of wma_signals.py (pcm/st44h.wav).
  - Alongside: [manifest](apple-he-m4a-cbr-st44.expected.json), [report](apple-he-m4a-cbr-st44.report.json), [decode golden](apple-he-m4a-cbr-st44.decode.json), [provenance](apple-he-m4a-cbr-st44.provenance.json).
- [`apple-hev2-adts-cbr-st44.aac`](apple-hev2-adts-cbr-st44.aac): AAC; encoder: `afconvert -f adts -d aacp -s 0 -b 32000 pcm/st44h.wav {out}`.
  - afconvert -f adts -d aacp -s 0 -b 32000 pcm/st44h.wav {out} on the deterministic signal of wma_signals.py (pcm/st44h.wav).
  - Alongside: [manifest](apple-hev2-adts-cbr-st44.expected.json), [report](apple-hev2-adts-cbr-st44.report.json), [decode golden](apple-hev2-adts-cbr-st44.decode.json), [provenance](apple-hev2-adts-cbr-st44.provenance.json).
- [`apple-hev2-m4a-cbr-st44.m4a`](apple-hev2-m4a-cbr-st44.m4a): MP4; encoder: `afconvert -f m4af -d aacp -s 0 -b 32000 pcm/st44h.wav {out}`.
  - afconvert -f m4af -d aacp -s 0 -b 32000 pcm/st44h.wav {out} on the deterministic signal of wma_signals.py (pcm/st44h.wav).
  - Alongside: [manifest](apple-hev2-m4a-cbr-st44.expected.json), [report](apple-hev2-m4a-cbr-st44.report.json), [decode golden](apple-hev2-m4a-cbr-st44.decode.json), [provenance](apple-hev2-m4a-cbr-st44.provenance.json).
- [`apple-lc-adts-cbr-st44.aac`](apple-lc-adts-cbr-st44.aac): AAC; encoder: `afconvert -f adts -d aac -s 0 -b 128000 pcm/st44.wav {out}`.
  - afconvert -f adts -d aac -s 0 -b 128000 pcm/st44.wav {out} on the deterministic signal of wma_signals.py (pcm/st44.wav).
  - Alongside: [manifest](apple-lc-adts-cbr-st44.expected.json), [report](apple-lc-adts-cbr-st44.report.json), [decode golden](apple-lc-adts-cbr-st44.decode.json), [provenance](apple-lc-adts-cbr-st44.provenance.json).
- [`apple-lc-m4a-cbr-st44.m4a`](apple-lc-m4a-cbr-st44.m4a): MP4; encoder: `afconvert -f m4af -d aac -s 0 -b 128000 pcm/st44.wav {out}`.
  - afconvert -f m4af -d aac -s 0 -b 128000 pcm/st44.wav {out} on the deterministic signal of wma_signals.py (pcm/st44.wav).
  - Alongside: [manifest](apple-lc-m4a-cbr-st44.expected.json), [report](apple-lc-m4a-cbr-st44.report.json), [decode golden](apple-lc-m4a-cbr-st44.decode.json), [provenance](apple-lc-m4a-cbr-st44.provenance.json).
- [`exhale.m4a`](exhale.m4a): MP4; encoder: `{exhale} 3 {in} {out}`.
  - {exhale} 3 {in} {out} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](exhale.expected.json), [report](exhale.report.json).
- [`exhale-sbr.m4a`](exhale-sbr.m4a): MP4; encoder: `{exhale} b {in} {out}`.
  - {exhale} b {in} {out} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](exhale-sbr.expected.json), [report](exhale-sbr.report.json).
- [`faac.m4a`](faac.m4a): MP4; encoder: `faac -o {out} {in}`.
  - faac -o {out} {in} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](faac.expected.json), [report](faac.report.json), [decode golden](faac.decode.json).
- [`faac-1.31.1.m4a`](faac-1.31.1.m4a): MP4; encoder: `{faac 1.31.1} -o {out} {in}`.
  - {faac 1.31.1} -o {out} {in} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](faac-1.31.1.expected.json), [report](faac-1.31.1.report.json), [decode golden](faac-1.31.1.decode.json).
- [`faac-1.31.1-adts.aac`](faac-1.31.1-adts.aac): AAC; encoder: `{faac 1.31.1} -o {out} {in}`.
  - {faac 1.31.1} -o {out} {in} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](faac-1.31.1-adts.expected.json), [report](faac-1.31.1-adts.report.json), [decode golden](faac-1.31.1-adts.decode.json).
- [`faac-1.40.m4a`](faac-1.40.m4a): MP4; encoder: `{faac 1.40} -o {out} {in}`.
  - {faac 1.40} -o {out} {in} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](faac-1.40.expected.json), [report](faac-1.40.report.json), [decode golden](faac-1.40.decode.json).
- [`faac-1.40-adts.aac`](faac-1.40-adts.aac): AAC; encoder: `{faac 1.40} -o {out} {in}`.
  - {faac 1.40} -o {out} {in} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](faac-1.40-adts.expected.json), [report](faac-1.40-adts.report.json), [decode golden](faac-1.40-adts.decode.json).
- [`faac-1.40-pink-equal-adts.aac`](faac-1.40-pink-equal-adts.aac): AAC; encoder: `{faac 1.40} -b 64 -o {out} {pink_equal}`.
  - {faac 1.40} -b 64 -o {out} {pink_equal} on 2 s of stereo pink noise, a mid signal and a side signal as loud (uncorrelated channels).
  - Alongside: [manifest](faac-1.40-pink-equal-adts.expected.json), [report](faac-1.40-pink-equal-adts.report.json), [decode golden](faac-1.40-pink-equal-adts.decode.json).
- [`faac-1.40-pink-side-12-db-adts.aac`](faac-1.40-pink-side-12-db-adts.aac): AAC; encoder: `{faac 1.40} -b 64 -o {out} {pink_side}`.
  - {faac 1.40} -b 64 -o {out} {pink_side} on 2 s of stereo pink noise, a mid signal and a side signal 12 dB lower.
  - Alongside: [manifest](faac-1.40-pink-side-12-db-adts.expected.json), [report](faac-1.40-pink-side-12-db-adts.report.json), [decode golden](faac-1.40-pink-side-12-db-adts.decode.json).
- [`faac-1.50.m4a`](faac-1.50.m4a): MP4; encoder: `{faac 1.50} -o {out} {in}`.
  - {faac 1.50} -o {out} {in} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](faac-1.50.expected.json), [report](faac-1.50.report.json), [decode golden](faac-1.50.decode.json).
- [`faac-1.50-adts.aac`](faac-1.50-adts.aac): AAC; encoder: `{faac 1.50} -o {out} {in}`.
  - {faac 1.50} -o {out} {in} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](faac-1.50-adts.expected.json), [report](faac-1.50-adts.report.json), [decode golden](faac-1.50-adts.decode.json).
- [`faac-2.0-he-24k.m4a`](faac-2.0-he-24k.m4a): MP4; encoder: `{faac 2.0} --object-type he-aac-v1 -b 24 -o {out} {in}`.
  - {faac 2.0} --object-type he-aac-v1 -b 24 -o {out} {in} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](faac-2.0-he-24k.expected.json), [report](faac-2.0-he-24k.report.json), [decode golden](faac-2.0-he-24k.decode.json).
- [`faac-2.1-he-24k-adts.aac`](faac-2.1-he-24k-adts.aac): AAC; encoder: `{faac 2.1} --object-type he-aac-v1 -b 24 -o {out} {in}`.
  - {faac 2.1} --object-type he-aac-v1 -b 24 -o {out} {in} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](faac-2.1-he-24k-adts.expected.json), [report](faac-2.1-he-24k-adts.report.json), [decode golden](faac-2.1-he-24k-adts.decode.json).
- [`faac-2.1-he-51-adts.aac`](faac-2.1-he-51-adts.aac): AAC; encoder: `{faac 2.1} --object-type he-aac-v1 -b 16 -o {out} {six}`.
  - {faac 2.1} --object-type he-aac-v1 -b 16 -o {out} {six} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](faac-2.1-he-51-adts.expected.json), [report](faac-2.1-he-51-adts.report.json), [decode golden](faac-2.1-he-51-adts.decode.json).
- [`faac-2.2.m4a`](faac-2.2.m4a): MP4; encoder: `{faac 2.2} -o {out} {in}`.
  - {faac 2.2} -o {out} {in} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](faac-2.2.expected.json), [report](faac-2.2.report.json), [decode golden](faac-2.2.decode.json).
- [`faac-2.2-adts.aac`](faac-2.2-adts.aac): AAC; encoder: `{faac 2.2} -o {out} {in}`.
  - {faac 2.2} -o {out} {in} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](faac-2.2-adts.expected.json), [report](faac-2.2-adts.report.json), [decode golden](faac-2.2-adts.decode.json).
- [`faac-2.2-he.m4a`](faac-2.2-he.m4a): MP4; encoder: `{faac 2.2} --object-type he-aac-v1 -b 48 -o {out} {in}`.
  - {faac 2.2} --object-type he-aac-v1 -b 48 -o {out} {in} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](faac-2.2-he.expected.json), [report](faac-2.2-he.report.json), [decode golden](faac-2.2-he.decode.json).
- [`faac-2.2-he-24k.m4a`](faac-2.2-he-24k.m4a): MP4; encoder: `{faac 2.2} --object-type he-aac-v1 -b 24 -o {out} {in}`.
  - {faac 2.2} --object-type he-aac-v1 -b 24 -o {out} {in} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](faac-2.2-he-24k.expected.json), [report](faac-2.2-he-24k.report.json), [decode golden](faac-2.2-he-24k.decode.json).
- [`faac-2.2-he-24k-adts.aac`](faac-2.2-he-24k-adts.aac): AAC; encoder: `{faac 2.2} --object-type he-aac-v1 -b 24 -o {out} {in}`.
  - {faac 2.2} --object-type he-aac-v1 -b 24 -o {out} {in} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](faac-2.2-he-24k-adts.expected.json), [report](faac-2.2-he-24k-adts.report.json), [decode golden](faac-2.2-he-24k-adts.decode.json).
- [`faac-2.2-he-51-adts.aac`](faac-2.2-he-51-adts.aac): AAC; encoder: `{faac 2.2} --object-type he-aac-v1 -b 16 -o {out} {six}`.
  - {faac 2.2} --object-type he-aac-v1 -b 16 -o {out} {six} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](faac-2.2-he-51-adts.expected.json), [report](faac-2.2-he-51-adts.report.json), [decode golden](faac-2.2-he-51-adts.decode.json).
- [`faac-2.2-he-adts.aac`](faac-2.2-he-adts.aac): AAC; encoder: `{faac 2.2} --object-type he-aac-v1 -b 48 -o {out} {in}`.
  - {faac 2.2} --object-type he-aac-v1 -b 48 -o {out} {in} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](faac-2.2-he-adts.expected.json), [report](faac-2.2-he-adts.report.json), [decode golden](faac-2.2-he-adts.decode.json).
- [`faac-2.2-he-mono.m4a`](faac-2.2-he-mono.m4a): MP4; encoder: `{faac 2.2} --object-type he-aac-v1 -b 32 -o {out} {mono48}`.
  - {faac 2.2} --object-type he-aac-v1 -b 32 -o {out} {mono48} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](faac-2.2-he-mono.expected.json), [report](faac-2.2-he-mono.report.json), [decode golden](faac-2.2-he-mono.decode.json).
- [`faac-2.2-he-mono-adts.aac`](faac-2.2-he-mono-adts.aac): AAC; encoder: `{faac 2.2} --object-type he-aac-v1 -b 32 -o {out} {mono48}`.
  - {faac 2.2} --object-type he-aac-v1 -b 32 -o {out} {mono48} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](faac-2.2-he-mono-adts.expected.json), [report](faac-2.2-he-mono-adts.report.json), [decode golden](faac-2.2-he-mono-adts.decode.json).
- [`faac-2.2-tags.m4a`](faac-2.2-tags.m4a): MP4; encoder: `{faac 2.2} --title Two tones --artist encspect --album Fixtures --year 2026 -o {out} {in}`.
  - {faac 2.2} --title Two tones --artist encspect --album Fixtures --year 2026 -o {out} {in} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](faac-2.2-tags.expected.json), [report](faac-2.2-tags.report.json), [decode golden](faac-2.2-tags.decode.json).
- [`faac-adts.aac`](faac-adts.aac): AAC; encoder: `faac -o {out} {in}`.
  - faac -o {out} {in} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](faac-adts.expected.json), [report](faac-adts.report.json), [decode golden](faac-adts.decode.json).
- [`fdkaac-crc-mono.aac`](fdkaac-crc-mono.aac): AAC; encoder: `{fdkaac} -S -p 2 -b 64000 -f 2 -C -o {out} {mono}`.
  - {fdkaac} -S -p 2 -b 64000 -f 2 -C -o {out} {mono} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](fdkaac-crc-mono.expected.json), [report](fdkaac-crc-mono.report.json), [decode golden](fdkaac-crc-mono.decode.json).
- [`fdkaac-he.m4a`](fdkaac-he.m4a): MP4; encoder: `{fdkaac} -S -p 5 -b 48000 -o {out} {in}`.
  - {fdkaac} -S -p 5 -b 48000 -o {out} {in} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](fdkaac-he.expected.json), [report](fdkaac-he.report.json), [decode golden](fdkaac-he.decode.json).
- [`fdkaac-he-adts.aac`](fdkaac-he-adts.aac): AAC; encoder: `{fdkaac} -S -p 5 -b 48000 -f 2 -o {out} {in}`.
  - {fdkaac} -S -p 5 -b 48000 -f 2 -o {out} {in} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](fdkaac-he-adts.expected.json), [report](fdkaac-he-adts.report.json), [decode golden](fdkaac-he-adts.decode.json).
- [`fdkaac-he-hierarchical.m4a`](fdkaac-he-hierarchical.m4a): MP4; encoder: `FDKAAC_SBR_SIGNALING=2 {fdkaac} -S -p 5 -b 48000 -o {out} {in}`.
  - FDKAAC_SBR_SIGNALING=2 {fdkaac} -S -p 5 -b 48000 -o {out} {in} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](fdkaac-he-hierarchical.expected.json), [report](fdkaac-he-hierarchical.report.json), [decode golden](fdkaac-he-hierarchical.decode.json).
- [`fdkaac-he-implicit.m4a`](fdkaac-he-implicit.m4a): MP4; encoder: `FDKAAC_SBR_SIGNALING=0 {fdkaac} -S -p 5 -b 48000 -o {out} {in}`.
  - FDKAAC_SBR_SIGNALING=0 {fdkaac} -S -p 5 -b 48000 -o {out} {in} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](fdkaac-he-implicit.expected.json), [report](fdkaac-he-implicit.report.json), [decode golden](fdkaac-he-implicit.decode.json).
- [`fdkaac-he-v2.m4a`](fdkaac-he-v2.m4a): MP4; encoder: `{fdkaac} -S -p 29 -b 32000 -o {out} {in}`.
  - {fdkaac} -S -p 29 -b 32000 -o {out} {in} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](fdkaac-he-v2.expected.json), [report](fdkaac-he-v2.report.json), [decode golden](fdkaac-he-v2.decode.json).
- [`fdkaac-he-v2-adts.aac`](fdkaac-he-v2-adts.aac): AAC; encoder: `{fdkaac} -S -p 29 -b 32000 -f 2 -o {out} {in}`.
  - {fdkaac} -S -p 29 -b 32000 -f 2 -o {out} {in} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](fdkaac-he-v2-adts.expected.json), [report](fdkaac-he-v2-adts.report.json), [decode golden](fdkaac-he-v2-adts.decode.json).
- [`fdkaac-he-v2-hierarchical.m4a`](fdkaac-he-v2-hierarchical.m4a): MP4; encoder: `FDKAAC_SBR_SIGNALING=2 {fdkaac} -S -p 29 -b 32000 -o {out} {in}`.
  - FDKAAC_SBR_SIGNALING=2 {fdkaac} -S -p 29 -b 32000 -o {out} {in} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](fdkaac-he-v2-hierarchical.expected.json), [report](fdkaac-he-v2-hierarchical.report.json), [decode golden](fdkaac-he-v2-hierarchical.decode.json).
- [`fdkaac-he-v2-implicit.m4a`](fdkaac-he-v2-implicit.m4a): MP4; encoder: `FDKAAC_SBR_SIGNALING=0 {fdkaac} -S -p 29 -b 32000 -o {out} {in}`.
  - FDKAAC_SBR_SIGNALING=0 {fdkaac} -S -p 29 -b 32000 -o {out} {in} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](fdkaac-he-v2-implicit.expected.json), [report](fdkaac-he-v2-implicit.report.json), [decode golden](fdkaac-he-v2-implicit.decode.json).
- [`fdkaac-lc.m4a`](fdkaac-lc.m4a): MP4; encoder: `{fdkaac} -S -p 2 -b 128000 -G 2 -o {out} {in}`.
  - {fdkaac} -S -p 2 -b 128000 -G 2 -o {out} {in} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](fdkaac-lc.expected.json), [report](fdkaac-lc.report.json), [decode golden](fdkaac-lc.decode.json).
- [`fdkaac-lc-vbr.m4a`](fdkaac-lc-vbr.m4a): MP4; encoder: `{fdkaac} -S -p 2 -m 4 -o {out} {in}`.
  - {fdkaac} -S -p 2 -m 4 -o {out} {in} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](fdkaac-lc-vbr.expected.json), [report](fdkaac-lc-vbr.report.json), [decode golden](fdkaac-lc-vbr.decode.json).
- [`ffmpeg-adts.aac`](ffmpeg-adts.aac): AAC; encoder: `ffmpeg -v error -y -i {in} -c:a aac -b:a 96k {out}`.
  - ffmpeg -v error -y -i {in} -c:a aac -b:a 96k {out} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](ffmpeg-adts.expected.json), [report](ffmpeg-adts.report.json), [decode golden](ffmpeg-adts.decode.json).
- [`ffmpeg-fast.aac`](ffmpeg-fast.aac): AAC; encoder: `ffmpeg -v error -y -i {mix} -c:a aac -b:a 64k -aac_coder fast {out}`.
  - ffmpeg -v error -y -i {mix} -c:a aac -b:a 64k -aac_coder fast {out} on 1.5 s of pink noise with a 440 Hz tone.
  - Alongside: [manifest](ffmpeg-fast.expected.json), [report](ffmpeg-fast.report.json), [decode golden](ffmpeg-fast.decode.json).
- [`ffmpeg-fragmented.mp4`](ffmpeg-fragmented.mp4): MP4; encoder: `ffmpeg -v error -y -i {in} -c:a aac -b:a 128k -movflags frag_keyframe+empty_moov+default_base_moof -frag_duration 50000…`.
  - ffmpeg -v error -y -i {in} -c:a aac -b:a 128k -movflags frag_keyframe+empty_moov+default_base_moof -frag_duration 500000 {out} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](ffmpeg-fragmented.expected.json), [report](ffmpeg-fragmented.report.json), [decode golden](ffmpeg-fragmented.decode.json).
- [`ffmpeg-lc.m4a`](ffmpeg-lc.m4a): MP4; encoder: `ffmpeg -v error -y -i {in} -c:a aac -b:a 128k {out}`.
  - ffmpeg -v error -y -i {in} -c:a aac -b:a 128k {out} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](ffmpeg-lc.expected.json), [report](ffmpeg-lc.report.json), [decode golden](ffmpeg-lc.decode.json).
- [`ffmpeg-lc-vbr.m4a`](ffmpeg-lc-vbr.m4a): MP4; encoder: `ffmpeg -v error -y -i {in} -c:a aac -q:a 1 {out}`.
  - ffmpeg -v error -y -i {in} -c:a aac -q:a 1 {out} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](ffmpeg-lc-vbr.expected.json), [report](ffmpeg-lc-vbr.report.json), [decode golden](ffmpeg-lc-vbr.decode.json).
- [`ffmpeg-ltp.aac`](ffmpeg-ltp.aac): AAC; encoder: `ffmpeg -v error -y -i {mix} -c:a aac -b:a 64k -profile:a aac_ltp -aac_ltp 1 -strict -2 {out}`.
  - ffmpeg -v error -y -i {mix} -c:a aac -b:a 64k -profile:a aac_ltp -aac_ltp 1 -strict -2 {out} on 1.5 s of pink noise with a 440 Hz tone.
  - Alongside: [manifest](ffmpeg-ltp.expected.json), [report](ffmpeg-ltp.report.json), [decode golden](ffmpeg-ltp.decode.json).
- [`ffmpeg-main.aac`](ffmpeg-main.aac): AAC; encoder: `ffmpeg -v error -y -i {mix} -c:a aac -b:a 64k -profile:a aac_main -aac_pred 1 {out}`.
  - ffmpeg -v error -y -i {mix} -c:a aac -b:a 64k -profile:a aac_main -aac_pred 1 {out} on 1.5 s of pink noise with a 440 Hz tone.
  - Alongside: [manifest](ffmpeg-main.expected.json), [report](ffmpeg-main.report.json), [decode golden](ffmpeg-main.decode.json).
- [`ffmpeg-main-mono.m4a`](ffmpeg-main-mono.m4a): MP4; encoder: `ffmpeg -v error -y -i {mono} -c:a aac -b:a 64k -profile:a aac_main -aac_pred 1 -aac_pns 0 {out}`.
  - ffmpeg -v error -y -i {mono} -c:a aac -b:a 64k -profile:a aac_main -aac_pred 1 -aac_pns 0 {out} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](ffmpeg-main-mono.expected.json), [report](ffmpeg-main-mono.report.json), [decode golden](ffmpeg-main-mono.decode.json).
- [`ffmpeg-main-no-noise.aac`](ffmpeg-main-no-noise.aac): AAC; encoder: `ffmpeg -v error -y -i {mix} -c:a aac -b:a 96k -profile:a aac_main -aac_pred 1 -aac_pns 0 {out}`.
  - ffmpeg -v error -y -i {mix} -c:a aac -b:a 96k -profile:a aac_main -aac_pred 1 -aac_pns 0 {out} on 1.5 s of pink noise with a 440 Hz tone.
  - Alongside: [manifest](ffmpeg-main-no-noise.expected.json), [report](ffmpeg-main-no-noise.report.json), [decode golden](ffmpeg-main-no-noise.decode.json).
- [`ffmpeg-mono-faststart.m4a`](ffmpeg-mono-faststart.m4a): MP4; encoder: `ffmpeg -v error -y -i {mono} -ar 48000 -c:a aac -b:a 64k -movflags +faststart {out}`.
  - ffmpeg -v error -y -i {mono} -ar 48000 -c:a aac -b:a 64k -movflags +faststart {out} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](ffmpeg-mono-faststart.expected.json), [report](ffmpeg-mono-faststart.report.json), [decode golden](ffmpeg-mono-faststart.decode.json).
- [`ffmpeg-mp3.mp4`](ffmpeg-mp3.mp4): MP4; encoder: `ffmpeg -v error -y -i {in} -c:a libmp3lame -b:a 128k {out}`.
  - ffmpeg -v error -y -i {in} -c:a libmp3lame -b:a 128k {out} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](ffmpeg-mp3.expected.json), [report](ffmpeg-mp3.report.json).
- [`ffmpeg-no-tools.aac`](ffmpeg-no-tools.aac): AAC; encoder: `ffmpeg -v error -y -i {mix} -c:a aac -b:a 64k -aac_tns 0 -aac_pns 0 -aac_is 0 -aac_ms 0 {out}`.
  - ffmpeg -v error -y -i {mix} -c:a aac -b:a 64k -aac_tns 0 -aac_pns 0 -aac_is 0 -aac_ms 0 {out} on 1.5 s of pink noise with a 440 Hz tone.
  - Alongside: [manifest](ffmpeg-no-tools.expected.json), [report](ffmpeg-no-tools.report.json), [decode golden](ffmpeg-no-tools.decode.json).
- [`mp4box-mux.m4a`](mp4box-mux.m4a): MP4; encoder: `MP4Box -quiet -add {fixture ffmpeg-adts.aac} -new {out}`.
  - MP4Box -quiet -add {fixture ffmpeg-adts.aac} -new {out} on 1.5 s of a 440/660 Hz tone.
  - Alongside: [manifest](mp4box-mux.expected.json), [report](mp4box-mux.report.json), [decode golden](mp4box-mux.decode.json).

## Other files

JSON files that belong to no fixture of this folder:

- [`official-decoders.json`](official-decoders.json)
