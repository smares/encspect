// Follows the Monkey's Audio SDK 13.44 (APEHeader.cpp, APEInfo.cpp, MACLib.cpp, APEDecompress.cpp, APEDecompressCore.cpp, Old/UnMACOld.cpp), 3-clause BSD license:
// Copyright 2000-2026 Matthew T. Ashland. See THIRD-PARTY-NOTICES.md.
using System.Buffers.Binary;
using System.Globalization;
using Encspect.Core;

namespace Encspect.Formats.MonkeysAudio;

// Reads a Monkey's Audio file: the descriptor and header (or the old header), the seek table, the WAV header data, then the frames by the
// seek table, and the terminating data (Monkey's Audio SDK 13.44, MACLib.h "APE File Format Overview", APEHeader.cpp, APEInfo.cpp). The coded
// samples are not read here: a frame is located, its stored CRC and special frame codes are read, and with decoding on the decoder takes it from there.
internal static class Reader
{
    // How far into the data the descriptor is looked for when it is not at its start, as the SDK scans (APEHeader.cpp, FindDescriptor).
    public const long SearchLimit = 1 << 20;

    private const int SeekChunk = 4096;

    public static long FindSignature(Source source, long from, long limit)
    {
        long position = Math.Max(from, source.Start);
        limit = Math.Min(limit, source.End);
        while (position < limit)
        {
            long found = source.IndexOf((byte)'M', position, limit);
            if (found < 0 || found + 4 > source.End)
            {
                return -1;
            }

            ReadOnlySpan<byte> id = source.Window(found, 4);
            if (id.Length >= 4 && id[1] == (byte)'A' && id[2] == (byte)'C' && (id[3] == (byte)' ' || id[3] == (byte)'F'))
            {
                return found;
            }

            position = found + 1;
        }

        return -1;
    }

    // Reads the header at the signature, or throws EndOfStreamException where the data ends in it. HeaderAt of the state is set for a descriptor file.
    public static ApeHeader ReadHeader(Source source, long at, out long headerAt)
    {
        headerAt = at;
        ReadOnlySpan<byte> first = source.Window(at, ApeHeader.DescriptorLength);
        if (first.Length < 6)
        {
            throw new EndOfStreamException();
        }

        if (ApeHeader.VersionOf(first) < ApeHeader.FirstDescriptorVersion)
        {
            return ApeHeader.ReadOld(source.Window(at, 40));
        }

        ApeHeader descriptor = ApeHeader.ReadDescriptor(first);
        headerAt = at + Math.Max(ApeHeader.DescriptorLength, (long)descriptor.DescriptorBytes);
        return descriptor.WithHeader(source.Window(headerAt, ApeHeader.HeaderLength));
    }

    public static bool IsPlausible(in ApeHeader h) =>
        h.Channels is >= 1 and <= ApeHeader.MaximumChannels && h.SampleRate > 0 && h.BlocksPerFrame > 0 && h.BlocksPerFrame <= 10_000_000
        && (h.HasDescriptor ? h.FileVersion >= ApeHeader.FirstDescriptorVersion : h.FileVersion is >= 3000 and < ApeHeader.FirstDescriptorVersion);

    public static void Run(State s)
    {
        ByteReader reader = s.Reader;
        ParseContext context = s.Context;
        var source = new Source(reader);
        long junk = FindSignature(source, reader.Start, reader.Start + SearchLimit + 4);
        if (junk < 0)
        {
            context.AddFinding(Severity.Error, "monkeys-audio.no-descriptor", $"The first {Counts.Of(Math.Min(reader.Length, SearchLimit), "byte", "bytes")} hold no \"MAC \" signature, which every Monkey's Audio file starts with.", context.Root);
            return;
        }

        ApeHeader h;
        long headerAt;
        try
        {
            h = ReadHeader(source, junk, out headerAt);
        }
        catch (EndOfStreamException)
        {
            context.AddFinding(Severity.Error, "monkeys-audio.header-cut", $"The data ends inside the descriptor or header at 0x{junk:X}, so nothing of the file can be read.", context.Root);
            return;
        }

        s.Junk = junk;
        s.Header = h;
        s.HasHeader = true;
        Layout(s, h, junk, headerAt, reader);
        BuildStream(s, h);
        Records records = s.Records;
        records.Junk = junk;
        records.DataStart = s.DataStart;
        records.WordStart = s.DataStart;
        records.DataLimit = Math.Min(reader.End, s.FrameDataEnd);
        records.SeekTableAt = s.SeekTableAt;
        records.HasFrameFields = h.HasStoredCrc;
        records.Channels = h.Channels;
        records.HasSpecialFrames = h.HasSpecialFrames;
        records.FileVersion = h.FileVersion;
        records.HasRangeCoder = h.FileVersion >= 3900;
        if (junk > reader.Start)
        {
            long length = junk - reader.Start;
            Node junkNode = context.Root.Add(new Node("Junk", reader.Start, length, NodeValue.Integer(length, "bytes", "byte")) { Description = Explain.Junk });
            s.Findings.Add(Severity.Info, "monkeys-audio.junk-before-descriptor", junkNode, _ =>
                $"{Counts.Of(length, "byte", "bytes")} precede the descriptor; the SDK scans for it in the first MiB, but a tag in front of a file belongs to the tag and not to the stream.");
        }

        context.Root.Add(s.Stream);
        ReadWavFormat(s, h, reader);
        HeaderNodes(s, h, headerAt, reader);
        CheckHeader(s, h);
        StartSession(s, h, reader, headerAt);
        Frames(s, h, source);
        Hash(s, h, reader);
        Tail(s, h, reader);
        StreamFindings(s, h);
    }

