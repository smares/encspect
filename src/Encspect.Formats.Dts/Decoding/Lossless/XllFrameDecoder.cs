using Encspect.Core;
using Layout = Encspect.Formats.Dts.XllLentLayout;

namespace Encspect.Formats.Dts.Decoding.Lossless;

// The decoding of one stream's lossless frames. Nothing of the lossless extension crosses frames, since prediction starts anew in each (8.5.3, 8.5.4); the core under it
// carries its filter banks' and its subband prediction's histories (docs/design/dts-xll-core.md, "State, loss and damage").
internal sealed class XllFrameDecoder(DecodeContext context, XllShape shape) : IFrameDecoder
{
    // Units a sample costs for each tap of a predictor, for the pairwise decorrelation and for a least significant part, on top of DecodeWork.ForSample
    // (docs/design/dts-xll-decoding.md, "Work units and bounds").
    private const long TapUnits = 1;
    private const long PairUnits = 2;
    private const long LsbUnits = 2;

    // Per sample of a channel the core is added to, and per sample and pair of channels of a downmix reversal.
    private const long CoreAddUnits = 2;
    private const long ReversalUnits = 2;

    // Per sample joined from two frequency bands, its share of the eight rotations and the steps ahead of them.
    private const long JoinUnits = 12;

    // The samples at the core's rate after which the core's filter history is the frame's own, 15 slots of 32 (docs/design/dts-xll-core.md, "State, loss and damage").
    private const int CoreSettle = 480;
    private const int CoreChannelSamples = IntegerCore.MaxBlocks * 64;

    private readonly OutOfRangeSamples _outOfRange = new(OutOfRangeRule.Saturate);
    private IPcmSink? _sink;

    // The samples of every band, band after band, and with two bands the joined ones.
    private int[] _bandValues = [];
    private int[] _joined = [];
    private readonly IntegerCore? _core = shape.Core is { } config ? new IntegerCore(config.Primary, config.HasLfe, config.IsDoubled) : null;
    private readonly int[] _coreOutput = shape.Core is { } sizes ? new int[sizes.Planes * CoreChannelSamples] : [];

    // Bit n of a core channel: the history of its subband n may differ from the encoder's.
    private readonly uint[] _unknown = new uint[shape.Core?.Primary ?? 0];
    private bool _isFresh = true;
    private bool _isCoreLost;

    // XCh's channel started at 0 after a frame whose XCh was lost: the next unit that takes it in settles like one after a lost core frame.
    private bool _isCenterLost;

    // A frame that does not take XCh's channel left its prediction history unknown: the next one that does is left out of the measurements as long as its filter reaches back.
    private bool _isCenterDoubted;
    private bool _isBreakPending;
    private int _withheldLeft;
    private int _dependentLeft;
    private WithholdReason _dependentReason;

