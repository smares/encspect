using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Core;

// Mapped bytes, node ranges and how the writers show them.
public class MappedBytesTests
{
    private static readonly byte[] Data = [10, 11, 12, 13, 14, 15, 16, 17];

    // Bytes 0-2 at 0x100, 3-5 at 0x200 and 6-7 at 0x203, which touch the second range.
    private static MappedBytes Split() =>
        new(Data, [new ByteRange(0x100, 3), new ByteRange(0x200, 3), new ByteRange(0x203, 2)]);

    [Fact]
    public void ContiguousBytesMapByTheirStart()
    {
        var bytes = new MappedBytes(Data, 0x40);

        Assert.Equal((0x40L, 0x48L), (bytes.FileStart, bytes.FileEnd));
        Assert.Equal(0x43, bytes.OffsetOf(3));
        Assert.Equal(0x48, bytes.OffsetOf(Data.Length));
        Assert.Equal(5, bytes.FileLength(1, 6));
        Assert.Equal([new ByteRange(0x42, 4)], bytes.FileRanges(2, 6));
        Assert.Equal((0x40L, 0x40L), (new MappedBytes(Array.Empty<byte>(), 0x40).FileStart, new MappedBytes(Array.Empty<byte>(), 0x40).FileEnd));
    }

    [Fact]
    public void BytesFromSeveralRangesMapPerSegment()
    {
        MappedBytes bytes = Split();

        Assert.Equal([0x100L, 0x101, 0x102, 0x200, 0x201, 0x202, 0x203, 0x204, 0x205], Enumerable.Range(0, 9).Select(bytes.OffsetOf));
        Assert.Equal([new ByteRange(0x100, 3), new ByteRange(0x200, 5)], bytes.FileRanges());
        Assert.Equal([new ByteRange(0x102, 1), new ByteRange(0x200, 2)], bytes.FileRanges(2, 5));
        Assert.Empty(bytes.FileRanges(4, 4));
        Assert.Equal(0x200 - 0x101, bytes.FileLength(1, 3));
        Assert.Equal((0x100L, 0x205L), (bytes.FileStart, bytes.FileEnd));
    }

    [Fact]
    public void SlicesKeepTheirFileOffsets()
    {
        MappedBytes slice = Split().Slice(2, 4);

        Assert.Equal(Data[2..6], slice.Span.ToArray());
        Assert.Equal([new ByteRange(0x102, 1), new ByteRange(0x200, 3)], slice.FileRanges());
        Assert.Equal(0x203, slice.FileEnd);
        Assert.Equal(0x205, Split().Slice(5).FileEnd);
        Assert.Equal(0x203, Split().Slice(6, 0).FileStart);
    }

    // ID3v2 unsynchronization drops a $00 after the last byte, which the bytes still cover.
    [Fact]
    public void AnEndAfterTheLastRangeCoversDroppedBytes()
    {
        var bytes = new MappedBytes(new byte[] { 0xFF }, [new ByteRange(0x10, 1)], fileEnd: 0x12);

        Assert.Equal(0x12, bytes.OffsetOf(1));
        Assert.Equal(2, bytes.FileLength(0, 1));
        Assert.Equal([new ByteRange(0x10, 1)], bytes.FileRanges());
    }

    [Fact]
    public void OpaqueBytesMapToTheirWholeSource()
    {
        MappedBytes bytes = MappedBytes.Opaque(Data, 0x30, 0x34);

        Assert.True(bytes.IsOpaque);
        Assert.Equal(0x30, bytes.OffsetOf(5));
        Assert.Equal(4, bytes.FileLength(2, 3));
        Assert.Equal([new ByteRange(0x30, 4)], bytes.FileRanges(2, 3));
        Assert.True(bytes.Slice(3).IsOpaque);
        Node node = Node.FromMapped("Field", bytes, 2, 3);
        Assert.Equal((0x30L, 4L, null), (node.Offset, node.Length, node.Ranges));
        Node bits = Node.FromBits("Bits", bytes, 3, 9);
        Assert.Equal((0x30L, 4L, (int?)null), (bits.Offset, bits.Length, bits.BitOffset));
    }

    [Fact]
    public void RangesThatDoNotFitTheDataAreRejected()
    {
        Assert.Throws<ArgumentException>(() => new MappedBytes(Data, [new ByteRange(0, 5), new ByteRange(4, 3)]));
        Assert.Throws<ArgumentException>(() => new MappedBytes(Data, [new ByteRange(0, 5)]));
        Assert.Throws<ArgumentException>(() => new MappedBytes(Data, [new ByteRange(0, 8)], fileEnd: 7));
        Assert.Throws<ArgumentException>(() => new MappedBytes(Data, [new ByteRange(-1, 8)]));
        Assert.Throws<ArgumentOutOfRangeException>(() => Split().OffsetOf(9));
        Assert.Throws<ArgumentOutOfRangeException>(() => Split().Slice(4, 5));
    }

