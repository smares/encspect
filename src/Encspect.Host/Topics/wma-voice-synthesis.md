---
id: wma-voice-synthesis
title: Windows Media Audio Voice synthesis
related: wma-voice, wma-voice-frames, line-spectral-pairs, linear-prediction, long-term-prediction
references: Encspect's decoding description docs/design/wma-voice-decoding.md (Microsoft has published no specification); FFmpeg 6.1.1 and Microsoft's decoder run as black boxes
---

**The problem.** A frame carries a handful of indexes, not samples. The decoder has to turn them into 160 samples of speech that continue the frame before.

**How it works.**

- The filter: each frame's LSP indexes are looked up in tables, added to the mean LSPs, kept in order and at least a minimum apart, and converted to the coefficients of a synthesis filter. Where a superframe sends residual LSPs, the frames' LSPs are interpolated between the last frame's and the new ones.
- The excitation: the adaptive codebook repeats the excitation of one pitch ago, interpolated to a fraction of a sample, and the fixed codebook adds pulses (or comfort noise in a silence frame). Each is scaled by a gain whose index is predicted from the frames before.
- The synthesis: the sum runs through the filter.
- The postfilter, where the codec data enables it, sharpens the formants and the pitch of the result, flattens its level and removes a low-frequency offset; a denoise filter works on the spectrum of the signal in 80-sample halves.

**What you see in a file.** The decoded samples, as 32-bit floats with the verification of the Decoding view. Of the synthesis the nodes show the pitch, the frame types and the excitation gain, the scale of the codebook vector: the gain table of a silence or hardcoded frame, or the predicted fixed codebook gain of the others, in dB relative to a gain of 1, as a statistic and a graph.

**In Encspect's test files.** The analyzer's output agrees with FFmpeg 6.1.1's to at least 82 dB (the signal over the difference) in the files of Microsoft's encoder and of the hand-built files, and with Microsoft's decoder to 15 to 23 dB in the six Windows files, after both are rounded to 16 bits. The difference is spread over every band and every frame type, and where it comes from is only partly located (probes with hand-built files found a filter that depends on the line spectral pairs and a gain control per half frame on the frames of hardcoded sets, whose exact taps are not known; see the format's documentation); the analyzer follows FFmpeg's reading of the format. The analyzer does not use this.
