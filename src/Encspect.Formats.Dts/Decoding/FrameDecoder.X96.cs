using System.Runtime.CompilerServices;
using Encspect.Core;

namespace Encspect.Formats.Dts.Decoding;

// X96 in the core frame (ETSI TS 102 114 V1.6.1, 6.2, docs/design/dts-extension-decoders.md): the values of 64 subbands, of which the lower 32 are residuals that are added to the
// core's subbands, predicted and copied by joint intensity coding among themselves, before sum/difference decoding and the 64-band synthesis filter bank (D.9).
internal sealed partial class FrameDecoder
{
    private const int WideBands = SubbandSynthesis.WideBands;

    private readonly HighBand? _highBand;

    // What a session that decodes 96 kHz keeps beside the core's state.
    private sealed class HighBand(int primary)
    {
        // Table 6-11: the filter that doubles the LFE channel's sampling frequency, over the samples with a zero after each.
        private static readonly float[] LfeFilter = [0.12553677676342990f, 0.49999913800216800f, 0.74892817046880420f, 0.49999913800216800f, 0.12553677676342990f];

        private readonly float[] _lfeState = new float[4];

        // The subbands that the filter bank takes, X96's and the core's together, and each subband's history of X96's values.
        public float[][] Subbands { get; } = [.. Enumerable.Range(0, primary).Select(_ => new float[WideBands * MaxBlocks])];

        public float[][] History { get; } = [.. Enumerable.Range(0, primary).Select(_ => new float[WideBands * FrameDecoder.History])];

        public PredictionBound Prediction { get; } = new(primary, WideBands);

        public float[] Lfe { get; } = new float[MaxBlocks * 32];

        // X96's values of the subframe in hand, 32 for each subband of each channel.
        public float[] Values { get; } = new float[primary * WideBands * 32];

        // Nothing is left of the frames before.
        public void Reset()
        {
            Lose();
            Array.Clear(_lfeState);
        }

        // A frame's X96 was not read: its history is gone, the LFE channel's is not.
        public void Lose()
        {
            foreach (float[] history in History)
            {
                Array.Clear(history);
            }

            Prediction.Forget();
        }

