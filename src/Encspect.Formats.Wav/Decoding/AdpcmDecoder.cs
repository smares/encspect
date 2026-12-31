using System.Globalization;
using Encspect.Core;

namespace Encspect.Formats.Wav.Decoding;

// The decoder of the ADPCM codings that WAV and AIFF-C store in blocks: Microsoft ADPCM, IMA ADPCM as WAVE and as QuickTime store it (docs/formats/wav.md, "ADPCM and GSM 6.10").
// Every block is self-contained (its header restarts the predictor), so the decoder keeps nothing from block to block, and a gap changes nothing. It is integer-only.
//
// IMA ADPCM: the IMA Digital Audio Focus and Technical Working Groups' "Recommended Practices for Enhancing Digital Audio Compatibility in Multimedia Systems", version 3.00
// (1992), the step table and the index adjustments; the block layouts are Microsoft's "Multimedia Data Standards Update" (1994) for WAVE and Apple's QuickTime File Format for "ima4".
// Microsoft ADPCM: the block layout, the adaptation table and the prediction of Microsoft's "Multimedia Data Standards Update" (1994), with the coefficient pairs the format chunk lists.
public sealed class AdpcmDecoder : IDecoder
{
    public string Id => BlockCoding.AdpcmCodecId;

    public bool DeclaresChecksums => false;

    public IFrameDecoder Open(DecodeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        BlockCoding coding = context.Setup.Block ?? throw new InvalidDataException("The stream does not state how its blocks are laid out");
        if (coding.Refusal is { } refusal)
        {
            throw new InvalidDataException(refusal);
        }

        if (coding.Kind is BlockKind.Gsm610 or BlockKind.Gsm610Wav49)
        {
            throw new InvalidDataException("The coding is not an ADPCM coding");
        }

        if (coding.Channels is < 1 or > MaxChannels)
        {
            throw new InvalidDataException($"The stream has {Counts.Number(coding.Channels)} channels, where 1 to {MaxChannels} are decoded");
        }

        if (coding.Kind == BlockKind.MicrosoftAdpcm)
        {
            if (coding.Channels > 2)
            {
                throw new InvalidDataException("Microsoft ADPCM is defined for mono and stereo only");
            }

            if (coding.Coefficients.Count is < 1 or > BlockCoding.MaxCoefficientPairs)
            {
                throw new InvalidDataException($"The format chunk lists {Counts.Number(coding.Coefficients.Count)} coefficient pairs, where 1 to {BlockCoding.MaxCoefficientPairs} are decoded");
            }
        }

        int minimum = coding.Kind switch
        {
            BlockKind.MicrosoftAdpcm => 7 * coding.Channels,
            BlockKind.ImaWav => 8 * coding.Channels,
            _ => 34 * coding.Channels,
        };
        if (coding.BlockBytes < minimum || coding.SamplesPerBlock < 1 || coding.SamplesPerBlock > MaxSamplesPerBlock)
        {
            throw new InvalidDataException($"The blocks of {Counts.Number(coding.BlockBytes)} bytes and {Counts.Number(coding.SamplesPerBlock)} samples do not fit the coding");
        }

        return new BlockDecoder(context, coding);
    }

    public const int MaxChannels = 255;

    // A block of 64 KiB as the format chunk's block alignment can state it holds fewer samples than this for every layout.
    private const int MaxSamplesPerBlock = 1 << 17;

    // Per sample of each channel on top of DecodeWork.ForSample: the table lookups, the update of the predictor and the step (set from DecoderWorkTests: the slowest case, "ima4", took 2.5 times the reference at 4).
    private const long WorkPerSample = 18;

    // The IMA recommendation's step table (89 entries) and index adjustments (indexed by the low three bits of a code).
    internal static readonly int[] StepTable =
    [
        7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97, 107, 118, 130, 143, 157, 173, 190, 209, 230, 253, 279, 307, 337,
        371, 408, 449, 494, 544, 598, 658, 724, 796, 876, 963, 1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428, 4871, 5358, 5894, 6484,
        7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899, 15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767,
    ];

    internal static readonly int[] IndexAdjustments = [-1, -1, -1, -1, 2, 4, 6, 8];

    // Microsoft ADPCM's adaptation table, indexed by the unsigned code.
    // No source states a limit for the delta that a stream can drive up (an encoder keeps it near the step of the signal), so it saturates, at the value that makes FFmpeg 6.1.1's
    // output on a probe of codes that grow it equal ((2^31 - 1) / 768, in the bracket of 2.78 to 3.10 million that the probe measured): docs/formats/wav.md.
    internal const int MaxDelta = 2796202;

    internal static readonly int[] Adaptation = [230, 230, 230, 230, 307, 409, 512, 614, 768, 614, 512, 409, 307, 230, 230, 230];

