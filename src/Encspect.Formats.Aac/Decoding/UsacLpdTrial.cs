using Encspect.Core;

namespace Encspect.Formats.Aac.Decoding;

// The trial decoders of one channel's linear prediction domain core (TwinSpan; docs/design/measured-bound.md, "Recursive decoders"). Where a loss or a failed check left the core's filter or
// memory unknown, the core withholds what depends on them until a frame of the other core or enough samples have cleared them (UsacLpd), which can take the rest of the stream. Two decoders
// run beside it from the same memories with a loud disturbance in them; once both agree with it, the core is told to trust its state again. They only ever end that wait earlier, and only
// by agreeing in audio that codes a signal (TwinSpan counts no quiet block); where they don't agree, the core's own wait stands.
internal sealed class UsacLpdTrial(int lines, int sampleRate)
{
    private const float LeastSignificantBit = 1f / 32768f;

    private readonly TwinSpan _span = new(sampleRate);
    private readonly UsacLpd[] _twins = [new(lines, sampleRate), new(lines, sampleRate)];
    private readonly float[][] _outputs = [new float[lines], new float[lines]];
    private bool _isAgreed;

    // Whether the twins run beside the frame about to be decoded. Call before the written core decodes it. While the units still depend on one that failed its checksum (isUntrusted), the core
    // is distrusted anew at each of them: the trials start when that is over, from the state it has then.
    public bool Prepare(UsacLpd lpd, bool isAtStart, bool isUntrusted)
    {
        if (isUntrusted)
        {
            _isAgreed = false;
            return false;
        }

        if (lpd.TakeDistrusted())
        {
            _isAgreed = false;
            if (!isAtStart)
            {
                for (int t = 0; t < TwinSpan.Twins; t++)
                {
                    _twins[t].CopyFrom(lpd);
                    _twins[t].Disturb(t);
                }

                _span.Open();
            }
        }
        else if (_isAgreed)
        {
            // Agreement ends with a frame's last sample: the core trusts its state from the next frame on.
            _isAgreed = false;
            lpd.Trust();
        }

        return !isAtStart && _span.IsOpen;
    }

    // Decodes the frame with the twins, seed being the noise generator's before the written core's decode, and compares.
    public void Compare(ReadOnlySpan<int> slot, uint seed, bool afterLpd, ReadOnlySpan<float> tail, bool wasShort, float[] written)
    {
        for (int t = 0; t < TwinSpan.Twins; t++)
        {
            uint noise = seed;
            float[] output = _outputs[t];
            _twins[t].Decode(slot, ref noise, afterLpd, tail, wasShort, output);
            for (int i = 0; i < output.Length; i++)
            {
                output[i] *= LeastSignificantBit;
            }
        }

        _span.Compare(0, lines, codesSignal: true, mayEnd: true, written, _outputs, 0, 1, LeastSignificantBit);
        _isAgreed = !_span.IsOpen;
        if (_span.TakeRound(out int round))
        {
            for (int t = 0; t < TwinSpan.Twins; t++)
            {
                _twins[t].Nudge(t, round);
            }
        }
    }
}
