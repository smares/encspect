using Encspect.Core;

namespace Encspect.Formats.Wav.Decoding;

// Copyright 1992, 1993, 1994 by Jutta Degener and Carsten Bormann, Technische Universitaet Berlin (libgsm 1.0.22, which this decoder follows): any use of that software is permitted
// provided that the notice is not removed and that neither the authors nor the Technische Universitaet Berlin are deemed to have made any representations as to its suitability for any
// purpose nor are held responsible for any defects; there is absolutely no warranty. The full notice is in THIRD-PARTY-NOTICES.md.
//
// The decoder of GSM 6.10 full-rate speech (ETSI GSM 06.10, "Full rate speech transcoding"): 33-byte frames of 160 samples as AIFF-C "GSM " holds them, and the 65-byte
// blocks of two frames that WAVE format tag 0x0031 holds. The synthesis follows libgsm 1.0.22 (Jutta Degener and Carsten Bormann, Technische Universitaet Berlin), which carries
// the permissive notice in THIRD-PARTY-NOTICES.md: its saturating 16-bit arithmetic, its tables and its order of operations are what makes the output bit-exact.
// The state (the long-term history, the short-term filter, the de-emphasis) carries from frame to frame; a gap resets it. The output has the low three bits of each sample zero
// (the 13-bit codec's output, scaled to 16 bits). It is integer-only.
public sealed class Gsm610Decoder : IDecoder
{
    public string Id => BlockCoding.GsmCodecId;

    public bool DeclaresChecksums => false;

    public IFrameDecoder Open(DecodeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        BlockCoding coding = context.Setup.Block ?? throw new InvalidDataException("The stream does not state how its blocks are laid out");
        if (coding.Refusal is { } refusal)
        {
            throw new InvalidDataException(refusal);
        }

        if (coding.Kind is not (BlockKind.Gsm610 or BlockKind.Gsm610Wav49))
        {
            throw new InvalidDataException("The coding is not GSM 6.10");
        }

        if (coding.Channels != 1)
        {
            throw new InvalidDataException($"GSM 6.10 codes one channel, and the stream has {coding.Channels}");
        }

        int bytes = coding.Kind == BlockKind.Gsm610 ? 33 : 65;
        int samples = coding.Kind == BlockKind.Gsm610 ? 160 : 320;
        if (coding.BlockBytes != bytes || coding.SamplesPerBlock != samples)
        {
            throw new InvalidDataException($"The blocks of {coding.BlockBytes} bytes and {coding.SamplesPerBlock} samples are not those of GSM 6.10 ({bytes} bytes and {samples} samples)");
        }

        return new FrameDecoder(context, coding);
    }

    // Per sample: the short-term synthesis filter of 8 taps, the long-term prediction, the de-emphasis and the saturating arithmetic of every step (set from DecoderWorkTests: 4 times the reference at 14).
    private const long WorkPerSample = 64;

    // libgsm's table.c: the dequantization of the log-area ratios (B scaled by two, MIC and INVA, Table 4.1 and 4.2), the gain levels (Table 4.3b) and the mantissas (Table 4.6).
    private static readonly int[] LarB2 = [0, 0, 4096, -5120, 188, -3584, -682, -2288];

    private static readonly int[] LarMin = [-32, -32, -16, -16, -8, -8, -4, -4];

    private static readonly int[] LarInvA = [13107, 13107, 13107, 13107, 19223, 17476, 31454, 29708];

    private static readonly int[] GainLevels = [3277, 11469, 21299, 32767];

    private static readonly int[] Mantissas = [18431, 20479, 22527, 24575, 26623, 28671, 30719, 32767];

    private static readonly int[] LarWidths = [6, 6, 5, 5, 4, 4, 3, 3];

    private sealed class FrameDecoder : IFrameDecoder
    {
        private readonly DecodeContext _context;
        private readonly BlockCoding _coding;
        private readonly PcmFormat _format;
        private IPcmSink? _sink;
        private int[] _samples = [];

        // libgsm's gsm_state, as far as the decoder uses it.
        private readonly int[] _history = new int[280];
        private readonly int[] _lar = new int[16];
        private readonly int[] _v = new int[9];
        private int _lastLar;
        private int _lag = 40;
        private int _emphasis;

