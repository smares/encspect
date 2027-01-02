using Encspect.Core;
using Encspect.Host;

namespace Encspect.Gui.ViewModels;

public enum FileState
{
    Waiting,
    Analyzed,
    Canceled,
}

// A row as its cells see it; a new one replaces it whenever the row changes.
public sealed class RowContent(FileRow row)
{
    public FileRow Row { get; } = row;
}

// One file in the list. The *Text properties are what columns show; they sort by SortValue.
public sealed class FileRow : ObservableObject
{
    private FileState _state;
    private FileSummary? _summary;

    public FileRow(string path, string name, string? folderError = null)
    {
        Path = path;
        Name = name;
        FolderError = folderError;
        Content = new RowContent(this);
    }

    public string Path { get; }

    public string Name { get; }

    // The folder of the file below the one that was opened; null for a file directly in it.
    public string? Folder => System.IO.Path.GetDirectoryName(Name) is { Length: > 0 } folder ? folder : null;

    // What the cells bind to: a new object whenever the row's figures or state change, so every cell reads them again.
    public RowContent Content { get; private set; }

    public FileSummary? Summary => _summary;

    // Why the folder this row stands for could not be listed; null for a file.
    public string? FolderError { get; }

    // Whether the row has reached the list, which the UI thread sets.
    internal bool IsListed { get; set; }

    public FileState State
    {
        get => _state;
        private set => Set(ref _state, value);
    }

    public string? Format => _summary?.Summary.Format;

    public string FormatText => _state switch
    {
        FileState.Waiting => "…",
        FileState.Canceled => "Not analyzed",
        _ => Format ?? (Problem is not null ? "Not read" : "Unknown"),
    };

    public string? Codec => _summary?.Summary.Codec;

    // The pairing with the correction file, for the codec cell's tooltip; null for a file without one.
    public string? CodecTip => _summary?.Correction;

    public double? Duration => _summary?.Summary.Duration;

    public string? DurationText => Duration is { } seconds ? ViewModels.Format.Duration(seconds) : null;

    public double? Bitrate => _summary?.Summary.AverageBitrate;

    public bool? IsVbr => _summary?.IsVbr;

    public string? BitrateText => Bitrate is { } kbps ? ViewModels.Format.Bitrate(kbps, IsVbr) : null;

    public int? SampleRate => _summary?.Summary.SampleRate;

    public string? SampleRateText => SampleRate is > 0 and var hertz ? ViewModels.Format.SampleRate(hertz) : null;

    public string? ChannelMode => _summary?.Summary.ChannelMode;

    // The first stream's layout by its common name, such as "5.1", or by its speakers where it has
    // none.
    public string? ChannelLayout => _summary?.Summary is { ChannelLayout: { } layout } summary
        ? summary.ChannelLayoutName ?? ChannelLayouts.Speakers(layout)
        : null;

    // The speakers in the stream's channel order, for the cell's tooltip.
    public string? ChannelLayoutTip => _summary?.Summary.ChannelLayout is { } layout ? ChannelLayouts.Speakers(layout) : null;

    // Whether any stream is protected; null for a file without a stream.
    public bool? IsProtected => _summary is { Summary.Streams: > 0 } summary ? summary.Summary.IsProtected : null;

    // "Protected" or nothing, so the column stays empty for the files that matter least.
    public string? ProtectionText => IsProtected == true ? "Protected" : null;

    // The schemes and DRM systems, for the cell's tooltip.
    public string? ProtectionTip => _summary?.Summary is { IsProtected: true } summary
        ? string.Join("; ", summary.ProtectionSchemes.Concat(summary.DrmSystems.Count > 0 ? ["DRM systems: " + string.Join(", ", summary.DrmSystems)] : []))
        : null;

    public string? Encoder => _summary?.Summary.Encoder;

    public Confidence? EncoderConfidence => _summary?.Summary.EncoderConfidence;

    public string? EncoderText => Encoder is { } encoder ? ViewModels.Format.Encoder(encoder, EncoderConfidence) : null;

    public string? Writer => _summary?.Summary.Writer;

    public Confidence? WriterConfidence => _summary?.Summary.WriterConfidence;

