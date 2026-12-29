using System.Runtime.CompilerServices;
using Encspect.Core;

namespace Encspect.Formats.Wma.Decoding;

// The decoding state of one stream of Windows Media Audio Voice (docs/design/wma-voice-decoding.md; its section names are used below): the LSPs of the last superframe, the histories of
// the excitation, of the synthesis and of the postfilter, the gain prediction errors, the silence gain, the window pulse offset and the frame counter. The walk has read every field
// of a superframe already (they depend on the pitch state the parser keeps), so this adds the reconstruction: the LSPs, the excitation, the synthesis and the postfilter.
internal sealed class VoiceFrameDecoder : IFrameDecoder
{
    private const int FrameSamples = 160;
    private const int SuperframeSamples = 480;

    // Work units per sample of a frame that is not silence for the denoise filter: the description's estimate was 141; the measured time of this decoder (DecoderWorkTests) asks for more.
    private const int DenoiseUnits = 500;

    private static readonly float[] PredictionWeights = [0.8169f, -0.06545f, 0.1726f, 0.0185f, -0.0359f, 0.0458f];

    private readonly DecodeContext _context;
    private readonly VoiceParameters _p;
    private readonly VoiceLsp _lsp;
    private readonly VoicePostfilter? _postfilter;
    private readonly int _k;
    private readonly int _history;
    private readonly float[] _excitation;
    private readonly float[] _synthesis;
    private readonly float[] _output = new float[SuperframeSamples];
    private readonly float[] _fixed = new float[FrameSamples];
    private readonly float[] _coefficients = new float[16];
    private readonly double[] _lambda;
    private readonly double[][] _ends = [new double[16], new double[16], new double[16]];
    private readonly double[] _omega = new double[16];
    private readonly float[] _errors = new float[6];
    private readonly bool[] _isFree = new bool[80];
    private readonly int[] _signs = new int[5];
    private readonly int[] _firsts = new int[5];
    private readonly int[] _seconds = new int[5];
    private readonly int[] _stages = new int[8];
    private readonly int[] _residualStages = new int[8];
    private readonly int[][] _frameStages = [new int[8], new int[8], new int[8]];
    private float _silenceGain;
    private int _nextPulse;
    private int _frameCounter;
    private int _unwrittenLeft;
    private int _lostBefore;
    private IPcmSink? _sink;

    // After a loss or a failed check the superframes are decoded by the twins too (TwinSpan): decoders of this class whose Reconstruct alone is used. The written decode is measured
    // again once they agree with it (docs/design/measured-bound.md, "Recursive decoders").
    private readonly TwinSpan _span;
    private VoiceFrameDecoder[]? _twins;
    private float[][]? _twinOutputs;
    private WithholdReason _spanReason;

    // What the last superframe read: whether every frame coded a signal (a silence frame is noise, which decoders in different states make alike), and whether pulses were
    // concealed with a silence gain that a loss or a failed check left unknown. Only a silence frame writes that gain.
    private bool _codesSignal;
    private bool _isSilenceGainUnknown;
    private bool _isConcealedUnknown;

    public VoiceFrameDecoder(DecodeContext context, VoiceParameters parameters)
    {
        _context = context;
        _p = parameters;
        _k = parameters.LspCount;
        _lsp = new VoiceLsp(_k, parameters.LspQuantizerMode, parameters.LspDefaultMode);
        _history = parameters.MaxPitch + 8;
        _excitation = new float[_history + SuperframeSamples];
        _synthesis = new float[16 + SuperframeSamples];
        _lambda = new double[16];
        _postfilter = parameters.HasPostfilter ? new VoicePostfilter(parameters, _history) : null;
        _span = new TwinSpan(parameters.SampleRate);
        Reset();
    }

    public IReadOnlyList<ChecksumResult> Finish(DecodeEnd end) => [];

    // The state of the start of the stream; the frame counter stays, as the comfort noise of silence frames follows it.
    private void Reset()
    {
        for (int k = 0; k < _k; k++)
        {
            _lambda[k] = Math.PI * (k + 1) / (_k + 1);
        }

        Array.Clear(_excitation);
        Array.Clear(_synthesis);
        Array.Clear(_errors);
        _silenceGain = 0;
        _nextPulse = 0;
        _postfilter?.Reset();
    }

