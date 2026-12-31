using Encspect.Core;
using Encspect.Formats.MpegAudio;
using Encspect.Formats.MpegAudio.Decoding;
using Encspect.Formats.MpegAudio.Surround;
using Encspect.Host;
using Xunit.Abstractions;

namespace Encspect.Tests.Formats.MpegAudio;

// What MP3 Surround measures after damage (docs/design/mp3-surround.md, "Damage and withheld samples"): every measured sample is within 4 LSB of 16 bits of the
// undamaged decode's, and measuring resumes.
public class Mp3SurroundDamageTests(ITestOutputHelper output)
{
    private const string Folder = "mpeg-audio/mp3-surround/";
    private const int Frame = 1152;

    public enum Fault { Element, ElementThree, Zeroed, ZeroedThree, Start }

    private sealed class Recording(IDecoder real, List<(long From, long To)> withheld) : IDecoder
    {
        public string Id => real.Id;

        public long WorkPerInputByte => real.WorkPerInputByte;

        public bool DeclaresChecksums => real.DeclaresChecksums;

        public IFrameDecoder Open(DecodeContext context) => real.Open(new DecodeContext(context.Setup, context.CancellationToken, context.AddFinding, context.DeclareOutput, context.AddWork,
            () => context.LentBuffers, context.Withhold, (position, samples, reason) =>
            {
                withheld.Add((position, position + samples));
                context.WithholdFromMeasurements(position, samples, reason);
            }));
    }

    private static (Dictionary<long, float[]> Measured, List<(long Offset, long Length)> Frames) Decode(byte[] file)
    {
        (Dictionary<long, float[]> measured, List<(long Offset, long Length)> frames, _) = DecodeAll(file);
        return (measured, frames);
    }

