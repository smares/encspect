using Encspect.Core;

namespace Encspect.Formats.MpegAudio.PlusV;

// Why a frame's data are not decoded (docs/design/mp3v.md, "Decisions per frame").
internal enum PlusVReason : byte
{
    None,
    NoData,
    DataInvalid,
    Waiting,

    // The blocks read whole, but the stream's Fat Data Blocks declare another channel count than the core's.
    ChannelsDiffer,

    // The stream's ancillary data are another extension's in this frame (docs/design/mp3-combinations.md).
    OtherExtension,
}

[Flags]
internal enum PlusVFlags : byte
{
    None = 0,
    Fat = 1,
    Short = 2,
    FewerBlocks = 4,

    // The frame's core has one channel.
    Mono = 8,

    // The frame's Fat Data Block declares another channel count than the frame has.
    Mismatch = 16,

    // The MP3 frame is cut short: its data are not read, and the statistics and series leave it out as they do its audio.
    Cut = 32,
}

// One frame's record: where its blocks are and what became of it.
internal struct PlusVRecord
{
    public int Frame;

    // The first block's place in the file.
    public long Offset;

    // The state before the frame (PlusVState.SnapshotBytes) and then DataLength bytes of its blocks.
    public uint Data;

    public ushort DataLength;

    // The blocks read whole, or the headers of a frame that waits.
    public byte Blocks;

    public PlusVReason Reason;

    public PlusVFault Fault;

    public PlusVFlags Flags;

    public readonly bool IsDecoded => Reason == PlusVReason.None;

    public readonly bool IsRead => Reason is PlusVReason.None or PlusVReason.ChannelsDiffer;

    public readonly int Channels => (Flags & PlusVFlags.Mono) != 0 ? 1 : 2;

    public readonly bool HasData => DataLength > 0;
}

// What a stream's frames add up to.
internal sealed class PlusVTally
{
    public int Frames;
    public int FatBlocks;
    public int LeanBlocks;
    public int LongestFatDistance;
    public int LateFatBlocks;
    public long DataBytes;
    public readonly Dictionary<int, int> Sizes = [];
    public int Decoded;
    public int NoData;
    public int Invalid;
    public int Waiting;
    public int ChannelsDiffer;
    public int OtherExtension;
    public int WithFat;
    public int LongFrames;
    public int ShortFrames;
    public readonly int[] Sines = new int[5];
    public int Transitions;
    public int Blocks;
    public int Records;

    // The bit per step of levels (0 to 2) the fat blocks use.
    public int Steps;

    public int LowestBand = 7;
    public int HighestBand = -1;

    // Frames without data between frames with it, and the frames that wait for a fat block because of them.
    public int Missing;
    public int WaitingForMissing;

    // Frames of lean data before the first fat block.
    public int BeforeFirstFat;

    public int ChannelMismatches;
    public int MismatchedChannels;
}

// The state and records of one stream of Layer III frames, at a core rate PlusV can double or keep (MPEG-1 and MPEG-2). Only the stream's
// first 101 frames are read before it is known to carry PlusV data; the records of a stream that does not are kept for a later restart, and for the frames of
// another extension that a restarted scan counts.
internal sealed class PlusVScan(int coreRate, ByteStore store)
{
    // Three of the longest distances of two Fat Data Blocks (33 frames) and the frame that confirms one.
    public const int EvidenceFrames = 100;

    private PlusVState _state;
    private bool _isWaiting = true;
    private bool _isCandidate;
    private int _processed;

    // The record of a frame with fewer blocks than it has, until the next frame shows that the data start anew there; or -1.
    private int _shortRecord = -1;

    public int CoreRate => coreRate;

    // Half-rate where the core is MPEG-2: the output rate is twice the core's (nothing in the bit stream says; the core does).
    public bool IsHalfRate => coreRate < 32000;

    public int OutputRate => IsHalfRate ? coreRate * 2 : coreRate;

    public bool HasEvidence { get; private set; }

    // No evidence within the first frames: nothing further is read.
    // A frame that may yet be confirmed by the next one keeps the scan alive for it, as at a join right behind the first 101 frames.
    public bool IsDead => !HasEvidence && !_isCandidate && _processed > EvidenceFrames;

    public ChunkedList<PlusVRecord> Records { get; private set; } = new();

