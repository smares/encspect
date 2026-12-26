using Encspect.Core;

namespace Encspect.Formats.Ac3.Decoding;

// One substream of a program as the merger sees it: it decodes the frame of a unit and delivers blocks of 256 samples as it finishes them.
internal interface IProgramSubstream
{
    int Acmod { get; }

    bool HasLfe { get; }

    List<(int Channel, int Location, int Length)> Transients { get; }

    // Whether the first block of the frame last decoded uses enhanced coupling: it reads the coupling channel of the block before it (Annex E 3.5.5).
    bool StartsWithEnhancedCoupling { get; }

    void Reset();

    // The frame after the last one is lost or failed its checksum: a block that waits for that frame's first block is not what an undamaged decode writes.
    void WithholdPending(WithholdReason reason);

    void FlushPending();

    void DecodeUnit(ref IntReader r, long firstSample, int blocks);
}
