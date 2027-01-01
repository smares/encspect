using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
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
                // The grid sets this on each cell and header, over any style; its default, left, would leave the cells as wide as their text.
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                [IdProperty] = column.Id,
                Width = new GridLength(setting.Width ?? DefaultWidth(column.Id)),
                HeaderTemplate = new FuncDataTemplate<object>((header, _) => HeaderCell(header, IsFigure(column))),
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
                sizer.AddFill(column, NameWidth, setting.Width);
            }
            else
            {
                sizer.Add(column, column.Width.Value);
            }
        }
    }

    // What a column's header says when the pointer is over it, and the Columns window below its lists.
    public static string Description(SummaryColumn column) => column.Id switch
    {
        "channel-layout" => column.Description + " The cell's tooltip lists the speakers in the stream's channel order.",
        "protection" => column.Description + " The cell's tooltip names the scheme and the DRM systems.",
        "codec" => column.Description + " The cell's tooltip states how a file with a correction file stands with it.",
        _ when column.TagField is { } kind && kind != TagFieldKind.Genre => column.Description + " \"≠\" marks a value on which the file's tags disagree; the cell's tooltip lists each tag's value.",
        _ when column.TagField is not null => column.Description + " The cell's tooltip lists each tag's value.",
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
        "findings" => 100,
        "decoded-on" => 190,
        "stated-gain-reference" => 150,
        "title" or "artist" or "album" or "album-artist" or "composer" or "tag-differences" => 150,
        "genre" => 100,
        "track" or "disc" or "year" => 72,
        "tags" => 110,
        _ => 120,
    };

    // Figures are aligned right, with their headers; a unit or a count of units makes a column a figure.
    public static bool IsFigure(SummaryColumn column) =>
        column.Unit is not null || column.Id is "streams" or "samples" or "lost-samples" or "clipping-runs" or "silence-stretches" or "low-bits-changes";

    // The header's text and, after it (before it over figures, so the text ends where they do), the sort indicator, an arrow that points up for ascending and down for descending and shows on the sorted
    // columns. The second column's has a "2" under it, within the arrow's width, so that no header needs more room for it.
    private static Control HeaderCell(object? header, bool isFigure)
    {
        // The text is the first child either way: ColumnSizer measures the header by it.
        var text = new TextBlock { Text = header as string, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        var arrow = new Avalonia.Controls.Shapes.Path
        {
            Data = Avalonia.Media.Geometry.Parse("M0,6 L4,0 L8,6 Z"),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            RenderTransformOrigin = Avalonia.RelativePoint.Center,
        };
        arrow.Classes.Add("sort");
        var rank = new TextBlock { Text = "2", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center };
        rank.Classes.Add("rank");
        var mark = new StackPanel { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        mark.Children.Add(arrow);
        mark.Children.Add(rank);
        if (!isFigure)
        {
            mark.Margin = new Avalonia.Thickness(6, 0, 0, 0);
            return new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Children = { text, mark } };
        }

        mark.Margin = new Avalonia.Thickness(0, 0, 6, 0);
        DockPanel.SetDock(text, Dock.Right);
        DockPanel.SetDock(mark, Dock.Right);
        return new DockPanel { LastChildFill = false, Children = { text, mark } };
    }

    private static Control Cell(SummaryColumn column)
    {
        if (column.Id == "findings")
        {
            return FindingsCell();
        }

        if (column.TagField is { } kind)
        {
            return TagCell(column, kind);
        }

        var cell = new TextBlock
        {
            Margin = new Avalonia.Thickness(12, 0),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
            TextAlignment = IsFigure(column) ? Avalonia.Media.TextAlignment.Right : Avalonia.Media.TextAlignment.Left,
        };
        cell.Bind(TextBlock.TextProperty, Bound(row => ColumnText.Of(column, row)));
        if (Tip(column.Id) is { } tip)
        {
            cell.Bind(ToolTip.TipProperty, Bound(tip));
        }

        if (column.NeedsDecoding)
        {
            cell.Bind(ToolTip.TipProperty, Bound(row => ColumnText.DecodedTip(column, row)));

            // The tooltip belongs to what the cell says, which a screen reader reads too: the "*" alone means nothing there.
            cell.Bind(AutomationProperties.NameProperty, Bound(row => ColumnText.Of(column, row) is { } text
                ? ColumnText.DecodedTip(column, row) is { } more ? $"{column.Name}: {text.TrimEnd('*', ' ')}. {more}" : $"{column.Name}: {text}"
                : null));
        }

        // Below the opened folder a name starts with its folders, which are what a narrow column leaves out.
        if (column.Id == ColumnLayout.NameId)
        {
            cell.Bind(TextBlock.TextTrimmingProperty, Bound(row => row.Folder is null
                ? Avalonia.Media.TextTrimming.CharacterEllipsis
                : Avalonia.Media.TextTrimming.LeadingCharacterEllipsis));
        }

        return cell;
    }

    // The value of a field of the tags, then "≠" where they disagree, which stays when the value is cut to the column.
    private static Control TagCell(SummaryColumn column, TagFieldKind kind)
    {
        MergedTag? Of(FileRow row) => row.Summary?.Summary.MergedTags.FirstOrDefault(t => t.Kind == kind);

        var cell = new DockPanel { Margin = new Avalonia.Thickness(12, 0), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Background = Avalonia.Media.Brushes.Transparent };
        cell.Bind(ToolTip.TipProperty, Bound(row => Of(row) is { } tag ? string.Join('\n', tag.Values.Select(v => v.Carrier + ": " + v.Text)) : null));

        var mark = new TextBlock { Text = "≠", Margin = new Avalonia.Thickness(4, 0, 0, 0) };
        DockPanel.SetDock(mark, Dock.Right);
        AutomationProperties.SetAccessibilityView(mark, AccessibilityView.Raw);
        mark.Bind(Visual.IsVisibleProperty, Bound(row => Of(row) is { Differs: true }));
        cell.Children.Add(mark);

        var value = new TextBlock { TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
        value.Bind(TextBlock.TextProperty, Bound(row => ColumnText.Of(column, row)));
        value.Bind(AutomationProperties.NameProperty, Bound(row => Of(row) is { } tag ? $"{column.Name}: {tag.Text}{(tag.Differs ? "; the tags disagree" : string.Empty)}" : null));
        cell.Children.Add(value);
        return cell;
    }

    // The cell's tooltip, where it says more than the cell.
    private static Func<FileRow, string?>? Tip(string id) => id switch
    {
        "name" => row => row.Name,
        "codec" => row => row.CodecTip,
        "channel-layout" => row => row.ChannelLayoutTip,
        "protection" => row => row.ProtectionTip,
        "size" => row => row.Summary?.Summary.Length is { } length ? Counts.Bytes(length) : null,
        _ => null,
    };

    // A binding to something of the row, which is read again whenever the row changes (FileRow.Content).
    private static CompiledBinding Bound<T>(Func<FileRow, T> of) =>
        CompiledBinding.Create<FileRow, RowContent>(r => r.Content, converter: new FuncValueConverter<RowContent?, T?>(content => content is null ? default : of(content.Row)));

    // The counts of errors, warnings and infos, each after a dot of its severity's color; zero
    // counts are left out.
    private static Control FindingsCell()
    {
        var cell = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = FindingsSpacing, Margin = new Avalonia.Thickness(FindingsMargin, 0), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Background = Avalonia.Media.Brushes.Transparent };

        // The column is narrower than three long counts, so the tooltip has them all in words.
        cell.Bind(ToolTip.TipProperty, Bound(row => row.Summary is { } summary ? SummaryColumns.Find("findings")!.ValueOf(summary.Summary).Text : null));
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
