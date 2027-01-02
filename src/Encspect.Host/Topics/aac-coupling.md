---
id: aac-coupling
title: Coupling channel elements in AAC
related: aac-raw-data-blocks, intensity-stereo, ac3-coupling, tns
references: ISO/IEC 14496-3 4.4.2, 4.6.8.3; ISO/IEC 13818-7:2006/Cor.1:2009 12.3.3
---

**The problem.** Several channels can share a sound, such as a reverberation or the high frequencies of a wide source. Coding it once for every channel spends bits on the same signal several times.

**How it works.** A coupling channel element (CCE) codes that signal once, as a channel of its own, and names the single channel and channel pair elements it is added to, its targets. A list of gain elements for each target, by scalefactor band or one for all bands, says how loud it is there: the gain is cc_scale to the power of minus the gain element, with cc_scale one of 2^(1/8), 2^(1/4), 2^(1/2) or 2. The minus is what the corrigendum of ISO/IEC 13818-7 prints; ISO/IEC 14496-3 prints the exponent without it. An independently switched element has its own window sequence and is added after the inverse transform. A dependently switched one uses the targets' windows and is added to their spectrum, before or after TNS.

**Where it applies.** AAC Main, LC and LTP; the error resilient object types have no coupling channel elements, and AAC LTP allows only independently switched ones.

**What you see.** The coupling channel element of each raw data block with its fields and targets; in the statistics the share of blocks that hold one, how they are switched and the range of their gains; and as graphs the switching and the highest gain of each unit.
