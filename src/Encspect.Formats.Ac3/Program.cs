using System.Globalization;
using Encspect.Core;

namespace Encspect.Formats.Ac3;

// One program: the frames of an independent substream (or of AC-3) with one configuration, and
// the dependent substreams that follow each of its frames (Annex E 2.3.1.2). A program frame is
// an independent frame with its dependents; the figures count program frames.
internal sealed class Program(Ac3Analysis.ProgramKey key, int firstFrame)
{
    private readonly List<int> _dialnorms = [];
    private readonly List<int> _dialnorms2 = [];

    // Those of frames whose checksums did not fail: what the stream is taken to state (docs/design/stated-gain.md).
    private readonly List<int> _statedDialnorms = [];
    private readonly List<int> _statedDialnorms2 = [];
    private readonly StatedLoudness _loudness = new();
    private Node? _dialnormNode;
    private Node? _dialnorm2Node;
    private readonly List<int> _bsmods = [];
    private readonly HashSet<int> _nominal = [];
    private readonly HashSet<int> _sizes = [];
    private readonly List<Token> _pendingDependents = [];
    private long _pendingOffset = -1;
    private int _pendingBytes;
    private int _pendingSamples;
    private bool _pendingLost;
    private bool _pendingCut;
    private int _pendingDependentIds;
    private bool _firstProgramFrame = true;
    private List<Token>? _dependentTokens;
    private Ac3Analysis.Region? _firstRegion;
    private long _spanStart = long.MaxValue;
    private long _spanEnd;

    // The gains the program frames state, in hundredths of a dB, with the offset of each frame, for "DRC Gain" and "Compression Gain".
    private readonly ChunkedList<long> _drcOffsets = new();
    private readonly ChunkedList<short> _drcGains = new();
    private readonly ChunkedList<long> _comprOffsets = new();
    private readonly ChunkedList<short> _comprGains = new();
    private int _pendingDrc = FrameResult.None;
    private int _pendingCompr = FrameResult.None;
    private int _pendingLastDrc = FrameResult.None;
    private int _pendingLastCompr = FrameResult.None;
    private readonly List<DependentGainFlags> _pendingGainFlags = [];

    // What the program frames state of the moment: the loudness and true peak of EMDF payload 1 in tenths and the portable device gain of payload 4 in hundredths of a dB.
    private readonly FrameValues _shortTerm = new(10);
    private readonly FrameValues _momentary = new(10);
    private readonly FrameValues _truePeak = new(10);
    private readonly FrameValues _portableDrc = new(100);

    // What a dependent frame says about its gain words, for the check of Annex E 3.8.5.
    internal readonly record struct DependentGainFlags(long Offset, bool HasCompre, int CompreStart, int CompreEnd, string? FlagName, int FlagStart, int FlagEnd);

    // Called when a program frame with dependent frames is complete, with what each says, in order.
    public Action<IReadOnlyList<DependentGainFlags>>? DependentsComplete { get; set; }

    public Ac3Analysis.ProgramKey Key => key;

    public int FirstFrame => firstFrame;

    // The decoder's feed, for an AC-3 program that has one.
    public DecodeFeed? Feed { get; set; }

    // Set where the program that followed may only be its damaged continuation: its end is then a loss.
    public bool EndsAtLoss { get; set; }

    public HashSet<Ac3Analysis.Region> Regions { get; } = [];

    public StreamFigures Figures { get; } = new(key.SampleRate);

    // The coding series, recorded while the frames are read.
    public CodingRecorder Recorder { get; } = new(key);

    // The declared samples of the program frames that are cut, or whose syntax breaks so that the rest of the frame is not read.
    public long LostSamples { get; private set; }

    public bool HasEac3 { get; private set; } = key.IsEac3;

    public string Codec => HasEac3 ? "E-AC-3" : "AC-3";

    public string Name => key.IsEac3 ? $"independent substream {key.Id}" : "the AC-3 stream";

    public IReadOnlyList<Speaker> Layout { get; private set; } = [];

    public bool IsVbr => key.IsEac3 || HasEac3 ? _sizes.Count > 1 : _nominal.Count > 1;

