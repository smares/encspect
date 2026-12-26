using Encspect.Core;
using Encspect.Formats.MpegAudio.Surround;

namespace Encspect.Formats.MpegAudio.Decoding;

// How the gains of the 20 bands spread over the 513 bins: each band's weights are a squared sine about twice as wide as the band, centered on it, and at every bin the weights
// add up to 1 (docs/design/mp3-surround.md, "Tables"). Computed from that rule once a rate and rounded to single precision.
internal sealed class SurroundWeights
{
    // The first bin of band b's weights, and the weights.
    private readonly int[] _first = new int[SurroundSyntax.Bands];
    private readonly float[][] _weights = new float[SurroundSyntax.Bands][];

    private static readonly Lazy<SurroundWeights> At44100 = new(() => new SurroundWeights(SurroundTables.BandEnds44100));
    private static readonly Lazy<SurroundWeights> At48000 = new(() => new SurroundWeights(SurroundTables.BandEnds48000));

    public static SurroundWeights For(int sampleRate) => sampleRate == 48000 ? At48000.Value : At44100.Value;

    public int First(int band) => _first[band];

    public ReadOnlySpan<float> Of(int band) => _weights[band];

    private SurroundWeights(ReadOnlySpan<int> ends)
    {
        // The squared sine over half a period, on a grid of 10,000 points per half period.
        var shape = new double[30000];
        for (int i = 5000; i < 15000; i++)
        {
            double sine = DetMath.Sin((i - 4999) * Math.PI / 10000);
            shape[i] = sine * sine;
        }

        var raw = new double[SurroundSyntax.Bands][];
        var total = new double[SurroundKernels.Bins];
        for (int b = 0, start = 0; b < SurroundSyntax.Bands; start = ends[b], b++)
        {
            int width = ends[b] - start;
            int doubled = 2 * width;
            double center = width % 2 == 0 ? 5000.5 : 5000.5 - (0.25 * (20000 / doubled));
            int count = doubled + (width % 2);
            var weights = new double[count];
            for (int i = 0; i < count; i++)
            {
                int from = (int)((10000.0 * i / doubled) + center);
                int to = (int)((10000.0 * (i + 1) / doubled) + center);
                double sum = 0;
                for (int t = from; t < to; t++)
                {
                    sum += shape[t];
                }

                weights[i] = sum / (to - from);
            }

            int first = start - ((count - width) / 2);
            int low = Math.Max(0, first);
            int high = Math.Min(SurroundKernels.Bins, first + count);
            _first[b] = low;
            raw[b] = weights[(low - first)..(high - first)];
            for (int k = 0; k < raw[b].Length; k++)
            {
                total[low + k] += raw[b][k];
            }
        }

        for (int b = 0; b < SurroundSyntax.Bands; b++)
        {
            _weights[b] = new float[raw[b].Length];
            for (int k = 0; k < raw[b].Length; k++)
            {
                _weights[b][k] = (float)(raw[b][k] / total[_first[b] + k]);
            }
        }
    }
}
