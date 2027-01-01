using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Encspect.Gui.ViewModels;
using Encspect.Host;

namespace Encspect.Gui.Views;

// The modal window that chooses and orders the file list's columns. It closes with the columns chosen on OK, and with nothing otherwise, so the list behind
// changes only on OK.
public partial class ColumnsWindow : Window
{
    // For the XAML previewer and loader only.
    public ColumnsWindow()
        : this(new ColumnsViewModel(ColumnLayout.Default))
    {
    }

    public ColumnsWindow(ColumnsViewModel model)
    {
        InitializeComponent();
        Icon = AppIcon.Window;
        Model = model;
        DataContext = model;

        AvailableList.SelectionChanged += (_, _) => Describe(AvailableList);
        ShownList.SelectionChanged += (_, _) => Describe(ShownList);
        AddButton.Click += (_, _) => Add();
        RemoveButton.Click += (_, _) => Remove();
        UpButton.Click += (_, _) => Move(-1);
        DownButton.Click += (_, _) => Move(1);
        ResetButton.Click += (_, _) =>
        {
            Model.Reset();
            SelectAt(AvailableList, 0);
        };
        OkButton.Click += (_, _) => Close(Model.Result);
        CancelButton.Click += (_, _) => Close(null);
        AvailableList.DoubleTapped += (_, e) => DoubleTappedOn(e, Add);
        ShownList.DoubleTapped += (_, e) => DoubleTappedOn(e, Remove);
        AvailableList.AddHandler(KeyDownEvent, OnAvailableKey, RoutingStrategies.Tunnel);
        ShownList.AddHandler(KeyDownEvent, OnShownKey, RoutingStrategies.Tunnel);
        Model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ColumnsViewModel.Find))
            {
                SelectAt(AvailableList, 0);
            }
        };
        // No shown column is selected, so that Add puts a column at the end until one is.
        Opened += (_, _) =>
        {
            SelectAt(AvailableList, 0);
            Describe(AvailableList);
            FindBox.Focus();
        };
    }

    public ColumnsViewModel Model { get; }

    private static ColumnEntry? Selected(ListBox list) => list.SelectedItem as ColumnEntry;

    private void Add()
    {
        if (Selected(AvailableList) is not { Id: { } id })
        {
            return;
        }

        int at = AvailableList.SelectedIndex;
        Model.Add(id, Selected(ShownList)?.Id);
        Select(ShownList, id);
        SelectAt(AvailableList, at);
        if (AvailableList.SelectedItem is null)
        {
            // The last match of Find is added.
            FindBox.Focus();
            return;
        }

        Focus(AvailableList);
    }

    private void Remove()
    {
        if (Selected(ShownList) is not { Id: { } id } || !ColumnsViewModel.CanRemove(id))
        {
            return;
        }

        int at = ShownList.SelectedIndex;
        Model.Remove(id);
        SelectAt(ShownList, at);
        Focus(ShownList);
    }

    private void Move(int delta)
    {
        if (Selected(ShownList) is not { Id: { } id })
        {
            return;
        }

        Model.Move(id, delta);
        Select(ShownList, id);
        Focus(ShownList);
    }

    private void OnAvailableKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.None)
        {
            Add();
            e.Handled = true;
        }
    }

    private void OnShownKey(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Space or Key.Delete && e.KeyModifiers == KeyModifiers.None)
        {
            Remove();
            e.Handled = true;
        }
        else if (e.Key is Key.Up or Key.Down && e.KeyModifiers == KeyModifiers.Alt)
        {
            Move(e.Key == Key.Up ? -1 : 1);
            e.Handled = true;
        }
    }

    // A double-click on an entry, not on the list's empty area or its scroll bar.
    private static void DoubleTappedOn(TappedEventArgs e, Action action)
    {
        if (e.Source is Avalonia.Visual visual && visual.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null)
        {
            action();
        }
    }

    private void Describe(ListBox list)
    {
        DescriptionText.Text = Selected(list) is { Id: { } id } && SummaryColumns.Find(id) is { } column ? column.Name + ": " + FileListColumns.Description(column) : null;

        AddButton.IsEnabled = Selected(AvailableList) is { Id: not null };
        RemoveButton.IsEnabled = Selected(ShownList) is { Id: { } shown } && ColumnsViewModel.CanRemove(shown);
        UpButton.IsEnabled = ShownList.SelectedIndex > 0;
        DownButton.IsEnabled = ShownList.SelectedIndex >= 0 && ShownList.SelectedIndex < Model.Shown.Count - 1;
    }

    private void Select(ListBox list, string id) =>
        list.SelectedItem = list.Items.OfType<ColumnEntry>().FirstOrDefault(c => c.Id == id);

    // Selects the first column at or after the place, or the last before it: where the entry that was there went.
    private static void SelectAt(ListBox list, int at)
    {
        List<ColumnEntry> entries = [.. list.Items.OfType<ColumnEntry>()];
        ColumnEntry? chosen = entries.Skip(Math.Max(0, at)).FirstOrDefault(c => !c.IsHeading) ?? entries.LastOrDefault(c => !c.IsHeading);
        list.SelectedItem = chosen;
    }

    // The keyboard stays in the list after a change, on the selected entry.
    private void Focus(ListBox list)
    {
        Describe(list);
        if (list.SelectedItem is { } selected)
        {
            list.ScrollIntoView(selected);
            list.UpdateLayout();
            (list.ContainerFromItem(selected) as Control)?.Focus(NavigationMethod.Directional);
        }
    }
}
