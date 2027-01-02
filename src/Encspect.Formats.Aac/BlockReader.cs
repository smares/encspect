using System.Numerics;
using Encspect.Core;

namespace Encspect.Formats.Aac;

// Reads a raw_data_block (ISO/IEC 14496-3 4.4.2.1) element by element, the channel
// elements' individual_channel_streams included: ics_info, section_data, scale_factor_data with its
// Huffman-coded differences, pulse_data, tns_data, gain_control_data and spectral_data decoded
// through codebooks 1 to 11 with their escapes, without dequantizing; and the fill elements'
// extension payloads, SBR data up to its extensions. One pass reads a stream's blocks in order and
// counts their coding (CodingTally), noting what a skeleton leaves out (Cuts) and where each
// element lies (Elements, for the ADTS CRC); another builds a block's nodes, from its bytes or from
// its skeleton. A reader serves one stream on one thread; its fields are scratch space for one block
// at a time, and the SBR headers it keeps are the stream's.
internal sealed partial class BlockReader
{
    private const int MaxGroups = 8;
    private const int MaxBands = 64;

    private StreamSetup _setup;
    private CodingTally? _tally;
    private CodingRecorder? _recorder;
    private readonly Dictionary<int, SbrHeader> _sbr = [];

    // The low delay SBR headers and parametric stereo header states (packed, PackPsState) in force before the block being read: its length depends on both, so a block that breaks is
    // read again with them (UnitStore.NoteSbrState).
    private readonly List<KeyValuePair<int, SbrHeader>> _sbrBefore = [];
    private readonly List<KeyValuePair<int, int>> _psBefore = [];

    // The key of the SBR header an ELD stream's extension payload holds: above every (id << 4) | index of the low delay SBR data.
    private const int EldExtensionKey = 0xFF0;
    private readonly Dictionary<int, int> _sbrHeaderBlock = [];
    private readonly Dictionary<int, int[]> _psState = [];
    private readonly List<BlockCut> _cuts = [];
    private readonly List<ElementSpan> _elements = [];

    // The kind and instance tag (as PceChannels.Elements holds them) of the block's channel elements, in the order of _elements. Of the program config elements: the stream's first, whose
    // lists the channel names and the matching by tag follow, the one the blocks brought last and the block's own.
    private readonly List<int> _elementKeys = [];
    private PceChannels? _firstProgram;
    private PceChannels? _program;
    private PceChannels? _blockProgram;
    private readonly List<SoftFinding> _soft = [];
    private readonly Ics[] _ics = [new(), new()];
    private readonly bool[] _midSide = new bool[MaxGroups * MaxBands];

    private RecordStore? _store;

    // The channel stream of the block whose long-term prediction data is read (ER AAC LD keeps the last lag of each, ltp_lag_update).
    private int _ltpChannel;
    private bool _nodes;
    private UnitBytes _where;
    private int _anchor;
    private int _channel;

    // The window_sequence of each channel stream (by its number in its block) in the block read before, or -1; whether this block has been flagged for a transition already.
    private readonly int[] _previousSequence = Enumerable.Repeat(-1, BlockRecord.MaxSlots).ToArray();
    private bool _windowFlagged;
    private int _block;

    // Whether a payload of the block being read is one the decoder loses (SbrRecord.DecisionLost).
    private bool _blockSbrLost;
    // Whether the block has a single channel or channel pair element and no SBR payload anywhere (4.5.2.8.2.2 puts one after each); a stream decoded with SBR loses such a block.
    private bool _hasChannelElement;
    private bool _hasAnyPayload;

    // AAC Main: per channel stream (by its number in its block) the frames in which each of the 30 predictor reset groups was used since it was last reset (ISO/IEC 13818-7 13.3.3).
    private readonly int[]? _groupActivity;
    private bool _overdueFlagged;
    private int _lastChannelElement;
    private bool _isElementSilent;
    private int _lastChannelTag;
    private int _elementCount;
    private int _elementIds;
    private bool _hasSbr;
    private bool _hasSbrEvidence;
    private bool _hasSbrCrcFailure;
    private bool _lastCceIsIndependent;
    private readonly List<byte> _lastLayout = [];
    private bool _hasLayout;
    private bool _hasPs;
    private readonly PsPhaseIndices _phases = new();
    private bool _hasCoupling;

    public BlockReader(StreamSetup setup, CodingTally? tally, CodingRecorder? recorder = null)
    {
        _setup = setup;
        _tally = tally;
        _recorder = recorder;
        if (setup.ObjectType == 1 && tally is not null)
        {
            _groupActivity = new int[BlockRecord.MaxSlots * 30];
        }
    }

    // The setup the stream is read with now: the configuration's, or that of the audio pre-roll element the last block switched to.
    public StreamSetup Setup => _setup;

    // Whether the last block's audio pre-roll element rebuilt the decoder (its UsacConfig was scanned and taken).
    public bool IsRebuilt => _prerollSwitch;

    // Whether a pre-roll configuration the walk cannot read has been taken, which leaves every block after it unread.
    public bool IsUnreadable => _usacUnreadable;

    // Set where the reader reads a block again, with the setup the block was read with and whether it rebuilt the decoder: the scan for a pre-roll configuration is not run again.
    private bool _isReplay;
    private bool _replayRebuilt;
    private bool _replayUnreadable;

    // What the last block's skeleton leaves out, in order.
    public IReadOnlyList<BlockCut> Cuts => _cuts;

    // The last block's elements, in order.
    public IReadOnlyList<ElementSpan> Elements => _elements;

    // What the last block breaks that does not stop its reading.
    public IReadOnlyList<SoftFinding> SoftFindings => _soft;

    // Reads the block in data from bit start, within limit, counting its coding; blockIndex is the
    // access unit's index in the stream. where places nodes the soft findings point to.
    // With store, the block's values are stored in it as well (BlockRecord): the walk then decodes the spectral values, which it otherwise only steps over.
    public BlockResult Read(ReadOnlySpan<byte> data, int start, int limit, int blockIndex, UnitBytes where, RecordStore? store = null)
    {
        _store = store;
        store?.Reset();
        _nodes = false;
        _where = where;
        _block = blockIndex;
        _blockSbrLost = false;
        _sbrBefore.Clear();
        _psBefore.Clear();
        _authLevelsBefore = _authLevels;
        if (_setup.HasLowDelaySbr)
        {
            foreach (KeyValuePair<int, SbrHeader> header in _sbr)
            {
                _sbrBefore.Add(header);
            }

            foreach (KeyValuePair<int, int[]> state in _psState)
            {
                _psBefore.Add(new(state.Key, PackPsState(state.Value)));
            }
        }

        var bits = new AacBits(data, start, limit);
        // A block that breaks later is lost whole (DecodeFeed.Lost), not by its payload: it counts once, as lost, not again as a lost payload.
        BlockResult result = Run(ref bits, null);
        if (_blockSbrLost && result.Ok && _tally is not null)
        {
            _tally.SbrLostBlocks++;
        }

        return result;
    }

    // The low delay SBR headers in force before the block read last.
    public IReadOnlyList<KeyValuePair<int, SbrHeader>> SbrHeadersBefore => _sbrBefore;

    // The parametric stereo header states in force before the block read last.
    public IReadOnlyList<KeyValuePair<int, int>> PsStatesBefore => _psBefore;

    // Takes the headers and states in force before a block that is read again.
    public void RestoreSbrState(IReadOnlyList<KeyValuePair<int, SbrHeader>> headers, IReadOnlyList<KeyValuePair<int, int>> psStates)
    {
        foreach (KeyValuePair<int, int> state in psStates)
        {
            int[] values = new int[PsStateValues];
            for (int i = 0; i < values.Length; i++)
            {
                values[i] = (state.Value >> (3 * i)) & 7;
            }

            _psState[state.Key] = values;
        }

        foreach (KeyValuePair<int, SbrHeader> header in headers)
        {
            _sbr[header.Key] = header.Value;
        }
    }

    // The eight values of a parametric stereo header state (Sbr.ReadData), each below 8.
    private const int PsStateValues = 8;

    private static int PackPsState(ReadOnlySpan<int> values)
    {
        int packed = 0;
        for (int i = 0; i < values.Length; i++)
        {
            packed |= values[i] << (3 * i);
        }

        return packed;
    }

    // The block's nodes, read from its bytes; error is what stopped the reading, with its node.
    public List<Node> Nodes(ReadOnlySpan<byte> data, int start, int limit, UnitBytes where, out BlockError? error, bool isRebuilt = false, bool isUnreadable = false)
    {
        _isReplay = true;
        _replayRebuilt = isRebuilt;
        _replayUnreadable = isUnreadable;
        _store = null;
        _nodes = true;
        _where = where;
        var bits = new AacBits(data, start, limit);
        var root = new Node("Scratch", 0, 0);
        BlockResult result = Run(ref bits, root);
        error = result.Error;
        return [.. root.Children];
    }

    // The block's nodes, read again from what the store kept of it; where is the block's bytes.
    public List<Node> Nodes(UnitStore.Entry entry, UnitBytes where, MpegDrcConfig? uniDrcConfig = null)
    {
        _uniDrcConfig = uniDrcConfig;
        _isReplay = true;
        _replayRebuilt = entry.IsRebuilt;
        _replayUnreadable = entry.IsUnreadable;
        _store = null;
        _nodes = true;
        _where = where;
        var root = new Node("Scratch", 0, 0);
        var bits = entry.IsWhole ? new AacBits(entry.Data.Span, 0, entry.Bits) : new AacBits(entry.Data.Span, entry.Bits, entry.Cuts.Span, 0);
        Run(ref bits, root);
        return [.. root.Children];
    }

