using Encspect.Core;

namespace Encspect.Formats.Aac;

// What the decoder takes from the parser about a stream (DecodeSetup.Shared): the configuration the raw data blocks are read with, and the speakers of the channels where
// the stream states them. IsPsSignaled: the configuration signals PS; the feed sets it once the session starts for a single channel with SBR that decodes to two channels (PS signaled absent leaves it unset).
internal sealed record DecodeConfig(int ObjectType, int SampleRate, int SampleRateIndex, int FrameLength, bool IsSbrSignaled, bool IsPsSignaled, IReadOnlyList<Speaker>? Layout,
    string? Refusal = null, bool IsPsDenied = false, bool IsDownsampled = false, bool IsSbrDenied = false, UsacSetup? Usac = null, LdMpsConfig? LdMps = null,
    bool IsLdMpsApplied = false, string? LdMpsNotApplied = null, int[]? Elements = null)
{
    // Samples a block decodes to, per channel: SBR doubles the core's, except downsampled SBR (ER AAC ELD with the core's rate, 4.6.19.4.3), which stays at it.
    public int OutputLength => IsSbrSignaled && !IsDownsampled ? 2 * FrameLength : FrameLength;
}

// The parser's side of the decoding of one stream of raw data blocks (docs/design/lossy-decoders.md, "The parser and decoder split"), for ADTS frames, ADIF blocks and the access
// units of a container alike: the walk of BlockReader stores each block's values in the store, this copies them into the buffers the session lends and hands the block over
// with its position, the gaps before it and the checks its frame failed. The session starts with the first block that is read to its end, since its channels are the
// block's channel streams.
internal sealed class DecodeFeed
{
    internal const string CodecId = "aac";
    internal const string UsacCodecId = "usac";

    private readonly AnalysisContext _context;
    private readonly Node _stream;
    private DecodeConfig _config;
    private RecordStore _store = new();
    private readonly Stack<RecordStore> _spare = new();
    private readonly Queue<Held> _held = new();
    private readonly SettingsAhead _ahead = new();
    private IDecodeSession? _session;
    private long _next;

    // The program config element of the first block that held one, for a stream whose configuration states none (ADTS).
    private PceChannels? _program;
    private long _pendingLost;
    private bool _followsGap;
    private int _hold;
    private bool _hasTrim;
    private readonly bool _canDecode;
    private readonly int _channels;
    private bool _awaiting;
    private readonly List<Pending> _undecided = [];
    private int _undecidedBlocks;

    // How many blocks wait for the decision, each with its values: a stream whose frames all fail their checksum has no evidence block, and the wait must not grow with its length. At the
    // bound the stream is decided as its configuration says (as at the end of the stream, without evidence), the blocks that waited are decoded and so is every block after them; the
    // parser's tally takes evidence only from the blocks before the bound (BlockLog.AddEvidence), so report and decoder decide alike.
    internal const int MaxUndecided = 32;

    // canDecode: the stream's configuration is one the decoder takes. Where it is not, the session starts at once and the decoder refuses it (decode.not-possible), so every
    // AAC stream has a session whose verification says what was asked for; channels is then the configuration's.
    public DecodeFeed(AnalysisContext context, Node stream, DecodeConfig config, bool canDecode, int channels)
    {
        _context = context;
        _stream = stream;
        _config = config;
        _canDecode = canDecode;
        _channels = channels;
        _awaiting = canDecode && config.Usac is null && !config.IsDownsampled && !config.IsSbrSignaled && !config.IsSbrDenied;
        if (!canDecode)
        {
            _session = Start(channels, config);
        }
    }

    // The store the block reader fills, or null where nothing is decoded: the session ended.
    public RecordStore? Store => !_canDecode || _session is { IsDecoding: false } ? null : _store;

    // The values of the block just walked, for a block that is decoded after others have been read: the next one is walked into another store.
    public RecordStore Keep()
    {
        RecordStore kept = _store;
        _store = _spare.TryPop(out RecordStore? spare) ? spare : new RecordStore();
        return kept;
    }

    // Makes the values Keep returned those of the block that Decode takes next.
    public void Restore(RecordStore kept)
    {
        _spare.Push(_store);
        _store = kept;
    }

    // The last blocks of the track that wait for the end trimming the container states (Matroska's DiscardPadding), which Trim must state before the blocks it reaches.
    public int Hold
    {
        set => _hold = value;
    }

    // The next block follows bytes that held no block (ADTS sync was lost).
    public void Gap()
    {
        if (_awaiting)
        {
            if (_undecided.Count == 0 || _undecided[^1].Kind != PendingKind.Gap)
            {
                _undecided.Add(new Pending(PendingKind.Gap, null, string.Empty, null, false, null, default));
            }

            return;
        }

        _followsGap = true;
    }

