# Encspect: Project Plan

Where the project stands, what was built and what comes next. Each line links to the document that holds the details.

- **Where we are:** what each format reads today, by depth, is in [formats/README.md, "Depth by format"](formats/README.md#depth-by-format); what was built before the milestones is in [history.md](history.md), and the notes of each release are in [releases](releases).
- **How it is built:** the parts, the contracts, format and tag detection and the verification are in [architecture.md](architecture.md); the library decision is in [library.md](library.md#a-library-others-could-use).
- **How it is checked:** fixtures, cross-checks, CI and releases are in [development.md](development.md); the front ends are in [cli.md](cli.md) and [gui.md](gui.md).

## Goals and non-goals

Encspect tells you everything technically knowable about an audio file's structure, and every value it reports points back to the bytes it came from: a GUI and CLI analyzer with EncSpot-level detail, across many more formats.

**Goals**

- Deep header, metadata and structure analysis: encoder detection, bitrate behavior, bit reservoir usage, VBR headers, and all tag formats.
- Every reported value carries its byte offset and length, so the GUI shows a structure tree next to a hex view and the CLI writes text or JSON from the same data.
- Broad format coverage, with one self-contained parser per format.
- Damaged or odd files produce findings, never crashes.
- One codebase for Windows, macOS and Linux on x64 and ARM64.

**Non-goals**

- Audio playback, and editing or writing tags.
- Runtime-loadable plugins: formats are separate projects, composed at build time.
- Decrypting protected content: protection is reported, no key is used and no license acquired.
- Bundling external decoders or native audio libraries, apart from what the GUI framework needs: Skia and HarfBuzz, and the platform backends ANGLE on Windows and Avalonia.Native on macOS ([gui.md](gui.md)).
- Quality verdicts: the report says what the file shows, never whether it sounds good, and rates nothing by an encoder's reputation or the bitrate.

### Breadth and depth

The work grows along two axes.

- **Breadth:** the formats and containers Encspect reads.
- **Depth:** how far into a format it sees, in five levels:
  1. container structure: boxes, chunks, pages, packets and frames;
  2. codec syntax: headers, side information and the frame-level fields;
  3. entropy-coded data: the Huffman, Golomb, range or run-level coded values (the entropy pass);
  4. decoded audio: verification of the checksums over it, and the measurements;
  5. interpretation: statistics, coding graphs and encoder detection.

## Decisions

The code is checked by tests and review agents rather than line by line by a person, which shapes several choices below.

| Decision | Choice | Why |
| --- | --- | --- |
| Language | C# (.NET) | A malformed file raises a catchable exception instead of corrupting memory; one `dotnet publish` per OS and architecture |
| GUI | Avalonia UI (Fluent theme, the MIT DataGrid; no TreeDataGrid, which moved to a commercial license) | Native OS dialogs and tree view on Windows, macOS and Linux, x64 and ARM64 |
| CLI | Console app on the same core | Thin front end over the shared library |
| Parsers | Written here, one project per format | Libraries hide the fields this tool exists to show; TagLib# is used only to cross-check |
| Playback | None | A pure analyzer: no native audio binaries and no licensing questions |
| Plugins | Build-time modules only | No runtime loading, so no version policy and no publishing restrictions |
| Hosting and CI | GitHub, hosted runners | Windows, macOS (Apple Silicon) and Linux on x64 and ARM64 |
| Name | Encspect | Detenc and Framescope were taken |
| License | MIT | The default in the .NET ecosystem; each dependency's license is still checked |
| Licensed sources | Specifications and permissive code only, with notices | Code that follows BSD, MIT or Apache code carries its notice ([THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md)); nothing is ported from copyleft or restrictively licensed code, and where that is the only detailed source a clean-room split applies ([CLAUDE.md](../CLAUDE.md)) |
| Nothing is bought | No paid specification | Formats with a free specification or permissive code come first; AAC and WMA follow on free or clean-room sources ([lossy-decoders.md](design/lossy-decoders.md)) |
| Encoder output as fixtures | Committed unless the encoder's own license forbids it | Encoders licensed for evaluation only, leaked code and licenses that forbid it are run by hand and nothing they write is kept, or the files stay private |
| Decoding | Optional, per format, inside the format's project ([decoders.md](design/decoders.md)) | For checksum verification and the measurements ([spectral-analysis.md](design/spectral-analysis.md)); a format without a decoder still gets the full structure report |
| Lossy decoders | The design of [lossy-decoders.md](design/lossy-decoders.md) | Each decoder brings its format's entropy pass, coding graphs and the figures that need it |
| No FFmpeg fallback | FFmpeg is a cross-check tool, never a decoder | Keeps the no-bundled-decoders rule |
| Gaps, not concealment | A unit a decoder cannot decode is a gap, never concealed audio; the output that depends on its lost state is withheld, counted apart from lost and trimmed samples | Measurements cover only what the file holds ([lossy-decoders.md](design/lossy-decoders.md#gaps-withheld-output-and-priming), [official-decoder-crosschecks.md](design/official-decoder-crosschecks.md)) |
| Routes | Containers route only the codec and container combinations that writers in the wild produce; any other combination is named at container level with `codec-not-analyzed` | Routing what nobody writes costs code and fixtures for no file ([formats/README.md](formats/README.md#codecs-in-containers)) |
| Patents | No format waits for advice; the HE-AAC, E-AC-3 and WMA Professional decoders ship in the release binaries, and the USAC decoder will once it is built | The decoders exist for analysis only, and users are responsible for the laws where they live |
| Releases | Each milestone ends with a gate and a tagged GitHub pre-release | A release marks what a user can newly do ([development.md](development.md#releases)) |

### Working rules

- **Order:** a milestone's items come in the order listed; items run in parallel where that is efficient.
- **New ideas** go into a later milestone, not the current one, unless the lead says otherwise.
- **Parked items:** every item has a milestone, or sits under [Not planned](#not-planned) with the trigger that would bring it back; a pause keeps an item's place and priority, and the item resumes first.
- **The gate:** a milestone ends with the independent reviews of its code against the specifications, a claims audit and a catch-all audit ([architecture.md, "Verification"](architecture.md#verification)), their findings fixed, and the push and nightly runs green on every platform.
- **Official decoders:** a format's `pending` differences from the official decoders go to the lead with the pull request that commits its `official-decoders.json`, and each analyzer change that follows is its own pull request ([official-decoder-crosschecks.md](design/official-decoder-crosschecks.md#rollout), step 8).
- **OxideAV:** when a format's decoder starts, the OxideAV project's crate for it, if any, is checked as design input and a black-box cross-check ([lossy-decoders.md](design/lossy-decoders.md#oxideav)).

## Milestones

Each milestone is something a user can do that they could not do before.

- **Status:** each item of 0.5 and later reads Done (with its pull requests), In progress, Next or Planned; an item with separately tracked parts has a status per part.
- **Item numbers** that other documents cite for 0.2 to 0.4 ("0.4 item 3") are those of [the plan at v0.4.0](https://github.com/smares/encspect/blob/v0.4.0/docs/plan.md#milestones).
- **0.1.0** was released from the phases that came before the milestones ([history.md](history.md)).

### 0.2: Lossless complete

- Every lossless format with a decoder design but WMA Lossless and DTS-HD's lossless extension is decoded and measured (ALAC and TTA newly), files that lossyWAV processed are recognized, and TAK and OptimFROG are read at header level, with two level figures: silence stretches and clipping at the bits in use.
- Released as 0.2.0 ([notes](releases/0.2.0.md)).

### 0.3: Lossy formats measured

- The common lossy formats (MPEG audio Layers I to III with the MPEG-2 multichannel extension, Vorbis, Opus, AC-3 and E-AC-3) are decoded, so their files get the spectrum, cutoff, levels and loudness that lossless files have, with spectral bandwidth, slope, partial cutoff, mid/side spectra and spectral holes.
- Released as 0.3.0 ([notes](releases/0.3.0.md)).

### 0.4: Free decoders and routes complete

- The Musepack, DTS core, Speex, TAK and WavPack 1 to 3 decoders, correction files, the routes that known writers produce, the coding class, the coding graphs of what the parsers already read, inter-channel coherence and damaged units withheld from the measurements.
- Released as 0.4.0 ([notes](releases/0.4.0.md)).

### 0.5: AAC and WMA

The most common formats without a free specification are decoded, from permissively licensed sources (AAC and USAC: libxaac) or clean-room ones (WMA), in the order of [lossy-decoders.md, "Order"](design/lossy-decoders.md#order).

- **Test namespaces:** Done (#411). Every test file takes the namespace of its folder ([development.md](development.md#tests)).

**AAC**

1. **AAC LC:** the Low Complexity profile, following libxaac.
   - **The decoder:** Done (#414, #423). With its entropy pass, coding graphs and trims ([as built](design/lossy-decoders.md#as-built-aac-lc)).
   - **Coherence of AAC streams:** Done (#462). The FAAC 1.40.0 streams of the coherence fixtures, measured through FFmpeg's decodes before, are measured through Encspect's decoder, with `.measure.json` goldens ([as built: step 8](design/spectral-analysis.md#as-built-step-8)).
2. **HE-AAC:** SBR and parametric stereo.
   - **The decoder:** Done (#417, #426, #427). SBR, parametric stereo with its phase differences, and AAC LC's figures from the stored values ([as built](design/lossy-decoders.md#as-built-he-aac)).
   - **Replicated bands:** Done (#432). A spectrum figure for upper bands that repeat a lower band ([as built: step 9](design/spectral-analysis.md#as-built-step-9)).
   - **Phases of the lowest sub subbands:** Done (#460). An analytic test with single-line tones pins the conjugated sub subbands, which the analyzer applies as the standard gives, and `mp4/ps-phase-tones.m4a` measures the tones in both decoders ([aac.md](formats/aac.md#decoding)).
   - **The phase difference heat map:** Done (#460). Decided by the lead on 2026-12-01: the IPD and OPD indexes of each parameter band over time, drawn as the Frames strip of two 17-row category series ("Inter-Channel Phase Differences" and "Overall Phase Differences"), with the share of each index over the stream ([coding-graphs.md](design/coding-graphs.md#aac)).
   - **FDK AAC on the phase fixtures:** Done (#460). FDK AAC's PCM on the hand-built phase fixtures: its decoder applies no phase differences, so it is no third opinion on them ([development.md](development.md#aac-decoding-by-fdk-aac)).
3. **AAC Main, LTP and ER AAC:** in four pull requests ([aac-main-ltp-er.md](design/aac-main-ltp-er.md)).
   - **Main and LTP:** Done (#433). The decoders of AAC Main's prediction and of LTP, checked against the ISO/IEC 14496-26 reference waveforms ([as built](design/lossy-decoders.md#as-built-aac-main-and-ltp)).
   - **The ER syntax with ER AAC LC, LTP and LD:** Done (#436). The category-ordered walk with virtual codebooks, RVLC and Huffman codeword reordering, the decoders of ER AAC LC, LTP and LD, and the ER conformance streams ([aac-main-ltp-er.md](design/aac-main-ltp-er.md)).
   - **ER AAC ELD with low-delay SBR:** Done (#441). ER AAC ELD (the walk of er_raw_data_block_eld, the low delay window of four frames, low-delay SBR in dual-rate and downsampled modes), checked against 19 ISO/IEC 14496-26 reference waveforms and libxaac ([aac-main-ltp-er.md](design/aac-main-ltp-er.md), [as built](design/lossy-decoders.md#as-built-aac-eld)).
   - **Frames of 960 samples:** Done (#443). The 960- and 120-line filter bank for AAC LC, LTP, ER AAC LC and LTP, with SBR (15 time slots) and parametric stereo (30 slots) over it, checked against libxaac and FDK AAC on the 34 `al960_sbr_*` conformance streams, which also found SBR's rule for a rising crossover ([aac-main-ltp-er.md](design/aac-main-ltp-er.md), [as built](design/lossy-decoders.md#as-built-aac-frames-of-960-samples)). AAC Main at 960 is read and not decoded.
4. **USAC (xHE-AAC):** In progress. The decoder, following libxaac, with Fraunhofer's and libxaac's encoders writing its fixtures ([lossy-decoders.md, "USAC"](design/lossy-decoders.md#usac-encoders-and-what-their-files-show)); designed in six pull requests, decided by the lead on 2026-11-30 ([usac.md](design/usac.md)).
   - **The walk:** Done (#447). Every element and tool's syntax in the parser, with the coding graphs, the MP4 sync-sample and pre-roll group checks and the conformance manifest of 282 streams; no decoding.
   - **Matroska keyframes as sync samples:** Done (#453). Measured, decided no change: exhale's file remuxed by mkvmerge and FFmpeg has the keyframe flag on every block while 3 of its 65 units are independent: the flag says nothing about independence, so `IsSyncSample` stays an MP4 mark ([usac.md](design/usac.md#as-built-the-fd-decoder-pull-request-2)).
   - **The FD decoder:** Done (#453). The per-byte allowance stays 32,768, and an LPD unit after the first is not decoded: its samples are withheld as a mode transition and one Info finding per stream counts such units (the lead, 2026-12-01): the frequency domain core (arithmetic-coded spectra, noise filling, mid/side and complex prediction, TNS, windows at 1,024 and 768 lines, audio pre-roll units), equal to 80 of ISO's conformance references within the float bound and to libxaac on the encoder files ([usac.md](design/usac.md#as-built-the-fd-decoder-pull-request-2), [as built](design/lossy-decoders.md#as-built-xhe-aac-the-frequency-domain-core)).
   - **eSBR 3a:** Done (#464). The ratio 2:1 with copy-up patching (no harmonic transposer, no PVC; the transposer is 3b), inter-TES and bs_sbr_preprocessing in the USAC decoder, equal to ISO's references for the conformance streams that need only these tools and to libxaac on the encoder files, except the second channel of a pair in the three stereo files `xaac-random-access.m4a`, `xaac-esbr-copy-up.m4a` and `xaac-esbr-tools.m4a`, in every frame (a listed difference of the cross-check, a rule of libxaac's) ([usac.md](design/usac.md#as-built-esbr-3a)). A frame that needs PVC (3c) is withheld (`decode.esbr-not-decoded`, with what depends on the SBR state it lost); the ratios 8:3 and 4:1 and an LFE element with eSBR (3d) are refused (`decode.not-possible`).
   - **eSBR 3b:** Done (#466). The QMF-based harmonic transposer (sbrPatchingMode 0 at the ratio 2:1) with the low band's 32-slot delay, equal to ISO's references for `eSbr_1_c3_Cm`, `_Eaa`, `_Htq_0x03`, `_Qma`, `_Ttt`, `_TttXo`, `_Xp` and `eSbr_2_c3_CmMps0` and to libxaac within 2 LSB on `xaac-esbr-2-1.m4a`, the decoded fixture of the harmonic delay ([usac.md](design/usac.md#as-built-esbr-3b)). A frame that needs PVC (3c) is withheld (`decode.esbr-not-decoded`).
   - **eSBR 3c:** Done (#468). PVC modes 1 and 2 at the ratio 2:1 (the prediction of the envelope from the low band, as libxaac does), equal to ISO's references for `eSbr_1_c3_Pvc_0x03`, `_Pvc_0x15`, `_Est_0x03` and `_Est_0x15`; the "Transposer Pitch" series (the highest pitch in bins of the harmonic frames of each unit); no committed file has a PVC frame, and `decode.esbr-not-decoded` is left for PVC mode 3.
   - **eSBR 3d:** Done (#470). The ratios 8:3 and 4:1 (the 24- and 16-band analysis banks, the transposer's 64 slots at 4:1) and eSBR with a low frequency element, equal to ISO's references for the four `eSbr_1_c2_*` and eight `eSbr_1_c4_*` streams and to libxaac on `xaac-esbr-4-1.m4a` and `xaac-esbr-8-3.m4a` (the second channel of the latter has the listed difference) ([usac.md](design/usac.md#as-built-esbr-3d)); no file has an LFE element with eSBR.
   - **LPD a:** Done (#473). The LPC with its vector quantizer, and TCX frames: streams whose LPD frames are all TCX (the eight `Lpd_*_Lpc` and `Lpd_*_Tcx` conformance streams, equal to libxaac's output within 3 LSB of 16 bits; both miss the float bound of ISO's references by as much as libxaac does, a listed difference). A unit with an ACELP frame, or an LPD unit after an FD unit, stays withheld as a mode transition, and an FD unit after an LPD unit as after a gap ([usac.md](design/usac.md#as-built-lpd-a)).
   - **LPD b:** Planned. ACELP, the forward aliasing cancellation, the bass postfilter and the transitions between the cores: the mixed streams (`Lpd_*_Ace`, `_Avq`, `_Bpf*`, `_Lpd`, `eSbr_1_c3_Xo_0x05`) and libxaac's LPD and switched files. Also the cause of LPD a's distance from ISO's references (the eight TCX-only streams miss the float bound, and libxaac's output is as far): found and fixed, or recorded with its reason (the lead, 2026-12-06).
   - **MPEG Surround 2-1-2:** Planned. stereoConfigIndex 1 to 3.
   - **DRC and loudness:** Planned. Stated figures, never applied, with the "DRC Gain" series for USAC, AC-3 and AAC.
5. **FAAC 3.0 files:** Planned. Fixtures of each new tool of FAAC 3.0 that the parsers read ([development.md, "Encoders"](development.md#encoders)).

**WMA and ASF**

6. **WMA standard, Professional and Lossless:** each decoder after its clean-room supplement, with Microsoft's decoder as the reference.
   - **WMA standard (versions 1 and 2):** Done (#425, #431). The decoder and its figures from the stored values ([as built](design/lossy-decoders.md#as-built-wma-versions-1-and-2)).
   - **WMA standard, exponent index across block sizes:** Done (#469). Time-boxed investigation of 2026-12-05, found on 2026-12-06 from Microsoft's existing PCM records, without a new Windows run. Two rules, both under noise substitution: a longer block that reuses a shorter block's exponents takes the plain index floor(x x 2^k / 2^e) for every line, not FFmpeg's per-segment rounding, and a channel not coded in a block that sends exponents has its held exponents of another size made flat at their largest value (the differences of 6 x 10^-4 to 1.5 x 10^-3 RMS lay in the blocks that follow such a block). `external-windows-wma92-cbr-stereo-22k-20-sdk`, its remux and `external-windows-wma92-cbr-stereo-44k-32-sdk` now equal Microsoft's to 1.4 to 1.7 x 10^-7 RMS and are off the list of differences (`NOISE_PREFIXES` removed). Still not determined, and without a file that tells them apart: the flat conversion where the held block has the block's size, and held exponents of a shorter block without noise substitution ([wma-standard-decoding.md](design/wma-standard-decoding.md#points-to-settle-against-microsofts-decoder)).
   - **WMA Professional:** Done (#437). The decoder and its figures from the stored values ([as built](design/lossy-decoders.md#as-built-wma-professional)); Microsoft's PCM equals it to about 10^-6 over ten of the twelve files and settles three points. One difference stays open: the extended header's fill bits code content above the coded bandwidth and in coarsely quantized channels that the decoder does not rebuild, and the spectral figures of such files describe the coded part only.
   - **WMA Professional, extended header:** Planned, after 0.5, kept there by the lead on 2026-12-05, since black-box probing alone may not settle it. Decoding what the extended header's fill bits code, worked out against Microsoft's decoder as a black box, since no description or reference source covers it ([asf-wma.md](formats/asf-wma.md#decoding-professional)). Time-boxed to 12 agent-hours and two or three Windows runs (the lead, 2026-12-06).
   - **WMA Professional, stale scale factor window test:** Done (#467). `WmaProDecoderTests` hands the decoder crafted records of a stereo stream (eight subframes of 256 samples, the first sending no coefficients and the first channel keeping its last scale factor set in the later subframes a mask names) after a frame that sent every set, and pins the withheld span after the gap: 1,152 samples where no subframe keeps a set before it sends one, 1,664 where the second subframe keeps (its window of 2L = 512 starts L/2 before its start in the output, from 1,152 to 1,664, 512 past the first span), and 1,152 where the third keeps after the second sent one ([as built](design/lossy-decoders.md#as-built-wma-professional)).
   - **WMA Lossless:** Done (#440). The decoder and its figures ([as built](design/decoders.md#as-built-wma-lossless)); bit for bit equal to FFmpeg's and Microsoft's samples on the three Windows fixtures. Open: what Microsoft's decoder does after a gap and at a cut object (see the damaged-input item below).
   - **WMA Lossless, work case for the costly filters:** Done (#467). Five `wma-lossless-*` cases of `DecoderWorkTests` from streams built by `LosslessFilterStream` (frames of one seekable subframe, packed as a real file packs them, at the filters' initial coefficients, pseudo-random residuals): one and eight cascaded filters of order 256 per channel, the multichannel filter of order 32 over two and over six channels, and eight filters with the multichannel filter. They measure 0.48 to 0.82 times the reference's time a unit (the development machine, linux-x64, run alone, 2026-12-05), so the weights of 2 units a tap and 16 a filter stand ([as built](design/decoders.md#as-built-wma-lossless)).
   - **Damaged input as Microsoft's decoder treats it:** Done (#455). Built for standard WMA, Professional and Lossless. Which units are refused or lost, and where decoding resumes, follow Microsoft's decoder instead of FFmpeg: a short media object is no input, Lossless decodes the frames before a loss and resumes at the next seekable packet, the tail before a gap is written, and a skipped media object number is `asf.object-missing`; ten fixtures, two Windows runs, and four differences explained ([asf-wma.md](formats/asf-wma.md#damaged-input-and-microsofts-decoder), [development.md](development.md#damaged-input)). Open: WMA Voice (its decoder's PCM is not Microsoft's, and the Source Reader stops at the first damaged object), the 896 samples after a missing third object of the standard file, and Microsoft's rule for a corrupt frame that it decodes and the analyzer takes as invalid.
7. **WMA Voice:** The decoder agrees with ffmpeg 6.1.1 to 82 to 126 dB on the committed files and 70.6 to 113 dB on the public ones, and with Microsoft's decoder only to 15 to 23 dB, a difference not determined yet ([asf-wma.md](formats/asf-wma.md#what-is-not-covered-voice-decoding)).
   - **The decoder:** Done (#444). The decoder and its figures ([as built](design/lossy-decoders.md#as-built-wma-voice)).
   - **The difference from Microsoft's decoder:** Planned. Time-boxed, decided by the lead on 2026-12-05: one investigation pull request in 0.5. Hand-built streams that each exercise one stage (the synthesis filter's impulse response from fixed line spectral pairs and one pulse, silence frames, each excitation type with a set gain, the postfilter and the denoise filter switched on and off) go through Microsoft's decoder as a black box in the Windows workflow, compared frame by frame; what they show goes into the format description as observed behavior, and the decoder follows the description. If the cause is not found within it, the findings are recorded and the rest moves to after 0.5 ([wma-voice-decoding.md](design/wma-voice-decoding.md#what-microsofts-output-showed)).
8. **PCM and MPEG Layer I and II in ASF:** Done (#420). ASF, WAV and Matroska's `A_MS/ACM` route by one table of format tags ([asf-wma.md](formats/asf-wma.md#asf-what-is-reported)).

**Other items**

9. **Decoding limits that need no new source:** each part with its fixtures.
   - **Opus mapping family 3:** Done (#419). Decoding through the Ambisonics demixing matrix ([as built](design/lossy-decoders.md#as-built-opus)).
   - **The Vorbis codebook limit:** Done (#451). The bound is raised to 8 Mi codebook entries in all (4 Mi before), decided by the lead on 2026-12-01: no real file is known to need it, but the books of real files are unaffected and the worst case stays bounded (the tables of a book are built in place: 12 bytes an entry at their peak, a book of 6,291,456 entries with a lookup peaking at 166 MB resident against the runtime's 52 MB; about 100 MB above the runtime's at the bound for a book without a lookup, at the worst about 175 MB with one, and a header of 128 KB to 1 MiB to pay for it; the lookup values are bound to 2^23 in all). Checked with a crafted book of 6,291,456 entries that libvorbis 1.3.7 and the analyzer decode to the same samples ([vorbis.md](formats/vorbis.md#not-covered)).
   - **ADPCM and GSM 6.10 in WAV and AIFF:** Done (#456). The decoders `adpcm` (Microsoft ADPCM, IMA ADPCM in WAVE and as AIFF-C `ima4`) and `gsm610` (GSM 6.10 in WAVE and as AIFF-C `GSM `), checked sample for sample against FFmpeg's, SoX's and libgsm's decoders ([wav.md](formats/wav.md#adpcm-and-gsm-610)). Their entropy-pass figures and coding graphs are built with them ("Block Predictors" for Microsoft ADPCM; the long-term gains and lags, grid positions and block amplitudes of GSM 6.10).
   - **DSD to PCM:** Done (#454). A conversion for WavPack DSD that the DSF and DSDIFF items reuse ([wavpack.md](formats/wavpack.md#not-covered)); designed in [dsd-to-pcm.md](design/dsd-to-pcm.md), approved by the lead on 2026-12-01, with what was built under [As built](design/dsd-to-pcm.md#as-built). It brings `SampleFormat.Dsd`, the host's converter (176.4 or 192 kHz output, filter tables from `scripts/dsd_filters.py`), the `filter edge` withheld reason, the Ultrasonic Band Power figure for every stream whose search reaches its bands, and the measured WavPack DSD fixtures. Queued follow-up: the GUI's audio panels show neither the conversion record nor Ultrasonic Band Power ([gui.md](gui.md#not-shown-yet)).
10. **Finding coverage and the test gaps of the 0.4 gate:** Planned. An input for each code not yet covered, the cross-checks' remaining skips as pinned lists, and withheld and gap counts in the lossy decode goldens ([development.md](development.md#fixtures-and-cross-checks)).
    - **The first node of every stream:** Planned. Every container gives the node a stream starts at the Kind Stream, also where it falls back ([development.md](development.md#fixtures-and-cross-checks)).
    - **SBR adjusters:** Planned. Gain × gain × estimate can reach NaN on a crafted huge low band (`SbrChannel.cs` around 882 and 1400); clamp per the determinism rule for lossy decoders, with a crafted-input test.
    - **Opus mode and bandwidth switching in a real encode:** Planned. An opusenc file of varied music, mono at 48 kHz with `--bitrate 24.4 --hard-cbr`, where libopus is reported to switch between SILK-only, hybrid and CELT-only and among wideband, super-wideband and fullband, so far tested only on hand-built and Ambisonics files; its golden report pins the Modes, Bandwidths and Frames With Redundancy figures, and its decode is checked against libopus ([opus.md](formats/opus.md#reported)).
11. **Fastencc 1.02:** an encoder built on code leaked from Fraunhofer, run by hand, whose files are not kept ([mpeg-audio.md](formats/mpeg-audio.md#fastencc-102)).
    - **The largest MPEG-2 intensity position:** Done (#410). A crafted fixture and the decoders that read it otherwise.
    - **Its mono files named "BladeEnc":** Planned. The misnaming is examined and fixed where crafted files can test it.
12. **A time budget for the CI shards:** Done (#412, #415, #416, #421). No test job runs over 40 minutes on the slowest platform ([development.md](development.md#jobs-and-shards)).
13. **The GUI and the ID3v2 parser, from use of 0.4.0:** Done (#413). Windows that fit the screen, a hex cursor, copy menus and version-specific ID3v2 descriptions ([gui.md](gui.md)).
14. **A band edge at another sample rate's Nyquist frequency:** Done (#422). A figure beside the spectral cutoff ([as built: step 10](design/spectral-analysis.md#as-built-step-10)).
15. **An audit of every citation of copyleft source:** Done (#428, #429). Each citation names a specification, a permissive source or a tool run as a black box, or follows a clean-room description ([mp4-protection-format.md](design/mp4-protection-format.md)).
16. **Zero bytes between MPEG frames:** Done (#448). They stay junk like any other bytes and break the chain, decided by the lead (2026-12-01) ([mpeg-audio.md](formats/mpeg-audio.md#frames-and-sync)); the descriptions of `reservoir-across-gap` (what FFmpeg, minimp3 and libmad do) and of `reservoir-iso-buffer` (LAME 3.20 to 4.0) are corrected.
17. **Cross-check alignment of minimp3 after skipped leading frames, and mixed blocks in MPEG-2 and 2.5:** Done (#457).
    - **The alignment:** Done (#457). `crosscheck_mpeg_pcm.py` places minimp3's frames by byte offset, with the analyzer's frame offsets from the `tests/Encspect.PcmDump` manifest (`frameOffsets`), so frames minimp3 skips before the analyzer's first no longer shift the outputs (its later frames follow one another as it lists them).
    - **Encoder-written mixed blocks:** Done (#457). Uzura3 0.4b (MPEG-1) and oxideav-mp3 0.1.4 (all rates, through its testing switch) as fixtures with their scripts ([mpeg-audio.md](formats/mpeg-audio.md#decoding)).
    - **The 8 kHz mixed row:** Done (#457). The analyzer's row was minimp3's and covered 498 of 576 lines; it follows what FFmpeg, mpg123 and the encoder's input show.
    - **The start of region 1:** Done (#457). A probe of each decoder's start (FFmpeg, mpg123, libmad, minimp3), two hand-built fixtures and the Info finding `mpeg-audio.mixed-block-region-boundary`.
    - **Smaller items:** Done (#457). The wording of `mpeg-audio.main-data-begin-exceeds-buffer` (the analyzer's reading of the text's "should"), the 13818-3 copy named as WG11 N1519, and ISO/IEC 11172-3:1993/Cor.1:1996 recorded ([development.md](development.md#conformance-streams-and-downloads)).
    - **valadaptive's notes on the Info tag:** Done (#457). The LAME tag documentation compared with them, taking only what LAME's output or the fixtures confirm (the lead, 2026-12-02): the TOC's offset basis per LAME version (`XingTocBasisTests`), the 9.23 peak (a LAME 3.94 beta 1 fixture), FFmpeg's and mpg123's trimming (`crosscheck_mpeg_gapless.py`), what mp3gain 1.6.2 writes, MP3 Gain at 1.505 dB a step, a stored CRC of 0 named in the mismatch finding, the tag's layout decided by its bytes (`mpeg-audio.lame-layout-differs`), and `mpeg-audio.lame-stereo-mode-differs` (the lead, 2026-12-03) ([mpeg-audio.md](formats/mpeg-audio.md)).
18. **A README for every fixture folder:** Done (#449). `make_fixture_readmes.py` writes an index README for `tests/fixtures` and a README in each folder that holds fixtures (its files, their formats and origins, the manifests' descriptions), and CI checks them; a new fixture needs a description ([development.md](development.md#fixture-readmes)).
19. **Speex coding graphs:** Done (#458). Decided by the lead on 2026-12-01: the balance and energy ratio over time, the line spectral pair indexes, and the pitch and excitation gains with the gain corrections (the excitation gain and the submode 1 gains in dB, the others as indexes), the rows the plan lost when it was shortened (#434) ([coding-graphs.md](design/coding-graphs.md#speex)).

### After 0.5

The formats of [planned.md](formats/planned.md#after-05-more-formats), as later milestones in this order: formats whose audio the existing parsers and decoders already read come first; among the rest, the better documented a format is, the sooner it comes.

1. **CAF:** Planned. Apple's Core Audio Format ([planned.md](formats/planned.md#1-caf)).
2. **MPEG transport and program streams:** Planned. Their audio streams handed to the codec parsers ([planned.md](formats/planned.md#2-mpeg-transport-and-program-streams)).
3. **AAC in LATM and LOAS:** Planned. The transport of broadcast AAC ([planned.md](formats/planned.md#3-aac-in-latm-and-loas)).
4. **XMA, XMA2 and xWMA:** Planned. The Xbox 360's variant of WMA Professional and XAudio2's xWMA, read by the existing WMA Professional and standard decoders, with hand-built fixtures (the lead, 2026-12-05; [planned.md](formats/planned.md#4-xma-xma2-and-xwma)).
5. **Sun AU, VOC, IRCAM and NIST SPHERE:** Planned. Small headers and the encodings they name ([planned.md](formats/planned.md#5-sun-au-voc-ircam-and-nist-sphere)).
6. **DSF and DSDIFF:** Planned. The DSD files of SACD rips and downloads ([planned.md](formats/planned.md#6-dsf-and-dsdiff)).
7. **AMR and AMR-WB:** Planned. With a decoder following opencore-amr ([planned.md](formats/planned.md#7-amr-and-amr-wb)).
8. **MPEG-4 ALS:** Planned. The ALS configuration and frames ([planned.md](formats/planned.md#8-mpeg-4-als)).
9. **AC-4:** Planned. Raw AC-4 and its MP4 entry ([planned.md](formats/planned.md#9-ac-4)).
10. **Dolby TrueHD as IEC 61937 MAT bursts in WAV:** Planned. The MAT frames unpacked for the TrueHD parser, from a clean-room description ([planned.md](formats/planned.md#10-dolby-truehd-as-iec-61937-mat-bursts-in-wav)).
11. **MPEG-H 3D Audio:** Planned. MHAS packets, the configuration and its MP4 entries ([planned.md](formats/planned.md#11-mpeg-h-3d-audio)).
12. **Shorten:** Planned. From Tony Robinson's technical report ([planned.md](formats/planned.md#12-shorten)).
13. **mp3HD:** Planned. Fraunhofer's lossless extension of MP3, named and sized ([planned.md](formats/planned.md#13-mp3hd)).
14. **The formats whose only detailed public source is FFmpeg:** Planned. OSQ, ATRAC, RealAudio with ACELP.net, TwinVQ, QDesign Music and Nellymoser, each clean-room ([planned.md](formats/planned.md#14-formats-whose-only-detailed-public-source-is-ffmpeg)).
15. **Game and console middleware:** Planned. ADX, HCA, BRSTM, VAG, FSB and Bink Audio ([planned.md](formats/planned.md#15-game-and-console-middleware)).
16. **Older lossless compressors and speech codecs:** Planned. Each named with its sources when its turn comes ([planned.md](formats/planned.md#16-older-lossless-compressors-and-speech-codecs)).
17. **HALAC:** Planned. Starts once the source of the format the current releases write is published or the format is stated stable ([planned.md](formats/planned.md#17-halac)).
18. **LC3 and LC3plus:** Planned. The codec of Bluetooth LE Audio, following liblc3 ([planned.md](formats/planned.md#18-lc3-and-lc3plus)).
19. **MP3+V (PlusV):** Planned. VLSI Solution's high-band data in MPEG-2 Layer III frames, from its public specification ([planned.md](formats/planned.md#19-mp3v-plusv)).
20. **HXLC:** Planned. Starts once the author states the format frozen, written from its bitstream description, never from the LGPL or GPL code (the lead, 2026-12-01; [planned.md](formats/planned.md#20-hxlc)).

Work beside the formats, its place among them set when 0.5 is done unless it names a milestone:

- **The DTS extension decoders:** Planned. XCh, XXCH, X96, XBR, LBR and DTS-HD's lossless extension XLL ([lossy-decoders.md](design/lossy-decoders.md#what-each-decoder-covers)). XLL comes first, after a scoping of 6 agent-hours that checks whether ETSI TS 102 114 V1.6.1 describes it completely enough to build from, since no permissively licensed implementation of it is known (the lead, 2026-12-06).
- **The AC-4 and MPEG-H decoders:** Planned. After their parsers (items 9 and 11), each with a design of its own ([planned.md](formats/planned.md#9-ac-4)).
- **An independent model of the Nyquist edge:** Planned, with 0.6. A second model written from the design alone ([spectral-analysis.md](design/spectral-analysis.md#as-built-step-10)).
- **CELT folding detection:** Planned, with 0.6. A design that tests band energy envelopes first, then a trial on the Opus fixtures ([spectral-analysis.md](design/spectral-analysis.md#amendments-after-the-review-2026-11-27)).
- **Stated gain and loudness:** Planned, with 0.6. What a file states about its gain or loudness, under one name and unit for every format, next to the measured loudness ([planned.md](formats/planned.md#stated-gain-and-loudness)).
- **The other AAC object types:** Planned, after 0.5, kept there by the lead on 2026-12-05 (no encoder in use is known for most, and they are built from the specifications alone). AAC SSR, scalable and ER AAC scalable, ER BSAC, error protection and SLS, each from the specifications ([aac-main-ltp-er.md](design/aac-main-ltp-er.md#what-waits)). AAC SSR comes first, after a scoping of 4 agent-hours, with OxideAV's MIT-licensed AAC decoder (`oxideav-aac`, written from ISO/IEC 13818-7 and 14496-3) as design input (the lead, 2026-12-06).
- **USAC media authenticity:** Planned. ISO/IEC 23003-3:2020/Amd 2:2026 adds usacExtElementType 15 (ID_EXT_ELE_AUTH_INFO) with authExtension() (7.19), and states 5 to 14 as reserved for MPEG-H and 128 and up as outside ISO's scope: the parser names these types in the USAC citation fixes of 0.5 and reads authExtension()'s fields into nodes after 0.5 (no verification of the signatures, which the amendment leaves outside the decoder). MPEG-H's counterpart, ISO/IEC 23008-3:2026/Amd 1:2026 (the MHAS packet types), goes with the MPEG-H parser (item 11).
- **The MPEG-2 audio conformance set of ISO/IEC 13818-4:2004/Amd 2:2005:** Planned. The amendment's electronic insert (bought by the lead, so private: fetched from the private repository like the private MP3 samples) holds the streams of the public set and more, among them MPEG-2 Layer III at 16, 22.05 and 24 kHz (l3-test40 to l3-test46) and l2-test36 and l2-test37, each with its reference output: they join the MPEG PCM conformance check under the criterion of 13818-4:2004 7.4.
- **TAK's paired channel types as series:** Planned. The channel table's paired types of codec 4 as a coding graph ([coding-graphs.md](design/coding-graphs.md#optimfrog-and-tak-new-in-the-re-survey)).
- **eSBR in HE-AAC (ISO/IEC 14496-3:2019, Amendment 7:2018 of the 2009 edition):** Planned, after 0.5 (the lead, 2026-12-06). Every SBR extension read in turn, `bs_extension_id` 3 (EXTENSION_ID_ESBR) named and its `esbr_data()` read, (its fields are those USAC's eSBR already reads: SBR preprocessing and, per channel or shared by a coupled pair, the patching mode, oversampling and pitch in bins, padded to at least 6 bits), and the harmonic transposer and preprocessing decoded with USAC's eSBR code, with hand-built fixtures, since no encoder known to write it is at hand ([aac.md](formats/aac.md#not-yet-covered)).
- **One page of the reference tools' differences:** Planned. A generated page of where reference tools read or decode otherwise than the analyzer ([planned.md](formats/planned.md#one-page-of-the-reference-tools-differences)).
- **E-AC-3 enhanced coupling, the two specifications compared:** Planned, after 0.5 (the lead, 2026-12-06). A comparison of 3 agent-hours of ATSC A/52:2018 Annex E, which the decoder follows (angles and chaos values), with ETSI TS 102 366 (V1.4.1 leaves those bits reserved, and Dolby's decoder rebuilds amplitudes only), to settle which text a decoder should follow ([ac3.md](formats/ac3.md)).
- **Third decoders on the reference decoders' differences:** Planned, after 0.5 (the lead, 2026-12-06). Each of 1 to 3 agent-hours, every decoder run as a black box: FDK's decoder on the USAC files listed against libxaac, OxideAV's AAC decoder on the AAC files listed against libxaac, and OxideAV's DTS decoder on the DTS core files listed against libdca. Agreement with a third decoder is weak evidence; a disagreement points to the passage of the specification to read again.
- **Columns the user chooses:** Planned, after 0.5.0. Which columns the file list shows, with columns that merge the tag formats ([planned.md](formats/planned.md#columns-the-user-chooses)).
- **The GUI closer to each desktop platform:** Planned. Places, Windows' own navigation tree, the system's file-type icons and each platform's window look ([planned.md](formats/planned.md#the-gui-closer-to-each-desktop-platform)).
- **A shorter development page:** Planned, as Encspect approaches its final version. [development.md](development.md) keeps what a reader outside the repository needs: what Encspect can and cannot do, and briefly why ([planned.md](formats/planned.md#a-shorter-development-page)).
- **Descriptions for the fixtures that have none:** Planned, after 0.5. The 1,474 manifests without a `description` (on the list in `scripts/fixtures/fixtures_without_description.json`, which only shrinks) get one each, written from the fixture's generator or the docs and never guessed, one format family per pull request; the fixture READMEs then list what each tests ([development.md](development.md#fixture-readmes)).
- **FLAC's escaped partitions as a series:** Planned, after 0.5. The share of escaped partitions per frame, the counterpart of WMA Lossless's "Escape-Coded Residuals" ([coding-graphs.md](design/coding-graphs.md#flac)).
- **mp3PRO detection in damaged files:** Planned, after 0.5. The detection takes the mp3PRO signature from the ancillary data of every frame, as mp3guessenc does ([mpeg-audio.md](formats/mpeg-audio.md#encoder-detection)), so one damaged frame hides it for the whole stream; frames the analyzer knows are damaged (a failed CRC, a cut frame, a resync, main data that runs into the ancillary data) are left out, the signature must still hold in every other frame with the 8 segments it needs now, the evidence says how many frames were left out and the confidence drops one step; a fixture derived from Nero's file with one damaged frame, listed in the cross-check as a deliberate difference from mp3guessenc (the lead, 2026-12-01).
- **Open-source MPEG encoders, among them the first that write mixed blocks:** Planned, after 0.5. Uzura3 (Fortran, built with gfortran) and OxideAV's MP3 encoder (Rust, MIT), the first encoders reported to write Layer III mixed blocks, plus Uzura1 (Layer I) and mp2enc 0.10 (Layer II) as further encoders, with their encodes as fixtures and cross-checked against the reference decoders (the lead, 2026-12-01; [planned.md](formats/planned.md#open-source-mpeg-encoders-among-them-the-first-that-write-mixed-blocks)).
- **MPEG audio fixtures sorted by layer:** Planned, after 0.5. Every fixture in `tests/fixtures/mpeg-audio/` that belongs to one layer moves to `layer1/` (new), `layer2/` or `layer3/`, with its goldens, the generator scripts' paths and the folder READMEs, in a pull request that changes no MPEG parser (the lead, 2026-12-05).
- **Avalonia 12.2:** Planned, after 0.5. Avalonia 12.1.4 to 12.2.x in a pull request of its own, with the GUI tests and the windows checked on each platform; 12.2 changes two-way bindings (a value just published is not written back), key events and focus (disabled elements are skipped). Its opt-in Fluent2 theme waits for the grid below, since the DataGrid has no Fluent2 style (the lead, 2026-12-05).
- **The file list's grid replaced:** Planned, after 0.5, with the Avalonia 12.2 upgrade or right after it. `Avalonia.Controls.DataGrid` is deprecated (bug fixes only) and its trim and AOT warnings (9 with Avalonia 12.2.0) keep the GUI from NativeAOT ([development.md](development.md#the-gui)). A trial picks the grid, in this order: wieslawsoltes/TreeDataGrid (MIT, flat and hierarchical sources, Fluent and Fluent2; a minimal NativeAOT publish gave one warning, in `TreeDataGrid.TryGetItemType`); the BlackSharp fork, only if its MPL-2.0 is accepted; a copy of Avalonia's last MIT TreeDataGrid of our own; TableView of Avalonia's core controls if grouping is dropped. It checks a NativeAOT publish without warnings, sorting, column reordering, multiple selection, the keyboard, both themes and a child row. The GUI as NativeAOT then needs its packaging only: the native libraries beside the program (the lead, 2026-12-05).
- **Companion files grouped in the file list:** Planned, after 0.5, on the grid above: a WavPack `.wvc` or OptimFROG `.ofc` as a child row of its main file ([gui.md](gui.md)), later other files that belong together (the lead, 2026-12-05).
- **TAK 1.0 and 1.1.1: fixtures and the codec 0 decoder:** Planned, after 0.5. Encodes of Takc 1.0 and TAK 1.1.1 Beta 1 at their presets, so the header reading, the "TAK 1.0" naming and the last frame info object rest on files of known origin; then the decoder of codec 0 (TAK 1.0), from the clean-room description extended to it (the lead, 2026-12-01; [planned.md](formats/planned.md#tak-10-and-111-fixtures-and-the-codec-0-decoder)).
- **A final review of every implementation:** Planned, as the last of the formats is done. The parsers, decoders and measurements profiled for where their time goes, with faster algorithms only from published papers and permissively licensed code (FDK AAC stays out), and the code checked for duplication across formats and for optimizations that apply generally. Its list of walks to speed up: the USAC walk (the arithmetic decoder's context hash search and the two passes, about 1.9 times the plain AAC LC walk of the same bit rate), the ER AAC walk with Huffman codeword reordering and the DTS core's entropy pass.

## Not planned

Each parked item carries the trigger that would bring it back; the last entries were never planned and carry the reason they stay out.

- **Decoding WMA Lossless frames with arithmetic coding or LPC** ([asf-wma.md](formats/asf-wma.md#decoding-lossless)): today they are reported and left as a gap. No source describes their reconstruction: FFmpeg, the only detailed source, does not decode either, and no test file uses them. Microsoft's own encoder was asked (run 46789144616 of `windows-wma-lossless-flags.yml`: 48 encodes, 1,656 subframes, none with either flag; [development.md](development.md#wma-lossless-encoder-flags)), so the trigger needs another encoder or a file in the wild. **Trigger:** a real file that uses either mode, and a usable source: a description, permissively licensed code, or a route the pending legal opinion clears.
- **Parallel decoding** ([parallel-decoding.md](design/parallel-decoding.md), approved and deferred), with the measurer on its own thread. **Trigger:** a decoder that misses its speed target after its speed pass ([lossy-decoders.md](design/lossy-decoders.md#speed-targets)), or analysis times users report.
- **The detection pre-check** ([detection-precheck.md](design/detection-precheck.md), kept as a record). **Trigger:** detection becomes a bottleneck.
- **The library as packages** ([library.md](library.md)). **Trigger:** the milestones no longer extend the library's contract.
- **A lighter run on a push to main:** only what the pull request did not run. **Trigger:** the runner queue still holds pull requests for hours after the scoped unit tests.
- **The official-decoder runs on the Intel and arm64 Windows images** (the Windows column runs on x64 only). **Trigger:** a difference that depends on the build.
- **A script that repeats the black-box confirmation of FFmpeg's highest FLAC orders** ([flac.md](formats/flac.md)). **Trigger:** a new FFmpeg release whose highest orders need confirming.
- **A macOS app bundle and a Linux `.desktop` file,** so the icon shows in the Dock and under Wayland ([development.md](development.md#the-app-icon)). **Trigger:** a release that ships an app bundle or a desktop entry.
- **`lame_enc.dll` builds** of CDex, Audiograbber, dBpoweramp and Exact Audio Copy ([development.md](development.md#encoders)). **Trigger:** a front end's older DLL can be pinned at a stable address and differs from the LAME releases covered.
- **PsyTEL AACenc 2.x fixtures,** for the encoder detection of AAC files of its time. **Trigger:** written consent from its authors.
- **ISO/IEC 14496-3:2019/Amd 1** ("Media authenticity and immersive interchange format", under publication at ISO in December 2026): what it adds to AAC's syntax beside USAC's media authenticity (below, under after 0.5). **Trigger:** the amendment is published and a copy is at hand.
- **Compaact! 1.2.1 fixtures** (AAC in MP4, 2003 to 2004): a GUI installer that is hard to run under Wine. **Trigger:** real files from it, or a way to run it that can be repeated.
- **HomeBoy hb_aacenc 0.5 and mbaacenc 0.3 fixtures** (AAC from the ISO reference code): little real-world volume and no stated terms for their output. **Trigger:** real files from them, or terms that allow committing their output.
- **SoftEncode AC-3 1.0 demo fixtures** (Sonic Foundry, 1998): a GUI-only demo with unknown limits and no stated terms. **Trigger:** real files from it, or terms that allow committing its output.
- **The DFT-based harmonic transposer of USAC eSBR** (eSBR 3e, moved here by the lead on 2026-12-06, #471; [usac.md](design/usac.md#esbr-3e-the-dft-based-transposer-not-built)): libxaac uses it only with a decoder option, no stream selects it, and the QMF-based transposer equals every conformance reference. **Trigger:** a stream, or a user's file decoded with `esbr_hq`, whose PCM the QMF-based transposer misses.
- **PASC told apart from MPEG-1 Layer I** ([pasc.md](design/pasc.md)): nothing checkable separates them. **Trigger:** real DCC-Studio `.mpp` files or recorder transfers with a clear origin and terms that show what the Layer I fixtures do not.
- **TTA's password-protected streams:** the decoder refuses them and says so. **Trigger:** users ask for it with real files.
- **Decoding limits that wait for files:** sources exist, but no test file does. **Trigger:** real files of the kind, or an encoder that writes them.
  - DTS core channel arrangements 10 to 15 and user-defined ones (TS 102 114 defines them);
  - the MPEG-2 multichannel extension bitstream and multilingual channels (ISO/IEC 13818-3);
  - Monkey's Audio versions outside 3.80 to 3.99 and 4.11 (the SDK is BSD);
  - TAK codecs 1 and 3, the experimental and the lossyWAV codec (the clean-room description, extended from FFmpeg's decoder); codec 3 is written by TAK 2.1 beta releases, which a Hydrogenaudio member may provide. Codec 0 moved to the plan after 0.5 (the lead, 2026-12-01).
- **Decoding without a source that may be followed:** the enhancement data of mp3PRO and MP3 Surround, decoded as their core or downmix only ([mpeg-audio.md](formats/mpeg-audio.md#not-yet-covered)). **Trigger:** a published description or permissively licensed source; for mp3PRO, a public description of its syntax.
- **An OptimFROG decoder:** the coding is closed, so streams are read at header level and checked by their block CRC-32s ([optimfrog.md](formats/optimfrog.md)). **Trigger:** its author publishes the coding or an open implementation appears.
- **mp3PRO's enhancement fields without decoding:** their sizes, bitrate and replicated range ([mpeg-audio.md](formats/mpeg-audio.md#not-yet-covered)). **Trigger:** a public description of the syntax of its enhancement data.
- **What the lossy decoders leave out** ([lossy-decoders.md](design/lossy-decoders.md#what-each-decoder-covers)): E-AC-3 at a reduced sample rate and AC-3 with bsid 9 and 10, AAC SSR gain control, MPEG Surround beyond USAC's 2-1-2, every decoder-side gain but Opus's output gain, Opus packet loss concealment and forward error correction, the Musepack SV4 to SV6 streams libmpcdec 1.2.6 refuses, the WMA cases the parsers leave open, and Dolby's object audio. **Trigger:** the condition the design states for each: a free source, a design of its own or a clean-room supplement.
- **TrueHD and MLP stereo coding of presentations of more than two channels** ([coding-graphs.md](design/coding-graphs.md#stereo-coding-the-design-2026-11-19)). **Trigger:** a committed file whose larger presentation carries matrices, or a user's request.
- **Each ADPCM and PCM variant as a format of its own.** **Reason:** WAV and the containers name their codings.
- **MXF and AVI.** **Reason:** both are video containers.
- **Sequenced formats** (MIDI, tracker modules and chiptunes; [history.md](history.md#dropped-plans)). **Reason:** a different domain from bitstream and encoder analysis.
- **Codec and container combinations no known writer produces.** **Reason:** routing what nobody writes costs code and fixtures for no file.
