# Fixtures in `tak`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

TAK.

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `make_windows_tak_fixtures.ps1`, `import_windows_tak_fixtures.py`, `make_tak_fixtures.py`.

- Fixtures: 58.
- With a manifest: 58, of which without a description: 55.
- Without a manifest: 0.

Back to the [index of the folders](../README.md).

## Hand-built (16)

- [`built-crc-encoder-info.tak`](built-crc-encoder-info.tak): TAK; hand-built from `external-preset-p2.tak` by `scripts/fixtures/make_tak_fixtures.py`: the CRC-24 of the encoder info changed.
  - No description yet.
  - Alongside: [manifest](built-crc-encoder-info.expected.json), [report](built-crc-encoder-info.report.json), [decode golden](built-crc-encoder-info.decode.json), [provenance](built-crc-encoder-info.tak.provenance.json).
- [`built-crc-last-frame-info.tak`](built-crc-last-frame-info.tak): TAK; hand-built from `external-preset-p2.tak` by `scripts/fixtures/make_tak_fixtures.py`: the CRC-24 of the last frame info changed, so there is no declared end.
  - No description yet.
  - Alongside: [manifest](built-crc-last-frame-info.expected.json), [report](built-crc-last-frame-info.report.json), [decode golden](built-crc-last-frame-info.decode.json), [provenance](built-crc-last-frame-info.tak.provenance.json).
- [`built-crc-stream-info.tak`](built-crc-stream-info.tak): TAK; hand-built from `external-preset-p2.tak` by `scripts/fixtures/make_tak_fixtures.py`: the CRC-24 of the stream info changed.
  - No description yet.
  - Alongside: [manifest](built-crc-stream-info.expected.json), [report](built-crc-stream-info.report.json), [decode golden](built-crc-stream-info.decode.json), [provenance](built-crc-stream-info.tak.provenance.json).
- [`built-cut-audio.tak`](built-cut-audio.tak): TAK; hand-built from `external-preset-p2.tak` by `scripts/fixtures/make_tak_fixtures.py`: the last 1000 bytes of the audio are missing.
  - No description yet.
  - Alongside: [manifest](built-cut-audio.expected.json), [report](built-cut-audio.report.json), [decode golden](built-cut-audio.decode.json), [provenance](built-cut-audio.tak.provenance.json).
- [`built-cut-metadata.tak`](built-cut-metadata.tak): TAK; hand-built from `external-preset-p2.tak` by `scripts/fixtures/make_tak_fixtures.py`: the data ends 30 bytes into the wave data object.
  - No description yet.
  - Alongside: [manifest](built-cut-metadata.expected.json), [report](built-cut-metadata.report.json), [decode golden](built-cut-metadata.decode.json), [provenance](built-cut-metadata.tak.provenance.json).
- [`built-data-after-frames.tak`](built-data-after-frames.tak): TAK; hand-built from `external-preset-p2.tak` by `scripts/fixtures/make_tak_fixtures.py`: 29 bytes after the last frame that are no tag.
  - No description yet.
  - Alongside: [manifest](built-data-after-frames.expected.json), [report](built-data-after-frames.report.json), [decode golden](built-data-after-frames.decode.json), [provenance](built-data-after-frames.tak.provenance.json).
- [`built-end-missing.tak`](built-end-missing.tak): TAK; hand-built from `external-preset-p2.tak` by `scripts/fixtures/make_tak_fixtures.py`: the End object is removed, so the first frame follows the last object.
  - No description yet.
  - Alongside: [manifest](built-end-missing.expected.json), [report](built-end-missing.report.json), [decode golden](built-end-missing.decode.json), [provenance](built-end-missing.tak.provenance.json).
- [`built-id3v2-before.tak`](built-id3v2-before.tak): TAK; hand-built from `external-preset-p2.tak` by `scripts/fixtures/make_tak_fixtures.py`: an ID3v2.3 tag before the stream ID.
  - No description yet.
  - Alongside: [manifest](built-id3v2-before.expected.json), [report](built-id3v2-before.report.json), [decode golden](built-id3v2-before.decode.json), [provenance](built-id3v2-before.tak.provenance.json).
- [`built-no-last-frame-info.tak`](built-no-last-frame-info.tak): TAK; hand-built from `external-preset-p2.tak` by `scripts/fixtures/make_tak_fixtures.py`: the last frame info is removed, so there is no declared end.
  - No description yet.
  - Alongside: [manifest](built-no-last-frame-info.expected.json), [report](built-no-last-frame-info.report.json), [decode golden](built-no-last-frame-info.decode.json), [provenance](built-no-last-frame-info.tak.provenance.json).