    private int DependentFrames { get; set; }

    private int CrcErrors { get; set; }

    private int CompressionFrames { get; set; }

    private int Blocks { get; set; }

    private int BlocksRead { get; set; }

    private int BlockSwitching { get; set; }

    private int DynamicRange { get; set; }

    private int Coupling { get; set; }

    private int Rematrixing { get; set; }

    private int RematrixedBands { get; set; }

    private int RematrixingBands { get; set; }

    private int SpectralExtension { get; set; }

    private int DeltaBitAllocation { get; set; }

    private long SkipBytes { get; set; }

    private long AuxiliaryBits { get; set; }

    private int EmdfContainers { get; set; }

    private int JocFrames { get; set; }

    private int ExtensionFrames { get; set; }

    private int MinObjects { get; set; } = int.MaxValue;

    private int MaxObjects { get; set; }

    private int MinComplexity { get; set; } = int.MaxValue;

    private int MaxComplexity { get; set; } = -1;

    // Whether the frames carry joint object coding, and the objects it reconstructs (the most any
    // frame gives), or null where no frame says.
    public bool HasObjectAudio => JocFrames > 0;

    public int? JocObjectCount => MaxObjects > 0 ? MaxObjects : null;

    private readonly long[] _strategies = new long[4];

    public Ac3Analysis.Region? FirstRegion => _firstRegion;

    // Where the program's frames lie in the first region it appears in (its statistics cover them).
    public long SpanStart => _spanStart;

    public long SpanEnd => _spanEnd;

    public void Cover(Ac3Analysis.Region region, long offset, int length)
    {
        _firstRegion ??= region;
        if (region == _firstRegion)
        {
            _spanStart = Math.Min(_spanStart, offset);
            _spanEnd = Math.Max(_spanEnd, offset + length);
        }
    }