    private BlockResult Run(ref AacBits bits, Node? root)
    {
        _cuts.Clear();
        _elements.Clear();
        _elementKeys.Clear();
        _blockProgram = null;
        _soft.Clear();
        _anchor = bits.Original;
        _channel = 0;
        _windowFlagged = false;
        _overdueFlagged = false;
        _lastChannelElement = -1;
        _lastChannelTag = 0;
        _elementCount = 0;
        _eldElements = 0;
        _elementIds = 0;
        _blockHasLdMpsPayload = false;
        _blockLdMpsFrames = 0;
        _hasSbr = false;
        _hasChannelElement = false;
        _hasAnyPayload = false;
        _hasSbrEvidence = false;
        _hasSbrCrcFailure = false;
        _hasPs = false;
        _hasCoupling = false;
        ResetDrcBlock();
        if (_setup.IsUsac)
        {
            return RunUsac(ref bits, root);
        }

        int sce = 0;
        int cpe = 0;
        int lfe = 0;
        try
        {
            if (_setup.IsEr)
            {
                ErElements(ref bits, root, ref sce, ref cpe, ref lfe);
            }
            else
                while (true)
                {
                    int start = bits.Original;
                    int id = (int)bits.Read(3);
                    if (id == 7)
                    {
                        int alignStart = bits.Original;
                        bits.Align(_anchor);
                        if (root is not null)
                        {
                            Node end = Close(root, Scratch()!, "END", start, alignStart, "end of the raw data block", Explain.EndElement, Topics.RawDataBlocks);
                            end.Add(_where.Bits("Element ID", start, start + 3, "7 (END)", Explain.ElementId));
                            if (bits.Original > alignStart)
                            {
                                root.Add(_where.Bits("Byte Alignment", alignStart, bits.Original, NodeValue.Integer(bits.Original - alignStart, "bits"), Explain.ByteAlignment));
                            }
                        }

                        _elements.Add(new ElementSpan(7, start, bits.Original, -1));
                        break;
                    }

                    _elementCount++;
                    if (_elementCount <= 8)
                    {
                        _elementIds |= id << (3 * (_elementCount - 1));
                    }

                    switch (id)
                    {
                        case 0 or 3:
                            SingleChannel(ref bits, root, id, start);
                            if (id == 0)
                            {
                                sce++;
                            }
                            else
                            {
                                lfe++;
                            }

                            break;
                        case 1:
                            ChannelPair(ref bits, root, start);
                            cpe++;
                            break;
                        case 2:
                            Coupling(ref bits, root, start);
                            break;
                        case 4:
                            DataStream(ref bits, root, start);
                            break;
                        case 5:
                            ProgramConfig(ref bits, root, start);
                            break;
                        default:
                            Fill(ref bits, root, start);
                            break;
                    }

                    if (_tally is not null)
                    {
                        _tally.Elements[id]++;
                    }
                }
        }
        catch (BlockError error)
        {
            error.Node ??= root?.Children.Count > 0 ? root.Children[^1] : null;
            CountDamaged();
            return new BlockResult(false, bits.Original, Packed(), _hasSbr, _hasPs, error);
        }
        catch (BlockOverrun)
        {
            // Every element catches its own overrun, so this one is the next element ID's: the block holds no END element. The error resilient syntaxes have none.
            var error = new BlockError("aac.element-past-end", _setup.IsEr ? "ends before its last element" : "ends before its END element", null, toEnd: true) { Element = "raw data block" };
            CountDamaged();
            return new BlockResult(false, bits.Original, Packed(), _hasSbr, _hasPs, error);
        }

        if (_tally is not null)
        {
            _tally.Blocks++;
            EndDrcBlock();
            _tally.CouplingBlocks += _hasCoupling ? 1 : 0;
            _recorder?.Block(_hasSbr, _hasPs);
            EndLdMpsBlock();
            _phases.EndBlock();

            if (_setup.ExpectedSce >= 0 && (sce != _setup.ExpectedSce || cpe != _setup.ExpectedCpe || lfe != _setup.ExpectedLfe))
            {
                _tally.Mismatched++;
                Soft("aac.elements-mismatch", $"{Count(sce, "single channel element")}, {Count(cpe, "channel pair element")} and {Count(lfe, "LFE element")}, other than channel configuration {_setup.ChannelConfiguration} defines",
                    0, 0, null);
            }

            if (_setup.ChannelConfiguration == 0)
            {
                CheckProgram();
            }

            // The order of the channel elements (single channel, channel pair, LFE) against the block before's: the decoder keeps per-slot state (the core's overlap and window shape, SBR), which
            // no longer fits a block that changes it, so it starts that state again and withholds the block.
            bool differs = false;
            int at = 0;
            foreach (ElementSpan element in _elements)
            {
                if (element.Id is 0 or 1 or 3)
                {
                    differs |= at >= _lastLayout.Count || _lastLayout[at] != element.Id;
                    at++;
                }
            }

            differs |= at != _lastLayout.Count;
            if (differs)
            {
                bool isFirst = _lastLayout.Count == 0 && !_hasLayout;
                _lastLayout.Clear();
                foreach (ElementSpan element in _elements)
                {
                    if (element.Id is 0 or 1 or 3)
                    {
                        _lastLayout.Add((byte)element.Id);
                    }
                }

                _hasLayout = true;
                if (!isFirst && (_setup.ExpectedSce < 0 || (sce == _setup.ExpectedSce && cpe == _setup.ExpectedCpe && lfe == _setup.ExpectedLfe)))
                {
                    // The block's first channel element (a block with none: its first element) is a node of the tree in every layout (ADTS, ADIF, MP4), as the other block-level findings of an
                    // element point to.
                    ElementSpan? first = _elements.Where(e => e.Id is 0 or 1 or 3).Cast<ElementSpan?>().FirstOrDefault() ?? _elements.Cast<ElementSpan?>().FirstOrDefault();
                    if (first is { } at0)
                    {
                        Soft("aac.layout-changed", "channel elements in another order than the block before it, so the decoder starts the state of its channel slots again", at0.Start, at0.End, AacTables.ElementName(at0.Id));
                    }
                }
            }

            if (_hasSbr)
            {
                _tally.SbrBlocks++;
                if (_tally.FirstSbrBlock < 0)
                {
                    _tally.FirstSbrBlock = _block;
                }
            }

            if (_hasPs)
            {
                _tally.PsBlocks++;
                if (_tally.FirstPsBlock < 0)
                {
                    _tally.FirstPsBlock = _block;
                }
            }
        }

        // A block with an element and no SBR payload anywhere is one a stream decoded with SBR loses once a header has been accepted (docs/design/mp3pro.md, "Sharing with AAC's SBR"), and
        // withholds before that, as it does a payload that comes before the first header; the ER syntaxes put their payloads elsewhere and are left out.
        bool noSbr = _tally is not null && !_setup.IsEr && _hasChannelElement && !_hasAnyPayload;
        bool missingSbr = noSbr && _sbr.Values.Any(h => h.Bands is not null);
        if (missingSbr)
        {
            _blockSbrLost = true;
        }

        // Only a stream decoded with SBR needs the payload: the configuration signals SBR, or the first block read to its end decides it (BlockLog.AddEvidence); a stream with no payload at all has the finding of its own (BlockLog.ReportSignaling).
        if (noSbr && _tally!.SbrBlocks > 0 && (_setup.IsSbrSignaled || (_tally.EvidenceBlocks > 0 && _tally.FirstBlockHasSbr)))
        {
            Soft("aac.sbr-payload-missing", "a single channel or channel pair element and no SBR payload in a stream decoded with SBR, which 4.5.2.8.2.2 puts after each such element; the decoder loses the block or, before the first accepted SBR header, writes the core upsampled", 0, 0, null);
        }

        if (_store is not null)
        {
            _store.Flags = (missingSbr ? BlockRecord.BlockMissingSbr : noSbr ? BlockRecord.BlockNoSbrBeforeHeader : 0) | (_hasSbr ? BlockRecord.BlockHasSbr : 0) | (_hasPs ? BlockRecord.BlockHasPs : 0) | (_hasCoupling ? BlockRecord.BlockHasCoupling : 0) | (_hasSbrEvidence ? BlockRecord.BlockHasSbrEvidence : 0);
        }

        return new BlockResult(true, bits.Original, Packed(), _hasSbr, _hasPs, null, _hasSbrEvidence, _hasSbrCrcFailure);
    }

    private void NoteSbrElement()
    {
        _hasChannelElement |= _lastChannelElement is 0 or 1;
    }

    private void CountDamaged()
    {
        if (_tally is not null)
        {
            _tally.Blocks++;
            _tally.DamagedBlocks++;
            _tally.CouplingBlocks += _hasCoupling ? 1 : 0;
            _recorder?.Block(false, false);
            _phases.Restart();
        }
    }

    private int Packed() => Math.Min(_elementCount, 15) << 24 | (_elementIds & 0xFFFFFF);

    // A program config element names every channel element of the blocks it governs by kind and instance tag, and may be replaced by a later one (ISO/IEC 13818-7:2006 8.5.3.2).
    private void CheckProgram()
    {
        _firstProgram ??= _setup.Program ?? _blockProgram;
        _program = _blockProgram ?? _program ?? _setup.Program;
        if (_blockProgram is { } brought && !(brought.Elements.SequenceEqual(_firstProgram!.Elements) && brought.Speakers.SequenceEqual(_firstProgram.Speakers))
            && _elements.Where(e => e.Id == 5).Cast<ElementSpan?>().LastOrDefault() is { } pce)
        {
            Soft("aac.layout-changed", "a program config element whose element lists differ from the first one's, which the channel names and the matching of elements by tag still follow (ISO/IEC 13818-7:2006 8.5.3.2)",
                pce.Start, pce.End, AacTables.ElementName(5));
        }

        if (_program is not { Elements: var listed })
        {
            return;
        }

        int at = 0;
        foreach (ElementSpan element in _elements)
        {
            if (element.Id is not (0 or 1 or 3) || at >= _elementKeys.Count)
            {
                continue;
            }

            int key = _elementKeys[at];
            if (Array.IndexOf(listed, key) < 0 || _elementKeys.IndexOf(key) < at)
            {
                Soft("aac.element-not-listed", "a channel element that the program config element in force does not list by its kind and instance tag, or that stands in the block twice (ISO/IEC 13818-7:2006 8.5.3.2)",
                    element.Start, element.End, AacTables.ElementName(element.Id));
                return;
            }

            at++;
        }
    }

    private static string Count(int count, string what) => Counts.Of(count, what, what + "s");

    // single_channel_element and lfe_channel_element (ISO/IEC 14496-3 4.4.2): an instance tag
    // and an individual_channel_stream.
    private void SingleChannel(ref AacBits bits, Node? parent, int id, int start)
    {
        Node? n = Scratch();
        try
        {
            int idBits = _setup.IsEr ? 0 : 3;
            if (!_setup.IsEr)
            {
                Head(n, id, start);
            }

            int tag = 0;
            int tagBits = _setup.IsEld ? 0 : 4;
            if (!_setup.IsEld)
            {
                tag = (int)bits.Read(4);
                Int(n, "Element Instance Tag", start + idBits, start + idBits + 4, tag, Explain.ElementInstanceTag);
            }

            _lastChannelElement = id;
            _lastChannelTag = tag;
            _elementKeys.Add(((id == 0 ? BlockRecord.KindSingle : BlockRecord.KindLfe) << 8) | tag);
            NoteSbrElement();
            NoteAudioElement(tag);
            _ics[0].Slot = _store?.Begin(id == 0 ? BlockRecord.KindSingle : BlockRecord.KindLfe, tag) ?? -1;
            ChannelStream(ref bits, n, _ics[0], false, 0, "Channel", start + idBits + tagBits);
            _elements.Add(new ElementSpan(id, start, bits.Original, -1));
            if (parent is not null)
            {
                Close(parent, n!, AacTables.ElementName(id), start, bits.Original, $"{AacTables.ElementDescription(id)}, tag {tag}", Explain.ChannelElement, Topics.RawDataBlocks);
            }
        }
        catch (Exception e) when (n is not null && e is BlockError or BlockOverrun)
        {
            throw Fail(e, parent, n, AacTables.ElementName(id), start, bits, AacTables.ElementDescription(id), Explain.ChannelElement);
        }

        if (_tally is not null)
        {
            _channel++;
        }
    }

