---
id: truehd-substreams
title: TrueHD substreams and presentations
related: truehd-access-units, truehd-rematrixing, truehd-lossless-check, channel-layouts, truehd-object-audio
references: Dolby TrueHD (MLP), High-level bitstream description, 7 February 2018, 4.2; Encspect's TrueHD and MLP format description (docs/design/truehd-format.md), sections "Presentations and substreams" and "Dolby Atmos"
---

**The problem.** A listener may have stereo speakers, a 5.1 system or a larger one, and one stream can serve them without storing every mix in full.

**How it works.** An access unit holds one to four substreams (MLP at most two). In Encspect's test files, the real Dolby file and files of more than two channels written by FFmpeg 6.1.1's `truehd` encoder, substream 0 codes the first channels and outputs the smallest presentation, the two channels of a stereo mix, and the next substream codes further channels and outputs a larger presentation (5.1 in the Dolby file), built from its own channels and the ones the lower substreams coded. So a decoder that wants a presentation reads the substreams up to its own, and only the matrices, shifts and channel assignment of that one apply. The channels are coded once. The test files of one or two channels have a single substream and a crafted file has three; the analyzer takes the substream count from the major sync, not from this.

**Signals.** The major sync gives the channel layouts of the presentations as flags (TrueHD) or an arrangement (MLP) and a byte of substream information. Bit 7 of that byte says a 16-channel presentation exists; a stream with four substreams and that bit is signaled as Dolby Atmos. Encspect reads the first three substreams and checks the fourth's bytes, not reading its blocks; what it holds is not described, so of that substream the analyzer says no more than that the stream signals Atmos. The [16-channel presentation](truehd-object-audio) is described separately, from the major sync's extension.

**What you see.** Each substream's bytes with its blocks, its parity byte and its CRC-8, the presentation each substream outputs in the statistics, and the lossless check that each presentation stores ([lossless check](truehd-lossless-check)). A finding names the substream that cannot be read.
