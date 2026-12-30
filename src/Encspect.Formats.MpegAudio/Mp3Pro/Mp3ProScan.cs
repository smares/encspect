using Encspect.Core;

namespace Encspect.Formats.MpegAudio.Mp3Pro;

internal enum SbrDecision : byte
{
    None,
    Decoded,
    ReBordered,
    Off,
    Lost,
}

// Why a frame was decided as it was (the fixed list of "SBR Decision" in docs/design/mp3pro.md).
internal enum SbrReason : byte
{
    None,
    CrcFailed,
    ContinuityBit,
    BeforeHeader,
    FlushFrame,
    NoElement,
    ReadFailed,
    HeaderField1,
    TablesNotBuilt,
    UnderFailedTables,
    Border,
    Range,
    SecondChannelFailed,
    ElementType,
    FirstFrameGate,

    // The frame's ancillary data are another extension's (docs/design/mp3-combinations.md).
    OtherExtension,
}

[Flags]
internal enum SbrFlags : ushort
{
    None = 0,
    CrcFailed = 1,
    ContinuityMismatch = 2,
    HasHeader = 4,
    Overlaps = 8,
    ReservedBits = 16,
    BorderMismatch = 32,
    Readable = 64,

    // Every channel codes its first envelope and its first noise floor across frequency (the frame whose references hold no state of the frames before it).
    FrequencyCoded = 128,

    // The band tables were built at this frame's header.
    Rebuilt = 256,

    // The element's continuity bit is 0.
    ContinuityClear = 512,

    // The last element before this record that could be read and passes its CRC has a continuity bit of 0.
    FollowsContinuityClear = 1024,
}

// One frame's record: where its segment is, what became of it, and the figures the series and statistics take from it.
internal struct SbrRecord
{
    public int Frame;

    // A frame lost to a level out of range or to a failure in its second channel is still given to the decoder, which keeps its state through it; every other lost frame is a gap.
    public readonly bool KeepsDecoderState => Decision == SbrDecision.Lost && Reason is SbrReason.Range or SbrReason.SecondChannelFailed or SbrReason.Border;

    // The segment's first byte in the stream's image, or -1 where the frame has no element.
    public long Offset;

    public uint Data;

    public int DataLength;

    public SbrDecision Decision;

    public SbrReason Reason;

    public SbrFlags Flags;

    public SbrFault Fault;

    // The header in force after the frame, or -1.
    public int Header;

    // What the frame's own element decided before the gate: a gated stream's records read as off, and its findings keep these.
    public SbrReason FindingReason;

    public SbrNoElement NoElement;

    public bool IsMono;

    // Per frame figures, packed by SbrFigures.
    public uint Figures;

    // For a frame lost to a level out of range: the slots each channel's grid covers (8 bits each), by which the decoder moves the noise table's place on.
    public uint NoiseSlots;

    public readonly bool HasElement => DataLength > 0;
}

// Per-frame figures the series show, packed into 32 bits.
internal static class SbrFigures
{
    public static uint Pack(SbrData data, SbrHeader header)
    {
        uint value = 1;
        int channels = data.Channels.Length;
        int timeCoded = 0;
        int envelopes = 0;
        for (int c = 0; c < channels; c++)
        {
            SbrChannel channel = data.Channels[c];
            value |= (uint)channel.Grid.Class << (1 + (c * 2));
            value |= (uint)(channel.Grid.Envelopes - 1) << (5 + (c * 2));
            value |= (uint)channel.InverseFiltering << (9 + (c * 2));
            value |= (channel.Block.Count > 0 ? 1u : 0u) << (13 + c);
            foreach (int direction in channel.EnvelopeDirections)
            {
                envelopes++;
                timeCoded += direction;
            }
        }

        value |= (uint)timeCoded << 15;
        value |= (uint)envelopes << 19;
        value |= (data.Coupled ? 1u : 0u) << 23;
        value |= (data.PseudoStereo ? 1u : 0u) << 24;
        value |= (uint)channels << 25;
        return value;
    }

    public static bool Has(uint figures) => (figures & 1) != 0;

    public static int Channels(uint figures) => (int)(figures >> 25) & 3;

    public static int FrameClass(uint figures, int channel) => (int)(figures >> (1 + (channel * 2))) & 3;

