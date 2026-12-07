---
id: aac-frame-length-960
title: AAC frames of 960 samples
related: aac-windows-and-blocks, aac-object-types, sbr, parametric-stereo
references: ISO/IEC 14496-3 4.4.1, 4.5.2.2.5.2, 4.5.4, 4.6.11.3, 4.6.18
---

**The problem.** A speech coder such as MPEG-4 CELP works in frames of 10 to 40 ms, and 1024 samples last 21.3 ms at 48 kHz: the two frame lengths rarely meet, so a combined stream would need very long super-frames. The standard offers a second AAC frame length for that: 960 samples, which last 20 ms at 48 kHz and 30 ms at 32 kHz (Table 4.94).

**What changes.** frameLengthFlag in GASpecificConfig is 1. The filter bank transforms 960 lines over windows of 1,920 samples, or eight short windows of 120 lines over 240, with the window formulas of 4.6.11.3 and the scalefactor band tables for 960 and 120 lines (the bracketed values of Tables 4.147 to 4.159). Everything else (Huffman codebooks, sections, scalefactors, stereo, noise substitution, TNS, long-term prediction) works as for 1,024 lines, on those tables. SBR over such a core has 15 time slots (30 QMF slots) in a frame instead of 16 (32), and so has parametric stereo.

**What you see in a file.** The Frame Length field of the configuration reads 960 samples, every block counts 960 samples at the core's rate (1,920 at SBR's output rate), and the band tables are the 960 ones: there are 40 to 49 long bands at most rates. Only the configuration says so: an ADTS header has no such flag, so a stream in ADTS or ADIF always has 1,024 samples.

**Where it is specified.** ISO/IEC 14496-3 4.4.1 (frameLengthFlag), 4.5.2.2.5.2 (frame length adaptation), 4.5.4 (the band tables), 4.6.11.3 (the windows) and 4.6.18 (numTimeSlots of SBR).
