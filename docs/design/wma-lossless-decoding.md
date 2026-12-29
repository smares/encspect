# Windows Media Audio Lossless: decoding supplement

**Status:** written on 2026-11-30 by a Claude agent (Opus) that read FFmpeg 6.1.1's LGPL WMA Lossless decoder and the library code it calls for the reconstruction (listed under [Sources](#sources)), and checked this text against ffmpeg as a black box, against Microsoft-encoded files and against the signals they were encoded from. It contains no code. Whoever implements the decoder must not read FFmpeg's `wmalosslessdec.c`, `lossless_audiodsp.c` (nor its assembly versions), `wma_common.c` or `get_bits.h`, nor any other FFmpeg source or copy, nor the files and folders [Implementer's sources](#implementers-sources) marks as not safe; FFmpeg serves only as a black-box cross-check, and Microsoft's decoder is the reference (item 6 of 0.5 in [plan.md](../plan.md#05-aac-and-wma)).

This is the clean-room supplement that decision 12 of [lossy-decoders.md](lossy-decoders.md#decisions) asks for, written for WMA Lossless as for the lossy codings of the family. It continues [wma-lossless-format.md](wma-lossless-format.md), which describes the syntax down to each subframe's residuals and already states the stages of the reconstruction in its section [Reconstruction](wma-lossless-format.md#reconstruction); it uses that document's conventions and terms (B, C, F, M, m, W, P, K, S, subframe, seekable subframe, raw PCM subframe, residual, the filters). It completes the reconstruction where a decoder needs more than that section gives:

- the decoder state, what each seekable subframe resets and what crosses frames;
- the values that enter the filters, and each stage to the last bit: the cascaded LMS filters with their update speed, the multichannel LMS filter, mid/side, the AC filter, the quantization step, the zero low bits and the output's width;
- the output of a frame and of a stream, and what a lost or undecodable frame takes with it;
- the arithmetic, and the cost in work units.

The decoder is lossless and integer only, so its output is exact: this text states FFmpeg's arithmetic as the rule, and every file at hand decodes to the same samples as ffmpeg and, where its source is at hand, to its source. The places where FFmpeg's choice may not be Microsoft's are listed under [Points to settle](#points-to-settle-against-microsofts-decoder); apart from damaged input, none of them occurs in a file at hand.

## Sources

**Read (FFmpeg 6.1.1, the release `scripts/fixtures/ffmpeg_sources.py` pins, archive SHA-256 `8684f4b0…`; the files outside its `FILES` list were taken from the same archive):**

- `libavcodec/wmalosslessdec.c`: the residuals, the resets of a seekable subframe, the cascaded LMS filters and their update speed, the multichannel LMS filter, mid/side, the AC filter, the quantization step, the output of a subframe and a frame, the trims, and the state kept across frames, errors and losses.
- `libavcodec/lossless_audiodsp.c`: the portable versions of the combined dot product and coefficient update the cascaded filters use, for 16-bit and 32-bit histories.
- `libavcodec/wma_common.c`: the frame length (already in the format description).
- `libavcodec/get_bits.h`: the reads at the end of the buffer (already in the format description).

**Test files** (21 streams):

- The committed fixtures: the three Windows-encoded files `tests/fixtures/asf/external-windows-wma92lossless-*.wma` of [wma-lossless-format.md](wma-lossless-format.md#sources) (wmvcore 12.0.26100, stereo 44.1 kHz at 16 and 24 bits, 5.1 at 48 kHz and 24 bits), the two derived files `derived-windows-wma92lossless-stereo-44k-16-damaged.asf` and `-object-cut.asf`, and the Matroska remux `tests/fixtures/matroska/external-ffmpeg-acm-wma-lossless.mka`.
- The nine Lossless files of the private sample kit:
  - seven by Windows Media Encoder 9 (9.0.0.2980 on Windows XP SP3, decode flags 0x0021, without the V3 RTM flag), each from the kit's `sources`: stereo at 44.1 kHz in 16 and 24 bits (both from the 16-bit source), 5.1 at 48 kHz in 24 bits (from a 16-bit source), stereo at 48, 88.2 and 96 kHz and 5.1 at 96 kHz in 24 bits (from 24-bit sources); the files above 48 kHz have F = 4,096;
  - two by Windows Media Player 12.0.19041 (a rip; no source at hand).
- The six public files of [wma-lossless-format.md](wma-lossless-format.md#sources), checked against the hashes listed there: `luckynight.wma` with its source `luckynight.wav.bz2`, `wma_0x163.wma`, `luckynight-partial.wma`, `master_audio_2.0_24bit.wma`, `Mega_Weird_Audio_Test_24bit.wma` and `g2_24bit.wma`.

**How the text was checked:**

- The author wrote a throwaway decoder from this description (Python, in the session's scratch folder, not committed: it was written by someone who read FFmpeg and must not reach the implementer). It reads the syntax by [wma-lossless-format.md](wma-lossless-format.md) from the packets' payloads joined in order, checks every frame start a packet header declares, and rebuilds the samples by the rules below.
- **Against ffmpeg 6.1.1:** on all 21 streams it gives ffmpeg's samples bit for bit, up to the end of the data in the three cut ones (`luckynight-partial.wma`, `Mega_Weird_Audio_Test_24bit.wma` and the object-cut fixture, where ffmpeg also outputs the frame that runs past the data, [Errors, gaps and withheld output](#errors-gaps-and-withheld-output)), and ffmpeg's sample count on the 17 that are neither cut nor damaged. On the damaged fixture ffmpeg drops frames after its changed sequence number; the frames both output are the same up to the gap.
- **Against the signals the files were encoded from:** sample-identical, at lag 0 and over the whole length, in the three Windows fixtures and the Matroska remux (against `wma_signals.py`'s "quiet" signal), the seven kit files of Windows Media Encoder 9 (against the kit's `sources`, the 16-bit sources taken times 256 for the 24-bit encodes) and `luckynight.wma` (against `luckynight.wav`, 2,667,168 sample frames).
- **What the files cover:** cascaded filters of order 8, 16 and 64 (one or two per channel), the multichannel filter of order 2 at 16 and 24 bits, mid/side on and off, the AC filter of order 1, both readings of the update speed (with and without the V3 RTM flag), channels not coded (in 24 to 216 frames of each of ten files, in seekable subframes too), frames that code no channel (digital silence in the kit), escapes, zero low bits of 8 (in `Mega_Weird_Audio_Test_24bit.wma`, and in 323 of the 357 frames of the kit's two 24-bit encodes of 16-bit sources), raw PCM subframes, 2 and 6 channels, F = 2,048 and 4,096, and end trims.
- **Not covered by any file:** more than one subframe per frame, LPC, arithmetic coding, transients, a start trim, coefficients sent in a seekable subframe, a quantization step above 1, an AC filter of another order than 1, a seekable raw PCM subframe, a coded subframe after a raw PCM subframe, a seekable subframe that changes a channel's filter count, and an update speed change without the V3 RTM flag at a filter position other than 0 or the start ([Cascaded LMS filters](#cascaded-lms-filters)).
- **Microsoft's decoder** has written no PCM of a Lossless stream yet; its sample counts of the committed fixtures are in [What Microsoft's output showed](#what-microsofts-output-showed).

## Conventions

Those of [wma-lossless-format.md](wma-lossless-format.md#conventions), and:

- L is the length of the current subframe and n = 0 to L − 1 its samples; for each channel c the stage values of a subframe are v_c(0) to v_c(L − 1), which each stage replaces in turn.
- "Wrapped" means reduced modulo 2^32 and read as two's complement (16 bits where it says so); "clamped to B bits" means limited to −2^(B−1) … 2^(B−1) − 1. A shift ">>" of a signed value is arithmetic (rounding toward minus infinity).
- sign(x) is 1, 0 or −1.
- The filter parameters are those of the last seekable subframe ([Seekable subframe parameters](wma-lossless-format.md#seekable-subframe-parameters)).

## Decoder state

| State | Per | Initial value | Set or changed by |
| --- | --- | --- | --- |
| whether a seekable subframe with accepted parameters has been read ("ready") | stream | no | set by every seekable subframe that is accepted; cleared by a rejected cascaded filter order and a seek, and in this text also by a gap and a frame the decoder cannot decode ([Errors, gaps and withheld output](#errors-gaps-and-withheld-output)) |
| the filter parameters: AC filter on, its order, scaling and coefficients; mid/side on; MCLMS on, its order and scaling; each channel's count of cascaded filters, their orders and scalings; the mean scaling K; the quantization step | stream | none | every seekable subframe |
| running sum S | channel | 0 | every residual code of the channel; set by every seekable subframe |
| cascaded filters: coefficients a, history h and update entries d | channel and filter | all 0 | every subframe that codes the channel; cleared by every seekable subframe |
| the samples each cascaded filter has filtered since it was cleared (needed only for the update speed without the V3 RTM flag) | channel and filter | 0 | every subframe that codes the channel; 0 at every seekable subframe |
| update speed | channel | 0 | every subframe that codes the channel |
| multichannel filter: coefficients A and X, history H and signs G | stream | all 0 | every subframe with the filter on; cleared by every seekable subframe |
| AC filter memory: the channel's last Q_a outputs (up to 16) | channel | all 0 | every subframe with the AC filter on (every channel); cleared by every seekable subframe |

- Everything in the table crosses subframe and frame boundaries, up to the next seekable subframe. A raw PCM subframe that is not seekable reads, changes and uses none of it.
- Read anew in every subframe: the coded flags, the LPC flag, the zero low bits P, and the residuals or raw samples. Read anew in every frame: the tile header, the dynamic range gain and the trims.

## Seekable subframes

A seekable subframe ([Subframe start](wma-lossless-format.md#subframe-start)), before it reads its parameters:

- sets S of every channel to 0;
- clears the coefficients, history and update entries of every cascaded filter of every channel;
- clears the multichannel filter's coefficients (A and X), history and signs;
- clears the AC filter's coefficients and every channel's AC memory.

Then it reads its parameters; where it sends coefficients, they replace the cleared ones (the cascaded filters' first count coefficients, the multichannel filter's A and X). Then every cascaded filter's count of filtered samples is 0. Then, for each coded channel, its residuals set S from the initial mean ([Residuals](wma-lossless-format.md#residuals)); a channel not coded keeps S = 0.

- **Filters added by a seekable subframe:** FFmpeg clears the filters a channel had before the subframe, so where the subframe raises a channel's filter count, the added filters keep what they held when the channel last had that many (0 at the start of the stream). This text clears every filter of every channel, up to 8 per channel, whatever the counts. The two give the same output wherever a channel's filter count never rises above an earlier count, which holds for every file (no file changes a count). See item 5 of [Points to settle](#points-to-settle-against-microsofts-decoder).
- **The arithmetic coding flag:** FFmpeg clears the state above before it reads the flag, then stops the frame, and stays ready with the older parameters. This text treats the frame as one the decoder cannot decode ([Errors, gaps and withheld output](#errors-gaps-and-withheld-output)), which makes the decoder wait for the next seekable subframe.
- **A rejected order** (a cascaded filter order above 256) stops the frame and clears "ready"; the decoder waits for the next seekable subframe whose orders are accepted.

## The values that enter the filters

For each subframe that is not raw PCM, every channel c gets L values v_c(n):

- **A coded channel:** its residuals ([Residuals](wma-lossless-format.md#residuals)), each a value of up to 32 bits. In a seekable subframe the first, s(B + 1) where the mid/side flag is set and s(B) otherwise, is v_c(0) as it stands; it then goes through every stage like the others. Every prediction it meets is 0, since the histories and the AC memory are cleared, except a multichannel prediction from cross-channel coefficients the subframe sends; mid/side and the quantization step apply to it as to any value.
- **A channel not coded:** 0 for every n. Its cascaded filters do not run and its update speed does not change, but the multichannel filter, mid/side, the AC filter and the quantization step treat it like any other channel, so its output is not necessarily 0: in `master_audio_2.0_24bit.wma` the second channel is not coded in frames 0 to 23, and mid/side makes it equal to the first channel there.
- **Bits that run out inside a quotient** ([Residuals](wma-lossless-format.md#residuals), step 1): FFmpeg stops reading that channel's codes and keeps, for the samples not read, what its buffer held (the channel's values from the last subframe processed, after all stages); the frame goes on. The frame is cut ("frame truncated" in [Validity rules and damage](wma-lossless-format.md#validity-rules-and-damage)), and this text gives it no output.

**A raw PCM subframe:** v_c(n) are the raw samples s(B − P) of every channel. No stage runs and no state changes; the values go straight to the output ([Output values](#output-values)). Nor does the quantization step apply.

## Order of the stages

For a subframe that is not raw PCM, in this order (the order of [Order of the stages](wma-lossless-format.md#order-of-the-stages)):

1. For each channel in channel order: read its residuals; where it is coded, set its update speed and run its cascaded filters over the subframe.
2. Where the multichannel filter is on, run it over the subframe, sample by sample, all channels at each sample.
3. Where mid/side is on, C = 2 and at least one channel is coded: undo mid/side.
4. Where the AC filter is on: run it over every channel.
5. Where the quantization step Δ is not 1: multiply every value of every channel by Δ, wrapped.
6. Output the subframe's channels ([Output values](#output-values)).

Every stage reads and writes the 32-bit wrapped values v_c(n). The clamping to B bits applies only to what the LMS filters keep in their histories; the values passed on are never clamped.

## Cascaded LMS filters

A channel's filters run from the last to filter 0, each over the whole subframe; filter i's output is filter i − 1's input. A filter's output at sample n depends only on its input at n and its own state, so running them sample by sample, all filters at each sample, gives the same values.

A filter of order N (a multiple of 8, at most 256) and scaling Q has coefficients a[0..N−1], a history h[0..N−1] of its past outputs clamped to B bits (h[0] the newest) and update entries d[0..N−1], all 16-bit except h, which holds B-bit values. With e its input at sample n:

1. **Prediction:** p = (2^Q >> 1) + Σ a[j] × h[j] over j = 0 to N − 1, wrapped to 32 bits (2^Q >> 1 is 0 for Q = 0).
2. **Coefficient update:** where e ≠ 0, every a[j] becomes a[j] + sign(e) × d[j], wrapped to 16 bits. This uses the entries as they stand before step 4, and the prediction used the coefficients before this step.
3. **Output:** x = e + (p >> Q), wrapped to 32 bits, with p read as signed.
4. **Shift:** h and d move up one place (h[j] takes h[j − 1] for j = N − 1 down to 1, the oldest drops out); h[0] becomes x clamped to B bits, d[0] becomes sign(x) × the channel's update speed.
5. **Decay of two entries:** d[N/16] becomes d[N/16] >> 2, then d[N/8] becomes d[N/8] >> 1 (for N = 8 the first is d[0], the entry just written).
6. x is the filter's output: the next filter's input, or after filter 0 the stage's value v_c(n). It is not clamped.

Notes:

- The entries are sign(x) × 8 or × 16, later shifted right, so they stay within −16 to 16; the 16-bit wrapping of step 2 matters only for the coefficients.
- FFmpeg's product runs over N rounded up to a multiple of 16 for B = 16, with coefficients kept 0 past N; the sum is the same.

### Update speed

The channel's update speed is 16 in a seekable subframe that codes the channel and 8 in any other subframe that codes it; a subframe that does not code the channel leaves it as it is. It starts at 0.

Where the speed a subframe sets differs from the channel's current speed, the stored entries of every filter of the channel change first, before step 1 of the subframe's first sample:

- to 16: each entry is doubled, wrapped to 16 bits;
- to 8: each entry is halved, rounding toward 0.

Which entries change:

- **With the V3 RTM flag** ([Decode flags](wma-lossless-format.md#decode-flags)): all N entries d[0..N−1].
- **Without it:** the first t + 1 entries, d[0] to d[t], with t = (s − 1) mod N, where s is the number of samples the filter has filtered since it was last cleared; none where s = 0. This follows FFmpeg's buffer layout ([Update speed](wma-lossless-format.md#update-speed) of the format description, whose position r is N − 1 − t).
- A change to 16 happens only at a seekable subframe, where the entries are all 0, so only the change to 8 changes values.
- **What the files show:** every change to 8 in the files without the flag (`luckynight.wma`, `wma_0x163.wma`, the seven kit files of Windows Media Encoder 9) falls where s is a multiple of N, where both readings change all N entries, or where s = 0 (a channel not coded in the seekable subframe before), where the entries are all 0. The case t < N − 1 with s > 0 occurs in no file: it needs subframe lengths that N does not divide.

## Multichannel LMS filter

The filter of order R and scaling Z, with N = R × C, has coefficients A[c][0..N−1] and cross-channel coefficients X[c][0..c−1] per channel (16-bit), a history H[0..N−1] of the last R samples of all channels, clamped to B bits, and signs G[0..N−1] of the same values (H[t × C + c] and G[t × C + c] are channel c's output t + 1 samples ago). For each sample n, with e_c = v_c(n) the cascaded filters' output:

1. For each channel c in channel order:
   - where c is coded: p_c = Σ A[c][k] × H[k] over k = 0 to N − 1, plus Σ X[c][j] × y_j over j = 0 to c − 1, wrapped to 32 bits, where y_j is channel j's output at this sample (from this step, not clamped); then p_c becomes (p_c + (2^Z >> 1)) >> Z, the sum wrapped to 32 bits and the shift arithmetic; y_c = e_c + p_c, wrapped;
   - where c is not coded: p_c = 0 and y_c = e_c (= 0).
2. For each channel c: where e_c > 0, every A[c][k] grows by G[k] and every X[c][j] by sign(y_j); where e_c < 0, both shrink by as much; where e_c = 0, nothing changes. All wrapped to 16 bits. (FFmpeg tests y_c − p_c, which is e_c; a channel not coded never changes its coefficients.)
3. The history moves up by C places (the oldest sample's C values drop out) and takes the new values: H[c] = y_c clamped to B bits and G[c] = sign(y_c), for every channel.
4. v_c(n) = y_c.

## Mid/side

Where mid/side is on, C = 2 and at least one of the two channels is coded, for each sample: v_0 becomes v_0 − (v_1 >> 1), wrapped, and then v_1 becomes v_1 + the new v_0, wrapped. Where C is not 2 the flag only widens the first sample of a seekable subframe ([The values that enter the filters](#the-values-that-enter-the-filters)).

## AC filter

The filter of order Q_a (1 to 16) and scaling T, with coefficients c[0..Q_a−1] (each the coded value + 1, wrapped to 16 bits), runs on every channel, coded or not. For each channel, with y(−1), y(−2), … the channel's memory (its last outputs before this subframe, most recent first) and x(n) = v_c(n):

- y(n) = x(n) + ((Σ c[j] × y(n − 1 − j) over j = 0 to Q_a − 1) >> T), the sum wrapped to 32 bits before the shift, y(n) wrapped; the filter feeds back its own outputs, not clamped.
- After the subframe the memory holds the last Q_a outputs: y(L − 1 − j) for j < L, and for a subframe shorter than Q_a the older memory moved back by L places.
- The memory is the channel's own and crosses subframes and frames up to the next seekable subframe; a subframe with the AC filter off leaves it as it is (the filter is on or off for every subframe from one seekable subframe to the next).

## Output values

For each channel the subframe holds ([Channels a subframe does not hold](#channels-a-subframe-does-not-hold)), each value v becomes the sample v × 2^P, wrapped to B bits, P the subframe's zero low bits:

- **B = 16:** the low 16 bits of v × 2^P, as a signed 16-bit sample.
- **B = 24:** the low 24 bits of v × 2^P, as a signed 24-bit sample. FFmpeg outputs it in the high 24 bits of a 32-bit sample (v × 2^(P + 8), wrapped to 32 bits); its value is the same.
- Nothing clips: a value outside B bits wraps. Valid streams of Microsoft's encoders have none (their output equals the sources); only a quantization step above 1, P or damage can produce one. See item 8 of [Points to settle](#points-to-settle-against-microsofts-decoder).
- The project's decoder hands B-bit integers to the sink, as the other lossless decoders do.

## Channels a subframe does not hold

The tile header can give channels different subframes ([Tile header](wma-lossless-format.md#tile-header)). FFmpeg reads and reconstructs every channel in every subframe ([Subframes in a frame](wma-lossless-format.md#subframes-in-a-frame)):

- the coded flags, the residuals and the raw samples of all C channels, each with the subframe's length L;
- every stage over all C channels, so the state of the channels the subframe does not hold changes too (their S, cascaded filters, the multichannel history, their AC memory);
- only the channels the subframe holds write output, at their own position in the frame (the sum of their earlier subframes).

This text follows it, as the format description does for the walk. Every frame of every file is one subframe that holds all channels, where this is the only reading. See item 4 of [Points to settle](#points-to-settle-against-microsofts-decoder).

## The output of a frame

- A frame outputs F − T samples per channel, T its end trim: each channel's subframe outputs in order, cut after F − T samples. The trimmed samples are the last of the frame.
- The start trim is read and not applied ([Layout](wma-lossless-format.md#layout)).
- The dynamic range gain is read and not applied; every file that has the flag sends 0.
- The transient bit and position are read and not applied.
- In the files only the last frame has an end trim, and with it every file's output has its source's length.

## The output of a stream

- Every frame outputs, the first included: the output is the frames' outputs one after another. FFmpeg marks the first frame to be skipped and never reads the mark ([Samples and duration](wma-lossless-format.md#samples-and-duration)).
- Frame i's output therefore starts at the sum of F − T over the frames before it: i × F where no earlier frame has an end trim, as in every file, and the decoder writes it there. An end trim in a frame that is not the last moves the frames after it back by T in FFmpeg's output (it concatenates); see item 3 of [Points to settle](#points-to-settle-against-microsofts-decoder).
- There is no delay and no overlap: the output starts at the first sample of the first frame and ends with the last frame's output, and it equals the source from sample 0 in every file whose source is at hand.
- **Microsoft's counts** agree: its Source Reader gives 88,200, 88,200 and 24,000 samples for the three Windows fixtures, the counts of this rule and of FFmpeg ([What Microsoft's output showed](#what-microsofts-output-showed)).

## Errors, gaps and withheld output

### What FFmpeg does

- **A frame that fails** in a subframe (the errors of [Validity rules and damage](wma-lossless-format.md#validity-rules-and-damage)) outputs the subframes before the failing one where it is the first frame of its saved run, and nothing where it is a later one. FFmpeg resets no state: the subframes decoded before the failure keep their changes, and the next frames go on from there.
- **A loss** of packets resets nothing either. The next frames are read with the running sums S and decoded with the filter state of the frames before the gap, until the next seekable subframe. On the damaged fixture (the seventh media object's sequence number changed), ffmpeg 6.1.1 outputs frames 0 to 14 equal to the source, drops 21 frames, outputs three frames that equal no frame of the source (they differ from the frames before frame 39 by up to 35,925 where the source peaks at 3,338), and from frame 39, the next seekable one, equals the source again.
- **A frame that runs past the data** (a cut file) is decoded from zero bits past the end and output whole ([Frames in packets](wma-lossless-format.md#frames-in-packets)); its values past the cut are not the source's.
- **Waiting for a seekable subframe:** at the start of the stream, after a seek and after a rejected order, a subframe that is neither seekable nor raw PCM stops its frame.

### What crosses a lost frame

This gives WMA Lossless the treatment that "What each decoder withholds after a gap" of [lossy-decoders.md](lossy-decoders.md#withheld-output) sets for the lossy decoders, since its state crosses frames as theirs does (the other lossless decoder whose state crosses units, TrueHD's, waits for its next major sync instead, below):

- **Everything in [Decoder state](#decoder-state) crosses a lost frame:** the filter parameters, the running sums, the three filters' state and the update speed. Nothing of it is rebuilt from later frames before a seekable subframe resets it. So after a gap (and after a frame the decoder cannot decode, below), every sample until the next seekable subframe depends on what was lost: the residuals themselves (their codes depend on S) as well as the filters.
- **The span:** the decoder withholds whole frames ("after a gap"), from the first frame after the gap up to the first frame whose first subframe is seekable and accepted. From that frame on the output equals an undamaged decode: the seekable subframe resets every state above, and the walk of its frame reads the same bits.
  - A frame all of whose subframes are raw PCM needs no state and is written from the first frame that starts in a packet whose seekable bit is set after the loss (where Microsoft's decoder restarts and then decodes on, so later raw frames in packets without the bit are written too); one before it is read from bits that may be no frame start, and is withheld. A lost frame counts as a loss here as a gap does.
  - A seekable subframe that is not the first of its frame (no file has one) ends the span at the end of its frame, since the frame's earlier subframes depend on the lost state.
  - In the files seekable subframes are 3 to 19 frames apart (up to 0.9 s), 27 in `master_audio_2.0_24bit.wma` (frames 0, 27 and 31); so the span is at most 18 frames there, 26 in that file, and unbounded in a stream that sends no further seekable subframe.
  - A decoder need not reconstruct the frames it withholds: their output is not written, and the next seekable subframe resets everything they would change. It then charges only the work it does.
- **The alternative** is TrueHD's ([decoders.md](decoders.md#as-built-in-step-3-truehd-and-mlp)): the parser stops handing frames to the decoder until the next seekable subframe and counts them as lost samples. It changes the parser's figures of damaged streams (today the walk reads those frames with the stale sums, as FFmpeg does, and counts their samples), so this text recommends the withheld span, which leaves the parser as it is.
- **The start of the stream:** a frame before the first accepted seekable subframe whose subframes are not all raw PCM cannot be decoded and has no output; the parser treats it as not readable yet ([Validity rules and damage](wma-lossless-format.md#validity-rules-and-damage)).

### Microsoft's decoder after a loss

Settled by black-box runs (runs 46330855047, 46742264741 and 46756034959 of `windows-wma-decode.yml`, [asf-wma.md](../formats/asf-wma.md#damaged-input-and-microsofts-decoder)); the decoder follows them, and its output equals Microsoft's bit for bit on the files named there:

- **Frames before a loss are decoded.** Microsoft's decoder decodes a frame as soon as its bits are complete: the frames the packets before a gap finished are output (FFmpeg decodes a run when the next packet arrives and drops it at a gap, 2 frames more lost). Only the frame that goes on across the gap is lost, and the bits that finish it in the packet after the gap are dropped.
- **After the loss it waits for a packet whose seekable bit is set** and decodes from its first frame start; the packets before it are not decoded. With the frames the files hold, the first frame of such a packet is the seekable one, so this is the rule above (the first frame whose first subframe is seekable), except that the frame whose start lies in a lost packet is never completed. One wrong sequence number is two gaps (the packet itself and the one after it), as in FFmpeg.
- **A media object shorter than the block alignment is no input** (a cut object, or one the next object cuts off): no output for it, the frame that goes on in it is lost, and the loss is the same as a gap; as the last object it leaves the frames before it as they are (FFmpeg decodes the cut frame from zero bits and outputs it whole).
- **The output is saturated to the sample size** where the values of a damaged frame lie outside it (the decoder wrapped them before). Of the 65,672 samples of the file with 300 overwritten bytes 45 still differ, in the frame the bytes hit. Encspect saturates there and reports the samples (`wma.sample-out-of-range`): decided by the lead on 2026-12-22, since the format stores no checksum over the decoded audio. The other lossless decoders write the low bits instead, which their checksums cover (the FLAC rule, [flac.md](../formats/flac.md#decoding)).

### Frames the decoder cannot decode

Each gets no output (`decode.frame-invalid` where the parser reports none), clears "ready" and starts a withheld span as a gap does:

- a frame the parser marks invalid or cut, a quotient that runs out of bits among them;
- the arithmetic coding flag, LPC (FFmpeg reads the parameters and decodes without them, "Expect wrong output") and a cascaded filter order above 256.

The subframes before the failing one are not written either, unlike FFmpeg's output: the parser counts the whole frame as lost ([asf-wma.md](../formats/asf-wma.md#wma-lossless)).

**Damaged units:** the format stores no checksum, and ASF none over the media objects, so a frame is flagged only by a container check (a Matroska CRC-32 element). Such a frame is written and left out of the measurements with the span after it, up to the first frame whose first subframe is seekable ([damaged-units.md](damaged-units.md)): its state reaches that far.

## Arithmetic

The decoder is integer only and lives in `Encspect.Formats.Wma.Decoding.Lossless`, outside the determinism rules of the lossy decoders ([CLAUDE.md](../../CLAUDE.md#architecture-rules)); `Vector<T>` may be used.

- **32-bit wrapping is exact in any grouping:** every sum and product above is reduced modulo 2^32 (2^16 for the coefficients), so a decoder may compute in 32-bit integers with wrapping, or sum in 64 bits and wrap once at the end; the low 32 bits are the same. No sum above reaches 2^51 (the widest: the AC filter's 16 products of a 16-bit coefficient and a 32-bit value, and the multichannel filter's 256 products with B-bit history values and 7 with 32-bit values).
- **Shifts:** the shifts of p in the cascaded and multichannel filters and of the AC filter's sum are arithmetic shifts of the wrapped 32-bit value. The entries' shifts are arithmetic on 16-bit values; halving rounds toward 0, so −1 becomes 0, while −1 >> 1 stays −1.
- **Widths:** S is unsigned 32-bit; a residual needs 32 bits (u up to 2^32 − 1 maps to −2^31 … 2^31 − 1); coefficients and entries 16 bits; histories B bits.
- **Memory:** per channel up to 8 filters of order 256 (coefficients, history and entries), 16 AC outputs, one subframe of values (F at most 16,384), and the multichannel filter's 32 × 8 history: under 1 MiB for 8 channels, whatever the stream's length.

## Cost per sample

The unit and the per-sample charge of [decoders.md](decoders.md#the-unit) apply, for each subframe:

| Stage | Units |
| --- | --- |
| output, per sample of each channel | `DecodeWork.ForSample(ceil(B / 8))`: 16 for B = 16, 19 for B = 24 (mid/side, the quantization step and the zero low bits are in it) |
| residual codes, per byte of the frame | none where the parser's walk stores the residuals in lent buffers (`CodedFrame.IsWalked`); else 16 (`DecodeWork.PerCodedByte`) |
| cascaded filters, per sample of each coded channel | 2 per tap: 2 × the sum of the channel's filter orders |
| multichannel filter, per sample of each coded channel c | 2 per tap: 2 × (R × C + c) |
| AC filter, per sample of every channel | its order Q_a |
| raw PCM subframes | the output only |

- **Why 2 a tap:** each tap is a multiply-accumulate and a sign-scaled coefficient update, as in ALAC's sign-adaptive predictor (measured at 4 units a tap, scalar) and Monkey's Audio's neural network filters (measured at half a unit a tap, in vector registers); the 16-bit histories of B = 16 vectorize as Monkey's Audio's do. `DecoderWorkTests` times it, with the high orders and the multichannel filter on built streams ([decoders.md](decoders.md#as-built-wma-lossless) has the measured ratios).
- **Measured with this model** (estimates, walked residuals): over whole files 31 to 50 units a sample for the wmvcore 12 encodes and the two rips (one cascaded filter of order 8 or 16 per channel), 58 to 68 for the 24-bit kit encodes of Windows Media Encoder 9 (two filters, 16 and 8, and in stereo the multichannel filter of order 2), 158 for its 16-bit encode and 186 for `luckynight.wma` and `wma_0x163.wma` (filters of 64 and 16 and the multichannel filter), 19 for raw PCM.
- **Per byte:** over whole files 17 to 219 units a byte (6 for raw PCM). Frame by frame, the most for a frame that codes a channel is 1,603 units a byte: a quiet frame of the kit's 16-bit encode, one channel coded at about one bit a sample (the shortest code) and the other not coded. That is the cheapest coded audio at Windows Media Encoder 9's 16-bit settings: 186 units for a sample of a coded channel at one bit, and 17 for a channel not coded. The 24-bit kit encodes stay under 810 and every other file under 525.
- **Silence:** Windows Media Encoder 9 codes digital silence with no channel coded, a frame in 14 to 22 bits: up to 178,735 units a byte (5.1 at 96 kHz, 20 units a sample of each channel: the output and the AC filter). The floor covers it, as it covers the silence of Vorbis and Opus: 2^35 units are about 50 minutes of silent 5.1 at 96 kHz, 1.7 hours at 48 kHz and 6.4 hours of silent stereo at 44.1 kHz, and a file's coded audio adds its own allowance. Where a subframe codes no channel and the AC memory and the multichannel history are all 0, its output is 0 and the state stays as it is, so a decoder may skip its stages; it still charges the output.
- **Crafted input:** 8 cascaded filters of order 256 per channel and the multichannel filter of order 32 in 8 channels cost about 4,650 units a sample of each channel at one bit a sample of a coded channel, about 37,000 units a byte; the allowance and the floor bound it as for the other decoders. A frame of 16,384 samples in 8 channels at that cost is about 6 × 10^8 units, above the 2^27 of one charge, so the decoder charges per subframe and channel (at most 16,384 × 4,650 ≈ 7.6 × 10^7).
- **Recommended:** 4,096 units a byte declared (**estimate**): quiet coded frames of Windows Media Encoder 9 need about 1,600 at the weights above, so the default 2,048 would leave little room if the measured weight of a tap comes out higher; silence is the floor's.

## Points to settle against Microsoft's decoder

FFmpeg's choices that the files at hand do not confirm as Microsoft's. Items 2 to 10 occur in no file at hand, so none of them changes the output of any; each is a candidate for a file that exercises it. Items 1 and 11 need Microsoft's PCM of the committed fixtures.

1. **The whole output.** Lossless and identical to the source in the 12 streams whose source is at hand, so Microsoft's decoder must give the same samples; its PCM has not been compared ([What Microsoft's output showed](#what-microsofts-output-showed)).
2. **The start trim,** which FFmpeg reads and does not apply. No file has one; an encoder that writes one would show whether Microsoft's count drops it.
3. **An end trim in a frame that is not the last,** and where the frames after it go.
4. **Subframes that differ between channels:** FFmpeg reads and reconstructs every channel in every subframe. A file encoded with variable subframe sizes would settle it (no encoder at hand wrote one).
5. **Filters added at a seekable subframe:** cleared (this text) or keeping what they held (FFmpeg).
6. **The update speed without the V3 RTM flag** where a filter has filtered a number of samples that its order does not divide (FFmpeg's buffer position).
7. **Coefficients sent in a seekable subframe** (cascaded and multichannel): their sign and scale, read as unsigned by FFmpeg ([Seekable subframe parameters](wma-lossless-format.md#seekable-subframe-parameters)).
8. **Values outside B bits** at the output: wrapped (FFmpeg) or clipped.
9. **A seekable raw PCM subframe, and a coded subframe after a raw PCM subframe:** what the state is there.
10. **The tools FFmpeg does not apply:** LPC, arithmetic coding, the transient, the dynamic range gain. Run 48698351174 of `windows-wma-decode.yml` (Windows Server 2025 24H2, 10.0.26100.33828, `WMADMOD.DLL` 10.0.26100.33438) probed the first two with files that are Microsoft's, with one frame changed ([development.md](../development.md#wma-lossless-lpc-and-arithmetic-coding-probe)):
    - **LPC is applied** by Microsoft's decoder: the output of the changed frame follows the coefficients (equal to the untouched output for a coefficient of 0, the same for the same value at two scalings, so the coefficient has the scaling's fractional bits), and no other frame changes. Its filter is not determined.
    - **Arithmetic coding flag set, the rest of the subframe left in the original coding:** the frames from the changed one to the next packet with a seekable subframe are not output, as after a lost packet and as for the zero-low-bits control (an invalid frame). The probe cannot tell an unsupported mode from bits that are invalid as arithmetic-coded data, so support for arithmetic coding is not determined.
    - The transient and the dynamic range gain are not probed.
11. **Damaged input:** which frames Microsoft's decoder drops or conceals after a gap or a cut, and whether it waits for a seekable subframe (its counts of the two derived fixtures differ from FFmpeg's and the analyzer's, below). The decoder follows the parser's walk and withholds as above; [asf-wma.md](../formats/asf-wma.md#reference-for-sample-counts) plans the damaged-input behavior from Microsoft's records.

## What Microsoft's output showed

- **Sample counts** (run 46257934870 of `windows-wma-decode.yml`, the Source Reader of Windows Server 2025, `WMADMOD.DLL` 10.0.26100.33438): 88,200, 88,200 and 24,000 for the three Windows fixtures, equal to FFmpeg's and the analyzer's. On the damaged fixture 65,672 (the analyzer 73,864, ffmpeg 9.0.2 45,192); on the object-cut fixture 83,968 (the analyzer and ffmpeg 88,064).
- **PCM:** run 46330855047 wrote the Source Reader's floats of the five Lossless fixtures (see [As built](#as-built-against-microsofts-pcm)). The samples it writes are floats at full scale, which hold 16- and 24-bit integers exactly.
- **Next step:** add `tests/fixtures/asf/external-windows-wma92lossless-*.wma` and `tests/fixtures/asf/derived-windows-wma92lossless-*.asf` to that step and run the workflow once; the three Windows fixtures are then compared bit for bit (item 1), and the derived ones show Microsoft's samples around a gap and a cut (item 11).

## As built against Microsoft's PCM

The decoder of `src/Encspect.Formats.Wma/Decoding/Lossless` follows this text; Microsoft's PCM of run 46330855047 against it ([development.md](../development.md#wma-lossless-decoding)):

- **Item 1 settled:** the three Windows fixtures equal Microsoft's output bit for bit.
- **Item 11, what Microsoft shows:** on the object-cut fixture Microsoft writes 41 frames, equal to the analyzer's first 41 (the analyzer's 42nd, the frame its last packet ends in, is the cut frame; FFmpeg writes it too). On the damaged fixture Microsoft writes frames 0 to 16, then 18 and 19, then 30 to 43 of the undamaged file, each equal to it at its frame number, and drops the others: it does not wait for the seekable subframe at frame 39 as FFmpeg and the analyzer do, so it keeps more state across the gap than this text assumes, or conceals. Its rule is not determined.
- **Items 2 to 10 open:** no committed file exercises them.
- **Decisions of the lead (2026-11-30):** withhold whole frames up to the next seekable subframe, with the parser unchanged; clear every filter at a seekable subframe; declare 4,096 units a byte.

## Not determined

- Microsoft's handling of every item under [Points to settle](#points-to-settle-against-microsofts-decoder); its PCM of any Lossless file.
- What the transient and the dynamic range gain do; what arithmetic coding codes and whether Microsoft's decoder supports it (a frame with the flag set and the original coding after it is dropped, which an unsupported mode and invalid data would both cause); the exact LPC filter (order, recursion, place in the chain, rounding), which the decoder applies.

## Implementer's sources

**Never read, whatever the folder:**

- the scratch folder `wmal-throwaway` and the cache folder `.cache/wmadesc-lossless-decoding` (FFmpeg's sources, the public files, the throwaway decoder of this supplement and its scripts, and the notes of the session that wrote it); any folder named `wmal-*` or `wmadesc-*`, as [wma-pro-format.md](wma-pro-format.md#implementers-sources) lists them;
- FFmpeg's `wmalosslessdec.c`, `lossless_audiodsp.c` and its assembly versions, `wma_common.c` and `get_bits.h`, and any other FFmpeg source or copy;
- the files the other WMA descriptions mark as not safe.

**Safe:**

- this document and [wma-lossless-format.md](wma-lossless-format.md), [asf-wma.md](../formats/asf-wma.md) and the plan;
- the WMA Lossless parser (`src/Encspect.Formats.Wma/WmaLosslessParser.cs` and the `Lossless*.cs` files), written clean-room from the format description (decision 10 of [decoders.md](decoders.md#decisions)), and its tests;
- the project's other decoders for generic parts (the PCM path, lending, the work charge, withholding);
- the committed fixtures, the private sample kit and its `sources`, and the public files by the hashes of [wma-lossless-format.md](wma-lossless-format.md#sources).

**Tables:** none. The format has no codebooks or fixed tables; every constant is in the text above.
