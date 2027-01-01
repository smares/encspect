using System.Globalization;
using Encspect.Core;

namespace Encspect.Host;

// A header row and one row per file (RFC 4180): the command line's fixed columns, written as each file is analyzed, or the columns of SummaryColumns that a
// front end chose.
public static class ReportCsvWriter
{
    private static readonly string[] Columns =
    [
        "Path", "Format", "Streams", "Codec", "Coding Class", "Duration (s)", "Samples", "Lost Samples", "Average Bitrate (kbps)", "Sample Rate (Hz)", "Channel Mode",
        "Channel Layout", "Encoder", "Encoder Confidence", "Writer", "Writer Confidence", "Processor", "Processor Confidence", "Lossy Part", "Lossy Part Confidence", "Correction File", "Extension Bitstream", "Tags", "Errors", "Warnings", "Infos", "HasObjectAudio", "JOC Object Count",
        "IsProtected", "Protection Scheme", "DRM Systems", "IsVerified", "Spectral Cutoff (Hz)", "Spectral Bandwidth (Hz)", "Nyquist Edge Rate (Hz)", "Spectral Slope (dB/kHz)", "Partial Cutoff (Hz)", "Side Cutoff (Hz)", "Inter-Channel Coherence from (Hz)", "Replicated Bands from (Hz)", "Spectral Holes (%)", "Stated Levels", "Stated Track Gain (dB)", "Stated Album Gain (dB)", "Stated Gain Reference", "Stated Peak (dBFS)", "Stated Maximum True Peak Level (dBTP)", "Stated Integrated Loudness (LUFS)", "Stated Loudness Range (LU)", "Stated Dialogue Level (dBFS)", "Sample Peak (dBFS)", "Maximum True Peak Level (dBTP)", "Clipping Runs",
        "Integrated Loudness (LUFS)", "Loudness Range (LU)", "Digital Silence Stretches", "Changes of Low Bits Unused", "Grid of the Changes (samples)",
    ];

    // The columns the writer formats from numbers: counts, durations, rates and the measured figures; they skip the guard against formulas.
    private static readonly int[] NumericColumns = [.. new[] { "Stated Levels", "Stated Track Gain (dB)", "Stated Album Gain (dB)", "Stated Peak (dBFS)", "Stated Maximum True Peak Level (dBTP)", "Stated Integrated Loudness (LUFS)", "Stated Loudness Range (LU)", "Stated Dialogue Level (dBFS)", "Streams", "Duration (s)", "Samples", "Average Bitrate (kbps)", "Sample Rate (Hz)", "Errors", "Warnings", "Infos", "JOC Object Count", "Spectral Cutoff (Hz)", "Spectral Bandwidth (Hz)", "Nyquist Edge Rate (Hz)", "Spectral Slope (dB/kHz)", "Partial Cutoff (Hz)", "Side Cutoff (Hz)", "Inter-Channel Coherence from (Hz)", "Replicated Bands from (Hz)", "Spectral Holes (%)", "Sample Peak (dBFS)", "Clipping Runs", "Digital Silence Stretches", "Changes of Low Bits Unused", "Grid of the Changes (samples)", "Maximum True Peak Level (dBTP)", "Integrated Loudness (LUFS)", "Loudness Range (LU)", "Lost Samples" }.Select(n => Array.IndexOf(Columns, n))];

    // The columns of the catalog that the command line's CSV has under another header than the catalog's name and unit, or as more than one column.
    private static readonly Dictionary<string, string[]> HeadersOf = new(StringComparer.Ordinal)
    {
        ["bitrate"] = ["Average Bitrate (kbps)"],
        ["object-audio"] = ["HasObjectAudio", "JOC Object Count"],
        ["protection"] = ["IsProtected", "Protection Scheme", "DRM Systems"],
        ["encoder"] = ["Encoder", "Encoder Confidence"],
        ["written-by"] = ["Writer", "Writer Confidence"],
        ["processor"] = ["Processor", "Processor Confidence"],
        ["lossy-part"] = ["Lossy Part", "Lossy Part Confidence"],
        ["findings"] = ["Errors", "Warnings", "Infos"],
        ["verified"] = ["IsVerified"],
    };

    public static void Write(IEnumerable<Report> reports, TextWriter writer) => Write(reports, writer, isVerifying: false);

    public static void Write(IEnumerable<Report> reports, TextWriter writer, bool isVerifying) => Write(reports, writer, isVerifying, ReportFilter.All);

