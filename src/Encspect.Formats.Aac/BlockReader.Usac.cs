using Encspect.Core;

namespace Encspect.Formats.Aac;

// The access units of USAC (ISO/IEC 23003-3 5.3, UsacFrame): usacIndependencyFlag, then the elements of the UsacConfig in order, with no element IDs and, for the channel elements, no
// lengths, so each tool's syntax is walked to find where the next element starts. Follows libxaac's ixheaacd_usac_process (Apache License 2.0, THIRD-PARTY-NOTICES.md).
// A channel element is its core data (UsacCoreCoderData: FD or LPD channel streams), the SBR data and the MPEG Surround 2-1-2 frame; an extension element carries its payload with a
// stated length. The arithmetic coder's context and the SBR headers cross access units, so a unit is read in order after the ones before it; its nodes are rebuilt from the
// skeleton the store keeps, with the spectra, scalefactors and SBR and MPEG Surround data cut.
internal sealed partial class BlockReader
{
    private const int UsacNoiseLevelBits = 3;
    private const int UsacNoiseOffsetBits = 5;
    private const int UsacTimeWarpNodes = 16;

    private UsacState? _usacState;
    private bool _usacIndependent;
    private bool _usacFirstUnit = true;

    // The bytes of the last audio pre-roll element's UsacConfig, which is not looked at again, the bits of the active one (UsacLayout.ComparedBits; null while it is the stream's), and
    // whether the unit read now rebuilds the decoder with a pre-roll's.
    private byte[]? _prerollConfig;
    private byte[]? _activeUsacConfig;
    private bool _prerollSwitch;

    // Whether the container's checksum over the unit read next fails.
    public bool IsFailedUnit { get; set; }

    // Set where such a unit states another configuration, which may be the damage's or the stream's from there on, until a unit that passes its checksum states one.
    private bool _isConfigUnknown;

    // The audio elements read to their end in the unit read now, and whether a pre-roll unit of it broke inside one, which leaves the state the unit starts from unknown.
    private int _audioElementsRead;
    private bool _isPreRollLost;

    // A unit was lost and no sound unit has stated the configuration since.
    private bool _isAfterLoss;

    // Since then a unit did not end as its syntax demands. A lost unit's pre-roll may have changed the configuration, which the units after it are then still read with, so it counts
    // as unknown until a unit states it (docs/design/measured-bound.md).
    private bool _isConfigDoubted;

    // Units held bytes after their last element before any loss: the encoder's habit, and no sign of another configuration.
    private bool _hasTrailingBytes;

    // The unit read last holds bytes after its last element.
    public void TrailingBytes()
    {
        if (!_isAfterLoss)
        {
            _hasTrailingBytes = true;
        }
        else if (!_hasTrailingBytes)
        {
            _isConfigDoubted = true;
            for (int slot = 0; slot < (_store?.Slots ?? 0); slot++)
            {
                _store!.At(slot)[BlockRecord.UsacRebuild] |= BlockRecord.UsacConfigDoubted;
            }
        }
    }
    private bool _isFillCut;

    // Set where an audio pre-roll element carries a UsacConfig that is read but cannot be walked (no element, or more channel streams than the walk takes): libxaac rebuilds the decoder
    // with it, so this unit and every one after it would be read with the wrong syntax, and none is read.
    private bool _usacUnreadable;

    private int _usacPairMask = -1;

    // Which unit of the access unit's record the slots now begun belong to: 0 for the unit itself, the pre-roll access units from 1 in the order they are read.
    private int _usacUnit;

    // Per channel stream of the stream: the arithmetic coder's context (it crosses access units and the two cores).
    private sealed class UsacState
    {
        public UsacState(UsacSetup setup)
        {
            Headers = new SbrHeader?[setup.Elements.Count];
            Arith = new UsacArithmetic.State[setup.ChannelStreams];
            Stale = new bool[setup.ChannelStreams];
            AlphaPrevious = new int[2 * 64];
            for (int i = 0; i < Arith.Length; i++)
            {
                Arith[i] = new UsacArithmetic.State();
            }
        }

        public UsacArithmetic.State[] Arith { get; }

        // The channel streams whose arithmetic coder's context a unit after a gap has not yet reset.
        public bool[] Stale { get; }

        // The complex prediction coefficients of the unit before (real, then imaginary, per band), which the time-differential coding refers to (ixheaacd_cplx_pred_data).
        public int[] AlphaPrevious { get; }

        // The header of each element with SBR, which holds until the element sends another.
        public SbrHeader?[] Headers { get; }
    }

    private sealed class UsacIcs
    {
        public int Sequence { get; set; }

        public int Shape { get; set; }

        public int MaxSfb { get; set; }

        public int Groups { get; set; } = 1;

        public int Slot { get; set; } = -1;

        public int NoiseOffset { get; set; }

        public bool IsNoiseFilling { get; set; }

        public int[] GroupLength { get; } = new int[8];

        public bool IsShort => Sequence == 2;

        public int Windows => IsShort ? 8 : 1;

        // The lines of one window up to max_sfb.
        public int Lines { get; set; }

        public ushort[] Offsets { get; set; } = [];

        public int SfbPerWindow { get; set; }

        public int GlobalGain { get; set; }

        public int NoiseLevel { get; set; }

        public bool HasTns { get; set; }

        public long NonZero { get; set; }

        public long Escapes { get; set; }

        public int LastLine { get; set; }
    }

    private readonly UsacIcs[] _usacIcs = [new(), new()];

    private BlockResult RunUsac(ref AacBits bits, Node? root)
    {
        _prerollSwitch = _isReplay && _replayRebuilt;
        _isPreRollLost = false;
        _usacUnreadable = _isReplay ? _replayUnreadable : _usacUnreadable;
        // A block read again has the setup the first reading ended with, which already holds what its scan found; a scan under that setup could take another configuration (the first one ran
        // under the setup before it), so the first reading's outcome is the one restored.
        if (!_isReplay && _setup.Usac!.Elements[0] is { Kind: "EXT", ExtensionType: 3 })
        {
            AacBits scan = bits;
            UsacPreRollScan(ref scan);
        }

        if (_usacUnreadable)
        {
            CountDamaged();
            return new BlockResult(false, bits.Original, Packed(), _hasSbr, _hasPs, UnreadableConfiguration());
        }

        UsacSetup usac = _setup.Usac!;
        _usacState ??= new UsacState(usac);
        try
        {
            UsacUnitBody(ref bits, root, _anchor, false);
        }
        catch (BlockError error)
        {

            error.Node ??= root?.Children.Count > 0 ? root.Children[^1] : null;
            // A unit that depends on the one before it is expected after a loss, whatever the configuration.
            _isConfigDoubted |= _isAfterLoss && error.Code != "aac.usac-dependent-without-context";
            CountDamaged();
            return new BlockResult(false, bits.Original, Packed(), _hasSbr, _hasPs, error);
        }
        catch (BlockOverrun)
        {

            var error = new BlockError("aac.element-past-end", "ends before its last element", null, toEnd: true) { Element = "access unit" };
            _isConfigDoubted |= _isAfterLoss;
            CountDamaged();
            return new BlockResult(false, bits.Original, Packed(), _hasSbr, _hasPs, error);
        }

        if (_tally is not null)
        {
            _tally.Blocks++;
            _recorder?.Block(_hasSbr, _hasPs);
            if (_hasSbr)
            {
                _tally.SbrBlocks++;
            }

            if (_hasPs)
            {
                _tally.PsBlocks++;
            }
        }

        _usacFirstUnit = false;
        return new BlockResult(true, bits.Original, Packed(), _hasSbr, _hasPs, null, _hasSbrEvidence, _hasSbrCrcFailure);
    }

