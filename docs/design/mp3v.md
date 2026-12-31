# MP3+V (PlusV): parser and decoder

**Status:** design, written on 2026-12-24 by a Claude agent (Opus) for the 0.6 item "MP3+V (PlusV)" of [plan.md](../plan.md). Both steps are built: the parser, then the decoder ([as built](#as-built-the-decoder)). The [decisions](#decisions) at the end are made.

PlusV is VLSI Solution's parametric coding of the upper half of the spectrum, from 2001: up to four sines and seven noise bands, in small blocks. MP3+V carries these blocks in the unused bytes between a Layer III frame's main data and the next frame's. A plain MP3 decoder plays the core alone.

## Sources

- **The specification:** PlusV Specification, revision 1.1 (2001-12-17, "Public Document"), VLSI Solution. Section numbers in this document are its sections. Revision 1.0 (2001-10-12) lacks the full-rate mode and the file name suffix; its bit stream is the same.
- **The reference programs, as black boxes:** PlusV 1.10 for Windows, built the same day as revision 1.1 (`plusv110-win32bin.zip` from Rarewares, SHA-256 `61beb2e65d4a594320ee0fc7d6920d9426bfb2d02d6349c9f7586b2480e09b83`), run under Wine. On Windows Server 2025 it gives the same bytes (4 half-rate and 4 full-rate encodes, 13 half-rate decodes, and 15 full-rate ones up to where some of them crashed), so the noise is the same sequence there too:
  - `plusv.exe` encodes a WAV file to a low band WAV file and a bare run of blocks, and decodes the two back. It takes any low band and any blocks, so crafted blocks over a silent core show every rule of the decoder.
  - `lamepv.exe` runs `plusv.exe` and the `lame.exe` beside it (LAME 3.90) and writes the MP3+V file.
  - `deinterleave.exe` takes the blocks out of an MP3+V file.
- **Not read:** the programs' source (GPL), and any code derived from it. "The program" below means what these programs do, seen from outside; "the specification" means the text.
- **Experiments:** a Python reader, block writer and decoder, written from the specification. They are kept privately; nothing of them is needed to build the design.

## Terms

- **Core:** the Layer III stream. **Output rate (fs):** the rate of the full signal.
- **Half-rate:** the core runs at half the output rate (MPEG-2, 16, 22.05 or 24 kHz). **Full-rate:** the core runs at the output rate (MPEG-1).
- **Fat block:** the specification's Fat Data Block, with a sync word, a header and absolute values. **Lean block:** its Lean Data Block, with differences to the block before.
- **PlusV frame:** the two or three blocks that belong to one MP3 frame. A **mixed frame** starts with a fat block; a **lean frame** has lean blocks only.
- **Segment:** the bytes from the end of a frame's main data to the start of the next frame's ([rule R1](../formats/mpeg-audio.md#r1-segments)).

## The bit stream

### Fat block (4.1.1)

| Bits | Field | Meaning |
| --- | --- | --- |
| 32 | fHeader | `D6 53 D6 FD` |
| 2 | fVersion | 0 |
| 6 | fBlockLen | bytes of the block, sync word included; for more than 2 channels multiplied by channels / 2 |
| 3 | fBands | noise bands in use, counted from the lowest (0 to 7) |
| 2 | fQuant | step of the levels: 0 = 4 dB, 1 = 2 dB, 2 = 1 dB, 3 reserved |
| 3 | fChannels | channels, the same as the core's |
| 2 | fPrivate | bit 0: 0 = two blocks of 576 output samples per MP3 frame, 1 = three of 384; bit 1: always 0 (7.2) |
| 1 | fTrans | transition block |
| 2 | fTrPos | only where fTrans is 1: the quarter of the block that holds the change |
| 4 | fSines | active sines, sine 3 first |
| 7 each | fSineFreq | one per active sine, sine 3 first, common to all channels: (128 + f) / 512 × fs |
| 6 + fQuant each | fSineEnergy | per channel: one per active sine, sine 3 first |
| 6 + fQuant each | fNoiseEnergy | per channel, after its sines: one per band in use, lowest first |

### Lean block (4.1.2)

| Bits | Field | Meaning |
| --- | --- | --- |
| 2 | lCounter | 0 in a fat block's place, then 1, 2, 0, 1, 2, ...; 3 is forbidden |
| 6 | lBlockLen | bytes of the block, at least 3 |
| 1, 2, 4 | lTrans, lTrPos, lSines | as in a fat block |
| 4 to 11 each | lSineFreq | table 3, added modulo 128 |
| 2 to 11 each | lSineEnergy, lNoiseEnergy | the table fQuant names, added modulo 48, 96 or 192 |

- Bands, step, channels and block length in samples stay those of the last fat block.
- A block is padded with zero bits to its length. Encoder-written blocks are as short as their fields allow (every block of the encodes made for this design), but a longer, zero-padded one is legal (4.1.1), so that an encoder can hold a constant bit rate.

### Bit-code tables (4.3)

- A prefix of zeros ended by a 1 picks the row, then a fixed number of bits gives a two's complement value inside it: small non-negative values first, then the negative ones. The last row has the zeros alone.
- Table 1 (4 dB) covers −24 to 23, table 2 (2 dB) −48 to 47, table 3 (1 dB) −96 to 95.
- **Misprint:** the specification's table 2 lists the row 001 with codes 100 to 111 as −5, −6, −7, −8. Every other row of the three tables runs the other way, and the program reads −8, −7, −6, −5. All 336 values of the three tables were checked one by one with crafted blocks; these four are the only ones where text and program differ. The parser follows the program.

### Levels

- A level v with the step R (4, 2 or 1) is a sine of the amplitude 2^((v × R − 188) / 12) / 4 of full scale. The specification's wording mixes energy and amplitude decibels (1.2, 4.1.1); the program gives 8,192 of 32,768 at v × R = 188, half of it at 176, and each value in between within 1 LSB.
- A noise band has the energy of a sine of its level. 0 is mute for noise (4.1.1).
- **Above 188:** the format allows up to 191. The program follows the formula for sines and holds noise at 188. Encoders stay at or below 188 (the largest value `plusv.exe` wrote for full-scale sines and noise is 47 with the step 4). Encspect follows the specification for both.

### Which mode a stream uses

- **Nothing in the stream says half-rate or full-rate** (2.2, 2.3 and 7.1 are silent). The core says it: two blocks of 576 or three of 384 are 1,152 output samples, which is one MPEG-1 frame at its own rate or one MPEG-2 frame at twice its rate. The program decides alike: cores below 32 kHz are upsampled, others are not.
- In a full-rate stream the encoder sets the bands it leaves to the core to 0 (2.3).
- **The step of the levels, the bands and the block length** may change at every fat block (5.2). Version and channels may not.
- `lamepv.exe` writes half-rate only, always with the step 4 dB, and 384-sample blocks at 32 kHz, 576 at 44.1 and 48 kHz. `plusv.exe -b n` writes full-rate blocks from band n up, for which the package has no interleaver.
- **MPEG-2.5 cores** are not covered by the specification (7.1 names the MPEG-1 and MPEG-2 rates) and are left out.

### Where a PlusV frame lies (7.4.2)

- At the first whole byte after the frame's main data, in the bit reservoir's order. This held in every frame of every encode, and `deinterleave.exe` returns the same bytes as the Python reader.
- The frame's block count is known from its fat block, so the reader stops after two or three blocks. `lamepv.exe` fills what is left of a segment with bytes `55`, which would otherwise read as a lean block with a valid counter.
- **The first PlusV frame of a file is a mixed one,** and a fat block comes at least every 66 blocks (7.4.1, 7.5): every 33 MP3 frames, or 22 with 384-sample blocks. The encoder writes exactly that.
- **Only the first block of a frame may be fat** (7.5). The program accepts one anywhere.
- **The last frame** of an encode can hold fewer blocks than it should.
- **Frames without data:** at 96 kbit/s and more, `lamepv.exe` leaves the whole PlusV frame out where the core fills the largest MPEG-2 frame (160 kbit/s). The lean blocks after it cannot be used until the next fat block. In one ten-second encode of music at 96 kbit/s that made 44 of 383 frames unusable, at 128 kbit/s 66; most of them have data and only wait for a fat block.

### What the specification leaves open

| Question | Answer from the program |
| --- | --- |
| Table 2, row 001 | two's complement order, as above |
| A sine that a lean block switches off and a later one on again (5.3.2 says its amplitude is zeroed) | its level is 0 too, so the next difference counts from 0; its frequency stays |
| A frequency change that wraps (4.1.2) | the frequency ramps through the values between the two wrapped ones, not across the edge |
| The phase of a sine (nothing said) | [Sines](#sines) |
| Noise of the two channels (nothing said) | the same noise in both, each with its own level |
| fChannels different from the core's (4.1.1 forbids it) | the program plays no PlusV. `lamepv.exe -m m` writes such files from stereo input: a mono core with two PlusV channels |
| fVersion not 0 | read as version 0 |
| fPrivate bit 1 set | not decoded |
| fQuant 3 | the program crashes |
| Data that end or break (4.1) | the levels ramp to 0 within one block and stay there until a fat block |

- After a frame without data `deinterleave.exe` writes nothing more at all. The specification has the decoder start again at the next fat block (4.1); Encspect does that.

## Detection

### The rule

- **Candidates:** every MPEG-1 and MPEG-2 Layer III stream. The mode follows from the core's rate, as above.
- **Evidence:** within the stream's first 101 frames that have side information,
  - a segment starts with the sync word and reads whole as a mixed frame, and
  - the next frame's segment reads whole as a PlusV frame that continues it, or the stream ends there.
- **"Reads whole"** means, for each of the two or three blocks:
  - version 0, step 0 to 2, 1 or 2 channels, fPrivate bit 1 clear, levels within the step's modulus (fat levels have room for larger values);
  - the expected counter in a lean block, a fat block only in the first place;
  - a length that is at least 3, holds the fields and lies in the segment, with zero bits from the last field to the end.
- **101 frames** are three of the longest distances of two fat blocks (33 frames) and the frame that confirms one. One interval would not do: `lamepv.exe` leaves frames out where the core is full, and where the only mixed frame of a window or the frame after it is left out there is no evidence. A stream is still missed where three fat blocks in a row, or the frames after them, are left out. A stream without the evidence there is plain MP3.
- The sync word test costs four bytes a frame, and reading on stops at the last of these frames. The decoder's waiting feed has to hold as many frames before it starts decoding, about 100 (for an MPEG-1 Layer III stream that is plain MP3, the whole of them).
- The parser takes the decision in every analysis; the decoding feed holds the frames until it stands, as it does for mp3PRO (`DecodeFeed.DecodeCandidates`), now for MPEG-1 streams too. Step 2 measures what that costs an ordinary MP3.
- Channels that differ from the core's do not stop the detection, only the decoding ([below](#what-is-decoded)).

### False positives

- **By chance:** the sync word's 32 bits, at one fixed place per frame, and about 15 more bits of fixed or bounded header fields make one random segment in more than 2^45 a mixed frame, before the second frame is asked for.
- **Measured:** 307,104 Layer III frames of 780 files (the MPEG audio and tag fixtures, and the private sample files) have 106,153 segments with 21.3 million bytes in them. None starts with the sync word, and the sync word occurs nowhere else in the files either. 92 segments start with its first byte.

### Against the other extensions

- **mp3PRO:** its elements start with the bits 11 in every frame. A lean block never does, since the counter 3 is forbidden, so the signature test ([R2 and R4](../formats/mpeg-audio.md#r2-signature)) fails on any MP3+V stream with a lean frame. A stream of mixed frames only fails it too: the test wants the bit `08` of the second byte, which is clear in `53`. The evidence test for decoding (eight elements with a valid CRC) cannot pass on PlusV data but by chance.
- **MP3 Surround:** the same signature argument holds for full-rate streams.
- **Order:** the scans of both extensions run on the same segments; which of MP3+V and another extension names a stream is the rule of [mp3-combinations.md](mp3-combinations.md).
- **Ancillary data that are neither** (BladeEnc's, LAME's filler) start with no sync word.
- The segment of a PlusV frame is no junk and raises no finding today: a build of 2026-12-21 reports the test encodes as plain MP3 with ancillary data.

## Parser

### What is reused

- **The place of the data:** the ancillary scan (`MpegAudioParser.Ancillary.cs`) gives each frame's segment, maps it to file ranges (`RangesOf`) and copies it into the `ByteStore`. mp3PRO reads on into the next frame's main data where its element is longer; PlusV data end with the segment.
- **The pattern of `Mp3ProScan`:** one record per frame with position, length and decision, nodes rebuilt from the stored bytes on demand, a plan for the decoder in `DecodeSetup.Shared`.
- **The report's rules for a doubled rate:** a half-rate stream states the output rate and 1,152 samples per frame, with "Core Sample Rate" as a statistic, as mp3PRO does. A full-rate stream keeps the core's figures.

### What is new

- `PlusV/PlusVSyntax.cs`: the two blocks and the three tables. `PlusV/PlusVScan.cs`: detection, state, decisions, tally. `MpegAudioParser.PlusV.cs` and `ExplainPlusV.cs`: nodes, statistics, series and descriptions.

### Decisions per frame

| Case | Decision | What a decoder does |
| --- | --- | --- |
| All blocks read whole | decoded | core and high band |
| A frame with fewer blocks than its count, the last one or before a fat block | decoded | the blocks it has, then the high band fades within one block |
| The same before lean blocks | off (data invalid, a block fewer than the frame has) | the core alone |
| The data declare another channel count than the core's | off (channels differ), in every frame of the stream | the core alone |
| The segment is empty or holds no block | off (no data) | the core alone, until the next mixed frame |
| A block does not read whole | off (data invalid) | the same; no block of the frame is used |
| A lean frame after either, before the first mixed frame, or after lost or damaged MP3 frames | off (waiting for a fat block) | the same |

- **Any gap in the MP3 stream** (a frame cut short or skipped, a resync, main data that are not available) makes the scan wait for a fat block. The frame that is cut or skipped has a record of its own (a cut one has no decision in the statistics, as it is left out of them); after a resync the last frame before it ends its segment with its own bytes. The core's channel count is the frame's own, since a stream may change its channel mode. The counter alone does not show it: with 384-sample blocks each frame has three, so a whole lost frame leaves the counter right, and with 576-sample blocks three lost frames do.
- **There is no checksum.** Of 20,000 single-bit errors set at random in an encode's PlusV data, the checks above notice 65%. The others change a level or a frequency until the next fat block, at most 33 frames later, and nobody can tell. The format page says so.

### Nodes

The region gains a list "PlusV Frames", built like mp3PRO's "SBR Elements" and for the same reason (the bytes may lie before the frame that owns them). Each "PlusV Frame" has its decision and its blocks:

- **"Fat Data Block":** Sync Word, Version, Block Length (bytes), Noise Bands, Level Step (dB), Channels, Block Duration (samples), Private Bits, IsTransition, Transition Quarter, Active Sines.
- **"Lean Data Block":** Block Counter, Block Length, IsTransition, Transition Quarter, Active Sines.
- **In both:** per active sine "Sine Frequency" (Hz at the output rate) and per channel "Sine Levels" and "Noise Levels" (dB below full scale). A lean block shows the values after adding, and each description says that the stream holds the difference.
- "Padding" where the block is longer than its fields.

### Figures

- **Enhancement node:** "MP3+V (PlusV)", with the mode (half-rate or full-rate), the ancillary bytes and their data rate, as for mp3PRO.
- **Statistics,** under "PlusV":
  - "PlusV Frames", "Fat Data Blocks", "Lean Data Blocks", the longest distance between fat blocks;
  - "PlusV Data Rate" (bit/s, and its share), "PlusV Data Size" (smallest, most common, largest);
  - "Core Sample Rate", "PlusV Range" (Hz: lower edge of the lowest band that is not mute in a full-rate stream, fs/4 in a half-rate one, to the upper edge of the last band used), "PlusV Block Durations", "Level Step", "PlusV Fat Blocks";
  - "PlusV Sines" (blocks with 0 to 4), "PlusV Transitions", "PlusV Decisions" with the reasons. There is no statistic of the delay.

### Series and graphs

Same units and axes as mp3PRO's rows wherever the concept is the same; "SBR" becomes "PlusV" in the name, since the data are not SBR.

| Series | Kind and unit | mp3PRO's counterpart |
| --- | --- | --- |
| "PlusV" | flag per frame: data present | "SBR" |
| "PlusV Decisions" | category per frame: Decoded, Off | "SBR Decisions" |
| "PlusV Data Size" | bytes per frame | "SBR Data Size" |
| "PlusV Crossover", "PlusV Upper Edge" | Hz per frame | "SBR Crossover", "SBR Upper Edge" |
| "PlusV Block Durations" | category per frame: 576 or 384 samples | "SBR Envelopes" (time division of a frame) |
| "PlusV Fat Blocks" | flag per frame | "SBR Delta Coding" (absolute against difference values) |
| "PlusV Sines" | number per block | none |
| "PlusV Transitions" | flag per block | none (its grid's frame classes are the nearest) |
| "PlusV Noise Level" | dB below full scale per block and channel, all bands summed | none; SBR envelope levels are not graphed |

- **The crossover** of a half-rate stream is fs/4. In a full-rate stream it is the lower edge of the lowest band whose level is not 0 in the frame.
- **Not possible:** coupling, inverse filtering, patches, pseudo-stereo and slot-coded blocks, which PlusV does not have.
- The survey of [coding-graphs.md](coding-graphs.md#the-survey) gains these rows in step 1.

### Findings

| Finding | Severity | Meaning |
| --- | --- | --- |
| `mpeg-audio.mp3v` | info | the stream carries PlusV data; decoders without it play the core alone |
| `mpeg-audio.mp3v-data-invalid` | warning | a block breaks a rule of "reads whole"; the message names the field |
| `mpeg-audio.mp3v-data-missing` | warning | frames without PlusV data between frames with it, and how many frames wait for a fat block because of them |
| `mpeg-audio.mp3v-before-fat-block` | info | the stream starts with lean frames (a cut file) |
| `mpeg-audio.mp3v-fat-block-late` | info | more than 66 blocks from one fat block to the next (7.5) |
| `mpeg-audio.mp3v-channels-mismatch` | warning | fChannels differs from the channels of the frame's core; the stream is decoded as the core alone |

- Each is one finding with a count and the first frames, on the first frame's "PlusV Frame" node or, where it has none, its frame node.
- One background article, `mp3v`, and a line in `sbr` and `mp3pro` that points to it.

### Limits

- A block has at most 63 bytes, so a frame's data have at most 189. Nothing a file states makes the scan allocate or loop beyond that.

## Decoder

`PlusVDecoder`, codec ID `mp3v`, namespace `Encspect.Formats.MpegAudio.Decoding`, beside `Mp3ProDecoder`. A stream the parser does not decide to be MP3+V stays with `mpeg-audio`.

### What is decoded

| Stream | Output |
| --- | --- |
| Half-rate | twice the core's rate, 1,152 samples per frame and channel |
| Full-rate | the core's rate, 1,152 samples per frame and channel |
| fChannels differs from the core's | the core alone, by the MPEG decoder at the core's rate, as the program plays no PlusV either |

### The signal path

What follows was found with crafted blocks over a silent core. A model built from it matches the program ([How close the model comes](#how-close-the-model-comes)).

1. **Core:** `FrameDecoder.DecodeCore`, the stage mp3PRO uses, unchanged; floats at full scale 1.0.
2. **High band:** sines and noise are made at half the output rate, mirrored: a frequency fs/4 + x is made at fs/4 − x.
3. **Half-rate output:** both go through a 1:2 upsampler of 127 taps and are added: the core through the half-band low-pass filter, the high band through the same filter with every second tap's sign turned, which is the high-pass one.
4. **Full-rate output:** the core is only delayed, the high band is upsampled as above and added.

- **The filter:** a windowed sinc with cutoff fs/4 and a Kaiser window (β 9.95, half width 65). It has 6.02 dB of attenuation at fs/4, over 100 dB from 0.28 fs on, and under 0.001 dB of ripple below 0.2 fs. The specification asks for 5.5 dB, 80 dB at 0.3 fs and 0.1 dB (6.1). Its taps are within 1.5 of 32,768 of the program's impulse response.
- mp3PRO's QMF banks are not used: PlusV defines no filter bank, and theirs would add 962 samples of delay.

### Blocks

- A block has N = 288 or 192 samples at half the output rate. A value goes from the old one to the new one in a straight line: old + (new − old) × i / N at sample i (5.1). Amplitudes are ramped, not levels in dB, as the specification recommends.
- In a transition block the line takes the N / 4 samples of the quarter fTrPos; before it the old value holds, after it the new one.
- A sine that is off has the amplitude 0. One that was off in the block before takes its new frequency at once (5.1); otherwise the frequency is ramped too.
- A fat block discards the old values as the base of differences (5.3.1), but the ramp still starts from them, sines included.

### Sines

- The specification asks for 1% of power and 0.5% of frequency (6.2) and says nothing about phase. Encspect follows the program, so that the two can be compared sample by sample:
  - the phase counts 65,536 steps per turn and advances by (128 − f) × 256 per sample; while f is ramped, the step is computed with 16 more bits, its increment rounded toward zero, and cut to whole steps;
  - each sample is the amplitude times the sine of the phase after the step;
  - the phase starts at 0 and runs on while the sine is off;
  - an active sine whose new frequency is f = 0 (exactly fs/4, where a sampled sine can vanish) starts its block at a quarter turn.
- A table of the 65,536 phases (a quarter stored) from `DetMath` gives the values.

### Noise

- **What the program does:** one white, evenly distributed sequence, the same in every run, runs from the start of the stream whether or not a band is on. Seven filters cut the bands from it, the level is applied after the filter, and both channels get the same noise. Over 360,000 samples each band's power is within 0.05 dB of its level (0.14 dB in band 0), about 95% of it inside the band's edges.
- **Its generator is unknown.** Fifteen parameter sets of common linear congruential generators were tried on its output and none fits. It does not matter: the specification fixes only the power of each band (6.3, 2%).
- **Encspect's noise:**
  - the sequence is an integer hash of the sample's number in the stream, so it has no state: what follows a gap or a skipped frame is the same noise as before;
  - seven filters of 127 taps, windowed as the upsampler's, each scaled so that its band alone has the power of its level after the upsampler (band 0 lies at the upsampler's cutoff, which the scale makes up);
  - the filters' transitions are nearly as wide as a band, so neighboring bands overlap and, sharing one sequence, add up to more than their sum: six equal bands to 1.13 of it here and 1.20 in the program. So the levels hold for each band alone, and the total of the high band is higher than their sum (0.35 to 0.58 dB on the programs' files), here as in the program;
  - the same noise in both channels, as the program has it.

### Delay

- The upsampler's 63 output samples, for the core and the high band alike. Nothing is trimmed, and the report states no delay. (The program has 67, and 68 for the core of a full-rate stream; 6.4 allows 256 in all and 16 between the bands.)
- PlusV frame k starts with the first sample of MP3 frame k's untrimmed output (7.4.3). Checked with a burst of 3 and 15 kHz: both bands of `lamepv.exe`'s encode start at the same output sample, within 32.

### How close the model comes

Python model against `plusv.exe`, the same low band and blocks given to both, 10 seconds of music each:

| Source | Largest difference (LSB of 16 bits) | RMS |
| --- | --- | --- |
| 44.1 kHz stereo | 3.6 | 0.37 |
| 44.1 kHz mono | 4.6 | 0.43 |
| 48 kHz stereo | 4.5 | 0.38 |
| 32 kHz stereo (384-sample blocks) | 2.5 | 0.38 |

- The model has the program's own noise there, recorded once per band at a constant level, and the taps of its impulse response.
- With the closed-form filter above instead, the largest difference is 7.5 to 10.1 and the RMS 0.49 to 0.51.
- With Encspect's noise, the samples differ, but each band's power over the ten seconds is within 0.4 dB of the program's (mostly within 0.1). In windows of 1,024 samples it scatters by 1.6 to 2.5 dB, as two independent noises do.
- **Full-rate:** the program's own output is broken there. It damages the core in every run of 2,048 samples, with the high band silent too, and is not an effect of Wine: on Windows Server 2025 (a GitHub runner, 2026-12-24) the program writes the same samples, damage included, and in 8 of 15 full-rate decodes it also crashed shortly before the end. Its high band over a silent core is right and matches the model within 1.5 LSB.

### What "correct" means

- **The core's part:** as for plain MP3, within a few LSB, over the whole file.
- **Sines:** within a few LSB of the program as long as the scan has read the stream from its start. After a gap the level and the frequency are right, but the phase is not, since it depends on every block before.
- **Noise:** no sample can be compared with another decoder's. What holds is the power of each band taken alone, within 2% of its level over a long enough stretch (the bands together have more than their sum, since neighbors overlap), the ramp of each block, and the balance of the channels.
- So the project's rule reads for this format: **in a measured sample the core is right within a few LSB, and the high band has the right level, frequency and timing.** The measurements (spectrum, cutoff, levels, loudness) depend on no more than that. A peak or a sample value does, slightly: another decoder's noise peaks elsewhere. The format page says so.

### What is withheld

| Case | Written | Measured |
| --- | --- | --- |
| Frames that wait for a fat block, or whose data are missing or invalid | the core upsampled, the high band faded to 0 within one block, as the specification asks (4.1, 4.1.2) | left out |
| The mixed frame that ends the wait | yes; its first block rises from 0 instead of from the values the stream had | left out |
| The frame after it, where the wait began with lost or invalid data | yes; its blocks start from levels the lost data set | left out |
| Lost MP3 frames, or main data not available | no | no |
| The frames after such a gap | not the first two of a half-rate stream (the core's 1,056 samples at twice the rate and the filter's 126 are 2,238 of 2,304), not the first of a full-rate one | from the third or second on by the first two rows |
| A core frame whose CRC-16 fails | yes | the frame and the two after it are left out (one after it in a full-rate stream) |
| A last frame with fewer blocks | yes | yes |

- The left-out frames get a reason of their own, `NoFatBlock`, "no fat block", beside mp3PRO's and AAC's "no SBR header", whose rule they follow.
- The core's CRC-16 does not cover PlusV data, so its failure changes nothing for them where they read whole.
- After the span the output equals the undamaged file's decode but for the sines' phases, where the missing frames are still counted; otherwise the noise is another stretch of the same sequence. Tests leave the sines and the noise out of both decodes, as mp3PRO's leave out the noise floor (`ForComparison`), and compare each block's levels and frequencies besides.

- **The bound** ([plan.md](../plan.md), "One bound for measured audio after damage"): a measured sample is within 4 LSB of 16 bits of the undamaged decode. `PlusVDamageTests` compares after damage to one frame at a time, from the second frame to the last but one: a lost frame, a cut one, broken PlusV data or a failed CRC-16, each on some of seven of the programs' files and a hand-built stream that changes its channel mode (the test lists which). Outside the bound, as generators the damage shifts: the noise, and the sines' phases, which count from the start of the stream; their levels and frequencies are inside it.
- **Two-channel spans:** the spans after a gap or a failed core CRC-16 are counted again over two-channel frames, as the MPEG decoder counts them, so a mono stretch does not use them up.

### Determinism, work and memory

- The high band is computed in doubles, the phases in integers. `DetMath` gives the sines, the sinc and the level's power of two; the window's Bessel function is a power series of plain operations. Sums run in tap order. The rules for lossy decoders apply unchanged.
- **Work units,** as `DecoderWorkTests` left them: 41 per core sample and channel (mp3PRO's core), 48 per output sample and channel for the upsampler, 20 per output sample and noise band (once for both channels; all seven whenever noise is on, since the filters cut all seven), 4 per output sample, channel and active sine, 22 per output sample and channel for the write. The first weights of the upsampler and the noise were half these.
- **Per input byte:** a stereo frame of 576 core samples with seven bands and four sines costs 41 × 1,152 + 86 × 2,304 + 20 × 7 × 1,152 = 406,656 units; over the smallest such frame (24 bytes, 8 kbit/s, 24 kHz core) that is 16,944 per byte, and `WorkPerInputByte` is 20,480.
- Memory is constant: the filters' histories and one frame.

## Fixtures

All from signals the project makes itself, in `tests/fixtures/mpeg-audio/mp3v/`. The programs' output is committed, the programs are not: `scripts/fixtures/plusv_tool.py` fetches the zip by its pinned SHA-256 and runs it in the shared Wine prefix, as `xing_tool.py` does. It gives `plusv.exe` a third file name for the blocks, since its standard input and output are in text mode and damage binary data.

### Written by the encoder

| Fixture | What it covers |
| --- | --- |
| 44.1 kHz stereo, 64 kbit/s | the usual case, fat and lean blocks, six bands |
| 44.1 kHz mono | one channel |
| 48 kHz stereo | five bands |
| 32 kHz stereo | 384-sample blocks, three per frame, seven bands |
| Noise bursts, 44.1 kHz stereo | transition blocks (14 of 230 in a trial) |
| Sines at 12, 14, 16 and 18 kHz | four active sines with weak noise beside them; in a trial with equal channels the encoder left the 14 kHz sine out of the second one, and the program plays it that way |
| 44.1 kHz stereo, 128 kbit/s | frames without PlusV data |
| Stereo input, `-m m` | a mono core with two PlusV channels |

### Hand-built

`plusv_blocks.py` writes blocks from values, and puts them into a Layer III stream that keeps no reservoir (`main_data_begin` 0), so that any segment can be given.

- **Full-rate,** which the package cannot write into an MP3: blocks of `plusv.exe -b 3` over a LAME encode at 44.1 kHz.
- **Sines alone,** every noise level 0, for the sample-exact comparison.
- **Fields the encoder leaves alone:** steps of 2 and 1 dB, all code words of the three tables, levels above 188, a longer block with padding, a change of step, bands and block length at a fat block.
- **Rules of the ramps:** each transition quarter, a wrapped frequency, a sine at fs/4, a sine switched off and on again, a fat block after loud lean ones.
- **Broken data:** version 1, step 3, private bit 1, counter 3 and a wrong counter, lengths of 0 to 2 and past the segment, a length too short for its fields, padding that is not zero, a fat block in second place.
- **Broken streams:** a PlusV frame removed, an MP3 frame removed in each block length, bytes removed from the middle of one frame to the start of another (384-sample blocks), a frame with a block too few, a start among lean frames, a cut end, a core CRC that fails.
- **Look-alikes:** the sync word alone in a segment, one mixed frame followed by plain filler, both reported as plain MP3.

## Verification

- **Reader:** all 336 code words against the tables, a block writer and reader round trip in the tests, and every fixture's frames, blocks, data bytes and decisions against what its generator wrote (the manifests' `plusv` values; for the programs' files the generator reads them with its own walk of the reservoir). `deinterleave.exe`, which stops at the first frame without data, gives the same bytes up to there (checked once, 2026-12-24; it adds 21 bytes of filler at the end of the 32 kHz file).
- **Goldens:** reports for every fixture and decode goldens for every decoded one, whose `pcmSha256` holds the decoder's output to the same bytes on every platform.
- **Other tests:** `DescriptionTests`, the findings' coverage, a mutation test of the block reader like `Mp3ProMutationTests`, `DecoderWorkTests` cases for stereo at seven bands and for full-rate, a `MemoryTests` case.
- **Detection:** no plain MP3 fixture's report changes, and none of the mp3PRO and MP3 Surround fixtures is named MP3+V, nor the reverse.
- **Rules of the specification, as tests:** the upsampler's attenuation and ripple (6.1), a sine's power and frequency (6.2), a band's power (6.3), the delay (6.4), the ramps (5.1).

### Cross-check with the program

`scripts/fixtures/check_plusv.py`, run by hand since it needs Wine. For each half-rate fixture it gives `plusv.exe` the blocks and Encspect's own core rounded to 16 bits, so that the two differ in the high band and the upsampling only, and shifts by the 4 samples between the delays.

| Comparison | Bar |
| --- | --- |
| Silent high band, sines alone | at most 12 LSB, RMS at most 2 |
| Everything, with the program's noise | the same bar |
| Everything, with Encspect's noise | each band's power within 0.5 dB over a file of ten seconds |
| Full-rate | the high band alone, over a silent core |

- For the second row the decoder has an internal noise source that a test can replace. The script records the program's noise per band with crafted blocks; it is not committed.
- **Residuals known in advance:** noise levels above 188, which the program holds; the start of a file, where the core's rounding differs; the filter's taps (up to 10 LSB on loud music).
- The core has no second reference here: it is the MPEG decoder's, with its own cross-checks.

## Pull requests

| Step | Content | Size (estimate) |
| --- | --- | --- |
| 1. Parser | syntax, scan and detection, nodes, statistics, series, findings, the article, [mpeg-audio.md](../formats/mpeg-audio.md), the survey rows, the fixtures with their generators | 1,500 lines of code, 900 of tests, 900 of scripts, about 30 fixtures |
| 2. Decoder | synthesis, upsampler, registration and feed for both modes, withholding with its reason and the row of [damaged-units.md](damaged-units.md), goldens, work and determinism tests, the cross-check | 1,000 lines of code, 900 of tests, 400 of scripts |

- For scale: mp3PRO's parser is about 3,100 lines and its decoder 1,650. PlusV has no entropy-coded grid, no header state and no filter bank.
- Damaged units are part of step 2, since the rules are few and mostly the core's.

## Reused and new

| Reused | New |
| --- | --- |
| the walk of the reservoir, segments and file ranges | the block reader, its tables and the counter's state |
| the scan's pattern, the plan for the decoder, the feed that waits for the decision | the evidence rule, and MPEG-1 streams in the waiting feed |
| the MPEG decoder's core stage with its rules after gaps | the 1:2 upsampler, sines, noise, ramps |
| the output rate's statement, `WithholdFromMeasurements` | the reason "no fat block" |
| the names and axes of mp3PRO's data rate, data size, decisions and edges | the four block series |

## As built: the decoder

- **Code:** `Decoding/PlusV` (`PlusVDecoder`, the frame decoder, the synthesis and its kernels); the parser hands it a plan with the scan's records and the stored blocks, which it reads again with the parser's block reader.
- **Feed:** an MPEG-1 Layer III stream is held until the scan has settled it, 106 frames at the most (the evidence window and a few beyond); an MPEG-2 one waits as for mp3PRO.
- **Channels:** each frame's own. Where a stream turns from stereo to mono, its one channel of PlusV values goes to both output channels, as the core does. Where a mono stream turns stereo, the two channels' amplitudes are averaged, sines and noise, as the core's two channels are. The specification covers neither, and `plusv.exe`, which takes one channel count for the whole run, cannot say.
  - The second channel's spans after damage (below) end on a stereo frame. Where a mono frame is written after such a frame and the span is not over, its first 126 samples, the upsampler's reach back, are left out too.
- **Lost and cut frames:** the core's rules after a gap apply; the levels ramp from 0 and the sines are off, and the phases and the noise's position run on.
- **Figures against `plusv.exe` 1.10** (`check_plusv.py`, run on 2026-12-24; largest and RMS difference in LSB of 16 bits, with the program's noise): 44.1 kHz stereo 2.2 and 0.46, mono 2.9 and 0.55, 48 kHz 2.2 and 0.46, 32 kHz 2.2 and 0.47, bursts 5.4 and 0.49, loud sines 8.2 and 1.6, sines alone 3.8 and 0.64, the full-rate high band 1.0 and 0.32. With Encspect's noise each band's power over ten seconds is within 0.45 dB of the program's.
  - The bar of the RMS is 2 and not 1, for the loud sines.
  - The program's noise below the level 188 is louder than the formula by a factor of 1.00095 (measured); the script scales it out.
  - Left out of the comparison: samples at full scale, where the program clips; a last frame with fewer blocks, which the program ends otherwise; the first frame of a full-rate file, which the program damages; and bands 10 dB or more below their neighbor.

## Patents

- Chapter 10 of the specification (revision 1.1) states these terms:
  - for software in general: a free license for a product that is reported to VLSI Solution, and a fixed credit text in the program's help or credits, or in its documentation where it has neither;
  - for the patent: a license that is free for GPL software, with a notice that names the patent application; other software needs a separate one, and hardware codecs owe a fee;
  - for the format: PlusV may be added to open formats only, and not changed so that existing players break.
- The patent license covers one application, Finnish FI-2001 1924, filed on 2001-10-02. A Finnish patent lasts at most 20 years from filing, so rights from it ended by October 2021 at the latest. The chapter does not say what its other terms rest on.
- Encspect credits VLSI Solution in its own words in the documentation (the lead, 2026-12-24); that is not the fixed text.
- Applications abroad that claim its priority had to be filed by October 2002, so patents from them would have ended by October 2022. A web search found no patent of VLSI Solution with that priority; no patent register was searched country by country.
- This is a note of what was checked, not legal advice.

## Decisions

Decided by the lead (2026-12-24):

1. **Noise** is Encspect's own, with the right power in each band taken alone (the total is higher, since neighbors overlap) and the same in both channels, since the program's generator is not known.
2. **The sines' phases** are the program's, though the specification leaves them open: it costs nothing and makes the comparison exact.
3. **Frames that wait for a fat block** are written as the core alone and left out of the measurements, with the reason "no fat block".
   - This follows the rule for mp3PRO frames before the first header: the core alone is not what the stream holds, and a band-limited spectrum would mix into the stream's figures.
   - Such frames are not damage: a stream cut from a longer one starts with them, and nothing is wrong with their data.
4. **Channels that differ** (`lamepv.exe -m m`): the core alone at its own rate, with a warning, as the program does.
5. **Values the specification does not allow** (a version other than 0, step 3, a fat block in second place) are invalid data.
6. **Full-rate streams** are built, with hand-muxed fixtures; only their high band is cross-checked.
7. **Noise levels above 188** follow the specification, not the program's limit.

## Not determined

- **The program's noise generator,** and so any comparison of noise sample by sample without its recorded noise.
- **Files from the field:** none was available. All that is said here about encoders is about version 1.10 of the package.
- **Other decoders,** such as those of VLSI Solution's chips: whether they share the program's phases, noise or limits.
