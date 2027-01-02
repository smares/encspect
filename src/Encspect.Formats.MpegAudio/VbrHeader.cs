using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Encspect.Core;
using Encspect.Formats.MpegAudio.Mp3Hd;

namespace Encspect.Formats.MpegAudio;

// The header an encoder writes into the first frame of a Layer III stream: Xing or Info with the
// LAME tag after it, or Fraunhofer's VBRI. The frame is a valid frame with zero side information,
// so decoders that do not know it play a frame of silence.
//
// Xing and Info start where the side information would end without a CRC (the Mp3 Info Tag revision 1
// and MediaInfo's Header_Xing, offsets 13, 21 and 36): a flags word, then the frame count,
// byte count, 100-byte TOC and quality its flags announce. The LAME tag follows the fields
// (Mp3 Info Tag revision 1): 36 bytes, from a 9-byte encoder string to a CRC-16 of every frame
// byte before that CRC. LAME before 3.90 wrote only a version string there. VBRI starts 36 bytes
// into the frame (MediaInfo's Header_VBRI, version 1 only): version, delay, quality, byte and frame
// counts, and a TOC of byte counts.
//
// Xing and Info count only when every byte between the frame header, or its CRC, and the header is
// zero, as mpg123 requires; VBRI when the side information of the frame's own length is zero (the
// bytes after it, up to byte 36, are free in MPEG-2 and mono frames). So audio data that happens to
// hold the magic is not taken for a header.
internal sealed class VbrHeader
{
    public const int LameTagSize = 36;

    // The nine bytes Velvet MP3 writes as its encoder string, and the 20 of the note behind its tag (NAME and NOTE in src/info.rs of
    // github.com/marcoarment/velvet-mp3); neither holds a version.
    public const string VelvetTag = "LAME/VMP3";
    private const int VelvetNoteSize = 20;
    public const int VbrxSize = 56;
    private const int VbrxLameOffset = 20;
    private const int VbriOffset = 36;
    private const int VbriFixedSize = 26;
    private const uint GogoQuality = 0x474F474F;

    private static readonly string[] VbrMethods = ["Unknown", "CBR", "ABR", "VBR method 1 (rh)", "VBR method 2 (mtrh)", "VBR method 3 (mt)", "VBR method 4",
        "Reserved (7)", "CBR, two-pass", "ABR, two-pass"];

    private static readonly string[] GainNames = ["Not set", "Radio", "Audiophile"];

    private static readonly string[] GainOriginators = ["Not set", "Set by artist", "Set by user", "Determined automatically", "Simple RMS average"];

    private static readonly string[] StereoModes = ["Mono", "Stereo", "Dual channel", "Joint stereo", "Forced mid/side stereo", "Auto", "Intensity stereo", "Undefined"];

    private static readonly string[] SourceRates = ["32 kHz or lower", "44.1 kHz", "48 kHz", "Higher than 48 kHz"];

    private static readonly string[] Surround = ["None", "DPL", "DPL2", "Ambisonic"];

    private static readonly Dictionary<int, string> NamedPresets = new()
    {
        [1000] = "R3mix",
        [1001] = "Standard",
        [1002] = "Extreme",
        [1003] = "Insane",
        [1004] = "Standard fast",
        [1005] = "Extreme fast",
        [1006] = "Medium",
        [1007] = "Medium fast",
    };

    private static readonly SearchValues<byte> Printable = SearchValues.Create([0, .. Enumerable.Range(32, 95).Select(b => (byte)b)]);

    private readonly byte[] _frame;

    private VbrHeader(byte[] frame, int offset, string type)
    {
        _frame = frame;
        Offset = offset;
        Type = type;
    }

    // Xing, Info or VBRI.
    public string Type { get; }

    public bool IsVbri => Type == "VBRI";

    // Where the header starts, from the start of the frame.
    public int Offset { get; }

    // Where the header ends, cut at the frame's end.
    public int End { get; private set; }

    public bool IsTruncated { get; private set; }

    // The VBRI version, of which only 1 is known; ffmpeg ignores the header otherwise.
    public int? VbriVersion { get; private set; }

    // A VBRI TOC entry size other than the 1 to 4 bytes Fraunhofer's reader supports, with entries.
    public int? InvalidEntrySize { get; private set; }

    public uint? Flags { get; private set; }

    public uint? FrameCount { get; private set; }

    public uint? ByteCount { get; private set; }

    public int TocOffset { get; private set; } = -1;

    public int TocLength { get; private set; }

    public uint? Quality { get; private set; }

    // Gogo-no-coda writes "GOGO" where the quality belongs (as MediaInfo reads it, File_Mpega.cpp).
    public bool HasGogoSignature => Quality == GogoQuality;

    public bool IsTocDecreasing { get; private set; }

    // Pre-3.90 LAME's version string, or text that does not start a LAME tag, without tag fields.
    public string? EncoderString { get; private set; }

    // VBRX (Poikosoft's private extension of VBRI, written after the seek table): where it starts, or -1. The LAME block inside it is read as LameOffset.
    public int VbrxOffset { get; private set; } = -1;

    public bool HasVbrx => VbrxOffset >= 0;

    // The signature is there but the 56 bytes are not.
    public bool IsVbrxTruncated { get; private set; }

    public int VbrxVersion { get; private set; }

    public int VbrxLength { get; private set; }

    // The exact number of source sample frames per channel, as stored (full rate).
    public ulong VbrxSamples { get; private set; }

    public uint VbrxQuality { get; private set; }

    // The bytes the VBRX node covers: the 56 of a readable header, what the frame holds of a truncated one, or the 8 that name its version and length.
    public int VbrxSpan => IsVbrxReadable ? VbrxSize : IsVbrxTruncated ? Math.Min(VbrxSize, _frame.Length - VbrxOffset) : 8;

    // Where the VBRI header and its seek table end, and the VBRX, if any, starts.
    public int VbriEnd { get; private set; }

    // The VBRX is whole and its version and length are the ones the format defines, so its fields are read as such.
    public bool IsVbrxReadable => HasVbrx && !IsVbrxTruncated && VbrxVersion == 1 && VbrxLength == VbrxSize;

