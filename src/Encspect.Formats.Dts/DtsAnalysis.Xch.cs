using Encspect.Core;

namespace Encspect.Formats.Dts;

// The walk over a unit's subframes, the core's, XCh's and X96's, and the stream's core session (docs/design/lossy-decoders.md, "DTS XCh"; docs/design/dts-extension-decoders.md).
internal sealed partial class DtsAnalysis
{
    // The units a stream waits at most, before it takes its core's decoder, for what its session is chosen by: lossless headers that can be read, and XCh that can be
    // read where the frame headers say XCh, or X96 likewise.
    private const int MaxWaitingUnits = 4;

    private readonly SubframeWalker _walker = new();

    private readonly XllWalker _xllWalker = new();

    // The unit being added lies in a packet that fails the container's checksum (MappedBytes.FailsChecksum): the core frame is handed to the decoder as failing its check.
    public bool FailsContainerCheck { get; set; }

    // The entropy pass over the subframes of the unit's core frame and of its XCh or X96 extension, in every analysis; what it finds wrong is a finding on the audio data.
    // lossless: the lent planes of a lossless session whose core was walked into them, empty otherwise; isCoreRead: the walk filled its planes with the whole frame;
    // isExtensionLost: with the core's own channels, and not XCh's, which the session has.
    private void WalkSubframes(UnitFacts facts, byte[]? packed, UnitLayout layout, Region region, ISource source, out SampleBuffers lossless,
        out bool isCoreRead, out bool isExtensionLost, out bool isCoreWalked)
    {
        isCoreWalked = false;
        lossless = default;
        isCoreRead = false;
        isExtensionLost = false;
        DtsStream stream = _current!;
        LoadXbr(facts, layout, source);
        if (facts.Extension == CoreExtension.Xch && HasSurroundPair(stream.Key.Amode) && !Tables.IsEs(facts.Pcmr) && Tables.SourceResolution(facts.Pcmr) > 0)
        {
            OnIssue(Issue.XchWithoutEsFlag, "Source PCM Resolution", facts.PcmrStart, facts.PcmrStart + 3, string.Empty, false);
        }

        if (stream.Feed is null && stream.LosslessFeed is null && stream.Key.HasCore && facts.HasCore)
        {
            // The session starts with the stream's first core frame, whether or not its header can be read: the channels and the rate are those of the key. Where the
            // headers say XCh or X96 and no frame so far holds one that can be read, the choice waits for one that does, so that neither depends on one damaged frame.
            CoreExtension claim = stream.Key.Claim == CoreExtension.Xch && !HasSurroundPair(stream.Key.Amode) ? CoreExtension.None : stream.Key.Claim;
            bool readsUnit = claim != CoreExtension.None && CanAdd(claim, facts, packed);
            bool reads = readsUnit || stream.Passed.Any(unit => unit.ReadsExtension);
            bool lacks = claim != CoreExtension.None && !reads;
            if ((lacks || stream.IsAwaitingLossless) && stream.Passed.Count < MaxWaitingUnits)
            {
                bool followsGap = stream.IsLossPending || (stream.Passed.Count == 0 && StartsAfterLoss);
                stream.Passed.Add(new PassedUnit(facts, packed, layout, region, FailsContainerCheck, followsGap, readsUnit));
                stream.IsLossPending = false;
            }
            else
            {
                stream.IsCoreOnly = lacks;
                stream.Feed = CoreFeed(stream, StreamNode(region, layout), layout.Offset, facts.PrimaryChannels, reads ? claim : CoreExtension.None,
                    !reads ? null : readsUnit ? facts.XxchPlan : PassedPlan(stream));
            }
        }

        (SubframeWalk? walk, SubframeWalk? extension, SubframeWalk? x96, SubframeWalk? xbr, SubframeWalk? channelSet) = stream.LosslessFeed is { IsDecoding: true, Core: not null } session
            ? WalkSessionCore(session, facts, packed, layout, FailsContainerCheck, LosslessSamples(facts, session.SampleRate), out lossless, out isCoreRead, out isExtensionLost)
            : WalkCore(stream.Feed, facts, packed, layout, FailsContainerCheck, stream: stream);
        if (walk is null)
        {
            return;
        }

        facts.Walk = walk;
        // Whether the core can be read, decoding or not, for the lost samples of a lossless stream; its XCh likewise, which a lossless session walks with it.
        isCoreWalked = walk.IsComplete && walk.Samples == facts.Audio!.Blocks;
        if (stream.LosslessFeed?.Core is { HasCenterSurround: true })
        {
            isExtensionLost = isCoreWalked && extension is not { IsComplete: true };
        }

        if (facts.ClaimsXbr && facts.IsXbrAboveCoreBands)
        {
            stream.XbrNotAdded++;
        }

        // A session that adds XXCH's channels takes no frame whose XXCH it cannot add: the core's channels hold their downmix, so the frame is a gap.
        string? reason = facts.XxchUnsupported;
        if (reason is null && stream.Feed is { HasCenterSurround: false, Extension.Count: > 0 } added && facts.XxchPlan is { } other && !other.Positions.SequenceEqual(added.Extension))
        {
            reason = "other speaker positions than the stream's first XXCH";
        }

        if (reason is not null)
        {
            stream.XxchNotDecoded++;
            stream.XxchUnsupported ??= reason;
        }

        if (layout.IsCut || layout.IsTruncated)
        {
            return;
        }

        Report(walk, "Core Audio Data", facts.CoreDataStart, facts.CoreDataEnd, "subframe");
        if (xbr is not null)
        {
            Report(xbr, "Channel Set Data", facts.Xbr!.DataStart * 8, facts.Xbr.End * 8, "XBR subframe");
        }

        if (x96 is not null)
        {
            Report(x96, "Extension Audio Data", facts.X96DataStart, facts.X96DataEnd, "X96 subframe");
        }

        if (channelSet is not null)
        {
            Report(channelSet, "Channel Set Data", facts.XxchPlan!.DataStart, facts.XxchPlan.DataEnd, "XXCH subframe");
        }

        if (extension is not null)
        {
            Report(extension, "Extension Audio Data", facts.XchDataStart, facts.XchDataEnd, "XCh subframe");
        }
        else if (facts.XchAudio is { Channels: not 1 and var channels })
        {
            OnIssue(Issue.SubframeInvalid, "Extension Audio Data", facts.XchDataStart, facts.XchDataEnd, $"XCh's audio header counts {Counts.Of(channels, "channel", "channels")}, where the extension holds one (6.4.1)", false);
        }
    }

