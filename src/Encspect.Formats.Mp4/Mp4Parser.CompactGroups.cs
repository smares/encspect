using System.Globalization;
using Encspect.Core;

namespace Encspect.Formats.Mp4;

// The compact sample to group box (ISO/IEC 14496-12 8.9.5), and the runs it and the sbgp box leave for the audio pre-roll group.
public sealed partial class Mp4Parser
{
    private const int MaxListedIndices = 32;

    // The largest csgp box whose runs are kept: a run can take one byte of the box and 12 of memory.
    private const long MaxKeptCompactBytes = 1 << 23;

    private static GroupRuns? KeptRuns(State state, string grouping) =>
        grouping == "prol" && state.ParentType == "stbl" && state.Track is { PreRollRuns: null } track ? track.PreRollRuns = new GroupRuns() : null;

    private static void CompactSampleToGroup(State state, Node node, BoxFields f)
    {
        long flagsAt = f.Position + 1;
        (int version, uint flags) = FullBox(node, f);
        CheckGroupPlacement(state, node);
        if (version != 0)
        {
            if (state.ParentType == "stbl" && state.Track is { } owner)
            {
                owner.HasUnreadCompactGroups = true;
            }

            state.Findings.AddNow(Severity.Warning, "mp4.csgp-invalid", $"The csgp box at 0x{node.Offset:X} has version {version}; ISO/IEC 14496-12 8.9.5 defines 0, so its runs are not read.", node);
            return;
        }

        // The 24 bits of flags hold four fields (8.9.5.1); each code 0 to 3 stands for a field of 4, 8, 16 or 32 bits.
        int patternBits = 4 << (int)((flags >> 4) & 3);
        int countBits = 4 << (int)((flags >> 2) & 3);
        int indexBits = 4 << (int)(flags & 3);
        node.Add(Node.FromBits("Fragment Local Indices", flagsAt, 16, 17, NodeValue.Boolean((flags & 0x80) != 0), description: Explain.FragmentLocalIndices));
        node.Add(Node.FromBits("HasGroupingTypeParameter", flagsAt, 17, 18, NodeValue.Boolean((flags & 0x40) != 0), description: Explain.HasGroupingTypeParameter));
        node.Add(Node.FromBits("Pattern Length Size", flagsAt, 18, 20, NodeValue.Integer(patternBits, "bits"), description: Explain.PatternLengthSize));
        node.Add(Node.FromBits("Sample Count Size", flagsAt, 20, 22, NodeValue.Integer(countBits, "bits"), description: Explain.SampleCountSize));
        node.Add(Node.FromBits("Index Size", flagsAt, 22, 24, NodeValue.Integer(indexBits, "bits"), description: Explain.IndexSize));

        // In a track fragment the flag makes the most significant bit of an index name the description box; a sample table has only its own (8.9.5.3).
        uint localBit = (flags & 0x80) != 0 && state.ParentType == "traf" ? 1u << (indexBits - 1) : 0;
        if ((flags & 0x80) != 0 && state.ParentType == "stbl")
        {
            state.Findings.AddNow(Severity.Warning, "mp4.csgp-invalid",
                $"The csgp box at 0x{node.Offset:X} sets the fragment-local flag in a sample table, where ISO/IEC 14496-12 8.9.5.3 asks for 0; its indices are shown as stored.", node);
        }

        if (patternBits == 4 && countBits != 4)
        {
            state.Findings.AddNow(Severity.Warning, "mp4.csgp-invalid",
                $"The csgp box at 0x{node.Offset:X} has pattern lengths of 4 bits and sample counts of {countBits} bits; ISO/IEC 14496-12 8.9.5.3 asks for 4 bits for both.", node);
        }

        string grouping = f.FourCc(node, "Grouping Type", Explain.GroupingType);
        node.Value = grouping;
        if ((flags & 0x40) != 0)
        {
            f.U32(node, "Grouping Type Parameter", Explain.GroupingTypeParameter);
        }

        // Claimed before the patterns are read: runs that are not read whole leave every sample's group unknown.
        GroupRuns? runs = KeptRuns(state, grouping);
        if (f.Remaining > MaxKeptCompactBytes)
        {
            runs = null;
        }

        uint count = f.Count32(node, "Patterns", Explain.PatternCount);
        int pairBits = patternBits + countBits;
        if (count * (long)pairBits > f.Remaining * 8)
        {
            throw new EndOfStreamException();
        }

        // The lengths and counts of all patterns come first, then the indices of all patterns, packed without gaps.
        long pairsAt = f.Position;
        var pairs = new BitCursor(f, pairsAt);
        var indices = new BitCursor(f, pairsAt + (((count * (long)pairBits) + 7) / 8));
        long listedIndexBit = 0;
        var listed = new List<(uint Length, uint Samples)>();
        bool isInvalid = false;
        long indexCount = 0;
        for (uint i = 0; i < count; i++)
        {
            if (i % 4096 == 0)
            {
                state.Context.CancellationToken.ThrowIfCancellationRequested();
            }

            uint length = pairs.Read(patternBits);
            uint samples = pairs.Read(countBits);
            isInvalid |= length == 0 || samples < length;
            if (i < MaxListedEntries)
            {
                listed.Add((length, samples));
                long bit = i * (long)pairBits;
                var pattern = Node.FromBits("Pattern", pairsAt, bit, bit + pairBits, $"{Counts.Of(samples, "sample", "samples")}, pattern of {Counts.Number(length)}", description: Explain.CompactPattern);
                pattern.Add(Node.FromBits("Pattern Length", pairsAt, bit, bit + patternBits, NodeValue.Count(length), description: Explain.PatternLength));
                pattern.Add(Node.FromBits("Sample Count", pairsAt, bit + patternBits, bit + pairBits, NodeValue.Count(samples), description: Explain.PatternSampleCount));
                node.Add(pattern);
            }

            indexCount += length;
        }

        if (indexCount > (f.End - indices.Start) * 8 / indexBits)
        {
            throw new EndOfStreamException();
        }

        // A second pass over the pairs, now that the indices are known to be there.
        pairs = new BitCursor(f, pairsAt);
        uint read = runs is null ? Math.Min(count, MaxListedEntries) : count;
        var shown = new List<uint>(MaxListedIndices);
        for (uint i = 0; i < read; i++)
        {
            if (i % 4096 == 0)
            {
                state.Context.CancellationToken.ThrowIfCancellationRequested();
            }

            uint length = pairs.Read(patternBits);
            uint samples = pairs.Read(countBits);
            shown.Clear();
            runs?.Start(samples);
            for (uint j = 0; j < length; j++)
            {
                if (runs is null && j == MaxListedIndices)
                {
                    indices.Skip((length - j) * (long)indexBits);
                    break;
                }

                if (j % 4096 == 4095)
                {
                    state.Context.CancellationToken.ThrowIfCancellationRequested();
                }

                uint index = indices.Read(indexBits);
                runs?.Append(index);
                if (shown.Count < MaxListedIndices)
                {
                    shown.Add(index);
                }
            }

            if (i < MaxListedEntries)
            {
                long bits = length * (long)indexBits;
                string text = string.Join(" ", shown.Select(v => (v & localBit) != 0 ? $"local {(v ^ localBit).ToString(CultureInfo.InvariantCulture)}" : v.ToString(CultureInfo.InvariantCulture))) + (length > shown.Count ? " ..." : "");
                node.Add(Node.FromBits("Pattern Indices", indices.Start, listedIndexBit, listedIndexBit + bits, text, description: Explain.PatternIndices));
                listedIndexBit += bits;
            }
        }

        runs?.Complete();
        MoreEntries(node, count, pairsAt + (MaxListedEntries * (long)pairBits / 8), pairsAt + (((count * (long)pairBits) + 7) / 8));
        if (isInvalid)
        {
            state.Findings.AddNow(Severity.Warning, "mp4.csgp-invalid", $"The csgp box at 0x{node.Offset:X} has a pattern of no indices or of fewer samples than its pattern; ISO/IEC 14496-12 8.9.5.3 asks for at least one index and at least as many samples.", node);
        }
    }

