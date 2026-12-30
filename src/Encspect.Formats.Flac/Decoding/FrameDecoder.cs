using System.Runtime.CompilerServices;
using Encspect.Core;

namespace Encspect.Formats.Flac.Decoding;

internal sealed class FrameDecoder : IFrameDecoder
{
    // Units a tap costs in 64-bit sums, and a sample of a verbatim subframe on top of the sample's fixed work.
    internal const long WideTapUnits = 2;
    internal const long VerbatimSampleUnits = 8;

    private readonly DecodeContext _context;
    // STREAMINFO, where the stream has one.
    private readonly StreamInfoBlock? _info;
    private readonly MappedBytes? _configuration;
    private readonly Md5 _md5 = new();
    private readonly int _bytesPerSample;
    private IPcmSink? _sink;
    private int[] _narrow = [];
    private long[] _wide = [];
    private int[] _output = [];
    private byte[] _bytes = [];
    private bool _isIncomplete;
    // For a frame of 32 bits per sample: the samples, planar as _output, whose value did not fit 32 bits.
    private bool[] _overflowed = [];
    private readonly OutOfRangeSamples _outOfRange = new();
    // Frames that are not written are confined like the others, for the MD5, and reported nowhere: the finding is about samples written.
    private readonly OutOfRangeSamples _unwrittenOutOfRange = new();
    // The frames of another layout than the output's: decoded and hashed, not written.
    private long _otherLayoutSamples;
    private long _otherLayoutFrames;
    private Node? _firstOtherLayout;

    public FrameDecoder(DecodeContext context, StreamInfoBlock? info, MappedBytes? configuration)
    {
        _context = context;
        _info = info;
        _configuration = configuration;
        _bytesPerSample = CanonicalPcm.BytesPerSample(context.Setup.BitsPerSample);
    }

