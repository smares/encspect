---
id: eac3-loudness-metadata
title: Loudness data in E-AC-3
related: stated-gain-and-loudness, dialogue-normalization, loudness, sample-peak-and-true-peak, eac3-object-audio
references: ETSI TS 102 366 V1.4.1 H.2, H.3.1, H.3.4
---

**The problem.** dialnorm states only where the dialogue lies, in steps of 1 dB. A broadcaster also wants to pass on how the program was measured and corrected, how loud it is, and how much gain a phone should apply.

**How it works.** E-AC-3 and AC-3 frames can carry an EMDF container in a skip field or the auxiliary data, which older decoders skip. Its payload 1 is program loudness data: the measuring practice (ATSC A/85, EBU R 128 and others), whether and how the loudness was corrected, the integrated loudness gated by level or by speech, the loudness of the last 3 seconds, true peaks, the loudness range and the highest momentary and short-term values. Coarse fields count in 0.5 LU steps, with an optional refinement to 0.1 LU, or an extended field in 0.1 steps where a value is outside the coarse range. Payload 4 is one dynamic range gain for portable devices, read like compr.

**What you see in a file.** Each payload's fields are nodes. Statistics list the values the frames state for the program's integrated loudness, speech-gated loudness, maxima and loudness range, and the Stated block holds them as entries; the values of the moment and the portable gain are graphs over the frames. The loudness that was used for correction has to match dialnorm, and a difference of more than half a dB is a finding. These are claims of the file, not measurements made here.
