namespace Encspect.Core;

// Why a decoder holds back output of units it read and decoded (DecodeContext.Withhold, docs/design/lossy-decoders.md, "Withheld
// output"). The values are the order the writers list the reasons in; a new reason goes at the end.
public enum WithholdReason
{
    // The output after a gap or an unreadable unit that depends on the state the lost unit left: an overlap, a filter's history, a
    // predictor that has not converged. Not written (DecodeContext.Withhold), but for output a decoder writes while a state restarted at the gap settles (WithholdFromMeasurements).
    AfterGap,

    // The output after frames of 0 bytes (Opus DTX or lost frames), which carry no data to decode.
    EmptyFrame,

    // A Layer III frame whose main data begin in bytes that are not available (before the stream, or in a lost frame).
    MainDataUnavailable,

    // The span a change of coding mode affects, where a decoder withholds it instead of smoothing it, and FLAC's frames of another channel count or bit
    // depth than the stream's output, which has no place for them.
    ModeTransition,

    // Output of a unit whose checksum failed (docs/design/damaged-units.md): the one reason whose audio is still decoded and written to
    // the front end's sink; only the measurements leave it out. Reported with DecodeContext.WithholdFromMeasurements, never DecodeContext.Withhold.
    ChecksumFailed,

    // Output of a conversion whose filter reaches over samples that are not there: before a gap and at the stream's two ends (docs/design/dsd-to-pcm.md,
    // decision 5). Reported by the host's converter itself, never by a decoder.
    FilterEdge,

    // Output of a block that carries the core band alone because no SBR header has been accepted yet (ISO/IEC 14496-3 4.5.2.8.2: the SBR decoder upsamples and adjusts the delay only): written like
    // the checksum failed output, with the measurements leaving it out. Reported with DecodeContext.WithholdFromMeasurements, never DecodeContext.Withhold.
    NoSbrHeader,

    // Output that may depend on a filter the stream does not state where decoding starts (ISO/IEC 23003-3 7.13.12: xHE-AAC whose first decoded frame is of the linear prediction
    // domain without lpc0), computed from the clause's stand-in filter, or on parameters the stream codes against units before its first (low-delay MPEG Surround in a cut stream), or on a filter that runs in after lost data (WMA Professional's 32 kbit/s mode): written, with the measurements leaving it out. Reported with DecodeContext.WithholdFromMeasurements, never DecodeContext.Withhold.
    StartUpFilter,

    // Output of an MP3+V frame that waits for a Fat Data Block, or whose PlusV data are missing or invalid: the core alone, written as the specification has it (PlusV
    // Specification 1.1, 4.1) and left out of the measurements (docs/design/mp3v.md, "What is withheld"). Reported with DecodeContext.WithholdFromMeasurements only.
    NoFatBlock,

    // Output of an mp3PRO or MP3+V frame whose ancillary data are another extension's: the core without this stream's upper band, written and left out of the
    // measurements (docs/design/mp3-combinations.md). Reported with DecodeContext.WithholdFromMeasurements only.
    OtherExtension,

    // Output of an MP3 Surround frame that carries no usable element, or that follows damage: the stereo downmix in the front channels, or channels that depend on what was lost,
    // written and left out of the measurements (docs/design/mp3-surround.md). Reported with DecodeContext.WithholdFromMeasurements only.
    NoSurroundElement,

    // Output of a unit that is damaged although no checksum failed, and what depends on it: the parser's finding (CodedFrame.IsInDoubt) or the decoder's. Written like the checksum
    // failed output, with the measurements leaving it out; a unit for which both hold is "checksum failed". Reported with DecodeContext.WithholdFromMeasurements only.
    DamagedFrame,
}

public static class WithholdReasons
{
    public const int Count = 12;

    // The reason as the writers spell it in text: "after a gap".
    public static string Text(WithholdReason reason) => reason switch
    {
        WithholdReason.AfterGap => "after a gap",
        WithholdReason.EmptyFrame => "frames of 0 bytes",
        WithholdReason.MainDataUnavailable => "main data not available",
        WithholdReason.ModeTransition => "mode transition",
        WithholdReason.ChecksumFailed => "checksum failed",
        WithholdReason.FilterEdge => "filter edge",
        WithholdReason.NoSbrHeader => "no SBR header",
        WithholdReason.StartUpFilter => "start-up filter",
        WithholdReason.NoFatBlock => "no fat block",
        WithholdReason.OtherExtension => "another extension's data",
        WithholdReason.NoSurroundElement => "no Surround element",
        WithholdReason.DamagedFrame => "damaged frame",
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
        WithholdReason.NoSbrHeader => "noSbrHeader",
        WithholdReason.StartUpFilter => "startUpFilter",
        WithholdReason.NoFatBlock => "noFatBlock",
        WithholdReason.OtherExtension => "otherExtension",
        WithholdReason.NoSurroundElement => "noSurroundElement",
        WithholdReason.DamagedFrame => "damagedFrame",
        _ => throw new ArgumentOutOfRangeException(nameof(reason)),
    };
}

// The withheld samples of a stream by reason; a struct, so that records holding it compare by value.
public readonly record struct WithheldCounts(long AfterGap, long EmptyFrame, long MainDataUnavailable, long ModeTransition, long ChecksumFailed = 0, long FilterEdge = 0, long NoSbrHeader = 0, long StartUpFilter = 0, long NoFatBlock = 0, long OtherExtension = 0, long NoSurroundElement = 0, long DamagedFrame = 0)
{
    public long this[WithholdReason reason] => reason switch
    {
        WithholdReason.AfterGap => AfterGap,
        WithholdReason.EmptyFrame => EmptyFrame,
        WithholdReason.MainDataUnavailable => MainDataUnavailable,
        WithholdReason.ModeTransition => ModeTransition,
        WithholdReason.ChecksumFailed => ChecksumFailed,
        WithholdReason.FilterEdge => FilterEdge,
        WithholdReason.NoSbrHeader => NoSbrHeader,
        WithholdReason.StartUpFilter => StartUpFilter,
        WithholdReason.NoFatBlock => NoFatBlock,
        WithholdReason.OtherExtension => OtherExtension,
        WithholdReason.NoSurroundElement => NoSurroundElement,
        WithholdReason.DamagedFrame => DamagedFrame,
        _ => throw new ArgumentOutOfRangeException(nameof(reason)),
    };

    public long Total => AfterGap + EmptyFrame + MainDataUnavailable + ModeTransition + ChecksumFailed + FilterEdge + NoSbrHeader + StartUpFilter + NoFatBlock + OtherExtension + NoSurroundElement + DamagedFrame;

    public static WithheldCounts From(ReadOnlySpan<long> byReason) => new(byReason[0], byReason[1], byReason[2], byReason[3], byReason[4], byReason[5], byReason[6], byReason[7], byReason[8], byReason[9], byReason[10], byReason[11]);
}
