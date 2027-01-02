using Encspect.Core;
using Encspect.Gui.ViewModels;
using Encspect.Host;

namespace Encspect.Gui.Cache;

// The per-user cache of the summaries a folder view shows, so a folder seen before fills its rows
// without analyzing its files again. An entry is used only while the keys of CacheStore hold and it was made by this analyzer version with this
// report schema version. Only folder views read it: opening a file always analyzes it again. The value stored is the summary but its source,
// which is the path, then the summary's correction line and its coding class; what only a decoding gives is DecodedCache's.
public sealed class SummaryCache : CacheStore<FileSummary>
{
    public const int FormatVersion = 14;

    private static readonly byte[] Magic = "Encspect summary cache\n"u8.ToArray();

    // The analyzer version and the report schema version.
    private readonly string _version;

    public SummaryCache(string path, string analyzerVersion, int schemaVersion = ReportJsonWriter.SchemaVersion, int maxEntries = DefaultMaxEntries, TimeSpan? flushDelay = null, Func<long>? clock = null)
        : base(path, Magic, FormatVersion, maxEntries, flushDelay, clock)
    {
        ArgumentNullException.ThrowIfNull(analyzerVersion);
        _version = $"{schemaVersion} {analyzerVersion}";
    }

    // Where the operating system keeps a user's caches: %LOCALAPPDATA% on Windows, ~/Library/Caches
    // on macOS, $XDG_CACHE_HOME or ~/.cache elsewhere.
    public static string DefaultPath
    {
        get
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify);
            string root = OperatingSystem.IsWindows() ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify)
                : OperatingSystem.IsMacOS() ? Path.Combine(home, "Library", "Caches")
                : Environment.GetEnvironmentVariable("XDG_CACHE_HOME") is { Length: > 0 } xdg && Path.IsPathRooted(xdg) ? xdg
                : Path.Combine(home, ".cache");
            return Path.Combine(root, "Encspect", "summaries.bin");
        }
    }

    // The summary cached for the file, if its key still holds; null otherwise.
    public FileSummary? TryGet(string path, FileFingerprint fingerprint) => Find(path, fingerprint);

    // started: when the analysis began. The entry is not kept where a companion may have changed since.
    public void Put(string path, FileFingerprint fingerprint, FileSummary summary, DateTime? started = null)
    {
        ArgumentNullException.ThrowIfNull(summary);
        Add(path, fingerprint, summary, _version, summary.CompanionPaths, summary.CompanionLengths, started);
    }

    private protected override bool IsCurrent(string version) => version == _version;

    private protected override FileSummary WithCompanions(FileSummary value, IReadOnlyList<string> paths) => value with { CompanionPaths = paths };

    // Texts that many files repeat, such as codecs and encoders, are shared, and equal fields of their tags.
    private protected override Func<BinaryReader, string, string, FileSummary> ValueReader()
    {
        var shared = new Dictionary<string, string>(StringComparer.Ordinal);
        var sharedTags = new Dictionary<MergedTag, MergedTag>(new SameTag());
        return (reader, path, _) => ReadValue(reader, path, shared, sharedTags);
    }

    private static FileSummary ReadValue(BinaryReader reader, string path, Dictionary<string, string> shared, Dictionary<MergedTag, MergedTag> sharedTags)
    {
        var summary = new ReportSummary(
            path,
            ReadShared(reader, shared),
            reader.ReadInt32(),
            ReadShared(reader, shared),
            reader.ReadBoolean() ? reader.ReadDouble() : null,
            reader.ReadBoolean() ? reader.ReadInt64() : null,
            reader.ReadBoolean() ? reader.ReadDouble() : null,
            reader.ReadBoolean() ? reader.ReadInt32() : null,
            ReadShared(reader, shared),
            reader.ReadBoolean() ? ReadLayout(reader) : null,
            ReadShared(reader, shared),
            reader.ReadBoolean() ? ReadConfidence(reader) : null,
            ReadShared(reader, shared),
            reader.ReadBoolean() ? ReadConfidence(reader) : null,
            ReadTexts(reader, shared),
            reader.ReadInt32(),
            reader.ReadInt32(),
            reader.ReadInt32(),
            reader.ReadBoolean(),
            reader.ReadBoolean() ? reader.ReadInt32() : null);
        bool? isVbr = reader.ReadBoolean() ? reader.ReadBoolean() : null;
        string? problem = ReadText(reader);
        summary = ReadProtection(reader, summary, shared);
        string? correction = ReadText(reader);
        summary = summary with
        {
            CodingClass = reader.ReadBoolean() ? (CodingClass)reader.ReadInt32() : null,
            Length = reader.ReadBoolean() ? reader.ReadInt64() : null,
            BitsPerSample = reader.ReadBoolean() ? reader.ReadInt32() : null,
            CompressionRatio = reader.ReadBoolean() ? reader.ReadDouble() : null,
            LostSamples = reader.ReadInt64(),
            Processor = ReadShared(reader, shared),
            ProcessorConfidence = reader.ReadBoolean() ? ReadConfidence(reader) : null,
            LossyPart = ReadShared(reader, shared),
            LossyPartConfidence = reader.ReadBoolean() ? ReadConfidence(reader) : null,
            Correction = reader.ReadBoolean() ? (CorrectionStatus)reader.ReadInt32() : null,
            Extension = reader.ReadBoolean() ? (ExtensionStatus)reader.ReadInt32() : null,
            Stated = reader.ReadBoolean() ? ReadStated(reader, shared) : null,
            MergedTags = ReadMergedTags(reader, shared, sharedTags),
        };
        return new FileSummary(summary, isVbr, problem) { Correction = correction, CanDecodeAudio = reader.ReadBoolean() };
    }

    private protected override void WriteValue(BinaryWriter writer, FileSummary value)
    {
        ReportSummary summary = value.Summary;
        WriteText(writer, summary.Format);
        writer.Write(summary.Streams);
        WriteText(writer, summary.Codec);
        WriteOptional(writer, summary.Duration, writer.Write);
        WriteOptional(writer, summary.Samples, writer.Write);
        WriteOptional(writer, summary.AverageBitrate, writer.Write);
        WriteOptional(writer, summary.SampleRate, writer.Write);
        WriteText(writer, summary.ChannelMode);
        writer.Write(summary.ChannelLayout is not null);
        if (summary.ChannelLayout is { } layout)
        {
            writer.Write(layout.Count);
            foreach (Speaker speaker in layout)
            {
                writer.Write((byte)speaker);
            }
        }

        WriteText(writer, summary.Encoder);
        WriteOptional(writer, (int?)summary.EncoderConfidence, writer.Write);
        WriteText(writer, summary.Writer);
        WriteOptional(writer, (int?)summary.WriterConfidence, writer.Write);
        writer.Write(summary.Tags.Count);
        foreach (string tag in summary.Tags)
        {
            writer.Write(tag);
        }

        writer.Write(summary.Errors);
        writer.Write(summary.Warnings);
        writer.Write(summary.Infos);
        writer.Write(summary.HasObjectAudio);
        WriteOptional(writer, summary.JocObjectCount, writer.Write);
        WriteOptional(writer, value.IsVbr, writer.Write);
        WriteText(writer, value.Problem);
        WriteProtection(writer, summary);
        WriteText(writer, value.Correction);
        WriteOptional(writer, (int?)summary.CodingClass, writer.Write);
        WriteOptional(writer, summary.Length, writer.Write);
        WriteOptional(writer, summary.BitsPerSample, writer.Write);
        WriteOptional(writer, summary.CompressionRatio, writer.Write);
        writer.Write(summary.LostSamples);
        WriteText(writer, summary.Processor);
        WriteOptional(writer, (int?)summary.ProcessorConfidence, writer.Write);
        WriteText(writer, summary.LossyPart);
        WriteOptional(writer, (int?)summary.LossyPartConfidence, writer.Write);
        WriteOptional(writer, (int?)summary.Correction, writer.Write);
        WriteOptional(writer, (int?)summary.Extension, writer.Write);
        writer.Write(summary.Stated is not null);
        if (summary.Stated is { } stated)
        {
            WriteStated(writer, stated);
        }

        WriteMergedTags(writer, summary.MergedTags);
        writer.Write(value.CanDecodeAudio);
    }

    private static StatedSummary ReadStated(BinaryReader reader, Dictionary<string, string> shared) => new()
    {
        Count = reader.ReadInt32(),
        TrackGain = ReadNumber(reader),
        AlbumGain = ReadNumber(reader),
        GainReference = ReadShared(reader, shared),
        Peak = ReadNumber(reader),
        TruePeak = ReadNumber(reader),
        IntegratedLoudness = ReadNumber(reader),
        LoudnessRange = ReadNumber(reader),
        DialogueLevel = ReadNumber(reader),
    };

    private static void WriteStated(BinaryWriter writer, StatedSummary stated)
    {
        writer.Write(stated.Count);
        WriteOptional(writer, stated.TrackGain, writer.Write);
        WriteOptional(writer, stated.AlbumGain, writer.Write);
        WriteText(writer, stated.GainReference);
        WriteOptional(writer, stated.Peak, writer.Write);
        WriteOptional(writer, stated.TruePeak, writer.Write);
        WriteOptional(writer, stated.IntegratedLoudness, writer.Write);
        WriteOptional(writer, stated.LoudnessRange, writer.Write);
        WriteOptional(writer, stated.DialogueLevel, writer.Write);
    }

    // Values repeat across the files of an album (artist, album, year), so equal fields are one object. A value that is the one before it, as
    // an ID3v1 tag's mostly is beside an ID3v2 tag's, is stored as a mark.
    private static IReadOnlyList<MergedTag> ReadMergedTags(BinaryReader reader, Dictionary<string, string> shared, Dictionary<MergedTag, MergedTag> sharedTags)
    {
        int count = Bounded(reader.ReadByte(), Enum.GetValues<TagFieldKind>().Length);
        if (count == 0)
        {
            return [];
        }

        var tags = new MergedTag[count];
        for (int i = 0; i < count; i++)
        {
            var kind = (TagFieldKind)reader.ReadByte();
            bool differs = reader.ReadBoolean();
            var values = new TagValue[Bounded(reader.ReadByte(), 16)];
            for (int j = 0; j < values.Length; j++)
            {
                string carrier = Share(reader.ReadString(), shared);
                values[j] = new TagValue(carrier, j > 0 && reader.ReadBoolean() ? values[j - 1].Text : Share(reader.ReadString(), shared));
            }

            var tag = Enum.IsDefined(kind) && values.Length > 0 ? new MergedTag(kind, values, differs) : throw new InvalidDataException("Unknown tag field.");
            if (!sharedTags.TryGetValue(tag, out MergedTag? same))
            {
                sharedTags.Add(tag, same = tag);
            }

            tags[i] = same;
        }

        return tags;
    }

    private static void WriteMergedTags(BinaryWriter writer, IReadOnlyList<MergedTag> tags)
    {
        writer.Write((byte)tags.Count);
        foreach (MergedTag tag in tags)
        {
            writer.Write((byte)tag.Kind);
            writer.Write(tag.Differs);
            writer.Write((byte)tag.Values.Count);
            for (int j = 0; j < tag.Values.Count; j++)
            {
                writer.Write(tag.Values[j].Carrier);
                bool isRepeated = j > 0 && tag.Values[j].Text == tag.Values[j - 1].Text;
                if (j > 0)
                {
                    writer.Write(isRepeated);
                }

                if (!isRepeated)
                {
                    writer.Write(tag.Values[j].Text);
                }
            }
        }
    }

    // A list of texts, shared with the others of the same texts: most files have no companions, schemes or systems, and few different sets of tags.
    private static IReadOnlyList<string> ReadTexts(BinaryReader reader, Dictionary<string, string> shared)
    {
        int count = Bounded(reader.ReadInt32(), 1 << 10);
        if (count == 0)
        {
            return [];
        }

        var texts = new string[count];
        for (int i = 0; i < count; i++)
        {
            texts[i] = Share(reader.ReadString(), shared);
        }

        return texts;
    }

    private static Confidence ReadConfidence(BinaryReader reader)
    {
        var confidence = (Confidence)reader.ReadInt32();
        return Enum.IsDefined(confidence) ? confidence : throw new InvalidDataException("Unknown confidence.");
    }

    private static Speaker[] ReadLayout(BinaryReader reader)
    {
        var layout = new Speaker[Bounded(reader.ReadInt32(), 1 << 10)];
        for (int i = 0; i < layout.Length; i++)
        {
            var speaker = (Speaker)reader.ReadByte();
            layout[i] = Enum.IsDefined(speaker) ? speaker : throw new InvalidDataException("Unknown speaker.");
        }

        return layout;
    }

    // The protection figures of a summary: whether a stream is protected, then its schemes and systems.
    private static void WriteProtection(BinaryWriter writer, ReportSummary summary)
    {
        writer.Write(summary.IsProtected);
        writer.Write(summary.ProtectionSchemes.Count);
        foreach (string scheme in summary.ProtectionSchemes)
        {
            writer.Write(scheme);
        }

        writer.Write(summary.DrmSystems.Count);
        foreach (string system in summary.DrmSystems)
        {
            writer.Write(system);
        }
    }

    private static ReportSummary ReadProtection(BinaryReader reader, ReportSummary summary, Dictionary<string, string> shared)
    {
        bool isProtected = reader.ReadBoolean();
        IReadOnlyList<string> schemes = ReadTexts(reader, shared);
        IReadOnlyList<string> systems = ReadTexts(reader, shared);
        return summary with { IsProtected = isProtected, ProtectionSchemes = schemes, DrmSystems = systems };
    }

    // A record compares its list of values by reference.
    private sealed class SameTag : IEqualityComparer<MergedTag>
    {
        public bool Equals(MergedTag? x, MergedTag? y) =>
            ReferenceEquals(x, y) || (x is not null && y is not null && x.Kind == y.Kind && x.Differs == y.Differs && x.Values.SequenceEqual(y.Values));

        public int GetHashCode(MergedTag tag) => HashCode.Combine(tag.Kind, tag.Differs, tag.Values.Count, tag.Values[0]);
    }
}
