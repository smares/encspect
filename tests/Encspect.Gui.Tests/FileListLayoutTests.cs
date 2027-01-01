using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Encspect.Gui.ViewModels;
using Encspect.Gui.Views;
using Encspect.Host;

namespace Encspect.Gui.Tests;

// The columns of the file list keep room for their headers, whatever the font, and the list scrolls
// sideways where the columns do not fit, and a user can drag any column. "wide" stands for a system
// font wider than the default one, built from the default family at a larger size and a heavier
// weight, so that every platform runs the same case. With ENCSPECT_SCREENSHOTS set to a folder, the list is also
// saved there as PNG files.
public sealed class FileListLayoutTests : IDisposable
{
    private const int ColumnCount = 9;

    private readonly TempFolder _folder = new();
    private MainWindow? _main;

    public void Dispose()
    {
        _main?.Close();
        _folder.Dispose();
    }

    [AvaloniaTheory]
    [InlineData("default", 3000)]
    [InlineData("wide", 3000)]
    [InlineData("default", 1000)]
    [InlineData("wide", 1000)]
    public void Every_header_shows_its_whole_text(string font, int width)
    {
        TableView grid = Open(font, width);

        // Saved after the header checks have scrolled to the last column too.
        using var shot = new Shot(() => Save($"{width}-{font}-scrolled.png"));
        int seen = ForEachHeader(grid, header =>
        {
            TextBlock text = header.GetVisualDescendants().OfType<TextBlock>().First();
            Assert.True(text.Bounds.Width >= Natural(text) - 0.5, $"The header '{header.Column?.Header}' is {text.Bounds.Width} wide for a text of {Natural(text)}.");
            header.Measure(Size.Infinity);
            Assert.True(header.Bounds.Width >= header.DesiredSize.Width - 0.5, $"The header '{header.Column?.Header}' is {header.Bounds.Width} wide, where it needs {header.DesiredSize.Width}.");
        });

        Assert.Equal(ColumnCount, seen);
    }

    // With the default font; with a wider one the tooltip has what is cut.
    [AvaloniaFact]
    public void The_findings_cell_with_three_single_digits_fits_its_column()
    {
        TableView grid = Open("default", 3000);

        var cell = grid.GetVisualDescendants().OfType<StackPanel>().First(p => p.Spacing == 8 && p.Children.Count == 3);
        foreach (StackPanel count in cell.Children.Cast<StackPanel>())
        {
            count.IsVisible = true;
            count.Children.OfType<TextBlock>().Single().Text = "9";
        }

        _main!.UpdateLayout();
        var column = (Control)cell.GetVisualAncestors().OfType<TableViewCell>().First();
        Assert.Equal(cell.Margin.Left, cell.Bounds.X);
        Assert.True(cell.Children[^1].Bounds.Right <= cell.Bounds.Width, "The third count is cut off.");
        Assert.True(cell.Bounds.Right + cell.Margin.Right <= column.Bounds.Width + 0.5, $"The counts end at {cell.Bounds.Right + cell.Margin.Right} in a column {column.Bounds.Width} wide.");
        Assert.Equal(Avalonia.Layout.HorizontalAlignment.Left, cell.HorizontalAlignment);
    }

    [AvaloniaTheory]
    [InlineData("default")]
    [InlineData("wide")]
    public void A_narrow_window_scrolls_sideways_and_squeezes_no_column(string font)
    {
        TableView grid = Open(font, 800);

        ScrollBar bar = HorizontalBar(grid);
        Assert.True(bar.IsVisible, "The list does not scroll sideways.");
        Assert.True(Cols(grid).Sum(c => c.ActualWidth) > grid.Bounds.Width);
        TableViewColumnHeader sample = grid.GetVisualDescendants().OfType<TableViewColumnHeader>().First(h => h.Content is string);
        TextBlock label = sample.GetVisualDescendants().OfType<TextBlock>().First();
        sample.Measure(Size.Infinity);
        double overhead = sample.DesiredSize.Width - Natural(label);
        foreach (TableViewColumn column in Cols(grid))
        {
            double needed = Natural(new TextBlock { Text = (string)column.Header!, FontFamily = label.FontFamily, FontSize = label.FontSize, FontWeight = label.FontWeight }) + overhead;
            Assert.True(column.ActualWidth >= needed - 0.5, $"The column '{column.Header}' is {column.ActualWidth} wide, where its header needs {needed}.");
        }

        Assert.Equal(ColumnCount, ForEachHeader(grid, header => Assert.True(header.GetVisualDescendants().OfType<TextBlock>().First().Bounds.Width > 0, $"The header '{header.Column?.Header}' shows no text.")));
    }

