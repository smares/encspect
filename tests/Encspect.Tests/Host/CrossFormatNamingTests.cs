using System.Text;
using System.Text.RegularExpressions;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Host;

// One concept has one name in every format: the codec of a coding, the arrangement of channels, the software behind a Lavc or Lavf text, a DRM
// system ID, a protection scheme, and a unit that reads in the singular for one. Checked over the streams and trees of every fixture.
public partial class CrossFormatNamingTests
{
    // The names a codec is written with that are not the project's: a container's own word for a coding another container or a codec parser names.
    private static readonly string[] RetiredCodecNames =
    [
        "ALAC", "MPEG-1 Audio", "encrypted audio", "encrypted video", "DTS lossless", "linear PCM", "IEEE float",
    ];

    // Codec names that do not start with a capital letter or a digit in their own spelling.
    private static readonly string[] LowercaseStarts = ["mp3HD"];

    // "xHE-AAC" is a registered trademark of Fraunhofer: the analyzer's strings, articles and comments call the format Extended HE-AAC, and write the mark only in Fraunhofer's
    // product names and in the sentence that says it is the same format.
    private static readonly string[] AllowedTrademarkUses =
        ["Fraunhofer FDK xHE-AAC encoder", "Fraunhofer's xHE-AAC encoder", "fdk-aac 3.0.0's xHE-AAC encoder", "also known as xHE-AAC, a registered trademark of Fraunhofer"];

    [GeneratedRegex(@"[^a-z0-9]")]
    private static partial Regex NotAlphanumeric();

    [GeneratedRegex(@"^\d/\d \((left|center|right)")]
    private static partial Regex ChannelModeWithSpeakers();

    [GeneratedRegex(@"^[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}$")]
    private static partial Regex Guid();

    [GeneratedRegex(@"[xX]HE[-_ ]?AAC")]
    private static partial Regex Trademark();

    [Fact]
    public void TheSourcesNameExtendedHeAacWithoutTheTrademark()
    {
        string sources = Path.GetFullPath(Path.Combine(Fixtures.FixtureDirectory, "..", "..", "src"));
        var problems = new List<string>();
        foreach (string path in Directory.EnumerateFiles(sources, "*", SearchOption.AllDirectories)
            .Where(p => Path.GetExtension(p) is ".cs" or ".md" or ".axaml" && !p.Split(Path.DirectorySeparatorChar).Any(part => part is "obj" or "bin")))
        {
            string text = AllowedTrademarkUses.Aggregate(File.ReadAllText(path), (left, use) => left.Replace(use, "", StringComparison.Ordinal));
            if (Trademark().IsMatch(text))
            {
                problems.Add(Path.GetRelativePath(sources, path));
            }
        }

        Assert.Empty(problems);
    }

    private static IEnumerable<(string Name, StreamInfo Stream)> AllStreams()
    {
        foreach (string name in DescriptionTests.FixtureNames())
        {
            Report report = Fixtures.AnalyzeMpeg(name);
            foreach (StreamInfo stream in report.Streams)
            {
                yield return (name, stream);
            }
        }
    }

