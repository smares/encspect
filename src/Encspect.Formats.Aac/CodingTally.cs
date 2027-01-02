using Encspect.Core;

namespace Encspect.Formats.Aac;

// The coding statistics of a stream's raw data blocks, counted while they are read, so nothing is
// kept per access unit: elements, window sequences and shapes, stereo coding, the tools each
// channel stream uses, the codebooks of its bands, max_sfb, global gain per channel, fill and data
// stream elements, SBR and PS. Channel streams are the individual_channel_streams of single
// channel, channel pair and LFE elements, counted once per access unit and channel, as MPEG
// statistics count granules per channel.
internal sealed class CodingTally
{
    public long Blocks { get; set; }

    public long DamagedBlocks { get; set; }

    public long[] Elements { get; } = new long[8];

    public long ChannelStreams { get; set; }

    // By window_sequence: only long, long start, eight short, long stop.
    public long[] WindowSequences { get; } = new long[4];

    // By window_shape: sine, KBD, and for the low delay codec its low-overlap window.
    public long[] WindowShapes { get; } = new long[3];

    // Channel streams with TNS data, by window sequence.
    public long[] Tns { get; } = new long[4];

    public long TnsFilters { get; set; }

    // What the FDK AAC encoder's rule asks of the channel streams (FdkEncoder): those of AAC-LC, outside LFE elements, whose window shape is or is not the one it writes, and those
    // of the elements whose every channel stream has the form it codes a silent element as.
    public long FdkShapedStreams { get; set; }

    public long OtherShapedStreams { get; set; }

    public long FdkSilentStreams { get; set; }

    public long Pulses { get; set; }

    public long GainControl { get; set; }

    // AAC Main prediction: channel streams with predictor data, and those that reset a group.
    public long Prediction { get; set; }

    public long PredictorResets { get; set; }

    // The bands of the channel streams with predictor data that use prediction, of those up to min(max_sfb, PRED_SFB_MAX) (ISO/IEC 13818-7 Table 62).
    public long PredictionBands { get; set; }

    public long PredictionBandsAvailable { get; set; }

    // AAC LTP: channel streams with ltp_data_present, and the bands of those that use it, of those up to min(max_sfb, 40).
    public long LongTermPrediction { get; set; }

    public long LongTermPredictionBands { get; set; }

    public long LongTermPredictionBandsAvailable { get; set; }

    // The lags of long-term prediction that are known (a lag that ER AAC LD repeats from a lost block is not).
    public int LtpLagMin { get; set; } = int.MaxValue;

    public int LtpLagMax { get; set; } = -1;

    // Scalefactor bands coded (window groups times max_sfb), per codebook.
    public long[] Codebooks { get; } = new long[32];

    public long Bands { get; set; }

    // The quantized values of the spectral data that are nonzero, and those coded with an escape sequence (codebook 11).
    public long NonZero { get; set; }

    public long Escapes { get; set; }

    public long NoiseStreams { get; set; }

    public long NoiseBands { get; set; }

    // Raw data blocks that hold a coupling channel element, a broken one where it does so before it breaks off.
    public long CouplingBlocks { get; set; }

    // max_sfb of long and of eight short windows.
    public long[] MaxSfbLong { get; } = new long[64];

    public long[] MaxSfbShort { get; } = new long[16];

    // Channel pair elements: with a common window, by ms_mask_present, and their bands.
    public long Pairs { get; set; }

    public long CommonWindow { get; set; }

    public long[] MidSideMasks { get; } = new long[4];

    // The bands of common window pairs, those coded as mid/side (not intensity stereo bands), and
    // the intensity stereo bands of the second channel, of which those out of phase; ChannelBands
    // counts the bands of the second channel of every pair, which the intensity stereo bands are shares of.
    public long PairBands { get; set; }

    public long ChannelBands { get; set; }

    public long MidSideBands { get; set; }

    public long IntensityPairs { get; set; }

    // Channel pairs by stereo coding (CodingCategories.StereoCodings), whether or not they have a common window.
    public long[] StereoCodings { get; } = new long[5];

    // Whether "Stereo Coding" counts a pair coded together: mid/side, intensity stereo, both, or USAC's complex prediction or MPEG Surround with a residual. Reserved is none of them.
    public bool CodesTogether =>
        StereoCodings[CodingCategories.CodeMidSide] + StereoCodings[CodingCategories.CodeIntensity] + StereoCodings[CodingCategories.CodeMidSideAndIntensity] > 0;

