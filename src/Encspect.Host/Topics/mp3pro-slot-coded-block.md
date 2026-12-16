---
id: mp3pro-slot-coded-block
title: Slot-coded block (mp3PRO)
related: mp3pro, sbr, replicated-bands
references: Encspect's test files; no counterpart in ISO/IEC 14496-3
---

**The problem.** Band replication gives each band one level per envelope, which can follow a change in time only as fast as the envelope borders allow. A sound with a sharp attack or a fast fluctuation in some bands needs a finer time resolution there.

**How it works.** After a channel's noise floor data an mp3PRO element has one bit that says whether a slot-coded block follows. If so, it has one to four components. Each names a first band and a count of bands, a range of 9 or 18 time slots and whether the values fade, and then carries one coded value per band and per slot, in a width of 4 or 5 bits that the band states. A range code of 0 is not allowed, and a block that runs past the element makes the element unreadable. ISO/IEC 14496-3 has no such block, so the analyzer opens its structure and shows its components, but not the meaning of each value.

**What you see.** The channel's "Slot-Coded Block" node says how many components the block has and how many bits it takes, and the "Slot-Coded Blocks" statistic and series tell in how many channels of the stream's frames it occurs. In Encspect's test files, the Nero encodes use it in some frames; the figures are in their statistics. The analyzer does not use this for anything.