    public static int Envelopes(uint figures, int channel) => ((int)(figures >> (5 + (channel * 2))) & 3) + 1;

    public static int InverseFiltering(uint figures, int channel) => (int)(figures >> (9 + (channel * 2))) & 3;

    public static bool HasBlock(uint figures, int channel) => ((figures >> (13 + channel)) & 1) != 0;

    public static int TimeCoded(uint figures) => (int)(figures >> 15) & 15;

    public static int TotalEnvelopes(uint figures) => (int)(figures >> 19) & 15;

    public static bool IsCoupled(uint figures) => ((figures >> 23) & 1) != 0;

    public static bool HasPseudoStereo(uint figures) => ((figures >> 24) & 1) != 0;
}

// What a stream's elements add up to.
internal sealed class SbrTally
{
    public int Elements;
    public int Headers;
    public int Unread;
    public int CrcStored;
    public int CrcFailed;
    public int FlushFrames;
    public long ElementBytes;
    public readonly Dictionary<int, int> Sizes = [];
    public readonly int[] Decisions = new int[5];
    public readonly int[] Reasons = new int[16];
    public readonly int[] FrameClasses = new int[4];
    public readonly int[] EnvelopeCounts = new int[5];
    public int StereoElements;
    public int CoupledElements;
    public int EnvelopesTotal;
    public int EnvelopesTimeCoded;
    public readonly int[] InverseFiltering = new int[4];
    public int Channels;
    public int Blocks;
    public int PseudoOn;
    public int PseudoOff;
    public readonly SortedDictionary<int, int> Widths = [];
}

// The state and records of one stream of Layer III frames at a core rate an mp3PRO decoder accepts.
internal sealed class Mp3ProScan(int coreRate)
{
    private const int EvidenceFrames = 32;
    public const int EvidenceNeeded = 8;
    private const int FlushWindow = 4;

    private readonly SbrHeader _default = new(0, 0, 5, 7, 0, 0, false, false, false, 0, 2, 1, 2, 2, 2, 1, 1, 0, 0);

    // Stream state (docs/design/mp3pro.md, "Per-frame decisions").
    private SbrHeader? _stored;
    private Mp3ProBands? _tables;
    private bool _hasAccepted;
    private SbrStatus _status = SbrStatus.BeforeHeader;
    private bool _storedMono;
    private bool _hasType;
    private bool _storedContinuity = true;
    private readonly double[][] _references = [new double[64], new double[64]];
    private readonly int[][] _noiseReferences = [new int[64], new int[64]];
    private readonly int[] _lastBorder = new int[2];
    private bool _skipBorder;
    private readonly bool[] _skipRange = new bool[2];
    private bool _latchSet;

    public int OutputRate => coreRate * 2;

    // Set before Process by a decoder that replays the scan: the frame's values are put in LastCapture.
    public bool CapturesValues { get; set; }

    public SbrCapture? LastCapture { get; private set; }

    private readonly int[] _fields = new int[2];

    public ChunkedList<SbrRecord> Records { get; } = new();

    // False for the decoder's replay, which needs the values of one frame at a time and the first record's mono flag: it keeps no record per frame, so its memory is bounded by the stream's state.
    public bool KeepsRecords { get; init; } = true;

    private int _recordCount;
    private bool _firstIsMono;

    // The accepted headers, one for each that differs from the one before, each with the band tables it gives (SbrRecord.Header is the index).
    public List<(SbrHeader Header, Mp3ProBands Tables)> Headers { get; } = [];

    public SbrTally Tally { get; } = new();

    // The first frame's gate verdict, and whether the evidence holds.
    public bool IsGated { get; private set; }

    public bool StartsAsPlusV { get; set; }

    public bool HasEvidence { get; private set; }

    public bool IsDecided { get; private set; }

    public int FirstFrame { get; set; } = -1;

    // The frame the first-frame gate judged: the first whose element lies inside the stream; -1 where there is none.
    public int JudgedFrame { get; private set; } = -1;

    private bool _isJudged;

    private bool _isAfterVbrHeader;

    // Kept here so that the decoder need not walk back to the last readable element (FollowsContinuityClear).
    private bool _lastReadClearsContinuity;

    private int _beforeFrames;

    public int LastFrame { get; set; }

