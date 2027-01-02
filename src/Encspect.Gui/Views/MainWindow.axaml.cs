using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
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
    private readonly Settings _settings;
    private readonly ColumnSizer _columnSizer;
    private List<ColumnSetting> _columns;
    private readonly NativeMenuItem _sortMenu = Shortcuts.Submenu("Sort by");
    private readonly NativeMenuItem _thenMenu = Shortcuts.Submenu("Then by");

    static MainWindow()
    {
        // Headers are made as the list scrolls and as columns change. Loaded does not bubble, so each is set up as it loads.
        Control.LoadedEvent.AddClassHandler<TableViewColumnHeader>((header, _) => (TopLevel.GetTopLevel(header) as MainWindow)?.SetUp(header));

        // A header belongs to a column, whose header text names the tooltip.
        TableViewColumnHeader.ColumnProperty.Changed.AddClassHandler<TableViewColumnHeader>((header, _) =>
            ToolTip.SetTip(header, ColumnOf(header) is { } column ? FileListColumns.Description(column) : null));
    }

    // For the XAML previewer and loader only.
    public MainWindow()
        : this(Analyzer.CreateDefault(), new Settings())
    {
    }

    // Without a cache, as in tests, every folder is analyzed in full.
    public MainWindow(Analyzer analyzer, Settings settings, MainViewModel? model = null, SummaryCache? cache = null, DecodedCache? decodedCache = null)
    {
        InitializeComponent();
        if (Screens.Primary is { } screen)
        {
            FitToScreen(screen.WorkingArea, screen.Scaling);
        }

        Icon = AppIcon.Window;
        Model = model ?? new MainViewModel(analyzer, cache: cache, decodedCache: decodedCache);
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

        _settings = settings;
        _columnSizer = new ColumnSizer(Files);
        _columns = ColumnLayout.Resolve(settings.FileListColumns);
        FileListColumns.Show(Files, _columnSizer, _columns);
        SaveDraggedWidths();
        Model.FirstRowInView = FirstRowInView;
        Model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.DecodeListedFiles) && Model.DecodeListedFiles)
            {
                AddDecodedColumns();
            }
        };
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
        PickListTarget = PickListTargetAsync;
        NativeMenu.SetMenu(this, CreateMenu());
        Closed += (_, _) =>
        {
            DetailWindows.CloseAll();
            Model.Dispose();
            Model.Cache?.Flush();
            Model.DecodedCache?.Flush();
        };
    }

    // Caps the first size at the screen, which the window then opens centered on.
    internal void FitToScreen(PixelRect workingArea, double scaling) => ScreenFit.CapSize(this, workingArea, scaling);

    public MainViewModel Model { get; }

    public DetailWindows DetailWindows { get; }

    // Where an export of the list goes: the save dialog's choice, or null when it was canceled. Tests replace the dialog, which the headless platform
    // does not have.
    internal Func<Task<ListTarget?>> PickListTarget { get; set; }

    // Asks where to export the list and writes it there, with the shown columns or with all of the catalog. Never throws: what goes wrong shows in the
    // window.
    internal async Task ExportListAsync(bool isAllColumns)
    {
        try
        {
            if (await PickListTarget() is not { } target)
            {
                return;
            }

            IReadOnlyList<SummaryColumn> columns = isAllColumns ? SummaryColumns.All : [.. _columns.Select(c => SummaryColumns.Find(c.Id)!)];
            Model.BeginExport();
            (Action<Stream> write, int files, int withoutFigures) = Model.ExportList(columns);
            if (target.Path is { } path)
            {
                await Task.Run(() => ExportFile.Write(path, write));
            }
            else if (target.File is { } file)
            {
                await using Stream stream = await file.OpenWriteAsync();
                await Task.Run(() => write(stream));
            }

            Model.NoteExport(files, withoutFigures);
        }
        catch (Exception ex) when (UnhandledErrors.IsRecoverable(ex))
        {
            ShowError("The list was not exported", ex);
        }
    }

    private async Task<ListTarget?> PickListTargetAsync()
    {
        if (!StorageProvider.CanSave)
        {
            return null;
        }

        IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = ExportListTitle,
            SuggestedFileName = "file-list.csv",
            DefaultExtension = "csv",
            FileTypeChoices = [new FilePickerFileType("CSV") { Patterns = ["*.csv"], MimeTypes = ["text/csv"], AppleUniformTypeIdentifiers = ["public.comma-separated-values-text"] }],
            ShowOverwritePrompt = true,
        });
        return file is null ? null : new ListTarget(file.TryGetLocalPath(), file);
    }

    // The columns the first use of Decode Listed Files adds, which the user may remove for good.
    private static readonly string[] FirstDecodedColumns = ["verified", "spectral-cutoff", "integrated-loudness", "maximum-true-peak-level"];

    private void AddDecodedColumns()
    {
        if (_settings.AreDecodedColumnsAdded)
        {
            return;
        }

        _settings.AreDecodedColumnsAdded = true;
        var columns = _columns.ToList();
        string[] missing = [.. FirstDecodedColumns.Where(id => columns.All(c => c.Id != id))];
        int after = columns.FindIndex(c => c.Id == "findings");
        columns.InsertRange(after < 0 ? columns.Count : after + 1, missing.Select(id => new ColumnSetting(id)));
        SetColumns(columns);
    }

    // The first row in view, which the decoding of the listed files takes first.
    private int FirstRowInView() =>
        Files.GetRealizedContainers()
            .Where(c => c.Bounds.Bottom > (Files.Scroll?.Offset.Y ?? 0))
            .Select(Files.IndexFromContainer)
            .Where(i => i >= 0)
            .DefaultIfEmpty(0)
            .Min();

    // The question before the files that have figures are decoded again, while it is open.
    internal ConfirmWindow? DecodeAllDialog { get; private set; }

    internal async Task DecodeAllAgainAsync()
    {
        IReadOnlyList<FileRow> rows = Model.ListedWithAudio;
        if (rows.Count == 0 || DecodeAllDialog is not null)
        {
            return;
        }

        try
        {
            DecodeAllDialog = new ConfirmWindow("Decode All Again", $"Decode {Format.Count(rows.Count, "file", "files")} again?", "Decode");
            if (await DecodeAllDialog.ShowDialog<bool>(this))
            {
                Model.DecodeAgain(rows);
            }
        }
        catch (Exception ex) when (UnhandledErrors.IsRecoverable(ex))
        {
            ShowError("The files could not be decoded", ex);
        }
        finally
        {
            DecodeAllDialog = null;
        }
    }

    // The Columns window while it is open.
    internal ColumnsWindow? ColumnsDialog { get; private set; }

    // Shows the columns given, saves them and clears a sort by a column that is gone, since no header would show it.
    internal void SetColumns(IReadOnlyList<ColumnSetting> columns)
    {
        _columns = [.. columns];
        SaveColumns();
        Model.RowsView.KeepSorts(key => _columns.Any(c => c.Id == key));
        FileListColumns.Show(Files, _columnSizer, _columns);
        ListSortColumns();
    }

    internal async Task ShowColumnsWindowAsync()
    {
        if (ColumnsDialog is { } open)
        {
            open.Activate();
            return;
        }

        try
        {
            ColumnsDialog = new ColumnsWindow(new ColumnsViewModel(_columns));
            IReadOnlyList<ColumnSetting>? chosen = await ColumnsDialog.ShowDialog<IReadOnlyList<ColumnSetting>?>(this);
            if (chosen is not null)
            {
                SetColumns(chosen);
            }
        }
        catch (Exception ex) when (UnhandledErrors.IsRecoverable(ex))
        {
            ShowError("The columns window failed", ex);
        }
        finally
        {
            ColumnsDialog = null;
        }
    }

    // Shrinks or widens the shown columns to fill the list, and keeps the widths, but not Name's: it goes on taking the room that is left.
    internal void FitColumns()
    {
        _columnSizer.Fit();
        _columns = [.. Files.Columns.Select(c => FileListColumns.GetId(c)!).Select((id, i) => new ColumnSetting(id, id == ColumnLayout.NameId ? null : Files.Columns[i].Width.Value))];
        SaveColumns();
    }

    private void SaveColumns()
    {
        _settings.FileListColumns = ColumnLayout.Store(_settings.FileListColumns, _columns);
        _settings.Save();
    }

    // A width the user drags on a header is kept.
    private void SaveDraggedWidths() => Files.AddHandler(Thumb.DragCompletedEvent, (_, e) =>
    {
        if (e.Vector.X != 0 && e.Source is Avalonia.Visual visual && visual.FindAncestorOfType<TableViewColumnHeader>(includeSelf: true) is { Column: { } column })
        {
            int at = Files.Columns.IndexOf(column);
            if (at >= 0)
            {
                _columns[at] = _columns[at] with { Width = column.Width.Value };
                SaveColumns();
            }
        }
    }, handledEventsToo: true);

    // The headers have a menu of their own, so a right-click on one does not open the rows'. A header made after a sort shows the sort.
    private void SetUp(TableViewColumnHeader header)
    {
        header.ContextMenu = HeaderMenu(header);
        // The styles pad a header on the left, where its text starts; over figures it ends on the right.
        if (ColumnOf(header) is { } column && FileListColumns.IsFigure(column))
        {
            header.Padding = new Thickness(0, 0, 10, 0);
        }
        else
        {
            header.ClearValue(TemplatedControl.PaddingProperty);
        }

        // Avalonia leaves a header out of what a screen reader walks.
        AutomationProperties.SetAccessibilityView(header, AccessibilityView.Control);
        AutomationProperties.SetControlTypeOverride(header, AutomationControlType.HeaderItem);
        ShowSort(header);
    }

    private ContextMenu HeaderMenu(TableViewColumnHeader header)
    {
        var hide = new MenuItem { Header = "Hide Column" };
        var fit = new MenuItem { Header = "Fit Columns to Window" };
        var columns = new MenuItem { Header = "Columns…" };
        hide.Click += (_, _) =>
        {
            if (ColumnOf(header) is { } column)
            {
                SetColumns([.. _columns.Where(c => c.Id != column.Id)]);
            }
        };
        fit.Click += (_, _) => FitColumns();
        columns.Click += (_, _) => _ = ShowColumnsWindowAsync();
        var menu = new ContextMenu { ItemsSource = new Control[] { hide, fit, new Separator(), columns } };
        menu.Opening += (_, _) => hide.IsEnabled = ColumnOf(header) is { Id: not ColumnLayout.NameId };
        return menu;
    }

    private static SummaryColumn? ColumnOf(TableViewColumnHeader header) =>
        header.Column is { } column && FileListColumns.GetId(column) is { } id ? SummaryColumns.Find(id) : null;

    public void OpenItems(IReadOnlyList<string> paths)
    {
        if (paths.Count > 0)
        {
            Model.Open(FileSource.ForItems(paths));
        }
    }

    internal const string OpenFolderTitle = "Open Folder";
    internal const string OpenFilesTitle = "Open Files";
    internal const string ExportListTitle = "Export List";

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

    // A click on a header sorts by its column, ascending and then descending, a Shift+click adds or turns a second column, and a click with the
    // command key (Ctrl, Cmd on macOS) clears the sort; the headers of the sorted columns show the directions.
    private void SortByClickedHeaders()
    {
        // The second click of a quick pair is a double tap, not a tap: it sorts again like the first.
        void SortByClick(object? sender, TappedEventArgs e)
        {
            if (e.Source is not Avalonia.Visual visual || visual.FindAncestorOfType<TableViewColumnHeader>(includeSelf: true) is not { Column: { } column }
                || visual.FindAncestorOfType<Thumb>(includeSelf: true) is not null || FileListColumns.GetId(column) is not { } key)
            {
                return;
            }

            if (e.KeyModifiers.HasFlag(Shortcuts.Command))
            {
                Model.RowsView.ClearSort();
            }
            else if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                Model.RowsView.ShiftClick(key);
            }
            else
            {
                Model.RowsView.Click(key);
            }
        }

        Files.AddHandler(TappedEvent, SortByClick);
        Files.AddHandler(DoubleTappedEvent, SortByClick);
        Model.RowsView.SortChanged += () =>
        {
            foreach (TableViewColumnHeader header in Files.GetVisualDescendants().OfType<TableViewColumnHeader>())
            {
                ShowSort(header);
            }

            CheckSortItems();
        };
    }

    // The direction each sorted column is sorted in, on its header: as an arrow, and in the header's name for screen readers.
    private void ShowSort(TableViewColumnHeader header)
    {
        (string Key, ListSortDirection Direction)? first = Model.RowsView.Sort;
        (string Key, ListSortDirection Direction)? second = Model.RowsView.SecondSort;
        string? id = header.Column is { } column ? FileListColumns.GetId(column) : null;
        (string Key, ListSortDirection Direction)? sort = id is null ? null : first?.Key == id ? first : second?.Key == id ? second : null;
        header.Classes.Set("ascending", sort?.Direction == ListSortDirection.Ascending);
        header.Classes.Set("descending", sort?.Direction == ListSortDirection.Descending);
        header.Classes.Set("second", sort is not null && sort == second);

        string? name = header.Column?.Header as string;
        if (sort is { } sorted)
        {
            name += sorted.Direction == ListSortDirection.Ascending ? ", sorted ascending" : ", sorted descending";
            name += second is null ? "" : sorted == second ? ", second sort column" : ", first sort column";
        }

        AutomationProperties.SetName(header, name);
    }

    // View, Sort by and Then by: the keyboard's way to sort, as the headers take no focus.
    private void ListSortColumns()
    {
        FileListView list = Model.RowsView;
        List(_sortMenu, () => list.Sort, list.SortBy, "Clear Sort", list.ClearSort);
        List(_thenMenu, () => list.SecondSort, list.ThenBy, "None", list.ClearSecondSort);
        CheckSortItems();

        // One submenu: the shown columns, the direction, and the way out.
        void List(NativeMenuItem menu, Func<(string Key, ListSortDirection Direction)?> sort, Action<string, ListSortDirection> sortBy, string none, Action clear)
        {
            NativeMenuItem Radio(string header, Action action)
            {
                NativeMenuItem item = Shortcuts.Item(this, header, null, () =>
                {
                    action();

                    // The click may have moved the mark by itself; the sort decides where it is.
                    CheckSortItems();
                });
                // Check boxes, not radio items: the menu the window draws makes one group of a submenu's radio items, and the column and the direction
                // are two choices.
                item.ToggleType = MenuItemToggleType.CheckBox;
                return item;
            }

            var items = menu.Menu!.Items;
            items.Clear();
            foreach (ColumnSetting column in _columns)
            {
                NativeMenuItem item = Radio(SummaryColumns.Find(column.Id)!.Name, () =>
                {
                    if (sort()?.Key != column.Id)
                    {
                        sortBy(column.Id, ListSortDirection.Ascending);
                    }
                });
                item.CommandParameter = column.Id;
                items.Add(item);
            }

            items.Add(new NativeMenuItemSeparator());
            foreach (ListSortDirection direction in new[] { ListSortDirection.Ascending, ListSortDirection.Descending })
            {
                NativeMenuItem item = Radio(direction.ToString(), () =>
                {
                    if (sort() is { } current)
                    {
                        sortBy(current.Key, direction);
                    }
                });
                item.CommandParameter = direction;
                items.Add(item);
            }

            items.Add(new NativeMenuItemSeparator());
            items.Add(Shortcuts.Item(this, none, null, clear));
        }
    }

    // Marks the sorted column and its direction in the two submenus, and enables what can be chosen.
    private void CheckSortItems()
    {
        FileListView list = Model.RowsView;
        _thenMenu.IsEnabled = list.Sort is not null;
        Check(_sortMenu, list.Sort, taken: null);
        Check(_thenMenu, list.SecondSort, list.Sort?.Key);

        static void Check(NativeMenuItem menu, (string Key, ListSortDirection Direction)? sort, string? taken)
        {
            foreach (NativeMenuItem item in menu.Menu!.Items.OfType<NativeMenuItem>())
            {
                if (item.CommandParameter is string id)
                {
                    item.IsChecked = sort?.Key == id;
                    item.IsEnabled = id != taken;
                }
                else if (item.CommandParameter is ListSortDirection direction)
                {
                    item.IsChecked = sort?.Direction == direction;
                    item.IsEnabled = sort is not null;
                }
                else if (item.ToggleType == MenuItemToggleType.None && item is not NativeMenuItemSeparator)
                {
                    item.IsEnabled = sort is not null;
                }
            }
        }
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
        NativeMenuItem export = Shortcuts.Submenu(
            "Export List",
            Shortcuts.Item(this, "Shown Columns…", null, () => _ = ExportListAsync(isAllColumns: false)),
            Shortcuts.Item(this, "All Columns…", null, () => _ = ExportListAsync(isAllColumns: true)));
        export.IsEnabled = Model.HasSource;
        Model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.HasSource))
            {
                export.IsEnabled = Model.HasSource;
            }
        };
        file.Menu!.Add(new NativeMenuItemSeparator());
        file.Menu.Add(export);
        file.Menu!.Add(new NativeMenuItemSeparator());
        file.Menu.Add(OperatingSystem.IsMacOS()
            ? Shortcuts.Item(this, "Close Window", Shortcuts.WithCommand(Key.W), Close)
            : Shortcuts.Item(this, "Exit", null, Close));

        var view = Shortcuts.Submenu(
            "View",
            Shortcuts.CheckItem(this, "Include Subfolders", Shortcuts.WithCommand(Key.I), Model, () => Model.IncludeSubfolders, on => Model.IncludeSubfolders = on, () => Model.CanIncludeSubfolders),
            Shortcuts.CheckItem(this, "Show Only Audio", null, Model, () => Model.ShowOnlyAudio, on => Model.ShowOnlyAudio = on),
            Shortcuts.CheckItem(this, "Decode Listed Files", null, Model, () => Model.DecodeListedFiles, on => Model.DecodeListedFiles = on),
            Shortcuts.Item(this, "Refresh", OperatingSystem.IsMacOS() ? Shortcuts.WithCommand(Key.R) : new KeyGesture(Key.F5), Model.Refresh),
            Shortcuts.Item(this, "Stop Analysis", Shortcuts.WithCommand(Key.OemPeriod), Model.Cancel),
            Shortcuts.Item(this, "Decode All Again…", null, () => _ = DecodeAllAgainAsync()));
        view.Menu!.Add(new NativeMenuItemSeparator());
        view.Menu.Add(Shortcuts.Item(this, "Columns…", null, () => _ = ShowColumnsWindowAsync()));
        view.Menu.Add(Shortcuts.Item(this, "Fit Columns to Window", null, FitColumns));
        view.Menu.Add(_sortMenu);
        view.Menu.Add(_thenMenu);
        ListSortColumns();
        if (Model.Cache is not null)
        {
            view.Menu!.Add(new NativeMenuItemSeparator());
            NativeMenuItem clear = Shortcuts.Item(this, "Clear Summary Cache", null, Model.ClearCache);
            clear.ToolTip = "Forgets what is cached about every file, the decoded figures included, and analyzes this folder again.";
            view.Menu.Add(clear);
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

    // The button is Continue after a decoding was stopped.
    private void OnStop(object? sender, RoutedEventArgs e)
    {
        if (Model.CanContinue)
        {
            Model.ContinueDecoding();
        }
        else
        {
            Model.Cancel();
        }
    }

    private void OnOpenSelected(object? sender, RoutedEventArgs e) => OpenSelected(newWindow: false);

    private void OnOpenSelectedInNewWindow(object? sender, RoutedEventArgs e) => OpenSelected(newWindow: true);

    private void OnRowMenuOpening(object? sender, CancelEventArgs e) =>
        DecodeAgainItem.IsEnabled = Model.SelectedRow is { } row && MainViewModel.CanDecode(row);

    private async void OnDecodeAgain(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (Model.SelectedRow is { } row)
            {
                await Model.DecodeAgainAsync(row);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (UnhandledErrors.IsRecoverable(ex))
        {
            ShowError("The file could not be decoded", ex);
        }
    }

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

// Where an export of the file list goes: a local path, or the file the dialog gave.
internal readonly record struct ListTarget(string? Path, IStorageFile? File);