    private static void Layout(State s, ApeHeader h, long junk, long headerAt, ByteReader reader)
    {
        if (h.HasDescriptor)
        {
            s.HeaderAt = headerAt;
            s.SeekTableAt = headerAt + Math.Max(ApeHeader.HeaderLength, (long)h.HeaderBytes);
            s.HeaderDataAt = s.SeekTableAt + h.SeekTableBytes;
            s.DataStart = h.DataOffset(junk);
            s.FrameDataEnd = s.DataStart + (long)Math.Min(h.FrameDataBytes, 1UL << 60);
            s.TerminatingEnd = s.FrameDataEnd + h.TerminatingBytes;
        }
        else
        {
            s.HeaderAt = junk;
            s.HeaderDataAt = junk + h.OldHeaderBytes;
            s.SeekTableAt = s.HeaderDataAt + h.HeaderDataBytes;
            s.DataStart = h.OldDataOffset(junk);
            s.TerminatingEnd = reader.End;
            s.FrameDataEnd = Math.Max(s.DataStart, reader.End - h.TerminatingBytes);
        }
    }

    private static void BuildStream(State s, ApeHeader h)
    {
        ByteReader reader = s.Reader;
        long end = Math.Min(s.FrameDataEnd, reader.End);
        end = Math.Max(end, Math.Min(s.DataStart, reader.End));
        Records records = s.Records;
        List<Node> leading = s.Leading;
        s.Stream = new Node("Monkey's Audio", s.Junk, Math.Max(0, end - s.Junk), null,
            () => new BlockedChildren(leading, records.Entries.Count + (records.UnlistedFrames > 0 ? 1 : 0), i => i < records.Entries.Count ? Nodes.Entry(records, i) : Nodes.Unlisted(records)))
        {
            Kind = NodeKind.Stream,
            Description = Explain.Stream,
            Topic = Topics.File,
        };
    }

    private static void HeaderNodes(State s, ApeHeader h, long headerAt, ByteReader reader)
    {
        if (h.HasDescriptor)
        {
            Node descriptor = Nodes.Descriptor(s.Junk, h, null);
            s.DescriptorNode = descriptor;
            s.AddLeading(descriptor);
            long headerLength = Math.Max(ApeHeader.HeaderLength, (long)h.HeaderBytes);
            Node header = Nodes.Header(headerAt, h, (int)Math.Min(headerLength, reader.End - headerAt));
            s.HeaderNode = header;
            s.AddLeading(header);
        }
        else
        {
            Node header = Nodes.OldHeader(s.Junk, h);
            s.HeaderNode = header;
            s.AddLeading(header);
        }
    }

