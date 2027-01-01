using System.Runtime.CompilerServices;
using Encspect.Core;

namespace Encspect.Formats.Dts.Decoding;

internal sealed class FrameDecoder : IFrameDecoder
{
    // Per output sample of each channel, besides the fixed DecodeWork.ForSample: the synthesis filter bank (C.3.6: 512 multiplications and as many additions for the cosine modulation and 1,024 for the filter per slot
    // of 32), charged for the primary channels; 8 for each sample of the LFE channel's interpolation (512 taps for each 64 or 128 samples, 4 to 8 a sample, with its history); and per subband sample of each channel 4 for the
    // inverse quantization and prediction (the four taps of the predictor, C.3.3) and 1 for joint intensity and sum/difference decoding. The synthesis weight is set from the timing
    // in docs/design/decoders.md, not from the operation count.
    internal const long SynthesisUnits = 112;
    internal const long LfeUnits = 8;
    internal const long SubbandSampleUnits = 5;

    // Per subband sample that PredictionBound follows: the four taps for each of the four unknown values.
    internal const long BoundUnits = 16;

    // After a gap the output that depends on the lost frames is withheld: the filter bank's history of 15 vectors of 32 (480 samples). The subband prediction feeds its error on
    // for as long as PredictionBound says, and the measurements leave that out too (docs/design/lossy-decoders.md, "Gaps, withheld output and priming").
    internal const int WithheldAfterGap = 480;

    private const int MaxBlocks = 128;
    private const int History = 4;

    // The specification states no PCM scale (C.3.6 leaves rScale open). The decoded values are those of FFmpeg's decoder times 2^15 times the square root of 2 (a correlation of
    // 0.9999999999996 and that exact ratio on FFmpeg's own encoder files, scripts/fixtures/crosscheck_dts_pcm.py), so full scale 1.0 is 2^15 * sqrt(2) of a decoded value.
    private const float OutputScale = 1f / 46340.95f;

    // The LFE channel's samples are in the units of a 24-bit PCM sample (5.6 rounds them to integers: full scale 2^23), which FFmpeg's decoder agrees with to the same bound; the
    // filter bank's gain makes the primary channels' unit 2^7 times the square root of 2 larger, as the cross-check shows.
    private const float LfeOutputScale = 1f / 8388608f;

    private static readonly float[] Adjustment = [1f, 1.125f, 1.25f, 1.4375f];

    // 6.1 and 6.4.1: the core's surround pair holds XCh's center surround at -3 dB.
    private const float CenterSurroundDownmix = 0.70710678f;

    // Per sample of the center surround that is taken out of the pair.
    internal const long DownmixUnits = 4;

    private readonly DecodeContext _context;
    private readonly DecodeShared _shared;
    private readonly int _channels;
    private readonly SubbandSynthesis[] _synthesis;
    private readonly float[][] _subbands;
    private readonly float[][] _history;
    private readonly float[] _lfeHistory = new float[8];
    private readonly float[] _planar;
    private readonly float[] _slot = new float[MaxBlocks * 32];

    // The channels of the surround pair and of XCh's center surround; -1 without XCh.
    private readonly int _leftSurround = -1;
    private readonly int _rightSurround = -1;
    private readonly int _centerSurround = -1;
    private bool _isFresh = true;
    private int _withheldLeft;

    // The samples still to leave out of the measurements: after a gap what the prediction carries on, and after a frame that failed the container's checksum
    // (CodedFrame.FailsChecksum), whose state the decoder keeps, the synthesis history too (docs/design/damaged-units.md).
    private int _dependentLeft;
    private WithholdReason _dependentReason;
    private readonly PredictionBound _prediction;
    private IPcmSink? _sink;

