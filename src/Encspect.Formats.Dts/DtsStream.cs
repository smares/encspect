using System.Globalization;
using Encspect.Core;

namespace Encspect.Formats.Dts;

// What makes frames one stream: the same sampling frequency, channel arrangement, LFE flag and
// extension, in the same form (ETSI TS 102 114 Annex E.4 lists the parameters that stay constant
// in a stream for seamless playback), and the same extension substream assets. A change starts a new stream. The structure of the assets
// (their components and coding modes) is always compared; their figures (channels, rate, speaker mask) are those their header states or,
// where it omits them, those of the last header that did (7.5.2). A unit before any such header has none and is partial: it matches a
// configuration of the same core and structure whatever the figures, which the stream then takes.
internal readonly record struct StreamKey(bool HasCore, int SampleRate, int Amode, bool HasLfe, CoreExtension Extension, StreamForm Form, int Substreams, int Figures = 0, bool IsPartial = false)
{
    // The extension the frame header says follows (XCh, X96 or XXCH), whether or not it is found.
    public CoreExtension Claim { get; init; }

    public bool Matches(StreamKey other)
    {
        if (this == other)
        {
            return true;
        }

        bool sameCore = HasCore == other.HasCore
            && (!HasCore || (SampleRate == other.SampleRate && Amode == other.Amode && HasLfe == other.HasLfe && IsSameExtension(other) && Form == other.Form));
        return sameCore && Substreams == other.Substreams && (IsPartial || other.IsPartial || (SampleRate == other.SampleRate && Figures == other.Figures));
    }

    // A frame whose header says XCh or X96 and that holds none is a damaged frame of the stream with that extension, not another stream. Of two frames that hold no
    // extension, one whose header says one and one whose header does not are of different streams.
    private bool IsSameExtension(StreamKey other) => Extension == other.Extension
        ? Extension != CoreExtension.None || Claim == other.Claim
        : Claim != CoreExtension.None && Claim == other.Claim && (Extension == CoreExtension.None || other.Extension == CoreExtension.None);

    // Whether both are core frames of one sampling frequency, arrangement and form, whatever their extensions and substreams are.
    public bool HasSameCore(StreamKey other) =>
        HasCore && other.HasCore && SampleRate == other.SampleRate && Amode == other.Amode && HasLfe == other.HasLfe && Form == other.Form;

    public string Describe()
    {
        string channels = HasCore ? $"{Tables.ArrangementShort(Amode)}{(HasLfe ? " + LFE" : string.Empty)}" : "extension substream only";
        return $"{(HasCore ? "DTS" : "DTS-HD")}, {Counts.Number(SampleRate)} Hz, {channels}{(Extension == CoreExtension.None ? string.Empty : $", with {(Extension == CoreExtension.Xch ? "XCh" : Extension.ToString().ToUpperInvariant())}")}{(!HasCore || Substreams == 0 ? string.Empty : ", with an extension substream")}";
    }

    public static StreamKey Of(UnitFacts facts)
    {
        int structure = 0;
        int figures = 0;
        bool isPartial = false;
        foreach (SubstreamFacts substream in facts.Substreams)
        {
            foreach (AssetFacts asset in substream.Assets)
            {
                isPartial |= !asset.AreFiguresKnown;
                // XBR changes neither channels nor rate, so its beginning or end splits no stream.
                structure = HashCode.Combine(structure, asset.Components & ~Tables.ExtensionXbr, asset.CodingMode);
                figures = asset.AreFiguresKnown ? HashCode.Combine(figures, asset.Channels, asset.MaxSampleRate, asset.SpeakerMask) : figures;
            }
        }

        if (isPartial)
        {
            figures = 0;
        }

        if (facts.HasCore)
        {
            return new StreamKey(true, facts.Core.SampleRate, facts.Core.Amode, facts.Core.Lff is 1 or 2, facts.Extension, facts.Form, structure, figures, isPartial) { Claim = facts.Claim };
        }

        AssetFacts? first = facts.Substreams.SelectMany(s => s.Assets).FirstOrDefault();
        return new StreamKey(false, RateOf(first), -1, false, CoreExtension.None, StreamForm.BigEndian16, structure, figures, isPartial);
    }

    // The sampling frequency of an asset: LBR's own, else the highest its descriptor names.
    public static int RateOf(AssetFacts? asset) => asset is null ? 0 : asset.LbrSampleRate > 0 ? asset.LbrSampleRate : asset.MaxSampleRate;
}

