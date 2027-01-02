using System.Runtime.InteropServices;
using Encspect.Core;

namespace Encspect.Formats.Aac;

// The categories of the coding series, shared by the series and the statistics nodes they are anchored to, so a category has
// one name and one description in the tree and in the graph.
internal static class CodingCategories
{
    // By window_sequence (ISO/IEC 14496-3 4.5.2): only long, long start, eight short, long stop.
    public static readonly string[] WindowSequenceNames = ["Only Long", "Long Start", "Eight Short", "Long Stop"];

    public static readonly Category[] WindowSequences =
    [
        new(WindowSequenceNames[0], Explain.WindowOnlyLong) { Topic = Topics.Windows },
        new(WindowSequenceNames[1], Explain.WindowLongStart) { Topic = Topics.Windows },
        new(WindowSequenceNames[2], Explain.WindowEightShort) { Topic = Topics.Windows },
        new(WindowSequenceNames[3], Explain.WindowLongStop) { Topic = Topics.Windows },
    ];

    // By window sequence: the size of the transform. Long, start and stop windows are counted together, as EncSpot counts
    // MPEG audio's block types.
    public static readonly byte[] SizeOfWindow = [0, 0, 1, 0];

    public static readonly Category[] Sizes =
    [
        new("Long, start and stop", Explain.SizeLong) { Topic = Topics.Windows },
        new("Short", Explain.SizeShort) { Topic = Topics.Windows },
    ];

    // The codes of the "Stereo Coding" series. The first four are MPEG audio's stereo codings in the order of its charts' colors.
    public const byte CodeLeftRight = 0;
    public const byte CodeMidSide = 1;
    public const byte CodeIntensity = 2;
    public const byte CodeMidSideAndIntensity = 3;
    public const byte CodeReserved = 4;

    // The codes of USAC's "Stereo Coding" series, which has no intensity stereo: left/right and mid/side as above, then complex prediction and MPEG Surround 2-1-2.
    public const byte UsacComplexPrediction = 2;
    public const byte UsacMps212 = 3;

    // The one code of an ER AAC ELD stream with low-delay MPEG Surround, whose core is mono and has no channel pair: an access unit with a frame.
    public const byte LdMps212 = 0;

    public static readonly Category[] LdMpsStereoCodings = [new("MPEG Surround 2-1-2", Explain.CodingLdMps212) { Topic = Topics.Mps212 }];

    public static readonly Category[] LdMpsIndependent =
    [
        new("Independent", Explain.FlagLdMpsIndependent) { Topic = Topics.Mps212 },
        new("Dependent", Explain.FlagLdMpsDependent) { Topic = Topics.Mps212 },
    ];

    public static readonly Category[] WindowShapes =
    [
        new("Sine", Explain.ShapeSine) { Topic = Topics.Windows },
        new("KBD", Explain.ShapeKbd) { Topic = Topics.Windows },
    ];

    // The low delay codec's window_shape 1 is its low-overlap window, not the Kaiser-Bessel derived one (ISO/IEC 14496-3 4.6.17.2.3): its own category, in the series of its streams only.
    public static readonly Category[] WindowShapesLowDelay =
    [
        new("Sine", Explain.ShapeSine) { Topic = Topics.Windows },
        new("KBD", Explain.ShapeKbd) { Topic = Topics.Windows },
        new("Low overlap", Explain.ShapeLowOverlap) { Topic = Topics.Windows },
    ];

    public static readonly Category[] WithTns =
    [
        new("With TNS", Explain.FlagWithTns) { Topic = Topics.Tns },
        new("Without TNS", Explain.FlagWithoutTns) { Topic = Topics.Tns },
    ];

    public static readonly Category[] WithPrediction =
    [
        new("With prediction", Explain.FlagWithPrediction) { Topic = Topics.Prediction },
        new("Without prediction", Explain.FlagWithoutPrediction) { Topic = Topics.Prediction },
    ];

    public static readonly Category[] WithLtp =
    [
        new("With long-term prediction", Explain.FlagWithLtp) { Topic = Topics.LongTermPrediction },
        new("Without long-term prediction", Explain.FlagWithoutLtp) { Topic = Topics.LongTermPrediction },
    ];

    public static readonly Category[] WithPulses =
    [
        new("With pulse data", Explain.FlagWithPulses) { Topic = Topics.PulseData },
        new("Without pulse data", Explain.FlagWithoutPulses) { Topic = Topics.PulseData },
    ];

    // The codes of "Coupling Switching": how a coupling channel element is added (ind_sw_cce_flag and cc_domain).
    public static readonly Category[] CouplingSwitching =
    [
        new("Independently switched", Explain.CouplingIndependent) { Topic = Topics.Coupling },
        new("Dependently switched, before TNS", Explain.CouplingBeforeTns) { Topic = Topics.Coupling },
        new("Dependently switched, after TNS", Explain.CouplingAfterTns) { Topic = Topics.Coupling },
    ];

    public static readonly Category[] WithNoise =
    [
        new("With noise substitution", Explain.FlagWithNoise) { Topic = Topics.Pns },
        new("Without noise substitution", Explain.FlagWithoutNoise) { Topic = Topics.Pns },
    ];

    public static readonly Category[] WithSbr =
    [
        new("With SBR", Explain.FlagWithSbr) { Topic = Topics.Sbr },
        new("Without SBR", Explain.FlagWithoutSbr) { Topic = Topics.Sbr },
    ];

    public static readonly Category[] WithParametricStereo =
    [
        new("With parametric stereo", Explain.FlagWithPs) { Topic = Topics.ParametricStereo },
        new("Without parametric stereo", Explain.FlagWithoutPs) { Topic = Topics.ParametricStereo },
    ];

    // Low delay SBR has two frame classes (Table 4.196).
    public static readonly Category[] SbrFrameClassesLowDelay =
    [
        new("FIXFIX", Explain.SbrFrameClassFixFix) { Topic = Topics.Sbr },
        new("LD_TRAN", Explain.SbrFrameClassLdTran) { Topic = Topics.Sbr },
    ];

    public static readonly Category[] SbrFrameClasses =
    [
        new("FIXFIX", Explain.SbrFrameClassFixFix) { Topic = Topics.Sbr },
        new("FIXVAR", Explain.SbrFrameClassFixVar) { Topic = Topics.Sbr },
        new("VARFIX", Explain.SbrFrameClassVarFix) { Topic = Topics.Sbr },
        new("VARVAR", Explain.SbrFrameClassVarVar) { Topic = Topics.Sbr },
    ];

    public static readonly Category[] SbrEnvelopes = EnvelopeCategories(1, 5, Explain.SbrEnvelopeCount, Topics.Sbr);

    public static readonly Category[] SbrCoupling =
    [
        new("Coupled", Explain.SbrCoupled) { Topic = Topics.Sbr },
        new("Uncoupled", Explain.SbrUncoupled) { Topic = Topics.Sbr },
    ];

    public static readonly Category[] SbrInverseFiltering =
    [
        new("Inverse filtering mode 0", Explain.SbrInverseFilteringMode) { Topic = Topics.Sbr },
        new("Inverse filtering mode 1", Explain.SbrInverseFilteringMode) { Topic = Topics.Sbr },
        new("Inverse filtering mode 2", Explain.SbrInverseFilteringMode) { Topic = Topics.Sbr },
        new("Inverse filtering mode 3", Explain.SbrInverseFilteringMode) { Topic = Topics.Sbr },
    ];

    // The decoder's decision for each SBR payload (SbrRecord.Decision), under the name and the order of mp3PRO's counterpart.
    public static readonly Category[] SbrDecisions =
    [
        new("Applied", Explain.SbrDecisionApplied) { Topic = Topics.Sbr },
        new("Lost", Explain.SbrDecisionLost) { Topic = Topics.Sbr },
        new("Withheld", Explain.SbrDecisionWithheld) { Topic = Topics.Sbr },
    ];

    // The first category is no envelopes: the parameters of the block before are kept.
    public static readonly Category[] PsEnvelopes = [new("No envelopes", Explain.PsEnvelopeCount) { Topic = Topics.ParametricStereo }, .. EnvelopeCategories(1, 4, Explain.PsEnvelopeCount, Topics.ParametricStereo)];

    // By the finer of iid_mode and icc_mode where they are enabled: 10, 20 or 34 bands.
    public static readonly Category[] PsBands =
    [
        new("No parameters", Explain.PsBandCount) { Topic = Topics.ParametricStereo },
        new("10 bands", Explain.PsBandCount) { Topic = Topics.ParametricStereo },
        new("20 bands", Explain.PsBandCount) { Topic = Topics.ParametricStereo },
        new("34 bands", Explain.PsBandCount) { Topic = Topics.ParametricStereo },
    ];

    // By the coherence mode (Table 8.27): 0 to 2 mix with procedure Ra, 3 to 5 with Rb.
    public static readonly Category[] PsMixing =
    [
        new("Procedure Ra", Explain.PsMixingProcedure) { Topic = Topics.ParametricStereo },
        new("Procedure Rb", Explain.PsMixingProcedure) { Topic = Topics.ParametricStereo },
    ];

    // Whether the extension of the block's parametric stereo data carries IPD and OPD (enable_ipdopd).
    public static readonly Category[] PsPhase =
    [
        new("No phase differences", Explain.PsPhaseDifferences) { Topic = Topics.ParametricStereo },
        new("Phase differences", Explain.PsPhaseDifferences) { Topic = Topics.ParametricStereo },
    ];

    // The index of an inter-channel or overall phase difference (Table 8.31): k times pi/4.
    public static readonly Category[] PsPhaseIndices = [.. Enumerable.Range(0, 8).Select(k => new Category($"{k * 45} degrees", Explain.PsPhaseIndex) { Topic = Topics.ParametricStereo })];

    private static Category[] EnvelopeCategories(int first, int last, string description, string topic) =>
        [.. Enumerable.Range(first, last - first + 1).Select(n => new Category(n == 1 ? "1 envelope" : $"{n} envelopes", description) { Topic = topic })];

    public static readonly Category[] StereoCodings =
    [
        new("Left/right stereo", Explain.CodingLeftRight) { Topic = Topics.MidSide },
        new("Mid/side stereo", Explain.CodingMidSide) { Topic = Topics.MidSide },
        new("Intensity stereo", Explain.CodingIntensity) { Topic = Topics.Intensity },
        new("Mid/side and intensity stereo", Explain.CodingMidSideAndIntensity) { Topic = Topics.Intensity },
        new("Reserved", Explain.CodingReserved) { Topic = Topics.MidSide, IsReserved = true },
    ];

