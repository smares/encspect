using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Encspect.Core;
using Encspect.Formats.MpegAudio.Decoding.Mp3Pro;
using Encspect.Formats.MpegAudio.Mp3Pro;

namespace Encspect.Formats.MpegAudio.Decoding;

internal sealed class Mp3ProFrameDecoder : IFrameDecoder
{
    // Per core sample of each channel the frame holds: the core's 41 units; per output sample of each core channel the band replication's 400, of each output channel the write's 22; per output sample of a pseudo-stereo stream, 16 more (docs/design/mp3pro.md, "Work units").
    internal const long CoreUnits = FrameDecoder.Layer3StageUnits;
    internal const long ReplicationUnits = 400;
    internal const long PseudoStereoUnits = 16;

    // The frames after a gap that are not written at least: the core's 1,056 samples that depend on it, at twice the rate and with the 962-sample delay, are 3,074 output samples, within three frames. A span of a failed element checksum has no minimum.
    private const int MinimumSpan = 3;

    // The frames after a frame whose core CRC-16 fails that depend on it: 2 x (576 + 1,056) + 962 = 4,226 output samples from its first, which end 770 samples into the third frame after it.
    private const int CoreDependentFrames = 3;

    // The band replication's delay at the output rate: so many samples at the start of a frame are the delayed output of the frame before.
    private const int DelaySamples = 962;

    private readonly DecodeContext _context;
    private readonly FrameDecoder _core;
    private readonly MpegHeader _stream;
    private readonly int _channels;
    private readonly int _outputRate;
    private readonly Mp3ProPlan _plan;
    private readonly Mp3ProChannel[] _bands;
    private readonly Mp3ProPseudoStereo? _pseudo;
    private readonly double[][] _synth = [new double[1152], new double[1152]];
    private readonly float[] _planar = new float[2 * 1152];
    private readonly double[] _mono = new double[1152];
    private readonly double[][][] _energy = [Create(5), Create(5)];
    private readonly double[][][] _noise = [Create(2), Create(2)];
    private readonly Dictionary<SbrHeader, Mp3ProBands> _fieldOne = [];
    private Mp3ProScan? _replay;
    private int _replayed;
    private IPcmSink? _sink;
    // Why the frame before was left out, if it was: its delayed output is left out of this one the same way.
    private WithholdReason? _leftOut;
    // The span a gap or a lost frame opens (its frames are not written) and the span a failed checksum opens (its frames are written and left out of the measurements); they end
    // independently, so a checksum that fails in the last frames of the first still withholds the frames that depend on it.
    private Tracker _gap;
    private Tracker _crc;
    private bool _keepsWide;
    private bool _isNarrowDue;
    // The frames before the first accepted header and the settle frames after it: written, and left out of the measurements as "no SBR header".
    private Tracker _head;
    private int _chirpSpan;
    private bool _isChirpSpanByFailure;

    // A gap, a lost frame or a failed SBR CRC may have taken a header with it; and the next record, if any, that holds an accepted one.
    private bool _isHeaderDoubted;
    // After a failed element, a frame without a usable header may follow frames that had band replication in the undamaged stream (a header that failed its CRC-8 is not applied), so its chirp factors are not those of a decoder that has seen none.
    private bool _hasFailedElement;
    private int _nextHeader = -1;
    // The frame before was made with a header in force that may be the wrong one.
    private bool _wasHeaderStale;
    // The filter banks still hold output of such a header, which the delay carries into this frame.
    private bool _holdsStale;
    private int _coreSpan;
    // Why the last frame that failed a check or was in doubt is: what the core's span, the second channel's core span and the chirp factors' it left are withheld for.
    private WithholdReason _doubtReason;
    // Whether the frames are without band replication since a header that failed its CRC.
    private bool _isHeaderFailed;
    // The same spans for the second channel of the core's frames. Mono frames feed the band replication of the second channel with their signal, but leave its core state (overlap and
    // synthesis history) and its coded references alone, so what a loss or a failed checksum did to those is still there at the next two-channel frame: these count two-channel frames only.
    // Positions cannot be withheld for one channel alone, so both channels are (docs/design/mp3pro.md, "What is withheld").
    private Tracker _gapSecond;
    private Tracker _crcSecond;
    // Two-channel frames that still take the second channel's core state: after a restart of the core, and after a failed core CRC-16 of a two-channel frame.
    private int _lostSecond;
    private int _failedSecond;
    // Mono frames have lengthened the count above by its one frame.
    private bool _isFailedSecondExtended;
    // The frame before held core output that depends on that state, so the band replication's delay carries it into this one, whatever its channels.
    private int _lostTail;
    private int _failedTail;
    private Tracker _headSecond;
    // The mono frame after a frame withheld for the second channel's coded references, which takes its output through the band replication's delay.
    private bool _gapTail;
    private bool _crcTail;
    private bool _headTail;

