---
id: pseudo-stereo
title: Pseudo-stereo (mp3PRO)
related: mp3pro, parametric-stereo, sbr
references: Encspect's test files; no counterpart in ISO/IEC 14496-3
---

**What it is.** A mono stream has one channel. mp3PRO lets a mono element ask for a second one, made from the first at no cost beyond a flag and a width.

**How it works.** An mp3PRO mono element carries a bit that asks for pseudo-stereo, and the header of a mono element carries a 2-bit width from 0 to 3. A decoder that applies it outputs two channels from the one it has: the low part of the sound stays in the middle, and a delayed and filtered copy of the high part is added to one channel and taken from the other, scaled by the width. It is done in the time domain, on the decoded signal, and spends no bits besides the flag and the width.

**What differs from parametric stereo.** [Parametric stereo](parametric-stereo) in HE-AAC v2 sends per-band parameters for the level, phase and correlation between the channels and derives both channels from a mono downmix with them. mp3PRO's pseudo-stereo sends none of those: the width is the only parameter.

**What you see.** The mono element's header shows "Pseudo-Stereo Width", the element's data "HasPseudoStereo", the statistics "Pseudo-Stereo" with the widths the headers use, and a series follows the width over the stream. An mp3PRO decoder outputs two channels for a mono stream whose first verified element has the bit set, for the whole stream.