    // channel_pair_element (ISO/IEC 14496-3 4.4.2): an instance tag, common_window, a shared ics_info
    // and the mid/side mask where the window is common, then both individual_channel_streams.
    private void ChannelPair(ref AacBits bits, Node? parent, int start)
    {
        Node? n = Scratch();
        try
        {
            int idBits = _setup.IsEr ? 0 : 3;
            if (!_setup.IsEr)
            {
                Head(n, 1, start);
            }

            int tag = 0;
            bool common = true;
            if (!_setup.IsEld)
            {
                tag = (int)bits.Read(4);
                Int(n, "Element Instance Tag", start + idBits, start + idBits + 4, tag, Explain.ElementInstanceTag);
                common = bits.ReadBit();
                Field(n, "HasCommonWindow", start + idBits + 4, start + idBits + 5, NodeValue.Boolean(common), Explain.HasCommonWindow, Topics.Windows);
            }

            _lastChannelElement = 1;
            _lastChannelTag = tag;
            _elementKeys.Add((BlockRecord.KindPairFirst << 8) | tag);
            NoteSbrElement();
            NoteAudioElement(tag);
            int mask = 0;
            int msStart = -1;
            int maskBits = -1;
            int msEnd = -1;
            Ics first = _ics[0];
            Ics second = _ics[1];
            second.Ltp = false;
            first.Slot = _store?.Begin(BlockRecord.KindPairFirst, tag) ?? -1;
            second.Slot = _store?.Begin(BlockRecord.KindPairSecond, tag) ?? -1;
            if (common)
            {
                IcsInfo(ref bits, n, first, true);
                second.CopyWindow(first);
                StoreWindow(second);
                int maskStart = bits.Original;
                maskBits = maskStart;
                mask = (int)bits.Read(2);
                Field(n, "Mid/Side Mask Present", maskStart, maskStart + 2, MaskText(mask), Explain.MsMaskPresent, Topics.MidSide);
                msStart = bits.Original;
                Array.Clear(_midSide, 0, first.Groups * MaxBands);
                if (mask == 1)
                {
                    for (int g = 0; g < first.Groups; g++)
                    {
                        for (int sfb = 0; sfb < first.MaxSfb; sfb++)
                        {
                            _midSide[(g * MaxBands) + sfb] = bits.ReadBit();
                        }
                    }
                }
                else if (mask == 2)
                {
                    for (int g = 0; g < first.Groups; g++)
                    {
                        Array.Fill(_midSide, true, g * MaxBands, first.MaxSfb);
                    }
                }
                else if (mask == 3)
                {
                    Soft("aac.ms-mask-reserved", "ms_mask_present 3, which the specification reserves", maskStart, maskStart + 2, "Mid/Side Mask Present");
                }

                msEnd = bits.Original;
                StoreMidSide(first, second, mask);
                if (n is not null && mask == 1)
                {
                    n.Add(_where.Bits("Mid/Side Bands", msStart, msEnd, BandList(first, (g, sfb) => _midSide[(g * MaxBands) + sfb]), Explain.MidSideBands, Topics.MidSide));
                }
            }

            if (_setup.IsEr && common && first.Predictor && _setup.ObjectType is 19 or 23)
            {
                _ltpChannel = Math.Min(_channel, BlockRecord.MaxSlots - 1);
                LtpData(ref bits, n, first, first.MaxSfb, "HasLtpData", "LTP Data");
                StoreWindow(first);
            }

            ChannelStream(ref bits, n, first, common, 0, "Channel 0", bits.Original);
            if (_setup.IsEr && common && first.Predictor && _setup.ObjectType is 19 or 23)
            {
                second.Ltp = false;
                _ltpChannel = Math.Min(_channel + 1, BlockRecord.MaxSlots - 1);
                LtpData(ref bits, n, second, first.MaxSfb, "HasSecondLtpData", "Second LTP Data");
                StoreWindow(second);
            }

            int secondStart = bits.Original;
            ChannelStream(ref bits, n, second, common, 1, "Channel 1", secondStart);
            if (!common && HasBand(second, b => b is 14 or 15))
            {
                // 4.6.8.2.3 allows the codebooks only with a common window, as fdk-aac applies them (channel.cpp); FFmpeg and faad2 apply it anyway, and so is it counted.
                Soft("aac.intensity-without-common-window", "intensity stereo bands in a channel pair without a common window, outside what ISO/IEC 14496-3 4.6.8.2.3 allows (codebooks 14 and 15 only in the second channel of a pair with a common window), though FFmpeg and faad2 decode them",
                    second.SectionStart, second.SectionEnd, "Intensity Stereo Bands");
            }

            if (common && !_setup.IsEld && mask == 2 && (HasBand(first, b => b is 14 or 15) || HasBand(second, b => b is 14 or 15)))
            {
                // ISO/IEC 14496-26 7.4.1.2.2.3 and ISO/IEC 13818-4:2004/Cor 2:2011 (8.5.3.3): mask 2 is not for a pair that codes intensity stereo. channel_pair_element_eld (7.4.1.2.2.25) only forbids 11, so ELD is left out.
                Soft("aac.ms-mask-all-with-intensity", "ms_mask_present 2 (all bands) in a channel pair that also has intensity stereo bands, which ISO/IEC 14496-26 7.4.1.2.2.3 (and ISO/IEC 13818-4:2004/Cor 2:2011 8.5.3.3 for MPEG-2 streams) does not allow in a conforming stream",
                    maskBits, maskBits + 2, "Mid/Side Mask Present");
            }

            if (common && mask is 1 or 2 && HasNoiseInOneChannel(first, second))
            {
                // ISO/IEC 14496-26 7.4.1.2.2.16.
                Soft("aac.noise-substitution-in-one-channel", "noise substitution (codebook 13) in only one channel of a band that ms_used flags, or that ms_mask_present 2 covers, which ISO/IEC 14496-26 7.4.1.2.2.16 does not allow in a conforming stream",
                    maskBits, maskBits + 2, "Mid/Side Mask Present");
            }

            if (n is not null)
            {
                IntensityNode(n, second, common && mask == 1);
            }

            _elements.Add(new ElementSpan(1, start, bits.Original, secondStart));
            if (_tally is not null)
            {
                TallyPair(first, second, common, mask);
                _channel += 2;
            }

            if (parent is not null)
            {
                Close(parent, n!, "CPE", start, bits.Original, $"channel pair element, tag {tag}", Explain.ChannelElement, Topics.RawDataBlocks);
            }
        }
        catch (Exception e) when (n is not null && e is BlockError or BlockOverrun)
        {
            throw Fail(e, parent, n, "CPE", start, bits, "channel pair element", Explain.ChannelElement);
        }
    }

    // Over the bands of the common window; _midSide holds the pair's ms_used flags, all set for ms_mask_present 2.
    private bool HasNoiseInOneChannel(Ics first, Ics second)
    {
        for (int g = 0; g < first.Groups; g++)
        {
            for (int sfb = 0; sfb < first.MaxSfb; sfb++)
            {
                int band = (g * MaxBands) + sfb;
                if (_midSide[band] && (first.Codebooks[band] == 13) != (second.Codebooks[band] == 13))
                {
                    return true;
                }
            }
        }

        return false;
    }

    // The pair's stereo coding (ISO/IEC 14496-3 4.6.8), whether or not it has a common window: intensity stereo is in any band of the
    // second channel with codebook 14 or 15, and mid/side stereo in any band whose ms_used flag is set (ms_mask_present 2 sets every
    // band, and the flags need a common window) where neither channel codes noise substitution (codebook 13) or intensity stereo:
    // on such a band ms_used says something else, and 4.6.8.1.3 applies no mid/side there (its is_noise takes no channel, and a band
    // where either channel codes noise counts here). ms_mask_present 3 is reserved
    // and takes precedence.
    private void TallyPair(Ics first, Ics second, bool common, int mask)
    {
        CodingTally tally = _tally!;
        tally.Pairs++;
        if (common)
        {
            tally.CommonWindow++;
            tally.MidSideMasks[mask]++;
        }

        bool intensity = false;
        bool midSide = false;
        int midSideBands = 0;
        int pairBands = 0;
        for (int g = 0; g < second.Groups; g++)
        {
            for (int sfb = 0; sfb < second.MaxSfb; sfb++)
            {
                int band = (g * MaxBands) + sfb;
                int book = second.Codebooks[band];
                bool flagged = common && mask != 0 && mask != 3 && _midSide[band];
                tally.ChannelBands++;
                tally.PairBands += common ? 1 : 0;
                pairBands += common ? 1 : 0;
                if (book is 14 or 15)
                {
                    intensity = true;
                    tally.IntensityBands++;
                    _recorder?.Intensity(second.WindowSequence == 2, second.Offsets[sfb]);
                    // 4.6.8.2.3: INTENSITY_HCB2 (14) codes out of phase; ms_used inverts the sign, with ms_mask_present 1 only (mask 2
                    // transmits no ms_used bits); FFmpeg inverts for mask 2 too.
                    if ((book == 14) != (flagged && mask == 1))
                    {
                        tally.IntensityOutOfPhase++;
                    }
                }
                else if (flagged && book != 13 && first.Codebooks[band] is < 13 or >= 16)
                {
                    midSide = true;
                    tally.MidSideBands++;
                    midSideBands++;
                }
            }
        }

        _recorder?.PairBands(midSideBands, pairBands);
        tally.IntensityPairs += intensity ? 1 : 0;
        byte code = mask == 3 && common ? CodingCategories.CodeReserved
            : intensity ? (midSide ? CodingCategories.CodeMidSideAndIntensity : CodingCategories.CodeIntensity)
            : midSide ? CodingCategories.CodeMidSide : CodingCategories.CodeLeftRight;
        tally.StereoCodings[code]++;
        _recorder?.Pair(code);
    }

