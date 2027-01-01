using System.Text;
using System.Text.Json;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.PcmDump;

// Writes the PCM that Encspect's decoders deliver, for the cross-check scripts (scripts/fixtures/compare_pcm.py): the library with an Output
// sink, nothing more. For each file and each decoded stream it writes <number>-<name>.s<index>.pcm, the samples in the canonical layout of
// CanonicalPcm (interleaved, little-endian, floats as IEEE 754 singles), and one <number>-<name>.pcm.json that says what the files hold: the stream's
// format and the blocks as runs of [position, samples], untrimmed and at the coded stage, so that a position a decoder withheld or lost is a
// jump between runs. Not shipped (docs/design/lossy-decoders.md, "The PCM cross-checks").
internal static class Program
{
    private static bool s_coreOnly;
    private static bool s_measure;
    private static Action<long, double[][]>? s_plusVNoise;
    private static int s_surroundCoreNoise;
    private static readonly Encspect.Formats.MpegAudio.MpegAudioParser s_corePlain = new() { FeedsLostFramesAsCore = true, DecodesSurroundAsCore = true };

    private static int Main(string[] args)
    {
        bool isHelp = args.Length > 0 && args[0] is "-h" or "--help";
        if (args.Length < 2 || isHelp)
        {
            Console.Error.WriteLine("usage: PcmDump [--core] [--plusv-noise <file>] [--surround-core-noise <seed>] [--measure] [--integer-core [--doubled]] <output folder> <audio file>...");
            return isHelp ? 0 : 2;
        }

        // --plusv-noise: the MP3+V decoder takes its noise bands from a file (seven bands of 64-bit floats one after another, each a value per sample at half the output
        // rate from the stream's start), for the cross-check with the reference program's own noise.
        if (args[0] == "--plusv-noise")
        {
            s_plusVNoise = RecordedNoise(args[1]);
            args = args[2..];
        }

        // --surround-core-noise: noise at rounding level on the MP3 Surround decoder's downmix, for the cross-check's test of core precision (check_mp3_surround.py).
        if (args[0] == "--surround-core-noise")
        {
            s_surroundCoreNoise = int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture);
            args = args[2..];
        }

        // --core: an mp3PRO, MP3+V or MP3 Surround stream is decoded by its Layer III core alone, at the core's rate and positions, as the reference decoders play it.
        if (args[0] == "--core")
        {
            s_coreOnly = true;
            args = args[1..];
        }

        // --measure: the measurements run too, for the figures the cross-checks read from the report (the samples left out as "no SBR header").
        if (args[0] == "--measure")
        {
            s_measure = true;
            args = args[1..];
        }

        // --integer-core: the DTS core's samples in integers (<number>-<name>.core, 32-bit little endian, the channels of a sample together in the core's order), at twice
        // the sampling frequency with --doubled (crosscheck_dts_core.py).
        if (args[0] == "--integer-core")
        {
            bool isDoubled = args[1] == "--doubled";
            args = args[(isDoubled ? 2 : 1)..];
            return DumpIntegerCores(args, isDoubled);
        }