    // The ranges of the records whose bytes are not contiguous in the file.
    public Dictionary<int, ByteRange[]> Ranges { get; private set; } = [];

    public PlusVTally Tally { get; } = new();

    // PlusV data with other channels than the core's are not decoded (docs/design/mp3v.md, "What is decoded").
    public bool IsCoreAlone => Tally.ChannelMismatches > 0;

    // Whether the decoded output has twice the core's rate and samples.
    public bool IsDoubled => HasEvidence && IsHalfRate && !IsCoreAlone;

    public int FirstFrame { get; private set; } = -1;

    public int LastFrame { get; private set; } = -1;

    public int FirstMissingFrame { get; private set; } = -1;

    public int FirstBeforeFatFrame { get; private set; } = -1;

    public int FirstLateFrame { get; private set; } = -1;

    public int FirstMismatchFrame { get; private set; } = -1;

    public int FirstInvalidRecord { get; private set; } = -1;

    // Whether the frame's data read as PlusV blocks, decoded or waiting for a Fat Data Block.
    public bool Reads(int frame) => FindRecord(frame) is var i && i >= 0 && IsRead(Records[i]);

    public (int Frames, int First) CountReadFrames()
    {
        int count = 0;
        int first = -1;
        for (int i = 0; i < Records.Count; i++)
        {
            PlusVRecord record = Records[i];
            if (IsRead(record))
            {
                first = count++ == 0 ? record.Frame : first;
            }
        }

        return (count, first);
    }

    // Blocks of another channel count than the core's read whole and are MP3+V's all the same, so they count in the naming.
    private static bool IsRead(in PlusVRecord record) => record.IsRead || (record.Reason == PlusVReason.Waiting && record.Blocks > 0);

    // Reads on after the scan gave up, from a segment that starts with the sync word, with a new window for the evidence.
    public bool TryRevive(ReadOnlySpan<byte> segment)
    {
        if (!IsDead || !PlusVSyntax.StartsWithSync(segment))
        {
            return false;
        }

        _processed = 0;
        _state = default;
        _isWaiting = true;
        _isCandidate = false;
        _shortRecord = -1;
        return true;
    }

    // Processes one frame's segment. data holds its first bytes (up to PlusVSyntax.MaximumFrameBytes) and length its whole size; a null data
    // is a segment that cannot be read (a frame cut short or skipped, or a reservoir that cannot place it). ranges are the file ranges of
    // data's bytes. isAfterGap: MP3 data were lost between the frame before and this one. channels is the frame's own.
    public void Process(int frame, byte[]? data, int length, IReadOnlyList<ByteRange>? ranges, bool isAfterGap, int channels, bool isCut)
    {
        if (IsDead)
        {
            return;
        }

        if (FirstFrame < 0)
        {
            FirstFrame = frame;
        }

        LastFrame = frame;
        if (_shortRecord >= 0)
        {
            // Lean blocks after a frame with a block too few: that block is missing, not left out at the end of a file.
            if (data is not null && !isAfterGap && !PlusVSyntax.IsAbsent(data, length) && !PlusVSyntax.StartsWithSync(data))
            {
                PlusVRecord shorter = Records[_shortRecord];
                shorter.Reason = PlusVReason.DataInvalid;
                shorter.Fault = PlusVFault.Missing;
                shorter.Flags &= ~PlusVFlags.FewerBlocks;
                Records.Set(_shortRecord, shorter);
                _isWaiting = true;
            }

            _shortRecord = -1;
        }

        if (isAfterGap)
        {
            _isWaiting = true;
        }

        var record = new PlusVRecord { Frame = frame, Offset = -1, Flags = (channels == 1 ? PlusVFlags.Mono : PlusVFlags.None) | (isCut ? PlusVFlags.Cut : PlusVFlags.None) };
        PlusVState before = _state;
        int stored = 0;
        if (data is null)
        {
            record.Reason = PlusVReason.Waiting;
        }
        else if (PlusVSyntax.IsAbsent(data, length))
        {
            record.Reason = PlusVReason.NoData;
        }
        else if (_isWaiting && !PlusVSyntax.StartsWithSync(data))
        {
            stored = WaitingBlocks(data, length, ref record);
        }
        else
        {
            stored = ReadFrame(data, length, ref record);
        }

        if (record.Reason != PlusVReason.None)
        {
            _isWaiting = true;
        }

        if (stored > 0)
        {
            var bytes = new byte[PlusVState.SnapshotBytes + stored];
            before.Write(bytes);
            data.AsSpan(0, stored).CopyTo(bytes.AsSpan(PlusVState.SnapshotBytes));
            record.Data = store.Add(bytes);
            record.DataLength = (ushort)stored;
            List<ByteRange> pieces = Clip(ranges!, stored);
            record.Offset = pieces[0].Offset;
            if (pieces.Count > 1)
            {
                Ranges[Records.Count] = [.. pieces];
            }
        }

        // A mixed frame and the frame after it that continues it are the evidence.
        if (record.IsDecoded)
        {
            HasEvidence |= _isCandidate;
            if ((record.Flags & PlusVFlags.FewerBlocks) != 0)
            {
                _shortRecord = Records.Count;
            }
        }

        _isCandidate = record.IsDecoded && (record.Flags & PlusVFlags.Fat) != 0 && _processed <= EvidenceFrames;
        Records.Add(record);
        _processed++;
    }

