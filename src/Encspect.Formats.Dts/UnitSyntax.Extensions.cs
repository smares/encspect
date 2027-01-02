using System.Numerics;
using Encspect.Core;

namespace Encspect.Formats.Dts;

internal sealed partial class UnitSyntax
{
    private const uint XchSync = 0x5A5A5A5A;
    private const uint X96Sync = 0x1D95F262;
    private const uint XxchSync = 0x47004A03;

    // 6.4.2, 6.2.4.2, 6.5.2: the extension's sync word is aligned to 32 bits from the frame's start. XCh and X96 run to the end of the
    // frame as FSIZE gives it, which their size fields tie the word to. XXCH does not: its size field is that of its header only (the
    // channel sets' sizes follow), so a word is taken as XXCH when the CRC-16 over the header holds (6.5.2). Searching from the end of the
    // frame means a pseudo sync word inside the audio data cannot hide the real one.
    private FoundExtension? FindExtension(CoreHeader header, int baseByte, int availablePacked, int declared)
    {
        if (!header.HasExtendedAudio || header.ExtensionAudioId is not (0 or 2 or 6))
        {
            return null;
        }

        int id = header.ExtensionAudioId;
        uint sync = id switch { 0 => XchSync, 2 => X96Sync, _ => XxchSync };
        int first = (((_pos + 7) / 8) - baseByte + 3) & ~3;
        int last = Math.Min(declared, availablePacked) - 4;
        int fallback = -1;
        for (int offset = last & ~3; offset >= first; offset -= 4)
        {
            int at = baseByte + offset;
            if (PeekWord(at) != sync || PeekWord(at + 4) is not uint next)
            {
                continue;
            }

            int distance = declared - offset;
            switch (id)
            {
                case 0:
                    int xchSize = (int)(next >> 22);
                    if (xchSize + 1 >= 96 && (distance == xchSize + 1 || distance == xchSize))
                    {
                        return new FoundExtension(CoreExtension.Xch, at, distance == xchSize);
                    }

                    break;
                case 2:
                    int size96 = (int)(next >> 20) + 1;
                    if (size96 >= 96 && distance == size96)
                    {
                        return new FoundExtension(CoreExtension.X96, at, false);
                    }

                    break;
                default:
                    int headerSize = (int)(next >> 26) + 1;
                    if (headerSize < 11 || headerSize > distance)
                    {
                        break;
                    }

                    if (Crc16.Compute(_view.Peek(at + 4, headerSize - 4)) == 0)
                    {
                        return new FoundExtension(CoreExtension.Xxch, at, false);
                    }

                    if (fallback < 0 && XxchSizesReachEnd(at, headerSize, distance))
                    {
                        fallback = at;
                    }

                    break;
            }
        }

        return fallback >= 0 ? new FoundExtension(CoreExtension.Xxch, fallback, false) : null;
    }

    // 6.5.2 Table 6-21: the header and the channel sets' sizes (14 bits each, after the 14 bits that give the header size, the
    // channel set CRC flag, the speaker mask width and the number of sets) add up to the distance, less the up to three bytes that
    // align the end of the frame.
    private bool XxchSizesReachEnd(int at, int headerSize, int distance)
    {
        int bit = (at + 4) * 8 + 12;
        int sets = PeekBits(bit, 2) + 1;
        if (sets < 1)
        {
            return false;
        }

        long total = headerSize;
        for (int i = 0; i < sets; i++)
        {
            int size = PeekBits(bit + 2 + (i * 14), 14);
            if (size < 0)
            {
                return false;
            }

            total += size + 1;
        }

        return total <= distance && distance - total <= 3;
    }

    // Up to 24 bits at a bit position of the unit, or -1 where the bytes are not there.
    private int PeekBits(int bit, int width)
    {
        int value = 0;
        for (int i = 0; i < width; i++)
        {
            int b = _view.PeekByte((bit + i) >> 3);
            if (b < 0)
            {
                return -1;
            }

            value = (value << 1) | ((b >> (7 - ((bit + i) & 7))) & 1);
        }

        return value;
    }

    private uint? PeekWord(int index)
    {
        int a = _view.PeekByte(index);
        int b = _view.PeekByte(index + 1);
        int c = _view.PeekByte(index + 2);
        int d = _view.PeekByte(index + 3);
        return (a | b | c | d) < 0 ? null : (uint)((a << 24) | (b << 16) | (c << 8) | d);
    }

