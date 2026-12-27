// Reading derived from libspeex 1.2.1 (stereo.c: speex_std_stereo_request_handler, speex_decode_stereo_int; speexdec.c: the frame loop), Copyright (c) 2002-2008 Jean-Marc Valin
// and Xiph.org Foundation and the other holders named in its COPYING, under the BSD 3-clause license. The license text is in THIRD-PARTY-NOTICES.md.

using Encspect.Core;
using static Encspect.Formats.Speex.Decoding.Fixed;

namespace Encspect.Formats.Speex.Decoding;

internal sealed class FrameDecoder : IFrameDecoder
{
    // Per output sample of the decoded band besides the fixed DecodeWork.ForSample of each channel: the synthesis and the enhancer, set by DecoderWorkTests
    // (docs/design/decoders.md, "As built: the Speex decoder's work weights").
    internal static ReadOnlySpan<long> SynthesisUnits => [133, 139, 121];

    // How many times the trial decodes are disturbed again after they first agree (TwinSpan). One round left cuts off by up to 56 LSB in encodes of decaying notes.
    private const int TrialRounds = 2;

    // After a gap the first 0.4 s are not written: the excitation history of the pitch predictor and the synthesis filters settle slowly. A decoder that starts over, cut at
    // every packet of the fixtures' speech, is within 16 least significant bits of the one that went on from the 21st frame of 20 ms in 90 % of the cuts (narrowband 18,
    // wideband and ultra-wideband 21), and from the 25th in 99 % (scripts/fixtures/speex_convergence.py, docs/design/lossy-decoders.md, "As built: Speex"). From when the
    // audio is measured again is what TwinSpan says.
    internal const int WithheldFrames = 20;

    private enum State
    {
        Fresh,
        Valid,
        Lost,
    }

    private readonly DecodeContext _context;
    private readonly int _rate;
    private readonly int _mode;
    private readonly int _frameSize;
    private readonly int _channels;
    private readonly TwinSpan _span;
    private WithholdReason _spanReason;
    private State _state = State.Fresh;
    private int _withheldLeft;

    // The decode whose output is written, and after a loss the twins (TwinSpan).
    private readonly Synthesis _written;
    private Synthesis[]? _twins;
    private int[] _planar = [];
    private int[][] _twinPlanar = [];
    private IPcmSink? _sink;

    public FrameDecoder(DecodeContext context, SpeexHeader header)
    {
        _context = context;
        _rate = header.Rate;
        _mode = header.Mode;
        _frameSize = 160 << _mode;
        _channels = header.DecodedChannels;
        _span = new TwinSpan(header.Rate, TrialRounds);
        _written = new Synthesis(_mode, _channels);
    }

