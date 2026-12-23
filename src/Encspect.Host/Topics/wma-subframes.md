---
id: wma-subframes
title: Windows Media Audio tile headers and subframes
related: wma-pro, wma-lossless, wma-packets, block-switching, wma-channel-transforms
references: Encspect's format descriptions docs/design/wma-pro-format.md and wma-lossless-format.md
---

**The problem.** Long transforms suit steady sound, short ones sudden changes. Windows Media Audio Professional and Lossless therefore divide the samples of a frame into subframes of different lengths, and let each channel have its own division.

**The tile header.** It starts each frame. The decode flags state the most subframes M a channel may have in a frame; the shortest subframe is the frame length over M, and every length is the frame length divided by a power of two (Professional) or a multiple of the shortest (Lossless). A bit says whether all channels share the same division. If not, the header repeats a round: the channels that have the fewest samples so far each say with one bit whether they take part in the next subframe, and a length code gives its length. The round ends when every channel has the whole frame.

**Subframes.** The next subframe starts at the smallest number of samples any channel has covered. It holds the channels whose next subframe starts there and has that length.

**The extended header (Professional).** A flag at the start of a subframe, and where it is set a count of bits that follow. Microsoft's decoder rebuilds sound from them, mostly above the range the coefficients cover, in some files all of it. In the files of Microsoft's encoder at low bitrates they code an [upper band layer](wma-upper-band-layer), which Encspect rebuilds; bits in another form are skipped, a finding of the decoder says so, and the spectral cutoff of such a file is that of the coefficients. In Encspect's test files from Windows Server 2025, the ones at 48 to 96 kbit/s and VBR quality 10 have it in most subframes, higher bitrates and qualities in none.

**What you see in a file.** Encspect shows each channel's subframe lengths, and each subframe's start, length and channels, and counts and graphs the lengths.

**Lossless subframes (Professional).** In one of Encspect's test files, from Windows Server 2025's encoder, a short block at a loud onset is coded without loss: the folded samples of the transform, each predicted from the one before and the difference coded with a Rice code, in place of spectral coefficients. Encspect rebuilds them for 16-bit stereo, the only form seen; FFmpeg 6.1.1 does not.
