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
