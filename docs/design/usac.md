# USAC (xHE-AAC): the design of plan 0.5 item 4

Status: draft of 2026-11-30, for the lead's decisions; nothing of it is built. It designs item 4 of [plan.md](../plan.md#05-aac-and-wma), step 14 of [lossy-decoders.md](lossy-decoders.md#order), on top of the AAC decoders ([As built: AAC LC](lossy-decoders.md#as-built-aac-lc), [HE-AAC](lossy-decoders.md#as-built-he-aac), [Main and LTP](lossy-decoders.md#as-built-aac-main-and-ltp), [ER](lossy-decoders.md#as-built-aac-er), [ELD](lossy-decoders.md#as-built-aac-eld)). The decoder contract, the determinism rules, withheld output, damaged units and the cross-check bounds of [lossy-decoders.md](lossy-decoders.md), [decoders.md](decoders.md) and [damaged-units.md](damaged-units.md) apply as they are; this text adds what USAC brings. Where it sets out options, the [decisions](#decisions-for-the-lead) are the lead's. Claims no source read here confirms are marked **unverified**, figures worked out rather than measured **estimate**. A decision with no precedent in the earlier AAC and WMA decoders says so: **no precedent**.

## In short

- **USAC is a second codec under the AAC codec ID:** arithmetic-coded spectra in the frequency domain core (FD), a linear prediction domain core (LPD: ACELP and TCX) with transitions between the two, enhanced SBR (eSBR: the harmonic transposer, PVC, inter-TES, ratios 2:1, 8:3 and 4:1), MPEG Surround 2-1-2, complex prediction stereo, AudioPreRoll and MPEG-D DRC with loudness information.
- **Today the parser reads the UsacConfig and one bit of each access unit,** usacIndependencyFlag. Elements carry no lengths, so nothing past the first channel element can be found without walking every tool's syntax.
- **Six pull requests are proposed** ([decision 1](#decisions-for-the-lead)): the whole walk first (every element, every tool's syntax, the graphs), then the FD decoder, eSBR, LPD, MPEG Surround 2-1-2, and DRC and loudness as stated figures.
- **Decoded:** every tool libxaac decodes, at any channel count the elements give. **Read, not decoded:** time-warped MDCT (libxaac refuses it, no conformance stream has it), the multichannel MPEG Surround and SAOC extension elements, and DRC gains and loudness normalization, which are stated figures, never applied (decision 9 of [lossy-decoders.md](lossy-decoders.md#decisions)).
- **Sources:** libxaac (Apache 2.0, the commit `libxaac_tool.py` pins) for the structure; ISO/IEC 23003-3 and 23003-4 are not in the project's private cache, so "follow the standard" can only be applied where the conformance reference waveforms show what the standard's decoder outputs ([Where libxaac departs from the standard](#where-libxaac-departs-from-the-standard)).
- **References:** the ISO/IEC 23003-3:2019 conformance sequences, 916 streams with 24-bit reference waveforms, public on ISO's maintenance portal; libxaac's test decoder and FFmpeg 8.0.1 (CI's) as black boxes.

## The lead's standing decisions for this item

Given on 2026-11-30, applied throughout:

- **Where libxaac departs from ISO/IEC 23003-3 (or 23003-4), the decoder follows the standard.** The difference is recorded as an explained difference in the cross-check, with the clause, as the AAC work did (the SBR crossover rule of 14496-3 4.6.18.5, the TNS order limit).
- **Where the standard is silent or ambiguous,** the decoder follows libxaac and says so.
- **Every place known to depart** is listed with its clause ([below](#where-libxaac-departs-from-the-standard)).
- **Recommendations that follow the patterns of the earlier AAC and WMA decoders are accepted;** the ones marked **no precedent** wait for the lead.

## What USAC brings

### The access unit

- **usacIndependencyFlag** starts every access unit. An independent unit can be parsed and decoded without the unit before it: the arithmetic coder's context is reset, SBR and MPEG Surround code nothing as differences in time, complex prediction takes nothing from the previous frame (libxaac `ixheaacd_spectrum_dec.c`, `ixheaacd_ext_ch_ele.c`, `ixheaacd_mps_parse.c`, `ixheaacd_env_extr.c` read it). The overlap of the transforms and the LPD state still cross it.
- **The elements follow the UsacDecoderConfig in order:** single channel (SCE), channel pair (CPE), LFE and extension elements (EXT), with no element IDs and, for the channel elements, no lengths (`ixheaacd_usac_process`, `ixheaacd_process.c`). An extension element carries a presence bit, a length (or its default) and, if fragmented, two bits of fragmentation (`ixheaacd_read_ext_element`).
- **Frame lengths** (coreSbrFrameLengthIndex, Table 72 as the parser cites it): a core of 768 or 1,024 samples, output frames of 768, 1,024, 2,048 or 4,096 samples.

### The FD core

- **ics_info, scalefactors and window sequences** close to AAC's, with the 768-sample frame's band tables beside the 1,024 ones.
- **Arithmetic-coded spectra:** 2-tuples coded with a context of the neighboring tuples of this and the previous frame, escapes as further bit planes, and arith_reset_flag in a dependent unit (`ixheaacd_arith_dec.c`: `ixheaacd_arith_map_context` maps the previous frame's context where the frame length changed, `ixheaacd_arith_get_context`, `ixheaacd_arith_decode`). The coder is integer; its values are exact.
- **Noise filling:** a noise level and offset per channel; zero lines are filled from a generator with a seed per channel (`ixheaacd_randomsign_fix`, `seed_value[ch]`).
- **TNS,** with a common TNS for a pair (`ixheaacd_read_tns_u`).
- **Stereo:** mid/side per band, and complex prediction stereo, which predicts the residual from the downmix's real part and an estimate of its imaginary part (the MDST of the current frame, optionally with the previous frame's downmix, `use_prev_frame`), with coefficients coded per band, possibly as differences in time (`ixheaacd_cplx_pred_data`, `ixheaacd_estimate_dmx_im`, `ixheaacd_cplx_pred_upmixing`).
- **Time-warped MDCT** (tw_mdct in the element's configuration): libxaac refuses it at initialization (`ixheaacd_create.c`, return -1 unless error concealment is on).

### The LPD core

- **lpd_channel_stream:** acelp_core_mode, lpd_mode (the split of the frame into ACELP frames and TCX frames of one, two or four quarters), bpf_control_info, core_mode_last and fac_data_present, the LPC data (absolute and relative quantization through the algebraic vector quantizer), and per part either ACELP (the adaptive and algebraic codebooks, gains) or TCX (an arithmetic-coded spectrum, its global gain and noise factor) (`ixheaacd_acelp_bitparse.c`, `ixheaacd_lpc_dec.c`, `ixheaacd_avq_dec.c`).
- **Reconstruction:** LPC interpolation and the synthesis filter, ACELP's excitation, TCX's frequency-domain noise shaping from the LPC (`ixheaacd_tcx_fwd_mdct.c`, `ixheaacd_tcx_fwd_alcnx.c`), the bass postfilter, de-emphasis (`ixheaacd_lpc.c`: `ixheaacd_lpd_dec`, `ixheaacd_bass_post_filter`).
- **Transitions:** forward aliasing cancellation (FAC) where the core switches between FD and LPD and between ACELP and TCX (`ixheaacd_fwd_alias_cnx.c`, `ixheaacd_imdct.c`).

### eSBR

- **SBR inside the channel elements,** without a fill element and without a length: the SBR data follows each element's core data (`ixheaacd_sbr_ext_data_read` hands the rest of the access unit to the SBR parser, which reads to its end); the default header is in the configuration and a frame may send another.
- **Ratios:** 2:1 as in HE-AAC, 8:3 over a 768-sample core and 4:1, with QMF analysis banks of 32, 24 and 16 bands.
- **The harmonic transposer** (harmonicSBR in the configuration, sbrPatchingMode per frame): a QMF-based transposer (`ixheaacd_hbe_trans.c`) and a DFT-based one (`ixheaacd_hbe_dft_trans.c`), chosen in libxaac by `esbr_hq`, 0 by default.
- **PVC** (predictive vector coding, bs_pvc): the high band's envelope predicted from the low band in PVC frames (`ixheaacd_pred_vec_block.c`).
- **Inter-TES** (bs_interTes): temporal envelope shaping of the generated band per envelope (`ixheaacd_apply_inter_tes`, `ixheaacd_esbr_envcal.c`).

### MPEG Surround 2-1-2

- **stereoConfigIndex 1 to 3** of a channel pair element: 1 codes a mono downmix and parameters; 2 adds a residual as the core's second channel; 3 codes the pair as pseudo left/right (bsPseudoLr) with a residual. The parameters follow the SBR data (`ixheaacd_mps_frame_parsing`) and are applied in the QMF domain of eSBR (`ixheaacd_mps_apply`), so MPEG Surround 2-1-2 needs eSBR.
- **The parser already reads Mps212Config** (`AudioSpecificConfig.cs`, as libxaac's `ixheaacd_mps212_config`).

### Extensions

- **AudioPreRoll** (extension element type 3, the first element): a configuration (a UsacConfig), the crossfade flag and up to a few pre-roll access units with their lengths (`ixheaacd_audio_preroll_parsing`, `ixheaacd_decode_main.c`). libxaac decodes the pre-roll units at the stream's start and where the configuration changes, and skips them where the configuration equals the last one; its test decoder keeps only the last unit's output (`test/decoder/ixheaacd_main.c`, `num_preroll`).
- **DRC** (type 4): uniDrcConfig in the element's configuration and uniDrcGain in its payloads (ISO/IEC 23003-4; libxaac `decoder/drc_src`); **loudness information** in the configuration extension of type 2 (loudnessInfoSet), which the parser peeks at for exhale's layout.
- **Fill** (type 0), **MPEG Surround** (1) and **SAOC** (2) elements, and the **stream ID** configuration extension (7).

### Where USAC streams come from

- **MP4** (object type 42 in the esds), including fragmented MP4, with sync samples and the `prol` sample groups the MP4 parser reads (`Mp4Parser.SampleTable.cs`).
- **Matroska** with `A_AAC` and an AudioSpecificConfig of type 42: routed to the AAC codec parser like the other types; no fixture holds one (**unverified** until the first pull request adds one).
- **LATM and LOAS:** the transport of broadcast xHE-AAC; not parsed ([planned.md, item 3](../formats/planned.md#3-aac-in-latm-and-loas), after 0.5).
- **Raw:** USAC has no ADTS form; a bare stream of access units (libxaac's encoder writes one) has no framing the analyzer can detect, so it is out of scope.

## What the parser reads today, and what the walk must add

**Read today** ([aac.md](../formats/aac.md#what-is-read)):

- UsacConfig: the rate, coreSbrFrameLengthIndex, the channel configuration or UsacChannelConfig, each element's core settings (tw_mdct, noiseFilling), its SBR defaults (harmonicSBR, bs_interTes, bs_pvc, the default header) and stereoConfigIndex with Mps212Config, each extension element's type, configuration length, default length and fragmentation, and the configuration extensions' types and lengths (`AudioSpecificConfig.UsacConfig`, `UsacLayout`).
- Not read inside the configuration: uniDrcConfig and the other extension elements' configurations (skipped by length), loudnessInfoSet (skipped by length, peeked at for exhale's layout).
- Each access unit: its offset, length and usacIndependencyFlag ("Independent Access Units"); `aac.usac-frames-not-analyzed` says the rest is not read (`AacCodecParser.cs`).
- The decoder starts a session for every stream and refuses USAC (`decode.not-possible`).

**What the walk must add, in syntax order:**

- **Each channel element:** UsacCoreCoderData (core_mode per channel, the pair's common window, mid/side masks, complex prediction data, common TNS), fd_channel_stream (global gain, noise filling, ics_info, scalefactors, TNS, the arithmetic-coded spectrum with arith_reset_flag, fac_data) or lpd_channel_stream (as above), then the element's SBR data and, for a pair with stereoConfigIndex above 0, its MPEG Surround 2-1-2 frame.
- **Each extension element:** presence, length, fragmentation; a pre-roll element's configuration (read as a UsacConfig with the same code), its access units, each walked as an access unit of its own; a DRC element's uniDrcGain; the others by length.
- **State the walk carries across access units,** since the syntax depends on it: the arithmetic coder's context per channel (the previous frame's tuples, mapped where the frame length changes), the last core mode and window per channel, the SBR header in use, and MPEG Surround's previous parameter set count where time-differential coding refers to it (**unverified** beyond what `ixheaacd_mps_parse.c` reads; the first pull request settles it). A gap breaks this state ([Damaged units and dependencies](#damaged-units-and-dependencies)).
- **Findings** for what the syntax forbids: a channel element or SBR data that reads past the access unit, an extension payload longer than the bytes left, a reserved lpd_mode, an arithmetic escape beyond the largest value the decoder takes, an access unit with bits left over, a dependent first access unit, a pre-roll configuration that differs from the stream's, and MP4 sync samples or `prol` groups that disagree with usacIndependencyFlag (the finding [lossy-decoders.md](lossy-decoders.md#usac-encoders-and-what-their-files-show) asks for).
- **Cost of the walk:** the arithmetic coder decodes every tuple, so the structure pass of a USAC stream costs about what the AAC walk that decodes its Huffman values costs (**estimate**), measured in the first pull request against decision 10's 1.5 times.

## Scope

### Decoded

| Tool | Source to follow | Conformance sheet |
| --- | --- | --- |
| FD core with arithmetic coding, noise filling, TNS, mid/side, complex prediction, 768 and 1,024 core frames, LFE | libxaac, the standard where it departs | "FD core UsacSCE" (184 streams), "FD core UsacCPE" (346) |
| LPD core: ACELP, TCX, LPC with the vector quantizer, bass postfilter, FAC transitions | libxaac | "LPD core UsacSCE" (14), "LPD core UsacCPE" (18), "Comb. core UsacSCE" (42), "Comb. core UsacCPE" (49) |
| eSBR: 2:1, 8:3, 4:1; harmonic transposer; PVC; inter-TES | libxaac, with the HE-AAC decoder's SBR | "eSBR" (39) |
| MPEG Surround 2-1-2, stereoConfigIndex 1 to 3 | libxaac | "MPS212" (205) |
| AudioPreRoll | libxaac's handling, with decision 4 | "Extensions" (19, the `I-foo` cases) |

- **Channels:** every channel the elements give. libxaac stops at two (`MAX_NUM_CHANNELS_USAC_LVL2` 2, `ixheaacd_cnst.h`; `ixheaacd_usac_process` returns -1 beyond it), and every conformance stream is mono or stereo. The elements decode apart from each other, so the decoder takes more (decision 3).

### Read, not decoded

| Tool | Why | What the decoder does |
| --- | --- | --- |
| Time-warped MDCT | libxaac refuses it; no conformance stream codes it (no column of the FD sheets names it); no encoder in reach writes it (**unverified** for Fraunhofer's) | `decode.not-possible` with the reason; the walk reads tw_data so the rest of the unit is read |
| DRC gains, loudness normalization, the peak limiter | decision 9 of [lossy-decoders.md](lossy-decoders.md#decisions): no decoder-side gains but Opus's output gain; libxaac applies none by default (its test decoder turns DRC on only on request, `mpeg_d_drc_on`) | nothing; the stated loudness and the DRC sets are reported (decision 8) |
| MPEG Surround and SAOC extension elements | MPEG Surround beyond 2-1-2 is left out ([lossy-decoders.md](lossy-decoders.md#what-each-decoder-covers)) | read by length; their channels are not output, as a coupling channel element's are not |
| The stream ID configuration extension | a label | shown |

## Where libxaac departs from the standard

The standard is not at hand: ISO/IEC 23003-3 and 23003-4 are neither in the private cache nor free, and the lead's rule is that nothing is bought. ISO's maintenance portal publishes the 2019 conformance sequences, their tables and the reference software, not the text. So the list below is what libxaac's code shows against what the conformance waveforms or the AAC work already established; clauses of 23003-3 are given where the parser already cites them and otherwise left for the first reader with a copy.

- **Inverse quantization:** libxaac takes |q|^(4/3) above 1,024 by linear interpolation in a table of 13 fractional bits and clamps |q| to 8,191 (`ixheaacd_esc_iquant`, `ixheaacd_arith_dec.c`). The AAC LC decoder computes the power exactly, since 14496-3 defines it so and libxaac's table was off by up to about 12 LSB at loud peaks ([As built: AAC LC](lossy-decoders.md#as-built-aac-lc)); the USAC decoder does the same. Whether 23003-3 limits |q| to 8,191 for arithmetic-coded spectra is **unverified**; the first pull request finds the largest value in the conformance streams and the encoders' files, and the decoder clamps only if a reference waveform shows a clamp.
- **TNS** in 16-bit coefficients (`ixheaacd_tns.c`, `WORD16` filter coefficients). The AAC LC decoder filters with the coefficients in single precision, since libxaac's 16-bit path amplified the rounding by up to 9,739 LSB; the USAC decoder does the same, and the cross-check lists the difference where it shows.
- **The FD core and MPEG Surround in fixed point** (`ixheaacd_imdct.c`, `ixheaacd_mps_*`): the decoder computes in single precision, the rule of [As built: AAC LC](lossy-decoders.md#as-built-aac-lc). LPD and eSBR are single precision in libxaac too (`FLOAT32` throughout `ixheaacd_acelp_decode.c`, `ixheaacd_lpc.c`, `ixheaacd_hbe_trans.c`, `ixheaacd_esbr_envcal.c`), so there the decoder follows libxaac's arithmetic closely.
- **SBR patches:** libxaac's `ixheaacd_generate_hf` differs from Figure 4.48 of ISO/IEC 14496-3 in some 2,371 header combinations; the HE-AAC decoder follows the figure ([As built: HE-AAC](lossy-decoders.md#as-built-he-aac)). eSBR's patching without the harmonic transposer is SBR's; that 23003-3 keeps Figure 4.48 for it is **unverified**, and the decoder keeps the figure until a reference waveform says otherwise.
- **The SBR crossover rule** of 14496-3 4.6.18.5 is one libxaac keeps (`ixheaacd_rescale_x_overlap`); the shared SBR code applies it to eSBR as well.
- **To be checked against the reference waveforms, not known to depart:** the AudioPreRoll handling (decoded at the start and at a change of configuration, skipped otherwise), the choice between the QMF-based and the DFT-based harmonic transposer (decision 6), the seed and generator of noise filling, the clamp of the arithmetic escapes.

Each difference the cross-checks find is added here with its evidence, as the AAC work recorded am02_44's intensity bands and the ER AAC LC failures.

## Damaged units and dependencies

### What crosses an access unit

| State | Crosses an independent unit | Exact after a pure function of the last unit |
| --- | --- | --- |
| The arithmetic coder's context (the previous frame's tuples) | no: reset | yes: the walk cannot read a dependent unit without it |
| Complex prediction's previous downmix (use_prev_frame) and its coefficients coded in time | no | yes |
| The FD overlap (one frame), TCX's overlap and FAC's memory | yes | yes |
| LPD: the LPC of the last frame, ACELP's past excitation (up to the largest pitch lag), the synthesis and de-emphasis filters, the bass postfilter | yes | no: recursive filters |
| eSBR: the QMF banks, the generator's history, smoothing, the harmonic transposer's buffers, PVC's time smoothing | yes (envelopes are coded without time differences) | QMF and transposer buffers yes; smoothing converges |
| MPEG Surround 2-1-2: the hybrid banks, the decorrelators, parameter smoothing | yes (parameters coded without time differences) | decorrelators no |

### Rules proposed

- **After a gap, the walk stops at the dependent units:** without the context their spectra cannot even be read. A dependent unit after a gap, before the next unit that is independent, is handed unreadable and counted lost ([samples-definition.md](samples-definition.md)'s "state was lost"), with one finding per stream and the count. A dependent unit whose every arithmetic-coded spectrum sets arith_reset_flag can be read and is (decision 2).
- **The decoder** starts again at the first unit read after the gap and withholds what depends on the lost state ("after a gap"): the FD overlap (one frame, exact), and for LPD, eSBR and MPEG Surround 2-1-2 the spans of the table below, set from fixtures as Speex's were.
- **AudioPreRoll** (decision 4): at the stream's start, after a gap and where the configuration changes, the decoder decodes the pre-roll units and discards their output, as libxaac does; elsewhere it skips them. Their output is never written and their samples are not counted, so positions count only the stream's own units.
- **A stream that starts dependent** (a file cut from a longer stream): its units before the first independent one are lost as after a gap, with a finding. This differs from AAC Main and LTP, which take a stream's start as synchronized (decision 4 of [aac-main-ltp-er.md](aac-main-ltp-er.md#decisions-for-the-lead)), because here the walk cannot read them at all.
- **A failed checksum:** USAC streams store none of their own (no ADTS, no CRC in the syntax); a container's (a Matroska CRC-32 element) fails a unit as for every codec ([damaged-units.md](damaged-units.md#per-format-as-recommended)). The unit is decoded and written; the decoder keeps its state, and the measurements leave out the unit, the dependent units up to the next independent one, and from there the after-gap span ("checksum failed").
- **Broken syntax** (a channel element that reads past the unit, a reserved lpd_mode, an impossible escape): a finding and a gap, never concealed. libxaac's error concealment (`ixheaacd_usac_ec.c`) is off in every cross-check (`-err_conceal:0`, its default).
- **A configuration that changes inside the stream** (a pre-roll element whose UsacConfig differs from the stream's): the parser ends the stream there and starts another with the new configuration, as [lossy-decoders.md](lossy-decoders.md#the-pcm-handed-to-the-sink) asks of a format change, where the container's route lets a codec parser split a stream (**unverified** for MP4's packet route; if it cannot, the units after the change are `decode.frame-invalid` and the finding says why).

### Withheld after a gap, per tool (estimates, set by fixtures)

| Tool | Withheld |
| --- | --- |
| FD | one output frame (the overlap), exact |
| LPD | the first frame and the next two (**estimate**: the synthesis filter and the bass postfilter converge within a few frames); a hand-built gap file measures the decay against the undamaged decode and fixes the count |
| eSBR | as HE-AAC: the first frame, then until the SBR smoothing has run a frame; with the harmonic transposer one frame more for its buffers (**estimate**) |
| MPEG Surround 2-1-2 | two frames for the decorrelators and smoothing (**estimate**) |
| After a unit with AudioPreRoll | decision 4 |

## Determinism

The lossy decoders' rules apply as they are; the points USAC adds:

- **Exact parts:** the arithmetic decoder, the vector quantizer of the LPC and the algebraic codebook indexes are integer code in the parser, so the walk's values are exact on every platform.
- **Float kernels,** each `[MethodImpl(MethodImplOptions.AggressiveOptimization)]`, no fused multiply-add, element-wise `Vector128` at most: the FD transforms (with the 768-sample frame's sizes, below), TNS, complex prediction's MDST estimate, the LPC synthesis and weighting filters, ACELP's interpolation, TCX's noise shaping, FAC, the bass postfilter, the QMF banks of 16, 24, 32 and 64 bands, the harmonic transposer, PVC, inter-TES, MPEG Surround's hybrid banks, decorrelators and mixing.
- **Transcendentals through `DetMath`:** the windows, the LSP and LSF conversions, the noise filling and gain tables built at start, the transposer's phases, MPEG Surround's parameter dequantization where it is not tabulated. Tables the standard or libxaac defines (codebooks, the arithmetic coder's tables, the LPC and AVQ tables, PVC's matrices, the MPEG Surround tables) are format data generated from libxaac with `--check` in CI, as `make_sbr_tables.py` does ([development.md](../development.md#where-the-format-tables-come-from)).
- **Transform sizes:** the 768-sample core needs DCT-IV sizes of 3 times a power of two (1,536 and 192 for FD; TCX's 192, 384 and 768 and FAC's lengths), so `InverseMdct` gains radix-3 sums beside the 15-point ones of the 960 frame.
- **Recursive states flushed below 1e-30** at the start of each access unit and after a gap: the LPC synthesis and de-emphasis memories, the bass postfilter, ACELP's excitation history, SBR's smoothing, MPEG Surround's decorrelators and smoothing.
- **Clamps:** every gain and scale exponent to the range its syntax allows (global gains, noise levels, ACELP and TCX gains, SBR envelopes as in HE-AAC, the MPEG Surround parameter indexes); an LPC whose line spectral frequencies are out of order is reordered with libxaac's minimum distance (`ixheaacd_reorder_lsf`) before the filter is built, so no synthesis filter is unstable.
- **Pinned** by each fixture's PCM hash in its `.decode.json` golden (decision 14 of [lossy-decoders.md](lossy-decoders.md#decisions)); `MeasurementDeterminismTests` scans the assembly.

## Cost and memory

**A decoder of its own:** `UsacDecoder`, in `Encspect.Formats.Aac.Decoding`, beside `AacDecoder`, with its own codec ID for its sessions (as AC-3 and E-AC-3, TrueHD and MLP have two), so that its per-byte allowance is its own and AAC's 32,768 stays ([decision 5](#decisions-for-the-lead)). It shares the FD tools, the transforms and SBR with the AAC decoder.

**Work units,** all **estimates** each pull request measures in `DecoderWorkTests` (at most twice the FLAC reference's time per unit):

| Stage | Units | When |
| --- | --- | --- |
| output | 22 per output sample of each channel | always |
| FD core | AAC LC's weights: 2 per dequantized line, 22 (long) or 16 (short) per sample for the transform at 1,024 (20 and 14 at 768), 2 for the window and overlap, the TNS order per filtered line, 3 per noise-filled line | FD frames |
| Complex prediction | 16 per line of the pair (the MDST estimate's filter and the upmix) | pairs with complex prediction |
| LPD | ACELP 60 per core sample (synthesis of order 16, interpolation, codebook), TCX the transform's weight plus 16 per line for noise shaping, FAC 40 per sample of its span, bass postfilter 30 per core sample | LPD frames |
| eSBR | 400 per output sample, as SBR (the 16- and 24-band analysis banks included) | streams with SBR |
| Harmonic transposer | 600 per output sample | frames with sbrPatchingMode 0 |
| PVC, inter-TES | 20 per output sample each | where used |
| MPEG Surround 2-1-2 | 500 per output sample of each output channel | stereoConfigIndex above 0 |
| Walk | none (the structure pass's cost) | |

- **Per-byte allowance** ([decision 5](#decisions-for-the-lead)): xHE-AAC's lowest rates cost far more per byte than AAC's. A stereo stream at 12 kbit/s with 4:1 eSBR, the harmonic transposer and MPEG Surround 2-1-2 at 44.1 kHz charges about 1,350 units per output sample of each channel, about 1.2 × 10^8 a second against 1,500 bytes: about 80,000 units a byte (**estimate**; the lowest rates Fraunhofer's encoder accepts are **unverified**). Silence is covered by the floor, as for Vorbis and Opus.
- **Memory per stream:** per channel the FD overlap, the arithmetic context (512 tuples), LPD's buffers (a few KB), eSBR's QMF and transposer buffers (about 100 KB, **estimate**) and MPEG Surround's banks and decorrelators (about 100 KB, **estimate**): under 1 MB for stereo, inside the 4 MB [lossy-decoders.md](lossy-decoders.md#memory-per-stream) sets for AAC. `MemoryTests` gets a long USAC stream of each core.

## Figures and coding graphs

These rows join the AAC table of [the survey](coding-graphs.md#aac-adts-adif-mp4-matroska) in the pull request that reads their fields ([CLAUDE.md](../../CLAUDE.md)): the walk's pull request builds them all, since the walk reads every field. They replace the survey's row "Coded bandwidth, block switching and stereo coding of xHE-AAC (USAC)".

| Candidate | Field and source | Kept per unit | Name and form |
| --- | --- | --- | --- |
| The existing AAC rows for FD channel streams | window sequence, window shape, max_sfb, TNS, mid/side masks, the arithmetic-coded values | as AAC's | "Block Usage", "Block Sizes", "Window Shapes", "Coded Bandwidth", "Last Non-Zero Coefficient", "Non-Zero Coefficients", "Escape-Coded Coefficients" (values coded with the escape symbol), "TNS", "Mid/Side Bands", "Stereo Coding" |
| Core mode per channel stream | core_mode: FD or LPD | 1 byte per channel stream | "Core Modes", a category series (**no precedent**: decision 7) |
| LPD frame split | lpd_mode: which quarters are ACELP and which TCX of what length | 1 byte per LPD channel stream | "LPD Modes", grouped as "ACELP only", "TCX only", "ACELP and TCX" in the statistics, the 26 modes in the series |
| Coded bandwidth of TCX | the last non-zero line of each TCX spectrum, in Hz | in the unit's "Last Non-Zero Coefficient" | joins the existing series; ACELP frames add no value |
| Stereo coding of pairs | mid/side, complex prediction (with its direction), left/right, MPEG Surround 2-1-2 | 1 byte per pair | "Stereo Coding" gains "Complex prediction" and "MPEG Surround 2-1-2" as categories; "Complex Prediction Bands", a share per unit beside "Mid/Side Bands" |
| Noise filling | noise_level above 0 per channel stream | 1 byte per channel stream | "Noise Filling", a flag series per channel stream, beside "Noise Substitution" (a different tool, named apart) |
| eSBR | frame class, envelopes, sbrPatchingMode, PVC frames, inter-TES | 2 bytes per SBR channel, 1 byte per frame for each flag | "SBR Frame Classes" and "SBR Envelopes" as HE-AAC's (a PVC frame counts its own category), "Harmonic Transposer" and "PVC" as flag series, "Inter-TES" as a share of envelopes |
| MPEG Surround 2-1-2 parameter sets | the parameter sets per frame and their time slots | 1 byte per frame | "MPEG Surround Parameter Sets", the counterpart of "Parametric Stereo Envelopes" |
| Independent access units | usacIndependencyFlag | 1 byte per unit | the statistic exists; "Independent Access Units" becomes a flag series |
| Access units with AudioPreRoll | the pre-roll element's presence and its unit count | 1 byte per unit | "Pre-Roll Access Units", a statistic and a flag series |
| Stated loudness and DRC | loudnessInfoSet (program loudness, anchor loudness, sample and true peak, the measurement system), the DRC sets and their effect types, uniDrcGain per unit | none per unit for the configuration; the gain's minimum per unit | statistics under "Loudness (Stated)" and "DRC Sets"; "DRC Gain" a numeric series in dB per unit (**no precedent** in a decoded format: AC-3's "Blocks With Dynamic Range Gain" is a count, so AC-3 and AAC's dynamic_range_info get the same series queued, by the survey rule) |

- **Not proposed:** ACELP's pitch lags and gains (Speex's and SILK's are queued or not planned, so the three would come together), the LPC indexes, the arithmetic coder's contexts, MPEG Surround's parameter values per band (a heat map, after the replicated-bands view, like the phase differences of parametric stereo).
- **Stated, never measured:** the loudness the stream states stands beside the measured loudness, never under the same name ([spectral-analysis.md](spectral-analysis.md), the word "stated").

## Fixtures

### Encoder-written, committed

- **exhale 1.2.2** (`exhale_tool.py`, already in use): FD only, with and without eSBR, every bitrate mode; the existing `exhale.m4a` and `exhale-sbr.m4a` decode in the FD and eSBR pull requests.
- **libxaac's encoder** (Apache 2.0, the pinned commit; its README lists more than the "64 and 96 kbps only" of [lossy-decoders.md](lossy-decoders.md#usac-encoders-and-what-their-files-show), which this change corrects): FD, LPD (`-usac:2`) and switched (`-usac:0`) modes, every coreSbrFrameLengthIndex (`-ccfl_idx:0` to `4`), complex prediction, noise filling, TNS, harmonic SBR, `-esbr_hq`, inter-TES, MPEG Surround 2-1-2 (`-mps:1`), DRC (`-drc:1`), random access with pre-roll (`-rap:`) and the stream ID. It writes elementary streams, which a script wraps into MP4 with MP4Box (**unverified** how it frames them).
- **Fraunhofer's xHE-AAC encoder,** a black box: fdk-aac v3.0.0's `libfdk-xhe-aac` with the front end `fdk_tool.py` is to build ([lossy-decoders.md](lossy-decoders.md#usac-encoders-and-what-their-files-show)); no one who writes the decoder reads its source, and the source is not read at all (the lead's rule for this item: FDK stays out, its encoder used only as a black box). It is meant to cover the switched core at low rates, MPEG Surround 2-1-2, loudness modes 0 to 2 and the pre-roll layout of its sync samples (**unverified** which of these its front end exposes).
- **Apple's afconvert** refused every xHE-AAC encode on macOS 15.7 ([aac.md](../formats/aac.md#what-apples-encoder-writes)); a later macOS is tried once per release of the runners.

### Downloaded, never committed

- **ISO/IEC 23003-3:2019 conformance sequences** (ISO's maintenance portal, `iso-iec/23003/-3/ed-2/en`): one ZIP of 3.48 GB with 906 MP4 streams and 892 reference waveforms of 24 bits (FD 530 and 506, LPD 32, combined core 91, eSBR 39, MPS212 205, extensions 9 and 19), and the conformance tables (an XLSX of 916 sequences with each one's tools, rate and criterion). The portal serves byte ranges, so a script fetches single members of the ZIP by range and pins each by SHA-256 (`tests/conformance/usac-conformance.json`), with copies in the private repository as the fallback, as `aac-conformance.json` does (decision 10).
- **The subset:** every LPD, combined core, eSBR and extension stream (all are one stream per test case), one rate per FD test case (about 60), and one stream per column of the MPS212 sheet (about 40): about 330 streams and 1 GB of references (**estimate**).
- **The FATE files** of `usac-samples.json` (eight conformance streams, Fraunhofer's demonstration files, one exhale file) stay as they are.

### Hand-built, committed (`aac_usac_fixtures.py`)

- A USAC writer in the fixture model with an arithmetic encoder written from the decoder's tables (the inverse of the walk), as the SBR fixtures' writer was.
- **Edges:** a gap before a dependent unit and before an independent one; a stream that starts dependent; pre-roll units at the start, mid-stream with the same configuration, and with a changed configuration; a dependent unit that resets every context; the largest escapes; a reserved lpd_mode; an SBR frame that reads past the unit; extension payloads with default and escaped lengths and fragmentation; time-warped MDCT (refused); three or more channels (SCE, two CPEs and an LFE); MP4 sync samples and `prol` groups that disagree with the flag.
- **Coverage per tool:** each tool of the conformance sheets has at least one conformance stream in the subset and one committed file (encoder-written where an encoder writes it, hand-built otherwise), so goldens and CI hold it without the download.

## Checks

- **Against the ISO references:** the float bound of [lossy-decoders.md](lossy-decoders.md#the-pcm-cross-checks) (RMS at most 2^-15/√12, largest 2^-14), the references read at 24 bits. The conformance tables state looser criteria per sheet: RMS/LSB at 16 bits for FD, at 14 bits for eSBR, MPS212 and the extensions, segmental SNR of 50 dB for LPD and the combined core (with RMS/LSB at 7 bits), 40 dB and an RMS log LPC distance of 0.6 dB for the LPC streams. A stream that misses the float bound but meets its sheet's criterion is listed with the cause (decision 11).
- **Against libxaac's test decoder** (`xaacdec` at the pin, built with `-O2 -ffp-contract=off`, `-mp4:1` with the metadata the existing converter writes, `-err_conceal:0`, `-peak_limiter_off:1`, no DRC option, `-esbr:1`; 16-bit output): within the 16-bit bound, with each departure above as a listed difference.
- **Against FFmpeg 8.0.1** (CI's build, a black box; Ubuntu's 6.1.1 cannot read USAC): which tools it decodes is **unverified** (it is believed to lack LPD and MPEG Surround 2-1-2); the cross-check probes it per stream and compares where it decodes, as `crosscheck_aac_pcm.py` does for AAC.
- **Sample counts:** `official_decode.py aac` already runs FDK AAC's decoder, Core Audio and Media Foundation as black boxes on the xHE-AAC files for counts ([development.md](../development.md)); they stay counts only.
- **Determinism and work:** the PCM hashes in the decode goldens, `DecoderWorkTests` cases per core and tool (FD stereo, FD at 768, LPD mono, switched, eSBR at 4:1 with the transposer, MPEG Surround 2-1-2 with a residual) and a silent stream.
- **Structure:** every unit of every conformance stream in the subset and of every encoder's file is read to its end with no finding but the legitimate ones, before any decoding is compared.

## The pull requests

Each follows the definition of done of 0.3: decoder, entropy-pass figures, coding graphs, fixtures, goldens, cross-checks, an independent review.

1. **The walk:** every element and tool's syntax in the parser (`BlockReader.Usac*.cs`, sharing ics_info, scalefactors, TNS and the SBR syntax), the state across units, the pre-roll element with its configuration, the findings, every row of [Figures and coding graphs](#figures-and-coding-graphs) but DRC's, the conformance manifest with its structure job, the MP4 findings for sync samples and `prol` groups, the articles; `aac.usac-frames-not-analyzed` retired. The session still refuses USAC. Every USAC golden changes here and no decode golden.
2. **The FD decoder:** `UsacDecoder` with the FD core at 768 and 1,024, noise filling, TNS, mid/side and complex prediction, the gap and pre-roll rules, the radix-3 transforms; streams with LPD frames, eSBR or MPEG Surround are refused with the reason. The FD conformance streams and exhale's plain file.
3. **eSBR:** the ratios, the harmonic transposer, PVC and inter-TES on the HE-AAC decoder's SBR. The eSBR conformance streams and `exhale-sbr.m4a`.
4. **LPD:** ACELP, TCX, the LPC, the bass postfilter and the transitions with FAC. The LPD and combined core streams; libxaac's encoder in LPD and switched modes.
5. **MPEG Surround 2-1-2:** stereoConfigIndex 1 to 3 with residual and pseudo left/right. The MPS212 streams and `Sintel_24kbps_rap5s.mp4`.
6. **DRC and loudness as stated figures:** loudnessInfoSet and uniDrcConfig read in full, uniDrcGain per unit, the statistics and the "DRC Gain" series, and the same series queued for AC-3 and AAC's dynamic_range_info; the extension conformance streams decode as without DRC.

## Decisions for the lead

1. **The split into pull requests.**
   - (a) As above: the walk, FD, eSBR, LPD, MPEG Surround 2-1-2, DRC and loudness.
   - (b) The order of the brief's example: the walk, FD, LPD, eSBR, MPEG Surround 2-1-2, DRC.
   - (c) No separate walk: each decoder pull request brings its part of the walk.
   - **Recommendation: (a).** The walk first follows "two pull requests per format where the walk changes many goldens" ([lossy-decoders.md](lossy-decoders.md#the-entropy-pass-joins-the-parsers)); (c) cannot work, since elements have no lengths and nothing after the first element is found without every tool's syntax. eSBR before LPD because exhale, the one encoder whose files are committed, writes FD with and without eSBR and never LPD, libxaac's encoder defaults to FD, and LPD serves only the switched and LPD modes at low rates; MPEG Surround 2-1-2 needs eSBR's QMF domain, so eSBR comes first either way. Of the downloaded files, three output 2,048 samples per unit and so use eSBR (`exhale-sbr.m4a`, `xhe-aac-config.m4a`, `Sintel_24kbps_rap5s.mp4`, [development.md](../development.md)); which of them uses LPD frames is not known until the walk reads them.
2. **Dependent units after a gap.**
   - (a) Unreadable and lost until the next independent unit (or one that resets every context), with a finding.
   - (b) Walked with the context reset, as libxaac without concealment starts, and decoded with what comes out.
   - **Recommendation: (a):** the walk cannot read them correctly, and decoding wrong values breaks the lead's rule of 2026-11-01. It follows the rule for Layer III frames whose main data is lost (decision 7 of [lossy-decoders.md](lossy-decoders.md#decisions)) as far as it goes, but here the parser loses them, not the decoder, since the syntax itself is lost.
3. **Channels beyond two.**
   - (a) Decoded, element by element; checked by structure, against FFmpeg where it decodes them, and by a hand-built file whose elements equal mono and stereo streams that are checked.
   - (b) Refused, as libxaac does.
   - **Recommendation: (a),** as AAC decodes every channel a PCE gives. No conformance stream has more than two channels, so the check is weaker, and the doc says so.
4. **AudioPreRoll and the output after it.**
   - (a) Pre-roll units decoded and discarded at the start, after a gap and at a change of configuration, skipped elsewhere (libxaac); after a gap, the unit that carries them is still withheld by the after-gap table, since the pre-roll units are not the lost units.
   - (b) As (a), but nothing withheld after a unit whose pre-roll was decoded, since the encoder made the pre-roll for this purpose.
   - (c) As (a), and the withheld span after such a unit set from a measurement: the PCM of a decode that starts at the unit with its pre-roll against the undamaged decode, on Fraunhofer's and libxaac's random-access files.
   - **Recommendation: (c),** with (a) until the measurement is in. **No precedent:** no earlier format carries data meant to rebuild the decoder's state.
5. **The decoder and its per-byte allowance.**
   - (a) `UsacDecoder` with its own codec ID and allowance, declared from the cheapest legitimate stream each pull request's tools can decode (measured, as ELD's was), with silence covered by the floor.
   - (b) USAC inside `AacDecoder`, raising AAC's 32,768 to what USAC needs.
   - (c) As (a), capped at 32,768, so that the lowest-rate files with every tool stop with `decode.limit` after some minutes.
   - **Recommendation: (a).** Two decoders follow AC-3 and E-AC-3. The cost: at about 80,000 units a byte (**estimate**) a crafted file of 100 MB runs about 80 minutes before `decode.limit`, where decision 18 of [lossy-decoders.md](lossy-decoders.md#decisions) weighed 8 and 33 minutes for Opus; the lead may prefer (c) for that reason, at the price of real files.
6. **The harmonic transposer: QMF-based or DFT-based.**
   - (a) The QMF-based transposer, libxaac's default (`esbr_hq` 0).
   - (b) The DFT-based one.
   - (c) Both, with the one the reference waveforms of `eSbr_*_Htq_*` and the other harmonic streams meet chosen; if both meet them, (a).
   - **Recommendation: (c).** Which one 23003-3 makes normative is **unverified** here.
7. **Names of the new categories.**
   - (a) "Core Modes" (FD, LPD) and "LPD Modes" as USAC's own series, since their values are not Opus's "Modes" (SILK-only, hybrid, CELT-only).
   - (b) Opus's "Modes", with FD and LPD as entries, under "one concept, one name": both choose between a speech coder and a transform coder.
   - **Recommendation: (a),** with the articles saying how the two compare. **No precedent.**
8. **DRC and loudness.**
   - (a) Read and reported as stated figures; never applied (decision 9 of [lossy-decoders.md](lossy-decoders.md#decisions)), so the measurements measure the coded audio.
   - (b) Applied at a fixed target (libxaac's default effect and -24 LUFS, as some players do) to a second measurement record.
   - **Recommendation: (a).**
9. **Time-warped MDCT.**
   - (a) Read by the walk, not decoded, `decode.not-possible`; queued after 0.5 with the trigger "a file that uses it".
   - (b) Decoded from the standard alone, with hand-built files as the only check.
   - **Recommendation: (a):** no permissive source, no conformance stream, no known encoder.
10. **How much conformance material CI downloads.**
    - (a) The subset above (about 330 streams, about 1 GB, **estimate**), fetched by byte range and pinned.
    - (b) All 906 streams with their references (3.5 GB).
    - (c) Only the eight FATE streams.
    - **Recommendation: (a),** as decision 7 of [aac-main-ltp-er.md](aac-main-ltp-er.md#decisions-for-the-lead): every test case's tools, not every rate.
11. **Bounds where the reference allows less.**
    - (a) The float bound everywhere, with each miss listed with its cause and held to its sheet's criterion.
    - (b) Each sheet's own criterion as the bound.
    - **Recommendation: (a),** as the ER AAC streams' noise bands were listed.
12. **Without the standard's text.**
    - (a) "Follow the standard" applied where a conformance reference waveform shows the standard's decoder differs from libxaac, as am02_44 settled AAC Main's intensity bands; elsewhere libxaac.
    - (b) Buy or borrow 23003-3 and 23003-4, against the rule of 2026-11-07.
    - (c) Build ISO's reference software (public on the same portal) as a black-box decoder; its license is not read here and may carry ISO/IEC SC 29's disclaimer.
    - **Recommendation: (a),** with (c) as a question for the lead once its license is read.

## Open questions and what cannot be verified

- **Unverified:** the 23003-3 clauses beyond those the parser cites (5.2, 5.3.1, Tables 13 to 17, 22 and 72); whether 23003-3 clamps arithmetic escapes at 8,191; which harmonic transposer is normative; that eSBR keeps Figure 4.48's patches; how MPEG Surround's time-differential parsing depends on the previous frame; whether Matroska carries USAC in files in use; how libxaac's encoder frames its output; the lowest rates of Fraunhofer's encoder; what FFmpeg 8.0.1 decodes of USAC; whether a time-warped stream exists anywhere.
- **Estimates:** every work weight, the per-byte figure, the memory figures, the withheld spans of LPD, eSBR and MPEG Surround, the subset's size, the walk's cost.
- **FDK AAC's decoder** as a third opinion on PCM, as for the HE-AAC phase fixtures: the lead's rule for this item keeps FDK out but as a black-box encoder, so it is not proposed; it already gives sample counts.
- **LATM and LOAS:** broadcast xHE-AAC waits for the transport parser after 0.5.

## Sources read

- **The repository** at origin/main 9347f60: [CLAUDE.md](../../CLAUDE.md); [plan.md](../plan.md) (0.5); [lossy-decoders.md](lossy-decoders.md) (the order, "USAC: encoders and what their files show", decision 1 as revised, withheld output, cost, the as-built sections of AAC); [aac-main-ltp-er.md](aac-main-ltp-er.md); [aac.md](../formats/aac.md); [decoders.md](decoders.md) (work units); [damaged-units.md](damaged-units.md); [coding-graphs.md](coding-graphs.md) (the AAC, Opus and Speex survey, names across formats); `UsacLayout.cs`, `AudioSpecificConfig.cs`, `FirstElement.cs`, `AacCodecParser.cs`, `AacDecoder.cs`, `FrameDecoder.cs` (weights), `DefaultParsers.cs`, `Mp4Parser.SampleTable.cs`; `tests/conformance/usac-samples.json`, `libxaac_tool.py`, `exhale_tool.py`.
- **libxaac** at `2fbadd57` (fetched by `libxaac_tool.py` into the git-ignored `.cache/`): `README_dec.md`, `README_enc.md`; `ixheaacd_process.c` (`ixheaacd_usac_process`, `ixheaacd_read_ext_element`, `ixheaacd_sbr_ext_data_read`), `ixheaacd_decode_main.c` (`ixheaacd_audio_preroll_parsing` and the loop around it), `ixheaacd_arith_dec.c` (`ixheaacd_esc_iquant`, `ixheaacd_randomsign_fix`), `ixheaacd_spectrum_dec.c`, `ixheaacd_ext_ch_ele.c`, `ixheaacd_create.c` and `ixheaacd_init_config.c` (time-warped MDCT, pre-roll flag), `ixheaacd_cnst.h`, `ixheaacd_tns.c`; the function lists of the LPD, eSBR and MPEG Surround files; `test/decoder/ixheaacd_main.c` (options, defaults, pre-roll output); `ixheaacd_api.c` (defaults).
- **ISO's maintenance portal** (`standards.iso.org/iso-iec/23003/-3/ed-2/en`, 2026-11-30): the listing, the conformance tables (XLSX, SHA-256 `db4e685e…`, read in full: every sheet's test cases, criteria and counts), the conformance ZIP's member list read by byte range (no member downloaded), the reference software ZIP's member list (no file read); the 23003-4 listing (`ed-3/en`, one ZIP of 298 MB, not opened).
- **Run as a black box:** FFmpeg 6.1.1 (`-decoders`). **Not read:** FDK AAC's source (AOSP's `platform/external/aac` included), FFmpeg's, ISO's reference software, exhale's beyond what [aac.md](../formats/aac.md) records.