    // Whether a dependent frame did not join its program frame: a program frame holds at most one
    // dependent substream of each ID, so at most 8 (Annex E 2.3.1.2), and the one that repeats an ID
    // ends the program frame. The dependent frames after it, up to the next independent frame, are
    // left out of the program frames, so a program frame never grows beyond 9 frames.
    public bool Add(int index, long offset, int length, SyncFrame header, FrameResult result, bool crcError, bool isLost, bool isCut = false)
    {
        if (header.IsDependent)
        {
            HasEac3 = true;
            int bit = 1 << header.SubstreamId;
            if (_pendingOffset < 0 || (_pendingDependentIds & bit) != 0)
            {
                // Left out of the figures and the statistics alike.
                Complete();
                return true;
            }

            DependentFrames++;
            _pendingDependentIds |= bit;
            _pendingBytes += length;
            _pendingLost |= isLost;
            _pendingCut |= isCut;
            _pendingDependents.AddRange(DependentTokens(header, result));
            _pendingLastDrc = DynamicRangeOf(result);
            _pendingLastCompr = result.CompressionLowest;
            _pendingGainFlags.Add(new(offset, result.HasCompression, result.CompreStart, result.CompreEnd, result.GainFlagName, result.GainFlagStart, result.GainFlagEnd));
        }
        else
        {
            Complete();
            _pendingOffset = offset;
            _pendingDependentIds = 0;
            _pendingBytes = length;
            _pendingSamples = header.Samples;
            _pendingLost = isLost;
            _pendingCut = isCut;
            _pendingDrc = DynamicRangeOf(result);
            _pendingCompr = result.CompressionLowest;
            _pendingLastDrc = FrameResult.None;
            _pendingLastCompr = FrameResult.None;
            _pendingGainFlags.Clear();
            _shortTerm.Pending = null;
            _momentary.Pending = null;
            _truePeak.Pending = null;
            _portableDrc.Pending = null;
            _nominal.Add(header.NominalBitrate);
            if (result.Dialnorm >= 0 && !_dialnorms.Contains(result.Dialnorm))
            {
                _dialnorms.Add(result.Dialnorm);
            }

            if (result.Dialnorm2 >= 0 && !_dialnorms2.Contains(result.Dialnorm2))
            {
                _dialnorms2.Add(result.Dialnorm2);
            }

            if (!crcError)
            {
                if (result.Dialnorm >= 0 && !_statedDialnorms.Contains(result.Dialnorm))
                {
                    _statedDialnorms.Add(result.Dialnorm);
                }

                if (result.Dialnorm2 >= 0 && !_statedDialnorms2.Contains(result.Dialnorm2))
                {
                    _statedDialnorms2.Add(result.Dialnorm2);
                }
            }

            if (result.Bsmod >= 0 && !_bsmods.Contains(result.Bsmod))
            {
                _bsmods.Add(result.Bsmod);
            }

        }

        // What a cut frame holds is in no tally.
        if (isCut)
        {
            return false;
        }

        EmdfContainers += result.EmdfContainers;
        if (result.HasJoc)
        {
            JocFrames++;
            if (result.JocObjects > 0)
            {
                MinObjects = Math.Min(MinObjects, result.JocObjects);
                MaxObjects = Math.Max(MaxObjects, result.JocObjects);
            }
        }

        if (result.ExtensionFlag == 1)
        {
            ExtensionFrames++;
            MinComplexity = Math.Min(MinComplexity, result.ComplexityIndex);
            MaxComplexity = Math.Max(MaxComplexity, result.ComplexityIndex);
        }

        if (!crcError)
        {
            // The momentary loudness and the true peak each cover the time since the one before (H.3.1.3.14, H.3.1.3.48), so the payloads of one frame
            // cover different stretches and the highest counts; the 3 second loudness takes the last. A later frame of the program unit states the whole program's.
            int? shortTerm = null;
            int? momentary = null;
            int? truePeak = null;
            foreach (EmdfLoudness loudness in result.Loudness)
            {
                _loudness.Add(loudness);
                shortTerm = loudness.ShortTerm ?? shortTerm;
                momentary = Highest(momentary, loudness.Momentary);
                truePeak = Highest(truePeak, loudness.TruePeak);
            }

            _shortTerm.Pending = shortTerm ?? _shortTerm.Pending;
            _momentary.Pending = momentary ?? _momentary.Pending;
            _truePeak.Pending = truePeak ?? _truePeak.Pending;
        }

        if (result.PortableDrc != FrameResult.None)
        {
            _portableDrc.Pending = result.PortableDrc;
        }

        Recorder.Frame(result);
        CrcErrors += crcError ? 1 : 0;
        Blocks += result.Blocks;
        BlocksRead += result.BlocksRead;
        BlockSwitching += result.BlockSwitchBlocks;
        DynamicRange += result.DynamicRangeBlocks;
        Coupling += result.CouplingBlocks;
        Rematrixing += result.RematrixingBlocks;
        RematrixedBands += result.RematrixedBands;
        RematrixingBands += result.RematrixingBands;
        SpectralExtension += result.SpectralExtensionBlocks;
        DeltaBitAllocation += result.DeltaBitAllocationBlocks;
        SkipBytes += result.SkipBytes;
        AuxiliaryBits += Math.Max(0, result.AuxiliaryBits);
        for (int i = 0; i < 4; i++)
        {
            _strategies[i] += result.ExponentStrategies[i];
        }

        return false;
    }

    private static int? Highest(int? first, int? second) => first is null || second > first ? second ?? first : first;

    private static int DynamicRangeOf(FrameResult result) => result.DynamicRangeBlocks > 0 ? result.DynamicRangeLowest : FrameResult.None;

    // "DRC Gain" and "Compression Gain": a point per program frame that states the gain, at its offset. A program with dependent
    // substreams takes the words of its last one, and no point where it has none (Annex E 3.8.5).
    public Node? DrcAnchor { get; private set; }

    public Node? CompressionAnchor { get; private set; }

