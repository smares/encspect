using Encspect.Core;
using Encspect.Formats.MpegAudio.Mp3Pro;
using Encspect.Formats.MpegAudio.PlusV;
using Encspect.Formats.MpegAudio.Surround;

namespace Encspect.Formats.MpegAudio;

// The entropy pass and the feeding of the decoder (docs/design/lossy-decoders.md, "The parser and decoder split"). Every complete Layer III frame is walked while the
// frames are read: the walk reads the scalefactors and Huffman-coded values with the same code whether or not anything is decoded, and gives the coded bandwidth.
// A stream is the run of frames AddStreams will make of them (MpegHeader.IsSameStream); its session starts at its first audio frame, and the frames of Layers I and II
// are walked into the session's buffers only where it decodes.
public sealed partial class MpegAudioParser
{
    // The checksum the frames store (ISO/IEC 11172-3 2.4.1.4, 2.4.3.1 and Table B.5): it covers the header and the side information, or the allocation and scfsi, and no sample.
    internal const string FrameCrc = "frame CRC-16";
    internal const string SbrCrc = "SBR CRC-7";
    internal const string VbrxCrc = "VBRX CRC-16";
    internal const string SurroundCrc = "MP3 Surround CRC-12";

    internal const string Mp3ProCodecId = "mp3pro";
    internal const string PlusVCodecId = "mp3v";
    internal const string SurroundCodecId = "mp3surround";

    // The stream's first frame header, and a fifth byte where its free-format frames take the tables of their real bitrate (FreeKbps), which the header does not say.
    private static MappedBytes ConfigurationOf(StreamState state, long offset, MpegHeader header, long file)
    {
        var first = new byte[header.FreeKbps != 0 ? 5 : 4];
        state.Blocks.ReadInto(offset, first.AsSpan(0, 4));
        if (first.Length > 4)
        {
            first[4] = 1;
        }

        return new MappedBytes(first, file);
    }

    // What the feeding of one stream keeps.
    private sealed partial class DecodeFeed
    {
        private readonly Layer3Walker _walker = new();
        private readonly Layer12Scale _scale = new();
        private readonly byte[] _frame = new byte[8192];
        private readonly byte[] _mainData = new byte[8192 + (2 * Layer3Syntax.MaxReservoir)];

        public MpegHeader? Previous { get; set; }

        public bool IsSurroundAsCore { get; set; }

        public int Streams { get; private set; }

        public bool IsLimited { get; private set; }

        public bool PendingGap { get; set; }

        // The streams that start after a gap inside audio that runs on (a stream follows another, or a record of a .mpp is lost): what is missing may be their own frames,
        // so their decoders start as after a gap. Leading junk of a file is no such gap: it is what a file cut inside a frame starts with.
        private readonly HashSet<int> _afterGap = [];

        public IDecodeSession? Session { get; private set; }

        public Dictionary<int, IDecodeSession> Sessions { get; } = [];

        public Dictionary<int, IDecodeSession> Multilingual { get; } = [];

        public int StreamStart { get; private set; }

        public Node? StreamNode { get; private set; }

        public long Position { get; private set; }

        // The streams of MPEG-1 Layer II, which may carry the multichannel extension: they are fed after the whole file is read (DecodeDeferred), when the parser knows
        // whether it does, as their decoder's channel count is fixed when it starts.
        public List<(int Index, Node? Node)> Deferred { get; } = [];

        public bool IsDeferred { get; private set; }

        // The streams of MPEG-2 Layer III at a core rate mp3PRO takes: fed after the ancillary scan has decided their frames (DecodeCandidates), as mp3PRO or as plain MPEG audio.
        public List<(int Index, Node? Node)> Candidates { get; } = [];

        public bool IsCandidate { get; private set; }

        // A stream of MPEG-1 Layer III may be a full-rate MP3+V one, which only its first frames' ancillary data tell (docs/design/mp3v.md, "Detection"): the decoding waits for
        // that many of them, and then starts as plain MPEG audio with the frames held so far, or leaves the stream to DecodeCandidates.
        internal const int HeldFrames = PlusVScan.EvidenceFrames + 6;

        private bool _isUndecided;
        private int _held;

        // The first headers of the current stream and of the one before it.
        private MpegHeader? _startHeader;
        private int? _behindMp3Hd;
        private MpegHeader? _earlierStartHeader;

        // The first frames of all streams, and of those decoded as MP3 Surround (docs/design/mp3-surround.md, "The decision").
        private readonly List<int> _starts = [];
        private readonly HashSet<int> _surroundStarts = [];

        // Whether the stream that the frame belongs to is decoded as MP3 Surround.
        public bool IsDecodedAsSurround(int frame)
        {
            int at = _starts.BinarySearch(frame);
            at = at >= 0 ? at : ~at - 1;
            return at >= 0 && _surroundStarts.Contains(_starts[at]);
        }

