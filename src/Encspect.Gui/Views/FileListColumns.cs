using System.Linq.Expressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Encspect.Gui.ViewModels;

namespace Encspect.Gui.Views;

// The columns of the file list.
internal static class FileListColumns
{
    private const double NameWidth = 260;
    private const double SeverityDot = 8;
    private const double CountGap = 4;
    private const double FindingsSpacing = 10;
    private const double FindingsMargin = 10;

    internal static void AddTo(FlatTreeDataGridSource<FileRow> source, ColumnSizer? sizer = null)
    {
        ColumnList<FileRow> columns = source.Columns;
        columns.Add(Column("Name", r => r.Name, nameof(FileRow.Name), (a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase), NameWidth));
        columns.Add(Column("Format", r => r.FormatText, nameof(FileRow.FormatText), (a, b) => string.Compare(a.FormatText, b.FormatText, StringComparison.OrdinalIgnoreCase), 104));
        columns.Add(CellColumn("Codec", () => CodecCell(), nameof(FileRow.Codec), (a, b) => string.Compare(a.Codec, b.Codec, StringComparison.OrdinalIgnoreCase), 128));
        columns.Add(Column("Duration", r => r.DurationText, nameof(FileRow.Duration), (a, b) => Nullable.Compare(a.Duration, b.Duration), 82, numeric: true));
        columns.Add(Column("Bitrate", r => r.BitrateText, nameof(FileRow.Bitrate), (a, b) => Nullable.Compare(a.Bitrate, b.Bitrate), 112, numeric: true));
        columns.Add(Column("Sample Rate", r => r.SampleRateText, nameof(FileRow.SampleRate), (a, b) => Nullable.Compare(a.SampleRate, b.SampleRate), 98, numeric: true));
        columns.Add(Column("Channel Mode", r => r.ChannelMode, nameof(FileRow.ChannelMode), (a, b) => string.Compare(a.ChannelMode, b.ChannelMode, StringComparison.OrdinalIgnoreCase), 110));
        columns.Add(CellColumn("Channel Layout", () => LayoutCell(), nameof(FileRow.ChannelLayout), (a, b) => string.Compare(a.ChannelLayout, b.ChannelLayout, StringComparison.OrdinalIgnoreCase), 110));
        columns.Add(Column("Encoder", r => r.EncoderText, nameof(FileRow.EncoderText), (a, b) => string.Compare(a.EncoderText, b.EncoderText, StringComparison.OrdinalIgnoreCase), 150));
        columns.Add(Column("Written by", r => r.WriterText, nameof(FileRow.WriterText), (a, b) => string.Compare(a.WriterText, b.WriterText, StringComparison.OrdinalIgnoreCase), 150));
        columns.Add(Column("Tags", r => r.Tags, nameof(FileRow.Tags), (a, b) => string.Compare(a.Tags, b.Tags, StringComparison.OrdinalIgnoreCase), 110));
        columns.Add(CellColumn("Protection", () => ProtectionCell(), nameof(FileRow.ProtectionText), (a, b) => string.Compare(a.ProtectionText, b.ProtectionText, StringComparison.OrdinalIgnoreCase), 92));
        columns.Add(CellColumn("Findings", () => FindingsCell(), nameof(FileRow.FindingsRank), (a, b) => Nullable.Compare(a.FindingsRank, b.FindingsRank), 112));

        // The widths above are what the columns start at where their headers fit; see ColumnSizer.
        if (sizer is null)
        {
            return;
        }

        foreach (ColumnBase<FileRow> column in columns.Cast<ColumnBase<FileRow>>())
        {
            if (column == columns[0])
            {
                sizer.AddFill(column, NameWidth);
            }
            else
            {
                sizer.Add(column, column.Width.Value, column.Header is "Findings" ? FindingsCellWidth : null);
            }
        }
    }

    // The width of the findings cell holding all three counts, each of up to three digits.
    private static double FindingsCellWidth(ColumnSizer.FontSpec font) =>
        2 * FindingsMargin + 3 * (SeverityDot + CountGap + font.TextWidth("999")) + 2 * FindingsSpacing;

