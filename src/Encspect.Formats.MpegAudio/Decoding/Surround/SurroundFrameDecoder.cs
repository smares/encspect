using System.Buffers.Binary;
using Encspect.Core;
using Encspect.Formats.MpegAudio.Surround;

namespace Encspect.Formats.MpegAudio.Decoding;

internal sealed class SurroundFrameDecoder : IFrameDecoder
{
    // The work units (docs/design/mp3-surround.md, "Cost"): per core sample and channel the core's; per output sample and channel the synthesis's and the write's.
    internal const long CoreUnits = FrameDecoder.Layer3StageUnits;
    internal const long SynthesisUnits = 48;

    private const int FrameSamples = 2 * SurroundSynthesis.SetSamples;
    private const int Channels = SurroundSynthesis.Channels;

    private readonly DecodeContext _context;
    private readonly MpegHeader _stream;
    private readonly SurroundPlan _plan;
    private readonly FrameDecoder _core;
    private readonly float[] _planar = new float[Channels * FrameSamples];
    private readonly SurroundData _data = new();
    private readonly SurroundBase _basis = new();
    private SurroundSynthesis _synthesis;
    private SurroundConfig? _config;
    private IPcmSink? _sink;

    // After any damage the measurements leave out everything to the end of the stream, under the first reason.
    private WithholdReason? _damage;

    // Whether an element has been applied, and, where frames without one came before it, the position from which the output holds nothing of theirs.
    private bool _isStarted;
    private bool _hadOff;
    private long _cleanFrom;

    // The frames after lost ones that are decoded but not written, whose output depends on the core's state before the loss, and the same over two-channel frames for the
    // second channel's state, which mono frames leave as it was.
    private int _skip;
    private int _skipSecond;
    private bool _isFresh = true;
    private bool _isPrimed;
    private uint _noise;

    public int CoreNoiseSeed
    {
        init => _noise = (uint)value;
    }

    public SurroundFrameDecoder(DecodeContext context, MpegHeader stream, SurroundPlan plan)
    {
        _context = context;
        _stream = stream;
        _plan = plan;
        _core = new FrameDecoder(context, stream, 2, null);
        _synthesis = new SurroundSynthesis(stream.SampleRate);
    }

    public IReadOnlyList<ChecksumResult> Finish(DecodeEnd end) => [];

    public int Decode(in CodedFrame frame)
    {
        _context.CancellationToken.ThrowIfCancellationRequested();
        var header = new MpegHeader(BinaryPrimitives.ReadUInt32BigEndian(frame.Bytes.Span));
        bool isTwoChannel = !header.IsMono;
        _context.AddWork((CoreUnits * FrameSamples * (isTwoChannel ? 2 : 1)) + ((SynthesisUnits + DecodeWork.ForSample(4)) * FrameSamples * Channels));

        ApplyInfoElement(header);
        if (!_core.DecodeCore(frame, out _))
        {
            _context.Withhold(frame.FirstSample, FrameSamples, WithholdReason.MainDataUnavailable);
            Lose();
            return 0;
        }

        if (_noise != 0)
        {
            AddCoreNoise(_core.Planar);
        }

        if (frame.FollowsGap && !_isFresh)
        {
            Lose();
        }

        _isFresh = false;
        bool isApplied = Synthesize(header);
        bool isElementFailed = Record is { Status: SurroundStatus.CrcFailed };
        if (frame.FailsChecksum || (isElementFailed && _isStarted))
        {
            _damage ??= WithholdReason.ChecksumFailed;
        }

        bool isSkippedSecond = isTwoChannel && Step(ref _skipSecond);
        if (Step(ref _skip) | isSkippedSecond)
        {
            _context.Withhold(frame.FirstSample, FrameSamples, WithholdReason.AfterGap);
            return 0;
        }

        Measure(frame.FirstSample, isApplied, isElementFailed ? WithholdReason.ChecksumFailed : WithholdReason.NoSurroundElement);
        _sink ??= _context.DeclareOutput(new PcmFormat(_stream.SampleRate, Channels, 32, SampleFormat.Float32) { ChannelLayout = ChannelLayouts.FromWaveMask(0x3F, Channels) });
        _sink.Write(new PcmBlock(frame.FirstSample, FrameSamples, Channels, FrameSamples, _planar));
        return FrameSamples;
    }

