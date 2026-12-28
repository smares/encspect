using System.Buffers.Binary;
using Encspect.Core;
using Encspect.Host;
using Encspect.Host.Measurement;

namespace Encspect.Tests.Decoding;

// What Opus and Speex leave out of the measurements after a loss or a failed checksum (docs/design/measured-bound.md, "Recursive decoders"), on streams built from a fixture's
// packets in pages of ten. A page sequence number left out is a loss; a page with a wrong CRC fails its checksum.
public class TwinSpanDecodingTests
{
    private const int PerPage = 10;

    // CELT's frame of silence (RFC 6716, section 4.3: the silence flag), 20 ms.
    private static readonly byte[] Silence = [0xF8, 0xFF, 0xFE];

    // The header packets and the audio packets of the first stream of an Ogg file.
    private static (List<byte[]> Headers, List<byte[]> Audio) Packets(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "ogg", name));
        List<byte[]> packets = [];
        List<byte> packet = [];
        for (int at = 0; at < file.Length;)
        {
            int count = file[at + 26];
            int body = at + 27 + count;
            for (int i = 0; i < count; i++)
            {
                int length = file[at + 27 + i];
                packet.AddRange(file.AsSpan(body, length));
                body += length;
                if (length < 255)
                {
                    packets.Add([.. packet]);
                    packet.Clear();
                }
            }

            at = body;
        }

        return (packets[..2], packets[2..]);
    }

    // pages pages of ten packets each of samplesPerPacket samples; lostBefore names the pages that a gap precedes, failing those whose CRC is wrong.
    private static byte[] Build(List<byte[]> headers, Func<int, byte[]> audio, int pages, int samplesPerPacket, int[]? lostBefore = null, int[]? failing = null)
    {
        List<byte> file = [.. new OggBuilder().Page(1, 0, 2, headers[0]).Page(1, 0, 0, headers[1]).Bytes];
        uint sequence = 2;
        for (int p = 0; p < pages; p++)
        {
            byte[] page = new OggBuilder().Page(1, (p + 1) * PerPage * samplesPerPacket, (byte)(p == pages - 1 ? 4 : 0),
                [.. Enumerable.Range(p * PerPage, PerPage).Select(audio)]).Bytes;
            sequence += lostBefore?.Contains(p) == true ? 1u : 0;
            BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(18), sequence++);
            page.AsSpan(22, 4).Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(22), OggBuilder.Crc(page) ^ (failing?.Contains(p) == true ? 1u : 0));
            file.AddRange(page);
        }

        return [.. file];
    }

    private static StreamMeasurements Measure(List<byte[]> headers, Func<int, byte[]> audio, int pages, int samplesPerPacket, int[]? lostBefore = null, int[]? failing = null)
    {
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } };
        Report report = Analyzer.CreateDefault().Analyze("built.ogg", new MemoryStream(Build(headers, audio, pages, samplesPerPacket, lostBefore, failing)), options);
        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed");
        return report.Streams.Single().Measurements!;
    }

    // Pages of 100 ms of SILK speech, repeated.
    private static StreamMeasurements Speech(int pages, int[]? lostBefore = null, int[]? failing = null)
    {
        (List<byte[]> headers, List<byte[]> audio) = Packets("external-libopus-mono-silk-wb-10ms-pitched.opus");
        return Measure(headers, i => audio[i % audio.Count], pages, 480, lostBefore, failing);
    }

    [Fact]
    public void QuietAudioAfterALossIsNotMeasuredAgain()
    {
        (List<byte[]> headers, _) = Packets("external-opusenc-speech.opus");
        StreamMeasurements whole = Measure(headers, _ => Silence, 20, 960);
        StreamMeasurements m = Measure(headers, _ => Silence, 20, 960, lostBefore: [2]);
        // Everything from the third page on.
        Assert.Equal(whole.Samples - (18 * PerPage * 960), m.Samples);
    }

    [Fact]
    public void AStreamThatEndsInsideTheSpanIsNotMeasuredToItsEnd()
    {
        StreamMeasurements m = Speech(100, lostBefore: [99]);
        Assert.Equal(PerPage * 480, m.WithheldSamples);
    }

    [Fact]
    public void ASecondLossInsideTheSpanStartsItAgain()
    {
        long one = Speech(200, lostBefore: [41]).WithheldSamples;
        long two = Speech(200, lostBefore: [40, 41]).WithheldSamples;
        Assert.True(one > 3840, $"{one}");
        Assert.True(two >= (PerPage * 480) + one, $"{two} {one}");
    }

    [Fact]
    public void AFailedChecksumOpensTheSpanToo()
    {
        (List<byte[]> headers, List<byte[]> audio) = Packets("external-opusenc-speech.opus");
        // Packets of 80 ms.
        StreamMeasurements m = Measure(headers, i => audio[i % audio.Count], 100, 3840, failing: [20]);
        Assert.Equal(m.WithheldSamples, m.WithheldByReason.ChecksumFailed);
        // The page's own samples and more than RFC 7845's pre-roll after them, and the measurements come back.
        Assert.True(m.WithheldSamples > (PerPage * 3840) + 3840, $"{m.WithheldSamples}");
        Assert.True(m.Samples > 21 * PerPage * 3840, $"{m.Samples}");
    }

    // At a change of mode without redundancy the decoder conceals 5 ms from comfort noise and background levels that a decoder that started over does not have, so after
    // a loss those 240 samples stay out wherever the change comes, long after the trial decodes have agreed.
    [Fact]
    public void TheConcealedSamplesAtAModeChangeAreLeftOutForTheRestOfTheStream()
    {
        (List<byte[]> headers, List<byte[]> speech) = Packets("external-libopus-mono-silk-nb-20ms-pitched.opus");
        Func<int, byte[]> audio = i => i / PerPage % 2 == 0 ? speech[i % speech.Count] : Silence;
        StreamMeasurements shorter = Measure(headers, audio, 20, 960, lostBefore: [1]);
        StreamMeasurements longer = Measure(headers, audio, 40, 960, lostBefore: [1]);
        Assert.Equal(20 * 240, longer.WithheldSamples - shorter.WithheldSamples);
    }

    // CELT predicts its energies from the frames before, and a transient frame reads those of the two before it: the trial decodes can agree while the written one's are
    // still off, so the span lasts until two frames that are not transient have been decoded. Without that, this cut is 154 LSB off in measured audio.
    [Fact]
    public void CeltsEnergiesKeepTheSpanOpenPastTheAgreement()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "ogg", "external-opusenc-wideband-celt-to-silk.opus"));
        double largest = new DamageBench("external-opusenc-wideband-celt-to-silk.opus", file, "opus").Apply(new Damage(DamageKind.LostUnit, 28, (28 * 7) + 3)).LargestInStep;
        Assert.True(largest <= DamageRule.MaximumLsb, $"{largest} LSB");
    }

    [Fact]
    public void SpeexLeavesOutMoreThanItDoesNotWrite()
    {
        (List<byte[]> headers, List<byte[]> audio) = Packets("external-speexenc-nb.spx");
        StreamMeasurements m = Measure(headers, i => audio[i % audio.Count], 80, 160, lostBefore: [10]);
        Assert.Equal(m.WithheldSamples, m.WithheldByReason.AfterGap);
        Assert.True(m.WithheldSamples > 20 * 160, $"{m.WithheldSamples}");
        Assert.True(m.Samples > 11 * PerPage * 160, $"{m.Samples}");
    }

    // A gap before the first packet: the frames are all written, as before, and measured once the trial decodes agree.
    [Fact]
    public void SpeexLeavesOutTheStartOfAStreamThatBeginsWithAGap()
    {
        (List<byte[]> headers, List<byte[]> audio) = Packets("external-speexenc-nb.spx");
        StreamMeasurements m = Measure(headers, i => audio[i % audio.Count], 30, 160, lostBefore: [0]);
        Assert.True(m.WithheldByReason.AfterGap > 0, $"{m.WithheldByReason.AfterGap}");
        Assert.True(m.Samples > 20 * PerPage * 160, $"{m.Samples}");
    }

    // A packet with a request of intensity stereo in front of its frame (the in-band request 9: a sign, the balance in 5 bits and the energy ratio in 2).
    private static byte[] WithStereo(byte[] packet, int balance)
    {
        string bits = "01110" + "1001" + "0" + Convert.ToString(balance, 2).PadLeft(5, '0') + "01" + string.Concat(packet.Select(x => Convert.ToString(x, 2).PadLeft(8, '0')));
        bits = bits.PadRight((bits.Length + 7) / 8 * 8, '1');
        return [.. Enumerable.Range(0, bits.Length / 8).Select(i => Convert.ToByte(bits.Substring(8 * i, 8), 2))];
    }

    // Speex's stereo gains move toward their targets and stop 24 steps short on the side they came from. A decoder that started over comes from the other side than the
    // stream's after the balance has moved down, and the difference stays: the trial decodes take the written decode's gains, and only the gains' bounds leave such audio out.
    [Fact]
    public void SpeexsStereoGainsAreBoundedWithoutTheTrialDecodes()
    {
        (List<byte[]> headers, List<byte[]> audio) = Packets("external-speexenc-nb.spx");
        byte[] stereo = [.. headers[0]];
        stereo[48] = 2;
        var bench = new DamageBench("built.spx", Build([stereo, headers[1]], i => WithStereo(audio[i % audio.Count], i < 100 ? 8 : 4), 30, 160), "speex");
        for (int unit = 103; unit < 290; unit += 9)
        {
            DamageOutcome outcome = bench.Apply(new Damage(DamageKind.LostUnit, unit, (unit * 7) + 3));
            Assert.True(outcome.LargestInStep <= DamageRule.MaximumLsb, $"unit {unit}: {outcome.LargestInStep} LSB");
        }
    }

    // A wideband packet with every bit after its layer's line spectral pairs set: the loudest gains and shapes, so that the high band carries weight.
    private static byte[] WithALoudLayer(byte[] packet)
    {
        byte[] loud = [.. packet];
        for (int bit = new[] { 5, 43, 119, 160, 220, 300, 364, 492, 79 }[(packet[0] >> 3) & 15] + 16; bit < (loud.Length - 1) * 8; bit++)
        {
            loud[bit / 8] |= (byte)(0x80 >> (bit % 8));
        }

        return loud;
    }

    // The layer's excitation delay is made of the band below, so a layer frame right after a loss leaves a wrong one. Where the layer then pauses for longer than the
    // span, its return reads it: it counts as written only where the trial decodes agree. Without that, this cut is 29,920 LSB off in measured audio.
    [Fact]
    public void ALayerFrameWhereTheDecodesDifferDoesNotVouchForTheLayersMemories()
    {
        (List<byte[]> headers, List<byte[]> audio) = Packets("external-speexenc-wb.spx");
        Func<int, byte[]> packets = i => i % 90 < 2 ? WithALoudLayer(audio[(i * 11) % audio.Count]) : WithoutLayer(audio[(i * 11) % audio.Count]);
        var bench = new DamageBench("built.spx", Build(headers, packets, 30, 320), "speex");
        double largest = bench.Apply(new Damage(DamageKind.LostPacket, 92, (92 * 7) + 3)).LargestInStep;
        Assert.True(largest <= DamageRule.MaximumLsb, $"{largest} LSB");
    }

    // The same for the narrowband's high-pass filter, which frames without a submode (a packet of the one byte 0x07) do not pass: the trial decodes agree in them
    // whatever a coded frame before them left there. Without the wait for that agreement, this cut is 2,732 LSB off.
    [Fact]
    public void ACodedFrameWhereTheDecodesDifferDoesNotVouchForTheNarrowbandsMemories()
    {
        (List<byte[]> headers, List<byte[]> audio) = Packets("external-speexenc-nb.spx");
        var bench = new DamageBench("built.spx", Build(headers, i => i % 40 < 3 ? audio[i % audio.Count] : [0x07], 30, 160), "speex");
        double largest = bench.Apply(new Damage(DamageKind.LostPacket, 203, (203 * 7) + 3)).LargestInStep;
        Assert.True(largest <= DamageRule.MaximumLsb, $"{largest} LSB");
    }

    // With a balance that stays, the trial decodes' stereo gains would stop on the other side of the target than the written decode's and never agree. They take the
    // written decode's, and the quiet audio after a loss is measured again.
    [Fact]
    public void StereoWithAFixedBalanceIsMeasuredAgain()
    {
        (List<byte[]> headers, List<byte[]> audio) = Packets("external-speexenc-nb.spx");
        headers[0][48] = 2;
        StreamMeasurements m = Measure(headers, i => WithStereo(audio[i % audio.Count], 8), 30, 160, lostBefore: [1]);
        Assert.True(m.Samples > 5 * PerPage * 160, $"{m.Samples} measured, {m.WithheldSamples} withheld");
    }

    // The span ends with the last sample of a frame, and the next frame is the first since the loss with the layer, which reads what no frame has written: it has to
    // be watched. Where the span stayed open for that frame without comparing it, this cut was 14,079 LSB off in measured audio. In the plan, L is a frame of the
    // fixture as it is, a dot one without its layer and 0 one without a submode.
    [Fact]
    public void TheFrameAfterASpanThatEndsWithAFrameIsWatched()
    {
        (List<byte[]> headers, List<byte[]> audio) = Packets("external-speexenc-wb-high-band.spx");
        const string plan = ".................LLL.0.0.00......00000...0.0.000....0..00..00..00.0000.0...L...........L..";
        Func<int, byte[]> packets = i => plan[i] == 'L' ? audio[i % audio.Count] : plan[i] == '.' ? WithoutLayer(audio[i % audio.Count]) : [0x03];
        var bench = new DamageBench("built.spx", Build(headers, packets, plan.Length / PerPage, 320), "speex");
        double largest = bench.Apply(new Damage(DamageKind.LostUnit, 23, (253 * 7) + 3)).LargestInStep;
        Assert.True(largest <= DamageRule.MaximumLsb, $"{largest} LSB");
    }

    // Frames without a submode are noise at one rounded level, which decoders in different states can make alike: their agreement says nothing. Where they counted
    // toward the 100 ms, this cut was 18 LSB off.
    [Fact]
    public void FramesWithoutASubmodeDoNotCountTowardTheAgreement()
    {
        (List<byte[]> headers, List<byte[]> audio) = Packets("external-speexenc-nb-decaying-notes.spx");
        var bench = new DamageBench("built.spx", Build(headers, i => i % 53 < 12 ? audio[(208 + (i * 5)) % audio.Count] : [0x07], 30, 160), "speex");
        double largest = bench.Apply(new Damage(DamageKind.LostPacket, 43, (43 * 7) + 3)).LargestInStep;
        Assert.True(largest <= DamageRule.MaximumLsb, $"{largest} LSB");
    }

    // A frame without the layer reads the high band's level. Where one layer frame had vouched for it without the trial decodes agreeing, this cut was 6,261 LSB off.
    [Fact]
    public void AHighBandsLevelIsNotTrustedBeforeTheDecodesAgree()
    {
        (List<byte[]> headers, List<byte[]> audio) = Packets("external-speexenc-wb-vad-dtx.spx");
        Func<int, byte[]> packets = i => i % 60 < 1 ? WithALoudLayer(audio[(i * 7) % audio.Count]) : WithoutLayer(audio[(i * 7) % audio.Count]);
        var bench = new DamageBench("built.spx", Build(headers, packets, 30, 320), "speex");
        double largest = bench.Apply(new Damage(DamageKind.LostPacket, 120, (120 * 7) + 3)).LargestInStep;
        Assert.True(largest <= DamageRule.MaximumLsb, $"{largest} LSB");
    }

    // After a failed check the written decode keeps its smoothed stereo gains, which round toward their targets from where they were; a trial decoder starts them
    // from a reset. They take the written decode's, or a change of balance could keep them apart. Without that, 27,669 samples of this cut are left out, not 10,880.
    [Fact]
    public void TrialDecodersTakeTheWrittenDecodesStereoState()
    {
        (List<byte[]> headers, List<byte[]> audio) = Packets("external-speexenc-nb.spx");
        headers[0][48] = 2;
        Func<int, byte[]> packets = i => WithStereo(audio[i % audio.Count], (i / 100) % 2 == 0 ? 16 : 2);
        var bench = new DamageBench("built.spx", Build(headers, packets, 30, 160), "speex");
        DamageOutcome outcome = bench.Apply(new Damage(DamageKind.FailedPacket, 111, (111 * 7) + 3));
        Assert.True(outcome.LeftOut < 20000, $"{outcome.LeftOut} samples left out");
    }

    // Submode 1's running mean is read by that submode alone, and in quiet passages a difference of one stays in it for good: without the bounds that the decoder carries,
    // some of these flips leave a later frame of submode 1 5 LSB off in measured audio.
    [Fact]
    public void SpeexCarriesTheBoundsOfTheMeanThatOnlySubmode1Reads()
    {
        (List<byte[]> headers, List<byte[]> audio) = Packets("external-ffmpeg-libspeex-nb-vbr.spx");
        var bench = new DamageBench("built.spx", Build(headers, i => audio[i % audio.Count], 12 * audio.Count / PerPage, 160), "speex");
        for (int seed = 0; seed < 25; seed++)
        {
            double largest = bench.Apply(new Damage(DamageKind.FlippedUnit, 33, seed)).Largest;
            Assert.True(largest <= DamageRule.MaximumLsb, $"seed {seed}: {largest} LSB");
        }
    }

    // The trial decodes have a budget of their own: a budget that is just enough for the intact stream is enough for the same stream with a loss near its start, although
    // the trials run long after it (in silence to the end). Charged as decoding work, they would cut it short.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheTrialDecodesAfterALossTakeNothingFromTheDecodingBudget(bool isOpus)
    {
        List<byte[]> headers;
        Func<int, byte[]> audio;
        if (isOpus)
        {
            // Stereo silence: CELT's silence frame of 20 ms.
            headers = [[.. "OpusHead"u8, 1, 2, 0x38, 1, 0x80, 0xBB, 0, 0, 0, 0, 0], Packets("external-libopus-mono-silk-wb-10ms-pitched.opus").Headers[1]];
            audio = _ => [0xFC, 0xFF, 0xFE];
        }
        else
        {
            (headers, List<byte[]> packets) = Packets("external-speexenc-uwb.spx");
            audio = i => packets[i % packets.Count];
        }

        byte[] file = Build(headers, audio, 30, isOpus ? 960 : 640, lostBefore: [1]);
        var counting = new CountingDecoder(DefaultParsers.Decoders.Single(d => d.Id == (isOpus ? "opus" : "speex")));
        var analyzer = new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats, DefaultParsers.Codecs, [counting]);
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions() } };
        analyzer.Analyze("built.ogg", new MemoryStream(file), options);
        Assert.True(counting.TrialUnits > 0);
        long needed = counting.Units;

        Report report = analyzer.Analyze("built.ogg", new MemoryStream(file), new AnalysisOptions { Decoding = new DecodeOptions { MaxWork = needed, Measure = new MeasureOptions() } });
        Assert.DoesNotContain(report.Findings, f => f.Code == "decode.limit");
    }

    // A packet of one narrowband frame, without the wideband layer that follows it: the frame's bits (by its submode), then the terminator.
    private static byte[] WithoutLayer(byte[] packet)
    {
        int bits = new[] { 5, 43, 119, 160, 220, 300, 364, 492, 79 }[(packet[0] >> 3) & 15];
        byte[] cut = packet[..((bits + 7) / 8)];
        if (bits % 8 != 0)
        {
            // A 0 and then ones to the end of the byte.
            cut[^1] = (byte)((cut[^1] & (0xFF00 >> (bits % 8))) | ((1 << (7 - (bits % 8))) - 1));
        }

        return cut;
    }

    // A wideband stream whose frames lose the high band after the hundredth: a pause of discontinuous transmission then plays noise at the level and through the filter of the
    // last layer frame, which a decoder that started over after a loss does not have and no later frame writes. Without ends of their own for those, the trial decoders
    // copy the written decode's and agree with it.
    [Fact]
    public void SpeexTrialDecodersDoNotTakeOverAHighBandThatNothingWroteSinceTheLoss()
    {
        (List<byte[]> headers, List<byte[]> audio) = Packets("external-speexenc-wb-vbr.spx");
        var bench = new DamageBench("built.spx", Build(headers, i => i < 100 ? audio[i % audio.Count] : WithoutLayer(audio[i % audio.Count]), 30, 320), "speex");
        foreach (DamageKind kind in new[] { DamageKind.LostPacket, DamageKind.FailedPacket })
        {
            for (int unit = 102; unit < 290; unit += 7)
            {
                double largest = bench.Apply(new Damage(kind, unit, unit)).LargestInStep;
                Assert.True(largest <= DamageRule.MaximumLsb, $"{kind} {unit}: {largest} LSB");
            }
        }
    }
}
