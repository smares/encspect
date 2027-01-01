# ELD v2: low-delay MPEG Surround 2-1-2

Status: decided by the lead on 2026-12-23, every recommendation as written but decision 2, which was changed the same day ([Decisions](#decisions)) (plan 0.6, "ELD v2's low-delay MPEG Surround"). Checked clause by clause against ISO/IEC 23003-2:2018 on the same day; what that changed is in [What the standard changed](#what-the-standard-changed). Written at `main` 8416de6a4 and libxaac `2fbadd57`.

An ELD v2 stream is a mono ER AAC ELD core, usually with low-delay SBR, and a small parameter stream that turns the mono signal into stereo. When this design was written Encspect decoded the core and SBR and wrote one channel; both pull requests are in, and the decoder applies the parameters ([As built](#as-built-pull-request-2)).

## In short

- **The specification is not the one the plan names.** Low-delay MPEG Surround is specified in ISO/IEC 23003-2 (SAOC): its Annex B, and 7.14.2 for the filter bank. ISO/IEC 23003-1 holds what both share, and Annex B refers to it for everything it does not replace.
- **It can be checked.** libxaac (Apache 2.0) decodes it, and ISO publishes 16 ELD streams of exactly this configuration with reference waveforms ([Conformance streams](#conformance-streams)). libxaac's test decoder equals 15 of the 16 references to less than 1 LSB of 16 bits RMS.
- **Most of the USAC code is reused:** parameter decoding, matrices, smoothing and mixing. New are one filter bank, one set of decorrelator filters and the band maps; the hybrid filter bank is not used.
- **The standard wins over libxaac** in three places where they differ: two bits of the frame's syntax and the subbands of subband temporal processing ([What the standard changed](#what-the-standard-changed)).
- **Low-delay SBR changes too:** in a stream with low-delay MPEG Surround it runs in the new filter bank, not in the one `SbrQmf` has. The output is delayed by 256.5 samples instead of 64.5.
- **Two pull requests:** the parser, then the decoder. A third, small one could add the same tool over ER AAC LD ([decision 5](#decisions)).

## Sources

| Source | What it gives | Have it |
| --- | --- | --- |
| ISO/IEC 14496-3:2019 | where the configuration and the frames sit: 4.6.20.3 and 4.6.20.4 (Tables 4.199 to 4.201), 4.5.2.13, Tables 4.59, 4.66 and 4.127 | yes |
| ISO/IEC 14496-26:2024, 7.26 | the names and ranges of every field, the profile's limits (Table 102), the test streams (Tables 103 to 106), where the core and the upmix meet | yes |
| ISO/IEC 23003-1:2007 | the shared processes: parameter decoding (6.1), matrices and smoothing (6.5), decorrelators (6.6), subband temporal processing (6.7), guided envelope shaping (6.8), the syntax Table B.8 of 23003-2 refers to, the codebooks (Annex A). Corrigendum 1 (2008) corrects 6.7 and its Table 95, Table 71 (coarse level differences have 15 steps, not 16) and the reference of Tables 20 and 21 (Table 67, not 40) | yes |
| ISO/IEC 23003-2:2018 | the low-delay syntax and decoding (Annex B, normative), the low-delay filter bank (7.14.2, Tables A.21 to A.23), the delay (5.4.3), the transport fields (8.2, B.4) | yes |
| libxaac at `2fbadd57` | all of the above as code: `ixheaacd_ld_mps_dec.c`, `ixheaacd_mps_*.c`, `ixheaacd_ld_mps_config.c` | yes |

- **How the two standards share the work:** Annex B replaces the configuration, the framing and part of the entropy coding (Tables B.1 to B.7), the band counts and trees (Tables B.9 to B.11), the matrices of the 2-1-2 tree (B.3.3) and the decorrelator filters (B.3.4). Table B.8 and clause B.2.2 refer to 23003-1 for the rest. Smoothing and both kinds of temporal shaping are not mentioned, so 23003-1 applies to them unchanged.
- **The amendments of 23003-1 do not help:** amendment 1 is conformance, 2 reference software, 3 MPEG Surround for 3D audio, 4 its reference software.
- Table and clause numbers below without a standard's name are those of 23003-2; Tables 4.x are those of 14496-3, and Tables 102 to 106 those of 14496-26.

### What the standard changed

What the first version of this design took from libxaac and the standard corrects:

| Point | Standard | libxaac |
| --- | --- | --- |
| A pair of sets with the first coded across time and the second across frequency | time differences always refer backward; no bit is read (Table B.5) | reads a direction bit, as 23003-1 Table 26 does |
| When differences to the frame before are allowed | not in an independent frame's first *coded* set (Table B.4) | not in its first *parameter* set, so one bit too many where set 0 sends nothing and set 1 does |
| Subband temporal processing | defined in filter bank subbands (23003-1 6.7) | keeps the numbers of the hybrid bands, so everything starts 7 subbands too high |
| Decorrelator regions | Table B.14; this design had each start one band too high, and in configurations 1 and 2 the orders one column off | equals Table B.14 |
| Modulation phases of the filter bank | given in full (7.14.2.2 to 7.14.2.5); this design called them free | equal the standard's |
| ancType 1, the header before a frame | Table B.18 gives its layout | not read |

- **The first two rows** decide where the frame's fields lie. libxaac equals ISO's references on 15 streams, so either those streams never take these paths, or the references follow libxaac. **Not checked yet:** the parser's pull request counts the frames that do, and which reading ends at the frame's last byte. The second rule stands in USAC's syntax too (ISO/IEC 23003-3 Table 63).
- **Confirmed without a change:** the configuration's fields, order and widths, the band counts, the band maps, the prototype, the decorrelator's delays and coefficients, the smoothing and shaping syntax, and the filter banks' delay.

## Where it sits in the stream

- **Configuration:** ELDSpecificConfig ends with a list of extensions, each with a type and a length (Table 4.199). Type 2 (`ELDEXT_LDSAC`, Table 4.201) holds LDSpatialSpecificConfig.
- **Frames:** each access unit carries an extension payload of type 9 (`EXT_LDSAC_DATA`, Table 4.127) after the core and SBR data: ancType (2 bits), ancStart and ancStop (1 bit each), then bytes (Table 4.66).
  - **ancType** (Table 59): 0 is a frame, 1 a header and a frame; 2 and 3 are not defined.
  - **Split frames** (8.2.3, 8.2.4): the bytes from the payload with ancStart to the one with ancStop form one block, padded to whole bytes at its end. The payloads may lie in several access units, and one may hold no bytes. The frame belongs to the unit in which it is completed. Each file seen has one whole frame in one payload.
  - **The header** (LDSacDataFrame, Table B.18), before the frame when ancType is 1:

| Field | Bits | Meaning |
| --- | --- | --- |
| ldsacTimeAlignFlag | 1 | whether ldsacTimeAlign follows |
| ldsacHeaderLen | 7 | bytes of the configuration and its fill bits; 127: ldsacHeaderLenAdd (16 bits) is added |
| LDSpatialSpecificConfig, fill bits | 8 times the length | must be identical to the configuration in ELDSpecificConfig, where that exists (8.2.3) |
| ldsacTimeAlign | 16, signed | with the flag: the sample of the core's output where the frame begins; 0 is the default |

- **Other places, out of scope:** the backward compatible extension of AudioSpecificConfig and object type 44, which ER AAC LD uses ([decision 5](#decisions)).

**What Encspect read before pull request 1**

- `AudioSpecificConfig.EldSpecificConfig` reads each extension's type and length and skips its content.
- `BlockReader.ExtensionPayload` names the payload `EXT_LDSAC_DATA` and shows the rest as "Other Bits".
- The stream is reported as "ER AAC ELD with SBR" with one channel. Nothing says that the upmix is missing.

### The configuration

LDSpatialSpecificConfig for the 2-1-2 tree, in order (Table B.1):

| Field | Bits | Values |
| --- | --- | --- |
| bsSamplingFrequencyIndex | 4 | 15: 24 more bits hold the rate |
| bsFrameLength | 5 | time slots less 1 |
| bsFreqRes | 3 | 1 to 7: 23, 15, 12, 9, 7, 5, 4 parameter bands; 0 is reserved (Table B.9) |
| bsTreeConfig | 4 | 0 to 6 as 23003-1 Table 40, 7 is 2-1-2, 8 to 15 are reserved (Table B.10) |
| bsQuantMode | 2 | 0 to 2 |
| bsArbitraryDownmix | 1 | |
| bsFixedGainDMX | 3 | the downmix gain, in steps of 1.5 dB |
| bsTempShapeConfig | 2 | 0 none, 1 subband temporal processing, 2 guided envelope shaping |
| bsDecorrConfig | 2 | 0 to 2; 3 is reserved (Table B.11) |
| bsEnvQuantMode | 1 | only with bsTempShapeConfig 2 |

- Byte alignment and SpatialExtensionConfig (23003-1 Table 9) follow. The other trees have further fields (one ICC, surround and LFE gains, matrix mode, 3D audio), which tree 7 has not.
- The band counts differ from USAC's (28, 20, 14, 10, 7, 5, 4 for the same codes), so the two must not share a table.

### The frame

LDSpatialFrame (Table B.2), compared with USAC's Mps212Data, which `UsacMps.Read` reads:

| Part | Low delay | Against `UsacMps.Read` |
| --- | --- | --- |
| Framing (Table B.3) | bsFramingType, then 1 bit for 1 or 2 parameter sets | USAC: 3 bits, only in high-rate mode |
| Slot numbers (Table B.3) | as many bits as the slot count needs, rounded up: 3 for 8 slots, 4 for 15 or 16, 5 for 32 | new widths |
| Independence | bsIndependencyFlag in the frame | USAC takes the access unit's |
| Level differences and correlations (Tables B.4 to B.7) | the same modes, pairs, strides and codebooks | same but for two bits that are absent: a two-dimensional codebook always codes a pair in frequency, and time differences always refer backward |
| Phase differences | none | absent |
| Smoothing (23003-1 Table 19) | present; Apple's AudioToolbox leaves it off where the frame has no room for it ([As built](#as-built-pull-request-1)) | same syntax |
| Temporal shaping (23003-1 Tables 20 and 21) | an enable bit where configured, then a flag per channel | no transient steering |
| Arbitrary downmix gains (23003-1 Table 22) | where configured | new, not decoded |
| Extension frames (23003-1 Table 32) | after byte alignment, where configured | not decoded |

## The parser

### Nodes

The node "Mps212Config" of USAC is the model: same names, descriptions of their own where the values differ.

- **"ELD Extension"** gains the name of its type, and for type 2 a child **"LDSpatialSpecificConfig"**:
  - as in USAC: "Frequency Resolution", "Fixed Downmix Gain", "Temporal Shaping Config", "Decorrelation Config", "Envelope Quantization Mode";
  - new: "Sampling Frequency Index", "Frame Length", "Tree Configuration", "Quantization Mode", "HasArbitraryDownmix".
- **Type 3** (downscaled sampling rate) gets its rate as a node in the same change, since Table 4.199 gives it in full.
- **"Extension Payload"** of type 9 gets "Ancillary Type", "IsStart", "IsStop" and "MPEG Surround Data", the name USAC's frame has.
- **The stream** is named "ER AAC ELD with SBR and MPEG Surround", in the pattern of "with SBR and PS". It has two channels once the decoder writes two, not before.
- **The topic article** [usac-mpeg-surround.md](../../src/Encspect.Host/Topics/usac-mpeg-surround.md) covers the tool for USAC. It gains a paragraph on the low-delay form instead of a second article.

### Statistics, series and survey rows

- **"Stereo Coding":** the category "MPEG Surround 2-1-2" for each access unit with a frame, as for USAC.
- **"MPEG Surround":** the share of access units with a frame.
- **"MPEG Surround Parameter Sets":** a tally and a category series per frame, 1 byte each, as for USAC. Only 1 and 2 occur.
- **"Independent MPEG Surround Frames"** (new): a tally and a flag series, 1 bit per frame. It shows where a decoder can start and how long a gap lasts ([Gaps](#state-gaps-and-withheld-samples)). USAC's counterpart, "Independent Access Units", exists.
- **"Phase Coding"** is not built: the syntax has no phase differences.
- **Not proposed:** the parameter values per band, as for USAC.

These go into the [survey](coding-graphs.md#the-survey) as one row, "The rows of low-delay MPEG Surround", in the parser's pull request.

### Findings

| Case | Finding |
| --- | --- |
| A reserved value (bsFreqRes 0, bsDecorrConfig 3 and the like) | `aac.ld-mps-config-invalid` |
| Slots times filter bank bands is not the unit's output length | `aac.ld-mps-frame-length` |
| A header (ancType 1) whose configuration is not the stream's | `aac.ld-mps-config-invalid` |
| A frame that breaks its syntax or runs past its payload | `aac.ld-mps-data-invalid` |
| A configuration without frames, or frames without a configuration | `aac.ld-mps-missing`, once per stream |

## Decoding

### Signal flow

1. The ELD core gives 512 or 480 mono samples, as today.
2. With low-delay SBR: analysis with the low-delay filter bank of 23003-2, then SBR in its subbands. Without SBR: the same analysis alone.
3. The upmix takes the subbands and makes two channels: matrices, decorrelator, mixing, temporal shaping.
4. Two syntheses with the same filter bank give left and right.

The core and the upmix meet in the subband domain with SBR and in the time domain without it (14496-26 7.26.2.3). SBR always runs before the upmix; the order of USAC's stereoConfigIndex 3 does not occur.

### Slots and bands

| Case | Output samples per unit | Bands | Slots |
| --- | --- | --- | --- |
| SBR at twice the core's rate, 512 | 1,024 | 64 | 16 |
| SBR at twice the core's rate, 480 | 960 | 64 | 15 |
| SBR at the core's rate (downsampled), 512 | 512 | 32 | 16 |
| No SBR, 32 to 48 kHz, 512 | 512 | 64 | 8 |
| No SBR, up to 24 kHz, 512 | 512 | 32 | 16 |

- **Number of bands** (23003-1 6.3.3): 32 for an output rate below 27,713 Hz, 64 below 55,426 Hz, 128 above. The profile stops at 48 kHz (Table 102), so 128 bands are refused.
- **Rule for the decoder:** slots times bands must equal the unit's output length. Anything else is refused, not guessed. SBR at the core's rate with 64 bands (an output rate of 27,713 Hz or more) is refused too: no stream shows how the 32-band SBR would feed it.
- **Downscaled ELD** (14496-3 4.6.20.5) changes nothing: Encspect decodes at the full rate, which the specification allows, and the upmix runs at that rate.

### What is reused

`UsacMpsDecoder` is the starting point. The low-delay form becomes a mode of it, chosen at construction, not a copy.

| Process | Status | Detail |
| --- | --- | --- |
| Parameter decoding (`FrameDecode`, `DecodeKind`) | identical | without phase differences |
| Mapping to processing bands (`MapKind`) | parameter change | 23 processing bands instead of 28 (7.14.2.7); Table A.22 maps the parameter bands to them, Table A.23 the plain filter bank bands. Both together equal libxaac's seven maps |
| Matrices (`BuildMatrices`) | parameter change | B.3.3.1; bsQuantMode 1 and 2 are refused at first ([Scope](#scope)) |
| Smoothing (`MapSmoothing`, `Smooth`) | identical | 23003-1 6.5, the same time constants, in slots, over the 23 processing bands |
| Interpolation over slots (`InterpolateMatrices`) | identical | 8, 15 or 16 slots |
| Hybrid filter bank (`HybridAnalysis`) | not used | the subbands go straight to the matrices, so the six slots of delay in `SbrElement.Regroup` do not apply |
| Decorrelator (`Decorrelate`, `DecorrelatorFilter`) | new data | below |
| Energy adjustment (`EnergyAdjustment`) | parameter change | 23003-1 6.6.3 over the 23-band map of Table A.23 |
| Mixing (`Mix`) | identical | no residual |
| Subband temporal processing (`TemporalProcess`) | parameter change | the subbands of the standard, [below](#temporal-shaping) |
| Guided envelope shaping (`Shape`) | parameter change | [below](#temporal-shaping); the standard leaves its bands open |
| Synthesis (`Synthesize`) | new | the low-delay filter bank below, 64 or 32 bands |
| Transient steering, phase, high-rate mode, residual | not in the syntax or refused | a residual exists only as an extension the profile forbids (14496-26 7.26.1.2.2) |

### The decorrelator

It is the USAC structure, a delay and an all-pass filter per band, with other figures (B.3.4):

- **Which filter:** the 2-1-2 tree uses decorrelator 2 (Table B.13).
- **Delays** of 8, 7, 2 and 1 slots for the four frequency regions, those of 23003-1 6.6.2.2 (USAC: 11, 10, 5 and 2).
- **Filter orders** 15, 6 and 3 with the lattice coefficients of Tables B.15 to B.17, converted as 23003-1 6.6.2.3 says. libxaac's coefficients equal the converted ones to 2 x 10^-8. The state per band grows from 11 to 15 values.
- **Regions** (Table B.14, bands from 0). The region with the delay of 8 slots is never used:

| bsDecorrConfig | Order 15, 7 slots | Order 6, 2 slots | Order 3, 1 slot |
| --- | --- | --- | --- |
| 0 | 0 to 13 | 14 to 22 | 23 to 63 |
| 1 | 0 to 48 | 49 to 63 | none |
| 2 | 0 to 13 | 14 to 63 | none |

- Table B.11 states the borders one higher; its numbers are not band indices from 0.
- **The filter with fractional delay** (23003-1 Table 91) is described as an alternative, without a rule that selects it. We take the plain one, which matches ISO's references in libxaac.

### Temporal shaping

23003-2 says nothing about either tool, so 23003-1 applies as corrected by its corrigendum 1.

- **Subband temporal processing** (23003-1 6.7) counts in filter bank subbands, and low delay has exactly these:
  - below subband 5 the diffuse signal is added unscaled;
  - the energies are measured over subbands 6 to 24, with the weights of the corrected Table 95;
  - the weights also apply to the output below subband 9, the plain scale factor from there up.
- **libxaac is no reference for it:** it leaves the lowest 12 bands unscaled and measures from 13 to 31, the numbers of the hybrid bands. The first version of this design suspected that offset.
- **Guided envelope shaping** (23003-1 6.8) counts in hybrid bands: Table 96 (bands 12 to 42) and the gain from band 8 up. 23003-2 does not say how to count without the hybrid bank. Read as they stand, the numbers mean higher frequencies than in the regular form, whose bands are filter bank subbands 5 to 35 for Table 96 and 2 and up for the gain. libxaac takes Table 96 as it stands and starts the gain at 6. **Open:** FDK AAC as a black box on a derived file may show which reading is in use; if not, the tool is refused ([decision 2](#decisions)).

### The filter bank

This is the one new signal processing part (7.14.2.2 to 7.14.2.5). It is a complex modulated bank as in low-delay SBR (`SbrQmf` with `lowDelay`), with **another prototype** of 640 coefficients, Table A.21.

- **It is not Table 4.A.90** of 14496-3 (`EldTableData.Cldfb`): the two prototypes correlate at 0.15.
- **Source:** libxaac's `ixheaacd_ldmps_polyphase_filter_coeff`, whose 1,280 values are the same 640 twice.
- **Compared with Table A.21:** all 640 values, signs included. They were read by OCR from the scanned table, and every value that did not match at first was read on the page image. No difference is left beyond libxaac's single precision (at most about 5 x 10^-8).
- **Modulation,** with k the band and n the sample (or the position in the window):

| Bank | Factor |
| --- | --- |
| Analysis, 64 bands | exp(i pi (k + 0.5)(2n + 129) / 128) |
| Analysis, 32 bands | 2 exp(i pi (k + 0.5)(2n + 65) / 64) |
| Synthesis, 64 bands | 1/64 exp(i pi (k + 0.5)(2n - 255) / 128) |
| Synthesis, 32 bands | 1/64 exp(i pi (k + 0.5)(2n - 127) / 64) |

- **The 32-band window** is the mean of neighboring pairs, as for low-delay SBR (7.14.2.4, 7.14.2.5; libxaac's own 32-band table equals it to 3 x 10^-8).
- **Checked** in a script that writes these formulas out: analysis and synthesis rebuild a band-limited signal at 71 dB with a gain of 1. An earlier script with phases of its own gave the same 71 dB, and for the existing bank the delays that [aac.md](../formats/aac.md#sbr-delay) states.
- **Phases elsewhere:** 14496-26 7.26.2.3 lets the phase factors vary between implementations, which shows only in the sinusoids SBR adds. We take the standard's, which libxaac has too, so they do not explain why libxaac's sinusoids on `ldqmf_2` have another phase than the reference.

**In the code:** `SbrQmf` takes the bank as a parameter with three values (standard, low-delay SBR, low-delay MPEG Surround) in place of the `lowDelay` flag. The table goes into a generated file, written by a script from libxaac with its notice in [THIRD-PARTY-NOTICES.md](../../THIRD-PARTY-NOTICES.md), and names Table A.21 as what it was compared with.

### Low-delay SBR under the upmix

- **Which bank:** 14496-3 4.6.20.4 sets useLDQMFTimeAlignment when an ELD stream has low-delay MPEG Surround: SBR should then use the filter bank of 23003-2 (7.14.2). The alternative it gives, delaying the core by 96 samples (48 at twice the rate) before SBR, keeps the old bank and is not what the references hold.
- **Where the 96 come from:** the new bank delays by 160 samples in the analysis and 96 in the synthesis (5.4.3.1). Where SBR and the upmix meet in the subband domain, only the synthesis adds delay (5.4.3.3, Figure 12), and 96 is the figure of 14496-3 too.
- **Unchanged:** the grid, the envelopes, the noise floors, the generator's offset of two slots.
- **To check in the pull request:** libxaac treats the sinusoids' sign and the generator's covariance length differently in this mode. The streams `ldqmf_1` and `ldqmf_2` hold exactly these cases.
- **A stream without the upmix keeps today's bank and output,** so no existing decode golden changes.

## Delay and samples

The upmix adds no samples: each unit still declares 512, 480, 1,024 or 960, so `samples`, `duration` and the lost samples follow [samples-definition.md](samples-definition.md) unchanged. Only the delay grows.

| Case | Delay of the filter banks today | With the upmix |
| --- | --- | --- |
| SBR at twice the core's rate | 64.5 | 256.5 |
| SBR at the core's rate | 32 | 128 |
| No SBR, 64 bands | 0 | 256 |
| No SBR, 32 bands | 0 | 128 |

- **In the standard:** 160 and 96 samples, 256 together, for 64 bands (5.4.3.1, Figures 8 and 9). The figure of 256.5 for SBR at twice the core's rate is a measurement of ours.
- **Measured three ways:** on the filter bank alone; on four encoder files with SBR at twice the core's rate, decoded by libxaac with and without the upmix (192 samples apart); and on such files FDK AAC states an output delay of 64 without and 256 with it. The other rows rest on the filter bank alone.
- **The decorrelator adds none** to the direct signal.
- **"SBR Delay"** states the new figure for a stream with SBR. A stream without SBR gets **"MPEG Surround Delay"** under "MPEG Surround".
- **Nothing is trimmed,** as for SBR today. ISO's reference waveforms keep the delay as well: they start with the first unit and are as long as the units declare.

## State, gaps and withheld samples

State across units: the previous parameters, the last matrices, the smoothing, the decorrelators' delays and filters, the energy adjustment, and the filter banks. All of it is reset at the stream's start, after a gap and at a configuration change.

**After a gap** the parameters are wrong until a frame that does not refer to the one before. Measured by starting FDK AAC's decoder in the middle of four encoder-written files (512 and 480 samples, four starting points each) and comparing the band below 1.2 kHz with the full decode:

- **An independent frame came every 20 units** in the libxaac files and in the pack's file (inferred from where the difference drops). Until then the difference stays at 14 to 45 percent of the peak (68 to 91 percent in the first unit).
- **The unit after it** still differs by 1.0 to 2.7 percent, later ones by 0.2 percent at most, when the start lies ten or more units back.
- **When the start is only two units back,** the difference falls below 1 percent after 4 to 8 units.

**Rule** ([decision 3](#decisions)): the span ends at the later of two points: the unit after the first independent frame, and 384 time slots (24 units of 16 slots, 48 of 8) for the tail of the decorrelators (the low delay one has a pole of 0.975: its tail is at -79 dB after 320 slots and at -93 dB after 384) and filter banks; with smoothing on, also when less than 1/8,192 of the lost matrices is left in the smoothed ones (a set with `bsSmoothMode` 1 keeps a smoothing that was lost, so it counts as unknown until a set with another mode). `UsacMpsDecoder.CodesAcrossFrequency` tells an independent frame, including one that says so only by its coding modes. With subband-domain temporal processing it also lasts 160 time slots from the independent frame ([usac.md](usac.md#the-upmix-and-the-acelp-gain-after-a-loss)). With no independent frame the span does not end. A stream whose first frame does not code across frequency (a cut one) is treated the same from its start: written, and left out of the measurements as "start-up filter". The measurement on the analyzer's own decoder is under [As built](#as-built-pull-request-2).

- **A failed checksum** ([damaged-units.md](damaged-units.md)): of the ELD payloads only SBR data can carry a CRC. The unit is decoded and withheld, and the span after it is the same.
- **A unit whose upmix data is missing or broken** while the core is fine: the core is decoded, the last matrices are held, and the unit is withheld as after a gap.

## Work, memory and determinism

- **Work:** 400 units per output sample for the mono SBR and 500 per sample of each output channel for the upmix (`MpsUnits`), about 1.4 million for a unit of 1,024 samples. **Estimate:** the low-delay form should cost less, since it has no hybrid bank and no phase; `DecoderWorkTests` decides.
- **Per-byte allowance:** AAC declares 32,768 units a byte. A unit of 64 bytes (16 kbit/s at 32 kHz, 24 at 48) needs about 23,000, one of 43 bytes (16 kbit/s at 48 kHz) about 34,000, which is over ([As built](#as-built-pull-request-2)).
- **Memory:** about 100 KB per stream, as for USAC's upmix (**estimate**).
- **Determinism:** the rules for lossy decoders apply unchanged. The new modulation tables come from `DetMath`, and states are flushed at the start of each unit.

## Scope

**Decoded:** tree 7 over a mono ELD core at epConfig 0, with the bands and slots above, all seven band counts, all three decorrelator configurations, one or two parameter sets, smoothing and subband temporal processing; guided envelope shaping only under [decision 2](#decisions).

**Not decoded:**

| Case | Why |
| --- | --- |
| Trees 0 to 6 (more than two output channels) | other matrices and up to five decorrelators; the plan item of 0.6 is 2-1-2, and trees 0 to 2 are planned with 0.7 |
| Guided envelope shaping (bsTempShapeConfig 2), unless FDK AAC shows its band numbers | the standard leaves them open ([decision 2](#decisions)) |
| Arbitrary downmix gains, residuals, bsQuantMode 1 and 2 | no 2-1-2 stream has them |
| A frame with ldsacTimeAlign other than 0 | no stream at hand has one, and applying it means shifting the parameters against the core |
| 128 bands, or slots that do not fit | see [Slots and bands](#slots-and-bands) |
| Over ER AAC LD, or as object type 44 | [decision 5](#decisions) |

**How the report says so:** the configuration is read and shown in every case. The core and SBR are decoded and written as today, and the finding `decode.mps-not-applied` (info, once per stream) names the reason. The stream then counts the core's channels, and the measurements are those of the downmix. Refusing the whole stream would lose audio that Encspect decodes correctly today.

## Fixtures and cross-checks

### Encoder-written files

libxaac's encoder at the pinned commit writes ELD v2 with `-aot:39 -mps:1` from a stereo file. Tried at six rates, two frame lengths and several bit rates:

| Input rate | What it writes |
| --- | --- |
| 32, 44.1 and 48 kHz | ELD with SBR at twice the core's rate and 2-1-2, at 512 (`-framesize:512`) and 480 |
| 16, 22.05 and 24 kHz | stereo ER AAC LD without the upmix, at every bit rate tried |

- **What its files always hold:** 15 parameter bands, fine quantization, decorrelator configuration 0, no shaping, no smoothing; one or two parameter sets.
- **What it does not write:** SBR at the core's rate, no SBR, other band counts. The conformance streams cover those.
- **Decoding them:** libxaac's test decoder and FDK AAC read every file tried and agree to the rounding of 16 bits from about the ninth unit on (median -88 to -92 dBFS per unit, three rates, both lengths). In the first units they differ by up to -32 dBFS; where a reference exists, libxaac's start is the right one.
- **`libxaac_tool.py`** pins the commit; `make_usac_fixtures.py` already runs the encoder and packs its units into MP4. The new script does the same.

**Proposed files,** each about a second long:

- `xaac-eld-v2-48-512`, `xaac-eld-v2-48-480`, `xaac-eld-v2-44-512`, `xaac-eld-v2-32-480`;
- two derived from the first by changing the configuration's bsDecorrConfig to 1 and 2. Both decoders accept such files and agree as closely as on the original, so all three configurations are covered. The downmix gain can be varied the same way;
- damaged ones: a unit lost in the middle, a cut parameter payload, a reserved bsFreqRes, frames without a configuration;
- one with bsTreeConfig 0, for the refusal.

**A second encoder:** the file of HydrogenAudio's pack has the same configuration bytes as libxaac's at 48 kHz, but looks like FFmpeg's muxer, so Fraunhofer's encoder probably wrote it (**unverified**). The library `fdk_tool.py` builds may write such a file through its own interface; that is worth one attempt.

### Conformance streams

ISO/IEC 14496-26:2024 lists 26 ELD streams with low-delay MPEG Surround (Table 106) and 24 over ER AAC LD (Table 105). **They are public:** not in the 2010 set the repository uses, but in the second edition's on ISO's maintenance portal (`standards.iso.org/iso-iec/14496/-26/ed-2/en`), in `compressedMp4.zip` and `referencesWav.zip`, each with its reference waveform.

- **16 of the 26 are tree 7** and in scope: `ldqmf_1`, `ldqmf_2`, `param_4`, `_5`, `_7`, `_9`, `_12`, `_15`, `_23`, `8_ts`, `15_ts`, `44khz`, `32khz`, `24khz`, `22khz`, `16khz`. They cover every row of [Slots and bands](#slots-and-bands) but the last, and every band count.
- **The other ten** (5151, 5152, 525, smoothing, one ICC, arbitrary downmix, quantization 1 and 2, both shapings) use trees 0 to 2.
- **Tried:** all 16 were fetched by byte range and matched the portal's MD5 list. Against the references:

| Decoder | Result |
| --- | --- |
| libxaac's test decoder | 15 streams within 1 LSB of 16 bits RMS (about -93 dBFS over the stream), same length, no shift |
| FDK AAC | the same 15, but for the first two units of `ldqmf_1` |
| both on `ldqmf_2` | the sinusoids SBR adds have the reference's level and another phase, as 14496-26 7.26.2.3 allows for |

- **Single units differ more:** up to -75 dBFS on four of the streams (`param_12`, `_15`, `_23` and `24khz`), in both decoders. Both are fixed-point; whether a float decoder stays within the bound there is for pull request 2 to show.
- **They also give low-delay SBR its first reference waveforms:** the 2010 set has none for the `er_eld_sbr_*` streams.
- **In the repository:** pinned in `tests/conformance/aac-conformance.json` and fetched by byte range as `usac_conformance.py` does, never committed. The page that offers the file allows this use as for the USAC streams (recorded with them in [lossy-decoders.md](lossy-decoders.md#conformance-material-per-format)); the Customer Licence Agreement it links could not be read (403).

### The comparisons

- **References:** the 16 streams within the float bound of [lossy-decoders.md](lossy-decoders.md); `ldqmf_2` by the level of its tones.
- **Not libxaac for temporal shaping:** its subbands are not the standard's ([above](#temporal-shaping)).
- **libxaac's test decoder** on the encoder-written and derived files, in `crosscheck_aac_pcm.py`.
- **FDK AAC** as a black box on the same files, through `fdk_pcm.c`.
- **FFmpeg** cannot serve: 6.1.1 refuses ELD with low-delay SBR.

## Pull requests

| # | Content | Size (estimate) |
| --- | --- | --- |
| 1 | Parser: the configuration, the frame, the nodes, statistics, series, survey row, findings and descriptions; `UsacMps.Read` with a low-delay mode; the fixtures; the conformance streams as a structure check | 700 lines of code, 500 of tests |
| 2 | Decoder: the filter bank and its table, `SbrQmf` with three banks, the low-delay mode of `UsacMpsDecoder`, the change in `SbrElement` and `FrameDecoder`, delay figures, withheld spans, work cases, decode goldens, cross-checks | 900 lines of code, 600 of tests, two generated tables |
| 3 | Only if decided: the same over ER AAC LD | 250 lines of code, 200 of tests |

- Pull request 1 is useful alone: the report then says what the stream holds, and that Encspect does not apply it.
- No golden of an existing file changes in either, but for ELD extensions that gain a name.

## Decisions

1. **ISO/IEC 23003-2:2018.** (a) Obtain it before pull request 2 merges, and check the code and the prototype table against it. (b) Build from libxaac alone and cite it. **Recommendation: (a), without waiting to start. Done on 2026-12-23:** the design is checked against it ([What the standard changed](#what-the-standard-changed)).
2. **Smoothing and temporal shaping,** which no 2-1-2 stream or encoder uses. **Decided by the lead on 2026-12-23, after the check against the standard:**
   - Smoothing and subband temporal processing are decoded as the standard says, marked unverified, and compared with FDK AAC as a black box on derived files.
   - Guided envelope shaping is decoded only if FDK AAC on a derived file shows which band numbers apply. Otherwise it is refused with a finding.
   - This replaces the first decision, to decode what libxaac and FDK AAC decode alike: libxaac contradicts the standard on subband temporal processing.
3. **The span after a gap.** (a) Through the unit after the first independent frame, and at least 8 units (built as 128 time slots and the smoothing's memory, since raised to 384 slots on the measurement under [As built](#as-built-pull-request-2)). (b) A fixed 4 frames, as USAC. **Recommendation: (a):** with a frame every 20 units (0.43 s at 48 kHz), a fixed span would measure wrong stereo.
4. **The per-byte allowance.** (a) Keep 32,768 until a file needs more. (b) Raise it for AAC to 65,536 now. **Recommendation: (a),** measured in pull request 2; the lowest bit rates are at the limit.
5. **ER AAC LD with low-delay MPEG Surround.** (a) Leave it out and name it in the report. (b) Add it as pull request 3. **Recommendation: (a),** to be brought back by a real file. It needs the other place of the configuration, and 14 public streams with references would check it.
6. **Trees 0 to 2.** (a) Not planned. (b) A later item. **Recommendation: (a),** with the same trigger.

## What cannot be verified

- Smoothing, temporal processing, the header (ancType 1) and split payloads in 2-1-2, against a reference stream: none at hand has them. Smoothing and temporal processing are compared with other decoders on streams written for it ([As built](#as-built-pull-request-2)); guided envelope shaping is refused.
- Which band numbers guided envelope shaping uses without the hybrid bank: the standard does not say.
- Which reading of the frame's two paths on which libxaac and the standard differ a real file needs: none at hand decides it ([As built](#as-built-pull-request-1)).
- Why the sinusoids of `ldqmf_2` have another phase in libxaac and FDK AAC than in the reference.
- The start of a stream against FDK AAC, which differs from ISO's reference in the first units.
- What the pack file's edit list (515 samples) counts, since the source audio is not at hand.
- Whether real files use anything but what the two encoders write.

## As built (pull request 1)

- **Apple's AudioToolbox** (macOS 15.8.3, the three `apple-aacg` fixtures) writes frames that end before SmgData: of their 143 frames (49, 49 and 45), 47 have fewer than 2 bits left after the correlation data, and read as written only that way, each then ending in its last byte with zero padding. The parser takes that as no smoothing and says so (`aac.ld-mps-smoothing-missing`, Info). Its streams have no `bsTempShapeConfig` and no arbitrary downmix, so nothing follows.
- **ISO's conformance streams** wrap the payload in `EXT_DATA_LENGTH` (ISO/IEC 14496-3 4.4.2.7), which the parser reads in ELD.
- **libxaac's two departures** ([What the standard changed](#what-the-standard-changed)): the parser follows the standard, and no file at hand decides between them. Six frames of Apple's files take the first path (a direction bit), and both readings of each end inside the payload in zero bits; no frame of the ISO streams takes either.
- **What libxaac's encoder leaves after a frame:** 15 to 247 bits in every frame of its four files, shown as "Bits After Frame" (the ISO streams leave fewer than 8 zero bits); what they hold could not be told.

## As built (pull request 2)

- **The work** of a unit of 1,024 output samples, dual-rate SBR and the upmix: 22,528 units for the core, 409,600 for SBR and 1,024,000 for the upmix, 1,456,128 together. That is under 32,768 a byte for a unit of 45 bytes or more; the units of libxaac's encoder are 109 to 180 bytes and more. A stream at 16 kbit/s and 48 kHz (43 bytes) is 4 percent over, which matters only past 2^35 units (about 23,000 units, 8 minutes), so the figure stays ([decision 4](#decisions)). `DecoderWorkTests` holds the time per unit.
- **The span after a loss,** measured by decoding the four libxaac files from their 3rd, 6th, 12th, 17th and 25th unit and comparing each unit with the full decode, in percent of the full decode's peak: the difference stays at 30 to 75 until the first frame that codes its parameters across frequency (in these files often earlier than the independent frames, which are every 20 units: units 15, 18 and 19 of `48-512`, for one). From the unit after that frame on it is what the mono core with SBR alone differs by after the same start: under 1, with two units up to 16 where the difference is SBR's. So the independent frame and the unit after it end the upmix's part; the 384 slots are for the tail of the decorrelator, which these comparisons do not show apart.
  - With one unit lost and the noise, the noise filling and SBR's sinusoids left out of both decodes, up to 290 LSB of 16 bits were left after 128 slots, 11 after 256 and 6 after 320.
- **Smoothing** (modes 0 to 3, at 480 and 512, without SBR at 24 kHz and with it): the analyzer and FDK AAC 2.0.2, run as a black box, agree within 1 LSB of 16 bits on the streams without SBR, and on those with SBR as closely as on the streams without smoothing. `eld-mps-smoothing-480` is one of them.
- **Subband temporal processing** (on neither, one and both channels, the same matrix of files): the analyzer follows ISO/IEC 23003-1 6.7 on filter bank subbands, and the other decoders do not. 6.7.2 puts the splitter at subband 5 (lower subbands take the diffuse signal unscaled), 6.7.4 takes the envelopes from subbands 6 to 24 with the band pass and spectral flattening weights of Table 95 (corrigendum 1), and 6.7.6 scales subbands 0 to 8 by the band pass weights too.
  - **Why subbands, not hybrid bands:** the tool follows the Nyquist synthesis (23003-1 Figure 36, 6.7.2), its ranges end at subband 63 where the hybrid bands end at 70, and 23003-2 B.1, 7.14.2.1, 7.14.2.7 and B.3.1 leave out the Nyquist bank without renumbering 6.7.
  - **libxaac** (`ixheaacd_mps_temp_process.c`) keeps the 7 extra bands of the hybrid bank for low delay (splitter at 12, envelopes from 13 to 31): with them put into the analyzer its output is as close to libxaac's as on files without the tool (1.0 and 1.1 LSB RMS against 8.5 and 5.4 on a 512 stream with SBR, 3.0 and 2.7 against 11.1 and 16.8 on a 480 one). FDK AAC changes nothing below subband 11 and differs from both readings.
  - **Unverified against a reference:** ISO/IEC 14496-26's low-delay streams with temporal shaping are over trees 0 to 2 only (Table 106), which the analyzer does not decode. `eld-mps-temporal-shaping-512` is one of the files.
  - **The slot the held envelopes are sampled in** is the one ISO's Extended HE-AAC reference fits, one later than 6.7.4 reads, as in libxaac ([usac.md](usac.md)); the upmix is shared, so ELD follows it.
- **libxaac without SBR** writes the upmix at about a third of the level of the analyzer and FDK AAC, so the files without SBR are not compared with it.
- **libxaac on the encoder's files** differs in the same blocks with or without the upmix: on the 512 files by its 16-bit TNS path (a build with 32-bit TNS agrees within 14 LSB), on the 480 files by a cause that is open.

## Sources read

- **Specifications:** 14496-3:2019 (4.5.2.9.3, 4.5.2.13, 4.6.20.3 to 4.6.20.5, Tables 4.59, 4.66, 4.127, 4.199 to 4.201); 14496-26:2024 (7.26, Tables 102 to 106); 23003-2:2018 (5.4.3, 7.14.2, 8.2, Tables A.21 to A.23, Annex B); 23003-1:2007 (the syntax tables Table B.8 of 23003-2 names, 6.3.3, 6.5 to 6.8, 7.2.4, Table 108), its corrigendum 1 (6.7, Table 95), and the tables of contents of its amendments and other corrigenda. Both parts of 23003 are scans, read on the page images.
- **libxaac** at `2fbadd57`: the decoder's low-delay MPEG Surround, low-delay SBR and filter bank files, and the encoder's MPEG Surround files.
- **Run as black boxes:** libxaac's encoder and test decoder at that commit, FDK AAC 2.0.2's decoder, FFmpeg 6.1.1.
- **Not read:** the source of FDK AAC and FFmpeg, and ISO's reference software and conformance tools.