        public FrameDecoder(DecodeContext context, BlockCoding coding)
        {
            _context = context;
            _coding = coding;
            _format = new PcmFormat(coding.SampleRate, 1, 16, SampleFormat.Integer);
        }

        // The frames after a lost one whose output the decoder withholds: the long-term predictor reaches back 120 samples, with a gain that can be 1, and the short-term filter has no
        // finite memory, so the state a lost frame leaves cannot be rebuilt. Measured on the fixtures (the decoder reset at a lost frame against the decoder that kept the state), the
        // largest difference of a frame falls under 1 % of full scale (about 330 of 32,768) from the fifth frame on (docs/design/lossy-decoders.md, "As built: ADPCM and GSM 6.10").
        private const int WithheldFrames = 5;

        private int _withheldFrames;

        private void Reset()
        {
            Array.Clear(_history);
            Array.Clear(_lar);
            Array.Clear(_v);
            _lastLar = 0;
            _lag = 40;
            _emphasis = 0;
            _withheldFrames = WithheldFrames;
        }

        public int Decode(in CodedFrame frame)
        {
            if (frame.FollowsGap)
            {
                Reset();
            }

            ReadOnlySpan<byte> bytes = frame.Bytes.Span;
            long count = _coding.SamplesIn(bytes.Length);
            if (count <= 0)
            {
                return 0;
            }

            if (count > 1 << 24)
            {
                throw new InvalidDataException($"The slice holds {Counts.Of(count, "sample", "samples")}, more than the {1 << 24} the decoder takes at once");
            }

            _context.AddWork((DecodeWork.ForSample(2) + WorkPerSample) * count);
            _context.CancellationToken.ThrowIfCancellationRequested();
            if (_samples.Length < count)
            {
                _samples = new int[count];
            }

            Span<int> parameters = stackalloc int[76];
            long position = frame.FirstSample;
            long runPosition = position;
            int filled = 0;
            int written = 0;
            int invalid = 0;
            int frames = 0;
            int step = _coding.Kind == BlockKind.Gsm610 ? 33 : 65;
            for (int p = 0; p < bytes.Length; p += step)
            {
                int available = Math.Min(step, bytes.Length - p);
                if (available < 33)
                {
                    break;
                }

                ReadOnlySpan<byte> block = bytes.Slice(p, available);
                int inBlock = _coding.Kind == BlockKind.Gsm610 || available < 65 ? 1 : 2;
                for (int f = 0; f < inBlock; f++)
                {
                    if (_coding.Kind == BlockKind.Gsm610)
                    {
                        // libgsm refuses a frame whose first nibble is not 0xD (the magic of the format). Its 160 samples are lost (a gap in the output), the filters' state is gone with it, and
                        // the decoder withholds the frames after it.
                        if ((block[0] >> 4) != 0xD)
                        {
                            Flush(ref filled, runPosition, ref written);
                            invalid++;
                            Reset();
                            position += 160;
                            continue;
                        }

                        Unpack(block, 4, false, parameters);
                    }
                    else
                    {
                        Unpack(block, f * 260, true, parameters);
                    }

                    Synthesize(parameters, filled);
                    if (_withheldFrames > 0)
                    {
                        _withheldFrames--;
                        Flush(ref filled, runPosition, ref written);
                        _context.Withhold(position, 160, WithholdReason.AfterGap);
                    }
                    else
                    {
                        if (filled == 0)
                        {
                            runPosition = position;
                        }

                        filled += 160;
                    }

                    position += 160;
                }

                if ((++frames & 63) == 0)
                {
                    _context.CancellationToken.ThrowIfCancellationRequested();
                }
            }

            Flush(ref filled, runPosition, ref written);
            if (invalid > 0)
            {
                _context.AddFinding(Severity.Warning, "decode.frame-invalid", $"{Counts.Of(invalid, "frame", "frames")} of GSM 6.10 did not start with the magic nibble 0xD, so {(invalid == 1 ? "it was" : "they were")} not decoded; the {WithheldFrames} frames after {(invalid == 1 ? "it are" : "each run of them are")} withheld from the measurements.", frame.Node, invalid);
            }

            return written;
        }

        private void Flush(ref int filled, long position, ref int written)
        {
            if (filled == 0)
            {
                return;
            }

            _sink ??= _context.DeclareOutput(_format);
            _sink.Write(new PcmBlock(position, filled, 1, filled, _samples.AsSpan(0, filled)));
            written += filled;
            filled = 0;
        }