    private static void CheckHeader(State s, ApeHeader h)
    {
        FindingCollector f = s.Findings;
        Node Field(string name) => (s.HeaderNode!.Children.FirstOrDefault(c => c.Name == name) ?? s.HeaderNode!);
        Node Descriptor(string name) => (s.DescriptorNode?.Children.FirstOrDefault(c => c.Name == name) ?? s.Stream);
        if (h.FileVersion > 3990 && h.FileVersion != 4110 || h.FileVersion < 3000)
        {
            int version = h.FileVersion;
            f.Add(Severity.Warning, "monkeys-audio.version", () => h.HasDescriptor ? Descriptor("File Version") : Field("File Version"), _ =>
                $"The file states version {ApeHeader.VersionText(version)}, which is not one the SDK 13.44 reads (3.00 to 3.99 and 4.11); the fields are read as the newest layout defines them.");
        }

        if (!h.HasDescriptor)
        {
            int version = h.FileVersion;
            f.Add(Severity.Info, "monkeys-audio.old-format", () => Field("File Version"), _ =>
                $"Version {ApeHeader.VersionText(version)} files start with one header and have no descriptor, so they store no MD5 of the coded data.");
            if (h.CreatesWavHeader && h.StoredHeaderDataBytes != 0)
            {
                uint stored = h.StoredHeaderDataBytes;
                f.Add(Severity.Info, "monkeys-audio.wav-header-unused", () => Field("WAV Header Data Bytes"), _ =>
                    $"The header flags a WAV header created on decompression, so the SDK counts no WAV header data in the file, whatever the {Counts.Of(stored, "byte", "bytes")} this field states, and writes a header of its own; the analyzer reads no format or channel mask from the file.", "old");
            }
        }
        else
        {
            if (h.DescriptorBytes != ApeHeader.DescriptorLength)
            {
                uint stated = h.DescriptorBytes;
                f.Add(Severity.Warning, "monkeys-audio.descriptor-size", () => Descriptor("Descriptor Bytes"), _ =>
                    $"The descriptor states {Counts.Of(stated, "byte", "bytes")} for itself, not the 52 the format defines; the SDK reads 52 and skips ahead by the difference, or reads the header straight after them where the count is smaller.");
            }

            if (h.HeaderBytes != ApeHeader.HeaderLength)
            {
                uint stated = h.HeaderBytes;
                f.Add(Severity.Warning, "monkeys-audio.descriptor-size", () => Descriptor("Header Bytes"), _ =>
                    $"The descriptor states {Counts.Of(stated, "byte", "bytes")} for the header, not the 24 the format defines.", "header");
            }

            if (h.SeekTableBytes % 4 != 0)
            {
                uint stated = h.SeekTableBytes;
                f.Add(Severity.Warning, "monkeys-audio.seek-table-size", () => Descriptor("Seek Table Bytes"), _ =>
                    $"The descriptor gives the seek table {Counts.Of(stated, "byte", "bytes")}, which is not a whole number of 4-byte entries; the SDK reads {Counts.Number(stated / 4)} entries.", "multiple");
            }

            if (h.HeaderDataBytes > ApeHeader.MaximumWavBytes)
            {
                uint stated = h.HeaderDataBytes;
                f.Add(Severity.Warning, "monkeys-audio.header-data-size", () => Descriptor("WAV Header Data Bytes"), _ =>
                    $"The descriptor states {Counts.Of(stated, "byte", "bytes")} of WAV header data, more than the 8 MiB the SDK accepts, which refuses such a file.");
            }

            if (h.TerminatingBytes > ApeHeader.MaximumWavBytes)
            {
                uint stated = h.TerminatingBytes;
                f.Add(Severity.Warning, "monkeys-audio.terminating-data-size", () => Descriptor("WAV Terminating Data Bytes"), _ =>
                    $"The descriptor states {Counts.Of(stated, "byte", "bytes")} of WAV terminating data, more than the 8 MiB the SDK accepts.");
            }
        }

        if (h.Channels is < 1 or > ApeHeader.MaximumChannels)
        {
            int channels = h.Channels;
            f.Add(Severity.Warning, "monkeys-audio.channels", () => Field("Channels"), _ =>
                $"The header states {Counts.Number(channels)} channels; the SDK refuses a file with fewer than 1 or more than 32.");
        }

        if (h.BitsPerSample is not (8 or 16 or 24 or 32))
        {
            int bits = h.BitsPerSample;
            f.Add(Severity.Warning, "monkeys-audio.bits-per-sample", () => Field("Bits per Sample"), _ =>
                $"The header states {Counts.Number(bits)} bits per sample; the encoder writes 8, 16, 24 or 32, and the decoder writes samples of no other size.");
        }

        if (h.SampleRate == 0)
        {
            f.Add(Severity.Warning, "monkeys-audio.sample-rate", () => Field("Sample Rate"), _ => "The header states a sample rate of 0, so the duration and the bitrate cannot be worked out.");
        }

        if (h.BlocksPerFrame == 0 || h.BlocksPerFrame > h.MaximumBlocksPerFrame)
        {
            uint stated = h.BlocksPerFrame;
            long maximum = h.MaximumBlocksPerFrame;
            f.Add(Severity.Warning, "monkeys-audio.blocks-per-frame", () => Field("Blocks per Frame"), _ =>
                stated == 0 ? "The header states 0 samples in a frame; the SDK refuses such a file." : $"The header states {Counts.Number(stated)} samples in a frame, more than the {Counts.Number(maximum)} the SDK accepts at this level.");
        }

        if (h.FinalFrameBlocks > h.BlocksPerFrame)
        {
            uint final = h.FinalFrameBlocks;
            uint size = h.BlocksPerFrame;
            f.Add(Severity.Warning, "monkeys-audio.final-frame-blocks", () => Field("Final Frame Blocks"), _ =>
                $"The header states {Counts.Number(final)} samples in the final frame, more than the {Counts.Number(size)} of a frame; the SDK refuses such a file.");
        }

        if (h.HasDescriptor && !ApeHeader.IsKnownLevel(h.CompressionLevel))
        {
            int level = h.CompressionLevel;
            f.Add(Severity.Warning, "monkeys-audio.compression-level", () => Field("Compression Level"), _ =>
                $"The header states compression level {level}, which is none of 1000 (fast) to 5000 (insane); the SDK builds no predictors for it, so the frames cannot be decoded.");
        }

        if (h.TotalFrames == 0)
        {
            f.Add(Severity.Warning, "monkeys-audio.no-frames", () => Field("Total Frames"), _ =>
                "The header counts no frame, as an encoder leaves it when it did not finish the file; the SDK refuses such a file.");
        }
    }

    // The header data lies before the frames, so its fmt chunk is read here and its nodes are added with the header data after them.
    private static void ReadWavFormat(State s, ApeHeader h, ByteReader reader)
    {
        // With the flag for a header created on decompression, the SDK reads no stored header data and writes a header of its own (APEHeader.cpp, the
        // descriptor's nWAVHeaderBytes), so the bytes a file stores in spite of it say nothing about the audio.
        if (h.HeaderDataBytes == 0 || s.HeaderDataAt >= reader.End || h.CreatesWavHeader)
        {
            return;
        }

        try
        {
            s.Wav = WavHeader.Read(reader, s.HeaderDataAt, Math.Min(h.HeaderDataBytes, reader.End - s.HeaderDataAt));
        }
        catch (EndOfStreamException)
        {
            s.Wav = null;
        }
    }

    private static void StartSession(State s, ApeHeader h, ByteReader reader, long headerAt)
    {
        MappedBytes configuration;
        try
        {
            if (h.HasDescriptor)
            {
                var ranges = new List<ByteRange> { new(s.Junk, ApeHeader.DescriptorLength), new(headerAt, ApeHeader.HeaderLength) };
                AddFirstEntry(s, h, ranges, reader);
                configuration = MappedBytes.Read(reader, ranges);
            }
            else
            {
                // A file of version 3.80 also gives the decoder the table of the bits its frames start at, which follows the seek table.
                var ranges = new List<ByteRange> { new(s.Junk, h.OldHeaderBytes) };
                AddFirstEntry(s, h, ranges, reader);
                long elements = h.SeekElementCount;
                long bitsAt = s.SeekTableAt + (4 * elements);
                if (h.FileVersion <= 3800 && elements > 0 && elements <= State.MaxSeekBits && bitsAt + elements <= reader.End)
                {
                    ranges.Add(new ByteRange(bitsAt, elements));
                }

                configuration = MappedBytes.Read(reader, ranges);
                if (ranges.Count > 2)
                {
                    s.SeekBits = configuration.Span.Slice(h.OldHeaderBytes + 4, (int)elements).ToArray();
                }
            }
        }
        catch (EndOfStreamException)
        {
            return;
        }

        s.Session = s.Context.StartDecoding(MonkeysAudioCodec.Id, new DecodeSetup
        {
            Stream = s.Stream,
            Channels = h.Channels,
            BitsPerSample = h.BitsPerSample,
            Samples = h.TotalFrames == 0 ? null : h.TotalBlocks,
            Configuration = configuration,
            Format = s.Wav is { Mask: not null and not 0 } wav
                ? new AudioFormat(wav.Tag, wav.Channels, wav.SampleRate, wav.BytesPerSecond, wav.BlockAlign, wav.BitsPerSample) { ChannelMask = wav.Mask }
                : null,
        });
    }

