using Encspect.Core;

namespace Encspect.Formats.MpegAudio.Extension;

// The nodes, findings and stream of an extension bitstream, built the same way whether the file is analyzed alone or beside its base stream.
internal static class ExtensionNodes
{
    public const string CrcName = "extension CRC-16";

    private const string Codec = "MPEG-2 audio";

    // continuation gives, by the chain's index of a frame, the nodes of the multichannel fields that lie in that frame's data, or null.
    public static void Add(ParseContext context, ExtensionChain chain, Func<int, Node?>? continuation, bool isAlone)
    {
        ByteReader reader = context.Reader;
        ChunkedList<ExtensionEntry> entries = chain.Entries;
        if (chain.IsCapped)
        {
            long unread = entries.Count > 0 ? entries[entries.Count - 1].End : reader.Start;
            context.Root.Add(new Node("Unread Bytes", unread, reader.End - unread, NodeValue.Integer(reader.End - unread, "bytes", "byte")) { Description = ExtensionExplain.Unread });
        }

        if (entries.Count == 0)
        {
            return;
        }

        long start = entries[0].Offset;
        long end = entries[entries.Count - 1].End;
        Node frames = context.Root.Add(FramesNode(start, end - start, chain, continuation));

        int junk = 0;
        long junkBytes = 0;
        Node? firstJunk = null;
        Node? firstCrc = null;
        Node? firstId = null;
        Node? cut = null;
        int cuts = 0;
        bool isLastCut = false;
        int ids = 0;
        int failed = 0;
        for (int i = 0; i < entries.Count; i++)
        {
            if (i % 4096 == 0)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
            }

            ExtensionEntry entry = entries[i];
            if (entry.IsGap)
            {
                junk++;
                junkBytes += entry.Length;
                firstJunk ??= new Node("Junk", entry.Offset, entry.Length);
                continue;
            }

            if (!entry.IsCrcValid)
            {
                failed++;
                firstCrc ??= new Node("Extension Frame", entry.Offset, entry.Length);
            }

            if (entry.IsIdBitSet)
            {
                ids++;
                firstId ??= new Node("Extension Frame", entry.Offset, entry.Length);
            }

            if (entry.IsTruncated)
            {
                cuts++;
                cut ??= new Node("Extension Frame", entry.Offset, entry.Length);
                isLastCut = i == entries.Count - 1;
            }
        }

        if (firstJunk is not null)
        {
            context.AddFinding(Severity.Warning, "mpeg-audio.extension-junk",
                $"{Counts.Of(junkBytes, "byte", "bytes")} of the extension bitstream in {Counts.Of(junk, "place", "places")} are no extension frame, the first at 0x{firstJunk.Offset:X}.", firstJunk, junk);
        }

        if (firstCrc is not null)
        {
            context.AddFinding(Severity.Warning, "mpeg-audio.extension-crc-mismatch",
                $"{Counts.Of(failed, "extension frame", "extension frames")} {Counts.Agree(failed, "fails its", "fail their")} CRC, the first at 0x{firstCrc.Offset:X}.", firstCrc, failed);
        }

        if (cut is not null)
        {
            context.AddFinding(Severity.Warning, "mpeg-audio.extension-truncated",
                cuts == 1 ? $"The {(isLastCut ? "last " : string.Empty)}extension frame{(isLastCut ? "," : string.Empty)} at 0x{cut.Offset:X}{(isLastCut ? "," : string.Empty)} is cut short of the length it states."
                    : $"{Counts.Of(cuts, "extension frame is", "extension frames are")} cut short of the length they state, the first at 0x{cut.Offset:X}.", cut, cuts);
        }

        if (firstId is not null)
        {
            context.AddFinding(Severity.Info, "mpeg-audio.extension-id-bit",
                $"{Counts.Of(ids, "extension frame has", "extension frames have")} the reserved ID bit set, the first at 0x{firstId.Offset:X}.", firstId, ids);
        }

