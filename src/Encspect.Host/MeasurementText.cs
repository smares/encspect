using System.Globalization;
using Encspect.Core;
using Encspect.Host.Measurement;

namespace Encspect.Host;

// One line of a stream's measurements in the text output and the front ends: the figure's name (the names the BWF bext chunk uses
// for the loudness values it states, where the figure is the same kind), its value text, and the description and topic that --explain
// and the GUI's hover text show, as a node's have. Constant strings, never built per stream.
// The figure a line shows, which front ends select lines by instead of the display name.
public enum MeasurementFigure
{
    Measured,

    SpectralCutoff,
    SpectralBandwidth,
    NyquistEdge,
    SpectralSlope,
    PartialCutoff,
    MidSide,
    InterChannelCoherence,
    ReplicatedBands,
    SpectralHoles,
    Loudness,
    IntegratedLoudness,
    LoudnessRange,
    MaximumMomentaryLoudness,
    MaximumShortTermLoudness,
    MaximumTruePeakLevel,
    SamplePeak,
    RmsLevel,
    DcOffset,
    Clipping,
    DigitalSilence,
    ZeroSamples,
    UltrasonicBandPower,
    HasOnly16BitValues,
    HasOnly24BitValues,
    LowBitsUnused,
    LowBitsUnusedBySpan,
    SpansAboveLowBitsUnused,
    ChangesOfLowBitsUnused,
    GridOfTheChanges,
    ChannelsWithEqualLowBitsUnused,

    // A line of the stated block (StatedText), which the GUI's Figures panel lists above the measured ones.
    Stated,

    // The DSD to PCM conversion record, which the GUI's Figures panel lists after the header line; the text report has it in that line.
    Conversion,
}

public sealed record MeasurementLine(MeasurementFigure Figure, string Name, string Text, string Description, string? Topic);

// How measurements read: the lines under a stream's "Verified:" line, and the units of the integers the model holds.
public static class MeasurementText
{
    public const string MeasuredDescription = "What the host computed from the stream's decoded audio, as the decoder wrote it before any trimming. These figures are measured, not written by the file's creator. The lost samples here are the positions between the first and the last unit the parser handed over that no decoded block covers, a stage after the stream's own lost samples, which the parser counts without decoding. A share beside a count of lost or withheld samples is of the coded samples: those measured, lost, withheld and trimmed.";

    public const string SpectralCutoffDescription = "The frequency where the frames' own steps end, found by walking up from the largest step of the average spectrum: never below that step, and equal to it on a sharp edge. It comes with the size of the step, where the transition to it starts and how many of the frames with signal show a step there. It is a measured edge, not the lowpass frequency an encoder states.";

    public const string SpectralBandwidthDescription = "The highest frequency at which the average spectrum stands at least 20 dB above a flat floor that reaches the top of the search (99 % of Nyquist) and is at least 1 kHz wide, with the floor's level. The cutoff measures an edge, a step between two bands; the bandwidth measures where the spectrum meets a floor, steep or gentle. It is not the bandwidth a coder codes or the lowpass frequency an encoder states.";

    public const string NyquistEdgeDescription = "A step of the average spectrum at the Nyquist frequency (half the sample rate) of a lower common sample rate, found where the step is 25 dB or more, its peak lies within 3 % under that frequency and not above the first row over it, the spectrum does not go on falling above it, and half of the frames with signal show it. The band of 1 kHz above that frequency is set against the band it mirrors under it: its level against the mirror's is an upper bound on what the band holds of images, since it holds the quantization floor and the analysis window's leakage as well. It names a coincidence of frequency: a converter's lowpass, an encoder's or a mastering lowpass at that frequency read the same, and the figure says nothing about where the audio came from.";

    public const string PartialCutoffDescription = "The frequency at which the most frames with signal show a ceiling of their own: the band under it at least 30 dB above the mean power of everything above it, up to 99 % of Nyquist. It finds an edge that only part of the stream has (lossy tracks joined with others, a lossy intro), which the average spectrum hides. It is a count of frames, not a verdict.";

    public const string MidSideDescription = "The spectral cutoff of the average spectra of the mid signal ((left + right) / 2) and the side signal ((left - right) / 2) of the pair of channels the layout names front left and front right, or of the two channels of a stream without a layout, worked out from the complex bins of each frame. The frames with signal are those of each spectrum itself. They are views of the pair, not channels: the combined spectrum and the other figures do not include them.";

    public const string InterChannelCoherenceDescription = "The lowest frequency from which the magnitude-squared coherence of the pair of channels (front left and right, or the two channels of a stream without a layout) stays at 85 % or more up to the end of the content, found in 1 kHz bands of the cross-spectrum averaged over the stream, where the band under it is less coherent. Coherence is the share of one channel's power that a fixed linear filter from the other channel predicts. It is a figure of the decoded audio: intensity stereo, a side signal that was coded as nothing and content that is nearly mono all read near 100 %, and the figure does not tell them apart. A parser's stated intensity stereo bound is set beside it as figures.";

    public const string InterChannelCoherenceTopic = Topics.InterChannelCoherence;

    public const string ReplicatedBandsDescription = "The stretch of frequencies, from its lower edge up to the top of the content, whose fine structure repeats that of the band a fixed offset lower, frame after frame: the rows' logarithms minus their mean over 150 Hz on each side, correlated at 0.5 or more in at least half of the frames with signal, tested on every second frame in bands of 1 kHz (at least 21 rows), counting a band's frame only where the band differs from the previous frame tested, so that a steady signal is not many trials. Spectral band replication, spectral extension and folding copy spectrum upward like this; the figure cannot tell them apart, nor from other copies, and a sustained harmonic sound matches itself too, which a check on offsets under 1 kHz leaves out. It is computed from the decoded audio, not written by the file's creator.";

    public const string ReplicatedBandsTopic = Topics.ReplicatedBands;

    public const string ReplicatedBandsSeriesDescription = "For each band of 1 kHz (at least 21 rows) from 1 kHz up, starting every quarter band, the share of the frames with signal in which its fine structure correlates at 0.5 or more with the band at the offset where it does so in the most frames; the offset is in the hover text.";

    public const string SpectralSlopeDescription = "Where the average spectrum is still falling at the top of the search (99 % of Nyquist): the run of 1 kHz bands, from the top band down, that each stand 3 dB or more above the band over them, started where the top band is at least 5 dB under the band below it, with how far the spectrum falls over it and how fast. It is found whether or not a cutoff or a bandwidth is found, since a fall can end in a floor less than 2 kHz wide (at least the top band, short of the band under it); the text line shows it only where no cutoff is found. It is measured at the top of the search, not a line fitted over the whole spectrum.";

    public const string SpectralHolesDescription = "The share of the cells with signal in which a row reads at least 30 dB under both the 1 kHz of rows under it and the 1 kHz over it. A cell is a row in one frame, counted where the frame has signal at that row, from 2 kHz up to the cutoff's edge where one is found, else to where the spectral bandwidth's floor starts, else to 99 % of Nyquist. It counts what the audio shows and says nothing about where a gap came from; the mid and side spectra have shares of their own.";

