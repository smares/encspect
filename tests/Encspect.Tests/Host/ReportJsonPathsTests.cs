using System.Diagnostics;
using System.Text.Json;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Host;

// The JSON's paths index the nodes left after --hide, and a damaged file's findings can point at many thousands of siblings.
public class ReportJsonPathsTests
{
    // Every other child is a frame, which the filter hides: each path counts the others before it. Counting them again for every finding took quadratic time, minutes at this
    // size; the bound is wide on purpose.
    [Fact]
    public void PathsOfManyFindingsUnderOneNodeTakeTimeInProportionToTheirNumber()
    {
        const int Count = 200_000;
        var root = new Node("File", 0, Count);
        var findings = new List<Finding>();
        for (int i = 0; i < Count; i++)
        {
            Node child = root.Add(new Node("Part", i, 1) { Kind = i % 2 == 0 ? NodeKind.Detail : NodeKind.Frame });
            findings.Add(new Finding(Severity.Warning, "test.part", "A part.", child) { Path = [i] });
        }

        using var output = new MemoryStream();
        var watch = Stopwatch.StartNew();
        ReportJsonWriter.WriteLines([new Report("parts.bin", root, findings)], output, new ReportFilter(ReportSections.Frames));
        watch.Stop();

        using JsonDocument json = JsonDocument.Parse(output.ToArray());
        JsonElement[] written = [.. json.RootElement.GetProperty("findings").EnumerateArray()];
        Assert.False(written[1].TryGetProperty("path", out _));
        Assert.Equal((Count / 2) - 1, Assert.Single(written[Count - 2].GetProperty("path").EnumerateArray()).GetInt32());
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"{Count} findings took {watch.Elapsed.TotalSeconds:F0} s");
    }
}
