using Encspect.Core;

namespace Encspect.Formats.Ac3.Decoding;

// The decoder of one E-AC-3 program (an independent substream and the dependent substreams after it, Annex E 2.3.1.2): each substream is decoded by its own Eac3Substream, and their
// channels are merged into the program's layout by the channel locations they state (3.8): a dependent substream's channel at a location the program has replaces it, and one at
// another location extends the layout. The blocks of the substreams reach the merger at different times (a block with enhanced coupling waits for the next frame's first block), so
// a block is written when every substream of its unit has delivered it, in order. A gap, which one decoder notes for all the substreams, resets them and withholds the first block.
internal sealed class Eac3FrameDecoder : IFrameDecoder
{
    private const int BlockSamples = 256;

    private readonly DecodeContext _context;
    private readonly int _rate;
    private readonly Dictionary<int, IProgramSubstream> _substreams = [];
    private readonly SortedDictionary<long, Block> _slots = [];
    private IPcmSink? _sink;
    private List<Program.Token>? _layout;
    private int _channels;
    private long _withheldUntil;
    private bool _lostBefore;

    // Set until the first frame of a session that starts somewhere else than at the stream's beginning: its first block is written and left out of the measurements.
    private bool _startsLate;

    // The unit before this one failed its checksum: the first block after it depends on the state it left, so it is left out of the measurements.
    private bool _followsFailedUnit;

    // The samples of one block of the program (planar, 256 for each channel), and which substreams of its unit are to deliver theirs and have.
    private sealed class Block(int channels)
    {
        public float[] Samples { get; } = new float[channels * BlockSamples];
        public int Expected { get; set; }
        public int Got { get; set; }

        // The substream that wrote each output channel: a later substream replaces an earlier one's channel (3.8.2), whatever the order the blocks arrive in (a block that waits for its
        // next block is delivered a frame late).
        public int[] Owner { get; } = [.. Enumerable.Repeat(-1, channels)];
    }

    public Eac3FrameDecoder(DecodeContext context, SyncFrame header)
    {
        _context = context;
        _startsLate = context.Setup.StartsLate;
        _rate = header.SampleRate;
    }