    // The nine bytes where the LAME block's encoder string would be, read where the frame holds them, whatever the version and length say.
    public string? VbrxEncoder { get; private set; }

    // The LAME block of the VBRX is whole and its CRC-16 holds, so its delay, padding and settings count like a LAME tag's.
    public bool IsVbrxBlockValid => IsVbrxReadable && IsTagCrcValid;

    // The block is valid and the sample count is not 0, the checks the header's reader can make alone. What the frames after it show is checked apart.
    public bool IsVbrxValid => IsVbrxBlockValid && VbrxSamples != 0;

    public int LameOffset { get; private set; } = -1;

    public bool HasLameTag => LameOffset >= 0;

    public string LameEncoder { get; private set; } = string.Empty;

    public int StoredTagCrc { get; private set; }

    public int ComputedTagCrc { get; private set; }

    // The tag CRC as ffmpeg 6.1 writes it: over the frame's first 190 bytes, with the CRC field
    // zero, wherever the tag starts. Only in an MPEG-1 stereo frame are those the bytes before it.
    public int FfmpegTagCrc { get; private set; }

    public bool IsTagCrcValid => StoredTagCrc == ComputedTagCrc;

    // A tag that states no settings: the VBR method, lowpass, flags, bitrate, misc byte and preset are all 0, as in the tags ffmpeg's muxer
    // writes (also around a LAME encoder string it copies, where its CRC coincides with LAME's).
    public bool LeavesSettingsZero => HasLameTag
        && (_frame[LameOffset + 9] | _frame[LameOffset + 10] | _frame[LameOffset + 19] | _frame[LameOffset + 20] | _frame[LameOffset + 24]
            | _frame[LameOffset + 26] | _frame[LameOffset + 27]) == 0;

    public static string StereoModeName(int code) => StereoModes[code];

    // The tag's stereo mode (0 mono to 7 undefined), from its misc byte.
    public int StereoModeCode => HasLameTag ? (_frame[LameOffset + 24] >> 2) & 7 : -1;

    // 0 when not set (Mp3 Info Tag, MusicLength: "not set / unknown / larger than 4G").
    public uint MusicLength { get; private set; }

    public int StoredMusicCrc { get; private set; }

    public int EncoderDelay { get; private set; }

    public int EncoderPadding { get; private set; }

    // The previous file of a gapless (--nogap) sequence continues into this one.
    public bool IsNoGapContinuation { get; private set; }

    public static int XingOffset(MpegHeader header) => header.IsMpeg1 ? (header.IsMono ? 21 : 36) : (header.IsMono ? 13 : 21);

    // frame holds the frame's bytes, as far as the file has them.
    public static VbrHeader? TryRead(byte[] frame, MpegHeader header)
    {
        if (header.Layer != 3)
        {
            return null;
        }

        int dataStart = header.IsProtected ? 6 : 4;
        // The side information of the frame's own length must be zero; in MPEG-1 stereo that is 32 bytes, up to the header at 36 (less with a CRC), and in MPEG-2 or
        // mono fewer, so main-data bytes before the header may be set (Nero's mp3PRO plug-in writes three there).
        if (Matches(frame, VbriOffset, "VBRI") && IsZero(frame, dataStart, Math.Min(dataStart + Layer3SideInfo.Size(header), VbriOffset)))
        {
            var vbri = new VbrHeader(frame, VbriOffset, "VBRI");
            vbri.ReadVbri();
            return vbri;
        }

        int offset = XingOffset(header);
        foreach (string type in new[] { "Xing", "Info" })
        {
            if (Matches(frame, offset, type) && IsZero(frame, dataStart, offset))
            {
                var xing = new VbrHeader(frame, offset, type);
                xing.ReadXing();
                return xing;
            }
        }

        return null;
    }

    // LAME 3.100 CRC_update_lookup: CRC-16, polynomial 0x8005 reflected, initial value 0.
    public static int LameCrc(ReadOnlySpan<byte> data, int crc = 0)
    {
        foreach (byte b in data)
        {
            crc = (crc >> 8) ^ LameCrcTable[(crc ^ b) & 0xFF];
        }

        return crc;
    }

    // The CRC of a range from running CRCs: with init 0 the CRC is linear, so after n more bytes
    // a running CRC c becomes Shift(c, n) XOR the CRC of those bytes alone, as in zlib's
    // crc32_combine. Shift applies the operator of one zero byte n times by squaring.
    public static int LameCrcShift(int crc, long bytes)
    {
        for (int bit = 0; bytes != 0; bit++, bytes >>= 1)
        {
            if ((bytes & 1) != 0)
            {
                crc = Apply(ZeroBytePowers.Value[bit], crc);
            }
        }

        return crc;
    }

    // ZeroBytePowers[k] is the operator of 2^k zero bytes, as the images of the 16 unit vectors;
    // built on first use, after the CRC table it is made from.
    private static readonly Lazy<int[][]> ZeroBytePowers = new(BuildZeroBytePowers);

    private static int[][] BuildZeroBytePowers()
    {
        var powers = new int[63][];
        powers[0] = Enumerable.Range(0, 16).Select(bit => LameCrc([0], 1 << bit)).ToArray();
        for (int k = 1; k < powers.Length; k++)
        {
            int[] half = powers[k - 1];
            powers[k] = half.Select(column => Apply(half, column)).ToArray();
        }

        return powers;
    }

    private static int Apply(int[] matrix, int vector)
    {
        int result = 0;
        for (int bit = 0; vector != 0; bit++, vector >>= 1)
        {
            if ((vector & 1) != 0)
            {
                result ^= matrix[bit];
            }
        }

        return result;
    }

    private static readonly int[] LameCrcTable = Enumerable.Range(0, 256).Select(value =>
    {
        for (int bit = 0; bit < 8; bit++)
        {
            value = (value & 1) != 0 ? (value >> 1) ^ 0xA001 : value >> 1;
        }

        return value;
    }).ToArray();

    private static bool Matches(byte[] frame, int offset, string magic) =>
        offset + 4 <= frame.Length && Encoding.ASCII.GetString(frame, offset, 4) == magic;

