using System.Text;
using System.Text.Unicode;

namespace Encspect.Core;

// The fields of a file's tags that a summary shows (docs/design/file-list-columns.md, "Merged tag columns").
public enum TagFieldKind
{
    Title,
    Artist,
    Album,
    AlbumArtist,
    Composer,
    Genre,
    Track,
    Disc,
    Year,
}

// One field of one tag, as the parser that knows it read it. Carrier names the kind of tag ("ID3v2", "Vorbis comment", "RIFF INFO"), and Text is
// safe to show in one line (TagFieldList).
public sealed record TagField(TagFieldKind Kind, string Text, string Carrier, Node Source)
{
    // The text fills a field of fixed size, as an ID3v1 field can, so the value it was taken from may go on.
    public bool IsFull { get; init; }
}

// The fields of one tag, or of one context's own metadata. Tag text is untrusted: a text is made one line without control characters or characters
// that override or isolate a direction, its spaces are collapsed, and it is cut after MaxLength characters; fields past the limit are left out.
public sealed class TagFieldList(int limit = TagFieldList.MaxPerTag)
{
    public const int MaxPerTag = 64;

    // A container's own metadata, whatever number of objects hold it.
    public const int MaxPerContext = 512;

    public const int MaxLength = 256;

    // The bytes of a long text that a parser reads for a field, far more than MaxLength characters need.
    public const int MaxDecodedBytes = 2048;

    private readonly List<TagField> _items = [];

    public IReadOnlyList<TagField> Items => _items;

    public void Add(TagFieldKind kind, string? text, string carrier, Node source, bool isFull = false)
    {
        ArgumentNullException.ThrowIfNull(carrier);
        ArgumentNullException.ThrowIfNull(source);
        if (_items.Count < limit && text is not null && Clean(text) is { Length: > 0 } shown)
        {
            _items.Add(new TagField(kind, shown, carrier, source) { IsFull = isFull });
        }
    }

    public void Add(TagField field)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (_items.Count < limit)
        {
            _items.Add(field);
        }
    }

    // A total that a tag states apart from its number, as Vorbis comments do, is written behind the number.
    public void SetTotal(TagFieldKind kind, string? total)
    {
        if (total is not { Length: > 0 and <= 9 } || total.AsSpan().IndexOfAnyExceptInRange('0', '9') >= 0)
        {
            return;
        }

        for (int i = 0; i < _items.Count; i++)
        {
            if (_items[i] is { } field && field.Kind == kind && field.Text.AsSpan().IndexOfAnyExceptInRange('0', '9') < 0)
            {
                _items[i] = field with { Text = $"{field.Text}/{total}" };
            }
        }
    }

    // The text of a field whose encoding its format does not state (ID3v1, RIFF INFO, AIFF): up to the first zero byte, as UTF-8 where it is that,
    // else as Windows-1252, which is ISO-8859-1 but for the bytes 0x80 to 0x9F. isCut says the bytes may be the start of a longer value, so a
    // UTF-8 character split at the end is dropped.
    public static string Decode(ReadOnlySpan<byte> bytes, bool isCut)
    {
        int terminator = bytes.IndexOf((byte)0);
        if (terminator >= 0)
        {
            bytes = bytes[..terminator];
        }
        else if (isCut)
        {
            // The lead byte of the last character, which has at most three bytes after it.
            int lead = bytes.Length - 1;
            while (lead > 0 && bytes.Length - lead < 4 && (bytes[lead] & 0xC0) == 0x80)
            {
                lead--;
            }

            // Only where the text before it shows that it is UTF-8: a single accented letter of ISO-8859-1 at the end looks the same.
            if (lead >= 0 && bytes.Length > 0 && !Utf8.IsValid(bytes[lead..]) && Utf8.IsValid(bytes[..lead]) && !Ascii.IsValid(bytes[..lead]))
            {
                bytes = bytes[..lead];
            }
        }

        return Utf8.IsValid(bytes) ? Encoding.UTF8.GetString(bytes) : Windows1252(Encoding.Latin1.GetString(bytes));
    }

    // Windows writers put Windows-1252 where a format says ISO-8859-1: its bytes 0x80 to 0x9F are punctuation and letters there, and controls in
    // ISO-8859-1 (the index of windows-1252 in the WHATWG Encoding Standard). The five bytes the code page leaves undefined, which the index maps
    // to controls, become U+FFFD here, so that a value shows that a character is there (Windows-1250 has letters at three of them).
    public static string Windows1252(string latin1)
    {
        const string High = "\u20AC\uFFFD\u201A\u0192\u201E\u2026\u2020\u2021\u02C6\u2030\u0160\u2039\u0152\uFFFD\u017D\uFFFD" +
            "\uFFFD\u2018\u2019\u201C\u201D\u2022\u2013\u2014\u02DC\u2122\u0161\u203A\u0153\uFFFD\u017E\u0178";
        ArgumentNullException.ThrowIfNull(latin1);

        return latin1.AsSpan().IndexOfAnyInRange('\u0080', '\u009F') < 0
            ? latin1
            : string.Create(latin1.Length, latin1, static (shown, text) =>
            {
                for (int i = 0; i < text.Length; i++)
                {
                    shown[i] = text[i] is >= '\u0080' and <= '\u009F' ? High[text[i] - 0x80] : text[i];
                }
            });
    }

    public static string Clean(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var shown = new StringBuilder(Math.Min(text.Length, MaxLength + 2));
        bool space = false;
        foreach (Rune rune in text.EnumerateRunes())
        {
            // A lone surrogate comes out of EnumerateRunes as U+FFFD.
            if (Rune.IsWhiteSpace(rune) || (Rune.IsControl(rune) && rune.Value != 0) || rune.Value is 0x2028 or 0x2029)
            {
                space = shown.Length > 0;
                continue;
            }

            // NUL, the byte order mark, and the embeddings, overrides and isolates of the bidirectional algorithm (UAX #9), which would reorder
            // the text around a value.
            if (rune.Value is 0 or 0xFEFF or (>= 0x202A and <= 0x202E) or (>= 0x2066 and <= 0x2069))
            {
                continue;
            }

            if (space)
            {
                shown.Append(' ');
                space = false;
            }

            shown.Append(rune.ToString());
            if (shown.Length > MaxLength)
            {
                int end = MaxLength - 1;
                if (char.IsHighSurrogate(shown[end - 1]))
                {
                    end--;
                }

                shown.Length = end;
                return shown.Append('…').ToString();
            }
        }

        return shown.ToString();
    }
}