    public long IntensityBands { get; set; }

    public long IntensityOutOfPhase { get; set; }

    // global_gain per channel, in the order of the elements; -1 before the first.
    public List<int> MinimumGain { get; } = [];

    public List<int> MaximumGain { get; } = [];

    // USAC (ISO/IEC 23003-3): the access units with usacIndependencyFlag set, the channel streams by core (FD, LPD) and the LPD frames by lpd_mode, the bands of the pairs that
    // complex prediction covers, the channel streams with noise filling and with time warping, and the extension elements by type with their payload bytes.
    public long IndependentUnits { get; set; }

    // The access units that carry an audio pre-roll element, and the access units of those elements.
    public long PreRollUnits { get; set; }

    public long PreRollFrames { get; set; }

    // The access units whose DRC payload states a gain, and the gain sequences those payloads hold (MPEG-D DRC, ISO/IEC 23003-4:2025).
    public long DrcGainUnits { get; set; }

    public long DrcGainSequences { get; set; }

    // The last uniDrcConfig() and loudnessInfoSet() an EXT_UNI_DRC payload of an AAC stream held.
    public MpegDrcConfig? UniDrcConfig { get; set; }

    public LoudnessInfoSet? UniDrcLoudness { get; set; }

    public long[] CoreModes { get; } = new long[2];

    public long[] LpdModes { get; } = new long[26];

    // The LPD channel streams' per frame values: the ACELP core modes of those with an ACELP frame, the LPC filters by quantizer mode, and the TCX frames' global gain and noise factor and
    // the ACELP subframes' lags (in quarters of a sample) as a count, sum and range.
    public long[] AcelpCoreModes { get; } = new long[8];

    public long[] LpcQuantizerModes { get; } = new long[5];

    public long TcxFrames { get; set; }

    public long TcxGainSum { get; set; }

    public int TcxGainMin { get; set; } = int.MaxValue;

    public int TcxGainMax { get; set; } = -1;

    public long TcxNoiseSum { get; set; }

    public int TcxNoiseMin { get; set; } = int.MaxValue;

    public int TcxNoiseMax { get; set; } = -1;

    public long AcelpSubframes { get; set; }

    public long AcelpLagSum { get; set; }

    public int AcelpLagMin { get; set; } = int.MaxValue;

    public int AcelpLagMax { get; set; } = -1;

    internal void Lpd(in LpdFigures figures)
    {
        for (int i = 0; i < LpcQuantizerModes.Length; i++)
        {
            LpcQuantizerModes[i] += figures.Lpc(i);
        }

        if (figures.TcxFrames > 0)
        {
            TcxFrames += figures.TcxFrames;
            TcxGainSum += figures.GainSum;
            TcxGainMin = Math.Min(TcxGainMin, figures.GainMin);
            TcxGainMax = Math.Max(TcxGainMax, figures.GainMax);
            TcxNoiseSum += figures.NoiseSum;
            TcxNoiseMin = Math.Min(TcxNoiseMin, figures.NoiseMin);
            TcxNoiseMax = Math.Max(TcxNoiseMax, figures.NoiseMax);
        }

        if (figures.Subframes > 0)
        {
            AcelpCoreModes[figures.AcelpMode]++;
            AcelpSubframes += figures.Subframes;
            AcelpLagSum += figures.LagSum;
            AcelpLagMin = Math.Min(AcelpLagMin, figures.LagMin);
            AcelpLagMax = Math.Max(AcelpLagMax, figures.LagMax);
        }
    }

    public long ComplexPredictionBands { get; set; }

    public long ComplexPredictionAvailable { get; set; }

    // The SBR channels of USAC by frame class (the four of the grid and a predictive vector coding frame), by the envelopes they hold, the channel streams of frames that use the
    // harmonic transposer, and the envelopes with inter-TES shaping of the envelopes read.
    public long[] UsacSbrFrameClasses { get; } = new long[5];

    public long[] UsacSbrEnvelopes { get; } = new long[9];

    public long UsacSbrFrames { get; set; }

    public long UsacHarmonicFrames { get; set; }

    public long UsacHarmonicAvailable { get; set; }

