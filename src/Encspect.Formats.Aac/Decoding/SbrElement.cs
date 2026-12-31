using System.Runtime.CompilerServices;
using Encspect.Core;

namespace Encspect.Formats.Aac.Decoding;

// Where the high band follows MPEG Surround 2-1-2 (stereoConfigIndex 3), AnalyzeForUpmix follows ixheaacd_mps_esbr_synthesis_regrp and the fixed MPS_SBR_DELAY (ixheaacd_sbr_dec.c), and Process with an
// upmix, with SbrChannel.LoadUpmixed and ClearUpmixedHistory, follows ixheaacd_sbr_dec_from_mps (ixheaacd_sbr_dec.c; Apache License 2.0, Copyright (C) The Android Open Source Project; the notice is
// in THIRD-PARTY-NOTICES.md).
// The SBR decoding of one channel element (a single channel element or a channel pair): the header and its frequency tables, the envelope and noise floor values (as coded: start values and
// differences across frequency or time, dequantized with the balance of a coupled pair), and the reconstruction of each channel's high band (SbrChannel). Without a usable payload in a
// frame the element only upsamples: the low band goes through the analysis and the synthesis alone, which libxaac does for a frame without SBR data too.
internal sealed class SbrElement
{
    private readonly int _slots;
    private readonly bool _lowDelay;
    private const float InputScale = 32768f;

    // The synthesis bank's gain for this analysis bank (measured by SbrQmfTests: the chain's gain on a sinusoid in a low band).
    internal const float OutputScale = 1f / (32768f * 64f);

    private int _channels;
    private readonly int _rate;
    private readonly int _bands;
    private readonly int _borderUnit;
    private readonly SbrChannel[] _channel;
    private readonly float[][] _re;
    private readonly float[][] _im;
    private readonly float[][] _energy = [new float[8 * 64], new float[8 * 64]];
    private readonly float[][] _noise = [new float[2 * 8], new float[2 * 8]];
    private readonly int[] _header = new int[16];
    private readonly float[] _chirp = new float[8];
    private readonly float[] _scaled;
    private readonly SbrQmf _secondQmf = new();
    private readonly SbrChannel?[] _analysis = new SbrChannel?[2];
    private bool _afterUpmix;
    private SbrLayout? _layout;
    private bool _hasHeader;
    private int _previousKx = 32;
    private int _previousPvcMode;

    private readonly int[] _pvcFrame = new int[SbrRecord.ChannelStride];

    // The buffers are for a channel pair; Configure sets how many channels the element serves.
    private readonly bool _downsampled;
    private readonly bool _esbr;
    internal const int EsbrHarmonicDelay = 32;

    // UsacDecoder.ForComparison.
    public bool ForComparison
    {
        init
        {
            foreach (SbrChannel channel in _channel)
            {
                channel.ForComparison = value;
            }
        }
    }

    // esbr: USAC's enhanced SBR (the tables of ISO/IEC 23003-3 7.5, envelopes of up to 8, bs_sbr_preprocessing and inter-TES); isHarmonic: the stream's configuration has harmonic SBR, which
    // delays the low band by ESBR_HBE_DELAY_OFFSET slots whichever patching a frame uses.
    // bands: the analysis bank's width (32; 24 for the ratio 8:3 and 16 for 4:1, whose core frames of 768 and 1,024 samples make 32 and 64 slots).
    public SbrElement(int rate, int lines = 1024, bool lowDelay = false, bool downsampled = false, bool esbr = false, bool isHarmonic = false, int bands = 32, bool isLdMps = false)
    {
        _bands = bands;
        _borderUnit = lowDelay ? 1 : bands == 16 ? 4 : 2;
        _esbr = esbr;
        _downsampled = downsampled;
        _channels = 1;
        _rate = rate;
        _slots = lines / bands;
        _lowDelay = lowDelay;
        _scaled = new float[lines];
        _channel = new SbrChannel[2];
        _re = new float[2][];
        _im = new float[2][];
        for (int c = 0; c < 2; c++)
        {
            _channel[c] = new SbrChannel(_slots, lowDelay, isHarmonic ? EsbrHarmonicDelay * (_borderUnit / 2) : 0, esbr, bands, isLdMps);
            _re[c] = new float[_slots * 64];
            _im[c] = new float[_slots * 64];
        }
    }

