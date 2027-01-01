# Fixtures in `dts/xll-coded`

Written by `scripts/fixtures/make_fixture_readmes.py`; do not edit it. A new fixture needs a `description` in its manifest, and this file is regenerated (`python3 scripts/fixtures/make_fixture_readmes.py`).

A topic folder of `dts`; its scripts are those of that format.

Scripts of `scripts/fixtures` that write this folder (docs/development.md): `make_dts_fixtures.py`, `dts_lossless_fixtures.py`, `dts_xll_fixtures.py`, `dts_xll_encoder.py`, `make_external_dts_fixtures.py`.

- Fixtures: 44.
- With a manifest: 44, of which without a description: 0.
- Without a manifest: 0.

Parent folder: [`dts`](../README.md).

Back to the [index of the folders](../../README.md).

## Origin not recorded (44)

- [`16-bit-in-16.dts`](16-bit-in-16.dts): DTS; origin not recorded.
  - Three units of a stereo set of 16 bits stored in 16, at 44100 Hz.
  - Alongside: [manifest](16-bit-in-16.expected.json), [report](16-bit-in-16.report.json).
- [`16-bit-in-24.dts`](16-bit-in-24.dts): DTS; origin not recorded.
  - Three units of a stereo set of 16 bits stored in 24, at 48000 Hz.
  - Alongside: [manifest](16-bit-in-24.expected.json), [report](16-bit-in-24.report.json).
- [`20-bit-in-20.dts`](20-bit-in-20.dts): DTS; origin not recorded.
  - Three units of a stereo set of 20 bits stored in 20, at 48000 Hz.
  - Alongside: [manifest](20-bit-in-20.expected.json), [report](20-bit-in-20.report.json).
- [`20-bit-in-24.dts`](20-bit-in-24.dts): DTS; origin not recorded.
  - Three units of a stereo set of 20 bits stored in 24, at 48000 Hz.
  - Alongside: [manifest](20-bit-in-24.expected.json), [report](20-bit-in-24.report.json).
- [`5-1-96k.dts`](5-1-96k.dts): DTS; origin not recorded.
  - Three units of a 5.1 set at 96 kHz, 1,024 samples in four segments, with pairs, predictors and least significant parts.
  - Alongside: [manifest](5-1-96k.expected.json), [report](5-1-96k.report.json).
- [`7-1-two-sets.dts`](7-1-two-sets.dts): DTS; origin not recorded.
  - Three units of two channel sets: a 5.1 set with the side surround pair and a set of the rear pair, which form 7.1.
  - Alongside: [manifest](7-1-two-sets.expected.json), [report](7-1-two-sets.report.json).
- [`adaptive-prediction.dts`](adaptive-prediction.dts): DTS; origin not recorded.
  - Three units of three channels with adaptive predictors of the orders 1, 2 and 15.
  - Alongside: [manifest](adaptive-prediction.expected.json), [report](adaptive-prediction.report.json).
- [`band-crc-1.dts`](band-crc-1.dts): DTS; origin not recorded.
  - Three units whose band data holds a CRC-16 at the end of the most significant part of every segment.
  - Alongside: [manifest](band-crc-1.expected.json), [report](band-crc-1.report.json).
- [`band-crc-2.dts`](band-crc-2.dts): DTS; origin not recorded.
  - Three units whose band data holds a CRC-16 at the end of the most and the least significant part of every segment.
  - Alongside: [manifest](band-crc-2.expected.json), [report](band-crc-2.report.json).
- [`band-crc-3.dts`](band-crc-3.dts): DTS; origin not recorded.
  - Three units whose band data holds a CRC-16 at the end of the parts of band 0 and of the extension bands, of which there are none of every segment.
  - Alongside: [manifest](band-crc-3.expected.json), [report](band-crc-3.report.json).
- [`band-crc-mismatch.dts`](band-crc-mismatch.dts): DTS; origin not recorded.
  - Three units with a CRC-16 after each most significant part, one bit flipped inside a sample of the second unit's second segment.
  - Alongside: [manifest](band-crc-mismatch.expected.json), [report](band-crc-mismatch.report.json).
- [`beside-core.dts`](beside-core.dts): DTS; origin not recorded.
  - Three units of a stereo core frame and a lossless set whose channels are all coded without the core.
  - Alongside: [manifest](beside-core.expected.json), [report](beside-core.report.json).
- [`channel-order.dts`](channel-order.dts): DTS; origin not recorded.
  - Three units of five channels whose coded order is a permutation that is not its own inverse.
  - Alongside: [manifest](channel-order.expected.json), [report](channel-order.report.json).