    public List<Series> GainSeries()
    {
        var series = new List<Series>();
        AddGain(series, "DRC Gain", _drcOffsets, _drcGains, DrcAnchor, Explain.DrcGainSeries, Tables.DynamicRangeMinimum, Tables.DynamicRangeMaximum);
        AddGain(series, "Compression Gain", _comprOffsets, _comprGains, CompressionAnchor, Explain.CompressionGainSeries, Tables.CompressionMinimum, Tables.CompressionMaximum);
        _shortTerm.AddTo(series, "Stated Short-Term Loudness", "LUFS", Explain.ShortTermSeries);
        _momentary.AddTo(series, "Stated Momentary Loudness", "LUFS", Explain.MomentarySeries);
        _truePeak.AddTo(series, "Stated True Peak", "dBTP", Explain.TruePeakSeries);
        _portableDrc.AddTo(series, "Portable DRC Gain", "dB", Explain.PortableDrcSeries, ValueRange.Between(Tables.CompressionMinimum / 100.0, Tables.CompressionMaximum / 100.0));
        return series;
    }

    private static void AddGain(List<Series> series, string name, ChunkedList<long> offsets, ChunkedList<short> gains, Node? anchor, string description, int minimum, int maximum)
    {
        if (gains.Count == 0)
        {
            return;
        }

        var x = new double[gains.Count];
        var y = new double[gains.Count];
        for (int i = 0; i < x.Length; i++)
        {
            x[i] = offsets[i];
            y[i] = gains[i] / 100.0;
        }

        series.Add(new Series(name, "dB", SeriesAxis.FrameOffset, x, y, anchor) { Description = description, Quantity = name, DeclaredRange = ValueRange.Between(minimum / 100.0, maximum / 100.0) });
    }

    // One value for each program frame that states it, in units of 1/scale, with the frame's offset.
    private sealed class FrameValues(int scale)
    {
        private readonly ChunkedList<long> _offsets = new();
        private readonly ChunkedList<short> _values = new();

        public int? Pending { get; set; }

        public void Complete(long offset)
        {
            if (Pending is { } value)
            {
                _offsets.Add(offset);
                _values.Add((short)value);
            }
        }

        public void AddTo(List<Series> series, string name, string unit, string description, ValueRange? range = null)
        {
            if (_values.Count == 0)
            {
                return;
            }

            var x = new double[_values.Count];
            var y = new double[_values.Count];
            for (int i = 0; i < x.Length; i++)
            {
                x[i] = _offsets[i];
                y[i] = _values[i] / (double)scale;
            }

            series.Add(new Series(name, unit, SeriesAxis.FrameOffset, x, y) { Description = description, Quantity = name, DeclaredRange = range });
        }
    }

    public void Close()
    {
        Complete();
        if (_dependentTokens is null)
        {
            Layout = Speakers(IndependentTokens(), []);
        }
    }

    private void Complete()
    {
        if (_pendingOffset < 0)
        {
            return;
        }

        // A frame the data or the container cuts counts in the samples and the lost samples only, not in the frame count, the sizes or the bitrates.
        if (_pendingCut)
        {
            Figures.AddCut(_pendingSamples);
        }
        else
        {
            Figures.Add(_pendingOffset, _pendingBytes, _pendingSamples);
        }

        if (!_pendingCut)
        {
            _shortTerm.Complete(_pendingOffset);
            _momentary.Complete(_pendingOffset);
            _truePeak.Complete(_pendingOffset);
            _portableDrc.Complete(_pendingOffset);

            // A program with dependent substreams takes its words from the last one only (Annex E 3.8.5): the independent substream's are ignored.
            bool hasDependents = _pendingGainFlags.Count > 0;
            int drc = hasDependents ? _pendingLastDrc : _pendingDrc;
            if (drc != FrameResult.None)
            {
                _drcOffsets.Add(_pendingOffset);
                _drcGains.Add((short)drc);
            }

            int compr = hasDependents ? _pendingLastCompr : _pendingCompr;
            if (compr != FrameResult.None)
            {
                CompressionFrames++;
                _comprOffsets.Add(_pendingOffset);
                _comprGains.Add((short)compr);
            }

            if (hasDependents && !_pendingLost)
            {
                DependentsComplete?.Invoke(_pendingGainFlags);
            }
        }

        _pendingDrc = _pendingCompr = _pendingLastDrc = _pendingLastCompr = FrameResult.None;
        _pendingGainFlags.Clear();

        if (_pendingLost)
        {
            LostSamples += _pendingSamples;
        }

        if (_pendingCut)
        {
            Recorder.Discard();
        }
        else
        {
            Recorder.EndUnit();
        }

        if (!_pendingCut)
        {
            _sizes.Add(_pendingBytes);
        }

        if (_firstProgramFrame)
        {
            _dependentTokens = [.. _pendingDependents];
            Layout = Speakers(IndependentTokens(), _dependentTokens);
            _firstProgramFrame = false;
        }

        _pendingDependents.Clear();
        _pendingOffset = -1;
    }

