---
id: usac-mpeg-surround
title: MPEG Surround 2-1-2
related: usac, parametric-stereo, sbr, mid-side-stereo
references: ISO/IEC 23003-3 5.2 (Mps212Config), 7.11 (Mps212Data); libxaac decoder/ixheaacd_mps_parse.c
---

**The problem.** At very low bitrates a pair of channels costs almost twice a single one, though much of what separates the two is level and correlation, which are cheap to describe.

**How it works.** MPEG Surround 2-1-2 codes a pair as a mono downmix, carried as one core channel, and parameters that tell the decoder how to rebuild two channels from it in the QMF domain: the level difference between the channels (CLD), their correlation (ICC) and, with phase coding, their phase differences (IPD), for each of a number of parameter bands (28, 20, 14, 10, 7, 5 or 4). A frame holds one to eight parameter sets, each valid from a time slot; every set is coded across frequency or time, as pairs of sets, with Huffman codes or as plain values, and a mode per set says whether it is new, kept or interpolated. Smoothing data and temporal shaping data refine the result. stereoConfigIndex 1 sends the downmix alone, 2 adds a residual as a second core channel and 3 codes the downmix and a residual as the pseudo left and right channels of bsPseudoLr. The parameters follow the SBR data of the pair, since the decoder applies them to the QMF samples SBR leaves.

**What you see.** An MPEG Surround Data node with its length, a count of the frames by their number of parameter sets and the share of frames with phase coding.

**Where it is specified.** ISO/IEC 23003-3 specifies the 2-1-2 mode and refers to ISO/IEC 23003-1 for MPEG Surround.
