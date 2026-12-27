using System.Runtime.CompilerServices;
using Encspect.Core;

namespace Encspect.Formats.Opus.Decoding;

// The decoding state of one Opus file: a decoder for each stream of its packets, the channel mapping that turns the streams' channels into the output's, the span of output a
// gap or an empty frame withholds, and after a loss the twin decodes that say when the audio is measured again (TwinSpan).
internal sealed class FrameDecoder : IFrameDecoder
{
    // The 80 ms the decoder does not write after a gap or an empty frame: the pre-roll RFC 7845 gives decoders "sufficient history ... that it will have converged" (sections 4.2
    // and 4.6), 3,840 samples at 48 kHz. That is what sounds right, not a bound on what is measured: see TwinSpan.
    private const int Preroll = 3840;
    private const int Rate = 48000;

    // The units a sample of a channel costs on top of the floor of the budget: CELT's 44 and SILK's 24 are measured (docs/design/decoders.md, "Opus"); SILK's synthesis (the order and the long-term
    // predictor) and its resampler dominate its figure. CELT's units were 22 until the nightly runs of 2026-11-13 and 2026-11-15 read its cases at up to 2.31 times the reference on
    // macos-15-intel. A SILK-only frame charges 40 (2026-12-24, the same runner); the SILK half of a hybrid frame keeps 24.
    private const int CeltUnits = 44;
    private const int SilkUnits = 24;
    private const int SilkOnlyUnits = 40;

    // The units a multiply and add of the demixing matrix costs (family 3), a coefficient times a sample added to the running sum of an output channel, measured with the matrix-dominated
    // case of DecoderWorkTests (docs/design/decoders.md, "Opus").
    private const int DemixUnits = 1;

    // What a CELT frame costs whatever its length (the energy and allocation passes, the band loop, the transform's set-up), measured on the frames of 5 ms, which are the cheapest per
    // sample to charge (docs/design/decoders.md, "Opus").
    private const int CeltFrameUnits = 12000;

    // How many times the trial decodes are disturbed again after they first agree (TwinSpan).
    private const int TrialRounds = 1;

    // The samples of the concealment at a change of mode without redundancy (flags & 8), 5 ms at most: it draws on comfort noise and background levels that states never
    // converge to, so after a loss it is not measured for the rest of the stream.
    private const int Concealed = 240;

    private readonly DecodeContext _context;
    private readonly int _channels;
    private readonly int[] _streamChannels;
    private readonly OpusHead _head;
    private readonly int[] _mappingStream;
    private readonly int[] _mappingChannel;
    private readonly bool[] _isSilent;

    // Family 3 (RFC 8486, section 3.2): the demixing matrix in Q15, column-major, C rows by N + M columns, applied to the decoded channels (streams in order, a coupled stream's
    // left then right); null for the other families.
    private readonly float[]? _demix;
    private readonly int _decodedChannels;
    private readonly TwinSpan _span = new(Rate, TrialRounds);
    private WithholdReason _spanReason;
    private int _stride;

    // The decode whose output is written, and after a loss the twins.
    private readonly Engine _written;
    private Engine[]? _twins;
    private float[][] _twinPlanar = [];
    private bool _isDisturbancePending;
    private bool _hasLost;
    private readonly List<(int At, int Length)> _concealed = [];
    private IPcmSink? _sink;
    private long _withheldUntil;
    private bool _lostBefore;

    private WithholdReason _withheldReason;

    public FrameDecoder(DecodeContext context, OpusHead head)
    {
        _context = context;
        _channels = head.Channels;
        int streams = head.StreamCount;
        int coupled = head.Family == 0 ? (head.Channels == 2 ? 1 : 0) : head.Coupled;
        _head = head;
        _streamChannels = new int[streams];
        for (int s = 0; s < streams; s++)
        {
            _streamChannels[s] = s < coupled ? 2 : 1;
        }

        _written = new Engine(_streamChannels, head.OutputGain);
        int sources = head.Family == 3 ? streams + coupled : _channels;
        _mappingStream = new int[sources];
        _mappingChannel = new int[sources];
        _isSilent = new bool[_channels];
        _decodedChannels = streams + coupled;
        if (head.Family == 3)
        {
            _demix = new float[head.Mapping.Length / 2];
            for (int i = 0; i < _demix.Length; i++)
            {
                _demix[i] = (short)(head.Mapping[2 * i] | (head.Mapping[(2 * i) + 1] << 8)) * (1f / 32768f);
            }
        }

        for (int c = 0; c < sources; c++)
        {
            int m = head.Family is 0 or 3 ? c : head.Mapping[c];
            if (m == 255)
            {
                _isSilent[c] = true;
                continue;
            }

            if (m < 2 * coupled)
            {
                _mappingStream[c] = m / 2;
                _mappingChannel[c] = m % 2;
            }
            else
            {
                _mappingStream[c] = coupled + (m - (2 * coupled));
                _mappingChannel[c] = 0;
            }
        }
    }

