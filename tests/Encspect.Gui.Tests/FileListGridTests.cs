using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using Encspect.Core;
using Encspect.Gui.ViewModels;
using Encspect.Gui.Views;
using Encspect.Host;

namespace Encspect.Gui.Tests;

// The file list's own behavior on the TableView: header-click sorting, the page keys, the selection through a sort, a filter and a refresh,
// and the context menu.
public class FileListGridTests
{
    private static MainWindow Show(int count, out List<FileRow> rows)
    {
        var model = new MainViewModel(Analyzer.CreateDefault(), roots: []);
        var main = new MainWindow(Analyzer.CreateDefault(), new Settings(), model) { Width = 3000, Height = 600 };
        main.Show();
        rows = [];
        for (int i = 0; i < count; i++)
        {
            var row = new FileRow($"/{i:D3}", $"{i:D3}.mp3");
            model.Rows.Add(row);
            rows.Add(row);
        }

        UiPump.Until(() => true);
        return main;
    }

    // Gives each row the duration of 600 minus ten times its number of seconds, so that text and number order differ: 9:50 comes after 10:00 as text.
    private static void Measure(IEnumerable<FileRow> rows, Func<int, double?> duration)
    {
        int i = 0;
        foreach (FileRow row in rows)
        {
            row.Apply(new FileSummary(new ReportSummary(row.Path, "MPEG Audio", 1, "MPEG-1 Layer III", duration(i++), 1, 128, 44100, null, null, null, null, null, null, [], 0, 0, 0), false, null));
        }
    }

    private static void Click(MainWindow main, Point at, MouseButton button = MouseButton.Left)
    {
        main.MouseDown(at, button);
        main.MouseUp(at, button);
        UiPump.Until(() => true);
    }

    private static Point HeaderPoint(MainWindow main, string header)
    {
        TableViewColumnHeader h = main.Files.GetVisualDescendants().OfType<TableViewColumnHeader>().First(x => x.Column?.Header as string == header);
        return h.TranslatePoint(new Point(10, h.Bounds.Height / 2), main)!.Value;
    }

    private static Point RowPoint(MainWindow main, FileRow row) =>
        main.Files.GetVisualDescendants().OfType<TableViewRow>().First(r => ReferenceEquals(r.DataContext, row)).TranslatePoint(new Point(20, 5), main)!.Value;

    [AvaloniaFact]
    public void A_header_click_sorts_ascending_then_descending_by_the_figure_and_shows_the_direction()
    {
        MainWindow main = Show(30, out List<FileRow> rows);
        Measure(rows, i => (i * 37) % 30 * 20 + 30);
        Point duration = HeaderPoint(main, "Duration");

        Click(main, duration);
        double?[] ascending = main.Model.RowsView.Select(r => r.Duration).ToArray();
        Assert.Equal(ascending.OrderBy(d => d), ascending);
        Assert.Equal((nameof(FileRow.Duration), ListSortDirection.Ascending), main.Model.RowsView.Sort);
        TableViewColumnHeader header = main.Files.GetVisualDescendants().OfType<TableViewColumnHeader>().First(x => x.Column?.Header as string == "Duration");
        Assert.Contains("ascending", header.Classes);

        Click(main, duration);
        double?[] descending = main.Model.RowsView.Select(r => r.Duration).ToArray();
        Assert.Equal(descending.OrderByDescending(d => d), descending);
        Assert.Contains("descending", header.Classes);
        Assert.DoesNotContain("ascending", header.Classes);

        Click(main, HeaderPoint(main, "Bitrate"));
        Assert.DoesNotContain("descending", header.Classes);
        Assert.Equal(nameof(FileRow.Bitrate), main.Model.RowsView.SortKey);
        main.Close();
    }

    [AvaloniaFact]
    public void Equal_figures_stay_in_the_order_of_the_paths_whatever_the_direction()
    {
        MainWindow main = Show(10, out List<FileRow> rows);
        Measure(rows, i => i % 2 == 0 ? 60 : 120);

        main.Model.RowsView.SortBy(nameof(FileRow.Duration), ListSortDirection.Ascending);
        Assert.Equal(rows.Where((_, i) => i % 2 == 0).Concat(rows.Where((_, i) => i % 2 == 1)), main.Model.RowsView);
        main.Model.RowsView.SortBy(nameof(FileRow.Duration), ListSortDirection.Descending);
        Assert.Equal(rows.Where((_, i) => i % 2 == 1).Concat(rows.Where((_, i) => i % 2 == 0)), main.Model.RowsView);
        main.Close();
    }

