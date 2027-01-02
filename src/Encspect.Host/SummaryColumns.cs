using System.Globalization;
using Encspect.Core;

namespace Encspect.Host;

// The groups the columns of a summary come in, in the order a front end lists them.
public enum SummaryGroup
{
    File,
    Stream,
    Software,
    Findings,
    Stated,
    TagContents,

    // Columns that need the audio decoded (SummaryColumn.NeedsDecoding).
    DecodedAudio,
}

// A column's value for one file: the text as the CSV writes it (an enum's word, a number with a point and without separators, the unit in the column), and
// the number to sort by. Both are null where the summary has no value; a column of text has no number, so it sorts by its text. Note says more than
// the text, such as why a figure does not exist or what part of the audio it covers.
public readonly record struct SummaryValue(string? Text, double? Number, string? Note = null)
{
    // A text that says there is no value ("none", "Not decoded"), which sorts after the values in both directions.
    public bool SortsLast { get; init; }
}

// One column of a file list or an export over ReportSummary: a fixed ID, the name and unit it is shown under, its group and what it says. A front end
// adds widths, cells and its own default set.
public sealed class SummaryColumn
{
    private readonly Func<ReportSummary, SummaryValue> _value;

    internal SummaryColumn(string id, string name, string? unit, SummaryGroup group, string description, Func<ReportSummary, SummaryValue> value)
    {
        Id = id;
        Name = name;
        Unit = unit;
        Group = group;
        Description = description;
        _value = value;
    }

    public string Id { get; }

    public string Name { get; }

    public string? Unit { get; }

    public SummaryGroup Group { get; }

    // Whether the column's value comes from ReportSummary.Decoded.
    public bool NeedsDecoding => Group == SummaryGroup.DecodedAudio;

    public string Description { get; }

    // The field of the file's tags the column shows (ReportSummary.MergedTags), or null for a column of another kind.
    public TagFieldKind? TagField { get; init; }

    public SummaryValue ValueOf(ReportSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        return _value(summary);
    }
}

// The catalog of the columns. The IDs are fixed: a front end may store them, so a column that is renamed keeps its ID.
public static class SummaryColumns
{
    public static IReadOnlyList<SummaryColumn> All { get; } =
    [
        Column("name", "Name", null, SummaryGroup.File, "The file's name.", s => Text(Path.GetFileName(s.Source))),
        Column("folder", "Folder", null, SummaryGroup.File, "The folder the file is in.", s => Text(Path.GetDirectoryName(s.Source))),
        Column("size", "Size", "bytes", SummaryGroup.File, "The size of the file.", s => Number(s.Length)),
        Column("modified", "Modified", null, SummaryGroup.File, "When the file was last written.", s => s.LastModified is { } time
            ? new SummaryValue(time.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture), time.ToUniversalTime().Ticks)
            : default),