    [Fact]
    public void ReadPutsRangesTogether()
    {
        byte[] file = [.. Enumerable.Range(0, 64).Select(i => (byte)i)];
        var reader = new ByteReader(new MemoryStream(file));

        MappedBytes packet = MappedBytes.Read(reader, [new ByteRange(10, 3), new ByteRange(40, 2)]);

        Assert.Equal([10, 11, 12, 40, 41], packet.Span.ToArray());
        Assert.Equal(40, packet.OffsetOf(3));
        Assert.Throws<EndOfStreamException>(() => MappedBytes.Read(reader, [new ByteRange(60, 5)]));
        Assert.Throws<EndOfStreamException>(() => MappedBytes.Read(reader, [new ByteRange(0, 40), new ByteRange(40, 24), new ByteRange(0, 40)]));
        Assert.Throws<EndOfStreamException>(() => MappedBytes.Read(reader.Slice(8, 8), [new ByteRange(4, 2)]));
    }

    [Fact]
    public void NodeRangesAreMergedAndMustSpanTheNode()
    {
        var node = new Node("Packet", 0x10, 0x30) { Ranges = [new ByteRange(0x10, 4), new ByteRange(0x14, 4), new ByteRange(0x30, 0), new ByteRange(0x38, 8)] };

        Assert.Equal([new ByteRange(0x10, 8), new ByteRange(0x38, 8)], node.Ranges);
        Assert.Null(new Node("Packet", 0x10, 8) { Ranges = [new ByteRange(0x10, 3), new ByteRange(0x13, 5)] }.Ranges);
        Assert.Throws<ArgumentException>(() => new Node("Packet", 0x10, 0x30) { Ranges = [new ByteRange(0x11, 4), new ByteRange(0x38, 8)] });
        Assert.Throws<ArgumentException>(() => new Node("Packet", 0x10, 0x30) { Ranges = [new ByteRange(0x10, 4), new ByteRange(0x30, 8)] });
        Assert.Throws<ArgumentException>(() => new Node("Packet", 0x10, 0x30) { Ranges = [new ByteRange(0x10, 8), new ByteRange(0x12, 8), new ByteRange(0x38, 8)] });
    }

    [Fact]
    public void NodesFromMappedBytesPointAtTheFile()
    {
        MappedBytes bytes = Split();

        Node whole = Node.FromMapped("Packet", bytes, 0, bytes.Length, kind: NodeKind.Frame);
        Assert.Equal((0x100L, 0x105L, NodeKind.Frame), (whole.Offset, whole.Length, whole.Kind));
        Assert.Equal([new ByteRange(0x100, 3), new ByteRange(0x200, 5)], whole.Ranges);

        Node inside = Node.FromMapped("Field", bytes, 3, 6);
        Assert.Equal((0x200L, 3L, null), (inside.Offset, inside.Length, inside.Ranges));
        Assert.Equal((0x203L, 0L), (Node.FromMapped("Empty", bytes, 6, 6).Offset, Node.FromMapped("Empty", bytes, 6, 6).Length));
    }

    [Fact]
    public void BitFieldsFromMappedBytesKeepTheirBitPositions()
    {
        MappedBytes bytes = Split();

        // Within one range the node is the one FromBits gives at that file offset.
        Node within = Node.FromBits("Within", bytes, 26, 37);
        Node direct = Node.FromBits("Within", 0x200, 2, 13);
        Assert.Equal((direct.Offset, direct.Length, direct.BitOffset, direct.BitLength, direct.Ranges), (within.Offset, within.Length, within.BitOffset, within.BitLength, within.Ranges));

        Node straddling = Node.FromBits("Straddling", bytes, 20, 30);
        Assert.Equal((0x102L, 0x200 - 0x102 + 1L, 4, 10), (straddling.Offset, straddling.Length, straddling.BitOffset, straddling.BitLength));
        Assert.Equal([new ByteRange(0x102, 1), new ByteRange(0x200, 1)], straddling.Ranges);

        Node bytesOnly = Node.FromBits("Bytes", bytes, 16, 32);
        Assert.Equal(((int?)null, (int?)null), (bytesOnly.BitOffset, bytesOnly.BitLength));
        Assert.Equal([new ByteRange(0x102, 1), new ByteRange(0x200, 1)], bytesOnly.Ranges);

        Assert.Throws<ArgumentOutOfRangeException>(() => Node.FromBits("Past", bytes, 60, 65));
    }

