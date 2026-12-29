using Encspect.Core;

namespace Encspect.Formats.Flac;

// What reading the frame at a position found.
internal struct Attempt
{
    public HeaderFault Fault;
    public FrameHeader Header;
    public FrameWalk Walk;

    // The header reads: its fields are valid, and its CRC-8 holds or is the only thing that does not.
    public readonly bool HasHeader => Fault is HeaderFault.None or HeaderFault.Crc8;
}

// Finds frames in the file, following the rule that a header only counts as sync when a chain of consistent frames follows it: a candidate
// found by searching must read, agree with STREAMINFO, have a CRC-16 that holds and be followed by the end of the data or another header.
internal sealed class FrameScanner(Source source, StreamInfoBlock? info, long probeBudget)
{
    // Most frames are far shorter; the request doubles when the frame is cut, and the window slides, so a small request costs no reread.
    private const int FirstRequest = 1 << 16;

    private readonly SubframeFacts[] _facts = new SubframeFacts[8];
    private readonly PartitionLog[] _logs = [new(), new(), new(), new(), new(), new(), new(), new()];

    // Bytes the searches have read in candidates that did not hold; past the budget they stop.
    public long ProbedBytes { get; private set; }

    public bool IsProbeLimitReached => ProbedBytes > probeBudget;

    public SubframeFacts[] Facts => _facts;

    public PartitionLog[] Logs => _logs;

    public StreamInfoBlock? Info { get; set; } = info;

    public Source Source => source;

    public static FrameHeader Resolve(in FrameHeader header, StreamInfoBlock? info) => header.Resolve(info?.SampleRate ?? 0, info?.BitsPerSample ?? 0);

    // STREAMINFO's block sizes differ, so a header that says fixed block sizes may still number samples (before July 2007), with up to 36 bits.
    public static bool MayCountSamples(StreamInfoBlock? info) => info is { } stream && stream.MinBlockSize != stream.MaxBlockSize;

    // The channels and bit depth of the last frame whose CRC-8 and CRC-16 held, which a candidate may have where STREAMINFO states others.
    public (int Channels, int Bits)? Proven { get; set; }

    // Whether a header agrees with STREAMINFO where it states the same things; its channels and bit depth may also be those of the last intact frame.
    // Without STREAMINFO any header does.
    public bool IsConsistent(in FrameHeader header)
    {
        if (Info is not { } stream)
        {
            return true;
        }

        return (header.SampleRateCode == 0 || header.SampleRate == 0 || header.SampleRate == stream.SampleRate)
            && (HasLayout(header, stream.Channels, stream.BitsPerSample) || (Proven is { } proven && HasLayout(header, proven.Channels, proven.Bits)));
    }

    private static bool HasLayout(in FrameHeader header, int channels, int bits) => header.Channels == channels && (header.SampleSizeCode == 0 || header.BitsPerSample == bits);

    // Reads the frame at position. With a session the walk stores the samples in the buffers it lends.
    public Attempt Read(long position, IDecodeSession? session, PartitionLog[]? logs = null)
    {
        var attempt = new Attempt();
        ReadOnlySpan<byte> head = source.Window(position, FrameHeader.MaxLength);
        attempt.Fault = FrameHeader.TryRead(head, out FrameHeader header, MayCountSamples(Info));
        if (!attempt.HasHeader)
        {
            return attempt;
        }

        header = Resolve(header, Info);
        attempt.Header = header;
        if (header.BitsPerSample == 0)
        {
            attempt.Fault = HeaderFault.SampleSize;
            return attempt;
        }

        long remaining = source.End - position;
        int want = (int)Math.Min(remaining, FirstRequest);
        while (true)
        {
            ReadOnlySpan<byte> data = source.Window(position, want);
            if (data.Length > FrameWalker.MaxFrameBytes)
            {
                data = data[..FrameWalker.MaxFrameBytes];
            }

            attempt.Walk = FrameWalker.Walk(data, header, _facts, session, logs);
            if (attempt.Walk.IsCut && data.Length < remaining)
            {
                if (data.Length >= FrameWalker.MaxFrameBytes)
                {
                    attempt.Walk.IsCut = false;
                    attempt.Walk.Fault = SubframeFault.TooLong;
                }
                else
                {
                    want = (int)Math.Min(remaining, Math.Min(FrameWalker.MaxFrameBytes, (long)data.Length * 2));
                    continue;
                }
            }

            return attempt;
        }
    }

    // What keeps the bytes at position from being a frame, where they begin with a frame header or nearly one; attempt is what Read found there.
    public string? DescribeUnread(long position, in Attempt attempt)
    {
        if (FrameHeader.DescribeInvalidCode(source.Window(position, FrameHeader.MaxLength)) is { } code)
        {
            return code;
        }

        FrameWalk walk = attempt.Walk;
        return attempt.Fault == HeaderFault.None && walk.Fault is not (SubframeFault.None or SubframeFault.Overrun or SubframeFault.EndsBeforeCrc)
            ? $"They begin with a frame that cannot be read: {State.Describe(walk.Fault, walk.FaultChannel, walk.FaultValue)}."
            : null;
    }

    public bool IsHeaderAt(long position)
    {
        ReadOnlySpan<byte> head = source.Window(position, FrameHeader.MaxLength);
        return FrameHeader.TryRead(head, out FrameHeader header, MayCountSamples(Info)) == HeaderFault.None && IsConsistent(Resolve(header, Info));
    }

    // Whether a frame that is chained to its successor starts at position: see the class comment.
    public bool IsChained(long position)
    {
        // The header is checked before any walk, and every walk counts against the budget whether or not the candidate holds.
        ReadOnlySpan<byte> head = source.Window(position, FrameHeader.MaxLength);
        if (FrameHeader.TryRead(head, out FrameHeader candidate, MayCountSamples(Info)) != HeaderFault.None)
        {
            ProbedBytes += FrameHeader.MinLength;
            return false;
        }

        candidate = Resolve(candidate, Info);
        if (candidate.BitsPerSample == 0 || !IsConsistent(candidate))
        {
            ProbedBytes += FrameHeader.MinLength;
            return false;
        }

        Attempt attempt = Read(position, null);
        ProbedBytes += Math.Max(attempt.Walk.BytesRead, FrameHeader.MinLength);
        if (!attempt.Walk.Crc16Holds)
        {
            return false;
        }

        long end = position + attempt.Walk.Length;
        return end == source.End || IsHeaderAt(end);
    }

    // The first chained frame in [from, limit), or -1.
    public long FindNext(long from, long limit)
    {
        limit = Math.Min(limit, source.End - 1);
        long position = Math.Max(from, source.Start);
        int steps = 0;
        while (position < limit && !IsProbeLimitReached)
        {
            if (++steps % 1024 == 0)
            {
                source.CancellationToken.ThrowIfCancellationRequested();
            }

            long found = source.IndexOf(0xFF, position, limit);
            if (found < 0)
            {
                return -1;
            }

            int next = source.ByteAt(found + 1);
            if (next >= 0 && FrameHeader.HasSync([0xFF, (byte)next]) && IsChained(found))
            {
                return found;
            }

            position = found + 1;
        }

        return -1;
    }
}
