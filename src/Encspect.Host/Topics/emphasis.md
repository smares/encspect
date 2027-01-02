---
id: emphasis
title: Emphasis
related: frame-header
references: ISO/IEC 11172-3 2.4.2.3; ITU-T Recommendation J.17
---

**What it was for.** Emphasis is a technique from analog recording and early digital audio: before recording, high frequencies are boosted by a fixed curve, and on playback they are lowered by the opposite curve. Noise added between the two steps, which is strongest in the high frequencies, is lowered along with them. Some early CDs used the 50/15 µs curve this way.

**In MPEG audio.** The emphasis field of the frame header tells the decoder which curve, if any, the audio was given before encoding, so it can undo it: none, 50/15 µs (time constants of 50 and 15 microseconds, the curve of the Compact Disc), or CCITT J.17, a curve from broadcast transmission. One value is reserved and names no curve.

**What you see.** "None" is almost universal, since perceptual coding has its own ways to keep noise inaudible. A file marked with emphasis was usually made from a source that had it, and plays with too much treble in a player that does not undo it. The reserved value is reported as a warning.

The whole stream's count of each value is under "Emphasis" in the statistics, and the graph of the same name shows it frame by frame, so a stream that changes the field part-way shows where.

**What the decoder does.** Encspect's decoder applies the curve the field names, in all three layers: for 50/15 µs a first-order filter that lowers the high frequencies by up to 10.5 dB, for CCITT J.17 the inverse shape of its pre-emphasis with unity gain at 0 Hz, which lowers the high frequencies by up to 18.75 dB (ITU-T J.17 gives the pre-emphasis as an insertion loss of 18.75 dB at 0 Hz and 0 dB at high frequencies, and leaves the level of the networks to other Recommendations). Both are first-order filters turned into digital ones at the stream's sample rate. The field is read from every frame, so a stream that changes it changes the curve from that frame on, and the filter starts from rest at the change. The decoder applies it before the measurements see the samples, so levels and spectra describe the de-emphasized audio.
