using Encspect.Core;

namespace Encspect.Formats.MpegAudio.Mp3Hd;

// Where the parts of one lossless frame lie in the file: each granule's first byte, the byte its check starts in and its last byte.
internal readonly record struct Mp3HdPlace(long First, long FirstCheck, long FirstLast, long Second, long SecondCheck, long SecondLast)
{
    public (long Start, long Check, long Last) Granule(int index) => index == 0 ? (First, FirstCheck, FirstLast) : (Second, SecondCheck, SecondLast);

    // The positions are asked for in ascending order, which an unsynchronized payload answers without reading again.
    public static Mp3HdPlace Of(TagPayload payload, in Mp3HdFrame frame)
    {
        Span<long> at = stackalloc long[6];
        for (int g = 0; g < frame.Granules; g++)
        {
            Mp3HdGranule granule = frame.Granule(g);
            at[g * 3] = payload.RangesOf(frame.Position + granule.Offset, 1)[0].Offset;
            at[(g * 3) + 1] = payload.RangesOf(frame.Position + (granule.CheckStart / 8), 1)[0].Offset;
            at[(g * 3) + 2] = payload.RangesOf(frame.Position + granule.End - 1, 1)[0].Offset;
        }

        return new Mp3HdPlace(at[0], at[1], at[2], at[3], at[4], at[5]);
    }
}

// The nodes of the lossless frames, built when they are read from the records: the file is closed by then, so where each frame's parts lie is kept with them.
internal sealed class Mp3HdFrameNodes(ChunkedList<Mp3HdFrame> frames, ChunkedList<Mp3HdPlace> places, int channels, int stereoModeWidth)
{
    public static readonly string[] StereoCodings = ["Left/right stereo", "Mid/side stereo", "Left/side stereo", "Side/right stereo"];

    public int Channels => channels;

    public Node Frame(int index)
    {
        Mp3HdFrame frame = frames[index];
        Mp3HdPlace place = places[index];
        long offset = place.First;
        if (frame.IsLost)
        {
            return new Node("Lossless Frame", offset, place.FirstLast + 1 - offset, "lost") { Kind = NodeKind.Frame, Description = ExplainMp3Hd.LostFrame, Topic = Topics.Mp3Hd };
        }

        long end = place.Granule(frame.Granules - 1).Last + 1;
        var node = new Node("Lossless Frame", offset, end - offset, NodeValue.Integer(frame.Length, "bytes")) { Kind = NodeKind.Frame, Description = ExplainMp3Hd.LosslessFrame, Topic = Topics.Mp3Hd };
        for (int g = 0; g < frame.Granules; g++)
        {
            Mp3HdGranule granule = frame.Granule(g);
            (long start, long checkByte, long last) = place.Granule(g);
            Node parent = node.Add(new Node($"Granule {g}", start, last + 1 - start) { Description = ExplainMp3Hd.LosslessGranule, Topic = Topics.Mp3Hd });
            if (channels == 2 && stereoModeWidth > 0)
            {
                parent.Add(Node.FromBits("Stereo Coding", start, 0, stereoModeWidth, StereoCodings[granule.StereoMode], description: ExplainMp3Hd.ResidualStereo, topic: Topics.Mp3Hd));
            }

            int bit = granule.CheckStart % 8;
            long bits = ((last + 1 - checkByte) * 8) - bit;
            Node check = parent.Add(Node.FromBits("Check", checkByte, bit, bit + bits,
                granule.Check == Mp3HdCheck.Unchecked ? (NodeValue)"not checked" : NodeValue.Integer(granule.CheckValue), description: ExplainMp3Hd.Check, topic: Topics.Mp3Hd));
            check.Add(Node.FromBits("Kept Bits", checkByte, bit, bit + bits, NodeValue.Integer(granule.CheckBits, "bits"), description: ExplainMp3Hd.KeptBits, topic: Topics.Mp3Hd));
        }

        return node;
    }
}
