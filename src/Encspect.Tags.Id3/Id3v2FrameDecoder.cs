using System.Globalization;
using System.Text;
using Encspect.Core;

namespace Encspect.Tags.Id3;

// Decodes the content of the frame types this tool knows (ID3v2.3 and 2.4 "native frames",
// ID3v2.2 section 4). Unknown frames are shown as their byte count.
internal sealed class Id3v2FrameDecoder
{
    private static readonly string[] PictureTypes =
    [
        "Other",
        "32x32 pixels file icon (PNG only)",
        "Other file icon",
        "Cover (front)",
        "Cover (back)",
        "Leaflet page",
        "Media (e.g. label side of CD)",
        "Lead artist/lead performer/soloist",
        "Artist/performer",
        "Conductor",
        "Band/Orchestra",
        "Composer",
        "Lyricist/text writer",
        "Recording Location",
        "During recording",
        "During performance",
        "Movie/video screen capture",
        "A bright colored fish",
        "Illustration",
        "Band/artist logotype",
        "Publisher/Studio logotype",
    ];

    private readonly int _major;
    private readonly string _id;
    private readonly Node _frame;
    private readonly MappedBytes _content;
    private readonly long _decodedSize;
    private readonly long _frameEnd;
    private readonly List<Finding> _findings;
    private bool? _bigEndian;
    private bool? _firstBom;
    private bool _hasMixedByteOrder;
    private bool _hasInvalidText;
    private ImageInfo? _image;

    private Id3v2FrameDecoder(int major, string id, Node frame, MappedBytes content, long decodedSize, long frameEnd, List<Finding> findings)
    {
        _frameEnd = frameEnd;
        _major = major;
        _id = id;
        _frame = frame;
        _content = content;
        _decodedSize = decodedSize;
        _findings = findings;
    }

    private ReadOnlySpan<byte> Data => _content.Span;

    private int Length => _content.Length;

    // Content cut short by the decode limit, which a text string may run past.
    private bool IsCut => Length < _decodedSize;

    // content holds the decoded frame data after any extra header bytes, possibly cut short
    // when the frame is very large; decodedSize is its full decoded length and frameEnd the file
    // offset where the frame ends. image is the format and size of an APIC picture.
    // The most channels of an RVA2 frame that become nodes: the specification names nine kinds.
    private const int MaxVolumeChannels = 64;

    private static readonly string[] ChannelTypes =
    [
        "Other", "Master Volume", "Front Right", "Front Left", "Back Right", "Back Left", "Front Center", "Back Center", "Subwoofer",
    ];

    private static readonly string[][] VolumeGroups =
    [
        ["Relative Volume Change, Right", "Relative Volume Change, Left", "Peak Volume Right", "Peak Volume Left"],
        ["Relative Volume Change, Right Back", "Relative Volume Change, Left Back", "Peak Volume Right Back", "Peak Volume Left Back"],
        ["Relative Volume Change, Center", "Peak Volume Center"],
        ["Relative Volume Change, Bass", "Peak Volume Bass"],
    ];

    public static NodeValue? Decode(int major, string id, Node frame, MappedBytes content, long decodedSize, long frameEnd, List<Finding> findings, out ImageInfo? image)
    {
        var decoder = new Id3v2FrameDecoder(major, id, frame, content, decodedSize, frameEnd, findings);
        NodeValue? value = decoder.Decode();
        image = decoder._image;
        return value;
    }

    private static string Kind(int major, string id)
    {
        if (major == 2)
        {
            id = id switch
            {
                "TXX" => "TXXX",
                "WXX" => "WXXX",
                "COM" => "COMM",
                "RVA" => "RVAD",
                "ULT" => "USLT",
                "UFI" => "UFID",
                "CNT" => "PCNT",
                "POP" => "POPM",
                "GEO" => "GEOB",
                _ => id,
            };
        }

        return id switch
        {
            "TXXX" or "WXXX" or "COMM" or "USLT" or "APIC" or "PIC" or "UFID" or "PCNT" or "POPM" or "PRIV" or "GEOB" or "RVA2" or "RVAD" or Mp3HdFrame => id,
            _ when id[0] == 'T' => "T",
            _ when id[0] == 'W' => "W",
            _ => "",
        };
    }