    private static bool IsZero(byte[] frame, int from, int to)
    {
        for (int i = from; i < to; i++)
        {
            if (frame[i] != 0)
            {
                return false;
            }
        }

        return true;
    }

    private bool Fits(int position, int size)
    {
        if (position + size <= _frame.Length)
        {
            return true;
        }

        IsTruncated = true;
        return false;
    }

    private uint UInt32At(int position) => BinaryPrimitives.ReadUInt32BigEndian(_frame.AsSpan(position));

    private int UInt16At(int position) => BinaryPrimitives.ReadUInt16BigEndian(_frame.AsSpan(position));

    private void ReadXing()
    {
        int position = Offset + 4;
        End = Math.Min(position, _frame.Length);
        if (!Fits(position, 4))
        {
            End = _frame.Length;
            return;
        }

        Flags = UInt32At(position);
        position += 4;
        End = position;
        if ((Flags & 1) != 0)
        {
            FrameCount = Fits(position, 4) ? UInt32At(position) : null;
            position += 4;
        }

        if ((Flags & 2) != 0 && !IsTruncated)
        {
            ByteCount = Fits(position, 4) ? UInt32At(position) : null;
            position += 4;
        }

        if ((Flags & 4) != 0 && !IsTruncated)
        {
            TocOffset = position;
            TocLength = Math.Min(100, _frame.Length - position);
            Fits(position, 100);
            for (int i = 1; i < TocLength; i++)
            {
                IsTocDecreasing |= _frame[position + i] < _frame[position + i - 1];
            }

            position += 100;
        }

        if ((Flags & 8) != 0 && !IsTruncated)
        {
            Quality = Fits(position, 4) ? UInt32At(position) : null;
            position += 4;
        }

        End = Math.Min(position, _frame.Length);

        // M3E 0.99a writes four bytes its flags do not name before its version text ("M3E 0.99a beta (Q:0)"), in both VBR modes of Encspect's test files.
        if (!IsTruncated && (Flags & 8) == 0 && position + 8 <= _frame.Length && _frame.AsSpan(position + 4, 4).SequenceEqual("M3E "u8))
        {
            position += 4;
        }

        if (IsTruncated || position + 9 > _frame.Length || !IsEncoderString(_frame.AsSpan(position, 9)))
        {
            return;
        }

        string text = Encoding.ASCII.GetString(_frame, position, 9).TrimEnd('\0');
        bool isLegacyLayout = !IsLameTagStart(text) || HasLegacyLayout(position, IsOldLame(text));
        if (IsLameTagStart(text) && isLegacyLayout != IsOldLame(text))
        {
            LayoutDisagreesWithVersion = true;
        }

        if (isLegacyLayout)
        {
            int end = position;
            while (end < _frame.Length && end - position < 20 && _frame[end] is >= 32 and < 127)
            {
                end++;
            }

            EncoderString = Encoding.ASCII.GetString(_frame, position, end - position);
            End = end;
        }
        else if (position + LameTagSize <= _frame.Length)
        {
            ReadLame(position, text);
        }
    }

    // True where the tag's own layout and the version its text names disagree: the layout is taken from the bytes.
    public bool LayoutDisagreesWithVersion { get; private set; }

    // LAME's tag layouts: before 3.90 the 20 bytes after the Xing fields held only a version string (printable text), from 3.90
    // they hold the nine-byte version and then a byte of the tag's revision (high four bits, 0 or 1) and VBR method (low four bits);
    // a printable ASCII byte there continues a string, which is not a revision. A byte of 0 with every later byte of the tag
    // zero is a short string padded with zeros, or a tag that states nothing, which the version decides. Checked against Encspect's
    // LAME files from 3.20 to 4.0 (docs/formats/mpeg-audio.md).
    private bool HasLegacyLayout(int position, bool versionIsOld)
    {
        if (position + LameTagSize > _frame.Length)
        {
            return versionIsOld;
        }

        byte tenth = _frame[position + 9];
        if (tenth is >= 0x20 and <= 0x7E)
        {
            return true;
        }

        return tenth == 0 && _frame.AsSpan(position + 10, LameTagSize - 10).IndexOfAnyExcept((byte)0) < 0 ? versionIsOld : false;
    }

    // The encoder strings readers take a LAME tag after: "LAME" (and Helix's "LAMEH"), "L" and a
    // version as LAME 3.99 alphas wrote it ("L3.99a12"), "GOGO" and "L3.9" as MediaInfo accepts them, and
    // ffmpeg's "Lavc" and "Lavf", the only ones ffprobe 8.0 reads delay and padding after (the external-ffmpeg-* fixtures). Other text is not taken for a tag.
    private static bool IsLameTagStart(string text) =>
        text.StartsWith("LAME", StringComparison.Ordinal) || text.StartsWith("Lavc", StringComparison.Ordinal)
        || text.StartsWith("Lavf", StringComparison.Ordinal)
        || (text.Length >= 5 && text[0] == 'L' && char.IsAsciiDigit(text[1]) && text[2] == '.' && char.IsAsciiDigit(text[3]) && char.IsAsciiDigit(text[4]));

    // Printable ASCII, padded with zero bytes, not empty.
    private static bool IsEncoderString(ReadOnlySpan<byte> data) =>
        data[0] != 0 && data.IndexOfAnyExcept(Printable) < 0;

    // "LAME3.xx" before 3.90; "LAME3.100" and later continue with a third digit.
    private static bool IsOldLame(string text) =>
        text.StartsWith("LAME3.", StringComparison.Ordinal) && text.Length >= 8 && char.IsAsciiDigit(text[6]) && char.IsAsciiDigit(text[7])
        && text[6] < '9' && (text.Length == 8 || !char.IsAsciiDigit(text[8]));

    // LAME before 3.95 computed ReplayGain against an 83 dB reference (LAME's
    // ChangeLog of 2004-01-13: "ReplayGain ->89dB", and the LAME 3.90.1 fixtures).
    private bool HasOldGainReference => Lame3Minor < 95;