    public int Decode(in CodedFrame frame)
    {
        SampleBuffers lent = frame.IsWalked ? context.LentBuffers : default;
        int channels = shape.Channels;
        if (lent.IsEmpty || lent.Channels < shape.Planes || lent.Stride < Layout.HeaderInts)
        {
            throw new InvalidDataException("The frame's values were not read");
        }

        int state = lent.Channel(0)[Layout.CoreState];
        bool isCoreRead = _core is not null && (state & Layout.CoreRead) != 0;
        _isCoreLost |= frame.FollowsGap;
        _isBreakPending |= frame.FollowsGap;
        if (frame.IsStateOnly)
        {
            if (!isCoreRead)
            {
                throw new InvalidDataException("The frame's core was not read");
            }

            int written = RunCore(lent, (state & Layout.ExtensionLost) != 0, usesCenter: true);
            _isBreakPending = true;
            _withheldLeft -= Math.Min(_withheldLeft, written);
            _dependentLeft -= Math.Min(_dependentLeft, written);
            return 0;
        }

        if (lent.Channel(0)[Layout.Samples] is not (> 0 and var n) || lent.Stride < Layout.Stride(n))
        {
            throw new InvalidDataException("The frame's values were not read");
        }

        int coreSamples = 0;
        if (isCoreRead)
        {
            coreSamples = RunCore(lent, (state & Layout.ExtensionLost) != 0, UsesCenter(lent));
        }
        else if (_core is not null)
        {
            // A frame that needs no core is written although its core cannot be read: no gap follows it, and the core's state is lost all the same.
            _isCoreLost = true;
        }

        bool usesCore = UsesCore(lent);
        if (usesCore && coreSamples != n)
        {
            throw new InvalidDataException("The core does not hold the frame's samples");
        }

        Charge(lent, n);
        if (_bandValues.Length < shape.Planes * n)
        {
            _bandValues = new int[shape.Planes * n];
        }

        for (int band = 0; band < shape.Bands; band++)
        {
            Reconstruct(lent, n, band);
            // The core is at the rate of band 0; band 1 is coded without it.
            if (usesCore && band == 0)
            {
                AddCore(lent, n);
            }

            Assemble(lent, n, band);
            ReverseDownmix(lent, n, band);
        }

        int[] output = shape.Bands > 1 ? Join(lent, n) : _bandValues;
        int total = shape.Bands * n;
        Span<int> first = lent.Channel(0)[..Layout.HeaderInts];
        int width = first[Layout.StorageWidth];
        for (int plane = 0; plane < channels; plane++)
        {
            XllAssembly.Widen(output.AsSpan(plane * total, total), width - first[Layout.Resolution]);
        }

        long outside = _outOfRange.Count;
        int count = Write(frame, output, n, width, usesCore);
        if (_core is not null && (state & Layout.ContainerFailed) != 0)
        {
            Doubt(WithholdReason.ChecksumFailed);
        }
        else if (usesCore && _outOfRange.Count > outside)
        {
            // No encoder's input leaves the width: the core data are damaged, and what they left in its histories reaches on (docs/design/damaged-units.md).
            Doubt(WithholdReason.DamagedData);
        }

        return count;
    }

    public IReadOnlyList<ChecksumResult> Finish(DecodeEnd end)
    {
        _outOfRange.Report(context, "dts.sample-out-of-range", shape.StorageWidth, "the channel sets store", "frame");
        return [];
    }

    // Each output channel's two bands, with the decimator history its band 1 carries, give its samples.
    private int[] Join(in SampleBuffers lent, int n)
    {
        if (_joined.Length < shape.Planes * n)
        {
            _joined = new int[shape.Planes * n];
        }

        for (int plane = 0; plane < shape.Channels; plane++)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            ReadOnlySpan<int> header = lent.Channel(shape.Channels + plane)[..Layout.HeaderInts];
            // The history is that of a coded channel; the samples are at their original channel's output place.
            int original = plane - header[Layout.CodedIndex] + header[Layout.Original];
            XllBandJoin.Join(Channel(original, n, 0), Channel(original, n, 1), lent.Channel(shape.Channels + original).Slice(Layout.History, Layout.HistoryLength),
                _joined.AsSpan(shape.Output[original] * 2 * n, 2 * n));
        }

