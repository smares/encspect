using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using Encspect.Core;
using Encspect.Formats.MpegAudio.PlusV;

namespace Encspect.Formats.MpegAudio.Decoding;

internal sealed class PlusVFrameDecoder : IFrameDecoder
{
    // The work units (docs/design/mp3v.md, "Determinism, work and memory"): per core sample and channel the core's; per output sample and channel the upsampler's and the
    // write's; per output sample and noise band in use (once for both channels); per output sample, channel and active sine.
    internal const long CoreUnits = FrameDecoder.Layer3StageUnits;
    internal const long UpsampleUnits = 48;
    internal const long BandUnits = 20;
    internal const long SineUnits = 4;

    private const int OutputSamples = 1152;
    private const int HalfSamples = PlusVSynthesis.FrameSamples;

    private readonly DecodeContext _context;
    private readonly FrameDecoder _core;
    private readonly MpegHeader _stream;
    private readonly PlusVPlan _plan;
    private readonly PlusVSynthesis _synthesis;
    private readonly int _channels;
    private readonly bool _isHalfRate;
    private readonly int _outputRate;
    // The inputs of the upsampler per channel, each with its history before the frame's samples: the core at its own rate and the high band at half the output rate.
    private readonly double[][] _low;
    private readonly double[][] _high;
    private readonly float[] _planar;
    private IPcmSink? _sink;
    // The frames after lost ones that are decoded but not written, whose output depends on the core's state before the loss.
    private int _skip;
    // The frames after one whose core CRC-16 failed that depend on its state.
    private int _failed;
    // The same spans counted over two-channel frames, for the second channel's core state, which mono frames leave as it was (as the MPEG decoder counts them).
    private int _skipSecond;
    private int _failedSecond;
    private WithholdReason _failedReason;
    // Why the frame before was left out for the second channel's state: the upsampler still holds that channel's samples of it.
    private WithholdReason? _secondTail;
    private bool _wasSilent;
    // Whether lost data or data that cannot be read leave the levels of the wait unknown, and whether the frame before ended such a wait: its levels start from them.
    private bool _isLevelsUnknown;
    private bool _followsUnknownLevels;
    // Whether the frame before had noise bands, whose filters still run for this one as the levels fall.
    private bool _hadNoise;
    private bool _isShort;

    public PlusVFrameDecoder(DecodeContext context, MpegHeader stream, int channels, PlusVPlan plan, Action<long, double[][]>? noise)
    {
        _context = context;
        _stream = stream;
        _plan = plan;
        _channels = channels;
        _isHalfRate = !stream.IsMpeg1;
        _outputRate = _isHalfRate ? stream.SampleRate * 2 : stream.SampleRate;
        _core = new FrameDecoder(context, stream, channels, null);
        _synthesis = new PlusVSynthesis(channels, noise);
        int coreSamples = _isHalfRate ? HalfSamples : OutputSamples;
        _low = [new double[PlusVKernels.Delay + coreSamples], new double[PlusVKernels.Delay + coreSamples]];
        _high = [new double[PlusVKernels.Delay + HalfSamples], new double[PlusVKernels.Delay + HalfSamples]];
        _planar = new float[channels * OutputSamples];
    }

    // The frames after lost ones that are not written: the core's 1,056 samples that depend on them are 2,112 of a half-rate stream's output, with the upsampler's 126 within
    // two frames; a full-rate stream's within one.
    private int SkippedFrames => _isHalfRate ? 2 : 1;

    public bool ForComparison { get; init; }

    public IReadOnlyList<ChecksumResult> Finish(DecodeEnd end) => [];

