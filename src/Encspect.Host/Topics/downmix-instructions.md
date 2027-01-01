---
id: downmix-instructions
title: Downmix instructions
related: channel-layouts, mpeg-d-drc, aac-ancillary-data, ac3-frames-and-bsi, iso-base-media-format
references: ISO/IEC 14496-12 12.2.4, 12.2.5; ISO/IEC 23003-4
---

**The problem.** A 5.1 or 7.1 program is often played on two speakers or one. A fixed rule for adding the channels together can bury speech under the surround channels, or clip. The producer knows which mix works.

**How it works.** In an MP4 file, a `dmix` box in the audio sample entry states one or more downmixes. Each names the layout it makes, as a channel configuration of ISO/IEC 23091-3, and an ID other structures refer to, such as the loudness of the audio after this downmix. Its coefficients are either in the coded stream or in the box: one gain for each pair of a channel of the downmix and a channel of the source, in steps of half a dB near 0 dB and coarser far from it, below and in some tables above, with a code that leaves the source channel out. The number of source channels is not in the box; it is the base channel count of the [channel layout](channel-layouts) box, else the sample entry's channel count.

Coded formats have their own: AC-3's mix levels, AAC's program config element and ancillary data, and MPEG-D DRC's downmix instructions.

**What you see.** One Downmix node for each, with its target layout, ID and, where stored, a row of gains per channel of the downmix. The analyzer reports them and does not mix: measurements cover the coded channels.
