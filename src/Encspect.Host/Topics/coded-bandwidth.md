---
id: coded-bandwidth
title: Coded bandwidth
related: wma-frames-and-blocks, dts-subframes, vorbis-floors-and-residues, opus-toc, speex-modes, lowpass, spectral-cutoff, spectral-bandwidth, subband-coding, filter-bank, mpeg-layers, huffman-coding, aac-windows-and-blocks, ac3-audio-blocks
references: RFC 6716 section 2, table 1; section 3.1; The Speex Codec Manual 9 and 10; ISO/IEC 11172-3 2.4.1.5, 2.4.1.6, 2.4.2.5, 2.4.2.6, 2.4.2.7; ISO/IEC 14496-3 4.5.2, 4.6.11; ATSC A/52:2018 5.4.3.24, 7.2.2.1; Annex E 3.3.3; ETSI TS 102 114 V1.6.1 5.4.3, 5.5.1
---
**The problem.** Encoders spend no bits on what they leave out.

**In Layers I and II.** The bit allocation gives each of the 32 subbands of the [filterbank](filter-bank) a number of bits, or none, which leaves the subband out ([subband coding](subband-coding)). The figure is the upper edge of the highest subband with an allocation, in either channel.

**In Layer III.** The analyzer decodes each granule's Huffman data and finds how many of the 576 lines the [big values and count1 regions](huffman-coding) code. The figure is the upper edge of the highest of them over the granules and channels.

**In AAC.** ics_info gives each channel stream a max_sfb: only that many [scalefactor bands](aac-windows-and-blocks) are coded. The figure is the top of the highest of those bands over the channel streams.

**In AC-3 and E-AC-3.** A channel that codes its own exponents sends chbwcod, and its coefficients end at bin 37 + 3 × (chbwcod + 12); a bin is a 512th of the sample rate wide. Coupling and, in E-AC-3, [spectral extension](eac3-spectral-extension) change where a range ends. The figure is the highest end over the [audio blocks](ac3-audio-blocks).

**In DTS.** The top of the highest of the 32 subbands with bits, a vector quantization address or a joint intensity copy ([subframes](dts-subframes)). With [X96](dts-core-extensions) there are 64, up to 48 kHz, and one that is filled with noise of a stated level counts too.

**In Vorbis.** The end of the last [residue partition](vorbis-floors-and-residues) that reads an entry.

**In Windows Media Audio.** The upper edge of the last non-zero coefficient found in a block's run-level codes ([frames and blocks](wma-frames-and-blocks)), at the resolution of one coefficient and placed by the channel's noise substitution flags.

**In Opus.** The TOC byte of every packet names a bandwidth. The figure is the top of that band.

**In Speex.** The top of the frame's highest [layer](speex-modes) with data: 4, 8 or 16 kHz at the usual sample rates.

**A bound the data states.** Except in Windows Media Audio, the figure is what the syntax declares, not a measurement: a band below it can carry little, noise and intensity bands count, and SBR or spectral extension adds content above.

**What you see.** Lowest, most common and highest values and a graph. A LAME tag's [lowpass frequency](lowpass) and the measured [spectral cutoff](spectral-cutoff) and [spectral bandwidth](spectral-bandwidth) can differ.