    public const string MeasuredTopic = Topics.Measurements;

    public const string MidSideTopic = Topics.MidSideSpectra;

    public const string SpectralHolesTopic = Topics.SpectralHoles;

    public const string SpectralBandwidthTopic = Topics.SpectralBandwidth;

    public const string SpectralSlopeTopic = Topics.SpectralSlope;

    public const string NyquistEdgeTopic = Topics.NyquistEdge;

    public const string SpectralCutoffTopic = Topics.SpectralCutoff;

    public const string SpectrogramDescription = "The average power over time and frequency of the decoded audio: 512 rows from 0 Hz to Nyquist and up to 1,024 columns of the FFT hops, with 0 dB the power of the bin a full-scale sine is centered on. A row is the mean of its bins (4 at 4,096 points, 8 at 8,192, 16 at 16,384) and the window shares the sine among the bin and its two neighbors, so that sine reads 10 log10(1.5 / bins) dB in its row where both neighbors are in it (-4.3, -7.3 and -10.3 dB at 4, 8 and 16 bins) and 10 log10(1.25 / bins) where one is in the next row.";

    public const string SpectrogramTopic = Topics.Spectrogram;

    public const string WaveformDescription = "The smallest and largest sample of each channel in each column of the spectrogram's time axis, in 16-bit sample codes.";

    public const string SpectrumDescription = "The average level of each of 512 rows from 0 Hz to Nyquist over all frames, in tenths of a dB relative to the power of the bin a full-scale sine is centered on (a row is the mean of its bins, so that sine reads 10 log10(1.5 / bins) dB in its row where both neighboring bins are in it, -4.3 dB at 4 bins a row, -7.3 at 8, -10.3 at 16, and 10 log10(1.25 / bins) where one is in the next row), for the channels together (all but the LFE) and for each channel.";

    public const string SamplePeakDescription = "The largest sample magnitude of each channel in decibels relative to full scale, where the most negative integer code counts as full scale; the stream's figure is the highest of the channels. A channel whose samples are all 0 has no peak.";

    public const string RmsDescription = "The root mean square of the samples in decibels relative to full scale, where a full-scale square wave reads 0 dBFS and a full-scale sine 3.01 dB lower. The stream's figure covers all measured channels together.";

    public const string DcOffsetDescription = "The mean of each channel's samples as a percentage of full scale and in decibels relative to full scale; the stream's figure is that of the channel with the largest offset.";

    public const string ClippingDescription = "Runs of at least 3 consecutive samples at the same extreme: the most negative or the most positive code of the bits in use (the declared width less the low bits unused, from 8 bits in use on; a float stream whose samples are all on the 16-bit or the 24-bit grid has the extremes of that grid), otherwise full scale (a float at or beyond it). Three is a convention of this analysis, not of a specification, and a run ends at a gap.";

    public const string DigitalSilenceDescription = "Stretches of sample frames in which every channel is exactly 0 and that last at least 10 ms (the rate divided by 100, rounded up, in samples): how many, the samples in them and the longest, and the stretch that starts the measured samples and the one that ends them, which count only from the same length. A stretch ends at a gap in the decoded blocks, and each part must reach the minimum on its own. Ten milliseconds is a convention of this analysis, not of a specification.";

    public const string ZeroSamplesDescription = "All the sample frames in which every channel is exactly 0, wherever they are: the digital silence, and also the zeros of quiet audio and of a sine's zero crossings, whatever the length of the stretch. It is a count of samples, not a stretch of silence.";

    public const string LowBitsUnusedDescription = "The low bits that are 0 in every sample of the stream, found from the OR of all samples, and the largest sample magnitude reached. It is a figure of the samples, not of the file's header.";

    public const string LowBitsUnusedBySpanDescription = "How many spans of 32 consecutive samples of one channel have each count of low bits that are 0 in all their samples, all channels together. A span whose samples are all 0 has no count and is listed apart; a thin span, whose largest sample needs fewer than 4 bits above the zeroed ones, is counted here and listed apart.";

    public const string SpansAboveLowBitsUnusedDescription = "The spans whose count of unused low bits is above the stream's Low Bits Unused, as a share of the spans that have a count. It is 0 where every span has the same count, as in audio truncated to fewer bits or scaled by a power of two.";

    public const string ChangesOfLowBitsUnusedDescription = "The spans, neither silent, short (fewer than 32 samples) nor thin, whose count differs from the count of the same channel's previous such span. A gap in the decoded positions ends the comparison.";

    public const string GridOfTheChangesDescription = "The largest power of two from 256 to 65,536 samples such that at least 95% of the moments (the span positions at which some channel's count changes) fall within one span of the phase with the most moments, given at least 20 moments; none otherwise. The phase is free, so a stream cut off its grid keeps it. The 20 moments, the 95% and the range are conventions of this analysis.";

    public const string ChannelsWithEqualLowBitsUnusedDescription = "The share of the times at which no channel's span is silent and every channel has the same count of unused low bits. It is given for streams of several channels.";

    public const string LowBitsPerSpanTopic = Topics.LowBitsPerSpan;

    public const string HasOnly16BitValuesDescription = "Whether every float sample is a whole multiple of 2^-15 within [-1, 1), the grid of 16-bit integer audio. It is a figure of the samples, not of the file's header.";

    public const string HasOnly24BitValuesDescription = "Whether every float sample is a whole multiple of 2^-23 within [-1, 1), the grid of 24-bit integer audio. It is a figure of the samples, not of the file's header.";

    public const string LoudnessDescription = "The loudness of the decoded audio as ITU-R BS.1770-5 defines it: the signal is K-weighted, its mean square taken over blocks of 400 ms and summed over the channels with their weights, and the blocks are gated. It is computed from the decoded audio; a loudness the file states is another figure.";

    public const string IntegratedLoudnessDescription = "The loudness of the whole stream (BS.1770-5 equation 5): blocks of 400 ms every 100 ms, K-weighted and channel-weighted, keeping those above -70 LUFS and above a gate 10 LU below the average loudness of those, each block on its own (a stream of more than about 3.6 hours is gated on a histogram of 0.01 LU steps, which the figure then states). Computed from the decoded audio.";

    public const string LoudnessRangeDescription = "The spread of the short-term loudness (3 s windows every 100 ms) between its 10th and its 95th percentile, after gating at -70 LUFS and 20 LU below the average, as EBU Tech 3342 defines it. A stream with more than 131,072 such values (about 3.6 hours) is gated on a histogram of 0.01 LU steps instead, which the figure then states. It is computed from the decoded audio, not written by the file's creator.";

    public const string MaximumMomentaryLoudnessDescription = "The highest momentary loudness: the loudness of 400 ms blocks, rectangular, taken every 20 ms (the analyzer's step; EBU Tech 3341 test 13 needs a window that can start at any multiple of 20 ms). It is computed from the decoded audio, not written by the file's creator.";