    // The QMF domain of the frame (32 slots of 64 bands) of a channel, before the synthesis: parametric stereo works on it.
    public ReadOnlySpan<float> Real(int channel) => _re[channel];

    public ReadOnlySpan<float> Imaginary(int channel) => _im[channel];

    // The six low band slots that follow the frame's (analysis slots 26 to 31 of the frame, carried to the front of the buffer): parametric stereo's hybrid analysis looks that far ahead.
    public ReadOnlySpan<float> LookAheadReal(int channel) => _channel[channel].LowRe.AsSpan(SbrChannel.Offset * 64, 6 * 64);

    public ReadOnlySpan<float> LookAheadImaginary(int channel) => _channel[channel].LowIm.AsSpan(SbrChannel.Offset * 64, 6 * 64);

    public SbrChannel Channel(int channel) => _channel[channel];

    // The element serves width channels from now on (1 or 2); a change of width starts its state again, and allocates nothing.
    public void Configure(int width)
    {
        if (width != _channels)
        {
            _channels = width;
            Reset();
        }
    }

    public bool IsActive { get; private set; }

    // MPEG Surround 2-1-2 follows: the three lowest QMF bands are taken six slots later, where its hybrid filter's delay has them aligned with the others (ixheaacd_esbr_synthesis_regrp).
    public bool Regroup { get; set; }

    private SbrChannel? _residual;
    private const int HybridDelay = 6;

    public int Bands => _bands;

    public int Kx => _layout?.Kx ?? 32;

    public int K2 => _layout?.K2 ?? 64;

    // SbrChannel.IsChirpUnsettled of the last frame, of any channel, and whether a failed unit is why.
    public bool IsChirpUnsettled => _channel.Take(_channels).Any(static x => x.IsChirpUnsettled);

    public bool IsChirpUnsettledByFailure => _channel.Take(_channels).Where(static x => x.IsChirpUnsettled).All(static x => x.IsChirpUnsettledByFailure);

    // SbrChannel.IsTailDoubtful of the last frame, of any channel (one with PVC has one).
    public bool IsTailDoubtful => _channel.Take(_channels).Any(static x => x.IsTailDoubtful);

    public bool IsTailDoubtfulByFailure => _channel.Take(_channels).Where(static x => x.IsTailDoubtful).All(static x => x.IsTailDoubtfulByFailure);

    public void ForgetChirp(bool failed)
    {
        foreach (SbrChannel channel in _channel)
        {
            channel.ForgetChirp(failed);
        }
    }

    // Resets what crosses frames, at a loss.
    public void Reset()
    {
        foreach (SbrChannel channel in _channel)
        {
            channel.Reset(_esbr);
        }

        _secondQmf.Reset();
        _residual?.Reset(_esbr);
        foreach (SbrChannel? analysis in _analysis)
        {
            analysis?.Reset(_esbr);
        }

        _hasHeader = false;
        _layout = null;
        _previousKx = 32;
    }

