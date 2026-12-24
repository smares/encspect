using Encspect.Core;

namespace Encspect.Formats.MpegAudio.PlusV;

// Why a frame's data are not decoded (docs/design/mp3v.md, "Decisions per frame").
internal enum PlusVReason : byte
{
    None,
    NoData,
    DataInvalid,
    Waiting,
}

[Flags]
internal enum PlusVFlags : byte
{
    None = 0,
    Fat = 1,
    Short = 2,
    FewerBlocks = 4,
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
}

// The state and records of one stream of Layer III frames, at a core rate PlusV can double or keep (MPEG-1 and MPEG-2). Only the stream's
// first 35 frames are read before it is known to carry PlusV data; a stream that does not is forgotten.
internal sealed class PlusVScan(int coreRate, int coreChannels, ByteStore store)
{
    public const int EvidenceFrames = 34;

    private PlusVState _state;
    private bool _isWaiting = true;
    private bool _isCandidate;
    private int _processed;

    public int CoreRate => coreRate;

    public int CoreChannels => coreChannels;

    // Half-rate where the core is MPEG-2: the output rate is twice the core's (nothing in the bit stream says; the core does).
    public bool IsHalfRate => coreRate < 32000;

    public int OutputRate => IsHalfRate ? coreRate * 2 : coreRate;

    public bool HasEvidence { get; private set; }

    // No evidence within the first frames: nothing further is read.
    public bool IsDead => !HasEvidence && _processed > EvidenceFrames;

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

    // Processes one frame's segment. data holds its first bytes (up to PlusVSyntax.MaximumFrameBytes) and length its whole size; a null data
    // is a segment the reservoir could not place (lost or damaged frames). ranges are the file ranges of data's bytes. isAfterGap: MP3 frames
    // were lost between the frame before and this one.
    public void Process(int frame, byte[]? data, int length, IReadOnlyList<ByteRange>? ranges, bool isAfterGap, bool isLast)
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
        if (isAfterGap)
        {
            _isWaiting = true;
        }

        var record = new PlusVRecord { Frame = frame, Offset = -1 };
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
            stored = ReadFrame(data, length, isLast, ref record);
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
        }

        _isCandidate = record.IsDecoded && (record.Flags & PlusVFlags.Fat) != 0 && _processed < EvidenceFrames;
        Records.Add(record);
        _processed++;
        if (IsDead)
        {
            Records = new ChunkedList<PlusVRecord>();
            Ranges = [];
        }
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

    // A lean frame whose values cannot be read: the headers of up to three blocks with consecutive counters.
    private static int WaitingBlocks(byte[] data, int length, ref PlusVRecord record)
    {
        int at = 0;
        int previous = -1;
        for (int i = 0; i < 3 && PlusVSyntax.ReadLeanHeader(data, length, at, out PlusVBlock block); i++)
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
            return Math.Min(data.Length, PlusVSyntax.MaximumBlockBytes);
        }

        record.Reason = PlusVReason.Waiting;
        return at;
    }

    // A frame of two or three blocks: a mixed one (a fat block first) or a lean one.
    private int ReadFrame(byte[] data, int length, bool isLast, ref PlusVRecord record)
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

            if (i > 0 && isLast && PlusVSyntax.IsAbsent(data.AsSpan(Math.Min(at, data.Length)), length - at))
            {
                record.Flags |= PlusVFlags.FewerBlocks;
                break;
            }

            record.Reason = PlusVReason.DataInvalid;
            record.Fault = fault;

            // The failed block's bytes are kept so that its header can be shown.
            int rest = Math.Max(0, data.Length - at);
            return at + Math.Min(rest, PlusVSyntax.MaximumBlockBytes);
        }

        _state = state;
        _isWaiting = false;
        return at;
    }

    // The stream's end: the evidence of a mixed frame that ends it, and the tallies.
    public void Finish()
    {
        HasEvidence |= _isCandidate;
        if (!HasEvidence)
        {
            Records = new ChunkedList<PlusVRecord>();
            Ranges = [];
            return;
        }

        PlusVTally t = Tally;
        bool hasFat = false;
        bool isAfterMissing = false;
        int pendingMissing = 0;
        int sinceFat = -1;
        for (int i = 0; i < Records.Count; i++)
        {
            PlusVRecord r = Records[i];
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
                default:
                    t.Decoded++;
                    // Frames without data count as missing only where data follow them.
                    t.Missing += pendingMissing;
                    pendingMissing = 0;
                    break;
            }

            if (!r.IsDecoded)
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
                    if (state.Channels != coreChannels)
                    {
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
