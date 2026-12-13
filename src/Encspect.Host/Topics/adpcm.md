---
id: adpcm
title: ADPCM in WAV and AIFF-C
related: wave-compressed-formats, aiff-c-compression, pcm-samples
references: IMA Digital Audio Focus and Technical Working Groups, Recommended Practices for Enhancing Digital Audio Compatibility in Multimedia Systems, version 3.00 (1992); Microsoft, Multimedia Data Standards Update, April 1994 (Microsoft ADPCM and IMA ADPCM WAVE types); Apple, QuickTime File Format Specification (IMA 4:1)
---

**The problem.** Sixteen-bit samples are large, and neighboring samples of audio are close to each other. ADPCM (adaptive differential pulse-code modulation) stores each sample as a small code, 4 bits here, of the difference from a prediction, so the audio takes a quarter of the space of PCM and cannot be restored exactly.

**How it works.** The decoder predicts the next sample, adds the code times a step size, and adapts the step to the codes it reads. IMA ADPCM predicts the previous sample and keeps a step index into a table of 89 sizes that each code moves up or down. Microsoft ADPCM predicts from the two previous samples with a pair of coefficients that the block chooses from a list in the format chunk, and keeps a delta that each code scales. Each block starts with a header that restarts the state, so a damaged block harms only itself: IMA's holds the first sample and the step index of each channel, Microsoft's a predictor index, a delta and the two last samples. QuickTime's IMA 4:1 (AIFF-C `ima4`) packs 64 samples and a 2-byte header of a 9-bit predictor and a 7-bit step index into 34 bytes for each channel.

**What you see.** The format chunk's samples per block and, for Microsoft ADPCM, its list of coefficient pairs; a duration from the samples the blocks hold (the `fact` chunk's count, where it is smaller, trims it); and, for Microsoft ADPCM, how often each block chooses each predictor.
