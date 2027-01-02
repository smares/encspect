namespace Encspect.Formats.Dts;

// What the walk and the decoder need of the XXCH extension of a core frame (6.5) that is decoded, one with a single channel set: the positions the core's channels feed, the set's audio header, its speakers, the
// bit range of its subframes in the frame and its downmix, which is null where the stream states no coefficients.
internal sealed record XxchPlan(int CoreMask, CoreAudioHeader Audio, uint SpeakerMask, int DataStart, int DataEnd, XxchDownmix? Downmix)
{
    // The speakers of the channels the set adds, in coded order: that of its mask's bits.
    public IReadOnlyList<Position> Positions => Layouts.XxchMask(SpeakerMask);
}

// The downmix the encoder made of a set's channels into the core's (6.5.3): the index into DmixTable (D.11) of the scale of the channels it went into, and for each channel of the set, by the bit of a
// speaker in its mask, +-(index + 1) of the coefficient, 0 where there is none.
internal sealed record XxchDownmix(bool IsEmbedded, int ScaleIndex, IReadOnlyList<int[]> Coefficients);