    // The channel locations a coded configuration holds (Table 5.8), and those of a dependent
    // substream: its custom channel map where it has one, else its acmod and lfeon (Annex E
    // 2.3.1.7 and 2.3.1.8).
    private List<Token> IndependentTokens() => AcmodTokens(key.Acmod, key.Lfeon);

    private static List<Token> AcmodTokens(int acmod, bool lfeon)
    {
        List<Token> tokens = acmod switch
        {
            0 => [Token.Channel1, Token.Channel2],
            1 => [Token.C],
            2 => [Token.L, Token.R],
            3 => [Token.L, Token.C, Token.R],
            4 => [Token.L, Token.R, Token.S],
            5 => [Token.L, Token.C, Token.R, Token.S],
            6 => [Token.L, Token.R, Token.Ls, Token.Rs],
            _ => [Token.L, Token.C, Token.R, Token.Ls, Token.Rs],
        };
        if (lfeon)
        {
            tokens.Add(Token.Lfe);
        }

        return tokens;
    }

    // The channel locations of a substream's coded channels, in coded order: an independent substream's acmod and lfeon, a dependent one's custom channel map or else its acmod and lfeon.
    internal static List<Token> TokensOf(SyncFrame header, FrameResult result) => header.IsDependent ? DependentTokens(header, result) : AcmodTokens(header.Acmod, header.Lfeon);

    private static List<Token> DependentTokens(SyncFrame header, FrameResult result)
    {
        if (!result.HasChannelMap)
        {
            return AcmodTokens(header.Acmod, header.Lfeon);
        }

        var tokens = new List<Token>();
        for (int bit = 0; bit < 16; bit++)
        {
            if ((result.ChannelMap & (0x8000 >> bit)) == 0)
            {
                continue;
            }

            switch (bit)
            {
                case 0: tokens.Add(Token.L); break;
                case 1: tokens.Add(Token.C); break;
                case 2: tokens.Add(Token.R); break;
                case 3: tokens.Add(Token.Ls); break;
                case 4: tokens.Add(Token.Rs); break;
                case 5: tokens.AddRange([Token.Lc, Token.Rc]); break;
                case 6: tokens.AddRange([Token.Lrs, Token.Rrs]); break;
                case 7: tokens.Add(Token.Cs); break;
                case 8: tokens.Add(Token.Ts); break;
                case 9: tokens.AddRange([Token.Lsd, Token.Rsd]); break;
                case 10: tokens.AddRange([Token.Lw, Token.Rw]); break;
                case 11: tokens.AddRange([Token.Vhl, Token.Vhr]); break;
                case 12: tokens.Add(Token.Vhc); break;
                case 13: tokens.AddRange([Token.Lts, Token.Rts]); break;
                case 14: tokens.Add(Token.Lfe2); break;
                default: tokens.Add(Token.Lfe); break;
            }
        }

        return tokens;
    }

    // The program's speakers: the independent substream's channels in coded order, then each
    // location a dependent substream adds; a location the independent substream has is a
    // replacement and adds nothing. With a rear pair, or a back center and no surround direct pair, the surround pair is the side pair
    // (architecture.md, "Channel layout"). Lts/Rts are the top back pair and the surround direct pair the side
    // pair, as ffprobe's channel layout names them on the coding fixtures (the locations are TS 102 366 Table E.1.4, E.1.3.1.8).
    // The channels the decoder outputs for an audio coding mode and LFE flag, in the coded order (no dependent substream's channels).
    internal static IReadOnlyList<Speaker> LayoutOf(int acmod, bool lfeon) => Speakers(AcmodTokens(acmod, lfeon), []);

