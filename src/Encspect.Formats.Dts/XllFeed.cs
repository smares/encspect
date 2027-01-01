using System.Numerics;
using Encspect.Core;

namespace Encspect.Formats.Dts;

// The feeding of the decoder of the lossless extension for one stream (docs/design/dts-xll-decoding.md), beside DecodeFeed: a stream has one of the two sessions. The
// channel sets' figures are those of the stream's first decodable frame; a frame with others is handed unreadable. Positions count samples at the sets' sampling frequency.
internal sealed class XllFeed
{
    public const string CodecId = "dts-xll";

    private readonly IDecodeSession _session;
    private readonly XllShape? _shape;
    private long _next;
    private bool _pendingGap;

    // A session that decodes sets like these, or one that only says why the stream is not decoded.
    private XllFeed(IDecodeSession session, XllShape? shape)
    {
        _session = session;
        _shape = shape;
    }

    public bool IsDecoding => _session.IsDecoding;

    public int SampleRate => _shape?.SampleRate ?? 0;

    // For sets that XllSupport accepts; speakers is the asset's mask, used where the sets name none.
    public static XllFeed Decoding(AnalysisContext context, Node stream, IReadOnlyList<XllSetFacts> sets, int speakers)
    {
        XllShape shape = XllShape.Of(sets, speakers);
        return new XllFeed(context.StartDecoding(CodecId, new DecodeSetup
        {
            Stream = stream,
            Channels = shape.Channels,
            BitsPerSample = shape.StorageWidth,
            Shared = shape,
        }), shape);
    }

    public static XllFeed Refused(AnalysisContext context, Node stream, int channels, string reason) =>
        new(context.StartDecoding(CodecId, new DecodeSetup { Stream = stream, Channels = Math.Max(1, channels), BitsPerSample = 24, Refusal = reason }), null);

    public bool Matches(IReadOnlyList<XllSetFacts> sets, int speakers) => _shape is not null && _shape.Matches(XllShape.Of(sets, speakers));

    // The lent planes for a frame of samples per channel, empty where nothing is decoded.
    public SampleBuffers Lend(int samples) => _shape is null || !_session.IsDecoding ? default : _session.Lend(XllLentLayout.Stride(samples), _shape.Channels);

    public void Gap() => _pendingGap = true;

    // Hands a unit to the decoder: walked from the values the planes hold, or unreadable. samples counts at the sets' sampling frequency.
    public void Frame(long offset, int length, int samples, bool isWalked, bool failsChecksum = false)
    {
        long first = _next;
        _next += samples;
        if (!_session.IsDecoding)
        {
            _pendingGap |= !isWalked;
            return;
        }

        MappedBytes bytes = MappedBytes.Opaque(ReadOnlyMemory<byte>.Empty, offset, offset + length);
        if (!isWalked)
        {
            _session.Decode(new CodedFrame(bytes, "Frame", first, samples) { IsUnreadable = true });
            _pendingGap = true;
            return;
        }

        _session.Decode(new CodedFrame(bytes, "Frame", first, samples) { IsWalked = true, FollowsGap = _pendingGap, FailsChecksum = failsChecksum });
        _pendingGap = false;
    }

    public StreamVerification Finish(IReadOnlyList<ChecksumTally> stored) => _session.Finish(stored);
}

// The channels a decoded stream has: the sets' channels in the order of the sets, each at its place in the output, with the figures all sets share.
internal sealed record XllShape(int SampleRate, int Resolution, int StorageWidth, IReadOnlyList<int> SetChannels, IReadOnlyList<int> Output, IReadOnlyList<Speaker>? Layout)
{
    public int Channels => Output.Count;

    // The output order is that of the speaker bits of the sets' masks (Table 6-22), which is the order of the layout the analyzer reports; where the masks do not name
    // every channel once, the channels stay in the sets' order.
    public static XllShape Of(IReadOnlyList<XllSetFacts> sets, int speakers)
    {
        int channels = sets.Sum(s => s.Channels);
        uint mask = 0;
        foreach (XllSetFacts set in sets)
        {
            mask |= set.HasChannelMask ? set.ChannelMask : 0;
        }

        var output = new int[channels];
        IReadOnlyList<Speaker>? layout = null;
        if (sets.All(s => s.HasChannelMask && BitOperations.PopCount(s.ChannelMask) == s.Channels) && BitOperations.PopCount(mask) == channels)
        {
            int channel = 0;
            foreach (XllSetFacts set in sets)
            {
                for (uint left = set.ChannelMask; left != 0; left &= left - 1)
                {
                    output[channel++] = BitOperations.PopCount(mask & ((left & (0 - left)) - 1));
                }
            }

            layout = Layouts.Speakers(Layouts.SpeakerMask(mask));
        }
        else
        {
            for (int channel = 0; channel < channels; channel++)
            {
                output[channel] = channel;
            }

            List<Position> positions = Layouts.Mask(speakers);
            if (positions.Count == channels)
            {
                layout = Layouts.Speakers(positions);
            }
        }

        return new XllShape(sets[0].SampleRate, sets[0].Resolution, sets[0].StorageWidth, [.. sets.Select(s => s.Channels)], output, layout);
    }

    public bool Matches(XllShape other) =>
        SampleRate == other.SampleRate && Resolution == other.Resolution && StorageWidth == other.StorageWidth
        && SetChannels.SequenceEqual(other.SetChannels) && Output.SequenceEqual(other.Output);
}
