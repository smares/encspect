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

    public FileListView(ObservableCollection<FileRow> rows, Func<FileRow, bool> filter)
    {
        _rows = rows;
        Source = new FlatTreeDataGridSource<FileRow>(rows);
        Source.Filter(filter);
        ((INotifyCollectionChanged)Source.Rows).CollectionChanged += OnRowsChanged;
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
        Source.RefreshFilter();
        if (Sort is { } sort)
        {
            ((ITreeDataGridSource)Source).SortBy(sort.Column, sort.Direction);
        }
    }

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