    // A frame the scan does not read after it gave up, in a stream that may yet be read on: it has its record, so that it counts as what it is.
    public void Skip(int frame, int channels)
    {
        LastFrame = frame;
        Records.Add(new PlusVRecord { Frame = frame, Offset = -1, Flags = channels == 1 ? PlusVFlags.Mono : PlusVFlags.None, Reason = PlusVReason.NoData });
    }

    private static List<ByteRange> Clip(IReadOnlyList<ByteRange> ranges, int bytes)
    {
        var pieces = new List<ByteRange>();
        foreach (ByteRange range in ranges)
        {
            if (bytes <= 0)
            {
                break;
            }

            int take = (int)Math.Min(range.Length, bytes);
            pieces.Add(new ByteRange(range.Offset, take));
            bytes -= take;
        }

        return pieces;
    }

    // A lean frame whose values cannot be read: the headers of its blocks, with consecutive counters. The number of blocks is the one in
    // force; before the first Fat Data Block it is not known, and the frames are cut to that block's number when it comes.
    private int WaitingBlocks(byte[] data, int length, ref PlusVRecord record)
    {
        int count = _state.Channels != 0 ? _state.Blocks : 3;
        int at = 0;
        int previous = -1;
        for (int i = 0; i < count && PlusVSyntax.ReadLeanHeader(data, length, at, out PlusVBlock block); i++)
        {
            if (previous >= 0 && block.Counter != (previous + 1) % 3)
            {
                break;
            }

            previous = block.Counter;
            at += block.Length;
            record.Blocks++;
        }

        if (record.Blocks == 0)
        {
            record.Reason = PlusVReason.DataInvalid;
            record.Fault = data[0] >> 6 == 3 ? PlusVFault.Counter : (data[0] & 63) < 3 ? PlusVFault.Length : PlusVFault.PastSegment;
            return FailedBytes(data, 0);
        }

        record.Reason = PlusVReason.Waiting;
        return at;
    }

    // The bytes of a block that fails, kept so that its header can be shown: the length it states where that lies in the segment, else
    // the segment's rest without the filler.
    private static int FailedBytes(byte[] data, int at)
    {
        ReadOnlySpan<byte> rest = data.AsSpan(Math.Min(at, data.Length));
        int lengthByte = PlusVSyntax.StartsWithSync(rest) ? 4 : 0;
        if (lengthByte < rest.Length && (rest[lengthByte] & 63) is var stated && stated >= 3 && stated <= rest.Length)
        {
            return stated;
        }

        int count = Math.Min(rest.Length, PlusVSyntax.MaximumBlockBytes);
        while (count > 0 && rest[count - 1] is 0x55 or 0)
        {
            count--;
        }

        return count;
    }

