using Encspect.Core;

namespace Encspect.Host;

// mp3HD (docs/design/mp3hd.md, "What 'named and sized' can report"): an ordinary MP3 stream with the data that restores the original samples in an ID3v2
// frame XHD3 before it. The tag parser names the frame; only here are the frame, the stream's duration and the file's length known together, so this states
// the data's share of the file and its average bitrate, and that the figures and measurements are the MP3 stream's. Nothing is claimed about the data.
internal static class Mp3Hd
{
    private const string FrameId = "XHD3";

    // format is the name of the parser that read the data; the first stream after the tag decides whether the data fit, also in joined files.
    // An ID3v2 tag's size field has 28 bits. mp3hdEncoder 1.5.0 ends the file there, MP3 stream included, without a message (all 11 test files that would
    // have gone beyond the limit ended 436 to 28,760 bytes below it), so a tag this close to it is reported.
    private const long TagSizeLimit = (1L << 28) - 1;
    private const long NearTagSizeLimit = 1 << 16;
    private const int SamplesPerFrame = 1152;

    public static void Apply(IEnumerable<Node> leadingTags, string? format, IReadOnlyList<StreamInfo> streams, long fileLength, List<Finding> findings)
    {
        foreach (Node tag in leadingTags)
        {
            // The stream's nodes are read only for a tag this large: reading them builds them.
            if (streams.Count > 0 && format == "MPEG Audio" && streams[0].Codec == "MPEG-1 Layer III"
                && tag.Children.FirstOrDefault(c => c.Name == FrameId) is { } data
                && tag.Children.FirstOrDefault(c => c.Name == "Header")?.Children.FirstOrDefault(c => c.Name == "Size")?.Value?.AsInteger() is { } size
                && TagSizeLimit - size < NearTagSizeLimit
                // The encoder shortens the stream to whole frames where it stops, so an Original File Length block that states no multiple of 1,152 samples
                // shows a complete file. Without a block, the size alone says it may be cut.
                && !(OriginalLength(streams[0]) is { } samples && samples % SamplesPerFrame != 0))
            {
                findings.Add(new Finding(Severity.Info, "mp3hd.tag-size-limit",
                    $"The ID3v2 tag with the mp3HD data has {size} of at most {TagSizeLimit} bytes. mp3hdEncoder 1.5.0 stops the lossless data and the MP3 stream there without a message, so the recording may be cut short.",
                    data));
            }
        }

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
        string where = count == 1 ? $"an ID3v2 {FrameId} frame" : $"{count} ID3v2 {FrameId} frames";
        // The encoder takes MPEG-1's three sample rates, mono or stereo; no public source says what the format allows.
        if (format != "MPEG Audio" || audio.Codec != "MPEG-1 Layer III")
        {
            // mp3PRO and half-rate MP3+V state twice the core's rate, above what MPEG-2 Layer III goes to.
            int coreRate = audio.Codec == "MPEG-2 Layer III" && audio.SampleRate > 24000 ? audio.SampleRate / 2 : audio.SampleRate;
            string actual = format == "MPEG Audio" ? $"{audio.Codec} at {coreRate} Hz" : format == audio.Codec ? audio.Codec : $"{audio.Codec} in {(format is "AIFF" or "ASF" or "Ogg" ? "an" : "a")} {format} file";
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

        double duration = streams.Where(IsLayerIII).Sum(s => s.Duration);
        if (duration <= 0)
        {
            return;
        }

        string share = (bytes * 100.0 / fileLength).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
        long rate = (long)Math.Floor((bytes * 8.0 / duration / 1000.0) + 0.5);
        findings.Add(new Finding(Severity.Info, "mp3hd.lossless-data",
            $"The file is MP3 with mp3HD lossless data: {Counts.Of(bytes, "byte", "bytes")} in {where}, {share}% of the file and {rate} kbit/s on average over the MP3 stream's duration (both computed from these sizes). It is not decoded: the format, the figures and the measurements are those of the MP3 stream, which is lossy, and whether the data still belong to it cannot be checked.",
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

    private static long? OriginalLength(StreamInfo stream) =>
        Leading(stream.Nodes[0]).FirstOrDefault(c => c.Name == "Original File Length")?.Children.FirstOrDefault(c => c.Name == "Original Length")?.Value?.AsInteger();

    // A region's own nodes, which come before its frames: the frames' nodes are not all built for them.
    private static IEnumerable<Node> Leading(Node region) => region.Children.TakeWhile(c => c.Name != "Frame");

    private static bool IsLayerIII(StreamInfo s) => s.Codec.StartsWith("MPEG-", StringComparison.Ordinal) && s.Codec.EndsWith("Layer III", StringComparison.Ordinal);
}