    [AvaloniaTheory]
    [InlineData("default", 3000)]
    [InlineData("wide", 3000)]
    [InlineData("default", 1400)]
    public void No_scrollbar_shows_where_the_columns_fit(string font, int width)
    {
        TableView grid = Open(font, width);

        double sum = Cols(grid).Sum(c => c.ActualWidth);
        ScrollBar bar = HorizontalBar(grid);
        Assert.Equal(sum > grid.Bounds.Width, bar.IsVisible);
        if (width == 3000)
        {
            Assert.False(bar.IsVisible, $"A scrollbar shows for columns {sum} wide in a list {grid.Bounds.Width} wide.");
        }
    }

    // The default set fits the window as it opens, with the system's default font.
    [AvaloniaFact]
    public void The_default_columns_fit_the_default_window()
    {
        TableView grid = Open("default", 1400);

        Assert.Equal(["Name", "Format", "Codec", "Duration", "Bitrate", "Sample Rate", "Channel Layout", "Encoder", "Findings"], Cols(grid).Select(c => (string)c.Header!));
        Assert.False(HorizontalBar(grid).IsVisible, $"The default columns are {Cols(grid).Sum(c => c.ActualWidth)} wide in a list {RowsViewer(grid).Viewport.Width} wide.");
    }

    [AvaloniaTheory]
    [InlineData("default")]
    [InlineData("wide")]
    public void A_column_can_be_dragged_narrower_down_to_its_header_and_no_further(string font)
    {
        TableView grid = Open(font, 3000);
        TableViewColumn codec = Cols(grid)[2];
        double[] before = Cols(grid).Select(c => c.ActualWidth).ToArray();
        double need = codec.MinWidth;
        Assert.True(before[2] > need + 20, "The Codec column starts at its header width.");

        Drag(grid, codec, -40);
        Assert.Equal(before[2] - 40, codec.ActualWidth, 1);

        Drag(grid, codec, -300);
        Assert.Equal(need, codec.ActualWidth, 1);
        Assert.Equal(before[3], Cols(grid)[3].ActualWidth, 1);
    }

    [AvaloniaTheory]
    [InlineData("default", 3000)]
    [InlineData("default", 1000)]
    [InlineData("wide", 1000)]
    public void A_column_can_be_dragged_wider(string font, int width)
    {
        TableView grid = Open(font, width);
        TableViewColumn codec = Cols(grid)[2];
        double before = codec.ActualWidth;
        double other = Cols(grid)[3].ActualWidth;
        double name = Cols(grid)[0].ActualWidth;

        Drag(grid, codec, 60);
        Assert.Equal(name, Cols(grid)[0].ActualWidth, 1);

        Assert.Equal(before + 60, codec.ActualWidth, 1);
        Assert.Equal(other, Cols(grid)[3].ActualWidth, 1);
    }

    [AvaloniaFact]
    public void Name_can_be_dragged_and_then_keeps_its_width()
    {
        TableView grid = Open("default", 3000);
        TableViewColumn name = Cols(grid)[0];
        double before = name.ActualWidth;
        Assert.True(before > 180, "Name does not fill the list.");

        Drag(grid, name, -100);
        Assert.Equal(before - 100, name.ActualWidth, 1);

        _main!.Width = 3200;
        UiPump.Until(() => true);
        _main.UpdateLayout();
        Assert.Equal(before - 100, name.ActualWidth, 1);
    }

    [AvaloniaFact]
    public void Name_fills_the_list_and_never_goes_below_its_preferred_width()
    {
        TableView grid = Open("default", 3000);
        TableViewColumn name = Cols(grid)[0];
        Assert.False(HorizontalBar(grid).IsVisible);

        _main!.Width = 1300;
        UiPump.Until(() => true);
        _main.UpdateLayout();
        Assert.Equal(180, name.ActualWidth, 1);

        _main.Width = 3200;
        UiPump.Until(() => true);
        _main.UpdateLayout();
        Assert.True(name.ActualWidth > 180);
        Assert.False(HorizontalBar(grid).IsVisible);
        Assert.Equal(RowsViewer(grid).Viewport.Width, Cols(grid).Sum(c => c.ActualWidth), 1);
    }