    // A frame of two or three blocks: a mixed one (a fat block first) or a lean one.
    private int ReadFrame(byte[] data, int length, ref PlusVRecord record)
    {
        PlusVState state = _state;
        bool isFat = PlusVSyntax.StartsWithSync(data);
        int at = 0;
        int count = isFat ? 2 : state.Blocks;
        for (int i = 0; i < count; i++)
        {
            bool blockIsFat = isFat && i == 0;
            var block = default(PlusVBlock);
            PlusVFault fault = i > 0 && PlusVSyntax.StartsWithSync(data.AsSpan(Math.Min(at, data.Length)))
                ? PlusVFault.FatPlace
                : PlusVSyntax.Read(data, length, at, ref state, blockIsFat, out block);
            if (fault == PlusVFault.None)
            {
                at += block.Length;
                record.Blocks++;
                record.Flags |= (blockIsFat ? PlusVFlags.Fat : PlusVFlags.None) | (state.IsShort != 0 ? PlusVFlags.Short : PlusVFlags.None);
                count = i == 0 ? state.Blocks : count;
                continue;
            }

            if (i > 0 && PlusVSyntax.IsAbsent(data.AsSpan(Math.Min(at, data.Length)), length - at))
            {
                record.Flags |= PlusVFlags.FewerBlocks;
                break;
            }

            record.Reason = PlusVReason.DataInvalid;
            record.Fault = fault;
            return at + FailedBytes(data, at);
        }

        if (isFat)
        {
            record.Flags |= state.Channels != record.Channels ? PlusVFlags.Mismatch : PlusVFlags.None;
            if (_state.Channels == 0)
            {
                CutWaitingFrames(state.Blocks);
            }
        }

        _state = state;
        _isWaiting = false;
        return at;
    }

    private void CutWaitingFrames(int blocks)
    {
        for (int i = 0; i < Records.Count; i++)
        {
            PlusVRecord r = Records[i];
            if (r.Reason != PlusVReason.Waiting || r.Blocks <= blocks)
            {
                continue;
            }

            ReadOnlySpan<byte> bytes = store.Span(r.Data, PlusVState.SnapshotBytes + r.DataLength)[PlusVState.SnapshotBytes..];
            int length = 0;
            for (int b = 0; b < blocks; b++)
            {
                length += bytes[length] & 63;
            }

            r.Blocks = (byte)blocks;
            r.DataLength = (ushort)length;
            Records.Set(i, r);
            if (Ranges.TryGetValue(i, out ByteRange[]? pieces))
            {
                List<ByteRange> kept = Clip(pieces, length);
                if (kept.Count > 1)
                {
                    Ranges[i] = [.. kept];
                }
                else
                {
                    Ranges.Remove(i);
                }
            }
        }
    }

    // The stream's end: the evidence of a mixed frame that ends it, and whether the channels differ.
    public void Finish()
    {
        HasEvidence |= _isCandidate;
        if (!HasEvidence)
        {
            Records = new ChunkedList<PlusVRecord>();
            Ranges = [];
            return;
        }

        // One Fat Data Block with another channel count than its frame and the whole stream plays the core alone.
        bool isMismatched = false;
        for (int i = 0; i < Records.Count; i++)
        {
            isMismatched |= (Records[i].Flags & PlusVFlags.Mismatch) != 0;
        }

        for (int i = 0; isMismatched && i < Records.Count; i++)
        {
            PlusVRecord r = Records[i];
            if (r.Reason == PlusVReason.None)
            {
                r.Reason = PlusVReason.ChannelsDiffer;
                Records.Set(i, r);
            }
        }

    }