    // A loud disturbance in every memory the next superframe reads (TwinSpan). The line spectral frequencies stay in order.
    private void Disturb(int twin)
    {
        for (int k = 0; k < _k; k++)
        {
            _lambda[k] += 0.3 * Math.PI / (_k + 1) * TwinSpan.Disturbance(twin, k);
        }

        for (int i = 0; i < _history; i++)
        {
            _excitation[i] = (float)(0.1 * TwinSpan.Disturbance(twin, i));
        }

        for (int i = 0; i < 16; i++)
        {
            _synthesis[i] = (float)(0.3 * TwinSpan.Disturbance(twin, i + 1));
        }

        for (int i = 0; i < _errors.Length; i++)
        {
            _errors[i] = (float)TwinSpan.Disturbance(twin, i + 2);
        }

        _silenceGain = (float)(0.1 * TwinSpan.Disturbance(twin, 3));
        _postfilter?.Disturb(twin);
    }

    // A disturbance at the size of a rounding to 16 bits (TwinSpan.Rounds).
    private void Nudge(int twin, int round)
    {
        for (int i = 0; i < _history; i++)
        {
            _excitation[i] += TwinSpan.Step(twin, round, i, 1) / 32768f;
        }

        for (int i = 0; i < 16; i++)
        {
            _synthesis[i] += TwinSpan.Step(twin, round, i, 1) / 32768f;
        }

        _postfilter?.Nudge(twin, round);
    }

    // The twins start from a reset with the disturbance in it.
    private void OpenSpan(WithholdReason reason)
    {
        if (_twins is null)
        {
            _twins = [new(_context, _p), new(_context, _p)];
            _twinOutputs = [_twins[0]._output, _twins[1]._output];
        }

        for (int t = 0; t < TwinSpan.Twins; t++)
        {
            _twins[t].Reset();
            _twins[t].Disturb(t);
        }

        _isSilenceGainUnknown = true;
        _span.Open();
        _spanReason = reason;
    }

    private ref struct Cursor(ReadOnlySpan<int> data)
    {
        private readonly ReadOnlySpan<int> _data = data;
        private int _at;

        public int Next()
        {
            if ((uint)_at >= (uint)_data.Length)
            {
                throw new InvalidDataException("the walk's values end inside a superframe");
            }

            return _data[_at++];
        }
    }

    public int Decode(in CodedFrame frame)
    {
        try
        {
            return DecodeSuperframe(frame);
        }
        catch (InvalidDataException)
        {
            // A superframe the decoder cannot decode is a gap: the next one resets and is withheld.
            _lostBefore++;
            throw;
        }
    }