- [`channel-order-invalid.dts`](channel-order-invalid.dts): DTS; origin not recorded.
  - Three units; the second's original channel order names channel 1 twice, so it is no permutation.
  - Alongside: [manifest](channel-order-invalid.expected.json), [report](channel-order-invalid.report.json).
- [`cut-last-unit.dts`](cut-last-unit.dts): DTS; origin not recorded.
  - Thirty-three silent units of which the file ends inside the last one.
  - Alongside: [manifest](cut-last-unit.expected.json), [report](cut-last-unit.report.json).
- [`decoding-delay.dts`](decoding-delay.dts): DTS; origin not recorded.
  - Three units whose asset descriptor states a decoding delay of one frame for the lossless decoder.
  - Alongside: [manifest](decoding-delay.expected.json), [report](decoding-delay.report.json).
- [`fixed-prediction.dts`](fixed-prediction.dts): DTS; origin not recorded.
  - Three units of three channels predicted with fixed predictors of the orders 1, 2 and 3.
  - Alongside: [manifest](fixed-prediction.expected.json), [report](fixed-prediction.report.json).
- [`hybrid.dts`](hybrid.dts): DTS; origin not recorded.
  - Three units whose lossless set is coded with hybrid Rice codes: large samples every 50 are listed and coded linearly.
  - Alongside: [manifest](hybrid.expected.json), [report](hybrid.report.json).
- [`in-mp4.mp4`](in-mp4.mp4): MP4; origin not recorded.
  - Three units of a core frame and a lossless set in MP4 with a dtsh sample entry.
  - Alongside: [manifest](in-mp4.expected.json), [report](in-mp4.report.json).
- [`joint-first-segment.dts`](joint-first-segment.dts): DTS; origin not recorded.
  - Three units whose first segment has one linear parameter set for both channels, with adaptive orders 1 and 5, which two later segments reuse.
  - Alongside: [manifest](joint-first-segment.expected.json), [report](joint-first-segment.report.json).
- [`linear.dts`](linear.dts): DTS; origin not recorded.
  - Three units whose lossless set is coded with linear codes, the left channel silent (codes of 0 bits), in four segments.
  - Alongside: [manifest](linear.expected.json), [report](linear.report.json).
- [`long-band-crc.dts`](long-band-crc.dts): DTS; origin not recorded.
  - Sixteen units of a stereo set with CRC-16 words after the most significant part, for the sweeps of the damage harness.
  - Alongside: [manifest](long-band-crc.expected.json), [report](long-band-crc.report.json).
- [`lsb-adjustment.dts`](lsb-adjustment.dts): DTS; origin not recorded.
  - Three units whose channels had bits removed in authoring: 2 of a least significant part of 4 bits, and 3 of a channel without one.
  - Alongside: [manifest](lsb-adjustment.expected.json), [report](lsb-adjustment.report.json).
- [`lsb-crc-not-compared.dts`](lsb-crc-not-compared.dts): DTS; origin not recorded.
  - Three units with CRC-16 words after both parts, one bit flipped in a least significant part of the second unit: that CRC-16 is not compared.
  - Alongside: [manifest](lsb-crc-not-compared.expected.json), [report](lsb-crc-not-compared.report.json).
- [`lsb-fixed-width.dts`](lsb-fixed-width.dts): DTS; origin not recorded.
  - Three units with least significant parts of the fixed width of 4 bits the common header gives.
  - Alongside: [manifest](lsb-fixed-width.expected.json), [report](lsb-fixed-width.report.json).
- [`lsb-widths.dts`](lsb-widths.dts): DTS; origin not recorded.
  - Three units with least significant parts of 3 bits in one channel and 1 bit in the other.
  - Alongside: [manifest](lsb-widths.expected.json), [report](lsb-widths.report.json).
- [`mono-44k.dts`](mono-44k.dts): DTS; origin not recorded.
  - Three units of one channel at 44.1 kHz.
  - Alongside: [manifest](mono-44k.expected.json), [report](mono-44k.report.json).
- [`nine-channels.dts`](nine-channels.dts): DTS; origin not recorded.
  - Three units of two lossless sets without a core, of eight channels and of one: more channels than the analyzer decodes.
  - Alongside: [manifest](nine-channels.expected.json), [report](nine-channels.report.json).
- [`order-15-7-1.dts`](order-15-7-1.dts): DTS; origin not recorded.
  - Three units of eight channels, each with an adaptive predictor of the order 15.
  - Alongside: [manifest](order-15-7-1.expected.json), [report](order-15-7-1.report.json).