        // Where the stream that the frame belongs to lies.
        public (long From, long To) OffsetsOfStream(StreamState state, int frame)
        {
            int at = _starts.BinarySearch(frame);
            at = at >= 0 ? at : ~at - 1;
            ChunkedList<Entry> frames = state.Build.Frames;
            return (frames[_starts[at]].Offset, at + 1 < _starts.Count ? frames[_starts[at + 1]].Offset : long.MaxValue);
        }

        // Whether the frame belongs to one of the streams that are decoded at all.
        public bool IsWithinStreamLimit(int frame)
        {
            int at = _starts.BinarySearch(frame);
            return (at >= 0 ? at : ~at - 1) < MaxStreams;
        }

        // The scan of the stream among the frames start to end where it is decoded as MP3 Surround.
        public SurroundScan? SurroundOf(StreamState state, int start, int end) =>
            _surroundStarts.Contains(start) ? state.Build.SurroundScans.FirstOrDefault(s => s.Records[0].Frame >= start && s.Records[0].Frame < end) : null;

        // The most frames of another stream that a damaged header leaves between the two parts of one.
        private const int MaximumSplitFrames = 2;

        // Where the stream that the frame belongs to starts.
        public int StartOf(int frame)
        {
            int at = _starts.BinarySearch(frame);
            return _starts[at >= 0 ? at : ~at - 1];
        }

        public void StartStream(StreamState state, int index, Node? node, MpegHeader header, bool isVbrHeader)
        {
            Settle(state, index);
            _starts.Add(index);
            // The first stream too: bytes before it that are no frame's can be its damaged first frames. A stream that starts with its VBR header frame starts whole.
            // A stream also starts after damage where the frame before it fails its CRC-16, or where it goes on as the stream two starts back after at most two frames of
            // another: a damaged header splits a stream so, and the decoder that starts here lacks the state that the lost frames would have left, as after lost sync.
            // A frame only cut short does not say so: a new stream cuts an intact one.
            bool isBack = _earlierStartHeader is { } earlier && header.IsSameStream(earlier) && index - StreamStart <= MaximumSplitFrames;
            bool followsDamage = index > 0 && (isBack || state.Build.Frames[index - 1] is { IsGap: false, FailsCrc: true });
            (_earlierStartHeader, _startHeader) = (_startHeader, header);
            bool isAfterGap = !isVbrHeader && (followsDamage || (PendingGap && !FollowsPadding(state, index)));
            if (isAfterGap)
            {
                _afterGap.Add(index);
            }

            Streams++;
            IsLimited = Streams > MaxStreams;
            IsDeferred = header.Layer == 2 && header.IsMpeg1;
            // The first stream behind mp3HD data waits: only the whole file tells whether the data belong to it.
            bool mayBeMp3Hd = Streams == 1 && header.Layer == 3 && header.IsMpeg1 && state.Context!.TagPayloads.Count > 0;
            IsCandidate = mayBeMp3Hd || (header.Layer == 3 && !header.IsMpeg1 && header.SampleRate is 16000 or 22050 or 24000);
            if (mayBeMp3Hd)
            {
                _behindMp3Hd = index;
            }

            (Session, StreamStart, StreamNode, Position, PendingGap) = (null, index, node, 0, isAfterGap);
            (_isUndecided, _held) = (header.Layer == 3 && header.IsMpeg1 && !IsLimited && !mayBeMp3Hd, 0);
            if (IsDeferred && !IsLimited)
            {
                Deferred.Add((index, node));
            }

            if (IsCandidate && !IsLimited)
            {
                Candidates.Add((index, node));
            }
        }

        // The first stream behind mp3HD data that turned out not to be its own waits as a candidate, so Settle has not asked whether it is MP3 Surround: its first
        // frames, as many as a held stream is decided from, say it here.
        public void DecideSurroundBehindMp3Hd(StreamState state)
        {
            if (_behindMp3Hd is not { } start || IsSurroundAsCore)
            {
                return;
            }

            ChunkedList<Entry> frames = state.Build.Frames;
            int end = start;
            int audio = 0;
            MpegHeader? previous = null;
            for (int i = start; i < frames.Count; i++)
            {
                state.CheckCancellation(i - start);
                if (!frames[i].IsGap)
                {
                    var header = frames[i].Parsed;
                    if ((previous is { } last && !header.IsSameStream(last)) || (!frames[i].IsVbrHeader && ++audio > HeldFrames))
                    {
                        break;
                    }

                    previous = header;
                }

                end = i + 1;
            }

            if (ScanOfFrames(state, start, end).Streams.Any(IsDecodableSurround))
            {
                _surroundStarts.Add(start);
            }
        }

        private static AncillaryScan ScanOfFrames(StreamState state, int start, int end)
        {
            ChunkedList<Entry> frames = state.Build.Frames;
            var scan = new AncillaryScan(state.Blocks, new ByteStore());
            for (int i = start; i < end; i++)
            {
                ref readonly Entry entry = ref frames[i];
                if (!entry.IsGap)
                {
                    scan.Add(entry, i);
                }
                else if (!entry.IsZeroBytes)
                {
                    scan.Resync();
                }
            }

            scan.Close();
            return scan;
        }

