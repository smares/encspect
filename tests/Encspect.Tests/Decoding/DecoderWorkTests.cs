using System.Buffers.Binary;
using System.Diagnostics;
using Encspect.Core;
using Encspect.Formats.Ac3.Decoding;
using Encspect.Formats.Flac;
using Encspect.Formats.Flac.Decoding;
using Encspect.Formats.MonkeysAudio.Decoding;
using Encspect.Formats.MpegAudio.Decoding;
using Encspect.Formats.Musepack.Decoding;
using Encspect.Formats.Opus.Decoding;
using Encspect.Formats.Speex.Decoding;
using Encspect.Formats.Tak.Decoding.Lossless;
using Encspect.Formats.Tta.Decoding;
using Encspect.Formats.Vorbis.Decoding;
using Encspect.Formats.WavPack.Decoding;
using Encspect.Host;
using Encspect.Tests.Formats.TrueHd;
using Encspect.Tests.Host;
using Xunit.Abstractions;
using TrueHdDecoder = Encspect.Formats.TrueHd.Decoding.TrueHdDecoder;

namespace Encspect.Tests.Decoding;

// Holds every decoder to the time per work unit that the budget's bounds assume (docs/design/decoders.md, "How a decoder that
// under-reports is caught"). A decoder charges the work it does (DecodeContext.AddWork); if it charges too little for a stage, a crafted file
// that asks for that stage costs far more time than the bound allows. The floor of the charge catches only a missing per-sample charge, so
// this is the test that catches a forgotten pass, tap or byte, for the cases it includes.
//
//   - What is timed is decoding alone: the analysis with decoding on minus the analysis with it off, in the same round, so the time of the
//     parse and the walk (very different between a FLAC reference with a large structure pass and a WavPack block of 8 bytes) is out.
//     For FLAC the "off" run is a run with a hollow decoder (it charges the fixed work and does nothing else): the parser lends its buffers and
//     the walk stores into them in both, so a faster walk cannot inflate the difference (the second speed pass in docs/design/decoders.md).
//   - A wrapper around the real decoder sums the units it charges, so the report is the real one.
//   - A round runs the reference off, the reference on, the case off and the case on, five rounds, and the time of a run is the median of
//     the rounds' differences; the case's time per unit may be at most twice the reference's, and decoding must be at least a fifth of the
//     case's analysis with decoding on, so a case the parse dominates cannot pass on a difference of two noisy numbers.
//   - The reference is FLAC frames of 4,096 samples of 16-bit stereo with linear predictors of order 8 (the shape of flac level 5), whose
//     content is pinned: a residual of a fixed-seed pseudo-random signal of about 7 bits, Rice parameter 6, no escapes.
//   - The absolute time per unit of the reference and of each case is printed, so that the history of the runs shows slow drift.
//   - A case that fails means a weight is too low; the fix is the weight, not the factor.
//
// It runs alone (the ComplexityTests collection) and only in the nightly run (the trait), which takes about 5 minutes per platform; a pull
// request and a push to main exclude it with the filter Category!=Nightly (scripts/ci/changes.py).
[Collection(nameof(ComplexityTests))]
[Trait("Category", "Nightly")]
public sealed class DecoderWorkTests(ITestOutputHelper output, DecoderWorkTests.CaseCache cache) : IClassFixture<DecoderWorkTests.CaseCache>
{
    // The built inputs (about 200 MB together) are kept for the cases of one run of the class and released with it, not for the life of the process.
    public sealed class CaseCache : IDisposable
    {
        public void Dispose()
        {
            lock (Built)
            {
                Built.Clear();
            }
        }
    }

    // Each run is sized to charge about this many units, about 0.3 s at 0.6 ns a unit.
    internal const long Target = 1L << 29;

    private const int Rounds = 5;

    // A case that comes near the factor is fixed by raising the charge of the stage it undercharges and measuring again, never by raising the factor.
    private const double Factor = 2.0;

    private const double MinimumDecodingShare = 0.2;