    // One frame: the core's samples of each channel (the AAC LC decoder's output, scaled to full scale 1, the channels in planes of stride samples) and the frame's SBR slot, or none. Fills the QMF domain; Synthesize turns it into samples.
    // upmix: MPEG Surround 2-1-2 with stereoConfigIndex 3, whose upmixed channels (not the core's samples) are what the high band is made from (AnalyzeForUpmix ran before the upmix).
    public void Process(float[] core, int firstChannel, int stride, ReadOnlySpan<int> slot, UsacMpsDecoder? upmix = null)
    {
        // libxaac's from_mps writes the low band below the current crossover for every slot.
        _afterUpmix = upmix is not null;
        bool valid = !slot.IsEmpty && slot[SbrRecord.Valid] == 1 && (slot[SbrRecord.Pair] == 1) == (_channels == 2);
        bool reset = false;
        foreach (SbrChannel channel in _channel)
        {
            channel.ClearChirpUnsettled();
        }

        if (valid)
        {
            int previousKx = _previousKx;
            if (_esbr && slot[SbrRecord.HasHeader] != 0)
            {
                // libxaac starts the id a PVC frame may reuse from 0 where the header turns PVC on.
                if (_previousPvcMode == 0 && slot[SbrRecord.PvcMode] != 0)
                {
                    for (int c = 0; c < _channels; c++)
                    {
                        _channel[c].Pvc!.PreviousId = 0;
                    }
                }

                _previousPvcMode = slot[SbrRecord.PvcMode];
            }

            reset = UpdateHeader(slot);
            valid = _layout is not null;

            if (!_esbr && valid && IsActive && _layout!.Kx > previousKx)
            {
                for (int c = 0; c < _channels; c++)
                {
                    _channel[c].ClearRaisedCrossover(previousKx, _layout.Kx);
                }
            }
        }

        for (int c = 0; c < _channels; c++)
        {
            if (upmix is not null)
            {
                if (reset)
                {
                    _channel[c].ResetState(_esbr);
                    if (valid)
                    {
                        _channel[c].ClearUpmixedHistory(_previousKx, 2 + (slot[SbrRecord.FirstChannel + (c * SbrRecord.ChannelStride) + SbrRecord.Borders] * _borderUnit));
                    }
                }

                _channel[c].LoadUpmixed(upmix.Real(c), upmix.Imaginary(c), valid ? Math.Min(_layout!.Kx, _bands) : _bands);
                continue;
            }

            for (int i = 0; i < _scaled.Length; i++)
            {
                _scaled[i] = core[((firstChannel + c) * stride) + i] * InputScale;
            }

            if (reset)
            {
                _channel[c].ResetState(_esbr);
            }

            _channel[c].Analyze(_scaled);
        }

        IsActive = valid;
        if (valid)
        {
            DecodeValues(slot);
            int primingPitch = _channel[0].PreviousPitch;
            for (int c = 0; c < _channels; c++)
            {
                ReadOnlySpan<int> frame = slot.Slice(SbrRecord.FirstChannel + (c * SbrRecord.ChannelStride), SbrRecord.ChannelStride);
                bool pvc = _esbr && frame[SbrRecord.IsPvc] != 0;
                if (pvc)
                {
                    frame.CopyTo(_pvcFrame);
                    _channel[c].BuildPvcGrid(_pvcFrame);
                    frame = _pvcFrame;
                }

                _channel[c].Transpose(_layout!, reset, frame[SbrRecord.PitchInBins], primingPitch);
                _channel[c].Generate(_layout!, frame, _chirp, slot[SbrRecord.Preprocessing] != 0);

                // The chirp factors of the next frame compare its modes with this frame's (4.6.18.6.2, Table 4.194), so they are stored after the generator has read the previous ones.
                for (int k = 0; k < _layout!.Noise; k++)
                {
                    _channel[c].PreviousInverseFilter[k] = frame[SbrRecord.InverseFilterMode + k];
                }

                if (pvc)
                {
                    SbrChannel channel = _channel[c];
                    channel.Pvc!.Process(slot[SbrRecord.PvcMode], frame[SbrRecord.PvcNoiseMode] != 0, frame.Slice(SbrRecord.PvcIds, 16), _layout!.Kx, channel.PvcStart, channel.LowEnergy(), channel.PvcOutput);
                    channel.NextSinusoid(frame, out int sinusoidStart, out int sinusoidLength);
                    channel.AdjustPvc(_layout!, frame, slot, _noise[c], sinusoidStart, sinusoidLength, reset);
                    Assemble(c, channel.PvcStart * _borderUnit);
                }
                else
                {
                    _channel[c].Pvc?.NotPvc(_layout!.Kx);
                    _channel[c].Adjust(_layout!, frame, slot, _energy[c], _noise[c], reset);
                    Assemble(c, frame[SbrRecord.Borders] * _borderUnit);
                }
            }

            _previousKx = _layout!.Kx;
        }
        else
        {
            for (int c = 0; c < _channels; c++)
            {
                Assemble(c, 0);
            }
        }

        for (int c = 0; c < _channels; c++)
        {
            _channel[c].Carry();
        }
    }

