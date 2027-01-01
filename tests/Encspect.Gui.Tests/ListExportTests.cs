using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Encspect.Gui.ViewModels;
using Encspect.Gui.Views;
using Encspect.Host;

namespace Encspect.Gui.Tests;

// File, Export List: the rows the list shows, in its order, as CSV.
public sealed class ListExportTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private MainWindow? _main;

    public void Dispose()
    {
        _main?.Close();
        _folder.Dispose();
    }

    [AvaloniaFact]
    public void The_file_menu_exports_the_shown_columns_or_all_of_them()
    {
        MainWindow main = Open(new Settings { FileListColumns = [new("name"), new("duration"), new("codec")] });
        NativeMenuItem export = Item(main, "Export List");
        Assert.True(export.IsEnabled);

        string[] shown = Export(main, export, "Shown Columns…");
        string[] all = Export(main, export, "All Columns…");

        Assert.Equal("Path,Name,Duration (s),Codec", shown[0]);
        Assert.StartsWith(_folder["a.flac"] + ",a.flac,", shown[1], StringComparison.Ordinal);
        Assert.StartsWith("Path,Name,Folder,Size (bytes),Modified,Format,", all[0], StringComparison.Ordinal);
        Assert.Equal(shown.Length, all.Length);
    }

    [AvaloniaFact]
    public void The_rows_are_those_shown_in_the_lists_order()
    {
        MainWindow main = Open(new Settings());
        File.WriteAllText(_folder["notes.txt"], "No audio.");
        main.Model.Refresh();
        UiPump.Until(() => !main.Model.IsRunning && main.Model.Rows.Count == 3);
        main.Model.ShowOnlyAudio = true;
        main.Model.RowsView.SortBy("name", ListSortDirection.Descending);

        string[] lines = Export(main, Item(main, "Export List"), "Shown Columns…");

        Assert.Equal([_folder["b.mp3"], _folder["a.flac"]], lines.Skip(1).Select(l => l.Split(',')[0]));
        Assert.Equal("Exported 2 files", main.Model.ExportNote);
    }

    [AvaloniaFact]
    public void Rows_not_analyzed_yet_are_exported_empty_and_counted_in_the_status_bar()
    {
        MainWindow main = Open(new Settings());
        main.Model.Rows.Add(new FileRow("/later.mp3", "later.mp3"));

        string[] lines = Export(main, Item(main, "Export List"), "Shown Columns…");

        Assert.Equal("/later.mp3,later.mp3,,,,,,,,,,,", Assert.Single(lines, l => l.StartsWith("/later", StringComparison.Ordinal)));
        Assert.Equal("Exported 3 files, 1 of them not analyzed yet", main.Model.ExportNote);
        Assert.Equal(main.Model.ExportNote, main.FindControl<TextBlock>("ExportText")!.Text);
        main.Model.Refresh();
        Assert.Null(main.Model.ExportNote);
    }

    [AvaloniaFact]
    public void A_canceled_dialog_writes_nothing_and_a_failed_write_shows_in_the_window()
    {
        MainWindow main = Open(new Settings());
        main.PickListTarget = () => Task.FromResult<ListTarget?>(null);
        Task canceled = main.ExportListAsync(isAllColumns: false);
        UiPump.Until(() => canceled.IsCompleted);
        Assert.Null(main.Model.Error);

        main.PickListTarget = () => Task.FromResult<ListTarget?>(new ListTarget(_folder.Path, null));
        Task failed = main.ExportListAsync(isAllColumns: false);
        UiPump.Until(() => failed.IsCompleted);
        Assert.StartsWith("The list was not exported: ", main.Model.Error, StringComparison.Ordinal);

        Export(main, Item(main, "Export List"), "Shown Columns…");
        UiPump.Until(() => main.Model.ExportNote is not null);
        Assert.Null(main.Model.Error);
    }

    [AvaloniaFact]
    public void The_file_starts_with_a_byte_order_mark()
    {
        MainWindow main = Open(new Settings());
        string path = _folder["list.csv"];
        main.PickListTarget = () => Task.FromResult<ListTarget?>(new ListTarget(path, null));

        Task written = main.ExportListAsync(isAllColumns: false);
        UiPump.Until(() => written.IsCompleted);

        Assert.Equal([0xEF, 0xBB, 0xBF, (byte)'P'], File.ReadAllBytes(path).Take(4));
    }

    [AvaloniaFact]
    public void Without_a_folder_the_menu_entry_is_dimmed()
    {
        _main = new MainWindow(Analyzer.CreateDefault(), new Settings(), new MainViewModel(Analyzer.CreateDefault(), roots: []));
        _main.Show();

        Assert.False(Item(_main, "Export List").IsEnabled);
    }

    private MainWindow Open(Settings settings)
    {
        _folder.Copy(Fixtures.Flac("external-16-stereo-l5.flac"), "a.flac");
        _folder.Copy(Fixtures.Mpeg("external-lame-cbr128-joint.mp3"), "b.mp3");
        _main = new MainWindow(Analyzer.CreateDefault(), settings, new MainViewModel(Analyzer.CreateDefault(), roots: []));
        _main.Show();
        _main.Model.Open(FileSource.ForFolder(_folder.Path));
        UiPump.Until(() => !_main.Model.IsRunning && _main.Model.Rows.Count == 2);
        return _main;
    }

    private static NativeMenuItem Item(MainWindow main, string header) =>
        NativeMenu.GetMenu(main)!.Items.OfType<NativeMenuItem>().First(i => i.Header == "File").Menu!.Items.OfType<NativeMenuItem>().First(i => i.Header == header);

    // Chooses the entry with a file to write to, and returns the lines written.
    private string[] Export(MainWindow main, NativeMenuItem export, string entry)
    {
        string path = _folder["list.csv"];
        File.Delete(path);
        main.PickListTarget = () => Task.FromResult<ListTarget?>(new ListTarget(path, null));
        ShowOnlyAudioTests.Click(export.Menu!.Items.OfType<NativeMenuItem>().First(i => i.Header == entry));
        UiPump.Until(() => File.Exists(path));
        string[] lines = File.ReadAllText(path).TrimEnd().Split("\r\n");
        File.Delete(path);
        return lines;
    }
}
