using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Encspect.Core;
using Encspect.Gui.ViewModels;
using Encspect.Host;

namespace Encspect.Gui.Views;

// The columns of the file list.
internal static class FileListColumns
{
    private const double NameWidth = 180;
    private const double SeverityDot = 8;
    private const double CountGap = 4;
    private const double FindingsSpacing = 8;
    private const double FindingsMargin = 8;

    // The ID of a column in the host's catalog (SummaryColumns), which it also sorts by.
    public static readonly AttachedProperty<string?> IdProperty =
        AvaloniaProperty.RegisterAttached<TableViewColumn, string?>("Id", typeof(FileListColumns));

    public static string? GetId(TableViewColumn column) => column.GetValue(IdProperty);

    // Replaces the grid's columns with those of the layout, which has the IDs of the catalog only (ColumnLayout.Resolve). A new list is set as a whole, since
    // each single change rebuilds every header and cell.
    public static void Show(TableView grid, ColumnSizer? sizer, IReadOnlyList<ColumnSetting> layout)
    {
        var columns = new AvaloniaList<TableViewColumn>();
        foreach (ColumnSetting setting in layout)
        {
            SummaryColumn column = SummaryColumns.Find(setting.Id)!;
            columns.Add(new TableViewColumn
            {
                Header = column.Name,
                [IdProperty] = column.Id,
                Width = new GridLength(setting.Width ?? DefaultWidth(column.Id)),
                HeaderTemplate = new FuncDataTemplate<object>((header, _) => HeaderCell(header)),
                CellTemplate = new FuncDataTemplate<FileRow>((_, _) => Cell(column)),
            });
        }

        grid.Columns = columns;

        // The widths above are what the columns start at where their headers fit; see ColumnSizer.
        if (sizer is null)
        {
            return;
        }

        sizer.Reset();
        foreach ((TableViewColumn column, ColumnSetting setting) in columns.Zip(layout))
        {
            if (setting.Id == ColumnLayout.NameId)
            {
                sizer.AddFill(column, setting.Width ?? NameWidth, setting.Width is not null);
            }
            else
            {
                sizer.Add(column, column.Width.Value, setting.Id == "findings" ? FindingsCellWidth : null);
            }
        }
    }

    // What a column's header says when the pointer is over it, and the Columns window below its lists.
    public static string Description(SummaryColumn column) => column.Id switch
    {
        "channel-layout" => column.Description + " The cell's tooltip lists the speakers in the stream's channel order.",
        "protection" => column.Description + " The cell's tooltip names the scheme and the DRM systems.",
        "codec" => column.Description + " The cell's tooltip states how a file with a correction file stands with it.",
        _ => column.Description,
    };

    private static double DefaultWidth(string id) => id switch
    {
        "name" => NameWidth,
        "folder" => 150,
        "size" => 82,
        "modified" => 130,
        "format" => 108,
        "codec" => 138,
        "coding-class" => 100,
        "streams" => 72,
        "duration" => 82,
        "samples" => 110,
        "lost-samples" => 100,
        "bitrate" => 132,
        "compression-ratio" => 100,
        "sample-rate" => 98,
        "bit-depth" => 78,
        "channel-mode" or "channel-layout" => 110,
        "object-audio" => 110,
        "protection" => 92,
        "correction-file" or "extension-bitstream" => 150,
        "encoder" => 146,
        "written-by" => 150,
        "processor" or "lossy-part" => 130,
        "findings" => 112,
        "stated-gain-reference" => 150,
        "tags" => 110,
        _ => 120,
    };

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

    private static Control Cell(SummaryColumn column)
    {
        if (column.Id == "findings")
        {
            return FindingsCell();
        }

        // Figures are aligned right; a unit or a count of units makes a column a figure.
        bool isNumeric = column.Unit is not null || column.Id is "streams" or "samples" or "lost-samples";
        var cell = new TextBlock
        {
            Margin = new Avalonia.Thickness(12, 0),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
            TextAlignment = isNumeric ? Avalonia.Media.TextAlignment.Right : Avalonia.Media.TextAlignment.Left,
        };
        cell.Bind(TextBlock.TextProperty, Bound(row => ColumnText.Of(column, row)));
        if (Tip(column.Id) is { } tip)
        {
            cell.Bind(ToolTip.TipProperty, Bound(tip));
        }

        return cell;
    }

    // The cell's tooltip, where it says more than the cell.
    private static Func<FileRow, string?>? Tip(string id) => id switch
    {
        "codec" => row => row.CodecTip,
        "channel-layout" => row => row.ChannelLayoutTip,
        "protection" => row => row.ProtectionTip,
        "size" => row => row.Summary?.Summary.Length is { } length ? Counts.Bytes(length) : null,
        _ => null,
    };

    // A binding to something of the row, which is read again whenever the row changes (FileRow.Content).
    private static CompiledBinding Bound<T>(Func<FileRow, T> of) =>
        CompiledBinding.Create<FileRow, RowContent>(r => r.Content, converter: new FuncValueConverter<RowContent?, T?>(content => content is null ? default : of(content.Row)));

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
        cell.Children.Add(Count("error", row => row.ErrorsText));
        cell.Children.Add(Count("warning", row => row.WarningsText));
        cell.Children.Add(Count("info", row => row.InfosText));
        return cell;

        static StackPanel Count(string severity, Func<FileRow, string?> text)
        {
            var dot = new Avalonia.Controls.Shapes.Ellipse { Width = SeverityDot, Height = SeverityDot, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
            dot.Classes.Add("severity");
            dot.Classes.Add(severity);
            var label = new TextBlock { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
            label.Bind(TextBlock.TextProperty, Bound(text));
            var count = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = CountGap };
            count.Children.Add(dot);
            count.Children.Add(label);
            count.Bind(Visual.IsVisibleProperty, Bound(row => text(row) is not null));
            return count;
        }
    }
}
