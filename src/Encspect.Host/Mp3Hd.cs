using Encspect.Core;

namespace Encspect.Host;

// mp3HD (docs/design/mp3hd.md): an ordinary MP3 stream with the data that restores the original samples in an ID3v2 frame XHD3 before it. The MPEG audio parser
// reads the data where MPEG-1 Layer III follows; this states what no parser sees (mp3hd.unexpected-stream) and
// their share of the file and average bitrate, known only where the frame, the stream's duration and the file's length are together.
internal static class Mp3Hd
{
    private const string FrameId = "XHD3";

    // format is the name of the parser that read the data; the first stream after the tag decides whether the data fit, also in joined files.
    public static void Apply(IEnumerable<Node> leadingTags, string? format, IReadOnlyList<StreamInfo> streams, long fileLength, List<Finding> findings)
    {
        if (streams.Count == 0 || fileLength <= 0)
        {
            return;
        }

        // The size the frame states, as stored: a compressed frame's content inflates to any size. Repeated frames are one finding with their sum.
        Node? first = null;
        int count = 0;
        long bytes = 0;
        foreach (Node frame in leadingTags.SelectMany(t => t.Children).Where(c => c.Name == FrameId))
        {
            if (frame.Children.All(c => c.Name != "Lossless Data")
                || frame.Children.FirstOrDefault(c => c.Name == "Header")?.Children.FirstOrDefault(c => c.Name == "Size") is not { } size)
            {
                continue;
            }

            first ??= frame;
            count++;
            // A frame cut short stores less than it declares (the frame header is ten bytes).
            bytes += Math.Min(size.Value!.AsInteger()!.Value, frame.Length - 10);
        }

        if (first is null)
        {
            return;
        }

        StreamInfo audio = streams[0];
        string where = count == 1 ? $"an ID3v2 {FrameId} frame" : $"{Counts.Number(count)} ID3v2 {FrameId} frames";
        // The encoder takes MPEG-1's three sample rates, mono or stereo; no public source says what the format allows.
        bool isDecoded = audio.Codec == "mp3HD";
        if (format != "MPEG Audio" || (!isDecoded && audio.Codec != "MPEG-1 Layer III"))
        {
            // mp3PRO and half-rate MP3+V state twice the core's rate, above what MPEG-2 Layer III goes to.
            int coreRate = audio.Codec == "MPEG-2 Layer III" && audio.SampleRate > 24000 ? audio.SampleRate / 2 : audio.SampleRate;
            string actual = format == "MPEG Audio" ? $"{audio.Codec} at {Counts.Number(coreRate)} Hz" : format == audio.Codec ? audio.Codec : $"{audio.Codec} in {(format is "AAC" or "AC-3" or "AIFF" or "ASF" or "MP4" or "MPEG-2 Extension Bitstream" or "Ogg" or "OptimFROG" ? "an" : "a")} {format} file";
            findings.Add(new Finding(Severity.Warning, "mp3hd.unexpected-stream",
                $"The tag holds mp3HD data of {Counts.Of(bytes, "byte", "bytes")} in {where}, but the file's audio is {actual}; the mp3HD encoder writes them only for MP3 at 32, 44.1 or 48 kHz, so they probably do not belong to this audio.",
                first));
            return;
        }

        // No known encoder writes a file that is mp3HD and also MP3 Surround or MP3+V (the lead, 2026-12-24): each decoder still reads its own part.
        if (OtherExtension(audio) is { } extension)
        {
            findings.Add(new Finding(Severity.Warning, "mp3hd.unexpected-stream",
                $"The tag holds mp3HD data of {Counts.Of(bytes, "byte", "bytes")} in {where}, and the audio is {extension}; no known encoder writes both. The two are reported as they are.",
                first));
            return;
        }

        // A decoded stream's statistics give the two parts' bitrates.
        double duration = streams.Where(IsLayerIII).Sum(s => s.Duration);
        if (isDecoded || duration <= 0)
        {
            return;
        }

        string share = (bytes * 100.0 / fileLength).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
        long rate = (long)Math.Floor((bytes * 8.0 / duration / 1000.0) + 0.5);
        findings.Add(new Finding(Severity.Info, "mp3hd.lossless-data",
            $"The file is MP3 with mp3HD lossless data: {Counts.Of(bytes, "byte", "bytes")} in {where}, {share}% of the file and {Counts.Number(rate)} kbit/s on average over the MP3 stream's duration (both computed from these sizes). It is not decoded: the format, the figures and the measurements are those of the MP3 stream, which is lossy.",
            first));
    }

    // The extension of the stream's first run of frames: its Enhancement node starts where that run does, behind a header frame at most. Junk can lie before
    // the run, so the distance is from the first frame.
    private static string? OtherExtension(StreamInfo stream)
    {
        const int HeaderFrameBytes = 2048;
        Node region = stream.Nodes[0];
        long start = region.Children.FirstOrDefault(c => c.Name == "Frame")?.Offset ?? region.Offset;
        return Leading(region)
            .Where(c => c.Name == "Enhancement" && c.Offset - start < HeaderFrameBytes)
            .Select(c => c.Value!.ToString())
            .FirstOrDefault(v => v is "MP3 Surround" or "MP3+V (PlusV)");
    }

    // A region's own nodes, which come before its frames: the frames' nodes are not all built for them.
    private static IEnumerable<Node> Leading(Node region) => region.Children.TakeWhile(c => c.Name != "Frame");

    private static bool IsLayerIII(StreamInfo s) => s.Codec == "mp3HD" || (s.Codec.StartsWith("MPEG-", StringComparison.Ordinal) && s.Codec.EndsWith("Layer III", StringComparison.Ordinal));
}