    [AvaloniaFact]
    public void Each_header_starts_where_its_column_s_cells_start_at_rest_and_scrolled_sideways()
    {
        TableView grid = Open("default", 1200);
        Assert.True(Cols(grid).Sum(c => c.ActualWidth) > RowsViewer(grid).Viewport.Width);

        foreach (double offset in new[] { 0, 400, 900 })
        {
            RowsViewer(grid).Offset = new Vector(offset, 0);
            Pump();
            Pump();
            TableViewRow row = grid.GetVisualDescendants().OfType<TableViewRow>().First();
            List<TableViewCell> cells = [.. row.GetVisualDescendants().OfType<TableViewCell>()];
            List<TableViewColumnHeader> headers = [.. grid.GetVisualDescendants().OfType<TableViewColumnHeader>().Where(h => h.Column is not null)];
            int compared = 0;
            foreach (TableViewColumnHeader header in headers)
            {
                TableViewCell? cell = cells.FirstOrDefault(c => ReferenceEquals(c.Column, header.Column));
                if (cell is null)
                {
                    continue;
                }

                // A column scrolled out of view has no header to compare.
                if (cell.TranslatePoint(new Point(cell.Bounds.Width, 0), grid)!.Value.X <= 0)
                {
                    continue;
                }

                compared++;
                double headerLeft = header.TranslatePoint(new Point(0, 0), grid)!.Value.X;
                double cellLeft = cell.TranslatePoint(new Point(0, 0), grid)!.Value.X;
                Assert.True(Math.Abs(headerLeft - cellLeft) <= 1, $"{header.Column!.Header} at offset {offset}: header at {headerLeft}, cells at {cellLeft}.");
            }

            Assert.True(compared >= 5, $"Only {compared} columns could be compared at offset {offset}.");
        }
    }

    [AvaloniaFact]
    public void Name_refills_where_columns_are_removed_and_added()
    {
        TableView grid = Open("default", 3000);
        TableViewColumn name = Cols(grid)[0];
        List<TableViewColumn> removed = [.. Cols(grid).Where(c => c.Header is "Bitrate" or "Channel Layout" or "Encoder")];
        double before = name.ActualWidth;

        foreach (TableViewColumn column in removed)
        {
            grid.Columns.Remove(column);
        }

        Pump();
        Pump();
        Assert.True(name.ActualWidth > before + 100, $"Name did not take the room of the removed columns: {before} to {name.ActualWidth}.");
        Assert.Equal(RowsViewer(grid).Viewport.Width, Cols(grid).Sum(c => c.ActualWidth), 1);

        foreach (TableViewColumn column in removed)
        {
            grid.Columns.Add(column);
        }

        Pump();
        Pump();
        Assert.Equal(before, name.ActualWidth, 1);
        Assert.Equal(RowsViewer(grid).Viewport.Width, Cols(grid).Sum(c => c.ActualWidth), 1);
    }

    [AvaloniaFact]
    public void The_header_band_is_as_high_as_a_row_and_each_header_is_over_its_cells()
    {
        TableView grid = Open("default", 1400);
        TableViewColumnHeader header = grid.GetVisualDescendants().OfType<TableViewColumnHeader>().First(h => h.Column is not null);
        TableViewRow row = grid.GetVisualDescendants().OfType<TableViewRow>().First();
        Assert.True(Math.Abs(header.Bounds.Height - row.Bounds.Height) <= 2, $"The header is {header.Bounds.Height} high and a row {row.Bounds.Height}.");
        foreach (TableViewColumnHeader h in grid.GetVisualDescendants().OfType<TableViewColumnHeader>().Where(h => h.Column is not null))
        {
            TableViewCell cell = row.GetVisualDescendants().OfType<TableViewCell>().First(c => ReferenceEquals(c.Column, h.Column));
            Assert.True(Math.Abs(h.TranslatePoint(new Point(0, 0), grid)!.Value.X - cell.TranslatePoint(new Point(0, 0), grid)!.Value.X) <= 1, $"{h.Column!.Header}: header and cells differ.");
        }
    }

    [AvaloniaFact]
    public void A_font_change_keeps_a_dragged_width_and_raises_the_minimum_to_the_header_need()
    {
        TableView grid = Open("default", 3000);
        TableViewColumn findings = Cols(grid)[8];
        double need = findings.MinWidth;
        Drag(grid, findings, 50);
        double dragged = findings.ActualWidth;
        Assert.True(dragged > need + 20);

        foreach (Type type in new[] { typeof(TableViewColumnHeader), typeof(TableViewCell) })
        {
            _main!.Styles.Add(new Style(s => s.Is(type)) { Setters = { new Setter(TemplatedControl.FontSizeProperty, 20.0) } });
        }

        Pump();
        Pump();

        Assert.True(findings.MinWidth > need, $"The minimum is still {findings.MinWidth}: the font change did not apply again.");
        Assert.True(findings.MinWidth < dragged, $"The minimum rose to the dragged width {dragged}.");
        Assert.Equal(dragged, findings.ActualWidth, 1);
    }

