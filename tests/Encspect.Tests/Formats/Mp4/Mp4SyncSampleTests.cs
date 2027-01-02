using Encspect.Core;
using Encspect.Formats.Mp4;
using Encspect.Host;

namespace Encspect.Tests.Formats.Mp4;

// The sync samples of a track reach the codec parser as MappedBytes.IsSyncSample: from the stss box (a track without one has every sample a sync sample), and in a fragmented file from the sample flags (trex, tfhd and trun);
// null where the container says nothing. The AAC parser's side is the finding of usac-sync-sample-dependent.
public class Mp4SyncSampleTests
{
    private static bool?[] Flags(byte[] file)
    {
        var seen = new List<bool?>();
        var codec = new ActionCodec("aac", context => seen.AddRange(context.Packets!.Select(p => p.IsSyncSample)));
        new Analyzer(DefaultParsers.Tags, [new Mp4Parser()], [codec]).Analyze("flags.mp4", new MemoryStream(file));
        return [.. seen];
    }

    private static int?[] Rolls(byte[] file)
    {
        var seen = new List<int?>();
        var codec = new ActionCodec("aac", context => seen.AddRange(context.Packets!.Select(p => p.RollDistance)));
        new Analyzer(DefaultParsers.Tags, [new Mp4Parser()], [codec]).Analyze("rolls.mp4", new MemoryStream(file));
        return [.. seen];
    }

    private static byte[] Read(string folder, string name) => File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, folder, name));

    [Fact]
    public void TheSamplesOfAnStssBoxAreSyncSamplesAndTheOthersAreNot()
    {
        bool?[] flags = Flags(Read("mp4", "usac-sync-samples.m4a"));

        Assert.Equal<bool?>([true, false, false, true, false, false, true], flags);
    }

    [Fact]
    public void EverySampleOfATrackWithoutAnStssBoxIsASyncSample()
    {
        bool?[] flags = Flags(Read("mp4", "xhe-aac-config.m4a"));

        Assert.NotEmpty(flags);
        Assert.All(flags, f => Assert.True(f));
    }

    // A box that cannot be read still says that some samples are none: no sample is taken for one.
    [Fact]
    public void AnStssBoxCutInsideItsCountStatesNothing()
    {
        byte[] file = Read("mp4", "usac-sync-samples.m4a");
        // The box keeps its version and flags; a free box takes the place of the rest.
        int stss = file.AsSpan().IndexOf("stss"u8) - 4;
        int size = file[stss + 3];
        file[stss + 3] = 12;
        byte[] free = [0, 0, 0, (byte)(size - 12), .. "free"u8];
        free.CopyTo(file, stss + 12);

        bool?[] flags = Flags(file);

        Assert.NotEmpty(flags);
        Assert.All(flags, f => Assert.Null(f));
    }

    [Fact]
    public void TheDefaultSampleFlagsOfATrexBoxStateWhetherTheFragmentsSamplesAreSyncSamples()
    {
        byte[] file = Read("mp4", "fragmented.mp4");

        Assert.All(Flags(file), f => Assert.True(f));

        // trex: version and flags, track ID, description index, duration, size, then the default sample flags; bit 16 is sample_is_non_sync_sample (ISO/IEC 14496-12 8.8.3.1).
        int trex = file.AsSpan().IndexOf("trex"u8);
        Assert.True(trex > 0);
        int flagsAt = trex + 4 + 4 + 4 + 4 + 4 + 4;
        file[flagsAt + 1] = 0x01;

        Assert.All(Flags(file), f => Assert.False(f));
    }

    [Fact]
    public void AnUnsetFlagIsNullAndSurvivesTheCopiesOfAPacket()
    {
        MappedBytes packet = MappedBytes.Opaque(new byte[] { 1, 2 }, 0, 2);

        Assert.Null(packet.IsSyncSample);
        Assert.Null(packet.AsCut().IsSyncSample);

        MappedBytes marked = MappedBytes.Read(new ByteReader(new MemoryStream([1, 2, 3]), CancellationToken.None), [new ByteRange(0, 3)], isSyncSample: true);
        Assert.True(marked.AsCut().IsSyncSample);
        Assert.True(marked.AsChecksumFailed().IsSyncSample);
        Assert.Null(marked.Slice(0, 2).IsSyncSample);
    }

    // The audio pre-roll group (sgpd and sbgp of type prol) gives a sample its roll distance, 0 where it lies in none of the runs; a track without the group states nothing.
    [Fact]
    public void ThePreRollGroupOfTheSampleTableGivesTheRollDistances()
    {
        Assert.Equal<int?>([1, 0, 1, 0], Rolls(Read("mp4", "usac-prol-group.m4a")));
        Assert.Equal<int?>([1, 1, 1, 0], Rolls(Read("mp4", "usac-prol-group-differs.m4a")));
        Assert.Equal<int?>([1, 0, 0, 0], Rolls(Read("mp4", "usac-prol-group-partial.m4a")));
        Assert.All(Rolls(Read("mp4", "xhe-aac-config.m4a")), r => Assert.Null(r));
    }

    // The roll distance, like the sync flag, survives the copies of a packet and is dropped by a slice.
    [Fact]
    public void TheRollDistanceSurvivesTheCopiesOfAPacketAndNotASlice()
    {
        MappedBytes marked = MappedBytes.Read(new ByteReader(new MemoryStream([1, 2, 3]), CancellationToken.None), [new ByteRange(0, 3)], rollDistance: 1);

        Assert.Equal(1, marked.RollDistance);
        Assert.Equal(1, marked.AsCut().RollDistance);
        Assert.Equal(1, marked.AsChecksumFailed().RollDistance);
        Assert.Null(marked.Slice(0, 2).RollDistance);
        Assert.Null(MappedBytes.Opaque(new byte[] { 1 }, 0, 1).RollDistance);
    }
}
