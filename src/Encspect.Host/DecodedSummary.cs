using Encspect.Core;

namespace Encspect.Host;

// How a file's verification reads in a list, over its audio streams. The values are the order a list sorts by; NotDecoded sorts after them.
public enum VerificationState
{
    // A stored checksum differs.
    Differs = 1,

    // Checksums are stored, but not all were compared, or none covers all of the audio.
    Unknown = 2,

    NoChecksum = 3,

    Verified = 4,

    // No decoder handles the coding, the stream cannot be decoded, or the file holds no audio stream.
    NotDecoded = 5,
}

// The figures of a summary that only an analysis with the audio decoded has (ReportSummary.Decoded). Levels are tenths of their unit, frequencies
// hertz. A figure is null where the analysis has none; Absent says why, where the audio was measured and the figure does not exist.
public sealed record DecodedSummary
{
    // The verdict over the audio streams' verification: false where one stream's is false, true where every audio stream has
    // a verification and each is true, null otherwise (including a file without audio streams).
    public bool? IsVerified { get; init; }

    public VerificationState State { get; init; } = VerificationState.NotDecoded;

    // The verification of the stream that decided the state, in the words of the text report (VerificationText), without its verdict.
    public string? Verification { get; init; }

    // The spectral cutoff of the first audio stream's combined spectrum.
    public int? SpectralCutoff { get; init; }

    public int? SpectralBandwidth { get; init; }

    // The lower rate of the highest Nyquist edge.
    public int? NyquistEdgeRate { get; init; }

    public int? PartialCutoff { get; init; }

    // In tenths of a dB per kilohertz.
    public int? SpectralSlopeTenths { get; init; }

    // The spectral cutoff of the side spectrum; null without a pair of channels.
    public int? SideCutoff { get; init; }

    // The frequency from which the inter-channel coherence of the pair stays at 85 % or more.
    public int? CoherenceFrom { get; init; }

    // The frequency from which the combined spectrum's fine structure repeats that of the band an offset lower, up to the top of the content.
    public int? ReplicatedBandsFrom { get; init; }

    // The share of the cells with signal that are spectral holes, in tenths of a percent.
    public int? SpectralHolesTenths { get; init; }

    // The highest over the channels; a stream whose samples are all 0 has none.
    public int? SamplePeakTenths { get; init; }

    public long? ClippingRuns { get; init; }

    // Null for a stream that states no sample rate.
    public long? SilentStretches { get; init; }

    // The changes of Low Bits Unused between spans (integers only), and the grid of the changes in samples, null where none is found.
    public long? LowBitsChanges { get; init; }

    public int? LowBitsGrid { get; init; }

    public int? TruePeakTenths { get; init; }

    public int? IntegratedLoudnessTenths { get; init; }

    public int? LoudnessRangeTenths { get; init; }

    // Why a figure that has no value does not exist, by the ID of its column (SummaryColumns), in the words of the detail window.
    public IReadOnlyDictionary<string, string> Absent { get; init; } = new Dictionary<string, string>();

    // How much of the audio the figures cover, where samples were lost or withheld or the decoding stopped early; null where they cover all.
    public string? Coverage { get; init; }

    // The findings that decoding added to those of the analysis without it, which a front end that made both sets.
    public int AddedErrors { get; init; }

    public int AddedWarnings { get; init; }

    public int AddedInfos { get; init; }

    // When the audio was decoded and by which version, which a front end that keeps the figures sets; From leaves them null.
    public DateTime? DecodedAt { get; init; }

    public string? DecodedBy { get; init; }

    private const string NothingMeasured = "nothing was measured";

    // The columns of the figures above.
    private static readonly string[] Figures =
    [
        "integrated-loudness", "loudness-range", "maximum-true-peak-level", "sample-peak", "spectral-cutoff", "spectral-bandwidth", "partial-cutoff",
        "side-cutoff", "nyquist-edge-rate", "coherence-from", "replicated-bands-from", "spectral-slope", "spectral-holes", "clipping-runs",
        "silence-stretches", "low-bits-changes",
    ];

