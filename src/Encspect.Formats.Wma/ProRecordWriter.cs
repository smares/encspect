namespace Encspect.Formats.Wma;

// The values a Professional frame's walk stores for the decoder (docs/design/wma-pro-decoding.md names what the decoder needs): one int sequence for the frame, read back by
// Decoding.ProFrameDecoder in the same order. The layout:
//
//   the first frame position to write and the first not to write (the feed's start and end cuts), then the count of subframes, then for each subframe
//     members (bit mask over the stream's channels), size index (with ExtendedHeader or HasLayer set), start (the sample of the frame it starts at)
//     where the subframe is lossless (IsLossless): for each member its L folded samples, and nothing of the lines below
//     where the stream has more than one channel: the number of channel groups, then for each
//       its members (bit mask over the subframe's members, 0 for a group with none), its transform (0 off, 1 on with the default matrix, 2 on with a matrix sent), the bands it is on in (bit mask)
//       and, where a matrix is sent, its n(n - 1)/2 angles and n sign bits
//     sent (bit mask over its members: those that send coefficients)
//     where one or more send coefficients:
//       the quantization step, the modifier of each member
//       for each member: the scale factor mode (0 a new set, 1 differences, 2 not sent) and, for a new set, the step and the difference of each band, for differences
//         the number of changes and each one's band and signed level
//       for each member that sends coefficients: its L values, signed, 0 where nothing is coded (a value past what 32 bits hold is kept at the 32 bits' limit, which rounds to the same single)
//     where the subframe has a layer: for each member the line the layer starts at and the count of its bands (0 where it takes no part), and for each band the nine values of
//     LayerBand (from, to, kind, twice the level, exponent, inverted, source, twice the noise level, noise place)
//   after the subframes of a stream of the 32 kbit/s mode: the frame's LowRateStatus, and where it is Read or Incomplete whether the stereo part has a set (then twice its tile and its 20 levels,
//     correlations and phases) and whether there is an upper band (then the count of its tiles, the tiles of its region, the start line, per tile its place in the region, kind and first level,
//     the 6 values per tile, and per band of the one set of vectors: noise, exponent, sign, vector)
internal sealed class ProRecordWriter
{
    // Set in a frame's first position to write where media objects are missing or short before the frame, which a frame that failed to read is not.
    public const int AfterMissingInput = 1 << 30;

    // Set in a frame's end position where no frame with values and no flush record follows it, so the 32 kbit/s mode's reconstruction writes what it holds with it.
    public const int IsLastFrame = 1 << 30;

    // Set beside IsLastFrame where frames are lost after this one: what needs them is withheld, not written as at the end of a stream.
    public const int IsBeforeLoss = 1 << 29;

    // Added to the state of a 32 kbit/s frame's parts (LowRateStatus): the frame starts with the upper band's region not known.
    public const int IsRestart = 4;

    // Set in a subframe's size index where it has an extended header whose bits are not rebuilt.
    public const int ExtendedHeader = 1 << 8;

    // Set in a subframe's size index where its extended header codes an upper band layer, whose bands follow the subframe's lines.
    public const int HasLayer = 1 << 9;

    // Set in a subframe's size index where it is coded losslessly: after the start follow, for each member, its L folded samples, and nothing else.
    public const int IsLossless = 1 << 10;

    // Set in a subframe's size index of the 32 kbit/s mode where it has a coding-domain extension, whose bands follow the subframe's lines: the start line, the number of bands and for each
    // the nine values of LowRateBand.
    public const int HasCoding = 1 << 11;

    public const int OnDefault = 1;
    public const int OnMatrix = 2;

    private int[] _data = new int[8192];

    public int Count { get; private set; }

    public ReadOnlySpan<int> Values => _data.AsSpan(0, Count);

    public void Clear() => Count = 0;

    public int Add(int value)
    {
        if (Count == _data.Length)
        {
            Array.Resize(ref _data, _data.Length * 2);
        }

        _data[Count] = value;
        return Count++;
    }

    // Appends count zeros and returns where they start.
    public int Reserve(int count)
    {
        while (Count + count > _data.Length)
        {
            Array.Resize(ref _data, _data.Length * 2);
        }

        Array.Clear(_data, Count, count);
        int at = Count;
        Count += count;
        return at;
    }

    public void Set(int index, int value) => _data[index] = value;

    public int Get(int index) => _data[index];
}