    public int Decode(in CodedFrame frame)
    {
        SampleBuffers lent = _context.LentBuffers;
        if (lent.IsEmpty)
        {
            throw new InvalidDataException("The packet was not walked into the lent buffers");
        }

        _context.CancellationToken.ThrowIfCancellationRequested();
        int frames = frame.Samples / _frameSize;
        long frameWork = checked(((DecodeWork.ForSample(2) * _channels) + SynthesisUnits[_mode]) * _frameSize);
        _context.AddWork(checked(((DecodeWork.ForSample(2) * _channels) + SynthesisUnits[_mode]) * frame.Samples));
        if (_state == State.Lost || (frame.FollowsGap && _state == State.Valid))
        {
            StartOver();
        }
        else if (frame.FollowsGap)
        {
            // A stream that begins with a gap has a decoder that starts as the trial decoders do: nothing is left unwritten, but it is measured only once they agree.
            OpenSpan(WithholdReason.AfterGap);
        }

        // A packet that cannot be decoded leaves the decoder in a state libspeex would not have: it starts over at the next packet.
        _state = State.Lost;
        int samples = frames * _frameSize;
        if (_planar.Length < _channels * samples)
        {
            _planar = new int[_channels * samples];
        }

        // The samples at the packet's start that are not to be measured.
        int unmeasured = 0;
        for (int f = 0; f < frames; f++)
        {
            _context.CancellationToken.ThrowIfCancellationRequested();
            ReadOnlySpan<int> fields = lent.Narrow.Slice(f * SpeexLayout.FrameInts, SpeexLayout.FrameInts);
            int at = f * _frameSize;
            bool readsUnknown = _written.ReadsUnknown(fields);
            if (readsUnknown && !_span.IsOpen)
            {
                Watch(fields);
            }

            if (_span.IsOpen)
            {
                _context.AddTrialWork(TwinSpan.Twins * frameWork);
                EnsureTwins(samples);
                for (int t = 0; t < TwinSpan.Twins; t++)
                {
                    _twins![t].TakeShared(_written);
                    _twins[t].Decode(fields, _twinPlanar[t].AsSpan(at), samples);
                }
            }

            _written.Decode(fields, _planar.AsSpan(at), samples);
            if (_span.IsOpen)
            {
                // A frame without a submode is noise at one rounded level, which decoders in different states can make alike.
                bool codesSignal = fields[SpeexLayout.NarrowbandSubmode] != 0;
                int left = _span.Compare(frame.FirstSample + at, at, _frameSize, codesSignal, !readsUnknown, _planar, _twinPlanar, samples, _channels, 1);
                if (left > 0)
                {
                    unmeasured = at + left;
                }

                if (_span.TakeRound(out int round))
                {
                    for (int t = 0; t < TwinSpan.Twins; t++)
                    {
                        _twins![t].Nudge(t, round);
                    }
                }
            }

            _written.Confirm(fields, !_span.IsOpen || _span.IsAgreeing);

            // The stereo gains move toward their targets and round, so what a loss leaves them open by is bounded without the twins.
            if (_written.IsStereoInDoubt)
            {
                unmeasured = at + _frameSize;
            }
        }

        _state = State.Valid;
        int written = Write(frame, samples, unmeasured);
        if (frame.FailsChecksum)
        {
            // The decoder keeps its state, as after a sound packet (docs/design/damaged-units.md), and the twins start.
            OpenSpan(WithholdReason.ChecksumFailed);
        }

        return written;
    }

    public IReadOnlyList<ChecksumResult> Finish(DecodeEnd end) => [];

    // Starts over as at the beginning of the stream.
    private void StartOver()
    {
        _written.Reset();
        _withheldLeft = WithheldFrames * _frameSize;
        OpenSpan(WithholdReason.AfterGap);
    }

    // Starts the twins, from a reset state with a disturbance in it.
    private void OpenSpan(WithholdReason reason)
    {
        _written.Forget();
        MakeTwins();
        for (int t = 0; t < TwinSpan.Twins; t++)
        {
            _twins![t].Reset();
            _twins[t].Disturb(t);
            _twins[t].TakeBound(t, _written);
        }

        _span.Open();
        _spanReason = reason;
    }

    // A frame reads a memory that is still open: the twins become the written decode with the two ends of it.
    private void Watch(ReadOnlySpan<int> fields)
    {
        MakeTwins();
        for (int t = 0; t < TwinSpan.Twins; t++)
        {
            _twins![t].CopyFrom(_written);
            _twins[t].TakeBound(t, _written);
        }

        _span.Watch(_written.IsNearlyCertain(fields));
    }

    private void EnsureTwins(int samples)
    {
        for (int t = 0; t < TwinSpan.Twins; t++)
        {
            if (_twinPlanar[t].Length < _channels * samples)
            {
                _twinPlanar[t] = new int[_channels * samples];
            }
        }
    }

    private void MakeTwins()
    {
        if (_twins is null)
        {
            _twins = new Synthesis[TwinSpan.Twins];
            _twinPlanar = new int[TwinSpan.Twins][];
            for (int t = 0; t < TwinSpan.Twins; t++)
            {
                _twins[t] = new Synthesis(_mode, _channels);
                _twinPlanar[t] = [];
            }
        }
    }