    [AvaloniaFact]
    public void Page_down_and_page_up_move_the_selection_by_a_page()
    {
        MainWindow main = Show(200, out List<FileRow> rows);
        Click(main, RowPoint(main, rows[0]));
        Assert.Same(rows[0], main.Model.SelectedRow);

        main.KeyPress(Key.PageDown, RawInputModifiers.None, PhysicalKey.PageDown, null);
        UiPump.Until(() => true);
        int first = main.Model.RowsView.IndexOf(main.Model.SelectedRow!);
        Assert.InRange(first, 5, 40);
        Assert.Same(main.Model.SelectedRow, main.Files.SelectedItem);

        main.KeyPress(Key.PageDown, RawInputModifiers.None, PhysicalKey.PageDown, null);
        UiPump.Until(() => true);
        Assert.Equal(2 * first, main.Model.RowsView.IndexOf(main.Model.SelectedRow!));

        main.KeyPress(Key.PageUp, RawInputModifiers.None, PhysicalKey.PageUp, null);
        UiPump.Until(() => true);
        Assert.Equal(first, main.Model.RowsView.IndexOf(main.Model.SelectedRow!));

        for (int i = 0; i < 100; i++)
        {
            main.KeyPress(Key.PageUp, RawInputModifiers.None, PhysicalKey.PageUp, null);
        }

        UiPump.Until(() => true);
        Assert.Same(rows[0], main.Model.SelectedRow);
        for (int i = 0; i < 100; i++)
        {
            main.KeyPress(Key.PageDown, RawInputModifiers.None, PhysicalKey.PageDown, null);
        }

        UiPump.Until(() => true);
        Assert.Same(rows[^1], main.Model.SelectedRow);
        main.Close();
    }

    [AvaloniaFact]
    public void The_selection_stays_on_its_row_through_a_sort_a_filter_and_a_refresh()
    {
        MainWindow main = Show(40, out List<FileRow> rows);
        Measure(rows, i => i == 3 ? null : 300 - i);
        rows[3].Apply(new FileSummary(new ReportSummary(rows[3].Path, "Unknown", 0, null, null, null, null, null, null, null, null, null, null, null, [], 0, 0, 0), false, null));
        FileRow chosen = rows[20];
        main.Files.ScrollIntoView(chosen);
        UiPump.Until(() => true);
        Click(main, RowPoint(main, chosen));
        Assert.Same(chosen, main.Model.SelectedRow);

        Click(main, HeaderPoint(main, "Duration"));
        Assert.Same(chosen, main.Model.SelectedRow);
        Assert.Same(chosen, main.Files.SelectedItem);
        Assert.Equal(main.Model.RowsView.IndexOf(chosen), main.Files.SelectedIndex);

        main.Model.ShowOnlyAudio = true;
        UiPump.Until(() => true);
        Assert.Same(chosen, main.Model.SelectedRow);
        Assert.Same(chosen, main.Files.SelectedItem);

        chosen.Apply(new FileSummary(new ReportSummary(chosen.Path, "MPEG Audio", 1, "MPEG-1 Layer III", 5, 1, 128, 44100, null, null, null, null, null, null, [], 0, 0, 0), false, null));
        main.Model.SortAgain();
        UiPump.Until(() => true);
        Assert.Same(chosen, main.Model.SelectedRow);
        Assert.Same(chosen, main.Files.SelectedItem);
        Assert.Equal(main.Model.RowsView.IndexOf(chosen), main.Files.SelectedIndex);
        main.Close();
    }

    [AvaloniaFact]
    public void The_context_menu_opens_on_a_row_and_selects_it()
    {
        MainWindow main = Show(10, out List<FileRow> rows);
        Click(main, RowPoint(main, rows[2]), MouseButton.Right);

        Assert.True(main.Files.ContextMenu!.IsOpen);
        Assert.Same(rows[2], main.Model.SelectedRow);
        Assert.Equal(["Open", "Open in New Window", "Copy Path"], main.Files.ContextMenu.Items.OfType<MenuItem>().Select(i => (string)i.Header!));
        main.Close();
    }

    public static TheoryData<string> Headers => new(
        "Name", "Format", "Codec", "Duration", "Bitrate", "Sample Rate", "Channel Mode", "Channel Layout", "Encoder", "Written by", "Tags", "Protection", "Findings");

