using System.Buffers.Binary;
using Encspect.Core;

namespace Encspect.Formats.Dts;

// The core's Rev2 auxiliary data chunk (5.8.3): DWORD aligned in the frame, verified by its CRC-16, with dynamic range values that replace the core's RANGE and a
// dialogue normalization. It is looked for backward from the end of the core's audio data (before a core extension), which 5.8.3.1 allows.
internal sealed partial class UnitSyntax
{
    private const uint Rev2AuxSync = 0x7004C070;

    // The byte the chunk starts at: the last aligned sync word whose size (3 to 128 bytes) fits before dataEnd and whose CRC-16 holds (the check 5.8.3.1 makes part of the
    // detection), else the last that only fits where it lies after the subframes, read to their end, and so is a damaged chunk rather than audio data; 0 where there is none.
    private int FindRev2Aux(int headerEnd, int dataEnd)
    {
        int first = (((headerEnd + 7) / 8) + 3) & ~3;
        int end = dataEnd / 8;
        if (end - first < 7)
        {
            return 0;
        }

        ReadOnlySpan<byte> bytes = _view.Peek(0, end);
        int failing = 0;
        for (int at = (end - 7) & ~3; at >= first; at -= 4)
        {
            if (BinaryPrimitives.ReadUInt32BigEndian(bytes[at..]) != Rev2AuxSync)
            {
                continue;
            }

            int size = (bytes[at + 4] >> 1) + 1;
            if (size < 3 || at + 4 + size > end)
            {
                continue;
            }

            if (Crc16.Compute(bytes.Slice(at + 4, size)) == 0)
            {
                return at;
            }

            failing = failing == 0 ? at : failing;
        }

        return failing > 0 && IsAfterSubframes(failing, headerEnd, dataEnd) ? failing : 0;
    }

    // The walk the entropy pass makes later, run here only for a candidate that fails its CRC-16.
    private bool IsAfterSubframes(int at, int headerEnd, int dataEnd)
    {
        if (Facts.Audio is not { } audio || _view.CoreArray() is not { } data)
        {
            return false;
        }

        SubframeWalk walk = new SubframeWalker().Walk(data, headerEnd, dataEnd, audio, default, audio.Channels, CancellationToken.None);
        return walk.EndBit > 0 && at * 8 >= walk.EndBit;
    }

    // 5.8.3.2 Table 5-33.
    private void ReadRev2Aux(CoreHeader header, Node? coreData, int dataEnd)
    {
        int at = _layout.Rev2Aux;
        int outer = _limit;
        int position = _pos;
        int depth = _tree?.Depth ?? 0;
        _pos = at * 8;
        _tree?.Open("Rev2 Auxiliary Data Chunk", _pos, Explain.Rev2Aux, Topics.DynamicRange);
        int end = dataEnd;
        int size = 0;
        try
        {
            Hex("Sync Word", 32, Explain.Rev2Sync, Topics.DynamicRange);
            int start = _pos;
            size = (int)Read(7) + 1;
            _tree?.Field("Chunk Size", start, _pos, NodeValue.Integer(size, "bytes"), Explain.Rev2Size, Topics.DynamicRange);
            end = (at + 4 + size) * 8;
            int crcBit = end - 16;
            int verdict = CrcVerdict(at + 4, size);
            _limit = crcBit;
            bool isValid = verdict == 1;
            try
            {
                ReadRev2Fields(header, size, isValid);
            }
            catch (EndOfStreamException)
            {
                ReportGroup(Issue.Rev2Overrun, "Rev2 Auxiliary Data Chunk", at * 8, end, $"the Rev2 auxiliary data chunk's fields run past its {Counts.Number(size)} bytes");
                if (isValid)
                {
                    Facts.Rev2DrcLowest = SubframeWalk.NoRange;
                }
            }

            _tree?.CloseTo(depth + 1, Here);
            if (_pos < crcBit)
            {
                Skip("Reserved", crcBit - _pos, Explain.Rev2Reserved);
            }

            _pos = crcBit;
            _limit = end;
            Crc("Chunk CRC", Explain.Rev2Crc, verdict, "not checked: the data ends first");
            if (!isValid)
            {
                Report(Issue.CrcMismatch, "Chunk CRC", crcBit, end, "The Rev2 auxiliary data chunk's CRC-16 (5.8.3) fails, so its dynamic range values are not used");
            }
        }
        catch (EndOfStreamException)
        {
        }

        _tree?.CloseInto(coreData, end, NodeValue.Integer(size + 4, "bytes"));
        _limit = outer;
        _pos = position;
    }

    // The fields between the chunk's size and its CRC-16.
    private void ReadRev2Fields(CoreHeader header, int size, bool isValid)
    {
        if (Flag("HasEsMetadata", Explain.Rev2EsFlag, Topics.CoreExtensions))
        {
            Num("ES Downmix Scale Index", 8, Explain.Rev2EsScale, Topics.CoreExtensions);
        }

        // The broadcast flag is there only in a chunk of more than 4 bytes.
        if (size <= 4 || !Flag("HasBroadcastMetadata", Explain.Rev2Broadcast, Topics.DynamicRange))
        {
            return;
        }

        bool drc = Flag("HasDynamicRange", Explain.Rev2DrcFlag, Topics.DynamicRange);
        bool dialnorm = Flag("HasDialogueNormalization", Explain.Rev2DialnormFlag, Topics.DialogueNormalization);
        int version = 0;
        if (drc)
        {
            version = Num("Dynamic Range Version", 4, Explain.Rev2Version, Topics.DynamicRange);
            if (isValid)
            {
                Facts.HasRev2Drc = true;
            }
        }

        _pos = Aligned(_pos);
        if (drc && version != 1)
        {
            return;
        }

        if (drc)
        {
            // Table 5-34: one value for each subsubframe of 256 samples.
            int lowest = SubframeWalk.NoRange;
            for (int i = 0; i < header.Samples / 256; i++)
            {
                lowest = Math.Min(lowest, Num($"Dynamic Range Code {i + 1}", 8, Explain.Rev2DrcCode, v => NodeValue.Decimal(-32 + ((v + 1) * 0.25), 2, "dB", showsSign: true), Topics.DynamicRange) - 127);
            }

            if (isValid)
            {
                Facts.Rev2DrcLowest = lowest;
            }
        }

        if (dialnorm)
        {
            int gain = -Num("Dialogue Normalization", 5, Explain.Rev2Dialnorm, v => NodeValue.Integer(-v, "dB"), Topics.DialogueNormalization);
            if (isValid)
            {
                Facts.Rev2DialogNormalization = gain;
            }
        }
    }
}