    private NodeValue? Decode()
    {
        try
        {
            return Kind(_major, _id) switch
            {
                "T" => (NodeValue)DecodeText(),
                "TXXX" => DecodeUserText(),
                "W" => DecodeUrl(),
                "WXXX" => DecodeUserUrl(),
                "COMM" or "USLT" => DecodeComment(),
                "APIC" => DecodePicture(isV22: false),
                "PIC" => DecodePicture(isV22: true),
                "UFID" => DecodeUniqueFileId(),
                "PRIV" => DecodePrivate(),
                "POPM" => DecodePopularimeter(),
                "PCNT" => DecodeCounter(),
                "GEOB" => DecodeObject(),
                "RVA2" => DecodeRelativeVolume2(),
                "RVAD" => DecodeRelativeVolume(),
                Mp3HdFrame => DecodeMp3Hd(),
                _ => AddBinary("Data", 0, Explain.FrameData),
            };
        }
        catch (TruncatedContentException ex)
        {
            _findings.Add(new Finding(Severity.Warning, "id3v2.frame-content-truncated", $"Frame {_id} ends before its {ex.Field}.", _frame));
            return null;
        }
    }

    // mp3HD's lossless data (docs/design/mp3hd.md): the tag names the frame and hands the data to the MPEG audio parser, which shows its header and table.
    public const string Mp3HdFrame = "XHD3";
    public const string LosslessData = "Lossless Data";

    private string DecodeMp3Hd()
    {
        AddBinary(LosslessData, 0, Explain.Mp3HdData);
        return "mp3HD lossless data";
    }

    private string DecodeText()
    {
        byte encoding = ReadEncoding();
        List<string> values = AddTextValues("Text", 1, encoding, Explain.Text);
        return string.Join("; ", values.Where(v => v.Length > 0));
    }

    private string DecodeUserText()
    {
        byte encoding = ReadEncoding();
        (string description, int next) = AddTerminatedText("Description", 1, encoding, Explain.Description);
        List<string> values = AddTextValues("Text", next, encoding, Explain.Text);
        return $"{description}: {string.Join("; ", values.Where(v => v.Length > 0))}";
    }

    private string DecodeUrl()
    {
        int end = Id3v2Text.FindTerminator(Data, 0, Length, 0);
        return AddLatin1("URL", 0, end, Explain.Url);
    }

    private string DecodeUserUrl()
    {
        byte encoding = ReadEncoding();
        (string description, int next) = AddTerminatedText("Description", 1, encoding, Explain.Description);
        int end = Id3v2Text.FindTerminator(Data, next, Length, 0);
        string url = AddLatin1("URL", next, end, Explain.Url);
        return $"{description}: {url}";
    }

    private string DecodeComment()
    {
        byte encoding = ReadEncoding();
        Require(4, "language");
        AddLatin1("Language", 1, 4, Explain.Language);
        (string description, int next) = AddTerminatedText("Description", 4, encoding, Explain.Description);
        int end = Id3v2Text.FindTerminator(Data, next, Length, encoding);
        string text = AddText("Text", next, end, encoding, Explain.Text);
        return description.Length > 0 ? $"{description}: {text}" : text;
    }

    private string DecodePicture(bool isV22)
    {
        byte encoding = ReadEncoding();
        int next;
        string format;
        if (isV22)
        {
            Require(4, "image format");
            format = AddLatin1("Image Format", 1, 4, Explain.ImageFormat);
            next = 4;
        }
        else
        {
            int end = Id3v2Text.FindTerminator(Data, 1, Length, 0);
            Require(end + 1, "MIME type");
            format = AddLatin1("MIME Type", 1, end, Explain.MimeType);
            next = end + 1;
        }

        Require(next + 1, "picture type");
        byte type = Data[next];
        string typeName = type < PictureTypes.Length ? PictureTypes[type] : "unknown";
        AddRange("Picture Type", next, next + 1, $"{type} ({typeName})", Explain.PictureType);

        (string description, int dataStart) = AddTerminatedText("Description", next + 1, encoding, Explain.Description);
        AddBinary("Picture Data", dataStart, Explain.PictureData);
        if (!isV22)
        {
            _image = Id3v2Image.Measure(Data, dataStart, Length);
        }

        return description.Length > 0 ? $"{format}, {typeName}, {description}" : $"{format}, {typeName}";
    }

