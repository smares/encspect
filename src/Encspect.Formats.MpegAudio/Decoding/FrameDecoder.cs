using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Encspect.Core;

namespace Encspect.Formats.MpegAudio.Decoding;

internal sealed class FrameDecoder : IFrameDecoder
{
    // Per output sample of each channel, besides the fixed DecodeWork.ForSample: requantization 2, stereo processing 1, the 36-point inverse transform 10, the window and
    // overlap 2 and the polyphase synthesis 26 in Layer III; requantization 2, stereo 1 and synthesis 26 in Layers I and II (docs/design/lossy-decoders.md, "Work units per format").
    internal const long Layer3StageUnits = 41;
    internal const long Layer12StageUnits = 29;

    // Per Layer III frame whatever its length (the Huffman tables' setup, the reservoir and the granule loops): about 5 microseconds a frame, which a frame of one granule and one
    // channel (576 samples) pays over a third of its time for (docs/design/decoders.md, "As built: the MPEG audio and GSM 6.10 weights raised (2026-12-21)").
    internal const long Layer3FrameUnits = 30_000;

    // Per output sample of each channel of a multichannel stream, besides the Layer II stages: the copies, prediction, dematrixing and de-normalization.
    internal const long MultichannelStageUnits = 8;

    // The samples withheld after a gap: the first granule and 480 samples of the next in Layer III (the overlap and the synthesis history), 480 in Layers I and II.
    internal const int Layer3WithheldAfterGap = 576 + 480;
    internal const int Layer12WithheldAfterGap = 480;

    // A multichannel stream's prediction (13818-3 2.5.3.2.1.3) reads subband samples up to 9 slots before the first frame's start (delay compensation 7 and prediction offset 2),
    // which a reset clears; a subband slot reaches the output for 16 slots of the synthesis window, so 9 slots of 32 samples are withheld beyond the Layer II span (768 in all).
    internal const int MultichannelWithheldAfterGap = Layer12WithheldAfterGap + 9 * 32;

    private enum State
    {
        // Nothing has been decoded: the state is the start of a stream's, and nothing is withheld.
        Fresh,
        Valid,

        // A unit before this one was lost: the state is reset and the output that depends on it is withheld.
        Lost,
    }

    private const int MaxFrameSamples = 1152;

    private readonly DecodeContext _context;
    private readonly MpegHeader _stream;

    // A free-format Layer II stream whose allocation tables follow its real bitrate, as the parser decided.
    private readonly bool _usesRealBitrateTables;
    private readonly int _channels;
    private readonly int _sampleRate;
    private readonly GranuleSyntax[] _granules = new GranuleSyntax[4];
    private readonly float[] _overlap = new float[2 * 9 * 32];
    private readonly int[] _previousType = new int[2];
    private readonly int[] _previousLongBands = new int[2];
    private readonly float[] _history = new float[Polyphase.HistoryLength];
    private readonly float[] _lins = new float[Polyphase.ScratchLength];
    private readonly float[] _lines = new float[2 * 576];
    private readonly float[] _reorder = new float[576];
    private readonly float[][] _scale = [new float[40], new float[40]];
    private readonly byte[] _positions = new byte[40];
    private readonly float[] _interleaved = new float[2 * MaxFrameSamples];
    private readonly float[] _planar;
    private readonly MultichannelPlan? _plan;
    private readonly MultichannelDecoder? _multichannel;
    private readonly Layer12Scale _layer12 = new();
    private State _state = State.Fresh;
    private int _withheldLeft;

    // The de-emphasis (DeEmphasis): the coefficients of the two curves at the stream's rate (fitted when a frame first names the curve), the curve the last frame named
    // (0 for none), and the filter's state for each output channel, which a gap, a frame that is not decoded and a change of curve start again from zero. A change between
    // mono and two channels frames does not: each output channel's signal continues through it.
    private DeEmphasis.Section? _microseconds5015;
    private DeEmphasis.Section? _ccittJ17;
    private readonly double[] _deemphasisState = new double[6];
    private int _deemphasis;

    // The samples after a unit whose CRC failed that the measurements leave out: the state the unit left (overlap, synthesis history, prediction) is kept and gives
    // what a gap's reset gives, so the span is the after-gap one (docs/design/damaged-units.md).
    private int _dependentLeft;