    // individual_channel_stream (ISO/IEC 14496-3 4.4.2): global_gain, ics_info unless the pair shares
    // one, section_data, scale_factor_data, pulse, TNS and gain control data, spectral_data.
    private void ChannelStream(ref AacBits bits, Node? parent, Ics ics, bool common, int channel, string name, int start)
    {
        if (_setup.IsEr)
        {
            ErChannelStream(ref bits, parent, ics, common, channel, name, start);
            return;
        }

        Node? n = Scratch();
        int gain = 0;
        try
        {
            gain = (int)bits.Read(8);
            Int(n, "Global Gain", start, start + 8, gain, Explain.GlobalGain);
            Put(ics, BlockRecord.GlobalGain, gain);
            Put(ics, BlockRecord.Flags, common ? BlockRecord.FlagCommonWindow : 0);
            if (!common)
            {
                IcsInfo(ref bits, n, ics, false);
            }

            SectionData(ref bits, n, ics);
            ScaleFactors(ref bits, n, ics, gain);
            if (n is not null)
            {
                BandsNode(n, ics, 13, "Noise Substitution Bands", Explain.NoiseBands, Topics.Pns);
            }

            int flagStart = bits.Original;
            bool pulse = bits.ReadBit();
            Field(n, "HasPulseData", flagStart, flagStart + 1, NodeValue.Boolean(pulse), Explain.HasPulseData, Topics.PulseData);
            Or(ics, BlockRecord.Flags, pulse ? BlockRecord.FlagPulse : 0);
            if (pulse)
            {
                PulseData(ref bits, n, ics, flagStart);
            }

            flagStart = bits.Original;
            bool tns = bits.ReadBit();
            Field(n, "HasTnsData", flagStart, flagStart + 1, NodeValue.Boolean(tns), Explain.HasTnsData, Topics.Tns);
            Or(ics, BlockRecord.Flags, tns ? BlockRecord.FlagTns : 0);
            int filters = 0;
            if (tns)
            {
                filters = TnsData(ref bits, n, ics);
            }

            flagStart = bits.Original;
            bool gainControl = bits.ReadBit();
            Field(n, "HasGainControlData", flagStart, flagStart + 1, NodeValue.Boolean(gainControl), Explain.HasGainControlData);
            if (gainControl)
            {
                if (_setup.ObjectType != 3)
                {
                    Soft("aac.gain-control-not-allowed", $"gain control data, which only AAC SSR defines and which decoders reject in {AacTables.ObjectTypeName(_setup.ObjectType)}",
                        flagStart, flagStart + 1, "HasGainControlData");
                }

                GainControl(ref bits, n, ics);
            }

            Spectral(ref bits, n, ics);
            if (_tally is not null && _lastChannelElement != 2)
            {
                TallyStream(ics, gain, pulse, tns, filters, gainControl, channel);
            }

            if (parent is not null)
            {
                Close(parent, n!, name, start, bits.Original, $"global gain {gain}", Explain.ChannelStream, Topics.Windows, NodeKind.SideInfo);
            }
        }
        catch (Exception e) when (n is not null && e is BlockError or BlockOverrun)
        {
            throw Fail(e, parent, n, name, start, bits, $"global gain {gain}", Explain.ChannelStream, NodeKind.SideInfo);
        }
    }

    // ER AAC LD predicts from a half window further back than the coded lag (ISO/IEC 14496-3 4.6.7.3: x_rec(i - M - ltp_lag), M = N/2 for ER AAC LD, else 0).
    private int AppliedLag(Ics ics) => ics.LtpLag + (_setup.ObjectType == 23 ? _setup.LongLines : 0);

    // A predictor reset group is used in a frame when a band that uses prediction holds one of its lines (Table 63: line k is in group k mod 30 + 1); it must be reset within 240 frames in
    // which it is used (13818-7 13.3.3), and an eight-short block resets every group. The reset follows the frame's processing.
    private void TrackPredictorGroups(Ics ics, int stream)
    {
        Span<int> activity = _groupActivity!.AsSpan(stream * 30, 30);
        if (ics.WindowSequence == 2)
        {
            activity.Clear();
            return;
        }

        if (ics.Predictor)
        {
            uint groups = 0;
            for (int sfb = 0; sfb < Math.Min(ics.MaxSfb, _setup.PredictionBands); sfb++)
            {
                if (((ics.PredictionUsed >> sfb) & 1) != 0 && ics.Codebooks[sfb] < 13)
                {
                    for (int k = ics.Offsets[sfb]; k < ics.Offsets[sfb + 1]; k++)
                    {
                        groups |= 1u << (k % 30);
                    }
                }
            }

            for (int g = 0; g < 30; g++)
            {
                if (((groups >> g) & 1) != 0 && ++activity[g] == 241 && !_overdueFlagged)
                {
                    _overdueFlagged = true;
                    Soft("aac.predictor-reset-overdue", $"predictor reset group {g + 1} used in more than 240 frames without a reset (ISO/IEC 13818-7 13.3.3 asks for one within 240 frames in which a group is used), so the encoder's predictors and the decoder's can drift apart",
                        ics.PredictionAt, ics.PredictionEnd, "Prediction Used");
                }
            }

            if (ics.PredictorReset && ics.PredictorGroup is >= 1 and <= 30)
            {
                activity[ics.PredictorGroup - 1] = 0;
            }
        }
    }

    // The window sequences of the blocks read after this call follow no block read before it.
    internal void ForgetWindows()
    {
        Array.Fill(_previousSequence, -1);
        Array.Fill(_ltpPreviousLag, -1);
        _usacFirstUnit = true;
        _usacState = null;
    }

    // Whether a window of sequence next follows one of sequence previous as 4.6.11.3.1 lists the meaningful transitions: the right slope of the one (long for only long and long stop,
    // short for long start and eight short) is the left slope of the other (long for only long and long start, short for eight short and long stop). The other pairs are possible there too.
    internal static bool SlopesMatch(int previous, int next) => (previous is 0 or 3) == (next is 0 or 1);

    private void TallyStream(Ics ics, int gain, bool pulse, bool tns, int filters, bool gainControl, int channel)
    {
        CodingTally tally = _tally!;
        int stream = _channel + channel;
        if (stream < _previousSequence.Length)
        {
            int previous = _previousSequence[stream];
            _previousSequence[stream] = ics.WindowSequence;
            if (previous >= 0 && !SlopesMatch(previous, ics.WindowSequence) && !_windowFlagged)
            {
                _windowFlagged = true;
                Soft("aac.window-slopes-differ", "a window sequence whose left slope differs from the right slope of the window before it in the same channel stream, as a long window followed by eight short ones does: ISO/IEC 14496-3 4.6.11.3.1 lists such transitions as possible and not as meaningful",
                    ics.SequenceAt, ics.SequenceAt + 2, "Window Sequence");
            }
        }

        if (_lastChannelElement == 3)
        {
            // The LFE element's restrictions (4.5.2.1.3.1): sine window, only long windows, the lowest 12 lines, no TNS and no prediction.
            var broken = new List<string>(5);
            if (ics.WindowShape != 0)
            {
                broken.Add("a Kaiser-Bessel derived window");
            }

            if (ics.WindowSequence != 0)
            {
                broken.Add("a window sequence but only long");
            }

            if (ics.LastLine > 12)
            {
                broken.Add($"coefficients above the lowest 12 (to line {ics.LastLine - 1})");
            }

            if (tns)
            {
                broken.Add("TNS data");
            }

            if (ics.Predictor || ics.Ltp)
            {
                broken.Add("prediction");
            }

            if (broken.Count > 0)
            {
                Soft("aac.lfe-restrictions", $"an LFE channel stream with {string.Join(", ", broken)}, which 4.5.2.1.3.1 does not allow in an LFE element", ics.SequenceAt, ics.SequenceAt + 2, "Window Sequence");
            }
        }

        tally.ChannelStreams++;
        tally.WindowSequences[ics.WindowSequence]++;
        // The low delay codec's window_shape 1 is its low-overlap window, a category of its own.
        int shapeCode = ics.WindowShape == 1 && _setup.ObjectType == 23 ? 2 : ics.WindowShape;
        tally.WindowShapes[shapeCode]++;
        if (_lastChannelElement != 3)
        {
            bool fits = _setup.ObjectType == 2 && FdkEncoder.IsShape(ics.WindowSequence, ics.WindowShape);
            tally.FdkShapedStreams += fits ? 1 : 0;
            tally.OtherShapedStreams += fits ? 0 : 1;
        }

        bool silent = gain == FdkEncoder.SilentGain && ics.MaxSfb == FdkEncoder.SilentBands && ics.Groups == 1
            && !ics.Codebooks.AsSpan(0, FdkEncoder.SilentBands).ContainsAnyExcept((byte)0);
        _isElementSilent = silent && (channel == 0 || _isElementSilent);
        if (_isElementSilent && channel == (_lastChannelElement == 1 ? 1 : 0))
        {
            tally.FdkSilentStreams += channel + 1;
        }

        if (tns)
        {
            tally.Tns[ics.WindowSequence]++;
            tally.TnsFilters += filters;
        }

        tally.Pulses += pulse ? 1 : 0;
        tally.GainControl += gainControl ? 1 : 0;
        int predictionUsed = 0;
        int predictionAvailable = 0;
        if (ics.Predictor && _setup.ObjectType is 1 or 2 or 3)
        {
            tally.Prediction++;
            tally.PredictorResets += ics.PredictorReset ? 1 : 0;
            if (_setup.ObjectType == 1)
            {
                // The bands prediction_used flags are AAC Main's; in AAC LTP the flag announces ltp_data.
                predictionUsed = System.Numerics.BitOperations.PopCount(ics.PredictionUsed);
                predictionAvailable = Math.Min(ics.MaxSfb, _setup.PredictionBands);
                tally.PredictionBands += predictionUsed;
                tally.PredictionBandsAvailable += predictionAvailable;
            }
        }

        if (ics.Ltp)
        {
            tally.LongTermPrediction++;
            tally.LongTermPredictionBands += System.Numerics.BitOperations.PopCount(ics.LtpUsed);
            tally.LongTermPredictionBandsAvailable += Math.Min(ics.MaxSfb, 40);
            if (!ics.LagLost)
            {
                tally.LtpLagMin = Math.Min(tally.LtpLagMin, AppliedLag(ics));
                tally.LtpLagMax = Math.Max(tally.LtpLagMax, AppliedLag(ics));
            }
        }

        if (_groupActivity is not null && stream < BlockRecord.MaxSlots)
        {
            TrackPredictorGroups(ics, stream);
        }

        _recorder?.Prediction(ics.Predictor, ics.Ltp, predictionUsed, predictionAvailable,
            ics.Ltp ? System.Numerics.BitOperations.PopCount(ics.LtpUsed) : 0, ics.Ltp ? Math.Min(ics.MaxSfb, 40) : 0,
            ics.Ltp && !ics.LagLost ? AppliedLag(ics) : -1);
        if (ics.WindowSequence == 2)
        {
            tally.MaxSfbShort[ics.MaxSfb]++;
        }
        else
        {
            tally.MaxSfbLong[ics.MaxSfb]++;
        }

        bool noise = false;
        int noiseBands = 0;
        for (int g = 0; g < ics.Groups; g++)
        {
            for (int sfb = 0; sfb < ics.MaxSfb; sfb++)
            {
                int book = ics.Codebooks[(g * MaxBands) + sfb];
                tally.Codebooks[book]++;
                tally.Bands++;
                if (book == 13)
                {
                    noise = true;
                    noiseBands++;
                    tally.NoiseBands++;
                }
            }
        }

        tally.NoiseStreams += noise ? 1 : 0;
        if (noise)
        {
            _recorder?.NoiseEnergies(ics.NoiseEnergySum, noiseBands, ics.WindowSequence == 2);
        }

        tally.NonZero += ics.NonZero;
        tally.Escapes += ics.Escapes;
        _recorder?.Stream(ics.WindowSequence, ics.Offsets[ics.MaxSfb], ics.LastLine, ics.NonZero, ics.Escapes);
        _recorder?.Tools(shapeCode, tns, pulse, noise);
        tally.Gain(_channel + channel, gain);
    }

