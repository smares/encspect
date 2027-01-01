using System.Numerics;
using Encspect.Core;

namespace Encspect.Formats.Dts;

// The feeding of the decoder of the lossless extension for one stream (docs/design/dts-xll-decoding.md), beside DecodeFeed: a stream has one of the two sessions. The
// channel sets' figures are those of the stream's first decodable frame; a frame with others is handed unreadable. The source resolution is none of them: it changes
// from frame to frame in real streams, and only the shift to the storage width follows it. Positions count samples at the sets' sampling frequency.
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

    // The core the stream's channels are built on, null where it has none that is reconstructed.
    public XllCoreShape? Core => _shape?.Core;

    // For sets that XllSupport accepts; speakers is the asset's mask, used where the sets name none.
    public static XllFeed Decoding(AnalysisContext context, Node stream, IReadOnlyList<XllSetFacts> sets, int speakers, XllCoreShape? core)
    {
        XllShape shape = XllShape.Of(sets, speakers) with { Core = core };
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

    // Whether the core the session reconstructs serves these sets, which the core's own checks (XllSupport) have passed: at the same sampling frequency, with the planes
    // the channels coded against it ask for.
    public bool FitsCore(XllCoreFacts core, IReadOnlyList<XllSetFacts> sets) =>
        _shape?.Core is { } mine && XllSupport.CoreShape(core, sets) is { } other && mine.Primary == other.Primary && mine.IsDoubled == other.IsDoubled
        && XllSupport.CoreChannels(core, sets) is { } map && map.All(c => c < mine.Primary || mine.HasLfe);

    // The lent planes for a frame of samples per channel, empty where nothing is decoded: those of the lossless channels, then, where the session has a core and
    // coreSubframes is above 0, those of the core's channels.
    public SampleBuffers Lend(int samples, int coreSubframes = 0)
    {
        if (_shape is null || !_session.IsDecoding)
        {
            return default;
        }

        XllCoreShape? core = coreSubframes > 0 ? _shape.Core : null;
        int stride = Math.Max(XllLentLayout.Stride(samples), core is null ? 0 : LentLayout.Stride(coreSubframes));
        return _session.Lend(stride, _shape.Channels + (core?.Planes ?? 0));
    }

    // The core's planes among the lent ones, empty where there are none.
    public SampleBuffers CorePlanes(in SampleBuffers lent) =>
        _shape?.Core is not { } core || lent.IsEmpty || lent.Channels < _shape.Channels + core.Planes
            ? default
            : new SampleBuffers(lent.Narrow.Slice(_shape.Channels * lent.Stride, core.Planes * lent.Stride), default, core.Planes, lent.Stride);

    // What the parser adds to the planes of a frame that is handed on: for each lossless channel the core channel it is added to, and for the first plane whether the
    // core's planes hold the frame and whether the container's check fails.
    public void SetCore(in SampleBuffers lent, IReadOnlyList<int>? map, bool isCoreRead, bool failsContainerCheck, bool isExtensionLost = false)
    {
        if (_shape is null || lent.IsEmpty)
        {
            return;
        }

        for (int plane = 0; plane < _shape.Channels; plane++)
        {
            lent.Channel(plane)[XllLentLayout.CoreChannel] = map is null ? 0 : map[plane] + 1;
        }

        lent.Channel(0)[XllLentLayout.CoreState] = (isCoreRead ? XllLentLayout.CoreRead : 0) | (failsContainerCheck ? XllLentLayout.ContainerFailed : 0)
            | (isExtensionLost ? XllLentLayout.ExtensionLost : 0);
    }

    public void Gap() => _pendingGap = true;

    // Hands a unit to the decoder: walked from the values the planes hold, or unreadable. samples counts at the sets' sampling frequency.
    // isStateOnly: the lossless frame is not decoded but the core's planes hold the frame, which the decoder takes for its state and writes nothing of.
    public void Frame(long offset, int length, int samples, bool isWalked, bool failsChecksum = false, bool isStateOnly = false)
    {
        long first = _next;
        _next += samples;
        if (!_session.IsDecoding)
        {
            _pendingGap |= !isWalked;
            return;
        }

        MappedBytes bytes = MappedBytes.Opaque(ReadOnlyMemory<byte>.Empty, offset, offset + length);
        if (isStateOnly)
        {
            _session.Decode(new CodedFrame(bytes, "Frame", first, samples) { IsWalked = true, IsStateOnly = true, FollowsGap = _pendingGap });
            _pendingGap = false;
            return;
        }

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
internal sealed record XllShape(int SampleRate, int StorageWidth, IReadOnlyList<int> SetChannels, IReadOnlyList<int> Output, IReadOnlyList<Speaker>? Layout)
{
    public XllCoreShape? Core { get; init; }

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

        return new XllShape(sets[0].SampleRate, sets[0].StorageWidth, [.. sets.Select(s => s.Channels)], output, layout);
    }

    public bool Matches(XllShape other) =>
        SampleRate == other.SampleRate && StorageWidth == other.StorageWidth
        && SetChannels.SequenceEqual(other.SetChannels) && Output.SequenceEqual(other.Output);
}
