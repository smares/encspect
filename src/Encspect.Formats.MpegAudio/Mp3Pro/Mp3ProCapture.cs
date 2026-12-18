namespace Encspect.Formats.MpegAudio.Mp3Pro;

// What the decoder needs of one frame's element beyond the record: the values the scan summed and the grid it settled on, filled in while the decoder replays the scan.
internal sealed class SbrCapture
{
    public bool IsValid { get; set; }

    public required SbrHeader Header { get; init; }

    public required Mp3ProBands Tables { get; init; }

    public bool IsMono { get; init; }

    public bool IsCoupled { get; set; }

    public bool PseudoStereo { get; set; }

    public int Channels { get; set; }

    public SbrChannelCapture[] Channel { get; } = [new(), new()];
}

internal sealed class SbrChannelCapture
{
    public SbrGrid Grid { get; set; } = null!;

    // The leading border the frame is adjusted from, after any re-bordering (the noise floors' first border follows it).
    public int LeadingBorder { get; set; }

    public bool IsBalance { get; set; }

    // Per envelope the summed steps per band of its resolution (a balance channel's doubled), and per noise envelope the summed steps held between 0 and 35.
    public double[][] Levels { get; set; } = [];

    public int[][] Noise { get; set; } = [];

    public int InverseFiltering { get; set; }

    // The 3-bit field in force after the frame.
    public int PatchField { get; set; }

    public List<SbrBlockComponent> Block { get; set; } = [];
}