    public long UsacPvcFrames { get; set; }

    // The highest pitch in bins that a harmonic frame states.
    public long UsacPitchHighest { get; set; }

    // The frames with a harmonic channel of either channel of a pair, which the series counts too.
    public long UsacPitchFrames { get; set; }

    public long UsacInterTes { get; set; }

    public long UsacInterTesEnvelopes { get; set; }

    public void UsacSbr(ReadOnlySpan<int> figures, int channels)
    {
        UsacSbrFrames++;
        SbrChoices(figures);
        // A PVC frame's envelopes are predicted, not coded across time or frequency.
        SbrEnvelopesRead += figures[Sbr.FigureUsacPvc] == 0 ? figures[Sbr.FigureUsacEnvelopes] : 0;
        for (int c = 0; c < channels; c++)
        {
            UsacSbrFrameClasses[figures[Sbr.FigureFrameClass + (2 * c)]]++;
            UsacSbrEnvelopes[Math.Min(figures[Sbr.FigureEnvelopes + (2 * c)], 8)]++;
        }

        if (figures[Sbr.FigureUsacHarmonic] >= 0)
        {
            UsacHarmonicAvailable++;
            UsacHarmonicFrames += figures[Sbr.FigureUsacHarmonic] == 0 ? 1 : 0;
        }

        UsacPvcFrames += figures[Sbr.FigureUsacPvc];
        UsacPitchHighest = Math.Max(UsacPitchHighest, figures[Sbr.FigureUsacPitch]);
        UsacPitchFrames += figures[Sbr.FigureUsacPitch] >= 0 ? 1 : 0;
        UsacInterTes += figures[Sbr.FigureUsacInterTes];
        UsacInterTesEnvelopes += figures[Sbr.FigureUsacEnvelopes];
    }

    // MPEG Surround 2-1-2 frames, their parameter sets by count (1 to 8), the frames with phase differences and with temporal shaping.
    public long UsacMpsFrames { get; set; }

    public long[] UsacMpsParameterSets { get; } = new long[9];

    public long UsacMpsPhase { get; set; }

    public long UsacMpsShaping { get; set; }

    // Low-delay MPEG Surround (ER AAC ELD): the access units with a payload of it and with a frame read, the frames, their parameter sets and those that are independent.
    public long LdMpsPayloadBlocks { get; set; }

    public long LdMpsBlocks { get; set; }

    public long LdMpsFrames { get; set; }

    public long[] LdMpsParameterSets { get; } = new long[9];

    public long LdMpsIndependent { get; set; }

    public void LdMpsFrame(ReadOnlySpan<int> figures, bool independent)
    {
        LdMpsFrames++;
        LdMpsParameterSets[Math.Min(figures[UsacMps.FigureParameterSets], 8)]++;
        LdMpsIndependent += independent ? 1 : 0;
    }

    public void UsacMpsFrame(ReadOnlySpan<int> figures)
    {
        UsacMpsFrames++;
        UsacMpsParameterSets[Math.Min(figures[UsacMps.FigureParameterSets], 8)]++;
        UsacMpsPhase += figures[UsacMps.FigurePhase];
        UsacMpsShaping += figures[UsacMps.FigureTemporalShaping] != 0 ? 1 : 0;
    }

    public long NoiseFilled { get; set; }

    public long TimeWarped { get; set; }

    public long[] UsacExtensions { get; } = new long[BlockReader.UsacExtensionSlots];

    public long[] UsacExtensionBytes { get; } = new long[BlockReader.UsacExtensionSlots];

    public long FillBytes { get; set; }

    // Extension payloads by extension_type, and their bytes.
    public long[] Extensions { get; } = new long[16];

    public long[] ExtensionBytes { get; } = new long[16];

    public long InvalidFillData { get; set; }

    public long DataStreamBytes { get; set; }

    public long AncillaryElements { get; set; }

    public long AncillaryBytes { get; set; }

    public long DynamicRangeBands { get; set; }

    // dynamic_range_info (ISO/IEC 14496-3 4.4.2.7): the raw data blocks that carry it, and the payloads by prog_ref_level (0 to 127) where they state one.
    public long DynamicRangeBlocks { get; set; }

    // Allocated on the first count, as most streams state none and a file can hold RawAacParser.MaxStreams streams.
    private long[]? _programReferenceLevels;

