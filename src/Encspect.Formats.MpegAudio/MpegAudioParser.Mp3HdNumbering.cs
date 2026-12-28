using System.Collections;
using Encspect.Core;
using Encspect.Formats.MpegAudio.Mp3Hd;

namespace Encspect.Formats.MpegAudio;

// Which lossless frame each MP3 frame goes with after frames were lost or repeated (docs/design/mp3hd.md, section 11). An MP3 frame's offset is its number less
// its place in the file: it changes only where frames are gone or repeated, so it is followed while the checks hold, and where one fails the offset whose checks
// hold is searched for.
public sealed partial class MpegAudioParser
{
    private sealed class Mp3HdNumbering
    {
        // The candidates of a search lie this far on either side of the present offset, of the proposed one and of the last.
        private const int SearchWindow = 8;

        // The rivals that a unit's offset is proven against lie this far on either side of it.
        private const int ProofWindow = 64;

        // The bits of checks that hold under one offset and fail under another that tell them apart. 16 were seen to agree by chance.
        private const int ProofBits = 32;

        // The delay that the MP3's Original File Length block states. mp3HD encoder 1.5.0 writes 2 + (samples + delay) / 1,152 MP3 frames, the information
        // frame included, rounded down.
        private const long Mp3EncoderDelay = 1201;

        // The MP3 frames in file order, without information frames.
        private readonly List<int> _frames = [];
        private readonly List<bool> _followsGap = [];
        private readonly ChunkedList<Mp3HdFrame> _lossless;
        private readonly ParseContext _context;

        // Per MP3 frame, and per granule of it: whether its lines are there to compare, their sum and whether one of them is not zero.
        private bool[] _isComputed = [];
        private uint[] _sums = [];
        private bool[] _hasLines = [];

        // Per MP3 frame the offset that the table's places or the distance give it, and the offset found; null where neither gives one.
        private int?[] _proposed = [];
        private int?[] _offsets = [];

        // The offset of the last frame where the sizes or the sample count give it, and whether the first is known to be 0.
        private int? _last;
        private bool _isFirstKnown;
        private bool _needsProof;

        private Mp3HdNumbering(ParseContext context, ChunkedList<Mp3HdFrame> lossless)
        {
            _context = context;
            _lossless = lossless;
        }

        // Audio is each MP3 frame at its number, -1 where the frame of a number is lost. Proven is set where numbers must be proven. FrameCount is the number of
        // frames the stream had where the sample count gives it. Change is the first number from which the offset is another and by how much, Changes how many.
        internal sealed record Numbers(List<int> Audio, BitArray? Proven, long? FrameCount, (int Unit, int By)? Change, int Changes);

        // Null where nothing calls for the numbering: no check fails, no bytes are lost between the frames and the sizes fit.
        public static Numbers? Find(StreamState state, int first, Mp3HdData data, bool isSizeOff, List<int> proposal, ChunkedList<Mp3HdFrame> lossless)
        {
            var numbering = new Mp3HdNumbering(state.Context!, lossless) { _needsProof = isSizeOff };
            bool hasGap = false;
            foreach ((int i, bool followsGap) in StreamAudioFrames(state, first))
            {
                numbering._frames.Add(i);
                numbering._followsGap.Add(followsGap);
                hasGap |= followsGap;
            }

            bool hasFailed = false;
            for (int i = 0; i < lossless.Count && !hasFailed; i++)
            {
                hasFailed = !lossless[i].IsLost && lossless[i].HasCheck(Mp3HdCheck.Fails);
            }

            if (!isSizeOff && !hasGap && !hasFailed)
            {
                return null;
            }

            int count = numbering._frames.Count;
            numbering._isFirstKnown = state.Build.Frames[first].IsVbrHeader;
            if (!isSizeOff)
            {
                numbering._last = 0;
            }
            else if (data.SampleCount is { } samples and > 0 && samples < int.MaxValue)
            {
                numbering._last = (int)(1 + ((samples + Mp3EncoderDelay) / SamplesPerMp3HdFrame)) - count;
            }

            numbering._isFirstKnown |= numbering._last == 0;
            numbering.ComputeLines(state, state.Build.Frames[first].Parsed.IsMono ? 1 : 2);
            numbering.Propose(proposal);
            numbering.FollowOffsets();
            return numbering.Result(isSizeOff);
        }

        private void ComputeLines(StreamState state, int channels)
        {
            int count = _frames.Count;
            _isComputed = new bool[count];
            _sums = new uint[2 * count];
            _hasLines = new bool[2 * count];
            var mp3 = new Mp3HdMp3Frames(state, _frames, channels);
            for (int j = 0; j < count; j++)
            {
                _context.CancellationToken.ThrowIfCancellationRequested();
                _isComputed[j] = mp3.TryCompute(j) && !mp3.IsDamaged;
                mp3.Result.Sums.CopyTo(_sums, 2 * j);
                mp3.Result.HasLines.CopyTo(_hasLines, 2 * j);
            }
        }