    // Walks the unit's core frame and its XCh or X96, into the planes of feed where it decodes, and hands the unit to it. Returns null for a core frame whose walk cannot
    // start (the header runs past the data), which is lost to the decoder; a unit without a core has no audio to decode. Without a session of the core's, planes are those
    // the core channels are walked into, empty where nothing takes them.
    private (SubframeWalk? Core, SubframeWalk? Xch, SubframeWalk? X96, SubframeWalk? Xbr, SubframeWalk? Xxch) WalkCore(DecodeFeed? feed, UnitFacts facts, byte[]? packed, UnitLayout layout, bool failsContainerCheck,
        SampleBuffers planes = default, bool hasCenterSurroundPlane = false, DtsStream? stream = null)
    {
        if (packed is null || facts.Audio is not { } audio || facts.CoreDataEnd <= facts.CoreDataStart)
        {
            if (facts.HasCore)
            {
                if (feed is not null)
                {
                    CountUnread(stream, facts, !layout.IsCut && !layout.IsTruncated);
                    feed.Frame(layout.Offset, layout.Length, facts.Core.Samples, false);
                }
            }

            return (null, null, null, null, null);
        }

        bool isWhole = !layout.IsCut && !layout.IsTruncated;
        CoreAudioHeader? withXch = facts.XchAudio is { Channels: 1 } xch ? audio.With(xch) : null;
        XxchPlan? xxch = facts.XxchPlan;
        // The planes have the extension's channels where the session decodes them; a frame whose extension cannot be read, or has other channels, then has the wrong
        // number of channels and is lent none.
        CoreAudioHeader header = (hasCenterSurroundPlane || feed is { HasCenterSurround: true }) && withXch is not null ? withXch
            : feed is { HasCenterSurround: false, Extension.Count: > 0 } && xxch is not null && xxch.Positions.SequenceEqual(feed.Extension) ? audio.With(xxch.Audio)
            : audio;
        SampleBuffers lent = feed is { IsDecoding: true } && isWhole ? feed.Lend(header, facts.Xbr is not null) : planes;
        SubframeWalk walk = _walker.Walk(packed, facts.CoreDataStart, facts.CoreDataEnd, header, lent, audio.Channels, Cancellation);
        SubframeWalk? extension = null;
        SubframeWalk? x96 = null;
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

        // XXCH's channel set follows the core's subframes, with the core's subframes (6.5.4).
        SubframeWalk? channelSet = null;
        CoreAudioHeader? withXxch = xxch is null ? null : audio.With(xxch.Audio);
        if (walk.IsComplete && walk.Samples == audio.Blocks && withXxch is not null)
        {
            channelSet = _walker.WalkExtension(packed, xxch!.DataStart, xxch.DataEnd, withXxch, header.Channels == withXxch.Channels ? lent : default, audio.Channels, Cancellation);
            if (channelSet.IsComplete)
            {
                walk.Subbands = Math.Max(walk.Subbands, channelSet.Subbands);
                walk.TransientMask |= channelSet.TransientMask;
                walk.Transients += channelSet.Transients;
            }
        }

        // X96's subframes follow the core's (6.2.4), which set their lengths.
        if (walk.IsComplete && walk.Samples == audio.Blocks && facts.X96 is { } highBand)
        {
            x96 = _walker.WalkX96(packed, facts.X96DataStart, facts.X96DataEnd, audio, highBand, feed is { HasX96: true } ? lent : default, Cancellation);
            if (x96.IsComplete)
            {
                walk.Subbands = Math.Max(walk.Subbands, x96.Subbands);
                walk.ActiveSubbands = x96.ActiveSubbands;
                walk.NoiseSubbands = x96.NoiseSubbands;
            }
        }

        // XBR's channel sets follow the core's subframes, in the order of the core's channels and XCh's (6.3.7). A unit that claims XBR and holds none to read is decoded from its core.
        SubframeWalk? xbr = null;
        // Beside X96 a set may hold up to 64 subbands (6.3.6), which the walk does not read: XBR that states more than 32 is not decoded (dts.xbr-not-decoded says so).
        if (walk.IsComplete && walk.Samples == audio.Blocks && facts.Xbr is { } plan && facts.XbrData is { } data
            && !facts.IsXbrAboveCoreBands)
        {
            CoreAudioHeader walked = extension is { IsComplete: true } ? withXch! : channelSet is { IsComplete: true } ? withXxch! : audio;
            bool hasX96 = feed is { HasX96: true };
            bool isLent = facts.ClaimsXbr && feed is { IsDecoding: true } && !lent.IsEmpty && lent.Stride >= LentLayout.Stride(audio.Subframes, hasX96, true);
            xbr = _walker.WalkXbr(data, plan, walked, isLent ? lent : default, header.Channels, hasX96, Cancellation);
            if (xbr.IsComplete && facts.ClaimsXbr)
            {
                walk.Subbands = Math.Max(walk.Subbands, xbr.Subbands);
            }
        }

        if (feed is { IsDecoding: true } && !lent.IsEmpty && facts.ClaimsXbr && !facts.IsXbrAboveCoreBands)
        {
            lent.Channel(0)[15] = xbr is { IsComplete: true } ? LentLayout.XbrRead : LentLayout.XbrUnread;
        }

        // The decoder reads what the walk stored, whole frames only: the subframes' samples must be those the header counts, and the session's extension must be read, XXCH's
        // with the session's channels. A frame whose X96 cannot be read is decoded from its core, and left out of the measurements.
        bool isReadable = walk.IsComplete && walk.Samples == audio.Blocks && (feed is null || feed.HasChannelsOf(header))
            && (feed is not { Extension.Count: > 0 } || (feed.HasCenterSurround ? extension is { IsComplete: true } : channelSet is { IsComplete: true } && header != audio));
        if (!isReadable && feed is not null)
        {
            CountUnread(stream, facts, isWhole);
        }

        bool isWalked = !lent.IsEmpty && isReadable;
        if (isWalked && feed is { IsDecoding: true, HasCenterSurround: false, Extension.Count: > 0 })
        {
            feed.StoreDownmix(lent, xxch!, audio.Channels);
        }

        feed?.Frame(layout.Offset, layout.Length, facts.Core.Samples, isWalked, failsContainerCheck);
        return (walk, extension, x96, xbr, channelSet);
    }