        // Up to two zero bytes are padding, as between two frames of one stream, where they are no gap: no frame is lost in them.
        private static bool FollowsPadding(StreamState state, int index)
        {
            if (index == 0 || state.Build.Frames[index - 1] is not { IsGap: true, Length: <= 2 } gap)
            {
                return false;
            }

            Span<byte> bytes = stackalloc byte[2];
            bytes.Clear();
            state.Blocks.ReadInto(gap.Offset, bytes[..(int)gap.Length]);
            return !bytes.ContainsAnyExcept((byte)0);
        }

        // One audio frame of the current stream: the coded lines of a walked Layer III frame (-1 where the frame was not walked), the lowest line from which its right channel
        // codes intensity positions (-1 where none does) and the granules and channels whose Huffman data ran past their part2_3_length.
        public (int CodedLines, int Overruns, int IntensityLine, bool IsUnreadable) Feed(StreamState state, int index, long position, long available, int length, bool isComplete, MpegHeader header, MainDataPlacement? placement, int runsBefore, WithholdReason? doubt)
        {
            if (IsDeferred)
            {
                // These streams are fed from the frame records, gaps and all.
                PendingGap = false;
                return (-1, 0, -1, false);
            }

            if (_isUndecided && ++_held > HeldFrames)
            {
                Settle(state, index);
            }

            if (Session is null && !IsCandidate && !_isUndecided)
            {
                Session = state.Context!.StartDecoding(CodecId, new DecodeSetup
                {
                    Stream = StreamNode ?? state.Context.Root,
                    Channels = header.IsMono ? 1 : 2,
                    BitsPerSample = 32,
                    Configuration = ConfigurationOf(state, position, header, position),
                    IsLossy = true,
                });
                Sessions[StreamStart] = Session;
            }

            IDecodeSession? session = Session;
            bool isDecoding = session?.IsDecoding ?? false;
            int samples = header.Samples;
            long first0 = Position;
            Position += samples;
            int codedLines = -1;
            int intensityLine = -1;
            int overruns = 0;
            bool isLost = false;
            if (!isComplete || length > _frame.Length)
            {
                if (isDecoding)
                {
                    session!.Decode(new CodedFrame(new MappedBytes(ReadOnlyMemory<byte>.Empty, position), "Frame", first0, samples) { IsUnreadable = true });
                }

                PendingGap = false;
                return (codedLines, overruns, intensityLine, false);
            }

            // Without a decoder a Layer III frame is read as far as its side information; the main data come through the reservoir's runs.
            Span<byte> frame = _frame.AsSpan(0, isDecoding || header.Layer != 3 ? length : Math.Min(length, 6 + Layer3SideInfo.Size(header)));
            if (header.Layer == 3)
            {
                bool isAvailable = placement is { Problem: MainDataProblem.None or MainDataProblem.AcrossGap, Overflows: false, IsLost: false };
                Span<int> planes = default;
                int stride = LentLayout.PerChannel;
                int channels = header.IsMono ? 1 : 2;
                SampleBuffers lent = default;
                if (isDecoding)
                {
                    lent = session!.Lend(LentLayout.PerChannel, channels);
                }

                if (!lent.IsEmpty)
                {
                    planes = lent.Narrow;
                    stride = lent.Stride;
                }

                state.Blocks.ReadInto(position, frame);
                WalkFacts facts = default;
                if (isAvailable)
                {
                    ReadOnlySpan<byte> mainData = GatherMainData(state, runsBefore, state.Build.Runs.Count, position, length, out int claimed);
                    facts = _walker.Walk(header, frame, mainData, planes, stride, claimed);
                }
                else
                {
                    if (!planes.IsEmpty)
                    {
                        planes.Clear();
                        for (int ch = 0; ch < channels; ch++)
                        {
                            planes[(ch * stride) + LentLayout.FlagsIndex] = LentLayout.MainDataUnavailable;
                        }
                    }
                }

                bool isUnreadable = (facts.Problems & (WalkProblems.Unreadable | WalkProblems.PartsExceedData)) != 0;
                isLost = isUnreadable;
                if (isAvailable && !isUnreadable)
                {
                    codedLines = facts.CodedLines;
                    intensityLine = facts.IntensityLine;
                    overruns = facts.Overruns;
                }

                if (isDecoding)
                {
                    session!.Decode(new CodedFrame(new MappedBytes(_frame.AsMemory(0, length), position), "Frame", first0, samples)
                    {
                        IsWalked = !lent.IsEmpty && !isUnreadable,
                        IsUnreadable = isUnreadable || lent.IsEmpty,
                        IsDamaged = (facts.Problems & WalkProblems.HuffmanOverrun) != 0,
                        FailsChecksum = doubt == WithholdReason.ChecksumFailed,
                        IsInDoubt = doubt == WithholdReason.DamagedData,
                        FollowsGap = PendingGap,
                    });
                }
            }
            else
            {
                // Without a decoder the sample codes are read to count the bits only, so the report says the same whether or not anything is decoded.
                state.Blocks.ReadInto(position, frame);
                SampleBuffers lent = isDecoding ? session!.Lend(LentLayout.PerChannel, header.IsMono ? 1 : 2) : default;
                bool isReadable = _scale.Read(header, frame);
                if (isReadable)
                {
                    lent.Narrow.Clear();
                    isReadable = _scale.ReadSamples(header, frame, lent.Narrow, lent.Stride);
                }

                isLost = !isReadable;
                if (isDecoding)
                {
                    session!.Decode(new CodedFrame(new MappedBytes(_frame.AsMemory(0, length), position), "Frame", first0, samples)
                    {
                        IsWalked = isReadable && !lent.IsEmpty,
                        IsUnreadable = !isReadable || lent.IsEmpty,
                        FailsChecksum = doubt == WithholdReason.ChecksumFailed,
                        IsInDoubt = doubt == WithholdReason.DamagedData,
                        FollowsGap = PendingGap,
                    });
                }
            }

            PendingGap = false;
            return (codedLines, overruns, intensityLine, isLost);
        }

