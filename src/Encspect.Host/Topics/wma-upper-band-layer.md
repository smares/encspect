---
id: wma-upper-band-layer
title: Windows Media Audio Professional's upper band layer
related: wma-pro, wma-subframes, wma-coefficients, parametric-stereo, eac3-spectral-extension, coded-bandwidth
references: Microsoft's patent US 7,885,819 B2, Tables 35, 37, 38 and 44 (the syntax); Encspect's description docs/design/wma-pro-decoding.md, found against Microsoft's decoder as a black box
---

**The problem.** At a low bitrate a transform codec has no bits for the top of the spectrum. Windows Media Audio Professional keeps the coefficients of the lower part and describes the upper part with far fewer bits, in the fill bits of each subframe's extended header ([subframes](wma-subframes)).

**How it works.** The layer starts, per channel, at the line after the last nonzero coded line (with the channel transform of a pair on, at the later of the two) and ends at a frequency the frame states. Up to 16 bands of growing width split that range. Each band has a level, and one of these shapes: lines copied from below the layer, noise from a fixed table, or a copy with noise in the lines it leaves at 0. A band may be raised to the power of 0.5 or 2 and may be inverted. Every band is scaled so that its level comes out.

**What you see in a file.** Encspect shows the header of each subframe's layer and, per channel, the bands with their kinds and the range in hertz, and counts them in the statistics. The decoder rebuilds the bands as Microsoft's decoder does, so the decoded audio and the spectral cutoff include them. Encspect rebuilds the header values that Microsoft's encoder writes; other values, and some older files, whose codec data states another form, stay a finding.

**At 32 kbit/s.** The mode at 32 kHz codes one signal below 8 kHz and two kinds of upper band: one added to the coefficients, one laid into a second transform of the decoded signal, from which [parametric stereo](parametric-stereo) then makes two channels.

In Encspect's test files of Microsoft's encoder, those of 48 to 96 kbit/s and of VBR quality 10 code such a layer, and those of 128 kbit/s and more and of the qualities 50 and 98 have none. Encspect does not rely on this observation: the codec-specific data states the form.
