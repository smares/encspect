using System.Buffers.Binary;
using System.Text;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Dts;

// A DTS 96/24 stream holds a 48 kHz core and decodes to 96 kHz: a container that states either rate is right.
public class DtsContainerRateTests
{
    private const string Fixture = "dts/x96-tones.dts";

    [Fact]
    public void AWavFileThatStatesTheCoreRateOfADts9624StreamGivesNoWarning()
    {
        byte[] stream = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, Fixture));
        byte[] fmt = new byte[16];
        BinaryPrimitives.WriteUInt16LittleEndian(fmt, 0x2001);
        BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(2), 6);
        BinaryPrimitives.WriteInt32LittleEndian(fmt.AsSpan(4), 48000);
        BinaryPrimitives.WriteInt32LittleEndian(fmt.AsSpan(8), 192000);
        BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(12), 1);
        byte[] body = [.. "WAVE"u8, .. Chunk("fmt ", fmt), .. Chunk("data", stream)];

        Report report = Analyze("core-rate.wav", Chunk("RIFF", body));

        Assert.Equal(96000, Assert.Single(report.Streams).SampleRate);
        Assert.DoesNotContain(report.Findings, f => f.Code == "wav.format-differs-from-stream");
    }

    [Fact]
    public void AMatroskaTrackThatStatesTheCoreRateOfADts9624StreamGivesNoWarning()
    {
        byte[] stream = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, Fixture));
        byte[] rate = new byte[8];
        BinaryPrimitives.WriteDoubleBigEndian(rate, 48000);
        byte[] track = MatroskaBuilder.Element(0xAE, MatroskaBuilder.Unsigned(0xD7, 1), MatroskaBuilder.Unsigned(0x73C5, 1), MatroskaBuilder.Unsigned(0x83, 2),
            MatroskaBuilder.Text(0x86, "A_DTS"), MatroskaBuilder.Element(0xE1, MatroskaBuilder.Element(0xB5, rate), MatroskaBuilder.Unsigned(0x9F, 6)));
        byte[] file = MatroskaBuilder.File(MatroskaBuilder.Info(), MatroskaBuilder.Element(0x1654AE6B, track),
            MatroskaBuilder.Cluster(0, MatroskaBuilder.SimpleBlock(1, 0, stream)));

        Report report = Analyze("core-rate.mka", file);

        Assert.Equal(96000, Assert.Single(report.Streams).SampleRate);
        Assert.DoesNotContain(report.Findings, f => f.Code == "matroska.sample-rate-differs");
    }

    private static byte[] Chunk(string id, byte[] payload)
    {
        byte[] size = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(size, payload.Length);
        return [.. Encoding.ASCII.GetBytes(id), .. size, .. payload, .. new byte[payload.Length & 1]];
    }

    private static Report Analyze(string name, byte[] data) => Analyzer.CreateDefault().Analyze(name, new MemoryStream(data), new AnalysisOptions());
}