        return _joined;
    }

    // Each coded channel is predicted where it lies; the first channel of a pair comes before the second, so the pair is decorrelated as soon as both are. The result is
    // in the sets' original channel order, each channel at its output place.
    private void Reconstruct(in SampleBuffers lent, int n, int band)
    {
        Span<int> coefficients = stackalloc int[XllBandParameters.MaxOrder];
        int start = band * shape.Channels;
        for (int plane = start; plane < start + shape.Channels; plane++)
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

        for (int plane = 0; plane < shape.Channels; plane++)
        {
            Span<int> header = lent.Channel(start + plane)[..Layout.HeaderInts];
            int original = plane - header[Layout.CodedIndex] + header[Layout.Original];
            lent.Channel(start + plane).Slice(Layout.HeaderInts, n).CopyTo(Channel(original, n, band));
        }
    }

    private void Assemble(in SampleBuffers lent, int n, int band)
    {
        for (int plane = 0; plane < shape.Channels; plane++)
        {
            int at = (band * shape.Channels) + plane;
            Span<int> header = lent.Channel(at)[..Layout.HeaderInts];
            int shift = Shift(header);
            XllAssembly.Assemble(Channel(plane, n, band), lent.Channel(at).Slice(Layout.HeaderInts + n, n), shift, header[Layout.Adjustment]);
        }
    }

    private static int Shift(ReadOnlySpan<int> header) => XllAssembly.Shift(header[Layout.FixedLsbWidth], header[Layout.LsbWidth], header[Layout.Adjustment]);

    private bool UsesCore(in SampleBuffers lent)
    {
        for (int plane = 0; plane < shape.Channels; plane++)
        {
            if (lent.Channel(plane)[Layout.CoreChannel] > 0)
            {
                return true;
            }
        }

        return false;
    }

    private bool UsesCenter(in SampleBuffers lent)
    {
        if (shape.Core is not { HasCenterSurround: true } core)
        {
            return false;
        }

        for (int plane = 0; plane < shape.Channels; plane++)
        {
            if (lent.Channel(plane)[Layout.CoreChannel] == core.Primary)
            {
                return true;
            }
        }

        return false;
    }

    // The core's 24 bits, rounded to the unit of the most significant part, are added to the residual of each channel coded against it; in a channel that a later set's
    // downmix changes, the core is scaled first (docs/design/dts-xll-core.md, "Where the core enters"). What enters is limited to 24 bits ("Overflow").
    private void AddCore(in SampleBuffers lent, int n)
    {
        for (int plane = 0; plane < shape.Channels; plane++)
        {
            ReadOnlySpan<int> header = lent.Channel(plane)[..Layout.HeaderInts];
            int core = header[Layout.CoreChannel] - 1;
            if (core < 0)
            {
                continue;
            }

            int unit = 24 - header[Layout.Resolution] + Shift(header);
            long inverse = CoreScale(header);
            ReadOnlySpan<int> values = _coreOutput.AsSpan(core * CoreChannelSamples, n);
            Span<int> samples = Channel(plane, n, 0);
            for (int i = 0; i < n; i++)
            {
                long c = values[i];
                if (inverse != 0)
                {
                    c = IntegerSynthesis.R(c * inverse, 16);
                }

                samples[i] += IntegerSynthesis.Clip24(IntegerSynthesis.R(c, unit));
            }
        }
    }

    // C.9: InvDmixTable's entry for a scale code, which the parser's checks have found positive and in the table.
    private static long Inverse(int code) => CoreTableData.InverseDownmix[(code & 0xFF) - 1 - XllDownmixCode.FirstScaleIndex];

    private static long SignedInverse(int code) => (code & 0x100) != 0 ? Inverse(code) : -Inverse(code);

    // C.9: DmixTable's entry for a code, negative where the code's sign bit is clear.
    private static long SignedDownmix(int code) => (code & 0x100) != 0 ? CoreTableData.Downmix[(code & 0xFF) - 1] : -CoreTableData.Downmix[(code & 0xFF) - 1];

    // A later set's coefficient for one channel: the reciprocal of the channel's scale without its sign, and the product rounded with the coefficient's sign put back
    // afterwards, so that a tie rounds the magnitude (docs/design/dts-xll-core.md, "Where FFmpeg and C.9 differ").
    private static long Coefficient(int scale, int code)
    {
        long magnitude = IntegerSynthesis.R(Inverse(scale) * CoreTableData.Downmix[(code & 0xFF) - 1], 16);
        return (code & 0x100) != 0 ? magnitude : -magnitude;
    }

    // The factor the core is scaled by in a channel that later sets' downmixes change: the reciprocal of each one's scale with the scale's sign, which the coefficients
    // of the reversal do not take, multiplied where there are two; 0 for none (docs/design/dts-xll-core.md, "Where FFmpeg and C.9 differ").
    private static long CoreScale(ReadOnlySpan<int> header)
    {
        long second = header[Layout.DownmixChannels] > 0 ? SignedInverse(header[Layout.DownmixCodes]) : 0;
        long third = header[Layout.LaterDownmixChannels] > 0 ? SignedInverse(header[Layout.LaterDownmixCodes]) : 0;
        return second == 0 ? third : third == 0 ? second : IntegerSynthesis.R(second * third, 16);
    }

    // 8.6.2: each channel loses what the later sets' channels were mixed into it, each product rounded apart. The second set is undone first, since its channels are
    // subtracted as they are transmitted, with the third set still in them (docs/design/dts-xll-core.md, "Three sets").
    private void ReverseDownmix(in SampleBuffers lent, int n, int band)
    {
        int second = shape.SetChannels[0];
        int start = band * shape.Channels;
        for (int plane = 0; plane < second; plane++)
        {
            ReadOnlySpan<int> header = lent.Channel(start + plane)[..Layout.HeaderInts];
            for (int j = 0; j < header[Layout.DownmixChannels]; j++)
            {
                int code = header[Layout.DownmixCodes + 1 + j];
                if ((code & 0xFF) == 0)
                {
                    continue;
                }

                long factor = Coefficient(header[Layout.DownmixCodes], code);

                // The coefficient is taken through the third set's scales, signs included: that of this channel, and that of the second set's channel it belongs
                // to. Each rounding takes the signed product, as FFmpeg's samples show.
                if (header[Layout.LaterDownmixChannels] > 0)
                {
                    int scale = lent.Channel(start + second + j)[Layout.LaterDownmixCodes];
                    factor = IntegerSynthesis.R(SignedInverse(header[Layout.LaterDownmixCodes]) * factor, 16);
                    factor = IntegerSynthesis.R(SignedDownmix(scale) * factor, 15);
                }

                Subtract(lent, plane, second + j, factor, n, band);
            }
        }

        if (shape.SetChannels.Count < 3)
        {
            return;
        }

        int third = second + shape.SetChannels[1];
        for (int plane = 0; plane < third; plane++)
        {
            ReadOnlySpan<int> header = lent.Channel(start + plane)[..Layout.HeaderInts];
            for (int j = 0; j < header[Layout.LaterDownmixChannels]; j++)
            {
                int code = header[Layout.LaterDownmixCodes + 1 + j];
                if ((code & 0xFF) == 0)
                {
                    continue;
                }

                Subtract(lent, plane, third + j, Coefficient(header[Layout.LaterDownmixCodes], code), n, band);
            }
        }
    }

    // Band 1's decimator history is of the downmixed signal too.
    private void Subtract(in SampleBuffers lent, int from, int mixed, long factor, int n, int band)
    {
        if (band > 0)
        {
            Span<int> history = lent.Channel(shape.Channels + from).Slice(Layout.History, Layout.HistoryLength);
            ReadOnlySpan<int> mixedHistory = lent.Channel(shape.Channels + mixed).Slice(Layout.History, Layout.HistoryLength);
            for (int i = 0; i < history.Length; i++)
            {
                history[i] -= (int)IntegerSynthesis.R(factor * mixedHistory[i], 15);
            }
        }

        Span<int> samples = Channel(from, n, band);
        ReadOnlySpan<int> source = Channel(mixed, n, band);
        for (int i = 0; i < n; i++)
        {
            samples[i] -= (int)IntegerSynthesis.R(factor * source[i], 15);
        }
    }

    // The core's frame, for its state and the samples the channels take; what it may have wrong after a loss is counted as it goes.
    private int RunCore(in SampleBuffers lent, bool isExtensionLost, bool usesCenter)
    {
        XllCoreShape config = shape.Core!;
        int first = shape.Planes * lent.Stride;
        if (lent.Channels < shape.Planes + config.Planes)
        {
            throw new InvalidDataException("The frame's core was not read");
        }

        var planes = new SampleBuffers(lent.Narrow.Slice(first, config.Planes * lent.Stride), default, config.Planes, lent.Stride);
        if (_isCoreLost)
        {
            ForgetCore(config);
        }

        int held = isExtensionLost ? config.CoreHeaderChannels : config.Primary;
        // A frame that throws leaves the core's state behind.
        _isCoreLost = true;
        context.AddWork(_core!.Units(_core.Blocks(planes, held)));
        int samples = _core.Decode(planes, _coreOutput, CoreChannelSamples, held);
        _isCoreLost = false;
        FollowPrediction(planes, config, held, usesCenter || !config.HasCenterSurround ? config.Primary : config.CoreHeaderChannels);
        if (isExtensionLost)
        {
            ForgetExtension(config);
        }
        else if (usesCenter)
        {
            if (_isCenterDoubted)
            {
                _isCenterDoubted = false;
                _dependentLeft = Math.Max(_dependentLeft, config.IsDoubled ? 2 * CoreSettle : CoreSettle);
            }

            if (_isCenterLost)
            {
                Settle(config);
            }
        }

        return samples;
    }

    // The state starts at 0 after a lost core frame: the samples its filters' history reaches into are not written, unless nothing was written before, in which case
    // they are written and left out of the measurements.
    private void ForgetCore(XllCoreShape config)
    {
        _core!.Reset();
        _isCoreLost = false;
        _isCenterLost = false;
        _isCenterDoubted = false;
        Array.Fill(_unknown, uint.MaxValue);
        int settle = config.IsDoubled ? 2 * CoreSettle : CoreSettle;
        (_withheldLeft, _dependentLeft) = _isFresh ? (0, settle) : (settle, 0);
        _dependentReason = WithholdReason.AfterGap;
    }

    // XCh's channel after a frame whose XCh was lost: its state starts at 0. Units that code the center surround without the core are not concerned.
    private void ForgetExtension(XllCoreShape config)
    {
        int channel = config.Primary - 1;
        _core!.Forget(channel);
        _unknown[channel] = uint.MaxValue;
        _isCenterLost = true;
    }

    // The samples the zeroed filter history of XCh's channel reaches into are not written, as after a lost core frame.
    private void Settle(XllCoreShape config)
    {
        _isCenterLost = false;
        int settle = config.IsDoubled ? 2 * CoreSettle : CoreSettle;
        if (_isFresh)
        {
            _dependentLeft = Math.Max(_dependentLeft, settle);
        }
        else
        {
            _withheldLeft = Math.Max(_withheldLeft, settle);
        }

        _dependentReason = WithholdReason.AfterGap;
    }

    // Which subband histories may differ from the encoder's: known after a frame without predictor history (HFLAG 0) and after a subframe that does not predict the subband,
    // and for a subband that joint intensity coding copies, where its source is known. The samples up to the end of the last subframe with an unknown subband, and the filter
    // history after it, are left out of the measurements.
    private void FollowPrediction(in SampleBuffers planes, XllCoreShape config, int held, int heard)
    {
        if (planes.Channel(0)[10] == 0)
        {
            Array.Clear(_unknown);
        }

        int perSlot = config.IsDoubled ? 64 : 32;
        int settle = config.IsDoubled ? 2 * CoreSettle : CoreSettle;
        int subframes = planes.Channel(0)[1];
        int end = 0;
        for (int sf = 0; sf < subframes; sf++)
        {
            end += planes.Channel(0)[LentLayout.Subframe(sf)] * 8 * perSlot;
            bool isOff = false;
            for (int channel = 0; channel < held; channel++)
            {
                ReadOnlySpan<int> plane = planes.Channel(channel);
                int source = plane[4] - 1;
                for (int n = 0; n < 32; n++)
                {
                    int meta = LentLayout.MetaAt(sf, n);
                    uint bit = 1u << n;
                    if (plane[meta] == LentLayout.Joint && source >= 0 && source < config.Primary)
                    {
                        _unknown[channel] = (_unknown[channel] & ~bit) | (_unknown[source] & bit);
                    }
                    else if (n >= plane[2] || plane[meta + 1] == 0)
                    {
                        _unknown[channel] &= ~bit;
                    }
                }

                isOff |= channel < heard && _unknown[channel] != 0;

                _isCenterDoubted |= channel >= heard && _unknown[channel] != 0;
            }

            if (isOff)
            {
                _dependentLeft = Math.Max(_dependentLeft, end + settle);
            }
        }
    }

    // The core's state after a frame that is written and left out of the measurements as a whole: a failed container check, or samples no encoder's input gives.
    private void Doubt(WithholdReason reason)
    {
        Array.Fill(_unknown, uint.MaxValue);
        _dependentLeft = Math.Max(_dependentLeft, shape.Core!.IsDoubled ? 2 * CoreSettle : CoreSettle);
        _dependentReason = reason;
    }

    // samples counts those of one band; the counts of samples to leave out do too.
    private int Write(in CodedFrame frame, int[] output, int samples, int width, bool usesCore)
    {
        int channels = shape.Channels;
        int n = shape.Bands * samples;
        int withheld = Math.Min(_withheldLeft, samples);
        _withheldLeft -= withheld;
        int dependent = Math.Min(_dependentLeft, samples);
        _dependentLeft -= dependent;
        if (!usesCore)
        {
            (withheld, dependent) = (0, 0);
        }

        (withheld, dependent) = (Spread(withheld, n), Spread(dependent, n));
        long outside = _outOfRange.Count;
        _outOfRange.Confine(output, n, channels, n, width, frame.FirstSample, frame);
        if (withheld > 0)
        {
            context.Withhold(frame.FirstSample, withheld, WithholdReason.AfterGap);
        }

        int count = n - withheld;
        if (count == 0)
        {
            return 0;
        }

        _sink ??= context.DeclareOutput(new PcmFormat(shape.SampleRate, channels, width, SampleFormat.Integer) { ChannelLayout = shape.Layout });
        _isFresh = false;
        if (_isBreakPending)
        {
            context.BreakMeasurements(frame.FirstSample + withheld);
            _isBreakPending = false;
        }

        // No encoder's input lies outside the width, so a frame that decodes beyond it is damaged.
        if (_outOfRange.Count > outside)
        {
            context.WithholdFromMeasurements(frame.FirstSample + withheld, count, WithholdReason.DamagedData);
        }

        if (dependent > withheld)
        {
            context.WithholdFromMeasurements(frame.FirstSample + withheld, dependent - withheld, _dependentReason);
        }

        _sink.Write(new PcmBlock(frame.FirstSample + withheld, count, channels, n, output.AsSpan(withheld, channels * n - withheld)));
        return count;
    }

    // Band samples at the output's rate. Joined from two bands, a sample of a band reaches as far again as the join's delays.
    private int Spread(int count, int samples) =>
        shape.Bands == 1 || count == 0 ? count : Math.Min(samples, shape.Bands * (count + XllBandJoin.HistoryLength));

    // The place of a band's samples of the channel at this place in the sets' original order.
    private Span<int> Channel(int original, int samples, int band) => _bandValues.AsSpan(((band * shape.Channels) + shape.Output[original]) * samples, samples);

    private void Charge(in SampleBuffers lent, int samples)
    {
        long perSample = shape.Planes * (DecodeWork.ForSample(CanonicalPcm.BytesPerSample(shape.StorageWidth)) + (shape.Bands > 1 ? JoinUnits : 0));
        for (int plane = 0; plane < shape.Planes; plane++)
        {
            Span<int> header = lent.Channel(plane)[..Layout.HeaderInts];
            perSample += TapUnits * (header[Layout.AdaptiveOrder] > 0 ? header[Layout.AdaptiveOrder] : header[Layout.FixedOrder]);
            perSample += header[Layout.PairCoefficient] != 0 ? PairUnits : 0;
            perSample += header[Layout.LsbWidth] > 0 || header[Layout.Adjustment] > 0 ? LsbUnits : 0;
            perSample += header[Layout.CoreChannel] > 0 ? CoreAddUnits : 0;
            perSample += ReversalUnits * (header[Layout.DownmixChannels] + header[Layout.LaterDownmixChannels]);
        }

        context.AddWork(perSample * samples);
    }
}
