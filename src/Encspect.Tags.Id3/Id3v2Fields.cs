using Encspect.Core;

namespace Encspect.Tags.Id3;

// The frames a summary shows (ID3v2.3 and 2.4 section 4.2, ID3v2.2 section 4.2).
internal static class Id3v2Fields
{
    public static TagFieldList Of(IEnumerable<Node> frames)
    {
        var fields = new TagFieldList();
        foreach (Node frame in frames)
        {
            TagFieldKind? kind = frame.Name switch
            {
                "TIT2" or "TT2" => TagFieldKind.Title,
                "TPE1" or "TP1" => TagFieldKind.Artist,
                "TALB" or "TAL" => TagFieldKind.Album,
                "TPE2" or "TP2" => TagFieldKind.AlbumArtist,
                "TCOM" or "TCM" => TagFieldKind.Composer,
                "TCON" or "TCO" => TagFieldKind.Genre,
                "TRCK" or "TRK" => TagFieldKind.Track,
                "TPOS" or "TPA" => TagFieldKind.Disc,
                "TDRC" or "TYER" or "TYE" => TagFieldKind.Year,
                _ => null,
            };
            if (kind is { } field && frame.Value?.AsText() is { } text)
            {
                fields.Add(field, field == TagFieldKind.Genre ? Genres(text) : text, "ID3v2", frame);
            }
        }

        return fields;
    }

    // TCON names ID3v1 genre numbers: "(17)" or "(17)Rock" in ID3v2.3 (section 4.2.1, "((" for a text that starts with a parenthesis), "17" in
    // ID3v2.4, which the frame decoder joins with "; " where there are several.
    private static string Genres(string text) => string.Join("; ", text.Split("; ").Select(Genre));

    private static string Genre(string text)
    {
        var named = new List<string>();
        while (text.Length > 1 && text[0] == '(' && text[1] != '(' && text.IndexOf(')') is var close and > 0)
        {
            named.Add(Name(text[1..close]));
            text = text[(close + 1)..];
        }

        if (text.Length == 0)
        {
            return string.Join("; ", named);
        }

        // The text after the references refines them.
        return text.StartsWith("((", StringComparison.Ordinal) ? text[1..] : Name(text);
    }

    private static string Name(string reference) => reference switch
    {
        "RX" => "Remix",
        "CR" => "Cover",
        _ when byte.TryParse(reference, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out byte number) && number < Id3v1Genres.Names.Count => Id3v1Genres.Names[number],
        _ => reference,
    };
}
