using Encspect.Core;
using Layout = Encspect.Formats.Dts.XllLentLayout;

namespace Encspect.Formats.Dts.Decoding.Lossless;

// The decoding of one stream's lossless frames. Nothing crosses frames: prediction starts anew in each (8.5.3, 8.5.4).
internal sealed class XllFrameDecoder(DecodeContext context, XllShape shape) : IFrameDecoder
{
    // Units a sample costs for each tap of a predictor, for the pairwise decorrelation and for a least significant part, on top of DecodeWork.ForSample
    // (docs/design/dts-xll-decoding.md, "Work units and bounds").
    private const long TapUnits = 1;
    private const long PairUnits = 2;
    private const long LsbUnits = 2;

    private readonly OutOfRangeSamples _outOfRange = new(OutOfRangeRule.Saturate);
    private IPcmSink? _sink;
    private int[] _output = [];

    public int Decode(in CodedFrame frame)
    {
        SampleBuffers lent = frame.IsWalked ? context.LentBuffers : default;
        int channels = shape.Channels;
        if (lent.IsEmpty || lent.Channels < channels || lent.Channel(0)[Layout.Samples] is not (> 0 and var n) || lent.Stride != Layout.Stride(n))
        {
            throw new InvalidDataException("The frame's values were not read");
        }

        Charge(lent, n);
        if (_output.Length < channels * n)
        {
            _output = new int[channels * n];
        }

        // Each coded channel is predicted where it lies; the first channel of a pair comes before the second, so the pair is decorrelated as soon as both are.
        Span<int> coefficients = stackalloc int[XllBandParameters.MaxOrder];
        for (int plane = 0; plane < channels; plane++)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            Span<int> header = lent.Channel(plane)[..Layout.HeaderInts];
            Span<int> samples = lent.Channel(plane).Slice(Layout.HeaderInts, n);
            int order = header[Layout.AdaptiveOrder];
            if (order > 0)
            {
                XllPrediction.Coefficients(header.Slice(Layout.Reflections, order), coefficients);
                XllPrediction.Adaptive(samples, coefficients[..order]);
            }
            else
            {
                XllPrediction.Fixed(samples, header[Layout.FixedOrder]);
            }

            if (header[Layout.PairCoefficient] is not 0 and var coefficient)
            {
                XllAssembly.Correlate(lent.Channel(plane - 1).Slice(Layout.HeaderInts, n), samples, coefficient);
            }
        }

        // The original channel order, into the output's order.
        for (int plane = 0; plane < channels; plane++)
        {
            Span<int> header = lent.Channel(plane)[..Layout.HeaderInts];
            int original = plane - header[Layout.CodedIndex] + header[Layout.Original];
            lent.Channel(plane).Slice(Layout.HeaderInts, n).CopyTo(Channel(original, n));
        }

        // The seam for the integer core (docs/design/dts-xll-core.md): the core's samples of the channels coded against it are added here, to the planes in original
        // order, before the parts are put together; an embedded downmix is reversed after that.
        for (int plane = 0; plane < channels; plane++)
        {
            Span<int> header = lent.Channel(plane)[..Layout.HeaderInts];
            Span<int> samples = Channel(plane, n);
            int shift = XllAssembly.Shift(header[Layout.FixedLsbWidth], header[Layout.LsbWidth], header[Layout.Adjustment]);
            XllAssembly.Assemble(samples, lent.Channel(plane).Slice(Layout.HeaderInts + n, n), shift, header[Layout.Adjustment]);
        }

        Span<int> first = lent.Channel(0)[..Layout.HeaderInts];
        int width = first[Layout.StorageWidth];
        for (int plane = 0; plane < channels; plane++)
        {
            XllAssembly.Widen(Channel(plane, n), width - first[Layout.Resolution]);
        }

        long outside = _outOfRange.Count;
        _outOfRange.Confine(_output, n, channels, n, width, frame.FirstSample, frame);
        _sink ??= context.DeclareOutput(new PcmFormat(shape.SampleRate, channels, width, SampleFormat.Integer) { ChannelLayout = shape.Layout });
        if (frame.FollowsGap)
        {
            context.BreakMeasurements(frame.FirstSample);
        }

        // No encoder's input lies outside the width, so a frame that decodes beyond it is damaged.
        if (_outOfRange.Count > outside)
        {
            context.WithholdFromMeasurements(frame.FirstSample, n, WithholdReason.DamagedData);
        }

        _sink.Write(new PcmBlock(frame.FirstSample, n, channels, n, _output.AsSpan(0, channels * n)));
        return n;
    }

    public IReadOnlyList<ChecksumResult> Finish(DecodeEnd end)
    {
        _outOfRange.Report(context, "dts.sample-out-of-range", shape.StorageWidth, "the channel sets store", "frame");
        return [];
    }

    // The output's channel for the channel at this place in the sets' original order.
    private Span<int> Channel(int original, int samples) => _output.AsSpan(shape.Output[original] * samples, samples);

    private void Charge(in SampleBuffers lent, int samples)
    {
        long perSample = shape.Channels * DecodeWork.ForSample(CanonicalPcm.BytesPerSample(shape.StorageWidth));
        for (int plane = 0; plane < shape.Channels; plane++)
        {
            Span<int> header = lent.Channel(plane)[..Layout.HeaderInts];
            perSample += TapUnits * (header[Layout.AdaptiveOrder] > 0 ? header[Layout.AdaptiveOrder] : header[Layout.FixedOrder]);
            perSample += header[Layout.PairCoefficient] != 0 ? PairUnits : 0;
            perSample += header[Layout.LsbWidth] > 0 || header[Layout.Adjustment] > 0 ? LsbUnits : 0;
        }

        context.AddWork(perSample * samples);
    }
}
