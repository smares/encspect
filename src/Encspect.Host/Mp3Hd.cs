using Encspect.Core;

namespace Encspect.Host;

// mp3HD (docs/design/mp3hd.md, "What 'named and sized' can report"): an ordinary MP3 stream with the data that restores the original samples in an ID3v2
// frame XHD3 before it. The tag parser names the frame; only here are the frame, the stream's duration and the file's length known together, so this states
// the data's share of the file and its average bitrate, and that the figures and measurements are the MP3 stream's. Nothing is claimed about the data.
internal static class Mp3Hd
{
    private const string FrameId = "XHD3";

    public static void Apply(IEnumerable<Node> leadingTags, IReadOnlyList<StreamInfo> streams, long fileLength, List<Finding> findings)
    {
        double duration = streams.Where(IsLayerIII).Sum(s => s.Duration);
        if (duration <= 0 || fileLength <= 0)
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
            bytes += size.Value!.AsInteger()!.Value;
        }

        if (first is null)
        {
            return;
        }

        string where = count == 1 ? $"an ID3v2 {FrameId} frame" : $"{count} ID3v2 {FrameId} frames";
        string share = (bytes * 100.0 / fileLength).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
        long rate = (long)Math.Floor((bytes * 8.0 / duration / 1000.0) + 0.5);
        findings.Add(new Finding(Severity.Info, "mp3hd.lossless-data",
            $"The file is MP3 with mp3HD lossless data: {Counts.Of(bytes, "byte", "bytes")} in {where}, {share}% of the file and {rate} kbit/s on average over the MP3 stream's duration (both computed from these sizes). It is not decoded: the format, the figures and the measurements are those of the MP3 stream, which is lossy, and whether the data still belong to it cannot be checked.",
            first));
    }

    private static bool IsLayerIII(StreamInfo s) => s.Codec.StartsWith("MPEG-", StringComparison.Ordinal) && s.Codec.EndsWith("Layer III", StringComparison.Ordinal);
}