    private int DecodeSuperframe(in CodedFrame frame)
    {
        SampleBuffers lent = _context.LentBuffers;
        if (!frame.IsWalked || lent.IsEmpty)
        {
            _context.AddFinding(Severity.Info, "decode.frame-too-large", $"The superframe at 0x{frame.Bytes.FileStart:X} holds more values than the host lends buffers for, so it is not decoded.", frame.Node);
            _lostBefore++;
            return 0;
        }

        var cursor = new Cursor(lent.Narrow);
        int lost = cursor.Next();
        bool isBeforeLoss = (lost & VoiceDecodeFeed.IsBeforeLossBit) != 0;
        lost &= ~VoiceDecodeFeed.IsBeforeLossBit;
        if (frame.FollowsGap || _lostBefore > 0)
        {
            Reset();
            _frameCounter = (_frameCounter + (3 * (lost + _lostBefore))) % 65535;
            _unwrittenLeft = (int)Math.Ceiling(0.65 * _p.SampleRate / SuperframeSamples);
            OpenSpan(WithholdReason.AfterGap);
        }

        _lostBefore = 0;
        _context.CancellationToken.ThrowIfCancellationRequested();
        _context.AddWork(Charge());
        Cursor trial = cursor;
        int frameCounter = _frameCounter;
        int samples = Reconstruct(ref cursor);

        // The samples at the superframe's start that are not to be measured.
        int unmeasured = 0;
        if (_span.IsOpen)
        {
            _context.AddTrialWork(TwinSpan.Twins * Charge());
            for (int t = 0; t < TwinSpan.Twins; t++)
            {
                Cursor values = trial;
                _twins![t]._frameCounter = frameCounter;
                _twins[t].Reconstruct(ref values);
            }

            unmeasured = _span.Compare(0, samples, _codesSignal, mayEnd: true, _output, _twinOutputs!, 0, 1, 1.0 / 32768);
            if (_span.TakeRound(out int round))
            {
                for (int t = 0; t < TwinSpan.Twins; t++)
                {
                    _twins![t].Nudge(t, round);
                }
            }
        }

        // Also in the superframe in which the trial decoders agree: their agreement says nothing of pulses concealed with a gain that is still unknown.
        if (!_span.IsOpen && _isConcealedUnknown)
        {
            unmeasured = samples;
            OpenSpan(_spanReason);
        }

        // The output is declared before a span is withheld: a stream whose every superframe is withheld has no other call, and its spans would reach no measurer.
        _sink ??= _context.DeclareOutput(new PcmFormat(_p.SampleRate, 1, 32, SampleFormat.Float32) { ChannelLayout = ChannelLayouts.Mono });
        bool isUnwritten = _unwrittenLeft > 0 || isBeforeLoss;
        _unwrittenLeft = Math.Max(_unwrittenLeft - 1, 0);
        if (isUnwritten)
        {
            _context.Withhold(frame.FirstSample, samples, WithholdReason.AfterGap);
        }
        else if (samples > 0)
        {
            if (unmeasured > 0)
            {
                _context.WithholdFromMeasurements(frame.FirstSample, unmeasured, _spanReason);
            }

            _sink.Write(new PcmBlock(frame.FirstSample, samples, 1, samples, _output.AsSpan(0, samples)));
        }

        if (frame.FailsChecksum)
        {
            // The written decode keeps its state (docs/design/damaged-units.md), and the twins start.
            OpenSpan(WithholdReason.ChecksumFailed);
        }

        return isUnwritten ? 0 : samples;
    }

    // One superframe from its record into the output, and the state carried to the next. Returns its samples.
    private int Reconstruct(ref Cursor cursor)
    {
        Flush();
        _codesSignal = true;
        _isConcealedUnknown = false;
        int samples = cursor.Next();
        bool isResidual = cursor.Next() != 0;
        if ((uint)samples > SuperframeSamples)
        {
            throw new InvalidDataException("a superframe states more than 480 samples");
        }

        int stages = _k == 16 ? 5 : 4;
        double[] first = _ends[0];
        double[] second = _ends[1];
        double[] third = _ends[2];
        if (isResidual)
        {
            for (int j = 0; j < stages; j++)
            {
                _stages[j] = cursor.Next();
            }

            int index = cursor.Next();
            for (int j = 0; j < 3; j++)
            {
                _residualStages[j] = cursor.Next();
            }

            _lsp.FromResidual(_stages.AsSpan(0, stages), index, _residualStages.AsSpan(0, 3), _lambda, first, second, third);
        }

        double[] start = _lambda;
        for (int f = 0; f < 3; f++)
        {
            double[] end = _ends[f];
            if (!isResidual)
            {
                for (int j = 0; j < stages; j++)
                {
                    _frameStages[f][j] = cursor.Next();
                }

                _lsp.FromIndependent(_frameStages[f].AsSpan(0, stages), end);
            }

            DecodeFrame(f, ref cursor, start, end);
            start = end;
        }

        for (int k = 0; k < _k; k++)
        {
            _lambda[k] = _ends[2][k];
        }

        Commit();
        return samples;
    }

    // The work of the superframe before it is done (docs/design/wma-voice-decoding.md, "Cost per sample"): the output, the LSPs, and an excitation, synthesis and postfilter for each
    // sample; the denoise filter is charged for every frame that is not silence, so the superframe is charged as if none were silence, which is the larger.
    private long Charge()
    {
        long perSample = DecodeWork.ForSample(4) + 20 + _k;
        if (_p.HasPostfilter)
        {
            perSample += (2 * _k) + 2 + 9 + DenoiseUnits + (_p.DcLevel > 8 ? 5 : 0);
        }

        return (perSample * SuperframeSamples) + 600;
    }

