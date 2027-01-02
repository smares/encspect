using Encspect.Core;
using Encspect.Host;

namespace Encspect.Gui.ViewModels;

// What a row of the file list keeps of a report: the summary the CSV writes, whether the bitrate
// varies, and why the file was not analyzed. The report itself is dropped, so a folder of thousands
// of files does not hold thousands of trees.
public sealed record FileSummary(ReportSummary Summary, bool? IsVbr, string? Problem)
{
    // How the first stream that has one stands with its correction file (or else with its extension bitstream), worded as the command line words it ("Correction file: consistent
    // (x.wvc), lossless with its correction file"); null for a file without the concept.
    public string? Correction { get; init; }

    // The paths of the companion files the analysis looked for, found or not, taken from the report (Report.Companions and the pairings' sources), so the
    // summary cache can key the file by them without knowing any format.
    public IReadOnlyList<string> CompanionPaths { get; init; } = [];

    // For each path of CompanionPaths, the length of the companion as the report read it, or null where the report found none. The cache compares them with the
    // files as they are once the analysis is done, and does not keep a summary a companion that changed meanwhile contradicts.
    public IReadOnlyList<long?> CompanionLengths { get; init; } = [];

    // Whether a stream has a decoder that did not run because decoding was not asked for, as the detail window's Decode Audio asks (a PCM stream, which
    // declares no checksum, included: its decoding is for the measurements).
    public bool CanDecodeAudio { get; init; }

    // Whether the analysis found no audio: no format was detected, or the file has streams and none is audio (the summary's duration and codec come from the first
    // audio stream and are null without one). A detected format without any stream stays false: a damaged header or a parser failure says nothing about the
    // audio, and a parser may keep audio it does not report as a stream. The file name never enters.
    public bool FoundNoAudio => Summary.Format is null || (Summary.Streams > 0 && Summary.Duration is null);

    public static FileSummary From(Report report)
    {
        ArgumentNullException.ThrowIfNull(report);

        bool? isVbr = report.Streams.Count > 0 ? report.Streams.Any(s => s.IsVbr) : null;
        string? problem = FileReports.IsNotAnalyzed(report) ? report.Findings[0].Message : null;
        List<(string Path, long? Length)> lookedFor = LookedFor(report);
        CorrectionPairing? pairing = report.Streams.Select(s => s.Correction).FirstOrDefault(c => c is not null);
        // A list's analysis does not decode: a verdict over coded data alone is not shown as one of a decoding.
        return new FileSummary(ReportSummary.From(report) with { Decoded = null, IsVerified = null }, isVbr, problem)
        {
            CanDecodeAudio = report.Streams.Any(s => s.Verification is { Decoding: DecodeStatus.NotRequested }),
            Correction = pairing is not null ? CorrectionLine(pairing) : report.Streams.Select(s => s.Extension).FirstOrDefault(e => e is not null) is { } extension ? ExtensionLine(extension) : null,
            CompanionPaths = lookedFor.Select(l => l.Path).ToList(),
            CompanionLengths = lookedFor.Select(l => l.Length).ToList(),
        };
    }

    // The line the stream's pairing gets in the command line's text output.
    internal static string CorrectionLine(CorrectionPairing pairing) => "Correction file: " + CorrectionText.Describe(pairing);

    internal static string ExtensionLine(ExtensionPairing pairing) => "Extension bitstream: " + ExtensionText.Describe(pairing);

    // The pairing without the sentence about what it means for the stream, which the coding line of a hybrid stream already says.
    internal static string CorrectionDetails(CorrectionPairing pairing)
    {
        string line = CorrectionText.Describe(pairing);
        foreach (string meaning in new[] { ", lossless with its correction file", ", lossy without its correction file" })
        {
            if (line.EndsWith(meaning, StringComparison.Ordinal))
            {
                line = line[..^meaning.Length];
            }
        }

        return "Correction file: " + line;
    }

    private static List<(string Path, long? Length)> LookedFor(Report report)
    {
        var paths = new List<(string Path, long? Length)>();
        string? folder = Path.GetDirectoryName(report.Source);
        foreach (CompanionReport companion in report.Companions)
        {
            paths.Add((companion.Report.Source, companion.Report.Root.Length));
        }

        // A pairing that is unchecked and not unreadable was not looked for (or was found, and is listed above).
        foreach (CorrectionPairing pairing in report.Streams.Select(s => s.Correction).OfType<CorrectionPairing>())
        {
            if (pairing.Source is { Length: > 0 } source && (pairing.Status != CorrectionStatus.Unchecked || pairing.IsUnreadable))
            {
                paths.Add((string.IsNullOrEmpty(folder) ? source : Path.Combine(folder, source), null));
            }
        }

        foreach (ExtensionPairing pairing in report.Streams.Select(s => s.Extension).OfType<ExtensionPairing>())
        {
            if (pairing.Source is { Length: > 0 } source && (pairing.Status != ExtensionStatus.Unchecked || pairing.IsUnreadable))
            {
                paths.Add((string.IsNullOrEmpty(folder) ? source : Path.Combine(folder, source), null));
            }
        }

        return [.. paths.GroupBy(p => p.Path, StringComparer.Ordinal).Select(g => g.First())];
    }
}