    private static string HowFound(CoreHeader header) => header.ExtensionAudioId switch
    {
        0 => "no XCh sync word lies at the distance from the end of the frame that its size gives (6.4.2)",
        2 => "no X96 sync word lies at the distance from the end of the frame that its size gives (6.2.4.2)",
        _ => "no XXCH sync word lies in the frame with a header size that fits and either a CRC-16 that holds or channel set sizes that lead to the end of the frame (6.5.2)",
    };

    private string ExtensionName(CoreHeader header) => header.ExtensionAudioId switch { 0 => "XCh", 2 => "X96", _ => "XXCH" };

    // The core's data after its headers: the subframes, the optional information, up to the extension or the end of the frame.
    private Node? AddCoreData(int headerEnd, int dataEnd)
    {
        if (_tree is null || dataEnd <= headerEnd)
        {
            return null;
        }

        return _tree.Field("Core Audio Data", headerEnd, dataEnd, NodeValue.Integer((dataEnd - headerEnd + 7) / 8, "bytes"), Explain.CoreAudioData, Topics.CoreFrames);
    }

    private void ReadExtension(CoreHeader header, FoundExtension found, int endBit)
    {
        int outer = _limit;
        try
        {
            ReadExtensionWithin(header, found, endBit);
        }
        finally
        {
            _limit = outer;
        }
    }

    private void ReadExtensionWithin(CoreHeader header, FoundExtension found, int endBit)
    {
        int syncBit = found.Byte * 8;
        _limit = Math.Min(_limit, endBit);
        _pos = syncBit;
        int depth = _tree?.Depth ?? 0;
        Facts.Extension = found.Kind;
        Facts.CoreExtensionSize = (endBit - syncBit) / 8;
        string name = found.Kind switch { CoreExtension.Xch => "XCh Extension", CoreExtension.X96 => "X96 Extension", _ => "XXCH Extension" };
        _tree?.Open(name, syncBit, found.Kind switch { CoreExtension.Xch => Explain.Xch, CoreExtension.X96 => Explain.X96, _ => Explain.Xxch }, Topics.CoreExtensions);
        try
        {
            switch (found.Kind)
            {
                case CoreExtension.Xch:
                    ReadXch(header, found, endBit);
                    break;
                case CoreExtension.X96:
                    ReadX96(header, endBit);
                    break;
                default:
                    ReadXxch(found, endBit);
                    break;
            }
        }
        catch (EndOfStreamException)
        {
            if (!IsIncomplete)
            {
                ReportGroup(Issue.HeaderOverrun, name, syncBit, endBit, $"the frame ends inside the {ExtensionName(header)} extension's header");
            }
        }

        _tree?.CloseTo(depth + 1, Here);
        _tree?.Close(endBit, NodeValue.Integer((endBit - syncBit) / 8, "bytes"));
    }

    // 6.4.2 Table 6-17, 6.4.3 Table 6-18.
    private void ReadXch(CoreHeader header, FoundExtension found, int endBit)
    {
        Hex("Sync Word", 32, Explain.XchSync, Topics.CoreExtensions);
        int start = _pos;
        int fsize = (int)Read(10);
        _tree?.Field("Extension Frame Size", start, _pos, NodeValue.Integer(fsize + 1, "bytes"), Explain.XchFsize, Topics.CoreExtensions);
        if (found.IsLegacySize)
        {
            Report(Issue.ExtensionSizeLegacy, "Extension Frame Size", start, _pos, $"XChFSIZE is {Counts.Number(fsize)}, the distance to the end of the frame, where 6.4.2 gives XChFSIZE + 1");
        }

        Num("Extension Channel Arrangement", 4, Explain.XchAmode, Topics.CoreExtensions);
        ReadAudioHeader(false, header);
        Facts.XchDataStart = _pos;
        Facts.XchDataEnd = endBit;
        AddCoreData(_pos, endBit, "Extension Audio Data", Explain.XchData);
    }

    private void AddCoreData(int start, int end, string name, string description)
    {
        if (_tree is not null && end > start)
        {
            _tree.Field(name, start, end, NodeValue.Integer((end - start + 7) / 8, "bytes"), description, Topics.CoreExtensions);
        }
    }

    // nSBS96 of the X96 header in hand.
    private int _x96First;

