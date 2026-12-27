using System.Runtime.CompilerServices;
using Encspect.Core;
using Encspect.Formats.MpegAudio.Mp3Hd;

namespace Encspect.Formats.MpegAudio.Decoding.Lossless;

// The lossless decoder of mp3HD (docs/design/mp3hd.md, "How a frame is decoded"). The parser stores in the lent buffers the lines of the MP3 frame and the residual
// of the lossless frame (Mp3HdLentLayout); this maps the lines to the lines of an MDCT, adds the residual and runs the inverse integer MDCT. A unit of no samples is
// the first MP3 audio frame, which has no lossless frame and only feeds the mapping.
public sealed class Mp3HdDecoder : IDecoder
{
    // Work per sample of a channel and granule: the output, the mapping and the inverse transform (docs/design/mp3hd.md, "Work, memory, reading").
    private const long UnitsPerSample = 280;

    public string Id => "mp3hd";

    public IFrameDecoder Open(DecodeContext context)
    {
        ReadOnlySpan<byte> header = context.Setup.Configuration is { } bytes ? bytes.Span : [];
        if (header.Length < 4)
        {
            throw new InvalidDataException("The stream has no MP3 frame header to take the sample rate from");
        }

        var parsed = new MpegHeader(System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header));
        return new Frames(context, parsed.SampleRate);
    }

    // The wrong samples that damage leaves before the first one beyond 16 bits start less than this many units before it.
    private const int HeldUnits = 3;

    private sealed class Held(int[] output)
    {
        public int[] Output => output;

        public long Position { get; set; }

        public int Samples { get; set; }
    }

    private sealed class Channel
    {
        public Mp3HdMapping Mapping { get; } = new();

        public Mp3HdTransform Transform { get; } = new();

        public int TypeBefore { get; set; }

        public int TypeBeforeThat { get; set; }

        public bool WasNoisy { get; set; }
    }

    private sealed class Frames(DecodeContext context, int sampleRate) : IFrameDecoder
    {
        private const int Lines = Mp3HdLentLayout.Lines;
        private const int ShortType = 2;

        // 0.75 sqrt(2) / 2 in units of 2^-31, and that over sqrt(3) for short blocks.
        private const int LongScale = 0x43E1DB33;
        private const int ShortScale = 0x27311C28;

        private readonly int _channels = context.Setup.Channels;
        private readonly Channel[] _state = Enumerable.Range(0, context.Setup.Channels).Select(_ => new Channel()).ToArray();
        private readonly int[] _scaled = new int[Lines];
        private readonly int[] _mdct = new int[Lines];
        private readonly int[] _output = new int[2 * Lines * context.Setup.Channels];
        private readonly OutOfRangeSamples _outOfRange = new();

        // Where a unit is written from its MP3 frame alone, samples beyond 16 bits are MP3's and no sign of the lossless data: they are confined and not counted.
        private readonly OutOfRangeSamples _coreAlone = new();
        private IPcmSink? _sink;

        // The last units' output, written late: a sample beyond 16 bits shows that lines or residuals were wrong already a few units before it.
        private readonly Held[] _held = Enumerable.Range(0, HeldUnits).Select(_ => new Held(new int[2 * Lines * context.Setup.Channels])).ToArray();
        private int _oldest;
        private int _heldCount;

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public int Decode(in CodedFrame frame)
        {
            SampleBuffers lent = context.LentBuffers;
            if (!frame.IsWalked || lent.Channels != _channels || lent.Stride < Mp3HdLentLayout.PerChannel)
            {
                throw new InvalidDataException("The frame was not read into the buffers");
            }

            int granules = frame.Samples == 0 ? 2 : Math.Clamp(frame.Samples / Lines, 1, 2);
            _sink ??= context.DeclareOutput(new PcmFormat(sampleRate, _channels, 16, SampleFormat.Integer)
            {
                ChannelLayout = _channels == 1 ? [Speaker.FrontCenter] : [Speaker.FrontLeft, Speaker.FrontRight],
            });
            context.AddWork((DecodeWork.ForSample(2) + UnitsPerSample) * _channels * Lines * granules);

            // What depends on a unit that was lost or failed is written and left out of the measurements. The first MP3 frame gives no output, and what depends on
            // it starts with the next unit's.
            if (frame.FollowsGap)
            {
                context.WithholdFromMeasurements(frame.FirstSample, Mp3HdLentLayout.LineReach, WithholdReason.AfterGap);
            }

            int tail = lent.Channel(0)[Mp3HdLentLayout.Tail];
            if (tail > 0)
            {
                long from = Math.Max(0, frame.FirstSample - Mp3HdLentLayout.Lines);
                context.WithholdFromMeasurements(from, frame.FirstSample - from + frame.Samples + tail, frame.Doubt ?? WithholdReason.DamagedData);
            }

            for (int g = 0; g < granules; g++)
            {
                for (int c = 0; c < _channels; c++)
                {
                    Granule(lent.Channel(c).Slice(g * Mp3HdLentLayout.GranuleStride, Mp3HdLentLayout.GranuleStride), _state[c], frame.Samples == 0, c, g);
                }
            }

            if (frame.Samples == 0)
            {
                return 0;
            }

            int samples = granules * Lines;
            OutOfRangeSamples outside = lent.Channel(0)[Mp3HdLentLayout.IsCoreAlone] != 0 ? _coreAlone : _outOfRange;
            long outsideBefore = outside.Count;
            outside.Confine(_output, 2 * Lines, _channels, samples, 16, frame.FirstSample, frame);

            // A restored sample beyond 16 bits shows that a line or a residual is wrong, also where the check holds: docs/design/mp3hd.md, "Damage".
            if (outside == _outOfRange && outside.Count > outsideBefore)
            {
                long first = Math.Max(0, frame.FirstSample - (long)(HeldUnits * Mp3HdLentLayout.Lines * 2));
                context.WithholdFromMeasurements(first, frame.FirstSample - first + samples + Mp3HdLentLayout.LineReach, WithholdReason.DamagedData);
            }

            Hold(frame.FirstSample, samples);
            return samples;
        }

        private void Hold(long position, int samples)
        {
            if (_heldCount == HeldUnits)
            {
                WriteOldest();
            }

            Held held = _held[(_oldest + _heldCount++) % HeldUnits];
            (held.Position, held.Samples) = (position, samples);
            _output.CopyTo(held.Output.AsSpan());
        }

        private void WriteOldest()
        {
            Held held = _held[_oldest];
            _sink!.Write(new PcmBlock(held.Position, held.Samples, _channels, 2 * Lines, held.Output));
            (_oldest, _heldCount) = ((_oldest + 1) % HeldUnits, _heldCount - 1);
        }

        private void Granule(ReadOnlySpan<int> stored, Channel state, bool isMappedOnly, int channel, int granule)
        {
            ReadOnlySpan<int> lines = stored[..Lines];
            int type = stored[Mp3HdLentLayout.BlockType] & 3;
            int count = stored[Mp3HdLentLayout.Count];
            int scale = type == ShortType ? ShortScale : LongScale;
            long sum = 0;
            for (int i = 0; i < Lines; i++)
            {
                // y = 2 floor(2x K / 2^32), 2x wrapping at 32 bits.
                _scaled[i] = unchecked((int)(((long)(2 * lines[i]) * scale) >> 32) * 2);
                sum += Math.Abs(_scaled[i] >> 10);
            }

            state.Mapping.Map(_scaled, type, count, _mdct);
            int shortSlope = state.TypeBeforeThat;
            (state.TypeBeforeThat, state.TypeBefore) = (state.TypeBefore, type);
            if (isMappedOnly)
            {
                return;
            }

            ReadOnlySpan<int> residual = stored.Slice(Mp3HdLentLayout.Residual, Lines);
            for (int i = 0; i < Lines; i++)
            {
                _mdct[i] = unchecked(_mdct[i] + residual[i]);
            }

            bool isNoisy = sum > 4999;
            state.Transform.Inverse(_mdct, shortSlope >= 2, isNoisy, state.WasNoisy, _output.AsSpan((channel * 2 * Lines) + (granule * Lines), Lines));
            state.WasNoisy = isNoisy;
        }

        public IReadOnlyList<ChecksumResult> Finish(DecodeEnd end)
        {
            while (_heldCount > 0)
            {
                WriteOldest();
            }

            _outOfRange.Report(context, "mp3hd.sample-out-of-range", 16, "the format has", "frame");
            return [];
        }
    }
}
