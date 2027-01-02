using Encspect.Host;

namespace Encspect.Gui.Cache;

// The per-user cache of what decoding a file gave (DecodedSummary), which took seconds a file to make. The key is CacheStore's without the
// analyzer version: the figures stay after an update and say which version made them, until the file is decoded again.
public sealed class DecodedCache : CacheStore<DecodedSummary>
{
    public const int FormatVersion = 1;

    private static readonly byte[] Magic = "Encspect decoded cache\n"u8.ToArray();

    public DecodedCache(string path, int maxEntries = DefaultMaxEntries, TimeSpan? flushDelay = null, Func<long>? clock = null)
        : base(path, Magic, FormatVersion, maxEntries, flushDelay, clock)
    {
    }

    // Beside the summaries.
    public static string DefaultPath => Path.Combine(Path.GetDirectoryName(SummaryCache.DefaultPath)!, "decoded.bin");

    public DecodedSummary? TryGet(string path, FileFingerprint fingerprint) => Find(path, fingerprint);

    private protected override bool KeepsLaterStore => true;

    // companionPaths and companionLengths: those of the analysis that decoded (FileSummary); started: when it began.
    public void Put(string path, FileFingerprint fingerprint, DecodedSummary decoded, IReadOnlyList<string> companionPaths, IReadOnlyList<long?> companionLengths, DateTime? started = null) =>
        Prepare(path, fingerprint, decoded, companionPaths, companionLengths, started)?.Invoke();

    // Put in two steps (CacheStore.Prepare), for a caller that keeps file access off its thread.
    public Action? Prepare(string path, FileFingerprint fingerprint, DecodedSummary decoded, IReadOnlyList<string> companionPaths, IReadOnlyList<long?> companionLengths, DateTime? started = null)
    {
        ArgumentNullException.ThrowIfNull(decoded);
        return Prepare(path, fingerprint, decoded, decoded.DecodedBy ?? string.Empty, companionPaths, companionLengths, started);
    }

    private protected override long? MadeAt(DecodedSummary value) => value.DecodedAt?.Ticks;

    // The version is the entry's, so it is not written twice.
    private protected override Func<BinaryReader, string, string, DecodedSummary> ValueReader()
    {
        var shared = new Dictionary<string, string>(StringComparer.Ordinal);
        return (reader, _, version) => ReadValue(reader, shared) with { DecodedBy = version };
    }

    private static DecodedSummary ReadValue(BinaryReader reader, Dictionary<string, string> shared)
    {
        var state = (VerificationState)reader.ReadByte();
        var decoded = new DecodedSummary
        {
            State = Enum.IsDefined(state) ? state : throw new InvalidDataException("Unknown verification state."),
            IsVerified = reader.ReadBoolean() ? reader.ReadBoolean() : null,
            Verification = ReadShared(reader, shared),
            SpectralCutoff = ReadNumber(reader),
            SpectralBandwidth = ReadNumber(reader),
            NyquistEdgeRate = ReadNumber(reader),
            PartialCutoff = ReadNumber(reader),
            SpectralSlopeTenths = ReadNumber(reader),
            SideCutoff = ReadNumber(reader),
            CoherenceFrom = ReadNumber(reader),
            ReplicatedBandsFrom = ReadNumber(reader),
            SpectralHolesTenths = ReadNumber(reader),
            SamplePeakTenths = ReadNumber(reader),
            ClippingRuns = reader.ReadBoolean() ? reader.ReadInt64() : null,
            SilentStretches = reader.ReadBoolean() ? reader.ReadInt64() : null,
            LowBitsChanges = reader.ReadBoolean() ? reader.ReadInt64() : null,
            LowBitsGrid = ReadNumber(reader),
            TruePeakTenths = ReadNumber(reader),
            IntegratedLoudnessTenths = ReadNumber(reader),
            LoudnessRangeTenths = ReadNumber(reader),
        };
        var absent = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = Bounded(reader.ReadByte(), byte.MaxValue); i > 0; i--)
        {
            string column = Share(reader.ReadString(), shared);
            absent[column] = Share(reader.ReadString(), shared);
        }

        return decoded with
        {
            Absent = absent,
            Coverage = ReadText(reader),
            AddedErrors = reader.ReadInt32(),
            AddedWarnings = reader.ReadInt32(),
            AddedInfos = reader.ReadInt32(),
            DecodedAt = reader.ReadBoolean() ? new DateTime(reader.ReadInt64(), DateTimeKind.Utc) : null,
        };
    }

    private protected override void WriteValue(BinaryWriter writer, DecodedSummary value)
    {
        writer.Write((byte)value.State);
        WriteOptional(writer, value.IsVerified, writer.Write);
        WriteText(writer, value.Verification);
        foreach (int? figure in (ReadOnlySpan<int?>)[value.SpectralCutoff, value.SpectralBandwidth, value.NyquistEdgeRate, value.PartialCutoff, value.SpectralSlopeTenths, value.SideCutoff, value.CoherenceFrom, value.ReplicatedBandsFrom, value.SpectralHolesTenths, value.SamplePeakTenths])
        {
            WriteOptional(writer, figure, writer.Write);
        }

        WriteOptional(writer, value.ClippingRuns, writer.Write);
        WriteOptional(writer, value.SilentStretches, writer.Write);
        WriteOptional(writer, value.LowBitsChanges, writer.Write);
        WriteOptional(writer, value.LowBitsGrid, writer.Write);
        WriteOptional(writer, value.TruePeakTenths, writer.Write);
        WriteOptional(writer, value.IntegratedLoudnessTenths, writer.Write);
        WriteOptional(writer, value.LoudnessRangeTenths, writer.Write);
        writer.Write((byte)value.Absent.Count);
        foreach ((string column, string why) in value.Absent)
        {
            writer.Write(column);
            writer.Write(why);
        }

        WriteText(writer, value.Coverage);
        writer.Write(value.AddedErrors);
        writer.Write(value.AddedWarnings);
        writer.Write(value.AddedInfos);
        WriteOptional(writer, value.DecodedAt?.Ticks, writer.Write);
    }
}
