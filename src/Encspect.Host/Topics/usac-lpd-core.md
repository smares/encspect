---
id: usac-lpd-core
title: The linear prediction domain core (USAC)
related: usac, usac-acelp, usac-bass-postfilter, usac-forward-aliasing-cancellation, usac-arithmetic-coding
references: ISO/IEC 23003-3 5.3.2 (lpd_channel_stream), 7.10 to 7.13, 7.15; libxaac decoder/ixheaacd_acelp_bitparse.c, ixheaacd_lpc_dec.c
---

**The problem.** A transform coder spreads its quantization noise evenly in the shape of the masking threshold, which suits music but wastes bits on speech, whose spectrum is a smooth envelope with harmonics that a speech codec models far better.

**How it works.** The linear prediction domain core codes a frame of 1,024 samples as four quarters. For each quarter lpd_mode picks an ACELP frame, a speech codec that excites an LPC filter with an adaptive codebook of the past excitation and an algebraic codebook of pulse positions, or a TCX frame over one, two or all four quarters, which transforms the LPC residual with the same arithmetic coder as the frequency domain core and shapes its noise with the LPC filter's envelope. The 26 combinations are the 26 values of lpd_mode. The LPC filters of the frame are sent once, as vector-quantized indexes, LPC4 always absolute and the others absolute or relative to another filter, and acelp_core_mode sets the bit rate of the ACELP frames. A bass postfilter reduces noise between the low harmonics.

**What you see.** An LPD Channel Stream with its LPD Mode, ACELP and TCX frames, the LPC data and, where the core changes, FAC data; in the statistics the share of channel streams by core and the lpd_modes as "Core Modes" and "LPD Modes" series. The TCX frames add "TCX Global Gain" (each step is a factor of 10^(1/28) in amplitude, about 0.71 dB) and "TCX Noise Factor" (a higher index is quieter noise) as numeric series, and the LPC filters add "LPC Quantizer Modes": absolute, or relative to another filter or to the mean of two.

**Where it is specified.** ISO/IEC 23003-3 describes the core with its tools.
