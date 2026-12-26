using System.Numerics;

namespace Encspect.Core;

// The stretch after a loss in a decoder that predicts from its own output, during which it runs more than once (docs/design/measured-bound.md, "Recursive decoders"):
// beside the decode that is written, twin decodes start as it did and then get a loud disturbance in their memories, one of random signs and one a slow sine. The audio is
// measured again once every twin has agreed with the written decode within 1 least significant bit of 16 for 100 ms of audio that codes a signal. A twin from the state before
// the loss would not do: it lacks what the lost unit put into the memories, as the written decode does, and agrees by construction where that state was small or reset. It is
// a test, not a proof: wrong states can agree. Positions are the stream's, in samples per channel.
public sealed class TwinSpan(int sampleRate)
{
    public const int Twins = 2;

    // The period of the slow sine, in samples of a memory.
    private const double Period = 160;

    private readonly long _hold = sampleRate / 10;
    private long _calm;
    private long _release = -1;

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

    // A loss, or a second one inside the span, which starts it again in full.
    public void Open()
    {
        IsOpen = true;
        _calm = 0;
        _release = -1;
    }

    // One block that all decodes made, planar with channel c from c * stride on, starting offset samples in. codesSignal is false for a frame that carries no signal of its
    // own, as in discontinuous transmission; a silent block counts for nothing either, since states that have both died away agree without saying anything. mayEnd is false
    // while the decoder knows of a memory that the agreement does not show yet; the span then goes on. Returns the number of samples at the start of the block that are not to be measured.
    public int Compare<T>(long position, int offset, int length, bool codesSignal, bool mayEnd, T[] written, T[][] twins, int stride, int channels, double leastSignificantBit)
        where T : INumber<T>
    {
        if (!IsOpen)
        {
            return 0;
        }

        if (_release < 0)
        {
            bool counts = codesSignal && !IsSilent<T>(written.AsSpan(offset), stride, channels, length, leastSignificantBit);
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
                    _release = position + i + 1;
                    break;
                }
            }
        }

        if (_release < 0 || _release >= position + length)
        {
            return length;
        }

        IsOpen = false;
        return (int)Math.Max(0, _release - position);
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

    private static bool IsSilent<T>(ReadOnlySpan<T> samples, int stride, int channels, int length, double limit)
        where T : INumber<T>
    {
        for (int c = 0; c < channels; c++)
        {
            foreach (T sample in samples.Slice(c * stride, length))
            {
                if (Math.Abs(double.CreateTruncating(sample)) > limit)
                {
                    return false;
                }
            }
        }

        return true;
    }
}
