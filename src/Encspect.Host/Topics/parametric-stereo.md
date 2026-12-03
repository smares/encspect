---
id: parametric-stereo
title: Parametric stereo (HE-AAC v2)
related: sbr, intensity-stereo, mid-side-stereo, aac-object-types
references: ISO/IEC 14496-3 1.6.2.1, 1.6.6.3, subpart 8 (parametric stereo); Speex manual, in-band signalling (code 9)
---

**The problem.** At the lowest bitrates, even with [SBR](sbr) there are too few bits to code two channels.

**How it works.** Parametric stereo codes a single channel, a mono downmix, and describes the stereo image with a few parameters per frequency band and stretch of time: how much louder one channel is than the other, how alike the two are, and their phase differences. The decoder spreads the mono signal into two channels by these parameters, which take far fewer bits than a second channel. They travel inside the SBR data, so PS always comes with SBR: AAC LC with SBR and PS is HE-AAC v2. Unlike [intensity stereo](intensity-stereo), it restores how wide the sound is.

**Decoding.** A hybrid filter bank splits the lowest QMF bands into finer subbands. A decorrelator of all-pass filters and delays makes a second, uncorrelated signal. Per band, a two-by-two matrix mixes the two (procedure Ra for coherence modes 0 to 2, Rb for 3 to 5), and turns each channel by its band's phase where the stream sends phase differences.

**Signaling.** As with SBR, in three ways: hierarchically (object type 29 first in the configuration), backward compatibly (a second sync word, 0x548, and a PS flag after SBR's) or implicitly, only in the SBR data. Without the flag, a decoder assumes PS for a single channel with SBR (1.6.6.3); a flag of 0 keeps one channel.

**What Encspect decodes.** The full tool, with 34 bands and the phase differences the baseline skips (8.A.4).

**What you see.** HE-AAC v2 as the codec and Parametric stereo as the channel mode: the channel configuration says 1, mono, since the core codes one channel; the stream reports two output channels. Implicit PS, found by its extension ID in the SBR data, gives HE-AAC v2 too, with an info finding. A single channel with SBR and no PS data is HE-AAC with one channel (output on both channels). Only a bitstream of exactly one single channel element may contain PS data (the text after Table 1.12, 8.A.1), so a stream of more channels gets a finding instead.

**In Speex**, a stereo stream codes one mono signal, and an in-band request before a frame gives a balance (a sign and a 5-bit exponent) and one of four energy ratios. The decoder splits the mono signal by them, until the next request. Two series show each request.