    // Writes the packet's samples to the sink as planar integers, leaving out the span after a gap (Withhold). Returns the samples written.
    private int Write(in CodedFrame frame, int samples, int unmeasured)
    {
        int withheld = Math.Min(_withheldLeft, samples);
        if (withheld > 0)
        {
            _context.Withhold(frame.FirstSample, withheld, WithholdReason.AfterGap);
            _withheldLeft -= withheld;
        }

        int count = samples - withheld;
        if (count == 0)
        {
            return 0;
        }

        if (unmeasured > withheld)
        {
            _context.WithholdFromMeasurements(frame.FirstSample + withheld, unmeasured - withheld, _spanReason);
        }

        _sink ??= _context.DeclareOutput(new PcmFormat(_rate, _channels, 16, SampleFormat.Integer)
        {
            ChannelLayout = _channels == 1 ? ChannelLayouts.Mono : ChannelLayouts.Stereo,
        });
        if (withheld > 0)
        {
            for (int channel = 0; channel < _channels; channel++)
            {
                _planar.AsSpan((channel * samples) + withheld, count).CopyTo(_planar.AsSpan(channel * samples, count));
            }
        }

        _sink.Write(new PcmBlock(frame.FirstSample + withheld, count, _channels, samples, _planar));
        return count;
    }

    // The state one decode of the stream carries from frame to frame.
    private sealed class Synthesis
    {
        private static readonly short[] RatioQuant = [8192, 10332, 13009, 16384];

        private readonly int _frameSize;
        private readonly int _channels;
        private readonly Narrowband? _narrowband;
        private readonly Subband? _subband;
        private readonly short[] _output;

        // The stereo state of speex_stereo.h (RealSpeexStereoState): balance and energy ratio from the last request, the smoothed gains of the channels.
        private int _balance = 65536;
        private int _energyRatio = 16384;
        private int _smoothLeft = 16384;
        private int _smoothRight = 16384;

        // The least and the greatest value the stream's smoothed stereo gains can have: after a loss 0 and 32767 until a balance request states their targets again.
        private int _leastLeft = 16384;
        private int _greatestLeft = 16384;
        private int _leastRight = 16384;
        private int _greatestRight = 16384;
        private bool _isBalanceUnknown;

        // Whether a sample of the last frame could differ by more than 2 least significant bits between the two ends of the gains.
        public bool IsStereoInDoubt { get; private set; }

        public Synthesis(int mode, int channels)
        {
            _frameSize = 160 << mode;
            _channels = channels;
            _narrowband = mode == 0 ? new Narrowband(false) : null;
            _subband = mode == 0 ? null : new Subband(mode == 2);
            _output = new short[2 * _frameSize];
        }

        // Starts over as at the beginning of the stream.
        public void Reset()
        {
            _narrowband?.Reset();
            _subband?.Reset();
            Array.Clear(_output);
            _balance = 65536;
            _energyRatio = 16384;
            _smoothLeft = 16384;
            _smoothRight = 16384;
            _leastLeft = _greatestLeft = _leastRight = _greatestRight = 16384;
            _isBalanceUnknown = false;
        }

        // What the stream had before a loss is not known any more.
        public void Forget()
        {
            (_narrowband ?? _subband!.Lowest).Forget();
            _subband?.Forget();
            _leastLeft = _leastRight = 0;
            _greatestLeft = _greatestRight = short.MaxValue;
            _isBalanceUnknown = true;
        }

        // Whether the frame reads a memory that may not be the stream's.
        public bool ReadsUnknown(ReadOnlySpan<int> fields) =>
            (fields[SpeexLayout.NarrowbandSubmode] == 1 && !(_narrowband ?? _subband!.Lowest).IsVocCertain) || ReadsUnwritten(fields);

        // Whether what such a frame reads is off by little: the mean within 4, and nothing unwritten.
        public bool IsNearlyCertain(ReadOnlySpan<int> fields) => (_narrowband ?? _subband!.Lowest).VocWidth <= 4 && !ReadsUnwritten(fields);

        private bool ReadsUnwritten(ReadOnlySpan<int> fields) =>
            _subband?.ReadsUnwritten(fields, false) ?? _narrowband!.ReadsUnwritten(fields[SpeexLayout.NarrowbandSubmode], false);

        // The frame has been decoded (isAgreeing: no trial decode differs from this one at its end).
        public void Confirm(ReadOnlySpan<int> fields, bool isAgreeing)
        {
            _narrowband?.Confirm(fields[SpeexLayout.NarrowbandSubmode], isAgreeing);
            _subband?.Confirm(fields, isAgreeing);
        }