    private struct Tracker
    {
        public bool Active;
        public bool Found;
        public int Count;
        public int At;
        public int Minimum;

        // The lost frame's own state is intact (a level out of range): a frame right after it that codes across frequency ends the span with its own first frame.
        public bool Tight;

        // Mono frames have lengthened the second channel's span by its one frame.
        public bool IsExtended;

        public void Begin(int minimum) => (Active, Found, Count, At, Minimum, Tight, IsExtended) = (true, false, 0, 0, minimum, false, false);
    }

    public Mp3ProFrameDecoder(DecodeContext context, MpegHeader stream, int channels, Mp3ProPlan plan, bool forComparison)
    {
        _context = context;
        _stream = stream;
        _channels = channels;
        _plan = plan;
        _outputRate = stream.SampleRate * 2;
        _core = new FrameDecoder(context, stream, stream.IsMono ? 1 : 2, null);
        int coreChannels = stream.IsMono ? 1 : 2;
        _bands = new Mp3ProChannel[coreChannels];
        for (int c = 0; c < coreChannels; c++)
        {
            _bands[c] = new Mp3ProChannel(_outputRate) { ForComparison = forComparison };
        }

        if (stream.IsMono && channels == 2)
        {
            _pseudo = new Mp3ProPseudoStereo(_outputRate, 1152);
        }
    }

    private static double[][] Create(int count)
    {
        var rows = new double[count][];
        for (int i = 0; i < count; i++)
        {
            rows[i] = new double[64];
        }

        return rows;
    }

    // The core's last frame in planar floats (stride FrameDecoder.PlanarStride), for the test that holds the core stage to the plain decoder's output.
    internal float[] CorePlanar => _core.Planar;

    public IReadOnlyList<ChecksumResult> Finish(DecodeEnd end) => [];

