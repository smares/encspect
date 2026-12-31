using System.Buffers.Binary;
using Encspect.Core;

namespace Encspect.Formats.TrueHd;

// The analysis of one stream's access units, whether a raw file's (TrueHdParser) or a container's packets (TrueHdCodecParser): each unit is read
// once, field by field where its structure needs it (UnitLayout, SubstreamWalk), checked against its checksums, kept as a compact record the nodes
// are built from, and handed to the decode session with the residuals its walk stored (docs/design/decoders.md, "The second entropy pass").
internal sealed class Analysis
{
    // Units with all their bytes kept, so that their blocks can be read again for the nodes: the first ones, up to a budget of bytes.
    public const int MaxFullUnits = 512;
    public const long MaxFullBytes = 4L << 20;

    // Units with a major sync beyond those keep what their header, sync, directory and substreams' ends need, up to a budget.
    public const int MaxSparseUnits = 100_000;
    public const long MaxSparseBytes = 32L << 20;

    // Units and skipped stretches kept as records (a 16-byte entry each): the first ones, as the other dense formats cap theirs (ADTS at 2,097,152
    // frames). The units past the limit are read, checked, decoded and counted in the figures all the same, and have no node of their own.
    public const int MaxRecords = 1 << 21;

    // The substreams the analyzer reads and decodes (FFmpeg decodes substreams 0 to 2: the fourth holds no audio it knows).
    public const int ParsedSubstreams = 3;

    private const int RunLength = 16;
    private readonly AnalysisContext _context;
    private readonly UnitLayout _layout = new();
    private readonly SubstreamState[] _states = [new(), new(), new(), new()];
    private readonly bool[] _isIntervalOpen = new bool[ParsedSubstreams];
    private readonly int[] _presentationChannels = new int[ParsedSubstreams];
    private readonly WalkResult?[] _walks = new WalkResult?[UnitLayout.MaxSubstreams];
    private readonly int[] _listSizes = new int[ParsedSubstreams];
    private MajorSync? _sync;
    private MajorSync? _firstSync;
    private MajorSync? _sessionSync;
    private int _count;
    private bool _isMlp;
    private bool _isSynced;
    private bool _hasSynced;
    private bool _isGapPending;
    private bool _isAfterEndOfStream;
    private bool _isAfterUnsupported;
    private bool _isDecodePaused;
    private bool _isDecodeResumed;
    private readonly Dictionary<int, long> _samplesByRate = [];
    private int _runRate;
    private long _fullBytes;
    private long _sparseBytes;
    private int _sparseUnits;
    private int _runUnits;
    private long _runBits;
    private long _runSamples;
    private long _runOffset;
    private long _runFirstFrame;
    private long _runCoded;
    private bool _isRunEnding;
    private int _runOrder = -1;
    private readonly int[] _runCodings = new int[StereoCodings.Categories.Length];

    public CancellationToken CancellationToken => _context.CancellationToken;

    public Analysis(AnalysisContext context)
    {
        _context = context;
    }

    // The stream's node, which the nodes of the units are children of; set before the first unit. The decoder finds the records of the stream
    // through it (DecodeLink).
    public Node Stream
    {
        get => _stream;
        set
        {
            _stream = value;
            DecodeLink.Register(value, Records);
        }
    }

    private Node _stream = null!;

    // Whether the walk stores the residuals in the buffers the session lends.
    public bool LendsBuffers { get; init; } = true;

    // How many units and skipped stretches are kept as records, and how many units keep all their bytes or the parts a sparse record needs; tests
    // lower them.
    public int RecordLimit { get; init; } = MaxRecords;

    public int FullUnitLimit { get; init; } = MaxFullUnits;

    public int SparseUnitLimit { get; init; } = MaxSparseUnits;

    // The nodes before the units.
    public List<Node> Leading { get; } = [];

    public Records Records { get; } = new();

    public FindingCollector Findings { get; } = new();

    public IDecodeSession? Session { get; private set; }

    public StreamFigures? Figures { get; private set; }

    // Counts over the units.
    public long Units { get; private set; }

    public long LeadingUnits { get; private set; }

    public long SyncUnits { get; private set; }

    public long SyncCrcFailures { get; private set; }

    public long ParityChecked { get; private set; }

    public long ParityFailures { get; private set; }

    public long RestartHeaders { get; private set; }

    public long RestartCrcFailures { get; private set; }

    public long SubstreamChecked { get; private set; }

    public long SubstreamParityFailures { get; private set; }

    // The units with EXTRA_DATA that has a parity byte, and those where it does not hold.
    public long ExtraDataChecked { get; private set; }

    public long ExtraDataFailures { get; private set; }

    public long SubstreamCrcFailures { get; private set; }

    public long SubstreamsWithoutCheck { get; private set; }

    // Those of the substreams that are decoded, which alone say whether the checksums cover all audio.
    public long DecodedSubstreamsWithoutCheck { get; private set; }

    public long UnreadableUnits { get; private set; }

    // The units the analyzer does not read because they use what it leaves aside (a negative output shift, MLP channel groups at different rates).
    public long UnsupportedUnits { get; private set; }

    // The units past the records' limit: counted in everything, but with no node of their own.
    public long UnrecordedUnits { get; private set; }

    public long UnrecordedFrom { get; private set; } = -1;

    public long UnrecordedEnd { get; private set; }

    // Substreams of which the parity byte or the CRC-8, or both, differ.
    public long SubstreamsFailing { get; private set; }

    public long CutUnits { get; private set; }

    public long SkippedBytes { get; private set; }

    public long Samples { get; private set; }

    // The samples the counted units declare, before an end of stream marker drops any: the readable units' held samples and, for each
    // lost unit, those of the sync in force.
    public long CodedSamples { get; private set; }

    // The declared samples of the units that are cut, break the syntax or follow damage until the next major sync.
    public long LostSamples { get; private set; }

    public long ShortestUnit { get; private set; } = long.MaxValue;

    public long LongestUnit { get; private set; }

    public bool HasGap { get; private set; }

    public bool SignalsAtmos { get; private set; }

    public DialogueLevels Dialogue { get; } = new();

    public SixteenChannelFigures SixteenChannels { get; } = new();

    public long[] LosslessStored { get; } = new long[ParsedSubstreams];

    public MajorSync? FirstSync => _firstSync;

    // The dmlp box of an MP4 sample entry and its node, where the container hands one over.
    public (Dmlp Box, Node Node)? Dmlp { get; set; }

    public MajorSync? Sync => _sync;

    public bool IsSynced => _isSynced;

    public int SubstreamCount => _count;

    // The substreams the decoding session was opened for, those of the sync of the first unit that could be read; 0 where none was opened.
    public int SessionSubstreams { get; private set; }

    // The sync the decoding session was opened with; null where none was opened.
    public MajorSync? SessionSync => _sessionSync;

    public bool IsMlp => _isMlp;

    // The seconds of audio the readable units hold, each at the sampling rate it was read with.
    public double Duration => _samplesByRate.Sum(r => r.Value / (double)r.Key);

    public bool HasSeveralRates => _samplesByRate.Count > 1;

    public int[] PresentationChannels => _presentationChannels;

    public long FirstSample { get; private set; }

    // The units lost before the session started: how many, where they begin and the samples they span.
    private (long Units, long First, long Samples, long Offset) _unheard;

    private Records R => Records;

