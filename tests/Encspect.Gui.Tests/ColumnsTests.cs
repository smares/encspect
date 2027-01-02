using System.ComponentModel;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Encspect.Gui.ViewModels;
using Encspect.Gui.Views;
using Encspect.Host;

namespace Encspect.Gui.Tests;

// The file list's columns as the user chooses them: the settings, the Columns window, the header's menu, widths, the values of the new columns and the
// sort with empty cells. With ENCSPECT_SCREENSHOTS set to a folder, the window and the default list are saved there, light and dark.
public sealed class ColumnsTests : IDisposable
{
    private static readonly string[] Defaults = ["name", "format", "codec", "duration", "bitrate", "sample-rate", "channel-layout", "encoder", "findings"];

    private readonly TempFolder _folder = new();
    private MainWindow? _main;

    public void Dispose()
    {
        _main?.Close();
        _folder.Dispose();
    }

    [Fact]
    public void Without_a_setting_the_nine_default_columns_show_and_nothing_is_written()
    {
        Assert.Equal(Defaults, ColumnLayout.Resolve(null).Select(c => c.Id));
        Assert.All(ColumnLayout.Resolve(null), c => Assert.Null(c.Width));
        Assert.Null(ColumnLayout.Store(null, ColumnLayout.Default));
    }

    [Fact]
    public void Unknown_doubled_missing_and_replaced_ids_are_handled_and_widths_are_kept()
    {
        var stored = new ColumnSetting?[] { new("codec", 190), null, new("from-a-newer-version", 50), new("codec", 80), new("old-size"), new("findings", -4) };
        var replaced = new Dictionary<string, string> { ["old-size"] = "size" };

        List<ColumnSetting> shown = ColumnLayout.Resolve(stored, replaced);

        Assert.Equal([new("name"), new("codec", 190), new("size"), new("findings")], shown);
    }

    [Fact]
    public void A_newer_versions_columns_are_written_back_in_their_places()
    {
        var stored = new ColumnSetting[] { new("newer-first"), new("name"), new("codec"), new("newer-second", 70), new("findings") };
        List<ColumnSetting> shown = ColumnLayout.Resolve(stored);

        Assert.Equal(["newer-first", "name", "codec", "newer-second", "findings"], ColumnLayout.Store(stored, shown)!.Select(c => c.Id));

        // The column it followed is gone: after the one before it.
        shown.RemoveAll(c => c.Id == "codec");
        List<ColumnSetting> without = ColumnLayout.Store(stored, shown)!;
        Assert.Equal(["newer-first", "name", "newer-second", "findings"], without.Select(c => c.Id));
        Assert.Equal(70, without[2].Width);
    }

    [Fact]
    public void Returning_to_the_defaults_writes_nothing_again()
    {
        var stored = new ColumnSetting[] { new("name"), new("codec") };
        Assert.Null(ColumnLayout.Store(stored, ColumnLayout.Default));
        Assert.NotNull(ColumnLayout.Store(stored, [.. ColumnLayout.Default.Select(c => c.Id == "codec" ? c with { Width = 200 } : c)]));
    }

    [Fact]
    public void The_columns_and_widths_come_back_from_the_settings_file()
    {
        string path = _folder["settings.json"];
        var settings = Settings.Load(path);
        settings.Save();
        Assert.DoesNotContain("FileListColumns", File.ReadAllText(path), StringComparison.Ordinal);

        settings.FileListColumns = [new("name"), new("codec", 190), new("size")];
        settings.Save();

        string json = File.ReadAllText(path);
        Assert.Contains("\"Id\": \"codec\"", json, StringComparison.Ordinal);
        Assert.Equal(1, json.Split("\"Width\"").Length - 1);
        Assert.Equal(settings.FileListColumns, Settings.Load(path).FileListColumns);
    }

    [Theory]
    [InlineData("\"codec\"", new[] { "name", "size" })]
    [InlineData("{ \"Id\": 5 }", new[] { "name", "size" })]
    [InlineData("{ \"Id\": \"codec\", \"Width\": \"wide\" }", new[] { "name", "size" })]
    [InlineData("null", new[] { "name", "size" })]
    public void A_malformed_column_entry_drops_only_itself(string entry, string[] ids)
    {
        string path = _folder["settings.json"];
        File.WriteAllText(path, $$"""{ "TopicPaneWidth": 300, "FileListColumns": [ { "Id": "name" }, {{entry}}, { "Id": "size" } ] }""");

        var settings = Settings.Load(path);

        Assert.Equal(ids, settings.FileListColumns!.Select(c => c.Id));
        Assert.Equal(300, settings.TopicPaneWidth);
    }

    [Fact]
    public void Columns_that_are_not_a_list_are_ignored_alone()
    {
        string path = _folder["settings.json"];
        File.WriteAllText(path, """{ "TopicPaneWidth": 300, "FileListColumns": "codec" }""");

        var settings = Settings.Load(path);

        Assert.Null(settings.FileListColumns);
        Assert.Equal(300, settings.TopicPaneWidth);
    }