    public long[] ProgramReferenceLevels => _programReferenceLevels ?? [];

    // A frame with a checksum is read between BeginCheckedFrame and EndCheckedFrame: where the checksum fails, what it states is counted in the tree but is no claim of the
    // stream (docs/design/stated-gain.md).
    private bool _isCheckedFrame;
    private List<int>? _frameLevels;
    private long[]? _failedProgramReferenceLevels;
    private LoudnessInfoSet? _loudnessBeforeFrame;
    private LoudnessInfoSet? _statedLoudness;
    private bool _hasFailedLoudness;

    public void CountProgramReferenceLevel(int level)
    {
        (_programReferenceLevels ??= new long[128])[level]++;
        if (_isCheckedFrame)
        {
            (_frameLevels ??= []).Add(level);
        }
    }

    public void BeginCheckedFrame()
    {
        _isCheckedFrame = true;
        _frameLevels?.Clear();
        _loudnessBeforeFrame = UniDrcLoudness;
    }

    public void EndCheckedFrame(bool failed)
    {
        _isCheckedFrame = false;
        // Of the loudnessInfoSets, the first read in a frame that passes is the one shown and stated; while there is none, the tree shows a failed frame's.
        bool hasSet = !ReferenceEquals(UniDrcLoudness, _loudnessBeforeFrame);
        if (_statedLoudness is not null)
        {
            UniDrcLoudness = _statedLoudness;
        }
        else if (hasSet && !failed)
        {
            _statedLoudness = UniDrcLoudness;
        }
        else if (hasSet)
        {
            _hasFailedLoudness = true;
        }

        if (!failed)
        {
            return;
        }

        foreach (int level in _frameLevels ?? [])
        {
            (_failedProgramReferenceLevels ??= new long[128])[level]++;
        }
    }

    public bool IsProgramReferenceLevelStated(int level) => _programReferenceLevels is { } counts && counts[level] > (_failedProgramReferenceLevels?[level] ?? 0);

    // The loudnessInfoSet shown was read from a frame whose checksum fails, and no other was read.
    public bool IsUniDrcLoudnessFailed => _hasFailedLoudness && _statedLoudness is null;

    // MPEG4_ancillary_data (Table 4.12): the data stream elements read as it, the blocks whose compression_value is on, and the elements by compression_value, drc_presentation_mode,
    // dolby_surround_mode and the mix level index (Table 4.136) of each level that is on.
    public long AncillaryDataElements { get; set; }

    public long CompressionBlocks { get; set; }

    private long[]? _compressionValues;

    public long[] CompressionValues => _compressionValues ?? [];

    public void CountCompressionValue(int value) => (_compressionValues ??= new long[256])[value]++;

    public long[] DrcPresentationModes { get; } = new long[4];

    // The first drc_presentation_mode 1 of the stream, and whether any block states a compression_value (dynamic_range_info is DynamicRangeBlocks): the finding that mode 1 lacks one of
    // them is the stream's, since a sent value stays in force until it is sent again (ETSI TS 101 154 C.5.2.8).
    public Node? PresentationModeOne { get; set; }

    public bool CompressionValueSeen { get; set; }

    public long[] CenterMixLevels { get; } = new long[8];

    public long[] SurroundMixLevels { get; } = new long[8];

    // Access units with SBR data, with the parametric stereo extension, and SBR headers.
    public long SbrBlocks { get; set; }

    public long PsBlocks { get; set; }

    // Whether any SBR data carries EXTENSION_ID_ESBR, the MPEG-4 SBR Enhancements (ISO/IEC 14496-3 Annex 8.A), which the decoder does not apply.
    public bool HasSbrEnhancements { get; set; }

    // The SBR payloads read to their end by the frame class and the envelope count of each channel, and the parametric stereo data by its envelope count (none to four) and its bands
    // (CodingCategories.PsBands).
    public long[] SbrFrameClasses { get; } = new long[5];

    public long[] SbrEnvelopeCounts { get; } = new long[6];

    public long[] PsEnvelopeCounts { get; } = new long[5];

    public long[] PsBandCounts { get; } = new long[4];

    // By the mixing procedure (Ra, Rb) and by whether the extension carries IPD and OPD, of the same blocks.
    public long[] PsMixingCounts { get; } = new long[2];