    // 6.2.4.2 Table 6-1, 6.2.4.4 Table 6-4.
    private void ReadX96(CoreHeader header, int endBit)
    {
        Hex("Sync Word", 32, Explain.X96Sync, Topics.CoreExtensions);
        Num("Extension Frame Size", 12, Explain.X96Fsize, Topics.CoreExtensions, "bytes", 1);
        int start = _pos;
        int revision = Num("Revision Number", 4, Explain.X96Revno, Topics.CoreExtensions);
        if (revision == 0)
        {
            Report(Issue.ReservedValue, "Revision Number", start, _pos, "REVNO 0 is reserved (Table 6-2)");
        }
        else if (revision > 8)
        {
            Report(Issue.RevisionIncompatible, "Revision Number", start, _pos, $"X96 REVNO {revision}");
        }

        _tree?.Open("Channel Set Header", _pos, Explain.X96ChannelSetHeader, Topics.CoreExtensions);
        bool highResolution = Flag("IsHighResolution", Explain.X96HighRes, Topics.CoreExtensions);
        if (revision < 8)
        {
            start = _pos;
            int first = Num("First Encoded Subband", 5, Explain.X96Sbs, Topics.CoreExtensions);
            _x96First = first;
            if (first > 27)
            {
                Report(Issue.ReservedValue, "First Encoded Subband", start, _pos, $"nSBS96 is {first}, above the 27 that 6.2.4.4 allows");
            }
        }

        int firstSubband = revision < 8 ? _x96First : 32;
        int channels = Math.Max(1, Facts.PrimaryChannels);
        PerChannel("Last Encoded Subband", 6, Explain.X96Sbe, channels, _subs, v => NodeValue.Integer(v, "subband"), Topics.CoreExtensions);
        PerChannel("Joint Intensity Coding Index", 3, Explain.Joinx, channels, _joinx, v => v == 0 ? "0 (disabled)" : $"{v} (copies channel {v})", Topics.CoreExtensions);
        PerChannel("Scale Factor Code Book", 3, Explain.X96Shuff, channels, _shuff, v => v <= 4 ? $"{v}: S{(char)('A' + v)}129, 6-bit table" : v == 5 ? "5: linear, 6-bit table" : $"{v} (invalid)", Topics.CoreExtensions,
            (_, v) => v > 5 ? $"SHUFF96 {v} is invalid (Table 6-6)" : null, Issue.ReservedValue);
        PerChannel("Bit Allocation Quantizer Select", 3, Explain.X96Bhuff, channels, _bhuff, v => v <= 6 ? $"{v}: {(char)('A' + v)}{(highResolution ? 33 : 17)}" : $"7: linear, {Counts.Number(highResolution ? 4 : 3)} bits", Topics.CoreExtensions);
        _tree?.Open("Quantization Index Codebook Select", _pos, Explain.X96Sel, Topics.CoreExtensions);
        int[][] sel = [.. Enumerable.Range(0, channels).Select(_ => new int[10])];
        for (int n = 0; n < (highResolution ? 10 : 6); n++)
        {
            _tree?.Open($"ABITS {n + 2}", _pos, Explain.X96Sel, Topics.CoreExtensions);
            for (int ch = 0; ch < channels; ch++)
            {
                int at = _pos;
                int value = (int)Read(SelBits[n]);
                sel[ch][n] = value;
                _tree?.Field($"Channel {ch + 1}", at, _pos, NodeValue.Integer(value), Explain.X96Sel, Topics.CoreExtensions);
            }

            _tree?.Close(Here);
        }

        _tree?.Close(Here);
        if (header.HasCrc)
        {
            Crc("Audio Header CRC", Explain.Ahcrc96, 2, "not verified: 6.2.4.4 says this value will not be used");
        }

        _tree?.Close(Here);
        // A first subband above 27 is an error by 6.2.4.4, as a revision above 8 is: the frame's X96 cannot be read.
        if (revision is >= 1 and <= X96Header.HighestRevision && channels <= CoreAudioHeader.MaxCoreChannels && (revision >= 8 || firstSubband <= 27))
        {
            Facts.X96 = new X96Header(highResolution, firstSubband, [.. _subs.Take(channels).Select(v => v + 1)], [.. _joinx.Take(channels)], [.. _shuff.Take(channels)], [.. _bhuff.Take(channels)], sel);
            Facts.X96DataStart = _pos;
            Facts.X96DataEnd = endBit;
        }

        AddCoreData(_pos, endBit, "Extension Audio Data", Explain.X96Data);
    }