// One stream: the units with one configuration, with the figures its statistics and graphs are made from.
internal sealed class DtsStream(StreamKey key, int firstFrame)
{
    private readonly HashSet<int> _nominal = [];
    private readonly HashSet<int> _revisions = [];
    private readonly List<int> _dialnorms = [];

    // The dialog normalization gains of the extension substreams' assets, per substream and asset index.
    private readonly SortedDictionary<(int Substream, int Asset), List<int>> _assetDialnorms = [];
    private Node? _dialnormNode;
    private readonly List<((int Substream, int Asset) Key, Node Node)> _assetDialnormNodes = [];
    private readonly HashSet<int> _resolutions = [];
    private readonly HashSet<int> _losslessResolutions = [];
    private readonly HashSet<int> _sizes = [];
    private readonly HashSet<int> _constructions = [];
    private int _componentUnion;
    private int _profileUnion;
    private int _extensionRate;
    private int _coreX96Rate;
    private bool _x96InCore;
    private int _assetChannels;
    private int _assets;
    private AssetFacts? _firstAsset;
    private IReadOnlyList<XllSetFacts>? _losslessSets;
    private int _firstAssetUnits;
    private IReadOnlyList<Speaker>? _layout;
    private IReadOnlyList<Speaker>? _coreLayout;
    private bool _hasXch;

    public StreamKey Key => key;

    // The decoder's feed, once the stream's first core frame has an audio header.
    public DecodeFeed? Feed { get; set; }

    // The session of a stream whose lossless extension is decoded, or that says why it is not.
    public XllFeed? LosslessFeed { get; set; }

    // Why a stream with a core decodes the core only.
    public string? LosslessRefusal { get; set; }

    // The units with a lossless component in the first asset.
    public long LosslessUnits { get; set; }

    // The units passed by before a session could start, waiting for lossless headers or an XCh extension that can be read: their number, the facts of the last, and of the
    // whole ones among them the number and where the first lies, apart for those whose headers could be read.
    public int UnreadUnits { get; set; }

    // The samples of those of them that are whole.
    public int UnreadSamples { get; set; }

    public UnitFacts? UnreadFacts { get; set; }

    public long UnreadWhole { get; set; }

    public long UnreadOffset { get; set; }

    // Where the stream's first unit lies.
    public long FirstOffset { get; private set; } = -1;

    public long LackingXchWhole { get; set; }

    public long LackingXchOffset { get; set; }

    // Those of a stream with a core, at most the units it waits, for a core session that takes them over.
    public List<PassedUnit> Passed { get; } = [];

    // Data was lost since the last passed unit: the next unit handed to a session that takes them over follows a gap.
    public bool IsLossPending { get; set; }

    // A stream with a core that has passed units by and has no session yet.
    public bool IsAwaitingLossless => Key.HasCore && UnreadUnits > 0 && Feed is null && LosslessFeed is null && LosslessRefusal is null;

    // The units the lossless session was handed as not read for a reason no finding about their band data gives: per reason, how many and where the first lies.
    public List<(string Reason, long Count, long Offset)> LosslessLost { get; } = [];

    public XllCrcCounts Crcs { get; } = new();

    public void CountLosslessLost(string reason, long offset, long count = 1)
    {
        int at = LosslessLost.FindIndex(l => l.Reason == reason);
        if (at < 0)
        {
            LosslessLost.Add((reason, count, offset));
        }
        else
        {
            LosslessLost[at] = (reason, LosslessLost[at].Count + count, LosslessLost[at].Offset);
        }
    }

    // Frames whose XBR is left out because the stream's X96 is in the core frame.
    public int XbrNotAdded { get; set; }

    // Frames whose XXCH is not decoded though its headers can be read, and why the first is not.
    public int XxchNotDecoded { get; set; }

    public string? XxchUnsupported { get; set; }

    public int FirstFrame => firstFrame;

    // The session took the core alone although the headers say XCh or X96, none having been read in the first units: one read later starts another stream.
    public bool IsCoreOnly { get; set; }

    // The first extension found in a stream whose earlier frames held none: the stream is one with it.
    public void Found(CoreExtension extension) => key = key with { Extension = extension };

    public HashSet<DtsAnalysis.Region> Regions { get; } = [];

    public StreamFigures Figures { get; private set; } = new(key.SampleRate);

    // The configuration of a stream that began with units whose figures were not known: the first unit that gives them completes it.
    public void Complete(StreamKey completed)
    {
        if (completed.SampleRate != key.SampleRate)
        {
            Figures = Figures.WithSampleRate(completed.SampleRate);
        }

        key = completed;
    }