    // UsacFrame (Table 21): the flag and the elements, ending on a byte boundary counted from anchor. An access unit inside an audio pre-roll element is read the same way, with
    // a context of its own and none of its elements counted.
    private void UsacUnitBody(ref AacBits bits, Node? root, int anchor, bool nested)
    {
        UsacSetup usac = _setup.Usac!;
        int channel = 0;
        int elementIndex = 0;
        int at = bits.Original;
        _usacIndependent = bits.ReadBit();
        root?.Add(_where.Bits("IsIndependent", at, at + 1, NodeValue.Boolean(_usacIndependent), Explain.IsIndependent));
        if (_tally is not null && _usacIndependent)
        {
            _tally.IndependentUnits++;
        }

        _recorder?.UsacUnit(_usacIndependent, false);

        // The coder's context and the SBR and MPEG Surround time-differential data come from the unit before; at the stream's start and after a gap there is none, so a dependent
        // unit cannot be read (decision 2 of docs/design/usac.md), unless it resets every context it needs: each channel stream's first spectrum states arith_reset_flag, and a
        // header comes with its SBR data. Where it does not, the unit ends at the field that needs the context (UsacContext, UsacSbrData).
        if (_tally is not null && !nested && _usacFirstUnit && !_usacIndependent)
        {
            Array.Fill(_usacState!.Stale, true);
        }

        foreach (UsacElementLayout layout in usac.Elements)
        {
            int start = bits.Original;
            _elementCount++;
            int id = layout.Kind switch { "SCE" => 0, "CPE" => 1, "LFE" => 3, _ => 4 };
            if (_elementCount <= 8)
            {
                _elementIds |= id << (3 * (_elementCount - 1));
            }

            if (layout.Kind == "EXT")
            {
                UsacExtensionElement(ref bits, root, layout, elementIndex, start);
            }
            else
            {
                UsacChannelElement(ref bits, root, layout, elementIndex, start, ref channel);
                _audioElementsRead++;
            }

            elementIndex++;
        }

        bits.Align(anchor);
    }

    // UsacSingleChannelElement, UsacChannelPairElement and UsacLfeElement (Table 22 to 24): the core data, then the SBR data of a non-LFE element with SBR, then the MPEG Surround
    // 2-1-2 frame of a pair whose stereoConfigIndex is above 0.
    private void UsacChannelElement(ref AacBits bits, Node? parent, UsacElementLayout layout, int elementIndex, int start, ref int channel)
    {
        Node? n = Scratch();
        string name = layout.Kind;
        bool isPair = layout.Kind == "CPE";
        bool isLfe = layout.Kind == "LFE";
        int stereoConfig = (int)layout.StereoConfigIndex;
        int coreChannels = isPair && stereoConfig != 1 ? 2 : 1;
        UsacSetup usac = _setup.Usac!;
        try
        {

            UsacCoreCoderData(ref bits, n, layout, coreChannels, isLfe, channel);
            if (!isLfe && usac.SbrRatioIndex > 0)
            {
                UsacSbrData(ref bits, n, layout, elementIndex, isPair && (stereoConfig is 0 or 3) ? 2 : 1);
            }
            if (isPair && stereoConfig > 0)
            {
                UsacMps212Data(ref bits, n, layout, elementIndex);
            }

            if (isPair && _tally is not null)
            {
                UsacCountPair(layout);
            }

            _elements.Add(new ElementSpan(layout.Kind switch { "SCE" => 0, "CPE" => 1, _ => 3 }, start, bits.Original, -1));
            if (_tally is not null)
            {
                _tally.Elements[layout.Kind switch { "SCE" => 0, "CPE" => 1, _ => 3 }]++;
            }

            if (parent is not null)
            {
                Close(parent, n!, name, start, bits.Original, layout.Kind switch { "SCE" => "single channel element", "CPE" => "channel pair element", _ => "LFE element" }, Explain.UsacChannelElement, Topics.Usac);
            }
        }
        catch (Exception e) when (n is not null && e is BlockError or BlockOverrun)
        {
            throw Fail(e, parent, n, name, start, bits, null, Explain.UsacChannelElement);
        }

        channel += coreChannels;
    }

    // The slot of the channel stream in the record the decoder takes (BlockRecord), where the walk stores values.
    private void UsacBeginSlot(UsacIcs ics, string elementKind, int index, int channels, int coreMode)
    {
        ics.Slot = -1;
        if (_store is null)
        {
            return;
        }

        int kind = elementKind == "LFE" ? BlockRecord.KindLfe : channels == 2 ? (index == 0 ? BlockRecord.KindPairFirst : BlockRecord.KindPairSecond) : BlockRecord.KindSingle;
        ics.Slot = _store.Begin(kind, _usacIndependent ? 1 : 0);
        if (ics.Slot < 0)
        {
            return;
        }

        Span<int> record = _store.At(ics.Slot);
        record.Slice(BlockRecord.Codebooks, 3 * 512).Clear();
        record[BlockRecord.LpdHeader..].Clear();
        record[BlockRecord.UsacCoreMode] = coreMode;
        record[BlockRecord.UsacUnit] = _usacUnit;
        record[BlockRecord.UsacRebuild] = (_prerollSwitch ? BlockRecord.UsacRebuilds : 0) | (_isConfigUnknown ? BlockRecord.UsacConfigUnknown : 0) | (_isPreRollLost ? BlockRecord.UsacPreRollLost : 0) | (_isConfigDoubted ? BlockRecord.UsacConfigDoubted : 0);
    }

    private Span<int> UsacSlot(UsacIcs ics, int at, int length) => _store is not null && ics.Slot >= 0 ? _store.At(ics.Slot).Slice(at, length) : default;

    // What a channel stream's ics_info and gains say, in the record.
    private void UsacStoreIcs(UsacIcs ics, int channelOfPair)
    {
        if (_store is null || ics.Slot < 0)
        {
            return;
        }

        Span<int> record = _store.At(ics.Slot);
        record[BlockRecord.WindowSequence] = ics.Sequence;
        record[BlockRecord.WindowShape] = ics.Shape;
        record[BlockRecord.MaxSfb] = ics.MaxSfb;
        record[BlockRecord.Groups] = ics.Groups;
        int lengths = 0;
        for (int g = 0; g < ics.Groups; g++)
        {
            lengths |= ics.GroupLength[g] << (4 * g);
        }

        record[BlockRecord.GroupLengths] = lengths;
        record[BlockRecord.GlobalGain] = ics.GlobalGain;
        record[BlockRecord.UsacNoise] = ics.NoiseLevel | (ics.NoiseOffset << 8) | (ics.IsNoiseFilling ? 1 << 16 : 0);
        if (ics.HasTns)
        {
            record[BlockRecord.Flags] |= BlockRecord.FlagTns;
        }

        _ = channelOfPair;
    }