    // Whether the bytes at the start of data look like an access unit of this stream: a usable major sync, or the parity of a unit without one
    // where a sync has been seen. A search for the next unit uses it to accept a length word it cannot otherwise vouch for.
    public bool LooksLikeUnit(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4)
        {
            return false;
        }

        int length = ((data[0] & 0xF) << 8 | data[1]) * 2;
        if (length < 4)
        {
            return false;
        }

        var layout = new UnitLayout();
        layout.Read(data, _hasSynced ? _count : 0, _isMlp);
        if (layout.HasSync)
        {
            return layout.Sync is { IsUsable: true };
        }

        return _hasSynced && layout.IsDirectoryRead && (layout.Problems & (UnitProblems.Parity | UnitProblems.DirectoryTooLong | UnitProblems.NonRestartBit)) == 0;
    }

    // Reads a unit's header and directory without changing anything, to tell whether it is structurally sound.
    public UnitProblems Probe(ReadOnlySpan<byte> data)
    {
        _layout.Read(data, _hasSynced ? _count : 0, _isMlp);
        return _layout.Problems;
    }

    public void AddSkipped(long offset, long length)
    {
        while (length > 0)
        {
            long part = Math.Min(length, int.MaxValue);
            int index = R.Entries.Count;
            long at = offset;
            AddEntry(new Entry { Kind = EntryKind.Skipped, Offset = offset, Header = (uint)part }, part);
            offset += part;
            length -= part;
            SkippedBytes += part;
            if (_hasSynced)
            {
                HasGap = true;
                _isGapPending = true;
            }

            Records records = R;
            long skipped = part;
            long unitsBefore = Units;
            Findings.Add(Severity.Warning, "truehd.data-skipped", () => Nodes.Skipped(records, index), count =>
                $"{Counts.Of(skipped, "byte", "bytes")} at 0x{at:X} {Counts.Agree(skipped, "holds", "hold")} no access unit that checks out{(count > 1 ? $", and {Counts.Number(count - 1)} more stretches do" : string.Empty)}; {(Units > unitsBefore ? "the stream is read again from the next major sync that checks out" : $"no access unit follows {(skipped == 1 && count == 1 ? "it" : "them")}")}.");
        }

        _isAfterUnsupported = false;
        Desync();
    }

    // Bytes before the next unit were lost where no skipped stretch can be shown, as a container reports it: the stream is read again from the next major sync.
    public void MarkGap()
    {
        if (_hasSynced)
        {
            HasGap = true;
            _isGapPending = true;
        }

        _isAfterUnsupported = false;
        Desync();
    }

    // Keeps the entry as a record while there is room for it; past the limit the unit is only counted, and what is said about it points to the node
    // that counts such units.
    private bool AddEntry(Entry entry, long length)
    {
        if (R.Entries.Count < RecordLimit)
        {
            R.Entries.Add(entry);
            return true;
        }

        if (UnrecordedFrom < 0)
        {
            UnrecordedFrom = entry.Offset;
        }

        UnrecordedEnd = Math.Max(UnrecordedEnd, entry.Offset + length);
        if (entry.Kind == EntryKind.Unit)
        {
            UnrecordedUnits++;
        }

        return false;
    }

    private void Desync()
    {
        _isSynced = false;
        foreach (SubstreamState state in _states)
        {
            state.Forget();
        }

        Array.Clear(_isIntervalOpen);
    }

    private void ReportCut(int index, long offset, int available, int declared)
    {
        CutUnits++;
        Records records = R;
        Findings.Add(Severity.Warning, "truehd.unit-cut", () => Nodes.Unit(records, index), _ =>
            $"The data ends inside the access unit at 0x{offset:X}, after {Counts.Of(available, "byte", "bytes")} of its {Counts.Of(declared, "byte", "bytes")}.");
    }

    // Reads one access unit, whose bytes are all there (or, with isCut, as far as the data goes) and starts at offset, and adds it to the stream.
    // followsLoss: bytes before it were skipped. failsContainerCheck: the unit lies in a packet that fails the container's checksum (MappedBytes.FailsChecksum).
    public void AddUnit(ReadOnlyMemory<byte> memory, long offset, bool isCut, bool followsLoss, bool failsContainerCheck = false)
    {
        ReadOnlySpan<byte> bytes = memory.Span;
        UnitLayout layout = _layout;
        layout.Read(bytes, _hasSynced ? _count : 0, _isMlp);
        int index = R.Entries.Count;
        bool isRecorded = index < RecordLimit;
        Records records = R;
        UnitStatus status = UnitStatus.None;
        uint header = bytes.Length >= 4 ? BinaryPrimitives.ReadUInt32BigEndian(bytes) : 0;
        int length = layout.Length;
        bool wasPending = _isGapPending;
        _isGapPending = false;
        if (followsLoss || wasPending)
        {
            status |= UnitStatus.FollowsGap;
        }

        // A unit before the first major sync, or one that waits for the next after damage, cannot be read.
        if (!layout.HasSync && !_isSynced)
        {
            status |= UnitStatus.Unsynchronized;
            if (isCut)
            {
                status |= UnitStatus.Cut;
                if (isRecorded)
                {
                    R.CutLengths[index] = bytes.Length;
                }

                ReportCut(index, offset, bytes.Length, length);
            }

            AddEntry(new Entry { Kind = EntryKind.Unit, Status = status, Offset = offset, Header = header }, bytes.Length);
            Units++;

            // A unit that cannot be read codes nothing: it ends the run before it and trails it.
            FlushRun();
            if (_isAfterUnsupported)
            {
                HasGap = true;
                _isGapPending = true;
                Findings.Add(Severity.Info, "truehd.unsupported", () => Nodes.Unit(records, index), count =>
                    $"{(count == 1 ? "An access unit follows" : $"{Counts.Number(count)} access units follow")} a unit that uses what the analyzer does not read and carry no major sync, so {(count == 1 ? "it is" : "they are")} not read either; the first is at 0x{offset:X}.", "units after");
            }
            else if (_hasSynced && _isAfterEndOfStream)
            {
                HasGap = true;
                _isGapPending = true;
                Findings.Add(Severity.Info, "truehd.units-after-end-of-stream", () => Nodes.Unit(records, index), count =>
                    $"{(count == 1 ? "An access unit follows" : $"{Counts.Number(count)} access units follow")} an end of stream marker without a major sync, so {(count == 1 ? "it" : "they")} cannot be read; the first is at 0x{offset:X}.");
            }
            else if (_hasSynced)
            {
                HasGap = true;
                _isGapPending = true;
                if (_sync is { UnitSamples: > 0 } syncInForce)
                {
                    AddLostToRun(syncInForce.UnitSamples);
                }

                LoseUnit(memory, offset, _sync);
                Findings.Add(Severity.Warning, "truehd.units-after-damage", () => Nodes.Unit(records, index), count =>
                    $"{(count == 1 ? "An access unit follows" : $"{Counts.Number(count)} access units follow")} damage and carry no major sync, so the stream cannot be read until the next major sync, at the first of them at 0x{offset:X}.");
            }
            else
            {
                LeadingUnits++;
                Findings.Add(Severity.Info, "truehd.units-before-major-sync", () => Nodes.Unit(records, index), count =>
                    $"{(count == 1 ? "An access unit comes" : $"{Counts.Number(count)} access units come")} before the first major sync, so the number of substreams and the sampling rate are not known; {(count == 1 ? "it is" : "they are")} skipped, as in a stream cut out of a longer one.");
            }

            return;
        }

        bool isUnreadable = false;
        bool isUnsupported = false;
        byte syncLength = 0;
        if (layout.HasSync)
        {
            status |= UnitStatus.HasSync;
            syncLength = (byte)(layout.Sync?.Length ?? MajorSync.MinLength);
            if (layout.Sync is { } sync)
            {
                SyncUnits++;
                if (!sync.IsCrcValid)
                {
                    status |= UnitStatus.SyncCrcFails;
                    SyncCrcFailures++;
                    ushort stored = sync.StoredCrc;
                    ushort computed = sync.ComputedCrc;
                    Findings.Add(Severity.Warning, "truehd.major-sync-crc-mismatch", () => Nodes.MajorSyncOf(records, index), count =>
                        $"The major sync at 0x{offset + 4:X} has the CRC 0x{stored:X4}, but 0x{computed:X4} is computed over it{(count > 1 ? $"; {Counts.Number(count - 1)} more major syncs differ" : string.Empty)}; the unit cannot be read.");
                }

                if (sync.Problem != SyncProblem.None)
                {
                    status |= UnitStatus.SyncInvalid;
                    SyncProblem problem = sync.Problem;
                    Findings.Add(Severity.Warning, "truehd.major-sync-invalid", () => Nodes.MajorSyncOf(records, index), count =>
                        $"The major sync at 0x{offset + 4:X} {DescribeSync(problem)}{(count > 1 ? $"; {Counts.Number(count - 1)} more major syncs have the same fault" : string.Empty)}; the unit cannot be read.", problem.ToString());
                }
            }
            else
            {
                status |= UnitStatus.SyncInvalid;
                Findings.Add(Severity.Warning, "truehd.major-sync-invalid", () => Nodes.MajorSyncOf(records, index), count =>
                    $"The major sync at 0x{offset + 4:X} is cut short by the end of its unit{(count > 1 ? $"; {Counts.Number(count - 1)} more major syncs are" : string.Empty)}.", nameof(SyncProblem.TooShort));
            }

            isUnreadable = layout.Sync is not { IsUsable: true };
            if (layout.Sync is { IsUsable: true } usable)
            {
                if (usable.IsUnsupported)
                {
                    // MLP with channel groups at different sampling rates: not damage, but not read either (no unit of it is walked, decoded or counted).
                    status |= UnitStatus.Unsupported;
                    isUnreadable = true;
                    isUnsupported = true;
                    Findings.Add(Severity.Info, "truehd.unsupported", () => Nodes.MajorSyncOf(records, index), count =>
                        $"The major sync at 0x{offset + 4:X} gives the two MLP channel groups different sampling rates, which the analyzer does not read; FFmpeg's decoder does not support it either{(count > 1 ? $"; {Counts.Number(count - 1)} more major syncs do the same" : string.Empty)}. The unit and the ones after it, up to the next major sync the analyzer reads, are not read.", "group rates");
                }
                else
                {
                    NewSync(usable, offset, index);
                }
            }
        }

        if (isCut)
        {
            status |= UnitStatus.Cut;
            isUnreadable = true;
            ReportCut(index, offset, bytes.Length, length);
        }
        else if (!isUnreadable)
        {
            UnitProblems problems = layout.Problems & ~UnitProblems.Sync;
            if (layout.IsDirectoryRead)
            {
                ParityChecked++;
                if ((problems & UnitProblems.Parity) != 0)
                {
                    ParityFailures++;
                    status |= UnitStatus.ParityFails;
                    Findings.Add(Severity.Warning, "truehd.parity-mismatch", () => Nodes.Unit(records, index), count =>
                        $"The parity of the unit header and substream directory of the access unit at 0x{offset:X} does not come out right{(count > 1 ? $"; {Counts.Number(count - 1)} more access units differ" : string.Empty)}; the unit cannot be read.");
                }
            }

            UnitProblems directory = problems & ~UnitProblems.Parity;
            if (directory != UnitProblems.None)
            {
                status |= UnitStatus.DirectoryInvalid;
                foreach (UnitProblems flag in Enum.GetValues<UnitProblems>().Where(f => f != UnitProblems.None && (directory & f) != 0))
                {
                    UnitProblems problem = flag;
                    Findings.Add(Severity.Warning, "truehd.directory-invalid", () => Nodes.Unit(records, index), count =>
                        $"The substream directory of the access unit at 0x{offset:X} {DescribeDirectory(problem)}{(count > 1 ? $"; {Counts.Number(count - 1)} more access units have the same fault" : string.Empty)}.", problem.ToString());
                }
            }

            isUnreadable = problems != UnitProblems.None;
        }

        UnitStatus overall = status;
        bool isReadable = !isUnreadable;
        int outSamples = 0;
        int heldSamples = 0;
        bool isDamaged = false;
        UnitDetail? detail = null;
        MajorSync? current = _sync;
        bool isWalked = false;
        int stereoCoding = -1;
        int filterOrder = -1;
        if (isReadable && current is { } active)
        {
            SubstreamsRead read = ReadSubstreams(memory, offset, index, layout, active, overall);
            (isReadable, outSamples, heldSamples, isDamaged, isWalked, overall, detail) = (read.IsReadable, read.OutSamples, read.HeldSamples, read.IsDamaged, read.IsWalked, read.Status, read.Detail);
            isUnsupported = read.IsUnsupported;
            stereoCoding = read.StereoCoding;
            filterOrder = read.FilterOrder;
        }

        // A unit that cannot be read leaves the substreams' state behind: the stream is read again from the next major sync.
        if (!isReadable)
        {
            Desync();
            UnreadableUnits++;
            HasGap = true;
            if (isUnsupported)
            {
                UnsupportedUnits++;
                overall |= UnitStatus.Unsupported;
            }

            _isAfterUnsupported = isUnsupported;
            if (isUnsupported)
            {
                _isAfterEndOfStream = false;
            }

            if (current is not null)
            {
                _isGapPending = true;
            }
        }

        if (isCut && isRecorded)
        {
            R.CutLengths[index] = bytes.Length;
        }

        if (isReadable && (overall & UnitStatus.HasEndOfStream) != 0)
        {
            // After an end of stream marker the stream continues only at a major sync.
            Desync();
            _isAfterEndOfStream = true;
            _isAfterUnsupported = false;
        }

        Units++;
        // A unit that is cut or breaks the syntax is lost whole: it declares the samples of the sync in force (units that use what the analyzer
        // leaves aside, and the ones before the first sync, are not counted).
        int lostSamples = !isReadable && !isUnsupported && current is { UnitSamples: > 0 } known ? known.UnitSamples : 0;
        if (_hasSynced)
        {
            long counted = isReadable ? outSamples : current?.UnitSamples ?? 0;
            Figure(offset, length, counted, bytes.Length, current?.SampleRate ?? 0, isReadable ? outSamples : lostSamples, lostSamples > 0, isReadable ? stereoCoding : -1, isReadable ? filterOrder : -1);
        }

        if (AddEntry(new Entry { Kind = EntryKind.Unit, Status = overall, Offset = offset, Header = header, SyncLength = syncLength }, bytes.Length))
        {
            Store(index, memory, layout, detail, overall, isReadable, current);
        }

        if (isReadable)
        {
            if (Session is null && current is { } start)
            {
                StartSession(start);
            }

            if (Session is { IsDecoding: true } session && !_isDecodePaused)
            {
                records.DecodingIndex = isRecorded ? index : -1;
                session.Decode(new CodedFrame(new MappedBytes(memory, offset), Nodes.UnitName, FirstSample, outSamples)
                {
                    IsDamaged = isDamaged,
                    FailsChecksum = failsContainerCheck || (overall & UnitStatus.CheckFails) != 0,
                    FollowsGap = (overall & UnitStatus.FollowsGap) != 0 || _isDecodeResumed,
                    IsWalked = isWalked,
                });
                _isDecodeResumed = false;
            }
            else if (Session is { IsDecoding: true } paused && outSamples > 0)
            {
                // The decoder does not follow a change of the stream's format: the stretch is handed as unreadable units, so that its samples are lost ones of the measurements.
                paused.Decode(new CodedFrame(new MappedBytes(ReadOnlyMemory<byte>.Empty, offset), Nodes.UnitName, FirstSample, outSamples) { IsUnreadable = true });
            }

            if (current is { } counting)
            {
                _samplesByRate[counting.SampleRate] = _samplesByRate.GetValueOrDefault(counting.SampleRate) + outSamples;
            }

            FirstSample += outSamples;
            Samples += outSamples;
            CodedSamples += heldSamples;
        }
        else if (lostSamples > 0)
        {
            LoseUnit(memory, offset, current);
        }
        else if (Session is { IsDecoding: true } failing && !_isDecodePaused)
        {
            failing.Decode(new CodedFrame(new MappedBytes(memory, offset), Nodes.UnitName, FirstSample, 0) { IsUnreadable = true, IsDamaged = true });
        }
    }

    // Counts a unit that is lost as the samples of the sync in force: the decoding session gets it as an unreadable unit that spans them, so
    // that the decoded stream has a gap there.
    private void LoseUnit(ReadOnlyMemory<byte> memory, long offset, MajorSync? sync)
    {
        if (sync is not { UnitSamples: > 0 } counting)
        {
            return;
        }

        int samples = counting.UnitSamples;
        CodedSamples += samples;
        LostSamples += samples;
        Samples += samples;
        _samplesByRate[counting.SampleRate] = _samplesByRate.GetValueOrDefault(counting.SampleRate) + samples;
        if (Session is { IsDecoding: true } session)
        {
            session.Decode(new CodedFrame(new MappedBytes(memory, offset), Nodes.UnitName, FirstSample, samples) { IsUnreadable = true, IsDamaged = true });
        }
        else if (Session is null)
        {
            // The session starts with the first readable unit, which hands it these.
            _unheard = (_unheard.Units + 1, _unheard.Samples == 0 ? FirstSample : _unheard.First, _unheard.Samples + samples, _unheard.Samples == 0 ? offset : _unheard.Offset);
        }

        FirstSample += samples;
    }

    private static string DescribeSync(SyncProblem problem) => problem switch
    {
        SyncProblem.BitDepth => "states a bit depth for the first channel group that MLP does not define",
        SyncProblem.GroupDepths => "gives the second channel group more bits than the first",
        SyncProblem.Rate => "states a sampling rate code that gives no rate or one above 192 kHz",
        SyncProblem.SubstreamCount => "states a substream count of 0, or more than the format allows (4 for Dolby TrueHD, 2 for MLP)",
        _ => "is damaged",
    };

    private static string DescribeDirectory(UnitProblems problem) => problem switch
    {
        UnitProblems.DirectoryTooLong => "runs past the end of the unit",
        UnitProblems.ExtraWordInMlp => "has an entry with an extra word in an MLP stream, which MLP does not allow",
        UnitProblems.NonRestartBit => "has a non-restart bit that is not 0 in a unit with a major sync and 1 in a unit without",
        UnitProblems.EndDecreases => "has a substream that ends before the one before it",
        UnitProblems.EndPastUnit => "has a substream that ends past the end of the unit",
        _ => "is damaged",
    };

    private void CheckSixteenChannels(SixteenChannelMeaning meaning, long offset, int index)
    {
        Records records = R;
        string At(int count) => count > 1 ? $"; {Counts.Number(count - 1)} more major syncs do too" : string.Empty;
        if (meaning.Illegal is { } illegal)
        {
            Findings.Add(Severity.Warning, "truehd.sixteen-channel-invalid", () => Nodes.MajorSyncOf(records, index), count =>
                $"The major sync at 0x{offset + 4:X} states {illegal} for its 16-channel presentation, which the format does not allow{At(count)}.", "value");
        }

        if (meaning.Reserved is { } reserved)
        {
            Findings.Add(Severity.Info, "truehd.sixteen-channel-reserved", () => Nodes.MajorSyncOf(records, index), count =>
                $"The major sync at 0x{offset + 4:X} has {reserved} in the channel meaning of its 16-channel presentation, a value the format reserves{At(count)}.");
        }

        if (meaning.IsCut)
        {
            Findings.Add(Severity.Warning, "truehd.sixteen-channel-length", () => Nodes.MajorSyncOf(records, index), count =>
                $"The extension of the major sync at 0x{offset + 4:X} is too short for the channel meaning of its 16-channel presentation{At(count)}.");
        }

        if (meaning.DoesNotAddUp)
        {
            (int channels, int speakers, int spatial, int objects) = (meaning.Channels!.Value, meaning.SpeakerChannels!.Value, meaning.SpatialFormatChannels!.Value, meaning.DynamicObjects!.Value);
            Findings.Add(Severity.Warning, "truehd.sixteen-channel-invalid", () => Nodes.MajorSyncOf(records, index), count =>
                $"The major sync at 0x{offset + 4:X} states {Counts.Number(channels)} channels for its 16-channel presentation, but its fields name {speakers} speaker, {spatial} Intermediate Spatial Format and {objects} dynamic object channels{At(count)}.", "count");
        }
    }

    private void NewSync(MajorSync sync, long offset, int index)
    {
        Records records = R;
        if (_sync is { } before && !before.SameStreamAs(sync))
        {
            bool isFollowed = before.RateCode == sync.RateCode && before.SubstreamCount == sync.SubstreamCount && before.IsTrueHd == sync.IsTrueHd;
            if (isFollowed)
            {
                Findings.Add(Severity.Info, "truehd.stream-parameters-change", () => Nodes.MajorSyncOf(records, index), count =>
                    $"The major sync at 0x{offset + 4:X} changes the stream's channel assignments or bit depth from the earlier ones{(count > 1 ? $"; {Counts.Number(count - 1)} more major syncs change the stream's parameters" : string.Empty)}; the decoder goes on while the channel count stays the same, and the lossless check at the sync is not compared.", "layout");
            }
            else
            {
                string effect = _sessionSync is not { } opened
                    ? "the decoder has not started, and opens at the first unit it can read from there on"
                    : opened.RateCode != sync.RateCode || opened.SubstreamCount != sync.SubstreamCount || opened.IsTrueHd != sync.IsTrueHd
                        ? "the decoder does not follow such a change, so the audio of the stretch from this sync on is not decoded"
                        : "the decoder was opened with these parameters and goes on";
                Findings.Add(Severity.Info, "truehd.stream-parameters-change", () => Nodes.MajorSyncOf(records, index), count =>
                    $"The major sync at 0x{offset + 4:X} changes the stream's format, sampling rate or substream count from the earlier ones{(count > 1 ? $"; {Counts.Number(count - 1)} more major syncs change the stream's parameters" : string.Empty)}; {effect}, and the duration counts each stretch at its own sampling rate.", "format");
            }
        }

        // What the syncs state, for the stream's claims; a sync whose checksum fails adds nothing.
        if (sync.IsTrueHd && sync.IsCrcValid)
        {
            Dialogue.Add(sync);
            if (sync.HasSixteenChannelMeaning)
            {
                CheckSixteenChannels(SixteenChannels.Add(sync), offset, index);
            }
        }

        if (_firstSync is null)
        {
            _firstSync = sync;
            Records.StreamRate = sync.SampleRate;
            Records.IsMlp = !sync.IsTrueHd;
        }

        if (sync.Signature != 0xB752)
        {
            int signature = sync.Signature;
            Findings.Add(Severity.Info, "truehd.unexpected-value", () => Nodes.MajorSyncOf(records, index), count =>
                $"The major sync at 0x{offset + 4:X} has the signature 0x{signature:X4}, but Encspect's test files have 0xB752 (apart from one crafted to differ){(count > 1 ? $"; {Counts.Number(count - 1)} more major syncs differ" : string.Empty)}; the analyzer does not use the signature.", "signature");
        }

        if (sync.IsTrueHd && sync.SubstreamCount > 3 && !sync.IsSubstreamInfoPermitted)
        {
            int info = sync.SubstreamInfo;
            int extended = sync.ExtendedSubstreamInfo;
            Findings.Add(Severity.Info, "truehd.unexpected-value", () => Nodes.MajorSyncOf(records, index), count =>
                $"The major sync at 0x{offset + 4:X} has the substream info 0x{info:X2}, which Dolby TrueHD (MLP), High-level bitstream description, 7 February 2018, section 4.2, does not permit with the extended substream info {extended} in a stream of more than three substreams{(count > 1 ? $"; {Counts.Number(count - 1)} more major syncs do the same" : string.Empty)}.", "substream info");
        }

        if (sync.SignalsAtmos && !SignalsAtmos)
        {
            SignalsAtmos = true;
            Findings.Add(Severity.Info, "truehd.atmos-signaled", () => Nodes.MajorSyncOf(records, index), _ =>
                "The stream has four substreams and bit 7 of its substream info set, which is how FFmpeg recognizes Dolby Atmos. The first three substreams are read; the fourth, which FFmpeg does not decode either, is checked against the directory and by its parity byte and CRC-8, and not read.");
        }

        if (_sessionSync is { } started)
        {
            bool differs = started.RateCode != sync.RateCode || started.SubstreamCount != sync.SubstreamCount || started.IsTrueHd != sync.IsTrueHd;
            _isDecodeResumed |= _isDecodePaused && !differs;
            _isDecodePaused = differs;
        }

        // A stretch of the stream that follows a change cannot be compared with what came before it: the check at this sync closes no interval.
        if (_sync is { } previous && !previous.SameStreamAs(sync))
        {
            Array.Clear(_isIntervalOpen);
        }

        _sync = sync;
        _count = sync.SubstreamCount;
        _isMlp = !sync.IsTrueHd;
        _isSynced = true;
        _hasSynced = true;
        _isAfterEndOfStream = false;
        _isAfterUnsupported = false;
        for (int k = 0; k < ParsedSubstreams; k++)
        {
            _listSizes[k] = Presentation.MaxListSize(sync, k, sync.SubstreamCount);
        }

        foreach (SubstreamState state in _states)
        {
            state.Forget();
        }
    }

    // What reading the substreams of a unit gave. IsUnsupported: the unit cannot be read because of what the analyzer leaves aside, and of nothing else.
    private readonly record struct SubstreamsRead(bool IsReadable, int OutSamples, int HeldSamples, bool IsDamaged, bool IsWalked, UnitStatus Status, UnitDetail? Detail, bool IsUnsupported, int StereoCoding, int FilterOrder);

    private SubstreamsRead ReadSubstreams(ReadOnlyMemory<byte> memory, long offset, int index, UnitLayout layout, MajorSync sync, UnitStatus status)
    {
        ReadOnlySpan<byte> bytes = memory.Span;
        Records records = R;
        int n = sync.UnitSamples;
        int count = layout.SubstreamCount;
        int read = Math.Min(count, ParsedSubstreams);
        bool isFull = index < FullUnitLimit && _fullBytes + bytes.Length <= MaxFullBytes;
        SubstreamState[]? snapshot = null;
        if (isFull)
        {
            snapshot = new SubstreamState[read];
            for (int k = 0; k < read; k++)
            {
                snapshot[k] = _states[k].Clone();
            }
        }

        SampleBuffers lent = default;
        if (LendsBuffers && Session is { IsDecoding: true } session)
        {
            lent = session.Lend(n, ParsedSubstreams * SubstreamReader.PlanesPerSubstream);
            for (int k = 0; k < read && !lent.IsEmpty; k++)
            {
                lent.Narrow.Slice(((k * SubstreamReader.PlanesPerSubstream) + SubstreamReader.BypassPlane) * n, SubstreamReader.MaxBypassPlanes * n).Clear();
            }
        }

        bool isReadable = true;
        int stereoCoding = -1;
        int filterOrder = -1;
        bool isDamaged = false;
        bool hasUnsupportedFault = false;
        bool hasDamageFault = false;
        Span<int> pending = stackalloc int[ParsedSubstreams];
        var verdicts = new byte[count];
        for (int k = 0; k < count; k++)
        {
            DirectoryEntry entry = layout.Entries[k];
            ReadOnlySpan<byte> data = bytes[entry.Start..entry.Stop];
            bool hasCheck = entry.HasCheckData;
            byte verdict = 0;
            if (hasCheck)
            {
                verdict |= 8;
                if (data.Length < 2)
                {
                    if (k < ParsedSubstreams)
                    {
                        isReadable = false;
                        hasDamageFault = true;
                        SubstreamFaultFinding(index, k, offset, SubstreamFault.CheckData);
                        _walks[k] = null;
                        verdicts[k] = verdict;
                        _states[k].Forget();
                        _isIntervalOpen[k] = false;
                        continue;
                    }

                    // The fourth substream is not read, so the unit stays readable.
                    int unread = k;
                    Findings.Add(Severity.Warning, "truehd.substream-end-invalid", () => Nodes.SubstreamOf(records, index, unread), count2 =>
                        $"Substream {unread} of the access unit at 0x{offset:X} is too short for its parity byte and CRC-8, which are not compared{(count2 > 1 ? $"; {Counts.Number(count2 - 1)} more substreams are" : string.Empty)}.", "fourth substream check data");
                }
                else
                {
                    // The fourth substream has the same parity byte and CRC-8 as the others (Dolby TrueHD (MLP), High-level bitstream description, 7 February 2018,
                    // sections 3.3 and 4.6). Its audio is not decoded, so a failure there withholds nothing and marks no other substream.
                    bool isDecoded = k < ParsedSubstreams;
                    ReadOnlySpan<byte> body = data[..^2];
                    bool isParityValid = Checks.SubstreamParityHolds(body, data[^2]);
                    bool isCrcValid = body.Length > 0 && Checks.Substream(body) == data[^1];
                    verdict |= (byte)((isParityValid ? 1 : 0) | (isCrcValid ? 2 : 0));
                    SubstreamChecked++;
                    if (!isParityValid || !isCrcValid)
                    {
                        SubstreamsFailing++;
                    }

                    if (!isParityValid)
                    {
                        SubstreamParityFailures++;
                        if (isDecoded)
                        {
                            status |= UnitStatus.CheckFails;
                            isDamaged = true;
                        }

                        int substream = k;
                        Findings.Add(Severity.Warning, "truehd.substream-parity-mismatch", () => Nodes.SubstreamOf(records, index, substream), count2 =>
                            $"The parity byte of substream {substream} of the access unit at 0x{offset:X} does not make the XOR of the substream's bytes 0xA9{(count2 > 1 ? $"; {Counts.Number(count2 - 1)} more substreams differ" : string.Empty)}.");
                    }

                    if (!isCrcValid)
                    {
                        SubstreamCrcFailures++;
                        if (isDecoded)
                        {
                            status |= UnitStatus.CheckFails;
                            isDamaged = true;
                        }

                        int substream = k;
                        Findings.Add(Severity.Warning, "truehd.substream-crc-mismatch", () => Nodes.SubstreamOf(records, index, substream), count2 =>
                            $"The CRC-8 of substream {substream} of the access unit at 0x{offset:X} differs from the one computed over the substream's bytes{(count2 > 1 ? $"; {Counts.Number(count2 - 1)} more substreams differ" : string.Empty)}.");
                    }
                }
            }
            else
            {
                SubstreamsWithoutCheck++;
                if (k < ParsedSubstreams)
                {
                    DecodedSubstreamsWithoutCheck++;
                }
            }

            _walks[k] = null;
            if (k >= ParsedSubstreams)
            {
                verdicts[k] = verdict;
                continue;
            }

            ReadOnlySpan<byte> content = hasCheck && data.Length >= 2 ? data[..^2] : hasCheck ? default : data;
            Span<int> planes = lent.IsEmpty ? default : lent.Narrow.Slice(k * SubstreamReader.PlanesPerSubstream * n, SubstreamReader.PlanesPerSubstream * n);
            SubstreamState state = _states[k];
            WalkResult walk = SubstreamWalk.Run(state, content, hasCheck, !sync.IsTrueHd, n, _listSizes[k], planes, n);
            _walks[k] = walk;
            verdicts[k] = verdict;
            if (k == 0 && walk.IsRead)
            {
                // The coding is worked out where the matrices change, not in every unit.
                if (state.HasNewMatrices)
                {
                    state.StereoCoding = StereoCodings.Classify(state);
                    state.HasNewMatrices = false;
                }

                stereoCoding = state.StereoCoding;
                filterOrder = HighestFilterOrder(state);
            }

            if (!walk.IsRead)
            {
                isReadable = false;
                hasUnsupportedFault |= SubstreamFaults.IsUnsupported(walk.Fault);
                hasDamageFault |= !SubstreamFaults.IsUnsupported(walk.Fault);
                state.Forget();
                _isIntervalOpen[k] = false;
                SubstreamFaultFinding(index, k, offset, walk.Fault);
                continue;
            }

            foreach (RestartHeader restart in walk.Restarts)
            {
                RestartHeaders++;
                if (!restart.IsCrcValid)
                {
                    RestartCrcFailures++;
                    status |= UnitStatus.RestartCrcFails;
                    isDamaged = true;
                    int substream = k;
                    byte stored = restart.StoredCrc;
                    byte computed = restart.ComputedCrc;
                    Findings.Add(Severity.Warning, "truehd.restart-header-crc-mismatch", () => Nodes.SubstreamOf(records, index, substream), count2 =>
                        $"The restart header in substream {substream} of the access unit at 0x{offset:X} has the CRC-8 0x{stored:X2}, but 0x{computed:X2} is computed over it{(count2 > 1 ? $"; {Counts.Number(count2 - 1)} more restart headers differ" : string.Empty)}.");
                }
                else
                {
                    verdict |= 4;
                    verdicts[k] = verdict;
                }

                if (_isIntervalOpen[k])
                {
                    LosslessStored[k]++;
                }

                _isIntervalOpen[k] = true;
                if (pending[k] == 0)
                {
                    pending[k] = restart.LastMatrixChannel + 1;
                }

                CheckAssignments(sync, k, count, restart, index, offset);
                if (isReadable)
                {
                    // A lower substream that could not be read has no channels to count.
                    CheckChannels(k, restart, index, offset);
                }
            }

            if (walk.Tail.HasEndOfStream)
            {
                _isIntervalOpen[k] = false;
                status |= UnitStatus.HasEndOfStream;
            }

            Notes(walk, k, index, offset, sync);
        }

        int outSamples = 0;
        int heldSamples = 0;
        var extraData = ExtraDataKind.None;
        if (isReadable)
        {
            // The first restart header of a unit that could be read names a presentation, as the decoder's first does.
            // Only those of the substreams the stream info follows: a later sync with more substreams adds none.
            int named = Math.Min(read, SessionSubstreams > 0 ? SessionSubstreams : Math.Min(_firstSync?.SubstreamCount ?? 0, ParsedSubstreams));
            for (int k = 0; k < named; k++)
            {
                if (_presentationChannels[k] == 0)
                {
                    _presentationChannels[k] = pending[k];
                }
            }

            WalkResult top = _walks[read - 1]!;
            outSamples = top.OutputSamples;
            heldSamples = top.Samples;
            if (top.IsDropMoreThanHeld)
            {
                int dropped = top.Tail.DroppedSamples;
                int held = top.Samples;
                Findings.Add(Severity.Info, "truehd.unit-short", () => Nodes.SubstreamOf(records, index, read - 1), _ =>
                    $"The end of stream marker in the access unit at 0x{offset:X} drops {Counts.Of(dropped, "sample", "samples")}, more than the {Counts.Number(held)} the unit holds.", "drops");
            }

            for (int k = 0; k < read - 1; k++)
            {
                if (_walks[k]!.Samples != top.Samples)
                {
                    int substream = k;
                    int samples = _walks[k]!.Samples;
                    int topSamples = top.Samples;
                    Findings.Add(Severity.Info, "truehd.unit-short", () => Nodes.SubstreamOf(records, index, substream), _ =>
                        $"Substream {Counts.Number(substream)} of the access unit at 0x{offset:X} holds {Counts.Of(samples, "sample", "samples")}, but the highest substream read holds {Counts.Number(topSamples)}.", "differ");
                    break;
                }
            }

            if (top.Samples < n && !top.Tail.HasEndOfStream)
            {
                status |= UnitStatus.Short;
                int held = top.Samples;
                Findings.Add(Severity.Info, "truehd.unit-short", () => Nodes.Unit(records, index), _ =>
                    $"The access unit at 0x{offset:X} holds {Counts.Of(held, "sample", "samples")} of each channel, fewer than the {Counts.Number(n)} its sampling rate gives, and no end of stream marker ends the stream there.", "short");
            }

            if (layout.TrailingBytes > 0)
            {
                int trailing = layout.TrailingBytes;
                // The description covers Dolby TrueHD's syntax only: MLP's bytes after the last substream stay unexplained.
                extraData = sync.IsTrueHd ? Checks.ExtraData(bytes.Slice(layout.Length - trailing, trailing)) : ExtraDataKind.None;
                if (extraData is ExtraDataKind.Data or ExtraDataKind.DataParityFails)
                {
                    ExtraDataChecked++;
                }

                if (extraData == ExtraDataKind.DataParityFails)
                {
                    ExtraDataFailures++;
                    Findings.Add(Severity.Warning, "truehd.extra-data-parity-mismatch", () => Nodes.Unit(records, index), count =>
                        $"The parity byte of the EXTRA_DATA of the access unit at 0x{offset:X} differs from the one computed over its data and padding{(count > 1 ? $"; {Counts.Number(count - 1)} more access units differ" : string.Empty)}.");
                }

                if (extraData == ExtraDataKind.None)
                {
                    Findings.Add(Severity.Info, "truehd.unexpected-value", () => Nodes.Unit(records, index), _ =>
                        $"{Counts.Of(trailing, "byte", "bytes")} at the end of the access unit at 0x{offset:X} belong to no substream.", "trailing bytes");
                }
            }
        }
        else
        {
            status |= UnitStatus.SubstreamFault;
        }

        UnitDetail? detail = null;
        if (isFull)
        {
            _fullBytes += bytes.Length;
            detail = new UnitDetail
            {
                Store = R.Store.Add(bytes),
                Kept = bytes.Length,
                IsFull = true,
                KnownCount = count,
                KnownIsMlp = !sync.IsTrueHd,
                States = snapshot,
                Verdicts = verdicts,
                IsReadable = isReadable,
                ExtraData = extraData,
                InForce = sync,
            };
        }
        else if (verdicts.Length > 0)
        {
            detail = new UnitDetail { Verdicts = verdicts, IsReadable = isReadable, ExtraData = extraData, KnownCount = count, KnownIsMlp = !sync.IsTrueHd, InForce = sync };
        }

        bool isWalked = isReadable && !lent.IsEmpty;
        return new SubstreamsRead(isReadable, outSamples, heldSamples, isDamaged, isWalked, status, detail, hasUnsupportedFault && !hasDamageFault, stereoCoding, filterOrder);
    }

    // Stores what the nodes of a unit are built from.
    private void Store(int index, ReadOnlyMemory<byte> memory, UnitLayout layout, UnitDetail? detail, UnitStatus status, bool isReadable, MajorSync? inForce)
    {
        if (detail is { IsFull: true })
        {
            R.Details[index] = detail;
            return;
        }

        if ((status & UnitStatus.HasSync) == 0 || _sparseUnits >= SparseUnitLimit || _sparseBytes >= MaxSparseBytes || !layout.IsDirectoryRead)
        {
            return;
        }

        byte[] pieces = Compact(memory.Span, layout);
        _sparseBytes += pieces.Length;
        _sparseUnits++;
        R.Details[index] = new UnitDetail
        {
            Store = R.Store.Add(pieces),
            Kept = pieces.Length,
            IsFull = false,
            KnownCount = layout.SubstreamCount,
            KnownIsMlp = layout.IsMlp,
            Verdicts = detail?.Verdicts ?? [],
            IsReadable = isReadable,
            ExtraData = detail?.ExtraData ?? ExtraDataKind.None,
            InForce = layout.Sync is { IsUsable: true } own ? own : inForce,
        };
    }

    // The pieces of a unit that nodes without its blocks need: everything up to the end of the directory, and the first and last bytes of each
    // substream, as runs of (offset, length, bytes).
    internal static byte[] Compact(ReadOnlySpan<byte> unit, UnitLayout layout)
    {
        var runs = new List<(int Start, int End)> { (0, Math.Min(unit.Length, layout.DataStart)) };
        for (int k = 0; k < layout.SubstreamCount; k++)
        {
            DirectoryEntry e = layout.Entries[k];
            int length = e.Stop - e.Start;
            if (length <= 0)
            {
                continue;
            }

            if (length <= HeadBytes + 2)
            {
                runs.Add((e.Start, e.Stop));
            }
            else
            {
                runs.Add((e.Start, e.Start + HeadBytes));
                runs.Add((e.Stop - 2, e.Stop));
            }
        }

        // The first word and the parity byte of the bytes after the last substream (EXTRA_DATA).
        if (layout.TrailingBytes >= 2)
        {
            int from = layout.Length - layout.TrailingBytes;
            runs.Add((from, from + 2));
            runs.Add((layout.Length - 1, layout.Length));
        }

        var result = new List<byte>();
        foreach ((int rawStart, int rawEnd) in runs)
        {
            int start = Math.Min(rawStart, unit.Length);
            int end = Math.Min(rawEnd, unit.Length);
            if (end <= start)
            {
                continue;
            }

            result.Add((byte)(start >> 8));
            result.Add((byte)start);
            result.Add((byte)((end - start) >> 8));
            result.Add((byte)(end - start));
            result.AddRange(unit[start..end].ToArray());
        }

        return [.. result];
    }

    // The bytes of each substream's start that a restart header's nodes need: the header at bit 2 takes at most 24.
    internal const int HeadBytes = 32;

    private void StartSession(MajorSync sync)
    {
        int read = Math.Min(_count, ParsedSubstreams);
        int top = read - 1;
        SubstreamState state = _states[top];
        if (!state.HasRestart)
        {
            return;
        }

        SessionSubstreams = read;
        _sessionSync = sync;
        Session = _context.StartDecoding(sync.IsTrueHd ? TrueHdCodecParser.TrueHdId : TrueHdCodecParser.MlpId, new DecodeSetup
        {
            Stream = Stream,
            Channels = state.LastMatrixChannel + 1,
            BitsPerSample = sync.BitDepth,
        });
        int unitSamples = _unheard.Units == 0 ? 0 : (int)(_unheard.Samples / _unheard.Units);
        for (long i = 0; i < _unheard.Units && Session.IsDecoding; i++)
        {
            Session.Decode(new CodedFrame(new MappedBytes(ReadOnlyMemory<byte>.Empty, _unheard.Offset), Nodes.UnitName, _unheard.First + (i * unitSamples), unitSamples)
            {
                IsUnreadable = true,
                IsDamaged = true,
            });
        }
    }

    private void SubstreamFaultFinding(int index, int k, long offset, SubstreamFault fault)
    {
        Records records = R;
        bool isUnsupported = SubstreamFaults.IsUnsupported(fault);
        string code = fault switch
        {
            SubstreamFault.NoRestartHeader => "truehd.substream-without-restart-header",
            SubstreamFault.RestartSync or SubstreamFault.MlpNoiseType or SubstreamFault.ChannelRange or SubstreamFault.MatrixChannelLimit or SubstreamFault.ChannelAssignment => "truehd.restart-header-invalid",
            SubstreamFault.UnsupportedMatrixChannels or SubstreamFault.UnsupportedNegativeShift => "truehd.unsupported",
            SubstreamFault.BlockSize or SubstreamFault.MatrixCount or SubstreamFault.MatrixChannel or SubstreamFault.FractionalBits or SubstreamFault.TooManyReads or SubstreamFault.FilterOrder
                or SubstreamFault.CoefficientBits or SubstreamFault.FirState or SubstreamFault.OrderSum or SubstreamFault.ShiftsDiffer or SubstreamFault.LsbCount => "truehd.parameters-invalid",
            SubstreamFault.EndOfStreamMarker or SubstreamFault.LengthMismatch or SubstreamFault.CheckData => "truehd.substream-end-invalid",
            _ => "truehd.block-invalid",
        };
        Severity severity = isUnsupported ? Severity.Info : Severity.Warning;
        Findings.Add(severity, code, () => Nodes.SubstreamOf(records, index, k), count =>
            $"Substream {k} of the access unit at 0x{offset:X} cannot be read: {SubstreamFaults.Describe(fault)}{(count > 1 ? $"; {Counts.Number(count - 1)} more substreams fail the same way" : string.Empty)}; the unit and the ones after it, up to the next major sync, are not read{(isUnsupported ? ", and that is not damage" : string.Empty)}.", fault.ToString());
    }

    // Findings about what a substream read says without breaking a rule: padding, reserved use and the block size check.
    private void Notes(WalkResult walk, int k, int index, long offset, MajorSync sync)
    {
        Records records = R;
        if (walk.Tail.HasPaddingBitsSet)
        {
            Findings.Add(Severity.Info, "truehd.unexpected-value", () => Nodes.SubstreamOf(records, index, k), _ =>
                $"The padding bits that bring the blocks of substream {k} of the access unit at 0x{offset:X} to a multiple of 16 bits are not all 0.", "padding bits");
        }

        if (walk.HasBlockSizeCheck)
        {
            Findings.Add(Severity.Info, "truehd.block-size-check", () => Nodes.SubstreamOf(records, index, k), _ =>
                walk.HasBlockSizeCheckMismatch
                    ? $"Substream {k} of the access unit at 0x{offset:X} carries the check data after its blocks, and a block's residuals do not end where it says. Only a file crafted for the analyzer's tests uses the check data, so its reading is unconfirmed."
                    : $"Substream {k} of the access unit at 0x{offset:X} carries the check data after its blocks. Only a file crafted for the analyzer's tests uses it, so its reading is unconfirmed.");
        }

        if (walk.ChangesMatricesAfterFirstBlock)
        {
            Findings.Add(Severity.Info, "truehd.parameters-change-within-unit", () => Nodes.SubstreamOf(records, index, k), _ =>
                $"A block after the first of substream {k} in the access unit at 0x{offset:X} changes the matrices, output shifts or quantizer step sizes. The analyzer applies the ones in force at the end of the unit to all its samples, as FFmpeg does; only a file crafted for the analyzer's tests changes them inside a unit, so this is unconfirmed.");
        }
    }

    private void CheckAssignments(MajorSync sync, int k, int count, RestartHeader restart, int index, long offset)
    {
        Records records = R;
        int channels = restart.LastMatrixChannel + 1;
        Speaker[]? list = Presentation.Resolve(sync, k, count, channels);
        int mask = 0;
        for (int m = 0; m < channels; m++)
        {
            mask |= 1 << restart.Assignment(m);
        }

        if (list is null || mask != (1 << channels) - 1)
        {
            string why = list is null
                ? $"none of the channel lists the major sync gives for substream {k} has {Counts.Of(channels, "channel", "channels")}"
                : "the matrix channels do not take each position of the list once";
            Findings.Add(Severity.Info, "truehd.channel-assignment", () => Nodes.SubstreamOf(records, index, k), _ =>
                $"The restart header in substream {k} of the access unit at 0x{offset:X} places {Counts.Of(channels, "channel", "channels")} in a channel list, but {why}; the channels are reported in the order of the matrix channels.");
        }
    }

    // What the restart header says about which channels are coded, which FFmpeg does not check: channels coded past the last matrix channel, and matrix
    // channels that no substream up to this one codes (a matrix may still make them).
    private void CheckChannels(int k, RestartHeader restart, int index, long offset)
    {
        Records records = R;
        Span<(int First, int Last)> lower = stackalloc (int, int)[ParsedSubstreams];
        int lowerCount = 0;
        for (int j = 0; j < k; j++)
        {
            if (_states[j].HasRestart)
            {
                lower[lowerCount++] = (_states[j].FirstChannel, _states[j].LastChannel);
            }
        }

        (bool isCodedPastMatrix, int uncoded) = ChannelProblems(restart, lower[..lowerCount]);
        if (isCodedPastMatrix)
        {
            int coded = restart.LastChannel;
            int last = restart.LastMatrixChannel;
            Findings.Add(Severity.Info, "truehd.unexpected-value", () => Nodes.SubstreamOf(records, index, k), _ =>
                $"The restart header in substream {k} of the access unit at 0x{offset:X} codes channels up to {coded}, past its last matrix channel {last}, which the presentation does not output.", "coded channels");
        }

        if (uncoded >= 0)
        {
            Findings.Add(Severity.Info, "truehd.unexpected-value", () => Nodes.SubstreamOf(records, index, k), _ =>
                $"Matrix channel {uncoded} of the presentation of substream {k} in the access unit at 0x{offset:X} is coded by none of the substreams up to it; only a matrix can give it a value.", "uncoded matrix channel");
        }
    }

    // Whether the header codes channels past its last matrix channel, and the first matrix channel that neither it nor the coded ranges of the lower
    // substreams cover, or -1.
    internal static (bool IsCodedPastMatrix, int UncodedChannel) ChannelProblems(in RestartHeader restart, ReadOnlySpan<(int First, int Last)> lower)
    {
        int uncoded = -1;
        for (int c = 0; c <= restart.LastMatrixChannel && uncoded < 0; c++)
        {
            bool isCoded = restart.FirstChannel <= c && c <= restart.LastChannel;
            foreach ((int first, int last) in lower)
            {
                isCoded |= first <= c && c <= last;
            }

            if (!isCoded)
            {
                uncoded = c;
            }
        }

        return (restart.LastChannel > restart.LastMatrixChannel, uncoded);
    }

    // The highest order of a coded channel's prediction filters in force, the FIR and IIR taps together (at most 8), -1 where no channel is coded.
    private static int HighestFilterOrder(SubstreamState state)
    {
        int highest = -1;
        for (int c = state.FirstChannel; c <= state.LastChannel && c < state.Coded.Length; c++)
        {
            highest = Math.Max(highest, state.Coded[c].FirOrder + state.Coded[c].IirOrder);
        }

        return highest;
    }

    // coded: the samples the unit really codes, none for a unit that cannot be read; samples is what the bitrate counts it over.
    private void Figure(long offset, int length, long samples, int available, int rate, long coded, bool isLost, int stereoCoding, int filterOrder)
    {
        Figures ??= new StreamFigures(Records.StreamRate > 0 ? Records.StreamRate : 48000);
        if (_runUnits > 0 && (rate != _runRate || _isRunEnding))
        {
            FlushRun();
        }

        _runRate = rate;
        if (_runUnits == 0)
        {
            _runOffset = offset;
            _runFirstFrame = Units;
        }

        _runUnits++;
        _runOrder = Math.Max(_runOrder, filterOrder);
        if (stereoCoding >= 0)
        {
            _runCodings[stereoCoding]++;
        }

        _runBits += available * 8L;
        _runSamples += samples;
        _runCoded += coded;
        ShortestUnit = Math.Min(ShortestUnit, available);
        LongestUnit = Math.Max(LongestUnit, available);
        // A unit that codes nothing ends its run, and trails it, so within a run the samples spread over the units that carry them.
        if (_runUnits == RunLength || coded == 0)
        {
            FlushRun();
        }
        else if (isLost)
        {
            // The units that wait for the next major sync after this one are lost too: they join its run, in the samples only.
            _isRunEnding = true;
        }
    }

    // The samples of a lost unit that is no unit of a run of its own: the run that is open, or the last one.
    private void AddLostToRun(long samples)
    {
        if (_runUnits > 0)
        {
            _runCoded += samples;
        }
        else
        {
            Figures?.AddCoded(samples);
        }
    }

    // isLast: the stream's end flushes what is left, a run of fewer units than the others.
    public void FlushRun(bool isLast = false)
    {
        if (_runUnits > 0)
        {
            Figures?.Add(_runOffset, _runBits, _runSamples, true, _runRate, isLast && !_isRunEnding && _runUnits < RunLength, _runFirstFrame, _runCoded, _runCodings, _runOrder);
        }

        Array.Clear(_runCodings);
        _runOrder = -1;

        _isRunEnding = false;
        _runUnits = 0;
        _runBits = 0;
        _runSamples = 0;
        _runCoded = 0;
    }
}