        if (isAlone)
        {
            context.AddFinding(Severity.Info, "mpeg-audio.extension-bitstream",
                "This is the extension bitstream of an MPEG-2 multichannel stream (ISO/IEC 13818-3 2.5). It belongs to a base stream, a separate file, and cannot be decoded alone.", frames);
        }

        context.AddStream(new StreamInfo
        {
            Nodes = [frames],
            Codec = Codec,
            Kind = StreamKind.Other,
            Verification = new StreamVerification
            {
                Decoding = DecodeStatus.NotPossible,
                Checksums = [Tally(chain)],
            },
        });
    }

    public static ChecksumTally Tally(ExtensionChain chain)
    {
        long checkedFrames = 0;
        long failed = 0;
        for (int i = 0; i < chain.Entries.Count; i++)
        {
            ExtensionEntry entry = chain.Entries[i];
            if (!entry.IsGap && (!entry.IsTruncated || entry.IsCrcValid))
            {
                checkedFrames++;
                failed += entry.IsCrcValid ? 0 : 1;
            }
        }

        return new ChecksumTally { Name = CrcName, Covers = ChecksumCoverage.Header, Stored = chain.Frames, Checked = checkedFrames, Failed = failed };
    }

    // Built in a method of its own so that the node's factory captures these arguments alone.
    private static Node FramesNode(long offset, long length, ExtensionChain chain, Func<int, Node?>? continuation)
    {
        ChunkedList<ExtensionEntry> entries = chain.Entries;
        return new Node("Extension Frames", offset, length, NodeValue.Integer(chain.Frames, "frames", "frame"),
            () => new BlockedChildren([], entries.Count, i => FrameNode(entries[i], i, continuation)))
        {
            Kind = NodeKind.Stream,
            Description = ExtensionExplain.Frames,
            Topic = Topics.ExtensionBitstream,
        };
    }

    private static Node FrameNode(ExtensionEntry entry, int index, Func<int, Node?>? continuation)
    {
        if (entry.IsGap)
        {
            return new Node("Junk", entry.Offset, entry.Length, NodeValue.Integer(entry.Length, "bytes", "byte")) { Description = ExtensionExplain.Junk };
        }

        var node = new Node("Extension Frame", entry.Offset, entry.Length, NodeValue.Integer(entry.Declared, "bytes", "byte"))
        {
            Kind = NodeKind.Frame,
            Description = ExtensionExplain.Frame,
        };
        long at = entry.Offset;
        node.Add(Node.FromBits("Sync Word", at, 0, 12, NodeValue.Hex(0x7FF, 3), description: ExtensionExplain.SyncWord));
        Node crc = node.Add(Node.FromBits("CRC", at, 12, 28, NodeValue.Hex(entry.StoredCrc, 4), description: ExtensionExplain.Crc, topic: Topics.Crc));
        if (!entry.IsTruncated || entry.IsCrcValid)
        {
            crc.Add(Node.FromBits("Holds", at, 12, 28, NodeValue.Boolean(entry.IsCrcValid), description: ExtensionExplain.CrcHolds));
        }

        node.Add(Node.FromBits("Length", at, 28, 39, NodeValue.Integer(entry.Declared, "bytes", "byte"), description: ExtensionExplain.Length));
        node.Add(Node.FromBits("ID Bit", at, 39, 40, NodeValue.Integer(entry.IsIdBitSet ? 1 : 0), description: ExtensionExplain.IdBit));
        if (entry.DataLength > 0)
        {
            Node data = node.Add(new Node("Extension Data", at + ExtensionChain.HeaderBytes, entry.DataLength, NodeValue.Integer(entry.DataLength, "bytes", "byte"))
            {
                Description = ExtensionExplain.Data,
            });
            if (continuation?.Invoke(index) is { } fields)
            {
                data.Add(fields);
            }
        }

        return node;
    }
}
