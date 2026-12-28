using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Encspect.Core;

namespace Encspect.Formats.MpegAudio.Decoding;

// The decoder of the multilingual channels of the MPEG-2 multichannel extension (ISO/IEC 13818-3 2.5.1.18, 2.5.3): each is a mono Layer II channel, requantized and put
// through the polyphase filter bank at the stream's sample rate or half of it. The parser reads the allocation, scalefactors and sample codes (MultilingualData) and hands
// them over with each frame.
public sealed class MultilingualDecoder : IDecoder
{
    public string Id => MpegAudioParser.MultilingualCodecId;

    public bool DeclaresChecksums => false;

    public long WorkPerInputByte => 6144;

    public IFrameDecoder Open(DecodeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Setup.Shared is not MultilingualPlan plan || context.Setup.Configuration is not { } configuration || configuration.Length < 4)
        {
            throw new InvalidDataException("The stream gives no frame header and no description of its multilingual channels");
        }

        var header = new MpegHeader(BinaryPrimitives.ReadUInt32BigEndian(configuration.Span));
        if (!header.IsValid)
        {
            throw new InvalidDataException("The stream's first frame header is not valid");
        }

        return new Frames(context, plan, header.SampleRate / (plan.IsHalfRate ? 2 : 1));
    }

    private sealed class Frames(DecodeContext context, MultilingualPlan plan, int sampleRate) : IFrameDecoder
    {
        // The synthesis window's span after a gap or a lost frame, as in Layer II.
        private const int WithheldAfterGap = FrameDecoder.Layer12WithheldAfterGap;
        private const int Stride = 1152;

        private readonly float[][] _histories = [.. Enumerable.Range(0, (plan.Channels + 1) / 2).Select(_ => new float[Polyphase.HistoryLength])];
        private readonly float[] _lins = new float[Polyphase.ScratchLength];
        private readonly float[] _lines = new float[2 * 576];
        private readonly float[] _pair = new float[2 * 576];
        private readonly float[] _planar = new float[plan.Channels * Stride];
        private bool _isLost;
        private int _withheldLeft;
        private int _dependentLeft;
        private WithholdReason _dependentReason;
        private IPcmSink? _sink;

        public int Decode(in CodedFrame frame)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            if (frame.FollowsGap)
            {
                Reset();
                _isLost = true;
            }

            SampleBuffers lent = context.LentBuffers;
            MultilingualData data = plan.Take(frame.FirstSample) ?? throw new InvalidDataException("The frame's multilingual data were not read");
            if (lent.IsEmpty || lent.Channels < plan.Channels || lent.Stride < Stride)
            {
                throw new InvalidDataException("The frame was not walked into the lent buffers");
            }

            int samples = data.Samples;
            context.AddWork(checked((DecodeWork.ForSample(4) + FrameDecoder.Layer12StageUnits) * samples * plan.Channels));
            if (_isLost)
            {
                _withheldLeft = WithheldAfterGap;
                _isLost = false;
            }

            Synthesize(data, lent.Narrow, lent.Stride);
            int written = Write(frame, samples);
            if (frame.Doubt is { } doubt)
            {
                _dependentReason = doubt;
                _dependentLeft = WithheldAfterGap;
            }

            return written;
        }

        public IReadOnlyList<ChecksumResult> Finish(DecodeEnd end) => [];

        private void Reset()
        {
            foreach (float[] history in _histories)
            {
                Array.Clear(history);
            }

            _withheldLeft = 0;
            _dependentLeft = 0;
        }

        // Requantizes each channel's codes and runs the filter bank, in pairs that share a call and a history: three parts of 12 time slots at the full rate, one of 18 at
        // half rate.
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private void Synthesize(MultilingualData data, ReadOnlySpan<int> codes, int stride)
        {
            int calls = data.IsHalfRate ? 1 : 3;
            int slots = data.IsHalfRate ? 18 : 12;
            int groups = slots / 3;
            int subbands = Layer2AudioData.SubbandCount(data.Table);
            for (int pair = 0; pair < _histories.Length; pair++)
            {
                int channels = Math.Min(2, plan.Channels - (2 * pair));
                for (int call = 0; call < calls; call++)
                {
                    Array.Clear(_lines);
                    for (int i = 0; i < channels; i++)
                    {
                        int ch = (2 * pair) + i;
                        ReadOnlySpan<int> plane = codes.Slice(ch * stride, stride);
                        for (int sb = 0; sb < subbands; sb++)
                        {
                            int index = data.Allocation(ch, sb);
                            if (index == 0)
                            {
                                continue;
                            }

                            int quantizer = Layer2Multichannel.Quantizer(Layer2AudioData.Levels(data.Table, sb)[index]);
                            for (int gr = 0; gr < groups; gr++)
                            {
                                // The scalefactors change with each third of the frame.
                                int group = (call * groups) + gr;
                                int part = data.IsHalfRate ? group / 2 : group / 4;
                                int factor = data.Scalefactor[ch, sb, part];
                                float scale = factor == 0 ? 0 : Layer12Dequantizer.Scale(quantizer, factor - 1);
                                for (int k = 0; k < 3; k++)
                                {
                                    _lines[(576 * i) + (sb * 18) + (gr * 3) + k] = (float)plane[(((group * 32) + sb) * 3) + k] * scale;
                                }
                            }
                        }
                    }

                    Polyphase.Granule(_histories[pair], _lines, slots, channels, _pair, _lins);
                    for (int i = 0; i < channels; i++)
                    {
                        Span<float> destination = _planar.AsSpan((((2 * pair) + i) * Stride) + (call * slots * 32), slots * 32);
                        for (int t = 0; t < destination.Length; t++)
                        {
                            destination[t] = _pair[(t * channels) + i];
                        }
                    }
                }
            }
        }

        // Writes the frame's samples to the sink, leaving out the span after a gap.
        private int Write(in CodedFrame frame, int samples)
        {
            int withheld = Math.Min(_withheldLeft, samples);
            _withheldLeft -= withheld;
            if (withheld > 0)
            {
                context.Withhold(frame.FirstSample, withheld, WithholdReason.AfterGap);
            }

            int dependent = Math.Min(_dependentLeft, samples);
            _dependentLeft -= dependent;
            int count = samples - withheld;
            if (count == 0)
            {
                return 0;
            }

            if (dependent > withheld)
            {
                context.WithholdFromMeasurements(frame.FirstSample + withheld, dependent - withheld, _dependentReason);
            }

            if (withheld > 0)
            {
                for (int c = 0; c < plan.Channels; c++)
                {
                    _planar.AsSpan((c * Stride) + withheld, count).CopyTo(_planar.AsSpan(c * Stride, count));
                }
            }

            _sink ??= context.DeclareOutput(new PcmFormat(sampleRate, plan.Channels, 32, SampleFormat.Float32) { ChannelLayout = ChannelLayouts.Discrete(plan.Channels) });
            _sink.Write(new PcmBlock(frame.FirstSample + withheld, count, plan.Channels, Stride, _planar));
            return count;
        }
    }
}