    // ics_info (ISO/IEC 14496-3 4.4.2): the window sequence and shape, max_sfb, the grouping of eight
    // short windows, and for long windows the predictor data of AAC Main or LTP.
    private void IcsInfo(ref AacBits bits, Node? parent, Ics ics, bool common)
    {
        if (_setup.IsEld)
        {
            EldIcsInfo(ref bits, parent, ics);
            return;
        }

        Node? n = Scratch();
        int start = bits.Original;
        try
        {
            int reserved = (int)bits.Read(1);
            Int(n, "ICS Reserved Bit", start, start + 1, reserved, Explain.IcsReservedBit);
            if (reserved != 0)
            {
                Soft("aac.ics-reserved-bit", "an ics_reserved_bit of 1, where the specification requires 0", start, start + 1, "ICS Reserved Bit");
            }

            ics.WindowSequence = (int)bits.Read(2);
            ics.SequenceAt = start + 1;
            Field(n, "Window Sequence", start + 1, start + 3, n is null ? null : WindowSequenceText(ics.WindowSequence), Explain.WindowSequence, Topics.Windows);
            ics.WindowShape = (int)bits.Read(1);
            Field(n, "Window Shape", start + 3, start + 4, ics.WindowShape == 0 ? "0 (sine)" : _setup.ObjectType == 23 ? "1 (low overlap)" : "1 (KBD)", _setup.ObjectType == 23 ? Explain.WindowShapeLowDelay : Explain.WindowShape, Topics.Windows);
            if (_setup.ObjectType == 23 && ics.WindowSequence != 0)
            {
                throw new BlockError("aac.window-sequence-not-allowed", $"has window sequence {ics.WindowSequence}, but ER AAC LD codes no block switching (ISO/IEC 14496-3 4.6.17.2.2)",
                    n is null ? null : _where.Bits("Window Sequence", start + 1, start + 3, WindowSequenceText(ics.WindowSequence), Explain.WindowSequence));
            }
            ics.Predictor = false;
            ics.PredictorReset = false;
            ics.PredictorGroup = 0;
            ics.PredictionUsed = 0;
            ics.Ltp = false;
            ics.LtpUsed = 0;
            bool eight = ics.WindowSequence == 2;
            int sfbStart = bits.Original;
            ics.MaxSfb = (int)bits.Read(eight ? 4 : 6);
            ics.Bands = eight ? _setup.ShortBands : _setup.LongBands;
            ics.Offsets = eight ? _setup.ShortOffsets : _setup.LongOffsets;
            Node? maxSfbNode = n is null ? null : _where.Bits("Max SFB", sfbStart, bits.Original, NodeValue.Integer(ics.MaxSfb), Explain.MaxSfb, Topics.Windows);
            n?.Add(maxSfbNode!);
            if (ics.MaxSfb > ics.Bands)
            {
                throw new BlockError("aac.max-sfb-too-large", $"gives max_sfb {ics.MaxSfb}, more than the {ics.Bands} scalefactor bands of its window at {Counts.Number(_setup.SampleRate)} Hz", maxSfbNode);
            }

            ics.Groups = 1;
            ics.GroupLengths[0] = 1;
            if (eight)
            {
                int groupingStart = bits.Original;
                int grouping = (int)bits.Read(7);
                for (int i = 6; i >= 0; i--)
                {
                    if (((grouping >> i) & 1) != 0)
                    {
                        ics.GroupLengths[ics.Groups - 1]++;
                    }
                    else
                    {
                        ics.GroupLengths[ics.Groups++] = 1;
                    }
                }

                if (n is not null)
                {
                    n.Add(_where.Bits("Scale Factor Grouping", groupingStart, groupingStart + 7, $"0x{grouping:X2} ({GroupText(ics)})", Explain.ScaleFactorGrouping, Topics.Windows));
                }
            }
            else
            {
                int flag = bits.Original;
                ics.Predictor = bits.ReadBit();
                Field(n, "HasPredictorData", flag, flag + 1, NodeValue.Boolean(ics.Predictor), Explain.HasPredictorData);
                if (ics.Predictor)
                {
                    Predictor(ref bits, n, ics, common);
                }
            }

            StoreWindow(ics);
            if (parent is not null)
            {
                string summary = $"{WindowSequenceName(ics.WindowSequence)}, {(ics.WindowShape == 0 ? "sine" : _setup.ObjectType == 23 ? "low overlap" : "KBD")}, max_sfb {ics.MaxSfb}"
                    + (eight ? $", {ics.Groups} {(ics.Groups == 1 ? "group" : "groups")}" : string.Empty);
                Close(parent, n!, "ICS Info", start, bits.Original, summary, Explain.IcsInfo, Topics.Windows, NodeKind.SideInfo);
            }
        }
        catch (Exception e) when (n is not null && e is BlockError or BlockOverrun)
        {
            throw Fail(e, parent, n, "ICS Info", start, bits, null, Explain.IcsInfo, NodeKind.SideInfo);
        }
    }

    // What ER AAC ELD codes of ics_info: max_sfb alone, in 6 bits (Tables 4.83 and 4.84). Its window is the low delay window of 4.6.20.2, so it has no window sequence, no window shape and no predictor data.
    private void EldIcsInfo(ref AacBits bits, Node? parent, Ics ics)
    {
        Node? n = Scratch();
        int start = bits.Original;
        try
        {
            ics.WindowSequence = 0;
            ics.WindowShape = 0;
            ics.Predictor = false;
            ics.PredictorReset = false;
            ics.PredictorGroup = 0;
            ics.PredictionUsed = 0;
            ics.Ltp = false;
            ics.LtpUsed = 0;
            ics.MaxSfb = (int)bits.Read(6);
            ics.Bands = _setup.LongBands;
            ics.Offsets = _setup.LongOffsets;
            Node? maxSfbNode = n is null ? null : _where.Bits("Max SFB", start, bits.Original, NodeValue.Integer(ics.MaxSfb), Explain.MaxSfb, Topics.Windows);
            n?.Add(maxSfbNode!);
            if (ics.MaxSfb > ics.Bands)
            {
                throw new BlockError("aac.max-sfb-too-large", $"gives max_sfb {ics.MaxSfb}, more than the {ics.Bands} scalefactor bands of its window at {Counts.Number(_setup.SampleRate)} Hz", maxSfbNode);
            }

            ics.Groups = 1;
            ics.GroupLengths[0] = 1;
            StoreWindow(ics);
            if (parent is not null)
            {
                Close(parent, n!, "ICS Info", start, bits.Original, $"low delay window, max_sfb {ics.MaxSfb}", Explain.IcsInfoEld, Topics.EnhancedLowDelay, NodeKind.SideInfo);
            }
        }
        catch (Exception e) when (n is not null && e is BlockError or BlockOverrun)
        {
            throw Fail(e, parent, n, "ICS Info", start, bits, null, Explain.IcsInfoEld, NodeKind.SideInfo);
        }
    }

    // The predictor data of ics_info: AAC Main's prediction (predictor_reset and prediction_used) or
    // AAC LTP's ltp_data, for the second channel of a pair with a common window too. AAC LC and SSR
    // have no predictor data.
    private void Predictor(ref AacBits bits, Node? n, Ics ics, bool common)
    {
        int type = _setup.ObjectType;
        if (type is 2 or 3 or 17)
        {
            int at = bits.Original - 1;
            throw new BlockError("aac.prediction-not-allowed", $"sets predictor_data_present, which {AacTables.ObjectTypeName(type)} does not define",
                n is null ? null : _where.Bits("HasPredictorData", at, at + 1, NodeValue.Boolean(true), Explain.HasPredictorData));
        }

        if (type == 1)
        {
            int start = bits.Original;
            ics.PredictorReset = bits.ReadBit();
            Field(n, "HasPredictorReset", start, start + 1, NodeValue.Boolean(ics.PredictorReset), Explain.HasPredictorReset);
            if (ics.PredictorReset)
            {
                int group = (int)bits.Read(5);
                Int(n, "Predictor Reset Group", start + 1, start + 6, group, Explain.PredictorResetGroup);
                ics.PredictorGroup = group;
                if (group is 0 or > 30)
                {
                    Soft("aac.predictor-reset-group-invalid", $"predictor reset group {group}, outside 1 to 30", start + 1, start + 6, "Predictor Reset Group");
                }
            }

            int used = Math.Min(ics.MaxSfb, _setup.PredictionBands);
            int usedStart = bits.Original;
            ulong flags = 0;
            for (int sfb = 0; sfb < used; sfb++)
            {
                if (bits.ReadBit())
                {
                    flags |= 1UL << sfb;
                }
            }

            ics.PredictionUsed = flags;
            ics.PredictionAt = usedStart;
            ics.PredictionEnd = bits.Original;
            if (n is not null)
            {
                n.Add(_where.Bits("Prediction Used", usedStart, bits.Original, FlagList(flags, used), Explain.PredictionUsed));
            }

            return;
        }

        if (_setup.IsEr)
        {
            // The long-term prediction data of the error resilient types belongs to the channel streams (4.5.2.4.2): inline for a stream with an ics_info of its own, else read before the channel's.
            if (!common)
            {
                LtpData(ref bits, n, ics, ics.MaxSfb, "HasLtpData", "LTP Data");
            }

            return;
        }

        LtpData(ref bits, n, ics, ics.MaxSfb, "HasLtpData", "LTP Data");
        if (common)
        {
            LtpData(ref bits, n, _ics[1], ics.MaxSfb, "HasSecondLtpData", "Second LTP Data");
        }
    }

    // ltp_data (ISO/IEC 14496-3 4.4.2): lag, coefficient and the long window bands that use it, up to
    // MAX_LTP_LONG_SFB, 40.
    private void LtpData(ref AacBits bits, Node? n, Ics ics, int maxSfb, string flagName, string name)
    {
        int start = bits.Original;
        bool present = bits.ReadBit();
        Field(n, flagName, start, start + 1, NodeValue.Boolean(present), Explain.HasLtpData);
        ics.Ltp = present;

        if (!present)
        {
            return;
        }

        bool lowDelay = _setup.ObjectType == 23;
        int dataStart = bits.Original;
        bool update = true;
        int lag;
        int lagBits;
        if (lowDelay)
        {
            // ER AAC LD (Table 4.57): ltp_lag_update says whether a new 10-bit lag follows or the last one of the channel stream is repeated.
            update = bits.ReadBit();
            lagBits = update ? 10 : 0;
            lag = update ? (int)bits.Read(10) : _ltpPreviousLag[_ltpChannel];
            ics.LagLost = lag < 0;
            lag = Math.Max(lag, 0);
            _ltpPreviousLag[_ltpChannel] = ics.LagLost ? -1 : lag;
        }
        else
        {
            lagBits = 11;
            lag = (int)bits.Read(11);
        }

        int lagStart = dataStart + (lowDelay ? 1 : 0);
        int coefficient = (int)bits.Read(3);
        int used = Math.Min(maxSfb, 40);
        int usedStart = bits.Original;
        ulong flags = 0;
        for (int sfb = 0; sfb < used; sfb++)
        {
            if (bits.ReadBit())
            {
                flags |= 1UL << sfb;
            }
        }

        ics.LtpLag = lag;
        ics.LtpCoefficient = coefficient;
        ics.LtpUsed = flags;
        if (n is not null)
        {
            Node data = _where.Bits(name, dataStart, bits.Original, update ? $"lag {Counts.Number(lag)}" : "lag repeated", Explain.LtpData);
            if (lowDelay)
            {
                data.Add(_where.Bits("LTP Lag Update", dataStart, dataStart + 1, NodeValue.Boolean(update), Explain.LtpLagUpdate));
            }

            if (update)
            {
                data.Add(_where.Bits("LTP Lag", lagStart, lagStart + lagBits, NodeValue.Integer(lag, "samples"), Explain.LtpLag));
            }

            data.Add(_where.Bits("LTP Coefficient", lagStart + lagBits, lagStart + lagBits + 3, NodeValue.Integer(coefficient), Explain.LtpCoefficient));
            data.Add(_where.Bits("LTP Long Used", usedStart, bits.Original, NodeValue.Integer(used, "bands"), Explain.LtpLongUsed));
            n.Add(data);
        }
    }

