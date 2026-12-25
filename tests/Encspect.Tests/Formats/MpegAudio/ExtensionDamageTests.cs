using Encspect.Core;
using Encspect.Formats.MpegAudio.Decoding;
using Encspect.Host;
using Xunit.Abstractions;

namespace Encspect.Tests.Formats.MpegAudio;

// One frame of a Layer II pair with an MPEG-2 extension bitstream damaged, in every frame, the first and the last included (docs/design/damaged-units.md): every sample
// that is written and measured must be within 4 LSB of 16 bits of the undamaged pair's. The damage is of the kinds listed in Fault, detected by a checksum, a sync
// word or a length; damage past the bits a CRC covers that leaves those intact is not tested and passes unseen. A case that falls back to the stereo base, or whose
// first frame is no longer the file's, is another stream and is left out. The multilingual channels of a stream are held to the same bound.
public class ExtensionDamageTests(ITestOutputHelper output)
{
    private const int Frame = 1152;
    private const double Bound = 4;

    public enum Fault { BaseZeroed, BaseCut, ExtensionCrc, ExtensionSync, ExtensionCut, Delete1, Delete3, Delete20, Insert1, Insert3, Insert20 }

    private sealed record Decoded(Dictionary<long, float[][]> Blocks, List<(long From, long To)> Unmeasured, List<long> Frames, int Channels);

    private sealed class Recording(IDecoder real, List<(long From, long To)> withheld) : IDecoder
    {
        public string Id => real.Id;

        public long WorkPerInputByte => real.WorkPerInputByte;

        public bool DeclaresChecksums => real.DeclaresChecksums;

        public IFrameDecoder Open(DecodeContext context) => new Frames(real.Open(new DecodeContext(context.Setup, context.CancellationToken, context.AddFinding, context.DeclareOutput,
            context.AddWork, () => context.LentBuffers, context.Withhold, (position, samples, reason) =>
            {
                withheld.Add((position, position + samples));
                context.WithholdFromMeasurements(position, samples, reason);
            })), withheld);

        private sealed class Frames(IFrameDecoder frames, List<(long From, long To)> withheld) : IFrameDecoder
        {
            public int Decode(in CodedFrame frame)
            {
                // The host leaves out a frame that fails its checksum itself.
                if (frame.FailsChecksum)
                {
                    withheld.Add((frame.FirstSample, frame.FirstSample + frame.Samples));
                }

                return frames.Decode(frame);
            }

            public IReadOnlyList<ChecksumResult> Finish(DecodeEnd end) => frames.Finish(end);
        }
    }

