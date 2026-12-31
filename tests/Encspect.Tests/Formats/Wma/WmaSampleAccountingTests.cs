using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Wma;

// The samples invariant of docs/design/samples-definition.md on committed fixtures damaged in memory: what the decoder writes, what the measurements
// withhold (not for a failed checksum, which is written) and the lost samples the report counts equal the report's samples.
public class WmaSampleAccountingTests
{
    private const string Pro = "asf/external-windows-wma10pro-cbr-stereo-44k-128.wma";
    private const string Standard = "asf/external-windows-wma92-cbr-stereo-44k-128.wma";

    private static readonly byte[] DataObject = new Guid("75B22636-668E-11CF-A6D9-00AA0062CE6C").ToByteArray();

    // Zeroes length bytes from start, counted from the first byte of the first data packet (from the end of the data when start is negative).
    private static byte[] Damage(string fixture, int start, int length, int fill = 0)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, fixture));
        int data = file.AsSpan().IndexOf(DataObject) + 50;
        int at = start >= 0 ? data + start : file.Length + start;
        Array.Fill(file, (byte)fill, at, length);
        return file;
    }

    // The file with the media object at index changed by change (the object's bytes are found in the file).
    private static byte[] ChangeObject(string fixture, int index, Action<byte[]> change)
    {
        WmaStream stream = WmaStream.LoadPro(fixture);
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, fixture));
        byte[] original = stream.Objects[index < 0 ? stream.Objects.Count + index : index];
        int at = file.AsSpan().IndexOf(original);
        Assert.True(at >= 0);
        byte[] changed = (byte[])original.Clone();
        change(changed);
        changed.CopyTo(file, at);
        return file;
    }

    // What the decoder writes, what the measurements withhold for a reason other than a failed checksum, the lost samples the report counts and the lost samples the measurer saw.
    private static (long Samples, long Written, long Withheld, long Lost, long MeasuredLost) Account(byte[] file)
    {
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Measure = new MeasureOptions { Include = MeasurementKinds.Levels } } };
        Report report = Analyzer.CreateDefault().Analyze("damaged.wma", new MemoryStream(file), options);
        StreamInfo stream = Assert.Single(report.Streams);
        StreamMeasurements m = stream.Measurements!;
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "measure.failed" or "parse.failed");
        return (stream.Samples, stream.Verification!.DecodedSamples, m.WithheldSamples - m.WithheldByReason[WithholdReason.ChecksumFailed] - m.WithheldByReason[WithholdReason.DamagedData], stream.LostSamples, m.LostSamples);
    }

    // A Professional stream whose last media object holds no frame: the lost frame lies after the last valid one, and the output ends after it.
    // With the bit reservoir the decoder writes two frames fewer than the stream codes; where the frame the last superframe announces is not whole (the file is cut, or the
    // superframe is rejected), no frame stands for it among the two.
    [Theory]
    [InlineData(3, true, 64_768L)]
    [InlineData(11, false, 63_488L)]
    public void AStandardStreamWithoutAWholeAnnouncedLastFrameAddsUp(int dropped, bool isCut, long expected)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "asf", "external-windows-wma92-cbr-mono-22k-16-av-tones.wma"));
        const int Packet = 682;
        int data = file.AsSpan().IndexOf(DataObject) + 50;
        int end = isCut ? file.Length - Packet : file.Length;
        byte[] damaged = [.. file.AsSpan(0, data + (dropped * Packet)), .. file.AsSpan(data + ((dropped + 1) * Packet), end - data - ((dropped + 1) * Packet))];

        var (samples, written, withheld, lost, _) = Account(damaged);

        Assert.Equal(expected, samples);
        Assert.Equal(samples, written + withheld + lost);
    }

    [Fact]
    public void AProfessionalStreamThatEndsInALostFrameCountsItInTheSamplesAndTheLostSamples()
    {
        var (samples, written, withheld, lost, measured) = Account(ChangeObject(Pro, -1, b => Array.Clear(b, 2, b.Length - 2)));

        Assert.Equal((118784L, 116736L, 0L, 2048L, 2048L), (samples, written, withheld, lost, measured));
        Assert.Equal(samples, written + withheld + lost);
    }

    // A Professional stream whose first frame is invalid: the lost frame counts whole and the stream cuts nothing at its start.
    [Fact]
    public void AProfessionalStreamThatStartsWithALostFrameCountsItWholeAndCutsNothingAtItsStart()
    {
        var (samples, written, withheld, lost, measured) = Account(ChangeObject(Pro, 0, b => WmaStream.SetBits(b, 22, 16, WmaStream.GetBits(b, 22, 16) + 1)));

        Assert.Equal((120012L, 116684L, 1280L, 2048L, 2048L), (samples, written, withheld, lost, measured));
        Assert.Equal(samples, written + withheld + lost);
    }

    // The Professional stream with its second media object zeroed (a lost frame between valid ones).
    [Fact]
    public void AProfessionalStreamWithALostFrameBetweenValidOnesAddsUp()
    {
        var (samples, written, withheld, lost, _) = Account(ChangeObject(Pro, 1, b => Array.Clear(b, 2, b.Length - 2)));

        Assert.Equal((113868L, 110732L, 1088L, 2048L), (samples, written, withheld, lost));
        Assert.Equal(samples, written + withheld + lost);
    }

    // A standard stream damaged in the middle of its data adds up: the tail written before the gap is no lost sample.
    [Fact]
    public void AStandardStreamDamagedInTheMiddleAddsUp()
    {
        var (samples, written, withheld, lost, measured) = Account(Damage(Standard, -9000, 3000));

        Assert.Equal(samples, written + withheld + lost);
        Assert.Equal(measured, lost);
    }

    // A loss among the first two frames, which the decoder drops: the frame counts as lost at the coded stage (samples-definition.md, "Reference for sample counts"), though its
    // positions lie in the start trim, so the sum is one frame over the samples and the measurer, which sees no lost sample there, counts one frame less.
    [Fact]
    public void AStandardStreamWithALossInItsFirstFramesCountsThemLostAtTheCodedStage()
    {
        var (samples, written, withheld, lost, measured) = Account(Damage(Standard, 100, 600));

        Assert.Equal((133632L, 121856L, 1536L, 12288L, 10240L), (samples, written, withheld, lost, measured));
        Assert.Equal(samples + 2048, written + withheld + lost);
    }

    // A Lossless stream damaged at its start: the frames after the loss are withheld until a seekable subframe, and the sum holds.
    // No committed fixture withholds a Lossless stream whole, so the declared-before-withheld order of LosslessFrameDecoder has no test of its own: this stream keeps measured blocks.
    // The last frame writes its samples less its end trim; the positions left are trimmed, not lost.
    [Fact]
    public void ALosslessStreamsEndTrimIsNotCountedAsLost()
    {
        var (samples, written, withheld, lost, measured) = Account(File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "asf", "external-windows-wma92lossless-stereo-44k-16-complexity100.wma")));

        Assert.Equal((0L, 0L), (lost, measured));
        Assert.Equal(samples, written + withheld);
    }

    [Fact]
    public void ALosslessStreamDamagedAtItsStartAddsUp()
    {
        var (samples, written, withheld, lost, _) = Account(Damage("asf/external-windows-wma92lossless-stereo-44k-16.wma", 100, 40, 0xFF));

        Assert.Equal((82056L, 71816L, 2048L, 8192L), (samples, written, withheld, lost));
        Assert.Equal(samples, written + withheld + lost);
    }

    // A Professional stream with a lost frame between valid ones: the decoder writes the tail of the last valid frame's overlap, (F - its last subframe) / 2, in the first lost
    // frame's positions, so the lost samples are the frame length less that tail (768, 512 and, in a file with a changed sequence number, 960).
    [Theory]
    [InlineData(-16000, 122060L, 118732L, 2048L, 1280L)]
    [InlineData(-9000, 122060L, 118476L, 2048L, 1536L)]
    public void AProfessionalLostFrameIsLostLessTheTailTheDecoderWritesBeforeTheGap(int start, long samples, long written, long withheld, long lost)
    {
        var account = Account(Damage(Pro, start, 3000));

        Assert.Equal((samples, written, withheld, lost, lost), account);
        Assert.Equal(samples, written + withheld + lost);
    }

    [Fact]
    public void AChangedSequenceNumberLosesTheFrameLessTheTailBeforeTheGap()
    {
        var (samples, written, withheld, lost, measured) = Account(File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "asf/derived-windows-wma10pro-stereo-44k-128-sequence-changed.asf")));

        Assert.Equal((0L, 0L), (samples - (written + withheld + lost), measured - lost));
        Assert.Equal(3136L, lost);
    }

    // An invalid frame in the middle (a media object zeroed) and the file cut 300 bytes short: off the rule, the output ends after the cut object's frames, each of which counts a frame
    // length and is lost, less the tail of the last valid frame's overlap that the decoder writes into the first of them.
    [Fact]
    public void AProfessionalStreamOffTheRuleThatEndsInCutFramesCountsThemAndTheTailBeforeThem()
    {
        byte[] file = ChangeObject(Pro, 5, b => Array.Clear(b, 2, b.Length - 2));
        var (samples, written, withheld, lost, measured) = Account(file[..^300]);

        Assert.Equal((122880L, 103168L, 2048L, 17664L, 17664L), (samples, written, withheld, lost, measured));
        Assert.Equal(samples, written + withheld + lost);
    }
}