    // "Protected", with the scheme and DRM systems as the tooltip.
    private static TextBlock ProtectionCell()
    {
        var text = new TextBlock { Margin = new Avalonia.Thickness(12, 0), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        text.Bind(TextBlock.TextProperty, CompiledBinding.Create<FileRow, string?>(r => r.ProtectionText));
        text.Bind(ToolTip.TipProperty, CompiledBinding.Create<FileRow, string?>(r => r.ProtectionTip));
        return text;
    }

    // Each column shows text and sorts by the typed figure behind it, so durations and bitrates sort as numbers. Equal figures keep the files'
    // names' order, so the order of a sorted list never depends on how the grid sorts.
    private static Comparison<FileRow?> Ordered(Comparison<FileRow> by, bool descending) => (a, b) =>
    {
        int result = descending ? by(b!, a!) : by(a!, b!);
        return result != 0 ? result : string.Compare(a!.Path, b!.Path, StringComparison.Ordinal);
    };

    private static TextColumn<FileRow, string?> Column(string header, Expression<Func<FileRow, string?>> text, string sortBy, Comparison<FileRow> by, double width, bool numeric = false) =>
        new(header, text, new GridLength(width), new TextColumnOptions<FileRow>
        {
            CanUserSortColumn = true,
            CanUserResizeColumn = true,
            CompareAscending = Ordered(by, false),
            CompareDescending = Ordered(by, true),
            TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
            TextAlignment = numeric ? Avalonia.Media.TextAlignment.Right : Avalonia.Media.TextAlignment.Left,
        })
        { Tag = sortBy };

    private static TemplateColumn<FileRow> CellColumn(string header, Func<Control> cell, string sortBy, Comparison<FileRow> by, double width) =>
        new(header, new FuncDataTemplate<FileRow>((_, _) => cell()), null, new GridLength(width), new TemplateColumnOptions<FileRow>
        {
            CanUserSortColumn = true,
            CanUserResizeColumn = true,
            CompareAscending = Ordered(by, false),
            CompareDescending = Ordered(by, true),
        })
        { Tag = sortBy };

    // The codec, with the pairing with its correction file as the tooltip.
    private static TextBlock CodecCell()
    {
        var text = new TextBlock { Margin = new Avalonia.Thickness(12, 0), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
        text.Bind(TextBlock.TextProperty, CompiledBinding.Create<FileRow, string?>(r => r.Codec));
        text.Bind(ToolTip.TipProperty, CompiledBinding.Create<FileRow, string?>(r => r.CodecTip));
        return text;
    }

    // The layout's name, with its speakers as the tooltip.
    private static TextBlock LayoutCell()
    {
        var text = new TextBlock { Margin = new Avalonia.Thickness(12, 0), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
        text.Bind(TextBlock.TextProperty, CompiledBinding.Create<FileRow, string?>(r => r.ChannelLayout));
        text.Bind(ToolTip.TipProperty, CompiledBinding.Create<FileRow, string?>(r => r.ChannelLayoutTip));
        return text;
    }

    // The counts of errors, warnings and infos, each after a dot of its severity's color; zero
    // counts are left out.
    private static StackPanel FindingsCell()
    {
        var cell = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = FindingsSpacing, Margin = new Avalonia.Thickness(FindingsMargin, 0), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        cell.Children.Add(Count("error", CompiledBinding.Create<FileRow, string?>(r => r.ErrorsText)));
        cell.Children.Add(Count("warning", CompiledBinding.Create<FileRow, string?>(r => r.WarningsText)));
        cell.Children.Add(Count("info", CompiledBinding.Create<FileRow, string?>(r => r.InfosText)));
        return cell;

        static StackPanel Count(string severity, CompiledBinding text)
        {
            var dot = new Avalonia.Controls.Shapes.Ellipse { Width = SeverityDot, Height = SeverityDot, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
            dot.Classes.Add("severity");
            dot.Classes.Add(severity);
            var label = new TextBlock { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
            label.Bind(TextBlock.TextProperty, text);
            var count = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = CountGap };
            count.Children.Add(dot);
            count.Children.Add(label);
            count.Bind(Visual.IsVisibleProperty, new CompiledBinding(text.Path!) { Converter = ObjectConverters.IsNotNull });
            return count;
        }
    }
}
