using Encspect.Core;

namespace Encspect.Formats.Dts;

// The lossless extension of a unit (docs/design/dts-xll-decoding.md): the choice of the stream's session, the walk over the band data of every component, the unit handed
// to the lossless decoder, and the checksum words counted.
internal sealed partial class DtsAnalysis
{
    // The first asset's lossless component, which is the one a decoder plays.
    private static AssetFacts? LosslessAsset(UnitFacts facts) =>
        facts.Substreams.Count > 0 && facts.Substreams[0].Assets.FirstOrDefault() is { } asset && (asset.Components & Tables.ExtensionXll) != 0 ? asset : null;

    // The unit's core as the checks of a lossless frame need it, null where the unit has none.
    private static XllCoreFacts? CoreFactsOf(UnitFacts facts, AssetFacts asset)
    {
        if (!facts.HasCore)
        {
            return null;
        }

        // XCh is decoded where the core has the surround pair its channel belongs to (6.4.1). A frame whose header states it has the channel whether or not its XCh can be
        // read: the session and its units keep their channels, and what is lost is told apart (isExtensionLost).
        bool hasCenterSurround = HasSurroundPair(facts.Core.Amode)
            && ((facts.Extension == CoreExtension.Xch && facts.XchAudio is { Channels: 1 }) || (facts.ClaimsXch && facts.Extension is CoreExtension.None or CoreExtension.Xch));
        string? extension = facts.Extension switch
        {
            CoreExtension.Xch when !hasCenterSurround => "XCh",
            CoreExtension.X96 => "X96",
            // A frame that says X96 and whose X96 cannot be read is not the whole core either.
            CoreExtension.None when facts.ClaimsX96 => "X96",
            CoreExtension.Xxch => "XXCH",
            _ => (asset.Components & Tables.ExtensionXbr) != 0 ? "XBR" : (asset.Components & Tables.ExtensionXxch) != 0 ? "XXCH" : (asset.Components & Tables.ExtensionX96) != 0 ? "X96" : null,
        };
        return new XllCoreFacts(facts.Core.Amode, facts.IsSumDifferenceFront || facts.IsSumDifferenceSurround, facts.Core.Lff, extension, facts.Core.SampleRate, hasCenterSurround);
    }

    // Why the unit's lossless frame cannot be decoded, null where it can. isReadable is false where its headers say neither.
    private static string? LosslessRefusal(AssetFacts asset, XllCoreFacts? core, out bool isReadable)
    {
        if (!asset.AreXllHeadersSound)
        {
            isReadable = false;
            return UnreadableHeaders;
        }

        string? refusal = XllSupport.Refusal(asset.XllVersion, asset.XllSetCount, asset.XllSets, asset.XllDelay, core);
        isReadable = refusal is not null || (asset.XllPlan is { } plan && plan.Sets.All(s => s.Parameters is { IsValid: true }));
        return refusal ?? (isReadable ? null : UnreadableHeaders);
    }

    private const string UnreadableHeaders = "the lossless headers cannot be read or state values that no frame can have";

    private const string UnreadableXch = "the core's XCh extension is missing or cannot be read";

