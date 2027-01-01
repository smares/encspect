using Encspect.Core;

namespace Encspect.Formats.Dts;

// The feeding of the decoder for one stream (docs/design/lossy-decoders.md, "The parser and decoder split"): every core frame is walked whether or not anything is decoded, and
// where a session decodes, the walked values are lent to it. A frame the walk cannot read, one that is cut and one whose subframes do not hold the samples the header counts is
// handed unreadable. The stream's frames are those of one configuration, so they have one number of channels.
internal sealed class DecodeFeed
{
    public const string CodecId = "dts";

    private readonly IDecodeSession _session;
    private long _next;
    private bool _pendingGap;

    // The stream's channels: the primary channels its arrangement has (or the unit's header counts, for a user defined arrangement), XCh's center surround where the session
    // decodes it, and the LFE channel where the key has one.
    public DecodeFeed(AnalysisContext context, Node stream, int amode, int primary, bool hasCenterSurround, bool hasX96, bool hasLfe, int sampleRate)
    {
        HasX96 = hasX96;
        HasCenterSurround = hasCenterSurround;
        Channels = primary + (hasCenterSurround ? 1 : 0) + (hasLfe ? 1 : 0);
        Positions = [.. Layouts.Arrangement(amode)];
        if (Positions.Count != primary)
        {
            Positions = [.. Enumerable.Repeat(Position.None, primary)];
        }

        if (hasCenterSurround)
        {
            Positions.Add(Position.CenterSurround);
        }

        if (hasLfe)
        {
            Positions.Add(Position.Lfe);
        }

        _session = context.StartDecoding(CodecId, new DecodeSetup
        {
            Stream = stream,
            Channels = Channels,
            BitsPerSample = 32,
            IsLossy = true,
            Shared = new DecodeShared(hasX96 ? 2 * sampleRate : sampleRate, Positions, amode, hasX96),
        });
        WasDecoding = _session.IsDecoding;
    }

    public int Channels { get; }

    // The session's channels include XCh's center surround.
    public bool HasCenterSurround { get; }

    // The session decodes at twice the core's rate, with X96.
    public bool HasX96 { get; }

    // Decoding was asked for and the session started: there is output.
    public bool WasDecoding { get; }

    private List<Position> Positions { get; }

    public bool IsDecoding => _session.IsDecoding;

    // The lent planes for a frame of this audio header, empty where nothing is decoded or the frame has other channels than the stream.
    public SampleBuffers Lend(CoreAudioHeader a, bool hasXbr)
    {
        int channels = a.Channels + (a.Lff > 0 ? 1 : 0);
        if (!_session.IsDecoding || channels != Channels)
        {
            return default;
        }

        SampleBuffers lent = _session.Lend(LentLayout.Stride(a.Subframes, HasX96, hasXbr && !HasX96), channels);
        // Nothing of X96 is there until its walk reaches the end.
        for (int channel = 0; HasX96 && channel < a.Channels; channel++)
        {
            lent.Channel(channel)[LentLayout.X96Start(a.Subframes)] = 0;
        }

        return lent;
    }

    // A frame was lost before the next one: it follows a gap.
    public void Gap() => _pendingGap = true;

    // failsChecksum: the container's check over the frame's packet fails; a core frame has no check of its own that is compared.
    // Hands the unit to the decoder: walked from the values the planes hold, or unreadable. samples counts at the core rate, which the feed doubles for X96.
    public void Frame(long offset, int length, int samples, bool isWalked, bool failsChecksum = false)
    {
        samples *= HasX96 ? 2 : 1;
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

    // stored: the checksum words of the stream's lossless frames, which the core's decoder does not look at.
    public StreamVerification? Finish(IReadOnlyList<ChecksumTally> stored) => _session.Finish(stored);
}

// What the parser tells the decoder that no frame carries: the core's sampling frequency and whether the output is at twice it, the speakers of the channels it outputs, in order, and the stream's channel arrangement (AMODE).
internal sealed record DecodeShared(int SampleRate, IReadOnlyList<Position> Positions, int Amode, bool HasX96);
