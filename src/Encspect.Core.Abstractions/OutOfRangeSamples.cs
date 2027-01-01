using System.Runtime.CompilerServices;

namespace Encspect.Core;

// What a sample outside the depth is written as.
public enum OutOfRangeRule
{
    // Its low bits, sign-extended.
    LowBits,

    // The nearer end of the depth's range, as Microsoft's WMA Lossless decoder writes it: the format stores no checksum over decoded audio that would say otherwise.
    Clamp,

    // The nearer end of the depth's range, as Clamp, where no decoder of the format's maker is known to say so: DTS-HD's lossless extension, which FFmpeg's decoder
    // saturates the same way (crosscheck_dts_fixtures.py, out-of-range).
    Saturate,

    // As the Monkey's Audio SDK writes a 24-bit sample of a mono or stereo file, which is what its frame CRC covers (Prepare.cpp): the low 24 bits, with bit 23 set
    // where the value is negative.
    KeepSign24,
}

// The rule a lossless decoder applies to a sample that left the stream's bit depth, as FLAC's does (docs/formats/flac.md, "Decoding"): the output holds its low bits,
// sign-extended (the two other rules are OutOfRangeRule's), and one warning per stream counts the samples and points at the unit of the first. It is no checksum failure; a decoder whose
// format has no checksum that vouches for the samples leaves the unit out of the measurements itself. A decoder keeps one per stream. The scan is one OR over a unit's output, so a stream that keeps to its depth pays no more than that and its work needs no charge of its own.
public sealed class OutOfRangeSamples(OutOfRangeRule rule = OutOfRangeRule.LowBits)
{
    private long _count;
    private Node? _first;
    private string _where = "";

    // The samples confined so far.
    public long Count => _count;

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

                if (rule is OutOfRangeRule.Clamp or OutOfRangeRule.Saturate)
                {
                    confined = channel[i] < 0 ? int.MinValue >> shift : int.MaxValue >> shift;
                }

                else if (rule == OutOfRangeRule.KeepSign24 && channel[i] < 0)
                {
                    confined = channel[i] | unchecked((int)0xFF800000);
                }

                channel[i] = confined;
                // The channels are scanned one after the other: the first sample is the one of the earliest unit, and within it of the lowest channel.
                Add(position + i, firstChannel + c, frame, unit);
            }
        }
    }

    // Counts a sample that a decoder found outside the depth itself, as one that did not fit 32 bits: the sample at `position` of the stream's channel
    // `channel`, in the frame's node or `unit`. Calls come in the order of the stream's units.
    public void Add(long position, int channel, in CodedFrame frame, Node? unit = null)
    {
        if (_count++ == 0)
        {
            _first = unit ?? UnitNode(frame);
            _where = $"at sample position {Counts.Number(position)} of channel {channel + 1}";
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
            $"{Counts.Of(_count, "decoded sample", "decoded samples")} outside the {Counts.Number(bits)} bits per sample that {statedBy}; the first is {_where}, in the {unit} this finding points to. {Written(bits)}",
            _first, (int)Math.Min(_count, int.MaxValue));
    }

    private string Written(int bits) => rule switch
    {
        OutOfRangeRule.Saturate => $"The decoder limits them to the range of {Counts.Number(bits)} bits.",
        OutOfRangeRule.Clamp => $"The decoder limits them to the range of {Counts.Number(bits)} bits, as Microsoft's decoder does.",
        OutOfRangeRule.KeepSign24 => "The decoder writes them as the Monkey's Audio SDK does, which is what the frame CRC covers: their low 24 bits, with bit 23 set where the value is negative.",
        _ => $"The decoder writes their low {Counts.Number(bits)} bits, sign-extended.",
    };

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
