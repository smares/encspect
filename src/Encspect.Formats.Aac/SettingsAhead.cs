using Encspect.Core;

namespace Encspect.Formats.Aac;

// What a unit read as: to its end with no finding, not quite (bytes left behind it or a finding), not at all, or not without the unit before it.
internal enum UnitReading
{
    Whole,
    Flawed,
    Broken,
    WithoutContext,
}

// The look-ahead of DecodeFeed after a loss or a unit that failed its checksum, to the next statement of the settings that only some units state: SBR's header (ISO/IEC 14496-3 4.4.2.8) and, in Extended HE-AAC, the
// UsacConfig of an audio pre-roll element (ISO/IEC 23003-3). The units wait here until a statement says whether the settings are still those in force before the damage. A unit that failed
// starts a wait in HE-AAC only, for the headers of SBR and of parametric stereo. Where such a header has recurred, the units of that wait are in doubt whatever the next one states,
// for an equal one does not show that nothing changed in between; one stated once before is compared, and puts the units before it in doubt only where it differs.
internal sealed class SettingsAhead
{
    // The most units that wait: files state an Extended HE-AAC UsacConfig every 10 s (the ezcd-fdk and ezcd-iis test files every 214 units), which is 469 units at 48 kHz and 1,024 samples
    // a unit. And the most bytes their values hold, packed (RecordPacking): a unit of stereo takes some KB and one of 7.1 some more, so the units reach their number first.
    internal const int MaxUnits = 512;
    internal const int MaxBytes = 16 << 20;

    // In Extended HE-AAC, what the units show while a statement is waited for (docs/design/measured-bound.md): two that do not read, within this many units of each other, raise the doubt
    // that the configuration in force is not the stream's, and this many in a row that read to their end take it back. Under a wrong configuration a unit that reads leaves bytes
    // behind it nearly always; damaged units under the right one are followed by units that read to their end.
    private const int BrokenUnitDistance = 24;
    private const int WholeUnitsToTrust = 4;

    // The fields of an SBR header in a payload's slot.
    private const int HeaderLength = SbrRecord.SmoothingMode + 1 - SbrRecord.AmpRes;

    // The header of each SBR element (by the slot of its first channel stream) as the last unit that stated it did.
    private readonly Dictionary<int, int[]> _headers = [];

    // The elements whose header has been stated again, unchanged, since the last loss.
    private readonly HashSet<int> _restated = [];

    // The modes of parametric stereo's header (ISO/IEC 14496-3 8.6.5) in force, for a unit that failed: after a loss parametric stereo waits for a header by itself (8.6.6.2).
    private const int PsModesStart = SbrRecord.Ps + SbrRecord.PsEnableIid;
    private const int PsModesLength = SbrRecord.PsIccMode + 1 - SbrRecord.PsEnableIid;
    private int[]? _psModes;

    // How often each of the two headers has been stated, and how long ago (docs/design/measured-bound.md).
    private Statements _sbrStated;
    private Statements _psStated;

    // The headers a unit that failed waits for: one that has recurred (awaited: the units up to it are in doubt whatever it states) or one stated once (compared: they are only
    // where it differs). Whether each, SBR's after a loss too, has been stated since the last damage, whether it differed, and how many of the units that wait are in doubt.
    private bool _awaitsSbr;
    private bool _awaitsPs;
    private bool _comparesSbr;
    private bool _comparesPs;
    private bool _isSbrAnswered;
    private bool _isPsAnswered;
    private bool _isSbrDiffering;
    private int _doubted;

    // What the units that wait follow: a loss, a unit that failed its checksum, or both.
    private bool _isAfterLoss;
    private bool _isAfterFail;
    private readonly List<DecodeFeed.Held> _units = [];
    private readonly List<byte[]?> _records = [];
    private int _bytes;
    private bool _isUsac;

    // Units seen since the wait began, the last of them that did not read, and how many in a row have read to their end since one did not.
    private int _seen;
    private int? _broken;
    private int _whole;

    // Whether units that did not read raised the doubt, and how many of the units that wait lie before the end of the last run that read to its end, which showed them right.
    private bool _isDoubted;
    private int _trusted;

    // Whether units that did not read put some of the units that wait in doubt.
    public bool IsDoubtedByReading => _isDoubted;

    // The units that wait which are in doubt, where Ask said that there are some.
    public Range Doubted => _isAfterFail ? .._doubted : Range.All;

    // The same when no statement is coming: after a unit that failed, all of them where a header that recurs, or one that differed, is still waited for.
    public Range DoubtedAtEnd =>
        _isDoubted ? _trusted..
        : !_isAfterFail ? ..0
        : (_awaitsSbr && !_isSbrAnswered) || (_awaitsPs && !_isPsAnswered) || (_isSbrDiffering && !_isSbrAnswered) ? Range.All
        : .._doubted;

