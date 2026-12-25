using Encspect.Core;

namespace Encspect.Formats.Mp4;

public sealed partial class Mp4Parser
{
    // Whether the codec parser and decoder set up from the sample description a track is read by read another description's samples rightly. Bit rates, buffer sizes
    // and other figures about the whole stream do not matter, nor does anything a coding states in each frame. The read description's key is built once, and one of
    // another length is told apart before its bytes are copied, so that the work grows with the bytes of the descriptions and not with their product.
    private static Func<SampleEntry, bool> ReadAlikeWith(SampleEntry read)
    {
        string? codec = CodecOf(read);
        ReadOnlyMemory<byte> first = read.DecoderSpecificInfo is { } a ? a.Span.ToArray() : default;
        byte[] alac = codec == "alac" ? AlacKey(first.Span) : [];
        AacSetup? aac = codec == "aac" ? AacSetup.Read(first.Span) : null;
        PcmCoding? pcm = codec == PcmSamples ? PcmOf(read)! with { ChannelLayout = null } : null;
        return other =>
        {
            if (ReferenceEquals(read, other) || codec is null)
            {
                return true;
            }

            if (CodecOf(other) != codec)
            {
                return false;
            }

            ReadOnlySpan<byte> own = first.Span;
            ReadOnlySpan<byte> second = other.DecoderSpecificInfo is { } b ? b.Span : default;
            return codec switch
            {
                // Their frames state their own setup.
                "mpeg-audio" or "ac-3" or "e-ac-3" or "dts" or "truehd" => true,
                PcmSamples => read.Channels == other.Channels && pcm == PcmOf(other)! with { ChannelLayout = null },
                "aac" => aac is { } key ? AacSetup.Read(second) is { } next && key.Reads(next) : own.SequenceEqual(second),
                "alac" => alac.Length == second.Length && alac.AsSpan().SequenceEqual(AlacKey(second)),
                "flac" => IsFlacAlike(own, second),
                // OpusHead: the channel count, the output gain, which the decoder applies, and the mapping family and table (RFC 7845, section 5.1). The pre-skip
                // trims the start of a stream only, and the input rate says nothing about the packets.
                "opus" when own.Length >= 19 && second.Length >= 19 => own.Length == second.Length && own[9] == second[9] && own[16..].SequenceEqual(second[16..]),
                _ => own.SequenceEqual(second),
            };
        };
    }

    // Whether two descriptions that are read alike state different figures about the stream as a whole, which then hold for their own part only: FLAC's STREAMINFO
    // (block and frame sizes, total samples, MD5) and ALAC's largest frame.
    private static bool StatesOtherFigures(string? codec, SampleEntry read, SampleEntry other)
    {
        ReadOnlySpan<byte> first = read.DecoderSpecificInfo is { } a ? a.Span : default;
        ReadOnlySpan<byte> second = other.DecoderSpecificInfo is { } b ? b.Span : default;
        if (codec == "flac")
        {
            return first.Length >= 38 && second.Length >= 38 && !first[4..38].SequenceEqual(second[4..38]);
        }

        int at = AlacConfigAt(first) + 12;
        return codec == "alac" && first.Length >= at + 4 && second.Length >= at + 4 && !first.Slice(at, 4).SequenceEqual(second.Slice(at, 4));
    }

    // ALACSpecificConfig without maxFrameBytes and avgBitRate, which an encoder fills from the stream it wrote (ALACMagicCookieDescription.txt). An older cookie
    // wraps the config in a "frma" atom and an "alac" atom header.
    private static byte[] AlacKey(ReadOnlySpan<byte> cookie)
    {
        byte[] key = cookie.ToArray();
        int config = AlacConfigAt(cookie);
        if (key.Length >= config + 20)
        {
            key.AsSpan(config + 12, 8).Clear();
        }

        return key;
    }

    // Where ALACSpecificConfig starts in a cookie.
    private static int AlacConfigAt(ReadOnlySpan<byte> cookie) =>
        cookie.Length >= 8 && cookie[4..8].SequenceEqual("frma"u8) ? 24 : cookie.Length >= 8 && cookie[4..8].SequenceEqual("alac"u8) ? 12 : 0;