    private int CoreFrames { get; set; }

    private int SubstreamFrames { get; set; }

    private int TerminationFrames { get; set; }

    private int XchFrames { get; set; }

    private int X96Frames { get; set; }

    private int XxchFrames { get; set; }

    private int DynamicRangeFrames { get; set; }

    private int TimeStampFrames { get; set; }

    private int AuxiliaryFrames { get; set; }

    private int CrcFrames { get; set; }

    private int CrcErrors { get; set; }

    public bool HasLossless => (_componentUnion & Tables.ExtensionXll) != 0;

    public bool IsVbr => HasLossless || _sizes.Count > 1 || _nominal.Count > 1;

    // Where no unit states the asset's figures (7.5.2: the static fields are never present), what a decoder outputs is the core, so its arrangement is the layout.
    public IReadOnlyList<Speaker> Layout => _layout ?? _coreLayout ?? [];

    public int Channels => Layout.Count;

    // The sampling frequency the stream delivers: the highest the core and the extensions state (X96 doubles the core's, an asset names
    // its own); the core's is key.SampleRate.
    // X96 of the core frame doubles it only where no lossless session decodes, whose samples are at the sets' rate, and where the core's session did not take the core
    // alone, having read no X96 in the first units.
    public int DeliveredRate => Math.Max(key.SampleRate, Math.Max(_extensionRate, LosslessFeed is null && !IsCoreOnly ? _coreX96Rate : 0));

    // The core's rate where X96 in the core frame doubles the delivered one: a container that states it is as right as one that states the output's.
    public int CoreSampleRate => _x96InCore && DeliveredRate == 2 * key.SampleRate ? key.SampleRate : 0;

    public string Codec => Profile.Name(_profileUnion);

    // The bits per sample the stream states: the highest source PCM resolution of the lossless extension's frames, else the core's, else the asset's.
    public int? BitsPerSample => Lossless is not null ? _losslessResolutions.Max() : _resolutions.Count == 1 && _resolutions.First() > 0 ? _resolutions.First() : _firstAsset?.BitResolution is > 0 and var bits ? bits : null;

    // The channel sets of the first frame's lossless extension (in its first asset) whose sub-headers were all read and hold their CRC-16: the figures of the lossless
    // layer, which is what a decoder delivers.
    private IReadOnlyList<XllSetFacts>? Lossless => _losslessSets;

    // The PCM the lossless layer holds, which the compression ratio is against: the coded size is the whole unit's, as the layer is the core and the extension.
    public long LosslessPcmBitsPerSecond => Lossless is null ? 0 : CompressionRatio.PcmBitsPerSecond(DeliveredRate, Channels, BitsPerSample);

    public string? ChannelMode => key.HasCore ? Tables.ArrangementShort(key.Amode) : null;

