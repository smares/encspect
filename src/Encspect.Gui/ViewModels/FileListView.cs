using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;

namespace Encspect.Gui.ViewModels;

// The file list as the grid shows it: the rows that pass the filter, in the order of the column the user sorted by. The grid's source does
// both; this class reads the result back as a plain list, for the previous and next files, the count of hidden files and the selection.
public sealed class FileListView : IList, IEnumerable<FileRow>, INotifyCollectionChanged
{
    private readonly ObservableCollection<FileRow> _rows;
    private readonly ObservableCollection<FileRow> _shown = [];
    private readonly Func<FileRow, bool> _filter;

    // The grid's own filter takes a snapshot that follows the rows added later only where it is asked again, so the rows it shows are kept here, in the order
    // of the rows, and the grid sorts them.
    public FileListView(ObservableCollection<FileRow> rows, Func<FileRow, bool> filter)
    {
        _rows = rows;
        _filter = filter;
        Source = new FlatTreeDataGridSource<FileRow>(_shown);
        _rows.CollectionChanged += OnSourceChanged;
        ((INotifyCollectionChanged)Source.Rows).CollectionChanged += OnRowsChanged;
        Source.Sorted += () => CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    public FlatTreeDataGridSource<FileRow> Source { get; }

    public event NotifyCollectionChangedEventHandler? CollectionChanged;

    public int Count => Source.Rows.Count;

    bool IList.IsReadOnly => true;

    bool IList.IsFixedSize => false;

    bool ICollection.IsSynchronized => false;

    object ICollection.SyncRoot => this;

    object? IList.this[int index]
    {
        get => GetItemAt(index);
        set => throw new NotSupportedException();
    }

    public FileRow GetItemAt(int index) => (FileRow)Source.Rows[index].Model!;

    public int IndexOf(FileRow row)
    {
        IRows rows = Source.Rows;
        for (int i = 0; i < rows.Count; i++)
        {
            if (ReferenceEquals(rows[i].Model, row))
            {
                return i;
            }
        }

        return -1;
    }

    public bool Contains(FileRow row) => IndexOf(row) >= 0;

    // The column the list is sorted by, with its direction; null while the files stand in the order they were listed.
    public (IColumn Column, ListSortDirection Direction)? Sort =>
        Source.Columns.Cast<IColumn>().FirstOrDefault(c => c.SortDirection is not null) is { } column ? (column, column.SortDirection!.Value) : null;

    // The name of the property the sorted column sorts by.
    public string? SortKey => Sort is { Column.Tag: string key } ? key : null;

    // Sorts by the column that sorts by the named property; the columns are the view's, and a list without them cannot be sorted.
    public void SortBy(string key, ListSortDirection direction) =>
        ((ITreeDataGridSource)Source).SortBy(Source.Columns.Cast<IColumn>().First(c => c.Tag is string tag && tag == key), direction);

    public void ClearSort()
    {
        if (Sort is { } sort)
        {
            Source.ClearSort(sort.Column);
        }
    }

    // Looks at the filter again and puts the rows in order again, as the figures a column sorts by arrive after the rows do.
    public void Refresh()
    {
        IsRefreshing = true;
        try
        {
            Reconcile();
            if (Sort is { } sort)
            {
                ((ITreeDataGridSource)Source).SortBy(sort.Column, sort.Direction);
            }
        }
        finally
        {
            IsRefreshing = false;
        }

        Refreshed?.Invoke();
    }

    // True while a refresh moves rows around: the grid's selection, which it keeps by index, says nothing then.
    public bool IsRefreshing { get; private set; }

    // Raised after a refresh, when the model's selected row is the one to select in the grid again.
    public event Action? Refreshed;

    // The rows in the order the sort gives, for rows that are not in the list.
    public IEnumerable<FileRow> Order(IEnumerable<FileRow> rows) =>
        Sort is { Column: ColumnBase<FileRow> column } sort ? rows.OrderBy(r => r, Comparer<FileRow>.Create(column.GetComparison(sort.Direction)!)) : rows;

    public IEnumerator<FileRow> GetEnumerator()
    {
        for (int i = 0; i < Count; i++)
        {
            yield return GetItemAt(i);
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    int IList.IndexOf(object? value) => value is FileRow row ? IndexOf(row) : -1;

    bool IList.Contains(object? value) => value is FileRow row && Contains(row);

    void ICollection.CopyTo(Array array, int index)
    {
        foreach (FileRow row in this)
        {
            array.SetValue(row, index++);
        }
    }

    int IList.Add(object? value) => throw new NotSupportedException();

    void IList.Clear() => throw new NotSupportedException();

    void IList.Insert(int index, object? value) => throw new NotSupportedException();

    void IList.Remove(object? value) => throw new NotSupportedException();

    void IList.RemoveAt(int index) => throw new NotSupportedException();

    // The shown rows stay a subsequence of the rows, so a row that is not at the next place is not shown.
    private void Reconcile()
    {
        int at = 0;
        foreach (FileRow row in _rows)
        {
            bool passes = _filter(row);
            if (at < _shown.Count && ReferenceEquals(_shown[at], row))
            {
                if (passes)
                {
                    at++;
                }
                else
                {
                    _shown.RemoveAt(at);
                }
            }
            else if (passes)
            {
                _shown.Insert(at++, row);
            }
        }

        while (_shown.Count > at)
        {
            _shown.RemoveAt(_shown.Count - 1);
        }
    }

    private void OnSourceChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e is { Action: NotifyCollectionChangedAction.Add, NewItems: [FileRow row], NewStartingIndex: var index } && index == _rows.Count - 1)
        {
            if (_filter(row))
            {
                _shown.Add(row);
            }
        }
        else
        {
            Reconcile();
        }
    }

    private void OnRowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        NotifyCollectionChangedEventArgs forwarded = e switch
        {
            { Action: NotifyCollectionChangedAction.Add, NewItems: [IRow { Model: FileRow row }] } => new(NotifyCollectionChangedAction.Add, row, e.NewStartingIndex),
            _ => new(NotifyCollectionChangedAction.Reset),
        };
        CollectionChanged?.Invoke(this, forwarded);
    }
}