- [`built-object-past-data.tak`](built-object-past-data.tak): TAK; hand-built from `external-preset-p2.tak` by `scripts/fixtures/make_tak_fixtures.py`: the wave data object states 1,000,000 bytes.
  - No description yet.
  - Alongside: [manifest](built-object-past-data.expected.json), [report](built-object-past-data.report.json), [decode golden](built-object-past-data.decode.json), [provenance](built-object-past-data.tak.provenance.json).
- [`built-samples-out-of-range-16.tak`](built-samples-out-of-range-16.tak): TAK; hand-built from `nothing: written by the script` by `scripts/fixtures/make_tak_fixtures.py`: one stereo frame of 16-bit audio written by this script whose two channels each hold four values beyond the depth, which no encoder writes; a decoder writes their low 16 bits, sign-extended, which th….
  - One stereo frame of 16-bit audio written by this script whose two channels each hold four values beyond the depth, which no encoder writes; a decoder writes their low 16 bits, sign-extended, which the MD5 object is of.
  - Alongside: [manifest](built-samples-out-of-range-16.expected.json), [report](built-samples-out-of-range-16.report.json), [decode golden](built-samples-out-of-range-16.decode.json), [provenance](built-samples-out-of-range-16.tak.provenance.json).
- [`built-samples-out-of-range-8.tak`](built-samples-out-of-range-8.tak): TAK; hand-built from `nothing: written by the script` by `scripts/fixtures/make_tak_fixtures.py`: one stereo frame of 8-bit audio written by this script whose two channels each hold four values beyond the depth, which no encoder writes; a decoder writes their low 8 bits, sign-extended, which the….
  - One stereo frame of 8-bit audio written by this script whose two channels each hold four values beyond the depth, which no encoder writes; a decoder writes their low 8 bits, sign-extended, which the MD5 object is of.
  - Alongside: [manifest](built-samples-out-of-range-8.expected.json), [report](built-samples-out-of-range-8.report.json), [decode golden](built-samples-out-of-range-8.decode.json), [provenance](built-samples-out-of-range-8.tak.provenance.json).
- [`built-stream-info-not-first.tak`](built-stream-info-not-first.tak): TAK; hand-built from `external-preset-p2.tak` by `scripts/fixtures/make_tak_fixtures.py`: the wave data object comes before the stream info.
  - No description yet.
  - Alongside: [manifest](built-stream-info-not-first.expected.json), [report](built-stream-info-not-first.report.json), [decode golden](built-stream-info-not-first.decode.json), [provenance](built-stream-info-not-first.tak.provenance.json).
- [`built-sync-like-object.tak`](built-sync-like-object.tak): TAK; hand-built from `external-preset-p2.tak` by `scripts/fixtures/make_tak_fixtures.py`: an object with ID 127 and the reserved bit set before the End object: its bytes begin FF A0 but are no frame header.
  - No description yet.
  - Alongside: [manifest](built-sync-like-object.expected.json), [report](built-sync-like-object.report.json), [decode golden](built-sync-like-object.decode.json), [provenance](built-sync-like-object.tak.provenance.json).
- [`built-unknown-object.tak`](built-unknown-object.tak): TAK; hand-built from `external-preset-p2.tak` by `scripts/fixtures/make_tak_fixtures.py`: an object with ID 20 before the End object.
  - No description yet.
  - Alongside: [manifest](built-unknown-object.expected.json), [report](built-unknown-object.report.json), [decode golden](built-unknown-object.decode.json), [provenance](built-unknown-object.tak.provenance.json).
- [`built-valid-bits-12.tak`](built-valid-bits-12.tak): TAK; hand-built from `external-preset-p2.tak` by `scripts/fixtures/make_tak_fixtures.py`: the stored WAV header's fmt chunk is made extensible and states 12 valid bits of 16.
  - The stored WAV header's fmt chunk is made extensible and states 12 valid bits of 16.
  - Alongside: [manifest](built-valid-bits-12.expected.json), [report](built-valid-bits-12.report.json), [decode golden](built-valid-bits-12.decode.json), [measurements](built-valid-bits-12.measure.json), [provenance](built-valid-bits-12.tak.provenance.json).

## Written by an encoder (42)

