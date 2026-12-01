---
id: usac-noise-filling
title: Noise filling (USAC)
related: usac, usac-arithmetic-coding, noise-substitution
references: ISO/IEC 23003-3 7.2 (noise filling); libxaac decoder/ixheaacd_arith_dec.c
---

**The problem.** At low bitrates an encoder quantizes the weak lines of a spectrum to zero. The decoder then outputs holes, which sound hollow and make the sound change in character from frame to frame as lines drop in and out.

**How it works.** With noise filling the decoder replaces the zeros above a start line by random values of a level the encoder states. The channel stream carries a noise_level of three bits and a noise_offset of five, which together set the amplitude of the noise and shift the scalefactors of the bands it fills; the noise is generated from a seed, so it is deterministic. The tool is switched on for an element in its configuration (noiseFilling), and only then does a frequency domain channel stream carry the two fields. It differs from the perceptual noise substitution of AAC, which replaces whole bands that the encoder codes as noise and sends their energy: noise filling touches only the zeros between coded values.

**What you see.** Noise Level and Noise Offset in a frequency domain channel stream, and in the statistics the share of channel streams whose noise level is above 0, as a "Noise Filling" figure and a flag series. The analyzer reads the fields and does not generate noise.

**Where it is specified.** ISO/IEC 23003-3 describes the tool in the decoding of the frequency domain core.