- [`out-of-range.dts`](out-of-range.dts): DTS; origin not recorded.
  - Three units whose 16-bit set states samples beyond 16 bits, which a decoder confines to the storage width.
  - Alongside: [manifest](out-of-range.expected.json), [report](out-of-range.report.json).
- [`pairs.dts`](pairs.dts): DTS; origin not recorded.
  - Three units of four channels in two pairs decorrelated with a positive coefficient (7 eighths) and a negative one (-4 eighths).
  - Alongside: [manifest](pairs.expected.json), [report](pairs.report.json).
- [`pairs-lsb-7-1.dts`](pairs-lsb-7-1.dts): DTS; origin not recorded.
  - Three units of eight channels in four decorrelated pairs with least significant parts of 4 bits.
  - Alongside: [manifest](pairs-lsb-7-1.expected.json), [report](pairs-lsb-7-1.report.json).
- [`parameter-reuse.dts`](parameter-reuse.dts): DTS; origin not recorded.
  - Three units of eight segments in which most reuse the parameters of the one before, those of segment 0 with the first samples coded with the parameter of part 1 (adaptive orders 3 and 5).
  - Alongside: [manifest](parameter-reuse.expected.json), [report](parameter-reuse.report.json).
- [`prediction-clip.dts`](prediction-clip.dts): DTS; origin not recorded.
  - Three units of a full-scale signal whose predictions leave the 24-bit range and are clipped to it (8.5.4).
  - Alongside: [manifest](prediction-clip.expected.json), [report](prediction-clip.report.json).
- [`reflection-index-invalid.dts`](reflection-index-invalid.dts): DTS; origin not recorded.
  - Three units; the second states a reflection coefficient index of -128, which the table of 8.5.4 does not hold.
  - Alongside: [manifest](reflection-index-invalid.expected.json), [report](reflection-index-invalid.report.json).
- [`residual-coded.dts`](residual-coded.dts): DTS; origin not recorded.
  - Three units without a core whose lossless set states that its channels are coded against a core.
  - Alongside: [manifest](residual-coded.expected.json), [report](residual-coded.report.json).
- [`residual-coded-beside-core.dts`](residual-coded-beside-core.dts): DTS; origin not recorded.
  - Three units of a stereo core frame and a lossless set whose channels are coded against the core.
  - Alongside: [manifest](residual-coded-beside-core.expected.json), [report](residual-coded-beside-core.report.json).
- [`rice.dts`](rice.dts): DTS; origin not recorded.
  - Three units without a core, each a lossless frame of a stereo 24-bit set coded with Rice codes in two segments of 256 samples.
  - Alongside: [manifest](rice.expected.json), [report](rice.report.json).
- [`segment-overrun.dts`](segment-overrun.dts): DTS; origin not recorded.
  - Three units; in the second, the navigation index gives the second segment one byte too few, so its codes run past its end.
  - Alongside: [manifest](segment-overrun.expected.json), [report](segment-overrun.report.json).
- [`segment-short.dts`](segment-short.dts): DTS; origin not recorded.
  - Three units; in the second, the first segment has one byte more than its codes fill.
  - Alongside: [manifest](segment-short.expected.json), [report](segment-short.report.json).
- [`segment-types.dts`](segment-types.dts): DTS; origin not recorded.
  - Three units of eight segments of 64 samples, each segment with another code: linear, Rice, hybrid Rice, and both with one parameter set for all channels.
  - Alongside: [manifest](segment-types.expected.json), [report](segment-types.report.json).
- [`sets-differ.dts`](sets-differ.dts): DTS; origin not recorded.
  - Three units of two lossless sets without a core, the first of 24 bits and the second of 20.
  - Alongside: [manifest](sets-differ.expected.json), [report](sets-differ.report.json).
- [`silence-7-1.dts`](silence-7-1.dts): DTS; origin not recorded.
  - Three units of eight silent channels coded with linear codes of 0 bits.
  - Alongside: [manifest](silence-7-1.expected.json), [report](silence-7-1.report.json).
- [`two-sets-16-bit.dts`](two-sets-16-bit.dts): DTS; origin not recorded.
  - Three units of two channel sets of 16 bits, 5.1 and the rear pair, with each code in one of four segments: the parameters are one bit wider than in a frame of one set.
  - Alongside: [manifest](two-sets-16-bit.expected.json), [report](two-sets-16-bit.report.json).