    public int Decode(in CodedFrame frame)
    {
        ReadOnlySpan<byte> data = frame.Bytes.Span;
        HeaderFault fault = FrameHeader.TryRead(data, out FrameHeader header, FrameScanner.MayCountSamples(_info));
        if (fault is not (HeaderFault.None or HeaderFault.Crc8))
        {
            if (fault == HeaderFault.Truncated)
            {
                throw new EndOfStreamException();
            }

            throw new InvalidDataException("The frame does not start with a header that reads");
        }

        header = header.Resolve(_info?.SampleRate ?? 0, _info?.BitsPerSample ?? 0);
        // The output has one layout for the whole stream (the setup's), so a frame of another one is not written into it. It is still
        // decoded, since STREAMINFO's MD5 covers every frame, each in its own layout.
        int channels = header.Channels;
        int frameBits = header.BitsPerSample;
        bool isWritten = channels == _context.Setup.Channels && frameBits == _context.Setup.BitsPerSample;
        int bytesPerSample = CanonicalPcm.BytesPerSample(frameBits);

        int n = header.BlockSize;
        if ((long)Math.Max(n, frame.Samples) * channels > FlacDecoder.MaxSamplesPerFrame)
        {
            _isIncomplete = true;
            _context.AddFinding(Severity.Info, "decode.frame-too-large", $"The frame at 0x{frame.Bytes.FileStart:X} has more samples than the {Counts.Number(FlacDecoder.MaxSamplesPerFrame)} over all channels that the largest legal frame holds, so it is not decoded.", FrameNode(frame));
            return 0;
        }

        // The work is charged before it is done (docs/design/decoders.md, "Work instead of samples"): the fixed work of each sample
        // of each channel, and 16 a byte for a frame this decoder reads itself (a walked frame's reading is the parser's).
        long perSample = DecodeWork.ForSample(bytesPerSample);
        _context.AddWork(checked(perSample * channels * n));
        if (!frame.IsWalked)
        {
            _context.AddWork(DecodeWork.PerCodedByte * data.Length);
        }

        int stride = n + SubframeLayout.MetaSlots;
        SampleBuffers lent = frame.IsWalked ? _context.LentBuffers : default;
        bool needsWide = header.BitsPerSample == 32 && header.Assignment != ChannelAssignment.Independent;
        Span<int> narrow;
        Span<long> wide;
        if (!lent.IsEmpty && lent.Stride == stride && lent.Channels == channels && (!needsWide || !lent.Wide.IsEmpty))
        {
            narrow = lent.Narrow;
            wide = lent.Wide;
        }
        else
        {
            Walk(data, header, stride, needsWide);
            narrow = _narrow.AsSpan(0, channels * stride);
            wide = _wide.AsSpan(0, needsWide ? channels * stride : 0);
        }

        if (_output.Length < channels * n)
        {
            _output = new int[channels * n];
        }

        // Each predictor's order is one tap a sample (RFC 9639, sections 9.2.5 and 9.2.6), two in the 64-bit sums, which measured about twice as
        // slow a tap (docs/design/decoders.md, "As built: the work budget"); a verbatim sample is charged the walk's store of it.
        long taps = 0;
        long verbatim = 0;
        for (int c = 0; c < channels; c++)
        {
            Span<int> meta = narrow.Slice((c * stride) + n, SubframeLayout.MetaSlots);
            var type = (SubframeType)meta[SubframeLayout.Type];
            if (type == SubframeType.Verbatim)
            {
                verbatim++;
            }
            else if (type is SubframeType.Fixed or SubframeType.Lpc)
            {
                int order = meta[SubframeLayout.Order];
                int bits = header.BitsPerSample + (header.IsSide(c) ? 1 : 0) - meta[SubframeLayout.WastedBits];
                bool isWide = meta[SubframeLayout.IsWide] != 0 || (type == SubframeType.Lpc && !Prediction.FitsInt(bits, meta[SubframeLayout.Precision], order));
                taps += isWide ? WideTapUnits * order : order;
            }
        }

        _context.AddWork(checked(((DecodeWork.PerTap * taps) + (VerbatimSampleUnits * verbatim)) * n));
        bool isFullWidth = header.BitsPerSample == 32;
        Span<bool> marks = default;
        if (isFullWidth)
        {
            if (_overflowed.Length < channels * n)
            {
                _overflowed = new bool[channels * n];
            }

            marks = _overflowed.AsSpan(0, channels * n);
            marks.Clear();
        }

        bool hasOverflow = false;
        for (int c = 0; c < channels; c++)
        {
            hasOverflow |= Restore(narrow.Slice(c * stride, stride), needsWide ? wide.Slice(c * stride, stride) : default, n, header.BitsPerSample + (header.IsSide(c) ? 1 : 0),
                isFullWidth ? marks.Slice(c * n, n) : default);
        }

        hasOverflow |= Combine(header, narrow, wide, stride, n, marks);

        // The decoded samples must lie within the stream's bit depth (RFC 9639, section 5); a client can pass libFLAC's encoder samples that were not sign-extended (stream_encoder.h).
        // For depths of whole bytes the stored MD5 covers the low bytes (section 8.2); for others the specification hashes the sign-extended sample, which this output is.
        // At 32 bits a value outside the depth is one that did not fit the output, which the reconstruction has marked.
        if (!isFullWidth)
        {
            (isWritten ? _outOfRange : _unwrittenOutOfRange).Confine(_output, n, channels, n, header.BitsPerSample, frame.FirstSample, frame);
        }
        else if (hasOverflow && isWritten)
        {
            CountMarks(marks, channels, n, frame);
        }

        var block = new PcmBlock(frame.FirstSample, n, channels, n, _output.AsSpan(0, channels * n));
        int size = channels * n * bytesPerSample;
        if (_bytes.Length < size)
        {
            _bytes = new byte[size];
        }

        CanonicalPcm.Write(block, frameBits, _bytes);
        _md5.AppendData(_bytes.AsSpan(0, size));
        if (!isWritten)
        {
            WithholdOtherLayout(frame, n);
            return 0;
        }

        _sink ??= _context.DeclareOutput(new PcmFormat(_info?.SampleRate ?? header.SampleRate, channels, frameBits, SampleFormat.Integer) { ChannelLayout = Summary.Layout(channels) });
        if (frame.FollowsGap)
        {
            _context.BreakMeasurements(frame.FirstSample);
        }

        _sink.Write(block);
        return n;
    }

    private void WithholdOtherLayout(in CodedFrame frame, int samples)
    {
        _firstOtherLayout ??= FrameNode(frame);
        _otherLayoutFrames++;
        _otherLayoutSamples += samples;
        if (frame.FirstSample >= 0)
        {
            _context.Withhold(frame.FirstSample, samples, WithholdReason.ModeTransition);
        }
    }

    // Equal in name, offset and length to the parser's node of the frame.
    private static Node FrameNode(in CodedFrame frame)
    {
        MappedBytes bytes = frame.Bytes;
        IReadOnlyList<ByteRange> ranges = bytes.FileRanges();
        return new Node(frame.NodeName, bytes.FileStart, bytes.FileEnd - bytes.FileStart) { Ranges = ranges.Count > 1 ? ranges : null };
    }