    public int Decode(in CodedFrame frame)
    {
        SampleBuffers lent = _context.LentBuffers;
        if (!frame.IsWalked || lent.IsEmpty)
        {
            _context.AddFinding(Severity.Info, "decode.frame-too-large", $"The frame at 0x{frame.Bytes.FileStart:X} could hold more values than the host lends buffers for, so it is not decoded.");
            _lostBefore = true;
            return 0;
        }

        _context.CancellationToken.ThrowIfCancellationRequested();
        long firstSample = frame.FirstSample;
        long keepFrom = firstSample - (4L * frame.Samples);
        _silenced.RemoveAll(s => s.To <= keepFrom);
        var r = new IntReader(lent.Narrow);
        if (lent.Narrow.Length > 0 && lent.Narrow[0] == -1)
        {
            r.Next();
        }

        int layoutCount = r.Next();
        var layout = new List<Program.Token>(layoutCount);
        for (int i = 0; i < layoutCount; i++)
        {
            layout.Add((Program.Token)r.Next());
        }

        if (_layout is null)
        {
            _layout = layout;
            _channels = layoutCount;
        }

        WithholdReason? damage = frame.FollowsGap || _lostBefore ? WithholdReason.AfterGap : _followsFailedUnit ? WithholdReason.ChecksumFailed : null;
        if (damage == WithholdReason.AfterGap)
        {
            foreach (IProgramSubstream substream in _substreams.Values)
            {
                substream.WithholdPending(WithholdReason.AfterGap);
                substream.FlushPending();
            }

            WriteReady(force: true);
            _pre?.Flush(isGap: true);
            // Also in a session that starts here, whose first frames' corrections would read what is not there.
            (_pre ??= NewPreNoise()).MarkResumed(frame.FirstSample);
            // The last lost frame started a frame before this one.
            _pre.MarkUnknown(Math.Max(0, frame.FirstSample - frame.Samples), WithholdReason.AfterGap);
            _lostBefore = false;
            foreach (IProgramSubstream substream in _substreams.Values)
            {
                substream.Reset();
            }

            _followsFailedUnit = false;
            _context.Withhold(frame.FirstSample, BlockSamples, WithholdReason.AfterGap);
            _withheldUntil = Math.Max(_withheldUntil, frame.FirstSample + BlockSamples);
        }
        else if (_startsLate)
        {
            // What the first frames' corrections would read, and what an unknown frame before could have rewritten, is not there.
            (_pre ??= NewPreNoise()).MarkResumed(frame.FirstSample);
            _pre.MarkUnknown(Math.Max(0, frame.FirstSample - frame.Samples), WithholdReason.AfterGap);
            _context.WithholdFromMeasurements(frame.FirstSample, BlockSamples, WithholdReason.AfterGap);
        }
        else if (damage == WithholdReason.ChecksumFailed)
        {
            // The first block's overlap is the failed unit's last, which the decoder kept: the span a gap withholds (docs/design/damaged-units.md).
            _context.WithholdFromMeasurements(frame.FirstSample, BlockSamples);
        }

        _followsFailedUnit = frame.FailsChecksum;
        _startsLate = false;
        if (frame.FailsChecksum)
        {
            // Pre-noise corrections of later frames copy from this frame's output and the block it taints (A/52 Annex E 3.7).
            (_pre ??= NewPreNoise()).MarkDamaged(frame.FirstSample, frame.FirstSample + frame.Samples + BlockSamples);
            _pre.MarkUnknown(frame.FirstSample, WithholdReason.ChecksumFailed);
            foreach (IProgramSubstream substream in _substreams.Values)
            {
                substream.WithholdPending(WithholdReason.ChecksumFailed);
            }
        }

        int substreams = r.Next();
        int blocks = frame.Samples / BlockSamples;
        var present = new HashSet<int>();
        var transients = new List<(int Id, int Slot, long Location, int Length)>();
        var silencedIds = new HashSet<int>();
        var lastOwner = new Dictionary<int, int>();
        // Each substream's records are read in turn; the slots of the unit's blocks expect every substream that has a frame in it.
        for (int i = 0; i < blocks; i++)
        {
            BlockAt(frame.FirstSample + ((long)i * BlockSamples)).Expected = 0;
        }

        for (int i = 0; i < substreams; i++)
        {
            int key = r.Next();
            int id = key & 0xFF;
            bool isCore = (key & 0x100) != 0;
            bool isSilenced = (key & DecodeFeed.FailedCrcKey) != 0;
            int count = r.Next();
            int[] slots = [.. r.Take(count).ToArray()];
            int acmod = r.Next();
            bool lfe = r.Next() != 0;
            int unitBlocks = r.Next();
            if (unitBlocks != blocks)
            {
                throw new InvalidDataException("A dependent substream has another number of blocks than the independent one");
            }

            if (!_substreams.TryGetValue(id, out IProgramSubstream? substream) || substream.Acmod != acmod || substream.HasLfe != lfe)
            {
                substream?.FlushPending();
                Action<long, float[], int, int> deliver = (first, planar, stride, offset) => Deliver(id, first, planar, stride, offset);
                substream = isCore ? new Ac3Substream(_context, acmod, lfe, _rate, deliver) : new Eac3Substream(_context, acmod, lfe, deliver);
                _substreams[id] = substream;
            }

            present.Add(id);
            for (int b = 0; b < blocks; b++)
            {
                BlockAt(frame.FirstSample + ((long)b * BlockSamples)).Expected |= 1 << id;
            }

            _slotsOf[id] = slots;
            if (isSilenced)
            {
                // The blocks of this syncframe are replaced by silence (Annex E 3.2); the substream is still decoded, so its state is kept, but its transient data is not applied.
                _silenced.Add((id, frame.FirstSample, frame.FirstSample + frame.Samples));
                silencedIds.Add(id);
            }

            substream.DecodeUnit(ref r, frame.FirstSample, blocks);
            foreach ((int channel, int location, int length) in substream.Transients)
            {
                if (channel < slots.Length && slots[channel] >= 0)
                {
                    transients.Add((id, slots[channel], frame.FirstSample + location, length));
                }
            }

            foreach (int slotOfChannel in slots)
            {
                if (slotOfChannel >= 0)
                {
                    lastOwner[slotOfChannel] = Math.Max(lastOwner.GetValueOrDefault(slotOfChannel, -1), id);
                }
            }
        }

        // Enhanced coupling in the first block after damage takes its coefficients from the damaged block's coupling channel, and its overlap carries them into the next block.
        if (damage is { } reason && present.Any(id => _substreams[id].StartsWithEnhancedCoupling))
        {
            _context.WithholdFromMeasurements(frame.FirstSample + BlockSamples, BlockSamples, reason);
            (_pre ??= NewPreNoise()).MarkDamaged(frame.FirstSample + BlockSamples, frame.FirstSample + (2L * BlockSamples), reason);
        }

        // A channel a later substream replaces takes that substream's pre-noise processing data, not the earlier one's.
        foreach ((int id, int outputSlot, long location, int length) in transients)
        {
            if (lastOwner[outputSlot] == id && !silencedIds.Contains(id))
            {
                (_pre ??= NewPreNoise()).Add(outputSlot, location, length, frame.FailsChecksum);
            }
        }

        if (silencedIds.Count > 0)
        {
            (_pre ??= NewPreNoise()).MarkSilenced(SilencedSlots(lastOwner, silencedIds), frame.FirstSample, frame.FirstSample + frame.Samples);
        }

        // A substream with no frame in this unit has lost its overlap.
        foreach ((int id, IProgramSubstream substream) in _substreams)
        {
            if (!present.Contains(id))
            {
                substream.WithholdPending(WithholdReason.AfterGap);
                substream.FlushPending();
                substream.Reset();
            }
        }

        WriteReady(force: false);
        long first = Math.Max(frame.FirstSample, _withheldUntil);
        return (int)Math.Max(0, frame.Samples - (first - frame.FirstSample));
    }

