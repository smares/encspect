using System.Collections.Specialized;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Encspect.Gui.Views;

// Sizes the columns of the file list from the fonts in use. Every column has a fixed pixel width,
// no star column: with one, the grid squeezes the other columns on its own and keeps the total at
// the list's width, which also stops a user from resizing them. Fixed widths let the list scroll
// sideways where the columns do not fit, and let a user drag any column wider or narrower.
// A column's width is its preferred one (the one the user set, where they did), or the room its header text, padding and sort glyph need
// (and where the cells have a least width of their own, that) where that is more, and it never
// goes below that need. The need is measured with the real controls' fonts, so it holds for any
// system font. The fill column (Name) takes the room left in the list, until a user sizes it.
internal sealed class ColumnSizer
{
    private readonly TableView _grid;
    private readonly Dictionary<TableViewColumn, (double Preferred, Func<FontSpec, double> CellMinimum)> _columns = [];
    private readonly HashSet<TableViewColumn> _sized = [];
    private (FontSpec Header, FontSpec Cell)? _applied;
    private TableViewColumn? _fill;
    private double _fillPreferred;
    private double _fillWidth = double.NaN;
    private bool _fillSizedByUser;
    private double _fillViewport = double.NaN;
    private AvaloniaList<TableViewColumn>? _watched;

    public ColumnSizer(TableView grid)
    {
        _grid = grid;
        grid.LayoutUpdated += (_, _) =>
        {
            Apply();
            Fill();
        };
    }

    // Forgets the columns, for a grid that gets a new list of them, and watches that list.
    public void Reset()
    {
        _columns.Clear();
        _sized.Clear();
        _applied = null;
        _fill = null;
        _fillWidth = double.NaN;
        _fillViewport = double.NaN;
        _fillSizedByUser = false;
        if (_watched is not null)
        {
            _watched.CollectionChanged -= OnColumnsChanged;
        }

        _watched = _grid.Columns;
        _watched.CollectionChanged += OnColumnsChanged;
    }

    // Name takes the room again where columns come or go.
    private void OnColumnsChanged(object? sender, NotifyCollectionChangedEventArgs e) => _fillViewport = double.NaN;

    // The widths of the columns that fill the list's width, each shrunk or widened in proportion and none below what its header needs; where the needs
    // together are wider than the list, every column is at its need. Name takes what rounding leaves.
    public void Fit()
    {
        if (_grid.Scroll is not ScrollViewer viewer || _applied is null)
        {
            return;
        }

        List<TableViewColumn> columns = [.. _grid.Columns];
        var widths = columns.ToDictionary(c => c, c => c.Width.IsAbsolute ? c.Width.Value : c.ActualWidth);
        var free = new List<TableViewColumn>(columns);
        double room = viewer.Viewport.Width;
        while (free.Count > 0)
        {
            double scale = room / free.Sum(c => widths[c]);
            TableViewColumn[] tight = [.. free.Where(c => widths[c] * scale < c.MinWidth)];
            if (tight.Length == 0)
            {
                foreach (TableViewColumn column in free)
                {
                    widths[column] = Math.Floor(widths[column] * scale);
                }

                break;
            }

            foreach (TableViewColumn column in tight)
            {
                widths[column] = column.MinWidth;
                room -= column.MinWidth;
                free.Remove(column);
            }
        }

        if (_fill is { } fill && free.Count > 0)
        {
            widths[fill] = Math.Max(fill.MinWidth, widths[fill] + Math.Floor(viewer.Viewport.Width - widths.Values.Sum()));
        }

        foreach ((TableViewColumn column, double width) in widths)
        {
            SetWidth(column, width);
        }

        _fillSizedByUser = true;
    }

    // The font a width is measured in.
    internal readonly record struct FontSpec(FontFamily Family, double Size, FontWeight Weight, FontStyle Style, FontStretch Stretch)
    {
        public double TextWidth(string text)
        {
            var probe = new Avalonia.Controls.TextBlock { Text = text, FontFamily = Family, FontSize = Size, FontWeight = Weight, FontStyle = Style, FontStretch = Stretch };
            probe.Measure(Avalonia.Size.Infinity);
            return probe.DesiredSize.Width;
        }
    }

    public void Add(TableViewColumn column, double preferred, Func<FontSpec, double>? cellMinimum = null) =>
        _columns[column] = (preferred, cellMinimum ?? (_ => 0));

