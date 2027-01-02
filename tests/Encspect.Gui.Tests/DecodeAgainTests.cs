using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Encspect.Core;
using Encspect.Gui.Cache;
using Encspect.Gui.ViewModels;
using Encspect.Gui.Views;
using Encspect.Host;

namespace Encspect.Gui.Tests;

// Decode Again for one file: the decoded columns' cells, and the cache that keeps the figures.
public sealed class DecodeAgainTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [AvaloniaFact]
    public async Task Decode_Again_fills_the_decoded_columns()
    {
        _folder.Copy(Path.Combine(Fixtures.Directory, "flac", "external-16-stereo-l5.flac"), "good.flac");
        _folder.Copy(Path.Combine(Fixtures.Directory, "flac", "built-md5-mismatch-stored.flac"), "bad.flac");
        _folder.Copy(Path.Combine(Fixtures.Directory, "measurement", "synthetic-short-1000-samples.wav"), "short.wav");
        using MainViewModel model = Open(decoded: null);
        FileRow good = Row(model, "good.flac");
        Assert.Null(Cell(good, "verified"));

        await model.DecodeAgainAsync(good);
        await model.DecodeAgainAsync(Row(model, "bad.flac"));
        await model.DecodeAgainAsync(Row(model, "short.wav"));

        Assert.Equal("Yes", Cell(good, "verified"));
        Assert.EndsWith($"by Encspect {ReportJsonWriter.ToolVersion}.", Tip(good, "verified"), StringComparison.Ordinal);
        Assert.StartsWith("The decoded audio matches the stored checksums", Tip(good, "verified"), StringComparison.Ordinal);
        Assert.EndsWith(" LUFS", Cell(good, "integrated-loudness"), StringComparison.Ordinal);
        Assert.NotNull(Cell(good, "spectral-bandwidth"));
        Assert.EndsWith(", " + ReportJsonWriter.ToolVersion.Split('+')[0], Cell(good, "decoded-on"), StringComparison.Ordinal);
        Assert.EndsWith($"by Encspect {ReportJsonWriter.ToolVersion}.", Tip(good, "decoded-on"), StringComparison.Ordinal);

        FileRow bad = Row(model, "bad.flac");
        Assert.Equal("No", Cell(bad, "verified"));
        Assert.Equal(1, bad.Warnings);

        FileRow brief = Row(model, "short.wav");
        Assert.Equal("No checksum", Cell(brief, "verified"));
        Assert.Equal("none", Cell(brief, "integrated-loudness"));
        Assert.Contains("400 ms", Tip(brief, "integrated-loudness"), StringComparison.Ordinal);

        // The figure that does not exist sorts after the others, whatever the direction.
        foreach (System.ComponentModel.ListSortDirection direction in Enum.GetValues<System.ComponentModel.ListSortDirection>())
        {
            model.RowsView.SortBy("integrated-loudness", direction);
            Assert.Equal("short.wav", model.RowsView.Last().Name);
        }
    }

    [AvaloniaFact]
    public async Task Audio_that_is_not_decoded_says_so_and_why()
    {
        _folder.Copy(Path.Combine(Fixtures.Directory, "asf", "protected-all-objects.asf"), "protected.wma");
        using MainViewModel model = Open(decoded: null);
        FileRow row = Row(model, "protected.wma");

        await model.DecodeAgainAsync(row);

        Assert.Equal("Not decoded", Cell(row, "verified"));
        Assert.StartsWith("The audio is protected. ", Tip(row, "verified"), StringComparison.Ordinal);
        Assert.Equal("none", Cell(row, "integrated-loudness"));
        Assert.Equal("The audio is protected", Tip(row, "integrated-loudness"));
    }

    [AvaloniaFact]
    public async Task A_figure_over_a_part_of_the_audio_says_so_and_one_that_does_not_exist_too()
    {
        _folder.Copy(Path.Combine(Fixtures.Directory, "mpeg-audio", "damaged-units", "external-lame-crc-crc-changed.mp3"), "part.mp3");
        using MainViewModel model = Open(decoded: null);
        FileRow row = Row(model, "part.mp3");

        await model.DecodeAgainAsync(row);

        Assert.EndsWith(" dBTP *", Cell(row, "maximum-true-peak-level"), StringComparison.Ordinal);
        Assert.Contains("overs ", Tip(row, "maximum-true-peak-level"), StringComparison.Ordinal);
        Assert.Equal("none *", Cell(row, "spectral-cutoff"));
        Assert.Contains("overs ", Tip(row, "spectral-cutoff"), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task The_figures_are_there_again_after_a_restart_and_an_update_until_the_file_or_a_companion_changes()
    {
        string file = _folder.Copy(Path.Combine(Fixtures.Directory, "wavpack", "external-hybrid-24-b8-correction.wv"), "pair.wv");
        string correction = _folder.Copy(Path.Combine(Fixtures.Directory, "wavpack", "external-hybrid-24-b8-correction-wvc.wvc"), "pair.wvc");
        // The correction file has just been written, which keeps no figures out of the cache.
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-1));
        DateTime written = File.GetLastWriteTimeUtc(correction);
        using (MainViewModel model = Open(Decoded()))
        {
            await model.DecodeAgainAsync(Row(model, "pair.wv"));
            model.DecodedCache!.Flush();
        }

        // Another version of the analyzer analyzes the file again and shows the figures it has.
        using (MainViewModel later = Open(Decoded(), new SummaryCache(_folder["store/summaries.bin"], "another version")))
        {
            FileRow row = Row(later, "pair.wv");
            Assert.False(row.IsCached);
            Assert.Equal("Yes", Cell(row, "verified"));
        }

        File.SetLastWriteTimeUtc(correction, DateTime.UtcNow.AddMinutes(-2));
        using (MainViewModel changed = Open(Decoded()))
        {
            Assert.Null(Cell(Row(changed, "pair.wv"), "verified"));
        }

        File.SetLastWriteTimeUtc(correction, written);
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
        using MainViewModel touched = Open(Decoded());
        Assert.Null(Cell(Row(touched, "pair.wv"), "verified"));
    }

    [AvaloniaFact]
    public async Task A_torn_store_is_empty_and_is_written_again_and_Clear_Summary_Cache_empties_both()
    {
        _folder.Copy(Path.Combine(Fixtures.Directory, "flac", "external-16-stereo-l5.flac"), "good.flac");
        using (MainViewModel model = Open(Decoded()))
        {
            await model.DecodeAgainAsync(Row(model, "good.flac"));
            model.DecodedCache!.Flush();
        }

        string store = _folder["store/decoded.bin"];
        byte[] whole = File.ReadAllBytes(store);
        File.WriteAllBytes(store, whole[..(whole.Length / 2)]);
        using MainViewModel torn = Open(Decoded(), new SummaryCache(_folder["store/summaries.bin"], "1"));
        Assert.Null(Cell(Row(torn, "good.flac"), "verified"));

        await torn.DecodeAgainAsync(Row(torn, "good.flac"));
        torn.DecodedCache!.Flush();
        Assert.Equal(1, Decoded().Count);

        torn.ClearCache();
        await torn.Completion;
        Assert.False(File.Exists(store));
        Assert.Null(Cell(Row(torn, "good.flac"), "verified"));
    }

    [AvaloniaFact]
    public async Task A_file_that_changes_while_it_is_decoded_gets_no_figures()
    {
        string file = _folder.Write("changing.bin", ChangingParser.File);
        var parser = new ChangingParser(file);
        using var model = new MainViewModel(parser.Analyzer(), action => action(), parallelism: 1, roots: [], decodedCache: Decoded());
        model.Open(FileSource.ForFolder(_folder.Path));
        await model.Completion;
        FileRow row = Row(model, "changing.bin");

        await model.DecodeAgainAsync(row);

        Assert.Equal("Changed while it was read", Cell(row, "verified"));
        Assert.Equal(0, model.DecodedCache!.Count);
        Assert.True(MainViewModel.CanDecode(row));
    }

    [AvaloniaFact]
    public void Of_two_instances_the_figures_made_last_are_kept()
    {
        string file = _folder.Copy(Path.Combine(Fixtures.Directory, "flac", "external-16-stereo-l5.flac"), "good.flac");
        FileFingerprint fingerprint = FileFingerprint.Read(file)!;
        long now = 0;
        DecodedCache Instance() => new(_folder["store/decoded.bin"], flushDelay: TimeSpan.FromHours(1), clock: () => ++now);
        DecodedSummary Made(int day) => new() { State = VerificationState.Verified, DecodedAt = new DateTime(2027, 1, day, 0, 0, 0, DateTimeKind.Utc) };

        using DecodedCache first = Instance();
        first.Put(file, fingerprint, Made(1), [], []);
        first.Flush();

        // The second instance only looks at the old figures, after the first has made new ones, and writes first.
        using DecodedCache second = Instance();
        Assert.NotNull(second.TryGet(file, fingerprint));
        first.Put(file, fingerprint, Made(2), [], []);
        Assert.NotNull(second.TryGet(file, fingerprint));
        second.Flush();
        first.Flush();

        using DecodedCache later = Instance();
        Assert.Equal(2, later.TryGet(file, fingerprint)!.DecodedAt!.Value.Day);
    }

    [AvaloniaFact]
    public void A_store_of_a_later_format_is_left_alone()
    {
        string file = _folder.Copy(Path.Combine(Fixtures.Directory, "flac", "external-16-stereo-l5.flac"), "good.flac");
        FileFingerprint fingerprint = FileFingerprint.Read(file)!;
        var figures = new DecodedSummary { State = VerificationState.Verified };
        using (DecodedCache cache = Decoded())
        {
            cache.Put(file, fingerprint, figures, [], []);
        }

        // The format version follows the magic line, and the hash of the whole ends the store.
        string store = _folder["store/decoded.bin"];
        byte[] bytes = File.ReadAllBytes(store);
        int body = bytes.Length - System.Security.Cryptography.SHA256.HashSizeInBytes;
        bytes[Array.IndexOf(bytes, (byte)'\n') + 1] = DecodedCache.FormatVersion + 1;
        System.Security.Cryptography.SHA256.HashData(bytes.AsSpan(0, body), bytes.AsSpan(body));
        File.WriteAllBytes(store, bytes);

        using (DecodedCache cache = Decoded())
        {
            Assert.Null(cache.TryGet(file, fingerprint));
            cache.Put(file, fingerprint, figures, [], []);
        }

        Assert.Equal(bytes, File.ReadAllBytes(store));
    }

    [AvaloniaFact]
    public void A_later_store_that_is_gone_is_no_reason_to_write_nothing()
    {
        string file = _folder.Copy(Path.Combine(Fixtures.Directory, "flac", "external-16-stereo-l5.flac"), "good.flac");
        FileFingerprint fingerprint = FileFingerprint.Read(file)!;
        var figures = new DecodedSummary { State = VerificationState.Verified };
        using (DecodedCache cache = Decoded())
        {
            cache.Put(file, fingerprint, figures, [], []);
        }

        string store = _folder["store/decoded.bin"];
        byte[] bytes = File.ReadAllBytes(store);
        int body = bytes.Length - System.Security.Cryptography.SHA256.HashSizeInBytes;
        bytes[Array.IndexOf(bytes, (byte)'\n') + 1] = DecodedCache.FormatVersion + 1;
        System.Security.Cryptography.SHA256.HashData(bytes.AsSpan(0, body), bytes.AsSpan(body));
        File.WriteAllBytes(store, bytes);

        using DecodedCache open = Decoded();
        Assert.Null(open.TryGet(file, fingerprint));
        File.Delete(store);
        open.Put(file, fingerprint, figures, [], []);
        open.Flush();

        Assert.True(File.Exists(store));
    }

    [AvaloniaFact]
    public async Task Audio_of_which_nothing_was_measured_reads_none_with_why()
    {
        _folder.Copy(Path.Combine(Fixtures.Directory, "tta", "built-frame-crc-changed-every-frame.tta"), "lost.tta");
        using MainViewModel model = Open(decoded: null);
        FileRow row = Row(model, "lost.tta");

        await model.DecodeAgainAsync(row);

        Assert.Equal("No", Cell(row, "verified"));
        Assert.Equal("none *", Cell(row, "integrated-loudness"));
        Assert.Equal("none *", Cell(row, "sample-peak"));
        Assert.Contains("othing was measured; covers ", Tip(row, "sample-peak"), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task No_figure_of_an_earlier_decoding_stays_when_a_new_one_gives_none()
    {
        string file = _folder.Copy(Path.Combine(Fixtures.Directory, "flac", "external-16-stereo-l5.flac"), "gone.flac");
        using MainViewModel model = Open(decoded: null);
        FileRow row = Row(model, "gone.flac");
        await model.DecodeAgainAsync(row);
        File.Delete(file);

        await model.DecodeAgainAsync(row);

        Assert.Equal("Not read", Cell(row, "verified"));
        Assert.Null(Cell(row, "integrated-loudness"));
        Assert.Null(Cell(row, "decoded-on"));
        Assert.Null(row.Summary!.Summary.Decoded);
    }

    [AvaloniaFact]
    public async Task A_file_that_changed_before_its_analysis_gets_no_cached_figures()
    {
        string file = _folder.Write("changing.bin", ChangingParser.File);
        var parser = new ChangingParser(file);
        using (DecodedCache decoded = Decoded())
        {
            decoded.Put(file, FileFingerprint.Read(file)!, new DecodedSummary { State = VerificationState.Verified }, [], []);
        }

        // The file is looked up as it was, and then written while it is analyzed.
        using var model = new MainViewModel(parser.Analyzer(), action => action(), parallelism: 1, roots: [], decodedCache: Decoded());
        model.Open(FileSource.ForFolder(_folder.Path));
        await model.Completion;

        Assert.Null(Row(model, "changing.bin").Summary!.Summary.Decoded);
    }

    [AvaloniaFact]
    public async Task A_file_that_cannot_be_read_says_why()
    {
        string file = _folder.Copy(Path.Combine(Fixtures.Directory, "flac", "external-16-stereo-l5.flac"), "gone.flac");
        using MainViewModel model = Open(decoded: null);
        FileRow row = Row(model, "gone.flac");
        File.Delete(file);

        await model.DecodeAgainAsync(row);

        Assert.Equal("Not read", Cell(row, "verified"));
        Assert.NotEmpty(Tip(row, "verified")!);
    }

    [AvaloniaFact]
    public void The_rows_menu_offers_Decode_Again_for_an_analyzed_file_only()
    {
        _folder.Copy(Path.Combine(Fixtures.Directory, "flac", "external-16-stereo-l5.flac"), "good.flac");
        var main = new MainWindow(Analyzer.CreateDefault(), new Settings(), new MainViewModel(Analyzer.CreateDefault(), roots: []));
        main.Show();
        main.Model.Open(FileSource.ForFolder(_folder.Path));
        UiPump.Until(() => main.Model.Rows.Count == 1 && !main.Model.IsRunning);
        MenuItem item = main.Files.ContextMenu!.Items.OfType<MenuItem>().Single(i => (string?)i.Header == "Decode Again");

        OpenMenu();
        Assert.False(item.IsEnabled);
        main.Files.ContextMenu.Close();
        main.Model.SelectedRow = main.Model.Rows[0];
        OpenMenu();
        Assert.True(item.IsEnabled);
        main.Files.ContextMenu.Close();
        main.Close();

        // The request of the menu key or of a right click, which asks the menu whether it opens.
        void OpenMenu()
        {
            main.Files.RaiseEvent(new ContextRequestedEventArgs());
            UiPump.Until(() => main.Files.ContextMenu!.IsOpen);
        }
    }

    [AvaloniaTheory]
    [InlineData("light")]
    [InlineData("dark")]
    public async Task RendersTheDecodedColumns(string variant)
    {
        Application.Current!.RequestedThemeVariant = variant == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        _folder.Copy(Path.Combine(Fixtures.Directory, "flac", "external-16-stereo-l5.flac"), "verified.flac");
        _folder.Copy(Path.Combine(Fixtures.Directory, "flac", "built-md5-mismatch-stored.flac"), "damaged.flac");
        _folder.Copy(Path.Combine(Fixtures.Directory, "measurement", "synthetic-short-1000-samples.wav"), "too-short.wav");
        _folder.Copy(Path.Combine(Fixtures.Directory, "mpeg-audio", "layer3", "external-lame-tagged.mp3"), "lossy.mp3");
        _folder.Copy(Path.Combine(Fixtures.Directory, "flac", "external-16-6ch.flac"), "not-decoded-yet.flac");
        var main = new MainWindow(Analyzer.CreateDefault(), new Settings(), new MainViewModel(Analyzer.CreateDefault(), roots: [])) { Width = 1500, Height = 400 };
        main.Show();
        main.SetColumns([.. new[] { "name", "codec", "findings", "verified", "spectral-cutoff", "integrated-loudness", "maximum-true-peak-level", "decoded-on" }.Select(id => new ColumnSetting(id))]);
        main.Model.Open(FileSource.ForFolder(_folder.Path));
        UiPump.Until(() => main.Model.Rows.Count == 5 && !main.Model.IsRunning);

        foreach (FileRow row in main.Model.Rows.Where(r => r.Name != "not-decoded-yet.flac").ToList())
        {
            await main.Model.DecodeAgainAsync(row);
        }

        UiPump.Until(() => main.Model.Rows.Count(r => Cell(r, "verified") is { } text && text != "…") == 4);
        // The column's own width holds the date and the version.
        TextBlock decodedOn = main.Files.GetVisualDescendants().OfType<TextBlock>().First(b => b.Text is { } text && text.EndsWith(", " + ReportJsonWriter.ToolVersion.Split('+')[0], StringComparison.Ordinal));
        Assert.False(decodedOn.TextLayout.TextLines[0].HasCollapsed);
        ScreenshotTests.Save(main, $"decoded-columns-{variant}.png");
        main.Close();
    }

    private DecodedCache Decoded() => new(_folder["store/decoded.bin"]);

    // A model whose rows are handed over where they are made, so a finished task has them.
    private MainViewModel Open(DecodedCache? decoded, SummaryCache? cache = null)
    {
        var model = new MainViewModel(Analyzer.CreateDefault(), action => action(), parallelism: 1, roots: [], cache: cache, decodedCache: decoded);
        model.Open(FileSource.ForFolder(_folder.Path));
        model.Completion.Wait(TimeSpan.FromSeconds(30));
        return model;
    }

    private static FileRow Row(MainViewModel model, string name) => model.Rows.Single(r => r.Name == name);

    private static string? Cell(FileRow row, string column) => ColumnText.Of(SummaryColumns.Find(column)!, row);

    private static string? Tip(FileRow row, string column) => ColumnText.DecodedTip(SummaryColumns.Find(column)!, row);

    // A format of files that start with "CHANGE", whose parser touches the file it reads, as a program that writes it would.
    private sealed class ChangingParser(string path) : IFormatParser
    {
        private int _calls;

        public static byte[] File => "CHANGE and some bytes"u8.ToArray();

        public string Name => "Changing";

        public SniffResult Sniff(SniffContext context) => context.Reader.Length >= 6 && context.Reader.MatchesAt(context.Reader.Start, "CHANGE"u8) ? new(100, context.Reader.Start) : SniffResult.None;

        public void Parse(ParseContext context) => System.IO.File.SetLastWriteTimeUtc(path, DateTime.UnixEpoch.AddDays(Interlocked.Increment(ref _calls)));

        public Analyzer Analyzer() => new(DefaultParsers.Tags, [this, .. DefaultParsers.Formats], DefaultParsers.Codecs);
    }
}