    // Drags the column's right edge on its header with real pointer events, by the given distance.
    private void Drag(TableView grid, TableViewColumn column, double dx)
    {
        ScrollTo(grid, column);
        TableViewColumnHeader header = grid.GetVisualDescendants().OfType<TableViewColumnHeader>().First(h => h.Column == column);
        Point start = header.TranslatePoint(new Point(header.Bounds.Width - 1, header.Bounds.Height / 2), _main!)!.Value;
        _main!.MouseMove(start);
        Pump();
        _main!.MouseDown(start, MouseButton.Left);
        Pump();
        for (int step = 1; step <= 10; step++)
        {
            _main!.MouseMove(start + new Point(dx * step / 10, 0), RawInputModifiers.LeftMouseButton);
            Pump();
        }

        _main!.MouseUp(start + new Point(dx, 0), MouseButton.Left);
        Pump();
    }

    private static List<TableViewColumn> Cols(TableView grid) => [.. grid.Columns];

    // The grid scrolls sideways in its own scroll viewer; this brings the column to the left edge, or as far as the scroll goes.
    private void ScrollTo(TableView grid, TableViewColumn column)
    {
        ScrollViewer viewer = (ScrollViewer)grid.Scroll!;
        double left = Cols(grid).TakeWhile(c => c != column).Sum(c => c.ActualWidth);
        if (left + column.ActualWidth > viewer.Viewport.Width)
        {
            viewer.Offset = new Vector(left, viewer.Offset.Y);
            Pump();
        }
    }

    private void Pump()
    {
        UiPump.Until(() => true);
        _main!.UpdateLayout();
    }

    private static ScrollViewer RowsViewer(TableView grid) => (ScrollViewer)grid.Scroll!;

    private static ScrollBar HorizontalBar(TableView grid) =>
        ((ScrollViewer)grid.Scroll!).GetVisualDescendants().OfType<ScrollBar>().Single(b => b.Orientation == Avalonia.Layout.Orientation.Horizontal);

    private TableView Open(string font, int width)
    {
        foreach (string name in new[] { "external-lame-cbr128-joint.mp3", "external-lame-vbr-v2.mp3", "damaged-bitrate.mp3", "concatenated-files.mp3" })
        {
            _folder.Copy(Fixtures.Mpeg(name), name);
        }

        _main = new MainWindow(Analyzer.CreateDefault(), new Settings()) { Width = width, Height = 600 };
        if (font == "wide")
        {
            foreach (Type type in new[] { typeof(TableViewColumnHeader), typeof(TableViewCell) })
            {
                _main.Styles.Add(new Style(s => s.Is(type))
                {
                    Setters = { new Setter(TemplatedControl.FontSizeProperty, 17.0), new Setter(TemplatedControl.FontWeightProperty, FontWeight.SemiBold) },
                });
            }
        }

        _main.Show();
        _main.Model.Open(FileSource.ForFolder(_folder.Path));
        UiPump.Until(() => !_main.Model.IsRunning && _main.Model.Rows.Count > 0);
        UiPump.Until(() => true);
        _main.UpdateLayout();
        Save($"{width}-{font}.png");
        return _main.FindControl<TableView>("Files")!;
    }

    // Runs the check on the headers as they are, then on those a scroll to each column brings into
    // view; returns how many different columns' headers were checked.
    private int ForEachHeader(TableView grid, Action<TableViewColumnHeader> check)
    {
        var seen = new HashSet<string>();
        foreach (TableViewColumn column in Cols(grid).Prepend(Cols(grid)[0]))
        {
            ScrollTo(grid, column);
            foreach (TableViewColumnHeader header in grid.GetVisualDescendants().OfType<TableViewColumnHeader>().Where(h => h.Content is string))
            {
                check(header);
                seen.Add((string)header.Column!.Header!);
            }
        }

        return seen.Count;
    }

    // The width the text wants when unconstrained.
    private static double Natural(TextBlock text)
    {
        var probe = new TextBlock { Text = text.Text, FontFamily = text.FontFamily, FontSize = text.FontSize, FontWeight = text.FontWeight };
        probe.Measure(Size.Infinity);
        return probe.DesiredSize.Width;
    }

    private void Save(string name)
    {
        if (Environment.GetEnvironmentVariable("ENCSPECT_SCREENSHOTS") is { Length: > 0 } folder)
        {
            UiPump.Until(() => true);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
            ScreenshotTests.WritePng(_main!.CaptureRenderedFrame()!, folder, "file-list-" + name);
        }
    }
}

internal sealed class Shot(Action save) : IDisposable
{
    public void Dispose() => save();
}