    private string DecodeUniqueFileId()
    {
        (string owner, int next) = AddTerminatedLatin1("Owner", 0, Explain.Owner);
        byte[] identifier = Data[next..].ToArray();
        string value = identifier.All(b => b is >= 0x20 and < 0x7F)
            ? Encoding.ASCII.GetString(identifier)
            : Convert.ToHexString(identifier);
        AddRange("Identifier", next, Length, value, Explain.Identifier);
        return $"{owner}: {value}";
    }

    private string DecodePrivate()
    {
        (string owner, int next) = AddTerminatedLatin1("Owner", 0, Explain.Owner);
        AddBinary("Data", next, Explain.PrivateData);
        return owner;
    }

    private string DecodePopularimeter()
    {
        (string email, int next) = AddTerminatedLatin1("Email", 0, Explain.Email);
        Require(next + 1, "rating");
        AddRange("Rating", next, next + 1, NodeValue.Integer(Data[next]), Explain.Rating);
        if (next + 1 < Length)
        {
            AddRange("Counter", next + 1, Length, FormatCounter(next + 1, Length), Explain.Counter);
        }

        return $"{email}: {Data[next]}";
    }

    private NodeValue DecodeCounter()
    {
        NodeValue value = FormatCounter(0, Length);
        AddRange("Counter", 0, Length, value, Explain.Counter);
        return value;
    }

    private string DecodeObject()
    {
        byte encoding = ReadEncoding();
        (string mime, int next) = AddTerminatedLatin1("MIME Type", 1, Explain.MimeType);
        (string fileName, next) = AddTerminatedText("Filename", next, encoding, Explain.Filename);
        (string description, next) = AddTerminatedText("Description", next, encoding, Explain.Description);
        AddBinary("Object", next, Explain.ObjectData);
        return $"{mime}, {fileName}, {description}";
    }

    // ID3v2.4.0 frames section 4.11: an identification string, then per channel its type, a signed 16-bit adjustment in 1/512 dB and a peak of as many bits as it says.
    private NodeValue? DecodeRelativeVolume2()
    {
        if (IsCut)
        {
            return AddBinary("Data", 0, Explain.FrameData);
        }

        int end = Id3v2Text.FindTerminator(Data, 0, Length, 0);
        if (end >= Length)
        {
            AddBinary("Data", 0, Explain.FrameData);
            InvalidVolume("id3v2.rva2-invalid", "its identification string has no terminating zero byte");
            return null;
        }

        string identification = AddLatin1("Identification", 0, end, Explain.Identification);
        int position = end + 1;
        int channels = 0;
        while (position < Length && channels < MaxVolumeChannels)
        {
            byte type = Data[position];
            int bits = position + 3 < Length ? Data[position + 3] : -1;
            int peakLength = (bits + 7) / 8;
            if (bits < 0 || position + 4 + peakLength > Length)
            {
                AddBinary("Data", position, Explain.FrameData);
                InvalidVolume("id3v2.rva2-invalid", $"the data of channel {channels + 1} or its peak ends after the frame", isCut: true);
                return identification;
            }

            string channel = type < ChannelTypes.Length ? ChannelTypes[type] : "Reserved Channel";
            short raw = unchecked((short)((Data[position + 1] << 8) | Data[position + 2]));
            Node group = _frame.Add(channel, _content.OffsetOf(position), _content.FileLength(position, position + 4 + peakLength), NodeValue.Integer(type), Explain.VolumeChannel, Topics.ReplayGain);
            AddTo(group, "Channel Type", position, position + 1, $"{type} ({channel})", Explain.ChannelType);
            AddTo(group, "Volume Adjustment", position + 1, position + 3, NodeValue.Decimal(StatedLevel.Shown(raw / 512.0), 2, "dB", showsSign: true), Explain.VolumeAdjustment);
            AddTo(group, "Peak Bits", position + 3, position + 4, NodeValue.Integer(bits, "bits", "bit"), Explain.PeakBits);
            if (peakLength > 0)
            {
                AddTo(group, "Peak Volume", position + 4, position + 4 + peakLength, Number(position + 4, position + 4 + peakLength), Explain.PeakVolume);
            }

            position += 4 + peakLength;
            channels++;
        }

        if (position < Length)
        {
            AddBinary("Data", position, Explain.FrameData);
        }

        return identification;
    }