    public static DecodedSummary From(Report report)
    {
        ArgumentNullException.ThrowIfNull(report);

        List<StreamInfo> audio = [.. report.Streams.Where(s => s.Kind == StreamKind.Audio)];
        bool? verified = ReportSummary.VerdictOf(audio);
        // A stream without a verification had nothing handed to a decoder: protected audio, or none at all.
        StreamInfo? undecoded = audio.FirstOrDefault(s => s.Verification is null or { Decoding: DecodeStatus.NoDecoder or DecodeStatus.NotPossible });
        VerificationState state = verified == false ? VerificationState.Differs
            : verified == true ? VerificationState.Verified
            : audio.Count == 0 || undecoded is not null ? VerificationState.NotDecoded
            : audio.All(s => s.Verification?.Checksums.All(c => c.Stored == 0) ?? true) ? VerificationState.NoChecksum
            : VerificationState.Unknown;
        StreamVerification? deciding = (verified == false ? audio.First(s => s.Verification?.IsVerified == false)
            : audio.FirstOrDefault(s => s.Verification?.IsVerified != true) ?? audio.FirstOrDefault())?.Verification;
        string? sentence = state == VerificationState.NotDecoded
            ? audio.Count == 0 ? "the file holds no audio stream"
                : undecoded!.Verification switch
                {
                    null => undecoded.IsProtected ? "the audio is protected" : "the audio was not decoded",
                    { Decoding: DecodeStatus.NoDecoder } => "no decoder handles this coding",
                    _ => "the stream cannot be decoded",
                }
            : deciding is null ? null : VerificationText.Details(deciding);

        var decoded = new DecodedSummary { IsVerified = verified, State = state, Verification = sentence };
        StreamInfo? first = audio.Count > 0 ? audio[0] : null;
        if (first?.Measurements is { Status: not (MeasurementStatus.NotPossible or MeasurementStatus.Failed) } measured)
        {
            return decoded.With(measured, first);
        }

        // No figure exists, and the record, or else the verdict, says why. Without either, none was asked for.
        string? why = first?.Measurements is { } failed ? failed.Reason ?? "the measurement failed"
            : state == VerificationState.NotDecoded ? sentence
            : audio.Any(s => s.Verification?.Decoding is DecodeStatus.Stopped or DecodeStatus.Failed) ? NothingMeasured
            : null;
        return why is null ? decoded : decoded with { Absent = Figures.ToDictionary(column => column, _ => why, StringComparer.Ordinal) };
    }

