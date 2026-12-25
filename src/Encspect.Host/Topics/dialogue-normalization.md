---
id: dialogue-normalization
title: Dialogue normalization and dynamic range control
related: stated-gain-and-loudness, ac3-frames-and-bsi, dts-core-frames, replaygain, loudness, eac3-loudness-metadata
references: ATSC A/52:2018 5.4.2.8 to 5.4.2.10, 5.4.3.3 to 5.4.3.6, 7.6, 7.7, Annex E 3.8.5; ETSI TS 102 114 5.4.2 Tables 5-8 and 5-20, 5.5.1, 5.8.3, 7.5.3.3, 7.5.3.4, Annex D.4; Dolby TrueHD (MLP), High-level bitstream description, 7 February 2018, 3.3, 4.3
---

**The problem.** Programs differ in loudness, such as a film with quiet dialogue and a loud commercial, and listeners differ in how much dynamic range they want.

**Dialogue normalization.** The encoder writes dialnorm, how many dB the average dialogue lies below digital full scale, from 1 to 31. The playback system sets its gain from it, so dialogue plays at the same level whatever the program. The value 0 is reserved and read as 31.

**Dynamic range control.** dynrng, which a block may carry, is a gain from about -24 to +24 dB that the encoder computes to bring loud passages down and quiet ones up toward dialogue level. Decoders apply it unless the listener chooses less or none. compr, once per frame, has twice the range at half the resolution, for heavy compression where peaks must stay limited, such as an RF output. In an E-AC-3 program of more than 5.1 channels, only the last dependent substream may carry them (Annex E 3.8.5).

**In DTS.** DIALNORM and VERNUM together give the gain DNG: 0 to -15 dB for VERNUM 7, -16 to -31 dB for VERNUM 6, and 0 dB, no normalization, for other revisions. It scales the decoder's output. With the DYNF flag, each subframe also carries a dynamic range coefficient, RANGE, from -31.75 to +32 dB in 0.25 dB steps. A Rev2 auxiliary data chunk may state its own of both, which count instead. An extension substream states such a code per asset (nuDRCCode).

**In Dolby TrueHD.** Each major sync states a value for each presentation (2, 6, 8 and 16 channels), 1 to 63 (2-channel) or 1 to 31 (6, 8 and 16) as -1 to -63 or -31 LKFS; 0 is reserved and read as -31.

**What you see.** dialnorm and compr in each frame's bit stream information, dynrng in the blocks that carry it, with their gains in dB. The statistics and the [Stated block](stated-gain-and-loudness) list the dialnorm values; the statistics also count the frames with compr and the blocks with dynrng. The series "DRC Gain" (dynrng, DTS's RANGE, Rev2 values, nuDRCCode and revision 2 codes) and "Compression Gain" (compr) have a point for each frame that states one, at its lowest value. The analyzer applies none of them. Unlike [ReplayGain](replaygain) tags, these are part of the coding.