    private static bool IsVolumeChange(string name) => !name.StartsWith("Peak", StringComparison.Ordinal);

    // ID3v2.3.0 section 4.12 (ID3v2.2 section 4.12 for RVA): increment bits, the bits of a volume field, then the changes and peaks of the right and left channel and, in
    // ID3v2.3, of the two back channels, the center and the bass, each group only after the one before it.
    private NodeValue? DecodeRelativeVolume()
    {
        if (IsCut)
        {
            return AddBinary("Data", 0, Explain.FrameData);
        }

        if (Length < 2 || Data[1] == 0)
        {
            AddBinary("Data", 0, Explain.FrameData);
            InvalidVolume("id3v2.rvad-invalid", Length < 2 ? "it ends before the bits used for volume description" : "it uses 0 bits for the volume description, which may not be");
            return null;
        }

        int bits = Data[1];
        int width = (bits + 7) / 8;
        AddRange("Increment/Decrement", 0, 1, NodeValue.Hex(Data[0], 2), Explain.VolumeIncrement);
        AddRange("Bits Used for Volume Description", 1, 2, NodeValue.Integer(bits, "bits", "bit"), Explain.VolumeBits);

        int position = 2;
        foreach (string[] group in _major == 2 ? VolumeGroups[..1] : VolumeGroups)
        {
            if (position == Length && position > 2)
            {
                break;
            }

            // A group's peaks may be left out where nothing follows its changes (section 4.12 of ID3v2.3.0 and ID3v2.2.0).
            string[] fields = position + (group.Count(IsVolumeChange) * width) == Length ? [.. group.Where(IsVolumeChange)] : group;
            if (position + (fields.Length * width) > Length)
            {
                AddBinary("Data", position, Explain.FrameData);
                InvalidVolume("id3v2.rvad-invalid", "its fields end after the frame", isCut: true);
                return null;
            }

            foreach (string name in fields)
            {
                AddRange(name, position, position + width, Number(position, position + width), IsVolumeChange(name) ? Explain.RvadChange : Explain.RvadPeak);
                position += width;
            }
        }

        if (position < Length)
        {
            AddBinary("Data", position, Explain.FrameData);
        }

        return NodeValue.Integer(bits, "bits", "bit");
    }

    // A frame cut inside its fields shows the values before the cut, and nothing of it is listed as stated.
    private void InvalidVolume(string code, string why, bool isCut = false) =>
        _findings.Add(new Finding(Severity.Warning, code, isCut
            ? $"Frame {_frame.Name} is not read in full as a volume adjustment: {why}. The values shown stop there, and nothing is listed as stated from it."
            : $"Frame {_frame.Name} is not read as a volume adjustment: {why}.", _frame));

    private void AddTo(Node group, string name, int start, int end, NodeValue value, string description) =>
        group.Add(name, _content.OffsetOf(start), _content.FileLength(start, end), value, description);

    // An unsigned big-endian number; one too long for a long shows its bytes.
    private NodeValue Number(int start, int end)
    {
        ReadOnlySpan<byte> bytes = Data[start..end].TrimStart((byte)0);
        if (bytes.Length > 7)
        {
            return "0x" + Convert.ToHexString(Data[start..end]);
        }

        long value = 0;
        foreach (byte b in bytes)
        {
            value = (value << 8) | b;
        }

        return NodeValue.Integer(value);
    }