    // The cores of USAC's channel streams.
    public static readonly Category[] CoreModes =
    [
        new("Frequency domain", Explain.CoreModeFd) { Topic = Topics.Usac },
        new("Linear prediction domain", Explain.CoreModeLpd) { Topic = Topics.Lpd },
    ];

    // The 26 lpd_modes of the linear prediction domain core, by how the four quarters of the frame split into ACELP frames (A) and TCX frames of 1, 2 or 4 quarters.
    public static readonly Category[] LpdModes = [.. Enumerable.Range(0, 26).Select(mode => new Category(BlockReader.LpdModeName(mode), Explain.LpdModeCategory) { Topic = Topics.Lpd })];

    // The three groups of the modes: only ACELP, only TCX, both.
    public static readonly Category[] LpdFrameTypes =
    [
        new("ACELP only", Explain.LpdFrameAcelp) { Topic = Topics.Lpd },
        new("TCX only", Explain.LpdFrameTcx) { Topic = Topics.Lpd },
        new("ACELP and TCX", Explain.LpdFrameMixed) { Topic = Topics.Lpd },
    ];

    public static readonly byte[] LpdFrameTypeOf = [.. Enumerable.Range(0, 26).Select(mode => BlockReader.LpdFrameType(mode))];

    // The acelp_core_mode of a channel stream with ACELP frames, by the bits of the algebraic codebook index of each subframe (Table 40 of ISO/IEC 23003-3:2020).
    public static readonly Category[] AcelpCoreModes = [.. new[] { 20, 28, 36, 44, 52, 64, 12, 16 }.Select((bits, mode) => new Category($"Mode {mode} ({bits}-bit codebook)", Explain.AcelpCoreModeCategory) { Topic = Topics.Acelp, IsReserved = mode > 5 })];

    // How an LPC filter is quantized (Table 148 of ISO/IEC 23003-3:2020): absolute, or relative to another filter or to the mean of two.
    public static readonly Category[] LpcQuantizerModes =
    [
        new("Absolute", Explain.LpcAbsolute) { Topic = Topics.Lpd },
        new("Relative to LPC4", Explain.LpcRelativeLpc4) { Topic = Topics.Lpd },
        new("Relative to LPC2", Explain.LpcRelativeLpc2) { Topic = Topics.Lpd },
        new("Relative to mean of LPC0 and LPC2", Explain.LpcRelativeMean02) { Topic = Topics.Lpd },
        new("Relative to mean of LPC2 and LPC4", Explain.LpcRelativeMean24) { Topic = Topics.Lpd },
    ];

    // The category of the mode_lpc of an LPC filter (Table 148): LPC0 and LPC2 are absolute or relative to LPC4; LPC1 absolute, relative to the mean of LPC0 and LPC2 or to LPC2; LPC3 absolute,
    // relative to the mean of LPC2 and LPC4, to LPC2 or to LPC4.
    public static int LpcQuantizerOf(int set, int mode) => mode == 0 ? 0 : set switch
    {
        1 => mode == 1 ? 3 : 2,
        3 => mode == 1 ? 4 : mode == 2 ? 2 : 1,
        _ => 1,
    };

    public static readonly Category[] WithNoiseFilling =
    [
        new("With noise filling", Explain.FlagWithNoiseFilling) { Topic = Topics.NoiseFilling },
        new("Without noise filling", Explain.FlagWithoutNoiseFilling) { Topic = Topics.NoiseFilling },
    ];

    public static readonly Category[] WithHarmonicTransposer =
    [
        new("With harmonic transposer", Explain.FlagWithHarmonic) { Topic = Topics.Sbr },
        new("With standard patching", Explain.FlagWithoutHarmonic) { Topic = Topics.Sbr },
    ];

    public static readonly Category[] WithPvc =
    [
        new("With PVC", Explain.FlagWithPvc) { Topic = Topics.Sbr },
        new("Without PVC", Explain.FlagWithoutPvc) { Topic = Topics.Sbr },
    ];

    public static readonly Category[] WithPreRoll =
    [
        new("With pre-roll", Explain.FlagWithPreRoll) { Topic = Topics.PreRoll },
        new("Without pre-roll", Explain.FlagWithoutPreRoll) { Topic = Topics.PreRoll },
    ];

    public static readonly Category[] IndependentUnits =
    [
        new("Independent", Explain.FlagIndependent) { Topic = Topics.Usac },
        new("Dependent", Explain.FlagDependent) { Topic = Topics.Usac },
    ];

    // The classes of the grid and a frame of predictive vector coding.
    public static readonly Category[] SbrFrameClassesUsac =
    [
        .. SbrFrameClasses,
        new("PVC Grid", Explain.SbrFrameClassPvc) { Topic = Topics.Pvc },
    ];

    public static readonly Category[] SbrEnvelopesUsac = EnvelopeCategories(1, 8, Explain.SbrEnvelopeCount, Topics.Sbr);

    public static readonly Category[] MpsParameterSets = [.. Enumerable.Range(1, 8).Select(n => new Category(n == 1 ? "1 parameter set" : $"{Counts.Number(n)} parameter sets", Explain.MpsParameterSetCount) { Topic = Topics.Mps212 })];

    // USAC's pairs: left/right, mid/side, complex prediction (a mid/side that predicts the residual from the downmix and its estimated imaginary part) and MPEG Surround 2-1-2.
    public static readonly Category[] UsacStereoCodings =
    [
        new("Left/right stereo", Explain.CodingLeftRight) { Topic = Topics.MidSide },
        new("Mid/side stereo", Explain.CodingMidSide) { Topic = Topics.MidSide },
        new("Complex prediction", Explain.CodingComplexPrediction) { Topic = Topics.ComplexPrediction },
        new("MPEG Surround 2-1-2", Explain.CodingMps212) { Topic = Topics.Mps212 },
    ];
}

// The statistics nodes the coding series are anchored to.
internal sealed record CodingNodes(Node? WindowSequences, Node? BlockSizes, Node? StereoCoding, Node? CodedBandwidth, Node? IntensityBound = null)
{
    // What the stream's statistics state about its gain and loudness (docs/design/stated-gain.md), with the statistics nodes as their sources.
    public StatedLevelList Stated { get; init; } = new();

    public Node? Shapes { get; init; }

    public Node? MidSideBands { get; init; }

    public Node? Noise { get; init; }

    public Node? NoiseLevel { get; init; }

    public Node? CouplingSwitching { get; init; }

    public Node? CouplingGain { get; init; }

    public Node? Tns { get; init; }

    public Node? Pulses { get; init; }

    public Node? Prediction { get; init; }

    public Node? PredictionBands { get; init; }

    public Node? LongTermPrediction { get; init; }

    public Node? LongTermPredictionBands { get; init; }

    public Node? LtpPitchLag { get; init; }

    public Node? Sbr { get; init; }

    public Node? ParametricStereo { get; init; }

    public Node? SbrFrameClasses { get; init; }

    public Node? SbrEnvelopes { get; init; }

    public Node? SbrDecisions { get; init; }

    public Node? SbrDataSize { get; init; }

    public Node? SbrRange { get; init; }

    public Node? SbrCoupling { get; init; }

    public Node? SbrDelta { get; init; }

    public Node? SbrInverseFiltering { get; init; }

    public Node? PsEnvelopes { get; init; }

    public Node? PsBands { get; init; }

    public Node? PsMixing { get; init; }

    public Node? PsPhase { get; init; }

    public Node? PsIpd { get; init; }

    public Node? PsOpd { get; init; }

    public Node? LastCoefficient { get; init; }

    public Node? Escapes { get; init; }

    public UsacNodes? Usac { get; init; }

    // The statistics nodes of the "DRC Gain" and "Compression Gain" series of AAC streams that are not USAC (USAC's is UsacNodes.DrcGain).
    public Node? DrcGain { get; init; }

    public Node? CompressionGain { get; init; }

    // Low-delay MPEG Surround of ER AAC ELD.
    public Node? LdMpsSets { get; init; }

    public Node? LdMpsIndependent { get; init; }
}

// The statistics nodes of USAC's series.
internal sealed record UsacNodes
{
    public Node? CoreModes { get; init; }

    public Node? LpdModes { get; init; }

    public Node? LpdFrameTypes { get; init; }

    public Node? AcelpCoreModes { get; init; }

    public Node? LpcQuantizerModes { get; init; }

    public Node? TcxGlobalGain { get; init; }

    public Node? TcxNoiseFactor { get; init; }

    public Node? AcelpPitchLag { get; init; }

    public Node? NoiseFilling { get; init; }

    public Node? Harmonic { get; init; }

    public Node? Pvc { get; init; }

    public Node? Pitch { get; init; }

    public Node? MpsSets { get; init; }

    public Node? PreRoll { get; init; }

    public Node? Independent { get; init; }

    public Node? ComplexBands { get; init; }

    public Node? InterTes { get; init; }

    public Node? DrcGain { get; init; }
}

// Records the coding series of a stream while its raw data blocks are read: the window sequence of every channel stream, the
// stereo coding of every channel pair and the coded bandwidth of every unit (an access unit, an ADTS frame or an ADIF block).
// The block reader calls Stream and Pair from the places that count the same things for the tally, so a series equals its
// tally; the caller ends each unit with BlockLog.EndUnit. Nothing here depends on the analysis it serves apart from the
// stream's setup, and a recorder belongs to one stream (docs/design/coding-graphs.md, "When the codes are made").
internal sealed class CodingRecorder(StreamSetup setup)
{
    private readonly List<byte> _windows = [];
    private readonly List<byte> _shapes = [];
    private readonly List<byte> _tns = [];
    private readonly List<byte> _pulses = [];
    private readonly List<byte> _noise = [];
    private readonly List<byte> _sbr = [];
    private readonly List<byte> _ps = [];
    private readonly CategorySeriesBuilder _shapeSeries = new("Window Shapes", setup.ObjectType == 23 ? CodingCategories.WindowShapesLowDelay : CodingCategories.WindowShapes, "channel stream");
    private readonly CategorySeriesBuilder _tnsSeries = new("TNS", CodingCategories.WithTns, "channel stream");
    private readonly List<byte> _prediction = [];
    private readonly List<byte> _ltp = [];