        private void Propose(List<int> proposal)
        {
            _proposed = new int?[_frames.Count];
            int j = 0;
            for (int u = 0; u < proposal.Count; u++)
            {
                if (proposal[u] < 0)
                {
                    continue;
                }

                while (_frames[j] != proposal[u])
                {
                    j++;
                }

                _proposed[j] = u - j;
            }
        }

        // What the check of a granule says when MP3 frame j has offset d: -1 where it fails, else the bits of it that can tell this offset from another, 0 where
        // there is no check to compare or both parts are silent.
        private int Check(int j, int granule, int d)
        {
            long k = (long)j + d - 1;
            if (k == -1)
            {
                return 0;
            }

            if (k < 0 || k >= _lossless.Count)
            {
                return -1;
            }

            ref readonly Mp3HdFrame frame = ref _lossless[(int)k];
            if (!_isComputed[j] || frame.IsLost || granule >= frame.Granules)
            {
                return 0;
            }

            Mp3HdGranule stored = frame.Granule(granule);
            if (stored.Check == Mp3HdCheck.Unchecked)
            {
                return 0;
            }

            int at = (2 * j) + granule;
            if (!stored.Holds(_sums[at]))
            {
                return -1;
            }

            return stored.IsResidualZero && !_hasLines[at] ? 0 : stored.CheckBits;
        }

        // Follows the offset through the runs of frames between lost bytes, searching where a check fails and at the start of a run.
        private void FollowOffsets()
        {
            int count = _frames.Count;
            _offsets = new int?[count];
            int? present = _isFirstKnown ? 0 : null;
            for (int from = 0, end; from < count; from = end)
            {
                for (end = from + 1; end < count && !_followsGap[end]; end++)
                {
                }

                // Only the stream's start, with its frames where they belong, goes on without a search.
                bool isAnchored = from == 0 && _isFirstKnown && _proposed[0] == 0;
                present = FollowRun(from, end, isAnchored ? 0 : null, present);
            }
        }

        // here is the offset that holds at the run's start, null after lost bytes. Returns the offset that the next run starts from.
        private int? FollowRun(int from, int end, int? here, int? present)
        {
            while (from < end)
            {
                _context.CancellationToken.ThrowIfCancellationRequested();
                if (here is { } holding)
                {
                    while (from < end && Check(from, 0, holding) >= 0 && Check(from, 1, holding) >= 0)
                    {
                        _offsets[from++] = holding;
                    }

                    if (from == end)
                    {
                        break;
                    }
                }

                int? assumed = here ?? _proposed[from];
                if (Search(from, end, Candidates(present, _proposed[from], from)) is not var (start, done, found))
                {
                    Array.Fill(_offsets, assumed, from, end - from);
                    return assumed ?? present;
                }

                _needsProof |= found != assumed;
                Array.Fill(_offsets, here ?? found, from, start - from);
                Array.Fill(_offsets, found, start, done - start + 1);
                here = present = found;
                from = done + 1;
            }

            return here ?? present;
        }

        private int[] Candidates(int? present, int? proposed, int at)
        {
            var candidates = new SortedSet<int>();
            foreach (int? center in (ReadOnlySpan<int?>)[present, proposed, _last])
            {
                Add(center);
            }

            if (candidates.Count == 0)
            {
                Add(0);
            }

            return [.. candidates];

            void Add(int? center)
            {
                for (int d = -SearchWindow; center is { } c && d <= SearchWindow; d++)
                {
                    // No frame has a number below 0.
                    if (at + c + d >= 0)
                    {
                        candidates.Add(c + d);
                    }
                }
            }
        }

        // The first offset that is told from every other candidate by ProofBits bits, held against each frame in turn: where its unbroken row starts and where
        // the proof is complete. Null where none is by the end of the run; two that agree never are.
        private (int Start, int Done, int Offset)? Search(int from, int end, int[] candidates)
        {
            int n = candidates.Length;
            var bits = new int[n * n];
            var start = new int[n];
            Array.Fill(start, from);
            var checks = new (int First, int Second)[n];
            for (int j = from; j < end; j++)
            {
                _context.CancellationToken.ThrowIfCancellationRequested();
                for (int a = 0; a < n; a++)
                {
                    checks[a] = (Check(j, 0, candidates[a]), Check(j, 1, candidates[a]));
                }

                for (int a = 0; a < n; a++)
                {
                    (int first, int second) = checks[a];
                    Span<int> row = bits.AsSpan(a * n, n);
                    if (first < 0 || second < 0)
                    {
                        start[a] = j + 1;
                        row.Clear();
                        continue;
                    }

                    bool isProven = true;
                    for (int b = 0; b < n; b++)
                    {
                        if (b != a)
                        {
                            row[b] = Math.Min(ProofBits, row[b] + (checks[b].First < 0 ? first : 0) + (checks[b].Second < 0 ? second : 0));
                            isProven &= row[b] == ProofBits;
                        }
                    }

                    if (isProven)
                    {
                        return (start[a], j, candidates[a]);
                    }
                }
            }

            return null;
        }

