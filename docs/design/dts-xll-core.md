# DTS-HD lossless extension (XLL): the integer core and the downmix reversal (step 2)

**Status:** designed on 2026-12-31 and built, for milestone 0.7; what is not built is marked as planned (decided by the lead, 2026-12-31). It builds on step 1 ([dts-xll-decoding.md](dts-xll-decoding.md)), whose [seam](dts-xll-decoding.md#the-seam-for-step-2) it fills.

- **What it is for:** in a stream with a core, most lossless channels are coded as a residual against the lossy core. The sum is only right where the core's integers are the encoder's to the bit. The specification does not give that arithmetic ([scoping](dts-xll-scoping.md#the-residual-against-the-core)).
- **Specification:** ETSI TS 102 114 V1.6.1 (2019-08). Clause and table numbers below are its.
- **Oracle:** FFmpeg 8.0.1, run as a program. No source of a DTS decoder was read or searched for, and nothing was disassembled.
- **Result:** the arithmetic below gives FFmpeg's output in every compared sample of the three real DTS-HD Master Audio files:

| File | Samples equal | Exercises |
| --- | --- | --- |
| stereo, 16 bits, 48 kHz | 11,289,600 of 11,289,600 | the 32-band core, prediction, vectors, transients |
| 5.0, 24 bits, 96 kHz | 4,495,360 of 4,495,360 | the 64-band path |
| 7.1, 24 bits, 48 kHz | 3,956,736 of 3,956,736 | two sets, downmix reversal, least significant parts, the LFE channel |

**Marks.** Every step carries one of these:

- **[spec]** a clause states it;
- **[measured]** the clause leaves it open or says something else, and FFmpeg's output settles it;
- **[assumed]** no run has checked it.

## Scope

### Decoded

- Streams with a core whose channel sets have a residual flag of 0 on any channel.
- Lossless sampling frequency equal to the core's, or twice the core's (the 64-band path).
- Core arrangements AMODE 0 to 9 without sum/difference coding, with or without an LFE channel at LFF 2.
- One set; several sets without an embedded downmix; two sets of which the second embeds a downmix.
- Everything of step 1's stages, unchanged.

### Refused

`XllSupport` keeps its order ([step 1](dts-xll-decoding.md#what-step-1-refuses)). Its items 2 and 3 are replaced by the list below; the other items stay. The text is the reason in `dts.lossless-not-decoded`, which then reads "the lossless extension is not decoded (REASON): the decoded audio and the measurements are of the DTS core".

| Condition | Reason text | Why |
| --- | --- | --- |
| a residual flag 0 in a unit without a core | "a channel is coded against a core the stream does not have" | FFmpeg refuses the frame; `decode.not-possible`, since nothing else can be decoded |
| AMODE 10 to 15 or user defined | "the core's channel arrangement is not decoded" | the core decoder refuses them too |
| AMODE 3, SUMF or SUMS | "the core's channels are coded as sum and difference" | [decision 1](#decisions-of-the-lead) |
| LFF 1 beside an LFE channel with residual flag 0 | "the core's LFE channel is decimated by 128" | FFmpeg refuses LFF 1 in its fixed-point output |
| XXCH or X96 in the core frame, or XBR, XXCH or X96 in the substream | "the core has an extension (XXCH)", with the extension's name | the parser does not read their subframes; XCh is decoded since its own decoder was built, [decision 2](#decisions-of-the-lead) |
| a lossless sampling frequency other than the core's or twice it | "the lossless extension's sampling frequency is not the core's or twice it" | no filter is known |
| a flagged channel whose speaker the core does not have | "a channel is coded against a core channel that does not exist" | FFmpeg falls back to the core |
| an embedded downmix in a set outside the hierarchy | "a channel set outside the hierarchy carries an embedded downmix" | FFmpeg falls back to the core |
| three sets of which only one later set has an embedded downmix | "only one of its two later channel sets carries an embedded downmix" | [not measured](#three-sets) |
| a downmix scale of zero | "a downmix scale is zero" | it has no reciprocal |

- The conditions concern channels with residual flag 0. Where every flag is 1 the core is not used, as in step 1, and only the downmix lines apply.
- Above 96 kHz the core is added to band 0, and the [two bands are joined](dts-xll-decoding.md#two-frequency-bands-above-96-khz) after.
- **Overflow** is not refused, since it shows only in the samples: see [Overflow](#overflow).

## Notation

- All values are two's complement integers. Products and sums are held in 64 bits.
- `R(x, n) = (x + 2^(n-1)) >> n`, with an arithmetic shift: round to the nearest, halves up. `R(x, 0) = x`.
- `clip24(x)` confines x to -2^23 .. 2^23 - 1.
- `round(v)` for a real v is floor(v + 0.5).
- A **slot** is one sample of each of the 32 subbands. A core subframe has 8 slots per subsubframe.

## The integer core

Input: the values `SubframeWalker` stores in `LentLayout` planes. Output: 24-bit integers per channel. The order is that of the float decoder: samples and prediction per channel, joint intensity coding, the filter bank, the LFE channel.

### 1. Subband samples (5.6)

For a subband with ABITS above 0, per part of the subframe (before and after a transient):

1. scale = clip24((scale factor * ADJ) >> 4), with ADJ 16, 18, 20 or 23 for the index 0 to 3. **[measured]** (5.6 gives 1.0000, 1.1250, 1.2500 and 1.4375, the same values.)
2. p = step * scale. The step is the integer of D.2.1 (D.2.2 for RATE 31), in units of 2^-22. **[spec]**
3. s = max(0, bits(p) - 23), where bits(p) is the number of bits of p; p = p >> s, truncated. **[measured]**
4. sample = clip24(R(index * p, 22 - s)). **[measured]** Where 22 - s is 0 or less, sample = clip24(index * p); only invalid sizes reach that. **[assumed]**

- The scale factors are the integers of D.1.1 and D.1.2, which the planes already hold.
- The second part starts after TMODE subsubframes, 8 slots each. **[spec]**
- A subband with ABITS 0 has samples of 0.

### 2. High-frequency vectors (D.10.2)

- sample = clip24(R(scale factor * entry, 4)). **[measured]**

### 3. Prediction (C.3.3, D.10.1)

- prediction = clip24(R(c1 * h1 + c2 * h2 + c3 * h3 + c4 * h4, 13)), h1 the newest earlier sample of the subband. **[measured]**
- sample = clip24(sample + prediction). **[measured]** The next samples are predicted from the clipped value.
- The history of 4 crosses subframes. It crosses frames where HFLAG is 1 and is 0 where it is 0. **[spec]**
- A subband that joint intensity coding copies leaves its copied samples as the history (section 4). **[measured]**
- A subband with ABITS 0 and a prediction mode is predicted. **[measured]**
- **A vector coded subband with a prediction mode is predicted too. [measured]** The float decoder does not do that: it follows Table 5-29, and says so in `FrameDecoder`. The integer core has to be the core the residual was formed against, FFmpeg is the only witness of that, and none of the three real files sets such a mode. So the two decoders differ on purpose here, and a comment in the code says so.

### 4. Joint intensity coding (C.3.4, D.3)

- sample = clip24(R(source * factor, 17)). **[measured]**
- factor = round(n / 15625 * 2^17), with n = 15625 * 10^((index - 64) / 40) rounded to an integer, for the 129 indexes 0 to 128. D.3 prints n / 15625, from index 65 on to six significant digits only. The half at index 24 (1562.5) goes down: n = 1562. **[measured]**
- A channel copies from the channel JOINX names whether that channel comes before or after it: after it, it copies the source's subbands as they are after prediction. **[measured]** The float decoder does the same.
- The last four copied samples of a subband are its history for the next frame's prediction. **[measured]**
- The parser lends the index of the factor, and the float decoder looks the factor up.

### 5. The filter bank for 32 subbands (C.3.6)

The pseudo-code of C.3.6 fixes what is computed, not how it is rounded. The structure below is **[measured]** as a whole.

**Scaling a loud slot.** Where the sum of the 32 magnitudes is above 2^22, every sample x of the slot becomes R(x, 2), and at the end of the transform every T[k] becomes clip24(4 * T[k]).

**Tables.** A real value v is kept as the integer round(v * 2^p), where p is 23 for |v| up to 1, 22 up to 2, 21 up to 4, and so on. A product with it is rounded with the same p.

- `F_N,g[j]` = g / cos((2j + 1) * pi / (4N)), j from 0 to N - 1.

**Building blocks.** Vectors have N entries, x is the input, y the output.

- **Split(x):** a[i] = x[2i] + x[2i + 1]; b[i] = x[2i] + x[2i - 1], with x[-1] = 0, each clip24. Not rounded.
- **Direct A8:** y[k] = clip24(R(sum over i of x[i] * cos((2i + 1)(2k + 1) * pi / 32), 23)).
- **Direct B8:** y[k] = clip24(R(sum over i of x[i] * cos(i * (2k + 1) * pi / 16), 23)).
- **Merge(A, B, N, g)**, where the product is clipped: for k below N/2:
  - y[k] = clip24(R((A[k] + B[k]) * F[k], p));
  - y[N - 1 - k] = clip24(R((B[k] - A[k]) * F[N - 1 - k], p)), where F is `F_N,g`.
- **Mirror(P, Q, N):** for k below N/2: y[k] = clip24(P[k] + Q[k]); y[N - 1 - k] = clip24(P[k] - Q[k]).
- **Halved A8:** (a, b) = Split(x), 4 entries each.
  - P[k] = sum of a[i] * cos((2i + 1)(2k + 1) * pi / 16); Q[k] = sum of b[i] * cos(i * (2k + 1) * pi / 8). Both keep their 23 fraction bits.
  - For k below 4: y[k] = R(clip24(R(P[k] + Q[k], 23)) * F[k], p) and y[7 - k] = R(clip24(R(Q[k] - P[k], 23)) * F[7 - k], p), where F is `F_8,0.5`. The sum is clipped, the product is not.

**The transforms of 16.**

- **A16(x, leaf):** (a, b) = Split(x); y = Merge(leaf(a), Direct B8(b), 16, 0.5). The leaf is Direct A8 or Halved A8. Where it is Halved A8 (in B32 only), the Merge clips the sum A[k] + B[k] (B[k] - A[k]) before the factor and not the product.
- **B16(x, leaf):** y = Mirror(Direct B8(x[0], x[2], ...), leaf(x[1], x[3], ...), 16).

**One slot.**

1. (a, b) = Split(x).
2. T = Merge(A16(a, Direct A8), B16(b, Halved A8), 32, 0.125).
3. For i below 16: D[i] = clip24(T[i] - T[31 - i]), D[31 - i] = -D[i]; E[i] = E[31 - i] = -clip24(T[i] + T[31 - i]).
4. D and E of this slot go to the front of a history of 16 slots.

**The filter.** C[r][i] is tap 32r + i of the filter of D.8 that FILTS selects, as an integer in units of 2^-21.

- even = sum over r = 0, 2, ..., 14 of C[r][i] * D of the slot r before this one, at i;
- odd = sum over r = 1, 3, ..., 15 of C[r][i] * E of the slot r before this one, at i;
- output[i] = clip24(R(even, 21) + R(odd, 21)).
- As in C.3.6, the sum `odd` of a slot is formed with the filter of the slot before it (C.3.6 carries the second half of its sums to the next slot). The two differ only where FILTS changes between frames. **[measured]**

The taps are round(tap of D.8 * 2^28.5), but for 9 pairs of taps of the filter for perfect reconstruction and 2 of the other, which are one unit off. **[measured]** Neither single precision, the printed digits nor a rounding in two steps explains them. They stand in [`dts_core_tables.json`](../../scripts/fixtures/dts_core_tables.json). The sum of the two rounded halves is why the output differs from a rounded float in places.

### 6. The filter bank for 64 subbands (sampling frequency doubled)

Used where the lossless sampling frequency is twice the core's. The core's 32 subbands are the lower half; subbands 32 to 63 are 0. FFmpeg takes this path whether or not the core carries X96. **[measured]**; the text names no filter for this use (D.9 belongs to X96, clause 6).

Same blocks, one level deeper:

- **A32(x):** (a, b) = Split(x); y = Merge(A16(a, Direct A8), B16(b, Halved A8), 32, 0.5).
- **B32(x):** y = Mirror(B16(x[0], x[2], ..., Halved A8), A16(x[1], x[3], ..., Halved A8), 32).
- **One slot:** (a, b) = Split(x); T = Merge(A32(a), B32(b), 64, 0.0625 * sqrt(2)). The rule for a loud slot is the same, over the same sum.
- D and E as above with 32 in place of 16 and 63 in place of 31.
- **The filter:** C[r][i] = round(tap 64r + i of D.9 * 2^29), in units of 2^-20, without exceptions. output[i] = clip24(R(even, 20) + R(odd, 20)). Each slot gives 64 samples.

### 7. The LFE channel (LFF 2, C.3.7)

1. s = R(scale factor of D.1.2 * 4697620, 23). (4697620 is 0.035 * 16 in units of 2^-23, truncated.) **[measured]**
2. sample = clip24((value * s) >> 4), truncated toward minus infinity. **[measured]**
3. For each decimated sample 64 outputs: output[k] = clip24(R(sum over j from 0 to 7 of h[64j + k] * sample j before the newest, 23)). **[measured]**
4. **At twice the sampling frequency** each output x[n] becomes two **[measured]**:
   - y[2n] = clip24(R(2097471 * x[n] + 6291137 * x[n - 1], 23));
   - y[2n + 1] = clip24(R(6291137 * x[n] + 2097471 * x[n - 1], 23)).

**The taps h** are measured and stand in `dts_core_tables.json`. They are not D.8's filter for LFF 2, which the float decoder uses.

- **What they are:** an equiripple lowpass of 512 taps. A Parks-McClellan design with the pass edge at 100 Hz, the stop edge at 530 Hz (at 48 kHz), weights 1 to 90.5 and a grid density of 16, scaled to a sum of 64, taken as floor(h * 2^23) + 1, gives 506 of the 512 taps. The other 6 are one unit off.
- **Why the table stays:** the design is not exact, and its result depends on the design program's last bits. It explains the numbers and serves as a check to one unit.

### 8. Sum and difference (C.3.5)

Only for the record, since [refused](#refused). In its core-only output FFmpeg applies it to the PCM: left = clip24(a + b), right = clip24(a - b), after both are clipped. Beside a lossless extension it does not apply it at all: the residual counts against the coded channels as they are. **[measured]**

### What does not change the core

- Dialog normalization. **[measured]**
- The dynamic range coefficients (RANGE). **[assumed]**, as in the float decoder.

### Overflow

- The arithmetic was compared up to the largest slot there is, 64 times 2^22, for both filter banks, and beyond full scale with clipping.
- **The core enters limited to 24 bits.** A downmix scale can take a loud core beyond them ([the downmix reversal](#the-downmix-reversal)). What is added to the residual is clip24(R(c, k)), c being the scaled core: limited after the rounding to the residual's unit, not before it, and not in one rounding with the scale. The downmix is reversed afterwards, also in a channel whose core was limited. **[measured]**
  - Known input: the 7.1 files `xll_71_24_48_768_0` and `xll_71_24_96_768` of the dcadec project's public domain samples (commit 8665d5718888f2b9192516f86014cc3642ed653a), whose decoded channels are the source signals bit for bit.
  - Crafted streams of 24 and 20 bits with scales up to 100, against FFmpeg 8.0.1 in every sample (fixtures `core-limited` and `core-limited-20-bit`).
  - At 16 bits the limit never takes effect, also at a scale of 100, since the core rounded to the residual's unit stays far inside 24 bits: fixture `core-overflow` tells the limit after the rounding from one before it.

## Combining core and residual

### Which core channel belongs to which lossless channel

- By speaker: AMODE's arrangement (Table 5-4) against the set's channel mask (Table 6-22). **[measured]**
- The side pair (Lss, Rss) takes the core's surround pair (Ls, Rs), as in the 7.1 file. **[measured]** The rear pair (Lsr, Rsr) does not.
- Each core channel serves one lossless channel; a second use is refused. **[assumed]**
- **Residual flags** (`nResidualChEncode`) count channels in the original order, the lowest bit first, not in the coded order. **[measured]** on the 7.1 file, whose frames have 227 different orders: with a flag changed from 0 to 1, exactly the channel of that original index loses its core.
- A channel with flag 1 gets no core, but still the downmix reversal. **[measured]**

### Where the core enters

It enters before stage 5 of step 1, not after it. For a channel with residual flag 0:

1. c = the core's sample, 24 bits; in a set that a later set's downmix changes, scaled first ([below](#the-downmix-reversal)).
2. k = 24 - source resolution + shift, where shift is stage 5's: `nuFixedLSBWidth`, w - 1 + a or w + a.
3. v = residual + clip24(R(c, k)) ([Overflow](#overflow)). **[measured]**
4. sample = (v << shift) + (least significant value << a). **[spec]** 8.6.1

So the core is rounded to the unit of the most significant part, and the least significant bits come from the stream alone. Checked with 16 and 24 bits, with 14 bits stored in 16, and with least significant parts.

- Step 1 allows no resolution above 24 bits, so k is never negative.
- The empty bits and the clamp of stage 6 follow after the reversal, as now.

## The downmix reversal

8.6.2, C.9 and D.11. A set after the first can carry an embedded downmix: the encoder scaled the channels of the sets before it and mixed this set's channels into them.

### The coefficients

- For each channel i of the earlier sets of the hierarchy, in set order and original channel order, the sub-header has a row: one code for the scale, then one for each channel j of this set. **[spec]** 8.3.2, settled by the real file.
- A code has 9 bits. Bit 8 is the sign (1 is positive). The low 8 bits are 0 for the coefficient 0, else the index into D.11 plus 1. **[spec]** C.9
- `Coef` = sign * DmixTable[index], in units of 2^-15. `Inv` = InvDmixTable[index - 40], in units of 2^-16, for indexes from 40 on. **[spec]** C.9

### Two sets

For channel i of the first set:

1. **Scale the core:** c' = R(c * sign of the second set's scale * Inv_i, 16). c' enters as c in the step above. Only the core is scaled: the residual already is at the level of the output. **[measured]**
2. **Assemble** both sets as above.
3. **Undo:** for each channel j of the second set, `u_ij` = sign * R(|Inv_i * Coef_ij|, 16), and sample_i = sample_i - R(u_ij * sample_j, 15). Each product is rounded apart and subtracted. **[measured]**

- The second set's channels are not changed.
- sample_j is the assembled sample at the source resolution, the least significant part included.
- The first set's own embedded flag (a downmix of the core to stereo) changes nothing.

### Where FFmpeg and C.9 differ

| Point | C.9 | FFmpeg | This design |
| --- | --- | --- | --- |
| a negative product exactly between two values | (Inv * Coef + 2^15) >> 16: toward plus infinity | rounds the magnitude: away from 0 | FFmpeg's **[measured]** |
| a negative scale | its sign goes into the product | the sign is carried into the core's scale (with two later sets, the product of both) and not into `u_ij`; the third set's signs also go into the second set's factor | FFmpeg's **[measured]** |

- **The first point** matters for 103 of the 48,441 pairs of table entries, nearly all with a coefficient of -1.0. There the two factors differ by 2^-15.
- **Why FFmpeg's:** the whole of this step rests on its output, which is the only one that was compared. C.9's line does not settle the matter: the text gives the formula for a product and says nothing of a tie. No real file decides it, and a fixture will hold the case so that a later witness can be compared.
- **The first frame:** in hand-built streams FFmpeg wrote the core alone for the first unit, without the reversal; from the second on it was exact. The 7.1 file, cut to start at a loud frame, does not show this. The cause was not found. This design reverses the downmix in every frame, as 8.6.2 says, and the comparison leaves the first unit of those fixtures out, by name.

### Three sets

The sets are the front pair; the center, LFE channel and side pair; the rear pair. Each later one has an embedded downmix into all channels of the sets before it, all in the hierarchy. **[measured]**, but for the order, which is **[spec]** 8.6.2.4.

- **Order:** ascending. The second set is undone first, with its channels as transmitted, which is before the third set's reversal. Then the third set is undone in the first and second.
- **The core** of a channel of the first set is scaled by R(Inv2_i * Inv3_i, 16) in place of `Inv_i`, that of a channel of the second set by Inv3_i.
- **The second set's factor**, in order **[measured]**, where DmixScale3_j is the third set's scale for the second set's channel j, from DmixTable, S3 a third set's scale code and sign(x) its sign bit's sign:
  1. u = sign(Coef2_ij) * R(|Inv2_i * Coef2_ij|, 16);
  2. v = R(sign(S3_i) * Inv3_i * u, 16);
  3. w = R(sign(S3_j) * DmixScale3_j * v, 15).
- The second set's own scale sign stays out of the factor. The two signs of the third set cancel where they are equal, so only files in which they differ show them.
- **The third set's factor:** as for two sets, with Inv3_i.
- **Known input:** `xll_71_24_48_768_1` of the dcadec samples, whose decoded channels are the source signals bit for bit. Its second set's scales are negative for both front channels, which are coded without the core, so the file shows that the coefficients do not take that sign and says nothing about the core: that the core takes it rests on FFmpeg alone. Its third set's scales are all positive.
- **Where FFmpeg departs:** where the scaled core passes 32 bits (a product of the two reciprocals above 256 on a full-scale core), FFmpeg's value wraps. The decoder keeps the limit to 24 bits there.
- **Crafted streams** against FFmpeg 8.0.1 in every sample (fixtures `core-residual-three-sets`, `-front`, `-negative`, `-mixed` (third set's scales of different signs) and `-tie` (a negative coefficient on a tie), and `core-residual-downmix-negative-scales` for two sets). FFmpeg writes only the core for their first frame, which is silent.

## Structure

### Shared with the float core

- **One parser.** `SubframeWalker` stays the only reader of the subframes, and `LentLayout` the only layout of its values. The integer core reads the same planes the float decoder reads.
- **Two reconstructions.** `FrameDecoder` (float, `Encspect.Formats.Dts.Decoding`) stays as it is for streams without XLL and for streams `XllSupport` refuses. The integer core is new code. Merging them would put two arithmetics behind one set of names, and the float decoder's PCM hashes must not move.
- **Changes in shared code:**
  - the joint factor is lent as an index;
  - the planes can start behind others: the lossless planes come first, then the core's.

### Classes

All in `Encspect.Formats.Dts.Decoding.Lossless`, integers only.

- **`CoreTables`:** the integer tables: taps of D.8 and D.9, joint factors, cosine tables, measured exceptions and LFE taps. Cosines come from `DetMath`, once, when the type is first used. A test pins the hashes [below](#check-values).
- **`IntegerCore`:** per channel the prediction history and the 16 slots of D and E, and the LFE history. `Decode` turns a frame's planes into 24-bit planes.
- **`IntegerSynthesis`:** the two filter banks, as static kernels over spans.
- **`XllFrameDecoder`:** two steps at the seam: `AddCore` before stage 5, and `ReverseDownmix`, the factors of a frame's sets and the reversal over the planes, between stages 5 and 6. Without a channel with flag 0 and without an embedded downmix neither does anything.

### Generated data

- `dts_tables.py` also extracts D.9 (1,024 taps) and D.11 (241 and 201 entries).
- It writes the measured constants of `dts_core_tables.json` into the generated source, whose header names their origin: measured from FFmpeg's fixed-point output as a black box.
- `scripts/fixtures/measure_dts_core.py` measures them again: it builds core frames, decodes them with FFmpeg (`-core_only 1 -flags +bitexact`, no lossless extension needed) and derives the taps. `--check` compares with the committed file. It runs by hand, not in CI.
- [`docs/development.md`](../development.md) names the table's source and check, as for the tables measured from Microsoft's decoder.

### Feeding

- The session of the stream is `dts-xll` where the first frame with an XLL component is supported. It gets the unit's core frame and lossless frame together, as one `CodedFrame`.
- The core frame comes first in the unit, so its walk runs before the lossless frame is read. The number of lossless planes is the stream's, known from its first frame. A unit with other channel counts is unreadable.
- **Lengths:** the lossless frame must have as many samples as the core frame, or twice as many on the 64-band path. Otherwise the unit is unreadable.

## As built

- **Source resolution:** it changes from frame to frame in a real file (14 and 16 bits in the stereo one), so the stream's shape does not include it; the report lists every value.
- **Units passed by** before a lossless session is chosen: their core frames go to it as state only, so what follows is exact.

## State, loss and damage

What the core carries from frame to frame:

| State | Reach |
| --- | --- |
| the filter bank's history, 15 slots | 480 samples, or 960 at twice the sampling frequency |
| the LFE channel's history, 7 decimated samples | 448 samples; 896 and one more for the interpolation at twice the frequency |
| prediction | as long as a subband is predicted without a break |

### Rules

- **The lossless frame cannot be read, the core can:** the unit's samples are lost, since the project writes a lossless unit whole or not at all. The core is still decoded, for its state. The next unit is exact, and nothing after the gap is withheld.
  - The feed hands the unit with a new mark, `CodedFrame.IsStateOnly`. The decoder updates the core's state and writes nothing. The host counts the frame as not decoded and its samples as lost, but does not tell the next frame that it follows a gap, as it does after an unreadable one.
  - FFmpeg writes the core's samples there. That is a difference by design.
- **The core frame is lost or cannot be read:** the unit is unreadable, also where the lossless frame is sound. A frame whose flags are all 1 is not affected.
- **After a lost core frame:** the state starts at 0.
  - The first 480 samples (960) are not written, with `AfterGap`, as in the float decoder. In a session that starts after a loss they are written and left out of the measurements.
  - Later samples are written and left out of the measurements while a prediction may still be wrong.
- **When a prediction is right again.** Lossless output needs equality, so the float decoder's bound (4 units of 16 bits) does not serve.
  - A subband's history is **known** after a frame with HFLAG 0 and after a subframe that does not predict the subband.
  - A subband with joint intensity coding is known where its source is.
  - The output counts as settled 480 samples (960) after the end of the last subframe in which some subband is not known.
- **Measured** on cuts at random frames, against the whole file (60 frames compared after each cut):

| File | Cuts | Frames until exact (median, highest) | Frames until every subband is known (median, highest) | Wrong after that and one more frame |
| --- | --- | --- | --- | --- |
| stereo, 16 bits | 300 | 4, 26 | 3, more than 60 | 0 |
| 5.0, 96 kHz | 60 | 1, 4 | 0, 3 | 0 |
| 7.1 | 100 | 5, 18 | 9, more than 60 | 0 |

  - The rule is never too short. It is often long: in 250 lost frames of a 7.1 file of 24 bits it left out a median of 0.9 s and at most 2.13 s. That costs measured time, not correctness.
- **A file cut at its start:** the first samples are wrong in the same way. Cut exactly at the start of a unit, nothing shows it: all seven real files decoded set HFLAG in every frame, the first one too. Those samples are written and measured, as the float decoder does, and the format's page says that a stream cut out of a longer one is not lossless at its start.
- **A session that starts after a loss** (bytes in front of the first unit that are no audio, or a stream that damage started anew) is told so, like the float core's: the samples are written, and left out of the measurements until every subband is known.
  - **Measured** on random cuts at unit starts of seven real files: the wrong samples ended within 12,992 (25 frames of 512, 0.27 s; 9,087 at 96 kHz), with medians of 960 to 4,682. The filter bank accounts for 480 of them, the subband prediction for the rest: where no subband was predicted in the first subframe, no more than 480 were wrong. FFmpeg needs as long.
- **FFmpeg's first frame:** at the start of some streams of several channel sets FFmpeg logs "Forcing XLL recovery mode" and writes only the core, with silence in the added channels (observed; its reason is not known, and its source was not consulted). The analyzer decodes the frame. In the one real file where this shows, the added channels, which depend on no core, hold the values the analyzer's core channels hold there, but for a difference of 1 in a few samples of one file.
- **A unit with samples outside the storage width** (`dts.sample-out-of-range`) in a channel set coded against the core: the core data are taken to be damaged, so the output after it that depends on the core's state is left out too, as after a failed container check.
- **A unit whose band CRC fails:** written and left out of the measurements as "checksum failed", itself alone, since the band CRC does not cover the core.
- **A unit whose container check fails:** the same, and also the output after it that depends on the core's state, by the two rules above.

## What "lossless" and "verified" say

- **Output:** declared lossless (`IsLossy` false), with the source resolution and storage width of the sets. The measurement line loses "(lossy stream)".
- **`IsLossless`** and "Coding: lossless coding" do not change: they describe the coding.
- **Verified:** never "yes" for a stream with a flag 0. The core's coded data have no checksum that is compared (HCRC is not to be applied, 5.4.2), and the format has none over decoded audio.
  - `CoversAllAudio` is false, and `PartialReason` says: "the lossless channels are built on the DTS core, whose data no checksum covers".
  - "No" where a CRC fails, as in step 1. "Unknown" otherwise.
- **The basis of the arithmetic** is stated on the format's page: the integer core is not in the specification; it was found by comparison with FFmpeg and gives its samples in the files compared. The reports do not repeat it for each file.

## Work units

First figures, to be set from `DecoderWorkTests`:

| Work | Units |
| --- | --- |
| each lossless channel | step 1's |
| each core channel, per core sample, 32 subbands | 5 for the subband samples and the prediction, 48 for the filter bank |
| the same with 64 subbands, per core sample | 5 and 112 |
| the LFE channel, per core sample | 8, and 4 at twice the frequency |
| adding the core, per sample | 2 |
| the reversal, per sample and pair of channels | 2 |

- A unit whose lossless frame is unreadable is charged for its core.
- **`WorkPerInputByte`:** 9,216, the core decoder's, in place of step 1's 2,048. A 5.1 core at 53 units a sample, its LFE channel and 8 lossless channels cost about 450 units a sample, 230,000 for 512 samples. The smallest core frame has 96 bytes, which alone gives about 2,400 a byte.
- Memory: two histories of 16 slots of 32 or 64 integers per channel, and the planes of the session.

## Findings

| Finding | Severity | When |
| --- | --- | --- |
| `dts.lossless-not-decoded` (step 1) | info | the conditions of [Refused](#refused) |
| `dts.lossless-inconsistent` (exists) | as now | also a scale code whose index is below 40, which has no entry in InvDmixTable |

## Check values

For an implementation without FFmpeg. Each hash is the SHA-256 of the integers as 32-bit little endian.

**Tables**

| Table | SHA-256 |
| --- | --- |
| D.8, FILTS 1, 512 taps, exceptions included | `11d8c2259b564f0084f3e530bad18b6d908a92aedfacb8879493a2bd2335bb11` |
| D.8, FILTS 0, 512 taps, exceptions included | `c0409159fbebc772abf0708151f1451a48a56658d8319cd4d0203f7c7bc5ee47` |
| D.9, 1,024 taps | `04c118b89c9f233537d40d15028daf12d1368730a795b4bf66afdb0262db42e2` |
| LFE, 512 taps | `ab12a0b2df2b222c9a229f0e25f700d5bea67c40529547aca72dabe816465b22` |
| joint factors, 129 | `2f0905aa99e7f414115081eeb0aeee86d5ddc495c0ca33fee0d434464d3a0940` |

**Filter banks.** Input: 64 slots of 32 subbands, slot by slot and subband by subband, from a generator: s starts at 1; for each value s = (s * 1103515245 + 12345) mod 2^31, value = ((s >> 8) mod (2r + 1)) - r. The histories start at 0. The first values are 50619, -25788, 9135, -16042 for r = 60,000. With r = 480,000 the rule for loud slots applies.

| Path | r | Samples 0 to 3 of slot 20 | SHA-256 of all samples |
| --- | --- | --- | --- |
| 32, FILTS 1 | 60,000 | 70096, -48620, 73237, 161960 | `cec4a2322df4c1d3694fab43b228eb5ddccf35f72596d6515a26d78e49ddd9b3` |
| 32, FILTS 0 | 60,000 | 91475, -65599, 98290, 146162 | `a7595191552f2a88f3e65fcd879d5eb7139080059d91c8b02dcdfb6ddd9e657c` |
| 64 | 60,000 | 35338, 117554, 17136, -112728 | `a8bb8c3d5ebe3c2ef51b3e78b4ebedbcda0ef5728ff168ce55a59048a2a7b949` |
| 32, FILTS 1 | 480,000 | -2559856, 1876133, -594948, -2271398 | `80d904c9f15e8145f2c3d5b4cca0459f7e66d1e2a4c927a671c53ea90164a3ae` |
| 32, FILTS 0 | 480,000 | -2354630, 1839141, -846882, -2157131 | `d8aea8e6c70544e58cd316aeb9b14e423b1dbc7f8d5eac5f529a9c92bc519d51` |
| 64 | 480,000 | -2453492, -1556487, 989248, 1970223 | `1535cf4eed915175cff45d3f5b4fc103fdb17efeab293618242b6dc5afb09f90` |

**LFE channel.** 64 decimated values from the same generator with r = 127, scale factor 2512. The first samples after step 2 are 615, -5101, 1231, -4573; outputs 640 to 643 are 8954, 9015, 9079, 9140; all outputs have the hash `fd1f87465460f07fe111e36eee289ee0573849d84b673e3e0178277f82df0e92`.

These values come from the experiment's model, whose samples were compared with FFmpeg's on other streams. A second implementation, written from this document alone, gives all of them.

## Test plan

### Hand-built streams

- **Encoder:** step 1's `dts_xll_encoder.py` gains a core. The core frames come from `dts_coded.py`. The residual needs the integer core, so the scripts get their own in Python (`dts_integer_core.py`), written from this design and sharing nothing with the C# code.
- **Two witnesses:** the source samples, which the lossless output must equal, and FFmpeg's output. The script asserts both when it makes a fixture; the manifest carries the MD5 of the samples.
- **A second kind,** with residuals of 0: the output is the core itself, so an error in the scripts' own core cannot cancel.
- **Fixtures built** (`tests/fixtures/dts/xll-coded/`): stereo of 24 and 16 bits, 5.1, 7.1 with an embedded downmix, a core past 24 bits, units with damaged headers, a core with subband prediction, joint intensity coding and frames with HFLAG 0 at 48 and 96 kHz (also in MP4), and streams the decoder refuses.
- **Fixtures planned:** the core alone for each ABITS, RATE 31, ADJ, transients, both FILTS, loud slots and clipping (`crosscheck_dts_core.py` covers random frames); an LFE channel at 96 kHz; AMODE 0, 2, 8 and 9 and mixed residual flags; 20 bits, 14 in 16 and least significant parts beside a core; the tie of [the table above](#where-ffmpeg-and-c9-differ) and three sets; one stream for each line of [Refused](#refused) (`DtsLosslessSupportTests` covers the conditions).

### Unit tests

- The [check values](#check-values), and the core of committed fixtures against FFmpeg's samples (`DtsIntegerCoreTests`).
- The rules after a loss (`MeasuredBoundTests`): lost units, a damaged core header, a failed container check and a cut start, with the number of samples left out.
- `DecoderWorkTests`: 7.1 with silence, and streams with a 5.1 core.
- Planned there: prediction in every subband and 96 kHz.
- `DecoderDeterminismTests` does not apply (no floating point in the kernels), but the hashes above run on every platform and in the NativeAOT build.

### Real files, private

- `check_dts_hd_samples.py` compares the real files with FFmpeg bit for bit, from the first sample to the last whole frame.
- Planned: cuts of each, for the rule after a loss.
- Neither the files nor their samples enter a repository.

### CI

- `crosscheck_dts_pcm.py` holds the new fixtures to `exact` against FFmpeg 8.0.1.
- Named differences: the first unit of the downmix fixtures, the units with a damaged lossless frame, refused streams.
- The float decoder's hashes and goldens stay as they are.
- `crosscheck_dts_core.py` compares the integer core with FFmpeg on random frames in the `dts-crosscheck` job, from the first pull request on.

## Pull requests

After step 1's third pull request. Lines without fixtures and goldens.

1. **The integer core** (decoder 550, tests 350, scripts 500). `CoreTables`, `IntegerSynthesis`, `IntegerCore`, the generated tables with D.9 and D.11, `measure_dts_core.py`, the scripts' own core, the lent index of the joint factor. Nothing uses the core yet but tests.
2. **Core and residual** (parser 250, decoder 250, host 40, tests 400, scripts 300). Feeding, `AddCore`, channel mapping, the new refusals, state and loss, verification, work units, findings, the [format's page](../formats/dts.md), the article. The 16-bit and the 96 kHz file become exact. This changes what a stream with a core reports, so its goldens move.
3. **The downmix reversal** (parser 100, decoder 200, tests 250, scripts 150). The reversal and its fixtures. The 7.1 file becomes exact.

## Decisions of the lead

The lead followed the design's recommendation in all five questions (2026-12-31).

1. **Sum/difference and AMODE 3 beside XLL.** FFmpeg takes the coded channels as they are, without undoing the sum and difference. That is its behavior in hand-built streams; no real file has it, and an encoder may well have meant the opposite.
   - (a) refuse; (b) follow FFmpeg.
   - **Decided: (a).** A wrong reading gives loud wrong audio under the word "lossless". A real file would settle it in minutes.
2. **Cores with XCh (6.1).** FFmpeg decodes them beside XLL with the same arithmetic, the sixth channel included, exact in every sample. It does not undo the matrix of the center surround (PCMR's flag) there. The parser did not read XCh's subframes when this was decided.
   - (a) refuse now and add it with the XCh decoder; (b) read XCh in step 2.
   - **Decided: (a).** XCh is an item of the plan by itself, and its subframes are the core's. XXCH, XBR and X96 with data were not tried.
   - **Built after the XCh decoder:** the integer core decodes the center surround as one more primary channel, the matrix is not undone beside the lossless part, and the real 6.1 file ("Master Audio 6.1 24bit.dts", `dts-hd-samples.json`) matches FFmpeg in every sample of its seven channels but for the frame it is cut in.
3. **Three sets with embedded downmixes.** Most of the arithmetic is [known](#three-sets).
   - (a) refuse; (b) build it once the script encoder shows FFmpeg to be exact with residuals other than 0.
   - **Decided: (a)** for the first version, with (b) as a follow-up where pull request 3 finds it cheap. No real file is known.
   - **Built since** ([Three sets](#three-sets)): the dcadec samples hold a file with three sets.
4. **A frame whose lossless part is damaged.** (a) lost, as above; (b) write the core's samples, as FFmpeg does, and leave them out of the measurements.
   - **Decided: (a),** the project's rule for lossless formats, and step 1's decision 1.
5. **Overflow.** (a) write and report, as above; (b) refuse the frame.
   - **Decided: (a).** The difference concerns samples that are clipped many times over.
   - Since then the filter banks' arithmetic was found for every slot ([Overflow](#overflow)); the finding is left for scaled cores.

## Not verified

- Any decoder other than FFmpeg, and any version of it other than 8.0.1.
- That real encoders use this arithmetic in the cases the three files do not have: FILTS 1, RATE 31, ADJ, joint intensity coding, prediction on vectors, and an LFE channel at 96 kHz are backed by hand-built streams only.
- Dynamic range coefficients in the core frame.
- XXCH, XBR and X96 with data beside XLL. A silent X96 changes nothing.
- Scaled cores beyond 24 bits.
- Core rates other than 44.1 and 48 kHz. The arithmetic does not depend on the rate.
- An embedded downmix over a first set with least significant parts and more than one channel order in hand-built streams; the 7.1 file has both.
- A core frame of another length than the lossless frame.
- The LFE channel's history across frames of 256 samples, or where a frame is longer than every frame before it: there FFmpeg's output differs from the history of 7 samples above, and where a frame is longer than every frame before it FFmpeg also loses the prediction history (HFLAG 1), apparently a matter of its buffers. Real streams have one frame length.
