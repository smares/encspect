# Stated gain and loudness: the design of the 0.6 plan item

Status: draft for the lead's decisions; nothing is built. It designs "Stated gain and loudness" of [plan.md](../plan.md#06-stated-loudness-and-the-mp3-extensions), whose scope is in [planned.md](../formats/planned.md#stated-gain-and-loudness), and takes over what [drc-loudness.md](drc-loudness.md#the-line-to-06-and-to-measurements) left to 0.6. As of origin/main `8416de6a4`.

## In short

- **One record per stated value:** `StreamInfo.StatedLevels`, a list of `StatedLevel` in the core library: what the value is, its value in hundredths of a dB, its reference level, track or album, the field it came from and that field's node.
- **A claim, never a result:** the values stand beside the measured loudness. No difference, no choice between contradictory claims and no verdict is drawn, and no decoder applies them (Opus's output gain excepted, as today).
- **Tags reach the stream as claims,** the way encoder claims and gapless claims do: a tag parser puts them on its `TagProbe`, the host attaches them. No parser references another.
- **Gains that change with the signal** (dynrng, compr, RANGE, nuDRCCode, uniDrcGain) stay series and never become entries.
- **New to read:** `R128_TRACK_GAIN` and `R128_ALBUM_GAIN`, RVA2 and RVAD, the iTunNORM words, MP4's `ludt`, E-AC-3's EMDF payloads 1 and 4; the "DRC Gain" series for DTS's extension substream.
- **Two weak spots:** no public source defines iTunNORM, so its gain is not stated in dB until a check confirms it ([decision 5](#decisions)); ISO/IEC 14496-12, which defines `ludt`, was not at hand ([what cannot be verified](#what-cannot-be-verified)).
- **Six pull requests,** the DTS series on its own and free to go first.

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
| `MaximumLoudnessRange` | Maximum of the Loudness Range | LU | MPEG-D, `ludt` |
| `MaximumMomentaryLoudness` | Maximum Momentary Loudness | LUFS | `bext`, MPEG-D, `ludt`, EMDF, Matroska |
| `MaximumShortTermLoudness` | Maximum Short-Term Loudness | LUFS | the same |
| `DialogueLevel` | Dialogue Level | dBFS | AC-3 and E-AC-3 dialnorm |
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

- **64 entries per tag and 256 per stream,** in file order. A loudnessInfoSet can hold far more (63 track and 63 album entries, each with up to 15 measurements). `StreamInfo.StatedLevelsOmitted` counts what was left out; the tree still holds every value.
- **"Not set" gives no entry:** `bext` 0x7FFF, Musepack 0, a LAME gain with name code 0 and a LAME peak of 0, an MPEG-D peak of 0, a DTS frame whose VERNUM is neither 6 nor 7.

## How a value reaches its stream

### The routes

- **A format's own field** (`bext`, LAME tag, Musepack, dialnorm, loudnessInfoSet, `ludt`, Opus output gain): the parser that reads it puts the entry on the `StreamInfo` it builds. A container that knows more about a codec's stream (MP4's `trak/udta/ludt`) adds its entries through `UpdateStream`, which exists.
- **A tag's field:** `TagProbe.StatedLevels`, a list like `EncoderClaims` and `GaplessClaims`. The tag parser fills it; the host carries it.
- **A tag held by a container or codec** (`ParseTag`): `ParserRouter.RunTag` adds the probe's entries to the calling context (`AnalysisContext.AddStatedLevel`), as it does for encoder claims. A codec's own tag (the OpusTags or Vorbis comment of a logical Ogg stream) stays in that codec's context, so its entries belong to the streams that codec reports and to no other.
- **A tag around the file** (ID3v2, APEv2, in front or behind) and a container's file-level metadata (`moov/udta/meta`): the host attaches the entries in its last step, where it already sets `NodePaths` and `Measurements`, with `IsFileLevel` true.
- **Tag nodes are copied for display** (`ShowTag`), so the host maps each `Source` through the same table it uses for findings before it resolves the path.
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
| MP4, `ludt` with `tlou` and `alou` | ISO/IEC 14496-12:2022 12.2.7, as cited by 23003-4 | the same codes | absolute | `tlou`: Track, `alou`: Album | no, an unread box | box, nodes, entries |
| Opus, output gain | RFC 7845 5.1 | Q7.8 dB | none | none | yes, "Output Gain" | entry `Gain`, `IsApplied` |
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
- **What stays unconfirmed:** the first two pairs as gains, -10·log10(v / 1000) dB and the same on a base of 2500; what level the gain aims at; the third and fifth pair.
- **The design:** all ten words are nodes with their raw numbers. The higher of the two peaks becomes a `Peak` entry. The gain becomes an entry only after the check of [decision 5](#decisions).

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
    "path": "File/APEv2/REPLAYGAIN_TRACK_GAIN"
  }
]
```

- **`value`** where the field is constant; `lowest` and `highest` instead where it varies.
- **`scope` and `reference`** are `null` where nothing is stated.
- **MPEG-D and `ludt`** add `drcSetId`, `downmixId`, `eqSetId` (`ludt` only), `measurementSystem` and `reliability`, the last two in the words of the tree's nodes.
- **`path`** is written as a finding's path is.
- **`statedLevelsOmitted`** only where the limit left entries out.

### CSV

One group, placed right before `Sample Peak (dBFS)` and the measured columns after it, from the first audio stream as the measured columns are:

- `Stated Levels` (how many entries the stream has), `Stated Track Gain (dB)`, `Stated Album Gain (dB)`, `Stated Gain Reference` (text, "89 dB SPL"), `Stated Peak (dBFS)`, `Stated Maximum True Peak Level (dBTP)`, `Stated Integrated Loudness (LUFS)`, `Stated Loudness Range (LU)`, `Stated Dialogue Level (dBFS)`.
- **Which entry fills a column:** the first in the record's order that has the quantity, with DRC set 0 and downmix 0 where the entry has them. The album gain and the reference are taken from the carrier that gave the track gain. A column whose field varies stays empty. `Stated Levels` above the number of filled cells tells the reader that the JSON holds more.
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
| `mp4.loudness-box-truncated` | Warning | a `tlou` or `alou` whose entries end after the box | ISO/IEC 14496-12 12.2.7 |
| `mp4.loudness-box-extra-data` | Info | bytes after the last entry | the same |
| `mp4.loudness-reserved` | Warning | reserved bits that are not 0, a measurement system of 7 to 11 or a reserved method | 23003-4 Tables A.50, A.51 |
| `wav.bext-loudness-out-of-range` | Warning | a loudness value outside its range that is not 0x7FFF; shown today as "out of range, ignored" without a finding | EBU Tech 3285 v2, 2.4 |
| `ac-3.emdf-loudness-dialnorm-differs` | Warning | the loudness that loudcorrdialgat names, rounded to 1 dB, is not dialnorm's | ETSI TS 102 366 H.3.1.3.8, H.3.1.3.10 |
| `ac-3.emdf-loudness-version` | Info | payload 1 with a version other than 1, or payload 4 with one other than 0; not read | the same, H.3.1.3.1, H.3.4.3.1 |

- **A value with a finding gives no entry,** since the player that follows the specification ignores it. The two exceptions are `opus.replaygain-tags`, whose values are valid, and the dialnorm mismatch, where both entries stay.
- **A repeated RVA2 with the same identification string** already is `id3v2.frame-duplicate` if the frame's rule is added to its table; a second RVAD likewise.
- **LAME tag:** a reserved name or originator code is shown as "Reserved" today and gives no entry; a name that contradicts the field ("Audiophile" in the radio field) is left without a finding, because the tag's page states no rule for it.
- **Existing findings stay:** `ac-3.dialnorm-reserved` (its entry is -31 dBFS, as the clause has a decoder read it), `musepack.replaygain-version` and `musepack.replaygain-missing`.
- **Contradiction between carriers is never a finding.**

## Articles and descriptions

- **New: "Stated Gain and Loudness"** (`stated-gain-and-loudness`): why files carry such values, gain against loudness against peak, the reference levels side by side (89 dB SPL, -18 LUFS, -23 LUFS, -31 dBFS), stated against measured. The record's block and the GUI group link to it.
- **New: "Sound Check"** (`sound-check`): what iTunes and Music store, iTunNORM and `ludt`, that Apple publishes no description of iTunNORM, and what Encspect's test files show, with the versions that wrote them.
- **Extended:** `replaygain` (version 2.0, the R128 tags, RVA2), `opus-pre-skip` (the R128 tags add to the output gain), `loudness` and `sample-peak-and-true-peak` (a link to the new article), `itunes-metadata`, `iso-base-media-format` (`ludt`), `dialogue-normalization` (AC-3's level against DTS's gain), `eac3-object-audio` or a short article of its own for the EMDF loudness payload, `dts-extension-substream`.
- **Descriptions:** one constant per field, naming the clause, the reference level and "written by the file's creator, not checked here". `R128_*` get their own texts; the generic text for an unknown Vorbis field no longer applies to them.
- **Docs:** the format and tag pages' "what is read" and "not covered" sections, [cli.md](../cli.md) (the block, the JSON fields, the columns, `--hide stated`), [gui.md](../gui.md), and [planned.md](../formats/planned.md) emptied of the item when it is done.
