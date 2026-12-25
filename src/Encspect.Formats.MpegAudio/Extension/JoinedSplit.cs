using Encspect.Core;

namespace Encspect.Formats.MpegAudio.Extension;

// The nodes of multichannel data read from the joined string of a base frame and its extension frame (ISO/IEC 13818-3 2.5.1.12.3), built at bit positions
// of that string, placed in the two files: the part before breakBit in the base frame, the rest in the extension frame's data. A field that the break cuts
// stays in the base file's tree with the bits it has there and its whole value, and appears in the other as "Continued Field".
internal static class JoinedSplit
{
    private const string ContinuedDescription = "The rest of a multichannel field that begins in the base frame and continues in the extension bitstream (ISO/IEC 13818-3 2.5.1.12.3); the value names the field.";

    // The part of the joined tree that lies in the base frame, or null where none does. origin is the file offset of the joined string's first byte.
    public static Node? BasePart(Node joined, long origin, long breakBit)
    {
        (long start, long end) = Bits(joined);
        if (start >= breakBit && !(start == end && start == breakBit))
        {
            return null;
        }

        Node node = Copy(joined, joined.Name, joined.Value, origin, start, Math.Min(end, breakBit), joined.Description);
        foreach (Node child in joined.Children)
        {
            if (BasePart(child, origin, breakBit) is { } part)
            {
                node.Add(part);
            }
        }

        return node;
    }

    // The part that lies past the break, placed from the file offset data (the first byte of the extension frame's data), or null where none does.
    public static Node? ExtensionPart(Node joined, long data, long breakBit)
    {
        (long start, long end) = Bits(joined);
        if (end <= breakBit)
        {
            return null;
        }

        bool isCut = start < breakBit && joined.Children.Count == 0;
        long from = Math.Max(start, breakBit) - breakBit;
        Node node = isCut
            ? Copy(joined, "Continued Field", joined.Name, data, from, end - breakBit, ContinuedDescription)
            : Copy(joined, joined.Name, joined.Value, data, from, end - breakBit, joined.Description);
        foreach (Node child in joined.Children)
        {
            if (ExtensionPart(child, data, breakBit) is { } part)
            {
                node.Add(part);
            }
        }

        return node;
    }

    // The bits a node built at offset 0 covers.
    private static (long Start, long End) Bits(Node node)
    {
        long start = (node.Offset * 8) + (node.BitOffset ?? 0);
        return (start, start + (node.BitLength ?? (node.Length * 8)));
    }

    private static Node Copy(Node source, string name, NodeValue? value, long origin, long start, long end, string? description)
    {
        Node node = Node.FromBits(name, origin, start, end, value, source.Kind, description, source.Topic);
        return node;
    }
}
