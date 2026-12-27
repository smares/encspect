using System.Runtime.CompilerServices;
using Encspect.Core;
using Encspect.Formats.MpegAudio.Surround;

namespace Encspect.Formats.MpegAudio.Decoding;

// The synthesis of MP3 Surround (docs/design/mp3-surround.md, "Synthesis"): per set of 576 samples the two downmix channels through a transform of 1,024 points, the six
// channels' gains over 20 bands, and back. An element's values are those of one set; a set that is off has the gain 1 for left and right and none for the others.
internal sealed class SurroundSynthesis
{
    public const int SetSamples = 576;
    public const int Channels = 6;

    private const int BufferSamples = 2 * SetSamples;

    // The transform covers the last 1,024 samples of the buffer.
    private const int Offset = BufferSamples - SurroundKernels.Length;
    private const int Flat = 448;
    private const double MaximumFactor = 3.1622777;

    private readonly ReadOnlyMemory<int> _bandEnds;
    private readonly SurroundWeights _weights;
    private readonly double[] _window = new double[SurroundKernels.Length];
    private readonly double[][] _input = [new double[BufferSamples], new double[BufferSamples]];
    private readonly double[][] _overlap = [.. Enumerable.Range(0, Channels).Select(_ => new double[BufferSamples])];
    private readonly double[][] _delay;
    private int _delayAt;

    // The spectrum of the sum of the set before, and its recursive averages per bin (A and B the powers, X the cross spectrum), from which a band's steadiness follows.
    private readonly double[] _previousRe = new double[SurroundKernels.Bins];
    private readonly double[] _previousIm = new double[SurroundKernels.Bins];
    private readonly double[] _previousPower = new double[SurroundKernels.Bins];
    private readonly double[] _sumPower = new double[SurroundKernels.Bins];
    private readonly double[] _crossRe = new double[SurroundKernels.Bins];
    private readonly double[] _crossIm = new double[SurroundKernels.Bins];
    private readonly double _averageFactor;
    private readonly float _smoothingFactor;

    // The power of a bin of the sum of the two channels at full scale, which no lost audio within full scale exceeds.
    private readonly double _fullScalePower;
    private readonly double _activityFactor;

    // What is not known after damage, null where nothing is.
    private SurroundBounds? _bounds;

    private readonly float[,] _memory = new float[Channels, SurroundSyntax.Bands];
    private readonly double[] _activity = new double[Channels];
    private readonly double[] _steadiness = new double[SurroundSyntax.Bands];
    private readonly double[] _gain = new double[Channels * SurroundSyntax.Bands];
    private readonly double[][] _spectrumRe = [new double[SurroundKernels.Bins], new double[SurroundKernels.Bins]];
    private readonly double[][] _spectrumIm = [new double[SurroundKernels.Bins], new double[SurroundKernels.Bins]];
    private readonly double[] _outRe = new double[SurroundKernels.Bins];
    private readonly double[] _outIm = new double[SurroundKernels.Bins];
    private readonly double[] _binGain = new double[SurroundKernels.Bins];
    private readonly double[] _block = new double[SurroundKernels.Length];
    private readonly double[] _work = new double[SurroundKernels.Length];

    public SurroundSynthesis(int sampleRate)
    {
        _bandEnds = (sampleRate == 48000 ? SurroundTables.BandEnds48000 : SurroundTables.BandEnds44100).ToArray();
        _weights = SurroundWeights.For(sampleRate);
        for (int n = 0; n < SurroundKernels.Length; n++)
        {
            // sin(pi n / 896) up to 448, 1 up to 576, then sin(pi (n - 128) / 896).
            int at = n < Flat ? n : n < SetSamples ? Flat : n - (SetSamples - Flat);
            _window[n] = n < Flat || n >= SetSamples ? DetMath.Sin(Math.PI * at / 896) : 1.0;
        }

        double windowSum = 0;
        foreach (double weight in _window)
        {
            windowSum += weight;
        }

        _fullScalePower = 4 * windowSum * windowSum;
        _averageFactor = SetSamples / (0.050 * sampleRate);
        _smoothingFactor = (float)(SetSamples / (0.500 * sampleRate));
        _activityFactor = SetSamples / (0.01865 * sampleRate);
        int delay = (int)(0.027 * sampleRate);
        _delay = [new double[delay], new double[delay]];
        Array.Fill(_previousRe, 1e-10);
        Array.Fill(_previousIm, 1e-10);
        Array.Fill(_previousPower, 1e-10);
        Array.Fill(_sumPower, 1e-10);
        Array.Fill(_crossRe, 1e-10);
        Array.Fill(_crossIm, 1e-10);
        Array.Fill(_activity, 1.0);
    }