        // The history is not what the encoder's was.
        public void Forget() => Prediction.Forget();

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public void Flush()
        {
            foreach (float[] history in History)
            {
                for (int i = 0; i < history.Length; i++)
                {
                    if (Math.Abs(history[i]) < 1e-30f)
                    {
                        history[i] = 0f;
                    }
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public void DoubleLfe(int count, Span<float> output)
        {
            float a = _lfeState[0], b = _lfeState[1], c = _lfeState[2], d = _lfeState[3];
            for (int i = 0; i < 2 * count; i++)
            {
                float input = (i & 1) == 0 ? Lfe[i / 2] : 0f;
                output[i] = (LfeFilter[0] * input) + (LfeFilter[1] * a) + (LfeFilter[2] * b) + (LfeFilter[3] * c) + (LfeFilter[4] * d);
                d = c;
                c = b;
                b = a;
                a = input;
            }

            (_lfeState[0], _lfeState[1], _lfeState[2], _lfeState[3]) = (a, b, c, d);
        }
    }

    // Adds X96's values to the core's subbands, into the array of 64 subbands. False where the frame's X96 was not read: the core alone, with zeros above it.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private bool AddHighBand(SampleBuffers lent, int primary, int subframes, bool hasHistory)
    {
        HighBand band = _highBand!;
        int blocks = 0;
        for (int sf = 0; sf < subframes; sf++)
        {
            blocks += lent.Channel(0)[LentLayout.Subframe(sf)] * 8;
        }

        for (int channel = 0; channel < primary; channel++)
        {
            Array.Clear(band.Subbands[channel]);
            for (int n = 0; n < 32; n++)
            {
                _subbands[channel].AsSpan(n * MaxBlocks, blocks).CopyTo(band.Subbands[channel].AsSpan(n * MaxBlocks));
            }
        }

        int x96 = LentLayout.X96Start(subframes);
        band.Prediction.StartFrame();
        if (lent.Channel(0)[x96] == 0)
        {
            band.Lose();
            return false;
        }

        _context.AddWork(checked(SubbandSampleUnits * blocks * WideBands * primary));
        band.Flush();
        if (!hasHistory)
        {
            for (int channel = 0; channel < primary; channel++)
            {
                Array.Clear(band.History[channel]);
                for (int n = 0; n < WideBands; n++)
                {
                    band.Prediction.Know(channel, n);
                }
            }
        }

        uint noise = (uint)lent.Channel(0)[x96 + 2];
        Span<float> values = band.Values;
        int start = 0;
        for (int sf = 0; sf < subframes; sf++)
        {
            int count = lent.Channel(0)[LentLayout.Subframe(sf)] * 8;
            for (int channel = 0; channel < primary; channel++)
            {
                for (int n = 0; n < WideBands; n++)
                {
                    X96Subband(lent, channel, subframes, sf, n, values.Slice(((channel * WideBands) + n) * 32, count), ref noise);
                }
            }

            JoinHighBand(lent, primary, subframes, sf, count, values);
            for (int channel = 0; channel < primary; channel++)
            {
                for (int n = 0; n < WideBands; n++)
                {
                    ReadOnlySpan<float> added = values.Slice(((channel * WideBands) + n) * 32, count);
                    Span<float> sum = band.Subbands[channel].AsSpan((n * MaxBlocks) + start, count);
                    for (int m = 0; m < count; m++)
                    {
                        sum[m] += added[m];
                    }
                }
            }

            start += count;
        }

        return true;
    }

    // One subband of one subframe (6.2.4.6): the quantized values, the vector or the noise, times the scale factor, then the prediction.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void X96Subband(SampleBuffers lent, int channel, int subframes, int sf, int n, Span<float> samples, ref uint noise)
    {
        HighBand band = _highBand!;
        ReadOnlySpan<int> plane = lent.Channel(channel);
        int meta = LentLayout.X96MetaAt(subframes, sf, n);
        int at = LentLayout.X96SamplesAt(subframes, sf, n);
        int abits = plane[meta];
        int scale = plane[meta + 3];
        samples.Clear();
        if (abits == 1)
        {
            // Each 10-bit index gives up to 16 values of a vector of D.10.2.
            Span<float> vector = stackalloc float[32];
            for (int m = 0; m < samples.Length; m += 16)
            {
                VectorTables.HighFrequency(plane[at + (m / 16)], vector);
                for (int k = 0; k < Math.Min(16, samples.Length - m); k++)
                {
                    samples[m + k] = scale * vector[k];
                }
            }
        }
        else if (abits == 0 && scale != 0)
        {
            // Uniform noise in [-0.5, 0.5) times the scale factor, from a linear congruential generator that the frame's seed starts.
            for (int m = 0; m < samples.Length; m++)
            {
                noise = unchecked((noise * 1664525) + 1013904223);
                samples[m] = scale * ((int)noise * (1f / 4294967296f));
            }
        }
        else if (abits > 1)
        {
            ReadOnlySpan<int> steps = lent.Channel(0)[12] == 31 ? SubframeTables.StepSizeLossless : SubframeTables.StepSizeLossy;
            float step = (float)(steps[Math.Min(abits - 1, 31)] / 4194304.0) * scale;
            for (int m = 0; m < samples.Length; m++)
            {
                samples[m] = plane[at + m] * step;
            }
        }

        Span<float> past = band.History[channel].AsSpan(n * History, History);
        if (abits < 0 || plane[meta + 1] == 0)
        {
            band.Prediction.Know(channel, n);
        }
        else
        {
            Span<float> coefficients = stackalloc float[History];
            VectorTables.Coefficients(plane[meta + 2], coefficients);
            if (band.Prediction.IsUnknown(channel, n))
            {
                _context.AddWork(BoundUnits * samples.Length);
                band.Prediction.Predict(channel, n, sf, samples.Length, coefficients);
            }

            Predict(samples, past, coefficients);
        }

        Remember(samples, past);
    }

    // Joint intensity coding among X96's values: the subbands above a channel's own that it copies from its source channel, scaled, with their history.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void JoinHighBand(SampleBuffers lent, int primary, int subframes, int sf, int count, Span<float> values)
    {
        HighBand band = _highBand!;
        for (int channel = 0; channel < primary; channel++)
        {
            ReadOnlySpan<int> plane = lent.Channel(channel);
            int source = plane[LentLayout.X96Start(subframes) + 1] - 1;
            if (source < 0 || source >= primary || source == channel)
            {
                continue;
            }

            for (int n = 0; n < WideBands; n++)
            {
                int joint = plane[LentLayout.X96MetaAt(subframes, sf, n) + 4];
                if (joint == 0)
                {
                    continue;
                }

                float scale = (float)SubframeTables.JointScale[joint - 1];
                Span<float> from = values.Slice(((source * WideBands) + n) * 32, count);
                Span<float> to = values.Slice(((channel * WideBands) + n) * 32, count);
                for (int m = 0; m < count; m++)
                {
                    to[m] = scale * from[m];
                }

                band.Prediction.Copy(channel, source, n, sf, scale);
                Remember(to, band.History[channel].AsSpan(n * History, History));
                band.Prediction.CopyHistory(channel, source, n, scale);
            }
        }
    }
}