    public void Add(long offset, int length, int samples, UnitFacts facts, UnitLayout layout)
    {
        // A unit the data or the container cuts counts in the samples and the lost samples only, not in the unit count, the sizes or the bitrates.
        bool isCut = layout.IsCut || layout.IsTruncated;
        if (FirstOffset < 0)
        {
            FirstOffset = offset;
        }

        (bool hasAssetDrc, bool hasAssetRevision2, int assetRange) = facts.AssetDrc();
        if (isCut)
        {
            Figures.AddCut(samples);
            Figures.AddLost(samples);
        }
        else
        {
            // The core's values are its Rev2 auxiliary ones where it has them, which an asset's revision 2 codes replace (5.8.3.3, 7.5.3.4), else its RANGE.
            int coreRange = facts.HasRev2Drc ? (hasAssetRevision2 ? SubframeWalk.NoRange : facts.Rev2DrcLowest) : facts.Walk is { IsComplete: true, Subframes: > 0 } walk ? walk.RangeLowest : SubframeWalk.NoRange;

            // A gain needs no duration, so a unit before the first header that states one has its point too.
            Figures.AddGain(offset, Math.Min(coreRange, assetRange));
            if (samples != 0)
            {
                Figures.AddCoding(offset, facts.Walk);
                if (facts.HasCore)
                {
                    Figures.AddSizes(offset, facts.Sizes);
                }
                Figures.AddStereo(facts is { HasCore: true, HasAudioHeader: true, PrimaryChannels: >= 2 }
                    ? (Tables.IsSumDifferenceArrangement(facts.Core.Amode)
                        || (facts.IsSumDifferenceFront && Tables.HasFrontPair(facts.Core.Amode))
                        || (facts.IsSumDifferenceSurround && Tables.HasSurroundPair(facts.Core.Amode)) ? 1 : 0) + (facts.HasJointIntensity || facts.X96?.Joinx.Any(v => v > 0) == true ? 2 : 0)
                    : null);
            }

            Figures.Add(offset, length, samples, layout.CoreLength);
            if (samples != 0)
            {
                XllFigures.Add(WalkedFrame, Figures.Points);
            }

            if (facts.HasHeaderOverrun)
            {
                Figures.AddLost(samples);
            }

            _sizes.Add(length);
        }

        DynamicRangeFrames += (facts.HasCore && facts.Core.HasDynamicRange) || facts.HasRev2Drc || hasAssetDrc ? 1 : 0;
        _componentUnion |= facts.Components;
        _profileUnion |= facts.ProfileComponents;
        if (facts.HasCore)
        {
            CoreFrames++;
            CoreHeader core = facts.Core;
            TerminationFrames += core.IsNormalFrame ? 0 : 1;
            _nominal.Add(core.Rate);
            TimeStampFrames += core.HasTimeStamp ? 1 : 0;
            AuxiliaryFrames += core.HasAuxiliaryData ? 1 : 0;
            CrcFrames += core.HasCrc ? 1 : 0;
            if (facts.HasAudioHeader)
            {
                _revisions.Add(facts.EncoderRevision);
                _resolutions.Add(Tables.SourceResolution(facts.Pcmr));
                if ((facts.Rev2DialogNormalization ?? facts.DialogNormalization) is { } gain && !_dialnorms.Contains(gain))
                {
                    _dialnorms.Add(gain);
                }
            }

            switch (facts.Extension)
            {
                case CoreExtension.Xch:
                    XchFrames++;
                    break;
                case CoreExtension.X96:
                    X96Frames++;
                    // Above REVNO 8 a decoder ignores the extension (Table 6-2), so only a frame whose header it reads doubles the rate.
                    _coreX96Rate = Math.Max(_coreX96Rate, facts.X96 is null ? 0 : core.SampleRate * 2);
                    _x96InCore |= facts.X96 is not null;
                    break;
                case CoreExtension.Xxch:
                    XxchFrames++;
                    break;
            }
        }

        if (facts.Substreams.Count > 0)
        {
            SubstreamFrames++;
            foreach (SubstreamFacts substream in facts.Substreams)
            {
                foreach (AssetFacts asset in substream.Assets)
                {
                    // The header's CRC-16 covers the descriptor, so a header that fails it states nothing.
                    if (!substream.IsCrcValid || asset.DialogNormalization is not { } assetGain)
                    {
                        continue;
                    }

                    if (!_assetDialnorms.TryGetValue((substream.Index, asset.Index), out List<int>? gains))
                    {
                        _assetDialnorms[(substream.Index, asset.Index)] = gains = [];
                    }

                    if (!gains.Contains(assetGain))
                    {
                        gains.Add(assetGain);
                    }
                }
            }

            // As above: a header that fails its CRC-16 states no sampling frequency either.
            foreach (AssetFacts asset in facts.Substreams.Where(s => s.IsCrcValid).SelectMany(s => s.Assets))
            {
                _extensionRate = Math.Max(_extensionRate, StreamKey.RateOf(asset));
            }

            if (facts.Substreams[0].Assets.FirstOrDefault() is { IsXllComplete: true } lossless)
            {
                _extensionRate = Math.Max(_extensionRate, lossless.XllSets.Max(s => s.SampleRate));
                _losslessResolutions.Add(lossless.XllSets.Max(s => s.Resolution));
                _losslessSets ??= lossless.XllSets;
            }

            AssetFacts? asset0 = facts.Substreams[0].Assets.FirstOrDefault();
            if (asset0 is { AreFiguresKnown: true } && _firstAsset is null)
            {
                _firstAsset = asset0;
                _assets = facts.Substreams[0].Assets.Count;
                _assetChannels = asset0.Channels;
            }

            _firstAssetUnits++;
        }

        int construction = Tables.StreamConstructionOf(facts.Components);
        if (construction > 0)
        {
            _constructions.Add(construction);
        }

        CrcErrors += facts.HasCrcMismatch ? 1 : 0;
        // The speakers are those of the first unit, or of the first that holds XCh: a damaged frame does not set them.
        if (facts.Extension == CoreExtension.Xch && !_hasXch)
        {
            _hasXch = true;
            _layout = null;
            _coreLayout = null;
        }

        if (facts.Substreams.All(s => s.Assets.All(a => a.AreFiguresKnown)))
        {
            _layout ??= LayoutOf(facts);
        }

        if (facts.HasCore)
        {
            _coreLayout ??= CoreLayoutOf(facts);
        }
    }