    // The first entry of the seek table follows the header in the decoder's configuration (then, in a file of 3.80, the table of start bits): the words
    // of the frames are counted from it, not from the end of the structures before the frames (APEDecompress.cpp, nSeekRemainder).
    private static void AddFirstEntry(State s, ApeHeader h, List<ByteRange> ranges, ByteReader reader)
    {
        if (h.SeekElementCount > 0 && s.SeekTableAt + 4 <= reader.End)
        {
            ranges.Add(new ByteRange(s.SeekTableAt, 4));
        }
    }

    private static void Frames(State s, ApeHeader h, Source source)
    {
        ByteReader reader = s.Reader;
        Records records = s.Records;
        long elements = h.SeekElementCount;
        long present = Math.Max(0, Math.Min(elements * 4, reader.End - s.SeekTableAt)) / 4;
        s.SeekEntries = present;
        long frameCount = Math.Min(h.TotalFrames, present);
        var seek = new SeekReader(reader, s.SeekTableAt, present);
        long next = frameCount > 0 ? seek.Next() : 0;
        // The SDK takes only the phase of the words from the first entry ((seek[n] - seek[0]) % 4, APEDecompress.cpp), so the origin is the first byte at or after the
        // end of the structures before the frames that has that phase. A first entry that is wrong by more than the phase moves no frame.
        long phase = frameCount > 0 ? ((next + s.Junk - s.DataStart) % 4 + 4) % 4 : 0;
        long wordStart = s.DataStart + phase;
        records.WordStart = wordStart;
        long dataSpan = s.FrameDataEnd - wordStart;
        long available = Nodes.Available(records);
        s.Figures = new StreamFigures(h.SampleRate);
        IDecodeSession? session = s.Session;
        bool canFields = records.HasFrameFields;
        long previousEnd = -1;
        bool followsGap = false;
        byte[] seekBits = s.SeekBits;
        if (frameCount > 0 && next + s.Junk != s.DataStart)
        {
            long first = next + s.Junk;
            long expected = s.DataStart;
            s.Findings.Add(Severity.Warning, "monkeys-audio.seek-table-start", () => Nodes.SeekEntry(records, 0), _ =>
                $"The first entry of the seek table puts the first frame at 0x{first:X}, but the descriptor, the header, the seek table and the WAV header data end at 0x{expected:X}.");
        }

        for (long f = 0; f < frameCount; f++)
        {
            if ((f & 4095) == 0)
            {
                s.Context.CancellationToken.ThrowIfCancellationRequested();
            }

            long start = next + s.Junk - wordStart;
            bool isLast = f == frameCount - 1;
            long end;
            if (isLast)
            {
                end = dataSpan;
            }
            else
            {
                next = seek.Next();
                end = next + s.Junk - wordStart;
            }

            uint blocks = f == h.TotalFrames - 1 ? h.FinalFrameBlocks : h.BlocksPerFrame;
            int startBit = f < seekBits.Length ? seekBits[f] : 0;
            var status = startBit >= 32 ? EntryStatus.StartBitOutsideWord : EntryStatus.None;
            uint crc = 0;
            uint special = 0;
            bool isChecksumSilence = false;
            if (start < 0 || start > dataSpan || end < start || end > dataSpan)
            {
                status |= EntryStatus.Misplaced;
                s.MisplacedFrames++;
            }
            else
            {
                if (end > available)
                {
                    status |= EntryStatus.Cut;
                    s.CutFrames++;
                }

                long usable = Math.Min(end, available);
                if (!canFields && h.ReadsChecksum)
                {
                    // Without a CRC the frame starts with a Rice-coded checksum, and a checksum of 0 (a 1 bit and 30 zero bits) is a silent frame
                    // (Old/UnMACOld.cpp, Old/UnBitArrayOld.cpp).
                    if (usable - start >= StartBytes(startBit, 31))
                    {
                        long firstWord = start >> 2;
                        ReadOnlySpan<byte> words = source.Window(wordStart + (firstWord << 2), (int)((((start + StartBytes(startBit, 31) - 1 + 4) >> 2) - firstWord + 1) << 2));
                        if (Shifted(words, firstWord, start, startBit) >> 1 == 0x40000000)
                        {
                            special = 3;
                            isChecksumSilence = true;
                        }
                    }
                }

                if (canFields)
                {
                    // The CRC and the special frame codes are the 64 stream bits from the frame's start bit, which may lie past the frame's first word.
                    if (usable - start >= StartBytes(startBit, 32))
                    {
                        (crc, special, bool hasSpecial) = ReadStart(source, wordStart, start, usable, h.HasSpecialFrames, startBit);
                        s.StoredCrcs++;
                        if (hasSpecial)
                        {
                            status |= EntryStatus.HasSpecialCodes;
                            s.SpecialFrames++;
                            if (usable - start < StartBytes(startBit, 64))
                            {
                                status |= EntryStatus.NoStartFields;
                                s.ShortFrames++;
                            }
                        }
                    }
                    else
                    {
                        status |= EntryStatus.NoStartFields;
                        s.ShortFrames++;
                    }
                }
            }

            if (previousEnd >= 0 && start != previousEnd)
            {
                s.HasGap = true;
            }

            previousEnd = end;
            var entry = new Entry { Start = start, End = end, Blocks = blocks, Crc = crc, Special = special, Status = status, StartBit = (byte)startBit };
            int index = records.Entries.Count;
            if (index < s.MaxListedFrames)
            {
                records.Entries.Add(entry);
            }
            else
            {
                if (records.UnlistedFrames == 0)
                {
                    records.UnlistedStart = start;
                }

                records.UnlistedFrames++;
                records.UnlistedEnd = Math.Max(records.UnlistedEnd, end);
            }

            s.Findings.Redirect = index < s.MaxListedFrames ? null : () => Nodes.Unlisted(records);
            Notice(s, status, start, f);
            s.Findings.Redirect = null;
            s.Frames++;
            s.WholeFrames += (status & EntryStatus.Cut) == 0 && ((status & EntryStatus.Misplaced) != 0 || start < available) ? 1 : 0;

            // A frame counts its declared blocks when its first byte is in the file (or the seek table places it outside the frame data, where
            // that cannot be told); a frame the data cuts or whose start fields it cannot hold is lost.
            if ((status & EntryStatus.Misplaced) != 0 || start < available)
            {
                s.Samples += blocks;
                if ((status & (EntryStatus.Cut | EntryStatus.NoStartFields)) != 0)
                {
                    s.LostSamples += blocks;
                }
            }

            // The bitrate figures cover the frames the file holds whole, as FLAC's and TTA's do: a cut frame, one with no byte in the file or one too
            // short for its start fields counts in the samples only.
            if ((status & (EntryStatus.Misplaced | EntryStatus.Cut | EntryStatus.NoStartFields)) == 0 && start < available)
            {
                bool listed = index < s.MaxListedFrames;
                s.Figures.Add(FileOffsetOf(records, start), (end - start) * 8, blocks, listed);
                bool hasCodes = (status & EntryStatus.HasSpecialCodes) != 0 || isChecksumSilence;
                if (h.Channels == 2)
                {
                    // The tally counts every frame; the series keeps the frames the bitrate series lists.
                    int code = State.StereoCodeOf(special, hasCodes);
                    if (listed)
                    {
                        s.Stereo.Add(code);
                    }
                    else
                    {
                        s.Stereo.Count(code);
                    }
                }
                else if (h.Channels == 1)
                {
                    bool silent = hasCodes && (special & 1) != 0;
                    s.SilentFrames += silent ? 1 : 0;
                    if (listed)
                    {
                        s.SilentFlags.Add(silent ? (byte)0 : (byte)1);
                    }
                }
            }

            if (session is { IsDecoding: true })
            {
                followsGap = Feed(s, session, entry, index < s.MaxListedFrames ? index : -1, f, followsGap);
            }
            else if ((status & (EntryStatus.Misplaced | EntryStatus.NoStartFields)) != 0)
            {
                followsGap = true;
            }
        }
    }