        // Decides a held stream from the frame records before end.
        public void Settle(StreamState state, int end)
        {
            if (!_isUndecided)
            {
                return;
            }

            _isUndecided = false;
            ChunkedList<Entry> frames = state.Build.Frames;
            AncillaryScan scan = ScanOfFrames(state, StreamStart, end);
            bool isSurround = !IsSurroundAsCore && scan.Streams.Any(IsDecodableSurround);
            if (isSurround)
            {
                _surroundStarts.Add(StreamStart);
            }

            if (isSurround || scan.Streams.Any(s => s.PlusV is { HasEvidence: true }))
            {
                IsCandidate = true;
                Candidates.Add((StreamStart, StreamNode));
                return;
            }

            bool isPending = _afterGap.Contains(StreamStart);
            long position = 0;
            for (int i = StreamStart; i < end; i++)
            {
                state.CheckCancellation(i - StreamStart);
                ref readonly Entry entry = ref frames[i];
                if (entry.IsZeroBytes || entry.IsVbrHeader)
                {
                    continue;
                }

                if (entry.IsGap)
                {
                    isPending = true;
                    continue;
                }

                var header = entry.Parsed;
                if (Session is null)
                {
                    Session = state.Context!.StartDecoding(CodecId, new DecodeSetup
                    {
                        Stream = StreamNode ?? state.Context.Root,
                        Channels = header.IsMono ? 1 : 2,
                        BitsPerSample = 32,
                        Configuration = ConfigurationOf(state, entry.Offset, header, state.Build.Map?.FileOf(entry.Offset) ?? entry.Offset),
                        IsLossy = true,
                    });
                    Sessions[StreamStart] = Session;
                }

                if (!Session.IsDecoding)
                {
                    return;
                }

                if (FeedLayer3(Session, state, entry, header, position, header.Samples, isPending || state.Build.FollowsLoss(entry.Offset)))
                {
                    frames.Set(i, entry with { IsInDoubt = true });
                }

                position += header.Samples;
                isPending = false;
            }
        }

        // Feeds the streams of MPEG-1 Layer II once the file is read, from the frame records, in the order and with the gap marks the frame loop would have given them.
        // A stream that carries the multichannel extension in full decodes to its configuration's channels (MultichannelPlan), any other as it always did.
        public void DecodeDeferred(StreamState state)
        {
            ChunkedList<Entry> frames = state.Build.Frames;
            foreach ((int start, Node? node) in Deferred)
            {
                int end = start;
                MpegHeader? previous = null;
                for (int i = start; i < frames.Count; i++)
                {
                    if (frames[i].IsGap)
                    {
                        continue;
                    }

                    var header = frames[i].Parsed;
                    if (previous is { } last && !header.IsSameStream(last))
                    {
                        break;
                    }

                    previous = header;
                    end = i + 1;
                }

                MultichannelPlan? plan = PlanFor(state, start, end);
                IDecodeSession? session = null;
                bool isPending = _afterGap.Contains(start);
                long position = 0;
                for (int i = start; i < end; i++)
                {
                    state.CheckCancellation(i - start);
                    ref readonly Entry entry = ref frames[i];
                    if (entry.IsZeroBytes)
                    {
                        continue;
                    }

                    if (entry.IsGap)
                    {
                        isPending = true;
                        continue;
                    }

                    if (entry.IsVbrHeader)
                    {
                        continue;
                    }

                    var header = entry.Parsed;
                    if (session is null)
                    {
                        session = state.Context!.StartDecoding(CodecId, new DecodeSetup
                        {
                            Stream = node ?? state.Context.Root,
                            Channels = plan?.Channels ?? (header.IsMono ? 1 : 2),
                            BitsPerSample = 32,
                            Configuration = ConfigurationOf(state, entry.Offset, header, state.Build.Map?.FileOf(entry.Offset) ?? entry.Offset),
                            IsLossy = true,
                            Shared = plan,
                        });
                        Sessions[start] = session;
                    }

                    long firstSample = position;
                    position += header.Samples;
                    PairedFrame? pair = plan is not null && state.Build.Extension is { IsDecodable: true } extension && extension.StreamStart == start ? extension.Find(entry.Offset) : null;
                    if (FeedLayer2(session, state, entry, header, plan, pair, firstSample, isPending || state.Build.FollowsLoss(entry.Offset)))
                    {
                        frames.Set(i, entry with { IsUnreadable = true });
                    }

                    isPending = false;
                }

                FeedMultilingual(state, start, end);
            }
        }