    // The output channels from the streams'.
    private void MapChannels(Engine decode, int samples)
    {
        for (int c = 0; c < _channels; c++)
        {
            Span<float> target = decode.Planar.AsSpan(c * _stride, samples);
            if (_isSilent[c])
            {
                target.Clear();
            }
            else
            {
                decode.StreamPcm[_mappingStream[c]][_mappingChannel[c]].AsSpan(0, samples).CopyTo(target);
            }
        }
    }

    // Each output channel is the sum over the decoded channels in order of the coefficient times the channel, as libopus's mapping_matrix_multiply_channel_out_float adds
    // them: the coefficient's Q15 scale is applied to it first, then the product is added to the running sum of that output channel.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Demix(Engine decode, int samples)
    {
        float[] matrix = _demix!;
        for (int row = 0; row < _channels; row++)
        {
            Span<float> target = decode.Planar.AsSpan(row * _stride, samples);
            target.Clear();
            for (int col = 0; col < _decodedChannels; col++)
            {
                float coefficient = matrix[(col * _channels) + row];
                ReadOnlySpan<float> source = decode.StreamPcm[_mappingStream[col]][_mappingChannel[col]].AsSpan(0, samples);
                for (int i = 0; i < samples; i++)
                {
                    float product = coefficient * source[i];
                    target[i] += product;
                }
            }
        }
    }

    // One decode's state and output: a decoder for each stream, their channels and the output channels.
    private sealed class Engine
    {
        private int _stride;

        public Engine(int[] streamChannels, int outputGain)
        {
            Streams = new OpusStreamDecoder[streamChannels.Length];
            StreamPcm = new float[streamChannels.Length][][];
            for (int s = 0; s < streamChannels.Length; s++)
            {
                Streams[s] = new OpusStreamDecoder(streamChannels[s], outputGain);
            }
        }

        public OpusStreamDecoder[] Streams { get; }

        public float[][][] StreamPcm { get; }

        public float[] Planar { get; private set; } = [];

        public bool IsSettled => Array.TrueForAll(Streams, decoder => decoder.IsSettled);

        public void Unsettle()
        {
            foreach (OpusStreamDecoder decoder in Streams)
            {
                decoder.Unsettle();
            }
        }

        public void Nudge(int twin, int round)
        {
            foreach (OpusStreamDecoder decoder in Streams)
            {
                decoder.Nudge(twin, round);
            }
        }

        public void Disturb(int twin)
        {
            foreach (OpusStreamDecoder decoder in Streams)
            {
                decoder.Disturb(twin);
            }
        }

        public void Reset()
        {
            foreach (OpusStreamDecoder decoder in Streams)
            {
                decoder.Reset();
            }
        }

        public void Ensure(int samples, int channels)
        {
            if (samples <= _stride)
            {
                return;
            }

            _stride = samples;
            Planar = new float[channels * samples];
            for (int s = 0; s < Streams.Length; s++)
            {
                StreamPcm[s] = new float[Streams[s].Channels][];
                for (int c = 0; c < Streams[s].Channels; c++)
                {
                    StreamPcm[s][c] = new float[samples];
                }
            }
        }
    }

