using System.ComponentModel;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Interactivity;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Encspect.Core;
using Encspect.Gui.ViewModels;
using Encspect.Gui.Views;
using Encspect.Host;

namespace Encspect.Gui.Tests;

// Sorting by two columns: the order, the headers' marks, Shift+click, View, Sort by and Then by, and a removed column.
public class TwoColumnSortTests
{
    // Four files of two codecs, with durations that order differently than the paths, and one of each without the figure.
    private static readonly (string Path, string? Codec, double? Duration)[] Files =
        [("/a", "Opus", 10), ("/b", "FLAC", 30), ("/c", null, 5), ("/d", "Opus", null), ("/e", "FLAC", 20), ("/f", "Opus", 40)];

    [AvaloniaFact]
    public void The_second_column_orders_equal_values_and_empty_cells_come_last_for_both()
    {
        var model = new MainViewModel(Analyzer.CreateDefault(), roots: []);
        foreach ((string path, string? codec, double? duration) in Files)
        {
            model.Rows.Add(Row(path, codec, duration));
        }

        FileListView list = model.RowsView;
        list.SortBy("codec", ListSortDirection.Ascending);
        list.ThenBy("duration", ListSortDirection.Ascending);
        Assert.Equal(["/e", "/b", "/a", "/f", "/d", "/c"], list.Select(r => r.Path));
        list.ThenBy("duration", ListSortDirection.Descending);
        Assert.Equal(["/b", "/e", "/f", "/a", "/d", "/c"], list.Select(r => r.Path));
        list.SortBy("codec", ListSortDirection.Descending);
        Assert.Equal(["/f", "/a", "/d", "/b", "/e", "/c"], list.Select(r => r.Path));

        // A row that arrives later goes to its place, and rows that are not in the list take the same order.
        model.Rows.Add(Row("/g", "FLAC", 25));
        Assert.Equal(["/f", "/a", "/d", "/b", "/g", "/e", "/c"], list.Select(r => r.Path));
        Assert.Equal(list.Select(r => r.Path), list.Order(model.Rows).Select(r => r.Path));

        list.ClearSecondSort();
        Assert.Equal(["/a", "/d", "/f", "/b", "/e", "/g", "/c"], list.Select(r => r.Path));
        Assert.Throws<InvalidOperationException>(() => list.ThenBy("codec", ListSortDirection.Ascending));
    }

    [AvaloniaFact]
    public void A_shift_click_adds_and_turns_the_second_column_and_the_headers_say_which_is_which()
    {
        MainWindow main = Show(out MainViewModel model);

        Click(main, "Codec");
        Click(main, "Duration", RawInputModifiers.Shift);
        Assert.Equal(("codec", ListSortDirection.Ascending), model.RowsView.Sort);
        Assert.Equal(("duration", ListSortDirection.Ascending), model.RowsView.SecondSort);
        Assert.Equal(["/e", "/b", "/a", "/f", "/d", "/c"], model.RowsView.Select(r => r.Path));
        AssertMarks(main, "Codec", "ascending", isSecond: false, "Codec, sorted ascending, first sort column");
        AssertMarks(main, "Duration", "ascending", isSecond: true, "Duration, sorted ascending, second sort column");

        Click(main, "Duration", RawInputModifiers.Shift);
        Assert.Equal(("duration", ListSortDirection.Descending), model.RowsView.SecondSort);
        Click(main, "Codec", RawInputModifiers.Shift);
        Assert.Equal(("codec", ListSortDirection.Descending), model.RowsView.Sort);
        Assert.Equal(("duration", ListSortDirection.Descending), model.RowsView.SecondSort);

        Click(main, "Bitrate", RawInputModifiers.Shift);
        Assert.Equal(("bitrate", ListSortDirection.Ascending), model.RowsView.SecondSort);
        AssertMarks(main, "Duration", null, isSecond: false, "Duration");

        // A plain click on the second column sorts by it alone; a Ctrl+click clears both.
        Click(main, "Bitrate");
        Assert.Equal(("bitrate", ListSortDirection.Ascending), model.RowsView.Sort);
        Assert.Null(model.RowsView.SecondSort);
        AssertMarks(main, "Bitrate", "ascending", isSecond: false, "Bitrate, sorted ascending");
        Click(main, "Codec", RawInputModifiers.Shift);
        Assert.NotNull(model.RowsView.SecondSort);
        // So does a plain click on the first column, which turns it.
        Click(main, "Bitrate");
        Assert.Equal(("bitrate", ListSortDirection.Descending), model.RowsView.Sort);
        Assert.Null(model.RowsView.SecondSort);
        Click(main, "Codec", RawInputModifiers.Shift);
        Click(main, "Bitrate", RawInputModifiers.Control);
        Assert.Null(model.RowsView.Sort);
        Assert.Null(model.RowsView.SecondSort);
        AssertMarks(main, "Codec", null, isSecond: false, "Codec");

        // Without a sort, a Shift+click sorts by the column clicked.
        Click(main, "Codec", RawInputModifiers.Shift);
        Assert.Equal(("codec", ListSortDirection.Ascending), model.RowsView.Sort);
        Assert.Null(model.RowsView.SecondSort);
        main.Close();
    }

