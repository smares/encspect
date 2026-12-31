---
id: mp3pro-slot-coded-block
title: Slot-coded block (mp3PRO)
related: mp3pro, sbr, replicated-bands
references: Encspect's test files; the black-box comparison with MusicMatch Jukebox 10; no counterpart in ISO/IEC 14496-3
---

**What it is.** An mp3PRO channel can carry, besides its envelope and noise floor levels, a block of coded values for some bands and time slots. ISO/IEC 14496-3 has no such block, so the analyzer's reading of it is checked against Encspect's test files and the black-box comparison with MusicMatch Jukebox 10.

**How it works.** After a channel's noise floor data an mp3PRO element has one bit that says whether a slot-coded block follows. If so, it has one to four components. Each names a first band, one to four bands, a range (the second 9 time slots of the frame, the first 9 or all 18; a range code of 0 is not allowed) and whether the values fade. Each band then has a width bit, a 5-bit scale index and one value per time slot: a magnitude of 3 or 4 bits, which the width bit chooses, and a sign bit only when the magnitude is not 0.

**What the decoder does with it.** After the envelope adjustment, Encspect's decoder scales each value by its band's scale index and width and crossfades it into the band's existing value, fading in over ten slots after a frame without a block and fading out over the last 9 slots of a fading component. Bands above the replicated range are cleared again unless an off run's widened ranges are in force. On the comparison's files its output is within 2 LSB of MusicMatch Jukebox 10's in every frame of most of them; a few frames above that are listed in the development notes. The files do not show what the encoder intends the values for.

**What you see.** The channel's "Slot-Coded Block" node says how many components the block has and how many bits it takes, and the "Slot-Coded Blocks" statistic tells in how many channels it occurs. In Encspect's test files the 21 mp3PRO encodes of Nero Burning ROM 2026, MusicMatch Jukebox 10, iMPload 1.0 and Adobe Audition 3.0 have it in 13.7 to 28.7 percent of their channels; the encodes of LAME-X and LAmPE have none. The analyzer does not use this for anything.