    // A stream has one session, chosen at the first unit whose lossless headers can be read (their CRC-16 words hold). A stream without a core takes the lossless
    // session then, which decodes or says why it cannot, and the units before count as not read. A stream with a core takes the lossless session where that frame
    // can be decoded, and the core's otherwise, also where its first MaxWaitingUnits units give no headers that can be read or, where sets take the center surround, no
    // XCh. The core's session takes the core frames of the units passed by (DtsAnalysis.Xch); the lossless session counts them lost.
    private void ChooseLosslessSession(UnitFacts facts, byte[]? packed, UnitLayout layout, Region region)
    {
        DtsStream stream = _current!;
        AssetFacts? asset = LosslessAsset(facts);
        if (stream.LosslessFeed is not null || (asset is null && !stream.IsAwaitingLossless))
        {
            return;
        }

        bool isReadable = false;
        XllCoreFacts? core = asset is null ? null : CoreFactsOf(facts, asset);
        string? reason = asset is null ? UnreadableHeaders : LosslessRefusal(asset, core, out isReadable);
        if (stream.Key.HasCore)
        {
            // Units that passed before the stream's first lossless component, while it waited for XCh, make it a stream of the core's session, as it would be without the wait.
            if (stream.Feed is not null || !facts.HasCore || stream.LosslessRefusal is not null || stream.Passed.Count > stream.UnreadUnits)
            {
                return;
            }

            // Only sets that take the center surround need XCh's frames.
            bool isCoreRead = true;
            bool lacksXch = asset is not null && XllSupport.UsesCenter(core, asset.XllSets) && !CanReadXch(facts, packed, out isCoreRead);
            if ((!isReadable || lacksXch) && stream.Passed.Count < MaxWaitingUnits)
            {
                Pass(isReadable, !isCoreRead);
                return;
            }

            // Where XCh is still not there after the wait, the core's decoder takes the stream.
            stream.LosslessRefusal = reason ?? (lacksXch ? UnreadableXch : null);
            if (stream.LosslessRefusal is null)
            {
                Start(XllFeed.Decoding(_context, StreamNode(region, layout), asset!.XllSets, asset.SpeakerMask, XllSupport.CoreShape(core, asset.XllSets)));
            }

            return;
        }

        if (!isReadable)
        {
            Pass(false, false);
            return;
        }

        Start(reason is null
            ? XllFeed.Decoding(_context, StreamNode(region, layout), asset!.XllSets, asset.SpeakerMask, null)
            : XllFeed.Refused(_context, StreamNode(region, layout), asset!.XllSets.Sum(s => s.Channels), reason));

        // A unit whose core frame cannot be read is lost for that, as in a running session, which its subframes' finding says, and is counted under no reason here.
        void Pass(bool lacksXchAlone, bool isCoreLost)
        {
            stream.UnreadUnits++;
            stream.UnreadFacts = facts;
            if (!layout.IsCut && !layout.IsTruncated && !facts.HasHeaderOverrun)
            {
                stream.UnreadSamples += Samples(facts);
            }
            if (layout.IsCut || layout.IsTruncated || (lacksXchAlone && isCoreLost))
            {
                return;
            }

            if (lacksXchAlone)
            {
                stream.LackingXchOffset = stream.LackingXchWhole == 0 ? layout.Offset : stream.LackingXchOffset;
                stream.LackingXchWhole++;
            }
            else
            {
                stream.UnreadOffset = stream.UnreadWhole == 0 ? layout.Offset : stream.UnreadOffset;
                stream.UnreadWhole++;
            }
        }

        void Start(XllFeed feed)
        {
            stream.LosslessFeed = feed;
            // The units that waited hold no lossless frame that can be read.
            if (feed.HasShape)
            {
                stream.Figures.AddLost(stream.UnreadSamples);
            }

            if (stream.UnreadUnits == 0 && StartsAfterLoss)
            {
                feed.Gap();
            }

            for (int unit = 0; unit < stream.UnreadUnits; unit++)
            {
                // At the session's sampling frequency, which a core stream's sets may double.
                PassedUnit? held = unit < stream.Passed.Count ? stream.Passed[unit] : null;
                UnitFacts passed = held?.Facts ?? stream.UnreadFacts!;
                int samples = feed.SampleRate > 0 ? LosslessSamples(passed, feed.SampleRate) : Samples(passed);
                if (held is null || !HandPassedCore(feed, held, samples))
                {
                    feed.Frame(layout.Offset, 0, samples, false);
                }
            }

            if (feed.IsDecoding && stream.UnreadWhole > 0)
            {
                stream.CountLosslessLost(UnreadableHeaders, stream.UnreadOffset, stream.UnreadWhole);
            }

            if (feed.IsDecoding && stream.LackingXchWhole > 0)
            {
                stream.CountLosslessLost(UnreadableXch, stream.LackingXchOffset, stream.LackingXchWhole);
            }

            stream.Passed.Clear();
        }
    }

    // A unit passed by before a session that reconstructs the core was chosen: its lossless samples are lost, its core frame still carries the session's state on.
    private bool HandPassedCore(XllFeed feed, PassedUnit unit, int samples)
    {
        if (unit.FollowsGap)
        {
            feed.Gap();
        }

        WalkSessionCore(feed, unit.Facts, unit.Packed, unit.Layout, unit.FailsContainerCheck, samples, out SampleBuffers lossless, out bool isRead, out bool isExtensionLost);
        if (!isRead)
        {
            return false;
        }

        feed.SetCore(lossless, null, true, unit.FailsContainerCheck, isExtensionLost);
        feed.Frame(unit.Layout.Offset, 0, samples, false, isStateOnly: true);
        return true;
    }

    private Node StreamNode(Region region, UnitLayout layout) =>
        region.Node ?? _fallbackStream ?? new Node("DTS", layout.Offset, layout.Length) { Kind = NodeKind.Stream };

