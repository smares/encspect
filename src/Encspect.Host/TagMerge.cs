using System.Text;
using Encspect.Core;

namespace Encspect.Host;

// One tag's value of a field; Carrier names the kind of tag.
public sealed record TagValue(string Carrier, string Text);

// One field over a file's tags: the value of each kind of tag that has it, the one a summary shows first, and whether two of them disagree.
public sealed record MergedTag(TagFieldKind Kind, IReadOnlyList<TagValue> Values, bool Differs)
{
    public string Text => Values[0].Text;
}

// Which tag's value a summary shows, and which values count as the same (docs/gui.md, "Tag columns").
public static class TagMerge
{
    private const string Id3v1 = "ID3v1";

    // The formats whose own metadata is an APEv2 tag.
    private static readonly string[] ApeFormats = ["Monkey's Audio", "Musepack", "WavPack", "OptimFROG", "TAK"];

    private static readonly System.Buffers.SearchValues<char> Separators = System.Buffers.SearchValues.Create(";/");

    public static string Name(TagFieldKind kind) => kind == TagFieldKind.AlbumArtist ? "Album Artist" : kind.ToString();

    // The fields in the order of TagFieldKind. Tags of one kind count as one: several comment blocks of one Ogg chain, or two ID3v2 tags.
    public static IReadOnlyList<MergedTag> Merge(IReadOnlyList<TagField> fields, string? format)
    {
        var merged = new List<MergedTag>();
        foreach (IGrouping<TagFieldKind, TagField> field in fields.GroupBy(f => f.Kind).OrderBy(g => g.Key))
        {
            List<Carried> carried = [.. field.GroupBy(f => f.Carrier, StringComparer.Ordinal)
                .OrderBy(g => Rank(g.Key, format))
                .Select(g => new Carried(g.Key, Join(g), g.All(f => f.IsFull)))];
            bool differs = field.Key != TagFieldKind.Genre && carried.Any(a => carried.Any(b => a != b && !Agree(field.Key, a, b)));
            merged.Add(new MergedTag(field.Key, [.. carried.Select(c => new TagValue(c.Carrier, c.Text))], differs));
        }

        return merged;
    }

    private static int Rank(string carrier, string? format) => carrier switch
    {
        "Vorbis comment" or "MP4" or "ASF" or "Matroska" => 0,
        "APEv2" when ApeFormats.Contains(format) => 0,
        "ID3v2" => 1,
        "APEv2" => 2,
        "APEv1" => 3,
        "RIFF INFO" or "AIFF text" => 4,
        "Lyrics3 v2" => 5,
        _ => 6,
    };

    private static string Join(IEnumerable<TagField> fields)
    {
        string text = string.Join("; ", fields.Select(f => f.Text).Distinct(StringComparer.Ordinal).Take(8));
        return TagFieldList.Clean(text);
    }

    private static bool Agree(TagFieldKind kind, Carried a, Carried b)
    {
        string first = Key(a.Text);
        string second = Key(b.Text);
        if (first == second || IsCut(a, first, second) || IsCut(b, second, first))
        {
            return true;
        }

        return kind switch
        {
            TagFieldKind.Year => AreOneDate(first, second),
            TagFieldKind.Track or TagFieldKind.Disc => AreOneNumber(first, second),
            TagFieldKind.Artist or TagFieldKind.AlbumArtist or TagFieldKind.Composer => IsFirstOf(first, second) || IsFirstOf(second, first),
            _ => false,
        };
    }

    // The text as it is compared: composed, one space for each run of spaces, and ";" for the separators of a list, with the spaces around them.
    private static string Key(string text)
    {
        var key = new StringBuilder();
        foreach (string part in UnicodeComposition.Compose(text).Split([';', '/']))
        {
            if (key.Length > 0)
            {
                key.Append(';');
            }

            key.AppendJoin(' ', part.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        }

        return key.ToString();
    }

    // An ID3v1 field that is full may hold the start of the value only, and any ID3v1 text holds "?" for a character Latin-1 has not.
    private static bool IsCut(Carried tag, string text, string other)
    {
        if (tag.Carrier != Id3v1)
        {
            return false;
        }

        int at = 0;
        foreach (char c in text)
        {
            if (at >= other.Length)
            {
                return false;
            }

            if (c == '?' && other[at] > '\u00FF')
            {
                at += char.IsHighSurrogate(other[at]) ? 2 : 1;
            }
            else if (c == other[at])
            {
                at++;
            }
            else
            {
                return false;
            }
        }

        return tag.IsFull || at == other.Length;
    }

    // "Alpha" beside "Alpha;Beta": a tag that holds one value of a list holds the first.
    private static bool IsFirstOf(string one, string list) =>
        !one.AsSpan().ContainsAny(Separators) && list.Length > one.Length && list[one.Length] == ';' && list.StartsWith(one, StringComparison.Ordinal);

    // A year agrees with a date of that year, and a date with a longer form of itself.
    private static bool AreOneDate(string a, string b)
    {
        string? year = YearOf(a);
        return year is not null && year == YearOf(b)
            && (a == year || b == year || a.StartsWith(b, StringComparison.Ordinal) || b.StartsWith(a, StringComparison.Ordinal));
    }

    // The first run of exactly four digits.
    private static string? YearOf(string date)
    {
        int digits = 0;
        for (int i = 0; i <= date.Length; i++)
        {
            if (i < date.Length && char.IsAsciiDigit(date[i]))
            {
                digits++;
                continue;
            }

            if (digits == 4)
            {
                return date.Substring(i - 4, 4);
            }

            digits = 0;
        }

        return null;
    }

    // "3", "03" and "3/12" are one track; "3/12" and "3/10" are not.
    private static bool AreOneNumber(string a, string b)
    {
        (string Number, string? Total)? first = NumberOf(a);
        (string Number, string? Total)? second = NumberOf(b);
        return first is { } x && second is { } y && x.Number == y.Number && (x.Total is null || y.Total is null || x.Total == y.Total);
    }

    // A number and the total after "/" (";" in a compared text), each without leading zeros; null for any other text, such as "A1".
    private static (string Number, string? Total)? NumberOf(string text)
    {
        string[] parts = text.Split(';');
        if (parts.Length > 2 || parts.Any(p => p.Length == 0 || !p.All(char.IsAsciiDigit)))
        {
            return null;
        }

        return (parts[0].TrimStart('0'), parts.Length > 1 ? parts[1].TrimStart('0') : null);
    }

    private sealed record Carried(string Carrier, string Text, bool IsFull);
}
