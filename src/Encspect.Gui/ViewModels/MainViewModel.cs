using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using System.Threading.Channels;
using Encspect.Core;
using Encspect.Gui.Cache;
using Encspect.Gui.Views;
using Encspect.Host;

namespace Encspect.Gui.ViewModels;

// The main window: the folder tree, and the file list with its background analysis. Files are
// listed lazily and analyzed with bounded parallelism; each row keeps only its summary. With a
// summary cache, each file is looked up there first, which takes a stat and a read of 128 KiB, and
// only files the cache does not hold as they are now are analyzed, their summaries then cached.
// Opening another source, or changing whether subfolders are included, cancels the run before it.
// Listing the same source again keeps the selected file selected once it is listed again; Refresh
// and Clear Summary Cache also mean the open detail windows read their files again.
public sealed class MainViewModel : ObservableObject, IDisposable
{
    // Rows are handed to the UI thread in batches, so a folder of thousands of files does not post
    // thousands of separate updates while it is listed.
    private const int BatchSize = 256;
    private static readonly TimeSpan BatchInterval = TimeSpan.FromMilliseconds(100);

    // A sorted list sorts again as rows fill in, and once more when the run ends, so it does not
    // reshuffle on every batch: at most this often, and never sooner after a sort than four times
    // what that sort took, so a long list that takes long to sort leaves the UI thread free.
    private static readonly TimeSpan SortInterval = TimeSpan.FromMilliseconds(250);
    private const int SortCostFactor = 4;

    private readonly Stopwatch _sinceSort = Stopwatch.StartNew();
    private TimeSpan _sortCost;

    private readonly Analyzer _analyzer;
    private readonly Action<Action> _post;
    private readonly SummaryCache? _cache;
    private readonly DecodedCache? _decodedCache;

    // The files Decode Again decodes at the same time, each on one thread.
    private readonly SemaphoreSlim _decodeSlots;
    private CancellationTokenSource _decodes = new();
    private Run? _run;
    private FileSource? _source;
    private FolderItem? _selectedFolder;
    private FileRow? _selectedRow;
    private bool _includeSubfolders;
    private bool _showOnlyAudio;
    private bool _isRunning;
    private int _total;
    private int _analyzed;
    private bool _isListed;
    private bool _wasCanceled;
    private bool _isSorting;
    private string? _reselectPath;
    private string? _exportNote;
    private string? _error;

    public MainViewModel(Analyzer analyzer, Action<Action>? post = null, int? parallelism = null, IReadOnlyList<FolderItem>? roots = null, SummaryCache? cache = null, DecodedCache? decodedCache = null)
    {
        ArgumentNullException.ThrowIfNull(analyzer);

        _analyzer = analyzer;
        _post = post ?? UiThread.Post;
        _cache = cache;
        _decodedCache = decodedCache;
        Parallelism = parallelism ?? Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
        _decodeSlots = new SemaphoreSlim(Parallelism);
        RowsView = new FileListView(Rows, row => !_showOnlyAudio || !row.HasNoAudio);
        Folders = roots ?? FolderRoots.Create(_post);
    }

    public event EventHandler? SelectedRowChanged;

    public int Parallelism { get; }

    public IReadOnlyList<FolderItem> Folders { get; }

    public ObservableCollection<FileRow> Rows { get; } = [];

    // The rows in the order the list shows them, sorted by the column the user picked.
    public FileListView RowsView { get; }

    public FileSource? Source => _source;

    public SummaryCache? Cache => _cache;

    public DecodedCache? DecodedCache => _decodedCache;

    public string Title => _source?.Title ?? string.Empty;

    public bool HasSource => _source is not null;

    public bool CanIncludeSubfolders => _source is not null;

    public FolderItem? SelectedFolder
    {
        get => _selectedFolder;
        set
        {
            if (Set(ref _selectedFolder, value) && value is { IsPlaceholder: false })
            {
                OpenSource(FileSource.ForFolder(value.Path));
            }
        }
    }