    public const string MaximumShortTermLoudnessDescription = "The highest short-term loudness: the loudness of 3 s windows taken every 100 ms (EBU R 128). It is computed from the decoded audio, not written by the file's creator.";

    public const string TruePeakDescription = "The highest value of the waveform between the samples, found by oversampling with the filter of ITU-R BS.1770-5 Annex 2 (4 times below 96 kHz, 2 times from 96 kHz, none from 192 kHz, where it is the sample peak), in dBTP relative to full scale. Never below the sample peak; the stream's figure is the highest channel's.";

    public const string ShortTermSeriesDescription = "The short-term loudness (a window of 3 s) in LUFS, one value every 100 ms, merged in pairs as the stream grows so that at most 1,024 points remain; each point is the energy average of the values it covers, at the end of the window of the first of them, and a silent stretch reads -70 LUFS.";

    public const string LoudnessPanelDescription = "The short-term loudness (a window of 3 s) over time, with the figures of the loudness measurement: the integrated loudness, the loudness range, the maxima and the true peak. Measured from the decoded audio, not written by the file's creator.";

    public const string LoudnessTopic = Topics.Loudness;

    public const string LoudnessRangeTopic = Topics.LoudnessRange;

    public const string TruePeakTopic = Topics.TruePeak;

    public const string LevelsTopic = Topics.Levels;

    public const string ClippingTopic = Topics.Clipping;

    public const string DcOffsetTopic = Topics.DcOffset;

    public const string DigitalSilenceTopic = Topics.DigitalSilence;

    public const string BitDepthUsageTopic = Topics.BitDepthUsage;

    // The header line's text after "Measured: ", then the figure lines.
    public static IReadOnlyList<MeasurementLine> Lines(StreamMeasurements m, bool isLossy)
    {
        ArgumentNullException.ThrowIfNull(m);

        var lines = new List<MeasurementLine> { new(MeasurementFigure.Measured, "Measured", Header(m, isLossy), MeasuredDescription, MeasuredTopic) };
        if (m.Spectrum is { IsReplicatedBandsOnly: true, ReplicatedBands: { IsSearched: true } only } && m.Status != MeasurementStatus.Failed)
        {
            lines.Add(new MeasurementLine(MeasurementFigure.ReplicatedBands, "Replicated Bands", ReplicatedBands(only), ReplicatedBandsDescription, ReplicatedBandsTopic));
        }
        else if (m.Spectrum is { IsReplicatedBandsOnly: false } spectrum && m.Status != MeasurementStatus.Failed)
        {
            lines.Add(new MeasurementLine(MeasurementFigure.SpectralCutoff, "Spectral Cutoff", Cutoff(spectrum.Cutoff), SpectralCutoffDescription, SpectralCutoffTopic));
            lines.Add(new MeasurementLine(MeasurementFigure.SpectralBandwidth, "Spectral Bandwidth", Bandwidth(spectrum.Bandwidth), SpectralBandwidthDescription, SpectralBandwidthTopic));
            foreach (NyquistEdge edge in spectrum.NyquistEdges)
            {
                lines.Add(new MeasurementLine(MeasurementFigure.NyquistEdge, "Nyquist Edge", NyquistEdgeText(edge), NyquistEdgeDescription, NyquistEdgeTopic));
            }

            if (spectrum.Slope.IsSearched && !spectrum.Cutoff.IsFound)
            {
                lines.Add(new MeasurementLine(MeasurementFigure.SpectralSlope, "Spectral Slope", Slope(spectrum.Slope), SpectralSlopeDescription, SpectralSlopeTopic));
            }

            if (ShowsPartialCutoff(spectrum, m.SampleRate))
            {
                lines.Add(new MeasurementLine(MeasurementFigure.PartialCutoff, "Partial Cutoff", PartialCutoff(spectrum.PartialCutoff), PartialCutoffDescription, SpectralCutoffTopic));
            }

            if (spectrum.MidSide is { } midSide)
            {
                lines.Add(new MeasurementLine(MeasurementFigure.MidSide, "Mid/Side", $"mid cutoff {PairCutoff(midSide.MidCutoff)}, side cutoff {PairCutoff(midSide.SideCutoff)}", MidSideDescription, MidSideTopic));
            }

            if (spectrum.Coherence is { IsSearched: true } coherence)
            {
                lines.Add(new MeasurementLine(MeasurementFigure.InterChannelCoherence, "Inter-Channel Coherence", Coherence(coherence), InterChannelCoherenceDescription, InterChannelCoherenceTopic));
            }

            if (spectrum.ReplicatedBands is { IsSearched: true } replicated)
            {
                lines.Add(new MeasurementLine(MeasurementFigure.ReplicatedBands, "Replicated Bands", ReplicatedBands(replicated), ReplicatedBandsDescription, ReplicatedBandsTopic));
            }

            if (spectrum.Holes.IsSearched)
            {
                lines.Add(new MeasurementLine(MeasurementFigure.SpectralHoles, "Spectral Holes", Holes(spectrum.Holes, spectrum.MidSide), SpectralHolesDescription, SpectralHolesTopic));
            }

            if (spectrum.UltrasonicBandPower is { } ultrasonic)
            {
                lines.Add(new MeasurementLine(MeasurementFigure.UltrasonicBandPower, "Ultrasonic Band Power", UltrasonicText(ultrasonic, m), UltrasonicBandPowerDescription, UltrasonicBandPowerTopic));
            }
        }

        if (m.Levels is { } levels && m.Status != MeasurementStatus.Failed)
        {
            AddLevels(lines, m, levels);
        }

        // The order of the bext chunk's loudness fields: integrated loudness, loudness range, maximum true peak level, then the maxima of the
        // momentary and the short-term loudness.
        if (m.Loudness is { } loudness && m.Status != MeasurementStatus.Failed)
        {
            AddLoudness(lines, m, loudness, isMaxima: false);
        }

        if (m.TruePeak is { } truePeak && m.Status != MeasurementStatus.Failed)
        {
            AddTruePeak(lines, m, truePeak);
        }

        if (m.Loudness is { NotMeasured: null } maxima && m.Status != MeasurementStatus.Failed)
        {
            AddLoudness(lines, m, maxima, isMaxima: true);
        }

        return lines;
    }