    public FrameDecoder(DecodeContext context, DecodeShared shared)
    {
        _context = context;
        _shared = shared;
        _channels = context.Setup.Channels;
        int primary = _channels - (shared.Positions[^1] == Position.Lfe ? 1 : 0);
        _synthesis = [.. Enumerable.Range(0, primary).Select(_ => new SubbandSynthesis())];
        _subbands = [.. Enumerable.Range(0, primary).Select(_ => new float[32 * MaxBlocks])];
        _history = [.. Enumerable.Range(0, primary).Select(_ => new float[32 * History])];
        _planar = new float[_channels * MaxBlocks * 32];
        _prediction = new PredictionBound(primary);
        for (int i = 0; i < shared.Positions.Count; i++)
        {
            switch (shared.Positions[i])
            {
                case Position.LeftSurround:
                    _leftSurround = i;
                    break;
                case Position.RightSurround:
                    _rightSurround = i;
                    break;
                case Position.CenterSurround:
                    _centerSurround = i;
                    break;
            }
        }
    }

    public IReadOnlyList<ChecksumResult> Finish(DecodeEnd end) => [];

    public int Decode(in CodedFrame frame)
    {
        SampleBuffers lent = _context.LentBuffers;
        if (lent.IsEmpty || lent.Channels != _channels || lent.Stride < LentLayout.HeaderInts)
        {
            throw new InvalidDataException("The frame was not walked into the lent buffers");
        }

        _context.CancellationToken.ThrowIfCancellationRequested();
        ReadOnlySpan<int> header = lent.Channel(0)[..LentLayout.HeaderInts];
        int primary = header[0];
        int subframes = header[1];
        bool hasLfe = header[14] != 0;
        if (primary + (hasLfe ? 1 : 0) != _channels || subframes < 1 || lent.Stride < LentLayout.Stride(subframes))
        {
            throw new InvalidDataException("The frame's channels are not the stream's");
        }

        int blocks = 0;
        for (int sf = 0; sf < subframes; sf++)
        {
            blocks += lent.Channel(0)[LentLayout.Subframe(sf)] * 8;
        }

        if (blocks is < 1 or > MaxBlocks || blocks != frame.Samples / 32)
        {
            throw new InvalidDataException("The subframes do not hold the frame's samples");
        }

        int amode = header[8];
        if (amode > 9)
        {
            throw new InvalidDataException($"The channel arrangement {amode} is not decoded");
        }

        if (frame.FollowsGap)
        {
            Reset();
            _prediction.Forget();
            // A session that starts after a loss has written nothing before it: its first samples are written and left out of the measurements.
            (_withheldLeft, _dependentLeft) = _isFresh ? (0, WithheldAfterGap) : (WithheldAfterGap, 0);
            _dependentReason = WithholdReason.AfterGap;
        }

        _isFresh = false;
        FlushHistory();
        int samples = blocks * 32;
        _context.AddWork(checked(((DecodeWork.ForSample(4) + SynthesisUnits) * samples * primary) + (hasLfe ? (DecodeWork.ForSample(4) + LfeUnits) * samples : 0) + (SubbandSampleUnits * blocks * 32 * primary) + (_centerSurround >= 0 ? DownmixUnits * samples : 0)));
        _prediction.StartFrame();
        for (int channel = 0; channel < primary; channel++)
        {
            Reconstruct(lent, channel, subframes, header[10] != 0);
        }

        JointIntensity(lent, primary, subframes);
        LeaveOutPredicted(lent, subframes);
        SumDifference(header, primary, blocks);
        for (int channel = 0; channel < primary; channel++)
        {
            int active = lent.Channel(channel)[2];
            int source = lent.Channel(channel)[13];
            _synthesis[channel].Run(_subbands[channel], MaxBlocks, blocks, Math.Max(active, source), header[5] != 0, _planar.AsSpan(channel * MaxBlocks * 32, samples));
        }

        Scale(samples, primary);
        if (_centerSurround >= 0 && _leftSurround >= 0 && _rightSurround >= 0)
        {
            TakeOutCenterSurround(samples);
        }

        if (hasLfe)
        {
            Lfe(lent.Channel(primary), header[9], subframes, _planar.AsSpan(primary * MaxBlocks * 32, samples));
        }

        int written = Write(frame, samples);
        if (frame.FailsChecksum)
        {
            _dependentLeft = Math.Max(_dependentLeft, WithheldAfterGap);
            _dependentReason = WithholdReason.ChecksumFailed;
            _prediction.Forget();
        }

        return written;
    }

