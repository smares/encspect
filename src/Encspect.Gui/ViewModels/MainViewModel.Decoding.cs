using System.Diagnostics;
using Encspect.Core;
using Encspect.Gui.Cache;
using Encspect.Host;

namespace Encspect.Gui.ViewModels;

// Decoding the listed files (docs/design/file-list-columns.md, "Decoding the listed files"): a queue of rows, at most Parallelism of them decoded at a
// time. With Decode Listed Files on, it takes every file that has no figures once the structure of the listed files is analyzed; Decode Again and Decode
// All Again put rows into the same queue, so Stop ends those too. All of its state belongs to the UI thread; only Decode runs elsewhere.
public sealed partial class MainViewModel
{
    // While files are decoded the list sorts again at most this often, so rows do not jump for as long as the run takes.
    private static readonly TimeSpan DecodeSortInterval = TimeSpan.FromSeconds(5);

    // The time left is a guess only once the run has gone on for this long.
    private static readonly TimeSpan TimeLeftAfter = TimeSpan.FromMinutes(1);

    // The rows waiting for a slot, and among them those asked for by name, which go first, with the tasks of their callers.
    private readonly HashSet<FileRow> _queued = [];
    private readonly List<FileRow> _asked = [];
    private readonly Dictionary<FileRow, TaskCompletionSource> _requests = [];
    private readonly HashSet<FileRow> _decoding = [];
    private readonly Stopwatch _decodeClock = new();
    private CancellationTokenSource _decodes = new();

    // The workers still running, those of a run since stopped included, which end soon.
    private int _workers;
    private bool _decodeListedFiles;
    private bool _isDecodingStopped;
    private int _decodeDone;

    // The files of the run that was stopped, done and left.
    private int _decodeTotal;
    private int _decodeNotRead;

    // The seconds of audio of the run and those done, and those done since the clock started.
    private double _audio;
    private double _audioDone;
    private double _audioTimed;

