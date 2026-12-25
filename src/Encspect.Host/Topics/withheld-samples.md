---
id: withheld-samples
title: Withheld samples
related: lossy-decoding, samples-and-lost-samples, measurements, bit-reservoir
references: Encspect's designs for lossy decoders (docs/design/lossy-decoders.md) and for damaged units (docs/design/damaged-units.md); RFC 7845, sections 4.2 and 4.6
---

**The problem.** A lossy unit's output depends on earlier units: a transform adds the overlap of the previous unit, a filter keeps a history, a predictor adapts over many units. When a unit is lost, the first units after it cannot be rebuilt correctly.

**How it works.** No lost unit is concealed. After a gap it resets its state and holds back the output that depends on what was lost. Those positions are withheld samples, a count of samples per channel with a reason, such as after a gap or main data not available.

**Not lost samples.** [Lost samples](samples-and-lost-samples) are the declared samples of units that could not be read or decoded; withheld samples belong to units that were, whose output would be wrong. The measurements cover neither, and count them apart.

**Written all the same.** For a few reasons the audio is written and only the measurements leave it out. One is "start-up filter": samples that may depend on the stand-in filter of an xHE-AAC start (ISO/IEC 23003-3, 7.13.12), on the frames before the first one of a cut ELD v2 stream, or on lost data in WMA Professional at 32 kbit/s. MP3+V has "no fat block". Where the frames of two extensions share a stream, as in files joined one behind the other, those that carry the other one's data are "another extension's data".

**A failed checksum.** A unit whose own checksum fails (the [CRC](crc) article names them) is decoded, but the measurements leave it out and resume after it as after a gap. Dependent units go with it: the rest of its WavPack set, TrueHD units up to the next that restarts every substream, and after an MPEG audio, AC-3, DTS, Vorbis, Opus or Speex unit the span that a gap would withhold. An Ogg page or Matroska Cluster whose CRC fails counts for its packets. A unit with no checksum is never withheld on suspicion.

**How long.** After an overlapped transform or a filterbank the span is exact: one overlap or the filter's history, after which the output equals an undamaged decode. For recursive state it is the time the specification gives for it to converge, as RFC 7845 does for Opus (80 ms of pre-roll), or an estimate, and the format's documentation says which. A [bit reservoir](bit-reservoir) that reaches into unavailable frames holds back a frame the same way.

**What you see.** A Withheld Samples figure with its reasons, and no finding of its own (a unit that failed to decode has one). It says what was held back.
