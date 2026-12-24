using Encspect.Core;

namespace Encspect.Formats.Aac;

// The MPEG Surround data of ER AAC ELD: ldsac_extension_data (ISO/IEC 14496-3 Table 4.66), the extension payload of type EXT_LDSAC_DATA after the SBR data, with the ancillary type, two flags that say
// whether a segment starts and ends a frame, and the bytes of an LDSacDataFrame (ISO/IEC 23003-2 Table B.18): where ancType is 1 a header with the configuration, then LDSpatialFrame (Table B.2),
// which UsacMps.Read reads in its low-delay mode.
internal sealed partial class BlockReader
{
    private bool _blockHasLdMpsPayload;
    private int[]? _scratchGains;
    private List<(string Name, int At, int End, NodeValue Value, string Description)>? _ldMpsFields;
    private int _blockLdMpsFrames;

    private void LdMpsPayload(ref AacBits bits, Node? n, int end)
    {
        int at = bits.Original;
        int ancType = (int)bits.Read(2);
        Field(n, "Ancillary Type", at, at + 2, ancType switch { 0 => "0 (frame)", 1 => "1 (header and frame)", _ => $"{ancType} (undefined)" }, Explain.LdMpsAncType);
        at = bits.Original;
        bool start = bits.ReadBit();
        Field(n, "IsStart", at, at + 1, NodeValue.Boolean(start), Explain.LdMpsAncStart);
        at = bits.Original;
        bool stop = bits.ReadBit();
        Field(n, "IsStop", at, at + 1, NodeValue.Boolean(stop), Explain.LdMpsAncStop);

        _blockHasLdMpsPayload = true;
        int dataStart = bits.Original;
        int length = Math.Max(0, end - dataStart);
        List<(string Name, int At, int End, NodeValue Value, string Description)> fields = _ldMpsFields ??= [];
        fields.Clear();
        // The unit's skeleton leaves out the frame, or the whole data where it was not read, and keeps the header and the bits after the frame, which have nodes.
        if (bits.IsSkeleton)
        {
            bool hasHeader = ancType == 1 && !bits.NextCutIs(CutKind.Payload, length);
            if (hasHeader)
            {
                _ = ReadLdMpsHeader(ref bits, fields, out _, out _);
            }

            _ = Cut(ref bits, CutKind.Payload);
            AddBitsAfterFrame(fields, bits, dataStart + length);
            bits.MoveTo(dataStart + length);
        }
        else
        {
            int frameStart = dataStart;
            int frameEnd = dataStart + length;

            // A payload with no data carries no frame (ISO/IEC 23003-2 8.2.3), whatever its flags say.
            if (_setup.HasReadableLdMps && length > 0)
            {
                // A frame may be split over several payloads (ISO/IEC 23003-2 8.2.3), which would need the reader to keep bytes across access units; no file is known that does.
                if (ancType > 1 || !start || !stop)
                {
                    Soft("aac.ld-mps-data-not-read", ancType > 1 ? "MPEG Surround data with an undefined ancillary type, which is not read" : "a segment of a split MPEG Surround frame, which is not read",
                        dataStart, dataStart + length, "MPEG Surround Data", Severity.Info);
                }
                else
                {
                    ReadLdMpsFrame(ref bits, dataStart, dataStart + length, hasHeader: ancType == 1, fields, out frameStart, out frameEnd);
                }
            }

            _cuts.Add(new BlockCut(CutKind.Payload, frameStart, frameEnd - frameStart, -1));
            bits.MoveTo(dataStart + length);
        }

        if (n is not null)
        {
            n.Add(_where.Bits("MPEG Surround Data", dataStart, dataStart + length, NodeValue.Integer(length, "bits"), Explain.LdMpsData, Topics.Mps212));
            foreach ((string name, int fieldAt, int fieldEnd, NodeValue value, string description) in fields)
            {
                Field(n, name, fieldAt, fieldEnd, value, description);
            }
        }
    }