    // Flushes the recursive states below 1e-30 at the start of each superframe.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Flush()
    {
        FlushSpan(_excitation.AsSpan(0, _history));
        FlushSpan(_synthesis.AsSpan(0, 16));
        _postfilter?.Flush();
    }

    private static void FlushSpan(Span<float> values)
    {
        for (int i = 0; i < values.Length; i++)
        {
            if (Math.Abs(values[i]) < 1e-30f)
            {
                values[i] = 0;
            }
        }
    }

    // After a superframe: the histories keep the last samples.
    private void Commit()
    {
        Array.Copy(_excitation, SuperframeSamples, _excitation, 0, _history);
        Array.Copy(_synthesis, SuperframeSamples, _synthesis, 0, 16);
        _postfilter?.Commit();
    }

    // One frame: its fields from the record, each block's excitation and synthesis, then the postfilter.
    private void DecodeFrame(int f, ref Cursor c, double[] start, double[] end)
    {
        int type = c.Next();
        byte[] descriptor = VoiceTables.FrameDescriptors[type];
        int blocks = descriptor[0];
        int adaptive = descriptor[2];
        int fixedKind = descriptor[3];
        int pairs = descriptor[4];
        int blockSize = FrameSamples / blocks;
        int frameStart = f * FrameSamples;
        int pitch = 0;
        int last = 0;
        if (adaptive == 1)
        {
            pitch = c.Next();
            last = c.Next();
        }

        int firstPitch = 0;
        if (fixedKind == 0)
        {
            int index = c.Next();
            _silenceGain = VoiceDecodingTables.GainSilence[index];
            _isSilenceGainUnknown = false;
            _codesSignal = false;
            Silence(frameStart, 0);
            SynthesizeAll(start, end, frameStart, blocks);
        }
        else if (fixedKind == 2)
        {
            int window = c.Next();
            int p0 = BlockPitch(pitch, last, 2, 0);
            int p1 = BlockPitch(pitch, last, 2, 1);
            firstPitch = p0;
            WindowPulses(ref c, window, pitch, last, p0, p1, frameStart);
            SynthesizeAll(start, end, frameStart, blocks);
        }
        else
        {
            for (int b = 0; b < blocks; b++)
            {
                int blockStart = frameStart + (b * blockSize);
                int integer = 0;
                int quarter = 0;
                if (adaptive == 2)
                {
                    int v = c.Next();
                    quarter = QuarterPitch(v);
                    integer = quarter >> 2;
                }
                else if (adaptive == 1)
                {
                    integer = BlockPitch(pitch, last, blocks, b);
                }

                if (b == 0)
                {
                    firstPitch = integer;
                }

                if (fixedKind == 1)
                {
                    int startAt = c.Next();
                    int gain = c.Next();
                    float g = VoiceDecodingTables.GainUniversal[gain];
                    for (int i = 0; i < blockSize; i++)
                    {
                        _excitation[_history + blockStart + i] = VoiceDecodingTables.StandardCodebook[startAt + i] * g;
                    }

                    Array.Clear(_errors);
                }
                else
                {
                    int[] signs = _signs;
                    int[] first = _firsts;
                    int[] second = _seconds;
                    for (int m = 0; m < 5; m++)
                    {
                        signs[m] = c.Next();
                        first[m] = c.Next();
                        second[m] = m < pairs ? c.Next() : 0;
                    }

                    int gainIndex = c.Next();
                    Array.Clear(_fixed, 0, blockSize);
                    for (int m = 0; m < 5; m++)
                    {
                        float sign = signs[m] != 0 ? 1f : -1f;
                        _fixed[(5 * first[m]) + m] += sign;
                        if (m < pairs)
                        {
                            _fixed[(5 * second[m]) + m] += first[m] < second[m] ? -sign : sign;
                        }
                    }

                    Adaptive(adaptive, f, frameStart, blockStart, blockSize, integer, quarter, pitch, last);
                    Mix(gainIndex, blocks, blockStart, blockSize);
                }

                SynthesizeBlock(start, end, b, blocks, blockStart);
            }
        }

        if (_postfilter is not null)
        {
            _postfilter.Frame(_lsp, start, end, _synthesis, _output, frameStart, type, descriptor, firstPitch);
        }
        else
        {
            for (int i = 0; i < FrameSamples; i++)
            {
                _output[frameStart + i] = _synthesis[16 + frameStart + i];
            }
        }

        _frameCounter = (_frameCounter + 1) % 65535;
    }