    private sealed class BlockDecoder : IFrameDecoder
    {
        private readonly DecodeContext _context;
        private readonly BlockCoding _coding;
        private readonly PcmFormat _format;
        private IPcmSink? _sink;
        private int[] _samples = [];
        private bool _cappedBlock;
        private int _cappedBlocks;

        public BlockDecoder(DecodeContext context, BlockCoding coding)
        {
            _context = context;
            _coding = coding;
            _format = new PcmFormat(coding.SampleRate, coding.Channels, 16, SampleFormat.Integer);
        }

        public int Decode(in CodedFrame frame)
        {
            ReadOnlySpan<byte> bytes = frame.Bytes.Span;
            long count = _coding.SamplesIn(bytes.Length);
            if (count <= 0)
            {
                return 0;
            }

            long total = count * _coding.Channels;
            if (total > 1 << 24)
            {
                throw new InvalidDataException($"The slice holds {Counts.Of(total, "sample", "samples")} over all channels, more than the {Counts.Number(1 << 24)} the decoder takes at once");
            }

            _context.AddWork((DecodeWork.ForSample(2) + WorkPerSample) * total);
            _context.CancellationToken.ThrowIfCancellationRequested();
            if (_samples.Length < total)
            {
                _samples = new int[total];
            }

            int stride = (int)count;
            int channels = _coding.Channels;
            int written = 0;
            int block = 0;
            while (written < count)
            {
                ReadOnlySpan<byte> data = bytes.Slice(block * _coding.BlockBytes, Math.Min(_coding.BlockBytes, bytes.Length - (block * _coding.BlockBytes)));
                _cappedBlock = false;
                int samples = _coding.Kind switch
                {
                    BlockKind.MicrosoftAdpcm => Microsoft(data, written, stride),
                    BlockKind.ImaWav => ImaWav(data, written, stride),
                    _ => ImaQuickTime(data, written, stride),
                };
                if (_cappedBlock)
                {
                    _cappedBlocks++;
                }

                written += samples;
                block++;
                if ((block & 255) == 0)
                {
                    _context.CancellationToken.ThrowIfCancellationRequested();
                }
            }

            if (_cappedBlocks > 0)
            {
                _context.AddFinding(Severity.Warning, "wav.adpcm-delta-capped", string.Create(CultureInfo.InvariantCulture, $"A block of Microsoft ADPCM drove its delta to the decoder's cap of {MaxDelta:N0} (no source states a cap); the decoder keeps it there."), frame.Node, _cappedBlocks);
                _cappedBlocks = 0;
            }

            _sink ??= _context.DeclareOutput(_format);
            _sink.Write(new PcmBlock(frame.FirstSample, written, channels, stride, _samples.AsSpan(0, (int)total)));
            return written;
        }

        public IReadOnlyList<ChecksumResult> Finish(DecodeEnd end) => [];

        // Microsoft's block: for each channel the index of its coefficient pair, then each channel's first delta, newest sample (sample 1) and the one before it (sample 2), as
        // 16-bit little-endian integers; the samples begin with sample 2 and sample 1 of each channel, and every byte after the header holds two codes, the high nibble first
        // (left, then right for stereo; the first sample, then the second for mono).
        private int Microsoft(ReadOnlySpan<byte> data, int at, int stride)
        {
            int channels = _coding.Channels;
            int header = 7 * channels;
            if (data.Length < header)
            {
                return 0;
            }

            Span<int> delta = stackalloc int[2];
            Span<int> sample1 = stackalloc int[2];
            Span<int> sample2 = stackalloc int[2];
            Span<int> c1 = stackalloc int[2];
            Span<int> c2 = stackalloc int[2];
            int position = 0;
            for (int c = 0; c < channels; c++)
            {
                int index = Math.Min(data[position++], _coding.Coefficients.Count - 1);
                (c1[c], c2[c]) = _coding.Coefficients[index];
            }

            for (int c = 0; c < channels; c++)
            {
                delta[c] = (short)(data[position] | (data[position + 1] << 8));
                position += 2;
            }

            for (int c = 0; c < channels; c++)
            {
                sample1[c] = (short)(data[position] | (data[position + 1] << 8));
                position += 2;
            }

            for (int c = 0; c < channels; c++)
            {
                sample2[c] = (short)(data[position] | (data[position + 1] << 8));
                position += 2;
            }

            int n = at;
            for (int c = 0; c < channels; c++)
            {
                _samples[(c * stride) + n] = sample2[c];
                _samples[(c * stride) + n + 1] = sample1[c];
            }

            n += 2;
            for (; position < data.Length; position++)
            {
                int code = data[position];
                if (channels == 1)
                {
                    _samples[n++] = MicrosoftSample(code >> 4, ref delta[0], ref sample1[0], ref sample2[0], c1[0], c2[0]);
                    _samples[n++] = MicrosoftSample(code & 15, ref delta[0], ref sample1[0], ref sample2[0], c1[0], c2[0]);
                }
                else
                {
                    _samples[n] = MicrosoftSample(code >> 4, ref delta[0], ref sample1[0], ref sample2[0], c1[0], c2[0]);
                    _samples[stride + n] = MicrosoftSample(code & 15, ref delta[1], ref sample1[1], ref sample2[1], c1[1], c2[1]);
                    n++;
                }
            }

            return n - at;
        }