    // The same two spans for the second channel of the frames, whose state only a frame with two channels advances (each channel keeps its own, see Polyphase.Granule), so
    // mono frames do not use them up. Positions cannot be withheld for one channel alone, so both channels are.
    private int _withheldSecondLeft;
    private int _dependentSecondLeft;
    private WithholdReason _dependentReason;
    private IPcmSink? _sink;

    public FrameDecoder(DecodeContext context, MpegHeader stream, int channels, MultichannelPlan? plan, bool usesRealBitrateTables = false)
    {
        _usesRealBitrateTables = usesRealBitrateTables;
        _context = context;
        _stream = stream;
        _plan = plan;
        _multichannel = plan is null ? null : new MultichannelDecoder(plan, usesRealBitrateTables);
        _channels = plan?.Channels ?? Math.Clamp(channels, 1, 2);
        _sampleRate = stream.SampleRate;
        _planar = new float[_channels * MaxFrameSamples];
    }

    public int Decode(in CodedFrame frame)
    {
        ReadOnlySpan<byte> bytes = frame.Bytes.Span;
        if (bytes.Length < 4)
        {
            throw new InvalidDataException("The frame is shorter than its header");
        }

        var header = new MpegHeader(BinaryPrimitives.ReadUInt32BigEndian(bytes));
        if (!header.IsValid || !header.IsSameStream(_stream))
        {
            throw new InvalidDataException("The frame's version, layer or sample rate differs from the stream's");
        }

        SampleBuffers lent = _context.LentBuffers;
        int frameChannels = header.IsMono ? 1 : 2;
        if (_plan is not null && (header.Layer != 2 || !header.IsMpeg1 || header.IsMono))
        {
            throw new InvalidDataException("The frame is not a Layer II frame of MPEG-1 stereo, which the multichannel extension needs");
        }

        if (lent.IsEmpty || lent.Channels < (_plan is null ? frameChannels : 6) || lent.Stride < LentLayout.PerChannel)
        {
            throw new InvalidDataException("The frame was not walked into the lent buffers");
        }

        _context.CancellationToken.ThrowIfCancellationRequested();
        int samples = header.Samples;
        // Also before the first frame that decodes: a lost or failed first frame leaves the state the next one needs as unknown as any other.
        if (frame.FollowsGap)
        {
            Reset();
            _state = State.Lost;
        }

        bool isLayer3 = header.Layer == 3;
        int unavailable = isLayer3 ? lent.Narrow[LentLayout.FlagsIndex] & LentLayout.MainDataUnavailable : 0;
        int deemphasis = DeEmphasis.Names(header.EmphasisBits) ? header.EmphasisBits : 0;
        _context.AddWork(checked(((DecodeWork.ForSample(4) + (isLayer3 ? Layer3StageUnits : Layer12StageUnits) + (_plan is null ? 0 : MultichannelStageUnits) + (deemphasis == 0 ? 0 : DeEmphasis.UnitsPerSample)) * samples * _channels) + (isLayer3 ? Layer3FrameUnits : 0)));
        if (unavailable != 0)
        {
            // The frame's main data are not available: nothing is decoded, and the output after it depends on state it would have left, also at the start of a stream
            // (a track split from a continuous stream), so the next frame that decodes withholds the first granule and the history.
            _context.Withhold(frame.FirstSample, samples, WithholdReason.MainDataUnavailable);
            Reset();
            _state = State.Lost;

            return 0;
        }

        if (deemphasis != _deemphasis)
        {
            // The curve changes with the header's field, so the filter starts from rest.
            Array.Clear(_deemphasisState);
            _deemphasis = deemphasis;
        }

        if (_state == State.Lost)
        {
            _withheldLeft = isLayer3 ? Layer3WithheldAfterGap : _plan is null ? Layer12WithheldAfterGap : MultichannelWithheldAfterGap;
            _withheldSecondLeft = _withheldLeft;
            _state = State.Valid;
        }
        else
        {
            _state = State.Valid;
        }

        if (_multichannel is not null)
        {
            _multichannel.Decode(header, bytes, frame.FirstSample, lent.Narrow, lent.Stride, _planar, MaxFrameSamples);
        }
        else if (isLayer3)
        {
            DecodeLayer3(header, bytes, lent, frameChannels);
        }
        else
        {
            DecodeLayer12(header, bytes, lent, frameChannels);
        }

        int written = Write(frame, samples, frameChannels);
        if (frame.Doubt is { } doubt)
        {
            _dependentReason = doubt;
            _dependentLeft = isLayer3 ? Layer3WithheldAfterGap : _plan is null ? Layer12WithheldAfterGap : MultichannelWithheldAfterGap;
            // Whatever channels the frame reads: its header may be what is wrong, and in a stream of mono and stereo frames the second channel's state is from before it then.
            _dependentSecondLeft = _dependentLeft;
        }

        return written;
    }

