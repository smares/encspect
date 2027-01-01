---
id: usac-audio-pre-roll
title: Audio pre-roll
related: usac, usac-arithmetic-coding
references: ISO/IEC 23003-3 5.3.5 (AudioPreRoll) and 7.18.3.3; libxaac decoder/ixheaacd_decode_main.c; Encspect fixtures exhale.m4a, exhale-sbr.m4a
---

**The problem.** A decoder that starts in the middle of a stream has no state: the arithmetic coder's context, the overlap of the transform and the SBR and MPEG Surround history all come from the frames before. A frame that is not independent cannot be decoded without them, and even an independent one leaves the overlap of its first output frame undefined.

**How it works.** An audio pre-roll extension element carries what the decoder needs to build that state. Its payload is a UsacConfig, a crossfade flag and up to a few complete access units of the frames before the current one, each with its length. The decoder decodes the pre-roll units first, with the configuration, and drops their output; the current frame then has the overlap and the contexts it needs. Where the configuration equals the one the decoder has, libxaac's decoder skips the units, since the state it has is already its own. Where it changes in mid-stream, the decoder is rebuilt from the pre-roll, and the crossfade flag (applyCrossfade) asks it to blend the first 128 samples of the new output in from what the old decoder would put out next. The first of the pre-roll units is independent, the others follow it.

**What you see.** An Audio Pre-Roll node in the extension element of an access unit, with the configuration, the crossfade flag and each pre-roll access unit walked as an access unit of its own. In Encspect's test files exhale writes the element in its first access unit.

**Where it is specified.** ISO/IEC 23003-3 5.3.5 gives the syntax and 7.18.3.3 the change of configuration; the MP4 file may also mark the units that can start playback with sync samples and a pre-roll sample group.