    [Fact]
    public void BitReadersOverMappedBytesMapPositions()
    {
        var reader = new BitReader(Split());

        Assert.Equal(0x101, reader.FileOffsetOf(15));
        Assert.Equal(0x200, reader.FileOffsetOf(24));
        Assert.Equal(0x205, reader.FileOffsetOf(reader.Length));
        Assert.Equal(Data[0], reader.Read(8));
        Assert.Throws<InvalidOperationException>(() => new BitReader(Data).FileOffsetOf(0));
    }

    [Fact]
    public void WritersShowRanges()
    {
        var root = new Node("File", 0, 0x40);
        Node packet = root.Add(new Node("Packet", 0x4, 0x30, "p") { Ranges = [new ByteRange(0x4, 2), new ByteRange(0x30, 4)] });
        packet.Add(Node.FromBits("Field", new MappedBytes(new byte[] { 1, 2, 3, 4, 5, 6 }, packet.Ranges!), 12, 20));
        var report = new Report("test.bin", root, [new Finding(Severity.Info, "test.code", "Here", packet) { Path = [0] }]);

        var text = new StringWriter();
        ReportTextWriter.Write(report, text, showOffsets: true);
        Assert.Contains("  Packet: p [0x4, 48 bytes in 0x4 2 bytes, 0x30 4 bytes]", text.ToString(), StringComparison.Ordinal);
        Assert.Contains("    Field [0x5+4, 8 bits in 0x5 1 bytes, 0x30 1 bytes]", text.ToString(), StringComparison.Ordinal);
        Assert.Contains("[0x4, 48 bytes in 0x4 2 bytes, 0x30 4 bytes]", text.ToString().Split('\n').Single(l => l.Contains("test.code", StringComparison.Ordinal)), StringComparison.Ordinal);

        string json = Fixtures.ToJson(report);
        Assert.Contains("\"length\": 48,\n          \"ranges\": [\n            {\n              \"offset\": 4,\n              \"length\": 2\n            },", json, StringComparison.Ordinal);
        Assert.Contains("\"bitLength\": 8,\n              \"ranges\": [", json, StringComparison.Ordinal);
    }

    [Fact]
    public void ACutPacketIsFlaggedByTheContainerAndTheFlagIsKeptByAsCutOnly()
    {
        MappedBytes whole = Split();
        Assert.False(whole.IsCut);
        Assert.False(new MappedBytes(Data, 0x40).IsCut);
        Assert.False(MappedBytes.Opaque(Data, 3, 9).IsCut);
        Assert.True(MappedBytes.Opaque(Data, 3, 9, isCut: true).IsCut);

        var packet = new MappedBytes(Data, [new ByteRange(0x100, 3), new ByteRange(0x200, 5)]) { EndPosition = 77, IsEndOfStream = true, FollowsGap = true };
        MappedBytes cut = packet.AsCut();
        Assert.True(cut.IsCut);
        Assert.False(packet.IsCut);
        Assert.Equal((77L, true, true), (cut.EndPosition, cut.IsEndOfStream, cut.FollowsGap));
        Assert.Equal(packet.Data.ToArray(), cut.Data.ToArray());
        Assert.Equal((packet.FileStart, packet.FileEnd, packet.OffsetOf(4), packet.IsOpaque), (cut.FileStart, cut.FileEnd, cut.OffsetOf(4), cut.IsOpaque));
        Assert.Equal(packet.FileRanges().Select(r => (r.Offset, r.Length)), cut.FileRanges().Select(r => (r.Offset, r.Length)));
        Assert.Same(cut, cut.AsCut());

        MappedBytes opaque = MappedBytes.Opaque(Data, 3, 9).AsCut();
        Assert.True(opaque.IsCut);
        Assert.True(opaque.IsOpaque);
        Assert.Equal((3L, 9L), (opaque.FileStart, opaque.FileEnd));

        // The members describe a packet; a slice of it is not one.
        Assert.False(cut.Slice(1, 3).IsCut);
    }

    [Fact]
    public void ReadTakesTheFlagForThePacketItPutsTogether()
    {
        using var stream = new MemoryStream(Data);
        var reader = new ByteReader(stream);
        IReadOnlyList<ByteRange> ranges = [new ByteRange(1, 2), new ByteRange(5, 3)];
        Assert.False(MappedBytes.Read(reader, ranges).IsCut);
        MappedBytes cut = MappedBytes.Read(reader, ranges, isCut: true);
        Assert.True(cut.IsCut);
        Assert.Equal(new byte[] { 11, 12, 15, 16, 17 }, cut.Data.ToArray());
    }