    private static (Dictionary<long, float[]> Measured, List<(long Offset, long Length)> Frames, Dictionary<long, float[]> Written) DecodeAll(byte[] file)
    {
        var sink = new VorbisStreams.RecordingSink();
        var withheld = new List<(long From, long To)>();
        IDecoder[] decoders = [.. DefaultParsers.Decoders.Select(d => d is SurroundDecoder ? new Recording(d, withheld) : d)];
        var analyzer = new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats, DefaultParsers.Codecs, decoders);
        Report report = analyzer.Analyze("damaged.mp3", new MemoryStream(file), new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => sink } });
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed");
        var measured = new Dictionary<long, float[]>();
        foreach ((long position, float[][] channels) in sink.Blocks)
        {
            for (int n = 0; n < channels[0].Length; n++)
            {
                measured[position + n] = [.. channels.Select(c => c[n])];
            }
        }

        var written = new Dictionary<long, float[]>(measured);
        foreach ((long from, long to) in withheld)
        {
            for (long at = from; at < to; at++)
            {
                measured.Remove(at);
            }
        }

        Node audio = report.Root.Children.First(n => n.Name == "MPEG Audio");
        return (measured, [.. audio.Children.Where(n => n.Name == "Frame").Select(n => (n.Offset, n.Length))], written);
    }

    // The offset of the element's marker in the frame: 0xCF and 3 in the next four bits.
    // With verified, only one whose CRC-12 holds, so that no chance marker is taken for it.
    private static int Element(byte[] file, (long Offset, long Length) frame, bool verified = false)
    {
        for (int at = (int)frame.Offset + 36; at < frame.Offset + frame.Length - 1; at++)
        {
            if (file[at] == 0xCF && file[at + 1] >> 4 == 3 && (!verified || SurroundElement.IsVerified(file.AsSpan(at, (int)(frame.Offset + frame.Length) - at))))
            {
                return at;
            }
        }

        return -1;
    }

    [Theory]
    [InlineData("external-fhg-moving-voices", Fault.Element)]
    [InlineData("external-fhg-moving-voices", Fault.ElementThree)]
    [InlineData("external-fhg-moving-voices", Fault.Zeroed)]
    [InlineData("external-fhg-moving-voices", Fault.ZeroedThree)]
    [InlineData("external-fhg-moving-voices", Fault.Start)]
    [InlineData("external-fhg-channels-in-turn", Fault.Element)]
    [InlineData("external-fhg-channels-in-turn", Fault.Zeroed)]
    [InlineData("external-fhg-channels-in-turn", Fault.Start)]
    [InlineData("external-fhg-noise-bursts", Fault.Element)]
    [InlineData("external-fhg-noise-bursts", Fault.ZeroedThree)]
    [InlineData("external-fhg-coherence-pairs", Fault.Element)]
    [InlineData("external-fhg-coherence-pairs", Fault.Zeroed)]
    [InlineData("external-fhg-quiet-tones", Fault.Element)]
    [InlineData("external-fhg-quiet-tones", Fault.Zeroed)]
    [InlineData("external-fhg-lfe-sweep", Fault.ElementThree)]
    [InlineData("external-fhg-lfe-sweep", Fault.ZeroedThree)]
    public void What_is_measured_after_damage_is_the_undamaged_decode(string name, Fault fault)
    {
        byte[] original = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, Folder + name + ".mp3"));
        (Dictionary<long, float[]> reference, List<(long Offset, long Length)> frames) = Decode(original);
        byte[] damaged = [.. original];
        int at = frames.Count / 3;
        long start = 0;
        switch (fault)
        {
            case Fault.Element or Fault.ElementThree:
                for (int f = at; f < at + (fault == Fault.Element ? 1 : 3); f++)
                {
                    int element = Element(original, frames[f]);
                    Assert.True(element >= 0);
                    damaged[element + 6] ^= 0x10;
                }

                break;
            case Fault.Zeroed or Fault.ZeroedThree:
                for (int f = at; f < at + (fault == Fault.Zeroed ? 1 : 3); f++)
                {
                    damaged.AsSpan((int)frames[f].Offset, (int)frames[f].Length).Clear();
                }

                break;
            case Fault.Start:
                start = frames[at].Offset;
                damaged = damaged[(int)start..];
                break;
        }

        int lost = fault == Fault.Start ? at * Frame : 0;
        int compared = Compare($"{name} {fault}", reference, frames, damaged, offset => offset + start);
        Assert.True(compared > (reference.Count - lost) / (fault == Fault.Start ? 10 : 3), $"{compared} of {reference.Count - lost}");
    }

    // Short-form elements of version 1 and long-form ones of version 2: the change of form at the join restarts the synthesis, at whatever element is the first to
    // be read again.
    [Theory]
    [InlineData(Fault.Element)]
    [InlineData(Fault.Zeroed)]
    [InlineData(Fault.ZeroedThree)]
    public void Damage_where_the_form_of_the_elements_changes_is_left_out(Fault fault)
    {
        byte[] first = Read("external-fhg-moving-voices");
        byte[] file = [.. first, .. Read("external-mp3sx-lame-cbr128-levels")];
        (Dictionary<long, float[]> reference, List<(long Offset, long Length)> frames) = Decode(file);
        int at = frames.FindIndex(frame => frame.Offset >= first.Length && Element(file, frame) >= 0);
        byte[] damaged = [.. file];
        if (fault == Fault.Element)
        {
            damaged[Element(file, frames[at]) + 6] ^= 0x10;
        }
        else
        {
            for (int f = at; f < at + (fault == Fault.Zeroed ? 1 : 3); f++)
            {
                damaged.AsSpan((int)frames[f].Offset, (int)frames[f].Length).Clear();
            }
        }

        Assert.True(Compare($"join {fault}", reference, frames, damaged, offset => offset) > 0);
    }

    // What was lost or cut off can be far louder than what follows, here also with the core made quieter from that frame on (steps of 1.5 dB off its global_gain
    // fields): the margin is measured against full scale.
    [Theory]
    [InlineData("external-fhg-channels-in-turn", Fault.Zeroed, 58, 27)]
    [InlineData("external-fhg-lfe-sweep", Fault.Start, 98, 13)]
    [InlineData("external-mp3sx-fhg-cbr128-gaps", Fault.Zeroed, 18, 13)]
    [InlineData("external-mp3sx-lame-cbr128-levels", Fault.Start, 18, 0)]
    [InlineData("external-mp3sx-lame-cbr192-info-gaps", Fault.Start, 10, 0)]
    public void Damage_where_the_level_falls_is_left_out(string name, Fault fault, int at, int steps)
    {
        byte[] file = Read(name);
        (_, List<(long Offset, long Length)> frames) = Decode(file);
        foreach ((long Offset, long Length) frame in frames.Skip(at))
        {
            if (steps > 0)
            {
                LowerGlobalGain(file.AsSpan((int)frame.Offset), steps);
            }
        }

        (Dictionary<long, float[]> reference, frames) = Decode(file);
        byte[] damaged = [.. file];
        long start = 0;
        if (fault == Fault.Zeroed)
        {
            damaged.AsSpan((int)frames[at - 1].Offset, (int)frames[at - 1].Length).Clear();
        }
        else
        {
            start = frames[at].Offset;
            damaged = damaged[(int)start..];
        }

        // The short files may end before anything is measured again.
        Compare($"{name} quieter {fault}", reference, frames, damaged, offset => offset + start);
    }

    [Theory]
    [InlineData("external-mp3sx-lame-cbr192-info-gaps")]
    public void A_damaged_element_in_the_Info_frame_is_left_out(string name)
    {
        byte[] file = Read(name);
        (Dictionary<long, float[]> reference, List<(long Offset, long Length)> frames) = Decode(file);
        int element = SurroundElement.Find(file);
        Assert.InRange(element, 0, 2000);
        byte[] damaged = [.. file];
        damaged[element + 6] ^= 0x10;

        Assert.InRange(Compare($"{name} Info element", reference, frames, damaged, offset => offset), 1, reference.Count - 1);
    }

    // Frames dropped (1, 3) or one repeated (-1) at places where the elements show it.
    [Theory]
    [InlineData("external-fhg-noise-bursts", 1, 135)]
    [InlineData("external-mp3sx-lame-cbr128-levels", 1, 35)]
    [InlineData("external-mp3sx-lame-cbr192-info-gaps", 1, 23)]
    [InlineData("external-mp3sx-fhg-cbr128-gaps", -1, 21)]
    [InlineData("external-fhg-moving-voices-48k-vbr", -1, 115)]
    public void What_is_measured_after_dropped_or_repeated_frames_is_the_undamaged_decode(string name, int dropped, int at)
    {
        byte[] file = Read(name);
        (Dictionary<long, float[]> reference, List<(long Offset, long Length)> frames) = Decode(file);
        long from = frames[at].Offset;
        byte[] damaged;
        Func<long, long> origin;
        if (dropped > 0)
        {
            long length = frames[at + dropped].Offset - from;
            damaged = [.. file[..(int)from], .. file[(int)(from + length)..]];
            origin = offset => offset < from ? offset : offset + length;
        }
        else
        {
            // The frame two before this one once more, which no frame of the original is compared with.
            byte[] again = file[(int)frames[at - 2].Offset..(int)frames[at - 1].Offset];
            damaged = [.. file[..(int)from], .. again, .. file[(int)from..]];
            origin = offset => offset < from ? offset : offset < from + again.Length ? -1 : offset - again.Length;
        }

        Assert.True(Compare($"{name} {dropped}", reference, frames, damaged, origin) > reference.Count / 3);
    }

    // Frames lost without a trace in the bit reservoir: only the element behind them shows it, whose data are invalid where its differences over time build on the
    // wrong elements (here cut short, with a right CRC-12). The second file begins with a VBR header frame, behind which the first audio frame is lost.
    [Theory]
    [InlineData("external-fhg-lfe-sweep", 10, 1)]
    [InlineData("external-fhg-moving-voices-48k-vbr", 1, 1)]
    public void An_invalid_element_shows_lost_frames(string name, int at, int lost)
    {
        byte[] file = Read(name);
        (Dictionary<long, float[]> reference, List<(long Offset, long Length)> frames) = Decode(file);
        long from = frames[at].Offset;
        long length = frames[at + lost].Offset - from;
        byte[] damaged = [.. file[..(int)from], .. file[(int)(from + length)..]];
        int next = frames.FindIndex(at + lost, frame => Element(file, frame) >= 0);
        SurroundBuilder.Cut(damaged, Element(file, frames[next]) - (int)length);

        Assert.True(Compare($"{name} {at} {lost}", reference, frames, damaged, offset => offset < from ? offset : offset + length, Math.Max(0, at - 2) * Frame) > 0);
    }

    // Before any element is applied, an invalid one leaves the synthesis as unknown as a lost unit does: its frame and the three behind it are not measured.
    [Fact]
    public void An_invalid_element_at_the_start_is_left_out()
    {
        byte[] file = Read("external-fhg-moving-voices");
        (Dictionary<long, float[]> reference, List<(long Offset, long Length)> frames) = Decode(file);
        byte[] damaged = [.. file];
        SurroundBuilder.Cut(damaged, Element(file, frames[0]));
        (Dictionary<long, float[]> measured, _) = Decode(damaged);

        Assert.True(reference.ContainsKey(2 * Frame));
        Assert.True(measured.Keys.Min() >= 4 * Frame, $"measured from {measured.Keys.Min()}");
        Assert.True(Compare("invalid start", reference, frames, damaged, offset => offset) > 0);
    }

    // An element that brings another gain code or version 2 is damaged and those behind it repeat "the last configuration", which is then not the one they were written
    // under: they are not measured until an element brings its own again (here the file's from frame 150 on, the file twice).
    [Theory]
    [InlineData("000101100010100", "crc")] // long form, version 2, gain code 10
    [InlineData("000101100010100", "missing")]
    [InlineData("000101100010100", "cut")]
    [InlineData("00010100", "crc")] // long form, version 2
    [InlineData("00010100", "missing")]
    [InlineData("00010100", "cut")]
    public void A_repeated_configuration_is_left_out_behind_a_lost_one(string configuration, string fault)
    {
        const int from = 40;
        const int to = 150;
        byte[] once = Read("external-fhg-moving-voices");
        byte[] file = [.. once, .. once];
        (_, List<(long Offset, long Length)> frames) = Decode(file);
        file = Reconfigured(file, frames, from, to, configuration);
        (Dictionary<long, float[]> reference, frames) = Decode(file);
        byte[] damaged = [.. file];
        int element = Element(file, frames[from], verified: true);
        switch (fault)
        {
            case "crc":
                damaged[element + 6] ^= 0x10;
                break;
            case "missing":
                damaged[element] = 0;
                break;
            default:
                // Cut short inside the configuration: the data byte of five does not hold 15 bits, and four bytes leave none for 8.
                SurroundBuilder.Cut(damaged, element, configuration.Length > 8 ? 5 : 4);
                break;
        }

        (Dictionary<long, float[]> measured, _) = Decode(damaged);

        Assert.DoesNotContain(measured.Keys, position => position >= from * Frame && position < to * Frame);
        Assert.Contains(measured.Keys, position => position >= to * Frame);
        Assert.True(Compare($"{configuration} {fault}", reference, frames, damaged, offset => offset) > 0);
    }

    // The frame with the new configuration dropped: the invalid element behind it, which repeats the configuration, is the only trace. The
    // stretch is long enough for the synthesis to settle in it.
    [Theory]
    [InlineData("000101100010100")]
    [InlineData("00010100")]
    public void A_repeated_configuration_is_left_out_behind_an_invalid_element(string configuration)
    {
        const int from = 40;
        const int to = 150;
        byte[] once = Read("external-fhg-coherence-pairs");
        byte[] file = [.. once, .. once];
        (_, List<(long Offset, long Length)> frames) = Decode(file);
        file = Reconfigured(file, frames, from, to, configuration);
        (Dictionary<long, float[]> reference, frames) = Decode(file);
        long start = frames[from].Offset;
        long length = frames[from + 1].Offset - start;
        byte[] damaged = [.. file[..(int)start], .. file[(int)(start + length)..]];
        SurroundBuilder.Cut(damaged, Element(file, frames[from + 1], verified: true) - (int)length);

        (Dictionary<long, float[]> measured, _) = Decode(damaged);

        Assert.DoesNotContain(measured.Keys, position => position >= from * Frame && position < (to - 1) * Frame);
        Assert.Contains(measured.Keys, position => position >= to * Frame);
        Assert.True(Compare($"{configuration} dropped", reference, frames, damaged, offset => offset < start ? offset : offset + length) > 0);
    }

    // The output after a mono frame still holds some of its downmix, as after the frames before the first element. The stream is a fixture, five mono frames, and the
    // fixture again, whose first frame needs no bit reservoir.
    [Fact]
    public void The_frame_after_mono_frames_is_left_out()
    {
        const int mono = 5;
        byte[] source = Read("external-fhg-moving-voices");
        (_, List<(long Offset, long Length)> frames, Dictionary<long, float[]> written) = DecodeAll(source);
        byte[] file = [.. source, .. SurroundBuilder.Frames(mono, [], isMono: true), .. source[(int)frames[0].Offset..]];

        (Dictionary<long, float[]> measured, _) = Decode(file);

        long first = written.Count + (mono * Frame);
        Assert.DoesNotContain(measured.Keys, position => position >= first && position < first + Frame);
        Assert.Contains(measured.Keys, position => position >= first + (5 * Frame));
    }

    // An Info frame's element whose levels are differences over time has nothing to build on: the output is that of a file without it. This one, written by
    // scripts/fixtures/surround_elements.py's writer, switches every channel off. The audio behind the Info frame is another file's, which sounds from the start.
    [Fact]
    public void An_Info_element_with_differences_over_time_is_not_applied()
    {
        byte[] converted = Read("external-mp3sx-lame-cbr192-info-gaps");
        (_, List<(long Offset, long Length)> frames) = Decode(converted);
        int element = SurroundElement.Find(converted);
        Assert.InRange(element, 0, (int)frames[1].Offset - 25);
        byte[] overTime = [.. converted[..(int)frames[1].Offset], .. Read("external-fhg-moving-voices")];
        ((byte[])[0xCF, 0x31, 0x9C, 0x42, 0x40, 0x00, 0x02, 0x00, 0x05, 0x55, 0x55, 0x40, 0x00, 0xAA, 0xAA, 0xA8, 0x40, 0x00, 0xAA, 0xAA, 0xA8, 0x00, 0x15, 0x55, 0x54]).CopyTo(overTime, element);
        byte[] without = [.. overTime];
        without[element] = 0;

        (_, _, Dictionary<long, float[]> expected) = DecodeAll(without);
        (_, _, Dictionary<long, float[]> written) = DecodeAll(overTime);

        Assert.Equal(expected.Count, written.Count);
        Assert.All(expected, sample => Assert.Equal(sample.Value, written[sample.Key]));
    }

    // The Info frame's element is applied, so damage in it is damage: it counts as a failed checksum, with a finding, and what depends on it is withheld.
    [Fact]
    public void A_damaged_Info_element_counts_as_a_failed_checksum_with_a_finding()
    {
        byte[] converted = Read("external-mp3sx-lame-cbr192-info-gaps");
        int element = SurroundElement.Find(converted);
        byte[] damaged = [.. converted];
        damaged[element + 6] ^= 0x10;

        Report intact = Analyzer.CreateDefault().Analyze("intact.mp3", new MemoryStream(converted), new AnalysisOptions { Decoding = new DecodeOptions() });
        Report report = Analyzer.CreateDefault().Analyze("damaged.mp3", new MemoryStream(damaged), new AnalysisOptions { Decoding = new DecodeOptions() });

        Assert.Contains(report.Findings, f => f.Code == "mpeg-audio.mp3-surround-info-crc-mismatch");
        ChecksumTally before = Tally(intact);
        ChecksumTally after = Tally(report);
        Assert.Equal((before.Checked, before.Failed + 1), (after.Checked, after.Failed));

        static ChecksumTally Tally(Report of) => Assert.Single(of.Streams).Verification!.Checksums.Single(c => c.Name == "MP3 Surround CRC-12");
    }

    // Rewrites the elements of frames [from, to) of a short-form file in place: the first with the configuration of these bits, the others repeating it, each with
    // its parameter block as it was and no coherence.
    private static byte[] Reconfigured(byte[] file, List<(long Offset, long Length)> frames, int from, int to, string configuration)
    {
        byte[] result = [.. file];
        var basis = new SurroundBase();
        var data = new SurroundData();
        SurroundConfig? last = null;
        for (int i = 0; i < to; i++)
        {
            int at = Element(file, frames[i], verified: true);
            Assert.True(at >= 0, $"no element in frame {i}");

            int length = ((file[at + 1] & 15) << 4) | (file[at + 2] >> 4);
            SurroundSyntax.Read(file.AsSpan(at, length), last, basis, data);
            last = data.Config;
            if (i < from)
            {
                continue;
            }

            List<int> bits = [.. (i == from ? configuration : "1").Select(c => c - '0')];
            for (int b = data.BlockFrom; b < data.BlockTo; b++)
            {
                bits.Add((file[at + (b >> 3)] >> (7 - (b & 7))) & 1);
            }

            int now = 4 + ((bits.Count + 7) / 8);
            Assert.False(now > length && file.AsSpan(at + length, now - length).IndexOfAnyExcept((byte)0) >= 0, $"no room in frame {i}");
            result.AsSpan(at, Math.Max(length, now)).Clear();
            result[at] = 0xCF;
            for (int b = 0; b < bits.Count; b++)
            {
                result[at + 4 + (b >> 3)] |= (byte)(bits[b] << (7 - (b & 7)));
            }

            SurroundBuilder.Cut(result, at, now);
        }

        return result;
    }

    // A change of version or form restarts the synthesis, judged against the last configuration received: a refused one and one of an element whose data are
    // invalid included. The fresh synthesis has nothing for the back channels to lag behind with.
    [Theory]
    [InlineData(0x1C0)] // long form, version 3: refused
    [InlineData(0x140)] // long form, version 2, and no data behind the configuration
    public void The_synthesis_restarts_behind_a_configuration_of_another_version(int configuration)
    {
        const int at = 60;
        byte[] file = Read("external-fhg-moving-voices");
        (_, List<(long Offset, long Length)> frames, Dictionary<long, float[]> reference) = DecodeAll(file);
        byte[] changed = [.. file];
        SurroundBuilder.Element(8, configuration: configuration).CopyTo(changed, Element(file, frames[at]));
        (_, _, Dictionary<long, float[]> written) = DecodeAll(changed);

        long start = (at + 1) * Frame;
        Assert.Contains(Enumerable.Range(0, 1000), n => reference[start + n][4] != 0);
        Assert.All(Enumerable.Range(0, 1000), n => Assert.Equal((0f, 0f), (written[start + n][4], written[start + n][5])));
    }

    // A damaged element and damaged core data beside it: the frame's main data overwritten in places, or its global_gain fields far too high, which also enters the
    // averages far beyond full scale, as behind a failed CRC-16.
    [Theory]
    [InlineData("external-fhg-channels-in-turn", false, 29)]
    [InlineData("external-fhg-channels-in-turn", false, 77)]
    [InlineData("external-fhg-moving-voices-48k-vbr", true, 11)]
    [InlineData("external-fhg-moving-voices-48k-vbr", true, 71)]
    public void Damage_to_an_element_and_the_core_is_left_out(string name, bool isLoud, int at)
    {
        byte[] file = Read(name);
        (Dictionary<long, float[]> reference, List<(long Offset, long Length)> frames) = Decode(file);
        byte[] damaged = [.. file];
        int element = Element(file, frames[at]);
        Assert.True(element >= 0);
        damaged[element + 6] ^= 0x10;
        if (isLoud)
        {
            LowerGlobalGain(damaged.AsSpan((int)frames[at].Offset), -40);
        }
        else
        {
            for (long a = frames[at].Offset + 60; a < frames[at].Offset + frames[at].Length - 1; a += 40)
            {
                if (a < element - 1 || a > element + 260)
                {
                    damaged[a] ^= 0x55;
                }
            }
        }

        Assert.True(Compare($"{name} {isLoud} {at}", reference, frames, damaged, offset => offset, (at - 2) * Frame) > 0);
    }

    private static byte[] Read(string name) => File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, Folder + name + ".mp3"));

    // global_gain of each granule and channel of an MPEG-1 stereo Layer III frame without CRC-16, lowered (raised, where steps is negative) in place (ISO/IEC 11172-3
    // 2.4.1.7).
    private static void LowerGlobalGain(Span<byte> frame, int steps)
    {
        for (int field = 0; field < 4; field++)
        {
            int bit = 32 + 9 + 3 + 8 + (field * 59) + 21;
            int value = 0;
            for (int i = 0; i < 8; i++)
            {
                value = (value << 1) | ((frame[(bit + i) / 8] >> (7 - ((bit + i) % 8))) & 1);
            }

            value = Math.Clamp(value - steps, 0, 255);
            for (int i = 0; i < 8; i++)
            {
                int mask = 1 << (7 - ((bit + i) % 8));
                int set = (value >> (7 - i)) & 1;
                frame[(bit + i) / 8] = (byte)((frame[(bit + i) / 8] & ~mask) | (set == 1 ? mask : 0));
            }
        }
    }

    // Each frame of the damaged file is compared with the one of the same bytes, origin giving its offset in the undamaged one: a lost frame takes no positions.
    // Returns how many measured samples were compared, each of which must be within 4 LSB.
    private int Compare(string what, Dictionary<long, float[]> reference, List<(long Offset, long Length)> frames, byte[] damaged, Func<long, long> origin, long? damageAt = null)
    {
        (Dictionary<long, float[]> measured, List<(long Offset, long Length)> found) = Decode(damaged);
        // Nothing reveals damage before the first sample that is left out of the measurements.
        long trace = damageAt is { } from ? reference.Keys.Where(position => position >= from && !measured.ContainsKey(position)).DefaultIfEmpty(long.MaxValue).Min() : 0;
        float worst = 0;
        int compared = 0;
        foreach ((long position, float[] samples) in measured.Where(sample => sample.Key >= trace))
        {
            long offset = origin(found[(int)(position / Frame)].Offset);
            int i = frames.FindIndex(frame => frame.Offset == offset);
            if (i >= 0 && reference.TryGetValue((i * Frame) + (position % Frame), out float[]? undamaged))
            {
                compared++;
                for (int c = 0; c < samples.Length; c++)
                {
                    worst = Math.Max(worst, Math.Abs(samples[c] - undamaged[c]));
                }
            }
        }

        output.WriteLine($"{what}: {compared} of {reference.Count} compared, worst {worst * 32768:F2} LSB");
        Assert.InRange(worst, 0f, 4f / 32768);
        return compared;
    }
}
