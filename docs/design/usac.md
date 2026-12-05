# USAC (xHE-AAC): the design of plan 0.5 item 4

Status: approved by the project lead on 2026-11-30, with every decision of [Decisions](#decisions) as recorded there; the walk (pull request 1) is merged (#447) and the frequency domain decoder (pull request 2, [As built](#as-built-the-fd-decoder-pull-request-2)) in #453; eSBR 3a ([As built](#as-built-esbr-3a)) is built; the rest of eSBR, the LPD core, MPEG Surround 2-1-2 and DRC are not. It designs item 4 of [plan.md](../plan.md#05-aac-and-wma), step 14 of [lossy-decoders.md](lossy-decoders.md#order), on top of the AAC decoders ([As built: AAC LC](lossy-decoders.md#as-built-aac-lc), [HE-AAC](lossy-decoders.md#as-built-he-aac), [Main and LTP](lossy-decoders.md#as-built-aac-main-and-ltp), [ER](lossy-decoders.md#as-built-aac-er), [ELD](lossy-decoders.md#as-built-aac-eld)). The decoder contract, the determinism rules, withheld output, damaged units and the cross-check bounds of [lossy-decoders.md](lossy-decoders.md), [decoders.md](decoders.md) and [damaged-units.md](damaged-units.md) apply as they are; this text adds what USAC brings. Where it sets out options, the one recorded under [Decisions](#decisions) is the design; the others stay as the record of what was weighed. Claims no source read here confirms are marked **unverified**, figures worked out rather than measured **estimate**. A decision with no precedent in the earlier AAC and WMA decoders says so: **no precedent**.

## In short

- **USAC is a second codec under the AAC codec ID:** arithmetic-coded spectra in the frequency domain core (FD), a linear prediction domain core (LPD: ACELP and TCX) with transitions between the two, enhanced SBR (eSBR: the harmonic transposer, PVC, inter-TES, ratios 2:1, 8:3 and 4:1), MPEG Surround 2-1-2, complex prediction stereo, AudioPreRoll and MPEG-D DRC with loudness information.
- **Before the walk (#447) the parser read the UsacConfig and one bit of each access unit,** usacIndependencyFlag. Elements carry no lengths, so nothing past the first channel element can be found without walking every tool's syntax.
- **Six pull requests** ([decision 1](#decisions)): the whole walk first (every element, every tool's syntax, the graphs), then the FD decoder, eSBR, LPD, MPEG Surround 2-1-2, and DRC and loudness as stated figures.
- **Decoded:** every tool libxaac decodes, at any channel count the elements give. **Read, not decoded:** time-warped MDCT (libxaac refuses it, no conformance stream has it), the multichannel MPEG Surround and SAOC extension elements, and DRC gains and loudness normalization, which are stated figures, never applied (decision 9 of [lossy-decoders.md](lossy-decoders.md#decisions)).
- **Sources:** libxaac (Apache 2.0, the commit `libxaac_tool.py` pins) for the structure. There is no copy of ISO/IEC 23003-3 or 23003-4; ISO's free 2019 conformance reference waveforms stand for the standard's output, and where they show libxaac differs, the decoder follows them ([The lead's standing rule](#the-leads-standing-rule-for-this-item)).
- **References:** the ISO/IEC 23003-3:2019 conformance sequences (906 streams, 892 reference waveforms of 24 bits; the tables list 916 sequences with their decoder settings), public on ISO's maintenance portal; libxaac's test decoder and FFmpeg 8.0.1 (CI's) as black boxes. ISO's reference software is not used: its license does not clearly allow it ([below](#isos-reference-software-the-license)).

## The lead's standing rule for this item

Given on 2026-11-30 and stated in the terms the lead fixed the same day (decision 12, decided (the lead, 2026-11-30)):

- **There is no copy of ISO/IEC 23003-3 or 23003-4,** and none is bought. The reference waveforms of ISO's free ISO/IEC 23003-3:2019 conformance sequences stand for the standard's output.
- **Where those references show that libxaac differs, the decoder follows the references.** The difference is recorded as an explained difference in the cross-check, with the names of the streams that show it, as the AAC work recorded am02_44 for AAC Main's intensity bands and the `al_sbr_gh` streams for the SBR crossover rule.
- **Where the references do not settle a point** (no stream exercises it, or both readings meet the references), the decoder follows libxaac and says so.
- **Where the AAC work already decided a point from ISO/IEC 14496-3,** which is at hand, and USAC uses the same tool, that decision carries over until a USAC reference waveform contradicts it ([below](#where-libxaac-departs-from-the-standard)).
- **Recommendations that follow the patterns of the earlier AAC and WMA decoders were accepted;** the four marked **no precedent** were decided one by one ([Decisions](#decisions)).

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

## What the parser read before the walk, and what the walk must add

**Read before the walk** (as of this design; what the walk of #447 reads is in [aac.md](../formats/aac.md#what-is-read)):

- UsacConfig: the rate, coreSbrFrameLengthIndex, the channel configuration or UsacChannelConfig, each element's core settings (tw_mdct, noiseFilling), its SBR defaults (harmonicSBR, bs_interTes, bs_pvc, the default header) and stereoConfigIndex with Mps212Config, each extension element's type, configuration length, default length and fragmentation, and the configuration extensions' types and lengths (`AudioSpecificConfig.UsacConfig`, `UsacLayout`).
- Not read inside the configuration: uniDrcConfig and the other extension elements' configurations (skipped by length), loudnessInfoSet (skipped by length, peeked at for exhale's layout).
- Each access unit: its offset, length and usacIndependencyFlag ("Independent Access Units"); `aac.usac-frames-not-analyzed` says the rest is not read (`AacCodecParser.cs`).
- The decoder starts a session for every stream and refuses USAC (`decode.not-possible`).

**What the walk must add, in syntax order:**

- **Each channel element:** UsacCoreCoderData (core_mode per channel, the pair's common window, mid/side masks, complex prediction data, common TNS), fd_channel_stream (global gain, noise filling, ics_info, scalefactors, TNS, the arithmetic-coded spectrum with arith_reset_flag, fac_data) or lpd_channel_stream (as above), then the element's SBR data and, for a pair with stereoConfigIndex above 0, its MPEG Surround 2-1-2 frame.
- **Each extension element:** presence, length, fragmentation; a pre-roll element's configuration (read as a UsacConfig with the same code), its access units, each walked as an access unit of its own; a DRC element's uniDrcGain; the others by length.
- **State the walk carries across access units,** since the syntax depends on it: the arithmetic coder's context per channel (the previous frame's tuples, mapped where the frame length changes), the last core mode and window per channel, the SBR header in use, and MPEG Surround's previous parameter set count where time-differential coding refers to it (**unverified** beyond what `ixheaacd_mps_parse.c` reads; the first pull request settles it). A gap breaks this state ([Damaged units and dependencies](#damaged-units-and-dependencies)).
- **Findings** for what the syntax forbids: a channel element or SBR data that reads past the access unit, an extension payload longer than the bytes left, a reserved lpd_mode, an arithmetic escape beyond the largest value the decoder takes, an access unit with bits left over, a dependent first access unit, a pre-roll configuration that differs from the stream's, and MP4 sync samples that disagree with usacIndependencyFlag (built in pull request 1 with `MappedBytes.IsSyncSample`), and MP4 `prol` groups that hold dependent units (built in pull request 1 with `MappedBytes.RollDistance`, which the lead approved beside `IsSyncSample`: MP4's sample table gives it for a track with a `prol` group, null for a track without one and for fragments, and the walk reports a dependent unit whose sample is in the group, `aac.usac-preroll-group-differs`; ISO/IEC 23003-3's conformance streams put only independent units in the group (roll distance 1) and leave out those that carry their own audio pre-roll element, which is not reported) (the finding [lossy-decoders.md](lossy-decoders.md#usac-encoders-and-what-their-files-show) asks for).
- **Cost of the walk:** the arithmetic coder decodes every tuple, so the structure pass of a USAC stream costs about what the AAC walk that decodes its Huffman values costs (**estimate**), measured in the first pull request against decision 10's 1.5 times: **measured 2026-12-01, about 1.9 times its plain twin's whole run (2.9 times with the 0.48 s of start and first-call compilation taken off), over the bound, as the ER walk (about 2 times) and the DTS core (1.9 times) were, and accepted (the lead, 2026-12-01)** ([development.md](../development.md#analysis-speed-of-the-lossy-formats)).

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

### Not checked

- **The roll distance against the pre-roll units.** In seven of ISO/IEC 23003-3's conformance streams that hold a `prol` group and AudioPreRoll elements (`Ext_1_c1_I-foo-0`, `-24`, `Ext_1_c3_I-foo-0`, `Ext_2_c1_I-foo-0LnDrc1`, `-0Ln`, `Ext_2_c1_Ln` and `Cct_1_c0_CAc`, which has no pre-roll), the group's roll distance equals the number of pre-roll access units the streams' audio pre-roll elements carry (1; 2 in `Ext_1_c3_I-foo-0`), the units in the group carry no pre-roll payload of their own, and no dependent unit is in it. The walk checks only the last; a check of the distance needs a citable clause of ISO/IEC 14496-12 or 23003-3, which no copy at hand gives (the lead's decision, 2026-12-01).

## Where libxaac departs from the standard

By [the standing rule](#the-leads-standing-rule-for-this-item), a departure is what the conformance references show, named by stream. None has been measured yet: the decoder does not exist and the references are not downloaded. What follows is what libxaac's code shows against what the AAC work established from ISO/IEC 14496-3 for the same tool; each point is confirmed or dropped by the references in the pull request that builds the tool, and the streams that settle it are named here then.

- **Inverse quantization:** libxaac takes |q|^(4/3) above 1,024 by linear interpolation in a table of 13 fractional bits and clamps |q| to 8,191 (`ixheaacd_esc_iquant`, `ixheaacd_arith_dec.c`). The AAC LC decoder computes the power exactly, since 14496-3 defines it so and libxaac's table was off by up to about 12 LSB at loud peaks ([As built: AAC LC](lossy-decoders.md#as-built-aac-lc)); the USAC decoder does the same. Whether 23003-3 limits |q| to 8,191 for arithmetic-coded spectra is **unverified**; the first pull request finds the largest value in the conformance streams and the encoders' files, and the decoder clamps only if a reference waveform shows a clamp.
- **TNS** in 16-bit coefficients (`ixheaacd_tns.c`, `WORD16` filter coefficients). The AAC LC decoder filters with the coefficients in single precision, since libxaac's 16-bit path amplified the rounding by up to 9,739 LSB; the USAC decoder does the same, and the cross-check lists the difference where it shows.
- **The FD core and MPEG Surround in fixed point** (`ixheaacd_imdct.c`, `ixheaacd_mps_*`): the decoder computes in single precision, the rule of [As built: AAC LC](lossy-decoders.md#as-built-aac-lc). LPD and eSBR are single precision in libxaac too (`FLOAT32` throughout `ixheaacd_acelp_decode.c`, `ixheaacd_lpc.c`, `ixheaacd_hbe_trans.c`, `ixheaacd_esbr_envcal.c`), so there the decoder follows libxaac's arithmetic closely.
- **SBR patches:** libxaac's `ixheaacd_generate_hf` differs from Figure 4.48 of ISO/IEC 14496-3 in some 2,371 header combinations; the HE-AAC decoder follows the figure ([As built: HE-AAC](lossy-decoders.md#as-built-he-aac)). eSBR's patching without the harmonic transposer is SBR's; that 23003-3 keeps Figure 4.48 for it is **unverified**, and the decoder keeps the figure until a reference waveform says otherwise.
- **The SBR crossover rule** of 14496-3 4.6.18.5 is one libxaac keeps (`ixheaacd_rescale_x_overlap`); the shared SBR code applies it to eSBR as well.
- **To be checked against the reference waveforms, not known to depart:** the AudioPreRoll handling (decoded at the start and at a change of configuration, skipped otherwise), the choice between the QMF-based and the DFT-based harmonic transposer (decision 6), the seed and generator of noise filling (checked in pull request 2: the 80 FD streams equal their references, the noise-filled ones included), the clamp of the arithmetic escapes (no stream has a value above 8,183).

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

**A decoder of its own:** `UsacDecoder`, in `Encspect.Formats.Aac.Decoding`, beside `AacDecoder`, with its own codec ID for its sessions (as AC-3 and E-AC-3, TrueHD and MLP have two), so that its per-byte allowance is its own and AAC's 32,768 stays ([decision 5](#decisions)). It shares the FD tools, the transforms and SBR with the AAC decoder.

**Work units,** all **estimates** each pull request measures in `DecoderWorkTests` (at most twice the FLAC reference's time per unit):

| Stage | Units | When |
| --- | --- | --- |
| output | 22 per output sample of each channel | always |
| FD core | AAC LC's weights: 2 per dequantized line, 22 (long) or 16 (short) per sample for the transform at 1,024 (20 and 14 at 768), 2 for the window and overlap, the TNS order per filtered line, 3 per noise-filled line | FD frames |
| Complex prediction | 16 per line of the pair (the MDST estimate's filter and the upmix) | pairs with complex prediction |
| LPD | ACELP 60 per core sample (synthesis of order 16, interpolation, codebook), TCX the transform's weight plus 16 per line for noise shaping, FAC 40 per sample of its span, bass postfilter 30 per core sample | LPD frames |
| eSBR | 400 per output sample, as SBR (the 16- and 24-band analysis banks included) | streams with SBR |
| Harmonic transposer | 600 per output sample | every frame of an element whose configuration has harmonicSBR (the transposer's filter banks carry state, so it runs whatever the frame's patching mode) |
| PVC, inter-TES | 20 per output sample each | where used |
| MPEG Surround 2-1-2 | 500 per output sample of each output channel | stereoConfigIndex above 0 |
| Walk | none (the structure pass's cost) | |

- **Per-byte allowance** ([decision 5](#decisions)): xHE-AAC's lowest rates cost far more per byte than AAC's. A stereo stream at 12 kbit/s with 4:1 eSBR, the harmonic transposer and MPEG Surround 2-1-2 at 44.1 kHz charges about 1,350 units per output sample of each channel, about 1.2 × 10^8 a second against 1,500 bytes: about 80,000 units a byte (**estimate**; the lowest rates Fraunhofer's encoder accepts are **unverified**). Silence is covered by the floor, as for Vorbis and Opus.
- **Memory per stream:** per channel the FD overlap, the arithmetic context (512 tuples), LPD's buffers (a few KB), eSBR's QMF and transposer buffers (about 100 KB, **estimate**) and MPEG Surround's banks and decorrelators (about 100 KB, **estimate**): under 1 MB for stereo, inside the 4 MB [lossy-decoders.md](lossy-decoders.md#memory-per-stream) sets for AAC. `MemoryTests` gets a long USAC stream of each core.

## Figures and coding graphs

These rows join the AAC table of [the survey](coding-graphs.md#aac-adts-adif-mp4-matroska) in the pull request that reads their fields ([CLAUDE.md](../../CLAUDE.md)): the walk's pull request builds them all, since the walk reads every field. The FD decoder (pull request 2) adds none: it reads the walk's record. They replace the survey's row "Coded bandwidth, block switching and stereo coding of xHE-AAC (USAC)".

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
- **The subset** (decision 10), sized from the ZIP's member list (streams and references, in MB):

  | Tool | Rule | Streams | Streams, MB | References, MB |
  | --- | --- | --- | --- | --- |
  | FD core (`Fd_`) | one stream per test case, 48 kHz where the case has it | 84 | 22.4 | 1,005.9 |
  | LPD core (`Lpd_`) | all | 32 | 7.7 | 122.9 |
  | Combined core (`Cct_`) | all | 91 | 14.2 | 207.8 |
  | eSBR (`eSbr_`) | all | 39 | 3.5 | 99.0 |
  | MPEG Surround 2-1-2 (`Mps_`) | one stream per test condition | 23 | 2.1 | 111.3 |
  | Extensions (`Ext_`) | all streams; of the 19 references only the 3 without loudness normalization or DRC compare, since the decoder applies neither | 9 | 0.5 | 6.5 |
  | **Total** | | **278** | **50.4** | **1,553.4** |

- **Disk:** the references do not fit at once on a runner or in this environment (a few GB free in the development container, and the FD references alone are 1 GB). The job fetches and compares one stream at a time, and reads each reference straight from its ZIP member by byte range without keeping it, so a run needs the streams (50 MB) and one reference at most. The earlier "about 330 streams" was an estimate before the listing was read.
- **Terms of use:** the portal's licence for its electronic inserts permits their use "in their original format without any modifications for the purposes specified in their respective ISO standard(s)", under clauses 1, 7, 8 and 9 of the ISO Customer Licence Agreement (the portal page, read 2026-11-30). A conformance check of a decoder is that purpose; the files are never committed and never changed, and the private repository's fallback copies stay private.
- **The FATE files** of `usac-samples.json` (eight conformance streams, Fraunhofer's demonstration files, one exhale file) stay as they are.

### Hand-built, committed (`aac_usac_fixtures.py`)

- A USAC writer in the fixture model with an arithmetic encoder written from the decoder's tables (the inverse of the walk), as the SBR fixtures' writer was.
- **Edges:** a gap before a dependent unit and before an independent one; a stream that starts dependent; pre-roll units at the start, mid-stream with the same configuration, and with a changed configuration; a dependent unit that resets every context; the largest escapes; a reserved lpd_mode; an SBR frame that reads past the unit; extension payloads with default and escaped lengths and fragmentation; time-warped MDCT (refused); three or more channels (SCE, two CPEs and an LFE); MP4 sync samples that disagree with the flag and `prol` roll distances that disagree with the pre-roll units.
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
2. **The FD decoder (built, [As built](#as-built-the-fd-decoder-pull-request-2)):** `UsacDecoder` with the FD core at 768 and 1,024, noise filling, TNS, mid/side and complex prediction, the gap and pre-roll rules, the radix-3 transforms; streams with LPD frames, eSBR or MPEG Surround are refused with the reason. The FD conformance streams and exhale's plain file.
3. **eSBR**, in five parts (the lead, 2026-12-05). The conformance streams name the ratio (`_c2_` 8:3, `_c3_` 2:1, `_c4_` 4:1) and the tool they test.
   - **3a, built** ([As built](#as-built-esbr-3a)): the ratio 2:1 with copy-up patching, inter-TES and bs_sbr_preprocessing on the HE-AAC decoder's SBR. Unlocks `eSbr_1_c3_Ast`, `_Hgt`, `_Ift`, `_Tes_0x03` and `_Tes_0x15`, `exhale-sbr.m4a` and the encoder files without harmonic frames.
   - **3b, built** ([As built](#as-built-esbr-3b)): the QMF-based harmonic transposer (sbrPatchingMode 0, decision 6 (a)), with the 32-slot delay of harmonicSBR. Unlocked the 2:1 streams whose only missing tool is the transposer: as the walk reads them, `eSbr_1_c3_Cm`, `_Eaa`, `_Qma`, `_Xp`, and the transposer's share of `_Ttt` and `_TttXo`; also `xaac-esbr-2-1.m4a`, and `eSbr_1_c3_Htq_0x03`, which equals its reference with this transposer.
   - **3c, PVC** (bs_pvc_mode: the envelope predicted from the low band). Unlocks `eSbr_1_c3_Pvc_0x03` and `_0x15`, and `eSbr_1_c3_Est_0x03` and `_0x15`, which the walk reads with PVC.
   - **3d, the ratios 8:3 and 4:1** (the 16- and 24-band analysis banks), and eSBR with a low frequency element. Unlocks no conformance stream alone: the `eSbr_1_c2_*` streams also need 3b or 3e (the transposer they use), the `eSbr_1_c4_Est` and `_Pvc` streams need 3c, and the `eSbr_1_c4_Htq`, `_Ttt`, `_TttXo` and `_Xp` streams need 3b or 3e; the same holds for `xaac-esbr-8-3.m4a` and `xaac-esbr-4-1.m4a`, which start with a harmonic frame.
   - **3e, the DFT-based harmonic transposer** (decision 6 (b), `esbr_hq`). Unlocks the `Htq` streams that the QMF-based transposer does not decode: `eSbr_1_c3_Htq_0x03` equals its reference with it (3b), and the c2 and c4 ones need 3d as well.
   - `eSbr_1_c3_Xo_0x05` has an LPD core: it belongs to the LPD item (4), not to an eSBR part.
   - MPEG Surround 2-1-2 (`eSbr_2_*`) is its own pull request after the eSBR parts. Until a part is built, its frames are withheld (`decode.esbr-not-decoded`: 3c) or the stream is refused (`decode.not-possible`: 3d), and the docs of that finding name the part.
4. **LPD:** ACELP, TCX, the LPC, the bass postfilter and the transitions with FAC. The LPD and combined core streams; libxaac's encoder in LPD and switched modes.
5. **MPEG Surround 2-1-2:** stereoConfigIndex 1 to 3 with residual and pseudo left/right. The MPS212 streams and `Sintel_24kbps_rap5s.mp4`.
6. **DRC and loudness as stated figures:** loudnessInfoSet and uniDrcConfig read in full, uniDrcGain per unit, the statistics and the "DRC Gain" series, and the same series queued for AC-3 and AAC's dynamic_range_info; the extension conformance streams decode as without DRC.

## Decisions

All twelve were decided by the lead on 2026-11-30; each says what was decided. The options weighed stay as the record.

1. **The split into pull requests.**
   - (a) As above: the walk, FD, eSBR, LPD, MPEG Surround 2-1-2, DRC and loudness.
   - (b) The order of the brief's example: the walk, FD, LPD, eSBR, MPEG Surround 2-1-2, DRC.
   - (c) No separate walk: each decoder pull request brings its part of the walk.
   - **decided (the lead, 2026-11-30): (a).** The walk first follows "two pull requests per format where the walk changes many goldens" ([lossy-decoders.md](lossy-decoders.md#the-entropy-pass-joins-the-parsers)); (c) cannot work, since elements have no lengths and nothing after the first element is found without every tool's syntax. eSBR before LPD because exhale, the one encoder whose files are committed, writes FD with and without eSBR and never LPD, libxaac's encoder defaults to FD, and LPD serves only the switched and LPD modes at low rates; MPEG Surround 2-1-2 needs eSBR's QMF domain, so eSBR comes first either way. Of the downloaded files, three output 2,048 samples per unit and so use eSBR (`exhale-sbr.m4a`, `xhe-aac-config.m4a`, `Sintel_24kbps_rap5s.mp4`, [development.md](../development.md)); which of them uses LPD frames is not known until the walk reads them.
2. **Dependent units after a gap.**
   - (a) Unreadable and lost until the next independent unit (or one that resets every context), with a finding.
   - (b) Walked with the context reset, as libxaac without concealment starts, and decoded with what comes out.
   - **decided (the lead, 2026-11-30): (a), also at a file's start (no precedent).** The walk cannot read them correctly, and decoding wrong values breaks the lead's rule of 2026-11-01. It follows the rule for Layer III frames whose main data is lost (decision 7 of [lossy-decoders.md](lossy-decoders.md#decisions)) as far as it goes, but here the parser loses them, not the decoder, since the syntax itself is lost.
3. **Channels beyond two.**
   - (a) Decoded, element by element; checked by structure, against FFmpeg where it decodes them, and by a hand-built file whose elements equal mono and stereo streams that are checked.
   - (b) Refused, as libxaac does.
   - **decided (the lead, 2026-11-30): (a),** as AAC decodes every channel a PCE gives. No conformance stream has more than two channels, so the check is weaker, and the doc says so.
4. **AudioPreRoll and the output after it.**
   - (a) Pre-roll units decoded and discarded at the start, after a gap and at a change of configuration, skipped elsewhere (libxaac); after a gap, the unit that carries them is still withheld by the after-gap table, since the pre-roll units are not the lost units.
   - (b) As (a), but nothing withheld after a unit whose pre-roll was decoded, since the encoder made the pre-roll for this purpose.
   - (c) As (a), and the withheld span after such a unit set from a measurement: the PCM of a decode that starts at the unit with its pre-roll against the undamaged decode, on Fraunhofer's and libxaac's random-access files.
   - **decided (the lead, 2026-11-30): (c),** with (a) until the measurement is in: pre-roll units decoded and their output dropped at the start, after a gap and at a change of configuration. **No precedent:** no earlier format carries data meant to rebuild the decoder's state.
5. **The decoder and its per-byte allowance.**
   - (a) `UsacDecoder` with its own codec ID and allowance, declared from the cheapest legitimate stream each pull request's tools can decode (measured, as ELD's was), with silence covered by the floor.
   - (b) USAC inside `AacDecoder`, raising AAC's 32,768 to what USAC needs.
   - (c) As (a), capped at 32,768, so that the lowest-rate files with every tool stop with `decode.limit` after some minutes.
   - **Recommended: (a).** Two decoders follow AC-3 and E-AC-3. The cost: at about 80,000 units a byte (**estimate**) a crafted file of 100 MB runs about 80 minutes before `decode.limit`, where decision 18 of [lossy-decoders.md](lossy-decoders.md#decisions) weighed 8 and 33 minutes for Opus.
   - **decided (the lead, 2026-11-30): measure, then decide.** `UsacDecoder` with its own codec ID is built as (a). **Measured in pull request 2** ([As built](#as-built-the-fd-decoder-pull-request-2)): the most a real file charges for a byte is 1,258 units, silence in the smallest units about 16,000 (**estimate**); the decoder declares 32,768 as AAC does, and a crafted file of 100 MB runs about 33 minutes before `decode.limit`; decided (the lead, 2026-12-01): it stands. Once the FD decoder exists (pull request 2), the allowance is set from the lowest-bitrate real files (exhale's, libxaac's and Fraunhofer's encoders at their lowest rates) with a margin, and the figure and the worst-case time of a crafted 100 MB file go back to the lead before pull request 2 merges; each later pull request that adds a tool measures again and brings a raise back the same way.
6. **The harmonic transposer: QMF-based or DFT-based.**
   - (a) The QMF-based transposer, libxaac's default (`esbr_hq` 0).
   - (b) The DFT-based one.
   - (c) Both, with the one the reference waveforms of `eSbr_*_Htq_*` and the other harmonic streams meet chosen; if both meet them, (a).
   - **decided (the lead, 2026-11-30): (c).** Both are tried against the references; which one 23003-3 makes normative is **unverified** here.
7. **Names of the new categories.**
   - (a) "Core Modes" (FD, LPD) and "LPD Modes" as USAC's own series, since their values are not Opus's "Modes" (SILK-only, hybrid, CELT-only).
   - (b) Opus's "Modes", with FD and LPD as entries, under "one concept, one name": both choose between a speech coder and a transform coder.
   - **decided (the lead, 2026-11-30): (a),** with the articles saying how the two compare. **No precedent.**
8. **DRC and loudness.**
   - (a) Read and reported as stated figures; never applied (decision 9 of [lossy-decoders.md](lossy-decoders.md#decisions)), so the measurements measure the coded audio.
   - (b) Applied at a fixed target (libxaac's default effect and -24 LUFS, as some players do) to a second measurement record.
   - **decided (the lead, 2026-11-30): (a).** The "DRC Gain" series is built for USAC in pull request 6 and queued for AC-3's dynamic range gain and AAC's dynamic_range_info in the same milestone (0.5, item 4), as the survey rule asks ([coding-graphs.md](coding-graphs.md#the-survey)). **No precedent** for the series.
9. **Time-warped MDCT.**
   - (a) Read by the walk, not decoded, `decode.not-possible`; queued after 0.5 with the trigger "a file that uses it".
   - (b) Decoded from the standard alone, with hand-built files as the only check.
   - **decided (the lead, 2026-11-30): (a):** no permissive source, no conformance stream, no known encoder.
10. **How much conformance material CI downloads.**
    - (a) The subset above (278 streams, 50 MB of streams and 1.55 GB of references, sized from the ZIP's listing), fetched by byte range and pinned.
    - (b) All 906 streams with their references (3.5 GB).
    - (c) Only the eight FATE streams.
    - **decided (the lead, 2026-11-30): (a),** as decision 7 of [aac-main-ltp-er.md](aac-main-ltp-er.md#decisions-for-the-lead): every test case's tools, not every rate.
11. **Bounds where the reference allows less.**
    - (a) The float bound everywhere, with each miss listed with its cause and held to its sheet's criterion.
    - (b) Each sheet's own criterion as the bound.
    - **decided (the lead, 2026-11-30): (a),** as the ER AAC streams' noise bands were listed.
12. **Without the standard's text.**
    - (a) "Follow the standard" applied where a conformance reference waveform shows the standard's decoder differs from libxaac, as am02_44 settled AAC Main's intensity bands; elsewhere libxaac.
    - (b) Buy or borrow 23003-3 and 23003-4, against the rule of 2026-11-07.
    - (c) Build ISO's reference software (public on the same portal) as a black-box decoder; its license is not read here and may carry ISO/IEC SC 29's disclaimer.
    - **decided (the lead, 2026-11-30): (a),** stated as [the standing rule](#the-leads-standing-rule-for-this-item). (c) only if the reference software's license allows it: read on 2026-11-30, it does not clearly allow it, so it is not used ([below](#isos-reference-software-the-license)).

## ISO's reference software: the license

Read on 2026-11-30 for the lead's question whether it may serve as a black-box reference decoder. Only license text was read: the portal's terms, the two readme files, and the leading comment of each source file, extracted by a script that printed nothing past the first line of code. No code was read and nothing was built.

- **The archive:** `ISO_IEC_23003-3_2019(E)_Reference_Software.zip` (3.9 MB, SHA-256 `e775283a…`), `MPEG-D_USAC_refSoft_src_v02_03_00_20190711`, 869 C sources among 1,007 members. It holds no license file; `readme.txt` (build and conformance instructions) names none. The DRC part is not in it: `mpegD_drc/readme.txt` asks for the DRC reference software of the defect report w17028 to be copied in from elsewhere.
- **The portal's licence for electronic inserts:** use "in their original format without any modifications for the purposes specified in their respective ISO standard(s)", under clauses 1 (ISO's copyright), 7, 8 and 9 of the ISO Customer Licence Agreement.
- **The file headers,** grouped by their license words:
  - 822 files carry an ISO/IEC software module notice, 657 of them in the words of the MPEG-2 AAC/MPEG-4 Audio notice (the others vary the wording and keep "Copyright is not released" for non-conforming products): "ISO/IEC gives users ... free license to this software module or modifications thereof for use in hardware or software products claiming conformance"; "Copyright is not released for non MPEG-2 AAC/MPEG-4 Audio conforming products"; the original developer may "inhibit third party from using the code for non ... conforming products"; use "may infringe existing patents"; the notice must be kept in copies. This is the disclaimer of the PacketVideo decoder and the 14496-5 software that [lossy-decoders.md](lossy-decoders.md#aacs-free-sources-read-for-this-revision) weighed.
  - 11 files of the LPD decoder (`src_usac`, for example `dec_ace_fac.c`) carry VoiceAge's notice of 2009: "strictly confidential", "All Rights Reserved", "No part of this material may be reproduced ... without the prior written permission of the copyright holder". 132 files name VoiceAge in their headers.
  - 32 files have no header; the bundled tools (AFsp, IsoLib, ssnrcd) have their own.
- **Verdict: not clearly allowed, so not used.** The portal's licence covers unmodified use for the standard's purpose, which a conformance check is; but the module notice grants its free license only for products claiming conformance, which Encspect does not claim, and the VoiceAge files grant nothing and forbid reproduction without written permission, which building them is. That is the situation of 3GPP TS 26.410's code, which the project left out as a black-box tool for the same reason ([lossy-decoders.md](lossy-decoders.md#aacs-free-sources-read-for-this-revision)). The conformance reference waveforms, which this software produced, already give its output for every test case.
- **What would change it:** written permission from VoiceAge for the 11 files and a reading of the module notice that covers a test tool, which is the lead's call; nothing in the design waits for it.

## As built: the FD decoder (pull request 2)

What the second pull request did; the per-byte allowance and the worst-case time are the figures decision 5 asked to see before it merges.

- **Decoded:** the frequency domain core of every stream whose elements are single channel, channel pair and LFE elements with a core frame of 768 or 1,024 lines, at any channel count: arithmetic-coded spectra, noise filling, mid/side and complex prediction stereo (real and complex coefficients, the previous frame's downmix, prediction from either channel), TNS (on the coded channels or on left and right, common to a pair or per channel), the window sequences of FD (long, start, eight short, stop and libxaac's stop-start window for a start window after a short one), both window shapes, usacIndependencyFlag and arith_reset_flag, and audio pre-roll units.
- **Refused** (`decode.not-possible`, the session starts and says why): eSBR, MPEG Surround 2-1-2, time-warped MDCT, a configuration the walk cannot read, and a stream whose first unit holds a channel stream of the LPD core. A later unit that holds one is valid and not decoded: its samples are withheld ("mode transition") with one Info finding per stream, `decode.lpd-not-decoded`, with a count, and the unit after it decodes as after a gap, so a stream that switches to LPD keeps its FD units around the gap (the lead, 2026-12-01; the review of 2026-12-02 moved the reason from "after a gap" to "mode transition" and added the finding); the pull request of the LPD core removes this. `usac-lpd-unit.m4a` holds one such unit.
- **The walk's side** (`BlockReader.Usac*.cs`, `BlockRecord`): a slot of the record for every channel stream of every unit, in the order of the elements (`UsacUnit` 0 for the unit, 1 and up for the units of an audio pre-roll element, read first), with the window, scalefactors (absolute, as the decoder adds them), noise level and offset, TNS filters as coded, the arithmetic-coded values with their signs (a sign bit of 1 is positive, as libxaac reads it), the pair's mid/side flags or complex prediction's used flags and coefficients (decoded from their differences in the walk, which keeps the previous unit's, as libxaac does, and clears them after a unit that predicts nothing and after a pair without a common window) and the stereo tools' flags. The record serves the decoder only; no node changed (`DecodingChangesNoNode`).
- **The decoder** (`Decoding/UsacDecoder.cs`, `UsacFrameDecoder.cs`; codec ID `usac`, so its allowance is its own): per element the order of libxaac's `ixheaacd_core_coder_data`: inverse quantization with the generator of noise filling (seeds 0x3039 and, for the second channel of a pair, 0x10932; the multiplier 69069 and increment 5, the sign from bit 16), TNS before the stereo tools unless the stream applies it on left and right, mid/side or complex prediction, then the filter bank of each channel. The inverse MDCT is `InverseMdct` at 1,536 and 192 samples as well (its path for sizes of an odd factor times a power of two, which the 960 frames use); the window rises for 768 are the sine and Kaiser-Bessel derived windows of N = 1,536 and 192 with alpha 4 and 6 (`Tables.LongRise768`, `ShortRise96`). Complex prediction's MDST estimate is libxaac's seven-tap filter of the downmix (`ixheaacd_estimate_dmx_im`, the coefficients per window shape and sequence, symmetric extension at the window's ends, a factor of -1 on even lines for the previous frame's part).
- **Gaps and pre-roll** (decision 4 (a) until the measurement of (c) exists): after a gap the state starts over (overlaps zero, previous shapes sine, previous downmix zero, the noise generator's seeds) and the first unit is withheld ("after a gap", one unit: exact for the overlap); the noise generator's state after a gap is the start's, where libxaac's would have advanced through the lost units, so noise-filled lines after a gap differ in their realization (not in their energy) from an undamaged decode. Pre-roll units are decoded where the decoder starts (the stream's start, after a gap and where the configuration changes) and their output is dropped; elsewhere they are read and skipped, as libxaac skips them. A unit that fails its checksum is decoded and written, and it and the units after it until the next independent unit, which still adds the failed unit's overlap, are withheld from the measurements.
- **Agreement:** the 80 frequency domain conformance streams of the subset that have a reference waveform (all of `Fd_` but eight that have none: the `Nmf` and numbered streams) equal their references within the float bound of the design, the worst RMS of the difference 3.1 x 10^-7 of full scale (the bound 8.8 x 10^-6) and the largest 1.1 x 10^-5 (`Fd_2_c0_WinSfbCp`; the bound 6.1 x 10^-5; the largest per-channel difference from the 24-bit reference as a fraction of full scale, one run over all 80 streams on 2026-12-02), which is 24-bit quantization and the float rounding; so do `Ext_1_c1_I-foo-0` and `-24` (audio pre-roll with one unit). The encoder-written files (`xaac-fd-1024`, `-768`, `-mono`, `exhale.m4a`) equal libxaac's test decoder within an RMS of 0.58 to 0.63 LSB of 16 bits (the 16-bit rounding is 0.29) and 1.3 LSB at the most, 7 LSB for exhale's file. `crosscheck_usac_pcm.py` runs both, one stream at a time (every 6th stream in CI).
- **Where it departs from libxaac** (the standing rule): none is shown by a reference. The decoder computes |q|^(4/3) exactly and clamps nothing (libxaac interpolates a table and clamps |q| at 8,191: no stream has a value above 8,183, which the walk already refuses beyond), and keeps a band's amplitude where libxaac sets it to zero for a scalefactor below 100 (its fixed point cannot hold it; the 80 streams show no difference). TNS follows libxaac's tables for the coefficients (the table of the coefficient resolution, indexed by the coded value of resolution minus compression bits), which the 80 streams confirm.
- **What the first run of the references found:** `Fd_2_c0_TnsCp` and four more streams (TNS with complex prediction) missed the bound by up to 0.4 of full scale because the walk kept the previous unit's complex prediction coefficients across a pair without a common window, where libxaac clears them (`ixheaacd_core_coder_data`: the else branch of common_window), so a later unit whose coefficients are coded as differences in time started from the wrong values. Before that, the walk had skipped the sign bits of the arithmetic-coded values it now stores.
- **Cost** (`DecoderWorkTests`: `usac-fd-stereo`, `-768`, `-mono`, `-exhale`, `-silent`; each at most twice the FLAC reference's time per unit): the weights of the design hold: 22 a sample of each channel for the output, 22 (long) or 16 (short) a sample for the transform whatever the core's size, 2 for the overlap, 2 a coded line for inverse quantization, 1 a coded line for the stereo tools, 3 a sample for noise filling, 16 a sample for complex prediction (the filter and the upmix), and the TNS order for each filtered line. The measured ratios, 0.7 to 1.0, and 1.5 for the core of 768 lines whose transform has an odd factor.
- **Per-byte allowance (decision 5), after the odd-factor weight of 2026-12-02** (3 units a term and sample for the transforms of 960, 480 and 768 lines, [lossy-decoders.md](lossy-decoders.md)): the committed fixtures with such a core charge at most 7,823 units a byte (`sbr-960-stereo.m4a`, AAC) and 1,024 (ELD at 480 lines), the 768-line xHE-AAC fixture 635 where it charged 539 (+18%), and the 1,024-line ones are unchanged (xaac-fd-1024 594, exhale 1,242, hand-built silence 3,075): at most 24% of 32,768 for the USAC decoder and of AAC's own allowance. Measured on the real files at hand before the change, the most any charges for a byte is 1,258 units (`Fd_2_c1_TnsMs`, stereo at 128 kbit/s; the lowest rate of the 80 streams is 36 kbit/s), 1,242 for `exhale.m4a` and 3,075 for the hand-built units that code silence (**estimate** for the smallest units the syntax allows: a mono unit of 3 bytes charges about 47,000 units, so 15,700 a byte, and a stereo unit of 7 bytes 13,500). The encoders in reach cannot write lower rates for a frequency domain core alone (libxaac's encoder wrote the same stream for `-br:8000` to `24000` in mono and `16000` to `32000` in stereo, exhale is not at hand, Fraunhofer's encoder is not built); the analytic worst case of a legitimate stream is silence at the smallest unit the syntax allows, about 16,000 units a byte, or a stereo stream at 96 kHz and 16 kbit/s at about 6,700. The decoder declares 32,768 units a byte as AAC does (twice the silence figure, which is analytic), until the pull requests of the other tools measure again; **decided (the lead, 2026-12-01): 32,768 stands.** A crafted file of 100 MB charges at most 3.3 x 10^12 units, which the host's budget stops at about 0.6 ns a unit (the measured time per unit of the work tests) after about 33 minutes; the budget a file of any size is always allowed, 2^35 units, is 21 seconds. The design estimated 80,000 units a byte for eSBR with the harmonic transposer and MPEG Surround at 12 kbit/s: that figure belongs to the pull requests that bring those tools, and they bring their own raise to the lead. A lower figure would refuse silence in the smallest units (16,384 would stop a stream of 3-byte mono units after a few minutes).
- **Matroska keyframes (plan item 4):** measured on exhale's file remuxed by mkvmerge 82.0 and by FFmpeg 6.1.1 (`-c copy`): FFmpeg writes a SimpleBlock with the keyframe flag for each of the 65 access units, mkvmerge one for each block of eight (9 blocks, all keyframes), while 3 of the 65 units are independent (usacIndependencyFlag 1; the MP4 original lists 1 sync sample). The flag says nothing about independence, so Matroska's `IsSyncSample` stays unset for USAC and `aac.usac-sync-sample-dependent` stays an MP4 finding; a muxer that wrote it meaningfully would be a new measurement (**no committed Matroska file**: the two files were made for the measurement and are not fixtures).
- **Fixtures:** every USAC fixture of `tests/fixtures/aac` and `mp4` has a decode golden (`.decode.json`: 12 and 37 files, with the PCM hash of the decoded ones; the refused ones say `decode.not-possible`). No new hand-built file: the units that code silence, the pre-roll, gap and sync-sample edge files of the walk already exercise the decoder's state rules, and the conformance streams the tools.

## As built: eSBR 3a

What the third pull request's first part did (the lead's split of 2026-12-05, in the list of pull requests above: 3a); 3b to 3e are the parts after it.

- **Decoded:** the ratio 2:1 (sbrRatioIndex 3) with copy-up patching (sbrPatchingMode 1, the patches of HE-AAC's SBR), inter-TES, bs_sbr_preprocessing and no PVC, for single channel elements and channel pairs (coupled and not). A channel pair with stereoConfigIndex above 0 (MPEG Surround 2-1-2) is refused as a whole. The output rate is the SBR rate. The generator, adjuster and filter banks are the HE-AAC decoder's (`SbrElement`, `SbrChannel`), with the USAC differences below; the record of the walk (`SbrRecord`) carries the values, so the decoder reads no bits.
- **Not decoded, and how it says so:** a frame with sbrPatchingMode 0 (the harmonic transposer: 3b, and 3e for the DFT-based one) or PVC (3c) is withheld as a mode transition and counted by `decode.esbr-not-decoded` (Info, once per stream, with the first such tool and offset; 3b has since built the QMF-based transposer, so the finding names PVC only). SBR state is lost with it, so everything that depends on it is withheld until the next independent unit: time-differential envelope and noise values, the low band's delay (with harmonicSBR in the configuration the low band is delayed by 32 more QMF slots, ESBR_HBE_DELAY_OFFSET, in every frame, and the first 2 units after a gap are withheld, 1 without it; the history that the delay and the generator carry puts the tail of the first bad core frame into the unit after those, which the decoder does not withhold, as HE-AAC's `DependencyTrust` does not). The ratios 8:3 and 4:1 (their 16- and 24-band analysis banks) and an LFE element with eSBR (3d) are `decode.not-possible`.
- **Inter-TES:** gamma 0, 1, 2 and 4 for the modes the bitstream codes (libxaac's table `{0, 1, 2, 4}`, the one of the ISO references: no departure to record). It runs between the gain loop and the tone loop of the adjuster, as libxaac's `ixheaacd_apply_inter_tes` does.
- **bs_sbr_preprocessing:** a degree 3 polynomial fitted to 10 log10(energy + 1) over the low band's bands gives a gain per band, applied in the patch's copy and prediction terms (libxaac's `ixheaacd_polyfit` and `ixheaacd_gausssolve`, Gaussian elimination in single precision as there; the gain is not clamped, as in libxaac, and stays finite for the crossovers eSBR allows (k0 of 4 and up)).
- **What the references showed** (three corrections to the HE-AAC code, found with the conformance streams and libxaac's instrumented QMF dumps): the chirp factors depend on the inverse filtering modes of the frame before, so the update moved to after the generator; that is a fix of the HE-AAC decoder itself, which lands in its own pull request (`fix/he-aac-inverse-filtering`) with the goldens it changes. The rule of 14496-3 4.6.18.5 that clears the low band's history when the crossover rises does not apply to USAC (libxaac does not, and `Hgt` shows it). A VARFIX grid's transient position counts from the first border as libxaac does (`Ift`).
- **Agreement:** `Tes` (both streams), `Ast`, `Hgt` and `Ift`, the five eSBR conformance streams that need only these tools (`eSbr_1_c3_Ast`, `_Hgt`, `_Ift`, `_Tes_0x03`, `_Tes_0x15`), equal ISO's references within the float bound, the largest difference 1.4 x 10^-6 of full scale. Of the 39 streams, 5 are decoded whole, 1 in part (`Ttt`), 1 only before its reference starts (`Xo`, whose core is LPD) and 32 are not decoded (the harmonic transposer, PVC, the ratios 8:3 and 4:1, MPEG Surround 2-1-2). Of the encoder files, `exhale-sbr.m4a` equals libxaac within the 16-bit bound; `xaac-esbr-2-1.m4a` starts with a frame of the harmonic transposer, so it decodes no sample and is the file of `decode.esbr-not-decoded`. The three stereo files with eSBR and a pair element (`xaac-random-access.m4a`, `xaac-esbr-copy-up.m4a`, `xaac-esbr-tools.m4a`) differ from libxaac's decoder in the second channel of the pair, in every frame. Observed with libxaac at the pinned commit 2fbadd57: it takes the SBR mode of a pair's second channel from the frame before (`UNKNOWN_SBR` in the first frame, `ixheaacd_sbrdecoder.c` lines 364 and 1074), so that channel's noise phase stays one frame behind the first channel's for the whole stream; the largest difference is 940 LSB on `xaac-random-access.m4a` and about 2,000 LSB on the others. With that one line changed (the mode taken as the original SBR where it is unset) libxaac equals the analyzer within 1 LSB in both channels of all three files. The first channel of each meets the bound in the unchanged build, and the cross-check requires it; the three files are listed in `FIXTURE_DIFFERENCES` of `crosscheck_usac_pcm.py`, and the analyzer follows the specification.
- **Cost:** eSBR is charged 400 units per output sample of each channel and inter-TES 20 per output sample that uses it (the weights of the design; the harmonic transposer's 600 came with 3b, PVC's 20 waits for 3c). `DecoderWorkTests` has `usac-esbr-mono` and `usac-esbr-stereo`.
- **Fixtures:** the existing eSBR files of `tests/fixtures/aac` have decode goldens that now hold PCM hashes, and four files are new: `xaac-esbr-copy-up` and `-copy-up-mono` (encoder-written, bs_inter_tes in the configuration, which the encoder never uses) and `xaac-esbr-tools` and `-tools-mono`, which `make_usac_fixtures.py --derive` makes from them by setting bs_sbr_preprocessing and inserting inter-TES (modes 1 to 3) in up to two envelopes of every unit after the first. Their decode goldens pin the PCM of inter-TES and preprocessing, and the mono file equals libxaac's decoder within 1 LSB; the pair's first channel does too, its second channel is the listed libxaac difference (every frame). The harmonic delay (`_extra`) had no decoded fixture in 3a (the encoder's harmonic streams start with a harmonic frame); `xaac-esbr-2-1.m4a` is that fixture since 3b. `UsacEsbrTests` checks which decode whole and that the harmonic frames are counted.

## As built: eSBR 3b

The second part of the third pull request: the QMF-based harmonic transposer (decision 6 (a)); 3c to 3e are the parts after it.

- **Decoded:** sbrPatchingMode 0 at the ratio 2:1 for single channel elements and channel pairs, with the 32-slot delay of the low band that harmonicSBR brings (it was in place since 3a and is exercised now). The transposer (`SbrTransposer`) runs in every frame of an element whose configuration has harmonicSBR, whatever the frame's patching mode, because its filter banks carry state across frames; a frame of copy-up patching in such an element feeds it and uses the patches of 3a.
- **The transposer:**
  - A synthesis bank of a size that follows the start band turns the low band into a time signal; an analysis bank of twice as many bands turns it back with twice the resolution.
  - The products of the transposition factors 2, 3 and 4 follow, normalized in magnitude, with the cross products where the pitch in bins is at least 12, and a phase rotation of each column.
  - The banks are written as closed forms (a cosine matrix and a complex exponential matrix) that equal libxaac's FFT-based code within float rounding, so no FFT structure is carried over; the tables (window, rotations, cross product selectors) are format data in `SbrTransposerTableData.cs`, written from libxaac's `ixheaac_esbr_rom.c` by `make_sbr_transposer_tables.py`, whose `--check` the CI job of the tables runs.
  - Only 32 slots with the 2:1 ratio are built; a crossover above band 32 skips the transposer (no stream in reach has one).
- **What follows the transposer:** the covariance and the chirp inverse filter of the generator run on the transposer's output instead of the low band's copy-up patches (`ixheaacd_generate_hf`), the limiter bands are built from the crossovers the transposer's patches end at (`ixheaacd_createlimiterbands` with `x_over_qmf`), and the adjuster is the one of 3a.
- **Reset:** at a header whose frequency tables differ, libxaac primes the transposer by running it twice over the low band columns of the two frames before, with the previous frame's pitch, carrying the phase rotation rows across; the decoder does the same, and without it `eSbr_1_c3_TttXo_0x03` differs (RMS 0.003).
- **What the references showed:** the previous short envelope flag of eSBR starts at 0 and survives a reset (libxaac's `env_short_flag_prev`, zero-initialized and never reset in `ixheaacd_esbr_envcal.c`), so the first envelope of the first frame, and of the frame after a frame whose transient position equals its envelope count, has no noise and no smoothing; HE-AAC's SBR starts at -1 and resets it. The PCM of `exhale-sbr.m4a` and `xhe-aac-config.m4a` changed with it (their decode goldens), and both stay within the bound of libxaac.
- **Agreement:** the conformance streams `eSbr_1_c3_Cm`, `_Eaa`, `_Htq_0x03`, `_Qma`, `_Ttt`, `_TttXo`, `_Xp` and `eSbr_2_c3_CmMps0` equal ISO's references within the float bound (the largest difference 2 x 10^-5 of full scale, on `Qma`), with the 3a streams that is 96 compared and none failed. Of the encoder files, `xaac-esbr-2-1.m4a` now decodes whole and equals libxaac within 2 LSB (the bound is 32); the 26 fixtures compared with libxaac are all within it. Not decoded remain the streams that need PVC (3c), the ratios 8:3 and 4:1 (3d), the LPD core and MPEG Surround 2-1-2.
- **Synthesis size 20 (start bands 28 to 32):** libxaac sets no FFT function for this size in `ixheaacd_qmf_hbe_data_reinit`, so `ixheaacd_qmf_hbe_apply` reinitializes the transposer in every frame and clears both filter banks' delay lines (`ixheaacd_hbe_trans.c`, the `ixheaacd_cmplx_anal_fft == NULL` test). The decoder does the same: with the banks kept across frames `xaac-esbr-2-1.m4a` (start 31) differed from libxaac by 5 LSB, with them cleared by 2. ISO/IEC 23003-3 7.5 was not at hand (no copy of the standard is in the repository), so whether the standard keeps the banks' state across frames is **unverified**; the decoder follows libxaac where the standard cannot be read.
- **Which transposer:** `eSbr_1_c3_Htq_0x03` equals its reference with the QMF-based transposer, so the DFT-based one (3e) is not needed for it; whether the standard makes one of the two normative stays **unverified**, and the Htq streams that remain are the ones that also need 3d.
- **Cost:** 600 units per output sample of each channel of an element with harmonicSBR in every frame (the weight of the design), and twice that again at a header, the first unit and the first after a gap, where a reset runs the transposer over the two frames before. `UsacTransposerTests` times the costliest pass of the 124 headers the decoder accepts (about 260 units at the FLAC reference's time per unit, 123 ns an output sample, with pitch 0 and 100), so the weight has more than twice the margin; `DecoderWorkTests` has `usac-esbr-harmonic` on `xaac-esbr-2-1.m4a`, whose headers never reset, and the priming charge is checked by reading the code, as no committed file resets the tables (**unverified** by a timing case).
- **Not verified:** three paths of the transposer that no reference stream, fixture or golden reaches. The cross product of the factor 4 (`CrossProduct4` and the `CrossProduct41` table; no stream has a pitch of 12 or more with a largest factor of 4), the synthesis size 4 (a start band under 4: the closed-form banks for 8 analysis bands) and the reset of a pair whose channels differ in pitch (the decoder primes both with the first channel's previous pitch, as libxaac does, and a unit test pins that). The closed forms equal libxaac's FFT code where a stream reaches them (sizes 8, 12 and 16 in the conformance streams, 20 in the fixture); a derived stream would need bits of the SBR data rewritten without changing its length, which the encoder's streams do not allow for the tables.
- **Fixtures:** `xaac-esbr-2-1.m4a` (encoder-written, harmonic from its first frame) has a decode golden that pins the PCM; it is the decoded fixture of the harmonic delay.
- **Figures and graphs:** the transposer reads the pitch in bins that the walk already stores and adds no figure of its own; the row "Transposer Pitch" is queued in the [survey](coding-graphs.md#the-survey) (0.5, with 3c).

## Open questions and what cannot be verified

- **Unverified:** the 23003-3 clauses beyond those the parser cites (5.2, 5.3.1, Tables 13 to 17, 22 and 72); whether 23003-3 clamps arithmetic escapes at 8,191; which harmonic transposer is normative; that eSBR keeps Figure 4.48's patches; how MPEG Surround's time-differential parsing depends on the previous frame; whether Matroska carries USAC in files in use; how libxaac's encoder frames its output; the lowest rates of Fraunhofer's encoder; what FFmpeg 8.0.1 decodes of USAC; whether a time-warped stream exists anywhere.
- **Estimates:** every work weight, the per-byte figure (decision 5: measured after pull request 2), the memory figures, the withheld spans of LPD, eSBR and MPEG Surround, the walk's cost.
- **FDK AAC's decoder** as a third opinion on PCM, as for the HE-AAC phase fixtures: the lead's rule for this item keeps FDK out but as a black-box encoder, so it is not proposed; it already gives sample counts.
- **LATM and LOAS:** broadcast xHE-AAC waits for the transport parser after 0.5.

## Sources read

- **The repository** at origin/main 9347f60: [CLAUDE.md](../../CLAUDE.md); [plan.md](../plan.md) (0.5); [lossy-decoders.md](lossy-decoders.md) (the order, "USAC: encoders and what their files show", decision 1 as revised, withheld output, cost, the as-built sections of AAC); [aac-main-ltp-er.md](aac-main-ltp-er.md); [aac.md](../formats/aac.md); [decoders.md](decoders.md) (work units); [damaged-units.md](damaged-units.md); [coding-graphs.md](coding-graphs.md) (the AAC, Opus and Speex survey, names across formats); `UsacLayout.cs`, `AudioSpecificConfig.cs`, `FirstElement.cs`, `AacCodecParser.cs`, `AacDecoder.cs`, `FrameDecoder.cs` (weights), `DefaultParsers.cs`, `Mp4Parser.SampleTable.cs`; `tests/conformance/usac-samples.json`, `libxaac_tool.py`, `exhale_tool.py`.
- **libxaac** at `2fbadd57` (fetched by `libxaac_tool.py` into the git-ignored `.cache/`): `README_dec.md`, `README_enc.md`; `ixheaacd_process.c` (`ixheaacd_usac_process`, `ixheaacd_read_ext_element`, `ixheaacd_sbr_ext_data_read`), `ixheaacd_decode_main.c` (`ixheaacd_audio_preroll_parsing` and the loop around it), `ixheaacd_arith_dec.c` (`ixheaacd_esc_iquant`, `ixheaacd_randomsign_fix`), `ixheaacd_spectrum_dec.c`, `ixheaacd_ext_ch_ele.c`, `ixheaacd_create.c` and `ixheaacd_init_config.c` (time-warped MDCT, pre-roll flag), `ixheaacd_cnst.h`, `ixheaacd_tns.c`; the function lists of the LPD, eSBR and MPEG Surround files; `test/decoder/ixheaacd_main.c` (options, defaults, pre-roll output); `ixheaacd_api.c` (defaults).
- **ISO's maintenance portal** (`standards.iso.org/iso-iec/23003/-3/ed-2/en`, 2026-11-30): the listing and its licence for electronic inserts, the conformance tables (XLSX, SHA-256 `db4e685e…`, read in full: every sheet's test cases, criteria and counts), the conformance ZIP's member list with sizes read by byte range (no member downloaded), and of the reference software only its license text (above); the 23003-4 listing (`ed-3/en`, one ZIP of 298 MB, not opened).
- **Run as a black box:** FFmpeg 6.1.1 (`-decoders`). **Not read:** FDK AAC's source (AOSP's `platform/external/aac` included), FFmpeg's, ISO's reference software beyond its license text, exhale's beyond what [aac.md](../formats/aac.md) records.
