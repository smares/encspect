using System.Numerics;

namespace Encspect.Core;

// The stretch after a loss in a decoder that predicts from its own output, during which it runs twice from different states (docs/design/measured-bound.md, "Recursive
// decoders"): the audio is measured again once both decodes have agreed within 1 least significant bit of 16 for 100 ms of audio that codes a signal, and half as much
// time again as that took since the loss has passed. Positions are the stream's, in samples per channel. It is a test, not a proof: two wrong states can agree.
public sealed class TwinSpan(int sampleRate)
{
    private readonly long _hold = sampleRate / 10;
    private long _start;
    private long _countFrom;
    private long _calm;
    private long _release = -1;

    // Whether the second decode is still needed.
    public bool IsOpen { get; private set; }

    // A loss that ends at start, or a second one inside the span, which starts it again in full. Agreement counts from countFrom on: what a decoder does not write counts for nothing.
    public void Open(long start, long countFrom)
    {
        IsOpen = true;
        _start = start;
        _countFrom = countFrom;
        _calm = 0;
        _release = -1;
    }

    // One block both decodes made, planar with channel c from c * stride on. codesSignal is false for a frame that carries no signal of its own, as in discontinuous
    // transmission; a silent block counts for nothing either, since two states that have both died away agree without saying anything. Returns the number of samples at
    // the start of the block that are not to be measured.
    public int Compare<T>(long position, int length, bool codesSignal, ReadOnlySpan<T> first, ReadOnlySpan<T> second, int stride, int channels, double leastSignificantBit)
        where T : INumber<T>
    {
        if (!IsOpen)
        {
            return 0;
        }

        if (_release < 0)
        {
            bool counts = codesSignal && !IsSilent(first, stride, channels, length, leastSignificantBit);
            for (int i = (int)Math.Clamp(_countFrom - position, 0, length); i < length; i++)
            {
                if (!Agree(first, second, stride, channels, i, leastSignificantBit))
                {
                    _calm = 0;
                }
                else if (counts && ++_calm == _hold)
                {
                    long taken = position + i + 1 - _start;
                    _release = _start + taken + ((taken + 1) / 2);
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
