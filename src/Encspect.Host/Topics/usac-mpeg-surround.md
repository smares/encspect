---
id: usac-mpeg-surround
title: MPEG Surround 2-1-2
related: usac, parametric-stereo, sbr, mid-side-stereo
references: ISO/IEC 23003-3 5.2 (Mps212Config), 7.11 (Mps212Data); ISO/IEC 14496-3 4.4.2 (ELDSpecificConfig, ldsac_extension_data); ISO/IEC 23003-2 7.14.2, Annex B; libxaac decoder/ixheaacd_mps_parse.c, ixheaacd_ld_mps_config.c
---

**The problem.** At very low bitrates a pair of channels costs almost twice a single one, though much of what separates the two is level and correlation, which are cheap to describe.

**How it works.** MPEG Surround 2-1-2 codes a pair as a mono downmix, carried as one core channel, and parameters that tell the decoder how to rebuild two channels from it in the QMF domain: the level difference between the channels (CLD), their correlation (ICC) and, with phase coding, their phase differences (IPD), for a number of parameter bands. A frame holds parameter sets, each valid from a time slot; every set is coded across frequency or time with Huffman codes or as plain values. Smoothing and temporal shaping data refine the result. In xHE-AAC, stereoConfigIndex 1 sends the downmix alone, 2 adds a residual as a second core channel and 3 codes the same two core channels but runs SBR after the upmix. ER AAC ELD carries a low-delay form over a mono core (ELD v2): a configuration among the ELD extensions and a frame in an extension payload after the SBR data, with one or two parameter sets and no phase coding.

**What the decoder does.** The parameters are added up against the frames before, mapped to the parameter bands and interpolated over the time slots; they form a matrix per band that mixes the downmix, a residual where there is one, and a decorrelated copy of the downmix into the left and right channels. In xHE-AAC a hybrid filter bank splits the lowest QMF bands finer; the low-delay form has none. Because the matrices start from zero and keep a memory, the output after a gap is not right at once, and the analyzer withholds it: in xHE-AAC a few frames, in the low-delay form at least 384 time slots (24 or 48 frames). It decodes the xHE-AAC form (stereoConfigIndex 1 to 3) and the low-delay form over a mono core; a configuration of the latter it cannot apply decodes to the core.

**What you see.** An MPEG Surround Data node with its length, a count of the frames by their number of parameter sets and, for xHE-AAC, the share of frames with phase coding; for ELD v2, the share of independent frames.

**Where it is specified.** ISO/IEC 23003-3 for the 2-1-2 mode of xHE-AAC, which refers to ISO/IEC 23003-1; ISO/IEC 23003-2 Annex B for the low-delay form, carried as ISO/IEC 14496-3 4.4.2 says.

[MP3 Surround](mp3-surround) is a different, earlier scheme.
