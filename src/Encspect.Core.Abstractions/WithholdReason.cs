namespace Encspect.Core;

// Why a decoder holds back output of units it read and decoded (DecodeContext.Withhold, docs/design/lossy-decoders.md, "Withheld
// output"). The values are the order the writers list the reasons in; a new reason goes at the end.
public enum WithholdReason
{
    // The output after a gap or an unreadable unit that depends on the state the lost unit left: an overlap, a filter's history, a
    // predictor that has not converged.
    AfterGap,

    // The output after frames of 0 bytes (Opus DTX or lost frames), which carry no data to decode.
    EmptyFrame,

    // A Layer III frame whose main data begin in bytes that are not available (before the stream, or in a lost frame).
    MainDataUnavailable,

    // The span a change of coding mode affects, where a decoder withholds it instead of smoothing it.
    ModeTransition,

    // Output of a unit whose checksum failed (docs/design/damaged-units.md): the one reason whose audio is still decoded and written to
    // the front end's sink; only the measurements leave it out. Reported with DecodeContext.WithholdFromMeasurements, never DecodeContext.Withhold.
    ChecksumFailed,

    // Output of a conversion whose filter reaches over samples that are not there: before a gap and at the stream's two ends (docs/design/dsd-to-pcm.md,
    // decision 5). Reported by the host's converter itself, never by a decoder.
    FilterEdge,
}

public static class WithholdReasons
{
    public const int Count = 6;

    // The reason as the writers spell it in text: "after a gap".
    public static string Text(WithholdReason reason) => reason switch
    {
        WithholdReason.AfterGap => "after a gap",
        WithholdReason.EmptyFrame => "frames of 0 bytes",
        WithholdReason.MainDataUnavailable => "main data not available",
        WithholdReason.ModeTransition => "mode transition",
        WithholdReason.ChecksumFailed => "checksum failed",
        WithholdReason.FilterEdge => "filter edge",
        _ => throw new ArgumentOutOfRangeException(nameof(reason)),
    };

    // The reason as JSON spells it: "afterGap".
    public static string Key(WithholdReason reason) => reason switch
    {
        WithholdReason.AfterGap => "afterGap",
        WithholdReason.EmptyFrame => "emptyFrame",
        WithholdReason.MainDataUnavailable => "mainDataUnavailable",
        WithholdReason.ModeTransition => "modeTransition",
        WithholdReason.ChecksumFailed => "checksumFailed",
        WithholdReason.FilterEdge => "filterEdge",
        _ => throw new ArgumentOutOfRangeException(nameof(reason)),
    };
}

// The withheld samples of a stream by reason; a struct, so that records holding it compare by value.
public readonly record struct WithheldCounts(long AfterGap, long EmptyFrame, long MainDataUnavailable, long ModeTransition, long ChecksumFailed = 0, long FilterEdge = 0)
{
    public long this[WithholdReason reason] => reason switch
    {
        WithholdReason.AfterGap => AfterGap,
        WithholdReason.EmptyFrame => EmptyFrame,
        WithholdReason.MainDataUnavailable => MainDataUnavailable,
        WithholdReason.ModeTransition => ModeTransition,
        WithholdReason.ChecksumFailed => ChecksumFailed,
        WithholdReason.FilterEdge => FilterEdge,
        _ => throw new ArgumentOutOfRangeException(nameof(reason)),
    };

    public long Total => AfterGap + EmptyFrame + MainDataUnavailable + ModeTransition + ChecksumFailed + FilterEdge;

    public static WithheldCounts From(ReadOnlySpan<long> byReason) => new(byReason[0], byReason[1], byReason[2], byReason[3], byReason[4], byReason[5]);
}