    [AvaloniaFact]
    public void The_list_shows_the_stored_columns_with_their_widths()
    {
        MainWindow main = Show(new Settings { FileListColumns = [new("name", 300), new("size"), new("codec", 210)] });

        Assert.Equal(["Name", "Size", "Codec"], Headers(main));
        Assert.Equal(300, main.Files.Columns[0].ActualWidth, 1);
        Assert.Equal(210, main.Files.Columns[2].ActualWidth, 1);
    }

    [AvaloniaTheory]
    [InlineData("name")]
    [InlineData("codec")]
    public void A_dragged_width_is_kept_for_the_next_start(string id)
    {
        var settings = Settings.Load(_folder["settings.json"]);
        MainWindow main = Show(settings, width: 3000);
        int at = Array.IndexOf(Defaults, id);
        TableViewColumn dragged = main.Files.Columns[at];
        TableViewColumnHeader header = main.Files.GetVisualDescendants().OfType<TableViewColumnHeader>().First(h => h.Column == dragged);
        Point start = header.TranslatePoint(new Point(header.Bounds.Width - 1, header.Bounds.Height / 2), main)!.Value;
        main.MouseMove(start);
        main.MouseDown(start, MouseButton.Left);
        Pump(main);
        main.MouseMove(start + new Point(50, 0), RawInputModifiers.LeftMouseButton);
        Pump(main);
        main.MouseUp(start + new Point(50, 0), MouseButton.Left);
        Pump(main);

        double width = dragged.Width.Value;
        Assert.Equal(width, Settings.Load(settings.FilePath).FileListColumns!.Single(c => c.Id == id).Width);
        Assert.All(Settings.Load(settings.FilePath).FileListColumns!.Where(c => c.Id != id), c => Assert.Null(c.Width));
        main.Close();
        _main = null;

        MainWindow again = Show(Settings.Load(settings.FilePath), width: 3000);
        Assert.Equal(width, again.Files.Columns[at].ActualWidth, 1);
    }

    [AvaloniaTheory]
    [InlineData(1400)]
    [InlineData(2400)]
    public void Fit_columns_to_window_fills_the_list_and_keeps_the_widths(int width)
    {
        var settings = new Settings();
        MainWindow main = Show(settings, width);
        main.FitColumns();
        Pump(main);

        var viewer = (ScrollViewer)main.Files.Scroll!;
        Assert.Equal(viewer.Viewport.Width, main.Files.Columns.Sum(c => c.ActualWidth), 1);
        Assert.All(main.Files.Columns, c => Assert.True(c.ActualWidth >= c.MinWidth - 0.5));
        Assert.Equal(Defaults, settings.FileListColumns!.Select(c => c.Id));
        Assert.All(settings.FileListColumns!, c => Assert.Equal(c.Id == "name", c.Width is null));

        // Name goes on taking the room that is left when the window grows.
        double fitted = main.Files.Columns[0].ActualWidth;
        main.Width = width + 500;
        Pump(main);
        Assert.Equal(fitted + 500, main.Files.Columns[0].ActualWidth, 1);
    }

    // Fit, a wider window and a restart keep one rule for Name: never below 180 px, the others giving up the room.
    [AvaloniaTheory]
    [InlineData(1100, false)]
    [InlineData(1400, true)]
    public void A_fitted_list_stays_fitted_after_a_resize_and_a_restart(int width, bool hasFileColumns)
    {
        var settings = Settings.Load(_folder["settings.json"]);
        if (hasFileColumns)
        {
            settings.FileListColumns = [.. ColumnLayout.Default, new("size"), new("modified"), new("folder")];
        }

        MainWindow main = Show(settings, width);
        main.FitColumns();
        Pump(main);
        AssertFilled(main);

        main.Width = width + 5;
        Pump(main);
        AssertFilled(main);
        main.Close();

        MainWindow again = Show(Settings.Load(settings.FilePath), width);
        AssertFilled(again);

        static void AssertFilled(MainWindow window)
        {
            Assert.True(window.Files.Columns[0].ActualWidth >= 179.5, $"Name is {window.Files.Columns[0].ActualWidth} wide.");
            Assert.Equal(((ScrollViewer)window.Files.Scroll!).Viewport.Width, window.Files.Columns.Sum(c => c.ActualWidth), 1);
        }
    }

    [AvaloniaFact]
    public void The_findings_cell_has_its_counts_in_words_as_a_tooltip()
    {
        _folder.Copy(Fixtures.Mpeg("damaged-bitrate.mp3"), "a.mp3");
        MainWindow main = Show(new Settings());
        main.Model.Open(FileSource.ForFolder(_folder.Path));
        UiPump.Until(() => !main.Model.IsRunning && main.Model.Rows.Count == 1);
        Pump(main);

        StackPanel cell = main.Files.GetVisualDescendants().OfType<StackPanel>().First(p => p.Spacing == 8 && p.Children.Count == 3);
        Assert.Equal("1 warning", ToolTip.GetTip(cell));
    }

    [AvaloniaFact]
    public void Fit_clears_a_stored_width_of_name()
    {
        var settings = new Settings { FileListColumns = [new("name", 500), new("codec")] };
        MainWindow main = Show(settings, width: 1400);
        main.FitColumns();
        Pump(main);

        Assert.Null(settings.FileListColumns!.Single(c => c.Id == "name").Width);
    }

