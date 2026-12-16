---
id: sbr
title: Spectral band replication (SBR, HE-AAC)
related: mp3pro, parametric-stereo, aac-object-types, audio-specific-config, replicated-bands, mp3pro-slot-coded-block, pseudo-stereo
references: ISO/IEC 14496-3 1.6.2.1, 4.6.18
---

**The problem.** At low bitrates there are too few bits to code the high frequencies, so a plain AAC encoder cuts them off and the result sounds muffled.

**How it works.** Spectral band replication codes the lower part of the spectrum with an AAC core and rebuilds the upper part in the decoder: it copies the low band upward and shapes the copy with a small amount of side data, the envelope of the high band and how much noise it holds. The core only has to carry the lower half of the spectrum, so it runs at half the output sample rate: each frame of 1024 core samples becomes 2048 output samples. AAC LC with SBR is HE-AAC. [mp3PRO](mp3pro) used the same technique on an MP3 core: its elements follow ISO/IEC 14496-3 4.5.2.8 in most of their fields (the header, the time grid, the envelope and noise floor levels with the same Huffman codebooks), and add a [slot-coded block](mp3pro-slot-coded-block) and, for mono streams, a [pseudo-stereo](pseudo-stereo) width.

**Signaling.** Hierarchical signaling puts SBR's object type, 5, first in the [AudioSpecificConfig](audio-specific-config), then the output rate and the core's type. Backward-compatible signaling puts the core's configuration first and a sync extension after it, which a decoder without SBR ignores. Implicit signaling states nothing: the configuration describes plain AAC LC at the core's rate, and the decoder finds the SBR data in fill elements while it decodes. [ADTS](adts) can only signal implicitly. FFmpeg 6.1.1 decides from the first block it can read: SBR data in it makes the stream HE-AAC (Encspect follows it, and its test files `sbr-in-first-block-only` and `sbr-in-all-but-first-block` hold the rule). A decoder without SBR plays the core alone.

**What you see.** HE-AAC as the codec, the output rate as the sample rate, and the sync extension or extension sample rate in the configuration. The analyzer reads every access unit's fill elements, so implicit SBR is detected: where the first block that counts holds SBR data after a channel element and the configuration does not signal it, the codec becomes HE-AAC at twice the core rate, as fdk-aac and ffmpeg decode it (faad2 doubles only up to 24 kHz, the standard's rule for HE AAC levels 2 to 4), with an info finding. Decoders enable SBR from the payload's presence, so a stream cut before its first SBR header is HE-AAC too. SBR data in later blocks only and frames flagged as damaged do not change the codec. Each SBR payload shows its header and data, and the statistics its start and stop frequencies.