    public int Decode(in CodedFrame frame)
    {
        SampleBuffers lent = _context.LentBuffers;
        if (!frame.IsWalked || lent.IsEmpty)
        {
            // The host lends at most 2^24 ints and this packet's records could need more: it is not decoded, and the one after it follows a loss.
            _context.AddFinding(Severity.Info, "decode.frame-too-large", $"The packet at 0x{frame.Bytes.FileStart:X} could hold more values than the host lends buffers for, so it is not decoded.");
            _lostBefore = true;
            return 0;
        }

        _context.CancellationToken.ThrowIfCancellationRequested();
        if (frame.FollowsGap || _lostBefore)
        {
            _lostBefore = false;
            StartOver(frame.FirstSample);
        }

        int samples = frame.Samples;
        long withheldBefore = _withheldUntil;
        WithholdReason reasonBefore = _withheldReason;
        _stride = Math.Max(_stride, samples);
        _concealed.Clear();
        bool isSettled = _written.IsSettled;
        Packet packet = DecodePacket(_written, lent, samples, _concealed);
        if (packet.EmptyFramesEnd > 0)
        {
            RaiseWithheld(frame.FirstSample + packet.EmptyFramesEnd, WithholdReason.EmptyFrame);
        }

        // The samples at the packet's start that are not to be measured.
        int unmeasured = 0;
        WithholdReason unmeasuredReason = _spanReason;
        if (_span.IsOpen)
        {
            for (int t = 0; t < TwinSpan.Twins; t++)
            {
                DecodePacket(_twins![t], lent, samples, null);
                _twinPlanar[t] = _twins[t].Planar;
            }

            if (_isDisturbancePending)
            {
                // The twins' first packet after the loss left them as the written decode; only now do they differ from it, and agreement from here on says something.
                _isDisturbancePending = false;
                for (int t = 0; t < TwinSpan.Twins; t++)
                {
                    _twins![t].Disturb(t);
                }

                _written.Unsettle();

                unmeasured = samples;
            }
            else
            {
                unmeasured = _span.Compare(frame.FirstSample, 0, samples, true, isSettled, _written.Planar, _twinPlanar, _stride, _channels, 1.0 / 32768);
            }
        }

        if (_span.TakeRound(out int round))
        {
            // The energies agree with the stream's now, so two frames from here on put the history of the frames before right.
            _written.Unsettle();
            for (int t = 0; t < TwinSpan.Twins; t++)
            {
                _twins![t].Nudge(t, round);
            }
        }

        if (_hasLost)
        {
            foreach ((int at, int length) in _concealed)
            {
                _context.WithholdFromMeasurements(frame.FirstSample + at, length, WithholdReason.AfterGap);
            }
        }

        // The frames before the first one of no bytes are written: the withheld span of that frame starts at it, not at the packet.
        bool restarted = packet.Restarted;
        int validEnd = packet.ValidEnd;
        long first = Math.Max(frame.FirstSample, withheldBefore);
        int skip = (int)Math.Min(validEnd, first - frame.FirstSample);
        int count = validEnd - skip;

        // Only the positions of decoded packets are withheld: a packet lost inside the span is lost, and the measurer counts it so from the jump.
        _context.Withhold(frame.FirstSample, skip, reasonBefore);

        float[] planar = _written.Planar;
        if (count > 0)
        {
            if (unmeasured > skip)
            {
                _context.WithholdFromMeasurements(first, unmeasured - skip, unmeasuredReason);
            }

            _sink ??= _context.DeclareOutput(new PcmFormat(Rate, _channels, 32, SampleFormat.Float32));
            _sink.Write(new PcmBlock(first, count, _channels, _stride, planar.AsSpan(skip)));
        }

        // The frames after the last withheld span in the same packet, on the state the empty frame left, are written.
        int tailSkip = restarted ? (int)Math.Min(samples, Math.Max(_withheldUntil - frame.FirstSample, validEnd)) : samples;
        int tail = samples - tailSkip;
        if (restarted)
        {
            _context.Withhold(frame.FirstSample + validEnd, tailSkip - validEnd, WithholdReason.EmptyFrame);
        }

        if (tail > 0)
        {
            if (unmeasured > tailSkip)
            {
                _context.WithholdFromMeasurements(frame.FirstSample + tailSkip, unmeasured - tailSkip, unmeasuredReason);
            }

            _sink ??= _context.DeclareOutput(new PcmFormat(Rate, _channels, 32, SampleFormat.Float32));
            _sink.Write(new PcmBlock(frame.FirstSample + tailSkip, tail, _channels, _stride, planar.AsSpan(tailSkip)));
        }

        if (frame.FailsChecksum)
        {
            // The decoder keeps its state, as after a sound packet (docs/design/damaged-units.md), and the twins start.
            OpenSpan(WithholdReason.ChecksumFailed);
        }

        return Math.Max(count, 0) + tail;
    }

