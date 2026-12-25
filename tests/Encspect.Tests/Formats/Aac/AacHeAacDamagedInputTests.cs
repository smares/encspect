using System.Buffers.Binary;
using Encspect.Core;
using Encspect.Host;
using Encspect.Tests.Decoding;
using Encspect.Tests.Support;

namespace Encspect.Tests.Formats.Aac;

// HE-AAC streams whose SBR or parametric stereo data states what the specification does not allow: they are decoded to the end, and the damaged data is a finding of the parser or is carried
// as the standard's ranges say, never decode.failed.
public class AacHeAacDamagedInputTests
{
    private static Report Decode(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "fuzz", name));
        return Analyzer.CreateDefault().Analyze(name, new MemoryStream(file), new AnalysisOptions { Decoding = new DecodeOptions { MaxWork = long.MaxValue, Output = _ => new DecoderWorkTests.NullSink() } });
    }

    // Envelope borders of a VARVAR frame (bs_var_bord_0 3, bs_num_rel_0 3 of 8 slots, bs_var_bord_1 0): 3, 11, 19, 27 and then 8 and 16 do not rise, and passed the 40 time slots.
    [Fact]
    public void SbrBordersOutsideTheFrameAreDamagedSbrData()
    {
        Report report = Decode("aac-sbr-varvar-borders-outside-the-frame.bin");

        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
        Assert.Contains(report.Findings, f => f.Code == "aac.sbr-data-invalid" && f.Message.Contains("envelope borders", StringComparison.Ordinal));
    }

    // Low delay SBR data (ER AAC ELD) states no length, so its node ends where the data was read to: the finding on a header that needs seven patches points to that node, not to the rest of the unit.
    [Fact]
    public void AFindingOnLowDelaySbrDataPointsToItsNode()
    {
        Report report = Decode("aac-eld-sbr-patches-over-limit.bin");

        Finding finding = Assert.Single(report.Findings, f => f.Code == "aac.sbr-patches-over-limit");
        Assert.Contains("7 patches", finding.Message, StringComparison.Ordinal);
        Assert.Equal((6204, 11), (finding.Node!.Offset, finding.Node.Length));
        Assert.All(report.Findings, f => Assert.True(f.Path is not null, $"The node of {f.Code} is not in the tree."));
    }

    // The same access unit cut right after its SBR header: no SBR data is left that a finding could point to, so the block is one that ends too early.
    [Fact]
    public void AnAccessUnitThatEndsWithItsLowDelaySbrHeaderEndsTooEarly()
    {
        const int unit = 6123;
        const int extraFlags = 6204; // the byte with bs_header_extra_1 and bs_header_extra_2 in its first two bits
        const int sizeEntry = 562 + 16 + (41 * 4); // the unit's entry in stsz
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "fuzz", "aac-eld-sbr-patches-over-limit.bin"));
        file[extraFlags] = (byte)(0x40 | (file[extraFlags] & 0x3F)); // only bs_header_extra_2, whose six bits end the header with the byte
        BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(sizeEntry), extraFlags + 1 - unit);

        Report report = Analyzer.CreateDefault().Analyze("cut.m4a", new MemoryStream(file));

        Finding finding = Assert.Single(report.Findings, f => f.Code == "aac.element-past-end");
        Assert.Equal((unit, extraFlags + 1 - unit), (finding.Node!.Offset, finding.Node.Length));
        Assert.All(report.Findings, f => Assert.True(f.Path is not null, $"The node of {f.Code} is not in the tree."));
    }

    // Four channels of ER AAC ELD with low delay SBR, a unit that breaks after its first "SBR Data": the tree reads the unit again with the SBR headers that were in force before it, so every finding points to a node.
    [Fact]
    public void AFindingInABrokenUnitOfFourChannelsPointsToItsNode()
    {
        Report report = Decode("aac-eld-sbr-header-in-force.bin");

        Assert.NotEmpty(report.Findings);
        Assert.All(report.Findings, f => Assert.True(f.Path is not null, $"The node of {f.Code} is not in the tree."));
    }

    // Three channels, broken units whose ps_data runs past its extension: where the SBR data end depends on the parametric stereo header in force, which the tree takes over too.
    [Fact]
    public void AFindingAfterParametricStereoDataPastItsExtensionPointsToItsNode()
    {
        string path = Path.Combine(Fixtures.FixtureDirectory, "mp4", "eld-ld-sbr-ps-state.m4a");
        Report report = Analyzer.CreateDefault().Analyze(path, new MemoryStream(File.ReadAllBytes(path)), new AnalysisOptions());

        Assert.NotEmpty(report.Findings);
        Assert.All(report.Findings, f => Assert.True(f.Path is not null, $"The node of {f.Code} is not in the tree."));
    }

    // Fine IID values of 15 and then a coarse header in a frame without envelopes: the carried values are held to the coarse range.
    [Fact]
    public void ParametricStereoIidCarriedIntoACoarseFrameStaysInRange()
    {
        Report report = Decode("aac-ps-fine-to-coarse-iid-without-envelopes.bin");

        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
        Assert.Equal(DecodeStatus.Decoded, report.Streams.Single().Verification!.Decoding);
    }

    // The fuzzer's input of seed 256416132, iteration 147055, cut down: a 960-sample frame has 30 QMF slots, and the last border of a parametric stereo envelope (bs_ps_border_position + 1, 5 bits)
    // was 32. The border indexed the mixing past the 30 slots (an IndexOutOfRangeException); it is held to the frame's end as the borders before it are.
    [Fact]
    public void AParametricStereoBorderPastTheLastSlotIsHeldToTheFrame()
    {
        Report report = Decode("aac-ps-border-past-the-last-slot.bin");

        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
        Assert.Contains(report.Findings, f => f.Code == "aac.ps-border-past-frame");
    }

    // The fuzzer's input of seed 875208047, iteration 82583: an audio pre-roll access unit breaks its syntax in its second element, after the first element's cuts were stored. The skeleton of the
    // block stopped at that element with no cut left for it (an IndexOutOfRangeException when its children were built); a unit that broke is now stored whole behind a marker, and its children build as the first reading saw them.
    [Fact]
    public void ABrokenPreRollUnitBuildsItsChildren()
    {
        Report report = Decode("aac-usac-preroll-unit-breaks-after-an-element.bin");

        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
        Assert.Contains(report.Findings, f => f.Code == "aac.usac-preroll-unit-invalid");
        TestFiles.CheckInsideParents(report.Root);
        static Node? Find(Node n, string name) => n.Name == name ? n : n.Children.Select(c => Find(c, name)).FirstOrDefault(f => f is not null);
        Node unit = Find(report.Root, "Pre-Roll Access Unit")!;
        Assert.Contains(unit.Children, c => c.Name == "EXT");
        Assert.Contains(unit.Children.Single(c => c.Name == "SCE").Children, c => c.Name == "FD Channel Stream");
    }

    // The fuzzer's input of seed 8, iteration 17344: a UsacConfig whose elements are all extensions has no output channel. The decoder declared a stream of 0 channels (an
    // ArgumentOutOfRangeException, decode.failed); the configuration is refused with a finding instead.
    [Fact]
    public void AUsacConfigWithoutAChannelElementIsRefusedNotFailed()
    {
        Report report = Decode("aac-usac-config-without-a-channel-element.bin");

        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
        Assert.Contains(report.Findings, f => f.Code == "decode.not-possible" && f.Message.Contains("no audio channel", StringComparison.Ordinal));
        Assert.All(report.Findings, f => Assert.NotNull(f.Path));
    }

    // Bits flipped in the parametric stereo extension's IPD and OPD, its size and its coded values: whatever they come to, the stream is analyzed and decoded without an unhandled exception.
    [Fact]
    public void DamagedPhaseDifferencesNeverFailTheAnalysisOrTheDecoder()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", "adts", "ps-phase.aac"));
        var random = new Random(20261127);
        for (int round = 0; round < 150; round++)
        {
            byte[] damaged = (byte[])file.Clone();
            for (int flip = 0; flip < 1 + (round % 4); flip++)
            {
                // The access units' bodies, after the ADTS header of the first frame.
                int at = 7 + random.Next(damaged.Length - 7);
                damaged[at] ^= (byte)(1 << random.Next(8));
            }

            Report report = Analyzer.CreateDefault().Analyze("damaged.aac", new MemoryStream(damaged), new AnalysisOptions { Decoding = new DecodeOptions { MaxWork = long.MaxValue, Output = _ => new DecoderWorkTests.NullSink() } });
            Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
        }
    }

    private static StreamInfo Measured(string name, string folder, out Report report)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, folder, name));
        report = Analyzer.CreateDefault().Analyze(name, new MemoryStream(file), new AnalysisOptions { Decoding = new DecodeOptions { MaxWork = 1 << 24, Output = _ => new DecoderWorkTests.NullSink(), Measure = new MeasureOptions() } });
        return report.Streams.Single();
    }

    // A block whose channel elements differ from the last block's (a single channel element where a pair was, in a stream whose frames all hold SBR data) is a loss: the SBR state of the
    // elements no longer fits it, so it is decoded from reset state and withheld, as the one after a gap (the second test counts the withheld samples; this input ends inside its mdat). The buffers of an element serve a pair or a single channel, whichever the block has
    // (the first version indexed the second channel of a one-channel buffer: an IndexOutOfRangeException).
    [Fact]
    public void ABlockWhoseElementLayoutChangesIsDecodedFromResetStateAndWithheld()
    {
        _ = Measured("aac-sbr-element-width-changes.bin", "fuzz", out Report report);

        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed" or "measure.failed");
        Assert.Contains(report.Findings, f => f.Code == "aac.layout-changed");
    }

    // The same counts in another order (channel configuration 3) change the layout too: every block but the first is withheld, and the parser says why.
    [Fact]
    public void ElementsInAnotherOrderAreReportedAndTheirBlocksWithheld()
    {
        StreamInfo stream = Measured("elements-order-changes.aac", Path.Combine("aac", "adts"), out Report report);

        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed" or "measure.failed");
        Assert.Contains(report.Findings, f => f.Code == "aac.layout-changed");
        Assert.Equal(5 * 1024, stream.Measurements!.WithheldSamples);
    }

    // The fuzzer's input of seed 447696420 (iteration 117641, not cut down): a mono stream with SBR at an extension rate below the core's, which decodes to two channels (1.6.6.3) through the parametric
    // stereo path, whose right channel's slice started at 2 x 1,024 in a buffer of 2 x 1,024 (an ArgumentOutOfRangeException, decode.failed). Every mono stream with downsampled SBR and no PS signaled absent took that path.
    // The output the fix writes is pinned by mp4/ps-downsampled.m4a.
    [Fact]
    public void ParametricStereoOverDownsampledSbrIsDecodedWithoutFailing()
    {
        _ = Measured("aac-ps-over-downsampled-sbr.bin", "fuzz", out Report report);

        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed" or "measure.failed");
    }

    // The fixture's parametric stereo parameters make the channels differ; a decoder that copied the left channel into the right would not.
    [Fact]
    public void ParametricStereoOverDownsampledSbrWritesTwoChannelsAtTheCoreRate()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mp4", "ps-downsampled.m4a"));
        var sink = new VorbisStreams.RecordingSink();
        Report report = Analyzer.CreateDefault().Analyze("ps-downsampled.m4a", new MemoryStream(file), new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => sink } });

        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
        Assert.Equal(12 * 1024, sink.Samples);
        float[][] channels = [.. sink.Blocks.Select(b => b.Channels).Aggregate(new float[][] { [], [] }, (all, c) => [[.. all[0], .. c[0]], [.. all[1], .. c[1]]])];
        Assert.Equal(2, sink.Blocks[0].Channels.Length);
        double difference = 0;
        for (int i = 0; i < channels[0].Length; i++)
        {
            difference += Math.Abs(channels[0][i] - channels[1][i]);
        }

        Assert.True(difference > 1, $"the channels differ by {difference}");
    }
}