    private static void AddLoudness(List<MeasurementLine> lines, StreamMeasurements m, LoudnessFigures l, bool isMaxima)
    {
        if (l.NotMeasured is { } reason)
        {
            lines.Add(new MeasurementLine(MeasurementFigure.Loudness, "Loudness", $"not measured ({reason})", LoudnessDescription, LoudnessTopic));
            return;
        }

        string block = ShortStretch(m, "400 ms");
        string window = ShortStretch(m, "3 s");
        if (!isMaxima)
        {
            lines.Add(new MeasurementLine(MeasurementFigure.IntegratedLoudness, "Integrated Loudness", Loudness(l.IntegratedTenths, l.IntegratedAbsence, "LUFS", block) + GatingBasis(l), IntegratedLoudnessDescription, LoudnessTopic));
            lines.Add(new MeasurementLine(MeasurementFigure.LoudnessRange, "Loudness Range", Loudness(l.RangeTenths, l.RangeAbsence, "LU", window, "short-term value") + GatingBasis(l), LoudnessRangeDescription, LoudnessRangeTopic));
            return;
        }

        lines.Add(new MeasurementLine(MeasurementFigure.MaximumMomentaryLoudness, "Maximum Momentary Loudness", Loudness(l.MaximumMomentaryTenths, l.MomentaryAbsence, "LUFS", block), MaximumMomentaryLoudnessDescription, LoudnessTopic));
        lines.Add(new MeasurementLine(MeasurementFigure.MaximumShortTermLoudness, "Maximum Short-Term Loudness", Loudness(l.MaximumShortTermTenths, l.ShortTermAbsence, "LUFS", window), MaximumShortTermLoudnessDescription, LoudnessTopic));
    }

    private static void AddTruePeak(List<MeasurementLine> lines, StreamMeasurements m, TruePeakFigures t)
    {
        if (t.NotMeasured is { } reason)
        {
            lines.Add(new MeasurementLine(MeasurementFigure.MaximumTruePeakLevel, "Maximum True Peak Level", $"not measured ({reason})", TruePeakDescription, TruePeakTopic));
            return;
        }

        List<string> names = ChannelNames(m, t.ChannelTenths.Count);
        string basis = t.Oversampling switch
        {
            4 => string.Empty,
            2 => "; oversampled 2 times",
            _ => "; the sample peak, as the rate is 192,000 Hz or more",
        };
        lines.Add(new MeasurementLine(MeasurementFigure.MaximumTruePeakLevel, "Maximum True Peak Level", $"{SignedTenths(t.StreamTenths)} dBTP{PerChannel(names, t.ChannelTenths.Select(SignedTenths))}{basis}", TruePeakDescription, TruePeakTopic));
    }

    // Why a stream has no block: no stretch between gaps lasts the block, or what was measured does (the stream itself, or the part of it
    // before a stop or a budget ended the measuring).
    private static string ShortStretch(StreamMeasurements m, string length) =>
        m.Gaps > 0 ? $"no stretch between gaps lasts {length}"
        : m.Status == MeasurementStatus.Complete ? $"the stream is shorter than {length}"
        : $"the part of the stream that was measured is shorter than {length}";

    private static string GatingBasis(LoudnessFigures l) => l.IsGatedExactly ? string.Empty : "; gated on a histogram of 0.01 LU steps, as the stream has more than 131,072 values to gate";

    private static string Loudness(int tenths, LoudnessAbsence absence, string unit, string shortReason, string values = "block") => absence switch
    {
        LoudnessAbsence.TooShort => $"none ({shortReason})",
        LoudnessAbsence.BelowGate => $"none (every {values} is below the absolute gate of -70 LUFS)",
        _ => $"{(unit == "LUFS" ? SignedTenths(tenths) : Tenths(tenths))} {unit}",
    };

    // Tenths of a unit with a sign on a positive value, for the peaks that can pass full scale.
    public static string SignedTenths(int tenths) => tenths > 0 ? "+" + Tenths(tenths) : Tenths(tenths);

    private static void AddLevels(List<MeasurementLine> lines, StreamMeasurements m, LevelFigures levels)
    {
        ChannelLevels stream = levels.Stream;
        IReadOnlyList<ChannelLevels> channels = levels.Channels;
        List<string> names = ChannelNames(m, channels.Count);
        bool isFloat = levels.Format != SampleFormat.Integer;

        lines.Add(new MeasurementLine(MeasurementFigure.SamplePeak, "Sample Peak", $"{SignedTenths(stream.SamplePeakTenths)} dBFS{PerChannel(names, channels.Select(c => SignedTenths(c.SamplePeakTenths)))}", SamplePeakDescription, LevelsTopic));
        lines.Add(new MeasurementLine(MeasurementFigure.RmsLevel, "RMS Level", $"{Tenths(stream.RmsTenths)} dBFS{PerChannel(names, channels.Select(c => Tenths(c.RmsTenths)))}", RmsDescription, LevelsTopic));
        lines.Add(new MeasurementLine(MeasurementFigure.DcOffset, "DC Offset", $"{Percent(stream.DcOffsetMicropercent)}% of full scale ({Tenths(stream.DcOffsetTenths)} dBFS{PerChannelInside(names, channels.Select(c => Percent(c.DcOffsetMicropercent) + "%"))})", DcOffsetDescription, DcOffsetTopic));

        if (!levels.HasBitDepthAndClipping)
        {
            AddDigitalSilence(lines, m, levels, stream, channels, names);
            return;
        }

        string what = levels.ClippingBitsInUse is { } inUse && inUse != levels.BitsPerSample ? (isFloat ? $"at the extremes of the {inUse}-bit grid" : $"at the extremes of the {inUse} bits in use") : isFloat ? "at or beyond full scale" : "at full scale";
        string clipping = stream.ClippingRuns == 0
            ? "none"
            : $"{Plural(stream.ClippingRuns, "run", "runs")} of {MeasurementLimits.MinimumClippingRun} or more samples {what}, {Plural(stream.ClippedSamples, "sample", "samples")}, the longest {Grouped(stream.LongestClippingRun)}{PerChannel(names, channels.Select(c => Plural(c.ClippingRuns, "run", "runs")))}";
        lines.Add(new MeasurementLine(MeasurementFigure.Clipping, "Clipping", clipping, ClippingDescription, ClippingTopic));

        AddDigitalSilence(lines, m, levels, stream, channels, names);
        if (isFloat)
        {
            AddFloatBitDepth(lines, stream, channels, names);
            return;
        }

        AddIntegerBitDepth(lines, levels, stream, channels, names);
    }

    private static void AddDigitalSilence(List<MeasurementLine> lines, StreamMeasurements m, LevelFigures levels, ChannelLevels stream, IReadOnlyList<ChannelLevels> channels, List<string> names)
    {
        string silence = levels.MinimumSilentStretch == 0
            ? "not measured (the stream states no sample rate)"
            : stream.SilentStretches == 0
                ? "none"
                : $"{Plural(stream.SilentStretches, "stretch", "stretches")} of 10 ms or more ({Plural(levels.MinimumSilentStretch, "sample", "samples")}), {Samples(stream.SilentSamples, m.SampleRate)} in all, the longest {Samples(stream.LongestSilentStretch, m.SampleRate)}; {(stream.SilentAtStart == 0 ? "none" : Samples(stream.SilentAtStart, m.SampleRate))} at the start, {(stream.SilentAtEnd == 0 ? "none" : Samples(stream.SilentAtEnd, m.SampleRate))} at the end";
        lines.Add(new MeasurementLine(MeasurementFigure.DigitalSilence, "Digital Silence", silence, DigitalSilenceDescription, DigitalSilenceTopic));

        string zeros = $"{Plural(stream.ZeroSamples, "sample", "samples")}{(channels.Any(c => c.ZeroSamples != channels[0].ZeroSamples) ? PerChannel(names, channels.Select(c => Plural(c.ZeroSamples, "sample", "samples"))) : string.Empty)}";
        lines.Add(new MeasurementLine(MeasurementFigure.ZeroSamples, "Zero Samples", zeros, ZeroSamplesDescription, DigitalSilenceTopic));
    }

