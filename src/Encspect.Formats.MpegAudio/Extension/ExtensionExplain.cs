namespace Encspect.Formats.MpegAudio.Extension;

internal static class ExtensionExplain
{
    public const string Frames = "The frames of the MPEG-2 extension bitstream (ISO/IEC 13818-3 2.5.1.5), one for each frame of the base stream that announces an extension; base and extension frames pair by their order, since nothing numbers them.";

    public const string Frame = "One extension frame (ISO/IEC 13818-3 2.5.2.10): a 40-bit header, then the continuation of the base frame's multichannel data and any ancillary data. The value is ext_length, the bytes of the whole frame.";

    public const string SyncWord = "ext_syncword (ISO/IEC 13818-3 2.5.2.10): the 12 bits 0x7FF, which differ from the base stream's 0xFFF.";

    public const string Crc = "ext_crc_check (ISO/IEC 13818-3 2.5.2.10): a CRC that is always there, over the 128 bits from ext_length on (13818-3 words it as fewer where ext_data ends earlier, and Philips' encoder covers 128 there too); the rest of the frame has no check.";

    public const string CrcHolds = "Whether the CRC computed over the covered bits equals the stored one. Where the frame stands alone, the end of ext_data is not stated, and the CRC is compared over the 128 bits and over the header's own bits.";

    public const string Unread = "Bytes that are not read: the extension bitstream holds far more frames than the stream takes, or no extension frame for a long stretch.";

    public const string Length = "ext_length (ISO/IEC 13818-3 2.5.2.10): the bytes of the whole extension frame, header included, at most 2,047; 5 is a header alone, for a base frame that needs no continuation.";

    public const string IdBit = "ext_ID_bit (ISO/IEC 13818-3 2.5.2.10): reserved, 0 in an ISO/IEC 13818-3 extension frame.";

    public const string Data = "ext_data and ext_ancillary_data (ISO/IEC 13818-3 2.5.1.12.3, 2.5.1.11): the continuation of the base frame's multichannel data bit by bit, then whatever the frame's length leaves over.";

    public const string Junk = "Bytes that are no extension frame.";
}
