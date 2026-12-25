using Encspect.Core;

namespace Encspect.Host;

[Flags]
public enum ReportSections
{
    None = 0,
    Tags = 1,
    Frames = 2,
    SideInfo = 4,
    Statistics = 8,
    Measurements = 16,
    Stated = 32,
}

// Which parts of a report the writers leave out, by the kinds the parsers give their nodes, never
// by name, so an APE item named "Frame" stays. Writers ask before they visit a node, so a hidden
// frame's children are never built.
public sealed class ReportFilter
{
    public ReportFilter(ReportSections hidden)
    {
        Hidden = hidden;
    }

    public static ReportFilter All { get; } = new(ReportSections.None);

    public ReportSections Hidden { get; }

    // True for the JSON writers to write the measurements' spectrogram and waveform grids (--measure-grids); the text and CSV
    // never hold them.
    public bool WritesGrids { get; init; }

    public bool ShowsMeasurements => !Hidden.HasFlag(ReportSections.Measurements);

    // The stated gain and loudness (StreamInfo.StatedLevels): a section of its own, which hiding tags or measurements leaves in.
    public bool ShowsStated => !Hidden.HasFlag(ReportSections.Stated);

    // Section names as the command line takes them.
    public static IReadOnlyDictionary<string, ReportSections> Names { get; } = new Dictionary<string, ReportSections>(StringComparer.OrdinalIgnoreCase)
    {
        ["tags"] = ReportSections.Tags,
        ["frames"] = ReportSections.Frames,
        ["side-info"] = ReportSections.SideInfo,
        ["statistics"] = ReportSections.Statistics,
        ["measurements"] = ReportSections.Measurements,
        ["stated"] = ReportSections.Stated,
    };

    public bool Includes(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);

        ReportSections section = node.Kind switch
        {
            NodeKind.Tag => ReportSections.Tags,
            NodeKind.Frame or NodeKind.FrameExtension => ReportSections.Frames,
            NodeKind.SideInfo => ReportSections.SideInfo,
            NodeKind.Statistics => ReportSections.Statistics,
            _ => ReportSections.None,
        };
        return section == ReportSections.None || !Hidden.HasFlag(section);
    }
}
