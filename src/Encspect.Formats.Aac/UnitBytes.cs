using Encspect.Core;

namespace Encspect.Formats.Aac;

// Where an access unit's bytes lie in the file, kept without the bytes themselves: one offset, or
// its ranges where it is not contiguous, and how many bits into the first byte it begins (LATM payloads are not byte-aligned). sourceLength is how many file bytes
// hold its bits: its length, or one more for a shifted unit whose last bits lie in a further byte.
internal readonly struct UnitBytes(long offset, int length, IReadOnlyList<ByteRange>? ranges, int shift, int sourceLength)
{
    // A unit that begins on a byte.
    public UnitBytes(long offset, int length, IReadOnlyList<ByteRange>? ranges)
        : this(offset, length, ranges, 0, length)
    {
    }

    public long Offset => offset;

    public int Length => length;

    // Whether the unit's bytes lie in one run of the file, so that bytes copied out of it map back by their offset.
    public bool IsContiguous => ranges is null;

    // The bytes of a copy that starts firstByte bytes into the unit, mapped to where they came from; only for a contiguous unit.
    public MappedBytes Map(byte[] copy, int firstByte) => shift == 0
        ? new(copy, offset + firstByte)
        : MappedBytes.Shifted(copy, [new ByteRange(offset + firstByte, Math.Min(copy.Length + 1, sourceLength - firstByte))], shift);

    public Node Bits(string name, int startBit, int endBit, NodeValue? value, string description, string? topic = null, NodeKind kind = NodeKind.Detail) => ranges is null
        ? Node.FromBits(name, offset, startBit + shift, Math.Min(endBit + shift, sourceLength * 8), value, kind, description, topic)
        : Node.FromBits(name, Mapped(), startBit, endBit, value, kind, description, topic);

    public Node Bytes(string name, int start, int end, NodeValue? value, string description) => shift != 0
        ? Bits(name, start * 8, end * 8, value, description)
        : ranges is null
            ? new Node(name, offset + start, end - start, value) { Description = description }
            : Node.FromMapped(name, Mapped(), start, end, value, description: description);

    // The bytes of a block that starts start bytes into the unit.
    public UnitBytes Block(int start, int blockLength) => ranges is null ? new UnitBytes(offset + start, blockLength, null, shift, Math.Min(blockLength + (shift != 0 ? 1 : 0), sourceLength - start)) : this;

    private MappedBytes Mapped() => shift == 0 ? new(new byte[length], ranges!) : MappedBytes.Shifted(new byte[length], ranges!, shift);
}
