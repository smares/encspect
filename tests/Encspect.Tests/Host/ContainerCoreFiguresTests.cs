using System.Buffers.Binary;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Host;

// A container may state what the core's frames state where the output holds more (mp3PRO's doubled rate, MP3 Surround's six channels), or what the output
// holds; any other figure is a warning.
public class ContainerCoreFiguresTests
{
    private const string Surround = "mpeg-audio/external-fhg-surround-cbr.mp3";
    private const string Pro = "mpeg-audio/mp3pro/external-impload-mp3pro-44k-cbr64.mp3";

    [Theory]
    [InlineData(Surround, 2, 44100, false)]
    [InlineData(Surround, 6, 44100, false)]
    [InlineData(Surround, 1, 44100, true)]
    [InlineData(Surround, 2, 48000, true)]
    [InlineData(Pro, 2, 22050, false)]
    [InlineData(Pro, 2, 44100, false)]
    [InlineData(Pro, 2, 32000, true)]
    [InlineData(Pro, 6, 22050, true)]
    public void The_stated_figures_of_the_core_or_the_output_are_right(string fixture, int channels, int rate, bool isWarned)
    {
        List<byte[]> frames = Frames(fixture);
        Assert.Equal(isWarned, Findings(Wave(frames, channels, rate)).Contains("wav.format-differs-from-stream"));
        IReadOnlyList<string> matroska = Findings(Matroska(frames, channels, rate));
        Assert.Equal(isWarned, matroska.Contains("matroska.channels-differ") || matroska.Contains("matroska.sample-rate-differs"));
    }

    private static List<byte[]> Frames(string fixture)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, fixture));
        Report report = Analyzer.CreateDefault().Analyze("core.mp3", new MemoryStream(file));
        return [.. report.Root.Children.First(n => n.Name == "MPEG Audio").Children.Where(n => n.Name == "Frame").Take(40)
            .Select(n => file.AsSpan((int)n.Offset, (int)n.Length).ToArray())];
    }

    private static IReadOnlyList<string> Findings(byte[] file)
    {
        Report report = Analyzer.CreateDefault().Analyze("core.bin", new MemoryStream(file));
        Assert.Single(report.Streams);
        return [.. report.Findings.Select(f => f.Code)];
    }

    // A WAVE file of the frames with format tag 0x55 and the 12 bytes of the MPEGLAYER3WAVEFORMAT.
    private static byte[] Wave(List<byte[]> frames, int channels, int rate)
    {
        byte[] data = [.. frames.SelectMany(f => f)];
        byte[] format = new byte[30];
        BinaryPrimitives.WriteUInt16LittleEndian(format, 0x55);
        BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(2), (ushort)channels);
        BinaryPrimitives.WriteUInt32LittleEndian(format.AsSpan(4), (uint)rate);
        BinaryPrimitives.WriteUInt32LittleEndian(format.AsSpan(8), 24000);
        BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(16), 12);
        BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(18), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(24), (ushort)frames[0].Length);
        BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(26), 1);
        byte[] body = [.. "WAVE"u8, .. Chunk("fmt ", format), .. Chunk("data", data)];
        return [.. Chunk("RIFF", body)];
    }

    private static byte[] Chunk(string id, byte[] payload)
    {
        byte[] head = [.. System.Text.Encoding.ASCII.GetBytes(id), 0, 0, 0, 0];
        BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(4), payload.Length);
        return [.. head, .. payload, .. new byte[payload.Length & 1]];
    }

    private static byte[] Matroska(List<byte[]> frames, int channels, int rate)
    {
        byte[] frequency = new byte[8];
        BinaryPrimitives.WriteDoubleBigEndian(frequency, rate);
        byte[] audio = MatroskaBuilder.Element(0xE1, MatroskaBuilder.Element(0xB5, frequency), MatroskaBuilder.Unsigned(0x9F, (ulong)channels));
        byte[] track = MatroskaBuilder.Element(0xAE, MatroskaBuilder.Unsigned(0xD7, 1), MatroskaBuilder.Unsigned(0x73C5, 1), MatroskaBuilder.Unsigned(0x83, 2),
            MatroskaBuilder.Text(0x86, "A_MPEG/L3"), audio);
        return MatroskaBuilder.File(MatroskaBuilder.Info(), MatroskaBuilder.Element(0x1654AE6B, track),
            MatroskaBuilder.Cluster(0, [.. frames.Select((f, i) => MatroskaBuilder.SimpleBlock(1, i * 26, f))]));
    }
}
