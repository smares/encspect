using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Encspect.Host;

namespace Encspect.Gui.ViewModels;

// The file list as the grid shows it: the rows that pass the filter, in the order of the column the user sorted by and, among equal values, of a second one. It is the grid's items source
// and reads as a plain list, for the previous and next files and the count of hidden files. A column sorts by the typed figure behind its text, so
// durations and bitrates sort as numbers, and rows equal in every sorted column keep the files' paths' order, so the order of a sorted list is always the same.
public sealed class FileListView : IList, IEnumerable<FileRow>, INotifyCollectionChanged
{
    private readonly ObservableCollection<FileRow> _rows;
    private readonly Func<FileRow, bool> _filter;
    private readonly List<FileRow> _shown = [];
    private SummaryColumn? _column;
    private SummaryColumn? _secondColumn;

    public FileListView(ObservableCollection<FileRow> rows, Func<FileRow, bool> filter)
    {
        _rows = rows;
        _filter = filter;
        _rows.CollectionChanged += OnSourceChanged;
    }

    public event NotifyCollectionChangedEventHandler? CollectionChanged;

    // Raised when a sorted column or its direction changes.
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

    // The column that orders the rows equal in the first one; never set without a first, and never the same column.
    public (string Key, ListSortDirection Direction)? SecondSort { get; private set; }

    public FileRow GetItemAt(int index) => _shown[index];

    public int IndexOf(FileRow row) => _shown.IndexOf(row);

    public bool Contains(FileRow row) => _shown.Contains(row);

    // Sorts by the column with the ID, by its figure or text; empty cells last in both directions, and equal values in the order of the files' paths.
    // A second column stays only while the first stays the same one.
    public void SortBy(string key, ListSortDirection direction) =>
        Set((key, direction), Sort?.Key == key ? SecondSort : null);

    // Orders the rows equal in the sorted column by a second one, which needs a sorted column other than it.
    public void ThenBy(string key, ListSortDirection direction) => Set(Sort, (key, direction));

    public void ClearSecondSort() => Set(Sort, null);

    public void ClearSort() => Set(null, null);

    // A click on a column's header: that column alone, ascending, or turned around where it already led the sort.
    public void Click(string key) => Set((key, Turned(Sort, key)), null);

    // A Shift+click: the column becomes the second one, or turns around where it is the first or the second one already.
    public void ShiftClick(string key)
    {
        if (Sort is not { } first)
        {
            Click(key);
        }
        else if (first.Key == key)
        {
            SortBy(key, Turned(first, key));
        }
        else
        {
            ThenBy(key, Turned(SecondSort, key));
        }
    }

    // Drops the sorted columns that are no longer shown, since no header would show them; a second column left alone leads the sort.
    public void KeepSorts(Func<string, bool> isShown)
    {
        (string Key, ListSortDirection Direction)? first = Sort is { } f && isShown(f.Key) ? f : null;
        (string Key, ListSortDirection Direction)? second = SecondSort is { } s && isShown(s.Key) ? s : null;
        Set(first ?? second, first is null ? null : second);
    }

    private static ListSortDirection Turned((string Key, ListSortDirection Direction)? sort, string key) =>
        sort == (key, ListSortDirection.Ascending) ? ListSortDirection.Descending : ListSortDirection.Ascending;

    private void Set((string Key, ListSortDirection Direction)? first, (string Key, ListSortDirection Direction)? second)
    {
        if (Sort == first && SecondSort == second)
        {
            return;
        }

        if (second is { } s && (first is null || first.Value.Key == s.Key))
        {
            throw new InvalidOperationException("A second sort column needs another column before it.");
        }

        _column = Column(first?.Key);
        _secondColumn = Column(second?.Key);
        Sort = first;
        SecondSort = second;
        Rebuild();
        SortChanged?.Invoke();
    }

    private static SummaryColumn? Column(string? key) =>
        key is null ? null : SummaryColumns.Find(key) ?? throw new ArgumentException($"There is no column \"{key}\".", nameof(key));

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

    // The rows in sorted order, each row's values made once.
    private IEnumerable<FileRow> Sorted(IEnumerable<FileRow> rows)
    {
        (FileRow Row, SummaryValue First, SummaryValue Second)[] keyed = [.. rows.Select(r => (r, r.SortValue(_column!), SecondValue(r)))];
        Array.Sort(keyed, (a, b) => Compare((a.Row, a.First, a.Second), (b.Row, b.First, b.Second)));
        return keyed.Select(k => k.Row);
    }

    private SummaryValue SecondValue(FileRow row) => _secondColumn is { } column ? row.SortValue(column) : default;

    // Where a row goes in the sorted rows: after every row that is not greater.
    private int Position(FileRow row)
    {
        (FileRow, SummaryValue, SummaryValue) added = (row, row.SortValue(_column!), SecondValue(row));
        int low = 0;
        int high = _shown.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            FileRow other = _shown[middle];
            if (Compare((other, other.SortValue(_column!), SecondValue(other)), added) <= 0)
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

    private int Compare((FileRow Row, SummaryValue First, SummaryValue Second) a, (FileRow Row, SummaryValue First, SummaryValue Second) b)
    {
        int result = Compare(a.First, b.First, Sort!.Value.Direction);
        if (result == 0 && SecondSort is { } second)
        {
            result = Compare(a.Second, b.Second, second.Direction);
        }

        return result != 0 ? result : string.CompareOrdinal(a.Row.Path, b.Row.Path);
    }

    // A row without a value comes after every row with one, whatever the direction, and one that says there is none (SummaryValue.SortsLast) just
    // before those.
    private static int Compare(SummaryValue x, SummaryValue y, ListSortDirection direction)
    {
        int placeX = Place(x);
        int placeY = Place(y);
        if (placeX != placeY)
        {
            return placeX.CompareTo(placeY);
        }

        if (placeX != 0)
        {
            return 0;
        }

        static int Place(SummaryValue value) => value.Number is null && value.Text is null ? 2 : value.SortsLast ? 1 : 0;

        int result = x.Number is { } first && y.Number is { } second ? first.CompareTo(second) : CompareText(x.Text, y.Text);
        return direction == ListSortDirection.Descending ? -result : result;
    }

    // Without regard to case, then by character code.
    private static int CompareText(string? a, string? b)
    {
        int result = string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
        return result != 0 ? result : string.CompareOrdinal(a, b);
    }
}
