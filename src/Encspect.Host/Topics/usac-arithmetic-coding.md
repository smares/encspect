---
id: usac-arithmetic-coding
title: Arithmetic coding of spectra (USAC)
related: usac, aac-section-data-and-codebooks, usac-noise-filling
references: ISO/IEC 23003-3 5.3.2 (ac_spectral_data, arith_data), 7.4, Annex C; libxaac decoder/ixheaacd_arith_dec.c
---

**The problem.** AAC codes each band of a spectrum with one of eleven fixed Huffman codebooks, chosen band by band and sent as section data. A codebook is a compromise: a symbol cannot cost less than one bit, and a band that fits no codebook well pays for it. USAC drops the codebooks for an arithmetic coder, which spends fractions of a bit per symbol and adapts to the neighborhood of the value it codes.

**How it works.** The quantized values are coded two at a time. Which of 64 probability models codes a pair depends on a context: the sizes of the pairs just below it in the same spectrum and of the pairs at the same and the next positions in the spectrum of the window before. A pair too large for the model is coded with an escape symbol and then with its value's further bit planes, each with a small model of its own; a symbol that follows an escape and ends the data stops the spectrum, and the lines after it are zero. The sign of each nonzero value follows as one bit after the arithmetic codeword. The context carries over from frame to frame, which is why a frame that is not independent cannot be read without the frame before it; arith_reset_flag clears it. The same coder codes the spectra of the transform frames (TCX) of the linear prediction domain core.

**What you see.** A channel stream's Spectral Data node holds its bits, and the statistics count the non-zero values and the share of them in pairs that used an escape. The analyzer decodes every pair, since where the data ends depends on the values.

**Where it is specified.** ISO/IEC 23003-3 7.4 describes the coder, and 5.3.2 its syntax; the tables of probability models (Annex C) are part of the standard and are the same in every conforming decoder.
