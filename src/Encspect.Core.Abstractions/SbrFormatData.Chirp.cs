namespace Encspect.Core;

// Written by hand, unlike the generated tables of SbrFormatData.cs and the codebooks of SbrFormatData.Huffman.cs.
public static partial class SbrFormatData
{
    // The chirp factors are smoothed from unit to unit (4.6.18.6.2; mp3PRO's one factor the same way), so after a gap or a failed unit they may differ from an undamaged decode's. The decoders follow the
    // recursion from 0 and from 1, which keeps the unknown value between the two, and leave output out of the measurements until both are this close to their own. An error in the factor reaches a sample
    // through the two prediction coefficients, each below 4 in magnitude, so no bound follows from the syntax for every signal: the largest measured needs 1/425 for 4 LSB of 16 bits, and this has a margin of nearly ten.
    public const double ChirpTolerance = 1.0 / 4096;
}
