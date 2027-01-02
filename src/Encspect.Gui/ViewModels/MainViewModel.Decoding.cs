using System.Diagnostics;
using Encspect.Core;
using Encspect.Gui.Cache;
using Encspect.Host;

namespace Encspect.Gui.ViewModels;

// Decoding the listed files (docs/design/file-list-columns.md, "Decoding the listed files"): a queue of rows, decoded in the slots the analysis uses
// too. With Decode Listed Files on, it takes every file that has no figures once the structure of the listed files is analyzed; Decode Again and Decode
// All Again put rows into the same queue, so Stop ends those too. All of its state belongs to the UI thread; only Decode runs elsewhere.
public sealed partial class MainViewModel
{
    // While files are decoded the list sorts again at most this often, so rows do not jump for as long as the run takes.
    private static readonly TimeSpan DecodeSortInterval = TimeSpan.FromSeconds(5);

    // The rows waiting for a slot, and among them those asked for by name, which go first, with the tasks of their callers.
    private readonly HashSet<FileRow> _queued = [];
    private readonly List<FileRow> _asked = [];
    private readonly Dictionary<FileRow, TaskCompletionSource> _requests = [];
    private readonly HashSet<FileRow> _decoding = [];
    private readonly Stopwatch _decodeClock = new();
    private CancellationTokenSource _decodes = new();

    // The slots of the folder opened last.
    private Slots _slots;

    // Whether the Stop that holds files was the one that stopped the analysis, whose figure then says more.
    private bool _isAnalysisStopped;

    private bool _decodeListedFiles;

    // Whether Continue has something to go on with: a run or an analysis that was stopped.
    private bool _isDecodingStopped;

    // The files of the run, and those listed that the last decoding could not read.
    private readonly DecodeRun _files = new();
    private readonly HashSet<FileRow> _notRead = [];

    // The files a folder that went away took out of the run, which Continue leaves out.
    private readonly HashSet<FileRow> _takenOut = [];

    // The seconds of audio done since the clock started, which the time left goes by.
    private double _audioTimed;

    // The message a decoding put into the status bar, which the next run takes away.
    private string? _decodeError;

    // Which row of RowsView is the first in view, which is decoded first; the window sets it.
    public Func<int>? FirstRowInView { get; set; }

    // The time left is a guess only once the run has gone on for this long; the tests do not wait.
    internal TimeSpan TimeLeftAfter { get; set; } = TimeSpan.FromMinutes(1);

    // How one file is decoded; the tests put a decoder in its place that waits for them.
    internal Func<string, CancellationToken, DecodeResult>? DecodeFile { get; set; }

    // Whether the listed files without figures are decoded. Not remembered over a restart. Turning it off stops the run and keeps what it found.
    public bool DecodeListedFiles
    {
        get => _decodeListedFiles;
        set
        {
            if (!Set(ref _decodeListedFiles, value))
            {
                return;
            }

            if (!value)
            {
                StopDecoding();
                _isDecodingStopped = false;
                _files.Clear();
            }
            else if (!IsRunning)
            {
                _isDecodingStopped = false;
                QueueListed();
            }

            RaiseProgress();
        }
    }

    public bool IsDecodingRun => _queued.Count + _decoding.Count > 0;

    // Whether the run was stopped and has files left, which Continue goes on with.
    public bool CanContinue => _isDecodingStopped && !IsRunning && !IsDecodingRun && (_files.Count(DecodeStand.Held) > 0 || Rows.Any(IsNewToRun));

    public bool IsBusy => IsRunning || IsDecodingRun;

    public bool CanStopOrContinue => IsBusy || CanContinue;

    public string StopText => CanContinue ? "Continue" : "Stop";

    // The progress bar runs over the files while they are analyzed, and then over the seconds of audio that are decoded.
    public double ProgressValue => IsRunning ? _analyzed : _files.Seconds(DecodeStand.Done);

    public double ProgressMaximum => IsRunning ? _total : _files.TotalSeconds;

