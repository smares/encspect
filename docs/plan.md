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
| GUI | Avalonia UI (Fluent 2 theme, its own TableView for the file list; no DataGrid, no TreeDataGrid) | Native OS dialogs and tree view on Windows, macOS and Linux, x64 and ARM64 |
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
| Microsoft's decoders | Compared by their output, as black boxes; what the output cannot show stays open | The WMA decoders are built from format descriptions and that output |
| Gaps, not concealment | A unit a decoder cannot decode is a gap, never concealed audio; the output that depends on its lost state is withheld, counted apart from lost and trimmed samples | Measurements cover only what the file holds ([lossy-decoders.md](design/lossy-decoders.md#gaps-withheld-output-and-priming), [official-decoder-crosschecks.md](design/official-decoder-crosschecks.md)) |
| Routes | Containers route only the codec and container combinations that writers in the wild produce; any other combination is named at container level with `codec-not-analyzed` | Routing what nobody writes costs code and fixtures for no file ([formats/README.md](formats/README.md#codecs-in-containers)) |
| Patents | No format waits for advice; the HE-AAC, USAC, E-AC-3 and WMA Professional decoders (the latter's low-bitrate layer included, the user, 2026-12-23) ship in the release binaries | The decoders exist for analysis only, and users are responsible for the laws where they live |
| Releases | Each milestone ends with a gate and a tagged GitHub pre-release | A release marks what a user can newly do ([development.md](development.md#releases)) |

### Working rules

- **Order:** a milestone's items come in the order listed; items run in parallel where that is efficient.
- **New ideas** go into a later milestone, not the current one, unless the lead says otherwise.
- **Parked items:** every item has a milestone, or sits under [Not planned](#not-planned) with the trigger that would bring it back; a pause keeps an item's place and priority, and the item resumes first.
- **The gate:** a milestone ends with the independent reviews of its code against the specifications, a claims audit and a catch-all audit ([architecture.md, "Verification"](architecture.md#verification)), their findings fixed, the push run green, and a full manual run of the commit to be released green on every platform.
- **Official decoders:** a format's `pending` differences from the official decoders go to the lead with the pull request that commits its `official-decoders.json`, and each analyzer change that follows is its own pull request ([official-decoder-crosschecks.md](design/official-decoder-crosschecks.md#rollout), step 8).
- **OxideAV:** when a format's decoder starts, the OxideAV project's crate for it, if any, is checked as design input and a black-box cross-check ([lossy-decoders.md](design/lossy-decoders.md#oxideav)).
- **Timeboxes:** an agent-hour is one hour of real time of the agents that work on the item, as the session records each agent's run, summed over the agents and including their waits for runs they started; never an agent's own estimate (the lead, 2026-12-14). Timeboxes recorded before that date were not counted this way.

## Milestones

Each milestone is something a user can do that they could not do before.

- **Status:** each item of 0.7 and later reads Done (with its pull requests), In progress, Next or Planned; an item with separately tracked parts has a status per part.
- **Released milestones** are compacted once work on the next one starts: a few lines of summary and "Released as" with the link to the notes. Only the milestones not yet released stay in full.
- **Items** that other documents cite for a released milestone, by number ("0.5 item 9") or by name, are those of the plan at the last tag where that milestone is in full: for 0.2 to 0.4 [the plan at v0.4.0](https://github.com/smares/encspect/blob/v0.4.0/docs/plan.md#milestones), for 0.5 [the plan at v0.5.0](https://github.com/smares/encspect/blob/v0.5.0/docs/plan.md#milestones), for 0.5.5 [the plan at v0.5.5](https://github.com/smares/encspect/blob/v0.5.5/docs/plan.md#milestones), for 0.6 [the plan at v0.6.0](https://github.com/smares/encspect/blob/v0.6.0/docs/plan.md#milestones), and for a later milestone its own release tag.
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

- The most common formats without a free specification are decoded: AAC LC, HE-AAC and HE-AAC v2, AAC Main and LTP, ER AAC LC, LTP, LD and ELD, frames of 960 samples and xHE-AAC (USAC, with eSBR, the linear prediction domain core and MPEG Surround 2-1-2), following libxaac, and Windows Media Audio versions 1 and 2, Professional, Lossless and Voice, from clean-room descriptions. Microsoft ADPCM, IMA ADPCM and GSM 6.10 are decoded in WAV and AIFF-C, WavPack's DSD is converted to PCM for the measurements, and the dynamic range control and loudness that AC-3, E-AC-3, DTS, AAC and xHE-AAC files state are read.
- Released as 0.5.0 ([notes](releases/0.5.0.md)).

### 0.5.5: GUI

- The GUI on Avalonia 12.2.1 with the Fluent 2 theme and a new file list (Avalonia's own TableView in place of the deprecated DataGrid), released as a NativeAOT program on every platform, with its native libraries in files beside it.
- Released as 0.5.5 ([notes](releases/0.5.5.md)).

### 0.6: Stated loudness and the MP3 extensions

- What a file states about its gain and loudness is listed under one name and unit for every format, next to the measured loudness. mp3PRO, MP3 Surround, mp3HD and MP3+V are read and decoded, and so are DCC-Studio's `.mpp` files and the MPEG-2 multichannel extension bitstream. After a lost unit or a failed checksum, a sample is measured again only once it is within 4 LSB of 16 bits of the undamaged decode ([damaged-units.md](design/damaged-units.md)).
- Released as 0.6.0 ([notes](releases/0.6.0.md)).

### 0.7: Gaps in the formats already read

What is missing in the formats and format families that Encspect reads comes before any new codec (the lead, 2026-12-27). DTS-HD's lossless extension is the first of them: it is the last widespread lossless coding of these families without a decoder.

- **The plan's 0.6 section compacted:** Planned, as the first step of 0.7 (the user, 2026-12-30). The section shrinks to a few lines of summary and the link to the release notes, as the released milestones before it. First, whatever in it is still open or a known limit moves to its place in 0.7 or later, or to the format's doc, and links to the section from other documents are checked.
- **The README's status and format lines compacted:** Planned, with the first step of 0.7 (the user, 2026-12-31). The README need not list every format variant and feature, least of all low-level ones such as a coding tool's mode. What a reader needs to judge Encspect stays, in a few lines, with links to [formats/README.md](formats/README.md) and the release notes. First, each detail that leaves the README is checked to stand in its format's doc.
- **The damaged-file tests on a stalled machine:** Planned. A variant of a damaged file that takes longer than the limit of 10 seconds is analyzed once more alone, and the test fails when it is too slow again, so that a real hang still fails. On 2026-12-31 a nightly job on an Intel Mac failed on a variant that takes 0.3 seconds elsewhere, while the tests beside it took two to seven times as long as usual.
- **The outside decoders' records renewed and completed:** Planned. Added by the user on 2026-12-31. 29 of the 530 entries in the `official-decoders.json` files (12 of AC-3 and E-AC-3, 17 of MP4) were recorded for an earlier version of their fixture, so their comparison is skipped with a `stale` line in the test log. Another 523 fixtures of the same folders have no entry (`no entry` in the log), all but 7 of them because they were added later. `official-decode.yml` runs once on the current fixtures, and the new figures are reviewed and taken in, those of the fixtures without an entry included. A fixture whose comparison would say nothing is named with the reason instead of being listed on every run. What is stale or missing afterwards is shown as one short list, so that it no longer gets lost in the logs.
- **The DTS extension decoders:** Planned. XCh, XXCH, X96, XBR, LBR and DTS-HD's lossless extension XLL ([lossy-decoders.md](design/lossy-decoders.md#what-each-decoder-covers)). XLL comes first. Its scoping ([dts-xll-scoping.md](design/dts-xll-scoping.md), 14 minutes of real time of its 6 hours) finds ETSI TS 102 114 V1.6.1 sufficient for the syntax, the entropy codes, the predictors and the pairwise decorrelation (with three values the real files settle: the width of hybrid Rice positions, the decorrelation shift and the reading of the navigation index), and not for the lossy core's bit-exact integer output, the downmix reversal's arithmetic and the extension bands above 96 kHz. XLL is built in two steps (decided by the lead, 2026-12-14): the stages the specification supports, tested against hand-built streams with real residuals and FFmpeg as a black box; then, if experiments on that oracle find an arithmetic that reproduces it to the bit, the integer core and the downmix reversal. If no arithmetic reproduces it, streams with a core are reported as a gap. Extension bands wait for a real file.
- **WMA Professional, the `v3c` files:** Planned. The public `v3c` files, which the extended header item of 0.6 left out; its other part, the 32 kbit/s mode, was split off on 2026-12-23 and built in 0.6. History: moved into 0.5 (item 6) by the lead on 2026-12-08 with a time box of 12 agent-hours, extended by 6, which ended without a rule that matches Microsoft's decoder, so the item returned to the work after the milestones as decided. The probes so far are in [wma-pro-decoding.md](design/wma-pro-decoding.md); four Windows runs of 2026-12-14 (49292955585, 49297302825, 49300499257 and 49303619772 of `windows-wma-pro-variants.yml`, rounds 4 to 6 of the design doc; run by the lead's decisions of that day, one run at a time, in a time box of 3 hours of real time, of which they used about 65 minutes) read the 22 kHz files' layer as one coefficient sequence. Found: in 24 of the 4,078 frames of the `v3c` file the first channel decodes with the existing readers after a header; the upper bands of the second channel are 9-bit groups, of which the shapes with the first three bits 0 1 0 are a copy of lower bins at the band's energy (exact for them; 0 0 s within 0.02 to 0.18 of the band's energy, 0 1 1 within 0.03 to 0.15, and the shapes with the first bit set are not a copy and not settled); the per-band gain steps are flags that add up to the bands above them (6, 18, 12, 18 and 18 dB, the band at 717 having none); the 64 kbit/s layer uses the same 9-bit shape code; and the 6-bit step is a signed value in dB that does not hold the upper bands' base level, which seems to follow the coded bins below (a chain of half-steps). Not found: the chain's start level, the steps' table, the second channel's start, the 4-bit field after the gains, the gain list's grammar and the noise shape; they need a writer for the coded part (the proposal to the lead is at the end of round 6, nothing implemented).
- **WMA Professional, dynamic range gain in dB:** Planned. Next to the item above (the lead, 2026-12-22). The frame's dynamic range gain is read as a raw integer that no published source maps to dB ([asf-wma.md](formats/asf-wma.md)). A black-box probe of Microsoft's decoder on files whose stored gain values are patched (branch `ci/wma-pro-drc-probe`, Windows runs 48319588559, 48321418283 and 48322327054 of 2026-12-09) gives the mapping on stereo output:
  - the stored byte is a signed 8-bit value s, and the gain factor is 2^floor(s/32) × (1 + (s mod 32)/32), with s mod 32 in 0 to 31 also for negative s: 0 is 0 dB, and each multiple of 32 is a step of 6.02 dB;
  - every committed Professional file stores 0, so the series needs a fixture whose gain values vary;
  - a gain per channel in multichannel output is not determined.

  What is left: the rule and the probe written down in [asf-wma.md](formats/asf-wma.md), and the "DRC Gain" series in dB from it (stated values, never applied, as for the other formats), with that fixture.
- **HydrogenAudio's test packs, decodes from 0.6.0:** Planned, after the 0.6.0 release. The WAVs of the decoder test packs of all formats are written again from 0.6.0 and scored locally with HydrogenAudio's scripts. They are for the packs only; Encspect's own output does not change.
  - MP3: the 1,056 samples after leading junk, which Encspect leaves out, are written as a player would output them (the lead, 2026-12-29).
  - FLAC, WavPack and Monkey's Audio: a frame or block whose checksum fails is written as silence of its length, with hard cuts and no fades; where the stream's whole checksum of the audio holds, the audio stays; a cut frame whose checksum cannot be compared is left out; a WavPack file whose correction file alone is damaged stays as it is (the user, 2026-12-30). The other packs stay as decoded.
  - Scored with the state of 0.6 on 2026-12-29: WAVE 137 of 137 files at 100%, AIFF 100 of 100, AAC 182 of 182, Ogg Vorbis 79 of 79, Opus 118 of 119 (99.16%), MP3 238 of 240 (99.17%), ALAC 98 of 101 (99.01%). With the silence, on 2026-12-30: FLAC 98.95%, WavPack 97.64%, Monkey's Audio 98.05%.
- **Coding figures and fields left from 0.6:** Planned, with 0.7. What 0.6 left open:
  - AAC's "Coupling Switching" and "Coupling Gain" of the coupling channel elements, and the "Noise Level" of noise substitution (survey rows of [coding-graphs.md](design/coding-graphs.md#the-survey); the unit of the noise level is the lead's decision);
  - WMA Voice's gain series (the same survey; its unit is the lead's decision);
  - DTS coding statistics by an entropy pass, which read the core's optional information beyond its flags and the Rev2 auxiliary data chunk ([dts.md](formats/dts.md#not-covered));
  - `IsSyncSample` from Matroska ([architecture.md](architecture.md#routes-between-parsers));
  - the fields of MPEG1WAVEFORMAT in ASF, shown today as bytes ([asf-wma.md](formats/asf-wma.md));
  - the `Measured` line of a cut mp3HD file, which leaves out the lost samples past the last MP3 frame.
- **WMA Professional 32 kbit/s, further coding graphs:** Planned, with 0.7 (survey rows of [coding-graphs.md](design/coding-graphs.md#the-survey)). The stereo parameters by band (level, correlation and phase, the counterpart of parametric stereo's in HE-AAC v2) and the coding-domain bands by kind per frame.
- **WMA Voice: what the filter investigation left:** Planned, with 0.7 (moved there by the lead on 2026-12-15, since it changes the decoder that the closed filter investigation kept as it is). Part of it is settled by the differences from Microsoft's decoder fixed in 0.6 ([development.md](development.md#where-our-samples-differ-from-microsofts)): the tilt correction flag is ignored, and the whole end of a packet is kept (no superframe reads as "music" from old cache bytes). What the old item listed and the filter investigation did not settle; the decoder still lacks:
  - decoding the denoise strengths 12 to 15 that FFmpeg refuses, as Microsoft's decoder does (decided by the lead, 2026-12-07; the decoder refuses them now, `VoiceParameters.cs`; Microsoft's output does not depend on the strength on seven frame types);
  - the start-up after a silence;
  - bit 1 of the flags, which decides together with the postfilter flag whether today's decoder filters, and what version 11 changed, now that the comparison with Windows Media 9 shows where the decoder reads the format as Microsoft's first one did ([Older versions of Windows](design/wma-voice-decoding-microsoft.md#older-versions-of-windows)); the reference is the latest behavior (the lead, 2026-12-24);
  - the DC filter, which the decoder applies above level 8 as FFmpeg's does and today's Windows does not: whether an encoder's file has such a level, and then ignoring it as the tilt correction flag is ignored;
  - the figures of `wmav_8.wma`'s samples (Microsoft writes 115,515, aligned with the analyzer's from Microsoft's block 127) as the reference of a reader of the music superframes.
- **WMA: damaged input against Microsoft's decoder, what is left:** Planned, with 0.7, carried from the damaged-input work of 0.5 item 6 ([development.md](development.md#damaged-input)):
  - Microsoft's rule for a corrupt frame that it decodes and the analyzer takes as invalid;
  - WMA Voice, whose decoder's PCM is not Microsoft's and whose Source Reader stops at the first damaged object.
  - positions after a lost packet (found 2026-12-24, on main for every WMA Professional stream): the frames that lie wholly in the lost packet are neither written nor counted as lost, so what follows is placed that many frames early. In `derived-windows-wma10pro-stereo-44k-128-object-lost.asf` it is 10,240 samples (5 frames) early, so 12,288 samples are missing where 2,048 are counted; one packet of a VBR file at quality 98 holds up to 25 frames of 2,048. The number of frames a packet held is not in the file. The packets' presentation times, which the reader does not use, are not on frame starts (354, 592 and 814 ms, about 0.6 of a frame off), and their differences give the number only by rounding (within half a frame).
- **AAC in LATM and LOAS:** Planned. The transport of broadcast AAC ([planned.md](formats/planned.md#aac-in-latm-and-loas)).
- **eSBR in HE-AAC (ISO/IEC 14496-3:2019, Amendment 7:2018 of the 2009 edition):** Planned, with 0.7 (the lead, 2026-12-06). Every SBR extension read in turn, `bs_extension_id` 3 (EXTENSION_ID_ESBR) named and its `esbr_data()` read, (its fields are those USAC's eSBR already reads: SBR preprocessing and, per channel or shared by a coupled pair, the patching mode, oversampling and pitch in bins, padded to at least 6 bits), and the harmonic transposer and preprocessing decoded with USAC's eSBR code, with hand-built fixtures, since no encoder known to write it is at hand ([aac.md](formats/aac.md#not-yet-covered)).
- **The other AAC object types:** Planned, with 0.7, kept there by the lead on 2026-12-05 (no encoder in use is known for most, and they are built from the specifications alone). AAC SSR, scalable and ER AAC scalable, ER BSAC, error protection and SLS, each from the specifications ([aac-main-ltp-er.md](design/aac-main-ltp-er.md#what-waits)). AAC SSR comes first, after a scoping of 4 agent-hours, with OxideAV's MIT-licensed AAC decoder (`oxideav-aac`, written from ISO/IEC 13818-7 and 14496-3) as design input (the lead, 2026-12-06). ISO's free conformance set of ISO/IEC 13818-4:2004 holds 554 MPEG-2 AAC streams (ADIF and ADTS) with reference output, 264 of them AAC SSR (listed 2026-12-30): they join the AAC conformance check with this item.
- **ELD v2 with more than two channels:** Planned, with 0.7, near its end (the user, 2026-12-30). Low-delay MPEG Surround with the tree configurations 0 to 2 (5151, 5152 and 525), which 0.6 reads as a configuration and decodes as the core alone (`decode.mps-not-applied`; [eld-mps.md](design/eld-mps.md)).
- **MPEG Surround beyond 2-1-2:** Planned, with 0.7, near its end (the user, 2026-12-30), once its conformance bitstreams were seen to be at hand. A mono or stereo stream carries data (ISO/IEC 23003-1) from which a decoder restores up to 7.1 channels. Today Encspect decodes the mono or stereo part and does not name the rest. The private repository holds the 117 streams of ISO/IEC 23003-1:2007/Amd 1:2008/Cor 3:2015 (AAC LC, HE-AAC, Layer II, Layer III and PCM), which replace all earlier sets, and the sets of 2008 and 2011 beside them; none is ever committed here.
  - First: recognized and named in every carrier (AAC, the ancillary data of Layers II and III, PCM), its configuration and frames read into nodes. For PCM, a rule strict enough that ordinary low bits are never taken for it.
  - Then: decoded, together with the item above, whose low-delay variant shares the tree configurations. The inserts hold no reference output: the standard's test compares with a reference decoder instead. Encspect's decode is checked on the parts it shares with the built 2-1-2 upmix, on test signals whose result follows from the standard, and against ISO's reference software (Amd 2:2008 with its Cor 4:2013) as a black box whose source nobody reads (the user, 2026-12-30).
  - Sources: ISO/IEC 23003-2:2018 Annex B and ISO/IEC 23003-1, as for the 2-1-2 tree.
  - Check: the ten streams of ISO/IEC 14496-26:2024 Table 106 over these trees, public with their reference waveforms, which also hold smoothing, one ICC, arbitrary downmix gains, bsQuantMode 1 and 2 and both kinds of temporal shaping. They are downloaded, never committed; the committed fixtures are the project's own.
- **Test files from LX-AAC:** Planned, with 0.7 (the lead, 2026-12-29). LX-AAC (XxKelvinx/LX-AAC, MIT, 1.0.0 of 2026-12-29) is a new AAC-LC encoder; no file of it has been made or analyzed yet.
  - A few fixtures from its command line program (M4A) and its library (ADTS), mono, stereo and 5.1, with the release named.
  - A check that no LX-AAC file, with or without its MP4 tool atom, is named as another encoder's, the traits of Fraunhofer's encoders included.
  - From its documentation and source: the program writes "LX-AAC 1.0.0" as the MP4 tool atom, and no name or version was found in the stream, so an ADTS file is expected to stay unnamed.
- **MPEG audio: rare damage that is still measured:** Planned, with 0.7 (the user, 2026-12-30, moved from 0.6). Cases left open by the traces, in which samples more than 4 LSB of 16 bits off are measured ([measured-bound.md](design/measured-bound.md#mpeg-audio-as-built)):
  - a first frame damaged to one channel makes the whole file mono;
  - a damaged protection bit can select a table that does not exist;
  - free format's first and last frames;
  - a flipped bitrate bit in a VBR file;
  - a lost frame before an mp3PRO header whose tables cannot be built;
  - an untraced Layer III case in `external-helix-r11-vbr.mp3`;
  - a lost frame 36 of `external-musicmatch10-mp3pro-44k-cbr32.mp3`, 4.8 LSB in the first frame after the span, which a smaller chirp tolerance does not change.
- **MP3X:** Planned, with 0.7 (the lead, 2026-12-29), started after 0.6: the source of its encoder and decoder was published on 2026-12-30. An experimental extension to MPEG-1 Layer III, announced on HydrogenAudio on 2026-12-29 with LAME-X 4.1.3; no file of it has been analyzed yet, and what follows is the announcement's.
  - Plain decoders play the Layer III core at its full rate (32, 44.1 or 48 kHz); an MP3X decoder adds the upper spectrum in the MDCT domain, where mp3PRO uses SBR over a core at half the rate.
  - The extension data lies in the frames' ancillary data, about 21 bytes per frame at 44.1 kHz with a CRC-16, and the Xing or Info header carries an identifier.
  - It is not final: its author stated on 2026-12-31 that MP3X is neither finalized nor locked, and that the audio quality has already improved since the first implementation. The published source is therefore a snapshot, and files of different versions may differ in their format.
  - First recognizing and naming it, by signs that are likely to outlast such changes, with a check that no MP3X file is read as mp3PRO or MP3+V; the test files name the encoder version that wrote them. If the source shows no such sign, recognizing waits too. Decoding it once the format is stated final.
  - The license decides how it is built: LAME and mpg123, which its encoder and decoder extend, are LGPL, so without a specification or a permissive source it takes the clean-room split.
- **SBR's noise and sinusoid indices across a gap:** Planned, with 0.7 (a candidate from the review of the SBR gap fixes, 2026-12-13). Both indices restart at a gap (`SbrChannel.cs`), so after a gap the noise-floor passages match the undamaged decode in level (within about 1 dB) but not in waveform ([aac.md](formats/aac.md#not-yet-covered)). Where the number of lost frames is known, both indices would advance over them instead.
- **AAC noise substitution in one channel of a pair:** Planned. A finding for ISO/IEC 14496-26:2024 7.4.1.2.2.16, which forbids NOISE_HCB in only one channel of a band whose ms_used flag is set or under ms_mask_present 2, with a fixture and finding coverage; queued 2026-12-07 from the citation audit.
- **ISO/IEC 14496-3:2019/Amd 1:2026 in AAC:** Planned, with 0.7 (the lead, 2026-12-13). The amendment ("Media authenticity and immersive interchange format", published 2026-12-09) adds to AAC's syntax beside USAC's media authenticity (below). The amendment's text is at hand (2026-12-16), and the type, payload and clauses below, first taken from the catalogue summary, are checked against it. The item:
  - audio object type 47 (AAC IIF), the Immersive Interchange Profile that contains it (1.5.2.1, Table 1.3) and the extension payload types `EXT_AUTH_DATA` and `EXT_ADD_TYPES` (with its 4-bit `extension_type_add`, Table 4.148) named, which read as reserved today, and the AudioSpecificConfig case of object type 47 (`iif_specific_config`, 1.6.2.1.23);
  - the Media Authenticity payload (4.5.2.17) read into nodes;
  - how much of AAC IIF (4.4.2.10, 4.5.2.18, 4.6.21, Annex 4.C) to read, decided first.

  The docs cite the amendment by clause.
- **USAC media authenticity:** Planned. ISO/IEC 23003-3:2020/Amd 2:2026 adds usacExtElementType 15 (ID_EXT_ELE_AUTH_INFO) with authExtension() (7.19), and states 5 to 14 as reserved for ISO/IEC 23008-3 (MPEG-H) and 128 and up as outside ISO scope: the parser names these types in the USAC citation fixes of 0.5 and reads authExtension()'s fields into nodes in 0.7 (no verification of the signatures, which the amendment leaves outside the decoder). MPEG-H's counterpart, ISO/IEC 23008-3:2026/Amd 1:2026 (the MHAS packet types), goes with the MPEG-H parser.
- **Dolby TrueHD as IEC 61937 MAT bursts in WAV:** Planned. The MAT frames unpacked for the TrueHD parser, from a clean-room description ([planned.md](formats/planned.md#dolby-truehd-as-iec-61937-mat-bursts-in-wav)).
- **E-AC-3 enhanced coupling, the two specifications compared:** Planned, with 0.7 (the lead, 2026-12-06). A comparison of 3 agent-hours of ATSC A/52:2018 Annex E, which the decoder follows (angles and chaos values), with ETSI TS 102 366 (V1.4.1 leaves those bits reserved, and Dolby's decoder rebuilds amplitudes only), to settle which text a decoder should follow ([ac3.md](formats/ac3.md)).
- **Stated loudness of the moment and portable device gain as graphs:** Planned. The short-term and momentary loudness and true peak of E-AC-3's and AC-3's EMDF payload 1 and the portdrc gain of payload 4 as series over time (survey rows of [coding-graphs.md](design/coding-graphs.md#the-survey)); both are read into nodes already.
- **TAK 1.0 and 1.1.1: fixtures and the codec 0 decoder:** Planned. Encodes of Takc 1.0 and TAK 1.1.1 Beta 1 at their presets, so the header reading, the "TAK 1.0" naming and the last frame info object rest on files of known origin; then the decoder of codec 0 (TAK 1.0), from the clean-room description extended to it (the lead, 2026-12-01; [planned.md](formats/planned.md#tak-10-and-111-fixtures-and-the-codec-0-decoder)).
- **TAK's paired channel types as series:** Planned. The channel table's paired types of codec 4 as a coding graph ([coding-graphs.md](design/coding-graphs.md#optimfrog-and-tak-new-in-the-re-survey)).
- **The emphasis field as a coding graph:** Planned, with 0.7 (the survey row of [coding-graphs.md](design/coding-graphs.md#mpeg-audio-all-layers): "Emphasis", a category series of the frames' values, for every MPEG audio layer). A follow-up of the de-emphasis built in 0.6, a step of its own since it adds a series to every MPEG audio report and so changes every MPEG golden.
- **The MPEG-2 audio conformance set of ISO/IEC 13818-4:2004/Amd 2:2005:** Planned. The amendment's electronic insert (bought by the lead, so private: fetched from the private repository like the private MP3 samples) holds the streams of the public set and more, among them MPEG-2 Layer III at 16, 22.05 and 24 kHz (l3-test40 to l3-test46) and l2-test36 and l2-test37, each with its reference output: they join the MPEG PCM conformance check under the criterion of 13818-4:2004 7.4.
- **Specification coverage audits:** Planned, with 0.7 (the lead, 2026-12-08). Each standard Encspect implements is walked from the text to the code: every syntax element of its tables, every normative constraint and every decoding process is traced to where the code reads it (the node), checks it (the finding code, or why none), decodes it and tests it (fixture or conformance stream), or to a documented "not covered". Then a script checks the reverse: every clause and table cited in the code and docs names a row. The matrices cite clauses and tables only and stay private; the gaps they find become fixes, new findings and "not covered" lines in the format docs. In order: ISO/IEC 11172-3 and 13818-3; 13818-7 and 14496-3; 23003-3 with 23003-1 as far as MPEG Surround 2-1-2; 14496-1 and 14496-14; then 23003-4, 23091-3 and 23001-7. One standard per pass, each with a fix review; from then on, a new format's design brings its matrix.
- **The Columns window:** Planned, with 0.7 (the lead, 2026-12-13). A modal window that reorders, adds and removes the file list's columns. Reordering the columns, which the grid of 0.5.5 does not offer by drag, comes back through it, and so does fitting the default window's columns to its width.
- **Columns the user chooses:** Planned, with 0.7, through the Columns window. Which columns the file list shows, with columns that merge the tag formats ([planned.md](formats/planned.md#columns-the-user-chooses)).
- **Decoding the listed files after the analysis:** Planned, with 0.7, with the Columns window. A second step in the file list (the lead, 2026-12-25): once the structure of the listed files is analyzed, as now, their audio is decoded, verified and measured in the background.
  - A setting, off by default, beside Include Subfolders. It changes the rule that the file list never decodes ([decoders.md](design/decoders.md)) only where the user turns it on.
  - The rows in view come first; the status bar shows the progress, Stop cancels, and opening another folder cancels the run before it.
  - New columns to sort by, through the Columns window: Verified, Spectral Cutoff, Loudness and Peak. They are figures with a unit and a basis, never a verdict about the audio.
  - The summary cache notices only a change of a file's size, date, ID, first or last 64 KiB, so damage in the middle leaves an old result standing: the list says when a file was verified and has a command to verify it again.
  - To be decided in its design: whether the waveform and spectrogram are stored too, so that opening a file needs no second decode, and how many files are decoded at a time.
- **MP4 boxes for audio that are not read yet:** Planned. From the check against ISO/IEC 14496-12:2026 (2026-12-30), in this order:
  - default and compact sample groups (`csgp`), so that a dependent xHE-AAC unit in the default group is reported, and whether a track without a sync sample box counts as one in which every sample is a sync sample (first checked on real files)
  - version 1 of the channel layout box, the downmix box `dmix`, the DRC boxes of the sample entry
  - identified media data (`imda`) and compressed movie boxes, read instead of only named
  - the extended language tag (`elng`), track kinds and labels, the track references with their track IDs, preselections, restricted and incomplete audio entries

### 0.8: More containers and documented formats

First what the existing parsers and decoders read (containers and simple headers), then codecs with a specification or permissive code, the most straightforward first.

- **CAF:** Planned. Apple's Core Audio Format ([planned.md](formats/planned.md#caf)).
- **MPEG transport and program streams:** Planned. Their audio streams handed to the codec parsers ([planned.md](formats/planned.md#mpeg-transport-and-program-streams)).
- **Sun AU, VOC, IRCAM and NIST SPHERE:** Planned. Small headers and the encodings they name ([planned.md](formats/planned.md#sun-au-voc-ircam-and-nist-sphere)).
- **DSF and DSDIFF:** Planned. The DSD files of SACD rips and downloads ([planned.md](formats/planned.md#dsf-and-dsdiff)).
- **AMR and AMR-WB:** Planned. With a decoder following opencore-amr ([planned.md](formats/planned.md#amr-and-amr-wb)).
- **MPEG-4 ALS:** Planned. The ALS configuration and frames ([planned.md](formats/planned.md#mpeg-4-als)).
- **LC3 and LC3plus:** Planned. The codec of Bluetooth LE Audio, following liblc3 ([planned.md](formats/planned.md#lc3-and-lc3plus)).
- **Shorten:** Planned. From Tony Robinson's technical report ([planned.md](formats/planned.md#shorten)).

### After 0.8

In this order; the work beside the formats finds its place when 0.8 is done.

**A second way of checking** (the lead, 2026-12-27): a format whose only detailed source is FFmpeg is built only where the decoded audio can be checked against something else: the maker's own software (also old software in a virtual machine the lead sets up), an independent second decoder, the original of a lossless file, or checksums over the audio. FFmpeg departs from standards and reference decoders in places, and a decoder that knows nothing else would copy its flaws. Until such a way is confirmed, the format is not started; where none is known, it is under [Not planned](#not-planned).

- **AC-4:** Planned. Raw AC-4 and its MP4 entry ([planned.md](formats/planned.md#ac-4)).
- **MPEG-H 3D Audio:** Planned. MHAS packets, the configuration and its MP4 entries ([planned.md](formats/planned.md#mpeg-h-3d-audio)).
- **The AC-4 and MPEG-H decoders:** Planned. After their parsers, each with a design of its own ([planned.md](formats/planned.md#ac-4)).
- **Formats without a specification, with a second way of checking:** Planned. ATRAC1, ATRAC3 and ATRAC3plus, RealAudio with ACELP.net, TwinVQ, QDesign Music and OSQ, each clean-room and each only once its second way is confirmed ([planned.md](formats/planned.md#formats-without-a-specification)).
- **Game and console audio:** Planned. XMA, XMA2 and xWMA first, whose audio the WMA decoders read, then ADX, HCA, BRSTM, VAG, FSB and Bink Audio, under the same condition ([planned.md](formats/planned.md#game-and-console-audio)).
- **HALAC:** Planned. Starts once the source of the format the current releases write is published or the format is stated stable ([planned.md](formats/planned.md#halac)).
- **HXLC:** Planned. Starts once the author states the format frozen, written from its bitstream description, never from the LGPL or GPL code (the lead, 2026-12-01; [planned.md](formats/planned.md#hxlc)).
- **OAC, the Open Audio Codec:** Planned. The Alliance for Open Media's successor to Opus; starts once its bitstream is stated frozen and a file format for it is defined ([planned.md](formats/planned.md#oac)).
- **TOLA:** Planned. A lossless codec from 2026 with MIT-licensed source; starts once its format is stated stable and files of it are in use ([planned.md](formats/planned.md#tola)).
- **Decoding Opus HD:** Planned, after its specification is final (the lead, 2026-12-25). The extension layer that adds bands above 20 kHz, at up to 96 kHz, and finer quantization to Opus. libopus 1.6 has it as an experimental feature that its default build leaves out, and the draft is still under review; its official test vectors with reference output would check a decoder. Until then the layer is named, not decoded (0.6).
- **Several audio files in one file:** Planned, after 0.8 (the lead, 2026-12-24). Files appended to each other, a TAR archive, a disk image or a game's data: one mechanism for all of them, no list of archive formats and no use of the file extension.
  - Today (tried on ten TAR archives and a ZIP archive with stored files): one format is chosen for the whole file. An MP3 beside other files is analyzed and the rest is leading junk or trailing data, two MP3s with equal settings are one stream of double length, and M4A, Ogg and WAV behind other bytes are not found. The other formats considered stand only in the detection's alternatives.
  - The search: the byte ranges no stream, tag or container accounts for (the whole file where no parser recognizes it) are searched for the start of other audio, by strong evidence only: a valid header with plausible sizes or a checksum, or a chain of frames. Work and memory are bounded.
  - The report: one warning that names each find's format and offset and says which one was analyzed.
  - MP3 streams in a row: a VBR header frame (Xing, Info or VBRI) in the middle of a stream starts a new stream, so that each part has its own length, bitrate, encoder and gapless figures. Two streams joined without one can't be told from one stream, nor stray bytes between them from damage.
  - Afterwards: each find analyzed in full and shown as a file of its own.
  - A short design comes first.
- **A closer look at the decoded audio in the GUI:** Planned, after 0.8 (the lead, 2026-12-27). Figures and pictures only, never a verdict; a short design comes first.
  - Zooming into the waveform down to single samples: the samples as points, the oversampled curve the true peak is read from between them, drawn with room above full scale, and marks where samples clip or the true peak exceeds full scale. The analysis keeps the smallest and largest sample of up to 1,024 columns, so the part in view is decoded again; the design says how a decoder starts in the middle of a stream and what stays in memory.
  - The spectrum of a selected range, beside the one of the whole stream.
  - Phase correlation of the two channels over time.
  - To be weighed in the design: clicks and dropouts marked in the waveform, if a definition can be cited and holds on test signals.
- **Traces of an earlier lossy encode:** Planned, after 0.8 (the lead, 2026-12-29). A study first, then a measurement if it holds up.
  - The idea: a lossy encoder rounds the frequency values of fixed blocks to certain steps. Where the decoded audio is cut into the same blocks at the same positions, the values cluster at those steps.
  - Expected limits, which the study checks: the traces last best where the second encode has a clearly higher bitrate; a second encode at the same or a lower one, resampling, mixing or a change of volume covers them. Another first format than the file's own means trying that format's blocks at every starting position.
  - What is reported: a figure with its basis (the share of frames whose values cluster, and at which format's blocks), never a verdict such as "transcoded", and no word where nothing is found, since a missing trace proves nothing.
  - Before it is built: a design, a work budget of its own, and test files encoded once and twice across formats, encoders and bitrates that show how often a file encoded once is taken for one with traces.
- **One page of the reference tools' differences:** Planned. A generated page of where reference tools read or decode otherwise than the analyzer ([planned.md](formats/planned.md#one-page-of-the-reference-tools-differences)).
- **The GUI closer to each desktop platform:** Planned. Places, Windows' own navigation tree, the system's file-type icons and each platform's window look ([planned.md](formats/planned.md#the-gui-closer-to-each-desktop-platform)).
- **Descriptions for the fixtures that have none:** Planned. The 1,453 manifests without a `description` (on the list in `scripts/fixtures/fixtures_without_description.json`, which only shrinks) get one each, written from the fixture's generator or the docs and never guessed, one format family per pull request; the fixture READMEs then list what each tests ([development.md](development.md#fixture-readmes)).
- **A shorter development page:** Planned, as Encspect approaches its final version. [development.md](development.md) keeps what a reader outside the repository needs: what Encspect can and cannot do, and briefly why ([planned.md](formats/planned.md#a-shorter-development-page)).
- **A final review of every implementation:** Planned, as the last of the formats is done. The parsers, decoders and measurements profiled for where their time goes, with faster algorithms only from published papers and permissively licensed code (FDK AAC stays out), and the code checked for duplication across formats and for optimizations that apply generally. Its list of walks to speed up: the USAC walk (the arithmetic decoder's context hash search and the two passes, about 1.9 times the plain AAC LC walk of the same bit rate), the ER AAC walk with Huffman codeword reordering and the DTS core's entropy pass.
  - What the tidying looks for, what must stay the same and which exceptions hold is in the [checklist](design/code-review-checklist.md) (the lead, 2026-12-26). A reviewer lists the findings, another agent makes the changes, one project per pull request.
  - One structure for the code (the lead, 2026-12-25): whoever knows one format's project finds their way in every other. Today the same thing sits in different places under different names: mp3HD's descriptions are in `Mp3Hd/ExplainMp3Hd.cs`, MP3+V's in `ExplainPlusV.cs` at the project's root although `PlusV/` exists, the MPEG-2 extension's in `Extension/ExtensionExplain.cs`; AAC and WMA keep more than 60 files each in one folder.
    - The layout is written down first, in [architecture.md](architecture.md): which folders a format project has, when a codec variant or extension gets a folder of its own (and then all its files are in it: syntax, tables, descriptions, its part of the parser), how files and classes are named, one main type per file, the namespace that of its folder.
    - Clean code by .NET's own conventions: Microsoft's naming and design guidelines, names that say what a thing is, methods and classes with one job, no duplicated logic, no dead code, nullability and access as narrow as possible. Files of 1,500 lines and more are split where they hold several jobs; tables of format data may stay long. Where a kernel is written out for speed or determinism, it stays so, with a comment that says why.
    - No abstraction for its own sake: an interface, a base class or a layer comes in only where two real uses need it.
    - Nothing changes in behavior: every golden report and every PCM hash stays the same. Files are moved in commits of their own, apart from changes of the code, so their history stays readable. The tidying comes before the profiling, one project per pull request.
    - It stays that way: what a tool can check (naming, unused code, file and namespace matching) is switched on in `.editorconfig` and the build, and a test holds the layout, so a new format follows it from the start.

## Not planned

Each parked item carries the trigger that would bring it back; the last entries were never planned and carry the reason they stay out.

- **MP3PROSurpass in the mp3PRO cross-check** (dropped by the lead on 2026-12-26): it probably rests on the same findings as Encspect's decoder and as the mpg123 patch of the same author that the cross-check runs, so it would confirm nothing new. **Trigger:** a sign that it decodes something differently from the patch.
- **The place in mp3PRO's noise table after a frame whose length is unknown** (no element, a failed read; decided by the lead on 2026-12-26): on `gap-span` and `damaged-elements` it is all that differs from MusicMatch Jukebox 10, whose own place there is not the undamaged stream's either. The noise is generated, has the right level either way and is no part of what the stream codes, so it need not be the same. **Trigger:** a file in which the difference is more than the noise's place.
- **CELT folding detected in decoded audio** ([spectral-analysis.md](design/spectral-analysis.md#step-9-continued-celt-folding), trial of 2026-12-27): visible on CELT's own transform (116 of 180 Opus encodes of 30 recordings found), but the detector takes HE-AAC's band replication for it (26 of 56 HE-AAC files; none of 330 others), and an Opus stream states its folded bands exactly. **Trigger:** a user asks what a 48 kHz lossless file was made from, or another measurement needs a codec's frame grid; then a repaired rule and a second trial first.
- **Older lossless compressors and speech codecs** (the lead, 2026-12-27; planned as a group until then): nobody has asked for one, and most have neither a specification nor files in use. **Trigger:** a historically important one with a second way of checking; LPAC, the forerunner of MPEG-4 ALS, and DSP Group's TrueSpeech of older Windows versions are looked at first.
- **Nellymoser, Rhetorex ADPCM and ADPCM IMA Citrix** (the lead, 2026-12-27): FFmpeg is their only detailed source and no second way of checking the decoded audio is known. A format tag met in a container that is read is still named. **Trigger:** such a way is found, or a user brings files.
- **32-bit builds (win-x86, linux-arm):** the release builds six 64-bit targets; Windows 11 has no 32-bit edition and Windows 10 support ended in October 2025; each target costs a release and nightly runner, a NativeAOT build with its native libraries and proof of byte-identical reports. **Trigger:** a user asks for one; the cheap version is the CLI alone (the user, 2026-12-19).
- **Writing FLAC frames whose channel count or bit depth changes mid-stream** ([flac.md](formats/flac.md#decoding)): they are decoded and checked by the MD5, but the output keeps the first layout, so they are neither written nor measured. Writing them needs a sink contract with a format change mid-stream (output, writers and measurer). **Trigger:** their audio has to be written or measured.
- **Decoding WMA Lossless frames with arithmetic coding or LPC** ([asf-wma.md](formats/asf-wma.md#decoding-lossless)): today they are reported and left as a gap. No source describes their reconstruction: FFmpeg, the only detailed source, does not decode either, and no test file uses them. Microsoft's own encoder was asked (run 46789144616 of `windows-wma-lossless-flags.yml`: 48 encodes, 1,656 subframes, none with either flag; [development.md](development.md#wma-lossless-encoder-flags)), and again with the encoder's documented properties (a matrix of 1,316 encodes through Media Foundation's Sink Writer, 474 of them Lossless (406 files, 19,248 subframes, none with either flag); real music at complexity 50, 75 and 100 in a 60-second stereo file each, none; [development.md](development.md#wma-encoder-properties)), so the trigger needs another encoder or a file in the wild. A black-box probe with Microsoft-encoded files changed in one frame (run 48698351174 of `windows-wma-decode.yml`, Windows Server 2025 24H2 10.0.26100.33828; [development.md](development.md#wma-lossless-lpc-and-arithmetic-coding-probe)) showed that Microsoft's decoder applies LPC (its output follows the coefficients, which are fixed-point numbers with the scaling's fractional bits) and that a frame with the arithmetic coding flag set, the rest of the subframe left in the original coding, is dropped with the frames up to the next seekable packet, as an invalid frame is (whether it supports arithmetic coding is not determined); a targeted-signal run of the encoder (run 48702609304 of `windows-wma-encoder-matrix.yml`: synthetic signals a short-term predictor could win on, 1,142 encodes, 1,008 files, 42,177 subframes, in each single setting of the encoder's documented properties that it accepts (52 of 77), one at a time, no combinations) found no LPC and no arithmetic coding either ([development.md](development.md#targeted-signals-through-the-lossless-encoder)); the LPC filter itself is not yet determined, so LPC decoding would need more probes of the same kind or a source. **Trigger:** a real file that uses either mode, and a usable source: a description, permissively licensed code, or a route the pending legal opinion clears.
- **Parallel decoding** ([parallel-decoding.md](design/parallel-decoding.md), approved and deferred), with the measurer on its own thread. **Trigger:** a decoder that misses its speed target after its speed pass ([lossy-decoders.md](design/lossy-decoders.md#speed-targets)), or analysis times users report.
- **The detection pre-check** ([detection-precheck.md](design/detection-precheck.md), kept as a record). **Trigger:** detection becomes a bottleneck.
- **The library as packages** ([library.md](library.md)). **Trigger:** the milestones no longer extend the library's contract.
- **Harmonic SBR after the MPEG Surround upmix (stereoConfigIndex 3)** ([usac.md](design/usac.md#as-built-mpeg-surround-2-1-2)): refused with `decode.not-possible`, "harmonic SBR after the MPEG Surround upmix (stereoConfigIndex 3) is not defined by ISO/IEC 23003-3" (decided by the lead on 2026-12-09). The standard defines the transposers on the core coder's time-domain signal (7.5.3.1, 7.5.4.1) and runs the upmix before stereo SBR (7.11.2.7, Figure 25); 8.2 puts no restriction on harmonicSBR, and Table 187 has it off in every `Mps` conformance stream; libxaac, the only reference, gives frames of sbrPatchingMode 0 no high band there. **Trigger:** a decoder other than libxaac, run as a black box, decodes such a stream, or a corrigendum defines it. **Candidates checked (2026-12-09):** FFmpeg 8.0.1's native USAC decoder implements neither eSBR nor MPEG Surround 2-1-2 and fails on every stream of the family; libfdk-aac 2.0.2 (built from source, run through a small harness) decodes the index 3 conformance streams equal to libxaac within 0.5 LSB and the harmonic conformance streams of index 0, so it could serve, but no encoder writes harmonicSBR 1 with index 3 and the streams derived here by flipping the configuration bit and inserting the frames' patching fields were rejected by it even at index 0, so no valid stream exists to run; Windows Media Foundation and Apple's `afconvert` were not tried, since they need the same stream and a CI run per platform.
- **A lighter run on a push to main:** only what the pull request did not run. **Trigger:** the runner queue still holds pull requests for hours after the scoped unit tests.
- **The official-decoder runs on the Intel and arm64 Windows images** (the Windows column runs on x64 only). **Trigger:** a difference that depends on the build.
- **A script that repeats the black-box confirmation of FFmpeg's highest FLAC orders** ([flac.md](formats/flac.md)). **Trigger:** a new FFmpeg release whose highest orders need confirming.
- **Companion files grouped in the file list:** a WavPack `.wvc` or OptimFROG `.ofc` as a child row of its main file, later other files that belong together ([gui.md](gui.md)); moved into 0.6 on 2026-12-10, and out of it when the file list took TableView, which has no child rows (the lead, 2026-12-13). **Trigger:** a grid with child rows.
- **A macOS app bundle and a Linux `.desktop` file,** so the icon shows in the Dock and under Wayland ([development.md](development.md#the-app-icon)). **Trigger:** a release that ships an app bundle or a desktop entry.
- **`lame_enc.dll` builds** of CDex, Audiograbber, dBpoweramp and Exact Audio Copy ([development.md](development.md#encoders)). **Trigger:** a front end's older DLL can be pinned at a stable address and differs from the LAME releases covered.
- **PsyTEL AACenc 2.x fixtures,** for the encoder detection of AAC files of its time. **Trigger:** written consent from its authors.
- **Compaact! 1.2.1 fixtures** (AAC in MP4, 2003 to 2004): a GUI installer that is hard to run under Wine. **Trigger:** real files from it, or a way to run it that can be repeated.
- **HomeBoy hb_aacenc 0.5 and mbaacenc 0.3 fixtures** (AAC from the ISO reference code): little real-world volume and no stated terms for their output. **Trigger:** real files from them, or terms that allow committing their output.
- **SoftEncode AC-3 1.0 demo fixtures** (Sonic Foundry, 1998): a GUI-only demo with unknown limits and no stated terms. **Trigger:** real files from it, or terms that allow committing its output.
- **The DFT-based harmonic transposer of USAC eSBR** (eSBR 3e, moved here by the lead on 2026-12-06, #471; [usac.md](design/usac.md#esbr-3e-the-dft-based-transposer-not-built)): libxaac uses it only with a decoder option, no stream selects it, and the QMF-based transposer equals every conformance reference. **Trigger:** a stream, or a user's file decoded with `esbr_hq`, whose PCM the QMF-based transposer misses.
- **PASC told apart from MPEG-1 Layer I** ([pasc.md](design/pasc.md)): nothing checkable separates them in a plain stream (the `.mpp` files of DCC-Studio are read since 2026-12-25, by their layout). **Trigger:** real DCC-Studio `.mpp` files or recorder transfers with a clear origin and terms that show what the Layer I fixtures do not.
- **TTA's password-protected streams:** the decoder refuses them and says so; how passwords would reach the decoder and the front ends is sketched in [tta.md](formats/tta.md#not-covered). **Trigger:** users ask for it with real files.
- **Decoding limits that wait for files:** sources exist, but no test file does. **Trigger:** real files of the kind, or an encoder that writes them.
  - DTS core channel arrangements 10 to 15 and user-defined ones (TS 102 114 defines them);
  - Monkey's Audio versions outside 3.80 to 3.99 and 4.11 (the SDK is BSD);
  - TAK codecs 1 and 3, the experimental and the lossyWAV codec (the clean-room description, extended from FFmpeg's decoder); codec 3 is written by TAK 2.1 beta releases, which a HydrogenAudio member may provide. Codec 0 moved to the plan's work after 0.6 (the lead, 2026-12-01).
- **An OptimFROG decoder:** the coding is closed, so streams are read at header level and checked by their block CRC-32s ([optimfrog.md](formats/optimfrog.md)). **Trigger:** its author publishes the coding or an open implementation appears.
- **What the lossy decoders leave out** ([lossy-decoders.md](design/lossy-decoders.md#what-each-decoder-covers)): AAC Main with frames of 960 samples (its predictor limit is given for 1,024 lines), USAC's time-warped MDCT (which the Baseline USAC and Extended HE AAC profiles forbid, ISO/IEC 23003-3:2020 8.3.14), E-AC-3 at a reduced sample rate and AC-3 with bsid 9 and 10, every decoder-side gain but Opus's output gain, Opus packet loss concealment and forward error correction, the Musepack SV4 to SV6 streams libmpcdec 1.2.6 refuses, the WMA cases the parsers leave open, and Dolby's object audio. **Trigger:** the condition the design states for each: a free source, a design of its own or a clean-room supplement.
- **TrueHD and MLP stereo coding of presentations of more than two channels** ([coding-graphs.md](design/coding-graphs.md#stereo-coding-the-design-2026-11-19)). **Trigger:** a committed file whose larger presentation carries matrices, or a user's request.
- **Each ADPCM and PCM variant as a format of its own.** **Reason:** WAV and the containers name their codings.
- **MXF and AVI.** **Reason:** both are video containers.
- **Sequenced formats** (MIDI, tracker modules and chiptunes; [history.md](history.md#dropped-plans)). **Reason:** a different domain from bitstream and encoder analysis.
- **Codec and container combinations no known writer produces.** **Reason:** routing what nobody writes costs code and fixtures for no file.
