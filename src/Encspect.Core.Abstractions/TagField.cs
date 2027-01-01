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

    // The text of a field whose encoding its format does not state (RIFF INFO, AIFF): up to the first zero byte, as UTF-8 where it is that, else
    // as ISO-8859-1. isCut says the bytes are the start of a longer field, so a character split at the end is dropped.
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

            if (lead >= 0 && bytes.Length > 0 && !Utf8.IsValid(bytes[lead..]) && Utf8.IsValid(bytes[..lead]))
            {
                bytes = bytes[..lead];
            }
        }

        return (Utf8.IsValid(bytes) ? Encoding.UTF8 : Encoding.Latin1).GetString(bytes);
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
