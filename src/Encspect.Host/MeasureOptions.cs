namespace Encspect.Host;

// What a front end asks the host to measure of the decoded audio (DecodeOptions.Measure; docs/design/spectral-analysis.md).
public sealed class MeasureOptions
{
    // Which measurements run; null (the default) means every one the library has when the code runs. (An `All` member of the flags
    // enum would be a constant compiled into the caller, and a caller built against an older library would keep asking for the kinds
    // that library had.)
    public MeasurementKinds? Include { get; init; }

    // The measurements' work budget in work units, counted apart from the decoders' (DecodeWork); null for the default (the larger
    // of 2^35 and the allowance the sessions earn: the bytes of the units each is handed times its own decoder's units per byte). Tests and the fuzzer lower it. An option of the
    // call, not a setting.
    public long? MaxWork { get; init; }

    // For tests: called with "open" when a stream's measurer is made, "block" before each block is measured and "result" before the figures are
    // made, so a test can raise the exception a bug in a measurement would (measure.failed) at each of the three.
    internal Action<string>? Probe { get; init; }

    // For tests: called with every span of written positions that the measurements leave out, so a test can hold the spans, which the report only counts.
    internal Action<long, long>? LeftOut { get; init; }
}

[Flags]
public enum MeasurementKinds
{
    None = 0,

    // The average spectrum, the spectral cutoff, and the spectrogram and waveform grids.
    Spectrum = 1,

    // Sample peak, RMS, DC offset, clipping runs, digital silence and bit-depth usage.
    Levels = 2,

    // Integrated loudness, loudness range, and the highest momentary and short-term loudness (ITU-R BS.1770-5, EBU Tech 3341 and 3342).
    Loudness = 4,

    // The true peak of each channel (ITU-R BS.1770-5 Annex 2).
    TruePeak = 8,

    // The stretches of the spectrum whose fine structure repeats that of the band an offset lower (SBR, spectral extension, folding); asked alone it runs the
    // spectrum's transform without reporting the spectrum's figures.
    ReplicatedBands = 16,
}

// The kinds the library has, as a property so that it is read when it runs (never a const or a field initializer in a caller).
public static class MeasurementSets
{
    public static MeasurementKinds All => MeasurementKinds.Spectrum | MeasurementKinds.Levels | MeasurementKinds.Loudness | MeasurementKinds.TruePeak | MeasurementKinds.ReplicatedBands;
}
