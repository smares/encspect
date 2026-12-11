namespace Encspect.Formats.Aac;

// One field of MPEG4_ancillary_data: its name as the node shows it, its place in bits from the start of the data and its value.
internal readonly record struct AncillaryField(string Name, int Start, int Width, long Value);

// MPEG4_ancillary_data (ISO/IEC 14496-3:2019 Table 4.12, semantics 4.5.2.14; the fields up to the timecodes are those of ETSI TS 101 154 V2.7.1 Annex C.5): what a data stream element
// holds when it starts with ancillary_data_sync 0xBC, says MPEG-4 audio data in mpeg_audio_type and holds the fields its status bits announce. Nothing here is applied to audio.
internal sealed class AncillaryData
{
    public const int Sync = 0xBC;
    public const int Sync2 = 0xBD;

    // The shortest data that holds ancillary_data_sync, bs_info and the five status bits (24 bits).
    public const int MinimumBytes = 3;

    // The longest a data stream element may be for its payload to be read as this structure: every field present is 19 bytes, and the bound leaves room for bytes after the structure.
    public const int MaximumBytes = 32;

    public List<AncillaryField> Fields { get; } = [];

    public int MpegAudioType { get; private set; }

    public int DolbySurroundMode { get; private set; }

    public int DrcPresentationMode { get; private set; }

    public int StereoDownmixMode { get; private set; }

    // The center and surround mix level: on and its index of Table 4.136, or -1 where the status bit says none is sent.
    public int CenterMixLevel { get; private set; } = -1;

    public bool IsCenterMixLevelOn { get; private set; }

    public int SurroundMixLevel { get; private set; } = -1;

    public bool IsSurroundMixLevelOn { get; private set; }

    // compression_on and compression_value (4.5.2.14.2.5), or -1 where the status bit says none is sent.
    public bool IsCompressionOn { get; private set; }

    public int CompressionValue { get; private set; } = -1;

    public bool HasCompression => CompressionValue >= 0;

    // The coarse and fine grain timecodes as the 16 bits carry them, or -1.
    public int CoarseTimecode { get; private set; } = -1;

    public int FineTimecode { get; private set; } = -1;

    // ancillary_data_sync2 as read, or -1 where the data ends before it.
    public int SecondSync { get; private set; } = -1;

    // The bits the structure takes, byte_alignment included.
    public int Bits { get; private set; }

    // The gain compression_value states, in ten-thousandths of a dB: 48.164 - 6.0206 X - 0.4014 Y (4.5.2.14.2.5) with X the four most significant bits and Y the four least significant.
    public static int CompressionTenThousandths(int value) => 481640 - (60206 * (value >> 4)) - (4014 * (value & 15));

    // Table 4.136: the mix level of an index in tenths of a dB; int.MinValue for 111, minus infinity.
    public static int MixLevelTenths(int index) => index == 7 ? int.MinValue : -15 * index;

    private static readonly int[] LfeTenths = [100, 60, 45, 30, 15, 0, -15, -30, -45, -60, -100, -150, -200, -300, -400];

    // Table 4.137: the LFE level of an index in tenths of a dB; int.MinValue for 1111, minus infinity.
    public static int LfeLevelTenths(int index) => index == 15 ? int.MinValue : LfeTenths[index];

    // dmx_gain_5 and dmx_gain_2: a sign and a magnitude in 0.25 dB steps, as hundredths of a dB.
    public static int GainHundredths(int sign, int magnitude) => (sign == 0 ? 1 : -1) * magnitude * 25;

