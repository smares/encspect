using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Encspect.Gui.Cache;
using Encspect.Gui.ViewModels;
using Encspect.Host;

namespace Encspect.Gui.Views;

public partial class MainWindow : Window
{
    // What each column of the file list shows, as the tooltip of its header.
    internal static readonly IReadOnlyDictionary<string, string> ColumnTips = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Name"] = "The file's name.",
        ["Format"] = "The format the analysis found in the file's bytes, whatever its extension says.",
        ["Codec"] = "How the first audio stream is coded, such as MPEG-1 Layer III.",
        ["Duration"] = "The playing time of all the file's audio streams together.",
        ["Bitrate"] = "The average bitrate of the audio, weighted by duration: VBR where the frames use more than one bitrate, CBR where they all use the same.",
        ["Sample Rate"] = "Samples per second in each channel of the first stream.",
        ["Channel Mode"] = "How the first stream's channels are coded, as its format names it, such as joint stereo or dual channel in MPEG audio, or parametric stereo in HE-AAC v2.",
        ["Channel Layout"] = "Which speakers the first stream's channels feed, by the layout's common name such as stereo or 5.1; the cell's tooltip lists the speakers in the stream's channel order. Discrete channels feed no speaker of their own, such as the two programs of dual channel.",
        ["Encoder"] = "Which program encoded the file, and how sure the analysis is: high when the encoder wrote its name, low when only its habits match.",
        ["Written by"] = "Which software wrote the file around the audio, such as the muxer or the container writer, and how sure the analysis is. It need not be the encoder: a remuxed file keeps the encoder of its audio.",
        ["Tags"] = "The metadata tags the file holds, such as ID3v2 or APEv2.",
        ["Protection"] = "Protected where a stream is encrypted or covered by a protection scheme such as Common Encryption or Windows Media DRM; the cell's tooltip names the scheme and the DRM systems. The analyzer reads no encrypted frames.",
        ["Findings"] = "Problems and notes found, by severity: errors, warnings and infos.",
    };

    static MainWindow()
    {
        // A header belongs to a column, whose header text names the tooltip.
        TableViewColumnHeader.ColumnProperty.Changed.AddClassHandler<TableViewColumnHeader>((header, _) =>
            ToolTip.SetTip(header, header.Column?.Header is string text && ColumnTips.TryGetValue(text, out string? tip) ? tip : null));
    }

    // For the XAML previewer and loader only.
    public MainWindow()
        : this(Analyzer.CreateDefault(), new Settings())
    {
    }

    // Without a cache, as in tests, every folder is analyzed in full.
    public MainWindow(Analyzer analyzer, Settings settings, MainViewModel? model = null, SummaryCache? cache = null)
    {
        InitializeComponent();
        if (Screens.Primary is { } screen)
        {
            FitToScreen(screen.WorkingArea, screen.Scaling);
        }

        Icon = AppIcon.Window;
        Model = model ?? new MainViewModel(analyzer, cache: cache);
        DataContext = Model;
        DetailWindows = new DetailWindows(this, Model, analyzer, settings);
        WindowList.Register(this);

        // The grid does not scroll to a row selected from elsewhere, such as Previous and Next.
        Model.SelectedRowChanged += (_, _) =>
        {
            if (Model.SelectedRow is { } row)
            {
                if (Model.RowsView.Contains(row))
                {
                    Files.ScrollIntoView(row);
                }
            }
        };

        FileListColumns.AddTo(Files, new ColumnSizer(Files));
        SelectRowsLikeTheModel();
        SortByClickedHeaders();
        KeepHeadersOverTheirColumns();
        Files.DoubleTapped += (_, e) =>
        {
            if (e.Source is Avalonia.Visual visual && visual.FindAncestorOfType<TableViewRow>() is { DataContext: FileRow row })
            {
                DetailWindows.Open(row);
            }
        };

        // Enter opens the file; Page Up and Page Down move the selection by a page, which the list itself only scrolls.
        Files.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && Model.SelectedRow is { } row)
            {
                DetailWindows.Open(row);
                e.Handled = true;
            }
            else if (e.Key is Key.PageUp or Key.PageDown && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
            {
                MoveByPage(e.Key == Key.PageDown ? 1 : -1);
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);

        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        NativeMenu.SetMenu(this, CreateMenu());
        Closed += (_, _) =>
        {
            DetailWindows.CloseAll();
            Model.Dispose();
            Model.Cache?.Flush();
        };
    }

    // Caps the first size at the screen, which the window then opens centered on.
    internal void FitToScreen(PixelRect workingArea, double scaling) => ScreenFit.CapSize(this, workingArea, scaling);

    public MainViewModel Model { get; }

    public DetailWindows DetailWindows { get; }

    public void OpenItems(IReadOnlyList<string> paths)
    {
        if (paths.Count > 0)
        {
            Model.Open(FileSource.ForItems(paths));
        }
    }

    internal const string OpenFolderTitle = "Open Folder";
    internal const string OpenFilesTitle = "Open Files";

    // The grid's selected row and the model's are one: a row the model selects (Previous and Next, keeping the selection through a refresh) is selected in the grid,
    // and a row the user selects is the model's. A refresh empties the grid's selection while it moves the rows, which says nothing, so it is ignored.
    private void SelectRowsLikeTheModel()
    {
        bool copying = false;
        bool listHadFocus = false;
        Files.SelectionChanged += (_, _) =>
        {
            if (!copying && !Model.RowsView.IsRefreshing)
            {
                copying = true;
                try
                {
                    Model.SelectedRow = Files.SelectedItem as FileRow;
                }
                finally
                {
                    copying = false;
                }
            }
        };
        void Show()
        {
            if (copying || ReferenceEquals(Files.SelectedItem, Model.SelectedRow))
            {
                return;
            }

            copying = true;
            try
            {
                Files.SelectedItem = Model.SelectedRow is { } row && Model.RowsView.Contains(row) ? row : null;
            }
            finally
            {
                copying = false;
            }
        }

        Model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.SelectedRow))
            {
                Show();
            }
        };
        Model.RowsView.Refreshing += () => listHadFocus = Files.IsKeyboardFocusWithin;
        Model.RowsView.Refreshed += () =>
        {
            Show();
            // The grid makes new rows for a refreshed list, and the one that had the focus goes: the keyboard stays in the list, and never moves in from another control.
            if (listHadFocus && !Files.IsKeyboardFocusWithin && Files.SelectedItem is { } selected)
            {
                Files.UpdateLayout();
                (Files.ContainerFromItem(selected) as Control)?.Focus();
            }

            listHadFocus = false;
        };
    }

    // The headers' presenter arranges them by the rows' horizontal offset but listens for it before Fluent 2's template has given the grid its scroll
    // viewer (Avalonia 12.2.1), so it never re-arranges when the list scrolls sideways: it is told to, at each scroll.
    private void KeepHeadersOverTheirColumns()
    {
        ScrollViewer? watched = null;
        Files.LayoutUpdated += (_, _) =>
        {
            if (Files.Scroll is not ScrollViewer rows || ReferenceEquals(rows, watched))
            {
                return;
            }

            watched = rows;
            rows.ScrollChanged += (_, _) => Files.GetVisualDescendants().OfType<TableViewColumnHeadersPresenter>().FirstOrDefault()?.InvalidateArrange();
        };
    }

    // A click on a header sorts by its column, ascending and then descending, and a click with the command key (Ctrl, Cmd on macOS) clears the sort; the clicked header shows the direction.
    private void SortByClickedHeaders()
    {
        // The second click of a quick pair is a double tap, not a tap: it sorts again like the first.
        void SortByClick(object? sender, TappedEventArgs e)
        {
            if (e.Source is not Avalonia.Visual visual || visual.FindAncestorOfType<TableViewColumnHeader>(includeSelf: true) is not { Column: { } column }
                || visual.FindAncestorOfType<Thumb>(includeSelf: true) is not null || FileListColumns.GetSortKey(column) is not { } key || !FileListView.CanSortBy(key))
            {
                return;
            }

            if (e.KeyModifiers.HasFlag(Shortcuts.Command))
            {
                Model.RowsView.ClearSort();
            }
            else
            {
                Model.RowsView.SortBy(key, Model.RowsView.Sort is { } sort && sort.Key == key && sort.Direction == System.ComponentModel.ListSortDirection.Ascending ? System.ComponentModel.ListSortDirection.Descending : System.ComponentModel.ListSortDirection.Ascending);
            }
        }

        Files.AddHandler(TappedEvent, SortByClick);
        Files.AddHandler(DoubleTappedEvent, SortByClick);
        void Show()
        {
            foreach (TableViewColumnHeader header in Files.GetVisualDescendants().OfType<TableViewColumnHeader>())
            {
                ShowSort(header);
            }
        }

        void ShowSort(TableViewColumnHeader header)
        {
            (string Key, System.ComponentModel.ListSortDirection Direction)? sort = Model.RowsView.Sort;
            bool mine = sort is { } s && header.Column is { } c && FileListColumns.GetSortKey(c) == s.Key;
            header.Classes.Set("ascending", mine && sort!.Value.Direction == System.ComponentModel.ListSortDirection.Ascending);
            header.Classes.Set("descending", mine && sort!.Value.Direction == System.ComponentModel.ListSortDirection.Descending);
        }

        Model.RowsView.SortChanged += Show;
        // A header made after the sort (the grid realizes them as it scrolls) shows the sort when it gets its column.
        Files.AddHandler(Control.LoadedEvent, (_, e) =>
        {
            if (e.Source is TableViewColumnHeader header)
            {
                ShowSort(header);
            }
        });
    }

    // Moves the selection by the rows that fit in the list's view, as the list's own Page Down only scrolls.
    private void MoveByPage(int direction)
    {
        int count = Model.RowsView.Count;
        if (count == 0)
        {
            return;
        }

        TableViewRow? first = Files.GetVisualDescendants().OfType<TableViewRow>().FirstOrDefault();
        double viewport = (Files.Scroll as ScrollViewer)?.Viewport.Height ?? 0;
        int page = first is { Bounds.Height: > 0 } ? Math.Max(1, (int)(viewport / first.Bounds.Height) - 1) : 1;
        int from = Files.SelectedItem is FileRow row ? Model.RowsView.IndexOf(row) : -1;
        int target = Math.Clamp(from < 0 ? (direction > 0 ? page - 1 : 0) : from + direction * page, 0, count - 1);
        FileRow chosen = Model.RowsView.GetItemAt(target);
        Files.SelectedItem = chosen;
        Files.ScrollIntoView(chosen);
        // The keyboard stays in the list: the row that had the focus may have scrolled away.
        Files.UpdateLayout();
        (Files.ContainerFromItem(chosen) as Control)?.Focus();
    }

    private NativeMenu CreateMenu()
    {
        var file = Shortcuts.Submenu(
            "File",
            Shortcuts.Item(this, "Open Folder…", Shortcuts.WithCommand(Key.O), () => _ = OpenFolderAsync()),
            Shortcuts.Item(this, "Open Files…", Shortcuts.WithCommand(Key.O, KeyModifiers.Shift), () => _ = OpenFilesAsync()),
            new NativeMenuItemSeparator(),
            Shortcuts.Item(this, "Open Selected File", null, () => OpenSelected(newWindow: false)),
            Shortcuts.Item(this, "Open Selected File in New Window", Shortcuts.WithCommand(Key.Enter), () => OpenSelected(newWindow: true)));
        file.Menu!.Add(new NativeMenuItemSeparator());
        file.Menu.Add(OperatingSystem.IsMacOS()
            ? Shortcuts.Item(this, "Close Window", Shortcuts.WithCommand(Key.W), Close)
            : Shortcuts.Item(this, "Exit", null, Close));

        var view = Shortcuts.Submenu(
            "View",
            Shortcuts.CheckItem(this, "Include Subfolders", Shortcuts.WithCommand(Key.I), Model, () => Model.IncludeSubfolders, on => Model.IncludeSubfolders = on, () => Model.CanIncludeSubfolders),
            Shortcuts.CheckItem(this, "Show Only Audio", null, Model, () => Model.ShowOnlyAudio, on => Model.ShowOnlyAudio = on),
            Shortcuts.Item(this, "Refresh", OperatingSystem.IsMacOS() ? Shortcuts.WithCommand(Key.R) : new KeyGesture(Key.F5), Model.Refresh),
            Shortcuts.Item(this, "Stop Analysis", Shortcuts.WithCommand(Key.OemPeriod), Model.Cancel));
        if (Model.Cache is not null)
        {
            view.Menu!.Add(new NativeMenuItemSeparator());
            view.Menu.Add(Shortcuts.Item(this, "Clear Summary Cache", null, Model.ClearCache));
        }
        var menu = new NativeMenu { file, view };
        if (OperatingSystem.IsMacOS())
        {
            menu.Add(Shortcuts.WindowMenu(this));
        }
        else
        {
            menu.Add(Shortcuts.Submenu("Help", Shortcuts.Item(this, "About Encspect", null, () => AboutWindow.ShowFor(this))));
        }

        return menu;
    }

    private void OpenSelected(bool newWindow)
    {
        if (Model.SelectedRow is not { } row)
        {
            return;
        }

        if (newWindow)
        {
            DetailWindows.OpenNew(row);
        }
        else
        {
            DetailWindows.Open(row);
        }
    }

    private async Task OpenFolderAsync()
    {
        try
        {
            IReadOnlyList<IStorageFolder> folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = OpenFolderTitle, AllowMultiple = false });
            if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
            {
                Model.Open(FileSource.ForFolder(path));
            }
        }
        catch (Exception ex) when (UnhandledErrors.IsRecoverable(ex))
        {
            ShowError("The folder dialog failed", ex);
        }
    }

    private async Task OpenFilesAsync()
    {
        try
        {
            IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = OpenFilesTitle, AllowMultiple = true });
            OpenItems(files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList());
        }
        catch (Exception ex) when (UnhandledErrors.IsRecoverable(ex))
        {
            ShowError("The file dialog failed", ex);
        }
    }

    private void ShowError(string what, Exception exception)
    {
        ErrorLog.Write(what, exception);
        Model.ShowError($"{what}: {exception.Message}");
    }

    private void OnStop(object? sender, RoutedEventArgs e) => Model.Cancel();

    private void OnOpenSelected(object? sender, RoutedEventArgs e) => OpenSelected(newWindow: false);

    private void OnOpenSelectedInNewWindow(object? sender, RoutedEventArgs e) => OpenSelected(newWindow: true);

    private async void OnCopyPath(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (Model.SelectedRow is { } row && Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(row.Path);
            }
        }
        catch (Exception ex) when (UnhandledErrors.IsRecoverable(ex))
        {
            ShowError("The path was not copied", ex);
        }
    }

    private void OnDragOver(object? sender, DragEventArgs e) =>
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;

    private void OnDrop(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.TryGetFiles() is { } items)
        {
            OpenItems(items.Select(i => i.TryGetLocalPath()).OfType<string>().ToList());
            e.Handled = true;
        }
    }
}