    [Fact]
    public void TheFirstNodeOfEveryStreamIsOfKindStream()
    {
        var problems = new List<string>();
        foreach ((string name, StreamInfo stream) in AllStreams())
        {
            Node? first = stream.Nodes.Count == 0 ? null : stream.Nodes[0];
            if (first is not { Kind: NodeKind.Stream })
            {
                problems.Add($"{name}: stream \"{stream.Codec}\" starts at {(first is null ? "no node" : $"\"{first.Name}\" of kind {first.Kind}")}");
            }
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems.Take(20)));
    }

    [Fact]
    public void OneCodingHasOneCodecNameInEveryFixture()
    {
        var spellings = new Dictionary<string, SortedSet<string>>();
        var problems = new List<string>();
        foreach ((string name, StreamInfo stream) in AllStreams())
        {
            string codec = stream.Codec;
            string key = NotAlphanumeric().Replace(codec.ToLowerInvariant(), string.Empty);
            if (!spellings.TryGetValue(key, out SortedSet<string>? set))
            {
                spellings[key] = set = [];
            }

            if (set.Add(codec) && RetiredCodecNames.Contains(codec, StringComparer.Ordinal))
            {
                problems.Add($"{name}: \"{codec}\" is not the project's name for the coding");
            }

            if (codec.Length > 0 && !char.IsUpper(codec[0]) && !char.IsDigit(codec[0]) && !LowercaseStarts.Contains(codec, StringComparer.Ordinal))
            {
                problems.Add($"{name}: \"{codec}\" does not start with a capital letter");
            }
        }

        problems.AddRange(spellings.Where(s => s.Value.Count > 1).Select(s => $"one coding, several spellings: {string.Join(" | ", s.Value)}"));
        Assert.True(problems.Count == 0, string.Join("\n", problems.Distinct()));
    }

    // The form every MPEG audio name takes: the codec parser's "MPEG-1 Layer III"; a container that states only the layer drops the version
    // ("MPEG Layer III"), one that states only the version drops the layer ("MPEG-1 audio"). The multilingual channels of the multichannel extension are a coding of their own.
    [GeneratedRegex(@"^(MPEG(-(1|2|2\.5))? Layer (I|II|III|I and II|II or III)|MPEG-(1|2|4) audio|MPEG-2 multilingual Layer II)$")]
    private static partial Regex MpegAudioName();

    [Fact]
    public void MpegAudioHasOneFormOfNameInEveryFixture()
    {
        var bad = AllStreams().Select(x => x.Stream.Codec).Where(c => c.StartsWith("MPEG", StringComparison.Ordinal) && !MpegAudioName().IsMatch(c)).Distinct().ToList();
        Assert.True(bad.Count == 0, string.Join(" | ", bad));
    }

    [Fact]
    public void ContainersNameTheCodingsTheirCodecParsersDoNotReadInTheParsersForms()
    {
        // MP4: what the sample entry and the object type state.
        Assert.Equal("MPEG-1 audio", Encspect.Formats.Mp4.Mp4Parser.StreamCodecName("mp4a", 0x6B));
        Assert.Equal("MPEG-2 audio", Encspect.Formats.Mp4.Mp4Parser.StreamCodecName("mp4a", 0x69));
        Assert.Equal("MPEG-4 audio", Encspect.Formats.Mp4.Mp4Parser.StreamCodecName("mp4a", 0x40));
        Assert.Equal("AAC LC", Encspect.Formats.Mp4.Mp4Parser.StreamCodecName("mp4a", 0x67));
        Assert.Equal("Other", Encspect.Formats.Mp4.Mp4Parser.StreamCodecName("mp4a", 0x01));
        Assert.Equal("MPEG Layer III", Encspect.Formats.Mp4.Mp4Parser.StreamCodecName(".mp3", null));
        Assert.Equal("DTS-HD Master Audio", Encspect.Formats.Mp4.Mp4Parser.StreamCodecName("dtsl", null));
        Assert.Equal("DTS Express", Encspect.Formats.Mp4.Mp4Parser.StreamCodecName("dtse", null));
        Assert.Equal("Apple Lossless", Encspect.Formats.Mp4.Mp4Parser.StreamCodecName("alac", null));
        Assert.Equal("PCM", Encspect.Formats.Mp4.Mp4Parser.StreamCodecName("sowt", null));
        Assert.Equal("Encrypted audio", Encspect.Formats.Mp4.Mp4Parser.StreamCodecName("enca", null));

        // Matroska and ASF: the layer alone, and the other codings.
        Assert.Equal("MPEG Layer II", Encspect.Formats.Matroska.Codecs.NameOf("A_MPEG/L2"));
        Assert.Equal("MPEG Layer III", Encspect.Formats.Matroska.Codecs.NameOf("A_MPEG/L3"));
        Assert.Equal("DTS-HD Master Audio", Encspect.Formats.Matroska.Codecs.NameOf("A_DTS/LOSSLESS"));
        Assert.Equal("Apple Lossless", Encspect.Formats.Matroska.Codecs.NameOf("A_ALAC"));
        Assert.Equal("PCM", Encspect.Formats.Matroska.Codecs.NameOf("A_PCM/INT/BIG"));
        Assert.Equal("MPEG Layer III", Encspect.Formats.Asf.AsfParser.CodecNameOf(0x0055));
        Assert.Equal("MPEG Layer I and II", Encspect.Formats.Asf.AsfParser.CodecNameOf(0x0050));
        Assert.Equal("PCM (floating-point)", Encspect.Formats.Asf.AsfParser.CodecNameOf(0x0003));

        Assert.Equal("AC-3", Encspect.Formats.Asf.AsfParser.CodecNameOf(0x2000));
        Assert.Equal("Other", Encspect.Formats.Asf.AsfParser.CodecNameOf(0x7E57));
        Assert.Equal("AAC LC", Encspect.Formats.Matroska.Codecs.NameOf("A_AAC/MPEG4/LC"));
        Assert.Equal("HE-AAC", Encspect.Formats.Matroska.Codecs.NameOf("A_AAC/MPEG2/LC/SBR"));
        Assert.Equal("AAC Main", Encspect.Formats.Matroska.Codecs.NameOf("A_AAC/MPEG4/MAIN"));
    }

    // One coding, one name: a container's fallback name for a coding that a codec parser reads elsewhere is the name that parser gives it, with only what
    // the container states left out. The parsers' names are read from the fixtures' streams, so a fallback in another form fails.
    [Fact]
    public void AFallbackNameIsTheNameTheCodecParserGivesTheSameCoding()
    {
        string[] parsed = [.. AllStreams().Select(x => x.Stream.Codec).Distinct(StringComparer.Ordinal)];
        string WithoutVersion(string name) => System.Text.RegularExpressions.Regex.Replace(name, @"^MPEG-(1|2|2\.5) Layer", "MPEG Layer");

        // The layer the MPEG parser names, without the version it does not state.
        string[] layers = [.. parsed.Where(n => n.StartsWith("MPEG-", StringComparison.Ordinal) && n.Contains("Layer", StringComparison.Ordinal)).Select(WithoutVersion).Distinct(StringComparer.Ordinal)];
        foreach (string fallback in new[] { CodecNames.MpegAudioLayerI, CodecNames.MpegAudioLayerII, CodecNames.MpegAudioLayerIII })
        {
            Assert.Contains(fallback, layers);
        }

        // The other codings a parser reads.
        foreach (string fallback in new[] { CodecNames.DtsHdMasterAudio, "DTS Express", "AAC LC", "AAC Main", "AAC SSR", "AAC LTP", "HE-AAC", CodecNames.Pcm })
        {
            Assert.Contains(fallback, parsed);
        }

        // The MPEG names that state only the version carry the parser's version form.
        Assert.Contains(parsed, n => n.StartsWith("MPEG-1 ", StringComparison.Ordinal));
        Assert.Equal("MPEG-1 audio", CodecNames.Mpeg1Audio);
        Assert.Equal("MPEG-2 audio", CodecNames.Mpeg2Audio);
    }

    [Fact]
    public void TheArrangementsOfAc3AndDtsAreWrittenTheSameWay()
    {
        var modes = new SortedSet<string>(StringComparer.Ordinal);
        foreach ((string name, StreamInfo stream) in AllStreams())
        {
            if (stream.ChannelMode is { } mode)
            {
                Assert.False(ChannelModeWithSpeakers().IsMatch(mode), $"{name}: \"{mode}\" names its speakers; the channel layout does");
                modes.Add(mode);
            }
        }

        Assert.Contains("2/0", modes);
        Assert.Contains("3/2", modes);
    }

    [Fact]
    public void LibavcodecAndLibavformatTextsNameFfmpegInEveryFormat()
    {
        var problems = new List<string>();
        foreach ((string name, StreamInfo stream) in AllStreams())
        {
            foreach (string? person in new[] { stream.Encoder, stream.Writer })
            {
                if (person is not null && (person.StartsWith("Lavc", StringComparison.Ordinal) || person.StartsWith("Lavf", StringComparison.Ordinal)))
                {
                    problems.Add($"{name}: \"{person}\" is shown as the software's raw text");
                }
            }
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems.Distinct()));
    }

    [Fact]
    public void ProtectionSchemesAndSystemsAreWrittenTheSameWay()
    {
        var problems = new List<string>();
        foreach ((string name, StreamInfo stream) in AllStreams())
        {
            if (stream.Protection is not { } protection)
            {
                continue;
            }

            if (!char.IsUpper(protection.Scheme[0]) && !protection.Scheme.StartsWith("iTunes", StringComparison.Ordinal))
            {
                problems.Add($"{name}: the scheme \"{protection.Scheme}\" does not start with a capital letter");
            }

            foreach (string system in protection.Systems.Where(s => Guid().IsMatch(s)))
            {
                if (system != system.ToLowerInvariant())
                {
                    problems.Add($"{name}: the system ID {system} is not in lower case, as ProtectionSystems.Text writes it");
                }
            }
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems.Distinct()));
    }

    [Fact]
    public void AUnitInTheWholeReportReadsInTheSingularForOneAndNumbersHaveSeparators()
    {
        var problems = new List<string>();
        var plain = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (string name in DescriptionTests.FixtureNames())
        {
            Report report = Fixtures.AnalyzeMpeg(name);
            var text = new StringBuilder();
            using (var writer = new StringWriter(text))
            {
                ReportTextWriter.Write(report, writer, showOffsets: false, ReportFilter.All, explain: false);
            }

            // The whole report: every node at every level, frames and side information included, and the findings' messages.
            foreach (string line in text.ToString().Split('\n'))
            {
                foreach (string problem in SingularCheck.Problems(line))
                {
                    problems.Add($"{name}: \"{problem}\" in {line.Trim()}");
                }
            }

            // The separators are a rule of what the analyzer writes, not of the contents of tags: the text of the report without its tags, and the tags'
            // typed values.
            text.Clear();
            using (var writer = new StringWriter(text))
            {
                ReportTextWriter.Write(report, writer, showOffsets: false, new ReportFilter(ReportSections.Tags), explain: false);
            }

            foreach ((string key, string line) in SeparatorRulesTests.ProblemsInTextReport(report, text.ToString()).Concat(SeparatorRulesTests.ProblemsInTags(report)))
            {
                plain.TryAdd(key, $"{name}: {line}");
            }
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems.Distinct().Take(40)));
        Assert.True(plain.Count == 0, $"{plain.Count} keys\n{string.Join('\n', plain.Select(p => $"{p.Key} | {p.Value}"))}");
    }
}
