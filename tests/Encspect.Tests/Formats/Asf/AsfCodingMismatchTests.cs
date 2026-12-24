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

    // The fixture of the coding with the format tag of the Stream Properties Object's WAVEFORMATEX replaced.
    private static Report Analyze(ushort coding, ushort tag)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "asf", Codings.Single(c => c.Tag == coding).Fixture));
        int stream = data.AsSpan().IndexOf(Convert.FromHexString("9107DCB7B7A9CF118EE600C00C205365"));
        Assert.Equal(coding, BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(stream + 78)));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(stream + 78), tag);
        return Analyzer.CreateDefault().Analyze("swapped.wma", new MemoryStream(data));
    }
}
