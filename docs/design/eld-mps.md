# ELD v2: low-delay MPEG Surround 2-1-2

Status: decided by the lead on 2026-12-23, every recommendation as written ([Decisions](#decisions)) (plan 0.6, "ELD v2's low-delay MPEG Surround"). No code is written. Checked at `main` 8416de6a4 and libxaac `2fbadd57`.

An ELD v2 stream is a mono ER AAC ELD core, usually with low-delay SBR, and a small parameter stream that turns the mono signal into stereo. Encspect decodes the core and SBR today and writes one channel; the parameters are named and skipped.

## In short

- **The specification is not the one the plan names.** Low-delay MPEG Surround is specified in ISO/IEC 23003-2 (SAOC): its Annex B, and 7.14.2 for the filter bank. ISO/IEC 23003-1 and its amendments hold only what both share. We do not have 23003-2 ([decision 1](#decisions)).
- **It can be built and checked without it.** libxaac (Apache 2.0) decodes it, and ISO publishes 16 ELD streams of exactly this configuration with reference waveforms ([Conformance streams](#conformance-streams)). libxaac's test decoder equals 15 of the 16 references to less than 1 LSB of 16 bits RMS.
- **Most of the USAC code is reused:** parameter decoding, matrices, smoothing and mixing. New are one filter bank, one set of decorrelator filters and the band maps; the hybrid filter bank is not used.
- **Low-delay SBR changes too:** in a stream with low-delay MPEG Surround it runs in the new filter bank, not in the one `SbrQmf` has. The output is delayed by 256.5 samples instead of 64.5.
- **Two pull requests:** the parser, then the decoder. A third, small one could add the same tool over ER AAC LD ([decision 5](#decisions)).

## Sources

| Source | What it gives | Have it |
| --- | --- | --- |
| ISO/IEC 14496-3:2019 | where the configuration and the frames sit: 4.6.20.3 and 4.6.20.4 (Tables 4.199 to 4.201), 4.5.2.13, Tables 4.59, 4.66 and 4.127 | yes |
| ISO/IEC 14496-26:2024, 7.26 | the names and ranges of every field, the profile's limits (Table 102), the test streams (Tables 103 to 106), where the core and the upmix meet | yes |
| ISO/IEC 23003-1:2007 | the shared processes: parameter decoding (6.1), matrices (6.5), decorrelators (6.6), subband temporal processing (6.7), guided envelope shaping (6.8), the ancillary fields (Table 108), the codebooks (Annex A) | yes |
| ISO/IEC 23003-2:2018 | the low-delay syntax and decoding (Annex B, Table B.9), the low-delay filter bank (7.14.2), the transport fields (8.2) | **no** |
| libxaac at `2fbadd57` | all of the above as code: `ixheaacd_ld_mps_dec.c`, `ixheaacd_mps_*.c`, `ixheaacd_ld_mps_config.c` | yes |

- **The amendments of 23003-1 do not help:** amendment 1 is conformance, 2 reference software, 3 MPEG Surround for 3D audio, 4 its reference software; the corrigenda correct the base text.
- **What 23003-1 says itself:** a table of the configuration reserves values for 23003-2, and that is all.
- Statements below marked **(libxaac)** rest on that code, on the two decoders' agreement with ISO's references, or both, and would be checked against 23003-2 once we have it.

## Where it sits in the stream

- **Configuration:** ELDSpecificConfig ends with a list of extensions, each with a type and a length (Table 4.199). Type 2 (`ELDEXT_LDSAC`, Table 4.201) holds LDSpatialSpecificConfig.
- **Frames:** each access unit carries an extension payload of type 9 (`EXT_LDSAC_DATA`, Table 4.127) after the core and SBR data: ancType (2 bits), ancStart and ancStop (1 bit each), then bytes (Table 4.66).
  - ancStart and ancStop allow a frame to be split over several payloads. Each file seen has one whole frame in one payload.
  - ancType 0 is a frame, 1 a header and a frame, by analogy with Table 108 of 23003-1.
- **Other places, out of scope:** the backward compatible extension of AudioSpecificConfig and object type 44, which ER AAC LD uses ([decision 5](#decisions)).

**What Encspect reads today**

- `AudioSpecificConfig.EldSpecificConfig` reads each extension's type and length and skips its content.
- `BlockReader.ExtensionPayload` names the payload `EXT_LDSAC_DATA` and shows the rest as "Other Bits".
- The stream is reported as "ER AAC ELD with SBR" with one channel. Nothing says that the upmix is missing.

### The configuration

LDSpatialSpecificConfig for the 2-1-2 tree, in order **(libxaac; the names are those of 14496-26 7.26.1.2.1)**:

| Field | Bits | Values |
| --- | --- | --- |
| bsSamplingFrequencyIndex | 4 | 15: 24 more bits hold the rate |
| bsFrameLength | 5 | time slots less 1 |
| bsFreqRes | 3 | 1 to 7: 23, 15, 12, 9, 7, 5, 4 parameter bands; 0 is not allowed |
| bsTreeConfig | 4 | 7 is 2-1-2 |
| bsQuantMode | 2 | 0 to 2 |
| bsArbitraryDownmix | 1 | |
| bsFixedGainsDMX | 3 | the downmix gain, in steps of 1.5 dB |
| bsTempShapeConfig | 2 | 0 none, 1 subband temporal processing, 2 guided envelope shaping |
| bsDecorrConfig | 2 | 0 to 2 |
| bsEnvQuantMode | 1 | only with bsTempShapeConfig 2 |

- Byte alignment and SpatialExtensionConfig follow. The other trees have further fields (surround and LFE gains, one ICC, matrix mode, 3D audio), which 14496-26 states are absent for tree 7.
- The band counts differ from USAC's (28, 20, 14, 10, 7, 5, 4 for the same codes), so the two must not share a table.

### The frame

LDSpatialFrame **(libxaac)**, compared with USAC's Mps212Data, which `UsacMps.Read` reads:

| Part | Low delay | Against `UsacMps.Read` |
| --- | --- | --- |
| Framing | bsFramingType, then 1 bit for 1 or 2 parameter sets | USAC: 3 bits, only in high-rate mode |
| Slot numbers | 3 bits for 8 slots, 4 for 15 or 16, 5 for 32 | new widths |
| Independence | bsIndependencyFlag in the frame | USAC takes the access unit's |
| Level differences and correlations | the same modes, pairs, strides and codebooks | same, but a two-dimensional codebook always codes a pair in frequency: the bit that chooses the direction is absent |
| Phase differences | none | absent |
| Smoothing | always present | same syntax |
| Temporal shaping | an enable bit where configured, then a flag per channel | no transient steering |
| Arbitrary downmix gains | where configured | new, not decoded |

14496-26 agrees: it lists HuffData2DFreqPair and no counterpart in time.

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

- **Number of bands (libxaac):** 32 for an output rate below 27,713 Hz, 64 below 55,426 Hz, 128 above. The profile stops at 48 kHz (Table 102), so 128 bands are refused.
- **Rule for the decoder:** slots times bands must equal the unit's output length. Anything else is refused, not guessed. SBR at the core's rate with 64 bands (an output rate of 27,713 Hz or more) is refused too: no stream shows how the 32-band SBR would feed it.
- **Downscaled ELD** (14496-3 4.6.20.5) changes nothing: Encspect decodes at the full rate, which the specification allows, and the upmix runs at that rate.

### What is reused

`UsacMpsDecoder` is the starting point. The low-delay form becomes a mode of it, chosen at construction, not a copy.

| Process | Status | Detail |
| --- | --- | --- |
| Parameter decoding (`FrameDecode`, `DecodeKind`) | identical | without phase differences |
| Mapping to processing bands (`MapKind`) | parameter change | maps for 23, 15, 12, 9, 7, 5 and 4 bands onto the plain filter bank bands; 23 processing bands instead of 28 |
| Matrices (`BuildMatrices`) | parameter change | bsQuantMode 1 and 2 are refused at first ([Scope](#scope)) |
| Smoothing (`MapSmoothing`, `Smooth`) | identical | the same time constants, in slots |
| Interpolation over slots (`InterpolateMatrices`) | identical | 8, 15 or 16 slots |
| Hybrid filter bank (`HybridAnalysis`) | not used | the subbands go straight to the matrices, so the six slots of delay in `SbrElement.Regroup` do not apply |
| Decorrelator (`Decorrelate`, `DecorrelatorFilter`) | new data | below |
| Energy adjustment (`EnergyAdjustment`) | parameter change | over the 23-band map |
| Mixing (`Mix`) | identical | no residual |
| Subband temporal processing (`TemporalProcess`) | parameter change | band offsets without the hybrid split; unverified |
| Guided envelope shaping (`Shape`) | parameter change | as above |
| Synthesis (`Synthesize`) | new | the low-delay filter bank below, 64 or 32 bands |
| Transient steering, phase, high-rate mode, residual | not in the syntax or refused | a residual exists only as an extension the profile forbids (14496-26 7.26.1.2.2) |

**The decorrelator (libxaac).** It is the USAC structure, a delay and an all-pass filter per band, with other figures:

- Delays of 8, 7, 2 and 1 slots for its four frequency regions (USAC: 11, 10, 5 and 2).
- Filter orders 15, 6 and 3 with their own coefficients. The first region is never used. The state per band grows from 11 to 15 values.
- The regions start at bands 0, 15, 24 and 65 for bsDecorrConfig 0, at 0, 50 and 65 for 1, and at 0, 15 and 65 for 2.

### The filter bank

This is the one new signal processing part. It is a complex modulated bank as in low-delay SBR (`SbrQmf` with `lowDelay`), with **another prototype** of 640 coefficients.

- **It is not Table 4.A.90** of 14496-3 (`EldTableData.Cldfb`): the two prototypes correlate at 0.15.
- **Source:** libxaac's `ixheaacd_ldmps_polyphase_filter_coeff`, whose 1,280 values are the same 640 twice. 23003-2 7.14.2 is the specification.
- **Checked** in a script with an analysis and synthesis of its own:
  - with the sign changed in every second block of 128 coefficients, analysis and synthesis rebuild a band-limited signal at 71 dB;
  - the 32-band window is the mean of neighboring pairs, as for low-delay SBR (libxaac's own 32-band table equals it to 3 x 10^-8);
  - the same script gives the delays of the existing bank that [aac.md](../formats/aac.md#sbr-delay) states, so it measures correctly.
- **Modulation phase:** analysis and synthesis phases must add up to the prototype's delay, and how they are shared is free. 14496-26 7.26.2.3 says the same: the phase factors may vary between implementations. The choice only shows in the sinusoids SBR adds. We take libxaac's.

**In the code:** `SbrQmf` takes the bank as a parameter with three values (standard, low-delay SBR, low-delay MPEG Surround) in place of the `lowDelay` flag. The table goes into a generated file, written by a script from libxaac with its notice in [THIRD-PARTY-NOTICES.md](../../THIRD-PARTY-NOTICES.md), and is compared with 23003-2 once we have it.

### Low-delay SBR under the upmix

- **Which bank:** 14496-3 4.6.20.4 sets useLDQMFTimeAlignment when an ELD stream has low-delay MPEG Surround: SBR should then use the filter bank of 23003-2. The alternative it gives, delaying the core by 96 samples (48 at twice the rate) before SBR, keeps the old bank and is not what the references hold.
- **Not derived:** that delay is 96 samples at the output rate in both modes, while the two banks' delays differ by 192 at twice the core's rate and by 96 at the core's rate. It does not matter for the decoder, which uses the new bank.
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

**Rule** ([decision 3](#decisions)): withhold through the unit after the first independent frame, and at least 8 units. `UsacMpsDecoder.CodesAcrossFrequency` already tells an independent frame, including one that says so only by its coding modes. The pull request repeats the measurement on the analyzer's own decoder, as USAC's did.

- **A failed checksum** ([damaged-units.md](damaged-units.md)): of the ELD payloads only SBR data can carry a CRC. The unit is decoded and withheld, and the span after it is the same.
- **A unit whose upmix data is missing or broken** while the core is fine: the core is decoded, the last matrices are held, and the unit is withheld as after a gap.

## Work, memory and determinism

- **Work:** 400 units per output sample for the mono SBR and 500 per sample of each output channel for the upmix (`MpsUnits`), about 1.4 million for a unit of 1,024 samples. **Estimate:** the low-delay form should cost less, since it has no hybrid bank and no phase; `DecoderWorkTests` decides.
- **Per-byte allowance:** AAC declares 32,768 units a byte. A unit of 64 bytes (16 kbit/s at 32 kHz, 24 at 48) needs about 23,000, one of 43 bytes (16 kbit/s at 48 kHz) about 34,000, which is over. The decoder's pull request measures it and raises the figure if a file in reach needs it ([decision 4](#decisions)).
- **Memory:** about 100 KB per stream, as for USAC's upmix (**estimate**).
- **Determinism:** the rules for lossy decoders apply unchanged. The new modulation tables come from `DetMath`, and states are flushed at the start of each unit.

## Scope

**Decoded:** tree 7 over a mono ELD core at epConfig 0, with the bands and slots above, all seven band counts, all three decorrelator configurations, one or two parameter sets, smoothing and both kinds of temporal shaping.

**Not decoded:**

| Case | Why |
| --- | --- |
| Trees 0 to 6 (5.1 from one or two channels) | other matrices and up to five decorrelators; the plan item is 2-1-2 |
| Arbitrary downmix gains, residuals, bsQuantMode 1 and 2 | no 2-1-2 stream has them |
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

**A second encoder:** the file of Hydrogenaudio's pack has the same configuration bytes as libxaac's at 48 kHz, but looks like FFmpeg's muxer, so Fraunhofer's encoder probably wrote it (**unverified**). The library `fdk_tool.py` builds may write such a file through its own interface; that is worth one attempt.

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
- **In the repository:** pinned in `tests/conformance/aac-conformance.json` and fetched by byte range as `usac_conformance.py` does, never committed. ISO's license on the new portal is to be read first; the one of the older site is recorded in [lossy-decoders.md](lossy-decoders.md#conformance-material-per-format).

### The comparisons

- **References:** the 16 streams within the float bound of [lossy-decoders.md](lossy-decoders.md); `ldqmf_2` by the level of its tones.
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

1. **ISO/IEC 23003-2:2018.** (a) Obtain it before pull request 2 merges, and check the code and the prototype table against it. (b) Build from libxaac alone and cite it. **Recommendation: (a), without waiting to start:** the references already show that libxaac's process is right for everything the 16 streams use. The specification is needed for what they do not use (smoothing, shaping, split payloads) and for citations.
2. **Smoothing and temporal shaping,** which no 2-1-2 stream or encoder uses. (a) Decode them, marked unverified, once a derived file decodes alike in libxaac and FDK AAC. (b) Refuse them. **Recommendation: (a),** and (b) for any of them where the two disagree. libxaac measures the energies for subband temporal processing from the eighth subband up, an offset that fits the hybrid bank, so it may be wrong here.
3. **The span after a gap.** (a) Through the unit after the first independent frame, and at least 8 units. (b) A fixed 4 frames, as USAC. **Recommendation: (a):** with a frame every 20 units (0.43 s at 48 kHz), a fixed span would measure wrong stereo.
4. **The per-byte allowance.** (a) Keep 32,768 until a file needs more. (b) Raise it for AAC to 65,536 now. **Recommendation: (a),** measured in pull request 2; the lowest bit rates are at the limit.
5. **ER AAC LD with low-delay MPEG Surround.** (a) Leave it out and name it in the report. (b) Add it as pull request 3. **Recommendation: (a),** to be brought back by a real file. It needs the other place of the configuration, and 14 public streams with references would check it.
6. **Trees 0 to 2.** (a) Not planned. (b) A later item. **Recommendation: (a),** with the same trigger.

## What cannot be verified

- Every field and process against 23003-2, until decision 1.
- Smoothing, both shapings and split payloads in 2-1-2, against a reference.
- The start of a stream against FDK AAC, which differs from ISO's reference in the first units.
- What the pack file's edit list (515 samples) counts, since the source audio is not at hand.
- Whether real files use anything but what the two encoders write.

## Sources read

- **Specifications:** 14496-3:2019 (4.5.2.9.3, 4.5.2.13, 4.6.20.3 to 4.6.20.5, Tables 4.59, 4.66, 4.127, 4.199 to 4.201); 14496-26:2024 (7.26, Tables 102 to 106); 23003-1:2007 (clause 6 by its headings, 7.2.4, Table 108) and the tables of contents of its amendments and corrigenda.
- **libxaac** at `2fbadd57`: the decoder's low-delay MPEG Surround, low-delay SBR and filter bank files, and the encoder's MPEG Surround files.
- **Run as black boxes:** libxaac's encoder and test decoder at that commit, FDK AAC 2.0.2's decoder, FFmpeg 6.1.1.
- **Not read:** the source of FDK AAC and FFmpeg, and ISO's reference software and conformance tools.
