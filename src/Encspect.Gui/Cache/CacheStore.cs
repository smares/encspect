using System.Security.Cryptography;
using System.Text;

namespace Encspect.Gui.Cache;

// A per-user cache of one value a file, which SummaryCache and DecodedCache keep. An entry is used only while every part of its key still holds:
// the path, the file's fingerprint (size, last-write time, file ID, and a hash of its first and last 64 KiB), the fingerprint of each companion
// file the analysis looked for (its correction file; null where there was none, so one added later misses too), and what IsCurrent asks of the
// entry's version. The CLI keeps no cache.
//
// A store is one file of the format below, read whole when first needed. Writes are batched
// and made off the UI thread a moment after the last change. Each write merges the entries on disk
// with this process's changes, writes a temporary file and renames it over the store, so a reader
// never sees half a file and two GUI instances at once at worst lose one batch of the other's
// entries. A store that is corrupt, truncated or of another format version reads as empty and is
// replaced by the next write, except that a cache whose entries are not bound to a version (KeepsLaterStore) leaves one of a
// later format, which a later build wrote, as it is. Past MaxEntries, the least recently used entries are dropped. A hit
// only notes when the entry was used, in memory: that alone is no reason to rewrite the store, so
// it is written with the next new entry or by the final Flush.
//
// Format, little-endian as BinaryWriter writes it: the magic line, the format version, the
// versions in use, the number of entries, the entries (path, fingerprint, version index, when last
// used, the value, its companions), and a SHA-256 of all that.
public abstract class CacheStore<TValue> : IDisposable
    where TValue : class
{
    public const int DefaultMaxEntries = 150_000;

    // Coarse file systems keep times to two seconds.
    private static readonly TimeSpan TimestampGranularity = TimeSpan.FromSeconds(2);

    // A store larger than any the entry bound allows is no store of ours.
    private const long MaxFileLength = 512L * 1024 * 1024;

    // Each write rewrites the store, so one of many megabytes is written less often: never sooner than this many bytes of it a second.
    private const int WriteBytesPerSecond = 256 * 1024;

    private readonly byte[] _magic;
    private readonly int _formatVersion;
    private readonly object _lock = new();
    private readonly SemaphoreSlim _writing = new(1, 1);
    private readonly TimeSpan _flushDelay;
    private readonly Func<long> _clock;
    private Dictionary<string, Entry>? _entries;
    private Dictionary<string, Entry> _dirty = new(StringComparer.Ordinal);
    private Dictionary<string, long> _touched = new(StringComparer.Ordinal);
    private (long Length, long Ticks)? _seen;
    private CancellationTokenSource? _scheduledFlush;
    private bool _isDisposed;

    // Whether the store read last is of a later format version.
    private bool _isLater;

    private protected CacheStore(string path, byte[] magic, int formatVersion, int maxEntries, TimeSpan? flushDelay, Func<long>? clock)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxEntries);

        FilePath = Path.GetFullPath(path);
        _magic = magic;
        _formatVersion = formatVersion;
        MaxEntries = maxEntries;
        _flushDelay = flushDelay ?? TimeSpan.FromSeconds(2);
        _clock = clock ?? (() => DateTime.UtcNow.Ticks);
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

    // The value cached for the file, if its key still holds; null otherwise. A hit counts as a
    // use, which keeps the entry from being evicted.
    private protected TValue? Find(string path, FileFingerprint fingerprint)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(fingerprint);

        Entry? entry;
        lock (_lock)
        {
            if (!Loaded().TryGetValue(path, out entry)
                || !IsCurrent(entry.Version)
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
                return entry.Value;
            }

            entry = entry with { LastUsed = _clock() };
            _entries![path] = entry;
            _touched[path] = entry.LastUsed;
            return entry.Value;
        }
    }

    // started: when the analysis began. A companion that was written since then (within the file system's timestamp granularity), or whose presence or size
    // is not what the report saw (companionLengths, one a path, null where it was absent), may be newer than the value, so the entry is not kept.
    private protected void Add(string path, FileFingerprint fingerprint, TValue value, string version, IReadOnlyList<string> companionPaths, IReadOnlyList<long?> companionLengths, DateTime? started) =>
        Prepare(path, fingerprint, value, version, companionPaths, companionLengths, started)?.Invoke();

    // Add in two steps: this one reads the companion files, off the UI thread, and gives what puts the entry into the store, which reads
    // no file; null where the entry is not to be kept.
    private protected Action? Prepare(string path, FileFingerprint fingerprint, TValue value, string version, IReadOnlyList<string> companionPaths, IReadOnlyList<long?> companionLengths, DateTime? started)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(fingerprint);
        ArgumentNullException.ThrowIfNull(value);

        // Each companion the analysis looked for is fingerprinted as it is now, or recorded as absent.
        CompanionKey[] companions = [.. companionPaths.Select(p => new CompanionKey(p, FileFingerprint.Read(p)))];
        bool isKnown = companionLengths.Count == companions.Length;
        for (int i = 0; i < companions.Length; i++)
        {
            FileFingerprint? now = companions[i].Fingerprint;
            long? seen = isKnown ? companionLengths[i] : null;
            bool isDifferent = isKnown && ((seen is null) != (now is null) || (seen is { } length && now is { } file && file.Size != length));
            if (isDifferent || (started is { } begun && now is not null && now.LastWriteTicks > begun.Ticks - TimestampGranularity.Ticks))
            {
                return null;
            }
        }

        return () =>
        {
            lock (_lock)
            {
                var entry = new Entry(fingerprint, version, _clock(), value, companions);
                Loaded()[path] = entry;
                MarkDirty(path, entry);
            }
        };
    }

    // Whether an entry that a version wrote is still good for this process.
    private protected virtual bool IsCurrent(string version) => true;

    // Whether a store of a later format version is left as it is rather than replaced.
    private protected virtual bool KeepsLaterStore => false;

    // When the value was made, for a value that says so: of two instances' entries for a file, the one made last is kept, not the one used last.
    private protected virtual long? MadeAt(TValue value) => null;

    private long Age(Entry entry) => MadeAt(entry.Value) ?? entry.LastUsed;

    // A reader of the values of one read of the store, which may share what many entries repeat: it is given the entry's path and version.
    private protected abstract Func<BinaryReader, string, string, TValue> ValueReader();

    // The value read, with the paths of its companions where it holds them too.
    private protected virtual TValue WithCompanions(TValue value, IReadOnlyList<string> paths) => value;

    private protected abstract void WriteValue(BinaryWriter writer, TValue value);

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
                    if (!merged.TryGetValue(path, out Entry? other) || Age(other) <= Age(entry))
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
                _isLater = false;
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
        _isLater = false;
        byte[] bytes;
        try
        {
            using var stream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > MaxFileLength || stream.Length < _magic.Length + SHA256.HashSizeInBytes)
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
        if (!bytes.AsSpan(0, _magic.Length).SequenceEqual(_magic) || !SHA256.HashData(bytes.AsSpan(0, body)).AsSpan().SequenceEqual(bytes.AsSpan(body)))
        {
            return null;
        }

        try
        {
            using var reader = new BinaryReader(new MemoryStream(bytes, _magic.Length, body - _magic.Length), Encoding.UTF8);
            int format = reader.ReadInt32();
            _isLater = KeepsLaterStore && format > _formatVersion;
            if (format != _formatVersion)
            {
                return null;
            }

            string[] versions = new string[Bounded(reader.ReadInt32(), 1 << 16)];
            for (int i = 0; i < versions.Length; i++)
            {
                versions[i] = reader.ReadString();
            }

            int count = Bounded(reader.ReadInt32(), 1 << 24);
            Func<BinaryReader, string, string, TValue> readValue = ValueReader();
            var entries = new Dictionary<string, Entry>(count, StringComparer.Ordinal);
            for (int i = 0; i < count; i++)
            {
                string path = reader.ReadString();
                entries[path] = ReadEntry(reader, path, versions, readValue);
            }

            return entries;
        }
        catch (Exception ex) when (ex is EndOfStreamException or InvalidDataException or IOException or ArgumentException or FormatException or OverflowException)
        {
            return null;
        }
    }

    private Entry ReadEntry(BinaryReader reader, string path, string[] versions, Func<BinaryReader, string, string, TValue> readValue)
    {
        FileFingerprint fingerprint = ReadFingerprint(reader);
        string version = versions[Bounded(reader.ReadInt32(), versions.Length - 1)];
        long lastUsed = reader.ReadInt64();
        TValue value = readValue(reader, path, version);
        int companionCount = Bounded(reader.ReadInt32(), 1 << 10);
        CompanionKey[] companions = companionCount == 0 ? [] : new CompanionKey[companionCount];
        for (int i = 0; i < companions.Length; i++)
        {
            companions[i] = new CompanionKey(reader.ReadString(), reader.ReadBoolean() ? ReadFingerprint(reader) : null);
        }

        return new Entry(fingerprint, version, lastUsed, companions.Length == 0 ? value : WithCompanions(value, [.. companions.Select(c => c.Path)]), companions);
    }

    private bool Write(Dictionary<string, Entry> entries)
    {
        if (_isLater)
        {
            return true;
        }

        var body = new MemoryStream();
        using (var writer = new BinaryWriter(body, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(_magic);
            writer.Write(_formatVersion);
            List<string> versions = [.. entries.Values.Select(e => e.Version).Distinct()];
            writer.Write(versions.Count);
            foreach (string version in versions)
            {
                writer.Write(version);
            }

            writer.Write(entries.Count);
            foreach ((string path, Entry entry) in entries)
            {
                writer.Write(path);
                WriteEntry(writer, entry, versions.IndexOf(entry.Version));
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

    private void WriteEntry(BinaryWriter writer, Entry entry, int version)
    {
        WriteFingerprint(writer, entry.Fingerprint);
        writer.Write(version);
        writer.Write(entry.LastUsed);
        WriteValue(writer, entry.Value);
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

    private protected static int? ReadNumber(BinaryReader reader) => reader.ReadBoolean() ? reader.ReadInt32() : null;

    private protected static string? ReadText(BinaryReader reader) => reader.ReadBoolean() ? reader.ReadString() : null;

    private protected static string? ReadShared(BinaryReader reader, Dictionary<string, string> shared) => reader.ReadBoolean() ? Share(reader.ReadString(), shared) : null;

    private protected static string Share(string text, Dictionary<string, string> shared)
    {
        if (shared.TryGetValue(text, out string? same))
        {
            return same;
        }

        shared.Add(text, text);
        return text;
    }

    private protected static int Bounded(int value, int max) => value >= 0 && value <= max ? value : throw new InvalidDataException("Out of range.");

    private protected static FileFingerprint ReadFingerprint(BinaryReader reader)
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

    private protected static void WriteFingerprint(BinaryWriter writer, FileFingerprint fingerprint)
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

    private protected static void WriteText(BinaryWriter writer, string? text)
    {
        writer.Write(text is not null);
        if (text is not null)
        {
            writer.Write(text);
        }
    }

    private protected static void WriteOptional<T>(BinaryWriter writer, T? value, Action<T> write)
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

    private sealed record Entry(FileFingerprint Fingerprint, string Version, long LastUsed, TValue Value, IReadOnlyList<CompanionKey> Companions);
}
