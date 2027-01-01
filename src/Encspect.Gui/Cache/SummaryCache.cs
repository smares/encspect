using System.Security.Cryptography;
using System.Text;
using Encspect.Core;
using Encspect.Gui.ViewModels;
using Encspect.Host;

namespace Encspect.Gui.Cache;

// The per-user cache of the summaries a folder view shows, so a folder seen before fills its rows
// without analyzing its files again. An entry is used only while every part of its key still holds:
// the path, the file's fingerprint (size, last-write time, file ID, and a hash of its first and last
// 64 KiB), the fingerprint of each companion file the analysis looked for (its correction file; null where
// there was none, so one added later misses too), the analyzer version and the report schema version. Only folder views read it: opening
// a file always analyzes it again, and the CLI keeps no cache.
//
// The store is one file of the format below, read whole when first needed. Writes are batched
// and made off the UI thread a moment after the last change. Each write merges the entries on disk
// with this process's changes, writes a temporary file and renames it over the store, so a reader
// never sees half a file and two GUI instances at once at worst lose one batch of the other's
// entries. A store that is corrupt, truncated or of another format version reads as empty and is
// replaced by the next write. Past MaxEntries, the least recently used entries are dropped. A hit
// only notes when the entry was used, in memory: that alone is no reason to rewrite the store, so
// it is written with the next new entry or by the final Flush.
//
// Format, little-endian as BinaryWriter writes it: the magic line, the format version, the
// analyzer versions in use, the number of entries, the entries (path, fingerprint, analyzer version
// index, schema version, when last used, the summary but its source, which is the path, then the
// summary's correction line, its coding class and its companions), and a SHA-256 of all that.
public sealed class SummaryCache : IDisposable
{
    public const int FormatVersion = 12;

    // Coarse file systems keep times to two seconds.
    private static readonly TimeSpan TimestampGranularity = TimeSpan.FromSeconds(2);

    public const int DefaultMaxEntries = 150_000;

    // A store larger than any the entry bound allows is no store of ours.
    private const long MaxFileLength = 512L * 1024 * 1024;

    // Each write rewrites the store, so one of many megabytes is written less often: never sooner than this many bytes of it a second.
    private const int WriteBytesPerSecond = 256 * 1024;

    private static readonly byte[] Magic = "Encspect summary cache\n"u8.ToArray();

    private readonly object _lock = new();
    private readonly SemaphoreSlim _writing = new(1, 1);
    private readonly string _analyzerVersion;
    private readonly int _schemaVersion;
    private readonly TimeSpan _flushDelay;
    private readonly Func<long> _clock;
    private Dictionary<string, Entry>? _entries;
    private Dictionary<string, Entry> _dirty = new(StringComparer.Ordinal);
    private Dictionary<string, long> _touched = new(StringComparer.Ordinal);
    private (long Length, long Ticks)? _seen;
    private CancellationTokenSource? _scheduledFlush;
    private bool _isDisposed;

    public SummaryCache(string path, string analyzerVersion, int schemaVersion = ReportJsonWriter.SchemaVersion, int maxEntries = DefaultMaxEntries, TimeSpan? flushDelay = null, Func<long>? clock = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(analyzerVersion);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxEntries);

        FilePath = Path.GetFullPath(path);
        _analyzerVersion = analyzerVersion;
        _schemaVersion = schemaVersion;
        MaxEntries = maxEntries;
        _flushDelay = flushDelay ?? TimeSpan.FromSeconds(2);
        _clock = clock ?? (() => DateTime.UtcNow.Ticks);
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

    public string FilePath { get; }

    public int MaxEntries { get; }

    // Entries held in memory, written or not.
    public int Count
    {
        get
        {
            lock (_lock)
            {
                return Loaded().Count;
            }
        }
    }

    // The summary cached for the file, if its key still holds; null otherwise. A hit counts as a
    // use, which keeps the entry from being evicted.
    public FileSummary? TryGet(string path, FileFingerprint fingerprint)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(fingerprint);

        Entry? entry;
        lock (_lock)
        {
            if (!Loaded().TryGetValue(path, out entry)
                || entry.AnalyzerVersion != _analyzerVersion
                || entry.SchemaVersion != _schemaVersion
                || !entry.Fingerprint.Matches(fingerprint))
            {
                return null;
            }
        }

        // The companions are read outside the lock; one added, removed or changed since the analysis misses.
        foreach (CompanionKey companion in entry.Companions)
        {
            FileFingerprint? now = FileFingerprint.Read(companion.Path);
            if (now is null ? companion.Fingerprint is not null : companion.Fingerprint is null || !companion.Fingerprint.Matches(now))
            {
                return null;
            }
        }

