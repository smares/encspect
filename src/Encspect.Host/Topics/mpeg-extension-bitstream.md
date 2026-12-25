---
id: mpeg-extension-bitstream
title: The MPEG-2 extension bitstream
related: mpeg-multichannel, ancillary-data, mpeg-versions, channel-layouts
references: ISO/IEC 13818-3 2.5.1.1.2, 2.5.1.5, 2.5.1.9, 2.5.1.10, 2.5.1.12.3, 2.5.2.1, 2.5.2.10, 2.5.2.13, 2.5.2.14
---

**The problem.** The [multichannel extension](mpeg-multichannel) puts the extra channels in the [ancillary data](ancillary-data) of an MPEG-1 stream, whose bitrate has an upper limit. Where the data of a frame do not fit, something else has to carry the rest.

**How it works.** A second file, the extension bitstream, holds one frame for each frame of the base stream. Each starts with a 12-bit sync word, a CRC that is always present, its own length and a reserved bit, and the data that follow continue the base frame's multichannel data bit by bit, even in the middle of a field. A frame of the header alone, 5 bytes, is legal where nothing is left over. The CRC covers the length, the reserved bit and at most the 116 bits after them (the standard words it as fewer where the data end earlier; Philips' encoder covers them all the same); no other checksum covers the samples there.

Nothing numbers the frames: base and extension frames pair by their order. A lost extension frame can therefore shift every pair after it, which is why a gap is only bridged where the number of lost frames is clear.

**What you see.** Encspect looks for a file of the stream's name with the extension `.ext`. It reports what the checks find (consistent, inconsistent, missing or unchecked; a wrong file of the same frame size can pass them), lists the extension frames, and shows the multichannel fields that continue there. An extension file opened alone is recognized and its frames are checked, but it cannot be decoded without its base stream. With the two files paired, decoding gives all main channels and the LFE; without the second file, or where its frames cannot be paired, it gives the base stereo, unless every frame's main channel data fit its base frame, which then gives them all.