    // UsacCoreCoderData (Table 25): core_mode of each channel, for a pair of two FD channels the shared tools, then each channel's FD or LPD stream.
    private void UsacCoreCoderData(ref AacBits bits, Node? n, UsacElementLayout layout, int channels, bool isLfe, int firstChannel)
    {
        Span<int> coreMode = stackalloc int[2];
        for (int ch = 0; ch < channels; ch++)
        {
            if (isLfe)
            {
                coreMode[ch] = 0;
                continue;
            }

            int at = bits.Original;
            coreMode[ch] = bits.ReadBit() ? 1 : 0;
            Field(n, "Core Mode", at, at + 1, coreMode[ch] == 0 ? "0 (FD)" : "1 (LPD)", Explain.UsacCoreMode, Topics.Usac);
        }

        for (int ch = 0; ch < channels; ch++)
        {
            UsacBeginSlot(_usacIcs[ch], layout.Kind, ch, channels, coreMode[ch]);
        }

        bool bothFd = channels == 2 && coreMode[0] == 0 && coreMode[1] == 0;
        bool commonWindow = false;
        bool commonTw = false;
        bool tnsActive = false;
        bool commonTns = false;
        bool tnsPresentBoth = false;
        int tnsData0 = 0;
        int tnsData1 = 0;
        int complexPrediction = 0;
        UsacIcs first = _usacIcs[0];
        UsacIcs second = _usacIcs[1];
        first.HasTns = false;
        second.HasTns = false;
        if (bothFd)
        {
            tnsActive = UsacFlag(ref bits, n, "HasTnsActive", Explain.UsacTnsActive, Topics.Tns);
            commonWindow = UsacFlag(ref bits, n, "HasCommonWindow", Explain.HasCommonWindow, Topics.Windows);
            int msStart = -1;
            if (commonWindow)
            {
                UsacIcsInfo(ref bits, n, first);
                int sfbLimit = first.IsShort ? 4 : 6;
                bool commonMaxSfb = UsacFlag(ref bits, n, "HasCommonMaxSfb", Explain.UsacCommonMaxSfb);
                int secondMaxSfb = first.MaxSfb;
                if (!commonMaxSfb)
                {
                    secondMaxSfb = UsacInt(ref bits, n, "Max SFB (Second Channel)", sfbLimit, Explain.MaxSfb, Topics.Windows);
                    if (secondMaxSfb > first.SfbPerWindow)
                    {
                        throw new BlockError("aac.usac-max-sfb-invalid", "has more scalefactor bands than its window has", null);
                    }
                }

                CopyIcs(first, second);
                second.MaxSfb = secondMaxSfb;
                SetLines(second);
                complexPrediction = UsacStereoToolInfo(ref bits, n, first, second, Math.Max(first.MaxSfb, second.MaxSfb));
                msStart = bits.Original;
            }

            if (layout.TimeWarpedMdct)
            {
                commonTw = UsacFlag(ref bits, n, "HasCommonTimeWarping", Explain.UsacCommonTimeWarping);
                if (commonTw)
                {
                    UsacTimeWarpData(ref bits, n);
                }
            }

            if (tnsActive)
            {
                commonTns = commonWindow && UsacFlag(ref bits, n, "HasCommonTns", Explain.UsacCommonTns, Topics.Tns);
                if (UsacFlag(ref bits, n, "HasTnsOnLeftRight", Explain.UsacTnsOnLeftRight, Topics.Tns) && _store is not null && first.Slot >= 0)
                {
                    _store.At(first.Slot)[BlockRecord.UsacStereo] |= BlockRecord.UsacFlagTnsOnLeftRight;
                }
                if (commonTns)
                {
                    bool short0 = first.IsShort;
                    UsacTnsData(ref bits, n, short0, first.SfbPerWindow, first.Windows, first, second);
                    tnsData0 = tnsData1 = 2;
                }
                else
                {
                    tnsPresentBoth = UsacFlag(ref bits, n, "HasTnsInBoth", Explain.UsacTnsInBoth, Topics.Tns);
                    if (tnsPresentBoth)
                    {
                        tnsData0 = tnsData1 = 1;
                    }
                    else
                    {
                        int at = bits.Original;
                        int present = bits.ReadBit() ? 1 : 0;
                        Field(n, "TNS Data Present (Second Channel)", at, at + 1, NodeValue.Boolean(present == 1), Explain.UsacTnsData, Topics.Tns);
                        tnsData1 = present;
                        tnsData0 = 1 - present;
                    }
                }
            }

            if (!commonWindow)
            {
                Array.Clear(_usacState!.AlphaPrevious);
            }

            if (_tally is not null && commonWindow)
            {
                _tally.CommonWindow++;
            }
        }

        for (int ch = 0; ch < channels; ch++)
        {
            UsacIcs ics = _usacIcs[ch];
            if (coreMode[ch] == 1)
            {
                UsacLpdChannelStream(ref bits, n, firstChannel + ch, ics);
                continue;
            }

            int tnsPresent = 0;
            if (bothFd)
            {
                tnsPresent = ch == 0 ? tnsData0 : tnsData1;
            }
            else if (!isLfe)
            {
                int at = bits.Original;
                tnsPresent = bits.ReadBit() ? 1 : 0;
                Field(n, "TNS Data Present", at, at + 1, NodeValue.Boolean(tnsPresent == 1), Explain.UsacTnsData, Topics.Tns);
            }

            UsacFdChannelStream(ref bits, n, layout, ics, firstChannel + ch, ch, commonWindow, commonTw, tnsPresent, coreMode.Length == 0 ? 0 : coreMode[0]);
        }

        _usacPairMask = commonWindow ? complexPrediction : -1;
    }

