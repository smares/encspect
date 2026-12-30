using System.Text.Json;
using System.Text.RegularExpressions;

namespace Encspect.Tests.Host;

// The plan's "Thousands separators in text for people": a number from 1,000 on has a comma in every finding and every text value, over every golden
// report (a finding's text is the same in the text report and in JSON). JSON's own numbers, offsets in hexadecimal and tags' contents are not text
// here; what else stays plain is taken out below by its form, or listed with the reason.
public partial class SeparatorRulesTests
{
    // Forms whose digits are not a count.
    [GeneratedRegex(
        @"\b[0-9A-Fa-f]{8}(-[0-9A-Fa-f]{2,12}){2,4}\b" // a GUID
        + @"|\b(ISO/IEC|IEC|ISO|ITU-R|ITU-T|RFC|EBU Tech|Tech|SMPTE|AES|ETSI TS|TS|ATSC|EIA|CEA|issue) ?(BS\.|R\.?)?[0-9]{3,}(-\d+)*(-Y)?(:\d{4})?|\bA/52(:\d{4})?" // a standard or an issue
        + @"|\b\d{5}-\d\b|/Cor \d:\d{4}" // a part of a standard, a corrigendum
        + @"|\b[0-9A-F]*[A-F][0-9A-F]*\b" // hexadecimal digits
        + @"|\b[01]{4,}\b" // bits
        + @"|\b\d{4}-\d\d-\d\d|\b\d\d/\d\d/\d{4}|\b(\d{1,2} )?(January|February|March|April|May|June|July|August|September|October|November|December) \d{4}\b|\b[A-Z][a-z]{2} +\d{1,2} \d{4}" // dates
        + @"|\b2726318400 \(version 1 of AIFF-C\)" // the time stamp that names AIFF-C's version
        + @"|-?\b\d+(, -?\d+)+\b", // a list of values, where a comma would join them
        RegexOptions.CultureInvariant)]
    private static partial Regex PlainForms();

    // Four or more digits in a row that are not part of a word, a version, a grouped number or a decimal fraction.
    [GeneratedRegex(@"(?<![\w.#-])(?<!\d,)\d{4,}(?!\w)", RegexOptions.CultureInvariant)]
    private static partial Regex PlainRun();

    // Findings whose text holds a plain number, with the reason.
    private static readonly Dictionary<string, string> Findings = new(StringComparer.Ordinal)
    {
        ["aiff.format-version-unknown"] = "a version number",
        ["monkeys-audio.compression-level"] = "the encoder's settings are named by their numbers",
        ["ogg.codec-unknown"] = "the packet's first bytes in hexadecimal",
        ["tag.rejected"] = "a version number",
    };

    // Text values, by the node's name, that hold a plain number, with the reason.
    private static readonly Dictionary<string, string> Values = new(StringComparer.Ordinal)
    {
        ["Coding History"] = "text the file holds",
        ["Coefficients"] = "a list of values, which may hold one",
        ["Compression Level"] = "the encoder's setting",
        ["Copyright Chunk"] = "text the file holds",
        ["Creation Date Chunk"] = "text the file holds",
        ["Creation Time"] = "seconds since 1904 and their date",
        ["Date and Time"] = "a date",
        ["Description 1"] = "a code",
        ["Encoder"] = "a version and its date",
        ["Evidence"] = "a quoted vendor string",
        ["Format Version Chunk"] = "a version number",
        ["Frame Sizes"] = "a list of sizes, which may hold one",
        ["Index Entry"] = "a byte offset",
        ["Label"] = "a code",
        ["Modification Time"] = "seconds since 1904 and their date",
        ["Media Catalog Number"] = "an ID",
        ["Text"] = "text the file holds",
        ["Writer"] = "a version or a date the writer put",
        ["WritingApp"] = "a version the writer put",
    };

    [Fact]
    public void NumbersInEveryGoldenHaveSeparators()
    {
        var problems = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (string path in Directory.EnumerateFiles(Fixtures.FixtureDirectory, "*.report.json", SearchOption.AllDirectories))
        {
            using var golden = JsonDocument.Parse(File.ReadAllBytes(path), new JsonDocumentOptions { MaxDepth = 512 });
            Visit(golden.RootElement, problems);
        }

        Assert.True(problems.Count == 0, string.Join('\n', problems.Select(p => $"{p.Key}: {p.Value}")));
    }

    private static void Visit(JsonElement element, SortedDictionary<string, string> problems)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
            {
                Visit(item, problems);
            }

            return;
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (property.Name == "root")
            {
                Node(property.Value, problems);
            }
            else if (property.Name == "findings")
            {
                foreach (JsonElement finding in property.Value.EnumerateArray())
                {
                    Check(finding.GetProperty("code").GetString()!, finding.GetProperty("message").GetString()!, Findings, problems);
                }
            }
            else
            {
                Visit(property.Value, problems);
            }
        }
    }

    private static void Node(JsonElement node, SortedDictionary<string, string> problems)
    {
        if (node.TryGetProperty("kind", out JsonElement kind) && kind.GetString() == "Tag")
        {
            return;
        }

        if (node.TryGetProperty("value", out JsonElement value) && value.ValueKind == JsonValueKind.String)
        {
            Check(node.GetProperty("name").GetString()!, value.GetString()!, Values, problems);
        }

        if (node.TryGetProperty("children", out JsonElement children))
        {
            foreach (JsonElement child in children.EnumerateArray())
            {
                Node(child, problems);
            }
        }
    }

    private static void Check(string key, string text, Dictionary<string, string> exceptions, SortedDictionary<string, string> problems)
    {
        // "Channel 1 Subframes" lists a frame's subframe sizes, which may be one.
        if (!exceptions.ContainsKey(key) && !key.EndsWith(" Subframes", StringComparison.Ordinal) && PlainRun().IsMatch(PlainForms().Replace(text, "_")))
        {
            problems.TryAdd(key, text);
        }
    }
}
