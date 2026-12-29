namespace Encspect.Formats.Aac.Decoding;

// What the smoothed phases of the MPEG Surround 2-1-2 upmix (ISO/IEC 23003-3 7.11.2.3) can be in the stream's decode after a loss, followed from the inputs alone: the smoothing
// restarts at its input where the phase difference moves past a threshold, so wrong smoothed phases do not simply decay. Per parameter band:
// - the decodes that have restarted since the loss are single states (Q27), each followed exactly;
// - those that have not lie within an arc around a center for each phase, which every smoothing step shortens by the step's weight; once shorter than pi/32,768 it is one state more.
// The written decode's phases are the stream's only where no arc is left and every state equals them.
internal sealed class MpsPhaseTrials
{
    private const int Bands = 28;

    // More states than this per band, and everything counts as unknown again.
    private const int MaxStates = 32;

    private const int PiQ27 = 421657440;
    private const int ShortArc = PiQ27 / 32768;

    // States nearer than this (Q27) are followed as one.
    private const int Merged = 1024;

    // Radians between a state and the written decode's from which they count as apart (about 4 LSB of 16 bits at full scale).
    private const int Apart = (1 << 27) / 8192;

    private readonly int[] _left = new int[Bands * MaxStates];
    private readonly int[] _right = new int[Bands * MaxStates];
    private readonly int[] _count = new int[Bands];
    private readonly int[] _arcLeft = new int[Bands];
    private readonly int[] _arcRight = new int[Bands];

    // Half the arcs' length; 0 where none is left.
    private readonly int[] _arc = new int[Bands];

    // Nothing is known of the smoothed phases.
    public void Lose()
    {
        Array.Clear(_count);
        Array.Fill(_arc, PiQ27);
    }

    // A frame that does not smooth: every decode's phases are its inputs.
    public void Restate(int band)
    {
        _count[band] = 0;
        _arc[band] = 0;
    }

    // One parameter set of one band, over so many time slots, with a threshold between the two given (equal where the data's resolution is known). The written decode's smoothed
    // phases before the set are the stream's where nothing else is followed.
    public void Step(int band, int writtenLeft, int writtenRight, int left, int right, int slots, int smallest, int largest)
    {
        int at = band * MaxStates;
        if (_count[band] == 0 && _arc[band] == 0)
        {
            _left[at] = writtenLeft;
            _right[at] = writtenRight;
            _count[band] = 1;
        }

        int count = _count[band];
        Span<int> lefts = stackalloc int[MaxStates];
        Span<int> rights = stackalloc int[MaxStates];
        int next = 0;
        bool overflow = false;
        for (int i = 0; i < count; i++)
        {
            int stateLeft = _left[at + i];
            int stateRight = _right[at + i];
            UsacMpsDecoder.SmoothPhase(ref stateLeft, ref stateRight, left, right, slots, smallest);
            overflow |= !Add(lefts, rights, ref next, stateLeft, stateRight);
            if (largest != smallest)
            {
                stateLeft = _left[at + i];
                stateRight = _right[at + i];
                UsacMpsDecoder.SmoothPhase(ref stateLeft, ref stateRight, left, right, slots, largest);
                overflow |= !Add(lefts, rights, ref next, stateLeft, stateRight);
            }
        }

        if (_arc[band] > 0)
        {
            overflow |= !StepArc(band, left, right, slots, smallest, largest, lefts, rights, ref next);
        }

        if (overflow)
        {
            _count[band] = 0;
            _arc[band] = PiQ27;
            return;
        }

        _count[band] = next;
        lefts[..next].CopyTo(_left.AsSpan(at));
        rights[..next].CopyTo(_right.AsSpan(at));
    }

    // Whether a decode of the stream could have other smoothed phases than these.
    public bool Differs(int band, int left, int right)
    {
        if (_arc[band] > 0)
        {
            return true;
        }

        for (int i = 0; i < _count[band]; i++)
        {
            if (Distance(_left[(band * MaxStates) + i], left) > Apart || Distance(_right[(band * MaxStates) + i], right) > Apart)
            {
                return true;
            }
        }

        return false;
    }

    private bool StepArc(int band, int left, int right, int slots, int smallest, int largest, Span<int> lefts, Span<int> rights, ref int next)
    {
        // The arc is the same length for both phases. A state on the far side of the input from the center turns the other way round the circle: then only the step's own reach holds.
        int arc = _arc[band];
        bool around = Distance(_arcLeft[band], left) + (long)arc >= PiQ27 || Distance(_arcRight[band], right) + (long)arc >= PiQ27;
        if (around)
        {
            _arcLeft[band] = left;
            _arcRight[band] = right;
            arc = PiQ27;
        }

        // No threshold: the center only smooths, and the test value comes back.
        int test = UsacMpsDecoder.SmoothPhase(ref _arcLeft[band], ref _arcRight[band], left, right, slots, int.MaxValue);
        arc = (int)((long)arc * (128 - slots) / 128);
        long window = 2L * arc;
        bool added = true;
        if (test + window > smallest)
        {
            added = Add(lefts, rights, ref next, left, right);
        }

        if (test - window > largest)
        {
            arc = 0;
        }
        else if (arc < ShortArc)
        {
            added &= Add(lefts, rights, ref next, _arcLeft[band], _arcRight[band]);
            arc = 0;
        }

        _arc[band] = arc;
        return added;
    }

    private static bool Add(Span<int> lefts, Span<int> rights, ref int count, int left, int right)
    {
        for (int i = 0; i < count; i++)
        {
            if (Distance(lefts[i], left) <= Merged && Distance(rights[i], right) <= Merged)
            {
                return true;
            }
        }

        if (count == MaxStates)
        {
            return false;
        }

        lefts[count] = left;
        rights[count] = right;
        count++;
        return true;
    }

    // The distance of two angles around the circle.
    private static int Distance(int a, int b)
    {
        int d = Math.Abs(a - b) % (2 * PiQ27);
        return Math.Min(d, (2 * PiQ27) - d);
    }
}