    [AvaloniaFact]
    public void A_second_columns_window_does_not_open()
    {
        MainWindow main = Show(new Settings());
        ColumnsWindow window = OpenColumns(main);
        _ = main.ShowColumnsWindowAsync();

        Assert.Same(window, main.ColumnsDialog);
        window.Close();
    }

    [AvaloniaFact]
    public void Adding_the_last_match_of_find_goes_back_to_find()
    {
        MainWindow main = Show(new Settings());
        ColumnsWindow window = OpenColumns(main);
        ListBox available = window.FindControl<ListBox>("AvailableList")!;
        var find = window.FindControl<TextBox>("FindBox")!;
        find.Text = "modified";
        Pump(window);
        Focus(available, "modified");
        Press(window, Key.Space, PhysicalKey.Space);

        Assert.True(find.IsFocused);
        find.Text = "no such column";
        Pump(window);
        Assert.Null(window.FindControl<TextBlock>("DescriptionText")!.Text);
        window.Close();
    }

    [AvaloniaFact]
    public void Name_has_its_full_text_as_a_tooltip_and_shortens_the_folders_first()
    {
        MainWindow main = Show(new Settings(), width: 1400);
        main.Model.Rows.Clear();
        main.Model.Rows.Add(new FileRow("/x/a/b.mp3", Path.Combine("a", "b.mp3")));
        main.Model.Rows.Add(new FileRow("/x/c.mp3", "c.mp3"));
        Pump(main);

        TextBlock Cell(string text) => main.Files.GetVisualDescendants().OfType<TableViewCell>().SelectMany(c => c.GetVisualDescendants().OfType<TextBlock>()).First(t => t.Text == text);
        Assert.Equal(TextTrimming.LeadingCharacterEllipsis, Cell(Path.Combine("a", "b.mp3")).TextTrimming);
        Assert.Equal(TextTrimming.CharacterEllipsis, Cell("c.mp3").TextTrimming);
        Assert.Equal("c.mp3", ToolTip.GetTip(Cell("c.mp3")));
    }

    [AvaloniaFact]
    public void Fit_columns_to_window_stops_at_what_the_headers_need()
    {
        MainWindow main = Show(new Settings(), width: 720);
        main.FitColumns();
        Pump(main);

        Assert.Equal(180, main.Files.Columns[0].ActualWidth, 1);
        Assert.All(main.Files.Columns.Skip(1), c => Assert.Equal(c.MinWidth, c.ActualWidth, 1));
    }

    [AvaloniaFact]
    public void The_headers_menu_hides_a_column_but_not_name_and_a_removed_sorted_column_clears_the_sort()
    {
        var settings = new Settings();
        MainWindow main = Show(settings, width: 3000);
        main.Model.RowsView.SortBy("codec", ListSortDirection.Ascending);

        ContextMenu name = OpenHeaderMenu(main, "Name");
        Assert.Equal(["Hide Column", "Fit Columns to Window", "Columns…"], name.Items.OfType<MenuItem>().Select(i => (string)i.Header!));
        Assert.False(name.Items.OfType<MenuItem>().First().IsEnabled);
        name.Close();
        Assert.False(main.Files.ContextMenu!.IsOpen);

        ContextMenu codec = OpenHeaderMenu(main, "Codec");
        MenuItem hide = codec.Items.OfType<MenuItem>().First();
        Assert.True(hide.IsEnabled);
        hide.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Pump(main);

        Assert.DoesNotContain("Codec", Headers(main));
        Assert.DoesNotContain(settings.FileListColumns!, c => c.Id == "codec");
        Assert.Null(main.Model.RowsView.Sort);
    }

    [AvaloniaFact]
    public void The_window_adds_removes_and_orders_by_keyboard_and_cancel_changes_nothing()
    {
        var settings = new Settings();
        MainWindow main = Show(settings);
        ColumnsWindow window = OpenColumns(main);
        ListBox shown = window.FindControl<ListBox>("ShownList")!;
        ListBox available = window.FindControl<ListBox>("AvailableList")!;
        Assert.Equal(Defaults, Ids(shown));
        Assert.Equal("Name, 1 of 9", AutomationProperties.GetName(Container(shown, "name")));
        Assert.Equal("Available Columns", AutomationProperties.GetName(available));

        // Name can be moved but not removed.
        Focus(shown, "name");
        Press(window, Key.Delete, PhysicalKey.Delete);
        Press(window, Key.Space, PhysicalKey.Space);
        Assert.Equal(Defaults, Ids(shown));
        Assert.False(window.FindControl<Button>("RemoveButton")!.IsEnabled);

        Focus(shown, "codec");
        Press(window, Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.Alt);
        Assert.Equal(["name", "codec", "format"], Ids(shown).Take(3));
        Assert.Equal("Codec moved to 2 of 9", window.FindControl<TextBlock>("AnnouncementText")!.Text);
        Assert.True(Container(shown, "codec").IsKeyboardFocusWithin);
        Press(window, Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Alt);
        Assert.Equal(["name", "format", "codec"], Ids(shown).Take(3));

        // Delete removes, and the focus goes to the next entry.
        Focus(shown, "format");
        Press(window, Key.Delete, PhysicalKey.Delete);
        Assert.DoesNotContain("format", Ids(shown));
        Assert.Equal("codec", ((ColumnEntry)shown.SelectedItem!).Id);
        Assert.True(Container(shown, "codec").IsKeyboardFocusWithin);

        // Space adds after the selected shown column.
        Focus(available, "size");
        Press(window, Key.Space, PhysicalKey.Space);
        Assert.Equal(["name", "codec", "size", "duration"], Ids(shown).Take(4));
        Assert.True(available.IsKeyboardFocusWithin);

        Press(window, Key.Escape, PhysicalKey.Escape);
        UiPump.Until(() => main.ColumnsDialog is null);
        Assert.Equal(9, main.Files.Columns.Count);
        Assert.Null(settings.FileListColumns);
    }

