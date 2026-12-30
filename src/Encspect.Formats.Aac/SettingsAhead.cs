namespace Encspect.Formats.Aac;

// The look-ahead of DecodeFeed after a loss, to the next statement of the settings that only some units state: SBR's header (ISO/IEC 14496-3 4.4.2.8) and, in xHE-AAC, the
// UsacConfig of an audio pre-roll element (ISO/IEC 23003-3). The units wait here until a statement says whether the settings are still those in force before the loss.
internal sealed class SettingsAhead
{
    // The most units that wait, about twice what the longest repeat period seen in the test files takes, and the most values they hold (8 MB).
    internal const int MaxUnits = 128;
    internal const int MaxValues = 1 << 21;

    // The fields of an SBR header in a payload's slot.
    private const int HeaderLength = SbrRecord.SmoothingMode + 1 - SbrRecord.AmpRes;

    // The header of each SBR element (by the slot of its first channel stream) as the last unit that stated it did.
    private readonly Dictionary<int, int[]> _headers = [];
    private readonly List<DecodeFeed.Held> _units = [];
    private int _values;
    private bool _isUsac;

    public bool IsWaiting { get; private set; }

    public bool IsFull => _units.Count >= MaxUnits || _values >= MaxValues;

    // A unit was lost before the next one: what states the settings next is compared, where there is something that a lost unit could have changed.
    public void Lose(DecodeConfig config)
    {
        _isUsac = config.Usac is not null;
        IsWaiting |= _isUsac || (config.IsSbrSignaled && _headers.Count > 0);
    }

    public void Hold(DecodeFeed.Held unit)
    {
        _units.Add(unit);
        _values += unit.Record?.Length ?? 0;
    }

    // The units that waited, in their order; nothing waits after it.
    public DecodeFeed.Held[] Take()
    {
        DecodeFeed.Held[] units = [.. _units];
        _units.Clear();
        _values = 0;
        IsWaiting = false;
        return units;
    }

    // Whether the unit states the settings, and then whether they differ from those in force; null where it states none.
    public bool? Ask(ReadOnlySpan<int> record)
    {
        if (record.IsEmpty)
        {
            return null;
        }

        if (_isUsac)
        {
            int rebuild = record[BlockRecord.Slots] > 0 ? record[BlockRecord.UsacRebuild] : 0;
            return (rebuild & BlockRecord.UsacStatesConfig) != 0 ? (rebuild & BlockRecord.UsacRebuilds) != 0 : null;
        }

        bool? differs = null;
        for (int s = 0; s < record[BlockRecord.SbrSlots]; s++)
        {
            ReadOnlySpan<int> slot = Slot(record, s);
            if (slot[SbrRecord.HasHeader] != 0 && slot[SbrRecord.Valid] == 1 && _headers.TryGetValue(slot[SbrRecord.ChannelSlot], out int[]? header))
            {
                differs = differs is true || !slot.Slice(SbrRecord.AmpRes, HeaderLength).SequenceEqual(header);
            }
        }

        return differs;
    }

    // Keeps the headers that a unit which is handed over states.
    public void Note(DecodeConfig config, ReadOnlySpan<int> record)
    {
        if (record.IsEmpty || !config.IsSbrSignaled || config.Usac is not null)
        {
            return;
        }

        for (int s = 0; s < record[BlockRecord.SbrSlots]; s++)
        {
            ReadOnlySpan<int> slot = Slot(record, s);
            if (slot[SbrRecord.HasHeader] == 0 || slot[SbrRecord.Valid] != 1)
            {
                continue;
            }

            if (!_headers.TryGetValue(slot[SbrRecord.ChannelSlot], out int[]? header))
            {
                _headers[slot[SbrRecord.ChannelSlot]] = header = new int[HeaderLength];
            }

            slot.Slice(SbrRecord.AmpRes, HeaderLength).CopyTo(header);
        }
    }

    // The slot of the block's SBR payload s, which follow those of the channel streams.
    private static ReadOnlySpan<int> Slot(ReadOnlySpan<int> record, int s) =>
        record.Slice((Math.Max(1, record[BlockRecord.Slots]) + s) * BlockRecord.Stride, BlockRecord.Stride);
}