    // UsacChannelPair's stereo tools of a common window: ms_mask_present, and per band the mid/side flags or the complex prediction data (Table 25, StereoCoreToolInfo).
    // Returns ms_mask_present.
    private int UsacStereoToolInfo(ref AacBits bits, Node? n, UsacIcs first, UsacIcs second, int maxSfbSte)
    {
        int maskStart = bits.Original;
        int mask = (int)bits.Read(2);
        Field(n, "Mid/Side Mask Present", maskStart, maskStart + 2, mask switch { 0 => "0 (none)", 1 => "1 (per band)", 2 => "2 (all bands)", _ => "3 (complex prediction)" }, Explain.UsacMsMaskPresent, Topics.MidSide);
        int usedBands = 0;
        int totalBands = first.Groups * maxSfbSte;
        if (mask == 1)
        {
            int start = bits.Original;
            Span<int> used = UsacSlot(first, BlockRecord.MidSide, 512);
            for (int g = 0; g < first.Groups; g++)
            {
                for (int sfb = 0; sfb < maxSfbSte; sfb++)
                {
                    bool flag = bits.ReadBit();
                    usedBands += flag ? 1 : 0;
                    if (!used.IsEmpty)
                    {
                        used[(g * 64) + sfb] = flag ? 1 : 0;
                    }
                }
            }

            if (n is not null && totalBands > 0)
            {
                Field(n, "Mid/Side Used", start, bits.Original, NodeValue.Integer(usedBands, "bands", "band"), Explain.MsUsed, Topics.MidSide);
            }
        }
        else if (mask == 2)
        {
            usedBands = totalBands;
            Span<int> used = UsacSlot(first, BlockRecord.MidSide, 512);
            for (int g = 0; g < first.Groups && !used.IsEmpty; g++)
            {
                for (int sfb = 0; sfb < maxSfbSte; sfb++)
                {
                    used[(g * 64) + sfb] = 1;
                }
            }
        }
        else if (mask == 3)
        {
            usedBands = UsacComplexPrediction(ref bits, n, first, maxSfbSte);
        }

        if (mask != 3)
        {
            Array.Clear(_usacState!.AlphaPrevious);
        }

        if (_store is not null && first.Slot >= 0)
        {
            Span<int> record = _store.At(first.Slot);
            record[BlockRecord.MsMask] = mask;
            record[BlockRecord.UsacMaxSfbSte] = maxSfbSte;
        }

        if (_tally is not null)
        {
            _tally.MidSideMasks[mask]++;
            _tally.PairBands += totalBands;
            _tally.MidSideBands += mask == 3 ? 0 : usedBands;
            if (mask == 3)
            {
                _tally.ComplexPredictionBands += usedBands;
                _tally.ComplexPredictionAvailable += totalBands;
            }

            _recorder?.PairBands(mask == 3 ? 0 : usedBands, totalBands);
            if (mask == 3)
            {
                _recorder?.ComplexBands(usedBands, totalBands);
            }
        }

        return mask;
    }

    // The complex prediction data (Table 26): which bands (in pairs) are predicted, the direction, whether the imaginary part is coded, the time-differential flag and the
    // Huffman-coded alpha of each predicted band pair (the scalefactor codebook). Returns the predicted bands.
    private int UsacComplexPrediction(ref AacBits bits, Node? n, UsacIcs ics, int maxSfbSte)
    {
        Node? c = Scratch();
        int start = bits.Original;
        bool all = bits.ReadBit();
        Field(c, "HasComplexPredictionAll", start, start + 1, NodeValue.Boolean(all), Explain.UsacCplxPredAll, Topics.ComplexPrediction);
        int used = 0;
        Span<bool> flags = stackalloc bool[ics.Groups * 64];
        flags.Clear();
        if (!all)
        {
            for (int g = 0; g < ics.Groups; g++)
            {
                for (int sfb = 0; sfb < maxSfbSte; sfb += 2)
                {
                    bool use = bits.ReadBit();
                    flags[(g * 64) + sfb] = use;
                    if (sfb + 1 < maxSfbSte)
                    {
                        flags[(g * 64) + sfb + 1] = use;
                    }
                }
            }

            if (c is not null && maxSfbSte > 0)
            {
                Field(c, "Predicted Bands", start + 1, bits.Original, "flags per pair of bands", Explain.UsacCplxPredUsed, Topics.ComplexPrediction);
            }
        }
        else
        {
            for (int g = 0; g < ics.Groups; g++)
            {
                for (int sfb = 0; sfb < maxSfbSte; sfb++)
                {
                    flags[(g * 64) + sfb] = true;
                }
            }
        }

        for (int i = 0; i < flags.Length; i++)
        {
            used += flags[i] ? 1 : 0;
        }

        Span<int> usedFlags = UsacSlot(ics, BlockRecord.MidSide, 512);
        if (!usedFlags.IsEmpty)
        {
            for (int g = 0; g < ics.Groups; g++)
            {
                for (int sfb = 0; sfb < maxSfbSte; sfb++)
                {
                    usedFlags[(g * 64) + sfb] = flags[(g * 64) + sfb] ? 1 : 0;
                }
            }
        }

        int direction = bits.Original;
        bool predictFromSecond = bits.ReadBit();
        Field(c, "Prediction Direction", direction, direction + 1, predictFromSecond ? "1 (first channel from the second)" : "0 (second channel from the first)", Explain.UsacCplxPredDirection, Topics.ComplexPrediction);
        int at = bits.Original;
        bool complexCoef = bits.ReadBit();
        bool usePrevious = false;
        Field(c, "HasComplexCoefficients", at, at + 1, NodeValue.Boolean(complexCoef), Explain.UsacCplxCoef, Topics.ComplexPrediction);
        if (complexCoef && !_usacIndependent)
        {
            at = bits.Original;
            bool previous = bits.ReadBit();
            usePrevious = previous;
            Field(c, "UsesPreviousFrame", at, at + 1, NodeValue.Boolean(previous), Explain.UsacCplxUsePrevious, Topics.ComplexPrediction);
        }

        bool deltaTime = false;
        if (!_usacIndependent)
        {
            at = bits.Original;
            bool delta = bits.ReadBit();
            deltaTime = delta;
            Field(c, "HasTimeDifferentialCoding", at, at + 1, NodeValue.Boolean(delta), Explain.UsacCplxDelta, Topics.ComplexPrediction);
        }

        int alphaStart = bits.Original;
        int alphas = 0;
        Span<int> packed = UsacSlot(ics, BlockRecord.Codebooks, 512);
        int[] previousAlpha = _usacState!.AlphaPrevious;
        Span<int> alphaRe = stackalloc int[ics.Groups * 64];
        Span<int> alphaIm = stackalloc int[ics.Groups * 64];
        for (int g = 0; g < ics.Groups; g++)
        {
            for (int sfb = 0; sfb < maxSfbSte; sfb += 2)
            {
                int lastRe = 0;
                int lastIm = 0;
                if (deltaTime)
                {
                    lastRe = previousAlpha[sfb];
                    lastIm = previousAlpha[64 + sfb];
                }
                else if (sfb > 0)
                {
                    lastRe = alphaRe[(g * 64) + sfb - 1];
                    lastIm = alphaIm[(g * 64) + sfb - 1];
                }

                int re = 0;
                int im = 0;
                if (flags[(g * 64) + sfb])
                {
                    re = lastRe - (Codebooks.Scalefactor.Decode(ref bits) - 60);
                    alphas++;
                    if (complexCoef)
                    {
                        im = lastIm - (Codebooks.Scalefactor.Decode(ref bits) - 60);
                        alphas++;
                    }
                }

                alphaRe[(g * 64) + sfb] = re;
                alphaIm[(g * 64) + sfb] = im;
                if (sfb + 1 < maxSfbSte)
                {
                    alphaRe[(g * 64) + sfb + 1] = re;
                    alphaIm[(g * 64) + sfb + 1] = im;
                }

                previousAlpha[sfb] = re;
                previousAlpha[64 + sfb] = im;
            }

            for (int sfb = maxSfbSte; sfb < 64; sfb++)
            {
                previousAlpha[sfb] = 0;
                previousAlpha[64 + sfb] = 0;
            }
        }

        if (!packed.IsEmpty)
        {
            Span<int> imaginary = UsacSlot(ics, BlockRecord.UsacAlphaImaginary, 256);
            for (int g = 0; g < ics.Groups; g++)
            {
                for (int sfb = 0; sfb < 64; sfb++)
                {
                    packed[(g * 64) + sfb] = alphaRe[(g * 64) + sfb];
                    if ((sfb & 1) == 0)
                    {
                        imaginary[(g * 32) + (sfb >> 1)] = alphaIm[(g * 64) + sfb];
                    }
                }
            }
        }

        if (_store is not null && ics.Slot >= 0)
        {
            _store.At(ics.Slot)[BlockRecord.UsacStereo] |= (predictFromSecond ? BlockRecord.UsacFlagPredictionDirection : 0) | (complexCoef ? BlockRecord.UsacFlagComplexCoefficients : 0) | (usePrevious ? BlockRecord.UsacFlagPreviousFrame : 0) | (deltaTime ? BlockRecord.UsacFlagDeltaTime : 0);
        }

        if (c is not null && alphas > 0)
        {
            Field(c, "Prediction Coefficients", alphaStart, bits.Original, NodeValue.Integer(alphas, "values", "value"), Explain.UsacCplxAlpha, Topics.ComplexPrediction);
        }

        if (n is not null)
        {
            Close(n, c!, "Complex Prediction Data", start, bits.Original, NodeValue.Integer(used, "bands", "band"), Explain.UsacCplxData, Topics.ComplexPrediction);
        }

        return used;
    }