        lock (_lock)
        {
            if (!Loaded().TryGetValue(path, out Entry? current) || !ReferenceEquals(current, entry))
            {
                return entry.Summary;
            }

            entry = entry with { LastUsed = _clock() };
            _entries![path] = entry;
            _touched[path] = entry.LastUsed;
            return entry.Summary;
        }
    }

    // started: when the analysis began. A companion that was written since then (within the file system's timestamp granularity), or whose presence or size
    // is not what the report saw, may be newer than the summary, so the entry is not kept: the file is analyzed again next time.
    public void Put(string path, FileFingerprint fingerprint, FileSummary summary, DateTime? started = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(fingerprint);
        ArgumentNullException.ThrowIfNull(summary);

        // Each companion the analysis looked for is fingerprinted as it is now, or recorded as absent.
        CompanionKey[] companions = [.. summary.CompanionPaths.Select(p => new CompanionKey(p, FileFingerprint.Read(p)))];
        bool isKnown = summary.CompanionLengths.Count == companions.Length;
        for (int i = 0; i < companions.Length; i++)
        {
            FileFingerprint? now = companions[i].Fingerprint;
            long? seen = isKnown ? summary.CompanionLengths[i] : null;
            bool isDifferent = isKnown && ((seen is null) != (now is null) || (seen is { } length && now is { } file && file.Size != length));
            if (isDifferent || (started is { } begun && now is not null && now.LastWriteTicks > begun.Ticks - TimestampGranularity.Ticks))
            {
                return;
            }
        }

        lock (_lock)
        {
            var entry = new Entry(fingerprint, _analyzerVersion, _schemaVersion, _clock(), summary, companions);
            Loaded()[path] = entry;
            MarkDirty(path, entry);
        }
    }

    // Writes the changes not written yet, also when entries were last used, merged with what is
    // on disk now.
    public void Flush() => Flush(isFinal: true);

    private void Flush(bool isFinal)
    {
        _writing.Wait();
        try
        {
            Dictionary<string, Entry> dirty;
            Dictionary<string, long> touched;
            lock (_lock)
            {
                _scheduledFlush?.Cancel();
                _scheduledFlush = null;
                if (_dirty.Count == 0 && (!isFinal || _touched.Count == 0))
                {
                    return;
                }

                dirty = _dirty;
                touched = _touched;
                _dirty = new(StringComparer.Ordinal);
                _touched = new(StringComparer.Ordinal);
            }

            Dictionary<string, Entry> merged;
            if (State() is { } state && state == _seen)
            {
                // Nobody wrote the store since this process read or wrote it, so memory holds it.
                lock (_lock)
                {
                    merged = new(_entries!, StringComparer.Ordinal);
                }
            }
            else
            {
                merged = Read() ?? new(StringComparer.Ordinal);
                foreach ((string path, Entry entry) in dirty)
                {
                    if (!merged.TryGetValue(path, out Entry? other) || other.LastUsed <= entry.LastUsed)
                    {
                        merged[path] = entry;
                    }
                }
            }

            Touch(merged, touched);
            Evict(merged);
            bool isWritten = Write(merged);
            lock (_lock)
            {
                // Changes made while the store was written stay in _dirty for the next write.
                foreach ((string path, Entry entry) in _dirty)
                {
                    merged[path] = entry;
                }

                Touch(merged, _touched);
                if (!isWritten)
                {
                    foreach ((string path, Entry entry) in dirty)
                    {
                        _dirty.TryAdd(path, entry);
                    }

                    foreach ((string path, long lastUsed) in touched)
                    {
                        _touched.TryAdd(path, lastUsed);
                    }
                }

                _entries = merged;
            }
        }
        finally
        {
            _writing.Release();
        }
    }

    // Forgets every entry, also those other instances wrote, and deletes the store.
    public void Clear()
    {
        _writing.Wait();
        try
        {
            lock (_lock)
            {
                _entries = new(StringComparer.Ordinal);
                _dirty.Clear();
                _touched.Clear();
                _seen = null;
            }

            try
            {
                File.Delete(FilePath);
                if (Directory.Exists(Path.GetDirectoryName(FilePath)))
                {
                    foreach (string temporary in Directory.EnumerateFiles(Path.GetDirectoryName(FilePath)!, Path.GetFileName(FilePath) + ".*.tmp"))
                    {
                        File.Delete(temporary);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
        finally
        {
            _writing.Release();
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
        }

        Flush();
    }

    private Dictionary<string, Entry> Loaded()
    {
        if (_entries is null)
        {
            _seen = State();
            _entries = Read() ?? new(StringComparer.Ordinal);
        }

        return _entries;
    }

    // How long a change waits before it is written, for a store of the size given: the least delay, or longer where the store is large.
    internal TimeSpan DelayFor(long storeBytes) => TimeSpan.FromTicks(Math.Max(_flushDelay.Ticks, TimeSpan.FromSeconds((double)storeBytes / WriteBytesPerSecond).Ticks));

    private void MarkDirty(string path, Entry entry)
    {
        _dirty[path] = entry;
        if (_scheduledFlush is not null || _isDisposed)
        {
            return;
        }

        var scheduled = new CancellationTokenSource();
        _scheduledFlush = scheduled;
        _ = Task.Delay(DelayFor(_seen?.Length ?? 0), scheduled.Token).ContinueWith(_ => Flush(isFinal: false), CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
    }

    private static void Touch(Dictionary<string, Entry> entries, Dictionary<string, long> touched)
    {
        foreach ((string path, long lastUsed) in touched)
        {
            if (entries.TryGetValue(path, out Entry? entry) && entry.LastUsed < lastUsed)
            {
                entries[path] = entry with { LastUsed = lastUsed };
            }
        }
    }

    private void Evict(Dictionary<string, Entry> entries)
    {
        if (entries.Count <= MaxEntries)
        {
            return;
        }

        foreach (string path in entries.OrderByDescending(e => e.Value.LastUsed).Skip(MaxEntries).Select(e => e.Key).ToList())
        {
            entries.Remove(path);
        }
    }

    private (long Length, long Ticks)? State()
    {
        try
        {
            var info = new FileInfo(FilePath);
            return info.Exists ? (info.Length, info.LastWriteTimeUtc.Ticks) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // The store's entries, or null when it is missing, unreadable or not a store of this format.
    private Dictionary<string, Entry>? Read()
    {
        byte[] bytes;
        try
        {
            using var stream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > MaxFileLength || stream.Length < Magic.Length + SHA256.HashSizeInBytes)
            {
                return null;
            }

            bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        int body = bytes.Length - SHA256.HashSizeInBytes;
        if (!bytes.AsSpan(0, Magic.Length).SequenceEqual(Magic) || !SHA256.HashData(bytes.AsSpan(0, body)).AsSpan().SequenceEqual(bytes.AsSpan(body)))
        {
            return null;
        }

        try
        {
            using var reader = new BinaryReader(new MemoryStream(bytes, Magic.Length, body - Magic.Length), Encoding.UTF8);
            if (reader.ReadInt32() != FormatVersion)
            {
                return null;
            }

            string[] versions = new string[Bounded(reader.ReadInt32(), 1 << 16)];
            for (int i = 0; i < versions.Length; i++)
            {
                versions[i] = reader.ReadString();
            }

            int count = Bounded(reader.ReadInt32(), 1 << 24);
            var shared = new Dictionary<string, string>(StringComparer.Ordinal);
            var sharedTags = new Dictionary<MergedTag, MergedTag>(new SameTag());
            var entries = new Dictionary<string, Entry>(count, StringComparer.Ordinal);
            for (int i = 0; i < count; i++)
            {
                string path = reader.ReadString();
                entries[path] = ReadEntry(reader, path, versions, shared, sharedTags);
            }

            return entries;
        }
        catch (Exception ex) when (ex is EndOfStreamException or InvalidDataException or IOException or ArgumentException or FormatException or OverflowException)
        {
            return null;
        }
    }

    // A summary's source is the path it is stored under, so it is not stored twice. Texts that many files repeat, such as codecs and encoders, are shared.
    private static Entry ReadEntry(BinaryReader reader, string path, string[] versions, Dictionary<string, string> shared, Dictionary<MergedTag, MergedTag> sharedTags)
    {
        FileFingerprint fingerprint = ReadFingerprint(reader);
        string version = versions[Bounded(reader.ReadInt32(), versions.Length - 1)];
        int schemaVersion = reader.ReadInt32();
        long lastUsed = reader.ReadInt64();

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
        int companionCount = Bounded(reader.ReadInt32(), 1 << 10);
        CompanionKey[] companions = companionCount == 0 ? [] : new CompanionKey[companionCount];
        for (int i = 0; i < companions.Length; i++)
        {
            companions[i] = new CompanionKey(reader.ReadString(), reader.ReadBoolean() ? ReadFingerprint(reader) : null);
        }

        var cached = new FileSummary(summary, isVbr, problem) { Correction = correction, CompanionPaths = companions.Length == 0 ? [] : [.. companions.Select(c => c.Path)] };
        return new Entry(fingerprint, version, schemaVersion, lastUsed, cached, companions);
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

    private static int? ReadNumber(BinaryReader reader) => reader.ReadBoolean() ? reader.ReadInt32() : null;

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

    private static FileFingerprint ReadFingerprint(BinaryReader reader)
    {
        long size = reader.ReadInt64();
        long ticks = reader.ReadInt64();
        FileId? id = reader.ReadBoolean() ? new FileId(reader.ReadUInt64(), reader.ReadUInt64()) : null;
        byte[] hash = reader.ReadBytes(FileFingerprint.HashLength);
        if (hash.Length != FileFingerprint.HashLength)
        {
            throw new EndOfStreamException();
        }

        return new FileFingerprint(size, ticks, id, hash);
    }

    private static void WriteFingerprint(BinaryWriter writer, FileFingerprint fingerprint)
    {
        writer.Write(fingerprint.Size);
        writer.Write(fingerprint.LastWriteTicks);
        writer.Write(fingerprint.Id is not null);
        if (fingerprint.Id is { } id)
        {
            writer.Write(id.Volume);
            writer.Write(id.File);
        }

        writer.Write(fingerprint.Hash);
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

    private static string? ReadText(BinaryReader reader) => reader.ReadBoolean() ? reader.ReadString() : null;

    private static string? ReadShared(BinaryReader reader, Dictionary<string, string> shared) => reader.ReadBoolean() ? Share(reader.ReadString(), shared) : null;

    private static string Share(string text, Dictionary<string, string> shared)
    {
        if (shared.TryGetValue(text, out string? same))
        {
            return same;
        }

        shared.Add(text, text);
        return text;
    }

    private static int Bounded(int value, int max) => value >= 0 && value <= max ? value : throw new InvalidDataException("Out of range.");

    private bool Write(Dictionary<string, Entry> entries)
    {
        var body = new MemoryStream();
        using (var writer = new BinaryWriter(body, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(Magic);
            writer.Write(FormatVersion);
            List<string> versions = [.. entries.Values.Select(e => e.AnalyzerVersion).Distinct()];
            writer.Write(versions.Count);
            foreach (string version in versions)
            {
                writer.Write(version);
            }

            writer.Write(entries.Count);
            foreach ((string path, Entry entry) in entries)
            {
                writer.Write(path);
                WriteEntry(writer, entry, versions.IndexOf(entry.AnalyzerVersion));
            }
        }

        byte[] hash = SHA256.HashData(body.GetBuffer().AsSpan(0, (int)body.Length));
        body.Write(hash);

        string temporary = $"{FilePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(body.GetBuffer().AsSpan(0, (int)body.Length));
            }

            // Windows refuses to replace a file another process has open without sharing delete;
            // the readers here share it, so a refusal is short-lived.
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    File.Move(temporary, FilePath, overwrite: true);
                    break;
                }
                catch (Exception ex) when (attempt < 4 && ex is IOException or UnauthorizedAccessException)
                {
                    Thread.Sleep(25 * (attempt + 1));
                }
            }

            _seen = State();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
            }

            return false;
        }
    }

    private static void WriteEntry(BinaryWriter writer, Entry entry, int version)
    {
        WriteFingerprint(writer, entry.Fingerprint);
        writer.Write(version);
        writer.Write(entry.SchemaVersion);
        writer.Write(entry.LastUsed);

        ReportSummary summary = entry.Summary.Summary;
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
        WriteOptional(writer, entry.Summary.IsVbr, writer.Write);
        WriteText(writer, entry.Summary.Problem);
        WriteProtection(writer, summary);
        WriteText(writer, entry.Summary.Correction);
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

        writer.Write(entry.Companions.Count);
        foreach (CompanionKey companion in entry.Companions)
        {
            writer.Write(companion.Path);
            writer.Write(companion.Fingerprint is not null);
            if (companion.Fingerprint is { } companionFingerprint)
            {
                WriteFingerprint(writer, companionFingerprint);
            }
        }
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

    private static void WriteText(BinaryWriter writer, string? text)
    {
        writer.Write(text is not null);
        if (text is not null)
        {
            writer.Write(text);
        }
    }

    private static void WriteOptional<T>(BinaryWriter writer, T? value, Action<T> write)
        where T : struct
    {
        writer.Write(value.HasValue);
        if (value is { } present)
        {
            write(present);
        }
    }

    // A companion file the analysis looked for: its path and its fingerprint, or null where it was absent.
    private sealed record CompanionKey(string Path, FileFingerprint? Fingerprint);

    // A record compares its list of values by reference.
    private sealed class SameTag : IEqualityComparer<MergedTag>
    {
        public bool Equals(MergedTag? x, MergedTag? y) =>
            ReferenceEquals(x, y) || (x is not null && y is not null && x.Kind == y.Kind && x.Differs == y.Differs && x.Values.SequenceEqual(y.Values));

        public int GetHashCode(MergedTag tag) => HashCode.Combine(tag.Kind, tag.Differs, tag.Values.Count, tag.Values[0]);
    }

    private sealed record Entry(FileFingerprint Fingerprint, string AnalyzerVersion, int SchemaVersion, long LastUsed, FileSummary Summary, IReadOnlyList<CompanionKey> Companions);
}