    // The frame was not walked into buffers the session lent, so the same walk runs here, into buffers of this decoder.
    private void Walk(ReadOnlySpan<byte> data, in FrameHeader header, int stride, bool needsWide)
    {
        int channels = header.Channels;
        if (_narrow.Length < channels * stride)
        {
            _narrow = new int[channels * stride];
        }

        if (needsWide && _wide.Length < channels * stride)
        {
            _wide = new long[channels * stride];
        }

        var bits = new BitCursor(data);
        bits.Skip(header.Length * 8);
        for (int c = 0; c < channels; c++)
        {
            var samples = new SubframeSamples(_narrow.AsSpan(c * stride, stride), needsWide ? _wide.AsSpan(c * stride, stride) : default);
            SubframeFacts facts = SubframeSyntax.Read(ref bits, header.BlockSize, header.BitsPerSample, header.IsSide(c), samples);
            if (facts.Fault == SubframeFault.Overrun)
            {
                throw new EndOfStreamException();
            }

            if (facts.Fault != SubframeFault.None)
            {
                throw new InvalidDataException(State.Describe(facts.Fault, c, facts.FaultValue));
            }
        }
    }

    // Rebuilds one channel in place: the predictor, then the wasted bits. For a channel of 32 bits, `marks` is its samples' flags: set where the value
    // did not fit 32 bits, and returned true. A side channel of 33 bits keeps its exact value in the wide plane.
    private bool Restore(Span<int> narrow, Span<long> wide, int n, int sampleBits, Span<bool> marks)
    {
        Span<int> meta = narrow[n..];
        var type = (SubframeType)meta[SubframeLayout.Type];
        int order = meta[SubframeLayout.Order];
        int wasted = meta[SubframeLayout.WastedBits];
        bool isWide = meta[SubframeLayout.IsWide] != 0;
        int bits = sampleBits - wasted;
        if (isWide)
        {
            Span<long> d = wide[..n];
            switch (type)
            {
                case SubframeType.Constant:
                    d.Fill(d[0]);
                    break;
                case SubframeType.Fixed:
                    Prediction.RestoreFixed(d, order, n);
                    break;
                case SubframeType.Lpc:
                    Prediction.RestoreLpc(d, meta.Slice(SubframeLayout.Coefficients, order), order, meta[SubframeLayout.Shift], n);
                    break;
            }

            if (wasted > 0)
            {
                for (int i = 0; i < n; i++)
                {
                    d[i] <<= wasted;
                }
            }

            return false;
        }

        Span<int> samples = narrow[..n];
        bool hasOverflow = false;
        switch (type)
        {
            case SubframeType.Constant:
                samples.Fill(samples[0]);
                break;
            case SubframeType.Fixed:
                Prediction.RestoreFixed(samples, order, n);
                if (!marks.IsEmpty)
                {
                    hasOverflow = MarkOverflows(samples, Prediction.FixedCoefficients(order), order, 0, n, false, marks);
                }

                break;
            case SubframeType.Lpc:
                int precision = meta[SubframeLayout.Precision];
                Span<int> coefficients = meta.Slice(SubframeLayout.Coefficients, order);
                int shift = meta[SubframeLayout.Shift];
                bool isNarrow = Prediction.FitsInt(bits, precision, order);
                bool hasWrapped = Prediction.RestoreLpc(samples, coefficients, order, shift, n, isNarrow);
                // A 32-bit sum does not tell that it wrapped. None did where every sample keeps to its bits (fewer than 32 here): each sum is then below
                // 2^31 and each prediction too small for a value that wrapped to come back inside them.
                if (!marks.IsEmpty && (hasWrapped || (isNarrow && !KeepsToBits(samples, bits))))
                {
                    hasOverflow = MarkOverflows(samples, coefficients, order, shift, n, isNarrow, marks);
                }

                break;
        }

        if (wasted > 0)
        {
            if (!marks.IsEmpty && !KeepsToBits(samples, bits))
            {
                for (int i = 0; i < n; i++)
                {
                    if ((samples[i] << wasted) >> wasted != samples[i])
                    {
                        marks[i] = true;
                        hasOverflow = true;
                    }
                }
            }

            for (int i = 0; i < n; i++)
            {
                samples[i] <<= wasted;
            }
        }

        return hasOverflow;
    }

    // Whether every sample, before the shift by the wasted bits, is a value of `bits` bits (fewer than 32).
    private static bool KeepsToBits(ReadOnlySpan<int> samples, int bits) => samples.IndexOfAnyExceptInRange(-(1 << (bits - 1)), (1 << (bits - 1)) - 1) < 0;

    // Sums the prediction a second time: for every fixed subframe of 32 bits, and for a linear one where a sample wrapped or may have.
    private bool MarkOverflows(ReadOnlySpan<int> samples, ReadOnlySpan<int> coefficients, int order, int shift, int n, bool isNarrow, Span<bool> marks)
    {
        _context.AddWork(checked(DecodeWork.PerTap * order * n));
        return Prediction.MarkOverflows(samples, coefficients, order, shift, n, isNarrow, marks);
    }

    private void CountMarks(ReadOnlySpan<bool> marks, int channels, int n, in CodedFrame frame)
    {
        for (int c = 0; c < channels; c++)
        {
            for (int i = 0; i < n; i++)
            {
                if (marks[(c * n) + i])
                {
                    _outOfRange.Add(frame.FirstSample + i, c, frame);
                }
            }
        }
    }