    // Reads the structure from the data stream element's bytes, or returns null where they are not MPEG4_ancillary_data: sync other than 0xBC, mpeg_audio_type other than '11', or a length
    // the status bits announce that the data does not hold. The part after the extension (ancillary_data_sync2 and what follows it) is read when the data holds all of it (decision 7 of
    // docs/design/drc-loudness.md); the bytes it leaves are not part of the structure.
    public static AncillaryData? TryRead(ReadOnlySpan<byte> data)
    {
        if (data.Length < MinimumBytes || data.Length > MaximumBytes || data[0] != Sync)
        {
            return null;
        }

        var a = new AncillaryData();
        var r = new Reader(data.ToArray());
        a.Field(r, "Ancillary Data Sync", 8, out _);
        a.Field(r, "MPEG Audio Type", 2, out int type);
        if (type != 3)
        {
            return null;
        }

        a.MpegAudioType = type;
        a.DolbySurroundMode = a.Field(r, "Dolby Surround Mode", 2);
        a.DrcPresentationMode = a.Field(r, "DRC Presentation Mode", 2);
        a.StereoDownmixMode = a.Field(r, "Stereo Downmix Mode", 1);
        r.Skip(4);
        bool levels = a.Flag(r, "HasDownmixLevels");
        bool extension = a.Flag(r, "HasExtension");
        bool compression = a.Flag(r, "HasCompression");
        bool coarse = a.Flag(r, "HasCoarseGrainTimecode");
        bool fine = a.Flag(r, "HasFineGrainTimecode");
        int needed = (levels ? 8 : 0) + (compression ? 16 : 0) + (coarse ? 16 : 0) + (fine ? 16 : 0);
        if (r.Remaining < needed)
        {
            return null;
        }

        if (levels)
        {
            a.IsCenterMixLevelOn = a.Flag(r, "HasCenterMixLevel");
            a.CenterMixLevel = a.Field(r, "Center Mix Level", 3);
            a.IsSurroundMixLevelOn = a.Flag(r, "HasSurroundMixLevel");
            a.SurroundMixLevel = a.Field(r, "Surround Mix Level", 3);
        }

        if (compression)
        {
            r.Skip(7);
            a.IsCompressionOn = a.Flag(r, "IsCompressionOn");
            a.CompressionValue = a.Field(r, "Compression Gain", 8);
        }

        if (coarse)
        {
            a.CoarseTimecode = a.Field(r, "Coarse Grain Timecode", 16);
        }

        if (fine)
        {
            a.FineTimecode = a.Field(r, "Fine Grain Timecode", 16);
        }

        if (extension && !a.ReadExtension(r))
        {
            return null;
        }

        a.ReadTail(r);
        a.Bits = (r.Position + 7) & ~7;
        return a;
    }

    // The extension block of Table 4.12: three status bits, then the downmix levels, the global gains and the LFE level they announce.
    private bool ReadExtension(Reader r)
    {
        if (r.Remaining < 8)
        {
            return false;
        }

        r.Skip(1);
        bool levels = Flag(r, "HasExtendedDownmixLevels");
        bool gains = Flag(r, "HasDownmixGlobalGains");
        bool lfe = Flag(r, "HasDownmixLfeLevel");
        r.Skip(4);
        int needed = (levels ? 8 : 0) + (gains ? 16 : 0) + (lfe ? 8 : 0);
        if (r.Remaining < needed)
        {
            return false;
        }

        if (levels)
        {
            Field(r, "Downmix A Level", 3);
            Field(r, "Downmix B Level", 3);
            r.Skip(2);
        }

        if (gains)
        {
            GainField(r, "Downmix Gain To 5 Channels");
            r.Skip(1);
            GainField(r, "Downmix Gain To 2 Channels");
            r.Skip(1);
        }

        if (lfe)
        {
            Field(r, "LFE Mix Level", 4);
            r.Skip(4);
        }

        return true;
    }

    // ancillary_data_sync2, ext_downmixing_levels_status2 and the 22.2 levels, where the data holds them whole. A sync2 other than 0xBD is kept for the finding and ends the reading.
    private void ReadTail(Reader r)
    {
        if (r.Remaining < 16)
        {
            return;
        }

        int status = r.Peek(9) & 1;
        if (r.Remaining < (status == 1 ? 32 : 16))
        {
            return;
        }

        SecondSync = Field(r, "Ancillary Data Sync 2", 8);
        if (SecondSync != Sync2)
        {
            return;
        }

        if (Flag(r, "HasExtendedDownmixLevels2"))
        {
            foreach (string name in new[] { "Downmix C Level", "Downmix D Level", "Downmix E Level", "Downmix F Level", "Downmix G Level" })
            {
                Field(r, name, 3);
            }

            Field(r, "22.2 LFE Mix Level", 4);
            r.Skip(4);
        }
        else
        {
            r.Skip(7);
        }
    }

    private int Field(Reader r, string name, int width)
    {
        int start = r.Position;
        int value = r.Take(width);
        Fields.Add(new AncillaryField(name, start, width, value));
        return value;
    }

    private void Field(Reader r, string name, int width, out int value) => value = Field(r, name, width);

    private bool Flag(Reader r, string name) => Field(r, name, 1) != 0;

    private void GainField(Reader r, string name)
    {
        int start = r.Position;
        int sign = r.Take(1);
        int magnitude = r.Take(6);
        Fields.Add(new AncillaryField(name, start, 7, GainHundredths(sign, magnitude)));
    }

    private sealed class Reader(byte[] data)
    {
        private readonly byte[] _data = data;

        public int Position { get; private set; }

        public int Remaining => (_data.Length * 8) - Position;

        public int Peek(int width)
        {
            int value = 0;
            for (int i = 0; i < width; i++)
            {
                int bit = Position + i;
                value = (value << 1) | ((_data[bit >> 3] >> (7 - (bit & 7))) & 1);
            }

            return value;
        }

        public int Take(int width)
        {
            int value = Peek(width);
            Position += width;
            return value;
        }

        public void Skip(int width) => Position += width;
    }
}