    // The stereo coding of a channel pair element: MPEG Surround 2-1-2 where it has stereoConfigIndex above 0, else by the pair's mid/side mask (complex prediction, mid/side or
    // left/right).
    private void UsacCountPair(UsacElementLayout layout)
    {
        byte code = layout.StereoConfigIndex > 0 ? CodingCategories.UsacMps212
            : _usacPairMask switch { 3 => CodingCategories.UsacComplexPrediction, 1 or 2 => CodingCategories.CodeMidSide, _ => CodingCategories.CodeLeftRight };
        CodingTally tally = _tally!;
        tally.Pairs++;
        tally.StereoCodings[code]++;
        _recorder?.Pair(code);
    }

    // ics_info (Table 28): the window sequence, the window shape, max_sfb and for eight short windows the grouping.
    private void UsacIcsInfo(ref AacBits bits, Node? parent, UsacIcs ics)
    {
        Node? n = Scratch();
        int start = bits.Original;
        ics.Sequence = (int)bits.Read(2);
        Field(n, "Window Sequence", start, start + 2, CodingCategories.WindowSequenceNames[ics.Sequence], Explain.UsacWindowSequence, Topics.Windows);
        int at = bits.Original;
        ics.Shape = bits.ReadBit() ? 1 : 0;
        Field(n, "Window Shape", at, at + 1, ics.Shape == 0 ? "sine" : "KBD", Explain.WindowShape, Topics.Windows);
        at = bits.Original;
        if (ics.IsShort)
        {
            ics.MaxSfb = (int)bits.Read(4);
            Field(n, "Max SFB", at, at + 4, NodeValue.Integer(ics.MaxSfb), Explain.MaxSfb, Topics.Windows);
            at = bits.Original;
            int grouping = (int)bits.Read(7);
            Field(n, "Scale Factor Grouping", at, at + 7, $"0x{grouping:X2}", Explain.ScaleFactorGrouping, Topics.Windows);
            ics.Groups = 0;
            int length = 1;
            for (int window = 1; window < 8; window++)
            {
                if ((grouping & (0x80 >> window)) != 0)
                {
                    length++;
                }
                else
                {
                    ics.GroupLength[ics.Groups++] = length;
                    length = 1;
                }
            }

            ics.GroupLength[ics.Groups++] = length;
            ics.SfbPerWindow = _setup.ShortBands;
            ics.Offsets = _setup.ShortOffsets;
        }
        else
        {
            ics.MaxSfb = (int)bits.Read(6);
            Field(n, "Max SFB", at, at + 6, NodeValue.Integer(ics.MaxSfb), Explain.MaxSfb, Topics.Windows);
            ics.Groups = 1;
            ics.GroupLength[0] = 1;
            ics.SfbPerWindow = _setup.LongBands;
            ics.Offsets = _setup.LongOffsets;
        }

        if (parent is not null)
        {
            Close(parent, n!, "ICS Info", start, bits.Original, null, Explain.IcsInfo, Topics.Windows);
        }

        if (ics.MaxSfb > ics.SfbPerWindow)
        {
            throw new BlockError("aac.usac-max-sfb-invalid", "has more scalefactor bands than its window has", null);
        }

        SetLines(ics);
    }

    private static void SetLines(UsacIcs ics) => ics.Lines = ics.MaxSfb == 0 ? 0 : ics.Offsets[ics.MaxSfb];

    private static void CopyIcs(UsacIcs from, UsacIcs to)
    {
        to.Sequence = from.Sequence;
        to.Shape = from.Shape;
        to.Groups = from.Groups;
        to.SfbPerWindow = from.SfbPerWindow;
        to.Offsets = from.Offsets;
        Array.Copy(from.GroupLength, to.GroupLength, 8);
        to.MaxSfb = from.MaxSfb;
    }