    // What the prediction's error reaches in this frame: up to the end of the last subframe that may still be off, and the filter bank's history after it.
    private void LeaveOutPredicted(SampleBuffers lent, int subframes)
    {
        int end = 0;
        for (int sf = 0; sf < subframes; sf++)
        {
            end += lent.Channel(0)[LentLayout.Subframe(sf)] * 8 * 32;
            if (_prediction.IsOff(sf))
            {
                _dependentLeft = Math.Max(_dependentLeft, end + WithheldAfterGap);
            }
        }
    }

    // The subband prediction feeds back into itself across subframes and frames; its history is cut below 1e-30 at the start of each frame (docs/design/lossy-decoders.md, "Determinism").
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void FlushHistory()
    {
        foreach (float[] history in _history)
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

    private void Reset()
    {
        foreach (SubbandSynthesis synthesis in _synthesis)
        {
            synthesis.Reset();
        }

        foreach (float[] history in _history)
        {
            Array.Clear(history);
        }

        Array.Clear(_lfeHistory);
        _dependentLeft = 0;
    }

    // The subband samples of one channel: the indexes times the step size of their quantizer, the scale factor of their part of the subframe and ADJ (5.6), then the prediction (C.3.3).
    // The vectors of high-frequency subbands are format data (D.10.2), see development.md.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Reconstruct(SampleBuffers lent, int channel, int subframes, bool hasHistory)
    {
        ReadOnlySpan<int> plane = lent.Channel(channel);
        float[] subbands = _subbands[channel];
        float[] history = _history[channel];
        if (!hasHistory)
        {
            Array.Clear(history);
            for (int n = 0; n < 32; n++)
            {
                _prediction.Know(channel, n);
            }
        }

        Span<float> coefficients = stackalloc float[History];
        Span<float> vector = stackalloc float[32];
        ReadOnlySpan<int> steps = lent.Channel(0)[12] == 31 ? SubframeTables.StepSizeLossless : SubframeTables.StepSizeLossy;
        int start = 0;
        for (int sf = 0; sf < subframes; sf++)
        {
            int ssc = plane[LentLayout.Subframe(sf)];
            int count = ssc * 8;
            for (int n = 0; n < 32; n++)
            {
                int meta = LentLayout.MetaAt(sf, n);
                int abits = plane[meta];
                Span<float> samples = subbands.AsSpan((n * MaxBlocks) + start, count);
                if (abits == LentLayout.Vq)
                {
                    // 5.6: the 32 samples of the vector, scaled by the subband's scale factor; the subframe takes the first of them.
                    VectorTables.HighFrequency(plane[LentLayout.SamplesAt(sf, n)], vector);
                    float scale = plane[meta + 4];
                    for (int m = 0; m < count; m++)
                    {
                        samples[m] = scale * vector[m];
                    }
                }
                else if (abits <= 0)
                {
                    samples.Clear();
                }
                else
                {
                    ReadOnlySpan<int> values = plane.Slice(LentLayout.SamplesAt(sf, n), count);
                    float step = (float)(steps[Math.Min(abits, 31)] / 4194304.0);
                    int transient = plane[meta + 3] == 0 ? ssc : plane[meta + 3];
                    float adjustment = Adjustment[plane[meta + 7] & 3];
                    float first = step * plane[meta + 4] * adjustment;
                    float second = step * plane[meta + 5] * adjustment;
                    for (int m = 0; m < count; m++)
                    {
                        samples[m] = values[m] * (m / 8 < transient ? first : second);
                    }
                }

                // The history of the subband: its last samples before this subframe, newest first.
                Span<float> past = history.AsSpan(n * History, History);
                // Table 5-29 (5.6) places InverseADPCM() in the loop over the subbands below nVQSUB, so a prediction mode on a vector quantized subband is read and not applied. The text is not explicit
                // (the loop's brace closes before it, C.3.3 gives no exception, X96's Table 6-10 does predict there); libdca decodes it this way and FFmpeg does not.
                bool isPredicted = plane[meta + 1] != 0 && abits != LentLayout.Vq;
                if (!isPredicted)
                {
                    _prediction.Know(channel, n);
                }
                else
                {
                    VectorTables.Coefficients(plane[meta + 2], coefficients);
                    if (_prediction.IsUnknown(channel, n))
                    {
                        _context.AddWork(BoundUnits * count);
                        _prediction.Predict(channel, n, sf, count, coefficients);
                    }

                    for (int m = 0; m < count; m++)
                    {
                        float prediction = 0f;
                        for (int k = 0; k < History; k++)
                        {
                            float previous = m - k - 1 >= 0 ? samples[m - k - 1] : past[k - m];
                            prediction += coefficients[k] * previous;
                        }

                        samples[m] += prediction;
                    }
                }

                for (int k = 0; k < History; k++)
                {
                    past[k] = count - 1 - k >= 0 ? samples[count - 1 - k] : past[k - count];
                }
            }

            start += count;
        }
    }

    // C.3.4: the subbands above a channel's own that it copies from its source channel, scaled.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Scale(int samples, int primary)
    {
        for (int channel = 0; channel < primary; channel++)
        {
            Span<float> plane = _planar.AsSpan(channel * MaxBlocks * 32, samples);
            for (int i = 0; i < plane.Length; i++)
            {
                plane[i] *= OutputScale;
            }
        }
    }

    // The discrete 6.1 channels from the downmix: Ls = Lsdm - 0.7071 Cs and Rs = Rsdm - 0.7071 Cs (6.4.1).
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void TakeOutCenterSurround(int samples)
    {
        ReadOnlySpan<float> center = _planar.AsSpan(_centerSurround * MaxBlocks * 32, samples);
        Span<float> left = _planar.AsSpan(_leftSurround * MaxBlocks * 32, samples);
        Span<float> right = _planar.AsSpan(_rightSurround * MaxBlocks * 32, samples);
        for (int i = 0; i < samples; i++)
        {
            float share = CenterSurroundDownmix * center[i];
            left[i] -= share;
            right[i] -= share;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void JointIntensity(SampleBuffers lent, int primary, int subframes)
    {
        for (int channel = 0; channel < primary; channel++)
        {
            ReadOnlySpan<int> plane = lent.Channel(channel);
            int source = plane[4] - 1;
            // 5.4.3 assumes the source comes first (dts.joint-source where it does not); C.3.4 copies from whichever channel JOINX names.
            if (source < 0 || source >= primary || source == channel)
            {
                continue;
            }

            int start = 0;
            for (int sf = 0; sf < subframes; sf++)
            {
                int count = plane[LentLayout.Subframe(sf)] * 8;
                for (int n = 0; n < 32; n++)
                {
                    int meta = LentLayout.MetaAt(sf, n);
                    if (plane[meta] != LentLayout.Joint)
                    {
                        continue;
                    }

                    float scale = (float)SubframeTables.JointScale[plane[meta + 6]];
                    _prediction.Copy(channel, source, n, sf, scale);
                    for (int m = 0; m < count; m++)
                    {
                        _subbands[channel][(n * MaxBlocks) + start + m] = scale * _subbands[source][(n * MaxBlocks) + start + m];
                    }

                    // The copied samples are the subband's history for a later frame that predicts it (C.3.3 works on the same array as C.3.4).
                    for (int k = 0; k < History; k++)
                    {
                        _history[channel][(n * History) + k] = _subbands[channel][(n * MaxBlocks) + start + count - 1 - k];
                    }

                    _prediction.CopyHistory(channel, source, n, scale);
                }

                start += count;
            }
        }
    }

    // C.3.5: the channels of the front pair and of the surround pair that are coded as sum and difference become left and right.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void SumDifference(ReadOnlySpan<int> header, int primary, int blocks)
    {
        int amode = header[8];
        (int front, int surround) = amode switch
        {
            2 or 6 or 8 => (0, amode == 8 ? 2 : -1),
            3 or 4 => (0, -1),
            5 or 7 => (1, -1),
            9 => (1, 3),
            _ => (-1, -1),
        };
        if (front >= 0 && (amode == 3 || header[6] != 0))
        {
            Mix(front, front + 1, primary, blocks);
        }

        if (surround >= 0 && header[7] != 0)
        {
            Mix(surround, surround + 1, primary, blocks);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Mix(int first, int second, int primary, int blocks)
    {
        if (second >= primary)
        {
            return;
        }

        for (int n = 0; n < 32; n++)
        {
            for (int t = 0; t < blocks; t++)
            {
                int at = (n * MaxBlocks) + t;
                float left = _subbands[first][at];
                float right = _subbands[second][at];
                _subbands[first][at] = left + right;
                _subbands[second][at] = left - right;
            }
        }
    }

    // 5.6 and C.3.7: the decimated samples of each subframe times the step 0.035 and the scale factor, interpolated by the filter of the decimation factor, with the previous samples as history.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Lfe(ReadOnlySpan<int> plane, int lff, int subframes, Span<float> output)
    {
        int factor = lff == 1 ? 128 : 64;
        ReadOnlySpan<double> filter = lff == 1 ? FilterTables.Lfe128 : FilterTables.Lfe64;
        int taps = 512 / factor;
        int written = 0;
        for (int sf = 0; sf < subframes; sf++)
        {
            int ssc = plane[LentLayout.Subframe(sf)];
            int count = 2 * lff * ssc;
            int scaleIndex = Math.Min(plane[LentLayout.Subframe(sf) + 3], SubframeTables.ScaleFactor7.Length - 4);
            float scale = (float)(SubframeTables.ScaleFactor7[scaleIndex] * 0.035) * LfeOutputScale;
            for (int d = 0; d < count; d++)
            {
                // The newest decimated sample goes to the front of the history.
                for (int i = taps - 1; i > 0; i--)
                {
                    _lfeHistory[i] = _lfeHistory[i - 1];
                }

                _lfeHistory[0] = plane[LentLayout.LfeAt(sf) + d] * scale;
                for (int k = 0; k < factor; k++)
                {
                    float acc = 0f;
                    for (int j = 0; j < taps; j++)
                    {
                        acc += _lfeHistory[j] * (float)filter[k + (j * factor)];
                    }

                    output[written++] = acc;
                }
            }
        }
    }

    private int Write(in CodedFrame frame, int samples)
    {
        int withheld = Math.Min(_withheldLeft, samples);
        if (withheld > 0)
        {
            _context.Withhold(frame.FirstSample, withheld, WithholdReason.AfterGap);
            _withheldLeft -= withheld;
        }

        // Both spans count from the frame's start, so where they overlap the larger one is withheld, not their sum.
        int dependent = Math.Min(_dependentLeft, samples);
        _dependentLeft -= dependent;
        int count = samples - withheld;
        if (count == 0)
        {
            return 0;
        }

        if (dependent > withheld)
        {
            _context.WithholdFromMeasurements(frame.FirstSample + withheld, dependent - withheld, _dependentReason);
        }

        _sink ??= _context.DeclareOutput(new PcmFormat(_shared.SampleRate, _channels, 32, SampleFormat.Float32)
        {
            ChannelLayout = Layouts.Speakers(_shared.Positions),
        });
        int stride = MaxBlocks * 32;
        if (withheld > 0)
        {
            for (int channel = 0; channel < _channels; channel++)
            {
                _planar.AsSpan((channel * stride) + withheld, count).CopyTo(_planar.AsSpan(channel * stride, count));
            }
        }

        _sink.Write(new PcmBlock(frame.FirstSample + withheld, count, _channels, stride, _planar));
        return count;
    }
}
