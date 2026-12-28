using Encspect.Core;

namespace Encspect.Formats.MpegAudio.Mp3Hd;

// An MP3 frame as the numbering takes it. FollowsGap: bytes that are no frames come before it. IsComputed: its lines are there to compare, with their sum per
// granule and whether one of them is not zero. Proposed is the offset that the table's places or the distance give it, null where neither gives one.
internal readonly record struct Mp3HdUnitFrame(bool FollowsGap, bool IsComputed, uint Sum0, uint Sum1, bool HasLines0, bool HasLines1, int? Proposed)
{
    public uint Sum(int granule) => granule == 0 ? Sum0 : Sum1;

    public bool HasLines(int granule) => granule == 0 ? HasLines0 : HasLines1;
}

// Which lossless frame each MP3 frame goes with after frames were lost or repeated (docs/design/mp3hd.md, section 11). An MP3 frame's offset is its number less
// its place in the file: it changes only where frames are gone or repeated, so it is followed while the checks hold, and where one fails the offset whose checks
// hold is searched for. last is the offset of the last frame where the sizes or the sample count give it; isFirstKnown, that the first is 0. isListShort: the
// reading ended before the lossless frames that the sample count needs, so that nothing is known past the last one read.
internal sealed class Mp3HdNumbering
{
    // The candidates of a search lie this far on either side of the present offset, of the proposed one and of the last.
    private const int SearchWindow = 8;

    // The rivals that a unit's offset is proven against lie this far on either side of it.
    private const int ProofWindow = 64;

    // The bits of checks that hold under one offset and fail under another that tell them apart. 16 were seen to agree by chance.
    private const int ProofBits = 32;

    private readonly Mp3HdUnitFrame[] _frames;
    private readonly ChunkedList<Mp3HdFrame> _lossless;
    private readonly int? _last;
    private readonly bool _isFirstKnown;
    private readonly bool _isListShort;
    private readonly CancellationToken _cancellation;
    private readonly int?[] _offsets;

    // Per MP3 frame, whether its offset is one that the checks were followed with, not the proposed one that no search confirmed.
    private readonly bool[] _isFollowed;
    private bool _needsProof;

    private Mp3HdNumbering(Mp3HdUnitFrame[] frames, ChunkedList<Mp3HdFrame> lossless, int? last, bool isFirstKnown, bool isListShort,
        CancellationToken cancellation)
    {
        _isListShort = isListShort;
        _frames = frames;
        _lossless = lossless;
        _last = last;
        _isFirstKnown = isFirstKnown;
        _cancellation = cancellation;
        _offsets = new int?[frames.Length];
        _isFollowed = new bool[frames.Length];
    }

    // Per MP3 frame its offset, null where none is known. Proven is set where numbers must be proven: needsProof (the MP3 stream has not the size the data give
    // it), or a search changed an offset. Change is the first number at which a search found the frames to be numbered anew, and by how much the offset changed
    // there, Changes how many such places there are.
    internal sealed record Outcome(int?[] Offsets, bool[]? Proven, (int Unit, int By)? Change, int Changes);

    public static Outcome Run(Mp3HdUnitFrame[] frames, ChunkedList<Mp3HdFrame> lossless, int? last, bool isFirstKnown, bool needsProof,
        CancellationToken cancellation, bool isListShort = false)
    {
        var numbering = new Mp3HdNumbering(frames, lossless, last, isFirstKnown, isListShort, cancellation) { _needsProof = needsProof };
        numbering.FollowOffsets();
        (var change, int changes) = numbering.Anew();
        return new(numbering._offsets, numbering._needsProof ? numbering.Prove() : null, change, changes);
    }

    // A number that only the table or the distance gives is no change, and neither is one of theirs that the checks confirm.
    private ((int Unit, int By)? First, int Count) Anew()
    {
        (int Unit, int By)? first = null;
        int count = 0;
        int present = 0;
        for (int j = 0; j < _frames.Length; j++)
        {
            if (_offsets[j] is { } offset && j + offset >= 0 && _isFollowed[j] && offset != present)
            {
                if (offset != _frames[j].Proposed)
                {
                    first ??= (j + offset, offset - present);
                    count++;
                }

                present = offset;
            }
        }

        return (first, count);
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

        if (k < 0)
        {
            return -1;
        }

        // Past a list that ended early, a check says nothing: failing there would tell a number apart where nothing is known.
        if (k >= _lossless.Count)
        {
            return _isListShort ? 0 : -1;
        }

        ref readonly Mp3HdFrame frame = ref _lossless[(int)k];
        if (!_frames[j].IsComputed || frame.IsLost || granule >= frame.Granules)
        {
            return 0;
        }

        Mp3HdGranule stored = frame.Granule(granule);
        if (stored.Check == Mp3HdCheck.Unchecked)
        {
            return 0;
        }

        Mp3HdUnitFrame frameOfMp3 = _frames[j];
        if (!stored.Holds(frameOfMp3.Sum(granule)))
        {
            return -1;
        }

        return stored.IsResidualZero && !frameOfMp3.HasLines(granule) ? 0 : stored.CheckBits;
    }

    // Follows the offset through the runs of frames between lost bytes, searching where a check fails and at the start of a run.
    private void FollowOffsets()
    {
        int count = _frames.Length;
        int? present = _isFirstKnown ? 0 : null;
        for (int from = 0, end; from < count; from = end)
        {
            for (end = from + 1; end < count && !_frames[end].FollowsGap; end++)
            {
            }

            // Only the stream's start, with its frames where they belong, goes on without a search.
            bool isAnchored = from == 0 && _isFirstKnown && _frames[0].Proposed == 0;
            present = FollowRun(from, end, isAnchored ? 0 : null, present);
        }
    }

    // here is the offset that holds at the run's start, null after lost bytes. Returns the offset that the next run starts from.
    private int? FollowRun(int from, int end, int? here, int? present)
    {
        while (from < end)
        {
            _cancellation.ThrowIfCancellationRequested();
            if (here is { } holding)
            {
                while (from < end && Check(from, 0, holding) >= 0 && Check(from, 1, holding) >= 0)
                {
                    _isFollowed[from] = true;
                    _offsets[from++] = holding;
                }

                if (from == end)
                {
                    break;
                }
            }

            int? assumed = here ?? _frames[from].Proposed;
            if (Search(from, end, Candidates(present, _frames[from].Proposed, from)) is not var (start, done, found))
            {
                Array.Fill(_offsets, assumed, from, end - from);
                Array.Fill(_isFollowed, here is not null, from, end - from);
                return assumed ?? present;
            }

            _needsProof |= found != assumed;
            Array.Fill(_offsets, here ?? found, from, start - from);
            Array.Fill(_offsets, found, start, done - start + 1);
            Array.Fill(_isFollowed, true, from, done - from + 1);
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
            _cancellation.ThrowIfCancellationRequested();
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
        int count = _frames.Length;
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
            Sweep(from, stretch, offset, rivals, isForward: false, end == count && offset == _last && !_isListShort);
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
            _cancellation.ThrowIfCancellationRequested();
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
        if (k < 0 || k >= _lossless.Count || !_frames[j].IsComputed)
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
            if (!granule.IsResidualZero || granule.Check == Mp3HdCheck.Unchecked || _frames[j].HasLines(g) || !granule.Holds(0))
            {
                return false;
            }
        }

        return true;
    }
}
