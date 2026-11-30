---
id: aac-enhanced-low-delay
title: AAC enhanced low delay
related: aac-error-resilience, aac-low-delay-sbr, aac-windows-and-blocks, aac-object-types
references: ISO/IEC 14496-3 4.5.2, 4.6.20
---

**The problem.** A conversation needs the whole path from microphone to speaker under a few tens of milliseconds. AAC's window spans two frames, so its filter bank alone holds back a frame of samples, and SBR adds more. AAC enhanced low delay (ER AAC ELD, audio object type 39) shortens both.

**The frame.** Frames are 512 or 480 samples, as in AAC low delay, with the same scalefactor band tables. There is no block switching: the channel stream has no window sequence or window shape, only max_sfb, and the elements carry no instance tags (the channel pair's window is always common).

**The window.** The inverse transform takes the frame's lines to four frames of samples, and a low delay window of those four frames weights them. Its first quarter frame is zero, the largest weights lie in the second frame, and each output frame is the sum of the first part of its own window and the later parts of the three before. Because the window starts with zeros, a decoder outputs a frame's samples a quarter frame earlier than the window's position says, which is what the conformance streams' reference waveforms show.

**What you see in a file.** An access unit is one single channel element or channel pair element after another, then the low delay SBR data where the configuration says SBR is used, then fill. The resilience tools of AAC low delay (virtual codebooks, RVLC, codeword reordering) are switched in the configuration as for that type.

**Where it is specified.** ISO/IEC 14496-3 4.5.2 (the syntax, Tables 4.75 to 4.79) and 4.6.20 (the window, Tables 4.A.15 and 4.A.16, and the configuration, Table 4.180).