    // The NN of a "LAME3.NN" encoder string; null for any other.
    private int? Lame3Minor =>
        LameEncoder.StartsWith("LAME3.", StringComparison.Ordinal) && LameEncoder.Length >= 8 && char.IsAsciiDigit(LameEncoder[6])
        && char.IsAsciiDigit(LameEncoder[7]) && (LameEncoder.Length == 8 || !char.IsAsciiDigit(LameEncoder[8]))
            ? int.Parse(LameEncoder.AsSpan(6, 2), CultureInfo.InvariantCulture)
            : null;

    private void ReadLame(int position, string encoder)
    {
        LameOffset = position;
        LameEncoder = encoder;
        End = position + LameTagSize;
        IsNoGapContinuation = (_frame[position + 19] & 0x80) != 0;
        EncoderDelay = (_frame[position + 21] << 4) | (_frame[position + 22] >> 4);
        EncoderPadding = ((_frame[position + 22] & 15) << 8) | _frame[position + 23];
        MusicLength = UInt32At(position + 28);
        StoredMusicCrc = UInt16At(position + 32);
        StoredTagCrc = UInt16At(position + 34);
        ComputedTagCrc = LameCrc(_frame.AsSpan(0, position + 34));
        if (_frame.Length >= 190)
        {
            byte[] first = _frame[..190];
            if (position + 34 < 190)
            {
                first[position + 34] = 0;
                first[Math.Min(position + 35, 189)] = 0;
            }

            FfmpegTagCrc = LameCrc(first);
        }
        else
        {
            FfmpegTagCrc = -1;
        }
    }

    private void ReadVbri()
    {
        int position = Offset + 4;
        if (!Fits(position, VbriFixedSize - 4))
        {
            End = _frame.Length;
            return;
        }

        FrameCount = UInt32At(position + 10);
        ByteCount = UInt32At(position + 6);
        int entries = UInt16At(position + 14);
        int entrySize = UInt16At(position + 18);
        TocOffset = Offset + VbriFixedSize;
        int length = entrySize is >= 1 and <= 4 ? entries * entrySize : 0;
        VbriVersion = UInt16At(position);
        if (entrySize is < 1 or > 4 && entries > 0)
        {
            InvalidEntrySize = entrySize;
        }

        Fits(TocOffset, length);
        TocLength = Math.Min(length, _frame.Length - TocOffset);
        End = TocOffset + TocLength;
        VbriEnd = End;
        if (!IsTruncated && InvalidEntrySize is null)
        {
            ReadVbrx(End);
        }
    }

    // Poikosoft's VBRX v1 (MP3PRO-VBRI-VBRX.txt, LAME-X, commit 922508eb4e210e4d7a989174d42a77085c05d81b): 56 bytes right after the seek table. After the
    // signature, version, length, the exact source sample count and a quality field it holds a LAME tag's 36 bytes, whose delay and padding (at +21) and
    // CRC-16 (at +34, over the frame's bytes before it) are the LAME tag's own.
    private void ReadVbrx(int position)
    {
        if (!Matches(_frame, position, "VBRX"))
        {
            return;
        }

        VbrxOffset = position;
        if (position + VbrxLameOffset + 9 <= _frame.Length)
        {
            VbrxEncoder = Encoding.ASCII.GetString(_frame, position + VbrxLameOffset, 9).TrimEnd('\0');
        }

        if (position + VbrxSize > _frame.Length)
        {
            IsVbrxTruncated = true;
            End = _frame.Length;
            return;
        }

        VbrxVersion = UInt16At(position + 4);
        VbrxLength = UInt16At(position + 6);
        VbrxSamples = BinaryPrimitives.ReadUInt64BigEndian(_frame.AsSpan(position + 8));
        VbrxQuality = UInt32At(position + 16);
        if (!IsVbrxReadable)
        {
            End = position + 8;
            return;
        }

        ReadLame(position + VbrxLameOffset, VbrxEncoder!);
    }

    // The frame's nodes after its header and CRC: the zero side information and any bytes after it before the header,
    // the header and the LAME tag, and what follows them up to the frame's end.
    public List<Node> ToNodes(long frameOffset, int dataStart, int? musicCrc)
    {
        var nodes = new List<Node>();
        if (Offset > dataStart)
        {
            nodes.Add(new Node("Side Info", frameOffset + dataStart, Offset - dataStart)
            {
                Kind = NodeKind.SideInfo,
                Description = Explain.HeaderFrameSideInfo,
                Topic = Topics.XingHeader,
            });
        }

        nodes.Add(IsVbri ? VbriNode(frameOffset) : XingNode(frameOffset));
        if (HasVbrx)
        {
            nodes.Add(VbrxNode(frameOffset, musicCrc));
        }

        if (EncoderString is not null)
        {
            int start = End - EncoderString.Length;
            nodes.Add(new Node("Encoder String", frameOffset + start, EncoderString.Length, EncoderString) { Description = Explain.EncoderString, Topic = Topics.EncoderDetection });
        }

        if (HasLameTag && !HasVbrx)
        {
            nodes.Add(LameNode(frameOffset, musicCrc));
        }

        int unused = End;
        if (HasLameTag && !HasVbrx && LameEncoder == VelvetTag && _frame.AsSpan(unused).StartsWith("Velvet MP3: LAME tag"u8))
        {
            nodes.Add(new Node("Encoder Note", frameOffset + unused, VelvetNoteSize, "Velvet MP3: LAME tag") { Description = Explain.EncoderNote, Topic = Topics.EncoderDetection });
            unused += VelvetNoteSize;
        }

        if (Mp3HdBlock() is { } block)
        {
            // The quality field's four bytes, which mp3HD's encoder leaves even where the flags give no quality.
            if (block.Offset > unused)
            {
                nodes.Add(new Node("Unused", frameOffset + unused, block.Offset - unused, NodeValue.Integer(block.Offset - unused, "bytes")) { Description = Explain.HeaderFrameUnused });
            }

            nodes.Add(Mp3HdNode(frameOffset, block.Offset, block.Length));
            unused = block.Offset + block.Length;
        }

        if (_frame.Length > unused)
        {
            nodes.Add(new Node("Unused", frameOffset + unused, _frame.Length - unused, NodeValue.Integer(_frame.Length - unused, "bytes")) { Description = Explain.HeaderFrameUnused });
        }

        return nodes;
    }