    public string? WriterText => Writer is { } writer ? ViewModels.Format.Encoder(writer, WriterConfidence) : null;

    public string? Tags => _summary is { Summary.Tags.Count: > 0 } summary ? string.Join(", ", summary.Summary.Tags) : null;

    public int? Errors => _summary?.Summary.TotalErrors;

    public int? Warnings => _summary?.Summary.TotalWarnings;

    public int? Infos => _summary?.Summary.TotalInfos;

    // Waiting for its turn to be decoded, and being decoded.
    public bool IsQueued { get; private set; }

    public bool IsDecoding { get; private set; }

    // Whether the file changed while it was decoded, which puts it behind the others once.
    internal bool HasChanged { get; set; }

    // What the Verified column says in place of a verdict while the file waits or is decoded ("…"), or why decoding gave none.
    public (string Text, string? Reason)? DecodeNote { get; private set; }

    // Zero shows as nothing, so the counts that matter stand out.
    public string? ErrorsText => Errors is > 0 and var count ? Counts.Number(count) : null;

    public string? WarningsText => Warnings is > 0 and var count ? Counts.Number(count) : null;

    public string? InfosText => Infos is > 0 and var count ? Counts.Number(count) : null;

    // Why the file was not analyzed, as its single error finding says.
    public string? Problem => _summary?.Problem;

    // Whether the analysis ran and found no audio (FileSummary.FoundNoAudio). A file that could not be read, or whose folder could not be listed, is not one: nothing was found out about it.
    internal bool HasNoAudio => _state == FileState.Analyzed && FolderError is null && Problem is null && _summary is { FoundNoAudio: true };

    // What the row sorts by in a column: the catalog's figure or text, except that the file's names come from the row, not the summary, and a row without an
    // answer yet has none.
    public SummaryValue SortValue(SummaryColumn column)
    {
        ArgumentNullException.ThrowIfNull(column);

        return column.Id switch
        {
            "name" => new SummaryValue(Name, null),
            "folder" => new SummaryValue(Folder, null),
            "format" => new SummaryValue(_state == FileState.Analyzed ? FormatText : null, null),
            _ => _summary is { } summary ? column.ValueOf(summary.Summary) : default,
        };
    }

    // Whether the summary came from the summary cache rather than an analysis of the file.
    public bool IsCached { get; private set; }

    public void Apply(FileSummary summary, bool isCached = false)
    {
        ArgumentNullException.ThrowIfNull(summary);

        _summary = summary;
        IsCached = isCached;
        IsQueued = IsDecoding = false;
        DecodeNote = null;
        State = FileState.Analyzed;
        Refresh();
    }

    public void ShowQueued()
    {
        IsQueued = true;
        IsDecoding = false;
        DecodeNote = ("…", "Waiting to be decoded.");
        Refresh();
    }

    // Taken from the queue; it may still wait for a place, which ShowStarted ends.
    public void ShowDecoding()
    {
        IsQueued = false;
        IsDecoding = true;
        DecodeNote = ("…", "Waiting to be decoded.");
        Refresh();
    }

    public void ShowStarted()
    {
        DecodeNote = ("…", "Decoding the audio.");
        Refresh();
    }

    public void ClearDecoding()
    {
        IsQueued = IsDecoding = false;
        DecodeNote = null;
        Refresh();
    }

    // Drops the figures of an earlier decoding, which the file is not, or may not be, what they were made of.
    public void DropDecoded()
    {
        if (_summary is { Summary.Decoded: not null } summary)
        {
            _summary = summary with { Summary = summary.Summary with { Decoded = null } };
            Refresh();
        }
    }

    // Why Decode Again gave no figures. Those of an earlier decoding go with it.
    public void ShowDecodeFailure(string text, string? reason)
    {
        DropDecoded();
        IsQueued = IsDecoding = false;
        DecodeNote = (text, reason);
        Refresh();
    }

    public void MarkCanceled()
    {
        if (_state == FileState.Waiting)
        {
            State = FileState.Canceled;
            Refresh();
        }
    }

    private void Refresh()
    {
        Content = new RowContent(this);
        Raise(nameof(Content));
    }
}