    public int Decode(in CodedFrame frame)
    {
        _context.CancellationToken.ThrowIfCancellationRequested();
        var header = new MpegHeader(BinaryPrimitives.ReadUInt32BigEndian(frame.Bytes.Span));
        int coreSamples = _isHalfRate ? HalfSamples : OutputSamples;
        int record = _plan.Current;
        PlusVRecord data = record >= 0 && record < _plan.Scan.Records.Count ? _plan.Scan.Records[record] : new PlusVRecord { Reason = PlusVReason.NoData };
        Span<PlusVSynthesis.Target> blocks = stackalloc PlusVSynthesis.Target[3];
        int count = ReadBlocks(data, blocks);
        Charge(header, coreSamples, blocks[..count]);

        if (!_core.DecodeCore(frame, out _))
        {
            _context.Withhold(frame.FirstSample, OutputSamples, WithholdReason.MainDataUnavailable);
            Lose();
            return 0;
        }

        // Also before the first frame that decodes: a lost first frame is a loss like any other.
        if (frame.FollowsGap)
        {
            Lose();
        }

        Synthesize(blocks[..count], frame.FirstSample);
        Upsample(coreSamples);

        bool isSilent = count == 0;
        // The mixed frame that ends a wait starts its first block at 0 instead of at the values the stream had.
        bool isRising = !isSilent && _wasSilent;
        _wasSilent = isSilent;
        _isLevelsUnknown |= data.Reason == PlusVReason.DataInvalid;
        // docs/design/measured-bound.md: the frame after the one that ends such a wait is left out as well, since its values start from that one's.
        isRising |= !isSilent && _followsUnknownLevels;
        _followsUnknownLevels = !isSilent && isRising && _isLevelsUnknown && !_followsUnknownLevels;
        _isLevelsUnknown &= isSilent;
        bool isTwoChannel = !header.IsMono;
        if (frame.Doubt is { } doubt)
        {
            _failedReason = doubt;
            _failed = SkippedFrames + 1;
            _failedSecond = _failed;
        }

        bool isFailedSecond = isTwoChannel && Step(ref _failedSecond);
        bool isFailed = Step(ref _failed) | isFailedSecond;
        bool isSkippedSecond = isTwoChannel && Step(ref _skipSecond);
        // The first output samples after a frame that was left out for the second channel are filtered from its samples. That frame's end is right where its span is over; where
        // it is not, only a mono frame is written next without being left out itself.
        WithholdReason? tail = _secondTail;
        _secondTail = isSkippedSecond && _skipSecond > 0 ? WithholdReason.AfterGap : isFailedSecond && _failedSecond > 0 ? _failedReason : null;
        if (Step(ref _skip) | isSkippedSecond)
        {
            _context.Withhold(frame.FirstSample, OutputSamples, WithholdReason.AfterGap);
            return 0;
        }

        // Delayed output of a frame that was not written is not written either.
        int skipped = tail == WithholdReason.AfterGap ? PlusVKernels.FilterTail : 0;
        if (skipped > 0)
        {
            _context.Withhold(frame.FirstSample, skipped, WithholdReason.AfterGap);
            for (int c = 0; c < _channels; c++)
            {
                _planar.AsSpan((c * OutputSamples) + skipped, OutputSamples - skipped).CopyTo(_planar.AsSpan(c * OutputSamples));
            }
        }

        long first = frame.FirstSample + skipped;
        int samples = OutputSamples - skipped;
        // A failed checksum or a damaged frame comes first, so that the output it spoils is counted with its reason.
        if (isFailed)
        {
            _context.WithholdFromMeasurements(first, samples, _failedReason);
        }
        else
        {
            if (tail is WithholdReason.ChecksumFailed or WithholdReason.DamagedFrame)
            {
                _context.WithholdFromMeasurements(first, PlusVKernels.FilterTail, tail.Value);
            }

            if (isSilent || isRising)
            {
                _context.WithholdFromMeasurements(first, samples, data.Reason == PlusVReason.OtherExtension ? WithholdReason.OtherExtension : WithholdReason.NoFatBlock);
            }
        }

        _sink ??= _context.DeclareOutput(new PcmFormat(_outputRate, _channels, 32, SampleFormat.Float32)
        {
            ChannelLayout = _channels == 1 ? ChannelLayouts.Mono : _stream.ChannelModeBits == 2 ? ChannelLayouts.Discrete(2) : ChannelLayouts.Stereo,
        });
        _sink.Write(new PcmBlock(first, samples, _channels, OutputSamples, _planar));
        return samples;
    }