    // The speakers of the first unit's channels: the core's arrangement and its extension channels, or the first asset's speaker
    // mask where the extension substream gives one, which names every channel of the stream.
    private IReadOnlyList<Speaker> LayoutOf(UnitFacts facts)
    {
        AssetFacts? asset = facts.Substreams.SelectMany(s => s.Assets).FirstOrDefault();
        if (asset is { IsXllComplete: true, XllSets.Count: > 0 } && asset.XllSets.All(s => s.HasChannelMask))
        {
            uint mask = 0;
            foreach (XllSetFacts set in asset.XllSets)
            {
                mask |= set.ChannelMask;
            }

            if (mask != 0)
            {
                return Layouts.Speakers(Layouts.SpeakerMask(mask));
            }
        }

        if (asset is { HasSpeakerMask: true, SpeakerMask: not 0 })
        {
            return Layouts.Speakers(Layouts.Mask(asset.SpeakerMask));
        }

        if (!facts.HasCore)
        {
            return asset is { LbrSpeakerMask: not 0 } ? Layouts.Speakers(Layouts.Mask(asset.LbrSpeakerMask)) : asset is { Channels: > 0 } ? ChannelLayouts.Discrete(asset.Channels) : [];
        }

        return CoreLayoutOf(facts);
    }

    private static IReadOnlyList<Speaker> CoreLayoutOf(UnitFacts facts)
    {
        int amode = facts.Core.Amode;
        List<Position> positions = Layouts.Arrangement(amode);
        if (positions.Count == 0)
        {
            positions = [.. Enumerable.Repeat(Position.None, Math.Max(1, facts.PrimaryChannels))];
        }

        if (facts.Extension == CoreExtension.Xch)
        {
            positions.Add(Position.CenterSurround);
        }
        else if (facts.Extension == CoreExtension.Xxch && Tables.ArrangementChannels(amode) <= 5)
        {
            positions.AddRange(facts.XxchPlan?.Positions ?? Layouts.XxchMask(facts.XxchSpeakerMask));
        }

        if (facts.Core.Lff is 1 or 2)
        {
            positions.Add(Position.Lfe);
        }

        return Layouts.Speakers(positions);
    }

    // The coding figures of the lossless frames, the plan of the walked frame the unit being added holds, and the nodes their series hang under.
    public XllFigures XllFigures { get; } = new();

    public XllWalkPlan? WalkedFrame { get; set; }

    public XllFigures.Anchors? XllAnchors { get; private set; }

    public Node? RatioNode { get; private set; }

    public Node? CoreNode { get; private set; }

    public Node? StereoCodingNode { get; private set; }

    // The dialog normalization gains as claims (docs/design/stated-gain.md), after Statistics built the nodes they point at: the core's DIALNORM and, per asset, the extension
    // substream's nuDialNormCode. Both are gains, so 0 dB means no change.
    public void AddStatedLevels(StatedLevelList levels)
    {
        if (_dialnormNode is { } core)
        {
            levels.Add(Level(_dialnorms, "DIALNORM", "DTS core", core, Explain.StatedDialnorm));
        }

        foreach (((int Substream, int Asset) id, Node node) in _assetDialnormNodes)
        {
            // Several assets are told apart by their carrier, numbered as the tree numbers them.
            string carrier = _assetDialnorms.Count == 1 ? "DTS extension substream" : $"DTS extension substream {id.Substream}, asset {id.Asset + 1}";
            levels.Add(Level(_assetDialnorms[id], "nuDialNormCode", carrier, node, Explain.StatedAssetDialnorm));
        }

        static StatedLevel Level(List<int> gains, string field, string carrier, Node node, string description) =>
            new()
            {
                Quantity = StatedQuantity.Gain,
                Lowest = 100 * gains.Min(),
                Highest = 100 * gains.Max(),
                Unit = "dB",
                Field = field,
                Carrier = carrier,
                Source = node,
                Description = description,
            };
    }

