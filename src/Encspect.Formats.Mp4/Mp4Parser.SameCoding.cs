using Encspect.Core;

namespace Encspect.Formats.Mp4;

public sealed partial class Mp4Parser
{
    // Whether the codec parser and decoder set up from the sample description a track is read by read another description's samples rightly. Bit rates, buffer sizes
    // and other figures about the whole stream do not matter, nor does anything a coding states in each frame.
    private static bool IsReadAlike(SampleEntry read, SampleEntry other)
    {
        string? codec = CodecOf(read);
        if (ReferenceEquals(read, other) || codec is null)
        {
            return true;
        }

        if (CodecOf(other) != codec)
        {
            return false;
        }

        ReadOnlySpan<byte> first = read.DecoderSpecificInfo is { } a ? a.Span : default;
        ReadOnlySpan<byte> second = other.DecoderSpecificInfo is { } b ? b.Span : default;
        return codec switch
        {
            // Their frames state their own setup.
            "mpeg-audio" or "ac-3" or "e-ac-3" or "dts" or "truehd" => true,
            PcmSamples => read.Channels == other.Channels && PcmOf(read)! with { ChannelLayout = null } == PcmOf(other)! with { ChannelLayout = null },
            "aac" => AacKey(first) == AacKey(second),
            "alac" => AlacKey(first).AsSpan().SequenceEqual(AlacKey(second)),
            "flac" => FlacKey(first).AsSpan().SequenceEqual(FlacKey(second)),
            // OpusHead: the channel count and the mapping family and table (RFC 7845, section 5.1); the pre-skip, input rate and gain are not the packets' coding.
            "opus" when first.Length >= 19 && second.Length >= 19 => first[9] == second[9] && first[18..].SequenceEqual(second[18..]),
            _ => first.SequenceEqual(second),
        };
    }

    // ALACSpecificConfig without maxFrameBytes and avgBitRate, which an encoder fills from the stream it wrote (ALACMagicCookieDescription.txt). An older cookie
    // wraps the config in a "frma" atom and an "alac" atom header.
    private static byte[] AlacKey(ReadOnlySpan<byte> cookie)
    {
        byte[] key = cookie.ToArray();
        int config = key.Length >= 8 && cookie[4..8].SequenceEqual("frma"u8) ? 24 : key.Length >= 8 && cookie[4..8].SequenceEqual("alac"u8) ? 12 : 0;
        if (key.Length >= config + 20)
        {
            key.AsSpan(config + 12, 8).Clear();
        }

        return key;
    }

    // The sample rate, channels and bits of a sample of the STREAMINFO block that comes first (RFC 9639, section 8.2): 28 bits after its block and frame sizes.
    private static byte[] FlacKey(ReadOnlySpan<byte> blocks)
    {
        if (blocks.Length < 18 || (blocks[0] & 0x7F) != 0)
        {
            return blocks.ToArray();
        }

        return [blocks[14], blocks[15], blocks[16], (byte)(blocks[17] & 0xF0)];
    }

    // What an AudioSpecificConfig (ISO/IEC 14496-3, 1.6.2.1) of AAC Main, LC, SSR or LTP with a channel configuration says about reading access units: the core's object
    // type, rate, channels and frame length, and SBR or parametric stereo where signaled present (signaled absent reads as not signaled). Any other one is its bytes.
    private static string AacKey(ReadOnlySpan<byte> config)
    {
        int position = 0;
        if (TryReadAac(config, ref position, out string key))
        {
            return key;
        }

        return Convert.ToHexString(config);
    }

    private static bool TryReadAac(ReadOnlySpan<byte> config, ref int position, out string key)
    {
        key = string.Empty;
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
            return false;
        }

        int isShort = BitsAt(config, ref position, 1);
        if (BitsAt(config, ref position, 1) == 1)
        {
            BitsAt(config, ref position, 14);
        }

        if (isShort < 0 || BitsAt(config, ref position, 1) != 0)
        {
            return false;
        }

        // The backward compatible signaling after the core's configuration.
        if (extensionRate == 0 && BitsAt(config, ref position, 11) == 0x2B7 && ObjectTypeAt(config, ref position) == 5 && BitsAt(config, ref position, 1) == 1)
        {
            extensionRate = RateAt(config, ref position);
            isStereoByParameters = BitsAt(config, ref position, 11) == 0x548 && BitsAt(config, ref position, 1) == 1;
        }

        key = $"{type} {rate} {channels} {isShort} {extensionRate} {isStereoByParameters}";
        return true;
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
