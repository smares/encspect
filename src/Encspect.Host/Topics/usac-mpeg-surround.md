---
id: usac-mpeg-surround
title: MPEG Surround 2-1-2
related: usac, parametric-stereo, sbr, mid-side-stereo
references: ISO/IEC 23003-3 5.2 (Mps212Config), 7.11 (Mps212Data); ISO/IEC 14496-3 4.4.2 (ELDSpecificConfig, ldsac_extension_data); ISO/IEC 23003-2 7.14.2, Annex B; libxaac decoder/ixheaacd_mps_parse.c, ixheaacd_ld_mps_config.c
---

**The problem.** At very low bitrates two channels cost almost twice one, though level and correlation, which are cheap to describe, make up much of the difference.

**How it works.** MPEG Surround 2-1-2 codes a pair as a mono downmix, carried as one core channel, and parameters that tell the decoder how to rebuild two channels from it in the QMF domain: the level difference between the channels (CLD), their correlation (ICC) and, with phase coding, their phase differences (IPD), for a number of parameter bands. A frame holds parameter sets, each valid from a time slot and coded across frequency or time. In Extended HE-AAC, stereoConfigIndex 1 sends the downmix alone, 2 adds a residual as a second core channel and 3 runs SBR after the upmix of those two. ER AAC ELD carries a low-delay form over a mono core (ELD v2): a configuration among the ELD extensions and a frame in an extension payload after the SBR data, with one or two parameter sets and no phase coding.

**What the decoder does.** The parameters are added up against the frames before and interpolated over the time slots; they form a matrix per band that mixes the downmix, a residual where there is one, and a decorrelated copy of the downmix into the left and right channels. In Extended HE-AAC a hybrid filter bank splits the lowest QMF bands finer; the low-delay form has none. Because the matrices start from zero and keep a memory, the output after a gap is not right at once, and the analyzer withholds it: in Extended HE-AAC a few frames, in the low-delay form at least 384 time slots (24 or 48 frames). A low-delay configuration it cannot apply decodes to the core.

**What you see.** An MPEG Surround Data node with its length, a count of the frames by their number of parameter sets and, for Extended HE-AAC, the share of frames with phase coding; for ELD v2, the share of independent frames.

**Where it is specified.** ISO/IEC 23003-3 for the 2-1-2 mode of Extended HE-AAC, which refers to ISO/IEC 23003-1; ISO/IEC 23003-2 Annex B for the low-delay form, carried as ISO/IEC 14496-3 4.4.2 says.

[MP3 Surround](mp3-surround) is a different, earlier scheme.
