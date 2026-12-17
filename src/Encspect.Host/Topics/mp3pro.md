---
id: mp3pro
title: mp3PRO and spectral band replication
related: ancillary-data, mpeg-versions, mp3-surround, encoder-detection, sbr, mp3pro-slot-coded-block, pseudo-stereo, replicated-bands, bit-reservoir, crc
references: ISO/IEC 14496-3 4.4.2.8, 4.5.2.8, 4.6.18 (the band replication of the same family); Encspect's test files
---

**The problem.** At low bitrates there are too few bits for the high frequencies, so encoders cut them off.

**How it works.** Spectral band replication (SBR) codes only the lower part of the spectrum and rebuilds the upper part in the decoder, guided by side data: how loud each band is over time and how much noise it holds. mp3PRO, introduced by Thomson and Coding Technologies around 2001, combines an MPEG-2 Layer III core at 16, 22.05 or 24 kHz with such data and outputs twice the core's rate. The same technique later became the "HE" in [HE-AAC](sbr). An ordinary MP3 decoder plays the core alone.

**Where the data sits.** Each frame's data, the SBR element, lies in the frame's [ancillary bytes](ancillary-data): from the first byte after the frame's main data to the end of the frame's own bytes's order in the [bit reservoir](bit-reservoir). It starts with a 4-bit prefix (two set bits, then a flag for a header, then a flag for a mono element), an 8-bit length and a 7-bit [CRC](crc) over the first 60 to 140 bits that follow. A header, in some frames, sets the frequency range; the element then holds each channel's time grid, envelope and noise floor levels and, as mp3PRO's own addition, an optional [slot-coded block](mp3pro-slot-coded-block). The layout is that of ISO/IEC 14496-3 for the fields it has; the others come from Encspect's test files, where every element of every Nero encode verifies its CRC.

**What you see.** The stream gets a list of SBR Element nodes, one for each frame that has an element, with its header, replicated range and channel data, and a decision: decoded, re-bordered, off or lost, with the reason. The stream states the output rate, twice the core's. A stream whose first frames carry no element a decoder applies is read as the core alone, and a finding says so.

**Decoding.** Encspect rebuilds the upper band of a verified stream as the specification's band replication does: the core's spectrum is analyzed in 32 bands, copied up in patches, shaped by each frame's envelopes and noise floor and synthesized at twice the rate. A mono core with the pseudo-stereo flag gives two channels. Musicmatch 10 decodes the same where it opens the file, to within 2 least significant bits of 16-bit audio on Encspect's test files.
