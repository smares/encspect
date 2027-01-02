using System.Text.Json;
using System.Text.RegularExpressions;
using Encspect.Core;

namespace Encspect.Tests.Host;

// The rule of docs/development.md on thousands separators: a number from 1,000 on has a comma in every finding, reason, name and value. Checked over every
// golden (report, decode and measure) here, and over the rendered text report of every fixture, typed values included, by CrossFormatNamingTests
// (ProblemsInTextReport), and the typed values of every tag (ProblemsInTags). JSON's own numbers, offsets in hexadecimal and the contents a tag holds
// (its text values, and the numbers listed in TagContents) are not text here; in a golden a tag's numbers are JSON's own, so it is skipped whole. what else stays plain is taken out below by
// its form, or listed with the reason.
public partial class SeparatorRulesTests
{
    // Forms whose digits are not a count.
    [GeneratedRegex(
        @"\b[0-9A-Fa-f]{8}(-[0-9A-Fa-f]{2,12}){2,4}\b" // a GUID
        + @"|\b(ISO/IEC|IEC|ISO|ITU-R|ITU-T|RFC|EBU Tech|Tech|SMPTE|AES|ETSI TS|TS|ATSC|EIA|CEA|issue) ?(BS\.|R\.?)?[0-9]{3,}(-\d+)*(-Y)?(:\d{4})?|\bA/52(:\d{4})?" // a standard or an issue
        + @"|\b\d{5}-\d\b|/Cor \d:\d{4}" // a part of a standard, a corrigendum
        + @"|\b[0-9A-F]*[A-F][0-9A-F]*\b" // hexadecimal digits
        + @"|\b0[01]{3,}\b" // bits, which no count begins with a 0
        + @"|\bfill bytes [01]{8}\b" // bits
        + @"|\bdescription \d+" // the index of a sample description
        + @"|\bsamples? in group \d+" // the index of a sample group's description
        + @"|\bcompression level \d{4}\b" // a setting, named by its number
        + @"|\b1000 \(fast\) to 5000 \(insane\)" // the settings' range
        + @"|\b\d{4}-\d\d-\d\d|\b\d\d/\d\d/\d{4}|\b(\d{1,2} )?(January|February|March|April|May|June|July|August|September|October|November|December) \d{4}\b|\b[A-Z][a-z]{2} +\d{1,2} \d{4}" // dates
        + @"|\b2726318400 \(version 1 of AIFF-C\)" // the time stamp that names AIFF-C's version
        + @"|-?\b\d+(, -?\d+)+\b", // a list of values, where a comma would join them
        RegexOptions.CultureInvariant)]
    internal static partial Regex PlainForms();

    // Four or more digits in a row that are not part of a word, a version, a grouped number or a decimal fraction.
    [GeneratedRegex(@"(?<![\w.#-])(?<!\d,)\d{4,}(?!\w)", RegexOptions.CultureInvariant)]
    internal static partial Regex PlainRun();

    // Findings whose text holds a plain number, with the reason.
    private static readonly Dictionary<string, string> Findings = new(StringComparer.Ordinal)
    {
        ["aiff.format-version-unknown"] = "a version number",
        ["monkeys-audio.frame-checksum-mismatch"] = "checksums",
        ["ogg.codec-unknown"] = "the packet's first bytes in hexadecimal",
        ["tag.rejected"] = "a version number",
    };