    // A frame that the core's session cannot take is a unit that is not read: its samples are lost (docs/design/samples-definition.md). A cut unit and one with a header that
    // runs past its data are counted already.
    private static void CountUnread(DtsStream? stream, UnitFacts facts, bool isWhole)
    {
        if (isWhole && !facts.HasHeaderOverrun)
        {
            stream?.Figures.AddLost(facts.Core.Samples);
        }
    }

    // The channel sets' data of XBR, which lies in the extension substream behind the core frame, in the bit-packed stream.
    private void LoadXbr(UnitFacts facts, UnitLayout layout, ISource source)
    {
        if (!facts.ClaimsXbr || facts.Xbr is not { } plan || layout.IsCut || layout.IsTruncated || plan.End <= plan.DataStart)
        {
            return;
        }

        int length = Math.Min(plan.End - plan.DataStart, plan.SetSizes.Sum());
        ReadOnlySpan<byte> data = _xllWalker.Load(source, layout.Offset, layout.Form, layout.Length, plan.DataStart, length);
        // Spare bytes after the data, which the walk reads ahead into.
        var copy = new byte[data.Length + 8];
        data.CopyTo(copy);
        facts.XbrData = copy;
    }

    // Whether the frame's extension can be read: the choice of the session waits for such a frame, not for its sync word alone. X96 counts with a header a decoder reads,
    // which is what the stream's rate is made of.
    private bool CanAdd(CoreExtension extension, UnitFacts facts, byte[]? packed) => extension switch
    {
        CoreExtension.Xch => CanReadXch(facts, packed, out _),
        CoreExtension.X96 => facts.X96 is not null,
        CoreExtension.Xxch => CanReadXxch(facts, packed),
        _ => false,
    };