    // The second column alone can need the list sorted again: the first one's value, the folder, is there from the start.
    [AvaloniaFact]
    public void Figures_that_arrive_sort_the_list_again_by_the_second_column()
    {
        var model = new MainViewModel(Analyzer.CreateDefault(), roots: []);
        FileRow first = new("/a", "in/a");
        FileRow second = new("/b", "in/b");
        model.Rows.Add(first);
        model.Rows.Add(second);
        model.RowsView.SortBy("folder", ListSortDirection.Ascending);
        model.RowsView.ThenBy("duration", ListSortDirection.Ascending);

        first.Apply(Row("/a", "Opus", 20).Summary!);
        second.Apply(Row("/b", "Opus", 10).Summary!);
        model.SortAgain();

        Assert.Equal(["/b", "/a"], model.RowsView.Select(r => r.Path));
    }

    // The menu the window draws itself, as on Windows and Linux: choosing there keeps both the column's mark and the direction's.
    [AvaloniaFact]
    public void The_drawn_menu_marks_both_the_column_and_the_direction()
    {
        MainWindow main = Show(out MainViewModel model);

        MenuItem view = Open(main.GetVisualDescendants().OfType<MenuItem>().Single(i => (string?)i.Header == "View"));
        MenuItem sortBy = Open(Child(view, "Sort by"));
        Child(sortBy, "Format").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        UiPump.Until(() => true);
        Child(sortBy, "Descending").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        UiPump.Until(() => true);

        Assert.Equal(("format", ListSortDirection.Descending), model.RowsView.Sort);
        Assert.True(Child(sortBy, "Format").IsChecked);
        Assert.True(Child(sortBy, "Descending").IsChecked);
        main.Close();

        static MenuItem Open(MenuItem item)
        {
            item.IsSubMenuOpen = true;
            UiPump.Until(() => item.GetRealizedContainers().Any());
            return item;
        }

        static MenuItem Child(MenuItem menu, string header) => menu.GetRealizedContainers().OfType<MenuItem>().Single(i => (string?)i.Header == header);
    }

    // Where the text stands, not what the column asks for: the grid sets its own alignment on every cell.
    [AvaloniaFact]
    public void Figures_and_their_headers_end_on_the_right_and_text_starts_on_the_left()
    {
        MainWindow main = Show(out MainViewModel model);
        model.RowsView.SortBy("duration", ListSortDirection.Ascending);
        UiPump.Until(() => true);

        (double left, double right) = Gaps(main, "0:10.0");
        Assert.InRange(right, 11, 13);
        Assert.True(left > 20);
        Assert.InRange(Gaps(main, "Duration").Right, 8, 14);
        Assert.InRange(Gaps(main, "Opus").Left, 11, 13);
        Assert.InRange(Gaps(main, "Codec").Left, 8, 14);
        main.Close();
    }

    // The room between a cell's or header's sides and the glyphs of the text in it.
    private static (double Left, double Right) Gaps(MainWindow main, string text)
    {
        TextBlock block = main.Files.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(b => b.Text == text)
            ?? throw new InvalidOperationException(text + " not in: " + string.Join("|", main.Files.GetVisualDescendants().OfType<TextBlock>().Select(b => b.Text)));
        Control owner = block.GetVisualAncestors().OfType<Control>().First(a => a is TableViewCell or TableViewColumnHeader);
        double start = block.TranslatePoint(default, owner)!.Value.X + block.TextLayout.TextLines[0].Start;
        return (start, owner.Bounds.Width - start - block.TextLayout.TextLines[0].Width);
    }

    [AvaloniaFact]
    public void The_headers_are_header_items_to_a_screen_reader()
    {
        MainWindow main = Show(out _);

        AutomationPeer peer = ControlAutomationPeer.CreatePeerForElement(Header(main, "Codec"));

        Assert.True(peer.IsControlElement());
        Assert.Equal(AutomationControlType.HeaderItem, peer.GetAutomationControlType());
        main.Close();
    }

    [AvaloniaTheory]
    [InlineData("duration", "codec")]
    [InlineData("codec", "duration")]
    public void A_removed_column_leaves_the_sort_and_the_other_one_stays(string removed, string kept)
    {
        MainWindow main = Show(out MainViewModel model);
        model.RowsView.SortBy("codec", ListSortDirection.Ascending);
        model.RowsView.ThenBy("duration", ListSortDirection.Descending);

        main.SetColumns([.. ColumnLayout.Resolve(null).Where(c => c.Id != removed)]);

        Assert.Equal(kept, model.RowsView.Sort?.Key);
        Assert.Null(model.RowsView.SecondSort);
        Assert.DoesNotContain(Items(main, "Sort by"), i => Equals(i.CommandParameter, removed));
        Assert.True(Item(main, "Sort by", kept).IsChecked);
        main.Close();
    }