    // Values, by the node's name, that hold a plain number, with the reason: text values and typed ones that stay plain.
    private static readonly Dictionary<string, string> Values = new(StringComparer.Ordinal)
    {
        ["Channel 0"] = "bits",
        ["Channel 1"] = "bits",
        ["Channel Reordering"] = "bits",
        ["Check"] = "mp3HD's check value",
        ["Code Page"] = "a code",
        ["Coupling Band Structure"] = "bits",
        ["Phase Flags"] = "bits",
        ["Spectral Extension Band Structure"] = "bits",
        ["Coding History"] = "text the file holds",
        ["Coefficients"] = "a list of values, which may hold one",
        ["Compression Level"] = "the encoder's setting",
        ["Copyright Chunk"] = "text the file holds",
        ["Creation Date Chunk"] = "text the file holds",
        ["Creation Time"] = "seconds since 1904 and their date",
        ["CueClusterPosition"] = "a byte position",
        ["CueRelativePosition"] = "a byte position",
        ["Delta Value"] = "a codebook's coded value",
        ["Description 1"] = "a code",
        ["Encoder"] = "a version and its date",
        ["Error"] = "a value of the decoder's state the block codes",
        ["Evidence"] = "a quoted vendor string",
        ["Format Version Chunk"] = "a version number",
        ["Frame Offset"] = "a byte offset",
        ["Frame Rate Denominator"] = "a term of a ratio as the syntax states it",
        ["Frame Rate Numerator"] = "a term of a ratio as the syntax states it",
        ["Frame Sizes"] = "a list of sizes, which may hold one",
        ["Group Description Index"] = "an index into a table",
        ["Huffman Offset"] = "a coded value",
        ["Index Entry"] = "a byte offset",
        ["Label"] = "a code",
        ["Last Frame Bit Offset"] = "a bit offset",
        ["Last Frame Position"] = "a byte offset",
        ["Left Error"] = "a value of the decoder's state the block codes",
        ["Left Shaping Accumulator"] = "a value of the decoder's state the block codes",
        ["Left Shaping Delta"] = "a value of the decoder's state the block codes",
        ["Left Slow Level"] = "a value of the decoder's state the block codes",
        ["Left Weight"] = "a decoding weight the block codes",
        ["Length Code"] = "a code",
        ["Media Catalog Number"] = "an ID",
        ["Media Object Number"] = "an ID",
        ["Median 1"] = "a value of the decoder's state the block codes",
        ["Median 2"] = "a value of the decoder's state the block codes",
        ["Median 3"] = "a value of the decoder's state the block codes",
        ["Mid Slow Level"] = "a value of the decoder's state the block codes",
        ["Mid Weight"] = "a decoding weight the block codes",
        ["Modification Time"] = "seconds since 1904 and their date",
        ["Offset"] = "a byte offset",
        ["Offset Into Media Object"] = "a byte offset",
        ["Quality"] = "the quality code the header states",
        ["Right Error"] = "a value of the decoder's state the block codes",
        ["Right Shaping Accumulator"] = "a value of the decoder's state the block codes",
        ["Right Shaping Delta"] = "a value of the decoder's state the block codes",
        ["Right Slow Level"] = "a value of the decoder's state the block codes",
        ["Right Weight"] = "a decoding weight the block codes",
        ["Sample Description Index"] = "an index into a table",
        ["Scheme URI"] = "a URI the file holds, which may name a year",
        ["Scheme Version"] = "a version number",
        ["SeekPosition"] = "a byte position",
        ["Sequence"] = "a sequence number",
        ["Shaping Accumulator"] = "a value of the decoder's state the block codes",
        ["Shaping Delta"] = "a value of the decoder's state the block codes",
        ["Side Bitrate Accumulator"] = "a value of the decoder's state the block codes",
        ["Side Slow Level"] = "a value of the decoder's state the block codes",
        ["Side Weight"] = "a decoding weight the block codes",
        ["Slow Level"] = "a value of the decoder's state the block codes",
        ["Stream ID"] = "an ID",
        ["Stream Offset"] = "a byte offset",
        ["Text"] = "text the file holds",
        ["Timestamp"] = "a version stamp",
        ["Track Number"] = "an ID",
        ["Unused"] = "bits the format leaves unused",
        ["Version"] = "a version number",
        ["Weight"] = "a decoding weight the block codes",
        ["Writer"] = "a version or a date the writer put",
        ["WritingApp"] = "a version the writer put",
    };

