---
id: mpeg-d-drc
title: MPEG-D DRC and stated loudness
related: usac, dialogue-normalization, aac-dynamic-range-control, loudness, sample-peak-and-true-peak, loudness-range
references: ISO/IEC 14496-3:2019 Table 4.59; ISO/IEC 23003-4:2025 Tables 54 to 61, 67 to 77, A.4 to A.7, A.46 to A.52 and Annex C.5; libxaac's decoder/drc_src; Encspect's xaac-drc-stereo and xaac-drc-mono
---

**The problem.** One mix has to play in a cinema, on a phone in a train and on headphones at night. A decoder that knows how the dynamics should be compressed for each case, and how loud the program is, can serve all of them.

**How it works.** MPEG-D DRC, ISO/IEC 23003-4, sends this as metadata beside the audio. The configuration, uniDrcConfig, describes the base channel layout, the downmixes and the DRC sets: each names the effect it is made for (night, noisy environment, dialog enhancement, clipping prevention, ducking and others), the downmix it applies to and the gain sequences its channels use. The gains, uniDrcGain, follow in every unit as nodes on a time grid, each a gain in steps of 1/8 dB coded as a difference to the node before. A loudnessInfoSet states loudness, loudness range, sample peak and true peak for each DRC set and downmix. In USAC the configuration is an extension element of type 4, its gains are that element's payload in each access unit, and the loudness is a configuration extension of type 2 (Annex C.5). In AAC the whole payload, uniDrc(), is an extension payload of type EXT_UNI_DRC in a fill element (ISO/IEC 14496-3 Table 4.59): the configuration and loudness come in-band, in the payloads that hold them, and the gains of the others are read with the last configuration.

**What you see.** The tree shows the configuration, the loudness information and each unit's gain sequences. The statistics list the DRC sets with their effects, the stated loudness (in LUFS, which the specification writes LKFS) and the units with a gain. The series "DRC Gain" has a point for each unit that states one, at its lowest gain over all nodes and sequences; a lower value is more attenuation. All of it is what the file's creator wrote: nothing is applied, and the stated loudness is not compared with the audio. Parametric DRC and equalization are skipped by their declared size.

**Observed.** In Encspect's test files `xaac-drc-stereo` and `xaac-drc-mono`, libxaac's encoder (commit 2fbadd57, `-drc:1` with its sample configuration `impd_drc_config_params.txt`) writes a loudness entry for one DRC set and a gain payload in every unit. libxaac's decoder reads the same sets, loudness values and lowest gains (`usac_drc_trace.py`). The analyzer does not use this to detect an encoder.