    private DecodedSummary With(StreamMeasurements m, StreamInfo stream)
    {
        var absent = new Dictionary<string, string>(StringComparer.Ordinal);
        IReadOnlyList<MeasurementLine> lines = MeasurementText.Lines(m, isLossy: false);
        SpectrumFigures? spectrum = m.Spectrum;
        LevelFigures? levels = m.Levels;

        // A spectrum made for the replicated bands alone has no other figure.
        if (spectrum is { IsReplicatedBandsOnly: false })
        {
            Why("spectral-cutoff", MeasurementText.Cutoff(spectrum.Cutoff));
            Why("spectral-bandwidth", MeasurementText.Bandwidth(spectrum.Bandwidth));
            Why("nyquist-edge-rate", "none found");
            Why("spectral-slope", MeasurementText.Slope(spectrum.Slope));
            Why("partial-cutoff", MeasurementText.PartialCutoff(spectrum.PartialCutoff));
            if (spectrum.MidSide is { } pair)
            {
                Why("side-cutoff", MeasurementText.Cutoff(pair.SideCutoff));
            }

            if (spectrum.Coherence is { IsSearched: true } coherence)
            {
                Why("coherence-from", MeasurementText.Coherence(coherence));
            }

            if (spectrum.Holes.IsSearched)
            {
                Why("spectral-holes", "none with signal");
            }
        }

        if (spectrum?.ReplicatedBands is { IsSearched: true } bands)
        {
            Why("replicated-bands-from", MeasurementText.ReplicatedBands(bands));
        }

        if (levels is not null)
        {
            Why("sample-peak", "none (every sample is 0)");
            if (!levels.HasBitDepthAndClipping)
            {
                Why("clipping-runs", "not measured for converted audio");
            }

            if (levels.MinimumSilentStretch == 0)
            {
                Why("silence-stretches", "not measured (the stream states no sample rate)");
            }

            if (levels.Spans is null)
            {
                Why("low-bits-changes", "not measured for these samples");
            }
        }

        WhyLine("integrated-loudness", MeasurementFigure.IntegratedLoudness, MeasurementFigure.Loudness);
        WhyLine("loudness-range", MeasurementFigure.LoudnessRange, MeasurementFigure.Loudness);
        WhyLine("maximum-true-peak-level", MeasurementFigure.MaximumTruePeakLevel);

        // Without levels no sample reached the measurements (every frame withheld, or none decoded), which the coverage explains.
        string? coverage = CoverageOf(m, stream);
        if (levels is null)
        {
            foreach (string column in Figures)
            {
                absent.TryAdd(column, coverage is null ? m.Reason ?? NothingMeasured : NothingMeasured);
            }
        }

        DecodedSummary filled = this with
        {
            SpectralCutoff = spectrum?.Cutoff is { IsFound: true } cutoff ? cutoff.Frequency : null,
            SpectralBandwidth = spectrum?.Bandwidth is { IsFound: true } bandwidth ? bandwidth.Frequency : null,
            NyquistEdgeRate = spectrum?.NyquistEdges is { Count: > 0 } edges ? edges[0].LowerRate : null,
            SpectralSlopeTenths = spectrum?.Slope is { IsFound: true } slope ? slope.TenthsOfDbPerKilohertz : null,
            PartialCutoff = spectrum?.PartialCutoff is { IsFound: true } partial ? partial.Frequency : null,
            SideCutoff = spectrum?.MidSide?.SideCutoff is { IsFound: true } side ? side.Frequency : null,
            CoherenceFrom = spectrum?.Coherence is { IsFound: true } from ? from.FromFrequency : null,
            ReplicatedBandsFrom = spectrum?.ReplicatedBands is { IsFound: true } replicated ? replicated.FromFrequency : null,
            SpectralHolesTenths = spectrum?.Holes is { CellsWithSignal: > 0 } holes ? holes.ShareTenths : null,
            SamplePeakTenths = levels?.Stream.SamplePeakTenths is { } peak && peak != MeasurementLimits.NoLevel ? peak : null,
            ClippingRuns = levels is { HasBitDepthAndClipping: true } ? levels.Stream.ClippingRuns : null,
            SilentStretches = levels is { MinimumSilentStretch: > 0 } ? levels.Stream.SilentStretches : null,
            LowBitsChanges = levels?.Spans?.Changes,
            LowBitsGrid = levels?.Spans is { Grid: > 0 } spans ? spans.Grid : null,
            TruePeakTenths = m.TruePeak is { NotMeasured: null, StreamTenths: var truePeak } && truePeak != MeasurementLimits.NoLevel ? truePeak : null,
            IntegratedLoudnessTenths = m.Loudness is { NotMeasured: null, IntegratedAbsence: LoudnessAbsence.None, IntegratedTenths: var integrated } && integrated != MeasurementLimits.NoLevel ? integrated : null,
            LoudnessRangeTenths = m.Loudness is { NotMeasured: null, RangeAbsence: LoudnessAbsence.None, RangeTenths: var range } ? range : null,
        };

        return filled with { Absent = absent, Coverage = coverage };

        void Why(string column, string reason) => absent[column] = reason;

        // The first line of the detail window the figure has: its own, or the one that says why none of its group was measured.
        void WhyLine(string column, params MeasurementFigure[] figures)
        {
            if (lines.FirstOrDefault(l => figures.Contains(l.Figure)) is { } line)
            {
                Why(column, line.Text);
            }
        }
    }

    private static string? CoverageOf(StreamMeasurements m, StreamInfo stream)
    {
        var why = new List<string>();
        if (m.WithheldSamples > 0)
        {
            why.Add(MeasurementText.WithheldText(m));
        }

        if (m.LostSamples > 0)
        {
            why.Add($"{Counts.Of(m.LostSamples, "sample", "samples")} lost");
        }

        if (m.Status == MeasurementStatus.Stopped)
        {
            why.Add("measuring stopped before the end of the stream");
        }
        else if (m.Status is MeasurementStatus.Incomplete or MeasurementStatus.FormatChanged)
        {
            why.Add(m.Reason ?? "frames were not decoded");
        }

        if (why.Count == 0)
        {
            return null;
        }

        long total = Math.Max(stream.Samples, m.Samples + m.SkippedSamples);
        return $"covers {StreamInfo.Amount(m.Samples, 0, m.SampleRate) ?? "none"} of {StreamInfo.Amount(total, 0, m.SampleRate) ?? "the audio"}; {string.Join("; ", why)}";
    }
}
