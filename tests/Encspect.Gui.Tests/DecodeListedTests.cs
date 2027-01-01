using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Encspect.Gui.Cache;
using Encspect.Gui.ViewModels;
using Encspect.Gui.Views;
using Encspect.Host;

namespace Encspect.Gui.Tests;

// Decode Listed Files: the queue, with a decoder that waits for the test, the switch and its columns, and the status bar.
public sealed class DecodeListedTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly TestDispatcher _ui = new();

    public void Dispose() => _folder.Dispose();

    [AvaloniaFact]
    public void The_rows_in_view_come_first_and_never_more_than_the_limit_run_at_once()
    {
        using MainViewModel model = Open(10, out Decoder decoder);
        int first = 6;
        model.FirstRowInView = () => first;

        model.DecodeListedFiles = true;
        decoder.Wait(2);
        Assert.Equal(["06.flac", "07.flac"], decoder.Running);
        Assert.Equal("…", Cell(model, "00.flac"));
        Assert.Equal("Decoding 0 of 10 files…", model.Status);

        // The user scrolls: what is running goes on, and what comes next follows the view.
        first = 2;
        decoder.Finish("06.flac");
        decoder.Wait(2);
        Assert.Equal(["02.flac", "07.flac"], decoder.Running);
        Assert.Equal("Yes", Cell(model, "06.flac"));

        // A new order of the list counts from the first row in view too.
        model.RowsView.SortBy("name", System.ComponentModel.ListSortDirection.Descending);
        first = 0;
        decoder.Finish("07.flac");
        decoder.Wait(2);
        Assert.Equal(["02.flac", "09.flac"], decoder.Running);

        while (model.IsDecodingRun)
        {
            decoder.Finish(decoder.Running[0]);
            _ui.Until(() => !model.IsDecodingRun || decoder.Running.Length > 0);
        }

        Assert.Equal(2, decoder.Most);
        Assert.Equal("10 files", model.Status);
        Assert.False(model.CanStopOrContinue);
        Assert.All(model.Rows, r => Assert.NotNull(r.Summary!.Summary.Decoded));
    }

    [AvaloniaFact]
    public void Stop_keeps_what_is_done_and_Continue_goes_on_and_another_folder_drops_the_run()
    {
        using MainViewModel model = Open(5, out Decoder decoder);
        model.DecodeListedFiles = true;
        decoder.Wait(2);
        decoder.Finish("00.flac");
        decoder.Wait(2);
        Assert.Equal("Stop", model.StopText);

        model.Cancel();
        Assert.Equal("Stopped after 1 of 5 files decoded", model.Status);
        Assert.Equal("Continue", model.StopText);
        Assert.True(model.CanStopOrContinue);
        Assert.Equal("Yes", Cell(model, "00.flac"));
        Assert.Null(Cell(model, "01.flac"));
        _ui.Until(() => decoder.Running.Length == 0);

        model.ContinueDecoding();
        decoder.Wait(2);
        Assert.Equal(["01.flac", "02.flac"], decoder.Running);
        Assert.Equal("Decoding 1 of 5 files…", model.Status);

        model.Open(FileSource.ForItems([_folder["03.flac"], _folder["04.flac"]]));
        _ui.Until(() => !model.IsRunning && decoder.Running.SequenceEqual(["03.flac", "04.flac"]));
        Assert.Equal("Decoding 0 of 2 files…", model.Status);

        // Turning the switch off stops, and there is nothing to continue.
        model.DecodeListedFiles = false;
        Assert.Equal("2 files", model.Status);
        Assert.False(model.CanStopOrContinue);
    }

    [AvaloniaFact]
    public async Task Decode_Again_goes_through_the_run_and_stops_with_it()
    {
        using MainViewModel model = Open(4, out Decoder decoder);

        Task first = model.DecodeAgainAsync(model.Rows[3]);
        Task second = model.DecodeAgainAsync(model.Rows[2]);
        Task third = model.DecodeAgainAsync(model.Rows[1]);
        decoder.Wait(2);
        Assert.Equal(["02.flac", "03.flac"], decoder.Running);
        Assert.True(model.CanStopOrContinue);

        decoder.Finish("03.flac");
        decoder.Wait(2);
        await first;
        model.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => third);
        Assert.False(model.CanStopOrContinue);
        Assert.Null(Cell(model, "02.flac"));
    }

    [AvaloniaFact]
    public void A_file_that_changes_is_tried_once_more_after_the_others_and_one_that_is_not_read_is_counted()
    {
        using MainViewModel model = Open(4, out Decoder decoder);
        model.DecodeListedFiles = true;
        decoder.Wait(2);

        decoder.Change("00.flac");
        decoder.Wait(2);
        Assert.Equal(["01.flac", "02.flac"], decoder.Running);
        decoder.Fail("01.flac");
        decoder.Wait(2);
        Assert.Equal("Not read", Cell(model, "01.flac"));
        decoder.Finish("02.flac");
        decoder.Wait(2);
        Assert.Equal(["00.flac", "03.flac"], decoder.Running);
        decoder.Change("00.flac");
        decoder.Finish("03.flac");
        _ui.Until(() => !model.IsDecodingRun);

        Assert.Equal("Changed while it was read", Cell(model, "00.flac"));
        Assert.Equal("4 files, 1 file not read", model.Status);
    }

    [AvaloniaFact]
    public void A_folder_that_goes_away_stops_the_run_and_so_does_an_unexpected_exception()
    {
        using MainViewModel model = Open(0, out Decoder decoder, "gone", files: 5);
        model.DecodeListedFiles = true;
        decoder.Wait(2);
        Directory.Delete(_folder["gone"], recursive: true);

        decoder.Fail("00.flac");
        _ui.Until(() => model.Error is not null);

        Assert.Equal("The folder cannot be reached", model.Error);
        Assert.Equal("Continue", model.StopText);
        Assert.Equal("Stopped after 1 of 5 files decoded", model.Status);
        _ui.Until(() => decoder.Running.Length == 0);

        model.ContinueDecoding();
        decoder.Wait(2);
        decoder.Throw(decoder.Running[0]);
        _ui.Until(() => !model.IsDecodingRun);
        Assert.StartsWith("Decoding stopped: ", model.Error, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public void The_time_left_is_said_in_minutes_and_hours()
    {
        Assert.Equal("less than a minute left", MainViewModel.TimeLeft(TimeSpan.FromSeconds(50)));
        Assert.Equal("about 1 minute left", MainViewModel.TimeLeft(TimeSpan.FromSeconds(70)));
        Assert.Equal("about 89 minutes left", MainViewModel.TimeLeft(TimeSpan.FromMinutes(89)));
        Assert.Equal("about 2 hours left", MainViewModel.TimeLeft(TimeSpan.FromMinutes(100)));
    }

    [AvaloniaFact]
    public async Task The_first_use_adds_the_four_columns_once_and_Decode_All_Again_asks()
    {
        _folder.Copy(Flac, "good.flac");
        var settings = new Settings();
        var main = new MainWindow(Analyzer.CreateDefault(), settings, new MainViewModel(Analyzer.CreateDefault(), roots: []));
        main.Show();
        main.Model.Open(FileSource.ForFolder(_folder.Path));
        UiPump.Until(() => main.Model.Rows.Count == 1 && !main.Model.IsRunning);
        CheckBox toggle = main.FindControl<CheckBox>("DecodeListedToggle")!;
        Assert.False(toggle.IsChecked);

        toggle.IsChecked = true;

        string[] Shown() => [.. main.Files.Columns.Select(c => FileListColumns.GetId(c)!)];
        int findings = Array.IndexOf(Shown(), "findings");
        Assert.Equal(["verified", "spectral-cutoff", "integrated-loudness", "maximum-true-peak-level"], Shown()[(findings + 1)..(findings + 5)]);
        Assert.True(settings.AreDecodedColumnsAdded);
        UiPump.Until(() => !main.Model.IsDecodingRun);
        Assert.Equal("Yes", ColumnText.Of(SummaryColumns.Find("verified")!, main.Model.Rows[0]));

        // Removed, they stay away.
        main.SetColumns([.. ColumnLayout.Resolve(null)]);
        toggle.IsChecked = false;
        toggle.IsChecked = true;
        Assert.DoesNotContain("verified", Shown());

        DateTime? before = main.Model.Rows[0].Summary!.Summary.Decoded!.DecodedAt;
        Task asked = main.DecodeAllAgainAsync();
        UiPump.Until(() => main.DecodeAllDialog?.IsVisible == true);
        ConfirmWindow dialog = main.DecodeAllDialog!;
        Assert.Contains(dialog.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Decode 1 file again?");
        dialog.GetVisualDescendants().OfType<Button>().Single(b => (string?)b.Content == "Decode").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await asked;
        UiPump.Until(() => !main.Model.IsDecodingRun);
        Assert.NotEqual(before, main.Model.Rows[0].Summary!.Summary.Decoded!.DecodedAt);
        main.Close();
    }

    // The list sorts again as figures arrive; the selected row stays where it is on the screen.
    [AvaloniaFact]
    public void Sorting_again_by_a_decoded_column_keeps_the_selected_row_in_its_place()
    {
        var model = new MainViewModel(Analyzer.CreateDefault(), roots: []);
        var main = new MainWindow(Analyzer.CreateDefault(), new Settings(), model) { Width = 1500, Height = 400 };
        main.Show();
        for (int i = 0; i < 200; i++)
        {
            var row = new FileRow($"/{i:000}", $"{i:000}.flac");
            row.Apply(new FileSummary(new ReportSummary(row.Path, "FLAC", 1, "FLAC", 1, 1, 900, 44100, null, null, null, null, null, null, [], 0, 0, 0), true, null));
            model.Rows.Add(row);
        }

        model.RowsView.SortBy("verified", System.ComponentModel.ListSortDirection.Ascending);
        model.SelectedRow = model.Rows[100];
        UiPump.Until(() => main.Files.Scroll!.Offset.Y > 0);
        double Place() => ((Control)main.Files.ContainerFromItem(model.Rows[100])!).TranslatePoint(default, main.Files)!.Value.Y;
        double place = Place();

        FileSummary figures = model.Rows[150].Summary!;
        model.Rows[150].Apply(figures with { Summary = figures.Summary with { Decoded = new DecodedSummary { State = VerificationState.Differs } } });
        model.SortAgain();
        UiPump.Until(() => true);

        Assert.Same(model.Rows[150], model.RowsView.First());
        Assert.InRange(Place(), place - 1, place + 1);
        Assert.Same(model.Rows[100], model.SelectedRow);
        main.Close();
    }

    [AvaloniaTheory]
    [InlineData("light")]
    [InlineData("dark")]
    public void RendersTheRunAndTheStoppedRun(string variant)
    {
        Application.Current!.RequestedThemeVariant = variant == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        for (int i = 0; i < 6; i++)
        {
            _folder.Copy(Flac, $"{i:00}.flac");
        }

        var model = new MainViewModel(Analyzer.CreateDefault(), _ui.Post, parallelism: 2, roots: []);
        var decoder = new Decoder(_ui);
        model.DecodeFile = decoder.Decode;
        var main = new MainWindow(Analyzer.CreateDefault(), new Settings(), model) { Width = 1500, Height = 400 };
        main.Show();
        model.Open(FileSource.ForFolder(_folder.Path));
        _ui.Until(() => model.Rows.Count == 6 && !model.IsRunning);
        model.DecodeListedFiles = true;
        decoder.Wait(2);
        decoder.Finish("00.flac", model.Rows[0].Summary);
        decoder.Wait(2);
        ScreenshotTests.Save(main, $"decode-listed-{variant}.png");
        model.Cancel();
        ScreenshotTests.Save(main, $"decode-listed-stopped-{variant}.png");
        _ui.Until(() => decoder.Running.Length == 0);
        main.Close();
    }

    private static string Flac => Path.Combine(Fixtures.Directory, "flac", "external-16-stereo-l5.flac");

    private static string? Cell(MainViewModel model, string name) => ColumnText.Of(SummaryColumns.Find("verified")!, model.Rows.Single(r => r.Name == name));

    // A model that has analyzed the files, two at a time, and decodes with the waiting decoder.
    private MainViewModel Open(int copies, out Decoder decoder, string below = "", int files = 0)
    {
        for (int i = 0; i < Math.Max(copies, files); i++)
        {
            _folder.Copy(Flac, Path.Combine(below, $"{i:00}.flac"));
        }

        var model = new MainViewModel(Analyzer.CreateDefault(), _ui.Post, parallelism: 2, roots: []);
        var waiting = new Decoder(_ui);
        decoder = waiting;
        model.DecodeFile = waiting.Decode;
        model.Open(FileSource.ForFolder(_folder[below]));
        _ui.Until(() => model.Rows.Count == Math.Max(copies, files) && !model.IsRunning);
        return model;
    }

    // Decodes nothing: each file waits until the test says how it ends.
    private sealed class Decoder(TestDispatcher ui)
    {
        private readonly Dictionary<string, TaskCompletionSource<MainViewModel.DecodeResult>> _running = [];

        public int Most { get; private set; }

        public string[] Running
        {
            get
            {
                lock (_running)
                {
                    return [.. _running.Keys.Order(StringComparer.Ordinal)];
                }
            }
        }

        public MainViewModel.DecodeResult Decode(string path, CancellationToken token)
        {
            var end = new TaskCompletionSource<MainViewModel.DecodeResult>();
            string name = Path.GetFileName(path);
            lock (_running)
            {
                _running[name] = end;
                Most = Math.Max(Most, _running.Count);
            }

            try
            {
                end.Task.Wait(token);
                return end.Task.Result;
            }
            finally
            {
                lock (_running)
                {
                    if (_running.GetValueOrDefault(name) == end)
                    {
                        _running.Remove(name);
                    }
                }
            }
        }

        public void Wait(int count) => ui.Until(() => Running.Length == count);

        public void Finish(string name, FileSummary? of = null) => End(name, new MainViewModel.DecodeResult(
            (of ?? new FileSummary(new ReportSummary(name, "FLAC", 1, "FLAC", 1, 1, 900, 44100, null, null, null, null, null, null, [], 0, 0, 0), true, null)) is var summary
                ? summary with { Summary = summary.Summary with { Decoded = new DecodedSummary { IsVerified = true, State = VerificationState.Verified, DecodedAt = DateTime.UtcNow, DecodedBy = "0.0.0" } } }
                : null));

        public void Change(string name) => End(name, new MainViewModel.DecodeResult(null, "Changed while it was read", HasChanged: true));

        public void Fail(string name) => End(name, new MainViewModel.DecodeResult(null, MainViewModel.NotRead, "gone"));

        public void Throw(string name) => Take(name).SetException(new InvalidOperationException("A bug."));

        // The file leaves Running at once, so that the next Wait does not count it.
        private void End(string name, MainViewModel.DecodeResult result) => Take(name).SetResult(result);

        private TaskCompletionSource<MainViewModel.DecodeResult> Take(string name)
        {
            lock (_running)
            {
                _running.Remove(name, out TaskCompletionSource<MainViewModel.DecodeResult>? end);
                return end!;
            }
        }
    }
}