    public long[] PsPhaseCounts { get; } = new long[2];

    // The indexes of the inter-channel and overall phase differences over their parameter bands, counted once per unit (access unit, ADTS frame or ADIF block) as its series column holds them: those of the
    // last envelope of the last raw data block of the unit that carries phase differences.
    public long[] PsIpdCounts { get; } = new long[8];

    public long[] PsOpdCounts { get; } = new long[8];

    private readonly byte[] _unitIpd = new byte[PsPhaseIndices.MaxBands];
    private readonly byte[] _unitOpd = new byte[PsPhaseIndices.MaxBands];
    private int _unitPhaseCount;

    // The indexes of a raw data block; a later block of the unit replaces them.
    public void PsPhases(PsPhaseIndices phases)
    {
        _unitPhaseCount = phases.Count;
        Array.Copy(phases.Ipd, _unitIpd, phases.Count);
        Array.Copy(phases.Opd, _unitOpd, phases.Count);
    }

    // Ends the unit: its recorded indexes are counted.
    public void EndUnit()
    {
        for (int i = 0; i < _unitPhaseCount; i++)
        {
            PsIpdCounts[_unitIpd[i]]++;
            PsOpdCounts[_unitOpd[i]]++;
        }

        _unitPhaseCount = 0;
        if (_unitSbrBits > 0)
        {
            int size = Sbr.WholeBytes(_unitSbrBits);
            SbrSizes[size] = SbrSizes.GetValueOrDefault(size) + 1;
            SbrBits += _unitSbrBits;
            _unitSbrBits = 0;
        }
    }

    // Made on first use: a file can hold hundreds of streams without SBR.
    private long[]? _sbrCoupling;
    private long[]? _sbrInverseFiltering;
    private SortedDictionary<int, long>? _sbrSizes;

    // The channel pairs' payloads by bs_coupling (coupled, uncoupled), the envelopes of the payloads read and those of them coded across time, the noise floor bands by inverse filtering
    // mode, the bits of the SBR extension payloads, and the units that carry any by the bytes they hold, rounded to the nearest.
    public long[] SbrCoupling => _sbrCoupling ??= new long[2];

    public long SbrEnvelopesRead { get; private set; }

    public long SbrEnvelopesTimeCoded { get; private set; }

    public long[] SbrInverseFiltering => _sbrInverseFiltering ??= new long[4];

    public long SbrBits { get; private set; }

    public SortedDictionary<int, long> SbrSizes => _sbrSizes ??= [];

    private int _unitSbrBits;

    public void SbrSize(int bits)
    {
        _unitSbrBits += bits;
    }

    // What MPEG-4's and USAC's SBR data both state: the pair's coupling, the envelopes coded across time and the noise floor bands by inverse filtering mode.
    private void SbrChoices(ReadOnlySpan<int> figures)
    {
        SbrEnvelopesTimeCoded += figures[Sbr.FigureTimeCoded];
        if (figures[Sbr.FigureCoupling] >= 0)
        {
            SbrCoupling[figures[Sbr.FigureCoupling] == 1 ? 0 : 1]++;
        }

        for (int mode = 0; mode < 4; mode++)
        {
            SbrInverseFiltering[mode] += figures[Sbr.FigureInverseFiltering + mode];
        }
    }

    // The figures Sbr.ReadData states of a payload.
    public void SbrFigures(ReadOnlySpan<int> figures)
    {
        for (int c = 0; c < 2; c++)
        {
            if (figures[Sbr.FigureFrameClass + (2 * c)] >= 0)
            {
                SbrFrameClasses[figures[Sbr.FigureFrameClass + (2 * c)]]++;
                SbrEnvelopeCounts[figures[Sbr.FigureEnvelopes + (2 * c)]]++;
                SbrEnvelopesRead += figures[Sbr.FigureEnvelopes + (2 * c)];
            }
        }

        SbrChoices(figures);
        if (figures[Sbr.FigurePsEnvelopes] >= 0)
        {
            PsEnvelopeCounts[figures[Sbr.FigurePsEnvelopes]]++;
            PsBandCounts[PsBandClass(figures)]++;
            PsMixingCounts[figures[Sbr.FigurePsMixing]]++;
            PsPhaseCounts[figures[Sbr.FigurePsPhase]]++;
        }
    }