    [AvaloniaFact]
    public void The_window_works_with_the_mouse_applies_on_ok_and_resets_to_the_defaults()
    {
        var settings = new Settings { FileListColumns = [new("name"), new("codec", 190), new("tags")] };
        MainWindow main = Show(settings);
        ColumnsWindow window = OpenColumns(main);
        ListBox shown = window.FindControl<ListBox>("ShownList")!;
        ListBox available = window.FindControl<ListBox>("AvailableList")!;

        DoubleClick(window, Container(available, "size"));
        Assert.Equal(["name", "codec", "tags", "size"], Ids(shown));
        DoubleClick(window, Container(shown, "tags"));
        Assert.Equal(["name", "codec", "size"], Ids(shown));
        shown.SelectedItem = Entry(shown, "size");
        Click(window.FindControl<Button>("UpButton")!);
        Assert.Equal(["name", "size", "codec"], Ids(shown));
        Assert.Equal(3, main.Files.Columns.Count);

        Click(window.FindControl<Button>("OkButton")!);
        UiPump.Until(() => main.ColumnsDialog is null);
        Assert.Equal(["Name", "Size", "Codec"], Headers(main));
        Assert.Equal(190, settings.FileListColumns!.Single(c => c.Id == "codec").Width);

        window = OpenColumns(main);
        Click(window.FindControl<Button>("ResetButton")!);
        Assert.Equal(Defaults, Ids(window.FindControl<ListBox>("ShownList")!));
        Click(window.FindControl<Button>("OkButton")!);
        UiPump.Until(() => main.ColumnsDialog is null);
        Assert.Null(settings.FileListColumns);
        Assert.Equal(9, main.Files.Columns.Count);
    }

