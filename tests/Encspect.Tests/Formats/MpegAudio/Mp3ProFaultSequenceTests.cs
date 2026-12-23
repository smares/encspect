using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Encspect.Core;
using Encspect.Formats.MpegAudio.Mp3Pro;
using Encspect.Host;
using Xunit.Abstractions;

namespace Encspect.Tests.Formats.MpegAudio;

// Random sequences of stereo and mono frames with faults (docs/design/mp3pro.md, "What is withheld"): every sample that is written and measured must be the undamaged stream's, in each
// channel. The frames are LAME-X's VBR files': each has a header, is coded across frequency and borrows no main data, so any order of them is a stream. MP3PRO_FAULT_SEQUENCES runs more
// sequences than the committed set and MP3PRO_FAULT_REPORT writes what they found to a file.
public class Mp3ProFaultSequenceTests(ITestOutputHelper output)
{
    private const int Frame = 1152;
    private const int Committed = 300;

    // In 16-bit steps. Past a correct span the two decodes nearly always differ by less than 1 (round-off), and most outputs that still depend on a fault by 16 and more; 20,000
    // sequences also hold a few from 8 to 16, among the known differences of docs/plan.md.
    private const double Bound = 8;

    // The first samples of the first measured frame after frames that are not still hold what the last of those processed: the output's delay is part of it.
    private const int CarriedOver = 704;

    private enum Fault { Lost, ElementChecksum, CoreChecksum, LevelOutOfRange }

    private sealed record Source(byte[][] Frames, int[][] Element, bool IsMono);

    private static readonly Lazy<Source> Stereo = new(() => Load("mp3pro/external-lamex-mp3pro-vbr-v2-stereo.mp3", isMono: false));
    private static readonly Lazy<Source> Mono = new(() => Load("mp3pro/external-lamex-mp3pro-vbr-v2-mono.mp3", isMono: true));

    private static Source Load(string name, bool isMono)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/" + name));
        Report report = Analyzer.CreateDefault().Analyze(name, new MemoryStream(data));
        Node audio = report.Root.Children.Single(n => n.Name == "MPEG Audio");
        Node[] frames = audio.Children.Where(n => n.Name == "Frame").ToArray();
        int[][] elements = audio.Children.Single(n => n.Name == "SBR Elements").Children.Where(n => n.Name == "SBR Element")
            .Select(n => (n.Ranges ?? [new ByteRange(n.Offset, n.Length)]).SelectMany(r => Enumerable.Range((int)r.Offset, (int)r.Length)).ToArray()).ToArray();
        var bytes = new List<byte[]>();
        var positions = new List<int[]>();
        foreach (Node frame in frames)
        {
            int[]? element = elements.SingleOrDefault(e => e[0] >= frame.Offset && e[0] < frame.Offset + frame.Length);
            bytes.Add(data.AsSpan((int)frame.Offset, (int)frame.Length).ToArray());
            positions.Add(element is null || element[^1] >= frame.Offset + frame.Length ? [] : [.. element.Select(p => p - (int)frame.Offset)]);
        }

