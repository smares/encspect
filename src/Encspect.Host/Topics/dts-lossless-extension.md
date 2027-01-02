---
id: dts-lossless-extension
title: DTS lossless extension (XLL)
related: dts-lossless-coding, dts-extension-substream, dts-channel-arrangements, crc, bitrate-modes
references: ETSI TS 102 114 V1.6.1 (2019-08), clause 8; MediaInfoLib v24.01 File_Dts.cpp; the real files of check_dts_hd_samples.py (FFmpeg sample archive, A-codecs/DTS/dts)
---

**The problem.** A lossy core cannot give back the source exactly. DTS-HD Master Audio adds a lossless layer (XLL): what the core gets wrong, or the whole signal.

**How it works.** A frame starts with the sync word 0x41A29547 and a common header with a CRC-16, followed by:

- a sub-header for each channel set (CRC-16 each): channels, resolution and storage width, sampling frequency, downmix coefficients, a channel mask and, per frequency band, the decoder's parameters (pairwise decorrelation, predictors, reflection coefficients, sizes of the least significant parts);
- the navigation index (NAVI, CRC-16): the size of each segment of the band data per frequency band and channel set;
- the band data. Above 96 kHz it holds two bands, which a filter the specification does not give joins. Each band has its own split into most and least significant parts and its own bit width adjustment.

A frame is cut into segments of equal length. A fixed or adaptive predictor estimates each sample, and the residual is coded per channel with Rice codes, hybrid Rice codes (large samples listed apart) or linear codes,, with parameters a segment can reuse. A set can also store the lowest sample bits uncoded.

Channel sets form a hierarchy. The 7.1 stream of the FFmpeg sample archive ("Master Audio 7.1.dts") is a primary 5.1 set plus a set of the two rear channels. A set's residual bits say whether it carries the original audio or its difference from the core.

**What you see.** Each sub-header, the navigation index, every CRC-16 verdict, and the source resolution, sampling frequency and layout.

**What the decoder does.** It undoes the prediction and pairwise decorrelation and adds the core, decoded in integers, where a channel is coded against it. The specification gives the core in floating point only; the integer form was found by comparison with FFmpeg. Where channels are coded against the core, a stream cut out of a longer one is not exact at its start: up to about a quarter of a second in the cuts checked.

**DTS:X.** No specification describes DTS:X. MediaInfo reads 0x02000850 and 0xF14000D1 as DTS:X and 0xF14000D0 as IMAX; ffprobe 6.1.1 reads 0xF14000D0 and 0xF14000D1 as IMAX. The analyzer reads the word after the band data, at a 32-bit boundary.