    private static long FileOffsetOf(Records records, long start) => records.WordStart + Math.Max(0, start);

    private static void Notice(State s, EntryStatus status, long start, long index)
    {
        Records records = s.Records;
        if ((status & EntryStatus.Misplaced) != 0)
        {
            long raw = start + s.Records.WordStart;
            s.Findings.Add(Severity.Warning, "monkeys-audio.frame-misplaced", () => Nodes.Frame(records, (int)index), count =>
                $"The seek table puts frame {Counts.Number(index)} at 0x{raw:X}, outside the frame data or before the frame it follows, so its bytes cannot be told{(count > 1 ? $"; {Counts.Of(count - 1, "more frame is", "more frames are")} placed the same way" : string.Empty)}.");
        }

        if ((status & EntryStatus.Cut) != 0)
        {
            s.Findings.Add(Severity.Warning, "monkeys-audio.frame-cut", () => Nodes.Frame(records, (int)index), count =>
                $"The frame data ends inside frame {Counts.Number(index)}{(count > 1 ? $", and {Counts.Of(count - 1, "more frame lies", "more frames lie")} past its end" : string.Empty)}; a frame is read only as far as the file holds whole words of it.");
        }

        if ((status & EntryStatus.StartBitOutsideWord) != 0)
        {
            int bit = s.SeekBits[(int)index];
            s.Findings.Add(Severity.Warning, "monkeys-audio.frame-start-bit", () => Nodes.Frame(records, (int)index), count =>
                $"The table of start bits puts frame {Counts.Number(index)} at bit {bit} of the word its seek entry names, but a word holds 32 bits; the decoder, like the SDK, starts the frame that many bits into the bytes from that word on{(count > 1 ? $", and {Counts.Of(count - 1, "more frame is", "more frames are")} placed the same way" : string.Empty)}.");
        }

        if ((status & EntryStatus.NoStartFields) != 0)
        {
            s.Findings.Add(Severity.Warning, "monkeys-audio.frame-too-short", () => Nodes.Frame(records, (int)index), count =>
                $"Frame {Counts.Number(index)} is too short for the CRC and the special frame codes it starts with{(count > 1 ? $", and {Counts.Of(count - 1, "more frame is", "more frames are")} too" : string.Empty)}.");
        }
    }