    // Only the object types that have the tools keep their series, so that the others keep nothing for them.
    private readonly CategorySeriesBuilder? _predictionSeries = setup.ObjectType == 1 ? new("Prediction", CodingCategories.WithPrediction, "channel stream") : null;
    private readonly CategorySeriesBuilder? _ltpSeries = setup.ObjectType is 4 or 19 or 23 ? new("Long-Term Prediction", CodingCategories.WithLtp, "channel stream") : null;
    private readonly ChunkedList<short> _predictionShare = new();
    private int _predictionShareUnits;
    private readonly ChunkedList<short> _ltpShare = new();
    private int _ltpShareUnits;
    private int _unitLtpUsed;
    private int _unitLtpAvailable;
    private int _unitPredictionUsed;
    private int _unitPredictionAvailable;
    private readonly CategorySeriesBuilder _pulseSeries = new("Pulse Data", CodingCategories.WithPulses, "channel stream");
    private readonly CategorySeriesBuilder _noiseSeries = new("Noise Substitution", CodingCategories.WithNoise, "channel stream");

    // The SBR and parametric stereo series exist from the first raw data block with SBR data, so that a stream without it keeps nothing for them but
    // the number of raw data blocks of each unit, which the units before that block get as values without SBR.
    private CategorySeriesBuilder? _sbrSeries;
    private readonly LazySeries _sbrFrameClasses = new("SBR Frame Classes", setup.ObjectType == 39 ? CodingCategories.SbrFrameClassesLowDelay : setup.IsUsac ? CodingCategories.SbrFrameClassesUsac : CodingCategories.SbrFrameClasses, "SBR channel");
    private readonly LazySeries _sbrEnvelopes = new("SBR Envelopes", setup.IsUsac ? CodingCategories.SbrEnvelopesUsac : CodingCategories.SbrEnvelopes, "SBR channel");
    private readonly LazySeries _sbrDecisions = new("SBR Decisions", CodingCategories.SbrDecisions, "SBR payload");
    private SbrLists? _sbrLists;
    private int _unitSbrBits;
    private int _unitCrossover;
    private int _unitUpper;
    private int _unitEnvelopes;
    private int _unitTimeCoded;
    private readonly LazySeries _psEnvelopes = new("Parametric Stereo Envelopes", CodingCategories.PsEnvelopes, "raw data block");
    private readonly LazySeries _psBands = new("Parametric Stereo Bands", CodingCategories.PsBands, "raw data block");
    private readonly LazySeries _psMixing = new("Parametric Stereo Mixing", CodingCategories.PsMixing, "raw data block");
    private readonly LazySeries _psPhase = new("Parametric Stereo Phase", CodingCategories.PsPhase, "raw data block");
    private CategorySeriesBuilder? _psSeries;
    private readonly LazySeries _coupling = new("Coupling Switching", CodingCategories.CouplingSwitching, "coupling channel element");
    private readonly LazyValues _couplingGains = new();
    private int _unitCouplingGain = int.MinValue;
    private readonly LazyValues _noiseLevels = new();
    private long _unitNoiseSum;
    private long _unitNoiseLong;
    private long _unitNoiseShort;

    // The stored coupling gains (the highest of a unit, in hundredths of a dB) and noise levels (whole dB) count from these, so that they are not negative.
    public const int CouplingGainZero = 100_000;
    public const int NoiseLevelZero = 1_000;

    // The coupling channel elements by switching, and the lowest and highest gain of a gain element in hundredths of a dB.
    public long[] CouplingElements { get; } = new long[3];

    public int? LowestCouplingGain { get; private set; }

    public int? HighestCouplingGain { get; private set; }

    // The lowest and highest noise level of a unit in whole dB.
    public int? LowestNoiseLevel { get; private set; }

    public int? HighestNoiseLevel { get; private set; }

    public void Coupling(bool independent, int domain)
    {
        int code = independent ? 0 : 1 + domain;
        CouplingElements[code]++;
        _coupling.Values.Add((byte)code);
    }

    // A gain of eighths eighths of an octave (20 log10(2) dB each is 6.0206 dB).
    public void CouplingGain(int eighths)
    {
        int hundredths = (int)Math.Floor((eighths * 602.0599913279624 / 8.0) + 0.5);
        _unitCouplingGain = Math.Max(_unitCouplingGain, hundredths);
        LowestCouplingGain = Math.Min(LowestCouplingGain ?? hundredths, hundredths);
        HighestCouplingGain = Math.Max(HighestCouplingGain ?? hundredths, hundredths);
    }

    // The noise energies of the bands of a channel stream that codes noise substitution, their sum and count.
    public void NoiseEnergies(long sum, int bands, bool isShort)
    {
        _unitNoiseSum += sum;
        if (isShort)
        {
            _unitNoiseShort += bands;
        }
        else
        {
            _unitNoiseLong += bands;
        }
    }

    // The unit's noise level: the mean over its noise bands of 10 log10(2^(energy / 2) / (2 L^2 32768^2)), L the lines of the band's window (the formula is Explain.NoiseLevel's).
    private int NoiseLevelOfUnit()
    {
        long bands = _unitNoiseLong + _unitNoiseShort;
        if (bands == 0)
        {
            return -1;
        }

        double offsets = (_unitNoiseLong * Offset(setup.LongLines)) + (_unitNoiseShort * Offset(setup.LongLines / 8));
        int level = (int)Math.Floor(((_unitNoiseSum * 1.505149978319906) - offsets) / bands + 0.5);
        LowestNoiseLevel = Math.Min(LowestNoiseLevel ?? level, level);
        HighestNoiseLevel = Math.Max(HighestNoiseLevel ?? level, level);
        return level + NoiseLevelZero;

        static double Offset(int lines) => 10.0 * DetMath.Log10(2.0 * lines * lines * 32768.0 * 32768.0);
    }
    private ChunkedList<byte>? _blockCounts = new();

    // The phase difference indexes of the unit being read, one value for each of the PsPhaseIndices.MaxBands rows (None where it has none), and the two series, which exist from the first unit that has some: the
    // units before it get values without a category.
    private readonly byte[] _unitIpd = new byte[PsPhaseIndices.MaxBands];
    private readonly byte[] _unitOpd = new byte[PsPhaseIndices.MaxBands];
    private bool _unitHasPhases;
    private CategorySeriesBuilder? _ipdSeries;
    private CategorySeriesBuilder? _opdSeries;
    private int _phaseUnits;

    // The mid/side bands and the bands of common window pairs of the unit being read, and per unit the share of them in tenths of a percent, -1 for a unit without such bands.
    private int _unitMidSide;
    private int _unitPairBands;
    private readonly ChunkedList<short> _midSideShare = new();
    private int _shareUnits;
    private readonly List<byte> _pairs = [];
    private readonly CategorySeriesBuilder _windowSeries = new("Block Usage", CodingCategories.WindowSequences, "channel stream", concept: GraphConcept.BlockSwitching);
    private CategorySeriesBuilder? _pairSeries;
    private readonly ChunkedList<int> _hertz = new();
    private int _unitHertz = -1;

    // The highest nonzero line of the unit's channel streams in Hz (-1 where all their values are zero), and the share of its nonzero values that are escape-coded
    // in tenths of a percent (-1 where it has none).
    private readonly ChunkedList<int> _valueHertz = new();
    private int _unitValueHertz = -1;
    private readonly ChunkedList<short> _escapeShare = new();
    private long _unitNonZero;
    private long _unitEscapes;
    private int _escapeUnits;
    private readonly ChunkedList<int> _boundHertz = new();
    private int _unitBound = -1;
    private int _pairUnits;
    private int _unitInterTes;
    private int _unitInterTesEnvelopes;

    // USAC: per unit the values of its channel streams, SBR frames and MPEG Surround frames, kept as lists and series.
    private readonly List<byte> _coreModes = [];
    private readonly List<byte> _lpdModes = [];
    private readonly List<byte> _noiseFilling = [];
    private readonly List<byte> _acelpModes = [];
    private readonly List<byte> _lpcModes = [];
    private readonly List<byte> _harmonic = [];
    private readonly List<byte> _pvc = [];
    private readonly List<byte> _mpsSets = [];
    private readonly CategorySeriesBuilder? _coreModeSeries = setup.IsUsac ? new("Core Modes", CodingCategories.CoreModes, "channel stream") : null;
    private readonly CategorySeriesBuilder? _lpdModeSeries = setup.IsUsac ? new("LPD Modes", CodingCategories.LpdModes, "channel stream") : null;
    private readonly CategorySeriesBuilder? _acelpModeSeries = setup.IsUsac ? new("ACELP Core Modes", CodingCategories.AcelpCoreModes, "channel stream") : null;
    private readonly CategorySeriesBuilder? _lpcModeSeries = setup.IsUsac ? new("LPC Quantizer Modes", CodingCategories.LpcQuantizerModes, "LPC filter") : null;
    private readonly CategorySeriesBuilder? _noiseFillingSeries = setup.IsUsac ? new("Noise Filling", CodingCategories.WithNoiseFilling, "channel stream") : null;
    private readonly CategorySeriesBuilder? _harmonicSeries = setup.IsUsac ? new("Harmonic Transposer", CodingCategories.WithHarmonicTransposer, "SBR frame") : null;
    private readonly CategorySeriesBuilder? _pvcSeries = setup.IsUsac ? new("PVC", CodingCategories.WithPvc, "SBR frame") : null;
    private readonly CategorySeriesBuilder? _mpsSetSeries = setup.IsUsac ? new("MPEG Surround Parameter Sets", CodingCategories.MpsParameterSets, "frame") : null;
    private readonly List<byte> _ldMpsSets = [];
    private readonly List<byte> _ldMpsIndependent = [];
    private readonly CategorySeriesBuilder? _ldMpsSetSeries = setup.LdMps is not null ? new("MPEG Surround Parameter Sets", CodingCategories.MpsParameterSets, "frame") : null;
    private readonly CategorySeriesBuilder? _ldMpsIndependentSeries = setup.LdMps is not null ? new("Independent MPEG Surround Frames", CodingCategories.LdMpsIndependent, "frame") : null;
    private readonly CategorySeriesBuilder? _preRollSeries = setup.IsUsac ? new("Pre-Roll Access Units", CodingCategories.WithPreRoll, "access unit") : null;
    private readonly CategorySeriesBuilder? _independentSeries = setup.IsUsac ? new("Independent Access Units", CodingCategories.IndependentUnits, "access unit") : null;
    private readonly ChunkedList<short> _complexShare = new();
    private readonly ChunkedList<short> _interTesShare = new();
    private readonly ChunkedList<short> _pitch = new();
    private readonly ChunkedList<int> _drcGain = new();
    private int _drcGainUnits;
    private bool _hasUniDrcGain;
    private readonly ChunkedList<int> _compressionGain = new();
    private int _compressionGainUnits;
    private int _unitCompressionGain = int.MinValue;
    private int _unitDrcGain = int.MaxValue;
    private readonly ChunkedList<short> _tcxGain = new();
    private readonly ChunkedList<short> _tcxNoise = new();
    private readonly ChunkedList<short> _lags = new();
    private readonly ChunkedList<ushort> _lagCounts = new();
    private int _tcxGainUnits;
    private int _unitTcxFrames;
    private long _unitTcxGain;
    private long _unitTcxNoise;
    private int _unitLags;
    private int _lagTotal;
    private int _pitchUnits;
    private int _unitPitch = -1;
    private int _complexShareUnits;
    private int _interTesShareUnits;
    private int _unitComplex;
    private int _unitComplexBands;
    private bool _unitPreRoll;
    private bool _unitIndependent;

