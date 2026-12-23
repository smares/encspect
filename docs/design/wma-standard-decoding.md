# Windows Media Audio versions 1 and 2: decoding supplement

**Status:** written on 2026-11-27, and corrected the same day from Microsoft's PCM, by a Claude agent (Opus) that read FFmpeg 6.1.1's LGPL decoder of Windows Media Audio versions 1 and 2 and the library code it calls (listed under [Sources](#sources)), and checked this text against ffmpeg as a black box, against Microsoft-encoded files and against the signals they were encoded from. The section [The noise generator](#the-noise-generator) was rewritten on 2026-12-05 from Microsoft's output only (a black box, run 47448077179 of `windows-wma-decode.yml`), not from FFmpeg's source. It contains no code. Whoever implements the decoder must not read FFmpeg's `wmadec.c`, `wma.c`, `wma.h`, `libavutil/tx*` or `float_dsp.c`, nor any other FFmpeg source or copy, nor the files and folders [Implementer's sources](#implementers-sources) marks as not safe; FFmpeg serves only as a black-box cross-check, and Microsoft's decoder is the reference (item 6 of 0.5 in [plan.md](../plan.md#05-aac-and-wma)).

This is the clean-room supplement that decision 12 of [lossy-decoders.md](lossy-decoders.md#decisions) asks for. It continues [wma-standard-format.md](wma-standard-format.md), which describes the syntax down to the end of each block's coefficients, and uses its conventions, terms and derived parameters (F, f, L_k, N_s, s, E_k, S_k, the high bands, H_k, the codebook pair). It describes how a decoder turns the values that syntax reads into PCM:

- the coefficient values, the exponents (scale factor codes and line spectral pairs) and the reuse of exponents across blocks;
- the dequantization, with and without noise substitution, and the noise generator;
- mid/side stereo, the inverse transform, the windows and the overlap of blocks of different sizes;
- the output of a frame, of a stream's start and end, and what a lost frame takes with it.

It states FFmpeg's arithmetic as the rule where nothing contradicts it, and Microsoft's where its PCM shows a difference ([What Microsoft's output showed](#what-microsofts-output-showed): the version 1 stereo coefficient limit, the exponents of a channel not coded, the start of a stream without the bit reservoir, the exponent of line x in version 1 without noise substitution, the noise generator, and the limit's restriction to scale factor codes). It names the places where FFmpeg's choice may still not be Microsoft's ([Points to settle against Microsoft's decoder](#points-to-settle-against-microsofts-decoder)); for one of them, the angles of the line spectral pair curve, the evidence favors another rule, which this text adopts.

## Sources

**Read (FFmpeg 6.1.1, the release `scripts/fixtures/ffmpeg_sources.py` pins, archive SHA-256 `8684f4b0…`; the files outside its `FILES` list were taken from the same archive):**

- `libavcodec/wmadec.c`: the exponents of both kinds, the line spectral pair curve, the dequantization and noise substitution, mid/side, the windowing and overlap, the frame output and the end of the stream.
- `libavcodec/wma.c` and `wma.h`: the noise table, the windows chosen per block size, the array sizes.
- `libavutil/tx_template.c` (the reference inverse transform and the full-length inverse) and `tx.h`: the definition and scale of the transform.
- `libavutil/float_dsp.c`: the portable versions of the vector helpers the windowing and mid/side use.
- `libavcodec/sinewin_tablegen.h`: the sine window.
- `libavutil/ffmath.h`: the power of ten.
- `libavcodec/wmadata.h`: only the line spectral pair codebook, a table.
- `libavcodec/wmaenc.c`: only how ffmpeg's encoder indexes the exponents of version 1.

**Test files:**

- The committed fixtures of versions 1 and 2 in `tests/fixtures/asf` (30 streams): the 9 of ffmpeg's encoders and the 17 Windows-encoded `external-windows-wma92-*` files of [wma-standard-format.md](wma-standard-format.md#sources), the two remuxes `external-remux-ffmpeg-wma92-*`, and the two noise substitution fixtures `derived-ffmpeg-wmav2-noise-control.asf` and `derived-ffmpeg-wmav2-noise-flagged-band.asf`.
- The 80 version 2 files with audio of the private sample kit: 71 of Windows Media Encoder 9 and 9 of Windows Movie Maker 2.1, 8 to 48 kHz, 5 to 320 kbit/s; 14 of them code their exponents as line spectral pairs (one further file, `music-8k-mono-wma9-cbr-0_8_1.wma`, holds no media objects).

**How the text was checked:**

- The author wrote a throwaway decoder from this description (Python, in the session's scratch folder, not committed: it was written by someone who read FFmpeg and must not reach the implementer). It reads the syntax by [wma-standard-format.md](wma-standard-format.md) and rebuilds the PCM by the rules below, with FFmpeg's choices where this text names an alternative.
- On all 30 fixture streams and the 80 kit files it gives ffmpeg 6.1.1's sample count and its samples to within 2.4 × 10⁻⁷ of full scale (the rounding of single precision). One of FFmpeg's choices named below was needed for that, FFmpeg's fourth root (otherwise up to 8.9 × 10⁻⁶ on the files with line spectral pairs).
- The files cover: blocks of every size from 2,048 down to 128, mid/side blocks with only the first or only the second channel coded, blocks without coded channels, exponents reused from smaller and from larger blocks, flagged high bands, both exponent codings, versions 1 and 2.
- Against the signals the files were encoded from, the output is aligned at lag 0 and has the input's polarity: the 17 Windows-encoded fixtures against `wma_signals.py`'s tones, and the 69 kit files encoded at their source's rate and channel count against the kit's `sources`. [Points to settle](#points-to-settle-against-microsofts-decoder) gives the comparisons that decide between rules.
- Microsoft's decoder wrote PCM for the committed fixtures in run 45947146147 of `windows-wma-decode.yml` (on the branch of the decoder). The rules below follow it where it and FFmpeg differ; [What Microsoft's output showed](#what-microsofts-output-showed) gives the evidence point by point.

## Conventions

Those of [wma-standard-format.md](wma-standard-format.md#conventions), and:

- k is the size index of the current block and L = L_k its length; lines are numbered x = 0 to L − 1.
- e is the size index of the block a channel's exponents were last sent in, L_e its length.
- X(x) is the exponent value of line x for the current block, M the channel's largest exponent value, t the total gain ("Total Gain"); g stays the width of an escaped level, as in the format description.
- c(x) is the coded value of line x: the signed level of [Coefficient values](#coefficient-values), 0 where nothing was coded.
- 10^(v/16), 10^(t/20) and the other powers, sines, cosines and roots are the real functions; [Precision](#precision) says where FFmpeg rounds.

## Decoder state

| State | Per | Initial value | Changed by |
| --- | --- | --- | --- |
| the block sizes and the reset flag | stream | [wma-standard-format.md](wma-standard-format.md#block-sizes-and-their-state) | every block |
| exponent values for L_e lines, e, M, "received" | channel | none received; M = 1 | a block that sends exponents: the coded channels' are replaced, and those of a channel not coded are made flat at their largest value ([A channel not coded when exponents are sent](#a-channel-not-coded-when-exponents-are-sent)) |
| noise generator state and the state before it | stream | 0x80000000 (both) | every coded channel of a block, with noise substitution |
| overlap buffer O, 2F values | channel | all 0 | every block |

Nothing else crosses blocks. The line spectral pairs are sent whole in every block that sends them; no value is predicted from an earlier block.

## Coefficient values

- A run-level code places a value at its position: its level from the level table where the sign bit is 1, minus that level where it is 0.
- An escape places its level u(g) ([Total gain](wma-standard-format.md#total-gain)) or minus it, by its sign bit in the same way. A value of 0 can be escaped; it places 0.
- Positions map to lines as [Coefficients](wma-standard-format.md#coefficients) says: from line s, skipping flagged high bands. Every other line has c(x) = 0.
- **Version 1 codes fewer positions than FFmpeg reads** (Microsoft's rule): a channel's positions end at n − s, n being the count of the format description (E_k − s less the flagged widths), so at E_k − 2s without noise substitution: 1,858 positions, lines 3 to 1,860, in a block of 2,048. A code whose coefficient falls at position n − s or beyond places nothing (its sign bit is still read) and ends the channel; for stereo the reader then moves to the next byte boundary, as after every channel of version 1, and reads the next channel from there, so any codes the encoder wrote past the limit are read as the start of the next channel. For version 2 (s = 0) nothing changes. **The limit holds only where the exponents are scale factor codes (encode options bit 0 set).** Where they are line spectral pairs (options 0) Microsoft's decoder reads stereo channels to the full count n, with no limit: its output of `external-msaudio-v2-wma1-stereo-44k-48.wma` (44.1 kHz stereo, options 0) has mid and side coefficients at lines 1,861 to 1,863, which the limit would drop, and with the limit lifted for line spectral pairs the file equals Microsoft's to 1.3 x 10^-6 RMS (largest 1.4 x 10^-5; with the limit the analyzer lost frame 29 and the frames from 15 on differed by 0.18 RMS) while the 128 kbit/s file of the same encoder (options 1, scale factor codes) keeps equaling it to 7 x 10^-8 (item 9 of [What Microsoft's output showed](#what-microsofts-output-showed)). The condition is observed on one stereo file with line spectral pairs against files with scale factor codes, which differ in bit 0 of the options; it may as well depend on something else that goes with line spectral pairs in Microsoft's decoder. The limit applies to both channels of a stereo frame: with it on the first channel only, the walk breaks frames Microsoft decodes (run 45947146147). It applies to stereo; mono keeps the coefficients (Microsoft's PCM, run 45947146147: for `external-ffmpeg-wmav1-mono-22k-24k` Microsoft's output is closer to the reading that places them). FFmpeg reads up to n and places those coefficients, which ffmpeg's own encoder writes: see item 1 of [What Microsoft's output showed](#what-microsofts-output-showed). This changes the syntax walk of [Coefficients](wma-standard-format.md#coefficients) for version 1.

## Exponents

### Scale factor codes

- A band value v (−60 to 95) stands for 10^(v/16). The 156 values are a table that the formula defines; rounded to single, FFmpeg's table and the formula agree in every entry.
- The values fill lines from line 0 on, band after band, each over its width in the size's band list (a width of 0, and every band past the end of the list, over 4 lines), as the walk of [Exponents](wma-standard-format.md#exponents) covers them. Version 1's first band takes the value u(5) + 10 without a code.
- The last band can run past line L − 1; those values are not used.
- M is the largest of the block's band values (for version 1 its first band's included).

### Line spectral pairs

- The ten indexes give ten values λ_0 to λ_9 from the line spectral pair codebook: λ_j is the entry of row j at the j-th index. The codebook is format data with ten rows of single values, 8 in rows 0, 8 and 9 (read with 3 bits) and 16 in the others (4 bits); see [Implementer's sources](#implementers-sources) for where it comes from.
- For each line x of the block, with w = 2 cos(π x / L):
  - P = 0.5 × (w − λ_1)(w − λ_3)(w − λ_5)(w − λ_7)(w − λ_9), Q = 0.5 × (w − λ_0)(w − λ_2)(w − λ_4)(w − λ_6)(w − λ_8);
  - X(x) = (P² (2 − w) + Q² (2 + w))^(−1/4).
- M is the largest X(x) of the block.
- FFmpeg uses w = 2 cos(π x / F), the frame's angles, also in shorter blocks; this text takes the block's own (see [Points to settle](#points-to-settle-against-microsofts-decoder), item 1). In a block as long as the frame both are the same.

### Exponents of another block size

A block that reuses exponents (its "Exponents Sent" flag 0) has e ≠ k where the exponents came from a block of another size. Line x of the current block takes the exponent at index floor(x × 2^k / 2^e) of the values held, the line of the other block at the same frequency. Where e ≤ k that is exactly x × 2^(k − e).

This is the rule for every line, with and without noise substitution, observed on version 2 files only (Microsoft's decoder, [What Microsoft's output showed](#what-microsofts-output-showed), item 3 for noise substitution; without it the output of ten files depends on it (nine Windows files and one remux), which differ from Microsoft's output by 2 x 10^-3 to 1.6 x 10^-2 RMS when the index is perturbed):

- Where e > k (exponents of a shorter block used in a longer one), line x takes the held value at index floor(x × 2^k / 2^e), x >> (e − k), plain and unsegmented.
- The power of a flagged high band ([Noise substitution](#with-noise-substitution)) is the mean of the squares of those values over the band's lines.
- The lines from E_k on take one value (see below), that of line E_k − 1 as in every block. Whether Microsoft's decoder takes line E_k instead where the held exponents are those of a shorter block is not determined: no file's output depends on it.
- FFmpeg rounds per segment instead, with noise substitution: the lines below s, the lines from s to S_k, each high band and the lines from E_k on are segments, each with a base that adds floor(width × 2^k / 2^e) of the segment before it, so a line at offset i in a segment takes index B + floor(i × 2^k / 2^e). The two rules differ by up to a line wherever the widths of the longer block's bands are not twice those of the shorter block's, and the segment rule does not match Microsoft's output.

### A channel not coded when exponents are sent

Microsoft's rule, which FFmpeg does not follow (FFmpeg leaves such a channel's exponents and e as they were):

- A block of size k that sends exponents (L_k = F, or its flag 1) and leaves a channel that has received exponents uncoded sets every line of that channel's held exponents to their largest value, whatever the held block's size (shorter, equal or longer), with or without noise substitution, with or without mid/side, for either channel (item 10 of [What Microsoft's output showed](#what-microsofts-output-showed), runs 49290740550 and 49295216443). The channel's e becomes k.
- A later block that reuses the channel's exponents then reads that one value.
- Line spectral pair streams were not probed; the decoder applies the rule to them too. Version 1 was not probed either. Not determined: whether M is recomputed (in the observed case the largest value, and so M, is the same either way).

## Dequantization

For a coded channel, with N the normalization and m the channel's multiplier:

- N = 2 / L for version 2 and √(2 / L) for version 1.
- m = 10^(t/20) / M × N.

A channel that is not coded has all lines 0.

### Without noise substitution

- c(x) × X(x) × m for s ≤ x < E_k, and 0 elsewhere.
- For version 1 (s = 3), FFmpeg takes the exponent of line x − s instead of line x. Microsoft's decoder takes line x's, as the rule is here (item 2 of [Points to settle](#points-to-settle-against-microsofts-decoder), settled by `wandue_project_-_king_of_my_castle.asf`, a version 1 file of Microsoft's encoder without noise substitution).

### With noise substitution

Each line of a coded channel takes the next noise value r, in line order from line 0 to L − 1 (L values per coded channel and block, channel 1 before channel 2):

| Lines | Value |
| --- | --- |
| x < s | r × X(x) × m |
| s ≤ x < S_k, and the high bands not flagged | (c(x) + r) × X(x) × m |
| a flagged high band j | r × X(x) × m_j |
| x ≥ E_k | r × X(E_k − 1) × m |

- So noise is added to every coded line, also where c(x) is 0, at a level well below one quantization step.
- At 22,050 Hz the first high band of a block of 256 is one line wide (line 179), the last of its exponent band. Microsoft's decoder takes X(180) for it, coded or noise, and so does this decoder ([development.md](../development.md#where-our-samples-differ-from-microsofts), rule 4; version 2).
- The level of a flagged band j:
  - m_j = √(p_j / p_last) × 10^(ℓ_j / 20) / (M × a) × N, where ℓ_j is the band's noise level ([Noise substitution](wma-standard-format.md#noise-substitution) of the syntax: the first flagged band's u(7) − 19, the others' differences added in band order), a the noise amplitude of the generator below, p_j the mean of X(x)² over the band's lines and p_last that of the channel's last flagged band.
  - The total gain does not enter m_j.
  - Since the noise values have a root mean square of 1.02 a, the lines of a flagged band have a root mean square of about X(x) × √(p_j / p_last) × 10^(ℓ_j / 20) / M × N.
- The bands below s and from E_k on are not coded; they hold the noise alone.

### The noise generator

Microsoft's generator, found from its output (run 47448077179: `derived-ffmpeg-wmav1-noise-probe-mono-22k`, a file whose frames code no coefficient, so that every line of every block is noise alone, and the files of the fixtures that code noise; 40,960 noise values compared, the 40 blocks of 1,024 lines that Microsoft's output gives back through the forward transform, 5 x 10^-8 largest difference in coefficient units):

- A 32-bit state starts at 0x80000000 and, for each noise value, becomes state × 1,664,525 + 1,013,904,223 modulo 2^32.
- The value is the step between the new state and the one before it, over 2^32 and scaled: r = 2.5 × a × (state_n − state_(n−1)) / 2^32, with the signed difference of the two unsigned states taken as it is (no wrap). The first value takes the seed as its predecessor.
- a = 0.02 for streams with scale factor codes and 0.04 for streams with line spectral pairs. So a value is the difference of two uniform numbers, triangular on (−2.5 a, 2.5 a), with a root mean square of a × 2.5 / √6 = 1.02 a; consecutive values share a state and correlate at −0.5.
- The value counter starts at the start of the stream, advances by one per value taken (L values per coded channel and block, channel 1 before channel 2, in the line order of the table above), does not wrap and is never reset; blocks and channels without coded lines take none. The flagged high bands divide by a (the nominal amplitude above), not by the root mean square.
- This replaces FFmpeg's generator (a table of 8,192 values, a state starting at 1 and becoming state × 314,159 + 1, each entry the state read as signed times √3 × a / 2^31, uniform with a root mean square of a, wrapping), which this text described until 2026-12-05. With Microsoft's generator the noise files equal Microsoft's output (item 9 of [What Microsoft's output showed](#what-microsofts-output-showed)).
- What was ruled out on the way: FFmpeg's table at any offset, step and direction (correlation at the level of chance); a short period (no repeat in 40,960 values); a quantum of the values (none from 10^-7 to 10^-4); common multipliers other than 1,664,525 as a relation between consecutive differences. The multiplier, the increment and the seed were found by solving for a state from the measured value and testing the next six.

The output of the whole probe, as the cross-check compares it: the analyzer decodes 44,032 samples (43 frames of 1,024) and Microsoft's decoder writes 43,008, one frame fewer (its first block's output is missing; why is not known: for the file the probe is made from, which has the same packet layout, the counts are equal). Over the 43,008 samples both write, with the analyzer's first block left out of the comparison (`MICROSOFT_STARTS_LATER`), the analyzer equals Microsoft's output to 2.3 x 10^-8 RMS (largest 1.5 x 10^-7), in samples.

## Mid/side stereo

For a stereo block with the mid/side flag set, the two channels' lines are first dequantized as above (a channel not coded being all 0), then for every line left = first + second and right = first − second. There is no scaling by 1/2. Where only the first channel is coded, both outputs equal it; where only the second is, the left output equals it and the right output is its negative.

## Inverse transform

The L lines C(0) to C(L − 1) of a channel give 2L outputs:

y(n) = −(1/32768) × Σ_{q=0}^{L−1} C(q) × cos(π / L × (n + 1/2 + L/2) × (q + 1/2)), for n = 0 to 2L − 1.

- The factor 1/32768 puts the output on the scale where full scale is 1.0; the dequantized lines are in units of 16-bit samples.
- The sign is part of the rule: with it, the output has the polarity of the encoder's input (lag 0 against the source in every comparison above).
- The outputs have the usual symmetries of a full-length inverse transform: y(n) = −y(L − 1 − n) for n < L/2 and y(2L − 1 − n) = y(L + n) for n < L/2.

## Windows and overlap

The window of length N is w_N(i) = sin((i + 1/2) × π / (2N)), i = 0 to N − 1, the rising half of a sine window of 2N.

Each channel has an overlap buffer O of 2F values. A block of length L at position P of its frame (the sum of the frame's earlier blocks), with the previous size L_p and the next size L_n of the block-size state ([wma-standard-format.md](wma-standard-format.md#block-sizes-and-their-state)), starts at a = F/2 + P − L/2 and changes O as follows, i counting from 0:

| Part | Condition | O(a + i) for the first half, O(a + L + i) for the second |
| --- | --- | --- |
| first half | L ≤ L_p | O(a + i) + y(i) × w_L(i) |
| first half | L > L_p, d = (L − L_p)/2 | unchanged for i < d; O(a + i) + y(i) × w_{L_p}(i − d) for d ≤ i < d + L_p; y(i) for i ≥ d + L_p |
| second half | L ≤ L_n | y(L + i) × w_L(L − 1 − i) |
| second half | L > L_n, d = (L − L_n)/2 | y(L + i) for i < d; y(L + i) × w_{L_n}(L_n − 1 − (i − d)) for d ≤ i < d + L_n; 0 for i ≥ d + L_n |

- So the overlap between two blocks uses the window of the shorter one, centered on their boundary, and the longer block's lines outside it are taken whole or zeroed. The squares of the overlapping windows add to 1.
- The previous size of the first block after a reset is the one the block reads, whatever size the block before it had; in the Windows-encoded fixtures the two agree at every reset after the first (3 to 13 per file).
- A channel that is not coded, and every channel of a block without coded channels, still goes through this with y = 0, which completes the previous block's overlap.

## The output of a frame

- After the last block of a frame, O(0) to O(F − 1) are the frame's F output samples per channel; then O(F) to O(2F − 1) move to O(0) to O(F − 1).
- FFmpeg leaves the upper half as it was after the move. Every value of it that a later output reads is set again by the next frame's blocks first, so clearing it changes nothing in a stream whose sizes agree.
- The output of a frame is complete: the overlap of the frame's last block reaches only into O(F) and beyond.

## The output of a stream

- **The start, with the bit reservoir:** the first 2F output samples are dropped, the outputs of the first two frames decoded. With them dropped, the output is aligned at lag 0 with the signal the encoder was given, in all 17 Windows-encoded fixtures and 69 kit files compared ([Sources](#sources)), and with Microsoft's PCM in every Windows-encoded fixture.
- **The start, without the bit reservoir:** Microsoft drops only the first F samples, one frame. Its PCM equals the output of the rule with 2F dropped delayed by F samples, frame for frame, in the 8 fixtures without the bit reservoir and without noise-filled lines (ffmpeg's encodes and a file derived from them; the 4 with noise substitution match best at the same delay); FFmpeg drops 2F here too.
- **The end:** after the last frame, O(0) to O(F − 1) hold the last block's overlap, complete in its first (F − min(B, L_n)) / 2 values (B the last block's length, L_n its next size): those are every value the window of the last block no longer changes.
- **Microsoft's count follows from this:** with the bit reservoir and K frames decoded, outputting every complete value gives K × F + (F − min(B, L_n)) / 2 − 2F, which is the rule of [Samples and duration](wma-standard-format.md#samples-and-duration), (K − 2) × F + (F − min(B, L))/2. Without the bit reservoir Microsoft outputs the K frames less the first F and nothing after the last frame, (K − 1) × F, the rule's other case. Its PCM confirms both.
- **FFmpeg** instead outputs all F values of O after the last frame, complete or not, and does not decode the frame the last superframe announces ([The end of the stream](wma-standard-format.md#the-end-of-the-stream)), so it outputs (frames − 1) × F.
- The output can exceed full scale; nothing clips it.

## Errors, gaps and withheld output

### What FFmpeg does

- A frame that fails ends its superframe, and FFmpeg outputs nothing for that superframe, also not for the frames before the failed one ([Validity rules and damage](wma-standard-format.md#validity-rules-and-damage)).
- It does not reset the overlap buffer: the blocks of the failed frame that were windowed before the failure stay added in, and the next frame overlaps with them.
- The exponents, M, the "received" flags and the noise position are kept; the block sizes as the format text says.

### What crosses a lost frame

This settles the WMA row of "What each decoder withholds after a gap" in [lossy-decoders.md](lossy-decoders.md#withheld-output) for versions 1 and 2:

- **The overlap:** the first frame decoded after a gap starts its first block (length L_1, previous size L_p as read after the reset) on a buffer that should hold the lost frame's overlap. Its first F/2 + min(L_1, L_p)/2 output samples depend on it; the rest of its output, and all later output, does not. So the span is at most one frame, and as far as the overlap goes, a decoder that resets O to 0 at the gap and withholds that span outputs exactly what an undamaged stream gives.
- **Exponent reuse:** a block that reuses exponents uses the last ones its channel received. After a gap they may come from before it; they are right only where the lost frames sent none for that channel. A block as long as the frame always sends them. The dependency ends, per channel, at the first block after the gap that sends them; until then the output of reusing blocks depends on lost state.
- **The noise position:** after a gap it differs from an undamaged decode by the noise values the lost frames took, so noise-substituted lines get other noise values; their level does not depend on it.
- **The block sizes:** with the bit reservoir, the first frame after a gap begins after a superframe's bit offset, where the reset flag is set, so it reads its previous and current sizes anew and no size crosses the gap. Without the bit reservoir the flag is set only at the start of the stream, so with variable block lengths the sizes would come from the last block before the gap; no file at hand has variable block lengths without the bit reservoir.
- **The line spectral pairs** carry nothing across blocks.
- **Microsoft's decoder after a loss** (runs 46742264741 and 46756034959 of `windows-wma-decode.yml`, [asf-wma.md](../formats/asf-wma.md#damaged-input-and-microsofts-decoder)): the frames of a superframe before a failing frame are output (FFmpeg outputs none of it); a short media object is no input, and where it is the last, the frame in progress at the end of the superframe before it is decoded; the part of the last block's overlap that no block changes any more is output before the gap, (F - min(B, L))/2 samples as at the end of the stream; the superframe after an error or a missing object has no frame in progress.
- **Withheld after missing input:** where a media object is missing or short, Microsoft's decoder resumes later by as many samples as it wrote before the gap beyond a frame boundary, the tail (F - min(B, L))/2 (run 49258083908: 194 of 194 gaps; nothing where that tail is 0), and it decodes first a frame the bit reservoir of the last superframe holds whole. The decoder does both: it withholds ("after a gap") the first of the samples it would write after the gap, those the overlap already withholds not counted (as many as the tail holds, also where part of the tail was withheld itself), and reads the reservoir's frame at the gap, listed and counted with the other frames (one held only in part is lost). **Without the bit reservoir, streams with one block size** (every known stream without it; run 51057015768, 56 files: each interior object, and some pairs, of the Windows `bufferless` file, and some objects of two ffmpeg files and one of Microsoft's version 1 files of the second build, lost) Microsoft's decoder overlap-adds the frame after a missing object with the frame before the gap, writes all of it and withholds nothing, so its samples equal those of a decoder that does not reset. The decoder instead treats the frame as after a gap, as with the reservoir: it resets the overlap and withholds the first F/2 + min(L_1, L_p)/2 samples, which depend on the lost frame, and no more (`derived-windows-wma92-stereo-44k-128-bufferless-object-lost.asf`: 2,048 samples that Microsoft's decoder writes; the rest is equal). The `bufferless` file sets variable block lengths but is read with one block size (`wma.variable-blocks-disabled`).
  - **Not covered: variable block lengths without the bit reservoir.** No size is sent again after a gap, so L_p is the last block before the gap and the first block's own size is the one the frame before the gap announced for the lost frame: the span above does not cover every sample that depends on lost input. On crafted version 2 streams only (options 0x010D; no known file is such a stream): where the sizes happen to fit and the lost frame's last block was longer than that of the frame before it, up to 768 wrong samples were written straight after the withheld span, with `asf.object-missing` as the only finding; where the first size is wrong the frame is misread, usually ends in `wma.frame-invalid`, and up to 1,088 wrong samples were written, some frames later; a loss of the first object takes the only reset with it (1,536 wrong samples). What Microsoft's decoder does with the sizes there is not determined.
  - **A short media object without the bit reservoir:** the analyzer counts its frame as lost and withholds the frame after it. What Microsoft's decoder does is not known: the six probes of that case in run 51057015768 were malformed (1,000 bytes of padding stated in packets of 773 bytes, `asf.padding-length`).
- **Errors are no missing input:** a frame that failed to read (an error in the bytes) is no missing input and withholds nothing more.

## Precision

What FFmpeg rounds to single precision, for a cross-check that aims at its last bits (the throwaway decoder above computed in double with these roundings and met FFmpeg within 2.4 × 10⁻⁷):

- the exponent values 10^(v/16), M, m (10^(0.05 t) and its division by M in double, rounded to single, then times N in single), N (for version 1, single(2/L) times √(L/2) rounded to single), the window values (sine of a double argument, rounded to single), the spectrum and the output;
- the line spectral pair curve entirely in single, with w = single(2 cos(single(π/F) × x)) (FFmpeg's angles; π/L with this text's) and the products in the order P = 0.5 × (w − λ_1) … then P × (P × (2 − w)), and the fourth root by a table: the value's exponent field indexes 256 powers 2^(−(e − 126)/4), and its top 7 mantissa bits one of 128 linear pieces of z^(−1/4) on [1/2, 1), interpolated by the remaining 16 bits. The relative error of these pieces is below 2.4 × 10⁻⁶;
- the noise values: the integer rounded to single times single(√3 × single(a) / 2^31);
- the band powers p_j as sums in single in line order, then √(p_j / p_last) and each further factor of m_j rounded to single.

The decoder of this project follows the determinism rules of [CLAUDE.md](../../CLAUDE.md#architecture-rules) instead; the differences from FFmpeg that its own arithmetic gives are of the size above.

## Points to settle against Microsoft's decoder

FFmpeg's choices that the files at hand do not confirm as Microsoft's. Each is a candidate for the first PCM comparison with Microsoft's decoder.

1. **The angles of the line spectral pair curve** (adopted here: the block's own). FFmpeg evaluates the curve of a block of L lines at the angles π x / F of a block as long as the frame, which stretches the lowest 2^−k of the curve over the whole of a short block. On the four 16 kHz mono files of the kit with line spectral pairs (Windows Media Encoder 9, 10 to 16 kbit/s, F = 512), against the source over the samples where the two rules differ (8,697 to 9,214 samples, the short-block frames), the error energy is 48 to 56 with FFmpeg's angles and 3.3 to 6.6 with the block's, against a signal energy of 148 to 159; the whole files' signal-to-noise ratio is 10.5 to 11.8 dB with FFmpeg's and 12.1 to 13.9 dB with the block's. The kit's three 8 kHz files with line spectral pairs have no short blocks, so the two rules give the same output there. ffmpeg's output differs from this rule in the short blocks of streams with line spectral pairs that send exponents in them.
2. **The exponents of version 1 without noise substitution (settled: line x).** FFmpeg takes line x's exponent from line x − 3 there, but from line x with noise substitution; ffmpeg's encoder writes one exponent value for every band of every block, so no fixture told the two apart. The 44.1 kHz stereo 64 kbit/s file `wandue_project_-_king_of_my_castle.asf` of Microsoft's encoder (scale factor exponents, no noise substitution, 4,452,352 samples per channel; see [What Microsoft's output showed](#what-microsofts-output-showed)) does: with line x − 3 the output is 1.4 x 10^-2 RMS from Microsoft's (the signal's RMS is 0.074), with line x it equals Microsoft's to 3.5 x 10^-8 RMS and 6.9 x 10^-7 at the most. This text and the decoder use line x in both versions.
3. **The exponent index across block sizes** ([Exponents of another block size](#exponents-of-another-block-size)) where e > k (settled 2026-12-06): Microsoft's decoder takes the plain index floor(x × 2^k / 2^e) for every line, not FFmpeg's per-segment rounding. The segment rule was never the cause of the largest differences, though: they came from the flat conversion of a channel not coded ([A channel not coded when exponents are sent](#a-channel-not-coded-when-exponents-are-sent)), which only shows with noise substitution.
4. **The fourth root:** FFmpeg's table of linear pieces against the exact root; the two give outputs at most 8.9 × 10⁻⁶ of full scale apart in the kit's files.
5. **The line spectral pair codebook's row 5, entry 10:** −1.40037388 stands between −0.03062936 and −0.25128968 in a row that otherwise falls steadily, where −0.14037388 would fit. In the kit's 14 files with line spectral pairs, entries 10 to 14 of row 5 are never used (nor entries 8 to 14 of row 7, whose second half starts again at −1.10158808 after −1.62033919), so the files cannot tell; the table is kept as it is.

One further difference needs no comparison: FFmpeg's output on damage and at the end of the stream, which the project's own rules set.

## What Microsoft's output showed

Run 45947146147 of `windows-wma-decode.yml` (Windows Server 2025, the Source Reader writing 32-bit float) decoded the committed fixtures of versions 1 and 2. Compared with this text's rules, the throwaway decoder of [Sources](#sources) and FFmpeg's choices:

1. **The two version 1 stereo fixtures** (`external-ffmpeg-wmav1-stereo-44k-128k.wma` and `…-44k-48k.wma`): Microsoft's mid channel equals FFmpeg's; its side channel equals FFmpeg's shifted up by 4 to 20 lines in 15 of 44 blocks of the 128k file (and in fewer of the 48k file), or is lost. Every such block has mid coefficients at lines 1,861 to 1,863, past Microsoft's limit of [Coefficient values](#coefficient-values). With that limit (the mid channel stops there, the reader aligns to the next byte and reads the side channel from there) all 42 compared frames of both files equal Microsoft's to 6 × 10⁻⁷. So the cause is the limit; the three other candidates are as this text states them: the byte alignment after each channel of version 1 (reading without it matches at most 1 of 42 frames), the second codebook of the pair for the second channel of a mid/side block, and the escape's u(g) level and u(f) run.
2. **Frame 8 of `external-windows-wma92-cbr-stereo-22k-32.wma` and its remux:** one block of 128 differs in its side channel, which reuses exponents held from a block of 512 through the block before it, a mid/side block that sent exponents with the side channel not coded. The conversion of [A channel not coded when exponents are sent](#a-channel-not-coded-when-exponents-are-sent) makes the frame equal Microsoft's to 4 × 10⁻⁷, and leaves the other 16 Windows-encoded fixtures as they were (every frame but the end equal to Microsoft's). FFmpeg's source does not convert; this is Microsoft's behavior, not FFmpeg's.
3. **The exponent index where e > k and the flat conversion** (item 3 of [Points to settle](#points-to-settle-against-microsofts-decoder); settled by `external-windows-wma92-cbr-stereo-22k-20-sdk.wma` and its remux, and `external-windows-wma92-cbr-stereo-44k-32-sdk.wma`, Windows Media Audio 9.2 SDK encodes with noise substitution, Microsoft's decoder as of `wmadmod.dll` 10.0.26100.33438, run 47448077179; found from existing records, with no new Windows run):
   - The differences (6 x 10^-4 to 1.5 x 10^-3 RMS) lay in a few frames each: the 22 kHz file's frames at 7 to 8 and 32 to 33 of its output, the 44.1 kHz file's at 3, 4, 8, 9, 30 and 31. Projecting Microsoft's PCM and the analyzer's onto the transform of the first block that differed (a forward MDCT of the output over the block's window, whose scale was fixed on the analyzer's own spectrum, correlation 1.0000), the ratio of Microsoft's mid and side lines to the analyzer's was constant over runs of lines: the exponent codes (steps of 1/16 of a decade) of the lines differed by 0 to 29 in steps that follow the band layout.
   - In every first differing block of the 22 kHz file, a channel that was not coded in the previous block (a block that sent exponents for the other channel only) reused its held exponents: block 9,728 (k = 1, 512 lines) reused the exponents it held of a block of 256 lines, block 35,328 (k = 1) those of a block of 1,024 lines. Adding each ratio to the analyzer's exponent code gave the same number for every line, the held exponents' largest value: Microsoft's decoder had made the channel's exponents flat at that value, for held exponents of a longer block (e < k) as well as a shorter (e > k). With that rule alone (FFmpeg's index) the 22 kHz files differ by 4.9 x 10^-7 RMS (largest 1.1 x 10^-5); with the plain index as well they equal Microsoft's to 1.4 x 10^-7 RMS (largest 8.3 x 10^-7), so they need both rules.
   - On the 44.1 kHz file the flat conversion and the plain index together are needed: with the flat conversion alone it differs by 4.8 x 10^-4 RMS, in the frames where a longer block reuses a shorter block's exponents with the segment rule (14 blocks); with both it equals Microsoft's to 1.7 x 10^-7 RMS (largest 1.0 x 10^-6). The unchained band power of the flagged high bands matches better than the chained one (1.7 x 10^-7 against 1.2 x 10^-6).
   - Files with noise substitution that never convert (the other noise files of the fixtures and the kit) are unchanged. Item 10 settled the two points these files left open (the conversion where e = k, and a channel without noise substitution holding a shorter block's exponents): both are flat.
4. **Version 1's exponent of line x − 3** (item 2 there): settled by Microsoft's own version 1 encoder file: Microsoft uses line x. The file has one exponent per band varying from block to block, which ffmpeg's encoder files lack.
5. **The start of a stream without the bit reservoir:** Microsoft drops F, not 2F ([The output of a stream](#the-output-of-a-stream)); with that, every frame of the 5 ffmpeg-encoded version 2 fixtures without noise substitution and of `derived-ffmpeg-wmav2-tool-name-lavc.asf` equals Microsoft's, and the files with noise substitution match best at the same delay.
6. **Noise substitution:** before 2026-12-05 the fixtures with flagged bands or noise-filled lines differed from Microsoft's in those lines (this text then used FFmpeg's generator). With [The noise generator](#the-noise-generator) found, they equal Microsoft's: 8 x 10^-8 to 1.7 x 10^-7 RMS for the ffmpeg-encoded and the two Windows files that do not reuse a shorter block's exponents, 0.8 to 1.5 x 10^-6 for the 11 files of the kit; the three Windows files that reuse a shorter block's exponents equal it to 1.4 x 10^-7 to 1.7 x 10^-7 RMS once item 3 of [Points to settle](#points-to-settle-against-microsofts-decoder) is settled (they differed by 6 x 10^-4 to 1.5 x 10^-3 before 2026-12-06).
7. **Line spectral pairs:** the three `external-msaudio-*` profiles with options 0 (`stereo-44k-48`, `mono-22k-12`, `mono-8k-8`) have them; their encode options give no variable block lengths, so every block is the frame length and they do not settle item 1 (the angles in short blocks); items 4 and 5 are not examined on them. What they settle is the coefficient limit (item 9) and the noise generator with line spectral pairs (a = 0.04).

8. **Version 1 files of Microsoft's own encoder** (run 46099254803 of `windows-wma-decode.yml`, the three files of `tests/conformance/wma1-microsoft-samples.json`, downloaded, never committed; Microsoft's samples equal the analyzer's counts):
   - `wandue_project_-_king_of_my_castle.asf` (44.1 kHz stereo, scale factor exponents, no noise substitution, cut short): Microsoft's output equals the analyzer's to 3.5 x 10^-8 RMS (largest 6.9 x 10^-7) once the exponent of line x is used (item 4 of this list); with FFmpeg's line x - 3 it is 1.4 x 10^-2. So the exponent offset is settled. The file's walk includes the coefficient limit of version 1 stereo and equals Microsoft's over every frame; whether any frame of it codes past the limit was not measured, so it neither confirms nor refutes the limit's size, which stays as the two ffmpeg-encoded files found it. FFmpeg's output differs from Microsoft's there by 1.4 x 10^-2 RMS.
   - `chrisrock-nosex.asf` (16 kHz mono, line spectral pairs, noise substitution in 99.5 % of its blocks): 1.9 x 10^-2 RMS from Microsoft's with FFmpeg's generator, before [The noise generator](#the-noise-generator) was found; the file was not decoded again after it.
   - `weird_al_yankovic_-_the_saga_begins.asf` (22 kHz stereo, audio spread over packets): Microsoft's decoder reads it (7,402,496 samples per channel), the analyzer does not (`asf.audio-spread`).
   - All three have the bit reservoir off and no variable block lengths, so they say nothing about version 1 with variable block lengths, which stays not determined.

9. **Version 1 files of Microsoft's 1999 encoder, Microsoft Audio Codec 4.00.0.3752** (run 47414442011 of `windows-wma-decode.yml`: the decoder object's samples of the version 1 files and the Source Reader's of the version 2 files, `external-msaudio-*`; the audio packets of the two builds are the same):
   - `stereo-44k-128` (options 1, scale factor codes) and `mono-8k-8` (options 0, line spectral pairs, 512-sample frames, no noise substitution) equal Microsoft's output to 6.9 x 10^-8 and 3.1 x 10^-6 RMS; FFmpeg's decoder differs from it by 4.3 x 10^-2 and 3.7 x 10^-2 RMS (the cause is not examined here: this text is not to be read against FFmpeg's source).
   - `stereo-44k-48` (options 0, line spectral pairs): the limit of [Coefficient values](#coefficient-values) does not apply. Microsoft has coefficients at lines 1,861 to 1,863 in both channels. Without the limit the file equals Microsoft's to 1.3 x 10^-6 RMS, all 46 frames read, 92,160 samples (as Microsoft). The rule was found by comparing the lines of Microsoft's output (a forward transform of its samples per block) with the analyzer's: the mid channel equal everywhere but at lines 1,861 and up, and the side channel, read from the byte after the mid channel's end, wrong from the first loud frame on.
   - `mono-22k-12` (options 0, noise substitution in 43 of 46 blocks): with FFmpeg's generator the coded lines equaled Microsoft's and the noise differed (RMS 2.45 x 10^-2); with Microsoft's generator the file equals Microsoft's to 1.7 x 10^-6 RMS (largest 8.5 x 10^-6).

10. **Crafted streams for the two exponent rules** (run 49290740550 of `windows-wma-decode.yml`, input `exponent_probe`; `scripts/fixtures/windows/make_wma_exponent_probes.py` writes streams of the syntax of [wma-standard-format.md](wma-standard-format.md) in the container of two Windows-encoded files, each in one superframe; Microsoft's output is the Source Reader's floats, compared with the analyzer's decoder with local variants of the conversion, never the shipped path; the committed script is a second set, which this run did not use):
   - **Without noise substitution, held exponents of a longer block (e < k) become flat, not the largest value of each band** (`external-windows-wma92-cbr-stereo-22k-32` as the template, 1,024 samples, exponents that vary by up to 42 steps between neighboring bands, held from a block of 512 by a block of 256 whose second channel is not coded, reused by the next block): Microsoft's output equals the flat reading to 2 x 10^-8 RMS in both channels (with mid/side, and without it, where only the channel not coded differs), and differs from the band reading by 0.075 to 0.09 RMS (the signal's RMS is 0.08 to 0.1). The shipped decoder's band reading is therefore not Microsoft's. The committed Windows files cannot tell the two apart: with either reading the Windows fixtures equal Microsoft's to the same figures (the held values of their conversions do not vary within a band). The conversion also happens without mid/side.
   - **With noise substitution, e < k stays flat** (control, `external-windows-wma92-cbr-stereo-22k-20-sdk` as the template): the flat reading is closer to Microsoft's than the band reading or none (0.008 RMS against 0.045 and 0.05). What remains, 0.008 RMS, lies in one line, the first of the three high bands of the block of 256 (1 line wide, not flagged, no coded coefficient on it), which Microsoft's decoder dequantizes differently from the analyzer; the cause is not examined, and no other line differs.
   - **Run 2 (49295216443, the generator's committed set: every case in one frame, no silent block between the blocks of a case) decoded every file to the end, and answered both questions: the conversion is flat in every case.** Per file, RMS against Microsoft's output of the flat reading, and of the reading the decoder had:
     - Held exponents of a shorter block (e > k) without noise substitution: flat equals Microsoft's to 2 x 10^-8 RMS in all five files (mid/side with channel 1 or 2 not coded, left/right, and two sizes apart at 44.1 kHz in a frame of 2,048); no conversion differs by 0.047 to 0.065 RMS and the band reading by 0.033 to 0.062.
     - Held exponents of the block's own size (e = k) without noise substitution: flat, 3 x 10^-8 (no conversion: 0.048). With noise substitution: flat in all three files (channel 2 not coded with mid/side, channel 1 not coded, left/right), 4 x 10^-8 to 2 x 10^-6 against 0.037 to 0.041 for no conversion; the 0.004 that remains in two of them is the line below.
     - Held exponents of a longer block (e < k) without noise substitution: flat again, 2 x 10^-8 (band reading 0.037). The controls with noise substitution (e < k and e > k) keep Microsoft's flat conversion at the same 0.004 floor.
     - That floor, 0.004 RMS in every noise substitution file, is the line of item 10's second bullet (the first high band of a block of 256, 1 line wide and not flagged); its cause was found later (the line uses the next band's exponent, [development.md](../development.md#where-our-samples-differ-from-microsofts), rule 4) and does not depend on the conversion.
   - **So Microsoft's rule is one rule:** a block that sends exponents and leaves a channel uncoded sets every line of that channel's held exponents to their largest value, whatever the held block's size (shorter, equal or longer), with or without noise substitution, with or without mid/side, for either channel; the later blocks that reuse them read that one value. Version 1 and line spectral pair streams are not probed.

## Not determined

- **Version 1 with variable block lengths:** besides the band lists of [wma-standard-format.md](wma-standard-format.md#not-determined), sizes other than 0 have no high bands, so with noise substitution FFmpeg writes the lines from s to S_k and then the noise of the lines from E_k on directly after them, and the lines between are left from an earlier block. No file of this kind is at hand.
- **Version 2 at 49,048 Hz and above:** where a size's band list stops short of E_k, its high bands do too, and the same shift occurs. No file is at hand.
- **Microsoft's noise level of the flagged bands against a:** the flagged bands divide by the nominal a (0.02 or 0.04), which the files that flag bands (`mono-22k-12`, the kit) confirm to 10^-6; whether the constant is 2.5 × a or comes from elsewhere is not known.
- **What the coefficient limit depends on:** scale factor codes (bit 0 of the encode options) is the one condition that separates the files at hand (one stereo file with line spectral pairs); a stereo file with line spectral pairs from another encoder, or with scale factor codes and other options, is not at hand.
- **The noise probe's first block:** on `derived-ffmpeg-wmav1-noise-probe-mono-22k`, Microsoft's decoder writes 43,008 samples and the analyzer 44,032: the output of Microsoft's first block is missing, while for the file the probe is made from, with the same packet layout, the counts are equal ([above](#the-noise-generator)). Why is not known.
- Whether the previous size read after a reset can differ from the block before in a real file, and what Microsoft does then.

## Implementer's sources

[Implementer's sources](wma-standard-format.md#implementers-sources) of the format description apply unchanged, with these additions.

**Never read, whatever the folder:**

- the scratch folder `wmadesc-standard-decoding` and the cache folder `.cache/wmadesc-standard-decoding` (FFmpeg's sources and the throwaway decoder of this supplement);
- FFmpeg's `libavutil` (the transform and vector helpers) as well as `libavcodec`.

**Safe:** this document, and the sources the project's other decoders use for generic parts (the transform's definition above is complete; any fast algorithm for it may be used).

**Tables:** `Tables.cs` holds every table the decoder needs but the line spectral pair codebook. It is format data under the same rule as the others ([development.md](../development.md#where-the-format-tables-come-from)): the array `ff_wma_lsp_codebook` of `libavcodec/wmadata.h`, ten rows of 16 single values (rows 0, 8 and 9 use their first 8), which `scripts/fixtures/wma_tables.py` can extract with the others; the window, the powers of ten and the transform's cosines follow from the formulas above, and the noise generator is Microsoft's ("The noise generator").
