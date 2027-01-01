# One bound for measured audio after damage

Status: survey and design, for the 0.6 item of the [plan](../plan.md). The rule is stated in [damaged-units.md](damaged-units.md): after a lost unit or a failed checksum, a sample is measured again only once it is within 4 LSB of 16 bits of the undamaged decode. The survey below is the state before the parts; all eight parts are built ([parts](#parts-and-order)).

The four points [to decide](#to-decide) are decided.

## The test

`MeasuredBoundTests` (on `DamageBench`) damages one unit at a time and compares every measured sample with the undamaged decode.

- **Cases:** the lossy decoders, and the lossless ones (WMA Lossless, TrueHD, MLP, FLAC, ALAC, WavPack, TTA, TAK, Monkey's Audio). The Monkey's Audio and TTA cases rest mainly on files made to have many frames (`external-many-frames-*`; a case needs eight). A lossless decoder is exact, so its cases' bound is 0; a block placed past 2^24 samples (a flipped WavPack block index, which no CRC covers) has no position to compare by: unless it is withheld, what it holds is compared with the unit it was read from, and it counts as uncompared where no unit matches it. Four files are left out: one that states four channels and holds six, one that lies past that limit undamaged, and two FLAC files whose blocks overlap in the undamaged decode, so that what another block wrote over would be compared.
- **Flipped bits that nothing shows:** where a damage of several flipped bits is off, the harness decodes every smaller set of those bits, and what a set that nothing shows gives by itself is not counted.
- **Damages:** a unit the decoder is not handed, a packet the container lost or whose checksum fails with bits flipped, and a unit's bytes in the file zeroed or flipped. For the lossless decoders also a file that ends inside a unit, and zeros from inside a unit to its end (not where the format has no check over a unit, since much of what they decode to shows nothing). ALAC has no check: a frame that none of the encoders of Encspect's test files writes so (bytes after its end tag or none, another channel count than the cookie's, a sample beyond the bit depth) is damaged and left out.
- **Units nothing vouches for:** a lossless decoder measures no sample of a unit it cannot decode, or of the unit the file ends inside where the check follows the audio (FLAC, TTA, TAK, TrueHD, MLP), whether the sample is right or not. A decoder that writes chunk by chunk shows this only with units of more than a chunk, so Monkey's Audio has a fixture with frames of 12,288 samples. TTA's CRC-32 already withholds a damaged frame, so only a damaged header reaches this there (`TtaDecoderTests`).
- **Positions:** units are matched by their place in the file, since a lost unit can move every position after it. A block that begins before the end of the one before it (a flipped WavPack block index) ends the harness's decode there, as it ends the measuring ([spectral-analysis.md](spectral-analysis.md)), unless the undamaged file goes back too.
- **Noise:** the undamaged decode runs a second time with its noise generators, and the phases of its generated sines, set at every unit to the damaged decode's. What still differs is counted. mp3PRO is decoded without noise, MP3+V with noise that repeats per frame, and Extended HE-AAC with the signs taken off the lines the frequency domain core's noise filling fills (their level stays; TCX's noise filling keeps its signs): a unit after a gap draws its pre-roll's noise first, which the undamaged decode does not, so the generators cannot be aligned there.
- **Committed run:** 12 places per kind of damage in one file per case, a few seconds in all. A case that breaks the rule states today's largest difference (`Known`), and the test fails once the case keeps the rule, so that the figure goes.
- **Sweep:** `MEASURED_BOUND_PLACES` (places per kind, in every file of the case), `MEASURED_BOUND_CASE` (one case) and `MEASURED_BOUND_REPORT` (a file for one line per damage).

## The random run

The committed run and the sweep try places chosen in advance. The nightly run draws them: a CI job of its own on Linux x64 (`random damages`), in the nightly run and a full manual run only, for half an hour on all of the runner's cores.

- **Draws:** every case of the test gets an equal share of the time, and draws a file, a kind of damage, a unit and the bits. Half of the time a second unit, one to six after the first, is damaged the same way; not with flipped bits, since those of one unit can be shown by the file and those of the other by nothing.
- **Seed:** new in every run, printed in the log and the report. A seed gives each case the same sequence of damages, each once, on every machine while the fixtures are the same; a slower machine gets less far in it. A case that has run every damage it can draw ends before its share is used.
- **Report only:** a measured sample more than 4 LSB off, or one with nothing to compare with, is listed in the log, the job summary (also the artifact `random-damage`) and as warnings, largest first, at most 100 of each case, the cases that are open last and their files left to them. Each line repeats its damage, so that it can become a committed case.
- **Red:** an exception, a damage without a result after five minutes, a case without a single damage, or no report.
- **Shown by the stream:** a damage counts as shown, and its samples as bound by the rule, when the damaged stream has another number of units or other units are flagged. A unit that swallows the next one exactly (a flipped bitrate bit) counts so, although nothing in the file says so. In a lossless codec a damage also counts as shown when the decoder leaves out other samples than in the undamaged decode, which is how a checksum over decoded audio shows one (Monkey's Audio, WavPack, mp3HD).
- **Covered:** the kinds of damage above in the kinds of streams the fixtures hold, no others: a coding tool, a configuration or a length that no fixture has is not tried, and neither are damages of other shapes, such as bytes inserted or cut.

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

The figures from before any decoder was changed.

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
| Extended HE-AAC | 1 of 576 | 608 | 0 / 5,483 / 9,238 | 0.19 / 2.43 |
| MP3+V | 2 of 196 | 298 | 0 / 746 / 824 | 0.05 / 0.84 |

- **Recursive speech decoders:** Speex, WMA Voice and GSM 6.10 settle within a second on speech and noise and take seconds, or never settle, on steady tones. GSM 6.10's figures are from five uncommitted signals (speech, noise, tones) encoded with FFmpeg's libgsm, since the fixtures are too short.
- **E-AC-3:** all but one of the failures are in frames with transient pre-noise processing or enhanced coupling.
- **Layer III:** 14 of the 18 are free-format files, 4 are frames after one with flipped bits.
- **MP3+V:** a third difference (567 LSB) is a generated sine that starts again with another phase, so it is outside the rule.

## Design

### Recursive decoders: trial decoders that must agree

No fixed span holds for a decoder that predicts from its own output: a pitch gain near 1 keeps an error alive for as long as the tone lasts.

- **Opus:** SILK's long-term and short-term synthesis (RFC 6716, 4.2.7.9), and CELT's coarse energy, predicted from the frame before (4.3.2.1), with its pitch post-filter (4.3.7.1). The 80 ms of RFC 7845 (4.6) are a pre-roll that sounds right, not a bound.
- **Speex, WMA Voice, Extended HE-AAC's ACELP:** the adaptive codebook and the synthesis filter.
- **A bound through the gains and lags** alone was tried on GSM 6.10, which has one tap: it was too short in 217 of 470 cuts, because it leaves out the synthesis filter's own memory and the rounding.

**The rule for Opus and Speex** (built, `TwinSpan`): after a gap or a failed checksum two trial decoders run beside the first. They start from zero state with a loud, known disturbance in every memory that carries over. Audio is measured again when all of these hold:

- Both trial decoders have stayed within 1 LSB of the first for 100 ms. Blocks that peak under 256 LSB don't add to the 100 ms.
- CELT has decoded two frames that are not transient, or was reset, or the stream is SILK only.
- Both were then disturbed again, by about 1 LSB, and have again stayed within 1 LSB for 100 ms, twice over (`TwinSpan.Rounds`; decided by the user on 2026-12-27: [why](#recursive-decoders-trial-decoders-that-must-agree)).
- A Speex frame without a submode (noise at one rounded level) adds nothing to the 100 ms either.

A block is an Opus packet (up to 120 ms) or a Speex frame (20 ms), all channels together. A Speex stream that begins with a gap is measured only once the trial decoders agree. The 20 frames that Speex and the 80 ms that Opus do not write after a gap (Opus also after a frame of 0 bytes) are as before; an undamaged stream has nothing left out at its start.

**Proven: two memories of Speex.** Agreement says nothing about them, so the decoder carries along the least and the greatest value the stream's own can have. Each update is monotone, so the stream's value stays between the two, and once they are equal it is certain.

| Memory | Read by | Until it is certain |
| --- | --- | --- |
| Running mean of submode 1 (`_vocMean`), with the two excitation values before it | submode 1 | a frame of submode 1 opens trial decoders that take one end each. Where the ends are at most 4 apart, only the blocks that differ are left out; wider, the first difference opens the span in full. No span ends in such a frame |
| Smoothed stereo gains | every stereo frame, at a size that depends on the audio | a block is left out where the two ends would differ by more than 2 LSB in some sample. The ends stay 48 of 16,384 steps apart for good after a loss (each rounds to within 24 of the target), which is 2 LSB at a sample of 682 and 96 at full scale: with a fixed balance, only quiet blocks are measured again |

**Memories of Speex that a trial decoder takes over from the written decode.** When a frame reads something the written decode cannot vouch for after the span has closed, the trial decoders are copies of it. A copied memory never disagrees, so each needs a reason, or values of the trial decoders' own:

| Memory | Why the copy is right, or what the trial decoders take instead |
| --- | --- |
| Excitation history, synthesis filter memory, previous filter (`_interpQlpc`) of the narrowband | every frame reads them, so the agreement that closed the span showed them |
| Previous line spectral pairs (`_oldQlsp`), `_isFirst` of every band | a frame that does not write them sets `_isFirst`, which makes the next one take its own |
| Filter memories of the layers and of the quadrature mirror filter | every frame reads and writes them |
| High-pass filter memory, gain at pi and discontinuous transmission flag of the narrowband | written only by frames with a submode. While the last one decoded since the loss was not decoded where the trial decoders agree (or none was): values of their own, and no span ends in a frame that reads them |
| Excitation delay, gain at pi and excitation level of a layer | written only by frames with the layer, and made of the band below. While the last frame with the layer was not decoded where the trial decoders agree: the same |
| Level and filter of a layer's high band (`_lastEnergy`, `_interpQlpc`), read by discontinuous transmission | the level is made of the band below. While the last frame with the layer was not decoded where the trial decoders agree: 0 and 32,767 for the level, filters of their own |
| Stereo balance, energy ratio and smoothed gains | the bounds above. The gains' rounding stops 24 steps short of the target from either side, so trial decoders with gains of their own would never agree; they take the written decode's every frame |
| Mean of submode 1 and the two excitation values before it | the bounds above: one end each |
| Noise generator seed, pulse phase of submode 1 (`_seed`, `_vocOffset`) | the stream does not code them; they decide where generated noise and pulses fall, not their level, so both are taken from the written decode every frame |

The trial decoders of Opus take nothing from the written decode: they start from a reset decoder with the disturbance.


**Memories of Opus that only some frames read or write.** None needs more than what the rule above has:

| Memory | Read by | Covered because |
| --- | --- | --- |
| CELT's energies of the two frames before | anti-collapse, in transient frames (RFC 6716, 4.3.5) | the two frames that are not transient |
| Comfort noise, concealment parameters and seed of SILK; background energy, pitch index and filter of CELT's concealment | concealment alone, which the analyzer runs only for the 5 ms at a mode change without redundancy (a frame of no bytes resets the decoder) | those 240 samples are left out for the rest of the stream after a loss |
| SILK's stereo predictor and side history | stereo frames | cleared where a stream goes from mono to stereo |
| SILK's side channel decoder | frames that code the side channel | restarted after frames without one, and initialized where mono becomes stereo |
| The side channel's resampler | the first mono frame after stereo | written by the stereo frame before it, or copied from the first channel's |
| Redundant CELT frame's state | a frame with redundancy | written by the CELT frames before it, or reset first |
| CELT's bands outside the coded range and the second channel's energies in mono | wider bandwidth or stereo later | every frame writes them |

**Tested, not proven:** everything else. SILK keeps its history in 16 bits and its synthesis filter in 1/16384, so a small difference need not die out: in voiced signal it can settle on another track and stay there. No finite test of agreement rules that out; only a reset clears it. The 256 LSB are of all channels together, so a silent stream beside a loud one in one block counts (3.1 LSB seen).

**Cuts found on the way**, each a sample measured while still off, and what closed it:

| Kind | Closed by |
| --- | --- |
| After a frame of no bytes or a mode change, the state from before the gap and a fresh start agree at once and are both wrong | trial decoders that start from a loud disturbance |
| Differences that decode within 1 LSB in a pause and are raised by the next onset | blocks under 256 LSB don't add to the 100 ms |
| SILK and Speex settling on another track after agreeing | the small disturbance and another 100 ms, twice |
| CELT's energies, read by the next transient frame | the two frames that are not transient |
| The same, where the two frames came right after the loss, while the energies were still off | they count anew from the first agreement |
| Speex's running mean of submode 1 | the bounds |
| Speex's high band after the layer stops: the copies took the written decode's level and filter and agreed with it (up to 12,641 LSB) | values of their own, until a layer frame where the decodes agree |
| A coded or layer frame right after a loss counted as writing memories that it made of wrong ones (up to 29,920 LSB in crafted streams) | it counts only where the trial decoders agree |
| A Speex stream that lost its first packet was measured from the start | the trial decoders start there too |
| Speex's memories that only some frames write, trusted for good after one agreement although the decodes parted again (up to 33 LSB) | every frame that writes them says anew |
| Speex's frames without a submode, whose noise at one rounded level agreed in decoders that were apart (up to 55 LSB) | they add nothing to the 100 ms |
| A span whose 100 ms ended with a frame's last sample stayed open for the next frame, which was neither watched nor compared (up to 14,079 LSB in Speex; Opus reached it too, where it changed nothing: it has no memory to watch) | the span closes with that block |
| Trial decoders that never agreed on Speex, because the disturbance wrote 6 excitation samples that no frame writes (left out more, not less) | the disturbance stops at the frame's end |
| Extended HE-AAC's MPEG Surround 2-1-2: the upmix's smoothed phases carried a loss past its span, and the flag that chooses their threshold could stay wrong (up to 1,505 LSB on Fraunhofer's Sintel at 24 kbit/s; 67 LSB on `xhe-fdk-tones-24k`, found by a review) | after a loss the decoder follows what the stream's smoothed phases can be, with both thresholds where the flag is unknown, and measures where all of it agrees ([usac.md](usac.md#upmix-phases-after-a-loss)). 28 losses in 120 s of Sintel: none off; left out per loss a median of 3.2 s, a mean of 3.4 s and at most 6.5 s; at 29 other places of the review a median and mean of 3.6 s and at most 6.9 s. Without following the phases: 1.6 s on average, 14 of the 28 off |

**Measured in the decoders as built,** by a sweep over every Opus and Speex fixture in Ogg, Matroska and MP4, as it is and with its packets repeated (6 times for Opus, 12 for Speex), so that more cuts have audio left to be measured in. One or two units or packets are lost, failed, zeroed or flipped, at random places, at the start, after a seek and at changes of mode or channels. Only cuts after which something is measured again say something:

| Signals | Cuts | Measured again | Off | Largest, LSB | Left out, s (median, 99 %, largest) |
| --- | ---: | ---: | ---: | ---: | --- |
| Opus, fixtures | 11,655 | 5,035 | 0 | 0.01 | 0.54 / 4.39 / 7.39 |
| Opus, repeated | 1,728 | 1,437 | 0 | 0.01 | 2.44 / 5.55 / 7.21 |
| Speex, fixtures | 5,209 | 506 | 0 | 2 | 0.68 / 3.42 / 5.65 |
| Speex, repeated | 2,111 | 2,111 | 0 | 4 | 1.89 / 6.48 / 8.85 |

So the test rests on 6,472 of 13,383 Opus cuts and 2,617 of 7,320 Speex cuts. The fixtures are short, so most Speex cuts there end before anything is measured again.

`MeasuredBoundTests` makes the same comparison in the test run; with `MEASURED_BOUND_PLACES=40` it made 5,611 Opus and 2,650 Speex damages that the stream shows, none past the bound (largest under 0.1 and 2 LSB).

- **Why not the state from before the gap:** it lacks what the lost packet put into the memories, just as a fresh start does.
- **After a failed checksum** the first decoder keeps its state; the trial decoders start from zero.
- **A stream that stays under 256 LSB** is not measured again after a loss, and a steady tone can leave out the rest of the file.
- **Work:** the span is decoded three times. The two trial decodes are charged to a budget of their own, twice the decoding budget (`DecodeContext.AddTrialWork`), since a span can run to the end of the stream (silence): an undamaged hour with one lost packet decodes exactly as far as without the loss, and a crafted file costs at most three times what it did.
- **Speex's submode 1** generates a pulse train whose phase the stream doesn't code; it is treated like a noise generator.
- **GSM 6.10** does not get it. Its integer history keeps errors of 1 that the synthesis filter raises to hundreds of LSB on tones, so agreement says too little. After a lost frame nothing more of the stream is measured. The magic nibble is wrong only in damaged AIFF-C files.

**WMA Voice** (built) has the same helper and the same two further disturbances. After a lost superframe the decoder still writes nothing for the first 0.65 s; measuring starts again only once the trial decoders have also agreed, and after a failed checksum once they have agreed, with no fixed span. Superframes with a silence frame (comfort noise) add nothing to the 100 ms. Where the trials never agree, the rest of the stream is left out. On a steady tone that can be everything: on the 3 s file of a 16 kHz tone nothing is measured again up to its end. With that file's packets looped to 63 s (a loop that swells to 7.5 times full scale, so weak evidence) measuring resumed 6.2 to 9.0 s after the loss, where the written decode had been within 4 LSB since 0.7 to 2.9 s after it. No fixed wait ends the trials: nothing bounds the error on such a signal. Pulses concealed with a silence gain that no silence frame has written since the loss open the span again. GSM 6.10 does not get the trials (above).

**Extended HE-AAC's linear prediction domain core** (built) has the same helper and the same two further disturbances, but only to end a wait that is already there sooner: the core's rules for what depends on the lost filter and memory stay, and measuring starts earlier where the trial decoders agree. Blocks under 256 LSB add nothing to the 100 ms, so silence and digital zero end no wait. The trials start after the first frame that follows one of this core, since the frame after a gap builds the memories anew (from the other core's tail) and would wipe the disturbance out of the trial decoders too; and not while units still depend on one that failed its checksum. A lost first unit has no trials, as at the start of a stream.

Measured, one damaged unit per run, lost and failed, against the decoder without the trials:

| Files | Cuts | Off before / now | Left out before, s: median / largest | Left out now, s: median / largest |
| --- | ---: | ---: | ---: | ---: |
| ISO/IEC 23003-3 linear prediction domain conformance streams (18, not committed), lost unit | 358 | 0 / 0 | 0.43 / 60.72 | 0.43 / 1.84 |
| The same, failed unit | 358 | 0 / 0 | 2.40 / 60.72 | 1.68 / 4.96 |
| The committed Extended HE-AAC fixtures | 4,286 | 0 / 0 | 0.17 / 5.63 | 0.17 / 5.63 |

- The largest values hold for the table's own cuts, and other cuts go higher: the review's sample of the same conformance streams (652 lost and 344 failed units) left out at most 3.1 s after a lost unit (61.8 s before) and 5.4 s after a failed one (61.0 s).
- The gain is in long runs of ACELP frames: the streams that left out up to a minute after a lost unit leave out a few seconds at most.
- The trial decoders are built at the first loss that leaves the core something to end, and their setup is charged to the trial budget: a stream without damage pays nothing for them.
- On the committed files only `xaac-lpd-long.m4a` changes (72 cuts shorter, none longer; lost units: median 2.8 s before, 1.3 s now). The cuts the sweep once listed as off were not of this core's wait (below).
- **Settings stated in only some units** (HE-AAC and AAC-ELD: SBR's header; Extended HE-AAC: the UsacConfig of an audio pre-roll): a lost unit can take a change with it that nothing in the units after it shows (up to 1.5 million LSB in joins of two encodes). Built: after a gap, the units wait (`SettingsAhead`, at most 512 units) for the next one that states the settings; in SBR, until each element whose header is in force has stated its own. Where those differ from the ones in force, the waiting units are written and left out of the measurements as after a gap; a stream whose settings stay the same loses nothing more.
  - Measured: joins of two encodes, the first unit of the second lost or zeroed, with up to two more units: HE-AAC in ADTS 8 of 198 cuts off before, 0 now; in MP4 90 of 768, 0 now; AAC-ELD 0 of 396 and Extended HE-AAC with one AudioSpecificConfig 0 of 162, unchanged; Extended HE-AAC with different configurations 219 of 1,686, 48 now (the exceptions below). On the committed AAC fixtures (4,205 lost units) only `xaac-fd-config-change.m4a`, whose settings change, leaves out more. A header in force that no unit stated, as AAC-ELD's from its AudioSpecificConfig, is waited for too, from the first unit after a loss where none was read before it.
  - A unit that failed its checksum can hide a header it held, so in HE-AAC and AAC-ELD the units after it wait too, for SBR's header and for parametric stereo's. Where the header was stated twice or more before the failed unit, the units up to its next statement are left out as "checksum failed", whatever it states: one equal to the one before shows nothing (on `windows-hev2-m4a-cbr-st44.m4a`, one flipped bit of unit 8 had 11,540 LSB measured before the wait), since the unit may have changed it and that statement changed it back. Where it was stated once, they are left out only where the next statement differs, so a stream whose settings stay the same loses nothing. A loss during the wait keeps them out. Exception, damage that nothing reveals: SBR's header and parametric stereo's are each counted for itself, a failed unit waits for one only where it was stated within the last 512 units, and the wait ends after 512 units also where no header came. A change that the unit hid is measured where no header of its kind within that look-ahead before or after it shows it, or, of a header stated once, where the next one states it as before.
  - **Extended HE-AAC, a change that nothing states again** (libxaac's encoder writes one pre-roll, at the start): while a statement is waited for, two units within 24 of each other that do not read (a dependent unit without context does not count) raise the doubt that the configuration in force is not the stream's, and 4 units in a row that read to their last byte with no finding take it back and show the units before them right. A statement decides first; the doubt is acted on only when the wait ends without one (the end of the stream or the bound), and then everything after the last such 4 units, or from the gap where there are none, to the next statement or the end is left out. It took 186 cuts off to 48. Under a wrong configuration a unit that reads leaves bytes behind it nearly always, while damaged units under the right one are followed by units that read to their end.
  - **What it costs where the configuration is the right one:** on the committed Extended HE-AAC files no single lost unit (2,280) and no lost unit followed by one with flipped bits (1,592) leaves out more. Of 2,340 bursts (several units lost, zeroed, flipped, cut or replaced by random bytes, or 4,096 random bytes) 28 leave out more than without the rule: 362 units, 13 on average, at most 62; 15 of the 28 are in `xaac-esbr-tools-mono.m4a`, and 5 end within 8 units of their file's end, where no 4 units are left to take the doubt back. With a unit lost early and two that do not read shortly before the end, 32 files leave out 12 units more in all.
  - **Trailing bytes as a further sign** (5 units that leave bytes behind them, in a stream whose units did not before the loss) was built and measured and is left out: it would take the 48 cuts to 18, and 3 of 2,618 single losses, at the start of a file, would leave out 32 units more.
  - **Exception: a change that nothing shows** (the 48: the units read under the old configuration, or only one does not), and in SBR's header one that is never stated again or is taken back before the next statement. The units between are measured. AAC-ELD with a header in its first unit alone is the same: a change of its frequency tables would break the reading there too, one of limiter or smoothing fields would not, and the sign is not built for SBR.
  - The next statement is not waited for longer than 512 units; after that the units are measured. Extended HE-AAC files state their configuration again every 10 s (the `ezcd-fdk` and `ezcd-iis` test files every 214 units), which is 469 units at 48 kHz and 1,024 samples a unit. A waiting unit keeps none of its bytes, and its values packed (`RecordPacking`): on the test files at most 7.5 KB a unit (2 KB on average for stereo, 3.3 KB for 7.1), so 512 units take at most about 4 MB, against a limit of 16 MB. The wait delays the decoding, and takes no more work.
- The two other cuts an earlier sweep listed (`exhale-silent-lead.m4a`, unit 83 lost or failed, 6,298 LSB) were the comparison's own, from noise drawn for the pre-roll (above): 0 LSB with the signs off.
- On 20 uncommitted encodes of libxaac's encoder (speech, a steady tone, a quiet start and a silent middle, each with the linear prediction core alone, switched with the frequency domain core, with audio pre-roll, under SBR and under MPEG Surround; 800 cuts) none was off and none longer. With the linear prediction core alone or with pre-roll the median fell from 1.4 s to 1.0 s; the largest stayed 7.4 s (the first unit lost). The switched, SBR and MPEG Surround encodes did not change: the other core, SBR's and MPEG Surround's own waits decide there, and the steady tone settles before the trials agree.

Measured, one damaged unit per run, every unit from the fourth packet on, lost and failed, on the 8 committed Windows files and the 11 of `wmavoice-samples.json`, with the comfort noise of both decodes read from one place (its place follows a count that a loss shifts, which is outside the rule) and each superframe compared with the one read from the same packet:

| Signals | Cuts | Off before | Off now | Left out now, s: median | mean | largest | Before: median, largest |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| Steady tone (16 kHz) | 22 | 14 | 0 | 1.02 | 0.99 | 2.10 | 0.66, 0.66 |
| The other files | 1,574 | 20 | 0 | 0.85 | 0.88 | 2.35 | 0.66, 1.26 |

The steady tone's figures are the end of its 3 s file: nothing is measured again after a loss there, so its 0 off says only that nothing was measured.

**Left out in long files:** 65 Ogg fixtures looped to 210 s, a loss about every 20 s (so a figure ends at about 20 s): Opus 43 files, median of the files' means 0.79 s, mean 4.52 s, 7 files never measured again between losses (3 pitched SILK, 4 ambisonics); Speex 22 files, 1.70 s and 2.24 s, largest 6.1 s.

**How many times the trial decodes are disturbed again** (`TwinSpan.Rounds`): twice, decided by the user on 2026-12-27. With one, cuts were measured while still off:

- Speex, up to 56 LSB, in encodes of decaying notes;
- Opus, up to 69 LSB, in two of the review's 65 files, SILK encodes of noise with level steps under a switched voice.

Each has a case in `MeasuredBoundTests` that fails with one (44 and 50 LSB there). Off below: a measured sample more than 4 LSB from the undamaged decode. The times are of the cuts with at least half of the file left, where one that is never measured again counts as the time left (so the 99 % and the mean are lower than in a longer file). One lost unit per cut.

**Speex:** 72 files of 20 s by libspeex (decaying notes, tones, speech-like pulses and music; three qualities, narrowband to ultra-wideband, mono and stereo), every 10th unit, and the 12 files of the review's script of decaying notes (quality 8, narrowband), every unit; measured before the span that ends with a frame was closed with it, which leaves these signals' cuts off as they are and can change the other figures a little:

| Signals | Rounds | Cuts | Measured again | Off | Largest, LSB | Left out, s: mean | median | 99 % | Never measured again |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| All | 1 | 7,200 | 5,743 | 0 | 4 | 3.8 | 2.6 | 15.5 | 3 % |
| All | 2 | 7,200 | 5,189 | 0 | 4 | 5.2 | 3.5 | 16.9 | 6 % |
| All | 3 | 7,200 | 4,735 | 0 | 4 | 6.4 | 4.4 | 18.5 | 12 % |
| Mono alone | 1 | 3,600 | 3,189 | 0 | 3 | 2.2 | 1.9 | 8.3 | 0 % |
| Mono alone | 2 | 3,600 | 3,061 | 0 | 3 | 2.9 | 2.8 | 9.3 | 0 % |
| Stereo alone | 1 | 3,600 | 2,554 | 0 | 4 | 5.5 | 4.8 | 17.4 | 6 % |
| Stereo alone | 2 | 3,600 | 2,128 | 0 | 4 | 7.4 | 7.3 | 18.3 | 12 % |
| The review's notes | 1 | 4,716 | 590 | 8 | 44 | 5.5 | 5.4 | 7.9 | 76 % |
| The review's notes | 2 | 4,716 | 366 | 0 | 2 | 5.7 | 5.6 | 7.9 | 84 % |
| The review's notes | 3 | 4,716 | 245 | 0 | 2 | 5.8 | 5.8 | 7.9 | 90 % |

**Opus:** 48 files of 20 s by libopus (the same four signals; 16, 32 and 64 kb/s for voice and audio, mono and stereo), 12 at the default bitrates of libopus and opusenc (speech and music), and the review's 65 files of 10 s, mostly SILK; every 13th unit. A file's mode is that of 80 % of its packets:

| Mode | Rounds | Cuts | Measured again | Off | Largest, LSB | Left out, s: mean | median | 99 % | Never measured again |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| CELT | 1 | 3,502 | 3,391 | 0 | 0 | 0.6 | 0.5 | 1.6 | 0 % |
| CELT | 2 | 3,502 | 3,364 | 0 | 0 | 0.7 | 0.6 | 2.1 | 0 % |
| SILK (the review's noise) | 1 | 2,890 | 574 | 2 | 60 | 6.2 | 6.8 | 10.0 | 78 % |
| SILK (the review's noise) | 2 | 2,890 | 520 | 0 | 0 | 6.3 | 6.8 | 10.0 | 79 % |
| Hybrid | 1 | 885 | 453 | 0 | 0 | 7.3 | 1.9 | 19.9 | 44 % |
| Hybrid | 2 | 885 | 432 | 0 | 0 | 7.8 | 2.9 | 19.9 | 44 % |
| Mixed | 1 | 461 | 353 | 0 | 0 | 3.8 | 1.6 | 19.4 | 17 % |
| Mixed | 2 | 461 | 340 | 0 | 0 | 4.4 | 2.5 | 19.4 | 17 % |

Left out after one lost packet in the 12 files at default bitrates (median and 99 %, s):

| Files | One round | Two rounds |
| --- | --- | --- |
| Music (CELT) | 0.4 / 0.5 | 0.5 / 0.6 |
| Speech coded as CELT (opusenc, and libopus in stereo or for audio) | 0.9 / 1.6 | 1.5 / 2.1 |
| Mono speech from libopus for voice (hybrid) | 1.5 / 2.1 | 2.4 / 3.1 |

**What the reviews found.** On 70 files of decaying notes (28,560 cuts), with one round 11 of 12,165 Speex cuts that were measured again were off, with two none of 9,523. Later reviews found cuts off with two, from three faults in the rule that are closed and tested now (memories trusted for good, frames without a submode, and a span that ends with a frame, above). This is tested, not proven: the cuts found so far that have a test are closed, and nothing shows that there are no others.

### The other formats

| Format | Reason | Change | Cost |
| --- | --- | --- | --- |
| E-AC-3, transient pre-noise (built) | a correction copies earlier output (A/52:2018 Annex E 3.7); after a gap that output is not marked as damaged, as it is after a failed unit, and the correction is not made at all; the lost frame's own correction reaches back before it | mark everything up to the lost range and the 256 samples after it, withhold what a correction that cannot be made would write and follow corrections that read it; in every stream, withhold the 1,024 samples before a lost or failed frame and as far after it as a frame can put its transient (4,092 samples), and the last 1,024 where the last frame is lost | about 0.08 s a loss |
| E-AC-3, enhanced coupling (built) | a block needs the coupling channel of the blocks before and after it (Annex E 3.5.5), and its overlap carries the first on | 512 samples in place of 256 where the first frame after the damage uses it, and the 256 before the damage where the last block waited for the lost or failed frame | 11 ms |
| DTS, subband prediction (built) | the predictor is recursive (C.3.3): after a gap the error goes on for as long as the subband is predicted, up to the end of the stream in files with prediction in every subframe | bound the error of each subband from an unknown state, and leave it out of the measurements until the sum over the subbands, through the synthesis filter's gain, is under 4 LSB; the bound assumes that no subband is louder than a full-scale sine's, so a louder signal is not bounded | at most 0.06 s in the fixtures; up to 0.36 s in `-dca_adpcm` encodes of tones |
| A start somewhere else than at the stream's beginning (built: AC-3, E-AC-3, DTS, AAC in ADTS) | after bytes that are no audio, a lost unit, another configuration or, in AC-3 and E-AC-3, an earlier failed frame the decoder does not know what was before, and a damaged header can make such a start | the first block (E-AC-3: up to its reach ahead), or the DTS span after a gap, is written and left out of the measurements; AAC takes the start as a gap, so that span is not written (and HE-AAC v2 waits for its first parametric stereo parameters coded across frequency) | 5 to 11 ms; E-AC-3 up to 85 ms; AAC one block (23 ms at 44.1 kHz, more with prediction), HE-AAC 3 to 4 blocks, HE-AAC v2 until the next parametric stereo header |
| The last unit lost or cut (built: E-AC-3) | no unit after it follows a gap | the parser tells the decoder at the end (`DecodeEnd.EndsAtLoss`), which leaves out what waits and the reach before; bytes that are no audio after the end of an undamaged E-AC-3 file also leave out its last 1,024 samples | up to 0.03 s |
| DTS in packets, a unit that is dropped (built) | bits flipped in the header leave no access unit, and the next one is not told of a gap; MP4 has the same code | the parser marks the gap | one after-gap span |
| E-AC-3 and AC-3, a syncframe that a damaged header gives to another substream (built) | bits flipped in the header make it one of a substream the stream has not had, so the program loses a frame without a gap, also in the first frame of a stream; raw files and packets | such a frame that fails its own check or its container's leaves a gap, and every program that starts after a failed frame starts somewhere else | one after-gap span, or one late start |
| DTS, a frame size that holds the next frames (built) | a flipped bit of FSIZE can make a frame a multiple longer, so that sync goes on behind the frames it holds | where the stream's headers follow inside it at the old spacing, the frame is cut there, as damaged, and the frames after it are read. Open: the stream's first frame, which has none before it to compare with (up to 33,229 LSB) | one after-gap span |
| Layer III after a failed frame (built) | later frames read main data out of the failed frame's bytes (ISO/IEC 11172-3, `main_data_begin`) | treat them as failed too, with the test that containers have (`DoubtOfMainData`), for frames with a failed CRC-16, frames that cannot be read, and main data that reach back across lost sync | the frames that reach back: 7 at most in the fixtures (`external-lame390-alt-standard.mp3`, after 7 bytes of junk) |
| Layer III in free format (built) | a lost frame reads as a frame of twice the length, and the stream goes on with it (2.4.2.3) | no change of length to a multiple of the old one while headers still stand at the old spacing within 8 frames, also after several lost headers; where a stream starts, the shortest spacing that headers stand at is its length | none, less is lost |
| WMA Professional (built) | in the 32 kbit/s mode the frames after a failed one differ (up to 349 LSB, to the ninth frame): the stereo part's all-pass filters are recursive and carry the failed frame's signal on (the frames' syntax and scale factors are those of the undamaged decode) | leave out the 9 frames after it, as after a lost one | 0.66 s median |
| MP3+V (built) | the levels of a frame without readable data are unknown, and the next frame's start from them (hand-built files) | leave out the next frame | 0.03 s |

### Open points of the plan item

| Point | Decision | How, or why not |
| --- | --- | --- |
| A failed unit's header (AAC-ELD v2, 7 of 60 flips, 27.7 s) | not built | it would have the parser read the units after a failed one twice and pick the header by how they end, so that a checksum changes what the parser reads and reports; the gain is for flipped bits in a header alone |
| Failed CRC-16 in streams of mono and stereo frames | built | the frame starts the second channel's span whatever mode it reads, in the MPEG decoder, mp3PRO and MP3+V |
| ACELP with an unknown gain (26.6 LSB) and the endless taint (61 s where 0.3 s differ) | build | the trial decodes above, in place of the taint. `xhe-fdk-mono-rap1` (608 LSB) is probably the same cause. Built (part 8), beside the taint instead of in its place |
| MPEG Surround parameters (30 s where nothing differs) | not built | trusting each kind of parameter on its own, once coded across frequency, left out as much as before (ISO's MPEG Surround 2-1-2 and low delay streams): the streams code a kind along time until an independent frame |
| PVC units (13 s where nothing differed) | built | a PVC unit ends the wait with its noise floor and a stated prediction filter id; it codes no envelope, so the envelope values stay unknown, and a later unit whose first envelope is coded along time starts the wait again (up to 5,461 LSB without that, in crafted streams). Not tried: a switch of PVC in the linear prediction core right after a loss, where the core's own wait is the longer one. Where the crossover falls after a PVC frame with a variable border, the bands it uncovers in that border's slots hold what an earlier frame wrote (the standard generates them with the crossover of the frame before), so after a damage such a frame is left out (up to 7,015 LSB otherwise, in crafted streams). ISO's PVC streams: 175 s left out becomes 32 s over 48 damaged units, none off |
| Chirp factors of noise bands the header does not have (30 LSB) | built | each noise band stays unknown until a frame that uses it has a factor that no longer depends on the lost one; a later header that brings a band back read its stale memory, seconds after the damage (ISO's low delay SBR, `er_eld_sbr_gh_1_48`). The six `er_eld_sbr_gh` streams leave out about twice as much |
| mp3PRO, 6 of 300 sequences up to 8.8 LSB | built | see [MPEG audio, as built](#mpeg-audio-as-built) |
| Bytes inserted or lost inside a frame, any layer | built | a frame whose end is not where the next header (or the `.mpp` record) stands is left out with the span that depends on it, with or without a CRC-16, which covers neither the samples nor the main data (ISO/IEC 11172-3 2.4.3.1). A frame before a recognized tag or the end of the file stays. Up to two zero bytes before the next header still chain ([mpeg-audio.md](../formats/mpeg-audio.md)): padding between frames is real, so one or two zero bytes that an insertion pushes out of a frame are not seen |
| A header damaged to one channel, any layer | built | a run of one or two frames without a CRC-16 whose channel count differs from both sides is left out. Real mp3PRO encoders write such a frame near their end (`external-nero-rom-mp3pro-vbr-low.mp3`, `external-musicmatch10-mp3pro-48k-vbr-q50.mp3`), and that frame is left out with them |
| A flipped bit of the bitrate makes a frame hold the next one | built for constant bitrate; open in VBR files | where a frame longer than the one before holds a header of the stream at the old spacing, and that header's frame ends where another starts, it is cut there, as damaged. It works only where the frame before had the spacing, which in a VBR file it often has not (see what is left) |
| The first frames damaged | built | a stream that starts behind bytes that are no frame's, also behind zero bytes (more than two), is measured from after its start, as later streams and `.mpp` are |
| mp3HD's numbering | build | try the numbers in a small window and at the table's MP3 places, and take the one whose checks agree; if several do, measure only proven units, as today |
| WavPack 3 with a correction file | build | if `crc2` fails or the correction file ends early, decode again without it, measure that audio by its own `crc`, and report it |
| Cut Matroska file with Windows Media Audio | build | if the Segment's stated size runs past the end of the file and the cut lies in a Cluster, the codec parser is told that audio is missing at the end. A cut in the Cues or Tags has lost none |
| Two joined HE-AAC files of the same ADTS header, the second's first frame (its SBR header) lost | open | it reads as one stream that lost a change of header, so the first file's SBR header is taken for the second's frames: far off until its first own header |
| Damage in the last, partly filled audio packet of a Musepack SV8 stream | built in part | a frame from the last counted one up to the block's frame count must end within 7 bits of the packet's end (mpccut's last packet holds more frames than the header counts). Of 3,000 random damages, those unnoticed that change a level fall from 465 (up to 30 dB above the intact peak) to 205 (27 dB): damage after which some frame still ends there is not seen ([musepack.md](../formats/musepack.md#not-yet-covered)) |
| Matroska cut right after the Cues with more data stated behind | open | the Segment's stated size says more would follow, but not whether audio; the last frames are measured as at the end of the stream |

## MPEG audio, as built

- **Reasons:** what a failed checksum spoils is left out as "checksum failed", also main data read from a failed frame. What is in doubt without one is left out as "damaged data" (`damagedData`): main data from a frame that cannot be read or across lost sync, a frame whose end no header follows or whose channel mode is in doubt, and what depends on them, in mp3PRO, MP3+V, MP3 Surround and mp3HD too.

The sweep (12 places per kind of damage in every file of a case, damages that something reveals), left out of the measurements in seconds as median, 99 % and largest. "Before" is the code before this part, without the damages of the first units, which the sweep did not cover yet:

| Case | Off, before | Off | Left out before | Left out | After a lost unit |
| --- | ---: | ---: | --- | --- | --- |
| Layer I | 0 | 0 | 0.01 / 0.02 / 0.03 | 0.01 / 0.06 / 0.06 | 0.01 / 0.01 / 0.01 |
| Layer II | 0 | 0 | 0.02 / 0.02 / 0.02 | 0.02 / 0.06 / 0.12 | 0.02 / 0.02 / 0.02 |
| Layer III | 35 | 0 | 0.03 / 0.14 / 0.29 | 0.05 / 0.20 / 0.36 | 0.02 / 0.13 / 0.13 |
| Layer III in free format | 9 | 0 | 0.02 / 0.21 / 0.21 | 0.03 / 0.08 / 0.08 | 0.02 / 0.02 / 0.02 |
| MP3+V | 6 | 1 | 0.05 / 0.78 / 0.84 | 0.05 / 0.89 / 0.97 | 0.05 / 0.10 / 0.10 |
| mp3PRO | 3 | 0 | 0.31 / 2.14 / 2.25 | 0.31 / 1.91 / 2.69 | 0.34 / 1.85 / 1.87 |
| MP3 Surround | 0 | 0 | not measured again | 0.52 / 3.89 / 4.70 | 0.60 / 3.87 / 4.70 |
| mp3HD | 0 | 0 | not measured again | 0.08 / 0.25 / 0.34 | 0.07 / 0.17 / 0.20 |

- **What is left.** Each was traced to its cause:
  - MP3+V, 1: the phase of a generated sine that the stream does not code, which the damage shifts. It is outside the bound.
  - A first frame damaged to one channel makes the whole file's output one channel, and it is measured as such (44,932 of 45,312 samples differ in one Layer I fixture; Layers II and III, `.mpp`, mp3PRO and MP3 Surround alike). Nothing before that frame says how many channels there are, and the output's channel count, the stream's information and the decoder's state all come from it, so the frames after it would have to be read ahead. Open in the [plan](../plan.md).
  - A frame whose protection bit is damaged can select a Huffman table that does not exist and is measured (13,599 LSB in one of 2,869 cases). Leaving out every frame that selects one would also leave out frames of an undamaged file (`external-m3e-48k.mp3`). Open in the plan.
  - Free format: the first frames and the last but two of one fixture stay measured where bytes are lost in them (up to 30,288 LSB). Open in the plan.
  - A single frame damaged from joint stereo to stereo or dual channel stays measured (22,274 LSB): encoders switch between the two, so only `mpeg-audio.channel-mode-changed` shows it.
  - A flipped bitrate bit in a VBR file can make a frame hold the next one without being cut: up to 142,089 LSB some frames later (`external-lame3995-vbr.mp3`, `external-lame394b-clipdetect.mp3`, `external-lame390-alt-standard.mp3`, frame 55), and only findings that count frames show it. Open in the plan.
  - mp3PRO, a header whose tables cannot be built and then the previous one again: a lost frame before it leaves 958 LSB measured over 1,234 samples (`derived-nero-rom-mp3pro-cbr64-unbuildable-header-then-previous.mp3`). No encoder is known to write this. Open in the plan.
  - A Layer III VBR case in `external-helix-r11-vbr.mp3`, found by random faults, is not traced. Open in the plan.
  - Settings stated only now and then, changed in what was lost (documented exceptions, the lead, 2026-12-29):
    - mp3PRO: the header in force is doubted after a loss only until the next header, and only where that one differs. A change taken back before the next header, and a change that no later header states, are measured (31.9 LSB over the last 5 frames of a join of two encodes). Where the header that ends the doubt differs, the first 962 samples of its frame are left out too, since the filter banks still hold the frames before it; where the pseudo-stereo width is still settling in that frame, which leaves it out whole, the first 962 of the next one. While the header is doubted, the elements read with it settle no chirp factor.
    - Ogg: a joined stream that repeats the serial number and lost its header pages is a stream of its own, without a codec, only where its page numbers and granule positions both go back ([ogg.md](../formats/ogg.md#not-covered)). Where the granule position has passed the earlier stream's by its first whole page, it is measured with that stream's codebooks or channel count (of the cuts of the 2026-12-29 survey: Vorbis 87 of 1,012, before 453; Opus 22 of 840, before 68).
  - mp3PRO, `external-musicmatch10-mp3pro-44k-cbr32.mp3` with frame 36 lost: 4.8 LSB in the first frame after the span. A smaller chirp tolerance (a sixteenth) leaves it, so the cause is elsewhere; not traced. Open in the plan.
  - A first MP3 Surround frame that is lost leaves out up to 3.4 s of a 4 s fixture, the frames until the decoder knows the Surround configuration again: what a lost frame inside the file costs too.
- **Traced and fixed after the review:** the mp3PRO cases came from a header that was lost with its frame (its doubt, the chirp factor, and the width of the range an undamaged decode has); mp3HD's 8 LSB from its transform's window, which reaches a granule back.
- **A damaged mp3PRO element:** the frame that holds the start of an element that fails its CRC or cannot be read is left out whole, core included, as AAC does: as "checksum failed" where the CRC fails, else as "damaged data". An element of a frame whose main data are not available is left aside, since it is not where it was looked for (the quirk frame some encoders write near the end, [mp3pro.md](mp3pro.md)).
- **Zero bytes** of up to 2 between frames are the padding encoders write, so they do not show that a frame's end is wrong.
- **mp3PRO's fault sequences:** none of the 300 committed ones differs by more than the bound (6 before). Two rules did it: an element header that fails its CRC inside a gap's span starts the span again with each frame up to the next header, and after mono frames the second channel's span waits for one more two-channel frame. A failed core CRC-16 before such a header is followed two frames further, its second channel's count is one longer after mono frames, and the chirp factors stay unknown after a failed header. The mono frames' one more counts once in each span, whatever its length. Two runs of 20,000 sequences have no miss.

### WavPack 1 to 3, as built

These versions have no per-unit check, so a stream that shows damage cannot be trusted anywhere. One flipped bit is enough to make the data end early, with up to 44,912 LSB off (a lossy stream alone as much as a pair), and nothing tells that from a file that was cut.

- **Nothing is measured** where either shows, in lossless, lossy and hybrid streams alike:
    - the CRC of version 3 fails;
    - the data end before the stated samples: a code the bitstream no longer holds, or one read from the fill after it;
    - in versions 1 and 2, which state no CRC, a decoded sample lies outside the bit depth.
- **The report:** the record is "not measured", with the reason and the count of the decoded samples, all withheld: as "checksum failed" where the CRC fails, else as "damaged data". The rest of the stated samples are lost. The host does it on `IDecodeSession.LeaveOutMeasurements`, with no second decode. Verification, findings and the sink's audio stay.
- **No sample count:** a count of all ones (the header's in version 3, the data chunk's size in versions 1 and 2) says the length is unknown, and the data's end says nothing. Such a stream is measured as before, unless a decoded sample of a lossless one lies outside the bit depth: the CRC of version 3 is not compared there.
- **No CRC:** versions 1 and 2 state none. Their lossless words are not clamped, so a decoded sample outside the bit depth (`wavpack.sample-out-of-range`) reveals damage, and nothing of such a stream is measured either: no intact legacy fixture has one, 268 of 380 flipped bits give one. Damage that nothing reveals is measured.

### WavPack 3 with a correction file, as built

- **When:** the second CRC fails, or the correction bitstream ends before the samples do, while the first CRC, of the lossy audio, holds. The first pass computes that CRC too (a sample before its correction is added). Where it fails as well, or the data end early, nothing is measured, as above.
- **The second decode:** the parser starts a second session and feeds it the stream again without the correction file (`DecodeSetup.ReplacesMeasurementsOf`). Its figures take the place of the first session's. An intact pair, and an analysis that does not measure, decode once.
    - It has no verification, no tallies, no findings of its own (an error's stays) and writes nothing to the front end's sink, which keeps the corrected audio.
    - A session is replaced once at most.
    - Where it is stopped, fails or is left unfinished, the stream has no figures and the record says why. The figures of the corrected audio never come back.
- **The report:** `wavpack.legacy-correction-not-measured` (info); the "Measured" line reads "(lossy stream)".
- **Work:** the second decode earns its allowance from the bytes it is fed, as any session does. Its measurements have a budget of their own, of the size of the analysis's, which all replacing sessions share, so measuring costs at most twice.
- **Cost:** a failing pair is decoded twice. One measurer is held at a time.

## Parts and order

Each part takes its cases' `Known` out of the test. All but the last are independent.

1. **Opus and Speex:** the trial decodes, with a shared helper of the decoders. Built.
2. **MPEG audio:** the bit reservoir, free format, the failed CRC-16, Layer I, MP3+V's next frame, mp3PRO's sequences. One part, since they share the frame loop. Built.
3. **E-AC-3 and DTS:** pre-noise, enhanced coupling, dropped units. Built.
4. **AAC:** PVC and the chirp bands. Built; PVC shortens spans, the chirp bands lengthen some. The failed header and the MPEG Surround parameters are not built (above).
5. **WMA Professional, GSM 6.10 and the cut Matroska file.** Built.
    - Left out after one damaged frame in WMA. Medians at 200 places for each fixture, lost and failed frame: WMA Standard 46 ms and 46 ms; WMA Professional 43 ms and 43 ms, and in its 32 kbit/s mode 0.66 s after a failed one. At most: WMA Standard 151 ms (its first packet lost) and 64 ms; WMA Professional 0.12 s and 0.09 s, but in its 32 kbit/s mode 1.11 s and 1.17 s.
6. **mp3HD's numbering.** Designed in [mp3hd.md](mp3hd.md#11-numbering-after-lost-or-repeated-mp3-frames). Built.
7. **WavPack 3.** Built.
8. **WMA Voice and Extended HE-AAC's ACELP,** after part 1, with its helper. Built.

At the end [damaged-units.md](damaged-units.md) and the table in [lossy-decoders.md](lossy-decoders.md#withheld-output) get the figure of each format.

## To decide

1. **Opus and Speex leave out more:** in the sweep a median of 0.60 s and 1.02 s after a loss (0.08 s and 0.40 s before). In steady voiced signal it can be the rest of the file, and more in [the long files](#recursive-decoders-trial-decoders-that-must-agree). **Decided by the user on 2026-12-26: accept it.**
2. **The rule is tested, not proven, for these decoders.** In the sweep none of the 9,089 cuts that were measured again was off, but reviews found cuts off that no sweep had, and each was closed as it was found. The strict alternative measures nothing more after a loss until the decoder is reset by an empty frame or a mode change. **Decided by the user on 2026-12-26: build the tested rule; on 2026-12-27: two further disturbances, for Speex and then for Opus** ([the figures](#recursive-decoders-trial-decoders-that-must-agree)).
3. **GSM 6.10:** nothing measured after a lost frame. Decided (the lead, 2026-12-26) and built.
4. **Layer III frames that read from a failed frame's bytes** are measured on purpose today, since the CRC-16 covers only the side information ([damaged-units.md](damaged-units.md)). Recommended: leave them out. Built.
