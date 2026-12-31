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

    // The configuration of the Info frame's element, which the first audio element's is judged against.
    private SurroundConfig? _infoConfiguration;

    // Whether a unit was lost since an element last brought its own configuration: one that repeats "the last one" may be read under another than the undamaged decode's.
    private bool _isConfigurationUnknown;

    // Whether an element has been applied while it was.
    private bool _isAppliedUnknown;

    private IPcmSink? _sink;

    // Why the measurements leave the output out until nothing in it can differ from the undamaged decode: the first cause since it was last clean.
    private WithholdReason? _damage;

    // The sets ahead that are doubtful whatever the synthesis says: its input and the core's overlap still hold what was lost or wrong.
    private int _doubtfulSets;

    // Whether an element has been applied, and, where frames without one came before it, the position from which the output holds nothing of theirs.
    private bool _isStarted;
    private bool _hadOff;

    // A mono frame since the last applied one: the output still holds some of its downmix, as that of the frames before the first element does.
    private bool _isAfterMono;
    private long _cleanFrom;

    // The frames after lost ones that are decoded but not written, whose output depends on the core's state before the loss, and the same over two-channel frames for the
    // second channel's state, which mono frames leave as it was.
    private int _skip;
    private int _skipSecond;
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

        // Also before the first frame that decodes: a lost first frame is a loss like any other.
        if (frame.FollowsGap)
        {
            Lose();
        }

        // A damaged or invalid element, or none where elements have begun, shows that the frame or its neighbors may be wrong, as with damaged main data or after
        // dropped or repeated frames: the core's output counts as lost, and what its bit reservoir reaches into as well.
        bool isCrcFailed = Record is { Status: SurroundStatus.CrcFailed };
        bool isElementFailed = isCrcFailed || Record is { Status: SurroundStatus.BadLength } or { Decision: SurroundDecision.DataInvalid };
        bool isUnitLost = isElementFailed || (Record is null && _isStarted && !header.IsMono);
        WithholdReason off = isCrcFailed ? WithholdReason.ChecksumFailed : WithholdReason.NoSurroundElement;
        if (isUnitLost && !header.IsMono)
        {
            _isConfigurationUnknown = true;
        }

        if (frame.Doubt is not null || isUnitLost)
        {
            _damage ??= frame.FailsChecksum || isCrcFailed ? WithholdReason.ChecksumFailed : frame.Doubt ?? off;
            _synthesis.DoubtAudio();
            _doubtfulSets = Math.Max(_doubtfulSets, isUnitLost ? 6 : 4);
        }

        (bool isApplied, long doubtfulFrom) = Synthesize(header, frame.FirstSample, off, isElementFailed);

        bool isSkippedSecond = isTwoChannel && Step(ref _skipSecond);
        if (Step(ref _skip) | isSkippedSecond)
        {
            _context.Withhold(frame.FirstSample, FrameSamples, WithholdReason.AfterGap);
            return 0;
        }

        Measure(frame.FirstSample, header.IsMono, isApplied, off, doubtfulFrom);
        _sink ??= _context.DeclareOutput(new PcmFormat(_stream.SampleRate, Channels, 32, SampleFormat.Float32) { ChannelLayout = ChannelLayouts.FromWaveMask(0x3F, Channels) });
        _sink.Write(new PcmBlock(frame.FirstSample, FrameSamples, Channels, FrameSamples, _planar));
        return FrameSamples;
    }

    // Leaves out of the measurements what is not the stream's six channels: the frames without a usable element, the samples that may differ from the undamaged decode
    // after damage (from doubtfulFrom, the start of the frame's last doubtful set: the overlap of a set and the delay of the back channels hold it on), and the
    // samples after the first element, or after a mono frame, that still hold some of the downmix before it.
    private void Measure(long firstSample, bool isMono, bool isApplied, WithholdReason off, long doubtfulFrom)
    {
        if (!isApplied)
        {
            _hadOff = true;
            _isAfterMono |= isMono;
        }
        else if (!_isStarted || _isAfterMono)
        {
            _isStarted = true;
            _isAfterMono = false;
            _cleanFrom = Math.Max(_cleanFrom, _hadOff ? firstSample + FrameSamples + _synthesis.BackDelay : 0);
        }

        if (doubtfulFrom >= 0)
        {
            _cleanFrom = Math.Max(_cleanFrom, doubtfulFrom + (2 * SurroundSynthesis.SetSamples) + _synthesis.BackDelay);
        }

        if (!isApplied)
        {
            _context.WithholdFromMeasurements(firstSample, FrameSamples, _damage ?? off);
        }
        else if (firstSample < _cleanFrom)
        {
            _context.WithholdFromMeasurements(firstSample, Math.Min(FrameSamples, _cleanFrom - firstSample), _damage ?? WithholdReason.NoSurroundElement);
        }
        else
        {
            _damage = null;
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
        ReadOnlySpan<float> silence = stackalloc float[SurroundSynthesis.SetSamples];

        if (header.IsMono)
        {
            return;
        }

        SurroundData data = _data;
        data.Reset();
        if (_plan.Scan.InfoElement is { } record)
        {
            _basis.Known = 0;
            SurroundSyntax.Read(_plan.Store.Span(record.Data, record.Bytes), null, _basis, data);
        }

        _infoConfiguration = data.Config;

        // An element that failed its CRC-12 or whose data are invalid leaves what the undamaged decode applies here unknown.
        if (_plan.Scan.IsInfoElementFailed || data.Error != SurroundError.None)
        {
            _damage = _plan.Scan.IsInfoElementFailed ? WithholdReason.ChecksumFailed : WithholdReason.NoSurroundElement;
            _context.AddWork(SynthesisUnits * FrameSamples * Channels);
            for (int set = 0; set < 2; set++)
            {
                _synthesis.Synthesize(silence, silence, default, 0, 0, _planar, FrameSamples, true);
            }

            return;
        }

        // Differences over time have nothing to build on here, so levels that rest on them are not applied.
        if (data is not { HasLevels: true, IsBaseMissing: false, Config.IsAccepted: true })
        {
            return;
        }

        _context.AddWork(SynthesisUnits * FrameSamples * Channels);
        for (int set = 0; set < 2; set++)
        {
            _synthesis.Synthesize(silence, silence, data.Indices.AsSpan(SurroundSyntax.Index(set, 0, 0), SurroundSyntax.LevelParameters * SurroundSyntax.Bands),
                data.Active[set], data.Config!.Gain, _planar, FrameSamples);
        }
    }

    private SurroundRecord? Record => _plan.Current >= 0 && _plan.Current < _plan.Scan.Records.Count ? _plan.Scan.Records[_plan.Current] : null;

    // The frame's two sets through the synthesis: with the element's levels where the parser decided it applies, else as the downmix. Returns whether it was applied.
    private (bool IsApplied, long DoubtfulFrom) Synthesize(MpegHeader header, long firstSample, WithholdReason off, bool isElementFailed)
    {
        bool isApplied = false;
        SurroundData data = _data;
        if (!header.IsMono && Record is { Decision: SurroundDecision.Decoded or SurroundDecision.Waits or SurroundDecision.DataInvalid } record)
        {
            if (record.Base >= 0)
            {
                _basis.CopyFrom(_plan.Scan.Bases[record.Base]);
            }
            else
            {
                _basis.Known = 0;
            }

            SurroundConfig? received = record.Configuration < 0 ? null : _plan.Scan.Configurations[record.Configuration];
            SurroundSyntax.Read(_plan.Store.Span(record.Data, record.Bytes), received, _basis, data);
            bool bringsConfiguration = data is { Config: not null, IsRepeated: false };
            bool isDoubtEnded = _isAppliedUnknown && bringsConfiguration;
            if (bringsConfiguration)
            {
                _isConfigurationUnknown = false;
                _isAppliedUnknown = false;
            }

            isApplied = record.Decision == SurroundDecision.Decoded && data is { Error: SurroundError.None, HasLevels: true, Config: not null };

            // A change of version or form restarts the synthesis, judged against the last configuration received, a refused or invalid element's included (before the
            // first audio element that is the Info frame's). It takes place with an accepted configuration, also where the rest of the element is invalid.
            if (data.Config is { IsAccepted: true } own && (received ?? _infoConfiguration) is { } before && own.Restarts(before))
            {
                Restart();
            }

            // The configuration that was lost may have been of another version or form than this one, at which the undamaged decode then restarted.
            if (isDoubtEnded)
            {
                _damage ??= off;
                _synthesis.Doubt();
                _doubtfulSets = Math.Max(_doubtfulSets, 3);
            }
        }

        // The undamaged decode read an element where this one is broken, or missing once elements have begun; a mono frame has none in either.
        bool isElementUnknown = !isApplied && !header.IsMono && (_isStarted || isElementFailed);
        if (isElementUnknown)
        {
            _damage ??= off;
        }

        float[] core = _core.Planar;
        long doubtfulFrom = -1;
        for (int set = 0; set < 2; set++)
        {
            int at = set * SurroundSynthesis.SetSamples;
            ReadOnlySpan<short> levels = isApplied ? data.Indices.AsSpan(SurroundSyntax.Index(set, 0, 0), SurroundSyntax.LevelParameters * SurroundSyntax.Bands) : default;
            // While damage still enters the averages, the margin does not fade.
            if (_doubtfulSets > 0)
            {
                _synthesis.DoubtAudio();
            }

            bool isCertain = _synthesis.Synthesize(core.AsSpan(at, SurroundSynthesis.SetSamples), core.AsSpan(FrameDecoder.PlanarStride + at, SurroundSynthesis.SetSamples),
                levels, isApplied ? data.Active[set] : 0, isApplied ? data.Config!.Gain : 0, _planar.AsSpan(at), FrameSamples, isElementUnknown);
            if (Step(ref _doubtfulSets) || !isCertain)
            {
                doubtfulFrom = firstSample + at;
            }
        }

        // Applied under a configuration that may not be the one meant: the output, gain and layout included, is doubtful.
        if (isApplied && _isConfigurationUnknown)
        {
            _isAppliedUnknown = true;
            doubtfulFrom = firstSample + SurroundSynthesis.SetSamples;
        }

        return (isApplied, doubtfulFrom);
    }

    // A change of version or form restarts the synthesis. Where the output is not certain, the undamaged decode may have restarted at an earlier element than
    // this one, so nothing is known.
    private void Restart()
    {
        if (_damage is null)
        {
            _synthesis = new SurroundSynthesis(_stream.SampleRate);
            return;
        }

        _synthesis = SurroundSynthesis.AfterLoss(_stream.SampleRate, _synthesis);
        _doubtfulSets = Math.Max(_doubtfulSets, 3);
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
        _isConfigurationUnknown = true;

        _skip = 1;
        _skipSecond = 1;
        // The frame that is skipped and the next one's first set, whose input reaches back into it.
        _doubtfulSets = Math.Max(_doubtfulSets, 3);
        _synthesis = SurroundSynthesis.AfterLoss(_stream.SampleRate, _synthesis);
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