    // section_data (ISO/IEC 14496-3 4.4.2): per window group, runs of scalefactor bands that share a
    // codebook, each a 4-bit codebook number and its length in increments, 5 bits each for long and
    // 3 for short windows, where the escape value adds another increment.
    private void SectionData(ref AacBits bits, Node? parent, Ics ics)
    {
        Node? n = Scratch();
        int start = bits.Original;
        int sections = 0;
        try
        {
            int width = ics.WindowSequence == 2 ? 3 : 5;
            int escape = (1 << width) - 1;
            for (int g = 0; g < ics.Groups; g++)
            {
                int k = 0;
                while (k < ics.MaxSfb)
                {
                    int sectionStart = bits.Original;
                    int book = (int)bits.Read(4);
                    int length = 0;
                    int increment;
                    do
                    {
                        increment = (int)bits.Read(width);
                        length += increment;
                    }
                    while (increment == escape);

                    sections++;
                    Node? section = null;
                    if (n is not null)
                    {
                        string bands = length == 0 ? "no bands" : length == 1 ? $"band {k}" : $"bands {k}-{k + length - 1}";
                        section = _where.Bits("Section", sectionStart, bits.Original,
                            (ics.Groups > 1 ? $"group {g}: " : string.Empty) + $"codebook {book} ({CodebookName(book)}), {bands}", Explain.Section, Topics.Codebooks);
                        n.Add(section);
                    }

                    if (book == 12)
                    {
                        throw new BlockError("aac.codebook-reserved", "names codebook 12, which the specification reserves", section);
                    }

                    if (k + length > ics.MaxSfb)
                    {
                        throw new BlockError("aac.section-overrun", $"has a section that ends at band {k + length}, past max_sfb {ics.MaxSfb}", section);
                    }

                    Array.Fill(ics.Codebooks, (byte)book, (g * MaxBands) + k, length);
                    k += length;
                }
            }

            if (parent is not null)
            {
                Close(parent, n!, "Section Data", start, bits.Original, NodeValue.Integer(sections, "sections", "section"), Explain.SectionData, Topics.Codebooks, NodeKind.SideInfo);
            }

            ics.SectionStart = start;
            ics.SectionEnd = bits.Original;
            StoreCodebooks(ics);
        }
        catch (Exception e) when (n is not null && e is BlockError or BlockOverrun)
        {
            throw Fail(e, parent, n, "Section Data", start, bits, null, Explain.SectionData, NodeKind.SideInfo);
        }
    }

    // scale_factor_data (ISO/IEC 14496-3 4.4.2): per band that is not of ZERO_HCB, the difference to
    // the previous scalefactor, intensity stereo position or noise energy, Huffman-coded with the
    // scalefactor codebook, but the first noise energy, 9 bits (4.6.2, 4.6.3). A skeleton cuts
    // it; its node shows its bits.
    private void ScaleFactors(ref AacBits bits, Node? parent, Ics ics, int gain)
    {
        int start = bits.Original;
        int length;
        if (bits.IsSkeleton)
        {
            length = Cut(ref bits, CutKind.ScaleFactors);
        }
        else
        {
            int scalefactor = gain;
            bool firstNoise = true;
            bool outOfRange = false;
            ics.NoiseEnergySum = 0;
            Span<int> stored = _store is not null && ics.Slot >= 0 ? _store.At(ics.Slot).Slice(BlockRecord.ScaleFactors, 512) : default;
            // The noise energy and the intensity position are coded as differences of their own (ISO/IEC 14496-3 4.6.2 and 4.6.3, as libxaac's ixheaacd_read_scale_factor_data takes them).
            int noise = gain - 90;
            int position = 0;
            for (int g = 0; g < ics.Groups; g++)
            {
                for (int sfb = 0; sfb < ics.MaxSfb; sfb++)
                {
                    int book = ics.Codebooks[(g * MaxBands) + sfb];
                    if (book == 0)
                    {
                        continue;
                    }

                    if (book == 13 && firstNoise)
                    {
                        firstNoise = false;
                        noise += (int)bits.Read(9) - 256;
                        AddNoiseEnergy(ics, noise);
                        if (!stored.IsEmpty)
                        {
                            stored[(g * MaxBands) + sfb] = noise;
                        }
                    }
                    else
                    {
                        int difference = Codebooks.Scalefactor.Decode(ref bits) - 60;
                        if (book < 12 || book >= 16)
                        {
                            scalefactor += difference;
                            outOfRange |= scalefactor is < 0 or > 255;
                            if (!stored.IsEmpty)
                            {
                                stored[(g * MaxBands) + sfb] = scalefactor;
                            }
                        }
                        else
                        {
                            if (book == 13)
                            {
                                noise += difference;
                                AddNoiseEnergy(ics, noise);
                                if (!stored.IsEmpty)
                                {
                                    stored[(g * MaxBands) + sfb] = noise;
                                }
                            }
                            else
                            {
                                position += difference;
                                if (!stored.IsEmpty)
                                {
                                    stored[(g * MaxBands) + sfb] = position;
                                }
                            }
                        }
                    }
                }
            }

            length = bits.Original - start;
            _cuts.Add(new BlockCut(CutKind.ScaleFactors, start, length, -1));
            if (outOfRange)
            {
                Soft("aac.scalefactor-out-of-range", "a scalefactor outside 0 to 255 (4.6.2.3.2), for which ffmpeg's decoder rejects the access unit", start, start + length,
                    "Scale Factor Data");
            }
        }

        if (parent is not null)
        {
            parent.Add(_where.Bits("Scale Factor Data", start, start + length, NodeValue.Integer(length, "bits"), Explain.ScaleFactorData, Topics.Codebooks, NodeKind.SideInfo));
        }
    }

    private static void AddNoiseEnergy(Ics ics, int energy) => ics.NoiseEnergySum += Math.Clamp(energy, -100, 155);

    // pulse_data (ISO/IEC 14496-3 4.4.2): up to four pulses added to the quantized values of a long
    // window, from a start band.
    private void PulseData(ref AacBits bits, Node? parent, Ics ics, int flagStart)
    {
        Node? n = Scratch();
        int start = bits.Original;
        if (ics.WindowSequence == 2)
        {
            Soft("aac.pulse-in-short-window", "pulse data in eight short windows, which the specification allows only in long ones", flagStart, flagStart + 1,
                "HasPulseData");
        }

        int count = (int)bits.Read(2) + 1;
        Int(n, "Pulses", start, start + 2, count, Explain.PulseCount);
        int startBand = (int)bits.Read(6);
        Int(n, "Pulse Start SFB", start + 2, start + 8, startBand, Explain.PulseStartSfb);
        Put(ics, BlockRecord.PulseCount, count);
        Put(ics, BlockRecord.PulseStart, startBand);
        int line = startBand < ics.Offsets.Length ? ics.Offsets[startBand] : int.MaxValue;
        bool invalid = startBand >= ics.Bands;
        int end = ics.Offsets[Math.Min(ics.Bands, ics.Offsets.Length - 1)];
        for (int i = 0; i < count; i++)
        {
            int at = bits.Original;
            int offset = (int)bits.Read(5);
            int amplitude = (int)bits.Read(4);
            Put(ics, BlockRecord.Pulses + (2 * i), offset);
            Put(ics, BlockRecord.Pulses + (2 * i) + 1, amplitude);
            line = line == int.MaxValue ? line : line + offset;
            invalid |= line >= end;
            Field(n, "Pulse", at, at + 9, n is null ? null : $"offset {offset}, amplitude {amplitude}", Explain.Pulse);
        }

        if (invalid)
        {
            Soft("aac.pulse-out-of-range", "pulses that start at or run past the last scalefactor band, which ffmpeg's decoder rejects", start, bits.Original, "Pulse Data");
        }

        if (parent is not null)
        {
            Close(parent, n!, "Pulse Data", start, bits.Original, NodeValue.Integer(count, "pulses", "pulse"), Explain.PulseData, Topics.PulseData, NodeKind.SideInfo);
        }
    }

