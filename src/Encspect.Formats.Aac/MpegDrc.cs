namespace Encspect.Formats.Aac;

// MPEG-D DRC (ISO/IEC 23003-4:2025): what the static payloads uniDrcConfig() (Table 57) and loudnessInfoSet() (Table 58) state, and the parts of them the dynamic payload uniDrcGain()
// (Table 55) is read with. Nothing here is applied to audio. The reader of the static payloads is MpegDrcReader; the reader of uniDrcGain() is BlockReader.ReadUniDrcGain.
// The structure follows libxaac's decoder/drc_src (Apache License 2.0, THIRD-PARTY-NOTICES.md), checked against the specification's tables.

// One downmixInstructions() or downmixInstructionsV1() (Tables 63 and 64).
internal sealed record DownmixInstructions(int Id, int TargetChannelCount, int TargetLayout, bool HasCoefficients, bool IsV1);

// The parameters of one gain sequence of uniDrcGain(), from the gain set that holds it: the coding profile (Table A.18), the interpolation (Table A.19), whether the last node is
// always at the end of the frame, the time alignment and the custom time resolution (0 where the default applies).
internal sealed record GainSequence(int CodingProfile, int Interpolation, bool FullFrame, bool TimeAlignment, int TimeDeltaMin)
{
    // The sequence of a V1 payload no gain set refers to: libxaac reads such a sequence with a zeroed parameter set, which is regular coding with spline interpolation.
    public static readonly GainSequence Default = new(0, 0, false, false, 0);

    // Whether uniDrcGain() carries a drcGainSequence() for it (Table 55: gainCodingProfile below 3).
    public bool IsCoded => CodingProfile < 3;
}

// One gain set of a drcCoefficientsUniDrc() or drcCoefficientsUniDrcV1(): its bands and the sequences they use.
internal sealed record GainSet(GainSequence Parameters, int BandCount, IReadOnlyList<int> SequenceIndexes);

// One drcCoefficientsUniDrc() or drcCoefficientsUniDrcV1() (Tables 67 and 68): the DRC location (Table 3: 1 is the uniDrc() payload), the frame size where it states one, the gain sets
// and, in the order uniDrcGain() carries them, the gain sequences.
internal sealed record DrcCoefficients(bool IsV1, int Location, int? FrameSize, IReadOnlyList<GainSet> GainSets, IReadOnlyList<GainSequence> Sequences);

// One drcInstructionsUniDrc() or drcInstructionsUniDrcV1() (Tables 72 and 73), reduced to what the statistics and the next fields depend on.
internal sealed record DrcInstructions(bool IsV1, int SetId, int Location, int DownmixId, int AdditionalDownmixIds, int Effect, int ChannelGroups, int DependsOnSet, bool NoIndependentUse, bool IsBasic = false);

// One loudness measurement of a loudnessInfo(): its method definition (Table A.50), the value in the method's unit (null for a reserved coding), the measurement system (Table A.51) and the
// reliability (Table A.52).
internal sealed record LoudnessMeasurement(int Method, double Value, int System, int Reliability);

// One loudnessInfo() or loudnessInfoV1() (Tables 59 and 60): the DRC set and downmix it describes, the peaks in dBFS and dBTP (null where undefined, Tables A.47 and A.48) and its measurements.
internal sealed record LoudnessInfo(bool IsAlbum, bool IsV1, int DrcSetId, int DownmixId, double? SamplePeak, double? TruePeak, IReadOnlyList<LoudnessMeasurement> Measurements)
{
    // The measurement system and reliability of the true peak (Tables A.51 and A.52); 0 where there is none.
    public int TruePeakSystem { get; init; }

    public int TruePeakReliability { get; init; }

    // The equalization set a loudnessInfoV1() is for; null for a loudnessInfo(), which has none.
    public int? EqSetId { get; init; }
}

// A loudnessInfoSet(): the album entries, then the track entries, with the entries of the V1 extension (Table 61) after the others.
internal sealed class LoudnessInfoSet(IReadOnlyList<LoudnessInfo> infos, byte[] bytes, bool isComplete = true) : IEquatable<LoudnessInfoSet>
{
    // Whether the payload read to its end; where it did not, the reader stands inside it and what follows is not at a known position.
    public bool IsComplete => isComplete;

    public IReadOnlyList<LoudnessInfo> Infos => infos;

    // The payload as it stands in the stream, to tell a repeated one from a changed one.
    public byte[] Bytes => bytes;

    // Whether it holds no album loudness and one loudnessInfo() of DRC set 0 and downmix 0 with a sample peak, no true peak and one measurement, as exhale writes it (docs/formats/aac.md).
    public bool IsSingleMeasurement => infos is [{ IsAlbum: false, IsV1: false, DrcSetId: 0, DownmixId: 0, SamplePeak: not null, TruePeak: null, Measurements.Count: 1 }];

    public bool Equals(LoudnessInfoSet? other) => other is not null && bytes.AsSpan().SequenceEqual(other.Bytes);

    public override bool Equals(object? obj) => Equals(obj as LoudnessInfoSet);

    public override int GetHashCode() => bytes.Length;
}

// A uniDrcConfig(): the sample rate it states, the base layout, the downmixes, the coefficients and the DRC sets.
internal sealed class MpegDrcConfig(byte[] bytes) : IEquatable<MpegDrcConfig>
{
    public byte[] Bytes => bytes;

    // bsSampleRate + 1000 where sampleRatePresent is 1, else null (the audio codec's rate applies).
    public int? SampleRate { get; init; }

    public int BaseChannelCount { get; init; }

    public IReadOnlyList<DownmixInstructions> Downmixes { get; init; } = [];

    public IReadOnlyList<DrcCoefficients> Coefficients { get; init; } = [];

    public IReadOnlyList<DrcInstructions> Instructions { get; init; } = [];

    // Whether the payload read to its end without a field the reader could not follow; the gain sequences are only known then.
    public bool IsComplete { get; init; }

    // The coefficients the in-stream gains (drcLocation 1, Table 3) are read with: a V1 payload before a V0 one for the same location (6.1.2.3), or none.
    public DrcCoefficients? GainCoefficients => Coefficients.LastOrDefault(c => c.IsV1 && c.Location == 1) ?? Coefficients.LastOrDefault(c => c.Location == 1);

    public bool Equals(MpegDrcConfig? other) => other is not null && bytes.AsSpan().SequenceEqual(other.Bytes);

    public override bool Equals(object? obj) => Equals(obj as MpegDrcConfig);

    public override int GetHashCode() => bytes.Length;
}