    [AvaloniaTheory]
    [MemberData(nameof(Headers))]
    public void A_click_on_each_header_sorts_by_its_column_and_a_ctrl_click_clears_the_sort(string header)
    {
        MainWindow main = Show(12, out _);
        Point at = HeaderPoint(main, header);

        Click(main, at);
        Assert.NotNull(main.Model.RowsView.Sort);
        Assert.Equal(ListSortDirection.Ascending, main.Model.RowsView.Sort!.Value.Direction);
        Click(main, at);
        Assert.Equal(ListSortDirection.Descending, main.Model.RowsView.Sort!.Value.Direction);

        main.MouseDown(at, MouseButton.Left, RawInputModifiers.Control);
        main.MouseUp(at, MouseButton.Left, RawInputModifiers.Control);
        UiPump.Until(() => true);
        Assert.Null(main.Model.RowsView.Sort);
        main.Close();
    }

    [AvaloniaFact]
    public void Equal_figures_break_the_tie_by_path_even_when_the_files_were_added_in_another_order()
    {
        var model = new MainViewModel(Analyzer.CreateDefault(), roots: []);
        var main = new MainWindow(Analyzer.CreateDefault(), new Settings(), model) { Width = 3000, Height = 600 };
        main.Show();
        string[] paths = ["/c", "/a", "/d", "/b", "/B", "/A"];
        List<FileRow> rows = [.. paths.Select(p => new FileRow(p, p[1..] + ".mp3"))];
        foreach (FileRow row in rows)
        {
            model.Rows.Add(row);
        }

        Measure(rows, _ => 60);
        model.RowsView.SortBy(nameof(FileRow.Duration), ListSortDirection.Ascending);
        string[] expected = [.. paths.Order(StringComparer.Ordinal)];
        Assert.Equal(expected, model.RowsView.Select(r => r.Path));
        model.RowsView.SortBy(nameof(FileRow.Duration), ListSortDirection.Descending);
        Assert.Equal(expected, model.RowsView.Select(r => r.Path));
        main.Close();
    }

    [AvaloniaFact]
    public void Up_down_home_and_end_move_the_selection_by_a_row_or_to_an_end()
    {
        MainWindow main = Show(30, out List<FileRow> rows);
        Click(main, RowPoint(main, rows[5]));

        void Press(Key key)
        {
            main.KeyPress(key, RawInputModifiers.None, key switch { Key.Down => PhysicalKey.ArrowDown, Key.Up => PhysicalKey.ArrowUp, Key.End => PhysicalKey.End, _ => PhysicalKey.Home }, null);
            UiPump.Until(() => true);
        }

        Press(Key.Down);
        Assert.Same(rows[6], main.Model.SelectedRow);
        Press(Key.Up);
        Press(Key.Up);
        Assert.Same(rows[4], main.Model.SelectedRow);
        Press(Key.End);
        Assert.Same(rows[^1], main.Model.SelectedRow);
        Press(Key.Home);
        Assert.Same(rows[0], main.Model.SelectedRow);
        main.Close();
    }

    [AvaloniaFact]
    public void Copy_Path_puts_the_selected_row_s_path_on_the_clipboard()
    {
        MainWindow main = Show(5, out List<FileRow> rows);
        Click(main, RowPoint(main, rows[3]), MouseButton.Right);
        MenuItem copy = main.Files.ContextMenu!.Items.OfType<MenuItem>().First(i => (string?)i.Header == "Copy Path");
        copy.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        UiPump.Until(() => true);

        string? text = main.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult();
        Assert.Equal(rows[3].Path, text);
        main.Close();
    }

    private static void Finish(IEnumerable<FileRow> rows)
    {
        int i = 0;
        foreach (FileRow row in rows)
        {
            row.Apply(new FileSummary(new ReportSummary(row.Path, "MPEG Audio", 1, "MPEG-1 Layer III", 100 - i++, 1, 128, 44100, null, null, null, null, null, null, [], 0, 0, 0), false, null));
        }
    }

    [AvaloniaFact]
    public void The_arrow_keys_move_the_selection_after_a_refresh_reordered_the_rows()
    {
        MainWindow main = Show(60, out List<FileRow> rows);
        main.Model.RowsView.SortBy(nameof(FileRow.Duration), ListSortDirection.Ascending);
        UiPump.Until(() => true);
        Click(main, RowPoint(main, rows[5]));
        Assert.Same(rows[5], main.Model.SelectedRow);

        Finish(rows);
        main.Model.SortAgain();
        UiPump.Until(() => true);

        Assert.True(main.Files.IsKeyboardFocusWithin);
        int index = main.Model.RowsView.IndexOf(rows[5]);
        main.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        UiPump.Until(() => true);
        Assert.Same(main.Model.RowsView.GetItemAt(index + 1), main.Model.SelectedRow);
        main.Close();
    }

