# Windows Media Audio Voice: decoding supplement

**Status:** written on 2026-11-30, and compared with Microsoft's PCM the same day, by a Claude agent (Opus) that read FFmpeg 6.1.1's LGPL WMA Voice decoder, its tables and the library code it calls for the reconstruction, and the postfilter of FFmpeg 5.1.4 (listed under [Sources](#sources)). The text was checked against ffmpeg as a black box, against Microsoft-encoded files and against the signals they were encoded from. It contains no code. Whoever implements the decoder must not read FFmpeg's `wmavoice.c`, `wmavoice_data.h`, `acelp_vectors.c`, `acelp_filters.c`, `celp_filters.c`, `lsp.c`, `float_dsp.c`, `sinewin_tablegen.h`, `libavutil/tx*` or the 5.1.4 files `dct.c` and `rdft.c`, nor any other FFmpeg source or copy, nor the files and folders [Implementer's sources](#implementers-sources) marks as not safe. FFmpeg serves only as a black-box cross-check, and Microsoft's decoder is the reference (item 7 of 0.5 in [plan.md](../plan.md#05-aac-and-wma)).

This is the clean-room supplement that decision 12 of [lossy-decoders.md](lossy-decoders.md#decisions) asks for. It continues [wma-voice-format.md](wma-voice-format.md), which describes the packets, superframes and frames down to the widths of their fields and the pitch state, and uses its conventions and terms (R, A, Pmin, Pmax, D, P, a0 to a3, H, DP, Rb, BP, B, q, d, L, c, p_n, superframe, frame, block, residual and independent LSPs). It describes how a decoder turns the fields into samples:

- the LSPs, their dequantization, interpolation and conversion to a synthesis filter;
- the excitation: the pitch, the adaptive codebook, the fixed codebooks (silence, the hardcoded codebook, pulse sets and pitch-adaptive window pulses), the gains and their prediction;
- the synthesis filter and the postfilter with its options;
- the output of a superframe and of a stream, and what a lost superframe takes with it;
- the arithmetic for a deterministic decoder, and the cost in work units.

It states FFmpeg 6.1.1's computations as the rule. FFmpeg 6.0 moved the postfilter's denoise filter to a new transform library, and the port changed what it computes ([The denoise filter](#the-denoise-filter)); Microsoft's PCM is closer to the 6.1.1 reading than to the earlier one on every Windows fixture, so the 6.1.1 reading is the rule and the earlier one is recorded only as rejected. Neither matches Microsoft's decoder closely: this text's output, as FFmpeg's, is 15 to 23 dB from Microsoft's ([What Microsoft's output showed](#what-microsofts-output-showed)); the difference starts in the first frame and is not confined to the postfilter; it arises after the synthesis, in a filter and a gain control that the probe runs located ([What the probe runs showed](#what-the-probe-runs-showed)) and whose rule is not determined.

## Sources

**Read (FFmpeg 6.1.1, the release `scripts/fixtures/ffmpeg_sources.py` pins, archive SHA-256 `8684f4b0…`; the files outside its `FILES` list were taken from the same archive):**

- `libavcodec/wmavoice.c`: the LSP dequantization and stabilization, the frame pitch and block pitch, the excitation of every frame type, the gains and their prediction, the synthesis, the postfilter, the superframe's output and the state kept across superframes and failures.
- `libavcodec/wmavoice_data.h`: the tables ([Tables](#tables)).
- `libavcodec/acelp_vectors.c`, `acelp_filters.c`, `celp_filters.c` and `lsp.c`: the fixed vector, the fractional delay interpolation, the tilt compensation, the second order filter, the synthesis and inverse filters, and the conversion of LSPs to filter coefficients.
- `libavutil/float_dsp.c`: the scalar product; `libavcodec/sinewin_tablegen.h`: the sine window; `libavutil/tx.h` and `tx_template.c`: the transforms of the denoise filter (real DFT, DCT-I, DST-I).

**Read (FFmpeg 5.1.4, archive SHA-256 `54383bb8…9063`, downloaded to the session's cache; only these three files were kept there):** `libavcodec/wmavoice.c` (only the denoise filter, which is all that differs from 6.1.1's reconstruction), `dct.c` and `rdft.c`.

**Black box:** the transforms of the denoise filter were also measured by running Ubuntu 24.04's `libavutil.so.58` (58.29.100, the build ffmpeg 6.1.1 uses) on unit vectors; the formulas of [The denoise filter](#the-denoise-filter) reproduce its outputs to within the rounding of single precision.

**Test files** (45 streams):

- The six Windows-encoded fixtures `tests/fixtures/asf/external-windows-wmavoice-*.wma` of [wma-voice-format.md](wma-voice-format.md#sources) (wmvcore 12.0.26100; 4, 5 and 8 kbit/s at 8 kHz with 10 LSPs, 16 kbit/s at 16 kHz with 16 LSPs; tones and a speech-like signal). All have the postfilter on, a DC level of 1 or 3 and denoise strengths 3, 7 and 9, one with tilt correction.
- The 28 hand-built fixtures `voice-*.asf`. Their excitation fields are random, so their output is noise-like, but they exercise what no real file does: independent LSPs, the second LSP quantizer and default modes, 11,025 Hz, DC levels 9 and 15 (the DC filter), denoise strength 11 with tilt correction, the postfilter off, and every frame type (the real files have no frame of types 8, 9, 10 and 14).
- The 11 public files of [wma-voice-format.md](wma-voice-format.md#sources) (`tests/conformance/wmavoice-samples.json`, checked against their hashes): Microsoft's speech codec samples at 7, 11 and 19 kbit/s, a cut file, a file with music superframes and a video file with a Voice track. They contain silence frames (the Windows fixtures have none), hardcoded frames and the pitch-adaptive window pulses.

**How the text was checked:**

- The author wrote a throwaway decoder from this description (Python, in the session's scratch folder, not committed: it was written by someone who read FFmpeg and must not reach the implementer). It walks the packets in the simple way that holds for undamaged streams, and rebuilds the samples by the rules below, in double precision except where single precision is named.
- **Against ffmpeg 6.1.1, with the 6.1.1 reading of the denoise filter:** the six Windows fixtures at 60 to 116 dB signal-to-difference ratio, the hand-built valid streams at 82 to 127 dB, and the public files at 39 to 115 dB.
  - The differences are isolated episodes of a few half frames that decay within about 20 half frames (where the throwaway's double precision and FFmpeg's single precision fall on different sides of a decision of the postfilter: a rounded table or phase index, or the choice of the smoothing lag, within 10⁻⁴ of a tie). The largest is one episode in the three 7 kbit/s archive files (copies of one encode), up to 16% of the peak at half frames 1,603 to 1,619, which no tracked decision explains; FFmpeg's single precision synthesis filters, evaluated in another order, are the likely cause.
  - Outside such episodes the throwaway and ffmpeg agree to within 10⁻⁴ of the peak.
  - Not compared: the last superframe of `external-windows-wmavoice-cbr-mono-8k-8-speech.wma` and `streaming_CBR-19K-timecomp.wma`, which FFmpeg reads from old cache bytes ([wma-voice-format.md](wma-voice-format.md#ffmpegs-implementation-choices)); the hand-built damaged fixtures and the cut and music files beyond the point where the throwaway's simplified packet walk departs from FFmpeg's (a matter of the walk, which the format description covers).
- **With the 5.1.4 reading of the denoise filter** the output differs from ffmpeg 6.1.1's by 13 dB signal-to-difference ratio on the 5 kbit/s tone fixture. That reading could not be checked against an FFmpeg 5.1.4 build (none was available to the session); it rests on the reading of its source and on the transforms' definitions, which an emulation of `dct.c` and `rdft.c` confirmed.
- **Against the signals the files were encoded from:** the speech fixtures correlate with their source at 0.55 to 0.73 (a low bitrate speech coder), aligned at lag −2 (8 kbit/s), −4 (16 kbit/s) and +58 and +59 samples (4 and 5 kbit/s: the output is later than the source). Neither reading of the denoise filter is clearly closer to the source: on the three speech fixtures compared, the 6.1.1 reading gives a log-spectral distance 0.3 to 1.1 dB lower, the 5.1.4 reading a correlation up to 0.01 higher in two of them.
- **Against Microsoft's decoder:** its PCM of the six Windows fixtures (run 46400567394) is 15.1 to 23.2 dB from ffmpeg 6.1.1's output, at lag 0 and with the same sample counts, and 11.3 to 19.6 dB from the 5.1.4 reading's ([What Microsoft's output showed](#what-microsofts-output-showed), with the figures in [wma-voice-decoding-microsoft.md](wma-voice-decoding-microsoft.md)).

## Conventions

Those of [wma-voice-format.md](wma-voice-format.md#conventions), and:

- K is the LSP count (10 or 16). An LSP is an angle in radians, 0 to π (FFmpeg calls the angle an LSF and its cosine an LSP).
- A frame has 160 samples, its B blocks 160/B each. Positions i count within the superframe (0 to 479), within a frame or within a block, as stated.
- e(i) is the excitation, s(i) the synthesis output, both with their history before the superframe: e reaches back Pmax + 8 samples, s K samples.
- trunc(x) rounds toward zero; round(x) rounds to the nearest integer, halves to even (FFmpeg's `lrint`); floor(x) toward minus infinity. clip(x, a, b) limits x to a … b.
- Integer divisions of signed values round toward zero.
- "Single" is IEEE single precision, "double" IEEE double precision.

## Tables

The decoder needs these arrays of FFmpeg 6.1.1's `wmavoice_data.h`, format data with an implementation as their only public source, generated as `scripts/fixtures/wma_tables.py` generates the other WMA tables ([development.md](../development.md#where-the-format-tables-come-from)):

| Array | Values | Use |
| --- | --- | --- |
| `wmavoice_dq_lsp10i` | 3,840 bytes: stages of 256, 64, 32 and 32 rows of 10 | independent LSPs, 10 |
| `wmavoice_dq_lsp10r` | 5,120 bytes: stages of 128, 64 and 64 rows of 20 | residual LSPs, 10 |
| `wmavoice_dq_lsp16i1`, `i2`, `i3` | 1,600, 960 and 768 bytes: stages of 256 and 64 rows of 5, 128 and 64 rows of 5, 128 rows of 6 | independent LSPs, 16 |
| `wmavoice_dq_lsp16r1`, `r2`, `r3` | 1,280, 1,280 and 1,536 bytes: 128 rows of 10, 10 and 12 | residual LSPs, 16 |
| `wmavoice_lsp10_intercoeff_a`, `_b` | 32 × 2 × 10 singles each | residual LSP interpolation, quantizer mode 0 and 1 |
| `wmavoice_lsp16_intercoeff_a`, `_b` | 32 × 2 × 16 singles each | the same for 16 LSPs |
| `wmavoice_mean_lsf10`, `wmavoice_mean_lsf16` | 2 × 10 and 2 × 16 doubles | mean LSPs, by the default mode |
| `wmavoice_std_codebook` | 1,000 singles | silence and hardcoded excitation |
| `wmavoice_gain_silence` | 256 singles | silence gain |
| `wmavoice_gain_universal` | 64 singles | hardcoded block gain |
| `wmavoice_gain_codebook_acb`, `_fcb` | 128 singles each | adaptive codebook gain, and the logarithm of the fixed codebook gain's correction |
| `wmavoice_ipol1_coeffs` | 153 singles (17 phases × 9) | interpolation filter of the pitch per frame |
| `wmavoice_ipol2_coeffs` | 32 singles (4 phases × 8) | interpolation filter of the pitch per block |
| `wmavoice_energy_table` | 128 singles: 1.071575641632 × 1.0331663^(n − 127) | denoise filter magnitudes |
| `wmavoice_denoise_power_table` | 12 × 64 singles: ((y + 6.9)/64)^(0.025 (x + 1)) | denoise filter gains, by the denoise strength x |

- The last two match their formulas (the comments' formulas, rounded to single: the energy table exactly, the power table within 6 × 10⁻⁸); the tables decide.
- A row of a dequantization table holds unsigned bytes. Every stage is laid out after the one before it in the same array.
- Besides the three tables of `VoiceTables.cs` that the reader has, everything else the decoder needs is a constant in this text.

## Decoder state

| State | Initial value | Changed by |
| --- | --- | --- |
| previous LSPs Λ (the third frame's LSPs of the last superframe) | Λ_k = π (k + 1)/(K + 1) | every superframe |
| excitation history: the last Pmax + 8 samples of e | 0 | every superframe |
| synthesis history: the last K samples of s | 0 | every superframe |
| gain prediction errors E_0 … E_5 | 0 | every block (cleared by silence and hardcoded blocks) |
| pitch state (the last pitch L, the last adaptive codebook kind, the pitch step δ of the last frame with a pitch per frame) | L = 40, kind none, δ = 0 | every frame ([wma-voice-format.md](wma-voice-format.md#pitch-state)) |
| silence gain | 0 | every silence frame |
| next pulse offset of the window pulses | 0 | every window pulse block |
| frame counter | 0 | every frame, modulo 65,535 |
| postfilter: gain control memory, DC filter memory (2 values), the inverse filter's history (Pmax + 8 samples), the resynthesis history (K samples), the denoise filter's tail (up to 47 samples) | 0 | every half frame, where the postfilter is on |

- Everything in the table crosses superframes, packets and media objects.
- The histories of e and s, and Λ, are committed only when a superframe is decoded whole. The others change frame by frame and half frame by half frame as the frames are decoded, also in a superframe that later fails ([Errors, gaps and withheld output](#errors-gaps-and-withheld-output)).

## Superframe

For each superframe that is read (speech bit 1; music superframes are not decoded):

1. Read the sample count if present ([wma-voice-format.md](wma-voice-format.md#superframe)); n_s = it, or 480.
2. With residual LSPs, read them and compute the three frames' LSPs ([LSPs](#lsps)).
3. For each of the three frames: with independent LSPs, read the frame's LSPs; then decode the frame ([Frame](#frame)), with the LSPs of the frame before (Λ for the first frame) as its start LSPs.
4. Skip the additional data.
5. If the reading went past the bits the superframe is read from, the superframe fails ([Errors, gaps and withheld output](#errors-gaps-and-withheld-output)).
6. Commit: Λ becomes the third frame's LSPs, and the histories keep the last Pmax + 8 samples of e, the last K of s and the last Pmax + 8 of the postfilter's inverse filter output.
7. Output the first n_s of the 480 samples.

## LSPs

### Dequantization

A set of K LSPs is read as stage indexes v_j (the widths below), and each LSP is the sum over the stages of base_j + mul_j × T_j(v_j, k), with T_j(v, k) the byte at row v, column k of stage j. The constants (π times the bases):

| Set | Widths | Stage tables and row lengths | mul_j | base_j / π |
| --- | --- | --- | --- | --- |
| 10 independent (24 bits) | 8, 6, 5, 5 | `dq_lsp10i`, 10 | 5.2187144800e-3, 1.4626986422e-3, 9.6179549166e-4, 1.1325736225e-3 | −0.215522, −0.061646, −0.033486, −0.057408 |
| 10 residual (24 more bits) | 5 (interpolation index), 7, 6, 6 | `dq_lsp10r`, 20 | 2.5807601174e-3, 1.2354460219e-3, 1.1763821673e-3 | −0.107448, −0.052706, −0.051634 |
| 16 independent (34 bits) | 8, 6 (LSPs 0 to 4); 7, 6 (5 to 9); 7 (10 to 15) | `dq_lsp16i1` (5), `i2` (5), `i3` (6) | 3.3439586280e-3, 6.9908173703e-4; 3.3216608306e-3, 1.0334960326e-3; 3.1899104283e-3 | −0.127576, −0.024292; −0.128094, −0.032128; −0.129816 |
| 16 residual (26 more bits) | 5 (interpolation index), 7, 7, 7 | `dq_lsp16r1` (10 values), `r2` (10), `r3` (12) | 1.2232979501e-3, 1.4062241527e-3, 1.6114744851e-3 | −0.055830, −0.052908, −0.054776 |

All in double. M_k is the mean LSP of `wmavoice_mean_lsf10` or `16`, row by the LSP default mode.

**Independent LSPs** (a set per frame): the frame's LSPs are the dequantized set plus M, then stabilized.

**Residual LSPs** (one set per superframe, 48 or 60 bits): the independent part gives I_k (dequantized, without M); then the interpolation index t (5 bits) and the residual stages give 2K values r_0 … r_(2K−1) (for 16 LSPs, `r1` gives r_0 to r_9, `r2` r_10 to r_19, `r3` r_20 to r_31). With O_k = Λ_k − M_k, Δ_k = O_k − I_k and the interpolation table `intercoeff_a` (quantizer mode 0) or `_b` (mode 1) at row t:

- third frame: I_k + M_k;
- first frame: M_k + (C(t, 0, k) × Δ_k + I_k) − r_(2k);
- second frame: M_k + (C(t, 1, k) × Δ_k + I_k) − r_(2k+1);

each then stabilized. C is single and is widened to double.

### Stabilization

In this order, in double, on a set of K LSPs:

1. λ_0 becomes max(λ_0, 0.0015 π); then for k = 1 to K − 1, λ_k becomes max(λ_k, λ_(k−1) + 0.0125 π); then λ_(K−1) becomes min(λ_(K−1), 0.9985 π).
2. If any λ_k is then below λ_(k−1), sort the set in ascending order.

### Interpolation and the filter coefficients

Block b of B (counted from 0) of a frame with start LSPs Λ′ and end LSPs λ uses ω_k = Λ′_k + ((b + 0.5)/B) × (λ_k − Λ′_k), and its synthesis filter is the one of x_k = cos ω_k (double):

- Two polynomials of degree K/2 by their first K/2 + 1 coefficients: F_1 from x_0, x_2, …, x_(K−2) and F_2 from x_1, x_3, …, x_(K−1), each the product of (1 − 2 x z⁻¹ + z⁻²) over its values. FFmpeg builds them by the usual recursion, in double.
- The filter coefficients, rounded to single: for j = 0 to K/2 − 1, with f1_j and f2_j the coefficients of z⁻ʲ, a_j = ½ ((f1_(j+1) + f1_j) + (f2_(j+1) − f2_j)) and a_(K−1−j) = ½ ((f1_(j+1) + f1_j) − (f2_(j+1) − f2_j)).
- A(z) = 1 + Σ a_j z^−(j+1). The synthesis filter is 1/A(z).

## Frame

For each frame, in this order: its type, the pitch per frame where its type has one, the silence gain or the window pulse offsets ([wma-voice-format.md](wma-voice-format.md#layout)), then each block's fields and its excitation and synthesis, then the postfilter of its two halves, then the pitch state ([wma-voice-format.md](wma-voice-format.md#pitch-state)) and the frame counter.

### Pitch per frame

For types 2 to 7, with c the frame pitch and L the last pitch after its possible reset to c ([wma-voice-format.md](wma-voice-format.md#pitch-state)):

- the block pitches p_n of that section;
- the pitch step δ = trunc((c − L) × 65,536 / 160);
- for the adaptive codebook, a pitch for each sample: at position a in the frame (0 to 159), the pitch in 1/65,536 samples is π_a = L × 65,536 + δ × a.

### Pitch per block

For types 8 to 16 the block's value v (its BP-bit field, or the delta form of [wma-voice-format.md](wma-voice-format.md#pitch-state)) gives the pitch in quarter samples, Q:

- v < s1: Q = 4 a0 + v;
- else v′ = v − s1 < s2: Q = 4 a1 + 2 v′;
- else v″ = v′ − s2 < s3: Q = 4 (a2 + v″);
- else Q = 4 a3.

The block's integer pitch is floor(Q / 4) (the p_n of the format description), its fraction Q mod 4.

### Excitation of a block

Every block of b_s = 160/B samples:

**Silence (type 0, one block):** e(i) = S[r + i] × g_s for i = 0 to 159, with S the standard codebook, g_s the frame's silence gain (`gain_silence` at its 8-bit index) and r = ρ(frame counter, 0, 160). The gain prediction errors become 0.

**Hardcoded (type 1):** e(i) = S[r + i] × g_u, with r the block's 8-bit start and g_u = `gain_universal` at its 6-bit index. The gain prediction errors become 0.

**ρ(f, b, n)**, the start in the codebook for silence: x = 1,877 b + f, less 65,535 where it is 65,535 or more; y = x mod 9; z = floor(49,995 x / (5 y + 6)) mod 65,536; ρ = z mod (1,000 − n). (FFmpeg computes z with a table of reciprocals; it equals this formula for every x.)

**Pulse sets and window pulses (types 2 to 16):** a fixed vector u(i), the adaptive codebook vector v(i) and the gains, below; e(i) = g_a × v(i) + g_f × u(i), each product and the sum rounded to single.

### The fixed vector

u starts at 0 over the block. Each pulse is a position x and a sign; a pulse adds its sign at x, and a repeated pulse also at x + P, x + 2P, … while below b_s, with P the block's integer pitch. Pulses at the same position add up.

**Pulse sets** (types 3 to 16): for m = 0 to 4: a sign bit (1 gives +1, 0 gives −1), a position field f1 (q bits): a pulse at m + 5 f1; and for m < d a second field f2: a pulse at m + 5 f2 whose sign is the opposite where f1 < f2 and the same otherwise. None of them repeats.

**Window pulses** (type 2, two blocks of 80), with the window index i and the block pitches p_0, p_1:

1. **Offsets** (once per frame): the spread r_w = 24 where min(p_0, p_1) > 32, else 16. o = `StartOffsets[i]`, plus p_0 until it is not negative. n_0 = trunc((p_0 − 1 + 80 − o) / p_0) and f_0 = o − r_w/2; then o′ = o + n_0 p_0, n_1 = trunc((p_1 − 1 + 160 − o′) / p_1) and f_1 = o′ − (160 + r_w)/2. Where `StartOffsets[i]` < 80: while f_1 − p_1 + r_w > 0, f_1 decreases by p_1; and where `StartOffsets[i]` < 0 also: while f_0 − p_0 + r_w > 0, f_0 decreases by p_0. (n_0 and n_1 may be 0 or negative, which means no pulses.)
2. **First pulse set** of block β (12 bits; 10 in block 0 where the index was extended), value w:
   - where n_β > 0: with r_w = 24, three pulses (3 bits of position and a sign bit each), with 16 four pulses (2 bits and a sign bit each). Pulse m, for m from the last down to 0, takes the lowest (sign bit and position) group of w, which is then shifted out: its position is (group's position bits) × (pulse count) + m + f_β, plus the block pitch until it is not negative; its sign is −1 where the sign bit is set. A pulse whose position is 80 or more is dropped. These pulses repeat.
   - else: t = floor((w mod 512) / 2); where t < 79, step 1 and j = t + 1; where t < 156, step 3 and j = t − 76; where t < 231, step 5 and j = t − 151; else step 7 and j = t − 224. Two pulses that do not repeat: at j − step with sign σ (−1 where bit 9 of w is set, else +1), and at j with σ, negated where bit 0 of w is set.
3. **Second pulse** of block β: a pulse index (5 bits in block 0 and 3 in block 1 where n_0 > 0, else 4 bits), a sign bit and the 7-bit gain index.
   - A start o_β: f_β, plus the block pitch P while o_β + r_w < 1 (only where n_β > 0); then, where n_0 > 0, the range is 32 in block 0 and 8 in block 1, and in block 1 with n_1 > 0 the start is the next pulse offset kept from block 0 instead; where n_0 ≤ 0 the range is 16. The search starts at o_β − range/2 where n_β > 0, else at 0.
   - Positions 0 to 79 are free except, where n_β > 0, the r_w positions from each o_β + k P (k ≥ 0, below 80), clipped to the block.
   - Then, for each search position from the start on (one at a time): add P while it is negative; where it is 80 or more, take the first free position of the block instead; if that position is free, it is taken (no longer free) and counts. The index-th + 1 taken position is the pulse (index 0 is the first taken). Where no position is free when one is needed, the block is concealed (below).
   - The pulse repeats; its sign is −1 where the sign bit is set.
   - The next pulse offset becomes P − ((80 − x) mod P) for the pulse's position x, or 0 where (80 − x) mod P is 0.
4. **Concealed block:** e(i) = S[ρ(frame counter, β, 80) + i] × g_s with the frame's last silence gain (0 if no silence frame has been decoded); the sign bit and the gain index are skipped, the gain prediction errors are left as they are, and the adaptive codebook is not built.

### Gains and their prediction

From the block's 7-bit index j, in single precision:

- g_f = exp(Σ_m E_m w_m − 5.2409161640 + F[j]), with w = (0.8169, −0.06545, 0.1726, 0.0185, −0.0359, 0.0458), F = `gain_codebook_fcb`, the sum taken from m = 0 up;
- g_a = `gain_codebook_acb`[j] (0.05 to 1.36);
- then E moves up by 8/B places (4 for two blocks, 2 for four, 1 for eight; the oldest drop out) and the first 8/B places take clip(F[j], −2.9957322736, 1.6094379124) (ln 0.05 and ln 5).

### The adaptive codebook

v(i) for the block's positions, written into the excitation buffer in place, one sample after another, so that where the pitch is shorter than the block, later samples read the block's own earlier values of v (before the gains are applied); earlier blocks are read as their final excitation.

**Pitch per frame (types 2 to 7):** the block is cut into runs; each run uses one integer pitch T and phase φ:

- at the run's first sample (position a in the frame): T = floor((π_a + 28,671) / 65,536) and the phase index φ = floor((8 (T × 65,536 − π_a) + 360,448) / 65,536), which lies in 1 to 8;
- the run's length: the rest of the block where δ = 0; else, with I = 8 (T × 65,536 − π_a) + 360,448 and N = I rounded down to a multiple of 65,536 (δ > 0) or I + 65,536 rounded down so (δ < 0), the length is clip(trunc(trunc((I − N) / δ) / 8), 1, the rest of the block);
- v(i) = Σ_(k=0..8) e(i − T + k) × h1[17 k + φ] + e(i − T − k − 1) × h1[17 (k + 1) − φ], with h1 = `ipol1_coeffs`, in single, the terms added in that order.

**Pitch per block (types 8 to 16):** with the block's pitch in quarter samples Q = 4 T + φ:

- φ = 0: v(i) = e(i − T);
- else v(i) = Σ_(k=0..7) e(i − T + k) × h2[4 k + φ] + e(i − T − k − 1) × h2[4 (k + 1) − φ], with h2 = `ipol2_coeffs`.

The interpolation reads up to Pmax + 8 samples back, the length of the excitation history.

### Synthesis

Each block's excitation goes through 1/A(z) of its interpolated LSPs: s(i) = e(i) − Σ_(k=1..K) a_(k−1) s(i − k), in single, with the history of s (the earlier blocks, then the synthesis history). Silence and hardcoded blocks are filtered too.

Without the postfilter (flag bit 0 clear), the frame's output is s.

## Postfilter

Where the postfilter is on, each frame's 160 samples are filtered in two halves of 80. Both halves use the frame's fixed codebook kind and the integer pitch of its first block, P_0; the first half uses the filter A′(z) of the LSPs ½ (Λ′_k + λ_k), the second the filter of λ_k (the frame's end LSPs), each converted as above. For each half:

1. **Inverse filter:** ε(i) = s(i) + Σ_(k=1..K) a′_(k−1) s(i − k), in single, using the frame's s and its history; ε is kept in its own history of Pmax + 8 samples, committed with the superframe.
2. **Smoothing** (window pulses and pulse sets only): over the lags l from max(Pmin, P_0 − 3) to min(Pmax, P_0 + 3), at least the first, the correlation C_l = Σ_(i<80) ε(i) ε(i − l); the first lag with the largest C_l above 0 is taken, with the energy G = Σ ε(i − l)². Where no C_l is above 0 or G is 0, there is no smoothing. Else γ = G / (G + 0.6 C_l) where C_l ≤ G, else 0.625, and the input of the next step is ε(i − l) + γ (ε(i) − ε(i − l)); otherwise it is ε.
3. **Resynthesis:** y′ = the input through 1/A′(z), with the postfilter's own history of its last K outputs (taken before the denoise filter).
4. **Denoise filter** ([The denoise filter](#the-denoise-filter)), giving y″.
5. **Gain control:** with σ_s = Σ |s(i)| over the half's speech before the postfilter and σ_y = Σ |y″(i)|, g = 0 where σ_y = 0, else 0.01 σ_s / σ_y; then for each sample the memory μ becomes 0.99 μ + g and the output is y″(i) × μ.
6. **DC filter** (DC level above 8 only): a second order filter with gain 0.93980580475, zeros −1.99997 and 1.0 and poles −1.9330735188 and 0.93589198496: t = 0.93980580475 x − (−1.9330735188) m_0 − 0.93589198496 m_1, out = t + (−1.99997) m_0 + 1.0 m_1, then m_1 = m_0 and m_0 = t.

### The denoise filter

For a silence frame the half passes unfiltered: y″ = y′ plus the tail kept from the half before (added to its first samples), and no new tail is kept. For every other frame, with R = 47 (min(127 − 80, 80 − 1)):

1. **Tilted inverse filter:** a sequence of 128 values t = (1, a′_0, …, a′_(K−1), 0, …); with τ_1 = 0.7 × tf(a′, K), t_k becomes t_k − τ_1 t_(k−1) for k = K + 1 down to 1. Here tf(c, n) = (c_0 + Σ_(k=0..n−2) c_k c_(k+1)) / (1 + Σ_(k=0..n−1) c_k²).
2. **Spectrum:** T = the 128-point DFT of t (T_k = Σ t_n e^(−2πi kn/128)), and 65 log powers ℓ_0 = log10((Re T_0)²), ℓ_k = log10 |T_k|² for k = 1 to 63, and ℓ_64 (below: the two readings differ). max and min over the 65 values, with max starting at −15 and min at 15; ρ = max − min.
3. **Gains:** κ = 5/13 for a hardcoded frame and 5/14.7 for the others; for k = 0 to 64, with x = the denoise strength: w_k = Pow[x][max(0, round((max − ℓ_k) × 64/ρ − 1))] (`denoise_power_table`); the angle value θ_k = w_k × ρ κ × 8 ln 10/π; the magnitude index m_k = trunc(clip((w_k ρ κ − 0.0295) × 70.570526123, 0, 2^30)) and G_k = Energy[m_k] where m_k ≤ 127, else Energy[127] × 1.0331663^(m_k − 127).
4. **Phases:** φ = DST(DCT(θ)) (below), 65 values φ_0 … φ_64.
5. **Phase index** of a value z: n = clip(trunc(z), −255, 255) and the angle α = (|n| + 0.5) π/512; it gives cos α and a sine that is sin α for n ≥ 0 and −sin α for n < 0. FFmpeg takes them from a 511-entry table made from a sine window of 512 (sin((j + 0.5) π/512), single).
6. **Coefficient spectrum** H, 65 bins: H_0 = G_0 cos α(φ_64); the last value Ω = G_64 cos α(φ_64 − 2 φ_63); for k = 1 to 63, H_k = G_k (cos α + i sine) of the index of (−1)^k φ_64 − 2 φ_(k−1) (so −φ_64 for odd k, +φ_64 for even k). Then the bins and the last value are placed as the readings say.
7. **Coefficients:** c = the inverse DFT of H (below), c_n = 0 for n ≥ R. FFmpeg, where the tilt correction flag is set, sets c_(R−1) = 0, τ_2 = −1.8 × tf(c, R − 1), and makes c_n into c_n − τ_2 c_(n−1) for n = R − 1 down to 1; Microsoft's decoder ignores the flag, and so does this decoder (decided by the lead on 2026-12-23; [development.md](../development.md#where-our-samples-differ-from-microsofts), rule 3). Then c_n is multiplied by (1/64) / sqrt(Σ_(n<R) c_n²).
8. **Filtering:** y′ (80 samples) is convolved with c (R taps); the 126 outputs are scaled as the readings say. The first 80, plus the tail kept from the half before (added to its first samples), are y″; outputs 80 to 125 become the new tail. (FFmpeg multiplies the two 128-point spectra and transforms back; with 80 + 47 − 1 outputs nothing wraps around.)

**FFmpeg 6.1.1's reading** (what ffmpeg 6.1.1 outputs, and FFmpeg 8.0.1, which has the same code):

- ℓ_64 = log10((Re T_32)²).
- The DCT: 64 values D_k = (1/32) [½ (θ_0 + (−1)^k θ_63) + Σ_(n=1..62) θ_n cos(π n k/63)], k = 0 to 63, except D_32: with u the 126-point even extension of θ_0 … θ_63 (u_n = θ_n for n ≤ 63, u_(126−n) = θ_n for n = 1 to 62) and Z_k the 63-point DFT of the pairs z_n = u_(2n) + i u_(2n+1), D_32 = ½ [(Re Z_31/64 + Re Z_32) − (Im Z_31 + Im Z_32) cos(31π/63) + (Re Z_31/64 − Re Z_32) sin(31π/63)]. θ_64 is not used.
- The DST: 64 values φ_k = (1/32) Σ_(n=0..63) D_n sin(π (n + 1)(k + 1)/65), k = 0 to 63; and φ_64 is not θ's: with w the 130-point odd extension of D (w_0 = w_65 = 0, w_n = −D_(n−1) and w_(130−n) = D_(n−1) for n = 1 to 64), φ_64 = Σ_(n=0..64) [w_(2n+1) cos(2π n/65) + w_(2n) sin(2π n/65)].
- These three exceptions (D_32, φ_64, and ℓ_64 from bin 32) are what FFmpeg's transform library computes in place where the code expects the transforms of 5.1.4: they are artifacts of the port, not a design.
- The coefficient spectrum: H_0 … H_63 as computed, then the real part of H_32 replaced by Ω, and H_64 = 0.
- The inverse DFT unnormalized: c_n = Re H_0 + Re H_64 (−1)^n + 2 Σ_(k=1..63) Re(H_k e^(2πi kn/128)) (imaginary parts of H_0 and H_64 ignored). The convolution's outputs are multiplied by 128.

**FFmpeg 5.1.4's reading** (before the port; the transforms of its `dct.c` and `rdft.c`). Rejected: Microsoft's output is 1.1 to 5.0 dB farther from it than from the 6.1.1 reading on every Windows fixture. It is kept here because the 6.1.1 reading's exceptions look like artifacts and a later FFmpeg may restore it:

- ℓ_64 = log10((Re T_64)²), the Nyquist bin.
- The DCT: 65 values D_k = ½ (θ_0 + (−1)^k θ_64) + Σ_(n=1..63) θ_n cos(π n k/64), k = 0 to 64, unscaled.
- The DST: φ_k = Σ_(n=1..63) D_n sin(π n (k + 1)/64) for k = 0 to 62 (D_0 is not used), φ_63 = 0, and φ_64 = D_64.
- The coefficient spectrum: H_0 … H_63 as computed and H_64 = Ω.
- The inverse DFT with half that scale: c_n = ½ Re H_0 + ½ Re H_64 (−1)^n + Σ_(k=1..63) Re(H_k e^(2πi kn/128)); the convolution's outputs are multiplied by 64.

The scale of c enters only FFmpeg's tilt correction factor (tf has a 1 in its denominator), which is not applied; the normalization removes it otherwise. The scale of the outputs is evened out by the gain control, over its time constant of about 100 samples.

**The difference:** in the 6.1.1 reading the phase values are about a thousandth of the 5.1.4 reading's (the transforms' scale, 1/32 each, against unscaled), so nearly every phase index is 0 and its filter is close to zero phase; on the 5 kbit/s speech fixture the median phase index is 0 against 11, and none reaches the clip in either. On the 5 kbit/s tone fixture the two outputs differ by 13 dB signal-to-difference ratio. Microsoft's output is closer to the 6.1.1 reading ([What Microsoft's output showed](#what-microsofts-output-showed)).

## The output of a superframe and of a stream

- A superframe outputs its first n_s samples of 480; the three frames are decoded whole whatever n_s is, and the state is that of all 480.
- The output is single precision at full scale 1.0, unclipped; the real files peak at 0.46 to 1.64, the hand-built ones with random fields at up to 1.95. Microsoft's decoder writes 16-bit samples, clipped at full scale (75 samples of the 16 kbit/s speech fixture, where this output reaches 1.13); a comparison with it quantizes and clips this output first.
- There is no delay and no trim in the decoder: superframe j's output starts at the sum of the earlier superframes' n_s (480 j in every file but the last superframe). The stream's samples are the sum of the n_s ([wma-voice-format.md](wma-voice-format.md#superframe)).
- Microsoft's output of the six Windows fixtures has this length and starts at the same sample (lag 0, no priming; its first samples agree with this output's to about 10⁻⁴).
- Against their sources, the 8 and 16 kbit/s speech fixtures are aligned within 4 samples and the 4 and 5 kbit/s ones 58 and 59 samples late (the encoder's own delay at those settings; the decoder adds none). This is an observation of Encspect's test files, not a rule.

## Errors, gaps and withheld output

### What FFmpeg does

- **A superframe that fails** in a frame (a frame type code with no type): the frames before the failing one have changed the pitch state, the frame counter, the gain prediction errors, the silence gain, the window pulse offset and every postfilter memory; the histories of e, s and the inverse filter and Λ are not committed; nothing is output.
- **An overrun** (the superframe reads past its bits): FFmpeg resets Λ, the histories of e and s, the gain prediction errors, the gain control memory and, with the postfilter, the resynthesis history, the DC filter memory, the inverse filter's history and the denoise filter's tail values (not its length), as at a seek; the pitch state and the frame counter are kept. Nothing is output.
- **A loss** (a dropped rest of a media object, [wma-voice-format.md](wma-voice-format.md#the-walk)) resets nothing; the next superframe is decoded with the state of the last one decoded, and the frame counter does not count the lost frames.

### What crosses a lost superframe

This settles the WMA Voice row of "What each decoder withholds after a gap" in [lossy-decoders.md](lossy-decoders.md#withheld-output):

- **Everything in [Decoder state](#decoder-state):** Λ enters the first frame's interpolation and, with residual LSPs, the first two frames' LSPs; the excitation history feeds the adaptive codebook, which feeds itself (its gains reach 1.36); the synthesis filters and the postfilter's memories are recursive; the pitch state sets the first frame's pitch contour; the frame counter selects the comfort noise.
- **Convergence, measured:** the throwaway decoder, with two superframes left out at each of 81 places of the four speech fixtures, comes within 10⁻⁴ of full scale of the undamaged decode after a median of 2,000 samples at 8 kHz (4 superframes) and 4,500 at 16 kHz (9), 4,000 and 8,200 in 90% of the cases, and 4,967 and 9,556 at most (10.3 and 19.9 superframes, about 0.6 s at either rate). Right after the gap the output is off by up to 1.85, more than the signal's peak. Starting over from the initial state or going on with the state from before the gap converges the same way.
- **Recommendation:** after a gap (and after a superframe the decoder cannot decode) the decoder starts over from the initial state of [Decoder state](#decoder-state), but advances the frame counter by 3 for each superframe lost, so that its comfort noise is that of an undamaged decode; and it withholds ("after a gap") the first ceil(0.65 R / 480) superframes after the gap: 11 at 8 kHz, 15 at 11,025 Hz, 22 at 16 kHz, 30 at 22,050 Hz. This is an **estimate** from the fixtures, as Speex's span is ([lossy-decoders.md](lossy-decoders.md#as-built-speex)); a frame that has no adaptive codebook (silence and hardcoded) does not shorten it, since the filters stay recursive.
- **Where the parser does not know** how many superframes were lost (a dropped rest of a media object does not say), the frame counter cannot be advanced; the comfort noise of silence frames after such a gap then differs from an undamaged decode's for as long as the stream lasts, and is not withheld for that. Item 5 of [Points to settle](#points-to-settle-against-microsofts-decoder).
- **Damaged units:** the format stores no checksum, and ASF none over the media objects; a superframe flagged by a container check (a Matroska CRC-32 element) is written and left out of the measurements, with what follows it until trial decoders agree ([damaged-units.md](damaged-units.md)).
- **Superframes the decoder cannot decode:** a music superframe, a sample count above 480, a frame type code with no type, an overrun; each is a gap (`decode.frame-invalid` where the parser reports nothing), and what follows is withheld as above.

## Precision

What FFmpeg computes in which precision, for a cross-check that aims at its last bits:

- **Double:** the LSP dequantization, interpolation tables widened from single, stabilization, the LSP interpolation per block, the cosines, the polynomials; the filter coefficients are rounded to single.
- **Single:** the excitation (codebook values times gains, the interpolation sums), the gain prediction sum and its exponential (`expf`), the synthesis filter (evaluated four samples at a time with the order of terms rearranged, so its rounding differs from the plain recursion), the whole postfilter: the inverse filter, the smoothing's dot products, the denoise filter's transforms (FFmpeg's own single precision transform library), `log10f`, `powf`, the phase table and the products.
- **Integer decisions on single values:** the power index (`lrint`), the magnitude index and the phase index (truncation), and the choice of the smoothing lag (largest correlation). A last bit can move them; that is the source of the isolated episodes under [Sources](#sources).

## Determinism

The project's decoder follows the determinism rules of [CLAUDE.md](../../CLAUDE.md#architecture-rules) for lossy decoders:

- **Double where FFmpeg uses double:** the LSPs and the filter coefficients, with `DetMath.Cos` for the cosines; the coefficients rounded to single.
- **Single elsewhere,** each product rounded and the sums in the order of this text, no fused multiply-add: the synthesis and inverse filters as the plain recursion (term k = 1 first), the interpolation sums in k order, the gain prediction sum from m = 0.
- **Functions:** g_f with `DetMath.Exp`; the log powers with `DetMath.Log10`; the magnitudes beyond the table as Energy[127] × `DetMath.Exp`((m − 127) ln 1.0331663); the phase table's 256 sines and cosines once, with `DetMath.SinCos`; the DFT, DCT and DST of the denoise filter by any fixed algorithm with twiddles from `DetMath.SinCos`, or as the sums of their definitions (128, 64 and 65 points are small). The three exceptions of the 6.1.1 reading are exact formulas and can be computed as written.
- **Guards** where FFmpeg would produce an infinity or NaN: a power |T_k|² is floored at 10⁻³⁰ before the logarithm, and where Σ c_n² is 0 the coefficients stay 0 (the half then outputs only the tail). No file reaches either. Gains come from tables and are finite; the exponent of g_f is bounded by the clipped prediction errors and the table, so it needs no clamp.
- **Flushing:** the recursive states (the histories of e, s, the inverse filter and the resynthesis, the denoise tail, the gain control and DC filter memories) are flushed below 1e-30 at the start of each superframe and after a gap. The gain prediction errors are logarithms and are not flushed.
- **Output:** planar single precision at full scale 1.0.

## Cost per sample

The weights of [Work units per format](lossy-decoders.md#work-units-per-format), for the stages here (all **estimates**; the pull request times them):

| Stage | Units |
| --- | --- |
| output, per sample | 22 (`DecodeWork.ForSample(4)`) |
| LSPs and filter coefficients, per superframe | 600 (up to 3 × (B + 2) conversions) |
| excitation, per sample | 1 for silence and hardcoded blocks; 20 for an adaptive codebook block (18 or 16 interpolation taps and the mix) |
| synthesis, per sample | K |
| postfilter, per sample | 2K + 2 (inverse filter, resynthesis, gain control); 9 more for smoothing (window pulses and pulse sets); 5 more for the DC filter |
| denoise filter, per sample of a frame that is not silence | 141 (per half frame five DFTs of 128 at 2 × log2(128) a point, a DCT and a DST of 64, 65 logarithms and phases, the tilt and normalization) |

The two figures below are superseded: they are those of the estimate of 141 units a sample for the denoise filter, which the decoder's timing replaced with 500 units a sample and an allowance of 16,384 units a byte ([As built](#as-built), "Work").

- **Measured with this model:** 204 to 243 units a sample over whole files; 1,500 to 2,900 units a byte over whole files (the 4 kbit/s fixture and the 7 kbit/s archive files the most), up to 5,372 for a single superframe, and up to 3,066 for superframes of three silence frames.
- **Recommended:** 8,192 units a byte declared (**estimate**); the 4,096 of [lossy-decoders.md](lossy-decoders.md#per-byte-allowance) leaves no room over the cheapest superframes at these weights.

## Points to settle against Microsoft's decoder

Settled by Microsoft's PCM of run 46400567394:

- **The denoise filter's reading:** of the readings of FFmpeg's denoise filter tried, the 6.1.1 reading is the closest to Microsoft's output (above); that Microsoft's decoder has this filter is not shown; its magnitude is of the denoise construction's family, with a different table row than any strength 5 reading ([the probe runs](#what-the-probe-runs-showed)).
- **The start:** Microsoft's output starts at the first superframe's first sample, as this text's does.
- **The output's form:** 16-bit, clipped (above).

Still open, each for the reason given:

1. **Where Microsoft's decoder differs from this text** (located by [the probe runs](#what-the-probe-runs-showed), not closed; the state before round 4, which [rounds 6 and 7](wma-voice-decoding-microsoft.md#round-6-where-the-difference-lies-and-the-pulse-frames) of the filter item changed: the pulse frames' extra effect is a long-term filter, and the item was closed by the lead on 2026-12-14 with the decoder unchanged). The agreement is 15 to 23 dB on the Windows fixtures. The probes put the difference after the synthesis: the LSPs, the synthesis filter and the silence frames agree to within 2 LSB, and on hardcoded frames the rest is a minimum-phase filter that depends on the LSPs, followed by the half-frame gain control of the postfilter (fitted per stream at 61 to 75 dB; no rule from the LSPs reproduces its taps better than a median 32.3 dB (the outputs' 32.5 dB) on held-out sets, and frames of pulse sets fit worse, [round 4](wma-voice-decoding-microsoft.md#round-4-clean-sweeps)).
2. **The denoise strength of 12 to 15:** Microsoft decodes `voice-config-denoise.asf` (strength 12), but on a stream of random fields its output is only 3 to 5 dB from any decode at hand, too far for the strength's gains to show. On probe streams of the frame types 1, 3, 5, 7, 9, 12 and 16 Microsoft's samples are the same for the strengths 0 to 15, with the postfilter flag on and off (the types 3, 5, 7 and 16 hold for the samples below full scale; [round 3](wma-voice-decoding-microsoft.md#round-3-impulse-probes)), so the strengths 12 to 15 need no gains of their own to follow Microsoft's output ([the probe runs](#what-the-probe-runs-showed)).
3. **Four frame types in a group:** Microsoft's decoder refuses `voice-config-overlap.asf` at its input type, which FFmpeg decodes; the format description's rule follows FFmpeg ([wma-voice-format.md](wma-voice-format.md#frame-type-codes)).
4. **Music superframes:** `wmav_8.wma`'s 24 music superframes have no reader. Microsoft's decoder wrote 115,515 samples of that file (figures only, [the probes](wma-voice-decoding-microsoft.md#the-probes), whose alignment with the analyzer's samples is not explained); decoding them is not planned.
5. **The comfort noise after a gap,** and what Microsoft's decoder outputs around damage: run 46788211560 wrote the decoder DMO's PCM of eight damaged Windows files (see [What Microsoft's output showed](#what-microsofts-output-showed)); the comfort noise is still not shown. The earlier run wrote PCM of no damaged file. Its records show that it outputs nothing for a media object it fails and goes on with the next one, never part of an object ([wma-voice-decoding-microsoft.md](wma-voice-decoding-microsoft.md#records-of-the-other-fixtures)); which objects fail is the walk's question, which [asf-wma.md](../formats/asf-wma.md#reference-for-sample-counts) plans from these records.
6. **The residual LSP flag across packets:** on `voice-lsp-flag-changes.asf` Microsoft's decoder fails three of the eight packets whose flag differs from the packet before (8,460 samples against FFmpeg's 11,340); the counts do not say why.

## What Microsoft's output showed

Run 46400567394 of `windows-wma-decode.yml` (branch `ci/wma-voice-pcm`; Windows Server 2025, `WMSPDMOD.DLL` 10.0.26100.33438) wrote the Source Reader's PCM of the six Windows fixtures and of `voice-config-denoise.asf`, and records of all 35 Voice fixtures. The figures are in [wma-voice-decoding-microsoft.md](wma-voice-decoding-microsoft.md).

- **Sample counts and alignment:** equal to this text's and FFmpeg's for the six Windows fixtures and the valid hand-built fixtures Microsoft's decoder opens (`voice-11k-two-blocks`, `voice-16k-independent`, `voice-8k-residual`, `voice-config-unreachable`, `voice-superframe-exact-fill`); lag 0.
- **The samples:** signal-to-difference ratio against ffmpeg 6.1.1 (this text's 6.1.1 reading) 23.2 and 22.5 dB at 16 kbit/s, 15.1, 19.2, 18.1 and 18.6 dB at 4, 5 (speech and tones) and 8 kbit/s; RMS differences of 441 to 955 and peaks of 5,292 to 12,302 in units of 1/32,768. The 5.1.4 reading: 11.3 to 19.6 dB. Without the postfilter: 14.3 to 20.8 dB.
- **What follows for the decoder:** it implements this text, whose output is FFmpeg's to within single precision rounding. A cross-check against Microsoft's PCM can only bound the difference (about 15 dB at the worst fixture); a cross-check against ffmpeg holds it tightly.
- **Configurations:** Microsoft refuses the codec data of `voice-config-align`, `-extra`, `-rate`, `-rate-low`, `-size` and `-table` as FFmpeg does, refuses `voice-config-overlap` (four types in a group), which FFmpeg decodes, and decodes `voice-config-denoise` (strength 12), which FFmpeg refuses.

- **Damage** (run 46788211560, the decoder DMO's PCM of eight derived Windows files): Microsoft's decoder writes nothing for a lost or overwritten object's superframes and goes on with the next whole one; its output after the gap differs from its undamaged output for 5.3 superframes at 8 kHz and 8.5 at 16 kHz (it ends in the sixth and the ninth) and then equals it to the sample (it goes on from the state before the gap, not from silence), so the recovery rule's span is bounded above by the estimate of 11 and 22 and the measurement of 4 and 9 holds; a cut last object gives no samples (the analyzer follows); after a short object the DMO writes nothing more, the Source Reader reads on (not followed).

## What the probe runs showed

Four runs of hand-built streams (47698829764 and 47699792636, 2026-12-06; 47732999855 and 47734579833, 2026-12-07; figures and their limits in [wma-voice-decoding-microsoft.md](wma-voice-decoding-microsoft.md#the-probes), [round 3](wma-voice-decoding-microsoft.md#round-3-impulse-probes) and [round 4](wma-voice-decoding-microsoft.md#round-4-clean-sweeps)) located the difference after the synthesis. Observed behavior of Microsoft's decoder (Windows Server 2025, `WMSPDMOD.DLL` 10.0.26100.33438), on 8 kHz mono streams:

- **Agreeing with this text:** the LSPs and their interpolation, the synthesis filter and silence frames, to within 2 LSB (0.77 LSB RMS, 66 dB on a silence stream).
- **The stream's flags:** on streams of the frame types 1, 3, 5, 7, 9, 12 and 16, the denoise strengths 0 to 15, the DC levels 0, 8, 9, 16 and 31 and the tilt flag give bit for bit one output (round 3) on types 1, 9 and 12 at a clean level, and on types 3, 5, 7 and 16 for the 71 to 95 percent of samples below full scale (4.9 to 28.8 percent are at full scale). The postfilter flag does change Microsoft's output after the first 480 samples: a little on hardcoded and type 3 frames (47.7 and 61.6 dB between on and off) and a lot on types 4 to 16 (11 to 29 dB); silence frames are identical.
- **Not in this text, as fitted:** every frame that is not silence is filtered by something of about 16 taps that differs with the LSPs (gain about 1 up to 0.3 of the Nyquist frequency, 0.55 to 0.7 above; fits of 44 to 46 dB on their own streams), and multiplied by a fade-in that fits μ = 0.99 μ + g per sample, g about 0.01, from 0 at the start of the stream, also with the postfilter flag off. Silence frames bypass both, and μ fits as kept across them (30.0 dB against 14.2 on streams not in the fit). These are fits, not rules: the decoder does not follow them.
- **Rounds 3 and 4, on hardcoded frames:** Microsoft's output equals a minimum-phase filter followed by the half-frame gain control of the postfilter (y = μ (c * x), μ = 0.99 μ + 0.01 Σ|x| / Σ|c * x| per half frame of 80 samples), at 61 to 75 dB on 82 LSP sets, with the filter changing smoothly with the LSPs, not fixed (a fixed filter does no better than none), and bypassed by silence frames without its tail. The supplement's denoise construction with a power table reproduces the filter to a median 32.5 dB (outputs; the taps' 32.3) on held-out sets; frames of pulse sets fit worse. Not a rule the decoder follows.
- **A classic formant postfilter did not fit** (A(z/γn)/A(z/γd) with a tilt term, 20 to 33 dB against 44 to 46 for the free fit).
- **Still open:** the filter's exact taps, what the postfilter flag switches on types 4 to 16, the first frames after a silence, and types 11 to 16 (11 to 17 dB with the first round's fit).

## As built

The implementer's decoder ([lossy-decoders.md](lossy-decoders.md#as-built-wma-voice)) follows this text; what the implementation settled or added (2026-11-30):

- **Against ffmpeg 6.1.1** (a black box): the signal over the difference is 82.1 to 113.9 dB on the six Windows fixtures, 83.8 to 126.2 dB on the valid hand-built files and 70.6 to 113.1 dB on the public files, over the samples both write. With the postfilter's flag cleared in copies of the codec data, the stages before it equal ffmpeg's to 113 to 121 dB, so the LSPs, the excitation and the synthesis are right; the lower figures come with the postfilter.
- **Window pulses:** in each pulse group the sign bit is the top bit and the position bits are the low ones, as the description's "lowest (sign bit and position) group" reads once the group's width is the position bits plus one; a reading with the sign as the lowest bit gave 10 dB on the two 8 kHz low-rate files.
- **The denoise filter** reads the convolution's input and writes a separate array: a convolution that overwrites its own input diverges.
- **Comfort noise after a gap** of unknown length is the one the frame counter gives (advanced by 3 for each lost superframe the parser counts): not determined by this text, and no file in the fixtures has a silence frame after a gap that Microsoft's decoder also decodes.
- **Damaged superframes** follow [damaged-units.md](damaged-units.md): the first ceil(0.65 x rate / 480) superframes after a loss are withheld ("after a gap") and not written; a superframe whose container check fails, and what follows until trial decoders agree with the written decode ([measured-bound.md](measured-bound.md#recursive-decoders-trial-decoders-that-must-agree)), are written and left out of the measurements ("checksum failed"); after a loss, measuring also waits for that agreement; a superframe the decoder cannot decode is a loss.
- **Gain control bound:** the gain-control factor g is capped at 1e6; this text gives no bound, so the value is chosen and not determined (it keeps the memory finite on a crafted stream; decoded speech has factors near 1).
- **Work:** the denoise filter's 141 units a sample were too few for this decoder's time; 400 units a sample (340 measured 1.28 to 1.41 on a quiet machine and 1.60 to 1.75 on a loaded one; with the other weights as in [Cost per sample](#cost-per-sample)) put the four work cases at 1.30 to 1.60 times the reference, but at 2.04 and 2.10 on the macOS Intel runner of the nightly run of 2026-12-13 (above the factor of 2), so the weight is 500 (1.19 to 1.26 on the author's machine). The allowance counts superframe bytes: an 8 kHz superframe is charged up to 282,840 units (280,440 without the DC filter, as in the fixtures), about 7,830 a byte for the 4 kbit/s fixture's 35.8-byte superframes, which left 8,192 a margin of about 4%; the declared figure is 16,384 (decided by the lead on 2026-12-14), which holds superframes down to 17.3 bytes at 8 kHz (at 16 kHz the limit is 17.8 bytes).

## Not determined

- Where Microsoft's decoder differs from this text's reconstruction (item 1 above): located in a filter and the gain control after the synthesis, the filter's rule not determined, and its arithmetic.

Settled by [round 3](wma-voice-decoding-microsoft.md#round-3-impulse-probes): the denoise strengths 12 to 15, the DC levels and the tilt flag change nothing in Microsoft's output on seven frame types (item 2 above).
- The decoding of music superframes.
- The origin of the one unexplained episode in the 7 kbit/s archive files (under [Sources](#sources)).

## Implementer's sources

[Implementer's sources](wma-voice-format.md#implementers-sources) of the format description apply unchanged, with these additions.

**Never read, whatever the folder:**

- the scratch folder `wmav` and the cache folder `.cache/wmadesc-voice-decoding` (FFmpeg's sources of 6.1.1 and 5.1.4, the public files, the throwaway decoder of this supplement, its probes and scripts, and the notes of the session that wrote it);
- FFmpeg's `wmavoice.c`, `wmavoice_data.h`, `acelp_*.c`, `celp_*.c`, `lsp.c`, `libavutil` (the transforms and vector helpers), `sinewin_tablegen.h`, and `dct.c` and `rdft.c` of any release.

**Safe:**

- this document and [wma-voice-format.md](wma-voice-format.md);
- the Voice reader and the other WMA decoders of `src/Encspect.Formats.Wma` (written clean-room), for the walk and for generic parts;
- the sources the project's other decoders use for generic parts (the definitions above are complete; any fast algorithm for the transforms may be used);
- the committed fixtures, the public files by the hashes of [wma-voice-format.md](wma-voice-format.md#sources), and `wma_signals.py`.

**Tables:** the arrays of [Tables](#tables), generated from `wmavoice_data.h` by `scripts/fixtures/wma_tables.py` (the script reads only the arrays' numeric initializers, as for the other WMA tables).
