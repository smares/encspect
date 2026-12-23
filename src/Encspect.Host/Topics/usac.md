---
id: usac
title: USAC (xHE-AAC)
related: mpeg-d-drc, sbr, aac-object-types, audio-specific-config, parametric-stereo, usac-arithmetic-coding, usac-lpd-core, usac-mpeg-surround, usac-audio-pre-roll
references: ISO/IEC 23003-3 5.2, 6.1; exhale 1.2.2 source (bitStreamWriter.cpp); Fraunhofer's demonstration files, libxaac's output and eight conformance streams
---

**What it is.** Unified speech and audio coding, ISO/IEC 23003-3, is the MPEG codec behind xHE-AAC, audio object type 42. Earlier codecs suit either music, like AAC, or speech, like the speech codecs of mobile phones; USAC switches between an AAC-like transform coder and linear-prediction tools frame by frame, so one stream can carry speech and music at low bitrates.

**Tools.** Beside the switching core, USAC brings an enhanced [SBR](sbr), with frame lengths and ratios of its own (a 2:1, 8:3 or 4:1 relation between output and core rate), and a stereo coding based on MPEG Surround, which works on a downmix and parameters much as [parametric stereo](parametric-stereo) does.

**Configuration.** The [AudioSpecificConfig](audio-specific-config) carries a UsacConfig: the output sample rate, an index for the core's frame length and the SBR ratio, the channel configuration, and the list of elements every frame holds, single channel, channel pair, LFE or extension elements, each with its settings. Configuration extensions add a stream ID, which tells apart the configurations of associated streams that a player may switch between, or information such as loudness, which the stream states; a [loudness](loudness) measured from the decoded audio is another figure.

**Independent frames.** Each access unit starts with a flag that says whether it can be decoded without the frames before it. Where playback starts or a stream switches, an audio pre-roll extension can carry the configuration and the frames before it, so the decoder's output is complete from that frame on.

**Encoders.** exhale, an open-source encoder, lists an audio pre-roll element first, then only channel elements, and adds loudness information; Fraunhofer's demonstration files, libxaac and the eight conformance streams checked end the list with a fill element. That layout, with exhale's fixed settings, names exhale with medium confidence.

**What you see.** xHE-AAC (USAC) as the codec, the UsacConfig with its elements, and each access unit read element by element: the channel streams of both cores with their tools, the SBR data, the MPEG Surround 2-1-2 frame and the extension elements, the DRC element among them, whose gains are read with the configuration of [MPEG-D DRC](mpeg-d-drc), with the statistics and series of their coding. Where the core is the linear prediction domain one, the access unit shows its ACELP and TCX frames; the audio is decoded for the measurements, but for the tools its description of the format lists as not decoded (time-warped MDCT, a frame of PVC mode 3).
