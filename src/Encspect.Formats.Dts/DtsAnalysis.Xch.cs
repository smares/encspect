using Encspect.Core;

namespace Encspect.Formats.Dts;

// The walk over a unit's subframes, the core's and XCh's, and the choice of the stream's decode session (docs/design/lossy-decoders.md, "DTS XCh").
internal sealed partial class DtsAnalysis
{
    // The frames that a stream whose headers say XCh waits at most for one that holds it, before its session takes the core alone.
    private const int MaxWaitingFrames = 4;

    private readonly SubframeWalker _walker = new();

    private readonly XllWalker _xllWalker = new();

    // A unit was lost after the last waiting frame.
    private bool _isWaitingGap;

    // A core frame that is decoded once the session is chosen: its bytes and headers, kept only where the walk can start.
    internal sealed record WaitingFrame(Region Region, UnitLayout Layout, int Samples, byte[]? Packed, CoreAudioHeader? Audio, int Start, int End, bool FailsCheck, bool FollowsGap);

    // The unit being added lies in a packet that fails the container's checksum (MappedBytes.FailsChecksum): the core frame is handed to the decoder as failing its check.
    public bool FailsContainerCheck { get; set; }

    // The entropy pass over the subframes of the unit's core frame and of its XCh extension, in every analysis; what it finds wrong is a finding on the audio data.
    private void WalkSubframes(UnitFacts facts, byte[]? packed, UnitLayout layout, Region region)
    {
        DtsStream stream = _current!;
        if (facts.Extension == CoreExtension.Xch && !Tables.IsEs(facts.Pcmr) && Tables.SourceResolution(facts.Pcmr) > 0)
        {
            OnIssue(Issue.XchWithoutEsFlag, "Source PCM Resolution", facts.PcmrStart, facts.PcmrStart + 3, string.Empty, false);
        }

        bool waits = false;
        if (stream.Feed is null && stream.Key.HasCore && facts.HasCore)
        {
            // The session starts with the stream's first core frame, whether or not its header can be read: the channels are those of the key. Where the headers say XCh
            // and the frame holds none that can be read, the choice waits for a frame that does, so that the channels do not depend on one damaged frame.
            bool hasPair = HasSurroundPair(stream.Key.Amode);
            bool readsXch = hasPair && CanReadXch(facts, packed);
            bool lacksXch = hasPair && stream.Key.ClaimsXch && !readsXch;
            waits = lacksXch && stream.Waiting.Count < MaxWaitingFrames;
            if (!waits)
            {
                stream.IsCoreOnly = lacksXch;
                StartSession(stream, region, layout, facts.PrimaryChannels, readsXch);
            }
        }

        bool isWhole = !layout.IsCut && !layout.IsTruncated;
        if (packed is null || facts.Audio is not { } audio || facts.CoreDataEnd <= facts.CoreDataStart)
        {
            // A core frame the walk cannot start (the header runs past the data) is lost to the decoder; a unit without a core has no audio to decode.
            if (waits)
            {
                Wait(stream, new WaitingFrame(region, layout, facts.Core.Samples, null, null, 0, 0, false, false), facts);
            }
            else if (facts.HasCore)
            {
                stream.Feed?.Frame(layout.Offset, layout.Length, facts.Core.Samples, false);
            }

            return;
        }

        if (waits)
        {
            byte[] kept = packed.AsSpan(0, Math.Min(packed.Length, ((facts.CoreDataEnd + 7) / 8) + 8)).ToArray();
            Wait(stream, new WaitingFrame(region, layout, facts.Core.Samples, isWhole ? kept : null, audio, facts.CoreDataStart, facts.CoreDataEnd, FailsContainerCheck, false), facts);
        }

        DecodeFeed? feed = stream.Feed;
        CoreAudioHeader? withXch = facts.XchAudio is { Channels: 1 } xch ? audio.With(xch) : null;
        // The planes have XCh's channel where the session decodes it; a frame whose XCh cannot be read then has the wrong number of channels and is lent none.
        CoreAudioHeader header = feed is { HasCenterSurround: true } && withXch is not null ? withXch : audio;
        SampleBuffers lent = feed is { IsDecoding: true } && isWhole ? feed.Lend(header) : default;
        SubframeWalk walk = _walker.Walk(packed, facts.CoreDataStart, facts.CoreDataEnd, header, lent, audio.Channels, Cancellation);
        facts.Walk = walk;

        SubframeWalk? extension = null;
        if (walk.IsComplete && walk.Samples == audio.Blocks && withXch is not null)
        {
            extension = _walker.WalkExtension(packed, facts.XchDataStart, facts.XchDataEnd, withXch, header == withXch ? lent : default, audio.Channels, Cancellation);
            if (extension.IsComplete)
            {
                walk.Subbands = Math.Max(walk.Subbands, extension.Subbands);
                walk.TransientMask |= extension.TransientMask;
                walk.Transients += extension.Transients;
            }
        }

        // The decoder reads what the walk stored, whole frames only: the subframes' samples must be those the header counts.
        if (!waits)
        {
            bool isWalked = !lent.IsEmpty && walk.IsComplete && walk.Samples == audio.Blocks && (feed is not { HasCenterSurround: true } || extension is { IsComplete: true });
            feed?.Frame(layout.Offset, layout.Length, facts.Core.Samples, isWalked, FailsContainerCheck);
        }

        if (!isWhole)
        {
            return;
        }

        Report(walk, "Core Audio Data", facts.CoreDataStart, facts.CoreDataEnd, "subframe");
        if (extension is not null)
        {
            Report(extension, "Extension Audio Data", facts.XchDataStart, facts.XchDataEnd, "XCh subframe");
        }
        else if (facts.XchAudio is { Channels: not 1 and var channels })
        {
            OnIssue(Issue.SubframeInvalid, "Extension Audio Data", facts.XchDataStart, facts.XchDataEnd, $"XCh's audio header counts {Counts.Of(channels, "channel", "channels")}, where the extension holds one (6.4.1)", false);
        }
    }

