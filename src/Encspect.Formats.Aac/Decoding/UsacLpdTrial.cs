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
    private bool _isPending;
    private bool _isRunning;

    // The written core starts over (UsacLpd.Reset), and so do the twins, which stay built.
    public void Reset()
    {
        _isAgreed = false;
        _isPending = false;
        _isRunning = false;
        foreach (UsacLpd twin in _twins)
        {
            twin.Reset();
        }
    }

    // Whether the twins run beside the frame about to be decoded. Call before the written core decodes it, isDistrusted saying what its TakeDistrusted just answered. While the units still depend on one that failed its checksum (isUntrusted), the core
    // is distrusted anew at each of them: the trials start when that is over, from the state it has then. A frame that does not follow one of this core (afterLpd is false, as the first one after a
    // gap) builds the memories anew from the other core's tail, which would wipe the disturbance out of the twins too: they start after it, so what that frame guessed stays in question.
    public bool Prepare(UsacLpd lpd, bool isDistrusted, bool isAtStart, bool isUntrusted, bool afterLpd)
    {
        if (isDistrusted)
        {
            _isPending = true;
            _isRunning = false;
            _isAgreed = false;
        }
        else if (_isAgreed)
        {
            // Agreement ends with a frame's last sample: the core trusts its state from the next frame on.
            _isAgreed = false;
            _isRunning = false;
            lpd.Trust();
        }

        if (isAtStart)
        {
            _isPending = false;
            return false;
        }

        if (isUntrusted || !afterLpd)
        {
            // Trials under way are void: they start again from the core's state after this frame.
            _isPending |= _isRunning;
            _isRunning = false;
            return false;
        }

        if (_isPending)
        {
            for (int t = 0; t < TwinSpan.Twins; t++)
            {
                _twins[t].CopyFrom(lpd);
                _twins[t].Disturb(t);
            }

            _span.Open();
            _isPending = false;
            _isRunning = true;
        }

        return _isRunning && _span.IsOpen;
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