    // The integer pitch of block n of a frame with a pitch per frame: floor(((2n + 1) c + (2B - 2n - 1) L + B) / (2B)).
    private static int BlockPitch(int pitch, int last, int blocks, int n) => (((2 * n) + 1) * pitch + (((2 * blocks) - (2 * n) - 1) * last) + blocks) / (2 * blocks);

    // The block pitch in quarter samples from its coded value.
    private int QuarterPitch(int v)
    {
        int a0 = _p.MinPitch;
        int a1 = _p.Anchor1;
        int a2 = _p.Anchor2;
        int a3 = _p.MaxPitch - 1;
        int s1 = 4 * (a1 - a0);
        int s2 = 2 * (a2 - a1);
        int s3 = a3 - a2 + 1;
        if (v < s1)
        {
            return (4 * a0) + v;
        }

        v -= s1;
        if (v < s2)
        {
            return (4 * a1) + (2 * v);
        }

        v -= s2;
        return v < s3 ? 4 * (a2 + v) : 4 * a3;
    }

    // Silence: the codebook from the frame counter's start times the frame's gain.
    private void Silence(int frameStart, int b)
    {
        int r = Start(_frameCounter, b, 160);
        for (int i = 0; i < FrameSamples; i++)
        {
            _excitation[_history + frameStart + i] = VoiceDecodingTables.StandardCodebook[r + i] * _silenceGain;
        }

        Array.Clear(_errors);
    }

    // rho(f, b, n): the start of a block's comfort noise in the codebook.
    private static int Start(int f, int b, int n)
    {
        long x = (1877L * b) + f;
        if (x >= 65535)
        {
            x -= 65535;
        }

        long y = x % 9;
        long z = ((49995 * x) / ((5 * y) + 6)) % 65536;
        return (int)(z % (1000 - n));
    }

    // The adaptive codebook vector of the block into the excitation, in place.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Adaptive(int kind, int f, int frameStart, int blockStart, int size, int integer, int quarter, int framePitch, int last)
    {
        float[] e = _excitation;
        int h = _history;
        if (kind == 2)
        {
            int t = integer;
            int phase = quarter & 3;
            for (int i = 0; i < size; i++)
            {
                int at = h + blockStart + i;
                if (phase == 0)
                {
                    e[at] = e[at - t];
                    continue;
                }

                float sum = 0;
                for (int k = 0; k < 8; k++)
                {
                    sum += e[at - t + k] * VoiceDecodingTables.Interpolation2[(4 * k) + phase];
                    sum += e[at - t - k - 1] * VoiceDecodingTables.Interpolation2[(4 * (k + 1)) - phase];
                }

                e[at] = sum;
            }

            return;
        }

        // A pitch per frame: runs of one integer pitch and phase.
        int delta = (int)((long)((framePitch - last) * 65536) / FrameSamples);
        int a = blockStart - frameStart;
        int end = a + size;
        while (a < end)
        {
            long pitchAt = ((long)last * 65536) + ((long)delta * a);
            int t = (int)((pitchAt + 28671) >> 16);
            long interpolation = (8 * (((long)t * 65536) - pitchAt)) + 360448;
            int phase = (int)(interpolation >> 16);
            int length = end - a;
            if (delta != 0)
            {
                long n = delta > 0 ? (interpolation >> 16) << 16 : ((interpolation + 65536) >> 16) << 16;
                long run = (interpolation - n) / delta / 8;
                length = (int)Math.Clamp(run, 1, end - a);
            }

            phase = Math.Clamp(phase, 1, 8);
            for (int i = 0; i < length; i++)
            {
                int at = h + frameStart + a + i;
                float sum = 0;
                for (int k = 0; k < 9; k++)
                {
                    sum += e[at - t + k] * VoiceDecodingTables.Interpolation1[(17 * k) + phase];
                    sum += e[at - t - k - 1] * VoiceDecodingTables.Interpolation1[(17 * (k + 1)) - phase];
                }

                e[at] = sum;
            }

            a += length;
        }
    }

