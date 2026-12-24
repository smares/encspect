---
id: dialogue-normalization
title: Dialogue normalization and dynamic range control
related: stated-gain-and-loudness, ac3-frames-and-bsi, dts-core-frames, replaygain, loudness
references: ATSC A/52:2018 5.4.2.8 to 5.4.2.10, 5.4.3.3 to 5.4.3.6, 7.6, 7.7, Annex E 3.8.5; ETSI TS 102 114 5.4.2 Tables 5-8 and 5-20, 5.5.1, 5.8.3, 7.5.3.3, 7.5.3.4, Annex D.4; Dolby TrueHD (MLP), High-level bitstream description, 7 February 2018, 3.3, 4.3
---

**The problem.** Programs differ in loudness, such as a film with quiet dialogue and a loud commercial, and listeners differ in how much dynamic range they want.

**Dialogue normalization.** The encoder writes dialnorm, how many dB the average dialogue lies below digital full scale, from 1 to 31. The playback system sets its gain from it, so dialogue plays at the same level whatever the program. The value 0 is reserved and read as 31.

**Dynamic range control.** dynrng, which a block may carry, is a gain from about -24 to +24 dB that the encoder computes to bring loud passages down and quiet ones up toward dialogue level. Decoders apply it unless the listener chooses less or none. compr, once per frame, has twice the range at half the resolution, for heavy compression where peaks must stay limited, such as an RF output.

**In DTS.** DIALNORM and VERNUM together give the gain DNG: 0 to -15 dB for VERNUM 7, -16 to -31 dB for VERNUM 6, and 0 dB, no normalization, for other revisions. It scales the decoder's output. A Rev2 auxiliary data chunk may state its own, which counts instead. With the DYNF flag, each subframe also carries a dynamic range coefficient, RANGE, from -31.75 to +32 dB in 0.25 dB steps, replaced by the values of a Rev2 auxiliary data chunk where there is one. An extension substream states such a code per asset (nuDRCCode).

**In Dolby TrueHD.** Each major sync states a value for the 2-, 6- and 8-channel presentations, 1 to 63 or 1 to 31 as -1 to -63 or -31 LKFS; 0 is reserved and read as -31.

**What you see.** dialnorm and compr in each frame's bit stream information, dynrng in the blocks that carry it, with their gains in dB. The statistics and the [Stated block](stated-gain-and-loudness) list the dialnorm values; the statistics also count the frames with compr and the blocks with dynrng. The series "DRC Gain" (dynrng, DTS's RANGE, Rev2 values, nuDRCCode and revision 2 codes) and "Compression Gain" (compr) have a point for each frame that states one, at its lowest value; a lower value is more attenuation. The analyzer applies none of them. Unlike [ReplayGain](replaygain) tags, these are part of the coding; the measured [loudness](loudness) is another figure.