    private static void AddFloatBitDepth(List<MeasurementLine> lines, ChannelLevels stream, IReadOnlyList<ChannelLevels> channels, List<string> names)
    {
        {
            lines.Add(new MeasurementLine(MeasurementFigure.HasOnly16BitValues, "Has Only 16-Bit Values", YesNo(stream.HasOnly16BitValues, channels.Select(c => c.HasOnly16BitValues), names), HasOnly16BitValuesDescription, BitDepthUsageTopic));
            lines.Add(new MeasurementLine(MeasurementFigure.HasOnly24BitValues, "Has Only 24-Bit Values", YesNo(stream.HasOnly24BitValues, channels.Select(c => c.HasOnly24BitValues), names), HasOnly24BitValuesDescription, BitDepthUsageTopic));
        }
    }

    private static void AddIntegerBitDepth(List<MeasurementLine> lines, LevelFigures levels, ChannelLevels stream, IReadOnlyList<ChannelLevels> channels, List<string> names)
    {
        string bits = stream.LowBitsUnused is { } unused
            ? $"{unused} of {levels.BitsPerSample}, the highest magnitude {Grouped(stream.HighestMagnitude)}"
            : "not defined (every sample is 0)";
        if (stream.LowBitsUnused is not null && channels.Any(c => c.LowBitsUnused != stream.LowBitsUnused))
        {
            bits += $"; by channel: {string.Join(", ", names.Select((n, i) => $"{n} {channels[i].LowBitsUnused?.ToString(CultureInfo.InvariantCulture) ?? "none"}"))}";
        }

        lines.Add(new MeasurementLine(MeasurementFigure.LowBitsUnused, "Low Bits Unused", bits, LowBitsUnusedDescription, BitDepthUsageTopic));
        if (levels.Spans is { } spans)
        {
            AddSpans(lines, spans, channels.Count);
        }
    }

    private static void AddSpans(List<MeasurementLine> lines, LowBitsSpanFigures spans, int channels)
    {
        var parts = new List<string>();
        for (int count = 0; count < spans.Distribution.Count; count++)
        {
            if (spans.Distribution[count] != 0)
            {
                parts.Add($"{count} {(count == 1 ? "bit" : "bits")} in {Plural(spans.Distribution[count], "span", "spans")}");
            }
        }

        string distribution = parts.Count == 0 ? "every span is silent" : string.Join(", ", parts);
        if (spans.SilentSpans > 0 && parts.Count > 0)
        {
            distribution += $"; {Plural(spans.SilentSpans, "silent span", "silent spans")}";
        }

        if (spans.ThinSpans > 0)
        {
            distribution += $"; {Plural(spans.ThinSpans, "thin span", "thin spans")}";
        }

        lines.Add(new MeasurementLine(MeasurementFigure.LowBitsUnusedBySpan, "Low Bits Unused per Span", distribution, LowBitsUnusedBySpanDescription, LowBitsPerSpanTopic));
        if (spans.Spans == 0)
        {
            return;
        }

        lines.Add(new MeasurementLine(MeasurementFigure.SpansAboveLowBitsUnused, "Spans Above the Stream's Low Bits Unused", $"{Share(spans.SpansAboveLowBitsUnused, spans.Spans)} ({Grouped(spans.SpansAboveLowBitsUnused)} of {Plural(spans.Spans, "span", "spans")})", SpansAboveLowBitsUnusedDescription, LowBitsPerSpanTopic));
        lines.Add(new MeasurementLine(MeasurementFigure.ChangesOfLowBitsUnused, "Changes of Low Bits Unused", $"{Plural(spans.Changes, "change", "changes")} (at {Plural(spans.ChangeMoments, "moment", "moments")})", ChangesOfLowBitsUnusedDescription, LowBitsPerSpanTopic));
        string grid = spans.Grid != 0
            ? $"{Plural(spans.Grid, "sample", "samples")} ({Grouped(spans.MomentsOnGrid)} of {Plural(spans.ChangeMoments, "moment", "moments")} on it)"
            : spans.ChangeMoments < LowBitsSpanFigures.MinimumMomentsForGrid
                ? $"none (fewer than {LowBitsSpanFigures.MinimumMomentsForGrid} moments with a change)"
                : "none (no grid from 256 to 65,536 samples holds 95% of the moments with a change)";
        lines.Add(new MeasurementLine(MeasurementFigure.GridOfTheChanges, "Grid of the Changes", grid, GridOfTheChangesDescription, LowBitsPerSpanTopic));
        if (channels > 1)
        {
            string equal = spans.Times == 0
                ? "none (every time has a silent span)"
                : $"{Share(spans.TimesWithEqualCounts, spans.Times)} ({Grouped(spans.TimesWithEqualCounts)} of {Plural(spans.Times, "time", "times")})";
            lines.Add(new MeasurementLine(MeasurementFigure.ChannelsWithEqualLowBitsUnused, "Channels with Equal Low Bits Unused", equal, ChannelsWithEqualLowBitsUnusedDescription, LowBitsPerSpanTopic));
        }
    }

    public static long ShareTenths(long part, long whole) => StreamInfo.ShareTenths(part, whole);

    public static string Share(long part, long whole)
    {
        long tenths = ShareTenths(part, whole);
        return $"{(tenths / 10).ToString(CultureInfo.InvariantCulture)}.{(tenths % 10).ToString(CultureInfo.InvariantCulture)}%";
    }

    // The channels' names: their speakers where the stream states distinct ones, otherwise "channel 1", "channel 2".
    private static List<string> ChannelNames(StreamMeasurements m, int count)
    {
        if (m.ChannelLayout is { } layout && layout.Count == count)
        {
            List<string> speakers = [.. layout.Select(ChannelLayouts.Name)];
            if (speakers.Distinct().Count() == count)
            {
                return speakers;
            }
        }

        return [.. Enumerable.Range(1, count).Select(i => "channel " + i.ToString(CultureInfo.InvariantCulture))];
    }

    private static string PerChannel(List<string> names, IEnumerable<string> values)
    {
        string[] parts = [.. values];
        return parts.Length < 2 ? string.Empty : $" ({string.Join(", ", names.Select((n, i) => $"{n} {parts[i]}"))})";
    }

    private static string PerChannelInside(List<string> names, IEnumerable<string> values)
    {
        string[] parts = [.. values];
        return parts.Length < 2 ? string.Empty : $"; {string.Join(", ", names.Select((n, i) => $"{n} {parts[i]}"))}";
    }

