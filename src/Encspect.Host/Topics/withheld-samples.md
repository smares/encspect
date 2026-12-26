---
id: withheld-samples
title: Withheld samples
related: lossy-decoding, samples-and-lost-samples, measurements, bit-reservoir
references: Encspect's designs for lossy decoders (docs/design/lossy-decoders.md) and for damaged units (docs/design/damaged-units.md); RFC 7845, sections 4.2 and 4.6
---

**The problem.** A lossy unit's output depends on earlier units: a transform adds the overlap of the previous unit, a filter keeps a history, a predictor adapts over many units. When a unit is lost, the first units after it cannot be rebuilt correctly.

**How it works.** No lost unit is concealed. After a gap the decoder resets its state and holds back the output that depends on what was lost. Those are withheld samples, counted per channel with a reason.

**Not lost samples.** [Lost samples](samples-and-lost-samples) are the declared samples of units that could not be read or decoded; withheld samples belong to units that were, whose output would be wrong. The measurements cover neither.

**Written all the same.** For a few reasons only the measurements leave the audio out. One is "start-up filter": samples that may depend on the stand-in filter of an xHE-AAC start (ISO/IEC 23003-3, 7.13.12), on the frames before the first one of a cut ELD v2 stream, or on lost data in WMA Professional at 32 kbit/s. Others are mp3PRO's pseudo-stereo after damage, xHE-AAC's ACELP gain threshold after a gap, "no fat block" (MP3+V), "no Surround element" and "another extension's data" (MP3+V beside mp3PRO). After damage, MP3 Surround waits until its levels are certain.

**A failed checksum.** A unit whose checksum fails ([CRC](crc)) is decoded, but the measurements leave it out and resume after it as after a gap. Dependent units go with it: the rest of its WavPack set, TrueHD units up to the next that restarts every substream, and after an MPEG audio, AC-3, DTS or Vorbis unit the span that a gap would withhold, and after an Opus or Speex unit the audio until the decoder agrees with itself again. An Ogg page or Matroska Cluster whose CRC fails counts for its packets. A unit with no checksum is never withheld on suspicion.

**How long.** After an overlapped transform or a filterbank the span is exact: one overlap or the filter's history, after which the output equals an undamaged decode. Recursive state has no exact span. Opus and Speex are decoded again beside the decoder, from disturbed states, and measured again once the decodes agree; that is tested, not proved, and in steady tones it can leave out the rest of a file. Other decoders take the time a specification gives, or an estimate (the format's documentation says which). A [bit reservoir](bit-reservoir) that reaches into unavailable frames holds back a frame the same way.

**What you see.** A Withheld Samples figure with its reasons, and no finding of its own (a unit that failed to decode has one).