        public IReadOnlyList<ChecksumResult> Finish(DecodeEnd end) => [];

        // The 260 bits of a frame in the order of ETSI 06.10 Table 1.1: the eight log-area ratios, then four times the lag (7), the gain (2), the grid (2), the maximum (6) and 13
        // pulses (3 each). The standard frame holds them most significant bit first after its magic nibble; the WAVE block holds two frames' bits back to back, least significant
        // bit of each byte first.
        private static void Unpack(ReadOnlySpan<byte> data, int start, bool leastSignificantFirst, Span<int> parameters)
        {
            int bit = start;
            int k = 0;
            for (int i = 0; i < 8; i++)
            {
                parameters[k++] = Read(data, ref bit, LarWidths[i], leastSignificantFirst);
            }

            for (int j = 0; j < 4; j++)
            {
                parameters[k++] = Read(data, ref bit, 7, leastSignificantFirst);
                parameters[k++] = Read(data, ref bit, 2, leastSignificantFirst);
                parameters[k++] = Read(data, ref bit, 2, leastSignificantFirst);
                parameters[k++] = Read(data, ref bit, 6, leastSignificantFirst);
                for (int i = 0; i < 13; i++)
                {
                    parameters[k++] = Read(data, ref bit, 3, leastSignificantFirst);
                }
            }
        }

        private static int Read(ReadOnlySpan<byte> data, ref int bit, int width, bool leastSignificantFirst)
        {
            int value = 0;
            for (int i = 0; i < width; i++, bit++)
            {
                int index = bit >> 3;
                int b = index < data.Length ? (leastSignificantFirst ? (data[index] >> (bit & 7)) & 1 : (data[index] >> (7 - (bit & 7))) & 1) : 0;
                if (leastSignificantFirst)
                {
                    value |= b << i;
                }
                else
                {
                    value = (value << 1) | b;
                }
            }

            return value;
        }

        // Gsm_Decoder (decode.c): four subframes of RPE decoding and long-term synthesis, the short-term synthesis filter, then the de-emphasis.
        private void Synthesize(ReadOnlySpan<int> p, int at)
        {
            Span<int> excitation = stackalloc int[160];
            Span<int> pulses = stackalloc int[13];
            Span<int> erp = stackalloc int[40];
            int[] history = _history;
            for (int j = 0; j < 4; j++)
            {
                int o = 8 + (j * 17);
                int lag = p[o];
                int gain = p[o + 1];
                int grid = p[o + 2];
                int maximum = p[o + 3];
                for (int i = 0; i < 13; i++)
                {
                    pulses[i] = p[o + 4 + i];
                }

                RpeDecoding(maximum, grid, pulses, erp);

                // Gsm_Long_Term_Synthesis_Filtering (long_term.c): a lag outside 40 to 120 keeps the previous one.
                int nr = lag is < 40 or > 120 ? _lag : lag;
                _lag = nr;
                int brp = GainLevels[gain];
                for (int k = 0; k < 40; k++)
                {
                    history[120 + k] = Add(erp[k], MultR(brp, history[120 + k - nr]));
                }

                for (int k = 0; k < 40; k++)
                {
                    excitation[(j * 40) + k] = history[120 + k];
                }

                for (int k = 0; k < 120; k++)
                {
                    history[k] = history[40 + k];
                }
            }

            ShortTermSynthesis(p, excitation, at);
            for (int k = 0; k < 160; k++)
            {
                int msr = Add(_samples[at + k], MultR(_emphasis, 28180));
                _emphasis = msr;
                _samples[at + k] = (short)(Add(msr, msr) & 0xFFF8);
            }
        }

