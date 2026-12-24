using System.Runtime.CompilerServices;
using Encspect.Core;

namespace Encspect.Formats.MpegAudio.Decoding.Mp3Pro;

// mp3PRO's pseudo-stereo for a mono stream (docs/design/mp3pro.md, "Channels"): a low-pass part kept in the middle, a delayed and filtered high part added to one side and taken from
// the other, the width ramped per frame toward the target of the header's width index. Double precision; the coefficients are format data of the reference decoder.
internal sealed class Mp3ProPseudoStereo
{
    private static readonly double[] Targets = [0.0, 0.0, 0.4480625, 0.70710677];

    private readonly double _b;
    private readonly double _a;
    private readonly double _g;
    private readonly double _a1;
    private readonly double _a2;
    private readonly int _delay;
    private readonly double _widthA;
    private readonly double _widthB;
    private readonly double _widthRise;
    private readonly double[] _line;
    private int _linePosition;
    private double _previousInput;
    private double _low;
    private double _d1;
    private double _d2;
    private double _width;
    private double _side = 1;
    private double _target;

    public Mp3ProPseudoStereo(int outputRate, int frameSamples)
    {
        (_b, _a, _g, _a1, _a2) = outputRate switch
        {
            32000 => (0.037804723, -0.92439044, 0.41165161, -0.57443237, -0.050292969),
            44100 => (0.027712941, -0.94457400, 0.34075928, -0.60690308, -0.079437256),
            _ => (0.025517702, -0.94896460, 0.34472656, -0.61126709, -0.065307617),
        };
        _delay = (int)Math.Floor((0.007 * outputRate) + 0.5);
        _line = new double[_delay];
        double t = DetMath.Tan(0.05 * Math.PI * frameSamples / outputRate);
        _widthA = -(1 - t) / (1 + t);
        _widthB = t / (1 + t);
        _widthRise = 1 - DetMath.Exp(-frameSamples / (0.07 * outputRate));
    }

    // Whether the width may still differ from that of a decode that kept its state: after a restart or damage, _low follows the recursion from the narrowest width and _high from the widest, so the
    // unknown one lies between the two until they agree with this one's.
    private bool _isSettling;
    private double _lowEnd;
    private double _lowTarget;
    private double _high;
    private double _highTarget;

    // The width may differ this much once settled: an error in it reaches a sample by at most the two signals that make the side, so 1/16,384 of it is within 4 LSB of 16 bits at full scale
    // (docs/design/damaged-units.md).
    private const double Tolerance = 1.0 / 16384;

    // Starts again from silence, as after a gap.
    public void Reset()
    {
        _isSettling = true;
        Unknown();
        Array.Clear(_line);
        (_linePosition, _previousInput, _low, _d1, _d2, _width, _side, _target) = (0, 0, 0, 0, 0, 0, 1, 0);
    }

    private void Unknown() => (_lowEnd, _lowTarget, _high, _highTarget) = (0, 0, Targets[3], Targets[3]);

    // Splits one frame of mono samples into left and right, with the header's width index; returns whether the width may differ from an undamaged decode's after a restart, which the measurements
    // leave out. That ends with the frame that brings both ends within the tolerance of this width. isStated is false for a frame whose width is 0 only because the decoder could not use its element,
    // which ends nothing; isDamaged says that the frame's element is lost or comes from a failed unit, so that an undamaged decode may have another width, which starts the settling.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public bool Process(ReadOnlySpan<double> input, int width, Span<double> left, Span<double> right, bool isStated = true, bool isDamaged = false)
    {
        Flush();
        int count = input.Length;
        double target = Targets[width & 3];
        double c = width == 0 ? 0 : Ramp(target, _target, _width);

        double s = Math.Sqrt(Math.Max(0, 1 - (c * c)));
        for (int n = 0; n < count; n++)
        {
            double x = input[n];
            double low = (_b * (x + _previousInput)) - (_a * _low);
            _previousInput = x;
            _low = low;
            double high = x - low;
            double delayed = _line[_linePosition];
            _line[_linePosition] = high;
            _linePosition = (_linePosition + 1) % _delay;
            double d = (_g * delayed) - (_a1 * _d1) - (_a2 * _d2);
            _d2 = _d1;
            _d1 = d;
            double cn = _width + ((c - _width) * n / count);
            double sn = _side + ((s - _side) * n / count);
            double common = low + (sn * high);
            left[n] = common + (cn * d);
            right[n] = common - (cn * d);
        }

        bool isSettling = _isSettling || isDamaged;
        if (!isStated || isDamaged)
        {
            Unknown();
            _isSettling = isSettling;
        }
        else if (isSettling)
        {
            (_lowEnd, _lowTarget) = (width == 0 ? 0 : Ramp(target, _lowTarget, _lowEnd), target);
            (_high, _highTarget) = (width == 0 ? 0 : Ramp(target, _highTarget, _high), target);
            _isSettling = Math.Max(_high - c, c - _lowEnd) > Tolerance;
        }

        (_width, _side, _target) = (c, s, target);
        return isSettling;
    }

    private double Ramp(double target, double previousTarget, double width)
    {
        double c = (_widthB * (target + previousTarget)) - (_widthA * width);
        return c < target ? c + ((target - c) * _widthRise) : c;
    }

    private void Flush()
    {
        if (Math.Abs(_low) < 1e-30)
        {
            _low = 0;
        }

        if (Math.Abs(_d1) < 1e-30)
        {
            _d1 = 0;
        }

        if (Math.Abs(_d2) < 1e-30)
        {
            _d2 = 0;
        }
    }
}