        // The multilingual channels' session, fed every frame of the stream after the main one.
        private void FeedMultilingual(StreamState state, int start, int end)
        {
            if (!state.Build.Multilingual.TryGetValue(start, out MultilingualStream? stream))
            {
                return;
            }

            ChunkedList<Entry> frames = state.Build.Frames;
            var plan = new MultilingualPlan(stream.Channels, stream.IsHalfRate);
            IDecodeSession? session = null;
            bool isPending = _afterGap.Contains(start);
            long position = 0;
            int samples = stream.FrameSamples;
            for (int i = start; i < end; i++)
            {
                state.CheckCancellation(i - start);
                ref readonly Entry entry = ref frames[i];
                if (entry.IsZeroBytes || entry.IsVbrHeader)
                {
                    continue;
                }

                if (entry.IsGap)
                {
                    isPending = true;
                    continue;
                }

                long file = state.Build.Map?.FileOf(entry.Offset) ?? entry.Offset;
                if (session is null)
                {
                    session = state.Context!.StartDecoding(MultilingualCodecId, new DecodeSetup
                    {
                        Stream = state.Build.MultilingualPlaced.TryGetValue(start, out Node? placed) ? placed : stream.Node,
                        Channels = stream.Channels,
                        BitsPerSample = 32,
                        Configuration = ConfigurationOf(state, entry.Offset, entry.Parsed, file),
                        IsLossy = true,
                        SaysWhenEveryFrameIsLost = true,
                        Shared = plan,
                    });
                    Multilingual[start] = session;
                }

                if (!session.IsDecoding)
                {
                    return;
                }

                long firstSample = position;
                position += samples;
                SampleBuffers lent = session.Lend(LentLayout.PerChannel, stream.Channels);
                PairedFrame? pair = PairFor(state, start, entry.Offset);
                (MultilingualData Data, byte[] Bytes, int First, bool HasExtension)? read = null;
                if (!lent.IsEmpty && entry.Length <= _frame.Length)
                {
                    lent.Narrow.Clear();
                    read = ReadMultilingual(state, entry, pair, stream, lent.Narrow, lent.Stride);
                }

                bool isReadable = read is { Data.Fits: true };
                ReadOnlyMemory<byte> bytes = ReadOnlyMemory<byte>.Empty;
                if (isReadable)
                {
                    var frame = new byte[(int)entry.Length];
                    state.Blocks.ReadInto(entry.Offset, frame);
                    bytes = frame;
                    plan.Offer(firstSample, read!.Value.Data);
                }

                session.Decode(new CodedFrame(new MappedBytes(bytes, file), "Frame", firstSample, samples)
                {
                    IsWalked = isReadable,
                    IsUnreadable = !isReadable,
                    FailsChecksum = entry.FailsCrc || pair is { FailsCrc: true } || state.Build.FailsContainerCheck(entry.Offset, entry.Length),
                    IsInDoubt = entry.IsInDoubt,
                    FollowsGap = isPending || state.Build.FollowsLoss(entry.Offset),
                });
                isPending = false;
            }
        }

