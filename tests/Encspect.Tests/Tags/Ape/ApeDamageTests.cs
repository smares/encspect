using System.Buffers.Binary;
using System.Text;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Tags.Ape;

// Damage in the header, footer and items of an APEv2 tag that no committed fixture has.
public class ApeDamageTests
{
    private static byte[] Block(uint size, uint count, uint flags, bool reservedSet = false)
    {
        byte[] block = new byte[32];
        "APETAGEX"u8.CopyTo(block);
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(8), 2000);
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(12), size);
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(16), count);
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(20), flags);
        if (reservedSet)
        {
            block[26] = 1;
        }

        return block;
    }

    private static byte[] Item(string key, string value, uint type = 0)
    {
        byte[] text = Encoding.ASCII.GetBytes(value);
        byte[] item = new byte[8 + key.Length + 1 + text.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(item, (uint)text.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(item.AsSpan(4), type << 1);
        Encoding.ASCII.GetBytes(key).CopyTo(item, 8);
        text.CopyTo(item, 8 + key.Length + 1);
        return item;
    }

    private static readonly byte[] Frame = [0xFF, 0xFB, 0x10, 0x00, 0x00, 0x00, 0x01, 0x90, .. new byte[96]];

    private static byte[] Audio() => [.. Enumerable.Repeat(Frame, 8).SelectMany(b => b)];

    private static Report Analyze(byte[] data) => Analyzer.CreateDefault().Analyze("damage.mp3", new MemoryStream(data));

    private static void AssertFinding(Report report, string code)
    {
        Finding finding = Assert.Single(report.Findings, f => f.Code == code);
        Assert.NotNull(finding.Path);
    }

    // The header at the start of the file says it has no header.
    [Fact]
    public void AHeaderWithoutTheHasHeaderFlagIsReported()
    {
        byte[] item = Item("Title", "x");
        AssertFinding(Analyze([.. Block((uint)item.Length, 1, 0x60000000), .. item, .. Audio()]), "ape.header-flags");
    }

    // The header announces a footer that is not there.
    [Fact]
    public void AMissingFooterIsReported()
    {
        byte[] item = Item("Title", "x");
        AssertFinding(Analyze([.. Block((uint)item.Length + 32, 1, 0xA0000000), .. item, .. new byte[32], .. Audio()]), "ape.footer-missing");
    }

    // An item of the reserved type 3.
    [Fact]
    public void AReservedItemTypeIsReported()
    {
        byte[] item = Item("Title", "x", 3);
        byte[] footer = Block((uint)item.Length + 32, 1, 0x80000000);
        AssertFinding(Analyze([.. Audio(), .. item, .. footer]), "ape.item-type-reserved");
    }

    // The reserved bytes of the footer are not zero.
    [Fact]
    public void ReservedBytesThatAreNotZeroAreReported()
    {
        byte[] item = Item("Title", "x");
        byte[] footer = Block((uint)item.Length + 32, 1, 0x80000000, reservedSet: true);
        AssertFinding(Analyze([.. Audio(), .. item, .. footer]), "ape.reserved-not-zero");
    }
}
