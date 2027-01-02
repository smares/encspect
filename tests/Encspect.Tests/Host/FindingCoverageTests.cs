using System.Text.RegularExpressions;

namespace Encspect.Tests.Host;

// Every finding code the ASF and Windows Media Audio parsers emit is asserted by a test or listed by a fixture's
// manifest: a code that no input is known to raise is a code nobody knows still works.
public partial class FindingCoverageTests
{
    // The lines of the memory test classes, which pass the codes they expect to MemoryTestBase.Bounded.
    private static string[] MemoryTestLines(string tests) =>
        [.. new[] { "Host/MemoryTests.cs", "Host/MusepackAndContainerMemoryTests.cs" }.SelectMany(name => File.ReadAllLines(Path.Combine(tests, name)))];

    [GeneratedRegex("\"((?:asf|wma)\\.[a-z0-9]+(?:-[a-z0-9]+)*)\"")]
    private static partial Regex Code();

    [GeneratedRegex("\\[\"((?:asf|wma)\\.[a-z0-9-]+)\"\\] =")]
    private static partial Regex Table();

    [GeneratedRegex("\"code\": \"((?:asf|wma)\\.[a-z0-9-]+)\"")]
    private static partial Regex ManifestCode();

    [GeneratedRegex(", \"((?:asf|wma)\\.[a-z0-9-]+)\"\\);")]
    private static partial Regex BoundedCode();

    [GeneratedRegex("\"(wavpack\\.[a-z0-9]+(?:-[a-z0-9]+)*)\"")]
    private static partial Regex WavPackCode();

    [GeneratedRegex("\\[\"(wavpack\\.[a-z0-9-]+)\"\\] =")]
    private static partial Regex WavPackTable();

    [GeneratedRegex("\"code\": \"(wavpack\\.[a-z0-9-]+)\"")]
    private static partial Regex WavPackManifestCode();

    // Every code the WavPack parser emits is raised by a fixture (also of versions 1 to 3) whose manifest or decode golden lists it, or by a
    // crafted file of WavPackFindingTests, which asserts the finding is present.
    [Fact]
    public void EveryWavPackCodeIsAsserted()
    {
        string root = Path.GetFullPath(Path.Combine(Fixtures.FixtureDirectory, "..", ".."));
        string[] sources = [.. Directory.EnumerateFiles(Path.Combine(root, "src", "Encspect.Formats.WavPack"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))];
        var emitted = sources.SelectMany(path => WavPackCode().Matches(File.ReadAllText(path)).Select(m => m.Groups[1].Value)).ToHashSet();
        Assert.True(emitted.Count > 25, $"Found only {emitted.Count} codes.");

        var asserted = WavPackTable().Matches(File.ReadAllText(Path.Combine(root, "tests", "Encspect.Tests", "Formats/WavPack/WavPackFindingTests.cs"))).Select(m => m.Groups[1].Value).ToHashSet();
        foreach (string path in Directory.EnumerateFiles(Path.Combine(root, "tests", "fixtures", "wavpack"), "*.expected.json")
            .Concat(Directory.EnumerateFiles(Path.Combine(root, "tests", "fixtures", "wavpack", "legacy"), "*.expected.json"))
            .Concat(Directory.EnumerateFiles(Path.Combine(root, "tests", "fixtures", "wavpack", "legacy"), "*.decode.json")))
        {
            foreach (Match m in WavPackManifestCode().Matches(File.ReadAllText(path)))
            {
                asserted.Add(m.Groups[1].Value);
            }
        }

        // MemoryTestBase.Bounded asserts the code it is given is present.
        foreach (string line in MemoryTestLines(Path.Combine(root, "tests", "Encspect.Tests")).Where(l => l.Contains("Bounded(\"", StringComparison.Ordinal) && !l.Contains("expectFinding: false", StringComparison.Ordinal)))
        {
            foreach (Match m in WavPackBoundedCode().Matches(line))
            {
                asserted.Add(m.Groups[1].Value);
            }
        }

        string[] missing = [.. emitted.Where(code => !asserted.Contains(code)).Order(StringComparer.Ordinal)];
        Assert.True(missing.Length == 0, $"No crafted file or manifest raises: {string.Join(", ", missing)}");
    }