    // Leaves out of the measurements what is not the stream's six channels: everything after damage, the downmix of the frames without a usable element, and the samples after
    // those that still hold some of it (the overlap of a set and the delay of the back channels).
    private void Measure(long firstSample, bool isApplied, WithholdReason off)
    {
        if (!isApplied)
        {
            if (_isStarted)
            {
                _damage ??= off;
            }

            _hadOff = true;
        }
        else if (!_isStarted)
        {
            _isStarted = true;
            _cleanFrom = _hadOff ? firstSample + FrameSamples + _synthesis.BackDelay : 0;
        }

        if (_damage is { } reason)
        {
            _context.WithholdFromMeasurements(firstSample, FrameSamples, reason);
        }
        else if (!isApplied)
        {
            _context.WithholdFromMeasurements(firstSample, FrameSamples, off);
        }
        else if (firstSample < _cleanFrom)
        {
            _context.WithholdFromMeasurements(firstSample, Math.Min(FrameSamples, _cleanFrom - firstSample), WithholdReason.NoSurroundElement);
        }
    }

    // Before the first audio frame: the element of an Info frame goes through the synthesis with the two silent sets the frame codes, whose output is dropped, as
    // Fraunhofer's decoder gives a frame of silence (1,152 samples) that is no audio of the stream. Its parameters, such as the active channels, hold on from there.
    private void ApplyInfoElement(MpegHeader header)
    {
        if (_isPrimed)
        {
            return;
        }

        _isPrimed = true;
        if (header.IsMono || _plan.Scan.InfoElement is not { } record)
        {
            return;
        }

        SurroundData data = _data;
        _basis.Known = 0;
        SurroundSyntax.Read(_plan.Store.Span(record.Data, record.Bytes), null, _basis, data);
        if (data is not { Error: SurroundError.None, HasLevels: true, Config.IsAccepted: true })
        {
            return;
        }

        _context.AddWork(SynthesisUnits * FrameSamples * Channels);
        _config = data.Config;
        ReadOnlySpan<float> silence = stackalloc float[SurroundSynthesis.SetSamples];
        for (int set = 0; set < 2; set++)
        {
            _synthesis.Synthesize(silence, silence, data.Indices.AsSpan(SurroundSyntax.Index(set, 0, 0), SurroundSyntax.LevelParameters * SurroundSyntax.Bands),
                data.Active[set], data.Config!.Gain, _planar, FrameSamples);
        }
    }

    private SurroundRecord? Record => _plan.Current >= 0 && _plan.Current < _plan.Scan.Records.Count ? _plan.Scan.Records[_plan.Current] : null;

    // The frame's two sets through the synthesis: with the element's levels where the parser decided it applies, else as the downmix. Returns whether it was applied.
    private bool Synthesize(MpegHeader header)
    {
        bool isApplied = false;
        SurroundData data = _data;
        if (!header.IsMono && Record is { Decision: SurroundDecision.Decoded } record)
        {
            if (record.Base >= 0)
            {
                _basis.CopyFrom(_plan.Scan.Bases[record.Base]);
            }
            else
            {
                _basis.Known = 0;
            }

            SurroundSyntax.Read(_plan.Store.Span(record.Data, record.Bytes), record.Configuration < 0 ? null : _plan.Scan.Configurations[record.Configuration], _basis, data);
            isApplied = data is { Error: SurroundError.None, HasLevels: true, Config: not null };
        }

        if (isApplied)
        {
            if (_config is { } before && data.Config!.Restarts(before))
            {
                _synthesis = new SurroundSynthesis(_stream.SampleRate);
            }

            _config = data.Config;
        }

        float[] core = _core.Planar;
        for (int set = 0; set < 2; set++)
        {
            int at = set * SurroundSynthesis.SetSamples;
            ReadOnlySpan<short> levels = isApplied ? data.Indices.AsSpan(SurroundSyntax.Index(set, 0, 0), SurroundSyntax.LevelParameters * SurroundSyntax.Bands) : default;
            _synthesis.Synthesize(core.AsSpan(at, SurroundSynthesis.SetSamples), core.AsSpan(FrameDecoder.PlanarStride + at, SurroundSynthesis.SetSamples), levels,
                isApplied ? data.Active[set] : 0, isApplied ? data.Config!.Gain : 0, _planar.AsSpan(at), FrameSamples);
        }

        return isApplied;
    }

    // Each sample times 1 plus up to 2^-21 either way, from a linear congruential generator that runs through the stream.
    private void AddCoreNoise(Span<float> samples)
    {
        foreach (ref float sample in samples)
        {
            _noise = (_noise * 1664525) + 1013904223;
            sample += sample * ((int)(_noise >> 8) - (1 << 23)) * (1f / (1L << 44));
        }
    }

    private void Lose()
    {
        // Also before the first element is applied, as at the start of a stream cut out of a longer one: the smoothing and the averages miss the lost frames.
        _damage ??= WithholdReason.AfterGap;

        _skip = 1;
        _skipSecond = 1;
        _synthesis = new SurroundSynthesis(_stream.SampleRate);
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
}