    // The synthesis after audio of the stream was lost, or at a start that misses what came before, or at a restart that damage may have moved: it starts afresh and
    // knows no level or activity.
    public static SurroundSynthesis AfterLoss(int sampleRate, SurroundSynthesis before)
    {
        var synthesis = new SurroundSynthesis(sampleRate);
        var bounds = new SurroundBounds(synthesis._memory, synthesis._activity);
        bounds.Lose();
        before.Reference(bounds);
        synthesis._bounds = bounds;
        return synthesis;
    }

    // The core's output is wrong from here on though the levels are read: the steadiness has a margin.
    public void DoubtAudio()
    {
        _bounds ??= new SurroundBounds(_memory, _activity);
        Reference(_bounds);
        _bounds.StartMargin();
    }

    // The undamaged decode may have restarted the synthesis where this one goes on: no level or activity is known, and the averages have a margin.
    public void Doubt()
    {
        DoubtAudio();
        _bounds!.Lose();
    }

    // The energy the margin is measured against: full scale, and what the averages hold where that is more.
    private void Reference(SurroundBounds bounds)
    {
        for (int k = 0; k < SurroundKernels.Bins; k++)
        {
            bounds.Reference[k] = Math.Max(bounds.Reference[k], Math.Max(_fullScalePower, Math.Max(_previousPower[k], _sumPower[k])));
        }
    }

    // The samples the back channels lag behind the front ones.
    public int BackDelay => _delay[0].Length;

