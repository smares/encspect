# One bound for measured audio after damage

Status: survey and design, for the 0.6 item of the [plan](../plan.md). The rule is stated in [damaged-units.md](damaged-units.md): after a lost unit or a failed checksum, a sample is measured again only once it is within 4 LSB of 16 bits of the undamaged decode. The survey below is the state before the parts; parts 2 and 3 are built ([MPEG audio, as built](#mpeg-audio-as-built)).

Four points are [to be decided](#to-decide).

## The test

`MeasuredBoundTests` (on `DamageBench`) damages one unit at a time and compares every measured sample with the undamaged decode.

- **Damages:** a unit the decoder is not handed, a packet the container lost or whose checksum fails with bits flipped, and a unit's bytes in the file zeroed or flipped.
- **Positions:** units are matched by their place in the file, since a lost unit can move every position after it.
- **Noise:** the undamaged decode runs a second time with its noise generators, and the phases of its generated sines, set at every unit to the damaged decode's. What still differs is counted. mp3PRO is decoded without noise, and MP3+V with noise that repeats per frame.
- **Committed run:** 12 places per kind of damage in one file per case, a few seconds in all. A case that breaks the rule states today's largest difference (`Known`), and the test fails once the case keeps the rule, so that the figure goes.
- **Sweep:** `MEASURED_BOUND_PLACES` (places per kind, in every file of the case), `MEASURED_BOUND_CASE` (one case) and `MEASURED_BOUND_REPORT` (a file for one line per damage).

## Survey

- **Off:** damages after which a measured sample is more than 4 LSB off. Damages that nothing reveals are not counted.
- **Needed:** the time from the damaged unit's end to the last written sample over 4 LSB (median, 99 %, largest).
- **Left out:** what is not measured today after the damaged unit (median, largest).

### Formats that keep the rule

| Format | Damages | Largest, LSB | Left out, s |
| --- | ---: | ---: | --- |
| Vorbis | 696 | 0.0 | 0.02 / 0.05 |
| AC-3 | 359 | 3.5 | 0.01 / 0.13 |
| DTS in its own stream (the fixtures; for encodes with prediction see below) | 128 | 0.0 | 0.02 / 0.06 |
| Musepack | 420 | 0.0 | 0.26 / 0.84 |
| MPEG audio Layer I | 381 | 0.0 | 0.01 / 0.01 |
| MPEG audio Layer II | 1,240 | 0.0 | 0.02 / 0.02 |
| AAC, in MP4 and in ADTS | 831 | 1.6 | 0.02 to 0.09 / 5.99 |
| HE-AAC | 252 | 4.0 | 0.28 / 1.32 |
| AAC-ELD | 360 | 2.5 | 0.10 / 0.93 |
| WMA Standard | 626 | 0.0 | 0.05 / 0.07 |
| mp3PRO | 301 | 0.9 | 0.26 / 2.12 |
| MP3 Surround | 250 | 0.0 | 0.68 / 4.68 |
| mp3HD | 397 | 0.0 | 0.07 / 0.25 |

- **ADPCM** has no case: every block starts from its own header, and nothing in a WAV or AIFF-C file reveals a lost block.
- **Not in the test:** mp3PRO's sequences of two faults and Layer I's three cases below.

### Formats that break it

| Format | Off | Largest, LSB | Needed, ms | Left out, s |
| --- | ---: | ---: | --- | --- |
| Opus | 411 of 504 | 45,152 | 219 / 2,178 / 5,051 | 0.08 / 0.08 |
| Speex | 31 of 480 | 2,497 | 0 / 500 / 500 | 0.40 / 0.40 |
| GSM 6.10, frame without its magic nibble | 621 of 660 | 8,640 | 473 / 5,680 / 5,900 | 0.10 / 0.10 |
| WMA Voice | 17 of 148 | 125,217 | 0 / 2,100 / 2,100 | 0.66 / 0.66 |
| E-AC-3 | 57 of 678 | 12,808 | 0 / 26 / 41 | 0.01 / 0.06 |
| DTS in Matroska | 2 of 48 | 30,861 | 0 / 9 / 9 | 0.01 / 0.01 |
| MPEG audio Layer III | 18 of 1,781 | 24,020 | 0 / 32 / 388 | 0.05 / 0.29 |
| WMA Professional | 1 of 258 | 6.0 | 0 / 558 / 590 | 0.05 / 1.04 |
| xHE-AAC | 1 of 576 | 608 | 0 / 5,483 / 9,238 | 0.19 / 2.43 |
| MP3+V | 2 of 196 | 298 | 0 / 746 / 824 | 0.05 / 0.84 |

- **Recursive speech decoders:** Speex, WMA Voice and GSM 6.10 settle within a second on speech and noise and take seconds, or never settle, on steady tones. GSM 6.10's figures are from five uncommitted signals (speech, noise, tones) encoded with FFmpeg's libgsm, since the fixtures are too short.
- **E-AC-3:** all but one of the failures are in frames with transient pre-noise processing or enhanced coupling.
- **Layer III:** 14 of the 18 are free-format files, 4 are frames after one with flipped bits.
- **MP3+V:** a third difference (567 LSB) is a generated sine that starts again with another phase, so it is outside the rule.

## Design

### Recursive decoders: two decodes that must agree

No fixed span holds for a decoder that predicts from its own output: a pitch gain near 1 keeps an error alive for as long as the tone lasts.

- **Opus:** SILK's long-term and short-term synthesis (RFC 6716, 4.2.7.9), and CELT's coarse energy, predicted from the frame before (4.3.2.1), with its pitch post-filter (4.3.7.1). The 80 ms of RFC 7845 (4.6) are a pre-roll that sounds right, not a bound.
- **Speex, WMA Voice, xHE-AAC's ACELP:** the adaptive codebook and the synthesis filter.
- **A bound through the gains and lags** alone was tried on GSM 6.10, which has one tap: it was too short in 217 of 470 cuts, because it leaves out the synthesis filter's own memory and the rounding.

**The rule:** after a gap a second decoder runs beside the first. The first starts from zero state, the second keeps the state from before the gap. Audio is measured again once both have agreed within 1 LSB for 100 ms, and half as much time again has passed. Tried outside the decoders, with one unit lost:

| Signals | Cuts | Still off | Largest, LSB | Left out, s (median, 99 %, largest) |
| --- | ---: | ---: | ---: | --- |
| Speex, fixtures | 484 | 0 | 2 | 0.75 / 0.87 / 0.92 |
| Speex, tones | 150 | 0 | 2 | 2.36 / 5.94 / 5.94 |
| Opus, fixtures | 503 | 2 | 158 | 0.40 / 2.10 / 7.75 |
| Opus, tones | 144 | 0 | 0 | 0.58 / 5.48 / 5.96 |
| WMA Voice, without the half | 200 | 0 | 2 | 0.76 / 2.82 / 2.91 |
| GSM 6.10 | 470 | 23 | 968 | 0.73 / 5.72 / 5.94 |

- **It is a test, not a proof:** two wrong states can agree. That is why it waits half as long again.
- **Opus's two cuts:** one is in a stream with discontinuous transmission, where both decoders are silent and so agree. Only frames that code a signal should count. The other, in a 24 kbit/s file that switches modes, is unexplained; the part that builds this has to explain it.
- **After a failed checksum** the first decoder keeps its state, as today, and the second one starts from zero.
- **Work:** the span is decoded twice, and charged so.
- **GSM 6.10** does not get it. Its integer history keeps errors of 1 that the synthesis filter raises to hundreds of LSB on tones, so agreement says too little. After a lost frame nothing more of the stream is measured. The magic nibble is wrong only in damaged AIFF-C files.

### The other formats

| Format | Reason | Change | Cost |
| --- | --- | --- | --- |
| E-AC-3, transient pre-noise (built) | a correction copies earlier output (A/52:2018 Annex E 3.7); after a gap that output is not marked as damaged, as it is after a failed unit, and the correction is not made at all; the lost frame's own correction reaches back before it | mark everything up to the lost range and the 256 samples after it, withhold what a correction that cannot be made would write and follow corrections that read it; in every stream, withhold the 1,024 samples before a lost or failed frame and as far after it as a frame can put its transient (4,092 samples), and the last 1,024 where the last frame is lost | about 0.08 s a loss |
| E-AC-3, enhanced coupling (built) | a block needs the coupling channel of the blocks before and after it (Annex E 3.5.5), and its overlap carries the first on | 512 samples in place of 256 where the first frame after the damage uses it, and the 256 before the damage where the last block waited for the lost or failed frame | 11 ms |
| DTS, subband prediction (built) | the predictor is recursive (C.3.3): after a gap the error goes on for as long as the subband is predicted, up to the end of the stream in files with prediction in every subframe | bound the error of each subband from an unknown state, and leave it out of the measurements until the sum over the subbands, through the synthesis filter's gain, is under 4 LSB; the bound assumes that no subband is louder than a full-scale sine's, so a louder signal is not bounded | at most 0.06 s in the fixtures; up to 0.36 s in `-dca_adpcm` encodes of tones |
| A start somewhere else than at the stream's beginning (built: AC-3, E-AC-3, DTS) | after bytes that are no audio, a lost unit, another configuration or, in AC-3 and E-AC-3, an earlier failed frame the decoder does not know what was before, and a damaged header can make such a start | the first block (E-AC-3: up to its reach ahead), or the DTS span after a gap, is written and left out of the measurements | 5 to 11 ms; E-AC-3 up to 85 ms |
| The last unit lost or cut (built: E-AC-3) | no unit after it follows a gap | the parser tells the decoder at the end (`DecodeEnd.EndsAtLoss`), which leaves out what waits and the reach before; bytes that are no audio after the end of an undamaged E-AC-3 file also leave out its last 1,024 samples | up to 0.03 s |
| DTS in packets, a unit that is dropped (built) | bits flipped in the header leave no access unit, and the next one is not told of a gap; MP4 has the same code | the parser marks the gap | one after-gap span |
| E-AC-3 and AC-3, a syncframe that a damaged header gives to another substream (built) | bits flipped in the header make it one of a substream the stream has not had, so the program loses a frame without a gap, also in the first frame of a stream; raw files and packets | such a frame that fails its own check or its container's leaves a gap, and every program that starts after a failed frame starts somewhere else | one after-gap span, or one late start |
| DTS, a frame size that holds the next frames (built) | a flipped bit of FSIZE can make a frame a multiple longer, so that sync goes on behind the frames it holds | where the stream's headers follow inside it at the old spacing, the frame is cut there, as damaged, and the frames after it are read. Open: the stream's first frame, which has none before it to compare with (up to 33,229 LSB) | one after-gap span |
| Layer III after a failed frame (built) | later frames read main data out of the failed frame's bytes (ISO/IEC 11172-3, `main_data_begin`) | treat them as failed too, with the test that containers have (`ReadsFailedBytes`), for frames with a failed CRC-16, frames that cannot be read, and main data that reach back across lost sync | the frames that reach back: 7 at most in the fixtures (`external-lame390-alt-standard.mp3`, after 7 bytes of junk) |
| Layer III in free format (built) | a lost frame reads as a frame of twice the length, and the stream goes on with it (2.4.2.3) | no change of length to a multiple of the old one while headers still stand at the old spacing within 8 frames, also after several lost headers; where a stream starts, the shortest spacing that headers stand at is its length | none, less is lost |
| WMA Professional (built) | in the 32 kbit/s mode the frames after a failed one differ (up to 349 LSB, to the ninth frame): the stereo part's all-pass filters are recursive and carry the failed frame's signal on (the frames' syntax and scale factors are those of the undamaged decode) | leave out the 9 frames after it, as after a lost one | 0.66 s median |
| MP3+V (built) | the levels of a frame without readable data are unknown, and the next frame's start from them (hand-built files) | leave out the next frame | 0.03 s |

### Open points of the plan item

| Point | Decision | How, or why not |
| --- | --- | --- |
| A failed unit's header (AAC-ELD v2, 7 of 60 flips, 27.7 s) | build | read the units after it with the last trusted header; if they end cleanly under it, keep it and drop the failed unit's. If both headers read cleanly, the doubt stays |
| Failed CRC-16 in streams of mono and stereo frames | built | the frame starts the second channel's span whatever mode it reads, in the MPEG decoder, mp3PRO and MP3+V |
| ACELP with an unknown gain (26.6 LSB) and the endless taint (61 s where 0.3 s differ) | build | the two decodes above, in place of the taint. `xhe-fdk-mono-rap1` (608 LSB) is probably the same cause. Not tried on xHE-AAC yet |
| MPEG Surround parameters (29 s where 1.1 s differ) | build | trust each parameter band once it is coded across frequency, not all at once |
| PVC units (11 s where 0.3 s differ) | build | wait only for the noise floor; PVC codes the envelope in each unit |
| mp3PRO, 6 of 300 sequences up to 8.8 LSB | built | see [MPEG audio, as built](#mpeg-audio-as-built) |
| Bytes inserted or lost inside a frame, any layer | built | a frame whose end is not where the next header (or the `.mpp` record) stands is left out with the span that depends on it, with or without a CRC-16, which covers neither the samples nor the main data (ISO/IEC 11172-3 2.4.3.1). A frame before a recognized tag or the end of the file stays. Up to two zero bytes before the next header still chain ([mpeg-audio.md](../formats/mpeg-audio.md)): padding between frames is real, so one or two zero bytes that an insertion pushes out of a frame are not seen |
| A header damaged to one channel, any layer | built | a run of one or two frames without a CRC-16 whose channel count differs from both sides is left out. Real mp3PRO encoders write such a frame near their end (`external-nero-rom-mp3pro-vbr-low.mp3`, `external-musicmatch10-mp3pro-48k-vbr-q50.mp3`), and that frame is left out with them |
| A flipped bit of the bitrate makes a frame hold the next one | built | where a frame longer than the one before holds a header of the stream at the old spacing, and that header's frame ends where another starts, it is cut there, as damaged |
| The first frames damaged | built | a stream that starts behind bytes that are no frame's, also behind zero bytes (more than two), is measured from after its start, as later streams and `.mpp` are |
| mp3HD's numbering | build | try the numbers in a small window and at the table's MP3 places, and take the one whose checks agree; if several do, measure only proven units, as today |
| WavPack 3 with a correction file | build | if `crc2` fails or the correction file ends early, decode again without it, measure that audio by its own `crc`, and report it |
| Cut Matroska file with Windows Media Audio | build | if the Segment's stated size runs past the end of the file and the cut lies in a Cluster, the codec parser is told that audio is missing at the end. A cut in the Cues or Tags has lost none |
| Matroska cut right after the Cues with more data stated behind | open | the Segment's stated size says more would follow, but not whether audio; the last frames are measured as at the end of the stream |

## MPEG audio, as built

- **Reasons:** what a failed checksum spoils is left out as "checksum failed", also main data read from a failed frame. What is in doubt without one is left out as "damaged data" (`damagedData`): main data from a frame that cannot be read or across lost sync, a frame whose end no header follows or whose channel mode is in doubt, and what depends on them, in mp3PRO, MP3+V, MP3 Surround and mp3HD too.

The sweep (12 places per kind of damage in every file of a case, damages that something reveals), left out of the measurements in seconds as median, 99 % and largest:

| Case | Off, before | Off | Left out before | Left out |
| --- | ---: | ---: | --- | --- |
| Layer I | 0 | 0 | 0.01 / 0.02 / 0.03 | 0.01 / 0.03 / 0.04 |
| Layer II | 0 | 0 | 0.02 / 0.02 / 0.02 | the same |
| Layer III | 35 | 2 | 0.03 / 0.14 / 0.29 | the same |
| Layer III in free format | 9 | 0 | 0.02 / 0.21 / 0.21 | 0.02 / 0.02 / 0.02 |
| MP3+V | 6 | 4 | 0.05 / 0.78 / 0.84 | 0.05 / 0.81 / 0.86 |
| mp3PRO | 3 | 3 | 0.31 / 2.14 / 2.25 | 0.31 / 2.16 / 2.25 |
| MP3 Surround and mp3HD | 0 | 0 | unchanged | |

- **What is left:** nothing reveals these damages where they are.
  - Layer III, 2: a flipped bitrate bit makes a frame swallow the next one.
  - MP3+V, 4: flipped bytes inside frames that were already lost or without a CRC-16, a removed frame that leaves no trace, and a sine that starts again with another phase.
  - mp3PRO, 3: flipped bits in a frame's core data, which only later frames show.
- **mp3PRO's fault sequences:** none of the 300 committed ones differs by more than the bound (6 before). Two rules did it: an element header that fails its CRC inside a gap's span starts the span again with each frame up to the next header, and after mono frames the second channel's span waits for one more two-channel frame. A failed core CRC-16 before such a header is followed two frames further. Of 3,000 sequences 39 still have a miss (98 before), the largest 170 LSB, the same sequence as before.

## Parts and order

Each part takes its cases' `Known` out of the test. All but the last are independent.

1. **Opus and Speex:** the two decodes as a shared helper of the decoders. First, because it changes the most files.
2. **MPEG audio:** the bit reservoir, free format, the failed CRC-16, Layer I, MP3+V's next frame, mp3PRO's sequences. One part, since they share the frame loop. Built.
3. **E-AC-3 and DTS:** pre-noise, enhanced coupling, dropped units. Built.
4. **AAC:** failed header, MPEG Surround parameters, PVC. These only shorten spans.
5. **WMA Professional, GSM 6.10 and the cut Matroska file.** Built.
    - Left out after one damaged frame in WMA. Medians at 200 places for each fixture, lost and failed frame: WMA Standard 46 ms and 46 ms; WMA Professional 43 ms and 43 ms, and in its 32 kbit/s mode 0.66 s after a failed one. At most: WMA Standard 151 ms (its first packet lost) and 64 ms; WMA Professional 0.12 s and 0.09 s, but in its 32 kbit/s mode 1.11 s and 1.17 s.
6. **mp3HD's numbering.**
7. **WavPack 3.**
8. **WMA Voice and xHE-AAC's ACELP,** after part 1, with its helper.

At the end [damaged-units.md](damaged-units.md) and the table in [lossy-decoders.md](lossy-decoders.md#withheld-output) get the figure of each format.

## To decide

1. **Opus and Speex leave out more:** about 0.4 s and 0.75 s after a lost packet (0.08 s and 0.40 s today). It goes over 2 s in 6 of 503 cuts of the Opus fixtures, up to 7.7 s in a band-limited 24 kbit/s file, and to 6 s in steady tones. Recommended: accept it.
2. **The rule is tested, not proved, for these decoders.** The strict alternative measures nothing more after the first loss. Recommended: the two decodes.
3. **GSM 6.10:** nothing measured after a lost frame. Decided (the lead, 2026-12-26) and built.
4. **Layer III frames that read from a failed frame's bytes** are measured on purpose today, since the CRC-16 covers only the side information ([damaged-units.md](damaged-units.md)). Recommended: leave them out. Built.