        // Feeds the candidate streams of mp3PRO once the ancillary scan has decided their frames: as mp3PRO where the scan says the stream is, otherwise as plain MPEG audio, from
        // the frame records, in the order and with the gap marks the frame loop would have given them. The frames are walked again, into the buffers the session lends.
        public void DecodeCandidates(StreamState state, bool feedsLostAsCore)
        {
            ChunkedList<Entry> frames = state.Build.Frames;
            foreach ((int start, Node? node) in Candidates)
            {
                if (state.Mp3Hd?.FirstFrame == start)
                {
                    continue;
                }

                int end = start;
                MpegHeader? previous = null;
                for (int i = start; i < frames.Count; i++)
                {
                    if (frames[i].IsGap)
                    {
                        continue;
                    }

                    var header = frames[i].Parsed;
                    if (previous is { } last && !header.IsSameStream(last))
                    {
                        break;
                    }

                    previous = header;
                    end = i + 1;
                }

                SurroundScan? surround = SurroundOf(state, start, end);
                SurroundPlan? spatial = surround is not null ? new SurroundPlan(surround, state.Build.Store) : null;
                Mp3ProScan? pro = state.Build.ProScans.FirstOrDefault(p => p.FirstFrame >= start && p.FirstFrame < end);
                Mp3ProPlan? plan = pro is { IsMp3Pro: true } ? new Mp3ProPlan(pro, state.Build.Store) : null;
                PlusVScan? plusV = state.Build.PlusVScans.FirstOrDefault(p => p.FirstFrame >= start && p.FirstFrame < end);
                PlusVPlan? plus = plusV is { IsCoreAlone: false } ? new PlusVPlan(plusV, state.Build.Store) : null;
                (List<long> failed, List<long> unread) = plan is not null ? BadElements(pro!, frames) : ([], []);
                IDecodeSession? session = null;
                bool isPending = _afterGap.Contains(start);
                long position = 0;
                for (int i = start; i < end; i++)
                {
                    state.CheckCancellation(i - start);
                    ref readonly Entry entry = ref frames[i];
                    if (entry.IsZeroBytes)
                    {
                        continue;
                    }

                    if (entry.IsGap)
                    {
                        isPending = true;
                        continue;
                    }

                    if (entry.IsVbrHeader)
                    {
                        continue;
                    }

                    var header = entry.Parsed;
                    int scale = plan is not null || plusV is { IsDoubled: true } ? 2 : 1;
                    if (session is null)
                    {
                        int channels = spatial is not null ? 6 : plus is not null ? (header.IsMono ? 1 : 2) : header.IsMono ? (pro is { HasPseudoStereoLatch: true } && plan is not null ? 2 : 1) : 2;
                        session = state.Context!.StartDecoding(spatial is not null ? SurroundCodecId : plan is not null ? Mp3ProCodecId : plus is not null ? PlusVCodecId : CodecId, new DecodeSetup
                        {
                            Stream = node ?? state.Context.Root,
                            Channels = channels,
                            BitsPerSample = 32,
                            Configuration = ConfigurationOf(state, entry.Offset, header, state.Build.Map?.FileOf(entry.Offset) ?? entry.Offset),
                            IsLossy = true,
                            Shared = (object?)spatial ?? (object?)plan ?? plus,
                        });
                        Sessions[start] = session;
                        if (!session.IsDecoding)
                        {
                            break;
                        }
                    }

                    long firstSample = position * scale;
                    position += header.Samples;
                    if (plan is not null)
                    {
                        plan.Current = pro!.FindRecord(i);
                        if (plan.Current >= 0 && pro.Records[plan.Current].Decision == SbrDecision.Lost && !pro.Records[plan.Current].KeepsDecoderState && !feedsLostAsCore)
                        {
                            // The scan decided the frame is lost (docs/design/mp3pro.md, "What is withheld"): its samples are lost ones in the report, and the decoder is not called for it.
                            session.Decode(new CodedFrame(new MappedBytes(ReadOnlyMemory<byte>.Empty, state.Build.Map?.FileOf(entry.Offset) ?? entry.Offset), "Frame", firstSample, header.Samples * scale) { IsUnreadable = true });
                            isPending = false;
                            continue;
                        }
                    }

                    if (plus is not null)
                    {
                        plus.Current = plusV!.FindRecord(i);
                    }

                    if (spatial is not null)
                    {
                        spatial.Current = surround!.FindRecord(i);
                    }

                    // A frame that holds the start of a failed or invalid mp3PRO element is left out whole, core included, as one whose own CRC fails or as one in doubt (docs/design/measured-bound.md).
                    if (StartsIn(failed, entry))
                    {
                        frames.Set(i, frames[i] with { HoldsFailedElement = true });
                    }

                    if (StartsIn(unread, entry))
                    {
                        frames.Set(i, frames[i] with { HoldsUnreadElement = true });
                    }

                    if (FeedLayer3(session, state, frames[i], header, firstSample, header.Samples * scale, isPending || state.Build.FollowsLoss(entry.Offset), spatial is not null))
                    {
                        frames.Set(i, frames[i] with { IsInDoubt = true });
                    }

                    isPending = false;
                }
            }
        }

        // Where the elements that fail their CRC start, and where those start that cannot be read although their CRC holds (it covers only an element's first bits), in ascending
        // order. An element of a frame whose main data are not available, as of the encoders' frame near the end with a main_data_begin of all ones (docs/design/mp3pro.md), is not
        // where it was looked for, so it says nothing about the frame it was read from.
        private static (List<long> Failed, List<long> Unread) BadElements(Mp3ProScan pro, ChunkedList<Entry> frames)
        {
            var failed = new List<long>();
            var unread = new List<long>();
            for (int r = 0; r < pro.Records.Count; r++)
            {
                SbrRecord record = pro.Records[r];
                if (!record.HasElement || !frames[record.Frame].HasMainData)
                {
                    continue;
                }

                if ((record.Flags & SbrFlags.CrcFailed) != 0)
                {
                    failed.Add(record.Offset);
                }
                else if (record.FindingReason == SbrReason.ReadFailed)
                {
                    unread.Add(record.Offset);
                }
            }

            failed.Sort();
            unread.Sort();
            return (failed, unread);
        }