    public int EvidenceCount { get; private set; }

    public int AudioFrames { get; private set; }

    public bool HasPseudoStereoLatch => _latchSet && _latchValue;

    private bool _latchValue;

    public int ChannelsChangedAt { get; private set; } = -1;

    public bool UsesPatchField { get; private set; }

    public Dictionary<int, ByteRange[]> Ranges { get; } = [];

    public string? FirstTableError { get; private set; }

    public string? FirstFaultText { get; private set; }

    public enum SbrStatus
    {
        BeforeHeader,
        On,
        OffAfterFailure,
        AwaitHeader,
    }

    public SbrStatus Status => _status;

    // The elements anywhere in the stream that read with a CRC that holds, and the frame of the first.
    public int VerifiedElements { get; private set; }

    public int FirstVerifiedFrame { get; private set; } = -1;

    // Processes one frame's segment: framing is from Mp3ProElement.Frame, segment holds its SegmentBytes where it has an element.
    public void Process(int frame, bool isVbrHeader, bool coreIsMono, in SbrFraming framing, byte[]? segment, long offset, ByteRange[]? ranges, uint data, bool beforeStream = false)
    {
        LastCapture = null;
        var record = new SbrRecord { Frame = frame, Offset = -1, Header = -1, IsMono = coreIsMono, NoElement = framing.Reason };
        if (FirstFrame < 0)
        {
            FirstFrame = frame;
        }

        // The gate judges the first frame whose element lies inside the stream; the frames before it, whose main data begin before the stream, have no band replication.
        // Where MP3+V data start the stream (joined files), the gate waits for the first element whose CRC holds: judged on their frames, it would take the
        // stream for one without band replication.
        bool isBefore = !_isJudged && (beforeStream || (StartsAsPlusV && !HasRightCrc(framing, segment)));
        if (!_isJudged && !isBefore)
        {
            _isJudged = true;
            JudgedFrame = frame;
            IsGated = Gate(isVbrHeader, framing, segment);
            _isAfterVbrHeader = isVbrHeader && !IsGated;
        }
        else if (_isAfterVbrHeader && !isVbrHeader && !isBefore && framing.HasElement && framing.Reason != SbrNoElement.TooShort)
        {
            // A rejected header in the first frame with an element behind a VBR header frame gates the stream, as one in the first frame does (the black-box comparison with MusicMatch Jukebox 10).
            _isAfterVbrHeader = false;
            if (RejectsHeader(framing, segment))
            {
                IsGated = true;
                JudgedFrame = frame;
            }
        }

        LastFrame = frame;
        if (isVbrHeader)
        {
            return;
        }

        AudioFrames++;
        if (isBefore)
        {
            _beforeFrames++;
        }

        int index = _recordCount;
        if (index > 0 && ChannelsChangedAt < 0 && _firstIsMono && !coreIsMono)
        {
            ChannelsChangedAt = frame;
        }

        if (framing.HasElement && segment is not null)
        {
            record.Offset = offset;
            record.Data = data;
            record.DataLength = segment.Length;
            if (ranges is not null)
            {
                Ranges[index] = ranges;
            }
        }

        if (!framing.HasElement || framing.Reason == SbrNoElement.TooShort)
        {
            DecideWithoutElement(ref record);
        }
        else
        {
            DecideWithElement(ref record, framing, segment!);
        }

        if (record.Decision == SbrDecision.Lost)
        {
            // A frame lost to its border has read its grid, so the next frame's border is still checked against where it ended.
            ResetAfterLost(keepsBorder: record.Reason == SbrReason.Border);
        }

        if (_lastReadClearsContinuity)
        {
            record.Flags |= SbrFlags.FollowsContinuityClear;
        }

        if ((record.Flags & (SbrFlags.Readable | SbrFlags.CrcFailed)) == SbrFlags.Readable)
        {
            _lastReadClearsContinuity = (record.Flags & SbrFlags.ContinuityClear) != 0;
        }

        if (KeepsRecords)
        {
            Records.Add(record);
        }

        if (_recordCount++ == 0)
        {
            _firstIsMono = record.IsMono;
        }

        if (AudioFrames - _beforeFrames <= EvidenceFrames && record.HasElement && (record.Flags & SbrFlags.CrcFailed) == 0 && framing.Reason == SbrNoElement.None
            && record.Fault == SbrFault.None && record.Reason != SbrReason.ReadFailed)
        {
            EvidenceCount++;
        }

        if (record.HasElement && (record.Flags & SbrFlags.CrcFailed) == 0 && framing.Reason == SbrNoElement.None && record.Fault == SbrFault.None && record.Reason != SbrReason.ReadFailed)
        {
            FirstVerifiedFrame = VerifiedElements++ == 0 ? frame : FirstVerifiedFrame;
        }
    }