    [GeneratedRegex("\"(monkeys-audio\\.[a-z0-9]+(?:-[a-z0-9]+)*)\"")]
    private static partial Regex MonkeysAudioCode();

    // Every code the Monkey's Audio parser and decoder emit is listed by a fixture's manifest or raised by a crafted file of MonkeysAudioFindingTests.
    [Fact]
    public void EveryMonkeysAudioCodeIsAsserted()
    {
        string root = Path.GetFullPath(Path.Combine(Fixtures.FixtureDirectory, "..", ".."));
        string[] sources = [.. Directory.EnumerateFiles(Path.Combine(root, "src", "Encspect.Formats.MonkeysAudio"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))];
        var emitted = sources.SelectMany(path => MonkeysAudioCode().Matches(File.ReadAllText(path)).Select(m => m.Groups[1].Value)).ToHashSet();
        Assert.True(emitted.Count > 25, $"Found only {emitted.Count} codes.");

        var asserted = MonkeysAudioCode().Matches(File.ReadAllText(Path.Combine(root, "tests", "Encspect.Tests", "Formats/MonkeysAudio/MonkeysAudioFindingTests.cs"))).Select(m => m.Groups[1].Value).ToHashSet();
        foreach (string path in Directory.EnumerateFiles(Path.Combine(root, "tests", "fixtures", "monkeys-audio"), "*.json"))
        {
            foreach (Match m in MonkeysAudioCode().Matches(File.ReadAllText(path)))
            {
                asserted.Add(m.Groups[1].Value);
            }
        }

        string[] missing = [.. emitted.Where(code => !asserted.Contains(code)).Order(StringComparer.Ordinal)];
        Assert.True(missing.Length == 0, $"No crafted file or manifest raises: {string.Join(", ", missing)}");
    }

    [GeneratedRegex("\"(truehd\\.[a-z0-9]+(?:-[a-z0-9]+)*)\"")]
    private static partial Regex TrueHdCode();

    // Every code the TrueHD parser and the decoder emit is listed by a fixture's manifest or decode golden, or raised by a crafted file of TrueHdFindingTests.
    [Fact]
    public void EveryTrueHdCodeIsAsserted()
    {
        string root = Path.GetFullPath(Path.Combine(Fixtures.FixtureDirectory, "..", ".."));
        string[] sources = [.. Directory.EnumerateFiles(Path.Combine(root, "src", "Encspect.Formats.TrueHd"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))];
        var emitted = sources.SelectMany(path => TrueHdCode().Matches(File.ReadAllText(path)).Select(m => m.Groups[1].Value)).ToHashSet();
        Assert.True(emitted.Count > 20, $"Found only {emitted.Count} codes.");

        var asserted = TrueHdCode().Matches(File.ReadAllText(Path.Combine(root, "tests", "Encspect.Tests", "Formats/TrueHd/TrueHdFindingTests.cs"))).Select(m => m.Groups[1].Value).ToHashSet();
        foreach (string path in Directory.EnumerateFiles(Path.Combine(root, "tests", "fixtures", "truehd"), "*.json"))
        {
            foreach (Match m in TrueHdCode().Matches(File.ReadAllText(path)))
            {
                asserted.Add(m.Groups[1].Value);
            }
        }

        string[] missing = [.. emitted.Where(code => !asserted.Contains(code)).Order(StringComparer.Ordinal)];
        Assert.True(missing.Length == 0, $"No crafted file, manifest or golden raises: {string.Join(", ", missing)}");
    }

    [GeneratedRegex("\"(matroska\\.[a-z0-9]+(?:-[a-z0-9]+)*)\"")]
    private static partial Regex MatroskaCode();

    [GeneratedRegex("\"(flac\\.[a-z0-9]+(?:-[a-z0-9]+)*)\"")]
    private static partial Regex FlacCode();

