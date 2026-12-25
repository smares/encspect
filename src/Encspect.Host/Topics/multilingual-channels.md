---
id: multilingual-channels
title: Multilingual channels
related: mpeg-multichannel, mpeg-extension-bitstream, channel-layouts, subband-coding
references: ISO/IEC 13818-3 2.5.1.18, 2.5.2.13, 2.5.2.18
---

**The problem.** A broadcast may carry the same program in several languages, or a commentary or a track for hard-of-hearing listeners beside it. Sending a whole stereo or surround stream for each is wasteful.

**How it works.** The MPEG-2 multichannel extension can carry up to seven further channels beside the main ones. Each is an independent mono channel, not a speaker of the layout: a decoder plays one instead of, or mixed into, a main channel. They are coded at the stream's sample rate or at half of it, which spends fewer bits on speech, in Layer II or Layer III. In Layer II a frame holds for each channel a bit allocation, scalefactors and the samples, as an ordinary mono frame does, after the multichannel data. They are therefore the first to move into the [extension bitstream](mpeg-extension-bitstream) where the base frame is too small. The multichannel CRC does not cover them; of the data in an extension frame, that frame's CRC covers only the first bits.

**What you see.** In a Layer II file with a multichannel extension that states such channels, the analyzer reports them as a second stream that plays beside the main one, with discrete channels, its own sample rate and no average bitrate of its own, since its bytes are those of the main stream. Encspect decodes Layer II multilingual channels; channels coded in Layer III are only counted.