        // The prediction is computed in 64 bits: crafted coefficient pairs of -32768 with samples of -32768 overflow 32.
        private int MicrosoftSample(int code, ref int delta, ref int sample1, ref int sample2, int c1, int c2)
        {
            long predicted = (((long)sample1 * c1) + ((long)sample2 * c2)) / 256;
            int signed = code >= 8 ? code - 16 : code;
            int value = (int)Math.Clamp(predicted + ((long)signed * delta), short.MinValue, short.MaxValue);
            int adapted = (Adaptation[code] * delta) >> 8;
            if (adapted > MaxDelta)
            {
                _cappedBlock = true;
            }

            delta = Math.Clamp(adapted, 16, MaxDelta);
            sample2 = sample1;
            sample1 = value;
            return value;
        }

        // Microsoft's IMA block: for each channel a header of a 16-bit predictor (the first sample), a step index and a reserved byte; then groups of 4 bytes for each channel in
        // turn, each holding 8 codes, the low nibble first.
        private int ImaWav(ReadOnlySpan<byte> data, int at, int stride)
        {
            int channels = _coding.Channels;
            int header = 4 * channels;
            if (data.Length < header)
            {
                return 0;
            }

            Span<int> predictor = stackalloc int[channels];
            Span<int> index = stackalloc int[channels];
            for (int c = 0; c < channels; c++)
            {
                predictor[c] = (short)(data[4 * c] | (data[(4 * c) + 1] << 8));
                index[c] = Math.Min((int)data[(4 * c) + 2], 88);
                _samples[(c * stride) + at] = predictor[c];
            }

            int groups = (data.Length - header) / (4 * channels);
            int n = at + 1;
            for (int g = 0; g < groups; g++)
            {
                for (int c = 0; c < channels; c++)
                {
                    int p = header + (((g * channels) + c) * 4);
                    int row = (c * stride) + n;
                    for (int b = 0; b < 4; b++)
                    {
                        int code = data[p + b];
                        _samples[row++] = Ima(code & 15, ref predictor[c], ref index[c]);
                        _samples[row++] = Ima(code >> 4, ref predictor[c], ref index[c]);
                    }
                }

                n += 8;
            }

            return n - at;
        }

        // QuickTime's packet: a 16-bit big-endian header whose top 9 bits are the predictor (the top 9 bits of a sample) and low 7 bits the step index, then 32 bytes of 64
        // codes, the low nibble first; the packets of the channels follow each other, 64 samples of each.
        private int ImaQuickTime(ReadOnlySpan<byte> data, int at, int stride)
        {
            int channels = _coding.Channels;
            int packets = data.Length / (34 * channels);
            for (int p = 0; p < packets; p++)
            {
                for (int c = 0; c < channels; c++)
                {
                    ReadOnlySpan<byte> packet = data.Slice(((p * channels) + c) * 34, 34);
                    int word = (packet[0] << 8) | packet[1];
                    int predictor = (short)(word & 0xFF80);
                    int index = Math.Min(word & 0x7F, 88);
                    int row = (c * stride) + at + (p * 64);
                    for (int b = 0; b < 32; b++)
                    {
                        int code = packet[2 + b];
                        _samples[row++] = Ima(code & 15, ref predictor, ref index);
                        _samples[row++] = Ima(code >> 4, ref predictor, ref index);
                    }
                }
            }

            return packets * 64;
        }

        private static int Ima(int code, ref int predictor, ref int index)
        {
            int step = StepTable[index];
            int diff = step >> 3;
            if ((code & 4) != 0)
            {
                diff += step;
            }

            if ((code & 2) != 0)
            {
                diff += step >> 1;
            }

            if ((code & 1) != 0)
            {
                diff += step >> 2;
            }

            predictor = Math.Clamp((code & 8) != 0 ? predictor - diff : predictor + diff, short.MinValue, short.MaxValue);
            index = Math.Clamp(index + IndexAdjustments[code & 7], 0, 88);
            return predictor;
        }
    }
}
