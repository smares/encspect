using Encspect.Core;

namespace Encspect.Formats.Aac;

// The MPEG Surround data of ER AAC ELD: ldsac_extension_data (ISO/IEC 14496-3 Table 4.66), the extension payload of type EXT_LDSAC_DATA after the SBR data, with the ancillary type, two flags that say
// whether a segment starts and ends a frame, and the bytes of the frame (LDSpatialFrame, ISO/IEC 23003-2 Annex B), which UsacMps.Read reads in its low-delay mode.
internal sealed partial class BlockReader
{
    private bool _blockHasLdMpsPayload;
    private int _blockLdMpsFrames;

    private void LdMpsPayload(ref AacBits bits, Node? n, int end)
    {
        int at = bits.Original;
        int ancType = (int)bits.Read(2);
        Field(n, "Ancillary Type", at, at + 2, ancType switch { 0 => "0 (frame)", 1 => "1 (header and frame)", _ => $"{ancType} (reserved)" }, Explain.LdMpsAncType);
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
                // Table 4.66 lets a frame be split over payloads, and ancType 1 puts a header whose layout Encspect has no source for before the frame.
                if (ancType != 0 || !start || !stop)
                {
                    Soft("aac.ld-mps-data-not-read", ancType != 0 ? "MPEG Surround data with a header in its frame (ancType 1) or a reserved ancillary type, which is not read" : "a segment of a split MPEG Surround frame, which is not read",
                        dataStart, dataStart + length, "Extension Type", Severity.Info);
                }
                else
                {
                    ReadLdMpsFrame(ref bits, dataStart, dataStart + length);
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

    private void ReadLdMpsFrame(ref AacBits bits, int start, int end)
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
            problem = UsacMps.Read(ref frame, mps, false, figures, record) is { } error ? $"MPEG Surround data with {error}" : null;
        }
        catch (BlockOverrun)
        {
            problem = "MPEG Surround data that runs past its payload";
        }

        if (problem is not null)
        {
            Soft("aac.ld-mps-data-invalid", problem, start, end, "Extension Type");
            return;
        }

        _blockLdMpsFrames++;
        if (_tally is not null)
        {
            _tally.LdMpsFrame(figures, record[MpsRecord.Independent] != 0);
            _recorder?.LdMpsFrame(figures, record[MpsRecord.Independent] != 0);
        }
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
