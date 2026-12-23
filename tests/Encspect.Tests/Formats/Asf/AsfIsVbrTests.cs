using System.Buffers.Binary;
using System.Text;
using Encspect.Host;

namespace Encspect.Tests.Formats.Asf;

// The IsVBR attribute of the Metadata Object names its stream (ASF specification, section 4.7): an audio stream's own record wins over a record for the whole file.
public class AsfIsVbrTests
{
    private const string Metadata = "C5F8CBEA-5BAF-4877-8467-AA8C44FA4CCA";

    private static byte[] Record(int stream, bool value)
    {
        byte[] name = Encoding.Unicode.GetBytes("IsVBR\0");
        byte[] record = new byte[12 + name.Length + 2];
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(2), (ushort)stream);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(4), (ushort)name.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(6), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(8), 2);
        name.CopyTo(record.AsSpan(12));
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(12 + name.Length), (ushort)(value ? 1 : 0));
        return record;
    }

    // The file's Extended Content Description states false for the whole file; its one audio stream is number 1, and 2 stands for a video stream, whose record comes first.
    [Theory]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, null, false)]
    public void TheAudioStreamsOwnRecordWins(bool video, bool? audio, bool expected)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "asf", "external-windows-wma10pro-cbr-stereo-44k-128.wma"));

        // The writer's own Metadata Object holds one record, of the audio stream: make it the video stream's.
        int at = file.AsSpan().IndexOf(Guid.Parse(Metadata).ToByteArray()) + 26;
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(at + 2), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(at + 24), (ushort)(video ? 1 : 0));
        byte[] data = file;
        if (audio is { } own)
        {
            data = AsfBuilder.InHeader(file, AsfBuilder.Object(Metadata, [1, 0, .. Record(1, own)]), extension: true);
        }

        using var stream = new MemoryStream(data);

        var report = Analyzer.CreateDefault().Analyze("probe.wma", stream, new AnalysisOptions());

        Assert.Equal(expected, Assert.Single(report.Streams).IsVbr);
    }
}