    public static TheoryData<string> CaseNames()
    {
        var data = new TheoryData<string>();
        foreach (string name in Cases.Keys)
        {
            data.Add(name);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void ATimePerUnitWithinTwiceTheFlacReferences(string name)
    {
        GC.KeepAlive(cache);
        Case work = Cases[name]();
        Case reference = Cases["flac-reference"]();

        // Over the factor, the median of three measurements counts: a shared runner that slows down for some seconds spoils one of them,
        // and a weight that is too low is over in most.
        Measurement result = MeasureAndWrite(name, reference, work);
        if (result.Ratio > Factor)
        {
            Measurement[] all = [result, MeasureAndWrite(name, reference, work), MeasureAndWrite(name, reference, work)];
            result = all.OrderBy(m => m.Ratio).ElementAt(1);
        }

        Assert.True(result.Case.Units > Target / 8, $"The case charged only {result.Case.Units:N0} units.");
        // A case whose whole analysis, the parse included, stays within the factor needs no share: clearing the output of muted blocks takes
        // about 3 ms on some machines, less than the parse's own noise.
        Assert.True(result.Case.Share >= MinimumDecodingShare || result.Case.AnalysisNanosecondsPerUnit <= Factor * result.Reference.NanosecondsPerUnit, $"Decoding is only {result.Case.Share:P0} of the analysis with decoding on, so the parse dominates the figure.");
        Assert.True(result.Ratio <= Factor, $"The case takes {result.Case.NanosecondsPerUnit:F3} ns a unit against the reference's {result.Reference.NanosecondsPerUnit:F3}: {result.Ratio:F2} times, at most {Factor} are allowed. A weight is too low.");
    }

    // The charge of the reference itself is what the shape of its frames says, so the case that every other is compared with is not itself
    // a free-running figure: 24 units a sample of each channel (16 and the 8 taps), 4,096 samples a frame.
    [Fact]
    public void TheReferenceChargesWhatItsFramesSay()
    {
        Case reference = Cases["flac-reference"]();

        (_, long units, Report report) = Run(reference, decode: true);

        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed" or "decode.limit");
        Assert.Equal(0, units % (4096 * 2 * 24));
        Assert.InRange(units, Target * 0.9, Target * 1.1);
    }

    // One round of the FLAC reference: its time per work unit, decoding less the hollow decoder's, for MeasurementWorkTests to take beside each of
    // its cases in the same round (a load that comes and goes then moves both). The built reference stays until ReleaseReference.
    internal static double ReferenceRoundNanosecondsPerUnit()
    {
        Case reference = Cases["flac-reference"]();
        (double off, _, _) = Run(reference, decode: true, isHollow: true);
        (double on, long units, _) = Run(reference, decode: true);
        return (on - off) * 1e9 / units;
    }

    internal static void ReleaseReference()
    {
        lock (Built)
        {
            Built.Clear();
        }
    }

    // ----- The measurement -----

    private sealed record Case(string Name, byte[] Data, bool LendsBuffers = true, Func<IDecoder>? Decoder = null, byte[]? Companion = null);

    private readonly record struct Figures(double Seconds, long Units)
    {
        public double NanosecondsPerUnit => Seconds * 1e9 / Units;

        // The whole analysis with decoding on, the parse included.
        public double AnalysisSeconds { get; init; }

        public double AnalysisNanosecondsPerUnit => AnalysisSeconds * 1e9 / Units;

        public double Share => Seconds / AnalysisSeconds;
    }

    private sealed record Measurement(Figures Case, Figures Reference)
    {
        public double Ratio => Case.NanosecondsPerUnit / Reference.NanosecondsPerUnit;
    }

    // The decoder of a FLAC case in the run that stands for "decoding off": it charges the fixed work of every sample, as the host requires, and
    // does nothing else, so the parser lends its buffers and the walk stores into them as it does when the decoder works.
    private sealed class HollowDecoder(IDecoder real) : IDecoder
    {
        public string Id => real.Id;

        public long WorkPerInputByte => real.WorkPerInputByte;

        public bool DeclaresChecksums => real.DeclaresChecksums;

        public IFrameDecoder Open(DecodeContext context) => new Frames(context);

        private sealed class Frames(DecodeContext context) : IFrameDecoder
        {
            public int Decode(in CodedFrame frame)
            {
                context.AddWork(DecodeWork.ForSample(CanonicalPcm.BytesPerSample(context.Setup.BitsPerSample)) * context.Setup.Channels * frame.Samples);
                return frame.Samples;
            }

            public IReadOnlyList<ChecksumResult> Finish(DecodeEnd end) => [];
        }
    }

    private static (double Seconds, long Units, Report Report) Run(Case work, bool decode, bool isHollow = false)
    {
        IDecoder real = work.Decoder?.Invoke() ?? DecoderOf(work.Name);
        var counting = new CountingDecoder(isHollow ? new HollowDecoder(real) : real);
        IEnumerable<IFormatParser> formats = DefaultParsers.Formats.Select(p => p is FlacParser && !work.LendsBuffers ? new FlacParser { LendsBuffers = false } : p);
        var analyzer = new Analyzer(DefaultParsers.Tags, formats, DefaultParsers.Codecs, [counting]);
        // A decoder with no checksum decodes only for a front end that wants the samples: the sink of a PCM case takes them and does nothing.
        var options = new AnalysisOptions
        {
            Decoding = decode ? new DecodeOptions { MaxWork = long.MaxValue, Output = real.DeclaresChecksums ? null : _ => new NullSink() } : null,
            Companions = work.Companion is { } companion ? CompanionSource.From(_ => new MemoryStream(companion, writable: false)) : CompanionSource.None,
        };
        using var stream = new MemoryStream(work.Data, writable: false);

        long start = Stopwatch.GetTimestamp();
        Report report = analyzer.Analyze(work.Name + ExtensionOf(work.Name), stream, options);
        double seconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
        return (seconds, counting.Units, report);
    }

    internal sealed class NullSink : IPcmSink
    {
        public void Write(PcmBlock block)
        {
        }

        public void End(long samples)
        {
        }
    }

    private static IDecoder DecoderOf(string name) => name switch
    {
        _ when name.StartsWith("pcm", StringComparison.Ordinal) => new Encspect.Formats.Wav.Decoding.PcmDecoder(),
        _ when name.StartsWith("adpcm", StringComparison.Ordinal) => new Encspect.Formats.Wav.Decoding.AdpcmDecoder(),
        _ when name.StartsWith("gsm610", StringComparison.Ordinal) => new Encspect.Formats.Wav.Decoding.Gsm610Decoder(),
        _ when name.StartsWith("flac", StringComparison.Ordinal) => new FlacDecoder(),
        _ when name.StartsWith("alac", StringComparison.Ordinal) => new Encspect.Formats.Alac.Decoding.AlacDecoder(),
        _ when name.StartsWith("monkeys-audio", StringComparison.Ordinal) => new MonkeysAudioDecoder(),
        _ when name.StartsWith("tta", StringComparison.Ordinal) => new TtaDecoder(),
        _ when name.StartsWith("tak", StringComparison.Ordinal) => new TakDecoder(),
        _ when name.StartsWith("mpeg", StringComparison.Ordinal) => new MpegDecoder(),
        _ when name.StartsWith("mp3pro", StringComparison.Ordinal) => new Mp3ProDecoder(),
        _ when name.StartsWith("mp3v", StringComparison.Ordinal) => new PlusVDecoder(),
        _ when name.StartsWith("mp3hd", StringComparison.Ordinal) => new Encspect.Formats.MpegAudio.Decoding.Lossless.Mp3HdDecoder(),
        _ when name.StartsWith("mp3surround", StringComparison.Ordinal) => new SurroundDecoder(),
        _ when name.StartsWith("vorbis", StringComparison.Ordinal) => new VorbisDecoder(),
        _ when name.StartsWith("opus", StringComparison.Ordinal) => new OpusDecoder(),
        _ when name.StartsWith("musepack", StringComparison.Ordinal) => new MusepackDecoder(),
        _ when name.StartsWith("speex", StringComparison.Ordinal) => new SpeexDecoder(),
        _ when name.StartsWith("dts-xll", StringComparison.Ordinal) => new Encspect.Formats.Dts.Decoding.Lossless.XllDecoder(),
        _ when name.StartsWith("dts", StringComparison.Ordinal) => new Encspect.Formats.Dts.Decoding.DtsDecoder(),
        _ when name.StartsWith("ac3", StringComparison.Ordinal) => new Ac3Decoder(),
        _ when name.StartsWith("eac3", StringComparison.Ordinal) => new Eac3Decoder(),
        _ when name.StartsWith("aac", StringComparison.Ordinal) => new Encspect.Formats.Aac.Decoding.AacDecoder(),
        _ when name.StartsWith("usac", StringComparison.Ordinal) => new Encspect.Formats.Aac.Decoding.UsacDecoder(),
        _ when name.StartsWith("wma-voice", StringComparison.Ordinal) => new Encspect.Formats.Wma.Decoding.WmaVoiceDecoder(),
        _ when name.StartsWith("wma-lossless", StringComparison.Ordinal) => new Encspect.Formats.Wma.Decoding.Lossless.WmaLosslessDecoder(),
        _ when name.StartsWith("wma-pro", StringComparison.Ordinal) => new Encspect.Formats.Wma.Decoding.WmaProDecoder(),
        _ when name.StartsWith("wma", StringComparison.Ordinal) => new Encspect.Formats.Wma.Decoding.WmaStandardDecoder(),
        _ when name.StartsWith("truehd", StringComparison.Ordinal) => TrueHdDecoder.TrueHd,
        _ when name.StartsWith("mlp", StringComparison.Ordinal) => TrueHdDecoder.Mlp,
        _ => new WavPackDecoder(),
    };

    private static string ExtensionOf(string name) => name switch
    {
        _ when name.StartsWith("flac", StringComparison.Ordinal) => ".flac",
        _ when name.StartsWith("alac", StringComparison.Ordinal) => ".m4a",
        _ when name.StartsWith("monkeys-audio", StringComparison.Ordinal) => ".ape",
        _ when name.StartsWith("tta-matroska", StringComparison.Ordinal) => ".mka",
        _ when name.StartsWith("tta", StringComparison.Ordinal) => ".tta",
        _ when name.StartsWith("tak", StringComparison.Ordinal) => ".tak",
        _ when name.StartsWith("mpeg-layer2", StringComparison.Ordinal) => ".mp2",
        _ when name.StartsWith("mpeg-layer1", StringComparison.Ordinal) => ".mp1",
        _ when name.StartsWith("mpeg", StringComparison.Ordinal) || name.StartsWith("mp3pro", StringComparison.Ordinal) || name.StartsWith("mp3v", StringComparison.Ordinal) || name.StartsWith("mp3surround", StringComparison.Ordinal) => ".mp3",
        _ when name.StartsWith("vorbis", StringComparison.Ordinal) => ".ogg",
        _ when name.StartsWith("opus", StringComparison.Ordinal) => ".opus",
        _ when name.StartsWith("musepack", StringComparison.Ordinal) => ".mpc",
        _ when name.StartsWith("speex", StringComparison.Ordinal) => ".spx",
        _ when name.StartsWith("dts", StringComparison.Ordinal) => ".dts",
        _ when name.StartsWith("ac3", StringComparison.Ordinal) => ".ac3",
        _ when name.StartsWith("eac3", StringComparison.Ordinal) => ".eac3",
        _ when name.StartsWith("aac", StringComparison.Ordinal) => ".aac",
        _ when name.StartsWith("usac", StringComparison.Ordinal) => ".m4a",
        _ when name.StartsWith("wma", StringComparison.Ordinal) => ".wma",
        _ when name.StartsWith("truehd", StringComparison.Ordinal) => ".thd",
        _ when name.StartsWith("mlp", StringComparison.Ordinal) => ".mlp",
        _ when name.StartsWith("adpcm-ima4", StringComparison.Ordinal) => ".aifc",
        _ when name.StartsWith("adpcm", StringComparison.Ordinal) || name.StartsWith("gsm610", StringComparison.Ordinal) => ".wav",
        _ when name.StartsWith("pcm-aiff", StringComparison.Ordinal) => ".aiff",
        _ when name.StartsWith("pcm", StringComparison.Ordinal) => ".wav",
        _ => ".wv",
    };

    private Measurement MeasureAndWrite(string name, Case reference, Case work)
    {
        Measurement result = Measure(reference, work);
        output.WriteLine($"{name}: {result.Case.NanosecondsPerUnit:F3} ns a unit over {result.Case.Units:N0} units; the reference {result.Reference.NanosecondsPerUnit:F3} ns over {result.Reference.Units:N0}; ratio {result.Ratio:F2}; decoding {result.Case.Share:P0} of the analysis with decoding on");
        return result;
    }

    private static Measurement Measure(Case reference, Case work)
    {
        // One analysis of each for the JIT and the caches, then the rounds.
        Run(reference, decode: true);
        Run(work, decode: true);

        var referenceDiffs = new List<double>();
        var caseDiffs = new List<double>();
        var caseOns = new List<double>();
        long referenceUnits = 0, caseUnits = 0;
        for (int round = 0; round < Rounds; round++)
        {
            GC.Collect();
            (double referenceOff, _, _) = Run(reference, decode: true, isHollow: true);
            (double referenceOn, long referenceCharged, Report referenceReport) = Run(reference, decode: true);
            (double caseOff, _, _) = IsFlac(work) ? Run(work, decode: true, isHollow: true) : Run(work, decode: false);
            (double caseOn, long caseCharged, Report caseReport) = Run(work, decode: true);

            Assert.DoesNotContain(referenceReport.Findings, f => f.Code is "parse.failed" or "decode.failed" or "decode.limit");
            Assert.DoesNotContain(caseReport.Findings, f => f.Code is "parse.failed" or "decode.failed" or "decode.limit");
            referenceDiffs.Add(referenceOn - referenceOff);
            caseDiffs.Add(caseOn - caseOff);
            caseOns.Add(caseOn);
            referenceUnits = referenceCharged;
            caseUnits = caseCharged;
        }

        double caseDiff = Median(caseDiffs);
        return new Measurement(
            new Figures(caseDiff, caseUnits) { AnalysisSeconds = Median(caseOns) },
            new Figures(Median(referenceDiffs), referenceUnits));
    }

    private static bool IsFlac(Case work) => work.LendsBuffers && work.Name.StartsWith("flac", StringComparison.Ordinal);

    private static double Median(List<double> values)
    {
        double[] sorted = [.. values.Order()];
        return sorted[sorted.Length / 2];
    }

    // ----- The cases -----

    private static readonly Dictionary<string, Func<Case>> Cases = BuildCases();

    private static readonly Dictionary<string, Case> Built = [];

    private static Dictionary<string, Func<Case>> BuildCases()
    {
        var cases = new Dictionary<string, Func<Case>>();

        void Add(string name, Func<Case> build) => cases[name] = () =>
        {
            lock (Built)
            {
                if (!Built.TryGetValue(name, out Case? built))
                {
                    Built[name] = built = build();
                }

                return built;
            }
        };

        // FLAC. The reference first.
        Add("flac-reference", () => new Case("flac-reference", FlacCases.Reference()));
        Add("flac-constant-8-channels-32-bits", () => new Case("flac-constant-8-channels-32-bits", FlacCases.Constant8Channels32Bits()));
        Add("flac-verbatim-32-bits", () => new Case("flac-verbatim-32-bits", FlacCases.Verbatim32Bits()));
        Add("flac-order-32-in-64-bits", () => new Case("flac-order-32-in-64-bits", FlacCases.Order32In64Bits()));
        Add("flac-fixed-order-4", () => new Case("flac-fixed-order-4", FlacCases.FixedOrder4()));
        Add("flac-not-walked-escapes-and-long-unary-codes", () => new Case("flac-not-walked-escapes-and-long-unary-codes", FlacCases.EscapesAndLongUnaryCodes(), LendsBuffers: false));

        // Monkey's Audio: every level, the widest samples, the flagged frames, and the cheapest symbol. Each case repeats the frames an encoder wrote.
        foreach ((string label, string file) in new[]
        {
            ("fast", "external-level-fast-16-stereo.ape"),
            ("normal", "external-level-normal-16-stereo.ape"),
            ("high", "external-level-high-16-stereo.ape"),
            ("extra-high", "external-level-extra-high-16-stereo.ape"),
            ("insane", "external-level-insane-16-stereo.ape"),
            ("insane-mono-8-bit", "external-insane-8-mono.ape"),
            ("insane-24-bit", "external-insane-24-stereo.ape"),
            // A frame of the full 1,179,648 samples that the highest level uses: the frame of 24-bit audio is held in memory until its CRC has passed.
            ("insane-24-bit-full-frames", "external-full-frame-insane-24-mono.ape"),
            ("insane-32-bit", "external-insane-32-stereo.ape"),
            ("insane-pseudo-stereo", "external-pseudo-stereo-insane.ape"),
            ("insane-cheapest-symbol", "external-quiet-insane.ape"),
            ("normal-6-channels", "external-normal-16-5.1.ape"),
            ("normal-24-bit-8-channels", "external-normal-24-7.1.ape"),
            ("normal-float", "external-normal-float-stereo.ape"),
        })
        {
            Add("monkeys-audio-" + label, () => new Case("monkeys-audio-" + label, MonkeysAudioCases.Repeated(file)));
        }

        // TTA: each depth and channel count the fixtures hold, the loudest noise (the longest codes), silence (the cheapest code, one bit a sample) and 24 bits at the
        // highest rate. Each case repeats the first frame an encoder wrote.
        foreach ((string label, string file) in new[]
        {
            ("16-stereo", "external-16-stereo.tta"),
            ("16-mono", "external-16-mono.tta"),
            ("16-loud-noise", "external-libtta-16-loud-noise.tta"),
            ("16-silent", "external-16-silent.tta"),
            ("24-stereo", "external-24-stereo.tta"),
            ("24-mono-192000", "external-192000-mono.tta"),
            ("8-stereo", "external-8-stereo.tta"),
            ("16-8-channels", "external-16-8ch.tta"),
        })
        {
            Add("tta-" + label, () => new Case("tta-" + label, TtaCases.Repeated(file)));
        }

        // TAK: prediction orders 32, 64 and 256 (the taps), the filter of the stereo decorrelation, noise in six channels, 24 bits, 8 bits, and silence, which takes a few
        // bytes for the most samples (frames of 16,384 samples of six channels at 96,000 Hz). Each case repeats one frame the test-side encoder wrote.
        foreach ((string label, int sizeType, int channels, string kind, TakEncoder.Settings settings) in new (string, int, int, string, TakEncoder.Settings)[]
        {
            ("16-stereo-order-32", 4, 2, "sine", new() { Rate = 44100, OrderIndex = 5, Prediction = 1, Subframes = 1, DifferenceOrder = 1, WastedBits = 0, StereoMode = 3 }),
            ("16-stereo-order-256", 4, 2, "sine", new() { Rate = 44100, OrderIndex = 14, Prediction = 1, Subframes = 1, DifferenceOrder = 1, WastedBits = 0, StereoMode = 3 }),
            ("16-stereo-filter", 4, 2, "sine", new() { Rate = 44100, OrderIndex = 3, Prediction = 1, Subframes = 2, WastedBits = 0, StereoMode = 6, LongFilter = true }),
            ("24-stereo-order-64", 4, 2, "sine", new() { Rate = 44100, Bits = 24, OrderIndex = 7, Prediction = 1, Subframes = 1, WastedBits = 0 }),
            ("8-mono", 4, 1, "sine", new() { Rate = 44100, Bits = 8, OrderIndex = 8, Prediction = 1, Subframes = 2, WastedBits = 0 }),
            ("16-mono-silence", 4, 1, "silence", new() { Rate = 44100 }),
            ("16-6-channels-silence", 6, 6, "silence", new() { Rate = 96000, Codec = 4 }),
            ("24-6-channels-noise", 4, 6, "noise", new() { Rate = 44100, Codec = 4, Bits = 24, Prediction = 0.5, WastedBits = 0 }),
        })
        {
            Add("tak-" + label, () => new Case("tak-" + label, TakCases.Repeated(settings, sizeType, channels, kind)));
        }

        // MPEG audio: the shapes of the worst frames the stages cost (short blocks with intensity stereo at the smallest frames, one granule in MPEG-2 and 2.5, free format,
        // Layers I and II) and silence. Each case repeats the whole file of an encoder, which continues as one stream.
        foreach ((string label, string file) in new[]
        {
            ("layer3-stereo-music", "external-lame-stereo-music.mp3"),
            ("layer3-joint-music", "external-lame-joint-music.mp3"),
            ("layer3-short-blocks", "external-blade-stereo.mp3"),
            ("layer3-intensity-and-mid-side-mpeg2", "external-xing-mpeg2.mp3"),
            ("layer3-mpeg2-mono", "external-lame-mpeg2-mono.mp3"),
            ("layer3-mpeg25-mono", "external-lame-mpeg25-mono.mp3"),
            ("layer3-free-format", "external-lame-free-format.mp3"),
            ("layer3-silent", "external-shine-silence.mp3"),
            ("layer2-stereo", "external-twolame-music.mp2"),
            ("layer2-multichannel", "layer2/external-mctoolame-5-1-music.mp2"),
            ("layer1-stereo", "external-xing-layer1.mp1"),
            ("layer3-de-emphasis", "emphasis/derived-lame-cbr128-no-info-5015.mp3"),
            ("layer1-de-emphasis", "emphasis/layer1-steps-32k-stereo-5015.mp1"),
        })
        {
            Add("mpeg-" + label, () => new Case("mpeg-" + label, MpegCases.Repeated(file)));
        }

        // MPEG-2 multichannel with an extension bitstream: every frame's side information continues in the second file, which the parser joins for the decoder.
        Add("mpeg-layer2-extension", () =>
        {
            byte[] main = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", "extension", "philips-384-192.mp2"));
            byte[] extension = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", "extension", "philips-384-192-ext.ext"));
            int copies = MpegCases.Repeated("extension/philips-384-192.mp2", Target / 3).Length / main.Length;
            return new Case("mpeg-layer2-extension", Unpooled.Repeat(main, copies), Companion: Unpooled.Repeat(extension, copies));
        });

        // Seven multilingual channels at the full rate, the most a stream states, which continue in the extension bitstream; only their decoder is registered.
        Add("mpeg-layer2-multilingual-7-channels", () =>
        {
            byte[] main = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", "extension", "philips-ml-7.mp2"));
            byte[] extension = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio", "extension", "philips-ml-7-ext.ext"));
            int copies = MpegCases.Repeated("extension/philips-ml-7.mp2", Target / 3).Length / main.Length;
            return new Case("mpeg-layer2-multilingual-7-channels", Unpooled.Repeat(main, copies), Companion: Unpooled.Repeat(extension, copies), Decoder: () => new MultilingualDecoder());
        });

        // mp3PRO: a stereo stream and a mono core with the pseudo-stereo, each repeated whole as one stream; the decoder counts the core stage and its own.
        foreach ((string label, string file) in new[]
        {
            ("stereo", "sample-kit/external-nero-rom-mp3pro-cbr64.mp3"),
            ("pseudo-stereo", "mp3pro/external-musicmatch10-mp3pro-48k-cbr32.mp3"),
        })
        {
            Add("mp3pro-" + label, () => new Case("mp3pro-" + label, MpegCases.Repeated(file, decoder: () => new Mp3ProDecoder()), Decoder: () => new Mp3ProDecoder()));
        }

        // mp3HD: the frames of one encode many times over, behind one tag.
        Add("mp3hd-stereo", () => new Case("mp3hd-stereo", Mp3HdBuilder.Repeated(16),
            Decoder: () => new Encspect.Formats.MpegAudio.Decoding.Lossless.Mp3HdDecoder()));

        // MP3+V: a half-rate stereo stream, which the decoder upsamples, and a full-rate one.
        foreach ((string label, string file) in new[]
        {
            ("half-rate", "mp3v/external-plusv-44k-stereo-cbr64.mp3"),
            ("full-rate", "mp3v/external-plusv-44k-full-rate.mp3"),
        })
        {
            Add("mp3v-" + label, () => new Case("mp3v-" + label, MpegCases.Repeated(file, decoder: () => new PlusVDecoder()), Decoder: () => new PlusVDecoder()));
        }

        // MP3 Surround: a stereo downmix with an element in every frame, decoded to six channels.
        Add("mp3surround-5-1", () => new Case("mp3surround-5-1", MpegCases.Repeated("mp3-surround/external-mp3sx-lame-v2-xing.mp3", decoder: () => new SurroundDecoder()), Decoder: () => new SurroundDecoder()));

        // Musepack SV8: stereo at the standard profile and at the highest (the largest resolutions, 36 samples in 14 bits), mono, noise substitution, 32 and 48 kHz. Each case repeats the audio packets of an encoder's file in one stream whose header states no length.
        foreach ((string label, string file) in new[]
        {
            ("standard", "external-mpcenc-standard.mpc"),
            ("braindead", "external-mpcenc-braindead.mpc"),
            ("mono", "external-mpcenc-telephone-mono.mpc"),
            ("noise", "external-mpcenc-pns.mpc"),
            ("insane-32k", "external-mpcenc-insane-32k.mpc"),
            ("radio-48k", "external-mpcenc-radio-48k.mpc"),
        })
        {
            Add("musepack-" + label, () => new Case("musepack-" + label, MusepackCases.Repeated(file)));
        }

        // DTS core: FFmpeg's encoder files (Huffman codes and plain quantizers, mono to 5.1 with the LFE channel, from 8 to 48 kHz) and the hand-built files with transient modes, joint intensity
        // coding and sum/difference decoding, and a 6.1 file with XCh. Each case repeats the whole file as one stream; frames with prediction or vector quantization are not decoded.
        foreach ((string label, string file) in new[]
        {
            ("mono-8k", "external-ffmpeg-mono-8k-64k.dts"),
            ("stereo-44k", "external-ffmpeg-stereo-44k-256k.dts"),
            ("surround-51", "external-ffmpeg-5.1-48k-768k.dts"),
            ("reconstruct-stereo", "subframes-reconstruct-stereo.dts"),
            ("reconstruct-surround-51", "subframes-reconstruct-five-one.dts"),
            ("surround-61-xch", "xch-coded.dts"),
            ("surround-51-x96", "x96-coded-highres.dts"),
            ("surround-51-xbr", "xbr-coded.dts"),
        })
        {
            Add("dts-" + label, () => new Case("dts-" + label, DtsCases.Repeated(file)));
        }

        // The lossless extension of DTS-HD (docs/design/dts-xll-decoding.md, "Work units and bounds"): silence in eight channels, which takes the fewest bytes a sample, adaptive
        // predictors of the order 15 in eight channels, and decorrelated pairs with least significant parts.
        foreach ((string label, string file) in new[]
        {
            ("silence", "xll-coded/silence-7-1.dts"),
            ("order-15", "xll-coded/order-15-7-1.dts"),
            ("pairs-lsb", "xll-coded/pairs-lsb-7-1.dts"),
            ("core-5-1", "xll-coded/core-residual-5-1.dts"),
            ("core-7-1", "xll-coded/core-residual-downmix.dts"),
            ("two-bands", "xll-coded/two-bands-predicted.dts"),
        })
        {
            Add("dts-xll-" + label, () => new Case("dts-xll-" + label, DtsCases.Repeated(file, decoder: () => new Encspect.Formats.Dts.Decoding.Lossless.XllDecoder())));
        }

        // Vorbis: stereo and mono music, 5.1, high quality, long blocks of 8,192 samples (the stereo file with its long block size raised, which its floors then do not fit but still
        // decode) and silence. Each case repeats the audio packets of an encoder's file in one stream.
        foreach ((string label, string file, int blockExponent) in new[]
        {
            ("stereo-music", "external-oggenc-q5.ogg", 0),
            ("mono-music", "external-oggenc-mono.ogg", 0),
            ("surround-51", "external-oggenc-51.ogg", 0),
            ("stereo-q10", "external-oggenc-q10.ogg", 0),
            ("blocks-of-8192", "external-oggenc-q5.ogg", 13),
            ("silent", "vorbis-minimal-mono.ogg", 0),
        })
        {
            Add("vorbis-" + label, () => new Case("vorbis-" + label, VorbisCases.Repeated(file, blockExponent)));
        }

        // AC-3: stereo with coupling and rematrixing, 5.1 from two encoders, block switching, mono, a variable bitrate at 32 kHz and a stream of frames with no mantissa bits (silence). Each case
        // repeats the whole file of an encoder, which continues as one stream.
        foreach ((string label, string file) in new[]
        {
            ("stereo-192k", "external-ffmpeg-stereo-192k.ac3"),
            ("surround-51-ffmpeg", "external-ffmpeg-5.1-448k.ac3"),
            ("surround-51-aften", "external-aften-5.1-448k.ac3"),
            ("block-switching", "external-aften-stereo-192k-blocksw.ac3"),
            ("mono-96k", "external-ffmpeg-mono-96k.ac3"),
            ("stereo-32k-320k", "external-ffmpeg-stereo-32k-320k.ac3"),
            ("silent", "coding-ac3-stereo.ac3"),
        })
        {
            Add("ac3-" + label, () => new Case("ac3-" + label, Ac3Cases.Repeated(file)));
        }

        // AAC LC, Main and LTP: music in stereo from FAAC and FDK AAC, mono from Microsoft's encoder, the hand-built files that code every tool (every codebook, noise substitution, TNS, pulses,
        // short windows, mid/side and intensity stereo), silence, and HE-AAC (SBR in stereo and mono, with parametric stereo from two encoders and hand-built with phase differences and mixing procedure Rb, and a stream of many envelope shapes), then Main in stereo from FFmpeg, prediction in every band
        // of a stereo pair, and long-term prediction in both channels and with TNS.
        // Each case repeats the ADTS frames of a file in one stream.
        foreach ((string label, string file) in new[]
        {
            ("stereo-faac", "faac-2.2-adts.aac"),
            ("stereo-fdk", "apple/apple-passthru-adts-from-fdkaac-m4a.aac"),
            ("mono-96k", "sample-kit/external-ms-aac-mono-96k-adts.aac"),
            ("tools-mono", "adts/windows.aac"),
            ("tools-stereo", "adts/stereo.aac"),
            ("intensity-and-noise", "adts/intensity-noise.aac"),
            ("silent", "adts/cbr.aac"),
            ("he-stereo", "fdkaac-he-adts.aac"),
            ("he-mono", "faac-2.2-he-mono-adts.aac"),
            ("he-v2", "fdkaac-he-v2-adts.aac"),
            ("he-v2-apple", "apple-hev2-adts-cbr-st44.aac"),
            ("he-v2-phase", "adts/ps-phase.aac"),
            ("he-envelopes", "adts/sbr-fixvar-resolutions.aac"),
            ("main-stereo", "ffmpeg-main-no-noise.aac"),
            ("main-prediction-every-band", "adts/main-prediction-reset-cycle.aac"),
            ("ltp-both-channels", "adts/ltp-lags.aac"),
            ("ltp-tns-noise", "adts/ltp-tns-noise.aac"),
            ("coupling-dependent", "adts/coupling-dependent-before-tns-pce.aac"),
            ("coupling-independent", "adts/coupling-independent-pce.aac"),
            ("coupling-targets", "adts/coupling-targets-pce.aac"),
        })
        {
            Add("aac-" + label, () => new Case("aac-" + label, AacCases.Repeated(file)));
        }

        // Extended HE-AAC's frequency domain core: libxaac's encoder in stereo with complex prediction, noise filling and TNS (1,024 and 768 lines), mono, exhale's stereo, a pair of short windows, eSBR at the ratio 2:1 (mono, stereo and the harmonic transposer), 8:3 and 4:1 (stereo with the harmonic transposer), a file whose configuration enables PVC (the encoder codes bs_pvc_mode 0 in every frame it decodes and mode 3 in the others, which are withheld, so no PVC mode 1 or 2 runs: the case holds the eSBR path of a PVC configuration, and the conformance stream `eSbr_1_c4_Pvc_0x12`, which decodes PVC, is measured in docs/design/usac.md, decision 5),
        // a stream of silence (the hand-built units code zero bits), a pair with MPEG Surround 2-1-2 of stereoConfigIndex 3 (the same silence, with the SBR after the upmix, which `mps212-sbr-after-upmix` charges) and, for the linear prediction domain core, the crafted file usac-lpd-tcx.m4a (three units of one TCX frame of 1,024 lines each, which the walk reads to the last byte: a crafted file because no committed encoder output holds that core, and its units are the TCX path with a spectrum that is nearly all zero lines, so the charge per line is held by the lines it charges and not by a coded spectrum). Each case repeats the access units of the MP4 file.
        foreach ((string label, string folder, string file) in new[]
        {
            ("fd-stereo", "aac", "xaac-fd-1024.m4a"),
            ("fd-768", "aac", "xaac-fd-768.m4a"),
            ("fd-mono", "aac", "xaac-fd-mono.m4a"),
            ("fd-exhale", "aac", "exhale.m4a"),
            ("fd-silent", "mp4", "xhe-aac-exhale-layout.m4a"),
            ("esbr-mono", "aac", "exhale-sbr.m4a"),
            ("esbr-stereo", "aac", "xaac-random-access.m4a"),
            ("esbr-harmonic", "aac", "xaac-esbr-2-1.m4a"),
            ("esbr-8-3", "aac", "xaac-esbr-8-3.m4a"),
            ("esbr-4-1", "aac", "xaac-esbr-4-1.m4a"),
            ("mps212-residual", "aac", "xaac-mps212.m4a"),
            ("mps212-sbr-after-upmix", "mp4", "xhe-aac-mps212-sbr-after-upmix.m4a"),
            ("esbr-pvc-mode-0", "aac", "xaac-esbr-pvc-mode3.m4a"),
            ("lpd-tcx", "mp4", "usac-lpd-tcx.m4a"),
            ("lpd-acelp", "aac", "xaac-lpd.m4a"),
            ("lpd-switched", "aac", "xaac-switched.m4a"),
        })
        {
            Add("usac-" + label, () => new Case("usac-" + label, AacCases.RepeatedMp4(file, Target, folder, isUsac: true)));
        }

        // ER AAC LC, LTP and LD, and AAC LC, LTP and HE-AAC with frames of 960 samples: the hand-built MP4 files that code every tool (virtual codebooks, RVLC with escapes, reordered spectral data, in pairs with a common window and in
        // mono, long-term prediction with ltp_lag_update), whose access units are repeated in one track.
        foreach ((string label, string file) in new[]
        {
            ("er-lc-pair-all-tools", "er-lc-pair-all-tools.m4a"),
            ("er-ltp-pair-all-tools", "er-ltp-pair-all-tools.m4a"),
            ("er-ld-512-pair-all-tools", "er-ld-512-pair-all-tools.m4a"),
            ("er-ld-480-all-tools", "er-ld-480-all-tools.m4a"),
            ("he-downsampled", "sbr-downsampled.m4a"),
            ("eld", "eld.m4a"),
            ("eld-sbr-stereo", "eld-sbr-stereo.m4a"),
            ("eld-sbr-480", "eld-sbr-mono-480.m4a"),
            ("lc-960-pair", "lc-960-pair.m4a"),
            ("ltp-960", "ltp-960.m4a"),
            ("sbr-960", "sbr-960-stereo.m4a"),
            ("ps-960", "ps-960.m4a"),
            ("er-ltp-960-pair-all-tools", "er-ltp-960-pair-all-tools.m4a"),
        })
        {
            Add("aac-" + label, () => new Case("aac-" + label, AacCases.RepeatedMp4(file)));
        }

        // ER AAC ELD with low delay SBR and MPEG Surround: the file of Apple's AudioConverter, whose access units are repeated in one track.
        Add("aac-eld-sbr-mps", () => new Case("aac-eld-sbr-mps", AacCases.RepeatedMp4("apple-aacg-m4a-dual-b32-st44.m4a", folder: "aac")));

        // WMA versions 1 and 2: stereo of ffmpeg's encoder (one block to a frame, with noise substitution at 32 kbit/s and without at 128), Microsoft's encoder (variable block
        // lengths and exponent reuse; mono, stereo, 22.05 kHz at the lowest rate and 48 kHz at the highest). Each case repeats the media objects of a file in one stream.
        foreach ((string label, string file) in new[]
        {
            ("stereo-ffmpeg-128k", "external-ffmpeg-wmav2-stereo-44k-128k.wma"),
            ("stereo-ffmpeg-noise-32k", "external-ffmpeg-wmav2-stereo-44k-32k.wma"),
            ("mono-ffmpeg-version1", "external-ffmpeg-wmav1-mono-22k-24k.wma"),
            ("stereo-windows-128k", "external-windows-wma92-cbr-stereo-44k-128.wma"),
            ("stereo-windows-noise-32k", "external-windows-wma92-cbr-stereo-44k-32-sdk.wma"),
            ("stereo-windows-22k-20k", "external-windows-wma92-cbr-stereo-22k-20-sdk.wma"),
            ("mono-windows-48k", "external-windows-wma92-cbr-mono-44k-48.wma"),
            ("stereo-windows-48k", "external-windows-wma92-cbr-stereo-48k-128.wma"),
        })
        {
            Add("wma-" + label, () => new Case("wma-" + label, WmaCases.Repeated(file)));
        }

        // WMA Voice: Microsoft's encoder at 4, 5 and 8 kbit/s (8 kHz, the window pulses and the pulse sets of the low rates, 10 LSPs) and 16 kbit/s (16 kHz, 16 LSPs), the speech and the tones.
        foreach ((string label, string file) in new[]
        {
            ("4k-speech", "external-windows-wmavoice-cbr-mono-8k-4-speech.wma"),
            ("5k-tones", "external-windows-wmavoice-cbr-mono-8k-5.wma"),
            ("8k-speech", "external-windows-wmavoice-cbr-mono-8k-8-speech.wma"),
            ("16k-speech", "external-windows-wmavoice-cbr-mono-16k-16-speech.wma"),
        })
        {
            Add("wma-voice-" + label, () => new Case("wma-voice-" + label, WmaCases.Repeated(file)));
        }

        // WMA Lossless: Microsoft's encoder, stereo at 16 and 24 bits and 5.1 at 24 bits, each file's media objects repeated in one stream.
        foreach ((string label, string file) in new[]
        {
            ("stereo-16", "external-windows-wma92lossless-stereo-44k-16.wma"),
            ("stereo-24", "external-windows-wma92lossless-stereo-44k-24.wma"),
            ("surround-24", "external-windows-wma92lossless-5.1-48k-24.wma"),
        })
        {
            Add("wma-lossless-" + label, () => new Case("wma-lossless-" + label, WmaCases.Repeated(file)));
        }

        // WMA Lossless's costly filters, which no fixture has: built streams of one seekable subframe a frame at the filters' initial coefficients, with cascaded filters of order 256
        // (one, and eight in every channel), the multichannel filter of order 32, both together, and the multichannel filter over six channels.
        foreach ((string label, int channels, LosslessFilterStream.Filters filters) in new[]
        {
            ("cascaded-1x256", 2, new LosslessFilterStream.Filters(1, 256)),
            ("cascaded-8x256", 2, new LosslessFilterStream.Filters(8, 256)),
            ("multichannel-32", 2, new LosslessFilterStream.Filters(1, 8, 32)),
            ("cascaded-8x256-multichannel-32", 2, new LosslessFilterStream.Filters(8, 256, 32)),
            ("multichannel-32-surround", 6, new LosslessFilterStream.Filters(1, 8, 32)),
        })
        {
            Add("wma-lossless-" + label, () => new Case("wma-lossless-" + label, WmaCases.Crafted(channels, filters)));
        }

        // WMA Professional: Microsoft's encoder, stereo at 64 and 384 kbit/s and quality 10 (the most coefficient codes a byte), 5.1 at 384 kbit/s and quality 50.
        foreach ((string label, string file) in new[]
        {
            ("stereo-128k", "external-windows-wma10pro-cbr-stereo-44k-128.wma"),
            ("stereo-384k", "external-windows-wma10pro-cbr-stereo-44k-384-sdk.wma"),
            ("stereo-q10", "external-windows-wma10pro-vbr-stereo-44k-q10.wma"),
            ("stereo-64k-layer", "external-windows-wma10pro-cbr-stereo-44k-64.wma"),
            ("stereo-32k", "external-windows-wma10pro-cbr-32k-mbands.wma"),
            ("surround-384k", "external-windows-wma10pro-cbr-5.1-48k-384.wma"),
            ("surround-q50", "external-windows-wma10pro-vbr-5.1-48k-q50.wma"),
        })
        {
            Add("wma-pro-" + label, () => new Case("wma-pro-" + label, WmaCases.Repeated(file)));
        }

        // E-AC-3: 5.1 and stereo from FFmpeg's encoder (no tools beyond coupling), and the hand-built files with the adaptive hybrid transform, spectral extension and enhanced
        // coupling, whose bins all carry mantissa bits (so the transforms and the tools run in full). Each case repeats the whole file as one stream.
        foreach ((string label, string file) in new[]
        {
            ("surround-51-ffmpeg", "external-ffmpeg-eac3-5.1-256k.eac3"),
            ("stereo-ffmpeg", "external-ffmpeg-eac3-stereo-96k.eac3"),
            ("aht", "eac3-signal-aht.eac3"),
            ("spectral-extension", "eac3-signal-spx.eac3"),
            ("enhanced-coupling", "eac3-signal-ecpl.eac3"),
            ("silent", "coupling.eac3"),
        })
        {
            Add("eac3-" + label, () => new Case("eac3-" + label, Ac3Cases.Repeated(file)));
        }

        // Opus: SILK speech, CELT music at 96 kbps and in 5 ms frames, 5.1, mono at 24 kbps, hybrid, and ambisonics of order 1 and order 3 with the stereo pair (family 3: 18 channels, 18 decoded channels and a matrix of 324 coefficients), and a matrix of 171 by 171 coefficients over 171 mono streams, which dominates the work. Each case repeats the audio packets of an encoder's file in one stream.
        foreach ((string label, string file) in new[]
        {
            ("speech", "external-opusenc-speech.opus"),
            ("music", "external-opusenc-96.opus"),
            ("music-5ms", "external-opusenc-music-5ms.opus"),
            ("surround-51", "external-opusenc-51.opus"),
            ("mono-24", "external-opusenc-24-mono.opus"),
            ("ffmpeg", "external-ffmpeg-libopus.opus"),
            ("hybrid-20ms", "external-libopus-stereo-hybrid-20ms.opus"),
            ("ambisonics-o1", "external-libopus-ambisonics-o1.opus"),
            ("ambisonics-o3-stereo", "external-libopus-ambisonics-o3-stereo.opus"),
            ("ambisonics-matrix-171", "opus-ambisonics-family-3-dense.opus"),
        })
        {
            Add("opus-" + label, () => new Case("opus-" + label, OpusCases.Repeated(file)));
        }

        // Opus packets of 120 ms (the longest a packet holds: six hybrid frames of 20 ms, or two SILK frames of 60 ms, the frames of the fixtures repeated in one packet) and a stream of
        // CELT frames that code silence (the silence flag set by the first byte of the range coder's data).
        // Speex: narrowband submode 5 (submode 7, narrowband's largest, is timed only under ultra-wideband), wideband with submode 6 under submode 3, ultra-wideband with submode 7
        // under submode 3 and a layer of submode 1, the cheapest (narrowband at 6 kbps, the wideband layer without excitation), a variable bitrate stream with discontinuous
        // transmission and stereo. Each case
        // repeats the audio packets of an encoder's file in one stream.
        foreach ((string label, string file) in new[]
        {
            ("nb-15k", "external-speexenc-nb.spx"),
            ("nb-6k", "external-speexenc-nb-q2.spx"),
            ("nb-vbr-dtx", "external-speexenc-nb-vbr-dtx.spx"),
            ("wb-28k", "external-speexenc-wb.spx"),
            ("wb-12k", "external-speexenc-wb-q4.spx"),
            ("wb-stereo", "external-speexenc-wb-stereo.spx"),
            ("uwb-36k", "external-speexenc-uwb.spx"),
            ("uwb-vbr", "external-speexenc-uwb-vbr-q10.spx"),
        })
        {
            Add("speex-" + label, () => new Case("speex-" + label, SpeexCases.Repeated(file)));
        }

        Add("opus-hybrid-120ms", () => new Case("opus-hybrid-120ms", OpusCases.Repeated(OpusCases.Packed("external-libopus-stereo-hybrid-20ms.opus", 6))));
        Add("opus-silk-120ms", () => new Case("opus-silk-120ms", OpusCases.Repeated(OpusCases.Packed("external-libopus-stereo-silk-60ms-fec.opus", 2))));
        Add("opus-silent", () => new Case("opus-silent", OpusCases.Repeated(OpusCases.Silent("external-opusenc-96.opus"))));

        // Vorbis in 255 channels, the most a stream has, in blocks of 8,192 samples: 255 overlaps and spectra of 4,096 floats leave the cache that the stereo case stays in.
        Add("vorbis-255-channels-blocks-of-8192", () => new Case("vorbis-255-channels-blocks-of-8192", VorbisCases.Repeated(VorbisCases.WideChannels())));

        // TTA in Matroska without the header (as FFmpeg and mkvmerge store it): the parser counts the last frame's codes, the decoder takes the track's figures.
        Add("tta-matroska-silent-stereo", () => new Case("tta-matroska-silent-stereo", TtaCases.MatroskaSilence(2)));
        Add("tta-matroska-music-stereo", () => new Case("tta-matroska-music-stereo", TtaCases.Matroska("external-16-stereo.tta")));

        // Monkey's Audio before version 3.93, whose decoder is another (Old/UnMACOld.cpp): each bit coding (the Rice coding up to 3.85, from 3.86, with the overflow cap
        // of 3.89, the range coder of 3.90 to 3.92) at the level whose predictor costs the most, and every predictor. Each case repeats the first frame of a fixture, a
        // whole frame of the version.
        foreach ((string label, string file) in new[]
        {
            ("old-rice-3.81-high-mono", "legacy-3810-high-16-mono.ape"),
            ("old-rice-3.84-normal-8-bit", "legacy-3840-normal-8-stereo.ape"),
            ("old-rice-3.84-extra-high", "legacy-3840-extra-high-16-stereo-frames.ape"),
            ("old-rice-3.86-normal", "legacy-3860-normal-16-stereo-frames.ape"),
            ("old-rice-3.88-fast-spikes", "legacy-3880-fast-16-stereo-spikes.ape"),
            ("old-rice-3.89-normal-spikes", "legacy-3890-normal-16-stereo-spikes.ape"),
            ("old-range-3.91-normal", "legacy-3910-normal-16-stereo-frames.ape"),
            ("old-range-3.92-extra-high", "legacy-3920-extra-high-16-stereo-frames.ape"),
        })
        {
            Add("monkeys-audio-" + label, () => new Case("monkeys-audio-" + label, MonkeysAudioCases.RepeatedOld(file)));
        }

        // A frame of 73,728 samples flagged silent codes nothing and is charged the fixed work of its samples and the silent frames' share, as in the later versions.
        Add("monkeys-audio-old-range-3.92-silent-frames", () => new Case("monkeys-audio-old-range-3.92-silent-frames", MonkeysAudioCases.RepeatedOld("legacy-3920-extra-high-16-stereo-silent-then-tone.ape")));

        // Frames flagged silent charge the fixed work of their samples and no more, at the level whose coded frames cost the most.
        // A frame above the cap on held samples is decoded twice, without output and then to the sink, each pass charged (the cap lowered to 0 reaches it with a small file).
        Add("monkeys-audio-above-cap-insane-16-bit", () => new Case("monkeys-audio-above-cap-insane-16-bit", MonkeysAudioCases.Repeated("external-level-insane-16-stereo.ape"), Decoder: () => new MonkeysAudioDecoder(0)));
        // A frame of a width the retry never held is now held (the copy into the held samples) until its CRC is known.
        Add("monkeys-audio-held-16-bit-full-frames", () => new Case("monkeys-audio-held-16-bit-full-frames", MonkeysAudioCases.Repeated("external-level-insane-16-stereo.ape")));
        Add("monkeys-audio-insane-silent-frames", () => new Case("monkeys-audio-insane-silent-frames", MonkeysAudioCases.Repeated("external-silent-stereo.ape", level: 5000)));

        // WavPack: the crafted worst cases, all 16 decorrelation passes.
        Add("wavpack-term-17-zero-run", () => new Case("wavpack-term-17-zero-run", WavPackCases.ZeroRuns(terms: [17], channels: 1)));
        Add("wavpack-term-17", () => new Case("wavpack-term-17", WavPackCases.Passes([17], channels: 2)));
        Add("wavpack-term-18", () => new Case("wavpack-term-18", WavPackCases.Passes([18], channels: 2)));
        Add("wavpack-terms-1-to-8", () => new Case("wavpack-terms-1-to-8", WavPackCases.Passes([1, 2, 3, 4, 5, 6, 7, 8], channels: 2)));
        Add("wavpack-terms-minus-1-to-minus-3", () => new Case("wavpack-terms-minus-1-to-minus-3", WavPackCases.Passes([-1, -2, -3], channels: 2)));
        Add("wavpack-terms-mono", () => new Case("wavpack-terms-mono", WavPackCases.Passes([1, 2, 3, 4, 5, 6, 7, 8, 17, 18], channels: 1)));
        Add("wavpack-hybrid-error-limit-search", () => new Case("wavpack-hybrid-error-limit-search", WavPackCases.HybridSearch()));
        Add("wavpack-floats-shift-31-exponent-255", () => new Case("wavpack-floats-shift-31-exponent-255", WavPackCases.CraftedFloats()));
        Add("wavpack-muted-blocks", () => new Case("wavpack-muted-blocks", WavPackCases.MutedBlocks()));
        Add("wavpack-wide-set", () => new Case("wavpack-wide-set", WavPackCases.WideSet()));
        Add("wavpack-legacy-high-stereo", () => new Case("wavpack-legacy-high-stereo", WavPackCases.LegacyNoise("external-wv340-high.wv", 1 << 20)));
        Add("wavpack-legacy-high-zero-runs", () => new Case("wavpack-legacy-high-zero-runs", WavPackCases.LegacyZeroRuns("external-wv340-high.wv", 1 << 20)));
        Add("wavpack-legacy-lossless-24-stereo", () => new Case("wavpack-legacy-lossless-24-stereo", WavPackCases.LegacyNoise("external-wv340-lossless-24-stereo.wv")));
        Add("wavpack-legacy-hybrid-mono", () => new Case("wavpack-legacy-hybrid-mono", WavPackCases.LegacyNoise("external-wv340-hybrid-320-mono.wv")));

        // A version 3 hybrid file decoded with its correction bitstream: the header of a pair's main file and noise for both bitstreams, so the decoder reads a correction
        // for every word until the data ends.
        foreach ((string label, string file) in new[] { ("stereo", "external-wv397-hybrid-320-correction.wv"), ("mono", "external-wv340-hybrid-320-mono.wv") })
        {
            Add("wavpack-legacy-pair-" + label, () => new Case("wavpack-legacy-pair-" + label, WavPackCases.LegacyNoise(file, 4 << 20), Companion: WavPackCases.Noise(new Random(11), 4 << 20)));
        }

        Add("wavpack-sets-that-never-complete", () => new Case("wavpack-sets-that-never-complete", WavPackCases.SetsThatNeverComplete()));
        Add("wavpack-many-small-dsd-blocks", () => new Case("wavpack-many-small-dsd-blocks", WavPackCases.SmallDsdBlocks()));
        Add("wavpack-dsd-fast-5-history-bits", () => new Case("wavpack-dsd-fast-5-history-bits", WavPackCases.DsdFast()));

        // WavPack with few passes, so that the work of a sample is not hidden by 16 passes: the cases that hold the 16 units a PCM sample.
        Add("wavpack-0-passes-8-bit-zero-run", () => new Case("wavpack-0-passes-8-bit-zero-run", WavPackCases.FewPasses(0, 1)));
        Add("wavpack-0-passes-16-bit-zero-run", () => new Case("wavpack-0-passes-16-bit-zero-run", WavPackCases.FewPasses(0, 2)));
        Add("wavpack-0-passes-32-bit-zero-run", () => new Case("wavpack-0-passes-32-bit-zero-run", WavPackCases.FewPasses(0, 4)));
        Add("wavpack-1-pass-8-bit-zero-run", () => new Case("wavpack-1-pass-8-bit-zero-run", WavPackCases.FewPasses(1, 1)));
        Add("wavpack-1-pass-16-bit-zero-run", () => new Case("wavpack-1-pass-16-bit-zero-run", WavPackCases.FewPasses(1, 2)));
        Add("wavpack-1-pass-32-bit-zero-run", () => new Case("wavpack-1-pass-32-bit-zero-run", WavPackCases.FewPasses(1, 4)));

        // WavPack: the committed fixtures the encoder wrote, repeated block for block.
        foreach ((string label, string file) in new[]
        {
            ("floats", "external-lossless-float-stereo-md5.wv"),
            ("32-bit-integers", "external-lossless-32-stereo-md5.wv"),
            ("24-bit-integers", "external-lossless-24-stereo-md5.wv"),
            ("dsd-high", "external-dsd-64-high-md5.wv"),
            ("dsd-fast", "external-dsd-64-md5.wv"),
            ("hybrid-b22", "external-hybrid-b22.wv"),
            ("hybrid-b2", "external-hybrid-b2.wv"),
            ("mode-fast", "external-mode-fast.wv"),
            ("mode-very-high", "external-mode-very-high.wv"),
            ("mode-extra-6", "external-mode-extra-6.wv"),
        })
        {
            Add("wavpack-fixture-" + label, () => new Case("wavpack-fixture-" + label, WavPackCases.Repeated(file)));
        }

        // WavPack hybrid files decoded with their correction files: the sample-by-sample path of the hybrid lossless decoding, with and without noise shaping,
        // the extra bits of 32-bit integers, floats, mono and stereo.
        foreach ((string label, string file) in new[]
        {
            ("b4-stereo", "external-hybrid-b4-correction"),
            ("b4-maximum", "external-hybrid-b4-maximum"),
            ("mono-b3", "external-hybrid-mono-b3-correction"),
            ("24-bit-b8", "external-hybrid-24-b8-correction"),
            ("32-bit-b12", "external-hybrid-32-b12-correction"),
            ("float-b8", "external-hybrid-float-b8-correction"),
        })
        {
            Add("wavpack-pair-" + label, () =>
            {
                (byte[] main, byte[] companion) = WavPackCases.RepeatedPair(file + ".wv", file + "-wvc.wvc");
                return new Case("wavpack-pair-" + label, main, Companion: companion);
            });
        }

        // TrueHD and MLP: the encoder's fixtures repeated, and crafted units of the stages' worst cases (192 kHz, 160 samples a unit).
        foreach ((string label, string file) in new[]
        {
            ("fixture-stereo-192k", "external-truehd-stereo-192k-24.thd"),
            ("fixture-51-48k", "external-truehd-51-48k-24.thd"),
            ("fixture-51-96k", "external-truehd-51-96k-24.thd"),
            ("fixture-cholesky", "external-truehd-51-48k-24-cholesky.thd"),
            ("fixture-mono-48k", "external-truehd-mono-48k-16.thd"),
        })
        {
            Add("truehd-" + label, () => new Case("truehd-" + label, TrueHdCases.Repeated(file)));
        }

        Add("mlp-fixture-51-48k", () => new Case("mlp-fixture-51-48k", TrueHdCases.Repeated("external-mlp-51-48k-24.mlp")));
        Add("mlp-fixture-stereo-192k", () => new Case("mlp-fixture-stereo-192k", TrueHdCases.Repeated("external-mlp-stereo-192k-24.mlp")));
        Add("truehd-crafted-no-filters-no-matrices", () => new Case("truehd-crafted-no-filters-no-matrices", TrueHdCases.Crafted(0, 0, 0)));
        Add("truehd-crafted-fir-8", () => new Case("truehd-crafted-fir-8", TrueHdCases.Crafted(8, 0, 0)));
        Add("truehd-crafted-fir-4-iir-4", () => new Case("truehd-crafted-fir-4-iir-4", TrueHdCases.Crafted(4, 4, 0)));
        Add("truehd-crafted-8-matrices", () => new Case("truehd-crafted-8-matrices", TrueHdCases.Crafted(0, 0, 8)));
        Add("truehd-crafted-fir-4-iir-4-8-matrices", () => new Case("truehd-crafted-fir-4-iir-4-8-matrices", TrueHdCases.Crafted(4, 4, 8)));

        // ALAC: the frames the encoders wrote, repeated: 16, 24 and 32 bits (shifted bytes), eight channels, and noise that fills the residuals.
        foreach ((string label, string file) in new[]
        {
            ("fixture-16-stereo", "external-alacconvert-16-stereo.m4a"),
            ("fixture-24-stereo", "external-alacconvert-24-stereo.m4a"),
            ("fixture-32-stereo", "external-alacconvert-32-stereo.m4a"),
            ("fixture-16-8-channels", "external-alacconvert-16-8ch.m4a"),
            ("fixture-16-loud-noise", "external-alacconvert-16-loud-noise.m4a"),
            ("fixture-ffmpeg-16-stereo", "external-ffmpeg-16-stereo.m4a"),
            ("fixture-ffmpeg-order-20", "external-ffmpeg-16-stereo-order-20.m4a"),
            ("order-30-shift-15-full-adaptation", "built-stereo-16-order-30-shift-15-ramp.m4a"),
        })
        {
            Add("alac-" + label, () => new Case("alac-" + label, AlacCases.Repeated(file)));
        }

        // PCM: the samples of a WAV or AIFF file unpacked, one case of integers (16-bit little-endian, and 24-bit big-endian, which takes the three-byte path with
        // the swap), one of floats and one of A-law, each of pseudo-random bytes so that no path is cheaper for its content.
        Add("pcm-integers-16-bit-stereo", () => new Case("pcm-integers-16-bit-stereo", PcmCases.Wav(tag: 1, channels: 2, bits: 16)));
        Add("pcm-aiff-integers-24-bit-6-channels", () => new Case("pcm-aiff-integers-24-bit-6-channels", PcmCases.Aiff(channels: 6, bits: 24)));
        Add("pcm-floats-32-bit-stereo", () => new Case("pcm-floats-32-bit-stereo", PcmCases.Wav(tag: 3, channels: 2, bits: 32)));
        Add("pcm-floats-64-bit-mono", () => new Case("pcm-floats-64-bit-mono", PcmCases.Wav(tag: 3, channels: 1, bits: 64)));
        Add("pcm-a-law-mono", () => new Case("pcm-a-law-mono", PcmCases.Wav(tag: 6, channels: 1, bits: 8)));

        // ADPCM and GSM 6.10: blocks of random codes behind valid headers.
        Add("adpcm-ms-stereo", () => new Case("adpcm-ms-stereo", BlockCases.Wav(BlockCases.Kind.Ms, channels: 2)));
        Add("adpcm-ima-stereo", () => new Case("adpcm-ima-stereo", BlockCases.Wav(BlockCases.Kind.Ima, channels: 2)));
        Add("adpcm-ima4-mono", () => new Case("adpcm-ima4-mono", BlockCases.Wav(BlockCases.Kind.Ima4, channels: 1)));
        Add("gsm610-wav", () => new Case("gsm610-wav", BlockCases.Wav(BlockCases.Kind.Gsm, channels: 1)));
        Add("gsm610-aifc", () => new Case("gsm610-aifc", BlockCases.Wav(BlockCases.Kind.GsmAifc, channels: 1)));

        return cases;
    }

    // WAV and AIFF-C files of blocks that charge about Target units: random codes behind headers of valid fields (the predictor index of Microsoft ADPCM below 7, the step index below 89, the
    // magic nibble of a GSM frame).
    internal static class BlockCases
    {
        internal enum Kind
        {
            Ms,
            Ima,
            Ima4,
            Gsm,
            GsmAifc,
        }

        public static byte[] Wav(Kind kind, int channels, long target = Target)
        {
            var random = new Random(20261202);
            int align = kind switch { Kind.Ms => 2048, Kind.Ima => 2048, Kind.Ima4 => 34 * channels, Kind.Gsm => 65, _ => 33 };
            int perBlock = kind switch { Kind.Ms => 2 + ((align - (7 * channels)) * 2 / channels), Kind.Ima => 1 + ((align - (4 * channels)) * 2 / channels), Kind.Ima4 => 64, Kind.Gsm => 320, _ => 160 };
            long charge = (DecodeWork.ForSample(2) + (kind is Kind.Gsm or Kind.GsmAifc ? 64 : 18)) * channels;
            long blocks = Math.Max(1, target / (charge * perBlock));
            var data = new byte[blocks * align];
            random.NextBytes(data);
            for (long b = 0; b < blocks; b++)
            {
                int at = (int)(b * align);
                switch (kind)
                {
                    case Kind.Ms:
                        for (int c = 0; c < channels; c++)
                        {
                            data[at + c] = (byte)(data[at + c] % 7);
                        }

                        break;
                    case Kind.Ima:
                        for (int c = 0; c < channels; c++)
                        {
                            data[at + (4 * c) + 2] = (byte)(data[at + (4 * c) + 2] % 89);
                        }

                        break;
                    case Kind.Ima4:
                        for (int c = 0; c < channels; c++)
                        {
                            data[at + (34 * c) + 1] = (byte)((data[at + (34 * c) + 1] & 0x80) | (data[at + (34 * c) + 1] % 89));
                        }

                        break;
                    case Kind.GsmAifc:
                        data[at] = (byte)((data[at] & 0x0F) | 0xD0);
                        break;
                }
            }

            return kind is Kind.Ima4 or Kind.GsmAifc ? Aifc(kind == Kind.Ima4 ? "ima4" : "GSM ", channels, blocks, data) : RiffBlocks(kind, channels, align, perBlock, blocks, data);
        }

        private static byte[] RiffBlocks(Kind kind, int channels, int align, int perBlock, long blocks, byte[] data)
        {
            var extra = new List<byte>();
            if (kind == Kind.Ms)
            {
                extra.AddRange(BitConverter.GetBytes((ushort)perBlock));
                extra.AddRange(BitConverter.GetBytes((ushort)7));
                foreach ((short a, short b) in new (short, short)[] { (256, 0), (512, -256), (0, 0), (192, 64), (240, 0), (460, -208), (392, -232) })
                {
                    extra.AddRange(BitConverter.GetBytes(a));
                    extra.AddRange(BitConverter.GetBytes(b));
                }
            }
            else
            {
                extra.AddRange(BitConverter.GetBytes((ushort)perBlock));
            }

            ushort tag = kind switch { Kind.Ms => 2, Kind.Ima => 0x11, _ => 0x31 };
            ushort bits = kind == Kind.Gsm ? (ushort)0 : (ushort)4;
            var file = new List<byte>();
            file.AddRange("RIFF"u8.ToArray());
            file.AddRange(BitConverter.GetBytes((uint)(4 + 8 + 18 + extra.Count + 8 + 4 + 8 + data.Length)));
            file.AddRange("WAVEfmt "u8.ToArray());
            file.AddRange(BitConverter.GetBytes((uint)(20 + extra.Count - 2)));
            file.AddRange(BitConverter.GetBytes(tag));
            file.AddRange(BitConverter.GetBytes((ushort)channels));
            file.AddRange(BitConverter.GetBytes(8000u));
            file.AddRange(BitConverter.GetBytes(8000u * (uint)align / (uint)perBlock));
            file.AddRange(BitConverter.GetBytes((ushort)align));
            file.AddRange(BitConverter.GetBytes(bits));
            file.AddRange(BitConverter.GetBytes((ushort)extra.Count));
            file.AddRange(extra);
            file.AddRange("fact"u8.ToArray());
            file.AddRange(BitConverter.GetBytes(4u));
            file.AddRange(BitConverter.GetBytes((uint)(blocks * perBlock)));
            file.AddRange("data"u8.ToArray());
            file.AddRange(BitConverter.GetBytes((uint)data.Length));
            file.AddRange(data);
            return [.. file];
        }

        private static byte[] Aifc(string type, int channels, long blocks, byte[] data)
        {
            var file = new List<byte>();
            void Be32(uint value) => file.AddRange([(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value]);
            byte[] name = [0, 0];
            file.AddRange("FORM"u8.ToArray());
            Be32((uint)(64 + data.Length));
            file.AddRange("AIFCFVER"u8.ToArray());
            Be32(4);
            Be32(0xA2805140);
            file.AddRange("COMM"u8.ToArray());
            Be32(24);
            file.AddRange([(byte)(channels >> 8), (byte)channels]);
            Be32((uint)blocks);
            file.AddRange([0, 16]);
            file.AddRange([0x40, 0x0B, 0x9F, 0x40, 0, 0, 0, 0, 0, 0]);
            file.AddRange(System.Text.Encoding.ASCII.GetBytes(type));
            file.AddRange(name);
            file.AddRange("SSND"u8.ToArray());
            Be32((uint)(8 + data.Length));
            Be32(0);
            Be32(0);
            file.AddRange(data);
            return [.. file];
        }
    }

    // WAV and AIFF files of pseudo-random samples that charge about Target units.
    internal static class PcmCases
    {
        private static byte[] Samples(int channels, int bits, long frames)
        {
            var bytes = new byte[frames * channels * (bits / 8)];
            new Random(20261027).NextBytes(bytes);
            return bytes;
        }

        // The frames that make Target units at DecodeWork.ForSample of the decoder's output width.
        private static long Frames(int channels, int outputBits, long target) => target / (DecodeWork.ForSample(CanonicalPcm.BytesPerSample(outputBits)) * channels);

        public static byte[] Wav(int tag, int channels, int bits, long target = Target)
        {
            long frames = Frames(channels, tag is 6 or 7 ? 16 : bits, target);
            byte[] samples = Samples(channels, bits, frames);
            var file = new List<byte>();
            file.AddRange("RIFF"u8.ToArray());
            file.AddRange(BitConverter.GetBytes((uint)(4 + 24 + 8 + samples.Length)));
            file.AddRange("WAVEfmt "u8.ToArray());
            file.AddRange(BitConverter.GetBytes(16u));
            file.AddRange(BitConverter.GetBytes((ushort)tag));
            file.AddRange(BitConverter.GetBytes((ushort)channels));
            file.AddRange(BitConverter.GetBytes(44100u));
            file.AddRange(BitConverter.GetBytes((uint)(44100 * channels * (bits / 8))));
            file.AddRange(BitConverter.GetBytes((ushort)(channels * (bits / 8))));
            file.AddRange(BitConverter.GetBytes((ushort)bits));
            file.AddRange("data"u8.ToArray());
            file.AddRange(BitConverter.GetBytes((uint)samples.Length));
            file.AddRange(samples);
            return [.. file];
        }

        public static byte[] Aiff(int channels, int bits, long target = Target)
        {
            long frames = Frames(channels, bits, target);
            byte[] samples = Samples(channels, bits, frames);
            var file = new List<byte>();
            void Be32(uint value) => file.AddRange([(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value]);
            file.AddRange("FORM"u8.ToArray());
            Be32((uint)(4 + 8 + 18 + 8 + 8 + samples.Length));
            file.AddRange("AIFFCOMM"u8.ToArray());
            Be32(18);
            file.AddRange([(byte)(channels >> 8), (byte)channels]);
            Be32((uint)frames);
            file.AddRange([(byte)(bits >> 8), (byte)bits]);
            file.AddRange([0x40, 0x0E, 0xAC, 0x44, 0, 0, 0, 0, 0, 0]);
            file.AddRange("SSND"u8.ToArray());
            Be32((uint)(8 + samples.Length));
            Be32(0);
            Be32(0);
            file.AddRange(samples);
            return [.. file];
        }
    }

    // A reader and writer of bits, most significant first, for the FLAC frames.
    private sealed class BitWriter
    {
        private byte[] _bytes = new byte[1024];
        private long _bit;

        public void Write(ulong value, int count)
        {
            for (int i = count - 1; i >= 0; i--)
            {
                if (_bit >> 3 >= _bytes.Length)
                {
                    Array.Resize(ref _bytes, _bytes.Length * 2);
                }

                if (((value >> i) & 1) != 0)
                {
                    _bytes[_bit >> 3] |= (byte)(0x80 >> (int)(_bit & 7));
                }

                _bit++;
            }
        }

        public void Zeros(int count) => Write(0, count);

        public byte[] ToArray() => _bytes[..(int)((_bit + 7) >> 3)];
    }

    internal static class FlacCases
    {
        private const int Rate = 44100;

        private static byte[] Stream(int blockSize, int channels, int bits, long total, IEnumerable<byte[]> frames) =>
            [.. FlacBuilder.Marker, .. FlacBuilder.Block(0, FlacBuilder.StreamInfo(blockSize, Rate, channels, bits, total), isLast: true), .. frames.SelectMany(f => f)];

        // A Rice code of the signed value with parameter k.
        private static void Rice(BitWriter w, int value, int k)
        {
            uint folded = value >= 0 ? (uint)value << 1 : ((uint)(-(long)value) << 1) - 1;
            uint quotient = folded >> k;
            w.Zeros((int)quotient);
            w.Write(1, 1);
            w.Write(folded & ((1u << k) - 1), k);
        }

        private static void Residual(BitWriter w, Random random, int count, int amplitude, int k)
        {
            w.Write(0, 2);
            w.Write(0, 4);
            w.Write((ulong)k, 4);
            for (int i = 0; i < count; i++)
            {
                Rice(w, random.Next(-amplitude, amplitude), k);
            }
        }

        private static void Lpc(BitWriter w, Random random, int order, int sampleBits, int precision, int shift, int coefficient, int count, int amplitude, int k)
        {
            w.Write(0, 1);
            w.Write((ulong)(32 + order - 1), 6);
            w.Write(0, 1);
            for (int i = 0; i < order; i++)
            {
                w.Write((ulong)(random.Next(-100, 100) & ((1L << sampleBits) - 1)), sampleBits);
            }

            w.Write((ulong)(precision - 1), 4);
            w.Write((ulong)shift, 5);
            for (int i = 0; i < order; i++)
            {
                w.Write((ulong)(coefficient & ((1 << precision) - 1)), precision);
            }

            Residual(w, random, count - order, amplitude, k);
        }

        // 4,096 samples of 16-bit stereo with a linear predictor of order 8 (5 bits of precision, a shift of 3, every coefficient 1) and a residual of
        // about 7 bits in one partition of Rice parameter 6; 2^29 units are 2,731 frames, 22 MB.
        public static byte[] Reference(long target = Target)
        {
            const int block = 4096;
            const long unitsPerFrame = block * 2 * (16 + 8);
            int frames = (int)(target / unitsPerFrame);
            var random = new Random(20261023);
            return Stream(block, 2, 16, (long)frames * block, Enumerable.Range(0, frames).Select(number =>
            {
                var w = new BitWriter();
                for (int c = 0; c < 2; c++)
                {
                    Lpc(w, random, 8, 16, 5, 3, 1, block, 64, 6);
                }

                return FlacBuilder.FrameOf(number, block, Rate, 1, 16, w.ToArray());
            }));
        }

        // Constant subframes of 8 channels at 32 bits: 22 units a sample of each channel for 5 bytes of coded data a frame channel, the most bytes
        // of MD5 per unit.
        public static byte[] Constant8Channels32Bits(long target = Target)
        {
            const int block = 65535;
            int frames = (int)(target / (block * 8 * 22));
            return Stream(block, 8, 32, (long)frames * block, Enumerable.Range(0, frames).Select(number => FlacBuilder.ConstantFrame(number, block, Rate, 8, 32, number)));
        }

        // Verbatim subframes at 32 bits: the MD5 of every byte of the stream and the walk's store of every sample, with no predictor at all. 2^27 units are 18 MB.
        public static byte[] Verbatim32Bits(long target = 1L << 27)
        {
            const int block = 4096;
            int frames = (int)(target / (block * 2 * (22 + 8)));
            var random = new Random(7);
            return Stream(block, 2, 32, (long)frames * block, Enumerable.Range(0, frames).Select(number =>
            {
                var w = new BitWriter();
                for (int c = 0; c < 2; c++)
                {
                    w.Write(0, 1);
                    w.Write(1, 6);
                    w.Write(0, 1);
                    for (int i = 0; i < block; i++)
                    {
                        w.Write((ulong)(uint)random.Next(), 32);
                    }
                }

                return FlacBuilder.FrameOf(number, block, Rate, 1, 32, w.ToArray());
            }));
        }

        // Left/side stereo at 32 bits, so the side channel has 33 bits, with predictors of order 32 whose sums do not fit 32 bits: the 64-bit path,
        // 22 plus 2 for each of 32 taps, a sample of each channel.
        public static byte[] Order32In64Bits(long target = 1L << 28)
        {
            const int block = 4096;
            int frames = (int)(target / (block * 2 * (22 + (2 * 32))));
            var random = new Random(32);
            return Stream(block, 2, 32, (long)frames * block, Enumerable.Range(0, frames).Select(number =>
            {
                var w = new BitWriter();
                for (int c = 0; c < 2; c++)
                {
                    int sampleBits = c == 1 ? 33 : 32;
                    w.Write(0, 1);
                    w.Write(63, 6);
                    w.Write(0, 1);
                    for (int i = 0; i < 32; i++)
                    {
                        w.Write((ulong)((long)random.Next(-100000, 100000) & ((1L << sampleBits) - 1)), sampleBits);
                    }

                    w.Write(14, 4);
                    w.Write(10, 5);
                    for (int i = 0; i < 32; i++)
                    {
                        w.Write((ulong)((i == 0 ? 600 : 5) & 0x7FFF), 15);
                    }

                    Residual(w, random, block - 32, 4096, 12);
                }

                return FlacBuilder.FrameOf(number, block, Rate, 8, 32, w.ToArray());
            }));
        }

        // Fixed predictors of order 4: 16 units a sample of each channel and 4 taps, over a residual of a bit or two a sample so that the walk,
        // which is out of the figure but in the time of the analysis, does not take most of it.
        public static byte[] FixedOrder4(long target = Target)
        {
            const int block = 4096;
            int frames = (int)(target / (block * 2 * (16 + 4)));
            var random = new Random(4);
            return Stream(block, 2, 16, (long)frames * block, Enumerable.Range(0, frames).Select(number =>
            {
                var w = new BitWriter();
                for (int c = 0; c < 2; c++)
                {
                    w.Write(0, 1);
                    w.Write(12, 6);
                    w.Write(0, 1);
                    for (int i = 0; i < 4; i++)
                    {
                        w.Write((ulong)(random.Next(-100, 100) & 0xFFFF), 16);
                    }

                    Residual(w, random, block - 4, 2, 1);
                }

                return FlacBuilder.FrameOf(number, block, Rate, 1, 16, w.ToArray());
            }));
        }

        // Frames the walk does not store (FlacParser.LendsBuffers is false), so the decoder reads them: 16 units a byte of the frame. A fixed
        // predictor of order 1 and two partitions, the first escaped to 14 bits a residual, the second a Rice code of parameter 0 whose unary
        // codes run to 64 bits.
        public static byte[] EscapesAndLongUnaryCodes(long target = 1L << 28)
        {
            const int block = 4096;
            var random = new Random(1);
            var sample = new BitWriter();
            for (int c = 0; c < 2; c++)
            {
                sample.Write(0, 1);
                sample.Write(9, 6);
                sample.Write(0, 1);
                sample.Write(0, 16);
                sample.Write(0, 2);
                sample.Write(1, 4);
                sample.Write(15, 4);
                sample.Write(14, 5);
                for (int i = 1; i < block / 2; i++)
                {
                    sample.Write((ulong)random.Next(0, 1 << 14), 14);
                }

                sample.Write(0, 4);
                for (int i = 0; i < block / 2; i++)
                {
                    sample.Zeros(63);
                    sample.Write(1, 1);
                }
            }

            byte[] subframes = sample.ToArray();
            long unitsPerFrame = (block * 2 * (16 + 1)) + (16L * (subframes.Length + 14));
            int frames = (int)(target / unitsPerFrame);
            return Stream(block, 2, 16, (long)frames * block, Enumerable.Range(0, frames).Select(number => FlacBuilder.FrameOf(number, block, Rate, 1, 16, subframes)));
        }
    }

    // Files of copies of one frame written by the test-side encoder, sized to charge about Target units: a TAK frame decodes by itself, so the copies are a file of as much audio.
    internal static class TakCases
    {
        public static byte[] Repeated(TakEncoder.Settings settings, int sizeType, int channels, string kind, long target = Target)
        {
            int length = TakEncoder.FrameLength(sizeType);
            var random = new Random(11);
            int max = (1 << (settings.Bits - 1)) - 1;
            int[][] samples = [.. Enumerable.Range(0, channels).Select(c => Enumerable.Range(0, length).Select(t => kind switch
            {
                "silence" => 0,
                "noise" => random.Next(-max - 1, max + 1),
                _ => (int)(Math.Sin((t * 0.02) + c) * max * 0.4) + random.Next(-2, 3),
            }).ToArray())];
            byte[] coded = TakEncoder.Frame(samples, settings, random);
            byte[] Build(int copies) => TakEncoder.Assemble(settings, channels, (long)copies * length, sizeType, [.. Enumerable.Repeat(coded, copies)]).Data;
            long perCopy = Math.Max(1, Units(Build(2)) / 2);
            return Build((int)Math.Clamp(target / perCopy, 2, 1 << 20));
        }

        public static long Units(byte[] file)
        {
            var counting = new CountingDecoder(new TakDecoder());
            var analyzer = new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats, DefaultParsers.Codecs, [counting]);
            Report report = analyzer.Analyze("probe.tak", new MemoryStream(file), new AnalysisOptions { Decoding = new DecodeOptions { MaxWork = long.MaxValue, Output = _ => new NullSink() } });
            Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed" or "decode.limit" or "decode.frame-invalid");
            return counting.Units;
        }
    }

    // Files of copies of the first frame of a fixture, sized to charge about Target units: a TTA frame decodes by itself, so the copies are a file of as much audio.
    internal static class TtaCases
    {
        public static byte[] Repeated(string fixture, long target = Target)
        {
            (byte[] header, _, List<byte[]> frames) = TtaBuilder.Parts(File.ReadAllBytes(TtaBuilder.FixturePath(fixture)));
            uint rate = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(10));
            int channels = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(6));
            int bits = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(8));
            long length = TtaBuilder.FrameLength(rate);
            byte[] Build(int copies) => Unpooled.Join(
                [TtaBuilder.Header(rate, channels, bits, length * copies), TtaBuilder.Table(Enumerable.Repeat((uint)frames[0].Length, copies)), Unpooled.Join(Enumerable.Repeat(frames[0], copies))]);
            long perCopy = Math.Max(1, Units(Build(2)) / 2);
            return Build((int)Math.Clamp(target / perCopy, 2, 1 << 20));
        }

        // Copies of one frame as the blocks of a Matroska track with no CodecPrivate, one block to a Cluster, sized to charge about Target units.
        public static byte[] Matroska(string fixture, long target = Target)
        {
            (byte[] header, _, List<byte[]> frames) = TtaBuilder.Parts(File.ReadAllBytes(TtaBuilder.FixturePath(fixture)));
            return MatroskaOf(frames[0], BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(10)), BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(6)), target);
        }

        public static byte[] MatroskaSilence(int channels, long target = Target)
        {
            int[][] silence = [.. Enumerable.Range(0, channels).Select(_ => new int[46080])];
            return MatroskaOf(TtaEncoder.Frame(silence, 0, 46080, 2), 44100, channels, target);
        }

        private static byte[] MatroskaOf(byte[] frame, uint rate, int channels, long target)
        {
            byte[] Build(int copies)
            {
                byte[] rateBytes = new byte[8];
                BinaryPrimitives.WriteDoubleBigEndian(rateBytes, rate);
                byte[] track = MatroskaBuilder.Element(0x1654AE6B, MatroskaBuilder.Element(0xAE, MatroskaBuilder.Unsigned(0xD7, 1), MatroskaBuilder.Unsigned(0x73C5, 1),
                    MatroskaBuilder.Unsigned(0x83, 2), MatroskaBuilder.Text(0x86, "A_TTA1"),
                    MatroskaBuilder.Element(0xE1, MatroskaBuilder.Element(0xB5, rateBytes), MatroskaBuilder.Unsigned(0x9F, (ulong)channels), MatroskaBuilder.Unsigned(0x6264, 16))));
                long frameMilliseconds = TtaBuilder.FrameLength(rate) * 1000 / rate;
                byte[][] clusters = [.. Enumerable.Range(0, copies).Select(i => MatroskaBuilder.Cluster(i * frameMilliseconds, MatroskaBuilder.SimpleBlock(1, 0, frame)))];
                return MatroskaBuilder.File([MatroskaBuilder.Info(), track, .. clusters]);
            }

            long perCopy = Math.Max(1, Units(Build(2), "probe.mka") / 2);
            return Build((int)Math.Clamp(target / perCopy, 2, 1 << 20));
        }

        public static long Units(byte[] file, string name = "probe.tta")
        {
            var counting = new CountingDecoder(new TtaDecoder());
            var analyzer = new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats, DefaultParsers.Codecs, [counting]);
            Report report = analyzer.Analyze(name, new MemoryStream(file), new AnalysisOptions { Decoding = new DecodeOptions { MaxWork = long.MaxValue, Output = _ => new NullSink() } });
            Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed" or "decode.limit" or "decode.frame-invalid");
            return counting.Units;
        }
    }

    // Files of copies of one frame of a fixture, sized to charge about Target units: a frame decodes by itself, so the copies are a file of as much audio.
    // The audio packets of a Vorbis fixture repeated in one logical stream until the decoding charges about Target units.
    internal static class VorbisCases
    {
        public static byte[] Repeated(string fixture, int blockExponent, long target = Target)
        {
            List<byte[]> packets = VorbisStreams.Packets("ogg/" + fixture);
            if (blockExponent != 0)
            {
                packets[0] = [.. packets[0]];
                packets[0][28] = (byte)((blockExponent << 4) | (packets[0][28] & 0x0F));
            }

            return Repeated(packets, target);
        }

        // The minimal mono stream's headers made 255 channels (its setup does not depend on the count: no coupling, one submap) with both block sizes 8,192, and 20 long blocks
        // whose every channel codes a floor 1 of two values (multiplier 1: 8 bits each), so that every channel is inverse transformed.
        public static List<byte[]> WideChannels()
        {
            List<byte[]> packets = VorbisStreams.Packets("ogg/vorbis-minimal-mono.ogg");
            packets.RemoveRange(3, packets.Count - 3);
            packets[0] = [.. packets[0]];
            packets[0][11] = 255;
            packets[0][28] = 0xDD;
            for (int i = 0; i < 20; i++)
            {
                var bits = new VorbisStreams.Bits().Put(0, 1).Put(1, 1).Put(1, 1).Put(1, 1);
                for (int c = 0; c < 255; c++)
                {
                    bits.Put(1, 1).Put(100 + (i % 7), 8).Put(120 - (c % 5), 8);
                }

                packets.Add(bits.Bytes());
            }

            return packets;
        }

        public static byte[] Repeated(List<byte[]> packets, long target = Target)
        {
            long perCopy = Math.Max(1, Units(Build(packets, 1)));

            // At most about 400,000 packets, whatever they cost: a silent stream reaches its figure with the work the budget's floor covers and the packets it can hold.
            int copies = (int)Math.Clamp(Math.Min(target / perCopy, 400_000 / Math.Max(1, packets.Count - 3)), 2, 1 << 20);
            return Build(packets, copies);
        }

        private static byte[] Build(List<byte[]> packets, int copies)
        {
            var builder = new OggBuilder().Page(1, 0, 2, packets[0]).Page(1, 0, 0, packets[1], packets[2]);
            var page = new List<byte[]>();
            int segments = 0;
            long total = (long)copies * (packets.Count - 3);
            long done = 0;
            for (int copy = 0; copy < copies; copy++)
            {
                foreach (byte[] packet in packets.Skip(3))
                {
                    int needed = (packet.Length / 255) + 1;
                    if (segments + needed > 250)
                    {
                        builder.Page(1, -1, 0, [.. page]);
                        page.Clear();
                        segments = 0;
                    }

                    page.Add(packet);
                    segments += needed;
                    done++;
                }
            }

            builder.Page(1, -1, 4, [.. page]);
            return builder.Bytes;
        }

        public static long Units(byte[] file)
        {
            var counting = new CountingDecoder(new VorbisDecoder());
            var analyzer = new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats, DefaultParsers.Codecs, [counting]);
            using var stream = new MemoryStream(file, writable: false);
            analyzer.Analyze("probe.ogg", stream, new AnalysisOptions { Decoding = new DecodeOptions { MaxWork = long.MaxValue, Output = _ => new NullSink() } });
            return counting.Units;
        }
    }

    // The audio packets of an Opus fixture repeated in one logical stream until the decoding charges about Target units.
    internal static class OpusCases
    {
        public static byte[] Repeated(string fixture, long target = Target) => Repeated(VorbisStreams.Packets("ogg/" + fixture), target);

        // The same packets again with the frames of each one made into a packet of the count of frames (code 3, frames of different sizes, RFC 6716 section 3.2.5).
        public static List<byte[]> Packed(string fixture, int frames)
        {
            List<byte[]> packets = VorbisStreams.Packets("ogg/" + fixture);
            for (int i = 2; i < packets.Count; i++)
            {
                byte[] packet = packets[i];
                var packed = new List<byte> { (byte)(packet[0] | 3), (byte)(0x80 | frames) };
                for (int f = 0; f < frames - 1; f++)
                {
                    int length = packet.Length - 1;
                    if (length < 252)
                    {
                        packed.Add((byte)length);
                    }
                    else
                    {
                        packed.Add((byte)(252 + (length & 3)));
                        packed.Add((byte)((length - (252 + (length & 3))) >> 2));
                    }
                }

                for (int f = 0; f < frames; f++)
                {
                    packed.AddRange(packet.AsSpan(1).ToArray());
                }

                packets[i] = [.. packed];
            }

            return packets;
        }

        // The headers of a stereo file and 200 packets of 20 ms CELT frames (fullband, stereo) whose data starts with 0xFF: the silence flag, decoded with a probability of 1 in 32,768.
        public static List<byte[]> Silent(string fixture)
        {
            List<byte[]> packets = VorbisStreams.Packets("ogg/" + fixture);
            packets.RemoveRange(2, packets.Count - 2);
            for (int i = 0; i < 200; i++)
            {
                packets.Add([0xFC, 0xFF, 0xFF, 0xFF, 0xFF]);
            }

            return packets;
        }

        public static byte[] Repeated(List<byte[]> packets, long target = Target)
        {
            long perCopy = Math.Max(1, Units(Build(packets, 1)));
            int copies = (int)Math.Clamp(Math.Min(target / perCopy, 400_000 / Math.Max(1, packets.Count - 2)), 2, 1 << 20);
            return Build(packets, copies);
        }

        private static byte[] Build(List<byte[]> packets, int copies)
        {
            var builder = new OggBuilder().Page(1, 0, 2, packets[0]).Page(1, 0, 0, packets[1]);
            var page = new List<byte[]>();
            int segments = 0;
            for (int copy = 0; copy < copies; copy++)
            {
                foreach (byte[] packet in packets.Skip(2))
                {
                    int needed = (packet.Length / 255) + 1;
                    if (segments + needed > 250)
                    {
                        builder.Page(1, -1, 0, [.. page]);
                        page.Clear();
                        segments = 0;
                    }

                    page.Add(packet);
                    segments += needed;
                }
            }

            builder.Page(1, -1, 4, [.. page]);
            return builder.Bytes;
        }

        public static long Units(byte[] file)
        {
            var counting = new CountingDecoder(new OpusDecoder());
            var analyzer = new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats, DefaultParsers.Codecs, [counting]);
            using var stream = new MemoryStream(file, writable: false);
            analyzer.Analyze("probe.opus", stream, new AnalysisOptions { Decoding = new DecodeOptions { MaxWork = long.MaxValue, Output = _ => new NullSink() } });
            return counting.Units;
        }
    }

    // The bytes of an AC-3 fixture repeated until the decoding charges about Target units.
    // The audio packets of a Speex fixture repeated in one Ogg stream whose granule positions are all -1 (the decoder assumes libspeex's lookahead), until the decoding charges about
    // Target units.
    internal static class SpeexCases
    {
        public static byte[] Repeated(string fixture, long target = Target)
        {
            List<byte[]> packets = VorbisStreams.Packets("ogg/" + fixture);
            long perCopy = Math.Max(1, Units(Build(packets, 1)));
            int copies = (int)Math.Clamp(Math.Min(target / perCopy, 400_000 / Math.Max(1, packets.Count - 2)), 2, 1 << 20);
            return Build(packets, copies);
        }

        private static byte[] Build(List<byte[]> packets, int copies)
        {
            var builder = new OggBuilder().Page(1, 0, 2, packets[0]).Page(1, 0, 0, packets[1]);
            var page = new List<byte[]>();
            int segments = 0;
            for (int copy = 0; copy < copies; copy++)
            {
                foreach (byte[] packet in packets.Skip(2))
                {
                    int needed = (packet.Length / 255) + 1;
                    if (segments + needed > 250)
                    {
                        builder.Page(1, -1, 0, [.. page]);
                        page.Clear();
                        segments = 0;
                    }

                    page.Add(packet);
                    segments += needed;
                }
            }

            builder.Page(1, -1, 4, [.. page]);
            return builder.Bytes;
        }

        public static long Units(byte[] file)
        {
            var counting = new CountingDecoder(new SpeexDecoder());
            var analyzer = new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats, DefaultParsers.Codecs, [counting]);
            using var stream = new MemoryStream(file, writable: false);
            analyzer.Analyze("probe.spx", stream, new AnalysisOptions { Decoding = new DecodeOptions { MaxWork = long.MaxValue, Output = _ => new NullSink() } });
            return counting.Units;
        }
    }

    // The ADTS frames of an AAC fixture repeated until the decoding charges about Target units.
    internal static class AacCases
    {
        public static byte[] Repeated(string fixture, long target = Target)
        {
            byte[] one = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "aac", fixture));
            long perCopy = Math.Max(1, Units(one));
            int copies = (int)Math.Clamp(target / perCopy, 2, 1 << 20);
            return Unpooled.Repeat(one, copies);
        }

        // The access units of an MP4 fixture of one AAC track, repeated in one chunk until the decoding charges about Target units.
        public static byte[] RepeatedMp4(string fixture, long target = Target, string folder = "mp4", bool isUsac = false)
        {
            byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, folder, fixture));
            long perCopy = Math.Max(1, Units(file, isUsac));
            int copies = (int)Math.Clamp(target / perCopy, 2, 1 << 16);
            return RepeatedMp4(file, copies).File;
        }

        // The file's access units repeated copies times in one track; Frames is the number of access units in all.
        public static (byte[] File, int Frames) RepeatedMp4(byte[] file, int copies)
        {
            (byte[] entry, List<byte[]> units) = Mp4Units(file);
            byte[][] samples = new byte[copies * units.Count][];
            for (int i = 0; i < samples.Length; i++)
            {
                samples[i] = units[i % units.Count];
            }

            byte[] built = Mp4Builder.FileWithMoov(
                offset => Mp4Builder.Trak(1, entry, Mp4Builder.Stts(samples.Length, 1024), Mp4Builder.Stsc(samples.Length), Mp4Builder.Sizes(samples.Select(u => u.Length)), Mp4Builder.ChunkOffsets([offset])),
                Unpooled.Join(samples));
            return (built, samples.Length);
        }

        // The sample entry and the access units of an MP4 file of one track (box walk over moov, trak, mdia, minf and stbl; the sample tables of stsz, stsc and stco).
        internal static (byte[] Entry, List<byte[]> Units) Mp4Units(byte[] file)
        {
            static List<(string Type, int Start, int End)> Children(byte[] d, int start, int end)
            {
                var list = new List<(string, int, int)>();
                for (int at = start; at + 8 <= end;)
                {
                    int size = BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(at, 4));
                    list.Add((System.Text.Encoding.ASCII.GetString(d, at + 4, 4), at + 8, at + size));
                    at += size;
                }

                return list;
            }

            (int Start, int End) Find(IEnumerable<(string Type, int Start, int End)> boxes, string type)
            {
                (string _, int start, int end) = boxes.First(b => b.Type == type);
                return (start, end);
            }

            (int start, int end) = (0, file.Length);
            foreach (string type in new[] { "moov", "trak", "mdia", "minf", "stbl" })
            {
                (start, end) = Find(Children(file, start, end), type);
            }

            List<(string Type, int Start, int End)> tables = Children(file, start, end);
            (int stsd, int stsdEnd) = Find(tables, "stsd");
            byte[] entry = file[(stsd + 8)..stsdEnd];
            (int stsz, _) = Find(tables, "stsz");
            int count = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(stsz + 8, 4));
            (int stsc, _) = Find(tables, "stsc");
            int runs = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(stsc + 4, 4));
            (int stco, _) = Find(tables, "stco");
            int chunks = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(stco + 4, 4));
            var units = new List<byte[]>(count);
            int sample = 0;
            for (int chunk = 0; chunk < chunks && sample < count; chunk++)
            {
                int perChunk = 0;
                for (int r = 0; r < runs; r++)
                {
                    if (BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(stsc + 8 + (12 * r), 4)) <= chunk + 1)
                    {
                        perChunk = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(stsc + 12 + (12 * r), 4));
                    }
                }

                int offset = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(stco + 8 + (4 * chunk), 4));
                for (int i = 0; i < perChunk && sample < count; i++, sample++)
                {
                    int size = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(stsz + 12 + (4 * sample), 4));
                    units.Add(file[offset..(offset + size)]);
                    offset += size;
                }
            }

            return (entry, units);
        }

        public static long Units(byte[] file, bool isUsac = false)
        {
            var counting = new CountingDecoder(isUsac ? new Encspect.Formats.Aac.Decoding.UsacDecoder() : new Encspect.Formats.Aac.Decoding.AacDecoder());
            var analyzer = new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats, DefaultParsers.Codecs, [counting]);
            using var stream = new MemoryStream(file, writable: false);
            analyzer.Analyze("probe.aac", stream, new AnalysisOptions { Decoding = new DecodeOptions { MaxWork = long.MaxValue, Output = _ => new NullSink() } });
            return counting.Units;
        }
    }

    internal static class WmaCases
    {
        public static byte[] Repeated(string fixture, long target = Target)
        {
            int tag = fixture.Contains("wmav1", StringComparison.Ordinal) ? 0x0160 : fixture.Contains("wma10pro", StringComparison.Ordinal) ? 0x0162 : fixture.Contains("wma92lossless", StringComparison.Ordinal) ? 0x0163 : fixture.Contains("wmavoice", StringComparison.Ordinal) ? 0x000A : 0x0161;
            string path = "asf/" + fixture;
            long perCopy = Math.Max(1, Units(MemoryTests.FileOfCycles(path, tag, 64)) / 64);
            int packets = (int)Math.Clamp(target / perCopy, 128, 1 << 20);
            return MemoryTests.FileOfCycles(path, tag, packets);
        }

        // A built Lossless stream (LosslessFilterStream) of enough frames to charge about target units.
        public static byte[] Crafted(int channels, LosslessFilterStream.Filters filters, long target = Target)
        {
            long perFrame = Math.Max(1, Units(LosslessFilterStream.File(channels, filters, 16)) / 16);
            return LosslessFilterStream.File(channels, filters, (int)Math.Clamp(target / perFrame, 16, 1 << 20));
        }

        public static long Units(byte[] file)
        {
            var counting = new CountingDecoder(new Encspect.Formats.Wma.Decoding.WmaStandardDecoder());
            var counting2 = new CountingDecoder(new Encspect.Formats.Wma.Decoding.WmaProDecoder());
            var counting3 = new CountingDecoder(new Encspect.Formats.Wma.Decoding.Lossless.WmaLosslessDecoder());
            var counting4 = new CountingDecoder(new Encspect.Formats.Wma.Decoding.WmaVoiceDecoder());
            var analyzer = new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats, DefaultParsers.Codecs, [counting, counting2, counting3, counting4]);
            using var stream = new MemoryStream(file, writable: false);
            analyzer.Analyze("probe.wma", stream, new AnalysisOptions { Decoding = new DecodeOptions { MaxWork = long.MaxValue, Output = _ => new NullSink() } });
            return counting.Units + counting2.Units + counting3.Units + counting4.Units;
        }
    }

    internal static class Ac3Cases
    {
        public static byte[] Repeated(string fixture, long target = Target)
        {
            byte[] one = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "ac3", fixture));
            long perCopy = Math.Max(1, Units(one, fixture.Contains("eac3", StringComparison.Ordinal)));
            int copies = (int)Math.Clamp(target / perCopy, 2, 1 << 20);
            return Unpooled.Repeat(one, copies);
        }

        public static long Units(byte[] file, bool isEac3 = false)
        {
            var counting = new CountingDecoder(isEac3 ? new Eac3Decoder() : new Ac3Decoder());
            var analyzer = new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats, DefaultParsers.Codecs, [counting]);
            using var stream = new MemoryStream(file, writable: false);
            analyzer.Analyze("probe.ac3", stream, new AnalysisOptions { Decoding = new DecodeOptions { MaxWork = long.MaxValue, Output = _ => new NullSink() } });
            return counting.Units;
        }
    }

    // The bytes of a DTS fixture repeated until the decoding charges about Target units.
    internal static class DtsCases
    {
        public static byte[] Repeated(string fixture, long target = Target, Func<IDecoder>? decoder = null)
        {
            byte[] one = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "dts", fixture));
            long perCopy = Math.Max(1, Units(one, decoder));
            int copies = (int)Math.Clamp(target / perCopy, 2, 1 << 20);
            return Unpooled.Repeat(one, copies);
        }

        public static long Units(byte[] file, Func<IDecoder>? decoder = null)
        {
            var counting = new CountingDecoder(decoder?.Invoke() ?? new Encspect.Formats.Dts.Decoding.DtsDecoder());
            var analyzer = new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats, DefaultParsers.Codecs, [counting]);
            using var stream = new MemoryStream(file, writable: false);
            analyzer.Analyze("probe.dts", stream, new AnalysisOptions { Decoding = new DecodeOptions { MaxWork = long.MaxValue, Output = _ => new NullSink() } });
            return counting.Units;
        }
    }

    // The bytes of an MPEG audio fixture repeated until the decoding charges about Target units.
    internal static class MpegCases
    {
        public static byte[] Repeated(string fixture, long target = Target, Func<IDecoder>? decoder = null)
        {
            byte[] one = File.ReadAllBytes(Fixtures.Mpeg(fixture));
            long perCopy = Math.Max(1, Units(one, decoder));
            int copies = (int)Math.Clamp(target / perCopy, 2, 1 << 20);
            return Unpooled.Repeat(one, copies);
        }

        public static long Units(byte[] file, Func<IDecoder>? decoder = null)
        {
            var counting = new CountingDecoder(decoder?.Invoke() ?? new MpegDecoder());
            var analyzer = new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats, DefaultParsers.Codecs, [counting]);
            using var stream = new MemoryStream(file, writable: false);
            analyzer.Analyze("probe.mp3", stream, new AnalysisOptions { Decoding = new DecodeOptions { MaxWork = long.MaxValue, Output = _ => new NullSink() } });
            return counting.Units;
        }
    }

    // The audio packets of an SV8 fixture repeated in one stream until the decoding charges about Target units. The stream header states a sample count of 0 (which libmpcdec
    // decodes every frame under, and outputs none for), so the copies need no count that fits.
    internal static class MusepackCases
    {
        public static byte[] Repeated(string fixture, long target = Target)
        {
            byte[] one = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "musepack", fixture));
            long perCopy = Math.Max(1, Units(Build(one, 1)));
            int copies = (int)Math.Clamp(target / perCopy, 2, 1 << 20);
            return Build(one, copies);
        }

        // The magic number, the stream header with a sample count and a beginning silence of 0 and a new CRC, the audio packets of the fixture copies times, and the stream end.
        private static byte[] Build(byte[] file, int copies)
        {
            var audio = new List<byte[]>();
            byte[]? header = null;
            for (int at = 4; at + 3 <= file.Length;)
            {
                int length = 0;
                int size = 0;
                int i = at + 2;
                do
                {
                    size = (size << 7) | (file[i] & 0x7F);
                }
                while ((file[i++] & 0x80) != 0 && i < file.Length);
                length = size;
                byte[] packet = file[at..(at + length)];
                string key = System.Text.Encoding.ASCII.GetString(packet, 0, 2);
                if (key == "SH")
                {
                    header = packet;
                }
                else if (key == "AP")
                {
                    audio.Add(packet);
                }

                at += length;
            }

            // The payload after the CRC: the version, the sample count and the beginning silence (sizes of 1 to 9 bytes), then the two bytes of rate, bands and channels.
            int payload = 3;
            byte[] data = header![payload..];
            int position = 4 + 1;
            while ((data[position++] & 0x80) != 0)
            {
            }

            while ((data[position++] & 0x80) != 0)
            {
            }

            byte[] body = [data[4], 0, 0, .. data[position..]];
            uint crc = Encspect.Formats.Musepack.Crc32.Compute(body);
            var stream = new List<byte>("MPCK"u8.ToArray());
            stream.AddRange("SH"u8.ToArray());
            stream.Add((byte)(3 + 4 + body.Length));
            stream.AddRange(BitConverter.GetBytes(System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(crc)));
            stream.AddRange(body);
            for (int copy = 0; copy < copies; copy++)
            {
                foreach (byte[] packet in audio)
                {
                    stream.AddRange(packet);
                }
            }

            stream.AddRange("SE"u8.ToArray());
            stream.Add(3);
            return [.. stream];
        }

        public static long Units(byte[] file)
        {
            var counting = new CountingDecoder(new MusepackDecoder());
            var analyzer = new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats, DefaultParsers.Codecs, [counting]);
            using var stream = new MemoryStream(file, writable: false);
            analyzer.Analyze("probe.mpc", stream, new AnalysisOptions { Decoding = new DecodeOptions { MaxWork = long.MaxValue, Output = _ => new NullSink() } });
            return counting.Units;
        }
    }

    internal static class MonkeysAudioCases
    {
        public static byte[] Repeated(string fixture, long target = Target, int frame = 0, ushort? level = null)
        {
            (byte[] header, byte[] headerData, List<byte[]> frames) = MonkeysAudioBuilder.Take(fixture);
            uint blocks = MonkeysAudioBuilder.BlocksOf(fixture, frame);
            byte[] probe = MonkeysAudioBuilder.Build(header, headerData, [frames[frame], frames[frame]], blocks, blocks, level);
            long perCopy = Math.Max(1, Units(probe) / 2);
            int copies = (int)Math.Clamp(target / perCopy, 2, 1 << 20);
            return MonkeysAudioBuilder.Build(header, headerData, [.. Enumerable.Repeat(frames[frame], copies)], blocks, blocks, level);
        }

        public static byte[] RepeatedOld(string fixture, long target = Target)
        {
            (byte[] header, int version, List<byte[]> frames) = MonkeysAudioBuilder.TakeOld(fixture);
            uint blocks = MonkeysAudioBuilder.OldBlocksPerFrame(version, BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(6)));
            byte[] probe = MonkeysAudioBuilder.BuildOld(header, [frames[0], frames[0]], blocks);
            long perCopy = Math.Max(1, Units(probe) / 2);
            int copies = (int)Math.Clamp(target / perCopy, 2, 1 << 20);
            return MonkeysAudioBuilder.BuildOld(header, [.. Enumerable.Repeat(frames[0], copies)], blocks);
        }

        public static long Units(byte[] file, long? maxHeld = null)
        {
            var counting = new CountingDecoder(maxHeld is { } cap ? new MonkeysAudioDecoder(cap) : new MonkeysAudioDecoder());
            var analyzer = new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats, DefaultParsers.Codecs, [counting]);
            Report report = analyzer.Analyze("probe.ape", new MemoryStream(file), new AnalysisOptions { Decoding = new DecodeOptions { MaxWork = long.MaxValue } });
            Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed" or "decode.limit");
            return counting.Units;
        }
    }

    internal static class WavPackCases
    {
        internal const uint BaseFlags = 0x14BC1805;

        private static long WavPackPassWork(int passes) => passes * StreamDecoder.WorkPerPass;

        private static readonly byte[] MonoHeader = File.ReadAllBytes(WavPackBuilder.FixturePath("external-lossless-16-mono.wv"))[..32];

        internal static byte[] Header(uint flags, uint samples, long index)
        {
            byte[] header = (byte[])MonoHeader.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), 0xFFFFFFFF);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), (uint)index);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(20), samples);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(24), flags);
            return header;
        }

        internal static byte[] Block(uint flags, uint samples, long index, params byte[][] subBlocks) =>
            WavPackBuilder.Join(Header(flags, samples, index), [.. subBlocks, WavPackBuilder.Sub(0x2F, new byte[4])]);

        internal static byte[] Terms(int[] terms, int passes)
        {
            byte[] data = new byte[passes];
            for (int i = 0; i < passes; i++)
            {
                data[i] = (byte)((terms[i % terms.Length] + 5) | (2 << 5));
            }

            return WavPackBuilder.Sub(0x02, data);
        }

        // The bits of a run of zeros of this many words (a word is a sample of a channel) in the entropy coder, as 8 bytes or more, LSB first:
        // the length in ones, a zero, and the length's low bits.
        internal static byte[] ZeroRun(long words)
        {
            int count = 64 - System.Numerics.BitOperations.LeadingZeroCount((ulong)words);
            var bits = new List<bool>();
            bits.AddRange(Enumerable.Repeat(true, count));
            bits.Add(false);
            for (int i = 0; i < count - 1; i++)
            {
                bits.Add(((words >> i) & 1) != 0);
            }

            byte[] bytes = new byte[Math.Max(8, (bits.Count + 7) / 8 + 8)];
            bytes = new byte[(bytes.Length + 1) & ~1];
            for (int i = 0; i < bits.Count; i++)
            {
                if (bits[i])
                {
                    bytes[i / 8] |= (byte)(1 << (i % 8));
                }
            }

            return bytes;
        }

        // Bytes with a zero in every bit 7: the unary part of a word is at most 7 ones, so the entropy decoder neither runs out of code nor reads an
        // escape, and the values are not all zero.
        // A file of versions 1 to 3 made of a fixture's first 80 bytes (the stored WAV header and the WavPack header, which states a sample count of about 2^31)
        // and noise in place of its bitstream, so the decoder reads and decodes words until the data ends.
        internal static byte[] LegacyNoise(string fixture, int bytes = LegacyNoiseBytes)
        {
            byte[] head = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "wavpack", "legacy", fixture))[..80];
            BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(60), int.MaxValue);
            return [.. head, .. Noise(new Random(7), bytes)];
        }

        // The same with a bitstream of zero bits, the cheapest code outside zero runs: a word of 2 bits.
        internal static byte[] LegacyZeros(string fixture, int bytes, uint samples = int.MaxValue)
        {
            byte[] head = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "wavpack", "legacy", fixture))[..80];
            BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(60), samples);
            return [.. head, .. new byte[bytes]];
        }

        // The same in the extreme mode with the bitstream made of the longest zero-run code (32 ones, a zero, 31 ones: 8 bytes for 2^32 - 1 words), after which a word costs
        // no bit at all: where a byte of a legitimate file carries the most samples.
        internal static byte[] LegacyZeroRuns(string fixture, int bytes)
        {
            byte[] head = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "wavpack", "legacy", fixture))[..80];
            BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(60), int.MaxValue);
            byte[] run = [0xFF, 0xFF, 0xFF, 0xFF, 0xFE, 0xFF, 0xFF, 0xFF];
            byte[] body = new byte[bytes / run.Length * run.Length];
            for (int i = 0; i < body.Length; i += run.Length)
            {
                run.CopyTo(body, i);
            }

            return [.. head, .. body];
        }

        internal const int LegacyNoiseBytes = 6 << 20;

        internal static byte[] Noise(Random random, int length)
        {
            byte[] bytes = new byte[length];
            random.NextBytes(bytes);
            for (int i = 0; i < bytes.Length; i++)
            {
                bytes[i] &= 0x7F;
            }

            return bytes;
        }

        internal static byte[] EntropyVariables(int channels, int log)
        {
            byte[] data = new byte[channels == 1 ? 6 : 12];
            for (int i = 0; i < data.Length / 2; i++)
            {
                data[2 * i + 1] = (byte)log;
            }

            return WavPackBuilder.Sub(0x05, data);
        }

        internal static uint Flags(int channels) => channels == 1 ? BaseFlags : (BaseFlags & ~4u);

        // The review's worst case: mono blocks of 196,607 samples whose bitstream codes one zero run (8 bytes), 16 passes of the terms.
        public static byte[] ZeroRuns(int[] terms, int channels, long target = Target)
        {
            const uint samples = 196_607;
            int blocks = (int)(target / ((long)samples * channels * (WavPackPassWork(16) + 32))) + 1;
            var all = new List<byte[]>();
            for (int i = 0; i < blocks; i++)
            {
                all.Add(Block(Flags(channels), samples, i * (long)samples, Terms(terms, 16), EntropyVariables(channels, 0), WavPackBuilder.Sub(0x0A, ZeroRun(samples * channels))));
            }

            return WavPackBuilder.Concat(all);
        }

        // 16 passes of these terms over noise, blocks of 4,096 samples. The units of a block are the fixed work of its samples, 16 a byte of the
        // bitstream and 8 a pass.
        public static byte[] Passes(int[] terms, int channels, long target = Target)
        {
            const uint samples = 4096;
            long unitsPerBlock = samples * channels * (32 + WavPackPassWork(16)) + (16L * samples * channels * 12 / 8);
            int blocks = (int)(target / unitsPerBlock);
            var random = new Random(terms.Sum() + channels);
            var all = new List<byte[]>();
            for (int i = 0; i < blocks; i++)
            {
                all.Add(Block(Flags(channels), samples, i * (long)samples, Terms(terms, 16), EntropyVariables(channels, 7), WavPackBuilder.Sub(0x0A, Noise(random, (int)(samples * channels * 12 / 8)))));
            }

            return WavPackBuilder.Concat(all);
        }

        // Hybrid blocks with a bitrate accumulator of 0, so the error limit is 1 and the search for a value reads a bit a step down from medians of
        // 2^24: about 20 bits a sample, 16 units a byte of them.
        public static byte[] HybridSearch(long target = Target)
        {
            const uint samples = 4096;
            long unitsPerBlock = samples * (32 + (16 * 30 / 8));
            int blocks = (int)((target / 2) / unitsPerBlock);
            var random = new Random(24);
            var all = new List<byte[]>();
            for (int i = 0; i < blocks; i++)
            {
                all.Add(Block(Flags(1) | 8, samples, i * (long)samples, WavPackBuilder.Sub(0x06, new byte[2]), EntropyVariables(1, 24), WavPackBuilder.Sub(0x0A, Noise(random, (int)(samples * 30 / 8 + 1) & ~1))));
            }

            return WavPackBuilder.Concat(all);
        }

        // Floats with a shift of 31 and a maximum exponent of 255 over zero runs: one pass of term 1 with weight 1024 and a decorrelation sample of
        // 1 makes every sample 1, which the shift turns into int.MinValue (negated, still negative) and then 0 after one more shift, where libwavpack's loop
        // counts the exponent down one step at a time.
        public static byte[] CraftedFloats(long target = Target)
        {
            const uint samples = 196_607;
            int blocks = (int)(target / ((long)samples * (22 + 16 + 16 + 8))) + 1;
            uint flags = (Flags(1) & ~3u) | 3 | 0x80u;
            var all = new List<byte[]>();
            for (int i = 0; i < blocks; i++)
            {
                all.Add(Block(flags, samples, i * (long)samples,
                    WavPackBuilder.Sub(0x02, [(byte)((1 + 5) | (2 << 5))]),
                    WavPackBuilder.Sub(0x03, [127]),
                    WavPackBuilder.Sub(0x04, [0, 1]),
                    EntropyVariables(1, 0),
                    WavPackBuilder.Sub(0x08, [0, 31, 255, 0]),
                    WavPackBuilder.Sub(0x0A, ZeroRun(samples))));
            }

            return WavPackBuilder.Concat(all);
        }

        // Blocks whose bitstream ends after a few words: each is muted, and charged its samples all the same.
        public static byte[] MutedBlocks(long target = Target)
        {
            const uint samples = 196_607;
            int blocks = (int)(target / ((long)samples * (WavPackPassWork(16) + 32))) + 1;
            var all = new List<byte[]>();
            for (int i = 0; i < blocks; i++)
            {
                all.Add(Block(Flags(1), samples, i * (long)samples, Terms([17], 16), EntropyVariables(1, 7), WavPackBuilder.Sub(0x0A, new byte[16])));
            }

            return WavPackBuilder.Concat(all);
        }

        // Mono blocks of 196,607 samples that are each a set of their own in a stream of 100 channels: no set completes. Every block is charged.
        public static byte[] SetsThatNeverComplete(long target = Target)
        {
            const uint samples = 196_607;
            int blocks = (int)(target / ((long)samples * (WavPackPassWork(16) + 32))) + 1;
            var all = new List<byte[]>();
            for (int i = 0; i < blocks; i++)
            {
                var parts = new List<byte[]>();
                if (i == 0)
                {
                    parts.Add(WavPackBuilder.Sub(0x0D, [99, 99, 0, 0, 0, 0]));
                }

                parts.AddRange([Terms([17], 16), EntropyVariables(1, 0), WavPackBuilder.Sub(0x0A, ZeroRun(samples))]);
                all.Add(Block(Flags(1), samples, i * (long)samples, [.. parts]));
            }

            return WavPackBuilder.Concat(all);
        }

        // One set of 1,024 mono blocks of 8,192 samples each (2^23 samples over all channels, within the ceiling of a set): the decoder keeps the planes
        // of the set, which must not be copied again for every block. Each sample is charged 16 and 24 units, no passes.
        public static byte[] WideSet(int channels = 1024, uint samples = 8192)
        {
            int last = channels - 1;
            byte[] info = [(byte)last, (byte)last, (byte)(((last >> 8) & 0xF) | (((last >> 8) & 0xF) << 4)), 0, 0, 0];
            var all = new List<byte[]>();
            for (int i = 0; i < channels; i++)
            {
                uint flags = (BaseFlags & ~0x1800u) | (i == 0 ? 0x800u : 0) | (i == channels - 1 ? 0x1000u : 0);
                var parts = new List<byte[]>();
                if (i == 0)
                {
                    parts.Add(WavPackBuilder.Sub(0x0D, info));
                }

                parts.AddRange([EntropyVariables(1, 0), WavPackBuilder.Sub(0x0A, ZeroRun(samples))]);
                all.Add(Block(flags, samples, 0, [.. parts]));
            }

            return WavPackBuilder.Concat(all);
        }

        // DSD blocks of about 400 bytes whose fast-mode tables cost 57,000 steps to set up and which state 100 bytes of audio: the setup is the
        // block's cost. The table of each of the 32 bins holds one byte value with probability 1 and a run of zeros.
        public static byte[] SmallDsdBlocks(long target = Target)
        {
            const uint samples = 100;
            byte[] dsd = [.. new byte[] { 4, 1, 5, 2 }, .. Enumerable.Range(0, 32).SelectMany(_ => new byte[] { 1, 255, 4 }), 0, 0, 0, 0, 0, .. new byte[300]];
            long unitsPerBlock = 57_344 + (16L * dsd.Length) + (samples * (13 + 32));
            int blocks = (int)(target / unitsPerBlock);
            uint flags = Flags(1) | 0x80000000;
            var all = new List<byte[]>();
            for (int i = 0; i < blocks; i++)
            {
                all.Add(Block(flags, samples, i * (long)samples, WavPackBuilder.Sub(0x0E, dsd)));
            }

            return WavPackBuilder.Concat(all);
        }

        // Mono DSD blocks in the fast mode with 5 history bits: a table of 1 for every byte value in every bin, then bytes the range decoder
        // reads as it goes.
        public static byte[] DsdFast(long target = Target)
        {
            const uint samples = 50_000;
            Random random = new(5);
            long unitsPerBlock = 57_344 + (16L * (samples + 8300)) + (samples * (13 + 32));
            int blocks = (int)(target / unitsPerBlock);
            uint flags = Flags(1) | 0x80000000;
            var all = new List<byte[]>();
            for (int i = 0; i < blocks; i++)
            {
                byte[] payload = new byte[samples + 8];
                random.NextBytes(payload);
                byte[] dsd = [.. new byte[] { 4, 1, 5, 255 }, .. Enumerable.Repeat((byte)1, 32 * 256), .. payload];
                all.Add(Block(flags, samples, i * (long)samples, WavPackBuilder.Sub(0x0E, dsd)));
            }

            return WavPackBuilder.Concat(all);
        }

        // Mono blocks of 196,607 samples of this many bytes whose bitstream codes one zero run, with this many passes of term 17.
        public static byte[] FewPasses(int passes, int bytes, long target = Target)
        {
            const uint samples = 196_607;
            long perSample = DecodeWork.ForSample(bytes) + StreamDecoder.WorkPerPcmSample + (passes * StreamDecoder.WorkPerPass);
            int blocks = (int)(target / ((long)samples * perSample)) + 1;
            uint flags = (Flags(1) & ~3u) | (uint)(bytes - 1);
            var all = new List<byte[]>();
            for (int i = 0; i < blocks; i++)
            {
                var parts = new List<byte[]>();
                if (passes > 0)
                {
                    parts.Add(Terms([17], passes));
                }

                parts.Add(EntropyVariables(1, 0));
                parts.Add(WavPackBuilder.Sub(0x0A, ZeroRun(samples)));
                all.Add(Block(flags, samples, i * (long)samples, [.. parts]));
            }

            return WavPackBuilder.Concat(all);
        }

        // The blocks of a fixture, repeated until their units come to the target. The units of one pass are counted by decoding it once.
        public static byte[] Repeated(string file)
        {
            byte[] bytes = File.ReadAllBytes(WavPackBuilder.FixturePath(file));
            List<byte[]> blocks = WavPackBuilder.Split(bytes);
            var once = new Case("wavpack-once", WavPackBuilder.Concat(blocks));
            (_, long units, _) = Run(once, decode: true);
            int copies = (int)Math.Max(1, (Target + units - 1) / units);
            return WavPackBuilder.Concat(Enumerable.Repeat(blocks, copies).SelectMany(b => b));
        }

        // The same for a main file and its correction file: both are repeated block for block, so the correction block of each copy matches its main block.
        public static (byte[] Main, byte[] Companion) RepeatedPair(string file, string correction)
        {
            List<byte[]> blocks = WavPackBuilder.Split(File.ReadAllBytes(WavPackBuilder.FixturePath(file)));
            List<byte[]> corrections = WavPackBuilder.Split(File.ReadAllBytes(WavPackBuilder.FixturePath(correction)));
            var once = new Case("wavpack-once", WavPackBuilder.Concat(blocks), Companion: WavPackBuilder.Concat(corrections));
            (_, long units, _) = Run(once, decode: true);
            int copies = (int)Math.Max(1, (Target + units - 1) / units);
            return (WavPackBuilder.Concat(Enumerable.Repeat(blocks, copies).SelectMany(b => b)), WavPackBuilder.Concat(Enumerable.Repeat(corrections, copies).SelectMany(b => b)));
        }
    }

    // ALAC: the whole frames of an encoder's fixture, repeated in an MP4 file until the units come to the target.
    internal static class AlacCases
    {
        public static byte[] Repeated(string file)
        {
            string name = "alac/" + file;
            byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, name));
            System.Text.Json.JsonElement manifest = Fixtures.LoadMpegManifest(name);
            Node cookieNode = Find(Fixtures.AnalyzeMpeg(name).Root, "Magic Cookie")!;
            byte[] cookie = data[(int)cookieNode.Offset..(int)(cookieNode.Offset + cookieNode.Length)];
            System.Text.Json.JsonElement info = manifest.GetProperty("cookie");
            int frameLength = info.GetProperty("frame_length").GetInt32();
            List<byte[]> frames = [.. manifest.GetProperty("frames").EnumerateArray().Where(f => f.GetProperty("samples").GetInt32() == frameLength)
                .Select(f => data[f.GetProperty("offset").GetInt32()..(f.GetProperty("offset").GetInt32() + f.GetProperty("size").GetInt32())])];
            int channels = info.GetProperty("channels").GetInt32();
            int bits = info.GetProperty("bit_depth").GetInt32();
            uint rate = info.GetProperty("rate").GetUInt32();
            byte[] once = AlacBuilder.M4a(frames, cookie, channels, bits, rate, frameLength);
            (_, long units, _) = Run(new Case("alac-once", once), decode: true);
            int copies = (int)Math.Max(1, (Target + units - 1) / units);
            return AlacBuilder.M4a([.. Enumerable.Repeat(frames, copies).SelectMany(f => f)], cookie, channels, bits, rate, frameLength);
        }

        private static Node? Find(Node node, string name) => node.Name == name ? node : node.Children.Select(c => Find(c, name)).FirstOrDefault(n => n is not null);
    }

    internal static class TrueHdCases
    {
        // The units of a fixture, repeated until they come to the target: each pass starts with a major sync and its restart header, so the passes join.
        public static byte[] Repeated(string file)
        {
            byte[] bytes = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "truehd", file));
            return RepeatedTo(bytes, file.EndsWith(".mlp", StringComparison.Ordinal) ? "mlp-once" : "truehd-once");
        }

        private static byte[] RepeatedTo(byte[] once, string name)
        {
            (_, long units, _) = Run(new Case(name, once), decode: true);
            int copies = (int)Math.Max(1, (Target + units - 1) / units);
            byte[] data = new byte[once.Length * copies];
            for (int i = 0; i < copies; i++)
            {
                once.CopyTo(data, i * once.Length);
            }

            return data;
        }

        // A stereo unit of 160 samples at 192 kHz in one block that restarts the substream: the encoder's major sync and restart header, then parameters
        // of the stages' worst cases for every channel: FIR and IIR filters of the given orders (a channel allows 8 taps in all), matrices with every
        // coefficient present, and lsbCount raw bits a sample (codebook 0). Repeated until the units come to the target, since each unit restarts; with repeat
        // false it is the one unit.
        public static byte[] Crafted(int firOrder, int iirOrder, int matrices, int lsbCount = 8, bool repeat = true)
        {
            byte[] fixture = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "truehd", "external-truehd-stereo-192k-24.thd"));
            const int headerBits = 133;
            const int substreamStart = 34;
            var w = new BitWriter();
            w.Write(1, 1);
            w.Write(1, 1);
            for (int i = 0; i < headerBits; i++)
            {
                int at = (substreamStart * 8) + 2 + i;
                w.Write((ulong)((fixture[at >> 3] >> (7 - (at & 7))) & 1), 1);
            }

            w.Write(0, 1);
            w.Write(1, 1);
            w.Write(160, 9);
            w.Write(1, 1);
            w.Write((ulong)matrices, 4);
            for (int j = 0; j < matrices; j++)
            {
                w.Write((ulong)(j & 1), 4);
                w.Write(0, 4);
                w.Write(0, 1);
                for (int input = 0; input < 4; input++)
                {
                    w.Write(1, 1);
                    w.Write(1, 2);
                }
            }

            w.Write(1, 1);
            w.Write(0, 8);
            w.Write(1, 1);
            w.Write(0, 8);
            for (int c = 0; c < 2; c++)
            {
                w.Write(1, 1);
                WriteFilter(w, firOrder);
                WriteFilter(w, iirOrder);
                w.Write(0, 1);
                w.Write(0, 2);
                w.Write((ulong)lsbCount, 5);
            }

            for (int i = 0; i < 160 * 2 * lsbCount; i++)
            {
                w.Write((ulong)(((i * 2654435761L) >> 7) & 1), 1);
            }

            w.Write(1, 1);
            byte[] bits = w.ToArray();
            int padded = ((bits.Length + 1) / 2) * 2;
            byte[] body = new byte[padded];
            bits.CopyTo(body, 0);
            byte parity = 0xA9;
            foreach (byte b in body)
            {
                parity ^= b;
            }

            byte[] substream = [.. body, parity, Encspect.Formats.TrueHd.Checks.Substream(body)];
            byte[] unit = [.. fixture[..substreamStart], .. substream];
            int words = unit.Length / 2;
            unit[0] = (byte)((unit[0] & 0xF0) | (words >> 8));
            unit[1] = (byte)words;
            int end = substream.Length / 2;
            unit[32] = (byte)((unit[32] & 0xF0) | (end >> 8));
            unit[33] = (byte)end;
            TrueHdFindingTests.Refresh(unit, 0, unit.Length, hasSync: true);
            return repeat ? RepeatedTo(unit, "truehd-once") : unit;
        }

        private static void WriteFilter(BitWriter w, int order)
        {
            if (order == 0)
            {
                w.Write(0, 1);
                return;
            }

            w.Write(1, 1);
            w.Write((ulong)order, 4);
            w.Write(3, 4);
            w.Write(2, 5);
            w.Write(0, 3);
            for (int k = 0; k < order; k++)
            {
                w.Write(1, 2);
            }

            w.Write(0, 1);
        }
    }
}
