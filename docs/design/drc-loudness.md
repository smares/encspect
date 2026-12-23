# DRC and loudness: the design of the last part of plan 0.5 item 4

Status: approved by the lead on 2026-12-09 with every recommendation of its Decisions section (1 to 11); pull requests 1 (AC-3, E-AC-3, DTS) and 2 (the MPEG-D DRC reader with USAC) are built, pull request 3 (AAC) is built (#500, #507). It designs the "DRC and loudness" part of item 4 of [plan.md](../plan.md#05-aac-and-wma): stated figures, never applied, with the "DRC Gain" series for USAC, AC-3 and AAC, and for AAC MPEG4_ancillary_data in the data stream element (the lead, 2026-12-07). It replaces pull request 6 of [usac.md](usac.md#the-pull-requests) and builds the two survey rows queued with it ([coding-graphs.md](coding-graphs.md#the-survey)). The [decisions](#decisions) are the lead's. Claims no source read here confirms are marked **unverified**, figures worked out rather than measured **estimate**, and a choice with no precedent in the parsers **no precedent**.

## In short

- **Read, typed and shown, never applied:** what USAC (MPEG-D DRC), AAC (dynamic_range_info, MPEG4_ancillary_data, in-stream MPEG-D DRC) and AC-3 and E-AC-3 (dialnorm, dynrng, compr) state about gain and loudness. The decoders keep the coded samples (decision 9 of [lossy-decoders.md](lossy-decoders.md#decisions)).
- **Two series, one name per concept in every format:** "DRC Gain" (the light, default control: dynrng, dynamic_range_info, uniDrcGain) and "Compression Gain" (the heavy compression of AC-3's compr and AAC's compression_value), each in dB per unit, the unit's lowest gain ([decisions 2 and 3](#decisions)).
- **Stated loudness and peaks** from loudnessInfoSet become typed nodes and statistics in LUFS, dBFS and dBTP; the cross-format record of stated values stays with 0.6's "Stated gain and loudness" ([The line to 0.6 and to measurements](#the-line-to-06-and-to-measurements)).
- **Three pull requests:** AC-3 and E-AC-3 (with DTS's RANGE, decision 9), then the MPEG-D DRC reader with USAC, then AAC.
- **Sources:** ISO/IEC 23003-4:2025, 14496-3:2019 and 23003-3:2020 (private copies, cited by clause and table only); ATSC A/52:2018; ETSI TS 101 154 V2.7.1 and TS 102 114 V1.6.1; libxaac (Apache 2.0, commit `2fbadd57`) for the MPEG-D DRC reader's structure. FFmpeg, MediaInfo and libxaac's test decoder are black boxes. No FFmpeg, FDK, mpg123, libmad or minimp3 source is read.

## What each format stores, and what the parsers read today

As of origin/main `607d4d6b`.

### USAC: MPEG-D DRC

- **Where** (ISO/IEC 23003-4:2025 Annex C.5, Tables C.3 and C.4): uniDrcConfig in the UsacExtElementConfig of an extension element of type 4 (`ID_EXT_ELE_UNI_DRC`), uniDrcGain in that element's payload each access unit, loudnessInfoSet in the configuration extension of type 2 (`ID_CONFIG_EXT_LOUDNESS_INFO`).
- **uniDrcConfig** (Table 57): the sample rate, downmix instructions, DRC coefficients (gain sets, their coding profile, gain sequences per band) and DRC instructions (each DRC set with its effect bits of Table A.46, the downmix it applies to, its channel groups), and an extension.
- **loudnessInfoSet** (Tables 58 to 60): album and track loudnessInfo entries, each with the DRC set and downmix it describes (drcSetId, downmixId; 6.1.2.5), sample peak and true peak (Tables A.47, A.48: 20 − u/32 dB, 0 undefined) and measurements, each a methodDefinition (Table A.50: program loudness, anchor loudness, maximum of the loudness range, maximum momentary, maximum short-term, loudness range, mixing level, room type, short-term), its value (Table A.49), the measurement system (Table A.51: EBU R 128, ITU-R BS.1770-4 and others; 7 to 11 "reserved, not permitted") and reliability (Table A.52).
- **uniDrcGain** (Tables 55, 56, 77, Annex A Tables A.1 to A.5): per gain sequence the nodes of one frame, each a gain in steps of 1/8 dB with its time; none for gainCodingProfile 3 (constant gains).
- **Read today:** loudnessInfoSet is skipped by length and peeked at (43 bits) for exhale's layout (`AudioSpecificConfig.IsSingleLoudnessMeasurement`, used by `AacEncoder`); uniDrcConfig is skipped by length; the DRC element's payload is shown as "Payload" bytes (`BlockReader.Usac.cs`).

### AAC: three carriers

- **dynamic_range_info** in a fill element's EXT_DYNAMIC_RANGE payload (ISO/IEC 14496-3:2019 4.4.2.7, 4.5.2.7; Tables 4.108, 4.109): the program element it applies to, excluded channels, up to 16 bands each with a gain in 0.25 dB steps (±31.75 dB) for the current frame only, and prog_ref_level (0.25 dB steps below full scale). **Read today in full** (`BlockReader.Elements.cs`, `DynamicRange()`), but its values are text ("+/-x.xx dB") and its tally `DynamicRangeBands` is never reported.
- **MPEG4_ancillary_data** in a data stream element (Table 4.12, semantics 4.5.2.14; the same fields as ETSI TS 101 154 V2.7.1 Annex C.5 without the extension): ancillary_data_sync (0xBC), bs_info (mpeg_audio_type, dolby_surround_mode, drc_presentation_mode, stereo_downmix_mode), status bits, the center and surround mix levels (Table 4.136), the compression value (4.5.2.14.2.5: 48.164 − 6.0206·X − 0.4014·Y dB, "heavy compression"), coarse and fine grain timecodes, and the extension (ext downmix levels, global gains of ±15.75 dB in 0.25 dB steps, the LFE level of Table 4.137, ancillary_data_sync2 0xBD and the 7.1 and 22.2 levels of Tables 4.138, 4.139). Values persist until sent again (4.5.2.14.2.7, Table 4.141; TS 101 154 C.5.2.8, Table C.31 for the defaults). **Read today:** the DSE's bytes only (`DataStream()`, node "Data"); nothing identifies the structure.
- **In-stream MPEG-D DRC:** uniDrc() (ISO/IEC 23003-4 Table 54: uniDrcConfig, loudnessInfoSet and uniDrcGain together) in a fill element's EXT_UNI_DRC payload (14496-3 Table 4.127 type 0100, 4.5.2.16; 23003-4 C.2). **Read today:** not named; `AacTables.ExtensionTypeName` calls types 4 and 15 "reserved", from the 2009 edition (the 2019 Table 4.127 defines 4 as EXT_UNI_DRC and 15 as EXT_SAOC_DE_DATA).
- **Which carrier applies** (4.5.2.14.2.6, Table 4.140; 4.5.2.16, Tables 4.142, 4.143): drc_presentation_mode and drcLocation choose between dynamic_range_info, compression_value and uniDrc; mode 1 requires both dynamic_range_info and compression_value.

### AC-3 and E-AC-3

- **dialnorm** (A/52 5.4.2.8, 7.6; dialnorm2 for 1+1, 5.4.2.16), **compr** (5.4.2.9, 5.4.2.10, 7.7.2: heavy compression, ±48 dB, once per frame; compr2) and **dynrng** (5.4.3.3, 5.4.3.4, 7.7.1: ±24 dB, applied by default, persisting from the previous block of the frame, 0 dB where block 0 has none; dynrng2): **read today** with typed values in dB (`FrameSyntax.cs`, `FrameSyntax.Blocks.cs`, `Ac3Names`, `Tables`), counted in "Dialogue Normalization", "Frames With Compression Gain" and "Blocks With Dynamic Range Gain"; `ac-3.dialnorm-reserved` exists. No series ([ac3.md](../formats/ac3.md): "Not graphed: ... dynamic range gain").
- **Programs of more than 5.1 channels** (Annex E 3.8.5): only the last dependent substream may carry compr and dynrng, which then apply to the whole program; compre is 1 there and 0 in every other dependent substream. **Not checked today.**
- **Mixing metadata** (center, surround and LFE mix levels, program scale, Annex D's Lt/Rt and Lo/Ro levels, E-AC-3's premix compression word): read; no change here.
- **EMDF payloads** 1 (program loudness) and 4 (DRC for portable devices) of ETSI TS 102 366 Annex H: named, not read; with 0.6 ([decision 9](#decisions)).

### Formats with the same concept, kept out unless decided

- **DTS:** RANGE, the dynamic range coefficient per subframe (ETSI TS 102 114 5.5.1, D.4: 8 bits, -31.75 to +32.00 dB in 0.25 dB steps), is read by `SubframeWalker` and not kept; dialnorm is read; the extension substream's nuDRCCode (7.5.3.3) is named. The shared-concept rule asks for "DRC Gain" here too ([decision 9](#decisions)).
- **WMA Professional:** "Dynamic Range Gain" is read as a raw integer; no source at hand maps it to dB, so it gets no series, and [asf-wma.md](../formats/asf-wma.md) says so under what is not covered. Its statistic "Frames with a Dynamic Range Gain" is renamed to the AC-3 wording ("Frames With Dynamic Range Gain") in the AC-3 pull request (one concept, one name; Title Case).
- **Stated loudness of other formats** (the LAME tag's ReplayGain, Musepack, WAV `bext`, MP4 iTunNORM and `ludt`, the tags): 0.6's "Stated gain and loudness" ([planned.md](../formats/planned.md#stated-gain-and-loudness)).
- **MPEG-H 3D Audio** carries MPEG-D DRC too (23003-4 C.6): with the MPEG-H parser (item 11), which reuses this reader.

## What is reported

### Nodes

- Every field a node with a typed value in its unit and a description citing its clause; the AAC values that are text today ("+/-x.xx dB", prog_ref_level's "{n} (x dB)") become `NodeValue.Decimal` in dB. Names follow the field across formats: "Center Mix Level", "Surround Mix Level", "LFE Mix Level" and "Dolby Surround Mode" as AC-3's; "Compression Gain" for compr and compression_value; "Program Reference Level" for prog_ref_level.
- MPEG-D DRC: the configuration and loudness set as trees under their extension (each DRC set with its effects named, each loudnessInfo with its measurements in their unit); each uniDrcGain under its extension element, a node per gain sequence with its node gains.
- MPEG4_ancillary_data under its DSE, replacing "Data" when it is recognized: sync 0xBC, mpeg_audio_type '11', and the lengths its status bits give fit in the DSE's count; otherwise the bytes stay as today, with no finding. Timecodes shown as hours, minutes, seconds and frames per TS 101 154 C.4.2.13 and C.4.2.14 (the form of AC-3's time codes, A/52 5.4.2.27, 5.4.2.28), only when their 2-bit flag is "10" (decision 8).

### Series

| Name | Formats and field | One point per | Value | Unit, axis |
| --- | --- | --- | --- | --- |
| "DRC Gain" | USAC uniDrcGain; AAC dynamic_range_info and EXT_UNI_DRC; AC-3 and E-AC-3 dynrng (dynrng2); DTS RANGE, the Rev2 auxiliary values that replace it, nuDRCCode and revision 2 codes (decision 9, [stated-gain.md](stated-gain.md)) | unit that carries the field: the access unit, the AAC raw data block, the AC-3 program frame, the DTS frame | the lowest gain the unit states over its bands, sequences, blocks and channels | dB, the format's unit axis |
| "Compression Gain" | AC-3 and E-AC-3 compr (compr2); AAC compression_value | unit that sends it | the stated gain | dB, the same axis |

- **Stated, not applied:** the description says the gain is what the stream states for a decoder that applies it, here not applied, and that a lower value is more attenuation. No point is interpolated or smoothed.
- **Units without the field** have no point (decision 4). Within an AC-3 frame, a block without dynrng takes the previous block's (7.7.1.2) and block 0 0 dB, as A/52 states.
- **A program with dependent substreams** (more than 5.1 channels) takes its words from the last dependent substream only, and has no point where it carries none: Annex E 3.8.5 has a decoder of the complete mix ignore the compr and dynrng words of independent substream 0 and use those of the dependent substream. The independent substream's words are not a fallback (changed in review, 2026-12-09, by the lead).
- **Exact values:** every gain is an integer count of the specification's step (1/8 dB, 0.25 dB, A/52's tables in hundredths, compression_value in ten-thousandths of a dB), so the series are identical on every platform without the float rules.
- **Memory:** 8 bytes per point per series, as the queued survey rows give (**estimate** of the cost: under one percent of a stream's walk).

### Statistics

- **USAC and AAC with MPEG-D DRC** (as [usac.md](usac.md#figures-and-coding-graphs) named them): "Loudness (Stated)" with the program loudness, anchor loudness, loudness range, sample peak and true peak of each loudnessInfo (track or album, its DRC set and downmix, its measurement system), and "DRC Sets" with each set's effects; "Units With DRC Gain".
- **AAC:** "Frames With Dynamic Range Gain" (dynamic_range_info, as WMA Pro's renamed statistic), "Program Reference Level" (distinct values), and from MPEG4_ancillary_data "Compression Gain" (frames and distinct values), "DRC Presentation Mode", the mix levels (distinct values).
- **AC-3:** unchanged.

### Units

- Loudness in **LUFS**, the project's name for BS.1770 loudness ([loudness.md](../../src/Encspect.Host/Topics/loudness.md)), with the description saying 23003-4 writes LKFS (decision 6); sample peak in **dBFS**, true peak in **dBTP**, loudness range in **LU**, gains in **dB**. AC-3's dialnorm keeps dB as today.

### Findings (what the syntax forbids)

- **USAC and MPEG-D DRC:** a uniDrcGain that reads past its payload or leaves bits; a measurementSystem of 7 to 11; a reserved methodDefinition; reserved drcSetEffect bits, or a ducking effect with other bits set (Table A.46); uniDrcConfig without loudnessInfoSet (6.11.1); in AAC, a uniDrcGain that cannot be read because no uniDrcConfig came before it.
- **MPEG4_ancillary_data:** (mpeg_audio_type other than '11' is no finding, because the structure is recognized only with it, as the AAC pull request built it); reserved dolby_surround_mode or drc_presentation_mode; dolby_surround_mode other than '00' in a stream of other than two channels; a mix level value other than 000 while its _on bit is 0; compression_value other than 0 while compression_on is 0; ancillary_data_sync2 other than 0xBD; a DSE tag other than that of the first audio element it applies to (4.5.2.14.1.2); drc_presentation_mode 1 in a frame without both dynamic_range_info and compression_value (4.5.2.14.2.6).
- **dynamic_range_info:** drc_interpolation_scheme 9 to 15 (reserved, Table 4.108).
- **E-AC-3:** compr or dynrng in a dependent substream other than the last of its program, or compre that does not mark the last (Annex E 3.8.5, built as `ac-3.last-dependent-compre-clear`: the last dependent substream must set compre to 1, and the hand-built fixtures' builder writes it with 0 dB, as the lead decided in review, 2026-12-09).
- Each finding gets its code in the pull request and a line in the format's doc; the corrupt-file tests cover each.

### Descriptions and articles

- **New `mpeg-d-drc`:** DRC sets and effects, gain sequences, loudnessInfo with its measurement systems, where USAC and AAC carry it, stated and never applied.
- **New `aac-ancillary-data`:** MPEG4_ancillary_data, its DVB origin, persistence, the compression value against dynamic_range_info.
- **Updated:** `aac-dynamic-range-control` (the carriers and drc_presentation_mode), `dialogue-normalization` (stated, not applied; the measured loudness is another figure), `usac` (the DRC element). Each says "written by the file's creator, not checked here" ([spectral-analysis.md](spectral-analysis.md#descriptions-topics-and-articles)).

## The line to 0.6 and to measurements

- **This item** reads every field, types it, and builds the statistics and the two series. Nothing is applied: no gain, no normalization, no downmix; the decoders' PCM and the measurements do not change.
- **0.6's "Stated gain and loudness"** builds the one record of stated values across formats (value, unit, reference level, track or album, source field) and its CSV and GUI place; it takes this item's nodes as its sources for USAC, AAC, AC-3 and DTS, and adds ISO BMFF's `ludt`, which 23003-4 6.11.1 puts before in-stream values.
- **Measured loudness** ([spectral-analysis.md](spectral-analysis.md#loudness-and-loudness-range)) stays its own figure. No text compares a stated loudness or gain with a measured one or draws a word from a difference.

## Sources

| Format | Specification (clause, table) | Code reference | Cross-checks (black box) |
| --- | --- | --- | --- |
| MPEG-D DRC (USAC, AAC) | ISO/IEC 23003-4:2025, 6.1, 6.10 to 6.12, Tables 54 to 60, 77, Annex A, Annex C.2 and C.5 | libxaac `decoder/drc_src` (`impd_drc_static_payload.c`, `impd_drc_dynamic_payload.c`) | libxaac's test decoder traced (as `usac_trace.py` does) for the parsed gains; MediaInfo v26.01 (loudness info count, sample peak, program loudness) |
| USAC carriage | ISO/IEC 23003-3:2020 with Amd 1 and 2 (Table 78, configuration extensions) | as above | as above |
| AAC | ISO/IEC 14496-3:2019, Tables 4.11, 4.12, 4.59, 4.108, 4.109, 4.127, 4.132 to 4.143; 4.5.2.7, 4.5.2.14, 4.5.2.16; ETSI TS 101 154 V2.7.1 Annex C.4.2.13, C.4.2.14, C.5 | libxaac `ixheaacd_read_data_stream_element`, `ixheaacd_read_fill_element` | libxaac's test decoder traced for dynamic_range_info and the ancillary fields to the timecodes; MediaInfo where it reports them (**unverified**) |
| AC-3, E-AC-3 | ATSC A/52:2018 5.4.2, 5.4.3, 7.6, 7.7, Annex E 3.8.5 | none needed | FFmpeg 6.1.1 decoding with `-drc_scale 0` (as `crosscheck_ac3_pcm.py` does) and `1`: the ratio per block gives the gain it applied to independent substream 0 (**unverified** that it recovers the gain exactly); MediaInfo's dynrng and compr figures |
| DTS | ETSI TS 102 114 V1.6.1 5.5.1, D.4 | none needed | FFmpeg as above if its DTS decoder applies RANGE (**unverified**) |

- ISO texts are private copies; the doc and code cite clause and table only. TS 101 154 is pinned in `downloads.py` in the AAC pull request.
- **Not read:** FFmpeg, FDK AAC, mpg123, libmad or minimp3 source, or any other LGPL, GPL or FDK code; ISO's reference software.

## Fixtures

### Committed, with the fields

- **USAC loudnessInfoSet:** the exhale files (`exhale*.m4a`), the libxaac encoder files (`xaac-*`) and `mp4/xhe-aac-*`. **No committed file has a USAC DRC element.**
- **AAC:** the hand-built `aac/adts/fill-and-data` and `fill-sbr-with-other-payload` carry EXT_DYNAMIC_RANGE; the Winamp CT aacPlus files and `mp4/sample-outside-mdat` carry DSEs, which the AAC pull request checks are not MPEG4_ancillary_data (the false-positive guard). Encoder-written dynamic_range_info: `aac/faac-3.0-drc` (`--drc music`, program reference level -23.00 dB, dynamic range values of -0.50 to -2.00 dB) and `aac/faac-3.0-drc-adts` (`--drc film --drc-ref-level -18`, +0.00 dB in all 66 frames), which the parser reads today and the typed values, the "DRC Gain" series and the statistics of pull request 3 are held to.
- **AC-3:** hand-built `ac3-signal-compr`, `-switch`, `eac3-signal-compr`, `-switch`, `bsi-fields` (compr, dynrng, dialnorm −24), `eac3-dependent-blocks` (dynrng in a dependent substream), `reserved-values`; `external-ffmpeg-annex-d-5.1` (dialnorm −24); `sample-kit/external-ms-ac3-44k-mono-64k` (compr in every frame).

### New

- **USAC with a DRC element:** libxaac's encoder with `-drc:1` and its configuration file (`README_enc_drc.md`; USAC only), one stereo and one mono file in `make_usac_fixtures.py`.
- **AC-3 with dynrng from an encoder:** Aften with `-dynrng` (0 to 4: film light, film standard, music light, music standard, speech) and `-dnorm`; a probe with `-dynrng 1 -dnorm 24` gave dynrng in every block and dialnorm −24. One or two profiles in `make_external_ac3_fixtures.py`. FFmpeg's AC-3 encoder writes no DRC.
- **AAC:** hand-built in `aac_block_fixtures.py`: dynamic_range_info with bands, excluded channels and a reserved interpolation scheme; DSEs with MPEG4_ancillary_data (each status bit, the extension, the forbidden values); EXT_UNI_DRC with a uniDrc() built by the test builder of the reader. FAAC 3.0 writes the first (the `faac-3.0-drc*` fixtures above); no encoder the repository drives is known to write the other two (**unverified** for FDK through FFmpeg's `libfdk_aac`, which is not installed here).
- **E-AC-3:** a hand-built program of more than 5.1 channels with dynrng in a dependent substream that is not the last.
- **Conformance, downloaded, never committed:** the USAC `Ext_2_c1_*` streams with DRC and loudness normalization (already in the manifest); the AAC sequences of ISO/IEC 14496-26:2024 Table 26 marked for dynamic range control that the manifest lacks (am05, al14, al16, al20, al21, al22; am04 and am06 are in it); as built: `al14_44`, `al16_44` and `am05_44` are added (`am05_44` without a comparison: its coupling channel element is not applied); `er_al20` and `er_al22` are not in ISO's public set, and `er_al21_44_ep0` holds no dynamic_range_info and no data stream element, so none of the streams looked at holds MPEG4_ancillary_data. The 23003-4 conformance ZIP (298 MB) is not opened ([decision 10](#decisions)).

## Checks

- Goldens of every file above; description, finding-coverage and corrupt-file tests (truncated payloads, forbidden values).
- Unit tests of the MPEG-D DRC reader against libxaac's trace of the same streams: every DRC set, loudnessInfo and node gain equal.
- dynamic_range_info and the ancillary reader against libxaac's AAC readers, instrumented with trace lines of their own (`scripts/fixtures/crosscheck_aac_drc_trace.py`, in CI; [development](../development.md)): per block, every field libxaac keeps or reads, the timecodes as bits; libxaac reads no extension, and its decoder stops early on some files, which the script pins. EXT_UNI_DRC has no libxaac side for AAC (checked on `drc-uni-drc`: libxaac's DRC trace prints nothing for it). `drc-dynamic-range-info` and `drc-ancillary-data` are also left out of the libxaac PCM comparison (the cross-check names the triggers).
- AC-3: the FFmpeg ratio check on the Aften files, if it recovers the gains; MediaInfo's averages and extremes otherwise.
- `DecoderDeterminismTests` unchanged: decoding does not change.

## The pull requests

Each brings its fixtures, goldens, articles, the format docs and the survey rows, with an independent review.

1. **AC-3 and E-AC-3** (smallest: every field is read): "DRC Gain" and "Compression Gain" per program frame, the Annex E 3.8.5 finding, the Aften fixtures, WMA Pro's statistic renamed, and DTS's "DRC Gain" from RANGE if decision 9 says so. Survey: the AC-3 row "DRC Gain over time" built, a "Compression Gain over time" row added, the DTS row added.
2. **The MPEG-D DRC reader with USAC:** uniDrcConfig, loudnessInfoSet and uniDrcGain read in full (in `Encspect.Formats.Aac`, decision 5), the exhale peek replaced by the reader, the statistics, "DRC Gain", `mpeg-d-drc`, the libxaac DRC fixtures, the trace check. Survey: the USAC row's "DRC Gain" built.
3. **AAC:** typed dynamic_range_info values, EXT_UNI_DRC with the reader of 2, MPEG4_ancillary_data in the DSE, "DRC Gain" and "Compression Gain", types 4 and 15 named, the hand-built fixtures, the conformance additions, `aac-ancillary-data`. Survey: the AAC row "DRC Gain over time" built and "Compression Gain over time" added.

**Corrections the pull requests make:** `AacTables.ExtensionTypeName` cites the 2019 Table 4.127 and drops the FDK header it names; `AudioSpecificConfig`'s comment on the loudness peek cites 23003-4:2025 Tables 58 and 59 instead of FFmpeg's functions; [usac.md](usac.md)'s pull request 6 points here.

## Decisions

Approved by the lead, 2026-12-09, with every recommendation. Chosen options:

1. (a) AC-3, then USAC, then AAC.
2. (a) Two series: "DRC Gain" and "Compression Gain".
3. (a) The unit's lowest gain over its bands, gain sequences, DRC sets, blocks and channels.
4. (a) No point.
5. (a) In `Encspect.Formats.Aac`, moved to `Core.Abstractions` when the MPEG-H parser needs it.
6. (a) LUFS, with the description saying the specification writes LKFS.
7. (a) Read the extension block when its status bit is 1, and sync2 with what follows only when the DSE has bytes left.
8. (a) Hours, minutes, seconds and frames.
9. (a) DTS's RANGE as "DRC Gain" in pull request 1; WMA Pro not covered; E-AC-3's EMDF payloads with 0.6.
10. (a) Open the conformance ZIP in pull request 2, if its license allows the use.
11. (a) "DRC Gain" for the series; nodes and statistics keep their specifications' field names.

The options below stay as the record of what was weighed.

1. **The order of the pull requests.**
   - (a) AC-3, then USAC, then AAC.
   - (b) USAC first, as [usac.md](usac.md) planned it, then AAC, then AC-3.
   - **Recommended: (a).** AC-3 fixes the series' shape on fields already read, at the cost of one small pull request; AAC needs the reader that USAC brings.
2. **Light and heavy gains.**
   - (a) Two series: "DRC Gain" and "Compression Gain".
   - (b) One "DRC Gain", the lowest of both, as the queued AC-3 row says.
   - **Recommended: (a).** A/52 7.7.2 and TS 101 154 C.5.2.5.2 make the heavy gain an alternative a decoder uses instead, not on top; one series would mix two settings. The name "Compression Gain" is AC-3's node name already.
3. **One point per unit.**
   - (a) The unit's lowest gain over its bands, gain sequences, DRC sets, blocks and channels.
   - (b) One series per DRC set (USAC) or per channel.
   - **Recommended: (a)**, as the survey rows queued it; the trees hold the rest.
4. **Units without the field.**
   - (a) No point.
   - (b) The specification's default (0 dB for AC-3 and dynamic_range_info, the last value for compression_value).
   - **Recommended: (a)** across units; within an AC-3 frame A/52's persistence applies, since the frame carries the field.
5. **Where the MPEG-D DRC reader lives.**
   - (a) In `Encspect.Formats.Aac`, moved to `Core.Abstractions` when the MPEG-H parser needs it.
   - (b) In `Core.Abstractions` now.
   - **Recommended: (a)**; one project uses it until item 11.
6. **The loudness unit.**
   - (a) LUFS, the project's name, with the description saying the specification writes LKFS.
   - (b) LKFS as 23003-4 writes it.
   - **Recommended: (a)** (one concept, one name with the measured loudness).
7. **MPEG4_ancillary_data's extension and ancillary_data_sync2.** The braces of Table 4.12 place ancillary_data_sync2 and ext_downmixing_levels_status2 after the extension block, outside it; TS 101 154 C.5 ends after the timecodes and libxaac reads no further.
   - (a) Read the extension block when its status bit is 1, and sync2 with what follows only when the DSE has bytes left after the fields before it.
   - (b) Read sync2 always, as the braces say, with a finding when the DSE ends first.
   - **Recommended: (a)** (**unverified** which reading the editors meant); (b) would flag every TS 101 154 stream.
8. **Timecodes.**
   - (a) Hours, minutes, seconds and frames per TS 101 154 C.4.2.13 and C.4.2.14.
   - (b) Raw 16-bit values.
   - **Recommended: (a)**, the form of AC-3's time codes.
9. **The same concept in other formats.**
   - (a) DTS's RANGE as "DRC Gain" in pull request 1 (already read per subframe); WMA Pro not covered (no dB mapping); E-AC-3's EMDF loudness and DRC payloads with 0.6.
   - (b) DTS queued with 0.6.
   - **Recommended: (a)**; the shared-concept rule asks for it and the field is read.
10. **The 23003-4 conformance streams** (one ZIP of 298 MB on ISO's portal).
    - (a) Open it in pull request 2 and add the AAC and USAC streams with DRC to the manifests.
    - (b) Leave it; the encoder, hand-built and 23003-3 streams suffice.
    - **Recommended: (a)**, if its license allows the use, which is **unverified**.
11. **The series name.** The nodes of AC-3 and WMA Pro say "Dynamic Range Gain"; the plan and survey say "DRC Gain".
    - (a) "DRC Gain" for the series; the nodes and statistics keep the names of their specifications' fields ("Dynamic Range Gain", "Frames With Dynamic Range Gain", MPEG-D's "DRC Gain" nodes).
    - (b) "Dynamic Range Gain" for the series and nodes.
    - **Recommended: (a)**, as the plan fixed it; the series' description names the field.

## Open questions and what cannot be verified

- **Unverified:** which of the braces of Table 4.12 the editors meant (decision 7); whether an encoder the repository drives writes dynamic_range_info, MPEG4_ancillary_data or EXT_UNI_DRC; whether FFmpeg's `-drc_scale` ratio recovers AC-3's gains exactly; the sign convention of DTS's RANGE as a gain (D.4 is checked in pull request 1); the license of the 23003-4 conformance ZIP.
- **Estimates:** the memory and cost of the series.
- **Text errors in 14496-3:2019,** recorded for the coverage audit: Table 4.12 names the condition audio_coding_mode_and_compression_status where the field is audio_coding_and_compression_status; the semantics of fine_grain_timecode_status describe the coarse one; 4.5.2.14.1.2 refers to Table 4.10 for the DSE, which is Table 4.11.

## Sources read

- **The repository** at origin/main `607d4d6b`: [CLAUDE.md](../../CLAUDE.md), [plan.md](../plan.md) (0.5 item 4, 0.6), [usac.md](usac.md), [aac-main-ltp-er.md](aac-main-ltp-er.md), [coding-graphs.md](coding-graphs.md) (the AAC, AC-3 and DTS survey), [spectral-analysis.md](spectral-analysis.md), [lossy-decoders.md](lossy-decoders.md) (decision 9), [planned.md](../formats/planned.md), [ac3.md](../formats/ac3.md), [aac.md](../formats/aac.md), [dts.md](../formats/dts.md); the AAC, AC-3, DTS and WMA parsers named above; the topics named above; `make_external_ac3_fixtures.py`, `make_usac_fixtures.py`, `libxaac_tool.py`, `usac_trace.py`.
- **Specifications:** ISO/IEC 23003-4:2025 (clauses and tables above, numbers confirmed on page images), ISO/IEC 14496-3:2019 (as above), ISO/IEC 14496-26:2024 Table 26, ATSC A/52:2018 (fetched by `ac3_specs.py`), ETSI TS 101 154 V2.7.1 (SHA-256 `cd7bd008…`), ETSI TS 102 114 V1.6.1 (fetched by `dts_specs.py`).
- **libxaac** at `2fbadd57`: `decoder/drc_src/impd_drc_static_payload.c`, `impd_drc_dynamic_payload.c`, `ixheaacd_common_lpfuncs.c` (the DSE and fill readers), `README_enc_drc.md`, `ixheaace_api.c` (DRC for USAC only).
- **Run as black boxes:** Aften (`aften 0.0.8+git20100105`), FFmpeg 6.1.1 (`-h decoder=ac3`, `-h decoder=aac`), MediaInfo v26.01.