    // fd_channel_stream (Table 27): global_gain, the noise filling level, the window if the pair does not share one, time warping, the scalefactors, TNS, arith_reset_flag, the
    // arithmetic-coded spectrum and the forward aliasing cancellation data.
    private void UsacFdChannelStream(ref AacBits bits, Node? parent, UsacElementLayout layout, UsacIcs ics, int channel, int indexInElement, bool commonWindow, bool commonTw, int tnsPresent, int unused)
    {
        _ = unused;
        Node? n = Scratch();
        int start = bits.Original;
        UsacSetup usac = _setup.Usac!;
        try
        {
            int at = bits.Original;
            ics.GlobalGain = (int)bits.Read(8);
            Field(n, "Global Gain", at, at + 8, NodeValue.Integer(ics.GlobalGain), Explain.GlobalGain);
            ics.NoiseLevel = 0;
            ics.NoiseOffset = 0;
            ics.IsNoiseFilling = layout.NoiseFilling;
            if (layout.NoiseFilling)
            {
                at = bits.Original;
                ics.NoiseLevel = (int)bits.Read(UsacNoiseLevelBits);
                Field(n, "Noise Level", at, at + UsacNoiseLevelBits, NodeValue.Integer(ics.NoiseLevel), Explain.UsacNoiseLevel, Topics.NoiseFilling);
                ics.NoiseOffset = UsacInt(ref bits, n, "Noise Offset", UsacNoiseOffsetBits, Explain.UsacNoiseOffset, Topics.NoiseFilling);
            }

            if (!commonWindow)
            {
                UsacIcsInfo(ref bits, n, ics);
            }

            if (layout.TimeWarpedMdct && !commonTw)
            {
                UsacTimeWarpData(ref bits, n);
            }

            // scale_factor_data: one codeword for every band of max_sfb but the first (the global gain stands for it).
            int groups = ics.Groups;
            int bands = groups * ics.MaxSfb;
            int scaleStart = bits.Original;
            if (bits.IsSkeleton)
            {
                int length = Cut(ref bits, CutKind.ScaleFactors);
                if (n is not null && bands > 0)
                {
                    n.Add(_where.Bits("Scale Factors", scaleStart, scaleStart + length, NodeValue.Integer(bands, "bands", "band"), Explain.UsacScaleFactors, Topics.Scalefactors));
                }
            }
            else
            {
                Span<int> stored = UsacSlot(ics, BlockRecord.ScaleFactors, 512);
                int factor = ics.GlobalGain;
                if (!stored.IsEmpty && bands > 0)
                {
                    stored[0] = factor;
                }

                for (int band = 1; band < bands; band++)
                {
                    factor += Codebooks.Scalefactor.Decode(ref bits) - 60;
                    if (!stored.IsEmpty)
                    {
                        stored[((band / ics.MaxSfb) * 64) + (band % ics.MaxSfb)] = factor;
                    }
                }

                int length = bits.Original - scaleStart;
                _cuts.Add(new BlockCut(CutKind.ScaleFactors, scaleStart, length, -1));
                if (n is not null && bands > 0)
                {
                    n.Add(_where.Bits("Scale Factors", scaleStart, bits.Original, NodeValue.Integer(bands, "bands", "band"), Explain.UsacScaleFactors, Topics.Scalefactors));
                }
            }

            if (tnsPresent == 1)
            {
                UsacTnsData(ref bits, n, ics.IsShort, ics.SfbPerWindow, ics.Windows, ics, null);
            }

            ics.HasTns = tnsPresent != 0;
            bool arithReset = _usacIndependent;
            if (!_usacIndependent)
            {
                at = bits.Original;
                arithReset = bits.ReadBit();
                Field(n, "HasArithmeticReset", at, at + 1, NodeValue.Boolean(arithReset), Explain.UsacArithReset, Topics.ArithmeticCoding);
            }

            UsacSpectrum(ref bits, n, ics, channel, arithReset, usac);
            at = bits.Original;
            bool fac = bits.ReadBit();
            Field(n, "HasFacData", at, at + 1, NodeValue.Boolean(fac), Explain.UsacFacPresent, Topics.Fac);
            Span<int> facHeader = UsacSlot(ics, BlockRecord.LpdHeader, BlockRecord.Stride - BlockRecord.LpdHeader);
            if (!facHeader.IsEmpty)
            {
                facHeader[BlockRecord.FacPresent - BlockRecord.LpdHeader] = fac ? 1 : 0;
            }

            if (fac)
            {
                UsacFacData(ref bits, n, ics.IsShort ? usac.CoreFrameLength / 16 : usac.CoreFrameLength / 8, true, UsacSlot(ics, BlockRecord.FacGain, 129));
            }

            UsacStoreIcs(ics, indexInElement);
            if (commonWindow && _store is not null && ics.Slot >= 0)
            {
                _store.At(ics.Slot)[BlockRecord.Flags] |= BlockRecord.FlagCommonWindow;
            }

            if (_tally is not null)
            {
                UsacCountStream(ics, channel);
            }

            if (parent is not null)
            {
                Close(parent, n!, "FD Channel Stream", start, bits.Original, $"{CodingCategories.WindowSequenceNames[ics.Sequence].ToLowerInvariant()} window, max_sfb {ics.MaxSfb}", Explain.UsacFdChannelStream, Topics.Usac);
            }
        }
        catch (Exception e) when (n is not null && e is BlockError or BlockOverrun)
        {
            throw Fail(e, parent, n, "FD Channel Stream", start, bits, null, Explain.UsacFdChannelStream);
        }
    }

    // The arithmetic-coded spectrum of the channel stream, all its windows (ac_spectral_data). A skeleton cuts it.
    private void UsacSpectrum(ref AacBits bits, Node? n, UsacIcs ics, int channel, bool reset, UsacSetup usac)
    {
        int start = bits.Original;
        int length;
        if (bits.IsSkeleton)
        {
            length = Cut(ref bits, CutKind.Spectral);
        }
        else
        {
            int presentLength = ics.IsShort ? usac.CoreFrameLength / 8 : usac.CoreFrameLength;
            UsacArithmetic.State state = _usacState!.Arith[channel];
            UsacContext(channel, reset);
            UsacArithmetic.MapContext(state, presentLength, reset);
            long nonZero = 0;
            long escapes = 0;
            int last = 0;
            if (ics.Lines > 0)
            {
                Span<int> stored = UsacSlot(ics, BlockRecord.Spectrum, 1024);
                for (int window = 0; window < ics.Windows; window++)
                {
                    UsacArithmetic.Result result = UsacArithmetic.Decode(ref bits, state, ics.Lines / 2, presentLength / 2, stored.IsEmpty ? [] : stored.Slice(window * presentLength, presentLength));
                    nonZero += result.NonZero;
                    escapes += result.Escaped;
                    last = Math.Max(last, result.LastLine);
                }
            }
            else
            {
                for (int i = 0; i < presentLength / 2; i++)
                {
                    state.Present[i + 2] = 1;
                }
            }

            ics.NonZero = nonZero;
            ics.Escapes = escapes;
            ics.LastLine = last;
            length = bits.Original - start;
            _cuts.Add(new BlockCut(CutKind.Spectral, start, length, -1));
        }

        n?.Add(_where.Bits("Spectral Data", start, start + length, NodeValue.Integer(length, "bits"), Explain.UsacSpectralData, Topics.ArithmeticCoding));
    }

    // tw_data (Table 29): time warping is read, not applied.
    private void UsacTimeWarpData(ref AacBits bits, Node? n)
    {
        int start = bits.Original;
        bool present = bits.ReadBit();
        if (present)
        {
            bits.Skip(UsacTimeWarpNodes * 3);
        }

        Field(n, "Time Warping Data", start, bits.Original, present ? "present" : "absent", Explain.UsacTimeWarping, Topics.Usac);
        if (_tally is not null && present)
        {
            _tally.TimeWarped++;
        }
    }

