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
        if (s.Burst is not null || s.CarriedCodec is not null || s.WavlList is not null || s.SilentSamples != 0 || s.Data is null || s.IsBigEndian)
        {
            return null;
        }

        int channels = format.Channels;
        int align = format.BlockAlign;
        int rate = (int)Math.Min(format.SampleRate, int.MaxValue);
        if (format.IsExtensible && format.CodingTag is FormatTags.MicrosoftAdpcm or FormatTags.ImaAdpcm or FormatTags.Gsm610)
        {
            return Refused(format.CodingTag, channels, rate, align, "The coding is ADPCM or GSM 6.10 under the extensible format tag, whose blocks the decoders do not take");
        }

        if (format.IsExtensible || (format.Block is null && format.Tag != FormatTags.ImaAdpcm))
        {
            return null;
        }

        // IMA ADPCM's blocks are laid out by the block alignment alone (the decoder takes no field of the extra data), so a fmt chunk without wSamplesPerBlock still describes them.
        BlockExtra extra = format.Block ?? new BlockExtra(0, [], 0);

        if (format.Tag == FormatTags.ImaAdpcm && format.Bits != 4)
        {
            int width = format.Bits;
            return Refused(format.Tag, channels, rate, align, $"The coding is IMA ADPCM of {Counts.Number(width)} bits a sample, where the decoder takes 4");
        }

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

    // The position the fact chunk's count trims the decoded stage to, or null where it trims nothing: no fact chunk, a count of 0 (a placeholder, which is no count), or a count the blocks do not exceed.
    public static long? FactTrim(State s, BlockCoding coding) =>
        s.FactNode is not null && s.FactSamples64 > 0 && s.Data is { } data && s.FactSamples64 < (ulong)coding.SamplesIn(data.Available) ? (long)s.FactSamples64 : null;

    // A session that the decoder refuses with the reason (decode.not-possible), for the codings of the family that are named and not taken.
    private static BlockCoding Refused(int tag, int channels, int rate, int align, string reason) => new()
    {
        Kind = tag switch { FormatTags.MicrosoftAdpcm => BlockKind.MicrosoftAdpcm, FormatTags.ImaAdpcm => BlockKind.ImaWav, _ => BlockKind.Gsm610Wav49 },
        Channels = channels,
        SampleRate = rate,
        BlockBytes = align,
        SamplesPerBlock = 1,
        Refusal = reason,
    };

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
        // The fact chunk's count is the trimmed stage: the padding of the last block (the positions from the count on) is decoded and written, and the measurements leave it out as trimmed
        // samples (docs/design/lossy-decoders.md, decision 8). A count that the blocks do not reach trims nothing, and a file without a fact chunk trims nothing.
        if (FactTrim(s, coding) is { } trimmed)
        {
            session.Trim(0, trimmed);
        }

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