    private byte ReadEncoding()
    {
        Require(1, "text encoding");
        byte encoding = Data[0];
        AddRange("Encoding", 0, 1, Id3v2Text.EncodingName(encoding), Explain.Encoding, Topics.TextEncodings);

        if (encoding > 3)
        {
            _findings.Add(new Finding(
                Severity.Warning,
                "id3v2.encoding-invalid",
                $"Frame {_id} uses the undefined text encoding {encoding}; its text is shown as ISO-8859-1.",
                _frame));
        }
        else if (encoding > 1 && _major < 4)
        {
            _findings.Add(new Finding(
                Severity.Warning,
                "id3v2.encoding-not-allowed",
                $"Frame {_id} uses {Id3v2Text.EncodingName(encoding)}, which ID3v2.{_major} does not define.",
                _frame));
        }

        return encoding;
    }

    // Text frames hold one string in 2.2 and 2.3 and a terminator-separated list in 2.4; strings after the first terminator of an older frame are shown too.
    private List<string> AddTextValues(string name, int start, byte encoding, string description)
    {
        int width = Id3v2Text.TerminatorWidth(encoding);
        var ranges = new List<(int Start, int End)>();
        int i = start;
        while (i < Length)
        {
            int end = Id3v2Text.FindTerminator(Data, i, Length, encoding);
            ranges.Add((i, end));
            i = end + width;
        }

        while (ranges.Count > 1 && ranges[^1].Start == ranges[^1].End)
        {
            ranges.RemoveAt(ranges.Count - 1);
        }

        if (ranges.Count == 0)
        {
            ranges.Add((Math.Min(start, Length), Math.Min(start, Length)));
        }

        if (_major < 4 && ranges.Count > 1)
        {
            // ID3v2.2 and 2.3 section 4.2: after a terminator "all the following information should be
            // ignored and not be displayed". Some taggers still separate several values by terminators,
            // as ID3v2.4 does, so each string is shown and the finding says which reading is the specification's.
            int filled = ranges.Count(r => r.End > r.Start);
            _findings.Add(new Finding(
                Severity.Info,
                "id3v2.text-after-terminator",
                filled > 1
                    ? $"Frame {_id} has {Counts.Number(filled)} strings separated by terminators; ID3v2.{_major} section 4.2 says to ignore what follows the first, and ID3v2.4 separates values this way. Each string is shown."
                    : $"Frame {_id} has data after a terminated empty string; ID3v2.{_major} section 4.2 says to ignore what follows the first terminator, and ID3v2.4 separates values this way. It is shown.",
                _frame));
        }

        var values = new List<string>(ranges.Count);
        foreach ((int s, int e) in ranges)
        {
            values.Add(AddText(name, s, e, encoding, description));
        }

        return values;
    }

    private (string Text, int Next) AddTerminatedText(string name, int start, byte encoding, string description)
    {
        Require(start, name.ToLowerInvariant());
        int end = Id3v2Text.FindTerminator(Data, start, Length, encoding);
        if (end >= Length)
        {
            throw new TruncatedContentException($"{name.ToLowerInvariant()} terminator");
        }

        string text = AddText(name, start, end, encoding, description);
        return (text, end + Id3v2Text.TerminatorWidth(encoding));
    }

    private (string Text, int Next) AddTerminatedLatin1(string name, int start, string description)
    {
        Require(start, name.ToLowerInvariant());
        int end = Id3v2Text.FindTerminator(Data, start, Length, 0);
        if (end >= Length)
        {
            throw new TruncatedContentException($"{name.ToLowerInvariant()} terminator");
        }

        return (AddLatin1(name, start, end, description), end + 1);
    }

