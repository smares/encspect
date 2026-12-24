# MP3+V (PlusV): parser and decoder

**Status:** design, written on 2026-12-24 by a Claude agent (Opus) for the 0.6 item "MP3+V (PlusV)" of [plan.md](../plan.md). Nothing is built. The [decisions](#decisions-for-the-lead) at the end are open.

PlusV is VLSI Solution's parametric coding of the upper half of the spectrum, from 2001: up to four sines and seven noise bands, in small blocks. MP3+V carries these blocks in the unused bytes between a Layer III frame's main data and the next frame's. A plain MP3 decoder plays the core alone.

## Sources

- **The specification:** PlusV Specification, revision 1.1 (2001-12-17, "Public Document"), VLSI Solution. Section numbers in this document are its sections. Revision 1.0 (2001-10-12) lacks the full-rate mode and the file name suffix; its bit stream is the same.
- **The reference programs, as black boxes:** PlusV 1.10 for Windows, built the same day as revision 1.1 (`plusv110-win32bin.zip` from Rarewares, SHA-256 `61beb2e65d4a594320ee0fc7d6920d9426bfb2d02d6349c9f7586b2480e09b83`), run under Wine:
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
- **Frames without data:** at 96 kbit/s and more, `lamepv.exe` leaves the whole PlusV frame out where the core fills the largest MPEG-2 frame (160 kbit/s). The lean blocks after it cannot be used until the next fat block. In one ten-second encode of music at 96 kbit/s that made 44 of 383 frames unusable, at 128 kbit/s 66.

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
- **Evidence:** within the stream's first 34 frames that have side information,
  - a segment starts with the sync word and reads whole as a mixed frame, and
  - the next frame's segment reads whole as a PlusV frame that continues it, or the stream ends there.
- **"Reads whole"** means, for each of the two or three blocks:
  - version 0, step 0 to 2, 1 or 2 channels, fPrivate bit 1 clear, levels within the step's modulus (fat levels have room for larger values);
  - the expected counter in a lean block, a fat block only in the first place;
  - a length that is at least 3, holds the fields and lies in the segment, with zero bits from the last field to the end.
- **34 frames** are the longest distance of two fat blocks (33 frames) and the frame that confirms one, so a stream cut anywhere is still recognized. A stream without a fat block there is plain MP3.
- The parser takes the decision in every analysis; the decoding feed holds the frames until it stands, as it does for mp3PRO (`DecodeFeed.DecodeCandidates`), now for MPEG-1 streams too. Step 2 measures what that costs an ordinary MP3.
- Channels that differ from the core's do not stop the detection, only the decoding ([below](#what-is-decoded)).

### False positives

- **By chance:** the sync word's 32 bits, at one fixed place per frame, and about 15 more bits of fixed or bounded header fields make one random segment in more than 2^45 a mixed frame, before the second frame is asked for.
- **Measured:** 307,104 Layer III frames of 780 files (the MPEG audio and tag fixtures, and the private sample files) have 106,153 segments with 21.3 million bytes in them. None starts with the sync word, and the sync word occurs nowhere else in the files either. 92 segments start with its first byte.

### Against the other extensions

- **mp3PRO:** its elements start with the bits 11 in every frame. A lean block never does, since the counter 3 is forbidden, so the signature test ([R2 and R4](../formats/mpeg-audio.md#r2-signature)) fails on any MP3+V stream with a lean frame. A stream of mixed frames only fails it too: the test wants the bit `08` of the second byte, which is clear in `53`. The evidence test for decoding (eight elements with a valid CRC) cannot pass on PlusV data but by chance.
- **MP3 Surround:** the same signature argument holds for full-rate streams.
- **Order:** the scans of both extensions run on the same segments; MP3+V evidence wins, since it is the stronger one.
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
| The last frame, with fewer blocks than its count | decoded | the blocks it has, then the high band fades within one block |
| The segment is empty or holds no block | off (no data) | the core alone, until the next mixed frame |
| A block does not read whole | off (data invalid) | the same; no block of the frame is used |
| A lean frame after either, before the first mixed frame, or after lost or damaged MP3 frames | off (waiting for a fat block) | the same |

- **Any gap in the MP3 stream** (a lost frame, a resync, main data that are not available) makes the scan wait for a fat block. The counter alone does not show it: with 384-sample blocks each frame has three, so a whole lost frame leaves the counter right, and with 576-sample blocks three lost frames do.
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
  - "Core Sample Rate", "PlusV Range" (Hz: lower edge of the first band used, upper edge of the last), "Block Duration", "Level Step";
  - "Active Sines" (blocks with 0 to 4), "Transition Blocks", "PlusV Decisions" with the reasons, "PlusV Delay".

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
| `mpeg-audio.mp3v-channels-mismatch` | warning | fChannels differs from the core's channels; the stream is decoded as the core alone |

- Each is one finding with a count and the first frames, on the first frame's "PlusV Frame" node or, where it has none, its frame node.
- One background article, `mp3v`, and a line in `sbr` and `mp3pro` that points to it.

### Limits

- A block has at most 63 bytes, so a frame's data have at most 189. Nothing a file states makes the scan allocate or loop beyond that.