    public Node Statistics(Func<string, NodeValue?, NodeKind, string, string?, Node> cover, out Node bitrate)
    {
        Figures.StatedVariable = HasLossless ? true : _nominal.Count > 0 && SubstreamFrames == 0 ? _nominal.Count > 1 || _nominal.Any(code => code is Tables.RateOpen or Tables.RateVariable or Tables.RateLossless) : null;
        Node statistics = Figures.Statistics((name, value, kind, description) => cover(name, value, kind, description, null), "Frame", "Frames", out bitrate, node =>
        {
            if (Figures.LostSamples > 0)
            {
                node.Add(cover("Lost Samples", StreamInfo.LostSamplesValue(Figures.LostSamples, Figures.Samples, Figures.SampleRate), NodeKind.Detail, StreamInfo.LostSamplesDescription, StreamInfo.LostSamplesTopic));
            }
        });
        Node Add(string name, NodeValue value, string description, string? topic = null) =>
            statistics.Add(cover(name, value, NodeKind.Detail, description, topic));
        NodeValue Counted(int count) => NodeValue.Integer(count, "frames", "frame");

        Add("Core Frames", Counted(CoreFrames), Explain.StatCoreFrames, Topics.CoreFrames);
        Figures.AddBandwidthTo(statistics, cover);
        if (Figures.ActiveSubbands > 0)
        {
            double percent = DecimalRounding.Round(Figures.NoiseSubbands * 100.0 / Figures.ActiveSubbands, 1);
            string share = $"{Counts.Number(Figures.NoiseSubbands)} of {Counts.Number(Figures.ActiveSubbands)} subbands ({percent.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)}%)";
            Figures.NoiseNode = Add("Noise-Substituted Subbands", share, Explain.StatNoiseSubbands, Topics.NoiseSubstitution);
        }

        if (Figures.SubframesRead > 0)
        {
            Add("Subframes Read", NodeValue.Integer(Figures.SubframesRead, "subframes", "subframe"), Explain.StatSubframesRead, Topics.Subframes);
            Figures.SwitchingNode = Add("Subframes with Block Switching", NodeValue.Integer(Figures.SubframesSwitched, "subframes", "subframe"), Explain.StatBlockSwitching, Topics.TransientMode);
        }
        if (Figures.StereoUnits > 0)
        {
            Node stereo = Add("Stereo Coding", Counted(Figures.StereoUnits), Explain.StatStereoCoding, Topics.MidSideStereo);
            for (int code = 0; code < StreamFigures.StereoCodings.Length; code++)
            {
                int count = Figures.StereoCounts[code];
                if (count > 0)
                {
                    double percent = DecimalRounding.Round(count * 100.0 / Figures.StereoUnits, 1);
                    Category category = StreamFigures.StereoCodings[code];
                    stereo.Add(cover(category.Name, $"{Counts.Number(count)} {(count == 1 ? "frame" : "frames")} ({percent.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)}%)", NodeKind.Detail, category.Description, null));
                }
            }

            StereoCodingNode = stereo;
        }

        Add("Extension Substream Frames", Counted(SubstreamFrames), Explain.StatSubstreamFrames, Topics.ExtensionSubstream);
        if (key.HasCore)
        {
            Add("Termination Frames", Counted(TerminationFrames), Explain.StatTermination, Topics.CoreFrames);
        }

        if (key.SampleRate > 0)
        {
            Add("Core Sample Rate", NodeValue.Integer(key.SampleRate, "Hz"), Explain.StatSampleRate, Topics.CoreFrames);
        }

        int extensionRate = Math.Max(_extensionRate, _coreX96Rate);
        if (extensionRate > key.SampleRate)
        {
            Add("Extension Sample Rate", NodeValue.Integer(extensionRate, "Hz"), Explain.StatExtensionRate, Topics.CoreExtensions);
        }

        if (_nominal.Count > 0)
        {
            Add("Nominal Bitrate", string.Join(", ", _nominal.Order().Select(RateText)), Explain.StatNominalBitrate, Topics.BitrateModes);
        }

        if (_revisions.Count > 0)
        {
            Add("Encoder Revision", string.Join(", ", _revisions.Order().Select(r => r.ToString(CultureInfo.InvariantCulture))), Explain.StatRevisions, Topics.CoreFrames);
        }

        if (_dialnorms.Count > 0)
        {
            _dialnormNode = Add("Dialogue Normalization", string.Join(", ", _dialnorms.Select(d => $"{d} dB")), Explain.StatDialnorm, Topics.DialogueNormalization);
        }

        _assetDialnormNodes.Clear();
        foreach (((int Substream, int Asset) id, List<int> gains) in _assetDialnorms)
        {
            string name = _assetDialnorms.Count == 1 ? "Asset Dialogue Normalization" : $"Asset Dialogue Normalization (substream {id.Substream}, asset {id.Asset + 1})";
            _assetDialnormNodes.Add((id, Add(name, string.Join(", ", gains.Select(d => $"{d} dB")), Explain.StatAssetDialnorm, Topics.DialogueNormalization)));
        }

        if (_resolutions.Count > 0)
        {
            Add("Source PCM Resolution", string.Join(", ", _resolutions.Order().Select(r => r == 0 ? "invalid" : $"{Counts.Of(r, "bit", "bits")}")), Explain.StatResolution, Topics.CoreFrames);
        }

        if (key.HasCore)
        {
            Node extensions = Add("Frames with Extension", Counted(XchFrames + X96Frames + XxchFrames), Explain.StatExtensions, Topics.CoreExtensions);
            extensions.Add(cover("XCh", Counted(XchFrames), NodeKind.Detail, Explain.StatExtensions, Topics.CoreExtensions));
            extensions.Add(cover("X96", Counted(X96Frames), NodeKind.Detail, Explain.StatExtensions, Topics.CoreExtensions));
            extensions.Add(cover("XXCH", Counted(XxchFrames), NodeKind.Detail, Explain.StatExtensions, Topics.CoreExtensions));
        }

        Figures.RangeNode = Add("Frames with Dynamic Range Coefficients", Counted(DynamicRangeFrames), Explain.StatDynamicRange, Topics.DynamicRange);
        if (key.HasCore)
        {
            Add("Frames with Time Stamps", Counted(TimeStampFrames), Explain.StatFlags, Topics.CoreFrames);
            Add("Frames with Auxiliary Data", Counted(AuxiliaryFrames), Explain.StatFlags, Topics.CoreFrames);
            Add("Stored Frame Checksums", Counted(CrcFrames), Explain.StatStoredChecksums, Topics.Crc);
        }

        Add("Failed Frame Checksums", Counted(CrcErrors), Explain.StatCrcErrors, Topics.Crc);
        Add("Coding Components", ComponentsText(), Explain.StatComponents, Topics.ExtensionSubstream);
        if (Lossless is { } sets)
        {
            Add("Lossless Channel Sets", NodeValue.Integer(sets.Count, "channel sets", "channel set"), Explain.StatLosslessSets, Topics.Lossless);
            Add("Lossless Channels", NodeValue.Integer(sets.Sum(s => s.Channels), "channels", "channel"), Explain.StatLosslessChannels, Topics.Lossless);
            Add("Lossless Sample Rate", NodeValue.Integer(sets.Max(s => s.SampleRate), "Hz"), Explain.StatLosslessRate, Topics.Lossless);
            Add("Lossless Source PCM Resolution", _losslessResolutions.Count == 1 ? NodeValue.Integer(_losslessResolutions.First(), "bits", "bit")
                : string.Join(", ", _losslessResolutions.Order().Select(r => Counts.Of(r, "bit", "bits"))), Explain.StatLosslessResolution, Topics.Lossless);
            Add("Lossless Storage Bit Width", NodeValue.Integer(sets.Max(s => s.StorageWidth), "bits", "bit"), Explain.StatLosslessWidth, Topics.Lossless);
        }

        CoreNode = null;
        if (Lossless is not null && key.HasCore && Figures.AverageBitrate is { } average && Figures.Bytes > 0)
        {
            double core = average * Figures.CoreBytes / Figures.Bytes;
            CoreNode = Add("Core Bitrate", NodeValue.Decimal(DecimalRounding.Round(core, 1), 1, "kbps"), Explain.StatCoreBitrate, Topics.Lossless);
            Add("Lossless Bitrate", NodeValue.Decimal(DecimalRounding.Round(average - core, 1), 1, "kbps"), Explain.StatLosslessBitrate, Topics.Lossless);
        }

        XllAnchors = XllFigures.AddTo(statistics, cover);
        RatioNode = Lossless is null ? null : CompressionRatio.AddTo(statistics, (name, value, description) => cover(name, value, NodeKind.Detail, description, null),
            LosslessPcmBitsPerSecond, Figures.AverageBitrate, Figures.MinimumBitrate, Figures.MaximumBitrate);

        if (_firstAsset is not null)
        {
            Add("Audio Assets", NodeValue.Integer(_assets, "assets", "asset"), Explain.StatAssets, Topics.ExtensionSubstream);
        }

        Add("HasExtensionSubstream", NodeValue.Boolean(SubstreamFrames > 0), Explain.HasExtensionSubstream, Topics.ExtensionSubstream);
        Add("IsLossless", NodeValue.Boolean(HasLossless), Explain.IsLossless, Topics.ExtensionSubstream);
        if (HasLossless)
        {
            Add("HasDtsX", NodeValue.Boolean((_profileUnion & Tables.FlagDtsX) != 0), Explain.HasDtsX, Topics.Lossless);
            Add("HasDtsXImax", NodeValue.Boolean((_profileUnion & Tables.FlagDtsXImax) != 0), Explain.HasDtsXImax, Topics.Lossless);
        }

        Node profile = Add("Profile", Codec, Explain.Profile, Topics.ExtensionSubstream);
        profile.Add(cover("Evidence", ProfileEvidence(), NodeKind.Detail, Explain.Evidence, null));
        return statistics;
    }