    // tns_data of the FD core (ixheaacd_read_tns_u): per window up to n_filt filters, each with its band range, order, direction and coefficients.
    private void UsacTnsData(ref AacBits bits, Node? parent, bool isShort, int sfbPerWindow, int windows, UsacIcs target, UsacIcs? second)
    {
        int firstSlot = _store is not null ? target.Slot : -1;
        int secondSlot = _store is not null && second is not null ? second.Slot : -1;
        int start = bits.Original;
        int filterBits = isShort ? 1 : 2;
        int startBits = isShort ? 4 : 6;
        int orderBits = isShort ? 3 : 4;
        int filters = 0;
        for (int window = 0; window < windows; window++)
        {
            int count = (int)bits.Read(filterBits);
            if (count == 0)
            {
                continue;
            }

            int resolution = bits.ReadBit() ? 4 : 3;
            for (int f = 0; f < count; f++)
            {
                int length = (int)bits.Read(startBits);
                int order = (int)bits.Read(orderBits);
                filters++;
                int downward = 0;
                int compress = 0;
                int coefficientBits = 0;
                if (order != 0)
                {
                    downward = bits.ReadBit() ? 1 : 0;
                    compress = bits.ReadBit() ? 1 : 0;
                    coefficientBits = resolution - compress;
                }

                for (int slotIndex = 0; slotIndex < 2; slotIndex++)
                {
                    int slot = slotIndex == 0 ? firstSlot : secondSlot;
                    if (slot < 0)
                    {
                        continue;
                    }

                    Span<int> record = _store!.At(slot);
                    int at = BlockRecord.Tns + (record[BlockRecord.TnsFilters] * BlockRecord.TnsFilterInts);
                    if (record[BlockRecord.TnsFilters] < BlockRecord.TnsMaxFilters)
                    {
                        record[at] = window;
                        record[at + 1] = length;
                        record[at + 2] = order;
                        record[at + 3] = downward;
                        record[at + 4] = resolution;
                        record[at + 5] = compress;
                    }

                    record[BlockRecord.TnsFilters]++;
                }

                for (int i = 0; i < order; i++)
                {
                    int value = (int)bits.Read(coefficientBits);
                    for (int slotIndex = 0; slotIndex < 2; slotIndex++)
                    {
                        int slot = slotIndex == 0 ? firstSlot : secondSlot;
                        if (slot >= 0 && i < BlockRecord.TnsMaxCoefficients)
                        {
                            Span<int> record = _store!.At(slot);
                            int index = record[BlockRecord.TnsFilters] - 1;
                            if (index < BlockRecord.TnsMaxFilters)
                            {
                                record[BlockRecord.Tns + (index * BlockRecord.TnsFilterInts) + 6 + i] = value;
                            }
                        }
                    }
                }

            }
        }

        _ = sfbPerWindow;
        parent?.Add(_where.Bits("TNS Data", start, bits.Original, NodeValue.Integer(filters, "filters", "filter"), Explain.UsacTnsDataNode, Topics.Tns));
        if (_tally is not null)
        {
            _tally.TnsFilters += filters;
        }
    }

    // fac_data (Table 30) and the forward aliasing cancellation of the transitions between the cores: with withGain the 7-bit gain first, then blocks of 8 values by the
    // algebraic vector quantizer (ixheaacd_fac_decoding), each a unary-coded quantizer number, a codebook index of 4 * n bits and 8 extension values of nk bits.
    private void UsacFacData(ref AacBits bits, Node? parent, int length, bool withGain, Span<int> store = default)
    {
        int start = bits.Original;
        if (withGain)
        {
            int gain = (int)bits.Read(7);
            if (!store.IsEmpty)
            {
                store[0] = gain;
            }
        }

        UsacFacValues(ref bits, length, store.IsEmpty ? default : store.Slice(withGain ? 1 : 0));
        parent?.Add(_where.Bits("FAC Data", start, bits.Original, NodeValue.Integer(length, "values", "value"), Explain.UsacFacData, Topics.Fac));
    }

    private static void UsacFacValues(ref AacBits bits, int length, Span<int> values)
    {
        Span<int> kv = stackalloc int[8];
        Span<int> vector = stackalloc int[8];
        for (int i = 0; i < length; i += 8)
        {
            int qn = 0;
            while (bits.ReadBit())
            {
                qn++;
                if (qn > 64)
                {
                    throw new BlockError("aac.usac-fac-invalid", "has a forward aliasing cancellation quantizer beyond what the syntax allows", null);
                }
            }

            if (qn != 0)
            {
                qn++;
            }

            int nk = 0;
            int n = qn;
            if (qn > 4)
            {
                nk = (qn - 3) >> 1;
                n = qn - (nk * 2);
            }

            int index = (int)bits.Read(4 * n);
            for (int j = 0; j < 8; j++)
            {
                kv[j] = (int)bits.Read(nk);
            }

            if (!values.IsEmpty)
            {
                vector.Clear();
                UsacAvq.Decode(qn, index, kv, vector);
                vector.Slice(0, Math.Min(8, values.Length - i)).CopyTo(values.Slice(i));
            }
        }
    }

    private int UsacInt(ref AacBits bits, Node? n, string name, int count, string description, string? topic = null)
    {
        int at = bits.Original;
        int value = (int)bits.Read(count);
        Field(n, name, at, at + count, NodeValue.Integer(value), description, topic);
        return value;
    }

    private bool UsacFlag(ref AacBits bits, Node? n, string name, string description, string? topic = null)
    {
        int at = bits.Original;
        bool value = bits.ReadBit();
        Field(n, name, at, at + 1, NodeValue.Boolean(value), description, topic);
        return value;
    }

    // What a channel stream adds to the statistics and series.
    private void UsacCountStream(UsacIcs ics, int channel)
    {
        CodingTally tally = _tally!;
        tally.ChannelStreams++;
        tally.CoreModes[0]++;
        tally.WindowSequences[ics.Sequence]++;
        tally.WindowShapes[ics.Shape]++;
        if (ics.HasTns)
        {
            tally.Tns[ics.Sequence]++;
        }

        if (ics.NoiseLevel > 0)
        {
            tally.NoiseFilled++;
        }

        if (ics.IsShort)
        {
            tally.MaxSfbShort[ics.MaxSfb]++;
        }
        else
        {
            tally.MaxSfbLong[ics.MaxSfb]++;
        }

        tally.Bands += ics.Groups * ics.MaxSfb;
        tally.NonZero += ics.NonZero;
        tally.Escapes += ics.Escapes;
        tally.Gain(channel, ics.GlobalGain);
        _recorder?.Stream(ics.Sequence, ics.Lines, ics.LastLine, ics.NonZero, ics.Escapes);
        _recorder?.Tools(ics.Shape, ics.HasTns, false, false);
        _recorder?.UsacStream(0, ics.NoiseLevel > 0);
    }

    // Whether what is left of the unit is the payload of a fill element: at least four whole bytes of one value, fill_byte's '10100101' (ISO/IEC 23003-3 6.2.4 says they should be) or the
    // '10101001' libxaac writes (iusace_write_fill_ele), and the bits after the last whole one the start of another.
    private static bool IsFillToTheEnd(AacBits bits)
    {
        if (bits.OriginalEnd - bits.Original < 32)
        {
            return false;
        }

        int fillByte = (int)bits.Read(8);
        while (bits.OriginalEnd - bits.Original >= 8)
        {
            if (bits.Read(8) != fillByte)
            {
                return false;
            }
        }

        int rest = bits.OriginalEnd - bits.Original;
        return fillByte is 0xA5 or 0xA9 && (rest == 0 || bits.Read(rest) == fillByte >> (8 - rest));
    }

