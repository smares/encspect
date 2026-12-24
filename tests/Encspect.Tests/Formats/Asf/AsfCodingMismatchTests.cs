using System.Buffers.Binary;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Asf;

// Every Windows Media Audio coding under the format tag of every other: each gives a warning. Voice data under the Standard and Professional tags pass the checks of
// those codings for a few frames, so the count of samples is what shows it.
public class AsfCodingMismatchTests
{
    private const ushort Standard = 0x0161;
    private const ushort Professional = 0x0162;
    private const ushort Lossless = 0x0163;
    private const ushort Voice = 0x000A;

    private static readonly (ushort Tag, string Fixture)[] Codings =
    [
        (Standard, "external-windows-wma92-cbr-stereo-44k-128.wma"),
        (Professional, "external-windows-wma10pro-cbr-stereo-44k-128.wma"),
        (Lossless, "external-windows-wma92lossless-stereo-44k-16.wma"),
        (Voice, "external-windows-wmavoice-cbr-mono-11k-10-noise.wma"),
    ];

    public static TheoryData<ushort, ushort> Wrong()
    {
        var data = new TheoryData<ushort, ushort>();
        foreach ((ushort coding, _) in Codings)
        {
            foreach ((ushort tag, _) in Codings.Where(c => c.Tag != coding))
            {
                data.Add(coding, tag);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Wrong))]
    public void DataUnderAnotherCodingsTagGiveAWarning(ushort coding, ushort tag)
    {
        Report report = Analyze(coding, tag);

        Assert.Contains(report.Findings, f => f.Severity >= Severity.Warning);
        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
        if (coding == Voice && tag is Standard or Professional)
        {
            Finding finding = Assert.Single(report.Findings, f => f.Code == "wma.coding-mismatch");
            Assert.NotNull(finding.Path);
        }
    }

    [Theory]
    [InlineData(Standard)]
    [InlineData(Professional)]
    [InlineData(Lossless)]
    [InlineData(Voice)]
    public void DataUnderTheirOwnTagDoNot(ushort coding) =>
        Assert.DoesNotContain(Analyze(coding, coding).Findings, f => f.Code == "wma.coding-mismatch");

    // Voice data cut inside their first packets, under the Professional or Lossless tag: too short for the count of samples to say, so the 46 bytes of codec data do.
    [Theory]
    [InlineData(Professional)]
    [InlineData(Lossless)]
    public void ShortVoiceDataUnderAnEighteenByteCodingsTagGiveAWarning(ushort tag)
    {
        byte[] data = Swapped(Voice, tag);
        Report report = Analyzer.CreateDefault().Analyze("cut.wma", new MemoryStream(data[..5200]));

        Assert.Contains(report.Findings, f => f.Code == "wma.codec-data-size" && f.Severity == Severity.Warning);
    }

    // A right stream whose length the container does not state and whose byte rate is wrong: the byte rate alone says nothing.
    [Fact]
    public void AWrongByteRateAloneIsNoFinding()
    {
        byte[] data = Swapped(Professional, Professional);
        int stream = data.AsSpan().IndexOf(Convert.FromHexString("9107DCB7B7A9CF118EE600C00C205365"));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(stream + 86), 1600);
        int file = data.AsSpan().IndexOf(Convert.FromHexString("A1DCAB8C47A9CF118EE400C00C205365"));
        data.AsSpan(file + 64, 8).Clear();

        Report report = Analyzer.CreateDefault().Analyze("rate.wma", new MemoryStream(data));

        Assert.DoesNotContain(report.Findings, f => f.Code == "wma.coding-mismatch");
    }

    // The fixture of the coding with the format tag of the Stream Properties Object's WAVEFORMATEX replaced.
    private static Report Analyze(ushort coding, ushort tag) => Analyzer.CreateDefault().Analyze("swapped.wma", new MemoryStream(Swapped(coding, tag)));

    private static byte[] Swapped(ushort coding, ushort tag)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "asf", Codings.Single(c => c.Tag == coding).Fixture));
        int stream = data.AsSpan().IndexOf(Convert.FromHexString("9107DCB7B7A9CF118EE600C00C205365"));
        Assert.Equal(coding, BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(stream + 78)));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(stream + 78), tag);
        return data;
    }
}
