using System.Text;
using Encspect.Core;

namespace Encspect.Tags.Id3;

// ID3v1 and ID3v1.1 (id3.org, "ID3v1"). ID3v1 has no size, version or checksum, so the only
// structure to validate is that the fields hold text; a match is never more than Medium. The
// Enhanced TAG in front of it is a separate candidate (Id3v1EnhancedTagParser), so its 4-byte
// signature cannot claim bytes on its own.
public sealed class Id3v1TagParser : ITagParser
{
    public const int TagSize = 128;

    private static readonly byte[] Signature = "TAG"u8.ToArray();

    public string Name => "ID3v1";

    public TagProbe? ProbeBefore(TagProbeContext context, long end)
    {
        ByteReader reader = context.Reader;
        long start = end - TagSize;
        if (!reader.MatchesAt(start, Signature))
        {
            return null;
        }

        byte[] data = reader.ReadBytesAt(start, TagSize);
        var findings = new List<Finding>();
        var evidence = new List<Evidence> { new("Signature \"TAG\" 128 bytes before the anchor", start, 3) };

        // ID3v1.1: a zero byte at comment offset 28 followed by a non-zero track number.
        bool isV11 = data[125] == 0 && data[126] != 0;

        var tag = new Node(Name, start, TagSize, isV11 ? "1.1" : "1.0") { Kind = NodeKind.Tag, Description = Explain.Id3v1Tag, Topic = Topics.Id3v1 };
        var nonText = new List<string>();

        tag.Add("Signature", start, 3, "TAG", Explain.Id3v1Signature);
        Node title = AddText(tag, "Title", data, start, 3, 30, nonText, Explain.Id3v1Title);
        Node artist = AddText(tag, "Artist", data, start, 33, 30, nonText, Explain.Id3v1Artist);
        Node album = AddText(tag, "Album", data, start, 63, 30, nonText, Explain.Id3v1Album);
        var fields = new TagFieldList();
        AddField(fields, TagFieldKind.Title, title, data.AsSpan(3, 30));
        AddField(fields, TagFieldKind.Artist, artist, data.AsSpan(33, 30));
        AddField(fields, TagFieldKind.Album, album, data.AsSpan(63, 30));
        Node year = AddText(tag, "Year", data, start, 93, 4, nonText, Explain.Id3v1Year);
        if (year.Value!.ToString() is { Length: > 0 } yearText && !yearText.All(char.IsAsciiDigit))
        {
            findings.Add(new Finding(Severity.Warning, "id3v1.year-not-numeric", $"The ID3v1 year \"{year.Value}\" is not a number.", year));
        }

        if (isV11)
        {
            AddText(tag, "Comment", data, start, 97, 28, nonText, Explain.Id3v1Comment);
            Node track = tag.Add("Track", start + 126, 1, NodeValue.Integer(data[126]), Explain.Id3v1Track);
            fields.Add(TagFieldKind.Track, Counts.Number(data[126]), Name, track);
        }
        else
        {
            AddText(tag, "Comment", data, start, 97, 30, nonText, Explain.Id3v1Comment);
        }

        Node genre = tag.Add("Genre", start + 127, 1, GenreName(data[127]), Explain.Id3v1Genre);
        fields.Add(TagFieldKind.Year, year.Value!.AsText(), Name, year);
        if (data[127] < Id3v1Genres.Names.Count)
        {
            fields.Add(TagFieldKind.Genre, Id3v1Genres.Names[data[127]], Name, genre);
        }

        Confidence confidence = Confidence.Medium;
        if (nonText.Count > 0)
        {
            confidence = Confidence.Low;
            findings.Add(new Finding(
                Severity.Warning,
                "id3v1.not-text",
                $"ID3v1 fields contain control characters, so this may not be a real tag: {string.Join(", ", nonText)}.",
                tag));
        }
        else
        {
            evidence.Add(new Evidence("All text fields hold printable text", start + 3, 124));
        }

        return TagProbe.Accept(tag, start, confidence, evidence, findings, tagFields: fields);
    }

    // A 30-byte text field: a value that reaches its last byte but one (which a writer may keep for a zero) may be cut there.
    // The text is read again from the bytes: the node shows them as ISO-8859-1, and a summary takes the UTF-8 that some writers store.
    private void AddField(TagFieldList fields, TagFieldKind kind, Node node, ReadOnlySpan<byte> bytes) =>
        fields.Add(kind, TagFieldList.Decode(bytes, isCut: true), Name, node, isFull: node.Value!.AsText()!.Length >= node.Length - 1);

    public static string GenreName(byte genre)
    {
        if (genre < Id3v1Genres.Names.Count)
        {
            return $"{genre} ({Id3v1Genres.Names[genre]})";
        }

        return genre == 255 ? "255 (none)" : $"{genre} (unknown)";
    }

    // Fields are ISO-8859-1, padded with zero bytes or spaces.
    internal static Node AddText(Node parent, string name, byte[] data, long baseOffset, int offset, int length, List<string> nonText, string description, string? label = null)
    {
        ReadOnlySpan<byte> field = data.AsSpan(offset, length);
        int terminator = field.IndexOf((byte)0);
        ReadOnlySpan<byte> text = terminator < 0 ? field : field[..terminator];

        foreach (byte b in text)
        {
            if (b < 0x20 || b == 0x7F)
            {
                nonText.Add(label ?? name);
                break;
            }
        }

        string value = Encoding.Latin1.GetString(text).TrimEnd(' ');
        return parent.Add(name, baseOffset + offset, length, value, description);
    }
}