        private static bool StartsIn(List<long> starts, in Entry entry)
        {
            int at = starts.BinarySearch(entry.Offset);
            at = at < 0 ? ~at : at;
            return at < starts.Count && starts[at] < entry.Offset + entry.Length;
        }

        private bool FeedLayer3(IDecodeSession session, StreamState state, in Entry entry, MpegHeader header, long firstSample, int samples, bool followsGap, bool takesHeaderFrame = false)
        {
            int length = (int)entry.Length;
            long file = state.Build.Map?.FileOf(entry.Offset) ?? entry.Offset;
            if (entry.IsTruncated || length > _frame.Length)
            {
                session.Decode(new CodedFrame(new MappedBytes(ReadOnlyMemory<byte>.Empty, file), "Frame", firstSample, samples) { IsUnreadable = true });
                return false;
            }

            int channels = header.IsMono ? 1 : 2;
            SampleBuffers lent = session.Lend(LentLayout.PerChannel, channels);
            Span<int> planes = default;
            int stride = LentLayout.PerChannel;
            if (!lent.IsEmpty)
            {
                planes = lent.Narrow;
                stride = lent.Stride;
            }

            Span<byte> frame = _frame.AsSpan(0, length);
            state.Blocks.ReadInto(entry.Offset, frame);
            WalkFacts facts = default;
            if (entry.HasMainData || (takesHeaderFrame && entry.HasMainDataInHeaderFrame))
            {
                ReadOnlySpan<byte> mainData = GatherMainData(state, entry.RunsBefore, entry.RunsAfter, entry.Offset, length, out int claimed);
                facts = _walker.Walk(header, frame, mainData, planes, stride, claimed);
            }
            else if (!planes.IsEmpty)
            {
                planes.Clear();
                for (int ch = 0; ch < channels; ch++)
                {
                    planes[(ch * stride) + LentLayout.FlagsIndex] = LentLayout.MainDataUnavailable;
                }
            }

            bool isUnreadable = (facts.Problems & (WalkProblems.Unreadable | WalkProblems.PartsExceedData)) != 0;
            WithholdReason? doubt = state.Build.DoubtOfMainData(entry.RunsBefore, entry.RunsAfter, entry.Offset, entry.FailsCrc || entry.HoldsFailedElement || state.Build.FailsContainerCheck(entry.Offset, entry.Length), entry.IsInDoubt || entry.HoldsUnreadElement);
            session.Decode(new CodedFrame(new MappedBytes(_frame.AsMemory(0, length), file), "Frame", firstSample, samples)
            {
                IsWalked = !lent.IsEmpty && !isUnreadable,
                IsUnreadable = isUnreadable || lent.IsEmpty,
                IsDamaged = (facts.Problems & WalkProblems.HuffmanOverrun) != 0,
                FailsChecksum = doubt == WithholdReason.ChecksumFailed,
                IsInDoubt = doubt == WithholdReason.DamagedData,
                FollowsGap = followsGap,
            });
            return isUnreadable;
        }

        private bool FeedLayer2(IDecodeSession session, StreamState state, in Entry entry, MpegHeader header, MultichannelPlan? plan, PairedFrame? pair, long firstSample,
            bool followsGap)
        {
            int length = (int)entry.Length;
            bool isComplete = !entry.IsTruncated;
            bool isDecoding = session.IsDecoding;
            if (!isComplete || length > _frame.Length)
            {
                if (isDecoding)
                {
                    session!.Decode(new CodedFrame(new MappedBytes(ReadOnlyMemory<byte>.Empty, state.Build.Map?.FileOf(entry.Offset) ?? entry.Offset), "Frame", firstSample, header.Samples) { IsUnreadable = true });
                }

                return false;
            }

            state.Blocks.ReadInto(entry.Offset, _frame.AsSpan(0, length));
            int channels = plan is null ? (header.IsMono ? 1 : 2) : 6;
            SampleBuffers lent = isDecoding ? session!.Lend(LentLayout.PerChannel, channels) : default;
            bool isReadable = _scale.Read(header, _frame.AsSpan(0, length));
            if (isReadable)
            {
                lent.Narrow.Clear();
                isReadable = _scale.ReadSamples(header, _frame.AsSpan(0, length), lent.Narrow, lent.Stride);
            }

            if (isReadable && plan is not null)
            {
                byte[] data = [];
                // A pair that lost or gained bytes is read as none: the base frame's part decides, as for a frame that has no extension frame.
                if (pair is { IsLost: false } paired)
                {
                    data = new byte[paired.DataLength];
                    state.Build.Extension!.Blocks!.ReadInto(paired.DataOffset, data);
                }

                isReadable = !header.IsMono && ReadMultichannelData(header, _frame.AsSpan(0, length).ToArray(), data, plan, lent, firstSample, _scale);
            }

            if (isDecoding)
            {
                session!.Decode(new CodedFrame(new MappedBytes(_frame.AsMemory(0, length), state.Build.Map?.FileOf(entry.Offset) ?? entry.Offset), "Frame", firstSample, header.Samples)
                {
                    IsWalked = isReadable && !lent.IsEmpty,
                    IsUnreadable = !isReadable || lent.IsEmpty,
                    FailsChecksum = entry.FailsCrc || pair is { FailsCrc: true, IsLost: false } || state.Build.FailsContainerCheck(entry.Offset, entry.Length),
                    IsInDoubt = entry.IsInDoubt,
                    FollowsGap = followsGap,
                });
            }

            return !isReadable;
        }