    // A block that was read to its end and walked into the store. frame: its bytes; nodeName and node: where findings about it point. isEvidence: the block counts for the decision
    // about implicit SBR and PS, as it does for the parser's tally (BlockLog.AddEvidence: not a block of a damaged frame or of one that fails its CRC); the blocks before the
    // first one that does wait, with their values, until it is known.
    public void Decode(MappedBytes frame, string nodeName, Node? node, bool failsChecksum, bool isEvidence = true, UnitReading reading = UnitReading.Whole)
    {
        if (!_canDecode)
        {
            return;
        }

        _program ??= _store.Program;
        if (_awaiting && _undecidedBlocks >= MaxUndecided)
        {
            Decide(false);
        }

        if (_awaiting)
        {
            if (!isEvidence)
            {
                _undecidedBlocks++;
                _undecided.Add(new Pending(PendingKind.Block, frame, nodeName, node, failsChecksum, _store.IsOverflow ? null : Snapshot(), reading));
                return;
            }

            Decide(true);
        }

        DecodeBlock(frame, nodeName, node, failsChecksum, null, false, reading);
    }

    private void DecodeBlock(MappedBytes frame, string nodeName, Node? node, bool failsChecksum, int[]? replay, bool replaying, UnitReading reading)
    {
        bool overflow = replaying ? replay is null : _store.IsOverflow;
        long first = _next;
        _next += _config.OutputLength;

        if (_session is null && overflow)
        {
            Lose(frame, nodeName, node, first);
            return;
        }

        StartSession(frame, nodeName, node, first);
        if (!_session!.IsDecoding)
        {
            return;
        }

        ReadOnlySpan<int> record = replaying ? (replay is null ? default : replay) : overflow ? default : _store.Seal();
        if (_config.IsSbrSignaled && _config.Refusal is null && (HasLostSbr(record) || (!record.IsEmpty && (record[BlockRecord.BlockFlags] & BlockRecord.BlockMissingSbr) != 0)))
        {
            // Only a stream decoded with SBR has a stage that needs the payload.
            // A payload that cannot be used, or an element with none, makes the block a unit the decoder cannot decode: a gap, with the samples after it withheld (docs/design/mp3pro.md, "Sharing with AAC's SBR").
            Lose(frame, nodeName, node, first);
            return;
        }

        var unit = new Held(frame, nodeName, node, first, _followsGap, failsChecksum, false, null) { Reading = reading };
        _followsGap = false;
        Submit(unit, record);
    }

    // The settings a unit does not state are those of the units before it, and a lost or failed unit may have taken a change of them with it (docs/design/measured-bound.md): after it the
    // units wait for the next statement of the settings, and where that one differs, or, after a failed unit, whatever it states of a header that had recurred, they are handed over in doubt. record: the unit's values, which the store holds; Record is null then.
    private void Submit(Held unit, ReadOnlySpan<int> record)
    {
        if (unit.FollowsGap)
        {
            _ahead.Lose(_config, record);
        }

        // A unit that failed its checksum states nothing that can be relied on, and a change it held may be hidden from the units after it.
        bool isFailed = !unit.IsLost && (unit.FailsChecksum || unit.Frame.FailsChecksum);
        _ahead.Count(record, !unit.IsLost && !isFailed);
        if (_ahead.IsWaiting && !isFailed && _ahead.Ask(record) is { } differs)
        {
            Release(differs ? _ahead.Doubted : ..0);
        }

        if (_ahead.IsWaiting)
        {
            _ahead.Read(unit.Reading);
            _ahead.Hold(unit, record);
            if (isFailed)
            {
                _ahead.Fail(_config);
            }

            if (_ahead.IsFull)
            {
                // Units in doubt by what they read as are handed over and the wait goes on: the doubt lasts until a statement, or until units that read to their end take it back.
                Release(_ahead.DoubtedAtEnd, !_ahead.IsDoubtedByReading);
            }

            return;
        }

        if (!unit.IsLost && !isFailed)
        {
            _ahead.Note(_config, record);
        }

        Forward(unit, record);
        if (isFailed)
        {
            _ahead.Fail(_config);
        }
    }

    // Hands over the units that waited, those in the doubted range in doubt. ends: nothing waits after them.
    private void Release(Range doubted, bool ends = true)
    {
        // Read before Take, which forgets what the wait followed.
        int flag = _ahead.DoubtFlag;
        (Held Unit, byte[]? Record)[] units = _ahead.Take(ends);
        (int from, int count) = doubted.GetOffsetAndLength(units.Length);
        foreach ((int at, (Held held, byte[]? packed)) in units.Index())
        {
            // Unpacked one at a time.
            Held unit = held with { Record = packed is null ? null : RecordPacking.Unpack(packed) };
            if (at >= from && at < from + count && unit.Record is { } values)
            {
                values[BlockRecord.BlockFlags] |= flag;
            }

            Forward(unit, unit.Record);
        }
    }

