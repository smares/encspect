using System.Text.RegularExpressions;

namespace Encspect.Tests.Host;

// A number from 1,000 on written into a text a person reads has its comma there too (SeparatorRulesTests checks what the analyzer writes for the
// fixtures; a text no fixture reaches is checked here, in the source). Read is every string literal with a space in it on a line that is not a
// comment, in every file of src but those of descriptions and topics.
public partial class SourceNumberLiteralTests
{
    // Texts that hold a plain number, by a part of the literal, with the reason.
    private static readonly Dictionary<string, string> Exceptions = new(StringComparer.Ordinal)
    {
        ["full scale is 32768"] = "a description, which the rule does not cover",
        ["full scale (32768)"] = "a description, which the rule does not cover",
        ["year 9999"] = "a year",
        ["32767 (unspecified Macintosh language"] = "a code",
        ["ATSC A/103:2014"] = "a standard's year",
        ["Xiph.Org libVorbis I "] = "an encoder's version and its date",
        ["aoTuV"] = "an encoder's version and its date",
        ["Copyright (c) 2026"] = "a year",
        ["version 1000"] = "an APE tag version",
        ["neither 1000 nor 2000"] = "an APE tag version",
        ["version 2000"] = "an APE tag version",
        ["except 1000 to 4000"] = "the encoder's settings, named by their numbers",
        ["levels 1000 to 4000"] = "the encoder's settings, named by their numbers",
        ["none of 1000 to 5000"] = "the encoder's settings, named by their numbers",
        ["above 3890"] = "a file version",
        ["above 3920"] = "a file version",
    };

    [GeneratedRegex(@"""(?:[^""\\]|\\.)*""", RegexOptions.CultureInvariant)]
    private static partial Regex Literal();

    [GeneratedRegex(@"\{[^{}]*(\}|$)", RegexOptions.CultureInvariant)]
    private static partial Regex Hole();

    [Fact]
    public void NumbersWrittenIntoATextHaveSeparators()
    {
        string source = Path.Combine(Fixtures.FindRepositoryRoot(), "src");
        var problems = new List<string>();
        foreach (string path in Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(source, path).Replace('\\', '/');
            if (relative.Contains("/bin/", StringComparison.Ordinal) || relative.Contains("/obj/", StringComparison.Ordinal)
                || relative.Contains("/Topics", StringComparison.Ordinal) || Path.GetFileName(path).Contains("Explain", StringComparison.Ordinal))
            {
                continue;
            }

            int number = 0;
            foreach (string line in File.ReadLines(path))
            {
                number++;
                if (line.TrimStart().StartsWith("//", StringComparison.Ordinal))
                {
                    continue;
                }

                foreach (Match literal in Literal().Matches(line))
                {
                    string text = Hole().Replace(literal.Value[1..^1], "_");
                    if (text.Contains(' ', StringComparison.Ordinal) && SeparatorRulesTests.PlainRun().IsMatch(SeparatorRulesTests.PlainForms().Replace(text, "_"))
                        && !Exceptions.Keys.Any(k => text.Contains(k, StringComparison.Ordinal)))
                    {
                        problems.Add($"{relative}:{number}: {text}");
                    }
                }
            }
        }

        Assert.True(problems.Count == 0, $"{problems.Count} texts\n{string.Join('\n', problems)}");
    }
}
