# DTS extension decoders: X96, XBR and XXCH

Status: [decided](#decisions-of-the-lead) by the lead, 2027-01-01. Steps 1 (X96 in the core frame), 2 (XBR) and 3 (XXCH in the core frame, one channel set) are built.

- **Scope:** decoding of the three remaining extensions of a DTS core: X96 (DTS 96/24), XBR (DTS-HD High Resolution) and XXCH (more than 6.1 channels).
- **Not in scope:** LBR (a codec of its own, a later design) and DTS:X (no specification).
- **Built before it:** the core and [XCh](lossy-decoders.md#dts-xch-the-sixth-channel-of-dts-es-61). This document says what differs from them.
- **Source:** ETSI TS 102 114 V1.6.1, clauses 6.2, 6.3, 6.5, C.3, C.9, D.9 and D.11. No decoder's source was read.
- **Measured:** the places the text leaves open were settled with a model written from the text and FFmpeg 8.0.1 as a program, on real files and on hand-made streams ([How it was measured](#how-it-was-measured)).

## In short

| | X96 | XBR | XXCH |
| --- | --- | --- | --- |
| Adds | subbands 32 to 63 and a residual in the upper core subbands | a residual in any subband | one to four channel sets |
| Clauses | 6.2 | 6.3 | 6.5 |
| In the core frame | yes (EXT_AUDIO_ID 2) | no | yes (EXT_AUDIO_ID 6) |
| In the extension substream | yes | yes, only there | yes |
| Output rate | twice the core's | the core's | the core's |
| Filter bank | 64 bands, 1,024 taps (D.9) | the core's | the core's |
| Parser today | frame and set headers | frame header and its CRC-16 | frame header, first fields of each set's header, CRC-16s |
| Real files at hand | 2 (core frame) | 2 (one with XCh, one with XXCH) | 1 (core frame, one set) |
| FFmpeg 8.0.1 decodes it | yes | yes | yes |

## The order of decoding

The core frame names at most one extension (EXT_AUDIO_ID); the substream may add others. For each channel and frame:

1. **Rebuild the subband samples** of the core, then of XCh or of XXCH's sets: step size, scale factor, prediction.
2. **Copy the joint intensity subbands** of the core and of the extension channels.
3. **Add the X96 residual** in the subbands below 32, and take the X96 samples as they are from 32 up. X96's own joint intensity copies were made before, among X96 values only.
4. **Add the XBR residual.**
5. **Undo sum/difference coding** of the front and the surround pair (C.3.5).
6. **Synthesize:** 64 bands where the stream has X96, 32 otherwise.
7. **Take the downmix out** of the core's channels: XCh's from the surround pair, XXCH's with its own coefficients.

- The residuals of steps 3 and 4 never enter the prediction history of the core.
- Steps 2 to 5 were each confirmed by setting the fields in streams and comparing with FFmpeg. X96 and XBR in one stream were confirmed as well, with X96 in the substream.
- Step 7 is linear, so it gives the same on subbands and on PCM. It stays on the PCM, as for XCh.

## X96

### What the specification says

- **Place:** at the end of the core frame, found by the sync word 0x1D95F262 and FSIZE96 (Table 6-1), or as a component of the extension substream with one to four channel sets, set sizes and a CRC-16 of the header (Table 6-3).
- **Revision:** REVNO 1 to 8 can be decoded; above 8 the decoder "shall ignore" the extension. Below 8 the first coded subband (nSBS96, 0 to 27) is sent; at 8 it is 32.
- **Set header (Table 6-4):** resolution flag, end subband, joint intensity source, code books of the scale factors and the bit allocation, quantizer code books.
- **Subframe (6.2.5):** prediction modes, bit allocation (coded as differences), one scale factor for each subband, joint intensity scale factors, then the audio. There are no transient modes and no ADJ.
- **Audio:** bit allocation 0 is generated noise, 1 is a vector of 16 samples (the first 16 elements of the core's high-frequency vectors), 2 and up are the core's quantizers, one number lower.
- **Prediction** applies to every subband, the vector quantized ones included.
- **LFE:** the core's LFE, interpolated by 2 with the 5-tap filter of Table 6-11.
- **Frames without X96** in such a stream: the core's subbands in the lower half of the 64-band bank and zeros above (6.2.3).

### What it leaves open, and the reading

| Open in the text | Reading | Confirmed by |
| --- | --- | --- |
| 16 samples per subband and subsubframe in the prose, 8 in the code | 8 | real files and hand-made streams |
| Vector indexes in a subframe | nSSC / 2, rounded up | hand-made streams with 1 to 4 subsubframes; one index per subsubframe fails at DSYNC |
| The noise generator | uniform within ±0.5 times the scale factor | FFmpeg's noise level: 0.288 of the scale factor, which is 1/√12 |
| Scale of the 64-band output | 2^15/√2 of full scale is 1 (the 32-band bank: 2^15 × √2) | real files, to six digits |
| Delay between the two banks | none to correct; the first sample is the first sample | real files |
| REVNO 8 and the 33-level books' flag | as in the tables | hand-made streams (linear bit allocation codes only) |
| Table 6-4's index of the code book of bit allocation 7 | one field for each channel, as the rows before it | real files |

- **Agreement:** with FFmpeg's noise projected out, the model differs from it by 1e-7 to 3e-7 RMS of full scale on both real files, all five channels.
- **LFE:** FFmpeg does not use the 5 taps. Its output fits a linear interpolation (weights 1/4 and 3/4) and lies half a sample before the 5-tap filter's. Encspect follows Table 6-11; the cross-check gets a bound of its own for the LFE channel.

### What is added

- **Parser:** the walk over the X96 subframes of both places, with the code books and block codes it has; the set header of the substream form (its size field first, its CRC-16 last). The header of the core frame form is read already.
- **Decoder:** a 64-band variant of `SubbandSynthesis` (C.3.6 written for 64 bands; D.9's taps come from `dts_tables.py`, which reads them already), a second prediction state, the noise and the LFE filter.
- **Noise:** a linear congruential generator seeded for each unit from the unit's own X96 bytes (decision 2). It is drawn in the order subframe, channel, subband, sample.

### How much of it is noise

In the two real files, of the samples in the upper 32 subbands:

| File | Noise | Joint intensity copy | Vectors | Quantized |
| --- | --- | --- | --- | --- |
| `96-24.dts` | 53 % | 40 % | 5 % | 2 % |
| `chronos_-_96-24.dts` | 47 % | 40 % | 10 % | 3 % |

- Much of what is measured above 24 kHz is therefore noise shaped by scale factors. That is the format's coding, so the measurements keep it, and the descriptions say so.
- A new figure, "Noise-Substituted Subbands", gives the share ([Figures and graphs](#figures-and-graphs)).

## XBR

### What the specification says

- **Header (Tables 6-12 and 6-13):** sync word 0x655E315E, one to four channel sets, the transient flag, and the number of active subbands for each channel; a CRC-16 over the header. The set data has none.
- **Subframes** follow the core's subframe and subsubframe counts (Tables 6-14 and 6-15): bit allocation, scale factor indexes, then block codes (up to 7) or plain codes, always with the lossless step sizes.
- **Scale factors** come from the 7-bit table where the core channel's SHUFF is 6, otherwise from the 6-bit table. A second one follows where the transient flag is set and the core's subband has a transient.
- **Joining (Table 6-16):** the residual is added to the subband samples before the filter bank.

### What it leaves open, and the reading

| Open in the text | Reading | Confirmed by |
| --- | --- | --- |
| Which channels the sets belong to | in order: the core's channels, then XCh's or XXCH's | both real files (sets of 5 and 1 channels) |
| Against prediction | added after it, never part of its history | real files that use prediction |
| Against joint intensity and sum/difference | after the copy, before sum/difference | hand-made streams |
| The rounding with the undefined SUBBSAMPLS_QRES | not applied | FFmpeg rounds the residual to whole subband units: 1.5e-7 RMS, far below the bound of 4 LSB. A trial for core and XBR together is [planned](../plan.md): the dcadec-samples references are a little closer with whole units |
| Transient modes | as in the text | hand-made streams over a real core with 353 transients |

- **Agreement:** 1e-7 to 4e-7 RMS on the real files. In `Hi-Res_6.1_24bit.dts` the residual is small (the core alone differs from FFmpeg by a few LSB of 16 bits at most in the first 3 MB), in `Hi-Res_5.1_24bit.dts` it is larger. The reference files of the public-domain dcadec-samples set with XBR, whose maker is not stated, are within 4.4 LSB of 24 bits RMS.
- **More than 32 subbands:** the text allows XBR above subband 32 with X96. FFmpeg refuses it, so that case has no second decoder.

### What is added

- **Parser:** the walk over the set data. It needs the core's transient modes and SHUFF, which the walk has.
- **Decoder:** the addition of step 4. No state, no new table.

## XXCH

### What the specification says

- **Header (6.5.2):** sync word 0x47004A03, one to four sets, the speaker mask of the core's channels, a CRC-16.
- **Set header (6.5.3):** channels, speaker mask, downmix fields, then the core's audio header fields without PCHS. An optional CRC-16 covers it.
- **Subframes:** the core's side information and data, one set after the other, without subsubframe counts, dynamic range or LFE, as in XCh.
- **Downmix:** where the set says it is embedded, its channels were mixed into the core and the lower sets, and the decoder has to undo that.

### What it leaves open, and the reading

| Open in the text | Reading | Confirmed by |
| --- | --- | --- |
| The 6-bit scale and the 7-bit coefficients against the tables of D.11 | code c stands for entry 4 (c - 1) of `DmixTable`, c from 1 to 61; coefficient 0 is none; a coefficient's top bit is its sign, 1 for plus | every code written into a real stream. Scale codes below 11 (-40 dB), 62 and 63 are invalid |
| How the downmix is undone | out = in / scale - coefficient / scale × channel | the real file and hand-made masks |
| Which channels the scale applies to | every channel of the core with the LFE channel, also those no coefficient names | the same |
| The LFE channel as a target of the downmix | treated as any other channel where a mask names it | hand-made stream |
| What an invalid code means | the set cannot be read | FFmpeg leaves the extension out |
| Coefficients that are present and not embedded | nothing is undone | hand-made stream |

- **The real file:** scale and coefficient are both code 55 (-3 dB), and the sixth channel is mixed into the left surround channel alone. This is the file's own statement, and FFmpeg follows it.
- **As built:** one channel set is decoded. Several sets and joint intensity coding within XXCH are not: FFmpeg refuses the first and reads the second otherwise than the text, so neither has a second decoder (`dts.xxch-not-decoded`). The dcadec-samples set has XXCH in the substream only, which is step 4; one of its files with the component moved into the core frame agrees with its references, which is the step's check against files not made here. A set mask with a reserved bit, a core mask that contradicts the core and a set that names a core position refuse the stream's XXCH; a frame that the stream's session cannot add is a gap.
- **Still open**, with no real file: several sets (the text implies undoing them from the last to the first) and joint intensity across sets, which stay undecoded. A core mask with side channels in place of the surround pair agrees with FFmpeg. LFE2, and side channels added to a core that has the surround pair: FFmpeg undoes the downmix and outputs only the core's channels, and the analyzer outputs the added ones too.

### What is added

- **Parser:** the rest of the set header (downmix fields and audio header), and the walk over the sets, which is XCh's walk with a loop around it.
- **Decoder:** the channels' reconstruction, the general downmix reversal (`DmixTable` and its inverse come from `dts_tables.py`) and the speaker order from the masks. The speaker names are those the parser reports today.
- **Channels:** at most 8 with the LFE channel in the first version. A stream with more decodes to its core, and the measurements say so, as for XCh over an arrangement without a surround pair.

## Combinations

| Combination | Seen | Plan |
| --- | --- | --- |
| X96 in the core frame | 2 real files | step 1 |
| XBR over 5.1, or over XCh | 1 real file with XCh | step 2 |
| XXCH in the core frame, with or without XBR | 1 real file with both | step 3 |
| X96 or XXCH in the substream | none; real streams moved there decode to the same PCM in FFmpeg, bit for bit | step 4 |
| X96 with XBR, both in the substream | none; hand-made stream agrees with FFmpeg | step 4 |
| X96 and XXCH or XCh in one stream | none; FFmpeg decodes it with both in the substream | step 4 |
| X96 in the core frame, XBR in the substream | none; FFmpeg 8.0.1 adds it (a hand-made stream) | not decoded beyond X96 yet; after step 3 |
| X96 in the core frame, XXCH in the substream | none; FFmpeg leaves the substream's extension out | not decoded beyond X96 |

- **Sum/difference coding beside XCh or XXCH:** FFmpeg does not undo it there, and does in the same core without the extension. The text makes no such exception, so Encspect undoes it. No real file at hand sets SUMF or SUMS.

## Streams and output

- **Rate:** a stream with X96 is decoded at twice the core's rate (96 or 88.2 kHz), the rate the parser reports today. Its frames hold twice the samples.
- **Grouping:** the header's statement decides, as for XCh: EXT_AUDIO_ID for X96 and XXCH in the core frame, the component mask for the substream's. XBR changes neither channels nor rate, so its beginning or end does not split a stream.
- **Start:** the one wait of at most four units that XCh and the lossless headers use also waits for X96 and XXCH that can be read.
- **X96 with REVNO above 8:** the core is decoded at its own rate. The parser's `dts.revision-incompatible` says why.

## When an extension cannot be read

The core of such a frame is whole, but what it gives differs by extension:

| Extension | The core alone is | Largest difference in the real files |
| --- | --- | --- |
| XXCH | another mix: the downmix cannot be undone | not a matter of size |
| X96 | the same channels without the residual and the upper band | 47 LSB of 16 bits |
| XBR | the same channels, coarser | 55 LSB of 16 bits |

- **XXCH:** the frame is not decoded (a gap), as for XCh.
- **X96 and XBR (recommended):** the core is decoded and written, for X96 through the 64-band bank with zeros above, as 6.2.3 describes. The samples stay out of the measurements as withheld samples, since they are not within the 4 LSB of the [rule for measured audio after damage](damaged-units.md). The stream keeps its length and rate.
- **How long:** the frame, the history of the filter bank after it, and for X96 as long as the lost prediction state can still matter (`PredictionBound` for X96's subbands).
- **Findings:** the parser's, which say what is wrong: `dts.extension-missing`, the header CRC findings, and for the new walks `dts.subframe-overrun` and `dts.subframe-sync`, as for the core and XCh.
- FFmpeg switches such a frame of an X96 stream to 48 kHz. That is no model for a file with one rate.

## Checksums

- No extension has a checksum over audio data. The CRC-16s cover headers, so the verdict does not change: header coverage, as today.
- X96's AHCRC96 is read and not compared (6.2.4.4: it "will not be used"). SICRC96 is treated as the core's SICRC is.
- A header whose CRC-16 fails counts as an extension that cannot be read, except XXCH's, for which the parser has a fallback. The decoder does not use the fallback: the frame is a gap.

## Measurements

- **Bandwidth and band figures** read the 96 kHz PCM and so reach up to 48 kHz. Nothing changes in the host: lossless streams at 96 kHz take the same path.
- **Loudness:** the filters for 96 kHz exist. XXCH's speakers are weighted by position, as in every format.
- **Priming and gaps:** the 64-band bank holds 15 slots of 64 samples, so 960 samples are withheld after a gap at 96 kHz. That is the same 10 ms as the core's 480 at 48 kHz.
- **Noise after a gap** is that of the undamaged decode, since the seed depends on nothing before the unit.

## Figures and graphs

Each row joins the survey of [coding-graphs.md](coding-graphs.md#dts-and-dts-hd) in the pull request that reads the field.

| Figure | From | Step |
| --- | --- | --- |
| "Coded Bandwidth" up to 64 subbands | X96's highest active subband; its joint intensity copies count | 1 |
| "Noise-Substituted Subbands" | X96 subbands with bit allocation 0 and a scale factor above 0, the share per frame | 1 |
| "Stereo Coding" of the extension | JOINX96, and JOINX of XXCH's sets | 1, 3 |
| "Subframes with Block Switching" | transient modes of XXCH's channels (X96 has none, XBR uses the core's) | 3 |
| Bytes by component | core, XCh, X96, XBR and XXCH bytes per frame, one series each ("Core Data Size", ...) | 3, built |

## Work and memory

- **X96:** a 64-band slot costs about twice the modulation of the 32-band bank for each output sample, and there are twice the samples. Estimated at three times the core's synthesis; `DecoderWorkTests` sets the figure.
- **XBR:** the cost of a subband sample (5 units) for each active one, and no synthesis.
- **XXCH:** the core's cost for each channel, and 4 units a sample for each downmix coefficient.
- **`WorkPerInputByte`:** 24,576 since X96 (9,216 before): a 5.1 stream at 32 kbps with X96 needs about 21,900 units a byte.
- **Memory:** 960 samples of history for each channel, four prediction samples for each of 64 subbands, and lent buffers of twice the core's subbands. All of it is fixed for each session.

## Beside the lossless extension

- **What the text says:** the lossless residual is coded against the decoded core. It does not say what that core is when X96, XBR or XXCH is present.
- **What is known:** none of the real DTS-HD Master Audio files at hand has one of the three. The 7.1 file has a plain 5.1 core and carries the other channels losslessly. XCh over a 6.1 core occurs and is built separately.
- **Plan:** a stream whose lossless sets need such a core keeps `dts.lossless-not-decoded` and is decoded as the lossy stream it contains, now with its extensions. Lossless sets that need no core are decoded losslessly, as over XCh.
- **Later:** the integer core ([dts-xll-core.md](dts-xll-core.md)) with an extension needs the exact rounding of each joining step. A float comparison cannot give it. Trigger: a real file.

## Checks

- **FFmpeg as a program** covers all three. On the real files, which are downloaded and never committed, the bounds are the core's (RMS 2^-15/√12, largest 2^-14), except where noise is generated.
- **X96's noise** has no equal in FFmpeg, whose generator is not specified anywhere. Two checks replace the comparison: fixtures without noise subbands, held to the core's bounds; and on the real files the subbands without noise after a projection on the 64-band bank, with the noise's level compared as a level.
- **libdca** reads none of the three. **oxideav-dts** is used for the core and XCh only. So FFmpeg is the only second decoder.
- **No second decoder at all:** XBR above subband 32, XBR or XXCH of the substream beside X96 in the core frame, the LFE filter of Table 6-11, sum/difference coding beside XCh or XXCH, and the output of LFE2 and of side channels that XXCH adds beside the surround pair. All but the last two are held by the Python model, which computes independently from the text; the docs say so.
- **Fixtures**, generated by `scripts/fixtures` with content instead of today's silence:
  - X96: every code book, both resolutions, REVNO 1 and 8, 1 to 4 subsubframes, prediction on quantized and vector subbands, joint intensity, noise, and a tone at 30 kHz.
  - XBR: every bit allocation, both scale tables, transient modes, over the core, XCh and XXCH.
  - XXCH: one and two sets, masks, every sign, embedded and not embedded downmixes, a tone for each channel.
  - Damage: a wrong DSYNC word, a cut extension, a missing sync word, and a header with a failed CRC-16, for each extension.

## Steps

Each is one pull request with its fixtures, goldens, figures, graphs, descriptions and docs. They are ordered by how common the files are expected to be: DTS 96/24 discs, then DTS-HD High Resolution. The order is a judgment; no count of files backs it. The unit of effort is the XCh pull request.

| Step | Content | Effort |
| --- | --- | --- |
| 1 | X96 in the core frame: walk, 64-band synthesis, noise, LFE, damage rule | 2 × XCh, the largest step |
| 2 | XBR over the core and XCh: walk, addition, damage rule reused | 0.7 × XCh |
| 3 | XXCH in the core frame, with XBR: walk over sets, downmix reversal, speaker order | 1 × XCh |
| 4 | X96 and XXCH in the substream, and the combinations | 0.7 × XCh |

Steps 2 and 3 do not depend on step 1 and may run beside it. Step 4 needs steps 1 to 3.

## Decisions of the lead

Decided on 2027-01-01.

1. **A frame whose X96 or XBR cannot be read** decodes its core, keeps the rate and is left out of the measurements. An unreadable XXCH frame is a gap.
2. **X96's noise** is generated with a fixed generator whose seed is set anew for each unit, so that a loss does not shift it, as the other formats' generated noise. Where that cannot be done, it counts as generated noise outside the [4 LSB rule](damaged-units.md).
   - Decided: the seed is a hash (FNV-1a) of the unit's own X96 bytes. It depends on nothing before the unit, so a loss does not shift it. A seed that is the same number in every unit would repeat the noise frame after frame, which puts lines into its spectrum.
3. **Where FFmpeg departs from the text** (sum/difference coding beside XCh or XXCH, the LFE channel at 96 kHz), the analyzer follows the text, and the difference is documented.
4. **Combinations with no second decoder or real file** (XBR above subband 32, XXCH in the substream beside X96 in the core frame), and **lossless over one of the three**, wait for a real file ([the plan](../plan.md)).
   - XBR beside X96 in the core frame has a second decoder: FFmpeg 8.0.1 adds it. It is built after step 3, if it is small and follows the text.
5. **Order:** X96, XBR, XXCH, then the substream forms.

## How it was measured

- **Model:** a float decoder in Python for the core, XCh, XXCH, X96 and XBR, written from the text, with the tables from Encspect's generated files. It is kept with the experiments in the private notes (`notes/dts-extensions`).
- **Real files:** 3 MB cuts of `96-24.dts`, `chronos_-_96-24.dts`, `Hi-Res_5.1_24bit.dts` and `Hi-Res_6.1_24bit.dts`. Between 300 and 1,500 frames of each were compared; the noise was taken out over 200 and 400 frames.
- **`Hi-Res_5.1_24bit.dts` is a 6.1 stream:** its core frame holds XXCH with one channel, whatever its name says.
- **Hand-made streams:** bits of the real streams rewritten (downmix codes, masks, sum/difference flags, extensions moved to the substream, damaged bytes), XBR written over real cores, and X96 written over generated cores.
- **Not measured:** the Huffman books of the 33-level bit allocation, several channel sets in X96 or XXCH, and XBR over XXCH with transients. X96 at 88.2 kHz and streams with CPF set were checked against FFmpeg in X96's review.
