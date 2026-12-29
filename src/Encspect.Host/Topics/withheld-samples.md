---
id: withheld-samples
title: Withheld samples
related: lossy-decoding, samples-and-lost-samples, measurements, bit-reservoir
references: Encspect's designs for lossy decoders (docs/design/lossy-decoders.md) and for damaged units (docs/design/damaged-units.md); RFC 7845, sections 4.2 and 4.6; ATSC A/52, section 7.10; RFC 6716, section 4.4
---

**The problem.** A lossy unit's output depends on earlier ones through overlaps, filter histories and predictors, so the first units after a lost one cannot be rebuilt correctly.

**How it works.** After a gap the decoder resets its state and holds back the output that depends on what was lost. Those are withheld samples, counted per channel with a reason.

**Not lost samples.** [Lost samples](samples-and-lost-samples) belong to units that could not be read or decoded, withheld ones to units that were. The measurements cover neither.

**Written all the same.** Some reasons only leave audio out of the measurements, such as "start-up filter": samples that may depend on a stand-in filter or missing data at a start (xHE-AAC, ISO/IEC 23003-3, 7.13.12; a cut ELD v2 stream; WMA Professional at 32 kbit/s). Others are mp3PRO's pseudo-stereo after damage, xHE-AAC's ACELP gain threshold after a gap, "no fat block" (MP3+V), "no Surround element" and "another extension's data" (MP3+V beside mp3PRO). After damage, MP3 Surround waits until its levels are certain.

**A failed checksum.** A unit whose checksum fails ([CRC](crc)) is decoded, but the measurements leave it out and resume after it as after a gap. Dependent units go with it: the rest of its WavPack set, TrueHD units up to the next full restart, and after lossy audio the span a gap would withhold. An Ogg page or Matroska Cluster whose CRC fails counts for its packets.

**How long.** After an overlapped transform or a filterbank the span is exact, one overlap or filter history, after which the output equals an undamaged decode. Recursive state has no exact span. Opus and Speex are decoded again from disturbed states and measured once the decodes agree, again after two small disturbances: tested, not proven. Steady tones may never be measured again. Others use a specification's time or estimate. A [bit reservoir](bit-reservoir) that reaches into unavailable frames holds back a frame the same way.

**What you see.** Withheld Samples with reasons, no finding (a unit that failed to decode has one).

**What a player does.** Encspect conceals nothing. Handling lost audio is largely the decoder's choice: A/52, section 7.10, names muting, block repeats and frame repeats for AC-3, and RFC 6716, section 4.4, makes Opus loss concealment optional. A player may repeat, fade or mute the spot, or play it as decoded, so what one hears can differ from these figures and between players.
