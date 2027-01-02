using System.Runtime.CompilerServices;

namespace Encspect.Formats.Dts.Decoding;

// How far the subband prediction can still be from an undecoded past (docs/design/measured-bound.md). The predictor is linear (C.3.3), so after a gap the error follows its
// recursion without the input: e[m] = sum of c_k e[m-1-k], from four unknown values. The four responses to the basis states are carried per channel and subband; a subband no
// larger than a full-scale sine's bounds the error by their magnitudes. A subframe that does not predict a subband ends its error.
internal sealed class PredictionBound(int channels, int bands = SubbandSynthesis.Bands)
{
    private const int Order = 4;

    // The error is below 4 LSB of 16 bits once the sum over the subbands of all channels is below this: the synthesis filter bank can give the subband errors 1.37 times the output
    // that a full-scale sine in one subband gives (the sum of its impulse response's magnitudes against its largest sine gain, with the filter of either kind).
    private const double Clean = 4.0 / 32768 / 1.4;

    private const double Gone = 1e-12;
    private const int MaxSubframes = 16;

    // Per channel and subband the four rows, newest first, of the history's dependence on the four unknown values.
    private readonly double[] _rows = new double[channels * bands * Order * Order];
    private readonly bool[] _isUnknown = new bool[channels * bands];

    // The largest sum of magnitudes of each channel's subbands in each subframe of the frame in hand, and the sum over them.
    private readonly double[] _bands = new double[channels * MaxSubframes * bands];
    private readonly double[] _totals = new double[MaxSubframes];

    public bool IsUnknown(int channel, int band) => _isUnknown[(channel * bands) + band];

    // Every subband's history is unknown: a unit was lost, or one that failed its check left its values.
    public void Forget()
    {
        Array.Clear(_rows);
        for (int band = 0; band < _isUnknown.Length; band++)
        {
            for (int i = 0; i < Order; i++)
            {
                _rows[(((band * Order) + i) * Order) + i] = 1;
            }

            _isUnknown[band] = true;
        }
    }

    public void StartFrame()
    {
        Array.Clear(_bands);
        Array.Clear(_totals);
    }

    // A subband's history no longer depends on what is unknown.
    public void Know(int channel, int band)
    {
        int at = (channel * bands) + band;
        _isUnknown[at] = false;
    }

    // A predicted subframe of count samples.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void Predict(int channel, int band, int subframe, int count, ReadOnlySpan<float> coefficients)
    {
        int at = (channel * bands) + band;
        if (!_isUnknown[at])
        {
            return;
        }

        Span<double> rows = _rows.AsSpan(at * Order * Order, Order * Order);
        Span<double> next = stackalloc double[Order];
        double largest = 0;
        for (int m = 0; m < count; m++)
        {
            double magnitude = 0;
            for (int i = 0; i < Order; i++)
            {
                double value = 0;
                for (int k = 0; k < Order; k++)
                {
                    value += coefficients[k] * rows[(k * Order) + i];
                }

                next[i] = Math.Clamp(value, -1e30, 1e30);
                magnitude += Math.Abs(next[i]);
            }

            rows[..((Order - 1) * Order)].CopyTo(rows[Order..]);
            next.CopyTo(rows);
            largest = Math.Max(largest, magnitude);
        }

        _bands[(channel * MaxSubframes * bands) + (subframe * bands) + band] = largest;
        _totals[subframe] += largest;
        double held = 0;
        foreach (double value in rows)
        {
            held = Math.Max(held, Math.Abs(value));
        }

        if (held < Gone)
        {
            Know(channel, band);
        }
    }

    // The history of a subband copied from another channel is that channel's, scaled, and depends on what is unknown as it does.
    public void CopyHistory(int channel, int source, int band, double scale)
    {
        int to = (channel * bands) + band;
        int from = (source * bands) + band;
        _isUnknown[to] = _isUnknown[from];
        for (int i = 0; i < Order * Order; i++)
        {
            _rows[(to * Order * Order) + i] = scale * _rows[(from * Order * Order) + i];
        }
    }

    // A subband copied from another channel, scaled (joint intensity coding, C.3.4), takes its error.
    public void Copy(int channel, int source, int band, int subframe, double scale)
    {
        _totals[subframe] += Math.Abs(scale) * _bands[(source * MaxSubframes * bands) + (subframe * bands) + band];
    }

    // Whether the frame's subframe may still be off.
    // gain is what the decoder's later steps multiply an error by.
    public bool IsOff(int subframe, double gain) => _totals[subframe] * gain > Clean;
}