    // tns_data (ISO/IEC 14496-3 4.4.2.7, Table 4.56): per window, up to three filters (one for each short window),
    // each with its length in bands, order, direction and coefficients (4.6.9). Returns the filters.
    private int TnsData(ref AacBits bits, Node? parent, Ics ics)
    {
        Node? n = Scratch();
        int start = bits.Original;
        bool eight = ics.WindowSequence == 2;
        int windows = eight ? 8 : 1;
        // TNS_MAX_ORDER (4.6.9.3, Table 4.174): 20 for AAC Main only, 12 for every other object type that uses TNS (LTP included), 7 for eight short windows.
        int maxOrder = eight ? 7 : _setup.ObjectType == 1 ? 20 : 12;
        int total = 0;
        bool tooHigh = false;
        for (int w = 0; w < windows; w++)
        {
            Node? window = Scratch();
            int windowStart = bits.Original;
            int filters = (int)bits.Read(eight ? 1 : 2);
            Int(window, "Filters", windowStart, bits.Original, filters, Explain.TnsFilters);
            int resolution = 0;
            if (filters > 0)
            {
                int at = bits.Original;
                resolution = (int)bits.Read(1);
                Field(window, "Coefficient Resolution", at, at + 1, resolution == 0 ? "0 (3 bits)" : "1 (4 bits)", Explain.TnsCoefficientResolution);
            }

            for (int f = 0; f < filters; f++)
            {
                Node? filter = Scratch();
                int filterStart = bits.Original;
                int length = (int)bits.Read(eight ? 4 : 6);
                Int(filter, "Length", filterStart, bits.Original, length, Explain.TnsLength, "bands");
                int orderStart = bits.Original;
                int order = (int)bits.Read(eight ? 3 : 5);
                Int(filter, "Order", orderStart, bits.Original, order, Explain.TnsOrder);
                tooHigh |= order > maxOrder;
                string direction = string.Empty;
                if (order > 0)
                {
                    int at = bits.Original;
                    bool downward = bits.ReadBit();
                    direction = downward ? ", downward" : ", upward";
                    Field(filter, "Direction", at, at + 1, downward ? "1 (downward)" : "0 (upward)", Explain.TnsDirection);
                    int compress = (int)bits.Read(1);
                    Int(filter, "Coefficient Compression", at + 1, at + 2, compress, Explain.TnsCompression);
                    int coefficientBits = 3 + resolution - compress;
                    int coefficientsStart = bits.Original;
                    if (_store is not null && ics.Slot >= 0)
                    {
                        StoreFilter(ref bits, ics, w, length, order, downward, resolution, compress, coefficientBits);
                    }
                    else
                    {
                        bits.Skip(order * coefficientBits);
                    }
                    Field(filter, "Coefficients", coefficientsStart, bits.Original, n is null ? null : $"{Counts.Number(order)} of {Counts.Of(coefficientBits, "bit", "bits")}", Explain.TnsCoefficients);
                }

                if (order == 0 && _store is not null && ics.Slot >= 0)
                {
                    StoreFilter(ref bits, ics, w, length, 0, false, resolution, 0, 0);
                }

                total++;
                if (window is not null)
                {
                    Close(window, filter!, "Filter", filterStart, bits.Original, $"order {order}, {Counts.Of(length, "band", "bands")}{direction}", Explain.TnsFilter, Topics.Tns);
                }
            }

            if (n is not null)
            {
                Close(n, window!, eight ? $"Window {w}" : "Window", windowStart, bits.Original, NodeValue.Integer(filters, "filters", "filter"), Explain.TnsWindow, Topics.Tns);
            }
        }

        if (tooHigh)
        {
            Soft("aac.tns-order-too-high", $"a TNS filter of a higher order than the {maxOrder} its window allows", start, bits.Original, "TNS Data");
        }

        if (parent is not null)
        {
            Close(parent, n!, "TNS Data", start, bits.Original, NodeValue.Integer(total, "filters", "filter"), Explain.TnsData, Topics.Tns, NodeKind.SideInfo);
        }

        return total;
    }

    // gain_control_data (ISO/IEC 14496-3 4.4.2): AAC SSR's gain changes per band of its filter bank
    // and per window, with locations as wide as the window sequence gives.
    private void GainControl(ref AacBits bits, Node? parent, Ics ics)
    {
        Node? n = Scratch();
        int start = bits.Original;
        int maxBand = (int)bits.Read(2);
        Int(n, "Max Band", start, start + 2, maxBand, Explain.GainControlMaxBand);
        (int windows, bool firstWide, int locationBits) = ics.WindowSequence switch
        {
            0 => (1, false, 5),
            1 => (2, true, 2),
            2 => (8, false, 2),
            _ => (2, true, 5),
        };
        int adjustments = 0;
        for (int band = 1; band <= maxBand; band++)
        {
            for (int w = 0; w < windows; w++)
            {
                int at = bits.Original;
                int count = (int)bits.Read(3);
                adjustments += count;
                bits.Skip(count * (4 + (w == 0 && firstWide ? 4 : locationBits)));
                Field(n, "Adjustments", at, bits.Original, n is null ? null : $"band {band}, window {w}: {count}", Explain.GainControlAdjustments);
            }
        }

        if (parent is not null)
        {
            Close(parent, n!, "Gain Control Data", start, bits.Original, NodeValue.Integer(adjustments, "adjustments", "adjustment"), Explain.GainControlData, null, NodeKind.SideInfo);
        }
    }

    // spectral_data (ISO/IEC 14496-3 4.4.2; 4.6.3): per band of a codebook from 1 to 11, the
    // quantized values two or four at a time, sign bits for the unsigned codebooks and the escape
    // sequences of codebook 11 (escape_prefix of at most 8 ones, escape_word of 4 more bits). A
    // skeleton cuts it; its node shows its bits.
    private void Spectral(ref AacBits bits, Node? parent, Ics ics)
    {
        int start = bits.Original;
        int length;
        if (bits.IsSkeleton)
        {
            length = Cut(ref bits, CutKind.Spectral);
        }
        else if ((_store is not null && ics.Slot >= 0) || _setup.IsEr)
        {
            SpectralValues(ref bits, ics);
            length = bits.Original - start;
            _cuts.Add(new BlockCut(CutKind.Spectral, start, length, -1));
        }
        else
        {
            bool eight = ics.WindowSequence == 2;
            int last = 0;
            long nonZero = 0;
            long escapes = 0;
            for (int g = 0; g < ics.Groups; g++)
            {
                int windows = eight ? ics.GroupLengths[g] : 1;
                for (int sfb = 0; sfb < ics.MaxSfb; sfb++)
                {
                    int book = ics.Codebooks[(g * MaxBands) + sfb];
                    if (book is 0 or > 11)
                    {
                        continue;
                    }

                    int first = ics.Offsets[sfb];
                    int width = ics.Offsets[sfb + 1] - first;
                    int dimension = Codebooks.Dimension(book);
                    int codewords = width * windows / dimension;
                    Huffman huffman = Codebooks.Spectral[book];
                    byte[] follow = Codebooks.Follow[book];
                    byte[] masks = Codebooks.NonZero[book];
                    int[] shortcut = Codebooks.Shortcuts[book];
                    int rootWidth = huffman.RootWidth;
                    int bandLast = 0;
                    for (int i = 0; i < codewords; i++)
                    {
                        // Most codewords fit the root: one lookup gives their bits and sign bits, and which of their values are nonzero.
                        // Peek reads zero bits past the data, so the limit is checked once per band.
                        int entry = shortcut[bits.Peek(rootWidth)];
                        int mask;
                        if (entry >= 0 && (entry & 0x300) == 0)
                        {
                            bits.Advance(entry & 0xFF);
                            mask = (entry >> 10) & 15;
                        }
                        else
                        {
                            bits.Check();
                            int after;
                            if (entry >= 0)
                            {
                                bits.Skip(entry & 0xFF);
                                after = entry >> 5;
                                mask = (entry >> 10) & 15;
                            }
                            else
                            {
                                int symbol = huffman.Decode(ref bits);
                                after = follow[symbol];
                                mask = masks[symbol];
                                bits.Skip(after & 7);
                            }

                            if ((after & 8) != 0)
                            {
                                Escape(ref bits);
                                escapes++;
                            }

                            if ((after & 16) != 0)
                            {
                                Escape(ref bits);
                                escapes++;
                            }
                        }

                        if (mask != 0)
                        {
                            nonZero += BitOperations.PopCount((uint)mask);
                            int at = (i * dimension) + BitOperations.Log2((uint)mask);
                            bandLast = Math.Max(bandLast, windows == 1 ? at + 1 : (at % width) + 1);
                        }
                    }

                    if (bandLast > 0)
                    {
                        last = Math.Max(last, first + bandLast);
                    }

                    bits.Check();
                }
            }

            ics.LastLine = last;
            ics.NonZero = nonZero;
            ics.Escapes = escapes;
            length = bits.Original - start;
            _cuts.Add(new BlockCut(CutKind.Spectral, start, length, -1));
        }

        parent?.Add(_where.Bits("Spectral Data", start, start + length, NodeValue.Integer(length, "bits"), Explain.SpectralData, Topics.Codebooks));
    }

    // The same walk as the one above, reading the values: per band of a codebook from 1 to 11 the symbol's values (the index in the codebook's table, split by the
    // codebook's range as ISO/IEC 14496-3 4.6.3.3 lays them out), then the sign bits, then the escape sequences. The values go into the record in the order they are coded;
    // the lines of the other bands stay zero.
    private void SpectralValues(ref AacBits bits, Ics ics)
    {
        Span<int> spectrum;
        if (_store is not null && ics.Slot >= 0)
        {
            spectrum = _store.At(ics.Slot).Slice(BlockRecord.Spectrum, 1024);
        }
        else
        {
            spectrum = _scratchSpectrum ??= new int[1024];
            spectrum.Clear();
        }

        Span<int> values = stackalloc int[4];
        bool eight = ics.WindowSequence == 2;
        int position = 0;
        int last = 0;
        long nonZero = 0;
        long escapes = 0;
        for (int g = 0; g < ics.Groups; g++)
        {
            int windows = eight ? ics.GroupLengths[g] : 1;
            for (int sfb = 0; sfb < ics.MaxSfb; sfb++)
            {
                int coded = ics.Codebooks[(g * MaxBands) + sfb];
                int width = ics.Offsets[sfb + 1] - ics.Offsets[sfb];
                int lines = width * windows;
                if (!ErTables.IsSpectral(coded))
                {
                    position += lines;
                    continue;
                }

                // The virtual codebooks 16 to 31 of the error resilient types decode with codebook 11 and limit its values (4.6.16.1).
                int book = ErTables.Physical(coded);
                int largest = ErTables.LargestValue[coded];
                int dimension = Codebooks.Dimension(book);
                Huffman huffman = Codebooks.Spectral[book];
                int bandStart = position;
                for (int i = 0; i < lines / dimension; i++)
                {
                    bits.Check();
                    int symbol = huffman.Decode(ref bits);
                    switch (book)
                    {
                        case <= 2:
                            values[0] = (symbol / 27) - 1;
                            values[1] = ((symbol / 9) % 3) - 1;
                            values[2] = ((symbol / 3) % 3) - 1;
                            values[3] = (symbol % 3) - 1;
                            break;
                        case <= 4:
                            values[0] = symbol / 27;
                            values[1] = (symbol / 9) % 3;
                            values[2] = (symbol / 3) % 3;
                            values[3] = symbol % 3;
                            break;
                        case <= 6:
                            values[0] = (symbol / 9) - 4;
                            values[1] = (symbol % 9) - 4;
                            break;
                        case <= 8:
                            values[0] = symbol / 8;
                            values[1] = symbol % 8;
                            break;
                        case <= 10:
                            values[0] = symbol / 13;
                            values[1] = symbol % 13;
                            break;
                        default:
                            values[0] = symbol / 17;
                            values[1] = symbol % 17;
                            break;
                    }

                    if (book is not (1 or 2 or 5 or 6))
                    {
                        for (int k = 0; k < dimension; k++)
                        {
                            if (values[k] != 0 && bits.ReadBit())
                            {
                                values[k] = -values[k];
                            }
                        }
                    }

                    if (book == 11)
                    {
                        for (int k = 0; k < 2; k++)
                        {
                            if (Math.Abs(values[k]) == 16)
                            {
                                if (largest < 16)
                                {
                                    throw new BlockError("aac.value-beyond-virtual-codebook", $"holds an escape value in a section of virtual codebook {coded}, which allows values up to {largest}", null);
                                }

                                escapes++;
                                int escape = EscapeValue(ref bits);
                                values[k] = values[k] < 0 ? -escape : escape;
                            }

                            if (Math.Abs(values[k]) > largest)
                            {
                                throw new BlockError("aac.value-beyond-virtual-codebook", $"holds a value above the {largest} that its virtual codebook {coded} allows", null);
                            }
                        }
                    }

                    for (int k = 0; k < dimension; k++)
                    {
                        if (values[k] != 0)
                        {
                            nonZero++;
                            last = Math.Max(last, ics.Offsets[sfb] + ((position - bandStart) % width) + 1);
                        }

                        spectrum[position++] = values[k];
                    }
                }

                bits.Check();
            }
        }

        ics.LastLine = last;
        ics.NonZero = nonZero;
        ics.Escapes = escapes;
    }

