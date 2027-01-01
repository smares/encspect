using System.Text;
using Encspect.Core;

namespace Encspect.Formats.Aac;

// What a program config element says about the channels, both in its own order: the speaker of each, and the element that carries it (its kind as BlockRecord states it in the
// upper byte, its instance tag in the lower).
internal sealed record PceChannels(IReadOnlyList<Speaker> Speakers, int[] Elements);

// program_config_element (ISO/IEC 14496-3 4.4.1.1, Table 4.2): the channel layout a channel
// configuration of 0 leaves to it, in an AudioSpecificConfig or at the start of a raw data block.
internal static class ProgramConfigElement
{
    // Reads the element from its instance tag on (the ID is the caller's) and returns its channels:
    // one per single channel element, two per channel pair, plus the LFE elements. anchor is the bit
    // the comment's byte alignment counts from.
    public static int Read(BitFields f, Node node, int anchor, Action<Severity, string, string, Node> report) => Read(f, node, anchor, report, out _);

    // As Read, with the speakers the element's lists give, in its own order: the front elements,
    // then the side, back and LFE elements. The lists name no speakers, only where each element is
    // (ISO/IEC 13818-7:2006 8.5.3.2, to which ISO/IEC 14496-3 4.5.1.2.1.2 refers). Two neighboring
    // single channel elements are a pair, left first, as a channel pair element is one. The front list
    // runs from the center outward, so a single channel element first is the center where the list
    // holds an odd number of them, and its pairs are the left and right fronts, beside the center first
    // where there are two or more (as in channel configuration 7) and wide third; a pair of the side
    // list is side left and right; the back list runs from the outside in, so a pair of it is back left
    // and right and a last single channel element the back center. Two back pairs without side pairs
    // are the side and back pairs (as in channel configuration 12). Elements beyond those positions are
    // discrete, and so is a single channel element that pairs with no neighbor.
    public static int Read(BitFields f, Node node, int anchor, Action<Severity, string, string, Node> report, out PceChannels channelMap)
    {
        f.Read(node, "Element Instance Tag", 4, Explain.PceTag);
        f.Read(node, "Object Type", 2, Explain.PceObjectType, v => $"{v} ({AacTables.ObjectTypeName((int)v + 1)})");
        f.Read(node, "Sample Rate", 4, Explain.PceSampleRate, v => AacTables.SampleRate((int)v) is { } rate ? NodeValue.Integer(rate, "Hz") : $"{v} (reserved)");
        int front = (int)f.Read(node, "Front Channel Elements", 4, Explain.FrontElements);
        int side = (int)f.Read(node, "Side Channel Elements", 4, Explain.SideElements);
        int back = (int)f.Read(node, "Back Channel Elements", 4, Explain.BackElements);
        int lfe = (int)f.Read(node, "LFE Channel Elements", 2, Explain.LfeElements);
        int data = (int)f.Read(node, "Associated Data Elements", 3, Explain.DataElements);
        int coupling = (int)f.Read(node, "Valid Coupling Channel Elements", 4, Explain.CouplingElements);
        if (f.Flag(node, "HasMonoMixdown", Explain.HasMonoMixdown))
        {
            f.Read(node, "Mono Mixdown Element", 4, Explain.MonoMixdown);
        }

        if (f.Flag(node, "HasStereoMixdown", Explain.HasStereoMixdown))
        {
            f.Read(node, "Stereo Mixdown Element", 4, Explain.StereoMixdown);
        }

        if (f.Flag(node, "HasMatrixMixdown", Explain.HasMatrixMixdown))
        {
            f.Read(node, "Matrix Mixdown Index", 2, Explain.MatrixMixdown);
            f.Flag(node, "HasPseudoSurround", Explain.PseudoSurround);
        }

        int channels = lfe;
        var lists = new List<(bool IsPair, int Tag)>[3];
        foreach ((string position, int count, int list) in new[] { ("Front", front, 0), ("Side", side, 1), ("Back", back, 2) })
        {
            lists[list] = [];
            for (int i = 0; i < count; i++)
            {
                int start = f.Position;
                var element = new Node("Element", 0, 0);
                bool isPair = f.Flag(element, "IsChannelPair", Explain.IsChannelPair);
                int tag = (int)f.Read(element, "Tag", 4, Explain.ElementTag);
                channels += isPair ? 2 : 1;
                lists[list].Add((isPair, tag));
                node.Add(f.Span($"{position} Element", start, isPair ? "CPE" : "SCE", Explain.PceChannelElement, element));
            }
        }

        var lfeTags = new List<int>();
        for (int i = 0; i < lfe; i++)
        {
            lfeTags.Add((int)f.Read(node, "LFE Element Tag", 4, Explain.LfeTag));
        }

        channelMap = Channels(lists[0], lists[1], lists[2], lfeTags);

        for (int i = 0; i < data; i++)
        {
            f.Read(node, "Associated Data Element Tag", 4, Explain.DataTag);
        }

        for (int i = 0; i < coupling; i++)
        {
            int start = f.Position;
            var element = new Node("Element", 0, 0);
            f.Flag(element, "IsIndependentlySwitched", Explain.IndependentlySwitched);
            f.Read(element, "Tag", 4, Explain.ElementTag);
            node.Add(f.Span("Coupling Element", start, null, Explain.CouplingElement, element));
        }

        f.Align(anchor);
        int length = (int)f.Read(node, "Comment Length", 8, Explain.CommentLength, v => NodeValue.Integer(v, "bytes"));
        if (length > 0)
        {
            int start = f.Position;
            var comment = new byte[length];
            for (int i = 0; i < length; i++)
            {
                comment[i] = (byte)f.Take(8);
            }

            node.Add(f.Span("Comment", start, Encoding.Latin1.GetString(comment), Explain.Comment));
        }

        if (channels == 0)
        {
            report(Severity.Warning, "aac.pce-without-channels", "The program config element defines no channels.", node);
        }

        return channels;
    }