        Directory.CreateDirectory(args[0]);
        int failures = 0;
        int input = 0;
        foreach (string path in args.Skip(1))
        {
            try
            {
                Dump(args[0], path, input++);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"{path}: {ex.Message}");
                failures++;
            }
        }

        return failures == 0 ? 0 : 1;
    }

    private static int DumpIntegerCores(string[] args, bool isDoubled)
    {
        Directory.CreateDirectory(args[0]);
        int failures = 0;
        for (int i = 1; i < args.Length; i++)
        {
            using FileStream file = File.OpenRead(args[i]);
            IntegerCoreProbe probe = IntegerCoreProbe.Run(file, isDoubled);
            foreach (string problem in probe.Problems)
            {
                Console.Error.WriteLine($"{args[i]}: {problem}");
                failures++;
            }

            using FileStream output = File.Create(Path.Combine(args[0], string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{i - 1:D4}-{Path.GetFileName(args[i])}.core")));
            output.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(probe.Samples));
        }

        return failures == 0 ? 0 : 1;
    }

    private sealed class DumpSink(string pcmPath, PcmFormat format, int index, string codec, Node node) : IPcmSink, IDisposable
    {
        private readonly FileStream _file = File.Create(pcmPath);
        private readonly List<long[]> _runs = [];
        private byte[] _buffer = [];

        public Node Node => node;

        public int Index { get; set; } = index;

        public void Write(PcmBlock block)
        {
            int bytes = checked((int)CanonicalPcm.ByteCount(block, format.BitsPerSample));
            if (_buffer.Length < bytes)
            {
                _buffer = new byte[bytes];
            }

            CanonicalPcm.Write(block, format.BitsPerSample, _buffer);
            _file.Write(_buffer, 0, bytes);
            if (block.Length == 0)
            {
                return;
            }

            if (_runs.Count > 0 && _runs[^1][0] + _runs[^1][1] == block.Position)
            {
                _runs[^1][1] += block.Length;
            }
            else
            {
                _runs.Add([block.Position, block.Length]);
            }
        }

        public void End(long samples)
        {
        }

        public void Dispose() => _file.Dispose();

        public void WriteJson(Utf8JsonWriter writer, int reportIndex, string streamCodec, long noSbrHeader, bool noSbrHeaderLeads)
        {
            writer.WriteStartObject();
            writer.WriteNumber("index", reportIndex);
            writer.WriteString("codec", codec);
            writer.WriteString("streamCodec", streamCodec);
            writer.WriteNumber("sampleRate", format.SampleRate);
            writer.WriteNumber("channels", format.Channels);
            writer.WriteString("format", format.Format == SampleFormat.Integer ? "integer" : format.Format == SampleFormat.Float32 ? "float32" : "float64");
            writer.WriteNumber("bitsPerSample", format.BitsPerSample);
            if (format.ChannelLayout is { } layout)
            {
                writer.WriteStartArray("channelLayout");
                foreach (Speaker speaker in layout)
                {
                    writer.WriteStringValue(ChannelLayouts.Name(speaker));
                }

                writer.WriteEndArray();
            }

            writer.WriteString("pcm", Path.GetFileName(pcmPath));
            writer.WriteNumber("samples", _runs.Sum(r => r[1]));

            // The samples the measurements leave out because no SBR header was accepted yet (HE-AAC), with whether they are the first written samples (noSbrHeaderLeads: all of the leading withheld ones, nothing trimmed before them): written, and not part of what a cross-check holds to a bound.
            writer.WriteNumber("noSbrHeaderSamples", noSbrHeader);
            writer.WriteBoolean("noSbrHeaderLeads", noSbrHeaderLeads);
            writer.WriteStartArray("runs");
            foreach (long[] run in _runs)
            {
                writer.WriteStartArray();
                writer.WriteNumberValue(run[0]);
                writer.WriteNumberValue(run[1]);
                writer.WriteEndArray();
            }

            writer.WriteEndArray();

            // The byte offsets of the stream's frames in the file, in order: a script that aligns another decoder's output by byte offset needs the frames the analyzer counts, decoded or withheld.
            writer.WriteStartArray("frameOffsets");
            foreach (Node child in node.Children)
            {
                if (child.Kind == NodeKind.Frame)
                {
                    writer.WriteNumberValue(child.Offset);
                }
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }
    }

    private static Action<long, double[][]> RecordedNoise(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        double[] values = new double[bytes.Length / sizeof(double)];
        Buffer.BlockCopy(bytes, 0, values, 0, values.Length * sizeof(double));
        int length = values.Length / 7;
        return (position, into) =>
        {
            for (int b = 0; b < 7; b++)
            {
                for (int i = 0; i < into[b].Length; i++)
                {
                    into[b][i] = position + i < length ? values[(b * length) + position + i] : 0;
                }
            }
        };
    }

    private static Analyzer CreateAnalyzer() => s_surroundCoreNoise != 0
        ? new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats, DefaultParsers.Codecs, DefaultParsers.Decoders.Select(d => d.Id == "mp3surround" ? new Encspect.Formats.MpegAudio.Decoding.SurroundDecoder { CoreNoiseSeed = s_surroundCoreNoise } : d))
        : s_plusVNoise is not null
        ? new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats, DefaultParsers.Codecs, DefaultParsers.Decoders.Select(d => d.Id == "mp3v" ? new Encspect.Formats.MpegAudio.Decoding.PlusVDecoder { NoiseSource = s_plusVNoise } : d))
        : s_coreOnly
        ? new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats.Select(CoreOnlyParser), DefaultParsers.Codecs.Select(CoreOnlyParser), DefaultParsers.Decoders.Select(d => d.Id is "mp3pro" or "mp3v" ? new CoreOnlyDecoder(d.Id) : d))
        : Analyzer.CreateDefault();

    // A lost frame's element is no reason to drop its core frame: the reference decoders play the core as the plain decoder does.
    private static T CoreOnlyParser<T>(T parser) => parser is Encspect.Formats.MpegAudio.MpegAudioParser ? (T)(object)s_corePlain : parser;

    // Stands in for the mp3PRO decoder: the plain MPEG audio decoder over the core's frames, with the positions the feed scaled to the output rate brought back to the core's.
    private sealed class CoreOnlyDecoder(string id) : IDecoder
    {
        private readonly Encspect.Formats.MpegAudio.Decoding.MpegDecoder _plain = new();

        public string Id => id;

        public bool DeclaresChecksums => false;

        public long WorkPerInputByte => _plain.WorkPerInputByte;

        public IFrameDecoder Open(DecodeContext context) => new Core(_plain.Open(context));

        private sealed class Core(IFrameDecoder inner) : IFrameDecoder
        {
            // The feed scaled the positions by 1 (a full-rate MP3+V stream) or 2; the frame's header tells the core's own samples.
            public int Decode(in CodedFrame frame)
            {
                int scale = frame.Bytes.Length >= 4 && (frame.Bytes.Span[1] & 0x18) == 0x18 ? 1 : 2;
                return scale * inner.Decode(frame with { FirstSample = frame.FirstSample / scale, Samples = frame.Samples / scale });
            }

            public IReadOnlyList<ChecksumResult> Finish(DecodeEnd end) => inner.Finish(end);
        }
    }

    private static void Dump(string folder, string path, int ordinal)
    {
        // Two inputs of the same name in different folders must not overwrite each other: the output names carry the input's number (ordinal).
        string name = Path.GetFileName(path);
        string stem = $"{ordinal:D4}-{name}";
        var sinks = new List<DumpSink>();
        try
        {
            var options = new AnalysisOptions
            {
                // An MPEG audio stream's extension bitstream lies beside it.
                Companions = CompanionSource.Beside(path),
                Decoding = new DecodeOptions
                {
                    Measure = s_measure ? new MeasureOptions() : null,
                    Output = stream =>
                    {
                        var sink = new DumpSink(Path.Combine(folder, $"{stem}.s{sinks.Count}.pcm"), stream.Format, sinks.Count, stream.CodecId, stream.Stream);
                        sinks.Add(sink);
                        return sink;
                    },
                },
            };

            using FileStream input = File.OpenRead(path);
            Report report = CreateAnalyzer().Analyze(name, input, options);
            foreach (DumpSink sink in sinks)
            {
                sink.Dispose();
            }

            using var json = new FileStream(Path.Combine(folder, stem + ".pcm.json"), FileMode.Create);
            using (var writer = new Utf8JsonWriter(json, new JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();
                writer.WriteString("file", path);
                writer.WriteStartArray("streams");
                foreach (DumpSink sink in sinks)
                {
                    int reportIndex = report.Streams.ToList().FindIndex(s => s.Nodes.Contains(sink.Node));
                    sink.WriteJson(writer, reportIndex, reportIndex >= 0 ? report.Streams[reportIndex].Codec : "", reportIndex >= 0 ? report.Streams[reportIndex].Measurements?.WithheldByReason.NoSbrHeader ?? 0 : 0,
                        reportIndex >= 0 && report.Streams[reportIndex].Measurements is { } m && (m.Samples == 0 || m.LeadingWithheldSamples == m.WithheldByReason.NoSbrHeader) && m.LeadingTrimmedSamples == 0);
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            Console.WriteLine($"{name}: {sinks.Count} decoded {(sinks.Count == 1 ? "stream" : "streams")}");
        }
        finally
        {
            foreach (DumpSink sink in sinks)
            {
                sink.Dispose();
            }
        }
    }
}
