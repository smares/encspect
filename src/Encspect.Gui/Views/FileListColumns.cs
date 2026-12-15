using System.Linq.Expressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Encspect.Gui.ViewModels;

namespace Encspect.Gui.Views;

// The columns of the file list.
internal static class FileListColumns
{
    private const double NameWidth = 180;
    private const double SeverityDot = 8;
    private const double CountGap = 4;
    private const double FindingsSpacing = 10;
    private const double FindingsMargin = 10;

    internal static void AddTo(TableView grid, ColumnSizer? sizer = null)
    {
        Column(grid, "Name", nameof(FileRow.Name), NameWidth, Text(r => r.Name));
        Column(grid, "Format", nameof(FileRow.FormatText), 116, Text(r => r.FormatText));
        Column(grid, "Codec", nameof(FileRow.Codec), 148, CodecCell);
        Column(grid, "Duration", nameof(FileRow.Duration), 82, Text(r => r.DurationText, numeric: true));
        Column(grid, "Bitrate", nameof(FileRow.Bitrate), 132, Text(r => r.BitrateText, numeric: true));
        Column(grid, "Sample Rate", nameof(FileRow.SampleRate), 98, Text(r => r.SampleRateText, numeric: true));
        Column(grid, "Channel Mode", nameof(FileRow.ChannelMode), 110, Text(r => r.ChannelMode));
        Column(grid, "Channel Layout", nameof(FileRow.ChannelLayout), 110, LayoutCell);
        Column(grid, "Encoder", nameof(FileRow.EncoderText), 150, Text(r => r.EncoderText));
        Column(grid, "Written by", nameof(FileRow.WriterText), 150, Text(r => r.WriterText));
        Column(grid, "Tags", nameof(FileRow.Tags), 110, Text(r => r.Tags));
        Column(grid, "Protection", nameof(FileRow.ProtectionText), 92, ProtectionCell);
        Column(grid, "Findings", nameof(FileRow.FindingsRank), 112, FindingsCell);

        // The widths above are what the columns start at where their headers fit; see ColumnSizer.
        if (sizer is null)
        {
            return;
        }

        foreach (TableViewColumn column in grid.Columns)
        {
            if (column == grid.Columns[0])
            {
                sizer.AddFill(column, NameWidth);
            }
            else
            {
                sizer.Add(column, column.Width.Value, column.Header is "Findings" ? FindingsCellWidth : null);
            }
        }
    }

    // The property a column sorts by, which FileListView knows how to compare.
    public static readonly AttachedProperty<string?> SortKeyProperty =
        AvaloniaProperty.RegisterAttached<TableViewColumn, string?>("SortKey", typeof(FileListColumns));

    public static string? GetSortKey(TableViewColumn column) => column.GetValue(SortKeyProperty);

    private static void Column(TableView grid, string header, string sortBy, double width, Func<Control> cell) =>
        grid.Columns.Add(new TableViewColumn
        {
            Header = header,
            [SortKeyProperty] = sortBy,
            Width = new GridLength(width),
            HeaderTemplate = new FuncDataTemplate<object>((header, _) => HeaderCell(header)),
            CellTemplate = new FuncDataTemplate<FileRow>((_, _) => cell()),
        });

    // The header's text and, after it, the sort indicator, an arrow that points up for ascending and down for descending and shows on the sorted column.
    private static Control HeaderCell(object? header)
    {
        var cell = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6 };
        cell.Children.Add(new TextBlock { Text = header as string, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
        var arrow = new Avalonia.Controls.Shapes.Path
        {
            Data = Avalonia.Media.Geometry.Parse("M0,6 L4,0 L8,6 Z"),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            RenderTransformOrigin = Avalonia.RelativePoint.Center,
        };
        arrow.Classes.Add("sort");
        cell.Children.Add(arrow);
        return cell;
    }

    private static Func<Control> Text(Expression<Func<FileRow, string?>> text, bool numeric = false) => () =>
    {
        var cell = new TextBlock
        {
            Margin = new Avalonia.Thickness(12, 0),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
            TextAlignment = numeric ? Avalonia.Media.TextAlignment.Right : Avalonia.Media.TextAlignment.Left,
        };
        cell.Bind(TextBlock.TextProperty, CompiledBinding.Create(text));
        return cell;
    };

    // The width of the findings cell holding all three counts, each of up to three digits.
    private static double FindingsCellWidth(ColumnSizer.FontSpec font) =>
        2 * FindingsMargin + 3 * (SeverityDot + CountGap + font.TextWidth("999")) + 2 * FindingsSpacing;

    // "Protected", with the scheme and DRM systems as the tooltip.
    private static Control ProtectionCell()
    {
        var text = new TextBlock { Margin = new Avalonia.Thickness(12, 0), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        text.Bind(TextBlock.TextProperty, CompiledBinding.Create<FileRow, string?>(r => r.ProtectionText));
        text.Bind(ToolTip.TipProperty, CompiledBinding.Create<FileRow, string?>(r => r.ProtectionTip));
        return text;
    }

    // The codec, with the pairing with its correction file as the tooltip.
    private static Control CodecCell()
    {
        var text = new TextBlock { Margin = new Avalonia.Thickness(12, 0), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
        text.Bind(TextBlock.TextProperty, CompiledBinding.Create<FileRow, string?>(r => r.Codec));
        text.Bind(ToolTip.TipProperty, CompiledBinding.Create<FileRow, string?>(r => r.CodecTip));
        return text;
    }

    // The layout's name, with its speakers as the tooltip.
    private static Control LayoutCell()
    {
        var text = new TextBlock { Margin = new Avalonia.Thickness(12, 0), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
        text.Bind(TextBlock.TextProperty, CompiledBinding.Create<FileRow, string?>(r => r.ChannelLayout));
        text.Bind(ToolTip.TipProperty, CompiledBinding.Create<FileRow, string?>(r => r.ChannelLayoutTip));
        return text;
    }

    // The counts of errors, warnings and infos, each after a dot of its severity's color; zero
    // counts are left out.
    private static Control FindingsCell()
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