    [AvaloniaFact]
    public void Find_filters_the_available_columns_which_are_listed_by_group_and_name()
    {
        MainWindow main = Show(new Settings());
        ColumnsWindow window = OpenColumns(main);
        ListBox available = window.FindControl<ListBox>("AvailableList")!;

        Assert.Equal(["File", "Folder", "Modified", "Size", "Stream"], available.Items.OfType<ColumnEntry>().Take(5).Select(e => e.Name));
        Assert.False(Container(available, null).IsEnabled);

        window.FindControl<TextBox>("FindBox")!.Text = "gain";
        Pump(window);
        Assert.Equal(["Stated", "Stated Album Gain", "Stated Gain Reference", "Stated Track Gain"], available.Items.OfType<ColumnEntry>().Select(e => e.Name));
        Assert.Equal("stated-album-gain", ((ColumnEntry)available.SelectedItem!).Id);
        Assert.StartsWith("Stated Album Gain: The album gain", window.FindControl<TextBlock>("DescriptionText")!.Text, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public void Tab_goes_through_the_window_in_order()
    {
        MainWindow main = Show(new Settings());
        ColumnsWindow window = OpenColumns(main);
        var visited = new List<string>();
        window.FindControl<ListBox>("ShownList")!.SelectedIndex = 1;
        Pump(window);
        window.FindControl<TextBox>("FindBox")!.Focus();
        for (int i = 0; i < 10; i++)
        {
            visited.Add(FocusedName(window));
            Press(window, Key.Tab, PhysicalKey.Tab);
        }

        Assert.Equal(["FindBox", "AvailableList", "AddButton", "ShownList", "RemoveButton", "UpButton", "DownButton", "ResetButton", "OkButton", "CancelButton"], visited);
        window.Close();
    }

    [AvaloniaFact]
    public void The_new_columns_read_the_file_and_its_first_stream()
    {
        _folder.Copy(Fixtures.Flac("external-16-stereo-l5.flac"), "a/lossless.flac");
        _folder.Copy(Fixtures.Mpeg("external-lame-cbr128-joint.mp3"), "a/lossy.mp3");
        var time = new DateTime(2027, 1, 1, 8, 53, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(_folder["a/lossless.flac"], time);
        var main = new MainWindow(Analyzer.CreateDefault(), new Settings(), new MainViewModel(Analyzer.CreateDefault(), roots: []));
        _main = main;
        main.Model.IncludeSubfolders = true;
        main.Show();
        main.Model.Open(FileSource.ForFolder(_folder.Path));
        UiPump.Until(() => !main.Model.IsRunning && main.Model.Rows.Count == 2);

        FileRow lossless = main.Model.Rows[0];
        string Text(string id) => ColumnText.Of(SummaryColumns.Find(id)!, lossless) ?? "(empty)";
        long length = new FileInfo(_folder["a/lossless.flac"]).Length;
        Assert.Equal("a", Text("folder"));
        Assert.Equal(Format.Size(length), Text("size"));
        Assert.Equal(time.ToLocalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture), Text("modified"));
        Assert.Equal("16 bits", Text("bit-depth"));
        Assert.EndsWith(" %", Text("compression-ratio"), StringComparison.Ordinal);
        Assert.Null(ColumnText.Of(SummaryColumns.Find("bit-depth")!, main.Model.Rows[1]));
        Assert.Null(ColumnText.Of(SummaryColumns.Find("compression-ratio")!, main.Model.Rows[1]));
    }

    // A row from the summary cache reads as one just analyzed, in every column.
    [Theory]
    [InlineData("flac/external-16-6ch.flac")]
    [InlineData("mpeg-audio/layer3/external-lame-tagged.mp3")]
    [InlineData("mp4/cenc-aac.m4a")]
    [InlineData("ac3/joc-atmos.eac3")]
    [InlineData("ogg/external-ffmpeg-libopus-bitexact.opus")]
    [InlineData("tags/stack-id3v2-ape-id3v1-lyrics3.mp3")]
    public void Every_column_survives_the_cache(string fixture)
    {
        string file = _folder.Copy(Path.Combine(Fixtures.Directory, fixture), Path.GetFileName(fixture));
        FileSummary summary = FileSummary.From(Analyzer.CreateDefault().AnalyzeFile(file));
        Same(summary.Summary, file, summary);

        // Figures that no fixture above has.
        ReportSummary all = summary.Summary with
        {
            LostSamples = 12,
            Processor = "lossyWAV",
            ProcessorConfidence = Encspect.Core.Confidence.Medium,
            LossyPart = "DualStream",
            LossyPartConfidence = Encspect.Core.Confidence.Low,
            Correction = Encspect.Core.CorrectionStatus.Consistent,
            Extension = Encspect.Core.ExtensionStatus.Consistent,
            Stated = new StatedSummary { Count = 2, TrackGain = -648, AlbumGain = 12, GainReference = "89 dB SPL", Peak = -1, TruePeak = 2, IntegratedLoudness = -2300, LoudnessRange = 700, DialogueLevel = -2700 },
        };
        Same(all, file, summary with { Summary = all });
    }

    private void Same(ReportSummary expected, string file, FileSummary summary)
    {
        string store = _folder["cache.bin"];
        using (var cache = new Cache.SummaryCache(store, "test"))
        {
            cache.Put(file, Cache.FileFingerprint.Read(file)!, summary);
        }

        using var later = new Cache.SummaryCache(store, "test");
        ReportSummary read = later.TryGet(file, Cache.FileFingerprint.Read(file)!)!.Summary;
        Assert.All(SummaryColumns.All, c => Assert.Equal((c.Id, c.ValueOf(expected)), (c.Id, c.ValueOf(read))));

        // The columns show one tag's value; the tooltip has every tag's.
        Assert.Equal(expected.MergedTags.SelectMany(t => t.Values), read.MergedTags.SelectMany(t => t.Values));
    }

    [Fact]
    public void A_large_store_is_written_less_often_and_holds_150_000_files()
    {
        using var cache = new Cache.SummaryCache(_folder["cache.bin"], "test");

        Assert.Equal(150_000, cache.MaxEntries);
        Assert.Equal(TimeSpan.FromSeconds(2), cache.DelayFor(100_000));
        Assert.Equal(TimeSpan.FromSeconds(150), cache.DelayFor(150 * 256 * 1024));
    }

    // A store of 1 MB waits 4 s for a write, whatever the delay asked for.
    [Fact]
    public async Task A_large_store_waits_longer_before_it_is_written()
    {
        string file = _folder.Copy(Fixtures.Mpeg("external-lame-cbr128-joint.mp3"), "a.mp3");
        FileSummary summary = FileSummary.From(Analyzer.CreateDefault().AnalyzeFile(file));
        string store = _folder["cache.bin"];
        using (var fill = new Cache.SummaryCache(store, "test", flushDelay: TimeSpan.FromHours(1)))
        {
            var large = summary with { Summary = summary.Summary with { Encoder = new string('x', 1000) } };
            for (int i = 0; i < 1000; i++)
            {
                fill.Put($"/{i}", Cache.FileFingerprint.Read(file)!, large);
            }
        }

        long length = new FileInfo(store).Length;
        Assert.True(length > 1_000_000);
        using var cache = new Cache.SummaryCache(store, "test", flushDelay: TimeSpan.FromMilliseconds(10));
        Assert.Equal(1000, cache.Count);
        cache.Put("/new", Cache.FileFingerprint.Read(file)!, summary);

        await Task.Delay(500, TestContext.Current.CancellationToken);
        Assert.Equal(length, new FileInfo(store).Length);
    }

    [Theory]
    [InlineData(0L, "0 bytes")]
    [InlineData(999L, "999 bytes")]
    [InlineData(1000L, "1.0 kB")]
    [InlineData(999_949L, "999.9 kB")]
    [InlineData(999_950L, "1.0 MB")]
    [InlineData(12_345_678L, "12.3 MB")]
    public void A_size_reads_in_powers_of_a_thousand(long bytes, string expected) => Assert.Equal(expected, Format.Size(bytes));

    [AvaloniaTheory]
    [InlineData("name")]
    [InlineData("size")]
    [InlineData("codec")]
    [InlineData("duration")]
    public void Empty_cells_sort_last_in_both_directions(string column)
    {
        var model = new MainViewModel(Analyzer.CreateDefault(), roots: []);
        foreach ((string path, long? figure) in new (string, long?)[] { ("/d", null), ("/b", 2), ("/c", null), ("/a", 1) })
        {
            var row = new FileRow(path, figure is null ? "zz" + path : "a" + figure);
            row.Apply(new FileSummary(new ReportSummary(path, "MPEG Audio", 1, figure is { } f ? "Codec " + f : null, figure, 1, 128, 44100, null, null, null, null, null, null, [], 0, 0, 0) { Length = figure }, false, null));
            model.Rows.Add(row);
        }

        // Every row has a name, so by name the two rows without figures are just the greatest.
        model.RowsView.SortBy(column, ListSortDirection.Ascending);
        Assert.Equal(["/a", "/b", "/c", "/d"], model.RowsView.Select(r => r.Path));
        model.RowsView.SortBy(column, ListSortDirection.Descending);
        Assert.Equal(column == "name" ? ["/d", "/c", "/b", "/a"] : ["/b", "/a", "/c", "/d"], model.RowsView.Select(r => r.Path));
    }

    [AvaloniaFact]
    public void Texts_sort_without_regard_to_case_and_then_by_character_code()
    {
        var model = new MainViewModel(Analyzer.CreateDefault(), roots: []);
        foreach (string name in new[] { "b", "B", "a", "A" })
        {
            model.Rows.Add(new FileRow("/" + name, name));
        }

        model.RowsView.SortBy("name", ListSortDirection.Ascending);
        Assert.Equal(["A", "a", "B", "b"], model.RowsView.Select(r => r.Name));
    }

    [AvaloniaFact]
    public void Every_column_of_the_catalog_shows_its_whole_header()
    {
        MainWindow main = Show(new Settings { FileListColumns = [.. SummaryColumns.All.Select(c => new ColumnSetting(c.Id))] }, width: 6000);
        TableViewColumnHeader[] headers = [.. main.Files.GetVisualDescendants().OfType<TableViewColumnHeader>().Where(h => h.Content is string)];

        Assert.Equal(SummaryColumns.All.Count, headers.Length);
        Assert.All(headers, h =>
        {
            h.Measure(Size.Infinity);
            Assert.True(h.Bounds.Width >= h.DesiredSize.Width - 0.5, $"The header '{h.Column!.Header}' is cut off.");
            Assert.NotNull(ToolTip.GetTip(h));
        });
    }

    // The grid makes a cell for every column of every row in view; this times a scroll with all of them shown, against the default set.
    [AvaloniaFact]
    public void Scrolling_with_all_columns_shown_stays_usable()
    {
        double all = Scroll([.. SummaryColumns.All.Select(c => new ColumnSetting(c.Id))]);
        double few = Scroll(null);
        TestContext.Current.TestOutputHelper!.WriteLine($"A page of scrolling: {all:F1} ms with {SummaryColumns.All.Count} columns, {few:F1} ms with 9.");
        Assert.True(all < 1000, $"A page of scrolling takes {all:F1} ms with every column shown.");
    }

    // The median time of a page down, laid out and drawn.
    private double Scroll(List<ColumnSetting>? columns)
    {
        var model = new MainViewModel(Analyzer.CreateDefault(), roots: []);
        var main = new MainWindow(Analyzer.CreateDefault(), new Settings { FileListColumns = columns }, model) { Width = 1400, Height = 800 };
        main.Show();
        FileSummary summary = FileSummary.From(Analyzer.CreateDefault().AnalyzeFile(Fixtures.Flac("external-16-stereo-l5.flac")));
        for (int i = 0; i < 2000; i++)
        {
            var row = new FileRow($"/{i:D5}", $"{i:D5}.flac");
            row.Apply(summary);
            model.Rows.Add(row);
        }

        Pump(main);
        var viewer = (ScrollViewer)main.Files.Scroll!;
        var times = new List<double>();
        for (int page = 1; page <= 30; page++)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            viewer.Offset = new Vector((page % 2) * 600, page * viewer.Viewport.Height);
            Pump(main);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            main.CaptureRenderedFrame();
            times.Add(clock.Elapsed.TotalMilliseconds);
        }

        main.Close();
        times.Sort();
        return times[times.Count / 2];
    }

    [AvaloniaFact]
    public void RendersTheListWithSubfolders()
    {
        const string album = "The Harbor Lamps/1974 - Paper Lanterns (Remastered 2020)";
        _folder.Copy(Fixtures.Mpeg("external-lame-cbr128-joint.mp3"), album + "/01 - Morning Ferry.mp3");
        _folder.Copy(Fixtures.Mpeg("external-lame-vbr-v2.mp3"), album + "/07 - Before the Tide Turns.mp3");
        _folder.Copy(Fixtures.Mpeg("damaged-bitrate.mp3"), "Quillon/Undertow/01 - Salt on the Window Panes.mp3");
        _folder.Copy(Fixtures.Flac("external-16-6ch.flac"), "surround.flac");
        var main = new MainWindow(Analyzer.CreateDefault(), new Settings(), new MainViewModel(Analyzer.CreateDefault(), roots: [])) { Width = 1400, Height = 400 };
        _main = main;
        main.Model.IncludeSubfolders = true;
        main.Show();
        main.SetRenderScaling(2);
        main.Model.Open(FileSource.ForFolder(_folder.Path));
        UiPump.Until(() => !main.Model.IsRunning && main.Model.Rows.Count == 4);
        Pump(main);
        ScreenshotTests.Save(main, "columns-list-subfolders.png");
    }

    [AvaloniaFact]
    public void A_tag_column_marks_a_disagreement_and_names_every_tags_value()
    {
        Tagged("01.mp3", "Morning Ferry", "Morning Ferry", "3/12", "3");
        Tagged("02.mp3", "Salt on the Window Panes (Live at the Old Harbor)", "Salt on the Window Panes (Live", "4", "5");
        MainWindow main = ShowTagColumns(2);

        FileRow differing = main.Model.Rows[1];
        TextBlock value = CellText(main, differing, "Salt on the Window Panes (Live at the Old Harbor)");
        var cell = (DockPanel)value.Parent!;

        // The title is the start of the other, cut at 30 characters; the tracks are 4 and 5.
        Assert.Equal("ID3v2: Salt on the Window Panes (Live at the Old Harbor)\nID3v1: Salt on the Window Panes (Live", ToolTip.GetTip(cell));
        Assert.Equal("Title: Salt on the Window Panes (Live at the Old Harbor)", AutomationProperties.GetName(value));
        Assert.False(cell.Children[0].IsVisible);

        TextBlock track = CellText(main, differing, "4");
        Assert.True(((DockPanel)track.Parent!).Children[0].IsVisible);
        Assert.Equal("Track: 4; the tags disagree", AutomationProperties.GetName(track));
        Assert.Equal("Track", SummaryColumns.Find("tag-differences")!.ValueOf(differing.Summary!.Summary).Text);
        Assert.False(((DockPanel)CellText(main, main.Model.Rows[0], "3/12").Parent!).Children[0].IsVisible);
    }

    [AvaloniaTheory]
    [InlineData("light")]
    [InlineData("dark")]
    public void RendersTheTagColumns(string variant)
    {
        Application.Current!.RequestedThemeVariant = variant == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        try
        {
            Tagged("01 - Morning Ferry.mp3", "Morning Ferry", "Morning Ferry", "1/9", "1");
            Tagged("02 - Salt on the Window Panes.mp3", "Salt on the Window Panes (Live at the Old Harbor)", "Salt on the Window Panes (Live", "2/9", "2");
            Tagged("03 - Before the Tide Turns.mp3", "Before the Tide Turns", "Before the Tide Turned", "3/9", "4");
            Tagged("04 - שיר הנמל.mp3", "שיר הנמל הישן", "??? ???? ????", "4/9", "4");
            MainWindow main = ShowTagColumns(4);
            ScreenshotTests.Save(main, $"tag-columns-{variant}.png");
        }
        finally
        {
            Application.Current!.RequestedThemeVariant = ThemeVariant.Default;
        }
    }

    // An MP3 with an ID3v2.3 tag in front and an ID3v1 tag behind, the names invented.
    private void Tagged(string name, string title, string v1Title, string track, string v1Track)
    {
        static byte[] Frame(string id, string text)
        {
            byte[] content = [1, 0xFF, 0xFE, .. Encoding.Unicode.GetBytes(text)];
            return [.. Encoding.ASCII.GetBytes(id), 0, 0, (byte)(content.Length >> 8), (byte)content.Length, 0, 0, .. content];
        }

        static byte[] Field(string text, int length)
        {
            var field = new byte[length];
            Encoding.Latin1.GetBytes(text.AsSpan(0, Math.Min(text.Length, length)), field);
            return field;
        }

        byte[] frames = [.. Frame("TIT2", title), .. Frame("TPE1", "The Harbor Lamps"), .. Frame("TALB", "Paper Lanterns"), .. Frame("TYER", "1974"), .. Frame("TRCK", track)];
        byte[] audio = File.ReadAllBytes(Fixtures.Mpeg("external-lame-cbr128-joint.mp3"));
        byte[] v1 = [.. "TAG"u8, .. Field(v1Title, 30), .. Field("The Harbor Lamps", 30), .. Field("Paper Lanterns", 30), .. Field("1974", 4), .. Field(string.Empty, 29), (byte)int.Parse(v1Track, CultureInfo.InvariantCulture), 255];
        File.WriteAllBytes(_folder[name], [.. "ID3"u8, 3, 0, 0, 0, 0, (byte)(frames.Length >> 7), (byte)(frames.Length & 0x7F), .. frames, .. audio, .. v1]);
    }

    private MainWindow ShowTagColumns(int files)
    {
        var settings = new Settings { FileListColumns = [.. new[] { "name", "title", "artist", "album", "track", "year", "tag-differences" }.Select(id => new ColumnSetting(id))] };
        _main = new MainWindow(Analyzer.CreateDefault(), settings, new MainViewModel(Analyzer.CreateDefault(), roots: [])) { Width = 1400, Height = 400 };
        _main.Show();
        _main.SetRenderScaling(2);
        _main.Model.Open(FileSource.ForFolder(_folder.Path));
        UiPump.Until(() => !_main.Model.IsRunning && _main.Model.Rows.Count == files);
        Pump(_main);
        return _main;
    }

    private static TextBlock CellText(MainWindow main, FileRow row, string text) =>
        main.Files.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == text && ReferenceEquals(t.DataContext, row) && t.Parent is DockPanel);