    private void Forward(Held unit, ReadOnlySpan<int> record)
    {
        if (_hold > 0)
        {
            // Values that the store holds are copied, for the units after this one are walked into it.
            Enqueue(unit.Record is null && !record.IsEmpty ? unit with { Record = record.ToArray() } : unit);
            return;
        }

        Give(unit, record);
    }

    // Whether a payload of the block is one the decoder loses (SbrRecord.Decision).
    private static bool HasLostSbr(ReadOnlySpan<int> record)
    {
        if (record.IsEmpty)
        {
            return false;
        }

        int channelSlots = Math.Max(1, record[BlockRecord.Slots]);
        int sbrSlots = record[BlockRecord.SbrSlots];
        for (int s = 0; s < sbrSlots; s++)
        {
            if (record[((channelSlots + s) * BlockRecord.Stride) + SbrRecord.Decision] == SbrRecord.DecisionLost)
            {
                return true;
            }
        }

        return false;
    }

    // The decision is made, and the blocks that waited for it are decoded.
    private void Decide(bool findImplicit)
    {
        _awaiting = false;
        if (findImplicit && !_store.IsOverflow)
        {
            FindImplicitSbr();
        }

        foreach (Pending pending in _undecided)
        {
            switch (pending.Kind)
            {
                case PendingKind.Gap:
                    Gap();
                    break;
                case PendingKind.Lost:
                    Lost(pending.Frame!, pending.NodeName, pending.Node, pending.Reading);
                    break;
                default:
                    DecodeBlock(pending.Frame!, pending.NodeName, pending.Node, pending.FailsChecksum, pending.Record, true, pending.Reading);
                    break;
            }
        }

        _undecided.Clear();
        _undecidedBlocks = 0;
    }

    // The first block that can be read decides what the configuration left open (ffmpeg's rule: implicit signaling counts where the stream starts with it): SBR data in it makes the
    // stream HE-AAC with twice the core's rate. PS is not decided here: a single channel with SBR decodes to two channels whatever its blocks hold (StartSession).
    private void FindImplicitSbr()
    {
        bool hasSbr = _config.IsSbrSignaled || (!_config.IsSbrDenied && (_store.Flags & BlockRecord.BlockHasSbrEvidence) != 0);
        if (hasSbr && !_config.IsSbrSignaled && _config.ObjectType is 17 or 19 or 23)
        {
            // SBR in the payload of an ER AAC LC, LTP or LD block is read and not decoded (docs/design/aac-main-ltp-er.md, "What waits").
            _config = _config with { Refusal = "SBR in the payloads of ER AAC is not decoded" };
        }
        else if (hasSbr && !_config.IsSbrSignaled)
        {
            _config = _config with { IsSbrSignaled = true };
            _next *= 2;
        }
    }

    // A block that is lost: cut by the data, or with syntax that breaks. reading: Broken where its own bytes do not read, which a unit that only lacks the unit before it does not count as.
    public void Lost(MappedBytes frame, string nodeName, Node? node, UnitReading reading = UnitReading.WithoutContext)
    {
        if (!_canDecode)
        {
            return;
        }

        if (_awaiting && _undecidedBlocks >= MaxUndecided)
        {
            Decide(false);
        }

        if (_awaiting)
        {
            _undecidedBlocks++;
            _undecided.Add(new Pending(PendingKind.Lost, frame, nodeName, node, false, null, reading));
            return;
        }

        long first = _next;
        _next += _config.OutputLength;
        Lose(frame, nodeName, node, first, reading);
    }

    // The container's end trimming: the blocks waiting are the ones it reaches. The positions are those of the coded stage.
    public void Trim(long endPosition)
    {
        if (_session is not null && _canDecode && !_hasTrim)
        {
            _hasTrim = true;
            _session.Trim(0, Math.Max(0, endPosition));
        }
    }

    // The end of the stream: the blocks held back are decoded, and the session ends with what the parser compared.
    public StreamVerification? Finish(IReadOnlyList<ChecksumTally> stored)
    {
        if (_awaiting)
        {
            // No block counted as evidence: the stream stays as its configuration says.
            Decide(false);
        }

        if (_session is null)
        {
            // No block could be read: the stream has its session all the same, whose blocks were all lost.
            _session = Start(_channels, _config);
            for (long i = 0; i < _pendingLost && _session.IsDecoding; i++)
            {
                _session.Decode(new CodedFrame(new MappedBytes(ReadOnlyMemory<byte>.Empty, 0), "Access Unit", i * _config.OutputLength, _config.OutputLength) { IsUnreadable = true, FollowsGap = i > 0, Node = _stream });
            }

            _pendingLost = 0;
        }

        // Settings that are not stated again are in doubt only where units did not read.
        Release(_ahead.DoubtedAtEnd);
        while (_held.Count > 0)
        {
            Give(_held.Dequeue());
        }

        return _session.Finish(stored);
    }