    // Numbers a tag holds as its contents, which stay as they are, by the node's name.
    private static readonly HashSet<string> TagContents = new(StringComparer.Ordinal)
    {
        "Counter", "Minimum Offset", "Peak Volume", "Peak Volume Right", "Peak Volume Left", "Peak Volume Right Back", "Peak Volume Left Back", "Peak Volume Center",
        "Peak Volume Bass", "Relative Volume Change, Right", "Relative Volume Change, Left", "Relative Volume Change, Right Back", "Relative Volume Change, Left Back",
        "Relative Volume Change, Center", "Relative Volume Change, Bass", "Average Perceived Power Coefficient, Left", "Average Perceived Power Coefficient, Right",
        "Maximum Perceived Power Coefficient, Left", "Maximum Perceived Power Coefficient, Right", "Peak Amplitude, Left", "Peak Amplitude, Right", "Catalog ID",
        "Playlist ID", "Storefront ID", "Value", "data", "xu16", "xu32", "xu64", "WM/WMADRCAverageReference", "WM/WMADRCAverageTarget", "WM/WMADRCPeakReference",
        "WM/WMADRCPeakTarget",
    };

    // The typed values in a report's tags that are written without separators though they reach 1,000; a tag's text values are its contents.
    internal static IEnumerable<(string Key, string Line)> ProblemsInTags(Report report)
    {
        var nodes = new Stack<(Node Node, bool IsInTag)>();
        nodes.Push((report.Root, false));
        while (nodes.Count > 0)
        {
            (Node node, bool isInTag) = nodes.Pop();
            isInTag |= node.Kind == NodeKind.Tag;
            if (isInTag && node.Value is { Kind: NodeValueKind.Integer or NodeValueKind.Decimal } value && !TagContents.Contains(node.Name)
                && IsProblem(node.Name, value.ToString(), Values))
            {
                yield return (node.Name, $"{node.Name}: {value}");
            }

            foreach (Node child in node.Children)
            {
                nodes.Push((child, isInTag));
            }
        }
    }

    // The lines of a text report that holds no tags that hold a plain number, by the node's name (or the finding's code). The first line and the
    // headings of companion files are file names.
    internal static IEnumerable<(string Key, string Line)> ProblemsInTextReport(Report report, string text)
    {
        var series = report.Streams.SelectMany(s => s.Series).Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
        foreach (string line in text.Split('\n').Skip(1))
        {
            string trimmed = line.Trim();
            if (report.Companions.Any(c => trimmed.StartsWith(c.Report.Source, StringComparison.Ordinal)))
            {
                continue;
            }

            Match finding = FindingLine().Match(trimmed);
            int colon = trimmed.IndexOf(": ", StringComparison.Ordinal);
            string key = finding.Success ? finding.Groups[1].Value : colon < 0 ? trimmed : trimmed[..colon];
            string rest = finding.Success ? finding.Groups[2].Value : trimmed;
            Dictionary<string, string> exceptions = finding.Success ? Findings : Values;

            // A series is the list of its values.
            if (!series.Contains(key) && IsProblem(key, rest, exceptions))
            {
                yield return (key, trimmed);
            }
        }
    }

    [GeneratedRegex(@"^\[(?:Info|Warning|Error)\] ([a-z0-9.-]+): (.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex FindingLine();

    [Fact]
    public void NumbersInEveryGoldenHaveSeparators()
    {
        var problems = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (string path in new[] { "*.report.json", "*.decode.json", "*.measure.json" }.SelectMany(p => Directory.EnumerateFiles(Fixtures.FixtureDirectory, p, SearchOption.AllDirectories)))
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
            else if (property.Name == "reason" && property.Value.ValueKind == JsonValueKind.String)
            {
                Check("reason", property.Value.GetString()!, Values, problems);
            }
            else if (property.Name == "categories")
            {
                foreach (JsonElement category in property.Value.EnumerateArray())
                {
                    Check("category name", category.GetProperty("name").GetString()!, Values, problems);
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

        Check("name", node.GetProperty("name").GetString()!, Values, problems);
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
        if (IsProblem(key, text, exceptions))
        {
            problems.TryAdd(key, text);
        }
    }

    // "Channel 1 Subframes" lists a frame's subframe sizes, which may be one.
    private static bool IsProblem(string key, string text, Dictionary<string, string> exceptions) =>
        !exceptions.ContainsKey(key) && !key.EndsWith(" Subframes", StringComparison.Ordinal) && PlainRun().IsMatch(PlainForms().Replace(text, "_"));
}