    // Synthesizes one set of the two downmix channels into the six channels' 576 samples at output, channel c from c * stride on. levels is null for a set that is off;
    // otherwise it holds the set's level indices 0 to 16 (parameter, band) and active its channels' flags, channel 0 in bit 5.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public bool Synthesize(ReadOnlySpan<float> left, ReadOnlySpan<float> right, ReadOnlySpan<short> levels, int active, double downmixGain, Span<float> output, int stride,
        bool isElementUnknown = false)
    {
        Analyze(0, left);
        Analyze(1, right);
        Steadiness();
        if (levels.IsEmpty)
        {
            if (isElementUnknown)
            {
                _bounds ??= new SurroundBounds(_memory, _activity);
                _bounds.Unknown(_steadiness, _smoothingFactor, _activityFactor);
            }

            for (int c = 0; c < Channels; c++)
            {
                Apply(c, c < 2 ? c : -1, null, output.Slice(c * stride, SetSamples));
            }

            return _bounds is null;
        }

        bool isCertain = Gains(levels, active, downmixGain);
        for (int c = 0; c < Channels; c++)
        {
            // Left and back left come from the left downmix, right and back right from the right, center and LFE from their sum.
            Apply(c, c is 0 or 4 ? 0 : c is 1 or 5 ? 1 : 2, _gain, output.Slice(c * stride, SetSamples));
        }

        if (isCertain && _bounds?.IsDone() == true)
        {
            _bounds = null;
        }

        return isCertain;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Analyze(int channel, ReadOnlySpan<float> samples)
    {
        double[] input = _input[channel];
        Array.Copy(input, SetSamples, input, 0, SetSamples);
        for (int n = 0; n < SetSamples; n++)
        {
            input[SetSamples + n] = samples[n];
        }

        for (int n = 0; n < SurroundKernels.Length; n++)
        {
            _block[n] = input[Offset + n] * _window[n];
        }

        SurroundKernels.Forward(_block, _spectrumRe[channel], _spectrumIm[channel], _work);
    }

    // How steady each band of the sum of the two channels is from set to set, 0 to about 1 (averages of 50 ms).
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Steadiness()
    {
        double factor = _averageFactor;
        double keep = 1 - factor;
        ReadOnlySpan<int> ends = _bandEnds.Span;
        for (int b = 0, k = 0; b < SurroundSyntax.Bands; b++)
        {
            double weighted = 0;
            double weights = 0;
            for (; k < ends[b]; k++)
            {
                double re = _spectrumRe[0][k] + _spectrumRe[1][k];
                double im = _spectrumIm[0][k] + _spectrumIm[1][k];
                double previousPower = (_previousRe[k] * _previousRe[k]) + (_previousIm[k] * _previousIm[k]);
                double power = (re * re) + (im * im);
                double a = (keep * _previousPower[k]) + (factor * previousPower);
                double sumPower = (keep * _sumPower[k]) + (factor * power);

                // P times the conjugate of S.
                double crossRe = (keep * _crossRe[k]) + (factor * ((_previousRe[k] * re) + (_previousIm[k] * im)));
                double crossIm = (keep * _crossIm[k]) + (factor * ((_previousIm[k] * re) - (_previousRe[k] * im)));
                _previousPower[k] = Flush(a);
                _sumPower[k] = Flush(sumPower);
                _crossRe[k] = Flush(crossRe);
                _crossIm[k] = Flush(crossIm);
                _previousRe[k] = re;
                _previousIm[k] = im;

                double weight = previousPower + power;
                weighted += weight * Math.Sqrt((crossRe * crossRe) + (crossIm * crossIm) + 1e-20) / (Math.Max(a, sumPower) + 1e-20);
                weights += weight;
            }

            _steadiness[b] = (weighted + 1e-20) / (weights + 1e-20);
        }

        if (_bounds is { } bounds)
        {
            Margins(bounds);
        }
    }

    // Each band's margin on its steadiness: per bin the averages' factor to the power of the sets since, times the reference energy over the present one,
    // weighted as the steadiness is.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Margins(SurroundBounds bounds)
    {
        ReadOnlySpan<int> ends = _bandEnds.Span;
        bool isEarly = bounds.MarginLeft > 0.1;
        bounds.Fade(1 - _averageFactor);
        for (int b = 0, k = 0; b < SurroundSyntax.Bands; b++)
        {
            double weighted = 0;
            double weights = 0;
            for (; k < ends[b]; k++)
            {
                double present = Math.Max(_previousPower[k], _sumPower[k]);
                if (isEarly)
                {
                    bounds.Reference[k] = Math.Max(bounds.Reference[k], present);
                }

                double weight = (_previousRe[k] * _previousRe[k]) + (_previousIm[k] * _previousIm[k]) + _previousPower[k];
                weighted += weight * bounds.MarginLeft * bounds.Reference[k] / (present + 1e-20);
                weights += weight;
            }

            bounds.Margin[b] = weighted / (weights + 1e-20);
        }
    }

    private static double Flush(double value) => Math.Abs(value) < 1e-30 ? 0 : value;

    // The six channels' gains per band (docs/design/mp3-surround.md, "Synthesis", steps 3 to 5).
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private bool Gains(ReadOnlySpan<short> levels, int active, double downmixGain)
    {
        bool isCertain = true;
        ReadOnlySpan<int> ends = _bandEnds.Span;
        Span<double> gain = _gain;
        Span<double> powers = stackalloc double[3];
        for (int b = 0, start = 0; b < SurroundSyntax.Bands; start = ends[b], b++)
        {
            double squares = 0;
            for (int c = 0; c < Channels; c++)
            {
                double level = 0;
                if (c > 0)
                {
                    int parameter = c - 1;
                    level = parameter == SurroundSyntax.LfeParameter && b > 0 ? 25 : (levels[(parameter * SurroundSyntax.Bands) + (parameter == SurroundSyntax.LfeParameter ? 0 : b)] - 8) * 3;
                }

                float undamaged = 0;
                bool isBounded = _bounds is not null && c > 0 && !(c == 3 && b > 0);
                if (isBounded)
                {
                    bool isOne = _bounds!.Level(c, b, (float)level, _steadiness[b], _smoothingFactor, out undamaged);
                    isCertain &= isOne;
                    isBounded = isOne;
                }

                if (_steadiness[b] > 0.8)
                {
                    // The smoothing is in single precision: its result is rounded to whole decibels and can lie on an exact half.
                    float factor = _smoothingFactor;
                    float one = 1f - factor;
                    float kept = one * _memory[c, b];
                    float read = factor * (float)level;
                    level = kept + read;
                }

                // Where the bounds round to one decibel, the undamaged decode's level is one of them.
                if (isBounded)
                {
                    level = undamaged;
                }

                _memory[c, b] = (float)Flush(level);
                double linear = c == 3 && b > 0 ? 0 : DetMath.Pow(10, Math.Floor(level + 0.5) / 20);
                gain[(c * SurroundSyntax.Bands) + b] = linear;
                squares += linear * linear;
            }

            double norm = Math.Sqrt(squares);
            int width = ends[b] - start;
            double leftPower = 0;
            double rightPower = 0;
            double sumPower = 0;
            for (int k = start; k < ends[b]; k++)
            {
                double lre = _spectrumRe[0][k];
                double lim = _spectrumIm[0][k];
                double rre = _spectrumRe[1][k];
                double rim = _spectrumIm[1][k];
                leftPower += (lre * lre) + (lim * lim);
                rightPower += (rre * rre) + (rim * rim);
                sumPower += ((lre + rre) * (lre + rre)) + ((lim + rim) * (lim + rim));
            }

            powers[0] = leftPower / width;
            powers[1] = rightPower / width;
            powers[2] = sumPower / width;
            for (int c = 0; c < Channels; c++)
            {
                int source = c is 0 or 4 ? 0 : c is 1 or 5 ? 1 : 2;

                // 2.5195262 is 1 over 0.63 squared; 0.63 is the downmix gain of version 1.
                double factor = Math.Min(Math.Sqrt(2.5195262 / 6 * (powers[0] + powers[1]) / (powers[source] + 1e-10)), MaximumFactor) * 0.63 / downmixGain;
                gain[(c * SurroundSyntax.Bands) + b] = gain[(c * SurroundSyntax.Bands) + b] / norm * factor;
            }
        }

        double sqrtSix = Math.Sqrt(6);
        for (int c = 0; c < Channels; c++)
        {
            double on = (active >> (5 - c)) & 1;
            double kept = ((1 - _activityFactor) * on) + (_activityFactor * _activity[c]);
            _activity[c] = Flush(Math.Max(on, kept));
            if (_bounds is not null)
            {
                bool isOne = _bounds.Activity(c, on, _activityFactor, out double activity);
                isCertain &= isOne;
                _activity[c] = isOne ? activity : _activity[c];
            }

            double fade = _activity[c] < 0.001 ? 0 : _activity[c];
            for (int b = 0; b < SurroundSyntax.Bands; b++)
            {
                gain[(c * SurroundSyntax.Bands) + b] *= fade * sqrtSix;
            }
        }

        return isCertain;
    }

    // The channel's set from its base spectrum (0 left, 1 right, 2 their sum, -1 none) times its gains over the bins: inverse transform, window and overlap-add, and the delay of
    // the back channels.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Apply(int channel, int source, double[]? gain, Span<float> output)
    {
        double[] overlap = _overlap[channel];
        if (source >= 0)
        {
            if (gain is null)
            {
                Array.Fill(_binGain, 1.0);
            }
            else
            {
                Array.Clear(_binGain);
                for (int b = 0; b < SurroundSyntax.Bands; b++)
                {
                    ReadOnlySpan<float> weights = _weights.Of(b);
                    double value = gain[(channel * SurroundSyntax.Bands) + b];
                    for (int k = 0, at = _weights.First(b); k < weights.Length; k++, at++)
                    {
                        _binGain[at] += weights[k] * value;
                    }
                }
            }

            for (int k = 0; k < SurroundKernels.Bins; k++)
            {
                double re = source == 2 ? _spectrumRe[0][k] + _spectrumRe[1][k] : _spectrumRe[source][k];
                double im = source == 2 ? _spectrumIm[0][k] + _spectrumIm[1][k] : _spectrumIm[source][k];
                _outRe[k] = re * _binGain[k];
                _outIm[k] = im * _binGain[k];
            }

            SurroundKernels.Inverse(_outRe, _outIm, _block, _work);
            for (int n = 0; n < SurroundKernels.Length; n++)
            {
                overlap[Offset + n] += _block[n] * _window[n];
            }
        }

        if (channel >= 4)
        {
            double[] line = _delay[channel - 4];
            int at = _delayAt;
            for (int n = 0; n < SetSamples; n++)
            {
                output[n] = (float)line[at];
                line[at] = overlap[n];
                at = at + 1 == line.Length ? 0 : at + 1;
            }

            if (channel == Channels - 1)
            {
                _delayAt = at;
            }
        }
        else
        {
            for (int n = 0; n < SetSamples; n++)
            {
                output[n] = (float)overlap[n];
            }
        }

        Array.Copy(overlap, SetSamples, overlap, 0, SetSamples);
        Array.Clear(overlap, SetSamples, SetSamples);
    }
}