    // A copy that begins off a byte: bit n of it is bit n + 3 of the bytes it came from.
    [Fact]
    public void BitsAreCopiedIntoAlignedBytesWithTheirPlaceKept()
    {
        var source = new MappedBytes(new byte[] { 0b1111_0110, 0b0101_1010, 0b1100_0011, 0xFF }, 0x40);

        MappedBytes bytes = source.SliceBits(3, 16);

        Assert.Equal([0b1011_0010, 0b1101_0110], bytes.Span.ToArray());
        Assert.Equal((3, 0x40L, 0x43L), (bytes.BitShift, bytes.FileStart, bytes.FileEnd));
        Assert.Equal([new ByteRange(0x40, 3)], bytes.FileRanges());
        Assert.Equal([new ByteRange(0x41, 2)], bytes.FileRanges(1, 2));
        Assert.Equal(2, bytes.FileLength(0, 1));
        Node field = Node.FromBits("Bits", bytes, 4, 9);
        Assert.Equal((0x40L, 2L, 7, 5), (field.Offset, field.Length, field.BitOffset, field.BitLength));
        Node whole = Node.FromMapped("Byte", bytes, 1, 2);
        Assert.Equal((0x41L, 2L, 3, 8), (whole.Offset, whole.Length, whole.BitOffset, whole.BitLength));
    }

    // The last copied byte is filled up with zero bits, which are no bits of the file.
    [Fact]
    public void FillBitsOfACopyHaveNoPlaceInTheFile()
    {
        var source = new MappedBytes(new byte[] { 0xFF, 0xFF }, 0x40);

        MappedBytes bytes = source.SliceBits(10, 6);

        Assert.Equal([0b1111_1100], bytes.Span.ToArray());
        Assert.Equal([new ByteRange(0x41, 1)], bytes.FileRanges());
        Node all = Node.FromBits("Bits", bytes, 0, 8);
        Assert.Equal((0x41L, 1L, 2, 6), (all.Offset, all.Length, all.BitOffset, all.BitLength));
        Node past = Node.FromBits("Bits", bytes, 7, 8);
        Assert.Equal((0x42L, 0L), (past.Offset, past.Length));
    }

    // Slices of a copy, and copies of one, keep counting from the source's bits, across a gap in the file as well.
    [Fact]
    public void ShiftedBytesSliceAcrossRanges()
    {
        MappedBytes bytes = Split().SliceBits(4, 48);

        Assert.Equal([new ByteRange(0x100, 3), new ByteRange(0x200, 4)], bytes.FileRanges());
        MappedBytes slice = bytes.Slice(2, 2);
        Assert.Equal((4, 0x102L), (slice.BitShift, slice.FileStart));
        Assert.Equal([new ByteRange(0x102, 1), new ByteRange(0x200, 2)], slice.FileRanges());
        MappedBytes again = slice.SliceBits(6, 8);
        Assert.Equal((2, (byte)((slice.Span[0] << 6) | (slice.Span[1] >> 2))), (again.BitShift, again.Span[0]));
        Assert.Equal([new ByteRange(0x200, 2)], again.FileRanges());
        Assert.Equal(4, bytes.SliceBits(4, 8).Slice(0, 1).FileLength(0, 1) + 3);
        Assert.Equal(bytes.BitShift, bytes.AsCut().BitShift);
        Assert.Equal(bytes.FileRanges(), bytes.AsChecksumFailed().FileRanges());
    }

    // Every packet of every container passes through MappedBytes, so what a plain one costs is held: the object and its maps, and no copy of the data.
    [Fact]
    public void PlainPacketsCostNoMoreThanTheirMap()
    {
        var data = new byte[4096];
        _ = new MappedBytes(data, 0);
        int shifts = 0;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            shifts += new MappedBytes(data, i).BitShift;
        }

        long each = (GC.GetAllocatedBytesForCurrentThread() - before) / 1000;
        Assert.Equal(0, shifts);
        Assert.InRange(each, 1, 320);
    }

    [Fact]
    public void ASliceWhollyInTheZeroFillLiesAtTheSourcesEnd()
    {
        MappedBytes bytes = new MappedBytes(new byte[] { 0xAB, 0xCD }, 10).SliceBits(10, 6);

        MappedBytes fill = bytes.SliceBits(6, 2);

        Assert.Equal((0, 12L, 12L), (fill.Length, fill.FileStart, fill.FileEnd));
    }

    [Fact]
    public void ASliceOfASliceMayTakeItsZeroFillAlong()
    {
        MappedBytes first = new MappedBytes(new byte[] { 0xFF, 0xFF, 0xFF }, 10).SliceBits(1, 9);

        // first holds two bytes, 16 bits of which its two source bytes back 15.
        MappedBytes second = first.SliceBits(7, 9);

        Assert.Equal([0xC0], second.Data.ToArray());
        Assert.Equal([new ByteRange(11, 1)], second.FileRanges());
    }
}