- [`external-format-192k.tak`](external-format-192k.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-format-192k.expected.json), [report](external-format-192k.report.json), [decode golden](external-format-192k.decode.json), [measurements](external-format-192k.measure.json), [provenance](external-format-192k.tak.provenance.json).
- [`external-format-24-stereo.tak`](external-format-24-stereo.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-format-24-stereo.expected.json), [report](external-format-24-stereo.report.json), [decode golden](external-format-24-stereo.decode.json), [measurements](external-format-24-stereo.measure.json), [provenance](external-format-24-stereo.tak.provenance.json).
- [`external-format-5.1-mask.tak`](external-format-5.1-mask.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-format-5.1-mask.expected.json), [report](external-format-5.1-mask.report.json), [decode golden](external-format-5.1-mask.decode.json), [measurements](external-format-5.1-mask.measure.json), [provenance](external-format-5.1-mask.tak.provenance.json).
- [`external-format-6ch-nomask.tak`](external-format-6ch-nomask.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-format-6ch-nomask.expected.json), [report](external-format-6ch-nomask.report.json), [decode golden](external-format-6ch-nomask.decode.json), [measurements](external-format-6ch-nomask.measure.json), [provenance](external-format-6ch-nomask.tak.provenance.json).
- [`external-format-8-mono.tak`](external-format-8-mono.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-format-8-mono.expected.json), [report](external-format-8-mono.report.json), [decode golden](external-format-8-mono.decode.json), [measurements](external-format-8-mono.measure.json), [provenance](external-format-8-mono.tak.provenance.json).
- [`external-format-96k.tak`](external-format-96k.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-format-96k.expected.json), [report](external-format-96k.report.json), [decode golden](external-format-96k.decode.json), [measurements](external-format-96k.measure.json), [provenance](external-format-96k.tak.provenance.json).
- [`external-fsl-1024.tak`](external-fsl-1024.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-fsl-1024.expected.json), [report](external-fsl-1024.report.json), [decode golden](external-fsl-1024.decode.json), [measurements](external-fsl-1024.measure.json), [provenance](external-fsl-1024.tak.provenance.json).
- [`external-fsl-2048.tak`](external-fsl-2048.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-fsl-2048.expected.json), [report](external-fsl-2048.report.json), [decode golden](external-fsl-2048.decode.json), [measurements](external-fsl-2048.measure.json), [provenance](external-fsl-2048.tak.provenance.json).
- [`external-fsl-4096.tak`](external-fsl-4096.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-fsl-4096.expected.json), [report](external-fsl-4096.report.json), [decode golden](external-fsl-4096.decode.json), [measurements](external-fsl-4096.measure.json), [provenance](external-fsl-4096.tak.provenance.json).
- [`external-fsl-512.tak`](external-fsl-512.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-fsl-512.expected.json), [report](external-fsl-512.report.json), [decode golden](external-fsl-512.decode.json), [measurements](external-fsl-512.measure.json), [provenance](external-fsl-512.tak.provenance.json).
- [`external-lossywav-fsl512.tak`](external-lossywav-fsl512.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-lossywav-fsl512.expected.json), [report](external-lossywav-fsl512.report.json), [decode golden](external-lossywav-fsl512.decode.json), [measurements](external-lossywav-fsl512.measure.json), [provenance](external-lossywav-fsl512.tak.provenance.json).
- [`external-md5.tak`](external-md5.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-md5.expected.json), [report](external-md5.report.json), [decode golden](external-md5.decode.json), [measurements](external-md5.measure.json), [provenance](external-md5.tak.provenance.json).
- [`external-pair-gains-p2m.tak`](external-pair-gains-p2m.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-pair-gains-p2m.expected.json), [report](external-pair-gains-p2m.report.json), [decode golden](external-pair-gains-p2m.decode.json), [measurements](external-pair-gains-p2m.measure.json), [provenance](external-pair-gains-p2m.tak.provenance.json).
- [`external-pair-gains-p3e.tak`](external-pair-gains-p3e.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-pair-gains-p3e.expected.json), [report](external-pair-gains-p3e.report.json), [decode golden](external-pair-gains-p3e.decode.json), [measurements](external-pair-gains-p3e.measure.json), [provenance](external-pair-gains-p3e.tak.provenance.json).
- [`external-pair-gains-p4m.tak`](external-pair-gains-p4m.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-pair-gains-p4m.expected.json), [report](external-pair-gains-p4m.report.json), [decode golden](external-pair-gains-p4m.decode.json), [measurements](external-pair-gains-p4m.measure.json), [provenance](external-pair-gains-p4m.tak.provenance.json).
- [`external-pair-identical-p2m.tak`](external-pair-identical-p2m.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-pair-identical-p2m.expected.json), [report](external-pair-identical-p2m.report.json), [decode golden](external-pair-identical-p2m.decode.json), [measurements](external-pair-identical-p2m.measure.json), [provenance](external-pair-identical-p2m.tak.provenance.json).
- [`external-pair-identical-p3e.tak`](external-pair-identical-p3e.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-pair-identical-p3e.expected.json), [report](external-pair-identical-p3e.report.json), [decode golden](external-pair-identical-p3e.decode.json), [measurements](external-pair-identical-p3e.measure.json), [provenance](external-pair-identical-p3e.tak.provenance.json).
- [`external-pair-identical-p4m.tak`](external-pair-identical-p4m.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-pair-identical-p4m.expected.json), [report](external-pair-identical-p4m.report.json), [decode golden](external-pair-identical-p4m.decode.json), [measurements](external-pair-identical-p4m.measure.json), [provenance](external-pair-identical-p4m.tak.provenance.json).
- [`external-pair-noisy-p2m.tak`](external-pair-noisy-p2m.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-pair-noisy-p2m.expected.json), [report](external-pair-noisy-p2m.report.json), [decode golden](external-pair-noisy-p2m.decode.json), [measurements](external-pair-noisy-p2m.measure.json), [provenance](external-pair-noisy-p2m.tak.provenance.json).
- [`external-pair-noisy-p3e.tak`](external-pair-noisy-p3e.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-pair-noisy-p3e.expected.json), [report](external-pair-noisy-p3e.report.json), [decode golden](external-pair-noisy-p3e.decode.json), [measurements](external-pair-noisy-p3e.measure.json), [provenance](external-pair-noisy-p3e.tak.provenance.json).
- [`external-pair-noisy-p4m.tak`](external-pair-noisy-p4m.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-pair-noisy-p4m.expected.json), [report](external-pair-noisy-p4m.report.json), [decode golden](external-pair-noisy-p4m.decode.json), [measurements](external-pair-noisy-p4m.measure.json), [provenance](external-pair-noisy-p4m.tak.provenance.json).
- [`external-pipe.tak`](external-pipe.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-pipe.expected.json), [report](external-pipe.report.json), [decode golden](external-pipe.decode.json), [measurements](external-pipe.measure.json), [provenance](external-pipe.tak.provenance.json).
- [`external-pipe-ihs.tak`](external-pipe-ihs.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-pipe-ihs.expected.json), [report](external-pipe-ihs.report.json), [decode golden](external-pipe-ihs.decode.json), [measurements](external-pipe-ihs.measure.json), [provenance](external-pipe-ihs.tak.provenance.json).
- [`external-pipe-wm1024.tak`](external-pipe-wm1024.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-pipe-wm1024.expected.json), [report](external-pipe-wm1024.report.json), [decode golden](external-pipe-wm1024.decode.json), [measurements](external-pipe-wm1024.measure.json), [provenance](external-pipe-wm1024.tak.provenance.json).
- [`external-preset-p0.tak`](external-preset-p0.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-preset-p0.expected.json), [report](external-preset-p0.report.json), [decode golden](external-preset-p0.decode.json), [measurements](external-preset-p0.measure.json), [provenance](external-preset-p0.tak.provenance.json).
- [`external-preset-p0e.tak`](external-preset-p0e.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-preset-p0e.expected.json), [report](external-preset-p0e.report.json), [decode golden](external-preset-p0e.decode.json), [measurements](external-preset-p0e.measure.json), [provenance](external-preset-p0e.tak.provenance.json).
- [`external-preset-p0m.tak`](external-preset-p0m.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-preset-p0m.expected.json), [report](external-preset-p0m.report.json), [decode golden](external-preset-p0m.decode.json), [measurements](external-preset-p0m.measure.json), [provenance](external-preset-p0m.tak.provenance.json).
- [`external-preset-p1.tak`](external-preset-p1.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-preset-p1.expected.json), [report](external-preset-p1.report.json), [decode golden](external-preset-p1.decode.json), [measurements](external-preset-p1.measure.json), [provenance](external-preset-p1.tak.provenance.json).
- [`external-preset-p1e.tak`](external-preset-p1e.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-preset-p1e.expected.json), [report](external-preset-p1e.report.json), [decode golden](external-preset-p1e.decode.json), [measurements](external-preset-p1e.measure.json), [provenance](external-preset-p1e.tak.provenance.json).
- [`external-preset-p1m.tak`](external-preset-p1m.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-preset-p1m.expected.json), [report](external-preset-p1m.report.json), [decode golden](external-preset-p1m.decode.json), [measurements](external-preset-p1m.measure.json), [provenance](external-preset-p1m.tak.provenance.json).
- [`external-preset-p2.tak`](external-preset-p2.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-preset-p2.expected.json), [report](external-preset-p2.report.json), [decode golden](external-preset-p2.decode.json), [measurements](external-preset-p2.measure.json), [provenance](external-preset-p2.tak.provenance.json).
- [`external-preset-p2e.tak`](external-preset-p2e.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-preset-p2e.expected.json), [report](external-preset-p2e.report.json), [decode golden](external-preset-p2e.decode.json), [measurements](external-preset-p2e.measure.json), [provenance](external-preset-p2e.tak.provenance.json).
- [`external-preset-p2m.tak`](external-preset-p2m.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-preset-p2m.expected.json), [report](external-preset-p2m.report.json), [decode golden](external-preset-p2m.decode.json), [measurements](external-preset-p2m.measure.json), [provenance](external-preset-p2m.tak.provenance.json).
- [`external-preset-p3.tak`](external-preset-p3.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-preset-p3.expected.json), [report](external-preset-p3.report.json), [decode golden](external-preset-p3.decode.json), [measurements](external-preset-p3.measure.json), [provenance](external-preset-p3.tak.provenance.json).
- [`external-preset-p3e.tak`](external-preset-p3e.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-preset-p3e.expected.json), [report](external-preset-p3e.report.json), [decode golden](external-preset-p3e.decode.json), [measurements](external-preset-p3e.measure.json), [provenance](external-preset-p3e.tak.provenance.json).
- [`external-preset-p3m.tak`](external-preset-p3m.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-preset-p3m.expected.json), [report](external-preset-p3m.report.json), [decode golden](external-preset-p3m.decode.json), [measurements](external-preset-p3m.measure.json), [provenance](external-preset-p3m.tak.provenance.json).
- [`external-preset-p4.tak`](external-preset-p4.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-preset-p4.expected.json), [report](external-preset-p4.report.json), [decode golden](external-preset-p4.decode.json), [measurements](external-preset-p4.measure.json), [provenance](external-preset-p4.tak.provenance.json).
- [`external-preset-p4e.tak`](external-preset-p4e.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-preset-p4e.expected.json), [report](external-preset-p4e.report.json), [decode golden](external-preset-p4e.decode.json), [measurements](external-preset-p4e.measure.json), [provenance](external-preset-p4e.tak.provenance.json).
- [`external-preset-p4m.tak`](external-preset-p4m.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-preset-p4m.expected.json), [report](external-preset-p4m.report.json), [decode golden](external-preset-p4m.decode.json), [measurements](external-preset-p4m.measure.json), [provenance](external-preset-p4m.tak.provenance.json).
- [`external-tag-ape.tak`](external-tag-ape.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-tag-ape.expected.json), [report](external-tag-ape.report.json), [decode golden](external-tag-ape.decode.json), [measurements](external-tag-ape.measure.json), [provenance](external-tag-ape.tak.provenance.json).
- [`external-wave-chunks.tak`](external-wave-chunks.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-wave-chunks.expected.json), [report](external-wave-chunks.report.json), [decode golden](external-wave-chunks.decode.json), [measurements](external-wave-chunks.measure.json), [provenance](external-wave-chunks.tak.provenance.json).
- [`external-wm0.tak`](external-wm0.tak): TAK; encoder: TAK 2.3.3 (Takc.exe), http://www.thbeck.de/Tak/Tak.html.
  - No description yet.
  - Alongside: [manifest](external-wm0.expected.json), [report](external-wm0.report.json), [decode golden](external-wm0.decode.json), [measurements](external-wm0.measure.json), [provenance](external-wm0.tak.provenance.json).

## Other files

JSON files that belong to no fixture of this folder:

- [`golden-changes.json`](golden-changes.json)
- [`pairs-tried.json`](pairs-tried.json)
- [`sdk-decoded.json`](sdk-decoded.json)
