---
id: opus-extensions
title: Opus extensions in the packet padding
related: opus-toc, opus-modes
references: draft-ietf-mlcodec-opus-extension-07; draft-ietf-mlcodec-opus-scalable-quality-extension-02; draft-ietf-mlcodec-opus-dred-07; RFC 6716, section 3.2.5
---

**Why.** RFC 6716 lets a packet carry padding and says decoders accept any value in it. Newer encoders put data there that older decoders skip, so an Opus stream can gain features without breaking them.

**How.** The padding holds a list of extensions. Each starts with a byte of a 7-bit ID and a flag for how its length is given: IDs 3 to 31 take no data or one byte, IDs 32 to 127 the rest of the padding or a coded length. ID 0 marks plain padding, so a zero byte ends the list; ID 1 moves to the next frame of the packet; ID 2 repeats the earlier extensions for the later frames. The drafts are not final: IDs 120 to 126 are for experiments, and any experiment may use them. Opus HD and DRED ask for the IDs 33 and 32 once final; until this analyzer learns those, they show as unassigned.

**Kinds this analyzer names.**

- **Opus HD** (experimental ID 124): the scalable quality extension, which adds resolution, and audio above 20 kHz up to a 96 kHz rate. Encspect does not decode it; the decoded audio is that of standard Opus.
- **DRED** (experimental ID 126, data beginning with 'D' and a version number): deep redundancy, a coarse copy of earlier audio from which a receiver can restore lost packets.

Other IDs are shown by their number.

**What you see.** Under a packet's padding, an Extension node per instance with its ID, frame and size; the statistics count their bytes apart from the padding, and the graphs show their bytes per packet.