    // Whether the frame's XCh can be read to its end: the choice of the session waits for such a frame, not for its sync word alone.
    private bool CanReadXch(UnitFacts facts, byte[]? packed)
    {
        if (packed is null || facts.Audio is not { } audio || facts.CoreDataEnd <= facts.CoreDataStart || facts.XchAudio is not { Channels: 1 } xch)
        {
            return false;
        }

        SubframeWalk core = _walker.Walk(packed, facts.CoreDataStart, facts.CoreDataEnd, audio, default, audio.Channels, Cancellation);
        return core.IsComplete && core.Samples == audio.Blocks
            && _walker.WalkExtension(packed, facts.XchDataStart, facts.XchDataEnd, audio.With(xch), default, audio.Channels, Cancellation).IsComplete;
    }

    private void Report(SubframeWalk walk, string field, int start, int end, string unit)
    {
        if (walk.Problem == WalkProblem.None)
        {
            return;
        }

        Issue issue = walk.Problem switch
        {
            WalkProblem.Sync => Issue.SubframeSync,
            WalkProblem.Overrun => Issue.SubframeOverrun,
            WalkProblem.Partial => Issue.SubframePartial,
            _ => Issue.SubframeInvalid,
        };
        OnIssue(issue, field, start, end, $"{unit} {Counts.Number(walk.ProblemSubframe + 1)}: {walk.ProblemDetail}", false);
    }

    // The surround pair that XCh's center surround is taken out of (AMODE 8 and 9, Table 5-4).
    private static bool HasSurroundPair(int amode) => amode is 8 or 9;

    private void Wait(DtsStream stream, WaitingFrame frame, UnitFacts facts)
    {
        if (stream.Waiting.Count == 0)
        {
            stream.IsAfterLoss = _hasLoss || _streams.Count > 1;
            _isWaitingGap = false;
        }

        stream.Waiting.Add(frame with { FollowsGap = _isWaitingGap });
        _isWaitingGap = false;
    }

    // A stream that ends while it waits for XCh, its headers saying it and no frame holding one that can be read, is decoded as its core.
    private void StartCoreSession()
    {
        if (_current is { Feed: null, Waiting: [var first, ..] } stream)
        {
            StartSession(stream, first.Region, first.Layout, 0, false);
        }
    }

    private void StartSession(DtsStream stream, Region region, UnitLayout layout, int headerChannels, bool hasCenterSurround)
    {
        int primary = Tables.CoreChannels(stream.Key.Amode) is > 0 and var channels ? channels : Math.Max(1, headerChannels);
        var feed = new DecodeFeed(_context, region.Node ?? _fallbackStream ?? new Node("DTS", layout.Offset, layout.Length) { Kind = NodeKind.Stream }, stream.Key.Amode, Math.Min(primary, 8), hasCenterSurround, stream.Key.HasLfe, stream.Key.SampleRate);
        stream.Feed = feed;
        if (stream.Waiting.Count > 0 ? stream.IsAfterLoss : _hasLoss || _streams.Count > 1)
        {
            feed.Gap();
        }

        foreach (WaitingFrame waiting in stream.Waiting)
        {
            if (waiting.FollowsGap)
            {
                feed.Gap();
            }

            // With XCh the waiting frames are lost: none of them holds it.
            SampleBuffers lent = !hasCenterSurround && feed.IsDecoding && waiting.Packed is not null ? feed.Lend(waiting.Audio!) : default;
            bool isWalked = false;
            if (!lent.IsEmpty)
            {
                SubframeWalk walk = _walker.Walk(waiting.Packed!, waiting.Start, waiting.End, waiting.Audio!, lent, waiting.Audio!.Channels, Cancellation);
                isWalked = walk.IsComplete && walk.Samples == waiting.Audio.Blocks;
            }

            feed.Frame(waiting.Layout.Offset, waiting.Layout.Length, waiting.Samples, isWalked, waiting.FailsCheck);
        }

        if (_isWaitingGap)
        {
            feed.Gap();
            _isWaitingGap = false;
        }

        stream.Waiting.Clear();
    }
}