    // The column that takes the room left in the list, never below its preferred width, unless the user has set its width.
    public void AddFill(TableViewColumn column, double preferred, bool isSizedByUser)
    {
        Add(column, preferred);
        _fill = column;
        _fillPreferred = preferred;
        _fillSizedByUser = isSizedByUser;
    }

    private void Apply()
    {
        if (_grid.GetVisualDescendants().OfType<TableViewColumnHeader>().FirstOrDefault(h => h.Content is string && h.GetVisualDescendants().OfType<Avalonia.Controls.TextBlock>().Any()) is not { } sample
            || sample.GetVisualDescendants().OfType<Avalonia.Controls.TextBlock>().First() is not { } label)
        {
            return;
        }

        FontSpec header = Spec(label);
        // Until a row exists there is no cell to take the font from: the cells use the grid's family
        // at the theme's 13 px, and the sizer applies again when the first row arrives.
        FontSpec cell = _grid.GetVisualDescendants().OfType<TableViewCell>().FirstOrDefault() is { } c ? Spec(c) : new FontSpec(_grid.FontFamily, 13, FontWeight.Normal, FontStyle.Normal, FontStretch.Normal);
        if (_applied == (header, cell))
        {
            return;
        }

        // What a header adds around its text (padding, sort glyph, separator, whatever the theme
        // makes them), taken from the realized header. A header measured without a template has
        // none of it, so the live one is measured and then invalidated, so that the next layout pass
        // measures it again (with its column's width where the widths change, otherwise as it was).
        sample.Measure(Avalonia.Size.Infinity);
        double overhead = sample.DesiredSize.Width - label.DesiredSize.Width;
        sample.InvalidateMeasure();
        _applied = (header, cell);
        _fillViewport = double.NaN;
        foreach ((TableViewColumn column, (double preferred, Func<FontSpec, double> cellMinimum)) in _columns)
        {
            double text = column.Header is string name ? header.TextWidth(name) : 0;
            double need = Math.Ceiling(Math.Max(text + overhead, cellMinimum(cell)));
            column.MinWidth = need;

            // A width a user chose stays, unless the font now needs more.
            double width = _sized.Add(column) ? Math.Max(preferred, need) : Math.Max(column.Width.IsAbsolute ? column.Width.Value : 0, need);
            if (!column.Width.IsAbsolute || Math.Abs(column.Width.Value - width) > 0.01)
            {
                SetWidth(column, width);
            }

            if (column == _fill)
            {
                _fillWidth = width;
            }
        }
    }

    // The fill column takes what the other columns leave of the list's width, until a user drags it.
    private void Fill()
    {
        if (_fill is not { } fill || _fillSizedByUser || double.IsNaN(_fillWidth) || !fill.Width.IsAbsolute)
        {
            return;
        }

        if (Math.Abs(fill.Width.Value - _fillWidth) > 0.5)
        {
            _fillSizedByUser = true;
            return;
        }

        // The room is the list's scroll viewer's.
        if (_grid.Scroll as ScrollViewer is not { } viewer)
        {
            return;
        }

        // Only a change of the list's own width (or a re-apply) refills Name: a drag of another
        // column keeps Name as it is, so the dragged edge follows the pointer.
        if (Math.Abs(viewer.Viewport.Width - _fillViewport) < 0.5)
        {
            return;
        }

        _fillViewport = viewer.Viewport.Width;
        double others = _columns.Keys.Where(x => x != fill && _grid.Columns.Contains(x)).Sum(x => x.Width.IsAbsolute ? x.Width.Value : x.ActualWidth);
        double target = Math.Max(Math.Max(_fillPreferred, fill.MinWidth), Math.Floor(viewer.Viewport.Width - others));
        if (Math.Abs(target - fill.Width.Value) > 0.5)
        {
            _fillWidth = target;
            SetWidth(fill, target);
        }
    }

    private static void SetWidth(TableViewColumn column, double width) => column.Width = new GridLength(width);

    private static FontSpec Spec(TemplatedControl control) =>
        new(control.FontFamily, control.FontSize, control.FontWeight, control.FontStyle, control.FontStretch);

    private static FontSpec Spec(Avalonia.Controls.TextBlock text) =>
        new(text.FontFamily, text.FontSize, text.FontWeight, text.FontStyle, text.FontStretch);
}
