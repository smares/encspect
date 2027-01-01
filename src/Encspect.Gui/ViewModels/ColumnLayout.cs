using System.Text.Json.Serialization;
using Encspect.Host;

namespace Encspect.Gui.ViewModels;

// One shown column as the settings keep it: its ID, and the width only where the user set one.
public sealed record ColumnSetting(
    string Id,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? Width = null);

// Which columns the list shows, in what order and how wide, between the settings file and the list (docs/design/file-list-columns.md, "What is stored").
public static class ColumnLayout
{
    // The columns that fit the default window.
    private static readonly string[] DefaultIds =
        ["name", "format", "codec", "duration", "bitrate", "sample-rate", "channel-layout", "encoder", "findings"];

    // IDs that a later version replaced, from old to new. A column that is only renamed keeps its ID and needs no entry.
    private static readonly Dictionary<string, string> ReplacedIds = new(StringComparer.Ordinal);

    public const string NameId = "name";

    // A width beyond this is not one a person set by dragging.
    private const double MaximumWidth = 10_000;

    public static IReadOnlyList<ColumnSetting> Default { get; } = [.. DefaultIds.Select(id => new ColumnSetting(id))];

    // The columns to show from what the settings hold: the default set where they hold none; IDs this version does not know are left out, duplicates count
    // once, and Name is put in front where the list lacks it.
    public static List<ColumnSetting> Resolve(IReadOnlyList<ColumnSetting?>? stored) => Resolve(stored, ReplacedIds);

    internal static List<ColumnSetting> Resolve(IReadOnlyList<ColumnSetting?>? stored, IReadOnlyDictionary<string, string> replaced)
    {
        if (stored is null)
        {
            return [.. Default];
        }

        var shown = new List<ColumnSetting>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (ColumnSetting? setting in stored)
        {
            if (setting?.Id is not { } id)
            {
                continue;
            }

            id = replaced.GetValueOrDefault(id, id);
            if (SummaryColumns.Find(id) is not null && seen.Add(id))
            {
                double? width = setting.Width is > 0 and var w ? Math.Min(w, MaximumWidth) : null;
                shown.Add(new ColumnSetting(id, width));
            }
        }

        if (!seen.Contains(NameId))
        {
            shown.Insert(0, new ColumnSetting(NameId));
        }

        return shown;
    }

    // What to write: nothing while the user has the default columns, order and widths; otherwise the shown columns, with the columns of a newer version,
    // which this one cannot show, back after the column they followed.
    public static List<ColumnSetting>? Store(IReadOnlyList<ColumnSetting?>? previous, IReadOnlyList<ColumnSetting> shown)
    {
        ArgumentNullException.ThrowIfNull(shown);

        var result = new List<ColumnSetting>(shown);
        var before = new List<string>();
        foreach (ColumnSetting? setting in previous ?? [])
        {
            if (setting?.Id is not { } id)
            {
                continue;
            }

            string current = ReplacedIds.GetValueOrDefault(id, id);
            if (SummaryColumns.Find(current) is null)
            {
                if (result.All(s => s.Id != id))
                {
                    result.Insert(PositionAfter(result, before), setting);
                    before.Add(id);
                }
            }
            else
            {
                before.Add(current);
            }
        }

        return result.SequenceEqual(Default) ? null : result;
    }

    // After the last of the columns that preceded it which is still there; at the start where none is.
    private static int PositionAfter(List<ColumnSetting> result, List<string> before)
    {
        for (int i = before.Count - 1; i >= 0; i--)
        {
            int at = result.FindIndex(s => s.Id == before[i]);
            if (at >= 0)
            {
                return at + 1;
            }
        }

        return 0;
    }
}
