using Encspect.Core;

namespace Encspect.Formats.Wav;

// The hand-over of an ADPCM or GSM 6.10 data chunk to the decoders "adpcm" and "gsm610" (docs/formats/wav.md, "ADPCM and GSM 6.10"). A session is started only for blocks the
// format chunk describes consistently: the layouts below are the ones the decoders know, from the plain (not extensible) format chunk.
internal static class BlockRoute
{
    // The layout of the first data chunk's blocks, or null where there is none to decode: another coding, a width other than 4 bits for ADPCM, no extra fields, a block alignment
    // that is not a whole number of the coding's groups, or samples that hold another stream.
    public static BlockCoding? CodingOf(State s, WaveFormat format)
    {
        if (s.Burst is not null || s.CarriedCodec is not null || s.WavlList is not null || s.SilentSamples != 0 || s.Data is null || s.IsBigEndian || format.Block is not { } extra || format.IsExtensible)
        {
            return null;
        }

        int channels = format.Channels;
        int align = format.BlockAlign;
        int rate = (int)Math.Min(format.SampleRate, int.MaxValue);
        switch (format.Tag)
        {
            case FormatTags.MicrosoftAdpcm when format.Bits == 4 && channels is 1 or 2 && align >= 7 * channels && extra.Pairs.Count > 0:
                return new BlockCoding
                {
                    Kind = BlockKind.MicrosoftAdpcm,
                    Channels = channels,
                    SampleRate = rate,
                    BlockBytes = align,
                    SamplesPerBlock = 2 + ((align - (7 * channels)) * 2 / channels),
                    Coefficients = extra.Pairs,
                };
            case FormatTags.ImaAdpcm when format.Bits == 4 && channels is >= 1 and <= AdpcmDecoderLimits.MaxChannels && align > 4 * channels && (align - (4 * channels)) % (4 * channels) == 0:
                return new BlockCoding
                {
                    Kind = BlockKind.ImaWav,
                    Channels = channels,
                    SampleRate = rate,
                    BlockBytes = align,
                    SamplesPerBlock = 1 + ((align - (4 * channels)) * 2 / channels),
                };
            case FormatTags.Gsm610 when channels == 1 && align == 65:
                return new BlockCoding { Kind = BlockKind.Gsm610Wav49, Channels = 1, SampleRate = rate, BlockBytes = 65, SamplesPerBlock = 320 };
            default:
                return null;
        }
    }

    // Starts the session, feeds it the blocks and finishes it with no checksum (the codings store none); null where there is no layout.
    public static StreamVerification? Run(State s, WaveFormat format, DataChunk data)
    {
        if (CodingOf(s, format) is not { } coding)
        {
            return null;
        }

        IDecodeSession session = s.Context.StartDecoding(coding.CodecId, new DecodeSetup
        {
            Stream = data.Node,
            Channels = coding.Channels,
            BitsPerSample = 16,
            Samples = coding.SamplesIn(data.Available),
            Block = coding,
            IsLossy = true,
        });
        if (session.IsDecoding)
        {
            BlockFeed.Run(session, s.Reader.Slice(data.Start, data.Available), data.Start, data.Available, coding, data.Node);
        }

        return session.Finish([]);
    }
}

internal static class AdpcmDecoderLimits
{
    public const int MaxChannels = 255;
}