    // Which row of RowsView is the first in view, which is decoded first; the window sets it.
    public Func<int>? FirstRowInView { get; set; }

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
            }
            else if (!IsRunning)
            {
                QueueListed();
            }

            RaiseProgress();
        }
    }

    public bool IsDecodingRun => _queued.Count + _decoding.Count > 0;

    // Whether the run was stopped and has files left, which Continue goes on with.
    public bool CanContinue => _isDecodingStopped && !IsRunning && !IsDecodingRun && Rows.Any(NeedsDecoding);

    public bool IsBusy => IsRunning || IsDecodingRun;

    public bool CanStopOrContinue => IsBusy || CanContinue;

    public string StopText => CanContinue ? "Continue" : "Stop";

    // The progress bar runs over the files while they are analyzed, and then over the seconds of audio that are decoded.
    public double ProgressValue => IsRunning ? _analyzed : _audioDone;

    public double ProgressMaximum => IsRunning ? _total : _audio;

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
        if (CanContinue)
        {
            QueueListed();
        }
    }

    // A file whose audio has a decoder and has not been decoded.
    private static bool NeedsDecoding(FileRow row) =>
        row is { State: FileState.Analyzed, FolderError: null, Problem: null, Summary: { CanDecodeAudio: true, Summary.Decoded: null } };

    private void QueueListed() => Queue([.. Rows.Where(r => !r.IsDecoding && !r.IsQueued && NeedsDecoding(r))]);

    private void Queue(IReadOnlyList<FileRow> rows)
    {
        if (rows.Count == 0)
        {
            return;
        }

        bool isResumed = _isDecodingStopped;
        if (!IsDecodingRun)
        {
            // A run that was stopped goes on counting; any other starts over.
            if (!isResumed)
            {
                _decodeDone = 0;
                _audio = _audioDone = 0;
            }

            _decodeNotRead = 0;
            _audioTimed = 0;
            _decodeClock.Restart();
        }

        foreach (FileRow row in rows)
        {
            if (_queued.Add(row))
            {
                // A file that failed before the run was stopped is counted anew.
                if (isResumed && row.DecodeNote is not null)
                {
                    _decodeDone--;
                    _audio -= Seconds(row);
                    _audioDone -= Seconds(row);
                }

                row.HasChanged = false;
                row.ShowQueued();
                _audio += Seconds(row);
            }
        }

        _isDecodingStopped = false;
        Pump();
        RaiseProgress();
    }

    // A file without a duration still counts for something, so the bar moves.
    private static double Seconds(FileRow row) => Math.Max(1, row.Duration ?? 0);

    private void Pump()
    {
        while (_workers < Parallelism && Next() is { } row)
        {
            _queued.Remove(row);
            _asked.Remove(row);
            _decoding.Add(row);
            _workers++;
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
        Func<string, CancellationToken, DecodeResult> decode = DecodeFile ?? Decode;
        _ = Task.Run(() =>
        {
            DecodeResult? result = null;
            Exception? failure = null;
            try
            {
                result = decode(path, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                failure = ex;
                ErrorLog.Write($"decoding {path}", ex);
            }

            _post(() => Done(row, result, failure, token));
        }, CancellationToken.None);
    }

    private void Done(FileRow row, DecodeResult? result, Exception? failure, CancellationToken token)
    {
        _workers--;
        if (token.IsCancellationRequested)
        {
            Pump();
            return;
        }

        _decoding.Remove(row);
        if (failure is not null)
        {
            row.ClearDecoding();
            End(row, failure);
            StopDecoding();
            Error = "Decoding stopped: " + failure.Message;
            RaiseProgress();
            return;
        }

        result!.Keep?.Invoke();
        if (result.Summary is { } summary)
        {
            row.Apply(summary);
        }
        else if (result.HasChanged && !row.HasChanged)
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
            row.ShowDecodeFailure(result.Failure!, result.Reason);
        }

        _decodeDone++;
        _audioDone += Seconds(row);
        _audioTimed += Seconds(row);
        End(row, failure: null);

        if (result.Failure == NotRead)
        {
            _decodeNotRead++;

            // A drive that went away would otherwise fail every file that is left, one by one.
            if ((_source?.Folder ?? Path.GetDirectoryName(row.Path)) is { Length: > 0 } folder && !Directory.Exists(folder))
            {
                StopDecoding();
                Error = "The folder cannot be reached";
                RaiseProgress();
                return;
            }
        }

        Pump();
        if (!IsDecodingRun || _sinceSort.Elapsed >= DecodeSortInterval)
        {
            SortAgain();
        }

        RaiseProgress();
    }

    // Ends the task of a caller that asked for the row.
    private void End(FileRow row, Exception? failure)
    {
        if (!_requests.Remove(row, out TaskCompletionSource? request))
        {
            return;
        }

        if (failure is null)
        {
            request.TrySetResult();
        }
        else
        {
            request.TrySetException(failure);
        }
    }

    // Gives up the files in progress and drops those waiting; what is done is kept.
    private void StopDecoding()
    {
        if (!IsDecodingRun)
        {
            return;
        }

        _decodeTotal = _decodeDone + _queued.Count + _decoding.Count;
        _decodes.Cancel();
        _decodes = new CancellationTokenSource();
        foreach (FileRow row in _queued.Concat(_decoding))
        {
            row.ClearDecoding();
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
        string files = Format.Count(_decodeDone + _queued.Count + _decoding.Count, "file", "files");
        string status = $"Decoding {_decodeDone:N0} of {files}";
        if (_decodeClock.Elapsed < TimeLeftAfter || _audioTimed <= 0)
        {
            return status + "…";
        }

        return $"{status}, {TimeLeft(_decodeClock.Elapsed * ((_audio - _audioDone) / _audioTimed))}";
    }

    internal static string TimeLeft(TimeSpan left) => left.TotalMinutes switch
    {
        < 1 => "less than a minute left",
        < 90 => $"about {Format.Count((int)Math.Round(left.TotalMinutes), "minute", "minutes")} left",
        _ => $"about {Format.Count((int)Math.Round(left.TotalHours), "hour", "hours")} left",
    };

    internal const string NotRead = "Not read";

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
            // The figures are cached on the UI thread, so none is written after Clear Summary Cache, which cancels there.
            Keep = _decodedCache is null ? null : () => _decodedCache.Put(path, before, decoded, decoding.CompanionPaths, decoding.CompanionLengths),
        };
    }
}