    private void Lose(MappedBytes frame, string nodeName, Node? node, long first, UnitReading reading = UnitReading.WithoutContext)
    {
        if (_session is null)
        {
            _pendingLost++;
            _followsGap = true;
            return;
        }

        var unit = new Held(frame, nodeName, node, first, _followsGap, false, true, null) { Reading = reading };
        _followsGap = true;
        Submit(unit, default);
    }

    private void StartSession(MappedBytes frame, string nodeName, Node? node, long first)
    {
        if (_session is not null)
        {
            return;
        }

        // A first block with no channel element says nothing about the channels: the configuration's do.
        int slots = _config.Usac is not null ? _channels : _store.Slots > 0 ? _store.Slots : _channels;
        // A single channel with SBR is decoded to two channels unless PS is signaled absent (ISO/IEC 14496-3 1.6.6.3): the blocks that hold PS data apply it, the others map the channel to both.
        bool stereo = _config.IsSbrSignaled && !_config.IsPsDenied && !_config.IsLdMpsApplied && slots == 1;
        // Low delay MPEG Surround makes two channels of the one of the core, with or without SBR.
        bool upmixed = _config.IsLdMpsApplied && slots == 1;
        _config = _config with { Layout = stereo || upmixed ? ChannelLayouts.Stereo : (_config.Layout ?? _program?.Speakers) is { } layout && layout.Count == _store.Slots ? layout : null, Elements = _config.Layout is null ? _program?.Elements : _config.Elements, IsPsSignaled = stereo };
        _session = Start(stereo || upmixed ? 2 : slots, _config);
        // The blocks before the first one that could be read were lost.
        long lost = _pendingLost;
        _pendingLost = 0;
        for (long i = 0; i < lost && _session.IsDecoding; i++)
        {
            _session.Decode(new CodedFrame(new MappedBytes(ReadOnlyMemory<byte>.Empty, frame.FileStart), nodeName, first - ((lost - i) * _config.OutputLength), _config.OutputLength)
            { IsUnreadable = true, FollowsGap = i > 0, Node = node });
        }
    }

    private IDecodeSession Start(int channels, DecodeConfig config) => _context.StartDecoding(config.ObjectType == 42 ? UsacCodecId : CodecId, new DecodeSetup
    {
        Stream = _stream,
        Channels = Math.Clamp(channels, 1, 64),
        BitsPerSample = 32,
        IsLossy = true,
        Shared = config,
    });

    private void Enqueue(Held unit)
    {
        _held.Enqueue(unit);
        if (_held.Count > _hold)
        {
            Give(_held.Dequeue());
        }
    }

    private int[] Snapshot() => _store.Seal().ToArray();

    private void Give(Held unit) => Give(unit, unit.Record);

    private void Give(Held unit, ReadOnlySpan<int> record)
    {
        if (!_session!.IsDecoding)
        {
            return;
        }

        if (unit.IsLost)
        {
            _session.Decode(new CodedFrame(unit.Frame, unit.NodeName, unit.First, _config.OutputLength) { IsUnreadable = true, FollowsGap = unit.FollowsGap, Node = unit.Node, ReleasedBytes = unit.ReleasedBytes });
            return;
        }

        SampleBuffers lent = record.IsEmpty ? default : _session.Lend(BlockRecord.Stride, record.Length / BlockRecord.Stride);
        if (!lent.IsEmpty)
        {
            record.CopyTo(lent.Narrow);
        }

        _session.Decode(new CodedFrame(unit.Frame, unit.NodeName, unit.First, _config.OutputLength)
        {
            IsWalked = !lent.IsEmpty,
            FollowsGap = unit.FollowsGap,
            FailsChecksum = unit.FailsChecksum || unit.Frame.FailsChecksum,
            Node = unit.Node,
            ReleasedBytes = unit.ReleasedBytes,
        });
    }

    private enum PendingKind { Block, Lost, Gap }

    private sealed record Pending(PendingKind Kind, MappedBytes? Frame, string NodeName, Node? Node, bool FailsChecksum, int[]? Record, UnitReading Reading);

    internal sealed record Held(MappedBytes Frame, string NodeName, Node? Node, long First, bool FollowsGap, bool FailsChecksum, bool IsLost, int[]? Record)
    {
        public UnitReading Reading { get; init; }

        // The bytes Frame held before the unit waited (CodedFrame.ReleasedBytes).
        public int ReleasedBytes { get; init; }
    }
}