    // Starts over as at the beginning of the stream.
    private void StartOver(long position)
    {
        _written.Reset();
        RaiseWithheld(position + Preroll, WithholdReason.AfterGap);
        OpenSpan(WithholdReason.AfterGap);
    }

    // Starts the twins, from a reset state; the disturbance follows their first packet.
    private void OpenSpan(WithholdReason reason)
    {
        if (_twins is null)
        {
            _twins = new Engine[TwinSpan.Twins];
            _twinPlanar = new float[TwinSpan.Twins][];
            for (int t = 0; t < TwinSpan.Twins; t++)
            {
                _twins[t] = new Engine(_streamChannels, _head.OutputGain);
            }
        }

        foreach (Engine twin in _twins)
        {
            twin.Reset();
        }

        _isDisturbancePending = true;
        _hasLost = true;
        _span.Open();
        _spanReason = reason;
    }

    // What a packet's frames of no data make of it: whether it has one, where the first one starts, and where the span the last one withholds ends.
    private readonly record struct Packet(bool Restarted, int ValidEnd, long EmptyFramesEnd);

    private void Charge(Engine decode, long units)
    {
        if (decode == _written)
        {
            _context.AddWork(units);
        }
        else
        {
            _context.AddTrialWork(units);
        }
    }

    private Packet DecodePacket(Engine decode, SampleBuffers lent, int samples, List<(int At, int Length)>? concealed)
    {
        var r = new IntReader(lent.Narrow);
        int streams = r.Next();
        if (streams != decode.Streams.Length)
        {
            throw new InvalidDataException("The entropy pass stored another number of streams than the decoder has");
        }

        bool restarted = false;
        int validEnd = samples;
        long emptyEnd = 0;
        decode.Ensure(_stride, _channels);
        Charge(decode, DecodeWork.ForSample(4) * samples * _channels);
        for (int s = 0; s < streams; s++)
        {
            int frames = r.Next();
            int position = 0;
            OpusStreamDecoder decoder = decode.Streams[s];
            float[][] pcm = decode.StreamPcm[s];
            for (int f = 0; f < frames; f++)
            {
                int kind = r.Next();
                int mode = r.Next();
                int bandwidth = r.Next();
                int size = r.Next();
                _ = r.Next();
                if (kind == 1)
                {
                    // No data: the stream starts over, and the frame and the 80 ms after it are withheld.
                    decoder.Reset();
                    restarted = true;
                    validEnd = Math.Min(validEnd, position);
                    emptyEnd = Math.Max(emptyEnd, position + size + Preroll);
                    for (int c = 0; c < _streamChannels[s]; c++)
                    {
                        Array.Clear(pcm[c], position, size);
                    }
                }
                else
                {
                    var flags = r;
                    if (concealed is not null && (flags.Next() & 8) != 0)
                    {
                        concealed.Add((position, Math.Min(Concealed, size)));
                    }

                    Charge(decode, ((long)size * _streamChannels[s] * (mode == 0 ? SilkOnlyUnits : mode == 1 ? SilkUnits + CeltUnits : CeltUnits)) + (mode == 0 ? 0 : CeltFrameUnits));
                    decoder.DecodeFrame(ref r, pcm, position, mode, bandwidth, size);
                }

                position += size;
            }
        }

        if (_demix is not null)
        {
            Charge(decode, DemixUnits * samples * _channels * _decodedChannels);
            Demix(decode, samples);
        }
        else
        {
            MapChannels(decode, samples);
        }

        return new Packet(restarted, validEnd, emptyEnd);
    }

    private void RaiseWithheld(long end, WithholdReason reason)
    {
        if (end > _withheldUntil)
        {
            _withheldUntil = end;
            _withheldReason = reason;
        }
    }

    public IReadOnlyList<ChecksumResult> Finish(DecodeEnd end) => [];
}
