# Stated gain and loudness: the design of the 0.6 plan item

Status: decided by the lead on 2026-12-23 ([Decisions](#decisions)); pull requests 1 (the DTS series), 2 (the record and the writers) and 3 (tags) are built, the others are not. It designs "Stated gain and loudness" of [plan.md](../plan.md#06-stated-loudness-and-the-mp3-extensions), whose scope is in [planned.md](../formats/planned.md#stated-gain-and-loudness), and takes over what [drc-loudness.md](drc-loudness.md#the-line-to-06-and-to-measurements) left to 0.6. As of origin/main `8416de6a4`.

## In short

- **One record per stated value:** `StreamInfo.StatedLevels`, a list of `StatedLevel` in the core library: what the value is, its value in hundredths of a dB, its reference level, track or album, the field it came from and that field's node.
- **A claim, never a result:** the values stand beside the measured loudness. No difference, no choice between contradictory claims and no verdict is drawn, and no decoder applies them (Opus's output gain excepted, as today).
- **Tags reach the stream as claims,** the way encoder claims and gapless claims do: a tag parser puts them on its `TagProbe`, the host attaches them. No parser references another.
- **Gains that change with the signal** (dynrng, compr, RANGE, nuDRCCode, uniDrcGain) stay series and never become entries.
- **New to read:** `R128_TRACK_GAIN` and `R128_ALBUM_GAIN`, RVA2 and RVAD, the iTunNORM words, MP4's `ludt`, E-AC-3's EMDF payloads 1 and 4; the "DRC Gain" series for DTS's extension substream.
- **Two weak spots:** no public source defines iTunNORM, so its gain is not stated in dB until a check confirms it ([decision 5](#decisions)); ISO/IEC 14496-12, which defines `ludt`, was not at hand ([what cannot be verified](#what-cannot-be-verified)).
- **Six pull requests,** the DTS series on its own and free to go first.
- **The core's Rev2 auxiliary data chunk** (ETSI TS 102 114 5.8.3) was added with pull request 1: its dynamic range values replace RANGE in the "DRC Gain" series, and its DIALNORM_rev2aux replaces DIALNORM in the "Dialogue Normalization" statistic ([dts.md](../formats/dts.md)).

## The record

### The type

In `Core.Abstractions`, beside `StreamInfo`; the names are proposals.

```csharp
public sealed record StatedLevel(
    StatedQuantity Quantity,
    int Lowest,                 // hundredths of the unit
    int Highest,                // equal to Lowest unless the field varies over the stream
    string Unit,                // dB, LUFS, LU, dBFS or dBTP
    LevelReference? Reference,  // null where the specification gives none
    StatedScope? Scope,         // Track, Album or null
    string Field,               // as the format writes it: "REPLAYGAIN_TRACK_GAIN", "dialnorm"
    string Carrier,             // "APEv2", "bext", "LAME tag"
    Node Source,
    string Description)
{
    public bool IsApplied { get; init; }        // the decoder applied it: Opus's output gain
    public bool IsFileLevel { get; init; }      // stated for the file, not for this stream
    public LoudnessContext? Context { get; init; }
}

public sealed record LevelReference(int Level, string Unit);  // hundredths: -2300 LUFS, 8900 dB SPL
```

- **`LoudnessContext`** holds what MPEG-D and `ludt` state beside a value: DRC set ID, downmix ID, EQ set ID, measurement system, reliability. Null for every other carrier.
- **`Source`** is the field's node. Where the field repeats per frame it is the stream's statistic node ("Dialogue Normalization"), since frames are built lazily. The host resolves its path, as it does for a finding's node.
- **No measured figure is in the record,** and `StreamMeasurements` holds no stated one.

### Quantities

| Quantity | Label | Unit | Stated by |
| --- | --- | --- | --- |
| `Gain` | Gain; with a scope, Track Gain or Album Gain | dB | ReplayGain, R128 tags, LAME tag, Musepack, RVA2, Matroska, DTS dialogue normalization, Opus output gain |
| `IntegratedLoudness` | Integrated Loudness | LUFS | `bext`, MPEG-D "program loudness", `ludt`, EMDF, Matroska |
| `AnchorLoudness` | Anchor Loudness | LUFS | MPEG-D, `ludt` |
| `SpeechGatedLoudness` | Speech-Gated Loudness | LUFS | EMDF |
| `LoudnessRange` | Loudness Range | LU | `bext`, MPEG-D, `ludt`, EMDF, Matroska |
| `MaximumLoudnessRange` | Maximum of Loudness Range | LUFS (the value is coded as a loudness level, -57.75 dB upward) | MPEG-D, `ludt` |
| `MaximumMomentaryLoudness` | Maximum Momentary Loudness | LUFS | `bext`, MPEG-D, `ludt`, EMDF, Matroska |
| `MaximumShortTermLoudness` | Maximum Short-Term Loudness | LUFS | the same |
| `DialogueLevel` | Dialogue Level | dBFS (AC-3), LUFS (TrueHD) | AC-3 and E-AC-3 dialnorm, TrueHD dialogue normalization per presentation |
| `ProgramReferenceLevel` | Program Reference Level | dBFS | AAC dynamic_range_info |
| `SamplePeak` | Sample Peak | dBFS | MPEG-D, `ludt`, Musepack SV7 Max Level |
| `TruePeak` | Maximum True Peak Level | dBTP | `bext`, MPEG-D, `ludt`, EMDF, Matroska |
| `Peak` | Peak | dBFS | ReplayGain, LAME tag, Musepack title and album peak, iTunNORM: the format does not say whether it is a sample peak or a true peak |

- **The labels of the measured figures are reused** where the concept is the same ([spectral-analysis.md](spectral-analysis.md) chose them after `bext`); "Stated" in the heading keeps the two apart.
- **AC-3's and DTS's dialogue normalization are two quantities.** A/52 5.4.2.8 states how far the dialogue lies below full scale, so -31 means no change; TS 102 114 5.4.2 and 7.5.3.3 state the gain itself, so 0 dB means no change. Both nodes keep the name "Dialogue Normalization".
- **Not entries:** the mixing level and room type (AC-3, MPEG-D), which describe the studio; the LAME tag's "MP3 Gain" and the `MP3GAIN_*` items, which record a change already made to the frames; downmix gains and mix levels; the short-term loudness of one moment.

### Units and rounding

- **Integers in hundredths** of a dB, LU, LUFS, dBFS or dBTP ([decision 1](#decisions)). `bext`, ReplayGain's text and Musepack SV7 are exact in hundredths; tenths, the measurements' unit, would lose a digit the file states.
- **Finer fields round** to the nearest hundredth with halves up, as the measurements do: Q7.8 and Q8.8 (1/256 dB), RVA2 (1/512 dB), MPEG-D peaks (1/32 dB). The node keeps the exact value.
- **Peaks as amplitudes** (a fraction of full scale, or a sample on a 16-bit scale) become 20·log10 through `DetMath`, on full scale 1.0 or 32768. The node keeps the stored form. A peak of 0 has no level: no entry.
- **Text numbers** are parsed as decimal digits into integers, never through floating-point parsing in the current culture.

### Values that vary

- **A level the format repeats per frame** (dialnorm, DTS dialogue normalization, prog_ref_level, EMDF loudness): one entry. `Lowest` and `Highest` are the same where the field never changes; where it does, the report shows both ends and the statistic, which lists every value, is the source.
- **A gain that follows the signal** (dynrng, compr, dynamic_range_info, compression_value, uniDrcGain, RANGE, nuDRCCode, portdrc): no entry. Its figure is the "DRC Gain" or "Compression Gain" series, or its nodes.
- **1+1 programs of AC-3:** two entries, for dialnorm and dialnorm2.

### Limits

- **64 entries per tag and 256 per stream,** in file order. A loudnessInfoSet can hold far more (63 track and 63 album entries, each with up to 15 measurements). `StreamInfo.StatedLevelsOmitted` counts what was left out; the tree still holds every value. A field a tag parser reads past that limit still counts, as an omitted entry or as a field without a readable value.
- **"Not set" gives no entry:** `bext` 0x7FFF, Musepack 0, a LAME gain with name code 0 and a LAME peak of 0, an MPEG-D peak of 0, a DTS frame whose VERNUM is neither 6 nor 7.

## How a value reaches its stream

### The routes

- **A format's own field** (`bext`, LAME tag, Musepack, dialnorm, loudnessInfoSet, `ludt`, Opus output gain): the parser that reads it puts the entry on the `StreamInfo` it builds. A container that knows more about a codec's stream (MP4's `trak/udta/ludt`) adds its entries through `UpdateStream`, which exists.
- **A tag's field:** `TagProbe.StatedLevels`, a list like `EncoderClaims` and `GaplessClaims`. The tag parser fills it; the host carries it.
- **A tag held by a container or codec** (`ParseTag`): `ParserRouter.RunTag` adds the probe's entries to the calling context (`AnalysisContext.AddStatedLevel`), as it does for encoder claims. A codec's own tag (the OpusTags or Vorbis comment of a logical Ogg stream) stays in that codec's context, so its entries belong to the streams that codec reports and to no other.
- **A tag around the file** (ID3v2, APEv2, in front or behind) and a container's file-level metadata (`moov/udta/meta`): the host attaches the entries in its last step, where it already sets `NodePaths` and `Measurements`, with `IsFileLevel` true.
- **Tag nodes are copied for display** (`ShowTag`), so the host maps each `Source` through the same table it uses for findings before it resolves the path.
- **A ReplayGain value** is read with the spaces around it and zero characters after it removed, and is unreadable above 1,024 characters. No range is set for a gain or peak: no specification states one, and the figure is the file's claim.
- **Text values are read in one place:** `StatedLevelText` in `Core.Abstractions` reads a ReplayGain gain or peak, an R128 integer and the iTunNORM words. The tag and container parsers share it, as they share `FactText`.
- **The loudnessInfo code tables** (23003-4 Tables A.47 to A.53) move from the AAC project to `Core.Abstractions` (`LoudnessInfoTables`), because the MP4 parser needs them for `ludt` and may not reference the AAC project.
- Both new types join the lists of `Core.Abstractions` in [CLAUDE.md](../../CLAUDE.md) in the pull request that adds them.

### Several streams, several claims

- **Several audio streams in one file:** a file-level value is attached to every audio stream, marked `IsFileLevel` ([decision 2](#decisions)). It describes the playback of the file, and no field says which stream was measured.
- **Several programs or chained streams:** each keeps the entries of its own headers.
- **Order:** the stream's own entries first, then the file-level ones; inside each group by the offset of the source node. The order is a fact about the file, not a ranking.
- **The same claim twice** (a FLAC file with a Vorbis comment and an APEv2 tag that agree): two entries. Each says where it stands.
- **Contradictory claims:** all are listed; none is chosen, and there is no finding, because a tag that was written by another tool or against another reference breaks no rule. Two findings remain, where a specification itself forbids the case: a repeated `R128_*` tag, and an EMDF loudness that does not match dialnorm ([findings](#findings)).
- **A correction file** or another companion keeps its own tags' entries on its own stream.

## The carriers

"Read" means the parser shows the value today; "new" is work for this item. Sign: a gain is what a player adds, so negative means quieter.

### Formats and containers

| Format, field | Source | Unit and scaling | Reference level | Scope | Read today, node | New |
| --- | --- | --- | --- | --- | --- | --- |
| LAME tag, radio and audiophile gain | Mp3 Info Tag specification, bytes $AB to $AE | sign and 9 bits, 0.1 dB; name, originator | 89 dB SPL; 83 dB where the parser's rule for LAME before 3.95 applies | radio: Track, audiophile: Album | yes, "Radio Replay Gain", "Audiophile Replay Gain" | entry |
| LAME tag, peak | the same, $A7; stored as a fixed-point number since LAME 3.94, not as the 32-bit float the page gives | value / 2^23 of full scale | full scale | none stated | yes, "Peak" | entry `Peak` |
| Musepack SV7, title and album gain | libmpcdec r495 (BSD), `streaminfo.c` | signed 16 bits, 0.01 dB; 0 not computed | 89 dB SPL (ReplayGain) | Track, Album | yes, "Title Gain", "Album Gain" | entry |
| Musepack SV7, title and album peak | the same | sample on a 16-bit scale | 32768 | Track, Album | yes, "Title Peak", "Album Peak" | entry `Peak` |
| Musepack SV7, Max Level | the encoder's input, by its name and fixtures; libmpcdec skips it | sample on a 16-bit scale | 32768 | none | yes, "Max Level" | entry `SamplePeak` |
| Musepack SV8, RG packet gains | SV8 specification; libmpcdec r495, `mpcdec.h` (64.82) | loudness in Q8.8 dB; gain = 64.82 dB minus it | 89 dB SPL (ReplayGain) | Track, Album | yes, "Title Gain" with "Player Gain" under it | entry `Gain` with the player gain |
| Musepack SV8, RG packet peaks | the same; `mpcgain.c` | 20·log10 of the 16-bit sample value, Q8.8 dB | minus 90.31 dB gives dBFS | Track, Album | yes, "Title Peak", "Album Peak" | entry `Peak` |
| WAV `bext`, version 2, five values | EBU Tech 3285 v2, 2.3 and 2.4 | signed 16 bits, 0.01; 0x7FFF not used; valid -99.99 to 99.99, the range 0 to 99.99 | absolute (LUFS, LU, dBTP) | none | yes, "Integrated Loudness" and its four neighbors | entries |
| AC-3 and E-AC-3, dialnorm, dialnorm2 | ATSC A/52:2018 5.4.2.8, 5.4.2.16, 7.6 | 1 to 31 is -1 to -31 dB; 0 is reserved and read as -31 | full scale; a decoder plays dialogue at -31 dBFS | none | yes, "Dialogue Normalization" | entry `DialogueLevel` |
| E-AC-3, EMDF payload 1 | ETSI TS 102 366 V1.4.1 H.3.1 | 7, 8, 10 or 11 bits in 0.5 or 0.1 steps, see below | absolute | none | named, payload bytes only | nodes, entries |
| E-AC-3, EMDF payload 4 | the same, H.3.4 | portdrc, read as compr | none | none | named, payload bytes only | nodes, no entry |
| DTS core, DIALNORM with VERNUM 6 or 7 | ETSI TS 102 114 V1.6.1 5.4.2, Table 5-20 | gain, 0 to -31 dB in 1 dB steps | none stated | none | yes, "Dialogue Normalization" | entry `Gain` |
| DTS extension substream, nuDialNormCode | the same, 7.5.3.3 | gain, 0 to -31 dB | none stated | none, one per asset | yes, "Dialogue Normalization" | entry `Gain` |
| DTS extension substream, nuDRCCode | the same, 7.5.3.3 | -32 + (code + 1) · 0.25 dB | none | none | yes, "Dynamic Range Code" | "DRC Gain" series |
| AAC, prog_ref_level | ISO/IEC 14496-3:2019 4.5.2.7 | 7 bits, 0.25 dB steps below full scale | full scale | none | yes, "Program Reference Level" | entry |
| USAC and AAC, loudnessInfoSet | ISO/IEC 23003-4:2025 6.1.2.5, Tables A.47 to A.53 | peaks 20 - u/32 dB; loudness -57.75 + u/4; range by Table A.53 | absolute | track or album list | yes, "Loudness (Stated)" and its nodes | entries |
| MP4, `ludt` with `tlou` and `alou` | 23003-4 Table I.3 (the boxes); mp4ff (their layout) | the same codes | absolute | `tlou`: Track, `alou`: Album | no, an unread box | box, nodes, entries |
| Opus, output gain | RFC 7845 5.1 | Q7.8 dB | none | none | yes, "Output Gain" | entry `Gain`, `IsApplied` |
| TrueHD, the channel meaning's dialogue normalization | Dolby TrueHD (MLP), High-level bitstream description, 7 February 2018, sections 3.3, 4.3 and 4.4 | code 1 to 63 (2-channel) or 1 to 31, read as LKFS; 0 reserved, read as -31 | absolute | the presentation | yes, per presentation | entries `DialogueLevel` in LUFS |
| WMA Professional, dynamic range gain | none public | raw integer | - | - | yes, raw | nothing now, see [below](#wma-professional-later) |

- **EMDF payload 1:** the base fields are -58 LUFS + 0.5 · u (relative gated and speech gated), -116 + 0.5 · u (short-term, true peak); the high-resolution fields add up to 0.4 either way; the extended and maximum fields are (u - 1024) / 10; lra is u / 10. The entry takes the extended field where it is present, else the base with its high-resolution part. Only a payload of version 1 is read. The short-term and momentary values of the moment stay nodes; the maxima are entries.
- **AC-3 has no loudness in LUFS of its own:** dialnorm's clause names no measuring method, so the entry stays in dBFS.

### Tags

| Tag, field | Source | Unit and scaling | Reference level | Scope | Read today, node | New |
| --- | --- | --- | --- | --- | --- | --- |
| APEv2, Vorbis comment, ID3v2 TXXX: `REPLAYGAIN_TRACK_GAIN`, `_ALBUM_GAIN` | ReplayGain 1.0 and 2.0 specifications (Hydrogenaudio) | text, `[-]a.bb dB`; readers also take `+`, more or fewer digits and any key case | 89 dB SPL; version 2.0 words it as -18 LUFS | by the key | text | entry `Gain` |
| the same, `REPLAYGAIN_TRACK_PEAK`, `_ALBUM_PEAK` | the same | text, a fraction of full scale | 1.0 | by the key | text | entry `Peak` |
| the same, `REPLAYGAIN_REFERENCE_LOUDNESS` | an extension; `metaflac` writes `89.0 dB` | text with `dB` or `LUFS` | - | - | text | the reference of the gains in the same tag, no entry |
| Vorbis comment in Opus: `R128_TRACK_GAIN`, `R128_ALBUM_GAIN` | RFC 7845 5.2.1 | integer text, Q7.8 dB, added to the output gain | -23 LUFS (EBU R 128) | by the key | text, no own description | entry `Gain` |
| `R128_*` in another codec's Vorbis comment or in APEv2 | none: RFC 7845 defines them for Ogg Opus only | - | - | - | text | text, no entry |
| ID3v2.4 RVA2 | ID3v2.4.0 frames, 4.11 | per channel signed 16 bits, 1/512 dB; the peak in 0 to 255 bits | none stated | none; Track or Album only where the identification string is "track" or "album", a convention of taggers | name only | nodes; an entry for the master volume |
| ID3v2.3 RVAD, ID3v2.2 RVA | ID3v2.3.0 4.12, ID3v2.2 4.12 | increment bits, volume change and peak per channel; the specification gives no unit | none | none | name only | nodes with the raw numbers, no entry |
| iTunNORM: ID3v2 COMM (COM), MP4 freeform item | none public; reverse engineering in forums only | ten hexadecimal words | unknown | none stated | text | nodes; the peak as an entry, see below |
| Matroska SimpleTag: `REPLAYGAIN_GAIN`, `REPLAYGAIN_PEAK` | draft-ietf-cellar-tags-25 | text, dB; a fraction of full scale | 89 dB SPL | TargetTypeValue 30: Track, 50: Album | text | entries ([decision 6](#decisions)) |
| Matroska SimpleTag: `EBU_R128_LOUDNESS` and its four neighbors | the same draft | binary float, LUFS, LU and dBTP | absolute | the same | raw bytes | entries ([decision 6](#decisions)) |
| ASF Extended Content Description: `replaygain_*` attributes | none public for ASF; the ReplayGain texts under the same keys | text | 89 dB SPL | by the key | text | entries ([decision 6](#decisions)) |

- **Which ReplayGain a tag follows is not stated.** Version 2.0 chose -18 LUFS to stay near version 1.0's 89 dB SPL, and the keys are the same. The entry's reference is 89 dB SPL; its description names both.
- **RVA2's peak gives no entry:** the frame says how many bits the peak has, not which value is full scale.

### iTunNORM

- **What is public:** only forum posts that describe the ten words as five pairs of left and right. No Apple document was found.
- **What a check here confirms:** the fourth pair (words 7 and 8) is the peak sample of each channel on a 32768 scale. In `apple-lc-m4a-soundcheck-st44.m4a` it gives -3.97 and -3.96 dBFS, and Apple's own `ludt` in the same file states a sample peak of -3.97 dBFS.
- **Apple's names for the ten words** (found while building pull request 4): `afinfo` prints, for `apple-lc-m4a-soundcheck-st44.m4a` (its provenance record), "sc ave perceived power coeff: 1906 2479", "sc max perceived power coeff: 2642 3594", "sc max perceived power msec: 395 163", "sc peak amplitude: 20747 20767" and "sc peak amplitude msec: 0 372", which are the ten words of the file's iTunNORM in the order 1-2, 3-4, 5-6, 7-8, 9-10. The nodes carry these names written out; reading the first of each pair as the left channel is this project's.
- **What stays unconfirmed:** the coefficients as gains, -10·log10(v / 1000) dB and the same on a base of 2500, and what level the gain aims at.
- **The design:** all ten words are nodes with their raw numbers, the times in milliseconds. The higher of the two peaks becomes a `Peak` entry. The gain becomes an entry only after the check of [decision 5](#decisions).

### `ludt`

- **Where:** in a track's `udta` (Apple's `afconvert` with Sound Check writes it there). A `ludt` in `moov/udta` is read the same way and is file-level.
- **`tlou` and `alou`** are full boxes. From version 1 a byte gives the loudness info type (2 bits) and the number of entries (6 bits), and each entry starts with its EQ set ID; version 0 has one entry and neither byte.
- **Each entry:** 3 reserved bits, downmix ID (7 bits), DRC set ID (6), sample peak (12), true peak (12), the true peak's measurement system and reliability (4 each), a count, and per measurement its method and value (8 each), system and reliability (4 each).
- **Check here:** the syntax, taken from mp4ff v0.47.0 (MIT, `mp4/lou.go`), reads the `tlou` of Apple's file to its last byte: program loudness -11.00 LUFS (ITU-R BS.1770, "measured and accurate"), maximum momentary loudness -9.75 LUFS, true peak -2.03 dBTP.
- **Node names** follow the loudnessInfo nodes of USAC and AAC, field by field.
- **Precedence:** 23003-4 6.11.1 puts the box before the values in the stream. Both are listed; nothing is chosen.

### DTS's extension substream: the "DRC Gain" series

- **Series:** the existing "DRC Gain" of the core (unit dB, frame axis, declared range -31.75 to +32.00 dB), one point per frame.
- **The value of a frame** is the lowest gain it states, over the core's RANGE and the coefficients of every active asset ([decision 7](#decisions)). This is the rule of [drc-loudness.md](drc-loudness.md#decisions) (decision 3), and a stream without a core gets its series from it.
- **Revision 2 codes** (7.5.3.4) replace an asset's nuDRCCode, as that clause says; they are read today as nodes, and the lowest of them is the asset's value.
- **Left out:** nuDRC2ChDmixCode, which applies to the embedded stereo downmix only, and the codes for mixing.
- **Statistic:** "Frames With Dynamic Range Coefficients" counts a frame with either source, and its description says so.
- **Survey:** the row "DRC Gain over time, DTS" of [coding-graphs.md](coding-graphs.md) is extended with the substream in the same change.

### WMA Professional, later

Its dynamic range gain is a gain that follows the signal, so once its mapping to dB is known (planned after 0.6) it becomes a "DRC Gain" series like the others. It needs no entry in this record and no change to it.

## How it appears

### Text report

A block under the stream's first node, right before "Measured:", printed with or without `--measure`:

```text
Stated: what the file says about its gain and loudness, not checked here
  Track Gain: -6.50 dB (REPLAYGAIN_TRACK_GAIN, APEv2; reference 89 dB SPL)
  Peak: -0.92 dBFS (REPLAYGAIN_TRACK_PEAK, APEv2; track)
  Integrated Loudness: -23.00 LUFS (Integrated Loudness, bext)
  Dialogue Level: -31.00 to -24.00 dBFS (dialnorm, AC-3)
Measured: ...
  Integrated Loudness: -20.4 LUFS
```

- **One line per entry,** in the record's order, with the field, the carrier, the reference level where there is one, and the DRC set and downmix where they are not 0.
- **Two digits always,** so a stated value is told from a measured one at a glance and loses nothing.
- **An applied gain** says so: "(Output Gain, OpusHead; applied by the decoder)". The measured loudness already contains it.
- **Left out by the limit:** a last line with the count.
- **No difference, no arrow, no color** between the two blocks.
- `--explain` prints each entry's description and article, as for the measured lines.
- `--hide stated` leaves the block, the JSON array and the CSV columns' values out. It is a section of its own: `--hide measurements` keeps the stated values, and `--hide tags` too, since the entry is the stream's.

### JSON

`statedLevels` in the stream object, after `verification` and `correction` and before `measurements`; absent when empty. The schema version stays 1, since the field is new.

```json
"statedLevels": [
  {
    "quantity": "gain",
    "scope": "track",
    "value": -6.50,
    "unit": "dB",
    "reference": { "value": 89.00, "unit": "dB SPL" },
    "field": "REPLAYGAIN_TRACK_GAIN",
    "carrier": "APEv2",
    "isFileLevel": true,
    "isApplied": false,
    "path": [0, 5, 2]
  }
]
```

- **`value`** where the field is constant; `lowest` and `highest` instead where it varies.
- **`scope` and `reference`** are `null` where nothing is stated.
- **MPEG-D and `ludt`** add `drcSetId`, `downmixId`, `eqSetId` (`ludt` only), `measurementSystem` and `reliability`, the last two in the words of the tree's nodes.
- **`path`** has the form of a finding's path, the child indexes from the root.
- **`statedLevelsOmitted`** only where the limit left entries out.

### CSV

One group, placed right before `Sample Peak (dBFS)` and the measured columns after it, from the first audio stream as the measured columns are:

- `Stated Levels` (how many entries the stream has), `Stated Track Gain (dB)`, `Stated Album Gain (dB)`, `Stated Gain Reference` (text, "89 dB SPL"), `Stated Peak (dBFS)`, `Stated Maximum True Peak Level (dBTP)`, `Stated Integrated Loudness (LUFS)`, `Stated Loudness Range (LU)`, `Stated Dialogue Level (dBFS)`.
- **Which entry fills a column:** the first in the record's order that has the quantity and is not the album's (the album's only where there is no other), with DRC set 0, downmix 0 and EQ set 0 where the entry has them. The album gain stands beside a track gain only where its carrier, its kind (ReplayGain, R128, RVA2) and its reference level are the track gain's, and the reference is that of the gains shown; otherwise the album column stays empty. A column whose field varies stays empty. `Stated Levels` above the number of filled cells tells the reader that the JSON holds more.
- **An applied gain, and a gain without a scope,** fill no gain column: they are no track gain.
- All but the reference are numeric columns (`NumericColumns`).

### GUI

- **Detail window, stream summary:** a line of its own under the stream's evidence line, "Stated: Track Gain -6.50 dB · Peak -0.92 dBFS", with up to four entries and "and 3 more". `StreamItem.Text`, the long summary line, is not extended. The hover text gives each entry's field, carrier and reference.
- **Audio, "Figures" panel:** a group "Stated" above the measured lines, worded as the text report, each name linking to its article. The group shows before anything is measured, where today's panel needs a measurement.
- **"Loudness" panel:** unchanged. A stated line beside the measured one would invite the comparison this design leaves to the reader.
- **File list:** no new column. The list has thirteen, and the CSV serves comparisons across files.
- **Graphs:** "DRC Gain" of DTS files without a core appears by itself, since the panel follows the series.

## Findings

| Code | Severity | When | Rule |
| --- | --- | --- | --- |
| `opus.r128-gain-invalid` | Warning | an `R128_*` value that is no integer from -32768 to 32767, has whitespace or other characters, or more than 6 characters; a leading `+` and leading zeros are allowed | RFC 7845 5.2.1 |
| `opus.r128-gain-duplicate` | Warning | a second `R128_TRACK_GAIN` or `R128_ALBUM_GAIN` | the same |
| `opus.replaygain-tags` | Info | `REPLAYGAIN_*` in an Opus stream's comments (a SHOULD NOT) | the same |
| `ape.replaygain-invalid`, `vorbis-comment.replaygain-invalid`, `id3v2.replaygain-invalid` | Info | a ReplayGain gain or peak that is no number, or a negative peak | ReplayGain 2.0 specification |
| `id3v2.rva2-invalid` | Warning | a channel's data or peak that ends after the frame, or a frame without a terminated identification string | ID3v2.4.0 frames 4.11 |
| `id3v2.rvad-invalid` | Warning | 0 bits for the volume description, or fields that end after the frame | ID3v2.3.0 4.12 |
| `id3v2.itunnorm-invalid`, `mp4.itunnorm-invalid` | Info | not ten hexadecimal words | the form in Encspect's test files; no specification |
| `mp4.loudness-box-truncated` | Warning | a `tlou` or `alou` whose entries end after the box | mp4ff's layout |
| `mp4.loudness-box-extra-data` | Info | bytes after the last entry | the same |
| `mp4.loudness-reserved` | Warning | reserved bits that are not 0, a measurement system above 6, room type above 2 or mixing level above 31, a reserved method or reliability | 23003-4 Tables A.49 to A.52 |
| `mp4.loudness-box-unread` | Info | a version above 1 or a loudness info type other than 0; not read | the syntax read is that of versions 0 and 1, type 0 |
| `mp4.replaygain-invalid` | Info | as `ape.replaygain-invalid` | ReplayGain 2.0 specification |
| `matroska.replaygain-invalid`, `asf.replaygain-invalid` | Info | as `ape.replaygain-invalid` | ReplayGain 2.0 specification |
| `matroska.loudness-invalid` | Info | an `EBU_R128_*` SimpleTag without a TagBinary of 4 or 8 bytes holding a finite number below 1,000,000 in magnitude; an empty TagString or TagBinary states that no value applies and is no finding | draft-ietf-cellar-tags-25, section 4.10; RFC 9559 section 24.2 |
| `matroska.r128-gain-invalid` | Info | an `R128_*` SimpleTag that is no integer as `opus.r128-gain-invalid` has it | RFC 7845 5.2.1 |
| `wav.bext-loudness-out-of-range` | Warning | a loudness value outside its range that is not 0x7FFF; shown today as "out of range, ignored" without a finding | EBU Tech 3285 v2, 2.4 |
| `ac-3.emdf-loudness-dialnorm-differs` | Warning | the loudness that loudcorrdialgat names, limited to dialnorm's -31 to -1 dB, differs from it by more than half a dB | ETSI TS 102 366 H.3.1.3.8, H.3.1.3.10, H.3.1.3.35 |
| `ac-3.emdf-loudness-version` | Info | payload 1 with a version other than 1, or payload 4 with one other than 0; not read | the same, H.3.1.3.1, H.3.4.3.1 |
| `ac-3.emdf-loudness-short` | Warning | a payload 1 or 4 that ends inside its fields; no level is listed | the same, H.3.1.2, H.3.4.2 |

- **A value with a finding gives no entry,** since the player that follows the specification ignores it. The three exceptions are `opus.replaygain-tags`, whose values are valid, the dialnorm mismatch, where both entries stay, and a reserved measurement system, whose entry states the system as reserved with its code ("7 (reserved, not permitted)").
- **Repeated frames:** a second RVA2 with the same identification string and a second RVAD are `id3v2.frame-duplicate` already.
- **LAME tag:** a reserved name or originator code is shown as "Reserved" today and gives no entry; a name that contradicts the field ("Audiophile" in the radio field) is left without a finding, because the tag's page states no rule for it.
- **Existing findings stay:** `ac-3.dialnorm-reserved` (its entry is -31 dBFS, as the clause has a decoder read it), `musepack.replaygain-version` and `musepack.replaygain-missing`.
- **Contradiction between carriers is never a finding.**

## Articles and descriptions

- **New: "Stated Gain and Loudness"** (`stated-gain-and-loudness`): why files carry such values, gain against loudness against peak, the reference levels side by side (89 dB SPL, -18 LUFS, -23 LUFS, -31 dBFS), stated against measured. The record's block and the GUI group link to it.
- **New: "Sound Check"** (`sound-check`): what iTunes and Music store, iTunNORM and `ludt`, that Apple publishes no description of iTunNORM, and what Encspect's test files show, with the versions that wrote them.
- **Extended:** `replaygain` (version 2.0, the R128 tags, RVA2), `opus-pre-skip` (the R128 tags add to the output gain), `loudness` and `sample-peak-and-true-peak` (a link to the new article), `itunes-metadata`, `iso-base-media-format` (`ludt`), `dialogue-normalization` (AC-3's level against DTS's gain), `eac3-object-audio` or a short article of its own for the EMDF loudness payload, `dts-extension-substream`.
- **Descriptions:** one constant per field, naming the clause, the reference level and "written by the file's creator, not checked here". `R128_*` get their own texts; the generic text for an unknown Vorbis field no longer applies to them.
- **Docs:** the format and tag pages' "what is read" and "not covered" sections, [cli.md](../cli.md) (the block, the JSON fields, the columns, `--hide stated`), [gui.md](../gui.md), and [planned.md](../formats/planned.md) emptied of the item when it is done.

## Fixtures

### Committed files that carry a field already

- **LAME tag:** `mpeg-audio/external-lame-v0-replaygain` (gain and peak), `external-lame394b-clipdetect` (peak), `vbr/lame-every-field` (both gains, peak), `vbr/lame-old-gain-reference` (83 dB).
- **Musepack:** `external-mpcenc-replaygain` (SV8 by `mpcgain`: loudness 68.00 dB, gain -3.18 dB, peak 84.13 dB, so -6.18 dBFS); `external-mpp-1.7.9c` (SV7 Max Level 11975, its gains 0).
- **WAV:** `built-bext-v2-loudness` (one value not used), `built-bext-v2-out-of-range`, versions 0, 1 and unknown.
- **AC-3:** many with a constant dialnorm, `ac3/gain-words-1plus1` (two programs), `ac3/reserved-values`; `ac3/emdf-payloads` holds an EMDF payload 1, whose bytes were made for the container and need values that mean something.
- **DTS:** `dts/core-5-1` and `core-5-1-range` (-7 dB), 238 files with 0 dB; `dts/exss-static-embedded-stereo` and `exss-static-bad-crc` (nuDRCCode -21.75 dB, both with a core).
- **AAC and USAC:** `aac/faac-3.0-drc` (prog_ref_level -23 dBFS), `aac/adts/drc-*`, `drc-uni-drc*`, the exhale and libxaac files and `mp4/xhe-aac-*` (loudnessInfoSet).
- **Opus:** `ogg/opus-stereo-cbr` (output gain -1.5 dB), `ogg/external-libopus-ambisonics-o2*` (11.91 dB).
- **MP4 `ludt` with iTunNORM:** `aac/apple/apple-lc-m4a-soundcheck-st44.m4a`, `apple-lc-m4a-music-st44.m4a`, `apple-lc-m4b-cbr-st44.m4b`.
- **iTunNORM alone:** the four `aac/sample-kit/external-itunes-aac-*` M4A files that carry it, the three `mpeg-audio/sample-kit/external-itunes-mp3-*` files (ID3v2.2 COM), `mp4/ilst-all-types.m4a` (hand-built).
- **TXXX:** `tags/id3v23-basic.mp3`, `tags/external-mutagen-id3v23.mp3` (track gain -6.50 dB).

### Missing, and how to make each

| Field | Fixture | Made by |
| --- | --- | --- |
| ReplayGain in a Vorbis comment, with `REPLAYGAIN_REFERENCE_LOUDNESS` | a FLAC with track and album values that differ, one gain with a `+` | `metaflac --add-replay-gain` on two files, one kept |
| `R128_TRACK_GAIN` | the Opus file `opusenc` makes from that FLAC: it moves the album gain into the header's output gain and writes the rest as the tag | `opusenc`; a probe gave an output gain of -2.32 dB for an album gain of +2.68 dB and a tag of 0, so the two FLAC gains must differ |
| `R128_ALBUM_GAIN`, invalid and duplicate values, `REPLAYGAIN_*` in Opus | hand-built OpusTags | the Ogg fixture generator |
| ReplayGain in APEv2 | an MP3 and a WavPack file; two tags that contradict each other in one MP3 (ID3v2 TXXX and APEv2) | `make_tag_fixtures.py`; one by a real tagger (mp3gain 1.6.2 or rsgain 3.4, both packaged for Ubuntu, neither installed yet) |
| RVA2 | several identification strings and channels, peaks of 0, 8, 16 and 24 bits, a cut frame | hand-built; one by mutagen, which `make_external_tag_fixtures.py` uses |
| RVAD and RVA | hand-built, with 16 bits and with 0 bits | `make_tag_fixtures.py` |
| SV7 gains and peaks not 0 | the header words of an existing SV7 file set | `make_musepack_fixtures.py` |
| `alou`, version 0, several entries, truncated, extra bytes, a reserved system, `ludt` in `moov/udta` | hand-built boxes | `make_mp4_fixtures.py` |
| two audio tracks with a file-level gain | an M4A with two tracks and an iTunes item | `make_mp4_fixtures.py` |
| dialnorm that changes in the stream | two Aften encodes with `-dnorm 24` and `-dnorm 31`, one after the other | `make_external_ac3_fixtures.py` |
| EMDF payloads 1 and 4 | every field present, only base fields, only extended fields, the dialnorm mismatch, a wrong version | `make_ac3_fixtures.py` |
| nuDRCCode without a core, varying per frame; two assets; Revision 2 codes | a variant of `exss-only` | `make_dts_fixtures.py` |
| Matroska and ASF | SimpleTags at track and album level with `TagTrackUID`; `replaygain_*` attributes | `make_matroska_fixtures.py`, the ASF generator |

As built for pull request 3:

- **Written by real tools:** `flac/external-metaflac-replaygain` (metaflac 1.4.3), `wavpack/external-wvgain-replaygain` (wvgain 5.6.0, APEv2), `tags/external-mp3gain-apev2` (mp3gain 1.6.2), `tags/external-rsgain-id3v2` (rsgain 3.4), `tags/external-mutagen-id3v24-rva2` and `ogg/external-opusenc-replaygain` (`R128_TRACK_GAIN` and an output gain, from a FLAC that ffmpeg tags). Their manifests state the entries, from the text each tool wrote.
- **Hand-built:** invalid and repeated values, an R128 album gain (which `opusenc` does not write), RVAD, RVA and the crafted RVA2 cases.
- **Two audio tracks with a file-level gain:** an Ogg file built in `StatedRouteTests`; the M4A fixture comes with pull request 4.

As built for pull request 5:

- The syntax is that of ETSI TS 102 366 V1.4.1 H.3.1.2 and H.3.4.2. The design's two findings are built, the mismatch only where loudcorrdialgat is sent, to half a dB after limiting the loudness to dialnorm's -31 to -1 dB, not with a speech-gated value of another gating type than the correction's (H.3.1.3.35), the reserved dialnorm 0 or a 1+1 stream; a third, `ac-3.emdf-loudness-short`, reports a payload that ends inside its fields. The true peak "since the last one stated" stays a node, and only `maxtruepk` is an entry. Fill bits that are not 0 and a prgmbndy above 512 are `ac-3.emdf-reserved`; the loudness findings are not raised for a frame that fails its CRC.

As built for pull request 6:

- **Matroska, two key forms:** draft-ietf-cellar-tags-25 names `REPLAYGAIN_GAIN` and `REPLAYGAIN_PEAK` and gives the scope by TargetTypeValue (30 Track, 50 Album; other levels give no entry). FFmpeg writes the ReplayGain keys instead (`REPLAYGAIN_TRACK_GAIN` and the like, seen with `ffmpeg -metadata`), so those are read too, with the scope of the key.
- **R128 gains:** `R128_TRACK_GAIN` and `R128_ALBUM_GAIN` SimpleTags, as FFmpeg writes them when it remuxes Ogg Opus, are listed for Opus tracks, with RFC 7845's Q7.8 form and reference.
- **Cut values:** a value that its element, object, frame, atom or comment cuts short is shown in the tree as far as it goes and gives no entry, in every carrier that shows such a value.
- **Which Tags count:** TargetTypeValue is 50 where absent; a Tag that targets an edition, chapter, attachment or block addition, or whose targets cannot be read, gives no entry; only the Tag's direct SimpleTags are read. A Tag with TagTrackUIDs belongs to those tracks, one without (or with 0) to every audio stream of the Segment, as file-level values.
- **`EBU_R128_LOUDNESS`:** the draft's text ("in LUFS normalized to a Target Level of -23.0 LUFS") can be read as the loudness or as a gain; it is read as the loudness in LUFS, which its name and its four neighbors support.
- **ASF:** the Extended Content Description's attributes are the file's; those of the Metadata and Metadata Library Objects that name a stream number belong to that stream. Only Unicode string values are read.
- **Not entries:** WMA's `PeakValue` and `AverageLevel`, which Microsoft Learn documents as "16-bit amplitude value" without a scale or reference level, and the `WM/WMADRC*` attributes, for which it states no unit.

## Checks

- **Goldens:** every AC-3, DTS and loudnessInfoSet report changes, since the block prints without `--measure`. This churn belongs to the pull request that adds the writers, with no other change to those reports in it.
- **Tests:** the record per carrier against the manifests (`expected.json` states each entry); rounding at the halves; the routes (`ClaimRouteTests`, `RouterClaimTests`: a tag's entries on the right stream, two tracks, a chained stream); the limits; a report without entries; the descriptions, finding coverage, naming and capitalization tests; the corrupt-file tests for each new reader.
- **Black boxes:**
  - MediaInfo v26.01 confirms `bext`, the loudnessInfoSet of USAC and dialnorm. It printed no ReplayGain for the LAME and Musepack files, nothing of `tlou` and nothing of iTunNORM's words.
  - `opusinfo` or `opusdec` for the output gain, `metaflac --list` for the texts, mutagen for RVA2 (adjustment and peak).
  - FFmpeg: ffprobe 6.1.1 and 8.0.1 name a "Replay Gain" side data for the LAME file but print no values, so it confirms presence only.
  - `ludt`: no installed tool prints it. mp4ff can be built as a command of its own for a second reader, though the syntax here comes from it; the content check is the agreement of Apple's `ludt`, its iTunNORM peak and the measured figures of the same file.
- **Plausibility, recorded in the docs, never in a report:** the stated against the measured values of the fixtures whose audio the tagger saw. Apple's Sound Check file states -11.00 LUFS and a peak of -3.97 dBFS where the decoded audio measures -10.2 LUFS and -2.3 dBFS: the encoder measured its input, the analyzer the decoded output.
- **Determinism:** the conversions to dBFS use `DetMath`; `MeasurementDeterminismTests` need no new hash.

## The pull requests

Sizes are estimates in lines of code and tests, without goldens and fixtures.

1. **The DTS series** (about 200): "DRC Gain" for the extension substream, its fixtures and the survey row. It depends on nothing here.
2. **The record and the writers** (about 1,300): `StatedLevel`, the text, JSON and CSV output, `--hide stated`, the GUI, the article, and the entries of every field already read in a format: LAME tag, Musepack, `bext` with its finding, dialnorm, DTS, prog_ref_level, loudnessInfoSet, Opus output gain. The large golden change is here.
3. **Tags** (about 1,100): the claim route on `TagProbe` and the contexts, `StatedLevelText`, ReplayGain in APEv2, Vorbis comments and TXXX, the R128 tags, RVA2 and RVAD, their findings.
4. **MP4 and Sound Check** (about 700): `LoudnessInfoTables` moved, `ludt`, iTunNORM's words in MP4 and ID3v2 with the peak entry, the ReplayGain values of MP4's freeform items (`----`, `com.apple.iTunes`, `replaygain_*`), the `sound-check` article.
5. **E-AC-3's EMDF payloads 1 and 4** (about 500).
6. **Matroska and ASF** (about 400; [decision 6](#decisions)).

Which pull request brings each carrier:

- **1:** the DTS extension substream's `nuDRCCode` ("DRC Gain").
- **2:** the LAME tag, Musepack, `bext`, AC-3 and E-AC-3 dialnorm, DTS dialogue normalization, `prog_ref_level`, loudnessInfoSet, Opus's output gain.
- **3:** ReplayGain in APEv2, Vorbis comments and TXXX, the R128 tags, RVA2 and RVAD.
- **4:** MP4's `ludt`, iTunNORM and freeform `replaygain_*` items.
- **5:** E-AC-3's EMDF payloads 1 and 4.
- **6:** Matroska's and ASF's tags.
- **TrueHD,** once its document was at hand (2026-12-23): dialogue normalization per presentation; the mixing levels stay nodes.

Pull request 1 can run beside 2. After 2, the others are independent of each other but for 4, which needs 3's route for iTunNORM in ID3v2.

## Decisions

All nine are taken as recommended by the lead on 2026-12-23.

1. **The unit of the record.**
   - (a) Hundredths of a dB for stated values.
   - (b) Tenths, as the measured figures.
   - **Recommended: (a).** Three carriers state hundredths exactly, and rounding a file's claim changes it.
2. **A file-level value in a file of several audio streams.**
   - (a) On every audio stream, marked as stated for the file.
   - (b) On the first audio stream only.
   - (c) In a list of the report, outside the streams.
   - **Recommended: (a).** The CSV and the GUI then need no second place to look, and the mark keeps the fact straight.
3. **When the block prints.**
   - (a) Always, as the nodes do.
   - (b) Only with `--measure`.
   - **Recommended: (a).** Reading a claim costs nothing; (b) would hide it from the default report.
4. **The CSV columns.**
   - (a) The nine columns above.
   - (b) Only track gain, album gain, their reference and integrated loudness.
   - **Recommended: (a).** Peaks and dialogue levels are what libraries of films and broadcasts are compared by.
5. **iTunNORM's gain.**
   - (a) Raw words as nodes and the peak as an entry; the gain in dB only after a check: Apple's encoder run on the macOS runner of `apple-aac-fixtures.yml` with one signal at several levels (does the word fall tenfold per 10 dB, and which loudness gives 1000), and the volume Apple's Music shows for the same files, read once by the lead.
   - (b) The gain as an entry now, by the formula from forums, described as unconfirmed.
   - (c) Raw words only, for good.
   - **Recommended: (a).** The project's rule asks for a source that can be cited or a check; the runner check is cheap and settles the scale, the Music check the reference.
   - **Observed while building pull request 4:** for the same ten words, `afinfo` prints a "sound check volume normalization gain" of -5.00 dB for `apple-lc-m4a-soundcheck-st44.m4a` and `apple-lc-m4a-music-st44.m4a` and 0.00 dB for `apple-lc-m4b-cbr-st44.m4b` (their provenance records), so the words alone do not give the gain `afinfo` states.
6. **Matroska SimpleTags and ASF attributes,** which the item's text in [planned.md](../formats/planned.md) did not list.
   - (a) In, as the last pull request.
   - (b) Out, with a line under "not covered" in both format docs.
   - **Recommended: (a).** "The same name for every format" is the item's goal, and both parsers show the texts already.
7. **DTS frames with both a core RANGE and an asset's nuDRCCode.**
   - (a) One series, the lowest of both.
   - (b) The core's RANGE only, the substream's code where the frame has no core.
   - (c) Two series.
   - **Recommended: (a),** the rule every other "DRC Gain" series follows.
8. **AC-3's dialnorm as a level, DTS's as a gain.**
   - (a) Two quantities, as the specifications word them.
   - (b) Both as a gain (AC-3: -31 minus dialnorm).
   - **Recommended: (a).** (b) would state a figure the file does not hold.
9. **Hiding the block.**
   - (a) `--hide stated`, a section of its own.
   - (b) With `--hide measurements`.
   - **Recommended: (a).** The two are different kinds of figures, which is the point of the block.

Monkey's Audio's old "Peak Level" field and WAV's `levl` and `dbmd` chunks are not taken in: the first is obsolete and its node shows it, the other two are not read. They would come back with a file that carries them.

## What cannot be verified

- **iTunNORM:** its meaning, apart from the peak words, and the level its gain aims at. Apple publishes neither.
- **ISO/IEC 14496-12:** the text was not at hand. The layout of `ludt`, `tlou` and `alou` rests on mp4ff (MIT), on the clause number 23003-4 cites and on Apple's three files, which all hold one `tlou` of version 1 and no `alou`. Version 0 and several entries are unchecked against any real file. 23003-4 Table I.3 names the boxes and their versions 0 and 1 and refers them to 14496-12 12.2.7, which was not read, so where a `ludt` may sit (a track's or the movie's user data) rests on no source read here: the public texts say what Apple's files do and how the analyzer reads them. Buying or borrowing the standard settles it.
- **Which ReplayGain version** a tag followed, and whether its peak is a sample peak or a true peak.
- **The unit of RVAD,** and the full scale of RVA2's peak.
- **The reference of DTS's dialogue normalization:** the clauses give the gain and no level it aims at.
- **EMDF payloads 1 and 4 in real files:** none is among the fixtures; the readers rest on hand-built ones.
- **Musepack SV7's Max Level** as a peak on a 16-bit scale rests on its name and the values in the fixtures; libmpcdec skips the field.

## Sources read

- **The repository** at `8416de6a4`: [CLAUDE.md](../../CLAUDE.md), [plan.md](../plan.md), [planned.md](../formats/planned.md), [drc-loudness.md](drc-loudness.md), [spectral-analysis.md](spectral-analysis.md), [coding-graphs.md](coding-graphs.md), [cli.md](../cli.md), [gui.md](../gui.md); the parsers' code for each field above, the host's router and writers, the GUI's stream and graph view models; the golden reports, for the fixtures.
- **Public specifications:** RFC 7845; ATSC A/52:2018; ETSI TS 102 366 V1.4.1; ETSI TS 102 114 V1.6.1; EBU Tech 3285 v2; ID3v2.2, ID3v2.3.0 and ID3v2.4.0; the ReplayGain 1.0 and 2.0 specifications (wiki.hydrogenaudio.org); the Mp3 Info Tag page (gabriel.mp3-tech.org); draft-ietf-cellar-tags-25.
- **Private copies,** cited by clause and table: ISO/IEC 23003-4:2025, ISO/IEC 14496-3:2019.
- **Permissive source:** libmpcdec and mpcgain r495 (`streaminfo.c`, `mpcdec.h`, `mpcgain.c`), mp4ff v0.47.0 (`mp4/lou.go`, MIT).
- **For iTunNORM only:** a thread in the Mp3tag forum (t/7853), used as a claim to test.
- **Run as black boxes:** `metaflac`, `opusenc`, MediaInfo v26.01, ffprobe 6.1.1 and 8.0.1. No source of FFmpeg, FDK AAC, mpg123, libmad or faad2 was read.