    // Every code the FLAC parsers and the decoder emit is listed by a fixture's manifest or decode golden, or raised by a crafted file of FlacFindingTests.
    [Fact]
    public void EveryFlacCodeIsAsserted()
    {
        string root = Path.GetFullPath(Path.Combine(Fixtures.FixtureDirectory, "..", ".."));
        string[] sources = [.. Directory.EnumerateFiles(Path.Combine(root, "src", "Encspect.Formats.Flac"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))];
        var emitted = sources.SelectMany(path => FlacCode().Matches(File.ReadAllText(path)).Select(m => m.Groups[1].Value)).ToHashSet();
        Assert.True(emitted.Count > 40, $"Found only {emitted.Count} codes.");

        var asserted = FlacCode().Matches(File.ReadAllText(Path.Combine(root, "tests", "Encspect.Tests", "Formats/Flac/FlacFindingTests.cs"))).Select(m => m.Groups[1].Value).ToHashSet();
        foreach (string path in Directory.EnumerateFiles(Path.Combine(root, "tests", "fixtures", "flac"), "*.json"))
        {
            foreach (Match m in FlacCode().Matches(File.ReadAllText(path)))
            {
                asserted.Add(m.Groups[1].Value);
            }
        }

        string[] missing = [.. emitted.Where(code => !asserted.Contains(code)).Order(StringComparer.Ordinal)];
        Assert.True(missing.Length == 0, $"No crafted file, manifest or golden raises: {string.Join(", ", missing)}");
    }

    [GeneratedRegex("\"(wav\\.[a-z0-9]+(?:-[a-z0-9]+)*)\"")]
    private static partial Regex WavCode();

    [GeneratedRegex("\"(aiff\\.[a-z0-9]+(?:-[a-z0-9]+)*)\"")]
    private static partial Regex AiffCode();

    // Every code the WAV and AIFF parsers emit is listed by a fixture's manifest or raised by a crafted file of the fixture tests.
    [Fact]
    public void EveryWavCodeIsAsserted() => CheckCodes("Encspect.Formats.Wav", "wav", WavCode(), "Formats/Wav/ChunkCraftedTests.cs");

    [Fact]
    public void EveryAiffCodeIsAsserted() => CheckCodes("Encspect.Formats.Aiff", "aiff", AiffCode(), "Formats/Wav/ChunkCraftedTests.cs");

    private static void CheckCodes(string project, string fixtures, Regex code, string crafted)
    {
        string root = Path.GetFullPath(Path.Combine(Fixtures.FixtureDirectory, "..", ".."));
        string[] sources = [.. Directory.EnumerateFiles(Path.Combine(root, "src", project), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))];
        var emitted = sources.SelectMany(path => code.Matches(File.ReadAllText(path)).Select(m => m.Groups[1].Value)).ToHashSet();
        Assert.True(emitted.Count > 20, $"Found only {emitted.Count} codes.");

        var asserted = code.Matches(File.ReadAllText(Path.Combine(root, "tests", "Encspect.Tests", crafted))).Select(m => m.Groups[1].Value).ToHashSet();
        foreach (string path in Directory.EnumerateFiles(Path.Combine(root, "tests", "fixtures", fixtures), "*.expected.json"))
        {
            foreach (Match m in code.Matches(File.ReadAllText(path)))
            {
                asserted.Add(m.Groups[1].Value);
            }
        }