    // The program's locations: the independent substream's, then those a dependent substream adds.
    internal static List<Token> Merge(List<Token> independent, IEnumerable<Token> dependents)
    {
        var tokens = new List<Token>(independent);
        foreach (Token token in dependents)
        {
            if (!tokens.Contains(token))
            {
                tokens.Add(token);
            }
        }

        return tokens;
    }

    private static IReadOnlyList<Speaker> Speakers(List<Token> independent, List<Token> dependents) => SpeakersOf(Merge(independent, dependents));

    internal static IReadOnlyList<Speaker> SpeakersOf(List<Token> tokens)
    {
        bool side = tokens.Contains(Token.Lrs)
            || ((tokens.Contains(Token.S) || tokens.Contains(Token.Cs)) && !tokens.Contains(Token.Lsd) && !tokens.Contains(Token.Rsd));
        var speakers = new List<Speaker>();
        foreach (Token token in tokens)
        {
            Speaker speaker = token switch
            {
                Token.L => Speaker.FrontLeft,
                Token.R => Speaker.FrontRight,
                Token.C => Speaker.FrontCenter,
                Token.Ls => side ? Speaker.SideLeft : Speaker.BackLeft,
                Token.Rs => side ? Speaker.SideRight : Speaker.BackRight,
                Token.S or Token.Cs => Speaker.BackCenter,
                Token.Lc => Speaker.FrontLeftOfCenter,
                Token.Rc => Speaker.FrontRightOfCenter,
                Token.Lrs => Speaker.BackLeft,
                Token.Rrs => Speaker.BackRight,
                Token.Ts => Speaker.TopCenter,
                Token.Lsd => Speaker.SideLeft,
                Token.Rsd => Speaker.SideRight,
                Token.Lw => Speaker.FrontLeftWide,
                Token.Rw => Speaker.FrontRightWide,
                Token.Vhl => Speaker.TopFrontLeft,
                Token.Vhr => Speaker.TopFrontRight,
                Token.Vhc => Speaker.TopFrontCenter,
                Token.Lts => Speaker.TopBackLeft,
                Token.Rts => Speaker.TopBackRight,
                Token.Lfe => Speaker.LowFrequency,
                Token.Lfe2 => Speaker.LowFrequency2,
                _ => Speaker.Discrete,
            };

            // A position taken twice (the surround direct pair beside a side pair) has no speaker
            // of its own.
            speakers.Add(speaker != Speaker.Discrete && speakers.Contains(speaker) ? Speaker.Discrete : speaker);
        }

        return speakers;
    }

