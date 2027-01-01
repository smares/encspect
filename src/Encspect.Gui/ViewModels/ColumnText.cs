using System.Globalization;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Gui.ViewModels;

// How the value of a column reads in the list, by its ID. Sorting never goes through these strings (FileRow.SortValue).
public static class ColumnText
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public static string? Of(SummaryColumn column, FileRow row)
    {
        ArgumentNullException.ThrowIfNull(column);
        ArgumentNullException.ThrowIfNull(row);

        return column.Id switch
        {
            "name" => row.Name,
            "folder" => row.Folder,
            "format" => row.FormatText,
            "codec" => row.Codec,
            "duration" => row.DurationText,
            "bitrate" => row.BitrateText,
            "sample-rate" => row.SampleRateText,
            "channel-mode" => row.ChannelMode,
            "channel-layout" => row.ChannelLayout,
            "encoder" => row.EncoderText,
            "written-by" => row.WriterText,
            "protection" => row.ProtectionText,
            "tags" => row.Tags,
            _ => row.Summary is { } summary ? OfSummary(column, summary.Summary) : null,
        };
    }

    private static string? OfSummary(SummaryColumn column, ReportSummary summary)
    {
        SummaryValue value = column.ValueOf(summary);
        if (value.Text is not { } text)
        {
            return null;
        }

        return column.Id switch
        {
            "size" => Format.Size(summary.Length!.Value),
            "modified" => Format.Date(summary.LastModified!.Value),
            "streams" => text,
            "samples" or "lost-samples" => Counts.Number((long)value.Number!.Value),
            "processor" => Format.Encoder(text, summary.ProcessorConfidence),
            "lossy-part" => Format.Encoder(text, summary.LossyPartConfidence),
            "coding-class" or "correction-file" or "extension-bitstream" => text,
            _ => column.Unit is { } unit ? text + " " + unit : text,
        };
    }
}
