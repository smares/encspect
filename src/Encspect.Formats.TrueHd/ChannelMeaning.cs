using Encspect.Core;

namespace Encspect.Formats.TrueHd;

// The 64 bits of a Dolby TrueHD major sync's channel meaning and the dialogue levels and mixing levels in them (Dolby TrueHD (MLP), High-level bitstream description,
// 7 February 2018, sections 3.3 and 4.3), and the same two fields of the 16-channel presentation in the extension (section 4.4).
internal static class ChannelMeaning
{
    public const int FirstBit = 144;

    public const int SixteenChannelFirstBit = 212;

    // The fields of the 64 bits, by the offset from the first of them and the width.
    public static int Field(in MajorSync sync, int offset, int width) => (int)(sync.ChannelMeaning >> (64 - offset - width)) & ((1 << width) - 1);

    public static int TwoChannelDialogue(in MajorSync sync) => Field(sync, 17, 6);

    public static int SixChannelDialogue(in MajorSync sync) => Field(sync, 29, 5);

    public static int EightChannelDialogue(in MajorSync sync) => Field(sync, 45, 5);

    // The extension's first 16 bits are the length (4), the 16-channel dialogue level (5), the mixing level (6) and one more bit.
    public static int SixteenChannelDialogue(in MajorSync sync) => (sync.ExtensionHead >> 7) & 0x1F;

    public static int SixteenChannelMixing(in MajorSync sync) => (sync.ExtensionHead >> 1) & 0x3F;

    // The level a dialogue normalization code states, in LUFS: -1 to -63, the reserved 0 read as -31.
    public static int DialogueLevel(int code) => code == 0 ? -31 : -code;
}