    // isVerifying: the analysis asked for decoding (--verify or --measure), so IsVerified holds its verdict; otherwise it is empty for
    // every file, and a folder export never mixes verdicts from coded data alone with empty ones. The measured columns are empty
    // for a file without a figure, and for every file of an analysis that did not measure.
    // filter: only the stated columns follow it (--hide stated); the other sections are of the tree, which a row does not hold.
    public static void Write(IEnumerable<Report> reports, TextWriter writer, bool isVerifying, ReportFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(reports);
        ArgumentNullException.ThrowIfNull(writer);

        WriteRow(writer, Columns);
        foreach (Report report in reports)
        {
            ReportSummary s = ReportSummary.From(report);
            WriteRow(writer, Fields(s, isVerifying, filter.ShowsStated ? s.Stated : null), numeric: NumericColumns);
            writer.Flush();
        }
    }

    // The path and then the columns given, in their order, for files whose summary may still be missing: a column that the command line's CSV has too holds
    // what that holds, under the same header, and any other its catalog text. A file without a summary has its path, name and folder only.
    public static void Write(IEnumerable<(string Path, ReportSummary? Summary)> files, IReadOnlyList<SummaryColumn> columns, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(writer);

        // Where each field comes from: a column of the command line's CSV, or else (Index -1) the catalog column's own text.
        List<(string Header, int Index, SummaryColumn Column)> fields = [];
        foreach (SummaryColumn column in columns)
        {
            foreach (string header in HeadersOf.GetValueOrDefault(column.Id) ?? [column.Unit is { } unit ? $"{column.Name} ({unit})" : column.Name])
            {
                fields.Add((header, Array.IndexOf(Columns, header), column));
            }
        }

        // The path is the first field, before the columns'.
        int[] numeric = [.. Enumerable.Range(0, fields.Count)
            .Where(i => fields[i].Index >= 0 ? NumericColumns.Contains(fields[i].Index) : fields[i].Column.Unit is not null)
            .Select(i => i + 1)];
        WriteRow(writer, [Columns[0], .. fields.Select(f => f.Header)]);
        foreach ((string path, ReportSummary? summary) in files)
        {
            string?[]? shared = summary is null ? null : Fields(summary, isVerifying: summary.Decoded is not null, summary.Stated);
            WriteRow(writer,
            [
                path,
                .. fields.Select(f => f.Column.Id switch
                {
                    "name" => Path.GetFileName(path),
                    "folder" => Path.GetDirectoryName(path),
                    _ when summary is null => null,
                    _ => f.Index >= 0 ? shared![f.Index] : f.Column.ValueOf(summary).Text,
                }),
            ], numeric);
        }

        writer.Flush();
    }

