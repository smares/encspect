# Windows Media Audio Professional: decoding supplement

**Status:** written on 2026-11-27 by a Claude agent (Opus) that read FFmpeg 6.1.1's LGPL WMA Professional decoder and the library code it calls for the reconstruction (listed under [Sources](#sources)), and checked this text against ffmpeg as a black box, against Microsoft-encoded files and against the signals they were encoded from. It contains no code. Whoever implements the decoder must not read FFmpeg's `wmaprodec.c`, `wmaprodata.h`, `wma.c`, `sinewin_tablegen.h`, `libavutil/tx*` or `float_dsp.c`, nor any other FFmpeg source or copy, nor the files and folders [Implementer's sources](#implementers-sources) marks as not safe; FFmpeg serves only as a black-box cross-check, and Microsoft's decoder is the reference (item 6 of 0.5 in [plan.md](../plan.md#05-aac-and-wma)).

This is the clean-room supplement that decision 12 of [lossy-decoders.md](lossy-decoders.md#decisions) asks for. It continues [wma-pro-format.md](wma-pro-format.md), which describes the syntax down to the end of each subframe's coefficient codes, and uses its conventions and terms (C, F, M, m, L, B, W, subframe, channel group, scale factor band, the trims). It describes how a decoder turns the values that syntax reads into PCM:

- the coefficient values and the channel transforms of a channel group;
- the scale factors, their carrying over between subframe sizes, and the dequantization;
- the inverse transform, the windows and the overlap of subframes of different sizes;
- the output of a frame and of a stream, its start and end, and what a lost frame takes with it;
- the arithmetic that gives a deterministic decoder, and the cost in work units.

It states FFmpeg's arithmetic as the rule where nothing contradicts it. No run of Microsoft's decoder has written PCM of a Professional stream yet (see [What Microsoft's output showed](#what-microsofts-output-showed)); its sample counts, and the signals the files were encoded from, agree with the output this text describes. The places where FFmpeg's choice may not be Microsoft's are listed under [Points to settle](#points-to-settle-against-microsofts-decoder).

## Sources

**Read (FFmpeg 6.1.1, the release `scripts/fixtures/ffmpeg_sources.py` pins, archive SHA-256 `8684f4b0…`; the files outside its `FILES` list were taken from the same archive):**

- `libavcodec/wmaprodec.c`: the scale factors and their carrying over, the channel transforms and their matrices, the dequantization, the inverse transform's scale, the windowing and overlap, the frame output, the trims, and the state kept across frames and losses.
- `libavcodec/wmaprodata.h`: the critical band frequencies and the default channel transform matrices (tables).
- `libavcodec/wma.c`: the large value and the run-level loop the coefficients share with versions 1 and 2 (how a value is placed).
- `libavutil/tx_template.c`: the definition and scale of the inverse transform (the reference inverse, the half-length output and where the scale enters).
- `libavutil/float_dsp.c`: the portable versions of the windowing and scaling helpers.
- `libavcodec/sinewin_tablegen.h`: the sine window.
- `libavutil/ffmath.h`: the power of ten.
- `libavcodec/vlc.c`: only to rebuild the codes from their lengths in the throwaway decoder below.

**Test files:**

- The 11 Microsoft-encoded fixtures `tests/fixtures/asf/external-windows-wma10pro-*.wma` ([wma-pro-format.md](wma-pro-format.md#sources)): stereo at 44.1 kHz (16 and 24 bits, 64 to 384 kbit/s and quality 10 to 98) and 5.1 at 48 kHz.
- The 72 Professional files of the private sample kit, all by Windows Media Encoder 9 (9.0.0.2980 on Windows XP SP3): stereo at 44.1 and 48 kHz and 5.1 at 44.1 and 48 kHz, 16 and 24 bits, 128 to 768 kbit/s, constant, two-pass constant, peak-constrained variable, bitrate-based variable and quality-based variable bitrates. 64 of them are encoded at their source's rate and channel count, from the kit's `sources`; the other 8 are 5.1 at 44.1 kHz from a 48 kHz source.
- Six public files of [wma-pro-format.md](wma-pro-format.md#sources), checked against the hashes listed there: `8_Channel_ID.wma` (8 channels), `latin_192_mulitchannel.wma` (5.1, WMFSDKVersion 9), `Classical_48_24_6_Q25_2_3.wma` (F = 512, M = 4), `Classical_96_24_2_Q75_2_3.wma` and `Classical_96_24_6_Q75_2_13.wma` (96 kHz, F = 1,024 and 4,096), and `classical_16_16_1_8000_off_0_off_1_29.wma` (16 kHz mono, F = 512).

**How the text was checked:**

- The author wrote a throwaway decoder from this description (Python, in the session's scratch folder, not committed: it was written by someone who read FFmpeg and must not reach the implementer). It reads the syntax by [wma-pro-format.md](wma-pro-format.md) and rebuilds the PCM by the rules below, in double precision, with the full-length inverse transform and the boundary windows of [Windows and overlap](#windows-and-overlap).
- **Against ffmpeg 6.1.1:** on all 11 fixtures, all 72 kit files and the six public files, with FFmpeg's output rule ([The output of a stream](#the-output-of-a-stream)), it gives ffmpeg's sample count and its samples to within 2.7 × 10⁻⁷ of full scale, the rounding of single precision.
- **Against the signals the files were encoded from:** with Microsoft's output rule, the output has the source's length, lag 0 and the source's polarity in all 11 fixtures (against `wma_signals.py`) and the 64 kit files encoded at their source's rate (against the kit's `sources`). Its gain against the source is within 2% of 1 in the fixtures and, in the kit, at 192 kbit/s and above and at quality 75 and above; the encodes at lower settings, which leave out more of the signal, give 0.67 to 0.99. The low-frequency channel of the fixtures decodes to near silence: their source's tone on that channel is 495 Hz, which Microsoft's encoder does not code there.
- **What the files cover:** subframes of every size from 2,048 down to 128 samples at 44.1 and 48 kHz, scale factors carried over from smaller and from larger subframes, stereo pairs with the transform on in all bands and in some, pairs of a multichannel stream, matrices sent as angles for groups of three, four and five channels, groups of six with the default matrix (`Classical_96_24_6_Q75_2_13.wma`), bands of a multichannel group with the transform off, quantization step modifiers, 8 channels, the low-frequency channel, and frames of 512, 1,024, 2,048 and 4,096 samples.
- **Not covered by any file:** default matrices for three to five channels, a channel whose scale factors are kept with no set sent in the frame ([Scale factors kept from an earlier frame](#scale-factors-kept-from-an-earlier-frame)), a run past the subframe's end, a postprocessing transform and a dynamic range gain other than 0.
- **Microsoft's decoder** has written PCM only of versions 1 and 2 so far (runs 45947146147 and 45979958270 of `windows-wma-decode.yml`); its sample counts of the Professional fixtures, variants and public files are those of [wma-pro-format.md](wma-pro-format.md#what-microsofts-decoder-outputs).

## Conventions

Those of [wma-pro-format.md](wma-pro-format.md#conventions), and:

- k is the size index of the current subframe and L = F >> k its length; lines are numbered x = 0 to L − 1. The subframe starts at sample P of its frame (the sum of the channel's earlier subframes in the frame).
- e_k is the edge list of size index k: band b covers lines e_k(b) to e_k(b + 1) − 1 ([Derived values and checks](wma-pro-format.md#derived-values-and-checks)); n_k is its band count.
- c(x) is the coded value of line x of a channel, an integer; c'(x) the value after the channel transform; X(x) the dequantized value.
- 10^(v/20), the sines, cosines and roots are the real functions; [Precision](#precision) says where FFmpeg rounds, [Determinism](#determinism) what this project's decoder does.

## Decoder state

| State | Per | Initial value | Changed by |
| --- | --- | --- | --- |
| overlap: what the channel's last subframe adds after the frame's output, F/2 values in FFmpeg's form (the values before its falling window, then the second half of its transform output, unwindowed) | channel | all 0 | every subframe that holds the channel |
| the length of the channel's last subframe | channel | F | every subframe that holds the channel |
| the last scale factor set sent, its size index and its scale factor step | channel | none | every subframe in which the channel's set is sent |
| whether the channel has sent a set in the current frame | channel | no | reset at every frame's start |

- Nothing else crosses frames. The quantization step, its modifiers, the channel groups and their matrices are read anew in every subframe.
- The scale factors cross frames only in the case of [Scale factors kept from an earlier frame](#scale-factors-kept-from-an-earlier-frame), which no file has.

## Coefficient values

Every line of a channel that sends coefficients gets an integer c(x), 0 where nothing was coded:

- **Vector codes** place their values (0 to 15 from the 4- and 2-value codes, the symbol of a 1-value code, and that symbol plus a large value where it is 100) from line 0 on, each with its sign bit where it is not 0.
- **Run-level codes** place the level of the code's table, or a large value after an escape, at the position the run gives, with its sign bit.
- A value can reach 100 + 2^31 − 1 (a 1-value code of 100 with a 31-bit large value), so it needs more than 32 signed bits; FFmpeg stores every value as a single-precision float, which rounds values above 2^24.
- **A run past the end** (p beyond L, a damaged code by [Coefficient codes](wma-pro-format.md#coefficient-codes)): FFmpeg writes the value at position p modulo L, before it notices the overflow, so the damaged code changes a low line. This text places nothing for a code whose position is L or beyond.
- A channel of the subframe that sends no coefficients, or whose codes would start at or after the frame's end, has all lines 0.

## Channel transforms

Applied first, to the integer values c(x) of each channel group whose transform is on, before any scaling. Each group's members are its channels in channel order, a_1 to a_n their values at one line; the transform gives the members' new values a'_1 to a'_n:

- a'_j = Σ_i T(j, i) × a_i, for j and i from 1 to n, with T the group's n × n matrix: row j is output member j, column i input member i.
- It applies to every line of each band whose transform flag is on; bands with the flag off are left as they are, but see the stereo rule below.
- A channel of the group that sends no coefficients takes part with its zeros, and receives the mixed values like any other member.

### Pairs

- **In a stereo stream** (C = 2): T = [[1, −1], [1, 1]]. The first channel (left) becomes a_1 − a_2 and the second (right) a_1 + a_2. There is no factor 1/2 or 1/√2: with this matrix the decoded level is the source's (gain 1.0000 against the source at 256 kbit/s and above).
- **Stereo bands with the transform off:** in a stereo stream, where the pair's transform is on but a band's flag is off, both channels' values of that band are multiplied by 181/128 (1.4140625). A pair whose transform is off has no such factor. See item 1 of [Points to settle](#points-to-settle-against-microsofts-decoder).
- **In a stream of more than two channels:** T = [[q, −q], [q, q]] with q = 181/256 (0.70703125), and nothing is done in bands with the flag off.

### Matrices sent as angles

For a group of n > 2 members whose matrix is sent ([Channel transform](wma-pro-format.md#channel-transform)): the n(n − 1)/2 angle values r (6 bits each) come first, then n sign bits.

1. Start with the diagonal matrix whose entry (j, j) is +1 where member j's sign bit is 1 and −1 where it is 0; all other entries are 0.
2. For i = 1 to n − 1, and within it for x = 0 to i − 1 (rows counted from 0), take the angle value r of index i(i − 1)/2 + x, θ = r × π / 64, s = sin θ and c = cos θ, and for every column y = 0 to i replace the pair of entries (x, y) and (i, y) by s × T(x, y) − c × T(i, y) and c × T(x, y) + s × T(i, y), both from the values before this replacement.
3. The result is T. Each step rotates rows x and i, so T is orthogonal up to rounding.

- θ runs from 0 to 63 × π / 64. FFmpeg takes s and c from a table S(i) = sin(i × π / 64) for i = 0 to 32: for r below 32, s = S(r) and c = S(32 − r); from 32 on, s = S(64 − r) and c = −S(r − 32). These are sin θ and cos θ.
- The steps run in the order above; each uses the rows as the steps before it left them.

### Default matrices

For a group of n > 2 members whose transform is on with the matrix not sent, T is a fixed matrix for n = 3 to 6. Its entries are multiples of 1/256; the table gives them times 256, row by row (output member j), the columns in member order:

| n | Rows of 256 × T |
| --- | --- |
| 3 | (148, 181, 105), (148, −181, 105), (148, 0, −209) |
| 4 | (128, 167, 128, 69), (128, 69, −128, −167), (128, −69, −128, 167), (128, −167, 128, −69) |
| 5 | (114, 154, 131, 95, 50), (114, 95, −50, −154, −131), (114, 0, −162, 0, 162), (114, −95, −50, 154, −131), (114, −154, 131, −95, 50) |
| 6 | (105, 143, 128, 105, 74, 38), (105, 105, 0, −105, −148, −105), (105, 38, −128, −105, 74, 143), (105, −38, −128, 105, 74, −143), (105, −105, 0, 105, −148, 105), (105, −143, 128, −105, 74, −38) |

- They are 8-bit roundings of orthonormal cosine bases: the first column is the members' sum (148/256 ≈ 1/√3 for n = 3).
- These are format data: the array `default_decorrelation_matrices` of `libavcodec/wmaprodata.h`, 91 values, whose entries for n = 3 to 6 start at offsets 5, 14, 30 and 55 (offset 0 holds 1 for n = 1, offsets 1 to 4 the pair, which the rule above replaces). FFmpeg's table writes each value with six decimals (0.707031 for 181/256), so its single-precision values differ from k/256 by up to 4 × 10⁻⁷; see item 4 of [Points to settle](#points-to-settle-against-microsofts-decoder).
- **More than six members** with the matrix not sent: FFmpeg has no matrix, asks for a sample and keeps whatever matrix that group's slot held from an earlier subframe. This text treats the subframe's frame as one the decoder cannot decode (a gap, [Errors, gaps and withheld output](#errors-gaps-and-withheld-output)). No file has such a group.

## Scale factors

### The set a subframe uses

For each channel of a subframe in which at least one channel sends coefficients (the syntax reads scale factors for every channel there), the channel's set for this subframe, n_k values s(b):

- **A new set** (the channel's first set in this frame, [Scale factors](wma-pro-format.md#scale-factors) step 2): the values read. Its scale factor step is the one read with it.
- **Differences** (step 3): the channel's last sent set carried over to size k (below), plus the levels the codes add to their bands.
- **Not sent** (step 4): the channel's last sent set carried over to size k.
- After a new set or differences, this subframe's set (at size k, with the differences added) becomes the channel's last sent set, with size index k. The scale factor step is that of the last new set.
- A set that is not sent leaves the last sent set as it was: a later subframe carries it over again from its own size, never from the carried-over copy.
- In a subframe in which no channel sends coefficients nothing is read, and the channels' sets are not touched.

### Carrying a set over to another size

The last sent set has size index k_s. Band b of size k takes the value of band v of size k_s, where v is the band of size k_s that holds the middle of band b, by the map of [Derived values and checks](wma-pro-format.md#derived-values-and-checks):

- the middle is floor(((e_k(b) + e_k(b + 1) − 1) × 2^k) / 2), in samples of a whole frame;
- v is the first band of size k_s whose upper edge times 2^(k_s) is at least that middle.

Where k_s = k the map is the identity. Both directions occur in every file: sets of shorter subframes used in longer ones and the reverse.

### Scale factors kept from an earlier frame

A channel whose first subframes in a frame lie in subframes where no channel sends coefficients has sent no set in this frame when it reaches a subframe that codes; there its flag bit may say "not sent".

- **FFmpeg** then uses the contents of the second of its two buffers for the channel, which hold an older set or an older carried-over copy, with no carrying over to the current size.
- **This text:** the channel's last sent set from any earlier frame, carried over to size k, with its scale factor step, as for "not sent" above. A channel that has never sent a set uses 0 in every band, so all its bands take E(b) = Q ([Dequantization](#dequantization)).
- No file has the case (counted in all 89 files above). See item 6 of [Points to settle](#points-to-settle-against-microsofts-decoder).

## Dequantization

For each channel of a subframe in which at least one channel sends coefficients, with Q the channel's quantization step (the subframe's step plus the channel's modifier, [Quantization step](wma-pro-format.md#quantization-step)), S the channel's largest scale factor in this subframe's set, and t its scale factor step:

- the exponent of band b is E(b) = Q − (S − s(b)) × t, an integer;
- X(x) = c'(x) × 10^(E(b) / 20) for every line x of band b.

Notes:

- The largest scale factor S is taken over the n_k values of this subframe's set, after any carrying over and differences.
- Q may be negative; E(b) is then negative too.
- Observed ranges: E(b) from −12 to 194 in the fixtures (Q from 18 to 194, scale factors from 1 to 84), and from −35 to 202 over the fixtures, the kit and three of the public files (`8_Channel_ID.wma`, `latin_192_mulitchannel.wma` and the 16 kHz file). The quantization step's start value grows with B (90 for 16 bits, 135 for 24), which keeps the output at the same scale for every B (see [Inverse transform](#inverse-transform)).
- **The low-frequency channel** is dequantized like any other. FFmpeg 6.1.1 prepares to zero its lines from a cutoff of clamp(floor((440 × L + 3 × floor(rate / 2) − 1) / rate), 4, L) on (about 220 Hz), but writes every line again afterwards, so nothing is zeroed.
  - In the fixtures, the kit's 5.1 files and three of the four public files with the channel, its lines from that cutoff on are all 0 after the channel transform, so the cutoff changes nothing.
  - In `Classical_96_24_6_Q75_2_13.wma`, whose groups of six use the default matrix, they are not 0 in 35,271 of the channel's 35,272 subframes: the matrix's 8-bit entries leak the other channels into it. Over its first 400 frames that part is 44 dB below the channel's level, at most 0.009 of full scale. See item 7 of [Points to settle](#points-to-settle-against-microsofts-decoder).

## Inverse transform

The L lines X(0) to X(L − 1) of a channel's subframe give 2L outputs:

y(n) = −(2 / L) × 2^−(B − 1) × Σ_{q=0}^{L−1} X(q) × cos(π / L × (n + 1/2 + L/2) × (q + 1/2)), for n = 0 to 2L − 1.

- B is the sample size of the codec data (bytes 0 and 1). The factor 2^−(B − 1) puts the output on the scale where full scale is 1.0, and together with the quantization step's start value of (90 × B) >> 4 it makes the decoded level independent of B: the 16- and 24-bit encodes of a source decode to the same level.
- 2 / L and 2^−(B − 1) are powers of two.
- The sign is part of the rule: with it, the output has the polarity of the encoder's input (lag 0 and positive gain against every source above).
- The outputs have the symmetries of a full-length inverse transform: y(n) = −y(L − 1 − n) and y(2L − 1 − n) = y(L + n) for n < L/2. So the middle half, y(L/2) to y(3L/2 − 1), determines the rest; FFmpeg computes only that half (its "half" inverse transform returns the middle half with the sign above).
- A channel whose lines are all 0 after the channel transform has y = 0, and a decoder may skip the transform for it. FFmpeg skips it for a subframe in which no channel sends coefficients.

## Lossless subframes

A [lossless subframe](wma-pro-format.md#lossless-subframes) holds the folded samples of its block, so there is no dequantization, channel transform or transform: the output of the inverse MDCT of the block is their mirroring alone (the lines that would give them are their DCT-IV, and the DCT-IV is its own inverse up to L / 2). With u the samples and n = L, y[i] = −2^(1−B) × u[i + n/2] for i < n/2, −2^(1−B) × (−u[3n/2 − 1 − i]) for n/2 ≤ i < 3n/2 and −2^(1−B) × (−u[i − 3n/2]) above; windows and overlap follow as for any subframe. The integers are below 2^24, so the floats are exact. The work charged is 2 units per sample and channel besides the overlap's.

## Windows and overlap

Each channel's subframes follow one another without gaps, also from one frame to the next. Subframe j of a channel (length L_j, starting at stream sample A_j = frame index × F + P) places its 2L_j outputs from position A_j + F/2 − L_j/2 on. Positions are those of the timeline of [The output of a stream](#the-output-of-a-stream), which starts F/2 before the first frame's first sample: stream sample A is at position A + F/2.

At each boundary between two consecutive subframes of a channel, the earlier one of length L_a and the later one of length L_b, the overlap uses the window of the shorter one, w = min(L_a, L_b), centered on the boundary:

- The rising window of length w is r(i) = sin((i + 1/2) × π / (2w)), i = 0 to w − 1 (the rising half of a sine window of 2w).
- With the boundary at position β, the overlap covers β − w/2 to β + w/2 − 1; position β − w/2 + i takes y_a(3L_a/2 − w/2 + i) × r(w − 1 − i) + y_b(L_b/2 − w/2 + i) × r(i).
- Before the overlap, from β − L_a/2 on, the earlier subframe's outputs are taken whole (factor 1) and the later subframe contributes nothing; after it, to β + L_b/2 − 1, the later subframe's outputs are taken whole and the earlier contributes nothing.

In other words, each subframe's output is multiplied by a window that is 0, then rises over the overlap with the subframe before, is 1, falls over the overlap with the subframe after, and is 0 again:

| Part of y (i counted from 0 within the half) | Factor |
| --- | --- |
| first half, i < d_a, with d_a = (L − min(L_p, L))/2 | 0 |
| first half, d_a ≤ i < d_a + min(L_p, L) | r(i − d_a), the rising window of length min(L_p, L) |
| first half, from d_a + min(L_p, L) on | 1 |
| second half, i < d_b, with d_b = (L − min(L, L_n))/2 | 1 |
| second half, d_b ≤ i < d_b + min(L, L_n) | r(min(L, L_n) − 1 − (i − d_b)), the falling window of length min(L, L_n) |
| second half, from d_b + min(L, L_n) on | 0 |

Here L_p and L_n are the lengths of the channel's subframes before and after. The outputs of all subframes are added.

- The squares of the two windows that overlap add to 1, and with the symmetries above, the aliasing of the two transforms cancels.
- **The first subframe of a stream** has L_p = F and a previous output of 0, so it starts with its own rising window from F/2 − L_1/2 on, where L_1 is its length: the positions before are 0.
- **A subframe in which the channel sends no coefficients,** and every channel of a subframe in which none does, goes through this with y = 0: it completes the previous subframe's falling window and contributes nothing itself.
- **The next subframe's length is not known when a subframe is decoded:** it may belong to the next frame. So a decoder keeps the second half of each subframe's output unwindowed and applies the falling window when the next subframe arrives, at the boundary's w. FFmpeg does this with its half-length outputs: it keeps the middle half of each transform and combines the two halves at each boundary in one step that uses the symmetries of y.

## The output of a frame

- After all subframes of frame i, the stream positions i × F to (i + 1) × F − 1 of the timeline are complete: the last boundary of every channel lies at position (i + 1) × F + F/2, and its overlap reaches back at most F/2.
- These F values per channel are the frame's output; a decoder writes them as the unit's output at positions i × F (the frame's position at the coded stage, as for versions 1 and 2).
- In FFmpeg's terms the output buffer holds F + F/2 values per channel: the frame's output is its first F values, and the last F/2 (the second half of each channel's last subframe, unwindowed) move to its start for the next frame.

## The output of a stream

The timeline starts at position 0, F/2 samples before the first frame's first sample. Every frame's output is its F positions on it; after the last frame, the positions N × F to N × F + (F − L_last)/2 − 1 are complete too (the values before the last subframe's falling window), where N is the number of frames and L_last the largest, over the channels, of the length of the channel's last subframe.

**Microsoft's output** is the stream's "Samples" by the rule of [What Microsoft's decoder outputs](wma-pro-format.md#what-microsofts-decoder-outputs): the timeline from the start cut to E less the end cut, with E = N × F + (F − L_last)/2.

- The start cut is the first frame's start trim where its flag is set, counted from position 0. The trim of F that Microsoft's encoders write makes the output start at the first frame's sample F/2.
- Without the flag, the cut is F/2 + L_first/2: the output starts where the first subframe's rising window ends.
- The end cut is the last frame's end trim, at most the output of the last frame as that section defines it.
- So a decoder writes, after the last frame, a last unit of (F − L_last)/2 positions from N × F on, as the decoder of versions 1 and 2 writes the part of its last block's overlap that no block changes.
- Checked: with this rule the output has the source's length and is aligned with it at lag 0 in the 11 fixtures and the 64 kit files of [Sources](#sources).

**FFmpeg's output** differs:

- It does not output the first frame decoded: its first output is the second frame's, positions F to 2F − 1. The start trim of the first frame (F in the files) is used up on that frame. So with the start trim of F, FFmpeg and Microsoft start at the same position.
- Without a start trim, FFmpeg starts at position F, Microsoft at F/2 + L_first/2.
- It applies each frame's trims to that frame's own F values, and outputs nothing after the last frame. So it ends at N × F less the last frame's end trim, (F − L_last)/2 positions before Microsoft's end where the last subframe is shorter than F: 512 fewer in the nine stereo fixtures.
- The values are the same where both output a position.

The output can exceed full scale (1.17 in `latin_192_mulitchannel.wma`, 1.03 in a kit file); nothing clips it.

## Errors, gaps and withheld output

### What FFmpeg does

- A frame that fails ([Sequence numbers, errors and loss](wma-pro-format.md#sequence-numbers-errors-and-loss)) outputs nothing, and FFmpeg does not reset its state: the subframes decoded before the failure stay in the overlap buffer with their lengths, the frame's output is not moved on, and the next frame overlaps with what is there.
- A loss of packets resets nothing either. Only a seek clears the first F values of the output buffer and starts again with the first frame skipped.

### What crosses a lost frame

This settles the WMA Professional row of "What each decoder withholds after a gap" in [lossy-decoders.md](lossy-decoders.md#withheld-output):

- **The overlap:** the first frame decoded after a gap starts each channel's first subframe (length L_1 for that channel) on a buffer that should hold the lost frame's last subframe. The lost subframe's length is lost with it.
  - A decoder that resets each channel's overlap to 0 and its last subframe's length to F at the gap, as at the start of the stream, gets the same output as an undamaged decode from position F/2 + L_1/2 of the frame's output on: there its own rising window has ended, and the undamaged decode's shorter window (w = min(L_p, L_1) ≤ L_1) has too.
  - So the first frame after a gap withholds its first F/2 + L_1/2 positions, L_1 the largest first subframe length over the channels: at most F, one frame. What follows equals an undamaged decode.
- **Scale factors:** every channel's first subframe in a frame that codes coefficients sends a new set, so no set crosses frames, except in the case of [Scale factors kept from an earlier frame](#scale-factors-kept-from-an-earlier-frame). Where that case occurs in a frame after a gap before the channel sends a set, the set may come from before the gap; the decoder withholds that subframe's window of 2L positions.
- **Nothing else crosses frames:** quantization steps, channel groups and matrices are per subframe, and the format has no noise generator.
- **A frame the decoder cannot decode** (a group of more than six channels with a default matrix) is treated like a lost frame.
- **A frame that fails its container's check** is decoded, and left out of the measurements with the first F/2 + L_1/2 positions of the frame after it, in the 32 kbit/s mode with the 9 frames after it ([measured-bound.md](measured-bound.md)).
- **Microsoft's decoder after a loss** (runs 46742264741 and 46756034959, [asf-wma.md](../formats/asf-wma.md#damaged-input-and-microsofts-decoder)): the frame that crosses into a packet after a gap is dropped and one wrong sequence number is two gaps, as FFmpeg's rules say; an invalid frame that goes on in a packet drops the whole packet (FFmpeg reads the frames that start in it); a short media object is no input; and the part of the last overlap that no subframe changes any more, (F - the longest last subframe)/2, is output before a gap as at the end of the stream. The output equals the decoder's to 6 x 10^-7 on the lost, short and overwritten files; after missing input (a lost or short media object, a changed sequence number) it resumes later by as many samples as it wrote before the gap beyond a frame boundary, (F - the longest last subframe)/2 (run 49258083908), which the decoder withholds as the first samples it would write after the gap, those the overlap already withholds not counted.

## Noise filling and other tools

- **No noise filling:** FFmpeg's decoder adds no noise and has no generator; every line a channel does not code is 0.
- **The extended header's bits** ([Extended header](wma-pro-format.md#extended-header)) code the [upper band layer](#the-layer-of-low-bitrate-files) of the low-bitrate files, which the decoder rebuilds; bits in another form are skipped and reported as not decoded (`decode.extended-header-not-decoded`). In the two 22.05 kHz files of WMFSDKVersion 11 they carry audio in another form: FFmpeg decodes `classical_22_16_2_16000_v3c_0_exclusive_0_29.wma` to silence ([Observations](wma-pro-format.md#observations-on-the-test-files)), and what they code is known only in part (the probes further below).
- **The postprocessing transform** (a C × C matrix of 4-bit entries in the frame header) and **the dynamic range gain** are read and dropped. No file sets the first or has a gain other than 0.

## Precision

What FFmpeg rounds to single precision, for a cross-check that aims at its last bits (the throwaway decoder computed in double and met FFmpeg within 2.7 × 10⁻⁷):

- every coefficient value (as a float, exact up to 2^24);
- the channel transforms in single precision: the sine table of the angles (sin(i × π / 64) rounded to single), each rotation step, the sums of the matrix products, starting from 0 and adding the members in order; the default matrices as six-decimal literals; 181/128 and 181/256 are exact;
- the band multiplier: 10^(E/20) computed in double as 2^(E × log2(10) / 20), rounded to single, then multiplied by the line's value in single;
- the inverse transform in single precision by a fast algorithm, with the square root of the factor 2/L × 2^−(B − 1) in each of its two twiddle passes (its rounding depends on the build: x86 and ARM codelets differ);
- the window: sin((i + 1/2) × π / (2w)) with the argument rounded to single and the sine of single precision; each output of the overlap as two products in single and their sum (or difference).

## Determinism

FFmpeg's last bits cannot be a target: its transform's rounding depends on the build, and Microsoft's decoder is a black box. The project's decoder follows the determinism rules of [CLAUDE.md](../../CLAUDE.md#architecture-rules) for lossy decoders and the single precision of [lossy-decoders.md](lossy-decoders.md) instead. Arithmetic that meets them:

- **Values:** the coefficient values as 64-bit integers (they need 33 bits), converted to single precision with rounding to nearest, ties to even.
- **Channel transforms in single precision:** the matrix of angles is built as in [Matrices sent as angles](#matrices-sent-as-angles) from a table of 33 values sin(i × π / 64) computed with `DetMath.SinCos(i, 128)`, in double precision, then rounded to 1/256 and to single; the default matrices as k/256, which are exact in single; each product rounded, the sum taken in member order, no fused multiply-add. The stereo factor 181/128 and the pair's 181/256 are exact.
- **Band multipliers:** E clamped to −128 to 384 (the files use −35 to 202), and 10^(E/20) taken from a table over that range, computed once in double with `DetMath.Exp(E × ln 10 / 20)` and rounded to single.
  - At the clamp's ends the largest value, 2^31 + 99 times 10^19.2, times the matrix entries and summed over 8,192 lines, stays far below the single-precision maximum, and a line value of 1 times 10^−6.4 and the transform's factor down to 2^−43 stays far above the subnormal range: no infinity or NaN can arise, and no subnormal from the dequantization.
  - Values outside the range do not occur in valid streams that Microsoft's encoders write; the clamp decides what a damaged or crafted stream gives.
- **The inverse transform** in single precision by any fixed algorithm whose operations depend only on L, with twiddles from `DetMath.SinCos` rounded to single. The factor 2/L × 2^−(B − 1) is a power of two, so applying it before, inside or after the transform changes no bit (no product underflows).
- **The window:** r(i) from `DetMath.SinCos(2i + 1, 8w)` (the sine of 2π(2i + 1)/(8w)), rounded to single; each overlapped output as y_a × r(w − 1 − i) + y_b × r(i), two rounded products and a rounded sum, no fused multiply-add.
- **No recursive state:** the overlap is a pure function of the last subframe, so there is nothing to flush below 1e-30 and no state that drifts.
- **Output:** planar single-precision floats at full scale 1.0, unclipped.

## Cost per sample

The weights of [Work units per format](lossy-decoders.md#work-units-per-format) apply, for each channel of each subframe:

| Stage | Units |
| --- | --- |
| output, per sample of each channel | 22 (`DecodeWork.ForSample(4)`) |
| dequantization, per line of a channel that is transformed | 2 |
| channel transform, per line of each member in a band with the transform on | n, the group's member count (2 for a pair) |
| stereo bands with the transform off, per line of each channel | 1 |
| inverse transform, per output sample of a channel that is transformed | 2 × log2(2L): 24 for L = 2,048, 16 for 128 |
| upper band layer, per line of a subframe in each channel that has one (the channel counts as transformed) | 4 |
| window and overlap, per output sample of every channel | 2 |

- A channel whose lines are all 0 after the channel transform skips the dequantization and the transform, and charges only the window: silence costs 24 units a sample.
- **Measured with this model** (estimates; the pull request times them): 40 to 51 units a sample over whole files, 52 to 54 for the frames with every channel coded in subframes of 2,048 (5.1 groups of five charge 5 per line), 24 for silent frames.
- **Per byte:** over whole files, 250 to 740 units a byte at 128 kbit/s (stereo and 5.1), 1,020 to 1,100 for stereo at quality 10 and 1,620 to 1,850 for 5.1 at quality 10 (the kit's files, a tenth of each being digital silence); the fixtures at 64 kbit/s and quality 10, 420 and 560; the 16 kHz mono public file at 8 kbit/s, 730.
- **Silence:** Windows Media Encoder 9 writes a silent frame of 2,048 samples in 36 bits (stereo) to 47 bits (5.1), about 22,000 to 50,000 units a byte. The budget's floor covers it, as it covers Vorbis's and Opus's silence: 2^35 units are about 4.5 hours of silent stereo at 44.1 kHz and 1.4 hours of silent 5.1 at 48 kHz.
- **Recommended:** 4,096 units a byte declared (**estimate**): the quality 10 files of 5.1 come within 10% of 2,048 over the whole file, so 2,048 would leave no room for quieter coded audio.

## Points to settle against Microsoft's decoder

FFmpeg's choices that the files at hand do not confirm as Microsoft's. Each is a candidate for the first PCM comparison with Microsoft's decoder.

1. **The factor 181/128 of stereo bands with the transform off.** FFmpeg scales both channels of such a band by 181/128; a pair with its transform off entirely gets no factor. Against the source, over the samples the factor changes, the error energy is 2.7% (256 kbit/s) and 3.3% (384 kbit/s) lower with it in the fixtures, and the same within 0.1% at lower rates: weak evidence for the factor. The bands concerned hold few lines with values (590 to 5,900 per stereo fixture).
2. **The end of the stream.** The (F − L_last)/2 positions after the last frame are in Microsoft's counts; their values are not compared.
3. **The start without a start trim.** Microsoft's count starts at F/2 + L_first/2 (the variants of [wma-pro-format.md](wma-pro-format.md#what-microsofts-decoder-outputs)); whether its first values are the rising window's output as this text says is not compared.
4. **The default matrices:** k/256 as this text takes them (Microsoft rounds the matrices sent as angles to 1/256, see [As built](#as-built-against-microsofts-pcm)), or FFmpeg's six-decimal values (at most 4 × 10⁻⁷ apart); and whether Microsoft's matrices for three to five channels are these (only groups of six with the default matrix occur, in one public file).
5. **The pair of a multichannel stream:** 181/256 (FFmpeg) against 1/√2, 0.01% apart.
6. **Scale factors kept from an earlier frame:** FFmpeg's older buffer against the last sent set carried over. No file has the case.
7. **The low-frequency channel's cutoff:** whether Microsoft zeroes its lines above about 220 Hz, which FFmpeg prepares and then overwrites. Only `Classical_96_24_6_Q75_2_13.wma` has values there (up to 0.009 of full scale, see [Dequantization](#dequantization)); Microsoft's PCM of that file would tell. This text follows FFmpeg and zeroes nothing.
8. **The postprocessing transform and the dynamic range gain,** which Microsoft's decoder may apply. No file uses them.

Two differences need no comparison: FFmpeg's output rule at the start and end, and its handling of damage (a run past the end, a group above six channels, the state after a failed frame), which the project's own rules set.

## What Microsoft's output showed

- **Sample counts** (runs 41252306359, 41362454853 and 41363084542, before this text): the rule of [wma-pro-format.md](wma-pro-format.md#what-microsofts-decoder-outputs), which [The output of a stream](#the-output-of-a-stream) derives from the timeline here: every position the transform has completed, from the start cut on.
- **PCM:** run 46257934870 (`ci/wma-pro-pcm-2`) wrote the Source Reader's floats of the 12 Windows files (see [As built](#as-built-against-microsofts-pcm)); the files of the sample kit and `Classical_96_24_6_Q75_2_13.wma` are not in it. Runs 45947146147 and 45979958270 wrote the version 1 and 2 files only.
- **Indirect evidence:** the description's output, cut by Microsoft's rule, matches the signals Microsoft's encoders were given in length, alignment (lag 0), polarity and level (gain within 2% of 1 at 192 kbit/s and above), in 75 files from two encoder generations (Media Foundation and the Format SDK of Windows Server 2025, and Windows Media Encoder 9). This is evidence of what the encoders intend, not of the decoder's last bits.
- **Next step:** add the Professional fixtures to the step that writes PCM and run the workflow once; the comparison then settles items 1 to 3 on the fixtures (stereo bands with the transform off, the end, and, with a variant without the start trim, the start). `Classical_96_24_6_Q75_2_13.wma`, given to the same step, would settle items 4 (for six channels) and 7.

## As built against Microsoft's PCM

The decoder of `src/Encspect.Formats.Wma/Decoding` follows this text; Microsoft's PCM of run 46257934870 against it ([development.md](../development.md#wma-professional-decoding)):

- Sample counts equal in all 12 files; ten files (eight stereo, both 5.1) within about 10^-6 (1.01 x 10^-6 at the most) over the whole file, start and end included.
- **Item 1 settled:** the factor 181/128 is Microsoft's (without it the quality 50 file differs by 3 x 10^-3).
- **Item 2 settled for the files:** the end of the stream and the end trim agree.
- **Item 5 settled:** the pair of a multichannel stream is 181/256: it occurs with signal in frame 0 of both 5.1 files, which agree to 10^-6 with it and differ by 4.3 x 10^-5 with 1/√2.
- **Found, not in this text, from Microsoft's PCM: matrices sent as angles are rounded to steps of 1/256.** The three frames of the 384 kbit/s file (0, 70 and 71) that send matrices as angles differed from Microsoft's output by up to 1.2 x 10^-3 (2.1 x 10^-3 in the quality 50 file), in the members of those groups only; with each finished matrix rounded to the nearest multiple of 1/256 (halves away from zero) both 5.1 files agree to 10^-6 over the whole file. Truncating, rounding at 1/128, 1/512 or 1/1024, rounding the sine table or each rotation step did not. FFmpeg keeps the matrix at the precision of the angles, so the two 5.1 files differ from it by up to 1.2 x 10^-3 and 2.1 x 10^-3 in those frames (the first 1,344 and the last 1,152 samples of the output); this decoder follows Microsoft's. The matrix is computed in double precision before it is rounded: single precision makes an entry of 184.4999925 / 256 an exact tie, which halves away from zero round to 185 where Microsoft's decoder has 184 (halves to even would give 184 too, so the two are not told apart) ([development.md](../development.md#where-our-samples-differ-from-microsofts), rule 5; built).
- **Items 3, 4, 6, 7 and 8 open:** no committed file or run exercises them (no start trim variant; no default matrix of three to five channels, though the rounding above makes k/256 the likely choice; no kept scale factors in a file (crafted records pin the window withheld after a gap, `WmaProDecoderTests`); the six-channel file not in the run; no postprocessing or gain).
- **The extended header, measured:** in the 64 kbit/s and quality 10 files every coded subframe has fill bits, and Microsoft's output differs from the decoder's by up to 0.4. The coded part agrees: below 10 kHz the difference is -60.5 dB of Microsoft's output in the 64 kbit/s file. The bits code content the coefficients leave out: above the coded bandwidth (10.7 to 13.2 kHz per block in these files, where Microsoft's output has content at about the level of the band below it and the decoder's has none), and in the quality 10 file also in channel subframes with a large quantization step modifier (the median relative error per channel subframe grows from 0.05% at modifier 0 to 24% at 14 to 19 and 31% from 20; the 128 kbit/s and quality 50 files have as many large modifiers and no extended header, and match). Whether the content is a replica of lower bands or noise is not determined (the log-spectrum correlation with shifted lower bands is 0.26 to 0.38). These figures are of the decoder before it rebuilt the [layer](#the-layer-of-low-bitrate-files), which skipped the bits as FFmpeg does; with the layer the two files agree with Microsoft's output to about 10^-6.

### The extended header, probed with crafted streams (2026-12-08)

`scripts/fixtures/windows/make_wma_pro_extheader_variants.py` writes copies of the 64 kbit/s file (and the quality 10 file and the public 22.05 kHz `v3c` stereo file) in which only fill bits change, so that the structure stays valid; `windows-wma-pro-variants.yml` with `exthdr` true decodes them through the Source Reader as floats (run 48177081716, 580 variants). The rule that would match Microsoft's decoder was not found within the time box; what the run settles:

- **Everything Microsoft's output has that this decoder lacks is the extended header's content.** With every fill bit set to 0 the file decodes to this decoder's output (largest difference 5.7 x 10^-7 over the 132,300 samples); with the bits as written it differs by up to 0.4. So the rest of the decoder is not in question for these files.
- **Microsoft's decoder reads the bits and rejects some values.** Of the single bit flips in the fill bits of a 2,048-sample subframe, those at bits 0, 8 to 10, 12, 15, 17, 21 to 25, 27, 28 and 30 stop its output at that frame (a short output), and in the first 128-sample subframe that has fill bits also bits 1, 11, 13, 26, 29, 34, 39, 50, 72 and 90 (and not bit 28); the other flips decode. All ones in every fill (the file of ones) stops it at the first frame. So the bits are syntax with constraints (coded values, not padding).
- **A flip's effect size separates the bits by field.** In a 2,048-sample subframe (301 fill bits) the flips of bits 31 to 41 change the output by up to 0.3 (a gain or level), those of bits 42 on by 10^-6 to 10^-4, bits 1 to 7 and 11 to 29 by 2 x 10^-5 (bit 7: 2 x 10^-3).
- **The content is a spectral layer above the coded bandwidth.** Taking the forward transform of Microsoft's output less this decoder's, per subframe (windows aligned at (k - 1) x 2,048 for frame k), the difference is zero below the bandwidth the stream codes (bin 1,045 of 2,048, 11.2 kHz, in the 64 kbit/s file) and nonzero from about bin 1,060 to 1,950. In the single-subframe frames it is sparse: values of one magnitude per band (for example +-7.5, +-1.9, +-0.95 and +-0.48 x 10^-4 in four bands, ratios of 4, 2 and 2 in the alternating even-bin pattern of the tone's leakage) and in the frames with noise bursts it is dense. It is the same in the left and right channel (correlation 0.997): it belongs to the first channel of the transform group (the channel that sends coefficients; the second sends none in any of these subframes). Against the signal the file was encoded from (`wma_signals.py`, `tones`), its 13 to 21 kHz band correlates at 0.54 at the same level (rms 0.030 against 0.032), so the layer codes the waveform coarsely, not a random fill.
- **The whole signal of the public `v3c` stereo files is in it**: every frame is one subframe of 1,024 samples of which no channel sends coefficients and 600 to 1,100 fill bits remain.
- **Round 2 (run 48179743241, every bit of one 2,048-sample subframe flipped; the flips of the first 128-sample subframe and of a `v3c` frame are in the artifact and not analyzed):**
  - The fill bits are two segments of about 126 bits (bits 49 to 169 and 172 to 300 in a subframe of 301), each with the same layout, whose flips change the same bins; their meaning (two channels of the group, or a repeat) is not settled.
  - In a segment each band of the layer has a field of 9 to 10 bits whose flips change that band only: bits 62 to 71 bins 1,067 to 1,088, bits 75 to 84 bins 1,089 to 1,131, 88 to 97 bins 1,132 to 1,174, 100 to 109 bins 1,176 to 1,260, 112 to 121 bins 1,261 to 1,346, 124 to 133 bins 1,347 to 1,432, 137 to 146 bins 1,433 to 1,518, 149 to 158 bins 1,519 to 1,690, 161 to 170 bins 1,691 to 1,863 (band widths of 22, 43, 43, 85, 86, 86, 86, 172 and 173 bins). Two or three bits before each field change that band and all after it (a value coded as a difference from the band before).
  - **The layer copies the coded coefficients to the upper bands.** In the single-subframe frame 7 each band's coefficients equal g x the coded coefficients (this decoder's, the file with all fill bits 0) at a band-specific offset d: residual below 0.001 of the band's energy for the bands 1,089 to 1,131 (d 407, g 0.62), 1,132 to 1,175 (167, -0.86), 1,176 to 1,260 (357, 0.71), 1,347 to 1,432 (964, -0.62), 1,433 to 1,518 (630, -0.97), 1,519 to 1,690 (1,143, 0.89), 1,691 to 1,863 (1,315, -0.83), each with three to six coefficients whose positions and signs match, so not by chance. The offset and gain differ per band, and the sign too. The band 1,261 to 1,346 of that frame (48 coefficients of falling size, +-12, 14, -8, -8, 6, 6, -4, -4, 2, 4, -2.25, ...) is not such a copy.
  - The effect of a flip in a tonal subframe is that of moving the source: the band's size halves where the offset moves across a step of the coded tail, and a single new coefficient appears where the source holds one.
- **Round 3 (analysis of runs 2 and 3, no new Windows run):**
  - **The copy reading is not settled.** Across the 16 single-subframe frames the fill bits start with the same 29 bits and then one of five patterns (the frames fall into five classes), so the band fields lie at class-specific bit positions; only the frames of the class of frame 2 (2, 7, 37) share the offsets used above. In frame 37 the bands hold one or two coefficients, which fit a copy at many offsets. The sparse tonal test signal repeats its own leakage pattern along the spectrum, so a copy-shaped fit may be the signal's own regularity (coded coefficients of the real signal) and not a decoder rule. The fit also gave no relation between the 10-bit fields and the offset (in the band 1,691 to 1,863 the field and the source start run roughly inverse, 395 to 649, 601 to 348, 916 to 225, but not exactly).
  - **The `v3c` frames are a sequential coder.** Flipping a bit of frame 4 (1,024 samples, 816 fill bits) changes the coefficients from bin 5 (bit 84) to bin 29 (bit 139) on, the first changed bin rising with the bit position at about 0.4 bin per bit, and most flips from bit 65 on stop Microsoft's decoder: the signature of coefficient codes read in frequency order, behind about 84 bits of header and scale values. The bits are not read by this decoder's own subframe syntax: a port of its step, scale factor and coefficient readers, started at every bit from 40 to 120, ends within 16 bits of the fill's end in none of frames 4 to 8.
  - So the 64 kbit/s layer (fields local to a band) and the `v3c` layer (one sequence) read differently; whether they are one syntax with different band structures is open.
- **Ruled out:**
  - repeated run-level codes with alternating sign bits (the bits of the subframe with a regular output have no period up to 24 bits);
  - a time-domain click or noise generator (the even-bin sign pattern and the stepped magnitudes are those of coefficients).
- **Not found:** how the 10-bit field gives the offset (the fields of frame 7, 21 to 812, do not equal d or the source start, 376 to 965, directly), the gain and sign rules, the bands of other subframe sizes and the band of frame 7 that is not a copy; so no output was rebuilt and no figure against Microsoft's output exists. Both need more probes than the time box allowed (two Windows runs of 2 or 3), for example flips of every bit of one subframe at both sizes with the coefficient-domain difference taken for each, and a stream whose coded part is empty (the `v3c` files' structure) with a single band's bits changed.
- **Round 4 (2026-12-14; runs 49292955585 and 49297302825 of `windows-wma-pro-variants.yml`, with `exthdr_mode` zero and enum; the offline part used the coefficients of Microsoft's own output for the whole `v3c` file):**
  - **The `v3c` frame 4 is a sequential coder that the project's own readers decode in part.** Of its 816 fill bits, bit 69 is a codebook choice, then come the vector codes of the first channel (a zero group, then one group of four values with sign bits), four fixed bits `1001`, and run-level codes (the table of the coded syntax) up to an end-of-block code at bit 308. The 38 nonzero coefficients so read equal Microsoft's coefficients of that channel in position and magnitude, each band scaled by a gain of its own (+6 dB for bands 3 to 5 and 0 dB for the others in this frame). A search over all 4,078 frames found 24 whose first channel decodes this way (header lengths 42 to 70 bits); the four bits `1001` were checked in 8 of them and are the same.
  - **The header before the codes** is 69 bits in frame 4 and 42 to 70 in the others: a fixed prefix, a list of per-band gains in steps of 2 dB (steps of 8 or 16 dB are common; flips change single bands, so they are not cumulative), then a 6-bit step (a flip of bits 53 to 58 of frame 4 changes the whole spectrum by +32, -16, -8, -4, +2 and +1 dB, the gain being 10^(step/20)), then 10 fixed-looking bits and the codebook bit. The grammar of the per-band gains is not found; a DPCM list of scale factors in the style of the coded syntax is ruled out for frame 4.
  - **The second channel** follows the first channel's end-of-block code after 16 bits that look fixed (two patterns in the frames seen); its run-level part decodes with one to five errors depending on where it is started, so where it starts and what precedes it are not pinned. Its codes end at bit 568 in frame 4. The remaining bits (568 to 815) are the upper part below.
  - **The upper part is one 9-bit group per band, at a fixed start for each band, with band energy not in the group.** Frame 4's second channel has six groups, at bits 762, 771, 780, 789, 798 and 807 for the bands starting at bins 328, 393, 458, 588, 717 and 847 (the first channel's at bits 636 to 699). Round 4 wrote all 512 values into the group of the bands starting at bins 393 (groups of 65 bins), 717 (130 bins) and 847 (to bin 1,023) with everything else as written: all 1,536 files decode to the full length (nothing is rejected), the first channel's output is bit-identical to the control in every file, and only the second channel's frame changes, in that band only. Across all 512 values of a band the band's energy is the same to six digits (norm 0.0873 in the band of 65 bins), so the group selects the shape, and the energy comes from elsewhere in the header.
  - **The shape is a copy of lower bins of the same frame (the transform of Microsoft's own output) with the energy of the band, as follows (the table is the same in the three bands):**
    - bit 8 (the first written) 0: a copy; 1: a dense shape that is no copy in any shift tried (fits 0.8 to 0.95 residual; the shifts 1, 2 and 0.5 steps, a reversal and a gain per band of the source all fail); within it flipping bit 6 flips the sign (correlation -1.0000) and the other bits give shapes that correlate by under 0.3 with each other, which looks like noise seeded by the value, not settled;
    - bits 8 to 6 = 0 0 s: 64 start positions n = bits 5 to 0, the source starting at 3 + n x 5.13 (band of 65 bins; the range ends where the band begins), 5 + n x 9.25 (130 bins), 6 + n x 10.5 (177 bins), i.e. the n-th of 64 equally spaced starts below the band; s (bit 6) is the sign, and the fit is exact in sign (v and v + 64 are the same band negated: correlation -0.9999997) but only within a residual of 0.02 to 0.18 of the band's energy, which an unscaled source (scale factors of the source bands) may explain and was not tested;
    - bits 8 to 6 = 0 1 0: 32 start positions n = bits 4 to 0 at twice the step (3 + n x 10.3 in the 65-bin band, the same range), sign in bit 5, and the fit is exact (residual 0.000 of the band's energy for every one of the 64 values in the 65-bin band and 0.00 to 0.05 in the others);
    - bits 8 to 6 = 0 1 1: the same starts and sign as 0 1 0 with a residual of 0.03 to 0.15, so a further property differs (not found).
    - The gain of a fit is the ratio of the band's norm to the source's norm (0.0141 = 0.0873 / 6.196 for start 23), so the copy is normalized to the band energy; this is what makes the fitted gain rise with the start in every table.
  - **What is ruled out or gave nothing:** a single set bit from an all-zero base (run 49292955585): the output stays the base except where the bit makes the stream short, because a lone 1 sits behind gated content; reading the header as a DPCM list of scale factors; and a plain fixed-offset copy in the final spectrum domain as an exact rule for the 000 and 011 shapes.
- **Round 5 (run 49300499257, mode `gain`: all 1,024 values of 10 bits at bit 728 of `v3c` frame 4 and of the 10-bit field at bit 75 of a 64 kbit/s 2,048-sample subframe, 2,050 files, all full length):**
  - **Band energies are per-band gain steps that add up to the bands above.** Of the 10 bits at 728 (written MSB first, `b9` to `b0`), measured as the energy ratio of each upper band of the second channel to the control (the control's bits are 0111110011), with a source that does not change below bin 328:
    - `b9` = 0: the five flags `b8` to `b4` each add a step to their band and to every band above it when the flag is 0, and nothing when it is 1: `b8` 6 dB (band from bin 328), `b7` 18 dB (393), `b6` 12 dB (458), `b5` 18 dB (588), `b4` 18 dB (847 only; the band at 717 has no flag). The model matches all 512 values to the 0.1 dB measured;
    - `b9` = 1: the band from 328 always has the 6 dB, flags `b8`, `b7` and `b6` stand for the bands from 393, 458 and 588 (18, 12 and 18 dB), and `b5` sets the band from 847 to +6 dB when 1 and +12 dB when 0 (the `b9` = 0 flags mean +0 and +18); the model matches all 512 values;
    - bits `b3` to `b0` (734 to 737) change no band energy but do change the content (bins 206 to 976 by up to 10 in the second channel, the shapes of the bands included), so they belong to another field that lies between the gains and the groups; its meaning is not found.
  - So the flags `b8` to `b4` of the control, all 1, mean "no step", and the absolute level of each band is a base level the header holds elsewhere (not found); the steps 6, 18, 12 and 18 dB are not the same for each band, so they come from a table or from the band (not found).
  - **The 64 kbit/s field is the same 9-bit group plus one bit.** In the field at bit 75 (bins 1,089 to 1,131), the last bit changes nothing in the band (a difference of 6 x 10^-4 at most elsewhere), the other nine bits behave as the `v3c` group: the band's norm is the same for all values (0.0019 within 0.1 to 0.4 percent), bit 7 of the field (bit 6 of the group) negates the band (correlation -1.0000), values under 512 fit a copy of lower bins with a residual under 0.05 of the band's energy in 92 percent of the cases (a sparse tonal source gives many equal fits, so the starts are not pinned), and values from 512 on (the first bit of the group set) are not a copy (median residual 0.80). One shape code serves both layers.
  - **Which group a band takes** was settled offline: the six groups of bits 762 to 815 of the second channel change the bands from bins 328, 393, 458, 588, 717 and 847 in this order, and flips of bits 730 to 733 change the gains and not the sources.
- **Round 6 (run 49303619772, mode `list`: all 64 values of the 6-bit step at bits 53 to 58 and every pair of flipped bits among bits 4 to 52 of `v3c` frame 4, 1,241 files):**
  - **The step is a signed 6-bit value in dB** (values 32 to 63 are negative, 31 and 32 stop Microsoft's output): the coded part (bins below 292, both outputs) changes by the step's value minus the control's -4 dB, from +4.0 dB at 0 to +34.0 dB at 30 and from -8.9 dB at 51 to +3.0 dB at 63 in steps of 1.0 dB (the measure is the band energy ratio, 0.1 dB). Below -17 (33 to 47, which is -23.8 to -12.8 dB) the change is smaller than the step and in steps of 0.5 to 0.9 dB, not settled.
  - **No step value changes any upper band** (largest change 0.00 dB over the 62 values that decode): the base level of the upper bands is not in the step.
  - **The gain list is constrained:** of the 1,176 pairs of flipped bits 598 decode, and 481 of those zero the coded part; 116 keep it and change only coded bands, and one (bits 5 and 6) also moves the upper bands by up to 4.9 dB along with a coded change. So the list does not hold the upper bands' base level either (single flips of bits 4 to 52 had shown the same: only five decode).
  - **What the base level follows instead** (from the earlier flips, not from a crafted probe): upper-band norms are equal in the first and second channel of frame 4, and over the flips that change the coded part the dB change of the band from bin 393 correlates by 0.7 to 0.8 with that of the coded bins 292 to 328 in both channels (and 0.2 to 0.6 for bins 200 to 328). In frame 4's control each upper band's per-bin level lies 9, 6, 9, 0 and 9 dB below the one before, which is half of the steps 18, 12, 18, 0 and 18 dB of round 5: the flag chooses a rise or a fall of half the step, and the band at 717 has no flag because its step is 0. If that holds, a band's level is the one below it plus or minus half a step, starting from the coded bins below it; the table of steps (6, 18, 12, 18, 0, 18 dB) and the start level are not found.
- **Round 7 (2026-12-23; runs 51207005540, 51211318134, 51215581066 and 51216522241 of `windows-wma-pro-variants.yml` with the input `layer`, sets `r1` to `r3`): the layer of the 64 kbit/s and quality 10 files is solved.** Its text is in [The layer of low-bitrate files](#the-layer-of-low-bitrate-files) below; the readings of rounds 1 to 6 that differ from it are superseded there.
  - **Method:** `wma_pro_stream.py` writes whole frames from chosen values, `make_wma_pro_layer_probes.py` the crafted streams, and the workflow's input `lowrate` encodes at every low bitrate of Microsoft's encoder. The syntax was guessed from a public patent (below) and each element then confirmed or corrected against Microsoft's output.
  - **The check on files not used to find the rules:** the rules were frozen before run 51211318134 made 56 fresh encodes (44.1 and 48 kHz, 48 to 96 kbit/s with six new signals, quality 10 with eight). Of their 8,172 subframes with a layer, 233 were not read: 221 for level codes not seen before, which the same run's crafted files and these encodes then gave, and 12 with a silent channel, which gave the rule for it. In the subframes read, 101,621 of 103,286 bands were within 1% of Microsoft's; the others are quiet bands, where the rounding of the 32-bit output is larger than that.
  - **The rebuilt samples** (`wma_pro_layer.py`, all rules in place): the committed 64 kbit/s and quality 10 files equal Microsoft's to 6.0 x 10^-7 and 1.1 x 10^-6 of full scale over all 132,300 samples (0.40 and 0.41 without the layer), and the 81 different encodes of both runs to at most 2.4 x 10^-6, every subframe read. From the two committed files came only level codes and the rule for levels below 1.
  - **Silent channels:** 22 encodes with a silent right channel (run 51215581066, made after the rule was written) are rebuilt to at most 1.7 x 10^-6, the right channel exactly silent; 1,232 of their first and 1,783 of their later subframes with a layer have one channel.
  - **Crafted one-channel frames** (run 51216522241, set `r3`, 12 files with random kinds, exponents, signs and vectors): 9 equal the rebuilt samples to 7 x 10^-8. 3 gave no samples: the 2 in which a channel is sent (its bit is 1) with no line, and the only one with copy vectors past the last place (47 and 42 where R is 39). In the encoder's files a channel is sent exactly where it has a line, so what decides whether a channel takes part, the bit or the lines, is open.
  - Run 51215581066 failed in its crafted part (numpy was missing on the runner); its encodes are complete.
  - **Ruled out:** the level codes are no codebook of the coded part (scale factors included); noise from a generator; a layer that starts at each channel's own output lines where the pair is transformed; a replacement of small, nonzero source lines at threshold 3.
  - **The 32 kbit/s mode at 32 kHz, a first look only:** both channels share one coded signal below 8 kHz (every subframe sends at most the first channel, with the transform), and Microsoft's output has differing channels and content up to 16 kHz. So the bits carry a parametric stereo part and an upper band part. Every tenth frame starts with the same 87 bits, `1010000000011...`, where version 2 of the same patent's syntax puts a header (Tables 3, 4 and 22 to 34; the first fields fit, the rest was not tested). The patent names a filter, band tables, step tables and run-level codes for it without giving their values. It has since been solved: [the 32 kbit/s mode](#the-32-kbits-mode).
- **Proposal for the lead after round 6 (superseded by round 7):** do not implement from this yet. The shape rule, the gain steps and the step's scale match Microsoft's output where tested, but the steps' table, the start level of the chain, the field of bits 734 to 737, the first channel's and the second channel's start, the noise shape and the 011 variant are not known, so no frame can be rebuilt from the bits. To rebuild frames an implementation would need: the header grammar (the gain list's syntax, which most single flips break), the second channel's coded start, the 9-bit group's decoding (copy start from the 6- or 5-bit position, sign, noise) normalized to the band level, and the level chain with its flags; each is checked against Microsoft's output by the offline fit of the earlier rounds. The probes that remain need a stream writer for the coded part (to change the coded energy at a known place and read the upper levels), which is more than flips can give.

### The layer of low-bitrate files

What Microsoft's decoder does with the extended header's bits where the codec data's last word is `42 C0` (bytes 16 and 17), found by black-box runs (round 7). `scripts/fixtures/windows/wma_pro_layer.py` carries it out and is the exact form of this text.

**Built** (`ProLayer.cs`, `Decoding/ProUpperBand.cs`, 0.6): the parser reads the layer where the word is `42 C0` with two channels at 44.1 or 48 kHz and frames of 2,048 samples, and the decoder rebuilds the bands. It refuses (and reports `decode.extended-header-not-decoded` for) header values other than those marked fixed, codes without a meaning, a vector of R or more, a level above 255, a header that does not end where the extended header does, a frame whose first coded layer has one channel and a later one two, a channel sent with no line and no transform, a layer that starts past its end, and the rest of a frame after any of these. The decoder's samples agree with the reference script's to about 10^-7 and with Microsoft's to about 10^-6 on the committed files.

**Patent (decided: built in 0.6, the lead, 2026-12-23, knowing of it).** The syntax follows Tables 35, 37, 38 and 44 (version 1) of Microsoft's patent [US 7,885,819 B2](https://patents.google.com/patent/US7885819B2/en), "Bitstream syntax for multi-process audio decoding", which was listed as active until 2029-12-08 when read. Its text is a public source for the format; whether an implementation needs a license is a separate question that this text does not answer. The plan's decision on patents ([plan.md](../plan.md), "No format waits for advice") names the WMA Professional decoder, and predates this source. No Microsoft binary was inspected beyond running it, and no other decoder's source was read.

**Which files have it** (Windows Server 2025's encoder):

- 48, 64, 80 and 96 kbit/s at 44.1 and 48 kHz, and quality 10 at 44.1 kHz: this layer.
- 128 kbit/s and up, qualities 25 and 50, and 5.1 at the bitrates the encoder offers: the last word is 0 and no subframe has a layer.
- 32 kbit/s at 32 kHz: the word is `C6 20` and the syntax another one ([its section](#the-32-kbits-mode)).
- The encoder refuses mono and the rates of 22.05 and 16 kHz for Professional.

**Header of a subframe's layer.** Fields in this order; "fixed" is the only value in the 77 encoded files, and others are not covered:

1. Base plus layer, 1 bit, fixed 0.
2. Layer coded, 1 bit; 0 ends the bits' use.
3. In the frame's first subframe with a coded layer: the end index, 5 bits; one vector for both channels, 1 bit, fixed 0, only where two channels take part; two band multipliers, 1 bit each, fixed 0.
4. Split subframe, 1 bit, fixed 0.
5. Per channel three flags: exponents, copies with noise, signs.
6. In the frame's first subframe where a channel has the second flag: random noise vectors, 1 bit, fixed 0; the threshold, 2 bits, fixed 3.
7. Vector range, 2 bits, and two prediction flags, all fixed 0.
8. Per channel the implicit start, 1 bit, fixed 1; after the frame's first one also the overlay flag, fixed 0.
9. Uniform and arbitrary bands, 1 bit each, fixed 0; the number of bands less 1, 4 bits; where two channels take part, one configuration for both, 1 bit, fixed 1.

A channel that codes no line in a subframe without a channel transform takes no part: it has no flags and no bands, and its output stays silent. Where no channel codes a line, the script reads no bits; no file of the encoder tests that.

**Where the layer lies.**

- **Start:** the line after the channel's last nonzero coded line. In a group with the channel transform it is the largest over the pair, taken before the transform.
- **End:** with F the frame length, L the subframe's and v the end index: low = 8,000 x F / rate; end = floor((low + (v + 0.5) x (F - low) / 32) x L / F).
- **Edges:** the bands' weights are the first n of 1, 1, 2, 2, 4, 4, 4, 4, 8, 8, 8, 8, 8, 8, 8, 8. The unit is (end - start) / (sum of the weights) rounded down to 16 fractional bits, and each edge is start + floor(unit x sum of the weights before it); the last edge is the end. Any precision from 11 bits on fits what was measured.

**A band**, all bands of the first channel, then all of the second:

1. **Level code.** The first band of the first channel takes its level from the first-level code. Every other band has a difference d: level = reference + 2d - 1, the reference being the band before or, for the second channel's first band, the first channel's first band. The level is not let below -0.5, and the limited value is the next reference. The band's RMS is (level + 0.5) x 0.703125 dB in the scale of the dequantized lines of a 16-bit stream (24-bit streams: 256 times that).
2. **A level below 1 (-0.5, 0 or 0.5) ends the band's bits.** The band is filled with the noise table from its first value on.
3. **Kind:** 1 noise; 0 copy. With the flag for copies with noise, a 0 is followed by a bit: 0 copy, 1 copy with noise.
4. **Resolution,** 2 bits, once per subframe, after the first band that is not noise.
5. **Exponent,** with its flag and not for copies with noise: 0 for 0.5, 10 for 1, 11 for 2. Without it 1.
6. **Sign,** 1 bit with its flag; 1 inverts the band.
7. **Vector:** 6 bits for noise. For a copy, with R = start - width + 1 possible places: 0 bits where R is at most 1, otherwise min(6, ceil(log2 R)). Where R is 0 or less (no room for a copy of the band's width below the start), the layer's reader, like the script, takes the vector as 0 and copies from line 0; the 32 kbit/s mode's readers refuse it ([What Encspect refuses](#the-32-kbits-mode)). With R up to 64 a vector of R or more seems to make Microsoft's decoder refuse the stream (seen in one crafted file).
8. **Copy with noise:** a noise vector, 6 bits, and a noise level as a difference from the band's own level (level + 2d - 1), which is no reference for the next band.

**The lines of a band.**

- **Copy:** the channel's own output lines from position p. For R up to 64, p is the vector. Otherwise W is R for resolution 0; max(R - floor(R / 2), min(R, 64)) for 1; min(R, 128) for 2; min(R, 256) for 3; and p = R - W + floor((vector + 0.5) x W / 64 + 0.5), or R - W + vector where W is 64 or less. Lines past the start count as 0.
- **Noise:** the noise table from 4 x vector + 2 on, at most 769 lines; the rest of a wider band is 0 and does not count in the RMS.
- **Shape and level:** each line x becomes sign(x) x |x|^exponent, and the band is scaled to its RMS.
- **Copy with noise:** the source lines that are exactly 0 (threshold 3) take the noise table's lines at the same places, scaled to the noise level N as their RMS; no sign applies to them. With z their share, the kept lines get the RMS (T - z x N) / (1 - z), T being the band's level as an amplitude; this can be negative. Thresholds 0 to 2, seen in crafted files only, replace the lines below 1/2, 1/4 and 1/8 of the source's largest.

**The tables** are in `scripts/fixtures/windows/wma_pro_layer_tables.json`, all measured:

- **First level:** 170 codes for the levels 0 to 168 and 170, a complete prefix code. `01001010110000` and 4 bits is a level from 0 to 15.
- **Differences:** 202 codes for -84 to 117. The rare ones start with `0001010110100101`: after it `100001` and 6 bits is 54 + n, `110011` and 5 bits is -84 + n. The one leaf without a meaning is `0001010110100101110010`.
- **Noise:** 1,023 values, scaled here to an RMS of 1, to about 10^-6. They match none of the eight common congruential generators tried, the noise generator of WMA versions 1 and 2 included, so the table has no rule to generate it from.

**Sources of error in this check:** of the 1,023 noise values the first two rest on quiet bands (to about 10^-3). Codes for the rarest levels were read from one crafted file each.

**Not covered:** the header values marked fixed (other encoders may use them; run 51207005540 decoded crafted files with the other vector ranges and predictions, not analyzed), a frame whose first coded layer has one channel, and the syntax of the public `v3c` files.

### The 32 kbit/s mode

Codec data word `C6 20`: 32 kbit/s at 32 kHz, two channels, frames of 2,048 samples. **Built** (`ProLowRate.cs`, `Decoding/ProLowRateSynthesis.cs`, 0.6; [as built](#the-32-kbits-mode-as-built)). `scripts/fixtures/windows/wma_pro_32k.py` carries it out and is the exact form of this text; `wma_pro_32k_tables.json` beside it holds the codes. The names of the parts are those of US 7,885,819 B2, whose bitstream version 2 (Tables 1 to 4, 22 to 34, 41 to 47 and 52 to 56) the syntax follows; the patent note of the [layer above](#the-layer-of-low-bitrate-files) applies here too.

Each item is marked established, inferred or open. Evidence:

- **R0:** the 11 encodes of run 51215581066.
- **R1:** 13 encodes of test signals (`wma_pro_32k_signals.py`), run 51319813073, compared with Microsoft's float output line by line.
- **R2 to R6:** crafted streams (`make_wma_pro_32k_probes.py`, sets `r2` to `r6`), runs 51323908117, 51343715485, 51370660069, 51385611383 and 51404262340, made by the scripts of the commits caac492fe, cb722ce32, ab9236874, 9f737db15 and 7f33bb141 (branch `ci/windows-wma-pro-32k`); the scripts as they are now give other streams for r2 to r4, since the tables have been completed.
- **V4, V5 and V6:** four encodes each, made in the runs of R4, R5 and R6 to test the script as it stood before the run: voices, drums, music, mixtures and unrelated channels (1,411, 4,380 and 4,380 frames).

**Result:** the script reads every frame of R1 (5,415), V4, V5 and V6 and rebuilds Microsoft's float output to between -120 and -127 dB of its power (median per file over the frames that are not silent, those whose power in Microsoft's output is above 10^-6; our output is silent in the others too), about the precision of 32-bit floats. A constant part of it is a level difference: Microsoft's output is louder by about 5 x 10^-7 in most files.

- **Evidence base:** every encode is a synthetic signal from one encoder (Windows Server 2025). No file from another version or of recorded sound has been read.

- **Test on files it had not seen.** V4 first had 6 frames that did not read (rare codes) and V5 had 15 (shorter vectors, long runs) and two files with a frame read wrong; the rules below include what they showed. V6, the last test, read without a change to the script: 4,380 frames, error over each whole file -87.5 to -98.4 dB.
- **The worse frames.** 95 % of the frames are below -77 dB in the files of drums, below -85 dB in all others; the worst are at -63 dB. They are Microsoft's rounding (established for eight files): such frames raise or copy lines close to 0, and noise of the size of a 32-bit float's rounding, added to the time signal here, gives the same error in the same frames (correlation of the errors in dB 0.94 to 0.99). A decoder that computes in 64 bits will differ from Microsoft's by this much.

**The order of the work** (established, R0 and R1):

1. The ordinary decoder gives the coded first channel, the sum of the channels, at most 8 kHz wide.
2. The coding-domain extension adds lines to a subframe's own lines, before the inverse transform.
3. The result in the time domain goes into a second transform, the **reconstruction domain**: tiles of 256 lines. A subframe above 256 lines is split into tiles of 256, one of 128 or 256 is one tile. The slopes of the sine windows follow the smaller neighbor, as in the ordinary transform.
4. The upper band replaces the lines from its start on. Inverse transform.
5. The time signal goes into the same tiles again, now as complex lines: cosine transform plus j times sine transform, the same window.
6. The stereo part makes both channels' complex lines.
7. The output is the mean of the inverse cosine transform of the real part and the inverse sine transform of the imaginary part, windowed and overlapped. No delay is added.

After the last frame the time signals of steps 3 and 5 count as 0 from the end of that frame's samples on: the half of the last tile that no frame completes is not used (established, R1).

**Which subframe holds what** (established, R1):

- The extended header of a frame's first subframe starts with the superframe bit; 1 means that a superframe header follows. No other subframe has this bit.
- A subframe other than the frame's last has an extended header only for a coding-domain extension, which starts right there.
- The last subframe has the stereo part, then, if that subframe sends coefficients of the first channel, a flag for the coding-domain extension and that extension, then the upper band. Otherwise there is no flag and the upper band follows directly. The stereo part's first bit does not decide it: in 47 frames of 11 files it is 1 and the last subframe sends nothing, and in the 147 frames where it is 0 the last subframe sends nothing either.
- Established (R1, R5): an extended header may end after any of these parts, and does so exactly: bits that are left are the next part (5,402 frames of R1). Microsoft's decoder refuses a header with bits left that are not a valid part, except after the upper band, the last part: what follows it is ignored (R4: 186 frames with 76 to 172 random bits there decode as without them). One that ends too early it reads on.
- Before the first superframe header of a stream the extended headers are not read (open: every encode starts with one).

**Superframe header**

- Established (R0, R1, V4 to V6): every tenth frame. The superframe bit and 74 bits that are always the same, together `101000000001100001000101110111000000000000001110010001000000011000000101011`, then the upper band's start line in a code of its own, then always `10100000`.
- Established (R5, R6; 45 values from 96 to 224, rebuilt to -125 dB): **the start line's code** is a base and an offset.
  - Base: `0` is 96. `1` is followed by 2 bits n, 112 + 16 n; after n = 3 come 2 more bits that count the same way (`11100` 160, `1111100` 208), and so on after each further 3.
  - Offset: `0` is 0. `1` is followed by 2 bits m: 0 to 2 add 4 m + 4, 3 is followed by 2 bits and adds 2 + 4 times these.
  - Examples: `1010` 128, `1000` 112, `0101` 104, `100101` 120, `10011111` 126, `011100` 98.
  - Open: a start from 240 on (error -44 dB, 8 lines for six bands). The encoder stayed between 94 and 130.
- Established (R1, R4): the header sets the start line to that value. The encoder writes the line that holds at that moment where the frame has no upper band part, and 128 where it has one.
- Inferred (from the patent's Tables 22 to 34): the constant bits are the global parameters of the three parts; the start line is `iMinFreq` of group B and `10100000` is group C. R3 turned each bit once: most changes make the decoder drop the frame, 18 change nothing, some change the output. No encode has other values.

**Stereo part** (Tables 55 and 56)

- Established (R0): `0` where no subframe of the frame sends the first channel (147 of 147 frames; 47 frames of such a kind have 1 all the same); else `1`, then per reconstruction tile of the frame a bit that says whether it carries parameters, and after a 1 a bit and the parameters: 1, they hold at the tile's start; 0, at its center.
- Established (R1, V4 to V6): the encoder writes exactly one set per frame, in tile floor(N/2) of N, with the bit 1 where N is even; N is 8 to 11 (15,439 frames). The 147 frames whose first bit is 0 have none.
- Sets in other tiles, or several, read as described where Microsoft's decoder took them (R3: tiles 2 to 6), but it refuses most such streams (R3, R4). Open: its rule; no encode needs it.
- Established (R1): **parameters.** Prediction types, then for each of 20 bands the level, the correlation and the phase. Edges of the bands, lines of a 256-line tile: 0, 1, 2, 3, 4, 6, 8, 10, 12, 16, 20, 24, 28, 32, 36, 44, 56, 72, 92, 140, 256.
  - Types: level `0` from the frame before, `10` from the band before, `11` none; correlation `0` from the frame before, `1` from the band before; phase as the level. With the band before, the first band's value is a difference from 0.
  - Level q, the ratio left to right in steps of 2 dB. Differences: `0` is 0; else `1`, then the magnitude m as m - 1 zeros and a 1 for m up to 7; from 8, seven zeros, then m - 8 ones and a 0 for 8 to 12, or five ones and 6 bits (m - 13); then the sign (1 positive). Without prediction (established to 43, R4): `1` is 0; else `0`, then for m up to 5 m - 1 ones and a `0`, from 6 on `11111` and `1` 6, `00` 7, `0100` 8, `011` 9, `01010` 10, `010110` 11, or `010111` and 5 bits (m - 12); then the sign (1 positive).
  - The level counts as at most 27 and at least -27 before the ratio is formed (established, R1, R3); the prediction goes on from the value as coded.
  - Correlation index i, 0 to 10: the correlation is 1 - i/10. The difference from the prediction p is coded as its magnitude m, m ones and a 0, the 0 left out where m is the largest possible, max(p, 10 - p); then a sign (1 toward 0) only where m is above 0 and both p - m and p + m are in range.
  - Phase in steps of 45 degrees, modulo 8: `0` is 0, `100` 1, `1011` 2, `1101` 3, `1111` 4, `1110` 5, `1100` 6, `1010` 7. No phase is coded where the correlation index is 10; such a band counts as phase 0.
  - A prediction from the frame before takes the last set that was read, over frames without parameters too (not measured: the first set after such a frame, and the first of a superframe, never predicts so in the encodes). Where there is none, the set cannot be read.
- Established (R1): **between two tiles with parameters** three values run on straight lines: the amplitude ratio l = 10^(q/10) (not q), the correlation c, and the phase as a number from -3 to 4 (5 to 7 are -3 to -1), whose difference has 8 taken off or added where it is above 4 or below -4. The lines run over the count of the tiles, not over time: a tile of 128 lines counts as one like a tile of 256. For even N the parameters hold at the boundary before tile N/2, for odd N at the center of the middle tile; a tile takes the values at its center.
- Established (R1): **a frame without parameters** (first bit 0) has equal channels, and the parameters of the frames around it are not joined over it: before the first and after the last set of a run of frames with parameters the values stay as they are. The filters of the second signal stand still over such a frame.
- Established (R1): **reconstruction.** l is the amplitude ratio, c the correlation, t the angle, -45 degrees x phase, M the lines of the coded channel.
  - p = min(4 l^2 / (l^2 + 1 + 2 l c cos t), 25 l); S = sqrt(p / (l^2 + 2 l c + 1)). The limit applies where l + 1/l + 2 c cos t is below 0.16. Four other forms of it miss by far; this one gives -117 to -122 dB in the files that reach it.
  - u = exp(j atan2(c sin t, l + c cos t)), with atan2(0, 0) = 0; v = u exp(-j t). |sin t| and |l + c cos t| below 10^-9 count as 0 (computed, they are about 10^-16 where they are 0, and the angle would come out as 90 degrees), and the divisor of p is at least 10^-9.
  - Left = P + sqrt(1 - c^2) / (l + c) x F(P) with P = S (l + c) u M; right = P - sqrt(1 - c^2) / (1 / l + c) x F(P) with P = S (1 / l + c) v M. F(x) is the second signal of x. Each output channel has a filter of its own, fed with its own P, so earlier levels and angles stay in the filter's state.
- Established (R1): **the second signal F.** Per band with the edges a and e, over the complex lines X fed to it, tile by tile:
  1. The input is the band's lines of the tile before, X[t - 1].
  2. Then up to three all-pass sections, y[t] = g x[t] - w x[t - n] + g w y[t - n], with g = 0.7, 0.6, 0.5 and n = 1, 2, 3 tiles, and w = exp(j angle), angle = pi (1 + s m / 256), s = -1.2, -1.6, +1.2, m = floor((a + e) / 2), a whole number (it matters in the bands of one line). Bands from line 140 on use the first section, from 72 to 140 the first two, below 72 all three.
  3. F is scaled by min(1, sqrt(sum of |X|^2 / sum of |F|^2)) over the band's lines in the tile; the filter's own state is not scaled.
- The reconstruction domain's transforms are the ordinary transform of that size with its scale and sign, and its forward form is its exact inverse (the noise lines and the levels in dB depend on both).
- Open: **the start of a stream and every restart.** Where a stream starts loud (only in crafted streams: an encode starts silent), the first frames differ from Microsoft's: -39, -52, -67, -95, -113, -123 dB. Only the second signal is affected (a correlation of 1 is exact from the first frame). A file cut at a packet, or one with a lost or refused packet, shows it; the measurements leave those frames out ([as built](#the-32-kbits-mode-as-built)).
- Established (R3): **tiles of 128 lines.**
  - The bands' edges are the 256-line edges halved and rounded down; the empty bands (0 and 2) fall out, so line 0 takes the parameters of band 1 and line 1 those of band 3.
  - The filter always works on 256 lines with the bands, angles and delays (in tiles) above. A tile X of 128 lines enters it as the lines 2k = sqrt(2) X[k] and 2k + 1 = (X[k] + X[k + 1]) / sqrt(2), the last line standing in for the one after it. Its output Y gives the lines sqrt(2) (Y[2k] + Y[2k + 1]).
  - The scale of step 3 is taken over the 128-line bands, against the tile's own lines. The state goes on over changes of the tile size.

**Coding-domain extension** (Tables 44, 46 and 52 with one tile). Established from R1 unless marked:

- In the frame's first subframe with this part a parameter update bit, always 0. Then three flags: copies with noise, exponents, signs.
- Then 5 bits v for the number n of bands with a level and the number of bands with a vector, the same table for all subframe sizes (established, R1 for the seven values in use, R3 for the kinds of the others):
  - v below 8: n = floor(v / 2) + 4; odd v: a vector per band, even v: half as many.
  - v from 8 on: n = floor((v - 8) / 3) + 8; (v - 8) mod 3 = 2: a vector per band, 1: about three quarters as many, 0: half.
  - Half: the bands are joined in pairs, the first staying alone where n is odd. Three quarters: the last floor((floor(n / 2) + 1) / 2) pairs are joined, the bands before them stay alone.
  - The encoder writes only the kind with a vector per band: 1, 3, 10, 13, 16, 19 and 22.
- Levels, all n of them first: `1`, 7 bits for the first band's RMS in dB (steps of 1 dB, the scale of the dequantized lines), then n - 1 differences from the band before in the code "coding difference" (complete: 161 values, -64 to 96). The encodes use 94 of them; the rest follow one pattern (`00110001`, 5 bits n, a sign bit: 65 + n or -33 - n), 7 of which a crafted frame confirms, so they are inferred by the pattern.
- Established (R6, and one frame of V5): **a band with a level of 0, 1 or 2 has no further bits** (a level below 0, which differences can reach and no encode has, counts the same). It is filled with the noise table from its first value on, at that level (0 is 0 dB, not silence).
- Then per other band: kind, `1` noise, `0` copy; with the first flag a 0 is followed by a bit, 0 copy, 1 copy with noise. Exponent (with its flag, not for copies with noise): `0` 0.5, `10` 1, `11` 2. Sign, with its flag: 1 inverts. The vector. For a copy with noise then 6 bits of noise vector and the noise level relative to the band's level in dB, in the code "coding noise level" (complete: 33 values, -16 to 16; the encodes use -4 to 0, the others are from R4 and R6).
- Established (V5): **the vector's size.** 6 bits for noise. For a copy, with R as below, min(6, ceil(log2 R)) bits, none where R is at most 1.
- A joined pair is filled as one band and then each of its two bands is scaled to its own level (R3, R6). Whether the j-th pair has bits is decided by the j-th level of the list, not by the pair's own levels (R6). Open: the noise of a pair's second band in a copy with noise. No encode has pairs.
- Edges: those of the [layer above](#the-layer-of-low-bitrate-files), from the line after the last nonzero coded line to line 1,984 x size / 2,048.
- Copy: with R = start - width + 1 the band takes the subframe's coded lines from position floor((vector + 0.5) x R / 64 + 0.5) on, or from the vector itself where R is at most 64. Noise: the noise table from line 4 x vector + 2. Shape and level as in the layer above.
- Copy with noise: the source lines that are 0 take the noise at the same places, scaled so that the RMS over these lines alone is the noise level N; the kept lines get the RMS (T - z N) / (1 - z), T being the band's level as an amplitude and z the share of zero lines.

**Upper band in the reconstruction domain** (Tables 41, 44, 45, 47, 52)

- Established (R0, R1): **the frame's region.** Its parameters hold for the tiles whose input is complete once the frame's lines are known. A tile of size s that starts at sample a of the transforms' time axis (frame k at 2,048 k) belongs to frame ceil((a + 1.5 s - 1,024) / 2,048). With tiles of 256 this is the region from 1,280 samples before the frame's start to 1,280 before its end.
- Established (R1): **the tiles covered.** `0`: the region's tiles whose subframe has no coding-domain extension. `10`: all. `111`: a bit per tile, 1 covered. `110`, a bit e and 3 bits v: tiles 0 to v for e = 1, tiles v + 1 to N - 1 for e = 0 (every value for 8 and 9 tiles in R4, and one frame of 10 tiles in V4). A tile not covered keeps its lines.
- Established (R0, R1): a parameter update bit, always 0. Inferred: a 1 would be followed by the patent's Table 40; Microsoft's decoder refused the crafted ones.
- Established (R1): **the start line** S for a tile of 256 lines: `0` unchanged; `1 nn s` changes it by 2, 4, 8 or 16 lines (nn = 0 to 3), s = 1 downward. It carries over from frame to frame; a superframe header sets it first, also in a frame without an upper band part. A tile of 128 lines uses S/2.
- Established (R0, R1): six bands from S to line 248 with the weights 1, 1, 2, 2, 4, 4, edges by the rule of the layer above (in tiles of 128 lines from S/2 to 124). The lines from 248 (124) on are set to 0.
- Established (R1): **levels.** A bit 1, then the first level, then a type per further covered tile: `0` from the tile before, `10` and a first level for a tile of its own, `11` interpolated. A first level is 5 bits; 31 adds 3 bits more. The band's RMS is 3 dB times the level in the scale of the dequantized lines of a 16-bit stream, exactly.
- Established (R1, R2): then three groups of absolute values, each with a code table of its own (keys "run,value"): all tiles of their own (table "intra", five values each, every band from the band before), all tiles from the tile before ("inter", six each), all interpolated tiles ("between", six each).
  - In the first two tables a code stands for a run of ones and the value that ends it (0, or 2 and up); in the third for a run of tiles' bands left on the line and the value of the one that is set (0 and up).
  - After all groups comes one sign bit (1 negative) for every value that is not 0, in the same order. Where the last code of a group passes the group's end by `past` cells, it also holds the start of this list; the list goes on with plain bits:
    - First two groups: `past` ones, then the lowest bit of the value.
    - Third group: the value in binary, right aligned in past + 1 digits (its low bits). For the value 0 one sign bit fewer is read, and the last value that is not 0 counts as positive.
    - `past` is the run less the cells left in the group; it can be 0, where the run fills the group and the value's own cell lies past it, and the bits above are still there (one bit in the first two groups, one digit in the third). Where more than one group ends so, their bits follow each other in the order of the groups, and the list is cut to the number of values that are not 0. This is the common case: about 6,600 groups of the 25 encodes.
    - Third group, run of 24, the longest of its table: `past` zeros and nothing for the value (5 frames of R1 and V4). Ending exactly at the group's end it adds nothing (R5). Within the group the same code is an ordinary run of 24 and the value 1.
  - The first table's escape is `10101011`, the run minus the number of runs the table holds for that value (13, 10, 8, 7, 5, 4, 4, 4, 4, 3 for the values 0, 2, 3, 4, 5, 6, 7, 8, 9, 10, and 0 from 11 on) in 4 bits, where 15 is followed by 4 more bits to add, and again after each further 15 (V5, R6), then 3 bits value (0 for 0, else value minus 1; 7 is followed by 3 bits for 8 and up, there 7 again by 3 more).
  - The third table's code `1110110101001001` ("between rest") stands for all cells left in the group, on the line, and holds no signs.
  - All three tables are complete prefix codes: 62 codes and the escape, 57, and 109 and the rest code.
  - **Codes that rest on completeness or a pattern only,** since no encode has them: "intra" 3,9 and 6,4; "inter" 1,7, 2,7, 4,5, 6,4 and 12,2; 58 to 65 of the "coding difference" values as above; 13 of the "coding noise level" values. The "between" codes no encode has (runs of 20 to 22 with value 0, 16,2, 20,2, 15,3, values 4 and 5) are confirmed by crafted frames. Encspect decodes all of them.
- Established (R1): **what a value refers to.** A tile from the tile before, or an interpolated tile's set band, is a difference from the band's last level that is not interpolated. The levels between two such points lie on a straight line in dB over the tiles' places in the region, tiles not covered included; after the last point the level stays.
- Established (R0, R1; R3 for more than one set): **sets of vectors.** `0`: the set that follows holds for all covered tiles that are left. `1` and 3 bits c: it holds for the next c + 1 of them, with 3 more bits to add after each 7, and then another set follows. The encoder writes only the `0`.
- Established (R1, V5): a set is, for each of the six bands, `0` copy, exponent (`0` 0.5, `10` 1, `11` 2), sign bit, vector; or `1` noise, sign bit, 6-bit vector. A copy's vector has min(6, ceil(log2 R)) bits, R as below: fewer than 6 where the start line is low. Open: whether a later set that starts in a tile of another size counts R from that tile; the script always takes the frame's first covered tile.
- Established (R1): **copies** take the tile's lines below the start, shaped and scaled as in the layer above. The position comes from the size f of the first covered tile: R = S f / 256 - (the band's width at that size) + 1, position = vector where R is at most 64, else floor((vector + 0.5) x R / 64 + 0.5); a tile of another size s takes position x s / f, rounded down.
- Established (R0, R1): **noise** starts at line 4 x vector + 2 of the noise table in the first covered tile and moves on by the band's width with every further covered tile of the same set; a new set starts again. The table is that of the layer above (1,023 values); lines past it are 0.

**A header that Microsoft's decoder does not accept** (inferred, R3, R4): the frames of the packet from there on are missing from the output, and then the frames come out as the coded channel alone, both channels equal, until the next superframe header.

**What Encspect refuses.** No encode has any of these (15,586 frames of R1 and V4 to V6), and all can be seen from the bits:

- codec data that allows subframes of 64 samples, for which the reconstruction has no transform: the stream is not analyzed (`wma.format-unsupported`);
- other constant bits or a start line of 240 or more in the superframe header;
- a parameter update bit in the coding-domain extension or the upper band, and a first-level bit of 0;
- in the stereo part: a first bit of 1 and no tile with parameters, parameters in another tile than the middle one or in more than one, a prediction from a set where there is none;
- in the coding-domain extension: pairs of bands, a start at or past the end, a level more than 1,000 from 0, a copy's vector of R or more where R is at most 64 (with R of 0 or less the vector takes no bits and counts as 0, so it is refused too: there is nothing below the start to copy, and no encode shows what Microsoft's decoder does; the layer's reader accepts it, as its script does);
- in the upper band: no tile covered, the `110` form in a region of fewer than 8 or more than 10 tiles, a start line outside 0 to 239, more than one set of vectors (which crafted streams confirm; no encode has it, a single flipped bit often gives it, 24 of 750 tried, 17 of them with no other sign, and the format has no checksum, so reading on could decode garbage), a copy's vector of R or more where R is at most 64;
- a second channel that sends coefficients, or a subframe whose channel transform is not the pair's in every band;
- a coding-domain extension in a subframe in which no channel sends coefficients (the script would add its bands from line 0; no encode has it);
- a header that ends inside a part, or has a bit of 1 left after a part other than the upper band (zero bits left there are accepted as padding, as the script accepts them). Bits after the upper band are ignored, as Microsoft's decoder ignores them (the statistics count the frames, with an info finding `wma.extended-bits-after-upper`).

After a refusal the frame's output is withheld, with that of the frames beside it, which depend on its input, and that of the frames that follow up to the next superframe header (`decode.extended-header-not-decoded`). Nothing is guessed. The same holds up to the next superframe header after a lost or unreadable frame, without a finding of its own, and before the first one of a stream.

A superframe header states the start line anew, and no set is predicted from before it (none of 1,554 measured). The upper band's syntax is not stated anew: it needs the number and sizes of the tiles that wait from the frame before, and, for the form `0`, whether their subframes had a coding-domain extension. So in the first frame with a superframe header after a loss, a refusal or a cut start (a first packet that continues a frame or does not have the sequence number 0), the upper band is not decoded, and that frame and those beside it are withheld. For the forms `0`, `10` and `110` the tile list's bits, the parameter update bit and a change of the start line are still read; the list of one bit per tile (`111`) has no known length, so there the parts wait for the next superframe header.

### The 32 kbit/s mode as built

- The stereo part and the upper band of a frame need the next frame's parameters and tiles, so the decoder writes a frame's output when it has the frame two after it, and at the end and before a gap what it holds, the coded signal counting as 0 beyond the last frame.
- The transforms compute in 32-bit floats, the gains, filters and angles in 64.
- A band's level is clamped to 160 dB (a single line at full scale in a block of 2,048 is about 150 dB). The codes reach 1,000 dB, which would leave the floats and stay in the filters.
- A gap, a refusal and a cut start leave the parser without the region of the upper band. The first frame that starts so, and the 8 frames of output after it (0.58 s), are written but left out of the measurements (reason "start-up filter"): the second signal's filter starts empty there.
- Measured on the 25 encodes, every packet from the second to the 46th dropped, zeroed (but for its first 200 bytes), and as the first or the last of a cut file (4,384 files), comparing every measured sample with the undamaged decode: the largest difference is 3.8 x 10^-6 of full scale (an eighth of a 16-bit step), but for 1 zeroed packet that reads as a valid frame and is measured as it decodes (off by 4.2 x 10^-2): the format has no checksum.
- Before a gap, the samples that need a lost frame are withheld. The same holds at the end of a stream that shows that a frame is missing: `wma.frame-unfinished`, a cut media object, an ASF file that ends before its stated packet count or a WAV or Wave64 file whose `data` chunk states more than it holds ([asf-wma.md](../formats/asf-wma.md#a-file-that-ends-early)). Microsoft's decoder writes 640 to 1,600 samples more there (the committed encodes, cut after their first packets), decoded with the missing frame as 0. The third sign is needed for a file cut off just at a frame's end, in a packet that does not say that another frame follows: its WMA packets show nothing (4 of the 4,384 files above, off by up to 0.7 of full scale before the ASF parser told the decoder). With it, 1,119 cut files of the 25 encodes (after 1 to 46 packets) measure every sample as the whole file does. A file cut at a frame's end whose headers were rewritten to match shows nothing, and its last samples are measured.
- A refused frame withholds the frame and the frame before it, whose output depends on it, and the end of the frame two before, which depends on that one: a refusal is often the first sign of damage in the frame before (a flipped bit there left 100 samples of the frame two before off by up to 2 x 10^-3).
- A flipped bit can turn a coefficient code into an escape with a large value (up to 2^31, which the format allows), and the format has no checksum, so a damaged file can decode far above full scale without a finding (7 of 900 one-bit files passed 8 times full scale; the three traced each gained such an escape).
- Against Microsoft's float output over the 25 encodes, error over the whole file and median per frame that is not silent, in dB. The script computes in 64 bits and reaches -87 to -123 over a file. Encspect is 1 to 4 dB above it in nearly every file, from 32-bit arithmetic in the whole decoder (the lines and transforms of the ordinary decoder as much as the new part): a build with 64 bits throughout gave the script's figures to 0.1 dB in all 25.

| Encode | File | Median | Encode | File | Median |
|---|---:|---:|---|---:|---:|
| R1 iclicks | -91.0 | -124.3 | V4 vdrums | -87.5 | -120.5 |
| R1 inoise | -99.0 | -121.2 | V4 vfade | -94.5 | -121.2 |
| R1 mbands | -106.3 | -120.7 | V4 vtwo | -92.6 | -121.2 |
| R1 mlevels | -103.5 | -121.5 | V4 vvoice | -92.8 | -120.6 |
| R1 mmusic | -91.2 | -121.4 | V5 vdrums2 | -85.6 | -119.1 |
| R1 mpulses | -86.0 | -120.9 | V5 vmix2 | -100.8 | -121.3 |
| R1 sall | -118.4 | -121.0 | V5 vmusic2 | -90.9 | -120.6 |
| R1 sangle | -120.8 | -121.3 | V5 vvoice2 | -90.5 | -120.6 |
| R1 sbanda | -107.0 | -120.4 | V6 vdrums3 | -85.2 | -119.6 |
| R1 sbandc | -119.7 | -119.7 | V6 vdrums4 | -85.7 | -119.9 |
| R1 sbandl | -103.0 | -121.0 | V6 vmix3 | -95.8 | -121.5 |
| R1 scorr | -120.2 | -120.4 | V6 vvoice3 | -90.8 | -120.7 |
| R1 slevel | -100.7 | -120.7 | | | |

The fixtures `external-windows-wma10pro-cbr-32k-*` are the first packets of three R1 encodes and of the drum encode (`vdrums`), and `derived-windows-wma10pro-32k-cut-end.asf` is the last cut after its second packet, where the headers and the frame its end leaves unfinished show the loss.

## Not determined

- The extended header of the public `v3c` files; the 64 kbit/s and quality 10 files are [solved](#the-layer-of-low-bitrate-files), and the 32 kbit/s mode but for the points marked open in [its section](#the-32-kbits-mode). For the `v3c` files rounds 4 to 6 above give the shape rule of the copy shapes (exact for 0 1 0; the other shapes leave residuals or are not found), the per-band gain steps and the step's scale, and leave the bands' base level, the second channel's start, the field after the gains, the gain list's grammar and the noise shape.
- The default matrices of groups above six channels.
- The postprocessing transform and the dynamic range gain.
- Microsoft's arithmetic: whether it rounds anywhere this text does not (its PCM will tell how far it is from this text's output).

## Implementer's sources

[Implementer's sources](wma-pro-format.md#implementers-sources) of the format description apply unchanged, with these additions.

**Never read, whatever the folder:**

- the scratch folder `wmadesc-pro-decoding` and the cache folder `.cache/wmadesc-pro-decoding` (FFmpeg's sources, the throwaway decoder of this supplement and its scripts, and the notes of the session that wrote it);
- FFmpeg's `libavutil` (the transform and vector helpers), `sinewin_tablegen.h` and `vlc.c` as well as `wmaprodec.c`, `wmaprodata.h` and `wma.c`;
- the scratch folder `wmadesc-standard-decoding` and `.cache/wmadesc-standard-decoding` of the versions 1 and 2 supplement, as that supplement says.

**Safe:**

- this document and [wma-pro-format.md](wma-pro-format.md);
- the decoder of versions 1 and 2 (`src/Encspect.Formats.Wma/Decoding`, on its branch until it merges), written by the implementing half of that split, and its supplement; the inverse transform there computes the same transform as [Inverse transform](#inverse-transform) at another scale;
- the sources the project's other decoders use for generic parts: the transform's definition above is complete, and any fast algorithm for it may be used;
- the committed fixtures, the private sample kit and its `sources`, and the public files by the hashes of [wma-pro-format.md](wma-pro-format.md#sources).

**Tables:** besides `ProTables.cs` (the codebooks, run and level tables and critical frequencies), the decoder needs only the default matrices above, which `scripts/fixtures/wma_tables.py` can extract with the others from `default_decorrelation_matrices` (rounding each value times 256 to an integer, which gives the table above); the windows, the angle sines and the powers of ten follow from the formulas.
