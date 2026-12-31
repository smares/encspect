---
id: usac-bass-postfilter
title: The bass postfilter (USAC)
related: usac-lpd-core, usac-acelp
references: ISO/IEC 23003-3 5.3.2 (bpf_control_info), 7.17; libxaac decoder/ixheaacd_lpd.c (ixheaacd_bass_post_filter)
---

**The problem.** Coding noise between the harmonics of a low, voiced sound is audible as roughness, and in a speech codec it falls where the signal has little energy to hide it.

**How it works.** The decoder of the linear prediction domain core filters its output with a long-term postfilter that damps the signal between the harmonics. It works on blocks of 64 samples: the pitch lag of the block and a gain measured on the decoded signal set a comb that is added to the signal through a short low-pass filter, so only the low frequencies are touched. The filter looks ahead by 64 samples, which is part of why the core's output lags its frame. bpf_control_info is one flag per channel stream that switches the filter on for a frame. The first frame of the frequency domain core after the linear prediction domain core is filtered over its first samples as well, so that the filter's state stays continuous.

**What you see.** A HasBassPostfilterControl field in the LPD Channel Stream, which is a decoder-side switch: it does not change the syntax of the rest of the frame.

**Where it is specified.** ISO/IEC 23003-3 describes the filter among the post-processing of the core.