    // The stored CRC (31 bits) and, where its bit 31 flags them, the special frame codes: the first four stream bytes of the frame, then four more.
    private static (uint Crc, uint Special, bool HasSpecial) ReadStart(Source source, long dataStart, long start, long usable, bool hasSpecialFrames, int bit)
    {
        long firstWord = start >> 2;
        long lastWord = (start + StartBytes(bit, 64) - 1 + 4) >> 2;
        ReadOnlySpan<byte> words = source.Window(dataStart + (firstWord << 2), (int)((lastWord - firstWord + 1) << 2));
        uint word = Shifted(words, firstWord, start, bit);
        if (!hasSpecialFrames)
        {
            return (word, 0, false);
        }

        if ((word & 0x80000000) == 0)
        {
            return (word, 0, false);
        }

        uint special = usable - start >= StartBytes(bit, 64) ? Shifted(words, firstWord, start + 4, bit) : 0;
        return (word & 0x7FFFFFFF, special, true);
    }

    // The bytes from a frame's start that the first count stream bits after its start bit touch.
    private static int StartBytes(int bit, int count) => ((bit + count - 1) >> 3) + 1;

    // The 32 stream bits that start at bit of the byte index: a frame of version 3.80 may start inside a byte.
    private static uint Shifted(ReadOnlySpan<byte> words, long firstWord, long index, int bit)
    {
        index += (bit >> 5) << 2;
        bit &= 31;
        return bit == 0 ? Word(words, firstWord, index) : (Word(words, firstWord, index) << bit) | (Word(words, firstWord, index + 4) >> (32 - bit));
    }

    // The four stream bytes from index, most significant first, out of the words that start with word firstWord.
    private static uint Word(ReadOnlySpan<byte> words, long firstWord, long index)
    {
        uint value = 0;
        for (int i = 0; i < 4; i++)
        {
            long at = index + i;
            long position = (((at >> 2) - firstWord) << 2) + 3 - (at & 3);
            value = (value << 8) | (position >= 0 && position < words.Length ? words[(int)position] : (uint)0);
        }

        return value;
    }

    private static bool Feed(State s, IDecodeSession session, in Entry e, int index, long frame, bool followsGap)
    {
        Records records = s.Records;
        long first = frame * s.Header.BlocksPerFrame;
        long held = Math.Min(e.End, Nodes.Available(records)) - e.Start;
        const string name = "Frame";
        bool isTooLarge = held > State.MaxDecodedFrameBytes;
        bool isUnreadable = (e.Status & (EntryStatus.Misplaced | EntryStatus.NoStartFields)) != 0 || isTooLarge || e.End <= e.Start;
        if (isTooLarge && (e.Status & EntryStatus.Misplaced) == 0)
        {
            s.UnreadableFrames++;
            long length = held;
            s.Findings.Add(Severity.Info, "monkeys-audio.frame-not-decoded", () => index >= 0 ? Nodes.Frame(records, (int)index) : s.Stream, count =>
                $"Frame {Counts.Number(frame)} holds {Counts.Of(length, "byte", "bytes")}, more than the 64 MiB the analyzer reads into memory to decode a frame, so it is not decoded{(count > 1 ? $"; {Counts.Of(count - 1, "more frame is", "more frames are")} not either" : string.Empty)}.");
        }

        if (isUnreadable)
        {
            session.Decode(new CodedFrame(new MappedBytes(ReadOnlyMemory<byte>.Empty, records.WordStart), name, first, (int)Math.Min(e.Blocks, int.MaxValue)) { Node = index >= 0 ? null : s.Stream, IsUnreadable = true, FollowsGap = followsGap });
            return true;
        }

        List<ByteRange> ranges = Nodes.FrameRanges(records, e);
        MappedBytes bytes = MappedBytes.Read(s.Reader, ranges);
        session.Decode(new CodedFrame(bytes, name, first, (int)Math.Min(e.Blocks, int.MaxValue))
        {
            Node = index >= 0 ? null : s.Stream,
            IsDamaged = (e.Status & EntryStatus.Cut) != 0,
            FollowsGap = followsGap,
            Following = Following(s, records, e),
        });
        return false;
    }

    // The four bytes after a frame, where the decoder of its version reads ahead of the frame's end: the range coder of versions 3.90 to 3.92 takes two bytes after an array
    // (the SDK reads them from the next frame), and the frames of version 3.80 follow each other bit by bit.
    private static MappedBytes? Following(State s, Records records, in Entry e)
    {
        int version = s.Header.FileVersion;
        long limit = Nodes.Available(records);
        if (s.Header.HasDescriptor || (version > 3800 && version is < 3900 or >= 3930) || e.End >= limit)
        {
            return null;
        }

        return MappedBytes.Read(s.Reader, WordOrder.Ranges(records.WordStart, e.End, Math.Min(limit, e.End + 4)));
    }