    // What mp3HD's encoder writes after the Xing fields, at one place: after the flags, frame count, byte count, table of contents and quality (docs/design/mp3hd.md):
    // "mp3HD", a count, that many frame IDs and a 4-byte field. A 2-byte comment length (big endian) and the comment follow.
    private (int Offset, int Length)? Mp3HdBlock()
    {
        int at = Offset + 4 + 4 + 4 + 4 + 100 + 4;
        if (IsVbri || at < End || at + 6 > _frame.Length || !_frame.AsSpan(at, 5).SequenceEqual("mp3HD"u8))
        {
            return null;
        }

        int length = 6 + (4 * _frame[at + 5]) + 4;
        if (at + length > _frame.Length)
        {
            return null;
        }

        // The comment counts where it lies inside the frame.
        if (at + length + 2 <= _frame.Length && at + length + 2 + CommentLength(at + length) <= _frame.Length)
        {
            length += 2 + CommentLength(at + length);
        }

        return (at, length);
    }

    private int CommentLength(int at) => (_frame[at] << 8) | _frame[at + 1];

    private Node Mp3HdNode(long frameOffset, int at, int length)
    {
        Node node = Field("mp3HD", at, length, "mp3HD", ExplainMp3Hd.InfoBlock);
        node.Add(Field("Signature", at, 5, "mp3HD", ExplainMp3Hd.InfoSignature));
        int count = _frame[at + 5];
        node.Add(Field("Frame ID Count", at + 5, 1, NodeValue.Integer(count), ExplainMp3Hd.InfoCount));
        for (int i = 0; i < count; i++)
        {
            node.Add(Field("Frame ID", at + 6 + (4 * i), 4, System.Text.Encoding.Latin1.GetString(_frame.AsSpan(at + 6 + (4 * i), 4)), ExplainMp3Hd.InfoFrameId));
        }

        int unknown = at + 6 + (4 * count);
        node.Add(Field("Unknown Bytes", unknown, 4, NodeValue.Hex(UInt32At(unknown), 8), ExplainMp3Hd.InfoUnknown));
        if (at + length > unknown + 4)
        {
            int comment = CommentLength(unknown + 4);
            node.Add(Field("Comment Length", unknown + 4, 2, NodeValue.Integer(comment, "bytes"), ExplainMp3Hd.InfoCommentLength));
            if (comment > 0)
            {
                ReadOnlySpan<byte> text = _frame.AsSpan(unknown + 6, comment);
                node.Add(Field("Comment", unknown + 6, comment, text.ContainsAnyExceptInRange((byte)0x20, (byte)0x7E)
                    ? NodeValue.Integer(comment, "bytes")
                    : System.Text.Encoding.ASCII.GetString(text), ExplainMp3Hd.InfoComment));
            }
        }

        return node;

        Node Field(string name, int offset, int bytes, NodeValue value, string description) =>
            new(name, frameOffset + offset, bytes, value) { Description = description, Topic = Topics.Mp3Hd };
    }

    private Node XingNode(long frameOffset)
    {
        int xingEnd = HasLameTag ? LameOffset : EncoderString is not null ? End - EncoderString.Length : End;
        Node node = Field("Xing", Offset, xingEnd - Offset, Type, Explain.Xing, Topics.XingHeader);
        if (Flags is not { } flags)
        {
            return node;
        }

        int position = Offset + 4;
        Node flagsNode = node.Add(Field("Flags", position, 4, NodeValue.Hex(flags, 8), Explain.XingFlags));
        flagsNode.Add(Field("HasFrameCount", position, 4, NodeValue.Boolean((flags & 1) != 0), Explain.HasFrameCount));
        flagsNode.Add(Field("HasByteCount", position, 4, NodeValue.Boolean((flags & 2) != 0), Explain.HasByteCount));
        flagsNode.Add(Field("HasToc", position, 4, NodeValue.Boolean((flags & 4) != 0), Explain.HasToc));
        flagsNode.Add(Field("HasQuality", position, 4, NodeValue.Boolean((flags & 8) != 0), Explain.HasQuality));
        position += 4;
        if (FrameCount is { } frames)
        {
            node.Add(Field("Frame Count", position, 4, NodeValue.Count(frames), Explain.FrameCount));
        }

        position += (flags & 1) != 0 ? 4 : 0;
        if (ByteCount is { } bytes)
        {
            node.Add(Field("Byte Count", position, 4, NodeValue.Count(bytes), Explain.ByteCount));
        }

        if (TocOffset >= 0)
        {
            Node toc = node.Add(Field("TOC", TocOffset, TocLength, NodeValue.Integer(TocLength, "entries"), Explain.Toc));
            for (int i = 0; i < TocLength; i++)
            {
                toc.Add(Field($"Entry {i}", TocOffset + i, 1, NodeValue.Integer(_frame[TocOffset + i]), Explain.TocEntry));
            }
        }

        if (Quality is { } quality)
        {
            node.Add(HasGogoSignature
                ? Field("Quality", xingEnd - 4, 4, "\"GOGO\", which Gogo writes instead of a quality", Explain.GogoQuality, Topics.EncoderDetection)
                : Field("Quality", xingEnd - 4, 4, NodeValue.Integer(quality), Explain.Quality));
        }

        return node;

        Node Field(string name, int offset, int length, NodeValue? value, string description, string? topic = null) =>
            new(name, frameOffset + offset, length, value) { Description = description, Topic = topic };
    }

    private Node VbrxNode(long frameOffset, int? musicCrc)
    {
        int p = VbrxOffset;
        Node node = Field("VBRX", 0, VbrxSpan, "VBRX", Explain.Vbrx, Topics.VbrxHeader);
        if (IsVbrxTruncated)
        {
            return node;
        }

        node.Add(Field("Version", 4, 2, NodeValue.Integer(VbrxVersion), Explain.VbrxVersion));
        node.Add(Field("Length", 6, 2, NodeValue.Integer(VbrxLength, "bytes"), Explain.VbrxLength));
        if (!IsVbrxReadable)
        {
            return node;
        }

        node.Add(Field("Sample Count", 8, 8, VbrxSamples > long.MaxValue ? NodeValue.Hex(VbrxSamples, 16) : NodeValue.Integer((long)VbrxSamples, "samples"), Explain.VbrxSamples));
        node.Add(Field("Quality", 16, 4, NodeValue.Integer(VbrxQuality), Explain.VbrxQuality));
        node.Add(LameNode(frameOffset, musicCrc));
        return node;

        Node Field(string name, int offset, int len, NodeValue? value, string description, string? topic = null) =>
            new(name, frameOffset + p + offset, len, value) { Description = description, Topic = topic };
    }

