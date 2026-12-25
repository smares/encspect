using Encspect.Core;

namespace Encspect.Host;

// How an extension pairing reads in the text output and the front ends, and its words in the JSON and CSV output (StreamInfo.Extension).
public static class ExtensionText
{
    // The text after "Extension bitstream: ": "consistent (x.ext)", "inconsistent (x.ext: 1 extension frame missing)", "inconsistent (x.ext: holds no extension
    // frames of this stream), not used", "missing (x.ext)", "unchecked (no folder to look in: the input is a stream)".
    public static string Describe(ExtensionPairing pairing)
    {
        ArgumentNullException.ThrowIfNull(pairing);

        return pairing.Status switch
        {
            ExtensionStatus.Consistent => WithSource("consistent", pairing.Source),
            ExtensionStatus.Inconsistent => $"inconsistent ({(pairing.Source is { } s ? s + ": " : string.Empty)}{string.Join("; ", pairing.Problems.Select(Short))}){(pairing.IsUsed ? string.Empty : ", not used")}",
            ExtensionStatus.Missing => WithSource("missing", pairing.Source),
            _ => $"unchecked ({(pairing.IsUnreadable && pairing.Source is { } unreadable ? unreadable + " cannot be read: " : string.Empty)}{pairing.Reason})",
        };
    }

    private static string WithSource(string status, string? source) => source is null ? status : $"{status} ({source})";

    private static string Short(ExtensionProblem problem) => problem.Kind switch
    {
        ExtensionProblemKind.Mismatch => "holds no extension frames of this stream",
        ExtensionProblemKind.FramesMissing => $"{Counts.Of(problem.Count, "extension frame", "extension frames")} missing",
        ExtensionProblemKind.FramesShort => $"{Counts.Of(problem.Count, "extension frame", "extension frames")} missing at an unknown place",
        ExtensionProblemKind.FramesLeft => $"{Counts.Of(problem.Count, "extension frame", "extension frames")} left over at an unknown place",
        ExtensionProblemKind.ChecksumsFail => $"{Counts.Of(problem.Count, "extension CRC", "extension CRCs")} {Counts.Agree(problem.Count, "fails", "fail")}",
        ExtensionProblemKind.Junk => $"{Counts.Of(problem.Count, "place", "places")} with bytes that are no extension frame",
        ExtensionProblemKind.Truncated => $"{Counts.Of(problem.Count, "extension frame", "extension frames")} cut",
        ExtensionProblemKind.PairingLost => "frames after a gap not paired",
        _ => $"{Counts.Of(problem.Count, "pair", "pairs")} {Counts.Agree(problem.Count, "does", "do")} not fit together",
    };

    // The status as JSON and CSV write it.
    public static string Word(ExtensionStatus status) => status switch
    {
        ExtensionStatus.Consistent => "consistent",
        ExtensionStatus.Inconsistent => "inconsistent",
        ExtensionStatus.Missing => "missing",
        _ => "unchecked",
    };

    public static string Word(ExtensionProblemKind kind) => kind switch
    {
        ExtensionProblemKind.Mismatch => "mismatch",
        ExtensionProblemKind.FramesMissing => "framesMissing",
        ExtensionProblemKind.FramesShort => "framesShort",
        ExtensionProblemKind.FramesLeft => "framesLeft",
        ExtensionProblemKind.ChecksumsFail => "checksumsFail",
        ExtensionProblemKind.Junk => "junk",
        ExtensionProblemKind.Truncated => "truncated",
        ExtensionProblemKind.PairingLost => "pairingLost",
        _ => "pairsFail",
    };
}
