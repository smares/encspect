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
            "verified" when row.DecodeNote is { } note => note.Text,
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

        if (column.NeedsDecoding)
        {
            return OfDecoded(column, summary.Decoded!, value, text);
        }

        return column.Id switch
        {
            "size" => Format.Size(summary.Length!.Value),
            "modified" => Format.Date(summary.LastModified!.Value),
            "samples" or "lost-samples" => Counts.Number((long)value.Number!.Value),
            "processor" => Format.Encoder(text, summary.ProcessorConfidence),
            "lossy-part" => Format.Encoder(text, summary.LossyPartConfidence),
            "coding-class" or "correction-file" or "extension-bitstream" => text,
            _ => column.Unit is { } unit ? text + " " + unit : text,
        };
    }

    // A figure that covers only part of the audio ends with "*"; its tooltip says how much.
    private static string OfDecoded(SummaryColumn column, DecodedSummary decoded, SummaryValue value, string text)
    {
        if (column.Id == "decoded-on")
        {
            // The version without its build, which the tooltip has.
            return $"{Format.Date(decoded.DecodedAt!.Value)}, {decoded.DecodedBy?.Split('+')[0]}";
        }

        if (column.Id == "verified")
        {
            return text;
        }

        if (value.Number is not { } number)
        {
            return decoded.Coverage is null ? text : text + " *";
        }

        string figure = column.Unit switch
        {
            "Hz" => Counts.Number((long)number) + " Hz",
            { } unit => text + " " + unit,
            _ => Counts.Number((long)number),
        };
        return decoded.Coverage is null ? figure : figure + " *";
    }

    // What a cell of a decoded column says beyond its text: what a verdict rests on and when it was made, why a figure does not exist, or what part
    // of the audio one covers.
    public static string? DecodedTip(SummaryColumn column, FileRow row)
    {
        ArgumentNullException.ThrowIfNull(column);
        ArgumentNullException.ThrowIfNull(row);

        if (column.Id == "verified" && row.DecodeNote is { } note)
        {
            return note.Reason;
        }

        if (row.Summary?.Summary is not { Decoded: { } decoded } summary)
        {
            return null;
        }

        if (column.Id == "decoded-on")
        {
            return decoded.DecodedAt is { } made ? $"Decoded on {Format.Date(made)} by Encspect {decoded.DecodedBy}." : null;
        }

        if (column.ValueOf(summary).Note is not { Length: > 0 } text)
        {
            return null;
        }

        string sentence = char.ToUpperInvariant(text[0]) + text[1..];
        return column.Id == "verified" && decoded.DecodedAt is { } time
            ? $"{sentence.TrimEnd('.')}. Decoded on {Format.Date(time)} by Encspect {decoded.DecodedBy}."
            : sentence;
    }
}