        return new Source([.. bytes], [.. positions], isMono);
    }

    // The element of a frame changed; fixCrc stores the CRC that the changed bits give.
    private static byte[] Change(byte[] frame, int[] positions, bool isMono, bool fixCrc, Action<byte[], SbrFraming> change)
    {
        byte[] result = [.. frame];
        byte[] segment = [.. positions.Select(p => frame[p])];
        change(segment, Mp3ProElement.Frame(segment.AsSpan(0, 4), segment.Length, isMono));
        SbrFraming framing = Mp3ProElement.Frame(segment.AsSpan(0, 4), segment.Length, isMono);
        if (fixCrc && framing.HasElement)
        {
            int computed = Mp3ProElement.Crc(segment, framing).Computed;
            for (int i = 0; i < 7; i++)
            {
                Set(segment, framing.BodyBit + 1 + i, (computed >> (6 - i)) & 1);
            }
        }

        for (int i = 0; i < positions.Length; i++)
        {
            result[positions[i]] = segment[i];
        }

        return result;
    }

    private static int Get(byte[] data, int bit) => (data[bit >> 3] >> (7 - (bit & 7))) & 1;

    private static void Set(byte[] data, int bit, int value) => data[bit >> 3] = (byte)((data[bit >> 3] & ~(0x80 >> (bit & 7))) | (value << (7 - (bit & 7))));

    private static int HeaderBits(byte[] segment, SbrFraming framing)
    {
        var bits = new SbrBits(segment, framing.BodyBit + 8);
        return framing.HasHeader ? Mp3ProElement.ReadHeader(ref bits, framing.IsMono).Bits : 0;
    }

    private static int[] ElementOf(byte[] frame, int[] positions, bool isMono) =>
        positions[..Mp3ProElement.Frame(positions.Take(4).Select(p => frame[p]).ToArray(), positions.Length, isMono).SegmentBytes];

    private static readonly Dictionary<(bool, int), byte[]> Headerless = [];

    // The element without its header: the data after it move up and the element gets shorter by the whole bytes that frees, which leaves every value as it was, since the header in force
    // is the same. The bytes it no longer has are zeros in the frame's ancillary data.
    private static byte[] WithoutHeader(Source source, int frame)
    {
        lock (Headerless)
        {
            if (Headerless.TryGetValue((source.IsMono, frame), out byte[]? found))
            {
                return found;
            }

            int[] positions = source.Element[frame];
            byte[] original = [.. positions.Select(p => source.Frames[frame][p])];
            int header = HeaderBits(original, Mp3ProElement.Frame(original.AsSpan(0, 4), original.Length, source.IsMono));
            foreach (int shorter in new[] { header / 8, (header / 8) + 1, (header / 8) - 1 })
            {
                int length = original.Length - 2 - shorter;
                byte[] candidate = Change(source.Frames[frame], positions, source.IsMono, fixCrc: false, (segment, framing) =>
                {
                    for (int bit = framing.BodyBit + 8; bit < segment.Length * 8; bit++)
                    {
                        Set(segment, bit, bit + header < segment.Length * 8 ? Get(segment, bit + header) : 0);
                    }

                    segment.AsSpan(segment.Length - shorter).Clear();
                    segment[0] = (byte)((segment[0] & 0xD0) | (length >> 4));
                    segment[1] = (byte)((segment[1] & 0x0F) | (length << 4));
                });
                candidate = Change(candidate, positions[..^shorter], source.IsMono, fixCrc: true, (_, _) => { });
                byte[][] stream = [.. source.Frames.Skip(3).Take(8), candidate];
                SbrRecord record = Mp3ProSpanTests.Records([.. stream.SelectMany(f => f)], stream.Length)[^1];
                if (record.Decision == SbrDecision.Decoded && (record.Flags & SbrFlags.CrcFailed) == 0)
                {
                    return Headerless[(source.IsMono, frame)] = candidate;
                }
            }

            return Headerless[(source.IsMono, frame)] = source.Frames[frame];
        }
    }

    // A protected frame of the next bit rate, so that the CRC-16 has room, with a wrong one and the global_gain of a channel changed, which the CRC covers.
    private static byte[] WithFailedCoreChecksum(byte[] frame, bool isMono, int channel)
    {
        int[] rates = [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160];
        int index = (frame[2] >> 4) + 1;
        var result = new byte[(72 * rates[index] * 1000 / 22050) + ((frame[2] >> 1) & 1)];
        frame.AsSpan(0, 4).CopyTo(result);
        result[1] &= 0xFE;
        result[2] = (byte)((result[2] & 0x0F) | (index << 4));
        frame.AsSpan(4).CopyTo(result.AsSpan(6));
        // main_data_begin (8 bits) and the private bits, then per channel 12 bits of part2_3_length, 9 of big_values and 8 of global_gain; a channel's fields are 63 bits.
        int gain = 48 + 8 + (isMono ? 1 : 2) + (channel * 63) + 21;
        Set(result, gain + 3, 1 - Get(result, gain + 3));
        return result;
    }

    private static readonly Dictionary<(bool, int, bool), byte[]?> OutOfRange = [];
    private static readonly int[] Histogram = new int[23];
    private static double CarriedSeen;

    private static string Headers(Source source) => string.Join(" ", source.Frames.Select((f, i) => source.Element[i].Length == 0 ? "none" : Header(f, source.Element[i], source.IsMono)).GroupBy(h => h).Select(g => $"{g.Count()}x[{g.Key}]"));

    private static string Header(byte[] frame, int[] positions, bool isMono)
    {
        byte[] segment = [.. positions.Select(p => frame[p])];
        SbrFraming framing = Mp3ProElement.Frame(segment.AsSpan(0, 4), segment.Length, isMono);
        if (!framing.HasHeader)
        {
            return "no header";
        }

        var bits = new SbrBits(segment, framing.BodyBit + 8);
        return (Mp3ProElement.ReadHeader(ref bits, isMono) with { Bits = 0 }).ToString();
    }

    // The frame with the first bit flip of its element (the CRC stored again) that puts a level out of range, or null where none does.
    private static byte[]? WithLevelOutOfRange(Source source, int frame, bool hasHeader)
    {
        lock (OutOfRange)
        {
            if (!OutOfRange.TryGetValue((source.IsMono, frame, hasHeader), out byte[]? found))
            {
                byte[] intact = hasHeader ? source.Frames[frame] : WithoutHeader(source, frame);
                for (int bit = 36; found is null && bit < 8 * (source.Element[frame].Length - 5) && bit < 200; bit++)
                {
                    int flipped = bit;
                    byte[] changed = Change(intact, hasHeader ? source.Element[frame] : ElementOf(intact, source.Element[frame], source.IsMono), source.IsMono, fixCrc: true, (s, _) => Set(s, flipped, 1 - Get(s, flipped)));
                    byte[][] stream = [.. source.Frames.Skip(1).Take(8), changed];
                    SbrRecord record = Mp3ProSpanTests.Records([.. stream.SelectMany(f => f)], stream.Length)[^1];
                    if (record.KeepsDecoderState)
                    {
                        found = changed;
                    }
                }

                OutOfRange[(source.IsMono, frame, hasHeader)] = found;
            }

            return found;
        }
    }

    private sealed record Sequence(string Name, byte[][] Intact, byte[][] Damaged, int[] LostFrames);

    private static Sequence Build(int seed)
    {
        var random = new Random(seed);
        bool sparse = random.Next(2) == 0;
        int shape = random.Next(10);
        var kinds = new StringBuilder();
        int length = 24 + random.Next(12);
        bool mono = shape == 0;
        while (kinds.Length < length)
        {
            int run = kinds.Length == 0 ? 6 + random.Next(6) : 1 + random.Next(random.Next(3) == 0 ? 8 : 3);
            kinds.Append(mono ? 'M' : 'S', run);
            mono = shape >= 2 ? !mono : mono;
        }

        var at = new SortedDictionary<int, Fault>();
        int faults = 1 + random.Next(2);
        int first = 4 + random.Next(kinds.Length - 10);
        at[first] = (Fault)random.Next(4);
        if (faults == 2)
        {
            at[first + 1 + random.Next(random.Next(2) == 0 ? 3 : 10)] = (Fault)random.Next(4);
        }

        int stereoAt = 3 + random.Next(Stereo.Value.Frames.Length - 60);
        int monoAt = 3 + random.Next(Mono.Value.Frames.Length - 60);
        return Materialize($"seed {seed} {(sparse ? "sparse " : "")}", sparse, kinds.ToString(), at, random, stereoAt, monoAt, int.MaxValue);
    }

    // The sequence a spec describes: a letter per frame, S (stereo) or M (mono), each followed by its fault in brackets where it has one. The stereo frames are the file's from its second on,
    // and from its 41st after a |, the mono frames from the 41st.
    private static Sequence Build(string spec)
    {
        var kinds = new StringBuilder();
        var at = new SortedDictionary<int, Fault>();
        int jump = int.MaxValue;
        foreach (Match match in Regex.Matches(spec, @"\||([SM])(?:\[(\w+)\])?"))
        {
            if (match.Value == "|")
            {
                jump = kinds.Length;
                continue;
            }

            if (match.Groups[2].Success)
            {
                at[kinds.Length] = Enum.Parse<Fault>(match.Groups[2].Value);
            }

            kinds.Append(match.Groups[1].Value);
        }

        return Materialize("", sparse: false, kinds.ToString(), at, new Random(0), stereoAt: 1, monoAt: 40, jump);
    }

    private static Sequence Materialize(string title, bool sparse, string kinds, SortedDictionary<int, Fault> at, Random random, int stereoAt, int monoAt, int jump)
    {
        var intact = new List<byte[]>();
        var damaged = new List<byte[]>();
        var lost = new List<int>();
        var name = new StringBuilder(title);
        for (int i = 0; i < kinds.Length; i++)
        {
            Source source = kinds[i] == 'M' ? Mono.Value : Stereo.Value;
            stereoAt = i == jump ? 40 : stereoAt;
            int k = kinds[i] == 'M' ? monoAt++ : stereoAt++;
            // With sparse headers, a header in the first two frames of each run of one kind (the two kinds' headers differ) and in every seventh frame.
            bool hasHeader = !sparse || i < 2 || kinds[i - 1] != kinds[i] || kinds[i - 2] != kinds[i] || i % 7 == 0;
            byte[] frame = hasHeader ? source.Frames[k] : WithoutHeader(source, k);
            // Where the element could not be rewritten, the frame keeps its header.
            hasHeader |= ReferenceEquals(frame, source.Frames[k]);
            // The element's bytes in this frame, shorter without a header.
            int[] element = hasHeader ? source.Element[k] : ElementOf(frame, source.Element[k], source.IsMono);
            byte[] changed = frame;
            name.Append(kinds[i]);
            if (at.TryGetValue(i, out Fault fault))
            {
                switch (fault)
                {
                    case Fault.Lost:
                        changed = new byte[frame.Length];
                        lost.Add(i);
                        break;
                    case Fault.ElementChecksum:
                        int flip = random.Next(1000);
                        changed = Change(frame, element, source.IsMono, fixCrc: false, (s, framing) =>
                        {
                            int from = framing.BodyBit + 8;
                            int covered = Mp3ProElement.CoveredBits(framing.IsMono, framing.HasHeader, framing.SegmentBits - from);
                            // The next bit that the CRC, which keeps 7 bits of an 8-bit register, shows as changed.
                            for (int bit = 0; bit < covered; bit++)
                            {
                                int at = from + ((flip + bit) % covered);
                                Set(s, at, 1 - Get(s, at));
                                (int stored, int computed) = Mp3ProElement.Crc(s, framing);
                                if (stored != computed)
                                {
                                    break;
                                }

                                Set(s, at, 1 - Get(s, at));
                            }
                        });
                        break;
                    case Fault.CoreChecksum:
                        changed = WithFailedCoreChecksum(frame, source.IsMono, source.IsMono ? 0 : random.Next(2));
                        break;
                    default:
                        changed = WithLevelOutOfRange(source, k, hasHeader) ?? frame;
                        break;
                }

                name.Append('[').Append(fault).Append(']');
            }

            intact.Add(frame);
            damaged.Add(changed);
        }

        return new Sequence(name.ToString(), [.. intact], [.. damaged], [.. lost]);
    }

    // Records the positions a decoder leaves out of the measurements, passing everything on to the host.
    private sealed class RecordingDecoder(IDecoder real, List<(long Position, long Samples)> withheld) : IDecoder
    {
        public string Id => real.Id;

        public long WorkPerInputByte => real.WorkPerInputByte;

        public bool DeclaresChecksums => real.DeclaresChecksums;

        public IFrameDecoder Open(DecodeContext context) => real.Open(new DecodeContext(context.Setup, context.CancellationToken, context.AddFinding, context.DeclareOutput, context.AddWork,
            () => context.LentBuffers, context.Withhold, (position, samples, reason) =>
            {
                withheld.Add((position, samples));
                context.WithholdFromMeasurements(position, samples, reason);
            }));
    }

    private sealed record Decoded(Dictionary<long, float[][]> Blocks, HashSet<long> Unmeasured, long SyncLost);

    private static Decoded Decode(byte[][] frames)
    {
        var sink = new VorbisStreams.RecordingSink();
        var withheld = new List<(long Position, long Samples)>();
        IDecoder[] decoders = [.. DefaultParsers.Decoders.Select(d => d is Encspect.Formats.MpegAudio.Decoding.Mp3ProDecoder ? new RecordingDecoder(new Encspect.Formats.MpegAudio.Decoding.Mp3ProDecoder { ForComparison = true }, withheld) : d)];
        var analyzer = new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats, DefaultParsers.Codecs, decoders);
        Report report = analyzer.Analyze("sequence.mp3", new MemoryStream([.. frames.SelectMany(f => f)]), new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => sink } });
        return new Decoded(sink.Blocks.ToDictionary(b => b.Position, b => b.Channels),
            [.. withheld.SelectMany(w => Enumerable.Range(0, (int)(w.Samples / Frame)).Select(i => w.Position + (i * Frame)))],
            report.Findings.Where(f => f.Code == "mpeg-audio.sync-lost").Sum(f => long.Parse(Regex.Match(f.Message, "for ([0-9]+) bytes").Groups[1].Value, CultureInfo.InvariantCulture)));
    }

    private sealed record Outcome(string? Miss, double Largest, int Unwritten, int Unmeasured, int UnmeasuredWithinBound, double PastSpan)
    {
        public bool Skipped { get; init; }
    }

    private static Outcome Run(Sequence sequence, double carriedBound)
    {
        Decoded expected = Decode(sequence.Intact);
        Decoded actual = Decode(sequence.Damaged);
        // Where the parser loses more than the zeroed frames while it finds the next one, the positions cannot be compared.
        if (actual.SyncLost != sequence.LostFrames.Sum(i => (long)sequence.Intact[i].Length))
        {
            return new Outcome(null, 0, 0, 0, 0, 0) { Skipped = true };
        }

        double largest = 0, pastSpan = 0;
        int unwritten = 0, unmeasured = 0, within = 0;
        string? miss = null;
        int shift = 0;
        // Whether the frame before was not measured: what the last frame processed, and this one still writes first, is then no part of any claim.
        bool afterLeftOut = false;
        var map = new StringBuilder();
        for (int i = 0; i < sequence.Intact.Length; i++)
        {
            if (sequence.LostFrames.Contains(i))
            {
                shift++;
                map.Append('L');
                continue;
            }

            long position = (long)(i - shift) * Frame;
            if (!actual.Blocks.TryGetValue(position, out float[][]? got) || !expected.Blocks.TryGetValue((long)i * Frame, out float[][]? want))
            {
                unwritten++;
                afterLeftOut = true;
                map.Append('-');
                continue;
            }

            double difference = 0;
            for (int c = 0; c < want.Length; c++)
            {
                for (int n = 0; n < Math.Min(want[c].Length, got[c].Length); n++)
                {
                    double apart = Math.Abs(want[c][n] - got[c][n]) * 32768.0;
                    bool inCarry = afterLeftOut && n < CarriedOver && !actual.Unmeasured.Contains(position);
                    CarriedSeen = inCarry ? Math.Max(CarriedSeen, apart) : CarriedSeen;
                    bool carried = inCarry && apart <= carriedBound;
                    difference = Math.Max(difference, carried ? 0 : apart);
                }
            }

            if (actual.Unmeasured.Contains(position))
            {
                unmeasured++;
                afterLeftOut = true;
                within += difference <= Bound ? 1 : 0;
                map.Append(difference <= Bound ? 'x' : 'X');
                continue;
            }

            afterLeftOut = false;
            Histogram[(int)Math.Clamp(Math.Ceiling(Math.Log2(Math.Max(difference, 1.0 / 128))) + 7, 0, 22)]++;
            map.Append(difference <= Bound ? "." : $"!{difference:F0};");
            if (difference <= Bound)
            {
                pastSpan = Math.Max(pastSpan, difference);
            }
            else if (difference > largest)
            {
                largest = difference;
                miss = $"{sequence.Name}: frame {i} differs by {difference:F1}";
            }
        }

        miss = miss is null ? null : miss + " | " + map;

        return new Outcome(miss, largest, unwritten, unmeasured, within, pastSpan);
    }

    // Sequences found by hand, which the random ones are unlikely to hit: two mono frames that depend on a two-channel frame after the damage, and a level out of range right after a lost
    // frame.
    [Theory]
    [InlineData("SSSSSSSSSSSSSSSSSSSS[Lost]|MMMMSMMMMMM")]
    [InlineData("SSSSSSSSSSSSSSSSSSSS[CoreChecksum]|MMMMSMMMMMM")]
    [InlineData("SSSSSSSSSSSSSSSSSSSMM[Lost]M[LevelOutOfRange]MMMMMM")]
    [InlineData("SSSSSSSSSSSSSSSSSSSS[Lost]SS[ElementChecksum]MMMMMMMM")]
    public void Sequences_found_by_hand_withhold_what_depends_on_the_damage(string spec)
    {
        Sequence sequence = Build(spec);
        // Here the carried samples are bounded too: what the fixed decoder leaves there is under 80 steps, and each of these sequences left more than 100 before.
        Outcome outcome = Run(sequence, carriedBound: 100);

        Assert.False(outcome.Skipped);
        Assert.Null(outcome.Miss);
    }

    [Fact]
    public void Every_written_and_measured_sample_of_a_damaged_sequence_is_the_undamaged_one()
    {
        if (int.TryParse(Environment.GetEnvironmentVariable("MP3PRO_FAULT_SEED"), out int one))
        {
            Sequence sequence = Build(one);
            var lines = new List<string> { sequence.Name, Run(sequence, double.PositiveInfinity).Miss ?? "no miss" };
            foreach (byte[][] stream in new[] { sequence.Intact, sequence.Damaged })
            {
                var sink = new VorbisStreams.RecordingSink();
                Report decoded = Analyzer.CreateDefault().Analyze("sequence.mp3", new MemoryStream([.. stream.SelectMany(f => f)]), new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => sink } });
                lines.Add(string.Join("\n", decoded.Findings.Select(f => f.Code + " " + f.Message)));
                lines.Add("blocks " + string.Join(" ", sink.Blocks.Select(b => $"{b.Position / Frame}{(b.Channels[0].Length == Frame ? "" : "/" + b.Channels[0].Length)}")));
                if (!decoded.Root.Children.Any(n => n.Name == "MPEG Audio" && n.Children.Any(c => c.Name == "SBR Elements")))
                {
                    lines.Add("no SBR Elements " + string.Join(",", decoded.Root.Children.Select(n => n.Name + ":" + string.Join("/", n.Children.Select(c => c.Name).Distinct()))) + " " + string.Join(";", decoded.Streams.Select(x => x.Codec + " " + x.SampleRate + " " + x.Channels)));
                    continue;
                }

                SbrRecord[] records = Mp3ProSpanTests.Records([.. stream.SelectMany(f => f)], stream.Length);
                lines.Add(string.Join(" ", records.Select((r, i) => $"{i}:{r.Decision}/{r.Reason}{((r.Flags & SbrFlags.CrcFailed) != 0 ? "/crc" : "")}{((r.Flags & SbrFlags.HasHeader) != 0 ? "/H" : "")}{(r.HasElement ? "" : "-")}")));
            }

            File.WriteAllLines(Environment.GetEnvironmentVariable("MP3PRO_FAULT_REPORT")!, lines);
            return;
        }

        int count = int.TryParse(Environment.GetEnvironmentVariable("MP3PRO_FAULT_SEQUENCES"), out int n) ? n : Committed;
        var outcomes = new Outcome[count];
        Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = 2 }, seed =>
        {
            try
            {
                outcomes[seed] = Run(Build(seed), double.PositiveInfinity);
            }
            catch (Exception e)
            {
                outcomes[seed] = new Outcome($"seed {seed}: {e}".Replace("\n", " | "), 1000, 0, 0, 0, 0);
            }
        });
        string summary = $"{count} sequences, {outcomes.Count(o => o.Miss is not null)} with a miss; past the spans at most {outcomes.Max(o => o.PastSpan):F2}, the smallest miss {outcomes.Where(o => o.Miss is not null).Select(o => o.Largest).DefaultIfEmpty(0).Min():F1}; "
            + $"{outcomes.Count(o => o.Skipped)} skipped; "
            + $"{outcomes.Sum(o => o.Unwritten)} frames not written, {outcomes.Sum(o => o.Unmeasured)} left out of the measurements, {outcomes.Sum(o => o.UnmeasuredWithinBound)} of those within the bound";
        output.WriteLine(summary);
        if (Environment.GetEnvironmentVariable("MP3PRO_FAULT_REPORT") is { } report)
        {
            File.WriteAllLines(report, [summary, Headers(Stereo.Value), Headers(Mono.Value), "differences by power of two from 1/128: " + string.Join(" ", Histogram) + $" carried {CarriedSeen}", .. outcomes.Where(o => o.Miss is not null).Select(o => o.Miss!)]);
        }

        Assert.True(outcomes.All(o => o.Miss is null), summary + "\n" + string.Join("\n", outcomes.Where(o => o.Miss is not null).Take(10).Select(o => o.Miss)));
    }
}
