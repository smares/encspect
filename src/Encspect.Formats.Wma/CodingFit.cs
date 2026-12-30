using Encspect.Core;

namespace Encspect.Formats.Wma;

// Whether the frames read can be the audio the container states: data read as another coding than its own mostly fails a check of that coding's syntax, but some pass
// for a handful of frames and leave the rest unread without a word. The frames' samples are compared with the container's length and with what the packets' bytes
// hold at the format's byte rate; only a count far off both is a finding, since a cut file states the whole length and a variable bitrate or a wrong byte rate
// moves the other. Without a stated length nothing is judged: a byte rate alone can be far from the stream's own (docs/formats/asf-wma.md).
internal sealed class CodingFit
{
    // The factor a count must be off by. The lowest figure of a file of the right coding seen is 0.19 of its expected samples.
    private const int Factor = 8;

    private long _bytes;

    public IEnumerable<MappedBytes> Count(IEnumerable<MappedBytes> packets)
    {
        foreach (MappedBytes packet in packets)
        {
            _bytes += packet.Length;
            yield return packet;
        }
    }

    // samples: those of the frames read, the ones counted as lost included. isPartial: a records limit ended the reading.
    public void Check(FindingCollector findings, Node at, CodecConfiguration? configuration, int rate, long samples, bool isPartial)
    {
        int bytesPerSecond = configuration?.Format?.BytesPerSecond ?? 0;
        double? stated = configuration?.DurationSamples ?? configuration?.SpanSamples;
        double? held = bytesPerSecond > 0 && rate > 0 ? _bytes * (double)rate / bytesPerSecond : null;
        if (isPartial || rate <= 0 || stated is not { } length || length < rate || held < rate)
        {
            return;
        }

        bool isFewer = samples * (double)Factor < length && !(samples * (double)Factor >= held);
        // More samples than the bytes hold is what a variable bitrate gives in silence, so only the stated length can say it.
        bool isMore = samples > Factor * length && !(samples <= Factor * held);
        if (!isFewer && !isMore)
        {
            return;
        }

        var figures = new List<string>(2) { $"the {Counts.Number(Math.Floor(length + 0.5), 0)} of the container's length" };
        if (held is { } expected)
        {
            figures.Add($"the {Counts.Number(Math.Floor(expected + 0.5), 0)} that {Counts.Number(_bytes)} bytes of packets hold at the format's {Counts.Number(bytesPerSecond)} bytes a second");
        }

        findings.AddNow(Severity.Warning, "wma.coding-mismatch",
            $"The frames read give {Counts.Of(samples, "sample", "samples")}, {(isFewer ? "under an eighth of" : "over eight times")} {string.Join(" and of ", figures)}: the data are probably not of the coding the container states.", at);
    }
}
