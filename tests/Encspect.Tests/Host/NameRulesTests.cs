using System.Text.Json;
using System.Text.RegularExpressions;
using Encspect.Host;

namespace Encspect.Tests.Host;

// The rules of the plan's "The channel mode in one wording" for names of nodes, statistics and series, over every golden report: function words
// in lowercase unless first, and a yes/no name in one word. A golden holds what the report writes, so a new name meets the rules with its fixture.
// Tags are left out (their names are the tags' keys), and so are the entries of a tally (values, in sentence case).
public partial class NameRulesTests
{
    // Names that keep their spelling, with the reason.
    private static readonly Dictionary<string, string> Kept = new(StringComparer.Ordinal)
    {
        ["Is LastFrame"] = "takStream.pas names the flag so",
    };

    // "A" is left out: it is the letter of a name ("Extension Type A", "Downmix A Level").
    [GeneratedRegex(@"(?<=\s)(An|And|As|At|By|For|From|In|Of|On|Or|Per|The|To|With|Without)(?=\s|$)", RegexOptions.CultureInvariant)]
    private static partial Regex CapitalizedFunctionWord();

    [GeneratedRegex(@"^(Is|Has|Uses) ", RegexOptions.CultureInvariant)]
    private static partial Regex SpacedYesNo();

    [Fact]
    public void NamesInEveryGoldenFollowTheRules()
    {
        var problems = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string path in Directory.EnumerateFiles(Fixtures.FixtureDirectory, "*.report.json", SearchOption.AllDirectories))
        {
            using var golden = JsonDocument.Parse(File.ReadAllBytes(path), new JsonDocumentOptions { MaxDepth = 512 });
            Visit(golden.RootElement, problems);
        }

        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    [Fact]
    public void CsvColumnHeadersFollowTheRules()
    {
        using var writer = new StringWriter();
        ReportCsvWriter.Write([], writer);
        var problems = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string header in writer.ToString().Split("\r\n")[0].Split(','))
        {
            Check(header.Trim('"'), isYesNo: true, problems);
        }

        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    private static void Visit(JsonElement element, SortedSet<string> problems)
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

        if (element.TryGetProperty("root", out JsonElement root))
        {
            Node(root, statisticsDepth: null, problems);
        }

        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (property.Name is "series" or "categorySeries")
            {
                foreach (JsonElement series in property.Value.EnumerateArray())
                {
                    Check(series.GetProperty("name").GetString()!, isYesNo: false, problems);
                    if (series.TryGetProperty("categories", out JsonElement categories))
                    {
                        foreach (JsonElement category in categories.EnumerateArray())
                        {
                            Check(category.GetProperty("name").GetString()!, isYesNo: false, problems);
                        }
                    }
                }
            }
            else if (property.Name != "root")
            {
                Visit(property.Value, problems);
            }
        }
    }

    // statisticsDepth: how far below a statistics group the node is, or null outside one.
    private static void Node(JsonElement node, int? statisticsDepth, SortedSet<string> problems)
    {
        string? kind = node.TryGetProperty("kind", out JsonElement k) ? k.GetString() : null;
        if (kind == "Tag")
        {
            return;
        }

        if (statisticsDepth is null or 1)
        {
            bool isYesNo = node.TryGetProperty("value", out JsonElement value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False;
            Check(node.GetProperty("name").GetString()!, isYesNo, problems);
        }

        if (node.TryGetProperty("children", out JsonElement children))
        {
            int? below = kind == "Statistics" ? 1 : statisticsDepth + 1;
            foreach (JsonElement child in children.EnumerateArray())
            {
                Node(child, below, problems);
            }
        }
    }

    private static void Check(string name, bool isYesNo, SortedSet<string> problems)
    {
        if (!Kept.ContainsKey(name) && (CapitalizedFunctionWord().IsMatch(name) || (isYesNo && SpacedYesNo().IsMatch(name)) || name == "MD5 Signature"))
        {
            problems.Add(name);
        }
    }
}