    private void UsacExtensionElement(ref AacBits bits, Node? parent, UsacElementLayout layout, int elementIndex, int start)
    {
        Node? n = Scratch();
        try
        {
            bool present = UsacFlag(ref bits, n, "IsPresent", Explain.UsacExtPresent);
            long length = 0;
            if (present)
            {
                bool defaultLength = UsacFlag(ref bits, n, "UsesDefaultLength", Explain.UsacExtUseDefaultLength);
                if (defaultLength)
                {
                    length = layout.DefaultLength;
                }
                else
                {
                    int at = bits.Original;
                    length = bits.Read(8);
                    if (length == 255)
                    {
                        length += (long)bits.Read(16) - 2;
                    }

                    Field(n, "Payload Length", at, bits.Original, NodeValue.Integer(length, "bytes", "byte"), Explain.UsacExtLength);
                }

                if (bits.Original + (length * 8) > bits.OriginalEnd)
                {
                    _isFillCut = layout.ExtensionType == 0 && !defaultLength && IsFillToTheEnd(bits);
                    throw new BlockError("aac.usac-extension-past-end", "holds a payload longer than the bytes left in its access unit", null);
                }

                if (layout.ExtensionType == 3 && elementIndex > 0)
                {
                    Soft("aac.usac-preroll-position", "an audio pre-roll element that is not the first element of the unit, where libxaac reads none", start, bits.Original, null);
                }

                if (length > 0)
                {
                    if (layout.Fragmented)
                    {
                        int at = bits.Original;
                        int fragment = (int)bits.Read(2);
                        Field(n, "Payload Fragmentation", at, at + 2, fragment switch { 0 => "0 (middle)", 1 => "1 (last)", 2 => "2 (first)", _ => "3 (whole)" }, Explain.UsacExtFragmentation);
                    }

                    UsacExtensionPayload(ref bits, n, layout, (int)length);
                }
            }

            _elements.Add(new ElementSpan(4, start, bits.Original, -1));
            if (_tally is not null)
            {
                _tally.Elements[4]++;
                _tally.UsacExtensions[UsacExtensionSlot(layout.ExtensionType)]++;
                _tally.UsacExtensionBytes[UsacExtensionSlot(layout.ExtensionType)] += length;
            }

            if (parent is not null)
            {
                Close(parent, n!, "EXT", start, bits.Original, $"{UsacExtensionName(layout.ExtensionType)} element{(present ? string.Empty : ", absent")}", Explain.UsacExtElement, Topics.Usac);
            }
        }
        catch (Exception e) when (n is not null && e is BlockError or BlockOverrun)
        {
            throw Fail(e, parent, n, "EXT", start, bits, null, Explain.UsacExtElement);
        }

        _ = elementIndex;
    }

    internal static string UsacExtensionName(long type) => type switch
    {
        0 => "fill",
        1 => "MPEG Surround",
        2 => "SAOC",
        3 => "audio pre-roll",
        4 => "DRC",
        >= 5 and <= 14 => "reserved for ISO/IEC 23008-3",
        15 => "media authenticity",
        >= 128 => "outside ISO scope",
        _ => "reserved for ISO",
    };

    // The statistic counts by the groups of Table 78 (Amd 2:2026): each defined type, 5 to 14, 15, 16 to 127 and 128 and up.
    internal const int UsacExtensionSlots = 9;

    internal static int UsacExtensionSlot(long type) => type switch
    {
        <= 4 => (int)type,
        <= 14 => 5,
        15 => 6,
        <= 127 => 7,
        _ => 8,
    };

    internal static string UsacExtensionSlotName(int slot) => slot switch
    {
        <= 4 => UsacExtensionName(slot),
        5 => UsacExtensionName(5),
        6 => UsacExtensionName(15),
        7 => UsacExtensionName(16),
        _ => UsacExtensionName(128),
    };

    // The payload of an extension element: read by length (its bytes are shown) except the audio pre-roll element, whose structure is walked, and the DRC element, whose uniDrcGain() is read.
    private void UsacExtensionPayload(ref AacBits bits, Node? n, UsacElementLayout layout, int length)
    {
        int start = bits.Original;
        bool shown = false;
        if (layout.ExtensionType == 3 && length > 0)
        {
            UsacAudioPreRoll(ref bits, n, length);
        }
        else if (layout.ExtensionType == 4 && !layout.Fragmented && layout.Drc is { IsComplete: true, GainCoefficients: { } coefficients })
        {
            shown = UsacUniDrcGain(ref bits, n, coefficients, layout.Drc, start, length);
        }

        bits.MoveTo(start + (length * 8));
        if (layout.ExtensionType != 3 && !shown)
        {
            n?.Add(_where.Bits("Payload", start, start + (length * 8), NodeValue.Integer(length, "bytes", "byte"), Explain.UsacExtPayload, Topics.Usac));
        }
    }

    // The uniDrcGain() of a DRC extension element (ISO/IEC 23003-4:2025 Table 55): the gain sequences of the coefficients that state them in the stream. A payload it cannot read is
    // shown as bytes with a finding, and what it holds beyond its gains is a finding too; the unit's other elements are read as before.
    private bool UsacUniDrcGain(ref AacBits bits, Node? n, DrcCoefficients coefficients, MpegDrcConfig config, int start, int length)
    {
        int end = start + (length * 8);
        UsacSetup usac = _setup.Usac!;
        int saved = bits.Narrow(end);
        try
        {
            DrcGainRead read = MpegDrcGain.Read(ref bits, coefficients, config.SampleRate ?? usac.SbrSampleRate, usac.OutputFrameLength);
            if (_tally is not null)
            {
                if (read.LowestEighths is { } lowest)
                {
                    _tally.DrcGainUnits++;
                    _recorder?.DrcGain(lowest);
                }

                _tally.DrcGainSequences += read.Sequences.Count;
            }

            if (end - bits.Original >= 8)
            {
                Soft("aac.drc-gain-trailing", $"a DRC payload with {Counts.Bits(end - bits.Original)} after its last gain sequence", start, end, "UniDrcGain");
            }

            if (n is not null)
            {
                var gain = new Node("UniDrcGain", 0, 0);
                for (int i = 0; i < read.Sequences.Count; i++)
                {
                    DrcGainSequenceRead sequence = read.Sequences[i];
                    NodeValue value = sequence.HasNodes
                        ? $"{Counts.Of(sequence.Nodes, "node", "nodes")}, lowest {sequence.LowestEighths / 8.0:0.###} dB"
                        : NodeValue.Decimal(sequence.LowestEighths / 8.0, 3, "dB");
                    gain.Add(_where.Bits("DrcGainSequence", sequence.Start, sequence.End, value, sequence.HasNodes ? Explain.DrcGainSequenceNodes : Explain.DrcGainSequenceSingle, Topics.MpegDrc));
                }

                Node node = _where.Bits("UniDrcGain", start, end, read.LowestEighths is { } lowest ? NodeValue.Decimal(lowest / 8.0, 3, "dB") : $"{Counts.Of(read.Sequences.Count, "sequence", "sequences")}", Explain.UniDrcGain, Topics.MpegDrc);
                foreach (Node child in gain.Children)
                {
                    node.Add(child);
                }

                n.Add(node);
            }

            return true;
        }
        catch (Exception e) when (e is BlockOverrun or InvalidDataException)
        {
            Soft("aac.drc-gain-unreadable", "a DRC payload whose gains cannot be read to their end", start, end, "Payload");
            return false;
        }
        finally
        {
            bits.Restore(saved);
        }
    }
}