    // The rows of the list that Decode All Again would decode.
    public IReadOnlyList<FileRow> ListedWithAudio => [.. RowsView.Where(r => CanDecode(r) && r.Summary is { CanDecodeAudio: true })];

    public static bool CanDecode(FileRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row is { State: FileState.Analyzed, FolderError: null, IsDecoding: false };
    }

    // Decodes the file of a row and measures it, whether or not its figures are cached, before any other. The task ends when the row has the result, and
    // is canceled with the run.
    public Task DecodeAgainAsync(FileRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!CanDecode(row))
        {
            return Task.CompletedTask;
        }

        if (_requests.TryGetValue(row, out TaskCompletionSource? asked))
        {
            return asked.Task;
        }

        var request = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _requests[row] = request;
        _asked.Add(row);
        Queue([row]);
        return request.Task;
    }

    public void DecodeAgain(IReadOnlyList<FileRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        Queue([.. rows.Where(CanDecode)]);
    }

    public void ContinueDecoding()
    {
        if (!CanContinue)
        {
            return;
        }

        Queue([.. _files.In(DecodeStand.Held), .. Rows.Where(IsNewToRun)]);
        _isDecodingStopped = false;
        RaiseProgress();
    }

    // A file whose audio has a decoder and has not been decoded.
    private static bool NeedsDecoding(FileRow row) =>
        row is { State: FileState.Analyzed, FolderError: null, Problem: null, Summary: { CanDecodeAudio: true, Summary.Decoded: null } };

    // One the run has not had: it is not held, and it was not tried and failed.
    private bool IsNewToRun(FileRow row) => NeedsDecoding(row) && !_files.Contains(row) && !_notRead.Contains(row) && !_takenOut.Contains(row);

    private void QueueListed() => Queue([.. Rows.Where(r => !r.IsDecoding && !r.IsQueued && NeedsDecoding(r))]);

    private void Queue(IReadOnlyList<FileRow> rows)
    {
        if (rows.Count == 0)
        {
            return;
        }

        if (!IsDecodingRun)
        {
            // A run with files still held goes on counting; any other starts over.
            if (_files.Count(DecodeStand.Held) == 0)
            {
                _files.Clear();
            }

            if (Error is not null && Error == _decodeError)
            {
                Error = null;
            }

            _audioTimed = 0;
            _isAnalysisStopped = false;
            _decodeClock.Restart();
        }

        foreach (FileRow row in rows)
        {
            if (!_decoding.Contains(row) && _queued.Add(row))
            {
                row.HasChanged = false;
                _notRead.Remove(row);
                _takenOut.Remove(row);
                row.ShowQueued();
                _files.Set(row, DecodeStand.Active);
            }
        }

        Pump();
        RaiseProgress();
    }

    private void Pump()
    {
        while (_slots.Decoding < Parallelism && Next() is { } row)
        {
            _queued.Remove(row);
            _asked.Remove(row);
            _decoding.Add(row);
            _slots.Decoding++;
            row.ShowDecoding();
            Work(row, _decodes.Token);
        }
    }

    // The next row: one asked for by name; else the first in view without figures, then those below it, then those above, in the list's order. A file that
    // changed while it was decoded comes last.
    private FileRow? Next()
    {
        if (_asked.Count > 0)
        {
            return _asked[0];
        }

        if (_queued.Count == 0)
        {
            return null;
        }

        int count = RowsView.Count;
        int first = Math.Clamp(FirstRowInView?.Invoke() ?? 0, 0, Math.Max(0, count - 1));
        for (int i = 0; i < count; i++)
        {
            if (RowsView.GetItemAt((first + i) % count) is { HasChanged: false } row && _queued.Contains(row))
            {
                return row;
            }
        }

        // Those that changed, and any the list does not show.
        return _queued.FirstOrDefault(r => !r.HasChanged) ?? _queued.First();
    }

    private void Work(FileRow row, CancellationToken token)
    {
        string path = row.Path;
        Slots slots = _slots;
        Func<string, CancellationToken, DecodeResult> decode = DecodeFile ?? Decode;
        _ = Task.Run(
            async () =>
            {
                DecodeResult? result = null;
                Exception? failure = null;
                string? gone = null;
                try
                {
                    await slots.Free.WaitAsync(token).ConfigureAwait(false);
                    _post(() =>
                    {
                        if (!token.IsCancellationRequested)
                        {
                            row.ShowStarted();
                        }
                    });
                    try
                    {
                        try
                        {
                            result = decode(path, token);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
                        {
                            failure = ex;
                            ErrorLog.Write($"decoding {path}", ex);
                        }

                        // A drive that went away would otherwise fail every file of it that is left, one by one.
                        if (failure is not null || result!.Failure == NotRead)
                        {
                            gone = MissingFolder(path);
                        }
                    }
                    finally
                    {
                        slots.Free.Release();
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                }

                _post(() => Done(slots, row, result, failure, gone, token));
            },
            CancellationToken.None);
    }

    // The outermost folder above the file that is not there, or null where its folder is.
    private static string? MissingFolder(string path)
    {
        string? missing = null;
        for (string? folder = Path.GetDirectoryName(path); folder is { Length: > 0 } && !Directory.Exists(folder); folder = Path.GetDirectoryName(folder))
        {
            missing = folder;
        }

        return missing;
    }

    private void Done(Slots slots, FileRow row, DecodeResult? result, Exception? failure, string? gone, CancellationToken token)
    {
        slots.Decoding--;
        if (token.IsCancellationRequested)
        {
            Pump();
            return;
        }

        // Without the folder that was opened nothing is left to read: the files wait, as after Stop.
        if (gone is not null && _source?.Folder is { } opened && IsBelow(opened, gone))
        {
            StopDecoding();
            ShowDecodeError($"The folder {gone} cannot be reached");
            RaiseProgress();
            return;
        }

        _decoding.Remove(row);
        if (failure is null)
        {
            result!.Keep?.Invoke();
        }

        if (result?.Summary is { } summary)
        {
            row.Apply(summary);
        }
        else if (result is { HasChanged: true } && !row.HasChanged)
        {
            // Once more, after the others.
            row.HasChanged = true;
            row.DropDecoded();
            row.ShowQueued();
            _queued.Add(row);
            Pump();
            RaiseProgress();
            return;
        }
        else
        {
            row.ShowDecodeFailure(failure is null ? result!.Failure! : NotRead, failure is null ? result!.Reason : failure.Message);
            if (failure is not null || result!.Failure == NotRead)
            {
                _notRead.Add(row);
            }
        }

        _audioTimed += _files.Set(row, DecodeStand.Done);
        End(row);
        if (failure is not null)
        {
            ShowDecodeError($"{row.Name} could not be decoded: {failure.Message}");
        }

        if (gone is not null)
        {
            TakeOut(gone);
            ShowDecodeError($"The folder {gone} cannot be reached");
        }

        Pump();
        if (!IsDecodingRun || _sinceSort.Elapsed >= DecodeSortInterval)
        {
            SortAgain();
        }

        RaiseProgress();
    }

    private void ShowDecodeError(string message) => Error = _decodeError = message;

    // Takes the files below a folder that is not there out of the run; those being decoded end by themselves.
    private void TakeOut(string folder)
    {
        foreach (FileRow row in _queued.Concat(_files.In(DecodeStand.Held)).Where(r => IsBelow(r.Path, folder)).ToList())
        {
            _takenOut.Add(row);
            _queued.Remove(row);
            _asked.Remove(row);
            _files.Remove(row);
            row.ClearDecoding();
            End(row);
        }
    }

    // Whether the path is the folder or lies below it.
    private static bool IsBelow(string path, string folder)
    {
        string opened = Path.TrimEndingDirectorySeparator(folder);
        return path.StartsWith(opened, StringComparison.Ordinal) && (path.Length == opened.Length || Path.EndsInDirectorySeparator(opened) || path[opened.Length] == Path.DirectorySeparatorChar);
    }

    // Ends the task of a caller that asked for the row, which by now says how it ended.
    private void End(FileRow row)
    {
        if (_requests.Remove(row, out TaskCompletionSource? request))
        {
            request.TrySetResult();
        }
    }

    // Gives up the files in progress and those waiting, which Continue takes up again with Decode Listed Files on; what is done is kept.
    private void StopDecoding()
    {
        if (!IsDecodingRun)
        {
            return;
        }

        _decodes.Cancel();
        _decodes = new CancellationTokenSource();
        foreach (FileRow row in _queued.Concat(_decoding))
        {
            row.ClearDecoding();
            if (_decodeListedFiles)
            {
                _files.Set(row, DecodeStand.Held);
            }
            else
            {
                _files.Remove(row);
            }
        }

        foreach (TaskCompletionSource request in _requests.Values)
        {
            request.TrySetCanceled();
        }

        _requests.Clear();
        _asked.Clear();
        _queued.Clear();
        _decoding.Clear();
        _isDecodingStopped = _decodeListedFiles;
        SortAgain();
    }

    private string DecodingStatus()
    {
        string status = $"Decoding {_files.Count(DecodeStand.Done):N0} of {Format.Count(_files.Total, "file", "files")}";
        if (_decodeClock.Elapsed < TimeLeftAfter || _audioTimed <= 0)
        {
            return status + "…";
        }

        return $"{status}, {TimeLeft(_decodeClock.Elapsed * (_files.Seconds(DecodeStand.Active) / _audioTimed))}";
    }

    internal static string TimeLeft(TimeSpan left) => left.TotalMinutes switch
    {
        < 1 => "less than a minute left",
        < 90 => $"about {Format.Count((int)Math.Round(left.TotalMinutes), "minute", "minutes")} left",
        _ => $"about {Format.Count((int)Math.Round(left.TotalHours), "hour", "hours")} left",
    };

    internal const string NotRead = "Not read";

    // The places that analyses and decodings share, Parallelism of them. Each opened folder has its own, so a read that never returns
    // holds up only the folder it was opened with.
    private sealed class Slots(int count)
    {
        public SemaphoreSlim Free { get; } = new(count);

        // The decodings started and not yet over, those of a run since stopped included.
        public int Decoding { get; set; }
    }

    // The summary with the decoded figures, or else what the row says instead of them, with the reason.
    internal sealed record DecodeResult(FileSummary? Summary, string? Failure = null, string? Reason = null, bool HasChanged = false)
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
            return new DecodeResult(null, NotRead, problem);
        }

        // The companion files as they are when the decoding starts, which a change during it is told by, as for the file itself.
        FileFingerprint?[] companions = [.. structure.CompanionPaths.Select(FileFingerprint.Read)];
        Core.Report report = AnalyzeFile(path, new AnalysisOptions { CancellationToken = token, Decoding = new DecodeOptions { Measure = new MeasureOptions() } });
        FileSummary decoding = FileSummary.From(report);
        if (decoding.Problem is { } failure)
        {
            return new DecodeResult(null, NotRead, failure);
        }

        if (before is null || FileFingerprint.Read(path) is not { } after || !before.Matches(after)
            || !structure.CompanionPaths.Select(FileFingerprint.Read).Zip(companions).All(p => p.First is { } now ? p.Second is { } then && then.Matches(now) : p.Second is null))
        {
            return new DecodeResult(null, "Changed while it was read", HasChanged: true);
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
            // The companions are read here; the entry is put in on the UI thread, so none is written after Clear Summary Cache, which cancels there.
            Keep = _decodedCache?.Prepare(path, before, decoded, decoding.CompanionPaths, decoding.CompanionLengths),
        };
    }
}