        public void TakeBound(int twin, Synthesis written)
        {
            (_narrowband ?? _subband!.Lowest).TakeBound(twin, written._narrowband ?? written._subband!.Lowest);
            _subband?.TakeBound(twin, written._subband!);
        }

        public void CopyFrom(Synthesis other)
        {
            _narrowband?.CopyFrom(other._narrowband!);
            _subband?.CopyFrom(other._subband!);
        }

        public void Nudge(int twin, int round)
        {
            _narrowband?.Nudge(twin, round);
            _subband?.Nudge(twin, round);
        }

        public void Disturb(int twin)
        {
            _narrowband?.Disturb(twin);
            _subband?.Disturb(twin);
        }

        // Takes from the written decode what the trial decodes are not to be compared by: the noise generators' states, so that the noise they make does not set them
        // apart, and the stereo state, whose rounding stops short of the target from either side and would keep them apart for good. The stream's own stereo gains are
        // bounded instead (IsStereoInDoubt).
        public void TakeShared(Synthesis other)
        {
            _balance = other._balance;
            _energyRatio = other._energyRatio;
            _smoothLeft = other._smoothLeft;
            _smoothRight = other._smoothRight;
            _narrowband?.TakeNoise(other._narrowband!);
            _subband?.TakeNoise(other._subband!);
        }

        // One frame into planes that are stride apart.
        public void Decode(ReadOnlySpan<int> fields, Span<int> planes, int stride)
        {
            if (_channels == 2 && (fields[SpeexLayout.Stereo] & 1) != 0)
            {
                int request = fields[SpeexLayout.Stereo];
                int sign = (request & 2) != 0 ? -1 : 1;
                _balance = Exp(Mult16_16(sign, Shl16((request >> 2) & 31, 9)));
                _energyRatio = RatioQuant[(request >> 7) & 3];
                _isBalanceUnknown = false;
            }

            if (_narrowband is not null)
            {
                _narrowband.Decode(fields.Slice(SpeexLayout.Narrowband), fields[SpeexLayout.NarrowbandSubmode], _output, default);
            }
            else
            {
                _subband!.Decode(fields, _output, default);
            }

            if (_channels == 2)
            {
                DecodeStereo(_output, _frameSize);
                for (int i = 0; i < _frameSize; i++)
                {
                    planes[i] = _output[2 * i];
                    planes[stride + i] = _output[(2 * i) + 1];
                }
            }
            else
            {
                for (int i = 0; i < _frameSize; i++)
                {
                    planes[i] = _output[i];
                }
            }
        }

        private static short Smooth(int gain, int target) => (short)Pshr(Mult16_16(gain, 32113) + Mult16_16(target, 655), 15);

        // speex_decode_stereo_int: the mono frame becomes interleaved left and right, in place, from the last end.
        private void DecodeStereo(Span<short> data, int frameSize)
        {
            int eRight = (short)Divide(4194304, Sqrt(Mult16_32_Q15(_energyRatio, 65536 + _balance)));
            int eLeft = (short)(Mult16_16(Sqrt(_balance), eRight) >> 8);
            IsStereoInDoubt = false;
            for (int i = frameSize - 1; i >= 0; i--)
            {
                int tmp = data[i];
                _smoothLeft = Smooth(_smoothLeft, eLeft);
                _smoothRight = Smooth(_smoothRight, eRight);
                if (!_isBalanceUnknown)
                {
                    _leastLeft = Smooth(_leastLeft, eLeft);
                    _greatestLeft = Smooth(_greatestLeft, eLeft);
                    _leastRight = Smooth(_leastRight, eRight);
                    _greatestRight = Smooth(_greatestRight, eRight);
                }

                IsStereoInDoubt |= Math.Max(_greatestLeft - _leastLeft, _greatestRight - _leastRight) * Math.Abs(tmp) > 2 * 16384;
                data[2 * i] = (short)Mult16_16_P14(_smoothLeft, tmp);
                data[(2 * i) + 1] = (short)Mult16_16_P14(_smoothRight, tmp);
            }
        }
    }
}
