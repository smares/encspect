---
id: aac-error-resilience
title: AAC error resilience tools
related: aac-section-data-and-codebooks, aac-object-types, aac-raw-data-blocks, long-term-prediction, aac-windows-and-blocks
references: ISO/IEC 14496-3 4.4.2.3, 4.5.2.4, 4.6.16, 4.6.17
---

**The problem.** A bit error in AAC's ordinary syntax can derail the rest of a block: the lengths of sections and codewords are not stated, so one wrong codeword shifts everything after it. The error resilient object types (ER AAC LC, LTP and LD) are for channels where that happens, and they add four things.

**Order by sensitivity.** An access unit has no element IDs; its elements follow the channel configuration, and each element's data is regrouped into instances of the error sensitivity categories: the side information both channels share, then for each channel its side information, its RVLC scalefactors, its TNS data and its spectral data. A protection layer can then guard the instances that matter most.

**Virtual codebooks.** Section data may name codebooks 16 to 31, which decode as codebook 11 but promise a largest value (15 for 16, up to 2,047 for 31), so a value above it shows an error.

**RVLC.** Scalefactors, intensity positions and noise energies use a reversible code whose codewords read the same from both ends, with the last values stated, so that decoding can start from the end of the data; escapes for differences beyond 6 come in a separate Huffman-coded part.

**Codeword reordering (HCR).** Spectral codewords are sorted by codebook and place and written into segments, the most important at the segments' starts, so that an error spreads little.

**What you see.** The three flags in the configuration, the RVLC and reordered-data headers in each channel stream, the lengths they state, and the ER AAC LD windows of 512 or 480 lines, whose window shape 1 is a low-overlap window. Encspect reads the data forward, checks the lengths and the stated end values, and breaks the block where one fails; it conceals nothing.