    private bool Gate(bool isVbrHeader, in SbrFraming framing, byte[]? segment)
    {
        if (!framing.HasElement)
        {
            return true;
        }

        if (framing.Reason == SbrNoElement.TooShort)
        {
            return !isVbrHeader;
        }

        return RejectsHeader(framing, segment);
    }

    private static bool HasRightCrc(in SbrFraming framing, byte[]? segment)
    {
        if (!framing.HasElement || framing.Reason != SbrNoElement.None || segment is null)
        {
            return false;
        }

        (int stored, int computed) = Mp3ProElement.Crc(segment, framing);
        return stored == computed;
    }

    private static bool RejectsHeader(in SbrFraming framing, byte[]? segment)
    {
        if (!framing.HasElement || framing.Reason == SbrNoElement.TooShort || segment is null)
        {
            return false;
        }

        (int stored, int computed) = Mp3ProElement.Crc(segment, framing);
        if (stored == computed && framing.HasHeader)
        {
            var bits = new SbrBits(segment, framing.BodyBit + 8);
            return bits.Read(2) != 0;
        }

        return false;
    }

    private void DecideWithoutElement(ref SbrRecord record)
    {
        switch (_status)
        {
            case SbrStatus.BeforeHeader:
                Off(ref record, SbrReason.BeforeHeader);
                break;
            case SbrStatus.OffAfterFailure:
                Off(ref record, SbrReason.UnderFailedTables);
                break;
            case SbrStatus.AwaitHeader:
                Lost(ref record, SbrReason.ElementType);
                break;
            default:
                Lost(ref record, SbrReason.NoElement);
                break;
        }
    }

    private static void Off(ref SbrRecord record, SbrReason reason)
    {
        record.Decision = SbrDecision.Off;
        record.Reason = reason;
    }

    private static void Lost(ref SbrRecord record, SbrReason reason, SbrFault fault = SbrFault.None)
    {
        record.Decision = SbrDecision.Lost;
        record.Reason = reason;
        record.Fault = fault;
    }

    private void ResetAfterLost(bool keepsBorder)
    {
        Array.Clear(_references[0]);
        Array.Clear(_references[1]);
        Array.Clear(_noiseReferences[0]);
        Array.Clear(_noiseReferences[1]);
        if (!keepsBorder)
        {
            _lastBorder[0] = _lastBorder[1] = 0;
            _skipBorder = true;
        }

        _skipRange[0] = _skipRange[1] = true;
    }

