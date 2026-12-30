using System.Buffers.Binary;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.MpegAudio;

// A VBRX header sits after a seek table whose size the file states, in a frame of its own length: the bounds of that position, of the 56 bytes and of a sample count
// above the range of a signed integer produce findings, never an exception (docs/formats/mpeg-audio.md, "VBRX").
public class VbrxBoundsTests
{
    private const int VbriOffset = 36;
    private const string Base = "mpeg-audio/mp3pro/external-lamex-mp3pro-cbr64-brief.mp3";

    private static byte[] Original() => File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, Base));

    private static int VbrxAt(byte[] data) => data.AsSpan().IndexOf("VBRX"u8);

    private static int FirstFrameLength(byte[] data) => data.AsSpan(4).IndexOf(new byte[] { 0xFF, 0xF3 }) + 4;

    private static ushort Crc16(ReadOnlySpan<byte> data)
    {
        int crc = 0;
        foreach (byte value in data)
        {
            crc ^= value;
            for (int i = 0; i < 8; i++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xA001 : crc >> 1;
            }
        }

        return (ushort)crc;
    }

    private static byte[] WithSamples(ulong samples)
    {
        byte[] data = Original();
        int p = VbrxAt(data);
        BinaryPrimitives.WriteUInt64BigEndian(data.AsSpan(p + 8), samples);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(p + 54), Crc16(data.AsSpan(0, p + 54)));
        return data;
    }

    private static Report Analyze(byte[] data) => Analyzer.CreateDefault().Analyze("vbrx-bounds.mp3", new MemoryStream(data));

    private static void AssertReported(Report report, string code)
    {
        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
        Assert.Contains(report.Findings, f => f.Code == code);
    }

    [Theory]
    [InlineData(ulong.MaxValue)]
    [InlineData((1UL << 63) + 5)]
    [InlineData(long.MaxValue)]
    public void ASampleCountBeyondTheFramesIsAMismatchWithTheStoredValue(ulong samples)
    {
        Report report = Analyze(WithSamples(samples));
        AssertReported(report, "mpeg-audio.vbrx-sample-count-mismatch");
        Finding finding = report.Findings.Single(f => f.Code == "mpeg-audio.vbrx-sample-count-mismatch");
        Assert.Contains(samples.ToString(System.Globalization.CultureInfo.InvariantCulture), Fixtures.Plain(finding.Message), StringComparison.Ordinal);
    }

    [Fact]
    public void ASeekTableLargerThanTheFrameLeavesNoRoomForTheHeader()
    {
        byte[] data = Original();
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(VbriOffset + 18), ushort.MaxValue);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(VbriOffset + 22), 4);
        Report report = Analyze(data);
        AssertReported(report, "mpeg-audio.vbr-header-truncated");
        Assert.DoesNotContain(report.Findings, f => f.Code.StartsWith("mpeg-audio.vbrx-", StringComparison.Ordinal));
    }

    [Fact]
    public void ASignatureInTheFramesLastFourBytesIsATruncatedHeader()
    {
        byte[] data = Original();
        int frame = FirstFrameLength(data);
        int entries = (frame - 4 - (VbriOffset + 26)) / 2;
        Assert.Equal(frame - 4, VbriOffset + 26 + (entries * 2));
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(VbriOffset + 18), (ushort)entries);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(VbriOffset + 22), 2);
        "VBRX"u8.CopyTo(data.AsSpan(frame - 4));
        AssertReported(Analyze(data), "mpeg-audio.vbrx-truncated");
    }

    [Theory]
    [InlineData(2)]
    [InlineData(6)]
    [InlineData(30)]
    [InlineData(55)]
    public void AFileThatEndsInsideTheHeaderIsReported(int kept)
    {
        byte[] data = Original();
        int p = VbrxAt(data);
        Report report = Analyze(data.AsSpan(0, p + kept).ToArray());
        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
        Assert.NotEmpty(report.Findings);
    }

    [Fact]
    public void AnEmptySeekTablePutsTheHeaderRightAfterTheFixedPart()
    {
        byte[] data = Original();
        int p = VbrxAt(data);
        int fixedEnd = VbriOffset + 26;
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(VbriOffset + 18), 0);
        data.AsSpan(p, 56).CopyTo(data.AsSpan(fixedEnd));
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(fixedEnd + 54), Crc16(data.AsSpan(0, fixedEnd + 54)));
        Report report = Analyze(data);
        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed" or "mpeg-audio.vbrx-crc-mismatch");
    }

    [Fact]
    public void ADelayAndPaddingAtTheirLargestValuesAreReportedAsStored()
    {
        byte[] data = Original();
        int p = VbrxAt(data);
        int block = p + 20;
        data[block + 21] = 0xFF;
        data[block + 22] = 0xFF;
        data[block + 23] = 0xFF;
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(p + 54), Crc16(data.AsSpan(0, p + 54)));
        AssertReported(Analyze(data), "mpeg-audio.vbrx-sample-count-mismatch");
    }
}