    // A unit of USAC: whether it is independent and carries a pre-roll element.
    public void UsacUnit(bool independent, bool preRoll)
    {
        _unitIndependent = independent;
        _unitPreRoll |= preRoll;
    }

    // The bands of a pair that complex prediction covers, of those of its common window.
    public void ComplexBands(int used, int bands)
    {
        _unitComplex += used;
        _unitComplexBands += bands;
    }

    // Units ended so far.
    public int Count { get; private set; }

    // Units by coded bandwidth in whole hertz, for the statistics node: the highest over the unit's channel streams.
    public SortedDictionary<int, long> Bandwidths { get; } = [];

    // The same by the highest nonzero line of the unit's channel streams.
    public SortedDictionary<int, long> ValueBandwidths { get; } = [];

    // A channel stream of window_sequence windowSequence whose max_sfb bands end at line top of its window.
    // Its highest nonzero line ends at line last of its window (0 where every value is zero); it has nonZero nonzero values, escapes of them escape-coded.
    public void Stream(int windowSequence, int top, int last, long nonZero, long escapes)
    {
        _windows.Add((byte)windowSequence);
        int hertz = Hertz(windowSequence == 2, top);
        _unitHertz = Math.Max(_unitHertz, hertz);
        if (last > 0)
        {
            _unitValueHertz = Math.Max(_unitValueHertz, Hertz(windowSequence == 2, last));
        }

        _unitNonZero += nonZero;
        _unitEscapes += escapes;
    }

    public void Pair(byte code) => _pairs.Add(code);

    // A low-delay MPEG Surround frame of ER AAC ELD: its parameter sets and whether it is independent.
    public void LdMpsFrame(ReadOnlySpan<int> figures, bool independent)
    {
        _ldMpsSets.Add((byte)Math.Max(0, Math.Min(figures[UsacMps.FigureParameterSets], 8) - 1));
        _ldMpsIndependent.Add(independent ? (byte)0 : (byte)1);
    }

    // The MPEG Surround 2-1-2 frame of a pair of USAC: its parameter sets.
    public void UsacMpsFrame(ReadOnlySpan<int> figures) => _mpsSets.Add((byte)Math.Max(0, Math.Min(figures[UsacMps.FigureParameterSets], 8) - 1));

    // The SBR data of a channel element of USAC, with the figures Sbr.ReadUsac states of it.
    public void UsacSbr(ReadOnlySpan<int> figures, int channels)
    {
        for (int c = 0; c < channels; c++)
        {
            _sbrFrameClasses.Values.Add((byte)figures[Sbr.FigureFrameClass + (2 * c)]);
            _sbrEnvelopes.Values.Add((byte)Math.Max(0, Math.Min(figures[Sbr.FigureEnvelopes + (2 * c)], 8) - 1));
        }

        if (figures[Sbr.FigureUsacHarmonic] >= 0)
        {
            _harmonic.Add(figures[Sbr.FigureUsacHarmonic] == 0 ? (byte)0 : (byte)1);
        }

        _pvc.Add(figures[Sbr.FigureUsacPvc] != 0 ? (byte)0 : (byte)1);
        SbrChoices(figures);
        _unitEnvelopes += figures[Sbr.FigureUsacPvc] == 0 ? figures[Sbr.FigureUsacEnvelopes] : 0;
        _unitPitch = Math.Max(_unitPitch, figures[Sbr.FigureUsacPitch]);
        _unitInterTes += figures[Sbr.FigureUsacInterTes];
        _unitInterTesEnvelopes += figures[Sbr.FigureUsacEnvelopes];
    }

    // An LPD channel stream: its lpd_mode, the highest nonzero line of its TCX frames (of lines lines each) and its nonzero values.
    public void Lpd(int mode, int lastLine, int lines, long nonZero)
    {
        _lpdModes.Add((byte)mode);
        _unitNonZero += nonZero;
        if (lastLine > 0 && lines > 0)
        {
            _unitValueHertz = Math.Max(_unitValueHertz, (int)Math.Min(int.MaxValue, CodingStatistics.RoundHalfEven((long)lastLine * setup.SampleRate, 2L * lines)));
        }
    }

    // An LPD channel stream's per frame values: its ACELP core mode where it has an ACELP frame, the quantizer modes of its LPC filters, and the sums of its TCX frames' gains and noise factors and of its ACELP subframes' lags.
    internal void LpdFigures(in LpdFigures figures)
    {
        if (figures.Subframes > 0)
        {
            _acelpModes.Add((byte)figures.AcelpMode);
        }

        for (int i = 0; i < figures.LpcModeCount; i++)
        {
            for (int k = 0; k < figures.Lpc(i); k++)
            {
                _lpcModes.Add((byte)i);
            }
        }

        _unitTcxFrames += figures.TcxFrames;
        _unitTcxGain += figures.GainSum;
        _unitTcxNoise += figures.NoiseSum;
        for (int i = 0; i < figures.Subframes && i < LagBuffer.Length; i++)
        {
            AddLag(figures.Lags[i]);
        }
    }

    // A pitch lag of the unit, in quarters of a sample: ACELP's, or long-term prediction's whole sample lags.
    private void AddLag(int quarters)
    {
        if (_lagTotal < BlockFigures.MaxSeriesUnits && _unitLags < ushort.MaxValue)
        {
            _lags.Add((short)quarters);
            _lagTotal++;
            _unitLags++;
        }
    }

    // The lowest gain, in eighths of a dB, that the DRC payload of the unit states over its nodes (MPEG-D DRC); a unit with several payloads keeps the lowest.
    // The gain of a uniDrcGain(), whose values are not bounded by dynamic_range_info's (23003-4:2025 Tables A.2 and A.3 reach -128 dB), so the series declares no range.
    public void UniDrcGain(int eighths)
    {
        _hasUniDrcGain = true;
        DrcGain(eighths);
    }

    public void DrcGain(int eighths) => _unitDrcGain = Math.Min(_unitDrcGain, eighths);

    // The compression_value of the unit's MPEG4_ancillary_data in ten-thousandths of a dB, where its compression is on; a unit with several keeps the lowest.
    public void CompressionGain(int tenThousandths) => _unitCompressionGain = _unitCompressionGain == int.MinValue ? tenThousandths : Math.Min(_unitCompressionGain, tenThousandths);

    // A channel stream of USAC: its core (0 for FD, 1 for LPD) and, for an FD one, whether noise filling is on.
    public void UsacStream(int core, bool noiseFilled)
    {
        _coreModes.Add((byte)core);
        if (core == 0)
        {
            _noiseFilling.Add(noiseFilled ? (byte)0 : (byte)1);
        }
    }

    // What the channel stream uses besides its window: the window shape, temporal noise shaping, pulse data and noise substitution.
    public void Tools(int windowShape, bool hasTns, bool hasPulses, bool hasNoise)
    {
        _shapes.Add((byte)windowShape);
        _tns.Add(hasTns ? (byte)0 : (byte)1);
        _pulses.Add(hasPulses ? (byte)0 : (byte)1);
        _noise.Add(hasNoise ? (byte)0 : (byte)1);
    }

    // The prediction of the channel stream: whether it has predictor data (AAC Main) and ltp_data (AAC LTP), and the bands of Main's that use it of those it can.
    public void Prediction(bool hasPrediction, bool hasLtp, int used, int available, int ltpUsed = 0, int ltpAvailable = 0, int ltpLag = -1)
    {
        if (setup.ObjectType == 1)
        {
            _prediction.Add(hasPrediction ? (byte)0 : (byte)1);
            _unitPredictionUsed += used;
            _unitPredictionAvailable += available;
        }
        else if (setup.ObjectType is 4 or 19 or 23)
        {
            _ltp.Add(hasLtp ? (byte)0 : (byte)1);
            _unitLtpUsed += ltpUsed;
            _unitLtpAvailable += ltpAvailable;
            if (ltpLag >= 0)
            {
                AddLag(ltpLag * 4);
            }
        }
    }

    // The decision for one SBR payload: 0 applied, 1 lost, 2 withheld.
    public void SbrDecision(int category) => _sbrDecisions.Values.Add((byte)category);

    // An SBR payload read to its end, with the figures Sbr.ReadData states of it: the frame class and the envelope count of each channel, and the parametric stereo data's envelopes and modes.
    public void SbrPayload(ReadOnlySpan<int> figures)
    {
        for (int c = 0; c < 2; c++)
        {
            if (figures[Sbr.FigureFrameClass + (2 * c)] >= 0)
            {
                int frameClass = figures[Sbr.FigureFrameClass + (2 * c)];
                if (setup.ObjectType == 39 && frameClass is >= 1 and <= 3)
                {
                    // SBR data of the standard syntax in a payload of an ELD stream that has no low delay SBR: its classes are not the two of low delay SBR.
                    continue;
                }

                _sbrFrameClasses.Values.Add((byte)(frameClass == Sbr.FrameClassLdTran ? 1 : frameClass));
                _sbrEnvelopes.Values.Add((byte)(figures[Sbr.FigureEnvelopes + (2 * c)] - 1));
            }
        }

        for (int c = 0; c < 2; c++)
        {
            if (figures[Sbr.FigureFrameClass + (2 * c)] >= 0)
            {
                _unitEnvelopes += figures[Sbr.FigureEnvelopes + (2 * c)];
            }
        }

        SbrChoices(figures);
        if (figures[Sbr.FigurePsEnvelopes] >= 0)
        {
            _psEnvelopes.Values.Add((byte)figures[Sbr.FigurePsEnvelopes]);
            _psBands.Values.Add((byte)CodingTally.PsBandClass(figures));
            _psMixing.Values.Add((byte)figures[Sbr.FigurePsMixing]);
            _psPhase.Values.Add((byte)figures[Sbr.FigurePsPhase]);
        }
    }