    public Node Statistics(Func<string, NodeValue?, NodeKind, string, string?, Node> cover, out Node bitrate, out CodingNodes coding)
    {
        // Only AC-3 states a nominal bitrate (bsid 8 and below, frmsizecod); E-AC-3 frames state their sizes only.
        Figures.StatedVariable = !key.IsEac3 && !HasEac3 && _nominal.Count > 0 ? _nominal.Count > 1 : null;
        Node statistics = Figures.Statistics((name, value, kind, description) => cover(name, value, kind, description, null), "Frame", "Frames", out bitrate, node =>
        {
            if (LostSamples > 0)
            {
                node.Add(cover("Lost Samples", StreamInfo.LostSamplesValue(LostSamples, Figures.Samples, Figures.SampleRate), NodeKind.Detail, StreamInfo.LostSamplesDescription, StreamInfo.LostSamplesTopic));
            }
        });
        Node Add(string name, NodeValue value, string description, string? topic = null) =>
            statistics.Add(cover(name, value, NodeKind.Detail, description, topic));

        NodeValue Blocked(int count) => NodeValue.Integer(count, "blocks", "block");
        Node? switching = null, coupling = null, rematrixing = null, spectral = null, bandwidth = null, range = null;

        if (DependentFrames > 0)
        {
            Add("Dependent Frames", NodeValue.Integer(DependentFrames, "frames", "frame"), Explain.StatDependentFrames, Topics.Eac3Substreams);
        }

        if (!key.IsEac3 && _nominal.Count > 0)
        {
            Add("Nominal Bitrate", _nominal.Count == 1 ? NodeValue.Integer(_nominal.First(), "kbps") : string.Join(", ", _nominal.Order().Select(n => $"{Counts.Number(n)} kbps")),
                Explain.StatNominalBitrate, Topics.BitrateModes);
        }

        _dialnormNode = AddDialnorm("Dialogue Normalization", _dialnorms);
        _dialnorm2Node = AddDialnorm("Dialogue Normalization 2", _dialnorms2);

        Node? AddDialnorm(string name, List<int> values) => values.Count == 0 ? null
            : Add(name, values.Count == 1 ? Ac3Names.DialogueNormalization(values[0])
                : string.Join(", ", values.Select(d => d == 0 ? "0 (reserved)" : $"-{d} dB")), Explain.StatDialnorm, Topics.DialogueNormalization);

        _loudness.AddStatistics((name, value, description) => Add(name, value, description, Topics.LoudnessMetadata));

        if (_bsmods.Count > 0)
        {
            Add("Bit Stream Mode", string.Join("; ", _bsmods.Select(b => $"{b} ({Ac3Names.ServiceType(b, key.Acmod)})")), Explain.StatBsmod);
        }

        CompressionAnchor = Add("Frames with Compression Gain", NodeValue.Integer(CompressionFrames, "frames", "frame"), Explain.StatCompression, Topics.DialogueNormalization);
        Add("Failed Frame Checksums", NodeValue.Integer(CrcErrors, "frames", "frame"), Explain.StatCrcErrors, Topics.Crc);
        Add("Audio Blocks", Blocked(Blocks), Explain.StatBlocks, Topics.AudioBlocks);
        Add("Audio Blocks Read", Blocked(BlocksRead), Explain.StatBlocksRead, Topics.AudioBlocks);
        if (BlocksRead > 0)
        {
            switching = Add("Blocks with Block Switching", Blocked(BlockSwitching), Explain.StatBlockSwitching, Topics.AudioBlocks);
            DrcAnchor = Add("Blocks with Dynamic Range Gain", Blocked(DynamicRange), Explain.StatDynamicRange, Topics.DialogueNormalization);
            if (key.Acmod >= 2)
            {
                coupling = Add("Blocks with Coupling", Blocked(Coupling), Explain.StatCoupling, Topics.Coupling);
            }

            if (key.Acmod == 2)
            {
                rematrixing = Add("Blocks with Rematrixing", Blocked(Rematrixing), Explain.StatRematrixing, Topics.Rematrixing);
                Add("Bands Coded as Sum/Difference", $"{Counts.Number(RematrixedBands)} of {Counts.Number(RematrixingBands)}", Explain.StatRematrixedBands, Topics.Rematrixing);
            }

            if (key.IsEac3)
            {
                spectral = Add("Blocks with Spectral Extension", Blocked(SpectralExtension), Explain.StatSpectralExtension, Topics.SpectralExtension);
                if (Recorder.FirstExtension is { } extension)
                {
                    int copyStart = Recorder.ExtensionHertz(extension.CopyStart), begin = Recorder.ExtensionHertz(extension.Begin), end = Recorder.ExtensionHertz(extension.End);
                    range = Add("Replicated Range", string.Create(CultureInfo.InvariantCulture, $"{Counts.Number(begin)} to {Counts.Number(end)} Hz"), Explain.StatReplicatedRange, Topics.ReplicatedBands);
                    range.Add(cover("Source Start", NodeValue.Integer(copyStart, "Hz"), NodeKind.Detail, Explain.StatSourceStart, null));
                }
            }

            Add("Blocks with Delta Bit Allocation", Blocked(DeltaBitAllocation), Explain.StatDeltaBitAllocation, Topics.AudioBlocks);
            Node strategies = Add("Exponent Strategies", NodeValue.Integer(_strategies.Sum(), "exponent sets", "exponent set"), Explain.StatExponentStrategies, Topics.AudioBlocks);
            string[] names = ["D15", "D25", "D45", "Reuse"];
            for (int i = 0; i < 4; i++)
            {
                strategies.Add(cover(names[i], NodeValue.Integer(_strategies[i], "exponent sets", "exponent set"), NodeKind.Detail, Explain.StatExponentStrategy, null));
            }

            Add("Skip Field Bytes", NodeValue.Integer(SkipBytes, "bytes"), Explain.StatSkipBytes);
            Add("Auxiliary Data", NodeValue.Integer(AuxiliaryBits, "bits"), Explain.StatAuxiliary);
            if (Recorder.Bandwidths.Count > 0)
            {
                SortedDictionary<int, long> hertz = Recorder.Bandwidths;
                bandwidth = Add("Coded Bandwidth", null!, Explain.StatCodedBandwidth, Topics.CodedBandwidth);
                bandwidth.Add(cover("Lowest", NodeValue.Integer(hertz.Keys.First(), "Hz"), NodeKind.Detail, Explain.BandwidthLowest, null));
                bandwidth.Add(cover("Most Common", NodeValue.Integer(hertz.MaxBy(b => b.Value).Key, "Hz"), NodeKind.Detail, Explain.BandwidthMostCommon, null));
                bandwidth.Add(cover("Highest", NodeValue.Integer(hertz.Keys.Last(), "Hz"), NodeKind.Detail, Explain.BandwidthHighest, null));
            }
        }

        if (EmdfContainers > 0 || ExtensionFrames > 0)
        {
            Add("EMDF Containers", NodeValue.Integer(EmdfContainers, "containers", "container"), Explain.StatEmdfContainers, Topics.ObjectAudio);
            Add("Frames with Object Audio", NodeValue.Integer(JocFrames, "frames", "frame"), Explain.StatObjectAudioFrames, Topics.ObjectAudio);
            Add("Frames with Extension Type A", NodeValue.Integer(ExtensionFrames, "frames", "frame"), Explain.StatExtensionFrames, Topics.ObjectAudio);
            if (MaxObjects > 0)
            {
                Add("JOC Object Count", Range(MinObjects, MaxObjects, "objects", "object"), Explain.StatObjectCount, Topics.ObjectAudio);
            }

            if (MaxComplexity >= 0)
            {
                Add("Complexity Index Type A", Range(MinComplexity, MaxComplexity, null, null), Explain.StatComplexityIndex, Topics.ObjectAudio);
            }
        }

        coding = new CodingNodes(switching, coupling, rematrixing, spectral, bandwidth, range);
        return statistics;
    }

