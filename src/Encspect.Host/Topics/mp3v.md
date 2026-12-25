---
id: mp3v
title: MP3+V (PlusV)
related: ancillary-data, bit-reservoir, mpeg-versions, mp3pro, mp3-surround, sbr, encoder-detection
references: PlusV Specification revision 1.1 (2001-12-17, VLSI Solution); Encspect's test files
---

**The problem.** At low bitrates waveform coding cannot afford the high frequencies, mostly noise.

**How it works.** PlusV was developed by VLSI Solution Oy. Dating from 2001, it describes the upper half of the spectrum with parameters: up to four sines and up to seven noise bands. MP3+V carries them beside an MP3 that codes only the lower half, at half the output rate (half-rate), or at the full rate with only part of the upper half described (full-rate). Nothing in the data says which; the core's rate does.

**Where the data sits.** A frame's data, its PlusV frame, starts at the first whole byte after the frame's main data, in the bytes counted in the [bit reservoir](bit-reservoir)'s order, ahead of the next frame's main data. Decoders that only know MP3 skip these [ancillary bytes](ancillary-data). It holds two blocks of 576 output samples or three of 384. A block is a Fat Data Block, with a sync word, the settings and the values, or a Lean Data Block, with differences to the block before. A frame that starts with a fat block is a place to start decoding; the specification asks for one at least every 66 blocks.

**What you see.** The decoder adds the sines and noise bands to the MP3 core, with noise of its own. The stream gets one PlusV Frame node per frame with data, listing its blocks, and a decision: the data are decoded, or are off because there are none, a block does not read whole, its earlier values are unknown until the next fat block, or the channel count differs from the core's. There is no checksum, so a changed level or frequency that stays within the rules goes unnoticed until the next fat block.

**Against other extensions.** [mp3PRO](mp3pro) stores [spectral band replication](sbr) in the same place and marks each element with fixed bits; a PlusV stream has none of them, and its sync word and block rules are checked instead. Joined files can carry both; one names the stream, and a finding counts the other's frames.

**Encoders seen.** In Encspect's test files, VLSI Solution's lamepv.exe 1.0 with plusv.exe 1.10 writes half-rate streams with level steps of 2.0 dB (the specification's 4 dB, which counts a factor of 2 in energy as 6 dB), 384-sample blocks at 32 kHz and 576-sample blocks at 44.1 and 48 kHz, and leaves some frames without data at 128 kbit/s.
