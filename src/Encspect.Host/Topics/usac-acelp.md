---
id: usac-acelp
title: ACELP frames (USAC)
related: usac-lpd-core, usac-forward-aliasing-cancellation, usac-bass-postfilter
references: ISO/IEC 23003-3 5.4 (acelp_coding, Table 40 of the 2020 edition), 7.13; libxaac decoder/ixheaacd_acelp_*.c, ixheaacd_lpd.c
---

**The problem.** Speech repeats: voiced sounds are a train of pitch pulses shaped by the vocal tract. A transform coder spends many bits describing that repetition line by line; a speech coder predicts it from the signal's own past.

**How it works.** Algebraic code-excited linear prediction rebuilds an excitation signal for an LPC synthesis filter in subframes of 64 samples, four to a frame of 256 (three to a frame of 192 at a core frame of 768 lines). Each subframe sends an adaptive codebook index, the pitch lag, which picks a stretch of the past excitation (in fractions of a sample), a flag for a long-term filter, an algebraic codebook index, which places a few signed pulses on a sparse grid, and a gain index for both contributions. The mean energy of the frame is sent once. The bits the algebraic codebook gets, 20 to 64 per subframe in conforming streams (acelp_core_mode 0 to 5; the syntax also defines 12 and 16 bits for modes 6 and 7), come from acelp_core_mode, which sets the bitrate of all ACELP frames of the channel stream. The decoder adds the two contributions, runs the sum through the LPC filter and de-emphasizes the result.

**What you see.** An ACELP Frame node with its size in bits inside the LPD Channel Stream, and ACELP counts in the LPD Modes statistics. "ACELP Core Modes" names each mode by the bits of its algebraic codebook index, and "ACELP Pitch Lag" gives the mean adaptive codebook lag of each unit in samples of the core's rate. Where an ACELP frame meets a transform frame, the stream carries forward aliasing cancellation data.

**Where it is specified.** ISO/IEC 23003-3 specifies the syntax and the decoding of the excitation.
