# DTS-HD lossless extension (XLL): can it be built from the specification?

The scoping the plan asks for before the XLL decoder: does ETSI TS 102 114 V1.6.1 (2019-08), clause 8 with Annexes B to D, describe XLL completely enough to build a decoder from, when no permissively licensed implementation is known. Reading only; no decoder code was written. The specification is fetched by `scripts/fixtures/dts_specs.py`; clause and table numbers below are its.

The decoder's first step is designed in [dts-xll-decoding.md](dts-xll-decoding.md), whose experiments settle the predictor's sign, the least significant parts and the reuse of segment parameters. The second step is designed in [dts-xll-core.md](dts-xll-core.md), whose experiments close the two gaps named in the verdict: the lossy core's integer output and the arithmetic of the downmix reversal. The text below is the state before them.

## Verdict

**Buildable with named gaps.** The parts that are exact for a lossless coding (the syntax, the entropy codes, the predictors and the pairwise decorrelation) are described completely enough to build from, with three values the text leaves out and the real files settle. Two stages are not described well enough, and they decide whether the output is lossless:

- **The lossy core's integer output.** The residual is taken against a lossy core whose reconstruction must be bit-exact with the encoder's. The specification says nothing about the core's rounding, scale or arithmetic in this role (see [The residual against the core](#the-residual-against-the-core)). A float core decoder like the one Encspect has is off by one least significant bit in about one sample in a hundred.
- **The downmix reversal** (8.6.2): the coefficient coding and tables are given, the arithmetic that applies them is not.