    // The category of CodingCategories.PsBands: none where neither parameter is enabled, else 10, 20 or 34 bands by the finer of the two modes (mode 0, 1 or 2).
    public static int PsBandClass(ReadOnlySpan<int> figures) => Math.Max(figures[Sbr.FigurePsIidMode], figures[Sbr.FigurePsIccMode]) + 1;

    // What SBR and PS are inferred from where the configuration does not signal them (see
    // BlockLog.AddEvidence): the blocks read to their end that are not in a damaged frame, those among
    // them with an SBR payload that was read in full, and with the parametric stereo extension.
    public long EvidenceBlocks { get; set; }

    public long SbrEvidenceBlocks { get; set; }

    public long PsEvidenceBlocks { get; set; }

    public int FirstSbrEvidenceBlock { get; set; } = -1;

    // Whether the first block read to its end (not in a damaged frame) holds an SBR payload after a channel element: implicit SBR is decided there, as ffmpeg 6.1.1 does
    // (it takes implicit SBR where the stream starts with it; sbr-in-first-block-only.aac and sbr-in-all-but-first-block.aac hold it), and the decoder (DecodeFeed.FindImplicitSbr) decides on the same block.
    // The PS extension is not decided there: ISO/IEC 14496-3 1.6.6.3 has the decoder of a single channel with SBR apply PS from whatever block its data starts in.
    public bool FirstBlockHasSbr { get; set; }

    // The first later block that disagrees with the first one about SBR, or -1.
    public int FirstDisagreeingBlock { get; set; } = -1;

    public bool IsSbrEvident => EvidenceBlocks > 0 && FirstBlockHasSbr;

    public bool IsPsEvident => PsEvidenceBlocks > 0;

    // Whether most blocks disagree with the first one about SBR: it is missing from most later blocks, or present in most where the first had none.
    public bool IsSbrInconsistent => EvidenceBlocks > 1 && (FirstBlockHasSbr ? SbrEvidenceBlocks * 2 < EvidenceBlocks : SbrEvidenceBlocks * 2 > EvidenceBlocks);

    public int FirstSbrBlock { get; set; } = -1;

    public int FirstPsBlock { get; set; } = -1;

    public long SbrHeaders { get; set; }

    public SbrHeader? FirstHeader { get; set; }

    public bool SbrHeaderChanged { get; set; }

    // SBR payloads read in full, and those of plain data; headers that FAAC 2.x's layout fits, and
    // whether every header after the first of its element came a multiple of FaacSbr.HeaderPeriod
    // access units after the one before (see FaacSbr).
    public long SbrPayloads { get; set; }

    public long SbrPlainPayloads { get; set; }

    public long SbrPlainHeaders { get; set; }

    public bool SbrHeadersOnPeriod { get; set; } = true;

    public long SbrUnread { get; set; }

    // The decoder's decision for each SBR payload of the channels the stream outputs: applied, lost, withheld (SbrRecord.Decision; a payload before the first header counts as withheld).
    public long[] SbrDecisions { get; } = new long[3];

    // The blocks with a payload the decoder loses (SbrRecord.DecisionLost), when it decodes the stream with SBR.
    public long SbrLostBlocks { get; set; }

    // The SBR payloads with a CRC whose data was read in full, and those whose CRC differs from the one computed.
    public long SbrCrcChecked { get; set; }

    public long SbrCrcFailed { get; set; }

    // Access units whose channel elements differ from what the channel configuration defines.
    public long Mismatched { get; set; }

    // Printable text in fill and data stream payloads: the first, its access unit and how often.
    public string? FirstText { get; set; }

    public int FirstTextBlock { get; set; } = -1;

    public long Texts { get; set; }

    // The channels whose global gain is counted, as the bound BlockLog keeps for a block; past them,
    // a crafted block of many single channel elements would add a statistics node per element.
    public const int MaxGainChannels = 48;

    public void Gain(int channel, int gain)
    {
        if (channel >= MaxGainChannels)
        {
            return;
        }

        while (MinimumGain.Count <= channel)
        {
            MinimumGain.Add(int.MaxValue);
            MaximumGain.Add(int.MinValue);
        }

        MinimumGain[channel] = Math.Min(MinimumGain[channel], gain);
        MaximumGain[channel] = Math.Max(MaximumGain[channel], gain);
    }
}
