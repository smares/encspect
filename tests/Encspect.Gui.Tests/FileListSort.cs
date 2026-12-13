using System.ComponentModel;
using Encspect.Gui.ViewModels;
using Encspect.Gui.Views;

namespace Encspect.Gui.Tests;

// Sorts the file list of a model that has no window, as a click on a column header does: the columns are the view's, so they are added first.
internal static class FileListSort
{
    public static void By(MainViewModel model, string property, ListSortDirection direction)
    {
        if (model.RowsView.Source.Columns.Count == 0)
        {
            FileListColumns.AddTo(model.RowsView.Source);
        }

        model.RowsView.SortBy(property, direction);
    }

    public static void Clear(MainViewModel model) => model.RowsView.ClearSort();
}
