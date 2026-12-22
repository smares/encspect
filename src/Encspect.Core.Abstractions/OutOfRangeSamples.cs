using System.Runtime.CompilerServices;

namespace Encspect.Core;

// What a sample outside the depth is written as.
public enum OutOfRangeRule
{
    // Its low bits, sign-extended.
    LowBits,

    // The nearer end of the depth's range, as Microsoft's WMA Lossless decoder writes it: the format stores no checksum over decoded audio that would say otherwise.
    Clamp,
}

// The rule a lossless decoder applies to a sample that left the stream's bit depth, as FLAC's does (docs/formats/flac.md, "Decoding"): the output holds its low bits,
// sign-extended (the two other rules are OutOfRangeRule's), and one warning per stream counts the samples and points at the unit of the first. It is no checksum failure, so nothing is withheld. A decoder keeps one
// per stream. The scan is one OR over a unit's output, so a stream that keeps to its depth pays no more than that and its work needs no charge of its own.
public sealed class OutOfRangeSamples(OutOfRangeRule rule = OutOfRangeRule.LowBits)
{
    private long _count;
    private Node? _first;
    private string _where = "";

    // Confines the planar output of one unit: n samples of each channel, channel c from c * stride, the first at sample position `position`. Where a unit holds
    // only some of the stream's channels, `firstChannel` is the stream's channel of the first; where its node is not the frame's, `unit` is that node.
    public void Confine(Span<int> planar, int stride, int channels, int n, int bits, long position, in CodedFrame frame, int firstChannel = 0, Node? unit = null)
    {
        if (bits >= 32)
        {
            return;
        }

        int shift = 32 - bits;
        for (int c = 0; c < channels; c++)
        {
            Span<int> channel = planar.Slice(c * stride, n);
            if (!AnyOutside(channel, shift))
            {
                continue;
            }

            for (int i = 0; i < n; i++)
            {
                int confined = (channel[i] << shift) >> shift;
                if (confined == channel[i])
                {
                    continue;
                }

                if (rule == OutOfRangeRule.Clamp)
                {
                    confined = channel[i] < 0 ? int.MinValue >> shift : int.MaxValue >> shift;
                }

                channel[i] = confined;
                // The channels are scanned one after the other: the first sample is the one of the earliest unit, and within it of the lowest channel.
                if (_count++ == 0)
                {
                    _first = unit ?? UnitNode(frame);
                    _where = $"at sample position {position + i} of channel {firstChannel + c + 1}";
                }
            }
        }
    }

    // The stream's one finding, where any sample left the depth: `statedBy` names what states the depth and `unit` the node of the first such sample.
    public void Report(DecodeContext context, string code, int bits, string statedBy, string unit)
    {
        if (_count == 0)
        {
            return;
        }

        context.AddFinding(Severity.Warning, code,
            $"{Counts.Of(_count, "decoded sample", "decoded samples")} outside the {bits} bits per sample that {statedBy}; the first is {_where}, in the {unit} this finding points to. {(rule == OutOfRangeRule.Clamp ? $"The decoder limits them to the range of {bits} bits, as Microsoft's decoder does." : $"The decoder writes their low {bits} bits, sign-extended.")}",
            _first, (int)Math.Min(_count, int.MaxValue));
    }

    // Equal in name, offset and length to the parser's node of the unit.
    private static Node UnitNode(in CodedFrame frame)
    {
        if (frame.Node is { } node)
        {
            return node;
        }

        MappedBytes bytes = frame.Bytes;
        IReadOnlyList<ByteRange> ranges = bytes.FileRanges();
        return new Node(frame.NodeName, bytes.FileStart, bytes.FileEnd - bytes.FileStart) { Ranges = ranges.Count > 1 ? ranges : null };
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static bool AnyOutside(ReadOnlySpan<int> samples, int shift)
    {
        int differs = 0;
        foreach (int v in samples)
        {
            differs |= v ^ ((v << shift) >> shift);
        }

        return differs != 0;
    }
}
