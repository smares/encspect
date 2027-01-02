---
id: dts-lossless-coding
title: DTS lossless coding: prediction and codes
related: dts-lossless-extension, linear-prediction, rice-coding
references: ETSI TS 102 114 V1.6.1 (2019-08), clause 8
---

**The problem.** The samples of a lossless frame, or their difference from the lossy core, take fewer bits when what the samples already say is removed first.

**Segments.** A frame is cut into segments of equal length. Each channel set codes the segments one after another, and a segment may take over the coding parameters of the one before.

**Prediction.** Each channel either has no predictor, a fixed one of order 1 to 3, or an adaptive one of up to 15 taps whose reflection coefficients the sub-header states. Within a channel set, pairs of channels may also be decorrelated: one is predicted from the other with a coefficient.

**Residual codes.** Each channel segment is coded with Rice codes, with hybrid Rice codes (a few large samples are listed and stored as plain numbers), or with linear codes (plain binary numbers of a fixed width).

**Lowest bits.** A channel set may store the lowest bits of each sample apart as plain numbers, the least significant part. A channel may also state a bit width adjustment: bits removed in authoring, which the lossless coding does not give back.

**What you see.** Tallies of predictor types and orders, codes, decorrelated pairs, segments, least significant parts and adjustments, and graphs of most of them over time.