    // Walks the band data of every lossless component of the unit, into the session's planes for the one that is decoded, and hands the unit to the lossless session.
    private void WalkLossless(UnitFacts facts, UnitLayout layout, ISource source, SampleBuffers coreLent, bool isCoreRead, bool isExtensionLost, bool isCoreWalked)
    {
        DtsStream? stream = _isLimited ? null : _current;
        XllFeed? feed = stream?.LosslessFeed;
        AssetFacts? played = LosslessAsset(facts);
        int samples = feed is null ? 0 : LosslessSamples(facts, feed.SampleRate);
        bool isWalked = false;
        bool isParsed = false;
        bool failsChecksum = false;
        SampleBuffers walked = default;
        if (_current is { } current)
        {
            current.WalkedFrame = null;
        }

        XllCoreFacts? core = played is null ? null : CoreFactsOf(facts, played);
        bool isWhole = !layout.IsCut && !layout.IsTruncated;
        string? notDecoded = feed is { HasShape: true } ? NotDecodedReason(feed, played, core, samples, isExtensionLost) : null;
        string? refused = feed is { IsDecoding: true } ? notDecoded ?? (feed.HasShape ? null : NotDecodedReason(feed, played, core, samples, isExtensionLost)) : null;
        if (refused is not null && isWhole)
        {
            stream!.CountLosslessLost(refused, layout.Offset);
        }

        foreach (SubstreamFacts substream in facts.Substreams)
        {
            foreach (AssetFacts asset in substream.Assets)
            {
                stream?.Crcs.AddHeaders(asset);
                if (asset.XllPlan is not { } plan || !plan.Sets.All(s => s.Parameters is { IsValid: true }))
                {
                    continue;
                }

                ReadOnlySpan<byte> data = _xllWalker.Load(source, layout.Offset, layout.Form, layout.Length, plan.DataAt, plan.Length);
                if (data.Length < plan.Length)
                {
                    continue;
                }

                bool isDecoded = asset == played && feed is { IsDecoding: true } && !layout.IsCut && !layout.IsTruncated && refused is null;
                // Where the core was walked into the lent planes, they are the ones: a frame that is decoded has the samples the unit has.
                SampleBuffers lent = !isDecoded ? default : coreLent.IsEmpty ? feed!.Lend(plan.Samples) : coreLent;
                XllWalk walk = _xllWalker.Walk(data, plan, lent, Cancellation);
                if (asset == played)
                {
                    isParsed = walk.Invalid is null;
                    isWalked = !lent.IsEmpty && isParsed;
                    walked = lent;
                    failsChecksum = walk.FailedCrcs > 0;
                    stream?.Crcs.AddBands(walk, plan, walk.Invalid is null && !layout.IsCut && !layout.IsTruncated);
                    // A frame whose codes break is left out of the coding figures as a whole.
                    if (stream is not null && walk.Invalid is null)
                    {
                        stream.XllFigures.Collect(plan, walk);
                        stream.WalkedFrame = plan;
                    }
                }

                Report(walk, plan);
            }
        }

        if (played is not null && stream is not null)
        {
            stream.LosslessUnits++;
        }

        // A lossless frame that cannot be read, or that the session cannot take, is lost, whether or not its core is read. A stream refused as a whole loses nothing.
        if (stream is not null && feed is { HasShape: true } && isWhole && !facts.HasHeaderOverrun
            && (!isParsed || notDecoded is not null || (XllSupport.UsesCore(played!.XllSets) && !isCoreWalked)))
        {
            stream.Figures.AddLost(Samples(facts));
        }

        if (feed is not null)
        {
            Hand(feed, stream!, layout, samples, played, core, walked, coreLent, isWalked, isCoreRead, isExtensionLost, failsChecksum);
        }
    }

    // Hands the unit to the lossless session: walked, with the core channels its lossless channels take; where only the core can be read, for the decoder's state;
    // otherwise unreadable.
    private void Hand(XllFeed feed, DtsStream stream, UnitLayout layout, int samples, AssetFacts? played, XllCoreFacts? core, in SampleBuffers walked, in SampleBuffers coreLent, bool isWalked, bool isCoreRead, bool isExtensionLost, bool failsChecksum)
    {
        bool usesCore = played is not null && XllSupport.UsesCore(played.XllSets);
        stream.Crcs.UsesCore |= usesCore;
        if (isWalked && (!usesCore || isCoreRead))
        {
            IReadOnlyList<int>? map = usesCore ? XllSupport.CoreChannels(core!.Value, played!.XllSets) : null;
            feed.SetCore(walked, map, isCoreRead, FailsContainerCheck, isExtensionLost);
            feed.Frame(layout.Offset, layout.Length, samples, true, failsChecksum || FailsContainerCheck);
        }
        else if (isCoreRead && !isWalked)
        {
            feed.SetCore(coreLent, null, true, FailsContainerCheck, isExtensionLost);
            feed.Frame(layout.Offset, layout.Length, samples, false, isStateOnly: true);
        }
        else
        {
            feed.Frame(layout.Offset, layout.Length, samples, false);
        }
    }

