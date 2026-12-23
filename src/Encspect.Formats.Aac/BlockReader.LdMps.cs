using Encspect.Core;

namespace Encspect.Formats.Aac;

// The MPEG Surround data of ER AAC ELD: ldsac_extension_data (ISO/IEC 14496-3 Table 4.66), the extension payload of type EXT_LDSAC_DATA after the SBR data, with the ancillary type, two flags that say
// whether a segment starts and ends a frame, and the bytes of an LDSacDataFrame (ISO/IEC 23003-2 Table B.18): where ancType is 1 a header with the configuration, then LDSpatialFrame (Table B.2),
// which UsacMps.Read reads in its low-delay mode.
internal sealed partial class BlockReader
{
    private bool _blockHasLdMpsPayload;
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
        if (bits.IsSkeleton)
        {
            length = Cut(ref bits, CutKind.Payload);
        }
        else
        {
            if (_setup.HasReadableLdMps)
            {
                // A frame may be split over several payloads (ISO/IEC 23003-2 8.2.3), which would need the reader to keep bytes across access units; no file is known that does.
                if (ancType > 1 || !start || !stop)
                {
                    Soft("aac.ld-mps-data-not-read", ancType > 1 ? "MPEG Surround data with an undefined ancillary type, which is not read" : "a segment of a split MPEG Surround frame, which is not read",
                        dataStart, dataStart + length, "MPEG Surround Data", Severity.Info);
                }
                else
                {
                    ReadLdMpsFrame(ref bits, dataStart, dataStart + length, hasHeader: ancType == 1);
                }
            }

            _cuts.Add(new BlockCut(CutKind.Payload, dataStart, length, -1));
            bits.MoveTo(dataStart + length);
        }

        if (n is not null && length > 0)
        {
            n.Add(_where.Bits("MPEG Surround Data", dataStart, dataStart + length, NodeValue.Integer(length, "bits"), Explain.LdMpsData, Topics.Mps212));
        }
    }

    private void ReadLdMpsFrame(ref AacBits bits, int start, int end, bool hasHeader)
    {
        LdMpsConfig config = _setup.LdMps!;
        var mps = new UsacMps.Config(config.ParameterBands, 0, false, false, config.TemporalShaping, config.TimeSlots, IsLowDelay: true, config.HasArbitraryDownmix);
        Span<int> figures = stackalloc int[UsacMps.Figures];
        int[] record = _scratchMps ??= new int[MpsRecord.End];
        record.AsSpan().Clear();
        string? problem;
        try
        {
            AacBits frame = bits.Window(start, end);
            problem = hasHeader && ReadLdMpsHeader(ref frame, config, start, end) is { } header
                ? header
                : UsacMps.Read(ref frame, mps, false, figures, record) is { } error ? $"MPEG Surround data with {error}" : null;
        }
        catch (BlockOverrun)
        {
            problem = "MPEG Surround data that runs past its payload";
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

        _blockLdMpsFrames++;
        if (_tally is not null)
        {
            _tally.LdMpsFrame(figures, record[MpsRecord.Independent] != 0);
            _recorder?.LdMpsFrame(figures, record[MpsRecord.Independent] != 0);
        }
    }

    // The header before the frame where ancType is 1 (ISO/IEC 23003-2 Table B.18): a flag for the time alignment, the length in bytes of the configuration and its fill bits, then the time
    // alignment. The configuration must be the one of ELDSpecificConfig (8.2.3), which the frame is read with.
    private string? ReadLdMpsHeader(ref AacBits bits, LdMpsConfig config, int start, int end)
    {
        bool aligned = bits.ReadBit();
        int length = (int)bits.Read(7);
        if (length == 127)
        {
            length += (int)bits.Read(16);
        }

        int at = bits.Original;
        LdMpsConfig header = LdMpsConfig.Read(ref bits);
        if (bits.Original > at + (length * 8L))
        {
            return "MPEG Surround data whose header is longer than it states";
        }

        bits.MoveTo(at + (length * 8));
        if (aligned)
        {
            bits.Skip(16);
        }

        if (header != config)
        {
            Soft("aac.ld-mps-header-differs", "an MPEG Surround header whose configuration differs from the one of the ELDSpecificConfig", start, end, "MPEG Surround Data");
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