        string[] missing = [.. emitted.Where(c => !asserted.Contains(c)).Order(StringComparer.Ordinal)];
        Assert.True(missing.Length == 0, $"No crafted file or manifest raises: {string.Join(", ", missing)}");
    }

    [GeneratedRegex("\"(alac\\.[a-z0-9]+(?:-[a-z0-9]+)*)\"")]
    private static partial Regex AlacCode();

    // Every code the ALAC parser emits is listed by a fixture's manifest or raised by a crafted file of AlacCodecParserTests or MemoryTests.
    [Fact]
    public void EveryAlacCodeIsAsserted()
    {
        string root = Path.GetFullPath(Path.Combine(Fixtures.FixtureDirectory, "..", ".."));
        string[] sources = [.. Directory.EnumerateFiles(Path.Combine(root, "src", "Encspect.Formats.Alac"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))];
        var emitted = sources.SelectMany(path => AlacCode().Matches(File.ReadAllText(path)).Select(m => m.Groups[1].Value)).ToHashSet();
        Assert.True(emitted.Count > 15, $"Found only {emitted.Count} codes.");

        var asserted = new HashSet<string>();
        foreach (string file in new[] { "Formats/Alac/AlacCodecParserTests.cs", "Host/MemoryTests.cs" })
        {
            asserted.UnionWith(AlacCode().Matches(File.ReadAllText(Path.Combine(root, "tests", "Encspect.Tests", file))).Select(m => m.Groups[1].Value));
        }

        foreach (string path in Directory.EnumerateFiles(Path.Combine(root, "tests", "fixtures", "alac"), "*.expected.json"))
        {
            asserted.UnionWith(AlacCode().Matches(File.ReadAllText(path)).Select(m => m.Groups[1].Value));
        }

        string[] missing = [.. emitted.Where(code => !asserted.Contains(code)).Order(StringComparer.Ordinal)];
        Assert.True(missing.Length == 0, $"No crafted file or manifest raises: {string.Join(", ", missing)}");
    }

    [GeneratedRegex("\"(tta\\.[a-z0-9]+(?:-[a-z0-9]+)*)\"")]
    private static partial Regex TtaCode();

    // Every code the TTA parsers emit is listed by a fixture's manifest or raised by a crafted file of TtaFindingTests, TtaCodecParserTests or TtaDecoderTests.
    [Fact]
    public void EveryTtaCodeIsAsserted()
    {
        string root = Path.GetFullPath(Path.Combine(Fixtures.FixtureDirectory, "..", ".."));
        string[] sources = [.. Directory.EnumerateFiles(Path.Combine(root, "src", "Encspect.Formats.Tta"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))];
        var emitted = sources.SelectMany(path => TtaCode().Matches(File.ReadAllText(path)).Select(m => m.Groups[1].Value)).ToHashSet();
        Assert.True(emitted.Count > 15, $"Found only {emitted.Count} codes.");

        var asserted = new HashSet<string>();
        foreach (string file in new[] { "Formats/Tta/TtaFindingTests.cs", "Formats/Tta/TtaCodecParserTests.cs", "Formats/Tta/TtaDecoderTests.cs" })
        {
            asserted.UnionWith(TtaCode().Matches(File.ReadAllText(Path.Combine(root, "tests", "Encspect.Tests", file))).Select(m => m.Groups[1].Value));
        }

        foreach (string path in Directory.EnumerateFiles(Path.Combine(root, "tests", "fixtures", "tta"), "*.expected.json"))
        {
            asserted.UnionWith(TtaCode().Matches(File.ReadAllText(path)).Select(m => m.Groups[1].Value));
        }

        string[] missing = [.. emitted.Where(code => !asserted.Contains(code)).Order(StringComparer.Ordinal)];
        Assert.True(missing.Length == 0, $"No crafted file or manifest raises: {string.Join(", ", missing)}");
    }

    [GeneratedRegex("\"(optimfrog\\.[a-z0-9]+(?:-[a-z0-9]+)*)\"")]
    private static partial Regex OptimFrogCode();

    // Every code the OptimFROG parsers emit is listed by a fixture's manifest or raised by a crafted file of OptimFrogFindingTests.
    [Fact]
    public void EveryOptimFrogCodeIsAsserted()
    {
        string root = Path.GetFullPath(Path.Combine(Fixtures.FixtureDirectory, "..", ".."));
        string[] sources = [.. Directory.EnumerateFiles(Path.Combine(root, "src", "Encspect.Formats.OptimFrog"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))];
        var emitted = sources.SelectMany(path => OptimFrogCode().Matches(File.ReadAllText(path)).Select(m => m.Groups[1].Value)).ToHashSet();
        Assert.True(emitted.Count > 15, $"Found only {emitted.Count} codes.");

        var asserted = new HashSet<string>();
        foreach (string file in new[] { "Formats/OptimFrog/OptimFrogFindingTests.cs" })
        {
            asserted.UnionWith(OptimFrogCode().Matches(File.ReadAllText(Path.Combine(root, "tests", "Encspect.Tests", file))).Select(m => m.Groups[1].Value));
        }

        foreach (string path in Directory.EnumerateFiles(Path.Combine(root, "tests", "fixtures", "optimfrog"), "*.expected.json"))
        {
            asserted.UnionWith(OptimFrogCode().Matches(File.ReadAllText(path)).Select(m => m.Groups[1].Value));
        }

        string[] missing = [.. emitted.Where(code => !asserted.Contains(code)).Order(StringComparer.Ordinal)];
        Assert.True(missing.Length == 0, $"No crafted file or manifest raises: {string.Join(", ", missing)}");
    }

    [GeneratedRegex("\"(tak\\.[a-z0-9]+(?:-[a-z0-9]+)*)\"")]
    private static partial Regex TakCode();

    // Every code the TAK parsers and decoder emit is listed by a fixture's manifest or raised by a crafted file of TakFindingTests, TakFrameTests or TakDecoderTests.
    [Fact]
    public void EveryTakCodeIsAsserted()
    {
        string root = Path.GetFullPath(Path.Combine(Fixtures.FixtureDirectory, "..", ".."));
        string[] sources = [.. Directory.EnumerateFiles(Path.Combine(root, "src", "Encspect.Formats.Tak"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))];
        var emitted = sources.SelectMany(path => TakCode().Matches(File.ReadAllText(path)).Select(m => m.Groups[1].Value)).ToHashSet();
        Assert.True(emitted.Count > 15, $"Found only {emitted.Count} codes.");

        var asserted = new HashSet<string>();
        foreach (string file in new[] { "Formats/Tak/TakFindingTests.cs", "Formats/Tak/TakFrameTests.cs", "Formats/Tak/TakDecoderTests.cs" })
        {
            asserted.UnionWith(TakCode().Matches(File.ReadAllText(Path.Combine(root, "tests", "Encspect.Tests", file))).Select(m => m.Groups[1].Value));
        }

        foreach (string path in Directory.EnumerateFiles(Path.Combine(root, "tests", "fixtures", "tak"), "*.expected.json"))
        {
            asserted.UnionWith(TakCode().Matches(File.ReadAllText(path)).Select(m => m.Groups[1].Value));
        }

        string[] missing = [.. emitted.Where(code => !asserted.Contains(code)).Order(StringComparer.Ordinal)];
        Assert.True(missing.Length == 0, $"No crafted file or manifest raises: {string.Join(", ", missing)}");
    }

    [GeneratedRegex("\\[\"(matroska\\.[a-z0-9-]+)\"\\] =")]
    private static partial Regex MatroskaTable();

    // Every code the Matroska parser emits is listed by a fixture's manifest or raised by a crafted file of MatroskaFindingTests.
    [Fact]
    public void EveryMatroskaCodeIsAsserted()
    {
        string root = Path.GetFullPath(Path.Combine(Fixtures.FixtureDirectory, "..", ".."));
        string[] sources = [.. Directory.EnumerateFiles(Path.Combine(root, "src", "Encspect.Formats.Matroska"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))];
        var emitted = sources.SelectMany(path => MatroskaCode().Matches(File.ReadAllText(path)).Select(m => m.Groups[1].Value)).ToHashSet();
        Assert.True(emitted.Count > 40, $"Found only {emitted.Count} codes.");

        var asserted = MatroskaTable().Matches(File.ReadAllText(Path.Combine(root, "tests", "Encspect.Tests", "Formats/Matroska/MatroskaFindingTests.cs"))).Select(m => m.Groups[1].Value).ToHashSet();
        foreach (string path in Directory.EnumerateFiles(Path.Combine(root, "tests", "fixtures", "matroska"), "*.expected.json"))
        {
            foreach (Match m in MatroskaCode().Matches(File.ReadAllText(path)))
            {
                asserted.Add(m.Groups[1].Value);
            }
        }

        string[] missing = [.. emitted.Where(code => !asserted.Contains(code)).Order(StringComparer.Ordinal)];
        Assert.True(missing.Length == 0, $"No crafted file or manifest raises: {string.Join(", ", missing)}");
    }

    [GeneratedRegex("\"(dts\\.[a-z0-9]+(?:-[a-z0-9]+)*)\"")]
    private static partial Regex DtsCode();

    // Every code the DTS parser emits is listed by a fixture's manifest, whose test compares the findings exactly.
    [Fact]
    public void EveryDtsCodeIsAsserted()
    {
        string root = Path.GetFullPath(Path.Combine(Fixtures.FixtureDirectory, "..", ".."));
        string[] sources = [.. Directory.EnumerateFiles(Path.Combine(root, "src", "Encspect.Formats.Dts"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))];
        var emitted = sources.SelectMany(path => DtsCode().Matches(File.ReadAllText(path)).Select(m => m.Groups[1].Value)).ToHashSet();
        Assert.True(emitted.Count > 30, $"Found only {emitted.Count} codes.");

        var asserted = new HashSet<string>();
        foreach (string path in Directory.EnumerateFiles(Path.Combine(root, "tests", "fixtures", "dts"), "*.expected.json", SearchOption.AllDirectories))
        {
            foreach (Match m in DtsCode().Matches(File.ReadAllText(path)))
            {
                asserted.Add(m.Groups[1].Value);
            }
        }

        // The codes only a decoding analysis raises, which no manifest's plain analysis lists.
        foreach (string file in new[] { "Formats/Dts/DtsLosslessDecoderTests.cs", "Formats/Dts/DtsDecoderFixtureTests.cs" })
        {
            foreach (Match m in DtsCode().Matches(File.ReadAllText(Path.Combine(root, "tests", "Encspect.Tests", file))))
            {
                asserted.Add(m.Groups[1].Value);
            }
        }

        string[] missing = [.. emitted.Where(code => !asserted.Contains(code)).Order(StringComparer.Ordinal)];
        Assert.True(missing.Length == 0, $"No fixture's manifest lists: {string.Join(", ", missing)}");
    }

    [GeneratedRegex("\"(dts-hd\\.[a-z0-9]+(?:-[a-z0-9]+)*)\"")]
    private static partial Regex DtsHdCode();

    // Every code the DTS-HD file parser emits is listed by a fixture's manifest, or asserted present by DtsHdTests (the codes a fixture cannot
    // reach: a second header or stream chunk, a first chunk that is not DTSHDHDR, which detection never takes, and no codec parser to route to).
    [Fact]
    public void EveryDtsHdCodeIsAsserted()
    {
        string root = Path.GetFullPath(Path.Combine(Fixtures.FixtureDirectory, "..", ".."));
        string[] sources = [.. Directory.EnumerateFiles(Path.Combine(root, "src", "Encspect.Formats.DtsHd"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))];
        var emitted = sources.SelectMany(path => DtsHdCode().Matches(File.ReadAllText(path)).Select(m => m.Groups[1].Value)).ToHashSet();
        Assert.True(emitted.Count > 10, $"Found only {emitted.Count} codes.");

        var asserted = new HashSet<string>();
        foreach (string path in Directory.EnumerateFiles(Path.Combine(root, "tests", "fixtures", "dts"), "*.expected.json", SearchOption.AllDirectories))
        {
            foreach (Match m in DtsHdCode().Matches(File.ReadAllText(path)))
            {
                asserted.Add(m.Groups[1].Value);
            }
        }

        foreach (Match m in DtsHdCode().Matches(File.ReadAllText(Path.Combine(root, "tests", "Encspect.Tests", "Formats/DtsHd/DtsHdTests.cs"))))
        {
            asserted.Add(m.Groups[1].Value);
        }

        string[] missing = [.. emitted.Where(code => !asserted.Contains(code)).Order(StringComparer.Ordinal)];
        Assert.True(missing.Length == 0, $"No fixture's manifest or DtsHdTests lists: {string.Join(", ", missing)}");
    }

    [GeneratedRegex(", \"(wavpack\\.[a-z0-9-]+)\"\\);")]
    private static partial Regex WavPackBoundedCode();

    [Fact]
    public void EveryCodeTheParsersEmitIsAsserted()
    {
        string root = Path.GetFullPath(Path.Combine(Fixtures.FixtureDirectory, "..", ".."));
        string[] sources = [.. new[] { "Encspect.Formats.Asf", "Encspect.Formats.Wma" }
            .SelectMany(project => Directory.EnumerateFiles(Path.Combine(root, "src", project), "*.cs", SearchOption.AllDirectories))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))];
        var emitted = sources.SelectMany(path => Code().Matches(File.ReadAllText(path)).Select(m => m.Groups[1].Value)).ToHashSet();
        Assert.True(emitted.Count > 90, $"Found only {emitted.Count} codes.");

        // A code counts where a test raises it on purpose: a key of the tables of AsfFindingTests and WmaFindingTests (one
        // input each, the finding asserted present), or a finding a fixture's manifest lists (compared exactly), or one
        // of the codes named below, whose own test asserts it. A test that only asserts a code is absent does not count.
        string tests = Path.Combine(root, "tests", "Encspect.Tests");
        string text = string.Concat(new[] { "Formats/Asf/AsfFindingTests.cs", "Formats/Wma/WmaFindingTests.cs" }.Select(name => File.ReadAllText(Path.Combine(tests, name))));
        var asserted = Table().Matches(text).Select(m => m.Groups[1].Value).ToHashSet();

        // MemoryTestBase.Bounded asserts the code it is given is present, except where told not to expect it.
        foreach (string line in MemoryTestLines(tests).Where(l => l.Contains("Bounded(\"", StringComparison.Ordinal) && !l.Contains("expectFinding: false", StringComparison.Ordinal)))
        {
            foreach (Match m in BoundedCode().Matches(line))
            {
                asserted.Add(m.Groups[1].Value);
            }
        }

        foreach (string path in Directory.EnumerateFiles(Path.Combine(root, "tests", "fixtures", "asf"), "*.expected.json"))
        {
            foreach (Match m in ManifestCode().Matches(File.ReadAllText(path)))
            {
                asserted.Add(m.Groups[1].Value);
            }
        }

        string[] missing = [.. emitted.Where(code => !asserted.Contains(code)).Order(StringComparer.Ordinal)];
        Assert.True(missing.Length == 0, $"No table of crafted inputs or manifest raises: {string.Join(", ", missing)}");
    }

    [GeneratedRegex("\"(correction\\.[a-z-]+)\"")]
    private static partial Regex CorrectionCode();

    // Every correction.* code the host emits is listed by a fixture's manifest or raised by a crafted input of CompanionTests, which asserts the finding present.
    [Fact]
    public void EveryCorrectionCodeIsAsserted()
    {
        string root = Path.GetFullPath(Path.Combine(Fixtures.FixtureDirectory, "..", ".."));
        string[] sources = [.. Directory.EnumerateFiles(Path.Combine(root, "src", "Encspect.Host"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))];
        var emitted = sources.SelectMany(path => CorrectionCode().Matches(File.ReadAllText(path)).Select(m => m.Groups[1].Value)).ToHashSet();
        Assert.True(emitted.Count >= 4, $"Found only {emitted.Count} codes.");

        var asserted = CorrectionCode().Matches(File.ReadAllText(Path.Combine(root, "tests", "Encspect.Tests", "Host", "CompanionTests.cs"))).Select(m => m.Groups[1].Value).ToHashSet();
        foreach (string path in Directory.EnumerateFiles(Path.Combine(root, "tests", "fixtures"), "*.expected.json", SearchOption.AllDirectories))
        {
            foreach (Match m in Regex.Matches(File.ReadAllText(path), "\"code\": \"(correction\\.[a-z-]+)\""))
            {
                asserted.Add(m.Groups[1].Value);
            }
        }

        string[] missing = [.. emitted.Where(code => !asserted.Contains(code)).Order(StringComparer.Ordinal)];
        Assert.True(missing.Length == 0, $"No crafted input of CompanionTests or manifest raises: {string.Join(", ", missing)}");
    }

    [GeneratedRegex("\"(measure\\.[a-z-]+)\"")]
    private static partial Regex MeasureCode();

    // Every measure.* code the host emits is raised by a crafted stream of MeasurementRouteTests, which asserts the finding present.
    [Fact]
    public void EveryMeasureCodeIsAsserted()
    {
        string root = Path.GetFullPath(Path.Combine(Fixtures.FixtureDirectory, "..", ".."));
        string[] sources = [.. Directory.EnumerateFiles(Path.Combine(root, "src", "Encspect.Host"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))];
        var emitted = sources.SelectMany(path => MeasureCode().Matches(File.ReadAllText(path)).Select(m => m.Groups[1].Value)).ToHashSet();
        Assert.True(emitted.Count >= 7, $"Found only {emitted.Count} codes.");

        string tests = File.ReadAllText(Path.Combine(root, "tests", "Encspect.Tests", "Measurement", "MeasurementRouteTests.cs"));
        string table = tests[tests.IndexOf("Codes() => new()", StringComparison.Ordinal)..tests.IndexOf("private static Report Raise", StringComparison.Ordinal)];
        var asserted = MeasureCode().Matches(table).Select(m => m.Groups[1].Value).ToHashSet();

        string[] missing = [.. emitted.Where(code => !asserted.Contains(code)).Order(StringComparer.Ordinal)];
        Assert.True(missing.Length == 0, $"No crafted stream of MeasurementRouteTests raises: {string.Join(", ", missing)}");
    }
}
