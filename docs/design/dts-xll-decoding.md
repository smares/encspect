# DTS-HD lossless extension (XLL): the decoder, first step

**Status:** designed and [decided](#decisions-of-the-lead) on 2026-12-31; being built. It builds on the scoping ([dts-xll-scoping.md](dts-xll-scoping.md)) and on the lead's decision of 2026-12-14 to work in two steps.

- **Specification:** ETSI TS 102 114 V1.6.1 (2019-08). Clause and table numbers below are its.
- **Sources:** the specification, Encspect's own parser and fixture scripts, three real files and FFmpeg run as a program. No source code of a DTS decoder was read, so no clean-room split is needed for this step.
- **Marks:** what a run settled is in [Settled by experiment](#settled-by-experiment). A claim nobody checked is marked **open** and collected under [Not verified](#not-verified).

## Scope

### Step 1, designed here

- The band parameters of the channel set sub-headers (8.3.2), which the parser skips today.
- Segments and entropy codes (8.5.2, C.8), read by the parser in every analysis.
- Fixed and adaptive prediction (8.5.3, 8.5.4), pairwise decorrelation and channel order (8.5.5), the most and least significant parts (8.6.1), the output's width.
- One to three channel sets at one sampling frequency and resolution, up to 192 kHz (one frequency band up to 96 kHz, two above).
- Streams that need no core:
  - assets of coding mode 1, and of mode 0 with XLL as the only component;
  - streams with a core whose sets all state their residuals as the original audio (every bit of `nResidualChEncode` is 1). The core is then not used.
- Checks, damage, verification, work units, figures, graphs and findings.

### Step 2, only its seam here

Designed in [dts-xll-core.md](dts-xll-core.md):

- The core's bit-exact integers, for channels whose residual flag is 0.
- The reversal of an embedded downmix (8.6.2, C.9, D.11).
- All three real files need step 2. They have residual flag 0 on every channel, except the rear pair of the 7.1 file, and two of them embed a downmix.

### Not in either step

- **Extension bands** (sampling frequencies above 96 kHz): built later, with the filter [as observed](#two-frequency-bands-above-96-khz).
- **Replacement sets, sampling rate interpolation, sets of different rates or resolutions, more than three sets, more than eight channels in a set, mapping coefficients:** FFmpeg refuses them, so nothing can check a decoder of them.
- **Lossless frames spread over several units** (peak bit rate smoothing, 7.5.3.4) and a decoding delay (`nuInitLLDecDlyFrames`) above 0: see [decision 7](#decisions-of-the-lead).
- **DTS:X:** its extension data has no public description. The channels are decoded and the extension is named as not decoded.

## Settled by experiment

- **How:** an encoder written from the specification, with each open reading as a parameter, built core-less streams. FFmpeg decoded them, and its output was compared with the source samples. A reading counts as settled where every sample is equal and the alternatives fail.
- **Versions:** ffmpeg 6.1.1 throughout; the second of the four rounds also with 8.0.1, with the same output.
- **Where:** `notes/dts-xll-design/` of the private repository holds the scripts and results.

| Question | Settled reading | What the alternatives give |
| --- | --- | --- |
| Predictor sign (8.5.4) | the code's: sample = residual - prediction | the prose's sign: under 1 % of the samples equal |
| Predictor scale and rounding | `Q_LL_PREDCOEFFS` = 16, round half up (1 << 15) | not varied; the streams and real files are equal with it |
| Prediction clip | 24 bits, also for 16-bit storage | 16 bits: about 48 % equal; 32 bits: about 50 % |
| Decorrelation (8.5.5) | `nQ` = 3, `nRound` = 4 | no rounding: 50 % of the corrected channel; shifts 2 and 4: 0 % |
| Channel order | `out[orig[c]] = coded[c]`, after decorrelation | confirmed with a permutation of 5 channels that is not its own inverse |
| Hybrid Rice positions (`nBits4SamplLoci`) | log2 of the samples in a segment, for the count and each position; positions count from the start of part 2 | fixed widths fail on the real files ([scoping](dts-xll-scoping.md)) |
| Reused parameters (`bUseSegStateCodeParm`) | the reused state includes part 1: the first samples (`m_panSamplPart0`) of a segment that reuses segment 0's parameters are coded with `m_pancABIT0` again | "part 1 only in segment 0": FFmpeg reads past the segment's end |
| Least significant parts (8.5.2.5) | unsigned values, added after the reordering; widths and adjustments are indexed by the original channel | folded and signed readings fail |
| Shift of the most significant part (8.6.1) | the pseudo-code's, below | |
| Storage wider than the resolution | shifted left by the difference (8.6.1) | 8.3.2's "right" is wrong |
| Samples beyond the storage width | FFmpeg saturates | |
| `nLSBFsize` | excludes the CRC-16; with band CRC modes 2 and 3 the part starts 2 bytes earlier | |
| Navigation index | per segment, then per set; no size for the segment | the text's pseudo-code does not fit the real files |
| Two sets without an embedded downmix | decoded independently | |
| Downmix coefficients that are not embedded | change nothing | |
| The first set's embedded flag, with no other set | changes nothing (type 1, Lo/Ro, with no core) | |
| Second set with an embedded downmix | the first set's channels change: reversal, step 2 | |
| A core beside sets with residual flags 1 | the core is not used | |
| Residual flag 0 without a core | FFmpeg refuses the frame | |
| Residual flags where original and coded order differ | they count original channels ([dts-xll-core.md](dts-xll-core.md#which-core-channel-belongs-to-which-lossless-channel)) | |

**The real files as an oracle for step 1.** A script rewrote each frame of the three real files as a core-less one: residual flags 1, no downmix coefficients, new header CRCs, and the band data and navigation index untouched. FFmpeg's output of the derived streams is then what step 1 has to produce.

- A small model of the readings above gives the same samples in every channel of every frame: 966 frames of the 7.1 file, 878 of the 5.0 file at 96 kHz and 11,025 of the 16-bit stereo file.
- They cover adaptive orders up to 14, fixed prediction (in one frame), pairs, reordering, least significant parts of 1 and 2 bits, segments of 64 to 512 samples and both segment types.
- They do not cover band CRCs, bit width adjustment, reused parameters and fixed least significant widths; only the hand-built streams do.
- The rear pair of the 7.1 file needs no such rewriting: it equals FFmpeg's output of the original file in all 670 frames that are not silent.

## Data flow and classes

The split is the project's: the parser reads every coded bit in every analysis; the decoder reconstructs from the values the parser stores ([decoders.md](decoders.md), [lossy-decoders.md](lossy-decoders.md)).

1. `UnitSyntax.Lossless` reads the headers and the index as now, and the band parameters.
2. `XllWalker` reads each segment's band data, counts the figures and, where a session lends buffers, stores the values.
3. `XllFeed` hands the frame to the session.
4. `XllDecoder` reconstructs, writes and charges its work.

### Parser (`Encspect.Formats.Dts`)

- **`XllBandParameters`:** per set, the pairwise flag, original order, pair coefficients, adaptive and fixed orders, reflection indexes, size of the least significant part, its widths and the adjustments. It replaces the "Band Parameters" byte node by one node per field, with descriptions.
- **`XllWalker`:** a bit reader confined to one segment of one set. Results go to a small `XllWalk` record: verdict, figures, band CRC counts.
  - It runs for every XLL frame, also those of streams with a core. So the figures and the byte-count check cover all of them, whatever the decoder can do.
  - It needs the whole frame, of which the parser reads only the start today. A frame is at most 245,760 bytes (the bound the parser has); larger ones are not walked. The array is reused from unit to unit and its bytes are read with `Peek`, so unit records do not grow.
- **`XllFeed`:** the session of a stream decoded as lossless, beside `DecodeFeed`. ID `dts-xll`.
- **`XllLentLayout`:** per channel one plane: a few header integers, the residuals, and the least significant values where the set has them. Everything the decoder needs of the sub-headers is in the header integers, so `CodedFrame` needs no new field.
- **`XllSupport`:** the one place that says whether a frame can be decoded by step 1, and the reason if not ([below](#what-step-1-refuses)).

### Decoder (`Encspect.Formats.Dts.Decoding.Lossless`)

- **`XllDecoder`** (`IDecoder`, ID `dts-xll`) and its frame decoder, registered in `DefaultParsers.Decoders` after `DtsDecoder`.
- **`XllPrediction`, `XllAssembly`:** static integer kernels: prediction, decorrelation, order, assembly.
- The namespace is the one the project gives a lossless decoder beside a lossy one, outside the floating-point rules; everything in it is integer arithmetic.
- Output: planar 32-bit integers, `BitsPerSample` the storage width of the sets. The channels come in the order of the layout the parser reports for the stream.
- No state crosses frames: prediction starts anew in each (8.5.3, 8.5.4).

### Which session a stream gets

A stream has one session, as an mp3HD stream has.

- `dts-xll` where the stream's first frame with an XLL component is one that step 1 decodes.
- `dts` for a stream with a core otherwise: the core, lossy, as today.
- For a stream without a core that step 1 cannot decode: a `dts-xll` session with `DecodeSetup.Refusal` set, so `decode.not-possible` names the reason.
- **Later frames:** the choice stays. A later frame that step 1 refuses is handed over as unreadable. The residual flags and downmix flags are the same in every frame of the three real files.

## The algorithm

Per frame. "Folded" means the mapping of C.8: an unsigned u is u >> 1 where even, -(u >> 1) - 1 where odd.

### 1. Band parameters (8.3.2)

- Read in the order of Table 8-4; a pair coefficient (7 bits) and a reflection index (8 bits) are folded.
- Width of an ABIT field: 5 bits for storage above 16 bits, 4 above 8, else 3; one more, up to 5, in a frame of several sets, and also in a set of two or more frequency bands (above 96 kHz). The specification states the first only; the second is observed in the dcadec sample `xll_51_16_192_768_0` (one 16-bit set of two bands), whose segments all end where the navigation index says with 5 bits and not with 4. Above 16 bits the cap of 5 hides the rule; for 8 bits or less (3 becomes 4) it is an extrapolation, in widths the walk reads and the decoder refuses.
- A fixed order is present only where the adaptive order is 0.
- **Refused as invalid** (the frame is unreadable): an original order that is no permutation; a reflection index of -128, which has no entry in the table of 8.5.4.

### 2. Segments (8.5.2.2, 8.5.2.3, 8.5.2.5)

- The segments lie in the order of the navigation index: for each segment, each set.
- **Parameters:** the reuse flag (not in segment 0), the segment type, then per parameter set the Rice flag and, in type 0, the hybrid flag with its width; then ABIT0 (segment 0 only) and ABIT. A linear code's nonzero ABIT stands for one more bit.
- **Part 1** of segment 0 has as many samples as the channel's adaptive order (type 0) or the set's highest (type 1). A reused state repeats it, as settled above.
- **Codes:** Rice (zeros, a one, k bits), linear, and in hybrid Rice the isolated samples as linear codes.
- **Bounds:** a value that needs more than 32 bits before folding, a position beyond part 2, part 1 longer than the segment, or a read past the segment's end makes the segment invalid.
- **End:** after the codes the reader aligns to a byte. The position must be the segment's size less the band CRC, `nLSBFsize` and the second CRC.
- **Least significant part:** linear, unsigned, `pnScalableLSBs` bits a sample, channel after channel, from `nLSBFsize` bytes before the end (2 bytes earlier with a CRC behind it).

### 3. Prediction (8.5.3, 8.5.4)

- Over the whole frame, per coded channel.
- **Fixed, order 1 to 3:** as many running sums, each from 0.
- **Adaptive, order p:**
  - The reflection coefficients come from the 128-entry table, with the sign of the index, and are converted by the recursion of 8.5.4 with half-up rounding at 16 bits.
  - The first p samples stay as they are.
  - From then on: sample = residual - clip24((sum of coefficient times earlier sample + 2^15) >> 16). The sum has 64 bits.
- Additions wrap at 32 bits, which no valid stream reaches. As built, FFmpeg run as a program agrees where the fixed predictor's sums, the two shifts, the least significant part and the adaptive prediction's clamp pass 32 bits; its pairwise step differs once |coefficient x sample| passes 2^31, where 8.5.5 has 64 bits, as the analyzer does.

### 4. Pairwise decorrelation and order (8.5.5)

- For pair i with coefficient a other than 0: coded[2i + 1] += (a * coded[2i] + 4) >> 3, in 64 bits.
- Then `out[orig[c]] = coded[c]`. Channel c of the result is the c-th lowest bit of the set's mask.

### 5. Most and least significant parts (8.6.1)

- Per original channel, with w the width of its least significant codes and a its adjustment:
  - shift = `nuFixedLSBWidth` where that is above 0;
  - else w - 1 + a where both are above 0; else w + a.
- sample = (sample << shift) + (least significant value << a).

The result is the plane of the set: integers at the source resolution. [The seam](#the-seam-for-step-2) lies around this stage.

### 6. Output

- Shift left by the storage width less the resolution (8.6.1, the "empty" bits).
- Clamp to the storage width through `OutOfRangeSamples` with the rule `Clamp`, which counts and reports what it confines.

## The seam for step 2

- **Where:** around stage 5. After it, step 1 gives, per set, planes in the original channel order at the source resolution, before the empty bits and the clamp.
- **Why there:** the derived streams above show the planes to be right for all three real files. So whatever still differs in step 2 comes from the core, the scale or the reversal, never from the stages before.
- **Settled by step 2's experiments** ([dts-xll-core.md](dts-xll-core.md#combining-core-and-residual)): two things happen, at two places.
  - **The core enters before stage 5,** rounded to the unit of the most significant part. The planes before stage 5 are therefore part of the seam too.
  - **The downmix is reversed between stages 5 and 6.**
- **Form:** `XllFrameDecoder` has two places for a call, before stage 5 and between stages 5 and 6. In step 1 nothing stands there, since the parser hands over only frames that need nothing. Step 2 adds `AddCore` and `Reverse`; no interface is made for them now.
- **What step 2 brings:**
  - the integer core as further planes, reconstructed in the same namespace from the core's walked values. `XllLentLayout` puts the lossless planes first, so the core's `LentLayout` planes can follow them;
  - the reversal of the second set's embedded downmix, with the coefficients read by the parser (over more sets the order would be ascending, 8.6.2.4);
  - fewer refusals in `XllSupport`, and with them the switch of the session from `dts` to `dts-xll`.

### What a stream with a core reports until then

- **Decoded:** the core, as today, by the session `dts`, whose output is declared lossy. `Verification` never says "yes" for it, and the measurement line keeps "(lossy stream)" and the core's channels.
- **New finding** `dts.lossless-not-decoded` (info, on the stream): "the lossless extension is not decoded (its channels are coded against the lossy core, whose exact integers the analyzer does not have): the decoded audio and the measurements are of the DTS core".
  - The reason is the one `XllSupport` gives, such as "a channel set carries an embedded downmix".
  - It appears where decoding was asked for, since only then is there output to misread.
- **Unchanged:** "Coding: lossless coding" and `IsLossless` describe the stream's coding, not what was decoded.
- **Still complete:** headers, checks and entropy figures of the extension come from the walk, for every frame.

## What step 1 refuses

`XllSupport` names the first of these that holds, in this order:

1. an XLL version above 1;
2. a residual flag 0 ("coded against the lossy core"), with or without a core in the stream;
3. an embedded downmix in a set after the first;
4. four frequency bands (`bXtraFreqBands`, which Table 8-4 reads for any set above 96 kHz), a sampling frequency above 192 kHz, or an interpolation flag; above 96 kHz, a downmix reversed in band 1 for the second set and not for the third (FFmpeg takes the second set's coefficients through the third's scales also then, against 8.3.2). For four bands the fallback of 8.2.5 (decode bands 0 and 1, skip the others) is not done either: there is no file and no second decoder to check it with, Table 8-4 and the text of 8.3.2 and 8.5.1 disagree on the number of bands, and the joining of four bands is not specified ([not planned](../plan.md#not-planned));
5. a replacement set;
6. sets of different sampling frequency, resolution or storage width;
7. mapping coefficients, or a set that is no loudspeaker feed, except a single set of two channels without coefficients;
8. more than three sets or more than eight channels in a set, which FFmpeg refuses, or more than eight channels in the frame, which no run has checked;
9. a decoding delay above 0, or a frame that does not start in its unit;
10. storage other than 16, 20 or 24 bits: no run has checked it (as built; the design said above 24).

Added in the review of the built decoder, checked after line 3: more than one primary set; a first set that is not primary; several sets of which one is not hierarchical (FFmpeg's decoder, run as a program, gives no samples of such streams); two sets whose channel masks name the same loudspeaker; a loudspeaker feed set without a channel mask (FFmpeg gives no samples of it either).

As built, the reason for line 9 is the delay alone: a frame that does not start in its unit has no sync word there, and the parser reports that.

These are not the conditions of the DTS:X gate ([dts-extension-checks.md](dts-extension-checks.md)), which stay as they are.

## Checks and verification

### What a stream stores

| Tally | Covers | Compared by |
| --- | --- | --- |
| "Lossless Header CRC-16": common header, set sub-headers, navigation index (Annex B) | `Header` | the parser, already |
| "Lossless Band Data CRC-16" (`nBandDataCRCEn`, Table 8-2, 8.4.4) | `CodedData` | the parser, in the walk |

- **`CoversAllAudio`** of the second holds where every frame of the stream is walked, each has a CRC over all its band data and no set has a least significant part, whose CRC-16 is not compared ([decision 5](#decisions-of-the-lead)); otherwise the verdict is "unknown". `PartialReason` names the cause where the stream's form is one (least significant parts, an extension not decoded); with a lost unit or a frame without CRC words it is empty.
- **The byte range is open.** FFmpeg does not compare the band CRC, even with `-err_detect crccheck+explode`, and in all three real files the mode is 0. The reading: each part from its first byte through its CRC gives 0, start value 0xFFFF ([decision 5](#decisions-of-the-lead)).
- **The byte count** (8.4.4) is a check of the syntax, not a stored checksum: it is a finding, not a tally.
- **No checksum of decoded audio** exists in the format.

### Verdict

- **Yes** ("the coded data matches the stored checksums"): band CRCs cover all audio and hold, the header CRCs hold.
- **No:** any of them fails.
- **Unknown** otherwise, which is every real file at hand: "no checksum that was compared covers all of the audio". The byte counts are not cited as a proof.
- A stream of the session `dts` lists the same tallies, so a failing CRC shows there too. Its verdict cannot be "yes": with `CoversAllAudio` left false, `PartialReason` says that the lossless extension was not decoded.

## Damage

The unit is the frame. Nothing crosses frames, so no span after a damaged frame is withheld.

- **Header, sub-header or index fails its CRC, or a header field is invalid:** the frame is unreadable (Table 8-10: go on to the next frame). Its samples are lost.
- **A band CRC fails and the segments read to their end:** the frame is decoded and written with `FailsChecksum`; the measurements withhold it as "checksum failed", as [damaged-units.md](damaged-units.md) has it.
- **A segment is invalid or its byte count does not fit:** the frame is unreadable, whether or not a CRC fails too. Table 8-10 would skip to the next segment. FFmpeg writes the frame: it sets the segment's residuals to 0 and predicts through it. In all four damaged streams with a predictor, the later segments of the frame differed from the source, too; in the two without one they were right ([decision 1](#decisions-of-the-lead)).
- **A frame cut by the end of the data:** unreadable, counted in the samples ([samples-definition.md](samples-definition.md)).
- **A frame whose sample count is not the one the unit declares:** unreadable, so positions stay right.
- **A packet that fails its container's check:** `FailsChecksum`, as for the core.
- **Damage nothing reveals:** without band CRCs a flipped bit inside a code can keep the byte count. Such a frame is measured; the format's page says so.

## Work units and bounds

- **Per sample of each channel:** `DecodeWork.ForSample(bytes)`: 16 for 16 bits, 19 for 24. It covers the order, the shift, the clamp and the output.
- **Per tap:** 1 per sample for each adaptive order and each fixed order.
- **Pair and least significant part:** 2 each per sample of the channel concerned. This is a first figure; `DecoderWorkTests` sets it.
- **Coded bytes:** 0, since the parser has walked them.
- **`WorkPerInputByte`:** the default, 2,048. The highest a frame of the real files needs is 811 (silence in 7.1, 96 bytes for 8 channels of 512 samples), 608 in the stereo file.
- **Memory:** a frame has at most 65,536 samples per channel; the planes are the session's.
- **The walk** is bounded by the frame's bytes. A zero-bit linear code gives samples for no bytes, so filling is bounded by the 65,536 samples of 8 channels; the loop checks the cancellation token.

## Figures, graphs and findings

### Survey rows

They go into the DTS table of [coding-graphs.md](coding-graphs.md#the-survey) as queued, and are built in the pull requests named [below](#pull-requests). All are over every walked XLL frame, streams with a core included.

| Figure | Source | Tally | Series |
| --- | --- | --- | --- |
| "Highest Predictor Order" | adaptive orders of the frame's channels (0 to 15) | highest and average | numeric per frame, concept Prediction, as FLAC, ALAC, TAK and TrueHD |
| "Predictor Types" | per channel: "None", "Fixed Predictor", "Adaptive Predictor" | channels | shares per frame |
| "Fixed Predictor Orders" | orders 1 to 3, as FLAC's | channels | shares per frame, only where one occurs (2 of the 34,168 channel frames of the real files use them) |
| "Residual Coding" | per channel and segment: "Rice", "Hybrid Rice", "Linear" | channel segments | shares per frame |
| "Pairwise Decorrelation" | pairs with a coefficient other than 0 | pairs, of all pairs | share per frame, in percent |
| "Segments per Frame" | common header | values with counts | only where it varies, as FLAC's "Block Size" |
| "Least Significant Parts" | channels with a separate part | channels, lowest and highest width | none |
| "Bit Width Adjustment" | channels with an adjustment above 0 and its bits, and the frames by adjustment | channels; frames | flag per frame, only where one occurs |
| "Compression Ratio" | the XLL frame's bytes over its PCM size, at the source resolution | lowest, overall, highest | numeric per frame, as the other lossless formats |

- **Not "Stereo Coding":** a pair is any two channels the encoder put side by side, and the coefficient is a prediction of one from the other. In a stereo set it is the "Weighted mix" of ALAC and TrueHD, and that alone may join the shared concept later; the figure above holds for every set.
- **"Compression Ratio" beside a core:** the lossless audio takes the core and the extension, so the coded size is then the whole unit's.
- **Bit width adjustment** means that bits were removed in authoring (8.6.1: "sacrificing the lossless reconstruction"). The description states that and draws no conclusion about the file ([decision 4](#decisions-of-the-lead)).
- **Article:** `dts-lossless-extension` gains the segments, codes and prediction; observations only from committed fixtures.

### Findings

| Finding | Severity | When |
| --- | --- | --- |
| `dts.lossless-data-invalid` (new) | warning | a segment's codes run past its end, do not fill it, or hold an impossible value; names set and segment |
| `dts.lossless-inconsistent` (exists) | as now | also an original order that is no permutation, a reflection index without an entry |
| `dts.crc-mismatch` (exists) | as now | also a band CRC |
| `dts.lossless-not-decoded` (new) | info; warning | info: a stream with a core whose extension step 1 refuses. Warning: lossless frames the running lossless decoder does not take, those passed by before it was chosen included, counted per reason |
| `decode.not-possible` (host) | info | the same without a core |

- One finding per kind and frame, folded by the parser's existing counting for repeated issues.
- The severities follow the neighboring findings and are fixed with the code.

## Test plan

### Hand-built streams

- **A new encoder in the scripts** (`scripts/fixtures/dts_xll_encoder.py`), written from the specification and sharing nothing with the C# code. The experiments' encoder is its base; `dts_model.py` keeps the framing.
- **Oracle:** the source samples. The script asserts them against FFmpeg's output when it makes a fixture, and the manifest carries the MD5 of the samples. So a fixture is right by two independent witnesses.
- **Fixtures** (`tests/fixtures/dts/xll-coded`, small: 2 to 8 frames each):
  - each code: Rice, linear, hybrid, with segment types 0 and 1; zero-bit linear; mixed over 8 segments; reuse, with adaptive orders so that part 1 repeats;
  - prediction: fixed 1 to 3, adaptive 1, 2 and 15, a signal that reaches the 24-bit clip;
  - pairs with positive and negative coefficients, and the 5-channel permutation;
  - least significant parts: variable, fixed, one with an adjustment, an adjustment at width 0;
  - 16 in 16, 20 in 20, 16 in 24 and 20 in 24 bits; 44.1, 48 and 96 kHz; mono, stereo, 5.1, 5.1 with a rear pair;
  - band CRC modes 0 to 3;
  - a core beside sets with flags 1; the same stream in MP4 and Matroska;
  - refusals: one per line of [What step 1 refuses](#what-step-1-refuses) that has no fixture yet;
  - damage: a flipped bit under a band CRC, a segment that overruns, one that stops short, a bad index CRC, a cut last frame.
- **Not backed by FFmpeg:** band CRC values and the failures' reports. They rest on the script and the text alone, and the manifests say so.

### Unit tests

- `XllWalker` on single segments, with every bound of stage 2 crossed once.
- The conversion of reflection coefficients against the script's table of results.
- `DecoderWorkTests` cases: silence, order 15 on eight channels, pairs with least significant parts.
- The fuzz corpus gains two of the fixtures.

### Real files, private

- `check_dts_hd_samples.py` (real files, never in a repository):
  - the derived core-less streams of the three files against FFmpeg, bit for bit;
  - the walk over the original files: every frame's byte counts fit, and the figures equal those of the script's own reader.
- The derived streams stay in the download cache. They are FFmpeg's samples rewritten and may not be committed.

### FFmpeg comparison in CI

- `crosscheck_dts_pcm.py` gains the lossless fixtures with status `exact`: same length, every sample equal.
- Differences by design, listed by name: frames with an invalid segment, which FFmpeg writes and Encspect does not.

## Pull requests

Sizes are estimates in lines of code without fixtures and goldens.

1. **Band parameters and the walk** (parser 700, tests 400, script encoder 450). Nodes of the band parameters, `XllWalker`, byte counts, band CRCs, their findings, the coded fixtures. Changes the goldens of all 71 XLL fixtures and the `.dtshd` ones. The time for the real files is measured before and after, since whole frames are now read.
2. **Figures and graphs** (parser 350, tests 200). The survey rows, series and article. After 1.
3. **The decoder** (parser 250, decoder 450, tests 450, scripts 150). Feed, support rules, `XllDecoder`, tallies and verdict, `dts.lossless-not-decoded`, work tests, cross-checks, format page. After 1; it can be written beside 2.

Then step 2, whose experiments found an arithmetic that reproduces FFmpeg to the bit in all three real files: [its three pull requests](dts-xll-core.md#pull-requests).

## Decisions of the lead

The lead followed the design's recommendation in all seven questions (2026-12-31).

1. **A frame with an invalid segment.** (a) unreadable as a whole; (b) skip the segment and write the others, as Table 8-10 allows. **Decided: (a).** With prediction the later segments are wrong as well, and the project's rule for lossless formats is to write a unit whole or not at all.
2. **A stream with a core before step 2.** (a) keep decoding the core, with `dts.lossless-not-decoded`; (b) decode nothing. **Decided: (a).** It is today's output, declared lossy; the finding closes the gap in the wording.
3. **Samples beyond the storage width.** (a) clamp and report; (b) keep the low bits. **Decided: (a)**, as decided for WMA Lossless on 2026-12-22 for the same reason: no checksum over decoded audio, and FFmpeg saturates.
4. **Bit width adjustment and the word "lossless".** (a) keep `IsLossless` true and show the figure; (b) call such a stream not lossless. **Decided: (a).** The coding is lossless for the bits it holds, and what authoring removed is a figure, not a verdict.
5. **The unconfirmed range of the band CRC.** (a) compare and count failures; (b) compare, but report "not compared" until a real file confirms the range. **Decided: (a) for the most significant part**, whose range the text leaves little doubt about, **and (b) for the least significant part**, which could be checked from its own start or together with the part before it. A wrong range would otherwise withhold sound audio of a whole file.
   - With (b), a stream with least significant parts stays "unknown", never "yes".
6. **The walk over streams with a core.** (a) in every analysis; (b) only where the stream is decoded. **Decided: (a)**, the rule of every other format, unless pull request 1 measures a slowdown that matters: whole frames are then read where only their headers are now.
7. **Frames spread over several units.** (a) leave to a later item with a real file as its trigger; (b) build it in step 1. **Decided: (a).** None of the real files has one, and the parser's present reading (a missing sync word) needs a design of its own. A Blu-ray stream with smoothing would be such a file.

## Not verified

- The byte range of the band CRC-16 (decision 5).
- Whether a least significant part of no bytes has its own CRC-16 in CRC modes 2 and 3. The walk takes both layouts.
- Reused parameters in a real encoder's stream: FFmpeg's reading is the only witness.
- Storage of more than 24 bits, more than eight channels in a frame, segments of fewer than 64 samples, and frames of more than 4,096 samples.
- FFmpeg's results on invalid values beyond the runs above.
- FFmpeg versions other than 6.1.1 for rounds one, three and four and for the derived real files.

## Two frequency bands (above 96 kHz)

**Status:** built. Sets of two bands up to 192 kHz are decoded. The text does not give the filter that joins the bands; it is used as observed in FFmpeg's output.

### What the text says

- Above 96 kHz a set has two bands, each at half the sampling frequency (8.3.2). Band 1 has its own pairwise decorrelation, predictors, original channel order and least significant part.
- Behind the codes of the first segment of band 1 lie the decimator history samples, seven per channel (8.5.2.4).
- The filter that joins the bands is not given. The text names it only as the "final filter bank interpolation" (8.3.2, bit width adjustment). The DTS patents US8239210B2, US7930184B2 and US7668723B2 (their first 100,000 characters) do not give it either.

### The filter, as observed

From crafted streams (`dts_xll_encoder.py` writes the second band) decoded by FFmpeg 8.0.1, run as a program; no source of a DTS decoder was read. `R(x)` is `(x + 2^22) >> 23`, and `R'(x)` is the same with a tie rounded down (`(x + 2^22 - 1) >> 23`).

- Per sample `lo` of band 0 and `hi` of band 1: `q = lo - R(1737338 * hi)`, `p = hi + R'(11863284 * q)`, `b = q - R(5931642 * p)`, `a = p + b`.
- Seven rotations of `a`, `b`, each as `x = a - R(P * b)`, `y = b + R(S * x)`, `a = x - R(P * y)`, `b = y`, with `P`, `S` in this order: 20577, 41153; -122631, -245210; 393647, 785564; -904476, -1788164; 1696305, 3259333; -2825313, -5074941; 4430736, 6928550.
- After each of the seven, `a` changes places with a delay: delay 6 after the first, down to delay 0 after the seventh.
- A last rotation: `x = a + R'(6791313 * b)`, `y = R'(8204883 * x) - b`; the two output samples are `y` and `x - R(6791313 * y)`, each limited to 24 bits (the analyzer counts a sample outside the set's resolution, `dts.sample-out-of-range`, and limits it there, which at 24 bits is the same value). The values between the steps pass 24 bits and are kept in more.
- At the start of a frame delay `i` holds history sample `i` of the channel. Nothing else is carried, from frame to frame either.
- The history samples belong to the channels in their original order, as the output has them, not in band 1's coded order.
- Each band is reconstructed on its own before the join: prediction, pairwise decorrelation, channel order and the most and least significant parts. The core is added to band 0, at its rate, and an embedded downmix is reversed in each band, in band 1 only where `bEmbDMixInExtBand` is set. Where it is, the history samples are of the downmixed signal too and are reversed alike.
- The history samples are stored in `n + 1` bits each, `n` from the 5 bits before them.

### What is checked

- The two 192 kHz files of the dcadec project decode to the source signals they were encoded from, bit for bit in every channel; one has two channel sets with an embedded downmix. That check does not rest on FFmpeg.
- Crafted streams (loud ones that clip, 16, 20 and 24 bits, predictors and different channel orders per band, four channels, a downmix) equal FFmpeg's samples.
- Each rounding direction was decided by streams whose products lie exactly between two values.

### Band 1's least significant part and bit width adjustment

No real file has either, and no encoder known to us writes them: what is said here rests on the text and on FFmpeg 8.0.1's output for streams written by the fixtures' own encoder (`dts_xll_encoder.py`), probed 2027-01-02.

- **The text:** 8.6.1 assembles each band's output words from its own widths and adjustments (`nBandIndex`), before the bands are joined (8.3.2: the adjustment pads the samples "before final filter bank interpolation"). A band above the first is split only where `bScalableLSBs` and `bMSBLSBSplitEnInExtBands` are both set (8.3.2), and has its adjustment with or without a split.
- **Observed:** each band is assembled on its own, `(msb << shift) + (lsb << adjustment)` with the shift of 8.6.1, and then joined. The history samples are not shifted; an embedded downmix is reversed as without parts.
- **A fixed width** (`nuFixedLSBWidth`) shifts band 1 too, also where it has no part of its own, as the pseudo-code of 8.6.1 reads.
- **Where FFmpeg differs from the text:** it reads a part that band 1 states even where `bScalableLSBs` is 0. The analyzer does the same and reports `dts.lossless-inconsistent`; such a stream is against 8.3.2.
- **The CRC-16 of band 1** is there only in CRC mode 3, at the end of the band (Table 8-2), so in modes 1 and 2 band 1's least significant part ends the segment. FFmpeg reads the part there: with a CRC-16 put behind band 1 in mode 1 or 2 its samples are wrong. This also holds for a band 1 without a part, where the walk expected one before.
- **Checked:** mono, stereo and 5.1; 16, 20 and 24 bits; 176.4 and 192 kHz; differing widths per channel and band; one and two segments; CRC modes 1 to 3; an embedded downmix reversed in both bands or in band 0 only. All equal the sources.

### Refused

- Four bands (Table 8-4's `bXtraFreqBands`, which any set above 96 kHz can state): [not planned](../plan.md#not-planned).
- `bEmbDMixInExtBand` set for the second set and clear for the third: FFmpeg's samples equal the reversal through the third set's scales, which the flag's words rule out, and nothing else can settle it.

### Work and memory

- Work: 12 units for each output sample of a channel for the join, beside the units of both bands' residuals.
- Memory: the lent planes hold both bands of a frame and the history samples of each channel; the output holds twice the samples of a band.