    // Whether the frame's first envelope and first noise floor of the channel are coded across frequency, so that the values of the frame before no longer matter (ISO/IEC 14496-3 4.6.18.3.2,
    // bs_df_env and bs_df_noise of sbr_dtdf). An eSBR frame that predicts its envelopes from the core's spectrum (PVC, ISO/IEC 23003-3, 7.5) states no envelope: there the noise floor is coded
    // across frequency and the first prediction filter id is stated, not taken over from the frame before (-1). Such a frame leaves the envelope values as they are, so the caller has to watch
    // for a later frame that adds to them (CodesEnvelopeAlongTime). A frame without usable SBR data leaves the state as it was.
    internal static bool CodesAcrossFrequency(bool isActive, ReadOnlySpan<int> slot, int channel, bool esbr)
    {
        if (!isActive || slot.IsEmpty || slot[SbrRecord.Valid] != 1)
        {
            return false;
        }

        ReadOnlySpan<int> frame = slot.Slice(SbrRecord.FirstChannel + (channel * SbrRecord.ChannelStride), SbrRecord.ChannelStride);
        bool isEnvelopeStated = esbr && frame[SbrRecord.IsPvc] != 0
            ? frame[SbrRecord.PvcIds] >= 0
            : frame[SbrRecord.EnvelopeCount] > 0 && frame[SbrRecord.EnvelopeTime] == 0;
        return isEnvelopeStated && frame[SbrRecord.NoiseCount] > 0 && frame[SbrRecord.NoiseTime] == 0;
    }

    // Whether the frame codes the channel's first envelope along time, adding to the values of the last frame that coded one; null where the frame codes no envelope (PVC, or no usable
    // SBR data).
    internal static bool? CodesEnvelopeAlongTime(ReadOnlySpan<int> slot, int channel)
    {
        if (slot.IsEmpty || slot[SbrRecord.Valid] != 1)
        {
            return null;
        }

        ReadOnlySpan<int> frame = slot.Slice(SbrRecord.FirstChannel + (channel * SbrRecord.ChannelStride), SbrRecord.ChannelStride);
        return frame[SbrRecord.IsPvc] == 0 && frame[SbrRecord.EnvelopeCount] > 0 ? frame[SbrRecord.EnvelopeTime] != 0 : null;
    }

    // The columns of the frame, as the synthesis takes them: the low band below the crossover, the generated and adjusted band above it (the crossover of the frame before, for the columns
    // before this frame's first envelope).
    private void Assemble(int channel, int stop)
    {
        SbrChannel source = _channel[channel];
        int kx = IsActive ? _layout!.Kx : 32;
        for (int l = 0; l < _slots; l++)
        {
            int cross = l < stop && !_afterUpmix ? _previousKx : kx;
            int row = (l + SbrChannel.Offset) * 64;
            int target = l * 64;
            for (int k = 0; k < 64; k++)
            {
                if (k < cross)
                {
                    int from = Regroup && k < 3 ? row + (HybridDelay * 64) : row;
                    _re[channel][target + k] = source.LowRe[from + k];
                    _im[channel][target + k] = source.LowIm[from + k];
                }
                else if (IsActive || l < stop)
                {
                    _re[channel][target + k] = source.HighRe[row + k];
                    _im[channel][target + k] = source.HighIm[row + k];
                }
                else
                {
                    _re[channel][target + k] = 0;
                    _im[channel][target + k] = 0;
                }
            }
        }
    }

    // MPEG Surround 2-1-2 with stereoConfigIndex 3: both core channels go through the analysis alone, and the QMF domains (the analysis bank's bands, the three lowest taken six slots later)
    // are what the upmix takes (ixheaacd_mps_esbr_synthesis_regrp); the high band comes after the upmix (Process with an upmix).
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void AnalyzeForUpmix(float[] core, int firstChannel, int stride, float[][] re, float[][] im)
    {
        for (int c = 0; c < 2; c++)
        {
            SbrChannel analysis = _analysis[c] ??= new SbrChannel(_slots, false, 0, _esbr, _bands);
            for (int i = 0; i < _scaled.Length; i++)
            {
                _scaled[i] = core[((firstChannel + c) * stride) + i] * InputScale;
            }

            analysis.Analyze(_scaled);
            Array.Clear(re[c]);
            Array.Clear(im[c]);
            for (int l = 0; l < _slots; l++)
            {
                // libxaac fixes the delay at MPS_SBR_DELAY (6 slots, plus the generator's 2) whatever the ratio, where the analysis of the ratio 4:1 otherwise waits 12.
                int row = (l + SbrChannel.Offset + analysis.Delay - (HybridDelay + SbrChannel.Offset)) * 64;
                for (int k = 0; k < _bands; k++)
                {
                    int from = k < 3 ? row + (HybridDelay * 64) : row;
                    re[c][(l * 64) + k] = analysis.LowRe[from + k];
                    im[c][(l * 64) + k] = analysis.LowIm[from + k];
                }
            }

            analysis.Carry();
        }
    }