    private Node LameNode(long frameOffset, int? musicCrc)
    {
        int p = LameOffset;
        byte[] b = _frame;
        Node node = Field("LAME Tag", 0, LameTagSize, LameEncoder, Explain.LameTag, Topics.LameTag);
        node.Add(Field("Encoder", 0, 9, LameEncoder, Explain.LameEncoder, Topics.EncoderDetection));
        int method = b[p + 9] & 15;
        node.Add(Field("Revision", 9, 1, NodeValue.Integer(b[p + 9] >> 4), Explain.Revision));
        node.Add(Field("VBR Method", 9, 1, method < VbrMethods.Length ? VbrMethods[method] : $"Reserved ({Number(method)})", Explain.VbrMethod, Topics.BitrateModes));
        node.Add(Field("Lowpass", 10, 1, b[p + 10] == 0 ? "Unknown" : NodeValue.Integer(b[p + 10] * 100, "Hz"), Explain.Lowpass, Topics.Lowpass));
        uint peak = UInt32At(p + 11);
        // LAME 3.94 and later store the peak as a fixed-point fraction of full scale, 1.0 = 2^23.
        node.Add(Field("Peak", 11, 4, peak == 0 ? "Unknown" : NodeValue.Decimal(peak / (double)(1 << 23), 6), Explain.Peak, Topics.ReplayGain));
        AddGain("Radio Replay Gain", 15, Explain.RadioGain);
        AddGain("Audiophile Replay Gain", 17, Explain.AudiophileGain);

        byte flags = b[p + 19];
        Node encodingFlags = node.Add(Field("Encoding Flags", 19, 1, null, Explain.EncodingFlags));
        encodingFlags.Add(Field("UsesNsPsytune", 19, 1, NodeValue.Boolean((flags & 0x10) != 0), Explain.UsesNsPsytune, Topics.NoiseShaping));
        encodingFlags.Add(Field("UsesNsSafeJoint", 19, 1, NodeValue.Boolean((flags & 0x20) != 0), Explain.UsesNsSafeJoint));
        encodingFlags.Add(Field("IsNoGapContinued", 19, 1, NodeValue.Boolean((flags & 0x40) != 0), Explain.IsNoGapContinued, Topics.GaplessPlayback));
        encodingFlags.Add(Field("IsNoGapContinuation", 19, 1, NodeValue.Boolean((flags & 0x80) != 0), Explain.IsNoGapContinuation, Topics.GaplessPlayback));
        node.Add(Field("ATH Type", 19, 1, NodeValue.Integer(flags & 15), Explain.AthType, Topics.Ath));

        // ABR stores its target, CBR its bitrate, VBR its minimum (the LAME-written fixtures).
        (string bitrateName, string bitrateText) = method is 2 or 9 ? ("Average Bitrate", Explain.LameAverageBitrate)
            : method is >= 3 and <= 6 ? ("Minimum Bitrate", Explain.LameMinimumBitrate)
            : ("Bitrate", Explain.LameBitrate);
        byte bitrate = b[p + 20];
        node.Add(Field(bitrateName, 20, 1, bitrate switch
        {
            0 => "Unknown",
            255 => "255 kbps or more",
            _ => NodeValue.Integer(bitrate, "kbps"),
        }, bitrateText, Topics.BitrateModes));

        node.Add(Field("Encoder Delay", 21, 2, NodeValue.Integer((b[p + 21] << 4) | (b[p + 22] >> 4), "samples"), HasVbrx ? Explain.VbrxLameDelay : Explain.EncoderDelay, Topics.GaplessPlayback));
        node.Add(Field("Encoder Padding", 22, 2, NodeValue.Integer(((b[p + 22] & 15) << 8) | b[p + 23], "samples"), HasVbrx ? Explain.VbrxLamePadding : Explain.EncoderPadding, Topics.GaplessPlayback));

        byte misc = b[p + 24];
        node.Add(Field("Noise Shaping", 24, 1, NodeValue.Integer(misc & 3), Explain.NoiseShaping, Topics.NoiseShaping));
        node.Add(Field("Stereo Mode", 24, 1, StereoModes[(misc >> 2) & 7], Explain.StereoMode, Topics.JointStereo));
        node.Add(Field("HasUnwiseSettings", 24, 1, NodeValue.Boolean((misc & 0x20) != 0), Explain.HasUnwiseSettings));
        node.Add(Field("Source Sample Rate", 24, 1, (misc >> 6) switch
        {
            1 => NodeValue.Decimal(44.1, 1, "kHz"),
            2 => NodeValue.Integer(48, "kHz"),
            int rate => SourceRates[rate],
        }, Explain.SourceSampleRate));

        // A sign bit and seven bits of steps of global_gain, each a factor of 2^(1/4) in amplitude:
        // 20 log10(2) / 4 = 1.50515 dB (ISO/IEC 11172-3 2.4.3.4.7.1); the Mp3 Info Tag rounds it to 1.5 dB.
        int steps = b[p + 25] & 0x7F;
        bool negative = (b[p + 25] & 0x80) != 0 && steps != 0;
        double decibels = steps * 1.5051499783;
        node.Add(Field("MP3 Gain", 25, 1, NodeValue.Decimal(negative ? -decibels : decibels, 1, "dB", showsSign: true), Explain.Mp3Gain, Topics.GlobalGain));

        int presetSurround = UInt16At(p + 26);
        int surround = (presetSurround >> 11) & 7;
        node.Add(Field("Surround", 26, 2, surround < Surround.Length ? Surround[surround] : $"Reserved ({Number(surround)})", Explain.Surround));
        Node preset = node.Add(Field("Preset", 26, 2, PresetName(presetSurround & 0x7FF), Explain.Preset));
        if ((presetSurround & 0x7FF) == 0 && OldPreset(method, b[p + 10], flags, bitrate, misc) is { } oldPreset)
        {
            preset.Add(Field("Settings Match", 26, 2,
                $"{oldPreset}; LAME 3.90 to 3.92 leave the preset out, but the VBR method, Xing quality, noise shaping, stereo mode, ATH type and lowpass this tag holds are the ones it sets",
                Explain.SettingsMatch));
        }

        node.Add(Field("Music Length", 28, 4, MusicLength == 0 ? "Not set" : NodeValue.Integer(MusicLength, "bytes"), Explain.MusicLength));
        Node musicCrcNode = node.Add(Field("Music CRC", 32, 2, NodeValue.Hex(StoredMusicCrc, 4), Explain.MusicCrc, Topics.Crc));
        if (musicCrc is { } computed)
        {
            musicCrcNode.Add(Field("Computed", 32, 2, NodeValue.Hex(computed, 4), Explain.ComputedCrc));
        }

        Node tagCrc = node.Add(Field("Tag CRC", 34, 2, NodeValue.Hex(StoredTagCrc, 4), Explain.TagCrc, Topics.Crc));
        tagCrc.Add(Field("Computed", 34, 2, NodeValue.Hex(ComputedTagCrc, 4), Explain.ComputedTagCrc));
        return node;

        // A ReplayGain field: 3 bits name, 3 bits originator, a sign bit and 9 bits of tenths of a dB.
        void AddGain(string name, int offset, string description)
        {
            int value = UInt16At(p + offset);
            if (value == 0)
            {
                node.Add(Field(name, offset, 2, "Not set", description, Topics.ReplayGain));
                return;
            }

            int adjustment = value & 0x1FF;
            bool negative = (value & 0x200) != 0 && adjustment != 0;
            Node gain = node.Add(Field(name, offset, 2, NodeValue.Decimal((negative ? -adjustment : adjustment) / 10.0, 1, "dB", showsSign: true), description, Topics.ReplayGain));
            int gainName = value >> 13;
            int originator = (value >> 10) & 7;
            gain.Add(Field("Name", offset, 2, gainName < GainNames.Length ? GainNames[gainName] : $"Reserved ({Number(gainName)})", Explain.GainName));
            gain.Add(Field("Originator", offset, 2, originator < GainOriginators.Length ? GainOriginators[originator] : $"Reserved ({Number(originator)})", Explain.GainOriginator));
            if (originator == 3 && HasOldGainReference)
            {
                gain.Add(Field("Reference Level", offset, 2, "83 dB, as LAME before 3.95 computed it; later versions use 89 dB, so this gain is 6 dB lower than theirs",
                    Explain.GainReference));
            }
        }

        Node Field(string name, int offset, int length, NodeValue? value, string description, string? topic = null) =>
            new(name, frameOffset + p + offset, length, value) { Description = description, Topic = topic };
    }