    private void SbrChoices(ReadOnlySpan<int> figures)
    {
        _unitTimeCoded += figures[Sbr.FigureTimeCoded];
        if (figures[Sbr.FigureCoupling] >= 0)
        {
            (_sbrLists ??= new()).Coupling.Values.Add((byte)(figures[Sbr.FigureCoupling] == 1 ? 0 : 1));
        }

        for (int mode = 0; mode < 4; mode++)
        {
            for (int band = 0; band < figures[Sbr.FigureInverseFiltering + mode]; band++)
            {
                (_sbrLists ??= new()).Inverse.Values.Add((byte)mode);
            }
        }
    }

    // The bits of one SBR extension payload of the unit (in USAC, of one element's SBR data), and the replicated range in Hz of the header in force (the highest of the unit's elements).
    public void SbrSize(int bits) => _unitSbrBits += bits;

    public void SbrEdges(int crossover, int upper)
    {
        _unitCrossover = Math.Max(_unitCrossover, crossover);
        _unitUpper = Math.Max(_unitUpper, upper);
    }

    // The indexes of a raw data block's parametric stereo phase differences; a later block of the unit replaces them.
    public void PsPhases(PsPhaseIndices phases)
    {
        Array.Fill(_unitIpd, CategorySeries.None);
        Array.Fill(_unitOpd, CategorySeries.None);
        Array.Copy(phases.Ipd, _unitIpd, phases.Count);
        Array.Copy(phases.Opd, _unitOpd, phases.Count);
        _unitHasPhases = true;
    }

    // A raw data block: whether it holds SBR data and whether that carries parametric stereo; a block that could not be read has neither.
    public void Block(bool hasSbr, bool hasPs)
    {
        _sbr.Add(hasSbr ? (byte)0 : (byte)1);
        _ps.Add(hasPs ? (byte)0 : (byte)1);
    }

    // The bands of a pair with a common window, and those of them coded as mid/side (not intensity stereo bands).
    public void PairBands(int midSide, int bands)
    {
        _unitMidSide += midSide;
        _unitPairBands += bands;
    }

    // Units that have an intensity stereo bound (the lowest band of codebook 14 or 15 in any pair of the unit), and the lowest and highest of them in Hz.
    public int IntensityUnits { get; private set; }

    public int LowestBound { get; private set; } = int.MaxValue;

    public int HighestBound { get; private set; } = -1;

    // An intensity stereo band of a pair's second channel, whose lower edge is line of its window.
    public void Intensity(bool isShort, int line)
    {
        int hertz = Hertz(isShort, line);
        _unitBound = _unitBound < 0 ? hertz : Math.Min(_unitBound, hertz);
    }

    // The top of the line-th line of a window in Hz at the core's sample rate: lines are spaced by half the sample rate over the
    // lines of the window, 1024 or 960 for a long window and an eighth of that for a short one.
    private int Hertz(bool isShort, int line)
    {
        long lines = isShort ? setup.LongLines / 8 : setup.LongLines;
        return (int)Math.Min(int.MaxValue, CodingStatistics.RoundHalfEven((long)line * setup.SampleRate, 2 * lines));
    }

    private void AddSbr()
    {
        if (_sbrSeries is null && _sbr.Contains(0))
        {
            _sbrSeries = new("SBR", CodingCategories.WithSbr, "raw data block");
            _psSeries = new("Parametric Stereo", CodingCategories.WithParametricStereo, "raw data block");
            byte[] without = new byte[CategorySeries.MaxValuesPerUnit];
            Array.Fill(without, (byte)1);
            for (int unit = 0; unit < _blockCounts!.Count; unit++)
            {
                _sbrSeries.Add(without.AsSpan(0, _blockCounts[unit]));
                _psSeries.Add(without.AsSpan(0, _blockCounts[unit]));
            }

            _blockCounts = null;
        }

        if (_sbrSeries is null)
        {
            _blockCounts!.Add((byte)Math.Min(_sbr.Count, CategorySeries.MaxValuesPerUnit));
            return;
        }

        _sbrSeries.Add(CollectionsMarshal.AsSpan(_sbr));
        _psSeries!.Add(CollectionsMarshal.AsSpan(_ps));
    }

    public void EndUnit()
    {
        _drcGain.Add(_unitDrcGain == int.MaxValue ? int.MinValue : _unitDrcGain);
        _drcGainUnits += _unitDrcGain == int.MaxValue ? 0 : 1;
        _unitDrcGain = int.MaxValue;
        _compressionGain.Add(_unitCompressionGain);
        _compressionGainUnits += _unitCompressionGain == int.MinValue ? 0 : 1;
        _unitCompressionGain = int.MinValue;
        _windowSeries.Add(CollectionsMarshal.AsSpan(_windows));
        _shapeSeries.Add(CollectionsMarshal.AsSpan(_shapes));
        _tnsSeries.Add(CollectionsMarshal.AsSpan(_tns));
        _pulseSeries.Add(CollectionsMarshal.AsSpan(_pulses));
        _noiseSeries.Add(CollectionsMarshal.AsSpan(_noise));
        _predictionSeries?.Add(CollectionsMarshal.AsSpan(_prediction));
        _ltpSeries?.Add(CollectionsMarshal.AsSpan(_ltp));
        _predictionShare.Add(_unitPredictionAvailable == 0 ? (short)-1 : (short)CodingStatistics.RoundHalfEven(_unitPredictionUsed * 1000, _unitPredictionAvailable));
        _predictionShareUnits += _unitPredictionAvailable == 0 ? 0 : 1;
        _ltpShare.Add(_unitLtpAvailable == 0 ? (short)-1 : (short)CodingStatistics.RoundHalfEven(_unitLtpUsed * 1000, _unitLtpAvailable));
        _ltpShareUnits += _unitLtpAvailable == 0 ? 0 : 1;
        if (setup.IsUsac || _ltpSeries is not null)
        {
            _lagCounts.Add((ushort)_unitLags);
            _unitLags = 0;
        }

        if (setup.IsUsac)
        {
            _coreModeSeries!.Add(CollectionsMarshal.AsSpan(_coreModes));
            _lpdModeSeries!.Add(CollectionsMarshal.AsSpan(_lpdModes));
            _noiseFillingSeries!.Add(CollectionsMarshal.AsSpan(_noiseFilling));
            _acelpModeSeries!.Add(CollectionsMarshal.AsSpan(_acelpModes));
            _lpcModeSeries!.Add(CollectionsMarshal.AsSpan(_lpcModes));
            _tcxGain.Add(_unitTcxFrames == 0 ? (short)-1 : (short)CodingStatistics.RoundHalfEven(_unitTcxGain * 100, _unitTcxFrames));
            _tcxNoise.Add(_unitTcxFrames == 0 ? (short)-1 : (short)CodingStatistics.RoundHalfEven(_unitTcxNoise * 100, _unitTcxFrames));
            _tcxGainUnits += _unitTcxFrames == 0 ? 0 : 1;
            _unitTcxFrames = 0;
            _unitTcxGain = _unitTcxNoise = 0;
            _acelpModes.Clear();
            _lpcModes.Clear();
            _harmonicSeries!.Add(CollectionsMarshal.AsSpan(_harmonic));
            _pvcSeries!.Add(CollectionsMarshal.AsSpan(_pvc));
            _mpsSetSeries!.Add(CollectionsMarshal.AsSpan(_mpsSets));
            ReadOnlySpan<byte> one = [_unitPreRoll ? (byte)0 : (byte)1];
            _preRollSeries!.Add(one);
            _independentSeries!.Add([_unitIndependent ? (byte)0 : (byte)1]);
            _complexShare.Add(_unitComplexBands == 0 ? (short)-1 : (short)CodingStatistics.RoundHalfEven(_unitComplex * 1000L, _unitComplexBands));
            _complexShareUnits += _unitComplexBands == 0 ? 0 : 1;
            _interTesShare.Add(_unitInterTesEnvelopes == 0 ? (short)-1 : (short)CodingStatistics.RoundHalfEven(_unitInterTes * 1000L, _unitInterTesEnvelopes));
            _interTesShareUnits += _unitInterTesEnvelopes == 0 ? 0 : 1;
            _pitch.Add((short)_unitPitch);
            _pitchUnits += _unitPitch < 0 ? 0 : 1;
            _unitPitch = -1;
            _coreModes.Clear();
            _lpdModes.Clear();
            _noiseFilling.Clear();
            _harmonic.Clear();
            _pvc.Clear();
            _mpsSets.Clear();
            _unitPreRoll = false;
            _unitIndependent = false;
            _unitComplex = 0;
            _unitComplexBands = 0;
            _unitInterTes = 0;
            _unitInterTesEnvelopes = 0;
        }

        if (setup.LdMps is not null)
        {
            _ldMpsSetSeries!.Add(CollectionsMarshal.AsSpan(_ldMpsSets));
            _ldMpsIndependentSeries!.Add(CollectionsMarshal.AsSpan(_ldMpsIndependent));
            _ldMpsSets.Clear();
            _ldMpsIndependent.Clear();
        }

        AddSbr();
        _coupling.End(Count);
        _couplingGains.End(Count, _unitCouplingGain == int.MinValue ? -1 : _unitCouplingGain + CouplingGainZero);
        _unitCouplingGain = int.MinValue;
        _noiseLevels.End(Count, NoiseLevelOfUnit());
        _unitNoiseSum = _unitNoiseLong = _unitNoiseShort = 0;
        _sbrFrameClasses.End(Count);
        _sbrEnvelopes.End(Count);
        _sbrDecisions.End(Count);
        if (_sbrLists is null && (_unitSbrBits > 0 || _unitCrossover > 0 || _unitUpper > 0 || _unitEnvelopes > 0))
        {
            _sbrLists = new();
        }

        if (_sbrLists is not null)
        {
            _sbrLists.Coupling.End(Count);
            _sbrLists.Inverse.End(Count);
            _sbrLists.Size.End(Count, _unitSbrBits > 0 ? _unitSbrBits : -1);
            _sbrLists.Crossover.End(Count, _unitCrossover > 0 ? _unitCrossover : -1);
            _sbrLists.Upper.End(Count, _unitUpper > 0 ? _unitUpper : -1);
            _sbrLists.Delta.End(Count, _unitEnvelopes > 0 ? (int)CodingStatistics.RoundHalfEven(_unitTimeCoded * 1000L, _unitEnvelopes) : -1);
        }
        _unitSbrBits = 0;
        _unitCrossover = 0;
        _unitUpper = 0;
        _unitEnvelopes = 0;
        _unitTimeCoded = 0;
        _psEnvelopes.End(Count);
        _psBands.End(Count);
        _psMixing.End(Count);
        _psPhase.End(Count);
        EndPhases();
        _midSideShare.Add(_unitPairBands == 0 ? (short)-1 : (short)Math.Round(_unitMidSide * 1000.0 / _unitPairBands, MidpointRounding.ToEven));
        _shareUnits += _unitPairBands == 0 ? 0 : 1;
        if (_pairs.Count > 0 && _pairSeries is null)
        {
            // The first pair: the units before it have no pair and get empty units, so that a stream without pairs keeps nothing.
            _pairSeries = setup.HasReadableLdMps
                ? new("Stereo Coding", CodingCategories.LdMpsStereoCodings, "access unit", concept: GraphConcept.StereoCoding)
                : new("Stereo Coding", setup.IsUsac ? CodingCategories.UsacStereoCodings : CodingCategories.StereoCodings, "channel pair", concept: GraphConcept.StereoCoding);
            for (; _pairUnits < Count; _pairUnits++)
            {
                _pairSeries.Add([]);
            }
        }

        if (_pairSeries is not null)
        {
            _pairSeries.Add(CollectionsMarshal.AsSpan(_pairs));
            _pairUnits++;
        }

        _hertz.Add(_unitHertz);
        _valueHertz.Add(_unitValueHertz);
        if (_unitValueHertz >= 0)
        {
            ValueBandwidths[_unitValueHertz] = ValueBandwidths.GetValueOrDefault(_unitValueHertz) + 1;
        }

        _escapeShare.Add(_unitNonZero == 0 ? (short)-1 : (short)CodingStatistics.RoundHalfEven(_unitEscapes * 1000, _unitNonZero));
        _escapeUnits += _unitNonZero == 0 ? 0 : 1;
        _boundHertz.Add(_unitBound);
        if (_unitBound >= 0)
        {
            IntensityUnits++;
            LowestBound = Math.Min(LowestBound, _unitBound);
            HighestBound = Math.Max(HighestBound, _unitBound);
        }

        if (_unitHertz >= 0)
        {
            Bandwidths[_unitHertz] = Bandwidths.GetValueOrDefault(_unitHertz) + 1;
        }

        _windows.Clear();
        _shapes.Clear();
        _tns.Clear();
        _pulses.Clear();
        _noise.Clear();
        _prediction.Clear();
        _ltp.Clear();
        _unitPredictionUsed = 0;
        _unitPredictionAvailable = 0;
        _unitLtpUsed = 0;
        _unitLtpAvailable = 0;
        _sbr.Clear();
        _ps.Clear();
        _unitMidSide = 0;
        _unitPairBands = 0;
        _pairs.Clear();
        _unitHertz = -1;
        _unitValueHertz = -1;
        _unitNonZero = 0;
        _unitEscapes = 0;
        _unitBound = -1;
        Count++;
    }