    // The flag of the units in doubt: whether a unit that failed is among what they follow.
    public int DoubtFlag => _isAfterFail ? BlockRecord.BlockFailDoubted : BlockRecord.BlockSettingsDoubted;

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
        _isAfterLoss |= IsWaiting;
        Forget();
    }

    // Each unit in turn. isReliable: it is neither lost nor failed, so what it states counts.
    public void Count(ReadOnlySpan<int> record, bool isReliable)
    {
        _sbrStated.NextUnit();
        _psStated.NextUnit();
        if (!isReliable || record.IsEmpty)
        {
            return;
        }

        for (int s = 0; s < record[BlockRecord.SbrSlots]; s++)
        {
            ReadOnlySpan<int> slot = Slot(record, s);
            if (slot[SbrRecord.HasHeader] != 0 && slot[SbrRecord.Valid] == 1)
            {
                _sbrStated.State();
            }

            if (StatesPsHeader(slot))
            {
                _psStated.State();
            }
        }
    }

    // The unit before the next one failed its checksum: a change of a header that it held may be hidden.
    public void Fail(DecodeConfig config)
    {
        if (config.Usac is null)
        {
            if (config.IsSbrSignaled && (_sbrStated.IsRecent || _psStated.IsRecent))
            {
                IsWaiting = _isAfterFail = true;
                _awaitsSbr |= _sbrStated.IsRecent && _sbrStated.HasRecurred;
                _awaitsPs |= _psStated.IsRecent && _psStated.HasRecurred;
                _comparesSbr |= _sbrStated.IsRecent && !_sbrStated.HasRecurred;
                _comparesPs |= _psStated.IsRecent && !_psStated.HasRecurred;
            }

            Forget();
        }
    }

    private void Forget()
    {
        // A header that differed stays seen: the units before this damage are in doubt, whatever the elements not heard from yet state after it.
        if (_isSbrDiffering && !_isSbrAnswered)
        {
            _doubted = _units.Count;
        }

        _restated.Clear();
        _isSbrAnswered = false;
        _isPsAnswered = false;
        _isSbrDiffering = false;
    }

    // What a unit that is about to wait read as.
    public void Read(UnitReading reading)
    {
        _seen++;
        if (!_isUsac || reading == UnitReading.WithoutContext)
        {
            return;
        }

        _whole = reading == UnitReading.Whole ? _whole + 1 : 0;
        if (reading == UnitReading.Broken)
        {
            _isDoubted |= _seen - _broken <= BrokenUnitDistance;
            _broken = _seen;
        }
        else if (_whole >= WholeUnitsToTrust)
        {
            _isDoubted = false;
            _broken = null;
            _trusted = _units.Count + 1;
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
        _trusted = 0;
        if (ends)
        {
            IsWaiting = false;
            _broken = null;
            _whole = 0;
            _isDoubted = false;
            _seen = 0;
            _isAfterLoss = false;
            _isAfterFail = false;
            _awaitsSbr = false;
            _awaitsPs = false;
            _comparesSbr = false;
            _comparesPs = false;
            _doubted = 0;
        }

        return units;
    }

    // Whether units that waited are in doubt (Doubted names them), once the units have told: after a loss true as soon as one states a header other than that in force, false when
    // every SBR element has stated its header again (each may do so in a unit of its own); after a unit that failed once every header waited for has been stated again, SBR's by
    // every element; null before that.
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
                    if (!_isAfterFail)
                    {
                        return true;
                    }

                    _isSbrDiffering = true;
                }

                _restated.Add(slot[SbrRecord.ChannelSlot]);
            }

            if (!_isPsAnswered && StatesPsHeader(slot))
            {
                _isPsAnswered = true;
                // No modes are noted where only a unit that waited has stated them: there is nothing to show that these are the same.
                if (_awaitsPs || (_comparesPs && (_psModes is null || !slot.Slice(PsModesStart, PsModesLength).SequenceEqual(_psModes))))
                {
                    _doubted = _units.Count;
                }
            }
        }

        if (!_isSbrAnswered && _restated.Count > 0 && _restated.Count == _headers.Count)
        {
            _isSbrAnswered = true;
            if (_awaitsSbr || _isSbrDiffering)
            {
                _doubted = _units.Count;
            }
        }

        if (!_isAfterFail)
        {
            return _isSbrAnswered ? false : null;
        }

        bool isAnswered = (_isSbrAnswered || !(_awaitsSbr || _comparesSbr || _isAfterLoss)) && (_isPsAnswered || !(_awaitsPs || _comparesPs));
        return isAnswered ? _doubted > 0 : null;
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
            if (StatesPsHeader(slot) ? stated : _psModes is not null && slot[SbrRecord.HasPs] == 1)
            {
                slot.Slice(PsModesStart, PsModesLength).CopyTo(_psModes ??= new int[PsModesLength]);
            }
        }
    }

    private static bool StatesPsHeader(ReadOnlySpan<int> slot) => slot[SbrRecord.HasPs] == 1 && slot[SbrRecord.Ps + SbrRecord.PsHasHeader] != 0;

    // The slot of the block's SBR payload s, which follow those of the channel streams.
    private static ReadOnlySpan<int> Slot(ReadOnlySpan<int> record, int s) =>
        record.Slice((Math.Max(1, record[BlockRecord.Slots]) + s) * BlockRecord.Stride, BlockRecord.Stride);

    // The units that have stated one of the headers, counted once a unit whatever its payloads state, and the units seen since the last of them.
    private struct Statements
    {
        private int _times;
        private int _since;

        // Stated, and not longer ago than a wait lasts.
        public readonly bool IsRecent => _times > 0 && _since <= MaxUnits;

        public readonly bool HasRecurred => _times >= 2;

        public void NextUnit() => _since++;

        public void State()
        {
            if (_times == 0 || _since > 0)
            {
                _times++;
                _since = 0;
            }
        }
    }
}