    // What the LAME tag states about gain and peak (docs/design/stated-gain.md), with Source nodes equal to the fields the tree builds. A peak of 0, a gain with the name code
    // "Not set" and a reserved name or originator code give no entry, and neither does a tag whose CRC fails.
    public void AddStatedLevels(long frameOffset, StatedLevelList levels)
    {
        // A tag whose CRC fails states nothing, except ffmpeg's, whose CRC covers other bytes than LAME's (see FfmpegTagCrc).
        if (!HasLameTag || (!IsTagCrcValid && StoredTagCrc != FfmpegTagCrc))
        {
            return;
        }

        int p = LameOffset;
        uint peak = UInt32At(p + 11);
        // Only LAME 3.94 and later are known to store the peak in this form.
        if (peak != 0 && !(Lame3Minor < 94))
        {
            levels.Add(StatedLevel.Single(StatedQuantity.Peak, StatedLevel.AmplitudeHundredths(peak / (double)(1 << 23)), "dBFS", null, null, "Peak", "LAME tag",
                Source("Peak", 11, 4), Explain.StatedPeak));
        }

        AddGain("Radio Replay Gain", 15, StatedScope.Track, Explain.StatedTrackGain);
        AddGain("Audiophile Replay Gain", 17, StatedScope.Album, Explain.StatedAlbumGain);

        void AddGain(string name, int offset, StatedScope scope, string description)
        {
            int value = UInt16At(p + offset);
            int gainName = value >> 13;
            if (gainName == 0 || gainName >= GainNames.Length || ((value >> 10) & 7) >= GainOriginators.Length)
            {
                return;
            }

            int adjustment = value & 0x1FF;
            int hundredths = ((value & 0x200) != 0 ? -adjustment : adjustment) * 10;
            bool isOldReference = ((value >> 10) & 7) == 3 && HasOldGainReference;
            levels.Add(StatedLevel.Single(StatedQuantity.Gain, hundredths, "dB", new LevelReference(isOldReference ? 8300 : 8900, "dB SPL"), scope, name, "LAME tag",
                Source(name, offset, 2), description));
        }

        Node Source(string name, int offset, int length) => new(name, frameOffset + p + offset, length) { Description = Explain.LameTag };
    }