    private static string YesNo(bool stream, IEnumerable<bool> channels, List<string> names)
    {
        bool[] parts = [.. channels];
        string text = stream ? "yes" : "no";
        return parts.Length < 2 || parts.All(p => p == stream) ? text : $"{text} ({string.Join(", ", names.Select((n, i) => $"{n} {(parts[i] ? "yes" : "no")}"))})";
    }

    private static string Grouped(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    private static string Plural(long count, string singular, string plural) => $"{Grouped(count)} {(count == 1 ? singular : plural)}";

    // A count of samples and, where the rate is known and the time is at least a tenth of a second, the time.
    private static string Samples(long samples, int rate) =>
        rate > 0 && samples >= (rate + 9) / 10 ? $"{Plural(samples, "sample", "samples")} ({Seconds(samples, rate)} s)" : Plural(samples, "sample", "samples");

    // Millionths of a percent as a percentage with up to six decimals, placing the decimal point and never formatting a double.
    public static string Percent(long micropercent) =>
        (micropercent / 1_000_000m).ToString("0.######", CultureInfo.InvariantCulture);

    public const string UltrasonicBandPowerDescription = "The power of the average spectrum summed over the rows of 20 to 40 kHz and of 40 to 80 kHz, each row counted with the part of it inside the band, in decibels, 0 dB being the power of a full-scale sine, for the combined spectrum and each channel. A band is given where the top of the search (for converted DSD, the edge of the passband) reaches its upper edge. It is a figure of the decoded audio, not a statement about where it came from.";

    public const string UltrasonicBandPowerTopic = Topics.UltrasonicBandPower;

    public const string ConversionDescription = "What the host converted the stream's samples with before measuring them: the DSD bit rate, the output rate, the edge of the passband and the filter's version. Every figure of the stream is a figure of the converted samples.";

    public const string ConversionTopic = Topics.DsdToPcm;

    public static string UltrasonicText(UltrasonicBandPower power, StreamMeasurements m) =>
        string.Join(", ", power.Bands.Select(b => $"{b.LowHertz / 1000} to {b.HighHertz / 1000} kHz {Level(b.CombinedTenths)} dB{PerChannel(ChannelNames(m, b.ChannelTenths.Count), b.ChannelTenths.Select(t => Level(t)))}"));

    private static string Level(int tenths) => tenths == MeasurementLimits.NoLevel ? "no power" : Tenths(tenths);

    // "converted from DSD64 to 176.4 kHz, passband to 80 kHz"
    public static string ConversionText(DsdConversion c)
    {
        string name = c.SourceBitRate % 44_100 == 0 ? $"DSD{c.SourceBitRate / 44_100}"
            : c.SourceBitRate % 48_000 == 0 ? $"DSD{c.SourceBitRate / 48_000} (48 kHz family)"
            : $"{Grouped(c.SourceBitRate)} Hz DSD";
        return $"converted from {name} to {Kilohertz(c.OutputRate)}, passband to {Kilohertz(c.PassbandHertz)}";
    }

    private static string Kilohertz(int hertz)
    {
        int tenths = (hertz + 50) / 100;
        return tenths % 10 == 0 ? $"{tenths / 10} kHz" : $"{tenths / 10}.{tenths % 10} kHz";
    }

    private static string Header(StreamMeasurements m, bool isLossy)
    {
        if (m.Status == MeasurementStatus.NotPossible)
        {
            return m.Reason is { } reason ? $"not measured ({reason})" : "not measured";
        }

        if (m.Status == MeasurementStatus.Failed)
        {
            return "failed";
        }

        if (m.Samples == 0 && m.Status == MeasurementStatus.Stopped)
        {
            return "nothing before the measuring stopped";
        }

        string duration = m.SampleRate > 0 ? $"{Seconds(m.Samples, m.SampleRate)} s" : Counts.Of(m.Samples, "sample", "samples");
        string channels = m.Channels == m.ChannelsMeasured
            ? Counts.Of(m.Channels, "channel", "channels")
            : $"{Counts.Of(m.Channels, "channel", "channels")} ({m.ChannelsMeasured} measured)";
        string text = $"{duration}{(isLossy || m.IsOfLossyAudio ? " (lossy stream)" : string.Empty)} of {channels}{(m.Conversion is { } conversion ? "; " + ConversionText(conversion) : string.Empty)}";
        if (m.Gaps > 0 && (m.LostSamples > 0 || m.WithheldSamples == 0))
        {
            text += $"; {Counts.Of(m.Gaps, "gap", "gaps")} skipped {Counts.Of(m.LostSamples, "sample", "samples")}{StreamInfo.AmountSuffix(m.LostSamples, Positions(m), m.SampleRate)}";
        }

        if (m.WithheldSamples > 0)
        {
            // A jump that is withheld whole is still a gap.
            string gaps = m.Gaps > 0 && m.LostSamples == 0 ? $"; {Counts.Of(m.Gaps, "gap", "gaps")}," : ";";
            text += $"{gaps} {WithheldText(m)}";
        }

        if (m.TrimmedSamples > 0)
        {
            text += $"; {Counts.Of(m.TrimmedSamples, "sample", "samples")} trimmed";
            if (m.InnerTrimmedSamples > 0)
            {
                text += $" ({m.InnerTrimmedSamples} inside the stream)";
            }
        }

        return m.Status switch
        {
            MeasurementStatus.Stopped => text + "; measuring stopped before the end of the stream",
            MeasurementStatus.Incomplete => m.Reason is { } why ? $"{text}; {why}" : text + "; frames were not decoded",
            MeasurementStatus.FormatChanged => text + "; measuring stopped where the format of the decoded blocks changed",
            _ => m.Reason is { } note ? $"{text}; {note}" : text,
        };
    }

    public const string AllWithheldFinding = "measure.all-withheld";

    // The finding of a stream whose decoder withheld all it decoded. The share is of the stream's coded samples (the withheld and the lost ones),
    // said so, since "all" already says what share of the decoded ones they are.
    public static string AllWithheldMessage(long withheld, long codedSamples, int rate) =>
        $"All {withheld.ToString(CultureInfo.InvariantCulture)} samples the decoder decoded{AllWithheldAmount(withheld, codedSamples, rate)} are withheld from the measurements (see the withheld samples by reason), so none of the stream is measured.";

    public const string AllWithheldReasonStart = "every unit the decoder decoded was withheld from the measurements";

    // Why nothing was measured in that stream.
    public static string AllWithheldReason(long withheld, long codedSamples, int rate)
    {
        string amount = AllWithheldAmount(withheld, codedSamples, rate);
        string detail = amount.Length == 0 ? string.Empty : $"{amount[2..^1]}; ";
        return $"{AllWithheldReasonStart}, {withheld.ToString(CultureInfo.InvariantCulture)} {(withheld == 1 ? "sample" : "samples")} ({detail}the withheld counts say why); the rest of the stream's samples are counted as lost";
    }

    // " (0.7 s, 83.3 % of the stream's coded samples)", as far as the rate and the whole are known.
    public static string AllWithheldAmount(long withheld, long codedSamples, int rate)
    {
        string?[] parts =
        [
            StreamInfo.Amount(withheld, 0, rate),
            StreamInfo.Amount(withheld, codedSamples, 0) is { } share ? $"{share} of the stream's coded samples" : null,
        ];
        string text = string.Join(", ", parts.Where(p => p is not null));
        return text.Length == 0 ? string.Empty : $" ({text})";
    }

    // "400 samples withheld (checksum failed)": the withheld samples with their reasons, as the text line and the GUI's caption say them.
    public static string WithheldText(StreamMeasurements m) =>
        $"{Counts.Of(m.WithheldSamples, "sample", "samples")}{StreamInfo.AmountSuffix(m.WithheldSamples, Positions(m), m.SampleRate)} withheld ({WithheldReasonsText(m)})";

    // The coded samples the record covers, the trimmed ones included: what a share of lost or withheld samples is a share of.
    private static long Positions(StreamMeasurements m) => m.Samples + m.LostSamples + m.WithheldSamples + m.TrimmedSamples;

    // The reasons of the withheld samples: the one reason alone, or each with its count.
    private static string WithheldReasonsText(StreamMeasurements m)
    {
        var parts = new List<string>();
        for (int i = 0; i < WithholdReasons.Count; i++)
        {
            if (m.WithheldByReason[(WithholdReason)i] > 0)
            {
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"{m.WithheldByReason[(WithholdReason)i]} {WithholdReasons.Text((WithholdReason)i)}"));
            }
        }