    // The fields of one file in the order of Columns.
    private static string?[] Fields(ReportSummary s, bool isVerifying, StatedSummary? stated) =>
    [
        s.Source, s.Format, Count(s.Streams), s.Codec, CodingText.Word(s.CodingClass), Fixed(s.Duration, 3), s.Samples?.ToString(CultureInfo.InvariantCulture),
        s.Samples is null ? null : s.LostSamples.ToString(CultureInfo.InvariantCulture),
        Fixed(s.AverageBitrate, 1), s.SampleRate?.ToString(CultureInfo.InvariantCulture), s.ChannelMode, s.ChannelLayoutText, s.Encoder,
        s.EncoderConfidence?.ToString(), s.Writer, s.WriterConfidence?.ToString(), s.Processor, s.ProcessorConfidence?.ToString(), s.LossyPart, s.LossyPartConfidence?.ToString(), s.Correction is { } correction ? CorrectionText.Word(correction) : null, s.Extension is { } extension ? ExtensionText.Word(extension) : null, string.Join(", ", s.Tags), Count(s.TotalErrors), Count(s.TotalWarnings), Count(s.TotalInfos),
        s.Streams == 0 ? null : s.HasObjectAudio ? "true" : "false", s.JocObjectCount?.ToString(CultureInfo.InvariantCulture),
        s.Streams == 0 ? null : s.IsProtected ? "true" : "false",
        string.Join("; ", s.ProtectionSchemes), string.Join("; ", s.DrmSystems), isVerifying && s.Decoded?.IsVerified is { } verified ? (verified ? "true" : "false") : null, s.Decoded?.SpectralCutoff?.ToString(CultureInfo.InvariantCulture),
        s.Decoded?.SpectralBandwidth?.ToString(CultureInfo.InvariantCulture), s.Decoded?.NyquistEdgeRate?.ToString(CultureInfo.InvariantCulture), s.Decoded?.SpectralSlopeTenths is { } slopeTenths ? MeasurementText.Tenths(slopeTenths) : null, s.Decoded?.PartialCutoff?.ToString(CultureInfo.InvariantCulture), s.Decoded?.SideCutoff?.ToString(CultureInfo.InvariantCulture), s.Decoded?.CoherenceFrom?.ToString(CultureInfo.InvariantCulture), s.Decoded?.ReplicatedBandsFrom?.ToString(CultureInfo.InvariantCulture), s.Decoded?.SpectralHolesTenths is { } holes ? MeasurementText.Tenths(holes) : null,
        stated is { } claims ? Count(claims.Count) : null, Hundredths(stated?.TrackGain), Hundredths(stated?.AlbumGain), stated?.GainReference, Hundredths(stated?.Peak), Hundredths(stated?.TruePeak),
        Hundredths(stated?.IntegratedLoudness), Hundredths(stated?.LoudnessRange), Hundredths(stated?.DialogueLevel),
        s.Decoded?.SamplePeakTenths is { } peak ? MeasurementText.Tenths(peak) : null, s.Decoded?.TruePeakTenths is { } truePeak ? MeasurementText.Tenths(truePeak) : null, s.Decoded?.ClippingRuns?.ToString(CultureInfo.InvariantCulture),
        s.Decoded?.IntegratedLoudnessTenths is { } loudness ? MeasurementText.Tenths(loudness) : null, s.Decoded?.LoudnessRangeTenths is { } range ? MeasurementText.Tenths(range) : null,
        s.Decoded?.SilentStretches?.ToString(CultureInfo.InvariantCulture), s.Decoded?.LowBitsChanges?.ToString(CultureInfo.InvariantCulture), s.Decoded?.LowBitsGrid?.ToString(CultureInfo.InvariantCulture),
    ];

    private static string? Hundredths(int? value) => value is { } number ? StatedText.Number(number) : null;

    private static string Count(int value) => value.ToString(CultureInfo.InvariantCulture);

    // Rounded half to even, as the statistics in the report are.
    internal static string? Fixed(double? value, int decimals) =>
        value is { } number ? DecimalRounding.Round(number, decimals).ToString("F" + decimals, CultureInfo.InvariantCulture) : null;

    // numeric: the indexes of the fields the writer formats from numbers (counts, Fixed, the measured figures). A number cannot start a
    // formula (its first character is a digit, or a minus sign followed by a digit), so the guard against formulas skips it and a
    // negative figure reads back as a number.
    private static void WriteRow(TextWriter writer, IEnumerable<string?> fields, IReadOnlyCollection<int>? numeric = null)
    {
        writer.Write(string.Join(',', fields.Select((f, i) => Cell(f, numeric is not null && numeric.Contains(i)))));
        writer.Write("\r\n");
    }

    // A field the writer formats from a number is written as it is where it reads as one; every other, or a number-flagged field that does
    // not read as one, goes through the guard.
    internal static string Cell(string? value, bool isNumeric) => isNumeric && IsNumber(value) ? value! : Field(value);

    // An optional minus sign, digits, and optionally a point with digits: nothing a spreadsheet reads as a formula or a date.
    internal static bool IsNumber(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        ReadOnlySpan<char> rest = value.AsSpan(value[0] == '-' ? 1 : 0);
        int point = rest.IndexOf('.');
        ReadOnlySpan<char> whole = point < 0 ? rest : rest[..point];
        ReadOnlySpan<char> fraction = point < 0 ? default : rest[(point + 1)..];
        return whole.Length > 0 && whole.IndexOfAnyExceptInRange('0', '9') < 0 && (point < 0 || (fraction.Length > 0 && fraction.IndexOfAnyExceptInRange('0', '9') < 0));
    }

    // Encoder and writer names and paths come from files. Quoted where they hold a separator, quote or line
    // break; a leading =, +, -, @ or control character gets an apostrophe, so a spreadsheet shows
    // the text instead of evaluating it as a formula.
    private static string Field(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        if (value[0] is '=' or '+' or '-' or '@' || char.IsControl(value[0]))
        {
            value = "'" + value;
        }

        return value.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
    }
}