    private void DecideWithElement(ref SbrRecord record, in SbrFraming framing, byte[] segment)
    {
        (int storedCrc, int computed) = Mp3ProElement.Crc(segment, framing);
        bool crcHolds = storedCrc == computed;
        Tally.CrcStored++;
        Tally.Elements++;
        Tally.ElementBytes += segment.Length;
        Tally.Sizes[segment.Length] = Tally.Sizes.GetValueOrDefault(segment.Length) + 1;
        if (!crcHolds)
        {
            Tally.CrcFailed++;
            record.Flags |= SbrFlags.CrcFailed;
        }

        record.Flags |= framing.HasHeader ? SbrFlags.HasHeader : SbrFlags.None;
        var bits = new SbrBits(segment, framing.BodyBit + 8);
        SbrHeader? header = null;
        if (framing.HasHeader && !crcHolds)
        {
            // A header whose element fails its checksum is not applied, and the frames wait for the next header like those before the first one (docs/design/mp3pro.md, "A header whose checksum fails").
            _status = SbrStatus.BeforeHeader;
            _hasAccepted = false;
            Off(ref record, SbrReason.BeforeHeader);
            return;
        }

        if (framing.HasHeader)
        {
            header = Mp3ProElement.ReadHeader(ref bits, framing.IsMono);
            if (bits.Position > framing.SegmentBits)
            {
                Lost(ref record, SbrReason.ReadFailed, SbrFault.Header);
                return;
            }

            if (header.Reserved != 0)
            {
                record.Flags |= SbrFlags.ReservedBits;
            }

            if (header.Field1 != (_stored ?? _default).Field1)
            {
                Lost(ref record, SbrReason.HeaderField1);
                return;
            }

            bool changed = !_hasAccepted || !_stored!.SameTables(header);
            Mp3ProBands? tables = _tables;
            bool isNew = Headers.Count == 0 || Headers[^1].Header != header;
            if (changed)
            {
                tables = Mp3ProBands.Build(header, OutputRate, 0, out string? error);
                if (tables is not null && (_fields[0] == 1 || _fields[1] == 1))
                {
                    // The patches are built with each channel's field in force; a layout that cannot be built fails the rebuild.
                    if (Mp3ProBands.Build(header, OutputRate, 1, out error) is null)
                    {
                        tables = null;
                    }
                }

                if (tables is null)
                {
                    FirstTableError ??= error;
                    _status = SbrStatus.OffAfterFailure;
                    Lost(ref record, SbrReason.TablesNotBuilt);
                    return;
                }

                record.Flags |= SbrFlags.Rebuilt;
            }

            // A header that equals the one before brings the same tables, also where they were built again (after a header whose checksum failed).
            if (isNew)
            {
                Headers.Add((header, tables!));
            }

            _stored = header;
            _tables = tables;
            _hasAccepted = true;
            _status = SbrStatus.On;
            _storedMono = framing.IsMono;
            _hasType = true;
            Tally.Headers++;
        }

        record.Header = Headers.Count - 1;
        if (_status == SbrStatus.BeforeHeader)
        {
            LatchBeforeHeader(ref record, ref bits, framing, crcHolds);
            Off(ref record, SbrReason.BeforeHeader);
            return;
        }

        if (_status == SbrStatus.OffAfterFailure)
        {
            Off(ref record, SbrReason.UnderFailedTables);
            return;
        }

        if (_hasType && framing.IsMono != _storedMono && header is null)
        {
            _status = SbrStatus.AwaitHeader;
            Lost(ref record, SbrReason.ElementType);
            return;
        }

        if (_status == SbrStatus.AwaitHeader)
        {
            Lost(ref record, SbrReason.ElementType);
            return;
        }

        SbrHeader inForce = _stored!;
        SbrData? data = Mp3ProElement.ReadChannelData(segment, bits.Position, framing.IsMono, _tables!, inForce, out SbrFault fault);
        if (data is null)
        {
            Lost(ref record, SbrReason.ReadFailed, fault);
            return;
        }

        int end = bits.Position + data.BitsRead;
        if ((end + 7) / 8 != segment.Length)
        {
            Lost(ref record, SbrReason.ReadFailed, SbrFault.Length);
            return;
        }

        for (int c = 0; c < data.Channels.Length; c++)
        {
            int read = data.PatchFields[c];
            if (read >= 0 && (read == 1) != (_fields[c] == 1) && Mp3ProBands.Build(inForce, OutputRate, read == 1 ? 1 : 0, out string? fieldError) is null)
            {
                // A change of the 3-bit field rebuilds the channel's patches; a layout that cannot be built fails like a table rebuild.
                FirstTableError ??= fieldError;
                _status = SbrStatus.OffAfterFailure;
                Lost(ref record, SbrReason.TablesNotBuilt);
                return;
            }
        }

        record.Flags |= SbrFlags.Readable;
        if (!data.Continuity)
        {
            record.Flags |= SbrFlags.ContinuityClear;
        }

        if (data.Continuity != _storedContinuity)
        {
            record.Flags |= SbrFlags.ContinuityMismatch;
        }

        if (crcHolds)
        {
            _storedContinuity = data.Continuity;
        }

        if (framing.IsMono)
        {
            Latch(data.PseudoStereo, crcHolds);
        }

        if (!Envelopes(ref record, data, inForce))
        {
            return;
        }

        record.Figures = SbrFigures.Pack(data, inForce);
        if (data.Channels.Length == 2)
        {
            Tally.StereoElements++;
            Tally.CoupledElements += data.Coupled ? 1 : 0;
        }

        foreach (SbrChannel channel in data.Channels)
        {
            Tally.Channels++;
            Tally.FrameClasses[(int)channel.Grid.Class]++;
            Tally.EnvelopeCounts[channel.Grid.Envelopes]++;
            Tally.InverseFiltering[channel.InverseFiltering]++;
            Tally.Blocks += channel.Block.Count > 0 ? 1 : 0;
            Tally.EnvelopesTotal += channel.EnvelopeDirections.Length;
            Tally.EnvelopesTimeCoded += channel.EnvelopeDirections.Sum();
        }

        if (framing.IsMono)
        {
            Tally.PseudoOn += data.PseudoStereo ? 1 : 0;
            Tally.PseudoOff += data.PseudoStereo ? 0 : 1;
            Tally.Widths[inForce.PseudoStereoWidth] = Tally.Widths.GetValueOrDefault(inForce.PseudoStereoWidth) + 1;
        }

        if (record.Decision == SbrDecision.None)
        {
            record.Decision = SbrDecision.Decoded;
            if ((record.Flags & SbrFlags.CrcFailed) != 0)
            {
                record.Reason = SbrReason.CrcFailed;
            }
            else if ((record.Flags & SbrFlags.ContinuityMismatch) != 0)
            {
                record.Reason = SbrReason.ContinuityBit;
            }
        }
    }