        return parts.Count == 1 ? parts[0][(parts[0].IndexOf(' ') + 1)..] : string.Join(", ", parts);
    }

    public static string Cutoff(SpectralCutoff cutoff)
    {
        if (!cutoff.IsSearched)
        {
            return "not searched (the sample rate is below 8,000 Hz)";
        }

        if (cutoff.IsFound)
        {
            return $"{Hertz(cutoff.Frequency)} (a step of {Tenths(cutoff.StepTenthsOfDb)} dB, transition from {Hertz(cutoff.TransitionStart)}, in {cutoff.FramesShowing.ToString("N0", CultureInfo.InvariantCulture)} of {cutoff.FramesWithSignal.ToString("N0", CultureInfo.InvariantCulture)} frames with signal)";
        }

        return cutoff.FramesWithSignal == 0 && cutoff.StepFrequency == 0
            ? "none found (no frame with signal)"
            : $"none found (largest step {Tenths(cutoff.StepTenthsOfDb)} dB, at {Hertz(cutoff.StepFrequency)})";
    }

    public static string Bandwidth(SpectralBandwidth bandwidth)
    {
        if (!bandwidth.IsSearched)
        {
            return "not searched (the sample rate is below 8,000 Hz)";
        }

        if (bandwidth.IsFound)
        {
            return $"{Hertz(bandwidth.Frequency)}, 20 dB or more above a floor of {Tenths(bandwidth.FloorTenthsOfDb)} dB from there to the top";
        }

        return bandwidth.Reason == SpectralBandwidthReason.ReachesTop
            ? "none found (the spectrum reaches the top of the search)"
            : "none found (the level under the floor is less than 20 dB above it: a slope, not a floor)";
    }

    // "a step of 52.2 dB at 21,516 Hz, 534 Hz under 22,050 Hz (the Nyquist frequency of 44,100 Hz), in 186 of 186 frames with signal; the band above 22,050 Hz is 30.9 dB under its mirror below".
    public static string NyquistEdgeText(NyquistEdge edge)
    {
        ArgumentNullException.ThrowIfNull(edge);

        string nyquist = HalfHertz(edge.LowerRate);
        int offset = edge.LowerRate - (2 * edge.StepFrequency);
        string place = offset == 0
            ? $"the Nyquist frequency of {Hertz(edge.LowerRate)}"
            : $"{HalfHertz(Math.Abs(offset))} {(offset > 0 ? "under" : "over")} {nyquist} (the Nyquist frequency of {Hertz(edge.LowerRate)})";
        string above = edge.AboveTenthsOfDb switch
        {
            < 0 => $"{Tenths(-edge.AboveTenthsOfDb)} dB under its mirror below",
            0 => "level with its mirror below",
            _ => $"{Tenths(edge.AboveTenthsOfDb)} dB over its mirror below",
        };

        return $"a step of {Tenths(edge.StepTenthsOfDb)} dB at {Hertz(edge.StepFrequency)}, {place}, in {Grouped(edge.FramesShowing)} of {Grouped(edge.FramesWithSignal)} frames with signal; the band above {nyquist} is {above}";
    }

    // Half of a value in hertz twice over, written whole or with .5 (5,512.5 Hz).
    private static string HalfHertz(int twice) => ((twice / 2).ToString("N0", CultureInfo.InvariantCulture) + (twice % 2 == 0 ? string.Empty : ".5")) + " Hz";

    public static string Slope(SpectralSlope slope)
    {
        if (!slope.IsSearched)
        {
            return "not searched (the sample rate is below 8,000 Hz)";
        }

        if (slope.IsFound)
        {
            string from = slope.FromFrequency.ToString("N0", CultureInfo.InvariantCulture);
            string to = slope.ToFrequency.ToString("N0", CultureInfo.InvariantCulture);
            return $"falls {Tenths(slope.FallTenthsOfDb)} dB from {from} to {to} Hz, {Tenths(slope.TenthsOfDbPerKilohertz)} dB per kHz";
        }

        return $"none found (the top 1 kHz band is {Tenths(slope.TopStepTenthsOfDb)} dB under the band below it)";
    }

    public static string PartialCutoff(PartialCutoff partial)
    {
        if (!partial.IsSearched)
        {
            return "not searched (the sample rate is below 8,000 Hz)";
        }

        string frames = $"{partial.FramesShowing.ToString("N0", CultureInfo.InvariantCulture)} of {partial.FramesWithSignal.ToString("N0", CultureInfo.InvariantCulture)} frames with signal";
        if (partial.IsFound)
        {
            return $"{Hertz(partial.Frequency)}, in {frames}";
        }

        return partial.FramesShowing == 0 ? "none found (no frame shows a ceiling)" : $"none found (most frames: {frames}, at {Hertz(partial.Frequency)})";
    }

    // "16,021 Hz (step 60.4 dB, 644 of 644 frames)" or "none found (largest step 4.1 dB)".
    private static string PairCutoff(SpectralCutoff cutoff)
    {
        if (!cutoff.IsSearched)
        {
            return "not searched";
        }

        return cutoff.IsFound
            ? $"{Hertz(cutoff.Frequency)} (step {Tenths(cutoff.StepTenthsOfDb)} dB, {cutoff.FramesShowing.ToString("N0", CultureInfo.InvariantCulture)} of {cutoff.FramesWithSignal.ToString("N0", CultureInfo.InvariantCulture)} frames)"
            : $"none found (largest step {Tenths(cutoff.StepTenthsOfDb)} dB)";
    }

    // "85 % or more from 2,756 to 17,270 Hz, in 123 of 128 frames with signal; the stated intensity stereo bound has a median of 2,756 Hz over 230 frames, 0 Hz apart",
    // or "none found (the top band reads 3.2 %)".
    public static string Coherence(CoherenceFigures coherence)
    {
        string threshold = Tenths(MeasurementLimits.CoherenceThresholdTenths).Replace(".0", string.Empty, StringComparison.Ordinal) + " %";
        string text = coherence.IsFound
            ? $"{threshold} or more from {coherence.FromFrequency.ToString("N0", CultureInfo.InvariantCulture)} to {Hertz(coherence.ToFrequency)}, in {coherence.FramesShowing.ToString("N0", CultureInfo.InvariantCulture)} of {coherence.FramesWithSignal.ToString("N0", CultureInfo.InvariantCulture)} frames with signal"
            : coherence.Reason switch
            {
                CoherenceReason.TooFewFrames => $"none found (fewer than {MeasurementLimits.MinimumCoherenceFrames} frames)",
                CoherenceReason.TooShort => "none found (no band of 1 kHz in the range)",
                CoherenceReason.ReachesStart => $"none found ({threshold} or more at every frequency from 0 Hz)",
                _ => $"none found (the top band reads {Percent(coherence.TopBandTenths)})",
            };
        if (coherence.Stated is { } stated)
        {
            text += $"; the stated intensity stereo bound has a median of {Hertz(stated.MedianFrequency)} over {Counts.Of(stated.Units, "unit", "units")}";
            if (stated.Difference is { } difference)
            {
                text += $", {Hertz(Math.Abs(difference))} apart";
            }
        }

        return text;
    }

    // "from 9,518 to 20,413 Hz, matching the rows 6,202 and 11,025 Hz lower, in 53.0 to 90.1 % of the frames with signal", or "none found (the top band matches in 12.3 %
    // of the frames with signal)".
    public static string ReplicatedBands(ReplicatedBandsFigures figures)
    {
        string text = MeasuredReplicatedBands(figures);
        if (figures.Stated is { } stated)
        {
            string name = stated.Quantity == SeriesQuantities.SbrCrossover ? "SBR crossover" : "spectral extension crossover";
            text += $"; the stated {name} has a median of {Hertz(stated.MedianFrequency)} over {Counts.Of(stated.Units, "unit", "units")}";
            if (stated.Difference is { } difference)
            {
                text += $", {Hertz(Math.Abs(difference))} apart";
            }
        }

        return text;
    }

    private static string MeasuredReplicatedBands(ReplicatedBandsFigures figures)
    {
        if (figures.IsFound)
        {
            ReplicatedStretch stretch = figures.Stretches[^1];
            List<string> offsets = [.. stretch.Offsets.Select(o => o.Offset).Distinct().Order().Select(o => o.ToString("N0", CultureInfo.InvariantCulture))];

            string list = offsets.Count == 1 ? offsets[0] : string.Join(", ", offsets.Take(offsets.Count - 1)) + " and " + offsets[^1];
            string shares = stretch.LowestShareTenths == stretch.HighestShareTenths ? Percent(stretch.LowestShareTenths) : $"{Tenths(stretch.LowestShareTenths)} to {Percent(stretch.HighestShareTenths)}";
            return $"from {stretch.FromFrequency.ToString("N0", CultureInfo.InvariantCulture)} to {Hertz(stretch.ToFrequency)}, matching the rows {list} Hz lower, in {shares} of the frames with signal";
        }

        return figures.Reason switch
        {
            ReplicatedBandsReason.TooFewFrames => $"none found (fewer than {MeasurementLimits.MinimumReplicatedBandsFrames} frames used)",
            ReplicatedBandsReason.TooShort => "none found (no band with an offset of at least its width in the range)",
            ReplicatedBandsReason.NoSignal => $"none found (no band has signal in {MeasurementLimits.MinimumReplicatedBandsFrames} frames)",
            ReplicatedBandsReason.Steady => $"none found (no band changes in {MeasurementLimits.MinimumReplicatedBandsFrames} frames: the signal is steady)",
            ReplicatedBandsReason.NotAtTop => $"none found (from {figures.Stretches[^1].FromFrequency.ToString("N0", CultureInfo.InvariantCulture)} to {Hertz(figures.Stretches[^1].ToFrequency)}, below the top of the content)",
            _ => figures.IsTopBandPeriodic ? "none found (the top band is periodic)" : $"none found (the top band matches in {Percent(figures.TopBandShareTenths)} of the frames with signal)",
        };
    }

    // "2.4 % of the cells with signal from 2,003 to 16,021 Hz; mid 1.1 %, side 9.8 %".
    public static string Holes(SpectralHoles holes, MidSideFigures? midSide)
    {
        if (!holes.IsSearched)
        {
            return "not searched (the sample rate is below 8,000 Hz)";
        }

        string text = holes.CellsWithSignal == 0
            ? "no cells with signal in the range searched"
            : $"{Percent(holes.ShareTenths)} of the cells with signal from {holes.FromFrequency.ToString("N0", CultureInfo.InvariantCulture)} to {Hertz(holes.ToFrequency)}";
        if (midSide is not null)
        {
            text += $"; mid {HoleShare(midSide.MidHoles)}, side {HoleShare(midSide.SideHoles)}";
        }

        return text;
    }

    private static string HoleShare(SpectralHoles holes) => holes.CellsWithSignal == 0 ? "none with signal" : Percent(holes.ShareTenths);

    // Tenths of a percent as "2.4 %".
    public static string Percent(int tenths) => Tenths(tenths) + " %";

    // The text prints the partial cutoff only where the cutoff is not found or lies elsewhere by more than one band (1 kHz); the JSON always holds it.
    private static bool ShowsPartialCutoff(SpectrumFigures spectrum, int sampleRate)
    {
        if (!spectrum.PartialCutoff.IsSearched)
        {
            return false;
        }

        if (!spectrum.Cutoff.IsFound)
        {
            return true;
        }

        var geometry = new CutoffGeometry(sampleRate, spectrum.FftSize);
        return spectrum.PartialCutoff.IsFound && Math.Abs(spectrum.PartialCutoff.Frequency - spectrum.Cutoff.Frequency) > geometry.Hertz(geometry.BandRows);
    }

    public static string Hertz(int hertz) => hertz.ToString("N0", CultureInfo.InvariantCulture) + " Hz";

    // Tenths of a unit as text with one decimal, placing the decimal point and never formatting a double; a value of -0.0 is 0.0.
    public static string Tenths(int tenths)
    {
        if (tenths == int.MinValue)
        {
            return "-inf";
        }

        long magnitude = Math.Abs((long)tenths);
        string sign = tenths < 0 && magnitude != 0 ? "-" : string.Empty;
        return string.Create(CultureInfo.InvariantCulture, $"{sign}{magnitude / 10:N0}.{magnitude % 10}");
    }

    public static string Seconds(long samples, int rate) => StreamInfo.Seconds(samples, rate);
}
