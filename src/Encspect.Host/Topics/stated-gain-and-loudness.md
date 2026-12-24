---
id: stated-gain-and-loudness
title: Stated gain and loudness
related: loudness, sample-peak-and-true-peak, replaygain, dialogue-normalization, lame-tag, bwf-broadcast-extension, measurements, sound-check, eac3-loudness-metadata
references: ITU-R BS.1770-5; EBU R 128; EBU Tech 3285 v2; ATSC A/52:2018 5.4.2.8; ETSI TS 102 114 5.4.2; RFC 7845 5.1; ISO/IEC 14496-3; ISO/IEC 23003-4
---

**The problem.** Programs are mixed and mastered at different levels. Many formats and tags let a file say how loud it is, or by how much a player should change its level, so that playback can even them out without measuring the audio first.

**Kinds of value.** A gain is what a player adds, so a negative one means quieter. A loudness is how loud the whole program is, in LUFS. A [peak](sample-peak-and-true-peak) is the highest level a sample or the waveform reaches.

**Reference levels.** A gain means something only beside the level it aims at: ReplayGain's 89 dB SPL (version 2.0 words it as -18 LUFS), the -23 LUFS of EBU R 128, or dialogue at -31 dBFS in AC-3. AC-3's dialnorm states where the dialogue lies below full scale, so -31 means no change; DTS states the gain itself, so 0 dB means no change. Opus's output gain has no reference.

**Stated against measured.** These values are claims written by an encoder or a tagger, sometimes from other audio than the file now holds. The analyzer lists them apart from what it [measures](measurements), applies none but Opus's output gain, and draws no difference or verdict between the two. Where a file states contradicting values, all are listed.

**What you see.** The Stated block of a stream: each value with its field, where it is stored, and its reference level. Encspect reads these from a format's own fields, from ReplayGain, R128, RVA2 and RVAD tags, and from [Sound Check](sound-check)'s iTunNORM peak and MP4's `ludt` box, not yet from the tags of Matroska or ASF. Gains that change with the signal, such as AC-3's dynrng, are series instead.