    [AvaloniaFact]
    public void A_refresh_does_not_take_the_focus_from_another_control()
    {
        MainWindow main = Show(60, out List<FileRow> rows);
        main.Model.RowsView.SortBy(nameof(FileRow.Duration), ListSortDirection.Ascending);
        UiPump.Until(() => true);
        Click(main, RowPoint(main, rows[5]));
        var other = new TextBox();
        ((Panel)main.Files.Parent!).Children.Add(other);
        other.Focus();
        UiPump.Until(() => true);
        Assert.False(main.Files.IsKeyboardFocusWithin);

        Finish(rows);
        main.Model.SortAgain();
        UiPump.Until(() => true);

        Assert.Same(other, main.FocusManager!.GetFocusedElement());
        main.Close();
    }

    [AvaloniaFact]
    public void The_sort_arrow_stays_on_its_header_when_the_headers_are_made_again_by_sideways_scrolling()
    {
        var model = new MainViewModel(Analyzer.CreateDefault(), roots: []);
        var main = new MainWindow(Analyzer.CreateDefault(), new Settings(), model) { Width = 900, Height = 600 };
        main.Show();
        for (int i = 0; i < 20; i++)
        {
            model.Rows.Add(new FileRow($"/{i:D3}", $"{i:D3}.mp3"));
        }

        UiPump.Until(() => true);
        model.RowsView.SortBy(nameof(FileRow.Name), ListSortDirection.Ascending);
        UiPump.Until(() => true);
        var scroll = (ScrollViewer)main.Files.Scroll!;
        for (int step = 1; step <= 10; step++)
        {
            scroll.Offset = new Vector(step * 200, 0);
            UiPump.Until(() => true);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }

        scroll.Offset = new Vector(0, 0);
        UiPump.Until(() => true);
        List<TableViewColumnHeader> headers = [.. main.Files.GetVisualDescendants().OfType<TableViewColumnHeader>()];
        Assert.DoesNotContain(headers, h => h.IsVisible && h.Classes.Contains("ascending") && (string?)h.Column?.Header != "Name");
        Assert.Contains("ascending", headers.First(h => (string?)h.Column?.Header == "Name").Classes);
        main.Close();
    }

    [AvaloniaFact]
    public void The_command_modifier_of_the_platform_clears_the_sort()
    {
        MainWindow main = Show(12, out _);
        Point at = HeaderPoint(main, "Duration");
        Click(main, at);
        Assert.NotNull(main.Model.RowsView.Sort);

        KeyModifiers command = Shortcuts.Command;
        RawInputModifiers raw = command.HasFlag(KeyModifiers.Meta) ? RawInputModifiers.Meta : RawInputModifiers.Control;
        main.MouseDown(at, MouseButton.Left, raw);
        main.MouseUp(at, MouseButton.Left, raw);
        UiPump.Until(() => true);
        Assert.Null(main.Model.RowsView.Sort);
        main.Close();
    }

    [AvaloniaFact]
    public void The_arrow_keys_move_the_selection_after_a_header_click_sorted_the_rows()
    {
        MainWindow main = Show(60, out List<FileRow> rows);
        Finish(rows);
        Click(main, RowPoint(main, rows[5]));
        Assert.Same(rows[5], main.Model.SelectedRow);

        Click(main, HeaderPoint(main, "Duration"));
        Assert.True(main.Files.IsKeyboardFocusWithin);
        int index = main.Model.RowsView.IndexOf(rows[5]);
        main.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        UiPump.Until(() => true);
        Assert.Same(main.Model.RowsView.GetItemAt(index + 1), main.Model.SelectedRow);

        main.MouseDown(HeaderPoint(main, "Duration"), MouseButton.Left, RawInputModifiers.Control);
        main.MouseUp(HeaderPoint(main, "Duration"), MouseButton.Left, RawInputModifiers.Control);
        UiPump.Until(() => true);
        Assert.Null(main.Model.RowsView.Sort);
        Assert.True(main.Files.IsKeyboardFocusWithin);
        main.Close();
    }
}