    // The dialogue levels of the program's frames as claims (docs/design/stated-gain.md), after Statistics built the nodes they point at. The level is in dB below full scale: a
    // code of 1 to 31 is -1 to -31 dB, and the reserved 0 is read as -31 (A/52 5.4.2.8). A 1+1 stream states one for each of its two programs.
    public void AddStatedLevels(StatedLevelList levels)
    {
        Add(_statedDialnorms, _dialnormNode, "dialnorm");
        Add(_statedDialnorms2, _dialnorm2Node, "dialnorm2");
        _loudness.AddStatedLevels(levels, Codec);

        void Add(List<int> codes, Node? node, string field)
        {
            if (node is null || codes.Count == 0)
            {
                return;
            }

            List<int> hundredths = [.. codes.Select(c => c == 0 ? -3100 : -100 * c)];
            levels.Add(new StatedLevel
            {
                Quantity = StatedQuantity.DialogueLevel,
                Lowest = hundredths.Min(),
                Highest = hundredths.Max(),
                Unit = "dBFS",
                Field = field,
                Carrier = Codec,
                Source = node,
                Description = Explain.StatedDialnorm,
            });
        }
    }

    private static NodeValue Range(int low, int high, string? unit, string? singular) =>
        low == high ? (unit is null ? NodeValue.Integer(low) : NodeValue.Integer(low, unit, singular!)) : $"{low} to {high}{(unit is null ? string.Empty : " " + unit)}";

    internal enum Token
    {
        Channel1,
        Channel2,
        L,
        C,
        R,
        Ls,
        Rs,
        S,
        Lc,
        Rc,
        Lrs,
        Rrs,
        Cs,
        Ts,
        Lsd,
        Rsd,
        Lw,
        Rw,
        Vhl,
        Vhr,
        Vhc,
        Lts,
        Rts,
        Lfe2,
        Lfe,
    }
}
