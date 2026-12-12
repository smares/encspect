namespace Encspect.Formats.Wma;

// The values a Lossless frame's walk stores for the decoder (docs/design/wma-lossless-decoding.md names what the decoder needs): one int sequence for the frame, read back by
// Decoding.Lossless.LosslessFrameDecoder in the same order. The layout:
//
//   the frame's end trim, the count of subframes (with RestartedFlag where the feed sets it), then for each subframe
//     start (the sample of the frame it starts at), length, members (bit mask over the channels), flags (bit 0 seekable, bit 1 raw PCM)
//     where it is seekable, its parameters:
//       flags (bit 0 AC filter, bit 1 mid/side, bit 2 multichannel filter)
//       where the AC filter is on: its order, its scaling and, for each of the order, the coefficient (the coded value plus 1, as 16 bits)
//       where the multichannel filter is on: its order, its scaling, whether coefficients are sent and, where they are, order x C x C + C(C - 1)/2 values as 16 bits
//       whether the cascaded filters send coefficients, then for each channel: its count of cascaded filters, their orders, their scalings and, where coefficients are sent, for each filter
//         its count (at most its order) and that many values as 16 bits
//       the mean scaling, the quantization step
//     where it is raw PCM: the zero low bits P, then for each channel its length samples (signed)
//     else: the mask of the coded channels, whether it sends LPC parameters (the decoder cannot decode it), P, then for each coded channel its length values: in a seekable subframe the
//       first sample as it stands, then the residuals; 0 where the walk ran out of bits
internal sealed class LosslessRecordWriter
{
    public const int SeekableFlag = 1;
    public const int RawFlag = 2;

    // Set by the feed in the count of subframes where no loss is waiting for a packet with the seekable bit: none occurred, or the frame starts in such a packet or after one.
    public const int RestartedFlag = 1 << 24;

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