    // The core stage for a decoder that builds on the core (mp3PRO): decodes a Layer III frame from the lent buffers into planar floats at full scale 1.0, at the stream's
    // channel count, in Planar (stride MaxFrameSamples). It writes, charges and withholds nothing. A gap before the frame starts the state again; a frame whose main data
    // are not available leaves the state as a lost one and returns false.
    internal bool DecodeCore(in CodedFrame frame, out int frameChannels)
    {
        ReadOnlySpan<byte> bytes = frame.Bytes.Span;
        if (bytes.Length < 4)
        {
            throw new InvalidDataException("The frame is shorter than its header");
        }

        var header = new MpegHeader(BinaryPrimitives.ReadUInt32BigEndian(bytes));
        if (!header.IsValid || !header.IsSameStream(_stream) || header.Layer != 3)
        {
            throw new InvalidDataException("The frame's version, layer or sample rate differs from the stream's");
        }

        SampleBuffers lent = _context.LentBuffers;
        frameChannels = header.IsMono ? 1 : 2;
        if (lent.IsEmpty || lent.Channels < frameChannels || lent.Stride < LentLayout.PerChannel)
        {
            throw new InvalidDataException("The frame was not walked into the lent buffers");
        }

        _context.CancellationToken.ThrowIfCancellationRequested();
        // Also before the first frame that decodes: a lost or failed first frame leaves the state the next one needs as unknown as any other.
        if (frame.FollowsGap)
        {
            Reset();
            _state = State.Lost;
        }

        if ((lent.Narrow[LentLayout.FlagsIndex] & LentLayout.MainDataUnavailable) != 0)
        {
            Reset();
            _state = State.Lost;
            return false;
        }

        int deemphasis = DeEmphasis.Names(header.EmphasisBits) ? header.EmphasisBits : 0;
        if (deemphasis != _deemphasis)
        {
            Array.Clear(_deemphasisState);
            _deemphasis = deemphasis;
        }

        _state = State.Valid;
        DecodeLayer3(header, bytes, lent, frameChannels);
        ToPlanar(header.Samples, frameChannels);
        ApplyDeEmphasis(header.Samples);
        return true;
    }

    private void ToPlanar(int samples, int frameChannels)
    {
        int stride = MaxFrameSamples;
        for (int n = 0; n < samples; n++)
        {
            if (_channels == frameChannels)
            {
                for (int c = 0; c < _channels; c++)
                {
                    _planar[(c * stride) + n] = _interleaved[(n * frameChannels) + c];
                }
            }
            else if (_channels == 2)
            {
                float value = _interleaved[n];
                _planar[n] = value;
                _planar[stride + n] = value;
            }
            else
            {
                _planar[n] = (_interleaved[2 * n] + _interleaved[(2 * n) + 1]) * 0.5f;
            }
        }
    }

    private void ApplyDeEmphasis(int samples)
    {
        if (_deemphasis == 0)
        {
            return;
        }

        DeEmphasis.Section section;
        if (_deemphasis == DeEmphasis.CcittJ17)
        {
            section = _ccittJ17 ??= DeEmphasis.Create(DeEmphasis.CcittJ17, _sampleRate);
        }
        else
        {
            section = _microseconds5015 ??= DeEmphasis.Create(DeEmphasis.Microseconds5015, _sampleRate);
        }

        for (int c = 0; c < _channels; c++)
        {
            DeEmphasis.Apply(_planar.AsSpan(c * MaxFrameSamples, samples), section, ref _deemphasisState[c]);
        }
    }

    internal float[] Planar => _planar;

    internal const int PlanarStride = MaxFrameSamples;

    // Starts the state again, as after a gap.
    internal void Restart()
    {
        Reset();
        _state = State.Lost;
    }

    public IReadOnlyList<ChecksumResult> Finish(DecodeEnd end) => [];

