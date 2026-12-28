using System.Text.RegularExpressions;
using Encspect.Core;

namespace Encspect.Tests.Core;

public class DecimalRoundingTests
{
    // Decimal ties whose doubles lie just below or above the tie.
    [Theory]
    [InlineData(0.0375, 3, 0.038)]
    [InlineData(0.15, 1, 0.2)]
    [InlineData(36.15, 1, 36.2)]
    public void ADecimalTieIsRoundedByTheRuleNamed(double value, int decimals, double expected)
    {
        Assert.Equal(expected, DecimalRounding.Round(value, decimals));
        Assert.Equal(expected, DecimalRounding.Round(value, decimals, MidpointRounding.AwayFromZero));
        Assert.Equal(-expected, DecimalRounding.Round(-value, decimals));
    }

    // Math.Round with a number of decimals rounds differently since .NET 11. The sources are read, so that the GUI is
    // covered too: every call of a Round with more than one argument takes a MidpointRounding as its second.
    [Fact]
    public void OnlyTheHelperRoundsToDecimals()
    {
        var calls = new Regex(@"\b(Math|MathF|double|float|Double|Single)\s*\.\s*Round\s*\(");
        string source = Path.Combine(Fixtures.FindRepositoryRoot(), "src");
        var found = new List<string>();
        foreach (string file in Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories).Where(f => Path.GetFileName(f) != "DecimalRounding.cs"))
        {
            string text = File.ReadAllText(file);
            foreach (Match call in calls.Matches(text))
            {
                if (SecondArgument(text, call.Index + call.Length) is { } second && !second.StartsWith("MidpointRounding.", StringComparison.Ordinal))
                {
                    found.Add($"{Path.GetRelativePath(source, file)}: {second}");
                }
            }
        }

        Assert.Empty(found);
    }

    // What follows the first comma outside brackets in the argument list that starts at start; null for one argument.
    private static string? SecondArgument(string text, int start)
    {
        int depth = 0;
        for (int i = start; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '(' or '[' or '{':
                    depth++;
                    break;
                case ')' or ']' or '}' when depth == 0:
                    return null;
                case ')' or ']' or '}':
                    depth--;
                    break;
                case ',' when depth == 0:
                    return text[(i + 1)..].TrimStart();
            }
        }

        return null;
    }
}