    // frameStart and frameEnd are the bits of the frame: after a header that was read, and up to where the frame ends, or the data's end where it was not read.
    private void ReadLdMpsFrame(ref AacBits bits, int start, int end, bool hasHeader, List<(string Name, int At, int End, NodeValue Value, string Description)> fields, out int frameStart, out int frameEnd)
    {
        LdMpsConfig config = _setup.LdMps!;
        var mps = new UsacMps.Config(config.ParameterBands, 0, false, false, config.TemporalShaping, config.TimeSlots, IsLowDelay: true, config.HasArbitraryDownmix);
        Span<int> figures = stackalloc int[UsacMps.Figures];
        int[] record = _scratchMps ??= new int[MpsRecord.End];
        record.AsSpan().Clear();
        string? problem = null;
        bool differs = false;
        int alignment = 0;
        frameStart = start;
        frameEnd = end;
        try
        {
            AacBits frame = bits.Window(start, end);
            if (hasHeader)
            {
                problem = ReadLdMpsHeader(ref frame, fields, out LdMpsConfig header, out alignment);
                differs = problem is null && header != config;
                frameStart = problem is null ? frame.Original : start;
            }

            if (problem is null && UsacMps.Read(ref frame, mps, false, figures, record, _scratchGains ??= new int[MpsRecord.End]) is { } error)
            {
                problem = $"MPEG Surround data with {error}";
            }

            if (problem is null)
            {
                frameEnd = frame.Original;
                AddBitsAfterFrame(fields, frame, end);
            }
        }
        catch (BlockOverrun)
        {
            problem = "MPEG Surround data that runs past its payload";
        }

        if (differs)
        {
            Soft("aac.ld-mps-header-differs", "an MPEG Surround header whose configuration differs from the one of the ELDSpecificConfig", start, end, "MPEG Surround Data");
        }

        if (problem is not null)
        {
            Soft("aac.ld-mps-data-invalid", problem, start, end, "MPEG Surround Data");
            return;
        }

        if (figures[UsacMps.FigureSmoothingMissing] != 0)
        {
            Soft("aac.ld-mps-smoothing-missing", "MPEG Surround data that ends before its smoothing data, read as not smoothed", start, end, "MPEG Surround Data", Severity.Info);
        }

        StoreLdMpsFrame(record, alignment);
        _blockLdMpsFrames++;
        if (_tally is not null)
        {
            _tally.LdMpsFrame(figures, record[MpsRecord.Independent] != 0);
            _recorder?.LdMpsFrame(figures, record[MpsRecord.Independent] != 0);
        }
    }

    // For the decoder: the frame goes to the store, beside the block's one channel. A unit without a stored frame is one whose upmix data is missing or broken.
    private void StoreLdMpsFrame(int[] record, int alignment)
    {
        if (_store is not { Slots: > 0 })
        {
            return;
        }

        Span<int> stored = _store.BeginMps(_store.At(0)[BlockRecord.Tag]);
        if (!stored.IsEmpty)
        {
            record.AsSpan(MpsRecord.ChannelSlot, MpsRecord.End - MpsRecord.ChannelSlot).CopyTo(stored[MpsRecord.ChannelSlot..]);
            stored[MpsRecord.Valid] = 1;
            stored[MpsRecord.TimeAlignment] = alignment;
        }
    }

    // The bits of the payload after the frame, where frame stands, for which ISO/IEC 23003-2 Table B.18 has no field: shown where there is a whole byte or a bit that is set, not the padding of
    // the last byte.
    private static void AddBitsAfterFrame(List<(string Name, int At, int End, NodeValue Value, string Description)> fields, AacBits frame, int end)
    {
        int from = frame.Original;
        int left = end - from;
        bool isZero = true;
        while (isZero && frame.Original < end)
        {
            isZero = frame.Read(Math.Min(32, end - frame.Original)) == 0;
        }

        if (left >= 8 || !isZero)
        {
            fields.Add(("Bits After Frame", from, end, NodeValue.Integer(left, "bits"), Explain.LdMpsBitsAfterFrame));
        }
    }

    // The header before the frame where ancType is 1 (ISO/IEC 23003-2 Table B.18): a flag for the time alignment, the length in bytes of the configuration and its fill bits, then the time
    // alignment. The configuration must be the one of ELDSpecificConfig (8.2.3), which the frame is read with.
    private static string? ReadLdMpsHeader(ref AacBits bits, List<(string Name, int At, int End, NodeValue Value, string Description)> fields, out LdMpsConfig header, out int alignment)
    {
        header = null!;
        alignment = 0;
        int flagAt = bits.Original;
        bool aligned = bits.ReadBit();
        fields.Add(("HasTimeAlignment", flagAt, bits.Original, NodeValue.Boolean(aligned), Explain.LdMpsTimeAlignFlag));
        int lengthAt = bits.Original;
        int length = (int)bits.Read(7);
        if (length == 127)
        {
            length += (int)bits.Read(16);
        }

        fields.Add(("Header Length", lengthAt, bits.Original, NodeValue.Integer(length, "bytes"), Explain.LdMpsHeaderLength));

        int at = bits.Original;
        header = LdMpsConfig.Read(ref bits);
        if (bits.Original > at + (length * 8L))
        {
            return "MPEG Surround data whose header is longer than it states";
        }

        fields.Add(("Header Configuration", at, at + (length * 8), NodeValue.Integer(length, "bytes"), Explain.LdMpsHeaderConfiguration));
        bits.MoveTo(at + (length * 8));
        if (aligned)
        {
            int alignAt = bits.Original;
            alignment = (short)bits.Read(16);
            fields.Add(("Time Alignment", alignAt, bits.Original, NodeValue.Integer(alignment), Explain.LdMpsTimeAlignment));
        }

        return null;
    }

    // Counts the block's MPEG Surround data once, at its end.
    private void EndLdMpsBlock()
    {
        if (_tally is null || _setup.LdMps is null && !_blockHasLdMpsPayload)
        {
            return;
        }

        _tally.LdMpsPayloadBlocks += _blockHasLdMpsPayload ? 1 : 0;
        if (_blockLdMpsFrames > 0)
        {
            _tally.LdMpsBlocks++;
            _recorder?.Pair(CodingCategories.LdMps212);
        }
    }
}
