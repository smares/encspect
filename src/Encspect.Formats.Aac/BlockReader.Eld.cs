using Encspect.Core;

namespace Encspect.Formats.Aac;

// The low delay SBR data of ER AAC ELD (ISO/IEC 14496-3 4.4.2.3, Tables 4.85 and 4.86): after the channel elements, one low_delay_sbr_data for each single channel and channel pair element, with an
// optional CRC, an optional sbr_header and the data of the standard SBR syntax with sbr_ld_grid for the time/frequency grid. The data has no length: it ends where its syntax does.
internal sealed partial class BlockReader
{
    // The slot of each non-LFE element's first channel stream, in the order of the elements.
    private readonly int[] _eldSlots = new int[8];

    private int _eldElements;

    // Where the SBR data TallySbr read ended, in the block's own bits.
    private int _sbrConsumedEnd;

    // The patches a header read in the tally pass needs, where they are more than the standard allows; 0 otherwise.
    private int _sbrPatchesOverLimit;

    private void ErLowDelaySbr(ref AacBits bits, Node? root)
    {
        int index = 0;
        foreach (int id in _setup.ErElements)
        {
            if (id == 3)
            {
                continue;
            }

            LowDelaySbrData(ref bits, root, id, index++);
        }
    }

    // The end of low_delay_sbr_data that starts at dataStart in a read without the tally: where the SBR syntax ends, or the block's end where the data cannot be read.
    private int ReadLowDelaySbrEnd(ref AacBits bits, int key, SbrHeader? header, int id, int dataStart, int blockEnd)
    {
        if (header is not null)
        {
            (SbrBands? bands, string? error) = Sbr.Derive(header, _setup.SbrSampleRate);
            _sbr[key] = header with { Bands = bands, BandError = error };
        }

        if (!_sbr.TryGetValue(key, out SbrHeader? current) || current.Bands is null)
        {
            return blockEnd;
        }

        try
        {
            AacBits sub = bits.Window(dataStart, blockEnd);
            if (!_psState.TryGetValue(key, out int[]? psState))
            {
                psState = new int[PsStateValues];
                _psState[key] = psState;
            }

            // Where ps_data runs past its extension's size, the end of the data depends on the parametric stereo header's modes.
            (_, string? error, _) = Sbr.ReadData(ref sub, current, id == 1, default, psState);
            return error is null ? sub.Original : blockEnd;
        }
        catch (BlockOverrun)
        {
            return blockEnd;
        }
    }

    private void LowDelaySbrData(ref AacBits bits, Node? parent, int id, int index)
    {
        Node? n = Scratch();
        int start = bits.Original;
        int blockEnd = bits.OriginalEnd;
        uint stored = 0;
        int crcAt = -1;
        if (_setup.HasLowDelaySbrCrc)
        {
            crcAt = bits.Original;
            stored = bits.Read(10);
            Field(n, "SBR CRC", crcAt, crcAt + 10, NodeValue.Hex(stored, 3), Explain.SbrCrc);
        }

        int flag = bits.Original;
        bool hasHeader = bits.ReadBit();
        Field(n, "HasSbrHeader", flag, flag + 1, NodeValue.Boolean(hasHeader), Explain.HasSbrHeader, Topics.Sbr);
        int key = (id << 4) | index;
        SbrHeader? header = null;
        if (hasHeader)
        {
            header = ReadSbrHeader(ref bits, n) with { TimeSlots = _setup.LowDelaySbrTimeSlots };
        }

        if (!_sbr.ContainsKey(key) && index < _setup.LowDelaySbrHeaders.Count)
        {
            SbrHeader initial = _setup.LowDelaySbrHeaders[index] with { TimeSlots = _setup.LowDelaySbrTimeSlots };
            (SbrBands? bands, string? error) = Sbr.Derive(initial, _setup.SbrSampleRate);
            _sbr[key] = initial with { Bands = bands, BandError = error };
        }

        int dataStart = bits.Original;
        int length;
        int psAt = -1;
        _lastChannelElement = id;
        _lastChannelTag = 0;
        int slot = _eldSlots[Math.Min(index, _eldSlots.Length - 1)];
        _ics[0].Slot = slot;
        if (bits.IsSkeleton)
        {
            (_, length, _) = bits.TakeCut();
        }
        else
        {
            if (dataStart >= blockEnd)
            {
                // The block ends with the flag or the header and leaves no room for sbr_data.
                throw new BlockOverrun();
            }

            _sbrConsumedEnd = blockEnd;
            if (_tally is not null)
            {
                psAt = TallySbr(ref bits, key, header, start, dataStart, blockEnd, n);
            }
            else
            {
                // Nodes of a block read without the tally (a broken block's): the data's end is found by reading it, as the tally pass does, so the elements after it keep their place.
                _sbrConsumedEnd = ReadLowDelaySbrEnd(ref bits, key, header, id, dataStart, blockEnd);
            }

            // The data's end is where its syntax ends; where it could not be read, the rest of the block belongs to it.
            length = Math.Max(0, Math.Min(_sbrConsumedEnd, blockEnd) - dataStart);
            ReportSbrPatches(dataStart, dataStart + length);
            _cuts.Add(new BlockCut(CutKind.Sbr, dataStart, length, -1));
            if (crcAt >= 0 && _tally is not null && dataStart + length <= bits.OriginalEnd)
            {
                bool isEqual = Crc10.Of(bits.Window(crcAt + 10, dataStart + length)) == stored;
                _tally.SbrCrcChecked++;
                if (!isEqual)
                {
                    _tally.SbrCrcFailed++;
                    _hasSbrCrcFailure = true;
                    Soft("aac.sbr-crc-mismatch", "an SBR payload whose CRC differs from the one computed over its data (4.5.2.8.1)", crcAt, crcAt + 10, "SBR CRC");
                }
            }
        }

        _hasSbr = true;
        if (n is not null && length > 0)
        {
            n.Add(_where.Bits("SBR Data", dataStart, dataStart + length, NodeValue.Integer(length, "bits"), Explain.SbrData, Topics.Sbr));
        }

        bits.MoveTo(dataStart + length);
        if (parent is not null)
        {
            Close(parent, n!, "Low Delay SBR Data", start, bits.Original, AacTables.ElementDescription(id), Explain.LowDelaySbrData, Topics.LowDelaySbr);
        }
    }
}