    // The residual channel of MPEG Surround 2-1-2: its core samples go through the analysis alone, and the QMF domain (32 bands) is taken as the downmix's low band is.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void AnalyzeResidual(float[] core, int channel, int stride, float[] re, float[] im)
    {
        SbrChannel residual = _residual ??= new SbrChannel(_slots, false, _channel[0].ExtraDelay, _esbr, _bands);
        for (int i = 0; i < _scaled.Length; i++)
        {
            _scaled[i] = core[(channel * stride) + i] * InputScale;
        }

        residual.Analyze(_scaled);
        Array.Clear(re);
        Array.Clear(im);
        for (int l = 0; l < _slots; l++)
        {
            int row = (l + SbrChannel.Offset) * 64;
            for (int k = 0; k < _bands; k++)
            {
                int from = k < 3 ? row + (HybridDelay * 64) : row;
                re[(l * 64) + k] = residual.LowRe[from + k];
                im[(l * 64) + k] = residual.LowIm[from + k];
            }
        }

        residual.Carry();
    }

    // The 64-band synthesis of a channel's QMF domain (or of a domain parametric stereo made) into 2,048 samples.
    public void Synthesize(int channel, ReadOnlySpan<float> re, ReadOnlySpan<float> im, Span<float> output) => Synthesize(_channel[channel].Qmf, re, im, output);

    // The same for the second channel parametric stereo makes from a single channel element's.
    public void SynthesizeSecond(ReadOnlySpan<float> re, ReadOnlySpan<float> im, Span<float> output) => Synthesize(_secondQmf, re, im, output);

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Synthesize(SbrQmf qmf, ReadOnlySpan<float> re, ReadOnlySpan<float> im, Span<float> output)
    {
        Span<float> block = stackalloc float[64];
        if (_downsampled)
        {
            for (int l = 0; l < _slots; l++)
            {
                if (_lowDelay)
                {
                    qmf.SynthesizeDownsampled(re.Slice(l * 64, 32), im.Slice(l * 64, 32), block);
                }
                else
                {
                    qmf.SynthesizeDownsampledStandard(re.Slice(l * 64, 32), im.Slice(l * 64, 32), block);
                }

                for (int k = 0; k < 32; k++)
                {
                    output[(l * 32) + k] = block[k] * OutputScale;
                }
            }

            return;
        }

        for (int l = 0; l < _slots; l++)
        {
            qmf.Synthesize(re.Slice(l * 64, 64), im.Slice(l * 64, 64), block, 64);
            for (int k = 0; k < 64; k++)
            {
                output[(l * 64) + k] = block[k] * OutputScale;
            }
        }
    }

    // The header's fields of the slot; true where the frequency tables changed (the standard's reset).
    private bool UpdateHeader(ReadOnlySpan<int> slot)
    {
        bool same = _hasHeader;
        for (int i = SbrRecord.AmpRes; i <= SbrRecord.SmoothingMode && same; i++)
        {
            same &= _header[i] == slot[i];
        }

        bool tablesSame = same || (_hasHeader && _header[SbrRecord.StartFrequency] == slot[SbrRecord.StartFrequency] && _header[SbrRecord.StopFrequency] == slot[SbrRecord.StopFrequency]
            && _header[SbrRecord.XoverBand] == slot[SbrRecord.XoverBand] && _header[SbrRecord.FrequencyScale] == slot[SbrRecord.FrequencyScale]
            && _header[SbrRecord.AlterScale] == slot[SbrRecord.AlterScale] && _header[SbrRecord.NoiseBands] == slot[SbrRecord.NoiseBands]);
        for (int i = SbrRecord.AmpRes; i <= SbrRecord.SmoothingMode; i++)
        {
            _header[i] = slot[i];
        }

        if (tablesSame && _layout is not null)
        {
            return false;
        }

        var header = new SbrHeader
        {
            AmpRes = slot[SbrRecord.AmpRes],
            StartFrequency = slot[SbrRecord.StartFrequency],
            StopFrequency = slot[SbrRecord.StopFrequency],
            XoverBand = slot[SbrRecord.XoverBand],
            FrequencyScale = slot[SbrRecord.FrequencyScale],
            AlterScale = slot[SbrRecord.AlterScale],
            NoiseBands = slot[SbrRecord.NoiseBands],
        };
        (SbrTables? tables, _) = Sbr.Tables(header, _rate, _esbr, _bands == 16);
        _hasHeader = true;
        _layout = tables is null ? null : new SbrLayout(tables, _rate, _bands);
        return true;
    }

