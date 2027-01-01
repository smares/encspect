using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Encspect.Host;

namespace Encspect.Gui.ViewModels;

// The file list as the grid shows it: the rows that pass the filter, in the order of the column the user sorted by. It is the grid's items source
// and reads as a plain list, for the previous and next files and the count of hidden files. A column sorts by the typed figure behind its text, so
// durations and bitrates sort as numbers, and equal figures keep the files' paths' order, so the order of a sorted list is always the same.
public sealed class FileListView : IList, IEnumerable<FileRow>, INotifyCollectionChanged
{
    private readonly ObservableCollection<FileRow> _rows;
    private readonly Func<FileRow, bool> _filter;
    private readonly List<FileRow> _shown = [];
    private SummaryColumn? _column;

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

    // The column the list is sorted by, as its ID, with the direction; null while the files stand in the order they were listed.
    public (string Key, ListSortDirection Direction)? Sort { get; private set; }

    public string? SortKey => Sort?.Key;

    public FileRow GetItemAt(int index) => _shown[index];

    public int IndexOf(FileRow row) => _shown.IndexOf(row);

    public bool Contains(FileRow row) => _shown.Contains(row);

    // Sorts by the column with the ID, by its figure or text; empty cells last in both directions, and equal values in the order of the files' paths.
    public void SortBy(string key, ListSortDirection direction)
    {
        _column = SummaryColumns.Find(key) ?? throw new ArgumentException($"There is no column \"{key}\".", nameof(key));
        Sort = (key, direction);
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
        _column = null;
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
    public IEnumerable<FileRow> Order(IEnumerable<FileRow> rows) => Sort is null ? rows : Sorted(rows);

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
        List<FileRow> now = Sort is null ? [.. passing] : [.. Sorted(passing)];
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
                int at = Sort is null ? _shown.Count : Position(row);
                _shown.Insert(at, row);
                CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, row, at));
            }
        }
        else
        {
            Resort();
        }
    }

    // The rows in sorted order, each row's value made once.
    private IEnumerable<FileRow> Sorted(IEnumerable<FileRow> rows)
    {
        (FileRow Row, SummaryValue Value)[] keyed = [.. rows.Select(r => (r, r.SortValue(_column!)))];
        Array.Sort(keyed, (a, b) => Compare(a.Row, a.Value, b.Row, b.Value));
        return keyed.Select(k => k.Row);
    }

    // Where a row goes in the sorted rows: after every row that is not greater.
    private int Position(FileRow row)
    {
        SummaryValue value = row.SortValue(_column!);
        int low = 0;
        int high = _shown.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (Compare(_shown[middle], _shown[middle].SortValue(_column!), row, value) <= 0)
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

    // A row without a value comes after every row with one, whatever the direction; ties, and rows without a value, are in the order of their paths.
    private int Compare(FileRow a, SummaryValue x, FileRow b, SummaryValue y)
    {
        bool hasX = x.Number is not null || x.Text is not null;
        bool hasY = y.Number is not null || y.Text is not null;
        if (hasX != hasY)
        {
            return hasX ? -1 : 1;
        }

        int result = 0;
        if (hasX)
        {
            result = x.Number is { } first && y.Number is { } second ? first.CompareTo(second) : CompareText(x.Text, y.Text);
            if (Sort!.Value.Direction == ListSortDirection.Descending)
            {
                result = -result;
            }
        }

        return result != 0 ? result : string.CompareOrdinal(a.Path, b.Path);
    }

    // Without regard to case, then by character code.
    private static int CompareText(string? a, string? b)
    {
        int result = string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
        return result != 0 ? result : string.CompareOrdinal(a, b);
    }
}