        // Reads the sample codes of the additional channels and the LFE into the lent planes; false where the extension is not the stream's, fails its CRC or runs past
        // its data: the frame's part, and after it that of its extension frame (ISO/IEC 13818-3 2.5.1.12.3).
        private static bool ReadMultichannelData(MpegHeader header, byte[] bytes, byte[] extensionData, MultichannelPlan plan, SampleBuffers lent, long firstSample,
            Layer12Scale scale)
        {
            var audio = Layer2AudioData.Read(bytes, header);
            int end = bytes.Length * 8;
            var mc = Layer2Multichannel.Read(bytes, audio.End, end, audio.BaseAllocation(), header.SampleRate);
            if (extensionData.Length > 0 && mc.HeaderFits)
            {
                bytes = Join(bytes, mc.End, extensionData);
                mc = Layer2Multichannel.Read(bytes, audio.End, end, audio.BaseAllocation(), header.SampleRate, extensionData.Length * 8);
            }

            if (!mc.HeaderFits || !mc.IsCrcValid || mc.ChannelKey != plan.Key)
            {
                return false;
            }

            mc.ReadData(bytes, lent.Narrow, lent.Stride);
            if (mc.DataFits && !lent.IsEmpty)
            {
                plan.Offer(firstSample, scale, mc);
            }

            return mc.DataFits;
        }

        // The walk of one frame for mp3HD, outside the feeding of the decoder: planes and counts receive what Layer3Walker stores (LentLayout). False where the
        // frame cannot be walked: cut, without its main data, or broken.
        public bool TryWalk(StreamState state, in Entry entry, MpegHeader header, Span<int> planes, Span<int> counts, Span<GranuleSyntax> granules, out bool isDamaged)
        {
            isDamaged = false;
            int length = (int)entry.Length;
            if (entry.IsTruncated || !entry.HasMainData || length > _frame.Length)
            {
                return false;
            }

            Span<byte> frame = _frame.AsSpan(0, length);
            state.Blocks.ReadInto(entry.Offset, frame);
            ReadOnlySpan<byte> mainData = GatherMainData(state, entry.RunsBefore, entry.RunsAfter, entry.Offset, length, out int claimed);
            WalkFacts facts = _walker.Walk(header, frame, mainData, planes, LentLayout.PerChannel, claimed, counts);
            isDamaged = (facts.Problems & (WalkProblems.HuffmanOverrun | WalkProblems.ScalefactorsExceed)) != 0;
            if ((facts.Problems & (WalkProblems.Unreadable | WalkProblems.PartsExceedData)) != 0)
            {
                return false;
            }

            for (int i = 0; i < granules.Length; i++)
            {
                granules[i] = _walker.Granule(i);
            }

            return true;
        }

        // The frame's main data: the runs the reservoir placed for it, in file order, read into one buffer (claimed bytes), then the bytes of the frame after the last run.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
        private ReadOnlySpan<byte> GatherMainData(StreamState state, int runsBefore, int runsAfter, long position, int length, out int claimed)
        {
            int total = 0;
            ChunkedList<MainDataRun> runs = state.Build.Runs;
            for (int i = runsBefore; i < runsAfter; i++)
            {
                MainDataRun run = runs[i];
                int count = Math.Min(run.Length, _mainData.Length - total);
                state.Blocks.ReadInto(run.Offset, _mainData.AsSpan(total, count));
                total += count;
            }

            claimed = total;
            if (runsAfter > runsBefore)
            {
                MainDataRun last = runs[runsAfter - 1];
                long end = last.Offset + last.Length;
                int extra = (int)Math.Min(position + length - end, _mainData.Length - total);
                if (extra > 0)
                {
                    state.Blocks.ReadInto(end, _mainData.AsSpan(total, extra));
                    total += extra;
                }
            }

            return _mainData.AsSpan(0, total);
        }
    }
}
