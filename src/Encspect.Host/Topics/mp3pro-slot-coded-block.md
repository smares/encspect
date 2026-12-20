---
id: mp3pro-slot-coded-block
title: Slot-coded block (mp3PRO)
related: mp3pro, sbr, replicated-bands
references: Encspect's test files; no counterpart in ISO/IEC 14496-3
---

**What it is.** Besides the levels of its envelopes and noise floors, an mp3PRO channel can carry a block of coded values for some bands and time slots. ISO/IEC 14496-3 has no such block, so the analyzer's reading of it comes from Encspect's test files and the black-box comparison with Musicmatch 10, not from a specification.

**How it works.** After a channel's noise floor data an mp3PRO element has one bit that says whether a slot-coded block follows. If so, it has one to four components. Each names a first band, one to four bands, a range (the second 9 time slots of the frame, the first 9 or all 18; a range code of 0 is not allowed) and whether the values fade, and each band then has a width bit, a 5-bit scale index and one value per time slot. A value is a magnitude of 3 or 4 bits, which the width bit chooses, followed by a sign bit only when the magnitude is not 0. A block that runs past the element makes the element unreadable.

**What the decoder does with it.** Encspect's decoder applies the values after the envelope adjustment: for each band and slot it scales the value by the band's scale index and the width, fades it in (or out, in the last 9 slots of a fading component) over ten slots, and crossfades it into the band's existing value. With this, its output agrees with Musicmatch 10's within 2 LSB on the files of the comparison, which have such blocks. What the encoder intends the values for is not shown by the files, so the analyzer names no purpose.

**What you see.** The channel's "Slot-Coded Block" node says how many components the block has and how many bits it takes, and the "Slot-Coded Blocks" statistic and series tell in how many channels of the stream's frames it occurs. In Encspect's test files, all 21 mp3PRO encodes (Nero Burning ROM 2026's mp3PRO plug-in 28.0.1.3, Musicmatch Jukebox 10's plug-in 10.0.4033, iMPload 1.0 and Adobe Audition 3.0; constant bit rates from 18 to 96 kbit/s and quality-based variable bit rate) have the block in 13.7 to 28.7 percent of their channels, and none lacks it; the figures are in each file's statistics. The analyzer does not use this for anything.