    // 6.5.3 Table 6-23: the downmix of a channel set into the speakers below it, which targets names by the bits of Table 6-22. A code of the scale or of a coefficient
    // stands for DmixTable's entry 4 (code - 1) (D.11), from 1 to 61 (the scale from 11, the first entry InvDmixTable has); a coefficient's top bit is its sign, 1 for plus,
    // and 0 is none. A set with another code cannot be read.
    private XxchDownmix? ReadXxchDownmix(int set, int channels, int maskBits, uint targets, ref bool isReadable)
    {
        if (!Flag("HasDownmixCoefficients", Explain.XxchHasDownmix, Topics.CoreExtensions))
        {
            return null;
        }

        bool isEmbedded = Flag("IsDownmixEmbedded", Explain.XxchDownmixEmbedded, Topics.CoreExtensions);
        int start = _pos;
        int scale = (int)Read(6);
        _tree?.Field("Downmix Scale Code", start, _pos, NodeValue.Integer(scale), Explain.XxchDownmixScale, Topics.CoreExtensions);
        if (scale is < 11 or > 61)
        {
            Report(Issue.ReservedValue, "Downmix Scale Code", start, _pos, $"channel set {set}'s scale code {scale} names no entry of the inverse table, which takes codes from 11 to 61 (D.11)");
            isReadable = false;
        }

        var maps = new uint[channels];
        _tree?.Open("Downmix Channel Maps", _pos, Explain.XxchDownmixMap, Topics.CoreExtensions);
        for (int ch = 0; ch < channels; ch++)
        {
            int at = _pos;
            maps[ch] = Read(maskBits);
            _tree?.Field($"Channel {ch + 1}", at, _pos, NodeValue.Hex(maps[ch], 8), Explain.XxchDownmixMap, Topics.CoreExtensions);
            if ((maps[ch] & ~targets) != 0)
            {
                Report(Issue.ReservedValue, $"Channel {ch + 1}", at, _pos, $"channel {ch + 1} of channel set {set} is mixed into a position that neither the core's channels nor the sets before it feed (6.5.3)");
                isReadable = false;
            }
        }

        _tree?.Close(Here);
        var coefficients = new int[channels][];
        _tree?.Open("Downmix Coefficients", _pos, Explain.XxchDownmixCoefficients, Topics.CoreExtensions);
        for (int ch = 0; ch < channels; ch++)
        {
            coefficients[ch] = new int[32];
            for (int bit = 0; bit < maskBits; bit++)
            {
                if ((maps[ch] & (1u << bit)) == 0)
                {
                    continue;
                }

                int at = _pos;
                int raw = (int)Read(7);
                int code = raw & 63;
                _tree?.Field($"Channel {ch + 1} to Bit {bit}", at, _pos, NodeValue.Integer(raw), Explain.XxchDownmixCoefficients, Topics.CoreExtensions);
                if (code > 61)
                {
                    Report(Issue.ReservedValue, $"Channel {ch + 1} to Bit {bit}", at, _pos, $"the downmix coefficient code {code} is beyond the 61 that name an entry of the table (D.11)");
                    isReadable = false;
                }
                else if (code > 0)
                {
                    coefficients[ch][bit] = ((raw & 64) != 0 ? 1 : -1) * ((4 * (code - 1)) + 1);
                }
            }
        }

        _tree?.Close(Here);
        return new XxchDownmix(isEmbedded, Math.Clamp(4 * (scale - 1), 40, 240), coefficients);
    }

    // Table 6-22 reserves bits 28 to 31.
    private const uint ReservedSpeakers = 0xF000_0000;

    // The frame header's core mask has to name the positions of the core's arrangement and LFE channel (6.5.2), with the side channels (bits 9 and 10) where
    // it puts them in place of the surround pair (bits 3 and 4); a channel set adds none of them. Returns what contradicts that, or null.
    private string? CoreMaskContradiction(uint coreMask, uint added)
    {
        uint core = Layouts.Arrangement(Facts.Core.Amode).Aggregate(0u, (bits, position) => bits | (1u << (int)position));
        core |= Facts.Core.Lff is 1 or 2 ? 1u << (int)Position.Lfe : 0;
        uint stated = coreMask;
        foreach ((Position side, Position surround) in new[] { (Position.LeftSide, Position.LeftSurround), (Position.RightSide, Position.RightSurround) })
        {
            if ((stated & (1u << (int)side)) != 0 && (stated & (1u << (int)surround)) == 0)
            {
                stated = (stated & ~(1u << (int)side)) | (1u << (int)surround);
            }
        }

        return stated != core ? $"a core speaker activity mask, 0x{coreMask:X}, that does not match the core's channels"
            : (added & (coreMask | core)) != 0 ? "a channel set that names a position of the core's"
            : null;
    }

