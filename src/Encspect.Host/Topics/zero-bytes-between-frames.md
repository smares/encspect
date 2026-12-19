---
id: zero-bytes-between-frames
title: Zero bytes between frames
related: frame-sync
references: ISO/IEC 11172-3 (MPEG audio frame sync); ETSI TS 102 114 7.5.1 (DTS null bytes)
---

**What you see.** In some files one or two zero bytes lie between two audio frames. No format here defines them as part of a frame, and a frame header never starts with a zero byte, so they are not audio.

**How the analyzer treats them.** A run of one or two zero bytes between two frames of one stream does not break the chain of frames that sync detection needs. It is shown as a Zero Bytes node between the frames, with one warning for the file that counts the runs. Sync is not lost there, and the decoder is not told of a gap, so the audio on both sides plays on without a break.

**What stays a gap.** Three or more zero bytes are junk like any other bytes: sync is lost and found again at the next chain of frames. A run between two different streams is a gap too, because the frames on its two sides are not one stream. ADTS, AC-3 and DTS decide that by the settings the report splits streams on, such as the channel mode and the sample rate, and for DTS a core frame is never parted from its extension substream.

**Not the same as padding.** The null bytes that bring a DTS unit to a 32-bit boundary (7.5.1) belong to the unit and are not reported as zero bytes; one or two zero bytes after them are a run like any other.
