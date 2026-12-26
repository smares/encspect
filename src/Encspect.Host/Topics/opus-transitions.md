---
id: opus-transitions
title: Opus mode changes and redundant frames
related: opus-modes, opus-celt, opus-silk, gapless-playback
references: RFC 6716, sections 4.5 and 4.5.1; RFC 7845, sections 4.2 and 4.6
---

**The problem.** SILK and CELT keep different state, so a stream that changes between CELT and SILK or the hybrid mode has no history to continue from. The change is audible as a click unless the decoder bridges it.

**Redundant frames.** The encoder can end a frame with a short CELT frame of 5 ms, coded apart from the first (a redundant frame). A decoder fades between it and the main frame over 2.5 ms: before the frame when CELT comes first, after it when SILK or the hybrid frame comes first.

**Changes without redundancy.** RFC 6716 specifies the result only where a redundant frame bridges the change. Otherwise it recommends only "a concealment technique". libopus, the reference decoder, conceals 5 ms of the old mode and fades from them into the new frame, at a change between CELT and the SILK or hybrid modes (a change of SILK bandwidth has no such step). The analyzer follows it, so that its samples at a change equal the reference decoder's (decision 6 of its design). Frames that are lost or hold no data are different: the analyzer never conceals them.

**When encoders change.** In Encspect's test files, a direct change between SILK-only and CELT-only comes from opusenc 0.2 (libopus 1.4) with the bandwidth capped at wideband (17 and 14 kbit/s VBR, one redundant frame each) or at 14 kbit/s in hard CBR with no cap (no redundant frame), and from libopus 1.5.2 with the bitrate changed in mid-stream. The analyzer does not use this.

**Pre-roll.** RFC 7845 asks a player that seeks to start 80 ms early, "sufficient history ... that it will have converged". The analyzer starts over after a gap or a frame without data and holds back that much output, after a gap or a failed checksum for longer, until decodes from other states agree with it.

**What you see.** The statistics count the frames that end with a redundant frame; the figures of the measurements say how many samples were withheld after a gap and why.