One stage is not buildable from the text at all: the extension frequency bands above 96 kHz (see [Frequency bands](#frequency-bands-and-the-96-and-192-khz-extension)).

The gaps can be closed by experiment, because FFmpeg's decoder runs as a black box and reproduces the lossless output exactly (see [Test oracles](#test-oracles)). That makes the verdict a decision for the lead, not a block (see [Decisions](#decisions-for-the-lead)).

## What was done

- **Read:** clause 8 (8.1 to 8.6), clause 7's XLL fields of the asset descriptor, Annex B (CRC-16), C.4, C.8, C.9 and D.11.
- **Probed on real files** (scripts in the private repository, `notes/dts-xll-scoping/`, which are no decoder: they unpack and compare):
  - the three real DTS-HD Master Audio files of `tests/conformance/dts-hd-samples.json` (FFmpeg's sample archive, downloaded and checked, never committed);
  - the band data of band 0 of every channel set of 4,357 lossless frames (967 of the 7.1 file, 879 of the 96 kHz file, 2,511 of the 16-bit file; two of the three files are cut at 5 MiB), unpacked as 8.5.2 writes it;
  - the unpacked residuals against FFmpeg's output (`-core_only 1` against the full decode, both black box), to see what the residual is taken against.
- **Not done:** any reconstruction beyond the probes above, extension bands, replacement sets, band CRCs, bit-width adjustment, and channel sets that are not loudspeaker feeds, none of which a real file here carries.

## Stage by stage

Each stage says whether the text is complete, what is missing or ambiguous, and which files test it.

### Header, channel sets and navigation index (8.3.1, 8.3.2, 8.4.2)

- **Complete:** the field lists of Table 8-1 and Table 8-4, the tables 8-5 to 8-8, the CRC-16 (Annex B). Encspect's parser already reads all of it and every CRC-16 of the three real files holds.
- **Wrong or unclear in the text:**
  - **The navigation index.** The pseudo-code of 8.4.2 reads a size for each segment before the sizes of its channel sets. The real files have only the sizes of the channel sets: the index's CRC-16 holds with those entries alone. The parser follows the real data.
  - **Downmix coefficients.** 8.3.2 counts the rows of a non-primary set as its channels plus one row of scale; for a primary set it gives M columns from the downmix type and the channels as rows, without the extra row. The 7.1 sample's counts (12 and 18 coefficients) settle it; the parser has it that way.
  - **The channel mask** points to C.8 for its meaning, which in V1.6.1 is about entropy coding. Table 6-22 is used and ffprobe's names are cross-checked bit by bit ([dts.md](../formats/dts.md)).
  - **The frame offset** of 8.2.2.2 is not in Table 8-1; it is `nuInitLLDecDlyFrames` of the asset descriptor (clause 7).
- **Tested by:** the 71 committed XLL fixtures (all with silent band data, so headers and index only) and the three real files.

### Segments, entropy coding and the unpacking of the band data (8.5.2)

- **Complete enough:** the two segment types, the Rice, binary and hybrid Rice codes, the two parts of segment 0 (the first samples of the highest predictor order are coded apart), the coding parameters and their adjustment for linear codes, the mapping of codes to signed values (C.8).
- **Missing:** `nBits4SamplLoci`, the width of the count and the positions of the isolated samples in hybrid Rice coding, is never defined.
  - **Settled by the real files:** it is the number of bits of the highest sample position, ceil(log2(nSmplInSeg)): 8 for 256 samples in a segment, 7 for 128, 6 for 64. With that width every one of the 4,357 frames' band-0 segments unpacks to exactly the byte count its navigation entry gives (less the LSB section where one exists); with a fixed width of 6 to 12 bits, frames with hybrid Rice coding do not.
  - **Thin evidence:** hybrid coding occurs in only 6 channel-segments of the three files (4 in the 7.1 file, 2 in the 96 kHz file).
- **Unexercised:**
  - `bUseSegStateCodeParm` (a segment that reuses the previous segment's parameters) is never set in these files, so the reading of 8.5.2.2 for it, which parameters it keeps, has no data.
  - The CRC-16 of the band data (`nBandDataCRCEn`, Table 8-2) is 0 in every real file.
  - The decimator history of 8.5.2.4 has no real file (it belongs to extension bands).
- **Tested by:** 7.1 (segment types 0 and 1, Rice, hybrid, part 1), 96 kHz 5.0 (the same), 16-bit stereo (no predictors, pairwise decorrelation with reordering).

### Prediction (8.5.3, 8.5.4)

- **Complete enough:** the fixed predictor recursion, the table of 128 quantized reflection coefficients, the conversion to direct form coefficients (both as a formula and as code), the saturation to 24 bits, the start of the prediction after the first samples of the frame (no history between frames).
- **Ambiguous:**
  - The text's formula and its code disagree on the sign: the prose has e(n) = s(n) minus the prediction, which gives s(n) = e(n) plus the prediction; the code subtracts the prediction from the residual. **Not settled by the probes:** the first 97 samples of one frame of the 7.1 file match with the code's sign, and later samples cannot be compared, since the channel's output depends on the core (see below). The 16-bit file uses no predictors in its first 440 frames. It needs a core-less file or the oracle of [Test oracles](#test-oracles).
  - `Q_LL_PREDCOEFFS` and `nRound` are not defined; the formula's `(1 << 15) >> 16` implies 16 and half-up rounding.
  - The table is written with 128 entries; the largest index a stored coefficient can have is 127 (a stored coefficient of -128 has no entry).
- **Tested by:** the 7.1 and 96 kHz files (predictor orders up to 15, fixed predictor orders in use).

### Inter-channel decorrelation (8.5.5)

- **Complete enough:** which channel is the basis and which is corrected, the reordering by the original channel order, the signed mapping of the 7-bit coefficient.
- **Missing:** the shift `nQ` of the scaled addition is not defined. **Settled by the 16-bit file:** 3. With it the corrected channel agrees with FFmpeg's (output minus core) in 99.0 % of the samples of the frames with a nonzero coefficient (the rest are the core's integer path, below); with shifts of 4 and 2, 95 % and 83 %, and with 5, 71 %.
- The order is: decorrelation first, then reordering, as 8.5.5 has it; the reordered result lands at the original position (`out[orig[c]] = coded[c]`), which the 16-bit file confirms for 2 channels and the 7.1 file's 6-channel permutations plausibly (not isolated).
- **Tested by:** the 16-bit file (every frame), the 7.1 file.

### The most significant and least significant parts (8.5.2.5, 8.6.1)

- **Partly described:** the fixed and variable split, the width of each part, the bit-width adjustment by the authoring tool, the position of the LSB section in a channel set's segment data (counted back from its end; the real 7.1 file's frames with a nonzero `nLSBFsize` consume the navigation index's byte counts when that section is subtracted).
- **Missing or contradictory:**
  - The pseudo-code names `NumEmptyLSBs`, which no table defines; 8.3.2 says the decoded samples are shifted right by the storage width minus the source resolution, and 8.6.1 says they are shifted left. The direction and the amount have to come from the output width.
  - The names differ between the text and the pseudo-code (`nBitWidthReduction` and `pnBitWidthAdjPerCh`).
  - The sign and the mapping of the LSB values (they are "linearly coded") are not stated as for the MSB.
- **Tested by:** only the 7.1 file's scalable frames have real LSB sections; no reference for the values.

### Channel sets: hierarchy, replacement sets and the downmix reversal (8.6.2, C.9, D.11)

- **Complete:** the coefficient codes (9 bits: sign and index) and their tables (D.11 holds the 241 entries of DmixTable and the 201 of InvDmixTable), the product rule `UndoDmixScale` of C.9, the order of reversal for the parallel and the hierarchical forms (in words and in three figures).
- **Missing** (since found by experiment, [dts-xll-core.md](dts-xll-core.md#the-downmix-reversal)): the arithmetic of the reversal itself. Which channels the scale applies to, in what Q format the matrix product is formed and rounded, and whether the core's samples enter before or after it are not stated.
  - **What the 7.1 sample shows:** the center, left and right outputs are about 1.41 times the core's (the primary set carries an embedded downmix with a scale of 3 dB), so the reversal has to be applied to the core's samples as well as to the residual, and the lossless output is only exact if both pass through the same fixed-point step.
- **Replacement sets** (Table 8-7) and the active flag: described as selection, no arithmetic; FFmpeg's decoder refuses them (see [dts-extension-checks.md](dts-extension-checks.md)), so no oracle.
- **Channel sets that are not loudspeaker feeds** (`bOne2OneMapChannels2Speakers` false: mapping coefficients, Ambisonic): described as a mapping equation with Q3.(n-4) coefficients; no real file; FFmpeg refuses them unless the only set has 2 channels and no coefficients.
- **Tested by:** the 7.1 file (a parallel or hierarchical reversal of two sets) and the 71 hand-built fixtures for the header side only.

### Frequency bands and the 96 and 192 kHz extension (8.2.5, 8.5.2.4)

- **Described:** the count of bands, which sets have which, the decimator history field of band 1 and band 3.
- **Not described:** how the bands rebuild the signal. 8.3.2 and 8.6.1 mention "final filter bank interpolation" of the extension bands; clause 8 has no synthesis filter, no coefficients and no explanation of the decimator history's use. Table D.9 holds the 1,024-tap FIR of X96's QMF, which clause 6 ties to X96; that XLL's bands use it is not stated.
- **No real data:** the 96 kHz file has one band (the sampling frequency is not above 96 kHz); the 192 kHz fixtures have silent band data.
- **Verdict for this stage: not buildable from the text.** It is also where FFmpeg refuses the extra-frequency-bands flag, so there is no oracle; it waits for a real file with extension bands.

### The residual against the core

- **What the text says:** the residual is the original minus the lossy decoded audio, per channel (`nResidualChEncode`, one bit per channel; a set bit means the channel's values are the original audio itself, no core is subtracted); the lossless decoder sums core and residual (8.5.1, Figure 8-5); the core of a stream with XLL uses the 32-band filter bank of the header's FILTS flag (Table 5-15).
- **What it does not say:** the integer the core contributes: the scale to the source resolution, the rounding or truncation of the filter bank's output, the order of the core's own downmix steps, the alignment of the core's frame and the lossless frame (only the delay of `nuInitLLDecDlyFrames` and the sync offset are in clause 7), and how the lossless frame's samples map to the core's when the sampling frequencies differ.
- **What the real file shows (16-bit stereo, 2,048 samples of 12 frames with no predictor):**
  - The unpacked residuals equal FFmpeg's output minus its core-only output for 252 of 256 samples of a frame. The other 4 differ by one: the core that the lossless decoder uses is not the core-only output rounded.
  - Taking the integer core as the output minus the residual, it differs from the float core (FFmpeg's, in least significant bits) by -0.58 to +0.56, with 99.3 % within 0.5. It is a different arithmetic, not a different rounding of the same float.
  - Encspect's core decoder agrees with FFmpeg's float core to 3e-6 RMS; the lossless extension needs agreement to the bit.
- **Consequence:** a lossless decoder with a core needs a bit-exact integer core. The text cannot supply it; experiments did ([dts-xll-core.md](dts-xll-core.md#the-integer-core)). The decoder of a stream without a core (nuCodingMode 1, or a core-less asset) does not need it, and no real file of that kind could be found.

### Checksums and verification

- **Described:** the CRC-16 of the common header, each channel set sub-header and the navigation index (Annex B; already verified by the parser), the optional CRC-16 of the band data (8.4.4: at the end of the MSB part, the LSB part and the extension bands, per Table 8-2), the check that the band's byte count equals its navigation entry (8.4.4; confirmed on 4,357 frames above), and the fault table 8-10 (which frames and bands to zero).
- **Not in the format:** a checksum of the decoded audio; unlike FLAC's MD5 or WavPack's, XLL has none, so a decoder's output can be checked only against a reference decoder, the CRC of a band where it is enabled, and the byte counts.
- **Under the project's rule** (a unit whose checksum fails is decoded, written, and left out of the measurements): the band CRC-16 and the navigation counts are the units' checksums; a failing header CRC-16 leaves the frame undecodable.

### Framing in the extension substream (clause 7)

- **Described** by the asset descriptor: the XLL size, the sync word present flag, the peak bit rate smoothing buffer, the decoding delay in frames, the sync offset, the stream ID with the reset on a change. Encspect's parser already reads them; the reading of a lossless frame that spans several units (peak bit rate smoothing, 7.5.3.4) is described in the text and not covered by the parser ([dts.md](../formats/dts.md)).
- **For the decoder:** the delay and the reset on a stream ID change are specified enough; the exact start of the lossless output relative to the core is not (see [The residual against the core](#the-residual-against-the-core)).

## Fixtures that carry XLL

- **Committed (tests/fixtures/dts):** 71 files whose names start with `xll-` or `exss-lbr-and-xll`, and 16 `.dtshd` files. All are hand-built by `dts_model.py` with silent band data (every residual is zero, coded with linear codes of 0 bits) and a stereo core. They test the header, the channel sets, the index, the masks, the damage and the DTS:X word, and nothing of the entropy coding, the prediction or the reconstruction.
- **Real, not committed** (FFmpeg's sample archive, no license stated for redistribution): 7.1 (two sets, hierarchical downmix, predictors, hybrid Rice, scalable LSBs, pairwise decorrelation with reordering), 5.0 at 96 kHz (one set, part 1, hybrid Rice, predictors), 2.0 at 16 bits (pairwise decorrelation with reordering, no predictors). Two are cut at 5 MiB and one at the end of a frame. They are all with a core.
- **Missing for a decoder's tests:** a stream without a core, extension bands, replacement sets, a non-loudspeaker set, band CRC-16, bit-width adjustment, 20-bit and more than 24-bit storage, 8-channel sets, a sampling frequency modifier.

## Test oracles

- **FFmpeg as a black box** decodes XLL (6.1.1 here), with `-core_only` for the core alone. It refuses what [dts-extension-checks.md](dts-extension-checks.md) lists (a replacement set, the extra frequency bands flag, a sampling frequency modifier, downmix type 7, more than 3 sets or 8 channels, a non-loudspeaker set), so those stages have no oracle.
- **A hand-built stream with real residuals** is the missing piece, and the fixture scripts can build it: the specification's syntax is complete enough to write a lossless encoder of the stages it describes (entropy coder, predictors, decorrelation), and FFmpeg's output on such a stream must equal the source samples. Two uses:
  - **A stream with no core:** its decode must be the source, bit for bit. That tests the stages without the core, the prediction's sign, and every unexercised branch of the entropy coding (reuse of the segment's parameters, band CRC-16, LSB sections), within what FFmpeg accepts.
  - **A stream with a core and a zero residual:** FFmpeg's output is the core's integer output exactly, for any core frame, including the coded fixtures of `dts_coded.py`. That is the oracle for the bit-exact core and for the scale of the downmix reversal.
- **The results are tool behavior,** recorded as such: a fact that only FFmpeg's output supports is written down with the tool and version named, as the project's rule has it for facts without a specification clause.

## Decisions for the lead

- **Whether to derive the integer core and the downmix arithmetic from the black box.** Recommended, in two steps, because the lossless output is the only output that can be checked bit for bit, and an oracle exists for it:
  - first a decoder of the core-less path, which the specification supports, tested against FFmpeg on hand-built streams (and the first stage of an XLL decoder that plain lossless measurement figures can use);
  - then the integer core and the reversal, derived by experiments on the oracle (a core frame with a zero residual, then a candidate arithmetic compared sample by sample). If no arithmetic reproduces the oracle to the bit, the plan reports streams with a core as a gap (as the lead amended the proposal on 2026-12-14, below), and the float core with the residual remains out.
  - The experiments read no FFmpeg source; the arithmetic they find has a tool's behavior as its only source, and is worded as such.
- **Extension bands:** keep them out of the plan item until a real file with them is found; the item's "what is not covered" says so.
- **Clean room:** not needed for the plan as proposed, since nobody reads FFmpeg's source; if the experiments stall, a reader of FFmpeg's XLL code is the only way on, and the project's clean-room split applies (one agent reads and describes, another implements).

## The plan item (decided by the lead, 2026-12-14)

Quoted from [plan.md](../plan.md), with its links adjusted to this folder:

> **The DTS extension decoders:** Planned. XCh, XXCH, X96, XBR, LBR and DTS-HD's lossless extension XLL ([lossy-decoders.md](lossy-decoders.md#what-each-decoder-covers)). XLL comes first. Its scoping ([dts-xll-scoping.md](dts-xll-scoping.md), 14 minutes of real time of its 6 hours) finds ETSI TS 102 114 V1.6.1 sufficient for the syntax, the entropy codes, the predictors and the pairwise decorrelation (with three values the real files settle: the width of hybrid Rice positions, the decorrelation shift and the reading of the navigation index), and not for the lossy core's bit-exact integer output, the downmix reversal's arithmetic and the extension bands above 96 kHz. XLL is built in two steps (decided by the lead, 2026-12-14): the stages the specification supports, tested against hand-built streams with real residuals and FFmpeg as a black box; then, if experiments on that oracle find an arithmetic that reproduces it to the bit, the integer core and the downmix reversal. If no arithmetic reproduces it, streams with a core are reported as a gap. Extension bands wait for a real file.

## Not covered by this scoping

- Reconstruction beyond the probes: nothing was decoded to PCM; the probes compared unpacked residuals only.
- Parts of the files the probes skipped: extension bands, the LSB values, the band CRC-16, channel sets beyond the first in the real files.
- DTS:X (no specification), XBR, XXCH, X96, XCh and LBR (other items of the plan).
