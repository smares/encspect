---
id: mp3pro-slot-coded-block
title: Slot-coded block (mp3PRO)
related: mp3pro, sbr, replicated-bands
references: Encspect's test files; no counterpart in ISO/IEC 14496-3
---

**What it is.** Besides the levels of its envelopes and noise floors, an mp3PRO channel can carry a block of coded values for some bands and time slots. ISO/IEC 14496-3 has no such block, and what the values do in the decoder is not shown by the files Encspect has, so the analyzer reports the block's structure and not a purpose.

**How it works.** After a channel's noise floor data an mp3PRO element has one bit that says whether a slot-coded block follows. If so, it has one to four components. Each names a first band and a count of bands, a range of 9 or 18 time slots and whether the values fade, and then carries one coded value per band and per slot, in a width of 4 or 5 bits that the band states. A range code of 0 is not allowed, and a block that runs past the element makes the element unreadable. ISO/IEC 14496-3 has no such block, so the analyzer opens its structure and shows its components, but not the meaning of each value.

**What you see.** The channel's "Slot-Coded Block" node says how many components the block has and how many bits it takes, and the "Slot-Coded Blocks" statistic and series tell in how many channels of the stream's frames it occurs. In Encspect's test files, all 21 mp3PRO encodes (Nero Burning ROM 2026's mp3PRO plug-in 28.0.1.3, Musicmatch Jukebox 10's plug-in 10.0.4033, iMPload 1.0 and Adobe Audition 3.0; constant bit rates from 18 to 96 kbit/s and quality-based variable bit rate) have the block in 13.7 to 28.7 percent of their channels, and none lacks it; the figures are in each file's statistics. The analyzer does not use this for anything.