    // Why a session that decodes cannot take this unit's lossless frame, or null. A failed band data check or invalid codes have their own findings and are not among them.
    private static string? NotDecodedReason(XllFeed feed, AssetFacts? asset, XllCoreFacts? core, int samples, bool isExtensionLost)
    {
        if (asset is null)
        {
            return "the unit has no lossless component in its first asset";
        }

        if (isExtensionLost && XllSupport.UsesCenter(core, asset.XllSets))
        {
            return UnreadableXch;
        }

        if (LosslessRefusal(asset, core, out _) is { } refusal)
        {
            return refusal;
        }

        if (!feed.Matches(asset.XllSets, asset.SpeakerMask))
        {
            return "its channel sets differ from those the stream started with in number, channels, sampling frequency or storage width";
        }

        if (XllSupport.UsesCore(asset.XllSets) && !feed.FitsCore(core!.Value, asset.XllSets))
        {
            return "the core its channels are coded against differs from the one the stream started with";
        }

        return asset.XllPlan!.Samples == samples ? null : "its lossless frame does not hold the samples the unit has";
    }

    // The samples the unit declares, at the sets' sampling frequency.
    private static int LosslessSamples(UnitFacts facts, int rate)
    {
        if (facts.HasCore)
        {
            return facts.Core.SampleRate > 0 ? (int)((long)facts.Core.Samples * rate / facts.Core.SampleRate) : 0;
        }

        return facts.Substreams.FirstOrDefault(s => s.Duration > 0) is { } substream ? (int)Math.Round(substream.Duration * rate) : 0;
    }

    private void Report(XllWalk walk, XllWalkPlan plan)
    {
        if (walk.Invalid is { } invalid)
        {
            OnIssue(Issue.LosslessDataInvalid, "Band Data", plan.DataAt * 8, plan.DataLimit * 8, $"in segment {invalid.Segment + 1} of channel set {invalid.Set + 1} {invalid.Detail}", false);
        }

        if (walk.CrcFailure is { } failure)
        {
            OnIssue(Issue.CrcMismatch, "Band Data", plan.DataAt * 8, plan.DataLimit * 8, $"The lossless extension's band data CRC-16 (8.4.4) fails in segment {failure.Segment + 1} of channel set {failure.Set + 1}", false);
        }
    }

