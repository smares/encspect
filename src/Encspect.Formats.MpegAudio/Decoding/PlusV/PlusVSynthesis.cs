using System.Runtime.CompilerServices;
using Encspect.Formats.MpegAudio.PlusV;

namespace Encspect.Formats.MpegAudio.Decoding;

// The high band at half the output rate, mirrored: sines and noise bands whose values go from the block before to the block's in a straight line (PlusV Specification 1.1, 5.1).
internal sealed class PlusVSynthesis
{
    public const int FrameSamples = 576;

    private readonly int _channels;
    private readonly Action<long, double[][]> _noise;
    // Per sine, common to the channels: the amplitude per channel, the frequency, whether it was on, and the phase of 65,536 steps per turn.
    private readonly double[,] _sine = new double[2, 4];
    private readonly double[,] _band = new double[2, PlusVKernels.NoiseBands];
    private readonly int[] _frequency = new int[4];
    private readonly bool[] _isOn = new bool[4];
    private readonly int[] _phase = new int[4];
    private readonly double[] _white = new double[FrameSamples + (2 * PlusVKernels.NoiseReach)];
    private readonly double[][] _bandNoise = [new double[288], new double[288], new double[288], new double[288], new double[288], new double[288], new double[288]];
    private readonly double[] _wave = new double[288];

    public PlusVSynthesis(int channels, Action<long, double[][]>? noise)
    {
        _channels = channels;
        _noise = noise ?? OwnNoise;
    }

    // What one block asks for: the values it goes to, per channel. A silent block (no data, or a frame that waits) takes every level to 0 and keeps the frequencies.
    public struct Target
    {
        public bool IsSilent;
        public bool IsTransition;
        public bool IsDownmixed;
        public int TransitionQuarter;
        public int Sines;
        public PlusVState State;
    }

    // Levels back to 0 and the sines off, as after lost frames. The phases run on.
    public void Reset()
    {
        Array.Clear(_sine);
        Array.Clear(_band);
        Array.Clear(_isOn);
    }

    public void ResetPhases() => Array.Clear(_phase);

    // Renders one block of samples (288 or 192) into the channels' buffers at offset. position is the stream position of the block's first sample at half the output rate.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void Render(in Target target, int samples, long position, double[][] into, int offset)
    {
        for (int c = 0; c < _channels; c++)
        {
            into[c].AsSpan(offset, samples).Clear();
        }

        int length = target.IsTransition ? samples / 4 : samples;
        int start = target.IsTransition ? target.TransitionQuarter * length : 0;
        PlusVState state = target.State;
        for (int s = 0; s < 4; s++)
        {
            Sine(target, ref state, s, samples, start, length, into, offset);
        }

        Noise(target, ref state, samples, start, length, position, into, offset);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Sine(in Target target, ref PlusVState state, int s, int samples, int start, int length, double[][] into, int offset)
    {
        bool isActive = !target.IsSilent && ((target.Sines >> s) & 1) != 0;
        int frequency = state.Frequency[s];
        if (isActive && !_isOn[s])
        {
            _frequency[s] = frequency;
        }

        int next = isActive ? frequency : _frequency[s];
        // The phase advances by (128 - f) * 256 per sample; the ramp's increment has 16 more bits and is rounded toward zero.
        long from = (long)((128 - _frequency[s]) * 256) << 16;
        long to = (long)((128 - next) * 256) << 16;
        long step = (to - from) / length;
        if (isActive && frequency == 0)
        {
            _phase[s] = 0x4000;
        }

        int phase = _phase[s];
        bool isAudible = false;
        Span<double> targets = stackalloc double[2];
        for (int c = 0; c < _channels; c++)
        {
            targets[c] = isActive ? PlusVKernels.SineAmplitude(state.Sine[(c * 4) + s] * state.StepDecibels) : 0;
            if (isActive && target.IsDownmixed)
            {
                targets[c] = (targets[c] + PlusVKernels.SineAmplitude(state.Sine[4 + s] * state.StepDecibels)) / 2;
            }

            isAudible |= targets[c] != 0 || _sine[c, s] != 0;
        }

        for (int i = 0; i < samples; i++)
        {
            int j = Math.Clamp(i - start, 0, length);
            phase = (phase + (int)(j >= length ? to >> 16 : (from + (step * j)) >> 16)) & 0xFFFF;
            _wave[i] = isAudible ? PlusVKernels.Sine(phase) : 0;
        }

        _phase[s] = phase;
        for (int c = 0; c < _channels && isAudible; c++)
        {
            double old = _sine[c, s];
            double change = targets[c] - old;
            double[] output = into[c];
            for (int i = 0; i < samples; i++)
            {
                int j = Math.Clamp(i - start, 0, length);
                output[offset + i] += (old + (change * j / length)) * _wave[i];
            }
        }

        for (int c = 0; c < _channels; c++)
        {
            _sine[c, s] = targets[c];
        }

        _frequency[s] = next;
        _isOn[s] = isActive;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Noise(in Target target, ref PlusVState state, int samples, int start, int length, long position, double[][] into, int offset)
    {
        Span<double> targets = stackalloc double[2 * PlusVKernels.NoiseBands];
        bool isAudible = false;
        for (int c = 0; c < _channels; c++)
        {
            for (int b = 0; b < PlusVKernels.NoiseBands; b++)
            {
                int level = target.IsSilent || b >= state.Bands ? 0 : state.Noise[(c * PlusVKernels.NoiseBands) + b];
                double value = PlusVKernels.NoiseFactor(level, level * state.StepDecibels);
                if (target.IsDownmixed && !target.IsSilent && b < state.Bands)
                {
                    int right = state.Noise[PlusVKernels.NoiseBands + b];
                    value = (value + PlusVKernels.NoiseFactor(right, right * state.StepDecibels)) / 2;
                }

                targets[(c * PlusVKernels.NoiseBands) + b] = value;
                isAudible |= value != 0 || _band[c, b] != 0;
            }
        }

        if (!isAudible)
        {
            return;
        }

        // The sources fill 288 values per band; a shorter block takes the first ones.
        _noise(position, _bandNoise);
        for (int c = 0; c < _channels; c++)
        {
            double[] output = into[c];
            for (int b = 0; b < PlusVKernels.NoiseBands; b++)
            {
                double old = _band[c, b];
                double change = targets[(c * PlusVKernels.NoiseBands) + b] - old;
                _band[c, b] = old + change;
                if (old == 0 && change == 0)
                {
                    continue;
                }

                double[] noise = _bandNoise[b];
                for (int i = 0; i < samples; i++)
                {
                    int j = Math.Clamp(i - start, 0, length);
                    output[offset + i] += (old + (change * j / length)) * noise[i];
                }
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void OwnNoise(long position, double[][] into)
    {
        int count = into[0].Length;
        for (int i = 0; i < count + (2 * PlusVKernels.NoiseReach); i++)
        {
            _white[i] = PlusVKernels.Noise(position - PlusVKernels.NoiseReach + i);
        }

        PlusVKernels.FilterNoise(_white, count, into);
    }
}