    // 6.5.2 Table 6-21, 6.5.3 Table 6-23: the frame header with its CRC, and the first fields of each channel set's header.
    private void ReadXxch(FoundExtension found, int endBit, bool readSync = true)
    {
        int syncByte = found.Byte;
        if (readSync)
        {
            Hex("Sync Word", 32, Explain.XxchSync, Topics.CoreExtensions);
        }

        int headerSize = HeaderSize(6, Explain.XxchHeaderSize, Topics.CoreExtensions);
        bool setCrc = Flag("HasChannelSetCrc", Explain.XxchSetCrc, Topics.Crc);
        int maskStart = _pos;
        int maskBits = Num("Speaker Mask Bits", 5, Explain.XxchMaskBits, Topics.CoreExtensions, "bits", 1) + 1;
        bool isMaskTooNarrow = maskBits <= 6;
        if (isMaskTooNarrow)
        {
            // Table 6-23 reads each channel set's mask with nuBits4SpkrMaskXXCh - 6 bits, and ffprobe refuses a width up to 6 (#176).
            Report(Issue.ReservedValue, "Speaker Mask Bits", maskStart, _pos, $"the mask has {Counts.Of(maskBits, "bit", "bits")}, but the channel set masks are read with 6 bits fewer (Table 6-23), so it needs more than 6; the channel sets are not read");
        }

        int sets = Num("Channel Sets", 2, Explain.XxchSets, Topics.CoreExtensions, "channel sets", 1) + 1;
        var sizes = new int[sets];
        _tree?.Open("Channel Set Sizes", _pos, Explain.XxchSetSizes, Topics.CoreExtensions);
        for (int i = 0; i < sets; i++)
        {
            int start = _pos;
            sizes[i] = (int)Read(14) + 1;
            _tree?.Field($"Channel Set {i + 1}", start, _pos, NodeValue.Integer(sizes[i], "bytes"), Explain.XxchSetSizes, Topics.CoreExtensions);
        }

        _tree?.Close(Here);
        uint coreMask = Hex("Core Speaker Activity Mask", maskBits, Explain.XxchCoreMask, Topics.DtsChannelArrangements);
        Facts.XxchCoreMask = (int)coreMask;
        // The decoder does not take the frame header's word where its CRC-16 fails, though the word is still listed.
        bool isReadable = ReadHeaderCrc(syncByte, headerSize, "XXCH", Explain.XxchCrc, "The XXCH frame header's CRC-16 (6.5.2) fails");
        if (isMaskTooNarrow)
        {
            // ffprobe checks the header's CRC-16 before it looks at the width, and refuses the extension: the frame is not an extension frame.
            AddCoreData(Math.Max(_pos, (syncByte + headerSize) * 8), endBit, "Extension Audio Data", Explain.XxchRefusedData);
            if (readSync)
            {
                Facts.Extension = CoreExtension.None;
            }

            _pos = endBit;
            return;
        }

        int setStart = Math.Max(syncByte + headerSize, Aligned(_pos) / 8);
        uint mask = 0;
        int channels = 0;
        XxchPlan? plan = null;
        bool isJoint = false;
        for (int i = 0; i < sets && setStart < endBit / 8; i++)
        {
            int setEnd = Math.Min(setStart + sizes[i], endBit / 8);
            int outerSet = _limit;
            _limit = Math.Min(_limit, setEnd * 8);
            _pos = setStart * 8;
            _tree?.Open($"Channel Set {i + 1}", _pos, Explain.XxchSet, Topics.CoreExtensions);
            int sizeStart = _pos;
            int size = Num("Header Size", 7, Explain.XxchSetHeaderSize, Topics.CoreExtensions, "bytes", 1) + 1;
            int sizeEnd = _pos;
            int count = Num("Channels", 3, Explain.XxchSetChannels, Topics.CoreExtensions, "channels", 1) + 1;
            int start = _pos;
            uint layout = Read(maskBits - 6) << 6;
            _tree?.Field("Speaker Layout Mask", start, _pos, NodeValue.Hex(layout, 8), Explain.XxchSetMask, Topics.DtsChannelArrangements);
            if (BitOperations.PopCount(layout) != count)
            {
                Report(Issue.ReservedValue, "Speaker Layout Mask", start, _pos, $"the mask of channel set {i + 1} names {Counts.Of(BitOperations.PopCount(layout), "position", "positions")} for its {Counts.Of(count, "channel", "channels")} (6.5.3)");
                isReadable = false;
            }

            if ((layout & ReservedSpeakers) != 0)
            {
                Report(Issue.ReservedValue, "Speaker Layout Mask", start, _pos, $"the mask of channel set {i + 1} names bits among 28 to 31, which Table 6-22 reserves");
            }

            XxchDownmix? downmix = ReadXxchDownmix(i + 1, count, maskBits, coreMask | mask, ref isReadable);
            ReadCodingFields(count, (readSync ? Facts.PrimaryChannels : 0) + channels, false, !readSync);
            isJoint |= _joinx.Take(count).Any(v => v > 0);
            mask |= layout;
            channels += count;
            int headerEnd = (setStart + size) * 8;
            if (_pos > headerEnd - (setCrc ? 16 : 0))
            {
                Report(Issue.SubstreamOverrun, "Header Size", sizeStart, sizeEnd, $"channel set {i + 1}'s header fields end at byte {((_pos + 7) / 8) - setStart}, past the {Counts.Bytes(size)} its size field gives");
                isReadable = false;
            }
            else if (setCrc)
            {
                int crcVerdict = CrcVerdict(setStart, size);
                _pos = headerEnd - 16;
                Crc("Header CRC", Explain.XxchSetCrcField, crcVerdict, "not checked");
                if (crcVerdict == 0)
                {
                    isReadable = false;
                    Report(Issue.CrcMismatch, "Header CRC", _pos - 16, _pos, $"The CRC-16 of XXCH channel set {i + 1}'s header (6.5.3) fails");
                }
            }
            else
            {
                _pos = headerEnd;
            }

            AddCoreData(_pos, setEnd * 8, "Channel Set Data", Explain.XxchSetData);
            // A set the frame cuts holds less than its size says; one that has no header fields to read holds no audio header.
            if (!_isBuilding && sets == 1 && Facts.Audio is { } core && isReadable && setStart + sizes[i] <= endBit / 8)
            {
                plan = new XxchPlan((int)coreMask, CoreAudioHeader.Of(count, core.Subframes, _subs, _vqsub, _joinx, _thuff, _shuff, _bhuff, _sel, _adj, Facts.Core, Facts), layout, _pos, setEnd * 8, downmix);
            }

            _tree?.Close(setEnd * 8, NodeValue.Integer(setEnd - setStart, "bytes"));
            _limit = outerSet;
            setStart += sizes[i];
        }

        Facts.XxchChannels = channels;
        Facts.XxchSpeakerMask = mask & ~ReservedSpeakers;
        // The decoder adds XXCH's channels to a core of up to 5.1, and outputs up to 8 channels in all. Several channel sets and joint intensity coding within XXCH are not decoded: no
        // other decoder reads them as the text does, and no real file at hand has them (docs/design/dts-extension-decoders.md).
        if (readSync && isReadable && !_isBuilding && Facts.Audio is { } audio)
        {
            Facts.XxchUnsupported = (mask & ReservedSpeakers) != 0 ? $"speaker positions that Table 6-22 reserves, mask 0x{mask:X8}"
                : sets > 1 ? $"{Counts.Number(sets)} channel sets"
                : isJoint ? "joint intensity coding"
                : Tables.ArrangementChannels(Facts.Core.Amode) is not (> 0 and <= 5) || Layouts.Arrangement(Facts.Core.Amode).Contains(Position.None) ? "a core arrangement that XXCH is not added to"
                : CoreMaskContradiction(coreMask, mask) is { } contradiction ? contradiction
                : audio.Channels + channels + (audio.Lff > 0 ? 1 : 0) > CoreAudioHeader.MaxChannels ? $"more than {CoreAudioHeader.MaxChannels} channels with the core's"
                : null;
            Facts.XxchPlan = Facts.XxchUnsupported is null ? plan : null;
        }
        _pos = endBit;
    }
}
