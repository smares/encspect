---
id: usac-harmonic-transposer
title: Harmonic transposer (eSBR)
related: sbr, usac
references: ISO/IEC 23003-3 (enhanced SBR); libxaac decoder/ixheaacd_hbe_trans.c
---

**The problem.** The patching of plain SBR copies bands of the low spectrum upward as they are. A copy shifts every partial of a tonal sound by the same distance, so the partials of the copy no longer sit at whole multiples of the pitch, and at low bitrates that can sound rough.

**How it works.** The harmonic transposer builds the high band from the low band by transposing instead of copying: each partial lands at an integer multiple, 2, 3 or 4, of its own frequency, so a partial at 1 kHz becomes one at 2, 3 or 4 kHz and the series of partials stays harmonic. The decoder does this in the QMF domain: it multiplies the phase of the low band's samples by the factor and normalizes their magnitude, and, where the frame's pitch is high enough, adds products of neighboring bands. The high band's patches are taken from these products, and the envelope adjustment of SBR shapes them as usual. The configuration enables the tool per element (harmonicSBR), each frame says by its patching mode whether it uses it, and the frame states the pitch in bins that steers the cross terms. With the tool enabled the decoder delays the low band by 32 QMF slots.

**What you see.** The "Harmonic Transposer" statistic and series count the SBR frames that use it, and the "Transposer Pitch" statistic and series give the highest pitch in bins that a harmonic frame states; the frame's SBR data holds sbr_patching_mode and the pitch, which the analyzer reads without showing them as nodes. The analyzer decodes the QMF-based transposer, the one libxaac runs by default; libxaac's decoder also offers a DFT-based transposer as an option (its high quality eSBR mode), which the analyzer does not decode yet.

**Where it is specified.** ISO/IEC 23003-3 describes enhanced SBR and its transposer.