    // The stream's verification: its session's, with the checksum words of the lossless frames, and for a stream whose extension is not decoded, the finding that says so.
    private StreamVerification? FinishSessions(DtsStream stream, Node streamNode)
    {
        if (stream.LosslessFeed is null && !stream.Key.HasCore && stream.LosslessUnits > 0 && stream.UnreadUnits > 0)
        {
            stream.LosslessFeed = XllFeed.Refused(_context, streamNode, stream.Channels, UnreadableHeaders);
        }

        if (stream.LosslessFeed is { } lossless)
        {
            foreach ((string reason, long count, long offset) in stream.LosslessLost)
            {
                Findings.AddNow(Severity.Warning, "dts.lossless-not-decoded",
                    $"{(count == 1 ? "A lossless frame is" : $"{Counts.Number(count)} lossless frames are")} not decoded ({reason}): {(count == 1 ? "its" : "their")} samples are left out of the decoded audio and of the measurements; {(count == 1 ? "" : "the first ")}at {At(offset)}.", streamNode);
            }

            return lossless.Finish(stream.Crcs.Tallies(stream, _hasLoss, null));
        }

        // A stream that ended while it waited for headers it could read gets the core's session all the same, whose frames are gone by.
        if (stream.Feed is null && stream.Passed.Count > 0)
        {
            stream.Feed = CoreFeed(stream, streamNode, streamNode.Offset, 0, PassedExtension(stream), PassedPlan(stream));
        }

        IReadOnlyList<ChecksumTally> tallies = stream.Crcs.Tallies(stream, _hasLoss, "the lossless extension was not decoded");
        if (stream.Feed is not { } core)
        {
            return null;
        }

        if (core.WasDecoding && stream.HasLossless)
        {
            Findings.AddNow(Severity.Info, "dts.lossless-not-decoded", $"The lossless extension is not decoded ({stream.LosslessRefusal ?? (stream.LosslessUnits > 0 ? UnreadableHeaders : "its first asset has no lossless component")}): the decoded audio and the measurements are of the DTS core{(core.Extension.Count > 0 && !core.HasCenterSurround ? " and its XXCH extension" : string.Empty)}.", streamNode);
        }

        if (core.WasDecoding && stream.XbrNotAdded > 0)
        {
            string of = core.HasX96 ? "the core and X96" : "the core";
            Findings.AddNow(Severity.Info, "dts.xbr-not-decoded", $"The XBR extension of {Counts.Of(stream.XbrNotAdded, "frame", "frames")} is not decoded where it states more than 32 active subbands beside X96 (6.3.6): the decoded audio and the measurements are of {of}.", streamNode);
        }

        const string CoreWithDownmix = "the decoded audio and the measurements are of the core, whose channels hold the extension's downmix";
        if (core.WasDecoding && stream.XxchNotDecoded > 0)
        {
            string then = core.Extension.Count > 0 ? "the core's channels hold its downmix, so those frames are gaps" : CoreWithDownmix;
            Findings.AddNow(Severity.Info, "dts.xxch-not-decoded",
                $"The XXCH extension of {Counts.Of(stream.XxchNotDecoded, "frame", "frames")} is not decoded (reason: {stream.XxchUnsupported}): {then}.", streamNode);
        }
        else if (core.WasDecoding && stream.Key.Claim == CoreExtension.Xxch && core.Extension.Count == 0)
        {
            Findings.AddNow(Severity.Info, "dts.xxch-not-decoded", $"No XXCH extension of the stream's first frames can be read: {CoreWithDownmix}.", streamNode);
        }

        return core.Finish(tallies);
    }
}

// The checksum words of a stream's lossless frames, counted for its two tallies.
internal sealed class XllCrcCounts
{
    private long _headers;
    private long _headersChecked;
    private long _headersFailed;
    private long _bands;
    private long _bandsChecked;
    private long _bandsFailed;
    private long _coveredUnits;
    private bool _hasLeastSignificantParts;

    // Some frame has a channel coded against the core, whose data no checksum of the stream covers.
    public bool UsesCore { get; set; }

    public void AddHeaders(AssetFacts asset)
    {
        _headers += asset.XllCrcs;
        _headersChecked += asset.XllCrcsChecked;
        _headersFailed += asset.XllCrcsFailed;
    }

    // A walk over the component that is decoded; isWhole where every segment of the frame was read.
    public void AddBands(XllWalk walk, XllWalkPlan plan, bool isWhole)
    {
        _bands += walk.StoredCrcs;
        _bandsChecked += walk.CheckedCrcs;
        _bandsFailed += walk.FailedCrcs;
        bool hasParts = plan.Sets.Any(s => s.Parameters!.LsbSize > 0);
        _hasLeastSignificantParts |= hasParts;
        _coveredUnits += isWhole && plan.Common.BandCrc > 0 && !hasParts ? 1 : 0;
    }

    public IReadOnlyList<ChecksumTally> Tallies(DtsStream stream, bool hasLoss, string? notDecoded)
    {
        var tallies = new List<ChecksumTally>();
        if (_headers > 0)
        {
            tallies.Add(new ChecksumTally { Name = "Lossless Header CRC-16", Covers = ChecksumCoverage.Header, Stored = _headers, Checked = _headersChecked, Failed = _headersFailed });
        }

        if (_bands > 0)
        {
            string? partial = notDecoded ?? (UsesCore ? "the lossless channels are built on the DTS core, whose data no checksum covers"
                : _hasLeastSignificantParts ? "the CRC-16 words over the least significant parts are not compared" : null);
            bool covers = partial is null && !hasLoss && _coveredUnits == stream.LosslessUnits && stream.Figures.LostSamples == 0;
            tallies.Add(new ChecksumTally { Name = "Lossless Band Data CRC-16", Covers = ChecksumCoverage.CodedData, CoversAllAudio = covers, Stored = _bands, Checked = _bandsChecked, Failed = _bandsFailed, PartialReason = partial });
        }

        return tallies;
    }
}