    // The sample rate, channels and bits of a sample of the STREAMINFO block that comes first (RFC 9639, section 8.2): 28 bits after its block and frame sizes.
    private static bool IsFlacAlike(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second) =>
        first.Length >= 18 && second.Length >= 18 && (first[0] & 0x7F) == 0 && (second[0] & 0x7F) == 0
            ? first[14..17].SequenceEqual(second[14..17]) && (first[17] & 0xF0) == (second[17] & 0xF0)
            : first.SequenceEqual(second);

    // What an AudioSpecificConfig (ISO/IEC 14496-3, 1.6.2.1) of AAC Main, LC, SSR or LTP with a channel configuration says about reading access units: the core's object
    // type, rate, channels and frame length, and SBR and parametric stereo. Any other one is its bytes.
    private readonly record struct AacSetup(int Type, int Rate, int Channels, int IsShort, int ExtensionRate, bool IsStereoByParameters, bool SaysNoSbr)
    {
        // Whether a reader set up from this one reads the other's access units rightly. Signaled absent and not signaled differ where SBR can be left unsignaled, at
        // core rates up to 24 kHz (1.6.5): a reader told there is none does not apply the SBR data it finds (AacConfig's HasSbr).
        public bool Reads(AacSetup other) =>
            this with { SaysNoSbr = false } == other with { SaysNoSbr = false } && !(SaysNoSbr && !other.SaysNoSbr && other.ExtensionRate == 0 && Rate <= 24000);

        public static AacSetup? Read(ReadOnlySpan<byte> config)
        {
            int position = 0;
            int type = ObjectTypeAt(config, ref position);
            int rate = RateAt(config, ref position);
            int channels = BitsAt(config, ref position, 4);
            int extensionRate = 0;
            bool isStereoByParameters = type == 29;
            if (type is 5 or 29)
            {
                extensionRate = RateAt(config, ref position);
                type = ObjectTypeAt(config, ref position);
            }

            if (type is < 1 or > 4 || rate <= 0 || channels <= 0)
            {
                return null;
            }

            int isShort = BitsAt(config, ref position, 1);
            if (BitsAt(config, ref position, 1) == 1)
            {
                BitsAt(config, ref position, 14);
            }

            if (isShort < 0 || BitsAt(config, ref position, 1) != 0)
            {
                return null;
            }

            // The backward compatible signaling after the core's configuration.
            bool saysNoSbr = false;
            if (extensionRate == 0 && BitsAt(config, ref position, 11) == 0x2B7 && ObjectTypeAt(config, ref position) == 5)
            {
                int present = BitsAt(config, ref position, 1);
                saysNoSbr = present == 0;
                if (present == 1)
                {
                    extensionRate = RateAt(config, ref position);
                    isStereoByParameters = BitsAt(config, ref position, 11) == 0x548 && BitsAt(config, ref position, 1) == 1;
                }
            }

            return new AacSetup(type, rate, channels, isShort, extensionRate, isStereoByParameters, saysNoSbr);
        }
    }

    private static int ObjectTypeAt(ReadOnlySpan<byte> config, ref int position)
    {
        int type = BitsAt(config, ref position, 5);
        return type == 31 ? 32 + BitsAt(config, ref position, 6) : type;
    }

    // samplingFrequencyIndex, or the 24 bits after the escape index, in Hz (Table 1.18); 0 for a reserved index.
    private static int RateAt(ReadOnlySpan<byte> config, ref int position)
    {
        int index = BitsAt(config, ref position, 4);
        ReadOnlySpan<int> rates = [96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000, 7350];
        return index == 15 ? BitsAt(config, ref position, 24) : index >= 0 && index < rates.Length ? rates[index] : 0;
    }

    // The next count bits, or -1 past the end.
    private static int BitsAt(ReadOnlySpan<byte> config, ref int position, int count)
    {
        if (position + count > config.Length * 8L)
        {
            position = config.Length * 8;
            return -1;
        }

        int value = 0;
        for (int i = 0; i < count; i++, position++)
        {
            value = (value << 1) | ((config[position >> 3] >> (7 - (position & 7))) & 1);
        }

        return value;
    }
}