    [AvaloniaFact]
    public void View_sort_by_and_then_by_sort_without_the_mouse()
    {
        MainWindow main = Show(out MainViewModel model);
        NativeMenuItem thenBy = Submenu(main, "Then by");
        Assert.False(thenBy.IsEnabled);

        Choose(main, "Sort by", "codec");
        Assert.True(thenBy.IsEnabled);
        Assert.False(Item(main, "Then by", "codec").IsEnabled);
        Choose(main, "Then by", "duration");
        Choose(main, "Then by", ListSortDirection.Descending);
        Assert.Equal(("codec", ListSortDirection.Ascending), model.RowsView.Sort);
        Assert.Equal(("duration", ListSortDirection.Descending), model.RowsView.SecondSort);
        Assert.True(Item(main, "Then by", "duration").IsChecked);
        Assert.True(Item(main, "Then by", ListSortDirection.Descending).IsChecked);
        Assert.True(Item(main, "Sort by", ListSortDirection.Ascending).IsChecked);

        // The first column's direction turns without losing the second; choosing its column again changes nothing.
        Choose(main, "Sort by", ListSortDirection.Descending);
        Choose(main, "Sort by", "codec");
        Assert.Equal(("codec", ListSortDirection.Descending), model.RowsView.Sort);
        Assert.Equal("duration", model.RowsView.SecondSort?.Key);

        Choose(main, "Then by", "None");
        Assert.Null(model.RowsView.SecondSort);
        Choose(main, "Sort by", "Clear Sort");
        Assert.Null(model.RowsView.Sort);
        Assert.DoesNotContain(Items(main, "Sort by"), i => i.IsChecked);
        main.Close();
    }

    [AvaloniaTheory]
    [InlineData("light")]
    [InlineData("dark")]
    public void RendersTheTwoSortedColumns(string variant)
    {
        Application.Current!.RequestedThemeVariant = variant == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        MainWindow main = Show(out MainViewModel model);
        model.RowsView.SortBy("codec", ListSortDirection.Ascending);
        model.RowsView.ThenBy("duration", ListSortDirection.Descending);
        ScreenshotTests.Save(main, $"two-column-sort-{variant}.png");
        main.Close();
    }

    private static FileRow Row(string path, string? codec, double? duration)
    {
        var row = new FileRow(path, path[1..] + ".mp3");
        row.Apply(new FileSummary(new ReportSummary(path, "MPEG Audio", 1, codec, duration, 1, 128, 44100, null, null, null, null, null, null, [], 0, 0, 0), false, null));
        return row;
    }

    private static MainWindow Show(out MainViewModel model)
    {
        model = new MainViewModel(Analyzer.CreateDefault(), roots: []);
        var main = new MainWindow(Analyzer.CreateDefault(), new Settings(), model) { Width = 1400, Height = 400 };
        main.Show();
        foreach ((string path, string? codec, double? duration) in Files)
        {
            model.Rows.Add(Row(path, codec, duration));
        }

        UiPump.Until(() => true);
        return main;
    }

    private static TableViewColumnHeader Header(MainWindow main, string header) =>
        main.Files.GetVisualDescendants().OfType<TableViewColumnHeader>().First(x => x.Column?.Header as string == header);

    private static void Click(MainWindow main, string header, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        TableViewColumnHeader h = Header(main, header);
        Point at = h.TranslatePoint(new Point(10, h.Bounds.Height / 2), main)!.Value;
        main.MouseDown(at, MouseButton.Left, modifiers);
        main.MouseUp(at, MouseButton.Left, modifiers);
        UiPump.Until(() => true);
    }

    private static void AssertMarks(MainWindow main, string header, string? direction, bool isSecond, string name)
    {
        TableViewColumnHeader h = Header(main, header);
        Assert.Equal(direction == "ascending", h.Classes.Contains("ascending"));
        Assert.Equal(direction == "descending", h.Classes.Contains("descending"));
        Assert.Equal(isSecond, h.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("rank")).IsVisible);
        Assert.Equal(name, AutomationProperties.GetName(h));
    }

    private static NativeMenuItem Submenu(MainWindow main, string header) =>
        NativeMenu.GetMenu(main)!.Items.OfType<NativeMenuItem>().Single(i => i.Header == "View")
            .Menu!.Items.OfType<NativeMenuItem>().Single(i => i.Header == header);

    private static IEnumerable<NativeMenuItem> Items(MainWindow main, string submenu) => Submenu(main, submenu).Menu!.Items.OfType<NativeMenuItem>();

    // The item with the column's ID or the direction, or else with the header.
    private static NativeMenuItem Item(MainWindow main, string submenu, object choice) =>
        Items(main, submenu).Single(i => choice is string text && i.Header == text || Equals(i.CommandParameter, choice));

    private static void Choose(MainWindow main, string submenu, object choice)
    {
        NativeMenuItem item = Item(main, submenu, choice);
        typeof(NativeMenuItem).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .First(m => m.Name.EndsWith("RaiseClicked", StringComparison.Ordinal))
            .Invoke(item, null);
        UiPump.Until(() => true);
    }
}
