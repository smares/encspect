---
id: mp3pro
title: mp3PRO and spectral band replication
related: ancillary-data, mpeg-versions, mp3-surround, mp3v, encoder-detection, sbr, mp3pro-slot-coded-block, pseudo-stereo, replicated-bands, bit-reservoir, crc
references: ISO/IEC 14496-3 4.4.2.8, 4.5.2.8, 4.6.18 (the band replication of the same family); Encspect's test files
---

**The problem.** At low bitrates there are too few bits for the high frequencies, so encoders cut them off and the sound is muffled.

**How it works.** Spectral band replication (SBR) codes only the lower spectrum and rebuilds the upper part in the decoder, guided by side data on each band's loudness over time and its noise. mp3PRO combines an MPEG-2 Layer III core at 16, 22.05 or 24 kHz with such data and outputs twice the core's rate. The same technique later became the "HE" in [HE-AAC](sbr).

**Where the data sits.** Each frame's data, the SBR element, lies in the frame's [ancillary bytes](ancillary-data): from the first byte after the frame's main data to the end of the frame's own bytes, at most 510 bytes, counted in the [bit reservoir](bit-reservoir)'s order. It starts with a 4-bit prefix (two set bits, then a flag for a header, then a flag for a mono element), an 8-bit length and a 7-bit [CRC](crc) over the first 60 to 140 bits that follow. A header, in some frames, sets the frequency range; the element holds each channel's time grid, envelope and noise floor levels and, as mp3PRO's own addition, an optional [slot-coded block](mp3pro-slot-coded-block). The fields follow ISO/IEC 14496-3 where it has them.

**What you see.** The stream gets one SBR Element node per frame that has an element, with its header, replicated range and channel data, and a decision: decoded, re-bordered, off or lost, with the reason. The stream states the output rate, twice the core's. A stream whose first frames carry no usable element is read as the core alone, and a finding says so.

**Decoding.** Encspect rebuilds the upper band of a verified stream as the specification's band replication does: the core's spectrum is analyzed in 32 bands, copied up in patches, shaped by each frame's envelopes and noise floor and synthesized at twice the rate. A mono core with the pseudo-stereo flag gives two channels. MusicMatch Jukebox 10 decodes the same where it opens the file, within 2 least significant bits of 16-bit audio on most of Encspect's test files.

[MP3+V](mp3v) puts other data in the same place: PlusV's sines and noise bands, not spectral band replication. Where joined files carry both, one names the stream and a finding counts the other's frames.
