using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Encspect.Core;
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
    public void A_folder_that_goes_away_takes_only_its_own_files_out_of_the_run()
    {
        for (int i = 0; i < 3; i++)
        {
            _folder.Copy(Flac, Path.Combine("x", $"{i:00}.flac"));
            _folder.Copy(Flac, Path.Combine("y", $"{i + 3:00}.flac"));
        }

        var model = new MainViewModel(Analyzer.CreateDefault(), _ui.Post, parallelism: 2, roots: []);
        var decoder = new Decoder(_ui);
        model.DecodeFile = decoder.Decode;
        model.Open(FileSource.ForItems([_folder["x"], _folder["y"]]));
        _ui.Until(() => model.Rows.Count == 6 && !model.IsRunning);
        model.DecodeListedFiles = true;
        decoder.Wait(2);
        Directory.Delete(_folder["x"], recursive: true);

        decoder.Fail("00.flac");
        _ui.Until(() => model.Error is not null);

        Assert.Equal($"The folder {_folder["x"]} cannot be reached", model.Error);
        decoder.Finish("01.flac");
        decoder.Wait(2);
        Assert.Equal(["03.flac", "04.flac"], decoder.Running);
        Assert.Null(ColumnText.Of(SummaryColumns.Find("verified")!, model.Rows[2]));
        Assert.Equal("Decoding 2 of 5 files…", model.Status);
    }

    [AvaloniaFact]
    public async Task A_file_whose_decoding_throws_is_marked_and_named_and_the_run_goes_on()
    {
        using MainViewModel model = Open(4, out Decoder decoder);
        Task asked = model.DecodeAgainAsync(model.Rows[0]);
        model.DecodeListedFiles = true;
        decoder.Wait(2);

        decoder.Throw("00.flac");
        decoder.Wait(2);
        await asked;

        Assert.Equal("Not read", Cell(model, "00.flac"));
        Assert.Equal("00.flac could not be decoded: A bug.", model.Error);
        Finish(model, decoder);
        Assert.Equal("4 files, 1 file not read", model.Status);

        // Decode Again on another file leaves the count; the next run takes the message away.
        Task again = model.DecodeAgainAsync(model.Rows[1]);
        Assert.Null(model.Error);
        decoder.Wait(1);
        decoder.Finish("01.flac");
        _ui.Until(() => !model.IsDecodingRun);
        await again;
        Assert.Equal("4 files, 1 file not read", model.Status);
    }

    [AvaloniaFact]
    public void The_bar_and_the_count_stay_right_over_Stop_and_Continue()
    {
        using MainViewModel model = Open(5, out Decoder decoder);
        model.DecodeListedFiles = true;
        decoder.Wait(2);
        double whole = model.ProgressMaximum;
        double one = model.Rows[0].Duration!.Value is var seconds ? Math.Max(1, seconds) : 0;
        Assert.Equal(5 * one, whole, 6);
        decoder.Finish("00.flac");
        decoder.Wait(2);

        for (int i = 0; i < 3; i++)
        {
            model.Cancel();
            model.ContinueDecoding();
            decoder.Wait(2);
            Assert.Equal(whole, model.ProgressMaximum, 6);
            Assert.Equal(one, model.ProgressValue, 6);
            Assert.Equal("Decoding 1 of 5 files…", model.Status);
        }

        // The old workers end before the new ones start, and the run goes on to its end.
        Finish(model, decoder);
        Assert.Equal("5 files", model.Status);
    }

    [AvaloniaFact]
    public async Task A_stopped_run_keeps_its_waiting_files_through_Decode_Again()
    {
        using MainViewModel model = Open(5, out Decoder decoder);
        model.DecodeListedFiles = true;
        decoder.Wait(2);
        decoder.Finish("00.flac");
        decoder.Wait(2);
        model.Cancel();
        _ui.Until(() => decoder.Running.Length == 0);

        Task asked = model.DecodeAgainAsync(model.Rows[4]);
        decoder.Wait(1);
        Assert.Equal("Decoding 1 of 5 files…", model.Status);
        decoder.Finish("04.flac");
        _ui.Until(() => !model.IsDecodingRun);
        await asked;

        Assert.Equal("Continue", model.StopText);
        Assert.Equal("Stopped after 2 of 5 files decoded", model.Status);
        model.ContinueDecoding();
        decoder.Wait(2);
        Assert.Equal(["01.flac", "02.flac"], decoder.Running);
        Finish(model, decoder);
        Assert.Equal("5 files", model.Status);
    }

    [AvaloniaFact]
    public void Decode_All_Again_that_was_stopped_goes_on()
    {
        using MainViewModel model = Open(3, out Decoder decoder);
        model.DecodeListedFiles = true;
        Finish(model, decoder);
        model.DecodeAgain(model.ListedWithAudio);
        decoder.Wait(2);
        model.Cancel();
        _ui.Until(() => decoder.Running.Length == 0);

        Assert.Equal("Continue", model.StopText);
        Assert.Equal("Stopped after 0 of 3 files decoded", model.Status);
        model.ContinueDecoding();
        decoder.Wait(2);
        Finish(model, decoder);
        Assert.Equal("3 files", model.Status);
    }

    // Four files at once, whether they are analyzed or decoded, also while another folder is opened during a run.
    [AvaloniaFact]
    public void Analyses_and_decodings_together_are_never_more_than_four()
    {
        string[] folders = ["x", "y"];
        foreach (string folder in folders)
        {
            for (int i = 0; i < 4; i++)
            {
                _folder.Copy(Flac, Path.Combine(folder, $"a{i}.flac"));
            }
        }

        // Which listed file is analyzed first is open. The audio files are therefore analyzed and cached before the held files are there: in the run
        // below their rows come from the cache and wait for no slot.
        var gate = new Gate();
        var analyzer = new GateParser(gate).Analyzer();
        using var cache = new SummaryCache(_folder["cache.bin"], "test");
        using (var earlier = new MainViewModel(analyzer, _ui.Post, parallelism: 4, roots: [], cache: cache))
        {
            foreach (string folder in folders)
            {
                earlier.Open(FileSource.ForFolder(_folder[folder]));
                _ui.Until(() => !earlier.IsRunning);
            }
        }

        foreach (string folder in folders)
        {
            // More than are let through before a decoding has had its turn.
            for (int i = 0; i < 60; i++)
            {
                _folder.Write(Path.Combine(folder, $"w{i:00}.bin"), GateParser.File);
            }
        }

        // A held file holds its thread: with enough of them, whatever may run does, so a fifth would show.
        ThreadPool.GetMinThreads(out int workers, out int ports);
        ThreadPool.SetMinThreads(32, ports);
        var model = new MainViewModel(analyzer, _ui.Post, parallelism: 4, roots: [], cache: cache);
        model.DecodeFile = (_, token) =>
        {
            gate.Pass(isDecoding: true, token);
            return new MainViewModel.DecodeResult(null, "Changed while it was read");
        };

        foreach (string folder in folders)
        {
            model.Open(FileSource.ForFolder(_folder[folder]));
            FileRow[] Audio() => [.. model.Rows.Where(r => r.Name.EndsWith(".flac", StringComparison.Ordinal))];
            _ui.Until(() => Audio() is { Length: 4 } rows && rows.All(r => r.State == FileState.Analyzed) && gate.Running(isDecoding: false) == 4);

            foreach (FileRow row in Audio())
            {
                _ = model.DecodeAgainAsync(row);
            }

            // Analyses give way until a decoding has a place beside them: both kinds then fill the four.
            _ui.Until(() =>
            {
                int analyses = gate.Running(isDecoding: false);
                int decodings = gate.Running(isDecoding: true);
                if (analyses + decodings == 4 && decodings == 0)
                {
                    gate.ReleaseOne(analysisFirst: true);
                }

                return analyses + decodings == 4 && analyses > 0 && decodings > 0;
            });
            Thread.Sleep(300);
        }

        _ui.Until(() =>
        {
            gate.ReleaseOne(analysisFirst: false);
            return !model.IsBusy && gate.Running(isDecoding: true) + gate.Running(isDecoding: false) == 0;
        });
        ThreadPool.SetMinThreads(workers, ports);
        Assert.Equal(4, gate.Most);
    }

    [AvaloniaFact]
    public void A_read_that_never_returns_holds_up_no_other_folder()
    {
        _folder.Copy(Flac, Path.Combine("x", "00.flac"));
        _folder.Copy(Flac, Path.Combine("x", "01.flac"));
        _folder.Copy(Flac, Path.Combine("y", "02.flac"));
        using var never = new ManualResetEventSlim();
        var model = new MainViewModel(Analyzer.CreateDefault(), _ui.Post, parallelism: 2, roots: []);
        var decoder = new Decoder(_ui);
        int stuck = 0;
        model.DecodeFile = (path, token) =>
        {
            if (!path.EndsWith("02.flac", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref stuck);
                never.Wait(CancellationToken.None);
            }

            return decoder.Decode(path, token);
        };
        model.DecodeListedFiles = true;
        model.Open(FileSource.ForFolder(_folder["x"]));
        _ui.Until(() => Volatile.Read(ref stuck) == 2);

        model.Open(FileSource.ForFolder(_folder["y"]));

        decoder.Wait(1);
        decoder.Finish("02.flac", model.Rows.Single().Summary);
        _ui.Until(() => !model.IsDecodingRun);
        Assert.Equal("Yes", Cell(model, "02.flac"));
        model.Dispose();
        never.Set();
    }

    [AvaloniaFact]
    public void Without_the_opened_folder_its_files_wait_for_Continue()
    {
        using MainViewModel model = Open(0, out Decoder decoder, "gone", files: 5);
        model.DecodeListedFiles = true;
        decoder.Wait(2);
        Directory.Move(_folder["gone"], _folder["away"]);

        decoder.Fail("00.flac");
        _ui.Until(() => model.Error is not null);

        Assert.Equal($"The folder {_folder["gone"]} cannot be reached", model.Error);
        Assert.Equal("Continue", model.StopText);
        Assert.Equal("Stopped after 0 of 5 files decoded", model.Status);
        _ui.Until(() => decoder.Running.Length == 0);

        Directory.Move(_folder["away"], _folder["gone"]);
        model.ContinueDecoding();
        decoder.Wait(2);
        Assert.Null(model.Error);
        Finish(model, decoder);
        Assert.Equal("5 files", model.Status);
    }

    [AvaloniaFact]
    public void A_file_asked_for_comes_next_and_a_file_not_read_is_left_out_of_Continue()
    {
        using MainViewModel model = Open(6, out Decoder decoder);
        model.DecodeListedFiles = true;
        decoder.Wait(2);
        _ = model.DecodeAgainAsync(model.Rows[5]);
        decoder.Fail("00.flac");
        decoder.Wait(2);
        Assert.Equal(["01.flac", "05.flac"], decoder.Running);

        model.Cancel();
        _ui.Until(() => decoder.Running.Length == 0);
        model.ContinueDecoding();
        decoder.Wait(2);

        Assert.Equal("Decoding 1 of 6 files…", model.Status);
        Assert.Equal(["01.flac", "02.flac"], decoder.Running);
        Finish(model, decoder);
        Assert.Equal("6 files, 1 file not read", model.Status);
        Assert.Equal("Not read", Cell(model, "00.flac"));
    }

    // Rows that moved at every file would move for hours.
    [AvaloniaFact]
    public void The_list_sorted_by_a_decoded_column_does_not_move_at_every_file()
    {
        using MainViewModel model = Open(4, out Decoder decoder);
        model.RowsView.SortBy("verified", System.ComponentModel.ListSortDirection.Ascending);
        model.DecodeListedFiles = true;
        decoder.Wait(2);
        model.SortAgain();
        string[] Order() => [.. model.RowsView.Select(r => r.Name)];
        string[] before = Order();

        string last = decoder.Running[1];
        decoder.Finish(last, model.Rows.Single(r => r.Name == last).Summary);
        decoder.Wait(2);

        Assert.Equal(before, Order());
        model.Cancel();
        Assert.NotEqual(before, Order());
    }

    // Protected audio has no decoder to hand it to.
    [AvaloniaFact]
    public void A_file_without_a_decoder_is_not_decoded_with_the_listed_ones()
    {
        _folder.Copy(Path.Combine(Fixtures.Directory, "asf", "protected-all-objects.asf"), "protected.wma");
        _folder.Copy(Flac, "00.flac");
        var model = new MainViewModel(Analyzer.CreateDefault(), _ui.Post, parallelism: 2, roots: []);
        var decoder = new Decoder(_ui);
        model.DecodeFile = decoder.Decode;
        model.Open(FileSource.ForFolder(_folder.Path));
        _ui.Until(() => model.Rows.Count == 2 && !model.IsRunning);

        model.DecodeListedFiles = true;
        decoder.Wait(1);

        Assert.Equal("Decoding 0 of 1 file…", model.Status);
        Finish(model, decoder);
        Assert.Equal(["00.flac"], model.ListedWithAudio.Select(r => r.Name));
    }

    [AvaloniaFact]
    public void A_file_that_changed_shows_no_old_figures_while_it_waits_for_its_second_turn()
    {
        using MainViewModel model = Open(1, out Decoder decoder);
        model.DecodeListedFiles = true;
        Finish(model, decoder);
        FileRow row = model.Rows.Single();
        _ = model.DecodeAgainAsync(row);
        decoder.Wait(1);

        decoder.Change("00.flac");
        decoder.Wait(1);

        Assert.Null(row.Summary!.Summary.Decoded);
        Finish(model, decoder);
    }

    [AvaloniaFact]
    public void The_time_left_starts_over_when_a_stopped_run_goes_on()
    {
        using MainViewModel model = Open(5, out Decoder decoder);
        model.TimeLeftAfter = TimeSpan.Zero;
        model.DecodeListedFiles = true;
        decoder.Wait(2);
        decoder.Finish("00.flac", model.Rows[0].Summary);
        decoder.Wait(2);
        Assert.EndsWith(" left", model.Status, StringComparison.Ordinal);
        model.Cancel();
        _ui.Until(() => decoder.Running.Length == 0);

        model.ContinueDecoding();

        Assert.Equal("Decoding 1 of 5 files…", model.Status);
    }

    // The analysis is stopped with one file analyzed and the other held by it. Fewer files are held than there are slots: which file gets a
    // slot first is open, and two held ones could take both before the audio file has one.
    [AvaloniaFact]
    public void Continue_after_a_stopped_analysis_decodes_the_files_analyzed_by_then()
    {
        _folder.Copy(Flac, "00.flac");
        _folder.Write("w.bin", GateParser.File);

        var gate = new Gate();
        var model = new MainViewModel(new GateParser(gate).Analyzer(), _ui.Post, parallelism: 2, roots: []);
        var decoder = new Decoder(_ui);
        model.DecodeFile = decoder.Decode;
        model.DecodeListedFiles = true;
        model.Open(FileSource.ForFolder(_folder.Path));
        _ui.Until(() => model.Rows.Count == 2 && model.Rows.Single(r => r.Name == "00.flac").State == FileState.Analyzed && gate.Running(isDecoding: false) == 1);

        model.Cancel();
        _ui.Until(() =>
        {
            gate.ReleaseOne(analysisFirst: true);
            return !model.IsRunning;
        });

        Assert.StartsWith("Stopped after ", model.Status, StringComparison.Ordinal);
        Assert.EndsWith(" of 2 files", model.Status, StringComparison.Ordinal);
        Assert.Equal("Continue", model.StopText);
        model.ContinueDecoding();
        decoder.Wait(1);
        Assert.Equal(["00.flac"], decoder.Running);
        Finish(model, decoder);
        model.Dispose();
    }

    [AvaloniaFact]
    public void Clear_Summary_Cache_ends_the_run()
    {
        using MainViewModel model = Open(4, out Decoder decoder);
        model.DecodeListedFiles = true;
        decoder.Wait(2);

        model.DecodeListedFiles = false;
        model.DecodeAgain(model.ListedWithAudio);
        decoder.Wait(2);
        model.ClearCache();

        _ui.Until(() => decoder.Running.Length == 0 && !model.IsRunning);
        Assert.False(model.IsDecodingRun);
        Assert.Equal("4 files", model.Status);
    }

    [AvaloniaFact]
    public void In_the_window_the_first_row_in_view_comes_first_Continue_continues_and_closing_ends_the_run()
    {
        for (int i = 0; i < 60; i++)
        {
            _folder.Copy(Flac, $"{i:00}.flac");
        }

        var model = new MainViewModel(Analyzer.CreateDefault(), _ui.Post, parallelism: 2, roots: []);
        var decoder = new Decoder(_ui);
        model.DecodeFile = decoder.Decode;
        var main = new MainWindow(Analyzer.CreateDefault(), new Settings(), model) { Width = 1200, Height = 400 };
        main.Show();
        model.Open(FileSource.ForFolder(_folder.Path));
        _ui.Until(() => model.Rows.Count == 60 && !model.IsRunning);
        main.Files.ScrollIntoView(model.Rows[59]);
        UiPump.Until(() => main.Files.Scroll!.Offset.Y > 0);

        model.DecodeListedFiles = true;
        decoder.Wait(2);
        Assert.All(decoder.Running, name => Assert.True(string.CompareOrdinal(name, "30.flac") > 0, name));

        Button stop = main.FindControl<Button>("StopButton")!;
        stop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        _ui.Until(() => decoder.Running.Length == 0);
        Assert.True(model.CanContinue);
        stop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        decoder.Wait(2);

        main.Close();
        _ui.Until(() => decoder.Running.Length == 0);
        Assert.False(model.IsDecodingRun);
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

    // Finishes every file of the run as it comes up.
    private void Finish(MainViewModel model, Decoder decoder)
    {
        while (model.IsDecodingRun)
        {
            _ui.Until(() => !model.IsDecodingRun || decoder.Running.Length > 0);
            if (decoder.Running.Length > 0)
            {
                string name = decoder.Running[0];
                decoder.Finish(name, model.Rows.Single(r => r.Name == name).Summary);
            }
        }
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

    // Holds every file that is analyzed or decoded until the test lets it go, and counts those held at once.
    private sealed class Gate
    {
        private readonly List<(bool IsDecoding, ManualResetEventSlim Open, CancellationToken Token)> _held = [];
        private int _most;

        public int Most
        {
            get
            {
                lock (_held)
                {
                    return _most;
                }
            }
        }

        // Those held and not canceled: a canceled one belongs to a folder since left or a run since stopped, and is on its way out.
        public int Running(bool isDecoding)
        {
            lock (_held)
            {
                return _held.Count(h => h.IsDecoding == isDecoding && !h.Token.IsCancellationRequested);
            }
        }

        public void Pass(bool isDecoding, CancellationToken token)
        {
            var open = new ManualResetEventSlim();
            lock (_held)
            {
                _held.Add((isDecoding, open, token));
                _most = Math.Max(_most, _held.Count(h => !h.Token.IsCancellationRequested));
            }

            try
            {
                open.Wait(token);
            }
            finally
            {
                lock (_held)
                {
                    _held.RemoveAll(h => h.Open == open);
                }
            }
        }

        // The one held longest; an analysis before any decoding where asked.
        public void ReleaseOne(bool analysisFirst)
        {
            lock (_held)
            {
                int i = _held.FindIndex(h => !h.Token.IsCancellationRequested && !h.Open.IsSet && (!analysisFirst || !h.IsDecoding));
                if (i >= 0)
                {
                    _held[i].Open.Set();
                    _held.RemoveAt(i);
                }
            }
        }
    }

    private sealed class GateParser(Gate gate) : IFormatParser
    {
        public static byte[] File => "GATE and some bytes"u8.ToArray();

        public string Name => "Gate";

        public SniffResult Sniff(SniffContext context) => context.Reader.Length >= 4 && context.Reader.MatchesAt(context.Reader.Start, "GATE"u8) ? new(100, context.Reader.Start) : SniffResult.None;

        public void Parse(ParseContext context) => gate.Pass(isDecoding: false, context.CancellationToken);

        public Analyzer Analyzer() => new(DefaultParsers.Tags, [this, .. DefaultParsers.Formats], DefaultParsers.Codecs, DefaultParsers.Decoders);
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

            // A canceled one is gone at once, on the thread that cancels, so no test takes it for one of the next run.
            using (token.Register(() =>
            {
                lock (_running)
                {
                    if (_running.GetValueOrDefault(name) == end)
                    {
                        _running.Remove(name);
                    }
                }
            }))
            {
                return end.Task.WaitAsync(token).GetAwaiter().GetResult();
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