        Column("format", "Format", null, SummaryGroup.Stream, "The format the analysis found in the file's bytes, whatever its extension says.", s => Text(s.Format)),
        Column("codec", "Codec", null, SummaryGroup.Stream, "How the first audio stream is coded, such as MPEG-1 Layer III.", s => Text(s.Codec)),
        Column("coding-class", "Coding Class", null, SummaryGroup.Stream, "How the coding of the first audio stream reconstructs audio: lossless, lossy or hybrid (a lossy stream with a correction file that makes it lossless).", s => Text(CodingText.Word(s.CodingClass))),
        Column("streams", "Streams", null, SummaryGroup.Stream, "How many streams the file holds.", s => Number(s.Streams)),
        Column("duration", "Duration", "s", SummaryGroup.Stream, "The playing time of all the file's audio streams together.", s => Decimal(s.Duration, 3)),
        Column("samples", "Samples", null, SummaryGroup.Stream, "The samples of each channel of the file's audio streams together.", s => Number(s.Samples)),
        Column("lost-samples", "Lost Samples", null, SummaryGroup.Stream, "The samples that the audio streams declare and that could not be read as whole units.", s => Number(s.Samples is null ? null : s.LostSamples)),
        Column("bitrate", "Bitrate", "kbps", SummaryGroup.Stream, "The average bitrate of the audio, weighted by duration: VBR where the frames use more than one bitrate, CBR where they all use the same.", s => Decimal(s.AverageBitrate, 1)),
        Column("compression-ratio", "Compression Ratio", "%", SummaryGroup.Stream, "The first audio stream's size as a share of the size of the same audio as PCM, in percent; empty where the report states none, as for PCM, DTS-HD Master Audio and most lossy codings.", s => Decimal(s.CompressionRatio, 1)),
        Column("sample-rate", "Sample Rate", "Hz", SummaryGroup.Stream, "Samples per second in each channel of the first stream.", s => Number(s.SampleRate is > 0 ? s.SampleRate : null)),
        Column("bit-depth", "Bit Depth", "bits", SummaryGroup.Stream, "The bits of each sample the first audio stream states; empty where it states none, as in most lossy codings.", s => Number(s.BitsPerSample)),
        Column("channel-mode", "Channel Mode", null, SummaryGroup.Stream, "How the first stream's channels are coded, as its format names it, such as joint stereo or dual channel in MPEG audio, or parametric stereo in HE-AAC v2.", s => Text(s.ChannelMode)),
        Column("channel-layout", "Channel Layout", null, SummaryGroup.Stream, "Which speakers the first stream's channels feed, by the layout's common name such as stereo or 5.1. Discrete channels feed no speaker of their own, such as the two programs of dual channel.", s => Text(s.ChannelLayoutText)),
        Column("object-audio", "Object Audio", null, SummaryGroup.Stream, "Whether a stream carries object audio, with the most objects that joint object coding reconstructs.", ObjectAudio),
        Column("protection", "Protection", null, SummaryGroup.Stream, "Protected where a stream is encrypted or covered by a protection scheme such as Common Encryption or Windows Media DRM. The analyzer reads no encrypted frames.", s => Text(s.Streams > 0 && s.IsProtected ? "Protected" : null)),
        Column("correction-file", "Correction File", null, SummaryGroup.Stream, "How the first audio stream stands with its correction file.", s => Text(s.Correction is { } correction ? CorrectionText.Word(correction) : null)),
        Column("extension-bitstream", "Extension Bitstream", null, SummaryGroup.Stream, "How the first audio stream stands with its extension bitstream.", s => Text(s.Extension is { } extension ? ExtensionText.Word(extension) : null)),

        Column("encoder", "Encoder", null, SummaryGroup.Software, "Which program encoded the file, and how sure the analysis is: high when the encoder wrote its name, low when only its habits match.", s => Text(s.Encoder)),
        Column("written-by", "Written by", null, SummaryGroup.Software, "Which software wrote the file around the audio, such as the muxer or the container writer, and how sure the analysis is. It need not be the encoder: a remuxed file keeps the encoder of its audio.", s => Text(s.Writer)),
        Column("processor", "Processor", null, SummaryGroup.Software, "The software that changed the audio before it was encoded, such as lossyWAV, and how sure the analysis is.", s => Text(s.Processor)),
        Column("lossy-part", "Lossy Part", null, SummaryGroup.Software, "What the file is the lossy part of, such as a DualStream, and how sure the analysis is.", s => Text(s.LossyPart)),

        Column("findings", "Findings", null, SummaryGroup.Findings, "Problems and notes found, by severity: errors, warnings and infos.", Findings),

        Stated("stated-track-gain", "Stated Track Gain", "dB", "The track gain the first audio stream states.", l => l.TrackGain),
        Stated("stated-album-gain", "Stated Album Gain", "dB", "The album gain the first audio stream states.", l => l.AlbumGain),
        Column("stated-gain-reference", "Stated Gain Reference", null, SummaryGroup.Stated, "The level the stated gains refer to.", s => Text(s.Stated?.GainReference)),
        Stated("stated-peak", "Stated Peak", "dBFS", "The sample peak the first audio stream states.", l => l.Peak),
        Stated("stated-maximum-true-peak-level", "Stated Maximum True Peak Level", "dBTP", "The maximum true peak level the first audio stream states.", l => l.TruePeak),
        Stated("stated-integrated-loudness", "Stated Integrated Loudness", "LUFS", "The integrated loudness the first audio stream states.", l => l.IntegratedLoudness),
        Stated("stated-loudness-range", "Stated Loudness Range", "LU", "The loudness range the first audio stream states.", l => l.LoudnessRange),
        Stated("stated-dialogue-level", "Stated Dialogue Level", "dBFS", "The dialogue level the first audio stream states.", l => l.DialogueLevel),

