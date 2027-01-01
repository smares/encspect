---
id: noise-substitution
title: Noise substitution
related: musepack-subband-coding, intensity-stereo, wma-frames-and-blocks
references: libmpcdec r495 mpc_decoder.c (resolution -1, requantization); Encspect's mppenc 1.16 and mpcenc 1.30.1 fixtures (--pns); Musepack SV8 specification (Encoder Info Packet, "PNS tool"); docs/design/wma-standard-format.md; ETSI TS 102 114 V1.6.1 6.2.4.5
---

**The problem.** Noisy sounds, such as cymbals, breath or rain, cost many bits to code exactly, yet the ear cannot tell one stretch of noise from another of the same loudness and spectrum.

**How it works.** Perceptual noise substitution codes such a band only by its level: the decoder fills it with noise of that level instead of decoding coded samples. The bits saved go to the parts of the signal where details are audible. The trade is irreversible, like [intensity stereo](intensity-stereo): the noise in the decoded band is not the noise that was there.

**In Musepack.** A subband with the resolution -1 is filled with noise: libmpcdec draws random values for its 36 samples and scales them by the subband's scalefactors. mppenc and mpcenc enable it with --pns, and mppenc 1.16's --telephone uses it unasked (`external-mppenc-telephone-mono`). SV7 marks such streams in the high bits of the header's version byte (0x17), SV8 in the encoder info packet's PNS flag.

**What you see.** The PNS flag of the header or encoder info packet, and per SV7 frame and in the statistics the subband channels filled with noise.

**In DTS 96/24.** A subband of [X96](dts-core-extensions) with no bits (ABITS96 0) and a scale factor is noise of that level. The statistics give the share of such subbands. What the measurements read in the subbands of X96 of a decoded DTS 96/24 stream, the spectrum, the spectral cutoff and the ultrasonic band power among them, includes this noise.

**In Windows Media Audio.** Versions 1 and 2 use it where the sampling rate and the bitrate call for it. Each coded channel of a block has a flag for every high band, the bands above a frequency that depends on both. A flagged band sends only a level, the first as 7 bits and the others as differences, and its coefficients are not coded ([frames and blocks](wma-frames-and-blocks)).