    // The channels the element's front, side, back and LFE lists give.
    public static PceChannels Channels(List<(bool IsPair, int Tag)> front, List<(bool IsPair, int Tag)> side, List<(bool IsPair, int Tag)> back, List<int> lfeTags)
    {
        var elements = new List<int>();
        foreach ((bool isPair, int tag) in front.Concat(side).Concat(back))
        {
            if (isPair)
            {
                elements.Add((BlockRecord.KindPairFirst << 8) | tag);
                elements.Add((BlockRecord.KindPairSecond << 8) | tag);
            }
            else
            {
                elements.Add((BlockRecord.KindSingle << 8) | tag);
            }
        }

        elements.AddRange(lfeTags.Select(tag => (BlockRecord.KindLfe << 8) | tag));
        return new PceChannels(Speakers([.. front.Select(e => e.IsPair)], [.. side.Select(e => e.IsPair)], [.. back.Select(e => e.IsPair)], lfeTags.Count), [.. elements]);
    }

    private static List<Speaker> Speakers(List<bool> front, List<bool> side, List<bool> back, int lfe)
    {
        var speakers = new List<Speaker>();
        bool hasCenter = front is [false, ..] && (front.Count(p => !p) % 2 == 1 || front is not [_, false, ..]);
        List<bool> frontUnits = Pairs(front, hasCenter ? 1 : 0), sideUnits = Pairs(side, 0), backUnits = Pairs(back, 0);
        Speaker[] frontPairs = frontUnits.Count(p => p) >= 2
            ? [Speaker.FrontLeftOfCenter, Speaker.FrontRightOfCenter, Speaker.FrontLeft, Speaker.FrontRight, Speaker.FrontLeftWide, Speaker.FrontRightWide]
            : [Speaker.FrontLeft, Speaker.FrontRight];
        Add(front, frontUnits, i => i == 0 && hasCenter ? Speaker.FrontCenter : Speaker.Discrete, frontPairs);
        Add(side, sideUnits, _ => Speaker.Discrete, [Speaker.SideLeft, Speaker.SideRight]);
        Speaker[] backPairs = backUnits.Count(p => p) >= 2 && !sideUnits.Any(p => p)
            ? [Speaker.SideLeft, Speaker.SideRight, Speaker.BackLeft, Speaker.BackRight]
            : [Speaker.BackLeft, Speaker.BackRight];
        Add(back, backUnits, i => i == backUnits.Count - 1 && backUnits.Take(i).All(p => p) ? Speaker.BackCenter : Speaker.Discrete, backPairs);
        speakers.AddRange(Enumerable.Range(0, lfe).Select(i => i switch { 0 => Speaker.LowFrequency, 1 => Speaker.LowFrequency2, _ => Speaker.Discrete }));
        return speakers;

        // The list's elements from first on as pairs (a channel pair element, or two neighboring single channel elements) and single elements; those before first are single.
        static List<bool> Pairs(List<bool> list, int first)
        {
            var units = new List<bool>(list.Take(first));
            for (int i = first; i < list.Count; i++)
            {
                bool isTwo = !list[i] && i + 1 < list.Count && !list[i + 1];
                units.Add(list[i] || isTwo);
                i += isTwo ? 1 : 0;
            }

            return units;
        }

        // The speakers of the list's channels in element order. single gives a single element's speaker by its index in units; pairs the speakers of the pairs in order.
        void Add(List<bool> list, List<bool> units, Func<int, Speaker> single, Speaker[] pairs)
        {
            int element = 0;
            int pair = 0;
            for (int i = 0; i < units.Count; i++)
            {
                if (!units[i])
                {
                    speakers.Add(single(i));
                    element++;
                    continue;
                }

                bool named = (2 * pair) + 1 < pairs.Length;
                speakers.Add(named ? pairs[2 * pair] : Speaker.Discrete);
                speakers.Add(named ? pairs[(2 * pair) + 1] : Speaker.Discrete);
                pair++;

                // A pair is one channel pair element, or two single channel elements.
                element += list[element] ? 1 : 2;
            }
        }
    }
}