    [AvaloniaTheory]
    [InlineData("light")]
    [InlineData("dark")]
    public void RendersTheColumnsWindowAndTheDefaultList(string variant)
    {
        Application.Current!.RequestedThemeVariant = variant == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        try
        {
            foreach (string name in new[] { "external-lame-cbr128-joint.mp3", "external-lame-vbr-v2.mp3", "damaged-bitrate.mp3", "concatenated-files.mp3" })
            {
                _folder.Copy(Fixtures.Mpeg(name), name);
            }

            _folder.Copy(Fixtures.Flac("external-16-6ch.flac"), "surround.flac");
            var main = new MainWindow(Analyzer.CreateDefault(), new Settings(), new MainViewModel(Analyzer.CreateDefault(), roots: [])) { Width = 1400, Height = 400 };
            _main = main;
            main.Show();
            main.SetRenderScaling(2);
            main.Model.Open(FileSource.ForFolder(_folder.Path));
            UiPump.Until(() => !main.Model.IsRunning && main.Model.Rows.Count == 5);
            Pump(main);
            ScreenshotTests.Save(main, $"columns-list-{variant}.png");

            ColumnsWindow window = OpenColumns(main);
            window.SetRenderScaling(2);
            Pump(window);
            ScreenshotTests.Save(window, $"columns-window-{variant}.png");
            window.Close();
        }
        finally
        {
            Application.Current!.RequestedThemeVariant = ThemeVariant.Default;
        }
    }