    // The digest of the coded data that the descriptor stores (APEHeader.h and MACLib.cpp, VerifyFileW2): the WAV header data, then the frame data and
    // the terminating data, then the header and the seek table, each as long as the descriptor says.
    private static void Hash(State s, ApeHeader h, ByteReader reader)
    {
        if (!h.HasDescriptor)
        {
            return;
        }

        long headerLength = h.HeaderBytes;
        long headerEnd = s.HeaderAt + headerLength;
        long dataLength = (long)Math.Min(h.FrameDataBytes, 1UL << 60) + h.TerminatingBytes;
        bool isComplete = s.HeaderDataAt + h.HeaderDataBytes <= reader.End && s.DataStart + dataLength <= reader.End && headerEnd <= reader.End
            && s.SeekTableAt - (Math.Max(ApeHeader.HeaderLength, headerLength) - headerLength) + h.SeekTableBytes <= reader.End;
        if (!isComplete)
        {
            return;
        }

        var md5 = new Md5();
        var buffer = new byte[1 << 16];
        Append(reader, md5, buffer, s.HeaderDataAt, h.HeaderDataBytes);
        Append(reader, md5, buffer, s.DataStart, dataLength);
        Append(reader, md5, buffer, s.HeaderAt, headerLength);
        Append(reader, md5, buffer, s.SeekTableAt - (Math.Max(ApeHeader.HeaderLength, headerLength) - headerLength), h.SeekTableBytes);
        var digest = new byte[Md5.HashLength];
        md5.GetHashAndReset(digest);
        s.ComputedMd5 = digest;
        if (!h.Md5.Span.SequenceEqual(digest))
        {
            string stored = Convert.ToHexStringLower(h.Md5.Span);
            string computed = Convert.ToHexStringLower(digest);
            s.Findings.Add(Severity.Warning, "monkeys-audio.md5-mismatch", () => s.DescriptorNode!.Children.First(c => c.Name == "MD5"), _ =>
                $"The MD5 over the coded data is {computed}, but the descriptor stores {stored}. Some of the bytes it covers changed; the MD5 cannot tell where, and the frame CRCs, compared when the audio is verified, can.");
        }

        s.DescriptorNode!.Add("Computed MD5", s.Junk + 36, 16, Convert.ToHexStringLower(digest), Explain.ComputedMd5, Topics.DescriptorMd5);
        s.DescriptorNode!.Add("IsMd5Valid", s.Junk + 36, 16, NodeValue.Boolean(h.Md5.Span.SequenceEqual(digest)), Explain.IsMd5Valid, Topics.DescriptorMd5);
    }

    private static void Append(ByteReader reader, Md5 md5, byte[] buffer, long offset, long length)
    {
        reader.Position = offset;
        while (length > 0)
        {
            int count = (int)Math.Min(buffer.Length, length);
            reader.Read(buffer.AsSpan(0, count));
            md5.AppendData(buffer.AsSpan(0, count));
            length -= count;
        }
    }

    // The seek table, the WAV header data and the bytes after the frames.
    private static void Tail(State s, ApeHeader h, ByteReader reader)
    {
        Records records = s.Records;
        long tableLength = Math.Min(h.HasDescriptor ? h.SeekTableBytes : (h.SeekElements ?? h.TotalFrames) * 4L, Math.Max(0, reader.End - s.SeekTableAt));
        Node seek = Nodes.SeekTable(records, tableLength, (int)Math.Min(s.SeekEntries, int.MaxValue));
        if (h.HasDescriptor)
        {
            s.AddLeading(seek);
            AddHeaderData(s, h, reader);
        }
        else
        {
            AddHeaderData(s, h, reader);
            s.AddLeading(seek);
        }

        s.SeekNode = seek;
        if (h.HasDescriptor ? h.SeekTableBytes / 4 != h.TotalFrames : s.SeekEntries != h.TotalFrames)
        {
            long entries = h.HasDescriptor ? h.SeekTableBytes / 4 : s.SeekEntries;
            uint frames = h.TotalFrames;
            s.Findings.Add(Severity.Warning, "monkeys-audio.seek-table-size", () => seek, _ =>
                $"The seek table holds {Counts.Of(entries, "entry", "entries")}, but the header counts {Counts.Of(frames, "frame", "frames")}{(entries < frames ? $"; {Counts.Of(frames - entries, "frame has no entry and cannot", "frames have no entry and cannot")} be located" : "; the extra entries lead nowhere")}.", "count");
        }

        long available = Math.Max(0, reader.End - s.SeekTableAt);
        long wanted = h.HasDescriptor ? h.SeekTableBytes : (h.SeekElements ?? h.TotalFrames) * 4L;
        if (available < wanted)
        {
            s.Findings.Add(Severity.Warning, "monkeys-audio.seek-table-cut", () => seek, _ =>
                $"The file ends {Counts.Of(wanted - available, "byte", "bytes")} short of the seek table the {(h.HasDescriptor ? "descriptor" : "header")} describes.");
        }

        long frameEnd = Math.Min(s.FrameDataEnd, reader.End);
        if (h.HasDescriptor && s.TerminatingEnd > reader.End)
        {
            long wantedEnd = s.TerminatingEnd;
            long fileEnd = reader.End;
            s.Findings.Add(Severity.Warning, "monkeys-audio.data-cut", () => s.Stream, _ =>
                $"The descriptor counts the frame data and terminating data up to 0x{wantedEnd:X}, but the file ends at 0x{fileEnd:X}, {Counts.Of(wantedEnd - fileEnd, "byte", "bytes")} earlier.");
            if (s.ComputedMd5 is null)
            {
                s.Findings.Add(Severity.Info, "monkeys-audio.md5-not-compared", () => s.DescriptorNode!.Children.First(c => c.Name == "MD5"), _ =>
                    "The MD5 over the coded data was not compared: the file ends before the end of the data the descriptor counts.");
            }
        }
        else if (h.HasDescriptor && s.ComputedMd5 is null)
        {
            s.Findings.Add(Severity.Info, "monkeys-audio.md5-not-compared", () => s.DescriptorNode!.Children.First(c => c.Name == "MD5"), _ =>
                "The MD5 over the coded data was not compared: the structures the descriptor counts do not all lie inside the file.");
        }

        if (frameEnd < reader.End && h.TerminatingBytes > 0 && frameEnd + h.TerminatingBytes <= reader.End)
        {
            Node terminating = s.Context.Root.Add(new Node("WAV Terminating Data", frameEnd, h.TerminatingBytes, NodeValue.Integer(h.TerminatingBytes, "bytes", "byte")) { Description = Explain.TerminatingData, Topic = Topics.File });
            s.TerminatingNode = terminating;
            long after = frameEnd + h.TerminatingBytes;
            Trailing(s, after, reader);
        }
        else if (h.TerminatingBytes == 0)
        {
            Trailing(s, frameEnd, reader);
        }
        else if (frameEnd < reader.End)
        {
            long length = reader.End - frameEnd;
            s.Context.Root.Add(new Node("WAV Terminating Data", frameEnd, length, NodeValue.Integer(length, "bytes", "byte")) { Description = Explain.TerminatingData, Topic = Topics.File });
        }
    }

