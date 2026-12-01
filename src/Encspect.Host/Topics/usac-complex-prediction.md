---
id: usac-complex-prediction
title: Complex prediction stereo
related: usac, mid-side-stereo, usac-noise-filling
references: ISO/IEC 23003-3 5.2 and 7.7 (complex prediction); libxaac decoder/ixheaacd_ext_ch_ele.c
---

**The problem.** Mid/side coding saves bits when the two channels of a pair are alike, but only when their phases agree: a signal that reaches one channel slightly later than the other, or a stereo effect that shifts phase, leaves much of the side signal behind and nothing is saved.

**How it works.** Complex prediction codes the first channel as the downmix and predicts the second, the residual, from two things: the real part of the downmix and an estimate of its imaginary part. The imaginary part is the MDST spectrum, which the decoder estimates from the MDCT of the current frame and, optionally, of the previous one; with it the predictor can follow a phase shift that a real factor alone cannot. The encoder sends a prediction coefficient for each pair of bands, for the real part and, if complex_coef is set, for the imaginary part, as Huffman-coded differences across frequency or, if delta_code_time is set, from the frame before. A direction flag chooses which channel is predicted from which, and complex_pred_all or a flag per pair of bands names the bands that use it. A pair of bands that is not predicted keeps plain left and right coding.

**What you see.** A channel pair element's Mid/Side Mask Present of 3 and a Complex Prediction Data node with the flags and the number of coefficients. The statistics count the pairs by stereo coding and the share of bands that use complex prediction.

**Where it is specified.** ISO/IEC 23003-3 describes the tool with the stereo tools of the frequency domain core.
