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

    // The tags whose writers have only one byte for a character, in a code page that the tag does not state.
    private static readonly string[] ByteTags = [Id3v1, "RIFF INFO", "AIFF text", "Lyrics3 v2"];

    // The letter each character of Latin Extended-A (U+0100 to U+017F) is built on, in their order; a space where it is not one letter (the
    // ligatures IJ and OE). LAME drops an accent that ID3v1 cannot store, so "Dvořák" is written "Dvorák".
    private const string LatinExtendedABases =
        "AaAaAaCcCcCcCcDdDdEeEeEeEeEeGgGgGgGgHhHhIiIiIiIiIi  JjKkkLlLlLlLlLlNnNnNnnNnOoOoOo  RrRrRrSsSsSsSsTtTtTtUuUuUuUuUuUuWwYyYZzZzZzs";

    public static string Name(TagFieldKind kind) => kind == TagFieldKind.AlbumArtist ? "Album Artist" : kind.ToString();

    // The fields in the order of TagFieldKind. Tags of one kind count as one: several comment blocks of one Ogg chain, or two ID3v2 tags.
    public static IReadOnlyList<MergedTag> Merge(IReadOnlyList<TagField> fields, string? format)
    {
        var merged = new List<MergedTag>();
        foreach (IGrouping<TagFieldKind, TagField> field in fields.GroupBy(f => f.Kind).OrderBy(g => g.Key))
        {
            List<Carried> carried = [.. field.GroupBy(f => f.Carrier, StringComparer.Ordinal)
                .OrderBy(g => Rank(g.Key, format))
                .Select(g => new Carried(g.Key, Join(field.Key, g), g.All(f => f.IsFull)))];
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

    private static string Join(TagFieldKind kind, IEnumerable<TagField> fields)
    {
        IEnumerable<string> values = fields.Select(f => f.Text).Distinct(StringComparer.Ordinal);
        string text = string.Join("; ", (kind == TagFieldKind.Year ? Fullest(values) : values).Take(8));
        return TagFieldList.Clean(text);
    }

    // One tag can state a date twice, as a year and as a full date: where they are one date, the longer text stands for both.
    private static List<string> Fullest(IEnumerable<string> dates)
    {
        var kept = new List<string>();
        foreach (string date in dates)
        {
            int same = kept.FindIndex(k => AreOneDate(Key(k), Key(date)));
            if (same < 0)
            {
                kept.Add(date);
            }
            else if (date.Length > kept[same].Length)
            {
                kept[same] = date;
            }
        }

        return kept;
    }

    private static bool Agree(TagFieldKind kind, Carried a, Carried b)
    {
        string first = Key(a.Text);
        string second = Key(b.Text);

        // "/" joins a list as ";" does only where names are listed: a title or an album may hold either as itself.
        bool isList = kind is TagFieldKind.Artist or TagFieldKind.AlbumArtist or TagFieldKind.Composer;
        string one = isList ? first.Replace('/', ';') : first;
        string other = isList ? second.Replace('/', ';') : second;
        if (Same(a, one, b, other))
        {
            return true;
        }

        return kind switch
        {
            TagFieldKind.Year => AreOneDate(first, second),
            TagFieldKind.Track or TagFieldKind.Disc => AreOneNumber(first, second),
            TagFieldKind.Artist or TagFieldKind.AlbumArtist or TagFieldKind.Composer => IsFirstOf(a, first, b, second) || IsFirstOf(b, second, a, first),
            _ => false,
        };
    }

    private static bool Same(Carried a, string one, Carried b, string other) => Plain(one) == Plain(other) || Stands(a, one, other) || Stands(b, other, one);

    // The text as it is compared: one space for each run of spaces, none around the separators of a list, and no zero-width characters, which
    // nobody sees.
    private static string Key(string text)
    {
        string shown = string.Concat(text.Split('\u200B', '\u200C', '\u200D', '\u2060'));
        var key = new StringBuilder();
        int from = 0;
        for (int i = 0; i <= shown.Length; i++)
        {
            if (i < shown.Length && shown[i] is not (';' or '/'))
            {
                continue;
            }

            key.AppendJoin(' ', shown[from..i].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (i < shown.Length)
            {
                key.Append(shown[i]);
            }

            from = i + 1;
        }

        return key.ToString();
    }

    // Typographic quotes, dashes and the ellipsis read the same as what a plain keyboard types for them, which taggers write into ID3v1.
    private static string Plain(string key) => key.Contains('…') || key.AsSpan().IndexOfAnyExceptInRange(' ', '~') >= 0
        ? string.Concat(key.Select(Plain)).Replace("…", "...", StringComparison.Ordinal)
        : key;

    private static char Plain(char c) => c switch
    {
        '\u2018' or '\u2019' or '\u201A' or '\u201B' or '\u2032' => '\'',
        '\u201C' or '\u201D' or '\u201E' or '\u201F' or '\u2033' => '"',
        (>= '\u2010' and <= '\u2015') or '\u2212' => '-',
        _ => c,
    };

    // Whether the text of a tag of one byte a character stands for the other: character by character, where "?" stands for one the writer could not
    // store, a letter of Windows-1252 for one that it does not have (the writer's own code page), and in ID3v1 an ASCII letter for the letter of
    // Latin Extended-A built on it; and, in an ID3v1 field that is full, as its start.
    private static bool Stands(Carried tag, string text, string other)
    {
        if (!ByteTags.Contains(tag.Carrier))
        {
            return false;
        }

        int at = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (at >= other.Length)
            {
                return false;
            }

            char c = text[i];
            char o = other[at];
            if (c == o || Plain(c) == Plain(o))
            {
                at++;
            }
            else if (o == '…' && string.CompareOrdinal(text, i, "...", 0, 3) == 0)
            {
                at++;
                i += 2;
            }
            else if (MayStandFor(tag.Carrier, c, o))
            {
                // A character of two UTF-16 units is one character to the writer, which may still store two "?" for it.
                bool isPair = char.IsHighSurrogate(o) && at + 1 < other.Length;
                at += isPair ? 2 : 1;
                if (isPair && c == '?' && i + 1 < text.Length && text[i + 1] == '?' && (at >= other.Length || other[at] != '?'))
                {
                    i++;
                }
            }
            else
            {
                return false;
            }
        }

        return tag.IsFull || at == other.Length;
    }

    private static bool MayStandFor(string carrier, char c, char o) => c switch
    {
        _ when o <= '\u007F' => false,
        '?' => true,
        <= '\u007F' => carrier == Id3v1 && o is >= '\u0100' and <= '\u017F' && LatinExtendedABases[o - '\u0100'] == c && c != ' ',

        // A Mac writes MacRoman into AIFF's text chunks, whose bytes read as Windows-1252 are other letters, also of that code page.
        _ when carrier == "AIFF text" => true,
        _ => IsWindows1252(c) && !IsWindows1252(o),
    };

    // A character that a byte from 0x80 reads as: TagFieldList.Windows1252 gives U+FFFD for a byte the code page leaves undefined.
    private static bool IsWindows1252(char c) => c is >= '\u00A0' and <= '\u00FF' or '\uFFFD' || Windows1252High.Contains(c);

    private static readonly string Windows1252High = TagFieldList.Windows1252(string.Concat(Enumerable.Range(0x80, 32).Select(i => (char)i)));

    // "Alpha" beside "Alpha;Beta": a tag that holds one value of a list holds the first. Only ";" (and separate values, which are joined with it)
    // ends that first entry here, so that "AC" is not the first of "AC/DC".
    private static bool IsFirstOf(Carried a, string one, Carried b, string list) =>
        !one.Contains(';') && list.IndexOf(';') is > 0 and var end && Same(a, one, b, list[..end]);

    // A year agrees with a date of that year, and a date with a longer form of itself.
    private static bool AreOneDate(string a, string b)
    {
        a = Spaced(a);
        b = Spaced(b);
        string? year = YearOf(a);
        return year is not null && year == YearOf(b)
            && (a == year || b == year || a.StartsWith(b, StringComparison.Ordinal) || b.StartsWith(a, StringComparison.Ordinal));
    }

    // "20040517" as "2004-05-17": eight digits at the start with a month and a day among them.
    private static string Spaced(string date) =>
        date.Length >= 8 && date.AsSpan(0, 8).IndexOfAnyExceptInRange('0', '9') < 0 && (date.Length == 8 || !char.IsAsciiDigit(date[8]))
            && date.AsSpan(4, 2) is var month && month.CompareTo("01", StringComparison.Ordinal) >= 0 && month.CompareTo("12", StringComparison.Ordinal) <= 0
            && date.AsSpan(6, 2) is var day && day.CompareTo("01", StringComparison.Ordinal) >= 0 && day.CompareTo("31", StringComparison.Ordinal) <= 0
            ? $"{date[..4]}-{date[4..6]}-{date[6..]}"
            : date;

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

    // A number and the total after "/" (or ";"), each without leading zeros; no total where it is empty or 0, and null for any other text, such as "A1".
    private static (string Number, string? Total)? NumberOf(string text)
    {
        string[] parts = text.Split(';', '/');
        if (parts.Length > 2 || parts[0].Length == 0 || parts.Any(p => !p.All(char.IsAsciiDigit)))
        {
            return null;
        }

        string total = parts.Length > 1 ? parts[1].TrimStart('0') : "";
        return (parts[0].TrimStart('0'), total.Length > 0 ? total : null);
    }

    private sealed record Carried(string Carrier, string Text, bool IsFull);
}