    // The core of a lossless session: walked into the planes that follow its channels' (lossless). isRead: they hold the whole frame.
    private (SubframeWalk? Core, SubframeWalk? Xch, SubframeWalk? X96, SubframeWalk? Xbr, SubframeWalk? Xxch) WalkSessionCore(XllFeed channels, UnitFacts facts, byte[]? packed, UnitLayout layout, bool failsContainerCheck,
        int samples, out SampleBuffers lossless, out bool isRead, out bool isExtensionLost)
    {
        lossless = default;
        scoped SampleBuffers planes = default;
        if (channels.Core is { } core && packed is not null && facts.Audio is { } audio && audio.Channels == core.CoreHeaderChannels && facts.CoreDataEnd > facts.CoreDataStart
            && !layout.IsCut && !layout.IsTruncated)
        {
            lossless = channels.Lend(samples, audio.Subframes);
            planes = channels.CorePlanes(lossless);
        }

        bool hasCenterSurround = channels.Core is { HasCenterSurround: true };
        (SubframeWalk? walk, SubframeWalk? extension, SubframeWalk? x96, SubframeWalk? xbr, SubframeWalk? channelSet) = WalkCore(null, facts, packed, layout, failsContainerCheck, planes, hasCenterSurround);
        isRead = !planes.IsEmpty && walk is { IsComplete: true } && walk.Samples == facts.Audio!.Blocks;
        // A frame whose core cannot be read is lost as a whole, whatever its XCh holds.
        isExtensionLost = isRead && hasCenterSurround && extension is not { IsComplete: true };
        return (walk, extension, x96, xbr, channelSet);
    }