        Tag("title", TagFieldKind.Title, "The title from the file's tags."),
        Tag("artist", TagFieldKind.Artist, "The artist from the file's tags."),
        Tag("album", TagFieldKind.Album, "The album from the file's tags."),
        Tag("album-artist", TagFieldKind.AlbumArtist, "The album artist from the file's tags."),
        Tag("composer", TagFieldKind.Composer, "The composer from the file's tags."),
        Tag("genre", TagFieldKind.Genre, "The genre from the file's tags; not compared between tags."),
        Tag("track", TagFieldKind.Track, "The track number from the file's tags, with the total where the tag states one."),
        Tag("disc", TagFieldKind.Disc, "The disc number from the file's tags, with the total where the tag states one."),
        Tag("year", TagFieldKind.Year, "The year or date from the file's tags."),
        Column("tag-differences", "Tag Differences", null, SummaryGroup.TagContents, "The fields on which the file's tags disagree.", s => Text(string.Join(", ", s.MergedTags.Where(t => t.Differs).Select(t => TagMerge.Name(t.Kind))))),
        Column("tags", "Tags", null, SummaryGroup.TagContents, "The metadata tags the file holds, such as ID3v2 or APEv2.", s => Text(s.Tags.Count > 0 ? string.Join(", ", s.Tags) : null)),

