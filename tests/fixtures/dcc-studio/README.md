# Fixtures in `dcc-studio`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

- Fixtures: 13.
- With a manifest: 13, of which without a description: 0.
- Without a manifest: 0.

Back to the [index of the folders](../README.md).

## Hand-built (10)

- [`built-bytes-removed.mpp`](built-bytes-removed.mpp): DCC-Studio; hand-built.
  - A .mpp with 100 bytes missing from its third record, which the next record cuts.
  - Alongside: [manifest](built-bytes-removed.expected.json).
- [`built-filling-not-zero.mpp`](built-filling-not-zero.mpp): DCC-Studio; hand-built.
  - A .mpp with a byte that is not zero in the filling of its third record.
  - Alongside: [manifest](built-filling-not-zero.expected.json).
- [`built-frame-cut.mpp`](built-frame-cut.mpp): DCC-Studio; hand-built.
  - A .mpp cut inside its last frame.
  - Alongside: [manifest](built-frame-cut.expected.json).
- [`built-padding-bit-set.mpp`](built-padding-bit-set.mpp): DCC-Studio; hand-built.
  - A .mpp whose second frame sets its padding bit, so that the frame takes the whole record.
  - Alongside: [manifest](built-padding-bit-set.expected.json).
- [`built-rate-mismatch.mpp`](built-rate-mismatch.mpp): DCC-Studio; hand-built.
  - A .mpp whose rate field states 48 kHz while its frames are at 44.1 kHz.
  - Alongside: [manifest](built-rate-mismatch.expected.json).
- [`built-record-cut.mpp`](built-record-cut.mpp): DCC-Studio; hand-built.
  - A .mpp cut two bytes short of its last record, after the whole frame.
  - Alongside: [manifest](built-record-cut.expected.json).
- [`built-sync-lost.mpp`](built-sync-lost.mpp): DCC-Studio; hand-built.
  - A .mpp whose fourth frame header is damaged: sync is lost for that record.
  - Alongside: [manifest](built-sync-lost.expected.json).
- [`built-tagged.mpp`](built-tagged.mpp): DCC-Studio; hand-built.
  - A .mpp between an ID3v2 and an ID3v1 tag.
  - Alongside: [manifest](built-tagged.expected.json).
- [`built-trailing.mpp`](built-trailing.mpp): DCC-Studio; hand-built.
  - A .mpp with eight bytes of text after its last record.
  - Alongside: [manifest](built-trailing.expected.json).
- [`built-two-records.mpp`](built-two-records.mpp): DCC-Studio; hand-built.
  - The first two records of a .mpp: a file as short as this is still found.
  - Alongside: [manifest](built-two-records.expected.json).

## Written by an encoder (3)

- [`external-cro2-32k.mpp`](external-cro2-32k.mpp): DCC-Studio; encoder-written (name prefix), tool not recorded in the manifest.
  - CrO2 0.5.0 -s on 0.5 s of tones with noise bursts, 32000 Hz, 2 channels: the .mpp it writes for DCC-Studio.
  - Alongside: [manifest](external-cro2-32k.expected.json).
- [`external-cro2-44k.mpp`](external-cro2-44k.mpp): DCC-Studio; encoder-written (name prefix), tool not recorded in the manifest.
  - CrO2 0.5.0 -s on 0.5 s of tones with noise bursts, 44100 Hz, 2 channels: the .mpp it writes for DCC-Studio.
  - Alongside: [manifest](external-cro2-44k.expected.json).
- [`external-cro2-48k.mpp`](external-cro2-48k.mpp): DCC-Studio; encoder-written (name prefix), tool not recorded in the manifest.
  - CrO2 0.5.0 -s on 0.5 s of tones with noise bursts, 48000 Hz, 2 channels: the .mpp it writes for DCC-Studio.
  - Alongside: [manifest](external-cro2-48k.expected.json).
