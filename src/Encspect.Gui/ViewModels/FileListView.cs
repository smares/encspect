using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace Encspect.Gui.ViewModels;

// The file list as the grid shows it: the rows that pass the filter, in the order of the column the user sorted by. It is the grid's items source
// and reads as a plain list, for the previous and next files and the count of hidden files. A column sorts by the typed figure behind its text, so
// durations and bitrates sort as numbers, and equal figures keep the files' paths' order, so the order of a sorted list is always the same.
public sealed class FileListView : IList, IEnumerable<FileRow>, INotifyCollectionChanged
{
    // The property each sortable column sorts by, with how it compares two rows.
    private static readonly Dictionary<string, Comparison<FileRow>> Comparisons = new()
    {
        [nameof(FileRow.Name)] = (a, b) => string.Compare(a.Name, b.Name, StringComparison.Ordinal),
        [nameof(FileRow.FormatText)] = (a, b) => string.Compare(a.FormatText, b.FormatText, StringComparison.Ordinal),
        [nameof(FileRow.Codec)] = (a, b) => string.Compare(a.Codec, b.Codec, StringComparison.Ordinal),
        [nameof(FileRow.Duration)] = (a, b) => Nullable.Compare(a.Duration, b.Duration),
        [nameof(FileRow.Bitrate)] = (a, b) => Nullable.Compare(a.Bitrate, b.Bitrate),
        [nameof(FileRow.SampleRate)] = (a, b) => Nullable.Compare(a.SampleRate, b.SampleRate),
        [nameof(FileRow.ChannelMode)] = (a, b) => string.Compare(a.ChannelMode, b.ChannelMode, StringComparison.Ordinal),
        [nameof(FileRow.ChannelLayout)] = (a, b) => string.Compare(a.ChannelLayout, b.ChannelLayout, StringComparison.Ordinal),
        [nameof(FileRow.EncoderText)] = (a, b) => string.Compare(a.EncoderText, b.EncoderText, StringComparison.Ordinal),
        [nameof(FileRow.WriterText)] = (a, b) => string.Compare(a.WriterText, b.WriterText, StringComparison.Ordinal),
        [nameof(FileRow.Tags)] = (a, b) => string.Compare(a.Tags, b.Tags, StringComparison.Ordinal),
        [nameof(FileRow.ProtectionText)] = (a, b) => string.Compare(a.ProtectionText, b.ProtectionText, StringComparison.Ordinal),
        [nameof(FileRow.FindingsRank)] = (a, b) => Nullable.Compare(a.FindingsRank, b.FindingsRank),
    };

    private readonly ObservableCollection<FileRow> _rows;
    private readonly Func<FileRow, bool> _filter;
    private readonly List<FileRow> _shown = [];
    private Comparison<FileRow>? _order;

    public FileListView(ObservableCollection<FileRow> rows, Func<FileRow, bool> filter)
    {
        _rows = rows;
        _filter = filter;
        _rows.CollectionChanged += OnSourceChanged;
    }

    public event NotifyCollectionChangedEventHandler? CollectionChanged;

    // Raised when the sorted column or its direction changes.
    public event Action? SortChanged;

    // True while a refresh moves rows around: the grid's selection says nothing then.
    public bool IsRefreshing { get; private set; }

    // Raised after a refresh, when the model's selected row is the one to select in the grid again.
    public event Action? Refreshed;

    // Raised before a refresh moves the rows, while the grid still has its focus.
    public event Action? Refreshing;

    public int Count => _shown.Count;

    // The column the list is sorted by, as the name of its property, with the direction; null while the files stand in the order they were listed.
    public (string Key, ListSortDirection Direction)? Sort { get; private set; }

    public string? SortKey => Sort?.Key;

    public static bool CanSortBy(string key) => Comparisons.ContainsKey(key);

    public FileRow GetItemAt(int index) => _shown[index];

    public int IndexOf(FileRow row) => _shown.IndexOf(row);

    public bool Contains(FileRow row) => _shown.Contains(row);

    public void SortBy(string key, ListSortDirection direction)
    {
        Comparison<FileRow> by = Comparisons[key];
        Sort = (key, direction);
        _order = (a, b) =>
        {
            int result = direction == ListSortDirection.Ascending ? by(a, b) : by(b, a);
            return result != 0 ? result : string.CompareOrdinal(a.Path, b.Path);
        };
        Rebuild();
        SortChanged?.Invoke();
    }

    public void ClearSort()
    {
        if (Sort is null)
        {
            return;
        }

        Sort = null;
        _order = null;
        Rebuild();
        SortChanged?.Invoke();
    }

    // Looks at the filter again and puts the rows in order again, as the figures a column sorts by arrive after the rows do.
    public void Refresh() => Rebuild();

    // A refresh, a sort and the clearing of one all rebuild the list the same way, so the grid's selection and focus come back the same way.
    private void Rebuild()
    {
        Refreshing?.Invoke();
        IsRefreshing = true;
        try
        {
            Resort();
        }
        finally
        {
            IsRefreshing = false;
        }

        Refreshed?.Invoke();
    }

    // The rows in the order the sort gives, for rows that are not in the list.
    public IEnumerable<FileRow> Order(IEnumerable<FileRow> rows) => _order is { } order ? rows.OrderBy(r => r, Comparer<FileRow>.Create(order)) : rows;

    public IEnumerator<FileRow> GetEnumerator() => _shown.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    bool IList.IsReadOnly => true;

    bool IList.IsFixedSize => false;

    bool ICollection.IsSynchronized => false;

    object ICollection.SyncRoot => this;

    object? IList.this[int index]
    {
        get => _shown[index];
        set => throw new NotSupportedException();
    }

    int IList.IndexOf(object? value) => value is FileRow row ? IndexOf(row) : -1;

    bool IList.Contains(object? value) => value is FileRow row && Contains(row);

    void ICollection.CopyTo(Array array, int index)
    {
        foreach (FileRow row in _shown)
        {
            array.SetValue(row, index++);
        }
    }

    int IList.Add(object? value) => throw new NotSupportedException();

    void IList.Clear() => throw new NotSupportedException();

    void IList.Insert(int index, object? value) => throw new NotSupportedException();

    void IList.Remove(object? value) => throw new NotSupportedException();

    void IList.RemoveAt(int index) => throw new NotSupportedException();

    private void Resort()
    {
        IEnumerable<FileRow> passing = _rows.Where(_filter);
        List<FileRow> now = _order is { } order ? [.. passing.OrderBy(r => r, Comparer<FileRow>.Create(order))] : [.. passing];
        _shown.Clear();
        _shown.AddRange(now);
        CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    private void OnSourceChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e is { Action: NotifyCollectionChangedAction.Add, NewItems: [FileRow row], NewStartingIndex: var index } && index == _rows.Count - 1)
        {
            if (_filter(row))
            {
                int at = _order is { } order ? Position(row, order) : _shown.Count;
                _shown.Insert(at, row);
                CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, row, at));
            }
        }
        else
        {
            Resort();
        }
    }

    // Where a row goes in the sorted rows: after every row that is not greater.
    private int Position(FileRow row, Comparison<FileRow> order)
    {
        int low = 0;
        int high = _shown.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (order(_shown[middle], row) <= 0)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }
}
