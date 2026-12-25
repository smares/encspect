using System.Globalization;
using Encspect.Core;

namespace Encspect.Host;

public static class ReportTextWriter
{
    private static readonly string Spaces = new(' ', 64);

    // Where --explain wraps the descriptions.
    private const int ExplainWidth = 100;

    public static void Write(Report report, TextWriter writer, bool showOffsets) => Write(report, writer, showOffsets, ReportFilter.All);

    public static void Write(Report report, TextWriter writer, bool showOffsets, ReportFilter filter) => Write(report, writer, showOffsets, filter, explain: false);

    // explain: write each node's description and topic, indented under its line.
    public static void Write(Report report, TextWriter writer, bool showOffsets, ReportFilter filter, bool explain)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(filter);

        writer.WriteLine(Escape(report.Source));
        WriteBody(report, writer, showOffsets, filter, explain);

        // A companion file is a report of its own with offsets in its own file, written after the file's report.
        foreach (CompanionReport companion in report.Companions)
        {
            writer.WriteLine();
            writer.WriteLine($"{Escape(companion.Report.Source)} ({(companion.Role switch
            {
                CompanionReport.Correction => "correction file",
                CompanionReport.Extension => "extension bitstream",
                _ => companion.Role,
            })})");
            WriteBody(companion.Report, writer, showOffsets, filter, explain);
        }
    }

    // One node and the nodes under it, as the report writes them (with the lines that hang on a
    // node, such as a stream's coding or a series anchored to it), the node's line indented as the
    // report's root. For a front end's Copy Node: the same form, not a new one.
    public static void WriteNode(Report report, Node node, TextWriter writer, bool showOffsets, ReportFilter filter)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(filter);

        WriteBody(report, writer, showOffsets, filter, explain: false, only: node);
    }

    // A finding as its line in the report's list: "[Warning] code: message", with its node's
    // location after it where offsets are shown.
    public static string Describe(Finding finding, bool showOffsets)
    {
        ArgumentNullException.ThrowIfNull(finding);

        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        WriteFinding(finding, writer, showOffsets);
        return writer.ToString();
    }

    private static void WriteFinding(Finding finding, TextWriter writer, bool showOffsets)
    {
        writer.Write($"[{finding.Severity}] {finding.Code}: {Escape(finding.Message)}");
        if (showOffsets && finding.Node is not null)
        {
            WriteLocation(finding.Node, writer);
        }
    }

    private static void WriteBody(Report report, TextWriter writer, bool showOffsets, ReportFilter filter, bool explain, Node? only = null)
    {
        Dictionary<Node, List<Series>> anchored = new(ReferenceEqualityComparer.Instance);
        foreach (Series series in report.Streams.SelectMany(s => s.Series).Where(s => s.Anchor is not null))
        {
            if (!anchored.TryGetValue(series.Anchor!, out List<Series>? list))
            {
                anchored[series.Anchor!] = list = [];
            }

            list.Add(series);
        }

        // The streams of a report that anchor category series to one node are told apart by their numbers.
        Dictionary<Node, List<(CategorySeries Series, int Stream)>> shares = new(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < report.Streams.Count; i++)
        {
            foreach (CategorySeries series in report.Streams[i].CategorySeries.Where(s => s.Anchor is not null && s.Time is not null))
            {
                if (!shares.TryGetValue(series.Anchor!, out List<(CategorySeries, int)>? list))
                {
                    shares[series.Anchor!] = list = [];
                }

                list.Add((series, i + 1));
            }
        }

        // Streams that share a node (the substreams of one file, or the runs of one configuration after another) each get their lines under it, told apart by their numbers.
        Dictionary<Node, List<(int Stream, string Text)>> verified = new(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < report.Streams.Count; i++)
        {
            StreamInfo stream = report.Streams[i];
            if (stream.Verification is { HasChecksums: true } && stream.Nodes.Count > 0)
            {
                if (!verified.TryGetValue(stream.Nodes[0], out List<(int, string)>? list))
                {
                    verified[stream.Nodes[0]] = list = [];
                }

                list.Add((i + 1, VerificationText.Describe(stream.Verification)));
            }
        }

        Dictionary<Node, List<(int Stream, string Text)>> corrections = new(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < report.Streams.Count; i++)
        {
            StreamInfo stream = report.Streams[i];
            if (stream.Correction is { } pairing && stream.Nodes.Count > 0)
            {
                if (!corrections.TryGetValue(stream.Nodes[0], out List<(int, string)>? list))
                {
                    corrections[stream.Nodes[0]] = list = [];
                }

                list.Add((i + 1, CorrectionText.Describe(pairing)));
            }
        }

        Dictionary<Node, List<(int Stream, string Text)>> extensions = new(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < report.Streams.Count; i++)
        {
            StreamInfo stream = report.Streams[i];
            if (stream.Extension is { } pairing && stream.Nodes.Count > 0)
            {
                if (!extensions.TryGetValue(stream.Nodes[0], out List<(int, string)>? list))
                {
                    extensions[stream.Nodes[0]] = list = [];
                }

                list.Add((i + 1, ExtensionText.Describe(pairing)));
            }
        }

        Dictionary<Node, List<(int Stream, IReadOnlyList<StatedLine> Lines, string? Omitted)>> stated = new(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < report.Streams.Count; i++)
        {
            StreamInfo stream = report.Streams[i];
            if (filter.ShowsStated && stream.Nodes.Count > 0 && stream.StatedLevels.Count > 0)
            {
                if (!stated.TryGetValue(stream.Nodes[0], out List<(int, IReadOnlyList<StatedLine>, string?)>? list))
                {
                    stated[stream.Nodes[0]] = list = [];
                }

                list.Add((i + 1, StatedText.Lines(stream), StatedText.Omitted(stream)));
            }
        }

        // The coding line, with the evidence about a file's history beside it: the processor claim and, where measured, the spectral cutoff and the low
        // bits unused, which then leave the measurements' lines.
        Dictionary<Node, List<(int Stream, string Text, List<(string Name, string Text, string Description, string? Topic)> Beside)>> coded = new(ReferenceEqualityComparer.Instance);
        Dictionary<Node, List<(int Stream, IReadOnlyList<MeasurementLine> Lines)>> measured = new(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < report.Streams.Count; i++)
        {
            StreamInfo stream = report.Streams[i];
            if (stream.Nodes.Count == 0)
            {
                continue;
            }

            IReadOnlyList<MeasurementLine>? lines = filter.ShowsMeasurements && stream.Measurements is not null
                ? MeasurementText.Lines(stream.Measurements, stream.Verification?.IsLossy == true)
                : null;
            if (CodingText.Describe(stream) is { } coding)
            {
                var beside = CodingText.Evidence(filter.ShowsMeasurements ? stream : stream with { Measurements = null }, lines, placeholders: false).Select(e => (e.Name, e.Text, e.Description, e.Topic)).ToList();
                if (lines is not null)
                {
                    lines = [.. lines.Where(l => !CodingText.IsBesideCoding(l.Figure))];
                }

                if (!coded.TryGetValue(stream.Nodes[0], out var codedList))
                {
                    coded[stream.Nodes[0]] = codedList = [];
                }

                codedList.Add((i + 1, coding, beside));
            }

            if (lines is not null)
            {
                if (!measured.TryGetValue(stream.Nodes[0], out List<(int, IReadOnlyList<MeasurementLine>)>? list))
                {
                    measured[stream.Nodes[0]] = list = [];
                }

                list.Add((i + 1, lines));
            }
        }

        WriteNode(only ?? report.Root, writer, new Options(showOffsets, explain, filter, verified, shares) { Measured = measured, Corrections = corrections, Extensions = extensions, Coded = coded, Stated = stated }, 0, anchored);
        if (only is not null)
        {
            return;
        }

        if (report.Detection is { } detection)
        {
            writer.WriteLine();
            writer.WriteLine("Format detection:");
            if (detection.IsForced)
            {
                string detected = detection.Detected is { } name ? $"detection would take {name}" : "detection finds no format";
                writer.WriteLine($"  Analyzed as {detection.Format} as requested; {detected}.");
            }

            foreach (FormatCandidate candidate in detection.Alternatives)
            {
                writer.WriteLine($"  Also matches: {candidate.Format} ({candidate.Evidence.Describe()})");
            }
        }

        if (report.Findings.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("Findings:");
            foreach (Finding finding in report.Findings)
            {
                writer.Write("  ");
                WriteFinding(finding, writer, showOffsets);
                writer.WriteLine();
            }
        }
    }

    // Written piece by piece rather than as one interpolated line per node, because a report can
    // hold hundreds of thousands of nodes.
    // depth: levels below the root. Recursion stops at Node.MaxDepth, where a line says that
    // deeper children are left out.
    private static void WriteNode(Node node, TextWriter writer, Options options, int depth, Dictionary<Node, List<Series>> anchored)
    {
        Indent(writer, depth);
        writer.Write(node.Name);
        if (node.Value is { } value)
        {
            writer.Write(": ");
            WriteValue(value, writer);
        }

        if (options.ShowOffsets)
        {
            WriteLocation(node, writer);
        }

        writer.WriteLine();
        if (options.Explain)
        {
            WriteExplanation(node.Description, node.Topic, writer, depth);
        }

        if (options.Coded.TryGetValue(node, out var codings))
        {
            foreach ((int stream, string coding, var beside) in codings)
            {
                Indent(writer, depth + 1);
                writer.Write(codings.Count > 1 ? $"Coding (stream {stream}): " : "Coding: ");
                writer.WriteLine(Escape(coding));
                if (options.Explain)
                {
                    WriteExplanation(CodingText.Description, CodingText.Topic, writer, depth + 1);
                }

                foreach ((string name, string text, string description, string? topic) in beside)
                {
                    Indent(writer, depth + 2);
                    writer.Write(name);
                    writer.Write(": ");
                    writer.WriteLine(Escape(text));
                    if (options.Explain)
                    {
                        WriteExplanation(description, topic, writer, depth + 2);
                    }
                }
            }
        }

        if (options.Verified.TryGetValue(node, out List<(int Stream, string Text)>? verifications))
        {
            foreach ((int stream, string verification) in verifications)
            {
                Indent(writer, depth + 1);
                writer.Write(verifications.Count > 1 ? $"Verified (stream {stream}): " : "Verified: ");
                writer.WriteLine(Escape(verification));
            }
        }

        if (options.Extensions.TryGetValue(node, out List<(int Stream, string Text)>? extended))
        {
            foreach ((int stream, string pairing) in extended)
            {
                Indent(writer, depth + 1);
                writer.Write(extended.Count > 1 ? $"Extension bitstream (stream {stream}): " : "Extension bitstream: ");
                writer.WriteLine(Escape(pairing));
            }
        }

        if (options.Corrections.TryGetValue(node, out List<(int Stream, string Text)>? pairings))
        {
            foreach ((int stream, string pairing) in pairings)
            {
                Indent(writer, depth + 1);
                writer.Write(pairings.Count > 1 ? $"Correction file (stream {stream}): " : "Correction file: ");
                writer.WriteLine(Escape(pairing));
            }
        }

        if (options.Stated.TryGetValue(node, out List<(int Stream, IReadOnlyList<StatedLine> Lines, string? Omitted)>? claims))
        {
            foreach ((int stream, IReadOnlyList<StatedLine> lines, string? omitted) in claims)
            {
                Indent(writer, depth + 1);
                writer.Write(claims.Count > 1 ? $"Stated (stream {stream}): " : "Stated: ");
                writer.WriteLine(StatedText.Heading);
                if (options.Explain)
                {
                    WriteExplanation(StatedText.Description, StatedText.Topic, writer, depth + 1);
                }

                foreach (StatedLine line in lines)
                {
                    Indent(writer, depth + 2);
                    writer.Write(line.Name);
                    writer.Write(": ");
                    writer.WriteLine(Escape(line.Text));
                    if (options.Explain)
                    {
                        WriteExplanation(line.Description, line.Topic, writer, depth + 2);
                    }
                }

                if (omitted is not null)
                {
                    Indent(writer, depth + 2);
                    writer.Write("Left Out: ");
                    writer.WriteLine(omitted);
                }
            }
        }

        if (options.Measured.TryGetValue(node, out List<(int Stream, IReadOnlyList<MeasurementLine> Lines)>? measurements))
        {
            foreach ((int stream, IReadOnlyList<MeasurementLine> lines) in measurements)
            {
                for (int i = 0; i < lines.Count; i++)
                {
                    int lineDepth = i == 0 ? depth + 1 : depth + 2;
                    Indent(writer, lineDepth);
                    writer.Write(measurements.Count > 1 && i == 0 ? $"{lines[i].Name} (stream {stream})" : lines[i].Name);
                    writer.Write(": ");
                    writer.WriteLine(Escape(lines[i].Text));
                    if (options.Explain)
                    {
                        WriteExplanation(lines[i].Description, lines[i].Topic, writer, lineDepth);
                    }
                }
            }
        }

        if (depth >= Node.MaxDepth)
        {
            if (node.HasChildren && node.Children.Any(options.Filter.Includes))
            {
                Indent(writer, depth + 1);
                writer.WriteLine($"(children nested deeper than {Counts.Of(Node.MaxDepth, "level", "levels")} are not shown)");
            }
        }
        else
        {
            foreach (Node child in node.Children)
            {
                if (options.Filter.Includes(child))
                {
                    WriteNode(child, writer, options, depth + 1, anchored);
                }
            }
        }

        if (anchored.TryGetValue(node, out List<Series>? series))
        {
            foreach (Series item in series)
            {
                WriteSeries(item, writer, depth, options);
            }
        }

        if (options.Shares.TryGetValue(node, out List<(CategorySeries Series, int Stream)>? categorySeries))
        {
            bool severalStreams = categorySeries.Select(c => c.Stream).Distinct().Count() > 1;
            foreach ((CategorySeries item, int stream) in categorySeries)
            {
                WriteShares(item, severalStreams ? stream : null, writer, depth, options);
            }
        }
    }

    // One line for each category that occurs, after the node the series is anchored to: its share of the values of
    // each interval of the time index in percent, rounded half to even to 0.1 as the tallies round, and "-" for an
    // interval without values, "Long Share Over Time: 100,90,80".
    private static void WriteShares(CategorySeries series, int? stream, TextWriter writer, int depth, Options options)
    {
        ReadOnlySpan<int> first = series.Time!.FirstUnits.Span;
        int categories = series.Categories.Count;
        long[] counts = new long[categories];
        string suffix = stream is { } number ? $" (stream {number.ToString(CultureInfo.InvariantCulture)})" : string.Empty;

        // One pass over the intervals, each counted once, whatever the number of categories.
        var lines = new System.Text.StringBuilder?[categories];
        for (int category = 0; category < categories; category++)
        {
            if (series.Counts[category] > 0)
            {
                lines[category] = new System.Text.StringBuilder();
            }
        }

        for (int interval = 0; interval < first.Length; interval++)
        {
            Array.Clear(counts);
            series.CountRange(first[interval], interval + 1 < first.Length ? first[interval + 1] : series.Count, counts);
            long total = counts.Sum();
            for (int category = 0; category < categories; category++)
            {
                if (lines[category] is not { } line)
                {
                    continue;
                }

                if (interval > 0)
                {
                    line.Append(',');
                }

                if (total == 0)
                {
                    line.Append('-');
                }
                else
                {
                    line.Append(Math.Round(100.0 * counts[category] / total, 1, MidpointRounding.ToEven).ToString("0.#", CultureInfo.InvariantCulture));
                }
            }
        }

        for (int category = 0; category < categories; category++)
        {
            if (lines[category] is not { } line)
            {
                continue;
            }

            Indent(writer, depth);
            writer.Write(Escape(series.Categories[category].Name));
            writer.Write(" Share Over Time");
            writer.Write(suffix);
            writer.Write(": ");
            writer.Write(line.ToString());
            if (options.ShowOffsets)
            {
                WriteLocation(series.Anchor!, writer);
            }

            writer.WriteLine();
            if (options.Explain)
            {
                WriteExplanation(series.Categories[category].Description, series.Categories[category].Topic, writer, depth);
            }
        }
    }

    // The description, and the topic to read with --learn, wrapped under the node's line and
    // indented one level deeper than its children, so they do not read as a child.
    private static void WriteExplanation(string? description, string? topic, TextWriter writer, int depth)
    {
        if (description is null && topic is null)
        {
            return;
        }

        string text = topic is null ? description! : $"{description} [topic:{topic}]".TrimStart();
        string indent = new(' ', (depth + 3) * 2);
        var wrapped = new System.Text.StringBuilder();
        TopicLibrary.Wrap(wrapped, Escape(text), Math.Max(ExplainWidth, indent.Length + 40), indent, indent);
        writer.Write(wrapped.ToString().Replace("\n", Environment.NewLine, StringComparison.Ordinal));
    }

    // A series in one line after the node it belongs with, "Bitrate Over Time: 128,160,128", and
    // with offsets that node's location.
    private static void WriteSeries(Series series, TextWriter writer, int depth, Options options)
    {
        Indent(writer, depth);
        writer.Write(series.Name);
        writer.Write(": ");
        ReadOnlySpan<double> values = series.Values.Span;
        for (int i = 0; i < values.Length; i++)
        {
            if (i > 0)
            {
                writer.Write(',');
            }

            writer.Write(values[i].ToString(CultureInfo.InvariantCulture));
        }

        if (options.ShowOffsets)
        {
            WriteLocation(series.Anchor!, writer);
        }

        writer.WriteLine();
        if (options.Explain)
        {
            WriteExplanation(series.Description, null, writer, depth);
        }
    }

    private sealed record Options(bool ShowOffsets, bool Explain, ReportFilter Filter, Dictionary<Node, List<(int Stream, string Text)>> Verified, Dictionary<Node, List<(CategorySeries Series, int Stream)>> Shares)
    {
        public Dictionary<Node, List<(int Stream, IReadOnlyList<MeasurementLine> Lines)>> Measured { get; init; } = new(ReferenceEqualityComparer.Instance);

        public Dictionary<Node, List<(int Stream, string Text)>> Corrections { get; init; } = new(ReferenceEqualityComparer.Instance);

        public Dictionary<Node, List<(int Stream, string Text)>> Extensions { get; init; } = new(ReferenceEqualityComparer.Instance);

        public Dictionary<Node, List<(int Stream, IReadOnlyList<StatedLine> Lines, string? Omitted)>> Stated { get; init; } = new(ReferenceEqualityComparer.Instance);

        public Dictionary<Node, List<(int Stream, string Text, List<(string Name, string Text, string Description, string? Topic)> Beside)>> Coded { get; init; } = new(ReferenceEqualityComparer.Instance);
    }

    // Values from the file are text and escaped; numbers are written without a string per node.
    private static void WriteValue(NodeValue value, TextWriter writer)
    {
        if (value.AsText() is { } text)
        {
            writer.Write(Escape(text));
            return;
        }

        Span<char> buffer = stackalloc char[96];
        if (value.TryFormat(buffer, out int written))
        {
            writer.Write(buffer[..written]);
        }
        else
        {
            writer.Write(Escape(value.ToString()));
        }
    }

    private static void Indent(TextWriter writer, int depth)
    {
        for (int indent = (depth + 1) * 2; indent > 0; indent -= Spaces.Length)
        {
            writer.Write(Spaces.AsSpan(0, Math.Min(indent, Spaces.Length)));
        }
    }

    // A field of whole bytes shows "[0x1A, 4 bytes]"; a bit field its first byte, the bit within it
    // counted from the most significant bit, and its width: "[0x1+3, 2 bits]", or counted from the
    // least significant bit where its bits run that way (Vorbis): "[0x1+3, 2 bits, LSB first]". Bytes that are not
    // contiguous add their ranges: "[0x1A, 40 bytes in 0x1A 2 bytes, 0x40 2 bytes]".
    private static void WriteLocation(Node node, TextWriter writer)
    {
        writer.Write(" [0x");
        writer.Write(node.Offset.ToString("X", CultureInfo.InvariantCulture));
        if (node.BitOffset is { } bitOffset && node.BitLength is { } bitLength)
        {
            writer.Write("+");
            writer.Write(bitOffset.ToString(CultureInfo.InvariantCulture));
            writer.Write(", ");
            writer.Write(bitLength.ToString(CultureInfo.InvariantCulture));
            writer.Write(bitLength == 1 ? " bit" : " bits");
            if (node.BitOrder == BitOrder.LeastSignificantFirst)
            {
                writer.Write(", LSB first");
            }
        }
        else
        {
            writer.Write(", ");
            writer.Write(node.Length.ToString(CultureInfo.InvariantCulture));
            writer.Write(" bytes");
        }

        if (node.Ranges is { } ranges)
        {
            writer.Write(" in ");
            for (int i = 0; i < ranges.Count; i++)
            {
                writer.Write(i == 0 ? "0x" : ", 0x");
                writer.Write(ranges[i].Offset.ToString("X", CultureInfo.InvariantCulture));
                writer.Write(" ");
                writer.Write(ranges[i].Length.ToString(CultureInfo.InvariantCulture));
                writer.Write(" bytes");
            }
        }

        writer.Write("]");
    }

    // Values come from the file and paths from the file system; either may hold line breaks or
    // other control characters, which would break the one-line-per-node layout.
    private static string Escape(string text)
    {
        if (!text.Any(char.IsControl))
        {
            return text;
        }

        var builder = new System.Text.StringBuilder(text.Length + 8);
        foreach (char c in text)
        {
            builder.Append(c switch
            {
                '\r' => "\\r",
                '\n' => "\\n",
                '\t' => "\\t",
                _ when char.IsControl(c) => $"\\x{(int)c:X2}",
                _ => c.ToString(),
            });
        }

        return builder.ToString();
    }
}