    // The output slots whose samples a silenced substream writes: those it still owns after the substreams of the frame that replace channels (a higher ID takes a slot over, as Deliver does).
    internal static List<int> SilencedSlots(Dictionary<int, int> lastOwner, HashSet<int> silencedIds) => [.. lastOwner.Where(pair => silencedIds.Contains(pair.Value)).Select(pair => pair.Key)];

    private readonly Dictionary<int, int[]> _slotsOf = [];

    // The spans of the syncframes whose own CRC failed, by substream ID; a block a substream delivers late (enhanced coupling) is matched by its position.
    private readonly List<(int Id, long From, long To)> _silenced = [];

    private Block BlockAt(long first)
    {
        if (!_slots.TryGetValue(first, out Block? slot))
        {
            slot = new Block(_channels);
            _slots[first] = slot;
        }

        return slot;
    }

    // A block of 256 samples a substream finished: its channels go to the program's channels by the slots the unit gave.
    private void Deliver(int id, long first, float[] planar, int stride, int offset)
    {
        Block slot = BlockAt(first);
        int[] slots = _slotsOf[id];
        bool isSilenced = false;
        foreach ((int silencedId, long from, long to) in _silenced)
        {
            isSilenced |= silencedId == id && first >= from && first < to;
        }

        for (int c = 0; c < slots.Length; c++)
        {
            if (slots[c] >= 0 && id >= slot.Owner[slots[c]])
            {
                slot.Owner[slots[c]] = id;
                if (isSilenced)
                {
                    Array.Clear(slot.Samples, slots[c] * BlockSamples, BlockSamples);
                }
                else
                {
                    Array.Copy(planar, (c * stride) + offset, slot.Samples, slots[c] * BlockSamples, BlockSamples);
                }
            }
        }

        slot.Got |= 1 << id;
    }

    // Writes the blocks at the front that every expected substream has delivered (all of them, where force), as one run of consecutive blocks.
    private void WriteReady(bool force)
    {
        var run = new List<(long First, Block Slot)>();
        foreach ((long first, Block slot) in _slots)
        {
            if (!force && (slot.Got & slot.Expected) != slot.Expected)
            {
                break;
            }

            run.Add((first, slot));
        }

        foreach ((long first, _) in run)
        {
            _slots.Remove(first);
        }

        int at = 0;
        while (at < run.Count)
        {
            int end = at + 1;
            while (end < run.Count && run[end].First == run[end - 1].First + BlockSamples)
            {
                end++;
            }

            Write(run, at, end);
            at = end;
        }
    }

    private void Write(List<(long First, Block Slot)> run, int from, int to)
    {
        int skipBlocks = 0;
        while (from + skipBlocks < to && run[from + skipBlocks].First + BlockSamples <= _withheldUntil)
        {
            skipBlocks++;
        }

        int blocks = to - from - skipBlocks;
        if (blocks <= 0)
        {
            return;
        }

        int length = blocks * BlockSamples;
        var planar = new float[_channels * length];
        for (int b = 0; b < blocks; b++)
        {
            float[] samples = run[from + skipBlocks + b].Slot.Samples;
            for (int c = 0; c < _channels; c++)
            {
                Array.Copy(samples, c * BlockSamples, planar, (c * length) + (b * BlockSamples), BlockSamples);
            }
        }

        (_pre ??= NewPreNoise()).Append(run[from + skipBlocks].First, planar, length);
    }

    private PreNoise? _pre;

    private PreNoise NewPreNoise() => new(_channels, Output, _context.AddWork, _context.WithholdFromMeasurements);

    private void Output(long first, float[] planar, int length)
    {
        _sink ??= _context.DeclareOutput(new PcmFormat(_rate, _channels, 32, SampleFormat.Float32) { ChannelLayout = Program.SpeakersOf(_layout!) });
        _sink.Write(new PcmBlock(first, length, _channels, length, planar));
    }

    public IReadOnlyList<ChecksumResult> Finish(DecodeEnd end)
    {
        foreach (IProgramSubstream substream in _substreams.Values)
        {
            // A lost last frame is a gap: the block that waited for its first one and the samples its transient data could have rewritten are left out.
            if (end.EndsAtLoss)
            {
                substream.WithholdPending(WithholdReason.AfterGap);
            }

            substream.FlushPending();
        }

        WriteReady(force: true);
        _pre?.Flush(isGap: end.EndsAtLoss);
        return [];
    }
}