        // Per MP3 frame, whether its offset is proven on both sides within the stretch of that offset: at or before it, and at or after it.
        private bool[] Prove()
        {
            int count = _frames.Count;
            var proven = new bool[count];
            int? before = null;
            for (int from = 0, end; from < count; from = end)
            {
                for (end = from + 1; end < count && _offsets[end] == _offsets[from]; end++)
                {
                }

                if (_offsets[from] is not { } offset)
                {
                    continue;
                }

                int next = end;
                while (next < count && _offsets[next] is null)
                {
                    next++;
                }

                int[] rivals = Rivals(offset, before, next < count ? _offsets[next] : null);
                Span<bool> stretch = proven.AsSpan(from, end - from);
                stretch.Fill(true);
                Sweep(from, stretch, offset, rivals, isForward: true, from == 0 && offset == 0 && _isFirstKnown);
                Sweep(from, stretch, offset, rivals, isForward: false, end == count && offset == _last);
                before = offset;
            }

            // Digital silence is the same unit beside every MP3 frame that is silent, so it needs no proof.
            for (int j = 0; j < count; j++)
            {
                proven[j] |= _offsets[j] is { } offset && IsSilent(j, offset);
            }

            return proven;
        }

        private int[] Rivals(int offset, int? before, int? after)
        {
            var rivals = new SortedSet<int>(Enumerable.Range(offset - ProofWindow, (2 * ProofWindow) + 1));
            foreach (int? other in (ReadOnlySpan<int?>)[before, after, _last])
            {
                if (other is { } d)
                {
                    rivals.Add(d);
                }
            }

            rivals.Remove(offset);
            return [.. rivals];
        }

        // Clears the frames of the stretch that the checks from the one end, up to and with each frame, do not prove. A failed check starts the proof over.
        private void Sweep(int from, Span<bool> stretch, int offset, int[] rivals, bool isForward, bool isAnchored)
        {
            var bits = new int[rivals.Length];
            bool isProven = isAnchored;
            for (int i = 0; i < stretch.Length; i++)
            {
                _context.CancellationToken.ThrowIfCancellationRequested();
                int at = isForward ? i : stretch.Length - 1 - i;
                int j = from + at;
                int first = Check(j, 0, offset);
                int second = Check(j, 1, offset);
                if (first < 0 || second < 0)
                {
                    Array.Clear(bits);
                    isProven = false;
                }
                else if (!isProven)
                {
                    isProven = true;
                    for (int r = 0; r < rivals.Length; r++)
                    {
                        if (first > 0 || second > 0)
                        {
                            bits[r] = Math.Min(ProofBits, bits[r] + (first > 0 && Check(j, 0, rivals[r]) < 0 ? first : 0) + (second > 0 && Check(j, 1, rivals[r]) < 0 ? second : 0));
                        }

                        isProven &= bits[r] == ProofBits;
                    }
                }

                stretch[at] &= isProven;
            }
        }

        private bool IsSilent(int j, int offset)
        {
            long k = (long)j + offset - 1;
            if (k < 0 || k >= _lossless.Count || !_isComputed[j])
            {
                return false;
            }

            ref readonly Mp3HdFrame frame = ref _lossless[(int)k];
            if (frame.IsLost || frame.Granules < 2)
            {
                return false;
            }

            for (int g = 0; g < 2; g++)
            {
                Mp3HdGranule granule = frame.Granule(g);
                if (!granule.IsResidualZero || granule.Check == Mp3HdCheck.Unchecked || _hasLines[(2 * j) + g] || !granule.Holds(0))
                {
                    return false;
                }
            }

            return true;
        }

        // Each frame at its number: numbers left out get none, and a number given twice keeps its first frame.
        private Numbers Result(bool isSizeOff)
        {
            bool[]? proven = _needsProof ? Prove() : null;
            var audio = new List<int>();
            var units = new List<bool>();
            int lastNumbered = Array.FindLastIndex(_offsets, o => o is not null);
            (int Unit, int By)? change = null;
            int changes = 0;
            int present = 0;
            for (int j = 0; j < _frames.Count; j++)
            {
                if (_offsets[j] is not { } offset || j + offset < 0)
                {
                    // Lost frames behind the last numbered one still count.
                    if (j > lastNumbered)
                    {
                        audio.Add(-1);
                        units.Add(false);
                    }

                    continue;
                }

                int u = j + offset;
                if (offset != present)
                {
                    change ??= (u, offset - present);
                    changes++;
                    present = offset;
                }

                if (u < audio.Count)
                {
                    continue;
                }

                while (audio.Count < u)
                {
                    audio.Add(-1);
                    units.Add(false);
                }

                audio.Add(_frames[j]);
                units.Add(proven?[j] ?? true);
            }

            long? frameCount = isSizeOff && _last is { } last ? (long)last + _frames.Count : null;
            return new(audio, proven is null ? null : new BitArray(units.ToArray()), frameCount, change, changes);
        }
    }
}
