using System.Numerics;

namespace Encspect.Core;

// The stretch after a loss in a decoder that predicts from its own output, during which it runs more than once (docs/design/measured-bound.md, "Recursive decoders"):
// beside the decode that is written, twin decodes start as it did and then get a loud disturbance in their memories, one of random signs and one a slow sine. The audio is
// measured again once every twin has agreed with the written decode within 1 least significant bit of 16 for 100 ms of audio that codes a signal. A twin from the state before
// the loss would not do: it lacks what the lost unit put into the memories, as the written decode does, and agrees by construction where that state was small or reset. Once
// they agree, the twins are disturbed again, at the size of a rounding, and have to agree once more, Rounds times over: in steady voiced signal a small difference settles on
// one of several courses instead of dying out, and the twins can have fallen onto the written decode's. It is a test, not a proof: wrong states can agree.
public sealed class TwinSpan(int sampleRate)
{
    public const int Twins = 2;

    // With one, cuts were off by up to 56 LSB in Speex's encodes of decaying notes and 69 LSB in SILK's of noise with level steps (the user, 2026-12-27).
    public const int Rounds = 2;

    // A block whose written output peaks below this, in least significant bits of 16, adds nothing to the 100 ms: in a quiet pause every decode is within 1 of the others,
    // and the next onset raises what is left. A difference still starts the 100 ms again, quiet or not.
    private const int Quiet = 256;

    // The period of the slow sine, in samples of a memory.
    private const double Period = 160;

    private readonly long _hold = sampleRate / 10;
    private long _calm;
    private int _round;
    private bool _isRoundDue;
    private bool _isWatching;
    private bool _isNarrow;

    // Whether the twins agreed with the written decode over the end of the last block, in audio that counts toward the 100 ms; while watching, whether no twin differed
    // anywhere in it. A watched block that reads a memory starts the 100 ms again, so what has agreed cannot say so there.
    public bool IsAgreeing { get; private set; }

    // Whether the twin decodes are still needed.
    public bool IsOpen { get; private set; }

    // The disturbance of a twin at one place of its memories, from -1 to 1: random signs for the first, a slow sine for the second.
    public static double Disturbance(int twin, int at)
    {
        if (twin != 0)
        {
            return DetMath.Sin((at % Period) * (2 * Math.PI / Period));
        }

        uint hash = unchecked(((uint)at + 1) * 2654435761u);
        return (hash & 0x80000000) != 0 ? -1 : 1;
    }

    // The disturbance of a round at one place of a memory, a whole number from -most to most with a fixed seed.
    public static int Step(int twin, int round, int at, int most)
    {
        uint hash = unchecked((((uint)at + 1) * 2654435761u) ^ (((uint)((round * Twins) + twin) + 1) * 0x85EBCA6Bu));
        hash ^= hash >> 16;
        hash = unchecked(hash * 0x7FEB352Du);
        hash ^= hash >> 15;
        return (int)(hash % (uint)((2 * most) + 1)) - most;
    }

    // Whether the twins have just agreed and are to be disturbed again (round counts from 1), which the decoder does before the next block.
    public bool TakeRound(out int round)
    {
        round = _round;
        bool due = _isRoundDue;
        _isRoundDue = false;
        return due;
    }

    // A loss, or a second one inside the span, which starts it again in full.
    public void Open()
    {
        IsOpen = true;
        _isWatching = false;
        IsAgreeing = false;
        _calm = 0;
        _round = 0;
        _isRoundDue = false;
    }

    // A frame reads a memory that the decoder cannot vouch for, long after the span has closed: the twins are copies of the written decode that differ only in that memory,
    // as far apart as it can be. Only the blocks in which one differs are left out, until 100 ms have agreed. Where the memory can be far off (isNarrow false), the first
    // difference opens the span in full.
    public void Watch(bool isNarrow)
    {
        Open();
        _isWatching = true;
        _isNarrow = isNarrow;
    }

    // One block that all decodes made, planar with channel c from c * stride on, starting offset samples in. codesSignal is false for a block whose samples the stream
    // does not code, such as generated noise at one rounded level: its agreement adds nothing to the 100 ms, as that of a quiet block. mayEnd is false while the decoder knows of a memory that the
    // agreement does not show yet; the span then goes on. Returns the number of samples at the start of the block that are not to be measured.
    public int Compare<T>(int offset, int length, bool codesSignal, bool mayEnd, T[] written, T[][] twins, int stride, int channels, double leastSignificantBit)
        where T : INumber<T>
    {
        if (!IsOpen)
        {
            return 0;
        }

        if (_isWatching)
        {
            return CompareWatching(offset, length, codesSignal, mayEnd, written, twins, stride, channels, leastSignificantBit);
        }

        bool counts = codesSignal && !IsQuiet<T>(written.AsSpan(offset), stride, channels, length, Quiet * leastSignificantBit);
        int measuredFrom = -1;
        for (int i = 0; i < length; i++)
        {
            bool agree = true;
            foreach (T[] twin in twins)
            {
                agree = agree && Agree<T>(written.AsSpan(offset), twin.AsSpan(offset), stride, channels, i, leastSignificantBit);
            }

            if (!agree)
            {
                _calm = 0;
            }
            else if (counts)
            {
                _calm++;
            }

            if (agree && mayEnd && _calm >= _hold)
            {
                if (_round < Rounds)
                {
                    _round++;
                    _isRoundDue = true;
                    _calm = 0;
                }
                else
                {
                    measuredFrom = i + 1;
                }

                break;
            }
        }

        IsAgreeing = _calm > 0;
        if (measuredFrom < 0)
        {
            return length;
        }

        // Also where that is the block's end: the next block is not the span's, so a memory it reads unknown has to open it again.
        IsOpen = false;
        return measuredFrom;
    }

    private int CompareWatching<T>(int offset, int length, bool codesSignal, bool mayEnd, T[] written, T[][] twins, int stride, int channels, double leastSignificantBit)
        where T : INumber<T>
    {
        for (int i = 0; i < length; i++)
        {
            foreach (T[] twin in twins)
            {
                if (!Agree<T>(written.AsSpan(offset), twin.AsSpan(offset), stride, channels, i, leastSignificantBit))
                {
                    _calm = 0;
                    IsAgreeing = false;
                    _isWatching = _isNarrow;
                    return length;
                }
            }
        }

        IsAgreeing = true;

        // Another read of the memory that is not certain starts the 100 ms again.
        if (!mayEnd)
        {
            _calm = 0;
        }
        else if (codesSignal && !IsQuiet<T>(written.AsSpan(offset), stride, channels, length, Quiet * leastSignificantBit))
        {
            _calm += length;
        }

        IsOpen = _calm < _hold;
        return 0;
    }

    private static bool Agree<T>(ReadOnlySpan<T> first, ReadOnlySpan<T> second, int stride, int channels, int at, double limit)
        where T : INumber<T>
    {
        for (int c = 0; c < channels; c++)
        {
            int i = (c * stride) + at;
            if (!(Math.Abs(double.CreateTruncating(first[i]) - double.CreateTruncating(second[i])) <= limit))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsQuiet<T>(ReadOnlySpan<T> samples, int stride, int channels, int length, double below)
        where T : INumber<T>
    {
        for (int c = 0; c < channels; c++)
        {
            foreach (T sample in samples.Slice(c * stride, length))
            {
                if (Math.Abs(double.CreateTruncating(sample)) >= below)
                {
                    return false;
                }
            }
        }

        return true;
    }
}