    // The block's gains from its index and the prediction errors, and the excitation: g_a v + g_f u.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Mix(int index, int blocks, int blockStart, int size)
    {
        float sum = _errors[0] * PredictionWeights[0];
        for (int m = 1; m < 6; m++)
        {
            sum += _errors[m] * PredictionWeights[m];
        }

        float gainFixed = (float)DetMath.Exp((float)((sum - 5.2409161640f) + VoiceDecodingTables.GainFixedLog[index]));
        float gainAdaptive = VoiceDecodingTables.GainAdaptive[index];
        int shift = 8 / blocks;
        for (int m = 5; m >= shift; m--)
        {
            _errors[m] = _errors[m - shift];
        }

        float value = Math.Clamp(VoiceDecodingTables.GainFixedLog[index], -2.9957322736f, 1.6094379124f);
        for (int m = 0; m < shift; m++)
        {
            _errors[m] = value;
        }

        for (int i = 0; i < size; i++)
        {
            int at = _history + blockStart + i;
            float adaptive = gainAdaptive * _excitation[at];
            float fixedPart = gainFixed * _fixed[i];
            _excitation[at] = adaptive + fixedPart;
        }
    }

    // The pitch-adaptive window pulses of a type 2 frame (two blocks of 80).
    private void WindowPulses(ref Cursor c, int window, int framePitch, int last, int p0, int p1, int frameStart)
    {
        int spread = Math.Min(p0, p1) > 32 ? 24 : 16;
        int table = VoiceTables.StartOffsets[window];
        int o = table;
        while (o < 0)
        {
            o += p0;
        }

        int n0 = (p0 - 1 + 80 - o) / p0;
        int f0 = o - (spread / 2);
        int next = o + (n0 * p0);
        int n1 = (p1 - 1 + 160 - next) / p1;
        int f1 = next - ((160 + spread) / 2);
        if (table < 80)
        {
            while (f1 - p1 + spread > 0)
            {
                f1 -= p1;
            }

            if (table < 0)
            {
                while (f0 - p0 + spread > 0)
                {
                    f0 -= p0;
                }
            }
        }

        for (int b = 0; b < 2; b++)
        {
            int set = c.Next();
            int pulseIndex = c.Next();
            int signBit = c.Next();
            int gainIndex = c.Next();
            int p = b == 0 ? p0 : p1;
            int n = b == 0 ? n0 : n1;
            int fb = b == 0 ? f0 : f1;
            int blockStart = frameStart + (b * 80);
            Array.Clear(_fixed, 0, 80);

            // The first pulse set.
            if (n > 0)
            {
                int count = spread == 24 ? 3 : 4;
                int positionBits = spread == 24 ? 3 : 2;
                int w = set;
                for (int m = count - 1; m >= 0; m--)
                {
                    int group = w & ((1 << (positionBits + 1)) - 1);
                    w >>= positionBits + 1;
                    int position = ((group & ((1 << positionBits) - 1)) * count) + m + fb;
                    bool negative = (group >> positionBits) != 0;
                    while (position < 0)
                    {
                        position += p;
                    }

                    if (position < 80)
                    {
                        AddPulse(position, negative ? -1f : 1f, p, repeats: true);
                    }
                }
            }
            else
            {
                int t = (set & 511) / 2;
                int step;
                int j;
                if (t < 79)
                {
                    step = 1;
                    j = t + 1;
                }
                else if (t < 156)
                {
                    step = 3;
                    j = t - 76;
                }
                else if (t < 231)
                {
                    step = 5;
                    j = t - 151;
                }
                else
                {
                    step = 7;
                    j = t - 224;
                }

                float sigma = (set & 512) != 0 ? -1f : 1f;
                AddPulse(j - step, sigma, p, repeats: false);
                AddPulse(j, (set & 1) != 0 ? -sigma : sigma, p, repeats: false);
            }

            // The second pulse.
            bool isConcealed = false;
            int start = fb;
            int range;
            if (n > 0)
            {
                while (start + spread < 1)
                {
                    start += p;
                }
            }

            if (n0 > 0)
            {
                range = b == 0 ? 32 : 8;
                if (b == 1 && n1 > 0)
                {
                    start = _nextPulse;
                }
            }
            else
            {
                range = 16;
            }

            Array.Fill(_isFree, true);
            if (n > 0)
            {
                for (int x = start; x < 80; x += p)
                {
                    for (int q = 0; q < spread; q++)
                    {
                        int position = x + q;
                        if (position >= 0 && position < 80)
                        {
                            _isFree[position] = false;
                        }
                    }
                }
            }

            int search = n > 0 ? start - (range / 2) : 0;
            int taken = 0;
            int pulse = -1;
            while (true)
            {
                int x = search++;
                while (x < 0)
                {
                    x += p;
                }

                if (x >= 80)
                {
                    x = Array.IndexOf(_isFree, true);
                    if (x < 0)
                    {
                        isConcealed = true;
                        break;
                    }
                }

                if (_isFree[x])
                {
                    _isFree[x] = false;
                    if (taken++ == pulseIndex)
                    {
                        pulse = x;
                        break;
                    }
                }

                if (search > 400)
                {
                    isConcealed = true;
                    break;
                }
            }

            if (isConcealed)
            {
                _isConcealedUnknown |= _isSilenceGainUnknown;
                int r = Start(_frameCounter, b, 80);
                for (int i = 0; i < 80; i++)
                {
                    _excitation[_history + blockStart + i] = VoiceDecodingTables.StandardCodebook[r + i] * _silenceGain;
                }

                continue;
            }

            AddPulse(pulse, signBit != 0 ? -1f : 1f, p, repeats: true);
            int remainder = (80 - pulse) % p;
            _nextPulse = remainder == 0 ? 0 : p - remainder;
            Adaptive(1, 0, frameStart, blockStart, 80, 0, 0, framePitch, last);
            Mix(gainIndex, 2, blockStart, 80);
        }
    }