    // The frames and the samples of one decoded stream: the main audio's, or with its codec ID the multilingual channels'.
    private static Decoded Decode(byte[] main, byte[]? extension, string codec = "mpeg-audio")
    {
        var sink = new VorbisStreams.RecordingSink();
        var withheld = new List<(long, long)>();
        IDecoder[] decoders = [.. DefaultParsers.Decoders.Select(d => d.Id == codec ? new Recording(d, withheld) : d)];
        var analyzer = new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats, DefaultParsers.Codecs, decoders);
        Report report = analyzer.Analyze("damaged.mp2", new MemoryStream(main), new AnalysisOptions
        {
            Companions = extension is null ? CompanionSource.None : CompanionSource.From(_ => new MemoryStream(extension)),
            Decoding = new DecodeOptions { Output = stream => stream.CodecId == codec ? sink : null },
        });
        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
        Node audio = report.Root.Children.First(n => n.Name == "MPEG Audio");
        List<long> frames = [.. audio.Children.Where(n => n.Name == "Frame").Select(n => n.Offset)];
        return new Decoded(sink.Blocks.ToDictionary(b => b.Position, b => b.Channels), withheld, frames, sink.Blocks.Count == 0 ? 0 : sink.Blocks[0].Channels.Length);
    }

    private static string PathOf(string name) => Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", "extension", name);

    [Theory]
    [MemberData(nameof(Cases))]
    public void Every_measured_sample_of_a_damaged_pair_is_the_undamaged_ones(string name, Fault fault)
    {
        Check(name, fault, "mpeg-audio", Frame);
    }

    public enum Kind { OneInTheBase, SevenWithAnExtension, TwoAtHalfRate }

    [Theory]
    [MemberData(nameof(MultilingualCases))]
    public void Every_measured_multilingual_sample_of_a_damaged_stream_is_the_undamaged_ones(Kind kind, Fault fault)
    {
        (string name, int samples) = kind switch
        {
            Kind.OneInTheBase => ("philips-ml-1", Frame),
            Kind.SevenWithAnExtension => ("philips-ml-7", Frame),
            _ => ("philips-ml-2-half", Frame / 2),
        };
        Check(name, fault, "mpeg-multilingual", samples);
    }

    // Damage in the base allocation moves the multichannel header, which then states anything: it costs its frame, and every other frame is decoded to the same
    // channels, main and multilingual.
    [Theory]
    [InlineData("philips-ml-1.mp2", "mpeg-audio", 700)]
    [InlineData("philips-ml-1.mp2", "mpeg-multilingual", 700)]
    [InlineData("../layer2/external-philips-5-1.mp2", "mpeg-audio", 600)]
    public void A_damaged_base_allocation_costs_its_frame_and_not_the_streams(string name, string codec, int cases)
    {
        byte[] main = File.ReadAllBytes(PathOf(name));
        Decoded intact = Decode(main, null, codec);
        float[][] expected = Whole(intact);
        int frameSamples = expected[0].Length / intact.Frames.Count;
        var random = new Random(1);
        var misses = new List<string>();
        for (int k = 0; k < cases; k++)
        {
            byte[] damaged = [.. main];
            int frame = 1 + random.Next(intact.Frames.Count - 1);
            for (int flips = 1 + random.Next(30); flips > 0; flips--)
            {
                damaged[intact.Frames[frame] + 6 + random.Next(24)] ^= (byte)(1 << random.Next(8));
            }

            Decoded actual = Decode(damaged, null, codec);
            if (actual.Channels != intact.Channels || !actual.Frames.SequenceEqual(intact.Frames))
            {
                // Damage that reaches the header or the frame's length makes another file.
                if (actual.Frames.SequenceEqual(intact.Frames))
                {
                    misses.Add($"case {k}: {actual.Channels} channels");
                }

                continue;
            }

            // After a gap the first block starts inside its frame, so the samples are compared by position.
            long compared = 0;
            foreach ((long position, float[][] got) in actual.Blocks)
            {
                compared += got[0].Length;
                int differing = Enumerable.Range(0, got[0].Length).FirstOrDefault(n =>
                    !actual.Unmeasured.Any(u => position + n >= u.From && position + n < u.To)
                    && got.Where((channel, c) => Math.Abs(channel[n] - expected[c][position + n]) * 32768.0 > Bound).Any(), -1);
                if (differing >= 0)
                {
                    misses.Add($"case {k}: sample {position + differing} differs");
                }
            }

            // The damaged frame and the filter bank's start in the next one, never two whole frames.
            if (expected[0].Length - compared >= 2 * frameSamples)
            {
                misses.Add($"case {k}: {expected[0].Length - compared} samples missing");
            }
        }

        Assert.True(misses.Count == 0, $"{misses.Count} misses: " + string.Join("; ", misses.Take(12)));
    }

    // A decode's samples, channel by channel.
    private static float[][] Whole(Decoded decoded) =>
        [.. Enumerable.Range(0, decoded.Channels).Select(c => decoded.Blocks.OrderBy(block => block.Key).SelectMany(block => block.Value[c]).ToArray())];

    // Without its extension file a stream whose data do not fit the base frames is decoded as its stereo base, and a finding says so.
    [Theory]
    [InlineData("philips-384-192")]
    [InlineData("philips-448-384")]
    public void A_fall_back_to_the_stereo_base_is_reported(string name)
    {
        Report report = Analyzer.CreateDefault().Analyze("test.mp2", new MemoryStream(File.ReadAllBytes(PathOf($"{name}.mp2"))), new AnalysisOptions());

        Assert.Contains(report.Findings, f => f.Code == "mpeg-audio.multichannel-base-only");
        Assert.True(report.Streams[0].Channels > 2);
    }

    private void Check(string name, Fault fault, string codec, int frameSamples)
    {
        byte[] main = File.ReadAllBytes(PathOf($"{name}.mp2"));
        byte[]? extension = File.Exists(PathOf($"{name}-ext.ext")) ? File.ReadAllBytes(PathOf($"{name}-ext.ext")) : null;
        Decoded intact = Decode(main, extension, codec);
        int frames = intact.Frames.Count;
        int baseBytes = main.Length / frames;
        int extensionBytes = (extension?.Length ?? 0) / frames;
        var misses = new List<string>();
        long measured = 0;
        long left = 0;
        Assert.True(intact.Channels > (codec == "mpeg-audio" ? 2 : 0));
        for (int k = 0; k < frames; k++)
        {
            byte[] damagedMain = [.. main];
            byte[] damagedExtension = [.. extension ?? []];
            long removed = 0;
            switch (fault)
            {
                case Fault.BaseZeroed:
                    Array.Clear(damagedMain, k * baseBytes, baseBytes);
                    break;
                case Fault.BaseCut:
                    removed = baseBytes / 2;
                    damagedMain = [.. main[..(((k + 1) * baseBytes) - (int)removed)], .. main[((k + 1) * baseBytes)..]];
                    break;
                case Fault.ExtensionCrc:
                    // A bit of the data the CRC covers.
                    damagedExtension[(k * extensionBytes) + 7] ^= 0x10;
                    break;
                case Fault.ExtensionSync:
                    damagedExtension[k * extensionBytes] = 0;
                    break;
                case Fault.ExtensionCut:
                    damagedExtension = [.. extension![..((k * extensionBytes) + (extensionBytes / 2))], .. extension![((k + 1) * extensionBytes)..]];
                    break;
                case Fault.Delete1 or Fault.Delete3 or Fault.Delete20:
                    // Bytes lost inside the frame, near its start, in its middle or near its end, in turn.
                    int count = fault == Fault.Delete1 ? 1 : fault == Fault.Delete3 ? 3 : 20;
                    int at = (k * extensionBytes) + (k % 3 == 0 ? 8 : k % 3 == 1 ? extensionBytes / 2 : extensionBytes - count - 2);
                    damagedExtension = [.. extension![..at], .. extension![(at + count)..]];
                    break;
                case Fault.Insert1 or Fault.Insert3 or Fault.Insert20:
                    // Bytes gained inside the frame: past what the CRC covers, near its end, or in its middle, in turn.
                    int added = fault == Fault.Insert1 ? 1 : fault == Fault.Insert3 ? 3 : 20;
                    int into = (k * extensionBytes) + (k % 3 == 0 ? 24 : k % 3 == 1 ? extensionBytes / 2 : extensionBytes - 2);
                    damagedExtension = [.. extension![..into], .. new byte[added], .. extension![into..]];
                    break;
            }

            Decoded actual = Decode(damagedMain, extension is null ? null : damagedExtension, codec);
            // Where the count of lost frames is unknown, or the pairs may be shifted, the stereo base is decoded, which is another stream.
            if (actual.Channels != intact.Channels || actual.Frames[0] != 0 || actual.Frames.Count < 2 || actual.Blocks.Count == 0)
            {
                continue;
            }

            for (int j = 0; j < actual.Frames.Count; j++)
            {
                long offset = actual.Frames[j];
                int i = intact.Frames.IndexOf(offset < (k + 1) * baseBytes - removed ? offset : offset + removed);
                if (i < 0)
                {
                    continue;
                }

                if (!actual.Blocks.TryGetValue((long)j * frameSamples, out float[][]? got) || !intact.Blocks.TryGetValue((long)i * frameSamples, out float[][]? want))
                {
                    left += frameSamples;
                    continue;
                }

                for (int n = 0; n < frameSamples; n++)
                {
                    long position = ((long)j * frameSamples) + n;
                    if (actual.Unmeasured.Any(u => position >= u.From && position < u.To))
                    {
                        left++;
                        continue;
                    }

                    measured++;
                    for (int c = 0; c < got.Length; c++)
                    {
                        double d = Math.Abs(got[c][n] - want[c][n]) * 32768.0;
                        if (d > Bound)
                        {
                            misses.Add($"frame {k} damaged: frame {i} channel {c} differs by {d:F0} LSB at {n}");
                            n = frameSamples;
                            break;
                        }
                    }
                }
            }
        }

        output.WriteLine($"{measured} samples measured, {left} left out");
        Assert.True(measured > 0);
        Assert.True(left > 0);
        Assert.True(misses.Count == 0, $"{misses.Count} misses: " + string.Join("; ", misses.Take(12)));
    }

    public static TheoryData<Kind, Fault> MultilingualCases()
    {
        var cases = new TheoryData<Kind, Fault>();
        foreach (Kind kind in Enum.GetValues<Kind>())
        {
            // A stream without an extension bitstream has no extension to damage.
            foreach (Fault fault in Enum.GetValues<Fault>().Where(f => kind != Kind.OneInTheBase || f is Fault.BaseZeroed or Fault.BaseCut))
            {
                cases.Add(kind, fault);
            }
        }

        return cases;
    }

    public static TheoryData<string, Fault> Cases()
    {
        var cases = new TheoryData<string, Fault>();
        foreach (string name in new[] { "philips-448-384", "philips-384-192" })
        {
            foreach (Fault fault in Enum.GetValues<Fault>())
            {
                cases.Add(name, fault);
            }
        }

        return cases;
    }
}
