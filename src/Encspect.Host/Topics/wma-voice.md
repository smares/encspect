---
id: wma-voice
title: Windows Media Audio Voice
related: wma-voice-superframes, wma-voice-frames, wma-voice-synthesis, wma-standard, wma-pro, asf-container, waveformatex
references: Encspect's format description docs/design/wma-voice-format.md (Microsoft has published no specification)
---

**The problem.** Speech needs far fewer bits than music. A speech coder models the voice instead of the waveform: a filter for the throat and mouth and an excitation for the vocal cords, which a transform codec cannot do at a few kilobits per second.

**What the codec is.** Windows Media Audio Voice (format tag 0x000A) is such a coder, mono only. Its stream is a series of superframes of 480 samples, each of three frames of 160 samples. The first bit of every superframe tells speech from music; FFmpeg's decoder takes music superframes for Windows Media Audio Professional data and does not decode them.

**What you see in a file.** The codec-specific data is 46 bytes, and FFmpeg's decoder refuses any other size: 18 bytes that no decoder reads, which FFmpeg's comments call Professional's codec data, a 32-bit flags word for the postfilter, the denoise settings and the number of line spectral pairs (LSPs), and a table that gives each of 17 frame types its code. The decoder accepts sample rates from 7,990 to 22,097 Hz, and the rate sets the widths of the pitch fields. Packets are the block alignment's size.

**What the analyzer reads.** The codec data, each packet's header and spillover, each superframe's header, and each frame's type, pitch and block sizes. The excitation fields (pulse positions, signs and gain indexes) and the LSP indexes are read and kept for the decoder, which builds the audio when asked; none of them is reported as a node of its own. A stream whose configuration FFmpeg's decoder rejects is described by what the container states, and its packets are counted. How the audio is rebuilt is in the article on Voice synthesis.

**In Encspect's test files.** Every packet of the files from the Windows Media Format SDK's writer sets the residual LSPs flag, and no superframe of them states a sample count. The analyzer does not use this.

**Where it is specified.** Microsoft has published no specification of the codec. The layout is described in the project's own format description, which follows FFmpeg's decoder and was checked against files written by Microsoft's encoder and with ffmpeg run as a black box.