    // The settings LAME 3.90 to 3.92 write for their presets while the tag's preset field is 0. Each row
    // comes from a committed encode of the "music" signal of make_external_mpeg_fixtures.py at 44.1 kHz
    // stereo (the fixtures named per row); a preset no encode backs has no row. The Windows build of 3.91
    // and HydrogenAudio's 3.90.3 write some lowpasses 100 Hz higher, and 3.90.3 noise shaping 1 for
    // standard and extreme, so those have rows of their own. A bitrate of -1 stays out of the key: the
    // VBR methods 3 and 4 hold -b there, not the preset's.
    private static readonly (int Method, uint Quality, int Bitrate, int Lowpass, int AthType, int NoiseShaping, int StereoMode, string Name)[] OldPresets =
    [
        // external-lame390-alt-standard, external-lame3903-alt-standard
        (3, 78, -1, 190, 4, 2, 3, "--alt-preset standard"),
        (3, 78, -1, 190, 4, 1, 3, "--alt-preset standard"),

        // external-lame392-alt-fast-standard
        (4, 78, -1, 190, 4, 2, 3, "--alt-preset fast standard"),

        // external-lame390-alt-extreme (48 kHz), external-lame391w-alt-extreme, external-lame3903-alt-extreme
        (3, 78, -1, 195, 2, 2, 3, "--alt-preset extreme"),
        (3, 78, -1, 196, 2, 2, 3, "--alt-preset extreme"),
        (3, 78, -1, 196, 2, 1, 3, "--alt-preset extreme"),

        // external-lame390-alt-fast-extreme, external-lame391w-alt-fast-extreme
        (4, 78, -1, 195, 2, 2, 3, "--alt-preset fast extreme"),
        (4, 78, -1, 196, 2, 2, 3, "--alt-preset fast extreme"),

        // external-lame390-alt-insane, external-lame3903-alt-insane
        (1, 58, 255, 205, 2, 1, 3, "--alt-preset insane"),
        (1, 58, 255, 206, 2, 1, 3, "--alt-preset insane"),

        // external-lame390-r3mix, external-lame391w-r3mix
        (4, 88, -1, 195, 3, 1, 3, "--r3mix"),
        (4, 88, -1, 196, 3, 1, 3, "--r3mix"),

        // external-lame390-preset-mw-us, external-lame391w-preset-mw-us
        (1, 65, 40, 75, 2, 1, 0, "--preset mw-us"),
        (1, 65, 40, 76, 2, 1, 0, "--preset mw-us"),

        // external-lame390-preset-fm, -radio, -tape, -hifi, -cd and -studio
        (1, 67, 112, 150, 2, 1, 3, "--preset fm"),
        (1, 67, 128, 150, 2, 1, 3, "--preset radio"),
        (1, 67, 128, 180, 2, 1, 3, "--preset tape"),
        (1, 78, 160, 180, 2, 1, 3, "--preset hifi"),
        (1, 88, 192, 0, 2, 1, 1, "--preset cd"),
        (1, 99, 255, 0, 2, 1, 1, "--preset studio"),
    ];

    // The preset whose settings the tag holds, for the encoders that leave the preset field out. The ABR
    // and CBR alt-presets name a bitrate, so a rule stands in for a row each (external-lame390-alt-abr
    // and external-lame390-alt-cbr).
    private string? OldPreset(int method, byte lowpass, byte flags, byte bitrate, byte misc)
    {
        if (LameEncoder.TrimEnd(' ') is not ("LAME3.90" or "LAME3.90." or "LAME3.91" or "LAME3.92") || Quality is not { } quality)
        {
            return null;
        }

        int athType = flags & 15;
        int noiseShaping = misc & 3;
        int stereoMode = (misc >> 2) & 7;
        if (method is 1 or 2 && quality == 58 && noiseShaping == 2 && stereoMode == 3 && athType == 2 && bitrate is >= 1 and <= 254)
        {
            return $"--alt-preset {(method == 2 ? string.Empty : "cbr ")}{Number(bitrate)}";
        }

        foreach (var row in OldPresets)
        {
            if (row.Method == method && row.Quality == quality && (row.Bitrate == -1 ? method is 3 or 4 : row.Bitrate == bitrate)
                && row.Lowpass == lowpass && row.AthType == athType && row.NoiseShaping == noiseShaping && row.StereoMode == stereoMode)
            {
                return row.Name;
            }
        }

        return null;
    }

    private static NodeValue PresetName(int value) => value switch
    {
        0 => "None",
        >= 8 and <= 320 => NodeValue.Integer(value, "kbps"),
        >= 410 and <= 500 when value % 10 == 0 => $"V{Number((500 - value) / 10)}",
        _ => NamedPresets.TryGetValue(value, out string? name) ? name : $"Unknown ({Number(value)})",
    };

    private Node VbriNode(long frameOffset)
    {
        Node node = new("VBRI", frameOffset + Offset, (HasVbrx ? VbriEnd : End) - Offset) { Description = Explain.Vbri, Topic = Topics.VbriHeader };
        if (FrameCount is null)
        {
            return node;
        }

        int p = Offset + 4;
        int entrySize = UInt16At(p + 18);
        int scale = UInt16At(p + 16);
        node.Add(Field("Version", 0, 2, NodeValue.Integer(UInt16At(p)), Explain.VbriVersion));
        node.Add(Field("Delay", 2, 2, NodeValue.Count(UInt16At(p + 2)), Explain.VbriDelay));
        node.Add(Field("Quality", 4, 2, NodeValue.Integer(UInt16At(p + 4)), Explain.VbriQuality));
        node.Add(Field("Byte Count", 6, 4, NodeValue.Count(ByteCount!.Value), Explain.ByteCount));
        node.Add(Field("Frame Count", 10, 4, NodeValue.Count(FrameCount.Value), Explain.FrameCount));
        node.Add(Field("TOC Entries", 14, 2, NodeValue.Count(UInt16At(p + 14)), Explain.VbriTocEntries));
        node.Add(Field("TOC Scale", 16, 2, NodeValue.Integer(scale), Explain.VbriTocScale));
        node.Add(Field("TOC Entry Size", 18, 2, NodeValue.Integer(entrySize, "bytes"), Explain.VbriEntrySize));
        node.Add(Field("Frames per TOC Entry", 20, 2, NodeValue.Count(UInt16At(p + 20)), Explain.VbriFramesPerEntry));
        int count = entrySize is >= 1 and <= 4 ? TocLength / entrySize : 0;
        Node toc = node.Add(new Node("TOC", frameOffset + TocOffset, TocLength, NodeValue.Integer(count, "entries")) { Description = Explain.VbriToc });
        for (int i = 0; i < count; i++)
        {
            int at = TocOffset + (i * entrySize);
            long value = 0;
            for (int j = 0; j < entrySize; j++)
            {
                value = (value << 8) | _frame[at + j];
            }

            toc.Add(new Node($"Entry {i}", frameOffset + at, entrySize, NodeValue.Integer(value * scale, "bytes")) { Description = Explain.VbriTocEntry });
        }

        return node;

        Node Field(string name, int offset, int length, NodeValue value, string description) =>
            new(name, frameOffset + p + offset, length, value) { Description = description };
    }

    private static string Number(long value) => Counts.Number(value);
}
