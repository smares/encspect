using System.ComponentModel;
using Encspect.Gui.ViewModels;

namespace Encspect.Gui.Tests;

// Sorts the file list of a model that has no window, as a click on a column header does.
internal static class FileListSort
{
    public static void By(MainViewModel model, string property, ListSortDirection direction)
    {
        model.RowsView.SortBy(property, direction);
    }

    public static void Clear(MainViewModel model) => model.RowsView.ClearSort();
}
