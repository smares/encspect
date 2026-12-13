using System.Linq.Expressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Selection;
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
        // Headers are made by the grid's template and reused, so their tooltips follow their content.
        TreeDataGridColumnHeader.HeaderProperty.Changed.AddClassHandler<TreeDataGridColumnHeader>((header, _) =>
            ToolTip.SetTip(header, header.Header is string text && ColumnTips.TryGetValue(text, out string? tip) ? tip : null));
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
                int index = Model.RowsView.IndexOf(row);
                if (index >= 0)
                {
                    Files.RowsPresenter?.BringIntoView(index);
                }
            }
        };

        FileListView list = Model.RowsView;
        AddColumns(list.Source, new ColumnSizer(Files, list.Source.Columns));
        SelectRowsLikeTheModel(Files, list.Source.RowSelection!);
        Files.DoubleTapped += (_, e) =>
        {
            if (e.Source is Avalonia.Visual visual && visual.FindAncestorOfType<TreeDataGridRow>() is { Model: FileRow row })
            {
                DetailWindows.Open(row);
            }
        };

        // The grid moves to the next row on Enter; here Enter opens the file.
        Files.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && Model.SelectedRow is { } row)
            {
                DetailWindows.Open(row);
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
    private const double NameWidth = 260;
    private const double SeverityDot = 8;
    private const double CountGap = 4;
    private const double FindingsSpacing = 10;
    private const double FindingsMargin = 10;

    private static void AddColumns(FlatTreeDataGridSource<FileRow> source, ColumnSizer sizer)
    {
        ColumnList<FileRow> columns = source.Columns;
        columns.Add(Column("Name", r => r.Name, nameof(FileRow.Name), (a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase), NameWidth));
        columns.Add(Column("Format", r => r.FormatText, nameof(FileRow.FormatText), (a, b) => string.Compare(a.FormatText, b.FormatText, StringComparison.OrdinalIgnoreCase), 104));
        columns.Add(CellColumn("Codec", () => CodecCell(), nameof(FileRow.Codec), (a, b) => string.Compare(a.Codec, b.Codec, StringComparison.OrdinalIgnoreCase), 128));
        columns.Add(Column("Duration", r => r.DurationText, nameof(FileRow.Duration), (a, b) => Nullable.Compare(a.Duration, b.Duration), 82, numeric: true));
        columns.Add(Column("Bitrate", r => r.BitrateText, nameof(FileRow.Bitrate), (a, b) => Nullable.Compare(a.Bitrate, b.Bitrate), 112, numeric: true));
        columns.Add(Column("Sample Rate", r => r.SampleRateText, nameof(FileRow.SampleRate), (a, b) => Nullable.Compare(a.SampleRate, b.SampleRate), 98, numeric: true));
        columns.Add(Column("Channel Mode", r => r.ChannelMode, nameof(FileRow.ChannelMode), (a, b) => string.Compare(a.ChannelMode, b.ChannelMode, StringComparison.OrdinalIgnoreCase), 110));
        columns.Add(CellColumn("Channel Layout", () => LayoutCell(), nameof(FileRow.ChannelLayout), (a, b) => string.Compare(a.ChannelLayout, b.ChannelLayout, StringComparison.OrdinalIgnoreCase), 110));
        columns.Add(Column("Encoder", r => r.EncoderText, nameof(FileRow.EncoderText), (a, b) => string.Compare(a.EncoderText, b.EncoderText, StringComparison.OrdinalIgnoreCase), 150));
        columns.Add(Column("Written by", r => r.WriterText, nameof(FileRow.WriterText), (a, b) => string.Compare(a.WriterText, b.WriterText, StringComparison.OrdinalIgnoreCase), 150));
        columns.Add(Column("Tags", r => r.Tags, nameof(FileRow.Tags), (a, b) => string.Compare(a.Tags, b.Tags, StringComparison.OrdinalIgnoreCase), 110));
        columns.Add(CellColumn("Protection", () => ProtectionCell(), nameof(FileRow.ProtectionText), (a, b) => string.Compare(a.ProtectionText, b.ProtectionText, StringComparison.OrdinalIgnoreCase), 92));
        columns.Add(CellColumn("Findings", () => FindingsCell(), nameof(FileRow.FindingsRank), (a, b) => Nullable.Compare(a.FindingsRank, b.FindingsRank), 112));

        // The widths above are what the columns start at where their headers fit; see ColumnSizer.
        foreach (ColumnBase<FileRow> column in columns.Cast<ColumnBase<FileRow>>())
        {
            if (column == columns[0])
            {
                sizer.AddFill(column, NameWidth);
            }
            else
            {
                sizer.Add(column, column.Width.Value, column.Header is "Findings" ? FindingsCellWidth : null);
            }
        }
    }

    // The width of the findings cell holding all three counts, each of up to three digits.
    private static double FindingsCellWidth(ColumnSizer.FontSpec font) =>
        2 * FindingsMargin + 3 * (SeverityDot + CountGap + font.TextWidth("999")) + 2 * FindingsSpacing;

    // "Protected", with the scheme and DRM systems as the tooltip.
    private static TextBlock ProtectionCell()
    {
        var text = new TextBlock { Margin = new Avalonia.Thickness(12, 0), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        text.Bind(TextBlock.TextProperty, CompiledBinding.Create<FileRow, string?>(r => r.ProtectionText));
        text.Bind(ToolTip.TipProperty, CompiledBinding.Create<FileRow, string?>(r => r.ProtectionTip));
        return text;
    }

    // Each column shows text and sorts by the typed figure behind it, so durations and bitrates sort as numbers. Equal figures keep the files'
    // names' order, so the order of a sorted list never depends on how the grid sorts.
    private static Comparison<FileRow?> Ordered(Comparison<FileRow> by, bool descending) => (a, b) =>
    {
        int result = descending ? by(b!, a!) : by(a!, b!);
        return result != 0 ? result : string.Compare(a!.Path, b!.Path, StringComparison.Ordinal);
    };

    private static TextColumn<FileRow, string?> Column(string header, Expression<Func<FileRow, string?>> text, string sortBy, Comparison<FileRow> by, double width, bool numeric = false) =>
        new(header, text, new GridLength(width), new TextColumnOptions<FileRow>
        {
            CanUserSortColumn = true,
            CanUserResizeColumn = true,
            CompareAscending = Ordered(by, false),
            CompareDescending = Ordered(by, true),
            TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
            TextAlignment = numeric ? Avalonia.Media.TextAlignment.Right : Avalonia.Media.TextAlignment.Left,
        })
        { Tag = sortBy };

    private static TemplateColumn<FileRow> CellColumn(string header, Func<Control> cell, string sortBy, Comparison<FileRow> by, double width) =>
        new(header, new FuncDataTemplate<FileRow>((_, _) => cell()), null, new GridLength(width), new TemplateColumnOptions<FileRow>
        {
            CanUserSortColumn = true,
            CanUserResizeColumn = true,
            CompareAscending = Ordered(by, false),
            CompareDescending = Ordered(by, true),
        })
        { Tag = sortBy };

    // The grid's selected row and the model's are one: a row the model selects (Previous and Next, keeping the selection through a refresh) is selected in the grid,
    // and a row the user selects is the model's.
    private void SelectRowsLikeTheModel(TreeDataGrid grid, ITreeDataGridRowSelectionModel<FileRow> selection)
    {
        bool copying = false;
        selection.SelectionChanged += (_, _) =>
        {
            if (!copying)
            {
                copying = true;
                try
                {
                    Model.SelectedRow = selection.SelectedItem;
                }
                finally
                {
                    copying = false;
                }
            }
        };
        Model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.SelectedRow) && !copying && !ReferenceEquals(selection.SelectedItem, Model.SelectedRow))
            {
                copying = true;
                try
                {
                    if (Model.SelectedRow is { } row && Model.RowsView.IndexOf(row) is >= 0 and var index)
                {
                    selection.SelectedIndex = new IndexPath(index);
                }
                else
                {
                    selection.Clear();
                }
                }
                finally
                {
                    copying = false;
                }
            }
        };
    }

    // The codec, with the pairing with its correction file as the tooltip.
    private static TextBlock CodecCell()
    {
        var text = new TextBlock { Margin = new Avalonia.Thickness(12, 0), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
        text.Bind(TextBlock.TextProperty, CompiledBinding.Create<FileRow, string?>(r => r.Codec));
        text.Bind(ToolTip.TipProperty, CompiledBinding.Create<FileRow, string?>(r => r.CodecTip));
        return text;
    }

    // The layout's name, with its speakers as the tooltip.
    private static TextBlock LayoutCell()
    {
        var text = new TextBlock { Margin = new Avalonia.Thickness(12, 0), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
        text.Bind(TextBlock.TextProperty, CompiledBinding.Create<FileRow, string?>(r => r.ChannelLayout));
        text.Bind(ToolTip.TipProperty, CompiledBinding.Create<FileRow, string?>(r => r.ChannelLayoutTip));
        return text;
    }

    // The counts of errors, warnings and infos, each after a dot of its severity's color; zero
    // counts are left out.
    private static StackPanel FindingsCell()
    {
        var cell = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = FindingsSpacing, Margin = new Avalonia.Thickness(FindingsMargin, 0), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        cell.Children.Add(Count("error", CompiledBinding.Create<FileRow, string?>(r => r.ErrorsText)));
        cell.Children.Add(Count("warning", CompiledBinding.Create<FileRow, string?>(r => r.WarningsText)));
        cell.Children.Add(Count("info", CompiledBinding.Create<FileRow, string?>(r => r.InfosText)));
        return cell;

        static StackPanel Count(string severity, CompiledBinding text)
        {
            var dot = new Avalonia.Controls.Shapes.Ellipse { Width = SeverityDot, Height = SeverityDot, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
            dot.Classes.Add("severity");
            dot.Classes.Add(severity);
            var label = new TextBlock { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
            label.Bind(TextBlock.TextProperty, text);
            var count = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = CountGap };
            count.Children.Add(dot);
            count.Children.Add(label);
            count.Bind(IsVisibleProperty, new CompiledBinding(text.Path!) { Converter = ObjectConverters.IsNotNull });
            return count;
        }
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
