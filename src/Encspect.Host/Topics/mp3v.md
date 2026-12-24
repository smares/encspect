---
id: mp3v
title: MP3+V (PlusV)
related: ancillary-data, bit-reservoir, mpeg-versions, mp3pro, mp3-surround, sbr, encoder-detection
references: PlusV Specification revision 1.1 (2001-12-17, VLSI Solution); Encspect's test files
---

**The problem.** At low bitrates there are too few bits for the high frequencies, where most of the signal is noise that waveform coding cannot afford.

**How it works.** PlusV, VLSI Solution's format from 2001, describes the upper half of the spectrum with parameters: up to four sines and up to seven noise bands. MP3+V carries them beside an MP3 that codes only the lower half, at half the output rate (half-rate), or at the full rate with only part of the upper half described (full-rate). Nothing in the data says which; the core's rate does.

**Where the data sits.** A frame's data, its PlusV frame, starts at the first whole byte after the frame's main data, in the bytes counted in the [bit reservoir](bit-reservoir)'s order, ahead of the next frame's main data. Decoders that only know MP3 skip these [ancillary bytes](ancillary-data). It holds two blocks of 576 output samples or three of 384. A block is a Fat Data Block, with a sync word, the settings and the values, or a Lean Data Block, with differences to the block before. A frame that starts with a fat block is a place to start decoding; the specification asks for one at least every 66 blocks.

**What you see.** The stream gets one PlusV Frame node per frame with data, listing its blocks, and a decision: decoded, or off because there are no data, a block does not read whole, or its earlier values are unknown until the next fat block. There is no checksum, so a changed level or frequency that stays within the rules goes unnoticed until the next fat block.

**Against other extensions.** [mp3PRO](mp3pro) stores [spectral band replication](sbr) in the same place and marks each element with fixed bits; a PlusV stream has none of them, and its sync word and block rules are checked instead.

**Encoders seen.** In Encspect's test files, VLSI Solution's lamepv.exe 1.0 with plusv.exe 1.10 writes half-rate streams with 4 dB steps, 384-sample blocks at 32 kHz and 576-sample blocks at 44.1 and 48 kHz, and leaves some frames without data at 128 kbit/s.
