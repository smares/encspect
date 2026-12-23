---
id: wma-subframes
title: Windows Media Audio tile headers and subframes
related: wma-pro, wma-lossless, wma-packets, block-switching, wma-channel-transforms
references: Encspect's format descriptions docs/design/wma-pro-format.md and wma-lossless-format.md
---

**The problem.** A transform codec codes quiet, steady stretches best with long transforms and sudden changes with short ones. Windows Media Audio Professional and Lossless therefore divide the samples of a frame into subframes of different lengths, and let each channel have its own division.

**The tile header.** It starts each frame. The decode flags state the most subframes M a channel may have in a frame; the shortest subframe is the frame length over M, and every length is the frame length divided by a power of two (Professional) or a multiple of the shortest (Lossless). A bit says whether all channels share the same division. If not, the header repeats a round: the channels that have the fewest samples so far each say with one bit whether they take part in the next subframe, and a length code gives its length. The round ends when every channel has the whole frame.

**Subframes.** The next subframe starts at the smallest number of samples any channel has covered. It holds the channels whose next subframe starts there and has that length, so a subframe is coded once for all of them.

**The extended header (Professional).** A flag at the start of a subframe, and where it is set a count of bits that follow. Microsoft's decoder rebuilds sound from them, mostly above the range the coefficients cover, in some files all of it. In the files of Microsoft's encoder at low bitrates they code an [upper band layer](wma-upper-band-layer), which Encspect rebuilds; bits in another form are skipped, a finding of the decoder says so, and the spectral cutoff of such a file is that of the coefficients. In Encspect's test files, written on Windows Server 2025 (build 26100), those of 64 kbit/s (Media Foundation) and VBR quality 10 (Windows Media Format SDK) have an extended header in most subframes, and those of a higher bitrate or quality have none. Encspect does not rely on this observation.

**What you see in a file.** Encspect shows the tile header with each channel's list of subframe lengths, and each subframe with its start, length and channels. Its statistics count the subframes of each length, and the Subframe Sizes graph gives the length of every subframe, as the Block Sizes graph does for the blocks of Windows Media Audio versions 1 and 2.

**Lossless subframes (Professional).** Microsoft's encoder now and then codes a short block at a loud onset without loss: the folded samples of the transform, each predicted from the one before and the difference coded with a Rice code, in place of spectral coefficients. Encspect reads and rebuilds them for 16-bit stereo, the only form seen; FFmpeg's decoder does not.