    private void LatchBeforeHeader(ref SbrRecord record, ref SbrBits bits, in SbrFraming framing, bool crcHolds)
    {
        if (!framing.IsMono || !crcHolds || _latchSet)
        {
            return;
        }

        if (bits.Position + 2 <= framing.SegmentBits)
        {
            bits.Read(1);
            Latch(bits.Read(1) == 1, true);
        }
    }

    private void Latch(bool value, bool crcHolds)
    {
        if (!_latchSet && crcHolds)
        {
            _latchSet = true;
            _latchValue = value;
        }
    }

    // Border continuity, the sums of envelopes and noise floors and the range check (docs/design/mp3pro.md, "Per-frame decisions").
    private bool Envelopes(ref SbrRecord record, SbrData data, SbrHeader header)
    {
        int channels = data.Channels.Length;
        bool highAmplitude = header.AmplitudeResolution == 1;
        int step = highAmplitude ? 1 : 2;
        int limit = highAmplitude ? 35 : 70;
        bool wasSkippingBorder = _skipBorder;
        _skipBorder = false;
        var newBorder = new int[2];
        bool reBordered = false;
        var raises = new double[2];
        var leadings = new int[2];
        bool isBorderLost = false;
        SbrCapture? capture = CapturesValues ? new SbrCapture { Header = header, Tables = _tables!, IsMono = data.Channels.Length == 1, IsCoupled = data.Coupled, PseudoStereo = data.PseudoStereo, Channels = channels } : null;
        for (int c = 0; c < channels; c++)
        {
            SbrGrid grid = data.Channels[c].Grid;
            newBorder[c] = grid.Borders[grid.Envelopes] - 9;
            int expected = _lastBorder[c];
            int leading = grid.Borders[0];
            leadings[c] = leading;
            if (wasSkippingBorder || leading == expected)
            {
                continue;
            }

            record.Flags |= SbrFlags.BorderMismatch;
            if (data.Channels[c].EnvelopeDirections[0] == 1)
            {
                isBorderLost = true;
                leadings[c] = expected;
                continue;
            }

            int span = grid.Borders[1] - expected;
            if (span <= 0)
            {
                continue;
            }

            reBordered = true;
            leadings[c] = expected;
            if (!(data.Coupled && c == 1))
            {
                raises[c] = step * DetMath.Log2((double)(grid.Borders[1] - leading) / span);
            }
        }

        for (int c = 0; c < channels; c++)
        {
            bool isBalance = data.Coupled && c == 1;
            SbrChannel channel = data.Channels[c];
            double[] reference = _references[c];
            var levels = new double[channel.Grid.Envelopes][];
            bool checksRange = !_skipRange[c] || (channel.EnvelopeDirections[0] == 0 && channel.NoiseDirections[0] == 0);
            for (int e = 0; e < channel.Grid.Envelopes; e++)
            {
                int bands = channel.Grid.Resolutions[e] == 1 ? _tables!.HighBands : _tables!.LowBands;
                int[] raw = channel.Envelopes[e];
                var current = new double[bands];
                double raise = e == 0 ? raises[c] : 0;
                for (int k = 0; k < bands; k++)
                {
                    double value = (isBalance ? 2 * raw[k] : raw[k]) + raise;
                    if (channel.EnvelopeDirections[e] == 0)
                    {
                        current[k] = (k == 0 ? 0 : current[k - 1]) + value;
                    }
                    else
                    {
                        current[k] = reference[channel.Grid.Resolutions[e] == 1 ? k : 2 * k] + value;
                    }
                }

                levels[e] = current;
                if (checksRange)
                {
                    foreach (double value in current)
                    {
                        if (value < 0 || value > limit)
                        {
                            Lost(ref record, c == 1 ? SbrReason.SecondChannelFailed : SbrReason.Range);
                            record.Fault = SbrFault.None;
                            for (int other = 0; other < channels; other++)
                            {
                                SbrGrid grid = data.Channels[other].Grid;
                                record.NoiseSlots |= (uint)Math.Clamp(2 * (grid.Borders[grid.Envelopes] - leadings[other]), 0, 255) << (8 * other);
                            }

                            return false;
                        }
                    }
                }

                for (int k = 0; k < bands; k++)
                {
                    if (channel.Grid.Resolutions[e] == 1)
                    {
                        reference[k] = current[k];
                    }
                    else
                    {
                        reference[2 * k] = current[k];
                        reference[(2 * k) + 1] = current[k];
                    }
                }
            }

            int[] noise = _noiseReferences[c];
            var noiseLevels = new int[channel.Grid.NoiseEnvelopes][];
            for (int q = 0; q < channel.Grid.NoiseEnvelopes; q++)
            {
                int[] raw = channel.Noise[q];
                int sum = 0;
                noiseLevels[q] = new int[raw.Length];
                for (int k = 0; k < raw.Length; k++)
                {
                    int value = isBalance ? 2 * raw[k] : raw[k];
                    sum = channel.NoiseDirections[q] == 0 ? sum + value : noise[k] + value;
                    noise[k] = Math.Clamp(sum, 0, 35);
                    noiseLevels[q][k] = noise[k];
                }
            }

            if (capture is not null)
            {
                SbrChannelCapture cc = capture.Channel[c];
                cc.Grid = channel.Grid;
                cc.LeadingBorder = leadings[c];
                cc.IsBalance = isBalance;
                cc.Levels = levels;
                cc.Noise = noiseLevels;
                cc.InverseFiltering = channel.InverseFiltering;
                cc.Block = channel.Block;
            }

            if (_skipRange[c] && channel.EnvelopeDirections[0] == 0 && channel.NoiseDirections[0] == 0)
            {
                _skipRange[c] = false;
            }
        }

        for (int c = 0; c < channels; c++)
        {
            _lastBorder[c] = newBorder[c];
            if (data.PatchFields[c] >= 0)
            {
                _fields[c] = data.PatchFields[c] == 1 ? 1 : 0;
                UsesPatchField |= _fields[c] == 1;
            }

            if (capture is not null)
            {
                capture.Channel[c].PatchField = _fields[c];
            }
        }

        bool isFrequencyCoded = true;
        for (int c = 0; c < channels; c++)
        {
            isFrequencyCoded &= data.Channels[c].EnvelopeDirections[0] == 0 && data.Channels[c].NoiseDirections[0] == 0;
        }

        if (isFrequencyCoded)
        {
            record.Flags |= SbrFlags.FrequencyCoded;
        }

        if (capture is not null)
        {
            capture.IsValid = true;
            LastCapture = capture;
        }

        if (isBorderLost)
        {
            Lost(ref record, SbrReason.Border);
            for (int c = 0; c < channels; c++)
            {
                SbrGrid grid = data.Channels[c].Grid;
                record.NoiseSlots |= (uint)Math.Clamp(2 * (grid.Borders[grid.Envelopes] - leadings[c]), 0, 255) << (8 * c);
            }

            return false;
        }

        if (reBordered)
        {
            record.Decision = SbrDecision.ReBordered;
            record.Reason = SbrReason.Border;
        }

        return true;
    }