    // Undoes the channel assignment and writes the planar output (RFC 9639, section 9.2.3 for the side channel's extra bit). With `marks` (32 bits per
    // sample), an output that did not fit 32 bits is marked, and the answer is true.
    // Compiled optimized at the first call and not tiered (docs/development.md, "Hot loops and tiering").
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private bool Combine(in FrameHeader header, Span<int> narrow, Span<long> wide, int stride, int n, Span<bool> marks)
    {
        int channels = header.Channels;
        Span<int> output = _output;
        if (header.Assignment == ChannelAssignment.Independent)
        {
            for (int c = 0; c < channels; c++)
            {
                narrow.Slice(c * stride, n).CopyTo(output.Slice(c * n, n));
            }

            return false;
        }

        int second = stride;
        bool firstIsWide = !wide.IsEmpty && narrow[n + SubframeLayout.IsWide] != 0;
        bool secondIsWide = !wide.IsEmpty && narrow[stride + n + SubframeLayout.IsWide] != 0;
        for (int i = 0; i < n; i++)
        {
            long a = firstIsWide ? wide[i] : narrow[i];
            long b = secondIsWide ? wide[second + i] : narrow[second + i];
            switch (header.Assignment)
            {
                case ChannelAssignment.LeftSide:
                    output[i] = (int)a;
                    output[n + i] = (int)(a - b);
                    break;
                case ChannelAssignment.SideRight:
                    output[i] = (int)(a + b);
                    output[n + i] = (int)b;
                    break;
                default:
                    long mid = (a << 1) | (b & 1);
                    output[i] = (int)((mid + b) >> 1);
                    output[n + i] = (int)((mid - b) >> 1);
                    break;
            }
        }

        // A second pass, so that the loop above costs no more for the depths that cannot leave their output.
        bool hasOverflow = false;
        for (int i = 0; i < n && !marks.IsEmpty; i++)
        {
            (long left, long right) = Undo(header.Assignment, firstIsWide ? wide[i] : narrow[i], secondIsWide ? wide[second + i] : narrow[second + i]);
            if (left != (int)left || right != (int)right)
            {
                marks[i] |= left != (int)left;
                marks[n + i] |= right != (int)right;
                hasOverflow = true;
            }
        }

        return hasOverflow;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static (long Left, long Right) Undo(ChannelAssignment assignment, long a, long b)
    {
        switch (assignment)
        {
            case ChannelAssignment.LeftSide:
                return (a, a - b);
            case ChannelAssignment.SideRight:
                return (a + b, b);
            default:
                long mid = (a << 1) | (b & 1);
                return ((mid + b) >> 1, (mid - b) >> 1);
        }
    }

    public IReadOnlyList<ChecksumResult> Finish(DecodeEnd end)
    {
        int streamBits = _context.Setup.BitsPerSample;
        _outOfRange.Report(_context, "flac.sample-out-of-range", streamBits, _info?.BitsPerSample == streamBits ? "STREAMINFO states" : "the frames state", "frame");
        if (_firstOtherLayout is { } first)
        {
            string hashed = _configuration is null || StreamInfoBlock.IsMd5Unknown(_configuration.Span) ? "decoded, but not written or measured" : "decoded and in the MD5, but not written or measured";
            _context.AddFinding(Severity.Warning, "flac.layout-changed",
                $"From the frame at 0x{first.Offset:X} on, {Counts.Of(_otherLayoutFrames, "frame has", "frames have")} another channel count or bit depth than the output's {Counts.Of(_context.Setup.Channels, "channel", "channels")} of {Counts.Number(streamBits)} bits: {Counts.Of(_otherLayoutSamples, "sample", "samples")} per channel {Counts.Agree(_otherLayoutSamples, "is", "are")} {hashed}.",
                first);
        }

        if (!end.IsComplete || _isIncomplete || _configuration is null || StreamInfoBlock.IsMd5Unknown(_configuration.Span))
        {
            return [];
        }

        Span<byte> computed = stackalloc byte[Md5.HashLength];
        _md5.GetHashAndReset(computed);
        ReadOnlySpan<byte> stored = StreamInfoBlock.Md5(_configuration.Span);
        bool matches = computed.SequenceEqual(stored);
        if (!matches)
        {
            _context.AddFinding(Severity.Warning, "flac.md5-mismatch",
                $"The MD5 of the decoded audio is {Convert.ToHexStringLower(computed)}, but STREAMINFO stores {Convert.ToHexStringLower(stored)}: the audio differs from what the encoder read.",
                Nodes.Md5Field(_configuration));
        }

        return [new ChecksumResult(ChecksumNames.StreamInfoMd5, 1, matches ? 0 : 1)];
    }
}
