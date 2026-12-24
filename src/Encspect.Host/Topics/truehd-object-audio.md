---
id: truehd-object-audio
title: The 16-channel presentation of Dolby TrueHD
related: truehd-substreams, eac3-object-audio, channel-layouts, dialogue-normalization
references: Dolby TrueHD (MLP), High-level bitstream description, 7 February 2018, 3.3, 4.2, 4.4
---

**The problem.** A channel-based mix fixes every sound to a speaker before delivery. An object-based one keeps some sounds apart, with properties such as position that a player maps onto the speakers it has.

**Beds and objects.** A bed is the part of a mix made of loudspeaker feeds: channels that belong to speakers, such as left, center or LFE. A dynamic object is a sound whose properties, such as its position, may change over time. Dolby TrueHD can carry both, and also Intermediate Spatial Format audio: fixed sets of 10, 14 or 15 channels in layers, which a renderer maps to speakers.

**Where it is.** Besides the 2-, 6- and 8-channel presentations, a stream may have a 16-channel presentation, signaled by bit 7 of the substream information; further bits say which substreams carry it. The extension of the major sync then describes it: its dialogue normalization and mixing level, how many channels it has (at most 16), and what they are. Either every full-bandwidth channel is a dynamic object, with or without an LFE channel first, or a content description names which of the three kinds follow, in that order: the speakers of the bed, the Intermediate Spatial Format layout and the number of dynamic objects.

**What you see.** Under each major sync, the extension's fields; in the statistics, the numbers of channels, speaker channels and dynamic objects the stream states. A value the description calls illegal or reserved, an extension too short for its fields and counts that do not add up are findings. Encspect reads this statement only: the substream that carries the further channels, the objects' positions and the sounds are not read, and it says no more about them than the stream does.