    // The targets of the frame's blocks, as many as were read whole; none where the frame is off.
    private int ReadBlocks(in PlusVRecord record, Span<PlusVSynthesis.Target> blocks)
    {
        if (!record.IsDecoded || !record.HasData)
        {
            return 0;
        }

        ReadOnlySpan<byte> stored = _plan.Store.Span(record.Data, PlusVState.SnapshotBytes + record.DataLength);
        PlusVState state = PlusVState.Read(stored[..PlusVState.SnapshotBytes]);
        ReadOnlySpan<byte> bytes = stored[PlusVState.SnapshotBytes..];
        int at = 0;
        int count = 0;
        for (int b = 0; b < record.Blocks && count < blocks.Length; b++)
        {
            bool isFat = b == 0 && (record.Flags & PlusVFlags.Fat) != 0;
            if (PlusVSyntax.Read(bytes, bytes.Length, at, ref state, isFat, out PlusVBlock block) != PlusVFault.None)
            {
                break;
            }

            at += block.Length;
            PlusVState values = state;
            if (values.Channels < _channels)
            {
                // Mono data where the stream's channel mode changes: both output channels get the one channel's high band, as they get its core.
                for (int i = 0; i < 4; i++)
                {
                    values.Sine[4 + i] = values.Sine[i];
                }

                for (int i = 0; i < 7; i++)
                {
                    values.Noise[7 + i] = values.Noise[i];
                }
            }

            blocks[count++] = new PlusVSynthesis.Target
            {
                IsTransition = block.IsTransition,
                TransitionQuarter = block.TransitionQuarter,
                Sines = block.Sines,
                State = values,
                // Two-channel data where a one-channel stream turns stereo: the high band is averaged, as the core is.
                IsDownmixed = values.Channels > _channels,
            };
        }

        return count;
    }

    private void Charge(MpegHeader header, int coreSamples, ReadOnlySpan<PlusVSynthesis.Target> blocks)
    {
        bool hasNoise = false;
        int sines = 0;
        foreach (PlusVSynthesis.Target block in blocks)
        {
            hasNoise |= block.State.Bands > 0;
            sines = Math.Max(sines, BitOperations.PopCount((uint)block.Sines));
        }

        // The noise filters run for all seven bands over a whole block's source, whatever the number in use.
        int bands = hasNoise || _hadNoise ? PlusVKernels.NoiseBands : 0;
        _hadNoise = hasNoise;
        _context.AddWork((CoreUnits * coreSamples * (header.IsMono ? 1 : 2))
            + ((UpsampleUnits + DecodeWork.ForSample(4) + (SineUnits * sines)) * OutputSamples * _channels)
            + (BandUnits * bands * OutputSamples));
    }

    private static bool Step(ref int left)
    {
        if (left == 0)
        {
            return false;
        }

        left--;
        return true;
    }

    private void Lose()
    {
        _skip = SkippedFrames;
        _skipSecond = SkippedFrames;
        _secondTail = null;
        _wasSilent = false;
        _isLevelsUnknown = true;
        _followsUnknownLevels = false;
        _synthesis.Reset();
    }

    // Fills the frame's part of the high band: its blocks, and silence in the block length of the frame before for those it lacks.
    private void Synthesize(ReadOnlySpan<PlusVSynthesis.Target> blocks, long firstSample)
    {
        if (blocks.Length > 0)
        {
            _isShort = blocks[0].State.IsShort != 0;
        }

        int samples = _isShort ? 192 : 288;
        Span<double[]> into = [_high[0], _high[1]];
        for (int b = 0; b * samples < HalfSamples; b++)
        {
            var target = b < blocks.Length ? blocks[b] : new PlusVSynthesis.Target { IsSilent = true };
            if (ForComparison)
            {
                _synthesis.ResetPhases();
            }

            _synthesis.Render(target, samples, (firstSample / 2) + (b * samples), _high, PlusVKernels.Delay + (b * samples));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Upsample(int coreSamples)
    {
        float[] core = _core.Planar;
        for (int c = 0; c < _channels; c++)
        {
            double[] low = _low[c];
            double[] high = _high[c];
            for (int n = 0; n < coreSamples; n++)
            {
                low[PlusVKernels.Delay + n] = core[(c * FrameDecoder.PlanarStride) + n];
            }

            Span<float> output = _planar.AsSpan(c * OutputSamples, OutputSamples);
            if (_isHalfRate)
            {
                PlusVKernels.Upsample(low, high, HalfSamples, output);
            }
            else
            {
                PlusVKernels.AddHigh(low, high, HalfSamples, output);
            }

            low.AsSpan(coreSamples, PlusVKernels.Delay).CopyTo(low);
            high.AsSpan(HalfSamples, PlusVKernels.Delay).CopyTo(high);
        }
    }
}