    // The tallies, once the stream is known to be named MP3+V. isForeign says which frames hold another extension's data: those that do not read as MP3+V
    // are off for that reason and raise no finding.
    public void Summarize(Func<int, bool>? isForeign = null)
    {
        for (int i = 0; isForeign is not null && i < Records.Count; i++)
        {
            PlusVRecord r = Records[i];
            if (!IsRead(r) && isForeign(r.Frame))
            {
                r.Reason = PlusVReason.OtherExtension;
                r.Fault = PlusVFault.None;
                r.Blocks = 0;
                r.DataLength = 0;
                r.Offset = -1;
                Ranges.Remove(i);
                Records.Set(i, r);
            }
        }

        PlusVTally t = Tally;
        bool hasFat = false;
        bool isAfterMissing = false;
        int pendingMissing = 0;
        int sinceFat = -1;
        for (int i = 0; i < Records.Count; i++)
        {
            PlusVRecord r = Records[i];
            if ((r.Flags & PlusVFlags.Cut) != 0)
            {
                sinceFat = -1;
                continue;
            }

            t.Records++;
            if (r.HasData)
            {
                t.Frames++;
                t.DataBytes += r.DataLength;
                t.Sizes[r.DataLength] = t.Sizes.GetValueOrDefault(r.DataLength) + 1;
            }

            switch (r.Reason)
            {
                case PlusVReason.NoData:
                    t.NoData++;
                    if (hasFat)
                    {
                        pendingMissing++;
                        isAfterMissing = true;
                        FirstMissingFrame = FirstMissingFrame < 0 ? r.Frame : FirstMissingFrame;
                    }

                    break;
                case PlusVReason.DataInvalid:
                    t.Invalid++;
                    FirstInvalidRecord = FirstInvalidRecord < 0 ? i : FirstInvalidRecord;
                    break;
                case PlusVReason.Waiting:
                    t.Waiting++;
                    if (!hasFat && r.HasData)
                    {
                        t.BeforeFirstFat++;
                        FirstBeforeFatFrame = FirstBeforeFatFrame < 0 ? r.Frame : FirstBeforeFatFrame;
                    }
                    else if (isAfterMissing)
                    {
                        t.WaitingForMissing++;
                    }

                    break;
                case PlusVReason.OtherExtension:
                    t.OtherExtension++;
                    break;
                default:
                    t.Decoded += r.IsDecoded ? 1 : 0;
                    t.ChannelsDiffer += r.IsDecoded ? 0 : 1;
                    // Frames without data count as missing only where data follow them.
                    t.Missing += pendingMissing;
                    pendingMissing = 0;
                    break;
            }

            if (!r.IsRead)
            {
                sinceFat = -1;
                continue;
            }

            if ((r.Flags & PlusVFlags.Short) != 0)
            {
                t.ShortFrames++;
            }
            else
            {
                t.LongFrames++;
            }

            PlusVState state = PlusVState.Read(store.Span(r.Data, PlusVState.SnapshotBytes));
            ReadOnlySpan<byte> bytes = store.Span(r.Data, PlusVState.SnapshotBytes + r.DataLength)[PlusVState.SnapshotBytes..];
            int at = 0;
            for (int b = 0; b < r.Blocks; b++)
            {
                bool isFat = b == 0 && (r.Flags & PlusVFlags.Fat) != 0;
                if (PlusVSyntax.Read(bytes, bytes.Length, at, ref state, isFat, out PlusVBlock block) != PlusVFault.None)
                {
                    break;
                }

                at += block.Length;
                if (isFat)
                {
                    if (sinceFat >= 0)
                    {
                        t.LongestFatDistance = Math.Max(t.LongestFatDistance, sinceFat);
                        if (sinceFat > 66)
                        {
                            t.LateFatBlocks++;
                            FirstLateFrame = FirstLateFrame < 0 ? r.Frame : FirstLateFrame;
                        }
                    }

                    t.FatBlocks++;
                    t.WithFat++;
                    sinceFat = 0;
                    hasFat = true;
                    isAfterMissing = false;
                    t.Steps |= 1 << state.Step;
                    if ((r.Flags & PlusVFlags.Mismatch) != 0)
                    {
                        t.MismatchedChannels = FirstMismatchFrame < 0 ? r.Channels : t.MismatchedChannels;
                        t.ChannelMismatches++;
                        FirstMismatchFrame = FirstMismatchFrame < 0 ? r.Frame : FirstMismatchFrame;
                    }

                    t.HighestBand = Math.Max(t.HighestBand, state.Bands - 1);
                }
                else
                {
                    t.LeanBlocks++;
                }

                // The range in use starts at the lowest band in a half-rate stream; a full-rate stream leaves the bands its core covers mute.
                for (int band = 0; band < t.LowestBand && band < state.Bands; band++)
                {
                    if (IsHalfRate || state.Noise[band] != 0 || state.Noise[7 + band] != 0)
                    {
                        t.LowestBand = band;
                    }
                }

                sinceFat += sinceFat >= 0 ? 1 : 0;
                t.Blocks++;
                t.Sines[System.Numerics.BitOperations.PopCount((uint)block.Sines)]++;
                t.Transitions += block.IsTransition ? 1 : 0;
            }
        }
    }

    // The index of the record of the frame, or -1.
    public int FindRecord(int frame)
    {
        int low = 0;
        int high = Records.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            (low, high) = Records[middle].Frame < frame ? (middle + 1, high) : (low, middle);
        }

        return low < Records.Count && Records[low].Frame == frame ? low : -1;
    }
}