    public int Decode(in CodedFrame frame)
    {
        _context.CancellationToken.ThrowIfCancellationRequested();
        var header = new MpegHeader(BinaryPrimitives.ReadUInt32BigEndian(frame.Bytes.Span));
        int coreSamples = 576 * (header.IsMpeg1 ? 2 : 1);
        int samples = 2 * coreSamples;
        int coreChannels = _bands.Length;
        long units = (CoreUnits * coreSamples * (header.IsMono ? 1 : 2)) + (ReplicationUnits * samples * coreChannels) + (DecodeWork.ForSample(4) * samples * _channels) + (_pseudo is null ? 0 : PseudoStereoUnits * samples);
        _context.AddWork(units);

        bool decoded = _core.DecodeCore(frame, out _);
        bool gap = frame.FollowsGap || !decoded;
        int previous = _plan.Current - 1;
        // The tables stay unbuilt after a header whose tables cannot be built, as before a first header, so the slot-coded blocks above the top band that follow the previous header again are written, as MusicMatch Jukebox 10 writes them.
        _keepsWide = frame.FollowsGap && previous >= 0 && previous < _plan.Scan.Records.Count && _plan.Scan.Records[previous].Reason == SbrReason.TablesNotBuilt;
        // Where the last element read carries a continuity bit of 0, MusicMatch Jukebox 10 does not widen the range at an unbuildable header (black box, docs/development.md): the next frame with tables is
        // narrow again. An element that fails its checksum does not count.
        _isNarrowDue |= _keepsWide && LastReadClearsContinuity(previous);
        if (gap)
        {
            _lostSecond = CoreDependentFrames;
        }

        // Also for the first frame decoded, where an undamaged decode's factors and width may differ from a decoder's that has seen nothing.
        if (gap)
        {
            // The core stage reset itself before it decoded this frame, so only the band replication starts again; a second reset would drop this frame's own state.
            RestartReplication();
        }

        if (!decoded)
        {
            // Also for a stream's first frame, which restarts nothing: the second channel's core has no state either.
            _lostSecond = CoreDependentFrames;
            _context.Withhold(frame.FirstSample, samples, WithholdReason.MainDataUnavailable);
            _leftOut = WithholdReason.AfterGap;
            BeginSpan();
            // The frame may have carried a header as much as the lost one before it.
            _isHeaderDoubted = true;
            return 0;
        }

        if (gap)
        {
            BeginSpan();
            _isHeaderDoubted = true;
        }

        int index = _plan.Current;
        SbrRecord record = index >= 0 && index < _plan.Scan.Records.Count ? _plan.Scan.Records[index] : default;
        SbrCapture? capture = Replay(index);
        bool failsElement = (record.Flags & SbrFlags.CrcFailed) != 0;
        bool failsCrc = frame.Doubt is not null || failsElement;
        _hasFailedElement |= failsElement;
        if (failsCrc)
        {
            _doubtReason = failsElement ? WithholdReason.ChecksumFailed : frame.Doubt!.Value;
        }

        bool isActive = record.Decision is SbrDecision.Decoded or SbrDecision.ReBordered && capture is { IsValid: true };
        // A frame the first pass decided to decode whose values the replay cannot give is treated as lost, never written as an off frame.
        bool isRangeLost = record.KeepsDecoderState;
        if (!isRangeLost && (record.Decision == SbrDecision.Lost || (record.Decision is SbrDecision.Decoded or SbrDecision.ReBordered && !isActive)))
        {
            Restart();
            BeginSpan();
            _isHeaderDoubted = true;
            _leftOut = WithholdReason.AfterGap;
            return 0;
        }

        if (isRangeLost)
        {
            // The element's levels are out of range, so the frame is lost and band replication is off in it, but nothing else of the decoder's state is: the black-box comparison with MusicMatch Jukebox 10 shows the
            // frames after the span (to the first frame that codes across frequency, since the scan clears the references) equal to the undamaged decode, with the noise table's place advanced by the slots the element's grid covers.
            // The core is not restarted, so a failed core CRC-16's span runs on through this frame.
            int coreSpan = _coreSpan;
            // An after-gap span that was running keeps what is left of its minimum, for each channel.
            int left = _gap.Active ? _gap.Minimum - _gap.Count - 1 : 0;
            int leftSecond = _gapSecond.Active ? _gapSecond.Minimum - _gapSecond.Count - (header.IsMono ? 0 : 1) : 0;
            BeginSpan();
            _coreSpan = frame.Doubt is not null ? CoreDependentFrames : Math.Max(0, coreSpan - 1);
            SecondCore(ref _lostSecond, ref _lostTail, !header.IsMono);
            SecondCore(ref _failedSecond, ref _failedTail, !header.IsMono);
            _gapTail = _crcTail = _headTail = false;
            if (frame.Doubt is not null)
            {
                _failedSecond = CoreDependentFrames;
            }

            // The core is not restarted, so only the lost frame's QMF tail reaches the next frame; the frame after a second channel's failure waits for the channel's values coded across frequency as after a gap.
            (_gap.Minimum, _gap.Tight) = (Math.Max(1, left), record.Reason is SbrReason.Range or SbrReason.Border);
            _gapSecond = _gap;
            _gapSecond.Minimum = Math.Max(1, leftSecond);
            Mp3ProBands lostTables = _plan.Scan.Headers[record.Header].Tables;
            for (int c = 0; c < coreChannels; c++)
            {
                _bands[c].AdvanceNoise(((int)(record.NoiseSlots >> (8 * Math.Min(c, 1))) & 0xFF) * (lostTables.K2 - lostTables.Kx));
            }
        }

        // A frame before the first accepted header is the core upsampled with band replication off, written as the black-box comparison with MusicMatch Jukebox 10 shows (docs/design/mp3pro.md, "What is withheld"); it opens no
        // span, and the measurements leave it out. A span a gap opened before the header ends after its minimum of frames, and the frames after it are written like any other before the header.
        bool isNoHeader = !isActive && record.Decision == SbrDecision.Off && record.Reason is SbrReason.BeforeHeader or SbrReason.OtherExtension;
        bool isBeforeHeader = isNoHeader && (!_gap.Active || _gap.Count >= _gap.Minimum);
        if (isBeforeHeader)
        {
            _gap.Active = false;
            _crc.Active = false;
            _crcSecond.Active = false;
            // The second channel's core has not passed its state through mono frames: its spans run on, the after-gap one for its own minimum.
            if (_gapSecond.Count >= _gapSecond.Minimum)
            {
                _gapSecond.Active = false;
            }
        }
        else if (!isActive && !isNoHeader && record.Decision == SbrDecision.Off && record.Reason == SbrReason.UnderFailedTables)
        {
            BeginSpan();
            _gap.Minimum = 0;
            _gapSecond.Minimum = 0;
        }

        for (int c = 0; c < coreChannels; c++)
        {
            _bands[c].Analyze(_core.Planar.AsSpan(c * FrameDecoder.PlanarStride, coreSamples));
        }

        _keepsWide &= !isActive;
        // A header that rebuilds the tables in a frame without band replication never reaches the channels: the next frame with it is narrow, as after that rebuild.
        _isNarrowDue |= !isActive && !_keepsWide && (record.Flags & SbrFlags.Rebuilt) != 0;
        if (isActive && _isNarrowDue)
        {
            _isNarrowDue = false;
            foreach (Mp3ProChannel channel in _bands)
            {
                channel.SetNarrow();
            }
        }

        for (int c = 0; c < coreChannels; c++)
        {
            if (isActive)
            {
                // A mono element in a stream that opened with two core channels applies to both, as the core writes the mono frame to both.
                int source = c < capture!.Channels ? c : 0;
                SbrChannelCapture data = capture.Channel[source];
                Mp3ProBands tables = data.PatchField == 1 ? FieldOne(capture) : capture.Tables;
                Dequantize(capture, source, c);
                _bands[c].Active(capture, data, tables, (record.Flags & SbrFlags.Rebuilt) != 0, _energy[c], _noise[c]);
            }
            else
            {
                _bands[c].Off(isRangeLost);
            }

            _bands[c].Synthesize(_synth[c]);
        }

        // While a chirp factor may differ, this frame, the next, which takes the unsettled gains or prediction at its leading border, and the one the delay of that reaches are left out of the measurements
        // (written all the same).
        foreach (Mp3ProChannel channel in _bands)
        {
            if (channel.IsChirpUnsettled)
            {
                (_chirpSpan, _isChirpSpanByFailure) = (3, channel.IsChirpUnsettledByFailure);
            }

            if (isNoHeader && !_hasFailedElement)
            {
                channel.KnowChirp();
            }
            else if (failsCrc || isRangeLost)
            {
                channel.ForgetChirp(failsCrc);
            }
        }

        _isHeaderDoubted |= (record.Flags & SbrFlags.CrcFailed) != 0 || isRangeLost;
        bool isHeaderStale = _isHeaderDoubted && IsHeaderStale(index, record);
        bool endsStale = _wasHeaderStale && !isHeaderStale;
        _wasHeaderStale = isHeaderStale;
        // What is read with a doubted header may be wrong, so it settles no chirp factor.
        if (isHeaderStale)
        {
            foreach (Mp3ProChannel channel in _bands)
            {
                channel.ForgetChirp(channel.IsChirpUnsettledByFailure);
            }
        }

        bool isChirpSettling = _chirpSpan > 0;
        _chirpSpan = Math.Max(0, _chirpSpan - 1);

        if (isRangeLost)
        {
            _pseudo?.Process(_synth[0], 0, _synth[0], _synth[1], isStated: false, isDamaged: true);
            _leftOut = WithholdReason.AfterGap;
            return 0;
        }

        bool isGapSpan = Span(ref _gap, record, isActive);
        bool isCrcSpan = Span(ref _crc, record, isActive);
        // Also where a gap's span still runs over the frame without a header: the frames after the header that restarts band replication hold no state either.
        if (isNoHeader)
        {
            _head.Begin(0);
            _headSecond.Begin(0);
        }

        bool isHeadSpan = !isNoHeader && Span(ref _head, record, isActive);

        bool isCoreSpan = _coreSpan > 0;
        if (isCoreSpan)
        {
            _coreSpan--;
        }

        if (frame.Doubt is not null)
        {
            // A failed core CRC-16 gives the core's dependent span, which reaches 770 samples into the third frame after it: the frame and the three after it, and nothing more, since
            // the band replication's coded values are intact.
            _coreSpan = CoreDependentFrames;
        }

        // The second channel's spans, stepped on two-channel frames before a span opens, as the first channel's are. What one of them withholds reaches into the frame after it through the
        // band replication's delay, unless it is the span's last frame.
        bool isTwoChannel = !header.IsMono;
        bool isFlush = record.Decision == SbrDecision.Off && record.Reason == SbrReason.FlushFrame;
        if (!isFlush)
        {
            isGapSpan |= SecondCore(ref _lostSecond, ref _lostTail, isTwoChannel);
        }

        if (header.IsMono && !isFlush)
        {
            isGapSpan |= _gapTail;
            isCrcSpan |= _crcTail;
            isHeadSpan |= _headTail;
        }

        _gapTail = _crcTail = _headTail = false;

        isCoreSpan |= SecondCore(ref _failedSecond, ref _failedTail, isTwoChannel);
        if (frame.Doubt is not null)
        {
            (_failedSecond, _isFailedSecondExtended) = (CoreDependentFrames, false);
        }

        // Mono frames between a loss or a failed checksum and the second channel's next two-channel frames leave its core state as it is: that channel needs one two-channel frame more,
        // once for each span, also where a level out of range or the frames already counted have left the span another length.
        if (!isTwoChannel && !isFlush && _failedSecond > 0 && !_isFailedSecondExtended)
        {
            _failedSecond++;
            _isFailedSecondExtended = true;
        }

        if (!isTwoChannel && _gapSecond is { Active: true, IsExtended: false })
        {
            _gapSecond.Minimum = Math.Max(_gapSecond.Minimum, _gapSecond.Count) + 1;
            _gapSecond.IsExtended = true;
        }

        if (isTwoChannel)
        {
            if (Span(ref _gapSecond, record, isActive))
            {
                isGapSpan = true;
                // Before a header the span ends with its minimum: band replication is off, and nothing later depends on it.
                _gapTail = isNoHeader ? _gapSecond.Count < _gapSecond.Minimum : !IsLast(_gapSecond);
            }

            if (Span(ref _crcSecond, record, isActive))
            {
                isCrcSpan = true;
                _crcTail = !IsLast(_crcSecond);
            }

            if (!isNoHeader && Span(ref _headSecond, record, isActive))
            {
                isHeadSpan = true;
                _headTail = !IsLast(_headSecond);
            }
        }

        // Before the first header the element is off and nothing after the frame depends on it: only the frame itself is withheld (failsCrc).
        if ((record.Flags & SbrFlags.CrcFailed) != 0 && !isNoHeader)
        {
            _crc.Begin(0);
            // A mono element leaves the second channel's references alone.
            if (isTwoChannel)
            {
                _crcSecond.Begin(0);
            }
        }

        // A second fault inside a span: a header that fails its CRC here leaves the frames without band replication until a later one, which starts it again, so a gap's span starts
        // again in full with each of them (docs/design/measured-bound.md). A failed core CRC-16 before it is followed two frames further.
        bool isFailedHeader = isNoHeader && (record.Flags & SbrFlags.CrcFailed) != 0;
        _isHeaderFailed = isNoHeader && (_isHeaderFailed || isFailedHeader);
        if (_isHeaderFailed && _gap.Active)
        {
            _gap.Begin(MinimumSpan);
            _gapSecond = _gap;
        }

        if (isFailedHeader && _coreSpan > 0)
        {
            _coreSpan = CoreDependentFrames + 2;
        }

        bool isWidthSettling = _pseudo is not null
            && _pseudo.Process(_synth[0], isActive && capture!.PseudoStereo ? capture.Header.PseudoStereoWidth : 0, _synth[0], _synth[1], isStated: isActive, isDamaged: failsCrc || isHeaderStale);

        ToPlanar(samples);
        // The header that ends the doubt takes effect at once, but its frame's output still comes through the filter banks' delay; where the width is still settling in that frame, so does the next one's.
        bool holdsStale = _holdsStale || endsStale;
        _holdsStale = endsStale && isWidthSettling;

        WithholdReason? before = _leftOut;
        bool isChecksum = isCrcSpan || isCoreSpan || failsCrc;
        bool isUnheaded = isBeforeHeader || isHeadSpan;
        // A frame of another extension says so; the frames after its stretch that wait for a header say that.
        WithholdReason unheaded = isBeforeHeader && record.Reason == SbrReason.OtherExtension ? WithholdReason.OtherExtension : WithholdReason.NoSbrHeader;
        // An element's CRC says "checksum failed" whatever else the frame is.
        WithholdReason failure = isCrcSpan || failsElement ? WithholdReason.ChecksumFailed : _doubtReason;
        _leftOut = isGapSpan ? WithholdReason.AfterGap : isChecksum ? failure : isUnheaded ? unheaded : null;
        if (isGapSpan)
        {
            _context.Withhold(frame.FirstSample, samples, WithholdReason.AfterGap);
            return 0;
        }

        // Delayed output of a frame that was not written is not written either.
        int skipped = before == WithholdReason.AfterGap ? DelaySamples : 0;
        if (skipped > 0)
        {
            _context.Withhold(frame.FirstSample, skipped, WithholdReason.AfterGap);
            for (int c = 0; c < _channels; c++)
            {
                _planar.AsSpan((c * 1152) + skipped, samples - skipped).CopyTo(_planar.AsSpan(c * 1152));
            }
        }

        // A failed checksum or a damaged frame comes first, so that the output it spoils is counted with its reason, with the gap after it.
        if (isChecksum || before is WithholdReason.ChecksumFailed or WithholdReason.DamagedData)
        {
            _context.WithholdFromMeasurements(frame.FirstSample + skipped, isChecksum ? samples - skipped : DelaySamples, isChecksum ? failure : before!.Value);
        }

        if (isUnheaded || before is WithholdReason.NoSbrHeader or WithholdReason.OtherExtension)
        {
            _context.WithholdFromMeasurements(frame.FirstSample + skipped, isUnheaded ? samples - skipped : DelaySamples, isUnheaded ? unheaded : before!.Value);
        }

        if ((isWidthSettling || isChirpSettling || isHeaderStale) && !isChecksum && !isUnheaded)
        {
            _context.WithholdFromMeasurements(frame.FirstSample + skipped, samples - skipped, isChirpSettling && _isChirpSpanByFailure ? _doubtReason : WithholdReason.AfterGap);
        }
        else if (holdsStale && skipped == 0 && !isChecksum && !isUnheaded)
        {
            _context.WithholdFromMeasurements(frame.FirstSample, DelaySamples, WithholdReason.AfterGap);
        }

        _sink ??= _context.DeclareOutput(new PcmFormat(_outputRate, _channels, 32, SampleFormat.Float32)
        {
            ChannelLayout = _channels == 1 ? ChannelLayouts.Mono : _stream.ChannelModeBits == 2 ? ChannelLayouts.Discrete(2) : ChannelLayouts.Stereo,
        });
        _sink.Write(new PcmBlock(frame.FirstSample + skipped, samples - skipped, _channels, 1152, _planar));
        return samples - skipped;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void ToPlanar(int samples)
    {
        for (int c = 0; c < _channels; c++)
        {
            double[] source = _synth[Math.Min(c, _synth.Length - 1)];
            for (int n = 0; n < samples; n++)
            {
                _planar[(c * 1152) + n] = (float)(source[n] / 32768.0);
            }
        }
    }

    // Whether a frame takes core state of the second channel that a restart or a failed checksum left wrong: the two-channel frames counted down, the first two of which hold the core's
    // 1,056 samples that depend on it, and the frame after each of those two, which its output reaches through the 962-sample delay.
    private static bool SecondCore(ref int left, ref int tail, bool isTwoChannel)
    {
        bool taken = tail > 0;
        tail = Math.Max(0, tail - 1);
        if (isTwoChannel && left > 0)
        {
            // A two-channel frame whose core state is still that of the damage reaches as many further frames as are left of its span, whatever their channels.
            taken = true;
            left--;
            tail = Math.Max(tail, left);
        }

        return taken;
    }

    // Whether the frame a span has just withheld is the last one it withholds.
    private static bool IsLast(in Tracker span) => span.Found && span.Count >= span.Minimum && span.Count > span.At + 1;

    // Whether the header in force differs from the next one the stream holds, so that a header lost before this frame may have changed it: a cut frame that changed the pseudo-stereo width left 22.0 LSB in audio that was measured.
    // With no later header, or an equal one, the header in force is taken as it is.
    private bool IsHeaderStale(int index, SbrRecord record)
    {
        ChunkedList<SbrRecord> records = _plan.Scan.Records;
        bool Holds(int i) => records[i].Header >= 0 && (records[i].Flags & (SbrFlags.HasHeader | SbrFlags.CrcFailed)) == SbrFlags.HasHeader;
        if (index < 0 || index >= records.Count || Holds(index) || record.Header < 0)
        {
            _isHeaderDoubted = false;
            return false;
        }

        if (_nextHeader <= index)
        {
            for (_nextHeader = index + 1; _nextHeader < records.Count && !Holds(_nextHeader); _nextHeader++)
            {
            }
        }

        _isHeaderDoubted = _nextHeader < records.Count && _plan.Scan.Headers[records[_nextHeader].Header].Header != _plan.Scan.Headers[record.Header].Header;
        return _isHeaderDoubted;
    }

    private void Restart()
    {
        _core.Restart();
        RestartReplication();
    }

    private void RestartReplication()
    {
        _lostSecond = CoreDependentFrames;
        _failedSecond = 0;
        _failedTail = 0;
        foreach (Mp3ProChannel channel in _bands)
        {
            channel.Reset();
            channel.ForgetChirp(false);
        }

        _pseudo?.Reset();
        SetWide();
        // The header that built the tables may have been in a lost frame: an undamaged decode is then narrow from the first frame with band replication.
        _isNarrowDue |= !_keepsWide;
    }

    private void SetWide()
    {
        if (_keepsWide)
        {
            foreach (Mp3ProChannel channel in _bands)
            {
                channel.SetWide();
            }
        }
    }

    private void BeginSpan()
    {
        _wasHeaderStale = _holdsStale = false;
        _gap.Begin(MinimumSpan);
        _crc = default;
        _gapSecond = _gap;
        _crcSecond = default;
        _coreSpan = 0;
    }

    // Whether the frame's output depends on state a gap took: the first frames of a span, and the frames until the first one whose envelopes all code across frequency, and the one
    // after it, hold no state of the frames before them.
    private static bool Span(ref Tracker span, in SbrRecord record, bool isActive)
    {
        if (!span.Active)
        {
            return false;
        }

        if (record.Decision == SbrDecision.Off && record.Reason == SbrReason.FlushFrame)
        {
            return false;
        }

        if (record.Decision == SbrDecision.Off && record.Reason is SbrReason.BeforeHeader or SbrReason.UnderFailedTables or SbrReason.OtherExtension)
        {
            span.Count++;
            return true;
        }

        if (isActive && !span.Found && (record.Flags & SbrFlags.FrequencyCoded) != 0)
        {
            span.Found = true;
            span.At = span.Tight && span.Count == 0 ? -1 : span.Count;
        }

        bool withheld = span.Count < span.Minimum || !span.Found || span.Count <= span.At + 1;
        span.Count++;
        if (!withheld)
        {
            span.Active = false;
        }

        return withheld;
    }

    private bool LastReadClearsContinuity(int before)
    {
        for (int i = before - 1; i >= 0; i--)
        {
            SbrFlags flags = _plan.Scan.Records[i].Flags;
            if ((flags & (SbrFlags.Readable | SbrFlags.CrcFailed)) == SbrFlags.Readable)
            {
                return (flags & SbrFlags.ContinuityClear) != 0;
            }
        }

        return false;
    }

    private Mp3ProBands FieldOne(SbrCapture capture)
    {
        if (!_fieldOne.TryGetValue(capture.Header, out Mp3ProBands? tables))
        {
            tables = Mp3ProBands.Build(capture.Header, _outputRate, 1, out _) ?? capture.Tables;
            _fieldOne[capture.Header] = tables;
        }

        return tables;
    }

    // Runs the scan's replay up to the record: the scan's own decisions are the first pass's, and the replay gives the values of the frame the decoder is on.
    private SbrCapture? Replay(int index)
    {
        if (index < 0)
        {
            return null;
        }

        _replay ??= new Mp3ProScan(_stream.SampleRate) { CapturesValues = true, KeepsRecords = false };
        Mp3ProScan scan = _plan.Scan;
        while (_replayed <= index && _replayed < scan.Records.Count)
        {
            SbrRecord record = scan.Records[_replayed];
            SbrFraming framing;
            byte[]? segment = null;
            if (record.HasElement)
            {
                segment = _plan.Store.Span(record.Data, record.DataLength).ToArray();
                framing = Mp3ProElement.Frame(segment.AsSpan(0, Math.Min(4, segment.Length)), segment.Length, record.IsMono);
            }
            else
            {
                framing = new SbrFraming(false, false, false, 0, 0, 0, record.NoElement);
            }

            _replay.Process(record.Frame, false, record.IsMono, framing, segment, record.Offset, null, record.Data);
            _replayed++;
        }

        return _replay.LastCapture;
    }

    // The dequantized envelope energies and noise levels of one channel (14496-3 4.6.18.7.1 and 4.6.18.7.2, for the coupled pair the balance's rules). The exponents are clamped to plus or
    // minus 60 doublings, wider than the 0 to 35 steps the parser's range checks let through, which only keeps the power finite for values the checks did not see.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Dequantize(SbrCapture capture, int source, int channel)
    {
        double a = capture.Header.AmplitudeResolution == 1 ? 1.0 : 2.0;
        SbrChannelCapture own = capture.Channel[source];
        SbrChannelCapture first = capture.Channel[0];
        bool coupled = capture.IsCoupled && capture.Channels > 1 && channel < 2;
        SbrChannelCapture second = capture.Channel[1];
        for (int e = 0; e < own.Levels.Length && e < _energy[channel].Length; e++)
        {
            double[] levels = own.Levels[e];
            for (int m = 0; m < levels.Length && m < 64; m++)
            {
                double value;
                if (coupled && e < second.Levels.Length && m < second.Levels[e].Length && e < first.Levels.Length && m < first.Levels[e].Length)
                {
                    double w = 64.0 * DetMath.Pow(2.0, Math.Clamp(first.Levels[e][m] / a, -60, 60));
                    double r = DetMath.Pow(2.0, Math.Clamp((second.Levels[e][m] / a) - 12, -60, 60));
                    value = channel == 0 ? 2 * w * r / (1 + r) : 2 * w / (1 + r);
                }
                else
                {
                    value = 64.0 * DetMath.Pow(2.0, Math.Clamp(levels[m] / a, -60, 60));
                }

                _energy[channel][e][m] = value;
            }
        }

        for (int e = 0; e < own.Noise.Length && e < _noise[channel].Length; e++)
        {
            int[] levels = own.Noise[e];
            for (int m = 0; m < levels.Length && m < 64; m++)
            {
                double value;
                if (coupled && e < second.Noise.Length && m < second.Noise[e].Length && e < first.Noise.Length && m < first.Noise[e].Length)
                {
                    double ql = first.Noise[e][m];
                    double qb = second.Noise[e][m];
                    double common = DetMath.Pow(2.0, 5 - ql);
                    value = channel == 0 ? common * (1 + DetMath.Pow(2.0, 12 - qb)) : common * (1 + DetMath.Pow(2.0, qb - 12));
                }
                else
                {
                    value = DetMath.Pow(2.0, 6 - levels[m]);
                }

                _noise[channel][e][m] = value;
            }
        }
    }
}