    // The envelope and noise floor values of each channel: the sums of what is coded, across frequency from the start value or across time from the frame before, and then their energies
    // (ISO/IEC 14496-3 4.6.18.3.5 and 4.6.18.3.6; ixheaacd_process_del_cod_env_data, ixheaacd_calc_noise_floor and ixheaacd_sbr_env_dequant_coup).
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void DecodeValues(ReadOnlySpan<int> slot)
    {
        SbrLayout layout = _layout!;
        bool coupled = slot[SbrRecord.Coupling] != 0;
        Span<int> level = stackalloc int[8 * 64];
        Span<int> noise = stackalloc int[2 * 8];
        Span<int> second = stackalloc int[8 * 64];
        Span<int> secondNoise = stackalloc int[2 * 8];
        for (int c = 0; c < _channels; c++)
        {
            ReadOnlySpan<int> frame = slot.Slice(SbrRecord.FirstChannel + (c * SbrRecord.ChannelStride), SbrRecord.ChannelStride);
            SbrChannel state = _channel[c];

            // A coupled pair's second channel codes the balance in steps of two (libxaac's env_data_tbl_comp_factor).
            int step = coupled && c == 1 ? 2 : 1;
            Span<int> values = c == 0 ? level : second;
            Span<int> noises = c == 0 ? noise : secondNoise;
            int envelopes = _esbr && frame[SbrRecord.IsPvc] != 0 ? 0 : frame[SbrRecord.EnvelopeCount];
            int[] previous = state.PreviousEnvelope;
            int limit = 70 >> (frame[SbrRecord.ChannelAmpRes] & 1);
            int at = 0;
            for (int e = 0; e < envelopes; e++)
            {
                bool high = frame[SbrRecord.FrequencyResolution + e] != 0;
                int count = high ? layout.High : layout.Low;
                ReadOnlySpan<int> coded = frame.Slice(SbrRecord.Envelope + (e * SbrRecord.EnvelopeStride), SbrRecord.EnvelopeStride);
                bool time = frame[SbrRecord.EnvelopeTime + e] != 0;
                int sum = 0;
                for (int k = 0; k < count; k++)
                {
                    int value;
                    if (time)
                    {
                        value = previous[high ? k : LowToHigh(layout, k)] + (coded[k] * step);
                    }
                    else
                    {
                        value = k == 0 ? coded[0] * step : sum + (coded[k] * step);
                        sum = value;
                    }

                    values[at + k] = value;
                }

                // The frame's later envelopes continue from this one, on the high resolution bands.
                for (int k = 0; k < count; k++)
                {
                    if (high)
                    {
                        previous[k] = values[at + k];
                    }
                    else
                    {
                        int first = LowToHigh(layout, k);
                        int span = k == 0 && (layout.High & 1) != 0 ? 1 : 2;
                        for (int s = 0; s < span; s++)
                        {
                            previous[first + s] = values[at + k];
                        }
                    }
                }

                at += count;
            }

            for (int i = 0; i < at; i++)
            {
                values[i] = Math.Clamp(values[i], 0, limit);
            }

            for (int i = 0; i < layout.High; i++)
            {
                previous[i] = Math.Clamp(previous[i], 0, limit);
            }

            int noiseCount = frame[SbrRecord.NoiseCount];
            int bands = layout.Noise;
            for (int n = 0; n < noiseCount; n++)
            {
                ReadOnlySpan<int> coded = frame.Slice(SbrRecord.Noise + (n * SbrRecord.NoiseStride), SbrRecord.NoiseStride);
                bool time = frame[SbrRecord.NoiseTime + n] != 0;
                int sum = 0;
                for (int k = 0; k < bands; k++)
                {
                    int value;
                    if (time)
                    {
                        value = (n == 0 ? state.PreviousNoise[k] : noises[((n - 1) * 8) + k]) + (coded[k] * step);
                    }
                    else
                    {
                        value = k == 0 ? coded[0] * step : sum + (coded[k] * step);
                        sum = value;
                    }

                    noises[(n * 8) + k] = value;
                }
            }

            for (int n = 0; n < noiseCount; n++)
            {
                for (int k = 0; k < bands; k++)
                {
                    noises[(n * 8) + k] = Math.Clamp(noises[(n * 8) + k], 0, 35);
                }
            }

            for (int k = 0; k < bands; k++)
            {
                state.PreviousNoise[k] = noises[((noiseCount - 1) * 8) + k];
            }
        }

        Span<int> counts = stackalloc int[2];
        for (int c = 0; c < _channels; c++)
        {
            ReadOnlySpan<int> frame = slot.Slice(SbrRecord.FirstChannel + (c * SbrRecord.ChannelStride), SbrRecord.ChannelStride);
            int total = 0;
            for (int e = 0; e < (_esbr && frame[SbrRecord.IsPvc] != 0 ? 0 : frame[SbrRecord.EnvelopeCount]); e++)
            {
                total += frame[SbrRecord.FrequencyResolution + e] != 0 ? layout.High : layout.Low;
            }

            counts[c] = total;
        }

        ReadOnlySpan<int> first0 = slot.Slice(SbrRecord.FirstChannel, SbrRecord.ChannelStride);
        int ampRes = first0[SbrRecord.ChannelAmpRes] & 1;
        double a = ampRes == 0 ? 0.5 : 1.0;
        if (!coupled)
        {
            for (int c = 0; c < _channels; c++)
            {
                ReadOnlySpan<int> frame = slot.Slice(SbrRecord.FirstChannel + (c * SbrRecord.ChannelStride), SbrRecord.ChannelStride);
                double ca = (frame[SbrRecord.ChannelAmpRes] & 1) == 0 ? 0.5 : 1.0;
                Span<int> values = c == 0 ? level : second;
                Span<int> noises = c == 0 ? noise : secondNoise;
                for (int i = 0; i < counts[c]; i++)
                {
                    _energy[c][i] = (float)(64 * DetMath.Pow(2.0, values[i] * ca));
                }

                for (int n = 0; n < frame[SbrRecord.NoiseCount]; n++)
                {
                    for (int k = 0; k < layout.Noise; k++)
                    {
                        _noise[c][(n * layout.Noise) + k] = (float)DetMath.PowerOfTwo(6 - noises[(n * 8) + k]);
                    }
                }
            }
        }
        else
        {
            double pan = ampRes == 0 ? 24.0 : 12.0;
            for (int i = 0; i < counts[0]; i++)
            {
                double tl = level[i];
                double tr = second[i];
                _energy[0][i] = (float)(64 * (DetMath.Pow(2.0, (tl * a) + 1) / (1 + DetMath.Pow(2.0, (pan - tr) * a))));
                _energy[1][i] = (float)(64 * (DetMath.Pow(2.0, (tl * a) + 1) / (1 + DetMath.Pow(2.0, (tr - pan) * a))));
            }

            for (int n = 0; n < first0[SbrRecord.NoiseCount]; n++)
            {
                for (int k = 0; k < layout.Noise; k++)
                {
                    double tl = noise[(n * 8) + k];
                    double tr = secondNoise[(n * 8) + k];
                    _noise[0][(n * layout.Noise) + k] = (float)(DetMath.PowerOfTwo(6 - (int)tl + 1) / (1 + DetMath.PowerOfTwo(12 - (int)tr)));
                    _noise[1][(n * layout.Noise) + k] = (float)(DetMath.PowerOfTwo(6 - (int)tl + 1) / (1 + DetMath.PowerOfTwo((int)tr - 12)));
                }
            }
        }
    }

    // The high resolution band a low resolution band starts at.
    private static int LowToHigh(SbrLayout layout, int band) => (layout.High & 1) != 0 ? (band == 0 ? 0 : (2 * band) - 1) : 2 * band;
}