    // escape_prefix and escape_word (4.6.3.3): the value is 2^N plus the N-bit word, N being 4 plus the ones before the zero.
    private static int EscapeValue(ref AacBits bits)
    {
        int ones = 0;
        while (bits.ReadBit())
        {
            if (++ones > 8)
            {
                throw new BlockError("aac.escape-too-long", "holds an escape sequence of more than 8 leading ones, for a value above 8,191", null);
            }
        }

        return (1 << (ones + 4)) + (int)bits.Read(ones + 4);
    }

    private void Put(Ics ics, int index, int value)
    {
        if (_store is not null && ics.Slot >= 0)
        {
            _store.At(ics.Slot)[index] = value;
        }
    }

    private void Or(Ics ics, int index, int value)
    {
        if (_store is not null && ics.Slot >= 0)
        {
            _store.At(ics.Slot)[index] |= value;
        }
    }

    private void StoreWindow(Ics ics)
    {
        if (_store is null || ics.Slot < 0)
        {
            return;
        }

        Span<int> record = _store.At(ics.Slot);
        record[BlockRecord.WindowSequence] = ics.WindowSequence;
        record[BlockRecord.WindowShape] = ics.WindowShape;
        record[BlockRecord.MaxSfb] = ics.MaxSfb;
        record[BlockRecord.Groups] = ics.Groups;
        int lengths = 0;
        for (int g = 0; g < ics.Groups; g++)
        {
            lengths |= ics.GroupLengths[g] << (4 * g);
        }

        record[BlockRecord.GroupLengths] = lengths;
        if (ics.Predictor)
        {
            record[BlockRecord.Prediction] = BlockRecord.PredictionPresent | (ics.PredictorReset ? BlockRecord.PredictionReset : 0);
            record[BlockRecord.PredictionGroup] = ics.PredictorGroup;
            record[BlockRecord.PredictionUsedLow] = (int)(uint)ics.PredictionUsed;
            record[BlockRecord.PredictionUsedHigh] = (int)(uint)(ics.PredictionUsed >> 32);
        }

        if (ics.Ltp)
        {
            record[BlockRecord.LtpPresent] = 1;
            record[BlockRecord.LtpLag] = ics.LtpLag;
            record[BlockRecord.Flags] |= ics.LagLost ? BlockRecord.FlagLagLost : 0;
            record[BlockRecord.LtpCoefficient] = ics.LtpCoefficient;
            record[BlockRecord.LtpUsedLow] = (int)(uint)ics.LtpUsed;
            record[BlockRecord.LtpUsedHigh] = (int)(uint)(ics.LtpUsed >> 32);
        }
    }

    private void StoreCodebooks(Ics ics)
    {
        if (_store is null || ics.Slot < 0)
        {
            return;
        }

        Span<int> codebooks = _store.At(ics.Slot).Slice(BlockRecord.Codebooks, 512);
        for (int g = 0; g < ics.Groups; g++)
        {
            for (int sfb = 0; sfb < ics.MaxSfb; sfb++)
            {
                codebooks[(g * MaxBands) + sfb] = ErTables.Physical(ics.Codebooks[(g * MaxBands) + sfb]);
            }
        }
    }

    // The pair's mid/side mask and flags: the flags go with the first channel's slot, the mask with both.
    private void StoreMidSide(Ics first, Ics second, int mask)
    {
        if (_store is null)
        {
            return;
        }

        Put(first, BlockRecord.MsMask, mask);
        Put(second, BlockRecord.MsMask, mask);
        if (first.Slot < 0 || mask is 0 or 3)
        {
            return;
        }

        Span<int> flags = _store.At(first.Slot).Slice(BlockRecord.MidSide, 512);
        for (int g = 0; g < first.Groups; g++)
        {
            for (int sfb = 0; sfb < first.MaxSfb; sfb++)
            {
                flags[(g * MaxBands) + sfb] = _midSide[(g * MaxBands) + sfb] ? 1 : 0;
            }
        }
    }

    // One TNS filter (4.4.2.7, Table 4.56): its coefficients are read as coded, up to the 20 a slot holds; the decoder takes the filter's range from the length and the ones before it.
    private void StoreFilter(ref AacBits bits, Ics ics, int window, int length, int order, bool downward, int resolution, int compress, int coefficientBits)
    {
        Span<int> record = _store!.At(ics.Slot);
        int count = record[BlockRecord.TnsFilters];
        for (int i = 0; i < order; i++)
        {
            int value = (int)bits.Read(coefficientBits);
            if (count < BlockRecord.TnsMaxFilters && i < BlockRecord.TnsMaxCoefficients)
            {
                record[BlockRecord.Tns + (count * BlockRecord.TnsFilterInts) + 6 + i] = value;
            }
        }

        if (count < BlockRecord.TnsMaxFilters)
        {
            int at = BlockRecord.Tns + (count * BlockRecord.TnsFilterInts);
            record[at] = window;
            record[at + 1] = length;
            record[at + 2] = order;
            record[at + 3] = downward ? 1 : 0;
            record[at + 4] = 3 + resolution;
            record[at + 5] = compress;
        }

        record[BlockRecord.TnsFilters] = count + 1;
    }

    private void Escape(ref AacBits bits)
    {
        int ones = 0;
        while (bits.ReadBit())
        {
            if (++ones > 8)
            {
                throw new BlockError("aac.escape-too-long", "holds an escape sequence of more than 8 leading ones, for a value above 8,191", null);
            }
        }

        bits.Skip(ones + 4);
    }

    private int Cut(ref AacBits bits, CutKind kind)
    {
        (CutKind found, int length, _) = bits.TakeCut();
        return found == kind ? length : throw new BlockError("aac.store-mismatch", "was stored inconsistently", null);
    }

    private sealed class Ics
    {
        // The slot of the block's record this stream stores into, or -1.
        public int Slot { get; set; } = -1;

        public int WindowSequence { get; set; }

        // The bit of its window_sequence field.
        public int SequenceAt { get; set; }

        public int WindowShape { get; set; }

        public int MaxSfb { get; set; }

        public int Bands { get; set; }

        public ushort[] Offsets { get; set; } = [];

        public int Groups { get; set; } = 1;

        public int[] GroupLengths { get; } = new int[MaxGroups];

        public bool Predictor { get; set; }

        public bool PredictorReset { get; set; }

        public int PredictorGroup { get; set; }

        public ulong PredictionUsed { get; set; }

        public int PredictionAt { get; set; }

        public int PredictionEnd { get; set; }

        public bool Ltp { get; set; }

        public int LtpLag { get; set; }

        // ltp_lag_update 0 repeats a lag that a loss took (ForgetWindows): the lag is not known and the block's output depends on a state that is gone.
        public bool LagLost { get; set; }

        public int LtpCoefficient { get; set; }

        public ulong LtpUsed { get; set; }

        // What the spectral data holds: the upper edge of its highest nonzero line within a window (0 where all are zero), and how many values are nonzero and how many are
        // escape-coded.
        public int LastLine { get; set; }

        public long NonZero { get; set; }

        public long Escapes { get; set; }

        public byte[] Codebooks { get; } = new byte[MaxGroups * MaxBands];

        // The error resilience tools' side information: RVLC's sf_concealment, rev_global_gain, length_of_rvlc_sf, the first and last noise energies and the escapes' presence and length,
        // and the lengths of the reordered spectral data and of its longest codeword.
        public bool RvlcConcealment { get; set; }

        public int RevGlobalGain { get; set; }

        public int RvlcLength { get; set; }

        public bool HasNoise { get; set; }

        // The noise energies of the stream's bands of codebook 13, clamped as the decoder takes them, summed (4.6.13).
        public long NoiseEnergySum { get; set; }

        public int DpcmNoise { get; set; }

        public bool RvlcEscapesPresent { get; set; }

        public int RvlcEscapeLength { get; set; }

        public int NoiseLast { get; set; }

        public int HcrLength { get; set; }

        public int HcrLongest { get; set; }

        public int SectionStart { get; set; }

        public int SectionEnd { get; set; }

        public void CopyWindow(Ics other)
        {
            WindowSequence = other.WindowSequence;
            SequenceAt = other.SequenceAt;
            WindowShape = other.WindowShape;
            MaxSfb = other.MaxSfb;
            Bands = other.Bands;
            Offsets = other.Offsets;
            Groups = other.Groups;
            other.GroupLengths.CopyTo(GroupLengths, 0);
            Predictor = other.Predictor;
            PredictorReset = other.PredictorReset;
            PredictorGroup = other.PredictorGroup;
            PredictionUsed = other.PredictionUsed;
            PredictionAt = other.PredictionAt;
            PredictionEnd = other.PredictionEnd;
        }
    }
}

// Where an element lies in its block: its ID, the bit its ID starts at, the bit after it, and for a
// channel pair where its second channel starts.
internal readonly record struct ElementSpan(int Id, int Start, int End, int SecondChannel);

// What reading a block came to: whether it was read to its end without error, the bit after its
// END and alignment (or where reading stopped), its elements packed (count in bits 24 to 27, up to
// eight 3-bit IDs below), whether it holds SBR data and the PS extension, and the error.
// HasSbr: the block holds an SBR payload; HasSbrEvidence: any payload (1.6.5.2 item 1), whether or not
// it can be read (BlockReader.TallySbr).
internal readonly record struct BlockResult(bool Ok, int End, int Elements, bool HasSbr, bool HasPs, BlockError? Error, bool HasSbrEvidence = false, bool HasSbrCrcFailure = false);

// Something a block breaks that stops its reading, with the node it happened in where nodes were
// built; ToEnd says the node runs to the end of the data.
internal sealed class BlockError(string code, string message, Node? node, bool toEnd = false) : Exception(message)
{
    public string Code => code;

    // The name of the element it happened in.
    public string? Element { get; set; }

    public Node? Node { get; set; } = node;

    public bool ToEnd => toEnd;
}

// Something a block breaks that does not stop its reading: its code, what it is, and the node, built
// from the bits it lies at.
// Several cases are told by one message, so what holds of the first alone is not part of it: Alone is what the message says of a single case instead, OfFirst what it adds of the first of several.
internal readonly record struct SoftFinding(string Code, string Message, Node? Node, Severity? Level = null, string? Alone = null, string? OfFirst = null);
