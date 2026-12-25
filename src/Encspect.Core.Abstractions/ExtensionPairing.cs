namespace Encspect.Core;

public enum ExtensionStatus
{
    // Every frame that announces an extension has its frame, every CRC of both kinds holds and no extension frame is left over.
    Consistent,

    // The file was found and frames are missing, damaged or left over (Problems says which). IsUsed says whether the pair is read with it.
    Inconsistent,

    // The host looked for the extension bitstream and found none.
    Missing,

    // The host did not look, or could not read the file (Reason says why).
    Unchecked,
}

public enum ExtensionProblemKind
{
    // The companion holds no extension frames, or belongs to another stream.
    Mismatch,

    // Extension frames that are missing for frames that announce one, at a known place.
    FramesMissing,

    // Fewer extension frames than the stream takes, where no gap or cut says which are missing: the pairs may be shifted.
    FramesShort,

    // More extension frames than the stream takes, where no gap says which are too many: the pairs may be shifted.
    FramesLeft,

    // Extension frames whose CRC fails.
    ChecksumsFail,

    // Places of bytes that are no extension frame.
    Junk,

    // Extension frames that are cut short of the length they state.
    Truncated,

    // Frames after a gap whose number of lost frames cannot be counted, or all of them after a gap before the first, so that they are not paired.
    PairingLost,

    // Pairs whose multichannel CRC fails or whose data run past the joined string.
    PairsFail,
}

// One kind of problem between the files, with how many cases and the main tree's node of the first.
public sealed record ExtensionProblem(ExtensionProblemKind Kind, long Count, Node Node);

// The state of a stream's extension bitstream (ISO/IEC 13818-3 2.5), which the parser sets (StreamInfo.Extension). The status words are those of
// correction files.
public sealed record ExtensionPairing
{
    public required ExtensionStatus Status { get; init; }

    // The companion's name, where the host looked for one.
    public string? Source { get; init; }

    // Whether the frames are read together with the file.
    public bool IsUsed { get; init; }

    public IReadOnlyList<ExtensionProblem> Problems { get; init; } = [];

    // Why the pair is unchecked, or why a stream that announces an extension does not get the file.
    public string? Reason { get; init; }

    // True where the file exists and could not be read (Status is Unchecked).
    public bool IsUnreadable { get; init; }
}
