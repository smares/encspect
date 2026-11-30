namespace Encspect.Formats.Wma;

// The values a Voice superframe's walk stores for the decoder (docs/design/wma-voice-decoding.md names what the decoder needs): one int sequence for the superframe, read back by
// Decoding.VoiceFrameDecoder in the same order. The layout:
//
//   the count of superframes counted as lost since the last one decoded, the samples the superframe outputs, whether it has residual LSPs
//   where it has: the stage indexes of the independent LSPs (4 for 10 LSPs, 5 for 16), the interpolation index, the stage indexes of the residual LSPs (3)
//   for each of the three frames:
//     where the superframe has no residual LSPs: the stage indexes of the frame's independent LSPs (4 or 5)
//     the frame type
//     a pitch per frame (types 2 to 7): the frame pitch c and the last pitch L after its possible reset to c
//     silence (type 0): the silence gain index
//     window pulses (type 2): the window index (extended), then for each of the two blocks: the first pulse set, the pulse index, the sign bit, the gain index
//     the other types, for each block: the block pitch value v (types 8 to 16); hardcoded: the start and the gain index; pulse sets: for each of the five vectors its sign bit, its
//       position, and where it holds a pair its second position; then the gain index
internal sealed class VoiceRecordWriter
{
    private int[] _data = new int[512];

    public int Count { get; private set; }

    public ReadOnlySpan<int> Values => _data.AsSpan(0, Count);

    public void Clear() => Count = 0;

    public void Add(int value)
    {
        if (Count == _data.Length)
        {
            Array.Resize(ref _data, _data.Length * 2);
        }

        _data[Count++] = value;
    }

    // Replaces the value written at index.
    public void Set(int index, int value) => _data[index] = value;
}