    private void EndPhases()
    {
        if (_ipdSeries is null && _unitHasPhases)
        {
            string[] rows = [.. Enumerable.Range(1, PsPhaseIndices.MaxBands).Select(b => $"Band {b}")];
            _ipdSeries = new CategorySeriesBuilder("Inter-Channel Phase Differences", CodingCategories.PsPhaseIndices, "parameter band", PsPhaseIndices.MaxBands, rows);
            _opdSeries = new CategorySeriesBuilder("Overall Phase Differences", CodingCategories.PsPhaseIndices, "parameter band", PsPhaseIndices.MaxBands, rows);
            byte[] none = new byte[PsPhaseIndices.MaxBands];
            Array.Fill(none, CategorySeries.None);
            for (; _phaseUnits < Count; _phaseUnits++)
            {
                _ipdSeries.Add(none);
                _opdSeries.Add(none);
            }
        }

        if (_ipdSeries is not null)
        {
            if (!_unitHasPhases)
            {
                Array.Fill(_unitIpd, CategorySeries.None);
                Array.Fill(_unitOpd, CategorySeries.None);
            }

            _ipdSeries.Add(_unitIpd);
            _opdSeries!.Add(_unitOpd);
            _phaseUnits++;
        }

        _unitHasPhases = false;
    }

    // The series of the stream, once all its units are ended: offsets are the units' x values, which are those of the bitrate series
    // (shared) where every unit has a point, else the units' own; time is the partition the per-second series use. The numeric series
    // are added to series.
    public List<CategorySeries> Build(ReadOnlyMemory<double> offsets, Series? shared, TimeIndex? time, CodingNodes nodes, List<Series> series, CancellationToken cancellation)
    {
        var categories = new List<CategorySeries>();
        if (Count == 0)
        {
            return categories;
        }

        if (offsets.Length != Count)
        {
            throw new ArgumentException("Every unit of the coding series has an x value.", nameof(offsets));
        }

        if (nodes.WindowSequences is { } windowAnchor && setup.ObjectType != 39)
        {
            CategorySeries windows = _windowSeries.Build(offsets, shared, windowAnchor, Explain.WindowSequencesSeries, Topics.Windows, time);
            categories.Add(windows);
            categories.Add(windows.Group("Block Sizes", CodingCategories.Sizes, CodingCategories.SizeOfWindow, nodes.BlockSizes, Explain.BlockSizesSeries, Topics.Windows));
        }

        if (_pairSeries is not null && nodes.StereoCoding is { } pairAnchor)
        {
            categories.Add(_pairSeries.Build(offsets, shared, pairAnchor, Explain.StereoCodingSeries, Topics.MidSide, time));
        }

        void Add(CategorySeriesBuilder? builder, Node? anchor, string description, string topic)
        {
            if (builder is not null && anchor is not null)
            {
                categories.Add(builder.Build(offsets, shared, anchor, description, topic, time));
            }
        }

        Add(setup.ObjectType == 39 ? null : _shapeSeries, nodes.Shapes, Explain.WindowShapesSeries, Topics.Windows);
        Add(_tnsSeries, nodes.Tns, Explain.TnsSeries, Topics.Tns);
        Add(_predictionSeries, nodes.Prediction, Explain.PredictionSeries, Topics.Prediction);
        Add(_ltpSeries, nodes.LongTermPrediction, Explain.LtpSeries, Topics.LongTermPrediction);
        Add(_pulseSeries, nodes.Pulses, Explain.PulseSeries, Topics.PulseData);
        Add(_noiseSeries, nodes.Noise, Explain.NoiseSeries, Topics.Pns);
        Add(_coupling.Builder, nodes.CouplingSwitching, Explain.CouplingSwitchingSeries, Topics.Coupling);
        Add(_ldMpsSetSeries, nodes.LdMpsSets, Explain.MpsSetsSeries, Topics.Mps212);
        Add(_ldMpsIndependentSeries, nodes.LdMpsIndependent, Explain.LdMpsIndependentSeries, Topics.Mps212);
        Add(_sbrFrameClasses.Builder, nodes.SbrFrameClasses, Explain.SbrFrameClassesSeries, Topics.Sbr);
        Add(_sbrEnvelopes.Builder, nodes.SbrEnvelopes, Explain.SbrEnvelopesSeries, Topics.Sbr);
        Add(_sbrDecisions.Builder, nodes.SbrDecisions, Explain.SbrDecisionsSeries, Topics.Sbr);
        Add(_sbrLists?.Coupling.Builder, nodes.SbrCoupling, Explain.SbrCouplingSeries, Topics.Sbr);
        Add(_sbrLists?.Inverse.Builder, nodes.SbrInverseFiltering, Explain.SbrInverseFilteringSeries, Topics.Sbr);
        Add(_psEnvelopes.Builder, nodes.PsEnvelopes, Explain.PsEnvelopesSeries, Topics.ParametricStereo);
        Add(_psBands.Builder, nodes.PsBands, Explain.PsBandsSeries, Topics.ParametricStereo);
        Add(_psMixing.Builder, nodes.PsMixing, Explain.PsMixingSeries, Topics.ParametricStereo);
        Add(_psPhase.Builder, nodes.PsPhase, Explain.PsPhaseSeries, Topics.ParametricStereo);
        Add(_ipdSeries, nodes.PsIpd, Explain.PsIpdSeries, Topics.ParametricStereo);
        Add(_opdSeries, nodes.PsOpd, Explain.PsOpdSeries, Topics.ParametricStereo);
        if (_sbrSeries is not null)
        {
            Add(_sbrSeries, nodes.Sbr, Explain.SbrSeries, Topics.Sbr);
            Add(_psSeries!, nodes.ParametricStereo, Explain.PsSeries, Topics.ParametricStereo);
        }
        if (setup.IsUsac && nodes.Usac is { } usac)
        {
            Add(_coreModeSeries, usac.CoreModes, Explain.CoreModesSeries, Topics.Usac);
            if (usac.LpdModes is not null && _lpdModeSeries is not null)
            {
                CategorySeries lpd = _lpdModeSeries.Build(offsets, shared, usac.LpdModes, Explain.LpdModesSeries, Topics.Lpd, time);
                categories.Add(lpd);
                categories.Add(lpd.Group("LPD Frame Types", CodingCategories.LpdFrameTypes, CodingCategories.LpdFrameTypeOf, usac.LpdFrameTypes, Explain.LpdFrameTypesSeries, Topics.Lpd));
            }

            Add(_acelpModeSeries, usac.AcelpCoreModes, Explain.AcelpCoreModesSeries, Topics.Acelp);
            Add(_lpcModeSeries, usac.LpcQuantizerModes, Explain.LpcQuantizerModesSeries, Topics.Lpd);
            Add(_noiseFillingSeries, usac.NoiseFilling, Explain.NoiseFillingSeries, Topics.NoiseFilling);
            Add(_harmonicSeries, usac.Harmonic, Explain.HarmonicSeries, Topics.HarmonicTransposer);
            Add(_pvcSeries, usac.Pvc, Explain.PvcSeries, Topics.Sbr);
            Add(_mpsSetSeries, usac.MpsSets, Explain.MpsSetsSeries, Topics.Mps212);
            Add(_preRollSeries, usac.PreRoll, Explain.PreRollSeries, Topics.PreRoll);
            Add(_independentSeries, usac.Independent, Explain.IndependentSeries, Topics.Usac);
            AddShare(_complexShare, _complexShareUnits, "Complex Prediction Bands", Explain.ComplexBandsSeries, offsets, usac.ComplexBands, series, cancellation);
            AddShare(_interTesShare, _interTesShareUnits, "Inter-TES", Explain.InterTesSeries, offsets, usac.InterTes, series, cancellation);
            AddPitch(offsets, usac.Pitch, series, cancellation);
            AddHundredths(_tcxGain, _tcxGainUnits, "TCX Global Gain", "steps", Explain.TcxGlobalGainSeries, offsets, usac.TcxGlobalGain, series, cancellation);
            AddHundredths(_tcxNoise, _tcxGainUnits, "TCX Noise Factor", "steps", Explain.TcxNoiseFactorSeries, offsets, usac.TcxNoiseFactor, series, cancellation);
            BlockReader.AcelpPitchBounds(setup.Usac?.CoreSampleRate ?? 0, out int pitchMin, out int pitchFr2, out int pitchMax);
            BlockReader.AcelpLag(511, true, 0, pitchMin, pitchFr2, pitchMax, out int highest);
            double top = Math.Max(pitchMax + 1, (highest / 4.0) + 1);
            AddPitchSeries(offsets, usac.AcelpPitchLag, Explain.AcelpPitchLagSeries,
                pitchMin >= 1 && top <= BlockReader.MaxAcelpLag + 1 ? ValueRange.Between(pitchMin, top) : null, series, cancellation);
        }

        AddDrcGain(offsets, setup.IsUsac ? nodes.Usac?.DrcGain : nodes.DrcGain, series, cancellation, setup.IsUsac);
        AddCompressionGain(offsets, nodes.CompressionGain, series, cancellation);
        AddMidSideBands(offsets, nodes.MidSideBands, series, cancellation);
        AddPredictionBands(offsets, nodes.PredictionBands, series, cancellation);
        AddShare(_ltpShare, _ltpShareUnits, "Long-Term Prediction Bands", Explain.LtpBandsSeries, offsets, nodes.LongTermPredictionBands, series, cancellation);
        // ltp_lag has 11 bits, 10 in ER AAC LD (Table 4.57).
        AddPitchSeries(offsets, nodes.LtpPitchLag, Explain.LtpPitchLagSeries, setup.ObjectType == 23 ? ValueRange.Between(setup.LongLines, setup.LongLines + 1023) : ValueRange.Between(0, 2047), series, cancellation);
        AddBound(offsets, nodes.IntensityBound, series, cancellation);
        if (_noiseLevels.Values is { } levels)
        {
            AddValues(levels, new ValueSeries("Noise Level", "dB", Explain.NoiseLevelSeries, GraphConcept.None) { Zero = NoiseLevelZero }, offsets, nodes.NoiseLevel, null, series, cancellation);
        }

        if (_couplingGains.Values is { } gains)
        {
            AddValues(gains, new ValueSeries("Coupling Gain", "dB", Explain.CouplingGainSeries, GraphConcept.None) { Zero = CouplingGainZero, Divisor = 100 }, offsets, nodes.CouplingGain, null, series, cancellation);
        }
        AddBandwidth(offsets, nodes.CodedBandwidth, time, series, cancellation);
        void Sbr(LazyValues? values, ValueSeries kind, Node? anchor)
        {
            if (values?.Values is { } built && nodes.Sbr is not null)
            {
                AddValues(built, kind, offsets, anchor ?? nodes.Sbr, time, series, cancellation);
            }
        }

        Sbr(_sbrLists?.Size, new ValueSeries("SBR Data Size", "bytes", Explain.SbrDataSizeSeries, GraphConcept.BitDistribution) { OverTime = Explain.SbrDataSizeOverTimeSeries, IsSummed = true, InBits = true }, nodes.SbrDataSize);
        Sbr(_sbrLists?.Crossover, new ValueSeries(SeriesQuantities.SbrCrossover, "Hz", Explain.SbrCrossoverSeries, GraphConcept.CodedBandwidth), nodes.SbrRange);
        Sbr(_sbrLists?.Upper, new ValueSeries("SBR Upper Edge", "Hz", Explain.SbrUpperEdgeSeries, GraphConcept.CodedBandwidth), nodes.SbrRange);
        Sbr(_sbrLists?.Delta, new ValueSeries("SBR Delta Coding", "%", Explain.SbrDeltaSeries, GraphConcept.None) { Divisor = 10, Range = ValueRange.Between(0, 100) }, nodes.SbrDelta);
        AddHertz(_valueHertz, "Last Non-Zero Coefficient", Explain.LastCoefficientSeries, Explain.LastCoefficientOverTimeSeries, offsets, nodes.LastCoefficient, time, series, cancellation);
        AddEscapes(offsets, nodes.Escapes, series, cancellation);
        return categories;
    }