    private string AddText(string name, int start, int end, byte encoding, string description)
    {
        bool hasByteOrder = _bigEndian is not null;
        bool isCut = end == Length && IsCut;
        DecodedText decoded = Id3v2Text.Decode(Data, start, end, encoding, isCut, ref _bigEndian);
        string text = decoded.Text;

        if (decoded.MissingBom)
        {
            string assumed = hasByteOrder ? "the earlier byte order is assumed" : "little-endian is assumed";
            if (_major == 2)
            {
                // ID3v2.2 section 3.2 only says Unicode is UCS-2; unlike 2.3 and 2.4 it asks for
                // no byte order mark.
                _findings.Add(new Finding(Severity.Info, "id3v2.utf16-byte-order-assumed", $"Frame {_id} has UCS-2 text without a byte order mark, which ID3v2.2 does not require; {assumed}.", _frame));
            }
            else
            {
                _findings.Add(new Finding(
                    Severity.Warning,
                    "id3v2.utf16-without-bom",
                    hasByteOrder
                        ? $"Frame {_id} has a UTF-16 string without a byte order mark after one with it; {assumed}."
                        : $"Frame {_id} has UTF-16 text without a byte order mark; {assumed}.",
                    _frame));
            }
        }

        // ID3v2.4 section 4: "All strings in the same frame SHALL have the same byteorder."
        if (decoded.Bom is { } bom)
        {
            if (_major == 4 && _firstBom is { } first && first != bom && !_hasMixedByteOrder)
            {
                _hasMixedByteOrder = true;
                _findings.Add(new Finding(
                    Severity.Warning,
                    "id3v2.utf16-byte-order-mixed",
                    $"Frame {_id} has UTF-16 strings in both byte orders; ID3v2.4 requires one byte order per frame.",
                    _frame));
            }

            _firstBom ??= bom;
        }

        if (decoded.IsInvalid && !_hasInvalidText)
        {
            _hasInvalidText = true;
            _findings.Add(new Finding(
                Severity.Warning,
                "id3v2.text-invalid",
                $"Frame {_id} has text that is not valid {Id3v2Text.EncodingName(encoding)}; the bytes that do not decode are shown as U+FFFD.",
                _frame));
        }

        if (isCut)
        {
            long offset = _content.OffsetOf(start);
            _frame.Add(name, offset, _frameEnd - offset, text, description);
            _findings.Add(new Finding(
                Severity.Info,
                "id3v2.frame-text-cut",
                $"Frame {_id} holds {Counts.Of(_decodedSize - start, "byte", "bytes")} of text; the first {Counts.Number(end - start)} are decoded and shown, up to the analyzer's limit for one frame.",
                _frame));
            return text;
        }

        AddRange(name, start, end, text, description);
        return text;
    }

    private string AddLatin1(string name, int start, int end, string description)
    {
        string text = Encoding.Latin1.GetString(Data[start..end]);
        AddRange(name, start, end, text, description);
        return text;
    }

    // Binary data runs to the end of the frame, which may lie beyond the decoded prefix.
    private NodeValue AddBinary(string name, int start, string description)
    {
        long size = Math.Max(0, _decodedSize - start);
        long offset = _content.OffsetOf(Math.Min(start, Length));
        NodeValue value = NodeValue.Integer(size, "bytes");
        _frame.Add(name, offset, _frameEnd - offset, value, description);
        return value;
    }

    private void AddRange(string name, int start, int end, NodeValue value, string description, string? topic = null)
    {
        _frame.Add(name, _content.OffsetOf(start), _content.FileLength(start, end), value, description, topic);
    }

    // A counter longer than a long shows its bytes.
    private NodeValue FormatCounter(int start, int end)
    {
        if (end - start > 8)
        {
            return "0x" + Convert.ToHexString(Data[start..end]);
        }

        ulong value = 0;
        for (int i = start; i < end; i++)
        {
            value = (value << 8) | Data[i];
        }

        return value <= long.MaxValue ? NodeValue.Integer((long)value) : value.ToString(CultureInfo.InvariantCulture);
    }

    private void Require(int length, string field)
    {
        if (Length < length)
        {
            throw new TruncatedContentException(field);
        }
    }

    private sealed class TruncatedContentException(string field) : Exception
    {
        public string Field { get; } = field;
    }
}