    // Reads fields of up to 32 bits, most significant bit first, a byte at a time from a position of its own.
    private sealed class BitCursor(BoxFields f, long start)
    {
        private readonly BoxFields _bytes = new(f.Reader, start, f.End);
        private readonly byte[] _buffer = new byte[4096];
        private int _buffered;
        private int _next;
        private int _held;
        private int _left;

        public long Start => start;

        public uint Read(int bits)
        {
            uint value = 0;
            for (int need = bits; need > 0;)
            {
                if (_left == 0)
                {
                    _held = NextByte();
                    _left = 8;
                }

                int take = Math.Min(need, _left);
                value = (uint)(((ulong)value << take) | (uint)((_held >> (_left - take)) & ((1 << take) - 1)));
                _left -= take;
                need -= take;
            }

            return value;
        }

        public void Skip(long bits)
        {
            if (bits <= _left)
            {
                _left -= (int)bits;
                return;
            }

            bits -= _left;
            _left = 0;
            long bytes = bits / 8;
            if (bytes <= _buffered - _next)
            {
                _next += (int)bytes;
            }
            else
            {
                _bytes.Skip(bytes - (_buffered - _next));
                _next = _buffered;
            }

            if (bits % 8 != 0)
            {
                Read((int)(bits % 8));
            }
        }

        private byte NextByte()
        {
            if (_next == _buffered)
            {
                if (_bytes.Remaining == 0)
                {
                    throw new EndOfStreamException();
                }

                _buffered = (int)Math.Min(_buffer.Length, _bytes.Remaining);
                _bytes.Fill(_buffer.AsSpan(0, _buffered));
                _next = 0;
            }

            return _buffer[_next++];
        }
    }

    // The runs of a sample group: a count of samples and the description indices they cycle through (one for an sbgp run).
    private sealed class GroupRuns
    {
        private readonly List<(uint Samples, int First, int Length)> _runs = [];
        private readonly List<uint> _indices = [];

        public int Count => _runs.Count;

        // Whether every run of the box was read.
        public bool IsComplete { get; private set; }

        public void Complete() => IsComplete = true;

        public void Add(uint samples, uint index)
        {
            Start(samples);
            Append(index);
        }

        public void Start(uint samples) => _runs.Add((samples, _indices.Count, 0));

        public void Append(uint index)
        {
            _indices.Add(index);
            (uint samples, int first, int length) = _runs[^1];
            _runs[^1] = (samples, first, length + 1);
        }

        public uint Samples(int run) => _runs[run].Samples;

        // The index of the sample that is offset samples into the run; 0, no group, for a pattern of no indices.
        public uint Index(int run, long offset)
        {
            (_, int first, int length) = _runs[run];
            return length == 0 ? 0 : _indices[first + (int)(offset % length)];
        }
    }
}
