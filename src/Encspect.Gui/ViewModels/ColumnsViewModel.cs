using System.Collections.ObjectModel;
using Encspect.Host;

namespace Encspect.Gui.ViewModels;

// An entry of one of the two lists of the Columns window: a column, or the heading of a group (Id null), which cannot be selected.
public sealed record ColumnEntry(string? Id, string Name, string AutomationName)
{
    public bool IsHeading => Id is null;
}

// The Columns window's draft of the shown columns, changed only there until OK.
public sealed class ColumnsViewModel : ObservableObject
{
    private readonly List<ColumnSetting> _draft;
    private string _find = string.Empty;
    private string _announcement = string.Empty;

    public ColumnsViewModel(IReadOnlyList<ColumnSetting> shown)
    {
        ArgumentNullException.ThrowIfNull(shown);

        _draft = [.. shown];
        Rebuild();
    }

    // The columns not shown, by group and then by name, those whose name holds the text of Find.
    public ObservableCollection<ColumnEntry> Available { get; } = [];

    // The shown columns in the list's order.
    public ObservableCollection<ColumnEntry> Shown { get; } = [];

    // What the draft holds, widths included, for OK.
    public IReadOnlyList<ColumnSetting> Result => [.. _draft];

    public string Find
    {
        get => _find;
        set
        {
            if (value == _find)
            {
                return;
            }

            // Raised after the list holds the matches, so that a view can select one.
            _find = value;
            Rebuild();
            Raise(nameof(Find));
        }
    }

    // What the last command did, which a screen reader reads out.
    public string Announcement
    {
        get => _announcement;
        private set => Set(ref _announcement, value);
    }

    public static string GroupName(SummaryGroup group) => group switch
    {
        SummaryGroup.File => "File",
        SummaryGroup.Stream => "Stream",
        SummaryGroup.Software => "Software",
        SummaryGroup.Findings => "Findings",
        SummaryGroup.Stated => "Stated",
        SummaryGroup.TagContents => "Tag Contents",
        SummaryGroup.DecodedAudio => "Decoded Audio",
        _ => throw new ArgumentOutOfRangeException(nameof(group)),
    };

    public static bool CanRemove(string id) => id != ColumnLayout.NameId;

    // Puts the column after the shown one given, or at the end without one.
    public void Add(string id, string? after)
    {
        if (_draft.Any(c => c.Id == id))
        {
            return;
        }

        int at = after is null ? -1 : _draft.FindIndex(c => c.Id == after);
        _draft.Insert(at < 0 ? _draft.Count : at + 1, new ColumnSetting(id));
        Changed(id, "added at", _draft.FindIndex(c => c.Id == id));
    }

    public void Remove(string id)
    {
        if (!CanRemove(id) || _draft.RemoveAll(c => c.Id == id) == 0)
        {
            return;
        }

        Rebuild();
        Announcement = $"{NameOf(id)} removed";
    }

    // Moves a shown column one place up or down; nothing past either end.
    public void Move(string id, int delta)
    {
        int at = _draft.FindIndex(c => c.Id == id);
        int target = at + delta;
        if (at < 0 || target < 0 || target >= _draft.Count)
        {
            return;
        }

        ColumnSetting column = _draft[at];
        _draft.RemoveAt(at);
        _draft.Insert(target, column);
        Changed(id, "moved to", target);
    }

    // The default columns, order and widths.
    public void Reset()
    {
        _draft.Clear();
        _draft.AddRange(ColumnLayout.Default);
        Rebuild();
        Announcement = "Default columns restored";
    }

    private static string NameOf(string id) => SummaryColumns.Find(id)!.Name;

    private void Changed(string id, string what, int at)
    {
        Rebuild();
        Announcement = $"{NameOf(id)} {what} {at + 1} of {_draft.Count}";
    }

    private void Rebuild()
    {
        Shown.Clear();
        for (int i = 0; i < _draft.Count; i++)
        {
            string name = NameOf(_draft[i].Id);
            Shown.Add(new ColumnEntry(_draft[i].Id, name, $"{name}, {i + 1} of {_draft.Count}"));
        }

        Available.Clear();
        var shown = _draft.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        foreach (IGrouping<SummaryGroup, SummaryColumn> group in SummaryColumns.All
            .Where(c => !shown.Contains(c.Id) && c.Name.Contains(_find.Trim(), StringComparison.OrdinalIgnoreCase))
            .OrderBy(c => c.Group)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .GroupBy(c => c.Group))
        {
            string heading = GroupName(group.Key);
            Available.Add(new ColumnEntry(null, heading, heading));
            foreach (SummaryColumn column in group)
            {
                Available.Add(new ColumnEntry(column.Id, column.Name, column.Name));
            }
        }
    }
}