    private NodeValue ComponentsText()
    {
        string names = Tables.ComponentNames(_componentUnion);
        int construction = Tables.StreamConstructionOf(_componentUnion);
        return construction > 0 ? $"{names} (StreamConstruction {construction})" : names;
    }

    private string ProfileEvidence()
    {
        if ((_profileUnion & Tables.ExtensionLbr) != 0)
        {
            return "the first asset of the extension substream has the low bit rate component (LBR, mask 0x100)";
        }

        if ((_profileUnion & Tables.ExtensionXll) != 0)
        {
            if ((_profileUnion & (Tables.FlagDtsX | Tables.FlagDtsXImax)) != 0)
            {
                return "the first asset of the extension substream has the lossless component (XLL, mask 0x200), whose frame has the sync word of DTS:X data"
                    + ((_profileUnion & Tables.FlagDtsXImax) != 0 ? " in the form FFmpeg reads as IMAX" : string.Empty) + " after its band data";
            }

            return "the first asset of the extension substream has the lossless component (XLL, mask 0x200)";
        }

        if ((_profileUnion & (Tables.ExtensionXbr | Tables.ExtensionXxch | Tables.ExtensionX96)) != 0)
        {
            return "the first asset of the extension substream has XBR, XXCH or X96 (mask 0x020, 0x040 or 0x080)";
        }

        if ((_profileUnion & Tables.CoreSubstreamX96) != 0)
        {
            return "the core has the X96 extension, found at the distance from the end of the frame that its size gives";
        }

        if ((_profileUnion & (Tables.CoreSubstreamXch | Tables.CoreSubstreamXxch)) != 0)
        {
            return "the core has the XCh or the XXCH extension, found where its sync word and its size or CRC say";
        }

        return (_profileUnion & Tables.CoreSubstreamCore) != 0 ? "a core with no extension" : "an extension substream without any of those components";
    }