    // "Mid/Side Bands" per unit: the share of the bands of its common window pairs that are coded as mid/side, in percent, at the units that have such bands.
    private void AddMidSideBands(ReadOnlyMemory<double> offsets, Node? anchor, List<Series> series, CancellationToken cancellation)
    {
        if (_shareUnits == 0 || anchor is null)
        {
            return;
        }

        var values = new double[_shareUnits];
        double[]? own = _shareUnits == Count ? null : new double[_shareUnits];
        for (int i = 0, n = 0; i < Count; i++)
        {
            if (i % 4096 == 0)
            {
                cancellation.ThrowIfCancellationRequested();
            }

            if (_midSideShare[i] >= 0)
            {
                values[n] = _midSideShare[i] / 10.0;
                if (own is not null)
                {
                    own[n] = offsets.Span[i];
                }

                n++;
            }
        }

        series.Add(new Series("Mid/Side Bands", "%", SeriesAxis.FrameOffset, own is null ? offsets : own, values, anchor)
        {
            Description = Explain.MidSideBandsSeries,
            Concept = GraphConcept.StereoCoding,
            Quantity = "Mid/Side Bands",
        });
    }

    // "Prediction Bands" per unit: the share of the bands of its channel streams with predictor data that use prediction, in percent, at the units that have such a channel stream.
    private void AddPredictionBands(ReadOnlyMemory<double> offsets, Node? anchor, List<Series> series, CancellationToken cancellation)
    {
        if (_predictionShareUnits == 0 || anchor is null)
        {
            return;
        }

        var values = new double[_predictionShareUnits];
        double[]? own = _predictionShareUnits == Count ? null : new double[_predictionShareUnits];
        for (int i = 0, n = 0; i < Count; i++)
        {
            if (i % 4096 == 0)
            {
                cancellation.ThrowIfCancellationRequested();
            }

            if (_predictionShare[i] >= 0)
            {
                values[n] = _predictionShare[i] / 10.0;
                if (own is not null)
                {
                    own[n] = offsets.Span[i];
                }

                n++;
            }
        }

        series.Add(new Series("Prediction Bands", "%", SeriesAxis.FrameOffset, own is null ? offsets : own, values, anchor)
        {
            Description = Explain.PredictionBandsSeries,
            Quantity = "Prediction Bands",
        });
    }

    // "Long-Term Prediction Bands" per unit, as "Prediction Bands".
    private void AddShare(ChunkedList<short> shares, int units, string name, string description, ReadOnlyMemory<double> offsets, Node? anchor, List<Series> series, CancellationToken cancellation)
    {
        if (units == 0 || anchor is null)
        {
            return;
        }

        var values = new double[units];
        double[]? own = units == Count ? null : new double[units];
        for (int i = 0, n = 0; i < Count; i++)
        {
            if (i % 4096 == 0)
            {
                cancellation.ThrowIfCancellationRequested();
            }

            if (shares[i] >= 0)
            {
                values[n] = shares[i] / 10.0;
                if (own is not null)
                {
                    own[n] = offsets.Span[i];
                }

                n++;
            }
        }

        series.Add(new Series(name, "%", SeriesAxis.FrameOffset, own is null ? offsets : own, values, anchor)
        {
            Description = description,
            Quantity = name,
        });
    }

    // "Transposer Pitch" per unit: the highest pitch in bins that a harmonic frame of the unit states, at the units that have one.
    private void AddPitch(ReadOnlyMemory<double> offsets, Node? anchor, List<Series> series, CancellationToken cancellation)
    {
        if (_pitchUnits == 0 || anchor is null)
        {
            return;
        }

        var values = new double[_pitchUnits];
        double[]? own = _pitchUnits == Count ? null : new double[_pitchUnits];
        for (int i = 0, n = 0; i < Count; i++)
        {
            if (i % 4096 == 0)
            {
                cancellation.ThrowIfCancellationRequested();
            }

            if (_pitch[i] >= 0)
            {
                values[n] = _pitch[i];
                if (own is not null)
                {
                    own[n] = offsets.Span[i];
                }

                n++;
            }
        }

        series.Add(new Series("Transposer Pitch", "bins", SeriesAxis.FrameOffset, own is null ? offsets : own, values, anchor)
        {
            Description = Explain.PitchSeries,
            Quantity = "Transposer Pitch",
        });
    }

    // "Pitch" as Speex's and WMA Voice's: the lag of each ACELP subframe (with its quarter) or of each channel stream's long-term prediction, in samples, at its unit's offset, which the lags of a unit share.
    private void AddPitchSeries(ReadOnlyMemory<double> offsets, Node? anchor, string description, ValueRange? range, List<Series> series, CancellationToken cancellation)
    {
        if (_lagTotal == 0 || anchor is null)
        {
            return;
        }

        var x = new double[_lagTotal];
        var y = new double[_lagTotal];
        for (int i = 0, n = 0; i < Count; i++)
        {
            if (i % 4096 == 0)
            {
                cancellation.ThrowIfCancellationRequested();
            }

            for (int k = 0; k < _lagCounts[i]; k++, n++)
            {
                x[n] = offsets.Span[i];
                y[n] = _lags[n] / 4.0;
            }
        }

        series.Add(new Series("Pitch", "samples", SeriesAxis.FrameOffset, x, y, anchor)
        {
            Description = description,
            Quantity = "Pitch",
            DeclaredRange = range,
        });
    }

    // "DRC Gain" per unit: the lowest gain the unit's DRC payload states, in dB, at the units that state one (a lower value is more attenuation).
    private void AddDrcGain(ReadOnlyMemory<double> offsets, Node? anchor, List<Series> series, CancellationToken cancellation, bool isUsac)
    {
        if (_drcGainUnits == 0 || anchor is null)
        {
            return;
        }

        var values = new double[_drcGainUnits];
        double[]? own = _drcGainUnits == Count ? null : new double[_drcGainUnits];
        for (int i = 0, n = 0; i < Count; i++)
        {
            if (i % 4096 == 0)
            {
                cancellation.ThrowIfCancellationRequested();
            }

            if (_drcGain[i] != int.MinValue)
            {
                values[n] = _drcGain[i] / 8.0;
                if (own is not null)
                {
                    own[n] = offsets.Span[i];
                }

                n++;
            }
        }

        series.Add(new Series("DRC Gain", "dB", SeriesAxis.FrameOffset, own is null ? offsets : own, values, anchor)
        {
            Description = Explain.DrcGainSeries,
            Quantity = "DRC Gain",
            DeclaredRange = isUsac || _hasUniDrcGain ? null : ValueRange.Between(-31.75, 32),
        });
    }