    public FileRow? SelectedRow
    {
        get => _selectedRow;
        set
        {
            // A row chosen while the list fills in wins over the one it was to select again.
            if (value is not null)
            {
                _reselectPath = null;
            }

            if (Set(ref _selectedRow, value) && !_isSorting)
            {
                SelectedRowChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public bool IncludeSubfolders
    {
        get => _includeSubfolders;
        set
        {
            if (Set(ref _includeSubfolders, value) && _source is not null)
            {
                Start(keepSelection: true, isRereading: false);
            }
        }
    }

    // Hides the files in which the analysis found no audio, by what it found and never by the file name. It only filters the view: the files stay analyzed,
    // listed in Rows, counted in Total and held by the summary cache.
    public bool ShowOnlyAudio
    {
        get => _showOnlyAudio;
        set
        {
            if (Set(ref _showOnlyAudio, value))
            {
                RefreshView();
            }
        }
    }

    // How many listed files the list does not show now, so the count and the rows always agree: a file whose analysis found no audio leaves the view at its next
    // refresh (SortAgain, at most every quarter second while the run goes on, and once when it ends), and is counted from then on.
    public int HiddenCount => _showOnlyAudio ? Rows.Count - RowsView.Count : 0;

    public bool HasHidden => HiddenCount > 0;

    // Says how many files the list hides, or nothing when it hides none.
    public string HiddenText => HiddenCount > 0 ? $"{Format.Count(HiddenCount, "file", "files")} without audio hidden" : string.Empty;

    // What the last export of the list left out: rows without figures yet. Cleared when the list is listed again.
    public string? ExportNote
    {
        get => _exportNote;
        private set
        {
            if (Set(ref _exportNote, value))
            {
                Raise(nameof(HasExportNote));
            }
        }
    }

    public bool HasExportNote => _exportNote is not null;

    // An export that starts takes the last one's note and error away.
    public void BeginExport()
    {
        ExportNote = null;
        Error = null;
    }

    // Writes the rows the list shows now, in its order, as CSV with the columns given; a row not analyzed yet has no figures, which the returned
    // count says. What is written is taken here, on the UI thread, so the write can run on another.
    public (Action<Stream> Write, int Files, int WithoutFigures) ExportList(IReadOnlyList<SummaryColumn> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);

        (string Path, ReportSummary? Summary)[] files = [.. RowsView.Select(r => (r.Path, r.Summary?.Summary))];
        return (output =>
        {
            // With the byte order mark, unlike the command line's CSV: without it Excel on Windows reads the file in the system's code page.
            using var writer = new StreamWriter(output, new UTF8Encoding(true), 1 << 16, leaveOpen: true);
            ReportCsvWriter.Write(files, columns, writer);
        }, files.Length, files.Count(f => f.Summary is null));
    }

    public void NoteExport(int files, int withoutFigures) =>
        ExportNote = $"Exported {Format.Count(files, "file", "files")}" + (withoutFigures > 0 ? $", {Counts.Number(withoutFigures)} of them not analyzed yet" : string.Empty);

    public bool IsRunning
    {
        get => _isRunning;
        private set => Set(ref _isRunning, value);
    }

    public int Total => _total;

    public int Analyzed => _analyzed;

    // The progress bar runs over the files listed so far; until the listing ends, more may come.
    public bool IsListed => _isListed;

    public string Status
    {
        get
        {
            if (_source is null)
            {
                return string.Empty;
            }

            string files = Format.Count(_total, "file", "files");
            if (_isRunning)
            {
                return _isListed ? $"Analyzing {_analyzed:N0} of {files}…" : $"Analyzing {_analyzed:N0} of {files} found so far…";
            }

            return _wasCanceled ? $"Stopped after {_analyzed:N0} of {files}" : files;
        }
    }

    // What went wrong that the window should show: a run that failed, or an operation of the
    // window the system refused. Cleared when the list is listed again.
    public string? Error
    {
        get => _error;
        private set
        {
            if (Set(ref _error, value))
            {
                Raise(nameof(HasError));
            }
        }
    }

    public bool HasError => _error is not null;

    // Whether the current listing was asked for to read the files again (Refresh, Clear Summary
    // Cache), rather than to show the same files otherwise (Include Subfolders).
    public bool IsRereading { get; private set; }

    // The task of the current run, which ends once every row it listed is analyzed or the run is
    // canceled; its rows reach the list on the UI thread after that.
    public Task Completion => _run?.Task ?? Task.CompletedTask;

    // Opens a source chosen other than in the folder tree, such as a dropped folder, so the tree
    // no longer marks the folder it showed last, and choosing that folder again opens it.
    public void Open(FileSource source)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (_selectedFolder is not null)
        {
            _selectedFolder = null;
            Raise(nameof(SelectedFolder));
        }

        OpenSource(source);
    }

    public void ShowError(string message)
    {
        ArgumentException.ThrowIfNullOrEmpty(message);
        Error = message;
    }

    // Sorts the list again once rows got the figures it is sorted by, keeping the selected row
    // selected: the list does not move rows whose values change by itself. A list sorted by name
    // needs nothing.
    public void SortAgain()
    {
        // Files whose analysis found no audio leave the view as the filter looks at them again, which takes the same refresh.
        if (!_showOnlyAudio && RowsView.Sort?.Key is null or "name" or "folder" && RowsView.SecondSort?.Key is null or "name" or "folder")
        {
            return;
        }

        RefreshView();
    }

    private void RefreshView()
    {
        var cost = Stopwatch.StartNew();
        FileRow? selected = _selectedRow;
        _isSorting = true;
        try
        {
            RowsView.Refresh();
            SelectedRow = selected is not null && RowsView.Contains(selected) ? selected : null;
        }
        finally
        {
            _isSorting = false;
            _sortCost = cost.Elapsed;
            _sinceSort.Restart();
        }

        RaiseHidden();
    }

    // Lists and analyzes the source again; with a cache, only the files that changed are analyzed.
    public void Refresh()
    {
        if (_source is not null)
        {
            Start(keepSelection: true, isRereading: true);
        }
    }

    // Empties the caches and analyzes the source again from scratch.
    public void ClearCache()
    {
        _run?.Cancellation.Cancel();
        CancelDecodes();
        _cache?.Clear();
        _decodedCache?.Clear();
        Refresh();
    }

    public void Cancel()
    {
        if (_run is { } run && _isRunning)
        {
            run.Cancellation.Cancel();
        }
    }

    // The row delta places after (or before) the given one in the list's order, or null at either
    // end.
    public FileRow? Neighbor(FileRow row, int delta)
    {
        ArgumentNullException.ThrowIfNull(row);

        int index = RowsView.IndexOf(row);
        if (index >= 0)
        {
            int target = index + delta;
            return target >= 0 && target < RowsView.Count ? RowsView.GetItemAt(target) : null;
        }

        // A row the switch hides, which a detail window may still show: it takes the place the list's sort would give it among the rows the list shows, and the
        // neighbor is the shown row before or after that place. Without a sort the list is in the order the files were listed.
        if (Rows.IndexOf(row) < 0)
        {
            return null;
        }

        IEnumerable<FileRow> merged = Rows.Where(r => r == row || !_showOnlyAudio || !r.HasNoAudio);
        List<FileRow> places = [.. RowsView.Order(merged)];
        int place = places.IndexOf(row) + delta;
        return place >= 0 && place < places.Count ? places[place] : null;
    }

    public void Dispose()
    {
        _run?.Cancellation.Cancel();
        _run = null;
        CancelDecodes();
    }

    public static bool CanDecode(FileRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row is { State: FileState.Analyzed, FolderError: null, IsDecoding: false };
    }

    // Decodes the file of a row now and measures it, whether or not its figures are cached. The file is analyzed again first, so the row shows it
    // as it is now; a file that changes while it is read gets no figures.
    public Task DecodeAgainAsync(FileRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!CanDecode(row))
        {
            return Task.CompletedTask;
        }

        string path = row.Path;
        row.ShowDecoding();
        CancellationToken token = _decodes.Token;
        return Task.Run(
            async () =>
            {
                await _decodeSlots.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    DecodeResult result = Decode(path, token);
                    _post(() => Show(path, result, token));
                }
                finally
                {
                    _decodeSlots.Release();
                }
            },
            token);
    }

    private void CancelDecodes()
    {
        _decodes.Cancel();
        _decodes = new CancellationTokenSource();
    }

    // The summary with the decoded figures, or else what the row says instead of them, with the reason.
    private sealed record DecodeResult(FileSummary? Summary, string? Failure = null, string? Reason = null)
    {
        // Puts the figures into their cache; null where there are none or no cache.
        public Action? Keep { get; init; }
    }

    private DecodeResult Decode(string path, CancellationToken token)
    {
        FileFingerprint? before = FileFingerprint.Read(path);
        DateTime started = DateTime.UtcNow;
        FileSummary structure = FileSummary.From(AnalyzeFile(path, new AnalysisOptions { CancellationToken = token }));
        if (structure.Problem is { } problem)
        {
            return new DecodeResult(null, "Not read", problem);
        }

        // The companion files as they are when the decoding starts, which a change during it is told by, as for the file itself.
        FileFingerprint?[] companions = [.. structure.CompanionPaths.Select(FileFingerprint.Read)];
        Core.Report report = AnalyzeFile(path, new AnalysisOptions { CancellationToken = token, Decoding = new DecodeOptions { Measure = new MeasureOptions() } });
        FileSummary decoding = FileSummary.From(report);
        if (decoding.Problem is { } failure)
        {
            return new DecodeResult(null, "Not read", failure);
        }

        if (before is null || FileFingerprint.Read(path) is not { } after || !before.Matches(after)
            || !structure.CompanionPaths.Select(FileFingerprint.Read).Zip(companions).All(p => p.First is { } now ? p.Second is { } then && then.Matches(now) : p.Second is null))
        {
            return new DecodeResult(null, "Changed while it was read");
        }

        ReportSummary with = ReportSummary.From(report);
        DecodedSummary decoded = DecodedSummary.From(report) with
        {
            AddedErrors = Math.Max(0, with.Errors - structure.Summary.Errors),
            AddedWarnings = Math.Max(0, with.Warnings - structure.Summary.Warnings),
            AddedInfos = Math.Max(0, with.Infos - structure.Summary.Infos),
            DecodedAt = DateTime.UtcNow,
            DecodedBy = ReportJsonWriter.ToolVersion,
        };
        _cache?.Put(path, before, structure, started);
        FileSummary dated = Dated(structure, new DateTime(before.LastWriteTicks, DateTimeKind.Utc));
        return new DecodeResult(dated with { Summary = dated.Summary with { Decoded = decoded } })
        {
            // The figures are cached on the UI thread, so none is written after Clear Summary Cache, which cancels there.
            Keep = _decodedCache is null ? null : () => _decodedCache.Put(path, before, decoded, decoding.CompanionPaths, decoding.CompanionLengths),
        };
    }

    // On the UI thread: gives the result to the row that lists the file now, which a refresh since may have replaced.
    private void Show(string path, DecodeResult result, CancellationToken token)
    {
        if (token.IsCancellationRequested)
        {
            return;
        }

        result.Keep?.Invoke();
        if (Rows.FirstOrDefault(r => r.Path == path) is not { } row)
        {
            return;
        }

        if (result.Summary is { } summary)
        {
            row.Apply(summary);
        }
        else
        {
            row.ShowDecodeFailure(result.Failure!, result.Reason);
        }

        SortAgain();
    }

    private void OpenSource(FileSource source)
    {
        _source = source;
        Raise(nameof(Source));
        Raise(nameof(Title));
        Raise(nameof(HasSource));
        Raise(nameof(CanIncludeSubfolders));
        Start(keepSelection: false, isRereading: false);
    }

    private void Start(bool keepSelection, bool isRereading)
    {
        _run?.Cancellation.Cancel();
        IsRereading = isRereading;
        _reselectPath = keepSelection ? _selectedRow?.Path : null;
        SelectedRow = null;
        Rows.Clear();
        _total = 0;
        _analyzed = 0;
        _isListed = false;
        _wasCanceled = false;
        Error = null;
        ExportNote = null;
        if (_source is null)
        {
            _run = null;
            RaiseProgress();
            return;
        }

        var run = new Run();
        _run = run;
        IsRunning = true;
        RaiseProgress();
        IEnumerable<SourceEntry> entries = _source.Enumerate(_includeSubfolders);
        run.Task = Task.Run(() => ExecuteAsync(run, entries));
    }

    // Every way the run ends, also an exception nothing expected, ends with the final post, so the
    // window never stays "running"; an unexpected exception stops the run and shows.
    private async Task ExecuteAsync(Run run, IEnumerable<SourceEntry> entries)
    {
        CancellationToken token = run.Cancellation.Token;
        Exception? failure = null;

        // Two stages: rows are looked up in the cache, which is quick, and the rows it does not
        // hold go on to be analyzed, so cached rows fill in while the first analyses run.
        var lookups = Channel.CreateUnbounded<FileRow>(new UnboundedChannelOptions { SingleWriter = true });
        var analyses = Channel.CreateUnbounded<(FileRow Row, FileFingerprint? Fingerprint)>();
        Task looking = LookAllAsync(run, lookups.Reader, analyses.Writer, token);
        var options = new ParallelOptions { MaxDegreeOfParallelism = Parallelism, CancellationToken = token };
        Task workers = Parallel.ForEachAsync(analyses.Reader.ReadAllAsync(token), options, (item, rowToken) =>
        {
            Analyze(run, item.Row, item.Fingerprint, rowToken);
            return ValueTask.CompletedTask;
        });

        try
        {
            try
            {
                var batch = new List<FileRow>();
                var clock = Stopwatch.StartNew();
                foreach (SourceEntry entry in entries)
                {
                    token.ThrowIfCancellationRequested();
                    var row = new FileRow(entry.Path, entry.DisplayName, entry.FolderError);
                    batch.Add(row);
                    lookups.Writer.TryWrite(row);
                    if (batch.Count >= BatchSize || clock.Elapsed >= BatchInterval)
                    {
                        PostRows(run, batch, isLast: false);
                        batch = [];
                        clock.Restart();
                    }
                }

                PostRows(run, batch, isLast: true);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                failure = ex;
                run.Cancellation.Cancel();
            }
            finally
            {
                lookups.Writer.TryComplete();
            }

            try
            {
                await looking.ConfigureAwait(false);
                await workers.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                failure ??= ex;
            }
        }
        finally
        {
            if (failure is not null)
            {
                run.Cancellation.Cancel();
                ErrorLog.Write("the folder's analysis stopped", failure);
            }

            _post(() => Finish(run, failure));
        }
    }

    private async Task LookAllAsync(Run run, ChannelReader<FileRow> rows, ChannelWriter<(FileRow, FileFingerprint?)> analyses, CancellationToken token)
    {
        try
        {
            var options = new ParallelOptions { MaxDegreeOfParallelism = Parallelism * 2, CancellationToken = token };
            await Parallel.ForEachAsync(rows.ReadAllAsync(token), options, (row, _) =>
            {
                Look(run, row, analyses);
                return ValueTask.CompletedTask;
            }).ConfigureAwait(false);
        }
        finally
        {
            analyses.TryComplete();
        }
    }

    private void Finish(Run run, Exception? failure)
    {
        if (_run != run)
        {
            return;
        }

        _wasCanceled = run.Cancellation.IsCancellationRequested;
        _reselectPath = null;

        // Whatever a worker queued whose drain was not posted (or has not run yet) is applied before
        // the rows still waiting are marked canceled.
        DrainResults(run);
        foreach (FileRow row in Rows)
        {
            row.MarkCanceled();
        }

        if (failure is not null)
        {
            Error = "The analysis stopped: " + failure.Message;
        }

        IsRunning = false;
        SortAgain();
        RaiseProgress();
    }

    private void PostRows(Run run, List<FileRow> batch, bool isLast) => _post(() =>
    {
        if (_run != run)
        {
            return;
        }

        foreach (FileRow row in batch)
        {
            Rows.Add(row);
            row.IsListed = true;
            if (row.State == FileState.Analyzed)
            {
                _analyzed++;
            }

            if (_reselectPath is not null && row.Path == _reselectPath && !(_showOnlyAudio && row.HasNoAudio))
            {
                SelectedRow = row;
            }
        }

        _total += batch.Count;
        _isListed |= isLast;
        if (isLast)
        {
            _reselectPath = null;
        }

        RaiseProgress();
    });

    // A row the cache holds as the file is now fills in from it; any other row goes on to be
    // analyzed, with the fingerprint its summary is to be cached under.
    private void Look(Run run, FileRow row, ChannelWriter<(FileRow, FileFingerprint?)> analyses)
    {
        FileFingerprint? fingerprint = null;
        if ((_cache is not null || _decodedCache is not null) && row.FolderError is null)
        {
            fingerprint = FileFingerprint.Read(row.Path);
            if (fingerprint is not null && _cache?.TryGet(row.Path, fingerprint) is { } summary)
            {
                Apply(run, row, WithDecoded(Dated(summary, new DateTime(fingerprint.LastWriteTicks, DateTimeKind.Utc)), row.Path, fingerprint), isCached: true);
                return;
            }
        }

        analyses.TryWrite((row, fingerprint));
    }

    private void Analyze(Run run, FileRow row, FileFingerprint? fingerprint, CancellationToken token)
    {
        DateTime started = DateTime.UtcNow;

        // Cached figures are asked for by the file as this analysis read it, which may be long after it was looked up.
        FileFingerprint? read = _decodedCache is not null && row.FolderError is null ? FileFingerprint.Read(row.Path) : null;
        Core.Report report;
        if (row.FolderError is { } folderError)
        {
            report = FileReports.UnreadableFolder(row.Path, folderError);
        }
        else
        {
            report = AnalyzeFile(row.Path, new AnalysisOptions { CancellationToken = token });
        }

        FileSummary summary = FileSummary.From(report);

        // A file that could not be read is tried again next time.
        if (fingerprint is not null && summary.Problem is null)
        {
            _cache?.Put(row.Path, fingerprint, summary, started);
        }

        DateTime? modified = summary.Problem is not null ? null
            : fingerprint is not null ? new DateTime(fingerprint.LastWriteTicks, DateTimeKind.Utc)
            : LastWriteTime(row.Path);
        if (read is not null && !(FileFingerprint.Read(row.Path) is { } after && read.Matches(after)))
        {
            read = null;
        }

        Apply(run, row, WithDecoded(Dated(summary, modified), row.Path, read), isCached: false);
    }

    // An unreadable file, or a failure of the host or the system, is a report too, which says so.
    private Core.Report AnalyzeFile(string path, AnalysisOptions options)
    {
        try
        {
            return _analyzer.AnalyzeFile(path, options);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return FileReports.Unreadable(path, ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The host turns a parser's failure into a finding, so this is the host's or the
            // system's (out of memory): the row says so and the run goes on.
            ErrorLog.Write($"analyzing {path}", ex);
            return FileReports.Unreadable(path, "The analysis failed: " + ex.Message);
        }
    }

    // The summary with the figures a decoding of the file as it is now gave, where they are cached.
    private FileSummary WithDecoded(FileSummary summary, string path, FileFingerprint? fingerprint) =>
        fingerprint is not null && _decodedCache?.TryGet(path, fingerprint) is { } decoded
            ? summary with { Summary = summary.Summary with { Decoded = decoded } }
            : summary;

    // The summary with the time the file was last written, which a report does not hold and the cache does not store: it is the fingerprint's.
    private static FileSummary Dated(FileSummary summary, DateTime? modified) => summary with { Summary = summary.Summary with { LastModified = modified } };

    private static DateTime? LastWriteTime(string path)
    {
        try
        {
            return File.GetLastWriteTimeUtc(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // Results reach the UI thread in batches: whatever has come in by the time the UI thread gets
    // to them, so a folder of cached rows fills in with a few updates rather than one per file. A
    // cached row can be done before its batch of rows is listed; it counts as analyzed once it is,
    // so the count never runs ahead of the files listed.
    private void Apply(Run run, FileRow row, FileSummary summary, bool isCached)
    {
        run.Results.Enqueue((row, summary, isCached));
        if (Interlocked.Exchange(ref run.IsApplyPosted, 1) == 1)
        {
            return;
        }

        _post(() =>
        {
            // A full fence, not a plain store: on x86 a store can wait in the store buffer while the
            // dequeue below finds the queue empty, and a worker that enqueued meanwhile would still
            // see the flag set, post nothing and strand its result.
            Interlocked.Exchange(ref run.IsApplyPosted, 0);
            if (_run != run)
            {
                return;
            }

            bool isApplied = DrainResults(run);
            if (isApplied && _sinceSort.Elapsed >= SortInterval && _sinceSort.Elapsed >= SortCostFactor * _sortCost)
            {
                SortAgain();
            }

            RaiseProgress();
        });
    }

    // Applies the results that have come in, on the UI thread.
    private bool DrainResults(Run run)
    {
        bool isApplied = false;
        while (run.Results.TryDequeue(out (FileRow Row, FileSummary Summary, bool IsCached) result))
        {
            result.Row.Apply(result.Summary, result.IsCached);
            if (result.Row.IsListed)
            {
                _analyzed++;
            }

            isApplied = true;
        }

        return isApplied;
    }

    private void RaiseProgress()
    {
        Raise(nameof(Total));
        Raise(nameof(Analyzed));
        Raise(nameof(IsListed));
        Raise(nameof(Status));
        RaiseHidden();
    }

    private void RaiseHidden()
    {
        Raise(nameof(HiddenCount));
        Raise(nameof(HasHidden));
        Raise(nameof(HiddenText));
    }

    private sealed class Run
    {
        public int IsApplyPosted;

        public CancellationTokenSource Cancellation { get; } = new();

        public System.Collections.Concurrent.ConcurrentQueue<(FileRow Row, FileSummary Summary, bool IsCached)> Results { get; } = new();

        public Task Task { get; set; } = Task.CompletedTask;
    }
}
