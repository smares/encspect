using Encspect.Core;

namespace Encspect.Formats.Aac;

// What a unit read as: to its end with no finding, with bytes left behind it, with a finding, not at all, or not without the unit before it.
internal enum UnitReading
{
    Whole,
    Trailing,
    Flawed,
    Broken,
    WithoutContext,
}

// The look-ahead of DecodeFeed after a loss, to the next statement of the settings that only some units state: SBR's header (ISO/IEC 14496-3 4.4.2.8) and, in xHE-AAC, the
// UsacConfig of an audio pre-roll element (ISO/IEC 23003-3). The units wait here until a statement says whether the settings are still those in force before the loss.
internal sealed class SettingsAhead
{
    // The most units that wait: files state an xHE-AAC UsacConfig every 10 s (the ezcd-fdk and ezcd-iis test files every 214 units), which is 469 units at 48 kHz and 1,024 samples
    // a unit. And the most bytes their values hold, packed (RecordPacking): a unit of stereo takes some KB and one of 7.1 some more, so the units reach their number first.
    internal const int MaxUnits = 512;
    internal const int MaxBytes = 16 << 20;

    // In xHE-AAC, what the units show while a statement is waited for (docs/design/measured-bound.md): two that do not read, within this many units of each other, raise the doubt
    // that the configuration in force is not the stream's, and this many in a row that read to their end take it back. Under a wrong configuration a unit that reads leaves bytes
    // behind it nearly always; damaged units under the right one are followed by units that read to their end.
    private const int BrokenUnitDistance = 24;
    private const int WholeUnitsToTrust = 4;

    // And, in a stream whose units before any loss left no bytes behind them, so many that do since the last that read to their end in a row raise the doubt too.
    private const int TrailingUnitsToDoubt = 5;

    // The fields of an SBR header in a payload's slot.
    private const int HeaderLength = SbrRecord.SmoothingMode + 1 - SbrRecord.AmpRes;

    // The header of each SBR element (by the slot of its first channel stream) as the last unit that stated it did.
    private readonly Dictionary<int, int[]> _headers = [];

    // The elements whose header has been stated again, unchanged, since the last loss.
    private readonly HashSet<int> _restated = [];
    private readonly List<DecodeFeed.Held> _units = [];
    private readonly List<byte[]?> _records = [];
    private int _bytes;
    private bool _isUsac;

    // Units seen since the wait began, the last of them that did not read, and how many in a row have read to their end since one did not.
    private int _seen;
    private int? _broken;
    private int _whole;
    private int _trailing;
    private bool _hasTrailing;

    // Whether the units that wait are in doubt by what they read as.
    public bool IsDoubted { get; private set; }

    public bool IsWaiting { get; private set; }

    public bool IsFull => _units.Count >= MaxUnits || _bytes >= MaxBytes;

    // A unit was lost before the next one: what states the settings next is compared, where there is something that a lost unit could have changed. record: that next unit's
    // values, whose header in force, where the unit states none, is the one from before the loss; it is all there is where no unit was handed over yet.
    public void Lose(DecodeConfig config, ReadOnlySpan<int> record)
    {
        _isUsac = config.Usac is not null;
        if (!IsWaiting)
        {
            // While units wait, the header compared with stays: what a unit after a later loss holds may be the changed one.
            Note(config, record, false);
        }

        IsWaiting |= _isUsac || (config.IsSbrSignaled && _headers.Count > 0);
        _restated.Clear();
    }

    // What each unit read as, before it is handed over or waits.
    public void Read(UnitReading reading)
    {
        if (!IsWaiting)
        {
            _hasTrailing |= reading == UnitReading.Trailing;
            return;
        }

        _seen++;
        if (!_isUsac || reading == UnitReading.WithoutContext)
        {
            return;
        }

        _whole = reading == UnitReading.Whole ? _whole + 1 : 0;
        if (reading == UnitReading.Broken)
        {
            IsDoubted |= _seen - _broken <= BrokenUnitDistance;
            _broken = _seen;
        }
        else if (reading == UnitReading.Trailing)
        {
            IsDoubted |= ++_trailing >= TrailingUnitsToDoubt && !_hasTrailing;
        }
        else if (_whole >= WholeUnitsToTrust)
        {
            _trailing = 0;
            if (IsDoubted)
            {
                IsDoubted = false;
                _broken = null;
            }
        }
    }

    // A unit that waits keeps no bytes: the decoder takes what it decodes from the values, and needs of the bytes only where they lie. record: the unit's values.
    public void Hold(DecodeFeed.Held unit, ReadOnlySpan<int> record)
    {
        byte[]? packed = record.IsEmpty ? null : RecordPacking.Pack(record);
        _records.Add(packed);
        _bytes += packed?.Length ?? 0;
        MappedBytes frame = unit.Frame;
        IReadOnlyList<ByteRange> ranges = frame.FileRanges();
        _units.Add(unit with
        {
            // A finding about a unit whose bytes lie in several places names each, which its released bytes can no longer say.
            Node = unit.Node ?? (ranges.Count > 1 ? new Node(unit.NodeName, frame.FileStart, frame.FileEnd - frame.FileStart) { Ranges = ranges } : null),
            Frame = MappedBytes.Opaque(ReadOnlyMemory<byte>.Empty, frame.FileStart, frame.FileEnd),
            FailsChecksum = unit.FailsChecksum || frame.FailsChecksum,
            ReleasedBytes = frame.Length,
        });
    }

    // The units that waited, in their order, and each one's packed values. ends: the wait is over, and what counted the units that did not read starts again.
    public (DecodeFeed.Held Unit, byte[]? Record)[] Take(bool ends)
    {
        (DecodeFeed.Held, byte[]?)[] units = [.. _units.Zip(_records)];
        _units.Clear();
        _records.Clear();
        _bytes = 0;
        if (ends)
        {
            IsWaiting = false;
            _broken = null;
            _whole = 0;
            _trailing = 0;
            IsDoubted = false;
            _seen = 0;
        }

        return units;
    }

    // Whether the settings differ from those in force, once the units have told: true as soon as one states another, false when every SBR element has stated its header again (each
    // may do so in a unit of its own); null before that.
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

        for (int s = 0; s < record[BlockRecord.SbrSlots]; s++)
        {
            ReadOnlySpan<int> slot = Slot(record, s);
            if (slot[SbrRecord.HasHeader] != 0 && slot[SbrRecord.Valid] == 1 && _headers.TryGetValue(slot[SbrRecord.ChannelSlot], out int[]? header))
            {
                if (!slot.Slice(SbrRecord.AmpRes, HeaderLength).SequenceEqual(header))
                {
                    return true;
                }

                _restated.Add(slot[SbrRecord.ChannelSlot]);
            }
        }

        return _restated.Count > 0 && _restated.Count == _headers.Count ? false : null;
    }

    // Keeps the headers in force in a unit which is handed over, which its values hold whether it states them or not: low delay SBR's may be stated by the AudioSpecificConfig alone.
    public void Note(DecodeConfig config, ReadOnlySpan<int> record) => Note(config, record, true);

    // stated: also the headers that the unit states itself.
    private void Note(DecodeConfig config, ReadOnlySpan<int> record, bool stated)
    {
        if (record.IsEmpty || !config.IsSbrSignaled || config.Usac is not null)
        {
            return;
        }

        for (int s = 0; s < record[BlockRecord.SbrSlots]; s++)
        {
            ReadOnlySpan<int> slot = Slot(record, s);
            if (slot[SbrRecord.Valid] != 1 || (!stated && slot[SbrRecord.HasHeader] != 0))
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