    private void Reset()
    {
        Array.Clear(_overlap);
        Array.Clear(_previousType);
        Array.Clear(_previousLongBands);
        Array.Clear(_history);
        Array.Clear(_deemphasisState);
        _multichannel?.Reset();
        _withheldLeft = 0;
        _dependentLeft = 0;
        _withheldSecondLeft = 0;
        _dependentSecondLeft = 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void DecodeLayer3(MpegHeader header, ReadOnlySpan<byte> bytes, SampleBuffers lent, int channels)
    {
        int count = Layer3Syntax.ReadSideInfo(bytes, header, _granules, out int granuleChannels, out _);
        if (count < 0)
        {
            throw new InvalidDataException("The side information breaks");
        }

        int granules = granuleChannels / channels;
        bool isMidSide = header.ChannelModeBits == 1 && (header.ModeExtension & 2) != 0;
        bool isIntensity = header.ChannelModeBits == 1 && (header.ModeExtension & 1) != 0;
        Span<float> lines = _lines;
        for (int g = 0; g < granules; g++)
        {
            lines.Clear();
            for (int ch = 0; ch < channels; ch++)
            {
                ref readonly GranuleSyntax gr = ref _granules[(g * channels) + ch];
                ReadOnlySpan<int> block = lent.Narrow.Slice((ch * lent.Stride) + (g * LentLayout.GranuleStride), LentLayout.GranuleStride);
                Layer3Kernels.Scalefactors(gr, block.Slice(LentLayout.ScalefactorOffset, LentLayout.Scalefactors), isMidSide, _scale[ch]);
                Layer3Kernels.Requantize(gr, block[..LentLayout.Values], _scale[ch], lines.Slice(576 * ch, 576));
            }

            if (channels == 2)
            {
                if (isIntensity)
                {
                    ReadOnlySpan<int> rightBlock = lent.Narrow.Slice(lent.Stride + (g * LentLayout.GranuleStride) + LentLayout.PositionOffset, LentLayout.Scalefactors);
                    for (int i = 0; i < 40; i++)
                    {
                        _positions[i] = (byte)rightBlock[i];
                    }

                    Layer3Kernels.IntensityStereo(header, _granules[g * 2], _granules[(g * 2) + 1], lines[..576], lines.Slice(576, 576), _positions, isMidSide);
                }
                else if (isMidSide)
                {
                    Layer3Kernels.MidSide(lines[..576], lines.Slice(576, 576), 576);
                }
            }

            for (int ch = 0; ch < channels; ch++)
            {
                ref readonly GranuleSyntax gr = ref _granules[(g * channels) + ch];
                Span<float> channelLines = lines.Slice(576 * ch, 576);
                int longBands = gr.MixedBlock != 0 ? 2 : 0;
                int antialiasBands = 31;
                if (gr.ShortBandCount != 0)
                {
                    antialiasBands = longBands - 1;
                    ReadOnlySpan<byte> widths = Layer3Syntax.BandWidths(gr);
                    int reorderFrom = 0;
                    for (int band = 0; band < gr.LongBandCount; band++)
                    {
                        reorderFrom += widths[band];
                    }

                    Layer3Kernels.Reorder(channelLines[reorderFrom..], _reorder, widths[gr.LongBandCount..]);
                }

                Layer3Kernels.Antialias(channelLines, antialiasBands);
                // After a mono stretch the right channel's overlap, and the block type and long bands it was made with, are the ones the last stereo frame left, as in minimp3, which the PCM cross-check follows.
                Layer3Kernels.ImdctGranule(channelLines, _overlap.AsSpan(ch * 9 * 32, 9 * 32), gr.BlockType, longBands, _previousType[ch], _previousLongBands[ch]);
                _previousType[ch] = gr.BlockType;
                _previousLongBands[ch] = longBands;
                Layer3Kernels.ChangeSign(channelLines);
            }

            Polyphase.Granule(_history, lines, 18, channels, _interleaved.AsSpan(g * 576 * channels), _lins);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void DecodeLayer12(MpegHeader header, ReadOnlySpan<byte> bytes, SampleBuffers lent, int channels)
    {
        if (_usesRealBitrateTables)
        {
            header = header.WithFrameLength(bytes.Length);
        }

        if (!_layer12.Read(header, bytes))
        {
            throw new InvalidDataException("The allocation and scalefactors run past the frame");
        }

        int parts = header.Layer == 1 ? 1 : 3;
        Span<float> lines = _lines;
        for (int part = 0; part < parts; part++)
        {
            lines.Clear();
            for (int ch = 0; ch < channels; ch++)
            {
                for (int band = 0; band < _layer12.TotalBands; band++)
                {
                    int entry = (2 * band) + ch;
                    int ba = _layer12.ScalefactorAllocation[entry];
                    // minimp3 scales a Layer I frame's twelve slots by the third scalefactor of each entry, which repeats the first.
                    int index = _layer12.Scalefactor[(entry * 3) + (header.Layer == 1 ? 2 : part)];
                    float scale = index == 0 ? 0 : Layer12Dequantizer.Scale(ba, index - 1);
                    ReadOnlySpan<int> codes = lent.Narrow.Slice((ch * lent.Stride) + (((part * 32) + band) * 12), 12);
                    Span<float> destination = lines.Slice((576 * ch) + (band * 18), 12);
                    for (int k = 0; k < 12; k++)
                    {
                        destination[k] = (float)codes[k] * scale;
                    }
                }
            }

            Polyphase.Granule(_history, lines, 12, channels, _interleaved.AsSpan(part * 384 * channels), _lins);
        }
    }

    // The part of a frame's samples that a span still covers, taken off the span.
    private static int Take(ref int left, int samples)
    {
        int taken = Math.Min(left, samples);
        left -= taken;
        return taken;
    }

    // Writes the frame's samples to the sink as planar floats at the stream's channel count, leaving out the span after a gap (Withhold). Returns the samples written.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private int Write(in CodedFrame frame, int samples, int frameChannels)
    {
        int withheld = Take(ref _withheldLeft, samples);
        if (frameChannels == 2)
        {
            withheld = Math.Max(withheld, Take(ref _withheldSecondLeft, samples));
        }

        if (withheld > 0)
        {
            _context.Withhold(frame.FirstSample, withheld, WithholdReason.AfterGap);
        }

        // Both spans count from the frame's start, so where they overlap the larger one is withheld, not their sum.
        int dependent = Take(ref _dependentLeft, samples);
        if (frameChannels == 2)
        {
            dependent = Math.Max(dependent, Take(ref _dependentSecondLeft, samples));
        }

        int count = samples - withheld;
        int stride = MaxFrameSamples;
        if (_multichannel is null)
        {
            ToPlanar(samples, frameChannels);
        }

        // Also over the samples that are withheld or not written, so the state is the one the stream's samples before the next frame leave.
        ApplyDeEmphasis(samples);

        if (count == 0)
        {
            return 0;
        }

        if (dependent > withheld)
        {
            _context.WithholdFromMeasurements(frame.FirstSample + withheld, dependent - withheld, _dependentReason);
        }

        if (withheld > 0)
        {
            for (int c = 0; c < _channels; c++)
            {
                _planar.AsSpan((c * stride) + withheld, count).CopyTo(_planar.AsSpan(c * stride, count));
            }
        }

        _sink ??= _context.DeclareOutput(new PcmFormat(_sampleRate, _channels, 32, SampleFormat.Float32)
        {
            ChannelLayout = _plan?.Layout ?? (_channels == 1 ? ChannelLayouts.Mono : _stream.ChannelModeBits == 2 ? ChannelLayouts.Discrete(2) : ChannelLayouts.Stereo),
        });
        _sink.Write(new PcmBlock(frame.FirstSample + withheld, count, _channels, stride, _planar));
        return count;
    }
}

// The scale of a Layer I or II sample code (minimp3's g_deq_L12): 2^-20 over the quantizer's level count, with the third roots of 2 the scalefactor index adds.
internal static class Layer12Dequantizer
{
    private static readonly float[] Dequantizer = Create();

    private static float[] Create()
    {
        ReadOnlySpan<int> levels = [3, 7, 15, 31, 63, 127, 255, 511, 1023, 2047, 4095, 8191, 16383, 32767, 65535, 3, 5, 9];
        var table = new float[levels.Length * 3];
        float first = 9.53674316e-07f;
        float second = 7.56931807e-07f;
        float third = 6.00777173e-07f;
        for (int i = 0; i < levels.Length; i++)
        {
            table[(3 * i) + 0] = Divide(first, levels[i]);
            table[(3 * i) + 1] = Divide(second, levels[i]);
            table[(3 * i) + 2] = Divide(third, levels[i]);
        }

        return table;
    }

    private static float Divide(float value, int divisor) => value / divisor;

    // ba: the quantizer (2 to 19), index: the scalefactor index 0 to 63.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static float Scale(int ba, int index) => Dequantizer[Math.Clamp((ba * 3) - 6 + (index % 3), 0, Dequantizer.Length - 1)] * (1 << 21 >> (index / 3));
}