    private static void Trailing(State s, long from, ByteReader reader)
    {
        if (from >= reader.End)
        {
            return;
        }

        long length = reader.End - from;
        Node data = s.Context.Root.Add(new Node("Trailing Data", from, length, NodeValue.Integer(length, "bytes", "byte")) { Description = Explain.TrailingData });
        s.Findings.Add(Severity.Info, "monkeys-audio.trailing-data", data, _ =>
            $"{Counts.Of(length, "byte", "bytes")} at 0x{from:X} follow the terminating data and belong to no tag; the descriptor does not count them.");
    }

    private static void AddHeaderData(State s, ApeHeader h, ByteReader reader)
    {
        if (h.HeaderDataBytes == 0 || s.HeaderDataAt >= reader.End)
        {
            return;
        }

        long length = Math.Min(h.HeaderDataBytes, reader.End - s.HeaderDataAt);
        Node data = new("WAV Header Data", s.HeaderDataAt, length, NodeValue.Integer(length, "bytes", "byte")) { Description = Explain.HeaderData, Topic = Topics.File };
        string? container = WavHeader.Container(reader, s.HeaderDataAt, length);
        if (container is not null)
        {
            data.Value = $"{Counts.Of(length, "byte", "bytes")}, {container}";
        }

        if (s.Wav is { } wav)
        {
            WavHeaderNodes.AddNodes(s, wav, data, h.Channels);
        }

        if (!h.CreatesWavHeader && container is not null)
        {
            AddFactChunk(s, reader, data, length);
        }

        if (h.CreatesWavHeader)
        {
            s.Findings.Add(Severity.Info, "monkeys-audio.wav-header-unused", data, _ =>
                $"The header flags a WAV header created on decompression, so the SDK ignores the {Counts.Of(length, "byte", "bytes")} of WAV header data stored in the file and writes a header of its own; the analyzer reads no format or channel mask from them.");
        }

        s.AddLeading(data);
    }

    // The fact chunk before the data in a RIFF, RF64 or BW64 header, when it holds lossyWAV's text.
    private static void AddFactChunk(State s, ByteReader reader, Node data, long length)
    {
        try
        {
            byte[] bytes = reader.ReadBytesAt(s.HeaderDataAt, (int)Math.Min(length, 1 << 16));
            if (bytes.Length < 12 || !(bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8) || bytes.AsSpan(0, 4).SequenceEqual("RF64"u8) || bytes.AsSpan(0, 4).SequenceEqual("BW64"u8))
                || !FactText.Find(bytes, 12, out int bodyAt, out int bodyLength) || FactText.Read(bytes.AsSpan(bodyAt, bodyLength)) is not { } text)
            {
                return;
            }

            long chunkAt = s.HeaderDataAt + bodyAt - 8;
            var chunk = new Node("Fact Chunk", chunkAt, 8 + bodyLength) { Description = Explain.WavFactChunk, Topic = Topics.RiffChunks };
            chunk.Add("Chunk ID", chunkAt, 4, "fact", Explain.WavChunkId, Topics.RiffChunks);
            chunk.Add("Chunk Size", chunkAt + 4, 4, NodeValue.Integer(BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(bodyAt - 4)), "bytes", "byte"), Explain.WavChunkSize, Topics.RiffChunks);
            Node node = chunk.Add(text.ToNode(chunkAt + 8, bodyLength));
            data.Add(chunk);
            if (text.ToClaim(node, "fact chunk in the WAV header data") is { } claim)
            {
                s.Context.AddEncoderClaim(claim);
            }
            else
            {
                s.Findings.Add(Severity.Info, "monkeys-audio.header-fact-text-unrecognized", node, _ => FactText.UnrecognizedFinding);
            }
        }
        catch (EndOfStreamException)
        {
        }
    }

    private static void StreamFindings(State s, ApeHeader h)
    {
        if (s.Records.UnlistedFrames > 0)
        {
            long unlisted = s.Records.UnlistedFrames;
            s.Findings.Add(Severity.Info, "monkeys-audio.frames-not-listed", () => Nodes.Unlisted(s.Records), _ =>
                $"The report lists the first {Counts.Number(s.MaxListedFrames)} frames one by one; the {Counts.Of(unlisted, "frame", "frames")} after them are read and checked and shown as one stretch.");
        }

        Summary.Finish(s);
    }

    // The seek table read in chunks, with the 32-bit offsets made 64-bit as the SDK does: an offset below the one before it means the file passed 4 GiB.
    private sealed class SeekReader(ByteReader reader, long at, long count)
    {
        private readonly byte[] _buffer = new byte[SeekChunk * 4];
        private int _inBuffer;
        private int _used;
        private long _read;
        private long _position = at;
        private uint _previous;
        private long _add;

        public long Next()
        {
            if (_used == _inBuffer)
            {
                int take = (int)Math.Min(SeekChunk, count - _read);
                if (take <= 0)
                {
                    return _add + _previous;
                }

                reader.Position = _position;
                reader.Read(_buffer.AsSpan(0, take * 4));
                _position += take * 4L;
                _inBuffer = take;
                _used = 0;
            }

            uint current = BinaryPrimitives.ReadUInt32LittleEndian(_buffer.AsSpan(_used * 4));
            _used++;
            _read++;
            if (current < _previous)
            {
                _add += 1L << 32;
            }

            _previous = current;
            return _add + current;
        }
    }
}
