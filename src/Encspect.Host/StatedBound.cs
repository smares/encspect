using Encspect.Core;

namespace Encspect.Host;

// The stream's own series of a frequency its parser states, set beside the measured figure it belongs with (docs/design/spectral-analysis.md, Step 8, "Beside the stated bound", and
// "Beside the coded data"): the intensity stereo bound beside the inter-channel coherence, and the start of the replicated band beside the replicated bands. The figure is the lower
// median of the values and how many there are. No verdict follows from it.
internal static class StatedBound
{
    public static StreamMeasurements? Attach(StreamInfo stream, StreamMeasurements? record) => AttachStart(stream, AttachBound(stream, record));

    private static StreamMeasurements? AttachBound(StreamInfo stream, StreamMeasurements? record)
    {
        if (record?.Spectrum?.Coherence is not { IsSearched: true } coherence || Median(stream, SeriesQuantities.IntensityStereoBound) is not { } median)
        {
            return record;
        }

        var stated = new StatedIntensityBound
        {
            MedianFrequency = median.Hertz,
            Units = median.Units,
            Difference = coherence.IsFound ? coherence.FromFrequency - median.Hertz : null,
        };
        return record with { Spectrum = record.Spectrum with { Coherence = coherence with { Stated = stated } } };
    }

    // SBR's crossover, or spectral extension's begin frequency: a stream states one of the two.
    private static StreamMeasurements? AttachStart(StreamInfo stream, StreamMeasurements? record)
    {
        if (record?.Spectrum?.ReplicatedBands is not { IsSearched: true } bands)
        {
            return record;
        }

        foreach (string quantity in (string[])[SeriesQuantities.SbrCrossover, SeriesQuantities.SpectralExtensionCrossover])
        {
            if (Median(stream, quantity) is { } median)
            {
                var stated = new StatedReplicationStart
                {
                    Quantity = quantity,
                    MedianFrequency = median.Hertz,
                    Units = median.Units,
                    Difference = bands.IsFound ? bands.FromFrequency - median.Hertz : null,
                };
                return record with { Spectrum = record.Spectrum with { ReplicatedBands = bands with { Stated = stated } } };
            }
        }

        return record;
    }

    private static (int Hertz, int Units)? Median(StreamInfo stream, string quantity)
    {
        Series? series = stream.Series.FirstOrDefault(s => s.Quantity == quantity && s.Axis == SeriesAxis.FrameOffset && s.Values.Length > 0);
        if (series is null)
        {
            return null;
        }

        double[] values = series.Values.ToArray();
        Array.Sort(values);
        return ((int)Math.Floor(values[(values.Length - 1) / 2] + 0.5), values.Length);
    }
}