    private MainWindow Show(Settings settings, int width = 1400)
    {
        _main = new MainWindow(Analyzer.CreateDefault(), settings, new MainViewModel(Analyzer.CreateDefault(), roots: [])) { Width = width, Height = 600 };
        _main.Show();
        _main.Model.Rows.Add(new FileRow("/a.mp3", "a.mp3"));
        Pump(_main);
        return _main;
    }

    private static void Pump(Window window)
    {
        UiPump.Until(() => true);
        window.UpdateLayout();
        UiPump.Until(() => true);
    }

    private static string[] Headers(MainWindow main) => [.. main.Files.Columns.Select(c => (string)c.Header!)];

    private static ContextMenu OpenHeaderMenu(MainWindow main, string name)
    {
        TableViewColumnHeader header = main.Files.GetVisualDescendants().OfType<TableViewColumnHeader>().First(h => h.Column?.Header as string == name);
        Point at = header.TranslatePoint(new Point(10, header.Bounds.Height / 2), main)!.Value;
        main.MouseDown(at, MouseButton.Right);
        main.MouseUp(at, MouseButton.Right);
        Pump(main);
        Assert.True(header.ContextMenu!.IsOpen);
        return header.ContextMenu;
    }

    private static ColumnsWindow OpenColumns(MainWindow main)
    {
        _ = main.ShowColumnsWindowAsync();
        ColumnsWindow window = main.ColumnsDialog!;
        Pump(window);
        return window;
    }