    // Whether the frame's XCh can be read to its end: the choice of the session waits for such a frame, not for its sync word alone.
    private bool CanReadXch(UnitFacts facts, byte[]? packed, out bool isCoreRead)
    {
        isCoreRead = false;
        if (packed is null || facts.Audio is not { } audio || facts.CoreDataEnd <= facts.CoreDataStart)
        {
            return false;
        }

        SubframeWalk core = _walker.Walk(packed, facts.CoreDataStart, facts.CoreDataEnd, audio, default, audio.Channels, Cancellation);
        isCoreRead = core.IsComplete && core.Samples == audio.Blocks;
        return isCoreRead && facts.XchAudio is { Channels: 1 } xch
            && _walker.WalkExtension(packed, facts.XchDataStart, facts.XchDataEnd, audio.With(xch), default, audio.Channels, Cancellation).IsComplete;
    }

    // Whether the frame's XXCH can be read to its end, as CanReadXch for XCh.
    private bool CanReadXxch(UnitFacts facts, byte[]? packed)
    {
        if (packed is null || facts.Audio is not { } audio || facts.CoreDataEnd <= facts.CoreDataStart || facts.XxchPlan is not { } plan)
        {
            return false;
        }

        SubframeWalk core = _walker.Walk(packed, facts.CoreDataStart, facts.CoreDataEnd, audio, default, audio.Channels, Cancellation);
        return core.IsComplete && core.Samples == audio.Blocks
            && _walker.WalkExtension(packed, plan.DataStart, plan.DataEnd, audio.With(plan.Audio), default, audio.Channels, Cancellation).IsComplete;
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

    // A stream that ends while it waits is decoded as its core, with its extension where a unit it passed by holds one that can be read.
    private void StartPassedCore(DtsStream stream)
    {
        PassedUnit first = stream.Passed[0];
        stream.Feed = CoreFeed(stream, StreamNode(first.Region, first.Layout), first.Layout.Offset, 0, PassedExtension(stream), PassedPlan(stream));
    }

    // The extension that a unit the stream passed by holds, which its session then decodes.
    private static CoreExtension PassedExtension(DtsStream stream) => stream.Passed.Any(unit => unit.ReadsExtension) ? stream.Key.Claim : CoreExtension.None;

    // XXCH's channel sets of the first unit the stream passed by that holds them.
    private static XxchPlan? PassedPlan(DtsStream stream) => stream.Passed.FirstOrDefault(unit => unit.ReadsExtension)?.Facts.XxchPlan;

    // The core's session, with the units that passed before it taken over: their frames are walked again, into the session's planes.
    private DecodeFeed CoreFeed(DtsStream stream, Node streamNode, long offset, int primaryChannels, CoreExtension extension, XxchPlan? plan)
    {
        int primary = Tables.CoreChannels(stream.Key.Amode) is > 0 and var channels ? channels : Math.Max(1, primaryChannels > 0 ? primaryChannels : stream.Passed.LastOrDefault()?.Facts.PrimaryChannels ?? 0);
        IReadOnlyList<Position> added = extension switch { CoreExtension.Xch => [Position.CenterSurround], CoreExtension.Xxch when plan is not null => plan.Positions, _ => [] };
        var feed = new DecodeFeed(_context, streamNode, stream.Key.Amode, Math.Min(primary, 8), added.Count > 0 ? extension : CoreExtension.None, added, plan?.CoreMask ?? 0, extension == CoreExtension.X96, stream.Key.HasLfe, stream.Key.SampleRate);
        if (stream.Passed.Count == 0 && StartsAfterLoss)
        {
            feed.Gap();
        }

        foreach (PassedUnit unit in stream.Passed)
        {
            if (unit.FollowsGap)
            {
                feed.Gap();
            }

            WalkCore(feed, unit.Facts, unit.Packed, unit.Layout, unit.FailsContainerCheck, stream: stream);
        }

        if (stream.IsLossPending)
        {
            feed.Gap();
        }

        stream.Passed.Clear();
        return feed;
    }
}
