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