    private static ColumnEntry Entry(ListBox list, string? id) => list.Items.OfType<ColumnEntry>().First(e => e.Id == id);

    private static string[] Ids(ListBox list) => [.. list.Items.OfType<ColumnEntry>().Select(e => e.Id!)];

    private static Control Container(ListBox list, string? id)
    {
        ColumnEntry entry = Entry(list, id);
        list.ScrollIntoView(entry);
        list.UpdateLayout();
        return list.ContainerFromItem(entry)!;
    }

    private static void Focus(ListBox list, string id)
    {
        list.SelectedItem = Entry(list, id);
        Assert.True(Container(list, id).Focus(NavigationMethod.Directional));
        UiPump.Until(() => true);
    }

    private static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        if (window.IsVisible)
        {
            window.KeyRelease(key, modifiers, physical, null);
            Pump(window);
        }
    }

    private static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        UiPump.Until(() => true);
    }

    private static void DoubleClick(Window window, Control target)
    {
        Point at = target.TranslatePoint(new Point(20, target.Bounds.Height / 2), window)!.Value;
        for (int i = 0; i < 2; i++)
        {
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
        }

        Pump(window);
    }

    // The name of the focused control, or of the list it is in.
    private static string FocusedName(Window window)
    {
        var focused = (Visual)window.FocusManager!.GetFocusedElement()!;
        return focused.GetSelfAndVisualAncestors().OfType<Control>().First(c => c is ListBox or Button or TextBox && !string.IsNullOrEmpty(c.Name)).Name!;
    }
}
