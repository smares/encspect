using Encspect.Core;
using Encspect.Formats.Matroska;
using Encspect.Host;
using static Encspect.Tests.Support.MatroskaBuilder;

namespace Encspect.Tests.Formats.Matroska;

// Keyframes reach the codec parser as MappedBytes.IsSyncSample only where a track tells its blocks apart: muxers mark every audio block as one, which says nothing.
public class MatroskaSyncSampleTests
{
    private static readonly byte[] Frame = [0xFC, 0xFF, 0xFE];

    private static byte[] Block(int timestamp, bool isKeyframe) => Element(0xA3, [0x81, (byte)(timestamp >> 8), (byte)timestamp, (byte)(isKeyframe ? 0x80 : 0), .. Frame]);

    // A BlockGroup whose Block has the given ReferenceBlock, or none.
    private static byte[] Group(int timestamp, int? reference) =>
        Element(0xA0, Concat(Element(0xA1, [0x81, (byte)(timestamp >> 8), (byte)timestamp, 0, .. Frame]), reference is { } r ? Element(0xFB, [(byte)r]) : []));

    private static bool?[] Flags(params byte[][] blocks)
    {
        byte[] file = File(Info(), Element(0x1654AE6B, OpusTrack(1)), Cluster(0, blocks));
        var seen = new List<bool?>();
        var codec = new ActionCodec("opus", context => seen.AddRange(context.Packets!.Select(p => p.IsSyncSample)));
        new Analyzer(DefaultParsers.Tags, [new MatroskaParser()], [codec]).Analyze("flags.mka", new MemoryStream(file));

        // The CodecPrivate header packet comes first and has no mark.
        return [.. seen.Skip(1)];
    }

    [Fact]
    public void ATrackWhoseBlocksAreAllKeyframesStatesNothing()
    {
        Assert.Equal<bool?>([null, null], Flags(Block(0, true), Block(20, true)));
        Assert.Equal<bool?>([null, null], Flags(Group(0, null), Group(20, null)));
    }

    [Fact]
    public void ATrackThatTellsSimpleBlocksApartMarksThem() => Assert.Equal<bool?>([true, false, true], Flags(Block(0, true), Block(20, false), Block(40, true)));

    // A Block of a BlockGroup is a keyframe when the group has no ReferenceBlock (RFC 9559, section 5.1.3.5.5); its flags byte has no keyframe bit.
    [Fact]
    public void AReferenceBlockMarksTheBlockOfItsGroupAsNoKeyframe() => Assert.Equal<bool?>([true, false], Flags(Group(0, null), Group(20, -20)));

    // Fixed-size lacing (RFC 9559, section 10.3.4): two frames in one block.
    private static byte[] Laced(int timestamp) => [0x81, (byte)(timestamp >> 8), (byte)timestamp, 0x04, 1, .. Frame, .. Frame];

    [Fact]
    public void OfALacedBlockGroupOnlyTheFirstFrameIsMarked() =>
        Assert.Equal<bool?>([true, null, false, null], Flags(Element(0xA0, Element(0xA1, Laced(0))), Element(0xA0, Concat(Element(0xA1, Laced(40)), Element(0xFB, [216])))));

    // A SimpleBlock cut before its flags byte states nothing, and does not make the other blocks' marks count.
    [Fact]
    public void ABlockTooShortForItsFlagsSaysNothing() => Assert.Equal<bool?>([null, null], Flags(Block(0, true), Block(20, true), Element(0xA3, [0x81, 0, 40])));
}
