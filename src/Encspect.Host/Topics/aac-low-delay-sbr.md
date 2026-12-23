---
id: aac-low-delay-sbr
title: AAC low delay SBR
related: sbr, aac-enhanced-low-delay, aac-object-types
references: ISO/IEC 14496-3 4.6.19, 4.6.20.4
---

**The problem.** Spectral band replication rebuilds the high band from the low one, but its filter bank and frame grid add delay: HE-AAC looks six QMF slots ahead, and its envelopes may start and end off the frame's borders. Low delay SBR, used by ER AAC ELD, removes that delay.

**How it differs.** The frame is locked to the core's: 16 time slots for a core frame of 512 samples, 15 for 480, one envelope border unit per QMF slot (HE-AAC counts two). The generator of the high band has no look-ahead (an offset of two slots instead of eight), and the filter banks are complex low delay banks with their own window, so the bands are the same 32 and 64 as in HE-AAC but the delay is smaller: 64.5 samples at the output rate with dual rate and 32 with downsampled SBR, measured on Encspect's filter banks (HE-AAC has 962 and 481), which the report states as SBR Delay. In a stream with low delay MPEG Surround, SBR uses that tool's filter bank instead, and the delay is 256.5 samples (128 downsampled).

**The grid.** Only two frame classes exist. FIXFIX divides the frame into one, two or four envelopes of equal length. LD_TRAN sets one border by a 4-bit position that Table 4.198 maps to two or three envelopes and the one that starts the transient. The noise floor has one or two parts.

**Two output modes.** In dual-rate mode the SBR output has twice the core's rate, from the 64-band synthesis; in downsampled mode the output stays at the core's rate and only the lowest 32 bands are synthesized, so the rebuilt band lies inside the core's.

**What you see in a file.** After the channel elements, one low_delay_sbr_data for each single channel and channel pair element: an optional 10-bit CRC, an optional sbr_header (otherwise the one of the configuration holds) and the envelope and noise data of SBR with the grid above. Its length is not stated; it ends where its syntax does.

**Where it is specified.** ISO/IEC 14496-3 4.6.19 (Tables 4.196 to 4.198 and the filter bank of Table 4.A.90) and 4.6.20.4.