        Column("verified", "Verified", null, SummaryGroup.DecodedAudio, "Whether the stored checksums match, never a verdict about the audio's quality or origin: No, Unknown, No checksum, Yes or Not decoded.", Verified),
        Measured("integrated-loudness", "Integrated Loudness", "LUFS", "The loudness of the whole first audio stream, measured from the decoded audio (ITU-R BS.1770-5).", d => d.IntegratedLoudnessTenths, Tenths),
        Measured("loudness-range", "Loudness Range", "LU", "The spread of the short-term loudness of the first audio stream (EBU Tech 3342).", d => d.LoudnessRangeTenths, Tenths),
        Measured("maximum-true-peak-level", "Maximum True Peak Level", "dBTP", "The highest value of the waveform between the samples of the first audio stream (ITU-R BS.1770-5 Annex 2).", d => d.TruePeakTenths, Tenths),
        Measured("sample-peak", "Sample Peak", "dBFS", "The highest sample of the first audio stream.", d => d.SamplePeakTenths, Tenths),
        Measured("spectral-cutoff", "Spectral Cutoff", "Hz", "The frequency where the frames' own steps end in the first audio stream's spectrum: a measured edge, not an encoder's stated lowpass.", d => d.SpectralCutoff, Whole),
        Measured("spectral-bandwidth", "Spectral Bandwidth", "Hz", "The highest frequency of the first audio stream's spectrum 20 dB or more above the floor over it.", d => d.SpectralBandwidth, Whole),
        Measured("partial-cutoff", "Partial Cutoff", "Hz", "A ceiling that only a part of the frames of the first audio stream shows.", d => d.PartialCutoff, Whole),
        Measured("side-cutoff", "Side Cutoff", "Hz", "The spectral cutoff of the side signal of the first audio stream.", d => d.SideCutoff, Whole),
        Measured("nyquist-edge-rate", "Nyquist Edge Rate", "Hz", "The lower rate whose Nyquist frequency the first audio stream's spectrum steps down at.", d => d.NyquistEdgeRate, Whole),
        Measured("coherence-from", "Inter-Channel Coherence from", "Hz", "The frequency from which the two channels of the first audio stream stay 85 % or more coherent.", d => d.CoherenceFrom, Whole),
        Measured("replicated-bands-from", "Replicated Bands from", "Hz", "The frequency from which the spectrum's fine structure repeats that of a lower band.", d => d.ReplicatedBandsFrom, Whole),
        Measured("spectral-slope", "Spectral Slope", "dB/kHz", "How steeply the average spectrum of the first audio stream falls at the top of the search.", d => d.SpectralSlopeTenths, Tenths),
        Measured("spectral-holes", "Spectral Holes", "%", "The share of the spectrum's cells with signal that are holes.", d => d.SpectralHolesTenths, Tenths),
        Measured("clipping-runs", "Clipping Runs", null, "The runs of samples at full scale in the first audio stream.", d => d.ClippingRuns, Whole),
        Measured("silence-stretches", "Digital Silence Stretches", null, "The stretches of 10 ms or more of digital silence in the first audio stream.", d => d.SilentStretches, Whole),
        Measured("low-bits-changes", "Changes of Low Bits Unused", null, "How often the number of unused low bits changes between spans of the first audio stream.", d => d.LowBitsChanges, Whole),
        Column("decoded-on", "Decoded on", null, SummaryGroup.DecodedAudio, "When the audio was decoded for the figures, and by which version of Encspect.", s => s.Decoded is { DecodedAt: { } time } decoded
            ? new SummaryValue($"{time.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)} {decoded.DecodedBy}".TrimEnd(), time.ToUniversalTime().Ticks)
            : default),
    ];

    private static readonly Dictionary<string, SummaryColumn> ById = All.ToDictionary(c => c.Id, StringComparer.Ordinal);

    // The column of an ID, or null for an ID no column has.
    public static SummaryColumn? Find(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return ById.GetValueOrDefault(id);
    }

    private static SummaryColumn Column(string id, string name, string? unit, SummaryGroup group, string description, Func<ReportSummary, SummaryValue> value) =>
        new(id, name, unit, group, description, value);

    // A stated level, which the summary holds in hundredths of its unit.
    private static SummaryColumn Stated(string id, string name, string unit, string description, Func<StatedSummary, int?> level) =>
        Column(id, name, unit, SummaryGroup.Stated, description, s => s.Stated is { } stated && level(stated) is { } value
            ? new SummaryValue(StatedText.Number(value), value)
            : default);

    // A figure of the decoded audio. One that does not exist reads "none" with the reason, and has no number, so it sorts after the figures.
    private static SummaryColumn Measured(string id, string name, string? unit, string description, Func<DecodedSummary, long?> figure, Func<long, string> text) =>
        Column(id, name, unit, SummaryGroup.DecodedAudio, description, s =>
        {
            if (s.Decoded is not { } decoded)
            {
                return default;
            }

            return figure(decoded) is { } value ? new SummaryValue(text(value), value, decoded.Coverage)
                : decoded.Absent.TryGetValue(id, out string? why)
                    // That a figure does not exist may only hold for the part of the audio that was measured.
                    ? new SummaryValue("none", null, decoded.Coverage is { } coverage ? $"{why}; {coverage}" : why) { SortsLast = true }
                : default;
        });

    private static string Tenths(long value) => MeasurementText.Tenths((int)value);

    private static string Whole(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static SummaryValue Verified(ReportSummary summary)
    {
        if (summary.Decoded is not { } decoded)
        {
            return default;
        }

        string word = decoded.State switch
        {
            VerificationState.Differs => "No",
            VerificationState.Unknown => "Unknown",
            VerificationState.NoChecksum => "No checksum",
            VerificationState.Verified => "Yes",
            _ => "Not decoded",
        };
        return decoded.State == VerificationState.NotDecoded
            ? new SummaryValue(word, null, decoded.Verification) { SortsLast = true }
            : new SummaryValue(word, (int)decoded.State, decoded.Verification);
    }

    // A column of one field of the tags; a track, disc or year sorts by the number it starts with.
    private static SummaryColumn Tag(string id, TagFieldKind kind, string description) =>
        new(id, TagMerge.Name(kind), null, SummaryGroup.TagContents, description, s =>
        {
            string? text = s.MergedTags.FirstOrDefault(t => t.Kind == kind)?.Text;
            bool isNumbered = kind is TagFieldKind.Track or TagFieldKind.Disc or TagFieldKind.Year;
            // A double, so that a number of any length is one: a text among the numbers would put the sort out of order.
            return text is not null && isNumbered && double.TryParse(text.AsSpan(0, text.Length - text.AsSpan().TrimStart("0123456789").Length), NumberStyles.None, CultureInfo.InvariantCulture, out double number)
                ? new SummaryValue(text, number)
                : Text(text);
        })
        { TagField = kind };

    private static SummaryValue Text(string? text) => new(string.IsNullOrEmpty(text) ? null : text, null);

    private static SummaryValue Number(long? value) => value is { } number ? new SummaryValue(number.ToString(CultureInfo.InvariantCulture), number) : default;

    private static SummaryValue Decimal(double? value, int decimals) => new(ReportCsvWriter.Fixed(value, decimals), value);

    private static SummaryValue ObjectAudio(ReportSummary summary)
    {
        if (!summary.HasObjectAudio)
        {
            return default;
        }

        return summary.JocObjectCount is { } count
            ? new SummaryValue(Counts.Of(count, "JOC object", "JOC objects"), count)
            : new SummaryValue("Yes", 0);
    }

    // The counts sort by errors, then warnings, then infos, so the worst files come first when they sort descending.
    private static SummaryValue Findings(ReportSummary summary)
    {
        const long cap = (1 << 20) - 1;
        string?[] counts =
        [
            summary.TotalErrors > 0 ? Counts.Of(summary.TotalErrors, "error", "errors") : null,
            summary.TotalWarnings > 0 ? Counts.Of(summary.TotalWarnings, "warning", "warnings") : null,
            summary.TotalInfos > 0 ? Counts.Of(summary.TotalInfos, "info", "infos") : null,
        ];
        string text = string.Join(", ", counts.OfType<string>());
        return new SummaryValue(text.Length > 0 ? text : null, (Math.Min(summary.TotalErrors, cap) << 40) | (Math.Min(summary.TotalWarnings, cap) << 20) | Math.Min(summary.TotalInfos, cap));
    }
}