    // A pulse of the fixed vector, repeated at multiples of the pitch below the block's end where it repeats.
    private void AddPulse(int position, float sign, int pitch, bool repeats)
    {
        if (position < 0 || position >= 80)
        {
            return;
        }

        _fixed[position] += sign;
        if (repeats && pitch > 0)
        {
            for (int x = position + pitch; x < 80; x += pitch)
            {
                _fixed[x] += sign;
            }
        }
    }

    // The synthesis of the frame's blocks from the excitation, the filter of each block from the interpolated LSPs.
    private void SynthesizeAll(double[] start, double[] end, int frameStart, int blocks)
    {
        int blockSize = FrameSamples / blocks;
        for (int b = 0; b < blocks; b++)
        {
            SynthesizeBlock(start, end, b, blocks, frameStart + (b * blockSize));
        }
    }

    // The synthesis of one block: s(i) = e(i) - sum a(k-1) s(i-k) with the filter of the block's interpolated LSPs.
    private void SynthesizeBlock(double[] start, double[] end, int block, int blocks, int at)
    {
        for (int k = 0; k < _k; k++)
        {
            _omega[k] = start[k] + (((block + 0.5) / blocks) * (end[k] - start[k]));
        }

        _lsp.Coefficients(_omega, _coefficients);
        Filter(at, FrameSamples / blocks);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Filter(int at, int size)
    {
        float[] s = _synthesis;
        float[] e = _excitation;
        float[] a = _coefficients;
        int k = _k;
        for (int i = 0; i < size; i++)
        {
            int n = 16 + at + i;
            float sum = 0;
            for (int j = 1; j <= k; j++)
            {
                sum += a[j - 1] * s[n - j];
            }

            s[n] = e[_history + at + i] - sum;
        }
    }
}