    // "Compression Gain" per unit: the compression_value of the unit's MPEG4_ancillary_data where its compression is on, in dB, at the units that state one (a lower value is more attenuation).
    private void AddCompressionGain(ReadOnlyMemory<double> offsets, Node? anchor, List<Series> series, CancellationToken cancellation)
    {
        if (_compressionGainUnits == 0 || anchor is null)
        {
            return;
        }

        var values = new double[_compressionGainUnits];
        double[]? own = _compressionGainUnits == Count ? null : new double[_compressionGainUnits];
        for (int i = 0, n = 0; i < Count; i++)
        {
            if (i % 4096 == 0)
            {
                cancellation.ThrowIfCancellationRequested();
            }

            if (_compressionGain[i] != int.MinValue)
            {
                values[n] = _compressionGain[i] / 10000.0;
                if (own is not null)
                {
                    own[n] = offsets.Span[i];
                }

                n++;
            }
        }

        series.Add(new Series("Compression Gain", "dB", SeriesAxis.FrameOffset, own is null ? offsets : own, values, anchor)
        {
            Description = Explain.CompressionGainSeries,
            Quantity = "Compression Gain",
            DeclaredRange = ValueRange.Between(-48.166, 48.164),
        });
    }

    // A figure per unit that the series keeps in hundredths, at the units that have a value.
    private void AddHundredths(ChunkedList<short> hundredths, int units, string name, string unit, string description, ReadOnlyMemory<double> offsets, Node? anchor, List<Series> series, CancellationToken cancellation)
    {
        if (units == 0 || anchor is null)
        {
            return;
        }

        var values = new double[units];
        double[]? own = units == Count ? null : new double[units];
        for (int i = 0, n = 0; i < Count; i++)
        {
            if (i % 4096 == 0)
            {
                cancellation.ThrowIfCancellationRequested();
            }

            if (hundredths[i] >= 0)
            {
                values[n] = hundredths[i] / 100.0;
                if (own is not null)
                {
                    own[n] = offsets.Span[i];
                }

                n++;
            }
        }

        series.Add(new Series(name, unit, SeriesAxis.FrameOffset, own is null ? offsets : own, values, anchor)
        {
            Description = description,
            Quantity = name,
        });
    }

    // "Escape-Coded Coefficients" per unit: the share of its non-zero coefficients that are escape-coded, in percent, at the units that have a non-zero coefficient.
    private void AddEscapes(ReadOnlyMemory<double> offsets, Node? anchor, List<Series> series, CancellationToken cancellation)
    {
        if (_escapeUnits == 0 || anchor is null)
        {
            return;
        }

        var values = new double[_escapeUnits];
        double[]? own = _escapeUnits == Count ? null : new double[_escapeUnits];
        for (int i = 0, n = 0; i < Count; i++)
        {
            if (i % 4096 == 0)
            {
                cancellation.ThrowIfCancellationRequested();
            }

            if (_escapeShare[i] >= 0)
            {
                values[n] = _escapeShare[i] / 10.0;
                if (own is not null)
                {
                    own[n] = offsets.Span[i];
                }

                n++;
            }
        }

        series.Add(new Series("Escape-Coded Coefficients", "%", SeriesAxis.FrameOffset, own is null ? offsets : own, values, anchor)
        {
            Description = Explain.EscapesSeries,
            Quantity = "Escape-Coded Coefficients",
        });
    }

    // "Intensity Stereo Bound" per unit, at the units that have one.
    private void AddBound(ReadOnlyMemory<double> offsets, Node? anchor, List<Series> series, CancellationToken cancellation)
    {
        if (IntensityUnits == 0)
        {
            return;
        }

        var x = new double[IntensityUnits];
        var values = new double[IntensityUnits];
        for (int i = 0, n = 0; i < Count; i++)
        {
            if (i % 4096 == 0)
            {
                cancellation.ThrowIfCancellationRequested();
            }

            if (_boundHertz[i] >= 0)
            {
                x[n] = offsets.Span[i];
                values[n++] = _boundHertz[i];
            }
        }

        series.Add(new Series("Intensity Stereo Bound", "Hz", SeriesAxis.FrameOffset, x, values, anchor)
        {
            Description = Explain.IntensityStereoBoundSeries,
            Concept = GraphConcept.StereoCoding,
            Quantity = SeriesQuantities.IntensityStereoBound,
        });
    }

    // "Coded Bandwidth" per unit, at the units that have a value, and "Coded Bandwidth Over Time", each interval's highest; the same for "Last Non-Zero Coefficient".
    private void AddBandwidth(ReadOnlyMemory<double> offsets, Node? anchor, TimeIndex? time, List<Series> series, CancellationToken cancellation) =>
        AddHertz(_hertz, "Coded Bandwidth", Explain.CodedBandwidthSeries, Explain.CodedBandwidthOverTimeSeries, offsets, anchor, time, series, cancellation);

    private void AddHertz(ChunkedList<int> hertz, string name, string description, string overTimeDescription, ReadOnlyMemory<double> offsets, Node? anchor, TimeIndex? time, List<Series> series,
        CancellationToken cancellation) =>
        AddValues(hertz, new ValueSeries(name, "Hz", description, GraphConcept.CodedBandwidth) { OverTime = overTimeDescription }, offsets, anchor, time, series, cancellation);

    // The numeric series of the units that have a value (0 or more; a unit without one holds -1), and where the description of the series over time is given, the figure of each interval:
    // its highest value, or its sum for a series of sizes.
    private void AddValues(ChunkedList<int> source, ValueSeries kind, ReadOnlyMemory<double> offsets, Node? anchor, TimeIndex? time, List<Series> series, CancellationToken cancellation)
    {
        int valued = 0;
        for (int i = 0; i < Count; i++)
        {
            if (i % 4096 == 0)
            {
                cancellation.ThrowIfCancellationRequested();
            }

            valued += source[i] >= 0 ? 1 : 0;
        }

        if (valued == 0)
        {
            return;
        }

        var values = new double[valued];
        ReadOnlyMemory<double> x = offsets;
        double[]? own = valued == Count ? null : new double[valued];
        for (int i = 0, n = 0; i < Count; i++)
        {
            if (i % 4096 == 0)
            {
                cancellation.ThrowIfCancellationRequested();
            }

            if (source[i] >= 0)
            {
                values[n] = kind.InBits ? Sbr.WholeBytes(source[i]) : (source[i] - kind.Zero) / kind.Divisor;
                if (own is not null)
                {
                    own[n] = offsets.Span[i];
                }

                n++;
            }
        }

        if (own is not null)
        {
            x = own;
        }

        series.Add(new Series(kind.Name, kind.Unit, SeriesAxis.FrameOffset, x, values, kind.OverTime is null ? anchor : null)
        {
            Description = kind.Description,
            Concept = kind.Concept,
            Quantity = kind.Name,
            DeclaredRange = kind.Range,
        });
        if (time is null || kind.OverTime is null)
        {
            return;
        }

        var starts = new List<double>();
        var figures = new List<double>();
        ReadOnlySpan<int> first = time.FirstUnits.Span;
        for (int interval = 0; interval < first.Length; interval++)
        {
            if (interval % 4096 == 0)
            {
                cancellation.ThrowIfCancellationRequested();
            }

            long figure = -1;
            for (int unit = first[interval]; unit < (interval + 1 < first.Length ? first[interval + 1] : Count); unit++)
            {
                if (source[unit] >= 0)
                {
                    figure = kind.IsSummed ? Math.Max(figure, 0) + source[unit] : Math.Max(figure, source[unit]);
                }
            }

            if (figure >= 0)
            {
                starts.Add(time.Starts.Span[interval]);
                figures.Add(kind.InBits ? Sbr.WholeBytes(figure) : (figure - kind.Zero) / kind.Divisor);
            }
        }

        if (starts.Count > 0)
        {
            series.Add(new Series($"{kind.Name} Over Time", kind.Unit, SeriesAxis.Seconds, starts.ToArray(), figures.ToArray(), anchor)
            {
                Description = kind.OverTime,
                Concept = kind.Concept,
                Quantity = kind.Name,
            });
        }
    }
}

// What a numeric series of per-unit values is: its name, which is its quantity, its unit and description, the description of the series over time (null where there is none), whether an
// interval of that one sums the values, and the divisor that turns a stored integer into the series' value, or that the values are bits shown as bytes (a sum is rounded once).
internal sealed record ValueSeries(string Name, string Unit, string Description, GraphConcept Concept)
{
    public string? OverTime { get; init; }

    public bool IsSummed { get; init; }

    public double Divisor { get; init; } = 1;

    // The stored integer that stands for the value 0, where the values can be negative.
    public int Zero { get; init; }

    public bool InBits { get; init; }

    public ValueRange? Range { get; init; }
}

// The values of a numeric series that exists from the first unit with one, so that a stream without any keeps nothing: the units before it hold -1.
internal sealed class LazyValues
{
    public ChunkedList<int>? Values { get; private set; }

    public void End(int count, int value)
    {
        if (Values is null && value < 0)
        {
            return;
        }

        if (Values is null)
        {
            Values = new();
            for (int unit = 0; unit < count; unit++)
            {
                Values.Add(-1);
            }
        }

        Values.Add(value);
    }
}

// The series of an SBR payload's own figures, one group so that a stream without SBR keeps one empty field for them.
internal sealed class SbrLists
{
    public LazySeries Coupling { get; } = new("SBR Coupling", CodingCategories.SbrCoupling, "SBR frame");

    public LazySeries Inverse { get; } = new("SBR Inverse Filtering", CodingCategories.SbrInverseFiltering, "noise floor band");

    public LazyValues Size { get; } = new();

    public LazyValues Crossover { get; } = new();

    public LazyValues Upper { get; } = new();

    public LazyValues Delta { get; } = new();
}

// A category series that exists from the first unit with a value, so that a stream without any keeps nothing: the units before it get empty units.
internal sealed class LazySeries(string name, IReadOnlyList<Category> categories, string valueLabel)
{
    private int _units;

    public List<byte> Values { get; } = [];

    public CategorySeriesBuilder? Builder { get; private set; }

    // Ends the unit with index count.
    public void End(int count)
    {
        if (Builder is null && Values.Count > 0)
        {
            Builder = new CategorySeriesBuilder(name, categories, valueLabel);
            for (; _units < count; _units++)
            {
                Builder.Add([]);
            }
        }

        if (Builder is not null)
        {
            Builder.Add(CollectionsMarshal.AsSpan(Values));
            _units++;
        }

        Values.Clear();
    }
}