        // Gsm_RPE_Decoding (rpe.c): the exponent and mantissa of the coded maximum, the inverse quantization of the 13 pulses and their placement on the grid.
        private static void RpeDecoding(int maximum, int grid, ReadOnlySpan<int> pulses, Span<int> erp)
        {
            int exponent = 0;
            if (maximum > 15)
            {
                exponent = (maximum >> 3) - 1;
            }

            int mantissa = maximum - (exponent << 3);
            if (mantissa == 0)
            {
                exponent = -4;
                mantissa = 7;
            }
            else
            {
                while (mantissa <= 7)
                {
                    mantissa = (mantissa << 1) | 1;
                    exponent--;
                }

                mantissa -= 8;
            }

            int factor = Mantissas[mantissa];
            int shift = Sub(6, exponent);
            int round = ShiftLeft(1, Sub(shift, 1));
            erp.Clear();
            for (int i = 0; i < 13; i++)
            {
                int temp = ((pulses[i] << 1) - 7) << 12;
                temp = MultR(factor, temp);
                temp = Add(temp, round);
                erp[grid + (3 * i)] = ShiftRight(temp, shift);
            }
        }

        // Gsm_Short_Term_Synthesis_Filter (short_term.c): the decoded log-area ratios, interpolated with the previous frame's over four stretches of 13, 14, 13 and 120 samples.
        private void ShortTermSynthesis(ReadOnlySpan<int> p, ReadOnlySpan<int> input, int at)
        {
            int current = _lastLar ^ 1;
            int previous = _lastLar;
            _lastLar = current;
            Span<int> larpp = _lar.AsSpan(current * 8, 8);
            ReadOnlySpan<int> before = _lar.AsSpan(previous * 8, 8);
            for (int i = 0; i < 8; i++)
            {
                int temp = (short)(Add(p[i], LarMin[i]) << 10);
                temp = Sub(temp, LarB2[i]);
                temp = MultR(LarInvA[i], temp);
                larpp[i] = Add(temp, temp);
            }

            Span<int> rp = stackalloc int[8];
            for (int i = 0; i < 8; i++)
            {
                rp[i] = Add(Add(before[i] >> 2, larpp[i] >> 2), before[i] >> 1);
            }

            Filter(rp, 0, 13, input, at);
            for (int i = 0; i < 8; i++)
            {
                rp[i] = Add(before[i] >> 1, larpp[i] >> 1);
            }

            Filter(rp, 13, 14, input, at);
            for (int i = 0; i < 8; i++)
            {
                rp[i] = Add(Add(before[i] >> 2, larpp[i] >> 2), larpp[i] >> 1);
            }

            Filter(rp, 27, 13, input, at);
            for (int i = 0; i < 8; i++)
            {
                rp[i] = larpp[i];
            }

            Filter(rp, 40, 120, input, at);
        }

        // LARp_to_rp (the reflection coefficients from the interpolated log-area ratios) and Short_term_synthesis_filtering, over count samples from first.
        private void Filter(Span<int> larp, int first, int count, ReadOnlySpan<int> input, int at)
        {
            Span<int> rrp = stackalloc int[8];
            for (int i = 0; i < 8; i++)
            {
                int value = larp[i];
                int magnitude = value < 0 ? (value == short.MinValue ? short.MaxValue : -value) : value;
                int converted = magnitude < 11059 ? magnitude << 1 : magnitude < 20070 ? magnitude + 11059 : Add(magnitude >> 2, 26112);
                rrp[i] = value < 0 ? -converted : converted;
            }

            int[] v = _v;
            for (int k = first; k < first + count; k++)
            {
                int sri = input[k];
                for (int i = 7; i >= 0; i--)
                {
                    sri = Sub(sri, MultR(rrp[i], v[i]));
                    v[i + 1] = Add(v[i], MultR(rrp[i], sri));
                }

                _samples[at + k] = sri;
                v[0] = sri;
            }
        }
    }

    // add.c: 16-bit saturating arithmetic and the rounding multiplication of Q15 values.
    private static int Add(int a, int b) => Math.Clamp(a + b, short.MinValue, short.MaxValue);

    private static int Sub(int a, int b) => Math.Clamp(a - b, short.MinValue, short.MaxValue);

    private static int MultR(int a, int b) => a == short.MinValue && b == short.MinValue ? short.MaxValue : (int)(((long)a * b) + 16384 >> 15);

    private static int ShiftLeft(int a, int n) => n >= 16 ? 0 : n <= -16 ? (a < 0 ? -1 : 0) : n < 0 ? ShiftRight(a, -n) : (short)(a << n);

    private static int ShiftRight(int a, int n) => n >= 16 ? (a < 0 ? -1 : 0) : n <= -16 ? 0 : n < 0 ? (short)(a << -n) : a >> n;
}