    // The verdicts that need the stream's end: the evidence, the flush frames and the tallies of decisions.
    // The index of the record of the frame, or -1.
    public int FindRecord(int frame)
    {
        int low = 0;
        int high = Records.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            (low, high) = Records[middle].Frame < frame ? (middle + 1, high) : (low, middle);
        }

        return low < Records.Count && Records[low].Frame == frame ? low : -1;
    }

    // Whether the stream decodes as mp3PRO: the evidence holds and the first frame's gate does not.
    public bool IsMp3Pro => HasEvidence && !IsGated;

    private void SetForeign(int i)
    {
        SbrRecord record = Records[i];
        record.Decision = SbrDecision.Off;
        record.Reason = SbrReason.OtherExtension;
        record.Fault = SbrFault.None;
        record.Flags = SbrFlags.None;
        record.Offset = -1;
        record.DataLength = 0;
        Ranges.Remove(i);
        Records.Set(i, record);
    }

    // How far a frame without an element can lie from a stretch of foreign frames and still be its own: the other extension's scan does not read the frames
    // before its first block that can stand alone, at most the longest distance of two PlusV Fat Data Blocks.
    private const int ForeignReach = 33;

    // Takes over the frames without an element next to the foreign stretches, at most ForeignReach on each side; further ones are plain missing elements.
    private void TakeForeignNeighbors()
    {
        var taken = new List<int>();
        foreach (int step in (ReadOnlySpan<int>)[1, -1])
        {
            int run = ForeignReach;
            for (int i = step > 0 ? 0 : Records.Count - 1; i >= 0 && i < Records.Count; i += step)
            {
                SbrReason reason = Records[i].Reason;
                if (reason == SbrReason.OtherExtension)
                {
                    run = 0;
                }
                else if (reason == SbrReason.NoElement && run < ForeignReach)
                {
                    taken.Add(i);
                    run++;
                }
                else
                {
                    run = ForeignReach;
                }
            }
        }

        foreach (int i in taken)
        {
            SetForeign(i);
        }
    }

    // Whether the frame's element reads with a right CRC.
    public bool IsVerified(int frame)
    {
        int low = 0;
        int high = Records.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            (low, high) = Records[middle].Frame < frame ? (middle + 1, high) : (low, middle);
        }

        return low < Records.Count && Records[low] is var record && record.Frame == frame && record.HasElement
            && (record.Flags & SbrFlags.CrcFailed) == 0 && record.Fault == SbrFault.None && record.Reason != SbrReason.ReadFailed;
    }

    // isForeign says which frames hold another extension's data: they are off and raise no finding.
    public void Finish(Func<int, bool>? isForeign = null)
    {
        IsDecided = true;
        HasEvidence = EvidenceCount >= EvidenceNeeded;
        for (int i = 0; isForeign is not null && i < Records.Count; i++)
        {
            SbrRecord record = Records[i];
            if (isForeign(record.Frame))
            {
                SetForeign(i);
            }
        }

        if (isForeign is not null)
        {
            TakeForeignNeighbors();
        }

        int last = -1;
        for (int i = Records.Count - 1; i >= 0 && last < 0; i--)
        {
            SbrRecord record = Records[i];
            if ((record.Flags & SbrFlags.Readable) != 0)
            {
                last = i;
            }
        }

        for (int i = Math.Max(last + 1, Records.Count - FlushWindow); i < Records.Count; i++)
        {
            SbrRecord record = Records[i];
            if (record.Reason is SbrReason.NoElement or SbrReason.ContinuityBit)
            {
                record.Decision = SbrDecision.Off;
                record.Reason = SbrReason.FlushFrame;
                Records.Set(i, record);
                Tally.FlushFrames++;
            }
        }

        for (int i = 0; i < Records.Count; i++)
        {
            SbrRecord record = Records[i];
            record.FindingReason = record.Reason;
            if (record.Reason == SbrReason.ReadFailed)
            {
                Tally.Unread++;
            }

            if (IsGated)
            {
                record.Decision = SbrDecision.Off;
                record.Reason = SbrReason.FirstFrameGate;
            }

            Records.Set(i, record);
            Tally.Decisions[(int)record.Decision]++;
            Tally.Reasons[(int)record.Reason]++;
        }
    }
}
