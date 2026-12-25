using Encspect.Core;

namespace Encspect.Formats.MpegAudio.Mp3Hd;

// The nodes of the lossless frames, built when they are read from the records: the file is closed by then, so where each frame lies is kept with them.
internal sealed class Mp3HdFrameNodes(ChunkedList<Mp3HdFrame> frames, ChunkedList<long> offsets, Dictionary<int, ByteRange[]> split, int channels, int stereoModeWidth)
{
    public static readonly string[] StereoCodings = ["Left/right stereo", "Mid/side stereo", "Left/side stereo", "Side/right stereo"];

    public int Channels => channels;

    public Node Frame(int index)
    {
        Mp3HdFrame frame = frames[index];
        split.TryGetValue(index, out ByteRange[]? ranges);
        long offset = offsets[index];
        long length = ranges is null ? frame.Length : ranges[^1].End - offset;
        var node = new Node("Lossless Frame", offset, length, NodeValue.Integer(frame.Length, "bytes")) { Description = ExplainMp3Hd.LosslessFrame, Topic = Topics.Mp3Hd, Ranges = ranges };
        for (int g = 0; g < frame.Granules; g++)
        {
            Mp3HdGranule granule = frame.Granule(g);
            long start = FileOffset(offset, ranges, granule.Offset);
            long end = FileOffset(offset, ranges, granule.End - 1) + 1;
            Node parent = node.Add(new Node($"Granule {g}", start, end - start) { Description = ExplainMp3Hd.LosslessGranule, Topic = Topics.Mp3Hd });
            if (channels == 2 && stereoModeWidth > 0)
            {
                parent.Add(Node.FromBits("Stereo Coding", start, 0, stereoModeWidth, StereoCodings[granule.StereoMode], description: ExplainMp3Hd.ResidualStereo, topic: Topics.Mp3Hd));
            }

            long first = FileOffset(offset, ranges, granule.CheckStart / 8);
            int bit = granule.CheckStart % 8;
            Node check = parent.Add(Node.FromBits("Check", first, bit, bit + (granule.End * 8) - granule.CheckStart,
                granule.Check == Mp3HdCheck.Unchecked ? (NodeValue)"not checked" : NodeValue.Integer(granule.CheckValue), description: ExplainMp3Hd.Check, topic: Topics.Mp3Hd));
            check.Add(Node.FromBits("Kept Bits", first, bit, bit + (granule.End * 8) - granule.CheckStart, NodeValue.Integer(granule.CheckBits, "bits"), description: ExplainMp3Hd.KeptBits, topic: Topics.Mp3Hd));
        }

        return node;
    }

    // Where the byte at index of the frame lies in the file.
    private static long FileOffset(long offset, ByteRange[]? ranges, long index)
    {
        if (ranges is null)
        {
            return offset + index;
        }

        foreach (ByteRange range in ranges)
        {
            if (index < range.Length)
            {
                return range.Offset + index;
            }

            index -= range.Length;
        }

        return ranges[^1].End - 1;
    }
}
