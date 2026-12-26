using System.Runtime.CompilerServices;
using Encspect.Formats.MpegAudio.Surround;

namespace Encspect.Formats.MpegAudio.Decoding;

// What the synthesis does not know after damage (docs/design/mp3-surround.md, "Damage and withheld samples"): per channel and band the lowest and the highest level
// that the undamaged decode's smoothing can hold, per channel the same of its activity, and after lost audio a margin on each band's steadiness, which falls by the
// factor of the averages a set. Its updates are the synthesis's own, on both bounds.
internal sealed class SurroundBounds
{
    // The levels an element can give, in dB.
    private const float LeastLevel = -24;
    private const float MostLevel = 24;

    // Activities closer than this are one value, and a band's margin below the last is none. Levels have no such width: a smoothed level can lie on the half where
    // it is rounded, so their bounds are kept until they are equal, which the single precision of some steady bands never reaches. A set is certain all the same
    // once both bounds round to the same decibels.
    private const double ActivityWidth = 1e-9;
    private const double MarginGone = 1e-9;

    private readonly float[,] _low = new float[SurroundSynthesis.Channels, SurroundSyntax.Bands];
    private readonly float[,] _high = new float[SurroundSynthesis.Channels, SurroundSyntax.Bands];
    private readonly double[] _activityLow = new double[SurroundSynthesis.Channels];
    private readonly double[] _activityHigh = new double[SurroundSynthesis.Channels];
    private double _margin;

    public SurroundBounds(float[,] levels, double[] activity)
    {
        Array.Copy(levels, _low, levels.Length);
        Array.Copy(levels, _high, levels.Length);
        activity.CopyTo(_activityLow, 0);
        activity.CopyTo(_activityHigh, 0);
    }

    // The energy of each bin that the margin is measured against, the largest before and shortly after the loss.
    public double[] Reference { get; } = new double[SurroundKernels.Bins];

    public double[] Margin { get; } = new double[SurroundSyntax.Bands];

    // The share of the margin that is left: 0 where no audio was lost.
    public double MarginLeft => _margin;

    // Every level and activity is unknown, and after lost audio the margin starts.
    public void Lose()
    {
        for (int c = 1; c < SurroundSynthesis.Channels; c++)
        {
            _activityLow[c] = 0;
            _activityHigh[c] = 1;
            for (int b = 0; b < SurroundSyntax.Bands; b++)
            {
                _low[c, b] = LeastLevel;
                _high[c, b] = MostLevel;
            }
        }

        _activityLow[0] = 0;
        _activityHigh[0] = 1;
        StartMargin();
    }

    // The audio is doubtful: the steadiness has a margin again.
    public void StartMargin() => _margin = 1;

    public void Fade(double factor)
    {
        _margin *= factor;
        if (_margin < 1e-30)
        {
            _margin = 0;
        }
    }

    // A set whose element is not known: the undamaged decode read any level, and any flags.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void Unknown(ReadOnlySpan<double> steadiness, float smoothing, double activity)
    {
        for (int b = 0; b < SurroundSyntax.Bands; b++)
        {
            for (int c = 1; c < SurroundSynthesis.Channels; c++)
            {
                Update(c, b, LeastLevel, MostLevel, steadiness[b], smoothing);
            }
        }

        for (int c = 0; c < SurroundSynthesis.Channels; c++)
        {
            _activityLow[c] *= activity;
            _activityHigh[c] = 1;
        }
    }

    // One band of one channel with the read level (or any of the two bounds): smoothed where the band is steady, as the synthesis does it, both where the margin
    // cannot tell. Returns whether the bounds round to one whole decibel, and then that level.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public bool Level(int channel, int band, float read, double steadiness, float smoothing, out float level)
    {
        Update(channel, band, read, read, steadiness, smoothing);
        level = _low[channel, band];
        return Math.Floor(level + 0.5) == Math.Floor(_high[channel, band] + 0.5);
    }

    // The activity of a channel with its flag, as the synthesis fades it. Returns whether both bounds give one fade, and then the activity.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public bool Activity(int channel, double on, double factor, out double activity)
    {
        double keep = (1 - factor) * on;
        _activityLow[channel] = Math.Max(on, keep + (factor * _activityLow[channel]));
        _activityHigh[channel] = Math.Max(on, keep + (factor * _activityHigh[channel]));
        activity = _activityLow[channel];
        double low = activity < 0.001 ? 0 : activity;
        double high = _activityHigh[channel] < 0.001 ? 0 : _activityHigh[channel];
        return high - low <= ActivityWidth;
    }

    // Whether nothing is left that could differ from the undamaged decode.
    public bool IsDone()
    {
        foreach (double margin in Margin)
        {
            if (margin >= MarginGone)
            {
                return false;
            }
        }

        for (int c = 0; c < SurroundSynthesis.Channels; c++)
        {
            if (_activityHigh[c] - _activityLow[c] > ActivityWidth)
            {
                return false;
            }

            for (int b = 0; b < SurroundSyntax.Bands; b++)
            {
                if (_high[c, b] != _low[c, b])
                {
                    return false;
                }
            }
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Update(int c, int b, float low, float high, double steadiness, float smoothing)
    {
        // The LFE above band 0 is silent whatever its level.
        if (c == 3 && b > 0)
        {
            return;
        }

        float one = 1f - smoothing;
        float kept = one * _low[c, b];
        float read = smoothing * low;
        float steadyLow = kept + read;
        kept = one * _high[c, b];
        read = smoothing * high;
        float steadyHigh = kept + read;
        double margin = Margin[b];
        if (steadiness - margin > 0.8)
        {
            (_low[c, b], _high[c, b]) = (steadyLow, steadyHigh);
        }
        else if (steadiness + margin > 0.8)
        {
            (_low[c, b], _high[c, b]) = (Math.Min(steadyLow, low), Math.Max(steadyHigh, high));
        }
        else
        {
            (_low[c, b], _high[c, b]) = (low, high);
        }
    }
}