    private static string RateText(int code) => code switch
    {
        22 => "1,411.2 kbps",
        <= 24 => $"{Counts.Number(Tables.RateTenths(code) / 10)} kbps",
        Tables.RateOpen => "open",
        Tables.RateVariable => "variable (30)",
        Tables.RateLossless => "lossless (31)",
        _ => $"{code} (invalid)",
    };

    public int AssetChannels => _assetChannels;

    public int FirstAssetUnits => _firstAssetUnits;
}

// 5.2 and 7: the names a stream's components are usually given.
internal static class Profile
{
    public static string Name(int components)
    {
        if ((components & Tables.ExtensionLbr) != 0)
        {
            return "DTS Express";
        }

        if ((components & Tables.ExtensionXll) != 0)
        {
            return (components & Tables.FlagDtsXImax) != 0 ? "DTS-HD Master Audio + DTS:X IMAX" : (components & Tables.FlagDtsX) != 0 ? "DTS-HD Master Audio + DTS:X" : "DTS-HD Master Audio";
        }

        if ((components & (Tables.ExtensionXbr | Tables.ExtensionXxch | Tables.ExtensionX96)) != 0)
        {
            return "DTS-HD High Resolution Audio";
        }

        if ((components & Tables.CoreSubstreamX96) != 0)
        {
            return "DTS 96/24";
        }

        if ((components & (Tables.CoreSubstreamXch | Tables.CoreSubstreamXxch)) != 0)
        {
            return "DTS-ES";
        }

        return "DTS";
    }
}

// A unit a stream with a core passed by while it waited for lossless headers it could read, with what a core session needs to take it over.
internal sealed record PassedUnit(UnitFacts Facts, byte[]? Packed, UnitLayout Layout, DtsAnalysis.Region Region, bool FailsContainerCheck, bool FollowsGap, bool ReadsExtension);
